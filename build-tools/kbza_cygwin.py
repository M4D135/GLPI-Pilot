"""Build the private Cygwin runtime from an audited, versioned package closure.

No package script or binary is executed. All archives, including corresponding
sources, are verified before extraction. The output remains an unqualified
Windows evaluation runtime until the separate Cygwin/KBZA probes pass.
"""
from __future__ import annotations

import argparse
from concurrent.futures import ThreadPoolExecutor, as_completed
from contextlib import contextmanager
import hashlib
import json
from pathlib import Path, PurePosixPath
import posixpath
import re
import shutil
import sys
import tarfile
import tempfile
import urllib.request

HERE = Path(__file__).resolve().parent
LOCK = HERE / "kbza-cygwin.lock.json"
SCHEMA = "glpi-cygwin-runtime-lock/1"
SIGNER = "56405CF6FCC81574682A5D561A698DE9E2E56300"
MAX_FILES = 40000
MAX_BYTES = 3 * 1024**3
MAX_FILE_BYTES = 512 * 1024**2
RESERVED = {"CON", "PRN", "AUX", "NUL", *("COM" + str(n) for n in range(1, 10)), *("LPT" + str(n) for n in range(1, 10))}
ROLES = {"bin/python3.12.exe": "python", "bin/cygwin1.dll": "cygwin", "bin/git.exe": "git", "bin/cygpath.exe": "cygpath",
         "bin/id.exe": "id", "bin/chmod.exe": "chmod",
         "usr/share/doc/Cygwin/COPYING": "license", "usr/share/glpi-runtime/SOURCES.txt": "source-offer"}
PATH_RENAMES = {"usr/share/doc/grep/readme": "usr/share/doc/grep/readme-lowercase.txt",
                "usr/share/man/man1/:.1.gz": "usr/share/man/man1/colon-builtin.1.gz"}
PACKAGE_RENAMES = {"libssl1.1": {"etc/defaults/etc/pki/tls/openssl.cnf": "usr/share/glpi-runtime/original-defaults/libssl1.1/openssl.cnf"}}


def canonical(value):
    return (json.dumps(value, ensure_ascii=False, sort_keys=True, separators=(",", ":")) + "\n").encode("utf-8")


def digest(path, algorithm="sha256"):
    with Path(path).open("rb") as source:
        return hashlib.file_digest(source, algorithm).hexdigest()


def relative(name):
    if not isinstance(name, str) or not name or name.startswith("/") or any(c in name for c in '\\:"?*<>|') or any(ord(c) < 32 for c in name):
        raise ValueError("Invalid runtime path")
    parts = name.split("/")
    if any(part in ("", ".", "..") or part.endswith((" ", ".")) or part.split(".", 1)[0].upper() in RESERVED for part in parts):
        raise ValueError("Invalid Windows runtime path: " + name)
    return name


def layout(name, package=""):
    """The two implicit Cygwin mounts, applied before materializing files."""
    name = name.removeprefix("./").rstrip("/")
    name = PACKAGE_RENAMES.get(package, {}).get(name, name)
    name = relative(PATH_RENAMES.get(name, name))
    for source, target in (("usr/bin", "bin"), ("usr/lib", "lib")):
        if name == source or name.startswith(source + "/"):
            return target + name[len(source):]
    # The official grep package contains README and readme together. Keep both
    # unmodified texts under distinct Windows names, with the mapping recorded.
    return PATH_RENAMES.get(name, name)


def no_links(path):
    path = Path(path).absolute()
    for item in (path, *path.parents):
        if item.is_symlink() or bool(getattr(item, "is_junction", lambda: False)()):
            raise ValueError("Linked input or output is not allowed")
    return path


