"""Refresh the Windows evaluation pack from its pinned public release.

Stage only the published app, its web content, its documents and the description
of the KBZA component in the build job. The release job recreates the pack
without a checkout or a second SDK, from the public base and that component.
Only the scratch download and the new full ZIP are shortened as they are read.
"""

import argparse
import datetime
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import xml.etree.ElementTree as ET
import zipfile


BASE = "5.9.11"
VERSION = os.environ.get("GLPI_VERSION", "")
if not re.fullmatch(r"6[.](?:0|[1-9][0-9]?)[.](?:0|[1-9][0-9]{0,2})", VERSION):
    raise ValueError("Expected a 6.x release")
BASE_SHA = "bd3dbb171eb1dc41374717ae0d09b1765de367ef99de0cdf33cc6482bbf10a24"
PART_SIZE = 1984 * 1024**2
BASE_PARTS = (
    (2080374784, "1d832520c61beead5d03d6847abfa55beecac9010a43924c8f3b167d6e15540e"),
    (2080374784, "5cfd09868266e6f4e8347dd4434509cbd2fc603d2744ed650e496fd0e5a89fa7"),
    (1882720062, "624253ca9806b569d9e27c5acf8bcbe76fe6d2c3167fcd4f86b98ede4b911ee1"),
)
ZIP_NAME = f"GLPI-Pilot_{VERSION}_Windows-x64.zip"
PATCH_NAME = f"GLPI-Pilot_{BASE}-vers-{VERSION}_Windows-x64.zip"
EXE = "GLPI-Pilot.exe"
README = "wad/docs/LISEZ-MOI.md"
RELEASE = f"wad/docs/RELEASE-{VERSION}.md"
VERSION_FILE = "wad/version.json"
INVENTORY = "wad/SHA256SUMS.txt"
KNOWLEDGE = "wad/knowledge/manifest.json"
DELIVERY = "kbza.json"
# What this commit tracks replaces the same folder of the base. The base adds licenses of its own, which stay.
TRACKED = ("wad/web/", "wad/docs/", "wad/licenses/", "wad/support/")
WHOLE = ("wad/web/", "wad/docs/")
FORMER_KBZA = "wad/components/kbza/"
MODEL = "qwen3.8-4b-distill-q4_k_m.gguf"
MODEL_SHA = "dec96e8cf2e11b613bb46513dec485377f9ca5a351e71712ee0e244f287c6790"
BUFFER = 4 * 1024**2


def require(condition, message):
    if not condition:
        raise ValueError(message)


def digest(stream):
    return hashlib.file_digest(stream, "sha256").hexdigest()


def sha(data):
    return hashlib.sha256(data).hexdigest()


def checksums(entries):
    return "".join(f"{value}  {name}\n" for name, value in entries.items()).encode()


def knowledge_manifest(delivery):
    """What the pack verifier recomputes: the pinned components of the base, and the delivered KBZA."""
    spec = importlib.util.spec_from_file_location("knowledge_pack", Path("build-tools/knowledge_pack.py").absolute())
    knowledge = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(knowledge)
    require(delivery["folder"] == knowledge.KBZA_PREFIX and delivery["view"]["windowsQualified"] is True,
            "The delivered KBZA is not the qualified component of this commit")
    files = knowledge.base_inventory()
    files.update({knowledge.KBZA_PREFIX + row["path"]: {**row, "path": knowledge.KBZA_PREFIX + row["path"]} for row in delivery["files"]})
    manifest = knowledge.describe(files, delivery["view"])
    knowledge.gates(manifest, require_complete=True, require_windows_qualified=True, public_release=True)
    return knowledge.canonical(manifest)


