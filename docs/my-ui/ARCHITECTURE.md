# Architecture and shared state

## Process roles

`Program.Main` starts the background tray engine by default. The engine is a WinForms `ApplicationContext` (`TrayApplication`) and owns hardware/profile application, tray icon, hotkeys, OSD, and engine workers. The WPF dashboard runs as a separate `Nitrous.exe --ui` process. The engine launches or restores that dashboard; the dashboard writes user choices to shared settings and notifies the engine when it needs to react.

`SettingsManager` stores shared preferences under the current user's `HKCU\Software\Nitrous` key. The engine and dashboard therefore see the same values without a service. Named mutexes protect single-instance and powercfg operations. Inter-process notifications use `Local\...` auto-reset events with `ThreadPool.RegisterWaitForSingleObject` / `WaitHandle.WaitAny`; senders open an existing event and signal it.

## Persistent keys relevant to the profile, shell, and setup work

| Key | Stored value and purpose |
| --- | --- |
| `UserProfiles` | JSON array of profiles: `Id`, `Name`, `PowerMode`, `BoostMode`, `RefreshHz`, `FanMode`, `FanPercent`, and `AutoOnAc`. |
| `ActiveProfileId` | ID of the profile currently selected. |
| `RefreshMode` | Refresh mode value. Legacy `Auto` is migrated once to `Fixed`. |
| `RefreshAcHz` | The migrated/global fixed refresh fallback in Hz; profile `RefreshHz` takes precedence when present. Applied independent of AC/battery. |
| `ShowTrayIcon` | Integer flag, default `1`; `0` hides the notification-area icon. |
| `SetupCompleted` | Integer flag, default `0`; `1` suppresses the first-run setup panel. |
| `SetupStartWithWindows` | Integer flag for the user's startup-task choice. |
| `StartMenuShortcutExe` | Executable path associated with the optional `Nitrous.lnk`; empty means no shortcut choice. Used to detect when the binary moved. |
| `Hotkey_Dashboard`, `Hotkey_CyclePower`, `Hotkey_CycleFan`, `Hotkey_ScreenSync`, `Hotkey_SoundSync`, `Hotkey_NextEffect`, `Hotkey_NvidiaApp` | Serialized key bindings for the dashboard and actions. Empty values leave a binding unset. These predate the profile/setup changes but are relevant to the engine/dashboard settings flow. |
| `WindowWidth`, `WindowHeight` | Saved dashboard dimensions in unscaled/base WPF units. Width/height are clamped to supported minimum and maximum values. |
| `WindowLeft`, `WindowTop` | Saved dashboard placement. The window checks visibility on startup and can reset the saved placement. |
| `IsPinned` | Boolean `Topmost` preference. |
| `UiScale`, `WindowOpacity`, `ShowScrollbars`, `CompactNav`, `SetupTab` | Dashboard scale, opacity, scrollbar, compact-navigation, and last-selected Setup tab preferences used by the shell. Included as related UI settings; they are not all new in this work. |
| `AppTheme` | `Dark`, `Light`, or `System`. |
| `AccentChoice`, `BackgroundChoice`, `SectionsChoice` | Dark/default theme's accent, window surface, and card surface choices. |
| `LightAccentChoice`, `LightBackgroundChoice`, `LightSectionsChoice` | Independent light-theme accent and surface choices. |
| `FontChoice` | Selected dashboard font family or `auto`. |
| `CornerStyle` | Shared `Rounded`, `Soft`, or `Square` shell shape preference. `SquareCorners` is read only as a legacy fallback. |
| WindowBackdrop | Saved Mica (default), Acrylic, or Solid dashboard material; high contrast temporarily forces Solid without replacing the saved selection. |
| WindowAnimationsEnabled | Interaction motion; enabled by default, user-disableable in Setup, and additionally subject to the Windows client-area animation preference. |
| PauseWhenHidden | Dashboard telemetry visibility gate; defaults to `1` and pauses sampling while the dashboard is minimized or hidden. |
| DashboardUpdateIntervalSeconds | Existing dashboard poller's tick period; allowed values are 1, 2, or 5 seconds, default `1`. |
| OverviewProcessesEnabled | Opt-in process list; working-set reads occur only while its Overview disclosure is expanded. |
| AllowSelfUpdate | Registry-only updater opt-in; self-update is allowed only when this value is exactly 1, default 0. |
| UpdaterLastManualNotice | Latest upstream tag and local timestamp used to limit the customized-build notice to once per version per local day. |

