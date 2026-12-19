"""Cross-platform and macOS-native regression checks for the desktop app."""
import hashlib
import io
import os
import sys
from pathlib import Path

import pikepdf
import pytest
from PIL import Image, ImageDraw, ImageFont
from docx import Document
from openpyxl import load_workbook

import fanak_core as core
import fanak_documents as docs


def picture(path, color, size=(240, 120), dpi=300):
    image = Image.new("RGBA", size, color)
    image.save(path, dpi=(dpi, dpi))
    return path


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def test_image_operations(tmp_path):
    source = picture(tmp_path / "원본.png", (40, 75, 200, 120))
    original = digest(source)
    for format in core.IMAGE_FORMATS:
        result = core.image_convert(source, format)
        with Image.open(result) as image:
            assert image.size == (240, 120)
    result = core.image_convert(source, "PNG", size=(120, 120))
    with Image.open(result) as image:
        assert image.size == (120, 60)
        assert abs(core.dpi_of(image)[0] - 300) < .1
        assert image.getpixel((0, 0))[3] == 120
    result = core.image_convert(source, "PNG", size=(70, 80), keep_ratio=False)
    with Image.open(result) as image:
        assert image.size == (70, 80)
    result = core.image_convert(source, "PNG", crop=(20, 10, 100, 80), dpi=600)
    with Image.open(result) as image:
        assert image.size == (100, 80)
        assert abs(core.dpi_of(image)[0] - 600) < .1
    jpg = core.image_convert(source, "JPG")
    changed = core.image_convert(jpg, "JPG", dpi=150)
    with Image.open(jpg) as old, Image.open(changed) as new:
        assert old.tobytes() == new.tobytes()
        assert core.dpi_of(new) == (150, 150)
    assert digest(source) == original


def test_compress_and_merge(tmp_path):
    import numpy as np
    generator = np.random.default_rng(1234)
    source = tmp_path / "큰 이미지.png"
    Image.fromarray(generator.integers(0, 255, (600, 800, 3), dtype=np.uint8)).save(source)
    target = core.image_compress(source, "JPG", 85, 40)
    assert target.stat().st_size <= 40 * 1024
    png = core.image_compress(source, "PNG", 85, 100)
    assert png.stat().st_size <= 100 * 1024
    bmp = tmp_path / "원본.bmp"
    Image.new("RGB", (300, 200), "navy").save(bmp)
    lossless = core.image_compress(bmp, "PNG")
    with Image.open(lossless) as image:
        assert image.size == (300, 200)
        assert image.getpixel((20, 20))[:3] == (0, 0, 128)
    a = picture(tmp_path / "A.png", "red", (80, 60))
    b = picture(tmp_path / "B.png", "green", (40, 30))
    c = picture(tmp_path / "C.png", "blue", (50, 50))
    for layout, size in [("Horizontal", (190, 60)), ("Vertical", (80, 160)), ("Grid", (130, 120))]:
        result = core.image_merge([a, b, c], layout, 2, 10, 600, True)
        with Image.open(result) as image:
            assert image.size == size
            assert abs(core.dpi_of(image)[0] - 600) < .1
            assert image.getpixel((0, 0))[0] == 255
    result = core.image_merge([b, a], "Horizontal", gap=10, labels=True, transparent=True)
    with Image.open(result) as image:
        assert image.getpixel((45, 15))[3] == 0
        assert image.size == (130, 60)


def test_signature_and_library(tmp_path):
    source = tmp_path / "종이 서명.png"
    image = Image.new("RGBA", (200, 120), "white")
    ImageDraw.Draw(image).rectangle((35, 30, 114, 59), fill="blue")
    image.save(source, dpi=(300, 300))
    result = core.signature_extract(source)
    signature = core.load_image(result)
    assert signature.size == (80, 30)
    assert signature.getpixel((10, 10)) == (0, 0, 255, 255)
    saved = core.signature_extract(source, trim=False)
    assert core.load_image(saved).getpixel((0, 0))[3] == 0
    library = tmp_path / "library"
    entry = core.register_signature("업무용", signature, library)
    assert core.signatures(library) == [entry]
    with pytest.raises(ValueError):
        core.register_signature("업무용", signature, library)
    renamed = core.rename_signature(entry, "연구용")
    assert not entry.exists() and core.signatures(library) == [renamed]
    assert core.load_image(renamed).size == signature.size
    renamed.unlink()
    assert not core.signatures(library)


