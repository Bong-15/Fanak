"""Cross-platform and macOS-native regression checks for the desktop app."""
import hashlib
import io
import json
import os
import subprocess
import sys
import time
from pathlib import Path

import pikepdf
import pytest
from PIL import Image, ImageDraw, ImageFont
from docx import Document
from openpyxl import load_workbook

import fanak_core as core
import fanak_documents as docs
import fanak_advanced as advanced
import fanak_updates as updates
import fanak_figure as figure
import fanak_searchable as searchable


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


def test_figure_export(tmp_path):
    image = Image.new("RGBA", (3000, 2000), "white")
    ImageDraw.Draw(image).rectangle((500, 400, 2499, 1399), fill=(20, 60, 120))
    source = tmp_path / "그림.png"
    image.save(source)
    before = digest(source)
    assert figure.inspect(source) == ((3000, 2000), (2000, 1000))
    options = figure.FigureOptions(85, 300)
    [output] = figure.export(source, options)
    assert output.name == "그림_85mm_300dpi.tif" and not options.low_resolution
    with Image.open(output) as saved:
        assert saved.size == (1004, 502) and saved.mode == "RGB" and abs(core.dpi_of(saved)[0] - 300) < .1
    # Too few pixels: they are kept, and the file states what they reach.
    options = figure.FigureOptions(174, 600, "PNG", gray=True)
    [output] = figure.export(source, options)
    assert output.name == "그림_174mm_292dpi.png" and options.low_resolution == ["그림.png 292 DPI"]
    with Image.open(output) as saved:
        assert saved.size == (2000, 1000) and saved.mode == "L"
    [output] = figure.export(source, figure.FigureOptions(85, 300, trim=False))
    with Image.open(output) as saved:
        assert saved.size == (1004, 669)
    pdf = create_pdf(tmp_path / "그림.pdf", 2)
    outputs = figure.export(pdf, figure.FigureOptions(100, 300))
    assert [path.name for path in outputs] == ["그림_p1_100mm_300dpi.tif", "그림_p2_100mm_300dpi.tif"]
    for path in outputs:
        with Image.open(path) as saved:
            assert saved.width == 1181
            left, top, right, bottom = figure.content_area(saved)
            # Up to three pixels of the 2000-pixel scan, which are wide here because a line of text fills the whole figure.
            slack = 3 * 360 / 2000 * saved.width / (12 if saved.height > saved.width else 100)
            assert max(left, saved.width - right, top, saved.height - bottom) < slack
    for bad in (figure.FigureOptions(5), figure.FigureOptions(float("nan")), figure.FigureOptions(85, 0), figure.FigureOptions(85, 300, "JPG")):
        with pytest.raises(ValueError):
            figure.export(source, bad)
    assert digest(source) == before


def test_pdf_password_and_a4(tmp_path):
    source = create_pdf(tmp_path / "문서.pdf", 2)
    locked = core.pdf_password(source, "비밀 pw", True)
    assert locked.name == "문서_암호설정.pdf" and core.pdf_encrypted(locked)
    with pytest.raises(pikepdf.PasswordError):
        pikepdf.Pdf.open(locked)
    with pytest.raises(ValueError, match="맞지 않습니다"):
        core.pdf_password(locked, "wrong", False)
    with pytest.raises(ValueError, match="암호가 걸린"):
        core.pdf_page_count(locked)
    with pytest.raises(ValueError, match="이미 암호"):
        core.pdf_password(locked, "x", True)
    with pytest.raises(ValueError, match="걸려 있지"):
        core.pdf_password(source, "x", False)
    opened = core.pdf_password(locked, "비밀 pw", False)
    assert core.pdf_page_count(opened) == 2 and not core.pdf_encrypted(opened)

    wide = picture(tmp_path / "wide.png", "red", (3000, 1500), 100)
    small = picture(tmp_path / "small.png", "blue", (300, 600), 300)
    with pikepdf.Pdf.open(core.images_to_pdf([wide, small], 15)) as pdf:
        assert [round(float(value)) for value in pdf.pages[0].mediabox] == [0, 0, 842, 595]
        assert [round(float(value)) for value in pdf.pages[1].mediabox] == [0, 0, 595, 842]
        first, second = (page.Contents.read_bytes().split() for page in pdf.pages)
        assert abs(float(first[5]) - 15 * 72 / 25.4) < .1 and abs(float(second[1]) - 72) < .01
    assert sorted(["scan10.png", "Scan2.png", "scan1.png"], key=core.natural_key) == ["scan1.png", "Scan2.png", "scan10.png"]
    assert core.parse_range("1-3, 5 7 ~ 8", 8) == {1, 2, 3, 5, 7, 8}
    assert [core.parse_range(text, 8) for text in ("", "0", "3-1", "9", "a", "1-2-3")] == [None] * 6


