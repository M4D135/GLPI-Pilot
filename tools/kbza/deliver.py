"""Turn a built KBZA component into the one archive a release uses, and write down what it holds.

The archive never enters this repository: it waits in a draft release, which only its maintainers see. Two steps:

1. `--component C --archive A` writes the ZIP, always the same bytes for the same component. It goes to the draft release and is
   qualified there, on Windows.
2. The same command with `--qualification R` reads the archive again and writes `delivery.json`, beside this file: its SHA-256 and
   each of its files. The release job refuses any other archive.

The qualification proves one exact set of bytes: after a change of the component, both steps start again.
"""
import argparse
import hashlib
import json
from pathlib import Path
import sys
import zipfile

HERE = Path(__file__).absolute().parent
sys.path[:0] = [str(HERE), str(HERE.parents[1] / "build-tools")]
import knowledge_pack  # noqa: E402
import python_embarque  # noqa: E402
import stage  # noqa: E402

RECORD = HERE / "delivery.json"


def deliver(component, archive, qualification=None, record=RECORD):
    component, archive = Path(component).absolute(), Path(archive).absolute()
    report = stage.verify(component, python_embarque.manifest_sha256(), qualification, require_windows_qualified=qualification is not None)
    if component in archive.parents:
        raise ValueError("The archive must be written outside the component")
    names = sorted(report["files"])
    if not archive.exists():
        with zipfile.ZipFile(archive, "x") as output:
            for name in names:
                entry = zipfile.ZipInfo(name)  # A fixed date and the same rights everywhere: only the content decides.
                entry.create_system, entry.external_attr = 3, 0o644 << 16
                output.writestr(entry, stage.file(component, name).read_bytes(), zipfile.ZIP_DEFLATED, 9)
    rows = []
    with zipfile.ZipFile(archive) as written:
        if written.namelist() != names:
            raise ValueError("The archive does not hold this component")
        for name in names:
            data = written.read(name)
            if data != stage.file(component, name).read_bytes():
                raise ValueError("The archive holds another file: " + name)
            rows.append({"path": name, "bytes": len(data), "sha256": hashlib.sha256(data).hexdigest()})
    value = {"schema": "glpi-kbza-delivery/1", "release": "kbza-" + knowledge_pack.KBZA_VERSION, "archive": archive.name,
             "bytes": archive.stat().st_size, "sha256": knowledge_pack.file_hash(archive), "folder": knowledge_pack.KBZA_PREFIX}
    if qualification is not None:
        value.update(view=knowledge_pack.kbza_view(report, qualification), files=rows)
        Path(record).write_text(json.dumps(value, ensure_ascii=False, indent=1) + "\n", encoding="utf-8", newline="\n")
    return value


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--component", required=True)
    parser.add_argument("--archive", required=True, help="composant-kbza-<version>.zip, written if it does not exist yet")
    parser.add_argument("--qualification", help="Report of windows/qualify.py for this component")
    result = deliver(**vars(parser.parse_args()))
    print(json.dumps({key: result[key] for key in ("release", "archive", "bytes", "sha256", "folder")}))
