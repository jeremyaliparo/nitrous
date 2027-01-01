/* ==========================================================================
   Nitrous Studio 3D Stage — Machined Acer Nitro 16S (AN16S-61)
   Self-hosted Three.js 0.169.0 (MIT) — zero CDN, zero external HDRI.
   - Two-piece chamfered unibody chassis with inset rear thermal shelf
   - 24 instanced heatsink cooling fins + 36 deck intake louvers (2 draw calls)
   - 104 sculpted matte PBT 3D keycaps + transparent laser-etched legends
   - 40x14 GPU-filtered per-key RGB diffuser underplate
   - Articulated lid with webcam lip, CNC touchpad rim, and smoked-glass logo
   - Procedural softbox PMREM studio lighting + grounded AO contact shadow
   - Adaptive loop: 60 fps interacting, 30 fps ambient, 0 renders/sec when idle
   ========================================================================== */

import * as THREE from "./vendor/three.module.min.js";

const DEG = Math.PI / 180;
const clamp = (v, lo, hi) => (v < lo ? lo : v > hi ? hi : v);

const CAM_PRESETS = {
  desk: { theta: 0.42, phi: 1.07, radius: 6.45, target: [0, 1.02, -0.18] },
  pov: { theta: 0.0, phi: 1.02, radius: 6.25, target: [0, 1.08, -0.22] },
  lid: { theta: Math.PI + 0.24, phi: 1.27, radius: 5.95, target: [0, 1.04, -0.82] },
  side: { theta: 1.48, phi: 1.33, radius: 6.2, target: [0, 0.92, -0.16] },
  top: { theta: 0.0, phi: 0.2, radius: 5.35, target: [0, 0.12, 0.08] },
};

function shortestAngleDelta(from, to) {
  let d = (to - from) % (Math.PI * 2);
  if (d > Math.PI) d -= Math.PI * 2;
  if (d < -Math.PI) d += Math.PI * 2;
  return d;
}

/* --------------------- Precision Geometry Builders --------------------- */

function makeRoundedRectShape(w, h, r) {
  const hw = w * 0.5;
  const hh = h * 0.5;
  const cr = Math.min(r, hw * 0.95, hh * 0.95);
  const s = new THREE.Shape();
  s.moveTo(-hw + cr, -hh);
  s.lineTo(hw - cr, -hh);
  s.quadraticCurveTo(hw, -hh, hw, -hh + cr);
  s.lineTo(hw, hh - cr);
  s.quadraticCurveTo(hw, hh, hw - cr, hh);
  s.lineTo(-hw + cr, hh);
  s.quadraticCurveTo(-hw, hh, -hw, hh - cr);
  s.lineTo(-hw, -hh + cr);
  s.quadraticCurveTo(-hw, -hh, -hw + cr, -hh);
  return s;
}

/**
 * Creates a rounded, beveled horizontal slab resting at y = 0..height, centered on X/Z.
 */
function makeExtrudedSlabY(w, d, height, radius, bevel = 0.012, bevelSegments = 3) {
  const innerH = Math.max(0.004, height - bevel * 2);
  const shape = makeRoundedRectShape(w - bevel * 2, d - bevel * 2, Math.max(0.01, radius - bevel));
  const geo = new THREE.ExtrudeGeometry(shape, {
    depth: innerH,
    bevelEnabled: true,
    bevelThickness: bevel,
    bevelSize: bevel,
    bevelSegments,
    curveSegments: 8,
  });
  geo.rotateX(-Math.PI / 2);
  geo.computeBoundingBox();
  const minY = geo.boundingBox.min.y;
  geo.translate(0, -minY, 0);
  geo.computeVertexNormals();
  return geo;
}

/**
 * Creates a rounded, beveled vertical plate spanning z = 0..-thickness, centered on X and Y = 0..height.
 */
function makeExtrudedPlateZ(w, h, thickness, radius, bevel = 0.01, bevelSegments = 3) {
  const innerD = Math.max(0.004, thickness - bevel * 2);
  const shape = makeRoundedRectShape(w - bevel * 2, h - bevel * 2, Math.max(0.01, radius - bevel));
  const geo = new THREE.ExtrudeGeometry(shape, {
    depth: innerD,
    bevelEnabled: true,
    bevelThickness: bevel,
    bevelSize: bevel,
    bevelSegments,
    curveSegments: 8,
  });
  /* Normalize planar UVs to 0..1 across front/back faces for clean brushed metal */
  const pos = geo.attributes.position;
  const uv = geo.attributes.uv;
  for (let i = 0; i < pos.count; i++) {
    uv.setXY(i, pos.getX(i) / w + 0.5, pos.getY(i) / h + 0.5);
  }
  geo.computeBoundingBox();
  const maxZ = geo.boundingBox.max.z;
  geo.translate(0, h * 0.5, -maxZ);
  geo.computeVertexNormals();
  return geo;
}

/**
 * Sculpted PBT keycap (unit 1x1x1 resting y = 0..1):
 * tapered skirt, chamfered top shoulder, flat center face so laser legends never z-fight.
 */
function createSculptedKeycapGeometry() {
  const g = new THREE.BoxGeometry(1, 1, 1, 3, 2, 3);
  const pos = g.attributes.position;
  for (let i = 0; i < pos.count; i++) {
    let x = pos.getX(i);
    let y = pos.getY(i);
    let z = pos.getZ(i);
    const yn = y + 0.5; // 0 bottom .. 1 top

    if (yn > 0.99) {
      /* Slight chamfered top shoulder rounding around edges while keeping top flat */
      const edge = Math.max(Math.abs(x) / 0.5, Math.abs(z) / 0.5);
      x *= 0.84;
      z *= 0.84;
      y = edge > 0.9 ? 0.92 : 1.0;
    } else if (yn > 0.45) {
      x *= 0.92;
      z *= 0.92;
      y = 0.54;
    } else {
      y = 0.0;
    }
    pos.setXYZ(i, x, y, z);
  }
  g.computeVertexNormals();
  return g;
}

/* --------------------- Procedural PBR Textures ------------------------- */

function makeAnodizedTextures() {
  const size = 512;
  const albedoC = document.createElement("canvas");
  const bumpC = document.createElement("canvas");
  const roughC = document.createElement("canvas");
  albedoC.width = bumpC.width = roughC.width = size;
  albedoC.height = bumpC.height = roughC.height = size;

  const actx = albedoC.getContext("2d");
  const bctx = bumpC.getContext("2d");
  const rctx = roughC.getContext("2d");

  actx.fillStyle = "#2b3347";
  actx.fillRect(0, 0, size, size);
  bctx.fillStyle = "#808080";
  bctx.fillRect(0, 0, size, size);
  rctx.fillStyle = "#686868";
  rctx.fillRect(0, 0, size, size);

  /* Fine horizontal anodized brushing */
  for (let y = 0; y < size; y++) {
    const n = (Math.sin(y * 1.9) * 0.4 + Math.random() * 0.6);
    const v = 42 + Math.floor(n * 18);
    actx.fillStyle = `rgb(${v},${v + 7},${v + 20})`;
    actx.fillRect(0, y, size, 1);

    const bv = 114 + Math.floor(n * 28);
    bctx.fillStyle = `rgb(${bv},${bv},${bv})`;
    bctx.fillRect(0, y, size, 1);

    const rv = 90 + Math.floor(n * 26);
    rctx.fillStyle = `rgb(${rv},${rv},${rv})`;
    rctx.fillRect(0, y, size, 1);
  }

  /* Subtle dual-tone satin side facets + recessed diagonal Nitro crease relief */
  actx.fillStyle = "rgba(255,255,255,0.06)";
  actx.beginPath();
  actx.moveTo(0, 0); actx.lineTo(148, 0); actx.lineTo(0, 390); actx.closePath();
  actx.fill();
  actx.beginPath();
  actx.moveTo(size, 0); actx.lineTo(size - 148, 0); actx.lineTo(size, 390); actx.closePath();
  actx.fill();

  rctx.fillStyle = "rgba(210,210,210,0.34)";
  rctx.beginPath();
  rctx.moveTo(0, 0); rctx.lineTo(148, 0); rctx.lineTo(0, 390); rctx.closePath();
  rctx.fill();
  rctx.beginPath();
  rctx.moveTo(size, 0); rctx.lineTo(size - 148, 0); rctx.lineTo(size, 390); rctx.closePath();
  rctx.fill();

  /* Recessed chamfered creases */
  [actx, bctx].forEach((ctx, idx) => {
    ctx.lineCap = "round";
    ctx.strokeStyle = idx === 0 ? "rgba(6,8,14,0.72)" : "#1f1f1f";
    ctx.lineWidth = idx === 0 ? 4 : 5;
    ctx.beginPath();
    ctx.moveTo(0, 390); ctx.lineTo(148, 0);
    ctx.moveTo(size, 390); ctx.lineTo(size - 148, 0);
    ctx.stroke();

    ctx.strokeStyle = idx === 0 ? "rgba(220,232,255,0.18)" : "#e0e0e0";
    ctx.lineWidth = 2;
    ctx.beginPath();
    ctx.moveTo(2, 392); ctx.lineTo(150, 0);
    ctx.moveTo(size - 2, 392); ctx.lineTo(size - 150, 0);
    ctx.stroke();
  });

  const albedo = new THREE.CanvasTexture(albedoC);
  albedo.colorSpace = THREE.SRGBColorSpace;
  albedo.anisotropy = 4;
  const bump = new THREE.CanvasTexture(bumpC);
  bump.anisotropy = 4;
  const rough = new THREE.CanvasTexture(roughC);
  rough.anisotropy = 4;
  return { albedo, bump, rough };
}

