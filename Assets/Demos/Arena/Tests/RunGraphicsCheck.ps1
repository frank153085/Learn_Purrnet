param([string]$ProbeBuild='obj/ArenaQA/Graphics',[int]$Port=16670,
      [string]$EditorProject,[string]$UnityEditor='C:/Program Files/Unity 2022.3.62f3/Editor/Unity.exe')
$ErrorActionPreference='Stop'
$project=(Resolve-Path "$PSScriptRoot/../../../..").Path
$exe=Join-Path $project "$ProbeBuild/Probe.exe"
$root=Join-Path $project ('obj/ArenaQA/Graphics-'+(Get-Date -Format yyyyMMdd-HHmmss))
foreach($repeat in 1..2){
    $out=New-Item -ItemType Directory -Path "$root/$repeat" -Force
    $argsList=@('-arena-graphics',('"'+$out.FullName+'"'),'-arena-port',$Port,'-screen-fullscreen',0,
        '-screen-width',1024,'-screen-height',600,'-logFile',('"'+$out.FullName+'/client.log"'))
    $p=Start-Process -FilePath $exe -ArgumentList $argsList -WindowStyle Hidden -PassThru
    try {
        if(!$p.WaitForExit(90000)){throw "Graphics timeout, see $out/client.log"}
        if($p.ExitCode -ne 0 -or !(Test-Path "$out/clean")){throw "Graphics check failed, see $out/client.log"}
    } finally {if(!$p.HasExited){$p.Kill()}}
}
if($EditorProject){
    $prior=$env:ARENA_GRAPHICS_RESULTS
    try{
        $env:ARENA_GRAPHICS_RESULTS=$root
        $editorArgs=@('-batchmode','-nographics','-quit','-projectPath',('"'+(Resolve-Path $EditorProject).Path+'"'),
            '-executeMethod','LearnPurrnet.Arena.Editor.ArenaGraphicsAllocationCheck.Run','-logFile',('"'+$root+'/allocations.log"'))
        $editor=Start-Process -FilePath $UnityEditor -ArgumentList $editorArgs -WindowStyle Hidden -Wait -PassThru
        if($editor.ExitCode -ne 0){throw "Allocation capture failed, see $root/allocations.log"}
    } finally { $env:ARENA_GRAPHICS_RESULTS=$prior }
}
Write-Output "PASS graphical effects and scene cleanup $root"
