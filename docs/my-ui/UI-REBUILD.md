# Dashboard UI rebuild

## Status and source of truth

This document records the implementation and verification status of the rebuild. G is happy with startup speed and cancelled the startup baseline and 30-press protocol. The replacement gates are static checks, a build with 0 errors, and G's own startup-feel judgement after deployment. UI phases 1, 2, 3, 3b, 3c, and 4 are merged into `my-ui` by a normal merge commit; their original phase commits remain individually revertible.

The 2026-11-30 Nitrous redesign mockup and its attached task supersede the earlier shell/page styling in this document. Use the existing `ThemeManager` and `ThemePalette`; keep a solid dark surface with the palette accent gradient and radial accent glows, a shared top header and centered pill navigation, the Overview ring/network grouping, two-column GPU view, and three-card Setup > Theme. Keep the existing Lighting page reachable from the top navigation so no feature is lost. Window opening remains immediate; skip texture, blur, Mica, Acrylic, images, and webfonts.

## Clean-room and rendering constraints

The supplied reference describes Crest as GPL-3.0. Do not open, fetch, or copy Crest's repository or source. Implement the specified values and algorithms independently using Nitrous code and APIs. The reference file itself is not copied into this repository. `THIRD-PARTY-NOTICES.md` records the reference and clean-room boundary.

`Program.RunDashboard` deliberately uses WPF software rendering. Keep that setting: hardware rendering adds GPU memory and startup cost and can wake the sleeping RTX 3050. Do not use bitmap caching as an animation shortcut. No screen capture, shader, refraction, embedded font, spring library, material color utility package, or new assembly/package may be introduced.

No phase may add a timer, resident process, or dedicated polling loop. Overview sampling must reuse the existing dashboard telemetry tick and run only while Overview is visible and the window is not minimized. The selected redesign setting defaults Animations to on when the key is missing; saved preferences remain intact and Windows animation settings still gate motion. Motion is finite and only runs on interaction or reveal. Freeze brushes and reusable animation objects.

## Merge gates (updated by G)

Static checks: every brush frozen; no new timers, `CompositionTarget.Rendering` handlers, packages, or assemblies; no `DropShadowEffect` or `BlurEffect`; and no animation clock left running after completion. Require a build with 0 errors. G judges startup feel after deployment. If a phase is slow or broken, revert that phase commit before broad investigation. The startup baseline/30-press protocol and prior metrics-based gates are cancelled.

## Phase 1 — Tokens and contrast resolver

**Legacy phase complete and merged**; the new redesign replaces its original visual target.

## Redesign implementation status

### R1 — Tokens, glows, and centered shell

**Built:** Added frozen palette-driven radial accent glows and a compact selected-tab pill, moved navigation into the 64-DIP header at widths from 1020 DIP while retaining the compact row below, and restyled the power status chip. High contrast maps glows to transparent and the selected pill to Windows highlight colors. Build succeeded with 0 errors; static checks passed. Captures at 1040×820 and 1120×600 are in `C:\Users\Gyan\Documents\Codex\Nitrous-Captures`. The 1120×600 Dashboard still needs R3's fit work; runtime DWM behavior remains unverified.

### R2 — Shared cards and controls

**Built:** Added frozen palette-driven card/control/segmented resources, updated shared card, button, select, segmented and toggle templates, and changed accent swatches to 30-DIP circles with selected page-color and white rings. Existing user settings and actions stay wired; this phase adds no settings or samplers. Build succeeded with 0 errors; static checks passed. Preview captures at 1040×820 and 1120×600 cover Overview, GPU, and Setup > Theme in the capture folder documented by the changelog.

### R3 — Dashboard

**Built:** Quick Profile is first, the four live rings and Network occupy a responsive two-card row (side by side from 900 DIP; stacked below), immediate controls follow, and the temperature graph sits below the first view. The default 1120×600 view fits the profile, metrics, network, and controls before the graph. Process sampling is opt-in and reads only while its Network disclosure is expanded. Primary-display refresh changes apply immediately and persist to the active profile (`0` for Auto); external display selections remain per-monitor. The current-session history uses a 450-entry in-memory queue and begins sampling when the dashboard is visible. Build succeeded with 0 errors; static checks passed. Captures and their real/preview data limits are in the R3 changelog entry.

### R4 — GPU

