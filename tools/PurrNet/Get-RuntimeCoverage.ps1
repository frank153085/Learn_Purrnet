#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Lcov,
    [Parameter(Mandatory)][string]$Manifest,
    [Parameter(Mandatory)][string]$Output
)
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $Output) { throw "Preserve the existing coverage report: $Output" }
$scope = @{}
foreach ($row in Import-Csv -LiteralPath "$PSScriptRoot/RuntimeScope-eadd859.csv") {
    $scope[$row.RuntimeFile] = $row.Task
}
# New source files have no entry in the frozen 503-file inventory.
$scope['CoreModules/HierarchyV2/HierarchyV2.Lifecycle.cs'] = '1.01'
$paths = @(Import-Csv -LiteralPath $Manifest | Where-Object Path -like 'Runtime/*' |
    ForEach-Object { $_.Path.Substring(8) })
if (!$paths.Count) { throw "Missing Runtime inputs in $Manifest" }
$lines = @{}
foreach ($path in $paths) { $lines[$path] = @{} }
# LCOV can contain several records for one source file, including nested classes.
# A line counts once and is covered if any of those records was hit.
$current = $null
$seen = 0
foreach ($record in [IO.File]::ReadLines((Resolve-Path -LiteralPath $Lcov).Path)) {
    if ($record.StartsWith('SF:')) {
        $current = $null
        if ($record.Replace('\','/') -match '/PurrNet/Runtime/(.+)$') {
            $path = $Matches[1]
            if (!$lines.ContainsKey($path)) { throw "Untracked LCOV file: $path" }
            $current = $lines[$path]
        }
    } elseif ($null -ne $current -and $record -match '^DA:(\d+),(\d+)') {
        $n = [int]$Matches[1]
        $current[$n] = $current[$n] -or [long]$Matches[2] -gt 0
        ++$seen
    }
}
if (!$seen) { throw "No Runtime line records in $Lcov" }
$results = foreach ($path in $paths) {
    $file = $lines[$path]
    $covered = 0
    foreach ($hit in $file.Values) { if ($hit) { ++$covered } }
    [pscustomobject]@{
        Task = $scope[$path] ?? 'Unassigned'
        RuntimeFile = $path
        Covered = $covered
        Coverable = $file.Count
    }
}
$results | Sort-Object Task,RuntimeFile | Export-Csv -LiteralPath $Output -Encoding utf8
$results | Group-Object Task | ForEach-Object {
    [pscustomobject]@{
        Task = $_.Name
        Files = $_.Count
        Covered = ($_.Group | Measure-Object Covered -Sum).Sum
        Coverable = ($_.Group | Measure-Object Coverable -Sum).Sum
    }
}
