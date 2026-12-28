#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Baseline,
    [Parameter(Mandatory)][string]$Destination
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$Baseline = (Resolve-Path -LiteralPath $Baseline).ProviderPath
$Destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
if (Test-Path -LiteralPath $Destination) { throw "Use a new directory: $Destination" }
$compare = Join-Path $PSScriptRoot 'Compare-PlayMode.ps1'
$copy = Join-Path $Destination 'candidate'
$prior = Join-Path $Destination 'previous'
$map = Join-Path $Destination 'migrations.csv'
$cases = Import-Csv -LiteralPath "$PSScriptRoot/Expected-eadd859.csv"
$original = @{}
foreach ($run in 'suite','review','repeat') {
    $original[$run] = Get-Content -Raw -LiteralPath "$Baseline/$run.xml"
}
[void][IO.Directory]::CreateDirectory($copy)
[void][IO.Directory]::CreateDirectory($prior)
$checks = [Collections.Generic.List[string]]::new()

function Assert-PlayModeCheck([string]$Name, [hashtable]$Options, [string]$Reject = '') {
    $failure = $null
    try { $null = & $compare -Results $copy @Options 6>$null }
    catch { $failure = $_.Exception.Message }
    if (!$Reject -and $failure) { throw "$Name failed: $failure" }
    if ($Reject -and (!$failure -or !$failure.Contains($Reject))) {
        throw "$Name expected rejection containing '$Reject', got '$failure'"
    }
    $checks.Add($Name)
    Write-Output "PASS $Name"
}

# Derive synthetic stage results only in the new directory. Preserve NUnit's filtered suite counts.
function Write-PlayModeSample([string]$Folder, [string]$ResolvedIssues, [switch]$Renamed) {
    $fixed = @($cases | Where-Object { $_.Issue -and $_.Issue -match $ResolvedIssues } | ForEach-Object Name)
    foreach ($run in 'suite','review','repeat') {
        $doc = [xml]$original[$run]
        foreach ($case in $doc.SelectNodes('//test-case[@result="Failed"]')) {
            if ($case.fullname -cnotin $fixed) { continue }
            $case.SetAttribute('result','Passed')
            [void]$case.RemoveChild($case.SelectSingleNode('failure'))
        }
        if ($Renamed) {
            foreach ($change in Import-Csv -LiteralPath $map) {
                if ($change.Run -ne ($run -replace 'repeat','review')) { continue }
                $case = $doc.SelectSingleNode("//test-case[@fullname='$($change.Name)']")
                $case.SetAttribute('fullname', $change.Replacement)
            }
        }
        foreach ($group in $doc.SelectNodes('//test-run | //test-suite')) {
            $failed = $group.SelectNodes('.//test-case[@result="Failed"]').Count
            $group.SetAttribute('failed', [string]$failed)
            $group.SetAttribute('passed', [string]([int]$group.total - $failed))
            if (!$failed) {
                $group.SetAttribute('result','Passed')
                $group.RemoveAttribute('site')
                $failure = $group.SelectSingleNode('failure')
                if ($failure) { [void]$group.RemoveChild($failure) }
            }
        }
        $doc.Save("$Folder/$run.xml")
    }
}

function Assert-InvalidReview([string]$Name, [scriptblock]$Mutate, [string]$Diagnostic) {
    $doc = [xml]$original.repeat
    $case = $doc.SelectSingleNode('//test-case[@result="Failed"]')
    & $Mutate $doc $case
    $doc.Save("$copy/repeat.xml")
    Assert-PlayModeCheck $Name @{ Stage = 'Baseline' } $Diagnostic
}

Write-PlayModeSample $copy '^$'
Assert-PlayModeCheck 'original reports' @{ Stage = 'Baseline' }
Assert-InvalidReview 'different exception' {
    param($doc,$case)
    $case.SelectSingleNode('failure/message').InnerText = 'System.NullReferenceException'
} 'Failure signature changed'
Assert-InvalidReview 'different assertion site' {
    param($doc,$case)
    $case.SelectSingleNode('failure/stack-trace').InnerText = 'at AnotherTest.cs:1'
} 'Failure signature changed'
Assert-InvalidReview 'fixture teardown' {
    param($doc)
    $doc.SelectSingleNode('//test-suite[@result="Failed"]').SetAttribute('site','TearDown')
} 'Fixture error'
Assert-InvalidReview 'fixture counts' {
    param($doc)
    $doc.SelectSingleNode('//test-suite').SetAttribute('total','999')
} 'Inconsistent fixture counts'
Assert-InvalidReview 'test error' {
    param($doc,$case)
    $case.SetAttribute('label','Error')
} 'Unexpected test status'
Assert-InvalidReview 'incomplete result' {
    param($doc)
    $doc.DocumentElement.SetAttribute('testcasecount','30')
} 'Invalid testcasecount'
Assert-InvalidReview 'skipped count' {
    param($doc)
    $doc.DocumentElement.SetAttribute('skipped','1')
} 'Invalid skipped'
Assert-InvalidReview 'test result missing' {
    param($doc,$case)
    [void]$case.ParentNode.RemoveChild($case)
} 'Inconsistent fixture counts'
Assert-InvalidReview 'duplicate names' {
    param($doc,$case)
    $doc.SelectSingleNode('//test-case[@result="Passed"]').SetAttribute('fullname',$case.fullname)
} 'duplicate test name'

