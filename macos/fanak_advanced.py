"""Offline image, media and PDF operations shared by Windows and macOS."""
from __future__ import annotations

import io
import os
import subprocess
import tempfile
from functools import lru_cache
from pathlib import Path

import imageio_ffmpeg
import numpy as np
import onnxruntime as ort
import pdfplumber
import pikepdf
from PIL import Image
from docx import Document
from docx.shared import Inches, Pt, RGBColor
from docx.enum.text import WD_ALIGN_PARAGRAPH
from docx.enum.section import WD_SECTION_START
from docx.oxml import OxmlElement
from pypdf import PdfReader

import fanak_core as core
from fanak_pdf_layout import open_layout, page_blocks, scanned_page, is_page_number

VIDEO_EXTS = {".mp4", ".mov", ".webm", ".mkv", ".avi", ".m4v", ".wmv", ".mpeg", ".mpg"}
AUDIO_EXTS = {".mp3", ".wav", ".m4a", ".aac", ".flac", ".ogg", ".opus", ".aiff"}
VIDEO_ACTIONS = {"MP4", "MOV", "WEBM", "MP3", "WAV", "VIDGIF", "FRAME", "HD720", "HD1080", "VIDCOMPRESS", "MUTE"}
AUDIO_ACTIONS = {"MP3", "WAV"}
ADVANCED_ACTIONS = VIDEO_ACTIONS | {"BACKGROUND", "HALF", "PDFDOCX", "PDFLAYOUT", "PDFTXT", "PDFSPLIT", "PDFMD"}


@lru_cache(maxsize=1)
def subject_session():
    options = ort.SessionOptions()
    options.intra_op_num_threads = min(4, os.cpu_count() or 1)
    options.inter_op_num_threads = 1
    return ort.InferenceSession(str(core.resource("models/u2netp.onnx")), sess_options=options, providers=["CPUExecutionProvider"])


def background_image(source: Path):
    image = core.load_image(source)
    rgb = core.white_background(image).resize((320, 320), Image.Resampling.LANCZOS)
    pixels = np.asarray(rgb, dtype=np.float32) / 255.0
    pixels = (pixels - np.array([.485, .456, .406], dtype=np.float32)) / np.array([.229, .224, .225], dtype=np.float32)
    session = subject_session()
    prediction = session.run(None, {session.get_inputs()[0].name: pixels.transpose(2, 0, 1)[None]})[0][0, 0]
    low, high = float(prediction.min()), float(prediction.max())
    if high - low < 1e-5:
        raise ValueError("이미지에서 분리할 피사체를 찾지 못했습니다.")
    mask = Image.fromarray(np.uint8(np.clip((prediction - low) / (high - low), 0, 1) * 255)).resize(image.size, Image.Resampling.LANCZOS)
    alpha = np.asarray(mask, dtype=np.float32)
    alpha[alpha < 12] = 0
    alpha[alpha > 245] = 255
    alpha *= np.asarray(image.getchannel("A"), dtype=np.float32) / 255
    image.putalpha(Image.fromarray(alpha.astype(np.uint8)))
    if image.getchannel("A").getbbox() is None:
        raise ValueError("이미지에서 분리할 피사체를 찾지 못했습니다.")
    return image


def trim_background(image):
    bounds = image.getchannel("A").getbbox()
    return image.crop(bounds) if bounds else image


def save_background(source, image, trim=True):
    image = trim_background(image) if trim else image
    return core.write_new(source, "_배경제거", "png", core.encode_image(image, "PNG"))


