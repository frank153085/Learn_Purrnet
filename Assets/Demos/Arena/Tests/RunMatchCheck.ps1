param([int]$Port=5126, [string]$ServerBuild='Builds/Arena', [string]$ProbeBuild='obj/ArenaQA/Client')
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/../../../..").Path
$out=Join-Path "$root/obj" ('ArenaQA/Run-'+(Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Path $out | Out-Null
Write-Output "QA files: $out"
$spawned=@()
try {
  $server=Start-Process -FilePath "$root/$ServerBuild/Server/ArenaServer.exe" -ArgumentList @('-arena-server','-arena-port',$Port,'-batchmode','-nographics','-job-worker-count',1,'-logFile',('"{0}/server.log"' -f $out)) -WindowStyle Hidden -PassThru
  $spawned+=$server
  Start-Sleep -Seconds 2
  foreach($i in 0..3){
    $client=Start-Process -FilePath "$root/$ProbeBuild/Probe.exe" -ArgumentList @('-arena-test',$i,('"{0}"' -f $out),'-arena-port',$Port,'-batchmode','-nographics','-job-worker-count',1,'-logFile',('"{0}/client{1}.log"' -f $out,$i)) -WindowStyle Hidden -PassThru
    $spawned+=$client
  }
  $until=(Get-Date).AddSeconds(235)
  while((Get-Date) -lt $until){
    $all=$true
    foreach($i in 0..3){
      if(!(Test-Path "$out/passed$i")){$all=$false;if($spawned[$i+1].HasExited){throw "Client $i exited before passing"}}
    }
    if($all){
      $metrics=Select-String -LiteralPath "$out/server.log" -Pattern '^Arena rooms=' | Select-Object -Last 1
      if($metrics -and $metrics.Line -match '^Arena rooms=0 '){
        Write-Output "PASS: four clients, simultaneous matches, scoring, forfeit and 20 recycled rooms"
        exit 0
      }
    }
    Start-Sleep -Seconds 1
  }
  throw 'Match test timed out'
} finally {
  foreach($job in $spawned){if(!$job.HasExited){Stop-Process -Id $job.Id -Force}}
}
