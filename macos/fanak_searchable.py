"""Lays invisible, selectable text over the pages of a scan. The pages themselves are not redrawn or compressed again."""
from __future__ import annotations

import base64
import math
import unicodedata
from pathlib import Path

import pikepdf
from pikepdf import Array, Dictionary, Name
import pypdfium2 as pdfium

import fanak_core as core

RENDER_DPI = 300
MAX_SIDE = 10000
# A scan may carry a few real words, such as a download stamp, and still need reading.
STAMP_CHARS = 300
SCAN_COVERAGE = 0.5
UNREADABLE_SHARE = 0.2
DESCENT = 0.2
GLYPH_WIDTH = 0.5
FONT_NAME = Name("/FanakGlyphless")
# A TrueType font made for this. Its one glyph is a line without area: nothing to paint even if a program ignores
# the invisible mode, but with a height, because some readers drop characters that have none.
EMPTY_FONT = "AAEAAAAKAIAAAwAgT1MvMlcpSvMAAACsAAAAYGNtYXAADABTAAABDAAAACxnbHlmPFvy9QAAATgAAAAgaGVhZGEIQz0AAAFYAAAANmhoZWEFFgEvAAABkAAAACRobXR4A+gAAAAAAbQAAAAIbG9jYQAQAAAAAAG8AAAABm1heHAABAAEAAABxAAAACBuYW1lAvoPVQAAAeQAAABGcG9zdAADAAEAAAIsAAAAIAADAfQBkAAFAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAEAAAAAAAAAAAAAAABGQU5LAEAAIAAgAyD/OAAAAyAAyAAAAAEAAAAAAAADIAAAACAAAQAAAAEAAwABAAAADAAEACAAAAAEAAQAAQAAACD//wAAACD////hAAEAAAAAAAEAAP84AfQDIAACAAABAQEAAAH0/wb/OAPo/gwAAAAAAQAAAAEAAKRHeHNfDzz1AAAD6AAAAAAAAAAAAAAAAAAAAAAAAP84AfQDIAAAAAgAAgAAAAAAAAABAAADIP84AAAB9AAAAAAB9AABAAAAAAAAAAAAAAAAAAAAAgH0AAAB9AAAAAAAAAAQAAAAAQAAAAIAAwABAAAAAAABAAAAAAAAAAAAAAAAAAAAAAAAAAMAKgADAAEECQABABwAAAADAAEECQAEABwAAAADAAEECQAGABwAAABGAGEAbgBhAGsARwBsAHkAcABoAGwAZQBzAHMAAAADAAAAAAAAAAAAAAAAAAEAAAAAAAAAAAAAAAAAAAAA"


def existing_text(document, index):
    """Boxes of the readable characters on a page, and whether the page still needs text."""
    page = document[index]
    text = page.get_textpage()
    try:
        boxes, unreadable, total = [], 0, 0
        for position in range(text.count_chars()):
            code = pdfium.raw.FPDFText_GetUnicode(text, position)
            if code and chr(code).isspace():
                continue
            total += 1
            if code in (0, 0xFFFD, 0xFFFE, 0xFFFF) or pdfium.raw.FPDFText_HasUnicodeMapError(text, position) == 1:
                unreadable += 1
            boxes.append(text.get_charbox(position, loose=True))
        # The font has no usable character codes, so what is there cannot be searched anyway.
        if total and unreadable > total * UNREADABLE_SHARE:
            return [], True
        if total < 10:
            return boxes, True
        if total >= STAMP_CHARS:
            return boxes, False
        width, height = page.get_size()
        covered = sum(image_area(item) for item in page.get_objects([pdfium.raw.FPDF_PAGEOBJ_IMAGE]))
        return boxes, covered > width * height * SCAN_COVERAGE
    finally:
        text.close()
        page.close()


def image_area(item):
    """The printed size of a picture, whose matrix is relative to the forms it sits in."""
    area = abs(determinant(item))
    parent = item.container
    while parent is not None:
        area *= abs(determinant(parent))
        parent = parent.container
    return area


