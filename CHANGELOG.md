# Changelog

## Unreleased (stable, 2027-01-02) — Mobility HUD polish and depth-colored tree guides

Follow-up to the 2027-01-02 playtest-fixes batch, from a live review of the new
mobility HUD card and the tree guide lines.

- **Engine HUD fuel pill:** the `idle N` pill on the engine aim card is replaced
  by the fuel type, color-coded by fuel: Petrol amber (`#ffd98f`), Diesel
  red-orange (`#ffb3a2`), Electric cyan (`#8fe9ff`), Multifuel violet
  (`#d7ccff`). `AceHudPanel.SetFuelPill` sets `fuel-petrol` / `fuel-diesel` /
  `fuel-electric` / `fuel-multifuel` on the shared aim pill; other cards clear
  those classes so their pills keep the default blue style. Live screenshots
  for all four fuels: `docs/reports/screenshots/mobility_hud_fuel_pills.png`.
- **Mobility sub-lines trimmed to stop clipping on the 232 px card:**
  - Engine: `heat N °C · hp N% · N tank · N gearbox` (engine ID and fuel type
    removed; the title already carries the engine name and the pill carries the
    fuel).
  - Gearbox: `Manual`/`Automatic`/`CVT` · `N engine` · `N output` · `hp N%`
    (gearbox ID removed).
  - Tank: `L × W × H in` · `N engine` (redundant `Box` shape and duplicate hp
    removed; the Health stat already shows the percentage).
  - Inter Medium 10 px widths: engine about 196 px (up to ~204 px with
    two-digit link counts), gearbox about 184 px (~192 px two-digit), tank
    124 px (up to ~145 px at max dimensions) against 212 px content width.
- **Tree guide lines colored by depth:** ancestors now map to `guide-1` (root
  branch, blue), `guide-2` (subfolder, amber) and `guide-3` (deeper category,
  violet), cycling `(c - 1) % 3 + 1` for any future depth. Line width and
  placement are unchanged. New palette tokens `$tree-guide-1/2/3` in both
  light and dark themes; `$tree-guide` remains the neutral fallback. Evidence:
  `docs/reports/screenshots/options_menu_mobility_tree.png` (three tiers on
  Mobility > Engines > B4), `options_menu_missiles_tree.png` (Missiles branch),
  and UI dump counts `guide-1: 29`, `guide-2: 26`, `guide-3: 7`.
- **Tests/docs:** `AceMobilityHudProbe` now checks the fuel pill text and the
  trimmed engine/gearbox/tank sub-lines; live PASS
  (`docs/reports/logs/ace_mobility_hud_probe.log`). The UI captures and the
  four fuel-pill screenshots ran in a staged ACE test build while the dev
  editor was in use by the playtest; the final HUD probe was rerun on
  `packages/ace`. `options_menu_client.png` / `options_menu_server.png` were
  recaptured with the new guide colors. Updated report sections,
  `docs/ace-ui-style.md`, `docs/skills/ace-ui-style/SKILL.md`,
  `docs/parity-status.md`, README and the v0.4.8 Workshop draft. Not published.

## Unreleased (stable, 2027-01-02) — Playtest fixes: calibre labels, mobility HUD cards, 84mm model, HMG long barrel, crate filler, Options Client/Server, tree guides

Seven issues reported during a playtest (issues 6-7 were the lower-priority follow-up
requests). Full investigation, evidence and limits:
`docs/reports/playtest-fixes-2027-01-02.md`.

- **Autocannon calibre labels (issue 1):** `AceWeaponCatalog.CaliberOptionLabels` now
  suffixes every entry in a category when any displayed calibre repeats, so lists no
  longer mix `25 mm` with `20 mm · Autocannon` (the full Autocannon list now has
  `25 mm · Light Autocannon`, `50 mm · Autocannon`, etc.). `AceCrateConfigProbe` checks
  all 170 category/round lists; PASS.
- **Mobility HUD aim cards (issue 2):** looking at an ACE engine, gearbox or fuel tank
  now shows an aim card (same 200 ms dwell/card chrome as guns/crates): engine RPM,
  torque/power/fuel use, throttle bar, running/stalled/no-fuel/destroyed state and link
  counts; gearbox gear/ratio/torque/input RPM and links; tank fuel/capacity, dimensions,
  health and fuel bar. `AceHud` extends its trace detection and quantized signatures.
  New `AceMobilityHudProbe` PASS live.
- **84mm AT4 model (issue 3):** removed `AceVisuals.ModelFallbacks` (which mapped the
  missing upstream `models/weapons/w_rocket_launcher.mdl` to the 380 mm RW61 tube).
  Extracted/converted the GMod/HL2 base-game rocket launcher to
  `models/weapons/w_rocket_launcher.vmdl` + `w_rpg_sheet` material and packaged it.
  `AceVisualsProbe` PASS on final code (`84mmAT4 mounts the rocket-launcher model`).
  These assets are HL2/GMod base-game content, not ACE/MIT; provenance note in
  `CREDITS.md`. The mesh is the stock rocket launcher, not a bespoke AT4.
- **HMG long-barrel with Wiremod Port (issue 4):** `WmAceVisualGuard` now captures and
  restores `ModelRenderer.BodyGroups` along with the model, so Wiremod's part-box sync
  no longer resets long-barrel HMGs (bodygroup 2 = 4) to the short barrel. New
  integration stage `ace_hmg_barrel` (`tests/integration/stages/ace_hmg_barrel.json`):
  pre-fix control FAILED 2 long-barrel checks, fixed PASS; short/no-wire controls pass.
- **Crate Config HE filler snapping Projectile length (issue 5):** removed the stale
  `RefreshLoadout` clamp that rewrote `_tool.ProjLengthCm` down to `spec.LengthCm`
  (RW61 RA 161 cm), which fought the filler slider while the row still showed the
  converted length (193.1 cm). `AceCrateConfigProbe` keeps 193.1 cm through filler
  changes and audits 95 explosive-round missiles with no length changes; PASS.
