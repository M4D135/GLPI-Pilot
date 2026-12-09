"""Prepare a private KBZA component from explicit pinned source files only.

This command never clones, discovers a user's workspace, copies a knowledge
repository, imports personal memories or downloads a runtime/model. The upstream
private-evaluation notice is retained and public redistribution is not granted.
"""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import tempfile


def build(source, destination):
    here = Path(__file__).absolute().parent
    manifest = json.loads((here / "upstream.json").read_text(encoding="utf-8"))
    source, destination = Path(source).absolute(), Path(destination).absolute()
    if destination.exists() or destination.is_symlink():
        raise ValueError("Destination must be new; no existing KBZA state is replaced.")
    if source == destination or source in destination.parents:
        raise ValueError("Destination must be outside the source tree.")
    payload, seen = {}, set()
    for row in manifest["files"]:
        name = row["path"]
        if (name in seen or Path(name).is_absolute() or ".." in Path(name).parts
                or not (name.startswith("product/src/") or name.startswith("client/"))):
            raise ValueError("Invalid source allowlist entry.")
        seen.add(name)
        path = source / name
        if any(item.is_symlink() for item in (path, *path.parents)) or not path.is_file():
            raise ValueError("Source is missing or symbolic: " + name)
        if path.stat().st_size > 2_000_000:
            raise ValueError("Source exceeds its limit: " + name)
        data = path.read_bytes()
        git_sha = hashlib.sha1(b"blob " + str(len(data)).encode() + b"\0" + data).hexdigest()
        if hashlib.sha256(data).hexdigest() != row["sha256"] or git_sha != row["gitSha"]:
            raise ValueError("Source does not match the pinned commit: " + name)
        data.decode("utf-8")
        payload[name] = data
    # This exact notice belongs to the reviewed product and is part of every pack.
    notice = source / "product/NOTICE"
    if not notice.is_file():
        notice = source.parent / "NOTICE-KBZA.txt"
    notice_bytes = notice.read_bytes()
    notice_sha = hashlib.sha1(b"blob " + str(len(notice_bytes)).encode() + b"\0" + notice_bytes).hexdigest()
    if notice_sha != "975d3d90e52d7d97c3f122eca1b087e3fce79e0f":
        raise ValueError("Upstream publication notice changed.")
    destination.parent.mkdir(parents=True, exist_ok=True)
    stage = Path(tempfile.mkdtemp(prefix="kbza-stage-", dir=destination.parent))
    try:
        for name, data in payload.items():
            target = stage / "upstream" / name
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(data)
        shutil.copyfile(here / "upstream.json", stage / "upstream/upstream.json")
        shutil.copyfile(here / "glpi_bridge.py", stage / "glpi_bridge.py")
        (stage / "NOTICE-KBZA.txt").write_bytes(notice_bytes)
        (stage / "component.json").write_text(json.dumps({
            "schema": "glpi-kbza-component/1", "upstreamCommit": manifest["commit"],
            "productVersion": manifest["productVersion"], "sourceFiles": len(payload),
            "containsUserData": False, "containsChatWeights": False, "runtimeIncluded": False,
            "distribution": "private_evaluation", "publicationLicense": "not_granted_by_upstream",
            "bridgeSha256": hashlib.sha256((stage / "glpi_bridge.py").read_bytes()).hexdigest()
        }, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        stage.rename(destination)
    finally:
        if stage.exists():
            shutil.rmtree(stage)
    return {"destination": str(destination), "source_files": len(payload), "bytes": sum(map(len, payload.values())),
            "runtime": "not_included", "distribution": "private_evaluation"}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", required=True)
    parser.add_argument("--destination", required=True)
    arguments = parser.parse_args()
    print(json.dumps(build(arguments.source, arguments.destination)))
