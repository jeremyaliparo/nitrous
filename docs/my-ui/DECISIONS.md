# Design decisions

These notes record choices made for the `my-ui` work. Hardware behavior is not inferred from a UI label; unsupported or unverified writes stay out of scope.

## Dashboard appearance

- **Decision:** Use a black-majority shell with white accents on a gradient, and route colors through the existing `ThemePalette` / `ThemeManager` system.
- **Alternatives rejected:** A second independent set of hard-coded colors or retaining the old dashboard shell. Those options would drift from saved themes and the selected option-one redesign.
- **Trade-off:** Theme changes must be expressed as palette resources; large dashboard XAML and code-behind remain costly merge points.

## Rebuild semantic palette

- **Decision:** Add semantic tokens to the existing `ThemePalette` using the selected foreground, background, and Nitrous accent. Keep the shipped violet `#B388FF` and saved user theme choices. Add the reference status/link defaults, dark/light alpha levels, frozen brushes, and a once-per-theme-application HSL contrast resolver.
- **Alternatives rejected:** Replacing Nitrous's accent default with the reference blue or adding an independent palette would discard current branding and saved preferences.
- **Trade-off:** Status/link tokens can be adjusted for readability and logged when the dashboard next applies a theme. In this phase the new resources are not consumed by controls, so the existing appearance remains unchanged.

## Window backdrop and high contrast

- **Decision:** Save one dashboard material choice as `WindowBackdrop` (Mica by default, Acrylic opt-in, Solid). Use the Windows DWM system backdrop values, static frozen rim, and tinted translucent palette brushes. Unsupported Windows versions or failed DWM calls use the existing opaque root fallback. Windows high contrast replaces palette brushes with system colors and forces Solid while preserving the user's saved material for later.
- **Alternatives rejected:** Custom blur effects, screen sampling, and shaders add rendering cost or complexity; leaving translucency active in high contrast can reduce legibility.
- **Trade-off:** The Acrylic selection requests DWM's Desktop Acrylic transient backdrop on the dashboard HWND; actual material appearance depends on Windows and must be checked on G's machine. The agent does not change Windows accessibility settings or deploy this branch.

## Typography and controls

- **Decision:** Keep the user's font selection, while Automatic prefers Segoe UI Variable Text and Display when installed. Add the reference type scale as shared resources, raise secondary text to 12 px and body text to 13 px, and update shared static templates to the Section 9 dimensions and semantic palette brushes.
- **Alternatives rejected:** Replacing the existing selectable font preference or introducing per-control animations would conflict with the saved appearance choice and the no-motion requirement for this phase.
- **Trade-off:** Larger text and 52×32 switches change the amount of content visible at 520 px. Build validation cannot establish layout fit; G should review the minimum and default widths after deployment.

## Finite interaction motion

- **Decision:** Extend the existing `MotionAnimator` with finite, code-created Opacity and RenderTransform animations. On first render, a small dashboard header fades/slides 4 px over 100 ms. Page changes give incoming pages a 180 ms fade/8 px slide, collapse the outgoing page immediately, and slide one accent-wash rail pill to the selected item over 200 ms. Dashboard buttons and toggles lift on hover, press down over 140 ms, and return over 160 ms. A different Quick Profile selection fades its tile from 86% to full opacity over 160 ms; this replaces the generic press bounce on those tiles. The page and pill share a serial motion burst. Use the existing default-on Animations preference and Windows client-area motion setting; detach completed animations and set final values directly.
- **Alternatives rejected:** Storyboards, timers, render-loop handlers, animated layout dimensions, or enabling hardware rendering. Those add persistent work or can wake the sleeping RTX 3050.
- **Trade-off:** Software-rendered page motion uses CPU. `NITROUS_TRACE=1` records process CPU per motion, and the serial burst guard stops starting additional animations after 30 ms of measured CPU. If a page switch exceeds 30 ms, remaining pill motion ends then and later page switches use 120 ms. Runtime cost on G's machine still needs his review.

## Profiles

