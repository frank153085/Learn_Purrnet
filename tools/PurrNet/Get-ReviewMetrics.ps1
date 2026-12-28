#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ProjectPath,
    [Parameter(Mandatory)][string]$Destination
)
$ErrorActionPreference = 'Stop'
$project = (Resolve-Path -LiteralPath $ProjectPath).Path
$runtime = Join-Path $project 'Assets/3rd/PurrNet/Runtime'
$responses = @(Get-ChildItem "$project/Library/Bee/artifacts/*/PurrNet.Runtime.rsp" -File |
    Where-Object { Select-String -LiteralPath $_.FullName -Pattern '^-define:UNITY_EDITOR$' -Quiet })
if ($responses.Count -ne 1) { throw 'Expected one Editor response file. Use a clean PlayMode project.' }
if (Test-Path -LiteralPath $Destination) { throw "Use a new directory: $Destination" }
$refs = @(Get-ChildItem "$PSHOME/ref/*.dll" | Select-Object -ExpandProperty FullName) + @(
    [Microsoft.CodeAnalysis.Compilation].Assembly.Location
    [Microsoft.CodeAnalysis.CSharp.CSharpCompilation].Assembly.Location
)
if (!('ReviewMetrics' -as [type])) {
    $code = Get-Content "$PSScriptRoot/ReviewMetrics.cs.txt" -Raw
    Add-Type -TypeDefinition $code -ReferencedAssemblies $refs -CompilerOptions '/nowarn:1701'
}
[ReviewMetrics]::Scan($runtime, $project, $responses[0].FullName)
$null = New-Item -ItemType Directory -Path $Destination
[ReviewMetrics]::Types.Values | Sort-Object LOC -Descending |
    Select-Object Type,Category,Parts,LOC,Fields,Serialized,Methods,CBO,DIT,Groups,MaxCC,MaxDepth,MaxParameters,MaxLength,Source |
    Export-Csv "$Destination/types.csv" -Encoding utf8
[ReviewMetrics]::Methods | Sort-Object CC -Descending | Export-Csv "$Destination/methods.csv" -Encoding utf8
Get-FileHash -LiteralPath $responses[0].FullName,"$PSScriptRoot/ReviewMetrics.cs.txt" |
    Select-Object Path,Hash | Export-Csv "$Destination/compiler-inputs.csv" -Encoding utf8
