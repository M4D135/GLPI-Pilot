"""Versioned release inventory and public-only checks shared by the publication tools.

PrivateKnowledgeEvaluation remains a build/qualification mode. Nothing in this
module grants permission to retain or promote a private KBZA distribution publicly.
"""
from __future__ import annotations
import argparse
import hashlib
import importlib.util
import json
import pathlib
import re
import zipfile

HERE = pathlib.Path(__file__).resolve().parent
LEGACY_EDITIONS = ('PROD-LIGHT',)
COMPLETE_EDITIONS = ('PROD', 'PROD-LIGHT')
MODEL_ARCHIVE = 'GLPI-Pilot-Relais-Qwen3.5-2B-Q4_K_M.zip'
RETENTION_STEPS = {
    'PROD': 'Conserver le pack PROD Windows (runtime WebView2 inclus)',
    'PROD-LIGHT': 'Conserver le pack PROD-LIGHT Windows (sans runtime WebView2)',
}
STARTUP_STEPS = {
    edition: 'Démarrer les vrais EXE, vérifier le zoom et le PDF · ' + edition
    for edition in COMPLETE_EDITIONS
}


def version(value):
    if not isinstance(value, str) or not re.fullmatch(r'\d+\.\d+\.\d+', value):
        raise ValueError('Invalid release version')
    return tuple(map(int, value.split('.')))


def complete_knowledge(value):
    return version(value) >= (5, 8, 0)


def editions(value):
    return COMPLETE_EDITIONS if complete_knowledge(value) else LEGACY_EDITIONS


def model_archive(value):
    return MODEL_ARCHIVE if (5, 0, 0) <= version(value) < (5, 8, 0) else ''


def archive_name(value, edition):
    if edition not in editions(value):
        raise ValueError('Edition is not part of this release inventory')
    return f'GLPI-Pilot_{value}_{edition}_Windows-x64.zip'


def archive_limit(value):
    return 2 * 1024**3 if complete_knowledge(value) else 768 * 1024**2


def checked_digests(value, digests):
    if not isinstance(digests, dict) or set(digests) != set(editions(value)):
        raise ValueError('An independently inspected digest is required for every release edition')
    if any(not isinstance(item, str) or not re.fullmatch(r'[0-9a-f]{64}', item) for item in digests.values()):
        raise ValueError('Invalid inspected archive SHA-256')
    if len(set(digests.values())) != len(digests):
        raise ValueError('Different edition archives cannot have the same inspected digest')
    return digests


def _read_json(archive, name, limit):
    entry = archive.getinfo(name)
    if entry.file_size > limit:
        raise ValueError('Release metadata exceeds its size limit')
    return json.loads(archive.read(entry))


def public_receipt(path, value, commit, edition):
    """Fail early on private/mislabeled originals; full payload verification follows.

    A successful metadata check is deliberately not a redistribution permission.
    The canonical KBZA verifier must also admit the exact public inventory.
    """
    if edition not in editions(value) or not re.fullmatch(r'[0-9a-f]{40}', commit):
        raise ValueError('Invalid public original identity')
    path = pathlib.Path(path)
    if not 0 < path.stat().st_size <= archive_limit(value):
        raise ValueError('Public archive exceeds the application updater capacity')
    with zipfile.ZipFile(path) as archive:
        info = _read_json(archive, 'wad/version.json', 32768)
        if (info.get('version'), info.get('source_commit'), info.get('distribution')) != (value, commit, edition):
            raise ValueError('Public original belongs to another build or edition')
        if not complete_knowledge(value):
            return {}
        if info.get('publication_scope') != 'public' or info.get('contains_chat_weights') is not False:
            raise ValueError('A private evaluation pack or chat weights cannot enter public publication')
        entry = archive.getinfo('wad/knowledge/manifest.json')
        if entry.file_size > 8 * 1024 * 1024:
            raise ValueError('Knowledge manifest is oversized')
        raw = archive.read(entry)
        manifest = json.loads(raw)
        identity = hashlib.sha256(raw).hexdigest()
        if (info.get('knowledge_pack') != 'glpi-knowledge-pack/1' or info.get('knowledge_manifest_sha256') != identity
                or manifest.get('schema') != 'glpi-knowledge-pack/1'
                or any(manifest.get(field) is not True for field in ('complete', 'kbzaWindowsQualified', 'publicationAllowed'))
                or any(manifest.get(field) is not False for field in ('containsChatWeights', 'containsUserData'))):
            raise ValueError('Complete, qualified and publicly redistributable knowledge is required')
        return {'distribution': edition, 'publication_scope': 'public', 'knowledge_manifest_sha256': identity,
                'executable_sha256': info.get('executable_sha256', '')}


def qualification_options(value, env):
    """Require the independently inspected Windows proof in a public 5.8 path."""
    if complete_knowledge(value):
        pin = env.get('GLPI_KBZA_RUNTIME_MANIFEST_SHA256', '')
        report_hash = env.get('GLPI_KBZA_QUALIFICATION_SHA256', '')
        report = pathlib.Path(env.get('GLPI_KBZA_QUALIFICATION', ''))
        if not re.fullmatch(r'[0-9a-f]{64}', pin) or not re.fullmatch(r'[0-9a-f]{64}', report_hash):
            raise ValueError('The approved runtime and inspected qualification report SHA-256 are required')
        if report.is_symlink() or not report.is_file() or report.stat().st_size > 8 * 1024 * 1024:
            raise ValueError('The bounded, plain qualification report is missing')
        with report.open('rb') as stream:
            if hashlib.file_digest(stream, 'sha256').hexdigest() != report_hash:
                raise ValueError('The Windows qualification report differs from the inspected bytes')
        return {'kbza_runtime_manifest_sha256': pin, 'kbza_qualification': report}
    return {}


def verify_public_original(path, value, commit, edition, env):
    """The public retainer has no private-evaluation escape hatch.

    Current pinned KBZA sources remain private: verify-release-packs calls the
    canonical knowledge verifier with public_release=True and rejects them even
    if someone edits publication_scope/publicationAllowed in a ZIP.
    """
    receipt = public_receipt(path, value, commit, edition)
    options = qualification_options(value, env)
    spec = importlib.util.spec_from_file_location('public_release_verifier', HERE / 'verify-release-packs.py')
    checker = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(checker)
    checked = checker.verify_pack(pathlib.Path(path), value, commit, edition, private_evaluation=False, **options)
    return {**receipt, 'sha256': checked['sha256']}


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('command', choices=('editions', 'model'))
    parser.add_argument('version')
    args = parser.parse_args()
    if args.command == 'editions':
        print('\n'.join(editions(args.version)))
    elif model_archive(args.version):
        print(model_archive(args.version))
