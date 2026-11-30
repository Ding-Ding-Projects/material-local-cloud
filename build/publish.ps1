param([string]$Version = '0.1.0')
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/common.ps1"
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Squirrel requires a semantic version with exactly three numeric components.' }
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root
New-Item -ItemType Directory -Force out/logs, out/receipts | Out-Null
$dotnet = (Get-Content .tools/dotnet-path.txt -Raw).Trim()
$binding = Get-SourceBinding
$source = $binding.source
$started = [DateTime]::UtcNow.ToString('o')
if (Test-Path out/publish) { Remove-Item out/publish -Recurse -Force }
New-Item -ItemType Directory -Force out/publish | Out-Null

function Invoke-Publish([string]$Project, [string]$Output, [string[]]$Extra) {
    # Native stderr must not become a terminating error; the exit code decides.
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    $log = "out/logs/publish-$([IO.Path]::GetFileNameWithoutExtension($Project)).log"
    & $dotnet publish $Project -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -p:ContinuousIntegrationBuild=true "-p:Version=$Version" "-p:InformationalVersion=$Version+$source" @Extra -o $Output 2>&1 | Tee-Object $log
    $code = $LASTEXITCODE
    $ErrorActionPreference = $previous
    if ($code -ne 0) { exit $code }
}

# The desktop app is the main executable. A source tree without it still builds the engine and the command line.
$desktopProject = 'src/LocalCloud.Desktop/LocalCloud.Desktop.csproj'
$desktopPresent = Test-Path $desktopProject
if ($desktopPresent) {
    # The changelog is generated from the real history so an installed app with no checkout can still show it.
    $nodePath = (Get-Content .tools/node-path.txt -Raw).Trim()
    & $nodePath scripts/make-changelog.mjs docs/changelog.json
    if ($LASTEXITCODE -ne 0) { throw 'The changelog could not be generated.' }
    Invoke-Publish $desktopProject 'out/publish' @('-p:PublishSingleFile=false')
    if (-not (Test-Path out/publish/MaterialLocalCloud.exe)) { throw 'The desktop project did not produce MaterialLocalCloud.exe (set AssemblyName to MaterialLocalCloud).' }
    # The fonts are embedded in the app, so their licences travel beside it in a licences folder.
    New-Item -ItemType Directory -Force out/publish/licences | Out-Null
    Copy-Item src/LocalCloud.Desktop/Assets/Fonts/*.txt out/publish/licences -Force
    if (-not (Test-Path out/publish/licences/JetBrainsMono-OFL.txt)) { throw 'Font licences were not packaged.' }
    & "$PSScriptRoot/set-native-version.ps1" -Executable out/publish/MaterialLocalCloud.exe -Version $Version -Description 'Material Local Cloud' -InternalName 'MaterialLocalCloud.exe' -SquirrelAware
} else {
    Write-Host 'Note: src/LocalCloud.Desktop is not in this source yet; building the engine and the command line only.'
}

Invoke-Publish 'src/LocalCloud.Host/LocalCloud.Host.csproj' 'out/publish/engine' @('-p:PublishSingleFile=false')
Invoke-Publish 'src/LocalCloud.Cli/LocalCloud.Cli.csproj' 'out/publish' @('-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:EnableCompressionInSingleFile=true')
if (-not (Test-Path out/publish/mlc.exe)) { throw 'The command line did not produce mlc.exe.' }
if (-not (Test-Path out/publish/engine/mlc-engine.exe)) { throw 'The engine did not produce mlc-engine.exe.' }

# Lambda language runtimes come from a separate pinned step when it exists.
$runtimeScript = Join-Path $PSScriptRoot 'get-lambda-runtimes.ps1'
$runtimes = 'absent'
if (Test-Path $runtimeScript) {
    & $runtimeScript -Output (Join-Path $root 'out/publish/engine/runtimes')
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $runtimes = 'included'
} else {
    Write-Host 'Note: build/get-lambda-runtimes.ps1 is not in this source yet; Lambda runtimes are not bundled.'
}

# WebView2: Windows 11 ships the evergreen runtime and the installer does not bundle it. Report the host state honestly.
$webView = 'evergreen runtime not detected on this build host'
foreach ($key in 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'HKCU:\SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}') {
    $entry = Get-ItemProperty $key -ErrorAction SilentlyContinue
    if ($entry -and $entry.pv) { $webView = "evergreen runtime $($entry.pv) detected on this build host" }
}

Assert-SourceBinding $binding
$files = Get-ChildItem out/publish -File -Recurse | ForEach-Object { @{path=$_.FullName.Substring((Resolve-Path out/publish).Path.Length+1); sha256=(Get-Sha256 $_.FullName); bytes=$_.Length} }
$totalBytes = 0L
foreach ($file in $files) { $totalBytes += $file.bytes }
@{source=$source; sourceBinding=$binding; version=$Version; startedUtc=$started; completedUtc=[DateTime]::UtcNow.ToString('o'); sdk=(& $dotnet --version); runtime='win-x64'; selfContained=$true; desktopPresent=$desktopPresent; lambdaRuntimes=$runtimes; webView2=$webView; totalBytes=$totalBytes; files=@($files)} | ConvertTo-Json -Depth 7 | Set-Content out/receipts/build.json
$desktopText = if ($desktopPresent) { 'yes' } else { 'no' }
Write-Host ("Published {0} files, {1:N1} MB total. Desktop app: {2}. Lambda runtimes: {3}. WebView2: {4}." -f $files.Count, ($totalBytes / 1MB), $desktopText, $runtimes, $webView)
