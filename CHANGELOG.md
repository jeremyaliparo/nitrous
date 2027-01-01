# Changelog

All notable changes to Nitrous are documented here. The GitHub release for a version is
published from the matching section of this file.

## 0.28.0 - 2027-01-01

### Added

- **Two monochrome tray icon styles.** Nitrous monochrome (rounded N) and Nitro monochrome (angular N) draw the mark in a single ink colour that follows the Windows taskbar light/dark theme, so the glyph stays legible on either taskbar. Tray icon options are now Nitrous, Nitrous monochrome, Nitro monochrome, Mode colour, and CPU + GPU temperatures.
- **Redesigned Custom Fan Curve editor and engine.** Added per-profile tabs (`Quiet`, `Balanced`, `Performance`, `Turbo`) with a live-profile dot and Eco lock badge, live temp/RPM operating-point overlay, variable 2–8 waypoints with hover tooltips and a precision numeric strip, keyboard nudging (`Arrows`, `Shift`, `Tab`, `Del`), undo/redo, ghost curve overlay for the opposite fan, `90°C+` hot-zone shading and low-speed warning banner, wired `Sync` and copy actions, built-in and custom saved presets, clipboard import/export, 10 s acoustic **Test** auditioning (with auto-expiring tray lease), temperature smoothing response (`Instant`, `3s`, `5s` — bypassed at `≥ 90°C`), and sleeping-dGPU fan policy (`Follow CPU`, `Min 1%`, `Fixed`) without waking a sleeping dGPU. All new labels are translated across all 9 UI languages.
- **Live theme syncing for the Custom Fan Curve editor.** The editor now follows the active dashboard's exact **Background** and **Sections** palette — Desktop (`DesktopBgBrush` / `DesktopPanelBrush`) or Compact (`WindowBgBrush` / `CardBgBrush`) — along with nested inner surfaces and borders, **Corners**, **Mode** (Dark / Light shadow and glow), **Accent**, **Font**, **Window opacity**, and **Temperature unit**, updating live while open.

### Changed

- **Redesigned Silicon GPU tuning and CPU power cards.** Grouped **GPU TUNING** into rounded **Clock offsets** (with **Allow negative offsets** and its danger warning moved inside the offset group it modifies) and stacked **Thermal & boost caps** (with min/max scale ticks and the boost-cap hint beneath its slider), balanced **CPU POWER** with **Processor boost** (softened `Restore` action) and an **Active limits** summary tile beside **Power limits**, added uniform inline-editable rounded compound numeric inputs for both GPU offsets/clock cap and CPU PL1/PL2/PPT/EDC/TDC (supporting `Enter` and focus-out commit with clamping), and unified sentence-case `Reset` / `Apply` footers with active-profile context. All new headers are translated across all 9 UI languages.
- **Pixel-faithful Hardware Overlay preview.** Rebuilt the preview in Desktop **Setup > Theme > Hardware HUD & tray** to render directly through `HardwareOverlayForm`'s own GDI+ pipeline inside a miniature screen viewport with a rounded clip matching the corner style, a subtle micro-grid backdrop with a **Dark** / **Light** contrast toggle, a compact footer showing the position and dimensions, host-scale-compensated **Fit** / **1:1** toggling (button or double-click) with drag-to-pan and non-trapping scroll-wheel forwarding, and a tighter viewport height that keeps all 4 metric groups visible at 1280×820. Now updates live on position, size, temperature unit, corner style, UI scale, and mode-colour changes; all new labels are translated across all 9 UI languages.
- **Pixel-faithful Toast and Tray preview.** Rebuilt the right-hand preview in Desktop **Setup > Theme > Hardware HUD & tray** to render directly through `OsdForm` and `TrayIconRenderer` inside a miniature desktop + taskbar viewport with a rounded clip, a **Dark** / **Light** backdrop toggle that also flips monochrome tray icon ink, a footer showing position, size, and duration, host-scale compensation, a replayable 160 ms slide+fade entrance animation, and live updates across all toast, tray (including dual CPU + GPU temperature icons), temperature unit, corner style, UI scale, and mode-colour controls.
- **Upgraded Setup page search.** Rebuilt search across all 6 Setup tabs with a 31-entry index covering every setting (including **Background & sections**, **Show scrollbars**, **Battery health**, and non-RGB firmware backlight controls), tightened multi-token/fuzzy/UK-US/diacritic matching with English + localized lookup, matched-term highlighting and sub-label badges, `Ctrl+F` focus (bypassing hotkey capture boxes) with `Up`/`Down`/`Enter`/`Escape` keyboard navigation and pointer-following active card highlight, viewport-aware scroll-to-setting (keeping the top bar visible when the target fits) with a visible accent highlight hold/fade pulse, immediate RGB keyboard firmware-backlight gating, a properly aligned search icon and `Ctrl+F` hint, and clickable empty-state topic chips. All new labels are translated across all 9 UI languages.

### Fixed

- **Desktop window stays maximised when restored from the taskbar.** Minimising a maximised Desktop dashboard and restoring it from its taskbar button used to bring it back as a restored 1280×820 window because the shell's second restore cleared the maximised state; the window now returns maximised, including when the taskbar button is double-clicked.
- **NVIDIA tools no longer crash Nitrous at startup on localized Windows.** Start Menu shortcut detection now skips inaccessible folders and NTFS reparse points (such as the pt-BR `Programas` junction) and materializes the shortcut list inside its error handling, so an `UnauthorizedAccessException` can no longer escape tray initialization.
- **Custom Fan Curve save, layout and tray wake-up fixes.** `SAVE & APPLY` now activates curve override transactionally while `Cancel` discards unsaved curve, toggle, ramp, response and sleep edits with a dirty prompt on close; saving immediately wakes the tray fan engine and resets ramp/smoother state via `FanCurveChangeSignal`; axis labels and gridlines align exactly with `14 px` plot padding so the `(30°C, 1%)` handle no longer overlaps `1%`; hover/drag tooltips clamp inside the plot and flip near the top edge; dragging no longer cancels on `MouseLeave`; radio groups for `RAMP DOWN`, `RESPONSE` and `dGPU SLEEP` are isolated; and Desktop mode opens the editor modelessly as a single instance.

- **SCENES active indicators now update live on AC/DC Auto-switch.** When the tray applies the Auto-switch scene while the SCENES page is open, the active pill, saved-scene Active badge, editor badge and Apply/Applied button refresh immediately on both Desktop and Compact without leaving the page, preserving the current editor selection and unsaved edits.
- **Overlay FPS works when the HUD is enabled after a game is already running.** The DirectX presentation ETW session is now created when Nitrous starts and kept alive while DXGI/D3D9 providers are enabled only while FPS metrics are active, so enabling the HUD mid-game no longer fails with `Access is denied` on EAC-protected titles and leaving the FPS counter at `--`.
- **HUD toggle stays in sync with the hotkey and tray menu.** `Setup > Theme > Hardware HUD & tray` now updates its toggle and control enabling when `Shift+Divide` or the tray menu changes the overlay, on both Desktop and Compact.
- **Implausible GPU power spikes in the HUD are ignored.** NVML power samples above twice the enforced/maximum limit (or 1000 W) are dropped to `-- W` instead of briefly showing readings such as 15823.8 W after a D3 sleep/wake transition.
- **Tray Power Mode submenu now follows a scene that changes the mode.** With AC/DC Auto-Switch enabled, applying a manual scene such as Gaming occasion (Turbo + Max fans) left the tray Power Mode checkmark on the Auto-Switch scene's Balanced profile; the tray menu now resolves the active scene's profile override first, matching the hardware mode and the Scenes submenu.
- **Custom Fan Curve editor refinements.** Undo now restores every profile's curve and the option drafts (enable override, ramp down, response, dGPU sleep, keep ascending); an edited preset is marked `(modified)` and the dropdown still resets on profile switch; the ≥ 90°C low-speed check shows a warning dot on the affected profile pill; hovering the plot shows the interpolated temperature and speed; Snap to grid and Show ghost persist between opens; the footer hint documents Tab and Ctrl+Z/Y; Reset, Sync, add/remove, **Keep ascending**, and the toolbar actions (**Save preset**, **Delete**, **CPU → GPU / GPU → CPU**, **Copy to all**, **Export**, **Import**) have localized tooltips (the copy tooltip tracks the active tab); SAVE is disabled until there is a change, and closing with unsaved changes shows an in-window Save / Discard / Cancel prompt instead of a message box. All new labels are translated across all 9 UI languages.

## 0.27.0 - 2026-12-28

### Added

- **Redesigned Desktop dashboard UI.** All five Desktop pages (**Dash**, **Silicon**, **Light**, **Scenes**, **Setup** across all 6 categories) have been rebuilt with a calmer, rounded design system while preserving all real hardware controls, safety invariants and theme support: merged command bar, calm AC/battery and D3 sleeping GPU indicators, fluid `RadialArcGauge` and rounded `SegmentedMeter`, collapsible CPU limits explainer, clickable 4-zone keyboard preview with lid badge and 3-way Sync selector, master-detail Scenes editor with live "If applied now" diff and per-setting include checkboxes, horizontal Setup category bar with live cross-category search, Theme sub-tabs (**App & window** / **Hardware HUD & tray**) with live HUD and toast previews, grouped 18-sensor picker, and full-width Microphone Guard cards. All new labels are translated across all 9 UI languages; the Compact card is unchanged.
- **FPS overlay diagnostics.** The overlay FPS monitor now logs which foreground process it tracks or ignores, the first accepted frame, and a present-starts / accepted-frames summary when the target changes or monitoring stops, so a diagnostics bundle shows where frame capture stops on games that stay at `--`; FPS measurement behavior is unchanged.
- **Opt-in saved backlight brightness at startup for brightness-only keyboards.** A new **Apply saved backlight brightness at startup** toggle (off by default) under **Setup > Keyboard** on both dashboards writes the saved backlight level once when the tray starts, so single-colour models such as the ANV15-52 no longer return to 100% on a cold boot; manual Fn-key changes still stick afterwards, while power-mode switches, post-boot re-sends and Scene switches keep the 0.26.0 behaviour of leaving brightness alone. The label and description are translated across all 9 UI languages.
- **One-time full charge.** A **Charge to 100% once** button in **Setup > Power** on both dashboards and the Desktop **DASH** battery card temporarily lifts the 80% charge limit and re-enables it automatically when the battery reaches 100%, driven by Windows battery-percentage power notifications with no new polling. It starts only while the 80% limit is on, the charger is connected and calibration is not running; the status line shows progress, **Cancel** restores the limit immediately, and turning the limit off cancels the one-time charge.

### Changed

- **SCENES page cleanup and starter descriptions.** Removed the per-scene Apply buttons from the Saved Scenes cards (clicking a scene opens it in the editor, whose button applies it), turned the active scene's button into a muted disabled **Applied** state that re-enables as **Re-apply** when the machine drifts or edits are pending, added a muted **Scene description...** placeholder, and gave the three starter scenes one-line default descriptions with a one-time migration that fills existing starter scenes without overwriting user text.
- **Unhandled firmware events are now logged with their payload.** APGeEvent details other than the mode key or a recognised touchpad toggle are logged as hex (first 16 bytes), so model-specific hotkey events such as the ANV15-52 touchpad re-enable can be identified from a diagnostics bundle.
- **Reimagined Nitrous logo (Twin Conduit).** Replaced the legacy mark with the v0.27 Violet–Cyan Twin Conduit design across the app icon (`icon.ico`), tray, Desktop and Compact dashboard title bars, OSD, favicons, docs site inline SVGs, social previews, and README hero. Acer's separate Nitro OSD glyph (`osd-nitro-n.png`) is unchanged.
- **Underline highlight for Setup category tabs.** Active category tabs in **Setup** on both dashboards now highlight in the accent colour with the 2 px sliding bottom underline bar (matching the Compact bottom navigation bar) instead of a full box outline and wash fill.
- **Thinner scrollbars.** Scrollbar thickness reduced from 8 px to 6 px.

### Fixed

