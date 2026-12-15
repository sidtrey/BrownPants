# BrownPants

**Turn Markdown, C# and Visual Basic into flowcharts you can edit.**

BrownPants is a local code analysis CLI with a built-in **managed .NET flowchart engine**. Sketch a workflow in Markdown, trace callers with Roslyn, or see the branches inside a method. Each chart comes with a PNG for sharing and a `.drawio` file for editing in diagrams.net.

[Quick start](#quick-start) · [Chart gallery](docs/charts.md#gallery) · [Themes](docs/chart-themes.md) · [Guides](docs/README.md) · [Apache 2.0](LICENSE)

[![An order enters the Valid decision. Yes leads to Accepted and no leads to On hold.](docs/flows/order-routing.png)](docs/flows/order-routing.md)

[Markdown source](docs/flows/order-routing.md) · [Full-size PNG](docs/flows/order-routing.png) · [Editable diagram](docs/flows/order-routing.drawio) · [Midnight palette](docs/themes/midnight.json)

BrownPants handles layout, connector routing, drawing and PNG encoding in C#. Rendering runs offline without a browser, Node.js, Graphviz or a chart service.

## Quick start

Use the **source checkout** for flowcharts. The [0.3.0 release](https://github.com/sidtrey/BrownPants/releases/tag/v0.3.0) predates the engine. With Git and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), run these commands to reproduce the image above.

```sh
git clone https://github.com/sidtrey/BrownPants.git
cd BrownPants
dotnet run --project src/BrownPants.Cli -- diagram . docs/flows/order-routing.md --direction left-to-right --theme-file docs/themes/midnight.json --output TestResults/orders.png
```

Open `TestResults/orders.png` or import `TestResults/orders.drawio` into diagrams.net. Try changing `"On hold"` in [the source](docs/flows/order-routing.md), then rerun the last command with `--overwrite`.

## From C# to a flowchart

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
