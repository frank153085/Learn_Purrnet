#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Baseline,
    [Parameter(Mandatory)][string]$Candidate,
    [Parameter(Mandatory)][string]$BaselineTypes,
    [Parameter(Mandatory)][string]$CandidateTypes,
    [Parameter(Mandatory)][string]$Destination,
    [ValidateSet('eadd859','f74359a')][string]$BaselineRevision = 'eadd859'
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Read-Inventory([string]$Path, [string]$Key) {
    $rows = [Collections.Generic.Dictionary[string, object]]::new([StringComparer]::Ordinal)
    foreach ($row in Import-Csv -LiteralPath $Path) {
        $rows.Add($row.$Key, $row)
    }
    if (!$rows.Count) { throw "Empty inventory in $Path" }
    return $rows
}

$scope = Read-Inventory "$PSScriptRoot/RuntimeScope-eadd859.csv" RuntimeFile
$before = Read-Inventory $Baseline Path
$after = Read-Inventory $Candidate Path
$oldTypes = Read-Inventory $BaselineTypes Type
$newTypes = Read-Inventory $CandidateTypes Type
$prefix = 'Runtime/'
if ($scope.Count -ne 503) { throw 'Expected the frozen 503-file eadd859 inventory' }
$additions = @{ 'CoreModules/HierarchyV2/HierarchyV2.Lifecycle.cs' = '1.01' }
if ($BaselineRevision -eq 'f74359a') {
    foreach ($file in $additions.Keys) {
        $scope.Add($file, [pscustomobject]@{ Task = $additions[$file] })
    }
}
if (@($before.Keys | Where-Object { $_.StartsWith($prefix) }).Count -ne $scope.Count) {
    throw "Expected the $($scope.Count)-file $BaselineRevision baseline"
}
foreach ($file in $scope.Keys) {
    if (!$before.ContainsKey("$prefix$file")) { throw "Missing baseline file $file" }
}
$paths = [Collections.Generic.SortedSet[string]]::new($before.Keys, [StringComparer]::Ordinal)
$paths.UnionWith($after.Keys)
$files = foreach ($path in $paths) {
    $old = $before[$path]
    $new = $after[$path]
    foreach ($item in $old,$new) {
        if ($item -and $item.NormalizedSHA256 -notmatch '^[0-9a-f]{64}$') { throw "Missing hash for $path" }
    }
    $status = if (!$old) { 'Added' } elseif (!$new) { 'Removed' }
        elseif ($old.NormalizedSHA256 -ne $new.NormalizedSHA256) { 'Changed' } else { 'Unchanged' }
    $task = ''
    if ($path.StartsWith($prefix)) {
        $name = $path.Substring($prefix.Length)
        $task = if ($old) { $scope[$name].Task } else { $additions[$name] }
        if (!$task) { throw "No task assigned to $name" }
    }
    [pscustomobject]@{
        Area = $path.Split('/')[0]
        Task = $task
        Path = $path
        Status = $status
        Baseline = ${old}?.NormalizedSHA256
        Candidate = ${new}?.NormalizedSHA256
    }
}
$changes = foreach ($item in $oldTypes.Values) {
    if (!$newTypes.ContainsKey($item.Type)) {
        [pscustomobject]@{ Status = 'Removed'; Type = $item.Type; Category = $item.Category; Source = $item.Source }
    }
}
$changes = @($changes) + @(foreach ($item in $newTypes.Values) {
    if (!$oldTypes.ContainsKey($item.Type)) {
        [pscustomobject]@{ Status = 'Added'; Type = $item.Type; Category = $item.Category; Source = $item.Source }
    }
})
if (Test-Path -LiteralPath $Destination) { throw "Use a new directory: $Destination" }
$null = New-Item -ItemType Directory -Path $Destination
$files | Export-Csv "$Destination/files.csv" -Encoding utf8
$changes | Sort-Object Status, Type | Export-Csv "$Destination/types.csv" -Encoding utf8
$files | Group-Object Area,Status | Select-Object Name,Count
$changes | Group-Object Status | Select-Object Name,Count
