# Makes the build other people can run: one native UsageBar.exe that needs no .NET installed, checked, zipped, and as an installer (MSI).
# Usage: tools/publish.ps1 [-Out <folder>]     (default: dist\ in the repo, which git ignores)
# Needs the .NET 10 SDK and the MSVC linker (Visual Studio or Build Tools with the C++ workload). The installer is built with WiX 5,
# a dotnet tool listed in dotnet-tools.json (restored here; nothing is installed on the PC).
param([string]$Out)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (-not $Out) { $Out = Join-Path $root 'dist' }
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { $env:PATH = "$env:ProgramFiles\dotnet;$env:PATH" }
# the native link step looks for vswhere.exe on the PATH
$env:PATH = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer;$env:PATH"
[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props')
$version = "$($props.Project.PropertyGroup.Version)".Trim()
$stage = Join-Path $Out 'stage'
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
$project = Join-Path $root 'src\UsageBar\UsageBar.csproj'
$log = dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishAot=true -p:DebugType=none -o $stage --nologo 2>&1
if ($LASTEXITCODE -ne 0) { $log | Where-Object { $_ -match ': error ' } | Sort-Object -Unique; throw 'publish failed' }
# a trim or AOT warning is a place that may break only in the published app
# ...and a NU19xx warning means the runtime compiled into the exe has a known security flaw
$bad = $log | Where-Object { $_ -match 'warning (IL\d+|NU19\d\d)' } | Sort-Object -Unique
if ($bad) { $bad; throw 'trim/AOT or vulnerability warnings' }
$exe = Join-Path $stage 'UsageBar.exe'
Get-ChildItem $stage -Filter *.pdb | Remove-Item -Force
# Self-test the bar and both settings tabs offscreen, without a login.
$test = Join-Path $Out 'selftest'
if (Test-Path $test) { Remove-Item $test -Recurse -Force }
New-Item -ItemType Directory -Force $test | Out-Null
foreach ($variant in 'limits', 'toplimits', 'panel', 'customize') {
    $prefix = Join-Path $test $variant
    $p = Start-Process -FilePath $exe -ArgumentList '--snapshot', "`"$prefix`"", $variant, '1.25' -WindowStyle Hidden -PassThru -Wait
    if ($p.ExitCode -ne 0) { throw "self-test: $variant exited with $($p.ExitCode)" }
    $states = if ($variant -in 'panel', 'customize') { $variant } else { 'collapsed', 'expanded' }
    foreach ($state in $states) {
        if ((Get-Item -LiteralPath "$prefix-$state.png").Length -le 2000) { throw "self-test: empty $variant $state image" }
    }
}
Remove-Item $test -Recurse -Force
# Use the notices from the packages actually restored for this native build.
$paths = dotnet msbuild $project -nologo -p:Configuration=Release -p:RuntimeIdentifier=win-x64 -p:SelfContained=true -p:PublishAot=true -t:ResolveFrameworkReferences -getItem:ResolvedRuntimePack -getProperty:PkgSystem_Drawing_Common
if ($LASTEXITCODE -ne 0) { throw 'could not resolve the native package notices' }
$packages = ($paths -join "`n") | ConvertFrom-Json
$runtime = ($packages.Items.ResolvedRuntimePack | Where-Object FrameworkName -eq 'Microsoft.NETCore.App').PackageDirectory
$drawing = $packages.Properties.PkgSystem_Drawing_Common
$sources = (Join-Path $root 'LICENSE'), (Join-Path $runtime 'LICENSE.TXT'), (Join-Path $drawing 'LICENSE.TXT'),
    (Join-Path $runtime 'THIRD-PARTY-NOTICES.TXT'), (Join-Path $drawing 'THIRD-PARTY-NOTICES.TXT')
$license = Join-Path $stage 'LICENSE.txt'
$texts = Get-Content -LiteralPath $sources -Raw -Encoding UTF8 | ForEach-Object { $_.TrimEnd() } | Select-Object -Unique
Set-Content -LiteralPath $license -Value ($texts -join "`r`n`r`n") -Encoding UTF8
$zip = Join-Path $Out "UsageBar-$version-win-x64.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -LiteralPath $exe, $license -DestinationPath $zip
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash
Set-Content -Path "$zip.sha256" -Value "$hash  $(Split-Path $zip -Leaf)" -Encoding ascii
Write-Output ("published {0} ({1:N1} MB exe, {2:N1} MB zip)" -f $zip, ((Get-Item $exe).Length / 1MB), ((Get-Item $zip).Length / 1MB))
Write-Output "sha256 $hash"
# the installer: a per-user MSI made from the same exe (installer\UsageBar.wxs)
$env:DOTNET_ROLL_FORWARD = 'Major'      # WiX 5 was built for an older .NET; it runs on the installed one
Push-Location $root
try {
    $wix = dotnet tool restore 2>&1
    if ($LASTEXITCODE -ne 0) { $wix; throw 'dotnet tool restore failed' }
    $wix = dotnet wix extension add WixToolset.Util.wixext/5.0.2 2>&1
    if ($LASTEXITCODE -ne 0) { $wix; throw 'wix extension add failed' }
    $msi = Join-Path $Out "UsageBar-$version-win-x64.msi"
    if (Test-Path $msi) { Remove-Item $msi -Force }
    $wix = dotnet wix build installer\UsageBar.wxs -arch x64 -ext WixToolset.Util.wixext -d "Version=$version" -d "Exe=$exe" -d "Icon=$root\Icon\AppIcon.ico" -d "License=$license" -pdbtype none -o $msi 2>&1
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $msi)) { $wix; throw 'installer build failed' }
    $wix | Where-Object { $_ -match 'warning' }
} finally { Pop-Location }
$msiHash = (Get-FileHash $msi -Algorithm SHA256).Hash
Set-Content -Path "$msi.sha256" -Value "$msiHash  $(Split-Path $msi -Leaf)" -Encoding ascii
Write-Output ("installer {0} ({1:N1} MB)" -f $msi, ((Get-Item $msi).Length / 1MB))
Write-Output "sha256 $msiHash"
