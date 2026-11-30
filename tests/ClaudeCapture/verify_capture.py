"""Headless, synthetic-only tests for the real WinExe capture entry point.

Usage: python verify_capture.py --exe C:/absolute/path/to/UsageBar.exe
"""
from __future__ import annotations

import argparse
import concurrent.futures
import contextlib
import ctypes
from ctypes import wintypes
import datetime as dt
import hashlib
import json
import os
from pathlib import Path
import struct
import subprocess
import sys
import tempfile
import threading
import time
import unittest

HERE = Path(__file__).resolve().parent
EXE: Path
REPORT = "claude-usage.json"
OBSERVATIONS: list[dict] = []

KERNEL32 = ctypes.WinDLL("kernel32", use_last_error=True)
KERNEL32.CreateFileW.argtypes = [wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, wintypes.LPVOID,
                                 wintypes.DWORD, wintypes.DWORD, wintypes.HANDLE]
KERNEL32.CreateFileW.restype = wintypes.HANDLE
KERNEL32.CloseHandle.argtypes = [wintypes.HANDLE]
KERNEL32.CloseHandle.restype = wintypes.BOOL
KERNEL32.ReadFile.argtypes = [wintypes.HANDLE, wintypes.LPVOID, wintypes.DWORD,
                              ctypes.POINTER(wintypes.DWORD), wintypes.LPVOID]
KERNEL32.ReadFile.restype = wintypes.BOOL


@contextlib.contextmanager
def owned_handle(path: Path, *, share: int = 0, flags: int = 0, access: int = 0xC0000000):
    handle = KERNEL32.CreateFileW(str(path), access, share, None, 3, flags, None)
    if handle == wintypes.HANDLE(-1).value:
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        yield handle
    finally:
        KERNEL32.CloseHandle(handle)


def read_shared(path: Path) -> bytes:
    with owned_handle(path, share=7, access=0x80000000) as handle:
        data = ctypes.create_string_buffer(4097)
        count = wintypes.DWORD()
        if not KERNEL32.ReadFile(handle, data, len(data), ctypes.byref(count), None):
            raise ctypes.WinError(ctypes.get_last_error())
        return data.raw[:count.value]


class Overlapped(ctypes.Structure):
    _fields_ = [("internal", ctypes.c_size_t), ("internal_high", ctypes.c_size_t),
                ("offset", wintypes.DWORD), ("offset_high", wintypes.DWORD), ("event", wintypes.HANDLE)]


KERNEL32.CreateEventW.argtypes = [wintypes.LPVOID, wintypes.BOOL, wintypes.BOOL, wintypes.LPCWSTR]
KERNEL32.CreateEventW.restype = wintypes.HANDLE
KERNEL32.DeviceIoControl.argtypes = [wintypes.HANDLE, wintypes.DWORD, wintypes.LPVOID, wintypes.DWORD,
                                    wintypes.LPVOID, wintypes.DWORD, ctypes.POINTER(wintypes.DWORD),
                                    ctypes.POINTER(Overlapped)]
KERNEL32.DeviceIoControl.restype = wintypes.BOOL
KERNEL32.CancelIoEx.argtypes = [wintypes.HANDLE, ctypes.POINTER(Overlapped)]
KERNEL32.WaitForSingleObject.argtypes = [wintypes.HANDLE, wintypes.DWORD]
KERNEL32.WaitForSingleObject.restype = wintypes.DWORD


@contextlib.contextmanager
def blocking_oplock(path: Path):
    """Hold a real local filesystem open, not an injectable test-only delay."""
    with owned_handle(path, share=7, flags=0x40000000) as handle:
        event = KERNEL32.CreateEventW(None, True, False, None)
        request = Overlapped(event=event)
        count = wintypes.DWORD()
        try:
            ok = KERNEL32.DeviceIoControl(handle, 0x00090000, None, 0, None, 0,
                                          ctypes.byref(count), ctypes.byref(request))
            if not ok and ctypes.get_last_error() != 997:  # ERROR_IO_PENDING
                raise ctypes.WinError(ctypes.get_last_error())
            yield event
        finally:
            KERNEL32.CancelIoEx(handle, ctypes.byref(request))
            KERNEL32.WaitForSingleObject(event, 2000)
            KERNEL32.CloseHandle(event)


