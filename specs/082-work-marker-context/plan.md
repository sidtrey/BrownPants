# Implementation Plan: Work Marker Context

**Branch**: `082-work-marker-context` | **Date**: 2026-11-06 | **Spec**: [spec.md](spec.md)

## Summary

Add a syntax-derived context label to each sampled source work marker. Roslyn will classify C# markers as comments, string literals, or code. Existing lexical detection remains intact for every supported source extension; other languages are explicitly labeled `Unclassified`.

## Technical Context

- **Language/Version**: C# / .NET 10
- **Primary Dependencies**: Existing Microsoft.CodeAnalysis.CSharp dependency
- **Storage**: None
- **Testing**: xUnit repository scanner fixtures
- **Target**: Preserve default deterministic, bounded, offline inspection
- **Constraints**: No source snippets, no project evaluation, no execution, no expansion of existing byte limits

## Constitution Alignment

- **Evidence First**: Context is reported as syntax evidence and not as proof that work is active.
- **Broad, Engine-Neutral Core**: Existing marker detection continues across supported languages; only C# gains a parsed context value in this increment.
- **Deterministic and Reviewable Output**: Context labels, marker order, Markdown and JSON remain stable.
- **Safe Inspection by Default**: Roslyn parses already-read bounded text; no MSBuild loading, code execution, or network use is added.
- **Specified and Verified Changes**: Fixture tests cover contexts and output parity.

## Design

1. Extend the marker record with a stable context enum/string value while preserving existing fields and marker enumeration.
2. For `.cs` files only, parse the bounded decoded source with Roslyn once and classify each sampled marker's absolute text position using comment trivia and string tokens. Treat positions outside those spans as `Code`.
3. For other source extensions, report `Unclassified` without changing lexical matching.
4. Render context alongside kind and source location in Markdown; JSON receives the additive context field through the existing record serializer.
5. Add fixture coverage for comments, XML docs, string forms, interpolation expressions, code, malformed C#, non-C# and bounds.

## Risks

- Roslyn trivia for XML documentation and interpolated strings has nested syntax; tests must verify the marker's exact position rather than classify an entire line.
- Malformed files may have recovery syntax. The report must keep the context caveat and never call the marker actionable.
- Existing JSON consumers may compare exact record shapes; the new property is additive and should be called out in the report.

## Verification

- `dotnet build BrownPants.sln`
- `dotnet test BrownPants.sln`
- Scan FullMetalFile with BrownPants Markdown and JSON output; compare sampled markers and contexts.
- Verify the feature acceptance digest and evidence ledger.
