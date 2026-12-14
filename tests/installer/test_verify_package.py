"""Host-free verification guard tests; fixtures contain no real ZIP/server/profile data."""
import importlib.util
import tempfile
import unittest
from pathlib import Path

spec = importlib.util.spec_from_file_location('package_verifier', Path(__file__).with_name('verify-package.py'))
verifier = importlib.util.module_from_spec(spec)
spec.loader.exec_module(verifier)
digest = verifier.digest
safe_path = verifier.safe_path
verify_checksum_sidecar = verifier.verify_checksum_sidecar
verify_manifest_years = verifier.verify_manifest_years
verify_root_files = verifier.verify_root_files


class ServerBuildIdentityTests(unittest.TestCase):
    def setUp(self):
        self.manifest = {'version': '1.2.0', 'commit': 'a' * 40}

    def test_matching_product_version_and_revision_accepts(self):
        verifier.verify_server_build({'version': '1.2.0+' + 'a' * 40}, self.manifest)

    def test_another_product_version_rejects(self):
        with self.assertRaises(AssertionError):
            verifier.verify_server_build({'version': '1.1.0+' + 'a' * 40}, self.manifest)

    def test_another_revision_rejects(self):
        with self.assertRaises(AssertionError):
            verifier.verify_server_build({'version': '1.2.0+' + 'b' * 40}, self.manifest)

    def test_missing_revision_rejects(self):
        with self.assertRaises(AssertionError):
            verifier.verify_server_build({'version': '1.2.0'}, self.manifest)


class ChecksumSidecarTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix='rvt-zip-verifier-')
        self.addCleanup(self.temp.cleanup)
        self.package = Path(self.temp.name) / 'RvtMcp.Setup-v1.1.0-win-x64.zip'
        self.package.write_bytes(b'disposable payload')
        self.sidecar = Path(str(self.package) + '.sha256')
        self.sha256 = digest(self.package.read_bytes())

    def test_matching_sha256_accepts_both_hex_cases(self):
        for value in (self.sha256, self.sha256.lower()):
            with self.subTest(value=value):
                self.sidecar.write_text(f'{value}  {self.package.name}\n', encoding='ascii')
                verify_checksum_sidecar(self.package, self.sha256)

    def test_modified_payload_rejects_checksum(self):
        self.sidecar.write_text(f'{self.sha256}  {self.package.name}', encoding='ascii')
        self.package.write_bytes(b'modified payload')
        with self.assertRaisesRegex(AssertionError, 'checksum mismatch'):
            verify_checksum_sidecar(self.package, digest(self.package.read_bytes()))

    def test_sidecar_for_another_version_rejects_even_with_matching_bytes(self):
        self.sidecar.write_text(f'{self.sha256}  RvtMcp.Setup-v1.0.1-win-x64.zip', encoding='ascii')
        with self.assertRaisesRegex(AssertionError, 'filename/format mismatch'):
            verify_checksum_sidecar(self.package, self.sha256)

    def test_malformed_sidecar_rejects(self):
        for value in ('', self.sha256, f'{self.sha256}  {self.package.name} extra'):
            with self.subTest(value=value):
                self.sidecar.write_text(value, encoding='ascii')
                with self.assertRaises(AssertionError):
                    verify_checksum_sidecar(self.package, self.sha256)

    def test_missing_sidecar_rejects(self):
        with self.assertRaises(FileNotFoundError):
            verify_checksum_sidecar(self.package, self.sha256)


class ArchivePathTests(unittest.TestCase):
    def test_safe_relative_payload_paths(self):
        for name in ('manifest.json', 'server/rvt-mcp.exe', 'plugins/RvtMcp.Plugin.R27.zip'):
            with self.subTest(name=name):
                safe_path(name)

    def test_unsafe_paths_reject(self):
        for name in ('../outside.txt', 'server/../../outside.txt', '/absolute.txt',
                     'C:/outside.txt', 'C:\\outside.txt', '..\\outside.txt'):
            with self.subTest(name=name):
                with self.assertRaises(AssertionError):
                    safe_path(name)


class RootFilesTests(unittest.TestCase):
    def setUp(self):
        self.complete = [
            'install.ps1',
            'install-contract.ps1',
            'uninstall.ps1',
            'uninstall-all.ps1',
            'AGENTS.md',
            'manifest.json',
            'server/rvt-mcp.exe',
            'plugins/RvtMcp.Plugin.R25.zip',
        ]

    def test_complete_root_files_accepts(self):
        verify_root_files(self.complete)

    def test_missing_required_root_file_rejects(self):
        for required in ('install.ps1', 'install-contract.ps1', 'uninstall.ps1',
                         'uninstall-all.ps1', 'AGENTS.md', 'manifest.json'):
            with self.subTest(missing=required):
                entries = [name for name in self.complete if name != required]
                with self.assertRaisesRegex(AssertionError, required.replace('.', r'\.')):
                    verify_root_files(entries)

    def test_nested_copy_does_not_satisfy_root_requirement(self):
        entries = [
            'scripts/install-contract.ps1' if name == 'install-contract.ps1' else name
            for name in self.complete
        ]
        with self.assertRaisesRegex(AssertionError, r'install-contract\.ps1'):
            verify_root_files(entries)


class ManifestYearsTests(unittest.TestCase):
    def _manifest(self):
        years = list(range(2022, 2028))
        return {
            'packedYears': list(years),
            'supportedYears': list(years),
            'plugins': [{'year': y} for y in years],
        }

    def test_valid_packed_and_supported_years_accepts(self):
        verify_manifest_years(self._manifest())

    def test_missing_packed_or_supported_years_rejects(self):
        for key in ('packedYears', 'supportedYears'):
            with self.subTest(missing=key):
                manifest = self._manifest()
                del manifest[key]
                with self.assertRaisesRegex(AssertionError, key):
                    verify_manifest_years(manifest)

    def test_incomplete_packed_or_supported_years_rejects(self):
        for key in ('packedYears', 'supportedYears'):
            with self.subTest(incomplete=key):
                manifest = self._manifest()
                manifest[key] = [2022, 2023, 2024, 2025, 2026]
                with self.assertRaisesRegex(AssertionError, key):
                    verify_manifest_years(manifest)

    def test_non_int_or_non_list_years_rejects(self):
        for bad in (None, '2022-2027', ['2022', 2023, 2024, 2025, 2026, 2027], [True, 2023, 2024, 2025, 2026, 2027]):
            with self.subTest(bad=bad):
                manifest = self._manifest()
                manifest['packedYears'] = bad
                with self.assertRaisesRegex(AssertionError, 'packedYears'):
                    verify_manifest_years(manifest)


if __name__ == '__main__':
    unittest.main()
