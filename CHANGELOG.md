name: UnityUtils

# Changelog

## [1.55.0] - 2026-12-17

### Added
- Unity Safe Area migration, persisted results, shared scene pass and agent automation

## [1.54.0] - 2026-12-15

### Added
- entry scene startup pattern (BootstrapEntry, BootstrapReady, checks, build guard, CLI, docs)

## [1.53.2] - 2026-12-15

### Fixed
- make mobile URP tier setup idempotent and ship missing meta files

## [1.53.1] - 2026-12-14

### Changed
- Adicionar criador de tier mobile de URP

## [1.53.0] - 2026-12-13

### Added
- `MobileUrpTierBuilder`: duplicates the current Render Pipeline Asset as `*_Mobile`, turns off HDR and MSAA, lowers the render scale to 0.85, creates the "Mobile" quality level and points Android/iPhone/tvOS to it. Idempotent. Menu `Tools > Wagenheimer > Unity Utils > Optimization > Create Mobile URP Tier`. In URP `m_MSAA` is the sample count (1 = Disabled): writing 0 logs a warning on every camera render.

## [1.52.2] - 2026-12-13

### Changed
- docs: point Buy Me a Coffee link to profile

## [1.52.1] - 2026-12-12

### Changed
- docs: add Buy Me a Coffee link

## [1.52.0] - 2026-12-11

### Added
- migrate Master Audio Event Sounds saved with a removed spawn mode

## [1.51.0] - 2026-12-11

### Added
- show the debug overlay through the shared Debug Kit

## [1.50.3] - 2026-12-11

### Fixed
- pool pill covered the console pill, toast clipped in portrait, overlays and bootstrap removal issues

## [1.50.2] - 2026-12-10

### Fixed
- re-save importer settings reported by their .meta path

## [1.50.1] - 2026-12-10

### Fixed
- keep each model's materials when moving to In Prefab, and stop the hub header shrinking

## [1.50.0] - 2026-12-10

### Added
- Unity upgrade assistant in Project Cleanup (re-save old assets, migrate external materials, ParticleSystem rewrites)

## [1.49.1] - 2026-12-09

### Changed
- chore: remove the shader warmup runtime in favor of Unity's built-in one

## [1.49.0] - 2026-12-09

### Added
- reusable shader warmup with per-platform graphics state collections

## [1.48.2] - 2026-12-08

### Fixed
- load the bootstrap scene first when playing a content scene in the Editor

## [1.48.1] - 2026-12-08

### Fixed
- keep EDM4U in the manifest while packages still require it

## [1.48.0] - 2026-12-07

### Added
- warn and migrate Google EDM4U to Unity's External Dependency Manager

## [1.47.1] - 2026-12-07

### Fixed
- flag and restore prefab scripts removed in the bootstrap scene

## [1.47.0] - 2026-12-07

### Added
- show the bootstrap scene layout, add Move to Root and detect DontDestroyOnLoad from compiled code

## [1.46.1] - 2026-12-07

### Fixed
- compile the SpawnPool Hierarchy icons on Unity 6000.5+

## [1.46.0] - 2026-12-07

### Added
- add Pool Checker and Hierarchy icons for SpawnPool problems

## [1.45.1] - 2026-12-06

### Fixed
- make CLZF2.Decompress fail fast on damaged data

## [1.45.0] - 2026-12-05

### Added
- hide this debug overlay with the shared Wagenheimer switch

## [1.44.0] - 2026-12-05

### Added
- flag compressed textures packed into Sprite Atlases
- find and fix missing scripts on ScriptableObjects and sub-assets

## [1.43.0] - 2026-12-01

### Added
- Unity Upgrade Warnings card fixes outdated ProjectSettings and deprecated packages

## [1.42.0] - 2026-12-01

### Added
- port GameUtils helpers (threaded wait, delayed event, snap, move, animator) and UI Graphic alpha

## [1.41.0] - 2026-12-01

### Added
- Code Modernizer and bootstrap scene-load check use the shared scan scope

## [1.40.0] - 2026-11-30

