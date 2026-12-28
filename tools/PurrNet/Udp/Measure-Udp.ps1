#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Player,
    [Parameter(Mandatory)][string]$Results,
    [Parameter(Mandatory)][ValidateSet('Baseline','Fixed')][string]$Expect,
    [ValidateRange(2,20)][int]$Rounds = 3,
    [ValidateRange(20,36000)][int]$SampleTicks = 300,
    [ValidateRange(1024,65490)][int]$Port = 17500
)
$ErrorActionPreference = 'Stop'
$exe = (Get-Item -LiteralPath $Player).FullName
$directory = (New-Item -ItemType Directory -Path $Results).FullName
$all = [Collections.Generic.List[object]]::new()
$nextPort = $Port
foreach ($round in 1..$Rounds) {
    foreach ($network in 'normal','weak') {
        $path = Join-Path $directory "$network-$round"
        & "$PSScriptRoot/Run-UdpProbe.ps1" -ServerExe $exe -ClientExe $exe -Results $path -Expect $Expect `
            -Weak:($network -eq 'weak') -SampleTicks $SampleTicks -Port ($nextPort++) | Out-Host
        $sample = Import-Csv -LiteralPath "$path/ticks.csv"
        $server = Import-Csv -LiteralPath "$path/memory.csv" | Where-Object role -eq server
        if ($sample.Count -ne 1 -or $server.Count -ne 1 -or $sample.rate -ne 20 -or
            [double]$sample.p95_ms -lt [double]$sample.p50_ms -or [long]$sample.main_thread_bytes -lt 0 -or
            [long]$sample.sent_packets -le 0 -or [long]$sample.received_packets -le 0 -or
            [int]$sample.end_queued_packets -lt 0 -or [int]$sample.peak_queued_packets -lt [int]$sample.end_queued_packets) {
            throw "Bad measurement: $path"
        }
        $all.Add([pscustomobject]@{
            network = $network
            run = $round
            ticks = $sample.ticks
            hz = $sample.hz
            p50_ms = $sample.p50_ms
            p95_ms = $sample.p95_ms
            main_thread_bytes = $sample.main_thread_bytes
            sent_bytes = $sample.sent_bytes
            received_bytes = $sample.received_bytes
            sent_packets = $sample.sent_packets
            received_packets = $sample.received_packets
            peak_queued_packets = $sample.peak_queued_packets
            end_queued_packets = $sample.end_queued_packets
            server_peak_bytes = $server.peak_working_set_bytes
        })
        $all | Export-Csv -LiteralPath "$directory/runs.csv" -Encoding utf8
    }
}
$summary = foreach ($network in 'normal','weak') {
    $runs = @($all | Where-Object network -eq $network)
    foreach ($metric in 'hz','p50_ms','p95_ms','main_thread_bytes','sent_bytes','received_bytes','server_peak_bytes',
        'sent_packets','received_packets','peak_queued_packets','end_queued_packets') {
        $values = @($runs | ForEach-Object { [double]$_.$metric } | Sort-Object)
        $mid = [int][math]::Floor($values.Count / 2)
        $median = if ($values.Count % 2) { $values[$mid] } else { ($values[$mid-1] + $values[$mid]) / 2 }
        [pscustomobject]@{
            network = $network
            metric = $metric
            rounds = $values.Count
            min = $values[0]
            median = $median
            max = $values[-1]
        }
    }
}
$summary | Export-Csv -LiteralPath "$directory/summary.csv" -Encoding utf8
$summary