- **Desktop Scenes description no longer clipped on open.** The description box's fixed height starved its content host (viewport smaller than the text line), cutting off the bottom of the text until the box was focused; it now sizes to its content with a minimum height, like the scene name box.
- **AUTO-SWITCH pill text is baseline-aligned on SETUP > Power.** `Performance · 80%` now renders in one TextBlock with Runs so the Bahnschrift label and Cascadia Mono charge percentage share a baseline.
- **Setup categories no longer jump vertically when switching tabs.** Category transitions now slide horizontally like page changes; the content no longer starts offset below the Setup bar and settles upward, which was most noticeable on Keyboard while its one-time firmware probe ran.
- **Backlight auto-off no longer locks or loses 1 minute after an unsupported value.** Selecting 5 minutes on an EC HID controller that stores only 0/30/60 seconds (e.g. the ANV15-52) was treated as a controller-wide refusal, disabled the dropdown and permanently dropped the 1-minute option on the next open; a read-back mismatch is now handled as that value only, the box stays enabled with the full list, the selection returns to the controller-reported value with the existing status message, `KbBacklightTimeout` is saved only after a verified write, and the stale persisted refusal is cleared on both dashboards.
- **Desktop SCENES page no longer crashes while loading.** Its PL1 slider's `ValueChanged` handler ran during XAML parsing before the PL2 slider existed, throwing a `NullReferenceException` on Intel laptops such as the ANV15-52 (blank SCENES from DASH/SILICON, unresponsive from SETUP); the page now stays in its loading state until construction finishes, so SCENES opens normally from every tab.
- **Tab underline bars no longer disappear after switching pages and returning.** `SlidingTrack` checked child `RadioButton.IsVisible` during the parent container's top-down `IsVisibleChanged` notification, when children still reported `false`, collapsing the 2 px accent underline until another tab was clicked or resized; it now walks `Visibility` up to the host and queues a `Loaded` re-snap on both dashboards.
- **Enabled toggle switches no longer render off on the first Setup category open.** On both dashboards, toggles in a Setup category panel that started collapsed (e.g. Setup > System and Setup > Theme on first reveal) applied their template after the first visibility/checked change, so the knob/checked overlays stayed at their off defaults until switching category and back; the toggle motion now applies the template before positioning the knob.
- **74 audit fixes across Desktop UI, hardware safety and the tray.** Cross-process mutexes and the NVML clock guard now fail closed, FPS capture handles 32-bit WoW64 targets, CPU power writes respect the ManageCpuPower gate, and CoolBoost is guarded against re-entrancy; lighting key, lid-logo, effect and sync paths are corrected, and the scene editor handles auto-switch, its live diff, Intel PL caps and new scenes correctly. Hotkey capture now accepts Alt/F10 combinations and Tab, Setup search is localized across all 9 UI languages with 2-column row layouts, and Desktop/Tray scene and app-profile state stays in sync, including restart failure handling. Light mode gets contrast and surface fixes, plus medium/low races, layout, localization and disposal corrections throughout.
- **Touchpad OSD restored on the ANV15-52.** Fn+F10 toggle now shows TOUCHPAD ENABLED/DISABLED again: the ANV15-52 sends enable state byte `02` in the `01 82 02` event while the AN16S-61 sends `01`; both are mapped to enabled.
- **Scene CPU tuning now follows Manage CPU power.** SCENES (Desktop + Compact) disables CPU boost/limits with a muted note (all 9 locales) while Manage CPU power is off, hides the Silicon active-scene boost override warning, and stops recording the unapplied live boost back into the active scene; stored scene CPU tuning is preserved when saving while off.
- **SCENES active button no longer flashes Re-apply after applying.** The button holds muted Applied for up to 3 s while the tray applies, clearing once live settings match.
- **Deactivating a scene restores the CPU boost it overrode.** Switching from a scene that set Processor boost (e.g. Gaming's Aggressive) to a scene that leaves CPU tuning unchecked (e.g. Quiet) now restores the pre-scene boost for that power source instead of leaving the old override active; snapshots are per AC/DC side, cleared when CPU power management is off or the scene is deleted, and manual Silicon boost changes commit a new baseline.
- **SCENES no longer flashes Re-apply after applying a CPU-tuning scene.** The live boost readback now refreshes every tick while an apply is pending instead of waiting for the 10 s idle throttle, so the active button stays muted Applied once the tray write lands.
- **Setup > Keyboard no longer leaves a 1-2 s left gap on first open.** Keyboard-category hardware probes now run off the UI thread so the horizontal slide completes immediately.
- **Desktop LIGHT page opens without lag and keeps its slide transition.** Keyboard lighting availability is cached, and the page's lighting probe now loads off the UI thread like Setup > Keyboard, so the page slide completes immediately.
- **Custom boot logo works on firmware without the misc-8 switch (e.g. AN515-55 BIOS V2.09).** Nitrous now detects a missing boot-logo switch instead of misreading its "unimplemented" status reply as off, falls back to enabling the POST animation setting and restores it when the custom picture is removed, and verifies firmware writes by checking the reply and reading the value back instead of claiming success when nothing changed; the diagnostics bundle now also shows the animation (0x06) setting.

## 0.26.0 - 2026-12-25

### Added

- **Native DirectX FPS metrics in the hardware overlay.** The overlay can now show live FPS, frame time, average FPS and 1% / 0.1% low FPS for the foreground application, opt-in per metric in **Setup > Theme** on both dashboards. Frame presentation is read directly from the Windows DXGI and D3D9 ETW providers in the tray process with no PresentMon, RTSS, external service or game injection; the metrics refresh every 500 ms independently of hardware telemetry, show a dash when no eligible foreground app or enough samples exist, and all existing overlay metrics and defaults stay unchanged. Vulkan/OpenGL, separate renderer processes and generated/displayed frames are not measured.
- **Opt-in tray telemetry history.** A new **Tray telemetry history** toggle in **Setup > System** on both dashboards (off by default) keeps the last 15 minutes of thermal, GPU power and effective-clock samples in the tray at the 2 s poll interval while the dashboard is closed. Reopening the dashboard, restoring it from minimized or switching pages/tabs backfills the charts from that rolling buffer, so closing to the tray no longer blanks them; turning the option off keeps the page-scoped, zero-background-polling tray behaviour, and a sleeping dGPU is never woken.
- **CPU package power on the SILICON processor graph.** The processor history plot now also shows CPU package power in watts (live value, hover readout and 1 / 5 / 15 minute history) on both dashboards, and the tray telemetry history option keeps it through close, minimize and tab switches. Power comes from the processor's RAPL energy counters through PawnIO (AMD `AMDFamily17`, Intel `IntelMSR`), read-only with no hardware writes; the plot is renamed **CLOCK & POWER HISTORY**, and the hint notes the figure covers the APU package, not the discrete GPU.
- **Native rounded desktop window corners and live opacity.** The desktop dashboard now uses Windows 11 DWM rounded corners for the existing **Setup > Theme > Corners** choice (Rounded, Soft, Square), applied again live when it changes; Windows 10 stays square as before. Desktop window opacity uses `WS_EX_LAYERED` + `LWA_ALPHA` instead of WPF layered transparency, so the slider takes effect immediately, keeps the corners and DWM shadow below 100% and avoids the software-rendered translucent window; the obsolete "takes effect next open" hint is removed. The DWM frame follows the active light or dark theme; the compact card is unchanged.
- **Smooth live chart animations and 1-minute span.** All live thermal, GPU power and CPU clock/power plots now render monotone cubic Bézier curves with Argus-style lag-buffered continuous scrolling, 420 ms vertical scale transitions, and live spline-tracking hover readouts. Rasterization runs strictly on the CPU off the UI thread (2× supersampled with overscan and sub-texel phase locking), so a sleeping dGPU in D3 is never woken. The shortest chart span changes from `2m` to `1m` (`1m / 5m / 15m`), and a live **Chart animations** selector (**Smooth**, **Balanced**, **Power saving**, **Off**) is added in **Setup > Theme** on both dashboards across all 9 UI languages.
- **Dedicated Animations section, Compact page/tab transitions, icon micro-motions, and window fades.** Both dashboards now group all five independent motion controls inside a dedicated **ANIMATIONS** card in **Setup > Theme** across all 9 UI languages (with Compact's **Scrollbars** toggle moved above **Compact navigation** so dropdowns and toggles sit together): **Chart animations**, **Smooth scrolling**, **Page & tab transitions** (sliding selection indicators across Desktop and Compact navigation/tabs, Argus cubic-bezier easing, vertical Setup category slides, smooth toggle switch motion, and clipped-height expand/collapse for Scene editor and CPU/GPU sub-panels), Argus-style **Icon animations** (hover micro-motions, `AC`/`Battery` state-swap enter motion, and `Keep Awake`/`Pin` click feedback), and **Window transitions** (open/close fades via `WS_EX_LAYERED` + `LWA_ALPHA` on Desktop and opacity on Compact). `RadialArcGauge` also respects the reduced-motion setting. All controls default to following Windows Animation effects, detach render hooks immediately when idle, and never wake a sleeping dGPU.

### Fixed

- **Smoother wheel and keyboard scrolling on both dashboards.** Scrolling now uses an Argus-style 3rd-order critically damped spring (~170 ms settle, no initial jolt, even velocity during continuous wheel turning, instant reversal without whip), fixing mid-flight wheel cancellations, the skipped first animation frame, and high-resolution/precision touchpad delta handling (touchpads pass straight through without double smoothing). Wheel steps now match Chromium/Edge (`100` DIPs per 3-line notch, scaled for layout transform and device pixels) with smooth `PageUp`/`PageDown`/`Home`/`End` gliding, while keeping zero idle overhead, reduced-motion respect, stock multiline text box scrolling, and no dGPU wake. A live **Smooth scrolling** selector (**Smooth**, **Snappy**, **Gentle**, **Off**) is added in **Setup > Theme** on both dashboards across all 9 UI languages.
- **Power-mode changes no longer override the Fn-key backlight level on brightness-only keyboards.** On single-colour models without a lighting controller (e.g. the ANV15-52 EC HID backlight path), Nitrous no longer re-applies the saved backlight preset at tray startup or after a power-mode write, post-boot re-send or scene switch, so a level set with the Fn keys stays in place while lighting sync is off. Stopping sound sync still restores the chosen level, explicit **Backlight brightness** changes still write it, and RGB lighting-controller models are unchanged.
- **Auto-Switch scenes keep their CPU limits and GPU tuning across a restart.** The tray's scene watcher no longer mistakes the startup Auto-Switch apply for a deleted scene, which used to restore the power mode's default AMD PPT/EDC/TDC (and GPU values) and save them back into the scene; a scene already reset by an earlier build needs its values entered once.
- **Power-mode key LED, active scene and PawnIO state are restored after hibernation and sleep.** Waking from S4 hibernation (or S3 sleep) now clears `LastBlinkedMode` so the mode-change flash runs and restores the physical Mode key LED from its post-hibernation Balanced/orange default, preserves an active manual scene when AC/DC has not changed (while still switching Auto-Switch scenes when the power source changes during sleep), runs a post-hibernation/post-resume mode re-assert without reverting the active scene, classifies S4 vs S3 one-shot from the Windows Power-Troubleshooter event with zero polling, and resets the PawnIO RyzenSMU handle across suspend/resume.

## 0.25.1 - 2026-12-20

### Fixed

- **Firmware that refuses power mode writes keeps Quiet/Balanced/Performance as configuration baselines.** On firmware whose supported-profiles query answers status `0x1` (the Nitro AN515-45 and bitmap-less AN515-55), Nitrous no longer sends refused `0x0B` writes, retries, post-boot re-sends or hardware mode side effects; selecting a mode still saves and applies its Nitrous settings (scenes, app profiles and per-mode tuning), and both dashboards explain that the firmware exposes no Acer power modes. Turbo and Eco stay absent, and models where the mode register works are unchanged.

## 0.25.0 - 2026-12-20

### Added

- **Power modes and Scenes from the tray.** The tray menu now has **Power Mode** and **Scenes** submenus with the active entry checked, and Setup gains a **Next scene** global hotkey that steps through saved scenes and applies each one with the scene toast. All new labels are translated across the nine UI languages.
- **CPU and GPU temperatures in the tray.** The temperature tray style is now **CPU + GPU temperatures**: the CPU reading and, while the dGPU is awake, a second GPU reading in cyan appear as two square icons, hidden while the GPU sleeps without waking it. **Temperature refresh** in both dashboards sets the update interval from 1 to 5 seconds (default 3 s), and the updated labels and tooltips are translated across the nine UI languages.

### Fixed

- **The tray temperature icon is readable and follows the active theme.** It now uses a larger square tile with 21 px digits (17 px for longer values), resolves the light-theme and desktop accent choices instead of only the dark accent, and picks dark or white digit ink by contrast so dark accents stay legible. The GPU tile follows the active mode's light or dark cyan, falls back to amber when the chosen accent is close to cyan, and clamps to the light accent ceiling in light mode so both temperatures use white digits.
- **The WHISPER badge no longer appears in Balanced, Performance or Turbo.** Both dashboards now show the label only in Quiet or Eco while Nitrous' WhisperMode request is active, ignoring a stale `WhisperActive` flag left over from an earlier Quiet/Eco session.
- **A skipped Whisper Mode release catches up when the dGPU wakes.** If leaving Quiet or Eco could not send the NVAPI release because the dGPU was asleep, the tray sends it on the first awake tick outside Quiet/Eco without waking the GPU.
- **Turning CPU tuning off on battery no longer writes the AMD AC stock table.** The restore uses the active battery ceiling when one is recorded and otherwise leaves the SMU table alone.
- **Lighting effect names follow the selected UI language** in both dashboards while saved values stay canonical English, and the desktop Theme preset list shows a disabled **Custom** entry instead of going blank for a hand-picked theme.
- **Scene CPU boost labels stay in one language.** Known boost values save canonical English and display in the current UI language, so changing languages no longer produces mixed-language scene summaries.

## 0.24.0 - 2026-12-16

### Added

- **UI languages: Russian, Ukrainian, Turkish, Portuguese, Spanish, German, French and Indonesian, with English as the default.** Pick a language in **Setup -> Theme** on either dashboard; the choice is saved globally and applies after the next launch. The dashboards, tray menu, OSD, hardware overlay, cards and dialogs are translated from embedded string tables inside the single-file executable, with untranslated text falling back to English; logs and diagnostics stay English and existing settings/scene names are preserved.
- **Windows key lock.** A new toggle in **Setup -> Keyboard** (compact) and **Setup -> Keys** (desktop) locks the Windows key through the firmware's gaming profile — the same setting NitroSense exposes — with no Acer service required. The state is read from the firmware and checked after every write; the card hides when the firmware does not report it.
- **System status OSDs.** The tray shows status cards when **Fn + Win** locks or unlocks the Windows key (**WINDOWS KEY · LOCKED / UNLOCKED**) and when **Fn + F10** disables or enables the touchpad (**TOUCHPAD · DISABLED / ENABLED**), using the existing OSD design, position, duration and size settings. Both are event-driven (low-level key hook / firmware event), with no polling or Acer service dependency; dashboard live refresh is signalled by the tray.

### Fixed

- **UI language no longer changes stored scene names.** Starter scenes and newly created compact scenes now keep stable English names when stored, and a migration restores starter scene names that were previously saved in Russian or another language while leaving custom names untouched.
- **Screenshot and test runs no longer alter saved settings.** `--screenshot` runs with settings persistence suppressed and the screenshot tooling snapshots/restores the whole Nitrous registry key, so captures cannot change the dashboard mode, window geometry or other saved configuration.
- **Windows key lock updates live.** Pressing Fn + Win or changing the firmware setting elsewhere now refreshes the Windows key lock toggle while Setup > Keyboard or Setup > Keys is open, instead of waiting for the dashboard to be reopened.
- **Advanced Optimus machines no longer show the BIOS GPU MUX card while the dGPU is asleep.** When NVIDIA DDS cannot be probed because the dGPU is in D3 and no cached result exists, a firmware mask listing Automatic is treated as Advanced Optimus: the BIOS MUX card stays hidden and the NVIDIA app note is shown. The BIOS card still appears when NVIDIA explicitly reports DDS unsupported or the mask lacks Automatic.
- **The compact dashboard no longer minimizes behind a confirmation prompt.** Modal dialogs, including the one shown when enabling GPU Tuning, disable their owner window; the focus-loss minimize now ignores that disabled state, so the card stays visible under the prompt and after it closes.

## 0.23.0 - 2026-12-16

### Added

- **Hardware Resource Monitor Overlay.** Added a click-through, zero-WPF monitoring HUD rendered by
  the tray process through a single persistent `UpdateLayeredWindow` DIB surface that skips redraws
  when readings are unchanged, only polls sensors the user selected, never wakes a sleeping dGPU in
  D3, and incurs zero overhead when turned off. Customizable from **Setup -> Theme** in both the
  Desktop and Compact dashboards (plus a tray menu toggle and optional global hotkey): choose from
  13 resources (`CPU Temp`, `CPU Load`, `CPU Clock`, `CPU Fan`, `GPU Temp`, `GPU Load`, `GPU Clock`,
  `GPU Power`, `GPU VRAM`, `GPU Fan`, `RAM`, `Battery`, `Power Mode`), five designs (`Nitro`,
  `Card`, `Pill`, `Minimal`, `Meters`), `Horizontal` or `Vertical` layouts, six screen positions,
  `80%`–`150%` sizing, `0%`–`100%` background opacity, `Match theme` / `Dark` / `Light` colour
  mode, `0.5s`–`5s` refresh rates, thermal colour alerts, and font selection (`Match theme` or any
  theme font).

- **AMD CPU power limits.** On supported Ryzen chips, the Silicon page (Desktop and Compact),
  Scenes and the tray now lower PPT and, where the firmware's power table exposes them, EDC and
  TDC, through PawnIO's `RyzenSMU` module (shipped unmodified) and UXTU's SMU mailbox map. Limits
  are strictly lower-only: they are clamped to the firmware's own ceiling per power mode and AC/DC,
  re-applied on mode, power-source and resume events with no polling, and Reset restores the
  firmware values. EDC/TDC offsets come from RyzenAdj's documented table layouts; newer firmware
  revisions of a known layout are probed against the live table and kept only if the fields check
  out, otherwise the row stays hidden. Verified on the Nitro
  AN16S-61 (Ryzen AI 7 350, PM table `0x00650007`: TDC 90 A, no EDC). `Nitrous.exe --probe-smu`
  prints a read-only report for diagnostics.

### Changed

- **Polished the compact dashboard design and fixed layout/control defects.** Wired `SlimScrollBarStyle`
  into `CompactComboBoxStyle` dropdowns, added hover and focus states to toggles, hotkey boxes, GPU
  offset inputs, chart legend/timeframe pills, and scene editor fields, and framed the title bar
  actions (`Keep Awake`, `Pin`, `Close`), all five hero cards, and the bottom navigation bar with
  consistent subtle borders. On DASH, switched the GPU temperature series to `SeriesGpuBrush`,
  softened chart gridlines, removed the stray left divider beside `Quiet` on AC power, and added a
  conditional divider in `Display`; on SETUP, LIGHT, and SCENES, added row/section dividers,
  converted fixed-margin toggle rows to 2-column grids, filled the `"Auto"` accent swatch, and
  refined scene cards with rounded accent bars, bordered `ACTIVE` badges, and separated action rows.
- **Polished the desktop dashboard design and fixed layout/rendering defects.** Fixed `ChamferedBorder`
  clipping off its own 1 px border ring across cards, buttons, mode tiles and rail items; made
  `SegmentedMeter` draw uniform parallelograms; made `KeyboardPreviewControl` follow theme keycap
  tokens with a recessed stage and backlight wash; added Light-mode card hover shading and
  theme-aware Quiet/grid/callout tokens without changing blueprint hexes; fixed `RailButtonStyle`
  hover order, `LIMITS & AUTOMATION` label/value collisions, the stale `Boost` readout binding on
  SILICON, and the `MODE FLASH` toggle overlap on LIGHT; and added a pinned dynamic category header
  and `820 px` content column on SETUP alongside refined SCENES cards and editor structure.
- **Reimagined the compact dashboard's power mode icons.** Replaced the five power-mode pill glyphs
  with a cohesive hardware-silhouette set tuned for 14 px legibility and equal visual weight: an
  upright veined leaf for Eco, a diagonal feather for Quiet, a centered equilibrium gauge for
  Balanced, a sharper high-voltage bolt for Performance, and a sculpted flame for Turbo.
- **Scene tuning now shows what it inherits.** The scene editor names the scene's power mode and
  shows that mode's own CPU and GPU values when the scene is not overriding them; the CPU and GPU
  override switches are always visible, and app rules show the scene and mode they apply. The tuning
  cards name the mode they edit and say a scene's override returns when it closes. The scene OSD now
  names the mode the scene applies.
- **Quiet mode no longer forces the fans to Auto.** The Auto/Max/Custom fan controls and a scene's fan choice work in Quiet again; only Eco keeps Acer's default Auto behavior.
- **A disabled processor boost is now called out.** The SILICON page's Processor card shows in an amber warning when the CPU is running at base clock and when the active scene overrides the boost, and the tray logs a warning when a scene applies Disabled.

### Fixed

- **The GPU tuning card now collapses while the dGPU is asleep in D3.** It keeps its title, the
  Manage GPU tuning toggle and the status line, and hides the offsets, negative-offsets toggle,
  thermal target, clock cap and the Reset/Apply row, instead of drawing disabled sliders.
- **Scene CPU and GPU tuning no longer replace the power mode's own tuning.** A power mode keeps its
  own CPU limits (Intel PL1/PL2 or AMD PPT/EDC/TDC) and its own GPU offsets, thermal target and clock
  cap; a scene overlays its values only while it is active, and the mode's values return when the
  app rule's scene closes, a scene that does not set that tuning applies, the active scene is
  deleted, or the CPU/GPU card is used. This restores the pre-0.22.1 behaviour where Intel firmware
  ties PL1/PL2 to the power mode, while a scene can still set lower values; 0.22.1 wrote every
  scene's values onto whichever mode was active.
- **AMD modes restore their AC SMU limit on AC return.** When no cap is in force and the adapter is not weak, plugging AC back in restores the active mode's recorded AC table if the live PPT is still at the battery value, so an ANV15-41 no longer stays at 20 W after replug.
- **AMD CPU limits now respect the CPU tuning master and keep their range.** Turning CPU tuning off restores the stock AMD SMU table and stops the saved cap from being re-applied; a profile's slider maximum is seeded from the recorded stock table so a set cap cannot become the new ceiling; a transient PawnIO/SMU read retries a few times and the card recovers instead of staying greyed.
- **A power mode the firmware refused is no longer saved or announced, and the boot mode is
  re-sent after logon.** The WMI mode write now reads the firmware's status byte and retries a
  rejection (three attempts) instead of treating any answer as success. The tray, the dashboard and
  scenes save `LastPowerMode` and show the new mode only when the write was accepted; the shortcut
  says `POWER MODE · <MODE> NOT APPLIED` otherwise. The status byte is not proof on every firmware:
  on an ANV16-41 (test.15) the startup apply, a +120 s re-send and four shortcut writes were all
  accepted while the mode key stayed Balanced, and the pending mode applied when the dashboard was
  opened. A tray that started within three minutes of boot now repeats the dashboard's read-only
  startup probes and re-sends the active mode at +25 s, +120 s and +300 s, so it lands without the
  dashboard being opened. The mechanism is not proven; the probes and the three re-sends are the
  measured workaround. A 12 Dec bundle on the same model showed the startup apply and the +120 s/+300 s
  re-sends all accepted, with the saved Quiet observed only after the +120 s attempt. A manual tray
  start now runs the same warm-up and a prompt re-send, so exiting and reopening Nitrous re-applies the
  saved mode without a reboot. The EC HID write now verifies its readback and retries once; a scene
  whose mode did not move shows NOT APPLIED instead of a false success. The startup apply now clears
  the persisted flash marker, so the LIGHT page's MODE FLASH plays for the restored mode after a
  reboot instead of being skipped because the same mode was flashed before the reboot.
- **Serialize cross-process Acer WMI calls and move the temperature tray icon off the UI thread.**
  `AcerWmiManager` now serializes `AcerGamingFunction`, `BatteryControl`, and `APGeAction` calls
  across the tray and dashboard processes using a session-scoped `Local\NitrousAcerWmi` mutex with
  fail-closed timeout handling and a cached `APGeAction` instance. When the `"temperature"` tray
  icon style is selected, `TrayApplication` now reads only CPU temperature (`0x0101`, 1 ACPI call
  instead of 5–6) off the WinForms UI thread and reuses fresh CPU temperatures from the fan-curve
  and hardware-overlay loops.
- **Stability, resource hygiene, and zero-behavior-change optimizations across the tray and dashboards.**
  Fixed the 64-bit `PropVariant` marshaling size (24 bytes) in `MicrophoneManager`, eliminated
  per-tick GDI `Font`/`FontFamily` leaks and redundant registry reads in the Hardware Monitor Overlay,
  serialized `OverlayTelemetrySampler` against concurrent sample/reset calls, guarded `SystemEvents`
  and TrueHarmony async handlers, added missing locks in `CpuPowerCap.Ceilings` and `PawnIo.Answers`,
  fixed the `powercfg.exe` pipe deadlock risk in `SystemInfoManager`, restricted auto-updater URLs to
  trusted HTTPS GitHub hosts, moved UI-thread driver/EFI/powercfg reads off the WPF UI thread,
  disposed 17 WMI collections and a COM endpoint reference in `LightingSync`, added 250 ms settings
  snapshotting in `LightingSync` loops, improved `ProcessEventWatcher` WQL escaping and recovery,
  cached WPF geometries/brushes in `KeyboardPreviewControl`/`RadialArcGauge`/`OsdForm`, added a
  direct battery class driver IOCTL path for battery telemetry with WMI fallback, preserved negative
  GPU offsets in `SceneStore`, converted static regexes to `[GeneratedRegex]`, sealed leaf classes,
  and added an automated `tests/Nitrous.Tests` regression suite.
- **Keep NVML's ~20 MB native commit out of the resident tray process.** `GpuClockLimit` now checks
  NVAPI first when clearing or re-applying an unchanged GPU clock limit, and isolates one-shot NVML
  clock-limit reads and writes into a short-lived `--nvml-helper` child process (`NvmlHost`) so
  Auto-Switch scene applies and clock-cap changes never leave NVML resident in the tray.
- **Never touch or wake a sleeping dGPU in D3.** Closed the remaining paths that probed or
  initialized NVIDIA APIs while the dGPU was powered down, including the 30-second tray watchdog,
  `WhisperMode` NVAPI requests on power-mode changes, `NvidiaDds` (`nvcpl.dll`) probes when opening
  the Silicon/GPU page, thermal/clock limit re-asserts, diagnostics export, and dashboard
  telemetry/UI reads. `GpuPowerState` now treats D1/D2/D3 and post-confirmation `Unknown` reads as
  asleep and resolves the `PCI\VEN_10DE` display node that exposes `DEVPKEY_Device_PowerData`.
- **The GPU and CPU cards say when a weak charger is capping them.** When the EC reports a low-power adapter and the GPU's enforced limit sits far below its maximum, the power footer reads "charger limited" instead of just the number, so a 10 W reading on a 100 W USB-C brick is explained rather than looking like a bug, and draws that line in the app's yellow warning box so it cannot be missed, and the CPU limits card now says when the charger, not the mode, is holding the PPT, drawing that note in the same amber warning box as the Graphics tab.
- **The desktop dashboard no longer starts a DTS helper every time it gains focus on a machine without
  TrueHarmony.** Its activation refresh ran even when the sound card was hidden, so each Alt-Tab or
  click back into the window launched another elevated `--probe-dts` child; on an ANV15-52 with no
  DTS controller the log showed 69 helpers in about 30 hours - 8 from dashboard launches, 61 from
  activations of the desktop window - and four of them hit the 20 s timeout. The refresh now runs
  only while the card is shown, as the compact dashboard already did.

## 0.22.1 - 2026-12-11

A patch release for the 0.22.0 scenes.

### Fixed

- **The backlight brightness control no longer appears on a three-step keyboard.** The ANV15-41 keeps
  only off, 50 and 100 and the Fn key already steps those, so the brightness box and the sound pulse
  that writes the same path are hidden on keyboards whose probed levels are fewer than five; the
  backlight auto-off card stays. The existing step sweep and model-profile detection do the gating,
  so nothing new runs.
- **Switching the power mode no longer changes the GPU tuning.** A dashboard click, the hotkey, an
  app rule's mode, startup, resume or an adapter change used to re-apply the GPU offsets, thermal
  target and clock cap saved for the mode it switched to, so a scene's GPU tuning or the GPU tab's
  APPLY only held until the next mode change. GPU tuning now moves only when a scene with GPU tuning
  applies or the GPU tab applies or resets: that action records the profile it wrote, and the
  watchdog, boot and resume repair keep re-asserting those values while a mode change leaves them
  alone. Machines upgrading from 0.22.0 keep their tuning, which still follows the last power mode
  until a GPU action records a profile of its own. The CPU power cap had the same problem; fixed below.
- **The active scene's GPU values no longer follow the power mode either.** The two-second scene sync
  and the two tuning cards still read the mode it switched to, so after a mode change the scene's
  stored GPU offsets, thermal target and clock cap were overwritten with that mode's saved tuning and
  the cards showed it. All three read the tuning the GPU action recorded now, so the cards show the
  tuning the scene last set. A scene corrupted by 0.22.1-test.1 needs its GPU values entered once
  more.
- **The CPU power cap no longer follows the power mode either.** Every mode change used to re-apply
  the cap saved for the mode it switched to, and the scene's CPU limits were written onto whichever
  mode happened to be active. The sustained and burst limits now follow the scene or the last
  explicit cap change - a scene with CPU tuning that applies, or APPLY/RESET on the CPU power limits
  card - and a mode change leaves them where they are. The ceiling a cap is clamped to is still the
  active mode's own request from MCHBAR 0x59A0, so a cap can never ask for more than the mode does.
- **Older gaming firmware that lists no modes now gets the Nitro baseline instead of Quiet only.**
  Where the gaming WMI class has the mode read and write methods but the supported-profiles query
  returns nothing (the AN515-55 on gaming interface 2.77 answers raw 1), Nitrous assumed no modes,
  so the dashboard offered only Quiet and Balanced and every click was clamped to Quiet - which also
  kept fan Max/Custom locked. It now assumes Quiet/Balanced/Performance and writes them through the
  existing payload, which is byte-identical to what Acer's own NitroSense 3.01.3056 sends for these
  three modes on that machine. Turbo is not assumed. Verified against Acer's NitroSense binaries.

## 0.22.0 - 2026-12-11

**Scenes**, a named bundle of power mode, fans, CPU and GPU tuning, sound and CoolBoost, saved on its
own page and applied in one click. **Eco** joins the firmware power modes as a fifth, battery-only
profile that follows the power source the way NitroSense does.

### Added

- **Scenes, on their own page in both dashboards.** A scene carries a power mode, fans, a TrueHarmony
  preset, CoolBoost and opt-in CPU and GPU tuning, and an apply changes only the parts the scene sets
  - one that silences the fans leaves the mode alone. Applying the same scene again re-runs it, which
  puts an undocked or resumed machine back where it was, and saving the running scene re-applies it so
  the hardware matches the edit at once. Three starter scenes - Quiet occasion, Daily occasion and
  Gaming occasion - are written once, on the first load after the upgrade; deleting one does not
  bring it back. The compact card becomes five tabs, DASH, GPU, LIGHT, SCENES and SETUP, and the
  desktop rail gains SCENES between LIGHT and SETUP.
- **The active scene is named wherever you are.** Under the compact DASH power pills, in the power
  row (`POWER  Quiet occasion`), as a SCENE chip in the desktop header, and alone in the desktop pill
  ("Gaming occasion", falling back to the power mode when none is active). Each scene card gets the
  accent bar beside its name, an ACTIVE badge and an accent edge, and the scene OSD keeps the scene's
  own spelling.
- **Editing a scene** offers an optional description line under the summary, and both tuning toggles
  are labelled "off leaves it unchanged" so a disabled CPU or GPU section is not read as "set to
  stock". A manual change to the mode, fans, boost or GPU tuning updates the active scene, so
  switching the DASH pills after applying one no longer leaves it describing the old state; the
  tray's own startup, resume and adapter-change re-apply is not treated as an edit, and "active" means
  applied in this session, so a restart cannot rewrite a scene.
- **App rules apply a scene.** A rule is now a renamable name, a scene and an executable, and reads
  "Cyberpunk -> Gaming occasion"; a rule without a scene does nothing. Leaving the app puts back the
  mode, fans, sound, processor boost and CoolBoost from before the rule started, and a manual change
  made during the rule becomes the restore target.
- **Auto-Switch is scene-based.** SETUP > Power has an AC and a DC scene picker (Daily occasion on AC,
  Quiet occasion on DC by default), and the chosen scene applies in full on startup and on an adapter
  change - announced on the SCENE OSD and marked active. A rule's transient values are never
  overwritten by it, and a scene applied while the dGPU is asleep has its thermal target and clock cap
  re-asserted by the GPU watchdog once the GPU wakes.
- **Eco power profile.** Where the firmware lists Acer's five operating modes, Eco joins Quiet,
  Balanced, Performance and Turbo on both dashboards, in scene and app-profile pickers, with its own
  toast/tray colour and a leaf icon; the controller owns its power limits. It is battery-only, as
  NitroSense has it: on AC the tile is hidden and an Eco mode from a scene or a saved profile clamps
  to Balanced, while on battery the row offers Eco, Quiet and Balanced and the Mode key cycle is
  Balanced <-> Eco. Quiet and Eco keep the fans on Auto - Max and Custom are disabled with a note, a
  scene's fan part is overridden and the editor stores Auto - and WhisperMode is requested in Eco as
  well as Quiet.
- **Battery calibration** in SETUP > Power on both dashboards: the controller's own mode drains the
  pack and charges it back once to relearn its capacity. It appears only where the controller reports
  the function, asks for confirmation, requires the adapter, and offers Stop while it runs.
- **Global mute.** Ctrl + Alt + Shift + M mutes every input device, because a call, a game and a
  recorder can each pick a different one. The same press restores what it muted and leaves a device
  you had already muted alone, with a MICROPHONES MUTED / LIVE overlay. Escape clears it and any other
  combination can be bound.
- **An About category in SETUP** on both dashboards: version and build hash, the MIT licence and
  copyright, and links to the repository, the issue tracker, releases, the changelog, the licence
  text, the third-party notices and the Discord server. The "what leaves the machine" note moved here
  from the bottom of System.
- **Processor clock telemetry.** SILICON > Processor plots the effective core clock over 2, 5 or 15
  minutes, with a hover readout for clock, load and temperature, sampled every 2 s only while the page
  is open. Setup > System has one TELEMETRY card for the GPU and CPU switches, and Run on startup
  moved to its own STARTUP card on the desktop.
- **A negative-offsets switch on the GPU card**, off by default. Turned on, the floor becomes
  `-300 MHz` core and `-1000 MHz` memory, with a standing warning; it is not a tested hardware
  setting. Turning it back off clamps the values on screen and the next watchdog pass writes the
  clamped ones to the GPU, and scenes follow the same floor.

### Changed

- **The compact GPU page is now SILICON**, with Processor and Graphics tabs carrying the desktop
  page's icons, the header and tabs fixed above scrolling content, and the matching rail icon. The
  compact CPU tuning moved to Silicon > Processor, where processor boost and the PL1/PL2 limits share
  one card and one "Manage CPU power" switch as they already did on desktop, while SETUP keeps
  battery, charging and calibration under "Battery & charging". PL1/PL2 stays read-only while that
  switch is off on both dashboards, because the tray restores Windows' own values at the next mode
  change anyway.
- **The GPU offsets and the clock cap are editable fields.** Type a frequency and the cap lands
  there, clamped to the driver's range, or type `0`, `no cap`, `none`, `off` or `max` to remove it;
  invalid text is rejected. The cap's range runs to the driver maximum plus the staged offset, "no
  cap" no longer becomes a cap at the previous top when the ceiling moves, and a scene's clock slider
  follows the scene's own offset.
- **A sleeping dGPU puts the whole tuning card read-only**, offsets included, showing the offsets
  saved for the active profile instead of zeros; the compact page puts GPU tuning above MUX, and the
  desktop values read like compact ("+100 MHz", "No cap").
- **One boost picker instead of AC and battery.** The processor boost choice writes both the
  plugged-in and the battery value of the active plan, since a per-source difference belongs to a
  scene, and both dashboards show one "Boost mode" row.
- **The mouse wheel eases the page instead of jumping it**: 48 px per notch spread over about 150 ms
  with an ease-out, frame-time aware, on both dashboards in every window. The system "reduce motion"
  preference keeps the stock scrolling and text boxes keep their line scrolling.
- **New compact power icons** - a leaf for Eco, a crescent moon for Quiet, scales for Balanced, a
  gauge for Performance and a rocket for Turbo - and the desktop POWER PROFILE card puts the Eco tile
  at the top of the mode grid, with the same row gap as the rest.
- **The Eco keyboard flash is green.** Switching to Eco flashes the OEM palette's Eco entry, captured
  from NitroSense on battery, instead of the placeholder white it used before.
- **The startup wait depends on how the tray started**: 8 s only when the process starts within a few
  minutes of boot, 3 s on a manual launch, and 2 s after an adapter change.
- **The power-mode cycle follows the power source.** On battery the hotkey and the physical Mode key
  step between Quiet and Balanced only; plugged in they walk the full Quiet, Balanced, Performance,
  Turbo cycle, and a machine already in a mode the source does not allow steps down on the first
  press.
- **Opening SETUP no longer overwrites the saved sound sensitivity**, the desktop LIGHT page reads its
  sync sliders before labelling them, and the compact SETUP category tabs are labels only - their
  icons were taking the width the five labels need at 375 px.

### Fixed

- **A scene can no longer be rewritten with the settings it was leaving.** A tracker tick that landed
  between choosing a scene and the tray applying it recorded the old mode, fans, CPU and GPU values
  into the new scene, which is why one scene kept returning to Quiet. The tracker now stands down
  while an apply is pending or a save has just landed, and ignores the startup apply, whose
  pre-apply values could be read as a manual edit.
- **Sound sync follows a change of output device** and rebuilds its capture when a headset or
  controller invalidates it, falling back to the peak meter when the new endpoint refuses loopback.
  The diagnostics bundle carries `lighting-sync.json` - the captured endpoint, the four band levels,
  the peak, the raw RMS, whether the last keyboard write was accepted and which backend the keyboard
  uses - and the capture also logs the current default output.
- **The Nitro key brings the dashboard to the front**, and pressing it again no longer un-maximises
  the window. Starting Nitrous while it is running opens the dashboard instead of exiting silently,
  and a tray that has outlived its own file now says so and offers to quit.
- **Run on startup survives a test build or a moved exe.** The scheduled task stores the absolute path
  it was created with, so the tray now re-points an existing task at its own executable at startup; a
  task that was removed stays removed.
- The compact TELEMETRY card pads its content again, the desktop scene editor's hint is no longer
  clipped by the label column, and the compact GPU "MHz" unit dims with the rest of a read-only card.

## 0.21.1 - 2026-12-05

A patch release for the 0.21.0 dashboard.

### Fixed

- **Sound sync works again when the default output is a virtual or Bluetooth device.** The app
  imported the Windows audio device enumerator three times - once in the microphone code and twice
  in the lighting and DTS code - all with the same COM class id. The runtime maps a class id to one
  managed class, so whichever import loaded first decided the type of every instance and `new`
  through another import threw `InvalidCastException`; the sync reported that as "could not open
  WASAPI loopback" and stopped. One import now serves all four call sites.
- **The brightness box on a three-step keyboard offers the three steps it keeps.** An ANV15-41 takes
  off, 50 % and 100 % and silently discards the rest, but its firmware reports no level back, so the
  one-time sweep could not learn that and the box offered values that did nothing. When the
  read-back does not track the write, the steps now come from the measured model profile, a write is
  no longer reported as refused, and a sweep that cannot verify the level leaves the backlight at
  its top step instead of at the 0 it read.
- **The desktop CPU POWER card no longer draws Reset on top of Apply.** Both were right-aligned in
  the same cell, so only a sliver of Reset showed; they now sit side by side like the GPU tuning
  pair, and the boost status line and its Restore button have a column each.
- **Sound sync no longer stops at the first output it cannot open.** It tries every active render
  output, falls back to the endpoint's peak meter when no loopback is available at all, and retries
  a failed start after 10 s instead of twice a second.

## 0.21.0 - 2026-12-05

The desktop dashboard. The compact card stays the default; the full window is opt-in from
SETUP > Theme > Dashboard, and the tray opens whichever ran last.

### Added

- **A second dashboard: the v2 desktop window.** DASH, SILICON, LIGHT and SETUP in the blueprint's
  layout, with the same telemetry, tabs and controls as the compact card.
  - SILICON: processor and graphics columns, CPU power limits (PL1/PL2), GPU tuning (core and
    memory offsets, thermal target, clock cap), GPU mode (MUX) and Advanced Optimus, the NVIDIA
    app, and live power and temperature charts.
  - LIGHT: preview, Global and Area presets, per-zone colours, effects, screen and sound sync with
    their sound mode, Follow target, saturation, silence floor and sensitivity, the lid logo test,
    and the mode-change flash.
  - SETUP: Power (charge limit, USB charging, auto-switch, per-app rules), System (startup, boot
    logo, Acer services, diagnostics, EC probe), Keyboard (hotkeys, Sticky Keys, backlight
    auto-off), Sound (a guard for each input device) and Theme.
- **The physical power-mode key works with Acer's background services off.** On models that send it
  as a raw HID report it now steps the same cycle as the hotkey, one step per press. It leaves the
  key to NitroSense where that is running.
- **A Keyboard category that also serves models with no lighting controller**, with the firmware
  backlight brightness and Pulse with sound where the LIGHT page cannot exist.

### Changed

- The desktop opens full screen, restores to its saved size, keeps its own pin and theme, and is
  maximised to the work area so the status bar and rail indicator stay on screen.
- Navigation moves: the rail indicator travels to the active page, pages slide in, and SETUP's
  category content slides horizontally; chart updates ease in as each sample arrives, and toggles
  animate. All of it runs on the interaction, so the idle cost is unchanged.
- **Less work at startup.** Firmware polling, the boost list, the Acer service scan and the update
  tick start on the first frame; the EFI boot-logo and USB-charging reads wait until their SETUP
  category is opened. SILICON, LIGHT and SETUP are built on first navigation, not with the window.
  The window's Loaded handler went from 224 ms to 99 ms.
- **Gauges cost less at idle**: small temperature moves get short transitions instead of half a
  second of animation at 60 fps (1.9 s to 0.44 s of CPU per 20 s).
- The title bar carries the app logo; the status bar ends with the telemetry it reports.

### Fixed

- Two DASH strings showed a box character where the degree sign belongs.
- SETUP > Power appended a duplicate copy of the USB-charging floor list on every visit.
- The Lighting capture presets (Area, lid, screen sync) now open the preset they name.
- The lid `N` in the LIGHT preview follows the logo brightness, and the duplicated zone chips under
  the preview are gone.
- The close button is reachable in the very corner of a maximised window.
- Opening SETUP no longer bounces its content.

## 0.20.0 - 2026-11-29

### Sound

**0.20.0 adds Acer TrueHarmony and per-monitor refresh control.**

- **TrueHarmony, on the output that is actually in use.** The DTS APO4 preset is a control on the
  dashboard: Off, Music, Voice, Movies, Strategy, RPG, Shooter, Custom Audio and Automatic. It
  drives the DTS controller's own COM interface, keeps the output suffix (built-in speakers,
  headphones, external) so a preset never moves between outputs, and reads the mode back, so a
  preset DTS refused is never claimed. When Windows is playing somewhere DTS cannot reach -
  Bluetooth, HDMI or a virtual device - the card names that device instead of looking broken.
- **Automatic.** The DTS:X Ultra content mode is offered too. It is not a mode object: the APO's
  operating-mode control carries `APO4-Automatic`, and selecting it cycles the endpoint's APO
  switch once so the change is applied the same way a manual preset is.
- The preset names match DTS:X Ultra and NitroSense: Automatic, Music, Voice, Movies, Strategy, RPG,
  Shooter, Custom Audio.

### Display

- **A refresh rate per monitor.** With more than one display attached, a Monitor selector appears
  above the refresh list and every display keeps its own rate: the chosen rate on AC and 60 Hz on
  battery in Auto, or the chosen rate on both in Fixed. Rates are re-applied when a monitor is
  attached or the layout changes, and a monitor Nitrous has never configured keeps Windows' mode.
- **The list matches Windows.** Nitrous keeps the rates the monitor declares in its EDID - base and
  CTA detailed timings plus the DisplayID timings laptop panels use for their fast modes - and the
  rate it is running now, instead of every mode the driver can synthesize. The built-in panel now
  lists 60/120/180 Hz rather than 48/60/75/100/120/180. Rates a display has run at stay offered.
- **Monitors have names.** The card and the selector show the monitor's own EDID name ("27G64",
  "NE160QDM-NYL") instead of only the adapter.