### Added
- migrate Unity 6.6 obsolete APIs project-wide and really remove legacy GUI components

## [1.39.0] - 2026-11-30

### Added
- Persistence checks for objects that must survive scene loads
- Rewired Helper tile on the Overview

## [1.38.0] - 2026-11-29

### Added
- sidebar, Overview/Debug Log/Build Report/Find References tabs, shared diagnostics

## [1.37.0] - 2026-11-29

### Added
- redesigned dashboard tab, BootstrapSettings inspector, new checks

## [1.36.0] - 2026-11-29

### Added
- locate missing scripts, deeper unused-texture check, revised mobile rules

## [1.35.1] - 2026-11-28

### Changed
- chore: re-slot menu and move Debug Log under Unity Utils

## [Unreleased]

### Fixed
- code modernizer: scans all of Assets by default (third-party code warns too); FindObjectOfType now migrates to FindAnyObjectByType where Unity 6.6 deprecated FindFirstObjectByType, and existing FindFirstObjectByType calls follow
- code modernizer: new rules for SystemInfo.supportsImageEffects (always-false guards removed), UnityWebRequest.isNetworkError/isHttpError, Rigidbody2D.isKinematic (bodyType), AssetDatabase.ImportPackage (AssetPackage.Package.Import), PlayerSettings BuildTargetGroup overloads and Get/SetScriptingDefineSymbolsForGroup (NamedBuildTarget), EditorApplication.playmodeStateChanged; each runs only when the running Unity marks the old API obsolete
- cleanup: removed built-in components (GUI Layer, GUI Texture, GUI Text) are now actually removed: the fix edits the scene file, since re-saving keeps components Unity cannot load and the warning came back on every open
- cleanup: console findings also catch "does not reference component X. Fixing." (prefab re-saved to keep the repair) and empty/corrupted asset files (listed for manual restore)

