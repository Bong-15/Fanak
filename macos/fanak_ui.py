"""Korean desktop interface for Fanak's local conversion tools."""
from __future__ import annotations

import json
import math
import os
import plistlib
import shutil
import sys
import threading
from pathlib import Path

from PIL import Image
from PIL.ImageQt import ImageQt
from PySide6.QtCore import QEvent, QObject, QPointF, QRectF, QSize, Qt, QThreadPool, QRunnable, QTimer, QUrl, Signal, Slot
from PySide6.QtGui import QAction, QColor, QCursor, QDesktopServices, QIcon, QKeyEvent, QKeySequence, QPainter, QPen, QPixmap, QPainterPath, QFont
from PySide6.QtWidgets import (
    QApplication, QCheckBox, QComboBox, QDialog, QDialogButtonBox, QFileDialog, QFormLayout,
    QFrame, QGridLayout, QGroupBox, QHBoxLayout, QLabel, QLineEdit, QListWidget,
    QListWidgetItem, QMainWindow, QMenu, QMessageBox, QPushButton, QScrollArea, QSlider,
    QSpinBox, QSplitter, QSystemTrayIcon, QTextEdit, QVBoxLayout, QWidget, QInputDialog,
    QAbstractItemView, QProgressBar,
)

import fanak_core as core
import fanak_documents as documents
import fanak_advanced as advanced
import fanak_updates as updates
from fanak_hotkeys import (
    DragHotkey, HotkeyKey, KEY_NAMES, MacInput, MODIFIER_CODES, MODIFIER_FLAGS,
    default_keys, hotkey_label, key_binding, native_key_label, normalize_keys, saved_keys, serialize_keys,
)


def image_pixmap(image):
    return QPixmap.fromImage(ImageQt(image.convert("RGBA")))


def button(text, slot=None):
    result = QPushButton(text)
    if slot:
        result.clicked.connect(slot)
    return result


def spin(minimum, maximum, value):
    result = QSpinBox()
    result.setRange(minimum, maximum)
    result.setValue(value)
    return result


def combo(items):
    result = QComboBox()
    for title, value in items:
        result.addItem(title, value)
    return result


def note(text):
    label = QLabel(text)
    label.setWordWrap(True)
    label.setObjectName("note")
    return label


def format_combo(original=True, formats=None):
    items = [("원본 형식", "ORIGINAL")] if original else []
    items.extend((fmt, fmt) for fmt in (formats or core.IMAGE_FORMATS.keys()))
    return combo(items)


def error(parent, exc):
    QMessageBox.warning(parent, "Fanak", str(exc))


def guarded(parent, action):
    try:
        return action()
    except Exception as exc:
        error(parent, exc)
        return None


class OptionsDialog(QDialog):
    def __init__(self, parent, title, message=""):
        super().__init__(parent)
        self.setWindowTitle(title)
        self.setMinimumWidth(380)
        self.layout = QVBoxLayout(self)
        if message:
            self.layout.addWidget(note(message))
        self.form = QFormLayout()
        self.layout.addLayout(self.form)
        self.buttons = QDialogButtonBox(QDialogButtonBox.StandardButton.Save | QDialogButtonBox.StandardButton.Cancel)
        self.buttons.button(QDialogButtonBox.StandardButton.Save).setText("저장")
        self.buttons.button(QDialogButtonBox.StandardButton.Cancel).setText("취소")
        self.buttons.accepted.connect(self.accept)
        self.buttons.rejected.connect(self.reject)

    def finish(self):
        self.layout.addWidget(self.buttons)


class ReorderList(QListWidget):
    def __init__(self, parent=None):
        super().__init__(parent)
        self.setDragDropMode(QAbstractItemView.DragDropMode.InternalMove)
        self.setDefaultDropAction(Qt.DropAction.MoveAction)
        self.setSelectionMode(QAbstractItemView.SelectionMode.ExtendedSelection)
        self.setIconSize(QSize(54, 64))

    def append(self, text, data, icon=None):
        item = QListWidgetItem(text)
        item.setData(Qt.ItemDataRole.UserRole, data)
        if icon is not None:
            item.setIcon(icon)
        self.addItem(item)
        return item

    def values(self):
        return [self.item(i).data(Qt.ItemDataRole.UserRole) for i in range(self.count())]

    def shift(self, offset):
        indexes = sorted({self.row(item) for item in self.selectedItems()}, reverse=offset > 0)
        for index in indexes:
            target = index + offset
            if 0 <= target < self.count() and not self.item(target).isSelected():
                item = self.takeItem(index)
                self.insertItem(target, item)
                item.setSelected(True)

    def delete_selected(self):
        for index in sorted([self.row(item) for item in self.selectedItems()], reverse=True):
            self.takeItem(index)


def order_controls(list_widget, delete=False):
    layout = QHBoxLayout()
    layout.addWidget(button("↑ 위", lambda: list_widget.shift(-1)))
    layout.addWidget(button("↓ 아래", lambda: list_widget.shift(1)))
    if delete:
        layout.addWidget(button("선택 삭제", list_widget.delete_selected))
    layout.addStretch()
    return layout


class FileList(ReorderList):
    files_dropped = Signal(list)

    def __init__(self):
        super().__init__()
        self.setAcceptDrops(True)
        self.setDropIndicatorShown(True)

    def dragEnterEvent(self, event):
        if event.mimeData().hasUrls():
            event.acceptProposedAction()
        else:
            super().dragEnterEvent(event)

    def dragMoveEvent(self, event):
        if event.mimeData().hasUrls():
            event.acceptProposedAction()
        else:
            super().dragMoveEvent(event)

    def dropEvent(self, event):
        if event.mimeData().hasUrls():
            self.files_dropped.emit([url.toLocalFile() for url in event.mimeData().urls() if url.isLocalFile()])
            event.acceptProposedAction()
        else:
            super().dropEvent(event)


class DropActionButton(QPushButton):
    dropped = Signal(str, list)

    def __init__(self, title, action, parent=None):
        super().__init__(title, parent)
        self.action = action
        self.setAcceptDrops(True)
        self.clicked.connect(lambda: self.dropped.emit(self.action, []))

    def dragEnterEvent(self, event):
        if event.mimeData().hasUrls():
            event.acceptProposedAction()
            self.setProperty("dropHover", True)
            self.style().unpolish(self)
            self.style().polish(self)

    def dragLeaveEvent(self, event):
        self.setProperty("dropHover", False)
        self.style().unpolish(self)
        self.style().polish(self)
        event.accept()

    def dropEvent(self, event):
        paths = [url.toLocalFile() for url in event.mimeData().urls() if url.isLocalFile()]
        self.setProperty("dropHover", False)
        self.style().unpolish(self)
        self.style().polish(self)
        self.dropped.emit(self.action, paths)
        event.acceptProposedAction()


ACTION_LABELS = {"BACKGROUND": "AI 배경제거", "HALF": "50% 축소", "PDFDOCX": "DOCX", "PDFTXT": "TXT", "PDFSPLIT": "페이지 분할",
                 "VIDGIF": "움짤 GIF", "FRAME": "첫 프레임", "HD720": "720p", "HD1080": "1080p", "VIDCOMPRESS": "영상 압축", "MUTE": "무음",
                 "PDF": "PDF 만들기", "PDFIMAGE": "PDF → 이미지", "PDFEDIT": "페이지 편집", "MERGE": "PDF 병합", "COMPRESS": "PDF 압축", "PDFSIGN": "서명 삽입",
                 "MD": "Markdown", "DOCPDF": "문서 → PDF", "DOCX": "한글 → Word", "HWP": "Word → 한글", "XLSX": "Excel",
                 "CROP": "자르기", "DPI": "DPI 변경", "RESIZE": "크기 조절", "IMGCOMPRESS": "이미지 압축", "OCR": "OCR", "IMGMERGE": "이미지 병합", "SIGNATURE": "서명 추출"}
ACTION_DESCRIPTIONS = {"BACKGROUND": "AI 피사체 분리\n투명 PNG", "HALF": "가로·세로\n50% 축소", "PDFDOCX": "편집 가능한 Word\n텍스트·표 추출", "PDFTXT": "텍스트 추출\n스캔 OCR", "PDFSPLIT": "페이지마다\nPDF 저장", "VIDGIF": "애니메이션 GIF", "FRAME": "첫 프레임\nPNG 저장", "HD720": "720p 이하\nMP4 영상", "HD1080": "1080p 이하\nMP4 영상", "VIDCOMPRESS": "영상 용량 줄이기", "MUTE": "음성 제거\nMP4", "MP3": "MP3 오디오", "WAV": "WAV 오디오"}


def available_actions(paths):
    extensions = [Path(path).suffix.lower() for path in paths]
    count = len(extensions)
    if not count:
        return set()
    enabled = set()
    if all(ext in core.IMAGE_EXTS for ext in extensions):
        enabled |= set(core.IMAGE_FORMATS) | {"PDF", "DPI", "RESIZE", "IMGCOMPRESS", "OCR", "HALF", "BACKGROUND"}
        enabled |= {"CROP", "SIGNATURE"} if count == 1 else {"IMGMERGE"}
    if all(ext == ".pdf" for ext in extensions):
        enabled |= {"COMPRESS", "PDFIMAGE", "MD", "PDFDOCX", "PDFTXT", "PDFSPLIT"}
        enabled |= {"PDFEDIT", "PDFSIGN"} if count == 1 else {"MERGE"}
    if count == 2 and extensions.count(".pdf") == 1 and any(ext in core.IMAGE_EXTS for ext in extensions):
        enabled.add("PDFSIGN")
    if all(ext in advanced.VIDEO_EXTS for ext in extensions):
        enabled |= advanced.VIDEO_ACTIONS
    elif all(ext in advanced.VIDEO_EXTS | advanced.AUDIO_EXTS for ext in extensions):
        enabled |= advanced.AUDIO_ACTIONS
    if all(ext in core.MD_EXTS for ext in extensions):
        enabled.add("MD")
    if all(ext in core.DOCUMENT_EXTS for ext in extensions):
        enabled.add("DOCPDF")
    if all(ext in core.HWP_EXTS for ext in extensions):
        enabled.add("DOCX")
    if all(ext in {".doc", ".docx", ".docm"} for ext in extensions):
        enabled.add("HWP")
    if all(ext in {".csv", ".tsv"} for ext in extensions):
        enabled.add("XLSX")
    return enabled