def scan_pdf(path):
    """Pages turned, shifted, stamped and with unbalanced drawing, as real scanners and downloads leave them."""
    with pikepdf.Pdf.new() as pdf:
        photo = pdf.make_indirect(core.pdf_image_object(pdf, Image.new("RGB", (60, 80), "#eeeeee")))
        helvetica = pdf.make_indirect(pikepdf.Dictionary(Type=pikepdf.Name.Font, Subtype=pikepdf.Name.Type1, BaseFont=pikepdf.Name.Helvetica))
        shared = pdf.make_indirect(pikepdf.Dictionary(XObject=pikepdf.Dictionary(I=photo), Font=pikepdf.Dictionary(FanakText=helvetica)))
        for rotation, x, y, extra in ((0, 0, 0, ""), (90, 0, 0, ""), (180, 0, 0, ""), (270, -100, 300, ""), (0, -100, 300, "q 2 0 0 2 50 50 cm"),
                                      (0, 0, 0, "BT /FanakText 9 Tf 60 20 Td (Downloaded from example.org) Tj ET"), (0, 0, 0, None)):
            page = pdf.add_blank_page(page_size=(600, 800))
            page.MediaBox = pikepdf.Array([x, y, x + 600, y + 800])
            if x:
                page.CropBox = pikepdf.Array([x + 30, y + 50, x + 580, y + 760])
            page.obj["/Rotate"] = rotation
            page.Resources = shared
            text = " ".join(f"BT /FanakText 9 Tf 40 {40 + row * 12} Td (Regular text that is already here in line {row}) Tj ET" for row in range(20))
            page.Contents = pdf.make_stream((f"q 600 0 0 800 {x} {y} cm /I Do Q {text if extra is None else extra}").encode())
        pdf.save(path)
    return path


def recognised(size, angle=0.0):
    """What the recogniser would answer: two lines, turned by the angle around the middle of the page."""
    import math
    width, height = size

    def quad(x0, y0, x1, y1):
        result = []
        for x, y in ((x0, y0), (x1, y0), (x1, y1), (x0, y1)):
            dx, dy = (x - .5) * width, (y - .5) * height
            result += [.5 + (dx * math.cos(angle) - dy * math.sin(angle)) / width, .5 + (dx * math.sin(angle) + dy * math.cos(angle)) / height]
        return result

    return [{"text": "유산소 운동은 health", "quad": quad(.2, .3, .7, .33), "words": [
                {"text": "유산소", "quad": quad(.2, .3, .35, .33)}, {"text": "운동은", "quad": quad(.37, .302, .5, .33)}, {"text": "health", "quad": quad(.52, .3, .7, .331)}]},
            # Every word with the box of the whole line, as some languages report it.
            {"text": "혈압을 낮춘다", "quad": quad(.2, .5, .5, .53), "words": [
                {"text": "혈압을", "quad": quad(.2, .5, .5, .53)}, {"text": "낮춘다", "quad": quad(.2, .5, .5, .53)}]},
            # Lies on the stamp of one page, and must not be found twice there.
            {"text": "Downloaded", "quad": quad(.1, .955, .17, .98), "words": [{"text": "Downloaded", "quad": quad(.1, .955, .17, .98)}]}]


@pytest.mark.parametrize("angle", [0, .06, -.1])
def test_searchable_pdf(tmp_path, monkeypatch, angle):
    import ctypes
    import math
    import pypdfium2 as pdfium
    source = scan_pdf(tmp_path / "스캔.pdf")
    before, sizes, progress = digest(source), [], []

    def fake(image, language):
        assert language == "ko-KR"
        sizes.append(image.size)
        return recognised(image.size, angle)

    monkeypatch.setattr(core, "ocr_lines", fake)
    result = searchable.create(source, "ko-KR", lambda page, count: progress.append((page, count)))
    assert result.name == "스캔_검색가능.pdf" and digest(source) == before
    assert len(sizes) == 6 and progress == [(page, 7) for page in range(1, 8)]
    for number in range(1, 8):
        assert core.pdf_render(source, number, 100).tobytes() == core.pdf_render(result, number, 100).tobytes()
    raw = pdfium.raw
    with pdfium.PdfDocument(str(result)) as document:
        for index in range(7):
            page = document[index]
            text = page.get_textpage()

            def find(value):
                search, found = text.search(value), []
                while (hit := search.get_next()):
                    found.append(hit)
                return found

            if index == 6:
                assert not find("유산소")
                continue
            assert len(find("유산소 운동은 health")) == 1, (index, text.get_text_range())
            assert len(find("혈압을 낮춘다")) == 1
            if not (index == 5 and angle):
                assert len(find("Downloaded")) == 1
            width, height = page.get_size()
            for value, x, y in (("유산소", .275, .315), ("health", .61, .315), ("낮춘다", .2 + .3 * 10 / 13, .515)):
                start, count = find(value)[0]
                boxes = [text.get_charbox(start + offset, loose=True) for offset in range(count)]
                middle = [(min(b[side] for b in boxes) + max(b[side + 2] for b in boxes)) / 2 for side in (0, 1)]
                device = ctypes.c_int(), ctypes.c_int()
                raw.FPDF_PageToDevice(page, 0, 0, 10000, 10000, 0, *middle, *device)
                dx, dy = (x - .5) * width, (y - .5) * height
                expected = .5 + (dx * math.cos(angle) - dy * math.sin(angle)) / width, .5 + (dx * math.sin(angle) + dy * math.cos(angle)) / height
                assert all(abs(got.value / 10000 - want) < .012 for got, want in zip(device, expected)), (index, value, [d.value for d in device], expected)
            text.close()
            page.close()
    with pytest.raises(ValueError, match="이미 글자"):
        searchable.create(core.pdf_edit(source, [(7, 0)], extract=True), "ko-KR")


