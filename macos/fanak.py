"""Fanak macOS desktop and command-line entry point."""
from __future__ import annotations

import argparse
import sys
from pathlib import Path

import fanak_core as core
import fanak_documents as documents
import fanak_advanced as advanced
import fanak_figure as figure
import fanak_searchable as searchable


def parser():
    command = argparse.ArgumentParser(prog="Fanak")
    command.add_argument("--convert")
    command.add_argument("--dpi", type=int)
    command.add_argument("--resample", action="store_true")
    command.add_argument("--size")
    command.add_argument("--stretch", action="store_true")
    command.add_argument("--crop")
    command.add_argument("--output-format")
    command.add_argument("--quality", type=int, default=85)
    command.add_argument("--target-kb", type=int)
    command.add_argument("--layout", choices=["Horizontal", "Vertical", "Grid"], default="Horizontal")
    command.add_argument("--columns", type=int, default=2)
    command.add_argument("--gap", type=int, default=10)
    command.add_argument("--image-dpi", type=int, default=300)
    command.add_argument("--transparent", action="store_true")
    command.add_argument("--labels", action="store_true")
    command.add_argument("--ocr-language", default="")
    command.add_argument("--pages", default="")
    command.add_argument("--extract", action="store_true")
    command.add_argument("--compression", choices=["Lossless", "Balanced", "Small"], default="Lossless")
    command.add_argument("--threshold", type=int, default=220)
    command.add_argument("--keep-canvas", action="store_true")
    command.add_argument("--signature", type=Path)
    command.add_argument("--placement", action="append", default=[])
    command.add_argument("--figure-width", type=float, default=174)
    command.add_argument("--gray", action="store_true")
    command.add_argument("--no-trim", action="store_true")
    command.add_argument("--a4", type=float, metavar="MARGIN_MM")
    command.add_argument("--set-password", action="store_true")
    command.add_argument("--password-stdin", action="store_true")
    command.add_argument("--gui-smoke", action="store_true")
    command.add_argument("--version", action="version", version=core.APP_VERSION)
    command.add_argument("files", nargs="*", type=Path)
    return command


def run_command(args):
    files = [path.resolve() for path in args.files]
    if not files or not all(path.is_file() for path in files):
        raise ValueError("변환할 파일을 확인하세요.")
    action = args.convert.upper()
    target = (args.output_format or "").upper().replace("JPEG", "JPG")
    first = files[0]
    if action == "MERGE":
        return [core.pdf_merge(files)]
    if action == "IMGMERGE":
        return [core.image_merge(files, args.layout, args.columns, args.gap, args.image_dpi, args.transparent, args.labels, target or "PNG")]
    if action == "PDF" and all(path.suffix.lower() in core.IMAGE_EXTS for path in files):
        return [core.images_to_pdf(files, args.a4)]
    if action == "PDFPASSWORD":
        # Never an argument, which every other program could read in the process list.
        if not args.password_stdin:
            raise ValueError("암호는 --password-stdin으로 전달하세요.")
        password = sys.stdin.buffer.readline().decode("utf-8").rstrip("\r\n")
        return [core.pdf_password(path, password, args.set_password) for path in files]
    if action == "PDFEDIT":
        if len(files) != 1:
            raise ValueError("PDF 한 개를 선택하세요.")
        pages = []
        for value in args.pages.split(","):
            number, _, rotation = value.partition(":")
            pages.append((int(number), int(rotation or 0)))
        return [core.pdf_edit(first, pages, args.extract)]
    if action == "PDFSIGN":
        if len(files) != 1 or args.signature is None:
            raise ValueError("PDF 한 개와 서명 파일을 지정하세요.")
        placements = []
        for entry in args.placement:
            number, x, y, width, height = entry.split(",")
            placements.append((int(number), float(x), float(y), float(width), float(height)))
        return [core.pdf_sign(first, core.load_image(args.signature), placements)]
    outputs = []
    for path in files:
        if path.suffix.lower() == ".pdf" and action in {"DOCX", "TXT"}:
            output = advanced.run(path, "PDF" + action)
        elif action in advanced.ADVANCED_ACTIONS:
            output = advanced.run(path, action, not args.keep_canvas)
        elif action == "FIGURE":
            output = figure.export(path, figure.FigureOptions(args.figure_width, args.dpi or 300, target or "TIFF", args.gray, not args.no_trim))
        elif action == "PDFOCR":
            output = searchable.create(path, args.ocr_language)
        elif action == "RESIZE":
            output = core.image_convert(path, target or "ORIGINAL", size=tuple(map(int, args.size.split(","))), keep_ratio=not args.stretch)
        elif action == "IMGCOMPRESS":
            output = core.image_compress(path, target or "JPG", args.quality, args.target_kb)
        elif action == "OCR":
            output = core.ocr_save(path, args.ocr_language)
        elif action == "SIGNATURE":
            output = core.signature_extract(path, args.threshold, not args.keep_canvas)
        elif action == "COMPRESS":
            output = core.pdf_compress(path, args.compression)
        elif action == "MD":
            output = documents.to_markdown(path, args.ocr_language)
        elif action == "XLSX":
            output = documents.csv_to_xlsx(path)
        elif action == "DOCX":
            output = documents.hangul_to_word(path)
        elif action == "HWP":
            output = documents.word_to_hangul(path)
        elif action in {"DOCPDF", "PDF"}:
            output = documents.document_to_pdf(path)
        elif action in set(core.IMAGE_FORMATS) | {"ORIGINAL", "DPI", "CROP", "PDFIMAGE"}:
            if path.suffix.lower() == ".pdf":
                output = core.pdf_to_images(path, target or (action if action in core.IMAGE_FORMATS else "PNG"), args.dpi or 300)
            else:
                output = core.image_convert(path, target or (action if action in core.IMAGE_FORMATS else "ORIGINAL"),
                                            crop=tuple(map(int, args.crop.split(","))) if args.crop else None, dpi=args.dpi, resample=args.resample)
        else:
            raise ValueError("지원하지 않는 변환입니다.")
        outputs.extend(output if isinstance(output, list) else [output])
    return outputs


def main():
    args = parser().parse_intermixed_args()
    if args.convert:
        try:
            for output in run_command(args):
                print(output)
            return 0
        except Exception as exc:
            print(str(exc), file=sys.stderr)
            return 1
    from fanak_ui import run_gui
    return run_gui([str(path) for path in args.files], args.gui_smoke)


if __name__ == "__main__":
    raise SystemExit(main())
