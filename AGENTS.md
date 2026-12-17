## UI Toolkit: leading-icon text
Never put an emoji/symbol inline at the start of a `Button.text` (or a lone `Label`) — on Windows the fallback glyph draws wider than it measures and the following text overlaps the icon. Use `UnityUtilsUIStyle.ApplyIconText(button, text)` (and `CreateIconLabel` for title labels) so the icon gets its own reserved box.

## Shader warmup
Not in this package. It is Unity's built-in startup warmup, automated by `com.wagenheimer.buildpipeline` (see its AGENTS.md). Do not add warmup code here.

## Entry scene startup (read docs/ENTRY_SCENE.md)
Every game starts on a clean entry scene (build index 0: camera + `BootstrapEntry`) that loads the bootstrap scene, waits for `BootstrapReady`, then loads the first content scene. Never put gameplay, UI or persistent prefabs in the entry; never add `WaitUntil(Main...)` loops to content scenes: register the condition with `BootstrapReady.Require` and use `BootstrapEntry.FirstSceneLoader` for a custom loading screen. The checker section "Entry scene" (`BootstrapEntryChecks`) and `BootstrapEntryBuildGuard` enforce it when `BootstrapSettings.RequireEntryScene` is on. When you add a rule, add it to the checks and to the table in docs/ENTRY_SCENE.md.


## Project Cleanup (read docs/AI_CLEANUP.md)
Scan/fix state lives in `CleanupState` (Library), not in the view; `CleanupSuiteView.Engine` is the one instance. Every new
check goes in `CleanupChecks` (id, group, opt-in, scene sweep) and gets a scan routine plus an unattended fix (no dialogs:
check `CleanupRunner.Interactive`). Checks that open every scene must use `ProjectSweep.Run` so they share one pass.
