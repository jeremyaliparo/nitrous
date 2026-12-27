# Nitrous

## Keep the notes current

Findings belong in the investigations folder, not in the conversation:
`D:\Users\Jeremy\Software Engineering\personal\nitrosense-investigations\TGP-NOTES.md` is the index,
and the evidence lives in the matching `notes\<topic>.md` file. Open the index, pick the topic file
for the subject, and append with the next section number; update the index only when a current
answer changes. When a session produces something worth keeping - a protocol detail, a measurement,
a firmware quirk, a rejected hypothesis, or a UI constraint found by testing - write it before
the session ends. Do not wait to be asked: a reboot loses the chat, and re-deriving a result costs
another round trip with a tester.

Write down what was measured, on which machine, and how. Cite the file and line when a finding
explains a specific check.

## Branching

Every release line has its own branch, cut from `master` and merged back after the release is
tagged. `master` always reflects the latest stable release; work for the next version never lands
on it directly.

```
0.18.0    the next release line
master    0.17.0, the last stable
```

Test builds and the final release are tagged from the release branch.

## Before a release

Run the leak smoke test against the release candidate, from an elevated PowerShell. It stops any
running Nitrous first, so run it when the tray is not needed. This is the last step before tagging -
test builds are not leak-tested; hand them over straight away so testers get the change sooner. Use
the release candidate's exe:

```powershell
pwsh -NoProfile -File tools/leak-test.ps1 -Exe bin\0.20.0\Nitrous-0.20.0.exe
```

About four minutes: it samples the tray at idle, fires a burst of short-lived processes at the WMI
event path, then opens the dashboard and samples that. Exit code 0 is a pass. Add `-SoakMinutes 10`
when the release changed background polling, event subscriptions or timers - a four-minute window
cannot see a slow leak. Treat a failure as a blocker: the last tray leak grew from 20 MB to 500 MB
in an hour while every shorter sample looked healthy.

## Build and publish

Test builds go to `bin\<release>\Nitrous-<version>.exe` - the folder is the release line, the file name is
the full version including any test suffix, so a tester build is never mistaken for the release:

```
bin\0.14.0\Nitrous-0.14.0-test.36.exe
bin\0.14.0\Nitrous-0.14.0.exe
```

Publish with `publish.ps1`; it reads `<Version>` from `app/Nitrous.csproj`, publishes single-file,
names the file, refuses to overwrite an existing one, and prints the SHA-256:

```powershell
pwsh -NoProfile -File publish.ps1
```

Do not pass `-o bin\publishN` by hand any more, and do not override the version on the command line.

Never tag or publish a release unless asked. The version comes from the csproj; do not override it
with `-p:Version` on the command line or the binary will disagree with the tree.

**Publish once, after the commit.** The informational version embeds HEAD (`0.11.0-test.N+<sha>`),
so a build made before committing names the previous commit and does not match the tree it came
from. Order for every test build: bump the version and changelog, `dotnet build`, commit, then
publish into the next free `publishN`. Do not keep a pre-commit copy; the build already proves it
compiles. If a folder cannot be overwritten because a tester is running it, publish to the next
number and say which one they are on.

## Tools

`tools/` holds the development scripts worth keeping across sessions: the site screenshot
capture (run it elevated), the release-note dry run, the boot-logo probe and the Vibe
reflection harness. The folder is git-ignored on purpose — it is local tooling, not part of the
product — so it stays on this machine and never appears in the repository or the release.

## Search

Two indexes, different jobs - do not use either for the other's work.

- **Source, symbols, call chains:** `codebase-memory-mcp` first and by default (`search_graph`,
  `trace_path`, `get_code_snippet`, `search_code(pattern=...)`). Query the graph for every symbol,
  structure or code-literal question; do not grep/glob `.cs`/`.xaml` source, even for log strings,
  registry values or message text — `search_code` covers those. `grep`/`glob` are only for non-code
  files (logs, reports, notes, root changelog/README) or when the graph genuinely cannot answer
  (unindexed or git-ignored files, graph failing) — and say why you fell back. The graph project
  is the flattened absolute path
  `D-Users-Jeremy-Software-Engineering-personal-nitrous` (confirm via `list_projects`).