def test_searchable_pdf_limits(tmp_path, monkeypatch):
    monkeypatch.setattr(core, "ocr_lines", lambda image, language: recognised(image.size))
    source = scan_pdf(tmp_path / "스캔.pdf")
    restricted, locked = tmp_path / "제한.pdf", tmp_path / "잠김.pdf"
    with pikepdf.Pdf.open(source) as pdf:
        pdf.save(restricted, encryption=pikepdf.Encryption(owner="x", user="", allow=pikepdf.Permissions(extract=False)))
        pdf.save(locked, encryption=pikepdf.Encryption(owner="x", user="y"))
    with pikepdf.Pdf.open(searchable.create(restricted)) as pdf:
        assert pdf.is_encrypted and not pdf.allow.extract
    with pytest.raises(ValueError, match="암호가 걸린"):
        searchable.create(locked)
    files = set(tmp_path.iterdir())
    calls = []
    with pytest.raises(core.Cancelled):
        searchable.create(source, "", lambda *page: calls.append(page), lambda: len(calls) >= 2)
    monkeypatch.setattr(core, "ocr_lines", lambda image, language: [])
    with pytest.raises(ValueError, match="글자를 찾지"):
        searchable.create(core.images_to_pdf([picture(tmp_path / "빈.png", "white")]))
    assert set(tmp_path.iterdir()) - files == {tmp_path / "빈.png", tmp_path / "빈.pdf"}


def test_advanced_images_and_documents(tmp_path):
    import shutil
    source = tmp_path / "피사체.png"
    shutil.copy2(core.resource("models/astronaut.png"), source)
    original = digest(source)
    result = advanced.run(source, "BACKGROUND", False)
    image = core.load_image(result)
    alpha = image.getchannel("A")
    assert image.size == (512, 512) and alpha.getextrema() == (0, 255)
    assert len([value for value in alpha.getdata() if value == 0]) > 10000
    trimmed = advanced.run(source, "BACKGROUND")
    assert core.load_image(trimmed).size == advanced.trim_background(image).size
    assert core.load_image(advanced.run(source, "HALF")).size == (256, 256)
    for action in ("WEBP", "HEIC"):
        converted = core.image_convert(source, action)
        assert core.load_image(converted).size == (512, 512)
    assert digest(source) == original
    pdf = create_pdf(tmp_path / "문서.pdf", 3)
    txt = advanced.run(pdf, "PDFTXT")
    assert all(f"FANAK page {number}" in txt.read_text(encoding="utf-8") for number in range(1, 4))
    word = Document(advanced.run(pdf, "PDFDOCX"))
    assert "FANAK page 1" in "\n".join(p.text for p in word.paragraphs)
    pages = advanced.run(pdf, "PDFSPLIT")
    assert len(pages) == 3 and all(core.pdf_page_count(page) == 1 for page in pages)
    visual = Document(advanced.run(pdf, "PDFLAYOUT"))
    assert len(visual.inline_shapes) == 3


def test_pdf_column_reading_order(tmp_path):
    path = tmp_path / "columns.pdf"
    with pikepdf.Pdf.new() as pdf:
        page = pdf.add_blank_page(page_size=(600, 800))
        font = pdf.make_indirect(pikepdf.Dictionary(Type=pikepdf.Name.Font, Subtype=pikepdf.Name.Type1, BaseFont=pikepdf.Name.Helvetica))
        page.Resources = pikepdf.Dictionary(Font=pikepdf.Dictionary(F1=font))
        page.Contents = pdf.make_stream(b"BT /F1 12 Tf 40 700 Td (Left first sentence) Tj 0 -15 Td (Left second sentence) Tj 0 -15 Td (Left third sentence) Tj ET BT /F1 12 Tf 330 700 Td (Right first sentence) Tj 0 -15 Td (Right second sentence) Tj 0 -15 Td (Right third sentence) Tj ET")
        pdf.save(path)
    for text in ("\n".join(p.text for p in Document(advanced.run(path, "PDFDOCX")).paragraphs), advanced.run(path, "PDFMD").read_text(encoding="utf-8"), advanced.run(path, "PDFTXT").read_text(encoding="utf-8")):
        assert text.index("Left first") < text.index("Left second") < text.index("Left third") < text.index("Right first") < text.index("Right second")


