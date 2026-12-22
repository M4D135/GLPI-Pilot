"""Give the unmodified KBZA kernel, on Windows, the few POSIX calls it really uses.

Rule: privacy is proven by the NTFS rights of the private folder, read again for
every operation, never by a simulated chmod. When an entry names another account,
the kernel sees open permissions and refuses with its own errors.
"""
import ctypes
import errno
import os
import pathlib
import shutil  # noqa: F401  Loaded before install(): it must keep its Windows implementation.
import stat
import sys
import time
import types
from urllib.parse import quote

UID = 1000
NOFOLLOW, DIRECTORY, NONBLOCK, CLOEXEC = 1 << 24, 1 << 25, 1 << 26, 1 << 27
VIRTUAL = NOFOLLOW | DIRECTORY | NONBLOCK | CLOEXEC
LOCK_SH, LOCK_EX, LOCK_NB, LOCK_UN = 1, 2, 4, 8


class Status:
    """A stat result with the owner and the permissions the NTFS rights prove."""
    __slots__ = ("_info", "st_mode", "st_uid")

    def __init__(self, info, mode, uid):
        self._info, self.st_mode, self.st_uid = info, mode, uid

    def __getattr__(self, name):
        return getattr(self._info, name)

    def __getitem__(self, index):
        return (self.st_mode, *self._info[1:4], self.st_uid, *self._info[5:10])[index]


def _link(info):
    return stat.S_ISLNK(info.st_mode) or bool(getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT)


def _patient(operation):
    """An antivirus or the indexer may hold a file for an instant (Windows errors 5 and 32)."""
    def attempt(*arguments):
        for pause in (0.02, 0.05, 0.1, 0.2, 0.4):
            try:
                return operation(*arguments)
            except PermissionError as error:
                if getattr(error, "winerror", None) not in (5, 32):
                    raise
                time.sleep(pause)
        return operation(*arguments)
    return attempt


