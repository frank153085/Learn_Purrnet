param(
    [ValidateSet('Combat','Rooms','Release')][string]$Tier='Combat',
    [string]$DevelopmentBuild='Builds/ArenaDev',
    [string]$ReleaseBuild='Builds/Arena',
    [string]$ProbeBuild='obj/ArenaQA/Client',
    [string]$UnityEditor='C:/Program Files/Unity 2022.3.62f3/Editor/Unity.exe',
    [string]$RangeProject,
    [int]$Port=17340
)
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/../../../..").Path
if (!$RangeProject) { $RangeProject=$root }
$RangeProject=(Resolve-Path $RangeProject).Path
Push-Location $root
try {
    $rangeLog=Join-Path $root ('obj/ArenaQA/range-'+(Get-Date -Format yyyyMMdd-HHmmss)+'.log')
    New-Item -ItemType Directory -Force (Split-Path $rangeLog) | Out-Null
    $process=Start-Process -FilePath $UnityEditor -WindowStyle Hidden -PassThru -Wait -ArgumentList @(
        '-batchmode','-projectPath',('"'+$RangeProject+'"'),'-executeMethod',
        'LearnPurrnet.Arena.Editor.ArenaRangeCheck.Run','-logFile',('"'+$rangeLog+'"'))
    if ($process.ExitCode -ne 0 -or !(Select-String -LiteralPath $rangeLog -Pattern 'RANGE PASS' -Quiet)) {
        throw "Offline range failed. See $rangeLog"
    }
    & "$PSScriptRoot/RunMatchCheck.ps1" -Port $Port -ProbeBuild $ProbeBuild -ServerBuild $ReleaseBuild
    if ($LASTEXITCODE) {throw 'Match smoke failed'}
    if ($Tier -ne 'Combat') {
        foreach ($case in @('Diagnostics','Coop','CoopTie','Restart','InitialLoad','Recovery','Mixed','RoundTasks','RoomLimits','CommandRoutes','ViewRecovery')) {
            & "$PSScriptRoot/RunWaveCheck.ps1" -Scenario $case -ProbeBuild $ProbeBuild -DevelopmentBuild $DevelopmentBuild -Port (++$Port)
        }
    }
    if ($Tier -eq 'Release') {
        foreach ($case in @('Release','Capacity')) {
            & "$PSScriptRoot/RunWaveCheck.ps1" -Scenario $case -ProbeBuild $ProbeBuild -DevelopmentBuild $DevelopmentBuild -ReleaseBuild $ReleaseBuild -Port (++$Port)
        }
    }
} finally {Pop-Location}
