"""Prove protocol guards are reached by mutating scratch copies, never live source."""
import argparse
import json
from pathlib import Path
import subprocess
import sys

here = Path(__file__).resolve().parent
repo = here.parent.parent
parser = argparse.ArgumentParser()
parser.add_argument("--output", type=Path, required=True)
args = parser.parse_args()
root = args.output.resolve()
if root == repo or repo in root.parents:
    parser.error("--output must be outside the repository")
root.mkdir(parents=True, exist_ok=True)
source = repo / "src/UsageBar"
original = {name: (source / name).read_text(encoding="utf-8") for name in ("CodexUsage.cs", "OwnedCliProcess.cs")}
# Each deliberately weakened guard must make its own assertion fail. Build or
# harness errors never count as a killed mutation. Containment is never weakened.
cases = [
    ("line-bytes", "CodexUsage.cs", "MaxLineBytes = 64 * 1024", "MaxLineBytes = 1024 * 1024", "oversized"),
    ("total-bytes", "CodexUsage.cs", "MaxOutputBytes = 256 * 1024", "MaxOutputBytes = 1024 * 1024", "flood-bytes"),
    ("line-count", "CodexUsage.cs", "MaxLines = 64", "MaxLines = 1024", "flood-lines"),
    ("stderr-bytes", "CodexUsage.cs", "MaxErrorBytes = 64 * 1024", "MaxErrorBytes = 256 * 1024", "stderr-flood"),
    ("json-depth", "CodexUsage.cs", "MaxDepth = 32", "MaxDepth = 128", "deep"),
    ("duplicate-account", "CodexUsage.cs", " || !UniqueProperties(root)", "", "duplicate"),
    ("explicit-signout", "CodexUsage.cs", "return Empty(required.ValueKind == JsonValueKind.True ? ProviderStatus.NotInstalled : ProviderStatus.Unavailable);", "return Empty(ProviderStatus.NotInstalled);", "null-auth-false"),
    ("scope-bound", "CodexUsage.cs", "Length: > 0 and <= 256", "Length: > 0 and <= 4096", "long-scope"),
    ("data-envelope", "CodexUsage.cs", "        ValidateLimits(snapshot);", "        _ = snapshot;", "missing-limits"),
    ("readonly-params", "CodexUsage.cs", '"refreshToken":false', '"refreshToken":true', "quotas"),
    ("early-exit-watch", "OwnedCliProcess.cs", "static (state, _) => ((OwnedCliProcess)state!).Abort()", "static (state, _) => { }", "early"),
]
results = []
for name, file, old, new, test in cases:
    folder = root / name
    variant = folder / "source"
    variant.mkdir(parents=True, exist_ok=True)
    for filename, text in original.items():
        if filename == file:
            if text.count(old) != 1:
                raise SystemExit("Mutation anchor not unique: " + name)
            text = text.replace(old, new)
        (variant / filename).write_text(text, encoding="utf-8")
    command = [sys.executable, str(here / "run.py"), "--output", str(folder), "--transport-source", str(variant), "--case", test]
    done = subprocess.run(command, capture_output=True, text=True, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0), timeout=80)
    receipt_path = folder / "receipt.json"
    receipt = json.loads(receipt_path.read_text()) if receipt_path.exists() else {}
    killed = (done.returncode == 1 and "FAIL " + test + ": InvalidOperationException " in done.stdout
              and receipt.get("failed") == 1 and receipt.get("passed") == 0
              and receipt.get("process_audit", {}).get("live_owned_fixture_pids") == [])
    results.append({"guard": name, "case": test, "assertion_failed_as_expected": killed})
    print(("KILLED " if killed else "NOT_PROVEN ") + name, flush=True)
    if not killed:
        print(done.stdout)
        print(done.stderr, file=sys.stderr)
(root / "mutations.json").write_text(json.dumps(results, indent=2), encoding="utf-8")
print("MUTATIONS", sum(item["assertion_failed_as_expected"] for item in results), "/", len(results))
raise SystemExit(0 if all(item["assertion_failed_as_expected"] for item in results) else 1)