def install(system):
    """Replace the calls in this dedicated process; `system` reads the rights and holds the locks."""
    raw = types.SimpleNamespace(**{name: getattr(os, name) for name in (
        "open", "close", "stat", "lstat", "fstat", "mkdir", "scandir", "listdir", "fsync")})
    # A rollback file that another process is deleting refuses even to be described, then is gone.
    raw.open, raw.stat, raw.lstat = map(_patient, (raw.open, raw.stat, raw.lstat))
    unlink, rmdir, replace, rename = map(_patient, (os.unlink, os.rmdir, os.replace, os.rename))
    directories = {}  # A directory descriptor is a placeholder; its path is checked again at each use.

    def refuse(code, path):
        raise OSError(code, os.strerror(code), path)

    def resolve(name, dir_fd=None):
        name = os.fspath(name)
        if dir_fd is None or os.path.isabs(name):
            return name
        if dir_fd not in directories:
            refuse(errno.EBADF, name)
        base, identity = directories[dir_fd]
        info = raw.lstat(base)
        if (info.st_dev, info.st_ino) != identity:
            refuse(errno.ESTALE, base)  # The directory was swapped after it was opened.
        if name in ("", "..") or any(char in name for char in "/\\:"):
            refuse(errno.EINVAL, name)
        return base if name == "." else os.path.join(base, name)

    def proven(info, private):
        if _link(info):
            return info
        directory = stat.S_ISDIR(info.st_mode)
        if private is None:  # Outside the private folder: a parent directory of Windows.
            uid, mode = 0, 0o755 if directory else 0o644
        elif private:
            uid, mode = UID, 0o700 if directory else 0o600
        else:
            uid, mode = UID, 0o777 if directory else 0o666
        return Status(info, stat.S_IFMT(info.st_mode) | mode, uid)

    def open_(name, flags, mode=0o777, *, dir_fd=None):
        path = resolve(name, dir_fd)
        try:
            before = raw.lstat(path)
        except FileNotFoundError:
            before = None
        if before is not None and flags & NOFOLLOW and _link(before):
            refuse(errno.ELOOP, path)
        if before is not None and stat.S_ISDIR(before.st_mode):
            if flags & (os.O_WRONLY | os.O_RDWR | os.O_CREAT):
                refuse(errno.EISDIR, path)
            descriptor = raw.open(os.devnull, os.O_RDONLY)
            directories[descriptor] = (os.path.abspath(path), (before.st_dev, before.st_ino))
            return descriptor
        if flags & DIRECTORY and before is not None:
            refuse(errno.ENOTDIR, path)
        descriptor = raw.open(path, flags & ~VIRTUAL | os.O_BINARY, 0o600)
        after, opened = raw.lstat(path), raw.fstat(descriptor)
        if flags & NOFOLLOW and (_link(after) or (after.st_dev, after.st_ino) != (opened.st_dev, opened.st_ino)):
            raw.close(descriptor)
            refuse(errno.ELOOP, path)
        return descriptor

    def close(descriptor):
        directories.pop(descriptor, None)
        raw.close(descriptor)

    def fstat(descriptor):
        if descriptor in directories:
            path = resolve(".", descriptor)
            return proven(raw.lstat(path), system.private(path))
        info = raw.fstat(descriptor)
        return proven(info, system.private_handle(descriptor)) if stat.S_ISREG(info.st_mode) else info

    def stat_(name, *, dir_fd=None, follow_symlinks=True):
        if type(name) is int:
            return fstat(name)
        path = resolve(name, dir_fd)
        return proven((raw.stat if follow_symlinks else raw.lstat)(path), system.private(path))

    class Entry:
        def __init__(self, entry):
            self._entry = entry

        def __getattr__(self, name):
            return getattr(self._entry, name)

        def __fspath__(self):
            return self._entry.path

        def stat(self, *, follow_symlinks=True):
            return stat_(self._entry.path, follow_symlinks=follow_symlinks)

    class Listing:
        def __init__(self, path):
            self._entries = raw.scandir(path)
            self.close = self._entries.close

        def __iter__(self):
            return self

        def __next__(self):
            return Entry(next(self._entries))

        def __enter__(self):
            return self

        def __exit__(self, *_):
            self.close()

    def listed(name):
        return resolve(".", name) if type(name) is int else os.fspath(name)

    def as_uri(self):
        # pathlib imports the whole HTTP client for this; the runtime has no network module.
        if not self.is_absolute():
            raise ValueError("relative path can't be expressed as a file URI")
        if str(self).startswith("\\\\?\\"):  # SQLite accepts this form, with its own backslashes.
            return "file:///" + quote(str(self), safe=":")
        path = self.as_posix()
        return ("file:" if path.startswith("//") else "file:///") + quote(os.fsencode(path), safe="/:")

    os.open, os.close, os.stat, os.fstat = open_, close, stat_, fstat
    os.lstat = lambda name, *, dir_fd=None: stat_(name, dir_fd=dir_fd, follow_symlinks=False)
    os.mkdir = lambda name, mode=0o777, *, dir_fd=None: raw.mkdir(resolve(name, dir_fd))
    os.unlink = os.remove = lambda name, *, dir_fd=None: unlink(resolve(name, dir_fd))
    os.rmdir = lambda name, *, dir_fd=None: rmdir(resolve(name, dir_fd))
    os.replace = lambda a, b, *, src_dir_fd=None, dst_dir_fd=None: replace(resolve(a, src_dir_fd), resolve(b, dst_dir_fd))
    os.rename = lambda a, b, *, src_dir_fd=None, dst_dir_fd=None: rename(resolve(a, src_dir_fd), resolve(b, dst_dir_fd))
    os.scandir = lambda name=".": Listing(listed(name))
    os.listdir = lambda name=".": raw.listdir(listed(name))
    # NTFS journals its metadata: only file content needs an explicit flush.
    os.fsync = lambda descriptor: None if descriptor in directories else raw.fsync(descriptor)
    os.getuid = os.geteuid = lambda: UID
    os.O_NOFOLLOW, os.O_DIRECTORY, os.O_NONBLOCK, os.O_CLOEXEC = NOFOLLOW, DIRECTORY, NONBLOCK, CLOEXEC
    os.supports_dir_fd = {os.open, os.stat, os.mkdir, os.unlink, os.rmdir, os.replace, os.rename}
    os.supports_fd = {os.stat, os.scandir, os.listdir}
    pathlib.PurePath.as_uri = pathlib.Path.as_uri = as_uri

    module = types.ModuleType("fcntl")
    module.LOCK_SH, module.LOCK_EX, module.LOCK_NB, module.LOCK_UN = LOCK_SH, LOCK_EX, LOCK_NB, LOCK_UN
    module.flock = lambda target, operation: system.lock(target if type(target) is int else target.fileno(), operation)
    sys.modules["fcntl"] = module
    return directories