- **Decision:** Store user profiles as a JSON list under `UserProfiles` and keep the selected profile ID in `ActiveProfileId`. A profile owns its selected refresh rate. The current profile model includes power mode, boost choice, refresh Hz, fan mode/speed, and an AC auto-apply flag.
- **Alternatives rejected:** One independent registry value for every profile field, or treating the current global power mode as the only profile. A JSON list keeps profile edits together and lets IDs survive renames.
- **Trade-off:** A malformed profile list falls back to a default profile; migration and normalization must preserve IDs and constrain duplicate AC rules.

## Refresh rate

- **Decision:** The profile owns one fixed refresh target on AC and battery. Existing `RefreshMode=Auto` is migrated once to a concrete rate, preferring the active profile, then current display rate, saved rate, and panel maximum.
- **Alternatives rejected:** A battery-only 60 Hz policy or per-app refresh rules. The chosen profile setting is predictable across charger changes, and upstream app rules currently control power/fans rather than refresh.
- **Trade-off:** The legacy `Auto` label is not a runtime battery policy after migration; existing installs may get their current rate converted to Fixed.

## Cross-process communication

- **Decision:** Use named, auto-reset events for immediate engine/dashboard notifications. The receiver waits on the handle; senders use `TryOpenExisting` and signal it.
- **Alternatives rejected:** Adding a periodic cross-process poll for every setting change. Events deliver changes promptly without adding another permanent worker. Existing hotkey/appearance fallback checks remain in the engine for resilience; this does not authorize adding new polling to Task H.

## WMI subscriptions

- **Decision:** Do not create permanent WMI event subscriptions.
- **Alternatives rejected:** Permanent subscriptions that run as SYSTEM outside the interactive user session. They are harder to manage and may be flagged by security software. Use user-session events or existing process watchers instead.

## Glass fallback

- **Decision:** When Windows is below build 22621, composition is unavailable, or a DWM call fails, use an opaque root brush.
- **Alternatives rejected:** Keeping a translucent root when the expected backdrop is unavailable. That could expose incorrect transparency or render inconsistently.

## Popup surfaces

- **Decision:** WPF popup content uses a frozen opaque `PopupBgBrush`. Build it by compositing the selected translucent card over the window color, then run the result through the contrast resolver against strong text at 4.5:1. Outline popup surfaces with `BorderSubtleBrush`; high contrast replaces the popup fill with the Windows control color.
- **Scope:** The ComboBox dropdown, ToolTips, and fan-curve graph tooltip use the resource. There are no WPF `ContextMenu` or `Menu` templates in these windows. WPF render-to-bitmap captures do not include popup windows, so runtime dropdown readability still needs G's confirmation.

## Native caption buttons

- **Decision:** Keep `UseAeroCaptionButtons="True"` and the Windows-drawn caption controls. Apply `DWMWA_USE_IMMERSIVE_DARK_MODE` from the current theme before every compatibility or DWM-failure fallback, and log each DWM attribute HRESULT with the `[glass]` prefix. Reapply through the existing theme/material change hook.
- **Verification limit:** WPF render-to-bitmap does not include DWM-drawn caption buttons. Their visibility under Solid, Mica, and Acrylic still needs G's live confirmation; do not add a second button set based only on a capture.

## Quit routes and cleanup

- **Decision:** All graceful engine exit routes call the shared `ExitCore` / `CleanupResources` path. It cancels engine work, stops lighting/firmware/key hooks, waits for in-flight CPU applies, restores the saved processor limits, and disposes tray, event, hotkey, OSD, process-watcher, and GPU-library resources. Graceful engine exits set code 0.
- **Route details:** Tray Exit cleans up and closes other Nitrous UI processes. The dashboard Quit button sends `Local\Nitrous.Quit`; the engine leaves that dashboard process alone and the dashboard closes itself. `--quit` sends `Local\Nitrous.QuitCommand`; the engine closes the dashboard before cleanup so deployment can wait for both processes, and the helper exits code 0. Session ending and updater callbacks use shared cleanup. Interactive Restart cleans up, starts `--updated`, and exits code 0.
- **Alternatives rejected:** One undifferentiated quit signal (which could kill the command helper or make the dashboard kill itself), or separate hardware cleanup implementations that could drift.
- **Fan behavior:** Shared graceful cleanup returns firmware fans to Auto when fixed Quiet/Medium speed or a Medium fan curve is active. It waits for the curve task and power gate; if either wait times out, it logs and skips the write to prevent a later custom-speed write racing with Auto. It leaves the saved fan preference unchanged. End task still cannot run this graceful restore.
- **Known limit:** Historical tray Exit does not reset GPU clock/thermal/charge limits or release Whisper mode.

