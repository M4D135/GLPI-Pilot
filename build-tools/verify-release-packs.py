#!/usr/bin/env python3
"""Inspect original pack bytes without extraction or executing a packaged file."""
from __future__ import annotations
import argparse
import hashlib
import importlib.util
import json
import pathlib
import re
import stat
import zipfile

_spec = importlib.util.spec_from_file_location('relais_pack', pathlib.Path(__file__).with_name('relais_pack.py'))
relais = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(relais)
_knowledge_spec = importlib.util.spec_from_file_location('knowledge_pack', pathlib.Path(__file__).with_name('knowledge_pack.py'))
knowledge = importlib.util.module_from_spec(_knowledge_spec)
_knowledge_spec.loader.exec_module(knowledge)

EDITIONS = ('PROD-LIGHT',)


def digest(stream) -> str:
    value = hashlib.sha256()
    for block in iter(lambda: stream.read(1024 * 1024), b''):
        value.update(block)
    return value.hexdigest()


def checked_path(name: str) -> str:
    if not name or name.startswith('/') or '\\' in name or ':' in name or any(ord(c) < 32 for c in name):
        raise ValueError('Unsafe archive or manifest path')
    parts = name.rstrip('/').split('/')
    if any(part in ('', '.', '..') or part.endswith((' ', '.')) for part in parts):
        raise ValueError('Non-canonical archive or manifest path')
    return name


def sums(text: str) -> dict[str, str]:
    result = {}
    for line in text.splitlines():
        match = re.fullmatch(r'([0-9a-fA-F]{64})  (.+)', line)
        if not match:
            raise ValueError('Invalid SHA-256 manifest line')
        name = checked_path(match[2])
        if name in result:
            raise ValueError('Duplicate manifest entry')
        result[name] = match[1].lower()
    return result


