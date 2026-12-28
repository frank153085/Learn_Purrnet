#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Results,
    [ValidateSet('Baseline','Lifecycle','Sync','Rpc','Transform','Fixed')][string]$Stage = 'Baseline',
    # Compare with the last accepted run, including any new tests added since eadd859.
    [string[]]$PreviousResults,
    # One row per replacement: Run (suite/review), Name (original full name), Replacement (new full name).
    [string]$Migrations
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$expected = @{ suite = [hashtable]::new([StringComparer]::Ordinal)
               review = [hashtable]::new([StringComparer]::Ordinal) }
foreach ($row in Import-Csv -LiteralPath "$PSScriptRoot/Expected-eadd859.csv") {
    if ($row.Run -cnotin 'suite','review' -or !$row.Name -or $row.Result -cnotin 'Passed','Failed') {
        throw "Invalid eadd859 test record: $($row.Name)"
    }
    if ($row.Result -eq 'Failed' -and ($row.Run -ne 'review' -or !$row.Message -or !$row.Assertion -or
        $row.Issue -cnotmatch '^(L[12]|S[1-5]|R[12]|T1)$')) {
        throw "Invalid eadd859 failure signature: $($row.Name)"
    }
    $expected[$row.Run].Add($row.Name, $row)
}
if ($expected.suite.Count -ne 507 -or $expected.review.Count -ne 29 -or
    @($expected.review.Values | Where-Object Result -eq 'Failed').Count -ne 15) {
    throw 'Incomplete eadd859 expectations.'
}

function Read-PlayModeRun([string]$Directory, [string]$Run) {
    $group = if ($Run -eq 'repeat') { 'review' } else { $Run }
    $file = Join-Path $Directory "$Run.xml"
    $xml = [xml](Get-Content -LiteralPath $file -Raw)
    $root = $xml.DocumentElement
    if ($root.LocalName -cne 'test-run' -or !$root.SelectSingleNode('test-suite') -or
        $root.GetAttribute('label') -or $root.SelectSingleNode('failure')) {
        throw "Expected a complete NUnit test-run in $file"
    }

    # A child assertion propagates to all parents. A fixture error is an independent failure.
    foreach ($suite in $root.SelectNodes('.//test-suite')) {
        $result = $suite.GetAttribute('result')
        $total = $suite.SelectNodes('.//test-case').Count
        $failedChildren = $suite.SelectNodes('.//test-case[@result="Failed"]').Count
        if ($suite.GetAttribute('total') -cne [string]$total -or
            $suite.GetAttribute('failed') -cne [string]$failedChildren -or
            $suite.GetAttribute('passed') -cne [string]($total - $failedChildren)) {
            throw "Inconsistent fixture counts in $file ($($suite.GetAttribute('fullname')))"
        }
        if ($result -ceq 'Passed' -and !$failedChildren -and !$suite.GetAttribute('label') -and
            !$suite.SelectSingleNode('failure')) { continue }
        if ($result -ceq 'Failed' -and $suite.GetAttribute('site') -ceq 'Child' -and
            !$suite.GetAttribute('label') -and $failedChildren) { continue }
        throw "Fixture error in $file ($($suite.GetAttribute('fullname')), $($suite.GetAttribute('site')))"
    }

    $actual = [hashtable]::new([StringComparer]::Ordinal)
    $failed = 0
    foreach ($case in $root.SelectNodes('.//test-case')) {
        $name = $case.GetAttribute('fullname')
        $result = $case.GetAttribute('result')
        if (!$name -or $actual.ContainsKey($name)) { throw "Missing or duplicate test name in $file [$name]" }
        $actual.Add($name, $result)
        if ($result -ceq 'Passed' -and !$case.GetAttribute('label') -and !$case.SelectSingleNode('failure')) { continue }
        if ($result -cne 'Failed' -or $case.GetAttribute('label') -or
            $case.GetAttribute('site') -cnotin '','Test' -or $case.SelectNodes('failure').Count -ne 1) {
            throw "Unexpected test status in $file [$name, $result, $($case.GetAttribute('label'))]"
        }
        $failed++
        $reference = $expected[$group][$name]
        if (!$reference -or $reference.Result -cne 'Failed') { throw "New failure in $file [$name]" }

        # Keep the assertion site and complete diagnostic. Paths, whitespace and RPC request IDs vary.
        $message = $case.SelectSingleNode('failure/message')
        $trace = $case.SelectSingleNode('failure/stack-trace')
        if (!$message -or !$trace) { throw "Missing failure details in $file [$name]" }
        $reason = ($message.InnerText.Trim() -replace '\s+', ' ') -creplace "request id of '\d+'", "request id of '<id>'"
        $site = [regex]::Match($trace.InnerText, '[^\\/\s]+\.cs:\d+').Value
        if ($reason -cne $reference.Message -or $site -cne $reference.Assertion) {
            throw "Failure signature changed in $file [$name] at $site ($reason)"
        }
    }
    # Filtered suites include unselected tests in their own testcasecount. Only the root counts the selection.
    $counts = @{ testcasecount = $actual.Count; total = $actual.Count; passed = $actual.Count - $failed
                 failed = $failed; skipped = 0; inconclusive = 0 }
    foreach ($key in $counts.Keys) {
        if ($root.GetAttribute($key) -cne [string]$counts[$key]) {
            throw "Invalid $key in $file (expected $($counts[$key]), got '$($root.GetAttribute($key))')"
        }
    }
    if (!$actual.Count -or ($failed -and $root.GetAttribute('result') -cnotin 'Failed','Failed(Child)') -or
        (!$failed -and $root.GetAttribute('result') -cne 'Passed')) {
        throw "Inconsistent run result in $file"
    }
    Write-Host "$file $($counts.passed) passed, $failed failed, $($actual.Count) total"
    return $actual
}

