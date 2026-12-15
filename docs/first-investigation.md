[BrownPants](../README.md) / [Guides](README.md)

# Follow a missing order through two import paths

Imagine a customer reports that a batch saved one order out of two. You’re considering a change to the save method. Which other imports should you test?

The [Bug Lab](../examples/brownfield-bug-lab/README.md) contains the corrected code. This walkthrough uses it to choose regression checks. Run the commands from the root of the [source checkout](../README.md#quick-start).

## 1. Find a starting point

```sh
dotnet run --project src/BrownPants.Cli -- investigate examples/brownfield-bug-lab/managed --clue ImportBatch
```

The literal search finds [the workflow](../examples/brownfield-bug-lab/managed/Workflows/OrderImportWorkflow.cs#L14) and [a check](../examples/brownfield-bug-lab/managed/tests/Program.cs#L16). Open the workflow and follow `_repository.Save(items)`. The repository has [two overloads](../examples/brownfield-bug-lab/managed/Persistence/OrderRepository.cs#L11-L18). One accepts a single order and the other accepts a sequence.

## 2. Trace the batch overload

Impact analysis loads projects through MSBuild, which can execute imported targets. Run it only on trusted projects. This example selects the managed project so the legacy projects stay outside the analysis.

```sh
dotnet run --project src/BrownPants.Cli -- impact examples/brownfield-bug-lab/managed --changed Persistence/OrderRepository.cs
```

The report starts from **every supported member in the file**. Find the entries for `Save(IEnumerable<T>)`. The diagram summarizes the relevant calls with shortened method names.

![Direct and mapped import paths to the batch overload](import-paths.svg)

| Call site | What to check |
| --- | --- |
| [ImportBatch](../examples/brownfield-bug-lab/managed/Workflows/OrderImportWorkflow.cs#L14) | Both orders in the batch should be saved. |
| [ImportMapped](../examples/brownfield-bug-lab/managed/Workflows/OrderImportWorkflow.cs#L16-L17) | Each input row should survive conversion. [SaveMapped](../examples/brownfield-bug-lab/managed/Persistence/OrderRepository.cs#L19-L22) forwards the converted sequence to the same batch overload. |
| [ImportOne](../examples/brownfield-bug-lab/managed/Workflows/OrderImportWorkflow.cs#L12) | This calls the separate single-item overload. Keep its check as a control. |

If a project fails to load, review the report’s diagnostics before relying on missing callers. A resolved call tells you what the compiler could bind. It cannot tell you which path a customer actually took.

## 3. Run the checks

```sh
dotnet run --project examples/brownfield-bug-lab/managed/tests/LegacyOrderDesk.Checks.csproj -c Release
```

The checked-in example prints `LegacyOrderDesk checks passed.` Open [the assertions](../examples/brownfield-bug-lab/managed/tests/Program.cs#L10-L25) to see why the batch check expects three orders. The first order was already in the repository. The mapped check uses a fresh repository and expects two.

## Take it to your own project

Replace the sample path with your project root and the clue with a short error phrase. Once you identify a file, pass its path relative to that root to `impact --changed`. Include the call sites, the checks you ran and any unresolved projects in your review.

[CLI reference](commands.md) · [More examples](workflows.md) · [How the sample was evaluated](results.md)