def test_pdf_form_text_overlay_and_ruled_table(tmp_path):
    from fanak_pdf_layout import open_layout, page_blocks
    path = tmp_path / "form.pdf"
    with pikepdf.Pdf.new() as pdf:
        page = pdf.add_blank_page(page_size=(600, 800))
        font = pdf.make_indirect(pikepdf.Dictionary(Type=pikepdf.Name.Font, Subtype=pikepdf.Name.Type1, BaseFont=pikepdf.Name.Helvetica))
        resources = pikepdf.Dictionary(Font=pikepdf.Dictionary(F1=font))
        # Publish-style PDF wrapping the body in a Form XObject, with a separate
        # overlapping text overlay. The two columns are emitted line by line.
        commands = []
        for number in range(1, 9):
            y = 740 - number * 18
            commands.append(f"BT /F1 11 Tf 40 {y} Td (Left sentence {number} has substantive content.) Tj ET")
            commands.append(f"BT /F1 11 Tf 320 {y} Td (Right sentence {number} has substantive content.) Tj ET")
        for y in (470, 450, 432, 414, 396):
            commands.append(f"40 {y} m 560 {y} l S")
        for y, values in ((455, ('Measure','Group','Value','p-value')), (437, ('Strength','CTG','12.34','.012')), (419, ('Balance','CG','56.78','.035')), (401, ('Mobility','CTG','9.87','.099'))):
            for x, value in zip((45, 180, 310, 460), values):
                commands.append(f"BT /F1 10 Tf {x} {y} Td ({value}) Tj ET")
        form = pdf.make_stream("\n".join(commands).encode(), Type=pikepdf.Name.XObject, Subtype=pikepdf.Name.Form, BBox=pikepdf.Array([0,0,600,800]), Resources=resources)
        page.Resources = pikepdf.Dictionary(Font=pikepdf.Dictionary(F1=font), XObject=pikepdf.Dictionary(Body=form))
        page.Contents = pdf.make_stream(b"/Body Do BT /F1 15 Tf 140 670 Td (www.example.org) Tj ET")
        pdf.save(path)
    with open_layout(path) as pdf:
        blocks = page_blocks(pdf.pages[0], path, 1)
        body = "\n".join(block.content for block in blocks if block.kind in {'text','title','heading'})
        assert "Left sentence 8 has substantive content." in body and "Right sentence 1 has substantive content." in body
        assert body.index("Left sentence 8") < body.index("Right sentence 1")
        assert "www.example.org" not in body
        tables = [block.content for block in blocks if block.kind == 'table']
        assert len(tables) == 1 and tables[0][1] == ['Strength','CTG','12.34','.012']
        assert tables[0][2] == ['Balance','CG','56.78','.035']
    document = Document(advanced.run(path, "PDFDOCX"))
    assert len(document.tables) == 1
    assert document.tables[0].cell(2,2).text == '56.78'
    markdown = advanced.run(path,"PDFMD").read_text(encoding="utf-8")
    assert "Left sentence 8" in markdown and "Right sentence 8" in markdown


def test_update_selection_and_digest(tmp_path):
    file = tmp_path / "update.dmg"
    file.write_bytes(b"verified update fixture")
    checksum = hashlib.sha256(file.read_bytes()).hexdigest()
    def release(tag, name, prerelease=False, digest=None):
        return {"tag_name": tag, "draft": False, "prerelease": prerelease, "body": "release notes", "assets": [{"name": name, "browser_download_url": updates.RELEASE_ROOT + tag + "/" + name, "size": file.stat().st_size, "digest": digest or "sha256:" + checksum}]}
    entries = [release("261222-macos-ver1.6.2", "Fanak_macOS_arm64_ver1.6.2.dmg"), release("261222-ver9.9", "Fanak_261222_ver9.9.zip"), release("261222-macos-ver9.9", "Fanak_macOS_x86_64_ver9.9.0.dmg"), release("261222-macos-ver8.8", "Fanak_macOS_arm64_ver8.8.0.dmg", prerelease=True), release("261222-macos-ver7.7", "Fanak_macOS_arm64_ver7.7.0.dmg", digest="invalid")]
    selected = updates.select_release(entries, "1.6.1")
    assert selected.version == "1.6.2" and selected.notes == "release notes"
    updates.verify_file(file, selected)
    file.write_bytes(b"tampered update fixture")
    with pytest.raises(ValueError):
        updates.verify_file(file, selected)
    assert updates.select_release(entries, "1.6.2") is None
    assert not updates.official_url("https://github.com.evil.example/download") and not updates.official_url("http://github.com/download")


def test_advanced_media(tmp_path):
    import subprocess
    import imageio_ffmpeg
    source = tmp_path / "원본.mp4"
    advanced.ffmpeg_command(["-f", "lavfi", "-i", "testsrc2=size=1280x1200:rate=6", "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=44100", "-t", "1", "-c:v", "libx264", "-crf", "0", "-pix_fmt", "yuv420p", "-c:a", "aac", source])
    original = digest(source)
    for action in sorted(advanced.VIDEO_ACTIONS):
        result = advanced.media_convert(source, action)
        assert result.stat().st_size > 0
        if action == "VIDCOMPRESS":
            assert result.stat().st_size < source.stat().st_size
        if action == "VIDGIF":
            with Image.open(result) as image:
                assert image.is_animated
        if action == "FRAME":
            assert Image.open(result).size == (1280, 1200)
        if action in {"HD720", "HD1080", "MUTE", "MP3", "WAV"}:
            info = subprocess.run([imageio_ffmpeg.get_ffmpeg_exe(), "-hide_banner", "-i", str(result)], capture_output=True).stderr.decode("utf-8", "replace")
            if action in {"HD720", "HD1080"}:
                assert ("768x720" if action == "HD720" else "1152x1080") in info
            if action == "MUTE":
                assert "Audio:" not in info and "Video:" in info
            if action in {"MP3", "WAV"}:
                assert "Audio:" in info and "Video:" not in info
    assert digest(source) == original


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


