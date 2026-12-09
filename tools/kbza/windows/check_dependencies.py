#!/usr/bin/env python3
"""Check the reviewed private runtime's dependency closure on real Cygwin.

The expected manifest hash must come from the build's reviewed lock. This gate
does not approve an inventory generated on the runner and does not inspect user
data. Its JSON result contains only package counts, DLL basenames and states.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import signal
import subprocess
import sys
import threading
import time

SCHEMA = "glpi-kbza-dependencies/1"
SHA256 = re.compile(r"[0-9a-f]{64}\Z")
SHA512 = re.compile(r"[0-9a-f]{128}\Z")
DLL_NAME = re.compile(r"[A-Za-z0-9_.+\-]+\.dll\Z", re.IGNORECASE)
SIGNER = "56405CF6FCC81574682A5D561A698DE9E2E56300"
MAX_OUTPUT = 32 * 1024**2


def digest(path, algorithm="sha256"):
    with path.open("rb") as source:
        return hashlib.file_digest(source, algorithm).hexdigest()


def relative(value):
    if not isinstance(value, str) or not value or value.startswith("/") or "\\" in value or ":" in value or any(part in ("", ".", "..") for part in value.split("/")):
        raise ValueError("invalid_relative_dependency_path")
    return value


def checked(root, name):
    path = root / relative(name)
    current = path
    while current != root:
        if current.is_symlink():
            raise ValueError("linked_runtime_dependency")
        current = current.parent
    if not path.is_file():
        raise ValueError("runtime_dependency_file_absent")
    return path


def inventory(path, expected, root):
    if not SHA256.fullmatch(expected) or expected == "0" * 64 or path.stat().st_size > 4 * 1024**2 or digest(path) != expected:
        raise ValueError("unreviewed_runtime_inventory")
    value = json.loads(path.read_text(encoding="utf-8"))
    if value.get("schema") != 1 or not 6 <= len(value.get("files", [])) <= 50000:
        raise ValueError("invalid_runtime_inventory")
    files, folded, roles = {}, set(), {}
    for row in value["files"]:
        name = relative(row.get("path"))
        if name.casefold() in folded or not SHA256.fullmatch(row.get("sha256", "")):
            raise ValueError("ambiguous_runtime_inventory")
        folded.add(name.casefold())
        if digest(checked(root, name)) != row["sha256"]:
            raise ValueError("runtime_file_hash_mismatch")
        files[name] = row["sha256"]
        if row.get("role"):
            if row["role"] in roles:
                raise ValueError("duplicate_runtime_role")
            roles[row["role"]] = name
    if not {"python", "cygwin", "git", "cygpath", "id", "chmod"}.issubset(roles):
        raise ValueError("missing_required_runtime_role")
    if not os.path.samefile(checked(root, roles["python"]), sys.executable):
        raise ValueError("unreviewed_python_interpreter")
    return files, roles


def packages(root, files):
    name = "usr/share/glpi-runtime/packages.json"
    if name not in files:
        raise ValueError("package_lock_not_in_reviewed_inventory")
    lock = json.loads(checked(root, name).read_text(encoding="utf-8"))
    rows, archives, aliases = lock.get("packages", {}), lock.get("archives", {}), lock.get("aliases", {})
    if lock.get("schema") != "glpi-cygwin-runtime-lock/1" or lock.get("signer") != SIGNER or lock.get("roots") != ["python312", "git"] or len(rows) != 88:
        raise ValueError("unexpected_package_lock")
    if not all(provider in rows for provider in aliases.values()):
        raise ValueError("virtual_dependency_without_provider")
    available = set(rows) | set(aliases) | {"_windows"}
    sources = set()
    for row in rows.values():
        if not row.get("version") or not set(row.get("dependencies", [])).issubset(available):
            raise ValueError("package_dependency_closure_incomplete")
        for key in ("install", "source"):
            path = relative(row.get(key))
            archive = archives.get(path, {})
            if archive.get("path") != path or not isinstance(archive.get("bytes"), int) or not SHA256.fullmatch(archive.get("sha256", "")) or not SHA512.fullmatch(archive.get("sha512", "")):
                raise ValueError("package_archive_pin_missing")
        sources.add(row["source"])
    if len(sources) != 70:
        raise ValueError("corresponding_source_set_changed")
    for path in sources:
        name = "usr/share/glpi-runtime/sources/" + path
        expected = archives[path]
        if name not in files or files[name] != expected["sha256"]:
            raise ValueError("corresponding_source_not_in_inventory")
        source = checked(root, name)
        if source.stat().st_size != expected["bytes"] or digest(source, "sha512") != expected["sha512"]:
            raise ValueError("corresponding_source_hash_mismatch")
    return len(rows), len(sources)


def kill(process):
    if process.poll() is None:
        try:
            os.killpg(process.pid, signal.SIGKILL)
        except ProcessLookupError:
            pass
        except OSError:
            # Keep the direct child bounded even when group signalling is
            # unavailable; the qualification wrapper owns the outer job too.
            try:
                process.kill()
            except ProcessLookupError:
                pass


def run(command, environment, remaining):
    if remaining <= 0:
        raise TimeoutError("dependency_check_deadline")
    process = subprocess.Popen(command, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                               env=environment, start_new_session=True)
    timer = threading.Timer(min(12, remaining), lambda: kill(process))
    timer.daemon = True
    timer.start()
    output = bytearray()
    try:
        while block := process.stdout.read(65536):
            output.extend(block)
            if len(output) > MAX_OUTPUT:
                raise ValueError("dependency_tool_output_too_large")
        process.wait(timeout=2)
        if process.returncode != 0:
            raise ValueError("pinned_dependency_tool_failed")
        return output.decode("utf-8", errors="replace")
    finally:
        timer.cancel()
        kill(process)
        try:
            process.wait(timeout=2)
        finally:
            process.stdout.close()


def imports(root, files, system32, environment, until):
    objdump = "bin/objdump.exe"
    if objdump not in files:
        raise ValueError("pinned_objdump_missing")
    folded = {name.casefold(): name for name in files}
    seen, system, bundled = set(), set(), set()
    for name, sha in files.items():
        if not name.lower().endswith((".exe", ".dll")) or sha in seen:
            continue
        seen.add(sha)
        binary = checked(root, name)
        output = run([str(root / objdump), "-p", str(binary)], environment, until - time.monotonic())
        if "file format pei-x86-64" not in output:
            raise ValueError("unexpected_pe_architecture")
        for imported in re.findall(r"DLL Name:\s*(\S+)", output):
            if not DLL_NAME.fullmatch(imported):
                raise ValueError("invalid_imported_dll_name")
            local = binary.parent / imported
            local_name = local.relative_to(root).as_posix()
            candidates = [local_name, "bin/" + imported]
            resolved = next((folded[item.casefold()] for item in candidates if item.casefold() in folded), None)
            # A new file in the binary's directory would precede bin/System32
            # in normal DLL loading. It must not be silently ignored here.
            if local.is_file() and local_name.casefold() not in folded:
                raise ValueError("unlisted_local_dll_shadow")
            if resolved is not None:
                bundled.add(imported.casefold())
            elif (system32 / imported).is_file():
                system.add(imported.casefold())
            else:
                raise ValueError("imported_dll_missing_" + imported.casefold())
    return len(seen), sorted(bundled), sorted(system)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--runtime-root", required=True)
    parser.add_argument("--manifest", required=True)
    parser.add_argument("--manifest-sha256", required=True)
    parser.add_argument("--system32", required=True, help="POSIX conversion of the actual Windows System folder, supplied by the Windows host")
    parser.add_argument("--seconds", type=int, default=300)
    args = parser.parse_args()
    report = {"schema": SCHEMA, "platform": sys.platform, "manifestSha256": args.manifest_sha256,
              "dependenciesClosed": False, "checks": {}, "boundedKbzaSearch": False}
    try:
        if not sys.platform.startswith("cygwin"):
            raise ValueError("real_cygwin_runtime_required")
        if not 30 <= args.seconds <= 600:
            raise ValueError("invalid_dependency_check_deadline")
        until = time.monotonic() + args.seconds
        root, system32 = Path(args.runtime_root), Path(args.system32)
        if not root.is_absolute() or root.is_symlink() or not system32.is_absolute() or not system32.is_dir() or system32.name.casefold() != "system32":
            raise ValueError("invalid_runtime_or_system_root")
        files, roles = inventory(Path(args.manifest), args.manifest_sha256, root)
        report["files"] = len(files)
        report["checks"]["reviewedInventory"] = True
        count, sources = packages(root, files)
        report.update(packages=count, sourceArchives=sources)
        report["checks"]["packageAndSourceClosure"] = True
        # Import the actual Cygwin extension modules, including their DLLs.
        import bz2, ctypes, fcntl, lzma, sqlite3, ssl  # noqa: F401
        with sqlite3.connect(":memory:") as database:
            database.execute("CREATE VIRTUAL TABLE original USING fts5(text)")
        report["checks"]["pythonExtensionsAndFts5"] = True
        environment = {"PATH": str(root / "bin") + ":" + str(system32), "LANG": "C.UTF-8", "LC_ALL": "C",
                       "GIT_CONFIG_NOSYSTEM": "1", "GIT_CONFIG_GLOBAL": "/dev/null", "GIT_TERMINAL_PROMPT": "0", "GIT_NO_LAZY_FETCH": "1"}
        for key in ("SYSTEMROOT", "SystemRoot", "WINDIR"):
            if key in os.environ:
                environment[key] = os.environ[key]
        version = run([str(root / roles["git"]), "--version"], environment, until - time.monotonic()).strip()
        if version != "git version 2.51.0":
            raise ValueError("unexpected_pinned_git_version")
        report["checks"]["pinnedGitExecuted"] = True
        count, bundled, system = imports(root, files, system32, environment, until)
        report.update(distinctPeContents=count, bundledDlls=bundled, systemDlls=system)
        report["checks"]["restrictedPeImports"] = True
        report["dependenciesClosed"] = True
        print(json.dumps(report, sort_keys=True))
        return 0
    except Exception as error:
        code = str(error) if isinstance(error, (ValueError, TimeoutError)) else type(error).__name__
        report["error"] = code if re.fullmatch(r"[A-Za-z0-9_.+\-]{1,180}", code) else type(error).__name__
        print(json.dumps(report, sort_keys=True))
        return 3


if __name__ == "__main__":
    raise SystemExit(main())
