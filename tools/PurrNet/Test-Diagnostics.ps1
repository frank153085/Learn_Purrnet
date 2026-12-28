#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Destination,
    [Parameter(Mandatory)][string]$Checkpoint,
    [string]$Editor = 'C:/Program Files/Unity 2022.3.62f3/Editor/Unity.exe'
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/Isolation.ps1"

$project = New-PurrProject -Destination $Destination -Checkpoint $Checkpoint
$out = Split-Path $project
# Both the runtime and the test assembly must see the same compile-time switch.
Add-Content -LiteralPath "$project/Assets/csc.rsp" -Value "`n-define:PURRNET_NO_TELEMETRY" -Encoding utf8
Invoke-PurrEditor -Editor $Editor -Project $project -Log "$out/test.log" -Arguments @(
    '-runTests','-testPlatform','PlayMode','-assemblyNames','PurrNet.PlayModeTests',
    '-testFilter','DiagnosticLifetimeTests','-testResults',"$out/test.xml"
)
$report = [xml](Get-Content "$out/test.xml" -Raw)
$cases = $report.SelectNodes('//test-case')
if ($cases.Count -lt 6 -or @($cases | Where-Object result -ne 'Passed').Count) {
    throw 'Diagnostic suite incomplete or failed'
}
if (!(Select-String -Path "$out/test.log" -Pattern 'TELEMETRY COMPILED OUT' -Quiet)) {
    throw 'The test assembly did not observe PURRNET_NO_TELEMETRY'
}
$samples = foreach ($line in Get-Content "$out/test.log") {
    if ($line -match 'AGGREGATION COST mode=([01]) round=(\d+) calls=(\d+) ticks=(\d+) frequency=(\d+)') {
        [pscustomobject]@{
            Mode = [int]$Matches[1]
            Round = [int]$Matches[2]
            Calls = [int]$Matches[3]
            Ticks = [long]$Matches[4]
            Frequency = [long]$Matches[5]
            NsPerCall = [math]::Round(1e9 * [long]$Matches[4] / [long]$Matches[5] / [int]$Matches[3], 2)
        }
    }
}
foreach ($mode in 0,1) {
    if ((($samples | Where-Object Mode -eq $mode).Round -join ',') -ne '1,2,3') { throw 'Missing paired timings' }
}
$samples | Export-Csv "$out/measure.csv" -Encoding utf8
$samples
