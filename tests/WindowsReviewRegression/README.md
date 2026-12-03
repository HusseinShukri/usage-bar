# Windows review regressions

`WindowsReviewRegression.csproj` references the real `UsageBar` Windows executable project. The harness uses reflection to initialize synthetic/demo state without calling `Run()` (so it never starts feeds, real account commands, update requests, or autostart writes). It creates real layered HWNDs with the production window procedure on a private desktop. Tests dispatch native mouse/close/timer messages; capture-loss tests actually transfer capture to another owned HWND, allowing Windows to send `WM_CAPTURECHANGED` synchronously.

Run from a Windows host with the existing .NET 10 SDK and the existing private-desktop helper. Use a unique **owned** scratch directory and a NuGet config containing **local sources only**:

```text
python -I tests/WindowsReviewRegression/run.py --scratch <unique-owned-scratch> --evidence <evidence-dir> --config <local-only-nuget.config> --label final close capture-drag capture-held always-open dock-open reset-open dock-closed reset-closed
```

Build output is redirected through `ArtifactsPath`. Both the application and harness are Release builds. Each scenario gets a separate process, private desktop, and redirected `USAGEBAR_DIR`. The process lifetime is bounded; the helper kills only its own processes and closes its desktop. Results include full build logs, exact command arguments, production DLL hashes, assertion evidence, and a real-settings bytes/mtime comparison. No installation, foreground-desktop input, publication, or network is required.

`native_smoke.py` builds a supplied frozen before-project into a different scratch artifacts directory, then measures the before and after Release applications using `--demo` on private desktops. It records working set/private bytes at startup, after four settings cycles, and after settling, plus six seconds of idle CPU. It also checks an **already present** release ZIP checksum, extracts it into owned scratch (no installation), and records fresh versus seeded first-run geometry. Pass `--help` for arguments. Use a fresh scratch directory (or remove only its owned native-data test fixtures) before repeating this script.

## Coverage limits

- Dock tests seed the last 1% of a synthetic splash and exercise the real timer-to-Dock path; they do not claim a full physical throw trajectory.
- Close tests send `WM_CLOSE`, the native close path used by Alt+F4; no real keyboard is injected.
- Fresh/seeded public-binary checks read geometry, not provider names, text, or pixels.
- These checks do not establish NativeAOT, tray visuals, multi-monitor/DPI transitions, foreground/fullscreen behavior, sleep/resume, or long-duration resource behavior. The public ZIP smoke is the existing binary, not a newly published fixed NativeAOT build.
- Resource samples are one run per build, not evidence of a performance improvement; small memory/CPU differences are noise.
