# Quickstart: Work Marker Context

## Verification

```powershell
dotnet build BrownPants.sln
dotnet test BrownPants.sln
$fullMetalRoot = Read-Host 'Path to the FullMetalFile_React checkout'
dotnet run --project src/BrownPants.Cli -- inspect $fullMetalRoot --format markdown --limit 10000
dotnet run --project src/BrownPants.Cli -- inspect $fullMetalRoot --format json --limit 10000
```

Review that FullMetalFile's C# work-marker records carry syntax contexts and that sampled markers in other source languages use `Unclassified`. Compare the JSON and Markdown sample locations and context labels.

## Verified results (2026-11-06)

- `dotnet build BrownPants.sln`: passed, 0 warnings and 0 errors.
- Focused repository scanner tests: 114 passed, 0 failed, 0 skipped.
- Full BrownPants suite: 425 passed, 0 failed, 0 skipped.
- FullMetalFile scan: 4 source markers, all classified as C# comments; JSON and Markdown marker samples matched 4/4, with no omitted samples.
- Acceptance criteria digest: `dce87e9a48480aaf3e75b555b266e5fbff5f3a62a1d68219b0c7f27e8ee63ad1`.
- Acceptance evidence ledger: verified after implementation.

The FullMetalFile report itself stayed in the local temporary directory. This feature records only aggregate verification results, not the inspected repository inventory or source snippets.
