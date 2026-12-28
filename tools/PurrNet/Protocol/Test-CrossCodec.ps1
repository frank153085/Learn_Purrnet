#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Destination,
    [string]$Editor = 'C:/Program Files/Unity 2022.3.62f3/Editor/Unity.exe',
    [string]$Checkpoint
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/../Isolation.ps1"
$out = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
if (Test-Path -LiteralPath $out) { throw "Use a new directory: $out" }
$old = New-PurrProject -Destination "$out/old"
$new = New-PurrProject -Destination "$out/current" -Checkpoint $Checkpoint -WorkingTree:(!$Checkpoint)
foreach ($path in $old,$new) {
    $null = New-Item -ItemType Directory -Path "$path/Assets/Editor" -Force
    Copy-Item -LiteralPath "$PSScriptRoot/CrossCodec.cs.txt" -Destination "$path/Assets/Editor/CrossCodec.cs"
}

function Invoke-CodecPass([string]$Project, [string]$Name, [string]$From, [switch]$ExpectMismatch) {
    $argsForEditor = @('-quit','-executeMethod','CrossCodec.Run','-writeSamples',"$out/$Name.tsv")
    if ($From) { $argsForEditor += @('-readSamples',"$out/$From.tsv") }
    $log = "$out/$Name.log"
    $exitCodes = if ($ExpectMismatch) { 1 } else { 0 }
    $null = Invoke-PurrEditor -Editor $Editor -Project $Project -Log $log -Arguments $argsForEditor -ExitCodes $exitCodes
    if ($ExpectMismatch) {
        if (!(Select-String -LiteralPath $log -SimpleMatch 'InvalidDataException: Wire mismatch i32/1/full' -Quiet)) {
            throw "Mismatch did not identify the altered field in $log"
        }
    } elseif (!(Select-String -LiteralPath $log -SimpleMatch 'CROSS CODEC PASS' -Quiet)) {
        throw "No successful cross-read marker in $log"
    }
}

Invoke-CodecPass $old baseline
Invoke-CodecPass $new current baseline
Invoke-CodecPass $old reverse current
$hashes = @(Get-FileHash -LiteralPath "$out/baseline.tsv","$out/current.tsv","$out/reverse.tsv" | Group-Object Hash)
if ($hashes.Count -ne 1) { throw 'The three wire tables must be identical.' }
# Flip one payload bit while retaining the key, bit length, and valid Base64.
$rows = [IO.File]::ReadAllLines("$out/baseline.tsv")
$altered = 0
for ($i = 0; $i -lt $rows.Count; ++$i) {
    if (!$rows[$i].StartsWith("i32/1/full`t")) { continue }
    $header,$payload = $rows[$i].Split(':')
    $bytes = [Convert]::FromBase64String($payload)
    $bytes[0] = $bytes[0] -bxor 1
    $rows[$i] = $header + ':' + [Convert]::ToBase64String($bytes)
    $altered++
}
if ($altered -ne 1) { throw 'Expected exactly one mutation.' }
[IO.File]::WriteAllLines("$out/mutated.tsv", $rows)
Invoke-CodecPass $new negative mutated -ExpectMismatch
[pscustomobject]@{ samples = $rows.Count; sha256 = $hashes[0].Name; mismatchDetected = 'i32/1/full' } |
    ConvertTo-Json | Tee-Object -FilePath "$out/result.json"
