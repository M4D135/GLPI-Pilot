"""Prend dans un pack publié les seuls moteurs et poids dont l'examen a besoin, sans garder ses trois parties sur le disque.

    python moteurs.py v5.9.21 dossier-du-programme
"""
import io
import json
import os
import sys
import time
import urllib.request
import zipfile
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path, PurePosixPath

REPOSITORY = "M4D135/GLPI-Pilot"
# Ce que l'examen n'ouvre jamais : navigateurs, moteur NVIDIA, application, documentation.
LEFT_OUT = ("wad/runtime/", "wad/.local-browsers/", "wad/.playwright/", "wad/offline/cuda", "wad/docs/", "wad/web/", "GLPI-Pilot.exe")
SKIP = 4 << 20  # Un petit saut en avant se lit ; il ne vaut pas une nouvelle connexion.


def open_url(url, start=None):
    headers = {"User-Agent": "examen"}
    token = os.environ.get("GH_TOKEN")
    if token and url.startswith("https://api.github.com/"):
        headers["Authorization"] = "Bearer " + token
    if start is not None:
        headers["Range"] = f"bytes={start}-"
    for attempt in range(5):
        try:
            return urllib.request.urlopen(urllib.request.Request(url, headers=headers), timeout=60)
        except OSError:
            if attempt == 4:
                raise
            time.sleep(2 << attempt)


class Parts(io.RawIOBase):
    """Les parties d'un ZIP publié, lues à la suite comme un seul fichier."""

    def __init__(self, parts):
        super().__init__()
        self._parts, total = [], 0
        for size, url in parts:
            self._parts.append((total, size, url))
            total += size
        self._total, self._at, self._stream, self._stream_at = total, 0, None, -1

    def readable(self):
        return True

    def seekable(self):
        return True

    def tell(self):
        return self._at

    def seek(self, offset, whence=io.SEEK_SET):
        self._at = offset + (0 if whence == io.SEEK_SET else self._at if whence == io.SEEK_CUR else self._total)
        return self._at

    def readinto(self, target):
        if self._at >= self._total or not len(target):
            return 0
        for attempt in range(5):
            try:
                if self._stream is None or not 0 <= self._at - self._stream_at <= SKIP:
                    self._connect()
                while self._stream_at < self._at:
                    skipped = self._stream.read(min(self._at - self._stream_at, 1 << 20))
                    if not skipped:
                        self._connect()
                    self._stream_at += len(skipped)
                got = self._stream.read(len(target))
                if not got:
                    self._connect()  # Fin d'une partie : la suivante prend le relais.
                    got = self._stream.read(len(target))
                if got:
                    target[: len(got)] = got
                    self._at += len(got)
                    self._stream_at = self._at
                    return len(got)
            except OSError:
                pass
            self._stream = None
            time.sleep(2 << attempt)
        raise OSError("Lecture du pack interrompue.")

    def _connect(self):
        first, _, url = next(part for part in self._parts if part[0] <= self._at < part[0] + part[1])
        self._stream, self._stream_at = open_url(url, self._at - first), self._at


def main():
    tag, target = sys.argv[1], Path(sys.argv[2]).resolve()
    with open_url(f"https://api.github.com/repos/{REPOSITORY}/releases/tags/{tag}") as answer:
        assets = json.load(answer)["assets"]
    parts = [(asset["size"], asset["browser_download_url"]) for asset in sorted(assets, key=lambda asset: asset["name"])
             if ".zip.0" in asset["name"]]
    if not parts:
        raise SystemExit("Cette version ne publie pas de pack en parties : " + tag)

    def pack():
        return zipfile.ZipFile(io.BufferedReader(Parts(parts), 1 << 20))

    with pack() as listed:
        wanted = [entry for entry in listed.infolist() if not entry.is_dir() and not entry.filename.startswith(LEFT_OUT)]
    for entry in wanted:
        name = PurePosixPath(entry.filename)
        if name.is_absolute() or ".." in name.parts or ":" in entry.filename or "\\" in entry.filename:
            raise SystemExit("Nom de fichier refusé : " + entry.filename)
    # Quatre lectures à la fois, chacune sur une suite de fichiers voisins : les gros d'abord.
    big = [[entry] for entry in sorted(wanted, key=lambda entry: -entry.compress_size) if entry.compress_size > 64 << 20]
    taken = {group[0].filename for group in big}
    small = sorted((entry for entry in wanted if entry.filename not in taken), key=lambda entry: entry.header_offset)
    step = max(1, len(small) // 6 + 1)
    groups = big + [small[start:start + step] for start in range(0, len(small), step)]

    def extract(group):
        with pack() as source:
            for entry in group:
                path = target.joinpath(*PurePosixPath(entry.filename).parts)
                path.parent.mkdir(parents=True, exist_ok=True)
                with source.open(entry) as stream, open(path, "wb") as written:
                    while block := stream.read(1 << 20):
                        written.write(block)
        return sum(entry.file_size for entry in group)

    started = time.monotonic()
    with ThreadPoolExecutor(max_workers=4) as pool:
        size = sum(pool.map(extract, groups))
    print(f"{len(wanted)} fichiers, {size / 2**30:.2f} Gio en {time.monotonic() - started:.0f} s")


if __name__ == "__main__":
    main()
