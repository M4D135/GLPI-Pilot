"""Build the GLPI Pilot Windows inference runtime and its separate offline weights ZIP."""
from __future__ import annotations
import argparse
import hashlib
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import urllib.request
import zipfile

HERE = Path(__file__).resolve().parent
RESOURCES = HERE / "relais"
ASSETS = {
    "llama": ("llama-b13077-bin-win-cpu-x64.zip", "https://github.com/ggml-org/llama.cpp/releases/download/b13077/llama-b13077-bin-win-cpu-x64.zip",
              "19dacdc381efc6791e5100e12ffa7708591a4c2ef22fac3149d135e0e036df26"),
    # Read for one library only: the graphics chip, beside the CPU engine of the same release.
    "graphics": ("llama-b13077-bin-win-vulkan-x64.zip", "https://github.com/ggml-org/llama.cpp/releases/download/b13077/llama-b13077-bin-win-vulkan-x64.zip",
                 "fa068c7ffe6c52a3f4b1ecc91e169078f4790a0b171666e8f9990bd6078386ee"),
    "openvino": ("openvino-windows.whl", "https://files.pythonhosted.org/packages/59/c0/0321a5bc8179b589a6f9fe401d72ec9e95912cdf62dec3a2e7b6f9f4d807/openvino-2026.3.0-22451-cp312-cp312-win_amd64.whl",
                 "865d2e7e947e544d67117cf79dc160241584ce2138dd5a878e91053ba4f50bf0"),
    "model": ("qwen3.5-2b-q4_k_m.gguf", "https://huggingface.co/unsloth/Qwen3.5-2B-GGUF/resolve/f6d5376be1edb4d416d56da11e5397a961aca8ae/Qwen3.5-2B-Q4_K_M.gguf",
              "aaf42c8b7c3cab2bf3d69c355048d4a0ee9973d48f16c731c0520ee914699223"),
}
MODEL_BYTES = 1280835840
MODEL_ZIP = "GLPI-Pilot-Relais-Qwen3.5-2B-Q4_K_M.zip"
MODEL_ZIP_SHA = "74d00162e237ae0cdd353001d8a555941d74e1d1800ecf652b28ec55c7da74e1"
MODEL_MEMBER = "wad/relais/models/" + ASSETS["model"][0]
LLAMA_FILES = ["ggml-base.dll", "ggml.dll", "llama.dll", "llama-common.dll", "llama-completion.exe", "llama-completion-impl.dll",
               # The engine of the optional component of the assistant: the same library, behind 127.0.0.1 and a key of one run.
               "llama-server.exe", "llama-server-impl.dll", "mtmd.dll", "libomp.dll", "LICENSE-LLVM-OpenMP", "ggml-rpc.dll"]
GRAPHICS_FILE = "ggml-vulkan.dll"
LLAMA_CPUS = "alderlake cannonlake cascadelake cooperlake haswell icelake ivybridge piledriver sandybridge sapphirerapids skylakex sse42 x64 zen4".split()


def digest(stream):
    return hashlib.file_digest(stream, "sha256").hexdigest()


def file_hash(path):
    with path.open("rb") as stream:
        return digest(stream)


def pinned(kind, path, cache, download):
    name, url, expected = ASSETS[kind]
    target = path or cache / name
    if not target.is_file():
        if path or not download:
            raise ValueError(f"Missing {kind} input: {target}. Supply the file or explicitly use --download.")
        target.parent.mkdir(parents=True, exist_ok=True)
        with tempfile.NamedTemporaryFile(dir=target.parent, delete=False) as out:
            temporary = Path(out.name)
        try:
            request = urllib.request.Request(url, headers={"User-Agent": "GLPI-Pilot-release/5"})
            with urllib.request.urlopen(request, timeout=90) as response, temporary.open("wb") as out:
                if not response.url.startswith("https://"):
                    raise ValueError("Unexpected insecure download redirect")
                shutil.copyfileobj(response, out, length=1024**2)
            if file_hash(temporary) != expected:
                raise ValueError(f"{kind}: downloaded SHA-256 mismatch")
            temporary.replace(target)
        finally:
            temporary.unlink(missing_ok=True)
    if target.is_symlink() or file_hash(target) != expected or kind == "model" and target.stat().st_size != MODEL_BYTES:
        raise ValueError(f"{kind}: input SHA-256 or size mismatch")
    return target


