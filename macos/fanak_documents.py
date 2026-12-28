"""Shared document readers, local Office conversion, and PDF Markdown export."""
from __future__ import annotations

import csv
import hashlib
import html
import io
import re
import shutil
import subprocess
import sys
import tempfile
import warnings
from pathlib import Path
from urllib.parse import quote, unquote, urlsplit

from bs4 import BeautifulSoup
from docx import Document as WordDocument
from docx.shared import Inches
from markdown_it import MarkdownIt
from markdownify import markdownify
from openpyxl import Workbook
from openpyxl.cell import WriteOnlyCell
from pypdf import PdfReader
import pdfplumber
from striprtf.striprtf import rtf_to_text

from fanak_core import HWP_EXTS, IMAGE_EXTS, encode_image, load_image, ocr_text, pdf_render, publish, resource, unique_path, write_new


def markdown_helper():
    names = ("fanak-markdown.exe", "fanak-markdown") if sys.platform == "win32" else ("fanak-markdown",)
    for name in names:
        path = resource(name)
        if path.is_file():
            return path
    raise RuntimeError("FoxDrop의 문서 읽기 도구를 찾지 못했습니다.")


def shared_markdown(source):
    result = subprocess.run([str(markdown_helper()), str(source.resolve())], capture_output=True, encoding="utf-8", text=True, timeout=180)
    if result.returncode or not result.stdout.strip():
        raise RuntimeError(result.stderr.strip() or "문서를 읽을 수 없습니다.")
    output = Path(result.stdout.strip().splitlines()[-1])
    if not output.is_file():
        raise RuntimeError("Markdown 파일이 만들어지지 않았습니다.")
    return output


def decode_text(data):
    if data.startswith((b"\xff\xfe", b"\xfe\xff")):
        return data.decode("utf-16")
    try:
        return data.decode("utf-8-sig")
    except UnicodeDecodeError:
        return data.decode("cp949")


def rows_from_csv(source):
    text = decode_text(source.read_bytes())
    return list(csv.reader(io.StringIO(text), delimiter="\t" if source.suffix.lower() == ".tsv" else ","))


def escape_cell(value):
    return str(value or "").replace("\\", "\\\\").replace("|", "\\|").replace("\r\n", "<br>").replace("\n", "<br>")


def markdown_table(rows):
    if not rows:
        return ""
    width = max(len(row) for row in rows)
    if not width:
        return ""
    lines = ["| " + " | ".join(escape_cell(value) for value in list(row) + [""] * (width - len(row))) + " |" for row in rows]
    lines.insert(1, "| " + " | ".join(["---"] * width) + " |")
    return "\n".join(lines)


class MarkdownOutput:
    def __init__(self, source):
        self.output = unique_path(source, "", "md")
        self.folder = None
        self.images = {}

    def image(self, data, extension):
        digest = hashlib.sha256(data).digest()
        if digest in self.images:
            return self.images[digest]
        if self.folder is None:
            candidate = self.output.with_name(self.output.stem + "_images")
            index = 1
            while True:
                try:
                    candidate.mkdir()
                    break
                except FileExistsError:
                    candidate = self.output.with_name(f"{self.output.stem}_images ({index})")
                    index += 1
            self.folder = candidate
        if not re.fullmatch(r"[a-z0-9]{1,10}", extension):
            extension = "bin"
        name = f"image{len(self.images) + 1:03}.{extension}"
        (self.folder / name).write_bytes(data)
        link = quote(self.folder.name) + "/" + name
        self.images[digest] = link
        return link

    def save(self, text):
        if not text.strip():
            raise ValueError("문서에서 내용을 찾지 못했습니다.")
        created = False
        try:
            with self.output.open("x", encoding="utf-8", newline="\n") as target:
                created = True
                target.write(text.strip() + "\n")
        except BaseException:
            if created:
                self.output.unlink(missing_ok=True)
            raise
        return self.output

    def cleanup(self):
        if self.folder:
            shutil.rmtree(self.folder, ignore_errors=True)


def local_image(source, href):
    parts = urlsplit(href)
    if parts.scheme or parts.netloc or not parts.path:
        return None
    root = source.parent.resolve()
    candidate = (root / unquote(parts.path)).resolve()
    if candidate.is_relative_to(root) and candidate.is_file() and candidate.suffix.lower() in IMAGE_EXTS | {".svg"}:
        return candidate
    return None


