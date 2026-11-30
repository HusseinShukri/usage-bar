"""Headless isolated transport checks. No installs; no real auth/config inheritance."""
import argparse
import ctypes
from ctypes import wintypes
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import uuid

HERE = Path(__file__).resolve().parent
parser = argparse.ArgumentParser()
parser.add_argument("--output", required=True, type=Path)
parser.add_argument("--case", default="all")
parser.add_argument("--no-build", action="store_true")
parser.add_argument("--aot", action="store_true")
parser.add_argument("--smoke-exe", type=Path, help="Explicit native codex.exe; fresh empty file-only home")
parser.add_argument("--fault-launch", action="store_true", help="Post-creation failure in scratch source only")
parser.add_argument("--fault-red", action="store_true", help="Fault test without injection; expected assertion failure")
parser.add_argument("--transport-source", type=Path, help="Isolated source copy for guard mutation checks")
args = parser.parse_args()
root = args.output.resolve()
repo = HERE.parent.parent
if root == repo or repo in root.parents:
    parser.error("--output must be outside the repository")
root.mkdir(parents=True, exist_ok=True)
dotnet = shutil.which("dotnet")
if not dotnet:
    raise SystemExit("dotnet SDK is required; no install is attempted")
flags = getattr(subprocess, "CREATE_NO_WINDOW", 0)
transcript = []

def call(command, env=None, timeout=120):
    try:
        done = subprocess.run([str(x) for x in command], cwd=HERE, env=env,
                              creationflags=flags, capture_output=True, text=True, timeout=timeout)
    except subprocess.TimeoutExpired as error:
        output = error.stdout or b""
        output = output.decode(errors="replace") if isinstance(output, bytes) else output
        transcript.append(output + "\nRUNNER TIMEOUT\n")
        (root / "last-output.txt").write_text("".join(transcript), encoding="utf-8")
        print(output)
        raise
    transcript.append(done.stdout + done.stderr)
    (root / "last-output.txt").write_text("".join(transcript), encoding="utf-8")
    print(done.stdout, end="")
    print(done.stderr, end="", file=sys.stderr)
    return done

source = args.transport_source.resolve() if args.transport_source else repo / "src/UsageBar"
if args.fault_launch:
    source = root / "fault-source"
    source.mkdir(exist_ok=True)
    for name in ("CodexUsage.cs", "OwnedCliProcess.cs"):
        shutil.copyfile(repo / "src/UsageBar" / name, source / name)
    target = source / "OwnedCliProcess.cs"
    content = target.read_text(encoding="utf-8")
    anchor = "            using var thread = new SafeFileHandle(info.Thread, ownsHandle: true);"
    if content.count(anchor) != 1:
        raise SystemExit("Fault injection anchor no longer unique; inspect current source")
    injection = r'''
            // Test-only fault in a scratch copy, never the production source.
            if (File.Exists(Path.Combine(workingDirectory, "inject-launch-failure")))
            {
                var faultTimer = Stopwatch.StartNew();
                while (!File.Exists(Path.Combine(workingDirectory, "grandchild.pid")) && faultTimer.ElapsedMilliseconds < 4000) Thread.Sleep(10);
                throw new IOException("Injected post-creation failure.");
            }'''
    target.write_text(content.replace(anchor, anchor + injection), encoding="utf-8")

artifacts = root / "artifacts"
props = ["-p:TransportDirectory=" + str(source)]
if args.fault_launch or args.fault_red:
    props += ["-p:InjectedLaunchFailure=true"]
    args.case = "injected-launch-failure"
# Only the tiny harness/fixture is built; never a solution or the app build.
buildenv = os.environ.copy()
(root / "build-tmp").mkdir(exist_ok=True)
for key in ("TEMP", "TMP", "TMPDIR"):
    buildenv[key] = str(root / "build-tmp")
installer = Path(os.environ.get("ProgramFiles(x86)", "C:/Program Files (x86)")) / "Microsoft Visual Studio/Installer"
buildenv["PATH"] = str(installer) + os.pathsep + buildenv.get("PATH", "")
# Local-only restore: SDK/AOT packages must already be cached. No downloads.
empty_source = root / "empty-package-source"
empty_source.mkdir(exist_ok=True)
if not args.no_build:
    common = ["-c", "Release", "--artifacts-path", artifacts, "--disable-build-servers", "-nr:false", "-m:1", "-p:NuGetAudit=false", "--source", empty_source]
    done = call([dotnet, "build", HERE / "Fixture/Fixture.csproj", *common], env=buildenv)
    if done.returncode:
        raise SystemExit(done.returncode)
    if args.aot:
        done = call([dotnet, "publish", HERE / "Harness.csproj", *common, "-r", "win-x64", "--self-contained", "true", "-p:PublishAot=true", "-o", root / "native", *props], env=buildenv, timeout=180)
    else:
        done = call([dotnet, "build", HERE / "Harness.csproj", *common, *props], env=buildenv)
    if done.returncode:
        raise SystemExit(done.returncode)