def runtime_hashes():
    lines = (RESOURCES / "runtime.sha256").read_text(encoding="utf-8").splitlines()
    return {name: expected for expected, name in (line.split("  ", 1) for line in lines)}


def verify_runtime(root):
    expected = runtime_hashes()
    files = list(root.rglob("*"))
    if root.is_symlink() or any(p.is_symlink() for p in files):
        raise ValueError("Linked entry in runtime")
    actual = {p.relative_to(root).as_posix(): file_hash(p) for p in files if p.is_file()}
    if actual != expected:
        differing = sorted(k for k in actual.keys() | expected.keys() if actual.get(k) != expected.get(k))
        raise ValueError("Unexpected inference runtime contents: " + ", ".join(differing))
    return actual


def runtime(args):
    out = args.output
    if out.exists():
        verify_runtime(out)
        return
    out.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=out.parent) as tmp:
        stage = Path(tmp) / "runtime"
        if args.from_directory:
            verify_runtime(args.from_directory)
            shutil.copytree(args.from_directory, stage)
        elif args.from_pack:
            # Offline DEV rebuild: extract only exact, known runtime members.
            expected = runtime_hashes()
            with zipfile.ZipFile(args.from_pack) as z:
                prefix = "wad/relais/"
                members = [entry for entry in z.infolist() if entry.filename.startswith(prefix) and not entry.is_dir()]
                if len(members) != len(expected) or {e.filename[len(prefix):] for e in members} != set(expected):
                    raise ValueError("Invalid inference runtime in DEV pack")
                for entry in members:
                    if entry.file_size > 160 * 1024**2:
                        raise ValueError("Unexpected inference runtime file size")
                    target = stage / entry.filename[len(prefix):]
                    target.parent.mkdir(parents=True, exist_ok=True)
                    with z.open(entry) as src, target.open("xb") as dst:
                        shutil.copyfileobj(src, dst)
            verify_runtime(stage)
        else:
            llama = pinned("llama", args.llama, args.cache, args.download)
            graphics = pinned("graphics", args.graphics, args.cache, args.download)
            wheel = pinned("openvino", args.wheel, args.cache, args.download)
            binary = stage / "bin"
            binary.mkdir(parents=True)
            with zipfile.ZipFile(llama) as z:
                for name in LLAMA_FILES + ["ggml-cpu-" + cpu + ".dll" for cpu in LLAMA_CPUS]:
                    with z.open(name) as src, (binary / name).open("wb") as dst:
                        shutil.copyfileobj(src, dst)
            (stage / "graphics").mkdir()
            with zipfile.ZipFile(graphics) as z, z.open(GRAPHICS_FILE) as src, (stage / "graphics" / GRAPHICS_FILE).open("wb") as dst:
                shutil.copyfileobj(src, dst)
            (stage / "licenses").mkdir()
            shutil.copyfile(RESOURCES / "llama.cpp-MIT.txt", stage / "licenses/llama.cpp-MIT.txt")
            subprocess.run([sys.executable, str(HERE / "decision/prepare.py"), "--wheel", str(wheel), "--output", str(stage / "decision")], check=True)
            verify_runtime(stage)
        stage.rename(out)


