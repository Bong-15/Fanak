"""Recover PDF reading order from PDFMiner text boxes and ruled tables."""
from __future__ import annotations

import re
import statistics
from dataclasses import dataclass

import pdfplumber

import fanak_core as core

LAYOUT = {"boxes_flow": .5, "line_margin": .35, "word_margin": .15}


@dataclass
class Block:
    kind: str
    bbox: tuple
    content: object
    widths: tuple = ()


def area(box):
    return max(0, box[2] - box[0]) * max(0, box[3] - box[1])


def intersection(left, right):
    return area((max(left[0], right[0]), max(left[1], right[1]), min(left[2], right[2]), min(left[3], right[3])))


def bbox(obj):
    return obj["x0"], obj["top"], obj["x1"], obj["bottom"]


def reflow(lines):
    text = " ".join(re.sub(r"\s+", " ", line).strip() for line in lines if line.strip())
    return re.sub(r"(?<=[A-Za-z])-\s+(?=[a-z])", "-", text).strip()


def table_blocks(page):
    result = []
    for table in page.find_tables():
        rows = table.extract()
        if not rows or max(map(len, rows)) < 2:
            continue
        cols = max(map(len, rows))
        widths = ()
        columns = None
        for row in table.rows:
            if len(row.cells) == cols and all(cell is not None for cell in row.cells):
                widths = tuple(cell[2] - cell[0] for cell in row.cells)
                columns = [(cell[0], cell[2]) for cell in row.cells]
                break
        # Many journal tables have horizontal rules, but vertical boundaries only
        # in the heading row. Project those columns through the data rows.
        if columns and len(rows) >= 3:
            for index, row in enumerate(table.rows):
                if index in (0, len(rows) - 1) or all(cell is not None for cell in row.cells):
                    continue
                top, bottom = row.bbox[1], row.bbox[3]
                values = [page.crop((left, top, right, bottom), strict=False).extract_text(x_tolerance=1.5) or "" for left, right in columns]
                if sum(bool(value.strip()) for value in values) >= 2:
                    rows[index] = values
        if sum(sum(bool(cell and cell.strip()) for cell in row) >= 2 for row in rows) < 2:
            continue
        result.append(Block("table", table.bbox, rows, widths))
    return result


def insert_visual(blocks, visual):
    # PDFMiner already orders columns. Place a full-width table/figure before the
    # following text; small images belong before the first overlapping-column caption.
    index = len(blocks)
    for i, block in enumerate(blocks):
        overlap = min(block.bbox[2], visual.bbox[2]) - max(block.bbox[0], visual.bbox[0])
        if overlap > 0 and block.bbox[1] >= visual.bbox[3] - 2:
            index = i
            break
    blocks.insert(index, visual)


def page_blocks(page, source, number, images=True):
    tables = table_blocks(page)
    objects = page.objects.get("textboxhorizontal", [])
    boxes = [bbox(obj) for obj in objects]
    upright = [char for char in page.chars if char.get("upright", True) and char.get("text", "").strip()]
    typical = statistics.median([char["size"] for char in upright]) if upright else 10
    blocks = []
    for index, (obj, bounds) in enumerate(zip(objects, boxes)):
        box_area = area(bounds)
        if box_area <= 0 or any(intersection(bounds, table.bbox) / box_area > .65 for table in tables):
            continue
        if any(i != index and area(other) > box_area * 2 and intersection(bounds, other) / box_area > .92 for i, other in enumerate(boxes)):
            continue
        if bounds[2] - bounds[0] < 15 and (bounds[0] > page.width * .92 or bounds[2] < page.width * .08):
            continue
        clipped = (max(0, bounds[0] - .3), max(0, bounds[1] - .3), min(page.width, bounds[2] + .3), min(page.height, bounds[3] + .3))
        if area(clipped) <= 0:
            continue
        crop = page.crop(clipped, strict=False).filter(lambda item: item.get("object_type") != "char" or item.get("upright", True))
        lines = [line for line in crop.extract_text_lines(return_chars=True) if line["text"].strip()]
        if not lines:
            continue
        texts = [line["text"] for line in lines]
        content = reflow(texts)
        if not content:
            continue
        chars = [char for line in lines for char in line.get("chars", []) if char.get("text", "").strip()]
        size = statistics.median([char["size"] for char in chars]) if chars else typical
        first = texts[0].strip()
        first_chars = lines[0].get("chars", [])
        bold = sum("bold" in char.get("fontname", "").lower() for char in first_chars) >= max(1, len(first_chars) * .7)
        if bounds[1] < page.height * .045 or bounds[3] > page.height * .955 or (len(content) < 4 and content.isdigit()):
            blocks.append(Block("margin", bounds, content))
        elif size >= typical * 1.45 and len(content) < 250:
            blocks.append(Block("title", bounds, content))
        elif len(first) < 100 and (bold or (first.isupper() and any(c.isalpha() for c in first))) and not first.rstrip().endswith(('.', ':')):
            blocks.append(Block("heading", bounds, first))
            if len(texts) > 1:
                blocks.append(Block("text", bounds, reflow(texts[1:])))
        else:
            blocks.append(Block("text", bounds, content))
    for table in sorted(tables, key=lambda block: block.bbox[1]):
        insert_visual(blocks, table)
    if images:
        rendered = None
        for obj in sorted(page.images, key=lambda value: (value["top"], value["x0"])):
            bounds = bbox(obj)
            if min(bounds[2] - bounds[0], bounds[3] - bounds[1]) < 12:
                continue
            if rendered is None:
                rendered = core.pdf_render(source, number, 200)
            xscale, yscale = rendered.width / page.width, rendered.height / page.height
            crop = (max(0, round(bounds[0] * xscale)), max(0, round(bounds[1] * yscale)), min(rendered.width, round(bounds[2] * xscale)), min(rendered.height, round(bounds[3] * yscale)))
            if area(crop) > 0:
                insert_visual(blocks, Block("image", bounds, rendered.crop(crop)))
    return blocks


def open_layout(source):
    return pdfplumber.open(source, laparams=LAYOUT)