### Performance

- **The tray no longer leaks memory.** It subscribed to every process start and stop on the system
  even with no app-profile rules, and each WMI event carried native memory released only at the next
  collection: an idle tray grew from ~20 MB to 500 MB in an hour. The subscription now exists only
  while a rule is enabled, is filtered to the watched executables, and releases each event's COM
  object.

### Diagnostics

- The audio section records the endpoint GUID, the DSP path (APO or AMD), CAPX/APO state, auto
  content mode, the AMD DSP version and whether Windows has audio enhancements disabled, plus the
  default playback endpoint and whether it is the DTS one. The redactor no longer rewrites a normal
  `System32\DTS\PC\APO4x` path when an account name matches a path segment.

## 0.20.0-test.12 - 2026-11-29

### Performance

- **The tray stops watching every process when there are no app-profile rules.** WMI delivered
  every process start and stop on the system into the tray even with no rules configured, and each
  event carried native memory that was only released at the next collection: an idle tray grew from
  ~20 MB to 500 MB in an hour. The subscription now exists only while at least one rule is enabled,
  its query is filtered to the watched executables, and each event's COM object is disposed in the
  handler.

## 0.20.0-test.11 - 2026-11-29

### Sound

- **Target the endpoint Windows is actually playing on.** A machine can expose several audio
  endpoints with the same name (two Realtek "Speakers"); Nitrous now prefers the one whose GUID
  matches the current default output instead of the first usable one it finds. The diagnostics also
  record the default endpoint's GUID beside the DTS endpoint's, so a mismatch is visible.

