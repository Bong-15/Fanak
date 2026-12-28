"""Test the published 1.6.1 and 1.7.1 -> 1.7.2 update paths on an Apple Silicon CI runner."""
from __future__ import annotations

import hashlib
import json
import os
import plistlib
import signal
import subprocess
import sys
import tempfile
import threading
import time
from pathlib import Path

from PIL import Image

import fanak_core as core
import fanak_updates as updates

# 1.6.1 is the first release that can update itself.
PREVIOUS_RELEASES = (
    ("1.6.1", "261222-macos-ver1.6.1", "bffad03acd97b59b9d640b78bfafe7f1e43af8da"),
    ("1.7.1", "261228-macos-ver1.7.1", "2401611d160a69095bf0ea376afdfbf8645ac757"),
)
TARGET = "1.7.2"


def child(bundle, version):
    # Runs from a copy of the previous release's own source, so this is the update dialog its users see.
    from PySide6.QtCore import QTimer
    from fanak_ui import FanakApplication, FanakWindow, STYLE

    assert core.APP_VERSION == version
    app = FanakApplication(["Fanak"])
    app.setStyleSheet(STYLE)
    app.setQuitOnLastWindowClosed(False)
    window = FanakWindow()
    app.window = window
    window.show()
    sys.executable = str(bundle / "Contents/MacOS/Fanak")
    clicked = False

    def approve():
        nonlocal clicked
        dialog = window.update_dialog
        if dialog is not None and not clicked:
            if dialog.release.version != TARGET:
                raise RuntimeError(f"Wrong release selected by {version}")
            clicked = True
            print(f"PASS: previous update dialog found the published {TARGET} release", flush=True)
            dialog.action.click()

    timer = QTimer()
    timer.setInterval(100)
    timer.timeout.connect(approve)
    timer.start()
    window.check_updates(True)
    code = app.exec()
    if not clicked or code != 0:
        raise RuntimeError("The previous update dialog did not finish")


def running_pids(executable):
    entries = subprocess.check_output(["/bin/ps", "-axo", "pid=,command="], text=True)
    path = str(executable)
    return [int(pid) for line in entries.splitlines() if line.strip() and len(parts := line.strip().split(None, 1)) == 2 for pid, command in [parts] if command == path or command.startswith(path + " ")]


def main():
    if sys.platform != "darwin" or os.environ.get("GITHUB_ACTIONS") != "true":
        raise RuntimeError("Run the live update test on an isolated macOS CI runner")
    if core.APP_VERSION != TARGET:
        return
    with updates.request(updates.API, True) as response:
        releases = json.load(response)
    for version, tag, commit in PREVIOUS_RELEASES:
        candidate = updates.select_release(releases, version)
        if not candidate or candidate.version != core.APP_VERSION:
            print("Live update test pending until the new release is published")
            return
        check_update(releases, candidate, version, tag, commit)


def check_update(releases, candidate, version, tag, commit):
    previous = updates.select_release([r for r in releases if r.get("tag_name") == tag], "1.0.0")
    assert previous and previous.version == version
    root = Path(__file__).resolve().parent
    subprocess.run(["git", "fetch", "--depth=1", "origin", commit], cwd=root, check=True, timeout=120)

    with tempfile.TemporaryDirectory(prefix="fanak-live-update-") as directory:
        folder = Path(directory).resolve()
        archive = subprocess.check_output(["git", "archive", commit, "macos", "src/Fanak.png"], cwd=root.parent)
        subprocess.run(["/usr/bin/tar", "-x", "-C", str(folder)], input=archive, check=True)
        previous_script = folder / "macos" / "live_update_smoke.py"
        previous_script.write_bytes(Path(__file__).read_bytes())
        dmg = folder / "previous.dmg"
        updates.download(previous, dmg, lambda _: None, threading.Event())
        bundle = folder / "Fanak.app"
        with tempfile.TemporaryDirectory(prefix="fanak-previous-mount-") as mount:
            updates.command("/usr/bin/hdiutil", "attach", "-readonly", "-nobrowse", "-mountpoint", mount, dmg, timeout=300)
            try:
                app = Path(mount) / "Fanak.app"
                updates.validate_bundle(app, version)
                updates.command("/usr/bin/ditto", app, bundle, timeout=300)
            finally:
                updates.command("/usr/bin/hdiutil", "detach", mount)
        executable = bundle / "Contents/MacOS/Fanak"
        assert subprocess.check_output([str(executable), "--version"], text=True).strip() == version
        subprocess.run(["/usr/bin/open", "-W", "-n", "-a", str(bundle), "--args", "--gui-smoke"], check=True, timeout=90)

        from fanak_ui import read_settings, save_settings
        from fanak_hotkeys import key_binding, serialize_keys
        data = core.app_data()
        settings_file = data / "settings.json"
        original = settings_file.read_bytes() if settings_file.exists() else None
        signature_dir = data / "Signatures"
        signature_dir.mkdir(parents=True, exist_ok=True)
        signature = signature_dir / "fanak-live-update-test.png"
        assert not signature.exists()
        Image.new("RGBA", (40, 20), (255, 0, 100, 160)).save(signature)
        signature_hash = hashlib.sha256(signature.read_bytes()).hexdigest()
        expected_settings = {"dpi": 450, "notifications": False, "hotkey": False, "hotkey_keys": serialize_keys((key_binding(101, "F9"),)), "auto_check_updates": False}
        save_settings(expected_settings)
        try:
            subprocess.run([sys.executable, str(previous_script), "--child", str(bundle), version], check=True, timeout=300)
            deadline = time.monotonic() + 90
            installed = ""
            while time.monotonic() < deadline:
                try:
                    with (bundle / "Contents/Info.plist").open("rb") as stream:
                        installed = plistlib.load(stream)["CFBundleShortVersionString"]
                except OSError:
                    pass
                if installed == candidate.version and running_pids(executable):
                    break
                time.sleep(1)
            else:
                raise RuntimeError("The new app did not relaunch from the original bundle path")
            updates.validate_bundle(bundle, candidate.version)
            assert subprocess.check_output([str(executable), "--version"], text=True).strip() == candidate.version
            assert read_settings() == expected_settings
            assert hashlib.sha256(signature.read_bytes()).hexdigest() == signature_hash
            assert not list(folder.glob(".fanak-update-*")), "Update staging folder was not cleaned"
            print(f"PASS: published Apple Silicon {version} -> {TARGET} update dialog, verified DMG, original bundle replacement, relaunch, settings and signature preservation")
        finally:
            for pid in running_pids(executable):
                os.kill(pid, signal.SIGTERM)
            signature.unlink(missing_ok=True)
            if original is not None:
                settings_file.write_bytes(original)
            else:
                settings_file.unlink(missing_ok=True)


if __name__ == "__main__":
    if len(sys.argv) == 4 and sys.argv[1] == "--child":
        child(Path(sys.argv[2]), sys.argv[3])
    else:
        main()