class WindowsSystem:
    """Real NTFS rights and locks of this account, for one private folder."""

    def __init__(self, root):
        import msvcrt
        from ctypes import wintypes as w
        self.w, self.handle_of = w, msvcrt.get_osfhandle
        self.security, self.kernel = ctypes.WinDLL("advapi32", use_last_error=True), ctypes.WinDLL("kernel32", use_last_error=True)
        pointer, out = ctypes.c_void_p, ctypes.POINTER
        for library, name, result, arguments in (
                (self.kernel, "GetCurrentProcess", w.HANDLE, []),
                (self.kernel, "CloseHandle", w.BOOL, [w.HANDLE]),
                (self.kernel, "LocalFree", pointer, [pointer]),
                (self.kernel, "GetFinalPathNameByHandleW", w.DWORD, [w.HANDLE, w.LPWSTR, w.DWORD, w.DWORD]),
                (self.kernel, "LockFileEx", w.BOOL, [w.HANDLE, w.DWORD, w.DWORD, w.DWORD, w.DWORD, pointer]),
                (self.kernel, "UnlockFileEx", w.BOOL, [w.HANDLE, w.DWORD, w.DWORD, w.DWORD, pointer]),
                (self.security, "OpenProcessToken", w.BOOL, [w.HANDLE, w.DWORD, out(w.HANDLE)]),
                (self.security, "GetTokenInformation", w.BOOL, [w.HANDLE, ctypes.c_int, pointer, w.DWORD, out(w.DWORD)]),
                (self.security, "SetTokenInformation", w.BOOL, [w.HANDLE, ctypes.c_int, pointer, w.DWORD]),
                (self.security, "ConvertSidToStringSidW", w.BOOL, [pointer, out(pointer)]),
                (self.security, "GetNamedSecurityInfoW", w.DWORD, [w.LPCWSTR, ctypes.c_int, w.DWORD] + [out(pointer)] * 5),
                (self.security, "GetSecurityInfo", w.DWORD, [w.HANDLE, ctypes.c_int, w.DWORD] + [out(pointer)] * 5),
                (self.security, "GetAclInformation", w.BOOL, [pointer, pointer, w.DWORD, ctypes.c_int]),
                (self.security, "GetAce", w.BOOL, [pointer, w.DWORD, out(pointer)])):
            function = getattr(library, name)
            function.restype, function.argtypes = result, arguments
        self.roots = tuple({self._plain(os.path.abspath(root)), self._plain(os.path.realpath(root))})
        self.account = self._own_new_files()
        self.known = {}

    @staticmethod
    def _plain(path):
        path = path[4:] if path.startswith("\\\\?\\") and not path.startswith("\\\\?\\UNC\\") else path
        return os.path.normcase(path)

    def _error(self):
        return ctypes.WinError(ctypes.get_last_error())

    def _text(self, sid):
        value = ctypes.c_void_p()
        if not self.security.ConvertSidToStringSidW(sid, ctypes.byref(value)):
            raise self._error()
        try:
            return ctypes.wstring_at(value.value)
        finally:
            self.kernel.LocalFree(value)

    def _own_new_files(self):
        """This account, made the owner of what the process creates.

        Under an elevated session Windows gives new files to the Administrators
        group; the journal must belong to one person in every case.
        """
        token, size = self.w.HANDLE(), self.w.DWORD()
        if not self.security.OpenProcessToken(self.kernel.GetCurrentProcess(), 0x0008 | 0x0080, ctypes.byref(token)):
            raise self._error()
        try:
            self.security.GetTokenInformation(token, 1, None, 0, ctypes.byref(size))  # TokenUser
            user = ctypes.create_string_buffer(size.value)
            if not self.security.GetTokenInformation(token, 1, user, size, ctypes.byref(size)):
                raise self._error()
            sid = ctypes.c_void_p.from_buffer(user)
            owner = ctypes.c_void_p(sid.value)
            if not self.security.SetTokenInformation(token, 4, ctypes.byref(owner), ctypes.sizeof(owner)):  # TokenOwner
                raise self._error()
            return self._text(sid)
        finally:
            self.kernel.CloseHandle(token)

    def _closed(self, read, target, kind):
        """Owned by this account, and no entry for any other one."""
        owner, rights, descriptor = ctypes.c_void_p(), ctypes.c_void_p(), ctypes.c_void_p()
        for pause in (0.02, 0.05, 0.1, 0.2, 0):  # As in _patient: refused for an instant, or for good.
            code = read(target, kind, 1 | 4, ctypes.byref(owner), None, ctypes.byref(rights), None, ctypes.byref(descriptor))
            if code not in (5, 32):
                break
            time.sleep(pause)
        if code in (2, 3):
            raise FileNotFoundError(errno.ENOENT, os.strerror(errno.ENOENT))
        if code:
            return False
        try:
            if not rights.value or self._text(owner) != self.account:
                return False
            size = (self.w.DWORD * 3)()
            if not self.security.GetAclInformation(rights, size, ctypes.sizeof(size), 2):
                return False
            for index in range(size[0]):
                entry = ctypes.c_void_p()
                if not self.security.GetAce(rights, index, ctypes.byref(entry)):
                    return False
                # Any other kind than a plain permission is refused rather than interpreted.
                if ctypes.c_ubyte.from_address(entry.value).value != 0 or self._text(ctypes.c_void_p(entry.value + 8)) != self.account:
                    return False
            return size[0] > 0
        finally:
            self.kernel.LocalFree(descriptor)

    def _inside(self, path):
        return any(path == root or path.startswith(root + os.sep) for root in self.roots)

    def begin(self):
        """Rights proven for one operation are never reused by the next."""
        self.known.clear()

    def private(self, path):
        path = os.path.abspath(path)
        key = self._plain(path)
        if not self._inside(key):
            return None
        if key not in self.known:
            self.known[key] = self._closed(self.security.GetNamedSecurityInfoW, path, 1)
        return self.known[key]

    def private_handle(self, descriptor):
        handle, buffer = self.handle_of(descriptor), ctypes.create_unicode_buffer(32768)
        if not self.kernel.GetFinalPathNameByHandleW(handle, buffer, len(buffer), 0) or not self._inside(self._plain(buffer.value)):
            return None
        return self._closed(self.security.GetSecurityInfo, handle, 1)

    def lock(self, descriptor, operation):
        """A whole-file lock on one byte far beyond any content."""
        class Position(ctypes.Structure):
            _fields_ = [("internal", ctypes.c_void_p), ("internal_high", ctypes.c_void_p),
                        ("low", self.w.DWORD), ("high", self.w.DWORD), ("event", self.w.HANDLE)]
        position, handle = Position(None, None, 0, 0x7FFFFFFF, None), self.handle_of(descriptor)
        if operation & LOCK_UN:
            if not self.kernel.UnlockFileEx(handle, 0, 1, 0, ctypes.byref(position)) and ctypes.get_last_error() != 158:
                raise self._error()
            return
        flags = (2 if operation & LOCK_EX else 0) | (1 if operation & LOCK_NB else 0)
        if not self.kernel.LockFileEx(handle, flags, 0, 1, 0, ctypes.byref(position)):
            if ctypes.get_last_error() in (33, 997):  # ERROR_LOCK_VIOLATION, ERROR_IO_PENDING
                raise BlockingIOError(errno.EWOULDBLOCK, "lock held")
            raise self._error()
