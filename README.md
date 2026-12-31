<div align="center">

<a href="https://jeremyaliparo.github.io/nitrous/">
  <img src="assets/nitrous-hero.gif" alt="Nitrous wordmark beside a matte architectural blueprint study of the Twin Conduit N mark with compass construction lines and a subtle violet and cyan light sweep" width="800" />
</a>

### Pure, zero-bloat hardware control for Acer Nitro laptops.
*No OEM service stack. No telemetry daemon. One portable executable talking straight to the firmware.*

<br />

<p>
  <a href="https://github.com/jeremyaliparo/nitrous/releases/latest">
    <img src="https://img.shields.io/github/v/release/jeremyaliparo/nitrous?style=for-the-badge&logo=github&label=Release&labelColor=13131c&color=7c3aed&include_prereleases" alt="Latest Release" />
  </a>
  <a href="https://github.com/jeremyaliparo/nitrous/releases">
    <img src="https://img.shields.io/github/downloads/jeremyaliparo/nitrous/total?style=for-the-badge&logo=github&label=Downloads&labelColor=13131c&color=ef2b3f" alt="Total Downloads" />
  </a>
  <a href="https://github.com/jeremyaliparo/nitrous/stargazers">
    <img src="https://img.shields.io/github/stars/jeremyaliparo/nitrous?style=for-the-badge&logo=github&label=Stars&labelColor=13131c&color=f59e0b" alt="GitHub Stars" />
  </a>
  <a href="https://jeremyaliparo.github.io/nitrous/simulator.html">
    <img src="https://img.shields.io/badge/Try_Simulator-Live_Demo-06b6d4?style=for-the-badge&labelColor=13131c" alt="Try Interactive Simulator" />
  </a>
  <a href="https://discord.gg/PGWzb3mHbG">
    <img src="https://img.shields.io/badge/Discord-Community-5865F2?style=for-the-badge&logo=discord&logoColor=white&labelColor=13131c" alt="Discord Community" />
  </a>
</p>

<p>
  <a href="https://jeremyaliparo.github.io/nitrous/"><b>Website</b></a> &nbsp;·&nbsp;
  <a href="#two-dashboards-one-app"><b>Screenshots</b></a> &nbsp;·&nbsp;
  <a href="#capabilities"><b>Capabilities</b></a> &nbsp;·&nbsp;
  <a href="#quick-start"><b>Quick Start</b></a> &nbsp;·&nbsp;
  <a href="#compatibility"><b>Compatibility</b></a> &nbsp;·&nbsp;
  <a href="#safety--non-destructive-design"><b>Safety</b></a> &nbsp;·&nbsp;
  <a href="#troubleshooting"><b>Troubleshooting</b></a> &nbsp;·&nbsp;
  <a href="#building-from-source"><b>Build</b></a>
</p>

<sub>
  <b>9 UI Languages:</b> English · Русский · Українська · Türkçe · Português · Español · Deutsch · Français · Bahasa Indonesia
  <br />
  Switch anytime in <b>Setup → Theme → Language</b>
</sub>

</div>

<br />

<table>
  <tr>
    <td align="center" width="25%">
      <h3><code>0</code></h3>
      <b>Background Services</b><br />
      <sub>Single portable <code>.exe</code> living quietly in your system tray.</sub>
    </td>
    <td align="center" width="25%">
      <h3><code>0</code></h3>
      <b>Idle dGPU Wakes</b><br />
      <sub>Sleeping <code>D3</code> GPUs are checked via cached Windows PnP state—never woken.</sub>
    </td>
    <td align="center" width="25%">
      <h3><code>0</code></h3>
      <b>Telemetry</b><br />
      <sub>No accounts, no analytics, no background uploads.</sub>
    </td>
    <td align="center" width="25%">
      <h3><code>100%</code></h3>
      <b>Reversible</b><br />
      <sub>CPU baselines, boost modes, and Acer services are snapshotted before any write.</sub>
    </td>
  </tr>
</table>

---

## Two Dashboards, One App

Nitrous ships with two full interfaces over the exact same firmware engine: a **Compact Card** that pops up from the tray over whatever you're doing, and a **Desktop Window** with a navigation rail and room for full charts.

Switch between them in **Setup → Theme → Dashboard**. The tray remembers whichever you used last, and each mode keeps its own theme, accent, scale, opacity, and pin state.

