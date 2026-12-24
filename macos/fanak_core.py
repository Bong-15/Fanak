"""File operations for the macOS Fanak application."""
from __future__ import annotations

import csv
import io
import math
import os
import re
import shutil
import struct
import subprocess
import sys
import tempfile
import threading
from pathlib import Path

from PIL import Image, ImageChops, ImageDraw, ImageFont, ImageOps
from pillow_heif import register_heif_opener
import pikepdf
import pypdfium2 as pdfium

register_heif_opener()

APP_VERSION = "1.7.0"
IMAGE_EXTS = {".png", ".jpg", ".jpeg", ".jfif", ".tif", ".tiff", ".bmp", ".gif", ".webp", ".heic", ".heif"}
IMAGE_FORMATS = {"PNG": "png", "JPG": "jpg", "TIFF": "tiff", "BMP": "bmp", "GIF": "gif", "WEBP": "webp", "HEIC": "heic"}
HWP_EXTS = {".hwp", ".hwt", ".hwpx", ".hwtx", ".owpml", ".hml", ".hwpml"}
OFFICE_EXTS = {".doc", ".docx", ".docm", ".ppt", ".pptx", ".pptm", ".xls", ".xlsx", ".xlsm"}
MD_EXTS = HWP_EXTS | {".docx", ".docm", ".pptx", ".pptm", ".xlsx", ".xlsm", ".pdf", ".txt", ".csv", ".tsv", ".html", ".htm", ".rtf"}
DOCUMENT_EXTS = OFFICE_EXTS | HWP_EXTS | {".txt", ".html", ".htm", ".rtf", ".csv", ".tsv"}
MAX_PIXELS = 100_000_000
A4_POINTS = (595.276, 841.89)
# PDFium is not thread-safe, and a conversion may run while a window draws a preview.
PDFIUM_LOCK = threading.RLock()


class Cancelled(Exception):
    """The user stopped the work; nothing was saved for this file."""


def natural_key(name: str):
    """The order Finder shows, so scan2 comes before scan10."""
    return [(0, int(part), "") if part.isdecimal() else (1, 0, part.casefold()) for part in re.split(r"(\d+)", name) if part]


def parse_range(text: str, count: int):
    """Page numbers of a range such as "1-5, 8", or None when it does not fit the document."""
    pages = set()
    for part in re.sub(r"\s*[-~]\s*", "-", text).replace(",", " ").split():
        match = re.fullmatch(r"(\d+)(?:-(\d+))?", part)
        if not match:
            return None
        first, last = int(match[1]), int(match[2] or match[1])
        if not 1 <= first <= last <= count:
            return None
        pages.update(range(first, last + 1))
    return pages or None


def resource(name: str) -> Path:
    root = Path(getattr(sys, "_MEIPASS", Path(__file__).parent))
    path = root / name
    if not path.exists() and name == "Fanak.png" and not getattr(sys, "frozen", False):
        return root.parent / "src" / name
    return path


def app_data() -> Path:
    return Path.home() / "Library" / "Application Support" / "Fanak" if sys.platform == "darwin" else Path.home() / ".fanak-mac-dev"


def unique_path(source: Path, suffix: str, extension: str) -> Path:
    base = source.with_name(source.stem + suffix + "." + extension.lstrip("."))
    candidate = base
    index = 1
    while candidate.exists():
        candidate = base.with_name(f"{base.stem} ({index}){base.suffix}")
        index += 1
    return candidate


def write_new(source: Path, suffix: str, extension: str, data: bytes) -> Path:
    while True:
        output = unique_path(source, suffix, extension)
        try:
            stream = output.open("xb")
        except FileExistsError:
            continue
        try:
            with stream:
                stream.write(data)
        except BaseException:
            output.unlink(missing_ok=True)
            raise
        return output


def publish(source: Path, suffix: str, extension: str, temporary: Path) -> Path:
    while True:
        output = unique_path(source, suffix, extension)
        try:
            with output.open("xb") as target:
                try:
                    with temporary.open("rb") as origin:
                        shutil.copyfileobj(origin, target)
                except BaseException:
                    target.close()
                    output.unlink(missing_ok=True)
                    raise
        except FileExistsError:
            continue
        return output