function makePbtGrainTexture() {
  const c = document.createElement("canvas");
  c.width = 128;
  c.height = 128;
  const ctx = c.getContext("2d");
  const img = ctx.createImageData(128, 128);
  const d = img.data;
  for (let i = 0; i < d.length; i += 4) {
    const v = 148 + Math.floor(Math.random() * 44);
    d[i] = d[i + 1] = d[i + 2] = v;
    d[i + 3] = 255;
  }
  ctx.putImageData(img, 0, 0);
  const tex = new THREE.CanvasTexture(c);
  tex.wrapS = THREE.RepeatWrapping;
  tex.wrapT = THREE.RepeatWrapping;
  tex.repeat.set(3, 3);
  return tex;
}

function makeSoftboxTexture(innerHex, outerHex = "rgba(0,0,0,0)") {
  const c = document.createElement("canvas");
  c.width = 256;
  c.height = 256;
  const ctx = c.getContext("2d");
  const rg = ctx.createRadialGradient(128, 128, 10, 128, 128, 126);
  rg.addColorStop(0, innerHex);
  rg.addColorStop(0.55, innerHex.replace(/[\d.]+\)$/, "0.35)"));
  rg.addColorStop(1, outerHex);
  ctx.fillStyle = rg;
  ctx.fillRect(0, 0, 256, 256);
  const tex = new THREE.CanvasTexture(c);
  tex.colorSpace = THREE.SRGBColorSpace;
  return tex;
}

function makeContactShadowTexture() {
  const c = document.createElement("canvas");
  c.width = 512;
  c.height = 384;
  const ctx = c.getContext("2d");
  ctx.clearRect(0, 0, 512, 384);

  /* Soft outer penumbra */
  const drawRR = (x, y, w, h, r) => {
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
  };

  for (let i = 0; i < 6; i++) {
    const pad = i * 11;
    ctx.fillStyle = `rgba(0,0,0,${(0.28 - i * 0.04).toFixed(3)})`;
    drawRR(92 - pad, 78 - pad * 0.85, 328 + pad * 2, 228 + pad * 1.7, 22 + pad * 0.5);
    ctx.fill();
  }
  /* Crisp tight AO crevice shadow under chassis */
  ctx.fillStyle = "rgba(0,0,0,0.84)";
  drawRR(100, 86, 312, 212, 16);
  ctx.fill();

  return new THREE.CanvasTexture(c);
}

function makeDeskSlateTexture() {
  const c = document.createElement("canvas");
  c.width = 512;
  c.height = 512;
  const ctx = c.getContext("2d");
  ctx.clearRect(0, 0, 512, 512);

  /* Subtle dark studio mat with refined hairline technical ticks */
  const cx = 256, cy = 256;
  const mat = ctx.createRadialGradient(cx, cy, 40, cx, cy, 248);
  mat.addColorStop(0, "rgba(22,26,38,0.55)");
  mat.addColorStop(0.65, "rgba(13,16,24,0.28)");
  mat.addColorStop(1, "rgba(8,10,16,0)");
  ctx.fillStyle = mat;
  ctx.fillRect(0, 0, 512, 512);

  ctx.strokeStyle = "rgba(255,255,255,0.038)";
  ctx.lineWidth = 1;
  ctx.beginPath();
  for (let i = 64; i < 512; i += 64) {
    ctx.moveTo(i, 36); ctx.lineTo(i, 476);
    ctx.moveTo(36, i); ctx.lineTo(476, i);
  }
  ctx.stroke();

  /* Minimal corner registration ticks */
  ctx.strokeStyle = "rgba(179,136,255,0.18)";
  ctx.lineWidth = 1.2;
  const tLen = 14;
  [[96, 128, 1, 1], [416, 128, -1, 1], [96, 384, 1, -1], [416, 384, -1, -1]].forEach(([x, y, sx, sy]) => {
    ctx.beginPath();
    ctx.moveTo(x + sx * tLen, y); ctx.lineTo(x, y); ctx.lineTo(x, y + sy * tLen);
    ctx.stroke();
  });

  ctx.globalCompositeOperation = "destination-in";
  const mask = ctx.createRadialGradient(cx, cy, 80, cx, cy, 250);
  mask.addColorStop(0, "rgba(255,255,255,1)");
  mask.addColorStop(0.7, "rgba(255,255,255,0.65)");
  mask.addColorStop(1, "rgba(255,255,255,0)");
  ctx.fillStyle = mask;
  ctx.fillRect(0, 0, 512, 512);

  const tex = new THREE.CanvasTexture(c);
  tex.colorSpace = THREE.SRGBColorSpace;
  return tex;
}

function makeTwinConduitTexture() {
  const c = document.createElement("canvas");
  c.width = 256;
  c.height = 256;
  const ctx = c.getContext("2d");
  ctx.clearRect(0, 0, 256, 256);

  ctx.strokeStyle = "#ffffff";
  ctx.lineWidth = 28;
  ctx.lineCap = "round";
  ctx.lineJoin = "round";

  ctx.beginPath();
  ctx.moveTo(54, 204);
  ctx.lineTo(54, 68);
  ctx.lineTo(158, 204);
  ctx.stroke();

  ctx.beginPath();
  ctx.moveTo(202, 52);
  ctx.lineTo(202, 188);
  ctx.lineTo(98, 52);
  ctx.stroke();

  const tex = new THREE.CanvasTexture(c);
  tex.colorSpace = THREE.SRGBColorSpace;
  tex.anisotropy = 4;
  return tex;
}

function makeGlowHaloTexture() {
  const c = document.createElement("canvas");
  c.width = 128;
  c.height = 128;
  const ctx = c.getContext("2d");
  const rg = ctx.createRadialGradient(64, 64, 4, 64, 64, 62);
  rg.addColorStop(0, "rgba(255,255,255,0.9)");
  rg.addColorStop(0.35, "rgba(255,255,255,0.28)");
  rg.addColorStop(1, "rgba(255,255,255,0)");
  ctx.fillStyle = rg;
  ctx.fillRect(0, 0, 128, 128);
  return new THREE.CanvasTexture(c);
}