def create_pdf(path, count=3):
    with pikepdf.Pdf.new() as pdf:
        font = pdf.make_indirect(pikepdf.Dictionary(Type=pikepdf.Name.Font, Subtype=pikepdf.Name.Type1, BaseFont=pikepdf.Name.Helvetica))
        for index in range(count):
            page = pdf.add_blank_page(page_size=(360, 240))
            page.Resources = pikepdf.Dictionary(Font=pikepdf.Dictionary(F1=font))
            page.Contents = pdf.make_stream(f"BT /F1 18 Tf 25 210 Td (FANAK page {index + 1}) Tj ET\n".encode())
            page.obj["/Rotate"] = 90 * (index % 4)
        pdf.save(path)
    return path


def test_pdf_operations(tmp_path):
    a = create_pdf(tmp_path / "A.pdf", 4)
    b = create_pdf(tmp_path / "B.pdf", 2)
    original = digest(a)
    merged = core.pdf_merge([b, a])
    assert core.pdf_page_count(merged) == 6
    edited = core.pdf_edit(a, [(3, 90), (1, 0)])
    with pikepdf.Pdf.open(edited) as pdf:
        assert len(pdf.pages) == 2
        assert int(pdf.pages[0].get("/Rotate")) == 270
    extracted = core.pdf_edit(a, [(2, 0)], extract=True)
    assert core.pdf_page_count(extracted) == 1
    pngs = core.pdf_to_images(a, "PNG", 144)
    assert len(pngs) == 4
    with Image.open(pngs[0]) as image:
        assert image.size == (720, 480)
    pdf = core.images_to_pdf(pngs[:2])
    assert core.pdf_page_count(pdf) == 2
    signature = Image.new("RGBA", (60, 40), (0, 0, 255, 180))
    result = core.pdf_sign(a, signature, [(n, .55, .6, .25, .2) for n in range(1, 5)])
    for page in range(1, 5):
        image = core.pdf_render(result, page, 144)
        x, y = int(image.width * .67), int(image.height * .70)
        red, green, blue, alpha = image.getpixel((x, y))
        assert blue > red and blue > green and alpha == 255, (page, image.size, (red, green, blue, alpha))
        with pikepdf.Pdf.open(result) as signed:
            assert "/SMask" in signed.pages[page - 1].Resources.XObject["/FanakSignature"]
    assert digest(a) == original


def test_pdf_compression(tmp_path):
    source = tmp_path / "large.pdf"
    image = Image.new("RGBA", (500, 500), "#aabbcc")
    with pikepdf.Pdf.new() as pdf:
        page = pdf.add_blank_page(page_size=(300, 300))
        obj = core.pdf_image_object(pdf, image)
        page.Resources = pikepdf.Dictionary(XObject=pikepdf.Dictionary(Photo=obj))
        page.Contents = pdf.make_stream(b"q 300 0 0 300 0 0 cm /Photo Do Q\n")
        pdf.save(source, compress_streams=False)
    for mode in ("Lossless", "Balanced", "Small"):
        result = core.pdf_compress(source, mode)
        assert result.stat().st_size < source.stat().st_size
        assert core.pdf_page_count(result) == 1
        assert core.pdf_render(result, 1, 72).size == (300, 300)


def test_documents(tmp_path):
    source = tmp_path / "표.csv"
    source.write_text("ID,Value,Formula\n007,3.14,=1+1\n1234567890123456,10,test\n", encoding="utf-8")
    output = docs.csv_to_xlsx(source)
    sheet = load_workbook(output).active
    assert sheet["A2"].value == "007" and sheet["B2"].value == 3.14
    assert sheet["C2"].value == "=1+1" and sheet["C2"].data_type == "s"
    assert sheet["A3"].value == "1234567890123456"
    assert "| 007 | 3.14 | =1+1 |" in docs.to_markdown(source).read_text(encoding="utf-8")
    text = tmp_path / "문서.txt"
    text.write_bytes("한글 텍스트".encode("cp949"))
    assert "한글 텍스트" in docs.to_markdown(text).read_text(encoding="utf-8")
    html = tmp_path / "내용.html"
    html.write_text('<h1>Heading</h1><p><b>Bold</b></p><img src="https://example.org/a.png">', encoding="utf-8")
    md = docs.to_markdown(html).read_text(encoding="utf-8")
    assert "# Heading" in md and "**Bold**" in md and "example.org" not in md
    word = tmp_path / "시험.docx"
    document = Document()
    document.add_heading("Fanak Word", level=1)
    document.add_paragraph("한글 문서 변환")
    table = document.add_table(rows=2, cols=2)
    table.cell(0, 0).text = "Variable"
    table.cell(0, 1).text = "Value"
    table.cell(1, 0).text = "Age"
    table.cell(1, 1).text = "30"
    document.save(word)
    assert "한글 문서 변환" in docs.to_markdown(word).read_text(encoding="utf-8")
    hwp = docs.word_to_hangul(word)
    assert hwp.read_bytes()[:8] == bytes.fromhex("D0 CF 11 E0 A1 B1 1A E1")
    assert "한글 문서 변환" in docs.to_markdown(hwp).read_text(encoding="utf-8")
    back = docs.hangul_to_word(hwp)
    assert any("한글 문서 변환" in p.text for p in Document(back).paragraphs)
    pdf = create_pdf(tmp_path / "text.pdf")
    assert "FANAK page 1" in docs.to_markdown(pdf).read_text(encoding="utf-8")


