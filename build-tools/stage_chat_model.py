"""Stage the pinned, user-removable starter model next to an offline Windows build."""
from pathlib import Path
import argparse
import hashlib
import shutil
import tempfile

MODEL = "qwen3.8-4b-distill"
FILENAME = MODEL + "-q4_k_m.gguf"
BYTES = 2783446304
SHA256 = "dec96e8cf2e11b613bb46513dec485377f9ca5a351e71712ee0e244f287c6790"


def stage(root: Path, source: Path):
    # Mutable weights have their own inventory. The application manifest covers only the exe and wad.
    marker = root / "wad" / "portable-models.enabled"
    if not marker.is_file() or root.is_symlink() or source.is_symlink() or source.stat().st_size != BYTES:
        raise ValueError("Expected the portable pack and the pinned Empero Q4_K_M file")
    target = root / "models"
    if target.exists() or target.is_symlink():
        raise FileExistsError("Never replace an existing model directory")
    temp = Path(tempfile.mkdtemp(prefix="stage-model-", dir=root.parent))
    try:
        model = temp / FILENAME
        shutil.copyfile(source, model)
        with model.open("rb") as stream:
            if model.stat().st_size != BYTES or hashlib.file_digest(stream, "sha256").hexdigest() != SHA256:
                raise ValueError("Unexpected model data")
        (temp / "SHA256SUMS.txt").write_bytes(f"{SHA256}  {FILENAME}\n".encode("ascii"))
        (temp / "selected-model.txt").write_bytes(MODEL.encode("ascii"))
        temp.rename(target)
    finally:
        if temp.exists():
            shutil.rmtree(temp)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("pack", type=Path)
    parser.add_argument("weights", type=Path)
    args = parser.parse_args()
    stage(args.pack, args.weights)
