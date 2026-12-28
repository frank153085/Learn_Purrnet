#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Previous,
    [Parameter(Mandatory)][string]$Candidate,
    [Parameter(Mandatory)][string]$Results,
    [ValidateRange(1024,65532)][int]$Port = 20721,
    [switch]$ReadOnly
)
$ErrorActionPreference = 'Stop'

function Get-PlaybackTime([string[]]$Events, [string]$Event) {
    $hits = @($Events | Where-Object { $_ -match $Event })
    if ($hits.Count -ne 1 -or $hits[0] -notmatch ' t=([0-9.]+) tick=') {
        throw "Expected one timestamp for $Event"
    }
    [double]::Parse($Matches[1], [Globalization.CultureInfo]::InvariantCulture)
}

if ((Get-FileHash "$Previous/fixture.csv").Hash -ne (Get-FileHash "$Candidate/fixture.csv").Hash) {
    throw 'Compare builds produced with identical UDP fixtures.'
}
$players = @{
    before = (Get-Item -LiteralPath "$Previous/Player/UdpProbe.exe").FullName
    after = (Get-Item -LiteralPath "$Candidate/Player/UdpProbe.exe").FullName
}
if ($players.before -eq $players.after) { throw 'Provide two independent builds.' }
if (!$ReadOnly) { $null = New-Item -ItemType Directory -Path $Results }

$measurements = foreach ($server in 'before','after') {
    foreach ($order in 'ab','ba') {
        $folder = Join-Path $Results "$server-$order"
        $clients = if ($order -eq 'ab') { @{ a='before'; b='after' } } else { @{ a='after'; b='before' } }
        if (!$ReadOnly) {
            & "$PSScriptRoot/Run-UdpProbe.ps1" -ServerExe $players[$server] `
                -ClientExe $players[$clients.a] -SecondClientExe $players[$clients.b] `
                -Results $folder -Expect Fixed -Port $Port | Out-Host
            ++$Port
        }
        $run = Get-Content -LiteralPath "$folder/run.json" -Raw | ConvertFrom-Json
        if ($run.executables.server -ne $players[$server] -or $run.expected -ne 'Fixed' -or
            $run.weak -or $run.reorder -or !(Test-Path -LiteralPath "$folder/server.pass")) {
            throw "Unexpected scenario or incomplete server in $folder"
        }
        foreach ($role in 'a','b') {
            $version = $clients[$role]
            if ($run.executables.$role -ne $players[$version] -or !(Test-Path -LiteralPath "$folder/$role.pass")) {
                throw "Unexpected build or incomplete client in $folder/$role"
            }
            $events = @(Get-Content -LiteralPath "$folder/$role.log" | Where-Object { $_ -like "UDP $role t=*" })
            $spawn = Get-PlaybackTime $events ' spawn 1 instance='
            $wait = Get-PlaybackTime $events ' wait for observer updates$'
            $done = Get-PlaybackTime $events ' array,queue,x=7,0,'
            if ($spawn -gt $wait -or $wait -gt $done) { throw "Invalid event order in $folder/$role" }
            [pscustomobject]@{
                run = "$server-$order"
                server = $server
                role = $role
                client = $version
                fromSpawnSeconds = [math]::Round($done - $spawn, 3)
                observerWaitSeconds = [math]::Round($done - $wait, 3)
            }
        }
    }
}
if (!$ReadOnly) { $measurements | Export-Csv -LiteralPath "$Results/playback.csv" -Encoding utf8 }
$measurements
