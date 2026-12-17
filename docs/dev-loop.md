# S&box dev loop — tested 2026-12-15

This is the working recipe for this machine as of S&box build **26.12.15a** (Linux x64). It is based on actual tests in [`tests/spikes/dev_smoke`](../tests/spikes/dev_smoke), not on guesses. Update it when the engine or workflow changes.

## TL;DR

- Addons are normal S&box **project files** (`*.sbproj`, `"Type": "addon"`, `Metadata.ParentPackage: "facepunch.sandbox"`).
- Addon runtime logic is **`.csx` script files under `Assets/`** (plus other assets). Addon projects cannot ship compiled C# from `Code/`. There is **no Code compile step**; save a `.csx` and the engine hotloads it. Errors show up in the console as warnings with `scripts/foo.csx(line,col): …`.
- Start the editor ourselves on Linux with `<engine>/sbox-dev -mcp -project <absolute .sbproj>`. `sbox-cli --project`/`--game` cannot launch on Linux (the CLI docs say launches require Windows). Use `tools/dev/sbox-editor`.
- Attach with `tools/dev/sbox-cli` (wrapper for the bundled dotnet + `bin/managed/sbox-cli.dll`). `--list` only sees instances launched with `-mcp`.
- Play mode loads the official `facepunch.sandbox` game, our addon and its startup scene. `play_start` worked; our script component logged `[DevProbe] OnStart: alive`; the editor then reported `IsPlaying: true`. First `play_start` cold load of the parent game took **~210 s** (`game.load success facepunch.sandbox 210508ms`), so use generous timeouts.
- Editor cold start took roughly **2–3 minutes** before `sbox-cli --list` answered. Wait for it; do not retry endlessly.
- **The editor runs alongside the user's running game** (user confirmed 2026-12-15; they increased swap to avoid memory pressure). Do not close the user's game. The Lead's first editor session was closed by the user because Steam presence thought they were actively playing it; re-launching is fine. Agents launch/reuse/close editor sessions themselves through `tools/dev/probe-run` / `tools/dev/editor-ctl` (up to **2 editors**; see "Editor augmenter" below); never touch the user's own game or send desktop/KWin input. `editor-ctl close` now requires a PID/project/`--all` and refuses dirty scenes unless `--force`.
- **Multiple editors can coexist**, but startup is resource-sensitive: a second editor took several minutes and stayed in a blocked state while the user's game + first editor were loading; it became available after memory freed. With the user's game closed, two editors ran. Prefer one editor per test project and rotate, or use the integration staging project.
- **New non-script asset files are not indexed by an already-open editor on Linux.** The engine logs `CDirWatcher is not implemented on this platform`. `.csx` files still hotload (a script-specific reload path exists), but models/materials created after the editor opened were invisible to `asset_search`/`asset_compile` until the project was reopened. Stage new assets, then restart/reopen the project before checking them.

## Environment

| Item | Value |
|---|---|
| Engine | `<sbox-install>` |
| Build | `26.12.15a` |
| Bundled dotnet | `<engine>/bin/dotnet/dotnet` |
| MCP bridge | `<engine>/bin/managed/sbox-cli.dll` (plus skill docs in `<engine>/bin/managed/skills/sbox-cli/`) |
| Lua reference | `luajit` (Lua 5.1-compatible). System `lua` is 5.5.1 and is *not* the target. |
| .NET SDK | Not installed system-wide; the engine bundles the .NET 11 runtime. Offline C# compilation still needs a plan. |

`tools/dev/sbox-cli` and `tools/dev/sbox-editor` are convenience wrappers. Set `SBOX_ENGINE` (or `FACEPUNCH_ENGINE`) if the installation is not auto-detected; otherwise they check the default Steam library and then search `/mnt` and the Steam library for `sbox-dev`.

## Project creation and layout

We generated the package projects with the official CLI:

```bash
cd <engine>
bin/dotnet/dotnet bin/managed/sbox-cli.dll --new "Improved Stacker" \
  --template sandbox.addon --in <repo>/packages
```

