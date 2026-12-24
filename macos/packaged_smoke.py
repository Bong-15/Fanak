"""Exercise the bundled executable and its native helper processes."""
import subprocess
import sys
import tempfile
import os
import shutil
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont
from docx import Document
import pdfplumber
import pikepdf
from fanak_core import APP_VERSION
import fanak_advanced as advanced


executable = str(Path(sys.argv[1]).resolve())


def run(*args, platform=None, text=None):
    environment = os.environ.copy()
    if platform:
        environment["QT_QPA_PLATFORM"] = platform
    result = subprocess.run([executable, *map(str, args)], capture_output=True, text=True, encoding="utf-8", timeout=180, env=environment, input=text)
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
    scan = Path(run("--convert", "PDFTXT", pdf))
    assert "FANAK IMAGE OCR 2026" in scan.read_text(encoding="utf-8")
    searchable = Path(run("--convert", "PDFOCR", pdf))
    with pdfplumber.open(searchable) as document:
        assert "FANAK IMAGE OCR 2026" in document.pages[0].extract_text()
    locked = Path(run("--convert", "PDFPASSWORD", "--set-password", "--password-stdin", pdf, text="비밀\n"))
    unlocked = Path(run("--convert", "PDFPASSWORD", "--password-stdin", locked, text="비밀\n"))
    assert len(pikepdf.Pdf.open(unlocked).pages) == 2
    figure = Image.open(Path(run("--convert", "FIGURE", "--figure-width", "25", image)))
    assert figure.width == 295 and figure.mode == "RGB"
    split = [Path(path) for path in run("--convert", "PDFSPLIT", pdf).splitlines()]
    assert len(split) == 2 and all(len(pikepdf.Pdf.open(path).pages) == 1 for path in split)
    editable = Document(Path(run("--convert", "PDFDOCX", pdf)))
    assert "FANAK IMAGE OCR 2026" in "\n".join(p.text for p in editable.paragraphs)
    visual = Document(Path(run("--convert", "PDFLAYOUT", pdf)))
    assert len(visual.inline_shapes) == 2
    astronaut = root / "인물.png"
    shutil.copy2(Path(__file__).parent / "models/astronaut.png", astronaut)
    cutout = Image.open(Path(run("--convert", "BACKGROUND", astronaut)))
    assert cutout.mode == "RGBA" and cutout.getchannel("A").getextrema() == (0, 255)
    assert Image.open(Path(run("--convert", "HALF", astronaut))).size == (256, 256)
    for action in ("WEBP", "HEIC"):
        assert Image.open(Path(run("--convert", action, astronaut))).size == (512, 512)
    video = root / "동영상.mp4"
    advanced.ffmpeg_command(["-f", "lavfi", "-i", "testsrc2=size=320x240:rate=8", "-f", "lavfi", "-i", "sine=frequency=440", "-t", "1", "-c:v", "libx264", "-c:a", "aac", video])
    for action in ("MOV", "WEBM", "MP3", "WAV", "VIDGIF", "FRAME", "MUTE"):
        output = Path(run("--convert", action, video))
        assert output.stat().st_size > 0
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

print("PASS: packaged macOS AI, WebP/HEIC, media, PDF/OCR/Word/HWP/Markdown and native Cocoa shortcut GUI smoke test")