`ThemePalette.Build` also installs frozen semantic resources for the isolated dashboard rebuild: foreground/background, label and fill alpha levels, separator/elevated surface, semantic accent/link, warning/critical/success/caution, and dark-side classification. They are derived once per theme application from the existing resolved Nitrous theme and accent. The contrast resolver checks the required surfaces, adjusts HSL lightness while preserving hue/saturation when needed, and logs changed or unmet targets. Existing resources remain for current controls until later UI phases migrate their consumers.

`ThemeManager` applies the saved `WindowBackdrop` on the dashboard HWND with `DWMWA_SYSTEMBACKDROP_TYPE`: `MAINWINDOW` for Mica, `TRANSIENTWINDOW` for Desktop Acrylic, and `NONE` for Solid. The root uses translucent tinted brushes and a frozen static rim only when the backdrop is supported and DWM calls succeed; unsupported Windows or any failed call switches the root to an opaque fallback. Windows high contrast rebuilds all palette brush resources from `SystemColors`, uses opaque surfaces, and forces the DWM backdrop to `NONE` without changing the saved choice. The existing `OnAccentBrush` resource is used on filled controls so foregrounds follow `HighlightText` in high contrast.

The `AppFontFamily` resource preserves a selected font and, for Automatic, prefers installed `Segoe UI Variable Text` before the Windows message font. `AppDisplayFontFamily` similarly prefers `Segoe UI Variable Display` for title/display styles. Dashboard resource brushes now drive the shared static switch, slider, segmented, button, input/select, and group templates. Typography resources centralize the five reference size/line-height pairs without adding tracking or animation.

Profile JSON is normalized when loaded: IDs are repaired if invalid or duplicated, values are clamped, and only the first profile may own the AC auto-apply flag. The fixed-fan profile path writes both `CustomFanSpeedCpu` and `CustomFanSpeedGpu` and disables `IsCurveModeEnabled` so the curve loop does not override it.

## Tray quick-switch profile list and OSD flash

`TrayApplication` refreshes saved `UserProfile` entries inside its `ContextMenuStrip.Opening` handler (`RefreshProfileMenuItems`), marking the currently matched active profile with `✓` and disposing prior dynamic items on each open so no extra timer or GDI handles accumulate. Clicking an entry runs `ApplyUserProfileFromTrayAsync` under `_powerGate`, writes `ActiveProfileId` and profile settings, flashes `OsdForm.ShowUserProfile` (`PROFILE · <POWERMODE>` caption with the profile name title, using a bounded `_statusCards` cache), applies power mode, fan mode/fixed speed, optional CPU power limits, boost mode, fixed refresh rate, GPU OC/thermal/clock reassertion, refreshes the tray icon, and re-evaluates app profile rules.

## Named events

| Event | Receiver / owner | Sender | Purpose |
| --- | --- | --- | --- |
| `Local\Nitrous.TrayVisibilityChanged` | Tray engine | Dashboard | Re-read `ShowTrayIcon` and update the tray icon immediately. |
| `Local\Nitrous.ShowDashboard` | Tray engine | A duplicate engine launch in `Program` | Ask the already-running engine to show or launch the dashboard. |
| `Local\Nitrous.Quit` | Tray engine | Dashboard Quit button | Run shared engine cleanup; dashboard closes its own window. |
| `Local\Nitrous.QuitCommand` | Tray engine | `Program --quit` | Run shared engine cleanup and close dashboard windows for deployment. |
| `Local\Nitrous.AppearanceChanged` | Tray engine | Dashboard | Refresh the tray icon after an appearance choice changes. |
| `Local\Nitrous.HotkeyChanged` | Tray engine | Dashboard | Reload global hotkey registrations after edits. |
| `Local\Nitrous.AppProfilesChanged` | Tray engine | Dashboard | Reload app-rule process names and reevaluate profile ownership. |