- **Options restructured into Client / Server (issue 6):** the Options tree no longer
  lists raw ON/OFF buttons. `Options > Client` and `Options > Server` are selectable
  rows; selecting one fills the detail pane with grouped checkboxes/sliders (like
  Ammo). Old `OnOff`/`ToggleBoolOption`/`CycleNumberOption`/`NextPreset` helpers removed.
  - New `AceClientConfig` + Client pane: `Ambient overall sounds` slider (wired into
    `AceAudio` volume), `Allow lighting rendering` checkbox (gates ACE PointLights) and
    `Draw mobility rope links` checkbox (hides/shows rope root). Upstream tinnitus and
    dupe-folder entries are not implemented and the pane says so.
  - Server pane: Enable gunfire, Enable damage, Enforce points budget; Health/Armor
    multiplier sliders (0.1-10); Enable spalling + Spalling multiplier slider (1-5).
    Host only; non-hosts see the host-only note. Remaining upstream Server sections
    remain unimplemented and are listed in the footer.
  - Live UI verification: Client/Server screenshots, every toggle clicked twice, slider
    callbacks exercised on the live `SliderControl`s; `AceClientOptionsProbe` PASS for
    volume scaling, explosion light gate and rope toggle. Evidence in
    `docs/reports/logs/options_menu_ui_2027-01-02.log` and
    `ace_client_options_probe.log`, screenshots `options_menu_client.png` /
    `options_menu_server.png`.
- **Tree guide lines and clearer nesting (issue 7):** 14 px per-level indent (was 10)
  with 3 px vertical guide lines for every ancestor level (`AddTreeGuides`, palette
  `$tree-guide` light/dark); guides join across contiguous rows and run through every
  branch (Ammo, Mobility, Options, ...), so `Mobility > Fuel Tanks` reads as a child.
  Screenshot `options_menu_mobility_tree.png` shows the expanded Mobility/Engines tree.
- **Tests:** live probes `AceCrateConfigProbe`, `AceMobilityHudProbe`, `AceVisualsProbe`,
  `AceClientOptionsProbe` PASS; `ace_hmg_barrel` FAILED before / PASS after; Options UI
  toggles/sliders PASS. Offline suites: damage 66,111/0, mobility 3,443/0, guns
  5,168/0, points 200/0, Lua fixture verify PASS, asset selftest OK.
- **Docs:** new report `docs/reports/playtest-fixes-2027-01-02.md`; updated
  `docs/reports/options-menu.md` (dated follow-up), `docs/parity-status.md`, README,
  CREDITS, `docs/ace-ui-style.md`, `docs/skills/ace-ui-style/SKILL.md`,
  `docs/workshop/workshop-page.md`, `docs/reports/asset-fidelity.md`,
  `docs/reports/assets.md`, `tests/integration/README.md`,
  `tools/dev/staging/README.md`.
- **Not published** to the Workshop in this pass; the live Workshop page still has the
  2026-12-31 build. Not fixed / limits: no two-client rerun for HMG bodygroups or
  Options/HUD; only the wired Options subset; runtime-only config; filler slider fix
  verified via converter/code path, not a real mouse drag.

## Unreleased (stable, 2027-01-02) — New Advanced Duplicator 3 build supported (docs/tests only)

Checked the second, independently written Workshop item called **Advanced Duplicator 3**
(A R II O N, `3859110213`, BETA; tool id `advdupe`, saves in `advdupe/`) against ACE. The
port's existing dupe support was built against roo's Advanced Duplicator 3 (`3848112733`,
tool id `advdupe3`, saves in `advdupe3/`). Both are kept documented and supported; the old
one remains the one that opens existing `.dupe.json` saves.

- **No ACE runtime code change was needed.** ACE state is carried by `[Property]` members and
  both builds' capture/paste paths round-trip them through the engine's component JSON and
  GUID remapping. Unlike the two wiremods, there is no ACE-side adapter or spawner branch to
  add.
- **New test stage `ace_new_dupe` + probe `ItAceNewDupeProbe`** (`tests/integration/`):
  8-object rig (100mmC gun + two linked crates, damaged RHA plate, engine <-> tank <->
  gearbox reciprocal links, gearbox -> wheel, `AceContraptionLink`). Captures with
  `DuplicationData.CreateFromObjects`, round-trips the new build's `AdvDupeFile`, pastes
  through its real `AdvancedDuplicatorTool.SpawnFromBlock` progressive pipeline, then runs
  two small stock-`DuplicatorSpawner` pastes (gun-first and crate-first) with an external
  crate link.
  - **Live PASS** 2027-01-02: 8/8 roots, gun ammo `7/10`, `linkedStores=2` remapped to the
    pasted crates, crates `39/49` and `41/49` (`SupplyActive=false` kept), armor
    health/max-health kept, `engine.FuelLinks=1`, `engine.GearLinks=1`,
    `tank.EngineLinks=1`, `gearbox.EngineLinks=1`, `gearbox.WheelLinks=1`,
    `linkedTarget` -> pasted gun; both small pastes kept the internal link and cleared the
    external crate reference (`ResolveLinkedStores().Count == 1`). Log:
    `docs/reports/logs/ace_new_dupe_pass.log`.
- **Coexistence/saves:** both builds declare the global script class `AdvDupeFile` (old:
  `advdupe3/advdupefile.csx`, new: `tools/advdupe/advdupefile.csx`) and their save
  folders/formats are separate. Keep both subscribed if useful, but enable only one
  duplicator per game/preset; old `.dupe.json` files are not visible to the new build.
- **Docs:** new report `docs/reports/duplicator-ad3-2027-01-02.md` (comparison, live
  evidence, limits, coexistence notes); README, CREDITS, Workshop page draft,
  `tests/integration/README.md`, `tools/dev/staging/README.md` and `docs/reports/ad3-dupe.md`
  updated to list both builds. The new build's page lists SliceTool + Make Spherical as
  required items (used for GMod cut/sphere import; optional in practice per its changelog).
- Not published to the Workshop (no addon change); the live Workshop page still lists only
  the old AD3 link until the next addon update.

## Unreleased (stable, 2026-12-31, follow-up to `4aa34b1`) — Differential wheel torque axis fix

Fixes a live Steam Workshop report (Ballsack Dribling) that a T-shaped differential
(Engine -> Gearbox -> Differential -> Wheels) cambered the wheels into their suspension and
stalled the engine at idle under throttle.

