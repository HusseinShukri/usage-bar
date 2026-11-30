# Test the Codex usage reader on Windows

The harness builds the production reader and parser with a synthetic `codex.exe`. It uses temporary profiles and a neutral working directory, not your Codex session. From the repository root in PowerShell, with Python, the .NET 10 SDK and the native build tools available:

```powershell
$out = Join-Path $env:TEMP ("usagebar-codex-" + [guid]::NewGuid())
python tests/CodexTransport/run.py --output $out --aot
```

The synthetic peer checks the request order (`initialize`, `initialized`, `account/read` without token refresh, then `account/rateLimits/read` for ChatGPT accounts). Only a null account with `requiresOpenaiAuth: true` counts as signed out. Unknown replies are not zeros or evidence of logout. Tests cover account changes, partial replies, invalid paths, timeouts and cancellation. Each peer starts a child and a grandchild; the checks require the owned processes to exit even when the peer or host exits early. An unrelated same-name test process must survive.

`$out/receipt.json` records the source hashes, number of checks and surviving owned test processes. `$out/run/results.txt` lists the cases. If you add `--smoke-exe 'C:/path/to/codex.exe'`, the harness also exercises the real CLI with a new empty profile, file-only credential storage and an allowlisted environment. This verifies the signed-out path, **not** a paid account's limits. No model turn or token refresh is requested.

For partial startup failure, pass `--fault-launch` with a fresh output directory. The runner changes only a scratch source copy. Optional guard checks: `python tests/CodexTransport/mutations.py --output <another-empty-directory>`. A case that fails to build is not a passing guard check.
