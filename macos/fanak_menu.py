"""Names, icons and grouping of every action, and the radial menu that files are dropped on."""
from __future__ import annotations

import functools
import math
import sys
from pathlib import Path

from PySide6.QtCore import QByteArray, QPointF, QRectF, Qt, QTimer, Signal
from PySide6.QtGui import QColor, QCursor, QFont, QFontMetricsF, QPainter, QPainterPath, QPen, QPixmap
from PySide6.QtSvg import QSvgRenderer
from PySide6.QtWidgets import QApplication, QWidget

import fanak_advanced as advanced
import fanak_core as core

ACCENT, INK, MUTED, LINE, ICON = "#1F4E79", "#1B2636", "#59687A", "#DCE3EC", "#41648A"

# Name and description. An ellipsis marks the actions that ask something first; the others start at once.
ACTIONS = {
    "PNG": ("PNG", "PNG 이미지로 저장"), "JPG": ("JPG", "JPG 이미지로 저장"), "TIFF": ("TIFF", "TIFF 이미지로 저장"), "BMP": ("BMP", "BMP 이미지로 저장"),
    "GIF": ("GIF", "GIF 이미지로 저장"), "WEBP": ("WebP", "WebP 이미지로 저장"), "HEIC": ("HEIC", "HEIC 이미지로 저장"), "PDF": ("PDF", "PDF 문서로 저장"),
    "MD": ("Markdown", "글·표·그림을 Markdown으로"), "PDFDOCX": ("Word…", "편집용 또는 원본 배치"), "PDFTXT": ("텍스트", "글자만 추출 (스캔은 OCR)"),
    "DOCPDF": ("PDF", "PDF 문서로 저장"), "DOCX": ("Word", "Word 문서로 저장"), "HWP": ("한글", "한글 문서로 저장"), "XLSX": ("Excel", "Excel 표로 저장"),
    "MP4": ("MP4", "MP4 영상으로 저장"), "MOV": ("MOV", "MOV 영상으로 저장"), "WEBM": ("WebM", "WebM 영상으로 저장"), "MP3": ("MP3", "MP3 소리로 저장"),
    "WAV": ("WAV", "WAV 소리로 저장"), "VIDGIF": ("GIF", "움직이는 GIF로 저장"), "FRAME": ("첫 프레임", "첫 화면을 PNG로 저장"),
    "CROP": ("자르기…", "영역을 지정해 자르기"), "FIGURE": ("논문 그림…", "인쇄 폭·DPI에 맞춰 저장"), "IMGTOOLS": ("이미지 도구…", "크기·압축·OCR·병합"),
    "RESIZE": ("크기 조절…", "픽셀 크기와 비율 지정"), "IMGCOMPRESS": ("이미지 압축…", "품질 또는 목표 용량"), "OCR": ("글자 추출…", "이미지 글자를 텍스트로"),
    "IMGMERGE": ("이미지 병합…", "가로·세로·격자로 합치기"), "DPI": ("DPI…", "해상도 값 바꾸기"), "HALF": ("50% 축소", "픽셀 수를 절반으로"),
    "BACKGROUND": ("AI 배경 제거…", "피사체만 투명 PNG로"), "SIGNATURE": ("서명 추출…", "배경을 지운 서명 PNG"),
    "MERGE": ("병합…", "순서를 정해 한 파일로"), "PDFEDIT": ("페이지 편집…", "순서·회전·삭제·추출"), "PDFSIGN": ("서명 삽입…", "위치·크기를 정해 넣기"),
    "COMPRESS": ("압축…", "PDF 용량 줄이기"), "PDFPASSWORD": ("암호…", "암호 해제 또는 설정"), "PDFOCR": ("검색 가능한 PDF…", "스캔본 글자 검색·복사"),
    "PDFSPLIT": ("쪽별 분할", "페이지마다 PDF로 저장"), "PDFIMAGE": ("DPI…", "해상도 정해 이미지로"),
    "HD720": ("720p", "720p 이하 MP4로 축소"), "HD1080": ("1080p", "1080p 이하 MP4로 축소"), "VIDCOMPRESS": ("영상 압축", "영상 용량 줄이기 (MP4)"),
    "MUTE": ("무음", "소리를 뺀 MP4로 저장"), "MORE": ("더 보기…", "나머지 작업을 창에서 선택"),
}
ORDER = list(ACTIONS)
FORMATS = set(ORDER[:ORDER.index("CROP")])
IMAGE_TOOLS = ("RESIZE", "IMGCOMPRESS", "OCR", "IMGMERGE")
# Short enough for a wedge. The centre of the menu shows the full name.
SHORT = {"MD": "MD", "BACKGROUND": "배경 제거", "PDFOCR": "글자 인식"}
# Above this many sectors the labels shrink and the targets get hard to hit during a drag.
MAX_SECTORS = 9
PRIMARY = {"PNG", "JPG", "TIFF", "PDF", "MD", "PDFDOCX", "CROP", "FIGURE", "DPI", "IMGTOOLS", "MERGE", "PDFEDIT", "PDFSIGN", "COMPRESS",
           "PDFPASSWORD", "PDFOCR", "MP4", "VIDGIF", "MP3", "HD720", "HD1080", "VIDCOMPRESS", "MUTE"}