def determinant(item):
    matrix = item.get_matrix()
    return matrix.a * matrix.d - matrix.b * matrix.c


def unspaced(character):
    # Chinese and Japanese are written without spaces, and one between two characters would break the search.
    return "\u3000" <= character <= "\u30ff" or "\u3400" <= character <= "\u9fff" or "\uff00" <= character <= "\uffef"


def spread(line):
    """Places the words along the line by their length, for when the recogniser gives no box of their own."""
    def width(text):
        return sum(2 if unicodedata.east_asian_width(c) in "WF" else 1 for c in text)
    total = width(line["text"]) or 1
    placed, position = [], 0
    for word in line["words"]:
        start = line["text"].index(word["text"], position)
        placed.append((word["text"], width(line["text"][:start]) / total, width(line["text"][:start + len(word["text"])]) / total))
        position = start + len(word["text"])
    return placed


def place_line(line, matrix):
    """Baseline start, direction, size and the words' start and end along the baseline, in PDF units."""
    a, b, c, d, e, f = matrix

    def point(x, y):
        return a * x + c * (1 - y) + e, b * x + d * (1 - y) + f

    def corners(quad):
        return [point(quad[i], quad[i + 1]) for i in range(0, 8, 2)]

    top_left, _, right, left = corners(line["quad"])
    length, size = math.dist(left, right), math.dist(left, top_left)
    if length < .1 or size < .1:
        return None
    ux, uy = (right[0] - left[0]) / length, (right[1] - left[1]) / length

    def along(p):
        return (p[0] - left[0]) * ux + (p[1] - left[1]) * uy

    words = []
    for word in line["words"]:
        if word.get("quad"):
            _, _, end, start = corners(word["quad"])
            words.append((word["text"], along(start), along(end)))
    # Some languages report the whole line for every word. Boxes that do not follow each other are useless.
    ordered = len(words) == len(line["words"]) and all(end > start for _, start, end in words) and \
        all(second[1] > first[1] and second[1] >= first[2] - size * .5 for first, second in zip(words, words[1:]))
    if not ordered:
        words = [(text, start * length, end * length) for text, start, end in spread(line)]
    return left, (ux, uy), size, words


def draw(lines, matrix, boxes, font, codes):
    def encode(text):
        return "".join(f"{codes.setdefault(character, len(codes) + 1):04X}" for character in text)

    output = []
    for line in lines:
        placed = place_line(line, matrix)
        if placed is None:
            continue
        (left, bottom), (ux, uy), size, words = placed

        def free(word):
            # False where the page already has real text, so nothing is found twice.
            middle = (word[1] + word[2]) / 2
            x, y = left + ux * middle - uy * size / 2, bottom + uy * middle + ux * size / 2
            return not any(l <= x <= r and b <= y <= t for l, b, r, t in boxes)

        words = [word for word in words if word[0] and free(word)]
        if not words:
            continue
        output.append(f"{font} {size:.4f} Tf")
        for index, (text, start, end) in enumerate(words):
            following = words[index + 1] if index + 1 < len(words) else None
            limit = following[1] if following else end + size * GLYPH_WIDTH
            space = following is None or not (unspaced(text[-1]) and unspaced(following[0][0]))
            # Without a space the word reaches the next one, so readers do not see a gap to fill in.
            if not space and limit > start:
                end = limit
            rise = size * DESCENT
            x, y = left + ux * start - uy * rise, bottom + uy * start + ux * rise
            output.append(f"{ux:.6f} {uy:.6f} {-uy:.6f} {ux:.6f} {x:.4f} {y:.4f} Tm")
            output.append(f"{100 * (end - start) / (len(text) * GLYPH_WIDTH * size):.4f} Tz <{encode(text)}> Tj")
            if space:
                output.append(f"{max(1, 100 * (limit - end) / (GLYPH_WIDTH * size)):.4f} Tz <{encode(' ')}> Tj")
    # First on the page, so whatever state the page's own drawing leaves behind cannot move the text.
    return ("q BT 3 Tr\n" + "\n".join(output) + "\nET Q\n").encode("ascii") if output else None