class QuickDropPalette(QWidget):
    dropped = Signal(str, list)

    def __init__(self):
        super().__init__(None, Qt.WindowType.Tool | Qt.WindowType.FramelessWindowHint | Qt.WindowType.WindowStaysOnTopHint)
        self.setAttribute(Qt.WidgetAttribute.WA_ShowWithoutActivating)
        self.setAttribute(Qt.WidgetAttribute.WA_TranslucentBackground)
        self.setAcceptDrops(True)
        self.setFixedSize(450, 450)
        self.paths = []
        self.actions = []
        self.hover = -1
        self.thumbnail = QPixmap()
        self.timeout = QTimer(self)
        self.timeout.setSingleShot(True)
        self.timeout.timeout.connect(self.hide)

    def open_near_cursor(self):
        self.paths, self.actions, self.hover = [], [], -1
        self.thumbnail = QPixmap()
        self.update()
        cursor = QCursor.pos()
        screen = QApplication.screenAt(cursor)
        if screen:
            area = screen.availableGeometry()
            x = max(area.left(), min(cursor.x() - self.width() // 2, area.right() - self.width() + 1))
            y = max(area.top(), min(cursor.y() - self.height() // 2, area.bottom() - self.height() + 1))
            self.move(x, y)
        self.show()
        self.raise_()
        self.timeout.start(20000)

    def configure(self, filenames):
        self.paths = [path for path in filenames if Path(path).is_file()]
        self.thumbnail = QPixmap()
        enabled = available_actions(self.paths)
        order = ["PNG", "JPG", "WEBP", "HEIC", "TIFF", "BMP", "GIF", "PDF", "HALF", "BACKGROUND", "RESIZE", "CROP", "DPI", "IMGCOMPRESS", "OCR", "SIGNATURE", "IMGMERGE",
                 "PDFDOCX", "PDFTXT", "PDFSPLIT", "PDFIMAGE", "PDFEDIT", "PDFSIGN", "MERGE", "COMPRESS", "MD", "DOCPDF", "DOCX", "HWP", "XLSX", "MP4", "MOV", "WEBM", "MP3", "WAV", "VIDGIF", "FRAME", "HD720", "HD1080", "VIDCOMPRESS", "MUTE"]
        self.actions = [action for action in order if action in enabled]
        if len(self.paths) == 1:
            ext = Path(self.paths[0]).suffix.lower()
            own = core.original_format(Path(self.paths[0])) if ext in core.IMAGE_EXTS else ext[1:].upper()
            self.actions = [action for action in self.actions if action != own]
            if ext in core.IMAGE_EXTS or ext == ".pdf":
                try:
                    source = Path(self.paths[0])
                    image = core.pdf_render(source, 1, 48, max_size=160) if ext == ".pdf" else core.load_image(source)
                    image.thumbnail((68, 58))
                    self.thumbnail = image_pixmap(image)
                except Exception:
                    pass
        self.hover = -1
        self.update()

    def selection(self, position):
        x, y = position.x() - 225, position.y() - 225
        if not self.actions or not 76 <= math.hypot(x, y) <= 222:
            return -1
        angle = (math.degrees(math.atan2(y, x)) + 90) % 360
        return round(angle / (360 / len(self.actions))) % len(self.actions)

    def dragEnterEvent(self, event):
        if event.mimeData().hasUrls():
            self.configure([url.toLocalFile() for url in event.mimeData().urls() if url.isLocalFile()])
            event.acceptProposedAction()

    def dragMoveEvent(self, event):
        self.hover = self.selection(event.position())
        self.update()
        event.setDropAction(Qt.DropAction.CopyAction)
        event.accept()

    def dragLeaveEvent(self, event):
        self.hover = -1
        self.update()
        event.accept()

    def dropEvent(self, event):
        index = self.selection(event.position())
        self.hide()
        if index >= 0:
            event.setDropAction(Qt.DropAction.CopyAction)
            event.accept()
            self.dropped.emit(self.actions[index], self.paths)
        else:
            event.ignore()

    def paintEvent(self, event):
        painter = QPainter(self)
        painter.setRenderHint(QPainter.RenderHint.Antialiasing)
        painter.translate(225, 225)
        painter.setPen(Qt.PenStyle.NoPen)
        painter.setBrush(QColor("#22252b"))
        painter.drawEllipse(QRectF(-75, -75, 150, 150))
        count = len(self.actions)
        for index, action in enumerate(self.actions):
            step = 360 / count
            midpoint = 90 - index * step
            gap = min(2.5, step * .10)
            start, span = midpoint - step / 2 + gap, step - gap * 2
            path = QPainterPath(); path.arcMoveTo(QRectF(-209, -209, 418, 418), start)
            path.arcTo(QRectF(-209, -209, 418, 418), start, span)
            path.arcTo(QRectF(-80, -80, 160, 160), start + span, -span)
            path.closeSubpath()
            painter.setBrush(QColor("#ed8b31" if index == self.hover else "#34383e"))
            painter.drawPath(path)
            theta = math.radians(midpoint)
            painter.setPen(QColor("white"))
            painter.setFont(QFont("Helvetica Neue", 11 if count > 12 else 13, QFont.Weight.DemiBold))
            painter.drawText(QRectF(151 * math.cos(theta) - 48, -151 * math.sin(theta) - 19, 96, 38), Qt.AlignmentFlag.AlignCenter | Qt.TextFlag.TextWordWrap, ACTION_LABELS.get(action, action))
            painter.setPen(Qt.PenStyle.NoPen)
        painter.setPen(QColor("white"))
        painter.setFont(QFont("Helvetica Neue", 12))
        if self.hover >= 0:
            action = self.actions[self.hover]
            desc = ACTION_DESCRIPTIONS.get(action, ACTION_LABELS.get(action, action))
        elif self.paths:
            desc = f"{len(self.paths)}개 파일\n가운데 놓으면 취소" if len(self.paths) > 1 else Path(self.paths[0]).name[:21] + "\n가운데 놓으면 취소"
        else:
            desc = "Fanak\n파일을 끌어오세요"
        has_thumb = self.hover < 0 and not self.thumbnail.isNull()
        if has_thumb:
            painter.drawPixmap(-self.thumbnail.width() // 2, -57, self.thumbnail)
        painter.drawText(QRectF(-68, 6 if has_thumb else -48, 136, 56 if has_thumb else 96), Qt.AlignmentFlag.AlignCenter | Qt.TextFlag.TextWordWrap, desc)


class Canvas(QWidget):
    """Image preview with normalized crop and signature placement coordinates."""
    changed = Signal(object)

    def __init__(self, mode="preview"):
        super().__init__()
        self.setMinimumSize(320, 240)
        self.setMouseTracking(True)
        self.mode = mode
        self.image = None
        self.stamp = None
        self.selection = None
        self.start = None
        self.close_corner = False
        self.drag_origin = None
        self.setObjectName("canvas")

    def set_image(self, image):
        self.image = image_pixmap(image) if image is not None else None
        self.update()

    def set_stamp(self, image):
        self.stamp = image_pixmap(image) if image is not None else None
        self.update()

    def image_rect(self):
        if self.image is None or self.image.isNull():
            return QRectF()
        available = QRectF(self.rect()).adjusted(8, 8, -8, -8)
        scale = min(available.width() / self.image.width(), available.height() / self.image.height())
        w, h = self.image.width() * scale, self.image.height() * scale
        return QRectF(available.center().x() - w / 2, available.center().y() - h / 2, w, h)

    def display_rect(self):
        if self.selection is None:
            return QRectF()
        box = self.image_rect()
        x, y, w, h = self.selection
        return QRectF(box.x() + x * box.width(), box.y() + y * box.height(), w * box.width(), h * box.height())

    def normalized(self, point):
        box = self.image_rect()
        return (min(1., max(0., (point.x() - box.x()) / max(1., box.width()))), min(1., max(0., (point.y() - box.y()) / max(1., box.height()))))

    def set_selection(self, selection, emit=False):
        self.selection = selection
        if emit:
            self.changed.emit(selection)
        self.update()

    def stamp_ratio(self):
        if self.stamp is None or self.image is None:
            return 1.
        return self.stamp.height() / self.stamp.width() * self.image.width() / self.image.height()

    def stamp_size(self, width):
        ratio = self.stamp_ratio()
        width = max(.005, min(width, 1., 1. / max(.0001, ratio)))
        x, y = self.selection[:2] if self.selection else (.65, .8)
        height = width * ratio
        self.set_selection((min(x, 1. - width), min(y, 1. - height), width, height), True)

    def paintEvent(self, _event):
        painter = QPainter(self)
        painter.fillRect(self.rect(), QColor("#e9edf1"))
        painter.setRenderHint(QPainter.RenderHint.SmoothPixmapTransform)
        box = self.image_rect()
        if self.image is None or box.isEmpty():
            painter.setPen(QColor("#6b7280"))
            painter.drawText(self.rect(), Qt.AlignmentFlag.AlignCenter, "미리 보기")
            return
        # Checkerboard makes transparent signatures and merged panels visible.
        painter.fillRect(box, QColor("#ffffff"))
        cell = 12
        for y in range(int(box.top()), int(box.bottom()), cell):
            for x in range(int(box.left()), int(box.right()), cell):
                if ((x - int(box.left())) // cell + (y - int(box.top())) // cell) % 2:
                    painter.fillRect(QRectF(x, y, min(cell, box.right() - x), min(cell, box.bottom() - y)), QColor("#dce0e5"))
        painter.drawPixmap(box, self.image, QRectF(self.image.rect()))
        selection = self.display_rect()
        if not selection.isEmpty():
            if self.mode == "stamp" and self.stamp is not None:
                painter.drawPixmap(selection, self.stamp, QRectF(self.stamp.rect()))
            elif self.mode == "crop":
                painter.fillRect(selection, QColor(57, 115, 195, 35))
            painter.setPen(QPen(QColor("#2768be"), 2))
            painter.drawRect(selection)
            if self.mode == "stamp":
                painter.fillRect(QRectF(selection.right() - 5, selection.bottom() - 5, 10, 10), QColor("#2768be"))

    def mousePressEvent(self, event):
        if self.mode not in {"crop", "stamp"} or not self.image_rect().contains(event.position()):
            return
        self.start = self.normalized(event.position())
        if self.mode == "crop":
            self.set_selection((*self.start, .001, .001), True)
        elif self.stamp is not None:
            box = self.display_rect()
            self.close_corner = abs(event.position().x() - box.right()) < 13 and abs(event.position().y() - box.bottom()) < 13 and not box.isEmpty()
            if self.selection is None:
                self.stamp_size(.2)
            x, y, width, height = self.selection
            if not box.contains(event.position()) and not self.close_corner:
                x = min(1. - width, max(0., self.start[0] - width / 2))
                y = min(1. - height, max(0., self.start[1] - height / 2))
                self.set_selection((x, y, width, height), True)
            self.drag_origin = self.selection

    def mouseMoveEvent(self, event):
        if self.start is None or not event.buttons() & Qt.MouseButton.LeftButton:
            return
        x, y = self.normalized(event.position())
        if self.mode == "crop":
            sx, sy = self.start
            self.set_selection((min(sx, x), min(sy, y), abs(x - sx), abs(y - sy)), True)
        elif self.drag_origin is not None:
            ox, oy, width, height = self.drag_origin
            if self.close_corner:
                ratio = self.stamp_ratio()
                width = max(.005, min(x - ox, 1. - ox, (1. - oy) / max(.00001, ratio)))
                self.set_selection((ox, oy, width, width * ratio), True)
            else:
                sx, sy = self.start
                self.set_selection((min(1. - width, max(0., ox + x - sx)), min(1. - height, max(0., oy + y - sy)), width, height), True)

    def mouseReleaseEvent(self, _event):
        self.start = None
        self.drag_origin = None
        self.close_corner = False


class CropDialog(OptionsDialog):
    def __init__(self, parent, source):
        super().__init__(parent, "이미지 자르기", "미리 보기에서 영역을 드래그하거나 아래 픽셀 값을 입력하세요.")
        self.image = core.load_image(source)
        self.canvas = Canvas("crop")
        self.canvas.set_image(self.image)
        self.canvas.set_selection((0., 0., 1., 1.))
        self.layout.insertWidget(1, self.canvas, 1)
        self.values = [spin(0, self.image.width - 1, 0), spin(0, self.image.height - 1, 0), spin(1, self.image.width, self.image.width), spin(1, self.image.height, self.image.height)]
        for name, field in zip(("왼쪽 (px)", "위 (px)", "너비 (px)", "높이 (px)"), self.values):
            self.form.addRow(name, field)
            field.valueChanged.connect(self.from_fields)
        self.format = format_combo()
        self.form.addRow("저장 형식", self.format)
        self.canvas.changed.connect(self.from_canvas)
        self.finish()
        self.resize(700, 630)

    def from_canvas(self, rect):
        for field, value in zip(self.values, (round(rect[0] * self.image.width), round(rect[1] * self.image.height), max(1, round(rect[2] * self.image.width)), max(1, round(rect[3] * self.image.height)))):
            field.blockSignals(True)
            field.setValue(value)
            field.blockSignals(False)

    def from_fields(self):
        x, y, w, h = [field.value() for field in self.values]
        self.values[2].setMaximum(self.image.width - x)
        self.values[3].setMaximum(self.image.height - y)
        w, h = min(w, self.image.width - x), min(h, self.image.height - y)
        self.canvas.set_selection((x / self.image.width, y / self.image.height, w / self.image.width, h / self.image.height))

    def crop(self):
        return tuple(field.value() for field in self.values)


class ImageMergeDialog(OptionsDialog):
    def __init__(self, parent, paths, dpi):
        super().__init__(parent, "이미지 병합", "이미지 순서를 드래그하고 배치와 간격을 지정하세요.")
        self.sizes = {str(path): core.image_dimensions(path) for path in paths}
        self.images = {}
        self.list = ReorderList()
        for path in paths:
            image = core.load_image(path)
            image.thumbnail((1000, 1000), Image.Resampling.LANCZOS)
            self.images[str(path)] = image.copy()
            image.thumbnail((72, 64))
            self.list.append(path.name, str(path), QIcon(image_pixmap(image)))
        self.canvas = Canvas()
        pair = QSplitter()
        pair.addWidget(self.list)
        pair.addWidget(self.canvas)
        pair.setSizes([210, 450])
        self.layout.insertWidget(1, pair, 1)
        self.layout.insertLayout(2, order_controls(self.list))
        self.layout_mode = combo([("가로", "Horizontal"), ("세로", "Vertical"), ("격자", "Grid")])
        self.columns = spin(1, len(paths), min(2, len(paths)))
        self.gap = spin(0, 5000, 10)
        self.dpi = spin(1, 2400, dpi)
        self.format = format_combo(False, ["PNG", "JPG", "TIFF"])
        self.transparent = QCheckBox("투명 배경")
        self.labels = QCheckBox("A, B, C 패널 표시")
        for title, widget in (("배치", self.layout_mode), ("격자 열 수", self.columns), ("간격 (px)", self.gap), ("DPI", self.dpi), ("저장 형식", self.format), ("", self.transparent), ("", self.labels)):
            self.form.addRow(title, widget)
        self.size_label = note("")
        self.layout.addWidget(self.size_label)
        self.finish()
        for widget in (self.layout_mode, self.format):
            widget.currentIndexChanged.connect(self.refresh)
        for widget in (self.columns, self.gap, self.dpi):
            widget.valueChanged.connect(self.refresh)
        for widget in (self.transparent, self.labels):
            widget.toggled.connect(self.refresh)
        model = self.list.model()
        model.rowsMoved.connect(self.refresh)
        model.rowsInserted.connect(self.refresh)
        model.rowsRemoved.connect(self.refresh)
        self.refresh()
        self.resize(730, 650)

    def options(self):
        return dict(layout=self.layout_mode.currentData(), columns=self.columns.value(), gap=self.gap.value(), dpi=self.dpi.value(), transparent=self.transparent.isChecked() and self.format.currentData() != "JPG", labels=self.labels.isChecked(), format=self.format.currentData())

    def refresh(self, *_args):
        options = self.options()
        self.columns.setEnabled(options["layout"] == "Grid")
        self.transparent.setEnabled(options["format"] != "JPG")
        try:
            ordered = self.list.values()
            size, _ = core.merge_layout([self.sizes[path] for path in ordered], options["layout"], options["columns"], options["gap"])
            scale = min(1., 1000 / max(size))
            previews = [core.resized(self.images[path], (max(1, round(self.sizes[path][0] * scale)), max(1, round(self.sizes[path][1] * scale)))) for path in ordered]
            preview = core.merged_image(previews, options["layout"], options["columns"], round(options["gap"] * scale), options["dpi"], options["transparent"], options["labels"])
            self.canvas.set_image(preview)
            self.size_label.setText(f"결과 {size[0]:,} × {size[1]:,} px")
            self.buttons.button(QDialogButtonBox.StandardButton.Save).setEnabled(True)
        except Exception as exc:
            self.size_label.setText(str(exc))
            self.buttons.button(QDialogButtonBox.StandardButton.Save).setEnabled(False)


class PdfMergeDialog(OptionsDialog):
    def __init__(self, parent, paths):
        super().__init__(parent, "PDF 병합", "파일 순서를 드래그해 한 PDF로 저장하세요.")
        self.list = ReorderList()
        for path in paths:
            preview = core.pdf_render(path, 1, 90, 150)
            self.list.append(f"{path.name}   ({core.pdf_page_count(path)}쪽)", str(path), QIcon(image_pixmap(preview)))
        self.layout.addWidget(self.list, 1)
        self.layout.addLayout(order_controls(self.list))
        self.finish()
        self.resize(500, 440)


class PdfEditDialog(OptionsDialog):
    def __init__(self, parent, source):
        super().__init__(parent, "PDF 페이지 편집", "드래그로 순서를 바꾸고, 여러 페이지를 선택하여 회전·삭제·추출할 수 있습니다.")
        self.source = source
        self.count = core.pdf_page_count(source)
        self.list = ReorderList()
        self.preview_images = {}
        self.layout.addWidget(self.list, 1)
        controls = order_controls(self.list, True)
        controls.addWidget(button("↶ 90°", lambda: self.rotate(-90)))
        controls.addWidget(button("↷ 90°", lambda: self.rotate(90)))
        controls.addWidget(button("초기화", self.reset))
        self.layout.addLayout(controls)
        self.extract = False
        self.buttons.addButton("선택 페이지 추출", QDialogButtonBox.ButtonRole.ActionRole).clicked.connect(self.extract_pages)
        self.finish()
        self.reset()
        self.resize(650, 520)

    def reset(self):
        self.list.clear()
        for number in range(1, self.count + 1):
            item = self.list.append(f"{number}쪽", (number, 0))
            if number in self.preview_images:
                item.setIcon(QIcon(image_pixmap(self.preview_images[number])))
        QTimer.singleShot(0, lambda: self.load_thumbnails(1))

    def load_thumbnails(self, number):
        if number > self.count or not self.isVisible():
            return
        if number not in self.preview_images:
            try:
                self.preview_images[number] = core.pdf_render(self.source, number, 96, 140)
            except Exception:
                pass
        if number in self.preview_images:
            for row in range(self.list.count()):
                item = self.list.item(row)
                page, rotation = item.data(Qt.ItemDataRole.UserRole)
                if number == page:
                    item.setIcon(QIcon(image_pixmap(self.preview_images[number].rotate(-rotation, expand=True))))
        QTimer.singleShot(0, lambda: self.load_thumbnails(number + 1))

    def rotate(self, angle):
        for item in self.list.selectedItems():
            number, previous = item.data(Qt.ItemDataRole.UserRole)
            rotation = (previous + angle) % 360
            item.setData(Qt.ItemDataRole.UserRole, (number, rotation))
            item.setText(f"{number}쪽   {rotation}°" if rotation else f"{number}쪽")
            if number in self.preview_images:
                item.setIcon(QIcon(image_pixmap(self.preview_images[number].rotate(-rotation, expand=True))))

    def extract_pages(self):
        if not self.list.selectedItems():
            error(self, "추출할 페이지를 선택하세요.")
            return
        self.extract = True
        self.accept()

    def accept(self):
        if not self.list.count():
            error(self, "저장할 페이지가 없습니다.")
            return
        super().accept()

    def pages(self):
        return [self.list.item(row).data(Qt.ItemDataRole.UserRole) for row in range(self.list.count()) if not self.extract or self.list.item(row).isSelected()]


class SignatureDialog(OptionsDialog):
    def __init__(self, parent, path):
        super().__init__(parent, "서명 추출", "흰색 기준을 조절하여 종이 배경을 제거하고 투명 PNG로 저장하세요.")
        self.source = core.load_image(path)
        self.preview = self.source.copy()
        self.preview.thumbnail((850, 600))
        self.canvas = Canvas()
        self.layout.insertWidget(1, self.canvas, 1)
        self.threshold = spin(56, 255, 220)
        self.trim = QCheckBox("투명 여백 자동 자르기")
        self.trim.setChecked(True)
        self.form.addRow("흰색 기준", self.threshold)
        self.form.addRow("", self.trim)
        self.info = note("")
        self.layout.addWidget(self.info)
        self.buttons.addButton("보관함에 등록", QDialogButtonBox.ButtonRole.ActionRole).clicked.connect(self.register)
        self.finish()
        self.threshold.valueChanged.connect(self.refresh)
        self.trim.toggled.connect(self.refresh)
        self.refresh()
        self.resize(620, 470)

    def refresh(self):
        try:
            self.canvas.set_image(core.signature_image(self.preview, self.threshold.value(), self.trim.isChecked()))
            self.info.setText("투명 배경을 확인하고 저장하세요.")
            self.buttons.button(QDialogButtonBox.StandardButton.Save).setEnabled(True)
        except ValueError as exc:
            self.canvas.set_image(None)
            self.info.setText(str(exc))
            self.buttons.button(QDialogButtonBox.StandardButton.Save).setEnabled(False)

    def register(self):
        name, ok = QInputDialog.getText(self, "서명 등록", "서명 이름")
        if ok:
            result = guarded(self, lambda: core.register_signature(name, core.signature_image(self.source, self.threshold.value(), self.trim.isChecked())))
            if result:
                self.info.setText(f"'{result.stem}' 서명을 보관함에 등록했습니다.")


class SignatureLibraryDialog(QDialog):
    def __init__(self, parent):
        super().__init__(parent)
        self.setWindowTitle("서명 보관함")
        layout = QVBoxLayout(self)
        layout.addWidget(note("등록한 서명은 현재 Mac 계정에 저장됩니다. PDF 서명 삽입에서 바로 불러올 수 있습니다."))
        row = QSplitter()
        self.list = QListWidget()
        self.canvas = Canvas()
        row.addWidget(self.list)
        row.addWidget(self.canvas)
        layout.addWidget(row, 1)
        controls = QHBoxLayout()
        for text, action in (("등록", self.register), ("이름 변경", self.rename), ("삭제", self.delete)):
            controls.addWidget(button(text, action))
        controls.addStretch()
        controls.addWidget(button("닫기", self.accept))
        layout.addLayout(controls)
        self.list.currentItemChanged.connect(self.preview)
        self.refresh()
        self.resize(590, 350)

    def current(self):
        item = self.list.currentItem()
        return Path(item.data(Qt.ItemDataRole.UserRole)) if item else None

    def refresh(self, selected=None):
        self.list.clear()
        for path in core.signatures():
            item = QListWidgetItem(path.stem)
            item.setData(Qt.ItemDataRole.UserRole, str(path))
            self.list.addItem(item)
            if selected == path:
                self.list.setCurrentItem(item)
        if self.list.count() and self.list.currentRow() < 0:
            self.list.setCurrentRow(0)
        if not self.list.count():
            self.canvas.set_image(None)

    def preview(self, *_args):
        path = self.current()
        if path:
            self.canvas.set_image(guarded(self, lambda: core.load_image(path)))

    def register(self):
        filename, _ = QFileDialog.getOpenFileName(self, "서명 이미지 선택", filter="이미지 (*.png *.jpg *.jpeg *.tif *.tiff *.bmp *.heic)")
        if not filename:
            return
        name, ok = QInputDialog.getText(self, "서명 등록", "이름", text=Path(filename).stem)
        if ok:
            result = guarded(self, lambda: core.register_signature(name, core.load_image(Path(filename))))
            if result:
                self.refresh(result)

    def rename(self):
        path = self.current()
        if not path:
            return
        name, ok = QInputDialog.getText(self, "이름 변경", "새 이름", text=path.stem)
        if ok:
            result = guarded(self, lambda: core.rename_signature(path, name))
            if result:
                self.refresh(result)

    def delete(self):
        path = self.current()
        if path and QMessageBox.question(self, "서명 삭제", f"'{path.stem}' 등록 서명을 삭제할까요?") == QMessageBox.StandardButton.Yes:
            guarded(self, path.unlink)
            self.refresh()


class PdfSignDialog(OptionsDialog):
    def __init__(self, parent, pdf, signature=None):
        super().__init__(parent, "PDF 서명 삽입", "페이지를 클릭하여 서명을 놓고 드래그로 이동하세요. 모서리 또는 크기 막대로 조절할 수 있습니다.")
        self.source = pdf
        self.count = core.pdf_page_count(pdf)
        self.signature = None
        self.placements = {}
        self.current_page = 1
        self.canvas = Canvas("stamp")
        self.layout.insertWidget(1, self.canvas, 1)
        self.page = spin(1, self.count, 1)
        self.form.addRow(f"페이지 (총 {self.count}쪽)", self.page)
        self.registered = QComboBox()
        self.registered.addItem("등록 서명 선택", "")
        for path in core.signatures():
            self.registered.addItem(path.stem, str(path))
        self.form.addRow("등록 서명", self.registered)
        self.choose = button("서명 파일 불러오기", self.choose_signature)
        self.form.addRow("파일", self.choose)
        self.size = QSlider(Qt.Orientation.Horizontal)
        self.size.setRange(1, 100)
        self.size.setValue(20)
        self.form.addRow("크기", self.size)
        self.form.addRow("", button("이 페이지 서명 삭제", self.remove))
        self.info = note("")
        self.layout.addWidget(self.info)
        self.finish()
        self.page.valueChanged.connect(self.show_page)
        self.registered.currentIndexChanged.connect(self.load_registered)
        self.canvas.changed.connect(self.on_placement)
        self.size.valueChanged.connect(self.resize_stamp)
        self.show_page(1)
        if signature:
            self.load_signature(signature)
        self.resize(690, 780)

    def choose_signature(self):
        filename, _ = QFileDialog.getOpenFileName(self, "서명 이미지 선택", filter="이미지 (*.png *.jpg *.jpeg *.tif *.tiff *.bmp *.heic)")
        if filename:
            guarded(self, lambda: self.load_signature(Path(filename)))

    def load_registered(self):
        value = self.registered.currentData()
        if value:
            guarded(self, lambda: self.load_signature(Path(value)))

    def load_signature(self, path):
        self.signature = core.load_image(Path(path))
        self.canvas.set_stamp(self.signature)
        self.choose.setText(Path(path).name)
        # Preserve each placement, adapting it to a replacement signature's aspect ratio.
        with core.pdfium.PdfDocument(str(self.source)) as document:
            for number, (x, y, width, _height) in self.placements.items():
                page = document[number - 1]
                try:
                    page_width, page_height = page.get_size()
                finally:
                    page.close()
                ratio = self.signature.height / self.signature.width * page_width / page_height
                width = min(width, 1., 1. / ratio)
                height = width * ratio
                self.placements[number] = (min(x, 1. - width), min(y, 1. - height), width, height)
        self.canvas.set_selection(self.placements.get(self.current_page))
        if self.current_page not in self.placements:
            self.canvas.stamp_size(.2)
        self.update_status()

    def show_page(self, page):
        self.current_page = page
        try:
            self.canvas.set_image(core.pdf_render(self.source, page, 144, 1400))
            self.canvas.set_selection(self.placements.get(page))
            if self.canvas.selection:
                self.size.blockSignals(True)
                self.size.setValue(round(self.canvas.selection[2] * 100))
                self.size.blockSignals(False)
        except Exception as exc:
            error(self, exc)
        self.update_status()

    def on_placement(self, rect):
        if self.signature is None or rect is None:
            return
        self.placements[self.current_page] = rect
        self.size.blockSignals(True)
        self.size.setValue(round(rect[2] * 100))
        self.size.blockSignals(False)
        self.update_status()

    def resize_stamp(self, width):
        if self.signature is not None:
            self.canvas.stamp_size(width / 100.)

    def remove(self):
        self.placements.pop(self.current_page, None)
        self.canvas.set_selection(None)
        self.update_status()

    def update_status(self):
        self.info.setText(f"서명을 배치한 페이지 {len(self.placements)}개")
        self.buttons.button(QDialogButtonBox.StandardButton.Save).setEnabled(bool(self.placements) and self.signature is not None)

    def placement_list(self):
        return [(page, *rect) for page, rect in sorted(self.placements.items())]


class JobSignals(QObject):
    started = Signal(int, int, str)
    finished = Signal(list, list, bool)


class Job(QRunnable):
    def __init__(self, operations):
        super().__init__()
        self.operations = operations
        self.signals = JobSignals()
        self.cancelled = threading.Event()

    @Slot()
    def run(self):
        results, errors = [], []
        for index, (name, operation) in enumerate(self.operations, 1):
            if self.cancelled.is_set():
                break
            self.signals.started.emit(index, len(self.operations), name)
            try:
                output = operation()
                results.extend(output if isinstance(output, list) else [output])
            except Exception as exc:
                errors.append(f"{name} — {exc}")
        self.signals.finished.emit([str(path) for path in results], errors, self.cancelled.is_set())


class BackgroundSignals(QObject):
    finished = Signal(object, str)


class UpdateSignals(QObject):
    progress = Signal(int)
    finished = Signal(object, str)


class UpdateTask(QRunnable):
    def __init__(self, operation):
        super().__init__()
        self.operation = operation
        self.signals = UpdateSignals()
        self.cancelled = threading.Event()

    def run(self):
        try:
            self.signals.finished.emit(self.operation(self.signals.progress.emit, self.cancelled), "")
        except Exception as exc:
            self.signals.finished.emit(None, str(exc))


class UpdateDialog(QDialog):
    def __init__(self, parent, release, bundle, install):
        super().__init__(parent)
        self.setWindowTitle("Fanak 업데이트")
        self.resize(460, 360)
        self.release, self.bundle, self.install = release, bundle, install
        self.task, self.work, self.installing = None, None, False
        layout = QVBoxLayout(self)
        layout.addWidget(QLabel(f"Fanak {release.version} 업데이트"))
        layout.addWidget(note(f"현재 {core.APP_VERSION} · 다운로드 {release.size / 1048576:.0f} MB"))
        notes = QTextEdit(); notes.setReadOnly(True); notes.setPlainText(release.notes); layout.addWidget(notes, 1)
        self.status = note("환경설정과 서명을 유지하며 앱을 재시작합니다."); layout.addWidget(self.status)
        self.progress = QProgressBar(); self.progress.hide(); layout.addWidget(self.progress)
        row = QHBoxLayout(); row.addStretch()
        self.action = button("다운로드 및 설치", self.begin); self.later = button("나중에", self.reject)
        row.addWidget(self.action); row.addWidget(self.later); layout.addLayout(row)

    def begin(self):
        if self.work is not None:
            self.finish_install()
            return
        self.action.setEnabled(False); self.later.setText("취소")
        self.progress.setRange(0, 100); self.progress.setValue(0); self.progress.show()
        self.status.setText("업데이트 다운로드 중…")
        self.task = UpdateTask(lambda progress, cancel: updates.prepare(self.release, self.bundle, progress, cancel))
        self.task.signals.progress.connect(self.report)
        self.task.signals.finished.connect(self.ready)
        QThreadPool.globalInstance().start(self.task)

    def report(self, value):
        if value < 0:
            self.progress.setRange(0, 0)
            self.status.setText("체크섬과 설치 파일 확인 중…")
        else:
            percent = int(value * 100 / self.release.size)
            self.progress.setValue(percent)
            self.status.setText(f"다운로드 중 {percent}%")

    def ready(self, work, message):
        cancelled = self.task.cancelled.is_set()
        self.task = None
        self.progress.hide(); self.action.setEnabled(True); self.later.setText("나중에")
        if cancelled or message:
            if work:
                shutil.rmtree(work, ignore_errors=True)
            self.status.setText("다운로드를 취소했습니다." if cancelled else message)
            return
        self.work = work
        self.action.setText("설치 및 재시작")
        self.finish_install()

    def finish_install(self):
        try:
            self.installing = True
            if not self.install(self.work):
                self.installing = False
                self.status.setText("진행 중인 변환을 마친 뒤 설치를 눌러 주세요.")
            else:
                self.accept()
        except Exception as exc:
            self.installing = False
            self.status.setText(str(exc))

    def reject(self):
        if self.task:
            self.task.cancelled.set()
            self.status.setText("취소 중…")
            return
        if self.work and not self.installing:
            shutil.rmtree(self.work, ignore_errors=True)
            self.work = None
        super().reject()

    def closeEvent(self, event):
        if self.task:
            self.reject(); event.ignore()
        else:
            self.reject(); event.accept()


class BackgroundJob(QRunnable):
    def __init__(self, path):
        super().__init__()
        self.path = path
        self.signals = BackgroundSignals()

    def run(self):
        try:
            self.signals.finished.emit(advanced.background_image(self.path), "")
        except Exception as exc:
            self.signals.finished.emit(None, str(exc))


class BackgroundDialog(OptionsDialog):
    def __init__(self, parent, source):
        super().__init__(parent, "AI 배경 제거", "피사체를 분리하여 투명 PNG로 저장합니다.")
        self.image = None
        self.canvas = Canvas()
        self.layout.insertWidget(1, self.canvas, 1)
        self.trim = QCheckBox("투명 여백 자동 자르기")
        self.trim.setChecked(True)
        self.form.addRow("", self.trim)
        self.info = note("AI 피사체 분석 중…")
        self.layout.addWidget(self.info)
        self.finish()
        self.buttons.button(QDialogButtonBox.StandardButton.Save).setEnabled(False)
        self.trim.toggled.connect(self.refresh)
        self.resize(620, 480)
        self.job = BackgroundJob(source)
        self.job.signals.finished.connect(self.ready)
        QThreadPool.globalInstance().start(self.job)

    def ready(self, image, message):
        self.image = image
        if message:
            self.info.setText(message)
        else:
            self.refresh()
            self.buttons.button(QDialogButtonBox.StandardButton.Save).setEnabled(True)

    def refresh(self):
        if self.image is None:
            return
        output = advanced.trim_background(self.image) if self.trim.isChecked() else self.image
        thumbnail = output.copy()
        thumbnail.thumbnail((900, 700))
        self.canvas.set_image(thumbnail)
        self.info.setText(f"투명 PNG · {output.width} × {output.height} px")


class ProgressRing(QWidget):
    def __init__(self):
        super().__init__()
        self.setFixedSize(28, 28)
        self.angle = 0
        self.timer = QTimer(self)
        self.timer.setInterval(40)
        self.timer.timeout.connect(self.advance)
        self.hide()

    def advance(self):
        self.angle = (self.angle + 12) % 360
        self.update()

    def running(self, active):
        self.setVisible(active)
        if active:
            self.timer.start()
        else:
            self.timer.stop()

    def paintEvent(self, event):
        painter = QPainter(self)
        painter.setRenderHint(QPainter.RenderHint.Antialiasing)
        painter.setPen(QPen(QColor("#cbd9e6"), 3))
        painter.drawEllipse(QRectF(4, 4, 20, 20))
        pen = QPen(QColor("#ed8b31"), 3)
        pen.setCapStyle(Qt.PenCapStyle.RoundCap)
        painter.setPen(pen)
        painter.drawArc(QRectF(4, 4, 20, 20), self.angle * 16, 110 * 16)


class OcrDialog(OptionsDialog):
    def __init__(self, parent, paths):
        super().__init__(parent, "텍스트 인식 (OCR)", "macOS의 글자 인식 언어를 선택하세요. 모든 처리는 이 Mac에서 진행됩니다.")
        self.paths = paths
        languages = core.ocr_languages()
        self.language = combo([("자동 (한국어·영어)", "")] + [(tag, tag) for tag in languages])
        self.form.addRow("인식 언어", self.language)
        self.text = QTextEdit()
        self.text.setPlaceholderText("인식한 내용을 이곳에서 편집할 수 있습니다.")
        self.previewed = False
        self.job = None
        if len(paths) == 1:
            self.layout.addWidget(self.text, 1)
            row = QHBoxLayout()
            self.recognize = button("텍스트 인식", self.preview)
            row.addWidget(self.recognize)
            row.addWidget(button("복사", self.copy))
            row.addStretch()
            self.layout.addLayout(row)
        else:
            self.layout.addWidget(note(f"선택한 이미지 {len(paths)}개를 각각 TXT 파일로 저장합니다."))
        self.finish()
        self.resize(580, 450 if len(paths) == 1 else 200)

    def preview(self):
        if self.job is not None:
            return
        path, language = self.paths[0], self.language.currentData()
        self.recognize.setEnabled(False)
        self.buttons.button(QDialogButtonBox.StandardButton.Save).setEnabled(False)
        self.job = Job([(path.name, lambda: core.ocr_text(core.load_image(path), language))])
        self.job.signals.finished.connect(self.preview_done)
        QThreadPool.globalInstance().start(self.job)

    def preview_done(self, results, errors, _cancelled):
        self.job = None
        self.recognize.setEnabled(True)
        self.buttons.button(QDialogButtonBox.StandardButton.Save).setEnabled(True)
        if errors:
            error(self, "\n".join(errors))
        else:
            self.text.setPlainText(results[0] if results else "")
            self.previewed = True

    def copy(self):
        QApplication.clipboard().setText(self.text.toPlainText())

    def edited(self):
        return self.text.toPlainText() if self.previewed else None


class HotkeyCaptureDialog(QDialog):
    """Capture one simultaneous keyboard chord instead of a sequence of shortcuts."""

    INSTRUCTIONS = "원하는 키를 함께 누른 뒤 놓으세요. 최대 3개까지 지정하며 Esc로 취소할 수 있습니다."

    def __init__(self, parent=None):
        super().__init__(parent)
        self.setWindowTitle("메뉴 호출 키 변경")
        self.setModal(True)
        self.setMinimumWidth(390)
        self.result_keys = None
        self.pressed = {}
        self.invalid = False
        self.monitor = None
        self.filter_installed = False
        layout = QVBoxLayout(self)
        self.instructions = note(self.INSTRUCTIONS)
        self.preview = QLabel("키를 눌러 주세요")
        self.preview.setAlignment(Qt.AlignmentFlag.AlignCenter)
        self.preview.setStyleSheet("font-size: 20px; font-weight: 600; padding: 18px; background: white; border: 1px solid #cfd8e4; border-radius: 8px;")
        layout.addWidget(self.instructions)
        layout.addWidget(self.preview)
        cancel = button("취소", self.reject)
        cancel.setAutoDefault(False)
        layout.addWidget(cancel, 0, Qt.AlignmentFlag.AlignRight)
        self.setFocusPolicy(Qt.FocusPolicy.StrongFocus)

    def showEvent(self, event):
        super().showEvent(event)
        self.setFocus()
        if not self.filter_installed:
            QApplication.instance().installEventFilter(self)
            self.filter_installed = True
        # A native local monitor captures command, function and modifier keys before menu shortcuts or IME handling.
        if sys.platform == "darwin" and QApplication.platformName() == "cocoa" and self.monitor is None:
            from AppKit import NSEvent, NSEventMaskKeyDown, NSEventMaskKeyUp, NSEventMaskFlagsChanged
            self.monitor = NSEvent.addLocalMonitorForEventsMatchingMask_handler_(
                NSEventMaskKeyDown | NSEventMaskKeyUp | NSEventMaskFlagsChanged, self.native_event)

    def hideEvent(self, event):
        if self.monitor is not None:
            from AppKit import NSEvent
            NSEvent.removeMonitor_(self.monitor)
            self.monitor = None
        if self.filter_installed:
            QApplication.instance().removeEventFilter(self)
            self.filter_installed = False
        super().hideEvent(event)

    def native_event(self, event):
        if not self.isVisible():
            return event
        from AppKit import NSEventTypeKeyDown, NSEventTypeKeyUp, NSEventTypeFlagsChanged

        code, flags = int(event.keyCode()), int(event.modifierFlags())
        event_type = event.type()
        if event_type == NSEventTypeFlagsChanged:
            group = MODIFIER_CODES.get(code, code)
            if group not in MODIFIER_FLAGS:
                self.record_press(code, "", flags)
            elif flags & MODIFIER_FLAGS[group]:
                self.record_press(code, "", flags)
            else:
                self.record_release(code)
        elif event_type == NSEventTypeKeyDown and not event.isARepeat():
            self.record_press(code, native_key_label(code, str(event.charactersIgnoringModifiers() or "")), flags)
        elif event_type == NSEventTypeKeyUp:
            self.record_release(code)
        # Do not execute captured keys as application or menu commands.
        return None

    def eventFilter(self, watched, event):
        if not self.isVisible() or event.type() not in (QEvent.Type.ShortcutOverride, QEvent.Type.KeyPress, QEvent.Type.KeyRelease):
            return super().eventFilter(watched, event)
        event.accept()
        if event.type() == QEvent.Type.ShortcutOverride or event.isAutoRepeat():
            return True
        key = event.key()
        if key == Qt.Key.Key_Escape:
            self.reject()
            return True
        if sys.platform == "darwin" and QApplication.platformName() == "cocoa":
            code, flags = int(event.nativeVirtualKey()), int(event.nativeModifiers())
            label = native_key_label(code, event.text())
        else:
            # This also allows the offscreen development interface to exercise the same capture rules.
            names = {name: code for code, name in KEY_NAMES.items()}
            key_names = {Qt.Key.Key_Control: (55, "⌘"), Qt.Key.Key_Meta: (59, "⌃"), Qt.Key.Key_Shift: (56, "⇧"),
                         Qt.Key.Key_Alt: (58, "⌥"), Qt.Key.Key_CapsLock: (57, "Caps Lock"), Qt.Key.Key_Backspace: (51, "Delete"),
                         Qt.Key.Key_Delete: (117, "Forward Delete"), Qt.Key.Key_QuoteLeft: (50, "`"), Qt.Key.Key_Left: (123, "←"),
                         Qt.Key.Key_Right: (124, "→"), Qt.Key.Key_Down: (125, "↓"), Qt.Key.Key_Up: (126, "↑")}
            label = QKeySequence(key).toString(QKeySequence.SequenceFormat.PortableText)
            code, label = key_names.get(key, (names.get(label, -1), label))
            flags = 0
            modifiers = event.modifiers()
            for qt_flag, code_flag in ((Qt.KeyboardModifier.ControlModifier, 55), (Qt.KeyboardModifier.ShiftModifier, 56),
                                       (Qt.KeyboardModifier.AltModifier, 58), (Qt.KeyboardModifier.MetaModifier, 59)):
                if modifiers & qt_flag:
                    flags |= MODIFIER_FLAGS[code_flag]
        if event.type() == QEvent.Type.KeyPress:
            self.record_press(code, label, flags)
        else:
            self.record_release(code)
        return True

    def record_press(self, code, label, flags=0):
        if code == 53:
            self.reject()
            return
        if self.invalid:
            return
        try:
            for modifier, flag in MODIFIER_FLAGS.items():
                if flags & flag:
                    self.pressed[modifier] = key_binding(modifier, "")
            key = key_binding(code, label)
            self.pressed[key.code] = key
            keys = normalize_keys(self.pressed.values())
        except ValueError as exc:
            self.pressed.clear()
            self.invalid = True
            self.instructions.setText(str(exc) + " 키를 놓고 다시 입력하세요.")
            self.preview.setText("다시 입력")
            return
        self.instructions.setText(self.INSTRUCTIONS)
        self.preview.setText(hotkey_label(keys))

    def record_release(self, _code):
        if self.invalid:
            self.invalid = False
            self.instructions.setText(self.INSTRUCTIONS)
            self.preview.setText("키를 눌러 주세요")
        elif MODIFIER_CODES.get(_code, _code) in self.pressed:
            self.result_keys = normalize_keys(self.pressed.values())
            self.accept()


def hotkey_field(parent, keys):
    """Keep capture edits local to the settings dialog until the user saves."""
    container = QWidget(parent)
    layout = QHBoxLayout(container)
    layout.setContentsMargins(0, 0, 0, 0)
    container.keys = keys
    display = QLabel(hotkey_label(keys))
    display.setObjectName("section")
    display.setWordWrap(True)
    layout.addWidget(display, 1)

    def assign(keys):
        container.keys = keys
        display.setText(hotkey_label(keys))

    def capture():
        dialog = HotkeyCaptureDialog(parent)
        if dialog.exec() and dialog.result_keys is not None:
            assign(dialog.result_keys)

    layout.addWidget(button("변경", capture))
    layout.addWidget(button("기본값", lambda: assign(default_keys())))
    return container


def read_settings():
    try:
        data = json.loads((core.app_data() / "settings.json").read_text(encoding="utf-8"))
        if not isinstance(data, dict):
            raise ValueError("설정 형식이 올바르지 않습니다.")
        return {"dpi": max(1, min(2400, int(data.get("dpi", 300)))), "notifications": bool(data.get("notifications", True)), "hotkey": bool(data.get("hotkey", True)), "hotkey_keys": serialize_keys(saved_keys(data)), "auto_check_updates": bool(data.get("auto_check_updates", True))}
    except (OSError, ValueError, TypeError):
        return {"dpi": 300, "notifications": True, "hotkey": True, "hotkey_keys": serialize_keys(default_keys()), "auto_check_updates": True}


def save_settings(data):
    folder = core.app_data()
    folder.mkdir(parents=True, exist_ok=True)
    temporary = folder / "settings.tmp"
    temporary.write_text(json.dumps(data, ensure_ascii=False), encoding="utf-8")
    os.replace(temporary, folder / "settings.json")


def launch_agent_path():
    return Path.home() / "Library" / "LaunchAgents" / "com.bong15.fanak.plist"


def configure_autostart(enabled):
    if sys.platform != "darwin" or not getattr(sys, "frozen", False):
        return
    path = launch_agent_path()
    if not enabled:
        path.unlink(missing_ok=True)
        return
    bundle = Path(sys.executable).resolve().parent.parent.parent
    if bundle.suffix != ".app":
        raise ValueError("응용 프로그램 폴더에 Fanak.app을 설치한 뒤 설정해 주세요.")
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(plistlib.dumps({"Label": "com.bong15.fanak", "ProgramArguments": ["/usr/bin/open", "-a", str(bundle)], "RunAtLoad": True}))


class FanakWindow(QMainWindow):
    def __init__(self):
        super().__init__()
        self.setWindowTitle(f"Fanak · {core.APP_VERSION}")
        self.resize(870, 650)
        self.setMinimumSize(680, 530)
        self.setWindowIcon(QIcon(str(core.resource("Fanak.png"))))
        self.settings = read_settings()
        self.job = None
        self.update_task = None
        self.update_dialog = None
        self.update_timer = QTimer(self)
        self.update_timer.setInterval(5000)
        self.update_timer.timeout.connect(self.automatic_update)
        self.outputs = []
        self.tray = None
        self.hotkey_monitor = None
        self.palette = QuickDropPalette()
        self.palette.dropped.connect(self.quick_drop)
        self.drag_hotkey = DragHotkey()
        self.native_input = None
        self.hotkey_timer = QTimer(self)
        self.hotkey_timer.setTimerType(Qt.TimerType.PreciseTimer)
        self.hotkey_timer.setInterval(25)
        self.hotkey_timer.timeout.connect(self.poll_hotkey)
        QApplication.instance().aboutToQuit.connect(self.stop_hotkey)
        try:
            if sys.platform == "darwin":
                self.native_input = MacInput()
        except (OSError, AttributeError):
            pass
        self.setAcceptDrops(True)
        self.build()
        self.build_menu()
        self.configure_hotkey()

    def build(self):
        base = QWidget()
        self.setCentralWidget(base)
        layout = QVBoxLayout(base)
        layout.setContentsMargins(24, 24, 24, 18)
        header = QHBoxLayout()
        title = QLabel("Fanak")
        title.setObjectName("title")
        icon = QLabel()
        icon.setPixmap(QPixmap(str(core.resource("Fanak.png"))).scaled(42, 42, Qt.AspectRatioMode.KeepAspectRatio, Qt.TransformationMode.SmoothTransformation))
        header.addWidget(icon)
        header.addWidget(title)
        header.addStretch()
        header.addWidget(button("서명 보관함", lambda: SignatureLibraryDialog(self).exec()))
        header.addWidget(button("설정", self.open_settings))
        layout.addLayout(header)
        layout.addWidget(note("Finder에서 파일을 끌어오거나 파일 선택을 누르세요. 결과는 원본과 같은 폴더에 저장됩니다."))
        splitter = QSplitter()
        files_panel = QWidget()
        left = QVBoxLayout(files_panel)
        left.setContentsMargins(0, 0, 12, 0)
        files_header = QHBoxLayout()
        self.file_count = QLabel("선택 파일 0개")
        self.file_count.setObjectName("section")
        files_header.addWidget(self.file_count)
        files_header.addStretch()
        files_header.addWidget(button("파일 선택", self.choose_files))
        left.addLayout(files_header)
        self.files = FileList()
        self.files.setObjectName("fileList")
        self.files.files_dropped.connect(self.add_files)
        left.addWidget(self.files, 1)
        controls = order_controls(self.files, True)
        controls.addWidget(button("전체 비우기", self.files.clear))
        left.addLayout(controls)
        splitter.addWidget(files_panel)
        right = QWidget()
        right_layout = QVBoxLayout(right)
        right_layout.setContentsMargins(8, 0, 0, 0)
        self.action_buttons = {}
        groups = [
            ("이미지", [("PNG", "PNG"), ("JPG", "JPG"), ("TIFF", "TIFF"), ("BMP", "BMP"), ("GIF", "GIF"), ("WEBP", "WebP"), ("HEIC", "HEIC"), ("HALF", "50% 축소"), ("BACKGROUND", "AI 배경 제거"), ("CROP", "자르기"), ("DPI", "DPI 변경"), ("RESIZE", "크기 조절"), ("IMGCOMPRESS", "이미지 압축"), ("OCR", "OCR"), ("IMGMERGE", "이미지 병합"), ("SIGNATURE", "서명 추출")]),
            ("PDF", [("PDF", "PDF 만들기"), ("MERGE", "PDF 병합"), ("PDFEDIT", "페이지 편집"), ("COMPRESS", "PDF 압축"), ("PDFSIGN", "서명 삽입"), ("PDFIMAGE", "PDF → 이미지"), ("PDFDOCX", "PDF → Word"), ("PDFTXT", "PDF → TXT"), ("PDFSPLIT", "페이지 분할")]),
            ("동영상 · 오디오", [(action, ACTION_LABELS.get(action, action)) for action in ("MP4", "MOV", "WEBM", "MP3", "WAV", "VIDGIF", "FRAME", "HD720", "HD1080", "VIDCOMPRESS", "MUTE")]),
            ("문서", [("MD", "Markdown"), ("DOCPDF", "문서 → PDF"), ("DOCX", "한글 → Word"), ("HWP", "Word → 한글"), ("XLSX", "표 → Excel")]),
        ]
        for title, actions in groups:
            card = QGroupBox(title)
            grid = QGridLayout(card)
            for index, (code, title) in enumerate(actions):
                action_button = button(title, lambda _checked=False, code=code: self.select_action(code))
                action_button.setMinimumHeight(38)
                self.action_buttons[code] = action_button
                grid.addWidget(action_button, index // 3, index % 3)
            right_layout.addWidget(card)
        right_layout.addStretch()
        scroll = QScrollArea()
        scroll.setFrameShape(QFrame.Shape.NoFrame)
        scroll.setWidgetResizable(True)
        scroll.setWidget(right)
        splitter.addWidget(scroll)
        splitter.setSizes([325, 520])
        layout.addWidget(splitter, 1)
        self.status = note("파일을 선택하면 사용할 수 있는 기능이 활성화됩니다.")
        layout.addWidget(self.status)
        footer = QHBoxLayout()
        self.progress = QProgressBar()
        self.progress.setVisible(False)
        self.progress_ring = ProgressRing()
        self.cancel = button("취소", self.cancel_job)
        self.cancel.setVisible(False)
        self.open_output = button("결과 열기", self.show_output)
        self.open_folder = button("폴더 열기", self.show_folder)
        self.open_output.setEnabled(False)
        self.open_folder.setEnabled(False)
        footer.addWidget(self.progress_ring)
        footer.addWidget(self.progress, 1)
        footer.addStretch()
        footer.addWidget(self.cancel)
        footer.addWidget(self.open_output)
        footer.addWidget(self.open_folder)
        layout.addLayout(footer)
        model = self.files.model()
        model.rowsInserted.connect(self.refresh_actions)
        model.rowsRemoved.connect(self.refresh_actions)
        model.rowsMoved.connect(self.refresh_actions)
        self.refresh_actions()

    def build_menu(self):
        file_menu = self.menuBar().addMenu("파일")
        file_menu.addAction("파일 선택", self.choose_files, QKeySequence.StandardKey.Open)
        file_menu.addAction("서명 보관함", lambda: SignatureLibraryDialog(self).exec())
        file_menu.addAction("업데이트 확인", lambda: self.check_updates(True))
        settings = file_menu.addAction("설정", self.open_settings)
        settings.setMenuRole(QAction.MenuRole.PreferencesRole)
        file_menu.addAction("종료", QApplication.instance().quit, QKeySequence.StandardKey.Quit)
        if QSystemTrayIcon.isSystemTrayAvailable():
            self.tray = QSystemTrayIcon(self.windowIcon(), self)
            self.tray.setToolTip("Fanak")
            menu = QMenu()
            menu.addAction("Fanak 열기", self.show_at_cursor)
            menu.addAction("파일 선택", self.choose_files)
            menu.addAction("서명 보관함", lambda: SignatureLibraryDialog(self).exec())
            menu.addAction("설정", self.open_settings)
            menu.addAction("업데이트 확인", lambda: self.check_updates(True))
            menu.addSeparator()
            menu.addAction("종료", QApplication.instance().quit)
            self.tray.setContextMenu(menu)
            self.tray.activated.connect(lambda reason: self.show_at_cursor() if reason == QSystemTrayIcon.ActivationReason.Trigger else None)
            self.tray.show()

    def automatic_update(self):
        self.update_timer.setInterval(8 * 60 * 60 * 1000)
        if self.settings["auto_check_updates"] and QApplication.activeModalWidget() is None:
            self.check_updates(False)

    def check_updates(self, manual):
        if self.update_task or self.update_dialog:
            return
        if not manual and not getattr(sys, "frozen", False):
            return
        self.update_task = UpdateTask(lambda _progress, _cancel: updates.check())
        self.update_task.signals.finished.connect(lambda release, message: self.update_checked(release, message, manual))
        QThreadPool.globalInstance().start(self.update_task)

    def update_checked(self, release, message, manual):
        self.update_task = None
        if message:
            if manual: error(self, message)
            return
        if release is None:
            if manual: QMessageBox.information(self, "Fanak 업데이트", "현재 최신 버전입니다.")
            return
        if not manual and QApplication.activeModalWidget() is not None:
            return
        bundle = Path(sys.executable).resolve().parent.parent.parent
        self.update_dialog = UpdateDialog(self, release, bundle, lambda work: self.install_update(bundle, work))
        self.update_dialog.exec()
        self.update_dialog = None

    def install_update(self, bundle, work):
        if self.job is not None:
            return False
        save_settings(self.settings)
        updates.start_installer(bundle, work)
        QApplication.instance().quit()
        return True

    def configure_hotkey(self):
        self.stop_hotkey()
        self.registered_keys = saved_keys(self.settings)
        if not self.settings["hotkey"] or self.native_input is None:
            return
        self.hotkey_timer.start()
        # Native mouse events wake the monitor promptly during Finder drag tracking.
        # The timer also handles holding a chord before starting the drag.
        if sys.platform == "darwin" and QApplication.platformName() == "cocoa":
            from AppKit import NSEvent, NSEventMaskLeftMouseDown, NSEventMaskLeftMouseDragged, NSEventMaskLeftMouseUp
            self.hotkey_monitor = NSEvent.addGlobalMonitorForEventsMatchingMask_handler_(
                NSEventMaskLeftMouseDown | NSEventMaskLeftMouseDragged | NSEventMaskLeftMouseUp,
                lambda _event: self.poll_hotkey())

    def stop_hotkey(self):
        self.hotkey_timer.stop()
        self.drag_hotkey.reset()
        if self.hotkey_monitor is not None:
            from AppKit import NSEvent
            NSEvent.removeMonitor_(self.hotkey_monitor)
            self.hotkey_monitor = None

    def poll_hotkey(self):
        if not self.settings["hotkey"] or self.native_input is None:
            return
        position = QCursor.pos()
        if self.drag_hotkey.check(self.native_input.left_down(), (position.x(), position.y()), self.native_input.is_finder,
                                  lambda: self.native_input.chord_down(self.registered_keys)):
            self.palette.open_near_cursor()

    def closeEvent(self, event):
        if self.tray is not None and self.tray.isVisible():
            event.ignore()
            self.hide()
        else:
            super().closeEvent(event)

    def show_at_cursor(self):
        position = QCursor.pos()
        screen = QApplication.screenAt(position)
        if screen is not None:
            available = screen.availableGeometry()
            x = max(available.left(), min(position.x() - self.width() // 2, available.right() - self.width()))
            y = max(available.top(), min(position.y() - 70, available.bottom() - self.height()))
            self.move(x, y)
        self.showNormal()
        self.raise_()
        self.activateWindow()

    def quick_drop(self, action, filenames):
        self.palette.hide()
        if filenames and self.job is None:
            self.files.clear()
            self.add_files(filenames)
        self.show_at_cursor()
        if action == "PDF" and self.action_buttons["DOCPDF"].isEnabled():
            action = "DOCPDF"
        if action in self.action_buttons and self.action_buttons[action].isEnabled():
            self.select_action(action)

    def dragEnterEvent(self, event):
        if event.mimeData().hasUrls():
            event.acceptProposedAction()

    def dropEvent(self, event):
        self.add_files([url.toLocalFile() for url in event.mimeData().urls() if url.isLocalFile()])
        event.acceptProposedAction()

    def choose_files(self):
        self.show()
        paths, _ = QFileDialog.getOpenFileNames(self, "변환할 파일 선택")
        self.add_files(paths)

    def add_files(self, filenames):
        existing = set(self.files.values())
        skipped = []
        for filename in filenames:
            path = Path(filename).resolve()
            if path.is_file() and path.suffix.lower() in core.IMAGE_EXTS | core.DOCUMENT_EXTS | advanced.VIDEO_EXTS | advanced.AUDIO_EXTS | {".pdf"}:
                if str(path) not in existing:
                    self.files.append(path.name, str(path))
                    existing.add(str(path))
            else:
                skipped.append(path.name)
        if skipped:
            self.status.setText("지원하지 않는 파일: " + ", ".join(skipped))
        self.refresh_actions()

    def paths(self):
        return [Path(value) for value in self.files.values()]

    def refresh_actions(self, *_args):
        paths = self.paths()
        count = len(paths)
        enabled = available_actions(paths)
        self.file_count.setText(f"선택 파일 {count}개")
        for action, widget in self.action_buttons.items():
            widget.setEnabled(action in enabled and self.job is None)

    def select_action(self, action):
        guarded(self, lambda: self._select_action(action))

    def _select_action(self, action):
        paths = self.paths()
        if not paths or self.job is not None:
            return
        if action == "BACKGROUND" and len(paths) == 1:
            dialog = BackgroundDialog(self, paths[0])
            if dialog.exec() and dialog.image is not None:
                image, trim = dialog.image, dialog.trim.isChecked()
                self.batch(paths, lambda path: advanced.save_background(path, image, trim))
        elif action == "PDFDOCX":
            dialog = OptionsDialog(self, "PDF → Word", "편집과 원본 레이아웃 보존 중 저장 방식을 선택하세요.")
            mode = combo([("편집 가능한 Word", "PDFDOCX"), ("원본 레이아웃 보존 (페이지 이미지)", "PDFLAYOUT")])
            dialog.form.addRow("저장 방식", mode)
            dialog.layout.addWidget(note("편집 가능한 Word는 단·표의 읽는 순서를 복원하고 셀 배치가 불확실한 복잡한 표를 이미지로 보존합니다. 원본 레이아웃 보존 방식은 본문 글자를 직접 편집할 수 없습니다."))
            dialog.finish()
            if dialog.exec():
                selected = mode.currentData()
                self.batch(paths, lambda path: advanced.run(path, selected))
        elif action in advanced.ADVANCED_ACTIONS:
            self.batch(paths, lambda path: advanced.run(path, action))
        elif action in core.IMAGE_FORMATS:
            self.batch(paths, lambda path: core.image_convert(path, action))
        elif action == "PDF":
            self.start_job([(paths[0].name, lambda: core.images_to_pdf(paths))])
        elif action == "RESIZE":
            image = core.load_image(paths[0])
            dialog = OptionsDialog(self, "이미지 크기 조절", f"첫 이미지 {image.width} × {image.height} px. 비율 유지 시 각 이미지가 입력한 크기 안에 맞춰집니다.")
            width, height = spin(1, 100000, image.width), spin(1, 100000, image.height)
            ratio = QCheckBox("원본 비율 유지")
            ratio.setChecked(True)
            fmt = format_combo()
            dialog.form.addRow("가로 (px)", width)
            dialog.form.addRow("세로 (px)", height)
            dialog.form.addRow("", ratio)
            dialog.form.addRow("저장 형식", fmt)

            def adjust(field, value):
                if ratio.isChecked() and len(paths) == 1:
                    target = height if field is width else width
                    original = image.height / image.width if field is width else image.width / image.height
                    target.blockSignals(True)
                    target.setValue(max(1, round(value * original)))
                    target.blockSignals(False)

            width.valueChanged.connect(lambda value: adjust(width, value))
            height.valueChanged.connect(lambda value: adjust(height, value))
            dialog.finish()
            if dialog.exec():
                size, keep, format = (width.value(), height.value()), ratio.isChecked(), fmt.currentData()
                self.batch(paths, lambda path: core.image_convert(path, format, size=size, keep_ratio=keep))
        elif action == "DPI":
            dialog = OptionsDialog(self, "DPI 변경", "픽셀 크기를 유지하거나 해상도에 맞춰 픽셀 수를 함께 변경할 수 있습니다.")
            dpi = spin(1, 2400, self.settings["dpi"])
            resample = QCheckBox("픽셀 수 함께 변경")
            fmt = format_combo()
            dialog.form.addRow("DPI", dpi)
            dialog.form.addRow("", resample)
            dialog.form.addRow("저장 형식", fmt)
            dialog.finish()
            if dialog.exec():
                resolution, sample, format = dpi.value(), resample.isChecked(), fmt.currentData()
                self.batch(paths, lambda path: core.image_convert(path, format, dpi=resolution, resample=sample))
        elif action == "CROP":
            dialog = CropDialog(self, paths[0])
            if dialog.exec():
                crop, format = dialog.crop(), dialog.format.currentData()
                self.batch(paths, lambda path: core.image_convert(path, format, crop=crop))
        elif action == "IMGCOMPRESS":
            dialog = OptionsDialog(self, "이미지 압축", "목표 용량이 작으면 해상도가 줄어들 수 있습니다. PNG 무손실은 픽셀 수를 유지합니다.")
            fmt = format_combo(False, ["JPG", "PNG"])
            mode = combo([("품질 / 무손실", "quality"), ("목표 용량", "target")])
            quality, target = spin(1, 100, 85), spin(1, 1000000, 200)
            for title, widget in (("출력 형식", fmt), ("압축 방식", mode), ("JPEG 품질", quality), ("목표 용량 (KB)", target)):
                dialog.form.addRow(title, widget)

            def refresh():
                quality.setEnabled(fmt.currentData() == "JPG")
                target.setEnabled(mode.currentData() == "target")

            fmt.currentIndexChanged.connect(refresh)
            mode.currentIndexChanged.connect(refresh)
            refresh()
            dialog.finish()
            if dialog.exec():
                format, q, kb = fmt.currentData(), quality.value(), target.value() if mode.currentData() == "target" else None
                self.batch(paths, lambda path: core.image_compress(path, format, q, kb))
        elif action == "IMGMERGE":
            dialog = ImageMergeDialog(self, paths, self.settings["dpi"])
            if dialog.exec():
                order, options = [Path(value) for value in dialog.list.values()], dialog.options()
                self.start_job([(order[0].name, lambda: core.image_merge(order, **options))])
        elif action == "OCR":
            dialog = OcrDialog(self, paths)
            if dialog.exec():
                language, edited = dialog.language.currentData(), dialog.edited()
                self.batch(paths, lambda path: core.ocr_save(path, language, edited))
        elif action == "SIGNATURE":
            dialog = SignatureDialog(self, paths[0])
            if dialog.exec():
                threshold, trim = dialog.threshold.value(), dialog.trim.isChecked()
                self.batch(paths, lambda path: core.signature_extract(path, threshold, trim))
        elif action == "MERGE":
            dialog = PdfMergeDialog(self, paths)
            if dialog.exec():
                order = [Path(value) for value in dialog.list.values()]
                self.start_job([(order[0].name, lambda: core.pdf_merge(order))])
        elif action == "PDFEDIT":
            dialog = PdfEditDialog(self, paths[0])
            if dialog.exec():
                pages, extract = dialog.pages(), dialog.extract
                self.batch(paths, lambda path: core.pdf_edit(path, pages, extract))
        elif action == "COMPRESS":
            dialog = OptionsDialog(self, "PDF 압축", "무손실은 이미지 품질을 유지하며 균형과 최소 용량은 일부 이미지의 품질을 낮출 수 있습니다.")
            mode = combo([("무손실", "Lossless"), ("균형 (85)", "Balanced"), ("최소 용량 (60)", "Small")])
            dialog.form.addRow("압축 방식", mode)
            dialog.finish()
            if dialog.exec():
                value = mode.currentData()
                self.batch(paths, lambda path: core.pdf_compress(path, value))
        elif action == "PDFIMAGE":
            dialog = OptionsDialog(self, "PDF → 이미지", "각 페이지를 한 개의 이미지 파일로 저장합니다.")
            fmt = format_combo(False, ["PNG", "JPG", "TIFF"])
            dpi = spin(1, 2400, self.settings["dpi"])
            dialog.form.addRow("이미지 형식", fmt)
            dialog.form.addRow("DPI", dpi)
            dialog.finish()
            if dialog.exec():
                format, resolution = fmt.currentData(), dpi.value()
                self.batch(paths, lambda path: core.pdf_to_images(path, format, resolution))
        elif action == "PDFSIGN":
            pdf = next(path for path in paths if path.suffix.lower() == ".pdf")
            signature = next((path for path in paths if path.suffix.lower() in core.IMAGE_EXTS), None)
            dialog = PdfSignDialog(self, pdf, signature)
            if dialog.exec():
                image, placements = dialog.signature.copy(), dialog.placement_list()
                self.start_job([(pdf.name, lambda: core.pdf_sign(pdf, image, placements))])
        elif action == "MD":
            self.batch(paths, documents.to_markdown)
        elif action == "DOCPDF":
            if documents.libreoffice_executable() is None:
                error(self, "문서 PDF 변환은 LibreOffice가 필요합니다. LibreOffice를 설치한 후 다시 실행해 주세요.")
                return
            self.batch(paths, documents.document_to_pdf)
        elif action == "DOCX":
            self.batch(paths, documents.hangul_to_word)
        elif action == "HWP":
            self.batch(paths, documents.word_to_hangul)
        elif action == "XLSX":
            self.batch(paths, documents.csv_to_xlsx)

    def batch(self, paths, operation):
        self.start_job([(path.name, lambda path=path: operation(path)) for path in paths])

    def start_job(self, operations):
        self.job = Job(operations)
        self.job.signals.started.connect(self.job_started)
        self.job.signals.finished.connect(self.job_finished)
        self.progress.setVisible(True)
        self.progress_ring.running(True)
        self.cancel.setVisible(True)
        self.open_output.setEnabled(False)
        self.open_folder.setEnabled(False)
        self.refresh_actions()
        QThreadPool.globalInstance().start(self.job)

    def job_started(self, index, count, name):
        self.progress.setRange(0, count if count > 1 else 0)
        if count > 1:
            self.progress.setValue(index - 1)
        self.status.setText(f"처리 중 ({index}/{count}) · {name}")

    def cancel_job(self):
        if self.job:
            self.job.cancelled.set()
            self.status.setText("현재 파일을 저장한 뒤 작업을 중단합니다.")

    def job_finished(self, outputs, errors, cancelled):
        self.job = None
        self.outputs = outputs
        self.progress.setVisible(False)
        self.progress_ring.running(False)
        self.cancel.setVisible(False)
        self.open_output.setEnabled(bool(outputs))
        self.open_folder.setEnabled(bool(outputs))
        summary = f"{'중단' if cancelled else '완료'} · 결과 {len(outputs)}개" + (f" · 실패 {len(errors)}개" if errors else "")
        self.status.setText(summary)
        if errors:
            error(self, "\n".join(errors))
        if self.settings["notifications"] and self.tray is not None:
            self.tray.showMessage("Fanak", summary, self.windowIcon(), 3500)
        self.refresh_actions()

    def show_output(self):
        if self.outputs:
            QDesktopServices.openUrl(QUrl.fromLocalFile(self.outputs[0]))

    def show_folder(self):
        if self.outputs:
            QDesktopServices.openUrl(QUrl.fromLocalFile(str(Path(self.outputs[0]).parent)))

    def open_settings(self):
        dialog = OptionsDialog(self, "Fanak 설정", "기본 DPI와 메뉴 호출 키를 지정하세요. Finder에서 파일을 끌면서 등록한 키를 함께 누르면 원형 메뉴가 열립니다.")
        dpi = spin(1, 2400, self.settings["dpi"])
        notifications = QCheckBox("완료 알림")
        notifications.setChecked(self.settings["notifications"])
        hotkey = QCheckBox("전역 단축키 사용")
        hotkey.setChecked(self.settings["hotkey"])
        hotkey_select = hotkey_field(dialog, saved_keys(self.settings))
        hotkey_select.setEnabled(hotkey.isChecked())
        hotkey.toggled.connect(hotkey_select.setEnabled)
        autostart = QCheckBox("로그인 시 Fanak 실행")
        autostart.setChecked(launch_agent_path().exists())
        autostart.setEnabled(sys.platform == "darwin" and getattr(sys, "frozen", False))
        auto_update = QCheckBox("자동으로 최신 버전 확인")
        auto_update.setChecked(self.settings["auto_check_updates"])
        for title, field in (("기본 DPI", dpi), ("", notifications), ("", hotkey), ("메뉴 호출 키", hotkey_select), ("", autostart), ("", auto_update)):
            dialog.form.addRow(title, field)
        dialog.layout.addWidget(note("키는 한 개부터 최대 세 개까지 직접 지정할 수 있습니다. Esc는 키 등록을 취소합니다."))
        if self.native_input is not None:
            permission = note("")

            def refresh_permission():
                permission.setText("입력 모니터링 권한이 허용되어 있습니다." if self.native_input.has_permission() else
                                   "단축키가 동작하지 않으면 시스템 설정 → 개인정보 보호 및 보안 → 입력 모니터링에서 Fanak을 허용해 주세요.")

            def request_permission():
                if not self.native_input.has_permission():
                    self.native_input.request_permission()
                refresh_permission()

            refresh_permission()
            dialog.layout.addWidget(permission)
            dialog.layout.addWidget(button("입력 권한 확인", request_permission))
        dialog.finish()
        self.stop_hotkey()
        try:
            if dialog.exec():
                self.settings.update(dpi=dpi.value(), notifications=notifications.isChecked(), hotkey=hotkey.isChecked(), hotkey_keys=serialize_keys(hotkey_select.keys), auto_check_updates=auto_update.isChecked())
                guarded(self, lambda: save_settings(self.settings))
                guarded(self, lambda: configure_autostart(autostart.isChecked()))
        finally:
            self.configure_hotkey()


class FanakApplication(QApplication):
    def __init__(self, args):
        super().__init__(args)
        self.window = None
        self.pending = []

    def event(self, event):
        if event.type() == QEvent.Type.FileOpen:
            filename = event.file()
            if filename:
                if getattr(self, "window", None) is not None:
                    self.window.add_files([filename])
                    self.window.show_at_cursor()
                else:
                    if not hasattr(self, "pending"):
                        self.pending = []
                    self.pending.append(filename)
                return True
        return super().event(event)


STYLE = """
QMainWindow, QDialog { background: #f8f9fb; }
QLabel { color: #243144; }
QLabel#title { font-size: 26px; font-weight: 650; }
QLabel#section { font-size: 14px; font-weight: 600; }
QLabel#note { color: #526175; line-height: 1.35; }
QGroupBox { border: 1px solid #d8dfe8; border-radius: 10px; margin-top: 12px; padding: 15px 10px 10px; font-weight: 600; color: #364354; background: white; }
QGroupBox::title { subcontrol-origin: margin; left: 12px; padding: 0 4px; }
QPushButton { color: #243144; border: 1px solid #cfd8e4; background: white; padding: 6px 10px; border-radius: 6px; }
QPushButton:hover { background: #eaf2ff; border-color: #91b7f0; }
QPushButton:pressed { background: #d5e6fc; }
QPushButton:disabled { color: #a7afb9; border-color: #e1e6eb; background: #f1f3f6; }
QListWidget, QTextEdit { background: white; border: 1px solid #d8dfe8; border-radius: 8px; color: #243144; }
QListWidget::item { padding: 7px; border-bottom: 1px solid #eef1f5; }
QListWidget::item:selected { background: #dceaff; color: #163965; }
QSpinBox, QComboBox, QLineEdit { min-height: 24px; }
QCheckBox { color: #243144; }
"""


def run_gui(paths=None, smoke=False):
    app = FanakApplication(sys.argv[:1])
    app.setApplicationName("Fanak")
    app.setStyleSheet(STYLE)
    app.setQuitOnLastWindowClosed(False)
    window = FanakWindow()
    app.window = window
    window.add_files(list(paths or []) + app.pending)
    window.show()
    if not smoke and getattr(sys, "frozen", False):
        window.update_timer.start()
    if smoke:
        app.processEvents()
        capture = HotkeyCaptureDialog(window)
        capture.show()
        app.processEvents()
        if sys.platform == "darwin":
            if window.native_input is None:
                raise RuntimeError("Core Graphics keyboard state API is unavailable")
            if QApplication.platformName() == "cocoa" and capture.monitor is None:
                raise RuntimeError("Native key-capture monitor is unavailable")
        for event_type in (QEvent.Type.KeyPress, QEvent.Type.KeyRelease):
            event = QKeyEvent(event_type, Qt.Key.Key_F9, Qt.KeyboardModifier.NoModifier, 0, 101, 0, "")
            QApplication.sendEvent(capture, event)
        if not capture.result_keys or [key.code for key in capture.result_keys] != [101]:
            raise RuntimeError("Packaged shortcut capture failed")
        QTimer.singleShot(100, app.quit)
    return app.exec()
