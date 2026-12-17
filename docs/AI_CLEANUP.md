# Project Cleanup for AI agents and CI

Everything the Cleanup tab does can run without a person: no dialog is shown, unsaved open scenes make the task fail
instead of prompting, and every result lands in a report the agent can read.

## Before starting

- Tasks refuse to start while scripts have compile errors (components of a broken assembly would look like missing
  scripts and be removed), while compiling, in Play Mode, or while another cleanup task runs.
- Open scenes with unsaved changes make a task stop without touching anything: save or close them first.
- An Editor that agents drive through the Unity CLI (not batch mode) should be started with `UNITYUTILS_NO_DIALOGS=1`
  in its environment: then no startup dialog (for example the Safe Area offer) can block it. `-nographics` and `CI` do
  the same.
- Unattended runs never move assets to the trash: "ScriptableObjects without script" stay listed for a person.

## Report

Every scan and fix rewrites, in the project:

- `Library/UnityUtils/CleanupReport.md`: summary table, next steps with the exact commands, then one section per check
  (diagnosis, details, recommendation, affected assets with object paths, the fix, the last fix result and what it changed).
- `Library/UnityUtils/CleanupReport.json`: the same data. `checks[].issues` is `-1` when not scanned;
  `status` is `not-scanned`, `clean`, `issues`, or `stale` (a fix ran: scan again to confirm);
  `fixAvailable` says whether the fix can run unattended; `optIn` fixes move, delete or rewrite files.
- `task`: the running or last task (`running`, `finished`, `cancelled`, `failed`, `interrupted` by a reload or restart).

Items with `needsReview: true` are left for a person (or for an agent editing the files by hand).

## Unity CLI (Editor open, `com.unity.pipeline` installed)

The commands load only when the project has `com.unity.pipeline` 1.0+.

```sh
unity command unityutils cleanup-list --project-path <project>
unity command unityutils cleanup-scan --checks audio,scripts,tmp --project-path <project>   # empty = all
unity command unityutils cleanup-status --project-path <project>                         # poll until task.state != running
unity command unityutils cleanup-report --project-path <project>                         # Markdown (format=json for JSON)
unity command unityutils cleanup-fix --checks audio,scripts --project-path <project>
unity command unityutils cleanup-fix --checks samples --include-opt-in true --project-path <project>
unity command unityutils safearea-scan --project-path <project>
unity command unityutils safearea-migrate --project-path <project>
```

`cleanup-scan` and `cleanup-fix` start an Editor task and return at once: poll `cleanup-status`. A fix scans its check
first when it was never scanned or when its scan data was lost in a reload; checks with no issue are skipped. Fixes that
recompile (code rewrites, pool migration, package changes) run last.

## Batch mode (`-executeMethod`)

```sh
Unity -batchmode -quit -projectPath <project> -executeMethod Wagenheimer.UnityUtils.Editor.CleanupBatch.Scan -cleanupChecks all -logFile -
Unity -batchmode -quit -projectPath <project> -executeMethod Wagenheimer.UnityUtils.Editor.CleanupBatch.Fix -cleanupChecks audio,scripts -logFile -
Unity -batchmode -quit -projectPath <project> -executeMethod Wagenheimer.UnityUtils.Editor.CleanupBatch.Fix -cleanupChecks safearea -cleanupIncludeOptIn -logFile -
```

Exit code: `0` done, `1` failed (see the log and the report), `2` bad arguments.

## Check ids

`findings`, `audio`, `scripts`, `tmp`, `anim`, `safearea`*, `iap`, `upgrade`*, `oldassets`, `materials`*, `legacy`,
`samples`*, `textures`*, `size` (report only), `urp`, `pool`*, `slim`*, `code`* — * = opt-in fix. `cleanup-list` gives
titles, groups and the reason each fix is opt-in.

## Rules for agents

1. Commit (or check `git status` is clean) before any fix; tell the user how to go back.
2. Scan, read the report, fix only what the user asked; opt-in fixes need the user's yes.
3. After a fix, scan again: a fix result is `stale` until then. Opt-in fixes started by an agent always scan again
   right before they change anything.
4. `task.state` `failed` means something went wrong even if other checks finished: read the Console errors
   (`unity command console get --level error`) and the report before going on.
5. Safe Area: converted screens must be checked in the Device Simulator (notch devices, every allowed orientation).
   Backups are in `Library/UnityUtilsSafeAreaMigrationBackup/<timestamp>`.