def stage(published, payload, commit):
    require(subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip() == commit, "Unexpected checkout")
    require(ET.parse("src/GlpiPilot/GlpiPilot.csproj").findtext("PropertyGroup/Version") == VERSION,
            "Project version mismatch")
    program = (published / EXE).read_bytes()
    pe = int.from_bytes(program[60:64], "little")
    require(program.startswith(b"MZ") and program[pe:pe+6] == b"PE\0\0\x64\x86", "Expected an x64 PE")
    meta = dict(version=VERSION, source_commit=commit, executable_sha256=sha(program),
                date=datetime.datetime.now(datetime.timezone.utc).date().isoformat(), build_host="Linux",
                sdk=subprocess.check_output(["dotnet", "--version"], text=True).strip())
    delivery = json.loads(Path("tools/kbza/delivery.json").read_text(encoding="utf-8"))
    with zipfile.ZipFile(payload, "x", zipfile.ZIP_STORED) as package:
        package.writestr(EXE, program)
        package.writestr(VERSION_FILE, json.dumps(meta))
        package.writestr(DELIVERY, json.dumps(delivery))
        package.writestr(KNOWLEDGE, knowledge_manifest(delivery))
        package.write("README.md", README)
        tracked = subprocess.check_output(["git", "ls-files", "-z", "--", *(folder[4:] for folder in TRACKED)]).decode().split("\0")
        for path in filter(None, tracked):
            source = Path(path)
            require(not source.is_symlink() and not any(c in path for c in "\r\n\\:"), f"Unexpected file: {path!r}")
            data = source.read_bytes()
            name = "wad/" + path
            if name.startswith("wad/web/"):
                require(source.suffix in {".js", ".css", ".html", ".png"}, f"Unexpected web file: {path}")
                require((published / name).read_bytes() == data, f"Web publish mismatch: {name}")
            package.writestr(name, data)


def download_base(directory):
    url = f"https://github.com/M4D135/GLPI-Pilot/releases/download/v{BASE}/GLPI-Pilot_{BASE}_Windows-x64.zip"
    archive = directory / "base.zip"
    part = directory / "part"
    with archive.open("xb") as target:
        for i, (size, expected) in enumerate(BASE_PARTS, 1):
            print(f"Downloading base part {i}/3", flush=True)
            subprocess.run(["curl", "--fail", "--silent", "--show-error", "--location", "--proto", "=https",
                            "--connect-timeout", "30", "--speed-limit", "1024", "--speed-time", "90",
                            "--retry", "4", "--retry-all-errors", "--max-filesize", str(size),
                            "--output", str(part), f"{url}.{i:03d}"], check=True)
            with part.open("rb") as source:
                require(part.stat().st_size == size and digest(source) == expected, f"Bad base part {i}")
                source.seek(0)
                shutil.copyfileobj(source, target, BUFFER)
            part.unlink()
    with archive.open("rb") as source:
        require(digest(source) == BASE_SHA, "Bad assembled base ZIP")
    return archive


def component_files(archive, delivery):
    """The delivered component, read from the one archive this commit names."""
    folder, rows = delivery["folder"], {row["path"]: row for row in delivery["files"]}
    require(re.fullmatch(r"wad/components/kbza-[0-9]+[.][0-9]+[.][0-9]+/", folder), "Unexpected KBZA folder")
    with archive.open("rb") as stream:
        require(digest(stream) == delivery["sha256"], "Bad KBZA archive")
    with zipfile.ZipFile(archive) as parts:
        require(len(parts.infolist()) == len(rows) == len(delivery["files"]) and set(parts.namelist()) == rows.keys(), "Unexpected KBZA files")
        files = {folder + name: parts.read(name) for name in rows}
    require(all(sha(data) == rows[name[len(folder):]]["sha256"] for name, data in files.items()), "Bad KBZA file")
    return files


