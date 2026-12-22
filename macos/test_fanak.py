"""Cross-platform and macOS-native regression checks for the desktop app."""
import hashlib
import io
import json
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
import fanak_advanced as advanced
import fanak_updates as updates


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
    from fanak_ui import FanakWindow, ImageMergeDialog, PdfEditDialog, PdfSignDialog, SignatureDialog, CropDialog
    a = picture(tmp_path / "A.png", "red")
    b = picture(tmp_path / "B.png", "blue")
    widget = FanakWindow()
    widget.add_files([str(a), str(b)])
    assert widget.action_buttons["IMGMERGE"].isEnabled()
    assert not widget.action_buttons["PDFSIGN"].isEnabled()
    assert widget.palette is not None
    from PySide6.QtCore import QPointF
    widget.palette.configure([str(a)])
    assert {"WEBP", "HEIC", "HALF", "BACKGROUND"} <= set(widget.palette.actions)
    assert "PDFSPLIT" not in widget.palette.actions
    assert not widget.palette.thumbnail.isNull()
    assert widget.palette.selection(QPointF(225, 72)) == 0
    assert widget.palette.selection(QPointF(225, 225)) == -1
    assert not widget.palette.grab().isNull()
    widget.palette.configure([str(create_pdf(tmp_path / "palette.pdf", 2))])
    assert {"PDFDOCX", "PDFTXT", "PDFSPLIT"} <= set(widget.palette.actions)
    assert "BACKGROUND" not in widget.palette.actions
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