function makeChinBrandTexture() {
  const c = document.createElement("canvas");
  c.width = 256;
  c.height = 36;
  const ctx = c.getContext("2d");
  ctx.clearRect(0, 0, 256, 36);
  ctx.fillStyle = "rgba(218,225,244,0.48)";
  ctx.font = '700 16px "JetBrains Mono", ui-monospace, monospace';
  ctx.textAlign = "center";
  ctx.textBaseline = "middle";
  ctx.fillText("N  I  T  R  O", 128, 19);
  const tex = new THREE.CanvasTexture(c);
  tex.colorSpace = THREE.SRGBColorSpace;
  return tex;
}

function makeScreenSheenTexture() {
  const c = document.createElement("canvas");
  c.width = 256;
  c.height = 160;
  const ctx = c.getContext("2d");
  const g = ctx.createLinearGradient(0, 0, 256, 160);
  g.addColorStop(0, "rgba(255,255,255,0.95)");
  g.addColorStop(0.28, "rgba(255,255,255,0.18)");
  g.addColorStop(0.45, "rgba(255,255,255,0)");
  g.addColorStop(1, "rgba(255,255,255,0)");
  ctx.fillStyle = g;
  ctx.fillRect(0, 0, 256, 160);
  const tex = new THREE.CanvasTexture(c);
  tex.colorSpace = THREE.SRGBColorSpace;
  return tex;
}

/* --------------------- Main 3D Initializer ----------------------------- */