def test_hotkey_settings(tmp_path, monkeypatch):
    from fanak_hotkeys import HotkeyKey, default_keys, hotkey_label, normalize_keys, saved_keys, serialize_keys
    from fanak_ui import read_settings, save_settings

    monkeypatch.setattr(core, "app_data", lambda: tmp_path)
    for index in range(3):
        (tmp_path / "settings.json").write_text(json.dumps({"hotkey_index": index, "dpi": 600, "notifications": False, "hotkey": True}), encoding="utf-8")
        settings = read_settings()
        assert saved_keys(settings) == default_keys(index)
        assert settings["dpi"] == 600 and not settings["notifications"]
    chord = normalize_keys((HotkeyKey(62, "right control"), HotkeyKey(50, "`"), HotkeyKey(0, "A")))
    settings["hotkey_keys"] = serialize_keys(chord)
    settings["hotkey"] = False
    save_settings(settings)
    restored = read_settings()
    assert saved_keys(restored) == chord and not restored["hotkey"]
    assert hotkey_label(chord) == "⌃ + A + `"
    assert saved_keys({"hotkey_keys": [{"code": 53, "label": "Escape"}], "hotkey_index": 1}) == default_keys(1)
    assert saved_keys({"hotkey_keys": "damaged"}) == default_keys()


def test_drag_hotkey():
    from fanak_hotkeys import DragHotkey

    state = DragHotkey()
    queries = []

    def down():
        queries.append(True)
        return True

    assert not state.check(False, (10, 10), lambda: True, down)
    assert not state.check(True, (10, 10), lambda: True, down)
    assert not state.check(True, (13, 13), lambda: True, down)
    assert not queries
    assert not state.check(True, (20, 20), lambda: False, down)
    assert not queries
    assert state.check(True, (20, 20), lambda: True, down)
    assert not state.check(True, (25, 25), lambda: True, down)
    assert len(queries) == 1
    assert not state.check(False, (25, 25), lambda: True, down)
    assert not state.check(True, (30, 30), lambda: True, down)
    assert not state.check(True, (40, 40), lambda: True, lambda: False)
    assert state.check(True, (40, 40), lambda: True, down)


def test_hotkey_capture(qt_app):
    from PySide6.QtCore import Qt
    from PySide6.QtTest import QTest
    from PySide6.QtWidgets import QDialog
    from fanak_ui import HotkeyCaptureDialog, hotkey_field
    from fanak_hotkeys import MODIFIER_FLAGS, default_keys, hotkey_label

    def dialog():
        result = HotkeyCaptureDialog()
        result.show()
        qt_app.processEvents()
        return result

    single = dialog()
    QTest.keyClick(single, Qt.Key.Key_QuoteLeft)
    assert single.result() == QDialog.DialogCode.Accepted and [key.code for key in single.result_keys] == [50]
    assert hotkey_label(single.result_keys) == "`"
    multi = dialog()
    QTest.keyPress(multi, Qt.Key.Key_A)
    QTest.keyPress(multi, Qt.Key.Key_B)
    QTest.keyPress(multi, Qt.Key.Key_C)
    QTest.keyRelease(multi, Qt.Key.Key_C)
    assert [key.code for key in multi.result_keys] == [0, 8, 11]
    invalid = dialog()
    for key in (Qt.Key.Key_A, Qt.Key.Key_B, Qt.Key.Key_C, Qt.Key.Key_D):
        QTest.keyPress(invalid, key)
    QTest.keyRelease(invalid, Qt.Key.Key_D)
    assert invalid.result_keys is None and invalid.isVisible()
    QTest.keyClick(invalid, Qt.Key.Key_F9)
    assert hotkey_label(invalid.result_keys) == "F9"
    modified = dialog()
    modified.record_press(54, "", MODIFIER_FLAGS[55])
    modified.record_press(60, "", MODIFIER_FLAGS[55] | MODIFIER_FLAGS[56])
    modified.record_press(50, "`", MODIFIER_FLAGS[55] | MODIFIER_FLAGS[56])
    modified.record_release(50)
    assert [key.code for key in modified.result_keys] == [55, 56, 50]
    cancelled = dialog()
    QTest.keyClick(cancelled, Qt.Key.Key_Escape)
    assert cancelled.result() == QDialog.DialogCode.Rejected and cancelled.result_keys is None
    field = hotkey_field(None, modified.result_keys)
    from PySide6.QtWidgets import QPushButton
    reset = next(item for item in field.findChildren(QPushButton) if item.text() == "기본값")
    reset.click()
    assert field.keys == default_keys()