def half_image(source):
    image = core.load_image(source)
    size = max(1, image.width // 2), max(1, image.height // 2)
    target = core.original_format(source)
    return core.write_new(source, "_50%", core.IMAGE_FORMATS[target], core.encode_image(core.resized(image, size), target))


def ffmpeg_command(arguments):
    command = [imageio_ffmpeg.get_ffmpeg_exe(), "-hide_banner", "-loglevel", "error", "-nostdin", "-y", *map(str, arguments)]
    result = subprocess.run(command, capture_output=True, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
    if result.returncode:
        raise RuntimeError(result.stderr.decode("utf-8", "replace").strip()[-1500:] or "미디어 변환에 실패했습니다.")


def media_convert(source, action):
    if source.suffix.lower() not in VIDEO_EXTS | AUDIO_EXTS or action not in VIDEO_ACTIONS:
        raise ValueError("지원하지 않는 미디어 변환입니다.")
    if source.suffix.lower() in AUDIO_EXTS and action not in AUDIO_ACTIONS:
        raise ValueError("영상이 포함된 파일을 선택해 주세요.")
    ext, suffix = {"VIDGIF": ("gif", "_움짤"), "FRAME": ("png", "_첫프레임"), "HD720": ("mp4", "_720p"),
                   "HD1080": ("mp4", "_1080p"), "VIDCOMPRESS": ("mp4", "_압축"), "MUTE": ("mp4", "_무음")}.get(action, (action.lower(), "_변환"))
    args = ["-i", source]
    if action in AUDIO_ACTIONS:
        args += ["-map", "0:a:0", "-vn", "-c:a", "libmp3lame" if action == "MP3" else "pcm_s16le"]
        if action == "MP3":
            args += ["-q:a", "2"]
    elif action == "FRAME":
        args += ["-map", "0:v:0", "-frames:v", "1", "-update", "1"]
    elif action == "VIDGIF":
        args += ["-map", "0:v:0", "-an", "-vf", "fps=12,scale='min(720,iw)':-2:flags=lanczos,split[x][z];[x]palettegen[p];[z][p]paletteuse", "-loop", "0"]
    else:
        args += ["-map", "0:v:0"]
        if action == "MUTE":
            args += ["-an"]
        else:
            args += ["-map", "0:a:0?"]
        if action in {"HD720", "HD1080"}:
            height = 720 if action == "HD720" else 1080
            args += ["-vf", f"scale=-2:'trunc(min({height},ih)/2)*2'"]
        elif ext != "webm":
            args += ["-vf", "pad=ceil(iw/2)*2:ceil(ih/2)*2"]
        if ext == "webm":
            args += ["-c:v", "libvpx-vp9", "-crf", "32", "-b:v", "0", "-c:a", "libopus"]
        else:
            args += ["-c:v", "libx264", "-preset", "medium", "-crf", "30" if action == "VIDCOMPRESS" else "23", "-pix_fmt", "yuv420p", "-movflags", "+faststart"]
            if action != "MUTE":
                args += ["-c:a", "aac", "-b:a", "96k" if action == "VIDCOMPRESS" else "160k"]
    with tempfile.TemporaryDirectory(prefix="fanak-media-") as folder:
        output = Path(folder) / ("output." + ext)
        ffmpeg_command([*args, output])
        if not output.is_file() or not output.stat().st_size:
            raise RuntimeError("미디어 결과 파일이 비어 있습니다.")
        if action == "VIDCOMPRESS" and output.stat().st_size >= source.stat().st_size:
            raise ValueError("압축 후 용량이 줄어들지 않았습니다.")
        return core.publish(source, suffix, ext, output)


def split_pdf(source):
    outputs = []
    try:
        with core.open_pdf(source) as original:
            for number, page in enumerate(original.pages, 1):
                with pikepdf.Pdf.new() as pdf:
                    pdf.pages.append(page)
                    outputs.append(core.save_pdf(pdf, source, f"_페이지{number:03d}"))
        return outputs
    except BaseException:
        for output in outputs:
            output.unlink(missing_ok=True)
        raise


def visual_word(source):
    """One original page per Word page, using a high-resolution page image."""
    doc = Document()
    normal = doc.styles["Normal"]
    normal.font.size = Pt(1)
    normal.paragraph_format.space_before = normal.paragraph_format.space_after = Pt(0)
    normal.paragraph_format.line_spacing = 1.0
    previous = None
    with core.open_pdf(source) as pdf:
        for number, page in enumerate(pdf.pages, 1):
            image = core.pdf_render(source, number, 200)
            width = float(page.trimbox[2] - page.trimbox[0]) / 72
            height = float(page.trimbox[3] - page.trimbox[1]) / 72
            if (image.width > image.height) != (width > height):
                width, height = height, width
            same = previous == (width, height)
            section = doc.sections[-1] if number == 1 or same else doc.add_section(WD_SECTION_START.NEW_PAGE)
            section.page_width, section.page_height = Inches(width), Inches(height)
            section.top_margin = section.bottom_margin = section.left_margin = section.right_margin = Inches(0)
            section.header_distance = section.footer_distance = Inches(0)
            paragraph = doc.add_paragraph()
            if number > 1 and same:
                paragraph.paragraph_format.page_break_before = True
            paragraph.paragraph_format.space_before = paragraph.paragraph_format.space_after = Pt(0)
            paragraph.paragraph_format.line_spacing = 1.0
            paragraph.alignment = WD_ALIGN_PARAGRAPH.CENTER
            scale = min(width / image.width, max(.1, height - .10) / image.height)
            paragraph.add_run().add_picture(io.BytesIO(core.encode_image(image, "PNG")), width=Inches(image.width * scale), height=Inches(image.height * scale))
            previous = width, height
    output = io.BytesIO(); doc.save(output)
    return core.write_new(source, "_레이아웃", "docx", output.getvalue())


def editable_table(doc, block):
    rows = block.content
    count = max(map(len, rows))
    table = doc.add_table(rows=len(rows), cols=count)
    table.style = "Table Grid"
    table.autofit = False
    weights = block.widths if len(block.widths) == count and sum(block.widths) > 0 else (1,) * count
    content_width = doc.sections[0].page_width - doc.sections[0].left_margin - doc.sections[0].right_margin
    minimum = min(Inches(.70), content_width / count)
    weighted = [max(minimum, content_width * weight / sum(weights)) for weight in weights]
    widths = [int(content_width * weight / sum(weighted)) for weight in weighted]
    for column, width in zip(table.columns, widths):
        column.width = width
    for row_index, (row, cells) in enumerate(zip(table.rows, rows)):
        row._tr.get_or_add_trPr().append(OxmlElement("w:cantSplit"))
        for cell, data, width in zip(row.cells, cells, widths):
            cell.width = width
            cell.text = data or ""
            for paragraph in cell.paragraphs:
                paragraph.paragraph_format.space_before = paragraph.paragraph_format.space_after = Pt(0)
                paragraph.paragraph_format.line_spacing = 1.0
                for run in paragraph.runs:
                    run.font.size = Pt(8.5)
        if row_index in (0, len(rows) - 1) and cells[0] and all(cell is None for cell in cells[1:]):
            merged = row.cells[0].merge(row.cells[-1])
            merged.text = cells[0]
            for paragraph in merged.paragraphs:
                paragraph.paragraph_format.space_after = Pt(0)
                for run in paragraph.runs:
                    run.font.size = Pt(8.5)
    for start, end, col in block.row_spans:
        merged = table.cell(start, col).merge(table.cell(end, col))
        merged.text = rows[start][col]
        for paragraph in merged.paragraphs:
            paragraph.paragraph_format.space_after = Pt(0)
            for run in paragraph.runs:
                run.font.size = Pt(8.5)


def pdf_export(source, action, ocr=None):
    ocr = ocr or (lambda image: core.ocr_text(image))
    reader = PdfReader(source)
    if reader.is_encrypted:
        raise ValueError("암호가 걸린 PDF는 잠금을 먼저 해제해 주세요.")
    doc = Document() if action == "PDFDOCX" else None
    if doc is not None:
        section = doc.sections[0]
        section.page_width, section.page_height = Inches(8.27), Inches(11.69)
        section.left_margin = section.right_margin = Inches(.65)
        section.top_margin = section.bottom_margin = Inches(.65)
        normal = doc.styles["Normal"]
        normal.font.name, normal.font.size = "Times New Roman", Pt(10.5)
        normal.paragraph_format.space_after = Pt(4)
        normal.paragraph_format.line_spacing = 1.05
        for name, size in (("Title", 18), ("Heading 1", 13), ("Heading 2", 11)):
            doc.styles[name].font.name = "Times New Roman"
            doc.styles[name].font.size = Pt(size)
            doc.styles[name].font.color.rgb = RGBColor(0, 0, 0)
            doc.styles[name].font.bold = True
            for border in doc.styles[name].element.xpath("./w:pPr/w:pBdr"):
                border.getparent().remove(border)
    text_pages = []
    recognized = False
    margins = set()
    with open_layout(source) as pdf:
        for number, page in enumerate(pdf.pages, 1):
            rotated = reader.pages[number - 1].rotation
            text = ((reader.pages[number - 1].extract_text() if rotated else page.extract_text()) or reader.pages[number - 1].extract_text() or "").strip()
            if scanned_page(page, text):
                image = core.pdf_render(source, number, 200)
                try:
                    text = ocr(image).strip()
                except (RuntimeError, subprocess.SubprocessError, OSError, ValueError):
                    text = ""
                if text:
                    if doc is not None:
                        doc.add_paragraph(text)
                elif doc is not None:
                    doc.add_picture(io.BytesIO(core.encode_image(image, "PNG")), width=Inches(6))
                text_pages.append(text or f"[페이지 {number}: 텍스트 인식 결과 없음]")
                recognized |= bool(text)
                continue
            recognized = True
            if rotated:
                text_pages.append(text)
                if doc is not None:
                    doc.add_paragraph(text)
                continue
            entries = page_blocks(page, source, number, doc is not None)
            if not entries:
                text_pages.append(text)
                if doc is not None:
                    doc.add_paragraph(text)
                continue
            page_text = []
            for block in entries:
                value = block.content
                if block.kind == "table":
                    page_text.extend("\t".join(cell or "" for cell in row) for row in value)
                    if doc is not None:
                        editable_table(doc, block)
                elif block.kind in {"image", "table_image"}:
                    if block.kind == "table_image":
                        page_text.append(value)
                    picture = block.image if block.kind == "table_image" else value
                    if doc is not None and picture is not None:
                        max_width = (doc.sections[0].page_width - doc.sections[0].left_margin - doc.sections[0].right_margin) / 914400
                        width = min(max_width, (block.bbox[2] - block.bbox[0]) / 72)
                        doc.add_picture(io.BytesIO(core.encode_image(picture, "PNG")), width=Inches(width))
                else:
                    if block.kind == "margin":
                        if value in margins or is_page_number(value):
                            continue
                    margins.add(value)
                    page_text.append(value)
                    if doc is not None:
                        if block.kind == "title": doc.add_paragraph(value, style="Title")
                        elif block.kind == "heading": doc.add_heading(value, level=1)
                        else: doc.add_paragraph(value)
            text_pages.append("\n\n".join(page_text))
    if doc is None:
        if not recognized:
            raise ValueError("PDF에서 텍스트를 인식하지 못했습니다.")
        return core.write_new(source, "_변환", "txt", ("\n\n\f\n\n".join(text_pages) + "\n").encode("utf-8"))
    output = io.BytesIO()
    doc.save(output)
    return core.write_new(source, "_변환", "docx", output.getvalue())


def run(source, action, trim=True, ocr=None):
    if action == "BACKGROUND":
        return save_background(source, background_image(source), trim)
    if action == "HALF":
        return half_image(source)
    if action == "PDFSPLIT":
        return split_pdf(source)
    if action == "PDFLAYOUT":
        return visual_word(source)
    if action == "PDFMD":
        from fanak_documents import pdf_markdown
        return pdf_markdown(source, ocr=ocr)
    if action in {"PDFDOCX", "PDFTXT"}:
        return pdf_export(source, action, ocr)
    return media_convert(source, action)