- **Notes, plans, PDFs, and `docs/` pages:** `xerj_search` with an explicit `index:`
  (`investigations-docs` for the investigations repo, `nitrous-docs` for this repo's `docs/`).
  Root files like `CHANGELOG.md` are outside xerj — read or grep them directly. Free text
  without `index:` fails as `no-index-under-prefix`, and `xerj_def` takes `symbol`, not `name`.
  Re-index with the `xerj` CLI when docs change (`XERJ_API_KEY` from `C:\Users\Jeremy\data\admin.key`).
- xerj indexes documents only. It deliberately does not index the Nitrous source, so a missing
  hit there means nothing about whether a symbol exists.

## Test builds

Anything handed to testers is never a plain version number. Suffix it:

```
0.10.0-test.1     first tester build of 0.10.0
0.10.0-test.2     the next one, after fixes
0.10.0            the real release, once the testers are happy
```

- Use `-`, never `_`. `0.10.0_test` is not valid SemVer, and the release workflow rejects the tag.
- The suffix is read from `AssemblyInformationalVersion`, which is the only place it survives —
  `AssemblyVersion` is numeric only, so a suffixed build would otherwise display as a plain `0.10.0`.
  It has to be visible in the dashboard header, the tray, the log start line and the diagnostics
  bundle.
- The git tag carries a `v` prefix (`v0.22.0`) while `app/Nitrous.csproj` `<Version>` and the
  `CHANGELOG.md` heading stay unprefixed (`0.22.0`). The release workflow accepts `v[0-9]*` tags and
  strips the `v` before matching the changelog heading, so a mismatch still fails on a pushed tag.
- Test builds publish as GitHub prereleases, so `releases/latest`, the updater's default check and
  the website keep pointing at the last stable build.
- Promoting to a release drops the suffix and reuses the same changelog section.

## Hardware sandbox

`app/Sandbox/` emulates real laptops from sanitized profiles (`an16s-61`, `anv15-52`, `anv15-41`,
`anv16-41`) so real pages and handlers run against deterministic hardware without touching real
devices. It is **test-only**: `IncludeSandbox` defaults false in `app/Nitrous.csproj` (production
builds strip `app/Sandbox/**`, the profile JSONs and every `#if SANDBOX` hook);
`tests/Nitrous.Tests/Nitrous.Tests.csproj` passes `IncludeSandbox=true`, so test builds output to
`bin\sandbox\...` and leave production `bin\...` outputs untouched.

- Run sandbox tests: `dotnet test tests/Nitrous.Tests/Nitrous.Tests.csproj --filter "FullyQualifiedName~HardwareSandbox"`,
  then the full suite.
- In tests: `using var sandbox = HardwareSandbox.Use("anv15-52", seedSettings)` installs the profile,
  `VirtualLaptop` state and an in-memory `SettingsManager` overlay; disposing restores everything
  (never touches HKCU or real hardware). Use `StaUi.Run`/`StaUi.PumpUntil` to construct real WPF
  pages and drive async handlers on the STA thread.
- Profiles live in `app/Sandbox/Profiles/<id>.json`; source new models from
  `nitrosense-reports-private\Reports` diagnostics and commit only sanitized hardware facts and
  behaviour with provenance (no usernames, paths or raw reports). ANV15-41 is WMI brightness with
  reduced `[0,50,100]` steps, so its keyboard backlight control stays hidden/disabled.
- New hardware-dependent UI logic needs a manager method with sandboxable state and a `#if SANDBOX`
  hook in the manager, plus a regression test using the matching profile (Intel vs AMD, EC HID vs
  WMI, reduced steps, lighting controller). Reproduce the model-specific bug in the sandbox before
  fixing it.
- Production guard: `dotnet build app/Nitrous.csproj -c Release`; confirm
  `bin\Release\net10.0-windows\Nitrous.dll` contains none of `HardwareSandbox`,
  `Nitrous.Sandbox.Profiles.`, `VirtualLaptop`, `UseOverlay`. The sandbox emulates manager
  behaviour, not firmware timing; still verify real hardware before release.

## Editing XAML

The `edit` tool rewrites whole XAML files. For `app/Ui/NitrousDashboard.xaml`, splice by line index
in a PowerShell script and re-read the region afterwards to confirm the indentation survived. The
file mixes tabs and spaces, so match on line numbers rather than on whitespace.

## Ground rules

- No speculative hardware writes. Every opcode and value must come from observed Acer behaviour or
  from static evidence in Acer's own software.
- Never wake a sleeping dGPU.
- GPU offsets are positive-only: core `0..300`, memory `0..1000`.
- When a capability cannot be proven, disable or hide the control and say why, rather than letting
  it look like it worked.
