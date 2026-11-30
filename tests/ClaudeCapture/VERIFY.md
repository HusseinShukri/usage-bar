# Test the Claude status-line capture on Windows

These tests create disposable profiles, run the selected executable with `--claude-statusline` and inspect its quota reports. They do not launch Claude Code, sign in, or edit Claude settings. Use the development executable, not v0.2.2.

From the repository root in PowerShell:

```powershell
dotnet test UsageBar.slnx -c Release
$exe = (Resolve-Path "$env:LOCALAPPDATA/UsageBar-preview/UsageBar.exe").Path  # or your native build
python tests/ClaudeCapture/verify_capture.py --exe $exe --evidence "$env:TEMP/usagebar-capture-results.json"
```

The solution tests cover the sanitized file reader. The executable tests cover valid, empty, malformed and oversized envelopes; true zero remaining; gateway overage; receipt order; concurrent readers and writers; and existing PowerShell and Git Bash status lines on capture success and failure. The Git Bash check uses Git for Windows from `%ProgramFiles%\Git` if installed; it hashes what the existing renderer actually received, including a 1 MiB input rejected by capture. The suite also checks that held-open input and a blocked file write time out without replacing the previous report. All quota values and account strings are synthetic.

Optional: `python tests/ClaudeCapture/mutation_checks.py` builds separate copies of the helper in `artifacts/` to check its guards. It does not modify production source. The source-linked harness does not replace testing the real executable. Use a Windows development machine with an NTFS test directory and the SDK and packages for the native build already available.
