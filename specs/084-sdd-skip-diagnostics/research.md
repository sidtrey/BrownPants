# Research: Spec Kit Skip Diagnostics

## Decision: Keep candidate classification conservative

The analyzer will continue to classify only its current supported status values and evidence schema. Unsupported status values and legacy evidence shapes will produce skip diagnostics, not status candidates.

**Rationale**: A skip is not proof of incomplete implementation. Parsing unfamiliar schemas as passed evidence could create false status claims.

**Alternatives considered**: Expand the analyzer to accept older evidence-ledger fields. Rejected for this feature because the compatibility rules are not specified and would change what qualifies as evidence.

## Decision: Add structured reasons to the existing analysis result

The existing `FeaturesSkipped` aggregate remains. A sorted, sample-limited list of `(Path, Code)` diagnostics and an omitted count will make the aggregate actionable in JSON and Markdown.

**Rationale**: This preserves existing consumers and follows the existing bounded-candidate output pattern.

**Alternatives considered**: Emit only a new total per reason. Rejected because totals would still require manually finding each affected feature directory.

## Decision: Report artifact-size and read failures separately

Bounded reads will return a local outcome that distinguishes an oversized file from an unreadable/missing-at-read-time file, without including exception text or file content.

**Rationale**: Stable reason codes are useful to tools and avoid machine-specific error messages.

**Alternatives considered**: Expose OS exception messages. Rejected because they are unstable and can leak machine-specific paths.
