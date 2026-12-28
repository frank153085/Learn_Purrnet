param(
    [ValidateSet('Coop','CoopTie','Restart','Recovery','InitialLoad','Release','Capacity','Mixed','RoundTasks','Diagnostics','RoomLimits','CommandRoutes','ViewRecovery')][string]$Scenario='Coop',
    [ValidateSet(1,2,4,8)][int[]]$Rooms=@(1,2,4,8),
    [switch]$CaptureView,
    [ValidateSet('Capacity','Heavy','Storm','Soak')][string]$LoadProfile='Capacity',
    [switch]$Detailed,
    [switch]$RocketRuns,
    [ValidateRange(1,120)][int]$SampleSeconds=120,
    [ValidateRange(0,30)][int]$WarmupSeconds=30,
    [switch]$MeasureMixed,
    [ValidateRange(3,256)][int]$Enemies=3,
    [ValidateRange(1,256)][int]$Rockets=4,
    [ValidateRange(1,86400)][int]$SoakSeconds=7200,
    [string]$ReleaseBuild='Builds/Arena',
    [int]$Port=15320,
    [string]$ProbeBuild='obj/ArenaQA/Client',
    [string]$DevelopmentBuild='Builds/ArenaDev'
)
$ErrorActionPreference='Stop'
$project=(Resolve-Path "$PSScriptRoot/../../../..").Path
$serverExe=Join-Path $project "$DevelopmentBuild/Server/ArenaServer.exe"
$clientExe=Join-Path $project "$ProbeBuild/Probe.exe"
if($Scenario -in @('CoopTie','Recovery','InitialLoad','RoundTasks','RoomLimits','CommandRoutes','ViewRecovery')){$serverExe=$clientExe}
if($Scenario -eq 'Release'){$serverExe=Join-Path $project "$ReleaseBuild/Server/ArenaServer.exe"}
foreach($exe in @($serverExe,$clientExe)){if(!(Test-Path -LiteralPath $exe)){throw "Missing $exe"}}
$series=if($Scenario -eq 'Capacity'){"$LoadProfile-e$Enemies-r$Rockets-detail$([int]$Detailed.IsPresent)"}else{$Scenario}
$run=Join-Path $project ('obj/ArenaQA/'+$series+'-'+(Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -Type Directory -Path $run | Out-Null
Write-Output "Arena results $run"
if($Scenario -in @('Recovery','InitialLoad','Release')){$Rooms=@(1)}elseif($Scenario -ne 'Capacity'){$Rooms=@(2)}
if($Scenario -eq 'CommandRoutes'){$Rooms=@(4)}
if($Scenario -eq 'Capacity' -and $LoadProfile -in @('Heavy','Storm')){$Rooms=@(8)}
if($Scenario -eq 'Capacity' -and $LoadProfile -eq 'Soak'){$Rooms=@(1)}
$benchmark=$Scenario -eq 'Capacity'
$soak=$benchmark -and $LoadProfile -eq 'Soak'
$loadName=if($MeasureMixed){'Mixed'}else{$LoadProfile}
$overBudget=@()
foreach($count in $Rooms){
    $folder=Join-Path $run "$count-rooms"
    New-Item -Type Directory -Path $folder | Out-Null
    $mixed=$Scenario -in @('Mixed','RoundTasks')
    $clients=if($Scenario -eq 'CommandRoutes'){12}elseif($Scenario -eq 'RoomLimits'){6}elseif($mixed){5}else{2*$count}
    $workers=@()
    $observer=$null
    $quotedFolder='"'+$folder+'"'
    $common=@('-arena-port',$Port,'-batchmode','-nographics','-job-worker-count',1)
    if($RocketRuns){$common+='-arena-rocket-runs'}
    try {
        $serverArgs=$common+@('-arena-server','-logFile',('"'+$folder+'/server.log"'))
        $serverArgs+=@('-arena-trace-dir',$quotedFolder)
        if(!$MeasureMixed -and $Scenario -notin @('Release','Capacity')){$serverArgs+=@('-arena-archive-failures',$quotedFolder)}
        if(($benchmark -or $MeasureMixed) -and !$soak){
            $serverArgs+=@('-arena-metrics',$quotedFolder,'-arena-profile',$loadName,'-arena-enemies',$Enemies,'-arena-rockets',$Rockets,'-arena-seconds',$SampleSeconds)
            if($Detailed){$serverArgs+='-arena-detail'}
        }
        if($soak){$serverArgs+=@('-arena-profile','Soak','-arena-soak-server',$quotedFolder,'-arena-soak-seconds',$SoakSeconds)}
        if($Scenario -eq 'CoopTie'){$serverArgs+=@('-arena-same-tick',$quotedFolder)}
        if($Scenario -in @('Recovery','InitialLoad')){$serverArgs+=@('-arena-recovery-server',$quotedFolder)}
        if($Scenario -eq 'RoundTasks'){$serverArgs+=@('-arena-task-server',$quotedFolder)}
        if($Scenario -eq 'ViewRecovery'){$serverArgs+=@('-arena-view-recovery',$quotedFolder)}
        if($Scenario -eq 'CommandRoutes'){$serverArgs+=@('-arena-route',$quotedFolder)}
        if($Scenario -eq 'RoomLimits'){
            $serverArgs+=@('-arena-limits-dir',$quotedFolder,'-arena-max-connections',5,'-arena-lobby-reserve',1,'-arena-max-rooms',3,'-arena-max-loads',1)
        }
        # The M4 storm deliberately exercises eight concurrent loads.
        if($LoadProfile -eq 'Storm'){$serverArgs+=@('-arena-max-loads',8)}
        $workers+=Start-Process -FilePath $serverExe -ArgumentList $serverArgs -WindowStyle Hidden -PassThru
        Start-Sleep -Seconds 2
        $workers[0].Refresh()
        $baselineBytes=[long]$workers[0].WorkingSet64
        $rss=[System.Collections.Generic.List[long]]::new()
        $nextSample=Get-Date
        if($Scenario -eq 'Restart'){
            $observerArgs=$common+@('-arena-lobby-probe','observe',$quotedFolder,'-logFile',('"'+$folder+'/observer.log"'))
            $observer=Start-Process -FilePath $clientExe -ArgumentList $observerArgs -WindowStyle Hidden -PassThru
            $readyBy=(Get-Date).AddSeconds(30)
            while(!(Test-Path "$folder/observer-ready")){
                if($observer.HasExited -or (Get-Date) -ge $readyBy){throw 'Lobby observer failed to connect'}
                Start-Sleep -Milliseconds 100
            }
        }
        foreach($i in 0..($clients-1)){
            $probe=if($mixed){'-arena-mixed'}elseif($Scenario -eq 'InitialLoad'){'-arena-lobby-probe'}else{'-arena-wave'}
            $clientArgs=$common+@($probe,$i,$quotedFolder,'-logFile',('"'+$folder+'/client'+$i+'.log"'))
            if($Scenario -eq 'CommandRoutes'){
                $clientArgs=$common+@('-arena-route',$quotedFolder,'-arena-route-seat',$i,'-logFile',('"'+$folder+'/client'+$i+'.log"'))
            }
            if($Scenario -eq 'RoomLimits'){
                $clientArgs=$common+@('-arena-limits-dir',$quotedFolder,'-arena-limits-seat',$i,'-logFile',('"'+$folder+'/client'+$i+'.log"'))
            }
            if($CaptureView -and $i -eq 0 -and $Scenario -in @('Coop','CoopTie','ViewRecovery')){
                $clientArgs=@($clientArgs | Where-Object {$_ -notin @('-nographics','-batchmode')})
                $clientArgs+=@('-arena-capture','-screen-fullscreen',0,'-screen-width',1024,'-screen-height',600)
            }
            if($Scenario -eq 'ViewRecovery'){$clientArgs+='-arena-rebind'}
            if($Scenario -eq 'Diagnostics'){$clientArgs+='-arena-diagnostics'}
            if($Scenario -eq 'RoundTasks'){$clientArgs+='-arena-tasks'}
            if($Scenario -eq 'CoopTie'){$clientArgs+='-arena-tie-client'}
            if($Scenario -eq 'Release'){$clientArgs+='-arena-release-check'}
            if($Scenario -eq 'Recovery'){$clientArgs+='-arena-recovery-client'}
            if($Scenario -eq 'Restart'){$clientArgs+='-arena-restart-check'}
            if($benchmark){$clientArgs+='-arena-load'}
            if($benchmark -or $MeasureMixed){
                $clientArgs+=@('-arena-profile',$loadName)
                if(!$soak){$clientArgs+=@('-arena-ack',$quotedFolder)}
            }
            $workers+=Start-Process -FilePath $clientExe -ArgumentList $clientArgs -WindowStyle Hidden -PassThru
            Start-Sleep -Milliseconds 200
        }
        $deadline=(Get-Date).AddSeconds($(if($soak){$SoakSeconds+240}else{300}))
        $warm=$null
        while((Get-Date) -lt $deadline) {
            if($workers[0].HasExited){throw 'Server exited'}
            if($observer -and $observer.HasExited -and !(Test-Path "$folder/observer-passed")){throw 'Lobby observer failed'}
            $allReady=$true
            $allPassed=$true
            foreach($i in 0..($clients-1)){
                if(!(Test-Path "$folder/ready$i")){$allReady=$false}
                if(!(Test-Path "$folder/passed$i")){
                    $allPassed=$false
                    if($workers[$i+1].HasExited){throw "Client $i exited before passing"}
                }
            }
            if($benchmark -and !$soak -and $allReady){
                if($null -eq $warm){$warm=Get-Date}
                if(((Get-Date)-$warm).TotalSeconds -ge $WarmupSeconds -and !(Test-Path "$folder/sample")){
                    [IO.File]::WriteAllText("$folder/sample","measure")
                }
            }
            if(($benchmark -or $MeasureMixed) -and !$soak -and (Test-Path "$folder/sample") -and !(Test-Path "$folder/server.csv") -and (Get-Date) -ge $nextSample){
                $workers[0].Refresh()
                $rss.Add($workers[0].WorkingSet64)
                $nextSample=(Get-Date).AddSeconds(1)
            }
            if($MeasureMixed){
                if(!(Test-Path "$folder/sample") -and @(Get-ChildItem "$folder/active*" -File).Count -eq 5){[IO.File]::WriteAllText("$folder/sample","mixed")}
                if(!(Test-Path "$folder/finish-sample") -and @(Get-ChildItem "$folder/measured*" -File).Count -eq 5){[IO.File]::WriteAllText("$folder/finish-sample","mixed")}
            }
            if($observer -and !(Test-Path "$folder/observer-passed")){$allPassed=$false}
            if($Scenario -eq 'RoundTasks' -and !(Test-Path "$folder/server-stop-ok")){$allPassed=$false}
            if($allPassed){break}
            Start-Sleep -Milliseconds 350
        }
        if($Scenario -eq 'CoopTie' -and !(Test-Path "$folder/link-restored")){throw 'Co-op client failed to recover from packet blackout'}
        if($Scenario -eq 'CoopTie' -and !(Test-Path "$folder/same-tick")){throw 'Simultaneous impacts were not verified'}
        if(!$allPassed){throw "$Scenario timeout"}
        if($Scenario -eq 'RoomLimits' -and !(Test-Path "$folder/limits-clean")){throw 'Room isolation or admission check incomplete'}
        $fault=Get-ChildItem -LiteralPath $folder -Filter '*.log' | Select-String -Pattern '^[A-Za-z0-9_.]+Exception:' | Select-Object -First 1
        if($fault){throw ("Unhandled runtime exception in "+$fault.Path+": "+$fault.Line)}
        if($soak -and !(Test-Path "$folder/soak-done")){throw 'Missing final empty-room checkpoint'}
        if(($benchmark -or $MeasureMixed) -and !$soak){
            $expected=$clients
            foreach($i in 0..($clients-1)){
                $ack=Join-Path $folder "ack-$i.csv"
                if(!(Test-Path $ack)){throw "Missing input record for client $i"}
                $first=@(Get-Content -LiteralPath $ack -TotalCount 2)
                # Older probes only record continuous inputs. Current probes also record turn revisions.
                if($MeasureMixed -and $i -ge 2 -and $first[0] -notmatch ',basis$'){continue}
                if($first.Count -lt 2){throw "Missing confirmed input samples from client $i"}
            }
            if($LoadProfile -eq 'Storm' -and !(Test-Path "$folder/storm-complete")){throw 'Incomplete eight-room synchronized restart'}
            [pscustomobject]@{baseline_bytes=$baselineBytes;peak_sampled_rss_bytes=($rss | Measure-Object -Maximum).Maximum;mean_rss_bytes=[long](($rss | Measure-Object -Average).Average);samples=$rss.Count} | Export-Csv -NoTypeInformation -LiteralPath "$folder/memory.csv"
            $row=Import-Csv -LiteralPath "$folder/server.csv"
            if([int]$row.peers -ne $expected){throw 'Unexpected measured client count'}
            $verdict='PASS'
            if(!$MeasureMixed -and ([double]$row.p99_ms -gt (1000.0/30) -or [double]$row.hz -lt 29.5)){
                $verdict='OVER BUDGET'
                $overBudget+=$count
            }
            Write-Output "$verdict $count rooms, $($row.hz) Hz, P99 $($row.p99_ms) ms"
        }else{Write-Output "PASS $Scenario"}
    } catch {
        [IO.File]::WriteAllText("$folder/failure.txt", $_.ToString())
        [IO.File]::WriteAllText("$folder/capture-failure","export")
        if($Scenario -notin @('Release','Capacity') -and $workers.Count -and !$workers[0].HasExited) {
            $flushBy=(Get-Date).AddSeconds(3)
            while((Get-Date) -lt $flushBy -and !(Test-Path "$folder/capture-finished")){Start-Sleep -Milliseconds 100}
        }
        throw
    } finally {
        foreach($owned in @($observer)+$workers){
            if(!$owned){continue}
            try {if(!$owned.HasExited){$owned.Kill()}}
            catch [System.InvalidOperationException] {if(!$owned.HasExited){throw}}
            finally {$owned.Dispose()}
        }
    }
}
if($overBudget.Count){throw "Tick budget or frequency failed at room counts: $($overBudget -join ', ')"}
