#!/usr/bin/env python3
"""Verify one downloaded stage archive against GitHub metadata and its manifest."""
import argparse
import hashlib
import json
from pathlib import Path, PurePosixPath
import stat
import zipfile

p = argparse.ArgumentParser()
p.add_argument("archive", type=Path)
p.add_argument("--sha256", required=True)
p.add_argument("--bytes", type=int, required=True)
p.add_argument("--kind", required=True)
p.add_argument("--destination", type=Path, required=True)
a = p.parse_args()
raw = a.archive.read_bytes()
assert len(raw) == a.bytes, "asset byte count differs"
assert hashlib.sha256(raw).hexdigest() == a.sha256, "asset SHA256 differs"
assert not a.destination.exists(), "extract into a new owned directory"
with zipfile.ZipFile(a.archive) as z:
    entries = z.infolist()
    names = [e.filename for e in entries]
    assert len(set(names)) == len(names), "duplicate ZIP entries"
    for e in entries:
        path = PurePosixPath(e.filename)
        assert not path.is_absolute() and ".." not in path.parts
        assert "\\" not in e.filename and ":" not in e.filename
        assert not e.flag_bits & 1, "encrypted entry"
        assert not stat.S_ISLNK(e.external_attr >> 16), "symlink entry"
        assert not e.is_dir(), "unexpected directory entry"
    assert z.testzip() is None, "CRC mismatch"
    manifest = json.loads(z.read("evidence-manifest.json"))
    expected = {
        "schema": "glpi-stage-evidence/1",
        "repository": "M4D135/glpi-kbza-qualification",
        "runId": "48408502609",
        "runAttempt": "1",
        "workflowCommit": "3fa855441da8ae83d9d7c6d1d6e8b0f11e112709",
        "sourceCommit": "539e05b9e80674e4bf9351914b2cd83c7504560c",
        "kind": a.kind,
    }
    for key, value in expected.items():
        assert manifest[key] == value, f"manifest {key} differs"
    files = manifest["files"]
    assert len(files) == len(names) - 1
    assert {f["path"] for f in files} == set(names) - {"evidence-manifest.json"}
    for record in files:
        data = z.read(record["path"])
        assert len(data) == record["bytes"], f"manifest size differs: {record['path']}"
        assert hashlib.sha256(data).hexdigest() == record["sha256"], f"manifest SHA differs: {record['path']}"
    z.extractall(a.destination)
report = dict(expected, archive=a.archive.name, bytes=len(raw), sha256=a.sha256,
              checkedEntries=len(names), crcChecked=True, manifestCoverageComplete=True,
              checkedFileHashes=len(files), passed=True)
a.destination.with_suffix(".verification.json").write_text(json.dumps(report, indent=2) + "\n")
print(json.dumps(report, indent=2))