## Startup shortcut and task

- **Decision:** The Start Menu shortcut targets the running executable and is repaired on engine startup when its saved target differs. The task is created from the executable path when the setup choice is applied.
- **Alternatives rejected:** Hard-coding the current development folder. It changes when the repository or publish output moves.
- **Trade-off:** G approved a dedicated sibling install path (`C:\Users\Gyan\Nitrous-Install\app`) so NTFS case-insensitivity does not collide with the `C:\Users\Gyan\nitrous` repo folder. After its first launch from `C:\Users\Gyan\Nitrous-Install\app`, G must toggle “Start with Windows” off then on so the task created from the running executable points to the new stable path. The live task must not be changed directly by the agent.
- **Alternatives rejected:** A UAC-free Start Menu shortcut that invokes `schtasks /run /tn "Nitrous"` is feasible because the reported task is `HighestAvailable`, but remains unapproved and unbuilt.

## Dashboard rendering

- **Decision:** Keep the dashboard on WPF software rendering. `Program.RunDashboard` explicitly selects `RenderMode.SoftwareOnly` to avoid a GPU composition device; `AGENTS.md` says never to wake a sleeping dGPU.
- **Alternatives rejected:** Hardware rendering for the proposed UI work. It adds GPU memory and cold-start cost, and can wake the RTX 3050 while the laptop is in hybrid graphics mode. A bitmap cache does not help a software-rendered UI.
- **Trade-off:** Animated frames use CPU rasterization. Motion is enabled by default, is user-disableable, and is judged by G after deployment; no startup/idle baseline is required.

## Stable deployment

- **Decision:** Publish the framework-dependent Release single-file app into a cleaned sibling staging directory before asking the current engine to quit. After successful publish, wait up to 60 seconds for all `Win32_Process` paths under the install directory across sessions. Rename the installed exe to a timestamped `.old-*` backup, move in the staged exe with five one-second retries, and verify the new path remains alive after three seconds. Never force-kill.
- **Failure recovery:** Before shutdown, publish failure leaves the live install untouched. After shutdown, any failed swap/start restores the `.old-*` backup and attempts to start the previous executable. Preserve new timestamped rollback copies for one hour so startup cleanup cannot delete them before the health check. `-SkipStart` intentionally leaves Nitrous stopped.
- **Alternatives rejected:** Publishing over the running installation, deleting the installed exe during bundle generation, and force-terminating processes. The 2026-11-29 incident showed direct publish can fail after shutdown and leave the engine stopped.
- **Trade-off:** G must still run the deployment script himself because it gracefully stops the current engine after the staged publish succeeds. The updated script has been syntax-checked but not executed.

## Performance and merge scope

- **Decision:** Keep the fan engine's existing timers and workers; Task H may not add timers, polling, resident processes, or extra threads beyond the existing pool. Keep edits to the large dashboard files small.
- **Alternatives rejected:** Adding recurring work or duplicating large UI structures for convenience. These raise idle cost and merge conflict risk.

## Updater policy

- **Decision:** `AllowSelfUpdate` is a registry-only opt-in that permits in-place download/replacement only when its value is exactly `1`; its default is `0` and there is no UI for it. The normal updater path is notify-only and tells users of this customized build to update by rebasing. Startup and tray checks share the same notice.
- **Notice cadence:** Keep one `HKCU\Software\Nitrous` value, `UpdaterLastManualNotice`, containing the latest notified tag and timestamp. Show the notice at most once for a version per local calendar day. Log updater activity with the `[updater]` prefix.

## UI rebuild gates

- **Decision:** G cancelled the startup baseline and the 30-press protocol. UI phases instead require static checks (frozen brushes; no new timers, `CompositionTarget.Rendering` handlers, packages/assemblies, `DropShadowEffect`, or `BlurEffect`; no completed animation clock left running), a build with 0 errors, and G's own startup-feel judgement after deployment.
- **Revert safety:** Keep each UI phase in its own commit. If G reports a slow or broken phase, identify that commit from history and offer its exact `git revert <hash>` command before broad investigation.

