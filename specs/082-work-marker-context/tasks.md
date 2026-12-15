# Tasks: Work Marker Context

## Phase 1: User Story 1 - Understand where a work marker appears

**Goal**: Classify bounded C# source marker samples with syntax context while preserving lexical coverage and output behavior for all other source languages.

**Independent Test**: Scanner fixtures verify context for C# comments, XML docs, strings, interpolated text/expressions, code, malformed syntax, and an unclassified non-C# source marker; JSON and Markdown agree.

- [x] T001 [US1] Extend work marker context data and C# Roslyn classification in `src/BrownPants.Cli/Analysis/WorkMarkerAnalyzer.cs` and `src/BrownPants.Cli/Analysis/RepositoryInventory.cs`.
- [x] T002 [US1] Add fixture tests for syntax contexts, unchanged bounds, and non-C# fallback in `tests/BrownPants.Tests/RepositoryScannerTests.cs`.
- [x] T003 [US1] Render the context and its evidence limit in `src/BrownPants.Cli/Output/MarkdownReport.cs`, then verify FullMetalFile Markdown and JSON reports.
- [x] T004 [US1] Run BrownPants build/tests and acceptance hash/evidence validation; record FullMetalFile findings and output parity in `specs/082-work-marker-context/quickstart.md` and `acceptance-evidence.json`.

## Dependencies

- T001 and T002 jointly implement and verify classification; T003 presents the added result; T004 verifies the integrated behavior and records live evidence.
- The feature has one independently testable story and no database, API, or project-evaluation prerequisites.