function init3D() {
  const sim = window.NitrousSim;
  const canvas = document.getElementById("canvas3d");
  const container = document.getElementById("stage3d");
  const render3dBtn = document.querySelector('#renderModeTabs button[data-render-mode="3d"]');
  if (!sim || !canvas || !container) return;

  let renderer;
  try {
    renderer = new THREE.WebGLRenderer({
      canvas,
      antialias: true,
      alpha: true,
      powerPreference: "low-power",
      stencil: false,
    });
  } catch {
    if (render3dBtn) {
      render3dBtn.disabled = true;
      render3dBtn.title = "WebGL is unavailable on this browser/device — using 2D mode.";
    }
    sim.setRenderMode("2d");
    return;
  }

  renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, 1.5));
  renderer.outputColorSpace = THREE.SRGBColorSpace;
  renderer.toneMapping = THREE.ACESFilmicToneMapping;
  renderer.toneMappingExposure = 1.15;

  const scene = new THREE.Scene();

  /* Procedural Softbox Studio PMREM Environment (baked once, disposed immediately) */
  {
    const pmrem = new THREE.PMREMGenerator(renderer);
    const envScene = new THREE.Scene();
    envScene.background = new THREE.Color(0x0b0d15);

    const cardGeo = new THREE.PlaneGeometry(11, 5.5);
    const softMain = makeSoftboxTexture("rgba(244,247,255,1)");
    const softCool = makeSoftboxTexture("rgba(76,170,220,0.85)");
    const softViolet = makeSoftboxTexture("rgba(155,108,245,0.85)");
    const softRim = makeSoftboxTexture("rgba(220,232,255,0.9)");

    const topBox = new THREE.Mesh(cardGeo, new THREE.MeshBasicMaterial({ map: softMain, transparent: true }));
    topBox.position.set(0, 7.2, 1.4);
    topBox.rotation.x = Math.PI / 2;
    envScene.add(topBox);

    const rightBox = new THREE.Mesh(cardGeo, new THREE.MeshBasicMaterial({ map: softCool, transparent: true }));
    rightBox.position.set(7.5, 2.8, 1.8);
    rightBox.lookAt(0, 0, 0);
    envScene.add(rightBox);

    const leftBox = new THREE.Mesh(cardGeo, new THREE.MeshBasicMaterial({ map: softViolet, transparent: true }));
    leftBox.position.set(-7.5, 3.0, -2.5);
    leftBox.lookAt(0, 0, 0);
    envScene.add(leftBox);

    const rearStrip = new THREE.Mesh(cardGeo, new THREE.MeshBasicMaterial({ map: softRim, transparent: true }));
    rearStrip.position.set(1.5, 3.5, -7.8);
    rearStrip.lookAt(0, 0, 0);
    envScene.add(rearStrip);

    const envRT = pmrem.fromScene(envScene, 0.035);
    scene.environment = envRT.texture;
    cardGeo.dispose();
    softMain.dispose(); softCool.dispose(); softViolet.dispose(); softRim.dispose();
    pmrem.dispose();
  }

  const camera = new THREE.PerspectiveCamera(32, 16 / 10.6, 0.1, 45);

  /* 4 studio lights (no shadow maps) — crisp rear & side-flank illumination */
  const hemiLight = new THREE.HemisphereLight(0xdce4ff, 0x22293e, 1.08);
  scene.add(hemiLight);

  const keyLight = new THREE.DirectionalLight(0xf6f8ff, 1.5);
  keyLight.position.set(-3.4, 5.8, 4.6);
  scene.add(keyLight);

  const rimLight = new THREE.DirectionalLight(0xd0ddff, 1.85);
  rimLight.position.set(4.0, 3.6, -4.4);
  scene.add(rimLight);

  const rgbBounce = new THREE.PointLight(0xb388ff, 0.95, 6.8, 2.0);
  rgbBounce.position.set(0, 0.78, -0.08);
  scene.add(rgbBounce);

  /* Live canvas textures from simulator.js */
  const screenTex = new THREE.CanvasTexture(sim.getScreenCanvas());
  screenTex.colorSpace = THREE.SRGBColorSpace;
  screenTex.minFilter = THREE.LinearFilter;
  screenTex.magFilter = THREE.LinearFilter;
  screenTex.anisotropy = 4;

  const kbTex = new THREE.CanvasTexture(sim.getKeyboardCanvas());
  kbTex.colorSpace = THREE.SRGBColorSpace;
  kbTex.minFilter = THREE.LinearFilter;
  kbTex.magFilter = THREE.LinearFilter;
  kbTex.anisotropy = 4;

  const glowSrc = sim.getKeyboardGlowCanvas();
  const kbGlowTex = new THREE.CanvasTexture(glowSrc || sim.getKeyboardCanvas());
  kbGlowTex.colorSpace = THREE.SRGBColorSpace;
  kbGlowTex.minFilter = THREE.LinearFilter;
  kbGlowTex.magFilter = THREE.LinearFilter;

  /* Procedural PBR maps */
  const anodized = makeAnodizedTextures();
  const pbtGrain = makePbtGrainTexture();
  const lidLogoTex = makeTwinConduitTexture();
  const haloTex = makeGlowHaloTexture();

  /* Materials */
  const matDeckMetal = new THREE.MeshStandardMaterial({
    color: 0x1d2232,
    metalness: 0.72,
    roughness: 0.34,
  });
  const matBellyDark = new THREE.MeshStandardMaterial({
    color: 0x11141d,
    metalness: 0.55,
    roughness: 0.5,
  });
  const matLidOuter = new THREE.MeshStandardMaterial({
    color: 0xdbe3f8,
    map: anodized.albedo,
    bumpMap: anodized.bump,
    bumpScale: 0.018,
    roughnessMap: anodized.rough,
    metalness: 0.6,
    roughness: 0.72, /* modulated by roughnessMap */
  });
  const matCncRim = new THREE.MeshStandardMaterial({
    color: 0x9aa6c7,
    metalness: 0.92,
    roughness: 0.22,
  });
  const matTrimDark = new THREE.MeshStandardMaterial({
    color: 0x0b0d14,
    metalness: 0.32,
    roughness: 0.58,
  });
  const matFinMetal = new THREE.MeshStandardMaterial({
    color: 0x727d9b,
    metalness: 0.82,
    roughness: 0.28,
  });
  const matVentCopper = new THREE.MeshStandardMaterial({
    color: 0xc23e4b,
    metalness: 0.72,
    roughness: 0.32,
  });
  const matTouchpad = new THREE.MeshStandardMaterial({
    color: 0x161b29,
    metalness: 0.08,
    roughness: 0.72,
    envMapIntensity: 0.25,
  });
  const matSmokedGlass = new THREE.MeshStandardMaterial({
    color: 0x0a0d15,
    metalness: 0.52,
    roughness: 0.14,
  });

  /* --------------------- Architectural Studio Desk ----------------------- */
  const laptopRoot = new THREE.Group();
  scene.add(laptopRoot);

  const shadowPlane = new THREE.Mesh(
    new THREE.PlaneGeometry(5.6, 4.2),
    new THREE.MeshBasicMaterial({ map: makeContactShadowTexture(), transparent: true, depthWrite: false, opacity: 0.92 })
  );
  shadowPlane.rotation.x = -Math.PI / 2;
  shadowPlane.position.set(0, 0.003, -0.05);
  laptopRoot.add(shadowPlane);

  const slateMat = new THREE.MeshBasicMaterial({
    map: makeDeskSlateTexture(),
    transparent: true,
    depthWrite: false,
    opacity: 0.85,
  });
  const slatePlane = new THREE.Mesh(new THREE.PlaneGeometry(7.8, 7.8), slateMat);
  slatePlane.rotation.x = -Math.PI / 2;
  slatePlane.position.y = 0.0;
  laptopRoot.add(slatePlane);

  const deskGlowMat = new THREE.MeshBasicMaterial({
    map: haloTex,
    color: 0xb388ff,
    transparent: true,
    opacity: 0.22,
    blending: THREE.AdditiveBlending,
    depthWrite: false,
  });
  const deskGlow = new THREE.Mesh(new THREE.PlaneGeometry(6.0, 4.6), deskGlowMat);
  deskGlow.rotation.x = -Math.PI / 2;
  deskGlow.position.set(0, 0.005, 0.02);
  laptopRoot.add(deskGlow);

  /* --------------------- Two-Piece Tapered Unibody Base ------------------ */
  const BASE_W = 3.62;
  const BASE_D = 2.58;
  const HINGE_Z = -1.03; /* Inset rear thermal shelf runs z = -1.03 .. -1.29 */

  const baseGroup = new THREE.Group();
  laptopRoot.add(baseGroup);

  /* Two slim full-width rubber strip feet */
  const stripGeo = new THREE.BoxGeometry(2.8, 0.022, 0.08);
  [-0.96, 0.96].forEach((fz) => {
    const f = new THREE.Mesh(stripGeo, matTrimDark);
    f.position.set(0, 0.011, fz);
    baseGroup.add(f);
  });

  /* Tapered lower belly shell */
  const bellyMesh = new THREE.Mesh(makeExtrudedSlabY(3.46, 2.44, 0.056, 0.1, 0.016, 3), matBellyDark);
  bellyMesh.position.set(0, 0.018, -0.02);
  baseGroup.add(bellyMesh);

  /* Upper chamfered machined aluminum deck */
  const deckShell = new THREE.Mesh(makeExtrudedSlabY(BASE_W, BASE_D, 0.09, 0.09, 0.014, 3), matDeckMetal);
  deckShell.position.set(0, 0.06, 0);
  baseGroup.add(deckShell);
  const deckY = 0.15; /* top surface of main deck */

  /* Front-center milled thumb-lift notch */
  const thumbNotch = new THREE.Mesh(new THREE.BoxGeometry(0.56, 0.028, 0.04), matBellyDark);
  thumbNotch.position.set(0, 0.126, BASE_D / 2 - 0.008);
  baseGroup.add(thumbNotch);

  /* --------------------- Rear Thermal Shelf + 24 Heatsink Fins ----------- */
  const finGeo = new THREE.BoxGeometry(0.018, 0.066, 0.05);
  const rearFinInst = new THREE.InstancedMesh(finGeo, matFinMetal, 24);
  const dummy = new THREE.Object3D();

  [-1.08, 1.08].forEach((gx, sideIdx) => {
    /* Shroud recess */
    const shroud = new THREE.Mesh(new THREE.BoxGeometry(1.0, 0.08, 0.07), matTrimDark);
    shroud.position.set(gx, 0.102, -BASE_D / 2 + 0.01);
    baseGroup.add(shroud);

    /* Subtle crimson copper accent bar across exhaust */
    const bar = new THREE.Mesh(new THREE.BoxGeometry(0.92, 0.01, 0.02), matVentCopper);
    bar.position.set(gx, 0.102, -BASE_D / 2 - 0.02);
    baseGroup.add(bar);

    /* 12 vertical fins per exhaust */
    for (let f = 0; f < 12; f++) {
      const fx = gx - 0.44 + (f / 11) * 0.88;
      dummy.position.set(fx, 0.102, -BASE_D / 2 - 0.012);
      dummy.scale.set(1, 1, 1);
      dummy.updateMatrix();
      rearFinInst.setMatrixAt(sideIdx * 12 + f, dummy.matrix);
    }
  });
  rearFinInst.instanceMatrix.needsUpdate = true;
  baseGroup.add(rearFinInst);

  /* Rear center ports (DC power barrel, HDMI, dual USB-C) */
  [
    { x: -0.28, w: 0.065, h: 0.044 },
    { x: -0.06, w: 0.125, h: 0.036 },
    { x: 0.16, w: 0.078, h: 0.022 },
    { x: 0.30, w: 0.078, h: 0.022 },
  ].forEach((p) => {
    const port = new THREE.Mesh(new THREE.BoxGeometry(p.w, p.h, 0.02), matTrimDark);
    port.position.set(p.x, 0.102, -BASE_D / 2 - 0.002);
    baseGroup.add(port);
  });

  /* Side exhaust & realistic I/O silhouettes */
  [-1, 1].forEach((side) => {
    const sx = side * (BASE_W / 2 + 0.001);
    const sVent = new THREE.Mesh(new THREE.BoxGeometry(0.012, 0.056, 0.44), matTrimDark);
    sVent.position.set(sx, 0.104, -0.8);
    baseGroup.add(sVent);
    const sFin = new THREE.Mesh(new THREE.BoxGeometry(0.015, 0.01, 0.38), matVentCopper);
    sFin.position.set(sx, 0.104, -0.8);
    baseGroup.add(sFin);

    /* USB-A / RJ45 / USB-C / 3.5mm audio */
    const ports = side < 0
      ? [{ z: -0.28, l: 0.15, h: 0.042 }, { z: -0.04, l: 0.12, h: 0.026 }, { z: 0.18, l: 0.04, h: 0.024 }]
      : [{ z: -0.24, l: 0.12, h: 0.026 }, { z: -0.02, l: 0.12, h: 0.026 }, { z: 0.18, l: 0.08, h: 0.02 }];
    ports.forEach((p) => {
      const m = new THREE.Mesh(new THREE.BoxGeometry(0.01, p.h, p.l), matTrimDark);
      m.position.set(sx, 0.104, p.z);
      baseGroup.add(m);
    });
  });

  /* --------------------- Top Deck Intake Louvers, Mode Key & Touchpad ------ */
  const intakeTray = new THREE.Mesh(new THREE.BoxGeometry(1.56, 0.008, 0.105), matTrimDark);
  intakeTray.position.set(0, deckY - 0.001, -0.83);
  baseGroup.add(intakeTray);

  const louverGeo = new THREE.BoxGeometry(0.018, 0.008, 0.072);
  const louverInst = new THREE.InstancedMesh(louverGeo, matDeckMetal, 36);
  for (let i = 0; i < 36; i++) {
    dummy.position.set(-0.72 + (i / 35) * 1.44, deckY + 0.002, -0.83);
    dummy.scale.set(1, 1, 1);
    dummy.updateMatrix();
    louverInst.setMatrixAt(i, dummy.matrix);
  }
  louverInst.instanceMatrix.needsUpdate = true;
  baseGroup.add(louverInst);

  /* Sculpted physical Mode Key (M) + glowing LED bar */
  const modeBezel = new THREE.Mesh(makeExtrudedSlabY(0.28, 0.115, 0.012, 0.028, 0.003, 2), matTrimDark);
  modeBezel.position.set(-1.44, deckY - 0.001, -0.83);
  baseGroup.add(modeBezel);

  const modeKeyMat = new THREE.MeshStandardMaterial({ color: 0x202535, metalness: 0.52, roughness: 0.36 });
  const modeKeyMesh = new THREE.Mesh(makeExtrudedSlabY(0.23, 0.082, 0.022, 0.02, 0.004, 2), modeKeyMat);
  modeKeyMesh.position.set(-1.44, deckY + 0.004, -0.83);
  baseGroup.add(modeKeyMesh);

  const modeLedMat = new THREE.MeshBasicMaterial({ color: 0xe01e37 });
  const modeLedMesh = new THREE.Mesh(new THREE.BoxGeometry(0.11, 0.008, 0.016), modeLedMat);
  modeLedMesh.position.set(-1.44, deckY + 0.027, -0.83);
  baseGroup.add(modeLedMesh);

  /* Micro status LEDs on upper-right deck (AC + Win Lock) */
  const acLedMat = new THREE.MeshBasicMaterial({ color: 0x10b981 });
  const acLed = new THREE.Mesh(new THREE.BoxGeometry(0.055, 0.006, 0.014), acLedMat);
  acLed.position.set(1.42, deckY + 0.003, -0.83);
  baseGroup.add(acLed);

  const winLedMat = new THREE.MeshBasicMaterial({ color: 0x261218 });
  const winLed = new THREE.Mesh(new THREE.BoxGeometry(0.055, 0.006, 0.014), winLedMat);
  winLed.position.set(1.52, deckY + 0.003, -0.83);
  baseGroup.add(winLed);

  /* CNC diamond-cut metallic border + recessed satin glass touchpad */
  const padRim = new THREE.Mesh(makeExtrudedSlabY(1.19, 0.748, 0.007, 0.04, 0.003, 2), matCncRim);
  padRim.position.set(-0.24, deckY - 0.002, 0.78);
  baseGroup.add(padRim);

  const touchpadMesh = new THREE.Mesh(makeExtrudedSlabY(1.158, 0.716, 0.008, 0.032, 0.002, 2), matTouchpad);
  touchpadMesh.position.set(-0.24, deckY - 0.001, 0.78);
  baseGroup.add(touchpadMesh);

  /* --------------------- Backlit Keyboard Assembly (3 Draw Calls) -------- */
  const KB_W = 3.28;
  const KB_D = 1.05;
  const KB_Z = -0.18;

  const kbRecess = new THREE.Mesh(makeExtrudedSlabY(KB_W + 0.1, KB_D + 0.08, 0.01, 0.032, 0.003, 2), matTrimDark);
  kbRecess.position.set(0, deckY - 0.005, KB_Z);
  baseGroup.add(kbRecess);

  /* Smooth GPU-filtered per-key RGB diffuser underplate (from 40x14 glow canvas!) */
  const underplate = new THREE.Mesh(
    new THREE.PlaneGeometry(KB_W + 0.01, KB_D + 0.01),
    new THREE.MeshBasicMaterial({ map: kbGlowTex, toneMapped: false })
  );
  underplate.rotation.x = -Math.PI / 2;
  underplate.position.set(0, deckY + 0.006, KB_Z);
  baseGroup.add(underplate);

  /* 104 Sculpted Matte PBT Keycaps */
  const kbData = sim.getKeys();
  const keyList = kbData.keys;
  const keyCount = keyList.length;
  const srcW = kbData.w || 774;
  const srcH = kbData.h || 248;

  const keycapGeo = createSculptedKeycapGeometry();
  const keycapMat = new THREE.MeshStandardMaterial({
    color: 0x161924,
    roughnessMap: pbtGrain,
    metalness: 0.14,
    roughness: 0.9, /* modulated by pbtGrain (~0.52..0.72 matte PBT) */
  });
  const keycapInst = new THREE.InstancedMesh(keycapGeo, keycapMat, keyCount);
  keycapInst.instanceMatrix.setUsage(THREE.DynamicDrawUsage);
  baseGroup.add(keycapInst);

  /* Merged Transparent Laser-Etched Legend Mesh (zero opaque sticker seams!) */
  const quadPositions = new Float32Array(keyCount * 4 * 3);
  const quadUvs = new Float32Array(keyCount * 4 * 2);
  const quadIndices = new Uint16Array(keyCount * 6);
  const keyMeta = new Array(keyCount);

  const CAP_H = 0.036;
  const KEY_BASE_Y = deckY + 0.007;
  const PRESS_DROP = 0.02;

  for (let i = 0; i < keyCount; i++) {
    const k = keyList[i];
    const cx = -KB_W / 2 + ((k.x + k.w * 0.5) / srcW) * KB_W;
    const cz = KB_Z - KB_D / 2 + ((k.y + k.h * 0.5) / srcH) * KB_D;
    const kw = (k.w / srcW) * KB_W * 0.95;
    const kd = (k.h / srcH) * KB_D * 0.93;
    const topY = KEY_BASE_Y + CAP_H + 0.0014;

    keyMeta[i] = { cx, cz, kw, kd, topY, travel: 0, code: k.code, zone: k.zone };

    dummy.position.set(cx, KEY_BASE_Y, cz);
    dummy.scale.set(kw, CAP_H, kd);
    dummy.updateMatrix();
    keycapInst.setMatrixAt(i, dummy.matrix);

    const hw = kw * 0.84 * 0.5;
    const hd = kd * 0.84 * 0.5;
    const u0 = k.x / srcW;
    const u1 = (k.x + k.w) / srcW;
    const v1 = 1 - k.y / srcH;
    const v0 = 1 - (k.y + k.h) / srcH;

    const pBase = i * 12;
    quadPositions[pBase + 0] = cx - hw; quadPositions[pBase + 1] = topY; quadPositions[pBase + 2] = cz + hd;
    quadPositions[pBase + 3] = cx + hw; quadPositions[pBase + 4] = topY; quadPositions[pBase + 5] = cz + hd;
    quadPositions[pBase + 6] = cx + hw; quadPositions[pBase + 7] = topY; quadPositions[pBase + 8] = cz - hd;
    quadPositions[pBase + 9] = cx - hw; quadPositions[pBase + 10] = topY; quadPositions[pBase + 11] = cz - hd;

    const uBase = i * 8;
    quadUvs[uBase + 0] = u0; quadUvs[uBase + 1] = v0;
    quadUvs[uBase + 2] = u1; quadUvs[uBase + 3] = v0;
    quadUvs[uBase + 4] = u1; quadUvs[uBase + 5] = v1;
    quadUvs[uBase + 6] = u0; quadUvs[uBase + 7] = v1;

    const vBase = i * 4;
    const idxBase = i * 6;
    quadIndices[idxBase + 0] = vBase + 0;
    quadIndices[idxBase + 1] = vBase + 1;
    quadIndices[idxBase + 2] = vBase + 2;
    quadIndices[idxBase + 3] = vBase + 0;
    quadIndices[idxBase + 4] = vBase + 2;
    quadIndices[idxBase + 5] = vBase + 3;
  }
  keycapInst.instanceMatrix.needsUpdate = true;

  const legendGeo = new THREE.BufferGeometry();
  const legendPosAttr = new THREE.BufferAttribute(quadPositions, 3);
  legendPosAttr.setUsage(THREE.DynamicDrawUsage);
  legendGeo.setAttribute("position", legendPosAttr);
  legendGeo.setAttribute("uv", new THREE.BufferAttribute(quadUvs, 2));
  legendGeo.setIndex(new THREE.BufferAttribute(quadIndices, 1));

  const legendMesh = new THREE.Mesh(
    legendGeo,
    new THREE.MeshBasicMaterial({
      map: kbTex,
      transparent: true,
      depthWrite: false,
      toneMapped: false,
    })
  );
  baseGroup.add(legendMesh);

  /* --------------------- Articulated Hinges & Slim Display Lid ----------- */
  const LID_W = 3.60;
  const LID_H = 2.30;
  const LID_T = 0.056;

  /* Twin machined knuckle hinges */
  const barrelGeo = new THREE.CylinderGeometry(0.052, 0.052, 0.36, 16);
  barrelGeo.rotateZ(Math.PI / 2);
  const capRingGeo = new THREE.CylinderGeometry(0.054, 0.054, 0.025, 16);
  capRingGeo.rotateZ(Math.PI / 2);
  [-1.06, 1.06].forEach((hx) => {
    const b = new THREE.Mesh(barrelGeo, matTrimDark);
    b.position.set(hx, deckY - 0.008, HINGE_Z);
    baseGroup.add(b);
    [-0.175, 0.175].forEach((ox) => {
      const r = new THREE.Mesh(capRingGeo, matCncRim);
      r.position.set(hx + ox, deckY - 0.008, HINGE_Z);
      baseGroup.add(r);
    });
  });

  const lidPivot = new THREE.Group();
  lidPivot.position.set(0, deckY - 0.006, HINGE_Z);
  laptopRoot.add(lidPivot);

  /* Rounded beveled brushed aluminum lid shell */
  const lidShell = new THREE.Mesh(makeExtrudedPlateZ(LID_W, LID_H, LID_T, 0.09, 0.011, 3), matLidOuter);
  lidShell.position.set(0, 0.022, 0);
  lidPivot.add(lidShell);

  /* Top-center raised webcam lip (signature Nitro 16S silhouette) */
  const lipShape = new THREE.Shape();
  lipShape.moveTo(-0.34, 0);
  lipShape.lineTo(0.34, 0);
  lipShape.lineTo(0.24, 0.048);
  lipShape.lineTo(-0.24, 0.048);
  lipShape.closePath();
  const lipGeo = new THREE.ExtrudeGeometry(lipShape, { depth: 0.036, bevelEnabled: true, bevelThickness: 0.008, bevelSize: 0.008, bevelSegments: 2 });
  lipGeo.computeBoundingBox();
  lipGeo.translate(0, 0, -lipGeo.boundingBox.max.z);
  const webcamLip = new THREE.Mesh(lipGeo, matDeckMetal);
  webcamLip.position.set(0, LID_H + 0.012, -0.003);
  lidPivot.add(webcamLip);

  /* Sleek rounded dark glass inner display bezel */
  const bezelMesh = new THREE.Mesh(
    new THREE.ShapeGeometry(makeRoundedRectShape(LID_W - 0.09, LID_H - 0.09, 0.065), 8),
    matSmokedGlass
  );
  bezelMesh.position.set(0, LID_H * 0.5 + 0.022, 0.002);
  lidPivot.add(bezelMesh);

  /* Live glare-free 16:10 display screen */
  const SCR_W = 3.38;
  const SCR_H = 2.10;
  const screenMesh = new THREE.Mesh(
    new THREE.PlaneGeometry(SCR_W, SCR_H),
    new THREE.MeshBasicMaterial({ map: screenTex, toneMapped: false })
  );
  screenMesh.position.set(0, LID_H * 0.5 + 0.062, 0.0055);
  lidPivot.add(screenMesh);

  /* Ultra-subtle diagonal anti-reflective glass sheen */
  const screenSheen = new THREE.Mesh(
    new THREE.PlaneGeometry(SCR_W, SCR_H),
    new THREE.MeshBasicMaterial({
      map: makeScreenSheenTexture(),
      transparent: true,
      opacity: 0.055,
      depthWrite: false,
      blending: THREE.AdditiveBlending,
    })
  );
  screenSheen.position.set(0, LID_H * 0.5 + 0.062, 0.007);
  lidPivot.add(screenSheen);

  /* Centered webcam optic + ring + dual mic pinholes */
  const camRing = new THREE.Mesh(new THREE.RingGeometry(0.018, 0.026, 16), matCncRim);
  camRing.position.set(0, LID_H + 0.004, 0.006);
  lidPivot.add(camRing);
  const camLens = new THREE.Mesh(new THREE.CircleGeometry(0.018, 16), new THREE.MeshBasicMaterial({ color: 0x3b5899 }));
  camLens.position.set(0, LID_H + 0.004, 0.0062);
  lidPivot.add(camLens);
  [-0.12, 0.12].forEach((mx) => {
    const mic = new THREE.Mesh(new THREE.CircleGeometry(0.007, 8), matTrimDark);
    mic.position.set(mx, LID_H + 0.004, 0.006);
    lidPivot.add(mic);
  });

  /* Subtle chin NITRO wordmark */
  const chinMesh = new THREE.Mesh(
    new THREE.PlaneGeometry(0.76, 0.105),
    new THREE.MeshBasicMaterial({ map: makeChinBrandTexture(), transparent: true, depthWrite: false })
  );
  chinMesh.position.set(0, 0.095, 0.006);
  lidPivot.add(chinMesh);

  /* Rear Smoked-Glass Cover Logo Medallion (HID 0x83, rotated PI to read forward from behind!) */
  const medBezel = new THREE.Mesh(makeExtrudedPlateZ(0.98, 0.98, 0.012, 0.22, 0.005, 2), matCncRim);
  medBezel.position.set(0, LID_H * 0.56 - 0.49, -LID_T + 0.004);
  lidPivot.add(medBezel);

  const medGlass = new THREE.Mesh(makeExtrudedPlateZ(0.90, 0.90, 0.012, 0.19, 0.004, 2), matSmokedGlass);
  medGlass.position.set(0, LID_H * 0.56 - 0.45, -LID_T);
  lidPivot.add(medGlass);

  const logoMat = new THREE.MeshBasicMaterial({
    map: lidLogoTex,
    color: 0xb388ff,
    transparent: true,
    opacity: 0.98,
    toneMapped: false,
  });
  const logoMesh = new THREE.Mesh(new THREE.PlaneGeometry(0.66, 0.66), logoMat);
  logoMesh.rotation.y = Math.PI;
  logoMesh.position.set(0, LID_H * 0.56, -LID_T - 0.014);
  lidPivot.add(logoMesh);

  const logoHaloMat = new THREE.MeshBasicMaterial({
    map: haloTex,
    color: 0xb388ff,
    transparent: true,
    opacity: 0.36,
    blending: THREE.AdditiveBlending,
    depthWrite: false,
  });
  const logoHalo = new THREE.Mesh(new THREE.PlaneGeometry(1.95, 1.95), logoHaloMat);
  logoHalo.rotation.y = Math.PI;
  logoHalo.position.set(0, LID_H * 0.56, -LID_T - 0.018);
  lidPivot.add(logoHalo);

  /* --------------------- Camera Rig & Lid Angle -------------------------- */
  const cam = {
    cur: { theta: CAM_PRESETS.desk.theta, phi: CAM_PRESETS.desk.phi, radius: CAM_PRESETS.desk.radius, target: new THREE.Vector3(...CAM_PRESETS.desk.target) },
    goal: { theta: CAM_PRESETS.desk.theta, phi: CAM_PRESETS.desk.phi, radius: CAM_PRESETS.desk.radius, target: new THREE.Vector3(...CAM_PRESETS.desk.target) },
    activePreset: "desk",
    lidCur: 112,
    lidGoal: 112,
    settled: false,
  };

  function applyCameraTransform() {
    const aspectScale = camera.aspect < 1.38 ? clamp(1.38 / Math.max(0.62, camera.aspect), 1.0, 1.65) : 1.0;
    const effRadius = cam.cur.radius * aspectScale;
    const sinPhi = Math.sin(cam.cur.phi);
    camera.position.set(
      cam.cur.target.x + effRadius * sinPhi * Math.sin(cam.cur.theta),
      cam.cur.target.y + effRadius * Math.cos(cam.cur.phi),
      cam.cur.target.z + effRadius * sinPhi * Math.cos(cam.cur.theta)
    );
    camera.lookAt(cam.cur.target);
  }

  function applyLidAngle() {
    lidPivot.rotation.x = -(cam.lidCur - 90) * DEG;
  }

  function setCameraPreset(name, instant = false) {
    const p = CAM_PRESETS[name];
    if (!p) return;
    cam.activePreset = name;
    cam.goal.theta = cam.cur.theta + shortestAngleDelta(cam.cur.theta, p.theta);
    cam.goal.phi = p.phi;
    cam.goal.radius = p.radius;
    cam.goal.target.set(p.target[0], p.target[1], p.target[2]);
    if (instant) {
      cam.cur.theta = cam.goal.theta;
      cam.cur.phi = cam.goal.phi;
      cam.cur.radius = cam.goal.radius;
      cam.cur.target.copy(cam.goal.target);
      applyCameraTransform();
    }
    cam.settled = false;
    document.querySelectorAll("#camViewTabs button").forEach((btn) => {
      const act = btn.dataset.camView === name;
      btn.classList.toggle("is-active", act);
      btn.setAttribute("aria-pressed", String(act));
    });
    mark3dDirty();
  }

  /* --------------------- Raycasting & Pointer Orbit ---------------------- */
  const raycaster = new THREE.Raycaster();
  const ndc = new THREE.Vector2();
  const orbitHint = document.getElementById("orbitHint");
  const pointers = new Map();
  let dragStart = null;
  let dragged = false;
  let lastPinchDist = 0;

  function toNdc(ev) {
    const rect = canvas.getBoundingClientRect();
    ndc.x = ((ev.clientX - rect.left) / rect.width) * 2 - 1;
    ndc.y = -((ev.clientY - rect.top) / rect.height) * 2 + 1;
  }

  function hideOrbitHint() {
    if (orbitHint && !orbitHint.classList.contains("has-orbited")) {
      orbitHint.classList.add("has-orbited");
    }
  }

  canvas.addEventListener("pointerdown", (ev) => {
    if (ev.pointerType === "mouse") ev.preventDefault();
    canvas.setPointerCapture(ev.pointerId);
    pointers.set(ev.pointerId, { x: ev.clientX, y: ev.clientY });
    if (pointers.size === 1) {
      dragStart = { x: ev.clientX, y: ev.clientY };
      dragged = false;
    } else if (pointers.size === 2) {
      const pts = Array.from(pointers.values());
      lastPinchDist = Math.hypot(pts[0].x - pts[1].x, pts[0].y - pts[1].y);
    }
  });

  canvas.addEventListener("pointermove", (ev) => {
    if (!pointers.has(ev.pointerId)) return;
    const prev = pointers.get(ev.pointerId);
    pointers.set(ev.pointerId, { x: ev.clientX, y: ev.clientY });

    if (pointers.size === 2) {
      const pts = Array.from(pointers.values());
      const dist = Math.hypot(pts[0].x - pts[1].x, pts[0].y - pts[1].y);
      if (lastPinchDist > 0) {
        cam.goal.radius = clamp(cam.goal.radius * (lastPinchDist / Math.max(10, dist)), 3.0, 8.2);
        cam.settled = false;
        mark3dDirty();
      }
      lastPinchDist = dist;
      dragged = true;
      hideOrbitHint();
      return;
    }

    if (!dragStart) return;
    const dx = ev.clientX - prev.x;
    const dy = ev.clientY - prev.y;
    if (Math.hypot(ev.clientX - dragStart.x, ev.clientY - dragStart.y) > 4) {
      dragged = true;
      hideOrbitHint();
      cam.activePreset = null;
      document.querySelectorAll("#camViewTabs button").forEach((b) => {
        b.classList.remove("is-active");
        b.setAttribute("aria-pressed", "false");
      });
    }

    if (dragged) {
      cam.goal.theta -= dx * 0.0085;
      cam.goal.phi = clamp(cam.goal.phi - dy * 0.0075, 0.16, 1.50);
      cam.settled = false;
      mark3dDirty();
    }
  });

  function onPointerEnd(ev) {
    if (!pointers.has(ev.pointerId)) return;
    pointers.delete(ev.pointerId);
    if (pointers.size < 2) lastPinchDist = 0;

    if (!dragged && dragStart) {
      toNdc(ev);
      raycaster.setFromCamera(ndc, camera);
      const hits = raycaster.intersectObjects([keycapInst, modeKeyMesh, modeLedMesh, touchpadMesh, screenMesh], false);
      if (hits.length) {
        const h = hits[0];
        if (h.object === keycapInst && h.instanceId !== undefined) {
          sim.pressKeyIndex(h.instanceId);
          window.setTimeout(() => sim.releaseKeys(), 130);
          mark3dDirty();
        } else if (h.object === modeKeyMesh || h.object === modeLedMesh) {
          sim.cycleMode();
          mark3dDirty();
        } else if (h.object === touchpadMesh) {
          sim.toggleTouchpad();
          mark3dDirty();
        } else if (h.object === screenMesh && h.uv) {
          sim.setScreenPointer(h.uv.x, 1 - h.uv.y, true);
          mark3dDirty();
        }
      }
    }

    if (pointers.size === 0) dragStart = null;
  }

  canvas.addEventListener("pointerup", onPointerEnd);
  canvas.addEventListener("pointercancel", onPointerEnd);

  canvas.addEventListener("wheel", (ev) => {
    ev.preventDefault();
    cam.goal.radius = clamp(cam.goal.radius + ev.deltaY * 0.0032, 3.0, 8.2);
    cam.settled = false;
    hideOrbitHint();
    mark3dDirty();
  }, { passive: false });

  /* UI wiring */
  document.querySelectorAll("#camViewTabs button").forEach((btn) => {
    btn.addEventListener("click", () => setCameraPreset(btn.dataset.camView));
  });

  const resetCamBtn = document.getElementById("resetCamBtn");
  if (resetCamBtn) resetCamBtn.addEventListener("click", () => setCameraPreset("desk"));

  const lidAngleInput = document.getElementById("lidAngle");
  const lidAngleValue = document.getElementById("lidAngleValue");
  if (lidAngleInput) {
    lidAngleInput.addEventListener("input", () => {
      cam.lidGoal = Number(lidAngleInput.value);
      if (lidAngleValue) lidAngleValue.textContent = `${cam.lidGoal}°`;
      cam.settled = false;
      mark3dDirty();
    });
  }

  let vpW = 1, vpH = 1;
  function resizeViewport() {
    const rect = container.getBoundingClientRect();
    const w = Math.max(240, Math.round(rect.width || 640));
    const h = Math.max(240, Math.round(rect.height || 440));
    if (w === vpW && h === vpH) return;
    vpW = w; vpH = h;
    camera.aspect = w / h;
    camera.updateProjectionMatrix();
    renderer.setSize(w, h, false);
    applyCameraTransform();
    mark3dDirty();
  }

  if ("ResizeObserver" in window) {
    const ro = new ResizeObserver(resizeViewport);
    ro.observe(container);
  } else {
    window.addEventListener("resize", resizeViewport);
  }

  canvas.addEventListener("webglcontextlost", (ev) => {
    ev.preventDefault();
    isActive = false;
    stopLoop();
    sim.setRenderMode("2d");
  });
  canvas.addEventListener("webglcontextrestored", () => {
    lastRevs.screen = -1;
    lastRevs.kb = -1;
    lastRevs.lid = -1;
    mark3dDirty();
    sim.setRenderMode("3d");
  });

  /* --------------------- Adaptive On-Demand Render Loop ------------------ */
  let isActive = true;
  let rafId = 0;
  let lastFrameMs = 0;
  let lastRenderMs = 0;
  let needsRender = true;
  let totalRenders = 0;
  let lastAmbient = "";
  let lastModeHex = "";
  let lastAc = null;
  let lastWinLock = null;
  let lastTouchpad = null;
  const lastRevs = { screen: -1, kb: -1, lid: -1 };
  const tmpColor = new THREE.Color();

  function mark3dDirty() { needsRender = true; }

  function updateAmbientLighting() {
    const dark = sim.state.ambient === "dark";
    const key = dark ? "dark" : "studio";
    if (key === lastAmbient) return;
    lastAmbient = key;
    hemiLight.intensity = dark ? 0.22 : 1.08;
    keyLight.intensity = dark ? 0.28 : 1.5;
    rimLight.intensity = dark ? 0.32 : 1.85;
    slateMat.opacity = dark ? 0.22 : 0.85;
    renderer.toneMappingExposure = dark ? 1.02 : 1.15;
    mark3dDirty();
  }

  function updateKeyTravel(dt) {
    const keys = sim.getKeys().keys;
    let moved = false;
    let matChanged = false;
    let geoChanged = false;
    const step = Math.min(1, dt * 24);
    const posArr = legendPosAttr.array;

    for (let i = 0; i < keyCount; i++) {
      const m = keyMeta[i];
      const target = keys[i]?.pressed ? 1 : 0;
      if (Math.abs(target - m.travel) > 0.004) {
        m.travel += (target - m.travel) * step;
        moved = true;
        const drop = m.travel * PRESS_DROP;

        dummy.position.set(m.cx, KEY_BASE_Y - drop, m.cz);
        dummy.scale.set(m.kw, CAP_H, m.kd);
        dummy.updateMatrix();
        keycapInst.setMatrixAt(i, dummy.matrix);
        matChanged = true;

        const yTop = m.topY - drop;
        const p = i * 12;
        posArr[p + 1] = yTop;
        posArr[p + 4] = yTop;
        posArr[p + 7] = yTop;
        posArr[p + 10] = yTop;
        geoChanged = true;
      } else if (m.travel !== target) {
        m.travel = target;
      }
    }

    if (matChanged) keycapInst.instanceMatrix.needsUpdate = true;
    if (geoChanged) legendPosAttr.needsUpdate = true;
    return moved;
  }

  function tick(now) {
    if (!isActive || document.hidden) {
      rafId = 0;
      return;
    }
    rafId = requestAnimationFrame(tick);

    const dt = Math.min(0.05, Math.max(0.001, (now - lastFrameMs) / 1000));
    lastFrameMs = now;

    updateAmbientLighting();

    const modeHex = sim.MODES[sim.state.mode]?.color || "#e01e37";
    if (modeHex !== lastModeHex) {
      lastModeHex = modeHex;
      modeLedMat.color.set(modeHex);
      mark3dDirty();
    }

    if (sim.state.acPower !== lastAc) {
      lastAc = sim.state.acPower;
      acLedMat.color.setHex(lastAc ? 0x10b981 : 0xf59e0b);
      mark3dDirty();
    }

    if (sim.state.winLock !== lastWinLock) {
      lastWinLock = sim.state.winLock;
      winLedMat.color.setHex(lastWinLock ? 0xef2b3f : 0x261218);
      mark3dDirty();
    }

    if (sim.state.touchpadEnabled !== lastTouchpad) {
      lastTouchpad = sim.state.touchpadEnabled;
      matTouchpad.color.setHex(lastTouchpad ? 0x161a27 : 0x2b1319);
      mark3dDirty();
    }

    if (sim.revs.screen !== lastRevs.screen) {
      lastRevs.screen = sim.revs.screen;
      screenTex.needsUpdate = true;
      mark3dDirty();
    }
    if (sim.revs.kb !== lastRevs.kb) {
      lastRevs.kb = sim.revs.kb;
      kbTex.needsUpdate = true;
      kbGlowTex.needsUpdate = true;
      const zr = sim.liveZoneRgb;
      if (zr && zr.length >= 4) {
        const avgR = (zr[0][0] + zr[1][0] + zr[2][0] + zr[3][0]) / 1020;
        const avgG = (zr[0][1] + zr[1][1] + zr[2][1] + zr[3][1]) / 1020;
        const avgB = (zr[0][2] + zr[1][2] + zr[2][2] + zr[3][2]) / 1020;
        const avgA = (zr[0][3] + zr[1][3] + zr[2][3] + zr[3][3]) * 0.25;
        rgbBounce.color.setRGB(avgR, avgG, avgB);
        rgbBounce.intensity = 0.2 + avgA * (sim.state.ambient === "dark" ? 1.85 : 1.1);
        deskGlowMat.color.setRGB(avgR, avgG, avgB);
        deskGlowMat.opacity = 0.08 + avgA * (sim.state.ambient === "dark" ? 0.36 : 0.22);
      }
      mark3dDirty();
    }
    if (sim.revs.lid !== lastRevs.lid) {
      lastRevs.lid = sim.revs.lid;
      const { rgb, alpha } = sim.liveLogo;
      tmpColor.setRGB(rgb[0] / 255, rgb[1] / 255, rgb[2] / 255);
      logoMat.color.copy(tmpColor);
      logoMat.opacity = 0.14 + alpha * 0.86;
      logoHaloMat.color.copy(tmpColor);
      logoHaloMat.opacity = alpha * (sim.state.ambient === "dark" ? 0.56 : 0.36);
      mark3dDirty();
    }

    let interacting = false;
    if (!cam.settled) {
      const k = 1 - Math.exp(-dt * 8.5);
      const dTheta = cam.goal.theta - cam.cur.theta;
      const dPhi = cam.goal.phi - cam.cur.phi;
      const dRad = cam.goal.radius - cam.cur.radius;
      const dTx = cam.goal.target.x - cam.cur.target.x;
      const dTy = cam.goal.target.y - cam.cur.target.y;
      const dTz = cam.goal.target.z - cam.cur.target.z;
      const dLid = cam.lidGoal - cam.lidCur;

      if (Math.abs(dTheta) + Math.abs(dPhi) + Math.abs(dRad) + Math.abs(dTx) + Math.abs(dTy) + Math.abs(dTz) + Math.abs(dLid) < 0.002) {
        cam.cur.theta = cam.goal.theta;
        cam.cur.phi = cam.goal.phi;
        cam.cur.radius = cam.goal.radius;
        cam.cur.target.copy(cam.goal.target);
        cam.lidCur = cam.lidGoal;
        cam.settled = true;
      } else {
        cam.cur.theta += dTheta * k;
        cam.cur.phi += dPhi * k;
        cam.cur.radius += dRad * k;
        cam.cur.target.lerp(cam.goal.target, k);
        cam.lidCur += dLid * k;
        interacting = true;
      }
      applyCameraTransform();
      applyLidAngle();
      mark3dDirty();
    }

    if (updateKeyTravel(dt)) {
      interacting = true;
      mark3dDirty();
    }

    if (!needsRender) return;
    const minInterval = interacting ? 15 : 32;
    if (now - lastRenderMs < minInterval) return;

    lastRenderMs = now;
    needsRender = false;
    renderer.render(scene, camera);
    totalRenders += 1;
  }

  function startLoop() {
    if (rafId || !isActive || document.hidden) return;
    lastFrameMs = performance.now();
    rafId = requestAnimationFrame(tick);
  }

  function stopLoop() {
    if (!rafId) return;
    cancelAnimationFrame(rafId);
    rafId = 0;
  }

  document.addEventListener("visibilitychange", () => {
    if (document.hidden) stopLoop();
    else { mark3dDirty(); startLoop(); }
  });

  window.NitrousSim3DInfo = () => ({
    calls: renderer.info.render.calls,
    triangles: renderer.info.render.triangles,
    renders: totalRenders,
    active: isActive,
    settled: cam.settled,
    preset: cam.activePreset,
    lidAngle: Number(cam.lidCur.toFixed(1)),
  });

  setCameraPreset("desk", true);
  applyLidAngle();
  resizeViewport();
  sim.attach3D({
    setCamera: (name) => setCameraPreset(name),
    setActive(on) {
      isActive = Boolean(on);
      if (isActive) {
        resizeViewport();
        mark3dDirty();
        startLoop();
      } else {
        stopLoop();
      }
    },
  });
  mark3dDirty();
  startLoop();
}

const boot = () => {
  if (window.NitrousSim && typeof window.NitrousSim.whenReady === "function") {
    window.NitrousSim.whenReady(init3D);
  } else {
    init3D();
  }
};
if (document.readyState === "loading") {
  document.addEventListener("DOMContentLoaded", boot, { once: true });
} else {
  boot();
}
