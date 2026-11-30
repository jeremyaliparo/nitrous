# Nitrous `my-ui` work log

## 2026-11-30 — R6: record the existing motion polish

- **What and why:** Audited `git log` as requested. The page switch, active navigation pill, hover and press feedback, first-open reveal, Quick Profile selection, CPU burst cap, and horizontal top-nav alignment were already committed on `my-ui` (`e0907a5`, `083a64a`, `95ac888`, `479ee1f`, `b713aad`, `971e400`, `005c00f`, `a61c175`). R5 enables the missing Animations preference by default while preserving Windows motion settings. R6 adds no duplicate motion code or animation clock.
- **Files:** `docs/my-ui/HANDOFF.md`, `UI-REBUILD.md`, and this changelog.
- **Verified:** The history audit confirms all requested interaction pieces are on `my-ui`. R5's source build (0 errors, 2 `NU1900` restore-source warnings), static checks, and 1040×820/1120×600 captures apply because R6 changes documentation only; no unchanged-code build or duplicate capture was run.
- **Not verified:** Animation timing, CPU feel, and visual behavior on G's deployed laptop. G should check the interaction list in `TESTING.md` after deployment. No running process or setting was changed.

## 2026-11-30 — R5: complete Setup > Theme

- **What and why:** Arranged Theme into Appearance, Accent, and Resource Use cards. At 900 DIP and above, Accent and Resource Use share the second column; below 900 DIP the three cards stack. Kept theme colors wired through the existing theme system and left Window material hidden in the Solid-only build. Moved the existing process-list preference into Resource Use, where its reads remain gated by the expanded Overview disclosure. Added `PauseWhenHidden` (default on) and `DashboardUpdateIntervalSeconds` (1, 2, or 5 seconds; default 1) using the dashboard's existing poller and `PeriodicTimer`. Missing `WindowAnimationsEnabled` now defaults on; saved values are preserved, and Windows client-area animation settings remain respected. When Windows motion is disabled, Setup shows the requested hint and startup logs `[motion] disabled` once. Added a capture-only target to center the narrow Accent and Resource Use cards for review.
- **Settings inventory:** Existing: Mode, Background, Sections, Font, UI scale, Corners, Temperature, accent choices, theme import/export, Animations, and process-list opt-in. New: Pause when hidden and update interval. Both new settings are user-visible and connected to real dashboard behavior.
- **Files:** `app/Ui/DashboardViewModel.cs`, `app/Ui/NitrousDashboard.xaml`, `app/Ui/NitrousDashboard.xaml.cs`, `app/Ui/Motion/MotionAnimator.cs`, and `docs/my-ui/HANDOFF.md`, `ARCHITECTURE.md`, `DECISIONS.md`, `TESTING.md`, `UI-REBUILD.md`, and this changelog.
- **Verified:** `dotnet build app\Nitrous.csproj --no-restore -o C:\Users\Gyan\Documents\Codex\Nitrous-Captures\R5-build` succeeded with 0 errors and 2 `NU1900` restore-source warnings. Static scan found no `DropShadowEffect`, `BlurEffect`, `Storyboard`, or `CompositionTarget.Rendering`; no package/project-reference change, brush, timer, loop, or assembly was added. The existing `PeriodicTimer` now has a configurable period. `RenderMode.SoftwareOnly` remains set, finite animations retain completion cleanup, and `git diff --check` passed.
- **Captures:** `C:\Users\Gyan\Documents\Codex\Nitrous-Captures\R5-theme-1040x820.png`, `R5-theme-1120x600.png`, `R5-theme-960x820.png`, `R5-theme-520x820.png`, `R5-theme-520x820-resources.png`, `R5-theme-520x1100.png`, and `R5-theme-520x820-bottom.png`. The exact 1040×820 and 1120×600 redesign captures are included. Captures show local settings, not G's installation; the model header reads `Unknown System` and no hardware telemetry is used. The 520-DIP resource capture confirms Accent and Resource Use stack below Appearance and remain readable at narrow width.
- **Not verified:** Runtime setting persistence, live pause/resume and interval changes, the Windows-disabled hint on a machine with client-area animation off, or G's 520/960-DIP behavior after deployment. No deployment, registry edit, task change, or live-process action was performed.

## 2026-11-30 — R4: redesign the GPU page

- **What and why:** Rebuilt the GPU page around a name/architecture/state header, six driver-backed tiles with 6-DIP bars, a larger power history chart, and the existing GPU tuning card at the right on wide layouts. At widths below 900 DIP the power chart and tuning card stack. Existing MUX, Advanced Optimus, vendor-tool, profile tuning, and Deep GPU Telemetry behavior remain wired. NVML maximum clock readings are gathered within the existing awake GPU telemetry pass so the two clock bars have real denominators; the existing D3 guard still prevents initialization or wake. Capture-only GPU sample data is labeled in the header and never used in the running app.
- **Window size correction:** While checking the required capture sizes, the code fallback was found to disagree with the recorded redesign dimensions. The default fallback is now 1120×600 DIP with a 520×480 minimum; existing saved dimensions are still honored. Capture-only sizing can render an explicit 820-DIP height.
- **Settings inventory:** Existing: Manage GPU tuning; per-profile core offset, memory offset, thermal limit, and clock cap; 2m/5m/15m power chart span; Deep GPU Telemetry; MUX/DDS/vendor actions. New settings: none.
- **Files:** `app/Managers/NvidiaGpuManager.cs`, `app/Ui/DashboardViewModel.cs`, `app/Ui/NitrousDashboard.xaml`, `app/Ui/NitrousDashboard.xaml.cs`, `app/Ui/UiCapture.cs`, and `docs/my-ui/HANDOFF.md`, `ARCHITECTURE.md`, `TESTING.md`, `UI-REBUILD.md`, and this changelog.
- **Verified:** Build succeeded with 0 errors and 3 `NU1900` restore-source warnings to `C:\Users\Gyan\Documents\Codex\Nitrous-Captures\R4-build`. Static checks found no `DropShadowEffect`, `BlurEffect`, `Storyboard`, `CompositionTarget.Rendering`, added timer/task loop, or project/package change; preview geometries are frozen and `RenderMode.SoftwareOnly` remains. `git diff --check` passed. Synthetic preview captures are `C:\Users\Gyan\Documents\Codex\Nitrous-Captures\R4-gpu-520x600.png`, `R4-gpu-960x820.png`, `R4-gpu-1040x820.png`, and `R4-gpu-1120x600.png`.
- **Not verified:** Live GPU readings/bars, D3 sleep behavior, tuning writes, and MUX/DDS actions on G's laptop. No deploy, registry/task change, or live-process change was performed.

## 2026-11-30 — R3: redesign the Dashboard page

- **What and why:** Reordered Dashboard to Quick Profile, responsive metrics/Network cards, immediate controls, then a below-fold temperature graph. Removed the duplicate battery tile because charge is already in the header. Network's process disclosure is collapsed and process reads occur only while expanded. Refresh now applies immediately and updates the active profile's primary-display rate (`0` for Auto); non-primary monitor rates remain per-monitor. History uses a bounded 450-sample in-memory queue in the dashboard VM and starts when the dashboard becomes visible.
- **Files:** `app/Ui/NitrousDashboard.xaml`, `NitrousDashboard.xaml.cs`, `DashboardViewModel.cs`, `ProfilesViewModel.cs`, `OverviewGaugeVisuals.cs`, `ThemePalette.cs`, this changelog, and `docs/my-ui/HANDOFF.md`, `ARCHITECTURE.md`, `TESTING.md`, and `UI-REBUILD.md`.
- **Verified:** Build succeeded with 0 errors and 3 `NU1900` restore-source warnings to `C:\Users\Gyan\Documents\Codex\Nitrous-Captures\R3-build`. Static checks found no `DropShadowEffect`, `BlurEffect`, `Storyboard`, `CompositionTarget.Rendering`, added timer/task loop, or project/package change; newly created palette brushes and chart geometries are frozen. `git diff --check` passed. Captures: `C:\Users\Gyan\Documents\Codex\Nitrous-Captures\R3-overview-1120x600.png` and `R3-overview-1040x820.png`.
- **Capture data:** Battery, RAM/disk, CPU/GPU load and the saved profile were local. The system name and both CPU/GPU temperatures were unavailable; Network sampling was disabled. The chart axes render, but no thermal line could be plotted without temperature readings. These are read-only visual previews, not G's installed runtime.
- **Not verified:** Live interaction on G's laptop, hardware refresh changes, the process-list open/close sampling behavior at runtime, or the installed graph. Nothing was deployed and no live process, registry value, or scheduled task was changed.

## 2026-11-30 — R2: align shared cards and controls with the mockup

- **What and why:** Added frozen theme-derived card and control brushes; unified shared button, segmented, select, toggle, and accent-swatch styling; and aligned the type scale, card radii, and control sizing with the supplied design tokens. Existing choices and handlers remain connected.
- **Files:** `app/Ui/Theme/ThemePalette.cs`, `app/Ui/NitrousDashboard.xaml`, `NitrousDashboard.xaml.cs`, this changelog, and `docs/my-ui/HANDOFF.md`, `ARCHITECTURE.md`, `TESTING.md`, and `UI-REBUILD.md`.
- **Verified:** Build succeeded with 0 errors and 3 `NU1900` restore-source warnings to `C:\Users\Gyan\Documents\Codex\Nitrous-Captures\R2-build`. Static scan found no `DropShadowEffect`, `BlurEffect`, `Storyboard`, `CompositionTarget.Rendering`, new timers/loops, or project/package changes; the added palette brushes are frozen. Preview captures at 1040×820 and 1120×600 cover Overview, GPU, and Setup > Theme in `C:\Users\Gyan\Documents\Codex\Nitrous-Captures`.
- **Not verified:** Runtime behavior on G's laptop; the captures use preview/local readings. No deployment, registry change, or live-process action was performed.

## 2026-11-30 — R1: palette glows and centered top navigation

