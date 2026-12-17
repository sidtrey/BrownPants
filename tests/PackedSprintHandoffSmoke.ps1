[CmdletBinding()]
param([string] $ToolPath = 'brownpants')

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$tool = (Get-Command -Name $ToolPath -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
$fixture = [System.IO.Directory]::CreateTempSubdirectory('brownpants-handoff-')
$root = $fixture.FullName
$originalLocation = Get-Location
$originalFeature = $env:SPECIFY_FEATURE_DIRECTORY
try {
    $env:SPECIFY_FEATURE_DIRECTORY = $null
    $feature = Join-Path $root 'specs/private-checkout'
    New-Item -ItemType Directory -Path $feature -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $root '.specify') | Out-Null
    '{"feature_directory":"specs/private-checkout"}' | Set-Content -LiteralPath (Join-Path $root '.specify/feature.json')
    foreach ($name in @('spec.md', 'tasks.md', 'acceptance-evidence.json')) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot "../examples/sprint-review/$name") -Destination $feature
    }
    # Invalid UTF-8 catches accidental reuse of the full HTML document loader.
    foreach ($name in @('plan.md', 'verification.md')) {
        [IO.File]::WriteAllBytes((Join-Path $feature $name), [byte[]]@(255))
    }
    Set-Location -LiteralPath $root
    foreach ($phase in @('refine', 'plan', 'implement', 'review', 'retro')) {
        $brief = & $tool workbench . --handoff $phase --counts-only 2>&1 | Out-String
        if ($LASTEXITCODE -ne 0 -or -not $brief.Contains("# Spec Kit handoff | $phase")) {
            throw "Installed CLI cannot produce the $phase handoff. Check the selected executable and package version."
        }
        if (($phase -eq 'plan') -ne $brief.Contains('Plan artifact: present')) {
            throw "Unexpected plan presence reporting for $phase."
        }
        if ($brief -match 'T\d{3}|AC-\d|SC-\d|checkout|synthetic|receipt|payment' -or $brief.Contains($root)) {
            throw "Unexpected fixture detail in aggregate $phase output."
        }
        if (-not $brief.Contains('Failed or blocked ledger rows (1)') -or
            -not $brief.Contains('Checked tasks without a unique recorded pass (1)')) {
            throw "Missing synthetic conflict in $phase output."
        }
    }
    $detail = & $tool workbench . --handoff review 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0 -or $detail -notmatch '(?m)^AC-002 -> T002 \(checked, failed\)' -or
        $detail.IndexOf('AC-002') -ge $detail.IndexOf('AC-001')) {
        throw 'Review did not prioritize the failed retry check.'
    }
    # Exercise a standard Spec Kit feature before any evidence ledger exists.
    $stock = New-Item -ItemType Directory -Path (Join-Path $root 'specs/stock')
    @(
        '### User Story 1 - Private checkout (Priority: P1)'
        '1. **Given** a cart, **When** paying, **Then** show a receipt.'
    ) | Set-Content -LiteralPath (Join-Path $stock.FullName 'spec.md')
    '- [X] T001 [P] [US1] Private payment' | Set-Content -LiteralPath (Join-Path $stock.FullName 'tasks.md')
    $status = & $tool workbench . --feature specs/stock --handoff review --counts-only 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0 -or $status -match 'US1|T001|private|checkout|payment' -or
        -not $status.Contains('all tagged tasks checked: 1 of 1 linked') -or
        -not $status.Contains('without AC identifiers: 1') -or -not $status.Contains('Verification is unknown')) {
        throw 'Standard Spec Kit story progress or aggregate disclosure check failed.'
    }
    '- [ ] T002 Compare `specs/stock/spec.md` with `src/Private.cs`' | Add-Content -LiteralPath (Join-Path $stock.FullName 'tasks.md')
    $files = & $tool workbench . --feature specs/stock --handoff plan --counts-only --check-task-files 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0 -or $files -match 'T002|Private.cs|specs/stock' -or
        -not $files.Contains('1 present, 1 not found, 0 skipped')) {
        throw 'Task file metadata or aggregate disclosure check failed.'
    }
    $pointerHash = (Get-FileHash -LiteralPath '.specify/feature.json').Hash
    # macOS temp paths use /var, while native tools see /private/var as their working directory.
    $absoluteStock = if ($IsMacOS) { Join-Path (& /bin/pwd -P) 'specs/stock' } else { $stock.FullName }
    foreach ($override in @('specs/stock', $absoluteStock)) {
        $env:SPECIFY_FEATURE_DIRECTORY = $override
        $selected = & $tool workbench . --handoff review --counts-only | Out-String
        if ($LASTEXITCODE -or -not $selected.Contains('No acceptance ledger')) {
            throw 'Spec Kit environment override did not take priority over the pointer.'
        }
    }
    $env:SPECIFY_FEATURE_DIRECTORY = '../private-escape'
    $rejected = & $tool workbench . --handoff review --counts-only 2>&1 | Out-String
    if ($LASTEXITCODE -ne 1 -or $rejected.Contains('private-escape')) { throw 'Unsafe override was not rejected privately.' }
    $explicit = & $tool workbench . --feature specs/stock --handoff review --counts-only | Out-String
    if ($LASTEXITCODE -or -not $explicit.Contains('No acceptance ledger') -or
        (Get-FileHash -LiteralPath '.specify/feature.json').Hash -ne $pointerHash) {
        throw 'Explicit feature precedence or pointer preservation failed.'
    }
    $env:SPECIFY_FEATURE_DIRECTORY = $null
    $diagnostic = & $tool workbench . --feature private-missing --handoff review --counts-only 2>&1 | Out-String
    if ($LASTEXITCODE -ne 1 -or $diagnostic -match 'private-missing' -or $diagnostic.Contains($root)) {
        throw 'Missing feature diagnostics failed the disclosure check.'
    }
    if (Test-Path -LiteralPath (Join-Path $root 'TestResults')) { throw 'Unexpected workbench output directory.' }
    & $tool workbench . --save-checkpoint before | Out-Null
    if ($LASTEXITCODE) { throw 'Unable to save synthetic checkpoint.' }
    $saved = Get-Content -LiteralPath 'TestResults/brownpants-checkpoints/checkpoint-before.json' -Raw
    if ($saved -match 'checkout|payment|synthetic-check|dotnet|retry|private') { throw 'Unexpected text in checkpoint.' }
    $tasksFile = Join-Path $feature 'tasks.md'
    (Get-Content -LiteralPath $tasksFile -Raw).Replace('[ ] T003', '[X] T003') | Set-Content -LiteralPath $tasksFile
    $delta = & $tool workbench . --handoff implement --since-checkpoint before --counts-only | Out-String
    if ($LASTEXITCODE -or -not $delta.Contains('Newly checked tasks (1)') -or $delta -match 'T003|AC-003') {
        throw 'Unexpected checkpoint comparison.'
    }
    Write-Output 'Handoff preflight passed for five phases, failure ordering and missing-feature diagnostics using synthetic data.'
} finally {
    $env:SPECIFY_FEATURE_DIRECTORY = $originalFeature
    Set-Location -LiteralPath $originalLocation
    if ($fixture.Parent.FullName -eq [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath()).TrimEnd([char[]]@('/', '\')) -and
        $fixture.Name.StartsWith('brownpants-handoff-')) {
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}
