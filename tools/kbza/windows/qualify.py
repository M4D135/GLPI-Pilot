"""Qualify a built KBZA component on this Windows machine, with its own Python.

The checks run in a new folder closed to other accounts, on invented conversations.
The application part (tests/KbzaWindowsChecks: real vectors, cancellation, journals left
by the former runtime) writes its own report, joined here with --application.
"""
import argparse
import csv
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

HERE = Path(__file__).absolute().parent
sys.path[:0] = [str(HERE.parent), str(HERE.parents[2] / "build-tools")]
import python_embarque  # noqa: E402
import stage  # noqa: E402

MODULES = ("test_bridge", "test_service", "test_learning", "test_windows_layer")
# What each line of the report means: these checks, every one of them.
PROOFS = {
    "captureRecallAfterRestart": ("test_exact_conversation_and_topic_survive_reopening_without_llm", "test_native_turn_retry_is_idempotent_and_conflicting_replay_refused"),
    "conversationScopes": ("test_one_process_answers_in_order_and_each_request_names_its_space", "test_technical_user_identity_and_installation_spaces_are_disjoint"),
    "correctionAndConsolidation": ("test_correction_keeps_original_and_links_exact_replacement", "test_consolidation_real_plan_apply_is_source_bound_and_idempotent"),
    "forgetNoResurrection": ("test_consolidated_source_is_announced_then_forgotten_with_its_conversation", "test_forget_cascades_into_later_conversation_copies_without_resurrection"),
    "crossAccountAcl": ("test_the_journal_belongs_to_this_account_alone", "test_a_file_or_folder_opened_to_others_is_refused_then_accepted_again"),
    "dependenciesClosed": ("test_the_program_depends_on_its_own_folder_only",),
    "interruptedWrite": ("test_a_process_killed_while_writing_leaves_whole_turns_only",),
    "concurrentProcesses": ("test_two_processes_never_lose_nor_mix_a_write", "test_locks_are_shared_or_exclusive_between_processes"),
}
FROM_APPLICATION = ("vectorProjection", "cancellation", "legacyJournals")
RUN = """import json, sys, unittest
sys.path[:0] = json.loads(sys.argv[1])
class Result(unittest.TextTestResult):
    passed = []
    def addSuccess(self, test):
        super().addSuccess(test); self.passed.append(test.id().rsplit('.', 1)[-1])
suite = unittest.defaultTestLoader.loadTestsFromName(sys.argv[2])
result = unittest.TextTestRunner(stream=sys.stdout, verbosity=2, resultclass=Result).run(suite)
with open(sys.argv[3], 'w', encoding='utf-8') as stream:
    json.dump({'run': result.testsRun, 'passed': Result.passed, 'ok': result.wasSuccessful() and not result.skipped and result.testsRun > 0}, stream)
"""


def private_folder(path):
    """The rights the application gives its data folder: this account and nobody else."""
    system = os.path.join(os.environ["SystemRoot"], "System32")
    row = next(csv.reader([subprocess.run([os.path.join(system, "whoami.exe"), "/user", "/fo", "csv", "/nh"], check=True, capture_output=True, text=True).stdout]))
    path.mkdir()
    for arguments in (("/setowner", "*" + row[1]), ("/grant:r", "*" + row[1] + ":(OI)(CI)F"), ("/inheritance:r",),
                      ("/remove:g", "*S-1-5-18", "*S-1-5-32-544")):  # SYSTEM and Administrators
        subprocess.run([os.path.join(system, "icacls.exe"), str(path), *arguments], check=True, capture_output=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--component", required=True)
    parser.add_argument("--report", required=True)
    parser.add_argument("--application", help="Report of tests/KbzaWindowsChecks for the same component")
    arguments = parser.parse_args()
    if sys.platform != "win32":
        raise SystemExit("The real Windows component can only be qualified on Windows.")
    component = Path(arguments.component).absolute()
    pinned = python_embarque.manifest_sha256()
    stage.verify(component, pinned)
    metadata = json.loads((component / "component.json").read_text(encoding="utf-8"))
    work = Path(tempfile.gettempdir()) / ("kbza-" + os.urandom(4).hex())
    private_folder(work)
    results = {}
    try:
        environment = {**{name: value for name, value in os.environ.items() if not name.startswith("PYTHON")},
                       "TMP": str(work), "TEMP": str(work), "GLPI_KBZA_COMPONENT": str(component), "PYTHONIOENCODING": "utf-8"}
        for module in MODULES:
            output = work / (module + ".json")
            subprocess.run([component / python_embarque.FOLDER / "python.exe", "-I", "-B", "-X", "utf8", "-c", RUN,
                            json.dumps([str(HERE.parent), str(HERE)]), module, output], env=environment, check=False)
            results[module] = json.loads(output.read_text(encoding="utf-8")) if output.is_file() else {"run": 0, "passed": [], "ok": False}
    finally:
        shutil.rmtree(work, ignore_errors=True)
    passed = {name for result in results.values() for name in result["passed"]}
    complete = all(result["ok"] for result in results.values())
    application = json.loads(Path(arguments.application).read_text(encoding="utf-8")) if arguments.application else {}
    same = application.get("runtimeManifestSha256") == pinned
    checks = {name: complete and passed.issuperset(tests) for name, tests in PROOFS.items()}
    checks.update({name: same and application.get(name) is True for name in FROM_APPLICATION})
    report = {"schema": stage.QUALIFICATION, "platform": "windows", "system": list(sys.getwindowsversion()[:3]), "manifestSha256": pinned,
              "kbzaCommit": metadata["upstreamCommit"], "programs": metadata["programs"], "journalChecks": checks,
              "tests": {name: {"run": result["run"], "ok": result["ok"]} for name, result in results.items()}}
    Path(arguments.report).write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({"tests": report["tests"], "journalChecks": checks}, indent=2))
    return 0 if complete and (not arguments.application or all(checks.values())) else 1


if __name__ == "__main__":
    raise SystemExit(main())
