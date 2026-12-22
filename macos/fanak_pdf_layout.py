"""Recover PDF reading order from PDFMiner text boxes and ruled tables."""
from __future__ import annotations

import re
import statistics
from dataclasses import dataclass

import pdfplumber
from pdfminer.layout import LTChar, LTContainer, LTFigure, LTTextBoxHorizontal, LTTextLineHorizontal
from pdfplumber.utils import chars_to_textmap

import fanak_core as core

LAYOUT = {"boxes_flow": .5, "line_margin": .35, "word_margin": .15, "all_texts": True}


@dataclass
class Block:
    kind: str
    bbox: tuple
    content: object
    widths: tuple = ()
    image: object = None
    row_spans: tuple = ()


@dataclass
class LayoutGroup:
    boxes: list
    chars: list


def layout_groups(page):
    """Keep form XObject text separate from outer-page overlay text."""
    groups = [LayoutGroup([], [])]

    def visit(obj, group, inside_box=False):
        if isinstance(obj, LTChar):
            char = page.process_object(obj)
            if char.get("upright", True):
                group.chars.append(char)
        elif isinstance(obj, LTFigure):
            nested = LayoutGroup([], [])
            groups.append(nested)
            for child in obj:
                visit(child, nested)
        elif isinstance(obj, LTTextBoxHorizontal):
            group.boxes.append(bbox(page.process_object(obj)))
            for child in obj:
                visit(child, group, True)
        elif isinstance(obj, LTTextLineHorizontal):
            if not inside_box:
                group.boxes.append(bbox(page.process_object(obj)))
            for child in obj:
                visit(child, group, True)
        elif isinstance(obj, LTContainer):
            for child in obj:
                visit(child, group, inside_box)

    for obj in page.layout:
        visit(obj, groups[0])
    return [group for group in groups if any(c.get("text", "").strip() for c in group.chars)]


def area(box):
    return max(0, box[2] - box[0]) * max(0, box[3] - box[1])


def intersection(left, right):
    return area((max(left[0], right[0]), max(left[1], right[1]), min(left[2], right[2]), min(left[3], right[3])))


def bbox(obj):
    return obj["x0"], obj["top"], obj["x1"], obj["bottom"]


def char_key(char):
    return (char.get("text"), char.get("fontname"), *bbox(char))


def bounds_of(chars):
    return (min(c["x0"] for c in chars), min(c["top"] for c in chars), max(c["x1"] for c in chars), max(c["bottom"] for c in chars))


def within(char, bounds, tolerance=0):
    left, top, right, bottom = bounds
    return left - tolerance <= (char["x0"] + char["x1"]) / 2 <= right + tolerance and top - tolerance <= (char["top"] + char["bottom"]) / 2 <= bottom + tolerance


def text_lines(chars):
    if not chars:
        return []
    return [line for line in chars_to_textmap(chars, layout_bbox=bounds_of(chars)).extract_text_lines(return_chars=True) if line["text"].strip()]


def reflow(lines):
    text = " ".join(re.sub(r"\s+", " ", line).strip() for line in lines if line.strip())
    return re.sub(r"(?<=[A-Za-z])-\s+(?=[a-z])", "-", text).strip()


def is_page_number(value):
    return re.fullmatch(r"\s*[-–—]?\s*\d+\s*[-–—]?\s*", value) is not None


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


def ruled_regions(page, existing):
    """Find tables with horizontal rules but without vertical borders."""
    groups = []
    for line in page.lines:
        left, top, right, bottom = bbox(line)
        if bottom - top > 2 or right - left < 55:
            continue
        group = next((g for g in groups if abs(g[0] - left) <= 2 and abs(g[1] - right) <= 2), None)
        if group is None:
            group = [left, right, []]
            groups.append(group)
        group[2].append(top)
    candidates = []
    horizontal = [bbox(line) for line in page.lines if line["bottom"] - line["top"] <= 2 and line["width"] > 30]
    for left, right, ys in groups:
        distinct = []
        for y in sorted(ys):
            if not distinct or y - distinct[-1] > 1:
                distinct.append(y)
        if len(distinct) < 3:
            continue
        typical_gap = statistics.median(b - a for a, b in zip(distinct, distinct[1:]))
        runs = [[distinct[0]]]
        for y in distinct[1:]:
            if y - runs[-1][-1] > max(55, typical_gap * 3):
                runs.append([])
            runs[-1].append(y)
        for run in runs:
            if len(run) < 3 or run[-1] - run[0] < 32:
                continue
            if len(run) == 3:
                # A table with merged vertical cells may only have three full-width rules.
                # Its shorter internal rules identify the enclosing table rather than a sub-table.
                partial = {round(line[1]) for line in horizontal if left - 2 <= line[0] and line[2] <= right + 2 and run[0] + 2 < line[1] < run[-1] - 2 and line[2] - line[0] < right - left - 3}
                if len(partial) < 3:
                    continue
            bounds = (max(0, left - .5), max(0, run[0] - .5), min(page.width, right + .5), min(page.height, run[-1] + .5))
            if not any(intersection(bounds, b.bbox) / area(bounds) > .4 for b in existing):
                candidates.append(bounds)
    return sorted(candidates, key=area, reverse=True)