def clean_html(source, output=None):
    soup = BeautifulSoup(source.read_bytes(), "html.parser", from_encoding=None)
    for tag in soup(["script", "iframe", "object", "embed", "link", "style", "base", "form"]):
        tag.decompose()
    for tag in soup.find_all(True):
        for attr in list(tag.attrs):
            if attr.startswith("on") or attr in {"style", "srcset", "background", "action", "poster"}:
                del tag.attrs[attr]
        if tag.name != "img":
            tag.attrs.pop("src", None)
    for image in soup.find_all("img"):
        path = local_image(source, image.get("src", ""))
        if path is None:
            image.decompose()
        elif output is not None:
            image["src"] = output.image(path.read_bytes(), path.suffix.lower().lstrip("."))
        else:
            # The exported HTML is in a temporary folder; use a file URI to its local image.
            image["src"] = path.as_uri()
    return soup


def text_markdown(source):
    extension = source.suffix.lower()
    output = MarkdownOutput(source)
    try:
        if extension in {".csv", ".tsv"}:
            text = markdown_table(rows_from_csv(source))
        elif extension in {".html", ".htm"}:
            text = markdownify(str(clean_html(source, output)), heading_style="ATX")
        elif extension == ".rtf":
            if libreoffice_executable() is not None:
                try:
                    with tempfile.TemporaryDirectory(prefix="fanak-rtf-") as folder:
                        converted = office_convert_file(source, "html", Path(folder))
                        text = markdownify(str(clean_html(converted, output)), heading_style="ATX")
                except (RuntimeError, subprocess.SubprocessError):
                    text = rtf_to_text(source.read_bytes().decode("latin-1"))
            else:
                text = rtf_to_text(source.read_bytes().decode("latin-1"))
        else:
            text = decode_text(source.read_bytes())
        return output.save(text)
    except BaseException:
        output.cleanup()
        raise


def pdf_markdown(source, language="", ocr=None):
    from fanak_pdf_layout import open_layout, page_blocks, scanned_page, is_page_number
    output = MarkdownOutput(source)
    blocks = []
    scanned = []
    margins = set()
    ocr = ocr or (lambda image: ocr_text(image, language))
    try:
        reader = PdfReader(source)
        if reader.is_encrypted:
            raise ValueError("암호가 걸린 PDF는 잠금을 먼저 해제해 주세요.")
        with open_layout(source) as plumber:
            for index, page in enumerate(plumber.pages, 1):
                blocks.append(f"<!-- 페이지 {index} -->")
                rotated = reader.pages[index - 1].rotation
                text = (reader.pages[index - 1].extract_text() if rotated else page.extract_text()) or reader.pages[index - 1].extract_text() or ""
                if not scanned_page(page, text):
                    entries = page_blocks(page, source, index) if not rotated else []
                    if not entries:
                        blocks.append(text)
                    for block in entries:
                        value = block.content
                        if block.kind == "table": blocks.append(markdown_table(value))
                        elif block.kind == "table_image":
                            if block.image is not None:
                                blocks.append(f"![표 원본 배치]({output.image(encode_image(block.image, 'PNG'), 'png')})")
                            if value.strip(): blocks.append("```text\n" + value.strip() + "\n```")
                        elif block.kind == "image": blocks.append(f"![그림]({output.image(encode_image(value, 'PNG'), 'png')})")
                        elif block.kind == "title": blocks.append("# " + value)
                        elif block.kind == "heading": blocks.append("## " + value)
                        elif block.kind == "margin":
                            if value not in margins and not is_page_number(value):
                                margins.add(value)
                                blocks.append(value)
                        else:
                            margins.add(value)
                            blocks.append(value)
                else:
                    image = pdf_render(source, index, 200)
                    try:
                        text = ocr(image)
                    except (RuntimeError, subprocess.SubprocessError, ValueError, OSError):
                        text = ""
                    if text.strip():
                        scanned.append(f"{index}: OCR")
                        blocks.append(text)
                    else:
                        scanned.append(f"{index}: 이미지")
                        link = output.image(encode_image(image, "PNG"), "png")
                        blocks.append(f"![페이지 {index}]({link})")
        if scanned:
            blocks.insert(0, "<!-- 스캔 페이지 처리: " + ", ".join(scanned) + " -->")
        return output.save("\n\n".join(blocks))
    except BaseException:
        output.cleanup()
        raise


