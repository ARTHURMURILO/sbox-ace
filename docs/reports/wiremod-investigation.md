# S&box Wiremod candidates for the ACE port (2026-12-15)

Research-only investigation. No editors launched, nothing subscribed or downloaded, no package code edited, nothing committed. Candidate A was inspected from the user's existing subscribed install; candidate B was assessed from its Workshop page, Steam API, and sbox.watch only (no local copy exists — see §2).

Candidates:

- **A — [Wirebox (BETA)](https://steamcommunity.com/sharedfiles/filedetails/?id=3845705274)** (`3845705274`), by Marc.
- **B — [Wiremod Port](https://steamcommunity.com/sharedfiles/filedetails/?id=3856907985)** (`3856907985`), by Dedlike (verified on the Workshop page).
- **C (context only) — [wiremod/wirebox](https://github.com/wiremod/wirebox)** on GitHub and its `wiremod.wirelib` library. The user warned this repo may be abandoned and different from the Workshop beta. That warning is **correct**: C is a different, older codebase (see §1.3).

ACE context used: [docs/decisions.md](../decisions.md) (#2 no E2/Starfall now; #3 adopt Wirebox/Pips as standard), GMod ACE sources in `ArmoredCombatExtended/`, and the current port in `packages/ace/` (`AceGun` has `TryFire`/`TryReload`/`SetRoundType`/`CanFire` and **no signal ports yet** — no `SignalInput`/`WireComponent`/`Wirebox` references anywhere in `packages/`).

## TL;DR recommendation

**Adopt A (Marc's Wirebox BETA, `3845705274`) as the ACE port's wiring standard, behind a thin ACE-side adapter layer; do not adopt B now.** A is the only candidate that is inspectable, installed, and actually ships the locked-decision surface (wiring tool + gates + devices, no E2 required) targeting `facepunch.sandbox`. B was posted **today** (2026-12-15), is 1.0 MB of unverifiable claims ("Expression (C#)", Claude-assisted, explicitly unaffiliated and removable on request), and cannot be evaluated without breaking the no-download constraint of this investigation. Keep B on a watch list; re-evaluate only after it has updates, a repo, or a local copy the Lead approves downloading. Run the staged spike in §5 (button → gate logic → `AceGun` fire input, then dupe/multiplayer) before building any ACE adapters — A's ApiVersion 33 age and open bug reports mean "loads and wires in the current build" still needs a live proof.

---

## 1. Identity and maintenance

Steam API (`GetPublishedFileDetails`) and Workshop pages fetched 2026-12-15; timestamps converted to UTC. Subscriber counts drift; values below are as fetched.

| Field | A: Wirebox (BETA) `3845705274` | B: Wiremod Port `3856907985` |
|---|---|---|
| Title | [Wirebox (BETA)](https://steamcommunity.com/sharedfiles/filedetails/?id=3845705274) | [Wiremod Port](https://steamcommunity.com/sharedfiles/filedetails/?id=3856907985) |
| Author | **Marc** ([Marczukii](https://steamcommunity.com/id/Marczukii)) — confirmed on page ("Created by Marc", "Marc's Workshop") | **Dedlike** ([Dedlike](https://steamcommunity.com/id/Dedlike)) — confirmed on page ("Dedlike's Workshop") |
| Created | 2026-11-25 12:26 UTC | **2026-12-15 22:59 UTC (today)** |
| Last updated | 2026-11-26 07:38 UTC (6 change notes, all 2026-11-25/26) | 2026-12-15 22:59 UTC = created (1 change note, empty body — initial upload only) |
| Subscribers | 1,782 current / 1,924 lifetime; 40 favorites; 1,803 views; 35 ratings (Steam page shows 1,784 current at fetch time) | 41 current / 43 lifetime (page: 45 current at fetch time); 3 favorites; 55 views; no ratings yet |
| Size | 5,721,159 bytes (5.72 MB) | 1,060,152 bytes (1.06 MB) |
| Tags | `addon`, `target_ident:facepunch.sandbox` | `addon`, `target_ident:facepunch.sandbox` |
| Description claims | Links [wiremod/wire](https://github.com/wiremod/wire) (GMod Lua). "Inofficial Wiremod ported (BETA some things are missing)… 63 Tools… Missing and planned: E2, FPGA, Extensions" | "most of the core Wiremod features… gates, inputs, outputs, sensors, **Expression (C#)** and more. (its still WIP tho)… Ported to s&box with the help of Claude… I am not affiliated with the Wiremod team, and I will take this down if they wish." No repo link. |
| Repo | None linked. Author comment (2026-11-25): others "can reach out to me and then it gets into the wiremod repos" — i.e. A is **not** the wiremod/wirebox repo code | None linked |
| sbox.watch | [wirebox-beta](https://sbox.watch/addons/wirebox-beta/index.md): 1.8k subs, 34 up / 1 down, 62% Steam rating, updated Nov 26 2026 | [wiremod-port](https://sbox.watch/addons/wiremod-port/index.md): 39 subs, 1 up / 1 down, updated Dec 15 2026 |

Maintenance read:

- **A**: one-day burst (2026-11-25: "csx rework", "fix: client load", "add model icons"; 2026-11-26: "+35 tools → 63 tools") then **no updates for ~3 weeks**. A [Bug Reports discussion](https://steamcommunity.com/workshop/filedetails/discussion/3845705274) holds 5 reports (2026-11-30…2026-12-15) with no author replies in-thread: Entity Marker `ScriptException`, explosives tool disabling player explosive damage until restart, Cam Controller viewmodel retention, wire tool unable to link ENTITY-type inputs, single-value Constant Value, missing Wire Map Interface. Popular (1.8k subs) but single-author beta with open bugs — adoptable as a dependency, not trustworthy as a frozen standard without the §5 spike.
- **B**: hours old at investigation time. Zero track record: no updates, no discussions (1 comment asking why Sandbox doesn't already cover this), no repo, self-described WIP, AI-assisted port, unaffiliated with a take-down promise. Its 1.06 MB size vs A's 5.72 MB (A ships ~63 device models + compiled materials) suggests placeholder visuals or far fewer assets — **unverified without the files** (§6).

### 1.3 Third track (do not confuse with A or B): official wiremod/wirebox

[github.com/wiremod/wirebox](https://github.com/wiremod/wirebox) ("Wire for S&Box. Early WIP.", MIT, created 2021-06-07, 56 stars):

- Last push **2026-05-04** ("Update to Sbox 2026 Release engine version", "Add new WireOverlayHud") — ~7 months before this investigation, consistent with the user's "~8 months" warning. Branches: `main`, `2021-apis`, `2023-entity-system`, `lfs-attempt`.
- README (main): **"Broken while we migrate from 2023's Entity system to the new Scene system…"**, built on top of **SandboxPlus** (not `facepunch.sandbox`), compiled `Code/` + `wirebox.sbproj`, submodule/junction install, and only "basic arithmetic/logic/constant" gates plus a handful of devices. This is the old Entity-system codebase the user remembered.
- Its published form is the interfaces-only library [wiremod.wirelib](https://sbox.watch/libraries/wiremod/wirelib/index.md) (34.6 MB, 185 files, updated 2026-05-03; "WireLib itself does not affect gameplay… see Wirebox for that!"). Without the runtime it cannot wire anything.

**Conclusion: A ≠ C.** A is Marc's independent scripts-only rewrite for stock Sandbox (Apache-2.0 Wiremod-derived notice, §4); C is the official team's stalled compiled-C# migration. Neither B nor A links to C. A commenter on A already noted "the Wiremod team are already on S&box" — that refers to C/`wirelib`, still not adoptable today. Monitor C; build on A.

---

## 2. Local availability

Checked 2026-12-15. Explicit answer per path:

| Location | A `3845705274` | B `3856907985` |
|---|---|---|
| `~/wsdl/sbox-ws/steamapps/workshop/content/590830/` (steamcmd inspection dir) | **Absent** (dir holds only 3845938460, 3848112733, 3852768828, 3855983319, 3856480303, 3856481751) | **Absent** |
| `~/.local/share/Steam/steamapps/workshop/content/590830/` (as briefed) | **Absent** — that library's workshop content holds only apps 241100/4000/431960; there is no `590830` folder there | **Absent** (same) |
| Actual S&box library `<steam-library>/steamapps/workshop/content/590830/` (libraryfolders entry 1; S&box install per RESEARCH.md) | **Present** — user's subscribed install, 6.3 MB on disk, inspected below | **Absent** (61 items in that folder; `3856907985` not among them; also absent from the other two `/mnt` libraries) |

Per instructions, B was **not** downloaded for this report; §3/§4 B column is page/API evidence only and unknowns are flagged as such.

### A on disk (inspected)

`<steam-library>/steamapps/workshop/content/590830/3845705274/`:

- `metadata.json`: `Title: Wirebox (BETA)`, **`ApiVersion: 33`**, Meta → `StartupScene: scenes/testing_scene.scene`, **`ParentPackage: facepunch.sandbox`**, `WorkshopId: 3845705274`, `CodePackageReferences: []`. No `.sbproj` ships in a Workshop download (expected — addons ship scripts+assets).
- `wirebox_notice.txt`: Wirebox based on Wiremod (GMod), Apache 2.0; lists derived files (`gates/GateCatalog.csx`, `GateLibrary.csx`, device `.csx` files, `tools/WireDeviceTools.csx`).
- **27 `.csx` script files, 10,873 lines, 0 compiled `.cs`** — a true scripts addon, same format ACE ships. Layout: `scripts/wire/` (core: `wirecore`, `wirenode`, `wirebridge`, `wiremeta`, `wirecomponent`, `wiremodelcatalog`), `gates/` (4 files), `devices/` (11 files), `tools/` (4 files), `ui/` (2 files). Plus `models/wire/*.vmdl_c` (~63 devices), compiled `materials/wire/*`, `ui/wire/models/*.png` icons, `scenes/testing_scene.scene_c`.

---

## 3. Surface vs ACE needs

### 3.1 What ACE actually needs (GMod reference, verified locally)

- **177 `WireLib` references** across ACE Lua (28 files touch wire/E2/Starfall), plus the two scripting APIs the port has explicitly deferred: `lua/entities/gmod_wire_expression2/core/custom/acf.lua` (1,610 lines, ~116 `e2function`s) and `lua/starfall/libs_sv/acf.lua` (2,013 lines). Per DECISIONS #2 neither is built now; the need is therefore **wires + gates + a component signal API + input devices**, not E2.
- `acf_gun` (V1-relevant) wire surface: inputs `Fire`, `Unload`, `Reload`, `FuseTime`, `ROFLimit` (number); outputs `Ready`, `AmmoCount`, `Shots Left`, `Fire Rate`, `Muzzle Weight`, `Muzzle Velocity`, `Heat`, `OverHeat` (number) and `Entity [ENTITY]`. Later-phase ACE widens this: rack `Target Pos [VECTOR]`, radars `Owner/Position/Velocity/ID [ARRAY]`, `JamDirection [VECTOR]`, engine/gearbox numeric sets. **ARRAY/TABLE types exist in GMod ACE but not in either candidate's known type system** — a later-phase gap for A (see below), unknown for B.
- The port side needs no new gun logic: `AceGun.TryFire/TryReload/SetRoundType/CanFire` already exist; what's missing is only the signal seam.

### 3.2 A: Wirebox (BETA) surface (source-verified)

- **Wiring tool**: `WireWiringTool` (`wire_adv`, "Wire") — pick input → pick source → pick output, same-type only, bend points, unlink on reload; plus `WireDebuggerTool` and `WireNamerTool`. Placement via shared `WirePlacementTool : ToolMode` base with `[Rpc.Host]` creation and `AddUndoObject` undo.
- **Tools/devices**: **63 tools** (description + changelog + `ClassName("wire_…")` census agree; 67 `ClassName` hits include the hidden `WirePlacementTool`/`WireToolServices` helpers). Input: Button, Lever, Keypad, Dynamic Button, Dual Input, Numpad/Adv Input, Text Entry, Constant Value. Detection: Ranger, GPS, Gyroscope, Speedometer, Target Finder, Beacon Sensor, Locator, Waypoint, Entity/Adv Entity Marker, Damage Detector, Trigger. Visuals: Indicator, 7-Segment, Pixel, HUD Indicator, Screen/Text Screen, Oscilloscope, Light, Lamp, Colorer, Materializer, Trail, HoloEmitter. Physics: Thruster, Vector Thruster, Forcer, Weight, Explosive(s), Detonator, Igniter, Freezer, Grabber, Nailer, Weld Latch, Gimbal, Teleporter, Prop Spawner. Vehicle/other: Pod Controller, Eye Pod, Cam Controller, Turret, User, Sound Emitter, Radio/Two-way Radio, Relay, Plug+Socket.
- **Gates**: **265 gate definitions** in `gatecatalog.csx` (236 `reg.Add` runtime implementations in `gatelibrary.csx`). Categories include Arithmetic, Logic, Comparison, Selection, Trig, String, Vector, Angle, Entity, Memory, Time, Bitwise, Server. Wiremod gate names/ports are preserved (`and/add`, `entity_pos`, …), which matters for ACE users' muscle memory even though no dupe conversion is planned.
- **Types**: exactly five — `WireType { Number (NORMAL), String, Vector, Angle, Entity }`. No Array/Table (the catalog's `array_create` has no array storage in `WireValue` — fields are Number/String/Vector/Angle/GameObject only). V1 gun wiring fits entirely in Number+Entity; radar arrays do not.
- **Component API (the `WireLib.CreateInputs/Outputs` equivalent)**: subclass **`WireComponent : Component`**, declare ports in `WireDefinePorts()` via `AddInput(name[, type[, desc]])` / `AddOutput(...)`, read with `InputNumber/InputOn/InputString/InputVector/InputAngle/InputEntity(name)`, push with `SetOutput(...)`, react in `WireOnInput(name)`, tick in `WireOnTick()`, visuals in `WireOnUpdate()`. Ports/links live on a sibling **`WireNode`** component (`[Property] Links`, `[Sync] PortDisplay/LinkVisuals`); `WireBuilder.CreateBody/Weld`, `WirePorts.For/ResolveOwner`, `WireDevices.Find/Primary`, and the generated `WireMeta` registry are the public helpers. This is a clean, documented-in-code seam for ACE adapters — with two script-runtime caveats the source itself documents: inherited script classes can't hold object fields (state goes through `WireState`/lookups, device links pass `Guid` ids), and `[Title]` isn't readable at runtime (titles come from `WireMeta`). An ACE adapter must be written to those rules, like every other script addon.
- **E2/scripting**: **none**. Zero hits for `expression2`/`fpga`/`starfall` in all 27 scripts (leftover `gate_e2`/`cpu_expression` models/materials exist but no code). Matches the description's "Missing: E2, FPGA, Extensions". Fully compliant with DECISIONS #2.
- **Pips coexistence**: built in. `WireSandboxAdapter` ("Wirebox Bridge") auto-discovers Sandbox-native signal ports (thrusters, wheels, buttons, seats, lights…) from the generated `WireMeta` port table and re-exposes them as Wirebox Number ports, driving Sandbox `[SignalInput]`s via `SignalOutput.Emit` and receiving Sandbox outputs through 8 bridge slots (`Wirebox1..8`). Limits: Number-only (Float/Bool/Trigger collapsed), 8-output cap, and discovery only covers components present in the generated meta (Sandbox's own) — **custom ACE components will not be auto-discovered**, so ACE adapters should subclass `WireComponent` directly rather than rely on the bridge for ACE→Wirebox direction (the bridge still gives free Wirebox→stock-Sandbox wiring).
- **Multiplayer/dupe/undo (code-level, not live-verified)**: placement is `[Rpc.Host(OwnerOnly)]` with owner checks; device state uses `[Sync]`/`[Property]`; links persist as `[Property] List<WireLink>` on `WireNode` (saved mapping also on the bridge adapter, explicitly "so dupes keep the mapping"); undo via `AddUndoObject`. Whether AD3's component allowlist round-trips `WireNode`/`WireComponent` subclasses is **unknown** — spike item. Vanilla Sandbox dupe should carry `[Property]` links; AD3 needs the §5 test.

### 3.3 B: Wiremod Port surface (page claims only — unverified)

Everything below is description text; no files were inspected:

- Claims "gates, inputs, outputs, sensors, **Expression (C#)** and more", WIP, Claude-assisted. If the Expression claim is real, B's differentiator is precisely the scripting layer ACE has locked **out** of scope (DECISIONS #2) — i.e. B's headline feature is currently worthless to this port, while its gates/devices/wiring parity with A is entirely unproven.
- No gate/tool counts, no type list, no API, no Pips/dupe/multiplayer statements, no screenshots beyond the thumbnail (55 views in its first hours). 1.06 MB total size cannot contain 63 modelled devices like A; either visuals are minimal/GMod-mounted or scope is much smaller. **Unknowns dominate; do not score B above A on any axis from this evidence.**

### 3.4 ACE-needs fit

| ACE need (V1 first, then later) | A | B |
|---|---|---|
| Wire tool + undoable placement | Yes (`WireWiringTool`, `AddUndoObject`) | Claimed, unverified |
| Gun fire/reload numbers in/out | Yes (Number ports + Button/Lever/Keypad/Dual Input sources) | Claimed |
| Gates for logic (AND/arithmetic/timers…) | Yes, 265 defs | Claimed, count unknown |
| Vector/Angle/Entity ports (rack target pos, gun entity) | Yes; note open bug "wire tool cannot link ENTITY inputs" — spike must test gun `Entity` output wiring | Unknown |
| Array ports (radars) | **No** (5 types only) | Unknown |
| E2/Starfall | No (by design; out of scope) | "Expression (C#)" claimed (out of scope even if real) |
| Pips interop | Yes via bridge (Number-only, 8 outputs, Sandbox ports only) | Unknown |
| AD3 dupe / MP | Plausible by code (`[Property]` links, `[Sync]`, RPC host); live-unverified | Unknown |

---

## 4. Compatibility

| Axis | A: Wirebox (BETA) | B: Wiremod Port |
|---|---|---|
| Target gamemode | `ParentPackage: facepunch.sandbox` (metadata + `target_ident:facepunch.sandbox` tag) — **stock Sandbox**, same target as ACE/AD3/Precision Tool | Same tag (`target_ident:facepunch.sandbox`); metadata unverifiable without files |
| Form factor | Scripts addon (27 `.csx`), `CodePackageReferences: []` — matches ACE's "ship `.csx` under `Assets/`" rule; no compiled-C# dependency hell | Unknown (`.csx` vs compiled unstated) |
| Engine/API version | **`ApiVersion: 33`** vs Precision Tool 36 and AD3 38 on this install (build 27415552). Oldest of the adopted set; still installed/subscribed, but every engine bump is a breakage risk until Marc re-exports. Spike must confirm clean load on the current build | Unknown |
| StartupScene | `scenes/testing_scene.scene` ships (3.6 KB) — harmless for an addon | Unknown |
| Global class collisions with ACE port | **None found**: ~190 Wirebox class names (`Wire*`, `Gate*`, plus `ScreenSurface`) intersected against all port class names in `packages/` (`Ace*`, `ClipperTool`, `MultiParentTool`, …) — empty except a grep artefact from a comment. ToolMode classes (`WireGateTool`, `WireWiringTool`, …) vs ACE tools (`AceCombatTool`, `AceArmorTool`) — no name or `ClassName("wire_…")` clashes | Unknown — cannot check without files; a rushed Claude port reusing generic names is a plausible collision risk |
| License | **Apache-2.0** for Wiremod-derived parts (`models/wire/wiremod_license.txt` + `wirebox_notice.txt` credits Wiremod contributors; models/materials and gate/device logic derived). Adopting-as-dependency (not copying code) is unaffected either way; per DECISIONS #8 licensing doesn't gate this project, noted for traceability | No license stated on page; "will take this down if they wish" signals fragility. (For contrast, official C is MIT-approved but stalled — §1.3.) |

Reply-to-lead note on identity: **A is Marc's unofficial beta, not wiremod/wirebox.** The GitHub repo's MIT license, SandboxPlus requirement, and compiled layout all differ from A's Apache notice, `facepunch.sandbox` parent, and `.csx` layout. Anyone budgeting "upstream wirebox" work should budget for Marc's addon instead.

---

## 5. Recommendation and next spike

**Adopt A (`3845705274`) as the standard, conditionally.** Conditions: (1) the spike below passes in the editor the Lead controls; (2) ACE signal work stays behind a thin adapter (one `WireComponent` companion per ACE component type) so a future swap to B or official C touches only adapters; (3) B stays watch-only. Rationale: A is inspectable, installed, popular, script-format, stock-Sandbox, E2-free (matching locked decisions), and ships a real component API + Pips bridge; B currently offers an out-of-scope scripting claim and nothing verifiable. A's risks (single author, 3-week silence, ApiVersion 33, open bugs) are real but testable in one staged session; B's risks are untestable without downloading it.

### Staged spike (Lead-run editor session; do not start from this investigation)

1. **Load check**: enable A with ACE + AD3 alongside; confirm zero script errors on current build (ApiVersion 33 suspicion), Wire tab/tools appear, `testing_scene` loads.
2. **Wire check (the core proof)**: place an `AceGun` (existing combat probe path), add a minimal `AceGunWireAdapter : WireComponent` companion declaring GMod-parity ports — inputs `Fire`/`Reload` (Number), outputs `Ready`/`AmmoCount`/`Entity` — wired to `TryFire`/`TryReload` state. Wire stock **Button → adapter Fire** via `WireWiringTool`; fire must discharge through the existing gun path. Then **Button → AND gate → Fire** and **gun `Ready` → Indicator** to prove gates + output readback. Explicitly test the reported ENTITY-link bug: wire gun `Entity` output into a gate/marker Entity input.
3. **Pips check**: wire a stock Sandbox thruster/button both ways through the bridge and confirm Number semantics; confirm ACE adapter is reachable from Wirebox side (expected: yes, as a `WireNode` device) — document that Sandbox-Pips→ACE needs the adapter, not auto-discovery.
4. **Persistence check**: Sandbox dupe + **AD3 dupe** round-trip of gun+button+gate with links intact; undo placement and wiring. AD3 failure here is the main adoption risk (allowlist for `WireNode`/adapter types) — if it fails, scope an AD3 config extension before any ACE adapter work.
5. **Multiplayer check**: two-client session (host placement owner-only RPCs, `[Sync]` port display, remote client sees wires/values; non-owner cannot rewire). Re-test the reported explosives-damage bug only if explosives are in scope — for ACE combat, verify gun damage numbers match single-player.
6. **Exit criteria**: adopt A as standard + spec the adapter pattern (ports as data, `WireOnTick` push model, no object fields on inherited script classes) in contracts; or fall back to Pips-only ACE signals (bridge off) with A as player-facing gates/devices only. Either way, file the verified port list before building adapters for rack/radar/etc.

### Risks

- **Maintenance**: A unupdated since 2026-11-26 with unanswered bug reports; B unproven; official C stalled since May. Mitigation: adapter isolation (above); re-scan Workshop at spike start (RESEARCH.md already warns the scene moves weekly — B appeared today).
- **API drift**: A at ApiVersion 33 vs current 38. A re-export by Marc could fix or break; the spike is the only proof. Icons/models are compiled for the old API too.
- **Type gap**: no Array/Table in A blocks faithful radar ports later; V1 combat unaffected. Don't promise radar wiring parity.
- **ENTITY wiring bug** (reported 2026-12-09) may block gun-`Entity` use cases until fixed; Number-only V1 path avoids it.
- **Script-class limits** (no object fields / `[Title]` unreadable on inherited script classes) shape adapter design; A's own `WireState`/Guid patterns are the template — copy the pattern, not the code (Apache-2.0 note in §4).
- **B could leapfrog**: if B matures into a maintained, repo-backed port with a real C# expression layer, it still serves ACE only after DECISIONS #2 is revisited. Watch, don't chase.

---

## 6. Unknowns (honest list)

- B everything beyond its description: file layout, gate/tool counts, types, APIs, Pips/dupe/MP behaviour, collisions, license, whether "Expression (C#)" exists and what it runs. Requires a Lead-approved steamcmd download (the `~/wsdl` route RESEARCH.md used for other addons) — deliberately not done here.
- Whether A loads error-free on the current engine (ApiVersion 33) — needs the Lead's editor; this investigation launched nothing.
- Whether AD3 round-trips A's `WireNode` links and custom `WireComponent` subclasses (allowlist behaviour) — spike step 4.
- Whether A's bridge meta covers any ACE custom components (expected: no) — spike step 3.
- A's long-term maintenance and whether Marc will upstream to wiremod/wirebox (his comment invites outreach; no contact made — research only).
- Official C's revival odds (Nebual/Discord, per README) — watch item only.

## Sources

- Workshop: [A](https://steamcommunity.com/sharedfiles/filedetails/?id=3845705274) · [A change notes](https://steamcommunity.com/sharedfiles/filedetails/changelog/3845705274) · [A bug reports](https://steamcommunity.com/workshop/filedetails/discussion/3845705274) · [B](https://steamcommunity.com/sharedfiles/filedetails/?id=3856907985) · [B change notes](https://steamcommunity.com/sharedfiles/filedetails/changelog/3856907985)
- Steam API `GetPublishedFileDetails` for `3845705274`, `3856907985` (2026-12-15).
- sbox.watch: [wirebox-beta](https://sbox.watch/addons/wirebox-beta/index.md) · [wiremod-port](https://sbox.watch/addons/wiremod-port/index.md) · [wiremod.wirelib](https://sbox.watch/libraries/wiremod/wirelib/index.md)
- GitHub: [wiremod/wirebox](https://github.com/wiremod/wirebox) (repo API + README + commit history, 2026-12-15) · [wiremod/wire](https://github.com/wiremod/wire) (linked by A)
- Local: A install at `<steam-library>/steamapps/workshop/content/590830/3845705274/` (`metadata.json`, `wirebox_notice.txt`, 27 `.csx`); ACE GMod sources; `packages/ace/` port sources; [docs/decisions.md](../decisions.md)