def ruled_tables(page, existing):
    result = []
    settings = {"vertical_strategy": "text", "horizontal_strategy": "lines", "min_words_vertical": 2, "intersection_tolerance": 8}
    for bounds in ruled_regions(page, existing):
        if any(intersection(bounds, b.bbox) / area(bounds) > .4 for b in result):
            continue
        crop = page.crop(bounds, strict=False)
        grids = crop.find_tables(settings)
        if not grids:
            continue
        grid = max(grids, key=lambda table: area(table.bbox))
        xs = sorted({value for cell in grid.cells for value in (cell[0], cell[2])})
        ys = sorted({value for cell in grid.cells for value in (cell[1], cell[3])})
        if len(xs) < 3 or len(ys) < 3:
            continue
        full_grid = (grid.bbox[3] - grid.bbox[1]) / (bounds[3] - bounds[1]) >= .80 and (grid.bbox[2] - grid.bbox[0]) / (bounds[2] - bounds[0]) >= .80
        words = crop.extract_words(x_tolerance=1.5, return_chars=True)
        # Extend the table to its actual rules; text-aligned edges can clip the first/last column.
        xs[0], xs[-1] = bounds[0], bounds[2]
        ys[0], ys[-1] = bounds[1], bounds[3]

        def cuts_word(x):
            return any(w["x0"] + .8 < x < w["x1"] - .8 for w in words)

        conflicts = [i for i in range(1, len(xs) - 1) if cuts_word(xs[i])]
        reliable = full_grid and len(xs) <= 8 and len(conflicts) <= 1 and min(b - a for a, b in zip(xs, xs[1:])) >= 14
        if reliable and conflicts:
            i = conflicts[0]
            original = xs[i]
            choices = [original + offset for offset in range(-14, 15) if xs[i - 1] + 14 < original + offset < xs[i + 1] - 14 and not cuts_word(original + offset)]
            if choices:
                xs[i] = min(choices, key=lambda x: abs(x - original))
            else:
                reliable = False
        if reliable:
            # Assign whole words by their centers exactly once. Cropping each cell separately
            # can duplicate words whose bounding boxes slightly overlap a horizontal rule.
            cells = [[[] for _ in xs[1:]] for _ in ys[1:]]
            for word in words:
                x = (word["x0"] + word["x1"]) / 2
                y = (word["top"] + word["bottom"]) / 2
                row = next((i for i, (top, bottom) in enumerate(zip(ys, ys[1:])) if top <= y < bottom), None)
                col = next((i for i, (left, right) in enumerate(zip(xs, xs[1:])) if left <= x < right), None)
                if row is not None and col is not None:
                    cells[row][col].extend(word["chars"])
                else:
                    reliable = False
                    break
            rows = [["\n".join(line["text"] for line in text_lines(chars)) for chars in row] for row in cells]
            if reliable and sum(sum(bool(cell.strip()) for cell in row) >= 2 for row in rows) >= 2:
                rules = [bbox(line) for line in crop.lines if line["bottom"] - line["top"] <= 2]
                spans = []
                for col, (left, right) in enumerate(zip(xs, xs[1:])):
                    start = 0
                    for row in range(1, len(rows) + 1):
                        separator = row == len(rows) or any(abs(rule[1] - ys[row]) <= 2 and min(right, rule[2]) - max(left, rule[0]) >= .6 * (right - left) for rule in rules)
                        if not separator:
                            continue
                        if row - start > 1:
                            combined = "\n".join(rows[i][col] for i in range(start, row) if rows[i][col])
                            rows[start][col] = combined
                            for i in range(start + 1, row):
                                rows[i][col] = ""
                            spans.append((start, row - 1, col))
                        start = row
                result.append(Block("table", bounds, rows, tuple(b - a for a, b in zip(xs, xs[1:])), row_spans=tuple(spans)))
                continue
        # Complex merged headers or crossed words make numerical cell assignment unreliable.
        # Preserve the exact rendered table and keep its readable text for TXT/Markdown export.
        result.append(Block("table_image", bounds, crop.extract_text(x_tolerance=1.5) or ""))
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