**Built:** Added a GPU identity header, six data-backed stat tiles with 6-DIP bars, a larger power-history card, and a responsive chart/tuning layout that switches at 900 DIP. Clock maxima come from NVML in the existing awake GPU telemetry pass; the existing D3 access guard, profile tuning controls, MUX/DDS/vendor actions, and page-only polling remain. No settings, polling loops, packages, or assemblies were added. The default size fallback is 1120×600 with a 520×480 minimum; saved window dimensions are preserved. Build and static checks passed. Captures at 520×600, 960×820, 1040×820, and 1120×600 are synthetic GPU previews and are listed in the R4 changelog entry. Live hardware behavior remains for G to check after deployment.

### R5 — Setup > Theme

**Built:** Theme settings are arranged as Appearance, Accent, and Resource Use cards. Accent and Resource Use share the right column at 900 DIP and above; all three stack below 900 DIP. Existing appearance/accent controls and theme import/export remain connected, and `Window material` stays hidden for the Solid-only build. Resource Use moves the existing process-list opt-in and adds `PauseWhenHidden` (default on) plus `DashboardUpdateIntervalSeconds` (1/2/5 seconds, default 1). These update the existing dashboard sampler and its existing `PeriodicTimer`; no new timer, loop, package, assembly, or brush was added. A missing Animations preference now defaults to on, still respects `SystemParameters.ClientAreaAnimation`, and shows the specified Setup hint/log when Windows motion is off. Build succeeded with 0 errors and 2 `NU1900` warnings. Static checks found no banned render effects/storyboards, no project-reference changes, `RenderMode.SoftwareOnly` remains set, existing finite motion clears completed animations, and `git diff --check` passed. Required captures at 1040×820 and 1120×600, plus 960×820 and narrow 520-DIP previews, are listed in the R5 changelog entry; captures use local settings, not G's installation. A capture-only `setup-theme-resources` target shows the narrow Accent and Resource Use cards in one viewport; runtime interaction still needs G's review.

### R6 — Motion polish

**Built from existing commits:** The requested page switch (`e0907a5`), navigation pill (`083a64a`), hover (`95ac888`), press (`479ee1f`), first-open reveal (`b713aad`), profile-selection feedback (`971e400`), CPU burst cap (`005c00f`), and horizontal top-nav alignment (`a61c175`) are already on `my-ui`. R5 changed the missing `WindowAnimationsEnabled` default to on while retaining the Windows animation preference. A history audit found no missing interaction-motion component, so R6 required no additional source animation or clocks. R5's static checks and 1040×820/1120×600 captures cover the unchanged rendering tree. Runtime motion and CPU feel remain for G to judge after deployment; no baseline was requested.

Build one frozen palette from the resolved foreground, background, and accent. Preserve the existing user-selected accent and saved theme choices; do not create a second hard-coded color system. Nitrous keeps its existing shipped violet accent (`#B388FF`); the reference's blue accent is not a replacement default. The semantic accent token follows the selected Nitrous accent, and status/link tokens are adjusted against the active theme. Include:

- Dark-side label alpha levels: 0.96, 0.58, 0.34, and 0.18; light-side levels: 1.0, 0.68, 0.56, and 0.30.
- Dark-side surface fills at 0.06, 0.10, and 0.16 alpha and separator at 0.08; light-side fills at 0.04, 0.07, and 0.12 and separator at 0.10. The dark elevated surface is `#1c1c1e`; the light elevated surface blends the selected background 80% toward white.
- Semantic status defaults: success `#30d158`, critical `#ff453a`, warning `#ff9f0a`, caution `#ffd60a`; link is `#419cff` on dark surfaces and `#0066cc` on light surfaces. The semantic accent follows Nitrous's selected accent.
- A dark-side classification when background relative luminance is below 0.18.
- `ensureContrast`: check each token against its specified background/fill surfaces; scan both HSL lightness directions in 256 steps, then bisect 12 times while preserving hue and saturation. Resolve once per theme application and log any adjustment or unmet target.
- Freeze every semantic brush. Existing resources and the current default accent remain available so this phase does not change the UI before later phases consume the new tokens.

Theme changes are an immediate frozen-brush swap. No color crossfade.

## Phase 2 — Backdrop

Add Setup choices for Mica (default), Acrylic (opt-in), and Solid. Keep the existing opaque root fallback when Windows is older than 22621 or a DWM call fails. High contrast uses system colors and Solid. Mica/Acrylic use static 1 px rim gradients and tinted translucent surfaces. Do not add screen capture, blur effects, shaders, or timers.

Persist the choice as `WindowBackdrop`. Use the DWM system backdrop values `DWMSBT_MAINWINDOW` (2, Mica), `DWMSBT_TRANSIENTWINDOW` (3, Desktop Acrylic), and `DWMSBT_NONE` (1, Solid). Accessibility/high-contrast changes rebuild the palette from Windows system colors and force Solid while retaining the saved backdrop choice for when high contrast is turned off.

