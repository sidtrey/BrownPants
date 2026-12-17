# BrownPants for Spec Kit

Use existing code, tasks and recorded verification to guide a change from refinement to review. This archive contains the full workflow extension. Install the BrownPants CLI separately from an approved package source. Test with Spec Kit CLI 1.2.0 and BrownPants CLI 0.4.0 supporting the commands below. Check actual command support before enabling hooks.

## Install locally

Review the manifest and command files. In a disposable initialized project, point Spec Kit at the extracted folder containing this README. Keep that folder available for the development installation.

```powershell
brownpants workbench --help
specify extension add <absolute-path-to-extracted-directory> --dev
specify extension list
```

For Copilot, check the generated skills under `.github/skills`. Ask for the **speckit-brownpants-handoff** skill with a phase such as review. If permitted, compare the response with the output of `brownpants workbench . --handoff review --counts-only` in the same workspace. Use refine, plan, implement, review or retro. The workbench needs an active feature with a specification.

## Remove or change profiles

Both installation profiles share the BrownPants extension ID. Avoid installing one over the other. Preserve any local customization first. From the target project run `specify extension remove brownpants` and review the confirmation. Check that the BrownPants skills and hook entries are gone before installing another profile. Keep unrelated hooks and skills intact. Removing this extension does not uninstall the separate CLI.

## Scope and limits

- `speckit.brownpants.context` requests a local inventory before nine workflow steps and after implementation. Reports can expose repository structure. Review access and sharing rules before installation.
- `speckit.brownpants.handoff` requests aggregate status on demand. Ledger claims still need test evidence. Standard Spec Kit projects can use task progress without adopting BrownPants acceptance scripts.
- `speckit.brownpants.bug-evidence` optionally searches clues during bug assessment and can write a local evidence file. The bundled Spec Kit bug extension provides the assessment workflow.
- The full profile is inappropriate where automatic inspection is prohibited. Use the separate status-only profile in a fresh project. Neither profile enforces host permissions.

See the [project repository](https://github.com/sidtrey/BrownPants) for CLI source, the restricted pilot and the Apache 2.0 license.