def merge_text_blocks(blocks, typical):
    """Join adjacent line boxes within a column without merging across columns."""
    merged = []
    last = None
    for block in blocks:
        if merged and last is not None and last.kind == block.kind == "text":
            a, b = last.bbox, block.bbox
            overlap = min(a[2], b[2]) - max(a[0], b[0])
            gap = b[1] - a[3]
            indent = abs(b[0] - a[0])
            starts_section = bool(re.match(r"^(?:[ⅠⅡⅢⅣⅤ]+[.．]|\d+\s*[.)]\s+)", block.content))
            if not starts_section and 0 <= gap <= max(6, typical * .9) and indent <= 18 and overlap >= .65 * min(a[2] - a[0], b[2] - b[0]) and not (last.content.endswith((".", ":", "?", "!")) and b[0] - a[0] > 4):
                previous = merged[-1]
                previous.content = reflow([previous.content, block.content])
                previous.bbox = (min(previous.bbox[0], b[0]), min(previous.bbox[1], b[1]), max(previous.bbox[2], b[2]), max(previous.bbox[3], b[3]))
                last = block
                continue
        merged.append(block)
        last = block
    return merged


def restore_column_order(blocks, typical):
    """Detect row-wise interleaving across a persistent gutter and recover column reading order."""
    eligible = [block for block in blocks if block.kind != "margin" and block.bbox[2] - block.bbox[0] >= 20]
    if len(eligible) < 10:
        return blocks
    left = min(block.bbox[0] for block in eligible)
    right = max(block.bbox[2] for block in eligible)
    width = right - left
    if width < 80:
        return blocks

    def side(block, cut):
        a, _, b, _ = block.bbox
        if b <= cut + 1: return -1
        if a >= cut - 1: return 1
        return 0

    candidates = []
    for cut in range(round(left + width * .22), round(right - width * .22), 2):
        lhs = [block for block in eligible if side(block, cut) == -1]
        rhs = [block for block in eligible if side(block, cut) == 1]
        crossing = len(eligible) - len(lhs) - len(rhs)
        if min(len(lhs), len(rhs)) < 4 or crossing > len(eligible) * .18:
            continue
        overlap = min(max(b.bbox[3] for b in lhs), max(b.bbox[3] for b in rhs)) - max(min(b.bbox[1] for b in lhs), min(b.bbox[1] for b in rhs))
        if overlap < 45:
            continue
        candidates.append((min(len(lhs), len(rhs)) - crossing * 2, cut))
    if not candidates:
        return blocks
    _, cut = max(candidates)
    sided = [(block, side(block, cut)) for block in eligible if side(block, cut)]
    nearby_switches = sum(a_side != b_side and abs(a.bbox[1] - b.bbox[1]) <= max(24, typical * 3) for (a, a_side), (b, b_side) in zip(sided, sided[1:]))
    if nearby_switches < 4:
        return blocks  # Already in column reading order; leave it intact.

    headers = sorted([b for b in blocks if side(b, cut) == 0 or (b.kind == "margin" and b.bbox[1] < min(x.bbox[1] for x in eligible))], key=lambda b: b.bbox[1])
    remaining = [b for b in blocks if b not in headers]
    ordered = []
    for header in headers:
        band = [b for b in remaining if (b.bbox[1] + b.bbox[3]) / 2 < header.bbox[1]]
        ordered.extend(sorted(band, key=lambda b: (side(b, cut), b.bbox[1], b.bbox[0])))
        remaining = [b for b in remaining if b not in band]
        ordered.append(header)
    ordered.extend(sorted(remaining, key=lambda b: (side(b, cut), b.bbox[1], b.bbox[0])))
    return ordered