These are event names, not permanent WMI subscriptions. The process watcher for app rules is a separate user-session component; WMI permanent subscriptions are not used.

## Graceful fan restore

The shared tray cleanup checks `LastFanMode` and `IsCurveModeEnabled`. Quiet/Medium fixed speed or a Medium curve triggers `AcerWmiManager.SetFansAsync(Auto)` after the curve task has stopped and the in-flight power apply has released its gate. If either bounded wait times out, cleanup logs and skips the Auto write to avoid a later custom-speed write racing with it. The saved fan preference remains intact for the next launch. Task Manager End task cannot run this restore.

## Finite interaction motion

`MotionAnimator` owns frozen animation templates and applies finite Opacity/RenderTransform animations only in response to user navigation or open actions. On the first rendered dashboard frame, the small page header fades/slides 4 px over 100 ms; this does not replay on minimize/restore. Page switches animate the incoming page with a short fade and 8 px vertical slide; the outgoing page collapses immediately. A single accent-wash pill moves beneath the selected rail button. Dashboard buttons and toggles lift by 1.25 px on hover over 120 ms, press down over 140 ms, and return over 160 ms. Selecting a different Quick Profile fades its tile from 86% to full opacity over 160 ms; reselecting the current tile does not flash. Profile tiles use this selection response in place of the generic press bounce. The page and pill motions share one finite burst. If the page-switch CPU segment exceeds 30 ms, any still-running pill motion is ended at the budget boundary and later page switches use a 120 ms template. Animations use the existing preference and `SystemParameters.ClientAreaAnimation`, detach at completion, and write final values directly. Software rendering remains enabled. `NITROUS_TRACE=1` enables per-motion process CPU logs; the serial burst guard starts no further motion after its 30 ms measured CPU budget until a 500 ms quiet interval.

## Registered startup task (reported by G)

The registered task is named `Nitrous`. G supplied its XML from his machine: it runs as the interactive user at `HighestAvailable`, has a logon trigger delayed 5 seconds, ignores new instances, has no execution-time limit, and does not stop on battery. `RestartOnFailure` is 3 attempts at a 1-minute interval. Its current action is `C:\Users\Gyan\nitrous-ui\bin\Debug\net10.0-windows\Nitrous.exe`.

The currently reported Debug action explains why normal rebuild output is locked and why startup measurements need a Release publish. G reports the stable install is running, but the task action has not yet been re-registered. In the installed app, enabling “Run on Startup” deletes and recreates the task using `Environment.ProcessPath`; the System page reads and displays the registered action path off the UI thread. Do not edit the registered task directly. A shortcut targeting `schtasks /run /tn "Nitrous"` could start the task at its elevated run level without a per-launch UAC prompt, but that launcher is not approved or built.

## Stable deployment

The root `deploy.ps1` self-elevates and first publishes Release `win-x64` framework-dependent single-file output into a cleaned sibling directory at `C:\Users\Gyan\Nitrous-Install\staging`, leaving the installed app running. Only after publish succeeds does it send `--quit` (falling back to `C:\Users\Gyan\Nitrous\app\Nitrous.exe` or the repo Debug exe during migration) and use `Win32_Process.ExecutablePath` to wait up to 60 seconds for every process under the stable install directory across sessions (plus the `--quit` helper path when migrating); on timeout it reports PIDs and does not force-stop them. It renames the installed exe to `Nitrous.exe.old-yyyyMMddHHmmss`, moves the staged exe into `C:\Users\Gyan\Nitrous-Install\app\Nitrous.exe` with up to five one-second retries, then starts it and verifies that the process from the stable path remains alive after three seconds. Post-shutdown failures restore the previous exe and attempt to start it. `-SkipStart` leaves the engine stopped by request. The task and registry are not edited. Shortcut repair follows the launched executable path; enabling “Run on Startup” in Setup > System deletes and recreates the task using the current process path.

