# BrownPants Spec Kit extension

This extension adds `speckit.brownpants.context` and runs it automatically before Spec Kit's constitution, specify, clarify, plan, checklist, tasks, analyze, implement, and task-to-issues commands, and after implementation. It also provides the optional `speckit.brownpants.bug-evidence` hook for Spec Kit's bundled `bug` extension. When accepted, that hook searches safe clues already pasted into the report and saves bounded navigation leads beside the assessment. It never fetches URLs, includes source snippets, or asserts root cause; the official assess/fix/test commands remain unchanged. The post-hook refresh supports completion review against the active task list and current repository; it does not replace build or test validation. The context uses BrownPants' deterministic, cross-ecosystem inventory as a starting map, distinguishes inventory-only languages from Roslyn and lexical analysis, then instructs the agent to verify claims against source files.

For an example-driven end-to-end walkthrough, see the [BrownPants + Spec Kit field guide](../../docs/brownpants-speckit-field-guide.md).

When requested, the context command can map instruction files with `brownpants instructions` and guide creation of a cited response frame with `brownpants frame create`; `brownpants frame validate` checks source freshness. The frame preserves links to canonical details and carries host-loading caveats. It does not replace Spec Kit's constitution/spec workflow or automatically change agent host configuration.

## Install in an existing Spec Kit project

You need the .NET 10 SDK, PowerShell and the Spec Kit CLI. Start in a BrownPants source checkout. The [extension manifest](extension.yml) is already included.

```powershell
$brownpantsRoot = (Get-Location).Path
dotnet pack src/BrownPants.Cli -c Release -o ./artifacts
```

In the same shell, enter the root of your existing Spec Kit project when prompted. If you already have a current global `brownpants` command, skip the local tool installation.

```powershell
Set-Location -LiteralPath (Read-Host "Path to your Spec Kit project")
dotnet tool install --tool-path ./.tools --add-source "$brownpantsRoot/artifacts" BrownPants.Cli --version 0.4.0
specify extension add "$brownpantsRoot/integrations/speckit" --dev
specify extension list
```

Look for `brownpants` in the extension list. Refresh your agent and use your normal Spec Kit specify command. For a first check, ask which existing behavior and test files informed the proposed acceptance criteria. The [worked example](../../docs/brownpants-speckit-field-guide.md#a-worked-brownfield-example) shows how to follow the cited paths.

For implementation review, the extension guidance references the [acceptance criteria hash script](../../scripts/acceptance-criteria-hash.ps1) and [evidence validator](../../scripts/check-acceptance-evidence.ps1). The extension installer does not copy these repository scripts into your project. Review them before adopting those checks.

## Build a manifest for a fork

Spec Kit requires the extension repository URL and license identifier in `extension.yml`. Generate that file from the checked-in template:

```powershell
.\integrations\speckit\BuildExtension.ps1 -RepositoryUrl <https-url> -License <identifier>
```

## Initialize a new Spec Kit project

If the target project does not use Spec Kit yet, initialize it from its root before following the installation steps above.

```powershell
specify init --here --integration <agent>
```

For Codex CLI, use `specify init --here --integration codex --integration-options="--skills"`. Spec Kit 1.0+ installs command skills in `.agents/skills`; the BrownPants extension refreshes context before nine core lifecycle commands and after implementation. The optional bug-assessment hook requires the bundled `bug` extension's `before_bug_assess` dispatch; the live integration test verifies it with Spec Kit CLI 1.2.0. It uses the global `brownpants` command or repo-local `.tools` shim documented in each command.

The active agent must be restarted or refreshed if its command list does not update. The `--semantic` scan is not automatic because MSBuild project evaluation may execute imported targets.

Run the hook and guidance checks from the BrownPants repository with `pwsh -NoProfile -File tests/SpeckitExtensionTests.ps1`. When the Spec Kit `specify` CLI is installed, this initializes Codex skills in a unique temporary project, installs the bundled bug extension and BrownPants, and checks the generated skills, extension files, and all hook registrations. The live check does not require Codex itself. Without `specify`, only the live check is skipped. CI installs Spec Kit CLI 1.2.0 and runs the live check on Windows, Linux, and macOS.
