"""Stage and verify the exact BGE/OpenCode/KBZA support pack, without chat weights.

Downloads are explicit. KBZA is admitted only through its pinned source/runtime
verifier; its private redistribution and Windows qualification gates stay visible.
The output is a new tree containing wad/knowledge and owned wad/components paths.
"""
from __future__ import annotations

import argparse
import hashlib
import importlib.util
import json
from pathlib import Path, PurePosixPath
import re
import shutil
import stat
import tempfile
import urllib.request
import zipfile

HERE = Path(__file__).resolve().parent
SCHEMA = "glpi-knowledge-pack/1"
MANIFEST = "wad/knowledge/manifest.json"
BGE_MEMBER = "wad/knowledge/embeddings/bge-m3-q4_k_m.gguf"
BGE_REVISION = "2d48f1737679ad900d5c26c5aad5410e9c70fdca"
BGE_URL = "https://huggingface.co/gpustack/bge-m3-GGUF/resolve/" + BGE_REVISION + "/bge-m3-Q4_K_M.gguf"
BGE_BYTES = 437778496
BGE_SHA256 = "6d39681b26c61279ac1f82db35a04a05009e94c415b51c858ff571489a82fc06"
OPENCODE_VERSION = "2.4.2"
OPENCODE_PREFIX = "wad/components/opencode-" + OPENCODE_VERSION + "/"
OPENCODE_MEMBER = OPENCODE_PREFIX + "opencode.exe"
OPENCODE_ARCHIVE = "opencode-windows-x64-baseline.zip"
OPENCODE_URL = "https://github.com/anomalyco/opencode/releases/download/v" + OPENCODE_VERSION + "/" + OPENCODE_ARCHIVE
OPENCODE_ARCHIVE_BYTES = 132591756
OPENCODE_ARCHIVE_SHA256 = "f91dad3466d573dca1c359f1a9ba65801c4c4412a8ad619f2dc730db9f31c2db"
OPENCODE_BYTES = 278504840
OPENCODE_SHA256 = "b4b4cbf6270d5bfaac54c08933a3a7c6068f9288bdc20cbe435f7621d7d0eda6"
KBZA_VERSION = json.loads((HERE.parent / "tools/kbza/upstream.json").read_text(encoding="utf-8"))["kbzaVersion"]
# As for OpenCode, the version is in the folder: an update laid over a pack never mixes two components.
KBZA_PREFIX = "wad/components/kbza-" + KBZA_VERSION + "/"
OWNED = ("wad/knowledge/", "wad/components/")
MAX_FILES = 50000
MAX_OWNED_BYTES = 2 * 1024**3
MAX_MANIFEST_BYTES = 8 * 1024**2
SHA = re.compile(r"[0-9a-f]{64}\Z")
RESERVED = {"CON", "PRN", "AUX", "NUL", *("COM" + str(n) for n in range(1, 10)), *("LPT" + str(n) for n in range(1, 10))}

MIT = '''MIT License

Copyright (c) {copyright}

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
'''


def canonical(value):
    return (json.dumps(value, ensure_ascii=False, sort_keys=True, separators=(",", ":")) + "\n").encode("utf-8")


def file_hash(path):
    with Path(path).open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def relative(name):
    if not isinstance(name, str) or not name or any(char in name for char in '\\:"?*<>|') or any(ord(char) < 32 for char in name):
        raise ValueError("Invalid pack member path")
    path = PurePosixPath(name)
    parts = name.split("/")
    if path.is_absolute() or any(part in ("", ".", "..") or part.endswith((" ", "."))
                                  or part.split(".", 1)[0].upper() in RESERVED for part in parts):
        raise ValueError("Invalid pack member path")
    return name


def linked(path):
    return path.is_symlink() or bool(getattr(path, "is_junction", lambda: False)())


def no_links(path):
    path = Path(path).absolute()
    if any(linked(item) for item in (path, *path.parents)):
        raise ValueError("Linked pack input or output is not allowed")
    return path


