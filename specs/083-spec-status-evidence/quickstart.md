# Quickstart: Spec Status Evidence Consistency

## Verify

1. Run `dotnet test BrownPants.sln --no-restore --filter FullyQualifiedName~SddArtifactConsistency`.
2. Run `dotnet build BrownPants.sln --no-restore` and `dotnet test BrownPants.sln --no-restore`.
3. Set `$fullMetalRoot = Read-Host 'Path to the FullMetalFile_React checkout'`, then run `dotnet run --project src/BrownPants.Cli -- inspect $fullMetalRoot --format markdown --limit 10000` and compare its candidate with feature 034's source files.
4. Run `dotnet run --project src/BrownPants.Cli -- evidence $fullMetalRoot --clue StatusBehindEvidence --format json --limit 100`.
5. Verify the feature 034 acceptance hash and evidence ledger before correcting its declared status.

Historical result before the feature 034 status correction: feature 034 was reported as a status consistency candidate with 28 checked tasks and 28 passed ledger entries. That report stated that recorded ledger results do not prove the commands ran.

## Historical verification results (2026-11-06)

- Focused analyzer tests: 6 passed, 0 failed.
- `dotnet build BrownPants.sln --no-restore`: passed, 0 warnings and 0 errors.
- `dotnet test BrownPants.sln --no-restore`: passed, 431 tests, 0 failed and 0 skipped.
- `pwsh -NoProfile -File tests/SpeckitExtensionTests.ps1`: passed; all nine required lifecycle pre-hooks, the post-hook, optional bug-assessment hook, guidance synchronization, and live Spec Kit CLI setup were verified.
- FullMetalFile initial scan: 37 feature directories, 5 status candidates, 6 features without comparable data; feature 034 showed 28/28 tasks checked and 28/28 evidence entries passed.
- FullMetalFile focused evidence selected all five candidates and repeated the caveat that passed ledger values do not prove commands ran.
- Revalidated FullMetalFile feature 034 with a matching acceptance digest and structural ledger validation; the full .NET suite passed (108 integration and 162 unit tests), the solution build passed with no warnings/errors, and the React production build passed.
- After changing only feature 034's status to Implemented, BrownPants reported four remaining candidates and no candidate for feature 034. The remaining candidates are recorded in [fullmetal-validation.md](fullmetal-validation.md) for later review.
- BrownPants' own repository scan reports 43 status candidates and 30 features without comparable data. They remain review leads; no other feature status was changed in this work.
- Acceptance criteria digest: `e500830d2f06681a378d961498b3c7dd3602c4012587aa5b96cfcf684a515601`; ledger validation is recorded after implementation.

## Current FullMetalFile scan (2026-11-12)

A fresh Release source scan and a fresh locally packed 0.4.0 CLI scan agree: 37 feature directories, 0 status candidates, and 1 feature without comparable status/task/evidence data. The only skip diagnostic is `specs/001-api-capability-enforcement` with `UnsupportedEvidenceSchema`. Feature 034 is no longer a candidate after its status correction. The updated packed JSON and Markdown reports are in the ignored `TestResults/feature084-packed-fullmetal.*` artifacts.
