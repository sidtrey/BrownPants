[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $ToolPath,
    [Parameter(Mandatory)][string] $Repository,
    [Parameter(Mandatory)][string] $OutputDirectory,
    [string] $Feature
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$tool = (Get-Command $ToolPath -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
$root = (Get-Item -LiteralPath $Repository).FullName
$destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$relative = [IO.Path]::GetRelativePath($root, $destination)
if (-not [IO.Path]::IsPathRooted($relative) -and -not $relative.StartsWith("..$([IO.Path]::DirectorySeparatorChar)")) {
    throw 'Choose a fresh output directory outside the source repository.'
}
if (Test-Path -LiteralPath $destination) { throw 'The output directory already exists.' }
# Refuse aliases into the source tree and inherited workspace instructions.
$parent = Get-Item -LiteralPath (Split-Path -Parent $destination)
while ($parent) {
    if (($parent.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        (Test-Path -LiteralPath (Join-Path $parent.FullName '.git')) -or
        (Test-Path -LiteralPath (Join-Path $parent.FullName 'AGENTS.md'))) {
        throw 'Choose a parent outside repositories, directory links and inherited AGENTS.md instructions.'
    }
    $parent = $parent.Parent
}
$arguments = @('workbench', $root, '--handoff', 'review', '--counts-only')
if ($PSBoundParameters.ContainsKey('Feature')) { $arguments += @('--feature', $Feature) }
$lines = & $tool @arguments 2>&1
if ($LASTEXITCODE -or $lines[0] -cne '# Spec Kit handoff | review') {
    throw 'Aggregate review unavailable. No excerpt created.'
}
# Transfer only a small allowlist of complete, fixed-format lines. Never copy raw diagnostics.
$selected = @('# Sprint review', '', 'Use only these aggregate observations. No files or tools are needed.',
    'Identify the highest priority issue and one local check. Treat recorded results as unverified claims.', '')
$patterns = @(
    '^Recognized stories: [0-9]+, [0-9]+ criteria, [0-9]+ tasks \([0-9]+ open\)\.$',
    '^No acceptance ledger\. Task checkboxes show progress only\. Verification is unknown\.$',
    '^Evidence ledger unreadable\. Repair it before review\.$',
    '^Acceptance criteria changed since the recorded baseline$',
    '^Failed or blocked ledger rows \([0-9]+\)$',
    '^Task IDs with missing, ambiguous or inconsistent results \([0-9]+\)$',
    '^Ledger rows with missing or ambiguous links: [0-9]+$',
    '^Criteria without an unambiguous task mapping \([0-9]+\)$',
    '^Checked tasks without a unique recorded pass \([0-9]+\)$',
    '^Recorded results across all ledger rows: [0-9]+ passed, [0-9]+ planned, [0-9]+ failed or blocked, [0-9]+ unrecognized\.$'
)
foreach ($pattern in $patterns) {
    $matchesForField = @($lines -cmatch $pattern)
    if ($matchesForField.Count -gt 1) { throw 'Duplicate aggregate field. No excerpt created.' }
    $selected += $matchesForField
}
if ($selected[5] -cnotlike 'Recognized stories:*' -or
    -not ($selected -cmatch '^(No acceptance ledger\.|Evidence ledger unreadable\.|Recorded results across all ledger rows:)')) {
    throw 'Incomplete aggregate review. No excerpt created.'
}
$folder = New-Item -ItemType Directory -Path $destination
$selected | Set-Content -LiteralPath (Join-Path $folder.FullName 'review.md') -Encoding utf8
Write-Output 'Created review.md. Review locally before sharing. No Copilot request was made.'