- **Fixed: wheel torque used the gearbox/differential's Right axis instead of the wheel's
  rolling axle.**
  - **Cause:** `AceGearboxComponent.CalcWheel`/`ActWheel` (and reaction torque) used
    `WorldRotation.Right`. The converted `linear_*`/`transaxial_*` models render in their
    bind pose, yawed 90° from ACE/GMod's runtime `idle` pose: their outputs land on local ±X
    and the input on local −Y. Mounting a T-shaped differential stem-to-gearbox yaws it 90°,
    so its Right points down the chassis while the wheels on its outputs have lateral axles.
    Torque rolled/cambered the wheels; hinges blocked them, `CalcWheel` read ~0, the torque
    request stayed high and the engine pinned near idle in every gear. Nested gearbox and
    engine math matched upstream; the axis was the bug.
  - **Fix:** root gearboxes resolve a lateral drive reference from the linked engine's Right
    (fallback: own Right); nested gearboxes inherit it through `Calc`/`Act`. Each linked wheel
    then drives about its nearest local X/Y/Z axis to that reference, signed to agree with
    it. `CalcWheel`, `ActWheel` (torque, clutch target, brake) and reaction torque use that
    wheel axle. Mirrored wheels (180° yaw) spin the same way. Standard inline/transaxial/
    straight/clutch mounts with aligned engine, gearbox and wheel axes are unchanged.
  - **Evidence:** new `AceDifferentialAxisProbe` with Engine 3.2-B4 -> 4Gear-L-S -> 1Gear-T-S
    (stem to gearbox) -> two plain wheels hinged to the frozen differential about the lateral
    axle. Old code: engine 1059.1 rpm at full throttle (idle 900), wheels `(0,0,0)`, diff
    request 3484.3 Nm, 4 failed checks. Fixed code: engine 2807.3 rpm, both wheels
    `(0, 3.5782, 0)` (one mirrored), drift 0 in, 2 links kept, PASS. Logs:
    `docs/reports/logs/ace_diff_axis_probe_before.log`,
    `ace_diff_axis_probe_after.log`, `mobility_wheel_axis_regression.log`.
- **Tests:** `AceDifferentialAxisProbe` PASS (fixed) / FAILED (old code); `AceMobilityProbe`
  regression PASS with the previous inline values (rpm 958.1, wheelOmega -5.174); offline
  suites green (damage 66,111 checks, guns, points, Lua verify, asset selftest). One cold
  `AceMobilityProbe` run transiently missed its near-threshold RPM check while the automatic
  combat/contraption probes ran; the immediate clean rerun matched the old log exactly.
- **Docs:** `docs/reports/workshop-comments-2026-12-31.md` (investigation, evidence, reply
  draft), `docs/reports/mobility.md` §2.5 + updated mounting/known-limit notes, README
  mounting/limits, Workshop page v0.4.7 draft.
- **Not fixed / residual:** `WheelSide` still uses gearbox-local Y, so left/right
  clutch/brake and DoubleDiff steering may not split a transverse T differential's outputs;
  reaction torque is still applied to the gearbox body, not the physical parent; 90° snap
  has no per-wheel override; probe uses cube wheels on hinges, not real suspension; no
  two-client wheel-torque run. The converted models remain in bind pose.
- **Published:** release rebuilt with `python3 tools/dev/publish/prep_release.py` and uploaded
  to Steam Workshop item `3857938310` on 2026-12-31 17:23:58 UTC (1,962 files, 125,007,060
  bytes). Title, Public visibility, tags, thumbnail, description and 673 subscribers were
  preserved; only `ace/mobility/acegearboxcomponent.csx` changed from the live build.
  Change note (kept simple, no em dashes): `Fixed T-shaped differentials tilting the wheels
  and stalling the engine instead of driving.` Evidence:
  `docs/reports/logs/workshop_publish_2026-12-31.log`.

## Unreleased (stable, 2026-12-30, follow-up to `6864a5a`) — Wiremod client models and destroyed-prop gravity fix

Fixes two live reports from the Steam Workshop comments and the author's own testing. The
asset-health warning/notice pass from 2026-12-30 was reverted before this work (`6864a5a` has
the same tree as `03c37f8`); nothing here re-adds in-game warnings.

- **Fixed: clients saw solid grey-beige boxes instead of wired ACE models.**
  - **Cause:** with Wiremod Port installed (it is listed as a required Workshop item),
    `WmWirePart.UpdateModel` writes its own part box (`Model.Cube`, part tint, `Size/50`
    scale) to every wired ACE part on every machine. `WmAceVisualGuard` restored the ACE
    model on the host but failed on clients: its match required `LocalScale == Size/50`, and
    on a client the synced transform puts the ACE scale back after Wiremod writes the box,
    so `Model.Cube` and Wiremod's tint stayed. The collider was not scale-gated and did
    restore. A pre-fix two-client run reproduced `Model.Cube` with Wiremod's exact tints
    (`(0.45,0.42,0.34)` engine, `(0.35,0.35,0.40)` gearbox, `(0.45,0.36,0.28)` fuel tank,
    `(0.35,0.50,0.30)` gun) only on wired parts; unwired engine and B6Huge rendered real
    models on the same client.
  - **Fix:** `WmAceVisualGuard` restores whenever the renderer is `Model.Cube` while the
    captured ACE model was a real model, and no longer stops after the first restore
    (removed `_done`), so late/second Wiremod writes and client transform resets are
    repaired. Collider restore is unchanged.
  - **Evidence:** host + client Wiremod test, `AceWireClientProbe` on both sides
    (`docs/reports/logs/wiremod_client_models.log`, before/after screenshots in
    `docs/reports/screenshots/wiremod_client_*_fix.png`); all wired parts real on client
    after the fix at t=2/5/10/16 s.
- **Fixed: destroyed props popped up, froze in mid-air and never fell.**
  - **Cause:** `82714d0` froze wrecks (`MotionEnabled = false`) and the kill path called
    `DisableColliders()` on a still-dynamic body. Removing shapes from a live dynamic body
    rewrites the transform to the body offset: measured +108.52 in up / 137 in sideways on
    a shipping container per kill. The wreck then stayed frozen there. Shrinking was
    intended and is unchanged.
  - **Fix:** kill path no longer disables colliders. Wrecks keep real gravity physics and
    are made non-obstructive with stock `nocollide_props` (world-only collision) on root and
    child colliders plus `ColliderFlags.IgnoreTraces`; husks without a wreck freeze before
    disabling colliders; phase-out freezes before shrinking; same-tick kills no longer
    disable the wreck; `Network.Refresh()` sends the new state to clients.
  - **Evidence:** `AceSlagPhysicsProbe` and `AceDebrisProbe` PASS. Ground kill moved 0.3 in
    (was +108.52 in up / 137 in sideways); mid-air wreck fell 619.9 in with maxUpStep=0 and
    landed; stack top fell through immediately; same-tick kill fell 700 in; wrecks pass
    through props/players and are ignored by traces and ACE shots.
    Logs: `docs/reports/logs/ace_slag_physics_probe.log`,
    `ace_debris_probe.log`, baseline `ace_slag_baseline_2026-12-30.log`.
