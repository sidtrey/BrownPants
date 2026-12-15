# Research: Spec Status Evidence Consistency

## Decision

Add an offline Spec Kit metadata consistency analyzer to the existing repository inventory. Report `Draft` with fully checked tasks and a complete all-passed ledger, and `Implemented` with explicit unchecked or planned work. Emit no finding when the evidence needed for a comparison is missing or ambiguous.

## Rationale

- BrownPants already discovers `specs/` artifacts and exposes inventory to Markdown, JSON, and focused evidence output.
- FullMetalFile feature 034 currently provides a concrete mismatch: 28 of 28 tasks checked and 28 of 28 ledger entries passed while the spec says Draft.
- Existing evidence guidelines require candidate labels and prohibit claiming a command ran from a ledger value alone.
- Local bounded parsing adds no dependencies, network calls, project evaluation, or command execution.

## Alternatives Considered

- **Only report task checkbox counts**: Does not expose a status contradiction and would add noise without a triage signal.
- **Treat a passed ledger as proof that tests executed**: Rejected because the ledger is repository-authored metadata and structural validation does not execute commands.
- **Automatically rewrite spec status**: Rejected because status is maintainer-owned and may encode review/approval state that files cannot prove.
- **Require a specific external SDD engine**: Rejected; the analyzer is isolated under Spec Kit artifact detection and does not change other workflows.

## Limits

The analyzer compares metadata only. It cannot verify that a test command was actually run, that ledger criteria are semantically complete, or that an implementation meets product requirements.