# For a PDF, page images other than PNG are one step further away.
SECONDARY_FOR_PDF = {"JPG", "TIFF", "FIGURE", "PDFIMAGE"}

SHAPES = {
    "crop": '<path d="M7 2v15h15M2 7h15v15"/>',
    "chart": '<path d="M3 3v18h18"/><path d="M6.5 16l4-6 4 3.5L20 6"/>',
    "tools": '<path d="M3 7h9M18 7h3M3 17h3M12 17h9"/><circle cx="15" cy="7" r="2.6"/><circle cx="9" cy="17" r="2.6"/>',
    "expand": '<path d="M4 20L20 4M13.5 4H20v6.5M10.5 20H4v-6.5"/>',
    "shrink": '<path d="M21 3l-7 7M14 4.5V10h5.5M3 21l7-7M10 19.5V14H4.5"/>',
    "pen": '<path d="M4 20l1.2-4.6L16.6 4l3.4 3.4L8.6 18.8zM14 6.6l3.4 3.4"/>',
    "search": '<circle cx="10.5" cy="10.5" r="6.5"/><path d="M15.4 15.4L21 21"/>',
    "lock": '<rect x="5" y="11" width="14" height="10" rx="2"/><path d="M8 11V7.5a4 4 0 0 1 8 0V11M12 15v2"/>',
    "page": '<path d="M6 3h8l4 4v14H6zM14 3v4h4"/>',
    "copies": '<rect x="4" y="4" width="12" height="12" rx="1.5"/><path d="M20 8v12H8"/>',
    "grid": '<rect x="4" y="4" width="6.5" height="6.5" rx="1"/><rect x="13.5" y="4" width="6.5" height="6.5" rx="1"/><rect x="4" y="13.5" width="6.5" height="6.5" rx="1"/><rect x="13.5" y="13.5" width="6.5" height="6.5" rx="1"/>',
    "mute": '<path d="M4 9.5h3.5L12 5.5v13l-4.5-4H4zM16 9.5l5 5M21 9.5l-5 5"/>',
    "person": '<circle cx="12" cy="8.5" r="4"/><path d="M4.5 20.5c1-8 14-8 15 0"/>',
    "signature": '<path d="M3 16c3-8 6-12 7-10s-5 10-2 10 4-6 6-5-1 5 1 5 3-2 6-2M3 20.5h18"/>',
    "more": '<circle cx="5" cy="12" r="1.2"/><circle cx="12" cy="12" r="1.2"/><circle cx="19" cy="12" r="1.2"/>',
}
# Formats have no icon: their name says more than a picture would.
ICONS = {"CROP": "crop", "FIGURE": "chart", "IMGTOOLS": "tools", "RESIZE": "expand", "DPI": "expand", "PDFIMAGE": "expand", "IMGCOMPRESS": "shrink",
         "HALF": "shrink", "COMPRESS": "shrink", "VIDCOMPRESS": "shrink", "OCR": "search", "PDFOCR": "search", "MERGE": "copies", "IMGMERGE": "copies",
         "PDFEDIT": "page", "PDFSIGN": "pen", "PDFPASSWORD": "lock", "PDFSPLIT": "grid", "MUTE": "mute", "BACKGROUND": "person", "SIGNATURE": "signature", "MORE": "more"}


def title(action):
    return ACTIONS[action][0]


