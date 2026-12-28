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
$types = [ReviewMetrics]::Types
$large = @($types.Values | Where-Object { $_.Category -like '*Class' -and $_.LOC -gt 500 })
$hot = @([ReviewMetrics]::Methods | Where-Object CC -gt 10)
$large | Sort-Object LOC -Descending | Select-Object Type,Source,LOC,Parts,Fields,CBO,Groups,MaxCC |
    Export-Csv "$Destination/large-classes.csv" -Encoding utf8
# Join by declaring type, not source file. Partial types share a size and nested types own their methods.
$hot | Sort-Object CC -Descending | Select-Object Type,Method,Source,CC,Depth,Lines,
    @{ Name='DeclaringTypeLOC'; Expression={ $types[$_.Type].LOC } } |
    Export-Csv "$Destination/complex-methods.csv" -Encoding utf8
"Classes >500: $($large.Count), >1000: $(@($large | Where-Object LOC -gt 1000).Count)"
"Methods CC >10: $($hot.Count), >20: $(@($hot | Where-Object CC -gt 20).Count)"
Get-FileHash -LiteralPath $responses[0].FullName,"$PSScriptRoot/ReviewMetrics.cs.txt" |
    Select-Object Path,Hash | Export-Csv "$Destination/compiler-inputs.csv" -Encoding utf8