@pytest.mark.skipif(sys.platform != "darwin", reason="Core Graphics and NSEvent require macOS")
def test_native_hotkey(qt_app):
    from AppKit import NSEvent, NSEventTypeKeyDown, NSEventTypeKeyUp, NSEventModifierFlagOption
    from fanak_hotkeys import MacInput, key_binding
    from fanak_ui import HotkeyCaptureDialog

    native = MacInput()
    assert isinstance(native.left_down(), bool) and isinstance(native.has_permission(), bool)
    assert isinstance(native.chord_down((key_binding(58, ""), key_binding(0, "A"))), bool)
    capture = HotkeyCaptureDialog()
    capture.show()
    qt_app.processEvents()
    for event_type in (NSEventTypeKeyDown, NSEventTypeKeyUp):
        event = NSEvent.keyEventWithType_location_modifierFlags_timestamp_windowNumber_context_characters_charactersIgnoringModifiers_isARepeat_keyCode_(
            event_type, (0.0, 0.0), NSEventModifierFlagOption, 0.0, 0, None, "a", "a", False, 0)
        capture.native_event(event)
    assert [key.code for key in capture.result_keys] == [58, 0]


def test_gui(qt_app, tmp_path, monkeypatch):
    import fanak_ui
    def fail_on_dialog(_parent, exception):
        raise AssertionError(str(exception))
    monkeypatch.setattr(fanak_ui, "error", fail_on_dialog)
    from fanak_ui import FanakWindow, ImageMergeDialog, PdfEditDialog, PdfSignDialog, SignatureDialog, CropDialog, FigureDialog, PasswordDialog, ImagePdfDialog
    import fanak_figure as core_figure
    a = picture(tmp_path / "A.png", "red")
    b = picture(tmp_path / "B.png", "blue")
    widget = FanakWindow()
    widget.add_files([str(a), str(b)])
    assert widget.action_buttons["IMGMERGE"].isEnabled()
    assert not widget.action_buttons["PDFSIGN"].isEnabled()
    assert widget.palette is not None
    from PySide6.QtCore import QEvent, QPointF, Qt
    from PySide6.QtGui import QKeyEvent
    import fanak_menu
    import math
    palette = widget.palette
    palette.configure([str(a)])
    assert palette.actions == ["JPG", "TIFF", "PDF", "CROP", "FIGURE", "IMGTOOLS", "DPI", "MORE"]
    pdf = create_pdf(tmp_path / "palette.pdf", 2)
    video, word = tmp_path / "v.mov", tmp_path / "w.docx"
    for path in (video, word):
        path.write_bytes(b"x")
    for paths, expected in (([pdf], ["PNG", "MD", "PDFDOCX", "PDFEDIT", "PDFSIGN", "COMPRESS", "PDFPASSWORD", "PDFOCR", "MORE"]),
                            ([pdf, a], ["PDFSIGN"]), ([word], ["MD", "DOCPDF", "HWP"]),
                            ([video], ["MP4", "MP3", "VIDGIF", "HD720", "HD1080", "VIDCOMPRESS", "MUTE", "MORE"])):
        palette.configure([str(path) for path in paths])
        assert palette.actions == expected
        # Every direction inside the ring belongs to an item, and the middle of each item to itself.
        for index in range(len(expected)):
            assert palette.selection(palette.polar(140, palette.middle(index)) + QPointF(220, 220)) == index
        assert all(palette.selection(palette.polar(140, angle) + QPointF(220, 220)) >= 0 for angle in range(360))
        for palette.hover in range(-1, len(expected)):
            assert not palette.grab().isNull()
    assert palette.selection(QPointF(220, 220)) == palette.selection(QPointF(1, 1)) == -1
    palette.configure([str(tmp_path)])
    assert not palette.actions and "폴더" in palette.message and not palette.grab().isNull()
    assert set(fanak_menu.ICONS) <= set(fanak_menu.ACTIONS) and all(fanak_menu.icon_renderer(shape, "#000000").isValid() for shape in fanak_menu.SHAPES)
    # Everything the menu can offer is a button of the window, apart from the two that lead there.
    assert set(fanak_menu.ORDER) - {"IMGTOOLS", "MORE"} == set(widget.action_buttons)
    assert not widget.action_buttons["IMGMERGE"].isHidden() and widget.action_buttons["PDFOCR"].isHidden()
    widget.progress_ring.running(True)
    assert widget.progress_ring.timer.isActive() and not widget.progress_ring.grab().isNull()
    widget.progress_ring.running(False)
    assert not widget.progress_ring.timer.isActive()
    from fanak_hotkeys import key_binding, serialize_keys
    from PySide6.QtCore import QPoint
    widget.stop_hotkey()
    widget.settings["hotkey_keys"] = serialize_keys((key_binding(50, "`"),))
    widget.settings["hotkey"] = True
    class Input:
        pressed = False
        held = False
        finder = True
        def left_down(self):
            return self.pressed
        def is_finder(self):
            return self.finder
        def chord_down(self, keys):
            assert [key.code for key in keys] == [50]
            return self.held
    simulated = Input()
    widget.native_input = simulated
    widget.configure_hotkey()
    widget.hotkey_timer.stop()
    cursor = QPoint(30, 30)
    class Cursor:
        @staticmethod
        def pos():
            return cursor
    monkeypatch.setattr(fanak_ui, "QCursor", Cursor)
    opened = []
    monkeypatch.setattr(widget.palette, "open_near_cursor", lambda: opened.append(True))
    widget.poll_hotkey()
    simulated.pressed = True
    widget.poll_hotkey()
    cursor.setX(80)
    widget.poll_hotkey()
    assert not opened
    simulated.held = True
    widget.poll_hotkey()
    widget.poll_hotkey()
    assert opened == [True]
    simulated.pressed = False
    widget.poll_hotkey()
    widget.settings["hotkey"] = False
    widget.configure_hotkey()
    assert not widget.hotkey_timer.isActive()
    from PySide6.QtWidgets import QLabel, QPushButton
    asked, visited, shown = [], [], []
    simulated.has_permission = lambda: False
    simulated.request_permission = lambda: asked.append(True)
    monkeypatch.setattr(fanak_ui.QDesktopServices, "openUrl", lambda url: visited.append(url.toString()) or True)

    def click_permission(dialog):
        next(b for b in dialog.findChildren(QPushButton) if b.text() == "입력 권한 확인").click()
        shown.append(" ".join(label.text() for label in dialog.findChildren(QLabel)))
        return 0

    with monkeypatch.context() as patch:
        patch.setattr(fanak_ui.OptionsDialog, "exec", click_permission)
        widget.open_settings()
        assert asked == [True] and visited == [fanak_ui.INPUT_SETTINGS_URL] and "화면을 열었습니다" in shown[-1]
        simulated.has_permission = lambda: True
        widget.open_settings()
        assert len(visited) == 1 and "확인했습니다" in shown[-1]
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
    pages.range.setText("1")
    pages.select_range()
    assert [item.text() for item in pages.list.selectedItems()] == ["1쪽"]

    def press(key, modifiers=Qt.KeyboardModifier.NoModifier):
        # A Mac adds the keypad flag to arrow keys.
        qt_app.sendEvent(pages.list, QKeyEvent(QEvent.Type.KeyPress, key, modifiers | Qt.KeyboardModifier.KeypadModifier))

    press(Qt.Key.Key_Up, Qt.KeyboardModifier.AltModifier)
    press(Qt.Key.Key_Left, Qt.KeyboardModifier.ControlModifier)
    assert pages.pages() == [(1, 270), (2, 90)]
    press(Qt.Key.Key_Backspace)
    assert pages.pages() == [(2, 90)]
    pages.range.setText("3")
    pages.select_range()
    assert "1~2쪽" in pages.message.text()
    figures = FigureDialog(widget, [a, pdf], 300)
    figures.sizes[a] = core_figure.inspect(a)
    figures.refresh()
    assert "35 DPI로 저장" in figures.report.text() and "새로 그립니다" in figures.report.text()
    figures.width_mm.setCurrentText("abc")
    assert figures.options() is None and not figures.buttons.button(figures.buttons.StandardButton.Save).isEnabled()
    password = PasswordDialog(widget, [pdf])
    save = password.buttons.button(password.buttons.StandardButton.Save)
    assert password.protect.isChecked() and not save.isEnabled()
    password.password.setText("x")
    assert not save.isEnabled()
    password.again.setText("x")
    assert save.isEnabled()
    images = ImagePdfDialog(widget, [b, a])
    assert images.list.values() == [str(a), str(b)] and images.paper.itemData(2) == 15
    signing = PdfSignDialog(widget, pdf, a)
    assert signing.placement_list()
    signing.page.setValue(2)
    signing.size.setValue(30)
    assert len(signing.placement_list()) == 2
    for window in (merge, crop, sig, pages, signing, figures, password, images, widget):
        window.hide()
        window.deleteLater()
    qt_app.processEvents()