- **What and why:** Set the dashboard default to 1120×600, expanded the title/header region to 64 DIP, added two frozen accent radial glows and a frozen selected-nav pill using the active theme accent, and centered the primary navigation in the header at desktop width. It returns to a separate row below 1020 DIP and to icon-only navigation below 640 DIP. The header power chip now shows AC/Battery with charge percentage using Success/Warn palette colors.
- **Files:** `app/Ui/Theme/ThemePalette.cs`, `app/Ui/NitrousDashboard.xaml`, `NitrousDashboard.xaml.cs`, this changelog, `docs/my-ui/HANDOFF.md`, `ARCHITECTURE.md`, `TESTING.md`, and `UI-REBUILD.md`.
- **Verified:** `dotnet build app\Nitrous.csproj` with temporary output/intermediates succeeded with 0 errors and 3 `NU1900` warnings (NuGet vulnerability feed unavailable). Static scans found no `DropShadowEffect`, `BlurEffect`, `Storyboard`, or `CompositionTarget.Rendering`; the only timer match in the edited dashboard file is the pre-existing profile-sync timer, and no timer was added. All new palette brushes are frozen. Captures: `C:\Users\Gyan\Documents\Codex\Nitrous-Captures\R1-overview-1040x820.png` and `R1-overview-1120x600.png`.
- **Not verified:** Actual DWM caption controls, G's saved theme on the installed build, or runtime behavior. No deployment or live process was touched.

## 2026-11-30 — Add tray profile list and OSD profile flash

- **What and why:** Added saved user profiles to the tray context menu (populated on `ContextMenuStrip.Opening` with active `✓` state and old item disposal) so profiles can be switched in one click from the tray. Added `OsdForm.ShowUserProfile` (caption `PROFILE · <POWERMODE>`, title `<PROFILE NAME>`, bounded `_statusCards` cache) and `TrayApplication.ApplyUserProfileFromTrayAsync` to flash the profile name immediately and apply power, fan, CPU power, boost, refresh, and GPU limits under `_powerGate`. Also disposed `trayIcon.ContextMenuStrip` during `CleanupResources`.
- **Files:** `app/Ui/OsdForm.cs`, `app/Ui/TrayApplication.cs`, `docs/my-ui/HANDOFF.md`, `docs/my-ui/ARCHITECTURE.md`, `docs/my-ui/UI-REBUILD.md`, `docs/my-ui/TESTING.md`, this changelog.
- **Verified:** `dotnet build app\Nitrous.csproj --no-restore -o "$env:TEMP\Nitrous-tray-profile-build"` succeeded with 0 errors and 0 warnings; static scan for `DropShadowEffect`/`BlurEffect`/`CompositionTarget.Rendering`/`Storyboard` returned empty; `git diff --check` passed.
- **Not verified:** Runtime tray context-menu switching, OSD profile-name rendering across toast designs, hardware writes on the ANV15-41, or dashboard sync after tray selection; no deployment or live process was touched.

## 2026-11-30 — Hide material selector and tighten nav motion

- **What and why:** Collapsed the disabled `Window material` row in Setup > Theme while keeping the Solid explanation note and preserving any saved `WindowBackdrop` registry value. Matched `NavDashText` to `12 px`, deferred `SyncNavSelectionPill` to `DispatcherPriority.Loaded` after compact/wide layout updates, prevented `MotionAnimator.SetButtonMotion` from snapping buttons vertically when Animations are disabled, and excluded top-nav buttons from vertical hover/press shift so they remain centered over `NavSelectionPill`.
- **Files:** `app/Ui/NitrousDashboard.xaml`, `app/Ui/NitrousDashboard.xaml.cs`, `app/Ui/Motion/MotionAnimator.cs`, `docs/my-ui/HANDOFF.md`, `docs/my-ui/ARCHITECTURE.md`, this changelog.
- **Verified:** `dotnet build app\Nitrous.csproj --no-restore -o "$env:TEMP\Nitrous-ui-polish-build"` succeeded with 0 errors and 0 warnings; static scan for `DropShadowEffect`/`BlurEffect`/`CompositionTarget.Rendering`/`Storyboard` returned empty; `git diff --check` passed.
- **Not verified:** Runtime hover, pill slide across compact/wide breakpoints, and Setup > Theme appearance on the laptop; no deployment or live process change was made.

## 2026-11-30 — Move stable deploy target to Nitrous-Install

- **What and why:** Separated `deploy.ps1` from `C:\Users\Gyan\Nitrous` (which collides on case-insensitive NTFS with the `C:\Users\Gyan\nitrous` clone) by moving the install, staging, and log paths to `C:\Users\Gyan\Nitrous-Install\{app,staging,deploy.log}` and checking the previous `C:\Users\Gyan\Nitrous\app\Nitrous.exe` path for graceful `--quit` during migration. Recorded the verified on-disk build (`0.20.0+6b8855bda5b711155fae210fd661e991635f5940`, `LastWriteTime` `2026-11-30 01:28:48`) in `HANDOFF.md`.
- **Files:** `deploy.ps1`, `docs/my-ui/HANDOFF.md`, `docs/my-ui/ARCHITECTURE.md`, `docs/my-ui/DECISIONS.md`, `docs/my-ui/TESTING.md`, this changelog.
- **Verified:** PowerShell syntax-parsed `deploy.ps1`; `dotnet build app\Nitrous.csproj --no-restore -o "$env:TEMP\Nitrous-deploy-target-build"` succeeded with 0 errors and 0 warnings; `git diff --check` passed.
- **Not verified:** Live migration run of `deploy.ps1`, quitting the previous install path, starting from `C:\Users\Gyan\Nitrous-Install\app`, or updating the `Nitrous` scheduled task; G must run `deploy.ps1` and toggle Run on Startup.

## 2026-11-30 — Fix narrow Setup and GPU layouts

- **What and why:** Assigned explicit rows to the Setup > Theme Overlay and Tray section so it no longer overlaps the preceding Appearance content. GPU tuning and vendor cards now stack beneath telemetry below 760 DIP, while keeping the two-column layout at wider sizes.
- **Files:** `app/Ui/NitrousDashboard.xaml`, `NitrousDashboard.xaml.cs`, this changelog, `docs/my-ui/HANDOFF.md`, `ARCHITECTURE.md`, and `TESTING.md`.
- **Verified:** `dotnet build app\Nitrous.csproj` with temporary output/intermediates succeeded with 0 errors and 3 `NU1900` warnings (NuGet vulnerability feed unavailable). Rendered 520 px and 960 px captures for GPU and Setup > Theme; the GPU tuning card now follows telemetry in the 520 px preview and shares the row at 960 px. `git diff --check` passed.
- **Not verified:** G's deployed runtime, real GPU data, and scrolled lower Setup content; no deployment or live process was touched.

## 2026-11-30 — Group Overview hardware controls

- **What and why:** Power mode, fan mode, refresh rate, and TrueHarmony now share one controls card in mockup order. The four sections flow across one row at wide widths and rearrange into a 2×2 grid at narrow widths; the existing Custom fan sliders and curve editor remain inside the Fans section.
- **Files:** `app/Ui/NitrousDashboard.xaml`, `NitrousDashboard.xaml.cs`; this changelog; `docs/my-ui/HANDOFF.md`, `ARCHITECTURE.md`, and `TESTING.md`.
- **Verified:** `dotnet build app\Nitrous.csproj` with temporary output/intermediates succeeded with 0 errors and 3 `NU1900` warnings (NuGet vulnerability feed unavailable). Existing commands, bindings, refresh selection, sound preset, and fan controls remain in place.
- **Not verified:** Runtime fit at 520 px and 960 px, including Custom fan mode. No hardware write, deployment, registry, task, or live-process action was performed.

## 2026-11-30 — Port shared header and Overview composition

- **What and why:** Replaced the side rail with a shared header and horizontal navigation row, retaining Dashboard, GPU, Lighting, and Setup. The Overview now groups CPU/GPU/RAM/Disk rings with the Network/process/ping details in one responsive card; it stacks the Network card under the rings at narrow widths and places it beside them at wider widths. The palette now supplies a frozen accent-to-white logo gradient. Effective backdrop is Solid without overwriting the previously saved material preference.
- **Files:** `app/Ui/NitrousDashboard.xaml`, `NitrousDashboard.xaml.cs`, `Theme/ThemeManager.cs`, `Theme/ThemePalette.cs`, `Motion/MotionAnimator.cs`; `docs/my-ui/ARCHITECTURE.md`, `UI-REBUILD.md`, `TESTING.md`, this changelog, and `HANDOFF.md`.
- **Verified:** `dotnet build app\Nitrous.csproj` with temporary output/intermediates succeeded with 0 errors and 3 `NU1900` warnings (NuGet vulnerability feed unavailable). No extra sampler, timer, package, or assembly was introduced. Responsive metrics layout uses the existing window size-change event.
- **Not verified:** Runtime appearance at 520 px/960 px, DWM caption controls, real sensors, and screen-reader behavior. No deploy, registry, scheduled-task, or live-process changes were made.

## 2026-11-30 — Restyle Setup Theme as two cards

- **What and why:** Setup > Theme now uses a responsive two-column layout: existing mode, preset, background/material, font, scale, and accessibility options stay together on the left; the existing accent swatches and theme import/export move to a right-hand Accent card, with a Resource Use card below. Swatches wrap at narrow widths. The Animations preference now defaults off for installs with no saved choice and remains gated by Windows' animation setting.
- **Files:** `app/Ui/NitrousDashboard.xaml`, `DashboardViewModel.cs`, `Motion/MotionAnimator.cs`, `NitrousDashboard.xaml.cs`; this changelog; `docs/my-ui/HANDOFF.md`; `docs/my-ui/ARCHITECTURE.md`.
- **Verified:** `dotnet build app\Nitrous.csproj` with temporary output/intermediates succeeded with 0 errors and 3 `NU1900` warnings (NuGet vulnerability feed unavailable). Existing theme handlers and settings bindings remain attached to their moved controls.
- **Not verified:** Runtime fit at 520 px/960 px or theme selection on G's install. Existing saved animation preferences are retained. No registry or running app changes were made.

## 2026-11-30 — Lay out GPU telemetry and tuning side by side

