"""Save pictures of the main windows, to look at the design without a Mac at hand: preview_shots.py OUTPUT_FOLDER"""
import sys
import tempfile
from pathlib import Path

import pikepdf
from PIL import Image, ImageDraw
from PySide6.QtCore import QPoint, Qt
from PySide6.QtGui import QColor, QPainter, QPixmap

import fanak_core as core
import fanak_ui as ui

target = Path(sys.argv[1])
target.mkdir(parents=True, exist_ok=True)
app = ui.FanakApplication(["Fanak"])
app.styleHints().setColorScheme(Qt.ColorScheme.Light)
app.setStyleSheet(ui.STYLE)


def show(widget, name, scale=2):
    widget.show()
    for _ in range(20):
        app.processEvents()
    picture = QPixmap(widget.size() * scale)
    picture.setDevicePixelRatio(scale)
    picture.fill(QColor("#c8d1db"))
    painter = QPainter(picture)
    widget.render(painter, QPoint())
    painter.end()
    picture.save(str(target / f"{name}.png"))
    widget.hide()


with tempfile.TemporaryDirectory() as folder:
    root = Path(folder)
    big, small, pdf, video = root / "그림 큰.png", root / "그림 작은.png", root / "논문 스캔.pdf", root / "영상.mkv"
    for path, size in ((big, (3000, 2000)), (small, (800, 500))):
        image = Image.new("RGB", size, "white")
        ImageDraw.Draw(image).rectangle((size[0] // 10, size[1] // 10, size[0] * 9 // 10, size[1] * 9 // 10), fill="#5b86b5")
        image.save(path)
    with pikepdf.Pdf.new() as document:
        for _ in range(4):
            document.add_blank_page(page_size=(595, 842))
        document.save(pdf)
    video.write_bytes(b"x")

    window = ui.FanakWindow()
    palette = window.palette
    show(palette, "menu-0-empty")
    for name, paths, hover in (("image", [big], 4), ("pdf", [pdf], 1), ("video", [video], -1), ("pdf-ocr", [pdf], 7), ("files", [big, small, root], -1)):
        palette.configure([str(path) for path in paths])
        palette.hover = hover
        show(palette, f"menu-{name}")
    show(window, "window-empty")
    for name, paths in (("image", [big]), ("pdf", [pdf]), ("video", [video])):
        window.files.clear()
        window.add_files([str(path) for path in paths])
        show(window, f"window-{name}")
    figure = ui.FigureDialog(window, [big, small, pdf], 300)
    for path in (big, small):
        figure.sizes[path] = ui.figure.inspect(path)
    figure.refresh()
    show(figure, "figure")
    show(ui.PasswordDialog(window, [pdf]), "password")
    show(ui.ImagePdfDialog(window, [big, small]), "image-pdf")
    show(ui.PdfEditDialog(window, pdf), "pages")
    show(ui.ImageToolsDialog(window, list(ui.menu.IMAGE_TOOLS)), "image-tools")
print(f"{len(list(target.glob('*.png')))} pictures in {target}")
