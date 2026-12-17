[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $PackagePath,
    [Parameter(Mandatory)][string] $OutputPath
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$package = Get-Item -LiteralPath $PackagePath
$destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
if ([IO.Path]::GetExtension($destination) -ne '.zip') { throw 'Choose a new .zip output file.' }
if ($package.Name -cne 'BrownPants.Cli.0.4.0.nupkg') { throw 'Expected BrownPants.Cli.0.4.0.nupkg.' }

# Explicit membership keeps workspace reports, caches and local configuration out of the outer archive.
$files = [ordered]@{
    'README.md' = 'docs/restricted-pilot.md'
    'LICENSE' = 'LICENSE'
    'NuGet.Config' = 'scripts/pilot.NuGet.Config'
}
foreach ($relative in @(
    'integrations/speckit-status/extension.yml',
    'integrations/speckit-status/commands/handoff.md',
    'scripts/Export-ReviewExcerpt.ps1',
    'scripts/New-CopilotPilotProject.ps1',
    'scripts/Invoke-RetryPilot.ps1',
    'scripts/RetryReview.html',
    'tests/PackedSprintHandoffSmoke.ps1',
    'examples/sprint-review/CheckoutFixture.csproj',
    'examples/sprint-review/src/PaymentAdapter.cs',
    'examples/sprint-review/tests/RetryPaymentCheck.cs',
    'examples/sprint-review/spec.md',
    'examples/sprint-review/tasks.md',
    'examples/sprint-review/acceptance-evidence.json'
)) { $files[$relative] = $relative }

$zip = [IO.Compression.ZipFile]::Open($destination, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($entry in $files.GetEnumerator()) {
        $source = Join-Path $root $entry.Value
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $source, $entry.Key)
    }
    [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $package.FullName, "feed/$($package.Name)", [IO.Compression.CompressionLevel]::NoCompression)
} finally {
    $zip.Dispose()
}
Get-FileHash -LiteralPath $destination -Algorithm SHA256
