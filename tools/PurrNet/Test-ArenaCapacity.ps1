#Requires -Version 7.2
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Results)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# Use the raw per-tick record as an independent check of server.csv.
$summary = foreach ($rooms in 1,2,4,8) {
    $folder = Join-Path $Results "$rooms-rooms"
    $clients = $rooms * 2
    $sample = Get-Item -LiteralPath "$folder/sample"
    $null = Get-Item -LiteralPath "$folder/done"
    $warmup = [double]::PositiveInfinity
    for ($i = 0; $i -lt $clients; $i++) {
        $ready = Get-Item -LiteralPath "$folder/ready$i"
        $null = Get-Item -LiteralPath "$folder/passed$i"
        $warmup = [math]::Min($warmup, ($sample.LastWriteTimeUtc - $ready.LastWriteTimeUtc).TotalSeconds)
    }
    $rows = @(Import-Csv -LiteralPath "$folder/server.csv")
    if ($rows.Count -ne 1 -or [int]$rows[0].peers -ne $clients) { throw "Unexpected seats: $folder" }
    $server = $rows[0]
    $ticks = @(Import-Csv -LiteralPath "$folder/process-ticks.csv")
    $duration = [double]$server.seconds
    if ($warmup -lt 29.99 -or ![double]::IsFinite($duration) -or $duration -lt 120 -or
        !$ticks.Count -or $ticks.Count -ne [int]$server.ticks) { throw "Incomplete sampling: $folder" }
    $times = @($ticks | ForEach-Object {
        $value = [double]$_.wall_us
        if (![double]::IsFinite($value) -or $value -le 0) { throw "Invalid tick duration: $folder" }
        $value
    } | Sort-Object)
    $p99 = $times[[int][math]::Ceiling(0.99 * $times.Count) - 1] / 1000
    $hz = $times.Count / $duration
    if (![double]::IsFinite([double]$server.p99_ms) -or ![double]::IsFinite([double]$server.hz) -or
        [math]::Abs($p99 - [double]$server.p99_ms) -gt 0.000051 -or
        [math]::Abs($hz - [double]$server.hz) -gt 0.001) { throw "Inconsistent summary: $folder" }
    [pscustomobject]@{
        Rooms = $rooms
        Clients = $clients
        Seconds = $duration
        Ticks = $times.Count
        Hz = [double]$server.hz
        P99ms = [double]$server.p99_ms
        Passed = $hz -ge 29.5 -and $p99 -le (1000.0/30)
    }
}
$summary
if ($summary.Passed -contains $false) { throw 'One or more Arena loads exceeded the tick budget.' }
