# Tasks: Spec Kit Skip Diagnostics

## Phase 1: Diagnostic behavior

- [X] T001 [US1] Add temporary-repository tests for each skipped-feature reason, deterministic ordering, sample omission counts, and JSON/Markdown parity in `tests/BrownPants.Tests/SddArtifactConsistencyAnalyzerTests.cs`.
- [X] T002 [US1] Add bounded skipped-feature diagnostics and stable reason classification while preserving candidate behavior in `src/BrownPants.Cli/Analysis/RepositoryInventory.cs` and `src/BrownPants.Cli/Analysis/SddArtifactConsistencyAnalyzer.cs`.
- [X] T003 [US1] Render bounded skip paths, reason codes, and omitted counts in `src/BrownPants.Cli/Output/MarkdownReport.cs` and verify JSON serialization through the analysis DTO tests.

## Phase 2: Verification and FullMetalFile feedback

- [X] T004 [US1] Run BrownPants against the current FullMetalFile repository and document actual skip diagnostics and evidence limits in `specs/084-sdd-skip-diagnostics/quickstart.md`.
- [X] T005 [US1] Run focused tests, full solution tests, build, acceptance hash verification, and ledger validation; reconcile completed tasks and evidence in this feature directory.

## Dependencies and execution order

- T001 establishes expected behavior and precedes T002 and T003.
- T002 precedes T003.
- T004 uses the completed CLI behavior from T002/T003.
- T005 is the final verification gate.

## Independent test

Run `dotnet test tests/BrownPants.Tests/BrownPants.Tests.csproj --filter FullyQualifiedName~SddArtifactConsistencyAnalyzerTests`. Fixture assertions must prove each diagnostic reason without reporting a status candidate for the skipped feature.
