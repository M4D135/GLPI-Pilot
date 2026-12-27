"""Replay the released .NET implementation on synthetic inputs in an isolated folder."""
from pathlib import Path
import os
import shutil
import subprocess
import sys
import tempfile

PIN = "b8b521dc998dc695e1e393f50fa58309617747ce"
HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
OUT = ROOT / "rust/parity/alerts.json"


def git(*args):
    return subprocess.check_output(["git", "-C", ROOT, *args])


def main():
    if sys.argv[1:] not in ([], ["--emit"]):
        sys.exit("Usage: python3 compare.py [--emit]")
    target = ROOT / "rust/target"
    target.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="alerts-reference-", dir=target) as folder:
        work = Path(folder)
        # Extract only necessary tracked sources. No working tree, user profile or installed app.
        base = "src/GlpiPilot/"
        paths = ["tests/AssistantChecks/AssistantChecks.csproj",
                 "tests/Directory.Build.props", "tests/Directory.Build.targets",
                 base + "GlpiPilot.csproj", base + "BrowserScripts/native-columns.js",
                 "tests/TicketResolutionChecks/RelaisInventedLibrary.cs",
                 "tests/TicketResolutionChecks/fixtures/bibliotheque.json",
                 *[base + "Resources/" + name for name in
                   ("fiches-generales.json", "vecteurs-livres.bin", "notions.txt")],
                 *[base + "BrowserScripts/" + name for name in
                   ("bridge.js", "native-export.js", "ticket-details.js")]]
        paths += [p for p in git("ls-tree", "-r", "--name-only", PIN, "--",
                                  base+"Core", base+"Assistant").decode().splitlines() if p.endswith(".cs")]
        with subprocess.Popen(["git", "-C", ROOT, "cat-file", "--batch"], stdin=subprocess.PIPE,
                              stdout=subprocess.PIPE) as stream:
            for path in paths:
                stream.stdin.write(f"{PIN}:{path}\n".encode())
                stream.stdin.flush()
                _, kind, size = stream.stdout.readline().split()
                if kind != b"blob":
                    raise ValueError(path)
                dest = work / path
                dest.parent.mkdir(parents=True, exist_ok=True)
                dest.write_bytes(stream.stdout.read(int(size)))
                if stream.stdout.read(1) != b"\n":
                    raise ValueError("Invalid git output")
            stream.stdin.close()
            if stream.wait():
                raise RuntimeError("git cat-file failed")
        project = work / paths[0]
        shutil.copyfile(HERE / "Probe.cs", project.with_name("Probe.cs"))
        # Use the exact operator guard, isolated from the Windows host.
        op = git("show", PIN + ":" + base + "Runtime/PilotApplication.OperatorProfile.cs").decode()
        guard = op[op.index("private static bool UserOperation"):op.index("private void RegisterOperatorProfiles")]
        project.with_name("Rights.cs").write_text(
            "sealed class Rights(bool ConversationOnly) { " + guard +
            "public void Check(string name) => CheckOperatorOperation(name); }", encoding="utf-8")
        env = dict(os.environ, DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1",
                   MSBUILDDISABLENODEREUSE="1", TMPDIR=folder, TMP=folder, TEMP=folder)
        dotnet = os.environ.get("DOTNET", "dotnet")
        subprocess.run([dotnet, "build", project, "-c", "Release", "-p:PlaywrightPlatform=none",
                        "-p:NuGetAudit=false", "-p:UseSharedCompilation=false", "--verbosity", "quiet"],
                       check=True, cwd=work, env=env, stdout=sys.stderr)
        result = work / "results.json"
        subprocess.run([dotnet, project.parent / "bin/Release/net10.0/AssistantChecks.dll", result, PIN],
                       check=True, cwd=work, env=env)
        if sys.argv[1:]:
            sys.stdout.buffer.write(result.read_bytes())
        elif result.read_text(encoding="utf-8") != OUT.read_text(encoding="utf-8"):
            sys.exit("Écart avec la référence C# épinglée")
        else:
            print("C# 6.3.1 PASS", PIN, "• alerts.json")


if __name__ == "__main__":
    main()
