# Builds UsageBar as one native exe (no .NET needed to run it) and installs it to %LOCALAPPDATA%\Programs\UsageBar, closing a running copy first.
# Usage: ./build.ps1        Needs the .NET 10 SDK and the MSVC linker. For a zip to give to others: tools/publish.ps1
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$name = 'UsageBar'
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { $env:PATH = "$env:ProgramFiles\dotnet;$env:PATH" }
$env:PATH = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer;$env:PATH"   # the native link step looks for vswhere.exe
$out = Join-Path $env:LOCALAPPDATA "Programs\$name"
$stage = Join-Path $env:LOCALAPPDATA "Dev\$name\$(Split-Path $root -Leaf)\native"
$build = dotnet publish "$root\src\$name\$name.csproj" -c Release -r win-x64 --self-contained true -p:PublishAot=true -o $stage --nologo -warnaserror 2>&1
if ($LASTEXITCODE -ne 0) { $build | Where-Object { $_ -match ': (error|warning) ' } | Sort-Object -Unique; throw 'build failed' }
$target = [IO.Path]::GetFullPath((Join-Path $out "$name.exe"))
foreach ($p in (Get-Process $name -ErrorAction SilentlyContinue)) {
    if ($p.Path -ne $target) { continue }
    $p | Stop-Process -Force
    if (-not $p.WaitForExit(5000)) { throw "The installed $name is still running." }
}
New-Item -ItemType Directory -Force $out | Out-Null
Copy-Item -LiteralPath "$stage\$name.exe" -Destination $target -Force
# a Start menu shortcut, as the installer makes, so the app is found by Windows search ("Usage Bar")
$link = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Usage Bar.lnk'
$s = (New-Object -ComObject WScript.Shell).CreateShortcut($link)
$s.TargetPath = "$out\$name.exe"; $s.WorkingDirectory = $out; $s.Description = 'Remaining Claude and Codex usage on a screen edge'; $s.Save()
Write-Output "installed $out\$name.exe (Release, native)"
