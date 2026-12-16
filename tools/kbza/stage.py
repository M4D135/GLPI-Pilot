"""Verify/stage an explicit KBZA component, never a user's memory tree.

Source checks use the repository-pinned allowlist. Runtime checks require an
approved manifest SHA256 supplied independently; observing hashes here does not
approve a runtime. Public redistribution permission is a separate release gate.
"""
import argparse
import hashlib
import json
from pathlib import Path, PurePosixPath
import re
import shutil
import tempfile

HERE = Path(__file__).absolute().parent
SOURCE_HASH = "30bbff2eaa26838cbb2f0185f6f6bfb48986ae05113f59612276fec2b8c02e49"
UPSTREAM = "0ea8984684a8e01d190b488a19c67bc6526ea99f"
_SHA = re.compile(r"[0-9a-f]{64}\Z")


def sha(path):
    value = hashlib.sha256()
    with path.open("rb") as stream:
        for data in iter(lambda: stream.read(1024 * 1024), b""):
            value.update(data)
    return value.hexdigest()


def relative(value):
    if type(value) is not str or "\\" in value or "\0" in value or ":" in value:
        raise ValueError("Invalid relative component path")
    path = PurePosixPath(value)
    if path.is_absolute() or path.as_posix() != value or not path.parts or any(part in ("", ".", "..") or part.endswith((".", " ")) for part in path.parts):
        raise ValueError("Invalid relative component path")
    return path


def file(root, name):
    target = root.joinpath(*relative(name).parts)
    if any(item.is_symlink() for item in (target, *target.parents)) or not target.is_file():
        raise ValueError("Component file absent or symbolic: " + name)
    return target


def runtime_files(root, runtime_manifest_sha256):
    """Check the Windows launcher contract without approving sources or qualification."""
    if not _SHA.fullmatch(runtime_manifest_sha256 or ""):
        raise ValueError("An independently approved runtime manifest SHA256 is required")
    files = []
    runtime = json.loads(file(root, "runtime.json").read_text(encoding="utf-8"))
    if runtime.get("schema") != "glpi-kbza-runtime/1" or runtime.get("pathStyle") != "cygwin":
        raise ValueError("This staging contract requires the private Windows Cygwin runtime")
    # The Windows host reads this field before it can prepare any private memory.
    # A verified manifest alone must not admit a launcher that names another one.
    if runtime.get("inventorySha256") != runtime_manifest_sha256:
        raise ValueError("The runtime launcher inventory does not match the independently approved manifest")
    for key in ("python", "cygpath"):
        path = str(relative(runtime.get(key)))
        if not path.startswith("cygwin/"):
            raise ValueError("Runtime executables must belong to the private Cygwin tree")
        file(root, path)
    manifest_path = file(root, "qualification-manifest.json")
    if sha(manifest_path) != runtime_manifest_sha256:
        raise ValueError("The runtime manifest is not the independently approved one")
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    if manifest.get("schema") != 1 or not 5 <= len(manifest.get("files", [])) <= 50000:
        raise ValueError("The explicit runtime inventory is invalid")
    roles, seen = {}, set()
    for row in manifest["files"]:
        name = str(relative(row["path"]))
        if name.casefold() in seen or not _SHA.fullmatch(row.get("sha256", "")):
            raise ValueError("The runtime inventory contains duplicate or unverified files")
        seen.add(name.casefold())
        if (any(part in {".kbza", "learnings", "exchanges", "memories", "vault"} for part in PurePosixPath(name).parts)
                or name.endswith((".sqlite", ".sqlite3", ".db", ".gguf"))):
            raise ValueError("Runtime inventory contains a data/model path")
        path = "cygwin/" + name
        if sha(file(root, path)) != row["sha256"]:
            raise ValueError("Runtime file differs: " + name)
        files.append(path)
        if row.get("role"):
            roles.setdefault(row["role"], []).append(path)
    if any(len(roles.get(role, [])) != 1 for role in ("python", "cygwin", "git", "cygpath", "id")):
        raise ValueError("Python, Cygwin DLL, Git, cygpath and id must each be pinned exactly once")
    if runtime["python"] != roles["python"][0] or runtime["cygpath"] != roles["cygpath"][0]:
        raise ValueError("The launcher does not use the pinned runtime executables")
    if not roles.get("license") or not roles.get("source-offer"):
        raise ValueError("Runtime licence texts and corresponding source provision must be inventoried")
    return files


