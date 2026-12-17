# BrownPants Spec Kit extension

## Build an extension-only release

From the BrownPants repository run `pwsh -NoProfile -File scripts/New-SpecKitRelease.ps1 -OutputDirectory artifacts/speckit-release`. Use a fresh destination. The builder refuses to overwrite a versioned file. The ZIP contains the manifest, installation guide, license and three commands. The CLI and restricted pilot are separate distributions.

### Community catalog preparation

Follow the [Spec Kit publishing guide](https://github.github.com/spec-kit/extensions/publishing.html). The proposed full profile is `brownpants` 0.4.0, Apache-2.0, process category, read and write. It provides three commands, ten required context hooks and one optional bug-assessment hook. Tags are brownfield, code-analysis and planning. Declare the separate BrownPants CLI dependency. The manifest requires Spec Kit 1.0.0 or higher. Integration tests use 1.2.0.

Before submission, verify public repository metadata, test on an independent project and attach the reviewed ZIP to a matching versioned GitHub release. Verify the downloaded SHA-256 against the build and test installation from the hosted asset URL. Use the official Extension Submission issue template after approval. The local release check covers archive installation over loopback. Hosted access and catalog admission require separate verification.

### Test the installation lifecycle

After building the archive, run `python tests/speckit_release_smoke.py artifacts/speckit-release/brownpants-speckit-0.4.0.zip` with Spec Kit 1.2.0 on PATH. Use only an archive you built and reviewed. The test serves that one file on a temporary loopback port. It first declines the URL installer prompt and checks that the archive was never requested. It then accepts the same local archive in a disposable project and checks all three Copilot skills and eleven hook registrations. The test removes the full profile before installing the status-only profile. It checks that only the handoff skill remains, the hooks are empty and the original core skills are unchanged.

For an existing project, preserve customizations and review `specify extension remove brownpants` before confirming. Check for leftover hooks and skills before adding a different profile. The automated removal test covers only a fresh disposable project.

### Evaluate the brownfield claim

The catalog describes [Brownfield Bootstrap](https://github.github.com/spec-kit/community/extensions/brownfield.html) for onboarding, [BrownKit](https://github.github.com/spec-kit/community/extensions/brownkit.html) for capability and risk discovery and [Time Machine](https://github.github.com/spec-kit/community/extensions/time-machine.html) for retroactive specification. These descriptions do not establish comparative performance.

Compare stock Spec Kit, BrownPants and a relevant discovery extension on the same reproducible regression in separate clean copies. Hold the revision, approved host, model, task wording, time limit and permissions constant. Alternate order across developers. Withhold the expected caller, affected test and regression check from the prompt.

Record time to the first correct source citation, supported and unsupported impact claims, regression result, missed open criteria and prohibited tool calls. Include failed and incomplete runs. Score restricted status separately on whether the reviewer finds the conflicting result without source access.

## Choose the installation scope

For aggregate-only pilots in a clean Spec Kit project, install the sibling `integrations/speckit-status` directory with `specify extension add <absolute-path-to-speckit-status> --dev`. It registers only the handoff skill and no lifecycle hooks. The full profile below also registers repository context and bug evidence. Both profiles use the same extension ID. Choose one per project. Check existing registrations separately before changing profiles. Neither profile controls the host's permissions.

## Sprint status in Copilot

**Check the CLI before a Copilot demo.** From the BrownPants source checkout in an approved PowerShell 7.4+ shell, run `pwsh -NoProfile -File ./tests/PackedSprintHandoffSmoke.ps1`. This selects the first BrownPants executable on PATH and exercises all five phases against a temporary synthetic project. It also checks failure ordering and missing-feature diagnostics. Use `-ToolPath <approved-executable>` to test a specific installation. A pass for an explicit path applies only to that binary. Confirm the host resolves the same executable. This test makes no Copilot requests.

Use the on-demand `speckit.brownpants.handoff` command for an active feature. In a Spec Kit 1.2.0 Copilot project, check for `.github/skills/speckit-brownpants-handoff/SKILL.md` after installation. Ask Copilot to use the **speckit-brownpants-handoff** skill for `review`, `refine`, `plan`, `implement` or `retro`. This adds no automatic hooks.

For a restricted terminal, run `brownpants workbench . --handoff review --counts-only` in an approved shell. If allowed, provide only aggregate lines and ask for the highest priority issue and one next check. The skill should use those lines without opening files. If aggregate sharing is prohibited, keep the result local. The CLI must support both flags. Skill installation alone cannot verify host activation or organization policy.

## Lifecycle hooks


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
