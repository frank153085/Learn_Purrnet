param(
    [string]$DevelopmentBuild='Builds/ArenaDev',
    [string]$ProbeBuild='obj/ArenaQA/Client',
    [int]$Port=16765
)
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/../../../..").Path
$matrix=Join-Path $root ('obj/ArenaQA/M5-pairs-'+(Get-Date -Format yyyyMMdd-HHmmss))
New-Item -ItemType Directory -Path $matrix | Out-Null
Write-Output "Snapshot matrix $matrix"
$before=@()
$after=@()
$packages=@{DevelopmentBuild=$DevelopmentBuild;ProbeBuild=$ProbeBuild;Port=$Port}
function RunCase([string]$name,[hashtable]$arguments){
    $run=$null
    & "$PSScriptRoot/RunWaveCheck.ps1" @packages @arguments | ForEach-Object {
        Write-Host $_
        if($_ -like 'Arena results *'){$run=$_.Substring('Arena results '.Length)}
    }
    if(!$run){throw "No results for $name"}
    $folder=Join-Path $run '8-rooms'
    Add-Content -LiteralPath "$matrix/runs.txt" -Value "$name $folder"
    return $folder
}
$options=@{Scenario='Capacity';LoadProfile='Heavy';Detailed=$true;Enemies=24;Rockets=64;WarmupSeconds=10;SampleSeconds=45}
foreach($round in 1..3){
    # Reverse the middle pair to reduce bias from test order.
    $order=if($round -eq 2){'B','A'}else{'A','B'}
    foreach($arm in $order){
        $folder=RunCase "$round-$arm" ($options+@{RocketRuns=($arm -eq 'B')})
        if($arm -eq 'A'){$before+=$folder}else{$after+=$folder}
    }
}
& python -B "$PSScriptRoot/CompareSnapshots.py" --baseline $before --candidate $after | Out-File -Encoding utf8 "$matrix/decision.json"
if($LASTEXITCODE){throw 'Snapshot comparison failed'}
$null=RunCase ordinary @{Scenario='Capacity';Rooms=@(8);Detailed=$true}
Write-Output "Results $matrix/decision.json"
