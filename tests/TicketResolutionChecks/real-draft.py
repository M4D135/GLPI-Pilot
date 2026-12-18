"""Run the isolated, synthetic final draft on Windows CI with the shipped 5.9.19 CPU stack."""
import hashlib
import http.client
import os
from pathlib import Path
import re
import subprocess
import tempfile
import time
import urllib.request
import zipfile


HERE = Path(__file__).resolve().parent
BASE = "https://github.com/M4D135/GLPI-Pilot/releases/download/v5.9.19/GLPI-Pilot_5.9.19_Windows-x64.zip"
PARTS = (
    (2080374784, "a38fdc9ea74f1a48bef5938edd4d374a3cedb549669ffdc15789814e10723f68"),
    (2080374784, "1574046791c2cd67ac39e726befe26ca6d58e116879a2bc5069e9f33d5ccda62"),
    (1882780141, "7185c15fefd9aae5f19cddfd62782f5822895854fea7d09adc12c256dc7020b5"),
)
ZIP_SHA = "5cb160c1610f4eb77f239c0e75cf5a993427c36a8dce11776544eb9d050bf9d7"
BUFFER = 4 * 1024**2


def download(path):
    # Append directly to one ZIP. A transport failure rewinds only the current part.
    joined = hashlib.sha256()
    with path.open("xb") as target:
        for i, (size, expected) in enumerate(PARTS, 1):
            start = target.tell()
            for attempt in range(1, 4):
                print(f"5.9.19 part {i}/3, attempt {attempt}", flush=True)
                part, candidate = hashlib.sha256(), joined.copy()
                try:
                    with urllib.request.urlopen(f"{BASE}.{i:03d}", timeout=90) as response:
                        while chunk := response.read(BUFFER):
                            if target.tell() - start + len(chunk) > size:
                                raise ValueError(f"Oversized part {i}")
                            target.write(chunk)
                            part.update(chunk)
                            candidate.update(chunk)
                    if target.tell() - start != size:
                        raise EOFError
                except (OSError, EOFError, http.client.HTTPException):
                    if attempt == 3:
                        raise RuntimeError(f"Could not receive part {i}") from None
                    target.seek(start)
                    target.truncate()
                    time.sleep(attempt * 2)
                    continue
                if part.hexdigest() != expected:
                    raise ValueError(f"Invalid digest of part {i}")
                joined = candidate
                break
    if joined.hexdigest() != ZIP_SHA:
        raise ValueError("Invalid 5.9.19 ZIP digest")


def extract_cpu(path):
    expected = {
        "models/qwen3.8-4b-distill-q4_k_m.gguf": "dec96e8cf2e11b613bb46513dec485377f9ca5a351e71712ee0e244f287c6790",
        "wad/components/opencode-2.4.2/opencode.exe": "b4b4cbf6270d5bfaac54c08933a3a7c6068f9288bdc20cbe435f7621d7d0eda6",
    }
    runtime = HERE.parents[1] / "build-tools/relais/runtime.sha256"
    for line in runtime.read_text(encoding="utf-8").splitlines():
        digest, name = line.split("  ", 1)
        if re.fullmatch(r"bin/(?:llama-server\.exe|[A-Za-z0-9._+-]+\.dll)", name):
            expected["wad/relais/" + name] = digest
    if "wad/relais/bin/llama-server.exe" not in expected:
        raise ValueError("CPU server missing from runtime inventory")

    # Read the central directory once, then release the tail of the ZIP as we go.
    with path.open("r+b") as work, zipfile.ZipFile(work) as archive:
        entries = [archive.getinfo(name) for name in expected]
        for item in sorted(entries, key=lambda member: member.header_offset, reverse=True):
            dest = path.parent / item.filename
            dest.parent.mkdir(parents=True, exist_ok=True)
            actual = hashlib.sha256()
            with archive.open(item) as source, dest.open("xb") as out:
                while chunk := source.read(BUFFER):
                    out.write(chunk)
                    actual.update(chunk)
            if actual.hexdigest() != expected[item.filename]:
                raise ValueError(f"Invalid digest of {item.filename}")
            work.truncate(item.header_offset)
    path.unlink()


def main():
    if os.name != "nt" or os.environ.get("GITHUB_ACTIONS") != "true":
        raise RuntimeError("Requires a Windows GitHub Actions runner")
    assembly = HERE / "bin/Release/net10.0/TicketResolutionChecks.dll"
    if not assembly.is_file():
        raise FileNotFoundError(assembly)
    temp = os.environ["RUNNER_TEMP"]
    with tempfile.TemporaryDirectory(prefix="GLPI-Pilot-Checks-", dir=temp) as folder:
        archive = Path(folder) / "pack.zip"
        download(archive)
        extract_cpu(archive)
        print("Verified OpenCode, CPU server and 4B model. Starting synthetic final draft.", flush=True)
        env = dict(os.environ, TEMP=temp, TMP=temp, GLPI_PILOT_TEST_MODE="1", GLPI_PILOT_TEST_ROOT=folder)
        subprocess.run(["dotnet", str(assembly), "--real-draft"], env=env, check=True)


if __name__ == "__main__":
    main()