def dimensions(width: int, height: int):
    if min(width, height) < 1 or width * height > MAX_PIXELS:
        raise ValueError("결과 이미지 크기는 1픽셀 이상, 총 1억 픽셀 이하여야 합니다.")


def dpi_of(image: Image.Image) -> tuple[float, float]:
    resolution = image.info.get("dpi", (96, 96))
    if not isinstance(resolution, (list, tuple)) or len(resolution) != 2:
        return (96, 96)
    values = tuple(float(n) for n in resolution)
    return tuple(n if math.isfinite(n) and n > 0 else 96 for n in values)


def load_image(path: Path) -> Image.Image:
    with Image.open(path) as original:
        dimensions(*original.size)
        dpi = dpi_of(original)
        transpose = original.getexif().get(274, 1) in (5, 6, 7, 8)
        image = ImageOps.exif_transpose(original).convert("RGBA")
        image.info["dpi"] = dpi[::-1] if transpose else dpi
        return image


def image_dimensions(path: Path):
    with Image.open(path) as image:
        size = image.size[::-1] if image.getexif().get(274, 1) in (5, 6, 7, 8) else image.size
        dimensions(*size)
        return size


def original_format(source: Path) -> str:
    extension = source.suffix.lower()
    if extension in {".jpg", ".jpeg", ".jfif"}:
        return "JPG"
    if extension in {".tif", ".tiff"}:
        return "TIFF"
    if extension in {".heif", ".heic"}:
        return "HEIC"
    return next((format for format, ext in IMAGE_FORMATS.items() if "." + ext == extension), "PNG")


def white_background(image: Image.Image) -> Image.Image:
    canvas = Image.new("RGB", image.size, "white")
    canvas.paste(image, mask=image.getchannel("A"))
    return canvas


def encode_image(image: Image.Image, format: str, quality: int = 90, dpi=None, optimize=False) -> bytes:
    if format not in IMAGE_FORMATS:
        raise ValueError("지원하지 않는 이미지 형식입니다.")
    output = io.BytesIO()
    options = {"dpi": dpi or dpi_of(image)}
    if format == "JPG":
        image = white_background(image)
        options.update(quality=quality, optimize=optimize)
    elif format == "BMP":
        image = white_background(image)
    elif format == "PNG":
        options.update(optimize=optimize)
    elif format == "TIFF":
        options.update(compression="tiff_deflate")
    elif format == "GIF":
        options = {}
    if format in {"WEBP", "HEIC"}:
        options.update(quality=quality)
    image.save(output, format={"JPG": "JPEG", "HEIC": "HEIF"}.get(format, format), **options)
    return output.getvalue()


def fit_size(width, height, bound_width, bound_height, keep_ratio=True):
    if min(bound_width, bound_height) < 1:
        raise ValueError("가로와 세로 크기는 1 이상이어야 합니다.")
    if keep_ratio:
        scale = min(bound_width / width, bound_height / height)
        target = (max(1, round(width * scale)), max(1, round(height * scale)))
    else:
        target = (bound_width, bound_height)
    dimensions(*target)
    return target


def resized(image, size):
    dimensions(*size)
    result = image.resize(size, Image.Resampling.LANCZOS)
    result.info["dpi"] = dpi_of(image)
    return result


