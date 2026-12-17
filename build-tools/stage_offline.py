"""Stage pinned offline add-ons after the Playwright driver, licences and Relais.

Usage: python3 build-tools/stage_offline.py PACK ADDONS PLAYWRIGHT_FIREFOX_TAR_GZ
Run before producing version.json, SHA256SUMS.txt and the private Windows ZIP.
No downloads, dependency execution or changes to the knowledge pack inventory.
"""
import argparse
import hashlib
import json
from pathlib import Path
import re
import shutil
import stat
import tarfile
import tempfile
import zipfile


TOOLS = Path(__file__).resolve().parent
CORE = TOOLS.parent / "src/GlpiPilot/Core"
FIREFOX = (133305791, "eb9aee00208541a3ea7f8376bfda0126988ff4af458be0a429861bd6ac2ac050")
RANKING = ("bge-reranker-v2-m3-q8_0.gguf", 635676416,
           "a43c7c9b11a4c1517e5bf95151960e1621d1b72f7a493364b01e386cf1aaa1d3")
CUDA_ROOT = "offline/cuda-b13077/bin"
NOTICE = """Composants de la distribution privée hors ligne pour Windows x64

CUDA 13.5 — cudart, cuBLAS et cuBLAS Lt de NVIDIA
Les conditions et notices NVIDIA sont disponibles dans Réglages et sur
https://docs.nvidia.com/cuda/eula/index.html
Le pilote graphique NVIDIA reste à la charge du poste.
Les DLL proviennent des deux archives officielles de llama.cpp b13077
https://github.com/ggml-org/llama.cpp/releases/tag/b13077
Le moteur conserve les licences CUDA-llama.cpp-MIT.txt et CUDA-LLVM-OpenMP.txt.
Les noms et empreintes des fichiers livrés figurent dans wad/SHA256SUMS.txt.

Reclassement BAAI/bge-reranker-v2-m3, licence BGE-reranker-Apache-2.0.txt
Modèle https://huggingface.co/BAAI/bge-reranker-v2-m3
Quantification GGUF Q8_0 fournie par gpustack, conservée sans modification
https://huggingface.co/gpustack/bge-reranker-v2-m3-GGUF/tree/3093af03b1a635e67b084b1d8c03c5f5e020fd05

Firefox 155.0 et FFmpeg fournis par Playwright, révisions 1543 et 1011
https://github.com/microsoft/playwright/tree/v1.63.0/browser_patches
https://www.mozilla.org/MPL/2.0/
https://ffmpeg.org/legal.html
"""


def require(ok, message):
    if not ok:
        raise ValueError(message)


def plain(path):
    require(not path.is_symlink() and path.absolute() == path.resolve(), f"Linked path: {path.name}")
    return path


def relative(name):
    require(not re.search(r'[\x00-\x1f<>:"\\|?*]', name)
            and all(part and not part.endswith((".", " ")) for part in name.split("/")),
            f"Invalid relative name: {name}")
    return name


def digest(path):
    value = hashlib.sha256()
    with plain(path).open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            value.update(chunk)
    return value.hexdigest()


def verify(path, size, expected):
    require(plain(path).is_file() and path.stat().st_size == size and digest(path) == expected,
            f"Missing or invalid file: {path.name}")


def write(stream, path, size, expected=None):
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("xb") as target:
        shutil.copyfileobj(stream, target, 1024 * 1024)
    require(path.stat().st_size == size and (expected is None or digest(path) == expected),
            f"Invalid extracted data: {path.name}")


def copy(source, path, size, expected):
    with plain(source).open("rb") as stream:
        write(stream, path, size, expected)


def inventory(root):
    require(plain(root).is_dir(), f"Missing directory: {root.name}")
    files = set()
    for path in root.rglob("*"):
        if not plain(path).is_dir():
            require(path.is_file(), f"Invalid file: {path.name}")
            files.add(path.relative_to(root).as_posix())
    require(len({name.casefold() for name in files}) == len(files), "Duplicate Windows paths")
    return files


def webview(addons, stage):
    pin = json.loads((TOOLS / "WebView2Runtime.json").read_bytes())
    require(pin["architecture"] == "x64", "Expected WebView2 x64")
    verify(addons / "WebView2.cab", pin["bytes"], pin["sha256"])
    index = (TOOLS / "WebView2Runtime.files.sha256").read_bytes().replace(b"\r\n", b"\n")
    require(hashlib.sha256(index).hexdigest() == pin["files_sha256"], "WebView2 index changed")
    files = {}
    for line in index.decode("utf-8").splitlines():
        sha, name = line.split("  ", 1)
        require(re.fullmatch("[0-9a-f]{64}", sha) and name not in files, "Invalid WebView2 index")
        files[relative(name)] = sha
    root = addons / "fixe"
    require(len(files) == pin["file_count"] and inventory(root) == files.keys()
            and "msedgewebview2.exe" in files, "WebView2 inventory mismatch")
    require(sum((root / name).stat().st_size for name in files) == pin["expanded_bytes"],
            "Unexpected WebView2 payload size")
    for name, sha in files.items():
        copy(root / name, stage / "runtime/webview2" / name, (root / name).stat().st_size, sha)


