"""Run only the synthetic reset scenarios with the pinned C# implementations."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

BASELINE = "b8b521dc998dc695e1e393f50fa58309617747ce"
HERE = Path(__file__).resolve().parent
REPO = HERE.parents[2]
TARGET = REPO / "rust" / "target"
GOLDEN = HERE.parent / "reset.json"


def reference():
    TARGET.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="reset-", dir=TARGET) as tmp:
        tmp = Path(tmp)
        paths = ["src/GlpiPilot/Core", "src/GlpiPilot/Runtime",
                 "src/GlpiPilot/Assistant", "src/GlpiPilot/GlpiPilot.csproj",
                 "tests/Directory.Build.props", "tests/Directory.Build.targets",
                 "src/GlpiPilot/BrowserScripts", "tests/RuntimeSessionChecks/Fixture.cs",
                 "tests/TicketResolutionChecks/RelaisReadingFakes.cs",
                 "tests/AdministrationChecks/AdministrationChecks.csproj"]
        with subprocess.Popen(["git", "archive", BASELINE, "--", *paths],
                              cwd=REPO, stdout=subprocess.PIPE) as archive:
            subprocess.run(["tar", "-xf", "-"], cwd=tmp, stdin=archive.stdout, check=True)
            if archive.wait():
                raise RuntimeError("Missing pinned source")
        project = tmp / "tests" / "AdministrationChecks"
        (project / "Program.cs").write_bytes((HERE / "Program.cs").read_bytes())
        subprocess.run(["dotnet", "build", "--nologo", "-p:NuGetAudit=false",
                        "-p:PlaywrightPlatform=none"], cwd=project, check=True)
        result = subprocess.run(["dotnet", "run", "--no-build"], cwd=project,
                                check=True, stdout=subprocess.PIPE, text=True,
                                env=dict(os.environ, TMPDIR=str(tmp), TMP=str(tmp), TEMP=str(tmp)))
        row, = [line for line in result.stdout.splitlines() if line.startswith("RESET_RESULT ")]
        return {"source": BASELINE, "cases": json.loads(row.split(" ", 1)[1])}


if __name__ == "__main__":
    actual = reference()
    if sys.argv[1:] == ["--write"]:
        GOLDEN.write_text(json.dumps(actual, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    elif actual != json.loads(GOLDEN.read_text(encoding="utf-8")):
        raise SystemExit("La référence C# ne correspond plus au relevé.")
    print("C# 6.3.1 reset PASS")
