"""Small test archives exercise exact inference inventories without network access."""
import hashlib
import importlib.util
from pathlib import Path
import tempfile
from types import SimpleNamespace
import unittest
from unittest import mock
import zipfile

spec = importlib.util.spec_from_file_location('package_relais', Path(__file__).resolve().parents[2] / 'build-tools/relais_pack.py')
pack = importlib.util.module_from_spec(spec)
spec.loader.exec_module(pack)


class RelaisPackChecks(unittest.TestCase):
    def test_pinned_small_runtime_is_reusable_from_dev_archive_offline(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            binary = b'fixture'
            key = 'bin/llama-completion.exe'
            with zipfile.ZipFile(root / 'dev.zip', 'x') as z:
                z.writestr('wad/relais/' + key, binary)
                z.writestr('wad/sources/README.md', 'other unrelated item')
            with mock.patch.object(pack, 'runtime_hashes', return_value={key: hashlib.sha256(binary).hexdigest()}):
                args = SimpleNamespace(output=root / 'ready', from_directory=None, from_pack=root / 'dev.zip')
                pack.runtime(args)
                self.assertEqual((args.output / key).read_bytes(), binary)
                (args.output / key).write_bytes(b'changed')
                with self.assertRaisesRegex(ValueError, 'runtime contents'):
                    pack.runtime(args)

    def test_dev_archive_rejects_an_extra_model_without_extracting_partial_files(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            with zipfile.ZipFile(root / 'dev.zip', 'x') as z:
                z.writestr('wad/relais/models/extra.gguf', b'fake')
            args = SimpleNamespace(output=root / 'ready', from_directory=None, from_pack=root / 'dev.zip')
            with self.assertRaisesRegex(ValueError, 'DEV pack'):
                pack.runtime(args)
            self.assertFalse(args.output.exists())

    def test_optional_model_rejects_runtime_or_missing_notices(self):
        with tempfile.TemporaryDirectory() as folder:
            fn = Path(folder) / pack.MODEL_ZIP
            with zipfile.ZipFile(fn, 'x') as z:
                z.writestr(pack.MODEL_MEMBER, b'fake')
                z.writestr('wad/relais/bin/extra.exe', b'fake')
            with self.assertRaisesRegex(ValueError, 'archive members'):
                pack.verify_model(fn)

    def test_entire_weightless_tree_includes_native_licenses_and_non_executable_model(self):
        keys = set(pack.runtime_hashes())
        self.assertIn('bin/LICENSE-LLVM-OpenMP', keys)
        self.assertIn('licenses/llama.cpp-MIT.txt', keys)
        self.assertIn('decision/licenses/LICENSE', keys)
        self.assertEqual({k for k in keys if k.startswith('graphics/')}, {'graphics/ggml-vulkan.dll'})
        self.assertIn('decision/runtime/openvino_intel_npu_plugin.dll', keys)
        self.assertIn('decision/intent.bin', keys)
        self.assertFalse(any(k.endswith('.gguf') for k in keys))
        self.assertTrue(all(k in ('bin/llama-completion.exe', 'bin/llama-server.exe') for k in keys if k.endswith('.exe')))
        self.assertEqual({k for k in keys if k.startswith('bin/llama-server')}, {'bin/llama-server.exe', 'bin/llama-server-impl.dll'})
        self.assertEqual({k[4:] for k in keys if k.startswith('bin/')}, set(pack.LLAMA_FILES) | {'ggml-cpu-' + c + '.dll' for c in pack.LLAMA_CPUS})