## 0.20.0-test.10 - 2026-11-29

### Sound

- **Automatic now applies.** Presets are audible because `SetMode` reinitialises the APO — that is
  the brief gap you hear while switching. Automatic has no mode object, so it was only written into
  the config and never reloaded; it now cycles the endpoint's APO switch once after writing
  `APO4-Automatic`, which forces the same reload. Expect the same brief gap on Automatic now.

## 0.20.0-test.9 - 2026-11-29

### Sound

- **Says when Windows is playing somewhere else.** DTS only processes its own endpoint: with
  Bluetooth, HDMI or a virtual device as the default output, a preset change is inaudible by design.
  The sound card now names the device Windows is playing on instead of leaving the control looking
  broken, and the diagnostics record the default endpoint and whether it is the DTS one.

## 0.20.0-test.8 - 2026-11-29

### Sound

- The preset names now match DTS:X Ultra and NitroSense: Automatic, Music, Voice, Movies, Strategy,
  RPG, Shooter, Custom Audio, Off. The game modes are DTS's Strategy/RPG/Shooter presets, not
  "Game 1/2/3", so the list reads the same as the app's Content Mode grid.

## 0.20.0-test.7 - 2026-11-29

### Diagnostics

- The audio section records the DSP path (`AMD`/`APO`/...), whether a CAPX APO is installed, whether
  the endpoint's APO is switched on, and the AMD DSP version - the fields that separate "the
  controller accepted the mode" from "the audio path is processing it".
- The redactor no longer rewrites a normal `System32\DTS\PC\APO4x` path as `<domain>\<user>` when a
  tester's account name happens to match a path segment.

## 0.20.0-test.6 - 2026-11-29

### Diagnostics

- The audio section records the endpoint GUID, whether the APO reports itself enabled, whether auto
  content mode is on, and whether Windows has audio enhancements disabled for that endpoint. That
  last flag is the one that silently swallows a DTS mode change: the controller accepts it and
  nothing processes it.

## 0.20.0-test.5 - 2026-11-29

### Sound

- **Automatic.** The TrueHarmony list now offers Automatic, the way DTS:X Ultra does. It is not a
  separate mode object: the APO exposes an `APO4-Operating Mode` string control that accepts
  `APO4-Automatic`, and that is the value the DTS:X app writes. Nitrous reads that control on every
  refresh, so the card shows Automatic while it is active, and selecting a preset writes the control
  back so Automatic turns off. Verified on the AN16S-61 with the value read back in both directions.

## 0.20.0-test.4 - 2026-11-29

### Display

- **Rates a monitor has run at stay offered.** 120 Hz on the built-in panel is not in its EDID, so
  it would otherwise disappear from the list after switching to 60 or 180. Nitrous now remembers the
  rates each display has been switched to and keeps them in the list, so the way back is never lost.

## 0.20.0-test.3 - 2026-11-29

### Display

- **The refresh list matches Windows.** Nitrous now keeps the rates the monitor declares in its
  EDID - base-block and CTA detailed timings, plus the DisplayID timings laptop panels use for
  their fast modes - together with the rate the display is running now, instead of every mode the
  driver can synthesize. The built-in panel now lists 60/120/180 Hz instead of
  48/60/75/100/120/180. A resolution the EDID does not describe keeps the full driver list, so
  scaled and non-native modes still work.
- **Monitors have names.** The DISPLAY card and the Monitor selector show the monitor's own EDID
  name - "27G64", "NE160QDM-NYL" - which Windows reads from the same place, instead of only the
  adapter.

## 0.20.0-test.2 - 2026-11-28

### Diagnostics

- The diagnostics bundle records the DTS endpoint, the preset it is running and the output it is on,
  so a report shows whether TrueHarmony is present and what state it holds.

## 0.20.0-test.1 - 2026-11-28

### Sound

- **Acer TrueHarmony.** The DTS APO4 preset is now a dashboard control: Off, Music, Movie, Voice,
  Game 1-3 and Custom, on whichever output is in use - built-in speakers, headphones or an external
  device. It drives the DTS controller's own COM interface rather than writing its registry, keeps
  the output suffix so a headphone preset never lands on the speakers, and reads the mode back, so a
  refused change leaves the card showing what DTS is actually running. The card is hidden where the
  controller does not answer.

### Display

- **Refresh rate per monitor.** With more than one display attached, a Monitor selector appears
  above the refresh list and every display keeps its own rate: the chosen rate on AC and 60 Hz on
  battery in Auto, or the chosen rate on both in Fixed. The rate is applied through that display's
  own GDI device and re-applied when a monitor is attached or the layout changes. A monitor Nitrous
  has never been asked to configure keeps Windows' mode, and an existing single-display choice
  carries over to the built-in panel.

## 0.19.0 - 2026-11-28

### Appearance

**0.19.0 is the light, shape and toast line.**

- **Light, dark and System.** Choose a mode or follow the Windows app theme. Light and dark keep
  their own accent, background and section choices; light adds Daylight, Frost, Sand and Mono
  presets and a palette with its own text, status and accent contrast range so it stays readable on
  white. System follows Windows live.
- **Height-only resize.** A grip below the navigation changes the dashboard height and nothing else.
  The height is saved as `WindowHeight`, scales with the UI scale, has a 520 px minimum and is
  clamped to the screen.
- **A fourth toast design.** Nitro uses the angular N mark, cropped to a transparent asset. The
  coloured dot at the right edge is gone from every design; the accent bar and the Nitro mark still
  carry the mode colour, and Minimal keeps its left-hand dot.

### Power

- **App profiles are event-driven.** The three-second process snapshot is gone. A WMI watcher
  subscribes to `Win32_ProcessStartTrace` and `Win32_ProcessStopTrace`, takes one snapshot when it
  starts and after resume or a WMI restart, and otherwise wakes only for a start/stop. Rule edits and
  manual power/fan changes signal the tray through a named event. A ten-second poll exists only if
  the WMI subscription is refused. A stop event takes one live snapshot so packaged apps cannot leave
  a stale count and keep a rule active.
- **Overrides and cross-process fixes.** The fan hotkey applies the chosen fan directly when a rule
  owns the fans; AC/DC re-applies respect a manual power or fan override; the keyboard flash and
  Whisper Mode share their state across the tray and dashboard, so cycling to Quiet then switching to
  Performance flashes and releases Whisper correctly.

## 0.19.0-test.6 - 2026-11-28

### Power

- **Process-event restore reconciliation.** WMI can report a packaged app's start as two processes
  and its stop for only one, leaving the rule's count stale so it never handed the mode back. A stop
  event now takes one live snapshot before evaluating; start events still use the event count, because
  a fresh snapshot can arrive before the process is visible. A tray that starts with no matching app
  also clears a stale active-rule label left by a killed tray.

## 0.19.0-test.5 - 2026-11-28

### Appearance

- **The toast no longer draws the coloured dot at its right edge.** The mode accent remains in the
  left bar and in the Nitro mark; the Minimal design keeps its left-hand dot, which is part of its
  layout rather than a right-edge indicator.

## 0.19.0-test.4 - 2026-11-28

### Power

- **App profiles are event-driven now.** The three-second process snapshot is gone. A WMI watcher
  subscribes to `Win32_ProcessStartTrace` and `Win32_ProcessStopTrace`, which are push events from the
  kernel's process path, and tracks running counts. It takes one snapshot when it starts (for apps
  already running) and again after resume or a WMI restart; otherwise it wakes only for a start/stop.
  Rule edits and manual power/fan changes signal the tray through a named event. Only if the WMI
  subscription is refused does a ten-second polling fallback start.
- **Fan hotkey and manual overrides during a rule.** The tray's fan hotkey no longer re-reads the
  rule's fan through `ApplyPowerSettingsAsync`; it applies the chosen fan directly and lets the
  override take effect. AC/DC re-applies now respect an active manual power or fan override instead
  of restoring the rule's choice.

## 0.19.0-test.3 - 2026-11-28

### Power

- **Whisper Mode and the keyboard flash now agree across the tray and dashboard.** Each process
  kept its own "last requested" and "last flashed" mode, so after the tray cycled to Quiet a click on
  Performance in the dashboard skipped both the NVAPI release and the keyboard flash. The flash uses
  the persisted `LastBlinkedMode`, and Whisper Mode re-checks the stored `WhisperActive` flag before
  short-circuiting. The dashboard also only shows "Whisper Mode: On" while the active mode is Quiet,
  so a stale request cannot follow a switch to Performance.

## 0.19.0-test.2 - 2026-11-28

### Appearance

- **The Nitro toast now renders.** The OSD's card cache keyed on profile, size and accent but not the
  design; Card and Nitro share the 360 x 96 size, so Nitro reused the cached Card surface. The design
  is now part of the key, including the status-toast cache. The OSD is drawn by the tray, so the tray
  must be running this build; a dashboard from a newer build over an older tray will still show the
  old designs.

## 0.19.0-test.1 - 2026-11-28

### Appearance

- **Light, dark and system.** Pick a mode or follow the Windows app theme. Light and dark keep
  separate accent, background and section choices, with four light presets and the existing dark
  ones; the light palette uses its own text, status and accent contrast range so a pick stays
  readable on white. The toast stays dark in both modes.
- **Height-only resize.** A grip below the navigation changes the dashboard height only (the width
  stays fixed). The height is saved as `WindowHeight`, scales with the UI scale, and is clamped to
  the screen's work area; 520 px is the minimum.
- **Nitro toast design.** A fourth toast design uses the angular Nitro N mark supplied by the user,
  cropped to a transparent asset; the existing Card, Compact and Minimal designs are unchanged.

## 0.18.0 - 2026-11-28

### Power

**0.18.0 adds app profiles: rules that switch the power mode and fans while a chosen app runs.**

- **Per-app power modes.** Add an executable by browsing or picking a running windowed app, then
  choose Quiet, Balanced, Performance or Turbo. The tray checks one process snapshot every three
  seconds, and only when a rule is enabled; an empty list costs one registry read and no process scan.
- **Per-app fans.** Each rule can leave the fans alone (the default) or ask for Auto, Max or Custom.
  Custom uses the saved custom speeds, or the fan curve when curve mode is on.
- **Restore and overrides.** The pre-rule mode and fan are restored when the last match exits. The
  AC/DC slots are never overwritten; a manual power or fan change during a rule becomes the restore
  target instead of being fought; a different matching app clears both overrides. Turbo clamps to
  Performance where the firmware does not expose it.
- **Visible state.** Setup > Power shows the rules and the active one, including its fan choice; the
  toast announces the app and the applied mode on entry. The first matching rule wins.

Rules are stored as one JSON value. They reuse the same power, CPU and GPU writes as a manual switch;
there is no new hardware access. The feature does nothing until a rule is added.

## 0.18.0-test.2 - 2026-11-28

### Power

- **Per-app fan modes.** Each rule can leave the fans alone (the default) or ask for Auto, Max or
  Custom while the app runs. The pre-rule fan mode is restored on exit, the AC/DC fan slot is not
  overwritten, and a manual fan change during a rule wins for the rest of that session. Custom uses
  the saved custom speeds, or the fan curve when curve mode is on.

## 0.18.0-test.1 - 2026-11-28

### Power

- **App profiles.** Add an executable (browse for it or pick a running app) and choose the power mode
  it should use. The tray watches once every three seconds, applies the rule when the app starts, and
  restores the pre-rule mode when it closes. The first matching rule wins; the AC/DC base is never
  overwritten; a manual mode change while a rule is active becomes the mode restored on exit. Rules
  are stored as one JSON value, and an empty list costs no process scans.

## 0.17.0 - 2026-11-28

### Appearance

**0.17.0 is the appearance line: the dashboard now fits the way you want to use it, without touching
how it reads or writes the hardware.**

- **Theme presets.** Nitrous, Ice, Ember and Mono set the accent, background and sections together;
  editing any one switches the picker to Custom.
- **Whole-dashboard UI scale.** 90 / 100 / 110 / 125 %. The window, cards, text and controls grow
  together through a layout transform, and 125 % is offered only where the screen fits it.
- **Corners.** Rounded (default), Soft or Square across the dashboard, cards, controls, accent
  swatches and the whole fan-curve editor, including its own window.
- **Dashboard cards on or off.** The temperature graph, Power modes, Display and Fans can each be
  hidden from Theme; a hidden card keeps working, only its place on the page goes.
- **Celsius or Fahrenheit.** The telemetry cards, chart axes, history ranges, hover readout, thermal
  limits and the fan-curve axis and readout follow the choice; stored and written values stay Celsius.
- **Compact navigation and window opacity.** Hide the bottom-bar labels and shorten it, and set the
  frame to 92-100 %.
- **Toast and tray.** Card, Compact or Minimal toast designs, either screen edge, 1-4 seconds and
  80-120 %. Mode colours follow the firmware's keyboard flash by default (Quiet white, Balanced
  orange, Performance crimson, Turbo violet) and each mode can be recoloured. The tray icon can show
  the logo, the active mode, or live CPU temperature, and changes reach it immediately.

Everything above is presentation only: no hardware writes, no new polling, and the default logo tray
style does no recurring work. The fan-curve editor keeps its fixed window because it is a plot.

## 0.17.0-test.7 - 2026-11-28

### Appearance

- **Three toast designs.** `Card` keeps the logo tile and its 360 x 96 card; `Compact` drops the
  logo for a 300 x 76 card; `Minimal` keeps the caption and mode name in a 240 x 60 pill with the
  accent dot on the left. The toast size choice (80-120 %) scales whichever design is picked, and
  status toasts use the same design.

## 0.17.0-test.6 - 2026-11-28

### Appearance

- **The tray icon is rebuilt only when what it draws changes.** A steady CPU temperature no longer
  re-encodes the 32 px icon every ten seconds, and the mode style skips the work unless the mode or
  its colour changes. The temperature style still reads the EC once per refresh; the logo style does
  no recurring appearance work at all.

## 0.17.0-test.5 - 2026-11-28

### Appearance

- **The power-profile toast now matches the keyboard flash.** Quiet is white, Balanced orange,
  Performance crimson and Turbo violet. Each mode has a swatch in Theme > Overlay and tray, so the
  toast and the "Mode colour" tray icon can use a custom colour; the keyboard flash itself stays
  whatever the controller is fixed to. RESET returns all four to the firmware colours.
- **Tray icon changes are immediate.** The dashboard signals the tray through a named event when the
  icon style, a mode colour, the accent or the temperature unit changes. The ten-second poll stays
  as a fallback for a tray that started before the event existed.
- The README's Appearance section now covers the presets, card visibility, units, corners, compact
  navigation, opacity and toast/tray choices.

## 0.17.0-test.4 - 2026-11-28

### Appearance

- **Theme presets.** Nitrous, Ice, Ember and Mono set the accent, background and sections together.
  Editing any of the three switches the picker to Custom, so the presets never claim a look they are
  not showing.
- **Dashboard cards on or off.** The temperature graph, Power modes, Display and Fans can each be
  hidden from Theme. A hidden card still works; only its place on the page is removed.
- **Celsius or Fahrenheit.** Every reading follows the choice: the two telemetry cards, the chart
  axes and history ranges, the hover readout, the GPU thermal limit and its hint, and the fan curve
  editor's axis and waypoint readout. Values are still read, stored and written in Celsius.
- **Corners: Rounded, Soft or Square.** Replaces the binary toggle. Soft halves every radius;
  Square removes them. The fan curve editor follows, including its own window.
- **Compact navigation.** Hides the four labels in the bottom bar and shortens it from 54 to 42 px.
- **Window opacity.** 92-100%, so the frame can sit a little lighter over bright content.
- **Overlay and tray choices.** The power-profile toast can sit at the bottom centre (default), top
  centre, bottom left or bottom right; it can last 1-4 seconds and scale 80-120%. The tray icon can
  be the app logo, the active mode's initial in its colour, or the CPU temperature. The tray picks
  changes up within ten seconds; only the temperature style reads the sensor, once per refresh.

## 0.17.0-test.3 - 2026-11-28

### Appearance

- **The accent swatches now follow Square corners while the window is open.** They were created with a
  captured corner radius, so turning the toggle off left them square until the dashboard was reopened;
  they now use resource references like the rest of the surface, including the selection ring.

## 0.17.0-test.2 - 2026-11-28

### Appearance

- **Square corners now cover the rest of the surface.** The cards built on `SetupCardStyle` - including the
  dashboard temperature graph and the Accent Colour section - follow the toggle, as do the accent swatches
  and their selection ring. The whole fan-curve editor follows too: its window, CPU/GPU tabs, Ramp Down
  choices, Enable Curve Override and Snap to Grid boxes, and Save & Apply button. The curve editor is a
  separate window, so it reads the choice when it opens and when it is activated.

## 0.17.0-test.1 - 2026-11-28

### Appearance

- **UI scale (Theme): 90 / 100 / 110 / 125 %, default 100.** The whole dashboard grows together - frame,
  cards, text, plot and controls - through a layout transform, so nothing is left at the old size and text
  stays crisp. The window resizes with it, is clamped to the screen's work area, and 125 % is offered only
  where it fits; ComboBox popups carry the same transform.
- **Square corners (Theme):** a toggle that zeroes the frame, cards, buttons, pills and toggles, including
  the bottom navigation and its hover shapes. The rounded look remains the default.

## 0.16.0 - 2026-11-28

### Dashboard

- **The temperature graph has a scale, a time axis and a hover readout.** The range is chosen from the data
  with a 20 C floor and rounded to fives, so the lines use the plot without exaggerating a small wobble;
  three labelled gridlines sit beside them and `-2m / -1m / now` under them. Hover snaps to the nearest
  timestamped sample and replaces the stats with its age and values, with a crosshair and a dot per visible
  line; the CPU/GPU labels toggle their lines. **2 / 5 / 15 minute windows**, remembered and defaulting to 2,
  slice a fifteen-minute buffer; a gap longer than 12 s breaks the line instead of drawing through it. The
  footer reports min-max and average per series and labels the fan/load peaks.

### GPU

- **The telemetry card is rebuilt around the numbers that move.** Core and memory clocks lead; a two-minute
  power plot draws the draw against the enforced limit (dashed) with a hover readout; load, VRAM and
  temperature become meters against their own limits, with the temperature meter using the driver's current
  thermal target. A real `Asleep · D3` state replaces the `--` rows. The applied limits are named beneath the
  meters (`Thermal target 80 C · Clock cap 1500 MHz`), read from the driver rather than the staged sliders.
  The temperature slider now shows `87 C default` at its right end and `Allowed 75-87 C` in its hint, so the
  selected target is not mistaken for the range.
- **GPU MODE (MUX) on models whose firmware exposes the BIOS switch and where NVIDIA DDS is not the
  control.** Hybrid, Discrete and - where the firmware lists it - Automatic; the mode is stored for the next
  boot, written only by an explicit APPLY after a confirmation, accepted on status 0 or 8, read back and
  reported, with Restart now or Restart later. Nothing is written at startup, on a power-mode change or per
  profile. Advanced Optimus machines get a note pointing at the NVIDIA app; a mask of Hybrid + Discrete is
  treated as BIOS-only without loading `nvcpl.dll`. Verified end-to-end on an AN16S-61: Automatic -> Hybrid ->
  Discrete -> Automatic, every reboot clean, the dGPU driving the display in Discrete.

