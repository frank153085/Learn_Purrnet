#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Destination,
    [string]$Checkpoint = 'f6928e6',
    [string]$Editor = 'C:/Program Files/Unity 2022.3.62f3/Editor/Unity.exe'
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/Isolation.ps1"

# Full includes the real maps, their gameplay assemblies and the scene build processor.
$project = New-PurrProject -Destination $Destination -Checkpoint $Checkpoint -Full
$out = Split-Path $project
$scene = "$project/Assets/Demos/Arena/Scenes/DuelMap.unity"
$sourceHash = (Get-FileHash -LiteralPath $scene).Hash
$tests = "$project/Assets/3rd/PurrNet/Tests"
$assembly = "$tests/PurrNet.PlayModeTests.asmdef"
$config = Get-Content -Raw -LiteralPath $assembly | ConvertFrom-Json
if ($config.references -notcontains 'PurrNet.Prediction') {
    $config.references += 'PurrNet.Prediction'
    $config | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $assembly -Encoding utf8
}
$fixture = "$tests/ArenaSceneReload.cs"
if (Test-Path -LiteralPath $fixture) { throw "Fixture collision at $fixture" }
Copy-Item -LiteralPath "$PSScriptRoot/SceneReload/ArenaSceneReload.cs.txt" -Destination $fixture
@($scene, $fixture, $assembly) | Get-FileHash | Export-Csv "$out/reload-inputs.csv" -Encoding utf8
$case = 'PurrNet.Tests.NetworkManagerHostSmokeTests.ArenaDuelMapReloadRestoresBakedScene'
$options = @('-runTests','-testPlatform','PlayMode','-assemblyNames','PurrNet.PlayModeTests',
    '-testFilter',$case,'-testResults',"$out/reload.xml")
$null = Invoke-PurrEditor -Editor $Editor -Project $project -Log "$out/reload.log" -Arguments $options -ExitCodes @(0,2)
if ((Get-FileHash -LiteralPath $scene).Hash -ne $sourceHash) { throw 'The isolated scene asset changed.' }
$xml = [xml](Get-Content -LiteralPath "$out/reload.xml" -Raw)
$result = $xml.SelectSingleNode("//test-case[@fullname='$case']")
if ($xml.DocumentElement.result -ne 'Passed' -or $xml.SelectNodes('//test-case').Count -ne 1 -or
    !$result -or $result.result -ne 'Passed') {
    throw "Scene reload did not pass. See $out/reload.xml and $out/reload.log"
}
$events = @(Select-String -LiteralPath "$out/reload.log" -Pattern '^ARENA_RELOAD ' | ForEach-Object Line)
if ($events.Count -ne 4) { throw "Expected two loads and two unloads. Inspect $out/reload.log" }
$events | Set-Content -LiteralPath "$out/reload-events.txt"
if (@($events | Where-Object { $_ -match '^ARENA_RELOAD load .* bake=automatic ' }).Count -ne 2) {
    throw "The scene processor did not run automatically on both loads. Inspect $out/reload-events.txt"
}
$events
