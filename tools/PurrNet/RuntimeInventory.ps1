# Each extraction inherits its original review unit. Keep the source paths of
# historical releases immutable, even if a later checkpoint removed a file.
function Get-RuntimeInventory {
    param(
        [ValidateSet('eadd859','f74359a','0646e97')][string]$Revision,
        [string]$Extractions = "$PSScriptRoot/RuntimeExtractions.csv"
    )
    $files = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    foreach ($row in Import-Csv -LiteralPath "$PSScriptRoot/RuntimeScope-eadd859.csv") {
        $files.Add($row.RuntimeFile, $row.Task)
    }
    if ($files.Count -ne 503) { throw 'Expected 503 files in the original inventory' }
    $added = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    $lifecycle = 'CoreModules/HierarchyV2/HierarchyV2.Lifecycle.cs'
    if ($Revision -eq 'eadd859') { $added.Add($lifecycle, '1.01') }
    else { $files.Add($lifecycle, '1.01') }
    if ($Revision -eq '0646e97') {
        foreach ($old in 'CoreModules/Hierarchy/HierarchyHistory.cs',
                'CoreModules/NetworkTransform/NetworkTransformModule.SendGroups.cs') {
            if (!$files.Remove($old)) { throw "Expected the historical file $old" }
        }
        foreach ($row in Import-Csv -LiteralPath $Extractions) {
            if (!$files.ContainsKey($row.Source) -or $files.ContainsKey($row.RuntimeFile) -or
                $row.RuntimeFile -notmatch '^[^/].*\.cs$' -or $row.Task -notmatch '^[1-5]\.\d{1,2}$') {
                throw "Invalid extraction $($row.RuntimeFile) from $($row.Source)"
            }
            $added.Add($row.RuntimeFile, $files[$row.Source])
        }
    }
    [pscustomobject]@{ Baseline = $files; Additions = $added }
}