- **What and why:** Reworked the GPU page into a responsive-width two-column composition: the live telemetry/chart, MUX, and Advanced Optimus cards are on the left; profile GPU tuning stays in one full-height card on the right. The NVIDIA vendor tool remains available below the tuning card. All existing bindings and actions remain attached to their original controls.
- **Files:** `app/Ui/NitrousDashboard.xaml`; this changelog; `docs/my-ui/HANDOFF.md`; `docs/my-ui/ARCHITECTURE.md`.
- **Verified:** `dotnet build app\Nitrous.csproj` with temporary output/intermediates succeeded with 0 errors and 3 `NU1900` warnings (NuGet vulnerability feed unavailable). Markup assigns telemetry and tuning areas to the two weighted columns.
- **Not verified:** Runtime layout at 520 px and 960 px, especially the narrow-column control fit. No hardware, live process, registry, or task changes were made.

## 2026-11-29 — Fix percentage ring scaling

- **What and why:** The CPU/GPU and RAM/disk ring `Path` elements inherited WPF's `Stretch=Fill`. WPF fit each partial arc's own bounds to the whole control, shifting/scaling the ring as the percentage changed. The paths now keep the full 88×88 gauge coordinate space (`Stretch=None`) and align at its origin, so every arc shares the same center and radius as its track.
- **Files:** `app/Ui/NitrousDashboard.xaml`; this changelog; `docs/my-ui/HANDOFF.md`; `docs/my-ui/ARCHITECTURE.md`.
- **Verified:** `dotnet build app\Nitrous.csproj` using temporary output/intermediate folders succeeded with 0 errors and 3 `NU1900` warnings (NuGet vulnerability feed unavailable). Source confirms all four overview ring paths use the fixed geometry coordinate space.
- **Not verified:** Runtime visual on G's laptop and actual live sensor data; no deploy or live process was touched.

## 2026-11-29 — Replace decorative activity blobs with load gauges

- **Commit:** Identify this item by subject in Git history because a commit cannot contain its own hash.
- **What and why:** Replaced the Overview's three-state CPU/GPU blobs with 96 px percentage rings and brought RAM/disk rings to the same size, with numeric percentages centered and labels/details below. RAM/disk retain their threshold colors; CPU/GPU follow the selected accent. Frozen arc geometry is rebuilt only when the integer percentage changes.
- **Files:** `app/Ui/OverviewGaugeVisuals.cs`, `app/Ui/DashboardViewModel.cs`, `app/Ui/NitrousDashboard.xaml`, `docs/my-ui/HANDOFF.md`, `docs/my-ui/ARCHITECTURE.md`, `docs/my-ui/TESTING.md`, `docs/my-ui/CHANGELOG.md`.
- **Verified:** `dotnet build app\Nitrous.csproj` to `C:\Users\Gyan\Documents\Codex\Nitrous-Captures\redesign-gauge-build2` succeeded with 0 errors and 3 `NU1900` warnings (NuGet vulnerability feed unavailable). No packages, timers, polling, or brushes were added.
- **Not verified:** Live gauge appearance, sensor readings, and 520/960 px fit. This is only the Dashboard gauge slice of the new redesign; the shared header, dashboard grouping, GPU page, and Setup > Theme restyle remain pending. No deployment or live process changes were made.
- **Manual check:** At 520 px and 960 px, confirm all four rings show the matching percentage, RAM/disk severity colors change at thresholds, CPU/GPU arcs follow the active accent, and GPU asleep displays `--%` with an empty track.

## 2026-11-29 — Move version details to the Settings footer

- **Commit:** Identify this item by subject in Git history because a commit cannot contain its own hash.
- **What and why:** Removed the repeated Nitrous/logo hero banners from the Overview, GPU, Lighting, and Setup page tops. The Overview keeps a plain Acer Nitro control-center heading. The app version now appears as small muted `Version <version>` text in the Settings footer.
- **Files:** `app/Ui/NitrousDashboard.xaml`, `app/Ui/NitrousDashboard.xaml.cs`, `docs/my-ui/HANDOFF.md`, `docs/my-ui/ARCHITECTURE.md`, `docs/my-ui/TESTING.md`, `docs/my-ui/CHANGELOG.md`.
- **Verified:** `dotnet build app\Nitrous.csproj` to `C:\Users\Gyan\Documents\Codex\Nitrous-Captures\settings-footer-build2` succeeded with 0 errors and 3 `NU1900` warnings (NuGet vulnerability feed unavailable). Source search confirms the former page title elements are gone and only the Settings footer receives the version text.
- **Not verified:** Runtime appearance of the page tops/footer at 520 px and 960 px. The separate Dashboard gauge issue remains open and was not changed by this item. No live app, registry, scheduled task, or deployment was touched.
- **Manual check:** G should switch through Dashboard, GPU, Lighting, and all Setup tabs; confirm the repeated logo/version cards are gone, the controls still begin cleanly, and a small version line sits at the bottom of Settings.

## 2026-11-29 — Correct the dashboard layout and graph scaling

- **Commit:** Identify this corrective item by subject in Git history because a commit cannot contain its own hash.
- **What and why:** Applied the navigation button's padding in its custom template, expanded the Overview temperature and GPU power plots to the available width while preserving one shared chart coordinate system for hover, and moved the Setup > System Quit description onto its own full-width row. Solid material now keeps its content area opaque while leaving the reserved 150 px native caption strip clear, so WPF's opaque root does not cover the DWM caption buttons.
- **Files:** `app/Ui/NitrousDashboard.xaml`, `app/Ui/NitrousDashboard.xaml.cs`, `docs/my-ui/HANDOFF.md`, `docs/my-ui/ARCHITECTURE.md`, `docs/my-ui/TESTING.md`, `docs/my-ui/CHANGELOG.md`.
- **Verified:** `dotnet build app\Nitrous.csproj` to `C:\Users\Gyan\Documents\Codex\Nitrous-Captures\dashboard-bugfix-build` succeeded with 0 errors and 3 `NU1900` warnings (NuGet vulnerability feed unavailable). `git diff --check` passed. Plot geometry and hover marks use the same scaled 288×50 coordinate plane.
- **Not verified:** Runtime appearance at 520 px/960 px, graph samples on G's sensors, and native caption buttons in Solid. WPF rendering previews cannot show native DWM caption controls. No deploy, live process, scheduled-task, or registry changes were made.
- **Manual check:** G should deploy the new build, inspect the nav inset and Quit text at 520 px, then open Overview and GPU at 520 px and 960 px, move across each graph to check hover alignment, and switch to Solid to verify all three native caption buttons.

## 2026-11-29 — Enforce the page-motion CPU fallback

- **Commit:** Identify this corrective item by subject in Git history because a commit cannot contain its own hash.
- **What and why:** If the measured page-switch CPU segment exceeds 30 ms, the active rail-pill animation is detached at that boundary, later page switches use 120 ms templates, and the burst guard prevents further motion until a 500 ms quiet interval. `NITROUS_TRACE=1` logs the over-budget condition and fallback.
- **Files:** `app/Ui/Motion/MotionAnimator.cs`, `docs/my-ui/UI-REBUILD.md`, `HANDOFF.md`, `CHANGELOG.md`, `DECISIONS.md`, `ARCHITECTURE.md`.
- **Verified:** `dotnet build app\Nitrous.csproj` to `C:\Users\Gyan\Documents\Codex\Nitrous-Captures\motion-cap-build` succeeded with 0 errors and 3 `NU1900` warnings (NuGet vulnerability data unavailable). Source review confirms the 120 ms fallback is activated only after an over-budget page-switch measurement and all detached animations set their final values.
- **Not verified:** Whether G's laptop crosses the threshold or the actual fallback timing under runtime software rendering.
- **Manual check:** With `NITROUS_TRACE=1`, switch tabs and inspect `[motion] page-switch cpu_ms=...`. If above 30 ms, confirm the warning appears, the pill settles with the page transition, and later page switches take 120 ms. Unset tracing after the review.

## 2026-11-29 — Add Quick Profile selection feedback

