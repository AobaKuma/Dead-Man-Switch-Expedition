<#
  Runs the in-game test of "The Deviant" scenario (DMSE_Deviant, orbital shipyard start) under Vanilla Gravship Expanded.

  Builds the harness into <RimWorld>\Mods\_DMSE_AutoTest, then starts RimWorld with its own save-data folder
  (.source\DMSE.AutoTest\bin\run) so your real mod list, saves and settings are not touched. The game starts the
  scenario by itself, runs the checks, writes the report and quits.

  Report: .source\DMSE.AutoTest\bin\run\DMSE_AutoTest_Report.txt
  Usage:  powershell -ExecutionPolicy Bypass -File .source\DMSE.AutoTest\run_autotest.ps1 [-Seed abc] [-TimeoutMinutes 20] [-Only aerocraft] [-CE] [-LocalCE]
#>
param(
    [string]$Seed = "dmseautotest",
    [int]$TimeoutMinutes = 20,
    [string]$Only = "",
    [switch]$CE,     # load Combat Extended too (needed by -Only cebridge); the Workshop copy when there is one
    [switch]$LocalCE # with -CE: the copy in Mods\CombatExtended instead
)

$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$game = (Resolve-Path (Join-Path $here '..\..\..\..')).Path
$exe = Join-Path $game 'RimWorld.exe'
$data = Join-Path $here 'bin\run'
$report = Join-Path $data 'DMSE_AutoTest_Report.txt'
$userConfig = Join-Path ([Environment]::GetFolderPath('UserProfile')) 'AppData\LocalLow\Ludeon Studios\RimWorld by Ludeon Studios\Config'

if (Get-Process -Name RimWorld -ErrorAction SilentlyContinue) {
    throw 'RimWorld is running. Close it first: the game locks the mod assemblies.'
}

Write-Host 'Building the harness...'
dotnet build (Join-Path $here 'DMSE_AutoTest.csproj') -c Release -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Harness build failed.' }

New-Item -ItemType Directory -Force (Join-Path $data 'Config') | Out-Null
foreach ($stale in @('Saves', 'Config\ModsConfig.xml', 'DMSE_AutoTest_Report.txt')) {
    $path = Join-Path $data $stale
    if (Test-Path $path) { Remove-Item -Recurse -Force $path }
}
$prefs = Join-Path $userConfig 'Prefs.xml'
if (Test-Path $prefs) { Copy-Item $prefs (Join-Path $data 'Config\Prefs.xml') -Force }

$version = '1.7'
$userMods = Join-Path $userConfig 'ModsConfig.xml'
if (Test-Path $userMods) { $version = ([xml](Get-Content -Raw -Encoding UTF8 $userMods)).ModsConfigData.version }

# The local Mods\VanillaExpandedFramework has no 1.7 build, so the Workshop copy is used; with a local duplicate
# of the same packageId the Workshop one loads as <id>_steam.
$vef = 'oskarpotocki.vanillafactionsexpanded.core'
if (Test-Path (Join-Path $game 'Mods\VanillaExpandedFramework\About\About.xml')) { $vef += '_steam' }

$mods = @(
    'brrainz.harmony',
    'ludeon.rimworld', 'ludeon.rimworld.royalty', 'ludeon.rimworld.ideology', 'ludeon.rimworld.biotech',
    'ludeon.rimworld.anomaly', 'ludeon.rimworld.odyssey',
    $vef, 'vanillaexpanded.gravship',
    'aoba.framework', 'aoba.deadmanswitch.core', 'aoba.deadmanswitch.expedition', 'aoba.deadmanswitch.expedition.autotest'
)
if ($CE) {
    # Same packageId twice: the game loads the Workshop copy as <id>_steam.
    $local = Test-Path (Join-Path $game 'Mods\CombatExtended\About\About.xml')
    $workshop = Test-Path (Join-Path $game '..\..\workshop\content\294100\2890901044\About\About.xml')
    if ($LocalCE -and -not $local) { throw '-LocalCE needs a copy of Combat Extended in Mods\CombatExtended.' }
    $ceId = 'ceteam.combatextended'
    if ($local -and $workshop -and -not $LocalCE) { $ceId += '_steam' }
    $mods = $mods | ForEach-Object { if ($_ -eq 'aoba.framework') { $ceId }; $_ }
}
$dlcs = @('ludeon.rimworld.royalty', 'ludeon.rimworld.ideology', 'ludeon.rimworld.biotech', 'ludeon.rimworld.anomaly', 'ludeon.rimworld.odyssey')

$xml = @('<?xml version="1.0" encoding="utf-8"?>', '<ModsConfigData>', "  <version>$version</version>", '  <activeMods>')
$xml += $mods | ForEach-Object { "    <li>$_</li>" }
$xml += @('  </activeMods>', '  <knownExpansions>')
$xml += $dlcs | ForEach-Object { "    <li>$_</li>" }
$xml += @('  </knownExpansions>', '</ModsConfigData>')
[IO.File]::WriteAllLines((Join-Path $data 'Config\ModsConfig.xml'), $xml, (New-Object Text.UTF8Encoding($false)))

Write-Host "Starting RimWorld (timeout $TimeoutMinutes min)..."
$arguments = @('-quicktest', '-dmseautotest', "-savedatafolder=$data", "-dmsereport=$report", "-dmseseed=$Seed", "-dmsetimeout=$TimeoutMinutes")
if ($Only) { $arguments += "-dmseonly=$Only" }
$process = Start-Process -FilePath $exe -WorkingDirectory $game -ArgumentList $arguments -PassThru
if (-not $process.WaitForExit(($TimeoutMinutes + 2) * 60 * 1000)) {
    Write-Warning 'RimWorld did not quit in time; stopping it.'
    Stop-Process -Id $process.Id -Force
}
Write-Host "RimWorld exited with code $($process.ExitCode)."

if (Test-Path $report) {
    Get-Content -Encoding UTF8 $report
} else {
    Write-Warning "No report was written ($report)."
}