def static_files():
    return {
        "wad/knowledge/licenses/BGE-M3-MIT.txt": MIT.format(copyright="2022 staoxiao").encode(),
        "wad/knowledge/licenses/BGE-M3-SOURCES.txt": (
            "BGE-M3 by BAAI, MIT; GGUF quantization by GPUStack, unchanged upstream bytes.\n"
            "https://huggingface.co/BAAI/bge-m3\n" + BGE_URL + "\n"
            "License source: https://github.com/FlagOpen/FlagEmbedding/blob/c086741f5e117b7b8ce1745ea00b6c262f281a01/LICENSE\n"
            "License SHA256: 587a673933425dbc36ec61268d3b954051b2d3ef3c9b322ede357976055ffdd5\n"
        ).encode(),
        OPENCODE_PREFIX + "LICENSE.txt": MIT.format(copyright="2025 opencode").encode(),
        OPENCODE_PREFIX + "SOURCES.txt": (
            "OpenCode " + OPENCODE_VERSION + ", Windows x64 baseline, MIT.\n" + OPENCODE_URL + "\n"
            "License source: https://raw.githubusercontent.com/anomalyco/opencode/v" + OPENCODE_VERSION + "/LICENSE\n"
            "License SHA256: 625f0f619133f89bbbb2abe37369613dfa1885eba1e50d02170deb62bb42cb6b\n"
        ).encode(),
        # PascalCase is the Receipt serializer contract used by the C# runtime.
        OPENCODE_PREFIX + "recu.json": canonical({"Version": OPENCODE_VERSION, "Archive": OPENCODE_ARCHIVE_SHA256,
                                                  "Bytes": OPENCODE_BYTES, "Sha256": OPENCODE_SHA256}),
    }


def base_inventory():
    files = {name: {"path": name, "bytes": len(data), "sha256": hashlib.sha256(data).hexdigest()} for name, data in static_files().items()}
    files[BGE_MEMBER] = {"path": BGE_MEMBER, "bytes": BGE_BYTES, "sha256": BGE_SHA256}
    files[OPENCODE_MEMBER] = {"path": OPENCODE_MEMBER, "bytes": OPENCODE_BYTES, "sha256": OPENCODE_SHA256}
    return files


def kbza_verifier():
    location = HERE.parent / "tools/kbza/stage.py"
    spec = importlib.util.spec_from_file_location("glpi_knowledge_kbza_stage", location)
    if spec is None or spec.loader is None:
        raise ValueError("The source-pinned KBZA verifier is unavailable")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def kbza_view(report, qualification):
    if report is None:
        return {"included": False, "windowsQualified": False, "boundedKbzaSearch": False}
    result = {key: value for key, value in report.items() if key not in ("files", "destination")}
    result["included"] = True
    result["qualificationSha256"] = None if qualification is None else file_hash(no_links(qualification))
    return result


def describe(files, kbza):
    return {"schema": SCHEMA, "containsChatWeights": False, "containsUserData": False,
            "complete": kbza["included"], "kbzaWindowsQualified": kbza["windowsQualified"],
            # The notice of the component allows its public distribution inside these packs, and nowhere else.
            "publicationAllowed": not kbza["included"] or kbza.get("distribution") == "glpi_pilot_packs_only",
            "components": {
                "bge": {"repository": "gpustack/bge-m3-GGUF", "revision": BGE_REVISION, "path": BGE_MEMBER,
                        "bytes": BGE_BYTES, "sha256": BGE_SHA256, "purpose": "embeddings"},
                "opencode": {"version": OPENCODE_VERSION, "archiveSha256": OPENCODE_ARCHIVE_SHA256,
                             "path": OPENCODE_MEMBER, "bytes": OPENCODE_BYTES, "sha256": OPENCODE_SHA256},
                "kbza": kbza},
            "files": [files[name] for name in sorted(files)]}


def gates(manifest, require_complete, require_windows_qualified, public_release):
    if require_complete and not manifest["complete"]:
        raise ValueError("Complete support pack requires the pinned KBZA component and private runtime")
    if require_windows_qualified and not manifest["kbzaWindowsQualified"]:
        raise ValueError("The complete KBZA Windows pack has not passed integration qualification")
    if public_release and not manifest["publicationAllowed"]:
        raise ValueError("KBZA upstream notice does not grant public redistribution")