def verify(component_root, runtime_manifest_sha256, qualification_path=None, require_windows_qualified=False):
    """Return the complete, hash-checked relative copy list; no side effects.

    The aggregate qualification report contains the raw probe fields plus
    `kbzaCommit`, `bridgeSha256` and `journalChecks` from Windows integration.
    A Linux probe or primitive-only report never qualifies a Windows release.
    """
    root = Path(component_root).absolute()
    if not _SHA.fullmatch(runtime_manifest_sha256 or ""):
        raise ValueError("An independently approved runtime manifest SHA256 is required")
    source = file(root, "upstream/upstream.json")
    if sha(source) != SOURCE_HASH or sha(HERE / "upstream.json") != SOURCE_HASH:
        raise ValueError("KBZA source allowlist does not match the pinned inventory")
    inventory = json.loads(source.read_text(encoding="utf-8"))
    if inventory["commit"] != UPSTREAM or len(inventory["files"]) != 135:
        raise ValueError("KBZA source inventory is incomplete")
    files = ["upstream/upstream.json", "glpi_bridge.py", "NOTICE-KBZA.txt", "component.json", "runtime.json", "qualification-manifest.json"]
    for row in inventory["files"]:
        name = "upstream/" + row["path"]
        if sha(file(root, name)) != row["sha256"]:
            raise ValueError("Pinned KBZA source differs: " + row["path"])
        files.append(name)
    bridge_hash = sha(file(root, "glpi_bridge.py"))
    if bridge_hash != sha(HERE / "glpi_bridge.py"):
        raise ValueError("The GLPI bridge does not match this build")
    notice = file(root, "NOTICE-KBZA.txt").read_bytes()
    if hashlib.sha1(b"blob " + str(len(notice)).encode() + b"\0" + notice).hexdigest() != "975d3d90e52d7d97c3f122eca1b087e3fce79e0f":
        raise ValueError("The upstream licensing notice changed")
    metadata = json.loads(file(root, "component.json").read_text(encoding="utf-8"))
    if (metadata.get("schema") != "glpi-kbza-component/1" or metadata.get("upstreamCommit") != UPSTREAM
            or metadata.get("sourceFiles") != 135 or metadata.get("bridgeSha256") != bridge_hash
            or metadata.get("containsUserData") is not False or metadata.get("containsChatWeights") is not False):
        raise ValueError("The component receipt is invalid")
    files.extend(runtime_files(root, runtime_manifest_sha256))
    # Refuse unexpected code/data instead of copying an arbitrary tree. Reports
    # may remain outside the component and are never copied as memory content.
    actual = {path.relative_to(root).as_posix() for path in root.rglob("*") if path.is_file() or path.is_symlink()}
    if actual != set(files):
        raise ValueError("Component contains unlisted files or misses an approved file")
    report = None if qualification_path is None else json.loads(Path(qualification_path).read_text(encoding="utf-8"))
    checks = (report or {}).get("journalChecks", {})
    needed = ("captureRecallAfterRestart", "conversationScopes", "correctionAndConsolidation", "forgetNoResurrection",
              "vectorProjection", "crossAccountAcl", "dependenciesClosed", "cancellation")
    qualified = bool(report and report.get("platform", "").startswith("cygwin")
        and report.get("manifestSha256") == runtime_manifest_sha256
        and report.get("kbzaCommit") == UPSTREAM and report.get("bridgeSha256") == bridge_hash
        and report.get("capabilities", {}).get("runtimePrimitives") is True
        and all(checks.get(name) is True for name in needed))
    if require_windows_qualified and not qualified:
        raise ValueError("The actual pinned Windows journal/vector/ACL pack has not passed integration qualification")
    return {"schema": "glpi-kbza-stage/1", "files": files, "sourceFiles": 135, "upstreamCommit": UPSTREAM,
        "bridgeSha256": bridge_hash, "runtimeManifestSha256": runtime_manifest_sha256,
        "windowsQualified": qualified, "boundedKbzaSearch": False, "containsUserData": False,
        "containsChatWeights": False, "publicationLicense": "not_granted_by_upstream",
        "distribution": "private_evaluation"}


def stage(component, destination, **options):
    verified = verify(component, **options)
    root, destination = Path(component).absolute(), Path(destination).absolute()
    if destination.exists() or destination.is_symlink() or destination == root or root in destination.parents:
        raise ValueError("Staging destination must be new and outside the supplied component")
    destination.parent.mkdir(parents=True, exist_ok=True)
    temporary = Path(tempfile.mkdtemp(prefix="kbza-verified-", dir=destination.parent))
    try:
        for name in verified["files"]:
            target = temporary / name
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(file(root, name), target)
        # Re-read the destination before publishing it; source changes during
        # the copy cannot turn an initial verification into false assurance.
        verify(temporary, **options)
        temporary.rename(destination)
    finally:
        if temporary.exists():
            shutil.rmtree(temporary)
    return {**verified, "destination": str(destination)}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--component", required=True)
    parser.add_argument("--destination")
    parser.add_argument("--runtime-manifest-sha256", required=True)
    parser.add_argument("--qualification")
    parser.add_argument("--require-windows-qualified", action="store_true")
    args = parser.parse_args()
    options = dict(runtime_manifest_sha256=args.runtime_manifest_sha256, qualification_path=args.qualification,
                   require_windows_qualified=args.require_windows_qualified)
    result = stage(args.component, args.destination, **options) if args.destination else verify(args.component, **options)
    print(json.dumps({**{key: value for key, value in result.items() if key != "files"},
                      "verifiedFiles": len(result["files"])}, ensure_ascii=False))