## Phase 3 — Typography and controls

Use Segoe UI Variable Text and Display families when available. Apply the scale and line heights from the supplied reference: 11/14, 12/16, 13/18, 15/20, and 22/26 px. Do not add letter spacing; keep secondary text at least 12 px.

Restyle switches, sliders, segmented controls, buttons, inputs, rows, and groups with static templates and the dimensions in reference Section 9. Keep all existing controls and their functionality. Avoid broad edits to the large dashboard XAML/code-behind files.

The shared type resources use 11/14 captions, 12/16 footnotes, 13/18 body, 15/20 title, and 22/26 display. Text using the theme's secondary/tertiary/body brushes is at least 12 px (13 px for body). User-selected fonts remain supported; Automatic prefers Segoe UI Variable Text/Display when installed and falls back to the Windows UI font. Existing 4 px slider track, 20 px hit area, and 14 px thumb already match the compact reference dimensions.

## Phase 3b — Overview bento

Create a responsive Overview card layout with radius 24, inner radius 16, 8–10 px gaps, 16 px padding, translucent fill-1 cards, and no card borders. Use one 26–28 px semibold primary value per card and 12 px minimum secondary text in label-2.

- Use 2 columns below 640 px and 3–4 columns from 900 px. One custom panel may re-measure on `SizeChanged`.
- Cards, in order: wide Profile (chips, power mode, fan mode, Apply), CPU, GPU, Battery, RAM ring, Disk ring.
- Network, Processes, and Ping are optional and default off behind a Setup toggle. Leave their existing controls on their own pages; remove nothing.
- Ring gauges use a `Path`/`ArcSegment`, update only when the value changes by at least 1 point, and use cached frozen brushes. Thresholds are green below 60, orange 60–85, red above 85, with a 5-point dead band.
- Blob visuals use three prebuilt frozen shapes; switch at 40% and 80%, down below 35% and 75%. No morphing.
- RAM samples every 1 s with `GlobalMemoryStatusEx`; disk every 30 s; network every 2 s from interface counters; opt-in top-five processes every 3 s; opt-in ping every 5 s. No public-IP lookup. Use the existing dashboard telemetry tick with elapsed-time gates; never run these samplers in the engine.
- Add local ignored `tools/measure-idle.ps1` for a 60-second CPU, working-set, and GC-allocation sample with the dashboard visible and idle.

If these samplers cannot be visibility-gated inside the existing telemetry tick without adding another timer or worker, stop and report that blocker before adding a new polling mechanism.

**Implementation status — merged, gated by static checks:** The responsive panel and six core cards are integrated into my-ui. The existing dashboard telemetry timer is reused at a one-second interval for RAM; Acer WMI, battery WMI, and NVML reads remain elapsed-gated at two seconds. Disk/network/process/ping samplers use their specified elapsed gates, run only on visible Overview, and the three optional cards are disabled by default. No additional timer object or worker was introduced. The ignored idle helper is present. Startup measurements and the former sampler CPU threshold are cancelled; acceptance follows the replacement static checks, zero-error build, and G post-deploy startup-feel judgment.

## Phase 3c — Motion pack

Respect `SystemParameters.ClientAreaAnimation`: when false, apply the final state immediately. Animate only Opacity and RenderTransform on small elements, only on user interaction or open. Do not animate Width, Height, Margin, telemetry values, or gauges. No loops or staggering.

Use `FillBehavior.Stop`, write the final value directly, and freeze/reuse animation objects. Entrances use KeySpline `0.23,1 0.32,1`; moves use `0.77,0 0.175,1`; exits are shorter than entrances. No `DropShadowEffect`, `BlurEffect`, timer, `CompositionTarget.Rendering`, or new thread.

Add a Setup toggle, “Animations”, on by default so G can disable motion. It controls `DWMWA_TRANSITIONS_FORCEDISABLED`. Phase 3c sets this attribute from the preference. Under `NITROUS_TRACE=1` only, log `[motion] <name> cpu_ms=<TotalProcessorTime delta>` and cap a burst at 30 ms CPU. Each finite clock is detached when its animation completes.

**Implementation status — merged, gated by static checks:** Phase 3c adds frozen/reused opacity and vertical-translation entrance timelines for the profile editor and setup wizard. Motion defaults on, is disabled by the Setup toggle or `SystemParameters.ClientAreaAnimation`, and runs only when those modal states are opened after the first rendered frame. Dismissals and the first-run frame remain immediate; minimize/restore does not replay motion. No animation clock remains attached after completion. Merged static checks and the zero-error build passed; runtime motion remains for G review. Startup measurement gates are cancelled.

