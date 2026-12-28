#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Baseline,
    [Parameter(Mandatory)][string]$Destination
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$Baseline = (Resolve-Path -LiteralPath $Baseline).ProviderPath
$Destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
if (Test-Path -LiteralPath $Destination) { throw "Use a new directory: $Destination" }
$compare = Join-Path $PSScriptRoot 'Compare-Protocol.ps1'
$tables = 'rpc', 'slots', 'types', 'fields', 'assets', 'samples'
$copy = Join-Path $Destination 'copy'
[void][IO.Directory]::CreateDirectory($copy)
foreach ($name in $tables + 'capture') {
    Copy-Item -LiteralPath (Join-Path $Baseline "$name.tsv") -Destination $copy
}

function Invoke-ProtocolCheck([string]$Name, [int]$Expected) {
    $report = Join-Path $Destination "$Name.json"
    if ($Expected -eq 2) {
        $errorLog = Join-Path $Destination "$Name.log"
        & $compare -Baseline $Baseline -Candidate $copy -Report $report 2> $errorLog
        if (!(Select-String -LiteralPath $errorLog -SimpleMatch 'Incomplete fields table' -Quiet)) {
            throw "Missing diagnostic for the truncated fields table. See $errorLog."
        }
    }
    else {
        & $compare -Baseline $Baseline -Candidate $copy -Report $report
    }
    if ($LASTEXITCODE -ne $Expected) { throw "$Name expected exit $Expected, got $LASTEXITCODE" }
}

function Set-ProtocolExample([string]$Table, [string]$Pattern, [scriptblock]$Map) {
    $path = Join-Path $copy "$Table.tsv"
    $lines = [IO.File]::ReadAllLines($path)
    for ($i = 0; $i -lt $lines.Length; $i++) {
        if ($lines[$i] -cnotmatch $Pattern) { continue }
        $pair = $lines[$i].Split([char]9)
        $replacement = & $Map $pair[1]
        $lines[$i] = $pair[0] + [char]9 + $replacement
        [IO.File]::WriteAllLines($path, $lines)
        return
    }
    throw "No $Table row matching $Pattern."
}

Invoke-ProtocolCheck 'identical' 0
Set-ProtocolExample rpc '\|immediate=(True|False)$' {
    param($v)
    $v.Substring(0, $v.LastIndexOf('=') + 1) + (!$v.EndsWith('True'))
}
Set-ProtocolExample slots '\t<null>$' { 'occupied' }
Set-ProtocolExample types '\t[0-9]+$' { param($v) ([uint32]$v -bxor 1).ToString() }
Set-ProtocolExample assets '\|persistent=.+$' { param($v) $v + 'x' }
Set-ProtocolExample samples '/delta\t' {
    param($v)
    $n = $v.IndexOf('|hex=') + 5
    $byte = [Convert]::ToByte($v.Substring($n, 2), 16) -bxor 1
    $v.Substring(0, $n) + $byte.ToString('X2') + $v.Substring($n + 2)
}
# Swap field values under their original ordinals. Sorting the file must not hide a reorder.
$fieldsPath = Join-Path $copy 'fields.tsv'
$lines = [IO.File]::ReadAllLines($fieldsPath)
$swapped = $false
for ($i = 1; $i -lt $lines.Length; ++$i) {
    $a = $lines[$i - 1].Split([char]9)
    $b = $lines[$i].Split([char]9)
    if (!$a[0].EndsWith('/0000') -or $b[0] -cne ($a[0] -creplace '0000$', '0001')) { continue }
    $lines[$i - 1] = $a[0] + [char]9 + $b[1]
    $lines[$i] = $b[0] + [char]9 + $a[1]
    $swapped = $true
    break
}
if (!$swapped) { throw 'No two-field record found.' }
[IO.File]::WriteAllLines($fieldsPath, $lines)
Invoke-ProtocolCheck 'mutated' 1
$changes = (Get-Content -Raw -LiteralPath (Join-Path $Destination 'mutated.json') | ConvertFrom-Json).differences
if ($changes.Count -ne 7) { throw "Expected 7 differences, got $($changes.Count)." }
foreach ($name in $tables) {
    $expected = if ($name -eq 'fields') { 2 } else { 1 }
    if (@($changes | Where-Object { $_.table -ceq $name -and $_.kind -ceq 'changed' }).Count -ne $expected) {
        throw "Missed a change in $name."
    }
}

# A missing row must not be reported as a complete successful comparison.
try {
    [IO.File]::WriteAllLines($fieldsPath, [string[]]$lines[1..($lines.Length - 1)])
    Invoke-ProtocolCheck 'incomplete' 2
}
finally {
    [IO.File]::WriteAllLines($fieldsPath, $lines)
}
Write-Output 'PASS. Identical captures, six categories of differences, and an incomplete capture.'
exit 0
