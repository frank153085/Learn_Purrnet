#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Destination,
    [string]$Editor = 'C:/Program Files/Unity 2022.3.62f3/Editor/Unity.exe',
    [string]$Baseline,
    [switch]$BuildArena,
    [string]$Checkpoint
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/Isolation.ps1"
if ($Checkpoint -and !$Baseline) { throw 'Use -Baseline to compare a checkpoint.' }
$project = New-PurrProject -Destination $Destination -Full -Checkpoint $Checkpoint -WorkingTree:($Baseline -and !$Checkpoint)
$out = Split-Path $project
$revision = (Get-Content "$out/source.txt" -Raw).Trim()
if (!$Baseline) {
    # The game under test must be identical on both sides of a framework comparison.
    Copy-Item -LiteralPath "$PurrRoot/Assets/Demos/Arena" -Destination "$project/Assets/Demos" -Recurse -Force
}
$null = New-Item -ItemType Directory -Path "$project/Assets/Editor" -Force
Copy-Item -LiteralPath "$PSScriptRoot/Protocol/ProtocolCapture.cs.txt" -Destination "$project/Assets/Editor/PurrNetProtocolCapture.cs"
function Invoke-PurrCheck([string]$Name, [string]$Method, [string]$Marker, [string[]]$Extra) {
    $log = "$out/$Name.log"
    $argsForEditor = @('-quit','-executeMethod',$Method) + $Extra
    $null = Invoke-PurrEditor -Editor $Editor -Project $project -Log $log -Arguments $argsForEditor
    if (!(Select-String -LiteralPath $log -SimpleMatch $Marker -Quiet)) { throw "Missing '$Marker' in $log" }
}
Invoke-PurrCheck preflight LearnPurrnet.Arena.Editor.ArenaInvalidMapCheck.RunPreflight 'ARENA PREFLIGHT PASS' @()
foreach ($capture in 'first','second') {
    Invoke-PurrCheck $capture PurrNetProtocolCapture.Run 'Protocol capture complete' @(
        '-purrProtocolOut',"$out/$capture",'-purrProtocolRevision',$revision)
}
function Compare-PurrSamples([string]$Reference, [string]$Candidate, [string]$Name) {
    & "$PSScriptRoot/Protocol/Compare-Protocol.ps1" -Baseline $Reference -Candidate $Candidate -Report "$out/$Name.json"
    if ($LASTEXITCODE) { throw "Protocol comparison failed: $out/$Name.json" }
}
Compare-PurrSamples "$out/first" "$out/second" repeat
if ($Baseline) {
    Compare-PurrSamples "$Baseline/first" "$out/first" compatibility
} else {
    & "$PSScriptRoot/Protocol/Test-ProtocolComparison.ps1" -Baseline "$out/first" -Destination "$out/negative"
    if ($LASTEXITCODE) { throw 'Protocol comparison self-test failed.' }
}
if ($BuildArena) {
    Invoke-PurrCheck dev LearnPurrnet.Arena.Editor.ArenaSmokeBuild.BuildAcceptancePair 'Build Finished, Result: Success.' @()
    Invoke-PurrCheck release LearnPurrnet.Arena.Editor.ArenaBuild.Windows 'Build Finished, Result: Success.' @()
    foreach ($relative in 'obj/ArenaQA/Client/Probe.exe', 'Builds/ArenaDev/Client/Arena.exe',
        'Builds/ArenaDev/Server/ArenaServer.exe', 'Builds/Arena/Client/Arena.exe', 'Builds/Arena/Server/ArenaServer.exe') {
        $file = Get-Item -LiteralPath "$project/$relative"
        $assets = Get-Content -LiteralPath "$($file.DirectoryName)/PackedAssets.txt"
        if ($assets -notcontains 'Assets/Demos/Arena/MatchRules.asset') { throw "Missing rules for $relative" }
        Write-Output $file.FullName
    }
}
