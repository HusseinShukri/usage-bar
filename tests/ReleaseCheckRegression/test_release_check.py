"""Run only isolated, non-installing PowerShell fragments from release-check.yml.

python test_release_check.py --scratch <owned-parent> --powershell <powershell-or-pwsh>
No network, MSI, UI, registry or real user settings are exercised. Stdlib only.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
import zipfile

WORKFLOW = Path(__file__).resolve().parents[2] / ".github/workflows/release-check.yml"
OPTIONS = None


def step_script(name):
    text = WORKFLOW.read_text(encoding="utf-8")
    block = text.split("      - name: " + name + "\n", 1)[1].split("      - name:", 1)[0]
    return "\n".join(line[10:] for line in block.split("        run: |\n", 1)[1].splitlines()) + "\n"


class ReleaseCheck(unittest.TestCase):
    def setUp(self):
        self.root = Path(tempfile.mkdtemp(prefix="release-case-", dir=OPTIONS.scratch))
        self.dl = self.root / "dl"
        self.dl.mkdir()
        self.env = dict(os.environ)
        self.env.update(TAG="v9.8.7", HOME=str(self.root / "home"),
                        USERPROFILE=str(self.root / "home"),
                        LOCALAPPDATA=str(self.root / "local"), APPDATA=str(self.root / "roaming"),
                        TEMP=str(self.root), TMP=str(self.root), TMPDIR=str(self.root))
        for key in ("GH_TOKEN", "GITHUB_TOKEN", "USAGEBAR_DIR"):
            self.env.pop(key, None)

    def assets(self, omit=()):
        for extension in ("zip", "msi"):
            name = f"UsageBar-9.8.7-win-x64.{extension}"
            asset = self.dl / name
            asset.write_bytes(b"inert synthetic archive " + extension.encode())
            if extension not in omit:
                digest = hashlib.sha256(asset.read_bytes()).hexdigest()
                (self.dl / (name + ".sha256")).write_text(f"{digest}  {name}\n", encoding="ascii")

    def run_fragment(self, script, expected=0):
        path = self.root / "fragment.ps1"
        path.write_text(script, encoding="utf-8-sig", newline="\n")
        command = [OPTIONS.powershell, "-NoLogo", "-NoProfile", "-NonInteractive", "-File", str(path)]
        result = subprocess.run(command, cwd=self.root, env=self.env, capture_output=True,
                                text=True, timeout=30,
                                creationflags=subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0)
        with (Path(OPTIONS.scratch) / "commands.jsonl").open("a", encoding="utf-8") as log:
            log.write(json.dumps({"test": self.id(), "command": command, "returncode": result.returncode,
                                  "stdout": result.stdout, "stderr": result.stderr}) + "\n")
        if expected == 0:
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        else:
            self.assertNotEqual(result.returncode, 0, "unsafe fixture was accepted:\n" + result.stdout + result.stderr)
        return result

    def checksum_script(self):
        return step_script("Check the SHA256 of each file")

    def test_missing_required_sidecars_rejected(self):
        for omitted in (("zip", "msi"), ("zip",), ("msi",)):
            with self.subTest(omitted=omitted):
                for item in self.dl.iterdir():
                    item.unlink()
                self.assets(omit=omitted)
                self.run_fragment(self.checksum_script(), expected=1)

    def test_complete_checksums_accepted(self):
        self.assets()
        self.run_fragment(self.checksum_script())

    def test_corrupt_asset_rejected(self):
        self.assets()
        (self.dl / "UsageBar-9.8.7-win-x64.zip").write_bytes(b"changed after checksum")
        result = self.run_fragment(self.checksum_script(), expected=1)
        self.assertIn("SHA256 is", result.stderr)

    def test_sidecar_cannot_verify_a_different_asset(self):
        self.assets()
        other = self.dl / "UsageBar-9.8.7-win-x64.msi"
        digest = hashlib.sha256(other.read_bytes()).hexdigest()
        (self.dl / "UsageBar-9.8.7-win-x64.zip.sha256").write_text(f"{digest}  {other.name}\n", encoding="ascii")
        result = self.run_fragment(self.checksum_script(), expected=1)
        self.assertIn("Invalid checksum sidecar", result.stderr)

    def test_missing_asset_rejected(self):
        self.assets()
        (self.dl / "UsageBar-9.8.7-win-x64.msi").unlink()
        self.run_fragment(self.checksum_script(), expected=1)

    def test_additional_sidecars_still_verified(self):
        self.assets()
        name = "UsageBar-9.8.7-osx-arm64.zip"
        extra = self.dl / name
        extra.write_bytes(b"additional inert fixture")
        digest = hashlib.sha256(extra.read_bytes()).hexdigest()
        (self.dl / (name + ".sha256")).write_text(f"{digest}  {name}\n", encoding="ascii")
        self.run_fragment(self.checksum_script())
        extra.write_bytes(b"corrupted extra asset")
        self.run_fragment(self.checksum_script(), expected=1)

    def archive_selection_script(self):
        startup = step_script("The exe runs without .NET and without any login")
        selection = "\n".join(line for line in startup.splitlines() if line.strip().startswith("Expand-Archive "))
        self.assertTrue(selection)
        return "$ErrorActionPreference = 'Stop'\n$version = $env:TAG.TrimStart('v')\n" + selection

    def test_portable_selection_ignores_other_platform_and_version_archives(self):
        archives = {
            "UsageBar-9.8.7-win-x64.zip": ("UsageBar.exe", b"correct Windows fixture"),
            "UsageBar-9.8.7-osx-arm64.zip": ("mac-marker.txt", b"not Windows"),
            "UsageBar-9.8.6-win-x64.zip": ("old-marker.txt", b"wrong version"),
        }
        for name, (member, data) in archives.items():
            with zipfile.ZipFile(self.dl / name, "w") as archive:
                archive.writestr(member, data)
        self.run_fragment(self.archive_selection_script())
        self.assertEqual((self.root / "app/UsageBar.exe").read_bytes(), b"correct Windows fixture")
        self.assertEqual([p.name for p in (self.root / "app").iterdir()], ["UsageBar.exe"])

    def test_portable_selection_refuses_a_missing_exact_windows_archive(self):
        with zipfile.ZipFile(self.dl / "UsageBar-9.8.7-osx-arm64.zip", "w") as archive:
            archive.writestr("UsageBar.exe", b"wrong platform must not be selected")
        self.run_fragment(self.archive_selection_script(), expected=1)
        self.assertFalse((self.root / "app/UsageBar.exe").exists())

    def test_installer_selection_ignores_other_msi_assets(self):
        for name in ["UsageBar-9.8.7-win-x64.msi", "UsageBar-9.8.7-win-arm64.msi", "UsageBar-9.8.6-win-x64.msi"]:
            (self.dl / name).write_bytes(b"inert MSI fixture")
        installer = step_script("The installer installs, starts the bar, and uninstalls cleanly")
        selection = "\n".join(line for line in installer.splitlines() if line.strip().startswith("$msi ="))
        self.assertTrue(selection)
        script = "$ErrorActionPreference = 'Stop'\n$version = $env:TAG.TrimStart('v')\n" + selection
        script += "\nif ($msi -is [array] -or (Split-Path $msi -Leaf) -ne 'UsageBar-9.8.7-win-x64.msi') { throw 'Wrong installer selection' }\n"
        self.run_fragment(script)

    def comparison_script(self):
        installer = step_script("The installer installs, starts the bar, and uninstalls cleanly")
        # Execute only the post-version/pre-autostart assertions. Never extract
        # Start-Process, registry setup, MSI invocation or process termination.
        fragment = installer.split('"the bar is running from ', 1)[1].split("\n", 1)[1]
        fragment = fragment.split('# as if "Start at login"', 1)[0]
        for forbidden in ("Start-Process", "Stop-Process", "Set-ItemProperty", "msiexec"):
            self.assertNotIn(forbidden, fragment)
        return "$ErrorActionPreference = 'Stop'\n$dir = Join-Path $PWD 'installed'\n" + fragment

    def binaries(self, installed):
        for directory, content in (("app", b"current portable executable"), ("installed", installed)):
            target = self.root / directory / "UsageBar.exe"
            target.parent.mkdir()
            target.write_bytes(content)

    def test_mismatched_zip_and_msi_executables_rejected(self):
        self.binaries(b"different installed executable")
        result = self.run_fragment(self.comparison_script(), expected=1)
        self.assertIn("ZIP and MSI executables differ", result.stderr)

    def test_identical_zip_and_msi_executables_accepted(self):
        self.binaries(b"current portable executable")
        result = self.run_fragment(self.comparison_script())
        self.assertIn("ZIP and MSI executable SHA256 match", result.stdout)

    def test_comparison_requires_both_executables(self):
        self.binaries(b"current portable executable")
        for directory in ("app", "installed"):
            with self.subTest(missing=directory):
                target = self.root / directory / "UsageBar.exe"
                saved = target.read_bytes()
                target.unlink()
                self.run_fragment(self.comparison_script(), expected=1)
                target.write_bytes(saved)

    def test_comparison_precedes_uninstall_and_keeps_version_assertion(self):
        installer = step_script("The installer installs, starts the bar, and uninstalls cleanly")
        self.assertIn('if ($running -ne $want) { throw', installer)
        compare = installer.index("ZIP and MSI executables differ")
        uninstall = installer.index("'/x'")
        self.assertLess(compare, uninstall)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--scratch", required=True)
    parser.add_argument("--powershell", required=True)
    OPTIONS, rest = parser.parse_known_args()
    scratch = Path(OPTIONS.scratch).resolve()
    scratch.mkdir(parents=True, exist_ok=True)
    OPTIONS.scratch = str(scratch)
    before = hashlib.sha256(WORKFLOW.read_bytes()).hexdigest()
    program = unittest.main(argv=[sys.argv[0], *rest], exit=False)
    result = program.result
    summary = {"tests_run": result.testsRun, "success": result.wasSuccessful(),
               "failures": [(str(test), error) for test, error in result.failures],
               "errors": [(str(test), error) for test, error in result.errors],
               "workflow_sha256": before, "sources_unchanged_during_run": before == hashlib.sha256(WORKFLOW.read_bytes()).hexdigest(),
               "powershell": OPTIONS.powershell,
               "scope": "Only extracted checksum / archive-selection / binary-comparison fragments; inert files and ZIPs in owned scratch; no MSI install, GitHub, network, UI or registry"}
    (scratch / "summary.json").write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8", newline="\n")
    sys.exit(0 if result.wasSuccessful() and summary["sources_unchanged_during_run"] else 1)
