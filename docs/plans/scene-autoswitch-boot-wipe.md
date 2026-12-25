# Plan: scene-autoswitch-boot-wipe

## Objective
An Auto-Switch scene's CPU limits (PPT/EDC/TDC, and its GPU tuning) survive a reboot. The tray's scene watcher no longer treats its own Auto-Switch apply as "active scene deleted", and no longer saves the restored profile limits back into the scene.

## Contract
- Evidence (Alexxutzz 0.25.1 report, `Nitrous-Diagnostics-20261221-165258`, ANV16-41, Daily = Auto-Switch AC scene, 35 W / 80 A EDC / 40 A TDC before the boot): boot 16:51:15 -> `Power: applying Balanced (startup=True)` 16:51:23.951 -> `Scene tuning: auto scene took CPU limits for Balanced` 16:51:24.097 -> `applied 35 W PPT, 80 A EDC, 40 A TDC` 16:51:24.725 -> `Scene tuning: active scene deleted; Balanced own CPU limits restored` 16:51:26.552 (65/140/70) -> `Scenes: 'Daily' now records the changed setting.` 16:51:28.436. Exported `scenes.json` Daily has `cpuPl1=0, cpuPl2=0, cpuTdc=0`. Same sequence on the 20 Dec boot (nitrous.log 17:19:51-55, 0.25.1 after the 17:19:41 updater swap).
- Cause: `StartSceneWatcher` clears `ActiveScene` at tray start (TrayApplication.cs:1890). `ApplyPowerSettingsAsync` applies the Auto-Switch scene with `SceneTuningOverlay` owner `auto` (`_baseApplying = true`, `_startupApplyDone = false`) and writes `ActiveScene` only after the CPU/GPU/audio parts (TrayApplication.cs:1126). A watcher tick inside the ~2.6 s `ApplyAmd` window sees `ActiveId == ""` and `CpuOwner == auto` and runs `RestoreSceneCpuAsync("active scene deleted")`; the next sync then reads `AmdPowerCap_Balanced` (restored base `0,0,0`) and writes it into the scene.
- Fix (frozen): in `StartSceneWatcher` (TrayApplication.cs:1920), end a deleted scene's overlay only when `_startupApplyDone && !_baseApplying && !_sceneApplying && SceneStore.ActiveId.Length == 0`. Extract that condition as `internal static bool TrayApplication.ShouldEndDeletedScene(bool startupApplyDone, bool baseApplying, bool sceneApplying, string? activeId)` and call it from the watcher.
- Unit test (frozen): `tests/Nitrous.Tests/TraySceneCycleTests.cs` covers the predicate: false before startup apply done, false while `_baseApplying`, false while `_sceneApplying`, false with an active id; true only when idle and the active id is cleared.
- Unchanged: `StartSceneWatcher`'s `ActiveScene` clear, the Auto-Switch write order, `SyncActiveSceneFromManualChanges` logic, `SceneStore`/`SceneTuningOverlay` API and settings keys, all hardware writes and opcodes.
- Preserve pre-existing dirty `AGENTS.md` and untracked `docs/compact-skins-showcase.html`; do not commit them. No version/changelog bump or publish (not asked).

## Decisions
- Guard the watcher instead of reordering the Auto-Switch `ActiveScene` write: also covers an active scene deleted while its own `ApplySceneAsync` is still running.
- One small `internal static` predicate so the race is unit-testable without instantiating the tray/WinForms engine.
- No change to the sync logic: the guard removes the only path that let the live base value differ from the scene while the scene was still marked active.

## Slices
- [x] S1 guard + unit test (TrayApplication.cs, TraySceneCycleTests.cs)
- [x] S2 note the finding in nitrosense-investigations `notes/power-modes-cpu.md` §23.286 (diagnostics evidence + rejected alternatives)

## Delegation
- [S1] executor wt-scene-autoswitch-boot-wipe, commit `a5bc03d` → verifier PASS (`dotnet build app\Nitrous.csproj` exit 0, 0 warnings/errors; `dotnet test tests\Nitrous.Tests\Nitrous.Tests.csproj` 318/318; diff only TrayApplication.cs +6/−1, TraySceneCycleTests.cs +33) · ui: PASS (compact Setup render intact, non-visual tray guard).
- [S1 final] merged tree `0.26.0` at `23cfa71` (fix `a5bc03d`, plan commit `23cfa71`; worktree removed; dirty AGENTS.md + untracked showcase untouched) → verifier PASS (`dotnet build app\Nitrous.csproj` exit 0, 0 warnings/errors; `dotnet test tests\Nitrous.Tests\Nitrous.Tests.csproj` 318/318; `git diff ace0071..HEAD --stat` = TrayApplication.cs, TraySceneCycleTests.cs, docs/plans/scene-autoswitch-boot-wipe.md).
- [S2] executor on nitrosense-investigations (not a git repo, no commit) → verifier FAIL once (20 Dec boot labelled 0.24.0; log L2932 says 0.25.1) → fixed → re-verified PASS (§23.286 at power-modes-cpu.md:2181; timestamps/values/scenes.json/settings/code claims all match; TGP-NOTES.md unchanged; ui: n/a).

## Next move
Closed. Test build `0.26.0-test.5` built and published (`bin\0.26.0\Nitrous-0.26.0-test.5.exe`, SHA-256 `EB533087…6241`, commit `32eb425`) with the `## 0.26.0` `### Fixed` bullet; see `docs/plans/release-0-26-0-test5.md`. Alexxutzz confirmed on 2026-12-25 that after installing test.5 and re-entering the Daily scene's PPT/EDC/TDC once, the settings saved after a restart. Local `0.26.0` not pushed/tagged.

## File map
app/Ui/TrayApplication.cs — tray engine: `StartSceneWatcher` deleted-scene check, `ApplyPowerSettingsAsync` auto scene, `RestoreSceneCpuAsync`, `SyncActiveSceneFromManualChanges`
app/Managers/SceneTuningOverlay.cs — scene CPU/GPU overlay snapshot/restore, owner `auto`
app/Managers/SceneStore.cs — scenes JSON, `ActiveScene`/`SceneRequest`/`SceneSavedAt` keys
tests/Nitrous.Tests/TraySceneCycleTests.cs — tray scene unit tests
