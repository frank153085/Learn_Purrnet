#Requires -Version 7.2
$PurrRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path

function New-PurrProject {
    param([Parameter(Mandatory)][string]$Destination, [switch]$Full, [switch]$WorkingTree,
          [string]$Checkpoint)
    if ($Checkpoint -and ($WorkingTree -or $Checkpoint -notmatch '^[0-9a-fA-F]{7,40}$')) {
        throw 'Specify either -WorkingTree or a hexadecimal -Checkpoint commit or tree ID.'
    }
    $root = $PurrRoot
    $destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
    $inside = [IO.Path]::GetRelativePath($root, $destination)
    if ($inside -match '^(Assets|Packages|ProjectSettings|Library|\.git)([/\\]|$)') {
        throw 'The output must be outside the project inputs and caches. Use a new directory under obj/.'
    }
    if (Test-Path -LiteralPath $destination) { throw "Use a new directory: $destination" }
    $project = Join-Path $destination Project
    $null = New-Item -ItemType Directory -Path $destination
    $gitArgs = @('-c', "safe.directory=$($root.Replace('\','/'))", '-C', $root)
    $base = git @gitArgs rev-parse --verify 'eadd859^{commit}'
    if ($LASTEXITCODE -or !$base.StartsWith('eadd85982737')) { throw 'Expected PurrNet revision eadd85982737.' }
    $source = if ($WorkingTree) { 'working-tree' } elseif ($Checkpoint) {
        $object = git @gitArgs rev-parse --verify "${Checkpoint}^{object}"
        if ($LASTEXITCODE -or (git @gitArgs cat-file -t $object) -notin 'commit','tree') {
            throw "Expected a commit or an exact staged tree: $Checkpoint"
        }
        $object
    } else { $base }
    Set-Content "$destination/source.txt" $source
    if ($Full) { $paths = @('Assets') }
    else {
        $paths = @('3rd/PurrNet/Runtime','3rd/PurrNet/Codegen','3rd/PurrNet/Tests',
            '3rd/PurrNet/Essentials','3rd/PurrNet/Defaults','3rd/PurrNet/Externals',
            '3rd/PurrNet/Addons/Mathematics','3rd/PurrNet/package.json',
            '3rd/PurrDiction/Runtime','3rd/PurrDiction/Codegen',
            'Demos/Simple/Player.prefab','Demos/Simple/Soldier.controller','Demos/Simple/Scripts/DemoPlayer.cs',
            'RawRes/Toon Shooter Game Kit - Dec 2022/Characters/FBX/Character_Soldier.fbx') |
            ForEach-Object { "Assets/$_" }
        $meta = foreach ($path in $paths) {
            while ($path -ne 'Assets') {
                "$path.meta"
                $path = $path.Substring(0, $path.LastIndexOf('/'))
            }
        }
        $paths += $meta | Sort-Object -Unique
    }
    $paths += 'ProjectSettings', 'Packages/packages-lock.json'
    if ($WorkingTree) {
        foreach ($relative in $paths) {
            $out = Join-Path $project $relative
            $null = New-Item -ItemType Directory -Path (Split-Path $out) -Force
            Copy-Item -LiteralPath "$root/$relative" -Destination $out -Recurse
        }
    } else {
        $zip = "$destination/source.zip"
        git @gitArgs archive --format=zip "--output=$zip" $source -- @paths
        if ($LASTEXITCODE) { throw "Could not export $source." }
        [IO.Compression.ZipFile]::ExtractToDirectory($zip, $project)
        # Some binary assets are ignored by Git but have versioned Unity metadata.
        foreach ($metaFile in Get-ChildItem "$project/Assets" -Filter '*.meta' -File -Recurse) {
            $asset = $metaFile.FullName.Substring(0, $metaFile.FullName.Length - 5)
            if ($asset -notmatch '\.(dll|obj)$' -or [IO.File]::Exists($asset)) { continue }
            $relative = [IO.Path]::GetRelativePath($project, $asset)
            Copy-Item -LiteralPath "$root/$relative" -Destination $asset
        }
    }
    $libraries = @{
        'Essentials/Externals/System.Runtime.CompilerServices.Unsafe.dll' = 'C0C628ECEA65B4261CB88A1C322A3596BBDE1DC2DF102B88D63BAB8C1A48D57A'
        'Externals/7zip/K4os.Compression.LZ4.dll' = '864B0A485DF3231D3CB6DB994E927D553AAAECA7838E1194A680EB614D2246EB'
    }
    if ($Full) {
        $libraries['Analyzers/PurrNet.Analyzers.dll'] = '571E9E4CDAC1DB140BE3982ACA1DF0C21690E74DFBB4941412B418FF1CFA6DCA'
    }
    foreach ($dll in $libraries.Keys) {
        $file = "$project/Assets/3rd/PurrNet/$dll"
        if ((Get-FileHash -LiteralPath $file).Hash -ne $libraries[$dll]) {
            throw "Unexpected PurrNet dependency: $file"
        }
    }
    # Resolve local packages without changing the consumer project's package files.
    $lock = (Get-Content "$project/Packages/packages-lock.json" -Raw | ConvertFrom-Json -AsHashtable).dependencies
    $deps = [ordered]@{}
    foreach ($id in $lock.Keys) {
        if ($id -like 'com.unity.feature.*' -or $id -match '^com\.unity\.(ide\.|collab-proxy|performance\.profile-analyzer|visualscripting|timeline|editorcoroutines)') { continue }
        $version = $lock[$id].version
        if ($lock[$id].source -eq 'builtin') { $deps[$id] = $version; continue }
        $cache = "$root/Library/PackageCache/$id@$version".Replace('\','/')
        if (!(Test-Path -LiteralPath "$cache/package.json")) { throw "Missing cached package $cache" }
        $deps[$id] = "file:$cache"
    }
    @{dependencies = $deps} | ConvertTo-Json | Set-Content "$project/Packages/manifest.json" -Encoding utf8
    $head = git @gitArgs rev-parse HEAD
    if ($LASTEXITCODE) { throw 'Cannot record HEAD.' }
    Set-Content "$destination/head.txt" $head
    $package = "$project/Assets/3rd/PurrNet"
    $manifest = foreach ($name in 'Runtime','Tests','Codegen') {
        foreach ($file in Get-ChildItem "$package/$name" -Recurse -File -Filter '*.cs') {
            [pscustomobject]@{
                Path = [IO.Path]::GetRelativePath($package, $file.FullName).Replace('\','/')
                SHA256 = (Get-FileHash -LiteralPath $file.FullName).Hash
                NormalizedSHA256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData(
                    [Text.Encoding]::UTF8.GetBytes([IO.File]::ReadAllText($file.FullName).ReplaceLineEndings("`n"))))
            }
        }
    }
    $manifest | Sort-Object Path | Export-Csv "$destination/source-files.csv" -Encoding utf8
    $scope = Import-Csv -LiteralPath "$PSScriptRoot/RuntimeScope-eadd859.csv"
    $runtime = @($manifest | Where-Object Path -like 'Runtime/*' | ForEach-Object { $_.Path.Substring(8) })
    if ($scope.Count -ne 503 -or ($scope.RuntimeFile | Sort-Object -Unique -CaseSensitive).Count -ne 503) {
        throw 'The review inventory must assign each of the 503 original files exactly once.'
    }
    $delta = @(Compare-Object -ReferenceObject $scope.RuntimeFile -DifferenceObject $runtime -CaseSensitive)
    if ($delta.Count) {
        $delta | Export-Csv "$destination/scope-changes.csv" -Encoding utf8
        if ($source -eq $base) { throw 'Runtime baseline mismatch. See scope-changes.csv.' }
        Write-Warning 'Runtime paths have changed. Review scope-changes.csv for additions and removals.'
    }
    if ($source -eq $base) {
        foreach ($pair in @{Runtime=503;Tests=78;Codegen=25}.GetEnumerator()) {
            $actual = @($manifest | Where-Object Path -like "$($pair.Key)/*").Count
            if ($actual -ne $pair.Value) { throw "$($pair.Key) file count changed: $actual" }
        }
    }
    return $project
}

function Invoke-PurrEditor {
    param([string]$Editor, [string]$Project, [string]$Log, [string[]]$Arguments,
          [int[]]$ExitCodes = @(0), [int]$TimeoutSeconds = 1200)
    if (Test-Path -LiteralPath $Log) { throw "Preserve earlier logs: $Log" }
    $start = [Diagnostics.ProcessStartInfo]::new($Editor)
    $start.WorkingDirectory = $Project
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.WindowStyle = 'Hidden'
    if (!$env:ALLUSERSPROFILE) { $start.Environment['ALLUSERSPROFILE'] = $env:ProgramData }
    foreach ($arg in (@('-batchmode','-nographics','-projectPath',$Project,'-logFile',$Log) + $Arguments)) {
        $start.ArgumentList.Add($arg)
    }
    Write-Host "Unity -> $Log"
    $process = [Diagnostics.Process]::Start($start)
    try {
        if (!$process.WaitForExit($TimeoutSeconds * 1000)) {
            $process.Kill($true)
            throw "Unity timed out: $Log"
        }
        if ($process.ExitCode -notin $ExitCodes) {
            if (Test-Path -LiteralPath $Log) { Get-Content -LiteralPath $Log -Tail 20 | Out-Host }
            throw "Unity returned $($process.ExitCode): $Log"
        }
        return $process.ExitCode
    } finally { $process.Dispose() }
}