The script records timestamped deployment steps in `C:\Users\Gyan\Nitrous-Install\deploy.log`, including staging output, quit result, start PID/path, rollback, and `engine downtime: X s`. Separating the target from `C:\Users\Gyan\Nitrous` prevents colliding on case-insensitive NTFS with the `C:\Users\Gyan\nitrous` clone. G's earlier 21:40 deployment failed because `GenerateBundle` could not delete the installed executable. A later diagnostic snapshot showed PID 18476 from the stable path, created at 21:40:14; this supports a process-relaunch possibility but does not establish the cause of the file error. Full supplied diagnostics are recorded in HANDOFF.

A temporary publish probe succeeded and emitted only `Nitrous.exe`, so no application content or native sidecar files were needed in that observed output. The publish is framework-dependent and still needs the .NET 10 Windows Desktop runtime available on the target machine. G reports that `deploy.ps1` completed on 2026-11-29 and the stable Release install is running. G reports the installed exe's `LastWriteTime` as 14:16:23, the engine as PID 25844 (no arguments, started 14:16:24), and the dashboard as PID 24636 (`--ui`, started 14:16:43). The two-process state is normal. G reports the PowerShell shell was already elevated, so no UAC prompt was expected. These are G-supplied runtime facts, not independently queried by the agent. The publish probe executable was not launched by the agent.

The deployment script preserves its timestamped log format and elevation messages. A publish failure occurs before `--quit`, so it leaves the installed app untouched. If the old executable is renamed and a later step fails, the script restores that file and attempts to start it. A fresh `.old-*` copy is retained for one hour so the new app's startup cleanup cannot remove the rollback copy before the three-second health check. `UpdateManager.CleanupOldFiles` scans both `.old` and `.old-*`, asks `Win32_Process` whether any process is using each path, and leaves candidates in place if the WMI query fails.

## Named mutexes

| Mutex | Owner / purpose |
| --- | --- |
| `Nitrous_SingleInstance_Mutex_Lock` | Ensures a single background engine instance. |
| `Nitrous_Dashboard_SingleInstance_Mutex_Lock` | Ensures a single dashboard process. |
| `Local\Nitrous_PowerCfg_Mutex` | Serializes Nitrous `powercfg` operations across processes. |

## Startup tracing and Task H closure

Task H is closed; G cancelled the startup baseline and 30-press protocol after reporting that startup speed is satisfactory. No dashboard-show optimization or startup measurements are requested. Keep the existing optional StartupTrace instrumentation and tools/measure-startup.ps1 unchanged. The trace is enabled only by NITROUS_TRACE=1, records Stopwatch tick deltas from Nitro-key detection through the dashboard first rendered frame, and adds no timer, polling, or resident thread; event subscriptions and formatting are skipped while disabled. Cold, warm, and already-visible state descriptions are retained only as optional reference, not an active test protocol. ReadyToRun remains an informational publish-size note, not an optimization task.

The UI rebuild is integrated into my-ui. Its replacement gates are static checks, a zero-error build, and G's post-deploy startup-feel judgment. If a phase is slow or broken, identify the matching phase commit and offer its exact git revert command before broad investigation.
## Rendering policy

`Program.RunDashboard` sets `RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly` deliberately. Its source comment says this avoids creating a GPU composition device. `AGENTS.md` also says never to wake a sleeping dGPU. Treat the current software rendering as intentional; do not enable hardware rendering or use bitmap caching as an optimization. On G's ANV15-41, a software-rendered animation would consume CPU. No dGPU wake or GPU usage was tested as part of this code review.