Write-PlayModeSample $prior '^L'
Write-PlayModeSample $copy '^[LS]'
Copy-Item -LiteralPath "$prior/repeat.xml" -Destination "$copy/repeat.xml"
Assert-PlayModeCheck 'inconsistent repeat' @{ Stage = 'Sync' } 'Inconsistent rerun'
Write-PlayModeSample $copy '^L'
Assert-PlayModeCheck 'lifecycle' @{ Stage = 'Lifecycle' }
Assert-PlayModeCheck 'sync not fixed' @{ Stage = 'Sync' } 'must pass'

@(
    [pscustomobject]@{ Run='suite'; Name='PurrNet.Tests.NetworkIdentitySpawnLifecycleTests.QueuedExceptionLeavesTheRemainingWorkForTheNextSpawnAttempt'; Replacement='PurrNet.Tests.NetworkIdentitySpawnLifecycleTests.QueuedFailureContinuesWithoutReplay' }
    [pscustomobject]@{ Run='review'; Name='PurrNet.Tests.SyncReviewTests.CharacterizeToListAliasWithoutNotification'; Replacement='PurrNet.Tests.SyncReviewTests.SnapshotDoesNotMutateSource' }
) | Export-Csv -LiteralPath $map -Encoding utf8
Write-PlayModeSample $copy '^[LS]' -Renamed
Assert-PlayModeCheck 'unmapped assertions' @{ Stage = 'Sync' } 'missing:'
Assert-PlayModeCheck 'mapped assertions' @{ Stage='Sync'; PreviousResults=$prior; Migrations=$map }
Assert-PlayModeCheck 'immutable baseline' @{ Stage='Baseline'; Migrations=$map } 'Cannot migrate baseline'

Write-PlayModeSample $prior '^[LS]|^R2'
Write-PlayModeSample $copy '^[LS]'
Assert-PlayModeCheck 'sync' @{ Stage = 'Sync' }
Assert-PlayModeCheck 'regressed early fix' @{ Stage='Sync'; PreviousResults=$prior } 'previously passed'
Write-PlayModeSample $copy '^[LSR]'
Assert-PlayModeCheck 'rpc' @{ Stage='Rpc'; PreviousResults=$prior }
Assert-PlayModeCheck 'transform not fixed' @{ Stage='Transform' } 'must pass'
Write-PlayModeSample $copy '^[LST]'
Assert-PlayModeCheck 'transform' @{ Stage='Transform' }
Assert-PlayModeCheck 'rpc not fixed' @{ Stage='Fixed' } 'must pass'
Write-PlayModeSample $copy '.'
Assert-PlayModeCheck 'all fixed' @{ Stage='Fixed'; PreviousResults=$prior }

# A new passing test is allowed, but it becomes mandatory when the accepted run is supplied.
$expanded = [xml](Get-Content -Raw -LiteralPath "$copy/suite.xml")
$existing = $expanded.SelectSingleNode('//test-case')
$added = $existing.CloneNode($true)
$added.SetAttribute('fullname','PurrNet.Tests.NewCoverage.AfterBaseline')
[void]$existing.ParentNode.AppendChild($added)
foreach ($node in $added.SelectNodes('ancestor::test-suite | ancestor::test-run')) {
    foreach ($field in 'testcasecount','total','passed') {
        $node.SetAttribute($field, [string]([int]$node.GetAttribute($field) + 1))
    }
}
$expanded.Save("$copy/suite.xml")
Assert-PlayModeCheck 'new passing test' @{ Stage='Fixed'; PreviousResults=$prior }
Copy-Item -LiteralPath "$copy/suite.xml" -Destination "$prior/suite.xml"
Copy-Item -LiteralPath "$Baseline/suite.xml" -Destination "$copy/suite.xml"
Assert-PlayModeCheck 'new passing test disappeared' @{ Stage='Fixed'; PreviousResults=$prior } 'previously passed'
Write-Output "PASS $($checks.Count) PlayMode comparison checks"