def description(action, pdf=False):
    return f"페이지마다 {action}로 저장" if pdf and action in {"PNG", "JPG", "TIFF"} else ACTIONS[action][1]


@functools.lru_cache(maxsize=None)
def icon_renderer(shape, color):
    fill = color if shape == "more" else "none"
    return QSvgRenderer(QByteArray(f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" fill="{fill}" stroke="{color}" stroke-width="1.5" '
                                   f'stroke-linecap="round" stroke-linejoin="round">{SHAPES[shape]}</svg>'.encode()))


def draw_icon(painter, action, rect, color):
    icon_renderer(ICONS[action], color).render(painter, rect)


def font(pixels, weight=QFont.Weight.Normal):
    result = QFont(QApplication.font())
    if sys.platform == "darwin":
        # The system font borrows its Korean letters, and those stay thin when the Latin ones turn bold.
        result.setFamilies(["Apple SD Gothic Neo"])
    result.setPixelSize(pixels)
    result.setWeight(weight)
    return result


def available_actions(paths):
    extensions = [Path(path).suffix.lower() for path in paths]
    count = len(extensions)
    if not count:
        return set()
    enabled = set()
    if all(ext in core.IMAGE_EXTS for ext in extensions):
        enabled |= set(core.IMAGE_FORMATS) | {"PDF", "DPI", "FIGURE", "RESIZE", "IMGCOMPRESS", "OCR", "HALF", "BACKGROUND"}
        enabled |= {"CROP", "SIGNATURE"} if count == 1 else {"IMGMERGE"}
    if all(ext == ".pdf" for ext in extensions):
        enabled |= {"PNG", "JPG", "TIFF", "FIGURE", "COMPRESS", "PDFIMAGE", "MD", "PDFDOCX", "PDFTXT", "PDFSPLIT", "PDFPASSWORD", "PDFOCR"}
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
    if count == 1:
        # Saving a file in the format it already has does nothing.
        own = core.original_format(Path(paths[0])) if extensions[0] in core.IMAGE_EXTS else extensions[0][1:].upper()
        enabled.discard(own)
    return enabled


def menu_sectors(paths):
    enabled = available_actions(paths)
    if enabled & set(IMAGE_TOOLS):
        enabled = enabled - set(IMAGE_TOOLS) | {"IMGTOOLS"}
    actions = [action for action in ORDER if action in enabled]
    if len(actions) <= MAX_SECTORS:
        return actions
    pdf = all(Path(path).suffix.lower() == ".pdf" for path in paths)
    return [action for action in actions if action in PRIMARY and not (pdf and action in SECONDARY_FOR_PDF)] + ["MORE"]


