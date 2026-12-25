# Plan: release-0-26-0-test5

## Objective
Publish test build `0.26.0-test.5` from local `0.26.0` HEAD (`dbca48025f3a3197ac2b4096d4651f8bdf9dbb64`) carrying the Auto-Switch scene boot-wipe fix (`a5bc03d`) for Alexxutzz. Stop before push/tag/GitHub release.

## Contract
- `app/Nitrous.csproj` `<Version>` = `0.26.0-test.5` (only that change in the csproj); `CHANGELOG.md` keeps the existing `## 0.26.0` section and adds one `### Fixed` bullet after the existing Fn-backlight bullet (no date until release prep; no other restructuring).
- Version/changelog commit sits directly on `dbca48025f3a3197ac2b4096d4651f8bdf9dbb64`; publish only after that commit so embedded informational version names the same HEAD.
- Worktree Release build 0 warnings/errors, full tests pass (expect 318/318), release-note dry run `pwsh -NoProfile -File tools/check-release-notes.ps1 -Version 0.26.0` exit 0; S1 verifier PASS; ff-merge into local `0.26.0`; final merged-tree verifier repeats build, tests and dry run and passes.
- Publish via `pwsh -NoProfile -File publish.ps1` on `0.26.0` to `bin\0.26.0\Nitrous-0.26.0-test.5.exe`; artifact verifier confirms exists, size, SHA-256, ProductVersion `0.26.0-test.5+<commit sha>`; `bin\0.26.0\Nitrous-0.26.0-test.{1,2,3,4}.exe` untouched; no release exe; other bin release folders untouched.
- Preserve pre-existing dirty `AGENTS.md` and untracked `docs/compact-skins-showcase.html`; do not commit them.
- No leak test for test builds; no push/tag/GitHub release; no hardware writes.

## Decisions
- Ship as `0.26.0-test.5` on the existing `0.26.0` branch (fix commit `a5bc03d` already merged there); no new branch.
- Changelog bullet under `## 0.26.0` `### Fixed`, user-facing, mentions that a scene already reset by an earlier build needs its values re-entered once.

## Slices
- [x] S1 version bump + changelog in worktree `test-build-0-26-0-test5` from `dbca480`, build/test/dry-run, commit, verifier
- [x] S2 ff-merge into local `0.26.0`, final merged-tree verifier, publish, artifact verifier
- [x] S3 commit the plan updates and draft the Alexxutzz reply

## Delegation
- [S1] executor worktree `test-build-0-26-0-test5` → commit `32eb42504947e825a37aa33f183dd23c6ff3fc56` (2 files: csproj `0.26.0-test.5`; CHANGELOG `## 0.26.0` `### Fixed` Auto-Switch bullet). Verifier PASS — Release build exit 0 (0 warnings/errors), 318/318 tests, dry run `-Version 0.26.0` exit 0 (`Nitrous 0.26.0`, marker stripped).
- [S2] executor main repo: ff-merged `0.26.0` from `dbca480` to `32eb425`; worktree removed; pre-existing dirty `AGENTS.md` + untracked showcase untouched. Final merged-tree verifier PASS — Release build exit 0 (0 warnings/errors), 318/318 tests, dry run exit 0; test.5 absent pre-publish; test.1–4 hashes intact. Published via `pwsh -NoProfile -File publish.ps1` exit 0. Artifact verifier PASS — `bin\0.26.0\Nitrous-0.26.0-test.5.exe`, 3,863,343 bytes, ProductVersion `0.26.0-test.5+32eb42504947e825a37aa33f183dd23c6ff3fc56`, SHA-256 `EB533087EC3B2D7C69BB2F5880FC738002060F0360FDE258E3146D23218E6241`; test.1–4 hashes untouched, exactly 5 files in `bin\0.26.0`, no release exe, no other `bin\0.x` folder written, no tag at HEAD.

## Next move
Closed. Test build `0.26.0-test.5` is at `bin\0.26.0\Nitrous-0.26.0-test.5.exe` (Auto-Switch scene fix `a5bc03d`). Alexxutzz confirmed on 2026-12-25 that settings saved after a restart. Local `0.26.0` is at `fa1dd62` (+ plan update commit), not pushed, not tagged, no GitHub release; test builds are not leak-tested.

## File map
app/Nitrous.csproj — version `0.26.0-test.5`
CHANGELOG.md — `## 0.26.0` `### Fixed` gains the Auto-Switch scene bullet
bin/0.26.0/Nitrous-0.26.0-test.5.exe — published artifact
docs/plans/release-0-26-0-test5.md — this plan
