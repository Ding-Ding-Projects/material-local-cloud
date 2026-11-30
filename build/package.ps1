param([string]$Version = '0.1.0')
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/common.ps1"
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root
$receipt = Get-Content out/receipts/build.json -Raw | ConvertFrom-Json
if ($receipt.version -ne $Version) { throw 'Build version does not match package version.' }
if (-not $receipt.desktopPresent) { [Console]::Error.WriteLine('Cannot create the installer: this source has no desktop app yet (src/LocalCloud.Desktop).'); exit 3 }
if (-not $receipt.sourceBinding) { throw 'Rebuild required: source binding is absent from the build receipt.' }
Assert-SourceBinding $receipt.sourceBinding
Assert-PayloadBinding $receipt 'out/publish'
New-Item -ItemType Directory -Force out/packages, out/retained-releases, out/logs | Out-Null
# A previous full package lets Squirrel build a delta; keep it before the release folder is replaced.
$previousFull = $null
if (Test-Path out/releases) {
    $found = Get-ChildItem out/releases -Filter 'MaterialLocalCloud-*-full.nupkg' | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    $previous = [IO.Path]::GetFullPath((Join-Path $root 'out/releases'))
    $retained = [IO.Path]::GetFullPath((Join-Path $root ('out/retained-releases/' + [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssfff') + '-' + [guid]::NewGuid().ToString('N'))))
    $outputBoundary = [IO.Path]::GetFullPath((Join-Path $root 'out')) + [IO.Path]::DirectorySeparatorChar
    if (-not $previous.StartsWith($outputBoundary,[StringComparison]::OrdinalIgnoreCase) -or -not $retained.StartsWith($outputBoundary,[StringComparison]::OrdinalIgnoreCase)) { throw 'Release output boundary mismatch.' }
    Move-Item -LiteralPath $previous -Destination $retained
    if ($found) { $previousFull = Join-Path $retained $found.Name }
}
New-Item -ItemType Directory -Force out/releases | Out-Null
if ($previousFull -and (Test-Path $previousFull) -and ((Split-Path $previousFull -Leaf) -ne "MaterialLocalCloud-$Version-full.nupkg")) {
    Copy-Item $previousFull out/releases -Force
    Write-Host "Previous full package kept for a delta: $(Split-Path $previousFull -Leaf)"
}
$payload = (Resolve-Path out/publish).Path
$escaped = [Security.SecurityElement]::Escape($payload)
$spec = @"
<?xml version="1.0"?>
<package><metadata><id>MaterialLocalCloud</id><version>$Version</version><title>Material Local Cloud</title><authors>Ding Ding Projects</authors><description>A local, AWS-compatible cloud for Windows. Not affiliated with Amazon Web Services.</description><copyright>Copyright 2026 Ding Ding Projects</copyright></metadata><files><file src="$escaped\**\*" target="lib\net45" /></files></package>
"@
$spec | Set-Content out/packages/MaterialLocalCloud.nuspec -Encoding UTF8
& .tools/nuget.exe pack out/packages/MaterialLocalCloud.nuspec -OutputDirectory out/packages -NoPackageAnalysis -NonInteractive 2>&1 | Tee-Object out/logs/nuget-pack.log
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$package = (Resolve-Path "out/packages/MaterialLocalCloud.$Version.nupkg").Path
$icon = Join-Path $root 'src/LocalCloud.Desktop/Assets/app.ico'
$iconArgs = if (Test-Path $icon) { @('--setupIcon', $icon) } else { @() }
& .tools/squirrel/tools/Squirrel.exe --releasify $package --releaseDir (Join-Path $root 'out/releases') --no-msi @iconArgs 2>&1 | Tee-Object out/logs/squirrel.log
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Assert-SourceBinding $receipt.sourceBinding
Assert-PayloadBinding $receipt 'out/publish'
foreach ($required in @('Setup.exe','RELEASES',"MaterialLocalCloud-$Version-full.nupkg")) {
    if (-not (Test-Path "out/releases/$required")) { throw "Required Squirrel output missing: $required" }
}
$delta = Test-Path "out/releases/MaterialLocalCloud-$Version-delta.nupkg"
$files = Get-ChildItem out/releases -File | ForEach-Object { @{name=$_.Name; sha256=(Get-Sha256 $_.FullName); bytes=$_.Length} }
@{source=$receipt.source; sourceBinding=$receipt.sourceBinding; version=$Version; format='Squirrel.Windows 2.0.1'; unsigned=$true; delta=$delta; completedUtc=[DateTime]::UtcNow.ToString('o'); files=@($files)} | ConvertTo-Json -Depth 7 | Set-Content out/receipts/package.json
Copy-Item out/receipts/build.json, out/receipts/package.json out/releases -Force
$deltaText = if ($delta) { 'yes' } else { 'no previous full package' }
Write-Host ("Installer ready: out/releases/Setup.exe ({0:N1} MB). Delta package: {1}." -f ((Get-Item out/releases/Setup.exe).Length / 1MB), $deltaText)
