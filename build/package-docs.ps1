# Composes the documentation site and the phone-size PDF, and writes the docs receipt the release checks.
param([string]$Version = '0.1.0')
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/common.ps1"
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root
New-Item -ItemType Directory -Force out/docs, out/receipts, out/releases, out/logs | Out-Null
$node = if (Test-Path .tools/node-path.txt) { (Get-Content .tools/node-path.txt -Raw).Trim() } else { (Get-Command node).Source }
$npm = Join-Path (Split-Path $node -Parent) 'npm.cmd'
if (-not (Test-Path $npm)) { $npm = 'npm' }
$source = (& git rev-parse HEAD 2>$null | Out-String).Trim()
if ($LASTEXITCODE -ne 0 -or $source -notmatch '^[0-9a-f]{40}$') {
    if (Test-Path EMBEDDED-SOURCE.json) { $source = (Get-Content EMBEDDED-SOURCE.json -Raw | ConvertFrom-Json).source } else { throw 'A committed source candidate is required.' }
}

# Counts and states in the README come from docs/parity, never from hand-typed numbers.
& $node scripts/readme-status.mjs
if ($LASTEXITCODE -ne 0) { throw 'The README status block could not be generated.' }
& $node website/render.mjs --out out/docs/site
if ($LASTEXITCODE -ne 0) { throw 'The documentation site has unresolved links.' }

# The PDF is printed by the reader's own Electron so no second browser is needed.
$reader = Join-Path $root 'companions/docs-reader'
if (-not (Test-Path (Join-Path $reader 'node_modules/electron/dist/electron.exe'))) {
    Push-Location $reader
    $ErrorActionPreference = 'Continue'
    & $npm ci --no-audit --no-fund 2>&1 | Tee-Object (Join-Path $root 'out/logs/docs-reader-npm.log')
    $code = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    Pop-Location
    if ($code -ne 0) { exit $code }
}
$electron = Join-Path $reader 'node_modules/electron/dist/electron.exe'
$pdf = Join-Path $root 'out/docs/MaterialLocalCloudDocs.pdf'
if (Test-Path $pdf) { Remove-Item $pdf -Force }
$printArguments = '"{0}" --pdf "{1}" "{2}"' -f $reader, (Join-Path $root 'out/docs/site/print.html'), $pdf
$printProcess = Start-Process -FilePath $electron -ArgumentList $printArguments -Wait -PassThru -WindowStyle Hidden
if ($printProcess.ExitCode -ne 0 -or -not (Test-Path $pdf)) { throw 'The phone-size PDF was not produced.' }

# Check the PDF itself: page size, outline, internal links and the article inventory.
$check = Join-Path $root 'out/receipts/pdf-check.json'
& $node scripts/check-pdf.mjs $pdf out/docs/site/print.html $check
if ($LASTEXITCODE -ne 0) { throw 'The phone-size PDF failed its checks.' }
$report = Get-Content $check -Raw | ConvertFrom-Json
Copy-Item $pdf out/releases/MaterialLocalCloudDocs.pdf -Force
@{source=$source; version=$Version; articles=$report.articles; pdf=@{bytes=(Get-Item $pdf).Length; sha256=(Get-Sha256 $pdf); pages=$report.pages; pageWidthMm=$report.pageWidthMm; pageHeightMm=$report.pageHeightMm; outlineEntries=$report.outlineEntries; internalLinks=$report.internalLinks}; completedUtc=[DateTime]::UtcNow.ToString('o')} | ConvertTo-Json -Depth 6 | Set-Content out/receipts/docs.json
Copy-Item out/receipts/docs.json out/releases -Force
Write-Host ("Documentation ready: {0} articles, PDF {1} pages at {2} x {3} mm, {4} contents links." -f $report.articles, $report.pages, $report.pageWidthMm, $report.pageHeightMm, $report.internalLinks)