def model_text():
    header = "wad/relais/"
    return {
        header + "licenses/Qwen3.5-2B-Apache-2.0.txt": (RESOURCES / "Qwen3.5-2B-Apache-2.0.txt").read_bytes(),
        header + "licenses/Qwen3.5-2B-SOURCES.txt": (
            "Qwen3.5-2B by Qwen, Apache License 2.0.\n"
            "https://huggingface.co/Qwen/Qwen3.5-2B/tree/15852e8c16360a2fea060d615a32b45270f8a8fc\n"
            "Q4_K_M GGUF by Unsloth. The upstream quantized weights are redistributed verbatim.\n"
            + ASSETS["model"][1] + "\n").encode(),
        header + "INSTALLER-Qwen3.5-2B.txt": (
            "GLPI Pilot 5 · Relais local\n\nDans Relais, ouvrez le choix du modèle et importez ce ZIP. "
            "Les poids sont conservés dans le dossier utilisateur de GLPI Pilot. "
            "Sélectionnez ensuite Qwen3.5-2B pour les questions en français.\n"
            "Le moteur llama.cpp et le moteur de décision OpenVINO sont compris dans l’application Windows x64.\n").encode(),
        header + "models/Qwen3.5-2B.sha256": (ASSETS["model"][2] + "  " + ASSETS["model"][0] + "\n").encode(),
    }


def info(name):
    # Fixed ZIP_STORED representation does not depend on host OS, time or zlib version.
    entry = zipfile.ZipInfo(name, date_time=(2026, 1, 1, 0, 0, 0))
    entry.create_system = 3
    entry.external_attr = 0o100644 << 16
    return entry


def verify_model(path):
    if path.stat().st_size >= 2**31:
        raise ValueError("The optional archive exceeds the GitHub asset limit")
    with zipfile.ZipFile(path) as z:
        notes = model_text()
        names = z.namelist()
        if len(set(names)) != len(names) or set(names) != {MODEL_MEMBER, *notes}:
            raise ValueError("Unexpected optional archive members")
        for name, value in notes.items():
            entry = z.getinfo(name)
            if entry.file_size != len(value) or z.read(entry) != value:
                raise ValueError("Optional pack notice mismatch: " + name)
        model = z.getinfo(MODEL_MEMBER)
        with z.open(model) as src:
            if model.file_size != MODEL_BYTES or digest(src) != ASSETS["model"][2]:
                raise ValueError("Qwen GGUF digest mismatch")
    outer = file_hash(path)
    if outer != MODEL_ZIP_SHA:
        raise ValueError("The optional archive is not the release-pinned ZIP")
    return outer


def model(args):
    out = args.output
    if out.exists():
        print(f"{verify_model(out)}  {out.name}")
        return
    weights = pinned("model", args.model, args.cache, args.download)
    notes = model_text()
    out.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=out.parent) as tmp:
        stage = Path(tmp) / MODEL_ZIP
        with zipfile.ZipFile(stage, "x", allowZip64=False) as z:
            for name in sorted([MODEL_MEMBER, *notes]):
                if name == MODEL_MEMBER:
                    with weights.open("rb") as src, z.open(info(name), "w") as dst:
                        shutil.copyfileobj(src, dst, length=2**20)
                else:
                    z.writestr(info(name), notes[name])
        checksum = verify_model(stage)
        stage.rename(out)
    print(f"{checksum}  {out.name}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="command", required=True)
    application = sub.add_parser("runtime")
    application.add_argument("--llama", type=Path)
    application.add_argument("--graphics", type=Path)
    application.add_argument("--wheel", type=Path)
    reuse = application.add_mutually_exclusive_group()
    reuse.add_argument("--from-pack", type=Path, help="Reuse the embedded runtime from a DEV archive offline")
    reuse.add_argument("--from-directory", type=Path, help="Reuse a previously verified runtime tree offline")
    offline = sub.add_parser("model")
    offline.add_argument("--model", type=Path)
    for tool in (application, offline):
        tool.add_argument("--output", type=Path, required=True)
        tool.add_argument("--download", action="store_true", help="Download missing pinned inputs")
        tool.add_argument("--cache", type=Path, default=Path("artifacts/relais-inputs"))
    check = sub.add_parser("verify-model")
    check.add_argument("archive", type=Path)
    args = parser.parse_args()
    if args.command == "runtime":
        runtime(args)
    elif args.command == "model":
        model(args)
    else:
        print(f"{verify_model(args.archive)}  {args.archive.name}")


if __name__ == "__main__":
    main()
