<#
.SYNOPSIS
Compares two sets of BenchmarkDotNet JSON reports and prints a Markdown table.
.DESCRIPTION
Regressions are reported as workflow warnings and do not fail the run: the timings come from shared runners.
#>
param(
    [Parameter(Mandatory)] [string] $BaselinePath,
    [Parameter(Mandatory)] [string] $CurrentPath,
    [string] $BaselineName = 'the previous run',
    [double] $TimeThreshold = 0.2,
    [double] $AllocationThreshold = 0.05,
    [string] $SummaryPath = $env:GITHUB_STEP_SUMMARY
)

$ErrorActionPreference = 'Stop'
$invariant = [Globalization.CultureInfo]::InvariantCulture

function Read-Report([string] $path) {
    $result = @{ Processors = @(); Benchmarks = [ordered]@{} }
    foreach ($file in Get-ChildItem -LiteralPath $path -Filter '*-report-full-compressed.json' -Recurse -File | Sort-Object Name) {
        $report = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json
        $result.Processors += $report.HostEnvironmentInfo.ProcessorName
        foreach ($benchmark in $report.Benchmarks) {
            # Unlike FullName, DisplayInfo also tells apart the jobs of one benchmark.
            $result.Benchmarks[$benchmark.DisplayInfo] = $benchmark
        }
    }
    $result.Processors = @($result.Processors | Sort-Object -Unique)
    return $result
}

function Format-Time($nanoseconds) {
    if ($null -eq $nanoseconds) { return '—' }
    $units = @('ns', 'μs', 'ms', 's')
    $value = [double] $nanoseconds
    $unit = 0
    while ($value -ge 1000 -and $unit -lt $units.Count - 1) { $value /= 1000; $unit++ }
    return $value.ToString('0.##', $invariant) + ' ' + $units[$unit]
}

function Format-Bytes($bytes) {
    if ($null -eq $bytes) { return '—' }
    return ([double] $bytes).ToString('#,0', $invariant) + ' B'
}

function Format-Change($before, $after) {
    if ($null -eq $before -or $null -eq $after) { return '—' }
    if ($before -eq 0) { return $(if ($after -eq 0) { '0%' } else { 'new' }) }
    return (($after / $before - 1) * 100).ToString('+0.#;-0.#;0', $invariant) + '%'
}

$baseline = Read-Report $BaselinePath
$current = Read-Report $CurrentPath
if ($current.Benchmarks.Count -eq 0) { throw "No benchmark reports were found in '$CurrentPath'." }

$sameProcessor = ($baseline.Processors -join ', ') -eq ($current.Processors -join ', ')
$regressions = @()
$failed = @()
$rows = foreach ($key in $current.Benchmarks.Keys) {
    $after = $current.Benchmarks[$key]
    $before = $baseline.Benchmarks[$key]
    $timeAfter = $after.Statistics.Mean
    $timeBefore = $before.Statistics.Mean
    $bytesAfter = $after.Memory.BytesAllocatedPerOperation
    $bytesBefore = $before.Memory.BytesAllocatedPerOperation
    $notes = @()
    $name = $key -replace '\|', '\|'

    if ($null -eq $timeAfter) {
        $notes += 'no result'
        $failed += $key
    }
    elseif ($null -eq $before) {
        $notes += 'new'
    }
    else {
        if ($null -ne $timeBefore -and $sameProcessor) {
            $noise = 3 * [Math]::Sqrt([Math]::Pow($before.Statistics.StandardError, 2) + [Math]::Pow($after.Statistics.StandardError, 2))
            $difference = $timeAfter - $timeBefore
            if ([Math]::Abs($difference) -gt $noise) {
                if ($difference -gt $timeBefore * $TimeThreshold) {
                    $notes += '⚠️ slower'
                    $regressions += "${key}: time $(Format-Change $timeBefore $timeAfter)"
                }
                elseif (-$difference -gt $timeBefore * $TimeThreshold) { $notes += 'faster' }
            }
        }
        # A few bytes per operation may come from the measurement itself.
        if ($null -ne $bytesBefore -and $null -ne $bytesAfter -and
            $bytesAfter - $bytesBefore -gt [Math]::Max(16, $bytesBefore * $AllocationThreshold)) {
            $notes += '⚠️ more memory'
            $regressions += "${key}: memory $(Format-Change $bytesBefore $bytesAfter)"
        }
    }

    '| {0} | {1} | {2} | {3} | {4} | {5} | {6} | {7} |' -f $name, (Format-Time $timeBefore), (Format-Time $timeAfter),
        (Format-Change $timeBefore $timeAfter), (Format-Bytes $bytesBefore), (Format-Bytes $bytesAfter),
        (Format-Change $bytesBefore $bytesAfter), ($notes -join ', ')
}
$removed = @($baseline.Benchmarks.Keys | Where-Object { -not $current.Benchmarks.Contains($_) })

$summary = @("## Benchmarks compared with $BaselineName", '')
if (-not $sameProcessor) {
    $summary += "The processors differ ($($baseline.Processors -join ', ') → $($current.Processors -join ', ')), so only memory is checked.", ''
}
$summary += '| Benchmark | Time before | Time now | Change | Memory before | Memory now | Change | |'
$summary += '| --- | ---: | ---: | ---: | ---: | ---: | ---: | --- |'
$summary += $rows
if ($removed) { $summary += '', "Not measured any more: $($removed -join '; ')." }

$summary
if ($SummaryPath) { $summary | Out-File -LiteralPath $SummaryPath -Append -Encoding utf8 }
foreach ($regression in $regressions) { Write-Output "::warning title=Benchmark regression::$regression" }
foreach ($benchmark in $failed) { Write-Output "::warning title=Benchmark without a result::$benchmark" }
