# Unity Utils

[![Buy Me a Coffee](https://img.shields.io/badge/Buy%20Me%20a%20Coffee-FFDD00?style=flat&logo=buymeacoffee&logoColor=000000)](https://buymeacoffee.com/wagenheimer)

A collection of lightweight, high-productivity Unity Editor and runtime utilities designed to streamline game initialization, prevent multi-scene singleton conflicts, and optimize project cleanliness.

Includes a modern **UI Toolkit Dashboard**, an automated **Bootstrap Diagnostic Checker** with one-click fixes, a comprehensive **Project Cleanup Suite**, and **Android App Bundle** optimization utilities.

---

## Key Features

- **Modern UI Toolkit Dashboard (`UnityUtilsHubWindow`)**:
  - Centralized, high-performance editor hub replacing legacy IMGUI windows.
  - Dark-slate design system with real-time metric cards, responsive status badges, and tabbed workflow.
- **Bootstrap Scene Kit & Diagnostic Checker**:
  - Additively loads persistent singletons (`AudioManager`, `GameManager`, UI canvases, etc.) as the game starts. In the Editor, pressing Play on any other Build Settings scene starts on the bootstrap scene first and then loads the open one, so its `Awake` already finds them.
  - Automatically handles playing directly from the bootstrap scene in Editor Play Mode by loading the first Build Settings scene additively.
  - **Diagnostic Checker (`BootstrapChecker`)**: Audits settings asset placement, scene presence on disk, Build Settings order (bootstrap must NOT be the first scene), and detects leaking prefabs in gameplay scenes with **One-Click Quick Fixes**.
- **App file log + DEBUG button (`AppFileLog`)**:
  - Starts by itself and writes every Unity log line to `persistentDataPath/logs/game-log.txt` (previous run kept as `game-log-prev.txt`), so a device session can be read after a crash.
  - Optional upload to the **AppDeployHub Forge**: create `Resources/Wagenheimer/AppLogSettings` (menu *Tools > Wagenheimer > Unity Utils > Debug Log > Create Settings Asset*), set the server URL and the upload key (`DeviceLogs__UploadKey` on the Forge). In Development Builds a small **DEBUG** button then opens a panel with *Send log to Forge* and *Auto-send when an error happens*. The Forge stores the file and raises a notification with a link.
  - **AppMemoryGuard**: logs a memory summary every 30 s in development builds and, on the OS low-memory warning, logs the numbers and unloads unused assets.
  - Store builds are untouched: the button and upload are off unless `allowInReleaseBuilds` is ticked.
- **Toast and BusyOverlay**: code-built UI, no prefab. Toast.Show(message) is a non-blocking bottom message; BusyOverlay.Show(text) / BusyOverlay.Hide() dims the screen with animated dots and blocks taps (self-hides after 70 s).
- **Unity upgrade assistant** (Project Cleanup): re-saves assets below the supported format version, moves models off the removed External material location and lists upgrade problems that need manual work. Commit before running its fixes.
- **Project Cleanup Suite**:
  - **Audio Listener Cleaner**: Removes duplicate `AudioListener` components across scenes and prefabs, enforcing a single persistent listener.
  - **Missing Script Cleaner**: Detects and strips missing MonoBehaviour script references across all scenes and prefabs. It also finds the ones that live on no GameObject, which Unity reports at runtime as `Game Object '<null>'`: ScriptableObjects whose class is gone (old SDK settings in `Resources`, Preloaded Assets), StateMachineBehaviours and Timeline clips. Fix moves orphaned ScriptableObject assets to the trash and cleans Preloaded Assets; sub-assets inside controllers and timelines are listed for manual review.
  - **TextMesh Pro CanvasRenderer Cleaner**: Strips redundant `CanvasRenderer` components attached to world-space `TextMeshPro` objects.
  - **TextMesh Pro TextContainer Cleaner**: Removes obsolete `TMPro.TextContainer` components left over from legacy TMP packages.
  - **Animator Transition Auditor**: Audits and auto-repairs invalid animator state transitions missing exit times or conditions.
  - **Legacy Component Modernizer**: Re-serializes scenes, prefabs and legacy plugin importers using the active Unity engine format.
  - **Unused Codeless IAP Button Cleaner**: Strips empty, disconnected `IAPButton` components (active when `com.unity.purchasing` is installed).
- **Third-Party Asset Slimmer (`ThirdPartySlimmerView`)**:
  - **GUID-based usage audit** resolving `m_Script`/`m_Shader` references across scenes, prefabs and materials, while ignoring the pack's own Examples/Doc content so bundled demos do not make everything look "used".
  - **Slim In-Place**: deletes unused scripts, shaders and `Resources` assets, relocates editor-only inspector resources from `Resources/` into `Editor/Resources/` (out of the build), and can drop Examples/Doc/ExtraShaders folders.
  - **Extract Used Only**: relocates the referenced subset to `Assets/ThirdParty/<Pack>-Slim` with asset GUIDs preserved and removes the original pack.
  - **URP Shader Port**: rewrites used Built-in shaders to URP in place, keeping shader names and GUIDs; classic vertex/fragment shaders are converted mechanically and legacy surface shaders are transpiled with a manual-review flag. Originals are backed up for one-click restore.
  - Ships with a built-in 2DxFX profile and auto-detection.
- **Mobile Optimizer (`MobileOptimizerView`)**: audits the textures, audio clips and Android settings that actually ship in the build (Build Settings scenes + `Resources`, via the dependency graph) against mobile best practices, with per-item fixes and "Fix All Safe":
  - **Textures**: crunch on mobile (decompressed on the CPU at load time), missing Android/iOS overrides (project default, often legacy ETC), textures above the max size (512/1024/2048), sprites with mipmaps. Fix: ASTC 6x6 colour / 5x5 normal maps / 4x4 UI, no crunch, size only lowered.
  - **Sprite Atlas sources**: textures packed into any Sprite Atlas under `Assets/` (V1 `.spriteatlas` and V2 `.spriteatlasv2`; folder packables expanded recursively) that are still compressed on the default platform or an overridden one. The atlas compresses its own pages, so the source must use compression None (Unity warns otherwise). Fix: compression None on the default platform and every overridden platform, in one reimport batch. Atlas sources are left out of the ASTC rules above.
  - **Audio**: clips without a mobile override, long clips (>= 20 s) not streaming, Decompress On Load above ~1 MB. Fix: Vorbis, Streaming + Load In Background for long clips, Compressed In Memory at 22 kHz for SFX.
  - **Android project**: Texture Compression Formats containing ETC1 (fix: ASTC + ETC2) and ARMv7 (reported as Info, fix asks for confirmation).
  - Built-in best-practices guide explaining every rule.
- **Pooling System (PoolManager replacement)**:
  - Source-compatible `SpawnPool` / `PrefabPool` / `SpawnManager.Pools` API with O(1) lookups, FIFO/LIFO reuse and allocation-free delayed despawn/audio/particle scheduling.
  - UI Toolkit `SpawnPool` inspector with per-prefab cards, validation and live counters, plus a runtime `PoolDebugOverlay` (`F8`) with search, Despawn/Trim actions and a copyable report (the runtime overlay requires `com.wagenheimer.debugkit` (`https://github.com/wagenheimer/UnityDebugKit.git#v1.0.0`)).
  - **Automatic legacy migration** from Path-o-logical PoolManager: detects `SpawnPool`/`PreRuntimePoolItem` components, preserves serialized data, rewrites `using PathologicalGames;`, moves the old plugin out of `Assets`, and keeps a full backup with one-click restore.
- **Android App Bundle Size Warning Tool**:
  - Inspects and toggles Unity's built-in 200 MB App Bundle size validation warning (`Player Settings > Other Settings > Warn about App Bundle size`) directly from menus or automated CI build scripts.
- **Runtime Optimization Helpers**:
  - `SingleAudioListener`: Enforces a single active AudioListener at runtime across additively loaded scenes.
  - `CLZF2`: Zero-dependency, high-speed LZF byte compression and decompression routines.
  - `DebugConsoleOverlay`: Reusable in-game **UI Toolkit console** that captures everything logged through `Debug.Log`/`LogWarning`/`LogError`/exceptions. Level filters (Log/Warning/Error), per-entry stack traces (click to expand), Clear/Copy, scroll with auto-tail, and a hotkey (default `F9`). It is a page of the shared DebugKit window and requires `com.wagenheimer.debugkit` (`https://github.com/wagenheimer/UnityDebugKit.git#v1.0.0`); without it the component compiles and does nothing. Auto-initializes in the Editor and Development Builds.

---

## Installation

### Via Unity Package Manager (Git URL)

1. Open Unity and navigate to **Window > Package Manager**.
2. Click the **+** button in the top-left and select **Add package from git URL...**.
3. Enter:
   ```
   https://github.com/wagenheimer/UnityUtils.git
   ```
4. To target a specific version tag, append `#vX.Y.Z` (use a tag from the [Releases](https://github.com/wagenheimer/UnityUtils/releases) page).

### Package Hub Integration

UnityUtils integrates directly with [UnityPackageHub](https://github.com/wagenheimer/UnityPackageHub). You can check for updates anytime via:
```
Tools > Wagenheimer > Unity Utils > Check for Updates...
```

---

## Dashboard Overview

Open the central UI Toolkit dashboard via **`Tools > Wagenheimer > Unity Utils > Dashboard...`**.

The dashboard opens on the last tab you used. A sidebar groups the modules:

```
┌──────────────────┬─────────────────────────────────────────────────────┐
│ Overview         │  Overview: one tile per module with its state       │
│ SETUP            │  ┌ Bootstrap ──────────┐ ┌ Mobile Optimizer ──────┐ │
│   Bootstrap      │  │ ✓ Set up correctly  │ │ ⚠ 3 warning(s)          │ │
│   Pooling        │  │ [Open]              │ │ [Open]                  │ │
│   Debug Log      │  └─────────────────────┘ └─────────────────────────┘ │
│ CLEAN            │  ┌ Build Report ───────┐ ┌ Debug Log ──────────────┐ │
│   Project Cleanup│  │ Android · 142 MB    │ │ Upload configured       │ │
│   Third-Party    │  └─────────────────────┘ └─────────────────────────┘ │
│ OPTIMIZE         │                                                     │
│   Mobile         │                                                     │
│   Build Report   │                                                     │
│   Android        │                                                     │
│ TOOLS            │                                                     │
│   Find References│                                                     │
│   About & Updates│                                                     │
└──────────────────┴─────────────────────────────────────────────────────┘
```

- **Overview**: Bootstrap quick check, last Mobile scan, last build and log settings, with a button to each module.
- **Debug Log**: AppLogSettings status and editor, log files on this machine, live memory line from AppMemoryGuard.
- **Build Report**: last player build (`Library/LastBuild.buildreport`): result, size, size by asset type, heaviest assets (filter, ping), slowest steps.
- **Find References**: everything that points at an asset (dependencies, GUID in any text file, name in code/data). Also **right-click an asset ▸ Find References (Unity Utils)**.
- Every diagnostic list (Bootstrap, Mobile) uses the same rows: grouped by category, affected assets listed (click to select), **Show** and named fix buttons, and **Fix Everything…** with a preview and *Apply all* / *Safe only*.

### 1. Bootstrap & Diagnostics
- **Automated Diagnostic Rules**:
  - `BootstrapSettings Asset Location`: Verifies placement inside a `Resources` directory (`Assets/Resources/Wagenheimer/BootstrapSettings.asset` or `Assets/Resources/BootstrapSettings.asset`).
  - `Scene File Verification`: Confirms the target scene file exists on disk.
  - `Build Settings Validation`: Validates that the bootstrap scene is present and enabled, and **fails (Error)** if it is the first scene: it must come *after* your startup scene so `BootstrapLoader` attaches it additively instead of showing a camera-less black scene. The Fix button reorders it automatically.
  - `Prefab References`: Checks for empty or null entries in the persistent prefabs array.
  - `Scene Leak Detection`: Scans all gameplay scenes to find and strip accidental duplicates of persistent prefabs.
- **One-Click Quick Fixes**:
  - Instant creation of `BootstrapSettings.asset`.
  - Automatic insertion and reordering of the bootstrap scene into `EditorBuildSettings`.
  - Batch removal of lingering persistent prefabs across all other scenes.

### 2. Project Cleanup Suite
- **Full Project Audit**: Executes all diagnostic scanners with a single click. The checks that open every scene and prefab
  (duplicate AudioListeners, missing scripts, TextMesh Pro, unused IAP buttons) share **one pass**, so each scene is opened once.
- **Grouped checks**: cards are grouped in collapsible sections (Problems Unity Reported, Scenes & Prefabs, Unity Upgrade,
  Project Weight, Third-Party Packs, Source Code); each section title shows its issue count and clean sections start collapsed.
- **Results survive**: scan and fix results are saved in `Library/UnityUtils/CleanupState.asset`, so switching tabs, a
  domain reload or an Editor restart no longer loses them. Script reloads are held until a running task ends. A fix whose
  scan data was lost scans that check again first instead of failing.
- **Fix All Recommended**: one list with every fix; opt-in fixes (they move, delete or rewrite files) start unticked.
- **Report for people and agents**: every scan and fix rewrites `Library/UnityUtils/CleanupReport.md` and `.json`
  (diagnosis, affected assets, fix, last fix result, exact next commands). **Open Report** shows it.
- **Legacy Safe Area → Unity Safe Area** (Unity 6.6+ / uGUI 2.6+): finds Notch Solution `SafePadding`, Lean `LeanSafeArea` and
  `PinToSafeArea`, and switches the ones that map exactly to `UnityEngine.UI.SafeArea` (backed up to
  `Library/UnityUtilsSafeAreaMigrationBackup` first). Anything that would not look the same stays as it is and is listed with
  the reason: partial influence, flip padding, one-sided "Balanced", custom Lean ranges, a parent that does not fill the
  screen, layout components, code or fields that use the old component, prefab overrides of it, or edges that Unity's Safe Area
  would rotate differently in an orientation the game allows. When a project opens with old components, a dialog offers the
  switch (once per session; "Don't ask" per project). Check the converted screens in the Device Simulator afterwards.
- **Automation (AI agents, CI)**: see [docs/AI_CLEANUP.md](docs/AI_CLEANUP.md) — Unity CLI commands
  (`unity command unityutils cleanup-scan`) and `-executeMethod` entry points, all without dialogs.
- **Dedicated Cleaner Modules**: Individual cards with granular actions for active scenes, all scenes, or project prefabs.
- **Unity Upgrade Warnings**: reads the warnings Unity prints when the project opens (from the Editor log) and fixes what it safely can:
  - ProjectSettings saved below the supported version (for example `AudioManager`, `DynamicsManager`) are re-saved.
  - Deprecated packages are replaced (`com.google.external-dependency-manager` → `com.unity.external-dependency-manager`) or
    removed (`com.unity.analytics`, `com.unity.services.cloud-diagnostics`) only when no other package depends on them and no
    script under `Assets` still uses them; what they pulled in (for example `com.unity.services.analytics`) stays in the manifest.
  - Old External Dependency Manager copies under `Assets` are deleted when the package is installed.
  - Blocked items say why (for example "required by com.google.play.core"); the Input Manager deprecation is reported, not changed.

### 3. Third-Party Slimmer
- **Usage Audit**: set the package root (auto-detected for 2DxFX) and run a GUID-based audit that reports used vs. unused scripts, shaders and `Resources` assets, plus the reclaimable build footprint.
- **Slim In-Place**: confirmation-gated deletion of unused assets, moving editor-only resources out of the build, and optional removal of Examples/Doc/ExtraShaders folders.
- **Extract Used Only**: moves the referenced subset to `Assets/ThirdParty/<Pack>-Slim` preserving GUIDs and deletes the original pack.
- **URP Shader Port**: rewrites used Built-in shaders to URP in place, preserving shader names and GUIDs, with automatic backup and restore.

### 4. Mobile Optimizer
- Choose platforms (Android / iOS) and the max texture size, then **Scan Build Assets**.
- Each finding lists the affected assets and why it matters; **Fix** applies it through the importer API (SaveAndReimport), **Fix All Safe Issues** applies every warning/error (Info items such as ARMv7 stay manual).
- Measure on a device afterwards: scene load time and memory (Memory Profiler).

### 5. Pooling & Migration
- **Runtime Pools**: live pool/prefab counters while playing, with Despawn All and Trim actions.
- **Legacy PoolManager Migration**: scan, preview and migrate the Path-o-logical PoolManager. Components keep their serialized prefab/preload/limit/cull settings; scripts get the new namespace; the old plugin folders are moved out of `Assets`.
- **Backups**: every changed file and removed folder is copied to `Library/UnityUtilsPoolMigrationBackup/<timestamp>`; restore from the dashboard.
- **Settings**: create `Assets/Resources/Wagenheimer/SpawnManagerSettings.asset` to configure log level, legacy messages, the runtime overlay and auto-created pool defaults.

Runtime usage is intentionally familiar:

```csharp
SpawnManager.Pools["level"].Spawn(prefab, position, rotation);
SpawnManager.Pools["level"].Despawn(instance, 2f);

// Optional: no reflection, no BroadcastMessage
public class Bullet : MonoBehaviour, IPoolable
{
    public void OnSpawned(SpawnPool pool) { }
    public void OnDespawned(SpawnPool pool) { }
}
```

The runtime overlay is toggled with `F8` (configurable) and can be created manually with
`PoolDebugOverlay.CreateOverlay()`. The overlay is a page of the shared DebugKit window and requires
`com.wagenheimer.debugkit` (`https://github.com/wagenheimer/UnityDebugKit.git#v1.0.0`); without it the component compiles and does nothing.

#### Hiding every Wagenheimer debug overlay at once

For screenshots, trailers or store captures, **Tools ▸ Wagenheimer ▸ Debug Overlays** (Package Hub) turns off
every Wagenheimer overlay together (POOLS, console, RATE, SOCIAL, TRACK, ADS, BUILD, IAP):

- **Hide All Debug Overlays**: hides them in Play Mode right away (PlayerPrefs key `Wagenheimer.DebugOverlays.Hidden` = 1);
  untick it and they come back. Game code can do the same with `Wagenheimer.DebugKit.DebugKit.SetHidden(true)`, also in a development build.
- **Strip From Builds (current platform)**: adds the `WAGENHEIMER_NO_DEBUG_OVERLAYS` scripting define, so no overlay is created
  at all, in the Editor or in builds.

Without Package Hub, set that key or define yourself. This overlay's own settings keep working; the shared switch only adds an "off".

### 5. Android & Tools
- **App Bundle Size Warning**:
  - View current state (`ENABLED` / `DISABLED`) and validation threshold (e.g. 200 MB).
  - One-click toggling and scriptable API:
    ```csharp
    Wagenheimer.UnityUtils.Editor.AabSizeWarningTool.SetEnabled(false);
    ```
- **SingleAudioListener & CLZF2**: Documentation and direct links to runtime utilities.

### 6. About & Updates
- Installed version display, release notes, license, and direct update checks via `PackageHubWindow`.

---

## Menu Reference

All commands are grouped under **`Tools > Wagenheimer > Unity Utils`**:

| Menu Command | Description |
|---|---|
| **Dashboard...** | Opens the dashboard on the last tab used (Overview the first time). |
| **Bootstrap > Run Diagnostic Checker...** | Opens the dashboard directly to the Bootstrap tab. |
| **Bootstrap > Create Settings Asset** | Creates a default `BootstrapSettings.asset` in `Resources/Wagenheimer/`. |
| **Bootstrap > Create or Rebuild Bootstrap Scene** | Generates/repopulates the bootstrap scene with configured persistent prefabs. |
| **Bootstrap > Remove Persistent Prefabs from Other Scenes** | Scans all non-bootstrap scenes and strips duplicated persistent singletons. |
| **Bootstrap > Remove Persistent Prefabs from Active Scene** | Strips persistent singletons from the currently open scene. |
| **Debug Log > Open Debug Log...** | Opens the Debug Log tab. |
| **Debug Log > Create Settings Asset** | Creates `Resources/Wagenheimer/AppLogSettings.asset` (log upload to the AppDeployHub Forge). |
| **Cleanup > Open Project Cleanup...** | Opens the Project Cleanup Suite in the dashboard. |
| **UI > Migrate to Unity Safe Area** | Switches old safe-area components to Unity's Safe Area (asks first; backs up scenes and prefabs). |
| **UI > Check Safe Area (dry run)** | Lists what the migration would convert and what needs a manual change, without changing anything. |
| **Third-Party > Open Third-Party Slimmer...** | Opens the Third-Party Asset Slimmer dashboard tab. |
| **Optimization > Open Mobile Optimizer...** | Opens the Mobile Optimizer dashboard tab. |
| **Optimization > Open Build Report...** | Opens the Build Report tab (last player build). |
| **Find References...** | Opens the Find References tab. Also: Project window right-click ▸ **Find References (Unity Utils)**. |
| **Android > App Bundle Size Warning > Disable** | Disables Unity's AAB size warning. |
| **Android > App Bundle Size Warning > Enable** | Enables Unity's AAB size warning. |
| **Android > App Bundle Size Warning > Toggle** | Toggles the AAB size warning state (shows checkmark). |
| **Android > App Bundle Size Warning > Log Status** | Prints current AAB threshold and status to the Console. |
| **About Unity Utils...** | Opens the About tab. |
| **Check for Updates...** | Opens PackageHub to check for new releases. |

---

## Runtime Usage

### Bootstrap Scene Kit (`BootstrapLoader`)

`BootstrapLoader` uses Unity's `[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]`. It requires zero code in your gameplay scenes:
1. Create `BootstrapSettings` via `Tools > Wagenheimer > Unity Utils > Bootstrap > Create Settings Asset`.
2. Assign your persistent prefabs (e.g. `AudioManager`, `GameManager`, `UIManager`).
3. Click `Create or Rebuild Bootstrap Scene`.
4. Run your game! Whenever any scene is played, the bootstrap scene is automatically loaded additively before any object awakens.

### SingleAudioListener

Add `SingleAudioListener` to your persistent camera or audio manager GameObject:
```csharp
using Wagenheimer.UnityUtils;

// Automatically disables competing AudioListeners when new scenes load additively.
```

### Fast Compression (`CLZF2`)

```csharp
using Wagenheimer.UnityUtils;

byte[] rawData = GetSaveDataBytes();
byte[] compressed = CLZF2.Compress(rawData);

byte[] decompressed = CLZF2.Decompress(compressed);
```

---

## Requirements

- **Unity**: 2021.3 LTS or higher.
- **Dependencies**:
  - `com.unity.textmeshpro` (3.0.6+)
  - `com.wagenheimer.packagehub` (optional, auto-bootstrapped for updates)
  - `com.unity.purchasing` (optional, for Codeless IAP button cleanup)

---

## Scan Scope

The Code Modernizer (Cleanup Suite → Source Code) and the Bootstrap check for single-mode scene loads only read the
project's own scripts: the shared scan scope in **Project Settings → Wagenheimer → Scan Scope** (Package Hub 1.7+).
Typing a folder in the Code Modernizer's *Folder* field overrides it for that tool; leave it empty to use the shared scope.
Third-party scanners and the pool migrator stay project-wide on purpose.

## License

MIT © [Cezar Wagenheimer](https://github.com/wagenheimer)

---

### Wagenheimer Unity ecosystem

[Package Hub](https://github.com/wagenheimer/UnityPackageHub) ·
[Unity Utils](https://github.com/wagenheimer/UnityUtils) ·
[Build Pipeline](https://github.com/wagenheimer/UnityBuildPipeline) ·
[Cloud Save](https://github.com/wagenheimer/UnityCloudSave) ·
[Rate Control](https://github.com/wagenheimer/UnityRateControl) ·
[IAP Helper](https://github.com/wagenheimer/UnityIAPHelper) ·
[LevelPlay Helper](https://github.com/wagenheimer/UnityLevelPlayHelper) ·
[Native Social](https://github.com/wagenheimer/UnityNativeSocial) ·
[Rewired Helper](https://github.com/wagenheimer/RewiredHelper) ·
[Timeline Typewriter](https://github.com/wagenheimer/UnityTimelineTypewriter) ·
[Tk2d Porter](https://github.com/wagenheimer/UnityTk2dPorter) ·
[Tracking](https://github.com/wagenheimer/UnityTracking) ·
[I2 Localization](https://github.com/wagenheimer/UnityI2Localization)

Explore every project at **[wagenheimer.com/opensource](https://wagenheimer.com/opensource)**.
