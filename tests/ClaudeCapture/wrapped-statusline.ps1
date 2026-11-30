# Fixture only: no provider settings or real session data.
$payload = [Console]::In.ReadToEnd()
$helper = $null
try {
    # Windows PowerShell does not reliably wire a GUI executable's pipeline stdin.
    # Explicit redirected handles work for the native WinExe without any console.
    $start = New-Object System.Diagnostics.ProcessStartInfo
    $start.FileName = $env:USAGEBAR_CAPTURE_EXE
    $start.Arguments = '--claude-statusline'
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $helper = [System.Diagnostics.Process]::Start($start)
    $discardOutput = $helper.StandardOutput.ReadToEndAsync()
    $discardError = $helper.StandardError.ReadToEndAsync()
    $helper.StandardInput.Write($payload)
    $helper.StandardInput.Close()
    if (-not $helper.WaitForExit(3500)) {
        $helper.Kill()
        $helper.WaitForExit()
    }
} catch {
    # A failed helper never replaces the existing renderer's stdout.
} finally {
    if ($null -ne $helper) {
        if (-not $helper.HasExited) { $helper.Kill(); $helper.WaitForExit() }
        $helper.Dispose()
    }
}
$payload | & (Join-Path $PSScriptRoot 'existing-statusline.ps1')
exit 0
