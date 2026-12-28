#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Destination,
    [string]$Editor = 'C:/Program Files/Unity 2022.3.62f3/Editor/Unity.exe',
    [switch]$WorkingTree,
    [string]$Checkpoint
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/../Isolation.ps1"
$project = New-PurrProject -Destination $Destination -WorkingTree:$WorkingTree -Checkpoint $Checkpoint
$out = Split-Path $project
$assets = [ordered]@{
    'UdpProbe' = '8d58e80efa1798b429f69ce197737d65'
    'UdpProbe/Editor' = 'e503e8d13065f0347a3337c5207ba4f6'
    'UdpProbe/Generated' = 'f4ee78d36c6149a49a271a0da399187f'
    'UdpProbe/UdpProbe.cs' = 'eabfb4f08ef8ef84aa7c0ad0452dd62e'
    'UdpProbe/UdpReplica.cs' = '7b6425dbc59cb5d4ea31cdcec8b75d2a'
    'UdpProbe/UdpReorderTransport.cs' = '78069b37c46745b8b2ca6a2fbe709e3d'
    'UdpProbe/Editor/UdpBuild.cs' = 'bd0f2864ef0c252489325367718ec0e7'
    'UdpProbe/Generated/UdpProbe.unity' = '17cf22d87ac30994d88a70a54ff265b7'
    'UdpProbe/Generated/UdpReplica.prefab' = '6fe9083f45de7dd4fba5a0d2cc84ab62'
}
# Keep the Unity references and local file IDs identical across independently built versions.
$hashes = foreach ($relative in $assets.Keys) {
    $target = Join-Path "$project/Assets" $relative
    $meta = @('fileFormatVersion: 2', "guid: $($assets[$relative])")
    $sha = ''
    if ([IO.Path]::HasExtension($target)) {
        $source = Join-Path $PSScriptRoot ($relative.Substring('UdpProbe/'.Length) + '.txt')
        Copy-Item -LiteralPath $source -Destination $target
        $sha = (Get-FileHash -LiteralPath $target).Hash
    } else {
        $null = New-Item -ItemType Directory -Path $target
        $meta += 'folderAsset: yes'
    }
    $meta += switch ([IO.Path]::GetExtension($target)) {
        '.cs' { 'MonoImporter:', '  externalObjects: {}', '  serializedVersion: 2', '  defaultReferences: []',
            '  executionOrder: 0', '  icon: {instanceID: 0}' }
        '.prefab' { 'PrefabImporter:', '  externalObjects: {}' }
        default { 'DefaultImporter:', '  externalObjects: {}' }
    }
    $meta += '  userData:', '  assetBundleName:', '  assetBundleVariant:'
    $meta | Set-Content -LiteralPath "$target.meta" -Encoding utf8NoBOM
    [pscustomobject]@{ input = $relative; guid = $assets[$relative]; sha256 = $sha }
}
$hashes | Export-Csv -LiteralPath "$out/fixture.csv" -NoTypeInformation
$arguments = @('-buildTarget', 'Win64', '-executeMethod', 'PurrNetBaseline.Editor.UdpBuild.Build',
    '-udpOutput', "$out/Player", '-quit')
$null = Invoke-PurrEditor -Editor $Editor -Project $project -Log "$out/build.log" -Arguments $arguments
if (!(Select-String -LiteralPath "$out/build.log" -Pattern 'UDP BUILD PASS' -Quiet)) {
    throw "Missing build marker. See $out/build.log"
}
foreach ($relative in $assets.Keys) {
    $meta = "$project/Assets/$relative.meta"
    if (!(Select-String -LiteralPath $meta -Pattern "^guid: $($assets[$relative])$" -Quiet)) {
        throw "Fixture GUID mismatch after import: $meta"
    }
}
(Get-Item -LiteralPath "$out/Player/UdpProbe.exe").FullName
