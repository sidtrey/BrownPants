[BrownPants](../README.md) / [Guides](README.md)

# Planning a change in an existing system

**Brownfield development** means changing software that already exists and is relied on. Over time, its rules spread across code, tests, project settings, stored data, and links to other systems. Some rules were never written down. A change can therefore break behavior even when the new code matches the request. **Greenfield** work starts with fewer existing behaviors and connections to preserve.

**Spec-driven development (SDD)** records the problem, intended behavior, and checks before implementation. In an existing system, a spec needs two things: where the team wants to go, and a trustworthy picture of what is already there. Repository evidence helps the team notice callers, compatibility requirements, and existing tests before it commits to a plan. That makes acceptance criteria more complete and gives implementation and QA concrete paths to check.

## How BrownPants fits into SDD

For example, someone asks: “Retry failed orders.” Before writing a spec, the team needs to learn which import path handles orders, what calls it, how retry state is stored, and which tests cover it. BrownPants helps find those existing parts so the team can turn an incomplete request into a testable change.

1. **See what is there.** `brownpants inspect <repo>` maps languages, projects, and recognized patterns without building the software.
2. **Follow the clues.** `brownpants evidence <repo> --clue "order retry"` finds related code and project details. Once a likely file is known, `brownpants impact <repo> --changed <path>` shows managed callers and clearly marks native or interop matches as candidates.
3. **Agree on the change.** The team reviews that evidence, then writes a spec with observable acceptance criteria, such as “a failed order is retried once and is not saved twice.” The evidence informs the decision; it does not decide the desired behavior.
4. **Plan and build.** Spec Kit, OpenSpec, or another SDD workflow turns the approved spec into tasks and implementation. BrownPants can refresh repository context, flag edits to hashed acceptance criteria for review, and connect tasks to recorded evidence.
5. **Check and hand off.** Run the agreed tests, review affected code, and give QA the criteria, evidence, and known analysis gaps. A finding points to code to investigate; it does not prove runtime behavior or test coverage.

BrownPants is built for existing systems: its .NET 10 host can inspect legacy .NET Framework 4.x C# and Visual Basic with Roslyn without building those projects. It also inventories C/C++, MFC, and C++/CLI markers and candidate evidence for factories, dependency injection, interop, and framework patterns. When compiler context is available, semantic mode resolves managed calls and explicit constructor use, including target-typed and generic construction. Findings state their evidence level and analysis limits.

For a C# call into an older C++/CLI library, `evidence` can follow a local `Reference`/`HintPath` or project reference to a matching wrapper declaration, then show supported qualified native calls. Try it on the source-only regression fixture:

```powershell
dotnet run --project src/BrownPants.Cli -- evidence examples/brownfield-bug-lab `
  --changed legacy/ManagedConsumer/LegacyConsumer.cs --format json --limit 1000
```

These are source/reference candidates. The scan does not build the library, resolve compiler overloads, load its DLL, or establish runtime behavior; see the [fixture notes](../examples/brownfield-bug-lab/legacy/ManagedConsumer/README.md).

In short, SDD records **what the team intends to change and how it will know the work is done**. BrownPants helps establish **what the existing system contains and what a change may affect**. It adds context to SDD tools without replacing their specs, plans, or human decisions.

New to either tool? Follow the [BrownPants + Spec Kit field guide](brownpants-speckit-field-guide.md) for a worked example, manual commands, LLM prompt, lifecycle, and file/branch guidance.

## BrownPants in a day

- **You inherit a .NET Framework 4.x service with C# and MFC mixed together.** Run `brownpants inspect .` to see project markers, source coverage, and Roslyn structure without upgrading or building the old projects. Native C++ and MFC matches are labeled as candidate evidence; BrownPants does not claim it compiled or resolved native behavior.
- **A user reports a bug but does not know where it lives.** Run `brownpants investigate . --clue "timeout" --clue "ORD-42"` to find relevant source and test paths. After identifying changed C# or VB files, `brownpants impact . --changed <path>` follows resolved callers. For MFC/C++/CLI changes, it traces supported MFC dispatch and qualified native calls as separate lexical candidates. These leads help investigation; they do not claim root cause or test coverage.
- **An agent is about to implement a bug task.** Run `brownpants evidence examples/brownfield-bug-lab/managed --clue "OrderImportWorkflow" --changed Workflows/OrderImportWorkflow.cs --semantic` to give it findings selected by a literal clue and a changed source path. The JSON explains each selection and keeps candidates separate from resolved callers. Resolved findings include one-based source columns, so separate calls on the same line keep distinct IDs and remain navigable. `--semantic` loads MSBuild projects, so use it only when those project files are trusted. The full handoff remains available without selectors.
- **A team is using Spec Kit.** BrownPants supplies bounded repository context, checks the feature's hashed acceptance criteria, and maps tasks to observable evidence. The adapter refreshes context at workflow steps; maintainers still review any proposed criteria change.
- **QA needs to know what to verify and what shipped.** The local workbench presents feature scenarios and tasks. The Azure DevOps adapter can trace related work items, PRs, builds, and releases; the local PR preview carries QA guidance and evidence gaps. A user can prepare or create a draft PR, while review and merge stay human-controlled.
- **Your company restricts AI services or command-line agents.** BrownPants' default inspection runs locally without an LLM, network calls, project builds, or source modifications. IDE and SDD adapters are optional; an organization can use local reports or approved hosts without enabling online integrations.
