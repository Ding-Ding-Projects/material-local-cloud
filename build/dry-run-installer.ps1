# Checks the installer receipts and package contents without installing anything.
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/common.ps1"
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root
$package = Get-Content out/receipts/package.json -Raw | ConvertFrom-Json
foreach ($entry in $package.files) {
    $path = Join-Path out/releases $entry.name
    if (-not (Test-Path $path)) { throw "Missing release file: $($entry.name)" }
    if ((Get-Sha256 $path) -ne $entry.sha256) { throw "Hash mismatch: $($entry.name)" }
}
$full = "out/releases/MaterialLocalCloud-$($package.version)-full.nupkg"
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path $full))
try {
    $names = $zip.Entries.FullName
    foreach ($needed in 'lib/net45/MaterialLocalCloud.exe', 'lib/net45/mlc.exe', 'lib/net45/engine/mlc-engine.exe') {
        if ($needed -notin $names) { throw "Package is missing $needed" }
    }
} finally { $zip.Dispose() }
$version = (Get-Item out/publish/MaterialLocalCloud.exe).VersionInfo
if ($version.FileVersion -ne "$($package.version).0") { throw 'Native version resource does not match the package version.' }
if (-not (Select-String -Path out/releases/RELEASES -Pattern "MaterialLocalCloud-$($package.version)-full.nupkg" -Quiet)) { throw 'RELEASES does not list the full package.' }
Write-Host "Installer dry run passed: $($package.files.Count) files, hashes match, package contents and version resource verified. Nothing was installed."