def fill_font(pdf, font, codes):
    entries = [(code, character.encode("utf-16-be").hex().upper()) for character, code in codes.items()]
    unicode_map = ["/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n"
                   "/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange"]
    for start in range(0, len(entries), 100):
        block = entries[start:start + 100]
        unicode_map.append(f"{len(block)} beginbfchar\n" + "\n".join(f"<{code:04X}> <{value}>" for code, value in block) + "\nendbfchar")
    unicode_map.append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n")
    program = base64.b64decode(EMPTY_FONT)
    descriptor = pdf.make_indirect(Dictionary(
        Type=Name.FontDescriptor, FontName=FONT_NAME, Flags=4, FontBBox=Array([0, -200, 500, 800]), ItalicAngle=0,
        Ascent=800, Descent=-200, CapHeight=800, StemV=80, FontFile2=pdf.make_stream(program, Length1=len(program))))
    # Every code draws the same empty glyph.
    descendant = pdf.make_indirect(Dictionary(
        Type=Name.Font, Subtype=Name.CIDFontType2, BaseFont=FONT_NAME, DW=round(GLYPH_WIDTH * 1000), FontDescriptor=descriptor,
        CIDSystemInfo=Dictionary(Registry=pikepdf.String("Adobe"), Ordering=pikepdf.String("Identity"), Supplement=0),
        CIDToGIDMap=pdf.make_stream(b"\x00\x00" + b"\x00\x01" * len(codes))))
    font.Type, font.Subtype, font.BaseFont, font.Encoding = Name.Font, Name.Type0, FONT_NAME, Name("/Identity-H")
    font.DescendantFonts = Array([descendant])
    font.ToUnicode = pdf.make_stream("\n".join(unicode_map).encode("ascii"))


def create(source: Path, language="", progress=lambda page, count: None, cancelled=lambda: False):
    with core.open_pdf(source, restricted=True) as pdf:
        with core.PDFIUM_LOCK:
            document = pdfium.PdfDocument(str(source))
        try:
            codes, added, readable, count = {}, 0, False, len(pdf.pages)
            font = pdf.make_indirect(Dictionary())
            for index in range(count):
                if cancelled():
                    raise core.Cancelled()
                progress(index + 1, count)
                with core.PDFIUM_LOCK:
                    boxes, needed = existing_text(document, index)
                if not needed:
                    readable = True
                    continue
                image = core.pdf_render(source, index + 1, RENDER_DPI, MAX_SIDE)
                lines = core.ocr_lines(image, language)
                page = pdf.pages[index]
                name = "/FanakText"
                fonts = page.resources.get("/Font", Dictionary())
                number = 1
                while name in fonts:
                    name, number = f"/FanakText{number}", number + 1
                layer = draw(lines, core.placement_matrix(page, 0, 0, 1, 1), boxes, name, codes)
                if layer:
                    resources = Dictionary(page.resources)
                    fonts = Dictionary(fonts)
                    fonts[name] = font
                    resources.Font = fonts
                    page.obj.Resources = resources
                    page.contents_add(layer, prepend=True)
                    added += 1
        finally:
            with core.PDFIUM_LOCK:
                document.close()
        if not added:
            raise ValueError("이미 글자를 검색할 수 있는 PDF입니다. 새로 넣을 글자가 없습니다." if readable else
                             "글자를 찾지 못했습니다. 스캔 상태나 인식 언어를 확인해 주세요.")
        fill_font(pdf, font, codes)
        if cancelled():
            raise core.Cancelled()
        # A file that opens freely but restricts editing keeps that protection.
        return core.save_pdf(pdf, source, "_검색가능", encryption=pdf.is_encrypted)
