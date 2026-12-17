[CmdletBinding()]
param([Parameter(Mandatory)][string] $OutputDirectory)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$source = Join-Path $root 'integrations/speckit'
$manifest = Get-Content -LiteralPath (Join-Path $source 'extension.yml') -Raw
if ($manifest -cnotmatch '(?m)^  version: ([0-9]+\.[0-9]+\.[0-9]+)\s*$') { throw 'Missing extension version.' }
$version = $Matches[1]
$files = [ordered]@{
    'extension.yml' = 'integrations/speckit/extension.yml'
    'README.md' = 'integrations/speckit/Release.md'
    'LICENSE' = 'LICENSE'
}
foreach ($match in [regex]::Matches($manifest, '(?m)^    +file: (commands/[a-z0-9-]+\.md)\s*$')) {
    $relative = $match.Groups[1].Value
    $files.Add($relative, "integrations/speckit/$relative")
}
if ($files.Count -ne 6) { throw 'Expected three extension commands.' }
foreach ($relative in $files.Values) {
    if (-not (Test-Path -LiteralPath (Join-Path $root $relative) -PathType Leaf)) { throw "Missing $relative." }
}
$folder = New-Item -ItemType Directory -Path $OutputDirectory -Force
$path = Join-Path $folder.FullName "brownpants-speckit-$version.zip"
$archive = [IO.Compression.ZipFile]::Open($path, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($file in $files.GetEnumerator()) {
        $entry = $archive.CreateEntry($file.Key)
        $entry.LastWriteTime = [DateTimeOffset]::new(1980, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
        $stream = $entry.Open()
        try {
            $text = [IO.File]::ReadAllText((Join-Path $root $file.Value)).Replace("`r`n", "`n")
            $stream.Write([Text.Encoding]::UTF8.GetBytes($text))
        } finally { $stream.Dispose() }
    }
} finally { $archive.Dispose() }
Get-FileHash -LiteralPath $path -Algorithm SHA256