def load_lock(path=LOCK):
    value = json.loads(no_links(path).read_text(encoding="utf-8"))
    if value.get("schema") != SCHEMA or value.get("signer") != SIGNER or value.get("roots") != ["python312", "git"]:
        raise ValueError("Unexpected Cygwin lock provenance")
    if not re.fullmatch(r"[0-9a-f]{64}", value.get("runtimeManifestSha256", "")) or value["runtimeManifestSha256"] == "0" * 64:
        raise ValueError("The reviewed runtime manifest SHA256 must be pinned before building")
    packages, archives = value.get("packages", {}), value.get("archives", {})
    if not 3 <= len(packages) <= 150 or not 3 <= len(archives) <= 250:
        raise ValueError("Invalid package closure")
    for path, row in archives.items():
        relative(path)
        if row.get("path") != path or not isinstance(row.get("bytes"), int) or not 0 < row["bytes"] <= MAX_FILE_BYTES:
            raise ValueError("Invalid archive path or size")
        if not re.fullmatch(r"[0-9a-f]{64}", row.get("sha256", "")) or not re.fullmatch(r"[0-9a-f]{128}", row.get("sha512", "")):
            raise ValueError("Archive lacks verified SHA256/SHA512")
    offered = set(packages) | set(value.get("aliases", {})) | {"_windows"}
    for row in packages.values():
        if row.get("install") not in archives or row.get("source") not in archives or not set(row.get("dependencies", [])).issubset(offered):
            raise ValueError("The official package dependency/source closure is incomplete")
    if not all(name in packages for name in value.get("aliases", {}).values()):
        raise ValueError("A virtual dependency has no pinned provider")
    return value


def verify_archive(path, row):
    path = no_links(path)
    if not path.is_file() or path.stat().st_size != row["bytes"] or digest(path) != row["sha256"] or digest(path, "sha512") != row["sha512"]:
        raise ValueError("Pinned archive mismatch: " + row["path"])
    return path


def archive_input(cache, row, mirrors, download):
    target = no_links(cache / row["path"])
    if target.is_file():
        return verify_archive(target, row)
    if not download:
        raise ValueError("Missing pinned archive: " + row["path"] + "; provide the cache or explicitly use --download")
    target.parent.mkdir(parents=True, exist_ok=True)
    for mirror in mirrors:
        if not mirror.startswith("https://"):
            raise ValueError("Only HTTPS mirrors are allowed")
        with tempfile.NamedTemporaryFile(dir=target.parent, delete=False) as handle:
            temporary = Path(handle.name)
        try:
            request = urllib.request.Request(mirror.rstrip("/") + "/" + row["path"], headers={"User-Agent": "GLPI-Pilot-Cygwin-pack/1"})
            with urllib.request.urlopen(request, timeout=40) as response, temporary.open("wb") as output:
                if not response.url.startswith("https://"):
                    raise ValueError("Insecure package redirect")
                written = 0
                for block in iter(lambda: response.read(1024**2), b""):
                    written += len(block)
                    if written > row["bytes"]:
                        raise ValueError("Archive exceeds its pinned size")
                    output.write(block)
            verify_archive(temporary, row)
            temporary.replace(target)
            return target
        except (OSError, ValueError):
            if mirror == mirrors[-1]:
                raise
        finally:
            temporary.unlink(missing_ok=True)
    raise ValueError("No package mirror configured")


def archive_inputs(lock, cache, download=False, *, workers=4, progress=None):
    """Verify independent inputs concurrently; extraction still starts only after all succeed."""
    if type(workers) is not int or not 1 <= workers <= 4:
        raise ValueError("Archive workers must be between 1 and 4")
    inputs = {}
    rows = lock["archives"]
    with ThreadPoolExecutor(max_workers=workers, thread_name_prefix="cygwin-archive") as executor:
        futures = {executor.submit(archive_input, cache, row, lock["mirrors"], download): (path, row)
                   for path, row in rows.items()}
        try:
            for future in as_completed(futures):
                path, row = futures[future]
                inputs[path] = future.result()
                if progress is not None:
                    progress({"schema": "glpi-cygwin-archive-progress/1", "state": "verified", "completed": len(inputs),
                              "total": len(rows), "path": path, "bytes": row["bytes"]})
        except BaseException:
            for future in futures:
                future.cancel()
            raise
    return inputs


@contextmanager
def archive_reader(path):
    if path.name.endswith(".zst"):
        try:
            import zstandard
        except ImportError as error:
            raise ValueError("Build dependency missing: zstandard 0.25.0 (build host only, never shipped as Python code)") from error
        with path.open("rb") as compressed, zstandard.ZstdDecompressor().stream_reader(compressed) as expanded, tarfile.open(fileobj=expanded, mode="r|") as archive:
            yield archive
    else:
        with tarfile.open(path, mode="r|*") as archive:
            yield archive