It creates `<in>/<ident>/<ident>.sbproj`, `.gitignore`/`.editorconfig`, and the template's `Assets/` (including the PetMelon example, its prefab/sent and `scenes/testing_scene.scene`; timestamps are preserved). The generated `.sbproj` sets `Metadata.StartupScene` to `scenes/testing_scene.scene`. Our real packages still contain the starter PetMelon content for now — remove/replace it with the addon's own test scene before shipping.

Layout for an addon package:

```
packages/foo/
  foo.sbproj
  Assets/
    foo/…csx           runtime scripts, registered globally by class name
    scenes/…scene      startup/test scene
    …                   prefabs, models, materials, json resources
  .sbox/               generated locally; ignored
```

Runtime `.csx` files are discovered as **Script** assets (asset paths are lower-cased; e.g. `Assets/entity/PetMelon.csx` reports as `entity/petmelon.csx`). Files may be in nested folders. Published packages flatten the `Assets` root, so resource paths in code are asset-relative (e.g. `scenes/testing_scene.scene`).

## Start, attach, inspect

Agents may start/attach/close S&box editor sessions through `tools/dev/probe-run` or
`tools/dev/editor-ctl` (max 2 editors, own-project lock, dirty-scene guard). The bare
`sbox-editor` launcher below still works for manual sessions; do not use the desktop/GUI
or KWin input from agent tasks, and never touch the user's own game.

```bash
# From the repo root; pass the .sbproj file, not the directory.
tools/dev/sbox-editor packages/ace/ace.sbproj
# It prints the pid + /tmp/sbox-editor-<ident>.log; the log is also in <engine>/logs/sbox-dev.log.

# Wait 2–3 minutes, then:
tools/dev/sbox-cli --list

# From inside a project (or use the project path arg to --connect/--call):
cd packages/ace
tools/dev/sbox-cli --call editor_status
tools/dev/sbox-cli --call read_console '{"minimumLevel":"Warn","limit":50}'
tools/dev/sbox-cli --call search_tools '{"query":"play"}'
```

Full CLI usage is documented in `<engine>/bin/managed/skills/sbox-cli/SKILL.md`. One-off calls connect, call, print JSON/text and disconnect; the editor keeps running. For batch calls, use `call_tools`. Long or quote-heavy `run_csharp` input goes through a file path. `run_csharp` compiles a method body against loaded assemblies and runs it on the main thread in game scope; it is trusted automation with no undo.

### Known launch failure (solved)

Passing the project *directory* to the engine's `-project` argument fails with a project-config error and a storm of “FrameStart must be called on the main thread!” exceptions. Pass the **`.sbproj` file path**. The CLI's own `--project` mode accepts directories, but it cannot launch on Linux. A failed launch may leave a zenity dialog; check processes before retrying.

## Script authoring and hotload — tested

- Saving/creating `.csx` under `Assets/` triggers a hotload; no compile build is needed. Our new `DevProbe.csx` became a component type (`get_component_type`), and a new top-level statement logged after the file changed.
- The engine prints `CDirWatcher is not implemented on this platform, directory watches will do nothing`, but new and edited scripts were still picked up in our tests (a rescan/reload path exists). If a change is not picked up, wait briefly and check the console before assuming the engine is broken.
- **Top-level statements run when the file loads and again on reload.** Do one-shot/log only; avoid non-idempotent registration (use a static-readonly guard object or normal component lifecycle instead).
- Files can reference types/functions declared in other `.csx` files. Class names must be unique. `using` directives are supported. None of the inspected published addon scripts declare namespaces; avoid namespaces for now.
- Script errors are console warnings shaped like:
  `scripts/devconvarprobe.csx(6,2): Static classes support only public, internal or private static methods, const fields and static readonly fields.`
  `read_console` with a filter is usually the fastest way to find them. There is no meaningful `Code` compile pipeline for a scripts-only addon.

### Script capability matrix

Tested in `tests/spikes/dev_smoke` with build 26.12.15a:

