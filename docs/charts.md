[BrownPants](../README.md) / [Guides](README.md)

# Flowcharts and call graphs

[Markdown to PNG](#render-your-first-diagram) · [C# to flowchart](#from-c-to-a-flowchart) · [Gallery](#gallery) · [Themes](chart-themes.md)

## Render your first diagram

Copy this block into a Markdown file or use [the included example](flows/order-routing.md). You specify the steps and connections. BrownPants positions the shapes and routes the arrows.

````markdown
```brownpants-flow
flowchart order-routing
node queue start "New order"
node check decision "Valid?"
node done end "Accepted"
node hold end "On hold"
edge queue -> check
edge check -> done label "yes"
edge check -> hold label "no"
```
````

From the [source checkout](../README.md#quick-start), run the following command.

```sh
dotnet run --project src/BrownPants.Cli -- diagram . docs/flows/order-routing.md --direction left-to-right --theme-file docs/themes/midnight.json --output TestResults/orders.png
```

[![Order validation in the Midnight palette](flows/order-routing.png)](flows/order-routing.png)

Open [the editable diagram](flows/order-routing.drawio) in diagrams.net to change labels or move shapes. To compare palettes, replace `--theme-file docs/themes/midnight.json` with `--theme blue-water` and choose a new output name.

## From C# to a flowchart

This example uses Roslyn to read the [batch save method](../examples/brownfield-bug-lab/managed/Persistence/OrderRepository.cs#L13-L17). Only load trusted projects. MSBuild evaluation can execute imported targets.

```powershell
dotnet run --project src/BrownPants.Cli -- chart flow examples/brownfield-bug-lab/managed `
  --source Persistence/OrderRepository.cs `
  --method 'global::LegacyOrderDesk.Persistence.OrderRepository<T>.Save(global::System.Collections.Generic.IEnumerable<T>)' `
  --semantic --output TestResults/batch-save.png --theme blue-water
```

[![Batch save control flow with a loop and a separate finally region](flows/batch-save.png)](flows/batch-save.png)

Follow the left-hand loop from B2 to B3 and back. The right-hand blocks represent cleanup of the enumerator. Roslyn models this region separately. The graph describes compiler control flow and cannot tell you how many orders were processed.

The command writes both files under `examples/brownfield-bug-lab/managed/TestResults/`. Open [the editable graph](flows/batch-save.drawio) to inspect the block details. For other methods, copy the exact symbol from `inspect --semantic`.

## Write a chart

`diagram` turns a repository-local description into a deterministic PNG and matching editable diagrams.net XML sidecar. Rendering is local, works without Mermaid or a hosted chart service, and makes no network requests. The `software` symbol profile distinguishes starts, work steps, decisions, input/output, and endings. Choose a top-down or left-to-right layout; paths, branches, loops, and separately labeled parallel connections are retained. Named or custom themes carry the same colors through PNGs, tiles, and editable XML without changing graph layout. See the [theme guide](chart-themes.md) and runnable [Blue Water palette](themes/blue-water.json). BrownPants prints a short plain-English explanation and states what the source does and does not prove.

````markdown
```brownpants-flow
flowchart brownfield-review
node start start "Legacy code"
node inspect process "Inspect"
node impact process "Trace impacts"
node criteria process "Set criteria"
node verify process "Verify"
node review end "Review"
edge start -> inspect
edge inspect -> impact
edge impact -> criteria
edge criteria -> verify
edge verify -> review
```
````

```powershell
dotnet run --project src/BrownPants.Cli -- diagram . docs/flows/access-review.md --output docs/flows/access-review.png
dotnet run --project src/BrownPants.Cli -- diagram . docs/flows/access-review.md --output docs/flows/access-review-wide.png --direction left-to-right
dotnet run --project src/BrownPants.Cli -- diagram . docs/flows/team-ownership.md --output docs/flows/team-ownership.png
dotnet run --project src/BrownPants.Cli -- diagram . docs/flows/bug-investigation-brainstorm.md --output docs/flows/bug-investigation-brainstorm.png
dotnet run --project src/BrownPants.Cli -- diagram . docs/flows/roslyn-call-resolution.md --output docs/flows/roslyn-call-resolution.png
dotnet run --project src/BrownPants.Cli -- diagram . docs/flows/access-review.drawio --input-format drawio --output TestResults/imported-access-review.png
dotnet run --project src/BrownPants.Cli -- diagram . docs/flows/access-review.md --output TestResults/access-review-blue.png --theme blue-water
dotnet run --project src/BrownPants.Cli -- diagram . docs/flows/access-review.md --output TestResults/access-review-custom.png --theme-file docs/themes/blue-water.json
```

Use `brownpants-flow` for a process map, `brownpants-org` for a one-manager-per-person hierarchy, or `brownpants-brainstorm` for a nested idea map. For example, an org chart starts with `organization support`, declares people with `person id "Role name"`, and connects them with `reports lead -> teammate`. A brainstorm starts with `brainstorm bug-review`, declares `idea id "Question or idea"`, then connects topics with `branch parent -> child`. Tree inputs with cycles, disconnected nodes, or multiple parents are rejected so BrownPants never guesses ownership or idea structure.

Keep visible node and edge labels short enough to scan. BrownPants wraps labels within reserved bounds, increases chart spacing for long edge labels, and rejects a label that cannot fit cleanly. Move longer explanations into optional `details "..."` text on a node or labeled edge; details stay in the editable XML tooltip and do not enlarge the PNG. Visible labels allow up to 80 characters; details allow up to 1,000. For example: `node store process "Save order" details "Write the mapped order and audit record through the legacy repository."`

Review every chart against four standards: **simple** (purpose and main flow are clear), **elegant** (consistent hierarchy, spacing, and restrained decoration), **usable** (labels and relationships are legible at the stated viewing scale), and **useful** (it answers the team's question and shows evidence gaps).

To review the chart examples with a team, use the [chart usability scorecard](chart-review-scorecard.md). It records independent feedback at the documented viewing scale and states the acceptance thresholds; do not substitute implementer or AI scores for stakeholder review.

The example below shows a real review path, including validation, account and risk decisions, a denial-and-retry loop, and an audit record. Its companion [editable XML](flows/access-review.drawio) is saved beside the image.

Here is the rendered chart generated from the example above with BrownPants' local renderer:

![Access request flow showing validation, account and risk decisions, approval, evidence logging, and retry paths](flows/access-review.png)

The [source Markdown](flows/access-review.md) is checked in alongside the PNG. It shows a realistic review path, including a rejected request, a new account, a security review, and a correction loop. Regenerate it with the first command above; no remote renderer is involved.

The larger [release pipeline source](flows/tiled-release-pipeline.md) renders to four ordered 1800-pixel tiles with 128-pixel overlaps. The [tile manifest](flows/tiled-release-pipeline/tiled-release-pipeline.tiles.json) records their order and bounds; open [tile 1](flows/tiled-release-pipeline/tiled-release-pipeline-x0000000-y0000000.png), [tile 2](flows/tiled-release-pipeline/tiled-release-pipeline-x0000000-y0001672.png), [tile 3](flows/tiled-release-pipeline/tiled-release-pipeline-x0000000-y0003344.png), and [tile 4](flows/tiled-release-pipeline/tiled-release-pipeline-x0000000-y0005016.png) in order. The router now checks short forward and return paths against the complete set of connectors; this example has no unrelated connector crossings, and all declared connections are preserved.

Regenerate the compact image with `dotnet run --project src/BrownPants.Cli -- diagram . docs/flows/compact-release-check.md --output docs/flows/compact-release-check.png`. Regenerate the tiled bundle with `dotnet run --project src/BrownPants.Cli -- diagram . docs/flows/tiled-release-pipeline.md --output docs/flows/tiled-release-pipeline.png --tile-size 1800 --overlap 128 --overwrite`.

BrownPants can also import a supported diagrams.net `.drawio` file with `--input-format drawio`, then render a local PNG and editable XML sidecar. The current compatibility profile covers one page, the default layer, standard process/decision/terminal/input-output/cloud shapes, bounded styles, labels/tooltips, integer node geometry, and edge waypoints. It rejects multiple pages, custom shapes, HTML labels, external resources, nested layers, and other unmodeled XML instead of silently dropping it. This is a tested interoperability profile, not a claim of full diagrams.net compatibility; see the [format contract](../specs/068-polished-local-flowcharts/contracts/diagram-cli.md) and [synthetic corpus](../tests/BrownPants.Tests/Fixtures/DrawioCompatibility/README.md).

## Gallery

### What calls the renderer?

[![Roslyn callers of the BrownPants PNG renderer](flows/local-png-render-callers.png)](flows/local-png-render-callers.png)

[Reproduce the caller chart](flows/local-png-render-callers.md) · [Editable diagram](flows/local-png-render-callers.drawio)

### How does a failed test get back to review?

[![Release check with a retry loop](flows/compact-release-check.png)](flows/compact-release-check.png)

[Markdown](flows/compact-release-check.md) · [Editable diagram](flows/compact-release-check.drawio)

| Request | Example | What the chart clarifies |
|---|---|---|
| “Who owns each group?” | [Team org chart](flows/team-ownership.png) · [source](flows/team-ownership.md) | Reporting paths from product owner to QA and development teams. |
| “How should we investigate this bug?” | [Brainstorm map](flows/bug-investigation-brainstorm.png) · [source](flows/bug-investigation-brainstorm.md) | Reproduction, call tracing, test impact, acceptance checks, and QA handoff. |
| “How does Roslyn decide where a C# call goes?” | [Call-resolution flow](flows/roslyn-call-resolution.png) · [source](flows/roslyn-call-resolution.md) | The current semantic-analysis path, from project compilation to resolved or explicitly unresolved call evidence. |
| “What calls our PNG renderer?” | [BrownPants caller chart](flows/local-png-render-callers.png) · [editable source and rerun command](flows/local-png-render-callers.md) | Five direct callers, including three test-path candidates; the chart states its depth and unresolved delegate targets. |
| “How does BrownPants keep an output path inside the repository?” | [BrownPants method behavior chart](flows/brownpants-path-safety.png) · [editable XML and rerun command](flows/brownpants-path-safety.md) | Roslyn's C# control-flow blocks show path validation, platform-specific comparison, return, and explicit error paths. |

## Trace callers

Use semantic analysis only on trusted projects. MSBuild can execute imported targets during project evaluation. To chart callers for one exact C# or Visual Basic method, use `brownpants inspect <repository> --semantic --format markdown --limit 10000` to find its fully qualified symbol, then run `brownpants chart callers <repository> --source <relative.cs-or-vb-path> --method '<exact-symbol>' --semantic --output TestResults/callers.png --depth 8 --limit 1000`. This writes a local PNG and editable `.drawio` sidecar, labels test-path nodes as candidates, and shows when project loading or graph sampling left gaps. `--semantic` evaluates projects; imported MSBuild targets may execute.

## Trace control flow in a method

To answer **“what does this method do?”**, use `brownpants chart flow` with the same exact C# or Visual Basic method symbol:

```powershell
brownpants chart flow <repository> --source <relative.cs-or-vb-path> --method '<exact-symbol>' --semantic --output TestResults/method-flow.png
```

BrownPants lays out Roslyn's compiler control-flow blocks, decision conditions, loop cycles, returns, and explicit throw/rethrow paths, with source lines and full block details in the editable XML. Implicit runtime exceptions are not represented by Roslyn's method CFG and are not claimed by the chart. Complex methods may need multiple tiles; use the manifest to follow them in order.

When a source parser cannot establish a diagram (for example, for an unsupported language or an unresolved workflow), an agent can still create a `brownpants-flow` chart from evidence already available to it. It should label that chart as agent-assembled, keep claims tied to cited source/data, and never present its edges as Roslyn-resolved. The local `diagram` command validates and renders the supplied nodes and connections without parsing the source language.

Every PNG has a same-name `.drawio` sidecar. A tiled bundle also has one `<name>.drawio` master with the complete chart; each tile sidecar contains only the nodes in that viewport, edges whose route or label touches it, and any off-page endpoint cells needed to keep those edges editable. The tile XML uses coordinates relative to its own image, so it can be opened independently while the master preserves the whole chart. The manifest records the master path, each tile image and sidecar, stable order, bounds, and overlap. BrownPants stages and commits the bundle together; `--overwrite` removes obsolete manifest-listed tiles while preserving unrelated files. There is no tile-count ceiling. Single images use at most 90% of .NET's maximum RGB raster-array capacity, with incremental scanline encoding; PNG dimensions stay 10% below the format's 2³¹−1 pixel-side maximum. Larger charts tile automatically at 4,000 pixels; `--tile-size` and `--overlap` choose other dimensions. Inputs support up to 1,000,000 nodes and 1,000,000 connections; source files may be up to 128 MiB; individual tiles are at most 4,000 pixels per side. Caller charts trace compiler-resolved C# and Visual Basic callers, with explicit depth/sample limits and candidate-only test paths. Diagrams.net import and export support is limited to the documented, tested compatibility profile.

The renderer uses an embedded public-domain-derived 8×8 bitmap glyph table for printable ASCII; it loads no font files or font service. Other Unicode characters render as `?` in PNG; the editable `.drawio` sidecar preserves the original text exactly. Layout, drawing, PNG encoding, and XML writing are BrownPants-authored managed .NET code, with no charting toolkit or platform drawing API.
