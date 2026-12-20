"""Exercise the bundled executable and its native helper processes."""
import subprocess
import sys
import tempfile
import os
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont
from docx import Document
import pikepdf
from fanak_core import APP_VERSION


executable = str(Path(sys.argv[1]).resolve())


def run(*args, platform=None):
    environment = os.environ.copy()
    if platform:
        environment["QT_QPA_PLATFORM"] = platform
    result = subprocess.run([executable, *map(str, args)], capture_output=True, text=True, encoding="utf-8", timeout=180, env=environment)
    if result.returncode:
        raise RuntimeError(f"{args}: {result.returncode}\n{result.stdout}\n{result.stderr}")
    return result.stdout.strip()


with tempfile.TemporaryDirectory(prefix="fanak-package-") as folder:
    root = Path(folder)
    image = root / "한글 이미지.png"
    bitmap = Image.new("RGB", (800, 180), "white")
    font = ImageFont.truetype("/System/Library/Fonts/Supplemental/Arial.ttf", 50)
    ImageDraw.Draw(bitmap).text((20, 30), "FANAK IMAGE OCR 2026", font=font, fill="black")
    bitmap.save(image, dpi=(300, 300))
    assert run("--version") == APP_VERSION
    resized = Path(run("--convert", "RESIZE", "--size", "400,90", image))
    assert Image.open(resized).size == (400, 90)
    ocr = Path(run("--convert", "OCR", "--ocr-language", "en-US", image))
    assert "FANAK IMAGE OCR 2026" in ocr.read_text(encoding="utf-8")
    pdf = Path(run("--convert", "PDF", image, resized))
    assert len(pikepdf.Pdf.open(pdf).pages) == 2
    signed = Path(run("--convert", "PDFSIGN", "--signature", resized, "--placement", "1,0.5,0.5,0.2,0.2", pdf))
    assert len(pikepdf.Pdf.open(signed).pages) == 2
    word = root / "한글 문서.docx"
    document = Document()
    document.add_paragraph("Fanak 한글 변환")
    document.save(word)
    markdown = Path(run("--convert", "MD", word))
    assert "Fanak 한글 변환" in markdown.read_text(encoding="utf-8")
    hangul = Path(run("--convert", "HWP", word))
    assert hangul.read_bytes()[:8] == bytes.fromhex("D0 CF 11 E0 A1 B1 1A E1")
    result = Path(run("--convert", "DOCX", hangul))
    assert "Fanak 한글 변환" in Document(result).paragraphs[0].text
    run("--gui-smoke", image)
    run("--gui-smoke", image, platform="cocoa")

print("PASS: packaged macOS image/PDF/OCR/Word/HWP/Markdown and native Cocoa shortcut GUI smoke test")
