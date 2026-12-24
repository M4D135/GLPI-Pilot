"""Two real builds of the app become a small public pack, installed, and the patch to the next version, in the format of the publication.

The WebView2 runtime of this computer stands for the one of the pack."""

import hashlib
import json
from pathlib import Path
import shutil
import sys
import zipfile


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def compose(published, pack, version):
    shutil.copytree(published / ".playwright", pack / "wad/.playwright")
    shutil.copytree(published / "wad/web", pack / "wad/web")
    shutil.copytree(runtime, pack / "wad/runtime/webview2")
    shutil.copy(published / "GLPI-Pilot.exe", pack)
    (pack / "wad/licenses").mkdir()
    for name in ("SDK-LICENSE.txt", "FixedRuntime-LICENSE.html"):
        (pack / f"wad/licenses/WebView2-{name}").write_text("Fixture")
    (pack / f"wad/only-in-{version}.txt").write_text(version)
    (pack / "wad/version.json").write_text(json.dumps({
        "application": "GLPI Pilot", "version": version, "target": "win-x64", "distribution": "PROD", "publication_scope": "public", "self_contained": True,
        "source_commit": "a" * 40, "executable_sha256": digest(pack / "GLPI-Pilot.exe"),
        "ui": "webview2", "webview2_sdk": "1.0.0.0", "webview2_loader": "bundled-native-x64",
        "webview2_runtime": runtime.name, "webview2_runtime_sha256": digest(runtime / "msedgewebview2.exe")}))
    sums = {path.relative_to(pack).as_posix(): digest(path) for path in sorted(pack.rglob("*")) if path.is_file()}
    (pack / "wad/SHA256SUMS.txt").write_bytes("".join(f"{value}  {name}\n" for name, value in sums.items()).encode())
    return sums


before, after, runtime, output = map(Path, sys.argv[1:])
installed = compose(before, output / "installed", before.name)
wanted = compose(after, output / "next", after.name)
with zipfile.ZipFile(output / "patch.zip", "x", zipfile.ZIP_DEFLATED) as patch:
    for name in [*(name for name in wanted if wanted[name] != installed.get(name)), "wad/SHA256SUMS.txt"]:
        patch.write(output / "next" / name, name)
        print(name)