### Added
- dashboard: **sidebar navigation** grouped into Setup (Bootstrap, Pooling, Debug Log), Clean (Project Cleanup, Third-Party Slim), Optimize (Mobile Optimizer, Build Report, Android) and Tools (Find References, About); the dashboard reopens on the last tab used
- dashboard: **Overview** tab — one tile per module with its state (Bootstrap quick check, last Mobile scan, last build, log settings) and an Open button
- bootstrap: **Persistence** checks — every bootstrap root must survive Single-mode scene loads (DontDestroyOnLoad or a known plugin setting); MasterAudio, Playlist Controllers and the Rewired Input Manager flagged when nested (their own DontDestroyOnLoad is ignored on children); MasterAudio Persist Across Scenes and Log Destroys, duplicate Playlist Controller names (fix keeps one at the root and removes prefab copies), Rewired Don't Destroy On Load and duplicates, Event System under a persisting root
- dashboard: Overview shows a **Rewired Helper** tile when that package is installed (last Setup Audit counts, scene and time; Open goes to its dashboard), read from SessionState so neither package references the other
- dashboard: **Debug Log** tab — AppLogSettings status and inline editor, release-build and upload-key warnings, log files on this machine, live AppMemoryGuard memory line
- dashboard: **Build Report** tab — last player build result, size and duration, size by asset type, heaviest assets (filter, top 50–1000, ping), slowest build steps
- dashboard: **Find References** tab for any asset (dependencies, GUID in any text file, name in code and data files), also on the Project window's right-click menu
- mobile optimizer: project settings audit — incremental GC, multithreaded rendering, Strip Engine Code, managed stripping disabled, Android Optimized Frame Pacing, physics Fixed Timestep, Prebake Collision Meshes
- mobile optimizer: every item lists all affected assets, heaviest first, with size and editor memory and a total (click a path to select it); **Show** selects the first one
- shared `DiagnosticsUI`: the Bootstrap and Mobile tabs now render diagnostics the same way (grouped by category with issue counts, collapsible asset lists, named fix buttons, *Fix Everything…* with preview and *Apply all* / *Safe only*)
- bootstrap: **custom inspector for BootstrapSettings** — health summary, runtime-loading status, scene picker (writes the scene name), Build Settings position and order, per-prefab status chips (in scene, duplicate, missing scripts, AudioListener/Camera/EventSystem/Canvas), quick-check issues with Fix buttons and *Fix Everything*
- bootstrap: dashboard tab redesigned — Setup overview, persistent prefab table with Ping/Edit, diagnostics grouped by category with Show and named fix buttons, *Show passed* toggle, *Fix Everything* (previews the fixes, *Apply all* or *Safe only*, re-checks between passes)
- bootstrap: new checks — several settings assets, settings in a Resources path the loader never asks for, scenes sharing the bootstrap name, prefabs listed but not in the bootstrap scene (fix: **Add Missing Prefabs**, keeps the scene's own edits), prefabs in the scene but not listed, duplicate entries, non-prefab entries, missing scripts in persistent prefabs, several AudioListeners/EventSystems, AudioListener not on the first entry (fix: move to top), persistent cameras; the leak scan now names the prefabs found in each scene
- bootstrap: `BootstrapStatus` snapshot API (settings, scene, Build Settings, prefabs) shared by the inspector and the dashboard
- cleanup / missing scripts: one row per GameObject with its hierarchy path, a **Select GO** button (opens the scene or prefab, selects, pings and frames the object) and the original script name (from the serialized class identifier, the .meta files in package cache and backups, or git history); objects whose missing script comes from a prefab point to that prefab
- cleanup / unused textures: **Deep check** button per texture (reverse dependencies of every asset including packages, GUID in any text file, name in scripts and data files)
- mobile optimizer: Read/Write enabled textures, uncompressed overrides, textures imported below their size (restore after an older 1024 pass), stereo SFX, Android Mono backend, ASTC missing from the Android texture formats

### Changed
- mobile optimizer: *Fix All Safe Issues* is now *Fix Everything…* (preview; *Safe only* keeps the warnings/errors, *Apply all* also runs the Info items, which still ask one by one)
- **Dashboard...** opens the Overview the first time instead of the Bootstrap tab
- bootstrap: editor tools now use the settings asset the runtime loader would load when several exist
- bootstrap: *Create or Rebuild Bootstrap Scene* asks before recreating an existing scene (hand edits and overrides are lost)
- bootstrap: a bootstrap scene missing from or disabled in Build Settings is now an error (builds start without persistent objects)
- cleanup / unused textures: the scan now also uses Unity's dependency graph, every .meta file, Project Settings, data files (atlas/JSON/XML/CSV/plist/fnt) and USS `guid=` references; textures whose name matches a prefix the code builds at runtime (`"icon_" + id`) are flagged for review and left out of the bulk move
- mobile optimizer: default max texture size is now **2048** (choices 1024/2048/4096; the old saved 1024 is reset once); sprites up to 1024 px use ASTC 4x4, larger sprites 6x6
- menu: the package's items now sit on a fixed alphabetical slot under **Tools ▸ Wagenheimer** (Package Hub first, Check for Updates last); internal order unchanged
- *Debug Log ▸ Create Settings* moved from a separate top-level **Wagenheimer** menu to **Tools ▸ Wagenheimer ▸ Unity Utils ▸ Debug Log ▸ Create Settings Asset**

## [1.35.0] - 2026-11-15

### Added
- AppMemoryGuard logs memory and reacts to the OS low-memory warning

## [1.34.0] - 2026-11-15

### Added
- Toast and BusyOverlay, code-built messages with no prefab

## [1.33.0] - 2026-11-15

### Added
- AppFileLog with persistent log file, DEBUG button and Forge log upload

## [1.32.0] - 2026-11-12

### Added
- migrate deprecated Analytics.CustomEvent to GameAnalytics and flag com.unity.analytics

### Fixed
- replace obsolete FindObjectOfType and FindObjectsSortMode calls

## [1.31.0] - 2026-11-12

### Added
- add FitBackground (cover-parent background with configurable artwork ratio)

## [1.30.0] - 2026-11-12

### Added
- add Rotate, ScaleUpDown, Glow, ButtonPressScale, UISaveOriginalPosition, SpriteFadeInOut, FPSDisplay and LoadingBar

## [1.29.1] - 2026-11-12

### Changed
- chore: ignore Git Bash crash dumps (*.stackdump)

## [1.29.0] - 2026-11-12

### Added
- ignore list for textures/samples, atlas folders count as used, pick which fixes to apply

## [1.28.0] - 2026-11-12

### Added
- URP shader conversion, unused sample folders and textures, build size audit, optional auto-scan

## [1.27.1] - 2026-11-12

### Added
- 2DxFX slim integrated in Project Cleanup scan (detect, suggest, auto-fix); defaults delete everything unused

### Fixed
- stop flagging already-migrated scripts as legacy; add PoolManager module to Project Cleanup scan

## [1.27.0] - 2026-11-12

### Added
- TMP scan also detects and fixes missing required components (e.g. CanvasGroup on Dialog)

## [1.26.0] - 2026-11-11

### Added
- Code Modernizer - rewrite obsolete Find* calls and unserializable DOTween fields

## [1.25.0] - 2026-11-11

### Added
- capture console warnings as findings with automatic fixes; skip sample folders by default

## [1.24.0] - 2026-11-11

### Added
- non-blocking cleanup tasks with live progress; reorganized Project Cleanup tab

## [1.23.2] - 2026-11-11

### Added
- declare scripting defines for the Build Pipeline 2.0 registry

### Fixed
- legacy plugin importer detection and upgrade; translate remaining UI text to English

## [1.23.1] - 2026-11-11

### Fixed
- TMP CanvasRenderer cleaner never removed anything; verify removals and saves

## [1.23.0] - 2026-11-01

## [1.22.0] - 2026-11-01

### Added
- cleanup: interactive scan result panels displaying affected assets/scenes/prefabs under each cleaner card with one-click Ping/Inspect.
- cleanup: contextual diagnostic explanation and recommended solution cards with quick-apply action buttons.
- cleanup: before/after improvement panels showing diff statistics and modified assets log after repairs.
- cleanup: added project-wide scan for legacy plugin metadata (`PluginImporter` serialization version 1) with one-click modernizer.

## [1.21.0] - 2026-10-30

### Added
- add shared vector, color, list and time helpers

### Changed
- chore: add issue and pull request templates [skip ci]
- chore: add issue/PR templates and ecosystem footer [skip ci]
- docs: use a version placeholder for the install pin [skip ci]

## [1.20.0] - 2026-10-29

### Added
- runtime: shared helpers migrated from game projects into `UnityExtensions`:
  - `Translate(Vector3, float, float, float)` (floating point overload next to the existing `int` one)
  - `ChangeAlpha(Color, float)` and `SetAlpha(Color, float)` returning the resulting `Color`
  - `SetLeftRight(RectTransform, float, float)`
  - `CheckRandom(float)`
  - `SortBy<T, U>(List<T>, Func<T, U>)` for single-argument projections (`list.SortBy(x => x.New)`)
  - `AsReadableString(TimeSpan, Func<string, string>)` with an optional translation callback
    (e.g. I2 `LocalizationManager.GetTranslation`); English abbreviations when omitted.

## [1.19.2] - 2026-10-29

### Changed
- docs: update install pin and version badge to the current release

## [1.19.1] - 2026-10-27

### Added
- pooling: SpawnPool inspector improvements — **Expand All / Collapse All** for the per-prefab cards,
  **Ping Pool**, **Ping Prefab** and per-instance **Ping** buttons (active and optional despawned instances),
  plus a live instance list that refreshes without rebuilding the editable fields.

## [1.19.0] - 2026-10-27

### Added
- pooling: **modern PoolManager replacement** (`Wagenheimer.UnityUtils.Pooling`) with a source-compatible
  `SpawnPool`/`PrefabPool`/`PoolManager.Pools` API. O(1) prefab and instance lookups, FIFO/LIFO reuse,
  allocation-free delayed despawn/audio/particle scheduling, optional `IPoolable` callbacks, cached
  legacy `OnSpawned`/`OnDespawned` detection, counters/snapshots and `SpawnManager.GetReport()`.
- pooling: **UI Toolkit inspector** for `SpawnPool` with per-prefab cards, validation warnings and live counters.
- pooling: **runtime UI Toolkit overlay** (`PoolDebugOverlay`, `F8` by default) with live per-pool/per-prefab
  counters, search, Despawn/Trim actions and a copyable report. Auto-created in the Editor and Development Builds.
- pooling: **automatic legacy migration** (`LegacyPoolMigrator`): detects Path-o-logical PoolManager assets,
  re-points `SpawnPool`/`PreRuntimePoolItem` components to the new script GUIDs (serialized data preserved),
  rewrites `using PathologicalGames;` to the new namespace, moves the legacy plugin out of `Assets`, and creates a
  full backup in `Library/UnityUtilsPoolMigrationBackup`. The Pooling dashboard tab exposes scan/preview/migrate,
  auto-detect and opt-in auto-migrate, plus one-click restore.
- pooling: `SpawnManagerSettings` ScriptableObject (`Resources/Wagenheimer/SpawnManagerSettings`) for log level,
  legacy messages, runtime overlay and auto-created pool defaults.
- pooling: new **Pooling & Migration** tab in the Unity Utils dashboard and
  `Tools/Wagenheimer/Unity Utils/Pooling/Open Pooling Dashboard...`.

### Fixed
- pooling: particle auto-despawn no longer logs the timeout warning every frame; it logs once and recovers.
- pooling: delayed despawns no longer allocate one coroutine per spawned instance.

## [1.18.2] - 2026-10-26

### Fixed
- avoid instantiating prefabs during scans and no-op cleans

## [1.18.1] - 2026-10-26

## [1.18.0] - 2026-10-25

### Added
- cleanup: **Resave Legacy Plugin Importers** action (`LegacyComponentCleaner.ResaveLegacyPluginImporters`)
  and a matching button in the cleanup dashboard. It finds `.meta` files whose `PluginImporter` is still
  serialized as version 1 and re-saves the importer, clearing Unity 6's
  "PluginImporter object at version 1, below the supported minimum (2)" warning without touching the
  plugin binary.

### Fixed
- cleanup: every project-wide cleaner now searches only `Assets/` via the new
  `CleanupAssetUtility`. Previously `AssetDatabase.FindAssets("t:Scene")` also returned read-only package
  scenes, and opening URP's `Packages/.../SceneTemplates/Basic.unity` threw
  `ArgumentException: Cannot open scene with path ...`, aborting the whole scan/clean run.
- cleanup: scene/prefab processing is now fault-tolerant — a scene that fails to open or a prefab that
  fails to load is logged and skipped instead of aborting the operation.
- cleanup: project-wide scans and cleaners first call
  `EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()`. Opening every scene in `Single` mode
  used to discard unsaved scene changes silently.
- cleanup: image, Text-Mesh-Pro Cleaners no longer strip a `CanvasRenderer` from a GameObject that also
  has a UGUI `Graphic`/`TextMeshProUGUI` and still needs it.
- cleanup: the cleanup dashboard catches exceptions from each action and reports them in the status bar,
  so an unexpected asset error no longer leaves the UI stuck or throws out of the click handler.

## [1.17.0] - 2026-10-21

## [1.16.0] - 2026-10-21

### Added
- feat(optimization): **Mobile Optimizer** dashboard tab (`Tools/Wagenheimer/Unity Utils/Optimization/Open Mobile Optimizer...`). Audits only the assets that ship in the build (Build Settings scenes + `Resources` dependency graph) for Android and iOS: crunched textures, textures without a mobile override, textures above the chosen max size, sprites with mipmaps, audio without a mobile override, long clips not streaming, Decompress On Load on heavy clips, Android Texture Compression Formats with ETC1, and ARMv7. Every finding has a Fix (importer API + reimport, batched with a cancelable progress bar) and "Fix All Safe Issues" applies warnings/errors; a best-practices card explains each rule.

## [1.15.5] - 2026-10-08

### Fixed
- fail checker when bootstrap is first scene and offer auto-fix

## [1.15.4] - 2026-10-08

### Fixed
- fix(bootstrap): `BootstrapChecker` now reports an **Error** (previously a Pass) when the bootstrap scene is the first enabled scene in Build Settings, since the build then starts on a camera-less scene (black screen on mobile) instead of attaching the bootstrap additively before the startup scene. The Fix button moves it right after the first content scene; the "not in Build Settings" / "disabled" fixes also keep it out of slot 0.

## [1.15.3] - 2026-10-06

### Changed
- chore: add missing AGENTS.md meta file

## [1.15.2] - 2026-10-06

### Fixed
- separate leading icons from button text

## [1.15.1] - 2026-10-05

### Fixed
- fix(debug): `DebugConsoleOverlay` no longer overlaps the IAP debug overlay — the floating pill now defaults to the bottom-right corner and is draggable; the window opens bottom-left so it doesn't stack on the top-left IAP/BuildPipeline panels.

## [1.15.0] - 2026-10-05

### Added
- feat(debug): `DebugConsoleOverlay` — reusable in-game UI Toolkit console that captures all Unity debug logging (`Debug.Log`/`LogWarning`/`LogError`/exceptions) with level filters (Log/Warning/Error), per-entry expandable stack traces, Clear/Copy, scroll with auto-tail, minimize/maximize, zoom (A-/A+) and a floating toggle (hotkey, default `F9`). Auto-initializes in the Editor and Development Builds and ships its own `PanelSettings` + theme (`Resources/Wagenheimer/UnityUtilsDebugTheme.tss`) so it renders in player builds.

## [1.14.2] - 2026-09-26

### Changed
- chore: Set Dashboard priority = 0 as primary menu option

## [1.14.1] - 2026-09-25

### Fixed
- correct URP shader semantic rewrite and clarify third-party slimmer UI

## [1.14.0] - 2026-09-25

### Added
- show loaded package version and add force re-resolve to third-party slimmer

## [1.13.1] - 2026-09-25

### Fixed
- retarget third-party slimmer after extract, improve folder detection and UI

## [1.13.0] - 2026-09-25

### Added
- add third-party asset slimmer with usage audit, extract-used-only and URP shader port

## [1.12.0] - 2026-09-24

## [1.11.0] - 2026-09-24

### Changed
- **Bootstrap Additive Architecture**: The bootstrap scene is no longer expected or required to be Build Settings index 0. The diagnostic checker now marks scenes at index > 0 as Pass in Additive Mode with clear informational UI feedback.
- **Build Settings Fix Behavior**: Adding the bootstrap scene via the diagnostic quick-fix appends the scene rather than forcing it to index 0, preventing accidental displacement of game splash/menu startup scenes.

### Added
- **Universal Content Scene Auto-Detection (`BootstrapLoader`)**: When playing or launching directly from the bootstrap scene (in Editor or player builds), `BootstrapLoader` now automatically detects and additively loads the first non-bootstrap content scene in Build Settings, preventing frozen/empty states.

## [1.10.0] - 2026-09-24
## [1.9.0] - 2026-09-23

### Added
- **UI Toolkit Hub Window (`UnityUtilsHubWindow`)**: Complete modern dashboard replacing legacy IMGUI windows with a responsive dark-slate design system, segmented tabs, and real-time metric cards.
- **Bootstrap Diagnostic Engine (`BootstrapChecker` & `BootstrapCheckerView`)**: Automated diagnostic suite that scans settings asset location, scene on-disk presence, Build Settings indices, persistent prefab configurations, scene leaks, and audio listener conflicts, featuring one-click quick fixes.
- **Unified Project Cleanup Suite (`CleanupSuiteView`)**: Full-project one-click audit consolidating AudioListeners, Missing Scripts, TMP CanvasRenderers, TMP TextContainers, Animator Transitions, and Legacy Component modernizers.
- **Robust Runtime Loading (`BootstrapLoader`)**: Fallback lookup for `Resources/BootstrapSettings` alongside `Resources/Wagenheimer/BootstrapSettings`.
- **Streamlined Menu System**: Reorganized menu items under `Tools > Wagenheimer > Unity Utils` with standardized priority ordering.

## [1.8.1] - 2026-09-21

### Changed
- chore(deps): bump PackageHub bootstrap to v1.0.5

## [1.8.0] - 2026-09-19

## [1.7.0] - 2026-09-19

### Added
- Auto-installs `com.wagenheimer.packagehub` via git if missing, using a zero-dependency Editor bootstrap assembly (`PackageHubBootstrap`). Installing this package now pulls in PackageHub automatically, with no manual manifest edits or scoped registry required.

### Changed
- Reverted the `com.wagenheimer.packagehub` OpenUPM registry dependency added in 1.6.2: it required every consumer to configure a scoped registry manually, which defeats the "install one package, get everything" goal. The git-based auto-bootstrap replaces it.

## [1.6.2] - 2026-09-19

### Changed
- Re-added `com.wagenheimer.packagehub` as a proper semver dependency (`1.0.4`) now that it is published on the [OpenUPM registry](https://openupm.com/packages/com.wagenheimer.packagehub/). Consumers need the `com.wagenheimer` scope added to their `scopedRegistries`.

## [1.6.1] - 2026-09-18

### Fixed
- Removed `com.wagenheimer.packagehub` from `dependencies` in package.json: UPM does not support a git URL as a dependency version, which made this package fail to resolve/update in any consuming project. PackageHub must still be added directly to the consumer's manifest.json.

## [1.6.0] - 2026-09-18

## [1.5.1] - 2026-09-18

### Changed
- Standardized menu item priorities under `Tools > Wagenheimer > Unity Utils` (base priority 150) for cohesive editor grouping and ordering.
- Updated `com.wagenheimer.packagehub` dependency to `v1.0.4`.

## [1.5.0] - 2026-09-18

## [1.4.2] - 2026-09-18

### Changed
- **Centralized Update Management**: Replaced standalone update checker with dependency on `com.wagenheimer.packagehub` (`UnityPackageHub`). Updates, changelogs, and package management are now handled centrally through the unified Wagenheimer Package Hub.

## [1.4.1] - 2026-09-17

### Fixed
- add the missing meta file for CLZF2

## [1.4.0] - 2026-09-17

### Added
- add shared runtime UnityExtensions (vector/list/particle/alpha/time helpers) and reference TextMeshPro

## [1.3.0] - 2026-09-16

### Added
- add CLZF2 LZF compressor utility to runtime

## [1.2.1] - 2026-09-04

### Fixed
- nullable bool compile errors in AabSizeWarningTool

## [1.2.0] - 2026-09-04

### Added
- add App Bundle Size Warning tool to toggle Unity's AAB size check

## [1.1.4] - 2026-08-30

### Fixed
- add missing .meta files for Cleanup scripts and Runtime/Audio

## [1.1.3] - 2026-08-30

## [1.1.2] - 2026-08-30

### Changed
- Add Project Cleanup Hub window and aggregate cleanup tools

## [1.1.1] - 2026-08-22

### Fixed
- make UpdateChecker.CheckForUpdate internal so AboutWindow can call it

## [1.1.0] - 2026-08-22

### Added
- unify menus under Tools > Wagenheimer and add About window

## [1.0.8] - 2026-08-21

### Fixed
- add UpdateAvailableWindow to UnityUtils and pass correct package name

## [1.0.7] - 2026-08-21

### Fixed
- remove double semicolon from PackageDisplayName; add CHANGELOG meta

## [1.0.6] - 2026-08-21

### Added
- load first Build Settings scene when playing from bootstrap scene; add update checker

### Fixed
- move update checker menu under Tools > Wagenheimer > Unity Utils
- update checker raw URLs point to master branch

### Changed
- ci: skip existing tags when bumping version; resync version to 1.0.5
- docs: document bootstrap play-from-bootstrap behavior, update checker and CI versioning
- ci: add automatic version bump and changelog workflow