def test_jobs_and_retry(qt_app, tmp_path, monkeypatch):
    import time
    import fanak_ui
    messages = []
    monkeypatch.setattr(fanak_ui, "error", lambda _parent, message: messages.append(str(message)))
    widget = fanak_ui.FanakWindow()
    widget.settings["notifications"] = False

    def wait():
        deadline = time.monotonic() + 30
        while widget.job is not None and time.monotonic() < deadline:
            qt_app.processEvents()
            time.sleep(.005)
        assert widget.job is None

    good, bad = picture(tmp_path / "a.png", "red"), tmp_path / "b.png"
    bad.write_bytes(b"broken")
    widget.add_files([str(good), str(bad)])
    widget.select_action("JPG")
    wait()
    assert len(widget.outputs) == 1 and [name for name, _ in widget.failed] == ["b.png"] and not widget.retry.isHidden() and messages
    picture(bad, "blue")
    widget.retry_failed()
    wait()
    assert [Path(path).name for path in widget.outputs] == ["b_변환.jpg"] and not widget.failed and widget.retry.isHidden()

    # Pages are reported, and cancelling between them leaves no file.
    source, seen = scan_pdf(tmp_path / "scan.pdf"), []
    monkeypatch.setattr(core, "ocr_lines", lambda image, language: recognised(image.size))
    widget.files.clear()
    widget.add_files([str(source)])
    widget.batch([source], lambda path: searchable.create(path, "", widget.job_page, widget.job_cancelled))
    widget.job.signals.page.connect(lambda page, count: (seen.append((page, count)), widget.cancel_job() if page == 2 else None))
    wait()
    assert seen[:2] == [(1, 7), (2, 7)] and not widget.outputs and not widget.failed and widget.status.text().startswith("중단")
    widget.batch([source], lambda path: searchable.create(path, "", widget.job_page, widget.job_cancelled))
    wait()
    assert [Path(path).name for path in widget.outputs] == ["scan_검색가능.pdf"]
    widget.deleteLater()


