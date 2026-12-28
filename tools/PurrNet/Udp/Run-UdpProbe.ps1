[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ServerExe,
    [Parameter(Mandatory)][string]$ClientExe,
    [Parameter(Mandatory)][string]$Results,
    [string]$SecondClientExe,
    [ValidateRange(1024, 65535)][int]$Port = 17396,
    [ValidateRange(0, 36000)][int]$SampleTicks = 0,
    [ValidateSet('Observe', 'Baseline', 'Fixed')][string]$Expect = 'Observe',
    [switch]$Weak,
    [switch]$Reorder
)
$ErrorActionPreference = 'Stop'
if (!$SecondClientExe) { $SecondClientExe = $ClientExe }
$executables = [ordered]@{server = $ServerExe; a = $ClientExe; b = $SecondClientExe}
foreach ($name in @('server', 'a', 'b')) {
    $item = Get-Item -LiteralPath $executables[$name]
    if ($item.PSIsContainer -or $item.Extension -ne '.exe') { throw "Expected a Player executable at $item" }
    $executables[$name] = $item.FullName
}
if (Test-Path -LiteralPath $Results) { throw "Use a new result directory. Already exists: $Results" }
$folder = (New-Item -ItemType Directory -Path $Results).FullName
$processes = @{}
$memory = @{}
$limit = [DateTime]::UtcNow.AddSeconds(150 + $SampleTicks / 10)

function Start-UdpParticipant([string]$Role) {
    $arguments = @('-batchmode', '-nographics', '-logFile', ('"{0}\{1}.log"' -f $folder, $Role),
        '-udpRole', $Role, '-udpResults', ('"{0}"' -f $folder), '-udpPort', $Port,
        '-udpWeak', [int]$Weak.IsPresent, '-udpTicks', $SampleTicks)
    if ($Reorder) { $arguments += '-udpReorder' }
    $processes[$Role] = Start-Process -FilePath $executables[$Role] -WindowStyle Hidden -PassThru -ArgumentList $arguments
    $memory[$Role] = [pscustomobject]@{ role = $Role; peak_working_set_bytes = 0L; polls = 0 }
}

function Wait-UdpPoll {
    if ([DateTime]::UtcNow -ge $limit) { throw "Timed out waiting for UDP probes. See $folder" }
    foreach ($role in $processes.Keys) {
        $child = $processes[$role]
        # Mono may report PeakWorkingSet64 as zero. Query the process from the Windows host.
        if (!$child.HasExited) {
            try {
                $child.Refresh()
                $entry = $memory[$role]
                $entry.peak_working_set_bytes = [Math]::Max($entry.peak_working_set_bytes,
                    [Math]::Max($child.PeakWorkingSet64, $child.WorkingSet64))
                $entry.polls++
            } catch {
                if (!$child.HasExited) { throw }
            }
        }
        if ($child.HasExited -and ($child.ExitCode -ne 0 -or !(Test-Path -LiteralPath "$folder/$role.pass"))) {
            throw "Process $role exited with $($child.ExitCode) without a successful run. See $folder/$role.log"
        }
    }
    Start-Sleep -Milliseconds 150
}

[ordered]@{
    executables = $executables
    port = $Port
    weak = $Weak.IsPresent
    reorder = $Reorder.IsPresent
    sampleWindow = 'One second of warmup, then N server post-tick intervals with one array assignment per tick'
    sampleTicks = $SampleTicks
    expected = $Expect
    utcStart = [DateTime]::UtcNow.ToString('o')
} | ConvertTo-Json | Set-Content -LiteralPath "$folder/run.json" -Encoding UTF8
try {
    Start-UdpParticipant 'server'
    while (!(Test-Path -LiteralPath "$folder/server.listening")) { Wait-UdpPoll }
    Start-UdpParticipant 'a'
    Start-UdpParticipant 'b'
    while (@($processes.Values | Where-Object { !$_.HasExited }).Count) { Wait-UdpPoll }
    Wait-UdpPoll
    $memory.Values | Sort-Object role | Export-Csv -NoTypeInformation -LiteralPath "$folder/memory.csv"
    foreach ($role in $executables.Keys) {
        # A null graphics device reports the two built-in sprite shaders as unsupported.
        if (Select-String -LiteralPath "$folder/$role.log" -Pattern '(?i)exception:|UDP timeout|^error:(?! Shader Sprites/(Default|Mask) shader is not supported on this GPU)' -Quiet) {
            throw "Unexpected error in $folder/$role.log"
        }
    }
    foreach ($role in @('a', 'b')) {
        if ($Weak -and !(Select-String -LiteralPath "$folder/$role.log" -Pattern 'weak network RTT=96-104ms' -Quiet)) {
            throw "Missing weak network configuration for $role"
        }
        $records = @(Import-Csv -LiteralPath "$folder/$role.csv")
        if ($records.Count -ne 1) { throw "Missing result for $role" }
        $row = $records[0]
        $pair = "$($row.array)/$($row.queue)"
        if ($row.array -notin @('0', '7') -or $row.queue -notin @('0', '1') -or
            ($Expect -eq 'Baseline' -and $pair -ne '0/1') -or ($Expect -eq 'Fixed' -and $pair -ne '7/0')) {
            throw "Unexpected array/queue from $role ($pair) for $Expect"
        }
        Write-Output "UDP $role array/queue=$pair x=$($row.x)"
    }
    if ($Reorder -and !(Select-String -LiteralPath "$folder/a.log" -Pattern 'reordered pose ticks' -Quiet)) {
        throw 'Missing controlled pose reordering on client A'
    }
    if ($SampleTicks) {
        $stats = Import-Csv -LiteralPath "$folder/ticks.csv"
        if ([int]$stats.ticks -ne $SampleTicks -or [double]$stats.hz -le 0 -or [long]$stats.sent_bytes -le 0 -or
            $memory.server.peak_working_set_bytes -le 0) {
            throw "Incomplete sample at $folder/ticks.csv"
        }
        Write-Output "UDP server $($stats.ticks) ticks, $($stats.hz) Hz, P95 $($stats.p95_ms) ms, peak $($memory.server.peak_working_set_bytes) bytes"
    }
    Write-Output "UDP transport, RPC, pose, reconnect and lifecycle PASS. Sync checks: $Expect. Logs: $folder"
}
finally {
    foreach ($child in $processes.Values) {
        if (!$child.HasExited) { $child.Kill(); $child.WaitForExit(5000) | Out-Null }
        $child.Dispose()
    }
}
