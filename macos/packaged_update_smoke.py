"""Exercise actual Apple Silicon DMG update staging, swap and relaunch."""
import plistlib
import subprocess
import sys
import tempfile
from pathlib import Path

import fanak_core as core
import fanak_updates as updates


dmg, installed = map(lambda p: Path(p).resolve(), sys.argv[1:])
with tempfile.TemporaryDirectory(prefix="fanak-update-smoke-") as folder:
    parent = Path(folder)
    current = parent / "Fanak.app"
    updates.command("/usr/bin/ditto", installed, current, timeout=300)
    plist = current / "Contents/Info.plist"
    with plist.open("rb") as file:
        info = plistlib.load(file)
    info["CFBundleShortVersionString"] = info["CFBundleVersion"] = "1.6.2"
    with plist.open("wb") as file:
        plistlib.dump(info, file)
    updates.command("/usr/bin/codesign", "--force", "--deep", "--sign", "-", current)
    marker = parent / "settings.json"
    marker.write_text('{"hotkey":"custom"}', encoding="utf-8")
    work = Path(tempfile.mkdtemp(prefix=".fanak-update-", dir=parent))
    updates.stage_dmg(dmg, current, core.APP_VERSION, work)
    subprocess.run(["/bin/bash", str(work / "install.sh"), str(current), str(work), "0", "--smoke"], check=True, timeout=240)
    updates.validate_bundle(current, core.APP_VERSION)
    assert subprocess.check_output([str(current / "Contents/MacOS/Fanak"), "--version"], text=True).strip() == core.APP_VERSION
    assert marker.read_text(encoding="utf-8") == '{"hotkey":"custom"}' and not work.exists()
print("PASS: real Apple Silicon DMG staged, bundle replaced, signed app relaunched, surrounding files preserved")
