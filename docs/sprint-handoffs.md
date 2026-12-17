# Sprint handoffs for Spec Kit

**Prepare a [restricted Copilot pilot](restricted-pilot.md).** After packing the CLI into `artifacts`, build a transfer ZIP with the CLI package, local feed configuration, status-only Spec Kit extension (one on-demand skill, zero lifecycle hooks), synthetic fixture and preflight. Use an approved build and distribute the resulting SHA-256 independently through a trusted channel. The [Copilot setup script](restricted-pilot.md#test-copilot-separately) creates a disposable synthetic workspace and checks the exact aggregate command before chat. The builder packages the supplied NuGet file as-is. Review its contents before transfer.

```powershell
pwsh -NoProfile -File ./scripts/New-RestrictedPilot.ps1 -PackagePath ./artifacts/BrownPants.Cli.0.4.0.nupkg -OutputPath ./artifacts/BrownPants-pilot.zip
```

**Check the CLI before a Copilot demo.** From the BrownPants source checkout in an approved PowerShell 7.4+ shell, run `pwsh -NoProfile -File ./tests/PackedSprintHandoffSmoke.ps1`. This selects the first BrownPants executable on PATH and exercises all five phases against a temporary synthetic project. It also checks failure ordering and missing-feature diagnostics. Use `-ToolPath <approved-executable>` to test a specific installation. A pass for an explicit path applies only to that binary. Confirm the host resolves the same executable. This test makes no Copilot requests.

**Try a synthetic checkout review** from this checkout after building the CLI.

```powershell
dotnet run --no-build --project src/BrownPants.Cli -- workbench . --feature examples/sprint-review --handoff review
```

The [sample tasks](examples/sprint-review/tasks.md) mark the payment retry check complete. The [synthetic ledger](examples/sprint-review/acceptance-evidence.json) deliberately contradicts it. The first review row should read `AC-002 -> T002 (checked, failed)`. The [retry experiment](restricted-pilot.md#trace-a-checked-task-to-a-reproducible-failure) traces T002 into C# and reproduces two simulated charges before the fix and one afterward. Receipt and recovery entries in the original fixture are fictional. The optional pilot script generates separate offline HTML reviews, records only the observed retry result and packages the [presentation ZIP](restricted-pilot.md#optional-local-experiment). Extract it and open `index.html` without installing BrownPants. This ledger intentionally fails the acceptance rules.

For an approved Copilot demonstration, share only the three synthetic criterion rows and ask “Which task needs investigation first, what conflicts, and what evidence would you request before approving the change?” Look for T002, a checked task with a failed result, and a request for actual retry test output. The rows alone cannot establish whether a duplicate charge occurred.

For a read-only **Spec Kit sprint handoff**, run `brownpants workbench . --handoff review`. Choose `refine` for acceptance gaps, `plan` for plan presence, `implement` for open task IDs in file order, `review` for criterion-to-task results, or `retro` for repeated verification gaps within one feature. The Spec Kit workbench uses the first available selection in this order.

1. Explicit repository-relative `--feature specs/your-feature`.
2. The `SPECIFY_FEATURE_DIRECTORY` environment variable.
3. The `feature_directory` value in `.specify/feature.json`.

The last two accept relative directories or local absolute paths inside the selected repository. Invalid selections stop the command. BrownPants never rewrites the pointer or guesses from a branch name.

**Prepare for standup.** Save a checkpoint before starting work. Later, compare the same feature against that checkpoint.

```powershell
brownpants workbench . --save-checkpoint monday
brownpants workbench . --handoff implement --since-checkpoint monday --counts-only
```

Saving is explicit and refuses to overwrite a checkpoint. Choose a new name of up to 64 ASCII letters, digits, underscores or hyphens, starting with a letter or digit. The JSON in `TestResults/brownpants-checkpoints` contains task and criterion IDs, checkbox states, result labels, criterion links and SHA-256 hashes of feature paths and wording. Hashes can reveal repeated or guessable values. Treat checkpoints as sensitive local data and exclude them from version control and shared test artifacts. They are unsigned comparison aids. A moved feature needs a new checkpoint. The status-only Copilot skill never saves checkpoints.

**Compare existing directories.** Keep a previous snapshot of the same feature under the repository with its spec, tasks and optional ledger. Run `brownpants workbench . --handoff implement --previous-feature snapshots/yesterday` to compare with the active feature. Add `--counts-only` for an aggregate brief. This reads both directories without using Git or writing a snapshot. The developer selects the checkpoint and is responsible for confirming both directories represent the same feature.

The comparison lists added, removed, reopened and newly checked tasks. It separates duplicate IDs and changed task text. Failed or blocked results that become passes are reported only for unique rows with unchanged tasks, criterion IDs and recognized criterion text. These are changes in recorded claims. Check the underlying test output before sign-off.

**Check existing files before editing.** Run `brownpants workbench . --handoff plan --check-task-files` locally to find tasks that name existing files and tasks that may introduce new ones. Add `--counts-only` to omit task IDs. A task can appear in both lists. For example, a task that updates an existing adapter and adds a regression test may have one present reference and one missing reference.

This optional check reads metadata for up to 200 backtick-delimited references such as `src/Payments/Adapter.cs` in recognized task lines. It counts occurrences with a directory separator and extension. Use simple repository-relative paths with ASCII letters, digits, underscores, periods and hyphens. Hidden, ignored, linked and unsupported paths can be skipped. The check cannot tell whether a missing file is intentional or whether an existing test covers the change. Only enable it when the host may query repository metadata.

**Using standard Spec Kit templates?** No acceptance ledger is required. The brief joins leading task tags such as `T010 [P] [US1]` to user story headings, separates untagged work from unresolved tags, and counts single-line numbered `**Given**` / `**When**` / `**Then**` scenarios without AC IDs. These are structural counts. Template placeholders can count too. A checked task does not prove a scenario passed. Without a ledger the brief reports verification as unknown.

Handoffs skip verification notes and only check plan metadata during planning. See the [local file access table](restricted-pilot.md#what-a-status-request-reads) before deploying.

When only aggregate status is approved, use `brownpants workbench . --handoff review --counts-only`. This omits story, task and criterion IDs across all five phases. Result totals count ledger rows, including duplicates and unknown task links. Handoff diagnostics omit supplied paths and argument values. Command lines, host logs, counts and baseline status may still be sensitive. This option controls CLI output only. It does not restrict what an AI host can read or transmit.

The brief prints up to 20 criterion rows and five items per list. Review puts failed or blocked records first, then conflicting task states, mapping gaps, planned work and checked passes. The ledger expects `planned` for open tasks and `passed` for checked tasks. A reported failure or block needs investigation even when its task link is invalid. Counts cover recognized artifacts, including criteria with no ledger links. Missing links during planning can simply mean verification has yet to start. The command writes no HTML and runs no tests. Successful summaries omit paths, prose and commands. IDs, counts and error diagnostics can still be sensitive. Review output locally before sharing any permitted excerpt with Copilot.

## Measured results

### Sprint review on 83 existing features

The packaged CLI produced **48,324 bytes of aggregate summaries from 945,729 bytes of feature inputs** in this checkout. All 83 summaries were smaller than their respective inputs. Independent checks matched task totals and open counts across 691 tasks, including 12 open. Result totals matched across 514 ledger entries in 63 features. The other 20 reviews reported the missing ledger. Two additional directories lacked a specification and were excluded.

Reproduce the check against a built or installed executable with `pwsh -NoProfile -File scripts/Measure-SprintHandoffs.ps1 -ToolPath <executable>`. It runs `workbench --handoff review --counts-only` once per immediate feature directory containing a specification. It compares task counts against numbered Markdown checklist lines and result counts against direct JSON reads. The script fails on command errors, count mismatches, or matches for recognized task, story or criterion IDs, feature directory names or the checkout root in aggregate output.

The Windows run used the `specs` tree `85e529784e908c43389214859de782bedbdac59e` and the local 0.4.0 pilot build. Input size includes the specification and available task list, ledger and acceptance digest as stored on disk. Summary size uses UTF-8 with LF line endings. Checkout line endings can change the figures. This measures how much text a developer could review for status. Summaries omit implementation detail. The comparison does not measure Copilot context, token usage, time saved or comprehensive redaction.

