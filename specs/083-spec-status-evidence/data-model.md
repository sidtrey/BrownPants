# Data Model: Spec Status Evidence Consistency

## Candidate

- `Path`: repository-relative `specs/<feature>` directory.
- `Code`: `StatusBehindEvidence` or `StatusAheadOfEvidence`.
- `DeclaredStatus`: exact recognized status (`Draft` or `Implemented`).
- `TaskCount`: number of uniquely parsed task checkboxes.
- `CompletedTaskCount`: number of checked task checkboxes.
- `EvidenceTaskCount`: number of unique ledger entries.
- `PassedEvidenceTaskCount`: number of ledger entries marked `passed`.

## Source Inputs

- `spec.md`: one exact `**Status**: Draft|Implemented` metadata line.
- `tasks.md`: unique task IDs matching `T` plus three digits and `[ ]`, `[x]`, or `[X]` states.
- `acceptance-evidence.json`: object with `schemaVersion: 1` and a `tasks` array; each task ID must be unique and match the task checklist, and result must be `planned` or `passed`.

## Classification

- `StatusBehindEvidence`: declared Draft, every task checked, each task has exactly one passed ledger entry.
- `StatusAheadOfEvidence`: declared Implemented and at least one task unchecked or ledger result planned.
- Missing, malformed, oversized, duplicate, or mismatched task/evidence data: no candidate.