class QuickDropPalette(QWidget):
    """Formats form the upper piece and tools the lower one, around a centre that explains the choice."""
    dropped = Signal(str, list)
    SIZE = 440
    CENTER, INNER, OUTER, SELECTED = 78, 88, 190, 204
    # A drop a little outside the ring still counts.
    REACH = 218
    CORNER = 7
    GROUP_GAP = 10

    def __init__(self):
        super().__init__(None, Qt.WindowType.Tool | Qt.WindowType.FramelessWindowHint | Qt.WindowType.WindowStaysOnTopHint | Qt.WindowType.NoDropShadowWindowHint)
        self.setAttribute(Qt.WidgetAttribute.WA_ShowWithoutActivating)
        self.setAttribute(Qt.WidgetAttribute.WA_TranslucentBackground)
        self.setAcceptDrops(True)
        self.setFixedSize(self.SIZE, self.SIZE)
        self.fox = QPixmap(str(core.resource("Fanak.png")))
        self.timeout = QTimer(self)
        self.timeout.setSingleShot(True)
        self.timeout.timeout.connect(self.hide)
        self.clear()

    def clear(self):
        self.paths, self.actions, self.hover, self.skipped = [], [], -1, 0
        self.message = "파일을 끌어오세요"
        self.arrange()

    def open_near_cursor(self):
        self.clear()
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
        self.skipped = len(filenames) - len(self.paths)
        self.actions = menu_sectors(self.paths)
        self.message = "" if self.actions else "변환할 수 없는\n파일입니다" if self.paths else "폴더 대신\n파일을 끌어 주세요"
        self.hover = -1
        self.arrange()

    def arrange(self):
        """Every item is equally wide, and the first group sits centred at the top."""
        count = len(self.actions)
        self.formats = sum(action in FORMATS for action in self.actions)
        self.two = 0 < self.formats < count
        if not self.two:
            self.formats = count
        self.gap = self.GROUP_GAP if self.two else 0
        self.step = (360 - self.gap * 2) / max(1, count)
        self.start = -90 - self.formats * self.step / 2
        self.backdrop = None
        self.update()

    def edge(self, index):
        return self.start + index * self.step + (self.gap if index >= self.formats else 0)

    def middle(self, index):
        return self.edge(index) + self.step / 2

    def selection(self, position):
        """The nearest item in that direction, so the gap between the groups belongs to its neighbours too."""
        x, y = position.x() - self.SIZE / 2, position.y() - self.SIZE / 2
        if not self.actions or not self.CENTER <= math.hypot(x, y) <= self.REACH:
            return -1
        angle = math.degrees(math.atan2(y, x))
        return min(range(len(self.actions)), key=lambda index: abs(math.remainder(angle - self.middle(index), 360)))

    def dragEnterEvent(self, event):
        if event.mimeData().hasUrls():
            self.configure([url.toLocalFile() for url in event.mimeData().urls() if url.isLocalFile()])
            event.acceptProposedAction()

    def dragMoveEvent(self, event):
        hover = self.selection(event.position())
        if hover != self.hover:
            self.hover = hover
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

    @staticmethod
    def polar(radius, degrees):
        return QPointF(radius * math.cos(math.radians(degrees)), radius * math.sin(math.radians(degrees)))

    def piece(self, outer, start, end):
        """Drawn smaller by the corner radius; the round-joined outline of that width then rounds its corners."""
        inner, outer = self.INNER + self.CORNER, outer - self.CORNER
        path = QPainterPath()
        if end - start >= 359.9:
            path.addEllipse(QPointF(), outer, outer)
            path.addEllipse(QPointF(), inner, inner)
            return path
        near, far = (math.degrees(math.asin(self.CORNER / radius)) for radius in (inner, outer))
        # Qt counts angles counterclockwise.
        path.moveTo(self.polar(inner, start + near))
        path.lineTo(self.polar(outer, start + far))
        path.arcTo(QRectF(-outer, -outer, outer * 2, outer * 2), -(start + far), -(end - start - far * 2))
        path.lineTo(self.polar(inner, end - near))
        path.arcTo(QRectF(-inner, -inner, inner * 2, inner * 2), -(end - near), end - start - near * 2)
        path.closeSubpath()
        return path

    def paint_backdrop(self):
        """Pieces with their shadow. They never change while the menu is open, so moving the pointer stays cheap."""
        ratio = self.devicePixelRatioF()
        pixmap = QPixmap(round(self.SIZE * ratio), round(self.SIZE * ratio))
        pixmap.setDevicePixelRatio(ratio)
        pixmap.fill(Qt.GlobalColor.transparent)
        painter = QPainter(pixmap)
        painter.setRenderHint(QPainter.RenderHint.Antialiasing)
        painter.translate(self.SIZE / 2, self.SIZE / 2)
        # Nearly invisible, but it keeps the gaps part of the window, which a drop needs to land.
        painter.setPen(Qt.PenStyle.NoPen)
        painter.setBrush(QColor(0, 0, 0, 1))
        painter.drawEllipse(QPointF(), self.REACH, self.REACH)
        pieces = []
        if self.two:
            pieces = [self.piece(self.OUTER, self.edge(0), self.edge(self.formats - 1) + self.step),
                      self.piece(self.OUTER, self.edge(self.formats), self.edge(len(self.actions) - 1) + self.step)]
        elif self.actions:
            pieces = [self.piece(self.OUTER, 0, 360)]
        disc = QPainterPath()
        disc.addEllipse(QPointF(), self.CENTER - self.CORNER, self.CENTER - self.CORNER)
        pieces.append(disc)

        def draw(color, grow):
            painter.setPen(QPen(color, self.CORNER * 2 + grow * 2, Qt.PenStyle.SolidLine, Qt.PenCapStyle.RoundCap, Qt.PenJoinStyle.RoundJoin))
            painter.setBrush(color)
            for path in pieces:
                painter.drawPath(path)

        painter.translate(0, 3)
        for grow in range(9, 0, -1):
            draw(QColor(27, 38, 54, 6), grow)
        painter.translate(0, -3)
        draw(QColor("white"), 0)
        painter.end()
        return pixmap

    def paintEvent(self, _event):
        if self.backdrop is None or self.backdrop.devicePixelRatio() != self.devicePixelRatioF():
            self.backdrop = self.paint_backdrop()
        painter = QPainter(self)
        painter.setRenderHints(QPainter.RenderHint.Antialiasing | QPainter.RenderHint.SmoothPixmapTransform)
        painter.drawPixmap(0, 0, self.backdrop)
        painter.translate(self.SIZE / 2, self.SIZE / 2)
        count = len(self.actions)
        painter.setPen(QPen(QColor(LINE), 1.4))
        for index in range(count if count > 1 else 0):
            if self.two and index in (0, self.formats) or self.hover in (index, (index - 1) % count):
                continue
            painter.drawLine(self.polar(self.INNER + 9, self.edge(index)), self.polar(self.OUTER - 9, self.edge(index)))
        if self.hover >= 0:
            painter.setPen(QPen(QColor(ACCENT), self.CORNER * 2, Qt.PenStyle.SolidLine, Qt.PenCapStyle.RoundCap, Qt.PenJoinStyle.RoundJoin))
            painter.setBrush(QColor(ACCENT))
            painter.drawPath(self.piece(self.SELECTED, self.edge(self.hover), self.edge(self.hover) + self.step))
        for index, action in enumerate(self.actions):
            chosen = index == self.hover
            spot = self.polar((self.INNER + self.OUTER) / 2 + (7 if chosen else 2), self.middle(index))
            name = SHORT.get(action, title(action).rstrip("…"))
            painter.setPen(QColor("white" if chosen else INK))
            if action in ICONS:
                draw_icon(painter, action, QRectF(spot.x() - 12, spot.y() - 23, 24, 24), "white" if chosen else ICON)
                painter.setFont(font(13, QFont.Weight.DemiBold))
                painter.drawText(QRectF(spot.x() - 60, spot.y() + 5, 120, 20), Qt.AlignmentFlag.AlignCenter, name)
            else:
                painter.setFont(font(17 if len(name) <= 5 else 14, QFont.Weight.Bold))
                painter.drawText(QRectF(spot.x() - 60, spot.y() - 14, 120, 28), Qt.AlignmentFlag.AlignCenter, name)
        self.paint_center(painter)

    def center_lines(self):
        if self.message:
            return [(line, 13, INK, QFont.Weight.DemiBold) for line in self.message.split("\n")]
        if self.hover >= 0:
            action = self.actions[self.hover]
            pdf = all(Path(path).suffix.lower() == ".pdf" for path in self.paths)
            return [(title(action), 13 if len(title(action)) > 8 else 15, INK, QFont.Weight.DemiBold), (description(action, pdf), 11, MUTED, QFont.Weight.Normal)]
        lines = [(f"{len(self.paths)}개 파일", 14, INK, QFont.Weight.DemiBold)] if len(self.paths) > 1 else []
        if self.skipped:
            lines.append((f"폴더 등 {self.skipped}개 제외", 11, MUTED, QFont.Weight.Normal))
        return lines

    def paint_center(self, painter):
        lines = self.center_lines()
        heights = []
        for text, size, _, weight in lines:
            heights.append(QFontMetricsF(font(size, weight)).height() + 1)
        fox, gap = (58, 3) if lines else (88, 0)
        top = -(fox + gap + sum(heights)) / 2
        painter.drawPixmap(QRectF(-fox / 2, top, fox, fox), self.fox, QRectF(self.fox.rect()))
        top += fox + gap
        for (text, size, color, weight), height in zip(lines, heights):
            face = font(size, weight)
            # The disc gets narrower towards its lower edge.
            reach = min(self.CENTER - 1, max(abs(top), abs(top + height)))
            while QFontMetricsF(face).horizontalAdvance(text) > 2 * math.sqrt(self.CENTER ** 2 - reach ** 2) - 6 and face.pixelSize() > 8:
                face.setPixelSize(face.pixelSize() - 1)
            painter.setFont(face)
            painter.setPen(QColor(color))
            painter.drawText(QRectF(-self.CENTER, top, self.CENTER * 2, height), Qt.AlignmentFlag.AlignCenter, text)
            top += height
