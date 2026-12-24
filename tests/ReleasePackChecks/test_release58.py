"""Public promotion inventory and private-kernel barriers; all archives are synthetic."""
import contextlib
import copy
import hashlib
import importlib.util
import io
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest
from unittest import mock
import zipfile

REPO = Path(__file__).resolve().parents[2]


def load(name):
    spec = importlib.util.spec_from_file_location(name, REPO / 'build-tools' / (name + '.py'))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


policy, selection, storage = load('release58_policy'), load('select-verified-release'), load('retain-ci')
VERSION, COMMIT = '5.8.0', 'a' * 40
SHA = lambda value: hashlib.sha256(value).hexdigest()


def metadata(digests):
    run = dict(id=42, run_attempt=2, head_sha=COMMIT, path='.github/workflows/windows.yml', status='completed', conclusion='success')
    native = dict(id=100, name='Windows x64 · contrôles réels et packs', status='completed', conclusion='success',
                  run_id=42, run_attempt=2, head_sha=COMMIT, labels=['windows-2025'], runner_group_name='GitHub Actions', steps=[])
    for name in [*policy.STARTUP_STEPS.values(), *policy.RETENTION_STEPS.values()]:
        native['steps'].append(dict(name=name, conclusion='success', started_at='2026-12-09T09:00:00Z', completed_at='2026-12-09T09:01:00Z'))
    jobs = [native, *[dict(name=name, status='completed', conclusion='success') for name in (
        'PostgreSQL 17 · synchronisation réelle', 'relais-v5 / Relais · moteur Windows et portail de test')]]
    artifacts, receipts, lines = [], {}, []
    for number, edition in enumerate(policy.editions(VERSION)):
        name = policy.archive_name(VERSION, edition)
        artifacts.append(dict(id=201 + number, name=name, expired=False, digest='sha256:' + digests[edition], workflow_run=dict(id=42, head_sha=COMMIT)))
        receipts[edition] = dict(repository='M4D135/GLPI-Pilot', run=42, attempt=2, commit=COMMIT, job='windows', name=name,
                                bytes=100, sha256=digests[edition], distribution=edition, publication_scope='public',
                                knowledge_manifest_sha256='b' * 64, executable_sha256='c' * 64)
        lines.append('2026-12-09T09:00:30.0000000Z GLPI_CI_ORIGINAL ' + json.dumps(receipts[edition]))
    return run, jobs, artifacts, receipts, '\n'.join(lines)


def archive(path, edition, *, scope='public', publication=True, **changes):
    knowledge = dict(schema='glpi-knowledge-pack/1', complete=True, kbzaWindowsQualified=True,
                     publicationAllowed=publication, containsChatWeights=False, containsUserData=False)
    knowledge.update(changes)
    raw = json.dumps(knowledge).encode()
    info = dict(version=VERSION, source_commit=COMMIT, distribution=edition, publication_scope=scope,
                knowledge_pack='glpi-knowledge-pack/1', knowledge_manifest_sha256=SHA(raw),
                contains_chat_weights=False, executable_sha256=SHA(b'MZ synthetic'), operator_profiles=['admin', 'tech', 'user'])
    with zipfile.ZipFile(path, 'w') as output:
        output.writestr('GLPI-Pilot.exe', b'MZ synthetic')
        output.writestr('wad/version.json', json.dumps(info))
        output.writestr('wad/knowledge/manifest.json', raw)
    return SHA(path.read_bytes())


