"""Récupérer et vérifier les fichiers officiels pour un banc dans un dossier isolé."""

import argparse
import hashlib
import json
from pathlib import Path
import subprocess

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("machine", choices=["macos", "spark"])
parser.add_argument("dossier", type=Path)
args = parser.parse_args()
root = args.dossier.resolve()
root.mkdir(parents=True, exist_ok=True)
manifest = Path(__file__).resolve().parents[1] / "fichiers.json"
for entry in json.loads(manifest.read_text()):
    if args.machine not in entry["hosts"]:
        continue
    path = root / entry["file"]
    path.parent.mkdir(parents=True, exist_ok=True)
    file = path if path.exists() else path.with_suffix(path.suffix + ".part")
    if not path.exists():
        subprocess.run(
            [
                "curl",
                "--fail",
                "--location",
                "--silent",
                "--show-error",
                "--retry",
                "2",
                "--output",
                str(file),
                entry["url"],
            ],
            check=True,
        )
    if file.stat().st_size != entry["bytes"]:
        raise ValueError(f"Taille inattendue de {file}")
    digest = hashlib.sha256()
    with file.open("rb") as source:
        for chunk in iter(lambda: source.read(1024 * 1024), b""):
            digest.update(chunk)
    if digest.hexdigest() != entry["sha256"]:
        raise ValueError(f"SHA-256 inattendu pour {file}")
    if file != path:
        file.rename(path)
    print(f"{entry['sha256']}  {entry['file']}", flush=True)

libs = root / "bin"
libs.mkdir(exist_ok=True)
if args.machine == "macos":
    archive, extension = "llama-b13077-bin-macos-arm64.tar.gz", "dylib"
else:
    archive, extension = "llama-b13077-bin-ubuntu-arm64.tar.gz", "so"
subprocess.run(
    ["tar", "-xzf", str(root / archive), "-C", str(libs), "--strip-components", "1"],
    check=True,
)
for old in ("llama", "ggml"):
    alias = libs / (old + ".dll")
    source = f"lib{old}.{extension}"
    if alias.is_symlink() and alias.readlink() == Path(source):
        continue
    alias.symlink_to(source)
subprocess.run([str(libs / "llama-completion"), "--version"], check=True)