- **Tests/docs:** added `packages/ace/Assets/tests/AceWireClientProbe.csx` (manual two-client
  diagnostic), extended `AceSlagPhysicsProbe`/`AceDebrisProbe`, updated
  `docs/reports/workshop-comments-2026-12-30.md`, `docs/reports/wiremod-dual.md`,
  `docs/reports/slag-wrecks.md`, README multiplayer/wiring/debris notes and the Workshop
  page v0.4.6 change log + HOW TO USE multiplayer wording.
- **Delivery facts confirmed:** the published ACE item is complete and current (394 models,
  179 materials, 121 scripts byte-identical to repo scripts); a normal Sandbox host running
  the ACE Workshop addon advertises it and clients auto-download/mount it; joining clients
  ignore their own enabled addons; missing model failures are not a normal-host delivery
  bug. B6Huge (CamelCase source, lowercase Workshop file) rendered on a Linux client from
  the Workshop mount, so publish path lowercasing did not cause the reported boxes.
- Release rebuilt with `python3 tools/dev/publish/prep_release.py`; not published to the
  Workshop.

## Unreleased (stable, 2026-12-29, follow-up to `9ded55d`) — Click-to-edit numeric slider readouts across ACE UI

Follow-up to the gearbox-slider request: *"can you make so you can click on the numbers in here and
edit them manually! (For more accurate tuning and stuff by manually typing it out)"* — applied to
every numeric slider readout in ACE, not just gearboxes.

- **New shared control (`AceInlineNumber` in `AceArmorSheet`/`AceArmorySheet` UI):** each slider's
  numeric readout is a padded, hoverable hitbox (`slider-val-btn`) with the value label; clicking
  swaps it for an inline `TextEntry` at the same spot (current value shown as placeholder), and
  **Enter** (or clicking away / losing focus) applies. Another readout clicked while editing
  commits the previous one and opens the new one; the second editor keeps focus. Empty/invalid
  input closes without changing the value; values clamp to the control's range and are **not**
  snapped to `SliderControl.Step` (typed precision up to 6 decimals), so manual tuning is finer
  than dragging. The slider handle updates to the typed value and the owning stats/model refresh
  (`SetValue`/`OnApply`); a numeric-only `TextEntry` was avoided because it normalizes an empty
  blur to `0`, which would turn "open and click away" into a zero.
- **Coverage (whole ACE UI):**
  - **ACE Menu → Gearboxes:** Gear 1..N ratios, automatic reverse, final drive, CVT reverse/min/max
    target RPM/final drive; live stats/precision now up to 6 decimals; CVT min/max coupling still
    syncs both readouts/handles after a typed value.
  - **ACE Menu → Fuel Tanks:** Length/Width/Height (typed values pass through `ClampDimension`, so
    e.g. `12.34` applies `12.3` and the readout/slider show `12.3 in`).
  - **ACE Menu → Crate Config:** crate Length/Width/Height, gun/missile fuse settings (time,
    distance, altitude, probe depth, plunge/arming delays), and all crate loadout sliders
    (propellant/projectile length, filler volume, sub-caliber, det delay, cone angles, HE filler
    distribution). Typed loadout values still pass through the round converter and readout/handle
    show the resulting legal value; HE distribution is entered as the second share percent
    (`30` → `70/30`).
  - **ACE Armor Properties:** thickness (1-5000 mm) and ductility (-80..+80%), now with typed
    decimals shown in the readout; the thickness log slider handle moves to the typed value.
- **Visual/UX:** hover pill and blue editing highlight; inline entry right-aligned in the same
  header slot; larger hitbox (padded panel, `pointer-events: all`, `cursor: text`); slider/readout
  layout stays compact. Empty/invalid input no longer risks writing 0. Existing drag behavior and
  step snapping are unchanged.
- **QA:** live dev-editor checks covered real mouse clicks on the hitbox, typed decimals
  (`0.123456` gear ratio, `12.34` fuel length → `12.3`, `12.25` crate length, `0.25` loadout
  propellant length, `123.45` armor thickness, `-33.5` ductility), out-of-range clamp (`9` gear
  ratio → `2`), CVT max-below-min coupling (`1000` → `3100 rpm`), focus-switch commit-only-when-typed,
  and invalid/empty handling; screenshots `mobility_gearbox_typed.png` and
  `armor_editable_readouts.png`; log `ace_editable_readouts_ui.log`.
- **Docs:** README mobility row/quick controls/known limits, parity status, `docs/reports/ui-editable-readouts.md`
  (+ `docs/reports/mobility.md` pointer), Workshop v0.4.5 notes and comment reply draft updated.

## Unreleased (stable, 2026-12-29, follow-up to `ed028d6`) — Gearbox ratio sliders, in-place tune updates and wire-control fixes

Steam Workshop feedback: the top comment asked *"Is it possible to change gear ratios in
gearboxes? I cant find any sliders or smth"*; another reported that straight and transaxial
gearboxes did not work after a Claude-assisted test (and asked to test in a separate branch).

- **ACE Menu gearbox ratio sliders** (`AceArmorySheet` + new `AceGearboxTune` in
  `AceGearboxModel.csx`): selecting a gearbox now shows a **Gearbox tune** block under its
  stats. Manual/automatic: `Gear 1..N ratio`, automatic `Reverse ratio (gear N+1)`, and
  `Final drive` (-2..2, step 0.01). CVT: `Reverse ratio`, `Min target RPM`, `Max target RPM`
  (1..20000, step 50) and `Final drive`. Values refresh the stats live (`Ratios`,
  `Final drive`, `Reverse`, `CVT target`) and are cached per gearbox id while browsing the
  tree. Upstream reference: `acf_gearbox/cl_init.lua` `ACE_GearboxGUICreate` /
  `ACE_GearsSlider`.
- **Tune storage / runtime:** `GearTuneCsv` (`[Property, Sync]`) is a canonical CSV
  `final=..;gears=..;reverse=..;cvtmin=..;cvtmax=..`, parsed/clamped by `AceGearboxTune`
  (empty = spec defaults; extreme values clamp; CVT band keeps min+100 gap). `GearTuneCsv` and
  `GearboxTuneCsv` are on `AceGearboxComponent` and `AceCombatTool`; tuned spawns go through
  `SpawnGearboxProp/WithWire(..., tuneCsv)`; driver math uses the tune for forward/reverse
  ratios, final drive, and CVT target band. CVT min/max sliders sync each other after clamping.
- **In-place update (upstream `acf_gearbox:Update`):** `AceGearboxComponent.ApplyGearboxUpdate`
  applies a new id of the **same model** and/or a new tune, resets the gear state, updates
  rigidbody mass, and keeps links, health and wire companions. Different-model swaps are
  rejected with *"The new gearbox must have the same model!"*. The tool now shows
  **Update gearbox** while aiming an existing gearbox; LMB sends `UpdateGearbox` (host-only,
  owner/access/range-checked) instead of spawning. Messages: *"Gearbox ratios updated."* /
  *"Gearbox updated: <Name>."*.
