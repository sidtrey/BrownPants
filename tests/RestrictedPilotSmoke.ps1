[CmdletBinding()]
param([Parameter(Mandatory)][string] $PackagePath)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$temp = [IO.Directory]::CreateTempSubdirectory('brownpants pilot ')
$oldCache = $env:NUGET_PACKAGES
try {
    # Use the physical temp directory so export checks never traverse the macOS /var link.
    $pilotRoot = if ($IsMacOS) {
        Push-Location -LiteralPath $temp.FullName
        try { & /bin/pwd -P } finally { Pop-Location }
    } else { $temp.FullName }
    if (-not $pilotRoot) { throw 'Could not resolve the pilot directory.' }
    $archive = Join-Path $pilotRoot 'BrownPants-pilot.zip'
    $digest = & (Join-Path $root 'scripts/New-RestrictedPilot.ps1') -PackagePath $PackagePath -OutputPath $archive
    if ($digest.Hash -ne (Get-FileHash -LiteralPath $archive).Hash) { throw 'Pilot digest mismatch.' }
    $pilot = Join-Path $pilotRoot 'extracted'
    Expand-Archive -LiteralPath $archive -DestinationPath $pilot
    $files = @(Get-ChildItem -LiteralPath $pilot -File -Recurse -Force)
    if ($files.Count -ne 17) { throw "Review unexpected pilot archive membership ($($files.Count) files)." }
    $profile = Join-Path $pilot 'integrations/speckit-status'
    $manifest = Get-Content -LiteralPath (Join-Path $profile 'extension.yml') -Raw
    if ($manifest -match '(?m)^hooks:' -or $manifest -match 'brownpants\.(context|bug-evidence)' -or
        @(Get-ChildItem -LiteralPath (Join-Path $pilot 'integrations') -File -Recurse -Force).Count -ne 2) {
        throw 'Restricted archive must contain only the on-demand extension.'
    }
    foreach ($name in @('README.md','LICENSE','integrations/speckit-status/extension.yml',
        'integrations/speckit-status/commands/handoff.md')) {
        if (-not (Test-Path -LiteralPath (Join-Path $pilot $name) -PathType Leaf)) { throw "Missing $name." }
    }
    $config = Join-Path $pilot 'NuGet.Config'
    [xml]$settings = Get-Content -LiteralPath $config -Raw
    $sources = $settings.configuration.packageSources
    if ($sources.FirstChild.Name -ne 'clear' -or @($sources.add).Count -ne 1 -or $sources.add.value -ne './feed') {
        throw 'Pilot must use only its local package feed.'
    }
    $env:NUGET_PACKAGES = Join-Path $pilot 'cache'
    $tools = Join-Path $pilot 'tools'
    dotnet tool install BrownPants.Cli --version 0.4.0 --configfile $config --tool-path $tools
    if ($LASTEXITCODE) { throw 'Pilot installation failed.' }
    $exe = if ($IsWindows) { 'brownpants.exe' } else { 'brownpants' }
    & (Join-Path $pilot 'tests/PackedSprintHandoffSmoke.ps1') -ToolPath (Join-Path $tools $exe)
    $project = Join-Path $pilotRoot 'copilot project'
    $setup = Join-Path $pilot 'scripts/New-CopilotPilotProject.ps1'
    $beforePath = $env:PATH
    $beforeLocation = (Get-Location).Path
    $preflight = & $setup -ProjectPath $project
    if ($env:PATH -cne $beforePath -or (Get-Location).Path -ne $beforeLocation -or
        $preflight -notcontains 'Failed or blocked ledger rows (1)') { throw 'Pilot project setup failed.' }
    $inputs = @(Get-ChildItem -LiteralPath (Join-Path $project 'examples/sprint-review') -Recurse -File)
    if ($inputs.Count -ne 3) { throw 'Only the synthetic status inputs should be staged.' }
    try {
        & $setup -ProjectPath $project
        throw 'Pilot setup accepted an existing project.'
    } catch {
        if ($_.Exception.Message -notlike 'Choose a new directory*') { throw }
    }
    $demo = Join-Path $pilot 'examples/sprint-review'
    $tool = Join-Path $tools $exe
    $export = Join-Path $pilot 'scripts/Export-ReviewExcerpt.ps1'
    $excerpt = Join-Path $pilotRoot 'aggregate only'
    & $export -ToolPath $tool -Repository $pilot -Feature examples/sprint-review -OutputDirectory $excerpt
    $review = Get-Content -LiteralPath (Join-Path $excerpt 'review.md') -Raw
    if (@(Get-ChildItem -LiteralPath $excerpt -Force).Count -ne 1 -or
        -not $review.Contains('Failed or blocked ledger rows (1)') -or
        $review -match 'AC-002|T002|US1|CheckoutFixture|payment|synthetic-check|\.csproj' -or $review.Contains($pilot)) {
        throw 'Aggregate excerpt disclosure or coverage check failed.'
    }
    $invalidExcerpt = Join-Path $pilotRoot 'ambiguous ledger'
    '{"tasks":[{"taskId":"T002","result":"failed","result":"passed"}]}' |
        Set-Content -LiteralPath (Join-Path $project 'examples/sprint-review/acceptance-evidence.json')
    & $export -ToolPath $tool -Repository $project -Feature examples/sprint-review -OutputDirectory $invalidExcerpt
    $invalidText = Get-Content -LiteralPath (Join-Path $invalidExcerpt 'review.md') -Raw
    if (-not $invalidText.Contains('Evidence ledger unreadable') -or $invalidText -match 'T002|0 failed or blocked|1 passed') {
        throw 'Ambiguous ledger was presented as trustworthy.'
    }
    foreach ($invalid in @($excerpt, (Join-Path $pilot 'inside'))) {
        try {
            & $export -ToolPath $tool -Repository $pilot -Feature examples/sprint-review -OutputDirectory $invalid
            throw 'Excerpt accepted a disallowed destination.'
        } catch {
            if ($_.Exception.Message -notmatch 'already exists|outside the source repository') { throw }
        }
    }
    $brief = & $tool workbench $pilot --feature examples/sprint-review --handoff plan --check-task-files | Out-String
    if ($LASTEXITCODE -or -not $brief.Contains('2 present, 0 not found, 0 skipped')) {
        throw 'The retry task must point to both bundled files.'
    }
    $leads = & $tool investigate $demo --clue RetryPayment --limit 10 | Out-String
    if ($LASTEXITCODE -or -not $leads.Contains('src/PaymentAdapter.cs:') -or
        -not $leads.Contains('tests/RetryPaymentCheck.cs:')) { throw 'Retry investigation lost source or test leads.' }
    $run = Join-Path $pilot 'comparison'
    & (Join-Path $pilot 'scripts/Invoke-RetryPilot.ps1') -ToolPath $tool -OutputDirectory $run
    $presentation = Join-Path $pilotRoot 'presentation'
    Expand-Archive -LiteralPath (Join-Path $run 'BrownPants-offline-demo.zip') -DestinationPath $presentation
    $expectedFiles = @('index.html','legacy.html','candidate.html','changes.txt','legacy/handoff.txt','candidate/handoff.txt')
    $actualFiles = @(Get-ChildItem -LiteralPath $presentation -File -Recurse -Force)
    if ($actualFiles.Count -ne $expectedFiles.Count) { throw 'Unexpected presentation contents.' }
    foreach ($file in $expectedFiles) {
        $copy = Join-Path $presentation $file
        if ((Get-FileHash -LiteralPath $copy).Hash -ne (Get-FileHash -LiteralPath (Join-Path $run $file)).Hash) {
            throw 'Presentation copy differs from the experiment.'
        }
        $content = Get-Content -LiteralPath $copy -Raw
        if ($content.Contains($temp.FullName) -or $content.Contains($root) -or $content -match '(?i)(src|href)\s*=\s*["''](?:https?:|//|file:)') {
            throw 'Unexpected local path or external dependency in presentation.'
        }
    }
    $index = Get-Content -LiteralPath (Join-Path $presentation 'index.html') -Raw
    $links = [regex]::Matches($index, 'href="([^"]+)"')
    if ($links.Count -ne 5) { throw 'Missing presentation links.' }
    foreach ($link in $links) {
        if ($link.Groups[1].Value -cnotin $expectedFiles) { throw 'Unbundled presentation link.' }
    }
    foreach ($phase in @('refine','plan','implement','review','retro')) {
        if (-not $index.Contains("# Spec Kit handoff | $phase")) { throw "Missing $phase handoff." }
    }
    if ($index.Contains('{{') -or -not $index.Contains('legacy attempts=2 charges=2 expected=1 exit=1') -or
        -not $index.Contains('candidate attempts=2 charges=1 expected=1 exit=0')) { throw 'Incomplete comparison page.' }
    $changes = Get-Content -LiteralPath (Join-Path $run 'changes.txt') -Raw
    if (-not $changes.Contains('Failed or blocked records now marked passed (1)') -or $changes -match 'T002|AC-002') {
        throw 'Unexpected aggregate comparison.'
    }
    foreach ($case in @('legacy', 'candidate')) {
        $expected = if ($case -eq 'legacy') { 2 } else { 1 }
        $status = if ($case -eq 'legacy') { 'failed' } else { 'passed' }
        $page = Get-Content -LiteralPath (Join-Path $run "$case.html") -Raw
        $ledger = Get-Content -LiteralPath (Join-Path $run "$case/acceptance-evidence.json") -Raw | ConvertFrom-Json
        $brief = Get-Content -LiteralPath (Join-Path $run "$case/handoff.txt") -Raw
        if ($ledger.tasks.Count -ne 1 -or $ledger.tasks[0].result -ne $status -or
            -not $page.Contains("Checked · $status") -or
            -not $page.Contains("href='#evidence-title'") -or
            -not $page.Contains("AC-002 $case attempts=2 charges=$expected expected=1") -or
            -not $brief.Contains('Criteria without an unambiguous task mapping (2)') -or
            $brief -match 'AC-002|T002|CheckoutFixture') {
            throw "Unexpected evidence for $case."
        }
    }
} finally {
    $env:NUGET_PACKAGES = $oldCache
    if ($temp.Parent.FullName -eq [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([char[]]@('/', '\')) -and
        $temp.Name.StartsWith('brownpants pilot ')) {
        Remove-Item -LiteralPath $temp.FullName -Recurse -Force
    }
}
