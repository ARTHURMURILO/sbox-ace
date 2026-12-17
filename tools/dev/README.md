# S&box editor augmenter (`editor-ctl`, `probe-run`, `harness_input`)

The S&box editor already ships a live MCP bridge (`sbox-cli`) with scene, asset, compile,
play, UI, network and console tools. These scripts are an **agent-oriented layer on top of
that bridge**: deterministic waits, scripted play scenarios, real input binds, live UI
interaction, failure reporting, and one-command access to any registered MCP tool.

## Scope and platforms

- **Validated on:** the ACE addon (`packages/ace`), a Sandbox-mode project, and a fresh
  minimal compiled game project (`/tmp/harness-second`, `game.minimal`) for lifecycle,
  multi-instance and compile-failure paths. Single-player + editor only.
- **Linux** (`fcntl` locks, `/proc` PID checks, `setsid`/`nohup` in `sbox-editor`, `/tmp`).
  `sbox-cli` can launch on Windows; these scripts do not.
- **Sandbox-gamemode helpers:** `equip` (`PlayerInventory.SetToolMode`), `menu on/off`
  (`SpawnMenuHost.TogglePin`), and the default UI selectors (`toolstab`, `.settings-body`)
  assume the official Sandbox mode. Other games should use `--exec` + raw `call` and pass
  their own panel selectors. Everything else (editor lifecycle, console/transcript, compile,
  run C#, play/stop, bind presses, UI dump/click/scroll/shot, generic column/selector waits)
  is game-agnostic.
- The harness never touches the user's desktop or focuses game windows. Binds are injected
  in-engine through `Sandbox.Input.OnButton`, UI clicks through `Panel.CreateEvent`.
  `run_csharp`/`--exec` execute with full editor privileges and no undo; trust accordingly.
- It can attach to/reopen/close **any** `sbox-dev` editor for the project, including one a
  human opened. Dirty scenes are refused by default (see Safety), and `close` now requires a
  target or `--all`. There is still no "harness-owned editor" registry: another agent's
  manual editing session on the same project is only protected by the per-project lock for
  `probe-run`, not for ad-hoc `editor-ctl` actions.

| File | Role |
|---|---|
| `tools/dev/editor-ctl` | Ad-hoc editor driver: list/status/call/search/tools, console, compile, check, run C#, play/stop, scenes/scene, screenshots, UI dump/shot/wait/scroll/click, bind press/release/binds, equip/menu, warm/close. |
| `tools/dev/probe-run` | One-command scripted play scenario: editor reuse/launch → compile preflight → scene? → probe? → play → ready? → equip/menu/exec/press → marker/fixed/UI-ready wait → UI scroll/click/dump/shot + camera shot → release/stop/cleanup → streamed transcript + timing + exit code. |
| `tools/dev/harness_input.py` | Shared in-engine bind simulation (`Input.OnButton` + action→key mapping). |
| `tools/dev/sbox-cli` / `sbox-editor` | Thin wrappers for the bundled CLI and editor launch. |

## Quick start

```sh
# What is running?
tools/dev/editor-ctl list

# Warm an editor (reuses matching editor; up to 2 editors; 38-90 s cold)
tools/dev/editor-ctl warm packages/ace

# Inspect: status, Code compile diagnostics, script diagnostics, console, any MCP tool
tools/dev/editor-ctl status --pid 12345
tools/dev/editor-ctl compile --pid 12345            # Code/ compilers only; exit 1 on errors
tools/dev/editor-ctl check --pid 12345              # compile + recent console .csx diagnostics
tools/dev/editor-ctl console --tail 40 --grep 'PASS|FAIL' --pid 12345
tools/dev/editor-ctl search ui
tools/dev/editor-ctl call list_scenes '{}'

# Drive play mode + live UI
tools/dev/editor-ctl play --pid 12345
tools/dev/editor-ctl equip ace_armor --pid 12345
tools/dev/editor-ctl menu on --pid 12345
tools/dev/editor-ctl press reload --pid 12345
tools/dev/editor-ctl ui-scroll bottom --pid 12345
tools/dev/editor-ctl ui-click --text Ceramic --pid 12345
tools/dev/editor-ctl ui-shot /tmp/armor.png --panel toolstab --pid 12345
tools/dev/editor-ctl stop --pid 12345
tools/dev/editor-ctl close 12345                    # or `close --all`; bare `close` errors

# Whole scenario in one command (warm editor, ~3 s), auto-waits on the menu/panel:
tools/dev/probe-run packages/ace --equip ace_armor --menu-hold \
  --ui-click text:Ceramic --ui-shot /tmp/armor_ceramic.png
```

## Result semantics and exit codes

`probe-run` returns a real result now; do not treat "it ran" as a pass.

| Exit | Meaning |
|---|---|
| `0` | **OK**: marker/window/UI work completed, no failure marker and no problems. |
| `1` | **FAILED**: matched marker was `FAIL`/`FAILED`/`Exception when calling`/a script diagnostic; or a problem was recorded (UI not ready, scroll/click bad-root/not-visible, UI shot/dump/camera shot failed or unwritable, release/play_stop/cleanup failure, `--ui-click` target missing, script diagnostics seen during the run). Problems are printed and listed in the transcript as `# probe-run: problem: …`. |
| `2` | **ERROR**: CLI/argument validation, missing `--exec` file, compile preflight failure, `--ready` timeout, equip/menu/exec/press failure, failed `play_start`/scene open, aborted run. Post-play failures abort cleanly (release held binds, `play_stop`, remove temp objects/save). |
| `3` | **TIMEOUT**: no line matched `--until`/default probe marker within `--timeout` (default 600 s). |

The final stdout and transcript contain `# probe-run: timing: …` and
`# probe-run: RESULT OK|FAILED|TIMEOUT (exit N)`.

`editor-ctl`: `check` and `compile` exit `1` on diagnostics, `2` on errors/timeouts/still
building; `play`/`stop` exit `2` if the state never changes; `press`/`release`/`equip`/
`menu`/`ui-scroll`/`ui-click`/binds/run propagate nonzero/coded failures instead of
printing and exiting 0. `call` propagates the MCP tool's exit code.

## `editor-ctl` command reference

| Command | What it does |
|---|---|
| `list` | Running instances as JSON. |
| `status [PROJECT] [--pid PID]` | `editor_status` JSON (project, active scene, play/compile state, paths). |
| `warm [PROJECT] [--timeout 180]` | Ensure an editor is open for the project and answering MCP. Reuses a matching editor; launches alongside one other; evicts an idle, clean other editor only when two are already open. Prints a hint every 20 s if MCP does not answer (e.g. compile-failed modal). |
| `close [PID\|PROJECT] [--all] [--force]` | Close editor process(es). **A target, `--all` or a project is required** (bare `close` exits 2). Refuses PIDs that are not `sbox-dev`, and refuses editors with unsaved scene changes unless `--force`. |
| `call TOOL [JSON\|@FILE] [--timeout SEC]` | Call any registered MCP tool; prints raw result; propagates exit code. |
| `search QUERY... [--json]` | `search_tools`; compact one line per tool + args, or raw JSON. |
| `tools [--toolset NAME] [--json]` | List toolsets, or one toolset's tools + argument schemas. |
| `console [--tail N] [--grep RE] [--level LEVEL] [--since CURSOR] [--all] [--out FILE]` | Read the editor/game console. `--tail` counts **entries** (one entry can be multi-line, e.g. stack traces); `--level Trace\|Info\|Warn\|Error`; noise (Vulkan/FPL/hotload chatter) filtered unless `--all`; prints the new cursor for incremental reads. |
| `compile [--wait SEC] [--json]` | Wait for an in-flight build, print per-compiler state and diagnostics for **compiled `Code/`**; exit 1 on errors, 2 if still building. Does **not** see `.csx` script errors. |
| `check [--wait SEC] [--since CURSOR] [--ignore REGEX] [--json]` | `compile` + `.csx`/hotload/runtime diagnostics scanned from the recent console (`error CS/SB…`, `.csx(line,col)`, `Exception when calling`, `unavailable in this script module`, `no longer current`, `SCRIPT ERROR`). Exits 1 on any. `--ignore` filters known optional-module noise (on standalone ACE, absent Wirebox produces baseline `ace/compat/wirebox` `SB2000` diagnostics; `--ignore 'compat/wirebox\|acewire'` clears them); `--since` scopes to entries after a cursor. Console is bounded (~255 entries observed), so old diagnostics can scroll away. |
| `run FILE\|-` | Run a `run_csharp` body from a file (line numbers in compile errors) or stdin. |
| `play [--wait SEC]` / `stop [--wait SEC]` | `play_start` / `play_stop`, then poll until `IsPlaying` matches; exit 2 if it does not. |
| `scenes` / `scene PATH` | List open scenes / open a scene asset (refuses while playing). Does not restore the previous active scene; opening a scene on a human's editor changes their active tab. |
| `shot PATH [--no-ui] [--width W] [--height H]` | In-game camera screenshot (world + HUD/overlay; `--no-ui` excludes UI). |
| `ui-dump [SELECTOR] [--depth N] [--out FILE] [--styles] [--style-filter S]` | Live UI panel tree: paths, classes, rects, text, child counts (depth default 4). |
| `ui-shot PATH --panel SELECTOR [--padding N]` | Screenshot one live panel, cropped to its rect. |
| `ui-wait SELECTOR [--timeout SEC]` | Wait until a panel exists with non-zero layout; prints `path WxH`. |
| `ui-scroll VALUE [--panel SELECTOR]` | `bottom`, `top`, `+N`/`-N` px, or absolute `N`; default `.settings-body`; rejects non-finite values; returns settled ScrollOffset/ScrollSize or exits 2 on bad root/child. |
| `ui-click TARGET [--text SUBSTR] [--event NAME]` | Fire a panel event (default `onclick`), bubbling like a real click; `TARGET` selector/path, or `--text` to click the first panel whose text contains SUBSTR. Refuses `not-visible` panels (checks `Panel.IsVisible`). Does not hit-test, scroll into view, or simulate hover/focus/drag. |
| `equip TOOL` | Equip a `ToolMode` on the local player (waits for the player to spawn). |
| `menu on\|off` | Pin/unpin the spawn menu (`SpawnMenuHost.TogglePin`; no scene edit/relaunch). |
| `press ACTION [--hold SEC] [--leave-down]` | Press an input bind in-engine (`Input.OnButton`); default hold 0.15 s, then release. |
| `release ACTION` | Release a bind left down by `press --leave-down`. |
| `binds` | List live input actions: `Name | key | origin`. |

## `probe-run` reference

Order of a run:

1. **Validate args up front** (before acquiring a slot or touching an editor): numeric
   flags finite/in range, regexes (`--until`, `--grep`, `--ready`), tool/component/action
   names, `--press` specs, `--ui-scroll` values, `--exec` files exist, output paths are not
   directories, `--ui-click` targets non-empty. Duplicate `--probe` names are rejected.
2. Acquire a run slot + per-project lock; reuse matching editor, or launch one.
3. **Dirty guard**: if the editor reports unsaved scene changes, refuse (exit 2) unless
   `--allow-dirty` — probe runs save the scene. `--reopen` and eviction also skip/refuse
   dirty editors.
4. Wait for `editor_status` (scene present, not compiling); **compile preflight** — if
   `compile_status` reports errors, print them and abort (exit 2). `--allow-compile-errors`
   skips this and also suppresses the post-run script-diagnostic failure. (A pre-existing
   `.csx` error in the console is not scanned here; broken scripts normally surface when
   the probe object fails to add, when `probe-run` aborts with recent script diagnostics, or
   as a post-run problem if any script diagnostic appears in this run's console lines.)
5. `--scene PATH` → `open_scene` (must not be playing).
6. Read console cursor; sweep leftover `ProbeRun_*` objects (exact `ProbeRun_` name prefix
   only, not substring matches).
7. `--probe COMPONENT` (repeatable) → add `ProbeRun_<COMPONENT>` object(s) + save scene; on
   failure abort with recent script diagnostics.
8. If the scene changed, relaunch the editor, re-check compile, reopen `--scene` if given,
   re-find temp objects.
9. `play_start`.
10. `--ready REGEX`: wait for that console line before setup (default `--ready-timeout 120`) —
    use for cold loads / non-ACE games (e.g. `--ready 'game.load success'`). Lines seen during
    readiness are kept for marker matching.
11. `--equip TOOL` (polls for local player, up to 90 s); `--menu-hold` (polls host/open up to
    90 s); `--exec FILE` (repeatable, `run_csharp` body); `--press SPEC` (repeatable). Any
    failure aborts cleanly (exit 2).
12. Wait for the end condition:
    - `--probe` or `--until`: wait for a marker line, then hold `--wait` seconds (default 1.0 s
      probe / 0.8 s until). A marker matching `FAIL|FAILED|Exception when calling` or a script
      diagnostic is a failure (exit 1) and is tagged `[FAILURE MARKER]`.
    - explicit `--wait N`: fixed window counted **after setup** (post-ready/equip/menu/exec/
      press), then hold.
    - none of those and UI work requested (`--ui-shot`/`--dump`/`--ui-scroll`/`--ui-click`):
      condition-waited — wait until the menu (if pinned/held) is open and each target panel
      has layout, then capture.
13. UI capture: wait for ready → `--ui-scroll` (repeatable) → `--ui-click` (repeatable;
    `text:SUBSTR` or selector/path) → `--dump` → `--ui-shot`; optional `--shot` camera
    screenshot. Any wait/scroll/click/dump/shot failure is recorded as a problem → exit 1.
14. Release binds left down (after UI capture so `spawnmenu@hold` keeps the menu open).
15. `play_stop` (+ poll `IsPlaying` false); delete temp objects + save scene; final console
    sweep; scan collected lines for script diagnostics (problem → exit 1 unless
    `--allow-compile-errors`).
16. Print/write timing (`total`, `editor-ready`, `[relaunch+]play-start`, `setup`, `wait`,
    `ui`, `stop+cleanup`) and `RESULT`; exit 0/1/3. The editor is left **warm** by default
    (`--close` closes; `--auto-close-after SEC` schedules a PID-checked close).

| Option | Notes |
|---|---|
| `project` | `.sbproj` or project folder (must be a real `.sbproj`; arbitrary files are rejected). |
| `--scene PATH` | Scene asset path (e.g. `scenes/testing_scene.scene`), opened before play and again after a relaunch. **Validated only for the project's StartupScene in this repo** (`testing_scene`); a different scene combined with `--probe`/relaunch is untested and may fail because play loads the StartupScene. Leaves that scene active; does not restore the previous one. |
| `--probe COMPONENT` | Temporary `ProbeRun_<COMPONENT>` object(s), repeatable (unique names); scene is saved/reloaded via editor relaunch. Default marker is broad (`PASS (`/`PASS —`/`FAIL`/responses) and can match an unrelated auto-probe in a shared scene; use `--until '<YourProbe>: PASS'` for a scoped marker. Not a test framework: probe code/assertions live in project scripts. |
| `--until REGEX` / `--wait SEC` | Stop on console regex / hold after marker. Without marker, fixed window starts after setup. Omit `--wait` with UI options to wait on UI state instead. |
| `--timeout SEC` | Max wait for marker / overall timeout; default 600; finite > 0. |
| `--ready REGEX` / `--ready-timeout SEC` | Wait for a console line after `play_start` before setup (default 120 s). Use for cold/non-Sandbox scenes; `--exec`/`--press` run immediately after setup otherwise. |
| `--grep REGEX` / `--all` | Printed-output filter; errors/FAIL/.csx diagnostics always print. The transcript keeps console lines read during the run (see bounded-buffer note). Invalid regex is rejected up front. |
| `--log PATH` | Transcript path (default `/tmp/probe-run-<ident>-<ts>.log`); **streamed live**; relative paths resolve to repo root. |
| `--shot PATH` / `--no-ui` / `--shot-width` / `--shot-height` | In-game camera screenshot; failure is a problem (exit 1). |
| `--reopen` | Close and relaunch this project's editor (dirty guard applies). Auto-retries once on stale-module diagnostics in **this run's** transcript (custom `--log` included). |
| `--no-take-slot` | Never close another project's editor; fail if both slots are occupied. |
| `--keep-open` / `--close` / `--auto-close-after SEC` | `--keep-open` is a no-op (warm default); `--close` closes; auto-close schedules `kill -TERM` only if `/proc/<pid>/cmdline` still says `sbox-dev`. |
| `--no-cleanup` | Leave temporary probe objects in the scene (reported; exit not failed for intentional leftovers). |
| `--allow-dirty` | Run/save/reopen against an editor with unsaved scene changes (default: refuse). |
| `--allow-compile-errors` | Skip compile preflight and post-run script-diagnostic failure. Cannot bypass a cold-launch compile-failed modal (MCP is down); use on a warm editor only. |
| `--equip TOOL` | `PlayerInventory.SetToolMode(tool)` after polling for `Player.FindLocalPlayer()`; name must be `[A-Za-z0-9_.-]+`. |
| `--menu-hold` | Pin spawn menu via reflection (`SpawnMenuHost.TogglePin`); no scene edit, no relaunch. `--press spawnmenu@hold` is the real-bind equivalent. |
| `--exec FILE` | Run a `run_csharp` body after equip/menu and before presses; repeatable; existence validated up front; result printed/logged. Cold-load caveat: it runs right after `play_start` (or `--ready`); await readiness inside the script if it depends on the scene. |
| `--press ACTION[@SEC\|@hold]` | Press a real bind after setup; repeatable. `ACTION` = 150 ms tap; `ACTION@0.5` = hold 0.5 s; `ACTION@hold` = stay down until after UI capture. |
| `--ui-scroll VALUE` | Repeatable; default panel `.settings-body`. `bottom`, `top`, `+N`, `-N`, `N`; validated up front. |
| `--ui-click TARGET` | Repeatable; selector/path or `text:SUBSTR`. Fires `onclick` with bubbling; hidden (`IsVisible == false`) or bad target → problem (exit 1). |
| `--dump PATH` / `--dump-depth N` | Save `ui_panel_dump` JSON (`--dump-depth` 0–32; default 3, use 30+ for sheet children). |
| `--ui-shot PATH` / `--panel SELECTOR` | Screenshot one panel (default `toolstab`). |
| `--equip`/`--menu-hold`/`--ui-*` without `--menu-hold` | A UI target `toolstab` or `.settings-body` requires the spawn menu; without `--menu-hold`, a held `spawnmenu` press, or an `--exec` script (which may open/pin the menu itself — then the runner waits for it like `--menu-hold`) the run fails up front with a hint. |

### Transcript and console limits

- The transcript is created at run start and appended as lines arrive: `# probe-run:`
  milestone lines (`equip`, `menu pin`, `exec`, `press`, `ready`, `UI ready`, scroll/click,
  captures, `removed`, `release`, `problem`, `aborting run`), raw console lines, hit
  `TIMEOUT`, the final `timing` and `RESULT` lines, and the post-run exit code. Relative
  `--log` resolves to repo root; pass a path under `docs/reports/logs/` to keep evidence
  in-repo (`.gitignore` whitelists that directory).
- Console is **bounded** (255 entries buffered observed in ACE, `read_console` limit 500 and
  returns the newest ≤500 entries after the cursor). `probe-run` reads once per poll; if the
  cursor advances by more entries than were readable (ring rolled over or >500 arrived
  between polls) it records a `console gap` problem (exit 1) because a marker could have been
  among the missing entries. "Transcript has all console lines" means all lines it could
  read during the run, not an unbounded log; poll often (waits already poll at 0.15–0.25 s)
  or use `--ready` to shorten setup gaps on verbose games.
- Late console output (UI handler logs, release, stop, cleanup) is collected before the
  transcript closes. UI-handler logs triggered by clicks appear after the click event
  (verified: `AceArmorTool: material = Cer`).
- `--wait` with `--probe`/`--until` holds after the marker; without marker it counts from
  after setup — not from `play_start`.

## Input bind simulation

`press`/`release` and `probe-run --press` land on the engine's own input event entry point:

```csharp
Sandbox.Input.OnButton(ButtonCode, keyboardCode, down)   // internal, called by reflection
```

The action's `KeyboardCode` is read from the live `InputAction` table
(`FindInputActionByName`), lowercased for mapping (live codes are mixed-case: `Q`,
`MOUSE4`, `MWHEELUP`, …), mapped to `NativeEngine.ButtonCode`, and sent with the original key
string. That keeps custom bindings working and makes `Input.Down` stay true across frames
and `Input.Pressed` fire on the down frame, exactly like a real key.

Do **not** use `Input.SetAction`: it only survives the current input frame, so a one-shot
call never holds a key or fires `Pressed`-driven tool actions (the cause of the earlier
spawn-menu failure).

Verified live on 2026-12-16: `spawnmenu` via `Q` opens the spawn menu while held and closes
on release; `attack1`/`attack2`/`reload`/`use`/`Forward`/`Run`/`Walk`/`Duck`/`Slot1`/
`InspectMenu`/`invprev`/`SlotPrev`/`SlotNext` all report `Input.Down == true` while held and
false after release; `reload` with the ACE armor tool equipped runs the tool's registered
Reload action. Live action table (`editor-ctl binds`):

`Forward W · Backward S · Left A · Right D · Jump Space · Run Left Shift · Walk Left Alt ·
Duck Left Ctrl · attack1 MOUSE1 · attack2 MOUSE2 · Reload R · ToolMenu MOUSE3 · Use E ·
Snap Left Alt · Symmetry T · Slot1..0 · SlotPrev/Next wheel · View B · PhotoMode N ·
Voice X · Drop G · Flashlight F · Score Tab · Chat Enter · Die U · Spray T · InspectMenu C ·
Undo Z · SpawnMenu Q · Noclip V · invprev MOUSE4`

Limits:

- Only each action's primary keyboard/mouse binding is synthesized. Arbitrary chords or
  modifiers (e.g. Ctrl+Z) are not; hold two binds together with two `@hold` presses
  (released in reverse after capture).
- No mouse look/aim or pointer-lock camera movement. Movement binds work through
  `Forward`/`Backward`/`Left`/`Right`; camera orientation is unchanged, so aimed world
  interactions cannot be driven by `press` alone.
- No UI keyboard/text-entry events (typing into a focused text field).
- Controller input is not synthesized.

## Live UI interaction

- Selectors follow the engine MCP `ui` toolset: element/type token (`toolstab`, `Button`,
  `div`), `.class` (`.settings-body`), `#id`, space-separated descendants;
  `toolstab.tab` = element `toolstab` + class `tab`. **Not** CSS `.toolstab` for an element
  name. Dump paths (`0/2/...`) also work.
- `ui-click` resolves the panel, checks `IsVisible`, calls `Panel.CreateEvent("onclick",
  null, null)` and lets the event bubble. Clicking a `Label` inside a `Button` reaches the
  button's `onclick` listener (verified: ACE armor material buttons switch material to
  RHA/Ceramic/Titanium and the sheet info/row update). Hidden or missing targets fail.
  This fires event handlers, not raw pointer hover/focus/drag or hit-testing; use
  `editor-ctl call ui_hit_test '{"x":..,"y":..}'` / `ui_pixels` for geometry/colour checks.
  `ui-click --text` picks the first exact (case-insensitive) text match, preferring
  button/link types, with no scope/nth syntax; `--text`/`text:` can match a label in an
  unrelated part of the tree.
- `ui-scroll` calls `TryScrollToBottom`/`TryScroll`/`ScrollTo` then polls until the offset
  settles. `.settings-body` already scrolls natively; ACE Menu overflows by 207 px (verified
  `offset.y 0 → 207`), while the shorter ACE Armor Properties sheet fits (no scroll needed).
- `ui-wait` and probe-run's auto-wait require a panel's `Rect.W/H > 0` so layout has landed.
- Scroll/click path traversal assumes play-time roots are `ScreenPanel` roots followed by
  `WorldPanel` roots (which is what the MCP dump produced in play). If a `PanelWindow` root
  is present in play, MCP path indices could shift — prefer selectors for scroll/click.
- Not covered: text entry, hover, drag, right/middle click on UI, raw wheel input, per-click
  re-waiting (all click targets are waited for before the click loop, and clicks are spaced
  80 ms), `--within`/nth selectors. Multi-step UI flows that need a target to appear only
  after an earlier click should use `editor-ctl` interactively or `--exec` + `call`/probes.

## Determinism and timing

- **Condition waits** replace sleeps: `--equip`/`--menu-hold` poll their targets (50 ms
  loops, up to 90 s), `--ready` polls the console, UI capture polls for menu open + each
  target panel laid out, `play_stop` polls `IsPlaying` (0.15 s), `compile --wait` polls
  `IsBuilding` (0.25 s), console polling runs at 0.15–0.25 s during waits.
- **Automatic UI readiness**: `probe-run ... --equip X --menu-hold --ui-scroll bottom
  --ui-shot out.png` needs no `--wait`; it captures as soon as the menu/panel is laid out.
  Max UI wait is **25 s** when equip/menu-hold/held-menu is involved, **90 s** otherwise
  (bounded by `--timeout`); a timeout is a problem (exit 1), not a silent success.
- **Readiness for cold projects**: `play_start` returns before the scene is live. Use
  `--ready REGEX` (e.g. `game.load success`, `AceWorld ready`) before `--exec`/`--press`/
  UI when needed; `--equip`/`--menu-hold`/UI/auto-wait/`--probe` markers already wait for
  their own conditions. `--wait N` starts after setup; it is not a readiness signal.
- **Live transcript** (`--log`): created before editor work and appended as lines arrive,
  with milestone lines, problems, timing and RESULT, so another process can `tail -f` it or
  wait for a marker.
- **Timing line**: `total`, `editor-ready`, `[relaunch+]play-start`, `setup`, `wait`, `ui`,
  `stop+cleanup`.

Measured on 2026-12-16 (engine 26.12.15b; warm ACE editor; transcripts in
`docs/reports/logs/`):

| Scenario | Result |
|---|---|
| Armor properties + `ui-click text:RHA` + UI shot (`ui_ace_armor_properties.log`) | **3.2 s**; UI ready 0.17 s |
| Armor Ceramic click + UI shot (`ui_ace_armor_ceramic_selected.log`) | **3.2 s**; UI ready 0.18 s; console `material = Cer` captured |
| Ceramic then RHA in one run (`ui_ace_armor_ceramic_then_rha.log`) | **8.2 s** (includes hotload settle); both `material = …` lines and refreshed info label captured |
| ACE Menu top / scrolled (`ui_ace_menu.log`, `ui_ace_menu_scrolled.log`) | **2.7 s** / **3.1 s**; scroll offset 207 |
| Menu opened by real Q bind (`ui_ace_menu_via_q.log`) | **2.9 s**; Q held, released after capture |
| `--press reload --wait 2` on armor tool (`press_reload.log`) | **4.6 s**; tool's Reload action ran |
| Scoped marker during setup (`--until 'PASS setup gun'`) | **2.6 s** (was swallowed before; regression-tested) |
| `--scene scenes/testing_scene.scene --probe AceArmorToolProbe` (`probe_armor_tool.log`) | **56.1 s** total; relaunch+play-start 43.8 s, wait 11.6 s; probe PASS; temp object removed |
| Cold editor launch (fresh minimal game project) | **38 s**; cold ACE first launch measured ~75–90 s |
| Second project `probe-run --wait 2` on warm editor | **2.8 s**; its first scene load logged `game.load success 35858ms` after `play_start` — fixed `--wait` ended before the scene loaded |

### Compile/script diagnostics and the compile-failed modal

- `.csx` addon scripts have **no Code compile step**: `compile_status` lists built-in
  compilers only (`local.menu`, `toolbase`, …) and reports OK even when addon scripts are
  broken. `editor-ctl compile` is therefore only a `Code/` gate. Use `editor-ctl check` to
  also scan recent console `.csx`/hotload diagnostics; on standalone ACE without Wirebox,
  the baseline `ace/compat/wirebox` + `acewire*` probe diagnostics show up as `SB2000`
  errors — filter with `--ignore 'compat/wirebox|acewire'` or scope with `--since`.
- `probe-run` preflight uses `compile_status` (Code/). Script problems are caught when
  adding a probe fails (recent diagnostics are printed), or when script diagnostics appear
  in the run's console lines (problem → exit 1).
- Cold launch with a compile failure shows S&box's modal **"Project compilation failed"**
  ("Continue Anyway" / "Open Solution" / "Close Project"); the editor does not answer MCP
  while it is open. `warm`/`probe-run` print a hint every 20 s and time out (180 s `warm` /
  300 s editor wait) instead of hanging; only a human can dismiss the dialog. Tested: after
  "Continue Anyway", `editor-ctl compile` printed the 6 errors with `file:line` and
  `probe-run` preflight exited 2 with the same diagnostics. `--allow-compile-errors` cannot
  bypass the modal (MCP is unreachable); it only helps on a warm editor.

## Raw MCP access (anything not wrapped)

`editor-ctl call TOOL [JSON|@FILE]` reaches every registered tool; `search`/`tools` discover
names/schemas live (the registry changes as code hotloads and addons register tools). Common
toolsets: `scene`, `scenefile`, `component`, `asset`, `play`, `animgraph`, `editor`, `ui`,
`network`, `package`, `log`, `hammer`, `perf`/`profiler`, plus `run_csharp`, `read_console`,
`call_tools`.

`editor-ctl run FILE` sends the body as a file (line numbers in compile errors; ≤8 MiB) or
`-` for stdin. `run_csharp` is an async method body with `using System;
System.Collections.Generic; System.Linq; System.Threading; System.Threading.Tasks;
Sandbox;` and the game's global namespace; `Editor.*` types must be fully qualified; edited
scene = `Editor.SceneEditorSession.Active.Scene`, running scene = `Game.ActiveScene`;
`exchangeDirectory` holds temp files. Avoid static mutable fields in addon scripts (see
`docs/dev-loop.md`).

Multiplayer testing is not orchestrated by `probe-run`. Use the MCP network tools via
`editor-ctl call` (`network_start_hosting`, `network_spawn_instance`, `network_status`,
`network_disconnect`); spawned local clients do not expose MCP and their output goes to
engine logs, so a two-client scenario is still manual: announce a window/reserve the editor,
capture the client PID/`LogsDirectory` from `network_spawn_instance`, poll `network_status`
until joined, read the client log, then clean up. The earlier `ace_sync` attempt was raced
by a concurrent `probe-run` eviction (see `docs/reports/integration.md`); `--no-take-slot`
prevents eviction on the probe-run side, but manual runs have no reservation mechanism yet.

## Evidence (2026-12-16, engine 26.12.15b)

Screenshots (`docs/reports/screenshots/`): `ui_ace_armor_properties.png` (RHA selected,
description and row consistent; 3.2 s run), `ui_ace_armor_ceramic_selected.png` (Ceramic via
`--ui-click text:Ceramic`, info text updated), `ui_ace_armor_ceramic_then_rha.png` (two
clicks; proves the info label refreshes; the ACE tool fix is noted in
`docs/reports/playable-combat.md`), `ui_ace_menu.png` (ACE Menu top),
`ui_ace_menu_scrolled.png` (`--ui-scroll bottom`, offset y=207), `ui_ace_menu_via_q.png`
(menu opened by real Q bind; the armor sheet shows Ceramic selected from the preceding run's
live state, not the ACE Menu tab).

Transcripts (`docs/reports/logs/`): `ui_ace_armor_properties.log`,
`ui_ace_armor_ceramic_selected.log`, `ui_ace_armor_ceramic_then_rha.log`,
`ui_ace_menu.log`, `ui_ace_menu_scrolled.log`, `ui_ace_menu_via_q.log`, `press_reload.log`,
`probe_armor_tool.log`, `probe_marker_during_setup.log`, `abort_after_bad_press.log`. Each
contains the raw console lines, milestone events, timing/RESULT (abort log ends with the
abort event); formats are current as of the final scripts.
Exit-semantics logs: `failure_marker.log` (`--exec` logs `FAIL`, marker matches → exit 1,
RESULT FAILED), `timeout.log` (`--until` unmatched, `--timeout 1` → exit 3, RESULT TIMEOUT),
`bad_click.log` (`--ui-click text:NoSuchMaterialXYZ` → PROBLEM, exit 1, play still stopped),
`abort_after_bad_press.log` (held bind + unknown action → abort, exit 2, game stopped),
`pass_fail_zero.log` (PASS line containing `fail=0` matched by `--until 'fail=0'` → OK, exit
0; narrow failure classifier), `console_gap.log` (700 lines logged in one `--exec`; 500 read,
cursor gap detected → PROBLEM, exit 1), `exec_opened_menu.log` (`--exec` pins the menu, then
`--ui-shot` default `toolstab` waits for the menu and captures, exit 0).

Also exercised live: `editor-ctl list/status/compile/check/console/search/tools/call/run
(file and stdin)/play/stop/scenes/scene/ui-wait/ui-scroll/ui-click/ui-shot/shot/equip/menu/
press/release/binds/warm/close`; `probe-run` auto UI wait, `--exec`, `--press` (tap, held,
Q-open), `--ui-click`, `--scene` (same StartupScene + probe reopen), `--probe`
relaunch/cleanup, `--ready` (match and timeout abort), compile preflight (failing Code/
project), post-play abort (held bind + unknown action → exit 2, game stopped), early arg
validation, H1 marker-during-setup regression, multi-instance selection (ACE pid 112957 +
minimal project pid 114059: ambiguous `editor-ctl status` refused; `--pid`/cwd selected;
`probe-run` ran ACE without closing the other editor; `--no-take-slot` refused third),
exec-opened menu wait, console-gap detection (700-line flood → 500 read, exit 1), narrow
failure classifier (`fail=0` pass line → exit 0), `play --wait 0`/`stop --wait 0`, bare
`close` refusal.
Temp `/tmp/harness-second` (broken `BadTemp.cs` removed) is outside the repo.

## Known gaps / roadmap (from concept + code QA, 2026-12-16)

P0/P1 items already fixed in this pass: exit semantics (FAIL/problem → exit 1), early
argument validation, post-play abort/cleanup, dirty-scene guard, PID identity checks,
bounded-wait error gating, marker-during-setup fix, uppercase KeyboardCode mapping,
transcript completeness, sweep prefix/cleanup checks, `check` for `.csx` diagnostics,
`--ready`, `--scene` reopen test, no-arg `close` refusal, docs scope corrections.

Remaining gaps, roughly priority order:

1. **Multiplayer host+client orchestration** (`--net`): spawn local client, capture its
   PID/log dir, dual transcript with role prefixes, join wait, marker/assertions on both,
   cleanup; currently manual via `network_*` calls and engine logs.
2. **Scenario steps / assertions**: current fixed phase order cannot express
   click → wait panel → click → assert, or press → run C# assertion. Add ordered
   `--step`/JSON steps, `--expect-console/--expect-text/--expect-panel`, per-click re-wait,
   and visibility/hit-test-gated clicks.
3. **Harness-owned editor/run registry**: pid + start time + project + owner/task + log,
   `editor-ctl runs`, reservation for manual/multiplayer windows; auto-evict/close only
   owned editors; avoid attaching to a human's editor by accident. (Current guards:
   per-project lock, dirty refusal, `/proc` `sbox-dev` identity, `--no-take-slot`.)