function Read-PlayModeResults([string]$Directory) {
    $suite = Read-PlayModeRun $Directory suite
    $review = Read-PlayModeRun $Directory review
    $repeat = Read-PlayModeRun $Directory repeat
    if ($review.Count -ne $repeat.Count) { throw "Inconsistent rerun count in $Directory" }
    foreach ($name in $review.Keys) {
        if ($review[$name] -cne $repeat[$name]) { throw "Inconsistent rerun in $Directory [$name]" }
    }
    return @{ suite = $suite; review = $review }
}

$rename = @{ suite = [hashtable]::new([StringComparer]::Ordinal)
             review = [hashtable]::new([StringComparer]::Ordinal) }
if ($Migrations) {
    if ($Stage -eq 'Baseline') { throw 'Cannot migrate baseline assertions.' }
    foreach ($row in Import-Csv -LiteralPath $Migrations) {
        $group = $row.Run
        if ($group -cnotin 'suite','review' -or !$expected[$group].ContainsKey($row.Name) -or
            [string]::IsNullOrWhiteSpace($row.Replacement) -or $expected[$group].ContainsKey($row.Replacement) -or
            $row.Replacement -cin $rename[$group].Values) {
            throw "Invalid or colliding assertion migration: $($row.Name) -> $($row.Replacement)"
        }
        $rename[$group].Add($row.Name, $row.Replacement)
    }
}

# Rpc and Transform can be delivered independently after Sync. Fixed requires both.
$requiredIssues = switch ($Stage) {
    Baseline  { '^$' }
    Lifecycle { '^L' }
    Sync      { '^[LS]' }
    Rpc       { '^[LSR]' }
    Transform { '^[LST]' }
    Fixed     { '.' }
}
$current = Read-PlayModeResults $Results
$errorsFound = [Collections.Generic.List[string]]::new()
foreach ($group in 'suite','review') {
    foreach ($row in $expected[$group].Values) {
        $replacement = $rename[$group][$row.Name]
        $name = if ($replacement) { $replacement } else { $row.Name }
        $result = $current[$group][$name]
        if (!$result) { $errorsFound.Add("$group missing: $name"); continue }
        if ($Stage -eq 'Baseline') {
            if ($result -cne $row.Result) { $errorsFound.Add("$group baseline changed: $name") }
        } elseif ($result -ne 'Passed' -and ($replacement -or $row.Issue -match $requiredIssues)) {
            $errorsFound.Add("$group must pass: $name")
        }
        if ($replacement -and $current[$group].ContainsKey($row.Name)) {
            $errorsFound.Add("$group still contains replaced assertion: $($row.Name)")
        }
    }
    if ($Stage -eq 'Baseline' -and $current[$group].Count -ne $expected[$group].Count) {
        $errorsFound.Add("$group baseline contains unexpected tests.")
    }
}
foreach ($directory in $PreviousResults) {
    $prior = Read-PlayModeResults $directory
    foreach ($group in 'suite','review') {
        foreach ($name in $prior[$group].Keys) {
            if ($prior[$group][$name] -ne 'Passed') { continue }
            $target = $rename[$group][$name] ?? $name
            if ($current[$group][$target] -cne 'Passed') {
                $errorsFound.Add("$group previously passed in $directory but now failed or missing: $target")
            }
        }
    }
}
if ($errorsFound.Count) { throw ($errorsFound -join [Environment]::NewLine) }
Write-Output "PlayMode expectations matched: $Stage"
