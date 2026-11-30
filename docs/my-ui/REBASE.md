# Upstream update procedure

## Before every upstream update

1. Confirm the exact upstream version/tag being targeted and check the working tree. Do not overwrite an existing backup branch.
2. Create a backup branch named `my-ui-backup-<upstream version>` **before fetching or rebasing**. For example, before a move to 0.20 use `my-ui-backup-0.20`.
3. Fetch and inspect upstream history, then rebase `my-ui` on the intended upstream branch. Do not assume the branch is named `master`; inspect `git branch -r` and tags.
4. Enable `rerere` locally if it is not already enabled.

Example PowerShell sequence after choosing version `<version>`:

```powershell
git status --short
git branch my-ui-backup-<version>
git fetch origin
git branch -r
git rebase origin/master
```

Use the actual target ref selected from the fetched history. Do not run the sequence with the placeholder literally.

## Likely conflict areas

The large merge surfaces are `app/Ui/NitrousDashboard.xaml`, `app/Ui/NitrousDashboard.xaml.cs`, `app/Ui/DashboardViewModel.cs`, and `app/Ui/TrayApplication.cs`. Other likely intersections are `app/Ui/Theme/ThemePalette.cs`, `app/Ui/Theme/ThemeManager.cs`, `app/Ui/ProfilesViewModel.cs`, `app/Managers/ProfileManager.cs`, `app/Managers/DisplayManager.cs`, `app/Managers/StartupManager.cs`, and `app/Helpers/EngineControlSignal.cs`.

## Resolution rule

- Keep upstream's new behavior and reapply the small `my-ui` changes that still fit.
- Never take “ours” or “theirs” wholesale for either large dashboard file.
- Resolve one file at a time, inspect the complete diff, build, and manually review the affected UI and hardware path.
- If the conflict is unclear, abort with `git rebase --abort` and report it. Do not guess at hardware behavior.
- Do not update the registered task, registry values, or running engine while resolving source conflicts.

## Completed update to upstream 0.20

- Before fetching, created my-ui-backup-0.19 at the former my-ui tip (32ae616) and ui-rebuild-backup-0.19 at the former UI tip (380d9d2).
- origin/master and origin/0.20.0 matched at a3e99479c0dc232f05f50c3bf33b4ce69b7007fd.
- The inspected range was origin/0.19.0..origin/0.20.0. Upstream adds TrueHarmony/DTS endpoint controls and diagnostics, per-monitor refresh selection/display timing, and process-watcher WMI subscription cleanup. Overlap was in DisplayManager.cs, dashboard XAML/code-behind, and TrayApplication.cs; upstream also updates the project version. It does not change profile, power/fan, ApplyPowerSettingsAsync, Program.cs, UpdateManager, or ThemePalette, and adds no package/assembly reference.
- Rebased my-ui onto 0.20 with U1 retained. Rebased ui-rebuild onto the updated my-ui; phase commits are d447524, 297f3c5, 2d6b351, c3883ba, d50d381, and ac420ce. Merged UI phases normally into my-ui so each phase remains revertible. The default-on motion correction was folded into phase 3c during rebase.
- Focused integration review covered per-display refresh migration/selection, the upstream display-settings debounce and process-watcher cleanup, dashboard shell/rail, and project version. Build passed with 0 errors; static-gate results are in the latest CHANGELOG entry.
- Backup branch my-ui-backup-pre-ui-merge points to my-ui immediately before the normal UI merge.
