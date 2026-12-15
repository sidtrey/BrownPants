# Feature Specification: Spec Status Evidence Consistency

**Feature Branch**: `083-spec-status-evidence`

**Created**: 2026-11-06

**Status**: Implemented

**Input**: User objective to improve BrownPants continuously and use it with Spec Kit to find and fix FullMetalFile readiness gaps. A current FullMetalFile spec is marked Draft although all task checkboxes and acceptance-evidence ledger entries are complete and passed.

## User Scenarios & Testing

### User Story 1 - Spot mismatched feature status (Priority: P1)

As a maintainer reviewing an SDD repository, I want BrownPants to flag when a feature's declared status conflicts with its task checklist and evidence ledger, so stale completion metadata is easy to find without treating a checklist as proof that the feature works.

**Why this priority**: FullMetalFile's feature status is a primary navigation signal. A stale Draft label obscures completed work, while an Implemented label can overstate work that still has unchecked tasks or planned evidence.

**Independent Test**: Scan temporary Spec Kit repositories with Draft plus all-complete tasks and passed evidence, Implemented plus pending tasks/evidence, and aligned/incomplete evidence combinations. Verify deterministic candidate codes and identical JSON/Markdown summaries.

**Acceptance Scenarios**:

1. **AC-001**: Given a feature is marked `Draft`, all recognized task checkboxes are checked, and every listed evidence task is marked `passed`, when scanned, then BrownPants reports a `StatusBehindEvidence` candidate for that feature.
2. **AC-002**: Given a feature is marked `Implemented` and it has unchecked tasks or evidence entries marked `planned`, when scanned, then BrownPants reports a `StatusAheadOfEvidence` candidate.
3. **AC-003**: Given status and task/evidence state do not meet either contradiction rule, when scanned, then BrownPants emits no status-consistency candidate for that feature.
4. **AC-004**: Given task or evidence files are missing, malformed, oversized, or contain unknown task references, when scanned, then BrownPants does not infer a status contradiction from incomplete evidence.
5. **AC-005**: Given candidates are reported, JSON, Markdown, and focused evidence output use the same candidate code, feature path, status, task counts, and caveat that this is a consistency heuristic rather than proof that verification commands ran.

## Edge Cases

- Features without a recognized `Draft` or `Implemented` status are not classified.
- Features without any task checkboxes are not classified.
- A Draft feature with all checked tasks but a missing, malformed, incomplete, or non-passed evidence ledger is not classified as complete.
- An Implemented feature with a missing or malformed task/evidence file is not classified because the analyzer cannot establish the state.
- Duplicate task IDs or ledger task IDs make the feature evidence ambiguous and suppress a candidate.
- The analyzer reads bounded local files only; it does not execute recorded verification commands.

## Requirements

### Functional Requirements

- **FR-001**: BrownPants MUST inspect feature-local `spec.md`, `tasks.md`, and `acceptance-evidence.json` in detected Spec Kit feature directories.
- **FR-002**: BrownPants MUST report `StatusBehindEvidence` only for a Draft feature where all parsed tasks are checked and every task has one passed ledger entry.
- **FR-003**: BrownPants MUST report `StatusAheadOfEvidence` only for an Implemented feature where parsed task/evidence data explicitly shows incomplete work.
- **FR-004**: Missing, invalid, ambiguous, or over-limit inputs MUST NOT be treated as evidence of a contradiction.
- **FR-005**: Findings MUST be deterministic, bounded by the report sample limit, and additive to JSON and Markdown inventory and focused evidence reports.
- **FR-006**: Reports MUST state that evidence-ledger results are recorded claims and do not prove the referenced commands ran or that the feature is semantically complete.
- **FR-007**: The analyzer MUST NOT execute build/test commands, evaluate project files, access the network, or emit feature source contents.

## Success Criteria

### Measurable Outcomes

- **SC-001**: Fixture tests cover both mismatch directions, aligned statuses, missing/malformed/oversized files, duplicate/unknown IDs, deterministic ordering, and sample omissions.
- **SC-002**: JSON and Markdown report the same candidate code, path, declared status, and task/evidence counts.
- **SC-003**: A BrownPants scan of FullMetalFile reports feature 034 as `StatusBehindEvidence`, with 28 checked tasks and 28 passed evidence entries.
- **SC-004**: Focused evidence mode includes the finding and explicit heuristic caveat; BrownPants build, full tests, acceptance hash, and evidence-ledger checks pass.

## Assumptions

- The Spec Kit `Status` field uses `Draft`, `Implemented`, or an in-progress value; this feature makes claims only for exact `Draft` and `Implemented` values.
- A complete acceptance-evidence ledger is a recorded workflow claim, not independently verified test output.
- Only the repository's top-level `specs/<feature>/` layout is classified in this increment.
