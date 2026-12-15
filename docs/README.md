[BrownPants home](../README.md)

# BrownPants guides

Start with [your first flowchart](charts.md) to turn Markdown into a PNG and editable diagram, or try [your first investigation](first-investigation.md). You’ll follow a missing order from a literal search to two call paths, then run the checks yourself. Everything you need is in the sample project.

## Choose a task

| Task | Guide |
| --- | --- |
| Get oriented in an unfamiliar codebase | [CLI commands](commands.md) · [Language coverage](commands.md#repository-inspection) |
| Explore a legacy .NET, MFC or C++/CLI application | [Brownfield Bug Lab](../examples/brownfield-bug-lab/README.md) · [WinForms](../integrations/winforms/README.md) |
| Understand frontend dependencies | [JavaScript, TypeScript and React](javascript-typescript-evidence.md) |
| Draw a process or explain code to QA | [Flowcharts and call graphs](charts.md) · [Themes](chart-themes.md) · [Review scorecard](chart-review-scorecard.md) |
| Plan a change with existing code in mind | [Workflow examples](workflows.md) · [Spec Kit field guide](brownpants-speckit-field-guide.md) |
| Connect an editor, agent or delivery platform | [Integration directory](../integrations/README.md) · [Model routing](model-routing.md) |
| Evaluate BrownPants for your team | [Measured results](results.md) · [Feature review checklist](feature-review-checklist.md) |

## Install the released tool

The [0.3.0 release](https://github.com/sidtrey/BrownPants/releases/tag/v0.3.0) includes a .NET tool package. Download [BrownPants.Cli.0.3.0.nupkg](https://github.com/sidtrey/BrownPants/releases/download/v0.3.0/BrownPants.Cli.0.3.0.nupkg) into a folder called `release` in your current directory. With the .NET 10 SDK installed, run the following commands.

```sh
dotnet tool install --global --add-source ./release BrownPants.Cli --version 0.3.0
brownpants inspect .
```

Run `brownpants inspect .` from whichever project you want to explore. For restricted networks, see [using an approved NuGet mirror](commands.md#use-an-approved-nuget-mirror).

The guides describe the current source tree. To try newer features such as local diagram rendering, follow the [source quick start](../README.md#quick-start). See [release notes for 0.3.0](releases/0.3.0.md) for packaged features.

## Review a feature with your team

Run `dotnet run --project src/BrownPants.Cli -- workbench .` in the BrownPants checkout. Open the generated HTML locally to review stories, acceptance criteria, tasks and recorded checks.

[![Local workbench showing feature progress, acceptance criteria and reviewable stories](screenshots/workbench-feature-review.png)](screenshots/workbench-feature-review.png)

[Workbench options](commands.md#review-workbench) · [Build and test BrownPants](commands.md#development) · [Contribution guidelines](../AGENTS.md)
