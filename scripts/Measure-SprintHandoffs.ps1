[CmdletBinding()]
param([Parameter(Mandatory)][string] $ToolPath)

# Local corpus check. Only aggregate measurements go to stdout.
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$root = Split-Path -Parent $PSScriptRoot
$tool = (Get-Command $ToolPath -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
$stats = [ordered]@{
    features = 0
    withoutSpec = 0
    withLedger = 0
    tasks = 0
    openTasks = 0
    ledgerRows = 0
    inputBytes = 0
    summaryBytes = 0
    smallerSummaries = 0
    commandFailures = 0
    taskCountMismatches = 0
    resultCountMismatches = 0
    identifierMatches = 0
}
foreach ($dir in Get-ChildItem -LiteralPath (Join-Path $root 'specs') -Directory | Sort-Object Name) {
    if ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked feature directory in corpus.' }
    $files = @{}
    $bytes = 0
    foreach ($name in @('spec.md','tasks.md','acceptance-evidence.json','acceptance-criteria.sha256')) {
        $path = Join-Path $dir.FullName $name
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { continue }
        $file = Get-Item -LiteralPath $path
        if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked feature file in corpus.' }
        $files[$name] = $path
        $bytes += $file.Length
    }
    if (-not $files.ContainsKey('spec.md')) { $stats.withoutSpec++; continue }
    $stats.features++
    $summary = & $tool workbench $root --feature "specs/$($dir.Name)" --handoff review --counts-only 2>&1
    if ($LASTEXITCODE) { $stats.commandFailures++; continue }
    $text = ($summary -join "`n") + "`n"
    $length = [Text.Encoding]::UTF8.GetByteCount($text)
    $stats.inputBytes += $bytes
    $stats.summaryBytes += $length
    if ($length -lt $bytes) { $stats.smallerSummaries++ }
    if ($text -cmatch '\b(?:T\d{3,}|US\d+|(?:AC|SC)-\d+)\b' -or $text.Contains($root) -or $text.Contains($dir.Name)) {
        $stats.identifierMatches++
    }
    $tasks = 0
    $open = 0
    if ($files.ContainsKey('tasks.md')) {
        foreach ($line in [IO.File]::ReadLines($files['tasks.md'])) {
            if ($line -cmatch '^\s*-\s+\[([ xX])\]\s+T[0-9]{3,}\s+') {
                $tasks++
                if ($Matches[1] -eq ' ') { $open++ }
            }
        }
    }
    $stats.tasks += $tasks
    $stats.openTasks += $open
    if (-not $text.Contains(", $tasks tasks ($open open).")) { $stats.taskCountMismatches++ }
    if ($files.ContainsKey('acceptance-evidence.json')) {
        $stats.withLedger++
        $rows = (Get-Content -LiteralPath $files['acceptance-evidence.json'] -Raw | ConvertFrom-Json).tasks
        $stats.ledgerRows += $rows.Count
        $passed = @($rows | Where-Object result -CEQ passed).Count
        $planned = @($rows | Where-Object result -CEQ planned).Count
        $failed = @($rows | Where-Object { $_.result -cin @('failed','blocked') }).Count
        $other = $rows.Count - $passed - $planned - $failed
        if (-not $text.Contains("$passed passed, $planned planned, $failed failed or blocked, $other unrecognized.")) {
            $stats.resultCountMismatches++
        }
    } elseif (-not $text.Contains('No acceptance ledger.')) { $stats.resultCountMismatches++ }
}
$stats | ConvertTo-Json
if (-not $stats.features -or $stats.commandFailures -or $stats.taskCountMismatches -or
    $stats.resultCountMismatches -or $stats.identifierMatches) { throw 'Review corpus check failed.' }