def pdf_text_blocks(page):
    """Restore headings and paragraphs from text positions and relative font sizes."""
    import statistics

    lines = page.extract_text_lines(return_chars=True)
    if not lines:
        return []
    sizes = [float(char.get("size", 10)) for line in lines for char in line.get("chars", []) if not char.get("text", "").isspace()]
    typical = statistics.median(sizes) if sizes else 10.
    result = []
    current = []
    top = 0.
    last_bottom = None

    def flush():
        if current:
            result.append((top, "\n".join(current)))
            current.clear()

    for line in lines:
        content = line["text"].strip()
        if not content:
            continue
        line_sizes = [float(char.get("size", typical)) for char in line.get("chars", [])]
        size = statistics.median(line_sizes) if line_sizes else typical
        heading = size >= typical * 1.3 and len(content) < 130
        if heading or (last_bottom is not None and line["top"] - last_bottom > typical * .75):
            flush()
        if heading:
            result.append((line["top"], ("# " if size >= typical * 1.65 else "## ") + content))
        else:
            if not current:
                top = line["top"]
            current.append(content)
        last_bottom = line["bottom"]
    flush()
    return result


def to_markdown(source, language=""):
    extension = source.suffix.lower()
    if extension == ".pdf":
        return pdf_markdown(source, language)
    if extension in {".txt", ".csv", ".tsv", ".html", ".htm", ".rtf"}:
        return text_markdown(source)
    return shared_markdown(source)


_plain_number = re.compile(r"^-?(?:0|[1-9]\d*)(?:\.\d+)?$")


def csv_to_xlsx(source):
    rows = rows_from_csv(source)
    if len(rows) > 1_048_576 or max(map(len, rows), default=0) > 16_384:
        raise ValueError("Excel 행 또는 열 수 제한을 넘었습니다.")
    book = Workbook(write_only=True)
    sheet = book.create_sheet("Sheet1")
    for row in rows:
        cells = []
        for value in row:
            if len(value) > 32_767:
                raise ValueError("Excel 셀의 최대 글자 수를 넘었습니다.")
            if _plain_number.fullmatch(value) and len(re.sub(r"\D", "", value)) <= 15:
                cell = WriteOnlyCell(sheet, value=float(value) if "." in value else int(value))
            else:
                cell = WriteOnlyCell(sheet, value=value)
                cell.data_type = "s"  # Literal values including leading-zero IDs and formula-like text.
            cells.append(cell)
        sheet.append(cells)
    with tempfile.TemporaryDirectory(prefix="fanak-xlsx-") as folder:
        temp = Path(folder) / "result.xlsx"
        book.save(temp)
        return publish(source, "", "xlsx", temp)


def libreoffice_executable():
    candidates = [Path("/Applications/LibreOffice.app/Contents/MacOS/soffice"), Path.home() / "Applications/LibreOffice.app/Contents/MacOS/soffice"]
    for directory in (Path("C:/Program Files"), Path("C:/Program Files (x86)")):
        candidates.append(directory / "LibreOffice/program/soffice.exe")
    command = shutil.which("soffice")
    if command:
        candidates.insert(0, Path(command))
    return next((path for path in candidates if path.is_file()), None)


def office_convert_file(source, extension, folder):
    executable = libreoffice_executable()
    if executable is None:
        raise RuntimeError("문서를 PDF로 내보내거나 옛 Word 형식을 변환하려면 LibreOffice를 먼저 설치해 주세요.")
    folder = Path(folder)
    profile = folder / "office-profile"
    profile.mkdir(exist_ok=True)
    # A private LibreOffice profile prevents interference with open documents in the user's session.
    fmt = "docx:Office Open XML Text" if extension == "docx" else extension
    result = subprocess.run([str(executable), "-env:UserInstallation=" + profile.as_uri(), "--headless", "--nologo", "--nodefault", "--convert-to", fmt, "--outdir", str(folder), str(source.resolve())], capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=420)
    converted = folder / (source.stem + "." + extension)
    if result.returncode or not converted.is_file() or converted.stat().st_size == 0:
        raise RuntimeError("문서를 변환할 수 없습니다. " + (result.stderr.strip() or result.stdout.strip()))
    return converted


