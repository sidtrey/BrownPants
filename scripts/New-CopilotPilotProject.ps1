[CmdletBinding()]
param([Parameter(Mandatory)][string] $ProjectPath)

$ErrorActionPreference = 'Stop'
$pilot = Split-Path -Parent $PSScriptRoot
$tools = Join-Path $pilot 'tools'
$exe = if ($IsWindows) { 'brownpants.exe' } else { 'brownpants' }
$expected = Join-Path $tools $exe
if (-not (Test-Path -LiteralPath $expected -PathType Leaf)) { throw 'Install the isolated pilot tool first.' }
$specify = (Get-Command specify -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
if (Test-Path -LiteralPath $ProjectPath) { throw 'Choose a new directory outside existing repositories.' }
$project = (New-Item -ItemType Directory -Path $ProjectPath).FullName
$originalPath = $env:PATH
Push-Location -LiteralPath $project
$originalFeature = $env:SPECIFY_FEATURE_DIRECTORY
try {
    $env:SPECIFY_FEATURE_DIRECTORY = $null
    $env:PATH = $tools + [IO.Path]::PathSeparator + $originalPath
    $resolved = Get-Command brownpants -ErrorAction Stop
    if ($resolved.CommandType -ne 'Application' -or $resolved.Source -ne $expected) {
        throw 'The pilot executable is shadowed in this shell.'
    }
    & $specify init --here --integration copilot --non-interactive --ignore-agent-tools | Out-Null
    if ($LASTEXITCODE) { throw 'Spec Kit Copilot initialization failed.' }
    & $specify extension add (Join-Path $pilot 'integrations/speckit-status') --dev | Out-Null
    if ($LASTEXITCODE) { throw 'Status-only extension registration failed.' }
    $skills = @(Get-ChildItem -LiteralPath '.github/skills' -Directory -Filter 'speckit-brownpants*')
    if ($skills.Count -ne 1 -or $skills[0].Name -ne 'speckit-brownpants-handoff') {
        throw 'Unexpected BrownPants skill registration.'
    }
    $skill = Get-Content -LiteralPath '.github/skills/speckit-brownpants-handoff/SKILL.md' -Raw
    $hooks = Get-Content -LiteralPath '.specify/extensions.yml' -Raw
    if ($hooks -notmatch '(?m)^hooks:\s*\{\}\s*$' -or
        -not $skill.Contains('brownpants workbench . --handoff review --counts-only')) {
        throw 'Expected an empty hook map and an aggregate review command.'
    }
    $feature = New-Item -ItemType Directory -Path 'examples/sprint-review'
    foreach ($file in @('spec.md', 'tasks.md', 'acceptance-evidence.json')) {
        Copy-Item -LiteralPath (Join-Path $pilot "examples/sprint-review/$file") -Destination $feature.FullName
    }
    '{"feature_directory":"examples/sprint-review"}' | Set-Content -LiteralPath '.specify/feature.json'
    $brief = brownpants workbench . --handoff review --counts-only
    if ($LASTEXITCODE -or $brief -notcontains 'Failed or blocked ledger rows (1)' -or
        ($brief -join "`n") -match 'T\d{3}|AC-\d|US\d|checkout|payment|RetryPayment') {
        throw 'Unexpected aggregate response. Check the isolated installation.'
    }
    Write-Output 'Synthetic workspace ready. One BrownPants skill, zero hooks. Copilot has not been invoked.'
    Write-Output $brief
} finally {
    $env:SPECIFY_FEATURE_DIRECTORY = $originalFeature
    $env:PATH = $originalPath
    Pop-Location
}