def prepare(base, payload, component, commit):
    hashes = {}
    for line in base.read(INVENTORY).decode().splitlines():
        value, name = line.split("  ", 1)
        require(name not in hashes and re.fullmatch("[0-9a-f]{64}", value), "Invalid inventory")
        hashes[name] = value
    models = {
        f"models/{MODEL}": MODEL_SHA,
        "models/SHA256SUMS.txt": sha(f"{MODEL_SHA}  {MODEL}\n".encode()),
        "models/selected-model.txt": sha(b"qwen3.8-4b-distill"),
    }
    require(len(base.infolist()) == len(hashes) + 4 and
            set(base.namelist()) == hashes.keys() | models.keys() | {INVENTORY}, "Incomplete base inventory")
    meta = json.loads(base.read(VERSION_FILE))
    require(meta["version"] == BASE and meta["target"] == "win-x64" and
            meta["release_channel"] == "public_evaluation" and meta["publication_scope"] == "public" and
            meta["windows_qualified"] is False and meta["knowledge_manifest_sha256"] == hashes[KNOWLEDGE],
            "Unexpected base version or distribution")

    with zipfile.ZipFile(payload) as package:
        build = json.loads(package.read(VERSION_FILE))
        delivery = json.loads(package.read(DELIVERY))
        own = set(package.namelist()) - {VERSION_FILE, DELIVERY}
        require(len(package.infolist()) == len(own) + 2 and {EXE, README, RELEASE, KNOWLEDGE} <= own and
                all(name in (EXE, KNOWLEDGE) or name.startswith(TRACKED) for name in own), "Unexpected build input")
        require(build["version"] == VERSION and build["source_commit"] == commit and
                build["executable_sha256"] == sha(package.read(EXE)), "Build provenance mismatch")
        for key in ("version", "source_commit", "executable_sha256", "date", "build_host", "sdk"):
            meta[key] = build[key]
        meta["knowledge_manifest_sha256"] = sha(package.read(KNOWLEDGE))
        changes = component_files(component, delivery)
        for name in sorted(own):
            require(".." not in name.split("/") and not any(c in name for c in "\r\n\\:"), "Invalid path")
            data = package.read(name)
            if sha(data) != hashes.get(name):
                changes[name] = data
    # The full pack leaves behind the former KBZA engine, and the pages and documents this commit no longer has.
    # The overlay cannot remove them from a folder in place: the application takes the former engine away by itself.
    for name in [n for n in hashes if n.startswith(FORMER_KBZA) or n.startswith(WHOLE) and n not in own]:
        del hashes[name]
    changes[VERSION_FILE] = (json.dumps(meta, ensure_ascii=False, indent=2) + "\n").encode()
    hashes.update({n: sha(data) for n, data in changes.items()})
    changes[INVENTORY] = checksums(dict(sorted(hashes.items(), key=lambda item: item[0].casefold())))
    expected = hashes | models | {INVENTORY: sha(changes[INVENTORY])}
    require(len(expected) == len({n.casefold() for n in expected}), "Windows name collision")
    return changes, expected


def rebuild(download, full, patch, payload, component, commit):
    with download.open("r+b") as work, zipfile.ZipFile(work) as base:
        changes, expected = prepare(base, payload, component, commit)
        with zipfile.ZipFile(patch, "x", zipfile.ZIP_DEFLATED) as small:
            for name, data in changes.items():
                small.writestr(name, data)
        with zipfile.ZipFile(full, "x", zipfile.ZIP_DEFLATED, compresslevel=5, allowZip64=True) as output:
            for name, data in changes.items():
                output.writestr(name, data)
            # ZipFile has loaded the central directory. Read entries backwards so each
            # consumed tail can be freed before writing the next large file. Peak space
            # is roughly the base (6.09 GB) plus the largest single entry (2.78 GB).
            end = download.stat().st_size
            for item in sorted(base.infolist(), key=lambda i: i.header_offset, reverse=True):
                if item.filename in expected and item.filename not in changes:
                    name = item.filename
                    if item.compress_type == zipfile.ZIP_STORED:
                        name = zipfile.ZipInfo(item.filename, item.date_time)
                        name.file_size = item.file_size
                    with base.open(item) as source, output.open(name, "w", force_zip64=item.file_size >= 2**30) as target:
                        shutil.copyfileobj(source, target, BUFFER)
                if end - item.header_offset >= 64 * 1024**2:
                    work.truncate(item.header_offset)
                    end = item.header_offset
    return changes, expected


def verify(archive, expected):
    with zipfile.ZipFile(archive) as pack:
        require(len(pack.infolist()) == len(expected) and set(pack.namelist()) == expected.keys(),
                f"Unexpected paths in {archive.name}")
        for name, value in expected.items():
            with pack.open(name) as stream:
                require(digest(stream) == value, f"Bad output file: {name}")
    print(f"{archive.name}: {len(expected)} files checked", flush=True)


