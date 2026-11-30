"""Prove capture tests reject removed guards without editing production files."""
from __future__ import annotations

import json
import os
from pathlib import Path
import subprocess
import sys

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent.parent
OUT = HERE / 'artifacts' / 'mutations'
ENV = dict(os.environ, DOTNET_CLI_TELEMETRY_OPTOUT='1', DOTNET_NOLOGO='1')


def run(argv, timeout=120):
    result = subprocess.run(argv, cwd=ROOT, env=ENV, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                            creationflags=subprocess.CREATE_NO_WINDOW, timeout=timeout)
    return result.returncode, result.stdout.decode('utf-8', errors='replace')


def main():
    source = (ROOT / 'src/UsageBar/ClaudeCapture.cs').read_text(encoding='utf-8')
    cases = [
        ('total-watchdog', 'write.Wait(remaining)', 'write.Wait(-1)',
         'test_total_watchdog_survives_a_blocked_synchronous_filesystem_open'),
        ('receipt-order', 'previous >= captured', 'false',
         'test_delayed_older_writer_cannot_roll_back_a_newer_capture_or_empty_report'),
        ('input-cap', 'MaxInputBytes = 64 * 1024;', 'MaxInputBytes = 64 * 1024 + 1;',
         'test_malformed_oversized_and_invalid_utf8_preserve_the_good_report'),
        ('utf8-validation', '_ = new UTF8Encoding(false, true).GetCharCount(bytes);', '',
         'test_malformed_oversized_and_invalid_utf8_preserve_the_good_report'),
    ]
    results = []
    for name, old, new, test in cases:
        if source.count(old) != 1:
            raise RuntimeError(f'{name}: mutation anchor changed')
        directory = OUT / name
        directory.mkdir(parents=True, exist_ok=True)
        mutated = directory / 'ClaudeCapture.cs'
        mutated.write_text(source.replace(old, new), encoding='utf-8')
        code, build = run(['dotnet', 'build', str(HERE / 'CaptureHarness.csproj'),
                           f'-p:ArtifactsPath={directory / "build"}', f'-p:CaptureSource={mutated}',
                           f'-p:RestoreSources={HERE / "offline-packages"}'])
        if code != 0:
            raise RuntimeError(f'{name}: build failed, not a valid mutation check\n{build}')
        executable = directory / 'build/bin/CaptureHarness/debug/CaptureHarness.exe'
        code, output = run([sys.executable, str(HERE / 'verify_capture.py'), '--exe', str(executable),
                            f'CaptureTests.{test}'], timeout=45)
        caught = code != 0 and 'FAILED (' in output
        result = dict(mutation=name, caught=caught, test=test, exit=code, output=output)
        results.append(result)
        print(f'{name}: {"caught" if caught else "NOT CAUGHT"}', flush=True)
    (OUT / 'evidence.json').write_text(json.dumps(results, indent=2), encoding='utf-8')
    return 0 if all(item['caught'] for item in results) else 1


if __name__ == '__main__':
    sys.exit(main())
