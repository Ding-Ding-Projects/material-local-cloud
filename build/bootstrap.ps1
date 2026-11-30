param([switch]$Silent)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/common.ps1"
$root = Split-Path $PSScriptRoot -Parent
$manifest = Get-Content "$PSScriptRoot/dependencies.json" -Raw | ConvertFrom-Json
$tools = Join-Path $root '.tools'
New-Item -ItemType Directory -Force $tools | Out-Null
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
function Get-Verified($Url, $Path, $Hash, $Algorithm = 'SHA256') {
    function Digest($file) {
        $stream = [IO.File]::OpenRead($file)
        $hashAlgorithm = [Security.Cryptography.HashAlgorithm]::Create($Algorithm)
        try { return ([BitConverter]::ToString($hashAlgorithm.ComputeHash($stream))).Replace('-', '') }
        finally { $stream.Dispose(); $hashAlgorithm.Dispose() }
    }
    if ((Test-Path $Path) -and (Digest $Path) -eq $Hash) { return }
    $partial = "$Path.download"
    Invoke-WebRequest $Url -UseBasicParsing -OutFile $partial -TimeoutSec 600
    if ((Digest $partial) -ne $Hash) { throw "Download digest mismatch: $Url" }
    Move-Item -LiteralPath $partial -Destination $Path -Force
}

function Expand-Zip([string]$Zip, [string]$Destination) {
    # Expand-Archive fails on some hosts ("ExtractToDirectory" overload); extract entry by entry instead.
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $root = [IO.Path]::GetFullPath($Destination)
    New-Item -ItemType Directory -Force $root | Out-Null
    $archive = [IO.Compression.ZipFile]::OpenRead((Resolve-Path $Zip).Path)
    try {
        foreach ($entry in $archive.Entries) {
            $target = [IO.Path]::GetFullPath((Join-Path $root $entry.FullName))
            if (-not $target.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) { throw "Archive entry escapes its folder: $($entry.FullName)" }
            if ($entry.FullName.EndsWith('/')) { New-Item -ItemType Directory -Force $target | Out-Null; continue }
            New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target, $true)
        }
    } finally { $archive.Dispose() }
}
# Interactive runs prefer Chocolatey for a missing dependency; silent and CI runs never wait for a prompt nobody can answer.
$unattended = $Silent -or $env:CI -or $env:GITHUB_ACTIONS -or $env:SILENT -eq '1'
function Test-Administrator {
    ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}
function Update-SessionPath {
    $env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
}
function Invoke-Elevated([string]$Command) {
    # Native elevation prompt: the person approves it. A refusal returns false and the portable route continues.
    if (Test-Administrator) { & powershell.exe -NoProfile -ExecutionPolicy Bypass -Command $Command; return ($LASTEXITCODE -eq 0) }
    try {
        $process = Start-Process powershell.exe -Verb RunAs -Wait -PassThru -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-Command', $Command
        return ($process.ExitCode -eq 0)
    } catch { Write-Host 'Elevation was declined or unavailable; using the portable download instead.'; return $false }
}
function Install-WithChocolatey([string]$Package, [string]$Version) {
    if ($unattended) { return $false }
    $choco = Get-Command choco.exe -ErrorAction SilentlyContinue
    if (-not $choco) {
        Write-Host 'Chocolatey is not installed; installing it from its official script (one elevation prompt).'
        $script = "Set-ExecutionPolicy Bypass -Scope Process -Force; [Net.ServicePointManager]::SecurityProtocol = 'Tls12'; iex ((New-Object Net.WebClient).DownloadString('https://community.chocolatey.org/install.ps1'))"
        if (-not (Invoke-Elevated $script)) { return $false }
        Update-SessionPath
        $choco = Get-Command choco.exe -ErrorAction SilentlyContinue
        if (-not $choco) { return $false }
    }
    $arguments = "install $Package -y --no-progress"
    if ($Version) { $arguments += " --version=$Version" }
    Write-Host "choco $arguments"
    if (-not (Invoke-Elevated "& '$($choco.Source)' $arguments")) { return $false }
    Update-SessionPath
    return $true
}
$node = Get-Command node.exe -ErrorAction SilentlyContinue
if (-not $node -and (Install-WithChocolatey 'nodejs-lts' $null)) { $node = Get-Command node.exe -ErrorAction SilentlyContinue }
if (-not $node) {
    $nodeExe = Join-Path $tools "node-v$($manifest.nodeVersion)-win-x64/node.exe"
    if (-not (Test-Path $nodeExe)) {
        Get-Verified $manifest.nodeUrl "$tools/node.zip" $manifest.nodeSha256
        Expand-Zip "$tools/node.zip" $tools
    }
} else { $nodeExe = $node.Source }
if (-not (& $nodeExe --version)) { throw 'Node.js bootstrap did not provide a working runtime.' }
$nodeExe | Set-Content "$tools/node-path.txt"
$dotnet = Get-Command dotnet.exe -ErrorAction SilentlyContinue
if ((-not $dotnet -or -not ((& $dotnet.Source --list-sdks) -match "^$([regex]::Escape($manifest.sdkVersion)) ")) -and (Install-WithChocolatey 'dotnet-sdk' $manifest.sdkVersion)) { $dotnet = Get-Command dotnet.exe -ErrorAction SilentlyContinue }
if (-not $dotnet -or -not ((& $dotnet.Source --list-sdks) -match "^$([regex]::Escape($manifest.sdkVersion)) ")) {
    $dotnetPath = Join-Path $tools 'dotnet/dotnet.exe'
    if (-not (Test-Path $dotnetPath) -or (& $dotnetPath --list-sdks) -notmatch "^$([regex]::Escape($manifest.sdkVersion)) ") {
        Write-Host "Obtaining portable .NET SDK $($manifest.sdkVersion); no administrator rights or global PATH change required."
        Get-Verified $manifest.sdkUrl "$tools/sdk.zip" $manifest.sdkSha512 'SHA512'
        Expand-Zip "$tools/sdk.zip" "$tools/dotnet"
    }
    $dotnetExe = $dotnetPath
} else { $dotnetExe = $dotnet.Source }
Get-Verified $manifest.nugetUrl "$tools/nuget.exe" $manifest.nugetSha256
$squirrelArchive = Join-Path $tools 'squirrel.windows.2.0.1.nupkg'
$cache = Join-Path $env:USERPROFILE '.nuget/packages/squirrel.windows/2.0.1/squirrel.windows.2.0.1.nupkg'
if ((Test-Path $cache) -and (Get-Sha256 $cache) -eq $manifest.squirrelSha256) { Copy-Item $cache $squirrelArchive -Force }
Get-Verified $manifest.squirrelUrl $squirrelArchive $manifest.squirrelSha256
Copy-Item $squirrelArchive "$tools/squirrel.zip" -Force
Expand-Zip "$tools/squirrel.zip" "$tools/squirrel"
if (-not (Test-Path "$tools/squirrel/tools/Squirrel.exe")) { throw 'Squirrel tool extraction is incomplete.' }
if (-not ((& $dotnetExe --list-sdks) -match "^$([regex]::Escape($manifest.sdkVersion)) ")) { throw 'Required SDK unavailable after bootstrap.' }
$dotnetExe | Set-Content "$tools/dotnet-path.txt"
Write-Host "Node.js: $(& $nodeExe --version); .NET SDK: $(& $dotnetExe --version)"
Write-Host "Ready: .NET SDK $($manifest.sdkVersion), NuGet $($manifest.nugetVersion), Squirrel.Windows $($manifest.squirrelVersion)."

