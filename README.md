# BrownPants

**Brownfield development for [GitHub Spec Kit](https://github.com/github/spec-kit).**

BrownPants brings the code you already have into the spec you’re about to write. Its local CLI maps projects, callers and tests. Its Spec Kit extension refreshes that evidence as your agent writes the spec, plans changes, creates tasks and checks the implementation against the original acceptance criteria.

[Install for Spec Kit](integrations/speckit/README.md#install-in-an-existing-spec-kit-project) · [Quick start](#quick-start) · [Field guide](docs/brownpants-speckit-field-guide.md) · [Flowcharts](#flowcharts-for-design-and-review) · [Guides](docs/README.md) · [Apache 2.0](LICENSE)

## What changes when Spec Kit can see your existing system?

Suppose the request is **“Retry failed order imports.”** Your team knows about the batch importer. A second importer converts rows and forwards them to the same save method. Should both retry? What happens to orders that already succeeded?

[![Two paths reach the same save method. ImportBatch calls it directly and ImportMapped calls it through SaveMapped.](docs/import-paths.svg)](docs/first-investigation.md)

Here’s how that discovery could change a Spec Kit feature in the [sample project](examples/brownfield-bug-lab/managed).

| Spec Kit step | What the team does with BrownPants evidence |
| --- | --- |
| Specify and clarify | Review [both import paths](examples/brownfield-bug-lab/managed/Workflows/OrderImportWorkflow.cs#L14-L17). Decide whether retries apply to both and how to prevent duplicate saves. |
| Plan and create tasks | Trace the [shared save overload](examples/brownfield-bug-lab/managed/Persistence/OrderRepository.cs#L13-L22). Name the affected files and add a partial-failure case for each path. |
| Implement and review | Check the original acceptance criteria, run the regression tests and record which checks passed. Flag any criterion that still lacks evidence. |

A proposed acceptance criterion might read **“If the second order fails, retry it once. The first order must appear exactly once in storage.”** Your team chooses that policy. BrownPants helps identify where to check it.

## How the extension works

The [extension](integrations/speckit/README.md) registers hooks **before nine Spec Kit commands and after implementation**. Each refresh asks the agent to inspect the current repository, verify relevant files and apply the findings to the step at hand. An optional bug hook finds source and test locations from clues in a pasted report.

The [review workbench](docs/screenshots/workbench-feature-review.png) brings stories, acceptance criteria, tasks and recorded checks together in local HTML. You can see which checks still need evidence before signing off.

## Sprint handoffs and Copilot

Run `brownpants workbench . --handoff review --counts-only` for the active Spec Kit feature. Compare checkpoints for standup, check task references during planning and flag failed verification before QA. The [restricted pilot](docs/restricted-pilot.md) includes an on-demand Copilot skill with zero automatic hooks. The [sprint guide](docs/sprint-handoffs.md) covers all five phases and measurements across 83 features.

## Quick start

**Already using Spec Kit?** [Install BrownPants in your existing project](integrations/speckit/README.md#install-in-an-existing-spec-kit-project), then use your usual Spec Kit commands. [Follow a feature from request to review](docs/brownpants-speckit-field-guide.md#a-worked-brownfield-example).

**Want to try the analysis first?** With Git and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), run the same initial inspection the extension requests. This works without an agent or a Spec Kit installation.

```sh
git clone https://github.com/sidtrey/BrownPants.git
cd BrownPants
dotnet run --project src/BrownPants.Cli -- inspect . --format markdown --limit 10
```

Look for the Spec Kit artifacts in the report. Then [trace the two import paths](#what-breaks-if-you-change-the-save-method) or [run the sample checks](docs/first-investigation.md).

## Flowcharts for design and review

Use Markdown to show a proposed workflow in a spec, or generate a graph from C# or Visual Basic to explain the current implementation. Both produce a PNG for review and an editable diagrams.net file.

[![An order enters the Valid decision. Yes leads to Accepted and no leads to On hold.](docs/flows/order-routing.png)](docs/flows/order-routing.md)

[Markdown source](docs/flows/order-routing.md) · [Full-size PNG](docs/flows/order-routing.png) · [Editable diagram](docs/flows/order-routing.drawio) · [Midnight palette](docs/themes/midnight.json)

The built-in **managed .NET flowchart engine** handles layout, connector routing, drawing and PNG encoding in C#. Rendering runs offline without a browser, Node.js, Graphviz or a chart service.

Run this from the source checkout to recreate the order chart. The [0.3.0 release](https://github.com/sidtrey/BrownPants/releases/tag/v0.3.0) predates the engine.

```sh
dotnet run --project src/BrownPants.Cli -- diagram . docs/flows/order-routing.md --direction left-to-right --theme-file docs/themes/midnight.json --output TestResults/orders.png
```

Open `TestResults/orders.png` or import `TestResults/orders.drawio` into diagrams.net. Try changing `"On hold"` in [the source](docs/flows/order-routing.md), then rerun the last command with `--overwrite`.

[Chart gallery](docs/charts.md#gallery) · [Custom themes](docs/chart-themes.md)

### From C# to a flowchart

What does a `foreach` loop look like to the compiler? Here’s the [batch save method](examples/brownfield-bug-lab/managed/Persistence/OrderRepository.cs#L13-L17) from the included sample.

```csharp
public void Save(IEnumerable<T> items)
{
    foreach (var item in items)
        _saved.Add(item);
}
```

[![Roslyn control flow for Save, with a loop back to the decision block and a separate cleanup path.](docs/flows/batch-save.png)](docs/flows/batch-save.png)

The arrow on the left loops back for the next item. The blocks on the right show compiler-generated cleanup. Open the editable diagram for source lines and block details.

[Run this example](docs/charts.md#from-c-to-a-flowchart) · [Editable diagram](docs/flows/batch-save.drawio) · [See who calls the PNG renderer](docs/flows/local-png-render-callers.md)

## What breaks if you change the save method?

The sample has two paths to the batch overload. A search for `ImportBatch` finds one. The impact report also finds `ImportMapped`, which calls `SaveMapped` before reaching the same overload. **Run impact analysis only on trusted projects.** MSBuild can execute imported targets.

```sh
dotnet run --project src/BrownPants.Cli -- impact examples/brownfield-bug-lab/managed --changed Persistence/OrderRepository.cs
```

[Follow both paths and run the regression checks →](docs/first-investigation.md)

## Try it on your repository

| Your question | Start with |
| --- | --- |
| What projects, languages and tests are here? | [Inspect a repository](docs/commands.md#repository-inspection) |
| Where does this error message come from? | [Search for clues](docs/commands.md#investigate-a-bug) |
| Who calls the code I’m changing? | [Trace change impact](docs/commands.md#change-impact) |
| How do I explain a branch or loop to QA? | [Draw a flowchart](docs/charts.md) |
| What did we agree to test, and what passed? | [Open the review workbench](docs/commands.md#review-workbench) |

**Working with older systems?** BrownPants can inspect .NET Framework projects, WinForms, MFC and C++/CLI. It labels native and interop leads separately from compiler-resolved calls. [JavaScript, TypeScript and React](docs/javascript-typescript-evidence.md) have their own syntax checks and limits.

**Working with an assistant?** See [Spec Kit](docs/brownpants-speckit-field-guide.md), [Cursor](integrations/cursor/README.md) or the [agent skills guide](integrations/agent-skills/README.md). For VS Code Copilot Agent mode and Visual Studio 2026 18.5+, use `-Agent copilot`. Use `-Agent all` to include Codex and Claude Code. Skill discovery does not guarantee activation.

## What stays local?

Default inspection and clue searches run locally without building your target project or uploading source. Semantic analysis loads projects through MSBuild. Optional TypeScript verification runs your local compiler package through Node.js. Review paths and project details before sharing reports.

[See measured results and limitations](docs/results.md) · [Build and test](docs/commands.md#development) · [Report a problem](https://github.com/sidtrey/BrownPants/issues/new)