## Overview bento and telemetry

`ResponsiveBentoPanel` lays out the full-width Quick Profile and the Overview metrics row. At 900 DIP and above, a four-ring CPU/GPU/RAM/disk card sits beside the Network card; below 900 DIP the two cards stack. The immediate power/fan/refresh/TrueHarmony controls follow, and the temperature graph comes after them. At the 1120×600 default, the profile, metrics and default controls fit in the first view; the graph is below the fold. The header chip carries charge state, so there is no duplicate Battery tile. Window `SizeChanged` updates only panel columns and positions; there is no extra timer. Four ring geometries are frozen and rebuilt only when their integer percentage changes. Each uses an 80×80 coordinate space with a 72-DIP track; `Stretch=None` keeps the partial arc aligned with its track. CPU/GPU load and RAM/disk usage use accent/green below 80%, amber from 80%, and pink-red from 90%; the band drops with a 3-point hysteresis.

The GPU page has a name/architecture/state header, then six driver-backed statistic tiles in a three-column, two-row grid. Its 6-DIP bars show current core and memory clocks against NVML's reported maximum clocks, load as a percentage, power against the enforced limit (or driver maximum), VRAM used against total, and temperature against the active thermal target. Those two max-clock calls run inside the existing GPU-page telemetry pass and only after the existing D3 guard permits access. The larger power history card keeps the saved 2m/5m/15m selector and pointer readout. At 900 DIP and above the power chart sits beside the existing tuning card; below 900 DIP they stack, followed by the existing MUX/Advanced Optimus and vendor cards. While the GPU is asleep, the page shows the D3 state and hides the live-stat/chart cards; it does not poll or wake the GPU. All tuning, MUX, vendor, and Deep GPU Telemetry settings/actions remain the existing ones; R4 adds no setting.

The default window fallback is 1120×600 DIP and the minimum is 520×480 DIP. Previously saved window dimensions are still used when present. Offscreen captures can request taller preview sizes without changing runtime window limits.

Overview power mode, fan mode, display refresh, and TrueHarmony selectors are grouped in one card. The existing window size-change event arranges them in four columns at wide widths and a two-by-two layout below the compact breakpoint. The custom fan editor only occupies layout space after Custom is selected; its controls and curve-editor action remain nested in Fans. Changing the refresh selector applies immediately and updates `RefreshHz` on the active profile for the primary display (`0` for Auto); an external display selection remains per-monitor.

Setup > Theme has Appearance, Accent, and Resource Use cards. The support cards share the right column at widths of 900 DIP or more; below 900 DIP, Appearance, Accent, and Resource Use stack in one column. Existing Mode, Background, Sections, Font, UI scale, Corners, Temperature, scrollbar, compact-navigation, and opacity controls remain available. Accent selection and import/export remain bound to `ThemeManager` and `ThemeFileManager`; the Window material row stays hidden while the build is Solid-only. Dashboard Cards and Overlay/Tray remain full-width sections below the three theme cards. Resource Use exposes the existing process-list preference plus `PauseWhenHidden` and the 1/2/5-second dashboard interval. A missing `WindowAnimationsEnabled` value defaults to on; the preference and `SystemParameters.ClientAreaAnimation` must both permit motion. When Windows animations are off, Setup shows the system hint and startup logs `[motion] disabled` once.

The CPU/GPU history plots keep their 288×50 data coordinate system inside a `Viewbox`, which scales the complete plot consistently to the space available at the current window width. Pointer hover positions are mapped back to that coordinate system so the sample, crosshair and dots stay aligned. The temperature history is a bounded in-memory `Queue<HistorySample>` ring with 450 entries; its first sample follows the dashboard becoming visible, and the tray engine keeps no recorder. Two frozen series geometries are rebuilt on the existing dashboard tick to preserve separate CPU/GPU colors and independent legend toggles. The 2m/5m/15m selector slices this same current-session history. Navigation uses a shared horizontal strip below the 64-DIP title/header row; at narrow widths it shows compact icons and at larger widths it shows text labels. The former rail column is zero-width. Setup's Quit card places its description on a separate full-width row to prevent button overlap at narrow widths.