| | Compact Card *(Default)* | Desktop Window |
| :--- | :--- | :--- |
| **Form Factor** | `375 × 660`, always-on-top tray panel | `1280 × 820` resizable or fullscreen window |
| **Navigation** | 5 bottom tabs: `DASH` · `SILICON` · `LIGHT` · `SCENES` · `SETUP` | Left navigation rail + dedicated `SETUP` category rail |
| **Best For** | Quick checks & switches mid-game | Deep tuning, charts, and layout setup |

### Desktop Window

<p align="center">
  <a href="assets/desktop-dash.png">
    <img src="assets/desktop-dash.png" alt="Desktop DASH: processor and graphics gauges, airflow, power profile, thermal history, display, and TrueHarmony" width="100%" />
  </a>
  <br />
  <sub><b>DASH</b> — Live gauges, airflow, power profiles, thermal history, display, and TrueHarmony</sub>
</p>

<table>
  <tr>
    <td align="center" width="50%">
      <a href="assets/desktop-silicon.png"><img src="assets/desktop-silicon.png" alt="Desktop SILICON page: processor and graphics tuning" width="100%" /></a>
      <br /><sub><b>SILICON</b> — CPU &amp; GPU limits, clocks, thermals</sub>
    </td>
    <td align="center" width="50%">
      <a href="assets/desktop-light.png"><img src="assets/desktop-light.png" alt="Desktop LIGHT page: keyboard preview, presets, and sync" width="100%" /></a>
      <br /><sub><b>LIGHT</b> — Keyboard preview, presets &amp; sync</sub>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <a href="assets/desktop-scenes.png"><img src="assets/desktop-scenes.png" alt="Desktop SCENES page: one-click power, fan, audio, and tuning bundles" width="100%" /></a>
      <br /><sub><b>SCENES</b> — One-click power, fan, audio &amp; tuning bundles</sub>
    </td>
    <td align="center" width="50%">
      <a href="assets/desktop-setup.png"><img src="assets/desktop-setup.png" alt="Desktop SETUP page: category rail and Theme settings" width="100%" /></a>
      <br /><sub><b>SETUP</b> — Power, System, Keys, Sound &amp; Theme</sub>
    </td>
  </tr>
</table>

### Compact Card

<table>
  <tr>
    <td align="center" width="20%">
      <a href="assets/dashboard.png"><img src="assets/dashboard.png" alt="Compact DASH tab" width="100%" /></a>
      <br /><sub><b>DASH</b></sub>
    </td>
    <td align="center" width="20%">
      <a href="assets/gpu.png"><img src="assets/gpu.png" alt="Compact SILICON tab" width="100%" /></a>
      <br /><sub><b>SILICON</b></sub>
    </td>
    <td align="center" width="20%">
      <a href="assets/keyboard.png"><img src="assets/keyboard.png" alt="Compact LIGHT tab" width="100%" /></a>
      <br /><sub><b>LIGHT</b></sub>
    </td>
    <td align="center" width="20%">
      <a href="assets/scenes.png"><img src="assets/scenes.png" alt="Compact SCENES tab" width="100%" /></a>
      <br /><sub><b>SCENES</b></sub>
    </td>
    <td align="center" width="20%">
      <a href="assets/settings.png"><img src="assets/settings.png" alt="Compact SETUP tab" width="100%" /></a>
      <br /><sub><b>SETUP</b></sub>
    </td>
  </tr>
</table>

---

## Capabilities

