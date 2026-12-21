# FPS overlay validation (experimental)

The new checkboxes are opt-in. The FPS values count successful DirectX DXGI/D3D9
presentation calls, not necessarily frames that reached the screen. They use the
foreground window's process and the most active observed swap chain within that PID.
Vulkan/OpenGL, separate renderer processes and generated/displayed FPS are not yet
validated. No extra program or GPU hardware query is used.

Current FPS and frame time use approximately half a second of presentation intervals,
with a minimum of three intervals spanning at least 50 ms. The frame-only overlay
refresh is 500 ms; ETW buffers are explicitly flushed every 500 ms while tracking
an eligible foreground process. Hardware metrics retain the configured refresh rate.
Average and low FPS use up to 30 seconds (bounded to 32768 intervals per chain).
1%/0.1% lows are the FPS equivalent of the mean of the slowest 1%/0.1% of intervals;
they require 100/1000 samples respectively. Missing data and stale streams show
a dash. Focus changes reset the history; Nitrous tray/dashboard and common Windows
shell processes are excluded, including renamed builds of the running executable.

## Windows test checklist

- Start with existing saved overlay settings; all pre-existing metrics, hotkeys and
  power-mode controls should still work. No new FPS metrics should be selected.
- Enable only FPS in each design and layout. On a borderless DirectX 11 and DirectX
  12 game, compare against the game's internal counter at capped 30/60/120 FPS.
  Allow for a brief ETW buffering delay and startup warm-up. Repeat with uncapped FPS.
  Switch between 30 and 60 FPS caps in-game and compare response versus the game counter.
  Open the Nitrous dashboard: frame metrics should show dashes while hardware remains live.
- Enable the additional four options; check frame time, average and lows after
  sufficient samples. Verify the dash with an unsupported or non-rendering app.
- Alt-tab between two games and the desktop, pause, close and relaunch games,
  turn metrics/overlay on and off repeatedly, change refresh interval, sleep/resume,
  and exit Nitrous. Use an elevated shell to inspect active ETW sessions with
  `logman query -ets`: only the Nitrous-FrameRate session should appear while
  an FPS metric and the overlay are enabled.
- Check all original overlay designs and settings, including multiple metrics,
  size, opacity, themes, and horizontal/vertical layouts. A very wide horizontal
  overlay can run out of screen width; use vertical layout when necessary.
- Compare tray CPU/RAM at idle (FPS disabled) and under gaming load (FPS enabled).
  Run the repository's leak smoke test before promoting to a release.

This initial implementation requires hardware testing. It does not distinguish
application frames from generated/displayed frames and cannot guarantee an
always-on-top overlay in exclusive fullscreen.