| Feature | Result |
|---|---|
| `.csx` under `Assets/`, cross-file references, `using`, top-level statements | Works |
| Script component deriving from `Component`, `[Property]`, inspector registration | Works (PetMelon, DevProbe) |
| `[Title]` / `[ClassName]` / `[Group]` / `[Icon]` ToolMode classes | Observed working pattern in Stacker/AD3/Tool Tweaks; our improved-stacker ToolMode compiled with no script diagnostics (runtime/toolgun test pending) |
| `[Sync]`, `[Sync(SyncFlags.FromHost)]`, `[Sync(... | SyncFlags.Query)]`, `[Rpc.Host]`, `[Rpc.Broadcast]` | **Runtime-verified in a host + local-client probe (2026-12-15):** sync properties reached the client (both setter sync and Query mode), client→host RPC `HostPing` worked, and host→client broadcast `ClientPong` worked. `[Change]` callbacks are unsupported (see row above). |
| Static class methods, `const` fields, `static readonly` fields | Works. Use a `static readonly` object with mutable instance fields for globals. |
| `static` auto-properties, mutable `static` fields | Rejected. “Only instance get/set auto-properties are supported in script classes”; mutable static fields rejected. |
| `abstract` class declarations | Rejected: `Unsupported or duplicate type declaration.` Use concrete classes. (Found in Core's `AceEntity`; fixed by making it concrete.) |
| `struct` declarations | Rejected: `Shared modules support class and enum declarations; put shared structs in host code.` Use classes (or enums where fitting). (Found in Clipper's geometry; fixed by converting to classes.) |
| tuple types (`ValueTuple`, `(a,b)` keys) | Not available to script modules; e.g. `Dictionary<(long,long,long),int>` fails with an unavailable-type error. Use a class key with `Equals`/`GetHashCode` or a string/packed key. (Found in Clipper; fixed with string keys.) |
| enum-typed `[Property]` initializer + `[Rpc.*]` method on the same class | Compiler bug/false diagnostic: `Script class metadata requires literal arguments` reported at the class line. Removing the enum initializer (making the desired default enum value 0), using an int property, or moving RPCs to another class works. Found by Tools B's probe bisection in Improved Stacker and Clipper; enum initializers without RPCs are fine. |
| `event` declarations | Rejected: `This syntax is not supported.` at `public event Action<T> ...;`. Use delegate fields / callback lists or methods. |
| `[Change]` property callbacks | Rejected: `[ChangeAttribute] requires C# code generation and is not supported on script declarations. Use a native component base for this contract.` Worse, this compile failure can take down the whole script module (the sync probe's `ItSyncProbe` was then missing). Use `[Sync]` + polling/state rebuild instead. (This is distinct from `[Rpc.*]`, which compiles and is used by published scripts.) |
| `async void` methods | Rejected at compile time: `An async function or lambda must return Task, or Task<T> when it returns a value.` Use `async Task`/`Task<T>`. `async Task` methods run (Stacker/PP test drivers, Multi-Parent probe), **but** see the next row. |
| `await` inside `try`/`catch`/`finally` (or `foreach` cleanup) | Rejected at runtime/deferred compile: `Breen.ScriptException: Await inside try, catch, finally or foreach cleanup is not supported.` A probe that wrapped an `async Task Run()` in try/catch/finally failed at `OnStart` with this; a `_ = Run()` call would have swallowed the exception silently. For probes/prefer an `OnUpdate` state machine or keep `await` out of guarded blocks (and don't rely on try/catch to report async failures). Found by the Multi-Parent probe, 2026-12-15. |
| `await` inside `foreach` / `Task.ContinueWith` lambdas | Rejected/ambiguous in Breen (Tools B findings, 2026-12-15): use indexed `for` loops; poll task status in OnUpdate instead of ContinueWith. Discarded faulted tasks fail silently — always observe/poll. |
| `run_csharp` + `new GameObject(false, …)` | A GameObject created inside `run_csharp` was **not in a scene** (`Scene == null`, `IsValid() == false`); its `DestroyImmediate` then NRE'd in `Sandbox.GameObject.TermFinal` and printed a console error. Do not use `run_csharp` to test scene-owned object lifetimes; use a probe component in play mode or `create_game_object`. |
| Root `Parent` / `IsRoot` | Root GameObjects **report the scene root GameObject as `Parent`** (its `Name` was the scene name, `testing_scene`), not null. "Unparented" is `go.IsRoot` (or no *part* ancestor in ACE's graph), never `Parent == null`/`!Parent.IsValid()`. `SetParent(null, true)` returns the object to the scene root; `IsRoot` becomes true. Found by the Multi-Parent probe, 2026-12-15. |
| `new GameObject(false, …)` + components in play mode | Probe props created with `new GameObject(false, name)` (start disabled) produced `Breen.ScriptException: Cannot access a member on null` in a write before the first check (`ApplyChild`/renderer setup); switching the probe's props and helper anchors to `new GameObject(true, …)` made every `AddComponent` (Rigidbody, BoxCollider, ModelRenderer, PhysicsFilter, FixedJoint, PhysicalProperties) non-null and the probe passed 26/26. The exact failing member was not isolated; prefer enabled GameObjects for script-created props and helper anchors. Note PA's probe successfully used `new GameObject(false, …)` for pure transform/tool objects, so the failure is component-related. Found by Tools A, 2026-12-15. |
| `GetType()` at runtime | Rejected: `Breen.ScriptException: Function 'GetType' is unavailable in this script module.` Avoid reflection/BCL type queries; `nameof(...)` compiles. Use explicit virtual/instance type ids or other reflection-free designs. (Found in ACE's `AceEntity`; Core is fixing.) |
| Reading `TypeDescription` members (e.g. `.ClassName`, `.Title`, `.FullName`) | Unavailable at runtime: `GetMember 'ClassName' is unavailable on TypeDescription...`. `TypeLibrary.GetType(name)` null checks and `Components.Create`/dynamic instance use are fine. Don't enumerate tool/component metadata from scripts. (Found by the interop probe.) |
| `Model.TryGetLodDrawCall(...)` | Unavailable at runtime with the specific arguments (found by Clipper's watermelon probe; the call throws, so a fallback after it never runs). `Model.GetVertices()` / `Model.GetIndices()` are callable from scripts (verified: 2446 verts / 5718 indices on the compiled autocannon sample). Prefer those for runtime mesh reads. |
| `[ConVar]` / `[ConCmd]` in scripts | **Do not register**; console commands were `Unknown Command`. Engine warning for ConCmd: `[ConCmdAttribute] requires C# code generation and is not supported on script declarations. Use a native component base for this contract.` Use tool/component settings, static-readonly config objects, or a custom admin surface. |
| Namespaces, generics/structs/enums, custom `GameResource` classes, source-generated bases, `.server.csx` suffix | **Not verified yet.** Check before designing around them. |

For networking, start from working published script addons rather than the old docs' “put `[Sync]`/RPC on a compiled base” note: e.g. AD3's `[Sync] public float AreaLimit` and Tool Tweaks' `[Rpc.Host( NetFlags.OwnerOnly )]` methods live in their `.csx` files. We still owe ourselves a minimal runtime sync/RPC test.

## Play-mode smoke test — tested

With the `dev_smoke` editor open:

1. `tools/dev/sbox-cli --call create_game_object '{"name":"DevProbeObject","components":"DevProbe","position":"0,0,64"}'` — a script-defined component can be added by class name.
2. `tools/dev/sbox-cli --call save_scene '{}'`.
3. `tools/dev/sbox-cli --call play_start '{}'` — returned `IsPlaying: true`; the parent game loaded and the local player joined.
4. `tools/dev/sbox-cli --call read_console '{"filter":"DevProbe"}'` — found `[DevProbe] OnStart: alive`.
5. `tools/dev/sbox-cli --call editor_status` — reported `IsPlaying: true`.
6. `tools/dev/sbox-cli --call play_stop '{}'` — returned `IsPlaying: false`.

Runtime logs also go to `<engine>/logs/sbox-dev.log`; if `read_console` is slow/unavailable while the parent game loads, read that file. Give the parent game time: cold `play_start` took ~3.5 minutes. We have not measured a warm second start yet.

### Hot-reload caveat (observed)

The script reload path is inconsistent on Linux (the same missing `CDirWatcher` affects it). After rapid edits during a play session we saw `Name 'AceLog' is unavailable in this script module` at runtime even though the project compiled with no diagnostics; a clean editor reopen fixed it and the ACE self-test then passed. Clipper's editor also failed to pick up saved script changes until reopened. Pass 6 added a cross-type variant: adding new members (e.g. `AceAmmoCrate.TracerEnabled`) while play was active left the *live* play session throwing `GetMember 'TracerEnabled' is unavailable on AceAmmoCrate` / `SetMember ... is unavailable on AceDamageRoundImpactInput` from existing components; a play stop/start did **not** clear it (old instances/type bindings stayed), while closing and reopening the editor did. Also note the new-engine `--press` breakage (26.12.17: `NativeEngine.ButtonCode` no longer resolves in `tools/dev/harness_input.py`; `--menu-hold` now works). Prefer: batch `.csx` edits while stopped, stop/reopen the editor (or at least never edit while the user is live playing across type boundaries), and don't judge a script error that only appears after several rapid reloads until you've reproduced it in a fresh editor session.

## Agent test-request protocol

- Agents do offline reference work, Lua extraction, and write `.csx`/assets in their package. Do not launch S&box or touch the GUI.
- When you need a live test, message the Lead with: project/`.sbproj`, exact steps (assets/scripts needed, scene setup or object/component to add), what to check in the console, and expected output. The Lead queues editor sessions because only one project is open at a time for now.
- Once the Lead announces your project is open, you may make read-only CLI calls yourself (`editor_status`, `read_console`, `compile_status`, `asset_search`, `get_component_type`, `search_tools`). Do not make state-changing calls (`play_start`, scene mutations, `run_csharp`, console commands) unless the Lead explicitly delegates that test to you.
- Keep test scenes and probe scripts inside your package (e.g. `tests/spikes/...` for cross-cutting spikes). Do not edit `dev_smoke` unless you are the Lead.

## Open dev-loop questions

1. **Testing several local addon projects together.** Resolved by design: a local project cannot depend on other local addon projects (`PackageReferences` resolves cloud package idents, not local folders; `CodePackageReferences` is publish-manifest metadata). The Integration agent built a staging harness that copies the scripts/assets of several addons and adopted Workshop addons into one throwaway addon project, with per-test manifests and probe scenes: see [tools/dev/staging/README.md](../tools/dev/staging/README.md) and [tests/integration/README.md](../tests/integration/README.md). First live validation (AD3 persistence + sync probe) is pending; the generated projects are git-ignored. Rebuild the stage (`python3 tools/dev/staging/stage.py build <stage>`) whenever sources change and reopen the editor for new assets.
2. **Adopted Workshop addons during development.** Precision Tool, AD3, Stacker, Wirebox and Tool Tweaks are installed separately on the user's Steam side; we have not yet confirmed whether/how they load in our addon project's play session. Their source copies under `~/wsdl/sbox-ws/...` are reference copies only.
3. **Runtime `[Sync]`/RPC verification**: done (host + local client; see matrix). Still to prove conclusively: `Network.Refresh(Component/GameObject/whole)` propagation for components added after a client is already loaded — the first probe's client finished loading after the add/refresh timeline, so that run only proved late-join state sync. A delayed-timeline rerun is pending.
4. **Offline C# test runner**. The engine ships Roslyn internally and .NET runtime, but no SDK is on PATH. Options: install a .NET SDK under the repo tools/area, or run tests from a script top-level/component inside S&box.
5. **Editor lifecycle**: multi-instance is now confirmed and managed: two editors coexisted
   on 2026-12-16 (warm ACE + a fresh minimal game project; the second became ready in ~38 s)
   and `tools/dev/probe-run`/`editor-ctl` cap the pool at 2 slots, reuse the project's editor,
   and close idle editors with SIGTERM (`editor-ctl close <pid>` / `close --all`). Prefer one warm editor per active
   project and close idle ones (memory); `console_command quit` is not used by the tools.
6. **Template assets/scenes**: `sbox-cli --new sandbox.addon` creates no scene; create/patch startup scenes explicitly for each package.

## Evidence

- [`tests/spikes/dev_smoke`](../tests/spikes/dev_smoke) — addon project made with `sandbox.addon`; template PetMelon plus our `DevProbe`, `DevStartup`, `DevNetProbe`, `DevConVarProbe`, `DevStaticsProbe`. The probe files intentionally demonstrate supported/rejected script syntax; don't ship them.
- Engine logs: `/tmp/sbox-editor-dev_smoke.log` and `<engine>/logs/sbox-dev.log` (ephemeral).
- Relevant official docs: [Script Files](https://sbox.game/dev/doc/code/scripting/script-files), [Addon Project](https://sbox.game/dev/doc/getting-started/project-types/addon-project), [MCP Server](https://sbox.game/dev/doc/editor/mcp-server). The installed `sbox-cli` skill is authoritative for tool names/schemas; use `search_tools` because the registry changes as code hotloads.
## Editor augmenter: `editor-ctl` + `probe-run` (use this)

`tools/dev/editor-ctl` and `tools/dev/probe-run` are an agent-oriented layer on the
editor's MCP bridge for any addon project. Full command reference, multi-instance model,
input/UI details, timings and known gaps: **[tools/dev/README.md](../tools/dev/README.md)**.
Quick version:

```sh
# Ad-hoc on a warm/running editor (two editor slots; pick with --pid when >1 is open):
tools/dev/editor-ctl list
tools/dev/editor-ctl warm packages/ace            # launch/reuse editor; 38-90 s cold
tools/dev/editor-ctl status --pid <pid>
tools/dev/editor-ctl compile --pid <pid>          # exit 1 on errors; diagnostics with file:line
tools/dev/editor-ctl check --pid <pid>            # compile + recent console .csx diagnostics (Code/ compile alone misses scripts)
tools/dev/editor-ctl console --tail 40 --grep 'PASS|FAIL' --pid <pid>
tools/dev/editor-ctl search ui                    # live MCP registry; `tools --toolset ui`
tools/dev/editor-ctl call list_scenes '{}'        # any MCP tool raw
tools/dev/editor-ctl run /tmp/x.cs                # run_csharp body from file (or `-` stdin)
tools/dev/editor-ctl play --pid <pid>             # play_start; `stop` = play_stop
tools/dev/editor-ctl equip ace_armor --pid <pid>
tools/dev/editor-ctl press attack1 --hold 0.3 --pid <pid>   # real bind via Input.OnButton
tools/dev/editor-ctl menu on --pid <pid>          # pin spawn menu (TogglePin; no scene edit)
tools/dev/editor-ctl ui-scroll bottom --pid <pid>
tools/dev/editor-ctl ui-click --text Ceramic --pid <pid>
tools/dev/editor-ctl ui-shot /tmp/armor.png --panel toolstab --pid <pid>
tools/dev/editor-ctl binds                        # live action -> key table
tools/dev/editor-ctl close <pid>                  # or --all; bare `close` errors; refuses dirty scenes unless --force

# Full scripted play scenario in one command (warm editor ~3 s; auto-waits on UI):
tools/dev/probe-run packages/ace --equip ace_armor --menu-hold \
  --ui-click text:Ceramic --ui-shot docs/reports/screenshots/ui_ace_armor_ceramic_selected.png
tools/dev/probe-run packages/ace --equip ace_armor --press spawnmenu@hold --ui-shot /tmp/q_menu.png
tools/dev/probe-run packages/ace --probe AceArmorToolProbe            # relaunch+play+marker wait (~56 s)
tools/dev/probe-run packages/ace --equip ace_armor --press reload --wait 2   # bind-driven tool action
tools/dev/probe-run packages/ace --scene scenes/testing_scene.scene --wait 2  # open a scene before play
tools/dev/probe-run packages/ace --exec /tmp/setup.cs --until 'Ready'  # run C# after play setup
tools/dev/probe-run packages/ace --ready 'AceWorld ready' --equip ace_armor --menu-hold --ui-shot /tmp/a.png
```

Rules and gotchas (details in `tools/dev/README.md`):

- **Up to 2 editors at once.** `probe-run` reuses this project's editor, launches
  alongside other projects while a slot is free, and only evicts an idle other-project
  editor with a clean scene when both slots are occupied (`--no-take-slot` forbids
  eviction). `editor-ctl` requires `--pid` (or running from the project folder) when more
  than one editor is open; `close` needs a PID/project/`--all`. Both refuse unsaved scene
  changes (`probe-run --allow-dirty` / `close --force` override) and verify `/proc` cmdline
  is `sbox-dev` before signalling. Never close the user's own game; never KWin-click or
  otherwise inject OS input into game windows. Manual multiplayer windows still have no
  reservation mechanism.
- **No fixed sleeps for UI.** `probe-run` with `--ui-shot`/`--ui-scroll`/`--ui-click`/
  `--dump` and no `--wait`/`--probe`/`--until` waits until the spawn menu (if pinned/held)
  is open and each target panel has layout; `--equip` polls for the player, `--menu-hold`
  polls for the menu host/open, `play_stop` polls `IsPlaying`. Use `--wait N` only when you
  actually want a fixed console window (it counts after setup), or `--until REGEX` for a
  marker. UI wait caps: 25 s with equip/menu, 90 s without; a timeout is a failure.
- **Readiness.** `play_start` returns before a cold scene is live. `--ready REGEX` waits
  for a console line before setup (e.g. `game.load success`, `AceWorld ready`); use it
  before `--exec`/`--press` when the scene is slow. Pre-existing markers emitted during
  setup/readiness are matched (a regression test runs `--until 'PASS setup gun'`).
- **Live transcript & result.** `--log` (default `/tmp/probe-run-<ident>-<ts>.log`; relative
  to repo root) is streamed while the run is in progress: `# probe-run: ...` milestone lines,
  raw console lines, problems, final `timing:` and `RESULT`. Tail it to follow along or
  drive a live session with `editor-ctl`. Exit codes: **0 OK, 1 FAILED** (failure marker,
  UI/scroll/click/capture/cleanup problem, script diagnostic), **2 ERROR** (CLI/setup/abort/
  compile preflight), **3 TIMEOUT** (no marker). A `--probe` marker of `FAIL` or an
  exception is a failure, never success. Console buffering is bounded (~255 entries
  observed); the transcript holds all lines read during the run, and a cursor gap (ring
  roll-over or >500 entries between reads) is recorded as a problem.
- **Real binds.** `press`/`--press` use `Input.OnButton` with the action's keyboard code
  (`spawnmenu`→Q, `attack1`→MOUSE1, `reload`→R, `run`→shift, `Slot1`→1, …), so
  `Input.Down` stays true while held and `Input.Pressed` fires once on the down frame.
  `Input.SetAction` only survives one input frame — do not use it for holding keys.
  `ACTION` taps 150 ms, `ACTION@SEC` holds SEC then releases, `ACTION@hold` stays down
  until after UI capture. ACE tool actions are bound to `attack1`/`attack2`/`reload`, so
  `--press reload` on the equipped armor tool runs its "Get information" action for real.
- **UI.** Spawn menu opens via `--menu-hold` (`SpawnMenuHost.TogglePin` via reflection; no
  scene edit/relaunch) or by holding Q (`--press spawnmenu@hold`). The stock tool sheet
  viewport (`.settings-body`) scrolls natively; ACE Menu overflows by 207 px, armor sheet
  fits. `ui-click` fires `Panel.CreateEvent("onclick", …)` with bubbling (works on labels
  inside buttons); `ui-click --text Ceramic` / `--ui-click text:Ceramic` switches the ACE
  armor material. Selector semantics: `toolstab`/`toolstab.tab`/`.settings-body`; `.class`
  is a class, bare token is element name/type (not CSS `.toolstab`).
- **Compile preflight.** `probe-run` checks `compile_status` before playing and exits 2
  with diagnostics on **compiled `Code/`** errors. `.csx` scripts are not in
  `compile_status`: use `editor-ctl check` (adds recent console `.csx`/hotload diagnostics),
  and `probe-run` fails post-run if any script diagnostic appears in the run's console
  lines (`--allow-compile-errors` suppresses both). On standalone ACE without Wirebox the
  baseline `ace/compat/wirebox` + `acewire*` `SB2000` diagnostics show in `check`; filter
  with `--ignore 'compat/wirebox|acewire'` or `--since`. **Cold launch with compile errors
  shows a modal "Project compilation failed" dialog that blocks MCP** — `warm`/`probe-run`
  print a hint every 20 s and time out (180 s / 300 s); `--allow-compile-errors` cannot
  bypass it (MCP unreachable); see `tools/dev/README.md`.
- **Multi-instance / probe relaunch.** Adding/removing a temporary `ProbeRun_*` object
  requires an editor relaunch before play (the editor plays the scene it loaded at
  startup); `--scene` is reopened after that relaunch (tested for the StartupScene only;
  a different scene + `--probe` is unverified). `probe-run` leaves the editor warm by
  default (`--close` / `--auto-close-after SEC`); `--reopen` forces a clean relaunch and
  auto-retries once on stale-module diagnostics in that run's transcript.
- **Screenshots/evidence.** `ui_ace_armor_properties.png`, `ui_ace_armor_ceramic_selected.png`,
  `ui_ace_menu.png`, `ui_ace_menu_scrolled.png`, `ui_ace_menu_via_q.png` under
  `docs/reports/screenshots/`; matching streamed transcripts with timing/RESULT under
  `docs/reports/logs/`; probe evidence in `docs/reports/playable-combat.md`.
- If a probe needs a *new* asset class/file, reopen (Linux watcher is unreliable); script
  edits hot-reload, but a clean reopen is the ground truth.

### Startup timings (measured 2026-12-16, engine 26.12.15b, warm disk cache)

- Cold editor launch → MCP ready: **~38 s** for a fresh minimal game project; ACE measured
  **~75–90 s** on first launch. Warm ACE editor `editor-ready` ≤ 0.2 s.
- `play_start` returns in **~0.3 s**; the local player spawns a few seconds later, and a
  brand-new project's first scene load can take ~35 s asynchronously after `play_start`
  returns. `--equip`/`--menu-hold` poll for their targets (up to 90 s); UI auto-wait is
  25 s when equip/menu-hold is involved, 90 s otherwise. `--wait N` starts counting after
  setup, not at `play_start`; use `--until`/`--probe` markers or `--ready` for cold loads.
- Warm UI scenario end-to-end (`--equip … --menu-hold --ui-scroll … --ui-shot …`, no
  `--wait`): **2.7–3.3 s**. Bind-driven tool action with `--wait 2`: **4.6 s**. Probe object
  run with relaunch (`--scene` + `--probe`): **56.1 s**. Suite/probe logic itself: seconds.
  Editor is the bottleneck, not the code.
- Memory: one editor ≈ 3.5 GB RSS. Keep at most 2 warm editors; close idle ones with
  `editor-ctl close <pid>` (or `close --all`) / `probe-run --close` or `--auto-close-after SEC`. Pre-warm while
  writing code: `editor-ctl warm packages/<pkg>` (reuses matching editor, launches
  alongside one other, evicts an idle editor only when both slots are occupied).
- `probe-run` leaves the editor **warm by default** (pass `--close`) and **auto-retries
  once with `--reopen`** if the transcript shows stale-module diagnostics.

- **"External Changes Detected" dialog** after probe runs: adding/removing a temporary
  probe object and saving the scene is flagged by the editor's file watcher. **Reload** is
  safe (the on-disk scene is the clean one; the temp probe object is gone). No content is
  at risk. If it blocks a warm editor, ask the user to Reload once.
