# Private release-check regression fixtures

These tests extract and execute the checksum step and the post-version/pre-uninstall
binary-comparison fragment from `.github/workflows/release-check.yml`. All downloads,
archives and executables are inert fixture bytes. They never invoke GitHub, network,
MSI installation, registry changes, application startup or UI. On Windows subprocesses
use `CREATE_NO_WINDOW`; PowerShell runs with no profile and non-interactively.

Use an owned scratch parent and an installed PowerShell, for example:

```sh
python3 tests/ReleaseCheckRegression/test_release_check.py \
  --scratch '<owned-scratch>/release-regressions' \
  --powershell 'C:/Windows/System32/WindowsPowerShell/v1.0/powershell.exe' -v
```

`pwsh` can also be supplied. Windows PowerShell 5.1 exercises the same portable
PowerShell syntax but is not a run of the GitHub-hosted `pwsh` jobs. The runner writes
`commands.jsonl`, `summary.json` and per-case scripts/fixtures below `--scratch` for
inspection. It deliberately retains fixtures and never changes the workflow.

Coverage also executes portable archive selection with additional macOS/old-version ZIPs and refuses a missing exact Windows ZIP; MSI selection ignores other versions/architectures. No fixture executable is launched.

Coverage includes missing ZIP/MSI sidecars, valid hashes, corrupted assets, a sidecar
naming a different asset, missing assets, additional sidecars, equal/different/missing
executables, and preservation/ordering of the installed-version assertion. Native
installer, UI, startup and upgrade acceptance remain the release workflow's job.
