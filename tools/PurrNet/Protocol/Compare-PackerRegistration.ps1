#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Baseline,
    [Parameter(Mandatory)][string]$Candidate,
    [Parameter(Mandatory)][string]$Destination,
    [string]$Editor = 'C:/Program Files/Unity 2022.3.62f3/Editor/Unity.exe'
)
$ErrorActionPreference = 'Stop'
$cecil = Join-Path (Split-Path $Editor) 'Data/il2cpp/build/deploy/Mono.Cecil.dll'
$null = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $cecil).Path)

function Get-PurrRegistrations([string]$Build) {
    $dir = Join-Path $Build 'Project/Library/ScriptAssemblies'
    $assemblies = Get-ChildItem -LiteralPath $dir -Filter '*.dll' -File |
        Where-Object { $_.Name -match '^(PurrNet\.|Arena\.|Assembly-CSharp\.dll$)' -and
                       $_.Name -notmatch '\.(Editor|PlayModeTests)\.dll$' }
    foreach ($file in $assemblies) {
        $module = [Mono.Cecil.ModuleDefinition]::ReadModule($file.FullName)
        try {
            $index = $module.GetType('PurrNet.Generated.PackerRegistrationIndexV1')
            if (!$index) { continue }
            $get = $index.Methods | Where-Object Name -eq 'GetRegistrations'
            if (!$get.HasBody) { throw "Missing registration index body in $file" }
            foreach ($op in $get.Body.Instructions) {
                if ($op.OpCode.Name -ne 'ldtoken' -or $op.Operand -isnot [Mono.Cecil.MethodDefinition]) { continue }
                $method = $op.Operand
                # The generated entry loads method, declaring type and priority in that order.
                $priority = $op.Next.Next
                if ($priority.OpCode.Name -notlike 'ldc.i4*') { throw "Unexpected index layout in $file" }
                $key = "$($file.Name)|$($method.FullName)"
                "Entry|$key|$($priority.OpCode.Name)|$($priority.Operand)"
                foreach ($step in $method.Body.Instructions) {
                    if ($step.OpCode.Name -eq 'ldftn' -or
                        ($step.OpCode.Name -eq 'call' -and $step.Operand.Name -like 'Register*')) {
                        "Binding|$key|$($step.OpCode.Name)|$($step.Operand.FullName)"
                    }
                }
            }
            foreach ($type in $module.GetTypes()) {
                if ($type.Namespace -notlike '*PurrNet.CodeGen.Serializers*') { continue }
                foreach ($codec in $type.Methods) {
                    if ($codec.Name -match '^(Read|Write)(Delta)?$') {
                        "Codec|$($file.Name)|$($codec.FullName)"
                    }
                }
            }
        }
        finally { $module.Dispose() }
    }
}

$null = New-Item -ItemType Directory -Path $Destination
$old = @(Get-PurrRegistrations $Baseline | Sort-Object -CaseSensitive)
$new = @(Get-PurrRegistrations $Candidate | Sort-Object -CaseSensitive)
foreach ($kind in 'Entry','Binding','Codec') {
    if (!($old -clike "$kind|PurrNet.Runtime.dll|*")) { throw "Baseline has no Runtime $kind records" }
    "$kind  $(@($old -clike "$kind|*").Count) -> $(@($new -clike "$kind|*").Count)"
}
$old | Set-Content -LiteralPath "$Destination/baseline.txt" -Encoding utf8
$new | Set-Content -LiteralPath "$Destination/candidate.txt" -Encoding utf8
$diff = @(Compare-Object $old $new -CaseSensitive)
$diff | Export-Csv -LiteralPath "$Destination/diff.csv" -Encoding utf8
if ($diff.Count) { throw "Packer registration differences ($($diff.Count)) in $Destination/diff.csv" }
