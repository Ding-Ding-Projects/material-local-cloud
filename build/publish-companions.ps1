# Builds the two portable single-file companions (build tool and documentation reader) and writes their receipt.
param([string]$Version = '0.1.0')
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/common.ps1"
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root
New-Item -ItemType Directory -Force out/companions, out/receipts, out/releases, out/logs | Out-Null
$node = if (Test-Path .tools/node-path.txt) { (Get-Content .tools/node-path.txt -Raw).Trim() } else { (Get-Command node).Source }
$npm = Join-Path (Split-Path $node -Parent) 'npm.cmd'
if (-not (Test-Path $npm)) { $npm = 'npm' }
$source = (& git rev-parse HEAD 2>$null | Out-String).Trim()
if ($LASTEXITCODE -ne 0 -or $source -notmatch '^[0-9a-f]{40}$') {
    if (Test-Path EMBEDDED-SOURCE.json) { $source = (Get-Content EMBEDDED-SOURCE.json -Raw | ConvertFrom-Json).source } else { throw 'A committed source candidate is required.' }
}

function Invoke-Native([string]$File, [string[]]$Arguments, [string]$Folder, [string]$Log) {
    # Native stderr (npm warnings) must not become a terminating error; the exit code decides.
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    Push-Location $Folder
    try { & $File @Arguments 2>&1 | Tee-Object -FilePath $Log; $code = $LASTEXITCODE } finally { Pop-Location; $ErrorActionPreference = $previous }
    if ($code -ne 0) { throw "$File $($Arguments -join ' ') failed with exit code $code (see $Log)." }
}

# The documentation reader bundles the composed site; compose it when the docs step has not run yet.
if (-not (Test-Path out/docs/site/index.html)) { & $node website/render.mjs --out out/docs/site; if ($LASTEXITCODE -ne 0) { throw 'The documentation site could not be composed.' } }
# The build tool carries the complete source of this commit.
& $node companions/pack-source.mjs out/companions/source.bin
if ($LASTEXITCODE -ne 0) { throw 'The source bundle could not be packed.' }

$built = @()
foreach ($companion in @(
    @{folder='build-tool'; exe='MaterialLocalCloudBuild.exe'},
    @{folder='docs-reader'; exe='MaterialLocalCloudDocs.exe'})) {
    $folder = Join-Path $root "companions/$($companion.folder)"
    $log = Join-Path $root "out/logs/companion-$($companion.folder).log"
    # Pinned lockfile install; the build version is stamped through the builder, never written into package.json.
    Invoke-Native $npm @('ci', '--no-audit', '--no-fund') $folder $log
    if (Test-Path (Join-Path $folder 'release')) { Remove-Item (Join-Path $folder 'release') -Recurse -Force }
    Invoke-Native $npm @('run', 'dist', '--', "-c.extraMetadata.version=$Version") $folder $log
    $exe = Join-Path $folder "release/$($companion.exe)"
    if (-not (Test-Path $exe)) { throw "The companion did not produce $($companion.exe)." }
    Copy-Item $exe (Join-Path $root 'out/releases') -Force
    $built += @{name=$companion.exe; bytes=(Get-Item $exe).Length; sha256=(Get-Sha256 $exe)}
}

# Launch checks that open no window and prove the single file carries what it claims.
$buildTool = Join-Path $root 'out/releases/MaterialLocalCloudBuild.exe'
$docsReader = Join-Path $root 'out/releases/MaterialLocalCloudDocs.exe'
$commitFile = Join-Path $root 'out/companions/embedded-commit.txt'
$siteFile = Join-Path $root 'out/companions/site-info.json'
foreach ($file in $commitFile, $siteFile) { if (Test-Path $file) { Remove-Item $file -Force } }
$p = Start-Process -FilePath $buildTool -ArgumentList ('--embedded-source-commit "{0}"' -f $commitFile) -Wait -PassThru -WindowStyle Hidden
if ($p.ExitCode -ne 0 -or (Get-Content $commitFile -Raw).Trim() -ne $source) { throw 'The build tool does not carry this commit.' }
$p = Start-Process -FilePath $docsReader -ArgumentList ('--site-info "{0}"' -f $siteFile) -Wait -PassThru -WindowStyle Hidden
if ($p.ExitCode -ne 0) { throw 'The documentation reader could not read its bundled site.' }
$site = Get-Content $siteFile -Raw | ConvertFrom-Json
if ($site.articles -lt 1) { throw 'The documentation reader carries no articles.' }

@{source=$source; version=$Version; format='Electron portable single file'; companions=@($built); embeddedSourceCommit=$source; bundledArticles=$site.articles; completedUtc=[DateTime]::UtcNow.ToString('o')} | ConvertTo-Json -Depth 5 | Set-Content out/receipts/companions.json
Copy-Item out/receipts/companions.json out/releases -Force
Write-Host ("Companions ready: {0}; the reader bundles {1} articles." -f (($built | ForEach-Object { '{0} ({1:N1} MB)' -f $_.name, ($_.bytes / 1MB) }) -join ', '), $site.articles)
