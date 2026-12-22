"""Private command-line bridge for the Windows WPF application."""
import argparse
import json
import subprocess
import sys
import tempfile
from pathlib import Path

import fanak_advanced as advanced
import fanak_core as core


def windows_ocr(image, executable):
    with tempfile.TemporaryDirectory(prefix="fanak-ocr-") as folder:
        source = Path(folder) / "page.png"
        core.white_background(image).save(source)
        subprocess.run([str(executable), "--convert", "OCR", str(source)], check=True, timeout=120, creationflags=subprocess.CREATE_NO_WINDOW)
        output = next(Path(folder).glob("*.txt"), None)
        return output.read_text(encoding="utf-8-sig") if output else ""


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("action")
    parser.add_argument("source", type=Path)
    parser.add_argument("--windows-ocr", type=Path)
    parser.add_argument("--keep-canvas", action="store_true")
    parser.add_argument("--preview", type=Path)
    parser.add_argument("--dpi", type=int)
    parser.add_argument("--resample", action="store_true")
    parser.add_argument("--crop")
    args = parser.parse_args()
    try:
        if args.preview:
            advanced.background_image(args.source).save(args.preview, format="PNG")
            result = args.preview
        elif args.action in advanced.ADVANCED_ACTIONS:
            ocr = (lambda image: windows_ocr(image, args.windows_ocr)) if args.windows_ocr else None
            result = advanced.run(args.source, args.action, not args.keep_canvas, ocr)
        else:
            crop = tuple(map(int, args.crop.split(","))) if args.crop else None
            result = core.image_convert(args.source, args.action, dpi=args.dpi, resample=args.resample, crop=crop)
        print(json.dumps([str(path) for path in (result if isinstance(result, list) else [result])], ensure_ascii=True))
        return 0
    except Exception as exc:
        print(json.dumps(str(exc), ensure_ascii=True))
        return 1


if __name__ == "__main__":
    sys.exit(main())