- **Wirebox + Wiremod Port (important):** both companions (`WireAceGearbox`,
  `WmAceGearbox`) keep driving tuned gearboxes through `Gear`, `Gear Up/Down`, `Clutch`,
  `Brake`, `CVT Ratio` etc., and their `Ratio` / `Current Gear` outputs follow the tune.
  Fixed this pass: auto reverse now takes the tuned reverse ratio immediately in `ChangeDrive`,
  and `Min Target RPM` / `Max Target RPM` outputs report the **tuned CVT band**
  (`EffectiveCvtMinRpm/MaxRpm`, falling back to spec) instead of only spec defaults; in-place
  updates preserve both wire adapters, their probe/input state and outputs. Added probe helpers
  `ProbeOutputNumber` to both adapters.
- **Direction QA (no per-family sign bug):** live matrix (3.2-B4 engine, static welded
  chassis, plain wheel at a valid output) on inline, transaxial, straight/T5, clutch and
  automatic gearboxes: all forward cases give `omega.Right < 0` + negative bottom velocity X
  (roll +X); manual gear 4 / auto reverse flips positive; clutch is pass-through. Straight/T5
  and clutch outputs sit on +Y (parallel to the torque axis) and must be mounted transverse
  with coaxial wheels; inline/transaxial outputs point front/back. Rotating a straight or
  transaxial gearbox 90° points the torque axis along the chassis and blocks drive — the
  likely cause of the reported "wrong direction" result; the plain-prop rule from `ed028d6`
  still applies.
- **Evidence:** `docs/reports/logs/mobility_gearbox_tune.log` (tuned spawn/links/drive/shift,
  update, same-model swap, diff-model reject, clamp, CVT),
  `mobility_gearbox_direction.log` (5-family direction matrix),
  `mobility_gearbox_wire.log` (both wire adapters, auto reverse, Gear Up/Down, in-place update
  keeping companions, CVT target outputs + Calc), `mobility_gearbox_tune_ui.log` + screenshots
  `mobility_gearbox_sliders.png` / `mobility_gearbox_cvt_sliders.png` (ACE Menu manual, auto
  and CVT panels + live slider edits), and `mobility_gearbox_probe.log`
  (`AceMobilityProbe` RESULT OK exit 0). Offline: mobility 3,443 / 0 (+ loop table), damage
  66,111 / 0, guns 5,168 / 0, points 200 / 0, lua-extract PASS, asset selftest OK.
- **Docs:** README mobility row/quick controls/known limits; `docs/reports/mobility.md` §2.3–2.4
  + verification/limits; `docs/reports/workshop-comments-2026-12-29.md` comment answers;
  workshop v0.4.5 notes; parity status; release rebuilt and verified.

## Unreleased (stable, 2026-12-24, follow-up to `7ad5154`) — S&box Wheel/Motor tools rejected; wheels must be plain props