All pages share the `Nitrous` brand and detected laptop model in the top header. GPU and Lighting start directly with their controls; Setup starts with its category tabs. The app version is assigned to the muted footer in Setup and is not repeated in page headers. The DWM backdrop is forced to Solid while leaving the previously saved `WindowBackdrop` setting untouched; Setup > Theme hides the `Window material` row and keeps the Solid explanation note. Palette surfaces and the accent-to-white logo gradient are frozen and follow ThemeManager's current accent. `UpdateNavigationLayout` queues `SyncNavSelectionPill` at `DispatcherPriority.Loaded` so the pill tracks post-layout button widths and offsets across compact/wide switches.

Overview sampling runs in `DashboardViewModel.StartTelemetryPolling`, the dashboard's existing `PeriodicTimer`/`Task.Run` loop. `DashboardUpdateIntervalSeconds` changes that timer's period to 1, 2, or 5 seconds; RAM and native battery status update on each tick. Existing Acer WMI, battery WMI, and NVML reads retain their two-second minimum elapsed gates. System-drive usage is sampled every 30 seconds. Network interface counters are opt-in at two seconds; top-five process working sets are opt-in at three seconds and only read while the Network card's disclosure is expanded; a single asynchronous ping to the detected default gateway is opt-in at five seconds. `PauseWhenHidden` defaults on and makes the existing loop skip samples while the dashboard is hidden or minimized. There is no public-IP lookup, new recurring timer, or new `Task.Run` loop.

The Overview-only samplers require both the dashboard visibility/minimized gate and the Overview navigation page. Their optional toggles are saved in the existing settings registry and default to off. The existing one-second timer remains armed while hidden, but its visibility check skips sampler work. Ping is started from the existing telemetry loop and never blocks its hardware read path. Under `NITROUS_TRACE=1`, a 60-second `[overview]` record reports average sampler time and allocation per dashboard tick, including synchronous local sampling and ping kickoff. `tools/measure-idle.ps1` is local ignored tooling that samples dashboard CPU/working set/private bytes for 60 seconds and reads that trace record. It has not been run. Runtime sensor accuracy and visuals remain for G to review; the former 0.5 percentage-point CPU threshold is cancelled and is not an acceptance gate.

## Motion pack

MotionAnimator shares frozen opacity and TranslateTransform.Y keyframe timelines and creates per-open animation clocks for the profile editor and setup wizard. It listens to view-model open-state changes, so hiding or minimizing the dashboard does not replay entrances. Motion waits until after first ContentRendered, and is skipped when the user disables Animations or `SystemParameters.ClientAreaAnimation` is false; `SetButtonMotion` resets `TranslateTransform.Y` to rest rather than snapping when motion is disabled, and skips top-nav buttons so they stay aligned with `NavSelectionPill`. A missing `WindowAnimationsEnabled` preference defaults on and sets or clears `DWMWA_TRANSITIONS_FORCEDISABLED` only when both the user preference and Windows client-area animation setting permit motion. With `NITROUS_TRACE=1`, completed entrances log process CPU deltas; the serial 30 ms burst guard suppresses later motion after its budget. It adds no timer, loop, or dedicated worker. Completed clocks are detached. Runtime motion and DWM behavior remain for G's review after deployment; no startup baseline is required.
## Theme files and open-time mode selection

`ThemeManager` reads `HKCU\Software\Microsoft\Windows\DWM\ColorizationColor` when the dashboard starts and when Setup > Appearance opens; it falls back to `SystemParameters.WindowGlassColor` and then Nitrous violet. `AppTheme.DayNight` chooses light from 07:00 through 18:59 local time and dark otherwise, reevaluated only at startup or Appearance open. No schedule timer is used. The existing static dark/light preset tables remain the built-in presets.