def test_document_pdf(tmp_path):
    if docs.libreoffice_executable() is None:
        if os.environ.get("FANAK_REQUIRE_OFFICE") == "1":
            pytest.fail("LibreOffice is required for this build verification")
        pytest.skip("LibreOffice not installed")
    source = tmp_path / "Office 문서.docx"
    document = Document()
    document.add_heading("Fanak office export", level=1)
    document.add_paragraph("Document PDF conversion")
    document.save(source)
    for path in (source, docs.word_to_hangul(source)):
        result = docs.document_to_pdf(path)
        assert core.pdf_page_count(result) >= 1
        assert "Fanak office export" in docs.to_markdown(result).read_text(encoding="utf-8")
    text = tmp_path / "plain.txt"
    text.write_text("FANAK text PDF conversion", encoding="utf-8")
    assert core.pdf_page_count(docs.document_to_pdf(text)) >= 1
    csv_file = tmp_path / "table.csv"
    csv_file.write_text("Group,Value\nA,1\nB,2\n", encoding="utf-8")
    assert core.pdf_page_count(docs.document_to_pdf(csv_file)) >= 1


def test_gui(qt_app, tmp_path, monkeypatch):
    import fanak_ui
    def fail_on_dialog(_parent, exception):
        raise AssertionError(str(exception))
    monkeypatch.setattr(fanak_ui, "error", fail_on_dialog)
    from fanak_ui import FanakWindow, ImageMergeDialog, PdfEditDialog, PdfSignDialog, SignatureDialog, CropDialog
    a = picture(tmp_path / "A.png", "red")
    b = picture(tmp_path / "B.png", "blue")
    widget = FanakWindow()
    widget.add_files([str(a), str(b)])
    assert widget.action_buttons["IMGMERGE"].isEnabled()
    assert not widget.action_buttons["PDFSIGN"].isEnabled()
    assert widget.palette is not None
    merge = ImageMergeDialog(widget, [a, b], 300)
    merge.list.setCurrentRow(1)
    merge.list.shift(-1)
    assert merge.list.values() == [str(b), str(a)]
    crop = CropDialog(widget, a)
    crop.values[2].setValue(60)
    assert crop.crop()[2] == 60
    sig = SignatureDialog(widget, a)
    assert sig.canvas.image is not None
    pdf = create_pdf(tmp_path / "Sign.pdf", 2)
    pages = PdfEditDialog(widget, pdf)
    pages.list.setCurrentRow(1)
    pages.rotate(90)
    pages.list.shift(-1)
    assert pages.pages()[0] == (2, 90)
    signing = PdfSignDialog(widget, pdf, a)
    assert signing.placement_list()
    signing.page.setValue(2)
    signing.size.setValue(30)
    assert len(signing.placement_list()) == 2
    for window in (merge, crop, sig, pages, signing, widget):
        window.hide()
        window.deleteLater()
    qt_app.processEvents()


@pytest.fixture(scope="session")
def qt_app():
    from PySide6.QtWidgets import QApplication
    return QApplication.instance() or QApplication([])


@pytest.mark.skipif(sys.platform != "darwin", reason="Apple Vision requires macOS")
def test_native_ocr(tmp_path):
    font_path = Path("/System/Library/Fonts/Supplemental/Arial.ttf")
    font = ImageFont.truetype(str(font_path), 56)
    image = Image.new("RGBA", (950, 180), "white")
    ImageDraw.Draw(image).text((24, 30), "FANAK IMAGE OCR 2026", font=font, fill="black")
    languages = core.ocr_languages()
    assert "en-US" in languages
    text = core.ocr_text(image, "en-US")
    assert "FANAK IMAGE OCR 2026" in text
    if "ko-KR" in languages:
        korean_font_path = Path("/System/Library/Fonts/AppleSDGothicNeo.ttc")
        korean = Image.new("RGBA", (950, 180), "white")
        font = ImageFont.truetype(str(korean_font_path), 60)
        ImageDraw.Draw(korean).text((24, 30), "한글 글자 인식 2026", font=font, fill="black")
        assert "한글" in core.ocr_text(korean, "ko-KR")
