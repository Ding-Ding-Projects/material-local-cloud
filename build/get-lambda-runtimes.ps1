<#
  Downloads the pinned Node and Python archives for the local Lambda service, checks their SHA-256 and
  unpacks each into <Destination>/<id>. Archives that fail the check are deleted and never unpacked.
  Usage: get-lambda-runtimes.ps1 [-Destination out/runtimes] [-Only node22,python312]
#>
param(
    [string]$Destination = (Join-Path (Split-Path $PSScriptRoot -Parent) 'out/runtimes'),
    [string[]]$Only = @()
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$manifest = Get-Content (Join-Path $PSScriptRoot 'lambda-runtimes.json') -Raw | ConvertFrom-Json
New-Item -ItemType Directory -Force -Path $Destination | Out-Null
foreach ($runtime in $manifest.runtimes) {
    if ($Only.Count -gt 0 -and $Only -notcontains $runtime.id) { continue }
    $target = Join-Path $Destination $runtime.id
    $marker = Join-Path $target '.sha256'
    if ((Test-Path (Join-Path $target $runtime.executable)) -and (Test-Path $marker) -and ((Get-Content $marker -Raw).Trim() -eq $runtime.sha256)) {
        Write-Host "$($runtime.id): already present"
        continue
    }
    $work = Join-Path ([IO.Path]::GetTempPath()) ("mlc-runtime-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $work | Out-Null
    try {
        $archive = Join-Path $work 'runtime.zip'
        Write-Host "$($runtime.id): downloading $($runtime.url)"
        Invoke-WebRequest -Uri $runtime.url -OutFile $archive -UseBasicParsing
        $actual = (Get-FileHash -Algorithm SHA256 -Path $archive).Hash.ToLowerInvariant()
        if ($actual -ne $runtime.sha256) { throw "$($runtime.id): SHA-256 mismatch. Expected $($runtime.sha256) but got $actual." }
        $unpacked = Join-Path $work 'unpacked'
        Expand-Archive -Path $archive -DestinationPath $unpacked
        $source = $unpacked
        if ($runtime.stripTopFolder) { $source = (Get-ChildItem $unpacked -Directory | Select-Object -First 1).FullName }
        if (-not (Test-Path (Join-Path $source $runtime.executable))) { throw "$($runtime.id): $($runtime.executable) is missing from the archive." }
        if (Test-Path $target) { Remove-Item -Recurse -Force $target }
        Move-Item -Path $source -Destination $target
        Set-Content -Path $marker -Value $runtime.sha256 -NoNewline
        Write-Host "$($runtime.id): ready at $target"
    }
    finally { Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue }
}