<table>
  <tr>
    <td valign="top" width="50%">
      <h3>Power, Silicon &amp; Thermals</h3>
      <ul>
        <li><b>Firmware Power Modes:</b> Direct EC/WMI switching for <b>Eco</b> (battery-only where supported), <b>Quiet</b>, <b>Balanced</b>, <b>Performance</b>, and <b>Turbo</b>, with WhisperMode on Quiet/Eco.</li>
        <li><b>Intel &amp; AMD CPU Power Limits:</b> Lower-only caps via <a href="https://pawnio.eu">PawnIO</a> when installed — <code>PL1</code>/<code>PL2</code> on Intel and <code>PPT</code>/<code>EDC</code>/<code>TDC</code> on supported Ryzen chips, strictly clamped to the firmware's own ceiling per mode and AC/DC.</li>
        <li><b>Custom Fan Curves:</b> Auto, Max, manual 1–100%, and per-profile curves with instant spin-up, gradual ramp-down, and CoolBoost where firmware exposes it.</li>
        <li><b>Battery Suite:</b> Charge limit, one-click battery calibration, USB charging while off, and honest live Windows charge/discharge wattage.</li>
      </ul>
    </td>
    <td valign="top" width="50%">
      <h3>Scenes &amp; Automation</h3>
      <ul>
        <li><b>One-Click Scenes:</b> Save named bundles of power mode, fans, TrueHarmony preset, CoolBoost, and opt-in CPU/GPU tuning overrides. Unchecked sections stay untouched.</li>
        <li><b>Per-App Rules:</b> Match games or apps by executable to apply a Scene automatically, restoring prior settings when the app closes while respecting manual mid-session overrides.</li>
        <li><b>AC / DC Auto-Switch:</b> Assign separate Scenes for charger and battery, applied automatically on boot, resume, and plug state changes.</li>
        <li><b>Tray &amp; Hotkey Control:</b> Switch Power Modes or Scenes directly from the tray menu, or cycle through saved Scenes with a global hotkey.</li>
      </ul>
    </td>
  </tr>
  <tr>
    <td valign="top" width="50%">
      <h3>GPU Control</h3>
      <ul>
        <li><b>Opt-In Tuning:</b> GPU clock writes are <b>OFF by default</b> so tools like MSI Afterburner are never overwritten. When enabled, a 30 s watchdog repairs driver drift.</li>
        <li><b>Offsets, Thermal Target &amp; Clock Cap:</b> Core (<code>0–300 MHz</code>) and memory (<code>0–1000 MHz</code>) offsets, driver thermal limit, and core clock lock—isolated so NVML never stays resident in the tray.</li>
        <li><b>BIOS GPU MUX:</b> Switch Hybrid / Discrete / Automatic on models without NVIDIA Advanced Optimus; Advanced Optimus laptops defer cleanly to the NVIDIA app.</li>
        <li><b>Weak-Charger Awareness:</b> Flags when a low-wattage USB-C or adapter is capping CPU/GPU power instead of silently showing low wattage.</li>
      </ul>
    </td>
    <td valign="top" width="50%">
      <h3>Hardware Overlay &amp; OSDs</h3>
      <ul>
        <li><b>Zero-WPF Monitor HUD:</b> Click-through layered overlay rendered by the tray with zero overhead when off and zero <code>D3</code> dGPU wakes.</li>
        <li><b>Fully Customizable:</b> 13 selectable metrics (CPU/GPU temp, load, clock, fan, GPU power/VRAM, RAM, battery, power mode), 5 designs (<code>Nitro</code>, <code>Card</code>, <code>Pill</code>, <code>Minimal</code>, <code>Meters</code>), horizontal/vertical layouts, 6 screen anchors, 80–150% scale, and thermal colour alerts.</li>
        <li><b>Mode, Scene &amp; System OSDs:</b> Styled toasts for power/scene switches plus event-driven status cards for <b>Fn + Win</b> (Windows key lock) and <b>Fn + F10</b> (Touchpad)—no Acer services required.</li>
      </ul>
    </td>
  </tr>
  <tr>
    <td valign="top" width="50%">
      <h3>Display, Audio &amp; Lighting</h3>
      <ul>
        <li><b>Per-Monitor Refresh Rate:</b> Driven by each display's real EDID modes (with EDID model names). <code>Auto</code> drops to 60 Hz on battery; <code>Fixed</code> holds your rate on both. Includes <b>LCD Overdrive</b> where supported.</li>
        <li><b>Acer TrueHarmony:</b> Direct DTS APO4 preset control (Off, Music, Voice, Movies, Strategy, RPG, Shooter, Custom, Automatic) following the active audio endpoint.</li>
        <li><b>RGB, Lid Logo &amp; Sync:</b> Global or 4-zone presets over HID or Acer WMI, dedicated Cover Logo control, Mode Flash, plus Screen &amp; Sound Sync (<code>Spectrum</code>, <code>Beat</code>, <code>Vibe</code>).</li>
      </ul>
    </td>
    <td valign="top" width="50%">
      <h3>Appearance, System &amp; Diagnostics</h3>
      <ul>
        <li><b>Deep Personalization:</b> Independent Dark / Light / System palettes (8 curated presets + contrast-checked custom accents), system fonts, 90–125% UI scaling, corner shapes, °C/°F toggle, customizable dashboard cards, and 5 tray icon styles (Nitrous, Nitrous monochrome, Nitro monochrome, mode colour, CPU + GPU temperatures).</li>
        <li><b>Everyday Utilities:</b> Title-bar <b>Keep Awake</b> toggle, firmware <b>Windows Key Lock</b>, and <b>Global Mic Mute</b> across every input device.</li>
        <li><b>Acer Service Disabler &amp; Probes:</b> One-click OEM service disable with exact JSON restore, redacted diagnostic ZIP export, and read-only EC / SMU probes.</li>
      </ul>
    </td>
  </tr>
