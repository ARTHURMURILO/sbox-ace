# Agent working rules

## Mission

Port ACE (Armored Combat Extended) to official S&box Sandbox. The approved decisions are in
[docs/decisions.md](docs/decisions.md); they override older planning notes where they
conflict. The evolving contracts and dev-loop notes are in `docs/`.

**This repo is ACE-only.** The standalone building-tool ports (Precision Alignment,
Multi-Parent, G-Rule, Improved Stacker, Physical Properties, Tank Tracks, Clipper) were
deleted on 2026-12-16. Adopt the Workshop **Building Tools** (`3856952480`) and **Datum**
(`3856840668`) addons for tooling; do not rebuild them here.

**Frozen contracts:** [docs/contracts/core.md](docs/contracts/core.md) (v1.1) is the
verified baseline for AceWorld/AceEntity/logging/tags/tool-helper seams;
[docs/contracts/contraption.md](docs/contracts/contraption.md) (v1.0) is the verified
baseline for the ACE contraption graph (CFW port), baseplate/mass/bullet-filter and
physical-parent lookups. Build against them; proposed changes need a Lead migration note.
Script-runtime limits and hot-reload caveats are in [docs/dev-loop.md](docs/dev-loop.md).
**UI style rules:** [docs/ace-ui-style.md](docs/ace-ui-style.md) (short repo skill:
[docs/skills/ace-ui-style/SKILL.md](docs/skills/ace-ui-style/SKILL.md)) — stock S&box
light tool window first, GMod ACE information flow second. Read it before touching
`Assets/ace/ui/**`, the tool sheets or the HUD.

## Scope guards

- **Addon code is `.csx` script assets under `Assets/`.** S&box addon projects cannot ship
  compiled C# from `Code/`. Scripts hotload automatically; files can reference types
  declared in other script files. Never put new shipped addon logic in `Code/`; use
  `Assets/ace/core`, `Assets/ace/damage`, `Assets/ace/combat`, `Assets/ace/data`,
  `Assets/ace/compat`. Publishable data/resources also belong under `Assets/`.
- **Keep tests out of runtime folders.** All probes, self-tests and test entities live in
  `packages/ace/Assets/tests/`. Never put a `*Probe`/`*SelfTest` class in `Assets/ace/**`,
  and never let runtime code depend on `Assets/tests/**`.
- **Data tables are generated, not hand-edited.** `Assets/ace/**` generated `.csx` tables
  are produced by the tracked generators in `tools/data-gen/` (damage/crates/missiles) and
  `tools/lua-extract/` (guns). Don't copy reference JSON back into the package; fixtures
  under `tests/fixtures/` are the source of truth.
- **Don't assume compiled-C#-only features work in scripts.** Verify networking,
  attributes, namespaces, custom GameResources and source-generation features against
  existing script addons and the engine docs before designing around them.
- **No E2/Starfall** work in this project. Native Pips + Wirebox signals only.
- **Mobility scope (updated 2026-12-23 by direct user request)**: the V1 no-mobility rule is
  superseded. ACE engines, gearboxes and fuel tanks are ported (models, sounds, linking,
  wire, internal health); the experimental vehicle HUD, test car, driver seat/input and
  custom raycast wheel drive are explicitly NOT wanted. Keep raw ACE behaviour and
  extension points for wheels/tracks/crew seats; do not reintroduce those inventions.
- **Adopt, don't duplicate**: AD3, Building Tools, Datum, Wirebox, Wiremod Port, Pips and Tool Tweaks are
  external standards (the two wiremods are optional and ACE supports either or both). Build only ACE itself.
- Never modify `ArmoredCombatExtended/` (the read-only GMod reference at `../ArmoredCombatExtended`),
  the GMod installation, the user's active S&box game, or `<engine>/addons/**`.
- **Never save a scene while play is active.** Stopping play does not undo a save; a
  play-time save bakes runtime-spawned Player/HUD copies into the scene file. Edit scenes
  only while stopped, and check `git status --short packages/ace/Assets/scenes/` after
  live testing; never commit runtime test props/scene changes.
- No upstream contributions/PRs are required. No publishing to the Workshop unless the
  user explicitly asks.
- No GMod Lua runtime/transpiler in this project; reference Lua may be read and
  transliterated.
