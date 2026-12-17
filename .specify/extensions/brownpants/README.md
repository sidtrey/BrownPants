# BrownPants Spec Kit extension

## Choose the installation scope

For aggregate-only pilots in a clean Spec Kit project, install the sibling `integrations/speckit-status` directory with `specify extension add <absolute-path-to-speckit-status> --dev`. It registers only the handoff skill and no lifecycle hooks. The full profile below also registers repository context and bug evidence. Both profiles use the same extension ID. Choose one per project. Check existing registrations separately before changing profiles. Neither profile controls the host's permissions.

## Sprint status in Copilot

**Check the CLI before a Copilot demo.** From the BrownPants source checkout in an approved PowerShell 7.4+ shell, run `pwsh -NoProfile -File ./tests/PackedSprintHandoffSmoke.ps1`. This selects the first BrownPants executable on PATH and exercises all five phases against a temporary synthetic project. It also checks failure ordering and missing-feature diagnostics. Use `-ToolPath <approved-executable>` to test a specific installation. A pass for an explicit path applies only to that binary. Confirm the host resolves the same executable. This test makes no Copilot requests.

Use the on-demand `speckit.brownpants.handoff` command for an active feature. In a Spec Kit 1.2.0 Copilot project, check for `.github/skills/speckit-brownpants-handoff/SKILL.md` after installation. Ask Copilot to use the **speckit-brownpants-handoff** skill for `review`, `refine`, `plan`, `implement` or `retro`. This adds no automatic hooks.

For a restricted terminal, run `brownpants workbench . --handoff review --counts-only` in an approved shell. If allowed, provide only aggregate lines and ask for the highest priority issue and one next check. The skill should use those lines without opening files. If aggregate sharing is prohibited, keep the result local. The CLI must support both flags. Skill installation alone cannot verify host activation or organization policy.

## Lifecycle hooks


This extension adds `speckit.brownpants.context` and runs it automatically before Spec Kit's constitution, specify, clarify, plan, checklist, tasks, analyze, implement, and task-to-issues commands, and after implementation for completion review. It uses BrownPants' deterministic report as a starting map, then instructs the agent to verify claims against source files and test results.

## Build the manifest

Spec Kit requires the extension repository URL and license identifier in `extension.yml`. Generate that file from the checked-in template:

```powershell
.\integrations\speckit\BuildExtension.ps1 -RepositoryUrl <https-url> -License <identifier>
```

Pack and install BrownPants in the target repository. A local tool path works with the context command’s `.tools` fallback:

```powershell
dotnet pack src/BrownPants.Cli -c Release -o ./artifacts
dotnet tool install --tool-path ./.tools --add-source ./artifacts BrownPants.Cli --version 0.1.0
```

Initialize the project with Spec Kit, then install this local extension:

```powershell
specify init --here --integration <agent>
specify extension add .\integrations\speckit --dev
specify extension list
```

For Codex CLI, use `specify init --here --integration codex --integration-options="--skills"`. Spec Kit 1.0+ installs command skills in `.agents/skills`; the BrownPants extension refreshes context before nine lifecycle commands.

The active agent must be restarted or refreshed if its command list does not update. The `--semantic` scan is not automatic because MSBuild project evaluation may execute imported targets.