peer = artifacts / "bin/Fixture/release/codex.exe"
harness = root / "native/CodexTransportHarness.exe" if args.aot else artifacts / "bin/Harness/release/CodexTransportHarness.exe"
# Fresh owned empty environment on EVERY invocation, including smoke reruns.
owned = root / ("owned-home-" + uuid.uuid4().hex)
for part in ("home", "codex", "appdata", "localappdata", "tmp", "neutral"):
    (owned / part).mkdir(parents=True, exist_ok=True)
(owned / "codex/config.toml").write_text("cli_auth_credentials_store = 'file'\n", encoding="utf-8")
env = {key: os.environ[key] for key in ("SystemRoot", "WINDIR", "SystemDrive") if key in os.environ}
env.update(HOME=str(owned / "home"), USERPROFILE=str(owned / "home"), CODEX_HOME=str(owned / "codex"),
           APPDATA=str(owned / "appdata"), LOCALAPPDATA=str(owned / "localappdata"),
           TEMP=str(owned / "tmp"), TMP=str(owned / "tmp"), TMPDIR=str(owned / "tmp"),
           PATH=str(Path(os.environ["SystemRoot"]) / "System32"))
run = root / "run"
run.mkdir(exist_ok=True)
shutil.copytree(peer.parent, run / "peer", dirs_exist_ok=True)

# Read back only synthetic PID records; no process-name search or broad cleanup.
kernel = ctypes.WinDLL("kernel32", use_last_error=True)
kernel.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
kernel.OpenProcess.restype = wintypes.HANDLE
kernel.WaitForSingleObject.argtypes = [wintypes.HANDLE, wintypes.DWORD]
kernel.QueryFullProcessImageNameW.argtypes = [wintypes.HANDLE, wintypes.DWORD, wintypes.LPWSTR, ctypes.POINTER(wintypes.DWORD)]
kernel.CloseHandle.argtypes = [wintypes.HANDLE]
kernel.TerminateProcess.argtypes = [wintypes.HANDLE, wintypes.UINT]

def audit(cleanup=False):
    live = []
    expected = str((run / "peer/codex.exe").resolve()).lower()
    records = list(run.rglob("*.pid"))
    for file in records:
        try:
            pid = int(file.read_text())
        except (ValueError, OSError):
            continue
        handle = kernel.OpenProcess(0x101001, False, pid)
        if not handle:
            continue
        try:
            if kernel.WaitForSingleObject(handle, 0) != 258:
                continue
            buffer = ctypes.create_unicode_buffer(32768)
            length = wintypes.DWORD(len(buffer))
            if not kernel.QueryFullProcessImageNameW(handle, 0, buffer, ctypes.byref(length)):
                raise RuntimeError("Cannot verify an owned fixture process")
            if str(Path(buffer.value).resolve()).lower() == expected:
                live.append(pid)
                if cleanup:
                    kernel.TerminateProcess(handle, 1)
                    kernel.WaitForSingleObject(handle, 3000)
        finally:
            kernel.CloseHandle(handle)
    return {"synthetic_pid_records": len(records), "live_owned_fixture_pids": live}

failed = True
try:
    done = call([harness, run, args.case], env=env, timeout=100)
    code = done.returncode
    lines = (run / "results.txt").read_text().splitlines()
    passed = [line for line in lines if line.startswith("PASS ")]
    failures = [line for line in lines if line.startswith("FAIL ")]
    if not passed and not failures:
        raise RuntimeError("Empty test receipt")
    smoke = None
    if code == 0 and args.smoke_exe:
        exe = args.smoke_exe.resolve()
        if not exe.is_file() or exe.name.lower() != "codex.exe":
            raise SystemExit("--smoke-exe must name an existing native codex.exe")
        smoke_run = call([harness, run, "real-empty", exe, owned / "neutral"], env=env, timeout=20)
        smoke = {"exit_code": smoke_run.returncode, "explicit_empty_home": True,
                 "file_only_credentials": True, "environment_keys": sorted(env),
                 "executable_sha256": hashlib.sha256(exe.read_bytes()).hexdigest()}
        code = smoke_run.returncode
    observed = audit()
    receipt = {"real_core": True, "native_aot": args.aot, "case": args.case,
               "passed": len(passed), "failed": len(failures), "smoke": smoke,
               "process_audit": observed,
               "source_sha256": {name: hashlib.sha256((source / name).read_bytes()).hexdigest() for name in ("CodexUsage.cs", "OwnedCliProcess.cs")}}
    receipt["core_sha256"] = {name: hashlib.sha256((repo / "src/UsageBar.Core" / name).read_bytes()).hexdigest() for name in ("Models.cs", "Parsers.cs")}
    (root / "receipt.json").write_text(json.dumps(receipt, indent=2), encoding="utf-8")
    print("AUDIT", json.dumps(observed))
    failed = bool(code or observed["live_owned_fixture_pids"])
    raise SystemExit(code or (1 if failed else 0))
finally:
    if failed:
        audit(cleanup=True)
