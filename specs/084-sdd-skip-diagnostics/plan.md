# Implementation Plan: Spec Kit Skip Diagnostics

**Branch**: `084-sdd-skip-diagnostics` | **Date**: 2026-11-06 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `specs/084-sdd-skip-diagnostics/spec.md`

## Summary

Add a deterministic, bounded list of skipped Spec Kit feature paths and reason codes to BrownPants inventory output. Preserve existing status candidates and aggregate counts. Keep unsupported legacy evidence formats excluded from classification while explaining why they were skipped.

## Technical Context

**Language/Version**: C# / .NET 10
**Primary Dependencies**: .NET base class library and System.Text.Json
**Storage**: N/A; read-only local repository files
**Testing**: xUnit in `tests/BrownPants.Tests`
**Target Platform**: Windows, Linux, and macOS CLI environments
**Project Type**: .NET CLI
**Performance Goals**: Keep per-artifact bounds at 1 MiB and keep skip details within the existing sample limit.
**Constraints**: Deterministic output; repository-relative paths; no source contents, network access, project evaluation, or writes to the inspected repository.
**Scale/Scope**: Existing Spec Kit feature directories recognized from `specs/<feature>/spec.md`.

## Constitution Check

- Evidence First: pass. Diagnostics explain why metadata was not classifiable and explicitly remain review leads.
- Broad, Engine-Neutral Core: pass. Existing generic Spec Kit metadata behavior remains; no BrownPants-specific runtime or network dependency is introduced.
- Deterministic and Reviewable Output: pass. Stable relative-path ordering and bounded samples are required in both formats.
- Safe Inspection by Default: pass. Existing bounded local reads are reused; no execution or writes are added.
- Specified and Verified Changes: pass. Fixture tests will cover each reason and output parity; build and full tests are required.

## Project Structure

```text
src/BrownPants.Cli/Analysis/RepositoryInventory.cs
src/BrownPants.Cli/Analysis/SddArtifactConsistencyAnalyzer.cs
src/BrownPants.Cli/Output/MarkdownReport.cs
tests/BrownPants.Tests/SddArtifactConsistencyAnalyzerTests.cs
specs/084-sdd-skip-diagnostics/
```

**Structure Decision**: Extend the existing status/evidence analysis DTO and analyzer, and render the diagnostic sample through the existing inventory JSON and Markdown paths. No new CLI command is needed.

## Design

The analyzer will assign one primary reason per skipped feature, using stable reason codes for missing task/evidence files, unreadable/oversized artifacts, missing/ambiguous/unsupported status, invalid task/evidence metadata, unsupported evidence schema, and mismatched task IDs. It will sort diagnostics with the current stable path comparer and emit at most `sampleLimit` entries, reporting the omitted count. Existing `FeaturesSkipped` continues to represent the total number of unclassified discovered feature directories.

Classification precedence is deterministic: missing task/evidence file, read failure for spec/tasks/evidence, status parse failure, task parse failure, evidence parse/schema failure, then task/evidence mismatch. A feature is classified only once. Diagnostics expose no file contents.

## Constitution Gate

No unresolved violations. Re-evaluate after implementation and inspect output for deterministic ordering, bounded paths, and evidence-limit wording.
