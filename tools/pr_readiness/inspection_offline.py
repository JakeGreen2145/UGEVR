"""Build and run the installed-player inspection fixtures without skipped cases."""
import hashlib
import importlib.util
import os
from pathlib import Path
import shutil
import site
import stat
import subprocess
import sys
import unittest


ARCHIVE = "downloads/BepInEx_win_x64_5.4.23.5.zip"
ARCHIVE_BYTES = 639118
ARCHIVE_SHA256 = "82f9878551030f54657792c0740d9d51a09500eeae1fba21106b0c441e6732c4"
SUITE = "tests/test_inspect_cli.py"
REQUIRED_CASES = {
    "test_loader_product_official_archive",
    "test_loader_product_clean_deployment_and_restore",
    "test_loader_product_deployment_backend_swap",
    "test_loader_product_foreign_payload_before_session",
    "test_loader_product_requires_native_backend_and_consistent_core",
    "test_loader_product_il2cpp_never_selects_mono",
}


def require(value, message):
    if not value:
        raise ValueError(message)


def verify_archive(root):
    path = root / ARCHIVE
    for item in [*reversed(path.parents), path]:
        info = item.lstat()
        require(not item.is_symlink() and
                not getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT,
                "Linked BE5 archive path")
    require(stat.S_ISREG(info.st_mode) and info.st_size == ARCHIVE_BYTES, "Wrong BE5 archive size or file type")
    with path.open("rb") as stream:
        raw = stream.read(ARCHIVE_BYTES + 1)
    require(len(raw) == ARCHIVE_BYTES and hashlib.sha256(raw).hexdigest() == ARCHIVE_SHA256,
            "BE5 archive SHA-256 mismatch")


def external_executable(value, root, filename):
    require(value, f"Missing {filename}")
    path = Path(value)
    require(path.is_absolute() and path.name.lower() == filename and path.is_file() and
            not path.resolve().is_relative_to(root), f"Require reviewed external {filename}")
    return path


def check_yaml(root):
    # Keep the trusted standard library and developer dependency lookup
    # ahead of candidate imports. Do not honor a candidate-local site path.
    for value in [*site.getsitepackages(), site.getusersitepackages()]:
        path = Path(value)
        require(path.is_absolute() and not path.resolve().is_relative_to(root),
                "Candidate-local Python dependency path")
        sys.path.append(str(path))
    import yaml
    require(not Path(yaml.__file__).resolve().is_relative_to(root) and yaml.safe_load("probe: true") == {"probe": True},
            "Working external PyYAML required")
    print("PyYAML " + yaml.__version__, flush=True)


def load_suite(root):
    path = root / SUITE
    spec = importlib.util.spec_from_file_location("ugevr_inspection_fixture", path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    require(not hasattr(module, "load_tests"), "Custom inspection load_tests is not allowed")
    loader = unittest.TestLoader()
    suite = loader.loadTestsFromModule(module)
    collected_ids = {case.id() for group in suite for case in group}
    required_ids = {f"{module.__name__}.Inspect.{name}" for name in REQUIRED_CASES}
    require(not loader.errors and required_ids <= collected_ids,
            "Inspection suite or required loader regression is missing")
    return suite


def require_full_result(result, expected):
    require(expected > 0 and result.testsRun == expected and result.wasSuccessful() and
            not result.skipped and not result.expectedFailures,
            "Failed, empty, incomplete or skipped inspection suite")


def main():
    require(sys.flags.isolated and sys.flags.no_site and sys.dont_write_bytecode and len(sys.argv) == 1,
            "Use python -I -S -B with the protected inspection runner")
    require(os.name == "nt", "Windows with NTFS ACL and junction support required")
    root = Path.cwd().resolve()
    verify_archive(root)
    dotnet = external_executable(shutil.which("dotnet"), root, "dotnet.exe")
    fallback = Path.home() / ".cache/codex-runtimes/codex-primary-runtime/dependencies/native/powershell/pwsh.exe"
    pwsh = external_executable(os.environ.get("UGEVR_TEST_PWSH") or shutil.which("pwsh") or fallback,
                               root, "pwsh.exe")
    check_yaml(root)
    os.environ.update(MSBUILDDISABLENODEREUSE="1", UseSharedCompilation="false",
                      DOTNET_CLI_USE_MSBUILD_SERVER="0", NuGetAudit="false", UGEVR_TEST_PWSH=str(pwsh))
    os.environ["PATH"] = os.pathsep.join((str(dotnet.parent), str(pwsh.parent), os.environ.get("PATH", "")))
    subprocess.run([str(dotnet), "build", "controller/UGEVR.Controller", "-c", "Release", "-p:NuGetAudit=false"],
                   stdin=subprocess.DEVNULL, check=True, timeout=90)
    suite = load_suite(root)
    expected = suite.countTestCases()
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    verify_archive(root)
    require_full_result(result, expected)
    print(f"PASS installed-player inspection tests={result.testsRun} skipped=0 archive={ARCHIVE_SHA256}")


if __name__ == "__main__":
    try:
        main()
    except (ImportError, OSError, ValueError, subprocess.SubprocessError) as error:
        sys.exit(str(error))
