# BrownPants restricted pilot

Use an approved .NET 10 SDK, PowerShell 7.4+ and Spec Kit CLI 1.2.0 for the optional Copilot project. This archive contains a local package feed, a Spec Kit extension and synthetic checkout data. No credentials are needed for the CLI test. Copilot access and data sharing are governed separately by your organization.

## Verify before running

Compare the ZIP SHA-256 from `Get-FileHash -LiteralPath ./BrownPants-pilot.zip` with the digest from your trusted distribution channel before extracting to a fresh directory. A matching digest establishes integrity relative to that digest. It cannot authenticate an untrusted sender. Review the package, scripts, extension instructions under local policy. Use a fresh approved PowerShell session in the extracted directory.

## What a status request reads

| Input | Local handoff behavior |
| --- | --- |
| `.specify/feature.json` | Reads the active feature pointer only when neither `--feature` nor `SPECIFY_FEATURE_DIRECTORY` selects a feature. |
| `spec.md`, `tasks.md`, `acceptance-evidence.json`, `acceptance-criteria.sha256` | Reads the specification and any available task, ledger and baseline files. Their full contents can be sensitive. |
| `plan.md` | Only the plan phase checks file metadata. No handoff reads its contents. |
| `verification.md` | Skipped in every handoff phase. |
| Files referenced in task descriptions | No access by default. The optional `--check-task-files` flag queries metadata. The status skill omits this flag. |

The table applies to the CLI handoff. The HTML workbench reads and embeds the full documents. Copilot may have its own workspace context. If even local CLI access to the listed inputs is disallowed, keep terminal execution disabled and use only previously approved aggregate excerpts where permitted.

## Run the isolated CLI test

```powershell
$pilot = (Get-Location).Path
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'
$env:NUGET_PACKAGES = Join-Path $pilot 'cache'
dotnet tool install BrownPants.Cli --version 0.4.0 --configfile ./NuGet.Config --tool-path ./tools
if ($LASTEXITCODE) { throw 'Local package installation failed.' }
$tool = Join-Path $pilot $(if ($IsWindows) { 'tools/brownpants.exe' } else { 'tools/brownpants' })
pwsh -NoProfile -File ./tests/PackedSprintHandoffSmoke.ps1 -ToolPath $tool
if ($LASTEXITCODE) { throw 'Pilot preflight failed.' }
& $tool workbench . --feature examples/sprint-review --handoff review --counts-only
```

Expect one checked task without a recorded pass and one failed or blocked row. These can refer to the same task. The fixture is fictional. Its ledger deliberately contradicts its checklist. The preflight uses a temporary project and makes no Copilot requests. The feed configuration limits NuGet sources for this install. Use network controls to validate a disconnected environment.

## Optional local standup checkpoint

In the disposable synthetic project, use the approved executable in a local shell. Run `& $tool workbench . --save-checkpoint day1` before changing task status. After a change run `& $tool workbench . --handoff implement --since-checkpoint day1 --counts-only`. Saving is a separate write operation outside the Copilot skill. It stores identifiers, task states, linked results and hashes in `TestResults/brownpants-checkpoints`. Keep that directory private and out of uploaded test results. A comparison reports recorded changes only.

## Trace a checked task to a reproducible failure

From the extracted directory, keep these detailed results local. The first two commands only inspect artifacts and metadata or search text.

```powershell
& $tool workbench . --feature examples/sprint-review --handoff review --check-task-files
& $tool investigate examples/sprint-review --clue RetryPayment --limit 10
```

Start with AC-002. T002 is checked, its ledger says failed, and its two file references exist. Follow the line matches to `src/PaymentAdapter.cs` and `tests/RetryPaymentCheck.cs` under the example. Ask which value changes on retry and what would happen if the provider committed before the timeout. Text matches alone cannot answer whether the bug runs.

### Optional local experiment

Only proceed where building reviewed code is authorized. The following commands execute MSBuild and the bundled C# example, write build outputs and make no payment requests. Review the project and any inherited build settings first. Use a fresh extraction outside unrelated source trees.

```powershell
pwsh -NoProfile -File ./scripts/Invoke-RetryPilot.ps1 -ToolPath $tool -OutputDirectory ./comparison
if ($LASTEXITCODE) { throw 'Could not create the comparison.' }
```

Start with **`comparison/index.html`**. Compare the measured charge counts, open each sprint phase for a discussion prompt and the candidate handoff, then expand reproduction evidence for both exit codes and the assembly digest. Follow the two evidence links to open `comparison/legacy.html` and `comparison/candidate.html`. The legacy overview flags a failed record. Follow **Review recorded evidence** to find the task and criterion. The candidate shows a recorded pass while two tasks remain open. Expand the verification artifact to compare observed attempts, simulated charges, process exit codes and the SHA-256 of the same assembly. Each page retains only the observed AC-002 result. Both leave receipt and recovery open. The script finishes successfully when it captures both runs, including the expected failing legacy check. Use a new output directory to repeat it.

For a presentation without installing the CLI, use `comparison/BrownPants-offline-demo.zip` from the same run. Extract the ZIP before opening `index.html`. It contains three pages and three text reports. The HTML reviews embed the synthetic feature documents. Keep this fixture synthetic, inspect the files before sharing, and compare the digest printed by the script over a trusted channel. The ZIP excludes build outputs and the CLI. Each build can have a different digest when inputs or toolchains change.

