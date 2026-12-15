# Quickstart: Spec Kit Skip Diagnostics

From the BrownPants repository root:

```powershell
dotnet test tests/BrownPants.Tests/BrownPants.Tests.csproj --filter FullyQualifiedName~SddArtifactConsistencyAnalyzerTests
dotnet run --project src/BrownPants.Cli -- inspect <repository-root> --format json --limit 10
dotnet run --project src/BrownPants.Cli -- inspect <repository-root> --format markdown --limit 10
```

Expected behavior: JSON and Markdown retain the aggregate skip count and list a bounded, stable sample of feature-relative paths with reason codes and an omitted count. No artifact contents or absolute paths are emitted. Supported status candidates remain unchanged.

## Initial FullMetalFile diagnostic result

The initial BrownPants scan of the FullMetalFile checkout:

- 37 feature specs; 0 status candidates; 6 unclassified features; all 6 skip diagnostics emitted with 0 omitted.
- `specs/001-api-capability-enforcement`: `UnsupportedEvidenceSchema` (legacy `id`/`status` ledger fields).
- `specs/002-document-creator-attribution`, `specs/003-transitive-package-security`, `specs/004-safe-archive-import`, and `specs/023-truthful-document-conversion`: `MissingEvidenceFile`.
- `specs/017-provider-neutral-storage-mode`: `UnsupportedStatus` (`Implemented; verification in progress`).
- JSON and Markdown both named the same skipped feature paths and reasons. JSON and Markdown reports were retained locally under the BrownPants `TestResults` directory; the skip entries contain only relative paths and stable codes.

These were metadata diagnostics, not findings that those FullMetalFile features were broken or unimplemented. Source tests and current package auditing were reviewed before reconciling the four missing-ledger features. New evidence ledgers for features 002, 003, 004, and 023 now pass BrownPants' structural evidence validator; features 002, 003, and 004 were reconciled to `Implemented`.

## Refreshed FullMetalFile result

After reviewing the OCR provider seam and recording the current full-suite/provider-selection checks, BrownPants reports 37 feature specs, 0 status candidates, and 1 skip with 0 omitted:

- `specs/001-api-capability-enforcement`: `UnsupportedEvidenceSchema`; its legacy `id`/`status` ledger remains unclassified.
- Feature 017's status was reconciled to `Implemented` after the storage-mode acceptance digest and evidence ledger validated, the current full suite/build passed, and `OcrProviderSelectionTests` confirmed a separately registered LLM-shaped provider can use the unchanged `IOcrService` contract.

No acceptance-criteria baselines were initialized for the older features because they predate the baseline workflow. Reason codes remain review leads, and recorded evidence does not prove commands ran.

## BrownPants verification

- Focused `SddArtifactConsistencyAnalyzerTests`: 9 passed, 0 failed.
- `dotnet build BrownPants.sln`: passed with 0 warnings and 0 errors.
- `dotnet test BrownPants.sln`: 434 passed, 0 failed, 0 skipped.
- `pwsh -NoProfile -File tests/SpeckitExtensionTests.ps1`: passed; required pre-hooks, post-hook, optional bug hook, and live Spec Kit integration passed.
- A fresh local 0.4.0 package built from this checkout and installed from an isolated local NuGet feed reported the same current result as the source CLI: 37 features, 0 candidates, and 1 reason-coded skip (`specs/001-api-capability-enforcement`: `UnsupportedEvidenceSchema`). JSON and Markdown are retained under ignored `TestResults/feature084-packed-fullmetal.*` files.
- The six-skip packed report from November 6 is historical and has been replaced by the refreshed artifact. Five former skips were reconciled in the FullMetalFile checkout; the legacy evidence schema in feature 001 remains.
- Acceptance criteria digest `1e21bebee4a3f92a83f3be7d9fc70ccd7d234f39744f0657497f973a88a19c70` and feature evidence ledger were validated after implementation.
