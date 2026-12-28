#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Destination,
    [string]$Editor = 'C:/Program Files/Unity 2022.3.62f3/Editor/Unity.exe',
    [ValidateSet('Baseline','Lifecycle','Sync','Rpc','Transform','Fixed')][string]$Stage = 'Baseline',
    [string[]]$PreviousResults,
    [string]$Migrations,
    # Optional non-baseline *.cs.txt replacements/additions. Test names must match ReviewTests.
    [string]$ReviewCases,
    [switch]$NoCoverage,
    [string]$Checkpoint
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/Isolation.ps1"
if ($Stage -eq 'Baseline' -and ($ReviewCases -or $Migrations -or $Checkpoint)) {
    throw 'The baseline uses the original review fixtures and assertion names.'
}
if ($Migrations -and !(Test-Path -LiteralPath $Migrations -PathType Leaf)) {
    throw "Missing assertion migrations: $Migrations"
}
foreach ($prior in $PreviousResults) {
    foreach ($name in 'suite','review','repeat') {
        if (!(Test-Path -LiteralPath "$prior/$name.xml" -PathType Leaf)) { throw "Missing previous run: $prior/$name.xml" }
    }
}

# Freeze the original four fixtures independently of git's CRLF checkout setting.
function Get-ReviewSourceHash([string]$File) {
    $source = [IO.File]::ReadAllText($File).Replace("`r`n", "`n")
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($source)))
}
$original = @{
    'DeferredPoseReviewTests.cs.txt' = '20DD482DE711B36C3E8EA540650578E39A8402DD644EAB0D00061CC85DA3C250'
    'LifecycleReviewTests.cs.txt' = '9469A4704C4C6ED716776913BF07CE077C9D9952E7ACD38118B6F7FB88AEDCA7'
    'RpcReviewTests.cs.txt' = '55F989F62573D6350387B14C9C9A1C85B29CAEF817C71E2037C0499AE08B965F'
    'SyncReviewTests.cs.txt' = 'E99EC06173B1F9862F6FEC1D0D123C8FDD2B6FADC3AAD3073A064285A2B5F704'
}
$fixtures = @{}
foreach ($name in $original.Keys) {
    $file = Get-Item -LiteralPath "$PSScriptRoot/ReviewCases/$name"
    if ((Get-ReviewSourceHash $file.FullName) -cne $original[$name]) { throw "Changed eadd859 fixture: $name" }
    $fixtures[$name] = $file
}
if ($ReviewCases) {
    if (!(Test-Path -LiteralPath $ReviewCases -PathType Container)) { throw "Not a fixture directory: $ReviewCases" }
    $overrides = @(Get-ChildItem -LiteralPath $ReviewCases -File -Filter '*.cs.txt')
    if (!$overrides.Count) { throw "No *.cs.txt fixtures in $ReviewCases" }
    foreach ($file in $overrides) { $fixtures[$file.Name] = $file }
}
$project = New-PurrProject -Destination $Destination -Checkpoint $Checkpoint -WorkingTree:($Stage -ne 'Baseline' -and !$Checkpoint)
$out = Split-Path $project
$assemblies = 'PurrNet.PlayModeTests'
if ($Stage -ne 'Baseline') { $assemblies += ';PurrNet.Prediction.PlayModeTests' }
$common = @('-runTests','-testPlatform','PlayMode','-assemblyNames',$assemblies)
$options = $common + @('-testResults',"$out/suite.xml",'-debugCodeOptimization')
if (!$NoCoverage) {
    $options += @('-enableCodeCoverage','-coverageResultsPath',"$out/Coverage",
        '-coverageOptions','generateAdditionalReports;assemblyFilters:+PurrNet.Runtime')
}
$null = Invoke-PurrEditor -Editor $Editor -Project $project -Log "$out/suite.log" -Arguments $options
if ($Stage -ne 'Baseline') {
    $suite = [xml](Get-Content -LiteralPath "$out/suite.xml" -Raw)
    foreach ($fixture in 'PredictedNetworkMirrorTests','PlayerIdentityLifecycleTests','HierarchySpawnReentrancyTests') {
        if (!$suite.SelectSingleNode("//test-suite[@name='$fixture']//test-case[@result='Passed']")) {
            throw "Missing lifecycle tests in candidate suite: $fixture"
        }
    }
}
if (!$NoCoverage -and !(Select-String -LiteralPath "$out/Coverage/Report/lcov.info" -Pattern '^SF:.*[\\/]PurrNet[\\/]Runtime[\\/]' -Quiet)) {
    throw "Missing PurrNet.Runtime coverage in $out/Coverage/Report"
}
$applied = foreach ($file in $fixtures.Values | Sort-Object Name) {
    $target = "$project/Assets/3rd/PurrNet/Tests/$($file.BaseName)"
    if (Test-Path -LiteralPath $target) { throw "Test source collision: $target" }
    Copy-Item -LiteralPath $file.FullName -Destination $target
    $hash = Get-ReviewSourceHash $target
    if ($Stage -eq 'Baseline' -and $hash -cne $original[$file.Name]) { throw "Changed fixture: $target" }
    [pscustomobject]@{ File = $file.Name; NormalizedSHA256 = $hash }
}
$applied | Export-Csv -LiteralPath "$out/review-fixtures.csv" -Encoding utf8
if ($Migrations) {
    Copy-Item -LiteralPath $Migrations -Destination "$out/migrations.csv"
    $Migrations = "$out/migrations.csv"
}
foreach ($run in 'review','repeat') {
    $options = $common + @('-testResults',"$out/$run.xml",'-testFilter','ReviewTests')
    $exit = Invoke-PurrEditor -Editor $Editor -Project $project -Log "$out/$run.log" -Arguments $options -ExitCodes @(0,2)
    $xml = [xml](Get-Content -LiteralPath "$out/$run.xml" -Raw)
    if (($exit -eq 2) -ne ($xml.DocumentElement.result -in 'Failed','Failed(Child)')) { throw "Exit code mismatch: $run" }
}
& "$PSScriptRoot/Compare-PlayMode.ps1" -Results $out -Stage $Stage -PreviousResults $PreviousResults -Migrations $Migrations