- **Commit:** Identify this piece by subject in Git history because a commit cannot contain its own hash.
- **What and why:** Selecting a different Quick Profile now fades that profile tile from 86% to full opacity over 160 ms. The click handler runs only for a different selection. Profile tiles use this response instead of the generic press bounce; other dashboard buttons/toggles retain the 140 ms press and 160 ms release response.
- **Files:** `app/Ui/Motion/MotionAnimator.cs`, `app/Ui/NitrousDashboard.xaml`, `app/Ui/NitrousDashboard.xaml.cs`, `docs/my-ui/UI-REBUILD.md`, `HANDOFF.md`, `CHANGELOG.md`, `DECISIONS.md`, `ARCHITECTURE.md`, `TESTING.md`.
- **Verified:** `dotnet build app\Nitrous.csproj` to `C:\Users\Gyan\Documents\Codex\Nitrous-Captures\profile-select-build` succeeded with 0 errors and 3 `NU1900` warnings (NuGet vulnerability data unavailable). XAML binds the click handler to the existing `ProfileChip` data context; WPF raises the Click event before it executes the button command, so the handler can test the prior selection. See [`ButtonBase.OnClick`](https://github.com/dotnet/wpf/blob/main/src/Microsoft.DotNet.Wpf/src/PresentationFramework/System/Windows/Controls/Primitives/ButtonBase.cs).
- **Not verified:** Live visual feedback and CPU cost on G's laptop. No deployed runtime was used.
- **Manual check:** At 520 px and 960 px, choose several Quick Profiles. Confirm only the newly selected tile briefly fades in, selecting the already selected tile does not replay, and the preview/apply status remains correct.

## 2026-11-29 — Reveal the dashboard header on first open

- **Commit:** Identify this piece by subject in Git history because a commit cannot contain its own hash.
- **What and why:** After WPF presents its first dashboard frame, the small Overview header fades in and slides 4 px over 100 ms. It uses the existing `ContentRendered` hook and `MotionAnimator`; it does not replay when restoring the window.
- **Files:** `app/Ui/Motion/MotionAnimator.cs`, `app/Ui/NitrousDashboard.xaml`, `app/Ui/NitrousDashboard.xaml.cs`, `docs/my-ui/UI-REBUILD.md`, `HANDOFF.md`, `CHANGELOG.md`, `DECISIONS.md`, `ARCHITECTURE.md`, `TESTING.md`.
- **Verified:** `dotnet build app\Nitrous.csproj` to `C:\Users\Gyan\Documents\Codex\Nitrous-Captures\page-reveal-build` succeeded with 0 errors and 3 `NU1900` warnings (NuGet vulnerability data unavailable). The code uses a frozen 100 ms ease-out template and direct final opacity/transform values.
- **Not verified:** First-frame appearance and reveal cost under G's software-rendered runtime. Startup timing measurements remain cancelled.
- **Manual check:** Launch the deployed app with animations enabled and confirm one short header reveal after the first frame; disable Windows animation effects or the Setup toggle and confirm an immediate header. Minimize/restore and confirm it does not replay.

## 2026-11-29 — Add button press and release motion

- **Commit:** Identify this piece by subject in Git history because a commit cannot contain its own hash.
- **What and why:** Left-button press moves dashboard buttons/toggles down 1.5 px over 140 ms; release returns to the hover or rest position over 160 ms. Motion uses `ButtonBase` preview events, the existing preference/Windows setting, and finite cloned templates that detach at completion.
- **Files:** `app/Ui/Motion/MotionAnimator.cs`, `docs/my-ui/UI-REBUILD.md`, `HANDOFF.md`, `CHANGELOG.md`, `DECISIONS.md`, `ARCHITECTURE.md`, `TESTING.md`.
- **Verified:** `dotnet build app\Nitrous.csproj` to `C:\Users\Gyan\Documents\Codex\Nitrous-Captures\press-build` succeeded with 0 errors and 3 `NU1900` warnings (NuGet vulnerability data unavailable). Only the left mouse button starts the press response; no timer or polling was added.
- **Not verified:** Live press feel, mouse capture/release edge cases, and keyboard activation; no deployed interaction test was performed.
- **Manual check:** Press and release buttons/toggles with the pointer inside and outside the control, including a drag-out before release. Confirm 1.5 px press motion and return to hovered/rest position; check Animations and Windows-effects disabled states snap immediately.

## 2026-11-29 — Add button hover motion

- **Commit:** Identify this piece by subject in Git history because a commit cannot contain its own hash.
- **What and why:** Added one-time WPF class handlers for dashboard `ButtonBase` mouse enter/leave. Buttons and toggles lift 1.25 px on hover over 120 ms and return on leave using the existing frozen movement template. The handlers ignore controls outside `NitrousDashboard` and add no timer or polling.
- **Files:** `app/Ui/Motion/MotionAnimator.cs`, `app/Ui/NitrousDashboard.xaml.cs`, `docs/my-ui/UI-REBUILD.md`, `HANDOFF.md`, `CHANGELOG.md`, `DECISIONS.md`, `ARCHITECTURE.md`, `TESTING.md`.
- **Verified:** `dotnet build app\Nitrous.csproj` to `C:\Users\Gyan\Documents\Codex\Nitrous-Captures\hover-build` succeeded with 0 errors and 3 `NU1900` warnings (NuGet vulnerability data unavailable). Source filters event handling to dashboard button controls and uses the 120 ms ease-out spline.
- **Not verified:** Runtime pointer motion across the dashboard templates and keyboard-only interaction. User-motion CPU logs on G's laptop have not been measured.
- **Manual check:** Hover and leave navigation, profile, action, and toggle controls with animations enabled and disabled; confirm a subtle lift/return, no layout shift, and no animation outside the dashboard.

## 2026-11-29 — Add the active navigation pill

- **Commit:** Identify this piece by subject in Git history because a commit cannot contain its own hash.
- **What and why:** Added one palette-driven accent-wash pill behind the side-rail buttons. On page changes it moves vertically to the selected item over 200 ms while the incoming page animates; both motions share one finite burst and respect the Animations preference and Windows animation setting.
- **Files:** `app/Ui/Motion/MotionAnimator.cs`, `app/Ui/NitrousDashboard.xaml`, `app/Ui/NitrousDashboard.xaml.cs`, `docs/my-ui/UI-REBUILD.md`, `HANDOFF.md`, `CHANGELOG.md`, `DECISIONS.md`, `ARCHITECTURE.md`, `TESTING.md`.
- **Verified:** `dotnet build app\Nitrous.csproj` to `C:\Users\Gyan\Documents\Codex\Nitrous-Captures\nav-pill-build` succeeded with 0 errors and 3 `NU1900` warnings (NuGet vulnerability data unavailable). Source uses the 200 ms move spline and derives the target from the actual button position, including a hidden Lighting item.
- **Not verified:** Rail rendering and motion at runtime, compact-rail visuals, and motion CPU cost on G's laptop.
- **Manual check:** Switch all tabs at 520 px and 960 px, with Compact navigation both off and on; confirm the pill stays behind the active button and tracks the shortened rail when Lighting is unavailable.

## 2026-11-29 — Add the first page-switch motion

- **Commit:** Identify this piece by subject in Git history because a commit cannot contain its own hash.
- **What and why:** After the dashboard has rendered, page navigation now collapses the outgoing page instantly and gives the incoming page a 180 ms opacity fade plus an 8 px vertical slide. The change uses the existing `MotionAnimator`, honors the default-on Animations setting and Windows animation preference, and uses finite code-based animations with completion cleanup and direct final values.
- **Files:** `app/Ui/Motion/MotionAnimator.cs`, `app/Ui/NitrousDashboard.xaml.cs`, `docs/my-ui/UI-REBUILD.md`, `HANDOFF.md`, `CHANGELOG.md`, `DECISIONS.md`, `ARCHITECTURE.md`, `TESTING.md`.
- **Verified:** `dotnet build app\Nitrous.csproj` to `C:\Users\Gyan\Documents\Codex\Nitrous-Captures\page-switch-build` succeeded with 0 errors and 3 `NU1900` warnings (NuGet vulnerability data unavailable). Source uses the requested 180 ms duration and easing splines; no runtime animation or laptop CPU measurement was performed.
- **Not verified:** G's live animation feel, whether any page-specific render transforms need adjustment, and per-switch CPU use on the software-rendered laptop.
- **Manual check:** After deployment, switch Dashboard/GPU/Lighting/Setup at 520 px and 960 px; confirm the outgoing page disappears immediately, the incoming page fades/slides 8 px, and setting or Windows animation disablement makes the change immediate.

## 2026-11-29 — Stage deployments and restore the previous executable on failure

- **Commit:** Identify this item by subject in Git history because a commit cannot contain its own hash.
- **What and why:** Changed `deploy.ps1` to clean and publish into `C:\Users\Gyan\Nitrous\staging` while the installed app keeps running, then gracefully quit, wait for all stable-install `Win32_Process` paths across sessions, rename the current exe to `.old-yyyyMMddHHmmss`, and move the staged exe with five one-second retries. It verifies a stable-path process remains alive after three seconds, restores and starts the prior exe on post-shutdown failure, retains `-SkipStart`, and logs engine downtime. Updated old-file cleanup to recognize `.old` and `.old-*`, skip processes that still use them, and preserve fresh rollback copies for one hour.
- **Incident recorded:** G's 21:40 deploy reported `Quit result: exited` at 21:40:04, then `GenerateBundle` failed at 21:40:35 while deleting the installed exe. The supplied diagnostic showed PID 18476 at `C:\Users\Gyan\nitrous\app\Nitrous.exe`, created at 21:40:14. Cause remains unknown; the Start Menu/manual launch or a task launch could have produced a new engine after the previous one released its mutex. `--quit` itself does not relaunch. See HANDOFF for the verbatim log and diagnostic output and the missing `Get-Item`/`Get-ScheduledTaskInfo` values.
- **Files:** `deploy.ps1`, `app/Managers/UpdateManager.cs`, `docs/my-ui/HANDOFF.md`, `CHANGELOG.md`, `DECISIONS.md`, `ARCHITECTURE.md`, `TESTING.md`.
- **Verified:** PowerShell parser accepted `deploy.ps1`. `dotnet build app\Nitrous.csproj` with intermediates and output directed to `C:\Users\Gyan\Documents\Codex\Nitrous-Captures\deploy-redesign-build` succeeded with 0 errors and 3 `NU1900` warnings (NuGet vulnerability data was unreachable). No process/task/registry was inspected or changed, and `deploy.ps1` was not run.
- **Not verified:** Live staging, cross-session wait, atomic move behavior on G's installation, failure rollback, log output, new engine health, and old-file cleanup at runtime. G must run the updated script himself.
- **Manual check:** With the old engine ready to restart, run the exact command in TESTING. Confirm there is no quit until staging publishes, then check stable-path startup and the downtime log. On successful deployment, inspect the popup and Solid caption issues that remain unverified.

## 2026-11-29 — Apply caption dark mode on every DWM path

- **Commit:** Identify this item by subject in Git history because a commit cannot contain its own hash.
- **What and why:** Apply `DWMWA_USE_IMMERSIVE_DARK_MODE` from the current theme immediately after the window handle is available, before Windows-version, composition, or debug-failure fallbacks. Each DWM attribute call logs its HRESULT under `[glass]`; the existing theme/material change hook reapplies the setting. Native Aero caption buttons remain enabled.
- **Files:** `app/Ui/NitrousDashboard.xaml.cs`, `docs/my-ui/HANDOFF.md`, `CHANGELOG.md`, `DECISIONS.md`, `ARCHITECTURE.md`, `TESTING.md`.
- **Verified:** `dotnet build app\Nitrous.csproj` with intermediate files and output directed to `C:\Users\Gyan\Documents\Codex\Nitrous-Captures\caption-build` succeeded with 0 errors and 3 `NU1900` warnings (NuGet vulnerability data was unreachable). Source review confirms the call precedes early compatibility/failure returns and the existing theme/material hook calls `ApplyGlass()`.
- **Not verified:** Actual DWM return codes or caption glyph visibility on G's laptop. WPF captures omit the native caption buttons; the live app was not activated, stopped, or changed.
- **Manual check:** In dark and light themes, switch Solid, Mica, and Acrylic and confirm minimize, maximize, and close glyphs remain visible. If still missing in Solid, send the `[glass]` log entries and do not add overlay buttons before review.

## 2026-11-29 — Make popup surfaces opaque

- **Commit:** Identify this item by subject in Git history because a commit cannot contain its own hash.
- **What and why:** Added a frozen opaque popup background by compositing the selected card opacity over the window color and contrast-checking the result against strong text at 4.5:1. Applied it to the dashboard ComboBox popup and ToolTips, and to the fan-curve ToolTips and graph tooltip. Added read-only capture options for explicit height and backdrop previews.
- **Files:** `app/Ui/Theme/ThemePalette.cs`, `app/Ui/NitrousDashboard.xaml`, `app/Ui/FanCurveWindow.xaml`, `app/Program.cs`, `app/Ui/UiCapture.cs`, `app/Ui/NitrousDashboard.xaml.cs`, `docs/my-ui/HANDOFF.md`, `CHANGELOG.md`, `DECISIONS.md`, `ARCHITECTURE.md`, `TESTING.md`.
- **Verified:** `dotnet build app\Nitrous.csproj` with intermediate files and output directed to `C:\Users\Gyan\Documents\Codex\Nitrous-Captures` succeeded with 0 errors and 3 `NU1900` warnings (NuGet vulnerability data was unreachable). Generated 960×600 Appearance previews: `C:\Users\Gyan\Documents\Codex\Nitrous-Captures\appearance-mica-960x600.png`, `appearance-acrylic-960x600.png`, and `appearance-solid-960x600.png`. The backdrop override is capture-only and capture mode is read-only for settings.
- **Not verified:** The live popup and tooltip visuals, actual DWM materials, and user-machine runtime appearance. WPF render-to-bitmap does not capture popup windows; the running dashboard was not activated or changed.
- **Manual check:** Open the Appearance font dropdown and ToolTips under all three materials; confirm opaque fill, readable text, and no overlap. Review the three preview PNGs for page layout only.

## 2026-11-29 — Integrate 0.20 UI rebuild

- **Commit:** This normal merge commit; identify it by subject in git log because it cannot contain its own hash.
- **What and why:** Rebases my-ui and ui-rebuild onto upstream 0.20, retains U1 notify-only behavior, and merges phases 1, 2, 3, 3b, 3c, and 4 normally so each phase can be reverted separately. Upstream 0.20 adds TrueHarmony/DTS endpoint controls and diagnostics, per-monitor refresh selection/display timing, and process-watcher WMI subscription cleanup. Relevant touched files include DisplayManager, NitrousDashboard XAML/code-behind, TrayApplication, and the project version; there are no new package or assembly references. Profile/power/fan logic, ApplyPowerSettingsAsync, Program, UpdateManager, and ThemePalette were not changed upstream.
- **Files:** UI phase files and capture-only support; docs/my-ui/HANDOFF.md, CHANGELOG.md, DECISIONS.md, REBASE.md, UI-REBUILD.md, ARCHITECTURE.md, and TESTING.md.
- **Verified:** Build after the final profile-editor layout correction succeeded with 0 errors and 3 NU1900 warnings (NuGet vulnerability feed unavailable), output at C:\Users\Gyan\Documents\Codex\Nitrous-Captures\app. Static scans found no DropShadowEffect, BlurEffect, Storyboard, or CompositionTarget.Rendering in app; explicit WPF brushes are frozen; no package/assembly-reference changes or new timer objects were introduced. The existing dashboard PeriodicTimer changes from 2 s to 1 s for RAM; upstream added a one-shot Task.Delay(1200) display-settings debounce. Motion completion detaches its clocks. RenderMode.SoftwareOnly is retained.
- **Rebase:** origin/master equaled origin/0.20.0 at a3e99479c0dc232f05f50c3bf33b4ce69b7007fd. Backups: my-ui-backup-0.19 and ui-rebuild-backup-0.19; my-ui-backup-pre-ui-merge records the pre-merge tree. U1 is 662ab5a. UI phases: d447524, 297f3c5, 2d6b351, c3883ba, d50d381, ac420ce.
- **Captures:** C:\Users\Gyan\Documents\Codex\Nitrous-Captures contains overview-gpu-asleep, gpu-asleep, setup-system, setup-appearance, profile-editor, and setup-overlay PNGs at 520 px and 960 px. Overview and available local telemetry/settings are real capture-session values. GPU is a synthetic sleeping-D3 preview; profile editor is unsaved; setup overlay uses local first-run/default values. CPU temperature/fan values can be placeholders when sensors are unavailable. The unprivileged capture session shows startup task unknown and Acer service access denied. These are not runtime validation on the user's machine.
- **Not verified:** No deploy, updater request, live registry/task/process change, runtime interaction, DWM material, high-contrast behavior, or hardware sensor access on the user's system was performed. G should judge startup feel after deployment; the cancelled baseline and 30-press protocol remain cancelled.
- **Manual check:** Review the six capture surfaces at both widths, then deploy once ready and inspect the black-majority shell, Overview cards, GPU/DTS controls, Setup System/Appearance, profile editor, setup overlay, animation preference, theme/backdrop behavior, and startup feel.


## 2026-11-29 — Add open-time themes and bounded JSON import/export

- **Commit:** This phase commit; identify its hash by subject in `git log`.
- **What and why:** Added a Windows System accent refreshed when Appearance opens, Day / Night evaluated at startup or Appearance open, and strict format-1 theme JSON import/export with a 64 KB limit, known-key/color validation, and create-new semantics that refuse overwrites. Imported colors flow through the existing contrast resolver; high contrast retains system colors.
- **Files:** `app/Ui/Theme/ThemeFileManager.cs`, `app/Ui/Theme/ThemeManager.cs`, `app/Ui/Theme/ThemePalette.cs`, `app/Ui/NitrousDashboard.xaml`, `app/Ui/NitrousDashboard.xaml.cs`, `docs/my-ui/UI-REBUILD.md`, `docs/my-ui/HANDOFF.md`, `docs/my-ui/ARCHITECTURE.md`, `docs/my-ui/DECISIONS.md`, `docs/my-ui/TESTING.md`, `docs/my-ui/CHANGELOG.md`.
- **Verified:** The original phase build succeeded with 0 errors and 3 `NU1900` warnings. The rebased version and merged tree still require the replacement static checks and a build. No live registry, file, task, process, or deployment was changed.
- **Not verified:** Runtime registry refresh, dialogs, import/export, visual output, high contrast, or 520/960 px layout.
- **Manual check:** In Appearance, switch System/Day/Night, import valid and invalid JSON (unknown keys, duplicate keys, oversized files), export to a new path, and confirm an existing file is never overwritten. Check high contrast and confirm day/night updates only at startup or when Appearance opens.

## 2026-11-29 — Make upstream updates notify-only by default

- **Commit:** This U1 code-and-docs commit; identify its hash by subject in `git log`.
- **What and why:** Prevent default updater checks from downloading or replacing the executable. With `AllowSelfUpdate` defaulting to 0, startup and tray checks share the once-per-version-per-day customized-build rebasing notice. Setting `AllowSelfUpdate` to exactly 1 preserves the existing update flow; no setting UI was added.
- **Files:** `app/Managers/UpdateManager.cs`, `docs/my-ui/DECISIONS.md`, `docs/my-ui/HANDOFF.md`, `docs/my-ui/UI-REBUILD.md`, `docs/my-ui/CHANGELOG.md`.
- **Verified:** `dotnet build app\Nitrous.csproj -p:BaseIntermediateOutputPath="$env:TEMP\Nitrous-u1-obj\" -p:MSBuildProjectExtensionsPath="$env:TEMP\Nitrous-u1-obj\" -o "$env:TEMP\Nitrous-u1-notify-build2"` succeeded with 0 errors and 2 `NU1900` warnings (NuGet vulnerability feed unavailable); output and intermediates stayed in temporary folders. No updater check was run against GitHub; no registry or running process was changed.
- **Manual check:** Later verify that a newer upstream release shows the exact manual notice once per version/day from both startup and the tray, and that the executable is not replaced unless `AllowSelfUpdate=1`.

## 2026-11-29 — Retain Task H instrumentation; cancel baseline protocol

- **Commit:** This Task H follow-up; identify its hash by subject in `git log`.
- **What and why:** Retain the opt-in `StartupTrace` instrumentation, measurement helper, cold/minimized/visible state descriptions, and ReadyToRun note. G cancelled the baseline and 30-press protocol; Task H is closed and no measurements are pending.
- **Files:** `tools/measure-startup.ps1`, `docs/my-ui/ARCHITECTURE.md`, `docs/my-ui/CHANGELOG.md`, `docs/my-ui/HANDOFF.md`, `docs/my-ui/TESTING.md`.
- **Verified:** `dotnet build app\Nitrous.csproj -o "$env:TEMP\Nitrous-taskH-instrumented-build"` succeeded with 0 errors and 2 `NU1900` warnings (NuGet vulnerability feed unavailable); output stayed in the temporary folder. `git diff --check` passed. The helper was not run; no process, task, registry, deployment, or startup measurement was changed/performed.
- **Manual check:** No baseline run is requested. Tracing remains off unless `NITROUS_TRACE=1` is set.
## 2026-11-29 — Add modal motion with default-on setting

- **Commit:** This code-and-docs phase commit; identify its hash by subject in `git log`.
- **What and why:** Added an Animations setting enabled by default. Profile editor and setup wizard entrances use frozen opacity and vertical-translation timelines only after the dashboard has rendered once and only on view-model open-state changes. The setting applies or clears DWM's forced-transition policy, and animation respects Windows client-area motion preferences. The `ContentRendered` hook is attached when tracing or the saved animation preference is enabled. Under `NITROUS_TRACE=1`, each completed motion records process CPU; the serial burst guard suppresses later motion after its 30 ms measured budget. Completed clocks are detached.
- **Files:** `app/Ui/DashboardViewModel.cs`, `app/Ui/Motion/MotionAnimator.cs`, `app/Ui/NitrousDashboard.xaml`, `app/Ui/NitrousDashboard.xaml.cs`, `docs/my-ui/UI-REBUILD.md`, `docs/my-ui/HANDOFF.md`, `docs/my-ui/ARCHITECTURE.md`, `docs/my-ui/DECISIONS.md`, `docs/my-ui/TESTING.md`, `docs/my-ui/CHANGELOG.md`.
- **Verified:** `dotnet build app\Nitrous.csproj -o "$env:TEMP\Nitrous-ui-phase3c-build-final"` succeeded with 0 errors and 3 `NU1900` warnings (NuGet vulnerability feed unreachable); output stayed in the temporary directory. `git diff --check` passed. No new timer, polling loop, worker, shadow effect, blur effect, or storyboard was added by the motion utility.
- **Not verified:** Runtime motion and DWM behavior, CPU delta, initial-render timing on G's machine, or 520/960 px visual fit. No app was launched or deployed; the stable installation remains untouched.
- **Manual check:** At 520 px and 960 px, confirm Animations starts enabled, respects Windows animation settings, and can be disabled in Setup. Open the profile editor and setup wizard; dismiss them, then minimize/restore. Confirm dismissals and the first-run frame are immediate and restore does not replay motion.

## 2026-11-29 — Apply type scale and shared control templates

- **Commit:** This code-and-docs commit; identify its hash by subject in `git log`.
- **What and why:** Added Automatic Segoe UI Variable Text/Display selection with Windows-font fallback and kept explicit user font choices. Added shared 11/14, 12/16, 13/18, 15/20, and 22/26 type styles; raised TextSecondary/TextMuted/TextDim text to at least 12 px and TextBody to 13 px. Updated shared switches, segmented controls, buttons, inputs/selects, and setup groups with static templates, semantic resources, and Section 9 dimensions; kept the already-matching 4/20/14 slider geometry.
- **Files:** `app/Ui/Theme/ThemeManager.cs`, `app/Ui/NitrousDashboard.xaml`, `docs/my-ui/UI-REBUILD.md`, `docs/my-ui/HANDOFF.md`, `docs/my-ui/ARCHITECTURE.md`, `docs/my-ui/DECISIONS.md`, `docs/my-ui/TESTING.md`, `docs/my-ui/CHANGELOG.md`.
- **Verified:** `dotnet build app\Nitrous.csproj -o "$env:TEMP\Nitrous-ui-phase3-build"` succeeded with 0 errors and 2 `NU1900` warnings (NuGet vulnerability feed unreachable); output stayed in the temporary directory. `git diff --check` passed. Source scan confirmed no remaining inline TextSecondary/TextMuted/TextDim TextBlocks below 12 px or TextBody TextBlocks below 13 px, and source review confirmed the slider remains 4 px/20 px/14 px.
- **Not verified:** 520/960 px layout fit, runtime font-family availability, keyboard/focus behavior, slider interaction, visual quality, or performance gates. No live app was opened or changed.
- **Manual check:** After baseline approval, visit every tab at 520 px and 960 px, exercise switches/sliders/segmented controls/buttons/inputs, verify wrapping and focus, and confirm the saved font choices still work.

## 2026-11-29 — Add selectable system window backdrops

- **Commit:** This code-and-docs commit; identify its hash by subject in `git log`.
- **What and why:** Added persisted Mica (default), Acrylic, and Solid material choices. Mica/Acrylic request the Windows DWM system backdrop, use tinted translucent palette brushes, and add a frozen static 1 px rim. Unsupported systems and failed DWM calls use an opaque root fallback. High contrast rebuilds brushes from system colors and forces Solid while keeping the saved choice.
- **Files:** `app/Ui/Theme/ThemePalette.cs`, `app/Ui/Theme/ThemeManager.cs`, `app/Ui/NitrousDashboard.xaml`, `app/Ui/NitrousDashboard.xaml.cs`, `docs/my-ui/UI-REBUILD.md`, `docs/my-ui/HANDOFF.md`, `docs/my-ui/ARCHITECTURE.md`, `docs/my-ui/DECISIONS.md`, `docs/my-ui/TESTING.md`, `docs/my-ui/CHANGELOG.md`.
- **Verified:** `dotnet build app\Nitrous.csproj -o "$env:TEMP\Nitrous-ui-phase2-build"` succeeded with 0 errors and 2 `NU1900` warnings (NuGet vulnerability feed unreachable); output stayed in the temporary directory. `git diff --check` passed. Source review confirmed Mica/Acrylic/Solid dispatch, high-contrast resource replacement, DWM failure fallback to the opaque resource, and persistence through `WindowBackdrop`.
- **Not verified:** Actual Mica/Acrylic material on Windows, high-contrast rendering, root opacity during DWM failure, 520/960 px fit, and all performance gates. No live app was opened or changed.
- **Manual check:** After baseline approval, switch all three material choices, restart, test on supported Windows 11 and in high contrast, then review the dashboard at 520 px and 960 px.

## 2026-11-29 — Add semantic theme tokens and contrast resolution

- **Commit:** This code-and-docs commit; identify its hash by subject in `git log`.
- **What and why:** Added frozen semantic palette resources and a once-per-theme-application HSL contrast resolver while preserving Nitrous's existing `#B388FF` default accent and all existing theme resources. Contrast adjustments and unmet targets are logged when the palette is installed. New tokens are not yet used by the current controls, keeping this phase visually neutral.
- **Files:** `app/Ui/Theme/ThemePalette.cs`, `app/Ui/Theme/ThemeManager.cs`, `docs/my-ui/UI-REBUILD.md`, `docs/my-ui/HANDOFF.md`, `docs/my-ui/ARCHITECTURE.md`, `docs/my-ui/DECISIONS.md`, `docs/my-ui/TESTING.md`, `docs/my-ui/CHANGELOG.md`.
- **Verified:** `dotnet build app\Nitrous.csproj -o "$env:TEMP\Nitrous-ui-phase1-build"` succeeded with 0 errors and 2 `NU1900` warnings (NuGet vulnerability feed unreachable); output stayed in the temporary directory. `git diff --check` passed. Source review confirmed the old palette resources are retained, semantic brushes are frozen through `Add()`, and contrast adjustments are emitted by `ThemeManager` once per palette installation.
- **Not verified:** Runtime color output, contrast-log values on G's saved presets, visual appearance, or baseline performance gates. G has not recorded the startup baseline; this branch must not be deployed or merged.
- **Manual check:** After baseline approval, switch dark/light modes, all background/card presets, and accents; confirm the current UI remains visually unchanged and inspect theme logs for adjustments/unmet targets.

Entries are in reverse commit order. Dates, hashes, subjects, and file lists come from `git log` and `git show`. Older verification notes are limited to what was retained in the prior handoff; this backfill does not claim fresh runtime tests. A commit cannot embed its own Git hash in its tree, so the documentation-only backfill commit is identified by its subject in the Git history rather than by a self-referential hash.

## 2026-11-29 — Record the isolated dashboard rebuild plan

- **Commit:** This docs-only plan commit; identify its hash by subject in `git log`.
- **What and why:** Added `UI-REBUILD.md` as the source of truth for the black-majority themed dashboard phases, user-approved values and constraints, baseline gates, and isolated branch workflow. Added a clean-room note to `THIRD-PARTY-NOTICES.md` for G's supplied Themeframework reference.
- **Files:** `docs/my-ui/UI-REBUILD.md`, `docs/my-ui/HANDOFF.md`, `docs/my-ui/CHANGELOG.md`, `docs/my-ui/TESTING.md`, `docs/my-ui/ARCHITECTURE.md`, `THIRD-PARTY-NOTICES.md`.
- **Verified:** Source search found no current `DWMWA_TRANSITIONS_FORCEDISABLED` setting. Existing source intentionally selects WPF software rendering; see `DECISIONS.md`.
- **Not verified:** UI runtime appearance and all baseline gates. No UI phase code is implemented or deployed by this docs-only item.
- **Manual check:** None for this docs-only plan. G's 520 px and 960 px visual review is recorded in `UI-REBUILD.md` for each UI phase.

## 2026-11-29 — Add opt-in startup tracing and measurement helper

- **Commit:** This code-and-docs commit; identify its hash by subject in `git log`.
- **What and why:** Added `NITROUS_TRACE=1` startup timestamps for key detection, handler entry, dashboard lookup, process launch, dashboard Main, WPF OnStartup, window construction, InitializeComponent, ViewModel construction, Show, pre-render assemblies, and ContentRendered. Nitro-key ticks travel to the dashboard as `--t0=<ticks>`. Created an ignored local PowerShell helper to summarize 10-run phase deltas, process memory, 60-second idle CPU, and temporary publish sizes.
- **Files:** `app/Diagnostics/StartupTrace.cs`, `app/Hooks/NitroKeyHook.cs`, `app/Program.cs`, `app/Ui/NitrousDashboard.xaml.cs`, `app/Ui/TrayApplication.cs`, `docs/my-ui/ARCHITECTURE.md`, `docs/my-ui/CHANGELOG.md`, `docs/my-ui/HANDOFF.md`, `docs/my-ui/TESTING.md`; local ignored `tools/measure-startup.ps1`.
- **Verified:** `git diff --check` passed. `dotnet build app\Nitrous.csproj -o "$env:TEMP\Nitrous-taskH-trace-build2"` succeeded with 0 errors and 2 `NU1900` warnings; output stayed in the temporary directory. PowerShell's parser accepted `tools/measure-startup.ps1`. No trace run, publish comparison, or startup measurement was performed.
- **Not verified:** Runtime event ordering, actual environment propagation through G's elevated deploy shell, trace-file parsing against live Nitro-key logs, and the measured startup/working-set/idle values.
- **Manual check:** After verifying Run setup again on the stable app, set `NITROUS_TRACE=1` in an elevated PowerShell session and deploy from that session. Run the helper for 10 physical key presses each in cold, warm, and already-visible states, then an idle sample and the optional temporary publish comparison. Keep the app on the stable Release path and report the results before any UI rebuild merge.

## 2026-11-29 — Remove duplicate setup entry and report startup task path

- **Commit:** This code-and-docs commit; identify its hash by subject in `git log`.
- **What and why:** Removed the second gear action from the navigation rail, leaving Run setup again in Setup > System. Added a theme-aware startup-task status line. Task reads and create/delete operations now run off the WPF UI thread. Enabling startup always deletes any prior registration and creates the task from `Environment.ProcessPath`.
- **Files:** `app/Managers/StartupManager.cs`, `app/Ui/DashboardViewModel.cs`, `app/Ui/FirstRunSetupViewModel.cs`, `app/Ui/NitrousDashboard.xaml`, `app/Ui/NitrousDashboard.xaml.cs`, `docs/my-ui/HANDOFF.md`, `docs/my-ui/ARCHITECTURE.md`, `docs/my-ui/DECISIONS.md`, `docs/my-ui/TESTING.md`, `docs/my-ui/CHANGELOG.md`.
- **Verified:** `git diff --check` passed. `dotnet build app\Nitrous.csproj -o "$env:TEMP\Nitrous-section2-build"` succeeded with 0 errors and 2 `NU1900` warnings; output stayed in the temporary directory. Source inspection confirms the rail now references only Dashboard, GPU, Lighting, and Setup, while Run setup again remains in Setup > System.
- **Not verified:** Live task query/replacement, status line rendering, overlay interaction at 520 px or 960 px, and shortcut repair on G's machine. G reports the stable Release install is active; the assistant did not inspect or alter its processes or task.
- **Manual check:** From Setup > System at 520 px and 960 px, click Run setup again; dismiss with Cancel and Finish; verify shortcut repair. Toggle Run on Startup off/on and check the task path line and `[startup-task]` logs. Confirm the task action using `Export-ScheduledTask -TaskName "Nitrous" | Select-String "<Command>"`.

## 2026-11-29 — Timestamp deployment diagnostics

- **Commit:** This script-and-docs commit; identify its hash by subject in `git log` because a commit cannot contain its own hash.
- **What and why:** Added timestamped console and file logging to `C:\Users\Gyan\Nitrous\deploy.log` for elevation state, installed executable, quit result, publish output/size, and started PID/path. UAC decline/failure is reported plainly before shutdown or publish. The self-elevation mechanism is unchanged.
- **Files:** `deploy.ps1`, `docs/my-ui/HANDOFF.md`, `docs/my-ui/ARCHITECTURE.md`, `docs/my-ui/TESTING.md`, `docs/my-ui/CHANGELOG.md`.
- **Verified:** PowerShell parser accepted the script. Static review confirms `Start-Process -Verb RunAs` receives `-NoProfile -ExecutionPolicy Bypass -File "<script path>"`, plus `-SkipStart` when supplied. Post-commit `dotnet build app\Nitrous.csproj -o "$env:TEMP\Nitrous-deploy-log-build"` succeeded with 0 errors and 2 `NU1900` warnings; output stayed in the temporary directory. The deployment script itself was not run.
- **Verified:** A read-only file check finds the stable executable present at 1,938,209 bytes. This does not prove that the running app uses it.
- **Not verified at commit time:** Actual UAC prompt/decline behavior, deploy.log output on G's machine, shutdown/publish/start, and the active executable path. G later reports a successful run on 2026-11-29 from a shell that was already elevated; the stable install is now reported active.
- **Manual check:** G reports the script completed and the stable install is running. When convenient, check `deploy.log` for each timestamped status; no further deploy run is requested here.

## 2026-11-29 — Make setup overlay available from the System page

- **Commit:** This code-and-docs commit; identify its hash by subject in `git log` because a commit cannot contain its own hash.
- **What and why:** Kept Run setup again in Setup > System, added Cancel, and added `[setup]` click/open/close logs. Setup opens directly regardless of `SetupCompleted`; optional Start Menu shortcut repair is deferred until after the overlay can render. A later follow-up removes the duplicate navigation-rail entry after G reported that it created a confusing second gear icon.
- **Files:** `app/Ui/FirstRunSetupViewModel.cs`, `app/Ui/NitrousDashboard.xaml`, `app/Ui/NitrousDashboard.xaml.cs`, `docs/my-ui/HANDOFF.md`, `docs/my-ui/TESTING.md`, `docs/my-ui/CHANGELOG.md`.
- **Verified:** Code-path review confirmed the original Click binding and data trigger. Post-commit `dotnet build app\Nitrous.csproj -o "$env:TEMP\Nitrous-setup-fix-build2"` succeeded with 0 errors and 2 `NU1900` warnings; output stayed in the temporary directory. The first build found an ambiguous `Application` name, which was qualified as the WPF type before the passing rebuild.
- **Not verified:** Click/render behavior on G's running executable, 520 px runtime layout, Finish/Cancel behavior, and shortcut repair. G later confirmed the stable Release install is running; this follow-up has not been manually exercised by G yet.
- **Manual check:** From Setup > System at 520 px and 960 px, open with Run setup, dismiss with Cancel, reopen and Finish, and confirm click/open/close log entries.

## 2026-11-29 — Stable deployment script

- **Commit:** This implementation-and-docs commit; identify its hash by the subject in `git log` (a commit cannot contain its own hash).
- **What and why:** Added root `deploy.ps1` for an elevated graceful shutdown, bounded process wait, Release single-file publish to the stable install path, and optional `-SkipStart`. During the first migration only, it sends `--quit` using the repo Debug executable because the stable executable is absent. It does not change the registered task or force-stop processes.
- **Files:** `deploy.ps1`, `docs/my-ui/HANDOFF.md`, `docs/my-ui/ARCHITECTURE.md`, `docs/my-ui/DECISIONS.md`, `docs/my-ui/TESTING.md`, `docs/my-ui/CHANGELOG.md`.
- **Verified:** PowerShell parser accepted the script. A temporary framework-dependent `win-x64` single-file Release publish succeeded and emitted only `Nitrous.exe` (1,934,113 bytes). The app was not launched. Post-commit `dotnet build app\Nitrous.csproj -o "$env:TEMP\Nitrous-taskF-build"` succeeded with 0 errors and 2 `NU1900` warnings; output stayed in the temporary directory.
- **Not verified:** UAC flow, graceful shutdown against a live engine, timeout behavior, actual stable-path install/start, shortcut repair, scheduled-task re-registration, or runtime behavior on G's machine. NU1900 remains due to unavailable vulnerability-feed access.
- **Manual check:** After G approves the first deployment, run `deploy.ps1 -SkipStart`, verify the process wait and stable output, launch the installed app, then toggle Start with Windows off/on. Run without `-SkipStart` only after reviewing that result.

## 2026-11-29 — Restore firmware fan Auto on graceful shutdown

- **Commit:** This code-and-docs commit; identify its hash by subject in `git log` (a commit cannot contain its own hash).
- **What and why:** The shared shutdown routine now restores firmware Auto when fixed Quiet/Medium speed or Medium fan curve control is active. It tracks and waits for the existing fan engine task, and serializes after an in-flight power apply. If a bounded wait times out, it logs and skips Auto to avoid a later custom write racing with restoration. The saved fan preference is left intact.
- **Files:** `app/Ui/TrayApplication.cs`, `docs/my-ui/HANDOFF.md`, `docs/my-ui/ARCHITECTURE.md`, `docs/my-ui/DECISIONS.md`, `docs/my-ui/TESTING.md`, `docs/my-ui/CHANGELOG.md`.
- **Verified:** Source review confirms all graceful engine exit routes already share this cleanup. Post-commit `dotnet build app\Nitrous.csproj -o "$env:TEMP\Nitrous-fan-build"` succeeded with 0 errors and 2 `NU1900` warnings; output stayed in the temporary directory. No runtime fan write was issued.
- **Not verified:** Firmware Auto behavior on G's ANV15-41 or timeout behavior; End task cannot run this code.
- **Manual check:** With the app running, Quit from Auto, fixed, and curve modes; confirm no extra fan write in Auto and that fixed/curve returns to firmware Auto. Then use End task only as a comparison: it cannot restore hardware state.

## 2026-11-29 — Scheduled-task facts and approved work

- **Commit:** This docs-only commit; identify its hash with `git log -1` (a commit cannot contain its own hash).
- **What and why:** Recorded G's exported task XML facts, approved Task F and fan-Auto shutdown work, and the required first-run task re-registration step.
- **Files:** `docs/my-ui/HANDOFF.md`, `docs/my-ui/ARCHITECTURE.md`, `docs/my-ui/DECISIONS.md`, `docs/my-ui/TESTING.md`, `docs/my-ui/CHANGELOG.md`.
- **Verified:** The task settings/action and approvals are supplied directly by G. No sandbox task query was repeated.
- **Not verified:** Runtime deploy behavior, shortcut repair from the stable path, and fan restoration on G's hardware.
- **Manual check:** After approved deployment, verify the shortcut path, toggle startup off/on, and confirm the task action points to the stable Release exe.

## 2026-11-29 — Documentation backfill

- **Commit:** This docs-only commit; identify its hash with `git log -1` (a commit cannot contain its own hash).
- **What and why:** Added the requested changelog, architecture, decisions, testing, rebase, and handoff notes so a new agent can continue without this chat.
- **Files:** `docs/my-ui/CHANGELOG.md`, `docs/my-ui/DECISIONS.md`, `docs/my-ui/ARCHITECTURE.md`, `docs/my-ui/TESTING.md`, `docs/my-ui/REBASE.md`, `docs/my-ui/HANDOFF.md`.
- **Verified:** Documentation cross-checked against `git log`, current source, and the accepted A–E handoff.
- **Not verified:** Runtime application behavior; this commit contains no code changes.
- **Manual check:** G can review the handoff and fill in the testing checklist as tests are run.

## 2026-11-29 — Setup restart wording

- **Commit:** `d200b00`
- **What and why:** Updated the Setup Quit card to say that Task Manager End task skips cleanup and a startup-task launch may restart within a minute. The registered task could not be queried in this session, so the wording is qualified.
- **Files:** `app/Ui/NitrousDashboard.xaml`.
- **Verified:** `dotnet build app/Nitrous.csproj` to a temporary output directory succeeded with 0 errors and 2 `NU1900` feed warnings.
- **Not verified:** The live task XML and the behavior of Task Manager End task on G's Windows build.
- **Manual check:** Read the card at minimum and default window widths; compare with the live task XML when G supplies it.

## 2026-11-29 — Shared graceful Quit cleanup

- **Commit:** `bac8539`
- **What and why:** Added a separate `Local\\Nitrous.QuitCommand` signal for `--quit`, so deployment can request engine shutdown and close the dashboard while the dashboard's own Quit button still closes itself. Graceful engine exits now set code 0; session ending is handled through the same cleanup.
- **Files:** `app/Helpers/EngineControlSignal.cs`, `app/Program.cs`, `app/Ui/TrayApplication.cs`.
- **Verified:** Temporary-output `dotnet build app/Nitrous.csproj` succeeded with 0 errors and 2 `NU1900` feed warnings. Source review confirmed both engine paths share CPU restore and resource teardown.
- **Not verified:** Runtime process exit codes, dashboard closure, and live Task Scheduler behavior. The normal output executable was locked; no process was stopped.
- **Manual check:** Test dashboard Quit, `Nitrous.exe --quit` with the dashboard open, update restart, and Windows logoff; confirm the dashboard and engine exit.

## 2026-11-29 — First-run setup and Start Menu shortcut

- **Commit:** `a944c8b`
- **What and why:** Added a first-run setup panel for the Start Menu shortcut, startup task, and tray icon. The shortcut is repaired on engine startup if its target executable path changes.
- **Files:** `app/Managers/ShortcutManager.cs`, `app/Ui/DashboardViewModel.cs`, `app/Ui/FirstRunSetupViewModel.cs`, `app/Ui/NitrousDashboard.xaml`, `app/Ui/NitrousDashboard.xaml.cs`, `app/Ui/TrayApplication.cs`.
- **Verified:** The prior task report records a successful build with 0 errors and 2 `NU1900` feed warnings; source review confirmed the shortcut path and saved setup choices.
- **Not verified:** Windows Script Host COM behavior, actual shortcut icon/target, UAC prompt, and task re-registration on G's machine.
- **Manual check:** Complete first-run setup; inspect shortcut target and icon; toggle startup and tray visibility; reopen Setup.

## 2026-11-29 — Tray visibility and Quit controls

- **Commit:** `3005f81`
- **What and why:** Added the Hide tray icon preference and a dashboard Quit flow that asks before requesting graceful engine cleanup.
- **Files:** `app/Helpers/EngineControlSignal.cs`, `app/Managers/StartupManager.cs`, `app/Program.cs`, `app/Ui/DashboardViewModel.cs`, `app/Ui/NitrousDashboard.xaml`, `app/Ui/NitrousDashboard.xaml.cs`, `app/Ui/TrayApplication.cs`.
- **Verified:** The prior task report records a successful build with 0 errors and 2 `NU1900` feed warnings. Later review confirmed the old tray Exit only restored backed-up CPU limits and did not reset fan, GPU, charge-limit, or Whisper state.
- **Not verified:** Runtime confirmation prompts, tray hiding, and hardware state after Quit.
- **Manual check:** Hide/show the tray icon, cancel Quit, then confirm Quit and inspect CPU/fan/GPU behavior.

## 2026-11-29 — Profile-controlled refresh rate

- **Commit:** `e6b80fd`
- **What and why:** Migrated legacy refresh selections to a fixed chosen rate and made the active profile own refresh rate on AC and battery.
- **Files:** `app/Enums/RefreshProfile.cs`, `app/Managers/DisplayManager.cs`, `app/Ui/DashboardViewModel.cs`, `app/Ui/NitrousDashboard.xaml`, `app/Ui/NitrousDashboard.xaml.cs`, `app/Ui/TrayApplication.cs`.
- **Verified:** Source review confirmed the one-time `RefreshMode=Auto` migration and that per-app rules do not set refresh. Build was not rerun for this documentation backfill.
- **Not verified:** Migration on an existing install, panel switching, charger transitions, and battery behavior on G's machine.
- **Manual check:** Check an existing Auto install, change profile refresh, plug/unplug power, and verify the selected rate remains fixed.

## 2026-11-29 — Opaque glass fallback

- **Commit:** `596aa76`
- **What and why:** Added an opaque root-surface fallback for unsupported Windows builds and DWM/composition failures; froze constructed palette brushes.
- **Files:** `app/Ui/NitrousDashboard.xaml.cs`, `app/Ui/Theme/ThemePalette.cs`.
- **Verified:** Source review confirmed the fallback paths and `Freeze()` calls. A debug-only forced-failure path asserts opacity. Build was not rerun for this documentation backfill.
- **Not verified:** Rendering on Windows below build 22621 or on a system where a DWM call fails.
- **Manual check:** Launch normally and use the debug forced-failure path to confirm the root stays opaque.

## 2026-11-28 — Dashboard width persistence

- **Commit:** `197deff`
- **What and why:** Applied saved base width and height at startup and retained the scaled window dimensions.
- **Files:** `app/Ui/NitrousDashboard.xaml.cs`.
- **Verified:** Commit/file history and current persistence code reviewed; build was not rerun for this backfill.
- **Not verified:** Resize/restore at multiple display scales and monitor configurations.
- **Manual check:** Resize, close/reopen, and change display scale; confirm dimensions and on-screen placement.

## 2026-11-28 — Removed stale title drag handler

- **Commit:** `abadbed`
- **What and why:** Removed obsolete title-bar drag wiring after the shell moved to native window chrome behavior.
- **Files:** `app/Ui/NitrousDashboard.xaml`.
- **Verified:** XAML diff reviewed; build was not rerun for this backfill.
- **Not verified:** Pointer behavior across caption controls and maximized/restored states.
- **Manual check:** Drag from the title region; verify buttons and resize borders still behave normally.

## 2026-11-28 — Dashboard and profile UI redesign

- **Commit:** `76c0a65`
- **What and why:** Reworked profile selection and the color/theme surface to follow the selected option-one direction and the existing color system.
- **Files:** `app/Ui/NitrousDashboard.xaml`, `app/Ui/ProfilesViewModel.cs`, `app/Ui/Theme/ThemeManager.cs`, `app/Ui/Theme/ThemePalette.cs`.
- **Verified:** Commit and implementation were reviewed from source; build was not rerun for this backfill.
- **Not verified:** UI fit, contrast, profile switching latency, and freeze behavior on G's laptop.
- **Manual check:** Switch themes and profiles; resize the dashboard; check labels, gradients, and tab content.

## 2026-11-28 — Navigation alignment compile fix

- **Commit:** `75ff155`
- **What and why:** Qualified the WPF alignment enum by type, fixing the earlier instance-member compile errors.
- **Files:** `app/Ui/NitrousDashboard.xaml.cs`.
- **Verified:** Source diff reviewed; build was not rerun for this backfill.
- **Not verified:** Runtime navigation layout.
- **Manual check:** Visit each dashboard tab at minimum and default widths.

## 2026-11-28 — User profiles and AC auto-apply

- **Commit:** `100dd27`
- **What and why:** Added JSON-backed user profiles with profile selection, editing, deletion, apply, and one AC auto-apply profile. Fixed-fan profiles store CPU/GPU speeds and disable curve mode.
- **Files:** `app/Managers/ProfileManager.cs`, `app/Ui/DashboardViewModel.cs`, `app/Ui/NitrousDashboard.xaml`, `app/Ui/NitrousDashboard.xaml.cs`, `app/Ui/ProfilesViewModel.cs`, `app/Ui/TrayApplication.cs`.
- **Verified:** Source review confirmed profile normalization and fixed-fan persistence; build was not rerun for this backfill.
- **Not verified:** Profile persistence across reboot or charger transitions on G's hardware.
- **Manual check:** Create, edit, delete, and apply a profile; test the AC auto profile and fixed fan behavior.

## 2026-11-28 — Resizable glass dashboard rail

- **Commit:** `0c78ddb`
- **What and why:** Replaced the prior dashboard shell with a resizable glass window and side rail, keeping theme resources in the shared palette.
- **Files:** `app/Ui/NitrousDashboard.xaml`, `app/Ui/NitrousDashboard.xaml.cs`, `app/Ui/Theme/ThemePalette.cs`.
- **Verified:** Commit and source history reviewed; build was not rerun for this backfill.
- **Not verified:** Snap, maximize, DPI changes, display-edge fit, and real hardware layout.
- **Manual check:** Resize, snap, minimize, maximize, restore, pin, switch tabs, and change display scale.

## 2026-11-29 — Responsive Overview bento

- **Commit:** `feat(ui): add responsive Overview bento` (hash is available from `git log`; a commit cannot contain its own hash).
- **What and why:** Replaced the Overview's compact CPU/GPU strip with a responsive Profile, CPU, GPU, Battery, RAM, and system-disk card layout. Added optional Network, Top five processes, and default-gateway Ping cards behind Setup switches, off by default. Cards use the existing semantic palette. RAM/disk rings use frozen arc geometries, existing frozen status brushes, and 5-point return hysteresis; CPU/GPU activity uses three prebuilt frozen shapes.
- **Sampling:** Reused the dashboard telemetry loop. Its existing timer now runs once per second for RAM; the existing Acer WMI, battery WMI, and NVML reads remain elapsed-gated at two seconds. Disk runs every 30 seconds, optional network every 2 seconds, top processes every 3 seconds, and optional gateway ping every 5 seconds. Overview samplers require the dashboard to be visible and the Overview page active. No new recurring timer or `Task.Run` loop was added.
- **Files:** `app/Ui/Controls/ResponsiveBentoPanel.cs`, `app/Ui/OverviewGaugeVisuals.cs`, `app/Ui/OverviewTelemetrySampler.cs`, `app/Ui/DashboardViewModel.cs`, `app/Ui/NitrousDashboard.xaml`, `app/Ui/NitrousDashboard.xaml.cs`, and the UI rebuild docs. Local ignored helper: `tools/measure-idle.ps1`.
- **Verified:** `dotnet build app\Nitrous.csproj -o "$env:TEMP\Nitrous-ui-phase3b-build-final"` succeeded with 0 errors and 3 `NU1900` warnings because NuGet's vulnerability feed was unreachable. `git diff --check` reported no whitespace errors.
- **Not verified:** Runtime layout at 520/960 px, sensor accuracy, threshold appearance, optional-card behavior, sample CPU/allocation cost, dGPU idle behavior, and the 0.5 percentage-point sampler gate. No deploy, launch, measurement, or live process/task/registry change was made.
- **Manual check:** Review the Overview at 520 px and 960 px; switch tabs and minimize/hide to confirm samplers pause; enable each optional card individually; confirm Ping uses the gateway; check existing controls below the bento; run the 60-second idle helper with optional cards off and on after the UI phase is approved for review.