def pinned_input(path, cache, name, url, expected_bytes, expected_sha, download):
    target = no_links(path if path is not None else cache / name)
    if not target.is_file():
        if path is not None or not download:
            raise ValueError("Missing pinned input: " + name + "; supply it or explicitly use --download")
        target.parent.mkdir(parents=True, exist_ok=True)
        with tempfile.NamedTemporaryFile(dir=target.parent, delete=False) as temporary:
            temp = Path(temporary.name)
        try:
            request = urllib.request.Request(url, headers={"User-Agent": "GLPI-Pilot-knowledge-pack/1"})
            with urllib.request.urlopen(request, timeout=30) as response, temp.open("wb") as output:
                if not response.url.startswith("https://"):
                    raise ValueError("Unexpected insecure download redirect")
                written = 0
                for block in iter(lambda: response.read(1024**2), b""):
                    written += len(block)
                    if written > expected_bytes:
                        raise ValueError("Downloaded input exceeds its pinned size")
                    output.write(block)
            if temp.stat().st_size != expected_bytes or file_hash(temp) != expected_sha:
                raise ValueError("Downloaded input size or SHA256 mismatch: " + name)
            temp.replace(target)
        finally:
            temp.unlink(missing_ok=True)
    if target.stat().st_size != expected_bytes or file_hash(target) != expected_sha:
        raise ValueError("Pinned input size or SHA256 mismatch: " + name)
    return target


def archive_members(archive):
    names = {}
    folded = set()
    for member in archive.infolist():
        name = relative(member.filename.rstrip("/") if member.is_dir() else member.filename)
        if name.casefold() in folded or stat.S_ISLNK(member.external_attr >> 16) or member.flag_bits & 1:
            raise ValueError("Duplicate, linked or encrypted archive member")
        folded.add(name.casefold())
        if not member.is_dir():
            names[name] = member
    return names


def extract_opencode(archive, target):
    with zipfile.ZipFile(archive) as source:
        members = archive_members(source)
        executables = [item for name, item in members.items() if name.lower().endswith(".exe")]
        if len(executables) != 1 or PurePosixPath(executables[0].filename).name != "opencode.exe" or executables[0].file_size != OPENCODE_BYTES:
            raise ValueError("OpenCode archive does not hold the pinned executable")
        target.parent.mkdir(parents=True, exist_ok=True)
        with source.open(executables[0]) as input_file, target.open("xb") as output:
            copied = 0
            for block in iter(lambda: input_file.read(1024**2), b""):
                copied += len(block)
                if copied > OPENCODE_BYTES:
                    raise ValueError("OpenCode executable exceeds its pinned size")
                output.write(block)
    with target.open("rb") as binary:
        if binary.read(2) != b"MZ":
            raise ValueError("OpenCode is not the expected Windows executable")
    if target.stat().st_size != OPENCODE_BYTES or file_hash(target) != OPENCODE_SHA256:
        raise ValueError("OpenCode executable SHA256 mismatch")


def tree_members(root):
    root = no_links(root)
    files = {}
    folded = set()
    for path in root.rglob("*"):
        if linked(path):
            raise ValueError("Linked entry in support pack")
        if path.is_dir():
            continue
        if not path.is_file():
            raise ValueError("Non-regular entry in support pack")
        name = relative(path.relative_to(root).as_posix())
        if name.casefold() in folded:
            raise ValueError("Case-colliding support pack entries")
        folded.add(name.casefold())
        files[name] = path
    return files