### Battery

- **The 80% limit is re-asserted on every charger event**, not only at startup and resume. The firmware can
  drop its charge-limit latch on a plug or unplug, and the toggle only shows the saved setting, so the cap
  could be off in hardware while the Setup page said on. Every AC/DC transition, resume and startup now
  writes it again, logs the write, and shows a refusal on the card instead of leaving the toggle looking
  successful. Applying the limit does not force a battery already above 80% down to it; it stops the next
  charge at 80%.
- **Battery health is read from Windows' battery class driver** (`IOCTL_BATTERY_QUERY_INFORMATION`) instead
  of the WMI classes some batteries refuse to instantiate (`BatteryStaticData` answers "Invalid query" on the
  AN16S-61). The WMI classes and the `powercfg` report remain as fallbacks, including for packs that report
  relative capacities.

### Setup

- Sticky Keys carries its icon, matching the other cards in Setup -> Keys.

### Fixes

- Hovering just below the GPU power line no longer makes the readout flicker: the header keeps a fixed size,
  so the plot cannot move under the pointer.

## 0.16.0-test.10 - 2026-11-28

### GPU

- **The MUX gate only consults NVIDIA DDS where the firmware lists Automatic.** A mask of Hybrid +
  Discrete (3) cannot be an Advanced Optimus machine, so the BIOS card is shown without loading
  `nvcpl.dll`; the ANV16-41 probe answers exactly that (mask 3, stored Hybrid).

## 0.16.0-test.9 - 2026-11-28

### Battery

- **Battery health comes from Windows' battery class driver**, not the WMI classes the AN16S-61's battery
  refuses to instantiate (`BatteryStaticData` answers "Invalid query"). `IOCTL_BATTERY_QUERY_INFORMATION`
  returns the design capacity, full-charge capacity and cycle count directly, without administrator rights
  and without spawning `powercfg`. The WMI classes and the `powercfg` report remain as fallbacks, including
  for packs that report capacities in relative units.

## 0.16.0-test.8 - 2026-11-28

### GPU

- **The telemetry card names the applied limits** beneath the meters: `Thermal target 80 C · Clock cap
  1500 MHz`. Both come from the driver (`Current` policy and the locked clock), not from the staged sliders,
  so a chosen-but-unapplied value never looks active.
- **The temperature slider's range is no longer ambiguous.** Its right end reads `87 C default` (with the
  number), and the hint says `Allowed 75-87 C; 87 C is the driver default`. The value above the slider is
  the selected target; the ends are the allowed range, which is why they do not shrink to 75-80.

## 0.16.0-test.7 - 2026-11-28

### Battery

- **The 80% limit is re-asserted on every charger event**, not only at startup and resume. The firmware can
  drop its charge-limit latch on a plug or unplug, and the toggle only shows the saved setting, so the cap
  could be off in hardware while the setup page still said on. Startup and resume already wrote it; AC/DC
  transitions now do too, with a log line for every write.
- **A refused write is visible.** The EC has no charge-limit readback, so the write is the only signal;
  the card now says when the firmware refused it instead of leaving the toggle looking successful.
- Applying the limit does not force a battery that is already above 80% down to it; it stops the next charge
  at 80%. On this machine the write was verified at 99% (`uReturn=0`), so the remaining 99% is the battery's
  existing charge, not a failed limit.

## 0.16.0-test.6 - 2026-11-27

### GPU

- The **GPU MODE (MUX)** card carries its switch icon, and the Advanced Optimus note a display icon.

## 0.16.0-test.5 - 2026-11-27

### GPU

- **The telemetry card is rebuilt around the numbers that move.** Core and memory clocks lead; a two-minute
  power plot draws the draw against the enforced limit (dashed) with a hover readout, and `2m / 5m / 15m`
  windows remembered across sessions; load, VRAM and temperature become meters against their own limits.
  The temperature meter uses the driver's current thermal target, and the power plot only records while the
  page is open, so a closed page is a gap rather than a zero.
- **A real asleep state**: `Asleep · D3` with one explanation instead of a card full of `--` values. The
  dGPU is still never woken to draw it.
- **GPU MODE (MUX) on models whose firmware exposes the BIOS switch and where NVIDIA DDS is not the
  control.** Hybrid, Discrete and - where the firmware lists it - Automatic; the mode is stored for the next
  boot, applied only by an explicit APPLY after a confirmation, read back and reported, with Restart now or
  Restart later. Nothing is written at startup, on a power-mode change or per profile.
- The MUX card is hidden when the firmware does not list both Hybrid and Discrete or reports `0xFF`, and on
  **Advanced Optimus** machines: the NVIDIA app switches the display live there, and a BIOS mode would only
  apply after a restart. Those machines get a note pointing at the NVIDIA app instead. If the DDS probe
  cannot run, the BIOS card is the fallback, because it is then the only switch.

## 0.16.0-test.2 - 2026-11-27

### Dashboard

- **The temperature graph now has a scale, a time axis and a hover readout.** The range is picked from the
  data with a 20 C floor and rounded to fives, so the lines use the plot without turning a 2 C wobble into a
  mountain range; three labelled gridlines sit beside them and `-2m / -1m / now` under them.
- **Hover snaps to the nearest sample** and replaces the stats with `-0:42 · CPU 52 C · GPU 47 C`, with a
  crosshair and a dot on each visible line. The footer now reports each series' min-max and average, and the
  fan/load peaks are labelled instead of being three unlabelled pairs.
- **2 / 5 / 15 minute windows**, remembered across sessions and defaulting to 2. The buffer keeps fifteen
  minutes of timestamped samples, and a gap longer than 12 s - the dashboard was hidden - breaks the line
  instead of drawing a straight line across it.
- Click the **CPU** or **GPU** label to hide that line; the axis refits to the one left. The chart rebuilds
  once per 2 s poll and the hover only moves the overlay when the sample under the pointer changes, so there
  is no timer, animation or per-frame work.

## 0.16.0-test.1 - 2026-11-27

### Setup

- Sticky Keys now carries an icon in **Setup -> Keys**, like the other cards on the page.

## 0.15.0 - 2026-11-27

### CPU power limits