class RuntimeTree:
    def __init__(self, root):
        self.root = root
        self.files = {}
        self.folded = {}
        self.directories = set()
        self.links = {}
        self.bytes = 0
        self.materialized = []

    def reserve(self, name):
        relative(name)
        other = self.folded.get(name.casefold())
        if other is not None and other != name:
            raise ValueError("Windows case collision: " + other + " / " + name)
        self.folded[name.casefold()] = name

    def directory(self, name):
        parents = [item.as_posix() for item in reversed(PurePosixPath(name).parents) if item.as_posix() != "."]
        for item in [*parents, name]:
            self.reserve(item)
            if item in self.files or item in self.links:
                raise ValueError("Runtime directory collision: " + item)
            self.directories.add(item)
        (self.root / name).mkdir(parents=True, exist_ok=True)

    def put(self, name, data, mode=0o644):
        self.reserve(name)
        if name in self.links or name in self.directories:
            raise ValueError("Runtime file/link/directory collision: " + name)
        if len(data) > MAX_FILE_BYTES:
            raise ValueError("Runtime member exceeds its bound")
        sha = hashlib.sha256(data).hexdigest()
        if name in self.files:
            if self.files[name] != sha:
                raise ValueError("Conflicting package members: " + name)
            return
        self.bytes += len(data)
        if self.bytes > MAX_BYTES or len(self.files) >= MAX_FILES:
            raise ValueError("Runtime exceeds its size/file bound")
        target = self.root / name
        parent = PurePosixPath(name).parent.as_posix()
        if parent != ".":
            self.directory(parent)
        else:
            self.root.mkdir(parents=True, exist_ok=True)
        with target.open("xb") as output:
            output.write(data)
        target.chmod(0o755 if mode & 0o111 else 0o644)
        self.files[name] = sha

    def extract(self, path, package=""):
        with archive_reader(path) as archive:
            for member in archive:
                name = layout(member.name, package)
                self.reserve(name)
                if member.isdir():
                    self.directory(name)
                elif member.isfile():
                    if member.size > MAX_FILE_BYTES:
                        raise ValueError("Oversize runtime member")
                    with archive.extractfile(member) as source:
                        data = source.read(MAX_FILE_BYTES + 1)
                    if len(data) != member.size:
                        raise ValueError("Truncated runtime archive")
                    self.put(name, data, member.mode)
                elif member.issym() or member.islnk():
                    # A leading / in a POSIX symlink names the private virtual
                    # Cygwin root. It never names a file on the build host.
                    raw = member.linkname
                    if "\\" in raw or ":" in raw:
                        raise ValueError("External runtime link")
                    target = raw.lstrip("/") if raw.startswith("/") or member.islnk() else posixpath.join(posixpath.dirname(member.name), raw)
                    target = layout(posixpath.normpath(target), package)
                    if name in self.files or name in self.directories or name in self.links and self.links[name] != target:
                        raise ValueError("Runtime link collision: " + name)
                    self.links[name] = target
                else:
                    raise ValueError("Special device/socket member refused: " + name)

    def materialize(self):
        pending = dict(self.links)
        # No symlink or hardlink is ever created. Only verified regular bytes
        # from this tree can supply a link target.
        self.links.clear()
        for _ in range(32):
            progressed = False
            for name, target in list(pending.items()):
                resolved = target if target in self.files or target in self.directories else target + ".exe"
                if resolved in self.files:
                    source = self.root / resolved
                    self.put(name, source.read_bytes(), source.stat().st_mode)
                elif resolved in self.directories:
                    # Wait for links inside the source directory to resolve.
                    if any(item.startswith(resolved + "/") for item in pending):
                        continue
                    descendants = [item for item in self.files if item.startswith(resolved + "/")]
                    for item in descendants:
                        source = self.root / item
                        self.put(name + item[len(resolved):], source.read_bytes(), source.stat().st_mode)
                    self.directory(name)
                else:
                    continue
                self.materialized.append({"path": name, "target": target})
                del pending[name]
                progressed = True
            if not pending:
                return
            if not progressed:
                break
        raise ValueError("Unresolved, cyclic or external package links: " + json.dumps(pending, ensure_ascii=False)[:5000])


