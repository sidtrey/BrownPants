# BrownPants

**Find what calls your code and which tests to check before you change it.**

BrownPants is a local CLI for exploring unfamiliar codebases. Trace C# and Visual Basic calls with Roslyn, investigate bug reports across a repository, and turn findings into Markdown, JSON or a local HTML review. No AI account required.

[Quick start](#quick-start) · [Guides](docs/README.md) · [Chart gallery](docs/charts.md#gallery) · [Latest release](https://github.com/sidtrey/BrownPants/releases/latest) · [Apache 2.0](LICENSE)

## What breaks if you change one save method?

A batch import drops an order. You find `ImportBatch` and its test. Is that the only path you need to check?

[![ImportBatch calls Save directly. ImportMapped goes through SaveMapped to the same overload. The two test calls are in Program.cs at lines 16 and 23.](docs/import-paths.svg)](docs/first-investigation.md)

The [sample project](examples/brownfield-bug-lab/managed) has **two paths to the same overload**. The mapped import converts each row before saving it. A search for `ImportBatch` misses that path. BrownPants follows the calls back to [both checks](examples/brownfield-bug-lab/managed/tests/Program.cs#L15-L25).

## Quick start

With Git and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), try the included example. The first run restores dependencies.

```sh
git clone https://github.com/sidtrey/BrownPants.git
cd BrownPants
dotnet run --project src/BrownPants.Cli -- investigate examples/brownfield-bug-lab/managed --clue ImportBatch
```

The search gives you two places to start.

```text
tests/Program.cs:16                  test-path candidate
Workflows/OrderImportWorkflow.cs:14
```

Now trace callers of the repository file. **Use impact analysis only on trusted projects.** MSBuild can execute imported targets while loading a project.

```sh
dotnet run --project src/BrownPants.Cli -- impact examples/brownfield-bug-lab/managed --changed Persistence/OrderRepository.cs
```

Look for `SaveMapped` in the report. [Walk through the results and run both checks →](docs/first-investigation.md)

Prefer a packaged tool? [Install the latest published version](docs/README.md#install-the-released-tool). The examples above use the source on `main`.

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