- **PL1 and PL2 are two 1 W sliders with a shared APPLY**, on Intel Nitro models that already have
  [PawnIO](https://pawnio.eu) installed. The old pickers stepped in 5 W, so 29 W or 28 W could not be
  asked for. The sustained slider stops at the mode's own request and the burst slider starts where
  sustained sits, so the cap can only ask for less than the firmware does and PL1 can never be set above
  PL2. RESET stands both on the mode's request again.
- **The cap is held per power profile and per power source.** A cap set in Balanced applies to Balanced
  only; a profile with no cap is left alone, and clearing is the explicit RESET rather than a side effect
  of where the machine happens to be. The ceiling is the highest request the firmware has been seen to
  make for that profile - not the number it happens to be asking at the instant - so a dip (DTT, or the
  charger sharing power with a charging battery) can no longer shrink the cap or hide it.

### GPU tuning

- **A thermal target and a core clock cap, held per profile**, beside the offsets on one four-slider GPU
  TUNING card with a single APPLY and RESET. A profile with no value restores the driver's own thermal
  target and clears the clock lock; every mode change, start-up and resume re-applies the active
  profile's values. Both limits are lower-only and read back after the write.
- The limit cards read the driver **off the UI thread**, so opening the GPU page no longer pauses, and a
  sleeping dGPU is still never woken to draw a card.

### Lighting and keys

- **The LIGHT page now exists on the WMI-only Nitros** - the AN515/AN517 family, four RGB zones and no
  ENEK HID interface - through Acer's own `SetGamingKBBacklight` and `SetGamingRgbKb` setters: zone
  colours, brightness and the five effects that controller actually implements. Snake and Disco are no
  longer offered where the firmware accepts their codes and leaves the keys dark. Where a BIOS only
  accepts zone colours, the effect and speed controls say so instead of accepting changes that go
  nowhere.
- **The power-mode key works on the models whose firmware leaves switching to software** (Acer's
  `APGeEvent`), and **the Nitro key is read from Acer's HID collection** as well as from the keystroke,
  so both act where a keyboard hook never sees them.
- Spectrum sound sync reads the live sample buffer again instead of one nothing filled, and two seconds
  of silence is logged once, so "sound sync does nothing" can be told apart from a hardware limit.

### Setup and dashboard

- **SETUP is four pinned categories** - Power, System, Keys and Theme - instead of six sections and five
  screens of scrolling. The header and tabs never scroll away, the last category is remembered, and deep
  links open the right one.
- **A coffee toggle keeps the machine and its screen awake** from the title bar, held by the tray through
  a Windows execution-state request, so it survives closing the dashboard and costs no CPU while idle.
- **Scrollbars** is now a plain show/hide of the page scrollbar, and **the DISPLAY card names the panel**
  it is driving - adapter, rate and signal depth, read from Windows' own advanced-colour state.
- A status line with nothing to say no longer leaves a chin at the bottom of a card.

### Fixes

- A cap no longer follows the firmware's request down, and a mode change no longer wipes one.
- The lighting sync, the effect limit, the mode and Nitro keys and the GPU limits above.

## 0.15.0-test.28 - 2026-11-27

### CPU

- **The CPU power limits are two 1 W sliders with one Apply.** The dropdowns stepped in 5 W, so 29 W or 28 W
  could not be asked for. Sustained and burst now move in single watts, and both are written by the same
  APPLY, so dragging to a value cannot send a dozen writes to MSR 0x610 on the way there.
- The sustained slider's right end is the mode's own request (the learned ceiling), and the burst slider's
  left end follows sustained: the cap can only ask for less than the firmware does, and PL1 cannot be set
  above PL2. A cap already above a request that has since dipped keeps its value on the dial instead of
  being pulled down to the dip.
- RESET stands both sliders on the mode's own request and applies that, which is what "follow this mode"
  means; the profile is then saved as uncapped.

## 0.15.0-test.27 - 2026-11-27

### Setup

- **SETUP is now four categories, with the tabs pinned above the scroller** - Power, System, Keys and Theme.
  The page had grown to six sections and five screens of scrolling; one category at a time now fits without
  hunting, and the header and tabs never scroll away. The last category is remembered between openings.
- Power holds CPU Power, CPU Power Limits, Battery Health and USB Charging While Off; System holds Deep GPU
  Telemetry, Run on Startup, Boot Logo, Acer Services and Diagnostics; Keys holds Global Hotkeys, Sticky Keys,
  Backlight Brightness and the sound sync; Theme holds accent, background, sections, font and scrollbars.
- Deep links still land correctly: the hotkey capture opens Keys, the CPU limits preview opens Power.
- **An empty status line no longer leaves a chin** at the bottom of a card. A status line with no text used to
  keep its top margin, so the card's bottom padding looked larger than its top - visible on Diagnostics
  (8 px) and Backlight Auto-off (4 px), and the same on Boot Logo, Backlight Brightness and the brightness
  sync. They now collapse, margin and all, until they have something to say.

## 0.15.0-test.26 - 2026-11-27

### GPU

- **The GPU card is four sliders with one Apply.** Core offset, memory offset, temperature limit and core
  clock limit now sit together and are committed by the same APPLY; RESET returns all four to neutral - stock
  offsets, the driver's own temperature and no clock cap. Before this the two limits applied as soon as they
  were picked, so the button directly beneath them looked like it governed only the offsets.
- The temperature slider runs from the policy's minimum to its own default, so it can only ask for less heat
  than the driver does; the clock slider's far right is "no cap", which is exactly what clearing means.
- Apply and Reset report every part in one line ("Applied +50 / +100 MHz offsets, 85 C, 1500 MHz cap to
  Balanced."), and the readout beside the performance state re-reads what the driver holds afterwards.

## 0.15.0-test.25 - 2026-11-27

### GPU

- **The GPU page opens without the pause.** Its limit cards read the thermal policy, the clock cap and the
  GPU's maximum clock, and those NVAPI/NVML calls ran on the UI thread during the page switch - which is
  where the delay came from. They now run on a worker thread and the cards paint when the answer arrives, so
  switching to the page no longer waits for the driver.
- Turning **Manage GPU tuning** on now applies both saved values - thermal target and clock cap - before
  reading them back, so the cards show the result of the switch instead of the state it replaced.

## 0.15.0-test.24 - 2026-11-27

### GPU

- **The thermal limit is now genuinely per power profile.** Setting 85 C in Balanced left the driver holding
  85 in Performance: both re-asserts skipped a profile with no saved value, and the driver keeps one global
  thermal target, so nothing put it back. A profile with no value now restores the driver's default (87 C),
  and a profile with a value gets that value on every mode change.
- **The core clock limit follows the profile too.** A cap set in one profile stayed in the next for the same
  reason; a profile without a cap now clears the driver's lock, so the GPU boosts freely there.
- **Every mode change applies them**, including the hotkey and the mode key - the tray's cycle re-applied the
  GPU offsets but not these two. The GPU page also refreshes its limit cards when a mode change arrives while
  it is open, instead of leaving the previous mode's reading on screen.

## 0.15.0-test.23 - 2026-11-27

### Appearance

- **Scrollbars is now a plain show/hide switch for the four pages' scrollbar.** On - the default - leaves the
  existing thin scrollbar exactly as it always was; off hides it, and the wheel, the keyboard and touch
  panning still scroll the page. The two earlier builds widened and restyled the bar, which was not what was
  asked; that work is gone.

## 0.15.0-test.22 - 2026-11-27

### Appearance

- **Show scrollbars now shows the whole scrollbar**: a 15 px bar with a visible track, up and down arrows and
  a thumb, present on all four pages all the time instead of appearing only when a page overflows. Off keeps
  the thin bar. Arrows and the area around the thumb move by a line and a page as a normal scrollbar does.

## 0.15.0-test.21 - 2026-11-27

### Keep awake

- **A coffee toggle in the title bar, left of Pin to Top, keeps the machine and its screen awake.** It is a
  Windows thread execution-state flag, not a timer, thread or service: one call when it is switched and
  nothing in between, so an idle Nitrous with it on costs no CPU at all. The tray holds the request on its
  own thread, so it survives closing the dashboard; the dashboard applies it too for an immediate response
  to the click. Off by default.
- The value is a plain setting, so it stays as it was left across restarts and appears in diagnostics.

### Appearance

- **Show scrollbars** (Settings → Appearance): the four pages can use a wide, clearly visible scrollbar
  instead of the thin, quiet one. It is the same control either way - only the width and the thumb are
  swapped, and the choice is remembered.

## 0.15.0-test.20 - 2026-11-26

### Display

- **The DISPLAY card now names the panel it is controlling**: the adapter Windows is using, the rate it is
  running at and the signal depth - `AMD Radeon 860M @ 144 Hz · 10-bit`. The depth is Windows' own
  advanced-colour state for that display's path, so it is the current signal (8, 10 or 12 bits per channel),
  not what the panel could theoretically do; anything the driver does not report is left out rather than
  guessed.
- The line follows the display: it is rebuilt when the refresh rate changes and when the window is activated,
  so plugging in, unplugging or switching a monitor updates it instead of leaving yesterday's adapter.

## 0.15.0-test.19 - 2026-11-25

### Lighting

- **Spectrum sound sync works.** Its analyser read a sample buffer that nothing ever filled, so every frame
  measured as silence and the keyboard switched the lights off - which is exactly what "it's like turning the
  light off" was. Peak, Beat and Vibe were unaffected because they read the live buffer the capture fills.
  The analyser now takes that buffer as its input.

## 0.15.0-test.18 - 2026-11-25

### Lighting

- **Snake and Disco are no longer offered on the keyboards whose controller has five effects.** On the WMI
  four-zone keyboards the firmware accepts effect codes 6 and 7 and leaves the keys dark, so both controls
  existed and could not work. The pickers, the effect hotkey cycle and the sync restore now use the five the
  controller implements - Breathing, Neon, Wave, Ripple and Zoom - and an effect saved as Snake or Disco is
  not written at all instead of switching the keys off.
- **Sound sync now says when it is hearing silence.** Two seconds of zero levels - nothing playing, or the
  default output device not reaching the meter - is logged once, and the first frame with audio is logged
  too. Without that, "sound sync does nothing" could not be told apart from a hardware limit in a bug report.

## 0.15.0-test.17 - 2026-11-25

### CPU

- **The cap's ceiling is now the highest request the firmware has made for that mode, not the one it is
  making right now.** On an ANV15-51 the same Balanced mode asks about 20 W when it is idle and 36-45 W under
  demand, minutes apart - and Nitrous clamped to whatever it read at that instant, so a 25 W cap and then a
  30 W cap were both written as 20 W the moment the request dipped. The ceiling is remembered per mode and
  per power source (battery and AC have different tables) and kept across restarts, so a dip can no longer
  decide how high a cap may be.
- The card still shows the live request beside what the register holds - `asks 20 W ... register 30 W` - so
  a dip stays visible instead of silent, while the picker offers up to the learned ceiling.
- The single remembered ceiling an earlier build kept is deleted on start; it was the lower of two readings
  and could pin a cap below the mode's real maximum.

## 0.15.0-test.16 - 2026-11-25

### CPU

- **A cap no longer follows the firmware's own request down.** The firmware lowers its sustained request on
  its own - Intel DTT adapting, or the charger sharing power with a charging battery - and the periodic
  re-assert wrote that dip over the saved cap. On an ANV15-51 a 25 W cap in Balanced became 20 W about three
  minutes after it was set, with no mode change and no other software involved: the firmware's request had
  dropped to 20 W, and the next refresh clamped the register to it. Re-assert now writes only a raise, a mode
  change, or a register the firmware has taken back to its own numbers; a dip under an applied cap is logged
  once and left in place.
- **The remembered ceiling no longer latches a dip.** It adopts a live reading unless that reading is exactly
  what Nitrous last wrote, so one dip can no longer pin the ceiling - and the cap - below the mode's real
  request for the rest of the session.
- The cap control keeps showing the value the register holds while the request has dipped, so a card reading
  20 W over a 25 W cap can no longer be mistaken for the cap being reset.

## 0.15.0-test.15 - 2026-11-24

### Diagnostics

- **The EC probe answers what the keyboard and key work depends on** (probe v14): how each BIOS declares
  the lighting setters' inputs - a byte array for the effect record, or a number, which limits the model to
  zone colours; the HID interface on Acer's gaming page `0x88`, which is how the Nitro key arrives where it
  is not a keystroke; and the firmware's `APGeEvent` class, watched for two seconds so pressing the mode key
  during the probe records it.

## 0.15.0-test.14 - 2026-11-24

### Keys

- **The power-mode key now works on the models whose firmware leaves switching to software.** Those units
  raise a firmware event (`APGeEvent`, kind 7, value 4 or 5) and change nothing themselves, which is why the
  key did nothing once Acer's software was gone. Nitrous reads the event and walks the same cycle as its own
  power-mode hotkey, with the same on-screen display. On a model where the firmware runs the key itself no
  event is raised, so the watcher stays idle there. If Acer's own app is also running it applies the key too,
  so the mode can step twice; Nitrous does not try to fight it.
- **The Nitro key is read from Acer's HID collection as well as from the keystroke.** Some models send it as
  a vendor HID report (usage page `0x88`, bytes `81 FF`) rather than scan code `0x75`, where a keyboard hook
  can never see it; both paths open the dashboard now.

## 0.15.0-test.13 - 2026-11-24

### Lighting

- **The LIGHT page now appears on the older Nitros whose keyboard lighting is driven through Acer's WMI
  class** - the AN515/AN517 family, four RGB zones and no ENEK HID interface. Until now those were hidden
  even though SMBIOS reports an RGB keyboard, because the only controller Nitrous had was the HID one. The
  AN515-55 is the first report of that gap.
- Zone colours, the seven effects and brightness go through `SetGamingKBBacklight` and `SetGamingRgbKb`,
  the registers Acer's own software drives on those units, in its NitroSense payload layout.
- The lid logo and the mode-key blink stay absent there - they live on the HID controller this family does
  not have - and the panel says so instead of offering a button that cannot work.
- Where a BIOS declares the effect record's input as a number rather than an array, only zone colours can
  be written: the effect, speed and brightness controls are disabled and say why, rather than accepting
  changes that go nowhere.
- Sound and screen sync use the same path. This interface has one brightness for the whole keyboard, so a
  per-zone level is written as a dimmed zone colour, which looks the same.
- The EC probe reports whether this interface answers, and reads the record without an input - the way this
  family's firmware answers it.

## 0.15.0-test.12 - 2026-11-22

### CPU

- **A mode change no longer wipes a cap.** The previous build cleared the register when entering a profile
  with no cap saved, which looked like the right meaning of "disabled for this mode" - but modes change on
  their own (charger switch, tray, hotkeys), so Angel's cap vanished minutes after he set it. Two `cleared`
  events in his log sit exactly on mode changes he did not make. An uncapped profile now means "Nitrous
  writes nothing here": clearing is the explicit action (**RESET**), not a side effect of where the machine
  happens to be.
- The card, the save and the re-assert now agree on which profile they are working on. The cap path asked
  the EC for the current mode while the card showed the saved one; where those disagree, a value could be
  stored against the wrong profile.

## 0.15.0-test.11 - 2026-11-21

### CPU

- **The power cap is held per power profile.** A cap set in Balanced now applies to Balanced only; switching
  to a profile with no cap restores that mode's own limits, which is what "disable the limit for this mode"
  has to mean. Before this, one saved pair followed the user into every mode, clamped to whatever that mode
  asked for.
- Why it mattered: Angel's ANV15-51 asked **24, 29, 37, 41, 45 and 55 W in Balanced on a single day** - the
  firmware's own number moves, so a global cap looked like it "sometimes applied and sometimes did not" when
  the clamp was simply following a moving ceiling. There are no refusals in his log; every write stuck.
- A cap saved by the old single-value model is moved onto the active profile on first run, so an upgrade does
  not silently drop a limit someone set.

## 0.15.0-test.10 - 2026-11-21

### GPU

- **The GPU TUNING card now says how each control commits.** The two sliders sit under
  `CLOCK OFFSETS · APPLY`, the two dropdowns under `LIMITS · APPLIED IMMEDIATELY`. They behave differently
  for a reason - a dragged slider is not a decision, while a chosen value is - but the card never said so,
  which made one half look broken or the other half look unfinished.
- A gap above the rule that separates the tuning controls from the RESET / APPLY row.

## 0.15.0-test.9 - 2026-11-21

GPU tuning is a feature, not a patch, so this line is **0.15.0**. The GPU work before it - the thermal
target, the probes, the GPU TUNING card - shipped to testers as `0.14.1-test.1` through `.8`; those files
are still out there and are the same code.

### GPU

- **Core Clock Limit.** A cap on the GPU's boost clock, per power profile, in the GPU TUNING card under the
  thermal target: `No cap`, then the GPU's own maximum down to 400 MHz in 100 MHz steps. It is written with
  NVML's locked clocks - the call `nvidia-smi -lgc 0,N` makes - and read back through NVAPI's clock-boost
  lock, so the row shows what the driver holds rather than what was asked for. `No cap` resets it, and a
  refusal is reported instead of leaving the control looking as though it worked.
- The approach follows **G-Helper**, which ships this control: the same NVML write, the same NVAPI read-back
  (the driver carries the active cap in the lock entry's voltage field), and the same 400 MHz floor.

## 0.14.1-test.8 - 2026-11-21

### Diagnostics

- `--probe-gpu-clock` reads the driver's clock-boost surface read-only: the reported ranges, the current
  lock state per domain, and the size of the boost table.
- What it found on an RTX 5060 Laptop: the lock state reads (seven domains, all unlocked), the boost table
  reads (80 points, offsets at 0), and the **ranges decode to nonsense** - `-1000..1000 MHz`,
  `max temperature 32256 C` - so the wrapper's struct does not match this driver and those numbers are not
  trustworthy. Separately, NVML's locked clocks **do** work here: pinning 1500 MHz took effect
  immediately and reset cleanly, which makes a clock cap possible through NVML rather than through
  `NvAPI_GPU_SetClockBoostLock` (which takes a voltage, not a frequency).

## 0.14.1-test.7 - 2026-11-21

### GPU

- **The thermal target is held per power profile.** A value is stored for Quiet, Balanced, Performance and
  Turbo and written when that profile becomes active - the driver's policy is one global target, so the
  per-profile part is ours - and it is restored on a mode change, at start-up and after a resume.
- **One gate for GPU writes: "Manage GPU tuning"** replaces the clock-only switch and covers the thermal
  limit too, so a machine cannot end up with offsets allowed and thermal writes not, or the reverse.
- The clock card became the **GPU TUNING** card: core and memory sliders, then the thermal row, under a
  single heading and one switch. The separate thermal card is gone.

## 0.14.1-test.6 - 2026-11-21

### GPU

- The thermal target also reads beside the performance state in the telemetry card - `87 C (default)` or
  `85 C (modified)` - derived from the driver's policy rather than from the saved setting, so a value
  changed in another tool is reported as modified too.

## 0.14.1-test.5 - 2026-11-21

### GPU

- **A GPU thermal target.** One control on the GPU page sets the temperature the GPU throttles at,
  between the driver's own minimum and default - 75-87 °C on the RTX 5060 - through NVAPI's thermal
  policy. It is a **single global setting, not per profile**: the target read 87 °C in Quiet, Balanced
  and Performance, and a written value ignored mode switches. Lower-only, read back after the write,
  reverted if it does not stick, and re-applied after a resume.
- The card appears only once the GPU page has been opened, because reading the policy is what would wake
  a sleeping GPU.

### Diagnostics

- **The GPU power-limit probe is gone.** NVML refuses that write with `NOT_SUPPORTED` and NVAPI exposes no
  client power policy on the hardware tested, so the feature cannot be built and the probe was dead
  weight. `--probe-gpu-thermal [--temperature C] [--hold N] [--keep|--restore]` replaces it and covers
  only the thermal policy.

## 0.14.1-test.4 - 2026-11-21

### Diagnostics

- `--probe-gpu-power --policies` reads NVAPI's client power and thermal policies - the interface NVIDIA's
  tuning partners use, and a different surface from NVML. `--temperature <C>` performs one reversible,
  lower-only write of the GPU throttle target.
- What that settled on an RTX 5060 Laptop: NVML refuses the power-limit write with `NOT_SUPPORTED`
  (code 4), and NVAPI exposes **no** client power policy on this GPU (zero entries), so GPU power cannot
  be set through either API here. The thermal policy **is** present: range 75-87 °C, one global target of
  87 °C in every power mode, and a write to 85 °C was accepted, held, and reverted cleanly. NVAPI setters
  need administrator - without it they return `NVAPI_INVALID_USER_PRIVILEGE`, which is not the same
  answer as "unsupported".

## 0.14.1-test.3 - 2026-11-21

### Diagnostics

- `--probe-gpu-power --set <W>` performs a single reversible write: it lowers the limit, samples whether it
  holds, and always puts the mode's own number back. It refuses to raise above the current value. NVML
  return codes are now named, because the answer that matters is usually the code: **4 means the driver
  does not support writing this limit at all**.

## 0.14.1-test.2 - 2026-11-21

### Diagnostics

- The GPU power probe reports the mode the EC *actually* has, not the saved setting, and gained
  `--wake` for machines whose dGPU sleeps within seconds - a laptop GPU drops back to D3 faster than a
  sampling run can start, and the probe will not wake it unless asked.

## 0.14.1-test.1 - 2026-11-21

### Diagnostics

- **A read-only GPU power-limit probe.** `--probe-gpu-power [--seconds N]` samples the driver's own
  fields - range, default, current and enforced limit, draw and temperature - every two seconds, records
  the Acer mode and power source with each sample, and summarises the run by mode. It refuses to run
  while Windows reports the dGPU powered down, because initialising NVML is what wakes it, and it never
  writes anything.
- First finding, on an RTX 5060 Laptop: `nvmlDeviceGetPowerManagementLimit` is not implemented by this
  driver, so the enforced limit is the number to read (100 W, range 5-115 W, default 70 W).

## 0.14.0 - 2026-11-20

### CPU power limits

- **PL1 and PL2 are visible, and cappable, on Intel Nitro models that already have
  [PawnIO](https://pawnio.eu) installed.** Windows exposes no API for the package power limit, so the
  card reads the mode's own request from MCHBAR `0x59A0` and the register the CPU holds at MSR `0x610`.
  Lowering is the only direction offered: each list is built from the mode's numbers, the write is read
  back, and a value that does not stick is reverted. The lock bit is never written.
- Your cap follows the mode down and returns when you switch back, survives a sleep or a charger change,
  and **RESET** restores the mode's own limits. AMD machines do not see the card at all.

### Lighting

- **Brightness steps are learned from the keyboard instead of assumed.** Some firmwares keep three, not
  five, which made the dropdown offer levels that did nothing and the beat effect write refused values.
- **"Pulse with sound" warns where the backlight is driven over ACPI**, a path measured to add audio
  latency; keyboards with a HID lighting interface keep the original beat rate. Fewer writes, and a
  back-off after three refusals.

### GPU and setup

- Open the NVIDIA App from Nitrous - a card on the GPU page and a hotkey - including machines that only
  have the Store build of the Control Panel.
- GPU temperature falls back to NVML where the EC reports `0`.
- Battery Health leads the battery card, and the Turbo profile no longer flashes on models without it.

### Fixes

- **Nitrous no longer fails to start on a machine with an NVIDIA GPU but no NVIDIA App or Control Panel
  entry.** That combination killed the process before a window appeared, and it had been latent since
  0.13.0.
- A brightness control says so when the keyboard never reports its level back, rather than appearing to
  work.
- The dashboard no longer shows the firmware's limits in place of your cap just after waking.

## 0.14.0-test.36 - 2026-11-20

### CPU

- **The card catches up after a resume.** His log shows the dashboard reading the register at wake and
  the tray re-applying his 50 W cap two seconds later, so the card showed the firmware's value with a
  blank status line until the window was reopened. The resume refresh now runs twice: once straight
  after wake for the rest of the window, once after the tray's re-apply has landed.
- The status line now describes the register rather than replaying the last click - `Holding 50 W
  sustained / 115 W burst.` when a cap is in place, `Following this mode's own limits.` when not - so it
  is right whoever applied the cap. A refusal is still reported, and now clears when the mode changes.

## 0.14.0-test.35 - 2026-11-20

### Fixes

- **Nitrous no longer fails to start on a machine that has an NVIDIA GPU but no NVIDIA app entry.**
  The vendor-tool search ended in `FirstOrDefault` over a list of tuples, which yields `(null, null)`,
  and the next line read `match.Id.Length`. That throws, and it ran inside the tray constructor, so the
  process died before a window appeared - the ANV15-51 tester hit it after uninstalling the Control Panel.
- The vendor search also can no longer take the app down at all: every discovery step logs and returns
  nothing instead of letting an unexpected exception escape into start-up code.

## 0.14.0-test.34 - 2026-11-20

### Lighting

- **The brightness control says when the keyboard does not report its level back.** Senpai confirmed his
  keyboard was lit while the firmware answered `0`, and that a write from Nitrous changes nothing - it
  only responds to Fn+F11, which is EC firmware. Where the step probe finds nothing it can verify, the
  card now says the changes may not take effect, and the reported `0` is no longer trusted as "Off".

## 0.14.0-test.33 - 2026-11-20

### Lighting

- A backlight write that the firmware accepts but reports back at a different level now logs both
  numbers instead of a bare failure, so a refused call and a firmware that never reports its level can
  be told apart. Senpai's ANV15-52 records brightness `0` with the timeout correct, which is the
  second case or an unlit keyboard - the log line will say which on the next bundle.

## 0.14.0-test.32 - 2026-11-20

### Setup

- **The Turbo profile no longer flashes on models that do not have it.** The window drew the button and
  the hardware check then hid it a moment later, which Senpai caught on an ANV15-52. The last known answer
  is remembered, so the first frame is already right; the check still runs each launch and corrects it if
  the hardware has changed.

## 0.14.0-test.31 - 2026-11-20

### CPU

- **A RESET button on the power-limit card** returns both limits to the mode's own values in one click,
  the way RESTORE works on the card above. It selects the top value rather than stopping the management,
  so the register keeps following the mode afterwards - the stale number that made Off look broken.
- With both limits at the mode's own values the status line reads "Following this mode's own limits."
  instead of reporting a cap at the ceiling.

## 0.14.0-test.30 - 2026-11-20

### CPU

- Choosing a value now costs fewer driver round-trips: a forced refresh after a write no longer re-runs
  the mode guard, which was four more reads behind every selection. Senpai hears this IOCTL as an audio
  pop, so the shortest path through it is the one worth taking.

## 0.14.0-test.29 - 2026-11-20

### CPU

- **"Off" is gone; the top value means "follow the mode".** Senpai reported that the limits never went
  back to off "in any mode", and the cause was the definition: Off meant Nitrous stopped writing, and a
  mode change does not rewrite that register, so the previous mode's numbers stayed on screen. A reset
  that looks like it failed. Choosing the mode's own value now keeps the register at whatever the current
  mode asks, on every mode change and after a resume.
- The sustained row reads "Held across mode changes." instead of "Steady power over time."

## 0.14.0-test.28 - 2026-11-20

### CPU

- The log now tells a clamp from a choice: an automatic hold reads `held at 45 W sustained / 115 W burst to
  stay inside this mode`, where a value the user picked reads `capped to ...`. Both used to read the same,
  which made a mode change look like someone touching the control.

## 0.14.0-test.27 - 2026-11-20

### CPU

- **The ceiling is selectable again.** Dropping 55 W / 115 W from the lists was the wrong cure for
  "choosing the maximum snaps back to Off" - those numbers are real choices, and they came straight
  back missing. The snap-back came from saving "no cap" for a value that equalled the ceiling; the
  choice is now saved as made, and the dropdowns read it back.
- A clamp caused by a mode change no longer overwrites that choice. "50 W in Performance" survives a
  detour through Quiet and is restored on the way back, instead of being flattened to Quiet's number
  and forgotten.
- When a mode's ceiling is below the saved value, the box shows the clamped number actually in the
  register rather than claiming Off.

## 0.14.0-test.26 - 2026-11-20

### CPU

- **The top of the list is no longer offered, because it was Off.** Senpai found that picking the
  maximum snapped straight back to Off: the top entry was the mode's own number, choosing it saved no
  cap, and the next refresh drew Off in its place. The list now stops strictly below the ceiling.
- **The register is pulled back inside the mode's request when a mode change leaves it above it.**
  Switching Performance to Balanced left the sustained limit at Performance's value, because a mode
  change does not rewrite the register. A Quiet switch could therefore fail to lower the limits Quiet
  advertises. It only ever lowers, never raises.

## 0.14.0-test.25 - 2026-11-20

### CPU

- The power-limit card has an icon like its neighbours, and each row now says what the field is for -
  "Steady power over time." and "Short bursts of extra power." - instead of carrying the PawnIO
  explanation.
- Results and refusals moved to a status line under the rows, the same dim 9 pt line the other cards
  use, so a message is not competing with the row's own description.

## 0.14.0-test.24 - 2026-11-20

### CPU

- **Both fields are cappable now: sustained (PL1) and burst (PL2), each lower-only.** The previous build
  offered only the sustained limit, which is not what the feature is - PL2 is what decides how far a
  short burst goes. Each list is bounded by the mode's own value for that field, the sustained list
  stops at the applied burst value and the burst list starts at the applied sustained value, so a pair
  where sustained exceeds burst cannot be chosen at all.
- Off on a field returns that field to the mode's own number; Off on both is a full reset.

## 0.14.0-test.23 - 2026-11-20

### CPU

- **The power-limit card is shown on Intel Nitro models without PawnIO**, disabled and saying what it
  needs, so the feature can be found before the driver is installed. On AMD models it is absent: these
  limits do not exist there, and an inert control would be noise on every AMD Nitro.
- The card follows the setup page's conventions - card padding, a rule above the control row, the same
  title and body sizes - and every "no numbers yet" state shares one layout so they cannot drift apart.

### Fixes

- A power cap write that finished after the dashboard had been closed crashed the process.
- The not-installed state could re-enable its own dropdown through its own change event.

## 0.14.0-test.22 - 2026-11-20

### CPU

- The card now says what Off does. It returns the mode's own limit, not whatever value another tool had
  left in the register, which pr4u confirmed on his machine and flagged as a wording gap: the semantics
  were correct and unstated.

## 0.14.0-test.21 - 2026-11-20

### CPU

- Every refusal on the power cap now leaves a line in the log, and clearing it logs what the register
  held before the write. The previous round came down to a log that showed a cap line and nothing else:
  a write that never happened was invisible, so the cause had to be inferred rather than read.

## 0.14.0-test.20 - 2026-11-20

### CPU

- **Off now restores the mode's own limit.** pr4u's first run showed it plainly: choosing Off left the
  register untouched. The reset replayed a value captured before the first write, and a fresh dashboard
  process had captured nothing - the cap had been applied by an earlier process - so there was nothing
  to replay and the reset did nothing.
- Off now writes the mode's own request back, which is what "no cap" means and cannot exceed it.
- The result of a change is no longer wiped before it can be read: the card used to replace it with the
  standing explanation on the next refresh.

## 0.14.0-test.19 - 2026-11-20

### CPU

- The cap list is built from the firmware's own request, not from the live MCHBAR copy. Once a cap is
  written that copy can read higher than the mode actually asks for, so the last reading taken while
  the firmware still owned it is used, refreshed whenever a mode is applied or the machine resumes.
  Without this the list could have offered a value above what the mode asks for, which the cap is not
  supposed to allow.

## 0.14.0-test.18 - 2026-11-20

### CPU

- **Sustained power limit control, on Intel Nitro models that already have PawnIO installed.** The CPU
  card now offers a limit at or below the one the current power mode asks for. Choosing a value writes
  PL1 in MSR `0x610`, reads it back, and puts the previous value back if the write does not stick.
  Lower-only by construction: the list is built from the mode's own request, so nothing here can ask
  the package for more power than the firmware already did, and the register's lock bit is never
  written.
- The cap is re-applied after sleep and after a charger change, because the firmware restores its own
  value and clears the clamp bits across a resume. Switching to a mode with a lower limit brings the
  cap down with it.
- Choosing **Off** restores the value captured before the first write rather than re-reading MCHBAR:
  writing `0x610` was measured moving the MCHBAR copy, so a fresh read there would restore a number
  that is no longer the mode's.

## 0.14.0-test.17 - 2026-11-20

### CPU

- **The power-limit card shows both copies, labelled and unranked.** `test.15` called MCHBAR "the
  firmware's copy" and treated the register as an override, but pr4u measured the two moving together:
  writing `0x610` changed what `0x59A0` read, and it stayed changed across a resume. Neither copy
  stands alone, so the card now reads `asks` (MCHBAR `0x59A0`, what the mode requests) and `register`
  (MSR `0x610`, what the CPU holds), and collapses to one pair only when they agree.
- Correction to `test.16`: on pr4u's ANV15-52 all four modes read bit-identical on AC and on battery,
  so the power source is context for a laptop that switches mode on an adapter change, not a separate
  limit table. The label stays; the claim that the table differs goes.

## 0.14.0-test.16 - 2026-11-20

### CPU

- The power-limit card names the power source and re-reads when it changes. These laptops use a
  different limit table on battery, and the firmware also adjusts PL1 while it runs - pr4u saw Quiet
  move between 26 and 31 W minutes apart, and his Turbo reading came back 35 W against the 55 W his
  own sweep had recorded. Without the source on the line, a number that drifted looked like a bug
  instead of context.

## 0.14.0-test.15 - 2026-11-20

### CPU

- **The power-limit card reads the firmware's copy of the limits, not the register.** MSR `0x610`
  turns out to be seeded once at boot and then left alone: on pr4u's i9-13900H a full
  Quiet/Balanced/Performance sweep left it bit-identical, so the card would have shown the same two
  numbers under every mode label. The limits now come from the firmware's own copy at MCHBAR `0x59A0`,
  which a mode switch does rewrite, via PawnIO's read-only IntelMCHBAR module (LGPL-2.1, embedded
  beside IntelMSR).
- When `0x610` disagrees with the firmware - something outside Nitrous has set the limits itself - the
  card says so rather than hiding it, because that register is the copy the CPU enforces.

## 0.14.0-test.14 - 2026-11-18

### CPU

- The PL1/PL2 card follows the power mode. Switching Quiet, Balanced or Performance re-reads the
  register once the EC has applied the mode, so the card shows the limits actually in force rather
  than whichever mode was selected at start-up, and the log line names the mode.

## 0.14.0-test.13 - 2026-11-18

### CPU

- **The CPU's package power limits are shown, when PawnIO is installed.** PL1 and PL2 come from
  MSR `0x610`, which Windows exposes no API for, so the app reads it through the PawnIO driver's
  device interface with PawnIO's own IntelMSR module (embedded unmodified, LGPL-2.1 - see
  `THIRD-PARTY-NOTICES.md`). The card appears on SETUP only when the driver is already installed and
  the CPU is Intel, because the module does not load on AMD. Nothing is installed, started or written.
- The limits are **reported, not changed**. No part of Nitrous writes MSR `0x610`: there is no
  verified source for a safe upper bound on a given model, and raising a package limit past the
  firmware's own is exactly how a laptop is made to exceed its power budget. A write control needs a
  clamp proven on real hardware first.

## 0.14.0-test.12 - 2026-11-18

### Lighting

- **The brightness steps are learned from the keyboard, not assumed.** Five were hardcoded
  (0/25/50/75/100), but henry's ANV15-41 keeps only off, 50 and 100: the dropdown offered steps that
  did nothing, a saved `25` could never be restored, and the beat effect wrote levels the firmware
  refused, retrying each one. On a WMI backlight the app now writes each candidate once, keeps the ones
  that read back, restores the level it started on and saves the list; the dropdown, the restore and the
  beat effect all use it. One visible sweep on the first run, then nothing.
- The beat effect snaps to that list instead of the 25 % grid, so a three-step keyboard pulses
  0/50/100 rather than fighting the firmware.

## 0.14.0-test.11 - 2026-11-17

### Setup

- **Battery card reordered.** Battery Health now leads the card, with the battery icon beside it, and
  the 80% Battery Limit switch sits below with its description; USB Charging While Off follows. Layout
  only - nothing about what the switches do.

## 0.14.0-test.10 - 2026-11-17

### Lighting

- **A HID five-step keyboard keeps its original beat rate.** test.6 lowered the step floor to 150 ms
  for every five-step backlight and test.7 took the ACPI path down to 500 ms. Only the ACPI path has
  evidence against it - the EC HID path was slowed without cause - so it is back at the original
  70 ms. The ACPI path stays at 500 ms, and RGB keyboards were never affected.

## 0.14.0-test.9 - 2026-11-17

### Lighting

- **"Pulse with sound" warns when the backlight is driven through ACPI.** Ace Knight reinstalled Windows
  and measured it: LatencyMon flagged audio latency in **10 of 10** runs with the effect on, and in 1-2
  of 10 with it off. On those keyboards the toggle now carries a line saying so, because the firmware
  traffic is the trigger and the option should not be a trap. EC HID keyboards, where a step is a HID
  feature report, keep it without a warning. The README has a troubleshooting entry.

## 0.14.0-test.8 - 2026-11-16

### Lighting

- **Diagnostic modes for the audio-latency report.** Two test values on `KbSyncDiagnostic` split the
  effect in half: `writes` drives the backlight from a synthetic pattern with no audio client in the
  process, and `capture` runs the audio client but never touches the backlight. Which half reproduces
  the latency decides whether this is the ACPI calls or the loopback capture - the ordinary feature is
  unchanged when the value is absent or unrecognised.

## 0.14.0-test.7 - 2026-11-15

### Lighting

- **The beat effect steps half as often when the backlight is driven through ACPI.** The audio latency
  survived the previous cut, and running the read-only EC probe produces the same crackle in music -
  so on that platform the ACPI calls themselves starve the audio driver, not the value they carry.
  Five-step keyboards now step every 500 ms; EC HID keyboards keep 150 ms, where a write is a feature
  report rather than an ACPI method. The log records which floor was chosen.

## 0.14.0-test.6 - 2026-11-15

### Lighting

- **Sound sync no longer floods the firmware with backlight writes.** On a five-step backlight the
  beat effect runs a 50 Hz loop and set the level through `APGeAction`, and each write cost four ACPI
  round-trips: read the OEM hotkey byte from the registry, read the timeout, write the level, read it
  back. The hotkey and timeout are cached now, the write is verified every eighth step instead of
  every step, and the step floor went from 70 ms to 150 ms - about 42 calls per second down to
  roughly 7. Five firmware levels cannot show more than that anyway.
- **A model that refuses the write stops being asked.** After three consecutive refusals the effect
  turns itself off for the session and says so, instead of retrying at full rate forever.

Reported as audio latency (LatencyMon) while Nitrous was running, on an ANV15-51.

## 0.14.0-test.5 - 2026-11-14

### Dashboard

- The `GPU temp: the EC reports 0` line now only appears when the EC is demonstrably answering, with
  a CPU temperature in the same read. An unelevated or failed read returns zero for every sensor, and
  that is not the quirk the line is meant to report - it misled one diagnosis already.

## 0.14.0-test.4 - 2026-11-14

### Dashboard

- **GPU temperature shows on the DASH again when the EC reports 0.** pr4u's ANV15-52 shows a live GPU
  usage next to `-- C`: his EC answers 0 for the dGPU temperature, and the NVML fallback only ran when
  NVML had *not* been polled that tick. With Deep GPU Telemetry on, the usage number itself is an NVML
  reading, so the fallback was skipped and the zero stood. The dashboard now uses the driver's core
  temperature whenever the EC has none, and only asks NVML for a second reading if it wasn't polled
  at all. The history chart gains the same value.
- The log records it once per session: `GPU temp: the EC reports 0; using the driver's 42 C.`

## 0.14.0-test.3 - 2026-11-14

### GPU

- **The NVIDIA hotkey registers on every machine now.** Its registration had been placed inside the
  lighting branch, which only runs on four-zone keyboards, so a single-colour keyboard (lori's
  AN517-51) never bound it - which is why the button worked while the hotkey did nothing: the
  dashboard finds the Control Panel on its own.
- **A failed detection is no longer remembered for the session.** The tray starts at logon, when the
  Start apps list can still be empty; caching that miss kept the hotkey and the tray entry away until
  the next restart. Only a hit is cached now, and a press retries the search.
- Every hotkey logs `Hotkey: <name> bound to <binding>.` when it registers, so a binding that does
  nothing is visible in the log instead of silent.

## 0.14.0-test.2 - 2026-11-14

### GPU

- **The NVIDIA Control Panel is found on machines that only have the Store build.** lori's laptop has
  no NVIDIA App, and its Control Panel is the packaged version: no exe under Program Files and no
  Start Menu shortcut, so the GPU card never appeared. Detection now also searches the vendor folder
  for `nvcplui.exe` by name and, as a last resort, asks the Start apps list - the only place a
  packaged app appears - then launches it through `shell:AppsFolder`. The log records what was found
  and which route found it.

## 0.14.0-test.1 - 2026-11-14

### GPU

- **Open the NVIDIA App from Nitrous.** A card at the bottom of the GPU page opens the NVIDIA App,
  or the older NVIDIA Control Panel on machines that still have it, with a rebindable hotkey
  (**Ctrl + Alt + N** by default). The card, the tray entry and the hotkey only exist when the
  software is actually found: the App's install path first, then the Start Menu shortcuts, which also
  cover the packaged Control Panel. Nitrous launches it and stays out of the way - driver settings
  remain the vendor's business.

## 0.13.1 - 2026-11-13

### Update

- **An update no longer leaves Nitrous stuck in Task Manager.** The updater replaces the running
  executable by renaming it, and a single-file app reads its assemblies from that file, so anything
  the old process had not loaded yet becomes unloadable. With GPU clock management off (the default)
  the first such load was the GPU manager during shutdown: teardown threw, the final `Exit` was
  skipped, and the process stayed alive holding the single-instance lock. The replacement then waited
  a minute and gave up, leaving a tray-less `Nitrous.exe` and a relaunch that refused to start until
  it was killed by hand.
- Shutdown now exits whatever happens, every disposal is guarded, and a restart that cannot spawn its
  replacement stays open instead of exiting into nothing.
- A replacement that has waited 30 s for the instance it is replacing now ends that instance and
  takes over. **Updating from 0.13.0 therefore pauses for about 30 seconds after the download**, with
  no tray icon, while that happens; it is the handover, not a freeze. From 0.13.1 onwards the update
  is immediate again.

## 0.13.0 - 2026-11-13

### Appearance

- **Background presets.** SETUP > APPEARANCE gains a Background list: **Midnight** (the shipped dark
  grey), **Black**, **Graphite**, **Slate** and **Navy**. Each preset rebuilds the card, hover,
  border, grid and toggle shades around the window colour, so text contrast holds and nothing loses
  its edge. Presets rather than a colour picker because those surfaces are built to match the window
  colour, and an arbitrary pick could leave the labels unreadable.
- **Sections.** A second list sets the card surface on its own: **Default** keeps the card that
  belongs to the chosen background, or pick Black, Graphite or Slate. The shades that sit on the card
  are lifted from it, so a section colour never leaves its controls without an edge. Background and
  Sections are stored separately and both are restored at startup.
- **Font.** A third list sets the UI font, applied to the dashboard and the fan-curve window alike.
  It is built from the fonts this machine actually has: Windows default, Segoe UI, Bahnschrift,
  Calibri, Tahoma, Trebuchet MS and Inter, plus Cascadia Code, Cascadia Mono, Consolas, JetBrains
  Mono, Iosevka NF and Fira Code as code faces when they are installed. A family that is not
  installed is not offered, and a saved choice that has since been removed falls back to the Windows
  font and says so in the log.
- The header subtitle now wraps instead of being cut at the card edge, and the fan card's caption row
  has its own column, so a wide or monospaced font no longer clips either.

### Cooling

- **CoolBoost, where the firmware has it.** A switch on the DASH fan card raises Acer's own fan
  speeds. It appears only when APGeAction function 7's marker says that function is CoolBoost (the
  AN517-51 answers 1, the 16S and the ANV15 line answer 0). On firmware that uses that function for
  the operating mode the control stays hidden, because writing it there would change the mode.
- The switch hides in Max, which already runs the fans at full speed, and the state is read back
  from the firmware after every write and every profile change, so it cannot show a state the
  firmware refused.

### Docs

- The README claimed compatibility with 2021+ models; a 2019 **AN517-51** runs it, added to the
  confirmed list. The compatibility text now says the protocol decides, not the year.


## 0.12.0 - 2026-11-13

### Dashboard

- **CPU and GPU usage** now sit beside the fan speed on the two cards: CPU from the idle/total time
  between polls, GPU from the same NVML reading the GPU page uses. GPU usage reads `--` while the
  dGPU is in D3, because Nitrous will not wake it to take a measurement.
- **A two-minute history** under the cards: 60 samples at one per 2 s poll, 20-100 C, right-aligned
  so the newest sample is at the edge. A sleeping dGPU leaves a gap rather than a drop to zero.
- The history also reports the **peak** in its window - highest CPU and GPU temperature, highest fan
  speed and highest usage - reset as the window rolls.

### Setup

- **Custom boot logo.** SETUP > STARTUP shows the picture Acer's firmware reads at power-on and
  replaces it with your own. Any picture is accepted and re-encoded to a baseline JPEG (or a GIF if
  the encoder produces anything else), scaled to at most 40 % of the panel so the firmware's decoder
  takes it. REMOVE deletes the picture and brings Acer's logo back. The card only appears where the
  firmware advertises the feature: SMBIOS record 0x0D or the BIOS setup's switch answering 0/1.
- The write is a file on the EFI system partition, not a BIOS change: temp file, flush, rename,
  read-back hash check and a free-space guard, and the firmware switch is remembered so REMOVE puts
  it back. Wiping or reinstalling the OS removes the picture with the partition.
- **Battery health**: design capacity, what the pack holds now and the cycle count, in the same card
  as the 80 % charge limit. Read once when the dashboard opens, from the battery's WMI classes, with
  `powercfg /batteryreport /xml` as the fallback for drivers whose `BatteryStaticData` class fails to
  instantiate (the AN16S-61 is one).
- The page reads as sections now: one spacing rule for the labels, one gap between cards, and the
  battery rows are a single block. `EXPORT DIAGNOSTICS` became `EXPORT ZIP`, which is what it does
  and no longer clips its own label.

### Lighting

- **The saved lighting is re-applied after a power-mode change**, two seconds later so Acer's
  acknowledgement has finished. The firmware lights the keyboard on a mode change even when the
  saved state is off, and on models with a controller the flash left its colour behind; until now
  nothing put the preset back until the next manual edit. The same restore runs at startup.
- **The Fn-brightness hint no longer returns after a slider is moved.** The sliders write the
  lighting controller while the Fn keys write a separate EC register, so moving a slider left the
  register untouched and the hint reappeared on the next open. A slider move now applies its level
  to that register too - snapped to its five steps and debounced, because each write opens the EC
  HID - and both sides are compared on those same five steps.

### Diagnostics

- **EC probe version 13** asks the firmware about CoolBoost the way Acer's own software does:
  APGeAction function 7's marker (1 = CoolBoost, 6 = the operating mode) and, when it is CoolBoost,
  sub-function 2's state. Both answers and a verdict go into the JSON and the text report.
- The boot-logo preview no longer throws when the EFI partition cannot be read, which happens on a
  dashboard opened without elevation; it shows no preview and logs the reason instead.


## 0.11.0 - 2026-11-09
<!-- release-name: Total Lightning Control -->

### Lighting

- **Screen sync.** The four zones follow the colours on screen, with a **Screen saturation** slider
  (0-200 %), a brightness cap and a **Follow** target (`Keyboard` or `Keyboard + lid logo`). It is a
  software effect: the tray keeps writing while the dashboard is closed, and turning it off restores
  the saved preset. Protected content and true fullscreen can block the capture; it is not a
  firmware effect.
- **Pulse with sound** on top of screen sync: the screen supplies the colours while the system audio
  scales their brightness, with a **Silence floor** (0-10 %) so hits can fall fully dark or keep a
  dim glow.
- **Sound sync** is its own source, taken from WASAPI loopback (system audio, never the microphone).
  **Peak** follows loudness, **Spectrum** splits bass / low-mid / high-mid / treble across the
  zones, **Beat** lands on kick onsets, and **Vibe** is a three-layer engine ported from the
  MIT-licensed KB-Breathe. A shared **Sensitivity** slider sets the threshold, and 16-, 24- and
  32-bit mix formats are accepted.
- **Vibe is the default on five-step keyboards.** A kick holds step 4 for about 110 ms and then
  drops straight to the base level, so the backlight goes 4 -> 0 instead of walking 4-3-2-1. Hi-hats
  give 3, sustained vocals 1-2, and silence gives 0. Levels map 1:1 onto the firmware's 25 % steps.
- **The active preset is the sync base.** Global contributes its colour and effect, Area its zone
  colours and Dynamic effect, and brightness follows that preset's slider. Switching Global/Area no
  longer suspends sync; the source is remembered and resumed.
- With sound sync on, the **firmware keeps animating the selected effect** while the audio drives
  its brightness, and both effect and speed stay editable. The **lid is written once as Static**,
  because the cover logo stutters when its brightness or speed is rewritten per frame.
- Sync **pauses for 1.5 seconds during a power-mode flash** so the controller's acknowledgement is
  not overwritten, and it keeps working from Area / Keyboard as well as Global.
- The **lid-logo check writes green** and asks again once for older answers: red is already in the
  power-mode palette, so it proved nothing on a Performance machine. A lid that only follows the
  power-mode key is explained and its controls are hidden.
- **Fn brightness is respected.** The LIGHT page reads the EC level once on open and, if it differs
  from the saved preset, says so under the slider instead of overwriting it. The saved preset is
  applied once when the tray starts, not every time the dashboard opens.

### Keyboard

- **Backlight brightness on models without a lighting controller**, for example the single-colour
  ANV15-52: a five-step row (`Off`, `25`, `50`, `75`, `100`) in Setup > KEYBOARD, using the EC HID
  interface where the model has one and `APGeAction` where it does not. Values snap to the
  firmware's levels, and toggling auto-off no longer resets the brightness.
- **Sound sync on that same five-step path**: Setup > KEYBOARD > **Pulse with sound** drives the
  backlight from the system audio with **Vibe**, **Beat** or **Peak**, and restores the chosen level
  when it stops. The pulse reaches 0 between hits rather than stopping at 25 %.

### Hotkeys

- Four new global bindings: **Cycle Fan Mode** (Auto -> Max -> Custom), **Screen Sync**,
  **Sound Sync** and **Next Lighting Effect**. All are unbound by default, confirm with an OSD, and
  the two lighting ones are hidden where the keyboard has no RGB zones.
- The **Global Hotkeys** card is grouped by where each action applies (WINDOW, DASHBOARD, LIGHT
  PAGE), with a separator and a one-line description for every binding.

### Dashboard

- The **Whisper Mode** label follows the request immediately, so it no longer vanishes while Quiet
  is still asking for it.

### Website

- An **interactive simulator** renders the dashboard, the four zones, the lid logo and the sync
  behaviour in the browser, linked from the header and the hero.
- The README and site describe the screen and audio sync as **TOTAL LIGHTNING CONTROL**.

### Diagnostics

- **EC probe version 12** records the keyboard type and both brightness paths, plus which one the
  model uses, so coverage can be mapped from a report without writing anything to the hardware.

### Build

- The executable carries **Jeremy Aliparo** as company and author, a copyright line and a one-line
  description.

## 0.10.0 - 2026-11-08

### Lighting

- The `KB` page is now `LIGHT`, and it drives the lid's cover logo as well as the keyboard. Both use
  the keyboard's own HID controller: no Acer service, driver or pipe is involved.
- **Global** and **Area** are two presets. Opening one applies it: Global writes both devices, Area
  re-applies the keyboard and the logo from their own settings. They keep separate settings, and the
  preset in use is remembered and applied on the next launch.
- **Global speed has five steps, each a matched pair** captured from the OEM software: the keyboard
  takes 1/3/5/7/9 while the cover logo takes 1/2/3/4/5. Sending the same number to both made the two
  drift apart above 5, because the logo has five steps and the keyboard nine.
- Colour applies to **Static** only. The animated effects run their own palette, so Global greys its
  colour to `Auto` and the Dynamic panel does not offer one.
- **Static** keeps the four per-zone colours; **Dynamic** sets one effect across all four with its
  own speed (1-9). Switching between them applies the selected one immediately, and Dynamic no
  longer lists Static, which is not an animation.
- The Area tab is a single card: the Keyboard/Cover logo selector sits at the top under a `DEVICE`
  label and a hairline, then the mode selector, then the settings. Brightness comes before Speed in
  every view, and the segmented buttons carry icons.
- A **single-colour keyboard** gets one Colour chip instead of four zone swatches that cannot work.
- The cover logo supports `Static`, `Breathing` and `Neon`; Breathing and Neon cycle their own
  palette (the colour reads `Auto`) and the logo has five speed steps. Selecting an effect it does
  not implement leaves it on its previous mode, which is what the OEM software does.
- **The lid logo is confirmed once.** On the first visit to Lighting, Nitrous writes a test colour to
  the lid and asks whether the "N" lit up. The answer is remembered, nothing further is written if it
  did not, and the check can be repeated with **TEST LID LOGO** or **CHECK AGAIN**.
- **Power mode change flash**, on by default, reproduces the OEM acknowledgement: the keyboard blinks
  in the mode's colour, and the firmware brings the power/mode key and the lid with it. The
  controller looks the colour up in a fixed palette, so the values Acer sends are used - white,
  orange, red and violet; anything else falls back to orange.
- The keyboard and the cover logo animate on independent controllers, so their pulses are not
  phase-locked. The Global card says so rather than promising a synchronisation the hardware does
  not have.
- Keyboard backlight auto-off moved to Setup, next to the hotkeys.
- A model with no reachable keyboard-lighting controller gets **no LIGHT tab** instead of a page of
  disabled controls. Its Fn keys may still change the backlight, but no user-mode interface exposes
  that, so there is nothing a control could do.

### Appearance

- Nitrous takes its accent colour from seven fixed accents on the Setup page, plus `Auto` (follow
  Windows) and a **custom picker for any colour**. The choice is remembered; a custom colour is
  stored as its hex.
- Custom colours added with **Add to Custom Colors** are remembered across sessions and shared by
  every colour picker: accent, Global, keyboard zones and cover logo.
- The accent is contrast-checked before use, and every colour in the interface comes from one
  palette rather than ~270 literals. Status colours stay fixed, so a temperature crossing a
  threshold looks the same whatever accent you pick.
- The GPU page's **APPLY** button follows a live accent change instead of keeping the one it started
  with.

### Hotkeys

- `Ctrl + Home` opens the dashboard out of the box, seeded only on a machine that has never stored a
  dashboard binding, so a binding you cleared stays cleared.
- Cycling the power profile stays unbound by default: changing a machine's power mode from a key
  press you forgot you set is a worse surprise than having no binding.
- The binding boxes live on the Setup page and are taller, so a shortcut reads as a key rather than
  as a text field that happens to contain one.

### Quiet mode

- Quiet now also tells NVIDIA's driver that a client asked for WhisperMode, which is what the NVIDIA
  App reads before it offers its WhisperMode controls. It does not change the power cap or the fans.
- The POWER row says `Whisper Mode: On` while it is requested, and the label disappears as soon as
  another mode releases it.

### Setup

- A new `KEYBOARD` section holds the global hotkeys, Sticky Keys and the keyboard backlight auto-off.

### Updates

- A test build is told plainly what it is when a release exists: "You're running a test version of
  Nitrous (…). The release version … is available on GitHub." Stable installs keep the prompt they
  have always had, and a release outranks a test build of the same version.

### Diagnostics

- EC probe version 11 lists Acer's own HID interfaces (`1025`, `0CF2`) and the keyboard controller
  vendors Acer ships (`04F2`, `05AF`, `0D62`). That separates "this model has no lighting
  controller" from "this model's keyboard is a USB device Nitrous does not speak".

### Not in this release

- **PL1/PL2 are not adjustable.** They need MSR `0x610`, which is ring0, and shipping a kernel driver
  for one setting would change what Nitrous is. The EC table some models expose is a capability
  record, not the applied limits. ThrottleStop remains the right tool for that.

## 0.9.0 - 2026-11-01

Nitrous 0.9.0 is the first release for external testing. It is not a stable release: several
controls depend on firmware that varies between models, and a few are still out of reach.

### Power modes

- `QUIET / BALANCED / PERFORMANCE / TURBO` now actually change the laptop's operating mode, and
  the enforced GPU power limit follows it. On the AN16S-61 that is 80 / 85 / 100 / 115 W.
- Nitrous used to write the Acer WMI misc register for this. The firmware stores that value and
  echoes it back but does not apply it, so the buttons looked like they worked and changed
  nothing. On models with an embedded-controller HID interface the mode is set there instead, and
  the mode is read back after every change so a refused one is never shown as active.
- Models without that interface keep the WMI path.
- That path is not a fallback in name only. On an ANV15-41, which has no embedded-controller
  interface, `Performance` moves the enforced limit to 65 W ΓÇö confirmed with `nvidia-smi`, not
  assumed from the register.
- Turbo is offered whenever the channel Nitrous actually uses lists it, not only when the WMI
  register advertises it, so models that used to hide the button now show it. A failed read is
  retried instead of being remembered for the session.

### Fans

- Fan curves rise instantly but no longer fall instantly. When the target drops, the fans hold for
  3 seconds and then step down at a chosen rate, so a short burst of load no longer makes them rev
  up and drop again.
- **Ramp down** in the curve editor: `Off`, `Gentle` (5 %/s), `Balanced` (10 %/s, default) and
  `Fast` (20 %/s). `Off` keeps the previous behaviour.
- The ramp never applies at or above 90 ┬░C: the fans go straight to the curve's speed.
- The curve editor now uses the dashboard's colours instead of the old blue theme.

### Keyboard lighting

- The `KB` page can set the keyboard's four lighting zones, an effect, and brightness. Static
  colours are per zone; an effect applies to all four.
- An `ALL` tile beside the four zones sets every zone to one colour in a single pick, which is
  what most people want. The tile previews the four zones as a gradient, so a mixed setup is
  visible without opening each one.
- This talks to the keyboard's own HID controller (an ENEK interface). The Acer WMI lighting
  methods store values the firmware never applies, so they were not usable for this.
- On models without that controller the card appears disabled, so an absent feature is not
  mistaken for a broken one.
- The four zones are also withheld when SMBIOS reports a single-colour keyboard, so a model that
  can only light one colour is not offered four swatches that cannot do anything.
- **Auto-off** turns the keyboard backlight off after a chosen time (`Never`, 30 seconds, 1 minute,
  5 minutes). The controller takes brightness and auto-off in one write, so Nitrous reads the
  current level first and keeps it rather than guessing.
- The auto-off is now read back after it is written. A controller that answers "done" but has
  nowhere to store the value is disabled with an explanation, instead of accepting the change and
  doing nothing.
- Opening the dashboard re-applied the lighting, which switched the backlight back on without
  re-arming the auto-off, so the keyboard stayed lit until the timeout was picked again. Any
  lighting change now re-arms the saved auto-off, debounced so dragging the brightness slider
  costs one write rather than one per tick.
- Where there is no embedded-controller interface, the same 30-second auto-off is a firmware timeout
  reachable over Acer's `APGeAction`. Nitrous sets that too and reads it back, so the feature now
  works on models that only expose it that way. That path is on/off at 30 seconds rather than a list,
  and the backlight returns on the next key press after the timer has already switched it off ΓÇö
  the firmware's behaviour, not a Nitrous choice.

### Accessibility

- **Sticky Keys** on the `KB` page: the Windows setting that lets you press one key at a time for
  shortcuts. It is a per-user preference rather than firmware, so it works on every model. The flags
  are read from Windows before changing them, so the confirmation and sound preferences are kept.

### Battery and USB

- **USB Charging While Off** on the Setup page: keeps charging USB devices while the laptop is
  off, stopping at 10 %, 20 % or 30 % battery. Nitrous reads the firmware's current state when the
  page opens, and the controls stay disabled on models that do not implement it.
- The state is validated before it is trusted. A firmware that answers something other than on or
  off is treated as not implementing the feature, rather than that value being read as "off" and
  offering a toggle that cannot work.

### Other Nitro models

- Nothing is keyed to a specific model. At startup Nitrous reads what the laptop reports ΓÇö its
  Acer SMBIOS tables, which Acer WMI methods exist, whether the embedded controller has a HID
  interface and which modes it lists ΓÇö and picks the mode channel from that. An unlisted Nitro
  that follows the same protocol works without a new build.
- The only per-model data is a short list of firmware quirks that cannot be probed; a model that
  is not on it gets the plain protocol.

### GPU page

- The GPU page reports the power limit the laptop is enforcing (`draw / enforced / max W`) and
  never writes it directly.

### Dashboard

- Disabled toggles now look disabled. The toggle style had no disabled state, so a control the
  model does not support looked exactly like one that worked. The same style is used by CPU Power,
  Battery Limit, USB Charging and GPU clock ownership.
- A disabled control's tooltip now appears. WPF hides tooltips on disabled elements by default, so
  the explanation of why a control was unavailable could never be read.
- The Dashboard scrolls. The custom fan section was cut off at the bottom on shorter windows.
- The `KB` page scrolls too, for the same reason, and hotkey text is centred in its box instead of
  sitting against the left edge.
- The GPU temperature no longer shows `--` while the GPU is awake: the embedded controller reports
  0 on some models, so the driver's reading is used instead when it is available.

### Display

- The refresh rate is a list of the rates the display actually advertises, instead of Auto / 60 /
  Max. `Auto` uses the rate you chose on AC and 60 Hz on battery.
- The current rate is shown next to the `DISPLAY` label, so the choice and what the screen is
  actually running are both visible.
- **LCD Overdrive** on the Dashboard, beside the refresh controls. Overdrive is a property of the
  panel rather than the model, so the control only appears where the firmware reports the panel
  supports it; where it does not, the whole row is collapsed instead of leaving a gap.
- Refresh and overdrive are two rows in one card, each with its label on the left and its control on
  the right, and the selected rate is centred in the list rather than pinned to the left edge.
- A panel without overdrive can answer the same `0` as a panel that has it switched off, so the
  change is read back after it is written. A panel that ignores the write is hidden with a log
  entry instead of looking like it worked.

### Diagnostics

- New **EC PROBE** button writes a read-only report of this machine's Acer firmware: the WMI
  classes and method IDs it exposes, the EC HID interface and the modes it lists, the SMBIOS
  gaming version, the sensor addresses Nitrous uses, and the power-mode and supported-profile
  registers. It never calls a `Set*` method. Reports are saved to
  `%LOCALAPPDATA%\Nitrous\ec-probe`, so a report from another Nitro model can be compared against
  one that is known to work.
- The probe also reports the keyboard backlight: the SMBIOS colour count, whether the EC HID and
  ENEK interfaces are present, and a read-only sweep of `GetGamingKBBacklight`. That is what shows
  whether a model without the EC interface can still set the auto-off over WMI.
- **Export Diagnostics** now includes the newest EC probe report. It is written to a separate
  folder, so it used to be missing from the bundle even when someone had just run it.
- The probe covers more of the machine: the fan behaviour, speed and table, the battery interface,
  every Acer-vendor HID interface by usage page, and the keyboard auto-off state. Both
  `APGeAction` and `AcerGenericMethod` are swept, because they are separate function spaces and
  reading the wrong one answers `0xE1` for everything.
- Every call records why it failed rather than reporting a silent null, and answers that are byte
  arrays are reported as hex instead of being dropped.

## 0.8.5 - 2026-10-27

### GPU page

- `RESET` and `APPLY` share one compact action row inside `CLOCK OFFSETS`.
- Offsets are positive-only: core `0..300 MHz`, memory `0..1000 MHz`, displayed with a `+`
  prefix. Negative values saved by older versions are clamped to `0` on first run.
- A sleeping dGPU is detected from its Windows power state instead of by probing it, so Nitrous
  no longer wakes the GPU just to find out that it is asleep.
- The clock watchdog skips its check when the active profile is `0/0` and Nitrous owns no
  offset. On battery this removes the wake that used to happen every two minutes.
- `Deep GPU Telemetry` polls only while the GPU page is open, and an asleep GPU shows `Asleep`
  instead of stale readings. It still turns itself off automatically if the GPU is powered but
  NVML stops responding.

### Hotkeys

- Editing a hotkey on the `KB` page applies immediately. The "restart required" note is gone.

### Dashboard

- Pressing the dashboard hotkey repeatedly now reuses one window instead of opening several.
- A saved off-screen position is recovered onto the primary display, including when a monitor
  is unplugged. New **Reset Dashboard Position** tray item.

## 0.8.4 - 2026-10-25

### Lower idle memory

- NVML is now initialized on demand instead of at tray startup. The tray no longer maps the
  ~23 MB NVIDIA driver image just to sit in the notification area; it loads only when the fan
  curve engine needs the NVML temperature fallback or the dashboard requests deep telemetry.
- Shutdown and re-initialization paths only touch NVML when this process actually loaded it,
  so a normal tray exit cannot pull the driver in by accident.
- The dashboard's software-rendering setup moved out of tray startup. Starting the tray no
  longer creates a WPF composition device for a process that only hosts a WinForms tray icon.
- Net effect: the idle tray process is roughly 20 MB smaller in private commit and working
  set. Dashboard launch is unchanged or slightly faster, because NVML initialization now runs
  off the UI thread alongside the existing telemetry polling.
- Per-profile GPU offsets, the 0.8.3 clock-ownership switch, the 30-second watchdog, and the
  diagnostics bundle behave exactly as before.

### Redesigned power-profile overlay

- The hotkey toast is a new card: Nitrous logo tile, `POWER PROFILE` caption, the profile name,
  a per-profile accent bar, and a status dot. Quiet is green, Balanced blue, Performance amber,
  Turbo red.
- The card is rendered once per profile and resolution into a layered-window surface, then
  animated by changing only its opacity and position. There is no per-frame text rendering and
  no WPF dependency, so the overlay does not hitch the tray or the foreground app.
- The overlay scales with the monitor's DPI and clamps to roughly 30% of the work area width on
  small panels. It appears on the monitor that owns the active window, falling back to the
  monitor under the cursor.
- A second profile change while the card is visible swaps the content in place instead of
  flashing the toast out and back in.
- The toast is shown as soon as the hotkey saves the new profile, before the WMI/NVAPI writes
  finish, so a sleeping dGPU no longer delays it. Surfaces are pre-warmed after boot, so the
  first hotkey does not pay the first-render cost.
- The app declares per-monitor V2 DPI awareness, and the overlay respects the reduced-motion
  setting by skipping the fade when UI animations are disabled.

## 0.8.3 - 2026-10-24

### GPU clock ownership is now opt-in

Nitrous no longer writes GPU clocks unless you explicitly allow it.

- Added a **Nitrous manages GPU clocks** switch in the `CLOCK OFFSETS` card on the GPU page.
- The switch defaults to **off**, including for existing installs. Updating to 0.8.3
  immediately stops every automatic GPU write. The state is not inferred from existing
  per-profile offsets, so a machine that was tuned by another tool is not taken over by an
  update.
- While the switch is off, Nitrous is read-only for GPU clocks. Startup, power-profile
  cards, the power-cycle hotkey, AC/DC switching, resume, the 30-second watchdog, **APPLY**,
  and **RESET** all skip the write. Telemetry, current clocks, temperatures, and the live
  offset readout keep working.
- While the switch is on, Nitrous owns the P0 core and memory offsets:
  - saved per-profile offsets apply at startup, profile switches, hotkeys, AC/DC changes,
    resume, and every watchdog tick;
  - a profile saved as `0/0` means stock clocks for that profile and does write `0/0`;
  - **APPLY** saves and verifies the current values, and **RESET** returns the active profile
    to stock.
- The switch is enforced inside `NvidiaGpuManager`, not only in the UI, so no call site can
  bypass it. The tray reads the shared setting on every watchdog tick, so toggling it in the
  dashboard takes effect immediately without restarting Nitrous.
- The sliders, offset boxes, **APPLY**, and **RESET** are disabled while the switch is off,
  and the card states that the displayed offsets come from the driver rather than Nitrous.

### Warnings and safe cleanup

- Enabling the switch now explains exactly what Nitrous will write, that `0/0` returns the
  GPU to stock, and that Nitrous cannot preserve another tool's voltage/frequency curve.
- If `MSIAfterburner.exe` is running, the warning is stronger: two tools writing GPU clocks
  will fight and an mV curve may reset. It asks you to set Afterburner's Core and Memory
  sliders to `0` or to close Afterburner first. If Afterburner is registered to start with
  Windows, the warning says so too.
- Turning the switch off never writes by itself. If Nitrous recorded the offsets it last
  applied, it offers to clear them once:
  - **Yes** writes `0/0` only when the GPU still reports exactly the offsets Nitrous applied;
  - **No** leaves the current offsets alone;
  - **Cancel** keeps GPU clock management on.
- Nitrous records those offsets (`GpuLastAppliedCore` / `GpuLastAppliedMemory`) after a
  verified write, so the cleanup offer cannot clobber a value another tool has since set.

### Diagnostics

- Every GPU clock write now logs its trigger (`startup`, `startup-apply`, `profile-click`,
  `hotkey`, `acdc`, `watchdog`, `apply`, `reset`, `enable`, `disable-clear`) together with the
  previous and new offsets.
- `gpu.json` and `summary.txt` now report `gpuClockManagement`, `lastAppliedOffsets`,
  `voltageOverridesDetected`, `baseVoltageCount`, `generalVoltageCount`, and the P0 base
  voltage entries with their editable flag and mV values.
- A clock write that sees an external voltage override logs a warning, so the next
  diagnostics bundle shows whether Nitrous wrote while an Afterburner curve was active.

### Behavior changes to be aware of

- An update no longer applies your saved GPU offsets until you turn the switch on. If you
  rely on Nitrous for per-profile OC, enable it once on the GPU page.
- With the switch on, switching to a `0/0` profile now returns the GPU to stock clocks.
  Previously an automatic path could leave the previous profile's offset in place.
- Startup applies a stock profile only when management is on, and a mid-boot disable stops
  the retry loop instead of writing once the driver appears.
- Fan curves, CPU power limits, processor boost, charge limit, refresh switching, Acer
  service control, hotkeys, OSD, and the updater are unchanged.

### Notes

- Nitrous still writes only P0 Graphics and Memory clock deltas through a sparse
  `SetPstates20` request and never writes voltage. It cannot preserve an external mV curve,
  so Nitrous and MSI Afterburner should not both apply GPU clocks.
- Offsets remain per power profile. `0/0` is a real value when management is on, not a
  "leave whatever is there" placeholder.

## 0.8.2 - 2026-10-24

- Battery charge and discharge telemetry now refresh after resume and AC/DC changes instead
  of showing a stale rate.
- The Acer background services page clearly reports when no restore baseline exists, instead
  of implying that a restore is available.

## 0.8.1 - 2026-10-24

- Added processor boost mode selection with separate AC and battery modes, original-value
  backups, and restore.
- Added Acer background service controls with an exact start-type and running-state backup
  and a matching restore.

## 0.8.0 - 2026-10-23

- Added a redacted diagnostics export from **Settings ΓåÆ Diagnostics**.
- Restored the power-profile OSD and hardened hardware, ACPI, and GPU state handling.
- Built-in GPU profile defaults are stock `0/0`, and legacy automatic offsets are migrated
  to `0/0` on first run.