4. **Probe injection without scene mutation/relaunch**: test whether runtime-spawning a
   probe component in `Game.ActiveScene` from `--exec` works; a scratch-scene copy would
   avoid 56 s relaunches, scene saves, external-change dialogs and leftovers. Sweep only
   scans the active scene; a crash can leave `ProbeRun_*` in a non-active scene.
5. **UI/world input**: text entry/typing, hover/drag/wheel/right-click, chords/modifiers,
   `--aim-at`/mouse look; scoped/nth selectors; ideally upstream MCP input/UI tools.
6. **Non-Startup `--scene`**: verify/fix `--scene` different from the project's StartupScene
   with and without `--probe`/relaunch; restore the previous active scene.
7. **Script diagnostics**: `editor-ctl check` scans a bounded recent console (can show old
   baseline/optional-module diagnostics; use `--since`/`--ignore`); `probe-run` preflight
   does not scan pre-existing `.csx` errors. A cleaner baseline/delta model would help.
8. **Portability / maintenance**: Linux-only; engine path discovery has a `/mnt/...` Steam
   fallback; reflection on internal engine APIs (`Input.OnButton`, `FindInputActionByName`,
   `SpawnMenuHost.TogglePin`, `PlayerInventory.SetToolMode`, `TryScroll*`) has no version
   assert/doctor command; add `editor-ctl doctor` and print engine version per run; upstream
   proper MCP input/UI tools would remove most reflection risk.
9. **Refactor**: `editor-ctl` and `probe-run` duplicate panel traversal/click/scroll and
   console parsing; unify into shared helpers if this grows.
10. **Misc**: `--probe` default marker too broad in shared scenes (use `--until`); no
    screenshot diff/baseline; no persistence/perf recipes yet; `--exec`-opened menus are
    detected only heuristically (a menu target with `--exec` makes the runner wait for the
    menu; if the script never opens it, the wait hits its cap and fails); console noise filter includes
    some ACE/Sandbox-specific substrings; `--tail` counts entries not lines; `warm` reuses a
    matching editor from `--list` without first checking MCP responsiveness; `--auto-close-after` is
    best-effort; `--allow-dirty` permits saving a human's in-progress scene (intentional
    override).
