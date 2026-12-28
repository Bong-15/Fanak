"""GitHub release selection, verified downloads and Apple Silicon DMG staging."""
from __future__ import annotations

import hashlib
import json
import os
import plistlib
import re
import shutil
import ssl
import subprocess
import tempfile
import urllib.parse
import urllib.request
from dataclasses import dataclass
from pathlib import Path

import fanak_core as core
import certifi

API = "https://api.github.com/repos/Bong-15/Fanak/releases?per_page=100"
RELEASE_ROOT = "https://github.com/Bong-15/Fanak/releases/download/"


def version_tuple(value):
    if not re.fullmatch(r"\d+\.\d+(?:\.\d+)?", value):
        raise ValueError("버전 형식이 올바르지 않습니다.")
    parts = tuple(map(int, value.split(".")))
    return parts + (0,) * (3 - len(parts))


@dataclass(frozen=True)
class Release:
    version: str
    notes: str
    url: str
    sha256: str
    size: int


def select_release(releases, current):
    latest = None
    for entry in releases:
        if entry.get("draft") or entry.get("prerelease"):
            continue
        tag = entry.get("tag_name", "")
        match = re.fullmatch(r"\d{6}-macos-ver(\d+\.\d+(?:\.\d+)?)", tag)
        if not match:
            continue
        version = ".".join(map(str, version_tuple(match[1])))
        if version_tuple(version) <= version_tuple(current) or (latest and version_tuple(version) <= version_tuple(latest.version)):
            continue
        name = f"Fanak_macOS_arm64_ver{version}.dmg"
        for asset in entry.get("assets", []):
            url = f"{RELEASE_ROOT}{tag}/{name}"
            digest = asset.get("digest") or ""
            size = asset.get("size", 0)
            if asset.get("name") == name and asset.get("browser_download_url") == url and re.fullmatch(r"sha256:[0-9a-fA-F]{64}", digest) and isinstance(size, int) and size > 0:
                latest = Release(version, entry.get("body") or "", url, digest[7:].lower(), size)
    return latest


def official_url(url):
    address = urllib.parse.urlsplit(url)
    host = address.hostname or ""
    return address.scheme == "https" and (host in {"api.github.com", "github.com"} or host.endswith(".githubusercontent.com"))


class OfficialRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, request, fp, code, msg, headers, url):
        if not official_url(url):
            raise ValueError("공식 GitHub HTTPS 주소가 아닙니다.")
        return super().redirect_request(request, fp, code, msg, headers, url)


def request(url, api=False):
    if not official_url(url):
        raise ValueError("공식 GitHub HTTPS 주소가 아닙니다.")
    context = ssl.create_default_context(cafile=certifi.where())
    opener = urllib.request.build_opener(OfficialRedirect(), urllib.request.HTTPSHandler(context=context))
    headers = {"User-Agent": f"Fanak/{core.APP_VERSION}", "Accept": "application/vnd.github+json" if api else "application/octet-stream"}
    return opener.open(urllib.request.Request(url, headers=headers), timeout=30)


def check():
    with request(API, True) as response:
        return select_release(json.load(response), core.APP_VERSION)


def verify_file(file, release):
    if file.stat().st_size != release.size:
        raise ValueError("업데이트 파일 크기가 일치하지 않습니다.")
    with file.open("rb") as stream:
        digest = hashlib.file_digest(stream, "sha256").hexdigest()
    if digest != release.sha256:
        raise ValueError("업데이트 파일 SHA-256 검증 실패")


def download(release, target, progress, cancelled):
    total = 0
    with request(release.url) as response, target.open("xb") as file:
        while chunk := response.read(128 * 1024):
            if cancelled.is_set():
                raise InterruptedError("다운로드를 취소했습니다.")
            total += len(chunk)
            if total > release.size:
                raise ValueError("다운로드 크기가 일치하지 않습니다.")
            file.write(chunk)
            progress(total)
    verify_file(target, release)


def command(*args, timeout=120):
    result = subprocess.run(list(map(str, args)), check=False, capture_output=True, text=True, timeout=timeout)
    if result.returncode:
        raise RuntimeError(result.stderr.strip() or result.stdout.strip() or f"{args[0]} 실행 실패")
    return result.stdout


def validate_bundle(bundle, version):
    with (bundle / "Contents/Info.plist").open("rb") as stream:
        info = plistlib.load(stream)
    if info.get("CFBundleIdentifier") != "com.bong15.fanak" or version_tuple(info.get("CFBundleShortVersionString", "")) != version_tuple(version):
        raise ValueError("업데이트 앱 식별자 또는 버전 불일치")
    command("/usr/bin/codesign", "--verify", "--deep", "--strict", bundle)


def stage_dmg(dmg, bundle, version, work):
    if bundle.suffix != ".app" or not (bundle / "Contents/Info.plist").is_file():
        raise ValueError("응용 프로그램 폴더에 FoxDrop 앱을 먼저 설치해 주세요.")
    command("/usr/bin/hdiutil", "verify", dmg, timeout=300)
    with tempfile.TemporaryDirectory(prefix="fanak-mount-") as mounted:
        command("/usr/bin/hdiutil", "attach", "-readonly", "-nobrowse", "-mountpoint", mounted, dmg, timeout=300)
        try:
            source = Path(mounted) / "Fanak.app"
            validate_bundle(source, version)
            staged = work / "Fanak.app"
            command("/usr/bin/ditto", source, staged, timeout=300)
            validate_bundle(staged, version)
        finally:
            command("/usr/bin/hdiutil", "detach", mounted)
    shutil.copy2(core.resource("update_install.sh"), work / "install.sh")
    return work


def prepare(release, bundle, progress, cancelled):
    if bundle.suffix != ".app" or not (bundle / "Contents/Info.plist").is_file():
        raise ValueError("응용 프로그램 폴더에 FoxDrop 앱을 먼저 설치해 주세요.")
    try:
        work = Path(tempfile.mkdtemp(prefix=".fanak-update-", dir=bundle.parent))
    except PermissionError as exc:
        raise PermissionError("FoxDrop이 설치된 폴더에 쓰기 권한이 필요합니다. 응용 프로그램 폴더로 이동해 주세요.") from exc
    try:
        with tempfile.TemporaryDirectory(prefix="fanak-download-") as folder:
            dmg = Path(folder) / "update.dmg"
            download(release, dmg, progress, cancelled)
            progress(-1)
            if cancelled.is_set():
                raise InterruptedError("다운로드를 취소했습니다.")
            stage_dmg(dmg, bundle, release.version, work)
        if cancelled.is_set():
            raise InterruptedError("다운로드를 취소했습니다.")
        return work
    except BaseException:
        shutil.rmtree(work, ignore_errors=True)
        raise


def start_installer(bundle, work):
    subprocess.Popen(["/bin/bash", str(work / "install.sh"), str(bundle), str(work), str(os.getpid())], start_new_session=True, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
