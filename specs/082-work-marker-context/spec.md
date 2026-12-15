# Feature Specification: Work Marker Context

**Feature Branch**: `082-work-marker-context`

**Created**: 2026-11-06

**Status**: Implemented

**Input**: BrownPants-assisted inspection showed that TODO markers in C# comments, string literals, and code are all reported as indistinguishable candidates, making it harder to prioritize real unfinished work.

## User Scenarios & Testing

### User Story 1 - Understand where a work marker appears (Priority: P1)

As a maintainer reviewing a repository scan, I want each work marker to identify whether it appears in a C# comment, string literal, or code, so I can triage candidate markers with the right context.

**Why this priority**: Marker reports are currently useful for navigation but provide no syntax context, even where BrownPants already parses C#.

**Independent Test**: Scan a temporary repository containing TODO-family markers in C# comments, XML documentation, string literals, interpolated string text, and executable code, plus markers in a non-C# source file. Verify deterministic context labels, unchanged totals and locations, and matching JSON/Markdown samples.

**Acceptance Scenarios**:

1. **AC-001**: Given a C# source marker inside a line, block, or XML documentation comment, when scanned, then its context is reported as `Comment`.
2. **AC-002**: Given a C# source marker inside a regular, raw, or interpolated string text, when scanned, then its context is reported as `StringLiteral`; a marker inside an interpolation expression is reported as `Code`.
3. **AC-003**: Given a C# source marker outside comments and string literals, when scanned, then its context is reported as `Code`.
4. **AC-004**: Given a marker in a supported non-C# source file, when scanned, then its context is `Unclassified` rather than a guessed syntax category.
5. **AC-005**: Adding context leaves marker kinds, counts, locations, deterministic ordering, size bounds, and omission counts unchanged.

### Edge Cases

- Malformed C# still yields a parser context where available and uses `Code` when the marker is outside recognized comment or string syntax.
- A marker in interpolated string text is string context; a marker in the interpolation expression is code context.
- Markers in directives or disabled preprocessor text are classified as code unless Roslyn identifies them as comment trivia.
- A source file omitted by existing byte limits does not contribute markers or context counts.

## Requirements

### Functional Requirements

- **FR-001**: Each sampled work marker MUST include a context value: `Comment`, `StringLiteral`, `Code`, or `Unclassified`.
- **FR-002**: C# context values MUST be derived from Roslyn syntax trivia and tokens without evaluating or executing source.
- **FR-003**: Non-C# markers MUST remain detectable under existing rules and MUST use `Unclassified` until a syntax-aware classifier exists for their language.
- **FR-004**: Marker detection totals, sample limits, locations, sort order, file bounds, and source snippet privacy MUST remain unchanged.
- **FR-005**: JSON and Markdown MUST report the same context value for every sampled marker and explain that context is syntax evidence, not proof a marker is actionable.

## Success Criteria

### Measurable Outcomes

- **SC-001**: Fixture tests cover comment, XML documentation, regular/raw/interpolated string text, interpolation code, code tokens, malformed C#, and an unclassified non-C# marker.
- **SC-002**: Existing source-marker tests pass with unchanged marker totals, locations, ordering, and omission behavior.
- **SC-003**: A BrownPants scan of FullMetalFile labels its C# marker candidates by syntax context and leaves other-language candidates unclassified.
- **SC-004**: Markdown and JSON agree, and BrownPants build, full tests, Spec Kit hash, and evidence ledger checks pass.

## Assumptions

- Context helps maintainers triage candidates but does not establish that a marker describes active work.
- Roslyn parsing is bounded to files already admitted by the existing source marker byte limits.
- Other languages retain current lexical marker detection and receive no guessed syntax classification.
- Existing report consumers can accept an additive `Context` property in JSON.
