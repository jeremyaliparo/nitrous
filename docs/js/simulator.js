/* ==========================================================================
   Nitrous Interactive Simulator Engine (Performance-Optimized)
   - HiDPI single-canvas keyboard renderer (zero per-key DOM mutations)
   - Dirty-frame skipping (0% keyboard CPU when Static + Sync Off)
   - Zero per-frame getImageData() GPU readbacks (analytical 4-zone sampler)
   - 30 fps render cap (safe on 144/165/240 Hz displays) + visibility sleep
   - Multi-track Web Audio synth (pre-mute analyser + optional local mic)
   - Thermal + dGPU D3 sleep model, Silicon tuning, Scenes, HUD & OSD toasts
   ========================================================================== */

(() => {
  "use strict";

  const $ = (sel, root = document) => root.querySelector(sel);
  const $$ = (sel, root = document) => Array.from(root.querySelectorAll(sel));
  const TAU = Math.PI * 2;
  const FRAME_MS = 1000 / 30;   /* 30 fps cap — matches Nitrous KeyboardPreviewControl */
  const SCREEN_MS = 1000 / 24;  /* 24 fps ambient screen canvas */

  /* ------------------------------- Utilities ----------------------------- */

  const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);
  const clamp = (v, lo, hi) => (v < lo ? lo : v > hi ? hi : v);
  const lerp = (a, b, t) => a + (b - a) * t;

  function hexToRgb(hex) {
    const clean = String(hex || "#b388ff").replace("#", "");
    const v = parseInt(clean.length === 6 ? clean : "b388ff", 16);
    return [(v >> 16) & 255, (v >> 8) & 255, v & 255];
  }

  function rgbToHex([r, g, b]) {
    return (
      "#" +
      ((1 << 24) + (Math.round(clamp(r, 0, 255)) << 16) + (Math.round(clamp(g, 0, 255)) << 8) + Math.round(clamp(b, 0, 255)))
        .toString(16)
        .slice(1)
    );
  }

  function rgbToHsl([r, g, b]) {
    r /= 255; g /= 255; b /= 255;
    const max = Math.max(r, g, b);
    const min = Math.min(r, g, b);
    const l = (max + min) / 2;
    if (max === min) return [0, 0, l];
    const d = max - min;
    const s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
    let h;
    if (max === r) h = ((g - b) / d + (g < b ? 6 : 0)) / 6;
    else if (max === g) h = ((b - r) / d + 2) / 6;
    else h = ((r - g) / d + 4) / 6;
    return [h, s, l];
  }

  function hslToRgb([h, s, l]) {
    if (s === 0) {
      const v = Math.round(l * 255);
      return [v, v, v];
    }
    const hue = (p, q, t) => {
      if (t < 0) t += 1;
      if (t > 1) t -= 1;
      if (t < 1 / 6) return p + (q - p) * 6 * t;
      if (t < 1 / 2) return q;
      if (t < 2 / 3) return p + (q - p) * (2 / 3 - t) * 6;
      return p;
    };
    const q = l < 0.5 ? l * (1 + s) : l + s - l * s;
    const p = 2 * l - q;
    return [
      Math.round(hue(p, q, h + 1 / 3) * 255),
      Math.round(hue(p, q, h) * 255),
      Math.round(hue(p, q, h - 1 / 3) * 255),
    ];
  }

  function shiftHue(rgb, deg) {
    const [h, s, l] = rgbToHsl(rgb);
    return hslToRgb([(((h + deg / 360) % 1) + 1) % 1, Math.max(s, 0.72), clamp(l, 0.48, 0.65)]);
  }

  function mixRgb(a, b, t) {
    return [
      (a[0] + (b[0] - a[0]) * t) | 0,
      (a[1] + (b[1] - a[1]) * t) | 0,
      (a[2] + (b[2] - a[2]) * t) | 0,
    ];
  }

  function saturateRgb(rgb, amount) {
    if (amount === 100) return [rgb[0] | 0, rgb[1] | 0, rgb[2] | 0];
    const [h, s, l] = rgbToHsl(rgb);
    return hslToRgb([h, clamp(s * (amount / 100), 0, 1), l]);
  }

  const rgbStr = ([r, g, b]) => `${r | 0} ${g | 0} ${b | 0}`;
  const fmtRpm = (val) => Math.round(val).toLocaleString("en-US").replace(/,/g, " ");

  /* -------------------------------- Constants ---------------------------- */

  const PALETTE = [
    "#b388ff", "#7c3aed", "#4f8dff", "#00e5ff",
    "#10b981", "#ff9f0a", "#e01e37", "#ff5c8a",
  ];

  const ACCENTS = [
    { name: "Violet", accent: "#b388ff", deep: "#7c3aed", soft: "#d4bcff", rgb: "179 136 255" },
    { name: "Cyan", accent: "#00e5ff", deep: "#0284c7", soft: "#80f2ff", rgb: "0 229 255" },
    { name: "Crimson", accent: "#ef2b3f", deep: "#b91c1c", soft: "#ff8c98", rgb: "239 43 63" },
    { name: "Amber", accent: "#ff9f0a", deep: "#d97706", soft: "#fcd34d", rgb: "255 159 10" },
    { name: "Emerald", accent: "#10b981", deep: "#059669", soft: "#6ee7b7", rgb: "16 185 129" },
  ];

  const MODES = [
    { id: "eco", name: "Eco", short: "ECO", color: "#4caf50", heat: 0.48, tgp: 0, cpuCap: 28, floor: 0, curveStart: 58, batteryOnly: true, whisper: true },
    { id: "quiet", name: "Quiet", short: "QUIET", color: "#ffffff", heat: 0.62, tgp: 80, cpuCap: 38, floor: 650, curveStart: 54, whisper: true },
    { id: "balanced", name: "Balanced", short: "BAL", color: "#ff9f0a", heat: 0.78, tgp: 85, cpuCap: 48, floor: 850, curveStart: 48, whisper: false },
    { id: "performance", name: "Performance", short: "PERF", color: "#e01e37", heat: 0.92, tgp: 100, cpuCap: 54, floor: 1100, curveStart: 44, whisper: false },
    { id: "turbo", name: "Turbo", short: "TURBO", color: "#b388ff", heat: 1.0, tgp: 115, cpuCap: 65, floor: 1500, curveStart: 40, acOnly: true, whisper: false },
  ];

  const WORKLOADS = {
    idle: { cpu: 0.05, gpu: 0.0, baseFps: 0 },
    office: { cpu: 0.28, gpu: 0.06, baseFps: 0 },
    gaming: { cpu: 0.58, gpu: 0.86, baseFps: 132 },
    stress: { cpu: 1.0, gpu: 0.98, baseFps: 104 },
  };

  const SCREEN_SCENE_NAMES = [
    "Neon Sky",
    "Sunset Drive",
    "Aurora Drift",
    "Cyber Arena",
    "Interactive Spotlight",
    "Custom Image",
  ];

  const LOGO_SUPPORTED_EFFECTS = new Set(["Static", "Breathing", "Neon"]);
  const PALETTE_CYCLE_EFFECTS = new Set(["Neon", "Disco"]);
  const EFFECTS = new Set(["Static", "Breathing", "Neon", "Wave", "Ripple", "Zoom", "Snake", "Disco"]);

  /* -------------------------------- State -------------------------------- */

  const defaultScenes = () => [
    { id: "quiet-occasion", name: "Quiet occasion", desc: "Quiet profile for light work", mode: 1, fanMode: "auto", coolBoost: false, refresh: 60, cpuBoost: "Efficient" },
    { id: "daily-occasion", name: "Daily occasion", desc: "Balanced profile for everyday tasks", mode: 2, fanMode: "auto", coolBoost: false, refresh: 165, cpuBoost: "Aggressive" },
    { id: "gaming-occasion", name: "Gaming occasion", desc: "Performance profile for gaming", mode: 3, fanMode: "max", coolBoost: true, refresh: 165, cpuBoost: "Aggressive", workload: "gaming" },
    { id: "neon-showpiece", name: "Turbo + Screen Sync", desc: "Full 115 W headroom with live screen-sampled 4-zone RGB", mode: 4, fanMode: "auto", coolBoost: true, refresh: 165, cpuBoost: "Aggressive", syncSource: "screen", workload: "gaming" },
  ];

  const state = {
    renderMode: "3d",
    view: "deck",
    ambient: "studio",
    activeTab: "light",
    activePreset: null,
    acPower: true,
    hudVisible: true,
    hudDesign: "nitro",
    osdEnabled: true,
    accentIndex: 0,
    screenPaused: false,

    lighting: "global",
    device: "keyboard",
    areaStyle: "Static",
    areaDir: "right",
    selectedZone: -1,
    global: { effect: "Static", color: "#b388ff", brightness: 100, speed: 3 },
    logo: { effect: "Static", color: "#b388ff", brightness: 100, speed: 3 },
    lastGlobalLogo: { effect: "Static", color: "#b388ff", brightness: 100, speed: 3 },
    zones: ["#b388ff", "#4f8dff", "#00e5ff", "#ff5c8a"],
    areaEffect: "Breathing",
    areaSpeed: 4,
    areaBrightness: 100,

    syncSource: "off",
    saturation: 100,
    pulse: false,
    floor: 0,
    soundMode: "Spectrum",
    sensitivity: 4,
    follow: "both",
    blinkOnMode: true,
    track: "synthwave",
    muted: false,

    scene: 0,
    mode: 3,
    workload: "office",
    fanMode: "auto",
    coolBoost: false,
    refresh: 165,
    trueHarmony: "Music",
    cpuFan: 45,
    gpuFan: 45,

    manageCpu: true,
    cpuPpt: 54,
    cpuBoost: "Aggressive",
    gpuOwn: false,
    gpuCoreOffset: 0,
    gpuMemOffset: 0,
    gpuThermCap: 87,

    winLock: false,
    touchpadEnabled: true,
    battLimit: true,
    backlightTimeout: 0,

    scenes: defaultScenes(),
    activeSceneId: null,
  };

  const thermal = {
    cpu: 48,
    gpu: 41,
    cpuRpm: 1200,
    gpuRpm: 1100,
    cpuWatts: 18,
    gpuWatts: 0,
    cpuClock: 3.85,
    gpuCoreMhz: 0,
    gpuMemMhz: 0,
    dgpuAwake: false,
    fps: 0,
    clock: 0,
    chartClock: 0,
    historyCpu: Array(60).fill(48),
    historyGpu: Array(60).fill(null),
    shown: {},
  };

  /* Cached DOM references (populated once in init — zero queries in frame loop) */
  const DOM = {};

  function cacheDom() {
    DOM.deckGlow = $("#deckGlow");
    DOM.screenSpill = $("#screenSpill");
    DOM.screenBars = $$("#screenBars i");
    DOM.kbZoneGuides = $$("#kbZoneGuides button");
    DOM.lidPreview = $("#lidPreview");
    DOM.rearLidEmblem = $("#rearLidEmblem");
    DOM.rearLidHalo = $("#rearLidHalo");
    DOM.vibeSteps = $$("#vibeSteps i");
    DOM.meterBars = [0, 1, 2, 3].map((i) => $(`#mBand${i}`));
    DOM.dashCpuBar = $("#dashCpuBar");
    DOM.dashGpuBar = $("#dashGpuBar");
    DOM.hudCpuBar = $("#hudCpuBar");
    DOM.hudGpuBar = $("#hudGpuBar");
    DOM.stageDgpuChip = $("#stageDgpuChip");
    DOM.thermalChart = $("#thermalChart");
    DOM.thermalCtx = DOM.thermalChart ? DOM.thermalChart.getContext("2d") : null;
  }

  /* ---------------------- HiDPI Canvas Keyboard Engine ------------------- */

  const ACCENT_CAPS = new Set(["W", "A", "S", "D", "↑", "↓", "←", "→"]);
  const ROWS = [
    [
      ["Esc", 1.1, "Escape"], ["F1", 1, "F1"], ["F2", 1, "F2"], ["F3", 1, "F3"], ["F4", 1, "F4"],
      ["F5", 1, "F5"], ["F6", 1, "F6"], ["F7", 1, "F7"], ["F8", 1, "F8"], ["F9", 1, "F9"],
      ["F10", 1, "F10"], ["F11", 1, "F11"], ["F12", 1, "F12"], ["Prt", 0.9, "PrintScreen"], ["Del", 1.0, "Delete"],
      [null, 0.35],
      ["Home", 1, "Home"], ["PgU", 1, "PageUp"], ["PgD", 1, "PageDown"], ["N", 1, "NitroKey"],
    ],
    [
      ["`", 1, "Backquote"], ["1", 1, "Digit1"], ["2", 1, "Digit2"], ["3", 1, "Digit3"], ["4", 1, "Digit4"],
      ["5", 1, "Digit5"], ["6", 1, "Digit6"], ["7", 1, "Digit7"], ["8", 1, "Digit8"], ["9", 1, "Digit9"],
      ["0", 1, "Digit0"], ["-", 1, "Minus"], ["=", 1, "Equal"], ["Bksp", 2, "Backspace"],
      [null, 0.35],
      ["Num", 1, "NumLock"], ["/", 1, "NumpadDivide"], ["*", 1, "NumpadMultiply"], ["-", 1, "NumpadSubtract"],
    ],
    [
      ["Tab", 1.5, "Tab"], ["Q", 1, "KeyQ"], ["W", 1, "KeyW"], ["E", 1, "KeyE"], ["R", 1, "KeyR"],
      ["T", 1, "KeyT"], ["Y", 1, "KeyY"], ["U", 1, "KeyU"], ["I", 1, "KeyI"], ["O", 1, "KeyO"],
      ["P", 1, "KeyP"], ["[", 1, "BracketLeft"], ["]", 1, "BracketRight"], ["\\", 1.5, "Backslash"],
      [null, 0.35],
      ["7", 1, "Numpad7"], ["8", 1, "Numpad8"], ["9", 1, "Numpad9"], ["+", 1, "NumpadAdd"],
    ],
    [
      ["Caps", 1.75, "CapsLock"], ["A", 1, "KeyA"], ["S", 1, "KeyS"], ["D", 1, "KeyD"], ["F", 1, "KeyF"],
      ["G", 1, "KeyG"], ["H", 1, "KeyH"], ["J", 1, "KeyJ"], ["K", 1, "KeyK"], ["L", 1, "KeyL"],
      [";", 1, "Semicolon"], ["'", 1, "Quote"], ["Enter", 2.25, "Enter"],
      [null, 0.35],
      ["4", 1, "Numpad4"], ["5", 1, "Numpad5"], ["6", 1, "Numpad6"], ["+", 1, "NumpadAdd2"],
    ],
    [
      ["Shift", 2.25, "ShiftLeft"], ["Z", 1, "KeyZ"], ["X", 1, "KeyX"], ["C", 1, "KeyC"], ["V", 1, "KeyV"],
      ["B", 1, "KeyB"], ["N", 1, "KeyN"], ["M", 1, "KeyM"], [",", 1, "Comma"], [".", 1, "Period"],
      ["/", 1, "Slash"], ["Shift", 1.75, "ShiftRight"], ["↑", 1, "ArrowUp"],
      [null, 0.35],
      ["1", 1, "Numpad1"], ["2", 1, "Numpad2"], ["3", 1, "Numpad3"], ["Ent", 1, "NumpadEnter"],
    ],
    [
      ["Ctrl", 1.25, "ControlLeft"], ["Fn", 1, "Fn"], ["Win", 1, "MetaLeft"], ["Alt", 1.25, "AltLeft"],
      ["Space", 5.5, "Space"], ["Alt", 1, "AltRight"], ["Ctrl", 1, "ControlRight"],
      ["←", 1, "ArrowLeft"], ["↓", 1, "ArrowDown"], ["→", 1, "ArrowRight"],
      [null, 0.35],
      ["0", 2, "Numpad0"], [".", 1, "NumpadDecimal"], ["Ent", 1, "NumpadEnter2"],
    ],
  ];

  let flash = { until: 0, rgb: [224, 30, 55] };
  let keyRipples = [];
  let kbDirty = true;
  let screenDirty = true;
  let logoDirty = true;

  /* Monotonic texture/lighting revisions consumed by simulator-3d.js */
  const revs = { screen: 0, kb: 0, lid: 0 };
  const liveLogo = { rgb: [179, 136, 255], alpha: 1 };
  let liveZoneRgb = [[179, 136, 255, 1], [179, 136, 255, 1], [179, 136, 255, 1], [179, 136, 255, 1]];
  let api3d = null;
  let simReady = false;
  const readyCallbacks = [];

  function markKbDirty() { kbDirty = true; }
  function markAllDirty() { kbDirty = true; screenDirty = true; logoDirty = true; }

  function rrect(ctx, x, y, w, h, r) {
    ctx.beginPath();
    ctx.moveTo(x + r, y);
    ctx.lineTo(x + w - r, y);
    ctx.quadraticCurveTo(x + w, y, x + w, y + r);
    ctx.lineTo(x + w, y + h - r);
    ctx.quadraticCurveTo(x + w, y + h, x + w - r, y + h);
    ctx.lineTo(x + r, y + h);
    ctx.quadraticCurveTo(x, y + h, x, y + h - r);
    ctx.lineTo(x, y + r);
    ctx.quadraticCurveTo(x, y, x + r, y);
    ctx.closePath();
  }

  const Keyboard = {
    canvas: null,
    ctx: null,
    glowCanvas: null,
    glowCtx: null,
    w: 774,
    h: 248,
    dpr: 1,
    keys: [],
    byCode: new Map(),
    hovered: null,
    pressedKey: null,

    init() {
      this.canvas = $("#keyboardCanvas");
      if (!this.canvas) return;
      this.ctx = this.canvas.getContext("2d", { alpha: true });

      /* Tiny 40x14 offscreen diffuser map for silky GPU-filtered per-key 3D underglow */
      this.glowCanvas = document.createElement("canvas");
      this.glowCanvas.width = 40;
      this.glowCanvas.height = 14;
      this.glowCtx = this.glowCanvas.getContext("2d", { alpha: false });

      this.resize();

      if ("ResizeObserver" in window) {
        const ro = new ResizeObserver(() => this.resize());
        ro.observe(this.canvas);
      } else {
        window.addEventListener("resize", () => this.resize());
      }

      const hitTest = (ev) => {
        const rect = this.canvas.getBoundingClientRect();
        if (!rect.width || !rect.height) return null;
        const px = ((ev.clientX - rect.left) / rect.width) * this.w;
        const py = ((ev.clientY - rect.top) / rect.height) * this.h;
        for (let i = 0; i < this.keys.length; i++) {
          const k = this.keys[i];
          if (px >= k.x && px <= k.x + k.w && py >= k.y && py <= k.y + k.h) return k;
        }
        return null;
      };

      this.canvas.addEventListener("pointermove", (ev) => {
        const k = hitTest(ev);
        if (k !== this.hovered) {
          this.hovered = k;
          this.canvas.style.cursor = k ? "pointer" : "default";
          markKbDirty();
        }
      });

      this.canvas.addEventListener("pointerleave", () => {
        if (this.hovered || this.pressedKey) {
          if (this.pressedKey) this.pressedKey.pressed = false;
          this.hovered = null;
          this.pressedKey = null;
          markKbDirty();
        }
      });

      this.canvas.addEventListener("pointerdown", (ev) => {
        const k = hitTest(ev);
        if (!k) return;
        this.pressedKey = k;
        this.triggerPress(k);
        if (k.code === "NitroKey") {
          switchTab("dash");
          showOsd("NITROUS DASHBOARD", "NITRO KEY", MODES[state.mode].color);
          return;
        }
        if (k.code === "MetaLeft" && state.winLock) {
          showOsd("WINDOWS KEY", "LOCKED BY FIRMWARE", "#ef2b3f");
          return;
        }
        if (state.activeTab === "light" && state.lighting === "area" && state.device === "keyboard" && state.areaStyle === "Static" && state.syncSource !== "screen") {
          selectZone(k.zone, true);
        }
      });

      this.canvas.addEventListener("pointerup", () => {
        if (this.pressedKey) {
          this.pressedKey.pressed = false;
          this.pressedKey = null;
          markKbDirty();
        }
      });
    },

    resize() {
      if (!this.canvas) return;
      const rect = this.canvas.getBoundingClientRect();
      const offscreen = rect.width < 10;
      const cssW = offscreen ? 774 : Math.max(320, Math.round(rect.width));
      const cssH = Math.max(104, Math.round(cssW * (6.22 / 19.35)));
      const dpr = offscreen ? 1.5 : Math.min(window.devicePixelRatio || 1, 2);

      if (this.w === cssW && this.h === cssH && this.dpr === dpr && this.keys.length) return;
      this.w = cssW;
      this.h = cssH;
      this.dpr = dpr;
      this.canvas.width = Math.round(cssW * dpr);
      this.canvas.height = Math.round(cssH * dpr);
      this.ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
      this.layout();
      markKbDirty();
    },

    layout() {
      this.keys = [];
      this.byCode.clear();
      const pad = 4;
      const gap = Math.max(2, this.w * 0.0046);
      const innerW = this.w - pad * 2;
      const innerH = this.h - pad * 2;

      const rowWeights = [0.74, 1, 1, 1, 1, 1];
      const totalRowW = rowWeights.reduce((a, b) => a + b, 0);
      const availH = innerH - gap * (ROWS.length - 1);

      let y = pad;
      ROWS.forEach((row, rIdx) => {
        const rh = (rowWeights[rIdx] / totalRowW) * availH;
        const keyCount = row.length;
        const totalUnits = row.reduce((sum, [, w]) => sum + w, 0);
        const availW = innerW - gap * (keyCount - 1);
        let x = pad;
        let unitCursor = 0;

        row.forEach(([label, u, code]) => {
          const kw = (u / totalUnits) * availW;
          if (label !== null) {
            const nx = (unitCursor + u * 0.5) / totalUnits;
            const ny = rIdx / (ROWS.length - 1);
            const zone = Math.min(3, (nx * 4) | 0);
            const k = {
              x, y, w: kw, h: rh,
              cx: x + kw * 0.5, cy: y + rh * 0.5,
              nx, ny, zone,
              label: label === "Space" ? "" : label,
              code: code || "",
              accent: ACCENT_CAPS.has(label),
              nitro: code === "NitroKey",
              fnRow: rIdx === 0,
              pressed: false,
            };
            this.keys.push(k);
            if (code) this.byCode.set(code, k);
          }
          x += kw + gap;
          unitCursor += u;
        });
        y += rh + gap;
      });
    },

    triggerPress(k) {
      k.pressed = true;
      keyRipples.push({ x: k.nx, y: k.ny, born: performance.now() });
      if (keyRipples.length > 6) keyRipples.shift();
      markKbDirty();
    },

    draw(t, now, cfg, flashLeft) {
      const ctx = this.ctx;
      if (!ctx || !this.keys.length) return { average: 0, zoneRgb: null };

      const w = this.w;
      const h = this.h;
      const cap = cfg.cap / 100;
      const animated = cfg.effect !== "Static";
      const stepped = state.syncSource === "sound" && state.soundMode === "Vibe";
      const audioLive = Audio.playing || Audio.micActive;
      const audioGlobal = state.syncSource === "sound" ? audioBrightness() : 1;
      const darkBoost = state.ambient === "dark" ? 1.18 : 1.0;

      const zSum = [
        [0, 0, 0, 0, 0],
        [0, 0, 0, 0, 0],
        [0, 0, 0, 0, 0],
        [0, 0, 0, 0, 0],
      ];
      let totalAlpha = 0;
      const nKeys = this.keys.length;
      const kColors = new Array(nKeys);

      for (let i = 0; i < nKeys; i++) {
        const k = this.keys[i];
        let colour = cfg.colours[k.zone];
        let alpha;

        const audio = audioAlpha(k.zone);
        if (audio !== null && !stepped && !(state.syncSource === "sound" && animated)) {
          alpha = audio;
        } else {
          const eased = effectAt(cfg.effect, k.nx, k.ny, t, cfg.speed, colour, cfg.dir);
          colour = eased.rgb;
          alpha = eased.a;
          if (stepped) alpha *= audioLive ? vibe.step / 4 : 0.14;
          else if (state.syncSource === "sound" && animated) alpha *= audioGlobal;
        }

        alpha *= cap;

        for (let r = 0; r < keyRipples.length; r++) {
          const rip = keyRipples[r];
          const age = (now - rip.born) / 420;
          const d = Math.hypot(k.nx - rip.x, (k.ny - rip.y) * 0.45);
          const wave = Math.max(0, 1 - Math.abs(d - age * 0.28) * 14) * (1 - age);
          if (wave > 0.04) {
            colour = mixRgb(colour, [255, 255, 255], wave * 0.55);
            alpha = Math.min(1, alpha + wave * 0.45);
          }
        }

        if (flashLeft > 0) {
          const pulse = Math.sin(flashLeft * Math.PI * 3) * 0.5 + 0.5;
          const f = flashLeft * (0.45 + 0.55 * pulse);
          colour = mixRgb(colour, flash.rgb, f * 0.9);
          alpha = Math.max(alpha, flashLeft * 0.95);
        }

        kColors[i] = [colour[0], colour[1], colour[2], alpha];
        totalAlpha += alpha;

        const z = zSum[k.zone];
        z[0] += colour[0]; z[1] += colour[1]; z[2] += colour[2]; z[3] += alpha; z[4] += 1;
      }

      const zoneRgb = [];
      for (let i = 0; i < 4; i++) {
        const z = zSum[i];
        const zr = z[4] ? (z[0] / z[4]) | 0 : 179;
        const zg = z[4] ? (z[1] / z[4]) | 0 : 136;
        const zb = z[4] ? (z[2] / z[4]) | 0 : 255;
        const za = z[4] ? clamp01((z[3] / z[4]) * darkBoost) : 0;
        zoneRgb.push([zr, zg, zb, za]);
      }

      const radius = Math.max(2.5, Math.min(4.2, w * 0.005));
      const baseFontPx = Math.max(6.5, Math.min(10.5, w * 0.0122));
      const fnFontPx = Math.max(5.5, baseFontPx * 0.82);
      const fontRegular = `600 ${baseFontPx.toFixed(1)}px "JetBrains Mono", ui-monospace, monospace`;
      const fontBold = `700 ${baseFontPx.toFixed(1)}px "JetBrains Mono", ui-monospace, monospace`;
      const fontSmall = `600 ${(baseFontPx * 0.76).toFixed(1)}px "JetBrains Mono", ui-monospace, monospace`;
      const fontFn = `600 ${fnFontPx.toFixed(1)}px "JetBrains Mono", ui-monospace, monospace`;
      const fontFnBold = `700 ${fnFontPx.toFixed(1)}px "JetBrains Mono", ui-monospace, monospace`;
      let activeFont = "";

      ctx.textAlign = "center";
      ctx.textBaseline = "middle";

      /* 3D mode: paint tiny per-key RGB diffuser + transparent laser-etched legend overlay (no sticker boxes!) */
      if (state.renderMode === "3d") {
        if (this.glowCtx) {
          const gw = 40;
          const gh = 14;
          const gctx = this.glowCtx;
          gctx.fillStyle = "#05060b";
          gctx.fillRect(0, 0, gw, gh);
          for (let i = 0; i < nKeys; i++) {
            const k = this.keys[i];
            const [r, g, b, rawA] = kColors[i];
            const a = clamp01(rawA * darkBoost);
            if (a < 0.02) continue;
            const isWinLocked = state.winLock && k.code === "MetaLeft";
            if (isWinLocked) continue;
            const intensity = 0.22 + a * 0.78;
            const gx = (k.x / w) * gw;
            const gy = (k.y / h) * gh;
            const gkw = Math.max(1.2, (k.w / w) * gw * 1.15);
            const gkh = Math.max(1.2, (k.h / h) * gh * 1.25);
            gctx.fillStyle = `rgb(${(r * intensity) | 0},${(g * intensity) | 0},${(b * intensity) | 0})`;
            gctx.fillRect(gx - 0.15, gy - 0.15, gkw, gkh);
          }
        }

        ctx.clearRect(0, 0, w, h);

        for (let i = 0; i < nKeys; i++) {
          const k = this.keys[i];
          const [r, g, b, rawA] = kColors[i];
          const a = clamp01(rawA * darkBoost);
          const isWinLocked = state.winLock && k.code === "MetaLeft";
          const isSelZone = state.selectedZone === k.zone;

          const padX = Math.min(4, k.w * 0.14);
          const padY = Math.min(3.5, k.h * 0.14);
          const ix = k.x + padX;
          const iy = k.y + padY;
          const iw = k.w - padX * 2;
          const ih = k.h - padY * 2;

          /* Thin crisp laser-etched inner rim for Nitro, WASD/Arrows, selected zone, or Win Lock */
          if (isWinLocked) {
            ctx.strokeStyle = "rgba(255, 76, 98, 0.92)";
            ctx.lineWidth = 1.6;
            rrect(ctx, ix, iy, iw, ih, Math.max(2, radius - 0.5));
            ctx.stroke();
            ctx.beginPath();
            ctx.moveTo(ix + 3, iy + 3);
            ctx.lineTo(ix + iw - 3, iy + ih - 3);
            ctx.stroke();
          } else if (isSelZone) {
            ctx.strokeStyle = "rgba(255, 255, 255, 0.78)";
            ctx.lineWidth = 1.6;
            rrect(ctx, ix, iy, iw, ih, Math.max(2, radius - 0.5));
            ctx.stroke();
          } else if (k.nitro) {
            ctx.strokeStyle = `rgba(110, 240, 255, ${(0.5 + a * 0.5).toFixed(2)})`;
            ctx.lineWidth = 1.6;
            rrect(ctx, ix, iy, iw, ih, Math.max(2, radius - 0.5));
            ctx.stroke();
          } else if (k.accent) {
            const ar = Math.min(255, (r + 55 * a) | 0);
            const ag = Math.min(255, (g + 55 * a) | 0);
            const ab = Math.min(255, (b + 55 * a) | 0);
            ctx.strokeStyle = `rgba(${ar},${ag},${ab},${(0.4 + a * 0.6).toFixed(2)})`;
            ctx.lineWidth = 1.6;
            rrect(ctx, ix, iy, iw, ih, Math.max(2, radius - 0.5));
            ctx.stroke();
          }

          /* High-contrast glowing backlit legend */
          if (k.label) {
            const wantFont = k.fnRow
              ? (k.nitro ? fontFnBold : fontFn)
              : (k.label.length > 3 ? fontSmall : (k.accent ? fontBold : fontRegular));
            if (wantFont !== activeFont) {
              ctx.font = wantFont;
              activeFont = wantFont;
            }
            if (isWinLocked) {
              ctx.fillStyle = "rgba(255, 132, 148, 0.9)";
            } else if (k.nitro) {
              ctx.fillStyle = `rgba(165, 248, 255, ${(0.62 + a * 0.38).toFixed(2)})`;
            } else {
              /* Off = crisp frosted silver (#8d97b2); On = vivid RGB core lifted toward white */
              const lr = Math.min(255, (142 + (r - 142) * a + a * 76) | 0);
              const lg = Math.min(255, (151 + (g - 151) * a + a * 76) | 0);
              const lb = Math.min(255, (178 + (b - 178) * a + a * 76) | 0);
              ctx.fillStyle = `rgba(${lr},${lg},${lb},${(0.55 + a * 0.45).toFixed(2)})`;
            }
            ctx.fillText(k.label, k.x + k.w * 0.5, k.y + k.h * 0.52);
          }
        }

        return { average: nKeys ? totalAlpha / nKeys : 0, zoneRgb };
      }

      /* 2D mode: Clear keybed + 4 soft radial zone underglow plates */
      ctx.fillStyle = "#07080d";
      ctx.fillRect(0, 0, w, h);

      const zoneW = w / 4;
      for (let i = 0; i < 4; i++) {
        const [zr, zg, zb, za] = zoneRgb[i];
        if (za > 0.02) {
          const gx = (i + 0.5) * zoneW;
          const gy = h * 0.5;
          const rad = Math.max(zoneW * 0.85, h * 0.72);
          const rg = ctx.createRadialGradient(gx, gy, 2, gx, gy, rad);
          rg.addColorStop(0, `rgba(${zr},${zg},${zb},${(za * 0.55).toFixed(3)})`);
          rg.addColorStop(0.55, `rgba(${zr},${zg},${zb},${(za * 0.22).toFixed(3)})`);
          rg.addColorStop(1, "rgba(7,8,13,0)");
          ctx.fillStyle = rg;
          ctx.fillRect(Math.max(0, gx - rad), 0, rad * 2, h);
        }
      }

      for (let i = 0; i < nKeys; i++) {
        const k = this.keys[i];
        const [r, g, b, rawA] = kColors[i];
        const a = clamp01(rawA * darkBoost);
        const isWinLocked = state.winLock && k.code === "MetaLeft";
        const isSelZone = state.selectedZone === k.zone;
        const isHov = k === this.hovered;
        const shrink = k.pressed ? 1.1 : 0;

        const kx = k.x + shrink * 0.5;
        const ky = k.y + shrink;
        const kw = k.w - shrink;
        const kh = k.h - shrink;

        if (a > 0.05 && !isWinLocked) {
          ctx.fillStyle = `rgba(${r},${g},${b},${(a * (k.accent ? 0.44 : 0.28)).toFixed(3)})`;
          rrect(ctx, kx - 1.2, ky - 0.8, kw + 2.4, kh + 2.2, radius + 1);
          ctx.fill();
        }

        const tint = isWinLocked ? 0 : a * 0.13;
        const br = (20 + r * tint + (isHov ? 10 : 0) + (k.pressed ? 14 : 0)) | 0;
        const bg = (22 + g * tint + (isHov ? 10 : 0) + (k.pressed ? 14 : 0)) | 0;
        const bb = (32 + b * tint + (isHov ? 12 : 0) + (k.pressed ? 16 : 0)) | 0;
        ctx.fillStyle = `rgb(${br},${bg},${bb})`;
        rrect(ctx, kx, ky, kw, kh, radius);
        ctx.fill();

        ctx.fillStyle = "rgba(255,255,255,0.065)";
        ctx.fillRect(kx + 2, ky + 0.8, kw - 4, 1);

        if (isWinLocked) {
          ctx.strokeStyle = "rgba(239, 43, 63, 0.72)";
          ctx.lineWidth = 1;
        } else if (isSelZone) {
          ctx.strokeStyle = "rgba(255, 255, 255, 0.72)";
          ctx.lineWidth = 1.2;
        } else if (k.nitro) {
          ctx.strokeStyle = `rgba(0, 229, 255, ${(0.35 + a * 0.6).toFixed(2)})`;
          ctx.lineWidth = 1.1;
        } else if (k.accent) {
          ctx.strokeStyle = `rgba(${r},${g},${b},${(0.28 + a * 0.72).toFixed(2)})`;
          ctx.lineWidth = 1.3;
        } else {
          ctx.strokeStyle = `rgba(${r},${g},${b},${(0.1 + a * 0.56).toFixed(2)})`;
          ctx.lineWidth = 0.9;
        }
        ctx.stroke();

        if (isWinLocked) {
          ctx.beginPath();
          ctx.moveTo(kx + 4, ky + 4);
          ctx.lineTo(kx + kw - 4, ky + kh - 4);
          ctx.strokeStyle = "rgba(239, 43, 63, 0.85)";
          ctx.lineWidth = 1.4;
          ctx.stroke();
        }

        if (k.label) {
          const wantFont = k.fnRow
            ? (k.nitro ? fontFnBold : fontFn)
            : (k.label.length > 3 ? fontSmall : (k.accent ? fontBold : fontRegular));
          if (wantFont !== activeFont) {
            ctx.font = wantFont;
            activeFont = wantFont;
          }
          if (isWinLocked) {
            ctx.fillStyle = "rgba(255, 138, 150, 0.72)";
          } else if (k.nitro) {
            ctx.fillStyle = `rgba(128, 242, 255, ${(0.45 + a * 0.55).toFixed(2)})`;
          } else {
            const lr = (118 + (r - 118) * a + a * 38) | 0;
            const lg = (126 + (g - 126) * a + a * 38) | 0;
            const lb = (148 + (b - 148) * a + a * 38) | 0;
            ctx.fillStyle = `rgba(${Math.min(255, lr)},${Math.min(255, lg)},${Math.min(255, lb)},${(0.42 + a * 0.58).toFixed(2)})`;
          }
          ctx.fillText(k.label, kx + kw * 0.5, ky + kh * 0.53);
        }
      }

      return { average: nKeys ? totalAlpha / nKeys : 0, zoneRgb };
    },
  };

  /* -------------------- Analytical Zero-Readback Screen ------------------ */

  const Screen = {
    canvas: null,
    ctx: null,
    w: 360,
    h: 225,
    pointer: { x: 0.5, y: 0.5, active: false, hue: 268 },
    customImg: null,
    customImgZones: [[139, 92, 246], [181, 69, 232], [79, 141, 255], [34, 211, 238]],
    rawZones: [[139, 92, 246], [181, 69, 232], [79, 141, 255], [34, 211, 238]],
    smoothZones: [[139, 92, 246], [181, 69, 232], [79, 141, 255], [34, 211, 238]],
    lastDraw: 0,

    init() {
      this.canvas = $("#screenCanvas");
      if (!this.canvas) return;
      this.canvas.width = this.w;
      this.canvas.height = this.h;
      this.ctx = this.canvas.getContext("2d", { alpha: false });

      const screenEl = $("#laptopScreen");
      if (!screenEl) return;

      const updatePointer = (ev) => {
        const rect = this.canvas.getBoundingClientRect();
        this.pointer.x = clamp01((ev.clientX - rect.left) / rect.width);
        this.pointer.y = clamp01((ev.clientY - rect.top) / rect.height);
        this.pointer.active = true;
        screenDirty = true;
      };

      screenEl.addEventListener("pointermove", (ev) => {
        if (state.scene === 4 || ev.buttons > 0) updatePointer(ev);
      });
      screenEl.addEventListener("pointerdown", (ev) => {
        if (ev.target.closest(".screen-overlay-bottom")) return;
        if (state.scene !== 4 && state.scene !== 5) setScene(4);
        updatePointer(ev);
        this.pointer.hue = (this.pointer.hue + 48) % 360;
      });
      screenEl.addEventListener("pointerleave", () => {
        this.pointer.active = false;
      });

      screenEl.addEventListener("dragover", (ev) => ev.preventDefault());
      screenEl.addEventListener("drop", (ev) => {
        ev.preventDefault();
        const file = ev.dataTransfer?.files?.[0];
        if (file && file.type.startsWith("image/")) this.loadFile(file);
      });

      const fileInput = $("#screenImageInput");
      if (fileInput) {
        fileInput.addEventListener("change", () => {
          const file = fileInput.files?.[0];
          if (file) this.loadFile(file);
          fileInput.value = "";
        });
      }
    },

    /* Sample uploaded image ONCE on a tiny 16x10 offscreen canvas — zero per-frame readback */
    loadFile(file) {
      const url = URL.createObjectURL(file);
      const img = new Image();
      img.onload = () => {
        this.customImg = img;
        const off = document.createElement("canvas");
        off.width = 16;
        off.height = 10;
        const octx = off.getContext("2d");
        octx.drawImage(img, 0, 0, 16, 10);
        const data = octx.getImageData(0, 0, 16, 10).data;
        for (let z = 0; z < 4; z++) {
          let rSum = 0, gSum = 0, bSum = 0, wSum = 0;
          for (let y = 1; y < 9; y++) {
            for (let x = z * 4; x < (z + 1) * 4; x++) {
              const i = (y * 16 + x) * 4;
              const r = data[i], g = data[i + 1], b = data[i + 2];
              const max = Math.max(r, g, b), min = Math.min(r, g, b);
              const wt = 0.25 + ((max - min) / 255) * 1.8 + (max / 255) * 0.6;
              rSum += r * wt; gSum += g * wt; bSum += b * wt; wSum += wt;
            }
          }
          this.customImgZones[z] = wSum > 0
            ? [clamp((rSum / wSum) * 1.15, 0, 255), clamp((gSum / wSum) * 1.15, 0, 255), clamp((bSum / wSum) * 1.15, 0, 255)]
            : [179, 136, 255];
        }
        URL.revokeObjectURL(url);
        setScene(5);
        if (state.syncSource !== "screen") setSyncSource("screen");
        markAllDirty();
        showOsd("CUSTOM WALLPAPER", "LIVE SCREEN SYNC", "#00e5ff");
      };
      img.onerror = () => URL.revokeObjectURL(url);
      img.src = url;
    },

    computeZones(t) {
      if (state.scene === 5) {
        for (let z = 0; z < 4; z++) this.rawZones[z] = this.customImgZones[z];
        return;
      }

      if (state.scene === 0) {
        const o1x = 0.22 + Math.sin(t * 0.65) * 0.14;
        const o2x = 0.78 + Math.cos(t * 0.55) * 0.15;
        const o3x = 0.52 + Math.sin(t * 0.42 + 2) * 0.22;
        const base = [[124, 58, 237], [181, 69, 232], [79, 141, 255], [0, 229, 255]];
        for (let z = 0; z < 4; z++) {
          const zx = (z + 0.5) * 0.25;
          const w1 = Math.max(0, 1 - Math.abs(zx - o1x) * 2.2);
          const w2 = Math.max(0, 1 - Math.abs(zx - o2x) * 2.2);
          const w3 = Math.max(0, 1 - Math.abs(zx - o3x) * 2.4);
          let c = mixRgb(base[z], [195, 86, 255], w1 * 0.55);
          c = mixRgb(c, [0, 229, 255], w2 * 0.55);
          c = mixRgb(c, [85, 148, 255], w3 * 0.35);
          this.rawZones[z] = c;
        }
      } else if (state.scene === 1) {
        const sunX = 0.5 + Math.sin(t * 0.45) * 0.24;
        for (let z = 0; z < 4; z++) {
          const zx = (z + 0.5) * 0.25;
          const prox = Math.max(0, 1 - Math.abs(zx - sunX) * 2.1);
          const base = z < 2 ? [239, 43, 63] : [181, 69, 232];
          this.rawZones[z] = mixRgb(base, [255, 168, 42], prox * 0.85);
        }
      } else if (state.scene === 2) {
        for (let z = 0; z < 4; z++) {
          const zx = (z + 0.5) * 0.25;
          const hue = ((145 + zx * 190 + t * 26) % 360) / 360;
          this.rawZones[z] = hslToRgb([hue, 0.9, 0.56]);
        }
      } else if (state.scene === 3) {
        const flashZone = Math.floor(t * 1.45) % 4;
        const fColors = [[239, 43, 63], [255, 159, 10], [0, 229, 255], [179, 136, 255]];
        const pulse = Math.pow(1 - ((t * 1.45) % 1), 1.5);
        for (let z = 0; z < 4; z++) {
          const base = z % 2 === 0 ? [38, 128, 225] : [124, 58, 237];
          this.rawZones[z] = z === flashZone ? mixRgb(base, fColors[z], 0.35 + pulse * 0.65) : base;
        }
      } else if (state.scene === 4) {
        const px = this.pointer.active ? this.pointer.x : 0.5 + Math.sin(t * 0.9) * 0.36;
        const h1 = ((this.pointer.hue + t * 22) % 360) / 360;
        const h2 = ((this.pointer.hue + t * 22 + 145) % 360) / 360;
        const c1 = hslToRgb([h1, 0.95, 0.6]);
        const c2 = hslToRgb([h2, 0.9, 0.55]);
        for (let z = 0; z < 4; z++) {
          const zx = (z + 0.5) * 0.25;
          const w1 = Math.max(0.08, 1 - Math.abs(zx - px) * 2.1);
          const w2 = Math.max(0.06, 1 - Math.abs(zx - (1 - px)) * 2.3);
          const tot = w1 + w2;
          this.rawZones[z] = mixRgb(c2, c1, w1 / tot);
        }
      }
    },

    update(t, bands, dt, now) {
      const audioLive = Audio.playing || Audio.micActive;
      const isStaticImage = state.scene === 5 && !audioLive;

      if (!state.screenPaused || screenDirty) {
        this.computeZones(t);
        const alpha = Math.min(1, dt * 11);
        for (let z = 0; z < 4; z++) {
          this.smoothZones[z][0] = lerp(this.smoothZones[z][0], this.rawZones[z][0], alpha);
          this.smoothZones[z][1] = lerp(this.smoothZones[z][1], this.rawZones[z][1], alpha);
          this.smoothZones[z][2] = lerp(this.smoothZones[z][2], this.rawZones[z][2], alpha);
        }
      }

      if (state.renderMode !== "3d" && state.view !== "deck") return;
      if ((state.screenPaused || isStaticImage) && !screenDirty) return;
      if (!screenDirty && now - this.lastDraw < SCREEN_MS) return;

      this.lastDraw = now;
      screenDirty = false;
      this.draw(t, bands);
      revs.screen += 1;
    },

    draw(t, bands) {
      const ctx = this.ctx;
      if (!ctx) return;
      const w = 240;
      const h = 150;
      ctx.save();
      ctx.setTransform(this.w / 240, 0, 0, this.h / 150, 0, 0);
      const bass = bands[0] || 0;

      if (state.scene === 0) {
        const g = ctx.createLinearGradient(0, 0, w, h);
        g.addColorStop(0, `hsl(${(252 + Math.sin(t * 0.45) * 18) | 0}, 72%, 14%)`);
        g.addColorStop(0.5, `hsl(${(278 + Math.cos(t * 0.38) * 24) | 0}, 68%, 22%)`);
        g.addColorStop(1, `hsl(${(194 + Math.sin(t * 0.5) * 18) | 0}, 80%, 18%)`);
        ctx.fillStyle = g;
        ctx.fillRect(0, 0, w, h);

        const o1x = (0.22 + Math.sin(t * 0.65) * 0.14) * w;
        const o1y = (0.36 + Math.cos(t * 0.5) * 0.15) * h;
        const rg1 = ctx.createRadialGradient(o1x, o1y, 2, o1x, o1y, 78 + bass * 18);
        rg1.addColorStop(0, "rgba(181,69,232,0.7)");
        rg1.addColorStop(1, "rgba(181,69,232,0)");
        ctx.fillStyle = rg1;
        ctx.fillRect(0, 0, w, h);

        const o2x = (0.78 + Math.cos(t * 0.55) * 0.15) * w;
        const o2y = (0.62 + Math.sin(t * 0.7) * 0.14) * h;
        const rg2 = ctx.createRadialGradient(o2x, o2y, 2, o2x, o2y, 82);
        rg2.addColorStop(0, "rgba(0,229,255,0.62)");
        rg2.addColorStop(1, "rgba(0,229,255,0)");
        ctx.fillStyle = rg2;
        ctx.fillRect(0, 0, w, h);

        const cx = w * 0.28;
        const cy = h * 0.52;
        const rad = 27 + bass * 4.5;
        ctx.save();
        ctx.translate(cx, cy);
        ctx.rotate(t * 0.55);
        const dg = ctx.createLinearGradient(-rad, -rad, rad, rad);
        dg.addColorStop(0, "#b388ff");
        dg.addColorStop(0.5, "#00e5ff");
        dg.addColorStop(1, "#ff5c8a");
        ctx.beginPath();
        ctx.arc(0, 0, rad, 0, TAU);
        ctx.fillStyle = dg;
        ctx.fill();
        ctx.beginPath();
        ctx.arc(0, 0, rad * 0.36, 0, TAU);
        ctx.fillStyle = "#080912";
        ctx.fill();
        ctx.restore();

        ctx.fillStyle = "rgba(255,255,255,0.92)";
        ctx.font = "700 8.5px Inter, system-ui, sans-serif";
        ctx.fillText("TOTAL LIGHTING CONTROL", w * 0.44, h * 0.53);
        ctx.fillStyle = "rgba(255,255,255,0.56)";
        ctx.font = "600 5.8px 'JetBrains Mono', monospace";
        ctx.fillText("ACER NITRO 16S · AN16S-61", w * 0.44, h * 0.62);
      } else if (state.scene === 1) {
        const sky = ctx.createLinearGradient(0, 0, 0, h * 0.62);
        sky.addColorStop(0, "#140620");
        sky.addColorStop(0.55, "#6b1535");
        sky.addColorStop(1, "#ff6b1a");
        ctx.fillStyle = sky;
        ctx.fillRect(0, 0, w, h);

        const sunX = w * (0.5 + Math.sin(t * 0.45) * 0.24);
        const sunY = h * 0.44;
        const sunR = 28 + bass * 4;
        const sg = ctx.createLinearGradient(sunX, sunY - sunR, sunX, sunY + sunR);
        sg.addColorStop(0, "#ffe066");
        sg.addColorStop(0.55, "#ff7b1c");
        sg.addColorStop(1, "#ef2b3f");
        ctx.beginPath();
        ctx.arc(sunX, sunY, sunR, 0, TAU);
        ctx.fillStyle = sg;
        ctx.fill();

        const hy = h * 0.58;
        const gnd = ctx.createLinearGradient(0, hy, 0, h);
        gnd.addColorStop(0, "#2c0933");
        gnd.addColorStop(1, "#090414");
        ctx.fillStyle = gnd;
        ctx.fillRect(0, hy, w, h - hy);

        ctx.strokeStyle = "rgba(255, 92, 138, 0.52)";
        ctx.lineWidth = 0.8;
        ctx.beginPath();
        for (let i = -7; i <= 7; i++) {
          ctx.moveTo(w * 0.5 + i * 13, hy);
          ctx.lineTo(w * 0.5 + i * 52, h);
        }
        const scroll = (t * 0.85) % 1;
        for (let j = 0; j < 6; j++) {
          const p = (j + scroll) / 6;
          const y = hy + p * p * (h - hy);
          ctx.moveTo(0, y);
          ctx.lineTo(w, y);
        }
        ctx.stroke();
      } else if (state.scene === 2) {
        ctx.fillStyle = "#050914";
        ctx.fillRect(0, 0, w, h);
        for (let b = 0; b < 4; b++) {
          const bx = ((b * 0.28 + t * 0.12) % 1.25 - 0.12) * w;
          const by = h * (0.44 + Math.sin(t * 0.8 + b * 1.4) * 0.16);
          const hue = (145 + b * 48 + t * 24) % 360;
          const rg = ctx.createRadialGradient(bx, by, 4, bx, by, 80);
          rg.addColorStop(0, `hsla(${hue | 0}, 92%, 58%, 0.82)`);
          rg.addColorStop(0.55, `hsla(${((hue + 28) % 360) | 0}, 85%, 45%, 0.28)`);
          rg.addColorStop(1, "rgba(5,9,20,0)");
          ctx.fillStyle = rg;
          ctx.fillRect(0, 0, w, h);
        }
      } else if (state.scene === 3) {
        const bg = ctx.createLinearGradient(0, 0, w, h);
        bg.addColorStop(0, "#07101f");
        bg.addColorStop(0.5, "#110b24");
        bg.addColorStop(1, "#081721");
        ctx.fillStyle = bg;
        ctx.fillRect(0, 0, w, h);

        ctx.strokeStyle = "rgba(0, 229, 255, 0.14)";
        ctx.lineWidth = 0.8;
        ctx.beginPath();
        const offset = (t * 18) % 20;
        for (let x = offset; x < w; x += 20) { ctx.moveTo(x, 0); ctx.lineTo(x, h); }
        for (let y = 20; y < h; y += 20) { ctx.moveTo(0, y); ctx.lineTo(w, y); }
        ctx.stroke();

        const flashZone = Math.floor(t * 1.45) % 4;
        const fx = (flashZone + 0.5) * (w / 4);
        const fColors = ["239,43,63", "255,159,10", "0,229,255", "179,136,255"];
        const pulseA = 0.32 + Math.pow(1 - ((t * 1.45) % 1), 1.6) * 0.58;
        const fg = ctx.createRadialGradient(fx, h * 0.5, 2, fx, h * 0.5, 82);
        fg.addColorStop(0, `rgba(${fColors[flashZone]},${pulseA.toFixed(2)})`);
        fg.addColorStop(1, "rgba(0,0,0,0)");
        ctx.fillStyle = fg;
        ctx.fillRect(0, 0, w, h);

        const rx = w * (0.5 + Math.sin(t * 1.1) * 0.16);
        const ry = h * (0.5 + Math.cos(t * 0.8) * 0.1);
        ctx.strokeStyle = "#00e5ff";
        ctx.lineWidth = 1;
        ctx.beginPath();
        ctx.arc(rx, ry, 8, 0, TAU);
        ctx.moveTo(rx - 12, ry); ctx.lineTo(rx - 5, ry);
        ctx.moveTo(rx + 5, ry); ctx.lineTo(rx + 12, ry);
        ctx.moveTo(rx, ry - 12); ctx.lineTo(rx, ry - 5);
        ctx.moveTo(rx, ry + 5); ctx.lineTo(rx, ry + 12);
        ctx.stroke();
      } else if (state.scene === 4) {
        ctx.fillStyle = "#070812";
        ctx.fillRect(0, 0, w, h);
        const px = this.pointer.active ? this.pointer.x : 0.5 + Math.sin(t * 0.9) * 0.36;
        const py = this.pointer.active ? this.pointer.y : 0.5 + Math.sin(t * 1.8) * 0.2;
        const h1 = (this.pointer.hue + t * 22) % 360;
        const h2 = (h1 + 145) % 360;

        const g1 = ctx.createRadialGradient(px * w, py * h, 2, px * w, py * h, 90);
        g1.addColorStop(0, `hsl(${h1 | 0}, 95%, 62%)`);
        g1.addColorStop(0.55, `hsla(${h1 | 0}, 90%, 48%, 0.38)`);
        g1.addColorStop(1, "rgba(7,8,18,0)");
        ctx.fillStyle = g1;
        ctx.fillRect(0, 0, w, h);

        const g2 = ctx.createRadialGradient((1 - px) * w, (1 - py) * h, 2, (1 - px) * w, (1 - py) * h, 68);
        g2.addColorStop(0, `hsla(${h2 | 0}, 92%, 58%, 0.65)`);
        g2.addColorStop(1, "rgba(7,8,18,0)");
        ctx.fillStyle = g2;
        ctx.fillRect(0, 0, w, h);

        ctx.fillStyle = "rgba(255,255,255,0.52)";
        ctx.font = "600 6px 'JetBrains Mono', monospace";
        ctx.fillText("MOVE OR CLICK TO STEER LIGHT · SCREEN SYNC SAMPLES LIVE", 12, h * 0.78);
      } else if (state.scene === 5 && this.customImg) {
        const img = this.customImg;
        const scale = Math.max(w / img.width, h / img.height);
        const dw = img.width * scale;
        const dh = img.height * scale;
        ctx.drawImage(img, (w - dw) / 2, (h - dh) / 2, dw, dh);
      }

      if (Audio.playing || Audio.micActive) {
        const barCount = 20;
        const bw = (w - 24) / barCount;
        for (let i = 0; i < barCount; i++) {
          const bandIdx = Math.min(3, ((i / barCount) * 4) | 0);
          const energy = bands[bandIdx] || 0;
          const jitter = 0.72 + 0.28 * Math.sin(t * 14 + i * 1.1);
          const bh = Math.max(2, energy * 24 * jitter);
          ctx.fillStyle = `hsla(${(190 + (i / barCount) * 120) | 0}, 92%, 65%, 0.72)`;
          ctx.fillRect(12 + i * bw, h - 26 - bh, Math.max(2, bw - 2.5), bh);
        }
      }
      ctx.restore();
    },

    palette() {
      return this.smoothZones.map((rgb) => saturateRgb(rgb, state.saturation));
    },
  };

  /* --------------------------------- Audio ------------------------------- */

  const Audio = {
    ctx: null,
    synthBus: null,
    analyser: null,
    speakerGain: null,
    data: null,
    noise: null,
    playing: false,
    micActive: false,
    micStream: null,
    micNode: null,
    timer: null,
    next: 0,
    step: 0,

    ensure() {
      if (this.ctx) return true;
      const Ctx = window.AudioContext || window.webkitAudioContext;
      if (!Ctx) return false;

      this.ctx = new Ctx();
      this.synthBus = this.ctx.createGain();
      this.synthBus.gain.value = 0.42;

      this.analyser = this.ctx.createAnalyser();
      this.analyser.fftSize = 1024;
      this.analyser.smoothingTimeConstant = 0.6;
      this.data = new Uint8Array(this.analyser.frequencyBinCount);

      this.speakerGain = this.ctx.createGain();
      this.speakerGain.gain.value = state.muted ? 0 : 0.75;

      this.synthBus.connect(this.analyser);
      this.analyser.connect(this.speakerGain);
      this.speakerGain.connect(this.ctx.destination);

      const length = Math.floor(this.ctx.sampleRate * 0.35);
      this.noise = this.ctx.createBuffer(1, length, this.ctx.sampleRate);
      const ch = this.noise.getChannelData(0);
      for (let i = 0; i < length; i++) ch[i] = Math.random() * 2 - 1;
      return true;
    },

    setMuted(muted) {
      state.muted = muted;
      if (this.speakerGain && this.ctx) {
        this.speakerGain.gain.setTargetAtTime(muted ? 0 : 0.75, this.ctx.currentTime, 0.02);
      }
    },

    async start() {
      if (!this.ensure()) return false;
      this.stopMic();
      try { await this.ctx.resume(); } catch { return false; }
      if (this.playing) return true;
      this.playing = true;
      this.step = 0;
      this.next = this.ctx.currentTime + 0.05;
      this.timer = window.setInterval(() => this.schedule(), 40);
      markAllDirty();
      return true;
    },

    stop() {
      this.playing = false;
      if (this.timer) {
        window.clearInterval(this.timer);
        this.timer = null;
      }
      markAllDirty();
    },

    async toggleMic() {
      if (this.micActive) {
        this.stopMic();
        return false;
      }
      if (!navigator.mediaDevices?.getUserMedia) {
        setAudioNote("Microphone capture is unavailable in this browser context.");
        return false;
      }
      if (!this.ensure()) return false;
      this.stop();
      try {
        await this.ctx.resume();
        const stream = await navigator.mediaDevices.getUserMedia({ audio: true });
        this.micStream = stream;
        this.micNode = this.ctx.createMediaStreamSource(stream);
        this.micNode.connect(this.analyser);
        this.micActive = true;
        if (state.syncSource === "off") setSyncSource("sound");
        setAudioNote("Live browser microphone active — audio stays strictly local.");
        markAllDirty();
        return true;
      } catch {
        setAudioNote("Microphone permission denied — using built-in synth instead.");
        return false;
      }
    },

    stopMic() {
      if (this.micNode) { try { this.micNode.disconnect(); } catch {} this.micNode = null; }
      if (this.micStream) { this.micStream.getTracks().forEach((t) => t.stop()); this.micStream = null; }
      this.micActive = false;
      markAllDirty();
    },

    stepDuration() {
      if (state.track === "dnb") return 60 / 168 / 4;
      if (state.track === "pulse") return 60 / 96 / 4;
      return 60 / 120 / 4;
    },

    schedule() {
      if (!this.playing || !this.ctx) return;
      const horizon = this.ctx.currentTime + 0.14;
      const dur = this.stepDuration();
      while (this.next < horizon) {
        this.playStep(this.step, this.next);
        this.next += dur;
        this.step += 1;
      }
    },

    playStep(step, time) {
      const bar = step % 16;
      if (state.track === "dnb") {
        if (bar === 0 || bar === 10) this.kick(time, 1.0);
        if (bar === 4 || bar === 12) this.snare(time, 0.52);
        if (bar % 2 === 0) this.hat(time, bar % 4 === 2 ? 0.28 : 0.14);
        if (bar === 0 || bar === 8) this.bass(time, [55, 65.41, 49, 61.74][Math.floor(step / 8) % 4], 0.36);
        if (bar === 2 || bar === 6 || bar === 14) this.arp(time, [440, 523.25, 659.25, 587.33][((step / 2) | 0) % 4], 0.16);
      } else if (state.track === "pulse") {
        if (bar === 0 || bar === 6) this.kick(time, 0.92);
        if (bar === 8) this.snare(time, 0.42);
        if (bar % 4 === 2 || bar === 14) this.hat(time, 0.22);
        if (bar === 0) this.bass(time, [49, 55, 65.41, 43.65][Math.floor(step / 16) % 4], 0.65);
        if (bar === 4 || bar === 12) this.arp(time, [329.63, 392, 440, 493.88][Math.floor(step / 8) % 4], 0.32);
      } else {
        if (bar % 4 === 0) this.kick(time, 0.95);
        if (bar === 4 || bar === 12) this.snare(time, 0.48);
        if (bar % 2 === 0) this.hat(time, bar % 4 === 2 ? 0.26 : 0.14);
        if (bar % 2 === 0) this.bass(time, [55, 55, 65.41, 49][Math.floor(step / 16) % 4], 0.22);
        const arpNotes = [220, 261.63, 329.63, 440, 392, 329.63, 293.66, 329.63];
        if (bar % 2 === 0) this.arp(time, arpNotes[((step / 2) | 0) % arpNotes.length], 0.18);
      }
    },

    kick(time, level = 0.9) {
      const osc = this.ctx.createOscillator();
      const gain = this.ctx.createGain();
      osc.type = "sine";
      osc.frequency.setValueAtTime(155, time);
      osc.frequency.exponentialRampToValueAtTime(42, time + 0.13);
      gain.gain.setValueAtTime(level, time);
      gain.gain.exponentialRampToValueAtTime(0.001, time + 0.28);
      osc.connect(gain).connect(this.synthBus);
      osc.start(time);
      osc.stop(time + 0.3);
    },

    snare(time, level = 0.45) {
      const src = this.ctx.createBufferSource();
      src.buffer = this.noise;
      const bp = this.ctx.createBiquadFilter();
      bp.type = "bandpass";
      bp.frequency.value = 1800;
      const gain = this.ctx.createGain();
      gain.gain.setValueAtTime(level, time);
      gain.gain.exponentialRampToValueAtTime(0.001, time + 0.14);
      src.connect(bp).connect(gain).connect(this.synthBus);
      src.start(time);
      src.stop(time + 0.16);
    },

    hat(time, level = 0.22) {
      const src = this.ctx.createBufferSource();
      src.buffer = this.noise;
      const hp = this.ctx.createBiquadFilter();
      hp.type = "highpass";
      hp.frequency.value = 7400;
      const gain = this.ctx.createGain();
      gain.gain.setValueAtTime(level, time);
      gain.gain.exponentialRampToValueAtTime(0.001, time + 0.06);
      src.connect(hp).connect(gain).connect(this.synthBus);
      src.start(time);
      src.stop(time + 0.08);
    },

    bass(time, freq, dur = 0.32) {
      const osc = this.ctx.createOscillator();
      const flt = this.ctx.createBiquadFilter();
      const gain = this.ctx.createGain();
      osc.type = "sawtooth";
      osc.frequency.value = freq;
      flt.type = "lowpass";
      flt.frequency.setValueAtTime(640, time);
      flt.frequency.exponentialRampToValueAtTime(220, time + dur);
      gain.gain.setValueAtTime(0.0001, time);
      gain.gain.exponentialRampToValueAtTime(0.24, time + 0.015);
      gain.gain.exponentialRampToValueAtTime(0.0001, time + dur);
      osc.connect(flt).connect(gain).connect(this.synthBus);
      osc.start(time);
      osc.stop(time + dur + 0.02);
    },

    arp(time, freq, dur = 0.16) {
      const osc = this.ctx.createOscillator();
      const flt = this.ctx.createBiquadFilter();
      const gain = this.ctx.createGain();
      osc.type = "triangle";
      osc.frequency.value = freq;
      flt.type = "lowpass";
      flt.frequency.value = 2400;
      gain.gain.setValueAtTime(0.0001, time);
      gain.gain.exponentialRampToValueAtTime(0.14, time + 0.012);
      gain.gain.exponentialRampToValueAtTime(0.0001, time + dur);
      osc.connect(flt).connect(gain).connect(this.synthBus);
      osc.start(time);
      osc.stop(time + dur + 0.02);
    },

    read() {
      if ((!this.playing && !this.micActive) || !this.analyser) return [0, 0, 0, 0];
      this.analyser.getByteFrequencyData(this.data);
      const ranges = [[1, 3], [4, 10], [11, 28], [29, 75]];
      const div = this.micActive ? 145 : 185;
      return ranges.map(([from, to]) => {
        let sum = 0;
        for (let i = from; i <= to; i++) sum += this.data[i];
        return clamp01(sum / (to - from + 1) / div);
      });
    },
  };

  function setAudioNote(msg) {
    const el = $("#audioNote");
    if (el) el.textContent = msg;
  }

  /* --------------------------- Thermal & Silicon ------------------------- */

  function fanTarget(temp, mode, pct) {
    if (state.fanMode === "max") return 5400;
    if (state.fanMode === "custom") return Math.max(500, 5400 * (pct / 100));
    const coolOffset = state.coolBoost ? -5 : 0;
    const ratio = clamp01((temp - (mode.curveStart + coolOffset)) / 46);
    const boostBonus = state.coolBoost ? 450 : 0;
    return Math.min(5400, Math.max(mode.floor, 5400 * ratio + boostBonus));
  }

  function approach(current, target, dt, upTau, downTau) {
    const tau = target > current ? upTau : downTau;
    return current + (target - current) * (1 - Math.exp(-dt / tau));
  }

  const metricNodes = new Map();
  function setMetric(id, text) {
    if (thermal.shown[id] === text) return;
    let el = metricNodes.get(id);
    if (!el) {
      el = document.getElementById(id);
      if (el) metricNodes.set(id, el);
    }
    if (el) el.textContent = text;
    thermal.shown[id] = text;
  }

  function updateThermal(dt) {
    const load = WORKLOADS[state.workload] || WORKLOADS.office;
    const mode = MODES[state.mode];

    const dgpuAwake = state.workload === "gaming" || state.workload === "stress" || (state.workload === "office" && state.acPower && state.gpuOwn);
    thermal.dgpuAwake = dgpuAwake;

    const boostMult = !state.manageCpu ? 1 : state.cpuBoost === "Disabled" ? 0.72 : state.cpuBoost === "Efficient" ? 0.88 : 1.0;
    const pptCap = state.manageCpu ? Math.min(state.cpuPpt, mode.cpuCap + 10) : mode.cpuCap;
    const cpuWattsTarget = Math.max(6, Math.min(pptCap, (10 + 54 * Math.pow(load.cpu, 1.15) * mode.heat) * boostMult));
    const gpuTgp = state.acPower ? mode.tgp : Math.min(mode.tgp, 45);
    const gpuWattsTarget = dgpuAwake ? Math.max(12, gpuTgp * Math.pow(load.gpu || 0.14, 1.1)) : 0;

    thermal.cpuWatts = approach(thermal.cpuWatts, cpuWattsTarget, dt, 1.2, 1.8);
    thermal.gpuWatts = approach(thermal.gpuWatts, gpuWattsTarget, dt, 1.0, 1.4);

    const cpuTargetRpm = fanTarget(thermal.cpu, mode, state.cpuFan);
    const gpuTargetRpm = dgpuAwake ? fanTarget(thermal.gpu, mode, state.gpuFan) : Math.max(0, cpuTargetRpm * 0.82);

    thermal.cpuRpm = approach(thermal.cpuRpm, cpuTargetRpm, dt, 0.7, 2.5);
    thermal.gpuRpm = approach(thermal.gpuRpm, gpuTargetRpm, dt, 0.7, 2.5);

    const airCpu = 0.65 + (thermal.cpuRpm / 5400) * 1.2;
    const airGpu = 0.65 + (thermal.gpuRpm / 5400) * 1.2;

    const cpuEq = 31 + (thermal.cpuWatts * 1.18) / airCpu;
    const gpuEq = dgpuAwake ? 30 + (thermal.gpuWatts * 0.72) / airGpu : 34;

    thermal.cpu = clamp(approach(thermal.cpu, cpuEq, dt, 4.2, 6.2), 32, 95);
    thermal.gpu = clamp(approach(thermal.gpu, gpuEq, dt, 4.0, 5.8), 32, state.gpuThermCap);

    const baseCpuGhz = state.cpuBoost === "Disabled" && state.manageCpu ? 3.2 : 3.8 + load.cpu * 1.25 * boostMult * (pptCap / 54);
    thermal.cpuClock = clamp(baseCpuGhz, 1.8, 5.1);

    if (dgpuAwake) {
      const thermThrottle = thermal.gpu >= state.gpuThermCap - 1 ? 0.94 : 1;
      const coreBase = state.workload === "office" ? 1320 : 1980 + mode.heat * 420;
      thermal.gpuCoreMhz = Math.round((coreBase + (state.gpuOwn ? state.gpuCoreOffset : 0)) * thermThrottle);
      thermal.gpuMemMhz = 9001 + (state.gpuOwn ? state.gpuMemOffset : 0);
      const ocBoost = state.gpuOwn ? 1 + (state.gpuCoreOffset / 300) * 0.08 + (state.gpuMemOffset / 1000) * 0.04 : 1;
      thermal.fps = load.baseFps ? Math.min(state.refresh, Math.round(load.baseFps * mode.heat * ocBoost * thermThrottle)) : 0;
    } else {
      thermal.gpuCoreMhz = 0;
      thermal.gpuMemMhz = 0;
      thermal.fps = 0;
    }

    thermal.clock += dt;
    if (thermal.clock >= 0.5) {
      thermal.clock = 0;
      renderTelemetry();
    }

    thermal.chartClock += dt;
    if (thermal.chartClock >= 0.8) {
      thermal.chartClock = 0;
      thermal.historyCpu.push(thermal.cpu);
      thermal.historyGpu.push(dgpuAwake ? thermal.gpu : null);
      if (thermal.historyCpu.length > 60) thermal.historyCpu.shift();
      if (thermal.historyGpu.length > 60) thermal.historyGpu.shift();
      if (state.activeTab === "dash") drawThermalChart();
    }
  }

  function renderTelemetry() {
    const mode = MODES[state.mode];
    const cpuT = Math.round(thermal.cpu);
    const gpuT = Math.round(thermal.gpu);
    const cpuR = fmtRpm(thermal.cpuRpm);
    const gpuR = fmtRpm(thermal.gpuRpm);
    const totalW = Math.round(thermal.cpuWatts + thermal.gpuWatts);

    if (state.activeTab === "dash") {
      setMetric("dashCpuTemp", `${cpuT} °C`);
      setMetric("dashCpuRpm", `${cpuR} RPM`);
      setMetric("dashCpuWatts", `${Math.round(thermal.cpuWatts)} W`);
      setMetric("dashGpuTemp", thermal.dgpuAwake ? `${gpuT} °C` : "D3 Sleep");
      setMetric("dashGpuRpm", `${gpuR} RPM`);
      setMetric("dashGpuWatts", `${Math.round(thermal.gpuWatts)} W`);
      setMetric("dashPowerBadge", `${state.acPower ? "AC" : "DC"} · ${totalW} W`);
      if (DOM.dashCpuBar) DOM.dashCpuBar.style.width = `${clamp(((cpuT - 25) / 70) * 100, 6, 100) | 0}%`;
      if (DOM.dashGpuBar) DOM.dashGpuBar.style.width = thermal.dgpuAwake ? `${clamp(((gpuT - 25) / 70) * 100, 8, 100) | 0}%` : "0%";
    }

    if (state.activeTab === "silicon") {
      setMetric("cpuClockVal", `${thermal.cpuClock.toFixed(2)} GHz`);
      setMetric("cpuPkgVal", `${Math.round(thermal.cpuWatts)} W`);
      setMetric("cpuPptRead", state.manageCpu ? `${state.cpuPpt} W` : "Stock");
      setMetric("siliconStateBadge", thermal.dgpuAwake ? "dGPU Active · P0" : "dGPU D3 Sleep");
      setMetric("gpuCoreVal", thermal.dgpuAwake ? `${thermal.gpuCoreMhz} MHz` : "--");
      setMetric("gpuMemVal", thermal.dgpuAwake ? `${thermal.gpuMemMhz} MHz` : "--");
      setMetric("gpuPowerVal", `${Math.round(thermal.gpuWatts)} W`);
      setMetric("gpuPstate", thermal.dgpuAwake ? (state.workload === "office" ? "P8" : "P0") : "D3");
    }

    setMetric("stageThermalChip", `${cpuT}°C · ${cpuR} RPM`);
    if (DOM.stageDgpuChip) {
      const txt = thermal.dgpuAwake ? `GPU ${gpuT}°C · ${Math.round(thermal.gpuWatts)}W` : "dGPU D3";
      if (DOM.stageDgpuChip.textContent !== txt) DOM.stageDgpuChip.textContent = txt;
      DOM.stageDgpuChip.classList.toggle("is-awake", thermal.dgpuAwake);
    }
    setMetric("asbInfo", `EC sim · ${thermal.dgpuAwake ? `GPU ${Math.round(thermal.gpuWatts)}W` : "dGPU D3"}`);

    if (state.hudVisible && (state.renderMode === "3d" || state.view === "deck")) {
      setMetric("hudCpuVal", `${cpuT}°C`);
      setMetric("hudGpuVal", thermal.dgpuAwake ? `${gpuT}°C · ${Math.round(thermal.gpuWatts)}W` : "D3");
      setMetric("hudFanVal", `${Math.round(thermal.cpuRpm)}`);
      setMetric("hudFpsVal", thermal.fps ? `${thermal.fps}` : "--");
      setMetric("hudModeVal", mode.short);
      if (DOM.hudCpuBar) DOM.hudCpuBar.style.width = `${clamp(((cpuT - 25) / 70) * 100, 8, 100) | 0}%`;
      if (DOM.hudGpuBar) DOM.hudGpuBar.style.width = thermal.dgpuAwake ? `${clamp(((gpuT - 25) / 70) * 100, 8, 100) | 0}%` : "0%";
    }
  }

  function drawThermalChart() {
    const canvas = DOM.thermalChart;
    const ctx = DOM.thermalCtx;
    if (!canvas || !ctx || state.activeTab !== "dash") return;
    const w = canvas.width;
    const h = canvas.height;
    ctx.clearRect(0, 0, w, h);

    ctx.strokeStyle = "rgba(255,255,255,0.06)";
    ctx.lineWidth = 1;
    ctx.beginPath();
    [40, 65, 90].forEach((deg) => {
      const y = h - ((deg - 25) / 75) * h;
      ctx.moveTo(0, y); ctx.lineTo(w, y);
    });
    ctx.stroke();

    const plot = (arr, color, fill) => {
      ctx.beginPath();
      let started = false;
      let firstX = 0;
      let lastX = 0;
      for (let i = 0; i < arr.length; i++) {
        const v = arr[i];
        if (v === null) { started = false; continue; }
        const x = (i / (arr.length - 1)) * w;
        const y = h - clamp((v - 25) / 75, 0.04, 0.96) * h;
        if (!started) { ctx.moveTo(x, y); firstX = x; started = true; }
        else ctx.lineTo(x, y);
        lastX = x;
      }
      if (!started) return;
      ctx.strokeStyle = color;
      ctx.lineWidth = 1.8;
      ctx.stroke();
      ctx.lineTo(lastX, h);
      ctx.lineTo(firstX, h);
      ctx.closePath();
      ctx.fillStyle = fill;
      ctx.fill();
    };

    const accent = ACCENTS[state.accentIndex].accent;
    plot(thermal.historyCpu, accent, `rgba(${ACCENTS[state.accentIndex].rgb.replace(/ /g, ",")}, 0.14)`);
    plot(thermal.historyGpu, "#22d3ee", "rgba(34, 211, 238, 0.12)");
  }

  /* ------------------------------- Lighting Engine ----------------------- */

  let beatEnv = 0;
  let peakEnv = 0;
  let spectrumEnv = [0, 0, 0, 0];
  let lastBeat = 0;
  let statusCache = "";
  let barsCache = "";
  let lastBarsTick = 0;
  let lastLogoKey = "";

  const vibe = {
    step: 0, layer: "Idle", beatLevel: 0, beatUntil: 0,
    highLevel: 0, highUntil: 0, highLast: -1000, highSlow: 0, highAvg: 0,
    voiceOn: false, above: 0, below: 0, pitch: 0.4, centre: 0.4, highPitch: false, age: 0,
  };

  function resetVibe() {
    vibe.step = 0; vibe.layer = "Idle"; vibe.beatLevel = 0; vibe.beatUntil = 0;
    vibe.highLevel = 0; vibe.highUntil = 0; vibe.highLast = -1000; vibe.highSlow = 0;
    vibe.highAvg = 0; vibe.voiceOn = false; vibe.above = 0; vibe.below = 0;
    vibe.pitch = 0.4; vibe.centre = 0.4; vibe.highPitch = false; vibe.age = 0;
  }

  function updateVibe(now, dt, bands, justBeat) {
    const low = bands[1], mid = bands[2], high = bands[3];
    const live = low + mid + high > 0.02;

    if (justBeat) { vibe.beatLevel = bands[0] >= 0.5 ? 4 : 3; vibe.beatUntil = now + 115; }
    else if (now > vibe.beatUntil) vibe.beatLevel = 0;

    vibe.highSlow += (high - vibe.highSlow) * Math.min(1, dt * 4);
    const over = live ? Math.max(0, high - vibe.highSlow * 1.38) : 0;
    vibe.highAvg += (over - vibe.highAvg) * Math.min(1, dt * 0.5);
    const threshold = Math.max(0.015, vibe.highAvg * 1.9);
    if (over > threshold && now - vibe.highLast >= 60) {
      vibe.highLast = now;
      vibe.highUntil = now + 120;
    }
    vibe.highLevel = now < vibe.highUntil ? 3 : 0;

    const voice = Math.sqrt(low * low + mid * mid);
    const total = Math.sqrt(bands[0] * bands[0] + low * low + mid * mid + high * high);
    const voiced = live && voice >= total * 0.4;

    if (voiced) { vibe.above += dt; vibe.below = 0; }
    else { vibe.below += dt; vibe.above = 0; }
    if (!vibe.voiceOn && vibe.above >= 0.04) vibe.voiceOn = true;
    else if (vibe.voiceOn && vibe.below >= 0.18) vibe.voiceOn = false;
    if (!live) vibe.voiceOn = false;

    if (vibe.voiceOn && voice > 0.01) {
      const pitch = mid / (low + mid + 1e-6);
      vibe.pitch += (pitch - vibe.pitch) * Math.min(1, dt * 5);
      vibe.centre += (vibe.pitch - vibe.centre) * Math.min(1, dt * 0.2);
      const centre = clamp(vibe.centre, 0.36, 0.44);
      if (vibe.highPitch && vibe.pitch < centre - 0.025) vibe.highPitch = false;
      else if (!vibe.highPitch && vibe.pitch > centre + 0.025) vibe.highPitch = true;
    }

    const voiceLevel = vibe.voiceOn ? (vibe.highPitch ? 2 : 1) : 0;
    let target = Math.max(vibe.beatLevel, vibe.highLevel, voiceLevel);
    if (!live && now > vibe.beatUntil) target = 0;

    if (target > vibe.step || (target < vibe.step && vibe.age >= 0.06)) {
      vibe.step = target;
      vibe.age = 0;
    } else {
      vibe.age += dt;
    }

    vibe.layer =
      vibe.step === 0 ? "Silence" :
      vibe.beatLevel >= vibe.step ? "Beat" :
      vibe.highLevel >= vibe.step ? "Highs" : "Voice";
  }

  function effectAt(effect, x, y, t, speed, rgb, dir = 1) {
    const sx = dir < 0 ? 1 - x : x;
    switch (effect) {
      case "Breathing": {
        const a = 0.14 + 0.86 * (0.5 + 0.5 * Math.sin(t * (0.6 + speed * 0.32)));
        return { rgb, a };
      }
      case "Neon": {
        const hue = (t * (18 + speed * 9) * dir) % 360;
        const a = 0.65 + 0.35 * (0.5 + 0.5 * Math.sin(t * 2.2 + sx * 2.5));
        return { rgb: shiftHue([179, 136, 255], hue + sx * 75), a };
      }
      case "Wave": {
        const phase = (sx * 2.0 - t * (0.34 + speed * 0.12)) * TAU;
        return { rgb, a: 0.12 + 0.88 * (0.5 + 0.5 * Math.sin(phase)) };
      }
      case "Ripple": {
        const dist = Math.hypot(x - 0.5, y - 0.5) * 2;
        const phase = (dist * 2.5 - t * (0.4 + speed * 0.11)) * TAU;
        return { rgb, a: 0.1 + 0.9 * (0.5 + 0.5 * Math.sin(phase)) };
      }
      case "Zoom": {
        const dist = 1 - Math.hypot(x - 0.5, y - 0.5) * 2;
        const phase = (dist * 2.5 - t * (0.4 + speed * 0.11)) * TAU;
        return { rgb, a: 0.1 + 0.9 * (0.5 + 0.5 * Math.sin(phase)) };
      }
      case "Snake": {
        const pos = ((t * (0.14 + speed * 0.05)) % 1.45) - 0.22;
        const dist = Math.abs(sx - pos);
        const a = dist < 0.07 ? 1 : dist < 0.16 ? 0.42 : 0.06;
        return { rgb, a };
      }
      case "Disco": {
        const seed = Math.floor(t * (1.8 + speed * 0.75)) * 7.31 + Math.floor(x * 19) * 3.7 + Math.floor(y * 7) * 1.9;
        return {
          rgb: hslToRgb([Math.abs((seed * 0.137) % 1), 0.88, 0.62]),
          a: 0.35 + 0.65 * Math.abs(Math.sin(seed * 1.7)),
        };
      }
      default:
        return { rgb, a: 1 };
    }
  }

  function currentConfig() {
    const syncCap = state.lighting === "area" ? state.areaBrightness : state.global.brightness;
    const dir = state.lighting === "area" && state.areaDir === "left" ? -1 : 1;

    if (state.syncSource === "screen") {
      return { effect: "Static", colours: Screen.palette(), cap: syncCap, speed: 3, dir: 1 };
    }
    if (state.lighting === "area") {
      return {
        effect: state.areaStyle === "Static" ? "Static" : state.areaEffect,
        colours: state.zones.map(hexToRgb),
        cap: state.areaBrightness,
        speed: state.areaSpeed,
        dir,
      };
    }
    const rgb = hexToRgb(state.global.color);
    return {
      effect: EFFECTS.has(state.global.effect) ? state.global.effect : "Static",
      colours: [rgb, rgb, rgb, rgb],
      cap: state.global.brightness,
      speed: (state.global.speed - 1) * 2 + 1,
      dir: 1,
    };
  }

  function audioAlpha(zone) {
    const sens = state.sensitivity / 4;
    const audioActive = Audio.playing || Audio.micActive;

    if (state.syncSource === "sound") {
      if (!audioActive) return 0.08;
      if (state.soundMode === "Spectrum") return clamp01(spectrumEnv[zone] * sens * 1.75);
      if (state.soundMode === "Beat") return clamp01(beatEnv * sens * 1.2);
      return clamp01(peakEnv * sens * 1.85);
    }

    if (state.syncSource === "screen" && state.pulse) {
      const floor = state.floor / 100;
      if (!audioActive) return Math.max(floor, 0.25);
      const value = clamp01(beatEnv * 1.12 * sens + peakEnv * 0.32);
      return floor + value * (1 - floor);
    }

    return null;
  }

  function audioBrightness() {
    if (state.syncSource !== "sound") return 1;
    return Math.max(audioAlpha(0), audioAlpha(1), audioAlpha(2), audioAlpha(3));
  }

  let lastAverage = 1;
  let lastDeckKey = "";

  function paint(t, dt, now) {
    const audioActive = Audio.playing || Audio.micActive;
    const bands = audioActive ? Audio.read() : [0, 0, 0, 0];

    Screen.update(t, bands, dt, now);

    if ((state.renderMode === "3d" || state.view === "deck") && now - lastBarsTick >= 85) {
      lastBarsTick = now;
      updateScreenBars();
    }

    if (audioActive) {
      const bass = bands[0];
      let justBeat = false;
      if (bass > 0.3 && now - lastBeat > 135) {
        lastBeat = now;
        beatEnv = 1;
        justBeat = true;
      }
      beatEnv = Math.max(0, beatEnv - dt * 2.1);

      const presence = (bands[0] + bands[1] + bands[2] + bands[3]) * 0.25;
      peakEnv += (presence - peakEnv) * Math.min(1, dt * 16);
      for (let i = 0; i < 4; i++) spectrumEnv[i] += (bands[i] - spectrumEnv[i]) * Math.min(1, dt * 18);

      if (state.syncSource === "sound" && state.soundMode === "Vibe") updateVibe(now, dt, bands, justBeat);

      if (state.activeTab === "light" && (state.syncSource === "sound" || (state.syncSource === "screen" && state.pulse))) {
        for (let i = 0; i < 4; i++) {
          const m = DOM.meterBars[i];
          if (m) m.style.height = `${clamp(spectrumEnv[i] * 100, 4, 100) | 0}%`;
        }
        if (state.soundMode === "Vibe") {
          for (let i = 0; i < DOM.vibeSteps.length; i++) DOM.vibeSteps[i].classList.toggle("is-lit", i < vibe.step);
          setMetric("vibeLayerLabel", `${vibe.layer} (${vibe.step}/4)`);
        }
      }
    }

    const cfg = currentConfig();
    const flashLeft = Math.max(0, (flash.until - now) / 950);
    if (keyRipples.length) keyRipples = keyRipples.filter((r) => now - r.born < 420);

    const kbAnimated =
      (state.syncSource === "screen" && !state.screenPaused) ||
      (state.syncSource === "sound" && audioActive) ||
      cfg.effect !== "Static" ||
      flashLeft > 0 ||
      keyRipples.length > 0;

    if ((state.renderMode === "3d" || state.view === "deck") && (kbDirty || kbAnimated)) {
      kbDirty = false;
      const res = Keyboard.draw(t, now, cfg, flashLeft);
      lastAverage = res.average;
      revs.kb += 1;
      if (res.zoneRgb) liveZoneRgb = res.zoneRgb;

      if (res.zoneRgb && DOM.deckGlow) {
        const zMid = res.zoneRgb[1];
        const deckKey = `${zMid[0] >> 2},${zMid[1] >> 2},${zMid[2] >> 2},${(lastAverage * 20) | 0}`;
        if (deckKey !== lastDeckKey) {
          lastDeckKey = deckKey;
          DOM.deckGlow.style.setProperty("--deck-rgb", `${zMid[0]} ${zMid[1]} ${zMid[2]}`);
          DOM.deckGlow.style.opacity = String(clamp01(lastAverage * 0.85).toFixed(2));
          for (let i = 0; i < 4; i++) {
            const z = res.zoneRgb[i];
            if (DOM.kbZoneGuides[i]) {
              DOM.kbZoneGuides[i].style.setProperty("--gz", `rgb(${z[0]} ${z[1]} ${z[2]} / ${Math.max(0.28, z[3]).toFixed(2)})`);
            }
          }
        }
      }
    }

    const logoAnimated =
      (state.syncSource === "screen" && !state.screenPaused && state.follow === "both") ||
      flashLeft > 0 ||
      (state.syncSource === "off" && state.lighting === "global" && (state.global.effect === "Breathing" || state.global.effect === "Neon")) ||
      (state.syncSource === "off" && state.lighting === "area" && state.logo.effect !== "Static");

    if (logoDirty || logoAnimated) {
      logoDirty = false;
      paintLogo(t, cfg, lastAverage, flashLeft);
    }

    const status = statusText(cfg);
    if (status !== statusCache) {
      setMetric("lightStatus", status);
      statusCache = status;
    }
  }

  function paintLogo(t, cfg, average, flashLeft) {
    let rgb;
    let alpha;
    let hint;
    let detail;

    if (state.syncSource === "sound" && state.follow === "both") {
      const avg = cfg.colours.reduce((acc, c) => [acc[0] + c[0], acc[1] + c[1], acc[2] + c[2]], [0, 0, 0]);
      rgb = avg.map((c) => Math.round(c / cfg.colours.length));
      alpha = cfg.cap / 100;
      hint = "Static (sync)";
      detail = "Sound sync freezes cover logo to Static to avoid per-frame HID stutter.";
    } else if (state.syncSource === "screen" && state.follow === "both") {
      const avg = cfg.colours.reduce((acc, c) => [acc[0] + c[0], acc[1] + c[1], acc[2] + c[2]], [0, 0, 0]);
      rgb = avg.map((c) => Math.round(c / cfg.colours.length));
      alpha = average;
      hint = "Screen sync";
      detail = "Following live sampled screen average across all four zones.";
    } else if (state.lighting === "global") {
      const supported = LOGO_SUPPORTED_EFFECTS.has(state.global.effect);
      const src = supported ? state.global : state.lastGlobalLogo;
      const eased = effectAt(src.effect, 0.5, 0.5, t, src.speed, hexToRgb(src.color));
      rgb = eased.rgb;
      alpha = eased.a * (src.brightness / 100);
      hint = supported ? `Global · ${src.effect}` : "Global (held)";
      detail = supported
        ? `Driven by Global preset (${src.effect}, brightness ${src.brightness}%).`
        : `${state.global.effect} is keyboard-only on HID 0x83 — cover logo holds ${src.effect}.`;
    } else {
      const eased = effectAt(state.logo.effect, 0.5, 0.5, t, state.logo.speed, hexToRgb(state.logo.color));
      rgb = eased.rgb;
      alpha = eased.a * (state.logo.brightness / 100);
      hint = `Area · ${state.logo.effect}`;
      detail = `Independent Area Cover Logo preset (${state.logo.effect}, brightness ${state.logo.brightness}%).`;
    }

    if (flashLeft > 0) {
      rgb = mixRgb(rgb, flash.rgb, flashLeft * 0.85);
      alpha = Math.max(alpha, flashLeft);
    }

    const aQuant = (clamp01(alpha) * 50) | 0;
    const key = `${rgb[0] >> 1},${rgb[1] >> 1},${rgb[2] >> 1},${aQuant},${state.view},${state.renderMode}`;
    if (key !== lastLogoKey) {
      lastLogoKey = key;
      liveLogo.rgb[0] = rgb[0];
      liveLogo.rgb[1] = rgb[1];
      liveLogo.rgb[2] = rgb[2];
      liveLogo.alpha = clamp01(alpha);
      revs.lid += 1;
      const value = rgbStr(rgb);
      const aStr = liveLogo.alpha.toFixed(2);
      if (DOM.lidPreview) {
        DOM.lidPreview.style.setProperty("--rgb", value);
        DOM.lidPreview.style.setProperty("--a", aStr);
      }
      if (state.view === "lid") {
        if (DOM.rearLidEmblem) {
          DOM.rearLidEmblem.style.setProperty("--rgb", value);
          DOM.rearLidEmblem.style.setProperty("--a", aStr);
        }
        if (DOM.rearLidHalo) {
          DOM.rearLidHalo.style.setProperty("--rgb", value);
          DOM.rearLidHalo.style.setProperty("--a", aStr);
        }
      }
    }

    setMetric("lidSyncHint", hint);
    if (state.view === "lid") setMetric("rearLidStatus", detail);
  }

  function statusText(cfg) {
    if (state.syncSource === "screen") return state.pulse ? "Screen + Beat" : "Screen sync";
    if (state.syncSource === "sound") return `Sound · ${state.soundMode}`;
    return cfg.effect;
  }

  function updateScreenBars() {
    const palette = Screen.palette();
    const hexes = palette.map(rgbToHex);
    const sig = hexes.join("");
    if (sig === barsCache) return;
    barsCache = sig;

    for (let i = 0; i < 4; i++) {
      if (DOM.screenBars[i]) DOM.screenBars[i].style.background = hexes[i];
    }
    if (DOM.screenSpill) DOM.screenSpill.style.setProperty("--spill-mid", hexes[1]);
  }

  /* --------------------------------- OSD --------------------------------- */

  let osdTimer = null;

  function showOsd(title, sub, accentHex) {
    if (!state.osdEnabled) return;
    const osd = $("#simOsd");
    if (!osd) return;
    $("#simOsdTitle").textContent = title;
    $("#simOsdSub").textContent = sub;
    const bar = $("#simOsdBar");
    if (bar && accentHex) {
      bar.style.background = accentHex;
      bar.style.boxShadow = `0 0 12px ${accentHex}`;
    }
    osd.classList.add("is-shown");
    osd.setAttribute("aria-hidden", "false");
    if (osdTimer) window.clearTimeout(osdTimer);
    osdTimer = window.setTimeout(() => {
      osd.classList.remove("is-shown");
      osd.setAttribute("aria-hidden", "true");
    }, 1850);
  }

  /* ------------------------------- UI Sync ------------------------------- */

  function fillRange(input) {
    if (!input) return;
    const min = Number(input.min) || 0;
    const max = Number(input.max || 100);
    const value = Number(input.value);
    const pct = max === min ? 0 : ((value - min) / (max - min)) * 100;
    input.style.setProperty("--fill", `${pct.toFixed(1)}%`);
  }

  function applyAccent(index) {
    state.accentIndex = clamp(index, 0, ACCENTS.length - 1);
    const a = ACCENTS[state.accentIndex];
    const body = document.body;
    body.style.setProperty("--app-accent", a.accent);
    body.style.setProperty("--app-accent-deep", a.deep);
    body.style.setProperty("--app-accent-soft", a.soft);
    body.style.setProperty("--app-accent-rgb", a.rgb);
    $$("#accentSwatches .swatch").forEach((sw, i) => sw.classList.toggle("active", i === state.accentIndex));
    drawThermalChart();
  }

  function switchTab(tab) {
    state.activeTab = tab;
    $$(".app-tabs button").forEach((btn) => {
      const active = btn.dataset.tab === tab;
      btn.classList.toggle("active", active);
      btn.setAttribute("aria-selected", String(active));
    });
    $$(".app-body > section").forEach((sec) => {
      sec.hidden = sec.dataset.page !== tab;
    });
    renderTelemetry();
    if (tab === "dash") drawThermalChart();
    if (tab === "scenes") renderScenes();
  }

  function setRenderMode(mode) {
    const next = mode === "3d" && api3d ? "3d" : "2d";
    state.renderMode = next;
    const area = $("#laptopArea");
    if (area) area.dataset.render = next;

    const s3 = $("#stage3d");
    const s2 = $("#stage2d");
    const camTabs = $("#camViewTabs");
    const hwTabs = $("#hwViewTabs2d");
    if (s3) s3.hidden = next !== "3d";
    if (s2) s2.hidden = next === "3d";
    if (camTabs) camTabs.hidden = next !== "3d";
    if (hwTabs) hwTabs.hidden = next === "3d";

    $$("#renderModeTabs button").forEach((btn) => {
      const active = btn.dataset.renderMode === next;
      btn.classList.toggle("is-active", active);
      btn.setAttribute("aria-pressed", String(active));
    });

    if (next === "2d") Keyboard.resize();
    if (api3d) api3d.setActive(next === "3d");
    lastLogoKey = "";
    markAllDirty();
    renderTelemetry();
  }

  function setHwView(view) {
    state.view = view === "lid" ? "lid" : "deck";
    const area = $("#laptopArea");
    if (area) area.dataset.view = state.view;
    $("#laptopDeckView").hidden = state.view !== "deck";
    $("#laptopLidView").hidden = state.view !== "lid";
    $$("#hwViewTabs2d button").forEach((btn) => {
      const active = btn.dataset.hwView === state.view;
      btn.classList.toggle("is-active", active);
      btn.setAttribute("aria-pressed", String(active));
    });
    if (state.view === "deck") Keyboard.resize();
    lastLogoKey = "";
    markAllDirty();
  }

  function setScene(index) {
    state.scene = clamp(index, 0, SCREEN_SCENE_NAMES.length - 1);
    setMetric("screenSceneName", SCREEN_SCENE_NAMES[state.scene]);
    $$("#screenScenes button[data-scene]").forEach((btn, i) => {
      const active = i === state.scene;
      btn.classList.toggle("active", active);
      btn.setAttribute("aria-pressed", String(active));
    });
    $(".screen-upload-btn")?.classList.toggle("active", state.scene === 5);
    barsCache = "";
    markAllDirty();
  }

  function selectZone(index, openPicker = false) {
    state.selectedZone = index;
    $$("#zones .zone").forEach((el, i) => el.classList.toggle("active", i === index));
    DOM.kbZoneGuides.forEach((el, i) => el.classList.toggle("is-active", i === index));
    markKbDirty();
    if (openPicker) {
      const input = $(`#zones .zone[data-zone="${index}"] input[type="color"]`);
      if (input && !input.disabled) input.click();
    }
  }

  function syncControls() {
    const mode = MODES[state.mode];
    document.body.style.setProperty("--mode-color", mode.color);

    const gEffect = state.global.effect;
    const gStatic = gEffect === "Static";
    const gCycles = PALETTE_CYCLE_EFFECTS.has(gEffect);
    const forcedStatic = state.syncSource === "screen";

    $("#globalEffect").value = gEffect;
    $("#globalEffect").disabled = forcedStatic;
    $("#globalColor").value = state.global.color;
    $("#globalColor").disabled = forcedStatic || gCycles;
    $("#globalSwatches").classList.toggle("is-locked", forcedStatic || gCycles);
    $("#globalColorRow").classList.toggle("is-dimmed", forcedStatic || gCycles);
    $("#globalColorNote").textContent = forcedStatic
      ? "owned by Screen sync"
      : gCycles ? `${gEffect} cycles its own palette` : state.global.color.toUpperCase();

    $("#globalBrightness").value = state.global.brightness;
    $("#globalBrightnessValue").textContent = `${state.global.brightness}%`;

    $("#globalSpeed").value = state.global.speed;
    $("#globalSpeed").disabled = gStatic || forcedStatic;
    $("#globalSpeedRow").classList.toggle("is-dimmed", gStatic || forcedStatic);
    $("#globalSpeedValue").textContent = gStatic ? "not used by Static" : String(state.global.speed);

    const logoLocked = state.syncSource !== "off" && state.follow === "both";
    const lStatic = state.logo.effect === "Static";
    const lCycles = PALETTE_CYCLE_EFFECTS.has(state.logo.effect);

    $("#logoEffect").value = state.logo.effect;
    $("#logoColor").value = state.logo.color;
    $("#logoBrightness").value = state.logo.brightness;
    $("#logoBrightnessValue").textContent = `${state.logo.brightness}%`;
    $("#logoSpeed").value = state.logo.speed;
    $("#logoSpeedValue").textContent = lStatic ? "not used by Static" : String(state.logo.speed);
    $("#logoArea").classList.toggle("is-locked", logoLocked);
    $("#logoLock").hidden = !logoLocked;
    $("#logoEffect").disabled = logoLocked;
    $("#logoBrightness").disabled = logoLocked;
    $("#logoColor").disabled = logoLocked || lCycles;
    $("#logowatches").classList.toggle("is-locked", logoLocked || lCycles);
    $("#logoColorRow").classList.toggle("is-dimmed", logoLocked || lCycles);
    $("#logoColorNote").textContent = lCycles ? "Neon cycles its own palette" : state.logo.color.toUpperCase();
    $("#logoSpeed").disabled = logoLocked || lStatic;
    $("#logoSpeedRow").classList.toggle("is-dimmed", logoLocked || lStatic);

    $("#areaEffect").value = state.areaEffect;
    $("#areaEffect").disabled = forcedStatic;
    $("#areaSpeed").value = state.areaSpeed;
    $("#areaSpeedValue").textContent = String(state.areaSpeed);
    $("#areaBrightness").value = state.areaBrightness;
    $("#areaBrightnessValue").textContent = `${state.areaBrightness}%`;
    $("#areaBrightnessDynamic").value = state.areaBrightness;
    $("#areaBrightnessDynamicValue").textContent = `${state.areaBrightness}%`;
    $$("#areaDir button").forEach((b) => b.classList.toggle("active", b.dataset.dir === state.areaDir));

    $("#globalPanel").hidden = state.lighting !== "global";
    $("#areaPanel").hidden = state.lighting !== "area";
    $$("#lightingTabs button").forEach((b) => b.classList.toggle("active", b.dataset.lighting === state.lighting));

    $("#keyboardArea").hidden = state.device !== "keyboard";
    $("#logoArea").hidden = state.device !== "logo";
    $$("#areaDevice button").forEach((b) => b.classList.toggle("active", b.dataset.device === state.device));

    const effectiveStyle = forcedStatic ? "Static" : state.areaStyle;
    $$("#areaMode button").forEach((b) => {
      b.classList.toggle("active", b.dataset.style === effectiveStyle);
      b.disabled = forcedStatic && b.dataset.style === "Dynamic";
    });
    $("#staticArea").hidden = effectiveStyle !== "Static";
    $("#dynamicArea").hidden = effectiveStyle !== "Dynamic";

    $$("#zones input[type=color]").forEach((inp) => { inp.disabled = forcedStatic; });
    $$(".zone-actions button").forEach((b) => { b.disabled = forcedStatic; });
    $$("#zones .zone").forEach((el, idx) => {
      el.style.setProperty("--zone", state.zones[idx]);
      el.querySelector("input").value = state.zones[idx];
    });

    $$("#syncSourceSeg button").forEach((b) => b.classList.toggle("active", b.dataset.sync === state.syncSource));
    $("#screenOptions").hidden = state.syncSource !== "screen";
    $("#soundOptions").hidden = state.syncSource !== "sound";
    $("#followRow").hidden = state.syncSource === "off";
    $("#pulse").checked = state.pulse;
    $("#floorCtl").hidden = !(state.syncSource === "screen" && state.pulse);
    $("#floor").value = state.floor;
    $("#floorValue").textContent = `${state.floor}%`;
    $("#saturation").value = state.saturation;
    $("#saturationValue").textContent = `${state.saturation}%`;
    $("#soundMode").value = state.soundMode;
    $("#sensitivity").value = state.sensitivity;
    $("#sensitivityValue").textContent = String(state.sensitivity);
    $("#follow").value = state.follow;
    $("#blinkOnMode").checked = state.blinkOnMode;

    const showAudio = state.syncSource === "sound" || (state.syncSource === "screen" && state.pulse);
    $("#audioDeck").hidden = !showAudio;
    $("#vibeStrip").hidden = !(state.syncSource === "sound" && state.soundMode === "Vibe");
    $("#beatTrack").value = state.track;

    const acBtn = $("#powerSourceBtn");
    if (acBtn) {
      acBtn.classList.toggle("is-battery", !state.acPower);
      $("#powerSourceText").textContent = state.acPower ? "AC" : "DC";
      $("#powerSourceIcon use")?.setAttribute("href", state.acPower ? "#i-bolt" : "#i-battery");
    }
    const ledAc = $("#ledAc");
    if (ledAc) {
      ledAc.innerHTML = `<i class="led-dot ${state.acPower ? "is-on" : "is-batt"}"></i>${state.acPower ? (state.battLimit ? "AC · 80%" : "AC") : "BATT"}`;
    }

    $("#modeKeyText").textContent = mode.name;
    $("#appModeText").textContent = mode.name;
    $("#stageModeLabel").textContent = mode.name.toUpperCase();
    $("#asbMode").textContent = mode.name;
    $("#modePowerHint").textContent = state.acPower ? (mode.tgp ? `AC · ${mode.tgp} W TGP` : "AC · Auto") : "Battery · Eco cap";
    $("#whisperBadge").hidden = !mode.whisper;

    $$("#dashModes button").forEach((btn) => {
      const i = Number(btn.dataset.mode);
      const m = MODES[i];
      btn.disabled = (m.batteryOnly && state.acPower) || (m.acOnly && !state.acPower);
      btn.classList.toggle("active", i === state.mode);
    });

    $$("#workload button").forEach((b) => b.classList.toggle("active", b.dataset.load === state.workload));
    $$("#fanMode button").forEach((b) => b.classList.toggle("active", b.dataset.fan === state.fanMode));
    $("#coolBoost").checked = state.coolBoost;
    $("#coolBoostRow").hidden = state.fanMode !== "auto";
    $("#fanHint").textContent = state.fanMode === "max" ? "Full 5 400 RPM" : state.fanMode === "custom" ? "Manual targets" : state.coolBoost ? "Auto + CoolBoost" : "Auto curve";
    $("#customFans").hidden = state.fanMode !== "custom";
    $("#cpuFan").value = state.cpuFan;
    $("#cpuFanValue").textContent = `${state.cpuFan}%`;
    $("#gpuFan").value = state.gpuFan;
    $("#gpuFanValue").textContent = `${state.gpuFan}%`;
    $("#refreshRate").value = String(state.refresh);
    $("#trueHarmony").value = state.trueHarmony;
    $("#screenModeTag").textContent = `LIVE DISPLAY · ${state.refresh} HZ`;

    $("#manageCpu").checked = state.manageCpu;
    $("#cpuTuningBox").classList.toggle("is-locked", !state.manageCpu);
    $("#cpuPpt").disabled = !state.manageCpu;
    $("#cpuBoost").disabled = !state.manageCpu;
    $("#cpuPpt").value = state.cpuPpt;
    $("#cpuPptValue").textContent = `${state.cpuPpt} W`;
    $("#cpuBoost").value = state.cpuBoost;

    $("#gpuOwn").checked = state.gpuOwn;
    $("#gpuTuningBox").classList.toggle("is-locked", !state.gpuOwn);
    ["#gpuCoreSlider", "#gpuMemSlider", "#gpuThermCap"].forEach((id) => { $(id).disabled = !state.gpuOwn; });
    $("#gpuCoreSlider").value = state.gpuCoreOffset;
    $("#gpuCoreSliderVal").textContent = `+${state.gpuCoreOffset} MHz`;
    $("#gpuCoreOff").textContent = `+${state.gpuCoreOffset} offset`;
    $("#gpuMemSlider").value = state.gpuMemOffset;
    $("#gpuMemSliderVal").textContent = `+${state.gpuMemOffset} MHz`;
    $("#gpuMemOff").textContent = `+${state.gpuMemOffset} offset`;
    $("#gpuThermCap").value = state.gpuThermCap;
    $("#gpuThermCapVal").textContent = `${state.gpuThermCap} °C`;

    $("#simHud").hidden = !state.hudVisible;
    $("#simHud").dataset.design = state.hudDesign;
    $("#setupHudToggle").checked = state.hudVisible;
    $("#hudDesignSelect").value = state.hudDesign;
    $("#toggleHudBtn").classList.toggle("is-active", state.hudVisible);
    $("#toggleHudBtn").setAttribute("aria-pressed", String(state.hudVisible));

    $("#setupOsdToggle").checked = state.osdEnabled;
    $("#winLockToggle").checked = state.winLock;
    $("#touchpadToggle").checked = state.touchpadEnabled;
    $("#battLimitToggle").checked = state.battLimit;
    $("#backlightTimeout").value = String(state.backlightTimeout);

    $("#ledWinLock").hidden = !state.winLock;
    $("#laptopPad").classList.toggle("is-disabled", !state.touchpadEnabled);
    $("#padStatus").hidden = state.touchpadEnabled;

    const pauseBtn = $("#screenPauseBtn");
    if (pauseBtn) {
      pauseBtn.textContent = state.screenPaused ? "▶" : "⏸";
      pauseBtn.classList.toggle("active", state.screenPaused);
      pauseBtn.setAttribute("aria-pressed", String(state.screenPaused));
    }

    $$(".sim-quick button").forEach((b) => b.classList.toggle("is-active", b.dataset.preset === state.activePreset));

    [
      "#globalBrightness", "#globalSpeed", "#logoBrightness", "#logoSpeed",
      "#areaBrightness", "#areaBrightnessDynamic", "#areaSpeed", "#floor",
      "#saturation", "#sensitivity", "#cpuFan", "#gpuFan",
      "#cpuPpt", "#gpuCoreSlider", "#gpuMemSlider", "#gpuThermCap",
    ].forEach((id) => fillRange($(id)));

    syncSwatches();
    if (state.activeTab === "scenes") renderScenes();
    renderTelemetry();
    lastLogoKey = "";
    markKbDirty();
    logoDirty = true;
  }

  function syncSwatches() {
    $$("#globalSwatches .swatch").forEach((s) => s.classList.toggle("active", s.dataset.colour === state.global.color));
    $$("#logowatches .swatch").forEach((s) => s.classList.toggle("active", s.dataset.colour === state.logo.color));
  }

  function buildSwatches(container, list, onPick, isAccent = false) {
    if (!container) return;
    container.innerHTML = "";
    list.forEach((item, idx) => {
      const hex = isAccent ? item.accent : item;
      const btn = document.createElement("button");
      btn.type = "button";
      btn.className = "swatch";
      btn.dataset.colour = hex;
      btn.style.background = hex;
      btn.title = isAccent ? item.name : hex;
      btn.setAttribute("aria-label", `Use ${isAccent ? item.name : hex}`);
      btn.addEventListener("click", () => onPick(isAccent ? idx : hex));
      container.appendChild(btn);
    });
  }

  function buildZones() {
    const zones = $("#zones");
    if (!zones) return;
    zones.innerHTML = "";
    state.zones.forEach((colour, index) => {
      const label = document.createElement("label");
      label.className = "zone";
      label.style.setProperty("--zone", colour);
      label.dataset.zone = String(index);

      const input = document.createElement("input");
      input.type = "color";
      input.value = colour;
      input.setAttribute("aria-label", `Zone ${index + 1} colour`);

      const dot = document.createElement("span");
      dot.className = "zone-dot";

      const small = document.createElement("small");
      small.textContent = `Z${index + 1}`;

      label.append(input, dot, small);
      zones.appendChild(label);

      input.addEventListener("input", () => {
        state.zones[index] = input.value;
        label.style.setProperty("--zone", input.value);
        state.activePreset = null;
        markKbDirty();
      });

      label.addEventListener("click", () => selectZone(index, false));
    });
  }

  /* -------------------------------- Scenes ------------------------------- */

  function sceneMatchesCurrent(sc) {
    if (sc.mode !== state.mode) return false;
    if (sc.fanMode !== state.fanMode) return false;
    if (sc.refresh && sc.refresh !== state.refresh) return false;
    if (sc.syncSource && sc.syncSource !== state.syncSource) return false;
    return true;
  }

  function applySceneBundle(sc) {
    state.activeSceneId = sc.id;
    state.activePreset = null;
    if (sc.mode === 4 && !state.acPower) state.acPower = true;
    if (sc.mode === 0 && state.acPower) state.acPower = false;
    setMode(sc.mode, true, false);
    state.fanMode = sc.fanMode || "auto";
    state.coolBoost = Boolean(sc.coolBoost);
    if (sc.refresh) state.refresh = sc.refresh;
    if (sc.cpuBoost) state.cpuBoost = sc.cpuBoost;
    if (sc.workload) state.workload = sc.workload;
    if (sc.syncSource) setSyncSource(sc.syncSource);
    showOsd(sc.name.toUpperCase(), "SCENE APPLIED", MODES[state.mode].color);
    syncControls();
  }

  function renderScenes() {
    const list = $("#sceneList");
    if (!list) return;
    list.innerHTML = "";

    const activeObj = state.scenes.find((s) => s.id === state.activeSceneId);
    setMetric("activeSceneBadge", activeObj ? activeObj.name : "Custom");

    state.scenes.forEach((sc) => {
      const isSelected = sc.id === state.activeSceneId;
      const matches = isSelected && sceneMatchesCurrent(sc);

      const card = document.createElement("div");
      card.className = `scene-card${isSelected ? " is-active" : ""}`;

      const head = document.createElement("div");
      head.className = "scene-card-head";
      const title = document.createElement("b");
      title.textContent = sc.name;

      const btn = document.createElement("button");
      btn.type = "button";
      btn.className = `scene-apply-btn${matches ? " is-applied" : ""}`;
      btn.textContent = matches ? "Applied" : isSelected ? "Re-apply" : "Apply";
      btn.disabled = matches;
      btn.addEventListener("click", () => applySceneBundle(sc));

      head.append(title, btn);

      const desc = document.createElement("div");
      desc.className = "scene-desc";
      desc.textContent = sc.desc;

      const tags = document.createElement("div");
      tags.className = "scene-tags";
      [
        MODES[sc.mode].name,
        sc.fanMode === "max" ? "Max fans" : sc.fanMode === "custom" ? "Custom fans" : sc.coolBoost ? "Auto + CoolBoost" : "Auto fans",
        sc.refresh ? `${sc.refresh} Hz` : null,
        sc.syncSource === "screen" ? "Screen sync" : sc.syncSource === "sound" ? "Sound sync" : null,
      ].filter(Boolean).forEach((t) => {
        const sp = document.createElement("span");
        sp.textContent = t;
        tags.appendChild(sp);
      });

      card.append(head, desc, tags);
      list.appendChild(card);
    });
  }

  /* --------------------------- Actions & Presets ------------------------- */

  function setSyncSource(source) {
    state.syncSource = source;
    if (source !== "sound") resetVibe();
    if (source === "off" && Audio.playing) {
      Audio.stop();
      updateBeatButtons();
    }
    syncControls();
  }

  function setMode(index, withFlash = true, withOsd = true) {
    const valid = clamp(index, 0, MODES.length - 1);
    const candidate = MODES[valid];
    if ((candidate.batteryOnly && state.acPower) || (candidate.acOnly && !state.acPower)) return;

    state.mode = valid;
    if (withFlash && state.blinkOnMode) {
      flash = { until: performance.now() + 950, rgb: hexToRgb(candidate.color) };
    }
    if (withOsd) showOsd(candidate.name.toUpperCase(), "POWER MODE", candidate.color);
    syncControls();
  }

  function cycleMode() {
    for (let step = 1; step <= MODES.length; step++) {
      const next = (state.mode + step) % MODES.length;
      const m = MODES[next];
      if ((m.batteryOnly && state.acPower) || (m.acOnly && !state.acPower)) continue;
      setMode(next, true, true);
      return;
    }
  }

  function togglePowerSource() {
    state.acPower = !state.acPower;
    if (!state.acPower && state.mode === 4) state.mode = 2;
    if (state.acPower && state.mode === 0) state.mode = 2;
    showOsd(state.acPower ? "AC ADAPTER" : "BATTERY POWER", state.acPower ? "TURBO UNLOCKED" : "ECO AVAILABLE", state.acPower ? "#10b981" : "#f59e0b");
    syncControls();
  }

  function updateBeatButtons() {
    const btn = $("#beatBtn");
    if (btn) {
      btn.textContent = Audio.playing ? "■ Stop demo track" : "▶ Play demo track";
      btn.classList.toggle("playing", Audio.playing);
    }
    const muteBtn = $("#muteBtn");
    if (muteBtn) {
      muteBtn.classList.toggle("is-active", state.muted);
      muteBtn.setAttribute("aria-pressed", String(state.muted));
      $("#muteIcon use")?.setAttribute("href", state.muted ? "#i-volume-mute" : "#i-volume");
    }
    const micBtn = $("#micBtn");
    if (micBtn) {
      micBtn.classList.toggle("is-mic-live", Audio.micActive);
      micBtn.setAttribute("aria-pressed", String(Audio.micActive));
    }
  }

  async function toggleBeat() {
    if (Audio.playing) {
      Audio.stop();
      updateBeatButtons();
      return;
    }
    const started = await Audio.start();
    if (started) {
      if (state.syncSource === "off") setSyncSource("sound");
      updateBeatButtons();
    }
  }

  function applyPreset(name) {
    state.activePreset = name === "reset" ? null : name;

    if (name === "screen") {
      switchTab("light");
      setHwView("deck");
      state.screenPaused = false;
      setScene(2);
      state.pulse = false;
      state.saturation = 130;
      setSyncSource("screen");
      showOsd("SCREEN SYNC", "LIVE 4-ZONE SAMPLING", "#00e5ff");
    } else if (name === "sound") {
      switchTab("light");
      setHwView("deck");
      state.soundMode = "Spectrum";
      setSyncSource("sound");
      Audio.start().then((ok) => { if (ok) updateBeatButtons(); });
      showOsd("SOUND SYNC", "SPECTRUM · WEB AUDIO", "#b388ff");
    } else if (name === "hybrid") {
      switchTab("light");
      setHwView("deck");
      state.screenPaused = false;
      setScene(0);
      state.pulse = true;
      state.floor = 2;
      state.saturation = 145;
      setSyncSource("screen");
      Audio.start().then((ok) => { if (ok) updateBeatButtons(); });
      showOsd("SCREEN + BEAT", "HYBRID SYNC", "#ff5c8a");
    } else if (name === "zones") {
      switchTab("light");
      setHwView("deck");
      setSyncSource("off");
      state.lighting = "area";
      state.device = "keyboard";
      state.areaStyle = "Static";
      state.zones = ["#ff5c8a", "#b388ff", "#00e5ff", "#10b981"];
      buildZones();
      if (state.renderMode === "3d" && api3d) api3d.setCamera("top");
      showOsd("4-ZONE SPLIT", "AREA STATIC PRESET", "#b388ff");
    } else if (name === "gaming") {
      switchTab("dash");
      setHwView("deck");
      state.acPower = true;
      state.workload = "gaming";
      state.hudVisible = true;
      setScene(3);
      setMode(4, true, false);
      state.fanMode = "max";
      state.gpuOwn = true;
      state.gpuCoreOffset = 150;
      state.gpuMemOffset = 500;
      if (state.renderMode === "3d" && api3d) api3d.setCamera("pov");
      showOsd("TURBO GAMING", "115 W TGP · MAX FANS", "#b388ff");
    } else if (name === "reset") {
      state.lighting = "global";
      state.device = "keyboard";
      state.areaStyle = "Static";
      state.areaDir = "right";
      state.selectedZone = -1;
      state.screenPaused = false;
      state.global = { effect: "Static", color: "#b388ff", brightness: 100, speed: 3 };
      state.logo = { effect: "Static", color: "#b388ff", brightness: 100, speed: 3 };
      state.lastGlobalLogo = { ...state.global };
      state.zones = ["#b388ff", "#4f8dff", "#00e5ff", "#ff5c8a"];
      state.areaEffect = "Breathing";
      state.areaSpeed = 4;
      state.areaBrightness = 100;
      state.syncSource = "off";
      state.pulse = false;
      state.floor = 0;
      state.saturation = 100;
      state.soundMode = "Spectrum";
      state.sensitivity = 4;
      state.follow = "both";
      state.blinkOnMode = true;
      state.acPower = true;
      state.mode = 3;
      state.workload = "office";
      state.fanMode = "auto";
      state.coolBoost = false;
      state.refresh = 165;
      state.cpuFan = 45;
      state.gpuFan = 45;
      state.manageCpu = true;
      state.cpuPpt = 54;
      state.cpuBoost = "Aggressive";
      state.gpuOwn = false;
      state.gpuCoreOffset = 0;
      state.gpuMemOffset = 0;
      state.gpuThermCap = 87;
      state.winLock = false;
      state.touchpadEnabled = true;
      state.hudVisible = true;
      state.hudDesign = "nitro";
      state.activeSceneId = null;
      thermal.cpu = 48;
      thermal.gpu = 41;
      thermal.cpuRpm = 1200;
      thermal.gpuRpm = 1100;
      Audio.stop();
      Audio.stopMic();
      updateBeatButtons();
      buildZones();
      setScene(0);
      setHwView("deck");
      if (state.renderMode === "3d" && api3d) api3d.setCamera("desk");
      applyAccent(0);
      showOsd("SIMULATOR RESET", "DEFAULT AN16S-61 STATE", "#b388ff");
    }

    syncControls();
  }

  /* --------------------------------- Wire -------------------------------- */

  function init() {
    cacheDom();
    Keyboard.init();
    buildZones();
    Screen.init();

    buildSwatches($("#globalSwatches"), PALETTE, (colour) => {
      state.global.color = colour;
      if (LOGO_SUPPORTED_EFFECTS.has(state.global.effect)) state.lastGlobalLogo = { ...state.global };
      state.activePreset = null;
      syncControls();
    });

    buildSwatches($("#logowatches"), PALETTE, (colour) => {
      state.logo.color = colour;
      syncControls();
    });

    buildSwatches($("#accentSwatches"), ACCENTS, (idx) => applyAccent(idx), true);

    $$("[data-hw-view]").forEach((btn) => btn.addEventListener("click", () => setHwView(btn.dataset.hwView)));
    $$("#renderModeTabs button").forEach((btn) => btn.addEventListener("click", () => setRenderMode(btn.dataset.renderMode)));
    $("#lidPreviewPip").addEventListener("click", () => {
      if (state.renderMode === "3d" && api3d) api3d.setCamera("lid");
      else setHwView("lid");
    });

    $("#toggleHudBtn").addEventListener("click", () => { state.hudVisible = !state.hudVisible; syncControls(); });

    $("#toggleDarkRoomBtn").addEventListener("click", () => {
      state.ambient = state.ambient === "dark" ? "studio" : "dark";
      $("#laptopArea").dataset.ambient = state.ambient;
      $("#toggleDarkRoomBtn").classList.toggle("is-active", state.ambient === "dark");
      $("#toggleDarkRoomBtn").setAttribute("aria-pressed", String(state.ambient === "dark"));
      markKbDirty();
    });

    $("#screenPauseBtn").addEventListener("click", () => {
      state.screenPaused = !state.screenPaused;
      syncControls();
    });

    $$(".app-tabs button").forEach((btn) => btn.addEventListener("click", () => switchTab(btn.dataset.tab)));

    $("#powerSourceBtn").addEventListener("click", togglePowerSource);
    $("#modeKey").addEventListener("click", cycleMode);
    $("#appMode").addEventListener("click", cycleMode);
    $("#laptopPad").addEventListener("click", () => {
      state.touchpadEnabled = !state.touchpadEnabled;
      showOsd("TOUCHPAD", state.touchpadEnabled ? "ENABLED" : "DISABLED", state.touchpadEnabled ? "#10b981" : "#ef2b3f");
      syncControls();
    });

    DOM.kbZoneGuides.forEach((btn) => {
      btn.addEventListener("click", () => {
        const z = Number(btn.dataset.pickZone);
        switchTab("light");
        if (state.syncSource === "screen") setSyncSource("off");
        state.lighting = "area";
        state.device = "keyboard";
        state.areaStyle = "Static";
        syncControls();
        selectZone(z, true);
      });
    });

    $$("#lightingTabs button").forEach((b) => b.addEventListener("click", () => { state.lighting = b.dataset.lighting; state.selectedZone = -1; syncControls(); }));
    $$("#areaDevice button").forEach((b) => b.addEventListener("click", () => {
      state.device = b.dataset.device;
      if (state.renderMode === "3d" && api3d && state.device === "logo") api3d.setCamera("lid");
      syncControls();
    }));
    $$("#areaMode button").forEach((b) => b.addEventListener("click", () => { if (!b.disabled) { state.areaStyle = b.dataset.style; syncControls(); } }));
    $$("#areaDir button").forEach((b) => b.addEventListener("click", () => { state.areaDir = b.dataset.dir; syncControls(); }));

    $("#globalEffect").addEventListener("change", (e) => {
      state.global.effect = e.target.value;
      if (LOGO_SUPPORTED_EFFECTS.has(state.global.effect)) state.lastGlobalLogo = { ...state.global };
      syncControls();
    });
    $("#globalColor").addEventListener("input", (e) => {
      state.global.color = e.target.value;
      if (LOGO_SUPPORTED_EFFECTS.has(state.global.effect)) state.lastGlobalLogo = { ...state.global };
      syncControls();
    });
    $("#globalBrightness").addEventListener("input", (e) => {
      state.global.brightness = Number(e.target.value);
      if (LOGO_SUPPORTED_EFFECTS.has(state.global.effect)) state.lastGlobalLogo = { ...state.global };
      $("#globalBrightnessValue").textContent = `${state.global.brightness}%`;
      fillRange(e.target);
      markKbDirty(); logoDirty = true;
    });
    $("#globalSpeed").addEventListener("input", (e) => {
      state.global.speed = Number(e.target.value);
      if (LOGO_SUPPORTED_EFFECTS.has(state.global.effect)) state.lastGlobalLogo = { ...state.global };
      $("#globalSpeedValue").textContent = String(state.global.speed);
      fillRange(e.target);
    });

    $("#zoneSyncAll").addEventListener("click", () => { state.zones = [state.zones[0], state.zones[0], state.zones[0], state.zones[0]]; syncControls(); });
    $("#zoneGradient").addEventListener("click", () => { state.zones = ["#7c3aed", "#b388ff", "#4f8dff", "#00e5ff"]; syncControls(); });
    $("#zoneCyber").addEventListener("click", () => { state.zones = ["#ef2b3f", "#ff5c8a", "#b388ff", "#00e5ff"]; syncControls(); });

    $("#areaEffect").addEventListener("change", (e) => { state.areaEffect = e.target.value; markKbDirty(); });
    $("#areaSpeed").addEventListener("input", (e) => { state.areaSpeed = Number(e.target.value); $("#areaSpeedValue").textContent = String(state.areaSpeed); fillRange(e.target); });
    ["#areaBrightness", "#areaBrightnessDynamic"].forEach((id) => {
      $(id).addEventListener("input", (e) => { state.areaBrightness = Number(e.target.value); syncControls(); });
    });

    $("#logoEffect").addEventListener("change", (e) => { state.logo.effect = e.target.value; syncControls(); });
    $("#logoColor").addEventListener("input", (e) => { state.logo.color = e.target.value; syncControls(); });
    $("#logoBrightness").addEventListener("input", (e) => {
      state.logo.brightness = Number(e.target.value);
      $("#logoBrightnessValue").textContent = `${state.logo.brightness}%`;
      fillRange(e.target);
      lastLogoKey = ""; logoDirty = true;
    });
    $("#logoSpeed").addEventListener("input", (e) => { state.logo.speed = Number(e.target.value); $("#logoSpeedValue").textContent = String(state.logo.speed); fillRange(e.target); });

    $$("#syncSourceSeg button").forEach((b) => b.addEventListener("click", () => { state.activePreset = null; setSyncSource(b.dataset.sync); }));
    $("#pulse").addEventListener("change", (e) => { state.pulse = e.target.checked; syncControls(); });
    $("#floor").addEventListener("input", (e) => { state.floor = Number(e.target.value); $("#floorValue").textContent = `${state.floor}%`; fillRange(e.target); });
    $("#saturation").addEventListener("input", (e) => { state.saturation = Number(e.target.value); $("#saturationValue").textContent = `${state.saturation}%`; fillRange(e.target); barsCache = ""; markKbDirty(); });
    $("#soundMode").addEventListener("change", (e) => { state.soundMode = e.target.value; resetVibe(); syncControls(); });
    $("#sensitivity").addEventListener("input", (e) => { state.sensitivity = Number(e.target.value); $("#sensitivityValue").textContent = String(state.sensitivity); fillRange(e.target); });
    $("#follow").addEventListener("change", (e) => { state.follow = e.target.value; syncControls(); });
    $("#blinkOnMode").addEventListener("change", (e) => { state.blinkOnMode = e.target.checked; });

    $("#beatBtn").addEventListener("click", toggleBeat);
    $("#beatTrack").addEventListener("change", (e) => { state.track = e.target.value; });
    $("#muteBtn").addEventListener("click", () => { Audio.setMuted(!state.muted); updateBeatButtons(); });
    $("#micBtn").addEventListener("click", () => { Audio.toggleMic().then(updateBeatButtons); });

    $$("#dashModes button").forEach((b) => b.addEventListener("click", () => setMode(Number(b.dataset.mode), true, true)));
    $$("#workload button").forEach((b) => b.addEventListener("click", () => { state.workload = b.dataset.load; syncControls(); }));
    $$("#fanMode button").forEach((b) => b.addEventListener("click", () => { state.fanMode = b.dataset.fan; syncControls(); }));
    $("#coolBoost").addEventListener("change", (e) => { state.coolBoost = e.target.checked; syncControls(); });
    $("#refreshRate").addEventListener("change", (e) => { state.refresh = Number(e.target.value); syncControls(); });
    $("#trueHarmony").addEventListener("change", (e) => { state.trueHarmony = e.target.value; showOsd(`TRUEHARMONY · ${state.trueHarmony.toUpperCase()}`, "AUDIO PRESET", "#00e5ff"); });
    ["#cpuFan", "#gpuFan"].forEach((id) => {
      $(id).addEventListener("input", (e) => {
        const v = Number(e.target.value);
        if (id === "#cpuFan") state.cpuFan = v; else state.gpuFan = v;
        $(`${id}Value`).textContent = `${v}%`;
        fillRange(e.target);
      });
    });

    $("#manageCpu").addEventListener("change", (e) => { state.manageCpu = e.target.checked; syncControls(); });
    $("#cpuPpt").addEventListener("input", (e) => { state.cpuPpt = Number(e.target.value); $("#cpuPptValue").textContent = `${state.cpuPpt} W`; fillRange(e.target); });
    $("#cpuBoost").addEventListener("change", (e) => { state.cpuBoost = e.target.value; syncControls(); });
    $("#gpuOwn").addEventListener("change", (e) => { state.gpuOwn = e.target.checked; syncControls(); });
    $("#gpuCoreSlider").addEventListener("input", (e) => { state.gpuCoreOffset = Number(e.target.value); syncControls(); });
    $("#gpuMemSlider").addEventListener("input", (e) => { state.gpuMemOffset = Number(e.target.value); syncControls(); });
    $("#gpuThermCap").addEventListener("input", (e) => { state.gpuThermCap = Number(e.target.value); syncControls(); });

    $("#saveSceneBtn").addEventListener("click", () => {
      const n = state.scenes.length + 1;
      const snap = {
        id: `custom-${Date.now()}`,
        name: `Custom scene #${n}`,
        desc: `Snapshot of ${MODES[state.mode].name} · ${state.refresh} Hz`,
        mode: state.mode,
        fanMode: state.fanMode,
        coolBoost: state.coolBoost,
        refresh: state.refresh,
        cpuBoost: state.cpuBoost,
        syncSource: state.syncSource !== "off" ? state.syncSource : undefined,
      };
      state.scenes.push(snap);
      state.activeSceneId = snap.id;
      renderScenes();
      showOsd(snap.name.toUpperCase(), "SCENE SAVED", ACCENTS[state.accentIndex].accent);
    });

    $("#setupHudToggle").addEventListener("change", (e) => { state.hudVisible = e.target.checked; syncControls(); });
    $("#hudDesignSelect").addEventListener("change", (e) => { state.hudDesign = e.target.value; syncControls(); });
    $("#setupOsdToggle").addEventListener("change", (e) => { state.osdEnabled = e.target.checked; });
    $("#winLockToggle").addEventListener("change", (e) => {
      state.winLock = e.target.checked;
      showOsd("WINDOWS KEY", state.winLock ? "LOCKED" : "UNLOCKED", state.winLock ? "#ef2b3f" : "#10b981");
      syncControls();
    });
    $("#touchpadToggle").addEventListener("change", (e) => {
      state.touchpadEnabled = e.target.checked;
      showOsd("TOUCHPAD", state.touchpadEnabled ? "ENABLED" : "DISABLED", state.touchpadEnabled ? "#10b981" : "#ef2b3f");
      syncControls();
    });
    $("#battLimitToggle").addEventListener("change", (e) => { state.battLimit = e.target.checked; syncControls(); });
    $("#backlightTimeout").addEventListener("change", (e) => { state.backlightTimeout = Number(e.target.value); });

    $$(".sim-quick button").forEach((b) => {
      b.addEventListener("click", () => {
        applyPreset(b.dataset.preset);
        $("#appBody")?.scrollTo?.({ top: 0 });
      });
    });
    $$("#screenScenes button[data-scene]").forEach((b) => {
      b.addEventListener("click", () => setScene(Number(b.dataset.scene)));
    });

    window.addEventListener("keydown", (e) => {
      const tag = document.activeElement?.tagName;
      if (tag === "INPUT" || tag === "SELECT" || tag === "TEXTAREA") return;
      const k = Keyboard.byCode.get(e.code);
      if (k) Keyboard.triggerPress(k);
    });
    window.addEventListener("keyup", (e) => {
      const k = Keyboard.byCode.get(e.code);
      if (k && k.pressed) { k.pressed = false; markKbDirty(); }
    });

    document.addEventListener("visibilitychange", () => {
      if (document.hidden) {
        stopLoop();
        if (Audio.playing) { Audio.stop(); updateBeatButtons(); }
      } else {
        startLoop();
      }
    });

    applyAccent(0);
    setScene(0);
    setHwView("deck");
    syncControls();
    updateBeatButtons();
    startLoop();
    simReady = true;
    while (readyCallbacks.length) {
      const cb = readyCallbacks.shift();
      try { cb(); } catch (err) { console.error("3D init callback failed:", err); }
    }

    if (window.location.protocol === "file:") {
      const render3dBtn = $("#renderModeTabs button[data-render-mode='3d']");
      if (render3dBtn) {
        render3dBtn.disabled = true;
        render3dBtn.title = "Serve over http://localhost for 3D (browsers block ES modules on file://)";
      }
      setRenderMode("2d");
    } else if (!api3d) {
      window.setTimeout(() => {
        if (!api3d) setRenderMode("2d");
      }, 1500);
    }
  }

  /* ----------------------- Public Bridge for 3D Stage -------------------- */

  window.NitrousSim = {
    state,
    revs,
    liveLogo,
    get liveZoneRgb() { return liveZoneRgb; },
    MODES,
    ACCENTS,
    whenReady(cb) {
      if (simReady) cb();
      else readyCallbacks.push(cb);
    },
    getScreenCanvas: () => Screen.canvas,
    getKeyboardCanvas: () => Keyboard.canvas,
    getKeyboardGlowCanvas: () => Keyboard.glowCanvas,
    getKeys: () => ({ keys: Keyboard.keys, w: Keyboard.w, h: Keyboard.h }),
    setScreenPointer(u, v, click = false) {
      Screen.pointer.x = clamp01(u);
      Screen.pointer.y = clamp01(v);
      Screen.pointer.active = true;
      if (click) {
        if (state.scene !== 4 && state.scene !== 5) setScene(4);
        Screen.pointer.hue = (Screen.pointer.hue + 48) % 360;
      }
      screenDirty = true;
    },
    releaseScreenPointer() {
      Screen.pointer.active = false;
    },
    pressKeyIndex(idx) {
      const k = Keyboard.keys[idx];
      if (!k) return;
      Keyboard.triggerPress(k);
      if (k.code === "NitroKey") {
        switchTab("dash");
        showOsd("NITROUS DASHBOARD", "NITRO KEY", MODES[state.mode].color);
        return;
      }
      if (k.code === "MetaLeft" && state.winLock) {
        showOsd("WINDOWS KEY", "LOCKED BY FIRMWARE", "#ef2b3f");
        return;
      }
      if (state.activeTab === "light" && state.lighting === "area" && state.device === "keyboard" && state.areaStyle === "Static" && state.syncSource !== "screen") {
        selectZone(k.zone, true);
      }
    },
    releaseKeys() {
      let changed = false;
      for (let i = 0; i < Keyboard.keys.length; i++) {
        if (Keyboard.keys[i].pressed) { Keyboard.keys[i].pressed = false; changed = true; }
      }
      if (changed) markKbDirty();
    },
    cycleMode,
    toggleTouchpad() {
      state.touchpadEnabled = !state.touchpadEnabled;
      showOsd("TOUCHPAD", state.touchpadEnabled ? "ENABLED" : "DISABLED", state.touchpadEnabled ? "#10b981" : "#ef2b3f");
      syncControls();
    },
    setRenderMode,
    markAllDirty,
    showOsd,
    attach3D(api) {
      api3d = api;
      setRenderMode("3d");
    },
  };

  /* ----------------------- 30 FPS Capped Render Loop --------------------- */

  let rafId = 0;
  let lastTick = 0;
  let lastSim = 0;

  function startLoop() {
    if (rafId) return;
    lastTick = 0;
    lastSim = performance.now();
    rafId = requestAnimationFrame(frame);
  }

  function stopLoop() {
    if (!rafId) return;
    cancelAnimationFrame(rafId);
    rafId = 0;
  }

  function frame(now) {
    rafId = requestAnimationFrame(frame);
    if (now - lastTick < FRAME_MS - 1.5) return;
    const dt = Math.min(0.1, Math.max(0.001, (now - lastSim) / 1000));
    lastTick = now;
    lastSim = now;
    updateThermal(dt);
    paint(now / 1000, dt, now);
  }

  if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", init, { once: true });
  } else {
    init();
  }
})();
