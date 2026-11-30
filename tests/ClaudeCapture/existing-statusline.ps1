# Synthetic pre-existing renderer. The wrapper must not modify this file or its stdout.
$null = [Console]::In.ReadToEnd()
[Console]::Write('SYNTHETIC-STATUSLINE-SENTINEL')