### Requested interaction motion status

| Interaction | Motion | Status |
| --- | --- | --- |
| Page switch | Incoming page opacity 0→1 and vertical offset 8→0, 180 ms; outgoing page hides instantly. | Built; runtime review pending. |
| Navigation pill | Horizontal slide to the active rail item, 200 ms. | Built with page-switch sequencing; runtime review pending. |
| Hover | Small-element opacity/transform response, 120 ms. | Built; runtime review pending. |
| Press | 140 ms press and 160 ms release. | Built; runtime review pending. |
| Page reveal | 100 ms on the first open only. | Built; runtime review pending. |
| Profile selection | A different Quick Profile tile fades from 86% to full opacity over 160 ms. | Built; runtime review pending. |

Entrances use `KeySpline(0.23,1,0.32,1)`; moves use `KeySpline(0.77,0,0.175,1)`. Motion uses code-created, finite animations with `FillBehavior.Stop`, completion cleanup, and direct final values. The dashboard stays on software rendering. Under `NITROUS_TRACE=1`, each completed motion records process CPU time and the existing serial burst guard stops starting additional motion after 30 ms of measured CPU until a 500 ms quiet period. If a page switch itself exceeds 30 ms CPU, remaining pill motion ends at the budget boundary and later page switches use 120 ms. Runtime CPU cost on G's laptop is not measured in the source build.

## Phase 4 — Themes

- Use precomputed preset constants; do not add a Material color-utilities dependency.
- Add an OS-accent theme read from the registry when the theme selector opens.
- Evaluate day/night when Nitrous opens; add no timer.
- Add user-action-only JSON import/export. Limit files to 64 KB, require valid JSON and valid color values, reject unknown keys and unsupported newer formats, and never overwrite an existing file.
- Accept optional background, foreground, secondary, tertiary, accent, link, warning, critical, success, and elevated colors. Preserve system colors in high contrast.

**Implementation status — merged, gated by static checks:** Phase 4 keeps the existing precomputed dark/light preset arrays, adds Day / Night (local 07:00–19:00) and refreshes it only at app startup or when Appearance opens. The Windows DWM `ColorizationColor` registry value is read at startup and when Appearance opens; the existing WPF system color is the fallback. Theme files use the strict `format: 1` schema, a 64 KB limit, supported CSS color forms, unknown/duplicate key rejection, and `CreateNew` writes for both imports and exports. Imported themes are stored under `%LOCALAPPDATA%\Nitrous\Themes`, applied through the existing palette/contrast resolver, and high contrast continues to use Windows system colors. Build succeeded to a temporary output folder with 0 errors and 3 `NU1900` warnings. File dialogs, palette appearance, registry values, contrast, and the 520/960 px layouts have not been exercised at runtime. The phase is merged; runtime appearance and user interaction remain for G review.

## Deferred or rejected

Do not build the contour texture unless G asks. Do not build WebGL-style glass, screen capture, refraction, Liquid Glass+, live shaders, spring-physics libraries, embedded fonts, color crossfades, dock magnification, notch geometry, or hardware rendering.

Later feature queue, after this rebuild: tray profile list and OSD name flash (implemented, runtime review pending); on-battery profile; profile-cycling hotkey; `FanCurveWindow` restyle (inspect `AllowsTransparency` first); per-profile GPU offsets, charge limit, and keyboard lighting.

## Branch, commits, and review

The 0.20 update created both versioned backups before fetching/rebasing, rebased my-ui and ui-rebuild onto the same upstream base, then merged ui-rebuild normally into my-ui. Merge/install gating follows the static checks and zero-error build above; no startup baseline is required. Keep future UI changes in phase-sized commits and update this status record.

Make one commit per redesign phase R1–R6. Each code-phase commit updates this plan, `HANDOFF.md`, `CHANGELOG.md`, and any affected architecture/decision/testing notes, then runs `dotnet build app\Nitrous.csproj` into a temporary output directory. Do not run the deploy script or alter G's live task, registry, engine, or dashboard.

Captures at 520 px and 960 px were generated for Overview, GPU, Setup > System, Appearance, profile editor, and setup overlay. They are design/capture-tool previews, not a substitute for G review of the deployed runtime. G should review the rail, gradient/backdrop, text wrapping, all tabs/controls, Overview columns/cards, high contrast, and theme switching. Report verified and unverified behavior, build result, and a short manual checklist for future phases.