- ACE/ACF licensing review is out of scope (decision #8): keep provenance notes for
  internal traceability, do not gate work or releases on licensing, do not contact
  ACE/ACF authors about it.

## Ownership and write scopes

| Owner | May write |
|---|---|
| Lead | repo root files, `docs/**`, `tests/**` (shared), `tools/dev/**`, integration fixes; coordinates all S&box/editor use and commits |
| Core | `packages/ace/Assets/ace/{core,data,compat}/**`, `tools/lua-extract/**`, `tools/golden-compare/**`, core probes in `Assets/tests/` |
| Damage | `packages/ace/Assets/ace/{damage,combat}/**`, `tests/damage/**`, `tests/fixtures/damage/**`, `tools/data-gen/**`, damage probes in `Assets/tests/` |
| Assets | `assets-src/**`, `tools/asset-pipeline/**`, `packages/ace/Assets/{models,materials}/**`, conversion reports |
| Integration | `tests/integration/**`, `tools/dev/staging/**` |

If a task board is in use it is authoritative for the current task's write scope; if a task
needs edits outside your scope, message the Lead instead of editing. One writer per file at
a time.

## Working method

- **Claim before working, complete with a handoff.** Use the shared task board when active:
  read the task, claim it with its current revision, do the work, then complete it with a
  concise handoff (what changed, how it was tested, known gaps, follow-ups).
- **Do not commit or run destructive git commands** unless you are the Lead. Keep changes
  in the shared working tree; the Lead makes commits/merges.
- **Reference the real source.** Read ACE/GMod sources or installed S&box docs; don't guess
  APIs. Check `<engine>/bin/managed/Sandbox.Engine.xml` and existing S&box addon code.
  Avoid undocumented internals where a public API exists.
- **S&box runtime is self-serve via the editor augmenter.** Agents drive the editor
  themselves with `tools/dev/editor-ctl` (ad-hoc: list/warm/status/compile/console/
  check/search/tools/call/run/play/stop/scenes/scene/equip/menu/press/release/binds/ui-*/
  shot/close) and `tools/dev/probe-run` (scripted scenario: launch/reopen -> scene? ->
  probe/exec/press -> marker or UI-ready wait -> UI click/scroll/dump/shot + camera shot
  -> stop/cleanup, with real exit codes: 0 OK, 1 FAILED/problem, 2 error/abort, 3 timeout).
  Full reference: [tools/dev/README.md](tools/dev/README.md); summary in
  [docs/dev-loop.md](docs/dev-loop.md) "Editor augmenter". Never close more than
  **2 editors** at once; with two open, `editor-ctl` needs `--pid PID` (or run from the
  project folder); `close` needs a PID/project/`--all` and refuses dirty scenes unless
  `--force`. `probe-run` reuses this project's editor, refuses dirty scenes
  (`--allow-dirty` overrides), and only evicts an idle clean editor when both slots are
  occupied. Never kill the user's own game; never KWin-click or send OS input to game
  windows. Input binds are injected in-engine through `Sandbox.Input.OnButton` (`press`,
  `--press`), UI clicks through `Panel.CreateEvent` (`ui-click`), tool equip via
  `SetToolMode`; `Input.SetAction` only lasts one frame. `compile` covers compiled `Code/`
  only — use `editor-ctl check` for `.csx`/hotload diagnostics. Manual hosting runs
  (`network_spawn_instance`) still need an announced window so probe-run slot-taking does
  not race them; use `editor-ctl call network_*` for ad-hoc multiplayer.
- **Tested dev-loop limits** are in [docs/dev-loop.md](docs/dev-loop.md): no static
  properties/mutable static fields in scripts, no `[ConVar]`/`[ConCmd]` registration,
  script hotload errors appear in the console.
- **Test evidence.** Provide the commands/tests run and results. If something can only be
  verified in S&box and that isn't available yet, say so and leave a reproducible test
  step. Lua fixtures use `luajit` (installed; Lua 5.5 is *not* compatible enough for GMod
  reference).
- **Assets/licences.** ACE/ACF MIT is treated as safe per the user's 2026-12-15 decision;
  do not gate work on licensing review.
- **Communication.** Keep messages concise. Escalate blockers early. Daily-style status
  notes go on the task/handoff, not by editing others' docs.
- **Definition of done:** code + tests/evidence + short docs/usage note; multiplayer, undo
  and dupe behaviour considered (and implemented when the feature touches them); no
  unresolved compile errors; changes confined to scope.

## Current focus (2026-12-16)

Active ACE work:
- **Damage:** debris + ceramic shatter follow-ups, barrel-parent muzzle regressions, timed
  cook-off/burning regressions; keep the damage/combat golden suites green.
- **Core:** ACE wire/Pips adapter follow-ups inside `ace/compat/wirebox`, config/menu fixes.
- **Assets:** ACE-only asset fidelity (bodygroups, `muzzle2`, remaining gun batch —
  converted models land in `packages/ace/Assets/`).
- **Lead:** Pass 3 landed (RMB select/link + E-unlink + R-clear, no tool fire/reload;
  sorted tree + slow 0.4× wheel; Category→Caliber Crate Config + 1:1 clamped per-round
  loadout sliders; 200 ms dwell HUD with direct-feed/mag layouts, Mag reload stat and
  unlinked pill rule; wire Fire/Reload/Unload + crate Active; 84mmAT4→rw61 fallback;
  first-load vs `MagReload` swap semantics; spawn clearance/gravity). Follow-up landed:
  link source/target outlines + toolgun beam, active-tool strip gating, Wirebox tip HUD
  suppressed outside non-ACE tools, large-count ammo font fit, 7.62 mm MG loadout clamp
  and direct-feed auto-feed from linked crates (no Reload wire needed when linked), and
  Wirebox `WireAceGun` held-`Fire` continuous auto-fire at the gun cadence (zero-interval
  probe guns stay single-shot on rising edge).
  Next are two-client
  checks for the new HUD/wire-crate values, ACE editor windows, commits and integration of
  remaining stages.

Carry-over gaps (ACE): some sounds/explosion effects are still placeholders; the packaged
model/material batch in the working tree is not yet committed and still has missing
models/materials/bodygroups/collision work; vehicle mobility is deferred by design; no
public playable build yet. UI: 3D spinning model preview in the detail pane is deferred
(user, 2026-12-16); only Dumb/Infrared guidance and Contact/Timed/Radio/Optical fuses are
attached (other data names warn/fallback); adopted rack/gun HUD values and the new
direct-feed/magazine/active states are not two-client verified; `WireAceGun` still lacks
`FuseTime`/`ROFLimit` and rack ports are partial. A used-magazine reload now charges
`MagReload` only after the magazine was fired (fresh load base only), matching upstream.
See the reports under `docs/reports/` for per-feature evidence and gaps.

## Next up (suggested handoff order, 2026-12-16)

1. **Assets:** review and commit the packaged model/material batch now in
   `packages/ace/Assets` (the runtime resolves gun/rack/crate model paths through
   `AceVisuals`), finish HMG `muzzle2`/bodygroups, collision/hitboxes, animation/sound
   wiring and missing external materials.
2. **UI/menu:** finish the remaining tree sections (Explosives, Mobility placeholders,
   Sensors, Tools, Crew, Extras, Options), add the deferred 3D spinning model preview in
   the detail pane, and cover remaining HUD panels (RWR/radar/crew). Two-client check the
   new HUD layouts and `WireAceAmmoCrate.Active`/rack payloads first.
3. **Server config:** wire the remaining `AceServerConfig` fields (health/armor/ammo
   modifiers, spalling multiplier, push settings, legality checks, rapid/large/smoke gun
   sub-limits) and a way to inspect/change them.
4. **Effects/sounds:** replace the remaining placeholder effects/logs where converted
   assets exist.

Done since the 10:34 handoff: **Wired two-client sync** — `it_wire_ace_probe` live PASS
2026-12-16 10:39 (host + client `[WireSync] ... PASS`, evidence in
`docs/reports/wire-spike.md`); **UI parity pass 1** — armor properties live only on ACE
Armor Properties (`ace_armor`: material/thickness/ductility, material picker, copy, reload
contraption info); ACE Menu (`ace_combat`) spawns guns/ammo crates only (no armor fields or
armor-plate spawn). **UI parity pass 2** — stock-S&box-light ACE Menu tree/detail + Crate
Config + HUD; missiles spawn empty racks with table capacity; crate-fed linking/unlinking
(R / E+R) with loadout/guidance/fuse adoption and 1:1 `ACE.AmmoBlacklist` round
permissions; `AceLinkingProbe` PASS 204 checks. Evidence in
`docs/reports/playable-combat.md` "Pass 2" and `docs/reports/logs/ace_linking_probe.log`.
**Pass 3** — live UI/reload/wire feedback round: RMB select/link (E unlink modifier, R
clear), no tool fire/reload, sorted tree + 0.4× slow scroll, Category→Caliber Crate
  Config with scroll-preserving rebuild, 1:1 per-round dynamic clamped loadout sliders,
  400 ms dwell/220 ms fade HUD, direct-feed vs magazine ammo layouts, Mag reload stat,
unlinked pill hidden, wire Fire/Reload/Unload + `WireAceAmmoCrate` Active gating,
84mmAT4→`rw61` fallback, spawn clearance and physics props, and reload semantics
(fresh 2.2 s vs 37.2 s empty-mag swap for 100mmAL). `AceWireCrateProbe` PASS,
`AceWireGunProbe` PASS, `AceVisualsProbe` PASS, `AceLinkingProbe` PASS (204 checks),
`AceAmmoProbe` PASS; offline suites green. Evidence in
`docs/reports/playable-combat.md` "Pass 3" and `docs/reports/logs/`
(`ace_wire_crate_probe.log`, `ace_wire_gun_probe.log`, `ace_visuals_probe.log`,
`ace_linking_probe.log`, `ace_ammo_probe.log`, `reload_manual_100mmAL.log`,
`ui_pass3_observations.log`, `offline_suites_pass3.log`).

Keep the offline suites green after each change: `tests/damage/run.sh`,
`tools/golden-compare/guns/run.sh`, `tools/golden-compare/points/run.sh`,
`python3 tools/lua-extract/verify.py`, `python3 tools/asset-pipeline/selftest.py --ace-root
../ArmoredCombatExtended`.