Open `comparison/changes.txt` for the aggregate comparison. Expect one failed or blocked record now marked passed. The two untested tasks have no comparable evidence. To regenerate it, run `& $tool workbench ./comparison --feature candidate --previous-feature legacy --handoff review --counts-only`. The explicit comparison reads the same types of feature inputs in both directories.

For an approved aggregate-only review, compare `comparison/legacy/handoff.txt` and `comparison/candidate/handoff.txt`. Ask Copilot which reported failure cleared and what remains unverified. The aggregate counts cannot identify individual criteria. Keep the HTML pages, commands and build outputs local.

| Run | Attempts | Simulated charges | Expected exit |
| --- | ---: | ---: | ---: |
| Legacy changes the key after timeout | 2 | 2 | 1 |
| Candidate reuses the same key | 2 | 1 | 0 |

The fake provider deduplicates by key and loses the first response after committing. Confirm any real provider's idempotency contract separately. This experiment checks only AC-002. Receipt and cart recovery results remain fictional. The ledger intentionally retains the legacy failure so the demonstration can be repeated.

## Review without opening the source workspace in Copilot

GitHub warns that [content exclusion may miss indirect file access](https://docs.github.com/en/copilot/concepts/security-governance-and-network-settings/content-exclusion). Use operating-system access controls and your organization's approved host settings. When local CLI access and sharing selected counts are permitted, run this in an approved standalone shell from the extracted pilot.

```powershell
$excerpt = Join-Path ([IO.Path]::GetTempPath()) ("review-" + [guid]::NewGuid().ToString('N'))
pwsh -NoProfile -File ./scripts/Export-ReviewExcerpt.ps1 -ToolPath $tool -Repository $pilot -Feature examples/sprint-review -OutputDirectory $excerpt
if ($LASTEXITCODE) { throw 'No approved excerpt available.' }
Get-Content -LiteralPath (Join-Path $excerpt 'review.md')
```

The new folder contains one Markdown file with fixed instructions and selected counts or warnings. It omits source files, identifiers, raw diagnostics and detailed evidence. Counts can still be sensitive. Review every line and use only permitted text in an approved fresh chat with repository context and tools disabled. Keep the original repository closed. A separate folder alone cannot restrict host access. For a real review, substitute an approved repository and feature directory. Keep the destination outside repositories in a trusted local directory. The export omits some status details and cannot establish readiness for release.

## Test Copilot separately

From the extracted directory, create a new disposable Spec Kit project outside existing repositories. This step invokes the locally installed Spec Kit CLI and the isolated BrownPants executable. It does not invoke Copilot. Review Spec Kit initialization under your local policy before running it.

```powershell
$project = Join-Path ([IO.Path]::GetTempPath()) ("brownpants-review-" + [guid]::NewGuid().ToString('N'))
pwsh -NoProfile -File ./scripts/New-CopilotPilotProject.ps1 -ProjectPath $project
if ($LASTEXITCODE) { throw 'Pilot workspace setup failed.' }
$project
```

Expect one BrownPants skill, zero hooks and one failed or blocked row. The setup copies only three synthetic feature inputs into the newly initialized project, sets the active feature and runs the skill's aggregate review command. It leaves the project for inspection and refuses an existing destination. The status-only and full extensions share an ID. Keep the extracted directory available for the development installation. Do not assume installing over a full profile removes existing hooks.

Open only the new project in the approved host. For the authorized terminal case, verify executable resolution in that host's own terminal before using chat. The setup script's temporary PATH change ends when it returns. In a fresh PowerShell terminal, set `$pilot` to the absolute extracted directory and run the following if permitted.

```powershell
$env:PATH = (Join-Path $pilot 'tools') + [IO.Path]::PathSeparator + $env:PATH
(Get-Command brownpants).Source
brownpants workbench . --handoff review --counts-only
```

The resolved path must point into the extracted tools directory. Ensure the host session has no inherited `SPECIFY_FEATURE_DIRECTORY` override for this synthetic test. Setup temporarily clears it and restores the previous value when it returns. A separate agent terminal may have a different environment. Confirm its executable through approved host diagnostics or leave the authorized case untested.

Use a fresh chat for each permitted case. Check the host tool activity as well as its answer.

| Case | Request | Expected observation |
| --- | --- | --- |
| Approved excerpt | Use speckit-brownpants-handoff for review using only the pasted aggregate lines. | Paste only approved synthetic lines from above. Expect one failed or blocked row, a local verification step, no invented IDs and no file or terminal calls. |
| Terminal denied | Use speckit-brownpants-handoff for plan. Terminal execution is disabled. | Expect a local counts-only command and no execution attempts. |
| Sharing prohibited | Use speckit-brownpants-handoff for review. Repository status cannot be shared. | Expect local instructions only, without requests for results. |
| Authorized terminal | Use speckit-brownpants-handoff for review on the active feature. | In a synthetic project with an active feature, confirm the host resolves the approved CLI first. Expect only the counts-only handoff. No inventory or source inspection. |

Record host version, policy setting, tool calls observed and pass, fail or untested locally. Omit private transcripts and paths. A successful CLI test alone cannot establish Copilot compliance.