def jpeg_dpi_only(source: Path, dpi: int) -> bytes:
    """Change JFIF/EXIF resolution without re-encoding the image scan."""
    import piexif

    original = source.read_bytes()
    if original[:2] != b"\xff\xd8":
        raise ValueError("올바른 JPEG가 아닙니다.")
    position = 2
    result = bytearray(original)
    found = False
    while position + 4 <= len(result) and result[position] == 0xff:
        marker = result[position + 1]
        if marker in (0xda, 0xd9):
            break
        size = int.from_bytes(result[position + 2:position + 4], "big")
        if size < 2 or position + 2 + size > len(result):
            raise ValueError("JPEG 메타데이터를 읽을 수 없습니다.")
        if marker == 0xe0 and size >= 16 and result[position + 4:position + 9] == b"JFIF\x00":
            result[position + 11:position + 16] = b"\x01" + struct.pack(">HH", dpi, dpi)
            found = True
            break
        position += size + 2
    if not found:
        segment = b"\xff\xe0\x00\x10JFIF\x00\x01\x02\x01" + struct.pack(">HH", dpi, dpi) + b"\x00\x00"
        result[2:2] = segment
    exif = piexif.load(original)
    exif["0th"][piexif.ImageIFD.XResolution] = (dpi, 1)
    exif["0th"][piexif.ImageIFD.YResolution] = (dpi, 1)
    exif["0th"][piexif.ImageIFD.ResolutionUnit] = 2
    output = io.BytesIO()
    piexif.insert(piexif.dump(exif), bytes(result), output)
    return output.getvalue()


def image_convert(source: Path, format="ORIGINAL", crop=None, dpi=None, resample=False, size=None, keep_ratio=True):
    image = load_image(source)
    target = original_format(source) if format == "ORIGINAL" else format
    suffix = "_변환"
    if crop is not None:
        x, y, width, height = crop
        if min(x, y) < 0 or min(width, height) < 1 or x + width > image.width or y + height > image.height:
            raise ValueError("자르기 영역이 이미지 밖에 있습니다.")
        image = image.crop((x, y, x + width, y + height))
        suffix = "_자르기"
    if size is not None:
        target_size = fit_size(*image.size, *size, keep_ratio)
        image = resized(image, target_size)
        suffix = f"_{target_size[0]}x{target_size[1]}"
    if dpi is not None:
        if not 1 <= dpi <= 2400:
            raise ValueError("DPI는 1~2400 사이이어야 합니다.")
        if target in {"GIF", "WEBP", "HEIC"}:
            target = "PNG"
        suffix = f"_{dpi}dpi"
        if resample:
            old_x, old_y = dpi_of(image)
            image = resized(image, (max(1, round(image.width * dpi / old_x)), max(1, round(image.height * dpi / old_y))))
        if target == "JPG" and crop is None and size is None and not resample and original_format(source) == "JPG":
            data = jpeg_dpi_only(source, dpi)
        else:
            data = encode_image(image, target, dpi=(dpi, dpi))
        with Image.open(io.BytesIO(data)) as check:
            if any(abs(value - dpi) > 1 for value in dpi_of(check)):
                raise ValueError("저장된 DPI를 확인할 수 없습니다.")
    else:
        data = encode_image(image, target)
    return write_new(source, suffix, IMAGE_FORMATS[target], data)


def image_compress(source: Path, format="JPG", quality=85, target_kb=None):
    if format not in {"JPG", "PNG"} or not 1 <= quality <= 100:
        raise ValueError("JPEG 품질은 1~100 사이이고 PNG도 사용할 수 있습니다.")
    image = load_image(source)
    limit = target_kb * 1024 if target_kb is not None else None
    if limit is not None and limit < 1024:
        raise ValueError("목표 용량은 1KB 이상이어야 합니다.")
    working = image
    for _ in range(30):
        data = encode_image(working, format, quality, optimize=True)
        if limit is None or len(data) <= limit:
            break
        if format == "JPG":
            low, high = 1, quality - 1
            best = None
            while low <= high:
                middle = (low + high) // 2
                candidate = encode_image(working, format, middle, optimize=True)
                if len(candidate) <= limit:
                    best = candidate
                    low = middle + 1
                else:
                    high = middle - 1
            if best is not None:
                data = best
                break
            data = encode_image(working, format, 1, optimize=True)
        scale = min(.85, math.sqrt(limit / len(data)) * .95)
        new_size = (max(1, int(working.width * scale)), max(1, int(working.height * scale)))
        if new_size == working.size:
            raise ValueError("지정한 용량으로 압축할 수 없습니다.")
        working = resized(image, new_size)
    if limit is not None and len(data) > limit:
        raise ValueError("지정한 용량으로 압축할 수 없습니다.")
    if len(data) >= source.stat().st_size:
        raise ValueError("압축 후 용량이 줄어들지 않았습니다.")
    return write_new(source, "_압축", IMAGE_FORMATS[format], data)


