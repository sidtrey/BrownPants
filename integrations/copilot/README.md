# BrownPants Copilot chat prompt

This adapter provides a repository-shareable, manually invoked context workflow for GitHub Copilot Chat. It uses BrownPants' existing local CLI; it does not install or call an AI-specific CLI or SDK, run a service, or access the network.

## Supported hosts

- **Visual Studio 2022 17.10 or later**: Copilot Chat supports prompt files under `.github/prompts/`. Invoke `/brownpants-context` or select the prompt from the chat prompt picker.
- **VS Code Local harness**: prompt files are discovered from `.github/prompts/` and can be invoked as `/brownpants-context`.
- **VS Code Copilot Agent mode**: this harness uses agent skills and does not load `.prompt.md` files. Install the shared skill with `integrations/agent-skills/Install.ps1 -Agent copilot`; see the [agent skill guide](../agent-skills/README.md).
- **Visual Studio 2026 18.5 or later**: Copilot agent mode discovers workspace agent skills; use the shared skill installer. Earlier Visual Studio versions can use this prompt adapter.

Prompt and skill discovery, selection, and terminal execution depend on host version, settings, and organization policy. Skill discovery does not guarantee that the agent activates it. The workflow never bypasses a denied capability. If the agent cannot run terminal commands, the developer can run BrownPants from an approved local shell and share only a redacted excerpt if policy permits.

## Install

From this repository, run:

```powershell
pwsh -NoProfile -File ./integrations/copilot/Install.ps1 -ProjectRoot <target-repository>
```

The installer copies the bundled prompt to `.github/prompts/brownpants-context.prompt.md`. It creates missing directories, leaves identical installations unchanged, and refuses to replace a different file or follow a destination link outside the project. Installation is local-only. If the destination conflicts, review it manually and rerun after resolving the conflict.

The prompt expects the `brownpants` command to be available when the Copilot host is allowed to execute terminal commands. BrownPants itself targets .NET 10. See the [root quick start](../../README.md#quick-start) for building and installing the tool. The prompt does not install software when the command is missing.

For VS Code Copilot Agent mode or Visual Studio 2026, install the reusable skill instead of this prompt file:

```powershell
pwsh -NoProfile -File ./integrations/agent-skills/Install.ps1 -ProjectRoot <target-repository> -Agent copilot
```

## What it does

The prompt requests a bounded, read-only Markdown inventory, then asks Copilot to verify relevant paths against repository source, project, test, and SDD files. It distinguishes candidates from observed facts and reports evidence limits. It does not run semantic MSBuild loading, claim root cause, or modify source files during context collection.

For “what calls this method?” requests, Copilot can use BrownPants' local `chart callers` command after the user or policy permits semantic project evaluation. First obtain the exact compiler symbol with `brownpants inspect <repository> --semantic --format markdown --limit 10000`, then use `brownpants chart callers <repository> --source <relative.cs-or-vb-path> --method '<exact-symbol>' --semantic --output <relative.png>`. Semantic loading may execute imported MSBuild targets. The chart labels test paths as candidates and reports incomplete or sampled evidence; it does not infer runtime coverage.

For a method review, after permission for semantic project evaluation, run `brownpants chart pack <repository> --source <relative.cs-or-vb-path> --method '<exact-symbol>' --semantic --output TestResults/review` with a fresh output directory. Imported MSBuild targets may execute. Read `index.json` for source locations, skipped views and limits. Share `index.html` with the reviewer. Repeated call sites share an arrow in the pack. Use `chart callees` with the caller chart options for a separate outgoing view with one node per site. Distinguish compiler bindings from runtime dispatch and test candidates from executed coverage.

Choose one view with `--view callers|callees|entry|qa|factories|persistence|boundaries|retries|flow|errors`, or use the default `--view all`. Entry points come from the compiler. QA uses test paths. Focused views retain shortest connecting call paths and all matching sites within the depth and sample limits. Factory, persistence and retry matches can be name-based. UI dispatch and native imports indicate boundaries, with thread identity and native behavior unresolved. The errors view highlights explicit exception and termination exits within the full method graph. The offline index joins overlapping tiles for viewing, with an actual-size option and links to individual images and editable files.

For branch review, run `brownpants chart ownership <repository> --base main --output TestResults/branch-review` with a local base ref and a new output directory. Open `index.html` for the map and expandable path evidence, or read `index.json` for commit IDs, project candidates, CODEOWNERS lines and historical authors. The comparison covers committed changes from the merge base through HEAD. Use repeated `--changed <relative-path>` instead of `--base` for a manual review against checkout rules without Git. Keep historical authors separate from declared reviewers.

For a local mock PR, add `--compare` to `brownpants pr preview` to summarize committed paths on the checked-out source branch against the local target. Add `--checks <relative.json>` to attach observed unit, integration and hands-on results using the recorded checks format in the GitHub integration guide. Read incomplete previews even when the command returns 1. Report missing results and outstanding manual checks. Never treat a recorded claim as an executed test.

For “what does this method do?” requests, use `brownpants chart flow` with that exact symbol and source path. The local Roslyn control-flow diagram shows blocks, decisions, loops, returns, and explicit throw/rethrow paths; implicit runtime exceptions are outside its scope. The editable `.drawio` sidecar retains full operations and source locations, and large results may be tiled.

Run the repository integration checks with:

```powershell
pwsh -NoProfile -File ./tests/CopilotPromptIntegrationTests.ps1
```

These checks cover prompt guidance and installer behavior. They do not launch Visual Studio or VS Code.