Investigation of the Steam Workshop report ("0.8L I2 diesel + 4-speed manual transaxle + an
S&box wheel and then an S&box motor: links accepted, in gear no power and engine refuses to
rev above idle even lifted off the ground"):

- **Reproduced on the reported rig** (`mobility_comment_rig.log`): 0.8L-I2 (idle 500, 158 Nm,
  flywheel 0.12 kg) + Diesel tank + 4Gear-T-S transaxle welded to a static chassis:
  - C1 plain free wheel prop behind the -X output: engine revs 500 → **2950 rpm**, wheel
    spins to **15.45 rad/s** — the ACE drivetrain path itself works.
  - C2 S&box Wheel-tool prefab (WheelJoint + WheelEntity attached to the chassis) **aligned**
    with the gearbox Right axis: also revs to 2950, wheel spins 15.45 rad/s.
  - C3 same prefab rotated 90° (WheelJoint axle not aligned): **engine pinned at idle 500 rpm**,
    request stays ~640, wheel cannot turn about the gearbox axis.
  - C4 S&box Motor-tool prop (HingeJoint + MotorEntity): **engine pinned at idle 500 rpm**,
    request ~639, wheel turns on its own hinge axis not the gearbox axis.
  - Linking both (as reported) leaves at least one non-spinning target, so load stays above
    idle torque and the engine never leaves idle.
- **Root cause:** ACE's gearbox drives linked props by setting angular velocity about the
  gearbox's Right axis and measures wheel RPM about that same axis. S&box's Wheel/Motor tools
  put their own joints/motors on the prop; when those block rotation about the gearbox axis
  (or the prop is not aligned), wheel RPM stays 0 → the ACE request formula
  `(InputRpm - WheelRpm) * InputInertia` stays high → `min(TorqueDiff, TotalReq)/Inertia`
  eats all idle torque and the engine holds at idle. Upstream ACE also expects plain props;
  the port was wrong to accept S&box tool-driven targets silently.
- **Fix:** `LinkWheel` now rejects targets carrying S&box Wheel/Motor tool components
  (`AceMobilityLink.SboxToolDriveKind`: WheelJoint/WheelEntity anywhere in the target subtree;
  MotorEntity on the target or on a scene joint referencing it, covering both Motor-tool
  props). Clear rejection notices: *"That wheel is driven by S&box's Wheel tool
  (WheelJoint/WheelEntity). ACE gearboxes drive plain wheel props — remove the S&box Wheel tool
  and link a normal prop instead."* / *"... driven by S&box's Motor tool (HingeJoint/MotorEntity)
  ..."*. Plain props still link and drive. Evidence:
  `docs/reports/logs/mobility_sbox_tool_reject.log` — plain wheel accepted & drove (2950 rpm,
  15.45 rad/s), S&box wheel/motor/base all rejected, `WheelLinks=0`.
- **Docs:** README mobility row + Quick controls + Known limits now say wheels must be plain
  props with the axle aligned to the gearbox Right axis, and that an engine idling in gear
  means the linked wheel is blocked/held. Workshop v0.4.4 text added.
- Probe regression, offline suites, editor check and release rebuild re-run before commit.

## Unreleased (stable, 2026-12-23, follow-up to `5cb5081`) — link connections on real model attachment nubs

- **Anchor correction:** removed the made-up collider/top-centre link anchors. `AceMobilityVisual`
  now reads each model's Source attachments (`driveshaft`; `input`, `driveshaftL`, `driveshaftR`)
  and maps the converted VMDL raw values `(x,-z,y)` onto the visible nubs (verified with rendered
  marker cubes on transaxial_s/t5small; all 6 gearbox families checked numerically: `linear_s/m/l`
  inputs top at z 11.6/17.4/29 & outputs at x +8/-9.6, +12/-14.4, +20/-24; `transaxial_s` input
  -Y 8 & outputs ±8; `t5small` output +Y 20; `flywheelclutchs` output +Y 3).
- **Engine -> gearbox rule** now uses the real nubs with a centre→nub outward direction (see the
  engine follow-up below; supersedes the Forward/`-GetRight` axis rule).
- **Gearbox -> wheel/nested gearbox rule** now chooses the real `driveshaftR/L` nub by horizontal
  outward direction and requires the target (wheel prop origin or nested gearbox `input` nub) to
  sit **in front of** that nub within 45° — no more "beside the gearbox on its left/right".
  Inline/linear gearboxes link wheels front/back; T5/flywheel link beyond their +Y output; sides
  rejected. Live evidence (all 6 gearbox models, anchors + front/back/side placements):
  `docs/reports/logs/mobility_nub_rules.log`.
- **Ropes on real nubs, drivetrain only:** engine `driveshaft` → gearbox `input`; chosen output
  nub → wheel origin / nested `input`; fuel-tank links no longer draw a made-up rope (upstream ACE
  only ropes drivetrain links). Probe now expects 4 ropes (its 4 drivetrain links); sync smoke 2.
  Screenshots: `docs/reports/screenshots/mobility_nub_links.png` (b4med→linear_s→wheel on nubs),
  `mobility_attachment_markers.png`. (Engine-family nub positions were tuned in the follow-up
  below; an earlier note here about `inline6l`/`v8l` attachments sitting outside the mesh referred
  to the pre-fix mapping.)
- **Engine nub follow-up (user screenshots):** per-family `driveshaft` mapping — inline/V4/V8/V12
  raw `(0,a,-b)` now lands on the rear flywheel `(-b,0,a)` instead of floating `b` inches out to
  the side; `turbine_*` flipped to the visible -X side nub; radial/AGT/V10/origin nubs verified
  unchanged. Engine direction is now centre→nub (gearbox beyond the nub): fixes radial sideways,
  AGT/gasturbine end, rotary axis, turbine side. 12-engine live matrix PASS (nub positions +
  beyond-nub accept / opposite reject), transaxial re-verified under nub-front rule. Screenshot
  `docs/reports/screenshots/mobility_engine_nubs.png`.
- Tests/docs: `AceMobilityProbe` updated (nub rules, side-wheel rejection, 4 ropes) and PASS;
  `docs/reports/mobility.md` §2/§2.1 rewritten around attachment nubs; README/parity/workshop
  (v0.4.3) updated. Offline suites, editor check and release rebuild re-run before commit.

## Unreleased (stable, 2026-12-23, follow-up to `8574e4f`) — clutch reaction spin + engine load verification

- **Free clutch/gearbox no longer spins up like a wheel.** The engine applies no torque to any
  body (verified in code); the rotation was the gearbox's own reaction torque accumulating on an
  unwelded prop (upstream ACE applies reaction to the root parent / welded chassis absorbs it).
  Reaction is now scaled per-second (`x dt`) instead of per-tick: live test clutch angular
  velocity stays at 0.00 rad/s under drive (was climbing to 1.71 rad/s in 2.5 s).
  `ReactionTorqueScale` property can still zero it for free props.
- **Engine load verified ACE-faithful** (inertia `flywheelmass·π²`, clutch-capped requests,
  `min(TorqueDiff, TotalReq)/Inertia` subtract): 1.4-B4 against a fixed wheel pins at idle
  (600 rpm, full throttle). Big engine + small clutch slips by design (ACE behaviour): 19.0-V8
  vs fixed wheel — Clutch-S-S (1140 Nm) revs to 2474 rpm, Clutch-S-L (14000 Nm) holds 500 rpm.
  If your engine won't slow against resistance, the clutch/gearbox torque cap is below engine
  torque — fit a larger clutch/gearbox (or lower gear).
- **S&box angular-velocity cap workaround:** physics hard-caps bodies at 39.27 rad/s (2250°/s;
  verified by setting 120 rad/s — clamps instantly, no per-body API). Direct-drive wheels max at
  375 rpm, which would pin a small engine at idle even with a free wheel; wheel requests now
  treat a capped wheel as matched (clutch slipping at the cap). Free-wheel rig now revs to
  4410 rpm; fixed-wheel rig still holds idle. Evidence: `docs/reports/logs/mobility_clutch_load.log`,
  `docs/reports/logs/mobility_v8_load.log`. Probe PASS; offline suites green.

## Unreleased (stable, 2026-12-23, follow-up to `e3fd091`) — mobility networking pass + stability

- **Link-state replication (host → clients):** new `AceMobilityLinkSyncSystem` scans the host's
  link lists every 0.15 s, tracks edges (engine→tank, engine→gearbox, gearbox→wheel/nested
  gearbox), diffs changes and broadcasts `AceEngineComponent.RpcMobilityLinkMirror`
  (`[Rpc.Broadcast(HostOnly|Reliable)]`); resends every edge when a client joins; singleplayer
  sends no RPC. Clients apply via `AceMobilityLink.ApplyMirroredEdge` → `MirrorEdgeLists`
  (idempotent, host no-op) so link lists/ropes/link status now exist on clients. Covers tool
  links, auto-unlinks and AD3 links because it observes the lists.
- **Client audio:** new `AceMobilityClientAudioSystem` (non-host only) drives the engine loop
  from synced `Running/SoundEnabled/EngineId/FlywheelRpm/Throttle` using the same
  `AceLoopSound` Time-seek loop (locally smoothed, 0.15 s guard, fade stop) and plays ACE's
  shift clunk on synced `Gear` changes (0.12 s rate limit). Host audio path unchanged.
- **More synced fields:** engine `EngineId`, `SoundEnabled`, `Throttle`,
  `ContraptionMassKg`, `PhysicalMassKg`; gearbox `GearboxId`; tank `LengthIn/WidthIn/HeightIn/
  FuelType/Shape`; Wirebox/Wiremod `Mass`/`Physical Mass` outputs read the synced values.
- **RPC hardening:** link/unlink/tank-update were already ownership-checked through
  `AceToolkit.CanEdit`/`OwnableExtensions.HasAccess`; added `AceToolkit.CallerCanReach`
  (remote caller must have a live player within 1024 in of both endpoints) to `RequestLink`
  and `UpdateFuelTank`. Note default `sandbox.ownership.checks=false` means ownership checks
  allow everyone, so the range guard matters on default servers.
- **Spawn health stability:** `AceSpawner.AddMobilityInternal` initializes `Health` (and
  `DerivedAreaCm2`) directly instead of relying only on `OnStart`; `AceInternalComponent.OnStart`
  is defensive around a Breen receiver-type exception observed in scripted spawns. Four
  consecutive fresh engines read 16.08/16.08.
- **Transaxial turbine link rule live-verified:** `Turbine-Small-Trans` links a +Y-side gearbox
  (angle=1) and rejects behind/right; normal `Turbine-Small` links behind and rejects +Y side.
- **Host smoke evidence:** `docs/reports/logs/mobility_sync_smoke.log` — link sync tracked
  edges, ropes=3, mirror add/remove, host-safe broadcast, health×4, client-audio path via
  `ForceForTest` (`voices=2 seeks=2 shifts=0 err=''`, shift → `shifts=1`, off → `voices=0`).
  `AceMobilityProbe` asserts `linkSync=True trackedEdges=7 clientAudio=True clientVoices=0` and
  PASSes. Evidence reports updated (`docs/reports/mobility.md` §4).
- **Honest limits:** no real two-client run (single-editor host smoke only); client ropes/audio
  not observed over a network; late-join refresh, MP dupes, wheel transform sync, client missile
  motor audio and client tank-explosion FX unverified/unimplemented; drivetrain torque-to-wheel
  and single-wheel roll verified, but a full jointed-chassis drive test was inconclusive (rig
  hovered above roof in the ad-hoc script; deprioritised per user); no crew/HUD/test-car/tire
  physics/tracked vehicles; Box-only tanks; no fuel leaks/refuel sounds.

## Unreleased (stable, 2026-12-23, follow-up to `4b8b025`) — radial engine loop sound fix

- Found why the radial engine loop sounded "a little off": restart-on-finished left an
  audible 150-250 ms dropout/fade every loop. Captured game audio via PipeWire monitor with a
  24.0-R7 (1.421 s clip): 25 low-energy RMS windows at loop restarts (RMS 0.06-0.08 -> 0.011-0.015;
  min 50 ms RMS 0.013 vs 0.074 median). Native `SoundFile.FromWav(loop:true)` + `PlayFile` is
  clean in Roslyn but unreachable from gameplay scripts: Breen cannot bind `FromWav/FromPcm`
  (`Span<byte>` arguments), and resource-loaded SoundFiles do not loop.
- Fixed by looping the `.sound` event handle with `SoundHandle.Time = 0` before the clip ends:
  new `AceLoopSound` helper with source clip durations (76 engine + 4 missile motor WAVs),
  pitch-aware guard (0.15 s real-time, clamped 0.05 s..12% of clip, widened after tick hitches),
  one seek per 0.15 s; `StopSound` now uses `SoundHandle.Stop(0.2 s)` fade. Pitch/volume formulas
  unchanged. Missile motor loop moved to the same helper.
- Verification: after-fix 24.0-R7 audio capture has 0 low-energy/quiet windows after onset and
  min 50 ms RMS 0.032 vs 0.063 median; seeks=3/restarts=0, no fallback warnings
  (`docs/reports/logs/radial_engine_loop_fix.log`). `AceMobilityProbe` PASS (turbine 1.26 s loop
  `seekLoop=True, seeks=1, restarts=0`; probe starts it after scene-load stalls);
  `AceMissileProbe` PASS; `tests/mobility/check_loop_durations.py` PASS (80 clips verified
  against WAV headers, now part of `tests/mobility/run.sh`); offline suites green; release
  rebuilt.

## Unreleased (stable, 2026-12-23, follow-up to `545a781`) — mobility corrections + Options

### Mobility feedback fixes (user playtest)

- Fuel tanks are procedural like upstream ACE: Mobility > Fuel Tanks is a Crate-Config-style
  panel (fuel type Petrol/Diesel/Electric, Box, Length/Width/Height 5-250 in, default
  10x10x10) with ACE's scalable tank formulas for capacity/empty/full mass; LMB spawns and LMB
  on an existing tank resizes/retypes it in place (keeps filled fraction, unlinks engines on
  fuel-type change, rescales the prop). Legacy preset sizes are data-only, no longer in the
  menu/tool.
- Linking works and explains itself: engine -> gearbox requires the gearbox behind the engine's
  driveshaft (or on a transaxial turbine's side output); gearbox -> wheel/nested gearbox
  requires the target beside the gearbox on its left/right within 45 degrees (0.7 cosine,
  stretch 1.5x, revalidation every 0.5 s). `RequestLink` is a host RPC so client RMB works;
  success/failure/selection toasts go through Sandbox Notices (host/local and remote).
- Link ropes: `AceMobilityRopeSystem` draws sagging cables with amber endpoint markers for
  engine<->tank, engine<->gearbox and gearbox<->wheel/gearbox; host-drawn from live links.
- Engines no longer start from fuel alone: `Active` defaults false; only an edge-triggered wire
  `Active` signal starts an engine with usable fuel. Dry tanks stop the engine and clear
  Active; refuelling does not restart without a new signal; Active off stops; destroyed/low
  health clears Active. Wirebox/Wiremod Port adapters updated to edge-triggered semantics.
- Engine sound fixed: `SoundHandle.Loopback` is voice-loopback (muted every loop); removed,
  positional playback parented to the prop, restarted when the clipped WAV ends, RPM-pitched.
  Missile motor loop got the same fix.

### Options menu (from `experimental`)

- ACE Menu > Options: Gunfire, Damage, Spalling, Spalling multiplier (1-5x), Enforce points
  budget, Armor modifier, Health modifier; host-local, applied live.
- `AceServerConfig.SpallingMultiplier` added. Wired `SpallingEnabled`/`SpallingMultiplier` into
  `AceGun` spall, and `ArmorMod`/`HealthMod` into `AceArmor` derived stats (experimental hooks),
  with `AceConfigModsProbe` extended for the spall multiplier.

### Verification

- `AceMobilityProbe` v2 PASS; staged dual-wire mobility test fails=0; procedural tank damage/
  explosion probe; Fuel Tank Config menu smoke; tank tool spawn/update; link feedback + rope
  screenshot; `AceConfigModsProbe` PASS; Options row clicks live; offline suites green.

## Unreleased (stable, 2026-12-23) — base `ec58a75`

### Mobility port (engines, gearboxes, fuel tanks)

- ACE engines (114), gearboxes (151) and fuel tanks (50 sizes / 45 models) with converted
  models, 76 engine loop sounds, data regenerated from ACE (real gear-table final
  drive/reverse/neutral/CVT targets, double-clutch, parentable, transaxial, tank NoLinks).
- Raw-ACE runtime: engine torque curve/drag/flywheel/fuel/heat and loop sound; gearbox
  auto-shift, manual/CVT/reverse, double-differential, nested gearboxes and torque to
  linked wheel props; fuel tank capacity/mass/consumption and Refuel Duty; internal
  health (engine torque derate + shutdown, fuel tank explosion) wired to the existing
  internal component system.
- ACE Menu Mobility branch + tool spawn kinds; RMB linking (engine↔gearbox/fueltank,
  gearbox↔wheel prop/gearbox) with upstream angle/distance/fuel/NoLinks rules and unlink.
- Wirebox and Wiremod Port companions for engine, gearbox and fuel tank.
- No test car, vehicle HUD, driver seat/input or custom raycast wheel drive (per request).
- 5 fuel sizes with HL2 world-prop models absent from ACE are hidden from the menu.

### AD3 dupe persistence overhaul

- Ammo crates no longer duplicate empty: `AmmoCount`/`Capacity`/`SupplyActive` persist;
  legacy pre-fix dupes restore from the crate's configured weapon/round/loadout.
- Persisted: gun linked stores + fuse time, rack linked stores, missile plunge-fuse and
  target fields, internal health/destroyed (destroyed stays destroyed), mobility links.
- Live AD3 round-trip probe covers gun+armor, two linked crates (one supply-inactive),
  rack + missile crate (launch + auto-reload), armed mine, destroyed internal, link refs
  and legacy restore.

### Context-menu Collisions for ACE props

- New ACE-owned bridge appends the stock-style Collisions submenu (Prop Collisions /
  World Collisions) to the Inspector menu for every ACE prop (armor, guns, crates, racks,
  mining/explosives, mobility parts), host-authoritative with access checks, using the
  stock `nocollide_props`/`nocollide_world` tags. No `Prop` component added.

### Muzzle flash/smoke from ACE's per-class definitions

- New procedural muzzle FX (engine textures/particles) for C/MO/MG/AC/RAC classes:
  flash, smoke, ground shockwave/dust for cannons/mortars, warm light, camera shake;
  84 mm AT4/rocket launchers add backblast smoke/flash/dust. Stock prefab clone is the
  fallback only. Howitzer is no longer visually dead.

### Explosion FX fixes (since `b87c199` base)

- UE-style layered procedural explosion blasts from filler radius (glow, fireball, embers,
  lit smoke, debris, ground shockwave, delayed smoke, light); unclamped radius; duration
  scales with size; smoke staged behind the fireball.
- Airbursts no longer leave floating crater marks; stale 10 s Contact fuse timer no longer
  airbursts shells mid-arc; BOMB filler ceiling now scales with spec weight (1000 kg bomb
  550 kg instead of capped ~256 kg).

## Unreleased (stable, 2026-12-20) — base `b87c199`

### Missiles, racks, guidance and fuses

- All 27 missile specs and 56 rack models load and launch; Y-long rack/missile
  models yaw-corrected so launchers and missiles no longer render sideways
  (56/56 racks, 27/27 missiles verified in play/probes).
- Guidance ported/extended: live Infrared/TopAttackIR (including hot gun barrels
  as lockable heat sources), SACLOS/Command/Wire/GPS command steering, Radar and
  Semiactive seekers, Beam_Riding, Antimissile. All data fuse names work:
  Contact, Timed, Radio, Optical, Overshoot, Altitude, Plunging.
- ACE Menu **Rack picker**: missile detail page lists every whitelisted rack;
  the chosen rack spawns with its own model/capacity/mass, invalid racks refused.
- Salvo sequencing for multi-tube pods; `AceFlare` decoy with wire Deploy Flare;
  motor/smoke trails and exhaust light; target-position wire input on racks.
- Warhead fixes: HEAT slug uses SlugMV, APHE keeps kinetic + blast, plunging jet
  aims down, missile penetrations spawn spall like gun rounds.
- Crate Config auto-grows too-small crates to fit a round and prefills filler for
  filler rounds; racks keep adopted guidance/fuse after unlinking the crate.

### Guns: physical rounds everywhere, autocannon cycle

- Every ACE Menu gun fires physical trace shells at all RPMs — the 64-shell
  analytic fallback is gone. High-RPM budgets (16ms steps, 50k in / 320 steps),
  rotary 30k / 120; absolute next-fire timing + ROFLimit wire input; FuseTime
  self-detonation for physical shells; linked guns migrate to physical on link.
- Autocannon animation fast cycle (GMod parity): shoot scrubbed over CloseTime,
  then load over the rest of the real fire interval. Calibre labels snapped
  (`30 mm · Autocannon` instead of upstream-typo `30.1mm`).
- Shell visuals driven every tick at interpolated sim positions; shell objects
  are positioned at the muzzle before their trails are born (no more ribbons
  from world origin across the scene).

### Impact FX

- Speed-scaled trail lifetimes with a 0.03s floor; fragment streaks ~110in.
- Shrapnel/spark fragment visuals now trace-stop at surfaces instead of flying
  through walls (damage traces unchanged and authoritative).
- Hole/mark caps raised: 1024 marks (oldest-first recycle), 256 concurrent real
  decals with oldest-decal eviction for bullet holes; bullet holes no longer
  coalesced away. 90s mark lifetime and the 24-holes-per-penetration cap unchanged.
- Impact sparks scale size/brightness with camera distance so hits read at range.
- Mark/fragment primitives hidden until their third update (no one-frame
  unscaled-prims star blob at impacts); hot-rim tint deepened and shrunk.

### Misc

- Wirebox + Wiremod Port: ROFLimit/FuseTime gun inputs, rack Target Position /
  Deploy Flare inputs. Wiremod Port bootstrap now skips cleanly when the addon
  is absent instead of warning.
- Zero owner immunity: the shooter is no longer trace-ignored by any gun;
  standing downrange in front of a firing gun (including your own) is lethal.
  HE blast self-damage already worked that way.

### Known limits

- Launched missiles are host-authoritative physical entities; remote clients do
  not see missile bodies/trails yet (no replication).
- Radar/semiactive guidance are simplified (signature tags, no RCS/clutter/notch);
  Radio/Optical fuses approximate ACE. Target position is a fixed wire point
  (no tracked-entity lock UI). Rocket motor sounds not converted.
- Wiremod Port companions updated but untested live (addon removed from library).