`ThemeFileManager` parses `format: 1` JSON with a 64 KB maximum. It validates allowed root/color keys, rejects duplicate/unknown keys and unsupported formats, and accepts `#rgb`, `#rrggbb`, `#rrggbbaa`, comma-form `rgb()`, and comma-form `hsl()`. Imports are copied to `%LOCALAPPDATA%\Nitrous\Themes` using create-new semantics; duplicate IDs with different contents fail without replacement. Exports also use create-new semantics, so an existing destination is not overwritten. Import/export file operations start from Setup > Appearance buttons. The saved active import path lets the chosen theme return on a later launch. Imported colors flow through the existing frozen palette and contrast resolver; Windows high contrast ignores them while active and keeps system colors.


## Capture tooling

The existing screenshot entry point accepts a page name and width. Capture mode is read-only for settings: it bypasses settings saves and profile migration, skips NVML/GPU wake-up, avoids saving window geometry, and keeps screenshots outside the repository. It supports the dashboard overview, GPU, Setup System, Appearance, unsaved profile editor, and setup overlay at 520 px and 960 px. Overview and Setup/Appearance use available real local readings and saved preferences. The GPU page is a synthetic sleeping-D3 preview; the profile editor is an unsaved preview; and the setup overlay is explicitly opened with local first-run/default values. Unprivileged capture cannot verify elevated startup task or Acer service data. These screenshots demonstrate layout only, not runtime behavior on G's laptop.

Capture mode also accepts explicit `--height` and capture-only `--backdrop Mica|Acrylic|Solid` values. The mode is applied after the read-only settings flag and is never persisted. WPF render-to-bitmap does not include separate popup windows or the DWM material itself; backdrop captures are palette/layout previews.

The redesign header uses the existing active accent and frozen palette brushes. Two frozen radial accent glows sit behind the page content; the DWM caption-button strip remains clear. At 1020 DIP and wider, the navigation pill shares the 64-DIP header; below that, navigation uses the row below it, and below 640 DIP it shows icons only. The power chip uses the existing battery state/percentage and success or warning palette tokens.

The mockup's card, control, segmented, and toggle surfaces are palette-created frozen brushes derived from the currently selected card and accent. Card fill blends 6% to 2.5% white over that existing card color; controls use 6% white fill, 9% white border, and 10% white hover; segmented selection uses 10% white with a 55% accent ring. Shared toggles are 44×26 DIP with a 20 DIP white knob. ComboBoxes use the existing opaque popup brush. No new UI setting or sampler is introduced by the common control restyle.

## Opaque popup surfaces

`ThemePalette` composites the selected card color (using the existing Mica/Acrylic/Solid card opacity) over the window color to produce an opaque `PopupBgBrush`. The contrast resolver checks it against `TextStrongBrush` at 4.5:1; the resource is frozen through the palette's brush helper. High contrast maps it to the Windows control color. The dashboard ComboBox dropdown and ToolTips, plus the fan-curve ToolTips and graph tooltip, use this resource with `BorderSubtleBrush`. Popups live in separate WPF windows, so render-to-bitmap captures show the Appearance page but not an open dropdown or tooltip.

## Native caption buttons

The dashboard keeps `UseAeroCaptionButtons="True"` so Windows draws its caption controls. `ApplyGlass()` applies DWM attribute 20 (`DWMWA_USE_IMMERSIVE_DARK_MODE`) from the current theme before checking the Windows build, composition target, or debug-forced failure path. It logs each DWM attribute HRESULT with `[glass]`; theme/material changes call `ApplyGlass()` again. Unsupported systems and any failed DWM attribute still select the opaque root. The native caption controls are outside the WPF visual tree and cannot be checked in a render-to-bitmap capture.
