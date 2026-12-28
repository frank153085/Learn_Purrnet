param(
    [string]$DevelopmentBuild='Builds/ArenaDev',
    [string]$ProbeBuild='obj/ArenaQA/Client',
    [string]$AllocationBuild,
    [int]$Port=17640,
    [switch]$Quick,
    [ValidateSet('All','Matrix','Soak')][string]$Part='All',
    [ValidateRange(1,86400)][int]$SoakSeconds=7200
)
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/../../../..").Path
$index=Join-Path $root ('obj/ArenaQA/M4-'+(Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Path $index | Out-Null
Write-Output "M4 run directory $index"
$manifest=Join-Path $index 'runs.csv'
'series,directory' | Set-Content -LiteralPath $manifest
$packages=@{DevelopmentBuild=$DevelopmentBuild; ProbeBuild=$ProbeBuild; Port=$Port}
function Invoke-Case([string]$label,[hashtable]$options){
    $directory=$null
    try {
        & "$PSScriptRoot/RunWaveCheck.ps1" @packages @options | ForEach-Object {
            Write-Host $_
            if($_ -like 'Arena results *'){$directory=$_.Substring('Arena results '.Length).Trim()}
        }
    } catch {
        if(!($label -like 'heavy-*' -and $_.Exception.Message -like 'Tick budget or frequency failed*')){throw}
        Write-Warning $_
    } finally {
        if($directory){('"'+$label+'","'+$directory+'"') | Add-Content -LiteralPath $manifest}
    }
}
if($Part -ne 'Soak'){
    Invoke-Case baseline @{Scenario='Capacity'; Rooms=@(1,2,4,8)}
    Invoke-Case detailed @{Scenario='Capacity'; Rooms=@(8); Detailed=$true}
    $stress=if($Quick){@{WarmupSeconds=10;SampleSeconds=45}}else{@{}}
    foreach($load in @(@(6,8),@(12,24),@(24,64))){
        Invoke-Case ("heavy-"+$load[0]+'-'+$load[1]) (@{Scenario='Capacity';LoadProfile='Heavy';Detailed=$true;Enemies=$load[0];Rockets=$load[1]} + $stress)
    }
    Invoke-Case storm (@{Scenario='Capacity';LoadProfile='Storm';Detailed=$true;Rockets=4} + $stress)
    Invoke-Case mixed @{Scenario='Mixed';MeasureMixed=$true;Detailed=$true}
    if($AllocationBuild){
        $packages.DevelopmentBuild=$AllocationBuild
        try {
            Invoke-Case gc-profile @{Scenario='Capacity';Rooms=@(8);WarmupSeconds=5;SampleSeconds=20}
        } finally {
            $packages.DevelopmentBuild=$DevelopmentBuild
        }
    }
}
if($Part -ne 'Matrix'){
    if($Quick -and !$PSBoundParameters.ContainsKey('SoakSeconds')){$SoakSeconds=300}
    Invoke-Case soak @{Scenario='Capacity';LoadProfile='Soak'; SoakSeconds=$SoakSeconds}
}
Write-Output "Completed $manifest"
