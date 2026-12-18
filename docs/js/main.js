/* ==========================================================================
   Nitrous site — progressive enhancement only.
   Everything renders and reads cleanly without JavaScript.
   ========================================================================== */

(function () {
  "use strict";

  var REPO = "jeremyaliparo/nitrous";
  var CACHE_KEY = "nitrous:repo:v2";
  var CACHE_TTL = 10 * 60 * 1000;

  var $ = function (selector, root) {
    return (root || document).querySelector(selector);
  };
  var $$ = function (selector, root) {
    return Array.prototype.slice.call((root || document).querySelectorAll(selector));
  };

  /* ------------------------------- Header -------------------------------- */

  var header = $("#site-header");
  var navToggle = $(".nav-toggle");
  var nav = $("#primary-nav");
  var navLinks = $$(".nav a");
  var ticking = false;

  function onScroll() {
    if (ticking || !header) return;
    ticking = true;
    window.requestAnimationFrame(function () {
      header.classList.toggle("is-scrolled", window.scrollY > 8);
      if (window.scrollY < 220) {
        navLinks.forEach(function (link) {
          link.classList.remove("is-active");
        });
      }
      ticking = false;
    });
  }

  window.addEventListener("scroll", onScroll, { passive: true });
  onScroll();

  function setNav(open) {
    if (!navToggle) return;
    document.body.classList.toggle("nav-open", open);
    navToggle.setAttribute("aria-expanded", String(open));
    navToggle.setAttribute("aria-label", open ? "Close menu" : "Open menu");
  }

  if (navToggle) {
    navToggle.addEventListener("click", function () {
      setNav(!document.body.classList.contains("nav-open"));
    });
  }

  if (nav) {
    $$("a", nav).forEach(function (link) {
      link.addEventListener("click", function () {
        setNav(false);
      });
    });
  }

  document.addEventListener("click", function (event) {
    if (!document.body.classList.contains("nav-open")) return;
    if (header && header.contains(event.target)) return;
    setNav(false);
  });

  window.addEventListener("resize", function () {
    if (window.innerWidth > 920) setNav(false);
  });

  /* ---------------------------- Active section --------------------------- */

  var watched = navLinks
    .map(function (link) {
      var id = link.getAttribute("href");
      var section = id && id.charAt(0) === "#" && id.length > 1 ? $(id) : null;
      return section ? { link: link, section: section } : null;
    })
    .filter(Boolean);

  if ("IntersectionObserver" in window && watched.length) {
    var navObserver = new IntersectionObserver(
      function (entries) {
        entries.forEach(function (entry) {
          if (!entry.isIntersecting) return;
          navLinks.forEach(function (link) {
            link.classList.remove("is-active");
          });
          var match = watched.filter(function (item) {
            return item.section === entry.target;
          })[0];
          if (match) match.link.classList.add("is-active");
        });
      },
      { rootMargin: "-38% 0px -54% 0px", threshold: 0 }
    );

    watched.forEach(function (item) {
      navObserver.observe(item.section);
    });
  }

  /* ------------------------------- Reveal -------------------------------- */

  var revealItems = $$(".reveal");
  var reduceMotion = window.matchMedia("(prefers-reduced-motion: reduce)").matches;

  if (!("IntersectionObserver" in window) || reduceMotion) {
    revealItems.forEach(function (item) {
      item.classList.add("is-visible");
    });
  } else {
    var revealObserver = new IntersectionObserver(
      function (entries, observer) {
        entries.forEach(function (entry) {
          if (!entry.isIntersecting) return;
          entry.target.classList.add("is-visible");
          observer.unobserve(entry.target);
        });
      },
      { threshold: 0.08, rootMargin: "0px 0px -48px 0px" }
    );

    revealItems.forEach(function (item) {
      revealObserver.observe(item);
    });
  }

  /* ------------------------- Hero Power Mode Demo ------------------------ */

  var hero = $("#top");
  var modeSpecs = {
    eco: {
      label: "ECO",
      tgp: "Battery · Auto",
      rpm: "1450 RPM",
      note: "Battery-only · Whisper active",
      segments: 1,
      whisper: true
    },
    quiet: {
      label: "QUIET",
      tgp: "80 W TGP",
      rpm: "1680 RPM",
      note: "Low acoustics · Whisper active",
      segments: 2,
      whisper: true
    },
    balanced: {
      label: "BALANCED",
      tgp: "85 W TGP",
      rpm: "2380 RPM",
      note: "Everyday baseline · Auto curves",
      segments: 3,
      whisper: false
    },
    performance: {
      label: "PERFORMANCE",
      tgp: "100 W TGP",
      rpm: "3420 RPM",
      note: "Sustained gaming · High boost",
      segments: 5,
      whisper: false
    },
    turbo: {
      label: "TURBO",
      tgp: "115 W TGP",
      rpm: "4280 RPM",
      note: "AC · Full thermal headroom",
      segments: 6,
      whisper: false
    }
  };

  var heroModeBtns = $$("[data-mode-btn]");
  var heroModeLabel = $("[data-hero-mode-label]");
  var heroTgp = $("[data-hero-tgp]");
  var heroRpm = $("[data-hero-rpm]");
  var heroNote = $("[data-hero-note]");
  var heroWhisper = $("[data-hero-whisper]");
  var heroSegments = $$("[data-hero-segments] i");

  function setHeroMode(mode) {
    var spec = modeSpecs[mode];
    if (!hero || !spec) return;

    hero.setAttribute("data-mode", mode);
    if (heroModeLabel) heroModeLabel.textContent = spec.label;
    if (heroTgp) heroTgp.textContent = spec.tgp;
    if (heroRpm) heroRpm.textContent = spec.rpm;
    if (heroNote) heroNote.textContent = spec.note;
    if (heroWhisper) heroWhisper.hidden = !spec.whisper;

    heroSegments.forEach(function (bar, idx) {
      bar.classList.toggle("is-lit", idx < spec.segments);
    });

    heroModeBtns.forEach(function (btn) {
      var active = btn.getAttribute("data-mode-btn") === mode;
      btn.classList.toggle("is-active", active);
      btn.setAttribute("aria-pressed", String(active));
    });
  }

  heroModeBtns.forEach(function (btn) {
    btn.addEventListener("click", function () {
      setHeroMode(btn.getAttribute("data-mode-btn"));
    });
  });

  /* --------------------- Unified Showcase & Tablists --------------------- */

  var showcaseBtns = $$("[data-showcase-mode]");
  var desktopPanel = $("#showcase-desktop");
  var compactPanel = $("#showcase-compact");

  function setShowcaseMode(mode) {
    var isDesktop = mode === "desktop";
    if (desktopPanel) desktopPanel.hidden = !isDesktop;
    if (compactPanel) compactPanel.hidden = isDesktop;

    showcaseBtns.forEach(function (btn) {
      var active = btn.getAttribute("data-showcase-mode") === mode;
      btn.classList.toggle("is-active", active);
      btn.setAttribute("aria-pressed", String(active));
    });
  }

  showcaseBtns.forEach(function (btn) {
    btn.addEventListener("click", function () {
      setShowcaseMode(btn.getAttribute("data-showcase-mode"));
    });
  });

  if (window.location.hash === "#window") {
    setShowcaseMode("desktop");
  }
  window.addEventListener("hashchange", function () {
    if (window.location.hash === "#window") {
      setShowcaseMode("desktop");
    }
  });

  var tablists = $$("[role='tablist']");
  tablists.forEach(function (tablist) {
    var tabs = $$("[role='tab']", tablist);
    var panels = tabs.map(function (tab) {
      return document.getElementById(tab.getAttribute("aria-controls"));
    });

    function selectTab(index, focus) {
      tabs.forEach(function (tab, i) {
        var selected = i === index;
        tab.classList.toggle("is-active", selected);
        tab.setAttribute("aria-selected", String(selected));
        tab.tabIndex = selected ? 0 : -1;
        if (panels[i]) panels[i].hidden = !selected;
      });
      if (focus) tabs[index].focus();
    }

    tabs.forEach(function (tab, index) {
      tab.addEventListener("click", function () {
        selectTab(index, false);
      });

      tab.addEventListener("keydown", function (event) {
        var next = null;
        if (event.key === "ArrowDown" || event.key === "ArrowRight") {
          next = (index + 1) % tabs.length;
        } else if (event.key === "ArrowUp" || event.key === "ArrowLeft") {
          next = (index - 1 + tabs.length) % tabs.length;
        } else if (event.key === "Home") {
          next = 0;
        } else if (event.key === "End") {
          next = tabs.length - 1;
        }

        if (next !== null) {
          event.preventDefault();
          selectTab(next, true);
        }
      });
    });
  });

  /* --------------------------- Overlay Playground ------------------------ */

  var overlayStage = $("#overlay-stage");
  var overlayHud = $("#overlay-hud");
  var ovDesignBtns = $$("[data-ov-design]");
  var ovLayoutBtns = $$("[data-ov-layout]");
  var ovThemeBtns = $$("[data-ov-theme]");

  function bindOverlayGroup(buttons, attr, target) {
    buttons.forEach(function (btn) {
      btn.addEventListener("click", function () {
        var value = btn.getAttribute(attr);
        if (!target || !value) return;
        var dataAttr = attr.replace("data-ov-", "data-");
        target.setAttribute(dataAttr, value);
        buttons.forEach(function (other) {
          var active = other === btn;
          other.classList.toggle("is-active", active);
          other.setAttribute("aria-pressed", String(active));
        });
      });
    });
  }

  bindOverlayGroup(ovDesignBtns, "data-ov-design", overlayHud);
  bindOverlayGroup(ovLayoutBtns, "data-ov-layout", overlayHud);
  bindOverlayGroup(ovThemeBtns, "data-ov-theme", overlayStage);

  /* ------------------------------ Lightbox ------------------------------- */

  var lightbox = $("#lightbox");
  var lightboxImg = $("#lightbox-img");
  var lightboxCaption = $("#lightbox-caption");
  var lightboxClose = $("#lightbox-close");
  var lastFocused = null;

  function openLightbox(src, caption, trigger) {
    if (!lightbox || !lightboxImg) return;
    lastFocused = trigger || document.activeElement;
    lightboxImg.src = src;
    lightboxImg.alt = caption || "Nitrous screenshot";
    if (lightboxCaption) lightboxCaption.textContent = caption || "Screenshot";
    lightbox.hidden = false;
    document.body.style.overflow = "hidden";
    if (lightboxClose) lightboxClose.focus();
  }

  function closeLightbox() {
    if (!lightbox || lightbox.hidden) return;
    lightbox.hidden = true;
    document.body.style.overflow = "";
    if (lightboxImg) lightboxImg.removeAttribute("src");
    if (lastFocused && typeof lastFocused.focus === "function") {
      lastFocused.focus();
    }
  }

  $$("[data-lightbox-src]").forEach(function (btn) {
    btn.addEventListener("click", function () {
      openLightbox(
        btn.getAttribute("data-lightbox-src"),
        btn.getAttribute("data-lightbox-caption"),
        btn
      );
    });
  });

  if (lightboxClose) {
    lightboxClose.addEventListener("click", closeLightbox);
  }
  if (lightbox) {
    lightbox.addEventListener("click", function (event) {
      if (event.target === lightbox) closeLightbox();
    });
  }

  document.addEventListener("keydown", function (event) {
    if (event.key !== "Escape") return;
    if (lightbox && !lightbox.hidden) {
      closeLightbox();
      return;
    }
    if (document.body.classList.contains("nav-open")) {
      setNav(false);
      if (navToggle) navToggle.focus();
    }
  });

  /* ------------------------- Feature pointer glow ------------------------ */

  if (window.matchMedia("(hover: hover) and (pointer: fine)").matches) {
    $$(".feature").forEach(function (card) {
      var inner = $(".feature-inner", card);
      if (!inner) return;
      card.addEventListener("pointermove", function (event) {
        var rect = card.getBoundingClientRect();
        var x = event.clientX - rect.left;
        var y = event.clientY - rect.top;
        inner.style.setProperty("--mx", x + "px");
        inner.style.setProperty("--my", y + "px");
      });
    });
  }

  /* ------------------------------- Copy ---------------------------------- */

  var toast = $(".toast");
  var toastTimer = null;

  function showToast(message) {
    if (!toast) return;
    toast.textContent = message;
    toast.classList.add("is-visible");
    window.clearTimeout(toastTimer);
    toastTimer = window.setTimeout(function () {
      toast.classList.remove("is-visible");
    }, 2200);
  }

  function legacyCopy(text) {
    var area = document.createElement("textarea");
    area.value = text;
    area.setAttribute("readonly", "");
    area.style.position = "fixed";
    area.style.top = "-1000px";
    area.style.opacity = "0";
    document.body.appendChild(area);
    area.select();
    area.setSelectionRange(0, area.value.length);
    var ok = false;
    try {
      ok = document.execCommand("copy");
    } catch (error) {
      ok = false;
    }
    document.body.removeChild(area);
    return ok;
  }

  function copyText(text) {
    if (navigator.clipboard && window.isSecureContext) {
      return navigator.clipboard.writeText(text).catch(function () {
        if (!legacyCopy(text)) throw new Error("copy failed");
      });
    }
    if (legacyCopy(text)) return Promise.resolve();
    return Promise.reject(new Error("copy failed"));
  }

  $$(".copy-btn").forEach(function (button) {
    var label = $("span", button);
    var original = label ? label.textContent : "Copy";

    button.addEventListener("click", function () {
      var text = button.getAttribute("data-copy") || "";
      copyText(text).then(
        function () {
          button.classList.add("is-copied");
          if (label) label.textContent = "Copied";
          showToast("Checksum command copied to clipboard");
          window.setTimeout(function () {
            button.classList.remove("is-copied");
            if (label) label.textContent = original;
          }, 2000);
        },
        function () {
          showToast("Copy failed — select the command manually");
        }
      );
    });
  });

  /* --------------------------- Live repo stats --------------------------- */

  var els = {
    version: $$("[data-gh-version]"),
    stars: $$("[data-gh-stars]"),
    size: $$("[data-gh-size]"),
    date: $$("[data-gh-date]")
  };

  function setAll(nodes, value) {
    if (!value) return;
    nodes.forEach(function (node) {
      node.textContent = value;
    });
  }

  function formatSize(bytes) {
    if (!bytes || typeof bytes !== "number") return null;
    return (bytes / 1048576).toFixed(1) + " MB";
  }

  function formatDate(value) {
    if (!value) return null;
    var date = new Date(value);
    if (isNaN(date.getTime())) return null;
    return new Intl.DateTimeFormat("en-US", {
      month: "short",
      day: "numeric",
      year: "numeric"
    }).format(date);
  }

  function applyStats(stats) {
    setAll(els.version, stats.version);
    setAll(els.stars, stats.stars !== null && stats.stars !== undefined ? stats.stars.toLocaleString("en-US") : null);
    setAll(els.size, stats.size);
    setAll(els.date, stats.date);
  }

  function readCache() {
    try {
      var raw = window.sessionStorage.getItem(CACHE_KEY);
      if (!raw) return null;
      var cached = JSON.parse(raw);
      if (!cached || !cached.at || Date.now() - cached.at > CACHE_TTL) return null;
      return cached.stats;
    } catch (error) {
      return null;
    }
  }

  function writeCache(stats) {
    try {
      window.sessionStorage.setItem(CACHE_KEY, JSON.stringify({ at: Date.now(), stats: stats }));
    } catch (error) {
      /* storage may be unavailable */
    }
  }

  function findExeAsset(assets) {
    if (!Array.isArray(assets) || !assets.length) return null;
    for (var i = 0; i < assets.length; i++) {
      if (assets[i] && /^nitrous\.exe$/i.test(assets[i].name || "")) {
        return assets[i];
      }
    }
    return assets[0];
  }

  function loadStats() {
    if (!window.fetch) return;
    var headers = { Accept: "application/vnd.github+json" };

    Promise.all([
      fetch("https://api.github.com/repos/" + REPO + "/releases/latest", { headers: headers })
        .then(function (response) {
          return response.ok ? response.json() : null;
        })
        .catch(function () {
          return null;
        }),
      fetch("https://api.github.com/repos/" + REPO, { headers: headers })
        .then(function (response) {
          return response.ok ? response.json() : null;
        })
        .catch(function () {
          return null;
        })
    ]).then(function (results) {
      var release = results[0];
      var repo = results[1];
      var exeAsset = release ? findExeAsset(release.assets) : null;
      var stats = {
        version: release && release.tag_name ? String(release.tag_name).replace(/^v/, "") : null,
        stars: repo && typeof repo.stargazers_count === "number" ? repo.stargazers_count : null,
        size: exeAsset ? formatSize(exeAsset.size) : null,
        date: release && release.published_at ? formatDate(release.published_at) : null
      };

      var hasAny = stats.version || stats.stars !== null;
      if (!hasAny) return;

      applyStats(stats);
      writeCache(stats);
    });
  }

  var cachedStats = readCache();
  if (cachedStats) {
    applyStats(cachedStats);
  } else if (window.fetch) {
    if ("requestIdleCallback" in window) {
      window.requestIdleCallback(loadStats, { timeout: 2500 });
    } else {
      window.addEventListener("load", loadStats, { once: true });
    }
  }

  /* -------------------------------- Year --------------------------------- */

  var year = $("#year");
  if (year) year.textContent = String(new Date().getFullYear());
})();