def page_blocks(page, source, number, images=True):
    groups = layout_groups(page)
    if not groups:
        return []
    dominant = max(groups, key=lambda group: len(group.chars))
    dominant_bounds = bounds_of(dominant.chars)
    # Short text layers placed over a larger form must remain separate from its text.
    overlays = {id(group) for group in groups if group is not dominant and len(group.chars) < max(40, len(dominant.chars) * .08) and area(bounds_of(group.chars)) > 0 and intersection(bounds_of(group.chars), dominant_bounds) / area(bounds_of(group.chars)) > .85}
    body_chars = {char_key(c) for group in groups if id(group) not in overlays for c in group.chars}
    body_page = page.filter(lambda item: item.get("object_type") != "char" or char_key(item) in body_chars)
    tables = table_blocks(body_page)
    tables.extend(ruled_tables(body_page, tables))
    upright = [char for group in groups for char in group.chars if char.get("text", "").strip()]
    typical = statistics.median([char["size"] for char in upright]) if upright else 10
    blocks = []
    overlay_blocks = []
    for group in groups:
        if id(group) in overlays:
            value = reflow([line["text"] for line in text_lines(group.chars)])
            if value:
                overlay_blocks.append(Block("margin", bounds_of(group.chars), value))
            continue
        excluded = {id(c) for c in group.chars if any(within(c, table.bbox) for table in tables)}
        covered = set(excluded)
        group_blocks = []
        for index, bounds in enumerate(group.boxes):
            box_area = area(bounds)
            if box_area <= 0 or any(intersection(bounds, table.bbox) / box_area > .65 for table in tables):
                continue
            if any(i != index and area(other) > box_area * 2 and intersection(bounds, other) / box_area > .92 for i, other in enumerate(group.boxes)):
                continue
            selected = [c for c in group.chars if id(c) not in covered and within(c, bounds, .3)]
            lines = text_lines(selected)
            if not lines:
                continue
            texts = [line["text"] for line in lines]
            content = reflow(texts)
            if not content:
                continue
            covered.update(map(id, selected))
            chars = [char for line in lines for char in line.get("chars", []) if char.get("text", "").strip()]
            size = statistics.median([char["size"] for char in chars]) if chars else typical
            first = texts[0].strip()
            first_chars = lines[0].get("chars", [])
            bold = sum("bold" in char.get("fontname", "").lower() for char in first_chars) >= max(1, len(first_chars) * .7)
            if bounds[1] < page.height * .085 or bounds[3] > page.height * .955 or (bounds[3] > page.height * .90 and is_page_number(content)):
                group_blocks.append(Block("margin", bounds, content))
            elif size >= typical * 1.45 and len(content) < 250:
                group_blocks.append(Block("title", bounds, content))
            elif len(first) < 100 and (bold or (first.isupper() and any(c.isalpha() for c in first))) and not first.rstrip().endswith(('.', ':')):
                group_blocks.append(Block("heading", bounds, first))
                if len(texts) > 1:
                    group_blocks.append(Block("text", bounds, reflow(texts[1:])))
            else:
                group_blocks.append(Block("text", bounds, content))
        # Some PDF producers emit loose characters without layout boxes. Keep them rather
        # than silently losing text, especially when the main text layer is a Form XObject.
        remaining = [c for c in group.chars if id(c) not in covered and c.get("text", "").strip()]
        if remaining:
            value = reflow([line["text"] for line in text_lines(remaining)])
            if value:
                insert_visual(group_blocks, Block("text", bounds_of(remaining), value))
        blocks.extend(merge_text_blocks(restore_column_order(group_blocks, typical), typical))
    for table in sorted(tables, key=lambda block: block.bbox[1]):
        insert_visual(blocks, table)
    blocks.extend(overlay_blocks)
    if images:
        rendered = None
        def render_region(bounds):
            nonlocal rendered
            if rendered is None:
                rendered = core.pdf_render(source, number, 200)
            xscale, yscale = rendered.width / page.width, rendered.height / page.height
            cropped = (max(0, round(bounds[0] * xscale)), max(0, round(bounds[1] * yscale)), min(rendered.width, round(bounds[2] * xscale)), min(rendered.height, round(bounds[3] * yscale)))
            return rendered.crop(cropped) if area(cropped) > 0 else None
        for table in tables:
            if table.kind == "table_image":
                table.image = render_region(table.bbox)
        for obj in sorted(page.images, key=lambda value: (value["top"], value["x0"])):
            bounds = bbox(obj)
            if min(bounds[2] - bounds[0], bounds[3] - bounds[1]) < 12:
                continue
            image = render_region(bounds)
            if image is not None:
                insert_visual(blocks, Block("image", bounds, image))
    return blocks


def open_layout(source):
    return pdfplumber.open(source, laparams=LAYOUT)


def scanned_page(page, text):
    if not text.strip():
        return True
    upright = sum(bool(char.get("text", "").strip()) and char.get("upright", True) for char in page.chars)
    return upright < 30 and any(area(bbox(image)) >= page.width * page.height * .45 for image in page.images)
