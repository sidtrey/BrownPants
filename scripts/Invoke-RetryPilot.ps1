[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $ToolPath,
    [Parameter(Mandatory)][string] $OutputDirectory
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$tool = (Get-Command -Name $ToolPath -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
$root = Split-Path -Parent $PSScriptRoot
$demo = Join-Path $root 'examples/sprint-review'
$config = Join-Path $root 'NuGet.Config'
if (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'pilot.NuGet.Config')) {
    $config = Join-Path $PSScriptRoot 'pilot.NuGet.Config'
}
if (Test-Path -LiteralPath $OutputDirectory) { throw 'Choose a new directory to preserve prior runs.' }
$destination = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$project = Join-Path $demo 'CheckoutFixture.csproj'
dotnet build $project --configfile $config --nologo --output (Join-Path $destination 'build')
if ($LASTEXITCODE) { throw 'Cannot build the reviewed synthetic fixture.' }
$fixture = Join-Path $destination 'build/CheckoutFixture.dll'
$digest = (Get-FileHash -LiteralPath $fixture -Algorithm SHA256).Hash
$page = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'RetryReview.html') -Raw
$observations = @()
foreach ($case in @('legacy', 'candidate')) {
    $result = @(& dotnet $fixture $case)
    $exit = $LASTEXITCODE
    if ($result.Count -ne 1 -or $result[0] -notmatch "^AC-002 $case attempts=2 charges=([12]) expected=1$") {
        throw "Unexpected $case output. No result recorded."
    }
    $charges = [int]$Matches[1]
    if ($exit -ne ($charges - 1)) { throw "Inconsistent $case exit code. No result recorded." }
    $status = if ($exit -eq 0) { 'passed' } else { 'failed' }
    $feature = (New-Item -ItemType Directory -Path (Join-Path $destination $case)).FullName
    Copy-Item -LiteralPath (Join-Path $demo 'spec.md') -Destination $feature
    @(
        '- [ ] T001 Receipt contract (untested)'
        "- [X] T002 [US1] Run the payment retry check"
        '- [ ] T003 Cart recovery (untested)'
    ) | Set-Content -LiteralPath (Join-Path $feature 'tasks.md')
    $command = "dotnet build/CheckoutFixture.dll $case"
    @("# Retry check ($case)", $command, $result[0], "Exit code $exit", "Assembly SHA-256 $digest",
        'Only AC-002 was exercised. Receipt and cart recovery remain untested.') |
        Set-Content -LiteralPath (Join-Path $feature 'verification.md')
    $entry = [ordered]@{
        taskId = 'T002'
        criterionIds = @('AC-002')
        result = $status
        verificationCommand = $command
        evidencePaths = @("$case/verification.md")
    }
    [ordered]@{ schemaVersion = 1; tasks = @($entry) } | ConvertTo-Json -Depth 5 |
        Set-Content -LiteralPath (Join-Path $feature 'acceptance-evidence.json')
    & $tool workbench $destination --feature $case --output "$case.html"
    if ($LASTEXITCODE) { throw "Unable to render $case review." }
    $summary = & $tool workbench $destination --feature $case --handoff review --counts-only
    if ($LASTEXITCODE) { throw "Unable to summarize $case review." }
    $summary | Set-Content -LiteralPath (Join-Path $feature 'handoff.txt')
    $page = $page.Replace("{{$($case)Status}}", $status).Replace("{{$($case)Count}}", [string]$charges)
    $unit = if ($charges -eq 1) { 'simulated charge' } else { 'simulated charges' }
    $page = $page.Replace("{{$($case)Unit}}", $unit)
    $observations += "$($result[0]) exit=$exit"
    Write-Output $result[0]
}

$changes = & $tool workbench $destination --feature candidate --previous-feature legacy --handoff review --counts-only
if ($LASTEXITCODE) { throw 'Unable to compare retry evidence.' }
$changes | Set-Content -LiteralPath (Join-Path $destination 'changes.txt')

$questions = [ordered]@{
    refine = 'What behavior must stay the same?'
    plan = 'Which provider guarantee matters?'
    implement = 'Which tasks are still open?'
    review = 'Which acceptance checks have evidence?'
    retro = 'What should we change in the next sprint?'
}
$notes = @{
    refine = 'A timeout must leave a recoverable cart. Retrying the same order must produce one charge and one receipt.'
    plan = 'Check how long the provider remembers a payment key and whether it returns the original receipt on retry.'
    implement = 'The candidate preserves the key. Add receipt and cart recovery tests before closing the two remaining tasks.'
    review = 'Compare the two observed charge counts against AC-002. Neither run verifies AC-001 or AC-003.'
    retro = 'Add a test for losing the response after the provider commits a charge. Include it when reviewing future adapter changes.'
}
$sections = foreach ($phase in $questions.Keys) {
    $brief = & $tool workbench $destination --feature candidate --handoff $phase --counts-only
    if ($LASTEXITCODE) { throw "Cannot generate $phase handoff." }
    $safe = [Net.WebUtility]::HtmlEncode(($brief -join "`n"))
    "<details><summary>$phase <span>$($questions[$phase])</span></summary><p>$($notes[$phase])</p><pre>$safe</pre></details>"
}
$page = $page.Replace('{{phases}}', ($sections -join "`n")).Replace('{{digest}}', $digest)
$page = $page.Replace('{{observations}}', [Net.WebUtility]::HtmlEncode(($observations -join "`n")))
$page | Set-Content -LiteralPath (Join-Path $destination 'index.html')

# Package only the presentation and its linked reports, never the build or feature directories.
$archivePath = Join-Path $destination 'BrownPants-offline-demo.zip'
$archive = [IO.Compression.ZipFile]::Open($archivePath, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($name in @('index.html', 'legacy.html', 'candidate.html', 'changes.txt', 'legacy/handoff.txt', 'candidate/handoff.txt')) {
        $file = Join-Path $destination $name
        $entry = $archive.CreateEntry($name)
        $entry.LastWriteTime = [DateTimeOffset]::new(1980, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
        $stream = $entry.Open()
        try {
            $stream.Write([IO.File]::ReadAllBytes($file))
        } finally {
            $stream.Dispose()
        }
    }
} finally {
    $archive.Dispose()
}
Write-Output "Presentation ZIP SHA-256 $((Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash)"