class CaptureTests(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory(prefix="usagebar-capture-")
        self.addCleanup(scratch.cleanup)
        self.directory = Path(scratch.name)
        self.env = {key: value for key, value in os.environ.items()
                    if key.upper() in {"SYSTEMROOT", "WINDIR", "SYSTEMDRIVE", "DOTNET_ROOT"}}
        self.env.update(USAGEBAR_DIR=str(self.directory), DOTNET_CLI_TELEMETRY_OPTOUT="1",
                        USERPROFILE=str(self.directory / 'home'), HOME=str(self.directory / 'home'),
                        APPDATA=str(self.directory / 'roaming'), LOCALAPPDATA=str(self.directory / 'local'),
                        PROGRAMDATA=str(self.directory / 'program-data'),
                        TEMP=str(self.directory), TMP=str(self.directory),
                        PSModuleAnalysisCachePath=str(self.directory / 'powershell-module-cache'))

    def run_capture(self, payload: bytes):
        before = dt.datetime.now(dt.timezone.utc)
        start = time.perf_counter()
        result = subprocess.run([str(EXE), "--claude-statusline"], input=payload,
                                stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                                env=self.env, creationflags=subprocess.CREATE_NO_WINDOW, timeout=4)
        elapsed = time.perf_counter() - start
        OBSERVATIONS.append(dict(test=self._testMethodName, exit=result.returncode,
                                 elapsed_ms=round(elapsed * 1000, 2)))
        self.assertLess(elapsed, 3.4, "capture exceeded budget plus normal startup")
        self.assertEqual(b"", result.stderr)
        self.assertEqual(b"", result.stdout)
        return result, before

    def test_entrypoint_is_a_native_gui_subsystem_executable(self):
        image = EXE.read_bytes()
        pe = struct.unpack_from('<I', image, 0x3c)[0]
        self.assertEqual(b'PE\0\0', image[pe:pe + 4])
        optional = pe + 24
        self.assertEqual(2, struct.unpack_from('<H', image, optional + 68)[0], 'WinExe must not create a console')

    def test_malformed_oversized_and_invalid_utf8_preserve_the_good_report(self):
        good = b'{"rate_limits":{"five_hour":{"used_percentage":33}}}'
        self.assertEqual(0, self.run_capture(good)[0].returncode)
        previous = (self.directory / REPORT).read_bytes()
        cases = [b'', b'{', b'{"rate_limits":', b'[]', b'null', b'12',
                 b'{}' + b' ' * (65537 - 2), b'{"ignored":"\xff"}']
        for payload in cases:
            with self.subTest(size=len(payload), prefix=payload[:20]):
                result, _ = self.run_capture(payload)
                self.assertNotEqual(0, result.returncode)
                self.assertEqual(previous, (self.directory / REPORT).read_bytes())

    def test_exactly_64k_and_valid_empty_replace_previous_numbers(self):
        self.assertEqual(0, self.run_capture(b'{"rate_limits":{"five_hour":{"used_percentage":33}}}')[0].returncode)
        for payload in [b'{}' + b' ' * (65536 - 2), b'{"rate_limits":null}',
                        b'{"rate_limits":{}}', b'{"context_window":{"used_percentage":87}}',
                        b'{"rate_limits":{"five_hour":{"used_percentage":"42"},"seven_day":{"used_percentage":-1},"spend_limit":{"used_percentage":-1}}}']:
            with self.subTest(prefix=payload[:80]):
                self.assertEqual(0, self.run_capture(payload)[0].returncode)
                self.assertEqual({}, json.loads((self.directory / REPORT).read_bytes())["rate_limits"])

    def test_held_open_stdin_cannot_keep_capture_alive_or_replace_the_report(self):
        self.assertEqual(0, self.run_capture(b'{"rate_limits":{"five_hour":{"used_percentage":22}}}')[0].returncode)
        previous = (self.directory / REPORT).read_bytes()
        for prefix in [b'', b'{"rate_limits":', b'{}']:
            with self.subTest(prefix=prefix):
                start = time.perf_counter()
                process = subprocess.Popen([str(EXE), "--claude-statusline"], stdin=subprocess.PIPE,
                                           stdout=subprocess.PIPE, stderr=subprocess.PIPE, env=self.env,
                                           creationflags=subprocess.CREATE_NO_WINDOW)
                try:
                    process.stdin.write(prefix)
                    process.stdin.flush()
                    try:
                        code = process.wait(timeout=3.4)
                    except subprocess.TimeoutExpired:
                        self.fail("held-open synchronous stdin outlived total watchdog")
                    elapsed = time.perf_counter() - start
                    OBSERVATIONS.append(dict(test=self._testMethodName, prefix=prefix.decode(), exit=code,
                                             elapsed_ms=round(elapsed * 1000, 2)))
                    self.assertNotEqual(0, code)
                    self.assertLess(elapsed, 3.4)
                    self.assertEqual(previous, (self.directory / REPORT).read_bytes())
                    self.assertEqual(b'', process.stdout.read())
                    self.assertEqual(b'', process.stderr.read())
                finally:
                    if process.poll() is None:
                        process.kill()
                    process.wait(timeout=2)
                    process.stdin.close()
                    process.stdout.close()
                    process.stderr.close()

    def test_delayed_older_writer_cannot_roll_back_a_newer_capture_or_empty_report(self):
        for newer in [b'{"rate_limits":{"seven_day":{"used_percentage":77}}}', b'{}']:
            with self.subTest(newer=newer):
                older = subprocess.Popen([str(EXE), "--claude-statusline"], stdin=subprocess.PIPE,
                                         stdout=subprocess.PIPE, stderr=subprocess.PIPE, env=self.env,
                                         creationflags=subprocess.CREATE_NO_WINDOW)
                try:
                    older.stdin.write(b'{"rate_limits":{"five_hour":')
                    older.stdin.flush()
                    time.sleep(0.25)
                    self.assertEqual(0, self.run_capture(newer)[0].returncode)
                    newest = (self.directory / REPORT).read_bytes()
                    stdout, stderr = older.communicate(b'{"used_percentage":11}}}', timeout=3.4)
                    self.assertEqual(0, older.returncode)
                    self.assertEqual(b'', stdout)
                    self.assertEqual(b'', stderr)
                    self.assertEqual(newest, (self.directory / REPORT).read_bytes(), "delayed receipt rolled back a newer report")
                finally:
                    if older.poll() is None:
                        older.kill()
                    older.wait(timeout=2)
                    for stream in [older.stdin, older.stdout, older.stderr]:
                        stream.close()

    def test_capture_time_is_entry_receipt_not_stdin_completion(self):
        process = subprocess.Popen([str(EXE), "--claude-statusline"], stdin=subprocess.PIPE,
                                   stdout=subprocess.PIPE, stderr=subprocess.PIPE, env=self.env,
                                   creationflags=subprocess.CREATE_NO_WINDOW)
        try:
            process.stdin.write(b'{')
            process.stdin.flush()
            time.sleep(0.4)
            released = dt.datetime.now(dt.timezone.utc)
            stdout, stderr = process.communicate(b'}', timeout=3.4)
            self.assertEqual((0, b'', b''), (process.returncode, stdout, stderr))
            report = json.loads((self.directory / REPORT).read_bytes())
            captured = dt.datetime.fromisoformat(report['captured_at'].replace('Z', '+00:00'))
            self.assertLess(captured, released - dt.timedelta(milliseconds=150))
        finally:
            if process.poll() is None:
                process.kill()
            process.wait(timeout=2)

    def test_concurrent_writers_publish_only_complete_atomic_reports(self):
        self.assertEqual(0, self.run_capture(b'{}')[0].returncode)
        stop = threading.Event()
        read_errors = []
        reads = []

        def monitor():
            while not stop.is_set():
                try:
                    value = json.loads(read_shared(self.directory / REPORT))
                    self.assertEqual({'captured_at', 'rate_limits'}, set(value))
                    reads.append(value)
                except Exception as error:
                    read_errors.append(repr(error))
                stop.wait(0.001)

        thread = threading.Thread(target=monitor)
        thread.start()
        try:
            def write(index):
                payload = json.dumps({'rate_limits': {'five_hour': {'used_percentage': index}}}).encode()
                return self.run_capture(payload)[0].returncode
            with concurrent.futures.ThreadPoolExecutor(max_workers=4) as pool:
                codes = list(pool.map(write, range(12)))
            self.assertEqual([0] * 12, codes)
        finally:
            stop.set()
            thread.join(timeout=2)
        self.assertFalse(thread.is_alive())
        self.assertTrue(reads)
        self.assertEqual([], read_errors)
        self.assertEqual({REPORT, 'claude-usage.lock'}, {p.name for p in self.directory.iterdir()})
        OBSERVATIONS.append(dict(test=self._testMethodName, complete_reads=len(reads), writers=12))

    def test_a_short_lock_conflict_waits_but_a_held_lock_is_bounded(self):
        self.assertEqual(0, self.run_capture(b'{}')[0].returncode)
        lock_path = self.directory / 'claude-usage.lock'
        with concurrent.futures.ThreadPoolExecutor(max_workers=1) as pool:
            with owned_handle(lock_path):
                pending = pool.submit(self.run_capture, b'{"rate_limits":{"five_hour":{"used_percentage":55}}}')
                time.sleep(0.35)
            self.assertEqual(0, pending.result()[0].returncode, 'transient lock conflict should not drop a complete report')
        previous = (self.directory / REPORT).read_bytes()
        with owned_handle(lock_path):
            self.assertNotEqual(0, self.run_capture(b'{}')[0].returncode)
        self.assertEqual(previous, (self.directory / REPORT).read_bytes())

    def test_a_locked_destination_fails_without_changing_the_good_report(self):
        self.assertEqual(0, self.run_capture(b'{"rate_limits":{"five_hour":{"used_percentage":44}}}')[0].returncode)
        path = self.directory / REPORT
        previous = path.read_bytes()
        with owned_handle(path):
            self.assertNotEqual(0, self.run_capture(b'{}')[0].returncode)
        self.assertEqual(previous, path.read_bytes())
        self.assertFalse((self.directory / 'claude-usage.tmp').exists())

    def test_total_watchdog_survives_a_blocked_synchronous_filesystem_open(self):
        self.assertEqual(0, self.run_capture(b'{"rate_limits":{"five_hour":{"used_percentage":44}}}')[0].returncode)
        path = self.directory / REPORT
        previous = path.read_bytes()
        temporary = self.directory / 'claude-usage.tmp'
        temporary.write_bytes(b'{}')
        with blocking_oplock(temporary) as event:
            self.assertNotEqual(0, self.run_capture(b'{}')[0].returncode)
            self.assertEqual(0, KERNEL32.WaitForSingleObject(event, 0), 'worker did not reach the blocked file open')
        self.assertEqual(previous, path.read_bytes())
        time.sleep(0.1)
        self.assertEqual(previous, path.read_bytes(), 'timed-out worker published after failure')

    def test_existing_renderer_stdout_and_file_stay_intact_for_both_helper_outcomes(self):
        renderer = HERE / 'existing-statusline.ps1'
        before = hashlib.sha256(renderer.read_bytes()).hexdigest()
        shell = Path(os.environ['SYSTEMROOT']) / 'System32/WindowsPowerShell/v1.0/powershell.exe'
        env = dict(self.env, USAGEBAR_CAPTURE_EXE=str(EXE))
        good = b'{"rate_limits":{"five_hour":{"used_percentage":19}}}'
        for payload in [good, b'{"rate_limits":']:
            result = subprocess.run([str(shell), '-NoLogo', '-NoProfile', '-NonInteractive',
                                     '-File', str(HERE / 'wrapped-statusline.ps1')],
                                    input=payload, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                                    creationflags=subprocess.CREATE_NO_WINDOW, env=env, timeout=6)
            self.assertEqual(0, result.returncode)
            self.assertEqual(b'SYNTHETIC-STATUSLINE-SENTINEL', result.stdout)
            self.assertEqual(b'', result.stderr)
            self.assertEqual(before, hashlib.sha256(renderer.read_bytes()).hexdigest())
            self.assertEqual(19, json.loads((self.directory / REPORT).read_bytes())['rate_limits']['five_hour']['used_percentage'])
        OBSERVATIONS.append(dict(test=self._testMethodName, renderer_sha256=before, outcomes=['success', 'failure']))

    def test_readme_git_bash_wrapper_preserves_the_existing_renderers_input_and_output(self):
        shell = Path(os.environ['ProgramFiles']) / 'Git/bin/bash.exe'
        if not shell.is_file():
            self.skipTest('Git for Windows is not installed in Program Files')
        readme = (HERE.parent.parent / 'README.md').read_text(encoding='utf-8')
        wrapper = readme.split('**Already have a status line?**', 1)[1].split('```bash\n', 1)[1].split('\n```', 1)[0]
        preview = Path(self.env['LOCALAPPDATA']) / 'UsageBar-preview' / 'UsageBar.exe'
        preview.parent.mkdir(parents=True)
        preview.write_bytes(EXE.read_bytes())
        renderer = Path(self.env['HOME']) / '.claude/my-existing-line.sh'
        renderer.parent.mkdir(parents=True)
        renderer.write_bytes(b'#!/usr/bin/env bash\ndigest=$(/usr/bin/sha256sum); printf "old:%s" "${digest:0:64}"\n')
        env = dict(self.env, HOME=renderer.parent.parent.as_posix(), LOCALAPPDATA=preview.parent.parent.as_posix())
        report = self.directory / REPORT
        prior = None
        for payload in (b'{"rate_limits":{"five_hour":{"used_percentage":19}}}', b'{', b'x' * 1048576):
            result = subprocess.run([str(shell), '--noprofile', '--norc', '-c', 'export PATH=/usr/bin:/bin\n' + wrapper],
                                    input=payload, capture_output=True, cwd=self.directory, env=env,
                                    creationflags=subprocess.CREATE_NO_WINDOW, timeout=8)
            self.assertEqual((0, b'old:' + hashlib.sha256(payload).hexdigest().encode(), b''),
                             (result.returncode, result.stdout, result.stderr))
            if prior is None:  # A process substitution can finish after the pipeline.
                deadline = time.monotonic() + 3
                while not report.exists() and time.monotonic() < deadline:
                    time.sleep(.02)
                prior = report.read_bytes()
                self.assertEqual({'five_hour': {'used_percentage': 19}}, json.loads(prior)['rate_limits'])
            else:
                self.assertEqual(prior, report.read_bytes())

    def test_readme_powershell_capture_preserves_existing_renderer_variables(self):
        readme = (HERE.parent.parent / 'README.md').read_text(encoding='utf-8')
        read_input = '$json = [Console]::In.ReadToEnd()'
        hook = readme.split('```powershell\n' + read_input + '\n', 1)[1].split('\n[Console]::Write(', 1)[0]
        preview = Path(self.env['LOCALAPPDATA']) / 'UsageBar-preview' / 'UsageBar.exe'
        preview.parent.mkdir(parents=True)
        preview.write_bytes(EXE.read_bytes())
        script = self.directory / 'existing-renderer.ps1'
        script.write_text("$p='meter'; $s='weekly'; $utf8='UTF-8'\n" + read_input + '\n' + hook +
                          '\n[Console]::Write("${p}:${s}:${utf8}:$($json.Length)")', encoding='utf-8')
        shell = Path(os.environ['SYSTEMROOT']) / 'System32/WindowsPowerShell/v1.0/powershell.exe'
        report = self.directory / REPORT
        for payload in (b'{"rate_limits":{"five_hour":{"used_percentage":19}}}', b'{'):
            result = subprocess.run([str(shell), '-NoProfile', '-NonInteractive', '-File', str(script)], input=payload,
                                    capture_output=True, creationflags=subprocess.CREATE_NO_WINDOW, env=self.env, timeout=6)
            self.assertEqual((0, f'meter:weekly:UTF-8:{len(payload)}'.encode(), b''),
                             (result.returncode, result.stdout, result.stderr))
            self.assertEqual({'five_hour': {'used_percentage': 19}}, json.loads(report.read_bytes())['rate_limits'])

    def test_missing_standard_handles_are_safe_and_redirected_file_input_works(self):
        result = subprocess.run([str(EXE), '--claude-statusline'], stdin=subprocess.DEVNULL,
                                stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                                env=self.env, creationflags=subprocess.CREATE_NO_WINDOW, timeout=3.4)
        self.assertNotEqual(0, result.returncode)
        self.assertFalse((self.directory / REPORT).exists())
        source = self.directory / 'synthetic-stdin.json'
        source.write_bytes(b'{}')
        with source.open('rb') as stdin:
            result = subprocess.run([str(EXE), '--claude-statusline'], stdin=stdin,
                                    stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                                    env=self.env, creationflags=subprocess.CREATE_NO_WINDOW, timeout=3.4)
        self.assertEqual(0, result.returncode)
        self.assertEqual({}, json.loads((self.directory / REPORT).read_bytes())['rate_limits'])

    def test_gateway_spend_over_100_is_saturated_but_plan_windows_remain_strict(self):
        payload = b'{"rate_limits":{"five_hour":{"used_percentage":125.5},"seven_day":{"used_percentage":125.5},"spend_limit":{"used_percentage":125.5}}}'
        self.assertEqual(0, self.run_capture(payload)[0].returncode)
        self.assertEqual({'spend_limit': {'used_percentage': 100}},
                         json.loads((self.directory / REPORT).read_bytes())['rate_limits'])

    def test_success_persists_only_allowlisted_quota_fields(self):
        payload = b'''{"session_id":"SYNTHETIC-PRIVATE-SESSION","account":{"email":"synthetic@example.invalid"},"cwd":"SYNTHETIC-PRIVATE-PATH","transcript_path":"SYNTHETIC-TRANSCRIPT","context_window":{"used_percentage":99},"rate_limits":{"five_hour":{"used_percentage":0,"resets_at":1893456000,"label":"SYNTHETIC-PRIVATE-LABEL"},"seven_day":{"used_percentage":100},"spend_limit":{"used_percentage":12.5},"unrecognized":{"used_percentage":88}},"model":{"display_name":"SYNTHETIC-MODEL"}}'''
        result, before = self.run_capture(payload)
        self.assertEqual(0, result.returncode, "complete status-line envelope must succeed")
        raw = (self.directory / REPORT).read_bytes()
        report = json.loads(raw)
        self.assertEqual({"captured_at", "rate_limits"}, set(report))
        captured = dt.datetime.fromisoformat(report["captured_at"].replace("Z", "+00:00"))
        self.assertGreaterEqual(captured, before)
        self.assertLessEqual(captured, dt.datetime.now(dt.timezone.utc))
        self.assertEqual({"five_hour": {"used_percentage": 0, "resets_at": 1893456000},
                          "seven_day": {"used_percentage": 100},
                          "spend_limit": {"used_percentage": 12.5}}, report["rate_limits"])
        self.assertLess(len(raw), 1024)
        for owned in self.directory.iterdir():
            if owned.is_file():
                text = owned.read_bytes()
                self.assertNotIn(b"SYNTHETIC-", text)
                self.assertNotIn(b"example.invalid", text)
                self.assertNotIn(b"transcript", text)
        self.assertEqual({REPORT, "claude-usage.lock"}, {p.name for p in self.directory.iterdir()})


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--exe", type=Path, required=True)
    parser.add_argument("--evidence", type=Path)
    options, remaining = parser.parse_known_args()
    EXE = options.exe.resolve(strict=True)
    suite = unittest.main(argv=[sys.argv[0], *remaining], exit=False, verbosity=2)
    if options.evidence:
        options.evidence.parent.mkdir(parents=True, exist_ok=True)
        sources = ['src/UsageBar/ClaudeCapture.cs', 'src/UsageBar.Core/ClaudeFeed.cs',
                   'src/UsageBar.Core/Models.cs', 'src/UsageBar.Core/Parsers.cs']
        root = HERE.parent.parent
        options.evidence.write_text(json.dumps({"exe": str(EXE), "passed": suite.result.wasSuccessful(),
                                               "exe_sha256": hashlib.sha256(EXE.read_bytes()).hexdigest(),
                                               "source_sha256": {name: hashlib.sha256((root / name).read_bytes()).hexdigest() for name in sources},
                                               "tests": suite.result.testsRun, "skipped": len(suite.result.skipped),
                                               "observations": OBSERVATIONS}, indent=2), encoding="utf-8")
    sys.exit(0 if suite.result.wasSuccessful() else 1)