@pytest.fixture(scope="session")
def qt_app():
    from PySide6.QtWidgets import QApplication
    return QApplication.instance() or QApplication([])


@pytest.mark.skipif(sys.platform != "darwin", reason="Apple Vision requires macOS")
@pytest.mark.parametrize("turn, tilt", [(0, 0), (0, 3), (0, -5), (90, 0), (180, 0), (270, 0)])
def test_native_searchable_pdf(tmp_path, turn, tilt):
    """A real scan, read by Apple Vision: the words can be found, and lie where they are printed."""
    import ctypes
    import math
    import pypdfium2 as pdfium
    size = (1654, 2339)
    font = ImageFont.truetype("/System/Library/Fonts/AppleSDGothicNeo.ttc", 44)
    image = Image.new("RGB", size, "white")
    lines = ["규칙적인 유산소 운동은 혈압을 낮춘다", "Regular exercise lowers blood pressure", "참가자 128명을 12주 동안 추적하였다"]
    drawing = ImageDraw.Draw(image)
    places = {}
    for index, line in enumerate(lines * 3):
        drawing.text((200, 400 + index * 140), line, font=font, fill="#202020")
    for index, word in ((0, "유산소"), (1, "exercise"), (1, "pressure"), (2, "추적하였다")):
        start = lines[index].index(word)
        x = 200 + (drawing.textlength(lines[index][:start], font=font) + drawing.textlength(lines[index][:start + len(word)], font=font)) / 2
        places[word] = x - size[0] / 2, 400 + index * 140 + 30 - size[1] / 2
    # The picture is stored turned, and the page turns it back, as scanners do.
    image = image.rotate(tilt, fillcolor="white", resample=Image.Resampling.BICUBIC).rotate(turn, expand=True)
    source = tmp_path / "스캔.pdf"
    with pikepdf.Pdf.new() as pdf:
        width, height = image.width * .36, image.height * .36
        page = pdf.add_blank_page(page_size=(width, height))
        page.Resources = pikepdf.Dictionary(XObject=pikepdf.Dictionary(I=core.pdf_image_object(pdf, image)))
        page.Contents = pdf.make_stream(f"q {width} 0 0 {height} 0 0 cm /I Do Q".encode())
        page.obj["/Rotate"] = turn
        pdf.save(source)
    result = searchable.create(source)
    assert core.pdf_render(source, 1, 100).tobytes() == core.pdf_render(result, 1, 100).tobytes()
    angle = math.radians(-tilt)
    with pdfium.PdfDocument(str(result)) as document:
        page = document[0]
        text = page.get_textpage()
        print(text.get_text_range())
        for word, (dx, dy) in places.items():
            search, hits = text.search(word), []
            while (hit := search.get_next()):
                hits.append(hit)
            assert len(hits) == 3, (word, hits, text.get_text_range())
            boxes = [text.get_charbox(hits[0][0] + offset, loose=True) for offset in range(len(word))]
            middle = [(min(b[side] for b in boxes) + max(b[side + 2] for b in boxes)) / 2 for side in (0, 1)]
            device = ctypes.c_int(), ctypes.c_int()
            pdfium.raw.FPDF_PageToDevice(page, 0, 0, *size, 0, *middle, *device)
            expected = size[0] / 2 + dx * math.cos(angle) - dy * math.sin(angle), size[1] / 2 + dx * math.sin(angle) + dy * math.cos(angle)
            assert all(abs(got.value - want) < 40 for got, want in zip(device, expected)), (word, [d.value for d in device], expected)
        assert len(list(iter(text.search("운동은 혈압을").get_next, None))) == 3
        text.close()
        page.close()


def test_window_pictures(tmp_path, record_property):
    """Draws the windows with this system's fonts. The build keeps the test report, so the pictures travel in it."""
    import base64
    import subprocess
    subprocess.run([sys.executable, str(Path(__file__).with_name("preview_shots.py")), str(tmp_path)], check=True, timeout=120)
    pictures = sorted(tmp_path.glob("*.png"))
    assert len(pictures) == 15
    if sys.platform == "darwin":
        for path in pictures:
            data = io.BytesIO()
            Image.open(path).convert("RGB").save(data, "JPEG", quality=80)
            record_property(path.stem, base64.b64encode(data.getvalue()).decode("ascii"))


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


@pytest.mark.skipif(sys.platform != "darwin", reason="macOS System Settings")
def test_input_settings_page_opens():
    from fanak_ui import INPUT_SETTINGS_URL
    if os.environ.get("GITHUB_ACTIONS") != "true":
        pytest.skip("Opens System Settings, so only on the CI runner")
    subprocess.run(["/usr/bin/open", INPUT_SETTINGS_URL], check=True, timeout=30)
    deadline = time.monotonic() + 20
    while subprocess.run(["/usr/bin/pgrep", "-x", "System Settings"], stdout=subprocess.DEVNULL).returncode:
        assert time.monotonic() < deadline, "System Settings did not open"
        time.sleep(0.5)