def build(output, cache, download=False, *, archive_workers=4, progress=None):
    lock = load_lock()
    output, cache = no_links(output), no_links(cache)
    if output.exists():
        raise ValueError("Runtime output must be a new directory")
    inputs = archive_inputs(lock, cache, download, workers=archive_workers, progress=progress)
    output.parent.mkdir(parents=True, exist_ok=True)
    temporary = Path(tempfile.mkdtemp(prefix="cygwin-verified-", dir=output.parent))
    try:
        tree = RuntimeTree(temporary / "cygwin")
        for name, row in sorted(lock["packages"].items()):
            tree.extract(inputs[row["install"]], name)
        tree.materialize()
        for path in sorted({row["source"] for row in lock["packages"].values()}):
            tree.put("usr/share/glpi-runtime/sources/" + path, inputs[path].read_bytes())
        # The expected hash belongs outside the files it authenticates.
        tree.put("usr/share/glpi-runtime/packages.json", canonical({key: value for key, value in lock.items() if key != "runtimeManifestSha256"}))
        tree.put("usr/share/glpi-runtime/materialized-links.json", canonical(tree.materialized))
        tree.put("usr/share/glpi-runtime/renamed-documentation.json", canonical({"paths": PATH_RENAMES, "packages": PACKAGE_RENAMES}))
        tree.put("usr/share/glpi-runtime/SOURCES.txt", (
            "Private Cygwin runtime for GLPI Pilot. All binary packages are unmodified upstream bytes.\n"
            "Package symlinks/hardlinks are materialized only from verified internal file contents.\n"
            "The exact corresponding source archives for EVERY included package are provided in\n"
            "usr/share/glpi-runtime/sources/ alongside their version, SHA256 and SHA512 in packages.json.\n"
            "Preserve these sources and package licence texts when conveying this runtime.\n"
            "Distribution terms: https://cygwin.com/licensing.html\n"
            "Cygwin DLL: LGPL-3.0-or-later with its published linking exception.\n"
            "Other packages retain their own licences, as included in their documentation/sources.\n"
            "No package installation script was executed; no service, registry entry, account,\n"
            "machine-wide setting or CA trust configuration was installed.\n"
            "This bundle is for offline KBZA; network/TLS Git operations are not qualified.\n"
            "The separate Windows primitives/journal/ACL tests remain mandatory.\n"
        ).encode("utf-8"))
        missing = set(ROLES) - set(tree.files)
        if missing:
            raise ValueError("Required runtime files missing: " + ", ".join(sorted(missing)))
        for name in tree.files:
            if name.endswith((".db", ".sqlite", ".sqlite3", ".gguf")):
                raise ValueError("Data/model file refused in runtime: " + name)
        manifest = {"schema": 1, "files": [{"path": name, "sha256": tree.files[name], **({"role": ROLES[name]} if name in ROLES else {})} for name in sorted(tree.files)]}
        manifest_data = canonical(manifest)
        if hashlib.sha256(manifest_data).hexdigest() != lock["runtimeManifestSha256"]:
            raise ValueError("The constructed runtime differs from the independently reviewed inventory; it cannot approve its own manifest")
        (temporary / "qualification-manifest.json").write_bytes(manifest_data)
        (temporary / "runtime.json").write_bytes(canonical({"schema": "glpi-kbza-runtime/1", "pathStyle": "cygwin", "python": "cygwin/bin/python3.12.exe", "cygpath": "cygwin/bin/cygpath.exe",
                                                            "inventorySha256": hashlib.sha256(manifest_data).hexdigest()}))
        temporary.rename(output)
        return {"schema": "glpi-cygwin-runtime-build/1", "packages": len(lock["packages"]), "files": len(tree.files), "bytes": tree.bytes,
                "manifestSha256": hashlib.sha256(manifest_data).hexdigest(), "windowsQualified": False, "boundedKbzaSearch": False,
                "containsUserData": False, "containsChatWeights": False}
    finally:
        if temporary.exists():
            shutil.rmtree(temporary)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--cache", type=Path, required=True)
    parser.add_argument("--download", action="store_true", help="explicitly fetch missing hash-pinned archives")
    parser.add_argument("--download-workers", type=int, choices=range(1, 5), default=4, help="independent archive downloads/verifications in parallel (default: 4, maximum: 4)")
    args = parser.parse_args()
    def progress(value):
        print(json.dumps(value, ensure_ascii=False, separators=(",", ":")), file=sys.stderr, flush=True)
    print(json.dumps(build(args.output, args.cache, args.download, archive_workers=args.download_workers, progress=progress), indent=2))


if __name__ == "__main__":
    main()
