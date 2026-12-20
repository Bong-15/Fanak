"""Add Finder file-drop registration and version information to the app bundle."""
import importlib.metadata
import plistlib
import shutil
import sys
from pathlib import Path
from fanak_core import APP_VERSION


def configure(bundle):
    info_file = bundle / "Contents" / "Info.plist"
    with info_file.open("rb") as stream:
        info = plistlib.load(stream)
    version = APP_VERSION
    info.update(
        CFBundleDisplayName="Fanak", CFBundleShortVersionString=version, CFBundleVersion=version,
        LSApplicationCategoryType="public.app-category.utilities", LSMinimumSystemVersion="15.0", NSHighResolutionCapable=True,
        CFBundleDocumentTypes=[{
            "CFBundleTypeName": "Fanak 지원 파일", "CFBundleTypeRole": "Viewer", "LSHandlerRank": "Alternate",
            "CFBundleTypeExtensions": ["png", "jpg", "jpeg", "jfif", "tif", "tiff", "bmp", "gif", "webp", "heic", "heif", "pdf", "doc", "docx", "docm", "ppt", "pptx", "pptm", "xls", "xlsx", "xlsm", "csv", "tsv", "txt", "html", "htm", "rtf", "hwp", "hwt", "hwpx", "hwtx", "owpml", "hml", "hwpml"],
        }],
    )
    with info_file.open("wb") as stream:
        plistlib.dump(info, stream)


def license_files(destination):
    destination.mkdir(parents=True, exist_ok=True)
    index = []
    for distribution in sorted(importlib.metadata.distributions(), key=lambda package: package.metadata.get("Name", "").lower()):
        name = distribution.metadata.get("Name")
        if not name:
            continue
        index.append(f"{name} {distribution.version}\n{distribution.metadata.get('License-Expression') or distribution.metadata.get('License') or ''}\n{distribution.metadata.get('Home-page') or ''}\n")
        for relative in distribution.files or []:
            filename = Path(str(relative)).name.lower()
            if filename.startswith(("license", "licence", "copying", "notice", "copyright")) or "/licenses/" in str(relative).replace("\\", "/"):
                origin = Path(distribution.locate_file(relative))
                if origin.is_file():
                    target = destination / name / Path(str(relative)).name
                    target.parent.mkdir(parents=True, exist_ok=True)
                    shutil.copy2(origin, target)
    (destination / "packages.txt").write_text("\n".join(index), encoding="utf-8")


if __name__ == "__main__":
    app = Path(sys.argv[1])
    configure(app)
    license_files(app / "Contents" / "Resources" / "ThirdPartyLicenses")