def panel_label(index):
    text = ""
    while index >= 0:
        text = chr(65 + index % 26) + text
        index = index // 26 - 1
    return text


def merge_layout(sizes, layout="Horizontal", columns=2, gap=10):
    if len(sizes) < 2 or gap < 0 or columns < 1:
        raise ValueError("이미지 두 장 이상과 올바른 열 수·간격을 지정하세요.")
    columns = len(sizes) if layout == "Horizontal" else (1 if layout == "Vertical" else min(columns, len(sizes)))
    rows = math.ceil(len(sizes) / columns)
    widths = [max(sizes[i][0] for i in range(column, len(sizes), columns)) for column in range(columns)]
    heights = [max(size[1] for size in sizes[row * columns:(row + 1) * columns]) for row in range(rows)]
    width, height = sum(widths) + gap * (columns - 1), sum(heights) + gap * (rows - 1)
    dimensions(width, height)
    positions = []
    for index, (w, h) in enumerate(sizes):
        row, column = divmod(index, columns)
        x = sum(widths[:column]) + gap * column + (widths[column] - w) // 2
        y = sum(heights[:row]) + gap * row + (heights[row] - h) // 2
        positions.append((x, y))
    return (width, height), positions


def compose_merge(images, sizes, layout="Horizontal", columns=2, gap=10, dpi=300, transparent=False, labels=False):
    if not 1 <= dpi <= 2400:
        raise ValueError("DPI는 1~2400 사이이어야 합니다.")
    size, positions = merge_layout(sizes, layout, columns, gap)
    canvas = Image.new("RGBA", size, (0, 0, 0, 0) if transparent else "white")
    for index, (image, (x, y)) in enumerate(zip(images, positions)):
        if image.size != sizes[index]:
            raise ValueError("병합하는 동안 이미지 크기가 바뀌었습니다.")
        canvas.alpha_composite(image, (x, y))
        if labels:
            font_size = max(10, min(48, round(min(image.size) * .11)))
            font = ImageFont.load_default(size=font_size)
            draw = ImageDraw.Draw(canvas)
            draw.text((x + 4, y + 2), panel_label(index), font=font, fill="black", stroke_width=1, stroke_fill="white")
    canvas.info["dpi"] = (dpi, dpi)
    return canvas


def merged_image(images, layout="Horizontal", columns=2, gap=10, dpi=300, transparent=False, labels=False):
    return compose_merge(images, [image.size for image in images], layout, columns, gap, dpi, transparent, labels)


def image_merge(paths, layout="Horizontal", columns=2, gap=10, dpi=300, transparent=False, labels=False, format="PNG"):
    sizes = [image_dimensions(Path(path)) for path in paths]
    image = compose_merge((load_image(Path(path)) for path in paths), sizes, layout, columns, gap, dpi, transparent, labels)
    return write_new(Path(paths[0]), "_이미지병합", IMAGE_FORMATS[format], encode_image(image, format))


