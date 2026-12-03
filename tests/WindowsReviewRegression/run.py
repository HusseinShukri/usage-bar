"""Offline Windows regression runner. Requires the existing private-desktop helper.
Usage: python run.py --scratch <unique-owned-dir> --evidence <dir> --config <local-nuget.config> --label red-close close
"""
import argparse
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import sys

p = argparse.ArgumentParser()
p.add_argument('--scratch', required=True)
p.add_argument('--evidence', required=True)
p.add_argument('--config', required=True)
p.add_argument('--label', required=True)
p.add_argument('--helper', default=str(Path.home() / 'AppData/Local/hermes/skills/software-development/private-desktop-testing/scripts/sandbox.py'))
p.add_argument('scenarios', nargs='+')
a = p.parse_args()
root = Path(__file__).resolve().parents[2]
art = Path(a.scratch).resolve() / 'artifacts'
out = Path(a.evidence).resolve() / a.label
out.mkdir(parents=True, exist_ok=True)
config = Path(a.config).resolve()
# Reject remote sources; all restore work must stay offline.
if 'http:' in config.read_text() or 'https:' in config.read_text():
    raise SystemExit('Only existing local NuGet sources are allowed')
project = Path(__file__).with_name('WindowsReviewRegression.csproj')
cmd = ['dotnet', 'build', str(project), '-c', 'Release', '-p:Platform=x64', f'-p:ArtifactsPath={art}', '--configfile', str(config), '-p:NuGetAudit=false', '--disable-build-servers', '-v:minimal']
r = subprocess.run(cmd, cwd=root, capture_output=True, text=True, timeout=150, creationflags=subprocess.CREATE_NO_WINDOW)
(out / 'build.log').write_text(r.stdout + r.stderr, encoding='utf-8')
(out / 'build-command.json').write_text(json.dumps(cmd, indent=2))
print(r.stdout + r.stderr)
if r.returncode:
    raise SystemExit(r.returncode)
exe = art / 'bin/WindowsReviewRegression/release/WindowsReviewRegression.exe'
if not exe.exists():
    matches = list(art.glob('bin/WindowsReviewRegression/**/WindowsReviewRegression.exe'))
    if len(matches) != 1:
        raise SystemExit(f'Ambiguous harness output: {matches}')
    exe = matches[0]
spec = importlib.util.spec_from_file_location('sandbox', a.helper)
sandbox = importlib.util.module_from_spec(spec)
spec.loader.exec_module(sandbox)
real = Path(os.environ['LOCALAPPDATA']) / 'UsageBar/settings.json'
def snapshot():
    return (real.read_bytes(), real.stat().st_mtime_ns) if real.exists() else None
before = snapshot()
results = []
with sandbox.PrivateDesktop() as desk:
    for scenario in a.scenarios:
        data = Path(a.scratch).resolve() / a.label / scenario
        data.mkdir(parents=True, exist_ok=True)
        result = out / f'{scenario}.json'
        child = desk.spawn(subprocess.list2cmdline([str(exe), scenario, str(result)]), env={'USAGEBAR_DIR': str(data), 'USAGEBAR_PRIVATE_TEST': '1'})
        if not child.wait(30):
            child.kill()
            raise SystemExit(f'TIMEOUT: {scenario}')
        if not result.exists():
            raise SystemExit(f'No harness result: {scenario}')
        entry = json.loads(result.read_text(encoding='utf-8-sig'))
        results.append(entry)
        print(json.dumps(entry, indent=2))
        crash = data / 'crash.log'
        if crash.exists():
            (out / f'{scenario}-crash.log').write_bytes(crash.read_bytes())
            entry['passed'] = False
            entry['unexpected_crash_log'] = str(crash)
unchanged = before == snapshot()
summary = {'label': a.label, 'build_exit': r.returncode, 'build': str(exe), 'app_sha256': hashlib.sha256(exe.with_name('UsageBar.dll').read_bytes()).hexdigest(), 'real_settings_unchanged': unchanged, 'results': results}
(out / 'summary.json').write_text(json.dumps(summary, indent=2), encoding='utf-8')
if not unchanged:
    raise SystemExit('Real settings changed during run; no passing claim')
raise SystemExit(0 if all(x['passed'] for x in results) else 1)
