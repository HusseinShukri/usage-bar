"""Private-desktop Release --demo RAM/CPU and existing ZIP first-run probes.
No install, no network, no input injection. The before project is a frozen source snapshot.
"""
import argparse
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import zipfile

p = argparse.ArgumentParser()
p.add_argument('--scratch', required=True)
p.add_argument('--evidence', required=True)
p.add_argument('--config', required=True)
p.add_argument('--before-project', required=True)
p.add_argument('--after-exe', required=True)
p.add_argument('--release-zip', required=True)
a = p.parse_args()
scratch = Path(a.scratch).resolve()
evidence = Path(a.evidence).resolve() / 'native-smoke'
evidence.mkdir(parents=True, exist_ok=True)
art = scratch / 'baseline-artifacts'
cmd = ['dotnet', 'build', a.before_project, '-c', 'Release', '-p:Platform=x64', f'-p:ArtifactsPath={art}', '--configfile', a.config, '-p:NuGetAudit=false', '--disable-build-servers', '-v:minimal']
r = subprocess.run(cmd, capture_output=True, text=True, timeout=150, creationflags=subprocess.CREATE_NO_WINDOW)
(evidence / 'before-build.log').write_text(r.stdout + r.stderr)
(evidence / 'before-build-command.json').write_text(json.dumps(cmd, indent=2))
print(r.stdout + r.stderr)
if r.returncode:
    raise SystemExit(r.returncode)
before_exe = art / 'bin/UsageBar/release/UsageBar.exe'
helper = Path.home() / 'AppData/Local/hermes/skills/software-development/private-desktop-testing/scripts/sandbox.py'
spec = importlib.util.spec_from_file_location('sandbox', helper)
sandbox = importlib.util.module_from_spec(spec)
spec.loader.exec_module(sandbox)
real = Path(os.environ['LOCALAPPDATA']) / 'UsageBar/settings.json'
def real_snapshot():
    return (real.read_bytes(), real.stat().st_mtime_ns) if real.exists() else None
original = real_snapshot()
results = {}
resource_body = r'''
if($h -eq [IntPtr]::Zero){ throw 'Missing bar HWND' }
function UbSample($stage){
  $bp = Get-Process -Id __PID__; $bp.Refresh()
  log ((@{stage=$stage; workingSetBytes=$bp.WorkingSet64; privateBytes=$bp.PrivateMemorySize64; cpuSeconds=$bp.TotalProcessorTime.TotalSeconds; width=(width); height=(height)} | ConvertTo-Json -Compress))
}
UbSample 'startup'
foreach($i in 1..12){ [void][T]::PostMessageW($h,0x200,[UIntPtr]::Zero,[IntPtr](20*65536+2)); Start-Sleep -m 25 }
foreach($i in 1..4){
  [void][T]::PostMessageW($h,0x205,[UIntPtr]::Zero,[IntPtr]::Zero); Start-Sleep -m 300
  $panel = [T]::Find('UsageBarPanel','Usage Bar Settings')
  log "panel cycle $i visible=$([T]::IsWindowVisible($panel))"
  [void][T]::PostMessageW($panel,0x100,[UIntPtr][uint64]27,[IntPtr]::Zero); Start-Sleep -m 300
}
UbSample 'after-cycles'
Start-Sleep -Seconds 7
UbSample 'idle-start'
$cpu0 = (Get-Process -Id __PID__).TotalProcessorTime.TotalSeconds
$sw = [Diagnostics.Stopwatch]::StartNew(); Start-Sleep -Seconds 6
$cpu1 = (Get-Process -Id __PID__).TotalProcessorTime.TotalSeconds
log ((@{stage='idle-cpu'; cpuSeconds=($cpu1-$cpu0); elapsedSeconds=$sw.Elapsed.TotalSeconds} | ConvertTo-Json -Compress))
UbSample 'idle-end'
'''
geometry_body = r'''
if($h -eq [IntPtr]::Zero){ throw 'Missing bar HWND' }
log "startup $(width)x$(height)"
foreach($i in 1..70){ [void][T]::PostMessageW($h,0x200,[UIntPtr]::Zero,[IntPtr](20*65536+2)); Start-Sleep -m 30 }
log "hover-expanded $(width)x$(height)"
'''
def run_case(label, exe, seeded, body):
    data = scratch / 'native-data' / label
    data.mkdir(parents=True, exist_ok=False)
    if seeded:
        (data / 'settings.json').write_text(json.dumps({'MotionSpeed': 2, 'AlwaysOpen': True, 'HideInFullscreen': False}))
    with sandbox.PrivateDesktop() as desk:
        child = desk.spawn(subprocess.list2cmdline([str(exe), '--demo']), env={'USAGEBAR_DIR': str(data)})
        output = sandbox.probe(desk, body.replace('__PID__', str(child.pid)), window_class='UsageBarWindow', window_title='Usage Bar', workdir=str(evidence / label), timeout_s=45)
        alive = child.running()
    (evidence / f'{label}.txt').write_text(output, encoding='utf-8')
    good = 'window found on the private desktop: True' in output and 'TIMEOUT' not in output and alive and not (data / 'crash.log').exists()
    results[label] = {'exe': str(exe), 'sha256': hashlib.sha256(Path(exe).read_bytes()).hexdigest(), 'process_alive_after_probe': alive, 'passed': good, 'probe': output}
    print(label, output)
    if not good:
        raise RuntimeError(f'Probe failed: {label}')
run_case('before-resources', before_exe, True, resource_body)
run_case('after-resources', Path(a.after_exe), True, resource_body)
archive = Path(a.release_zip)
expected = archive.with_name(archive.name + '.sha256').read_text().split()[0].lower()
actual = hashlib.sha256(archive.read_bytes()).hexdigest()
if actual != expected:
    raise RuntimeError('Existing release ZIP checksum mismatch')
release_dir = scratch / 'existing-release-zip'
with zipfile.ZipFile(archive) as z:
    if any(Path(n).is_absolute() or '..' in Path(n).parts for n in z.namelist()):
        raise RuntimeError('Unsafe ZIP member')
    z.extractall(release_dir)
executables = list(release_dir.rglob('UsageBar.exe'))
if len(executables) != 1:
    raise RuntimeError(f'Ambiguous release executable: {executables}')
release_exe = executables[0]
run_case('public-v022-fresh', release_exe, False, geometry_body)
run_case('public-v022-seeded', release_exe, True, geometry_body)
summary = {'results': results, 'release_zip_sha256': actual, 'real_settings_unchanged': original == real_snapshot(), 'limits': 'Fresh/seeded release probe reads geometry, not provider identities or pixels; resource comparison is one run per Release build, not a performance improvement claim.'}
(evidence / 'summary.json').write_text(json.dumps(summary, indent=2), encoding='utf-8')
if not summary['real_settings_unchanged']:
    raise SystemExit('Real settings changed during probe; no passing claim')
