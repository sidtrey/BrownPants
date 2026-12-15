# Tasks: Spec Status Evidence Consistency

## Phase 1: User Story 1 - Spot mismatched feature status

**Goal**: Detect strong contradictions between Spec Kit feature status, task checkboxes, and acceptance-evidence records without asserting that verification commands ran.

**Independent Test**: Temporary repository fixtures cover both mismatch directions, aligned/missing/invalid states, deterministic bounded results, JSON/Markdown parity, and focused evidence output.

- [x] T001 [US1] Add analyzer fixtures for Draft/all-passed, Implemented/pending, aligned states, malformed/ambiguous files, size bounds, deterministic order, omission counts, and output parity in `tests/BrownPants.Tests/SddArtifactConsistencyAnalyzerTests.cs`.
- [x] T002 [US1] Implement bounded Spec Kit status/task/ledger parsing and mismatch classification in `src/BrownPants.Cli/Analysis/SddArtifactConsistencyAnalyzer.cs` and its result models in `RepositoryInventory.cs`.
- [x] T003 [US1] Run the analyzer over discovered files and expose its result through `RepositoryScanner.cs` in Markdown and JSON inventory.
- [x] T004 [US1] Render candidate caveats in `MarkdownReport.cs` and add matching focused evidence findings in `EvidenceReport.cs`.
- [x] T005 [US1] Scan FullMetalFile with BrownPants, confirm feature 034's actual task/ledger evidence, and correct its stale Draft status and verification summary only after its recorded tests/build and acceptance evidence are rechecked.
- [x] T006 [US1] Run BrownPants build/full tests, acceptance hash and evidence checks; record FullMetalFile scan details and candidate limitations in this feature's quickstart and evidence ledger.

## Dependencies

- T001 specifies parser behavior before implementation.
- T002 supplies classifications for T003 and T004.
- T005 depends on usable report output and independent source/evidence review.
- T006 verifies the complete behavior and validates both repositories' evidence records.

## Implementation Strategy

Implement one Spec Kit adapter increment in the existing inventory. Preserve safe default scanning, then prove the new report with FullMetalFile feature 034 and fix its stale metadata only after checking the current authoritative gates.
