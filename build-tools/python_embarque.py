"""Lay down the official embeddable CPython that runs KBZA on Windows.

One archive of python.org, pinned by its published SHA-256, and a closed list of
the files that are kept, each with its own SHA-256. The network modules and the
programs KBZA never uses are left out: the memory engine has no socket to open.
Nothing is executed here.
"""
import argparse
import hashlib
import io
import json
from pathlib import Path
import shutil
import tempfile
import urllib.request
import zipfile

VERSION = "3.14.11"
URL = "https://www.python.org/ftp/python/3.14.11/python-3.14.11-embed-amd64.zip"
BYTES = 12663205
# Published in python-3.14.11-embed-amd64.zip.spdx.json, beside the archive.
SHA256 = "52b9775fe08eb7344068fb2ea161482cd78fdccbbe921603271cd60aaaec5964"
FOLDER = "python"
KEPT = {
    "LICENSE.txt": "935cf13e19f8c31b497d20b05d73623431a226b230c3599bc30fa3348979bc68",
    "_bz2.pyd": "6a85fcb38e8085ea0d11c43b2507bdbb2b493ce869b6ce0cddb1c027790b8e62",
    "_ctypes.pyd": "3e934dd40386d47440609a03dc5c6562b237641a3b88ed14ea7fde38148f62e6",
    "_decimal.pyd": "f1afa71cd986fa8c2fa0baf9c06d9c2aa706c441c0b15bc7916d9be37d3646d3",
    "_elementtree.pyd": "1de03f0426c753ff3f67ab2ceba79b0c26f5570e3cf9c9c3065b66ff9539552f",
    "_hashlib.pyd": "d6c1a2850a0c82244213342c4a033428a2ce81c77c295635b6f244d95671e5b3",
    "_lzma.pyd": "805b2ed6207e859d848aa5e2e5cf555aefdbebef4a4b914738b2d881abbba078",
    "_queue.pyd": "e2771e7aaa765480b4be7cff81d96c8ce743c11006b89ade05f2f7036065db5c",
    "_sqlite3.pyd": "4d2afe883ed1903443dcf84d2284c101ab43d11f66ffb834e06450035a0585ad",
    "_uuid.pyd": "6b9cbe06acffb155224e5f5c0dd02cc1761784ecbe3dcbd2cd1fb9bb95875352",
    "_zoneinfo.pyd": "c34e122879b42f3b6aa3bce31b2b22241379d746e72372bc874aba3dd5d78353",
    "_zstd.pyd": "4350b3d141131c0359e431a293f5b313ba7bad0374425d1a53e0bc34b2b22e31",
    "libcrypto-3.dll": "2e9c9fc7863e9eeb8bc5a75b6e149425fe89e55bd6215928daeedba495baa01a",
    "libffi-8.dll": "eff52743773eb550fcc6ce3efc37c85724502233b6b002a35496d828bd7b280a",
    "libtommath.dll": "ae752c3ee3c36c5d9c299c45fca44ab1250130d6aa7908f9544a6d735c05270f",
    "pyexpat.pyd": "9f8236e40300835922004375e1994400903d706021c67d0630822d02641542a2",
    "python.cat": "ef1abe6d66712ee12ea47a39758fe0a788cb1ce5219a35efa843f593e6fb1d57",
    "python.exe": "fc50e7da042c5afdf66de615ddeb8aeea12bbfe098edd81b82340dbd9d8d0da6",
    "python3.dll": "8077ff03aeee45e0c74e27be7444d5daab05912072446cd6a574fc7b95d81243",
    "python314._pth": "2ed7ccda80e9e28ab5877902a9a325586c8a7b7b3e6731d944565bee082e216c",
    "python314.dll": "b197419fe856549a3615d2040de386aca089b8c4a76905079dd2fed2bad528b4",
    "python314.zip": "d0290f279047beb72b5fa10df41d20c7ea375bf0028bdd19454def713f9a2fd9",
    "select.pyd": "aa93f8e8ba90cddf92d27e5462794f4ee36e0b30b112167267492c08cb49d9af",
    "sqlite3.dll": "c39b0d6e555064a36fe84a1584c770fd06aca67b754bf37747a20b2df26f602e",
    "unicodedata.pyd": "c7c354a1543d76580816ecac6b078b282ab3146c7370ea8d58b274098b33a761",
    "vcruntime140.dll": "d1f4225df2cd877dbf130d5668a021dce3f94118455ff5ec952061c30afc9ce7",
    "vcruntime140_1.dll": "a7146c08f89fe5b04541ab507cdb59ff7b44534d4ba3c668a426c6450a03434e",
}
# Left out on purpose. A file of the archive in neither list stops the build.
LEFT_OUT = {"_asyncio.pyd", "_multiprocessing.pyd", "_overlapped.pyd", "_remote_debugging.pyd", "_socket.pyd",
            "_ssl.pyd", "_wmi.pyd", "libssl-3.dll", "pythonw.exe", "winsound.pyd"}
ROLES = {"python.exe": "python", "LICENSE.txt": "license"}


def canonical(value):
    return (json.dumps(value, ensure_ascii=False, sort_keys=True, separators=(",", ":")) + "\n").encode()


def inventory():
    """The runtime manifest: its SHA-256 is the pin the application carries."""
    return canonical({"schema": 1, "files": [
        {"path": name, "sha256": KEPT[name], **({"role": ROLES[name]} if name in ROLES else {})} for name in sorted(KEPT)]})


def manifest_sha256():
    return hashlib.sha256(inventory()).hexdigest()


def launcher():
    """What the application reads to start Python."""
    return canonical({"schema": "glpi-kbza-runtime/2", "pathStyle": "windows", "python": FOLDER + "/python.exe",
                      "version": VERSION, "inventorySha256": manifest_sha256()})


def archive(path=None):
    if path is None:
        with urllib.request.urlopen(URL, timeout=120) as stream:
            data = stream.read(BYTES + 1)
    else:
        data = Path(path).read_bytes()
    if len(data) != BYTES or hashlib.sha256(data).hexdigest() != SHA256:
        raise ValueError("The Python archive is not the pinned official one")
    return zipfile.ZipFile(io.BytesIO(data))


def build(component, source=None):
    """Add the runtime to a prepared component, or change nothing."""
    component = Path(component).absolute()
    if not (component / "component.json").is_file() or (component / FOLDER).exists():
        raise ValueError("A prepared component without a runtime is required")
    with archive(source) as pack, tempfile.TemporaryDirectory(prefix="python-", dir=component.parent) as temporary:
        if {entry.filename for entry in pack.infolist()} != set(KEPT) | LEFT_OUT:
            raise ValueError("The Python archive holds an unlisted file")
        stage = Path(temporary) / FOLDER
        stage.mkdir()
        for name, expected in KEPT.items():
            data = pack.read(name)
            if hashlib.sha256(data).hexdigest() != expected:
                raise ValueError("Unexpected Python file: " + name)
            (stage / name).write_bytes(data)
        shutil.move(stage, component / FOLDER)
    (component / "qualification-manifest.json").write_bytes(inventory())
    (component / "runtime.json").write_bytes(launcher())
    return {"version": VERSION, "files": len(KEPT), "manifestSha256": manifest_sha256(),
            "bytes": sum((component / FOLDER / name).stat().st_size for name in KEPT)}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--component", required=True)
    parser.add_argument("--archive", help="Already downloaded official archive")
    arguments = parser.parse_args()
    print(json.dumps(build(arguments.component, arguments.archive)))
