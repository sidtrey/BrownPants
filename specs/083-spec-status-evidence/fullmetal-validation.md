# FullMetalFile Feature Status Review

**Reviewed**: 2026-11-06

BrownPants scanned the FullMetalFile checkout before and after the feature 034 metadata correction.

## Before correction

- 37 Spec Kit feature directories were found; 6 lacked comparable status/task/evidence data.
- Five features were reported as `StatusBehindEvidence` candidates.
- `specs/034-persistent-template-studio` was `Draft`, with 28/28 task checkboxes checked and 28/28 acceptance-evidence entries marked passed.
- Focused JSON evidence included the candidate and stated that recorded ledger results do not prove commands ran.

## Independent verification of feature 034

- Acceptance hash verified: `f9d0e1e5dcf15611d138b68ca608fcae466024a2fd43d7fa8ada58dfd74445a6`.
- Evidence ledger structurally verified: 28 tasks and 15 criteria. Structural validation does not execute commands.
- `dotnet test FullMetalFile.sln --no-restore`: passed, 108 integration tests and 162 unit tests, 0 failed and 0 skipped.
- `dotnet build FullMetalFile.sln --no-restore`: passed, 0 warnings and 0 errors.
- `npm run build` in `FullMetalFile.Client`: passed TypeScript compilation and Vite production build.
- BrownPants TypeScript parser mode: 22 JavaScript/TypeScript files verified, 0 parser diagnostics, 12 syntax heuristic candidates.

After reviewing the spec, task list, ledger, source, and fresh verification output, feature 034's declared status was changed to `Implemented`. The acceptance criteria were not changed.

## After correction

- BrownPants found 37 feature directories and retained 6 without comparable data.
- Four `StatusBehindEvidence` candidates remain: features 008, 014, 015, and 016.
- Feature 034 no longer appears as a status consistency candidate.

The remaining four are review leads. This report does not promote or alter their status.

## Current refresh (2026-11-12)

The source CLI and a fresh local 0.4.0 package were both run against the current FullMetalFile checkout. Each reported 37 feature directories, no supported status-consistency candidates, and one skipped feature diagnostic: `specs/001-api-capability-enforcement` / `UnsupportedEvidenceSchema`. The four historical candidates above no longer appear after later metadata reconciliation. The current packed report is retained under the ignored `TestResults/feature084-packed-fullmetal.json` and `.md` files; these reports are local evidence and include the scan root.
