# Feature Specification: Spec Kit Skip Diagnostics

**Feature Branch**: `084-sdd-skip-diagnostics`

**Created**: 2026-11-06

**Status**: Implemented

**Input**: BrownPants' FullMetalFile inventory reported six Spec Kit features as skipped without identifying which directories or artifacts caused each skip. Make those review leads actionable while retaining conservative status classification.

## User Scenarios & Testing

### User Story 1 - Locate unclassified feature metadata (Priority: P1)

As a maintainer reviewing a BrownPants Spec Kit report, I need each unclassified feature directory to include a concise reason so I can find missing or incompatible artifacts without manually comparing every feature folder.

**Why this priority**: Aggregate skip counts hide whether a feature is missing an evidence ledger, has malformed metadata, or uses an unsupported status. That slows audits of FullMetalFile and other repositories.

**Independent Test**: Scan a temporary Spec Kit repository containing features with missing task/evidence files, unsupported status values, invalid task/evidence metadata, and mismatched task IDs. Verify the JSON and Markdown reports contain stable, bounded paths and reason codes, with counts that account for all classified and omitted skips.

**Acceptance Scenarios**:

1. **AC-001**: Given a feature is skipped because an expected task or evidence artifact is absent, when the repository is inspected, then the report identifies that feature's relative path and the missing artifact category.
2. **AC-002**: Given a feature contains an unreadable, malformed, oversized, ambiguous, or unsupported status/task/evidence artifact, when the repository is inspected, then the report identifies the feature path and a stable reason code without presenting its content as valid evidence.
3. **AC-003**: Given task and evidence metadata contain different task IDs, when the repository is inspected, then the report classifies the feature as a task/evidence mismatch.
4. **AC-004**: Given the sample limit is lower than the number of skipped features, when JSON and Markdown reports are generated, then they use the same stable ordering and report emitted and omitted skip counts consistently.

## Requirements

### Functional Requirements

- **FR-001**: BrownPants MUST preserve the existing aggregate `FeaturesSkipped` count and add a bounded sample of skipped feature paths with reason codes.
- **FR-002**: Skip reasons MUST distinguish missing task metadata, missing evidence metadata, unreadable or oversized artifacts, unsupported or ambiguous status, malformed task metadata, malformed or unsupported evidence metadata, and task/evidence ID mismatch.
- **FR-003**: Skip details MUST use repository-relative paths, deterministic ordering, and the existing inventory sample limit; omitted details MUST be counted.
- **FR-004**: JSON and Markdown output MUST expose equivalent skip counts, details, and omission counts.
- **FR-005**: Skip diagnostics MUST NOT change which features qualify for `StatusBehindEvidence` or `StatusAheadOfEvidence`, accept unsupported evidence schemas as passed evidence, or claim that ledger entries prove commands ran.
- **FR-006**: Skip diagnostics MUST NOT emit artifact contents, credentials, or machine-specific absolute paths.

### Key Entities

- **Skipped feature diagnostic**: A repository-relative feature directory and stable reason code explaining why status/task/evidence consistency could not be evaluated.

## Success Criteria

### Measurable Outcomes

- **SC-001**: Fixture tests distinguish each documented skip reason and confirm that skipped features remain excluded from status candidates.
- **SC-002**: JSON and Markdown outputs report identical skip totals, bounded details, deterministic ordering, and omission counts.
- **SC-003**: A current FullMetalFile inventory names the skipped feature directories and their artifact/status reasons without exposing file contents or absolute paths.
- **SC-004**: Existing candidate behavior for supported schema-version-1 ledgers remains unchanged.

## Assumptions

- A skip reason is a diagnostic lead, not proof that an implementation is incomplete or that a feature is defective.
- The existing analyzer's supported evidence schema remains authoritative for candidate classification in this feature; compatibility support for older schemas is out of scope.
- Existing bounds for artifact reads and inventory samples continue to apply.