def signature_image(image: Image.Image, threshold=220, trim=True):
    """Match the Windows extraction formula, including unmatting soft edges."""
    import numpy as np

    if not 56 <= threshold <= 255:
        raise ValueError("흰색 기준은 56~255 사이이어야 합니다.")
    image = image.convert("RGBA")
    result = Image.new("RGBA", image.size)
    block_height = max(1, min(256, 500_000 // image.width))
    for top in range(0, image.height, block_height):
        pixels = np.array(image.crop((0, top, image.width, min(image.height, top + block_height))), dtype=np.int32)
        minimum = pixels[:, :, :3].min(axis=2)
        alpha = np.clip((threshold - minimum) * 255 // (threshold - 55), 0, 255)
        visible = pixels[:, :, 3] * alpha // 255
        corrected = np.clip((pixels[:, :, :3] * 255 - threshold * (255 - alpha[:, :, None])) // np.maximum(1, alpha[:, :, None]), 0, 255)
        pixels[:, :, :3] = np.where(visible[:, :, None] > 0, corrected, 0)
        pixels[:, :, 3] = visible
        result.paste(Image.fromarray(pixels.astype("uint8"), "RGBA"), (0, top))
    bbox = result.getbbox()
    if bbox is None:
        raise ValueError("서명 영역을 찾지 못했습니다. 흰색 기준을 높여 보세요.")
    if trim:
        result = result.crop(bbox)
    result.info["dpi"] = dpi_of(image)
    return result


def signature_extract(source: Path, threshold=220, trim=True):
    return write_new(source, "_서명", "png", encode_image(signature_image(load_image(source), threshold, trim), "PNG"))


LOCKED_PDF = "암호가 걸린 PDF입니다. \"암호…\"에서 먼저 해제해 주세요."


def open_pdf(path: Path, restricted=False):
    """restricted also accepts a file that opens without a password but limits editing."""
    try:
        pdf = pikepdf.Pdf.open(path)
    except pikepdf.PasswordError as exc:
        raise ValueError(LOCKED_PDF) from exc
    if pdf.is_encrypted and not restricted:
        pdf.close()
        raise ValueError(LOCKED_PDF)
    return pdf


def pdf_encrypted(path: Path):
    try:
        with pikepdf.Pdf.open(path) as pdf:
            return pdf.is_encrypted
    except pikepdf.PasswordError:
        return True


def pdf_password(source: Path, password: str, protect: bool):
    """Removes a known password, or saves a copy that asks for a new one (AES-256)."""
    if not password:
        raise ValueError("암호를 입력해 주세요.")
    encrypted = pdf_encrypted(source)
    if protect and encrypted:
        raise ValueError("이미 암호가 걸린 PDF입니다. 먼저 암호를 해제해 주세요.")
    if not protect and not encrypted:
        raise ValueError("암호가 걸려 있지 않은 PDF입니다.")
    try:
        with pikepdf.Pdf.open(source, password="" if protect else password) as pdf:
            if protect:
                return save_pdf(pdf, source, "_암호설정", encryption=pikepdf.Encryption(user=password, owner=password, R=6), password=password)
            return save_pdf(pdf, source, "_암호해제")
    except pikepdf.PasswordError as exc:
        raise ValueError("암호가 맞지 않습니다.") from exc


def pdf_page_count(path: Path):
    with open_pdf(path) as pdf:
        return len(pdf.pages)


def save_pdf(pdf, source: Path, suffix: str, compress=False, must_reduce=False, encryption=False, password=""):
    with tempfile.TemporaryDirectory(prefix="fanak-") as folder:
        temp = Path(folder) / "output.pdf"
        pdf.save(temp, compress_streams=True, recompress_flate=compress, object_stream_mode=pikepdf.ObjectStreamMode.generate if compress else pikepdf.ObjectStreamMode.preserve, encryption=encryption)
        with pikepdf.Pdf.open(temp, password=password) as check:
            if len(check.pages) != len(pdf.pages):
                raise ValueError("PDF 페이지 수를 확인할 수 없습니다.")
        if must_reduce and temp.stat().st_size >= source.stat().st_size:
            raise ValueError("압축 후 용량이 줄어들지 않았습니다.")
        return publish(source, suffix, "pdf", temp)


def pdf_merge(paths):
    if len(paths) < 2:
        raise ValueError("PDF 두 개 이상을 선택하세요.")
    with pikepdf.Pdf.new() as output:
        for source in paths:
            with open_pdf(Path(source)) as pdf:
                output.pages.extend(pdf.pages)
        return save_pdf(output, Path(paths[0]), "_병합")


def pdf_edit(source: Path, pages, extract=False):
    if not pages or len({number for number, _ in pages}) != len(pages):
        raise ValueError("저장할 페이지를 선택하세요. 중복 페이지는 사용할 수 없습니다.")
    with open_pdf(source) as original, pikepdf.Pdf.new() as output:
        for number, rotation in pages:
            if not 1 <= number <= len(original.pages) or rotation not in (0, 90, 180, 270):
                raise ValueError("페이지 번호 또는 회전 각도가 올바르지 않습니다.")
            output.pages.append(original.pages[number - 1])
            if rotation:
                output.pages[-1].rotate(rotation, relative=True)
        return save_pdf(output, source, "_추출" if extract else "_편집")


def pdf_compress(source: Path, mode="Lossless"):
    if mode not in ("Lossless", "Balanced", "Small"):
        raise ValueError("압축 모드가 올바르지 않습니다.")
    with open_pdf(source) as pdf:
        if mode != "Lossless":
            quality = 85 if mode == "Balanced" else 60
            for obj in pdf.objects:
                if not isinstance(obj, pikepdf.Stream) or obj.get("/Subtype") != pikepdf.Name.Image:
                    continue
                if any(key in obj for key in ("/SMask", "/Mask", "/ImageMask", "/Decode")):
                    continue
                if obj.get("/ColorSpace") not in (pikepdf.Name.DeviceRGB, pikepdf.Name.DeviceGray) or obj.get("/BitsPerComponent") != 8:
                    continue
                try:
                    image = pikepdf.PdfImage(obj).as_pil_image()
                    if image.mode not in ("RGB", "L"):
                        continue
                    data = io.BytesIO()
                    image.save(data, format="JPEG", quality=quality, optimize=True)
                    if len(data.getvalue()) < len(obj.read_raw_bytes()):
                        obj.write(data.getvalue(), filter=pikepdf.Name.DCTDecode)
                        if "/DecodeParms" in obj:
                            del obj["/DecodeParms"]
                except (ValueError, TypeError, pikepdf.PdfError, NotImplementedError):
                    continue
        return save_pdf(pdf, source, "_압축", compress=True, must_reduce=True)


def pdf_render(source: Path, page_number: int, dpi=144, max_size=None):
    with PDFIUM_LOCK, pdfium.PdfDocument(str(source)) as document:
        if not 1 <= page_number <= len(document):
            raise ValueError("페이지 번호가 올바르지 않습니다.")
        page = document[page_number - 1]
        try:
            w, h = page.get_size()
            scale = dpi / 72
            if max_size:
                scale = min(scale, max_size / max(w, h))
            dimensions(math.ceil(w * scale), math.ceil(h * scale))
            bitmap = page.render(scale=scale)
            try:
                image = bitmap.to_pil().convert("RGBA")
                image.info["dpi"] = (dpi, dpi)
                return image.copy()
            finally:
                bitmap.close()
        finally:
            page.close()


def pdf_render_area(source: Path, page_number: int, area, pixels: int, longest=False):
    """Draws part of a page, given as fractions from its upper-left corner, at an exact pixel width (or longest side)."""
    left, top, right, bottom = area
    with PDFIUM_LOCK, pdfium.PdfDocument(str(source)) as document:
        page = document[page_number - 1]
        try:
            page_width, page_height = page.get_size()
            wide, high = page_width * (right - left), page_height * (bottom - top)
            scale = pixels / (max(wide, high) if longest else wide)
            width, height = max(1, round(wide * scale)), max(1, round(high * scale))
            dimensions(width, height)
            bitmap = pdfium.PdfBitmap.new_native(width, height, pdfium.raw.FPDFBitmap_BGRx)
            try:
                bitmap.fill_rect((255, 255, 255, 255), 0, 0, width, height)
                pdfium.raw.FPDF_RenderPageBitmap(bitmap, page, -round(left * page_width * scale), -round(top * page_height * scale),
                                                 round(page_width * scale), round(page_height * scale), 0, pdfium.raw.FPDF_ANNOT)
                return bitmap.to_pil().convert("RGB")
            finally:
                bitmap.close()
        finally:
            page.close()


def pdf_to_images(source: Path, format="PNG", dpi=300):
    count = pdf_page_count(source)
    outputs = []
    try:
        for page in range(1, count + 1):
            image = pdf_render(source, page, dpi)
            outputs.append(write_new(source, f"_{page:03}", IMAGE_FORMATS[format], encode_image(image, format)))
    except BaseException:
        for output in outputs:
            output.unlink(missing_ok=True)
        raise
    return outputs


def pdf_image_object(pdf, image: Image.Image):
    image = image.convert("RGBA")
    rgb, alpha = image.convert("RGB"), image.getchannel("A")
    obj = pdf.make_stream(rgb.tobytes())
    obj.Type = pikepdf.Name.XObject
    obj.Subtype = pikepdf.Name.Image
    obj.Width, obj.Height = image.size
    obj.BitsPerComponent = 8
    obj.ColorSpace = pikepdf.Name.DeviceRGB
    if alpha.getextrema() != (255, 255):
        mask = pdf.make_stream(alpha.tobytes())
        mask.Type = pikepdf.Name.XObject
        mask.Subtype = pikepdf.Name.Image
        mask.Width, mask.Height = image.size
        mask.BitsPerComponent = 8
        mask.ColorSpace = pikepdf.Name.DeviceGray
        obj.SMask = mask
    return obj


def images_to_pdf(paths, a4_margin_mm=None):
    """One page per picture, at its own size or, with a margin given, on an A4 sheet."""
    if a4_margin_mm is not None and not 0 <= a4_margin_mm <= 90:
        raise ValueError("A4 여백은 0~90 mm로 지정하세요.")
    with pikepdf.Pdf.new() as pdf:
        for source in paths:
            image = load_image(Path(source))
            x_dpi, y_dpi = dpi_of(image)
            width, height = image.width * 72 / x_dpi, image.height * 72 / y_dpi
            sheet, left, bottom = (max(3, width), max(3, height)), 0, 0
            if a4_margin_mm is not None:
                # The sheet turns with the picture, and a small picture is not blown up.
                sheet = A4_POINTS[::-1] if width > height else A4_POINTS
                margin = a4_margin_mm * 72 / 25.4
                scale = min(1, (sheet[0] - margin * 2) / width, (sheet[1] - margin * 2) / height)
                width, height = width * scale, height * scale
                left, bottom = (sheet[0] - width) / 2, (sheet[1] - height) / 2
            page = pdf.add_blank_page(page_size=sheet)
            obj = pdf_image_object(pdf, white_background(image))
            page.Resources = pikepdf.Dictionary(XObject=pikepdf.Dictionary(Photo=obj))
            page.Contents = pdf.make_stream(f"q {width:.8f} 0 0 {height:.8f} {left:.8f} {bottom:.8f} cm /Photo Do Q\n".encode())
        return save_pdf(pdf, Path(paths[0]), "" if len(paths) == 1 else "_병합")


def placement_matrix(page, x, y, width, height):
    if not all(math.isfinite(n) for n in (x, y, width, height)) or min(x, y) < 0 or min(width, height) <= 0 or x + width > 1.000001 or y + height > 1.000001:
        raise ValueError("서명 위치는 페이지 안에 있어야 합니다.")
    media, crop = [float(n) for n in page.mediabox], [float(n) for n in page.cropbox]
    x0, y0 = max(media[0], crop[0]), max(media[1], crop[1])
    x1, y1 = min(media[2], crop[2]), min(media[3], crop[3])
    w, h = x1 - x0, y1 - y0
    if min(w, h) <= 0:
        raise ValueError("PDF 페이지 크기를 확인할 수 없습니다.")
    rotation = int(page.get("/Rotate", 0)) % 360
    origin, right, down = {
        0: ((x0, y1), (w, 0), (0, -h)),
        90: ((x0, y0), (0, h), (w, 0)),
        180: ((x1, y0), (-w, 0), (0, h)),
        270: ((x1, y1), (0, -h), (-w, 0)),
    }[rotation]
    return (right[0] * width, right[1] * width, -down[0] * height, -down[1] * height,
            origin[0] + right[0] * x + down[0] * (y + height), origin[1] + right[1] * x + down[1] * (y + height))


def pdf_sign(source: Path, signature: Image.Image, placements):
    if not placements or signature.convert("RGBA").getchannel("A").getbbox() is None:
        raise ValueError("서명 이미지와 위치를 지정하세요.")
    with open_pdf(source) as pdf:
        obj = pdf_image_object(pdf, signature)
        groups = {}
        for number, x, y, width, height in placements:
            if not 1 <= number <= len(pdf.pages):
                raise ValueError("서명 페이지 번호가 올바르지 않습니다.")
            groups.setdefault(number, []).append((x, y, width, height))
        for number, rectangles in groups.items():
            page = pdf.pages[number - 1]
            resources = pikepdf.Dictionary(page.get("/Resources", pikepdf.Dictionary()))
            xobjects = pikepdf.Dictionary(resources.get("/XObject", pikepdf.Dictionary()))
            name = "/FanakSignature"
            i = 1
            while name in xobjects:
                name = f"/FanakSignature{i}"
                i += 1
            xobjects[name] = obj
            resources.XObject = xobjects
            page.Resources = resources
            page.contents_add(b"q\n", prepend=True)
            content = "\nQ\n"
            for rectangle in rectangles:
                matrix = " ".join(f"{number:.8f}" for number in placement_matrix(page, *rectangle))
                content += f"q {matrix} cm {name} Do Q\n"
            page.contents_add(content.encode("ascii"))
        return save_pdf(pdf, source, "_서명")


def signature_library(folder=None):
    return folder or app_data() / "Signatures"


def signatures(folder=None):
    directory = signature_library(folder)
    return sorted(directory.glob("*.png"), key=lambda path: path.stem.casefold()) if directory.is_dir() else []


def signature_name(name):
    name = name.strip()
    if not name or len(name) > 80 or name in (".", "..") or any(character in name for character in '/\\:\x00') or name.startswith("."):
        raise ValueError("등록할 서명 이름을 확인하세요.")
    return name


def register_signature(name, image, folder=None):
    name = signature_name(name)
    directory = signature_library(folder)
    directory.mkdir(parents=True, exist_ok=True)
    if any(path.stem.casefold() == name.casefold() for path in signatures(directory)):
        raise ValueError("같은 이름의 서명이 등록되어 있습니다.")
    path = directory / (name + ".png")
    data = encode_image(image, "PNG")
    with path.open("xb") as stream:
        try:
            stream.write(data)
        except BaseException:
            stream.close()
            path.unlink(missing_ok=True)
            raise
    return path


def rename_signature(path, name):
    name = signature_name(name)
    target = path.with_name(name + ".png")
    if target == path:
        return path
    if any(other != path and other.stem.casefold() == name.casefold() for other in signatures(path.parent)):
        raise ValueError("같은 이름의 서명이 등록되어 있습니다.")
    path.rename(target)
    return target


def ocr_executable():
    executable = resource("fanak-ocr")
    if not executable.is_file():
        raise RuntimeError("macOS OCR 도구를 찾지 못했습니다.")
    return executable


def ocr_languages():
    import json
    result = subprocess.run([str(ocr_executable()), "--languages"], capture_output=True, text=True, encoding="utf-8", check=True, timeout=30)
    return json.loads(result.stdout)


def run_ocr(image: Image.Image, language, *options):
    with tempfile.TemporaryDirectory(prefix="fanak-ocr-") as folder:
        path = Path(folder) / "image.png"
        working = image.copy()
        working.thumbnail((10000, 10000), Image.Resampling.LANCZOS)
        white_background(working).save(path)
        args = [str(ocr_executable()), *options, str(path)]
        if language:
            args.append(language)
        result = subprocess.run(args, capture_output=True, text=True, encoding="utf-8", timeout=120)
        if result.returncode:
            raise RuntimeError(result.stderr.strip() or "OCR을 실행할 수 없습니다.")
        return result.stdout.strip()


def ocr_text(image: Image.Image, language=""):
    return run_ocr(image, language)


def ocr_lines(image: Image.Image, language=""):
    """Recognised lines with their words. A quad lists the upper-left, upper-right, lower-right and lower-left
    corners as fractions of the image, measured from its upper-left corner."""
    import json
    return json.loads(run_ocr(image, language, "--words"))


def ocr_save(source, language="", edited=None):
    text = edited if edited is not None else ocr_text(load_image(source), language)
    if not text.strip():
        raise ValueError("이미지에서 글자를 인식하지 못했습니다.")
    return write_new(source, "_OCR", "txt", (text.strip() + "\n").encode("utf-8"))
