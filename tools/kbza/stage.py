"""Verify/stage an explicit KBZA component, never a user's memory tree.

Everything is compared with this repository: the upstream inventory, the programs, the
official Python files and the control that no memory is carried. The Windows
qualification report is separate evidence, supplied by the caller.
"""
import argparse
import hashlib
import json
from pathlib import Path, PurePosixPath
import shutil
import sys
import tempfile

HERE = Path(__file__).absolute().parent
sys.path[:0] = [str(HERE), str(HERE.parents[1] / "build-tools")]  # Also loaded by path, from knowledge_pack.py.
import no_memories  # noqa: E402
import prepare  # noqa: E402
import python_embarque  # noqa: E402

QUALIFICATION = "glpi-kbza-windows-qualification/2"
CHECKS = ("captureRecallAfterRestart", "conversationScopes", "correctionAndConsolidation", "forgetNoResurrection",
          "vectorProjection", "crossAccountAcl", "dependenciesClosed", "cancellation", "legacyJournals",
          "interruptedWrite", "concurrentProcesses")


def sha(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def file(root, name):
    path = PurePosixPath(name)
    if (type(name) is not str or "\\" in name or ":" in name or path.is_absolute() or path.as_posix() != name
            or any(part == ".." or part.endswith((".", " ")) for part in path.parts)):
        raise ValueError("Invalid relative component path")
    target = root.joinpath(*path.parts)
    if any(item.is_symlink() for item in (target, *target.parents)) or not target.is_file():
        raise ValueError("Component file absent or symbolic: " + name)
    return target


def runtime_files(root, runtime_manifest_sha256):
    """The official Python files, each with the hash pinned in this repository."""
    if runtime_manifest_sha256 != python_embarque.manifest_sha256():
        raise ValueError("The runtime manifest is not the approved one")
    if (file(root, "qualification-manifest.json").read_bytes() != python_embarque.inventory()
            or file(root, "runtime.json").read_bytes() != python_embarque.launcher()):
        raise ValueError("The runtime launcher inventory does not match the approved manifest")
    files = []
    for name, expected in python_embarque.KEPT.items():
        path = python_embarque.FOLDER + "/" + name
        if sha(file(root, path)) != expected:
            raise ValueError("Runtime file differs: " + name)
        files.append(path)
    return files


def qualified(report, runtime_manifest_sha256, metadata):
    checks = report.get("journalChecks", {})
    return (report.get("schema") == QUALIFICATION and report.get("platform") == "windows"
            and report.get("manifestSha256") == runtime_manifest_sha256
            and report.get("kbzaCommit") == metadata["upstreamCommit"] and report.get("programs") == metadata["programs"]
            and all(checks.get(name) is True for name in CHECKS))


def verify(component_root, runtime_manifest_sha256, qualification_path=None, require_windows_qualified=False):
    """Return the complete, hash-checked relative copy list; no side effects."""
    root = Path(component_root).absolute()
    if file(root, "upstream/upstream.json").read_bytes() != (HERE / "upstream.json").read_bytes():
        raise ValueError("KBZA source allowlist does not match the pinned inventory")
    inventory = json.loads((HERE / "upstream.json").read_text(encoding="utf-8"))
    files = ["upstream/upstream.json", "component.json", "runtime.json", "qualification-manifest.json"]
    for row in inventory["files"]:
        name = "upstream/" + row["path"]
        if sha(file(root, name)) != row["sha256"]:
            raise ValueError("Pinned KBZA source differs: " + row["path"])
        files.append(name)
    for name in (*prepare.PROGRAMS, "NOTICE-KBZA.txt"):
        if sha(file(root, name)) != sha(HERE / name):
            raise ValueError("The GLPI programs or notice do not match this build: " + name)
        files.append(name)
    metadata = json.loads(file(root, "component.json").read_text(encoding="utf-8"))
    if (metadata.get("schema") != "glpi-kbza-component/2" or metadata.get("upstreamCommit") != inventory["commit"]
            or metadata.get("sourceFiles") != len(inventory["files"])
            or metadata.get("programs") != {name: sha(HERE / name) for name in prepare.PROGRAMS}
            or metadata.get("containsUserData") is not False or metadata.get("containsChatWeights") is not False):
        raise ValueError("The component receipt is invalid")
    files.extend(runtime_files(root, runtime_manifest_sha256))
    # Refuse unexpected code/data instead of copying an arbitrary tree. Reports
    # may remain outside the component and are never copied as memory content.
    actual = {path.relative_to(root).as_posix() for path in root.rglob("*") if path.is_file() or path.is_symlink()}
    if actual != set(files):
        raise ValueError("Component contains unlisted files or misses an approved file")
    no_memories.check(root, metadata.get("noMemories"))
    report = {} if qualification_path is None else json.loads(Path(qualification_path).read_text(encoding="utf-8"))
    proven = qualified(report, runtime_manifest_sha256, metadata)
    if require_windows_qualified and not proven:
        raise ValueError("The actual pinned Windows journal/vector/ACL pack has not passed integration qualification")
    return {"schema": "glpi-kbza-stage/2", "files": files, "sourceFiles": len(inventory["files"]),
            "upstreamCommit": inventory["commit"], "kbzaVersion": inventory["kbzaVersion"],
            "programs": metadata["programs"], "runtimeManifestSha256": runtime_manifest_sha256,
            "windowsQualified": proven, "boundedKbzaSearch": False, "containsUserData": False,
            "containsChatWeights": False, "noMemoriesSha256": metadata["noMemories"]["contentSha256"],
            "distribution": metadata["distribution"]}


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
