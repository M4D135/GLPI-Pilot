#!/usr/bin/env python3
"""Qualify a pinned private Cygwin runtime without importing or modifying KBZA.

Run with the bundled Cygwin Python, -I -B. Each resource-limit experiment is a
disposable process. JSON describes observed primitives, not a KBZA qualification.
No package download, network request, registry change or machine installation.
"""
import argparse
from contextlib import closing
import errno
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import signal
import stat
import subprocess
import sys
import tempfile
import time

MIB = 1024 * 1024
HEADROOM = 64 * MIB
MAX_BASELINE = 512 * MIB
HERE = Path(__file__).resolve()


def emit(value):
    print(json.dumps(value, ensure_ascii=True, separators=(",", ":")), flush=True)


def digest(path):
    result = hashlib.sha256()
    with open(path, "rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            result.update(block)
    return result.hexdigest()


def posix_path(raw):
    if not raw.startswith("/") or "\\" in raw or "\0" in raw:
        raise ValueError("a_canonical_absolute_posix_path_is_required")
    value = Path(raw)
    if ".." in value.parts or str(value) != raw.rstrip("/") and raw != "/":
        raise ValueError("a_canonical_absolute_posix_path_is_required")
    return value


def child_env():
    # Same PATH constraint as the pinned journal worker. Git must belong to it.
    return {"PATH": "/usr/bin:/bin", "LC_ALL": "C", "PYTHONDONTWRITEBYTECODE": "1",
            "GIT_CONFIG_NOSYSTEM": "1", "GIT_CONFIG_GLOBAL": "/dev/null", "GIT_CONFIG_SYSTEM": "/dev/null"}


def stop_tree(proc):
    if proc.poll() is not None:
        return
    try:
        os.killpg(proc.pid, signal.SIGKILL)
    except (OSError, AttributeError):
        proc.kill()
    proc.wait(timeout=3)


def run_child(mode, *arguments, timeout=12, pass_fds=()):
    start = time.monotonic()
    proc = subprocess.Popen([sys.executable, "-I", "-B", str(HERE), "--child", mode, *map(str, arguments)],
                            stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                            env=child_env(), start_new_session=True, pass_fds=pass_fds)
    try:
        stdout, _ = proc.communicate(timeout=timeout)
        if len(stdout) > 32768:
            return {"ok": False, "reason": "child_output_exceeds_limit"}
        if mode == "timer":
            return {"ok": proc.returncode == -signal.SIGALRM and time.monotonic() - start < 4,
                    "returnCode": proc.returncode, "elapsedMs": round((time.monotonic() - start) * 1000)}
        try:
            value = json.loads(stdout)
        except (ValueError, UnicodeError):
            return {"ok": False, "reason": "child_result_unavailable", "returnCode": proc.returncode}
        if not isinstance(value, dict):
            return {"ok": False, "reason": "invalid_child_result"}
        if proc.returncode != 0:
            value["ok"] = False
        return value
    except subprocess.TimeoutExpired:
        return {"ok": False, "reason": "child_deadline_exceeded"}
    finally:
        stop_tree(proc)


def vsize():
    pages = int(Path("/proc/self/statm").read_text(encoding="ascii").split()[0])
    page_size = os.sysconf("SC_PAGE_SIZE")
    if pages <= 0 or page_size <= 0:
        raise ValueError("invalid_proc_statm")
    return pages * page_size


def limited_experiment(kind):
    import resource
    import mmap
    baseline = vsize()
    old = resource.getrlimit(resource.RLIMIT_AS)
    if baseline > MAX_BASELINE:
        return {"ok": False, "reason": "virtual_baseline_too_large_for_safe_probe", "baselineVirtualBytes": baseline}
    ceiling = baseline + HEADROOM
    if old[0] != resource.RLIM_INFINITY:
        ceiling = min(ceiling, old[0])
    if ceiling - baseline < 32 * MIB:
        return {"ok": False, "reason": "preexisting_limit_leaves_insufficient_headroom"}
    result = {"ok": False, "baselineVirtualBytes": baseline, "requestedSoftLimitBytes": ceiling,
              "budgetGrowthBytes": ceiling - baseline, "experiment": kind}
    blocks = []
    region = None
    try:
        # Match the journal contract: only lower the soft limit; preserve hard.
        resource.setrlimit(resource.RLIMIT_AS, (ceiling, old[1]))
        observed = resource.getrlimit(resource.RLIMIT_AS)
        result["limitRoundTrip"] = observed == (ceiling, old[1])
        if not result["limitRoundTrip"]:
            result["reason"] = "getrlimit_disagrees_with_requested_limit"
            return result
        if kind == "committed":
            allocated = 0
            while allocated <= HEADROOM + 8 * MIB:
                try:
                    block = bytearray(4 * MIB)
                    # Explicitly fault every page; successful reservation alone
                    # does not prove a committed-memory allocation was admitted.
                    for at in range(0, len(block), 4096):
                        block[at] = 1
                    blocks.append(block)
                    allocated += len(block)
                except (MemoryError, OSError):
                    result["ok"] = allocated <= ceiling - baseline + 4 * MIB
                    result["allocationRefused"] = True
                    break
            result["touchedAllocationBytes"] = allocated
            if not result["ok"]:
                result["reason"] = "additional_committed_allocation_not_bounded_as_requested"
        elif kind == "virtual":
            try:
                # The advertised KBZA measure is ADDITIONAL VIRTUAL SPACE.
                # A Windows Job Object commit cap alone cannot attest it.
                region = mmap.mmap(-1, HEADROOM + 8 * MIB,
                                   flags=mmap.MAP_PRIVATE | mmap.MAP_ANONYMOUS, prot=0)
                result["reason"] = "uncommitted_virtual_reservation_exceeded_budget"
            except OSError as error:
                import errno
                result["ok"] = error.errno == errno.ENOMEM
                result["reservationRefused"] = result["ok"]
                if not result["ok"]:
                    result["reason"] = "virtual_probe_failed_without_enomem"
            except MemoryError:
                result["ok"] = True
                result["reservationRefused"] = True
        else:
            raise ValueError("unknown_memory_experiment")
    except (OSError, ValueError, AttributeError) as error:
        result["reason"] = type(error).__name__
    finally:
        if region is not None:
            region.close()
        blocks.clear()
        try:
            resource.setrlimit(resource.RLIMIT_AS, old)
            result["restoredOriginalLimits"] = resource.getrlimit(resource.RLIMIT_AS) == old
        except (OSError, ValueError):
            result["restoredOriginalLimits"] = False
        result["ok"] = bool(result["ok"] and result["restoredOriginalLimits"])
    return result


def inherited_limits():
    import resource
    old = resource.getrlimit(resource.RLIMIT_AS)
    baseline = vsize()
    if baseline > MAX_BASELINE:
        return {"ok": False, "reason": "virtual_baseline_too_large_for_safe_probe"}
    ceiling = baseline + 128 * MIB
    if old[0] != resource.RLIM_INFINITY:
        ceiling = min(old[0], ceiling)
    if ceiling - baseline < 64 * MIB:
        return {"ok": False, "reason": "insufficient_headroom_for_fork_exec"}
    read_fd, write_fd = os.pipe()
    pid = None
    try:
        resource.setrlimit(resource.RLIMIT_AS, (ceiling, old[1]))
        expected = list(resource.getrlimit(resource.RLIMIT_AS))
        pid = os.fork()
        if pid == 0:
            try:
                os.close(read_fd)
                os.set_inheritable(write_fd, True)
                os.write(write_fd, (json.dumps({"fork": list(resource.getrlimit(resource.RLIMIT_AS))}) + "\n").encode())
                os.execve(sys.executable, [sys.executable, "-I", "-B", str(HERE), "--child", "exec-limit", str(write_fd)], child_env())
            except BaseException:
                os._exit(51)
        os.close(write_fd)
        write_fd = -1
        _, status = os.waitpid(pid, 0)
        payload = os.read(read_fd, 8192)
        frames = [json.loads(line) for line in payload.splitlines()]
        good = os.waitstatus_to_exitcode(status) == 0 and len(frames) == 2 and frames[0].get("fork") == expected and frames[1].get("exec") == expected
        return {"ok": good, "forkAndExecInheritedSoftAndHard": good, "softLimitBytes": expected[0]}
    finally:
        os.close(read_fd)
        if write_fd >= 0:
            os.close(write_fd)
        resource.setrlimit(resource.RLIMIT_AS, old)


def check_private_path(path, progress=lambda phase: None):
    uid = os.getuid()
    progress("open-root")
    fd = os.open("/", os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
    try:
        for part in ("", *path.parts[1:]):
            if part:
                progress("open-ancestor-relative")
                next_fd = os.open(part, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW, dir_fd=fd)
                os.close(fd)
                fd = next_fd
            progress("ancestor-permissions")
            info = os.fstat(fd)
            trusted_sticky = info.st_uid == 0 and bool(info.st_mode & stat.S_ISVTX)
            if info.st_uid not in (0, uid) or info.st_mode & 0o022 and not trusted_sticky:
                raise ValueError("unsafe_posix_ancestor_owner_or_permissions")
        progress("private-directory-permissions")
        info = os.fstat(fd)
        if info.st_uid != uid or stat.S_IMODE(info.st_mode) != 0o700:
            raise ValueError("data_root_must_be_owned_by_current_uid_and_mode_0700")
    finally:
        os.close(fd)


def failure_receipt(error, phase):
    # Numeric OS/SQLite/process error codes identify the failing primitive
    # without exposing exception strings, private paths or account names.
    result = {"ok": False, "phase": phase, "reason": type(error).__name__}
    for attribute in ("errno", "winerror", "sqlite_errorcode", "returncode"):
        value = getattr(error, attribute, None)
        if isinstance(value, int):
            result[attribute] = value
    if "errno" in result:
        result["errnoName"] = errno.errorcode.get(result["errno"], "UNKNOWN")
    return result


def private_file_facts(info):
    """Only public permission facts, never a path, UID/SID or file content."""
    return {"regular": stat.S_ISREG(info.st_mode), "mode": format(stat.S_IMODE(info.st_mode), "04o"),
            "ownerMatches": info.st_uid == os.getuid(), "links": info.st_nlink}


def sqlite_creation_probe(root):
    """Observe rollback-file creation; do not change SQLite's default VFS.

    The private journal's actual guard remains authoritative. These synthetic
    transactions compare the inherited mask, 077 and an explicit Unix VFS.
    """
    import sqlite3
    inherited = os.umask(0o077)
    folder = None
    result = {"diagnosticOnly": True, "inheritedUmask": format(inherited, "04o"), "cases": []}
    try:
        if sys.platform == "cygwin":
            import ctypes
            class VfsHead(ctypes.Structure):
                _fields_ = [("version", ctypes.c_int), ("fileSize", ctypes.c_int), ("pathLimit", ctypes.c_int),
                            ("next", ctypes.c_void_p), ("name", ctypes.c_char_p)]
            library = ctypes.CDLL("/bin/cygsqlite3-0.dll")
            find = library.sqlite3_vfs_find
            find.argtypes = [ctypes.c_char_p]
            find.restype = ctypes.POINTER(VfsHead)
            default = find(None)
            result["defaultVfs"] = default.contents.name.decode("ascii") if default else "unavailable"
            result["unixVfsRegistered"] = bool(find(b"unix"))
        else:
            result["defaultVfs"] = "not-inspected-on-this-platform"
        folder = Path(tempfile.mkdtemp(prefix=".glpi-kbza-sqlite-", dir=root))
        for label, mask, vfs in (("default-inherited", inherited, None), ("default-077", 0o077, None),
                                 ("unix-inherited", inherited, "unix"), ("unix-077", 0o077, "unix")):
            item = {"case": label, "umask": format(mask, "04o"), "vfs": vfs or "default"}
            result["cases"].append(item)
            os.umask(mask)
            phase = "create-database-0600"
            try:
                database = folder / (label + ".sqlite3")
                descriptor = os.open(database, os.O_RDWR | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
                os.close(descriptor)
                phase = "open-transaction"
                uri = database.as_uri() + "?mode=rw" + ("&vfs=" + vfs if vfs else "")
                with closing(sqlite3.connect(uri, uri=True, isolation_level=None)) as connection:
                    connection.execute("PRAGMA trusted_schema=OFF")
                    connection.execute("PRAGMA temp_store=MEMORY")
                    connection.execute("PRAGMA synchronous=FULL")
                    connection.execute("PRAGMA journal_mode=DELETE")
                    connection.execute("BEGIN IMMEDIATE")
                    connection.execute("CREATE TABLE synthetic(value TEXT)")
                    connection.execute("INSERT INTO synthetic VALUES ('synthetic permission check')")
                    phase = "inspect-uncommitted-files"
                    item["database"] = private_file_facts(os.stat(database, follow_symlinks=False))
                    item["rollback"] = private_file_facts(os.stat(str(database) + "-journal", follow_symlinks=False))
                    connection.rollback()
                item["observed"] = True
            except Exception as error:
                item.update(failure_receipt(error, phase))
    except Exception as error:
        result.update(failure_receipt(error, "sqlite-vfs-diagnostic"))
    finally:
        os.umask(inherited)
        if folder is not None:
            try:
                shutil.rmtree(folder)
                result["cleanup"] = {"ok": True}
            except Exception as error:
                result["cleanup"] = failure_receipt(error, "sqlite-diagnostic-cleanup")
    return result


def storage_probe(root, git):
    phase = "imports"
    old_umask = None
    folder = None
    result = {"ok": False}
    def mark(value):
        nonlocal phase
        phase = value
    try:
        import fcntl
        import sqlite3
        mark("data-root-guard")
        check_private_path(root, lambda step: mark("data-root." + step))
        mark("private-directory-create")
        old_umask = os.umask(0o077)
        folder = Path(tempfile.mkdtemp(prefix=".glpi-kbza-probe-", dir=root))
        os.chmod(folder, 0o700)
        mark("scratch-directory-guard")
        check_private_path(folder, lambda step: mark("scratch-directory." + step))
        mark("private-file-create-nofollow")
        fd = os.open(folder / "private", os.O_RDWR | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
        try:
            mark("private-file-permissions")
            info = os.fstat(fd)
            if info.st_uid != os.getuid() or stat.S_IMODE(info.st_mode) != 0o600 or info.st_nlink != 1:
                raise ValueError("private_file_permissions_not_real")
            mark("exclusive-flock")
            fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
            mark("cross-process-flock")
            locked = run_child("lock", folder / "private")
            if not locked.get("ok"):
                result["lockChild"] = locked
                raise ValueError("cross_process_flock_did_not_exclude_writer")
        finally:
            os.close(fd)
        db = folder / "probe.sqlite"
        mark("sqlite-create-wal-fts5")
        # sqlite3's transaction context does not close its connection. Close
        # both handles explicitly to prove reopening and permit Windows cleanup.
        with closing(sqlite3.connect(db)) as connection:
            with connection:
                mode = connection.execute("PRAGMA journal_mode=WAL").fetchone()[0]
                connection.execute("CREATE VIRTUAL TABLE original USING fts5(text)")
                connection.execute("INSERT INTO original VALUES (?)", ("preuve originale conservée",))
        mark("sqlite-reopen-fts5")
        with closing(sqlite3.connect(db)) as connection:
            found = connection.execute("SELECT text FROM original WHERE original MATCH ?", ("originale",)).fetchall()
        if mode != "wal" or found != [("preuve originale conservée",)]:
            raise ValueError("sqlite_wal_fts5_roundtrip_failed")
        for arguments in (["init", "--quiet", str(folder / "repo")],
                          ["-C", str(folder / "repo"), "-c", "user.name=GLPI probe", "-c", "user.email=probe.invalid@example.invalid",
                           "-c", "commit.gpgsign=false", "-c", "core.hooksPath=/dev/null", "commit", "--quiet", "--allow-empty", "-m", "runtime qualification"]):
            mark("git-init" if arguments[0] == "init" else "git-commit")
            subprocess.run([str(git), *arguments], check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                           stdin=subprocess.DEVNULL, env=child_env(), timeout=8)
        result.update(ok=True, privateDirectory0700=True, privateFile0600=True, nofollowAncestors=True,
                      exclusiveFlock=True, sqliteWalFts5=True, privateGitCommit=True)
    except Exception as error:
        result.update(failure_receipt(error, phase))
    finally:
        try:
            if folder is not None:
                try:
                    shutil.rmtree(folder)
                    result["cleanup"] = {"ok": True}
                except Exception as error:
                    cleanup = failure_receipt(error, "private-directory-cleanup")
                    # A cleanup error must not replace the original failing
                    # primitive. It still refuses qualification if all passed.
                    if result["ok"]:
                        result.update(cleanup)
                    result["cleanup"] = cleanup
        finally:
            if old_umask is not None:
                os.umask(old_umask)
    return result


def verify_manifest(path, expected, runtime):
    if not re.fullmatch(r"[0-9a-f]{64}", expected) or expected == "0" * 64:
        raise ValueError("provide_the_expected_manifest_sha256_out_of_band")
    if path.stat().st_size > 4 * MIB or digest(path) != expected:
        raise ValueError("qualification_manifest_hash_mismatch")
    data = json.loads(path.read_text(encoding="utf-8"))
    if data.get("schema") != 1 or not isinstance(data.get("files"), list) or not 3 <= len(data["files"]) <= 50000:
        raise ValueError("invalid_qualification_manifest")
    roles = {}
    seen = set()
    for entry in data["files"]:
        name, sha = entry.get("path", ""), entry.get("sha256", "")
        parts = name.split("/")
        if not name or name.startswith("/") or any(part in ("", ".", "..") for part in parts) or "\\" in name or ":" in name or name in seen:
            raise ValueError("invalid_runtime_relative_path")
        seen.add(name)
        if not re.fullmatch(r"[0-9a-f]{64}", sha) or sha == "0" * 64:
            raise ValueError("invalid_pinned_file_hash")
        target = runtime.joinpath(*parts)
        if not target.is_file() or digest(target) != sha:
            raise ValueError("pinned_runtime_file_hash_mismatch")
        if entry.get("role"):
            role = entry["role"]
            if role in roles:
                raise ValueError("duplicate_runtime_role")
            roles[role] = target
    if not {"python", "cygwin", "git"}.issubset(roles) or roles["cygwin"].name.lower() != "cygwin1.dll":
        raise ValueError("missing_python_cygwin_or_git_role")
    if not os.path.samefile(roles["python"], sys.executable):
        raise ValueError("probe_is_not_running_with_the_pinned_python")
    return roles, len(seen)


def child_main(arguments):
    mode, *args = arguments
    if mode in ("committed", "virtual"):
        emit(limited_experiment(mode))
    elif mode == "inherit":
        emit(inherited_limits())
    elif mode == "exec-limit":
        import resource
        os.write(int(args[0]), (json.dumps({"exec": list(resource.getrlimit(resource.RLIMIT_AS))}) + "\n").encode())
    elif mode == "timer":
        signal.signal(signal.SIGALRM, signal.SIG_DFL)
        signal.setitimer(signal.ITIMER_REAL, 0.3)
        time.sleep(10)
    elif mode == "lock":
        import fcntl
        with open(args[0], "rb") as file:
            try:
                fcntl.flock(file, fcntl.LOCK_EX | fcntl.LOCK_NB)
                emit({"ok": False, "reason": "second_process_acquired_private_lock"})
            except BlockingIOError:
                emit({"ok": True})
    elif mode == "ipc":
        import socket
        with socket.socket(fileno=int(args[0])) as channel:
            channel.settimeout(3)
            channel.sendall(b"probe")
            emit({"ok": channel.recv(8) == b"accepted"})
    else:
        raise ValueError("unknown_child_probe")


def ipc_probe():
    import socket
    import threading
    parent, child = socket.socketpair()
    with parent, child:
        parent.settimeout(4)
        def answer():
            try:
                if parent.recv(5) == b"probe":
                    parent.sendall(b"accepted")
            except OSError:
                pass
        thread = threading.Thread(target=answer, daemon=True)
        thread.start()
        result = run_child("ipc", child.fileno(), pass_fds=(child.fileno(),))
        thread.join(timeout=5)
        return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--manifest", required=True, help="qualification inventory; not the launcher runtime.json")
    parser.add_argument("--manifest-sha256", required=True, help="approved SHA256 of the entire inventory")
    parser.add_argument("--runtime-root", required=True, help="absolute POSIX path to the pinned Cygwin root")
    parser.add_argument("--data-root", required=True, help="existing private mount, preferably /kbza-home")
    parser.add_argument("--require-budget-primitives", action="store_true")
    options = parser.parse_args()
    report = {"schema": 1, "platform": sys.platform, "pythonVersion": sys.version.split()[0],
              "manifestSha256": options.manifest_sha256, "checks": {}, "capabilities": {
                  "runtimePrimitives": False, "budgetPrimitives": False, "boundedKbzaSearch": False},
              "qualification": "runtime_probe_only",
              "notQualified": ["actual_kbza_journal_capture_recall_restart_forget", "actual_kbza_search_budget",
                               "windows_acl_access_by_another_account", "complete_package_dependency_closure"]}
    if sys.platform != "cygwin" or os.name != "posix":
        report["failure"] = "run_this_probe_with_the_bundled_cygwin_python"
        emit(report)
        return 2
    try:
        runtime = posix_path(options.runtime_root)
        root = posix_path(options.data_root)
        roles, count = verify_manifest(Path(options.manifest), options.manifest_sha256, runtime)
        report["checks"]["pinnedFiles"] = {"ok": True, "verified": count}
        for name, run in (("privateStorage", lambda: storage_probe(root, roles["git"])),
                          ("sqliteFileCreation", lambda: sqlite_creation_probe(root)),
                          ("socketpairPassFds", ipc_probe), ("sigalrm", lambda: run_child("timer")),
                          ("committedAllocation", lambda: run_child("committed")),
                          ("virtualReservation", lambda: run_child("virtual")),
                          ("forkExecLimits", lambda: run_child("inherit"))):
            try:
                report["checks"][name] = run()
            except Exception as error:
                # Never dump private paths or account identifiers in the report.
                report["checks"][name] = {"ok": False, "reason": type(error).__name__}
        good = lambda name: bool(report["checks"].get(name, {}).get("ok"))
        basic = all(good(name) for name in ("pinnedFiles", "privateStorage", "socketpairPassFds", "sigalrm"))
        budget = basic and all(good(name) for name in ("committedAllocation", "virtualReservation", "forkExecLimits"))
        report["capabilities"].update(runtimePrimitives=basic, budgetPrimitives=budget)
        # This runtime probe does not patch _vsize or execute private KBZA code.
        # A separate, source-pinned journal protocol must admit that capability.
        report["boundedSearchBlocker"] = "upstream_cygwin_path_and_actual_journal_budget_not_qualified"
        emit(report)
        return 0 if basic and (budget or not options.require_budget_primitives) else 3
    except Exception as error:
        report["failure"] = type(error).__name__
        emit(report)
        return 2


if __name__ == "__main__":
    if sys.argv[1:2] == ["--child"]:
        try:
            child_main(sys.argv[2:])
        except Exception as failure:
            emit(failure_receipt(failure, "child-probe"))
            sys.exit(2)
    else:
        sys.exit(main())
