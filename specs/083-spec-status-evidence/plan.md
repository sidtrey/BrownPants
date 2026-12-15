# Implementation Plan: Spec Status Evidence Consistency

**Branch**: `083-spec-status-evidence` | **Date**: 2026-11-06 | **Spec**: [spec.md](spec.md)

## Summary

Analyze Spec Kit feature status alongside its task checkboxes and acceptance evidence ledger. Report only strong contradictions as bounded candidates in the default inventory and focused evidence handoff, while clearly stating that ledger values are not command execution proof.

## Technical Context

- **Language/Version**: C# / .NET 10
- **Primary Dependencies**: Existing .NET base libraries and `System.Text.Json`
- **Storage**: None; bounded local file reads only
- **Testing**: xUnit temporary repository fixtures
- **Target Platform**: Cross-platform .NET CLI
- **Project Type**: Repository inspection CLI
- **Performance Goals**: One bounded pass over discovered `specs/<feature>/` metadata files
- **Constraints**: Deterministic ordering, existing `--limit` sample cap, no execution/network/project evaluation, no source content in findings
- **Scale/Scope**: First-level Spec Kit feature directories with a hard 1 MiB per metadata file read limit

## Constitution Check

- **Evidence First**: Findings are explicitly consistency candidates; the analyzer never says tests ran.
- **Broad, Engine-Neutral Core**: Detection is an optional Spec Kit adapter; the main inventory remains useful without Spec Kit.
- **Deterministic and Reviewable Output**: Use stable repository-relative paths and sort candidates before applying sample limits.
- **Safe Inspection by Default**: Read only three bounded files within discovered feature directories; never execute ledger commands or follow undiscovered paths.
- **Specified and Verified Changes**: Fixture tests cover both mismatch directions, ambiguity, malformed inputs, output parity, bounds, and FullMetalFile evidence.

## Research Decisions

See [research.md](research.md). No external research or new packages are required.

## Design

1. Add `SddArtifactConsistencyAnalyzer` to parse `specs/<feature>/spec.md`, `tasks.md`, and `acceptance-evidence.json` from the already discovered file list.
2. Accept only exact `Draft` and `Implemented` status metadata. Parse unique `T###` checkboxes and a schema-version-1 ledger with unique task IDs and allowed `planned`/`passed` results. Suppress a feature when inputs are missing, unreadable, malformed, oversized, or ambiguous.
3. Emit `StatusBehindEvidence` for Draft only when every task is checked and every parsed task has one passed ledger entry. Emit `StatusAheadOfEvidence` for Implemented when a parsed task is unchecked or an evidence entry is planned.
4. Store counts and relative feature path in `RepositoryInventory`; render the same candidate values and an explicit claim-limit in Markdown and JSON.
5. Add matching `sdd-status-consistency-candidate` entries in focused evidence reports. Candidate evidence must use aggregates only and must not contain raw file text.
6. Verify FullMetalFile's feature 034, then update its status and stale verification counts only after its full tests, client build, acceptance hash, and ledger have been checked.

## Project Structure

```text
src/BrownPants.Cli/Analysis/
├── RepositoryInventory.cs
├── RepositoryScanner.cs
└── SddArtifactConsistencyAnalyzer.cs
src/BrownPants.Cli/Output/MarkdownReport.cs
src/BrownPants.Cli/Analysis/EvidenceReport.cs
tests/BrownPants.Tests/RepositoryScannerTests.cs
specs/083-spec-status-evidence/
```

**Structure Decision**: Keep Spec Kit metadata parsing in an isolated analyzer beside the existing `SddWorkflowAnalyzer`; expose results through the repository inventory used by both Markdown and JSON.

## Risks and Mitigations

- Completion metadata can be wrong even when internally consistent. Label results candidates and say ledgers do not prove command execution.
- Partial ledgers can appear complete when only a subset is represented. Require a one-to-one task/ledger task ID match before reporting either mismatch.
- Repository files can be oversized or malformed. Apply a fixed read bound and suppress classification rather than guessing.

## Validation

- Focused `SddArtifactConsistencyAnalyzerTests` and scanner/report/evidence tests
- `dotnet build BrownPants.sln --no-restore`
- `dotnet test BrownPants.sln --no-restore`
- Inspect FullMetalFile with BrownPants and confirm feature 034 candidate details
- Verify feature 034 acceptance hash/ledger, then correct its status and verification record
- Validate feature 083 acceptance hash and evidence ledger