def validate_manifest(raw):
    if len(raw) > MAX_MANIFEST_BYTES:
        raise ValueError("Support pack manifest exceeds its limit")
    value = json.loads(raw)
    if not isinstance(value, dict) or value.get("schema") != SCHEMA or not isinstance(value.get("files"), list):
        raise ValueError("Invalid support pack manifest")
    if not 1 <= len(value["files"]) <= MAX_FILES:
        raise ValueError("Invalid support pack file count")
    rows = {}
    total = 0
    for entry in value["files"]:
        if not isinstance(entry, dict) or set(entry) != {"path", "bytes", "sha256"}:
            raise ValueError("Invalid support pack inventory row")
        name = relative(entry["path"])
        if name in rows or name == MANIFEST or type(entry["bytes"]) is not int or entry["bytes"] < 0 or not isinstance(entry["sha256"], str) or not SHA.fullmatch(entry["sha256"]):
            raise ValueError("Invalid support pack file identity")
        if not name.startswith(("wad/knowledge/", OPENCODE_PREFIX, KBZA_PREFIX)) or name.lower().endswith(".gguf") and name != BGE_MEMBER:
            raise ValueError("Unexpected component or chat weight in support pack")
        total += entry["bytes"]
        rows[name] = entry
    if total > MAX_OWNED_BYTES:
        raise ValueError("Support pack exceeds its explicit two-GiB limit")
    return value, rows


def verify(path, *, application=False, kbza_runtime_manifest_sha256=None, kbza_qualification=None,
           require_complete=False, require_windows_qualified=False, public_release=False):
    """Verify a staging tree or application ZIP, streaming large model/executable bytes.

    application=True tolerates files outside wad/knowledge and wad/components;
    the owned subtrees still need the exact canonical inventory, without extras.
    A KBZA runtime needs its independently supplied expected manifest hash again.
    """
    path = no_links(path)
    archive = zipfile.ZipFile(path) if path.is_file() else None
    try:
        members = archive_members(archive) if archive is not None else tree_members(path)
        if any(name.lower().endswith(".gguf") and name != BGE_MEMBER for name in members):
            raise ValueError("Chat weights are excluded from the complete application support pack")
        if MANIFEST not in members:
            raise ValueError("Support pack manifest is absent")
        def opened(name):
            return archive.open(members[name]) if archive is not None else members[name].open("rb")
        with opened(MANIFEST) as stream:
            manifest, declared = validate_manifest(stream.read(MAX_MANIFEST_BYTES + 1))
        actual = {name for name in members if not application or name.startswith(OWNED)}
        if actual != set(declared) | {MANIFEST}:
            raise ValueError("Support pack contains unlisted files or misses a declared file")
        expected = base_inventory()
        for name, entry in declared.items():
            size = members[name].file_size if archive is not None else members[name].stat().st_size
            if size != entry["bytes"]:
                raise ValueError("Support pack member size mismatch: " + name)
            with opened(name) as stream:
                if hashlib.file_digest(stream, "sha256").hexdigest() != entry["sha256"]:
                    raise ValueError("Support pack member SHA256 mismatch: " + name)
        kbza_names = [name for name in declared if name.startswith(KBZA_PREFIX)]
        if kbza_names:
            if not kbza_runtime_manifest_sha256:
                raise ValueError("KBZA requires the independently approved runtime manifest SHA256")
            with tempfile.TemporaryDirectory(prefix="glpi-knowledge-kbza-verify-") as temporary:
                component = path / KBZA_PREFIX if archive is None else Path(temporary)
                if archive is not None:
                    for name in kbza_names:
                        target = component / name[len(KBZA_PREFIX):]
                        target.parent.mkdir(parents=True, exist_ok=True)
                        with opened(name) as input_file, target.open("xb") as output:
                            shutil.copyfileobj(input_file, output, length=1024**2)
                report = kbza_verifier().verify(component, kbza_runtime_manifest_sha256, kbza_qualification, require_windows_qualified)
                accepted = {KBZA_PREFIX + name for name in report["files"]}
                if accepted != set(kbza_names):
                    raise ValueError("KBZA copy list differs from the verified component")
                expected.update({name: declared[name] for name in accepted})
            kbza = kbza_view(report, kbza_qualification)
        else:
            kbza = kbza_view(None, None)
        if declared != expected or manifest != describe(expected, kbza):
            raise ValueError("Support pack inventory or capability metadata differs from the pinned contract")
        gates(manifest, require_complete, require_windows_qualified, public_release)
        return manifest
    finally:
        if archive is not None:
            archive.close()


