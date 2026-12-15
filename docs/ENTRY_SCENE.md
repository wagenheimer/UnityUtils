# Entry scene: how every game starts

Standard for every game that uses the Bootstrap Scene Kit of `com.wagenheimer.unityutils`. The Setup Checker
(**Tools > Wagenheimer > Unity Utils > Bootstrap > Run Diagnostic Checker**, section *Entry scene*) verifies it, and builds fail
when **Require Entry Scene** is on in the `BootstrapSettings` asset.

## The pattern

```
build index 0   entry      clean scene: camera + background + BootstrapEntry. Nothing else.
                 │  BootstrapEntry:
                 │   1. loads the bootstrap scene (additive, async)
                 │   2. waits one frame (persistent objects run Awake + Start)
                 │   3. waits until BootstrapReady.AllReady (or the timeout, then logs an error and goes on)
                 │   4. loads the first content scene (additive), makes it active, unloads the entry
build index 1   bootstrap  persistent prefabs (Main, audio, UI root, SDK helpers) - all DontDestroyOnLoad singletons
build index 2+  content    main menu, levels...
```

Why: a content scene as first scene runs its `Awake` before the persistent objects exist, so every game grows
`WaitUntil(() => Main.main != null)` loops, hangs on `Resources.Load` during streaming, and modals (consent, ATT, create player)
that open on a half-loaded screen. With an entry scene a content scene only ever runs after the game is ready.

## Rules for AI agents

- The entry scene stays tiny: camera, background/logo, `BootstrapEntry`. No gameplay, no UI system, no persistent prefab, no SDK.
  Heavy things go to the bootstrap scene (`BootstrapSettings.PersistentPrefabs`) or the first content scene.
- Never put a loader that waits for `Main` and loads the menu in the entry. That is `BootstrapEntry`'s job.
- Express "the game is ready" once, with `BootstrapReady.Require("name", () => condition)`, from a
  `[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]` method. Then delete the wait loops from scenes.
- A game that loads its first scene through its own loading screen (fade) sets `BootstrapEntry.FirstSceneLoader`
  (`Func<string, IEnumerator>`) once at startup. The entry then calls it instead of loading the scene itself.
- Do not call `SceneManager.LoadScene(..., Single)` for the first scene from a content scene's `Awake`.
- Settings live in the `BootstrapSettings` asset: `EntrySceneName`, `FirstSceneName`, `ReadyTimeoutSeconds`, `RequireEntryScene`.
- After any change run the checker (or `-executeMethod Wagenheimer.UnityUtils.Editor.BootstrapCli.Check` in batch). Every Error
  must be fixed; each finding has a one-click fix or a literal HOW TO FIX.

## Migrating a game that has its own first scene (for example a "preloading" scene)

1. Run the checker. If it reports `entry-not-configured`, press **Create entry scene**: it creates `entry`, puts it at index 0,
   and sets `FirstSceneName` to the scene that was first.
2. If the old first scene is a loader only (it waits for `Main` and loads the menu): do **not** keep both. Either point
   `EntrySceneName` at that scene and replace its loader script with `BootstrapEntry`, or delete the loader scene after step 1.
   Move its waiting conditions to `BootstrapReady.Require`, and its way of loading the menu to `BootstrapEntry.FirstSceneLoader`.
3. Make sure the game's startup modals (LevelPlayHelper's consent / ATT / create player queue) need nothing from the entry:
   `preloading`, `bootstrap`, `entry` and similar names already count as startup scenes there.
4. Test a cold start on a device and in the Editor from the entry scene and from a content scene (Play redirects through the entry).
5. Turn on **Require Entry Scene**.

## Checker findings

| Id | Meaning | Fix |
|---|---|---|
| `entry-not-configured` | No `EntrySceneName` | Create entry scene |
| `entry-scene-missing` | Named scene does not exist | Create entry scene |
| `entry-not-in-build` / `entry-not-first` | Not enabled / not at index 0 | Move to index 0 |
| `entry-no-component` | Scene has no `BootstrapEntry` | Add component |
| `entry-has-persistent` | A persistent prefab is inside the entry (Error always) | Remove it from the entry |
| `entry-heavy` | More than 30 objects | Move content out |
| `entry-first-scene-invalid` | `FirstSceneName` not in the build | Pick the menu scene |
| `entry-ready-hooks-missing` | Info: no `BootstrapReady.Require` in the game | Register readiness |