def verify_pack(path: pathlib.Path, version: str, commit: str, edition: str, *, kbza_runtime_manifest_sha256=None,
                kbza_qualification=None, private_evaluation=False) -> dict:
    with path.open('rb') as stream:
        outer_digest = digest(stream)
    with zipfile.ZipFile(path) as archive:
        items = archive.infolist()
        if len(items) > 50000 or sum(item.file_size for item in items) > 5 * 1024**3:
            raise ValueError('Pack capacity exceeded')
        names, seen = set(), set()
        for item in items:
            name = checked_path(item.filename)
            if name.casefold() in seen or stat.S_ISLNK(item.external_attr >> 16) or item.flag_bits & 1:
                raise ValueError('Duplicate, symlink or encrypted ZIP entry')
            seen.add(name.casefold())
            if item.file_size > 1024**3:
                raise ValueError('Individual ZIP entry is too large')
            if not item.is_dir():
                names.add(name)
        unified = int(version.split('.')[0]) >= 5
        roots = {'GLPI-Pilot.exe', 'wad'} if unified else {'GLPI-Pilot.exe', 'GLPI-Pilot-Admin.exe', 'wad'}
        if {name.split('/')[0] for name in names} != roots:
            raise ValueError('Incorrect pack root or nested artifact wrapper')
        private = {'operator-profile.json', 'sites.csv', 'glpi-pilot.deployment.json', 'workplace.json', 'scheduled-tours.json', 'dispatch-scenario.json', 'technician-preferences.json'}
        if any(pathlib.PurePosixPath(name).name.casefold() in private or name.lower().endswith(('.sqlite', '.sqlite3', '.db', '.glpilibrary.zip', '.relais', '.relais-kb'))
               or re.search(r'(^|/)(?:pack[-_ ]?sites|sites[-_ ]?pack)(?:[./_-]|$)', name, re.I)
               or 'bootstrapstaging' in [part.casefold() for part in pathlib.PurePosixPath(name).parts] for name in names):
            raise ValueError('Operational/private data name found in a public pack')
        manifest = sums(archive.read('wad/SHA256SUMS.txt').decode('utf-8-sig'))
        if set(manifest) != names - {'wad/SHA256SUMS.txt'}:
            raise ValueError('Internal manifest does not cover exactly every packaged file')
        for name, expected in manifest.items():
            with archive.open(name) as stream:
                if digest(stream) != expected:
                    raise ValueError('Internal file digest mismatch: ' + name)
        info = json.loads(archive.read('wad/version.json'))
        if (info.get('version'), info.get('source_commit'), info.get('distribution')) != (version, commit, edition):
            raise ValueError('Version, source commit or distribution mismatch')
        if int(version.split('.')[0]) >= 5:
            expected_runtime = {'wad/relais/' + k: v for k, v in relais.runtime_hashes().items()}
            declared_runtime = {k: v for k, v in manifest.items() if k.startswith('wad/relais/')}
            allowed_weights = {knowledge.BGE_MEMBER} if tuple(map(int, version.split('.'))) >= (5, 8, 0) else set()
            if declared_runtime != expected_runtime or any(name.lower().endswith('.gguf') and name not in allowed_weights for name in names):
                raise ValueError('The Windows inference runtime or weightless application inventory differs from the release lock')
        if tuple(map(int, version.split('.'))) >= (5, 8, 0):
            if info.get('knowledge_pack') != knowledge.SCHEMA or info.get('contains_chat_weights') is not False:
                raise ValueError('The complete knowledge pack must be declared without chat weights')
            if info.get('knowledge_manifest_sha256') != manifest.get(knowledge.MANIFEST):
                raise ValueError('The knowledge manifest identity differs from the packaged receipt')
            if not private_evaluation and info.get('publication_scope') != 'public':
                raise ValueError('A private evaluation pack cannot be promoted to a public release')
            knowledge.verify(path, application=True, kbza_runtime_manifest_sha256=kbza_runtime_manifest_sha256,
                             kbza_qualification=kbza_qualification, require_complete=True, require_windows_qualified=True,
                             public_release=not private_evaluation)
            required = {'wad/web/js/pages/relais-conversations.js', 'wad/web/js/pages/assistant-kbza.js',
                        'wad/web/js/pages/relais-chat-context.js', 'wad/web/js/pages/relais-generation.js',
                        'wad/web/js/pages/library-search-index.js', 'wad/docs/CHATBOT-QUALIFICATION.md'}
            if not required <= names:
                raise ValueError('Conversation, memory, model, ticket index or qualification modules are missing')
        # PROD and DEV carry the fixed WebView2 runtime; PROD-LIGHT relies on the runtime installed on Windows.
        bundled = any(name.startswith('wad/runtime/') for name in names)
        if edition == 'PROD-LIGHT':
            if info.get('webview2_loader') != 'evergreen-installed' or info.get('webview2_runtime') or bundled:
                raise ValueError('Light pack must declare the installed runtime and carry no bundled runtime')
        elif info.get('webview2_loader') != 'bundled-native-x64' or 'wad/runtime/webview2/msedgewebview2.exe' not in names:
            raise ValueError('Complete pack must declare and carry its fixed WebView2 runtime')
        if edition != 'DEV' and any(name.startswith('wad/sources/') for name in names):
            raise ValueError('Only the DEV pack carries the source export')
        executables = [manifest['GLPI-Pilot.exe']]
        if executables[0] != info.get('executable_sha256'):
            raise ValueError('Executable identity mismatch')
        if unified:
            if info.get('operator_profiles') != ['admin','tech','user'] or info.get('admin_executable_sha256'):
                raise ValueError('Missing or inconsistent application profiles')
        else:
            admin = manifest['GLPI-Pilot-Admin.exe']
            if admin == executables[0] or admin != info.get('admin_executable_sha256'):
                raise ValueError('Standard/Admin executable identity mismatch')
            executables.append(admin)
        if tuple(map(int, version.split('.'))) >= (3, 13, 0):
            required = ['css/ergonomics.css', 'js/reading-mode.js', 'js/pages/workspace-widget-reading.js',
                        'js/pages/ticket-control-hub.js', 'js/pages/field-preparation-editor.js', 'js/pages/terrain-tours.js',
                        'css/library-collection.css', 'js/pages/library-collection.js', 'js/pages/data-workspace.js']
            if any('wad/web/' + name not in names for name in required):
                raise ValueError('Missing ergonomics/ticket/collection production module')
            index = archive.read('wad/web/index.html').decode('utf-8')
            if any(style not in index for style in ('css/ergonomics.css', 'css/library-collection.css')):
                raise ValueError('Required styles are not connected to the host page')
            workspace = archive.read('wad/web/js/pages/data-workspace.js').decode('utf-8')
            if 'renderLibraryCollection' not in workspace or "./library-collection.js" not in workspace:
                raise ValueError('Collection menu is not connected to the data workspace')
            if 'wad/docs/Collecte-des-tickets.md' not in names:
                raise ValueError('Collection and private-transfer operating guide is missing')
        if tuple(map(int, version.split('.'))) >= (5, 7, 0):
            required = {
                'wad/web/js/pages/relais-components.js', 'wad/web/js/pages/relais-documents.js',
                'wad/docs/Documents-assistant.md', 'wad/licenses/PdfPig-Apache-2.0.txt', 'wad/licenses/PdfPig-Notices.txt'
            }
            if not required <= names:
                raise ValueError('Missing assistant document module, guide or PDF parser notices')
            for entry in ('wad/web/js/pages/relais.js', 'wad/web/js/pages/assistant-settings.js'):
                if entry not in names or './relais-documents.js' not in archive.read(entry).decode('utf-8'):
                    raise ValueError('Documents are not connected to the assistant and its settings')
        source_count = 0
        if edition == 'DEV':
            source_manifest = 'wad/sources/GLPI-Pilot.sources.json'
            source = json.loads(archive.read(source_manifest))
            if source.get('source_commit') != commit or not re.fullmatch(r'[0-9a-f]{40}', source.get('source_tree', '')):
                raise ValueError('DEV source identity mismatch')
            source_files = {}
            for item in source['files']:
                name = 'wad/sources/' + checked_path(item['path'])
                if name in source_files or manifest.get(name) != item['sha256']:
                    raise ValueError('DEV source manifest does not match original source bytes')
                source_files[name] = item['sha256']
                if item['path'].startswith('web/') and manifest.get('wad/' + item['path']) != item['sha256']:
                    raise ValueError('DEV sources and runtime web content differ')
            if set(source_files) != {name for name in names if name.startswith('wad/sources/')} - {source_manifest}:
                raise ValueError('DEV source coverage is incomplete')
            source_count = len(source_files)
        return {'name': path.name, 'sha256': outer_digest, 'size': path.stat().st_size,
                'version': version, 'source_commit': commit, 'distribution': edition,
                'manifest_files': len(manifest), 'source_files': source_count, 'executables': executables}


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('directory', type=pathlib.Path)
    parser.add_argument('version')
    parser.add_argument('commit')
    parser.add_argument('--output', type=pathlib.Path)
    parser.add_argument('--kbza-runtime-manifest-sha256')
    parser.add_argument('--kbza-qualification', type=pathlib.Path)
    parser.add_argument('--private-evaluation', action='store_true')
    args = parser.parse_args()
    if not re.fullmatch(r'\d+\.\d+\.\d+', args.version) or not re.fullmatch(r'[0-9a-f]{40}', args.commit):
        parser.error('A release version and exact commit are required')
    complete_knowledge = tuple(map(int, args.version.split('.'))) >= (5, 8, 0)
    editions = ('PROD', 'PROD-LIGHT') if complete_knowledge else EDITIONS
    result = [verify_pack(args.directory / f'GLPI-Pilot_{args.version}_{edition}_Windows-x64.zip', args.version, args.commit, edition,
                         kbza_runtime_manifest_sha256=args.kbza_runtime_manifest_sha256,
                         kbza_qualification=args.kbza_qualification, private_evaluation=args.private_evaluation)
              for edition in editions]
    if int(args.version.split('.')[0]) >= 5 and not complete_knowledge:
        model = args.directory / relais.MODEL_ZIP
        result.append({'name': model.name, 'sha256': relais.verify_model(model), 'size': model.stat().st_size,
                       'distribution': 'RELAIS-QWEN3.5-2B', 'gguf_sha256': relais.ASSETS['model'][2]})
    expected = sums((args.directory / 'SHA256SUMS.txt').read_text(encoding='utf-8-sig'))
    if expected != {item['name']: item['sha256'] for item in result}:
        raise ValueError('SHA256SUMS must identify exactly the verified distribution archives')
    report = json.dumps({'packs': result, 'executed_binaries': False}, indent=2) + '\n'
    if args.output:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(report, encoding='utf-8')
    print(report, end='')


if __name__ == '__main__':
    main()