def stage(output, *, bge=None, opencode=None, cache=None, download=False, kbza=None,
          kbza_runtime_manifest_sha256=None, kbza_qualification=None,
          require_complete=False, require_windows_qualified=False, public_release=False):
    output = no_links(output)
    options = dict(kbza_runtime_manifest_sha256=kbza_runtime_manifest_sha256, kbza_qualification=kbza_qualification,
                   require_complete=require_complete, require_windows_qualified=require_windows_qualified, public_release=public_release)
    if output.exists():
        if not output.is_dir():
            raise ValueError("Support staging output must be a directory")
        result = verify(output, **options)
        if bool(kbza) != result["components"]["kbza"]["included"]:
            raise ValueError("Existing support pack has a different component set; use a new output directory")
        return result
    if kbza is not None:
        root = no_links(kbza)
        if output == root or root in output.parents:
            raise ValueError("Support output must be outside the KBZA input tree")
        report = kbza_verifier().verify(root, kbza_runtime_manifest_sha256, kbza_qualification, require_windows_qualified)
    else:
        report = None
    view = kbza_view(report, kbza_qualification)
    # Refuse a known-incomplete or private shipping request before any download.
    gates(describe(base_inventory(), view), require_complete, require_windows_qualified, public_release)
    cache = no_links(cache or HERE.parent / "artifacts/knowledge-inputs")
    weights = pinned_input(bge, cache, "bge-m3-q4_k_m.gguf", BGE_URL, BGE_BYTES, BGE_SHA256, download)
    component_archive = pinned_input(opencode, cache, OPENCODE_ARCHIVE, OPENCODE_URL, OPENCODE_ARCHIVE_BYTES, OPENCODE_ARCHIVE_SHA256, download)
    with weights.open("rb") as content:
        if content.read(4) != b"GGUF":
            raise ValueError("BGE input is not the pinned GGUF")
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="knowledge-stage-", dir=output.parent) as temporary:
        fresh = Path(temporary) / "pack"
        fresh.mkdir()
        for name, data in static_files().items():
            target = fresh / name
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(data)
        target = fresh / BGE_MEMBER
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(weights, target)
        extract_opencode(component_archive, fresh / OPENCODE_MEMBER)
        files = base_inventory()
        if report is not None:
            for name in report["files"]:
                relative(name)
                source = no_links(Path(kbza) / name)
                target = fresh / KBZA_PREFIX / name
                target.parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(source, target)
                member = KBZA_PREFIX + name
                files[member] = {"path": member, "bytes": target.stat().st_size, "sha256": file_hash(target)}
        manifest = describe(files, view)
        (fresh / MANIFEST).write_bytes(canonical(manifest))
        verify(fresh, **options)
        fresh.rename(output)
    return manifest


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    build = commands.add_parser("stage")
    build.add_argument("--output", type=Path, required=True)
    build.add_argument("--bge", type=Path)
    build.add_argument("--opencode", type=Path)
    build.add_argument("--cache", type=Path)
    build.add_argument("--download", action="store_true")
    build.add_argument("--kbza", type=Path)
    check = commands.add_parser("verify")
    check.add_argument("path", type=Path)
    check.add_argument("--application", action="store_true")
    for command in (build, check):
        command.add_argument("--kbza-runtime-manifest-sha256")
        command.add_argument("--kbza-qualification", type=Path)
        command.add_argument("--require-complete", action="store_true")
        command.add_argument("--require-windows-qualified", action="store_true")
        command.add_argument("--public", action="store_true", dest="public_release")
    args = vars(parser.parse_args())
    action = args.pop("command")
    result = stage(**args) if action == "stage" else verify(**args)
    print(json.dumps({"schema": result["schema"], "files": len(result["files"]), "complete": result["complete"],
                      "kbzaWindowsQualified": result["kbzaWindowsQualified"], "publicationAllowed": result["publicationAllowed"],
                      "containsChatWeights": False, "containsUserData": False}, ensure_ascii=False))


if __name__ == "__main__":
    main()
