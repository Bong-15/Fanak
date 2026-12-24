"""Figures saved at a printed width. Pixels are never invented: a small picture keeps the ones it has,
and its file states the DPI it really reaches at that width."""
from __future__ import annotations

import io
import math
from dataclasses import dataclass, field
from pathlib import Path

from PIL import Image, ImageChops

import fanak_core as core

MIN_WIDTH_MM, MAX_WIDTH_MM = 10, 1000
WHITE = 250
SCAN_PIXELS = 2000


@dataclass
class FigureOptions:
    width_mm: float = 174
    dpi: int = 300
    format: str = "TIFF"
    gray: bool = False
    trim: bool = True
    # Filled while running: files whose pixels fall short of the requested DPI at this width.
    low_resolution: list = field(default_factory=list)


def effective_dpi(pixels, width_mm):
    return pixels / (width_mm / 25.4)


def target_pixels(width_mm, dpi):
    return max(1, round(width_mm / 25.4 * dpi))


def width_text(width_mm):
    return f"{width_mm:.1f}".removesuffix(".0")


def content_area(image):
    """The smallest box holding everything that is not white; the whole picture when nothing is."""
    red, green, blue = image.convert("RGB").split()
    darkest = ImageChops.darker(ImageChops.darker(red, green), blue)
    return darkest.point([255 if value < WHITE else 0 for value in range(256)]).getbbox() or (0, 0, *image.size)


def inspect(source: Path):
    """Pixel sizes of a picture, whole and without its white border."""
    image = core.white_background(core.load_image(source))
    left, top, right, bottom = content_area(image)
    return image.size, (right - left, bottom - top)


def save(image, source, suffix, options, dpi):
    # Journals reject an alpha channel, and 24-bit colour or 8-bit grey opens everywhere.
    image = image.convert("L" if options.gray else "RGB")
    output = io.BytesIO()
    settings = {"format": "TIFF", "compression": "tiff_lzw"} if options.format == "TIFF" else {"format": "PNG"}
    image.save(output, dpi=(dpi, dpi), **settings)
    with Image.open(io.BytesIO(output.getvalue())) as check:
        if any(abs(value - dpi) > 1 for value in core.dpi_of(check)):
            raise ValueError("저장된 DPI를 확인할 수 없습니다.")
    return core.write_new(source, f"{suffix}_{width_text(options.width_mm)}mm_{dpi}dpi", "tif" if options.format == "TIFF" else "png", output.getvalue())


def save_image(source, options):
    image = core.white_background(core.load_image(source))
    if options.trim:
        image = image.crop(content_area(image))
    target, dpi = target_pixels(options.width_mm, options.dpi), options.dpi
    if image.width >= target:
        image = core.resized(image, (target, max(1, round(image.height * target / image.width))))
    else:
        dpi = round(effective_dpi(image.width, options.width_mm))
        if dpi < 1:
            raise ValueError("이 폭으로 인쇄하기에는 이미지가 너무 작습니다.")
        if dpi < options.dpi:
            options.low_resolution.append(f"{source.name} {dpi} DPI")
    return save(image, source, "", options, dpi)


def save_pdf(source, options, cancelled):
    outputs = []
    count = core.pdf_page_count(source)
    try:
        for number in range(1, count + 1):
            if cancelled():
                break
            area = (0, 0, 1, 1)
            if options.trim:
                scan = core.pdf_render_area(source, number, area, SCAN_PIXELS, longest=True)
                left, top, right, bottom = content_area(scan)
                # One scan pixel of slack keeps a thin border line from being shaved off.
                area = (max(0, left - 1) / scan.width, max(0, top - 1) / scan.height,
                        min(scan.width, right + 1) / scan.width, min(scan.height, bottom + 1) / scan.height)
            # The page is drawn again at the final size, so lines and text stay sharp.
            image = core.pdf_render_area(source, number, area, target_pixels(options.width_mm, options.dpi))
            suffix = "" if count == 1 else f"_p{number:0{len(str(count))}}"
            outputs.append(save(image, source, suffix, options, options.dpi))
    except BaseException:
        for output in outputs:
            output.unlink(missing_ok=True)
        raise
    return outputs


def export(source: Path, options: FigureOptions, cancelled=lambda: False):
    if not math.isfinite(options.width_mm) or not MIN_WIDTH_MM <= options.width_mm <= MAX_WIDTH_MM or not 1 <= options.dpi <= 2400:
        raise ValueError(f"그림 폭은 {MIN_WIDTH_MM}~{MAX_WIDTH_MM} mm, DPI는 1~2400 사이여야 합니다.")
    if options.format not in ("TIFF", "PNG"):
        raise ValueError("논문 그림은 TIFF 또는 PNG로 저장합니다.")
    if source.suffix.lower() == ".pdf":
        return save_pdf(source, options, cancelled)
    if source.suffix.lower() in core.IMAGE_EXTS:
        return [save_image(source, options)]
    raise ValueError("이미지와 PDF에 사용할 수 있는 기능입니다.")
