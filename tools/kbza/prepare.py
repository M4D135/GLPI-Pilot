"""Prepare the KBZA component from explicit pinned source files only.

This command never clones, discovers a workspace, copies a knowledge repository
or imports a memory. The sources stay out of this repository. A single private
name, address, path or memory in the result stops the build (no_memories.py).
"""
import argparse
import hashlib
import json
from pathlib import Path
import re
import shutil
import tempfile

import no_memories

HERE = Path(__file__).absolute().parent
PROGRAMS = ("glpi_bridge.py", "glpi_forgetting.py", "glpi_learning.py", "windows_layer.py")
# Upstream comments and word lists that name a person or an internal project, replaced
# without repeating the name here. Each pattern must match exactly once; the delivered
# file has its own SHA-256.
NEUTRAL = {
    "product/src/kbza_core/conversation_api.py": ((rb"'llm', '[a-z]+', 'memoire'", b"'llm', 'memoire'"),
                                                  (rb"programmes\), par exemple [a-z]+ ;", b"programmes) ;")),
    "product/src/kbza_core/conversation_journal.py": ((rb"as private [A-Z]+ and\n", b"as private exchange and\n"),),
    "client/spark_learning.py": ((rb"by the Spark, [^,.\n]+ local brain\.", b"by the local model."),),
}


def git_blob(data):
    return hashlib.sha1(b"blob " + str(len(data)).encode() + b"\0" + data).hexdigest()


def source_file(root, name):
    path = root / name
    if (Path(name).is_absolute() or ".." in Path(name).parts or not name.startswith(("product/src/kbza_core/", "client/"))
            or any(item.is_symlink() for item in (path, *path.parents)) or not path.is_file()):
        raise ValueError("Source missing, linked or outside the allowlist: " + name)
    data = path.read_bytes()
    if len(data) > 2_000_000:
        raise ValueError("Source exceeds its limit: " + name)
    data.decode("utf-8")
    return data


def delivered(name, data):
    for pattern, neutral in NEUTRAL.get(name, ()):
        data, found = re.subn(pattern, neutral, data)
        if found != 1:
            raise ValueError("A private name moved upstream; review it: " + name)
    return data


def build(source, destination, private_terms):
    manifest_bytes = (HERE / "upstream.json").read_bytes()
    manifest = json.loads(manifest_bytes)
    source, destination = Path(source).absolute(), Path(destination).absolute()
    if destination.exists() or destination.is_symlink():
        raise ValueError("Destination must be new; no existing KBZA state is replaced.")
    if source == destination or source in destination.parents:
        raise ValueError("Destination must be outside the source tree.")
    payload = {}
    for row in manifest["files"]:
        name = row["path"]
        data = source_file(source, name)
        if name in payload or git_blob(data) != row["gitSha"]:
            raise ValueError("Source does not match the pinned commit: " + name)
        payload[name] = delivered(name, data)
        if hashlib.sha256(payload[name]).hexdigest() != row["sha256"]:
            raise ValueError("Delivered source differs from its pin: " + name)
    destination.parent.mkdir(parents=True, exist_ok=True)
    stage = Path(tempfile.mkdtemp(prefix="kbza-stage-", dir=destination.parent))
    try:
        for name, data in payload.items():
            target = stage / "upstream" / name
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(data)
        (stage / "upstream/upstream.json").write_bytes(manifest_bytes)
        for name in (*PROGRAMS, "NOTICE-KBZA.txt"):
            shutil.copyfile(HERE / name, stage / name)
        (stage / "component.json").write_text(json.dumps({
            "schema": "glpi-kbza-component/2", "upstreamCommit": manifest["commit"],
            "kbzaVersion": manifest["kbzaVersion"], "sourceFiles": len(payload),
            "containsUserData": False, "containsChatWeights": False,
            "distribution": "glpi_pilot_packs_only",
            "programs": {name: hashlib.sha256((stage / name).read_bytes()).hexdigest() for name in PROGRAMS},
            "noMemories": no_memories.receipt(stage, private_terms)
        }, ensure_ascii=False, indent=2) + "\n", encoding="utf-8", newline="\n")
        stage.rename(destination)
    finally:
        if stage.exists():
            shutil.rmtree(stage)
    return {"destination": str(destination), "sourceFiles": len(payload), "bytes": sum(map(len, payload.values()))}


def pin(source, commit, version):
    """Rewrite upstream.json for a reviewed commit, then the pins that repeat it: the commit, the manifest and the version, which names the folder."""
    path = HERE / "upstream.json"
    manifest = json.loads(path.read_text(encoding="utf-8"))
    before = (manifest["commit"], hashlib.sha256(path.read_bytes()).hexdigest(), manifest["kbzaVersion"])
    rows = []
    for name in sorted(row["path"] for row in manifest["files"]):
        data = source_file(Path(source).absolute(), name)
        rows.append({"path": name, "gitSha": git_blob(data), "sha256": hashlib.sha256(delivered(name, data)).hexdigest()})
    manifest.update(commit=commit, kbzaVersion=version, files=rows)
    path.write_text(json.dumps(manifest, ensure_ascii=False, indent=1) + "\n", encoding="utf-8", newline="\n")
    after = (commit, hashlib.sha256(path.read_bytes()).hexdigest(), version)
    for target in (HERE / "glpi_bridge.py", HERE.parents[1] / "src/GlpiPilot/Core/RelaisKbza.cs"):
        text = target.read_text(encoding="utf-8")
        for old, new in zip(before, after):
            text = text.replace(old, new)
        target.write_text(text, encoding="utf-8", newline="\n")
    return {"commit": commit, "manifestSha256": after[1], "files": len(rows)}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", required=True)
    parser.add_argument("--destination")
    parser.add_argument("--private-terms", help="Names that must never ship: one 'category<TAB>term' a line, kept out of this repository")
    parser.add_argument("--pin", nargs=2, metavar=("COMMIT", "VERSION"), help="Adopt a reviewed upstream commit instead of building")
    arguments = parser.parse_args()
    if arguments.pin:
        print(json.dumps(pin(arguments.source, *arguments.pin)))
    elif not arguments.destination or not arguments.private_terms:
        parser.error("--destination and --private-terms are required to build a component")
    else:
        print(json.dumps(build(arguments.source, arguments.destination, arguments.private_terms)))
