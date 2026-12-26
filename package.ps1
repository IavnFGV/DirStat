# Builds dist/BusySunflower-<version>-build.<number>-win-x64-setup.exe. Number 0 is a trial that is never published.
# -Out puts the result elsewhere: the test of updating needs a second build.
# REPORT_HUB_UPLOAD_TOKEN turns on sending of feedback; without it the program only saves reports.
param([int]$Build = 0, [string]$Out = 'dist', [switch]$Fast)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$full = '{0}-build.{1:0000}' -f (Get-Content VERSION -TotalCount 1).Trim(), $Build
$folder = Join-Path $PSScriptRoot $Out
if (Test-Path $folder) { Remove-Item $folder -Recurse -Force }
$payload = "$folder\BusySunflower"
[void](New-Item "$payload\installer" -ItemType Directory)
$commit = git rev-parse HEAD
dotnet publish src/BusySunflower -c Release -r win-x64 --self-contained -o "$payload\app" -nologo -v quiet `
    "-p:InformationalVersion=$full+$commit" -p:IncludeSourceRevisionInInformationalVersion=false -p:PublishReadyToRun=true -p:DebugType=none | Out-Host
if ($LASTEXITCODE) { throw 'publish failed' }
if ($env:REPORT_HUB_UPLOAD_TOKEN) {
    $hub = @{ url = 'https://report-hub-178-104-84-123.nip.io/v1/reports'; token = $env:REPORT_HUB_UPLOAD_TOKEN.Trim() } | ConvertTo-Json
    [IO.File]::WriteAllText("$payload\app\report-hub.json", $hub)
}
Copy-Item installer\processes.ps1, busy-garden\installer\update.ps1 "$payload\installer"
Copy-Item THIRD-PARTY.md $payload
$compiler = & ./installer/fetch-inno.ps1 | Select-Object -Last 1
$options = @('/Qp', "/DVersion=$full", "/DPayload=$payload", "/O$folder")
if ($Fast) { $options += '/DTrial' }
& $compiler @options installer/busy-sunflower.iss | Out-Host
if ($LASTEXITCODE) { throw 'installer failed' }
Write-Output $full
