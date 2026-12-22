"""Test the published 1.6.1 -> 1.6.2 update path on an Apple Silicon CI runner."""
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

PREVIOUS = "1.6.1"
PREVIOUS_TAG = "261222-macos-ver1.6.1"
PREVIOUS_COMMIT = "bffad03acd97b59b9d640b78bfafe7f1e43af8da"


def child(bundle):
    # The source of this UI and updater is checked byte-for-byte against the
    # published previous release before invoking the actual update dialog.
    from PySide6.QtCore import QTimer
    from fanak_ui import FanakApplication, FanakWindow, STYLE

    core.APP_VERSION = PREVIOUS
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
            if dialog.release.version != "1.6.2":
                raise RuntimeError("Wrong release selected by 1.6.1")
            clicked = True
            print("PASS: previous update dialog found the published 1.6.2 release", flush=True)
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
    if core.APP_VERSION != "1.6.2":
        return
    with updates.request(updates.API, True) as response:
        releases = json.load(response)
    candidate = updates.select_release(releases, PREVIOUS)
    if not candidate or candidate.version != core.APP_VERSION:
        print("Live update test pending until the new release is published")
        return
    previous = updates.select_release([r for r in releases if r.get("tag_name") == PREVIOUS_TAG], "1.6.0")
    assert previous and previous.version == PREVIOUS
    root = Path(__file__).resolve().parent
    subprocess.run(["git", "fetch", "--depth=1", "origin", PREVIOUS_COMMIT], cwd=root, check=True, timeout=120)
    for name in ("fanak_updates.py", "fanak_ui.py", "update_install.sh"):
        old = subprocess.check_output(["git", "show", f"{PREVIOUS_COMMIT}:macos/{name}"], cwd=root)
        assert old == (root / name).read_bytes(), f"Previous updater code differs: {name}"
    old_core = subprocess.check_output(["git", "show", f"{PREVIOUS_COMMIT}:macos/fanak_core.py"], cwd=root)
    assert old_core.replace(b'APP_VERSION = "1.6.1"', b'APP_VERSION = "1.6.2"', 1) == (root / "fanak_core.py").read_bytes()

    with tempfile.TemporaryDirectory(prefix="fanak-live-update-") as directory:
        folder = Path(directory).resolve()
        dmg = folder / "previous.dmg"
        updates.download(previous, dmg, lambda _: None, threading.Event())
        bundle = folder / "Fanak.app"
        with tempfile.TemporaryDirectory(prefix="fanak-previous-mount-") as mount:
            updates.command("/usr/bin/hdiutil", "attach", "-readonly", "-nobrowse", "-mountpoint", mount, dmg, timeout=300)
            try:
                app = Path(mount) / "Fanak.app"
                updates.validate_bundle(app, PREVIOUS)
                updates.command("/usr/bin/ditto", app, bundle, timeout=300)
            finally:
                updates.command("/usr/bin/hdiutil", "detach", mount)
        executable = bundle / "Contents/MacOS/Fanak"
        assert subprocess.check_output([str(executable), "--version"], text=True).strip() == PREVIOUS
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
            subprocess.run([sys.executable, str(Path(__file__).resolve()), "--child", str(bundle)], check=True, timeout=300)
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
            print("PASS: published Apple Silicon 1.6.1 -> 1.6.2 update dialog, verified DMG, original bundle replacement, relaunch, settings and signature preservation")
        finally:
            for pid in running_pids(executable):
                os.kill(pid, signal.SIGTERM)
            signature.unlink(missing_ok=True)
            if original is not None:
                settings_file.write_bytes(original)
            else:
                settings_file.unlink(missing_ok=True)


if __name__ == "__main__":
    if len(sys.argv) == 3 and sys.argv[1] == "--child":
        child(Path(sys.argv[2]))
    else:
        main()