def cuda(addons, stage):
    runtime = (CORE / "RelaisCudaRuntime.cs").read_text(encoding="utf-8")
    entries = (CORE / "RelaisCudaRuntime.Files.cs").read_text(encoding="utf-8")
    pattern = r'\("([^"]+)", (\d+), "([0-9a-f]{64})"\)'
    archives = re.findall(r'\b(Engine|Libraries)\s*=\s*Archive' + pattern, runtime)
    require(len(archives) == 2 and {row[0] for row in archives} == {"Engine", "Libraries"},
            "Missing CUDA archive pins")
    count = total = 0
    for kind, filename, length, sha in archives:
        path = addons / relative(filename)
        verify(path, int(length), sha)
        group = "EngineFiles" if kind == "Engine" else "LibraryFiles"
        rows = entries.split(group + " =", 1)[1].split("];", 1)[0]
        with zipfile.ZipFile(path) as archive:
            require(len(archive.infolist()) == len(set(archive.namelist())), "Duplicate CUDA entries")
            for name, size, expected in re.findall("new" + pattern, rows):
                require("/" not in relative(name), "Nested CUDA entry")
                item = archive.getinfo(name)
                require(not stat.S_ISLNK(item.external_attr >> 16) and item.file_size == int(size),
                        f"Invalid CUDA entry: {name}")
                with archive.open(item) as source:
                    write(source, stage / CUDA_ROOT / name, item.file_size, expected)
                count += 1
                total += item.file_size
    require((count, total) == (29, 830945389), "Incomplete CUDA subset")


def browsers(archive, wad, stage):
    verify(archive, *FIREFOX)
    catalogue = json.loads(plain(wad / ".playwright/package/browsers.json").read_bytes())
    revisions = {item["name"]: item["revision"] for item in catalogue["browsers"]}
    require(revisions["firefox"] == "1543" and revisions["ffmpeg"] == "1011", "Playwright mismatch")
    root = stage / ".local-browsers"
    count = total = 0
    with tarfile.open(archive, "r:gz") as bundle:
        for item in bundle:
            name = relative(item.name)
            require(name.split("/", 1)[0] in ("firefox-1543", "ffmpeg-1011"), "Extra browser component")
            if item.isdir():
                (root / name).mkdir(parents=True, exist_ok=True)
                continue
            require(item.isfile(), "Only regular browser files are allowed")
            with bundle.extractfile(item) as source:
                write(source, root / name, item.size)
            count += 1
            total += item.size
    require((count, total) == (65, 361862260), "Incomplete browser cache")
    for name in ("firefox-1543/firefox/firefox.exe", "ffmpeg-1011/ffmpeg-win64.exe",
                 "firefox-1543/INSTALLATION_COMPLETE", "ffmpeg-1011/INSTALLATION_COMPLETE"):
        require((root / name).is_file(), f"Missing browser file: {name}")


def extras(addons, wad, stage):
    name, size, sha = RANKING
    catalogue = (CORE / "RelaisModelCatalog.cs").read_text(encoding="utf-8")
    require(re.search(r'"' + re.escape(name) + r'",\s*' + str(size) + r',\s*"' + sha + '"', catalogue),
            "Reranker catalog pin changed")
    copy(addons / name, stage / "offline/reranker" / name, size, sha)
    licences = stage / "licenses"
    licences.mkdir()
    for source, target in ((stage / CUDA_ROOT / "LICENSE-LLVM-OpenMP", "CUDA-LLVM-OpenMP.txt"),
                           (TOOLS / "relais/llama.cpp-MIT.txt", "CUDA-llama.cpp-MIT.txt"),
                           (TOOLS.parent / "licenses/SQLitePCLRaw-Apache-2.0.txt", "BGE-reranker-Apache-2.0.txt")):
        copy(source, licences / target, source.stat().st_size, digest(source))
    for name in ("WebView2-FixedRuntime-LICENSE.html", "WebView2-SDK-LICENSE.txt"):
        source = TOOLS.parent / "licenses" / name
        verify(wad / "licenses" / name, source.stat().st_size, digest(source))
    (licences / "OFFLINE-COMPONENTS.txt").write_bytes(NOTICE.encode("utf-8"))
    (stage / "portable-models.enabled").write_bytes(b"1")


def publish(stage, wad):
    # Reject unexpected files in owned subtrees and leave surrounding components alone.
    files = inventory(stage)
    for name in ("offline/reranker", "offline/cuda-b13077", ".local-browsers", "runtime/webview2"):
        target = plain(wad / name)
        if target.exists():
            require(inventory(target) <= inventory(stage / name), f"Unexpected files under {name}")
    for name in files:
        target = plain(wad / name)
        if target.exists():
            require(target.is_file(), f"Invalid destination: {name}")
    for name in sorted(files):
        target = wad / name
        target.parent.mkdir(parents=True, exist_ok=True)
        (stage / name).replace(target)
    print(f"Offline components staged: {len(files)} files, {sum((wad / n).stat().st_size for n in files)} bytes")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("pack", type=Path)
    parser.add_argument("addons", type=Path)
    parser.add_argument("firefox", type=Path)
    args = parser.parse_args()
    wad = plain(args.pack / "wad")
    require(wad.is_dir() and plain(args.addons).is_dir(), "Missing pack or add-ons directory")
    with tempfile.TemporaryDirectory(prefix="offline-", dir=args.pack.parent) as temp:
        stage = Path(temp)
        browsers(args.firefox, wad, stage)
        webview(args.addons, stage)
        cuda(args.addons, stage)
        extras(args.addons, wad, stage)
        publish(stage, wad)


if __name__ == "__main__":
    main()