def assembler(size, checksum):
    script = f'''@echo off
setlocal EnableExtensions DisableDelayedExpansion
pushd "%~dp0" || exit /b 1
set "ZIP={ZIP_NAME}"
if exist "%ZIP%" goto exists
for %%P in (001 002 003) do if not exist "%ZIP%.%%P" goto missing
set "TEMPZIP=%ZIP%.%RANDOM%-%RANDOM%.part"
if exist "%TEMPZIP%" goto exists
echo Assemblage des trois parties de GLPI-Pilot {VERSION}...
copy /b "%ZIP%.001"+"%ZIP%.002"+"%ZIP%.003" "%TEMPZIP%" >nul
if errorlevel 1 goto failed
echo Verification SHA-256 du ZIP...
"%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe" -NoLogo -NoProfile -NonInteractive -Command "$ErrorActionPreference='Stop'; $stream=[System.IO.File]::OpenRead($env:TEMPZIP); try {{ if ($stream.Length -ne {size}) {{exit 1}}; $sha=[System.Security.Cryptography.SHA256]::Create(); try {{ $actual=([System.BitConverter]::ToString($sha.ComputeHash($stream))).Replace('-',''); if ($actual -ne '{checksum}') {{exit 1}} }} finally {{ $sha.Dispose() }} }} finally {{ $stream.Dispose() }}"
if errorlevel 1 goto failed
ren "%TEMPZIP%" "%ZIP%"
if errorlevel 1 goto failed
echo ZIP verifie. Extrayez tout dans un nouveau dossier.
echo Ouvrez GLPI-Pilot.exe en gardant wad et models a cote.
pause
popd
exit /b 0
:exists
echo Le fichier existe deja. Utilisez un dossier vide pour reconstituer une nouvelle copie.
goto stop
:missing
echo Placez les trois fichiers .001, .002 et .003 avec Assembler.cmd sans modifier leurs noms.
goto stop
:failed
if exist "%TEMPZIP%" del /q "%TEMPZIP%"
echo Echec de la copie ou du controle. Verifiez les fichiers, PowerShell et la place disponible.
:stop
pause
popd
exit /b 1
'''
    return script.replace("\n", "\r\n").encode("ascii")


def split(full, output):
    size = full.stat().st_size
    require(2 * PART_SIZE < size <= 3 * PART_SIZE, "Pack no longer fits three parts")
    parts = [output / f"{ZIP_NAME}.{i:03d}" for i in range(1, 4)]
    with full.open("r+b") as stream:
        checksum = digest(stream)
        for i in (2, 1, 0):
            stream.seek(i * PART_SIZE)
            with parts[i].open("xb") as part:
                shutil.copyfileobj(stream, part, BUFFER)
            stream.truncate(i * PART_SIZE)
    joined = hashlib.sha256()
    sums = {}
    for path in parts:
        block = hashlib.sha256()
        with path.open("rb") as source:
            while data := source.read(BUFFER):
                joined.update(data)
                block.update(data)
        sums[path.name] = block.hexdigest()
    require(joined.hexdigest() == checksum, "Split ZIP mismatch")
    command = assembler(size, checksum)
    (output / "Assembler.cmd").write_bytes(command)
    sums["Assembler.cmd"] = sha(command)
    with (output / PATCH_NAME).open("rb") as stream:
        sums[PATCH_NAME] = digest(stream)
    sums[ZIP_NAME] = checksum
    (output / "SHA256SUMS.txt").write_bytes(checksums(sums))
    print(checksums(sums).decode(), flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("mode", choices=("stage", "assemble"))
    parser.add_argument("source", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--component", type=Path, help="The delivered KBZA archive, to assemble")
    args = parser.parse_args()
    commit = os.environ["GITHUB_SHA"]
    require(re.fullmatch("[0-9a-f]{40}", commit), "Expected a commit SHA")
    if args.mode == "stage":
        stage(args.source, args.output, commit)
        return
    require(args.component is not None, "The KBZA archive is required to assemble a pack")
    args.output.mkdir()
    with tempfile.TemporaryDirectory(dir=args.output.parent) as temp:
        work = Path(temp)
        full = work / ZIP_NAME
        patch = args.output / PATCH_NAME
        changes, expected = rebuild(download_base(work), full, patch, args.source, args.component, commit)
        verify(patch, {name: expected[name] for name in changes})
        verify(full, expected)
        split(full, args.output)


if __name__ == "__main__":
    main()