class Release58Checks(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory(prefix='GLPI-Publication58-')
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)
        self.digests = {'PROD': 'd' * 64, 'PROD-LIGHT': 'e' * 64}
        self.run, self.jobs, self.artifacts, self.receipts, self.log = metadata(self.digests)

    def choose(self):
        return selection.select(self.run, self.jobs, self.artifacts, COMMIT, 42, 2, VERSION, self.digests)

    def stored(self, log=None):
        return selection.select_stored(self.run, self.jobs, self.log if log is None else log, COMMIT, 42, 2, VERSION, self.digests)

    def test_versioned_inventory_keeps_legacy_and_requires_two_weightless_58_editions(self):
        self.assertEqual(policy.editions('5.7.0'), ('PROD-LIGHT',))
        self.assertEqual(policy.model_archive('5.7.0'), policy.MODEL_ARCHIVE)
        self.assertEqual(policy.editions(VERSION), ('PROD', 'PROD-LIGHT'))
        self.assertEqual(policy.model_archive(VERSION), '')
        with self.assertRaises(ValueError): policy.archive_name(VERSION, 'DEV')

    def test_two_distinct_inspected_digests_are_mandatory(self):
        for values in ({}, {'PROD-LIGHT': 'e' * 64}, {'PROD': 'e' * 64, 'PROD-LIGHT': 'e' * 64},
                       {**self.digests, 'DEV': 'f' * 64}, {**self.digests, 'PROD': 'bad'}):
            with self.subTest(values=values), self.assertRaises(ValueError): policy.checked_digests(VERSION, values)

    def test_public_archive_cannot_exceed_the_new_updater_bound(self):
        path = self.root / 'large.zip'
        archive(path, 'PROD')
        self.assertEqual(policy.archive_limit('5.7.0'), 768 * 1024**2)
        self.assertEqual(policy.archive_limit(VERSION), 2 * 1024**3)
        with mock.patch.object(Path, 'stat', return_value=mock.Mock(st_size=2 * 1024**3 + 1)), self.assertRaisesRegex(ValueError, 'updater capacity'):
            policy.public_receipt(path, VERSION, COMMIT, 'PROD')

    def test_both_original_artifacts_and_receipts_are_selected(self):
        self.assertEqual(self.choose(), {'PROD': 201, 'PROD-LIGHT': 202})
        self.assertEqual(self.stored(), self.receipts)

    def test_missing_or_duplicate_prod_is_not_replaced_by_light(self):
        for artifacts in (self.artifacts[1:], [*self.artifacts, self.artifacts[0]]):
            with self.subTest(artifacts=artifacts), self.assertRaises(ValueError):
                selection.select(self.run, self.jobs, artifacts, COMMIT, 42, 2, VERSION, self.digests)

    def test_both_native_startups_are_required(self):
        for name in policy.STARTUP_STEPS.values():
            jobs = copy.deepcopy(self.jobs)
            next(step for step in jobs[0]['steps'] if step['name'] == name)['conclusion'] = 'skipped'
            with self.subTest(name=name), self.assertRaisesRegex(ValueError, 'native startup'):
                selection.select(self.run, jobs, self.artifacts, COMMIT, 42, 2, VERSION, self.digests)

    def test_private_workflow_cannot_impersonate_public_windows_qualification(self):
        self.run['path'] = '.github/workflows/kbza-glpi-58-private.yml'
        with self.assertRaises(ValueError): self.choose()

    def test_both_public_receipts_and_matching_component_identity_are_required(self):
        for log in (self.log.splitlines()[0], self.log.replace('"publication_scope": "public"', '"publication_scope": "private_evaluation"'),
                    self.log.replace('"knowledge_manifest_sha256": "' + 'b' * 64 + '"', '"knowledge_manifest_sha256": null'),
                    self.log.replace('b' * 64, 'f' * 64, 1), self.log.replace('c' * 64, 'f' * 64, 1)):
            with self.subTest(log=log), self.assertRaises(ValueError): self.stored(log)

    def test_receipt_still_requires_the_right_retention_step(self):
        next(step for step in self.jobs[0]['steps'] if step['name'] == policy.RETENTION_STEPS['PROD'])['started_at'] = '2026-12-09T09:00:40Z'
        with self.assertRaisesRegex(ValueError, 'outside'): self.stored()

    def test_private_evaluation_is_rejected_before_public_retention_or_proof_loading(self):
        path = self.root / 'private.zip'
        archive(path, 'PROD', scope='private_evaluation')
        with self.assertRaisesRegex(ValueError, 'private evaluation'):
            policy.verify_public_original(path, VERSION, COMMIT, 'PROD', {})

    def test_relabeling_private_manifest_is_not_enough(self):
        path = self.root / 'mislabeled.zip'
        archive(path, 'PROD', publication=False)
        with self.assertRaisesRegex(ValueError, 'publicly redistributable'):
            policy.public_receipt(path, VERSION, COMMIT, 'PROD')

    def test_incomplete_unqualified_chat_weight_or_user_data_flags_fail_closed(self):
        path = self.root / 'bad.zip'
        for field, value in [('complete', False), ('kbzaWindowsQualified', False), ('containsChatWeights', True), ('containsUserData', True)]:
            archive(path, 'PROD-LIGHT', **{field: value})
            with self.subTest(field=field), self.assertRaises(ValueError):
                policy.public_receipt(path, VERSION, COMMIT, 'PROD-LIGHT')

    def test_qualification_requires_an_independently_inspected_file_and_runtime_pin(self):
        report = self.root / 'qualification.json'
        report.write_bytes(b'{"fixture":true}')
        env = {'GLPI_KBZA_RUNTIME_MANIFEST_SHA256': 'f' * 64, 'GLPI_KBZA_QUALIFICATION': str(report),
               'GLPI_KBZA_QUALIFICATION_SHA256': SHA(report.read_bytes())}
        self.assertEqual(policy.qualification_options(VERSION, env), {'kbza_runtime_manifest_sha256': 'f' * 64, 'kbza_qualification': report})
        for key in env:
            with self.subTest(key=key), self.assertRaises(ValueError): policy.qualification_options(VERSION, {**env, key: ''})
        report.write_bytes(b'{"fixture":"changed"}')
        with self.assertRaisesRegex(ValueError, 'inspected bytes'): policy.qualification_options(VERSION, env)

    def retention_fixture(self, edition, scope='public'):
        work = self.root / 'checkout'
        packdir = work / 'artifacts/windows-ci/release'
        packdir.mkdir(parents=True, exist_ok=True)
        project = work / 'src/GlpiPilot/GlpiPilot.csproj'
        project.parent.mkdir(parents=True, exist_ok=True)
        project.write_text('<Project><PropertyGroup><Version>5.8.0</Version></PropertyGroup></Project>')
        path = packdir / policy.archive_name(VERSION, edition)
        digest = archive(path, edition, scope=scope)
        env = dict(GITHUB_REPOSITORY='M4D135/GLPI-Pilot', GITHUB_JOB='windows', RUNNER_OS='Windows',
                   GITHUB_SHA=COMMIT, GITHUB_RUN_ID='42', GITHUB_RUN_ATTEMPT='2', GLPI_CI_EVIDENCE_ROOT=str(self.root / 'vault'),
                   GLPI_RETAIN_PATH=str(path))
        return work, path, digest, env

    def test_both_editions_are_retained_only_after_full_public_verification(self):
        for edition in policy.editions(VERSION):
            work, path, digest, env = self.retention_fixture(edition)
            verified = {**policy.public_receipt(path, VERSION, COMMIT, edition), 'sha256': digest}
            with mock.patch.object(storage.policy, 'verify_public_original', return_value=verified) as gate, contextlib.redirect_stdout(io.StringIO()):
                result = storage.retain(work, env)
            gate.assert_called_once_with(path.resolve(), VERSION, COMMIT, edition, env)
            self.assertEqual(result['sha256'], digest)
            self.assertEqual(result['publication_scope'], 'public')
            self.assertEqual(result['distribution'], edition)

    def test_retention_never_seals_a_private_original(self):
        work, _, _, env = self.retention_fixture('PROD', 'private_evaluation')
        with self.assertRaisesRegex(ValueError, 'private evaluation'): storage.retain(work, env)
        self.assertFalse((self.root / 'vault').exists())

    def test_changed_bytes_after_verification_are_not_sealed(self):
        work, path, _, env = self.retention_fixture('PROD')
        checked = {**policy.public_receipt(path, VERSION, COMMIT, 'PROD'), 'sha256': '0' * 64}
        with mock.patch.object(storage.policy, 'verify_public_original', return_value=checked), self.assertRaisesRegex(ValueError, 'after its full verification'):
            storage.retain(work, env)
        self.assertFalse((self.root / 'vault/42/2' / COMMIT / path.name).exists())

    @unittest.skipUnless(os.name == 'posix' and shutil.which('bash'), 'The Bash publication job executes on Ubuntu')
    def test_publisher_rejects_private_zip_before_any_github_or_download_call(self):
        work = self.root / 'publication'
        work.mkdir()
        shutil.copytree(REPO / 'build-tools', work / 'build-tools')
        # The pack tools read the version of the memory engine from its own manifest, as in a real checkout.
        (work / 'tools/kbza').mkdir(parents=True)
        shutil.copy(REPO / 'tools/kbza/upstream.json', work / 'tools/kbza/upstream.json')
        (work / 'tests/ReleasePackChecks').mkdir(parents=True)
        shutil.copy(REPO / 'tests/ReleasePackChecks/test_verify.py', work / 'tests/ReleasePackChecks/test_verify.py')
        (work / 'src/GlpiPilot').mkdir(parents=True)
        (work / 'src/GlpiPilot/GlpiPilot.csproj').write_text('<Project><PropertyGroup><Version>5.8.0</Version></PropertyGroup></Project>')
        (work / 'docs').mkdir()
        (work / 'docs/RELEASE-5.8.0.md').write_text('Synthetic publication fixture. Never published.')
        store = self.root / 'retained/42/2' / COMMIT
        store.mkdir(parents=True)
        digests = {edition: archive(store / policy.archive_name(VERSION, edition), edition, scope='private_evaluation') for edition in policy.editions(VERSION)}
        run, jobs, _, _, log = metadata(digests)
        evidence = work / 'artifacts/published-verification'
        evidence.mkdir(parents=True)
        (evidence / 'run.json').write_text(json.dumps(run))
        (evidence / 'jobs.json').write_text(json.dumps({'jobs': jobs, 'total_count': len(jobs)}))
        (evidence / 'windows-job.log').write_text(log)
        proof = self.root / 'proof.json'
        proof.write_text('{}')
        fakebin = self.root / 'bin'
        fakebin.mkdir()
        calls = self.root / 'forbidden-network-calls'
        for command in ('gh', 'curl'):
            path = fakebin / command
            path.write_text('#!/bin/sh\nprintf "%s\\n" "$*" >> "$GLPI_TEST_CALL_LOG"\nexit 97\n')
            path.chmod(0o700)
        env = {**os.environ, 'PATH': str(fakebin) + os.pathsep + os.environ['PATH'], 'GH_TOKEN': 'synthetic-fixture',
               'GITHUB_REPOSITORY': 'M4D135/GLPI-Pilot', 'GITHUB_SHA': COMMIT, 'QUALIFIED_RUN_ID': '42', 'QUALIFIED_RUN_ATTEMPT': '2',
               'EXPECTED_PROD_SHA256': digests['PROD'], 'EXPECTED_LIGHT_SHA256': digests['PROD-LIGHT'],
               'GLPI_CI_EVIDENCE_ROOT': str(self.root / 'retained'), 'GLPI_TEST_CALL_LOG': str(calls),
               'GLPI_KBZA_RUNTIME_MANIFEST_SHA256': 'f' * 64, 'GLPI_KBZA_QUALIFICATION': str(proof),
               'GLPI_KBZA_QUALIFICATION_SHA256': SHA(proof.read_bytes())}
        result = subprocess.run(['bash', 'build-tools/publish-release.sh'], cwd=work, env=env, text=True, capture_output=True, timeout=30)
        self.assertNotEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn('private evaluation', result.stderr)
        self.assertFalse(calls.exists(), 'Private kernel rejection must precede every GitHub write and every model download.')


if __name__ == '__main__':
    unittest.main()