</table>

<details>
<summary><b>Hardware-adaptive behavior &amp; lighting details</b></summary>

- **Fit to hardware:** Single-colour keyboards show one colour chip instead of four dead zones; models with no reachable controller hide the `LIGHT` tab entirely; three-step Fn-only backlights hide redundant brightness sliders while keeping auto-off.
- **Independent mode styling:** The Compact Card and Desktop Window maintain separate scale, opacity, accent, theme, and pin settings under **Setup → Theme**.
- **Global Mic Mute:** `Ctrl + Alt + Shift + M` mutes every active Windows capture device at once (so calls, games, and recorders can't bypass it) and restores only what it muted on the next press.

</details>

---

## Quick Start

### 1. Requirements

| Component | Requirement |
| :--- | :--- |
| **OS** | Windows 10 or Windows 11 (`x64`) |
| **Runtime** | [**.NET 10 Desktop Runtime (x64)**](https://dotnet.microsoft.com/download/dotnet/10.0) *(required — Nitrous will not start without it)* |
| **Privileges** | Administrator *(requested automatically via app manifest)* |
| **Hardware** | Acer Nitro laptop exposing the gaming WMI interface *(2019–2026 models probed automatically)* |
| **Optional** | [**PawnIO**](https://pawnio.eu) *(only if you want Intel `PL1`/`PL2` or AMD `PPT`/`EDC`/`TDC` CPU power capping)* |

### 2. Download & Verify

Nitrous is completely portable and requires no installer:

1. Download `Nitrous.exe` and `SHA256SUMS` from [**Releases**](https://github.com/jeremyaliparo/nitrous/releases/latest).
2. *(Recommended)* Verify the SHA-256 checksum in PowerShell:
   ```powershell
   Get-FileHash .\Nitrous.exe -Algorithm SHA256
   ```
3. Move `Nitrous.exe` into a permanent folder (e.g. `C:\Tools\Nitrous`) and launch it.

> [!TIP]
> Nitrous starts quietly in the system tray. Right-click the tray icon for instant **Power Mode**, **Scenes**, and **Overlay** toggles, or switch between the Compact Card and Desktop Window in **Setup → Theme → Dashboard**.

### 3. Essential Shortcuts

| Shortcut | Action |
| :--- | :--- |
| <kbd>Ctrl</kbd> + <kbd>Home</kbd> | Summon or hide the dashboard *(rebindable in Setup)* |
| <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>N</kbd> | Open NVIDIA App / NVIDIA Control Panel |
| <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>Shift</kbd> + <kbd>M</kbd> | Global microphone mute / unmute |
| <kbd>Fn</kbd> + <kbd>Win</kbd> / <kbd>Fn</kbd> + <kbd>F10</kbd> | Native firmware lock / touchpad toggles with Nitrous OSD |
| *Custom hotkey* | Cycle **Next Scene** or toggle the **Hardware Monitor Overlay** *(configure in Setup)* |

---

## Compatibility

Nitrous never hardcodes model strings. At startup it probes your SMBIOS tables, WMI methods, and EC HID interfaces, enabling every capability your firmware answers and hiding or explaining anything unsupported.

| Confirmed Model | Model Code | Notes |
| :--- | :--- | :--- |
| **Acer Nitro 5** *(2019)* | `AN517-51` | WMI power modes, fans, and telemetry |
| **Acer Nitro 16S** | `AN16S-61` | EC HID + WMI, 4-zone RGB + lid logo, AMD Ryzen SMU limits |
| **Acer Nitro V 15** | `ANV15-41` | WMI path, verified GPU power limits &amp; Ryzen SMU |

> [!NOTE]
> **Unlisted Acer Nitro models work out of the box** if they expose the standard Acer gaming WMI / EC interfaces. If a control is missing or disabled on your laptop, run **Setup → Diagnostics → EC PROBE** (or `Nitrous.exe --probe-smu` on AMD) and open an issue with the export.

---

## Safety & Non-Destructive Design

> [!CAUTION]
> Nitrous communicates directly with your Embedded Controller (EC), CPU power interfaces, and GPU driver. It is an unofficial open-source project not affiliated with Acer—use it at your own risk.

| Subsystem | Safeguard | How to Revert |
| :--- | :--- | :--- |
| **Fans** | Manual speeds and custom curves are hard-clamped to a **1% minimum** in both UI and WMI layers—fans can never be zeroed by stale values. | Set fan mode to **Auto** |
| **CPU Power Caps** | Strictly **lower-only** (never raises limits above firmware requests). Verified on write and reverted if rejected. | Click **RESET** on the SILICON page |
| **Windows CPU Min/Max &amp; Boost** | Exact pre-existing AC/DC baselines are backed up to `HKCU\Software\Nitrous` before modification. | **Setup / SILICON → RESTORE** *(or exit Nitrous for min/max)* |
| **GPU Clocks** | **OFF by default** (including across updates). Strictly read-only until opted in. Run only one GPU clock manager at a time (don't pair with Afterburner curves). | Toggle **Manage GPU tuning** OFF *(offers to clear Nitrous offsets)* |
| **Acer Background Services** | Strictly opt-in. Exact start types, delayed-auto flags, and states are snapshotted to `acer-services-backup.json` first. | **Setup → Acer Background Services → RESTORE** |
| **Sleeping dGPU (`D3`)** | Checked via cached Windows PnP power state; all NVAPI/NVML calls are skipped while asleep. | Automatic |

---

## Troubleshooting

<details>
<summary><b>GPU offsets keep resetting to 0</b></summary>

- Confirm the background tray process is running (the 30-second clock watchdog lives in the tray).
- Verify **Manage GPU tuning** is **ON** on the `SILICON` page.
- Check `%LOCALAPPDATA%\Nitrous\logs\nitrous.log` for `GPU OC`, `NVAPI`, or `NVML` entries. Every write logs its trigger (`startup`, `profile-click`, `hotkey`, `acdc`, `watchdog`, `apply`, `reset`) with old and new values.
- A sleeping dGPU in `D3` cannot be read or written; Nitrous skips polling until it wakes rather than writing false zeros.
</details>

<details>
<summary><b>MSI Afterburner sliders or mV curve reset when Nitrous starts</b></summary>

- Do not manage GPU clocks with both tools at once. Either leave **Manage GPU tuning** **OFF** in Nitrous, or clear Afterburner's offsets and let Nitrous handle per-profile tuning.
- Nitrous writes sparse P0 clock deltas with `0` voltage entries, which replaces an external voltage/frequency curve. When an external voltage curve is detected, `gpu.json` and the log flag `voltageOverridesDetected`.
</details>

<details>
<summary><b>Fans are not following my custom curve</b></summary>

- Custom curves run only when fan mode is set to **Custom** and curve mode is enabled.
- Confirm Nitrous is running elevated (Administrator) and your firmware exposes `AcerGamingFunction`.
- Check the log for WMI write failures; failed writes retry automatically on the next 2-second tick.
</details>

<details>
<summary><b>Acer hotkeys or lighting stopped working</b></summary>

- Open **Setup → Acer Background Services** and click **RESTORE** to re-enable and start OEM services from your snapshot.
- If Nitrous reports *already disabled; no Nitrous backup to restore*, those services were disabled outside Nitrous—re-enable them in `services.msc`.
- Partial restores keep `%LOCALAPPDATA%\Nitrous\acer-services-backup.json` intact so you can retry.
</details>

<details>
<summary><b>A control is greyed out or hidden</b></summary>

Hover any disabled control to see the exact firmware reason:
- **Keyboard Zones / LIGHT tab:** Requires a 4-zone RGB or reachable lighting controller. Single-colour models get one swatch; 3-step Fn-only backlights hide the brightness slider; unreachable controllers hide the `LIGHT` tab.
- **Cover Logo:** Verified once with a test colour on first visit; if unresponsive, controls stay disabled and nothing further is written.
- **Keyboard Auto-Off / Windows Key Lock:** Require firmware EC/gaming-profile support; hidden when the firmware does not report them.
- **CoolBoost:** Shown only when firmware confirms `APGeAction` function 7 is CoolBoost (never shown where that function controls power modes).
- **USB Charging While Off / Battery Calibration:** Shown only where the Acer WMI class reports support.
- **BIOS GPU MUX:** Hidden automatically on NVIDIA Advanced Optimus machines (switch live in the NVIDIA App instead).
- **LCD Overdrive:** Hidden when the panel reports no overdrive support.
</details>

<details>
<summary><b>Audio crackles or LatencyMon DPC spikes during Sound Sync</b></summary>

- On **five-step backlights** without a dedicated HID lighting controller, **Pulse with sound** drives brightness over ACPI. On some models (measured on an `ANV15-51`), continuous ACPI traffic causes audio DPC/ISR spikes.
- **Pulse with sound** is off by default and flagged in the UI on affected keyboards—leave it off if you hear crackle. HID-controller RGB keyboards are unaffected.
</details>

<details>
<summary><b>Auto-update says "manual download required"</b></summary>

- The release is missing both a GitHub asset digest and a checksum file (`SHA256SUMS` / `Nitrous.exe.sha256`). Download manually from Releases after verifying the hash.
</details>

### Reporting Bugs &amp; Diagnostics

1. Open **Setup → Diagnostics** and click **Export Diagnostics**.
2. Nitrous creates a redacted archive in `%LOCALAPPDATA%\Nitrous\diagnostics` and opens it in Explorer.
3. Attach `Nitrous-Diagnostics-*.zip` to your GitHub issue.

> [!NOTE]
> **Privacy first:** Nothing is uploaded automatically. Usernames, machine names, profile paths, SIDs, emails, and IP/MAC addresses are scrubbed before archiving, and hardware serials / UUIDs are never collected. Inspect `summary.txt` and `errors.txt` inside the ZIP before sharing.

<details>
<summary><b>File &amp; Registry Locations</b></summary>

| Location | Purpose |
| :--- | :--- |
| `%LOCALAPPDATA%\Nitrous\logs\nitrous.log` | Application logs (rotated at 1 MB, up to 3 archives; tagged by role &amp; PID) |
| `%LOCALAPPDATA%\Nitrous\diagnostics` | Exported redacted diagnostic ZIP bundles |
| `%LOCALAPPDATA%\Nitrous\acer-services-backup.json` | Snapshot of original Acer service start types and states |
| `HKCU\Software\Nitrous` | User settings, Scenes, and CPU power / boost baseline backups |

</details>

---

## Building From Source

Requires the **.NET SDK 10.0.400** or newer on Windows (pinned in [`global.json`](global.json)).

```powershell
# Restore & build Release
dotnet restore app/Nitrous.csproj
dotnet build app/Nitrous.csproj -c Release

# Publish a framework-dependent single-file executable
dotnet publish app/Nitrous.csproj `
  -c Release `
  -r win-x64 `
  --self-contained false `
  -p:PublishSingleFile=true `
  -p:DebugType=none `
  -p:DebugSymbols=false `
  -o dist
```

Visual Studio users can publish directly with [`app/Properties/PublishProfiles/win-x64.pubxml`](app/Properties/PublishProfiles/win-x64.pubxml).

<details>
<summary><b>Release Architecture &amp; Auto-Updater Verification</b></summary>

> [!WARNING]
> `Nitrous.exe` is **not code-signed**. Always download from official GitHub Releases and verify the SHA-256 checksum.

Before replacing the running binary during an auto-update, Nitrous enforces a strict verification pipeline:
1. Restricts update downloads to trusted HTTPS GitHub hosts.
2. Reads the release's `sha256:<hex>` asset digest, falling back to `Nitrous.exe.sha256` or `SHA256SUMS`.
3. Refuses automatic replacement if no verified digest is available.
4. Confirms the downloaded file is a valid PE image within plausible size bounds and passes SHA-256 verification before swapping (`Nitrous.exe.old`) and relaunching with `--updated`, rolling back automatically on failure.

</details>

---

## Licence

Nitrous is licensed under the [**MIT License**](LICENSE). Third-party components — including the unmodified **LGPL-3.0** NVIDIA API wrapper (`NvAPIWrapper.Net`), unmodified **LGPL-2.1-or-later** PawnIO modules (`IntelMSR`, `IntelMCHBAR`, `RyzenSMU`), `.NET` dependencies, and website fonts — are documented with full licence texts in [**THIRD-PARTY-NOTICES.md**](THIRD-PARTY-NOTICES.md).

---

<div align="center">
  <sub>Unofficial open-source utility. Not affiliated with or endorsed by Acer Inc. Use at your own risk.</sub>
</div>