def markdown_to_word(markdown, target):
    """Recover editable content from old Hangul using the original Fanak reader."""
    word = WordDocument()
    tokens = MarkdownIt("commonmark", {"html": False}).enable("table").parse(markdown.read_text(encoding="utf-8"))
    heading = None
    paragraph = None
    table_rows = []
    current_row = None
    in_table = False
    bold, italic = False, False
    for token in tokens:
        kind = token.type
        if kind == "heading_open":
            heading = int(token.tag[1:])
        elif kind == "heading_close":
            heading = None
        elif kind == "table_open":
            in_table = True
            table_rows = []
        elif kind == "tr_open":
            current_row = []
        elif kind == "tr_close":
            table_rows.append(current_row)
        elif kind == "table_close":
            in_table = False
            if table_rows:
                table = word.add_table(rows=len(table_rows), cols=max(map(len, table_rows)))
                table.style = "Table Grid"
                for r, values in enumerate(table_rows):
                    for c, value in enumerate(values):
                        table.cell(r, c).text = value
        elif kind == "inline":
            if in_table:
                current_row.append("".join(child.content for child in token.children or [] if child.type in ("text", "code_inline")))
                continue
            paragraph = word.add_heading(level=min(heading, 9)) if heading else word.add_paragraph()
            for child in token.children or []:
                if child.type == "strong_open":
                    bold = True
                elif child.type == "strong_close":
                    bold = False
                elif child.type == "em_open":
                    italic = True
                elif child.type == "em_close":
                    italic = False
                elif child.type in ("text", "code_inline"):
                    run = paragraph.add_run(child.content)
                    run.bold, run.italic = bold, italic
                elif child.type in ("softbreak", "hardbreak"):
                    paragraph.add_run().add_break()
                elif child.type == "image":
                    path = local_image(markdown, child.attrGet("src") or "")
                    if path:
                        try:
                            paragraph.add_run().add_picture(str(path), width=Inches(4))
                        except (ValueError, OSError):
                            paragraph.add_run(child.content)
        elif kind in ("fence", "code_block"):
            word.add_paragraph(token.content)
    word.save(target)
    return target


def hangul_to_word_file(source, folder):
    from jakal_hwpx import Document

    target = Path(folder) / "converted.docx"
    try:
        Document.open(str(source)).save(str(target))
        WordDocument(target)  # Validate the package before returning.
    except Exception:
        target.unlink(missing_ok=True)
        staged = Path(folder) / source.name
        if staged.resolve() != source.resolve():
            shutil.copy2(source, staged)
        markdown = shared_markdown(staged)
        markdown_to_word(markdown, target)
    return target


def hangul_to_word(source):
    with tempfile.TemporaryDirectory(prefix="fanak-docx-") as folder:
        return publish(source, "", "docx", hangul_to_word_file(source, Path(folder)))


def word_to_hangul(source):
    from jakal_hwpx import Document

    with tempfile.TemporaryDirectory(prefix="fanak-hwp-") as folder:
        folder = Path(folder)
        input_path = source
        if source.suffix.lower() == ".doc":
            input_path = office_convert_file(source, "docx", folder)
        elif source.suffix.lower() == ".docm":
            # The DOCX addon uses the OOXML package. Save via LibreOffice when its macro-enabled type is unsupported.
            input_path = office_convert_file(source, "docx", folder)
        target = folder / "converted.hwp"
        Document.open(str(input_path)).save(str(target))
        if not target.is_file() or target.read_bytes()[:8] != bytes.fromhex("D0 CF 11 E0 A1 B1 1A E1"):
            raise RuntimeError("HWP 문서가 제대로 만들어지지 않았습니다.")
        Document.open(str(target))
        return publish(source, "", "hwp", target)


def document_to_pdf(source):
    with tempfile.TemporaryDirectory(prefix="fanak-office-") as folder:
        folder = Path(folder)
        extension = source.suffix.lower()
        if extension in HWP_EXTS:
            input_path = hangul_to_word_file(source, folder)
        elif extension in {".html", ".htm"}:
            input_path = folder / "sanitized.html"
            input_path.write_text(str(clean_html(source)), encoding="utf-8")
        elif extension == ".txt":
            input_path = folder / "input.txt"
            input_path.write_text(decode_text(source.read_bytes()), encoding="utf-8-sig")
        elif extension in {".csv", ".tsv"}:
            input_path = folder / "input.xlsx"
            book = Workbook()
            for row in rows_from_csv(source):
                book.active.append(row)
                for cell in book.active[book.active.max_row]:
                    cell.data_type = "s"
            book.active.sheet_properties.pageSetUpPr.fitToPage = True
            book.active.page_setup.fitToWidth = 1
            book.active.page_setup.fitToHeight = 0
            book.save(input_path)
        else:
            input_path = source
        output = office_convert_file(input_path, "pdf", folder)
        if not output.read_bytes().startswith(b"%PDF-"):
            raise RuntimeError("PDF 파일을 확인할 수 없습니다.")
        return publish(source, "", "pdf", output)
