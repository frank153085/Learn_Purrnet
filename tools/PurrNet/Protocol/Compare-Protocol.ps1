#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Baseline,
    [Parameter(Mandatory)][string]$Candidate,
    [string]$Report
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$tables = @('rpc', 'slots', 'types', 'fields', 'assets', 'samples')

function Read-ProtocolTable([string]$Directory, [string]$Name) {
    $file = Join-Path $Directory "$Name.tsv"
    $rows = [System.Collections.Generic.SortedDictionary[string,string]]::new([StringComparer]::Ordinal)
    $number = 0
    foreach ($line in [IO.File]::ReadLines($file, [Text.UTF8Encoding]::new($false, $true))) {
        $number++
        $pair = $line.Split([char]9)
        if ($pair.Length -ne 2 -or !$pair[0] -or !$pair[1] -or $rows.ContainsKey($pair[0])) {
            throw "Bad or duplicate row $number in $file"
        }
        $rows.Add($pair[0], $pair[1])
    }
    if (!$number) { throw "Empty table $file" }
    return $rows
}

function Read-ProtocolCapture([string]$Path) {
    $directory = (Resolve-Path -LiteralPath $Path).ProviderPath
    $meta = Read-ProtocolTable $directory 'capture'
    if ($meta['schema'] -cne 'purr-protocol-v1' -or !$meta['revision'] -or !$meta['unity'] -or !$meta['target']) {
        throw "Unsupported or incomplete capture $directory"
    }
    $capture = @{ meta = $meta }
    foreach ($name in $tables) {
        $rows = Read-ProtocolTable $directory $name
        if ([string]$rows.Count -cne $meta["count.$name"]) {
            throw "Incomplete $name table in $directory. Expected $($meta["count.$name"]), got $($rows.Count)."
        }
        $capture[$name] = $rows
    }
    foreach ($row in $capture.samples.GetEnumerator()) {
        if ($row.Value -cnotmatch '^.+\|codec=(full|delta|fallback)\|bits=([1-9][0-9]*)\|hex=([A-F0-9]+)$' -or
            $Matches[3].Length -ne 2 * [math]::Ceiling([long]$Matches[2] / 8)) {
            throw "Malformed wire sample $($row.Key) in $directory"
        }
    }
    return $capture
}

function Compare-ProtocolTable([string]$Name, $Old, $New) {
    $keys = [System.Collections.Generic.SortedSet[string]]::new([StringComparer]::Ordinal)
    $keys.UnionWith($Old.Keys)
    $keys.UnionWith($New.Keys)
    foreach ($key in $keys) {
        if (!$Old.ContainsKey($key)) { $kind = 'added' }
        elseif (!$New.ContainsKey($key)) { $kind = 'removed' }
        elseif (![string]::Equals($Old[$key], $New[$key], [StringComparison]::Ordinal)) { $kind = 'changed' }
        else { continue }
        [pscustomobject]@{
            table = $Name
            key = $key
            kind = $kind
            before = if ($Old.ContainsKey($key)) { $Old[$key] }
            after = if ($New.ContainsKey($key)) { $New[$key] }
        }
    }
}

try {
    $left = Read-ProtocolCapture $Baseline
    $right = Read-ProtocolCapture $Candidate
    foreach ($key in @('unity', 'target')) {
        if ($left.meta[$key] -cne $right.meta[$key]) {
            throw "Different $key environments. $($left.meta[$key]) and $($right.meta[$key])."
        }
    }
    $differences = @(foreach ($name in $tables) { Compare-ProtocolTable $name $left[$name] $right[$name] })
    $result = [ordered]@{
        baseline = $left.meta
        candidate = $right.meta
        equal = $differences.Count -eq 0
        differenceCount = $differences.Count
        differences = $differences
    }
    if ($Report) {
        $dest = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Report)
        foreach ($path in @($Baseline, $Candidate)) {
            foreach ($name in $tables + 'capture') {
                if ($dest -eq (Resolve-Path -LiteralPath (Join-Path $path "$name.tsv")).ProviderPath) {
                    throw 'The report path would overwrite a capture table.'
                }
            }
        }
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest))
        [IO.File]::WriteAllText($dest, ($result | ConvertTo-Json -Depth 6), [Text.UTF8Encoding]::new($false))
    }
    Write-Output "Protocol $($left.meta['revision']) -> $($right.meta['revision']) | differences=$($differences.Count)"
    foreach ($row in ($differences | Select-Object -First 20)) {
        Write-Output "$($row.kind) $($row.table) $($row.key) | $($row.before) -> $($row.after)"
    }
    if ($differences.Count -gt 20) { Write-Output 'Use -Report for the complete diff.' }
    if ($differences.Count) { exit 1 }
    exit 0
}
catch {
    Write-Error -ErrorAction Continue -Message ("Protocol comparison failed. " + $_.Exception.Message)
    exit 2
}