## Motion pack

- **Decision:** Motion is enabled by default, user-disableable through Setup > Appearance > Animations, and also disabled when `SystemParameters.ClientAreaAnimation` is false. Animate only opacity and a small vertical translation on user-opened profile/setup cards after the dashboard's first rendered frame. Share frozen timelines; do not add motion to telemetry or gauges.
- **DWM policy:** The same preference sets or clears `DWMWA_TRANSITIONS_FORCEDDISABLED` for the dashboard window.
- **Deviation:** The original phase commit defaulted motion off. G asked for a smooth app, so the merged behavior defaults on while keeping the Setup toggle and Windows motion preference.
- **Trade-off:** WPF runs in software-rendering mode, so each animated frame uses CPU. Motion reports per-animation process CPU only under `NITROUS_TRACE=1`; it suppresses later animations after a 30 ms measured burst budget. Every finite animation clock is detached on completion. Startup baseline comparisons are cancelled; the replacement UI gates apply.

## Theme files and day/night mode

- **Decision:** Reuse the existing constant dark/light preset tables. Add a Day / Night mode evaluated at launch and when Appearance opens (local 07:00–19:00 day), and refresh the Windows accent from the user's DWM registry value at those same user-visible entry points.
- **Theme file safety:** Use a local `format: 1` JSON schema with a 64 KB limit and explicit key/color validation. Import copies into the user's Nitrous Themes folder; import and export use create-new writes and never replace an existing file. The selected file is loaded on launch so the user's choice persists.
- **Alternatives rejected:** A recurring day/night timer, third-party color utility packages, accepting unknown JSON fields, and overwriting existing theme files.
- **Trade-off:** Imported colors still pass through the current palette's contrast resolver. Windows high contrast takes precedence over imported colors. Runtime rendering and filesystem behavior still need G's manual review; startup baseline collection was cancelled.

## Overview telemetry

- **Decision:** Reuse the dashboard's existing telemetry loop for the Overview cards. Set its existing timer to a one-second cadence for RAM sampling; preserve the established two-second Acer WMI, battery WMI, and NVML cadence with elapsed-time gates. Disk, network, process, and ping work run at their specified intervals only while the dashboard is visible on Overview.
- **Alternatives rejected:** Adding a second timer, polling loop, or `Task.Run` worker for each new card. Those create parallel work and make the dashboard's hidden/idle cost harder to control.
- **Trade-off:** The existing one-second timer remains armed while the window is hidden, though the visibility check skips sampler work. Opt-in network/process/ping cards default off. Gateway Ping sends one asynchronous probe to the detected default gateway and performs no public-IP lookup. The dashboard keeps its existing GPU telemetry path; these new cards do not add GPU reads or wake the RTX 3050.
- **Gate:** Startup measurements and the former 0.5 percentage-point sampler CPU threshold are cancelled. This phase follows the replacement UI gates: static checks, a zero-error build, and G's startup-feel judgement after deployment. Optional telemetry defaults remain off.

## Setup theme resource controls

- **Decision:** Keep Appearance, Accent, and Resource Use as the three primary Setup > Theme cards. Use the existing 900-DIP breakpoint: the support cards share a right column above it and stack below it. Keep Dashboard Cards and Overlay/Tray as full-width sections beneath them.
- **New preferences:** `PauseWhenHidden` defaults to enabled, and `DashboardUpdateIntervalSeconds` defaults to 1 with only 1, 2, and 5-second values. The interval changes `Period` on the dashboard's existing `PeriodicTimer`; no timer or worker is added. Process-list opt-in remains the existing `OverviewProcessesEnabled` setting, moved to Resource Use and still gated by the expanded disclosure.
- **Motion default:** A missing `WindowAnimationsEnabled` value means enabled. Saved values are preserved, and the effective setting still requires `SystemParameters.ClientAreaAnimation`. Windows-disabled motion produces a Setup hint and one startup `[motion] disabled` log entry.
