# ACE playable combat shell — task-17 report (Core)

Status (2026-12-15): implemented; **all ACE probes GREEN live in ACE (engine 26.12.15b)** —
`AceCombatToolProbe` PASS (19:36 run), coexisting with `ACECombatDepthProbe` PASS,
`ACECombatProbe` 7/7 and `AceContraptionSelfTest` PASS. Builds on Damage task-13 (`ace/combat/**`, unchanged) and Core
task-14 (`AceSpawner` + gun tables). User priority: ACE + Multi-Parent only (PA paused/Datum adopted).

## What shipped (Core-owned paths only)

| File | Contents |
|---|---|
| `ace/core/tools/AceCombatTool.csx` | `AceCombatTool : ToolMode` (`ace_combat`, Tools tab, Building group). `[Property]` spawn settings (kind, material/ductility/thickness, gun/round/lengths/filler, ammo load, freeze). LMB spawn at aim, RMB fire aimed gun, R cycle AP/HE/APHE, E (Use) reload aimed gun. Host RPCs (`[Rpc.Host(NetFlags.OwnerOnly)]`) with `FireToolAction`/undo via stock `AddUndoObject`. |
| `ace/core/tools/AceCombatActions.csx` | Shared host logic used by both the toolmode RPCs and the automated probe: `TryFire` (access check via `AceToolkit.CanEdit`, `AceGunDatabase.CanUseAmmo` validation, then `AceGun.TryFireFrom`), `Reload` (access + `AmmoCount` set + `NotifyChanged`), `NextRound` cycle helper. |
| `ace/core/spawn/AceSpawner.csx` (extended) | New `SpawnGunProp(root, gunId, roundType, propLen, projLen, filler, ammo, owner)` overload configuring all `AceGun` fields before the first snapshot (old overload delegates). |
| `ace/tests/AceCombatToolProbe.csx` | Automated evidence probe (lane z=3000): spawns plate+100mmC via spawner helpers, fires AP (ammo 3→2, plate damaged), switches to HE and fires (ammo→1), denies no-caller fire/reload, reloads to 12, denies empty fire, cleans up. Logs `[ACE] AceCombatToolProbe: PASS (...)`. |

Spawn visuals: armor plate = scaled `Model.Cube` + `BoxCollider` + frozen `Rigidbody` with ACE
mass formula (thickness/area/material `MassMod`), mirroring the combat probe's plate construction.
Gun = autocannon sample VMDL (`models/autocannon/autocannon_20mm.vmdl`) when it loads, else a
placeholder cube; collider is a fixed approx box either way. Placement: at the aim hit, offset
along the hit normal, yaw aligned to the normal, lifted above ground. Everything goes through
`AceSpawner` (category limits, `ace` tag, `Ownable` before snapshot, `NetworkSpawn(true, null)`).

Firing: right-click while aiming at an ACE gun (crosshair on the gun prop). The shot originates at
the gun's muzzle (`MuzzleOffset`) along the *player's* aim direction, so the player aims the gun
by aiming past it; range/penetration/ricochet/HE-detonation behaviour is Damage's `AceGun` +
resolver (HE blast target loop and spall traces remain Damage task-18 placeholders: detonation
outcome only, spall params only, no sounds — logged as such).

Feedback: toolgun screen text (`ACE 100mmC AP | LMB spawn | RMB fire | R round | E reload`),
action hints, throttled `[ACE]` log lines for aimed-gun status/fire/reload/denials, plus Damage's
per-shot logs and debug draw lines. No HUD panel or sounds in this slice.

## Automated evidence (offline, pre-live)

- Stub compile (dotnet 9, hand-written Sandbox/Damage surface): all Core scripts incl. toolmode,
  probe (with `AceCombatActions`/`AceGun`/`AceArmor` stubs mirroring public APIs) — 0 errors.
- Gun golden suite unaffected: `tools/golden-compare/guns/run.sh` PASS (5,168 checks).
- Live probe run (Lead, clean-reopen/hot-reload ACE editor, engine 26.12.15b): after two Breen
  fixes (typed out-arg call sites incl. no forwarding of out params; `Vector3.Forward` since
  S&box is Z-up):
  ```text
  [ACE] AceCombatToolProbe: AP fired outcome=penetrated impacts=1 ammo=2
  [ACE] AceCombatToolProbe: HE fired outcome=detonated ammo=1
  [ACE] AceCombatToolProbe: deny/reload/empty checks done (empty error: no ammo)
  [ACE] AceCombatToolProbe: PASS (spawn plate+gun, AP fire, HE switch, reload, access/empty denial, cleanup)
  ```
  Temporary probe objects were removed afterwards (scene keeps Map + AceContraptionSelfTest +
  ACECombatProbe). User manual observations from the same session: the ACE Combat tool registered
  in the Tools tab and spawned armor plates; right-click produced the aimed-gun guidance log
  (the gun must be spawned by switching the *Spawn kind* property to 1 — easy to miss, hence the
  added hint below). Manual gun spawn/fire by the user remains untested.

## Manual recipe for the user (once live-verified)

1. Open ACE (Lead launches the editor), play the testing scene.
2. Open the toolgun menu → Tools → **ACE Combat**.
3. Aim at any surface, set *Spawn kind* in the tool panel (0 = armor plate, 1 = gun), left-click
   to place it where you aim. Adjust material/thickness/gun/round/lengths in the panel first.
4. Place an armor plate downrange, then a 100mmC gun. Stand behind the gun and aim your crosshair
   *at the gun prop*, then right-click to fire along your aim. `R` cycles AP→HE→APHE, `E` reloads
   the aimed gun to the panel's ammo load. Verify ammo drops on the toolgun screen/log.
5. Left-clicking again spawns more pieces (subject to ACE spawn limits; undo works like stock tools).

## Coordination / API notes

- Damage `AceGun` public API used: `TryFireFrom`, `[Property]` fields, `[Sync] AmmoCount`, and
  (landed during task-17) `TryReload`/`SetRoundType`/`CanFire`/`MaxAmmo`. `AceCombatActions.Reload`
  sets `MaxAmmo` to the requested load then calls `TryReload` (already-full treated as success);
  round selection goes through `SetRoundType`; the spawner sets `MaxAmmo = AmmoCount` before the
  first snapshot. (Fix applied after Damage's offline compile flagged `AimRay.Direction` — now
  `AimRay.Forward`, per S&box `Ray`.)
- Integration task-19 stages AD3 dupe proof for this shell; `AceArmor`/`AceGun` state is
  `[Property]` (AD3-persisted per frozen core contract v1.1). Not re-verified here.

## Gaps

- Manual gun spawn/fire/UI flow untested by the user (probe-verified only). Discoverability:
  *Spawn kind* (0=armor/1=gun) is a panel property — the 19:30 manual test spawned plates and
  right-clicked without a gun present. Added a throttled log hint when aiming at ACE armor
  ("set Spawn kind = 1 ..."), on top of the existing action labels/screen text; a future menu
  could offer one-click plate/gun buttons instead of the int property.
- Effects are placeholders (debug lines/logs only; no sounds/muzzle flash).
- Gun aiming is player-ray based (no crewed traverse/limits/seat; no mobility by design).
- `RoundType`/`GunId` are plain `[Property]` (not `[Sync]`) on `AceGun`: clients may display stale
  round text until refresh; firing is host-correct. Status text uses the tool's selected round.
- Spawn visuals are placeholders (cube plate; autocannon sample or cube gun), fixed collider for
  the gun model, no muzzle attachment/elevation.
- No sounds/effects beyond debug lines; no HUD panel.
- Remote-client play not tested (host/single-player probe path only); RPC ownership checks follow
  the stock ToolMode patterns (`CanTarget`-equivalent `AceToolkit.CanEdit` + `NetFlags.OwnerOnly`).
- Prefab/spawn-menu route deferred: ToolMode auto-registration is the reliable addon route;
  `.sent`/prefab spawn-menu entries can be added later if desired.

## task-21 addendum — ACE armor tool + menu shell (2026-12-15)

Delivered (Core scope only):

- `ace/core/tools/AceArmorActions.csx` — shared host helpers: `EnsureArmor` (adds `AceArmor` to a
  rigidbody/ACE-entity prop), `ApplyArmor` (material validated via `AceArmorMaterialDatabase`,
  ductility clamped, `RecalculateFromPhysics(force:true)`), `FormatStatus` readout,
  `NextMaterialId` cycle. Access via `AceToolkit.CanEdit`; Breen-safe typed out-arg call sites.
- `ace/core/tools/AceArmorTool.csx` — `AceArmorTool : ToolMode` (`ace_armor`, Building group):
  panel properties `MaterialId`/`Ductility`; LMB apply (host Rpc, adds armor to plain props),
  RMB read aimed armor into panel + log readout, R cycle material; throttled status logs;
  toolgun screen text. In-place edits are not engine-undoable (stock undo removes created
  objects), so no undo entry is made for edits (logged).
- Menu shell: `AceCombatTool` now implements `ICustomSettingsSheet` — quick-pick buttons
  (Armor plate, 100mmC AP, 37mmC AP, 12.7mmMG AP) that set `SpawnKind`/`GunId`/`RoundType`,
  above the stock property sheet. Spawn still LMB via `AceSpawner`.
- `ace/tests/AceArmorToolProbe.csx` — host probe (lane z=3500): plain prop -> ensure armor ->
  apply RHA (derived) -> switch Cer (re-derived, readout) -> deny no-caller apply/ensure ->
  reject unknown material -> cleanup. Expected: `[ACE] AceArmorToolProbe: PASS (ensure on plain
  prop, apply RHA/Cer, readback, access/unknown-material denial, cleanup)`.

Offline: stub compile of all Core scripts incl. toolmode/settings-sheet/probe — 0 errors.
Live (probe-run, clean ACE reopen, engine 26.12.15b, 21:32): **PASS** —
`[ACE] AceArmorToolProbe: PASS (ensure on plain prop, apply RHA/Cer, readback, access/unknown-material denial, cleanup)`,
with `applied/read — Cer duct=0.00 armour=0.9/0.9mm health=182.8/182.8` readback in the same run
(Cer re-derive from the 40 kg probe prop). Coexisting probes also passed (combat + contraption).
Transcript: `/tmp/probe-run-ace-20261215-213304.log`. The equip/menu-hold capture did not surface
the custom sheet in the panel dump/screenshot at the time (menu-hold timing/selector; no script
errors in transcript) — **later resolved**: rendered sheet screenshots are captured in the
2026-12-16 "UI parity pass 1" section below. Manual recipe:
Tools -> ACE Armor, aim at a prop, set material/ductility, LMB apply, RMB read back; in ACE Combat
tool panel use the quick-pick buttons, then LMB to place.

## task-24 addendum — points & legality readout (2026-12-15)

Delivered (Core scope only):

- `ace/core/points/AcePoints.csx` — runtime port of ACE's pure points model (constants from
  `ACE.PointsModel`: kGun 5.408, kArmor 0.259845, P50 548.5, Scale 0.65) plus contraption billing:
  per-part armor points (`EffectiveMm` with the points model's curated MATERIAL_EFF table +
  `ArmorProp` on `AceArmor.MaxArmourMm/MaxHealth`), gun firepower (`GunCost` with
  `ACE_GetGunConfiguredRps` semantics: round volume, class/gun rofmods, maxrof clamp, magazine
  sustained rate; priced round from Damage's converter + display MaxPen), and `AcePointsBreakdown`
  (armor/firepower/other/total, mass, over-limit flags vs `PointsLimit=10000` / `MaxWeight=200000`
  from `legality.json`). Best-of-linked-crates selection, racks, engines/crew/charges contribute 0
  until those components/links exist (documented deviations in the file header).
- Readout wired into both tools' throttled status logs: `AceArmorTool` (aimed armor) and
  `AceCombatTool` (aimed gun) append `AcePoints.Describe(...)` (total, armor/firepower split, mass,
  OVER LIMIT flags) for the aimed part's contraption. Display only; no enforcement.
- `ace/tests/AcePointsProbe.csx` — spawns plate+100mmC via `AceSpawner`, links with
  `AceContraptionLink`, refreshes graph, asserts total/armor/firepower > 0, lines sum to total,
  within limits, cleanup. Expected: `[ACE] AcePointsProbe: PASS (plate+gun contraption priced,
  breakdown sums, within limits, cleanup)`.

Offline evidence: `tools/golden-compare/points/run.sh` — **149 fixture cases compared, 200 checks,
0 failures** (19 skipped: IsBetterCandidate candidate-selection + rack/charge functions not ported
in this slice). Stub compile of all Core scripts incl. real damage files: 0 errors.
Live (probe-run, clean ACE reopen, engine 26.12.15b, 22:09): **PASS** —
`[ACE] AcePointsProbe: points 24.7 (armor 0.1 + firepower 24.6) mass 1440kg`, gun line 24.6 pts
(100mmC AP), armor line 0.1 pts (probe plate: 40 kg on a 2-inch collider derives ~0.2 mm armour,
hence the small armor term — ACE mass-based derivation as designed), then
`[ACE] AcePointsProbe: PASS (plate+gun contraption priced, breakdown sums, within limits, cleanup)`.
Transcript: `/tmp/probe-run-ace-20261215-220933.log` (slot taken cleanly from the Clipper run via
the flock; combat probes also passed in the same session).

## task-32 addendum — ACE menu full shell (2026-12-15)

GMod ACE menu mapping (`lua/acf/client/cl_acemenu_gui.lua`: Home tree with Guns-by-class,
Missiles, Ammo lists AP/HE/SPECS + Explosives, Mobility, settings categories) to this slice:

| GMod menu area | S&box shell (this slice) | Status |
|---|---|---|
| Guns folder by GunClass | ACE Combat tool sheet: one button per gun class (16) setting first gun of class; `Gun` property accepts any of 86 ids | Done (buttons verified by probe-run equip without script errors; visual pending user) |
| Ammo: AP/HE/Special lists + AmmoSelect blacklist | Round buttons AP/HE/APHE + `R` cycle; validation via `AceGunDatabase.CanUseAmmo` (derived from real ACE blacklists) | Done for converter rounds; HEAT/FS etc. await Damage converter rows |
| Ammo crates (`AmmoSelect` crate dims) | Spawn kind 2 = ammo crate (`CrateId` property, default AmmoMedium) via new `AceSpawner.SpawnAmmoCrateProp` (Damage `AceAmmoCrate.Configure` pre-snapshot) | Done |
| Armor props (armor tool) | ACE Armor tool (task-21) + plate spawn kind 0 | Done |
| Limits/points display | Sheet limits line (guns/armor/ammo used/limit from `AceSpawner` counts) + points readout in tool status logs (task-24) | Done (display only) |
| Missiles folder, Explosives entry, Mobility folder, settings categories (damage scaling/spalling/cookoff/legality/prop-protection) | — | Deferred (mobility post-UI-parity per standing orders; missiles/explosives with Damage runtime) |

Probe: `AceMenuProbe` (lane z=4500) spawns armor+gun+crate via the same helpers, links the gun to
the crate (`LinkedStore` resolves), draws 1 round from the crate, checks category counts, cleans up.
Expected: `[ACE] AceMenuProbe: PASS (menu helpers spawn armor/gun/crate, crate configured+linked+draws, category counts, cleanup)`.
UI capture honesty: equip/menu-hold captures repeatedly missed the sheet at the time
(selector/timing); **later resolved** — rendered captures and UI-click/scroll evidence are in
the 2026-12-16 "UI parity pass 1" section below.
Live (probe-run, clean ACE reopen, engine 26.12.15b, 02:09): **PASS** —
`[ACE] AceMenuProbe: limits before — guns 0/32 armor 0/100 ammo 0/100`,
`[ACE] AceMenuProbe: setup (armor + gun + configured crate linked)`,
`[ACE] AceMenuProbe: PASS (menu helpers spawn armor/gun/crate, crate configured+linked+draws, category counts, cleanup)`.
Transcript: `/tmp/probe-run-ace-20261216-020951.log` (equip/menu-hold ran rc=0 with no sheet
exceptions; screenshot capture again missed the sheet panel itself).

## task-35 addendum — server config + limits enforcement (2026-12-15)

GMod ACE uses convars (`acf_globals.lua`): `sbox_max_ace_gun`=32 (per-player),
`sbox_max_ace_rapidgun`=6, `sbox_max_ace_largegun`=4, `sbox_max_ace_smokelauncher`=40,
`sbox_max_ace_ammo`=100, `sbox_max_ace_misc`=100, `sbox_max_ace_rack`=24,
`sbox_max_ace_crewseat`=100, `sbox_max_ace_explosive`=20, `ace_mines_max`=50,
`ace_meshvalue`=1, `ace_restrictinfo`=1, legality toggles/thresholds, `ace_enable_dp`,
`ace_kepush/hepush/recoilpush`=1, `ace_healthmod/armormod`=1, `ace_ammomod`=2.6,
`ace_gunfire`=1, `ace_spalling`=1 (+multiplier), debris/wind/recoil settings.
S&box script addons cannot register convars (verified in dev-loop spike), so they map to
`AceServerConfig` (`ace/core/config/AceServerConfig.csx`, static-readonly instance, host-side):

| ACE convar(s) | S&box mechanism | Wired? |
|---|---|---|
| `sbox_max_ace_*` (per-player) | `AceSpawner.Config` category limits (gun32/ammo100/rack24/crewseat100/explosive20/misc100; armor100 chosen; probe8) × `AceServerConfig.PerPlayerMultiplier`, enforced per-owner in `AceSpawner.Spawn` | Yes |
| (no direct ACE equivalent) | Scene-global caps `Global*Limit` (0=unlimited), enforced before per-player | Yes |
| `ACE.PointsLimit` (10000) / max weight | `AceServerConfig.PointsBudget` + opt-in `EnforcePointsBudget` (post-spawn price check destroys over-budget spawns); flags in `AcePointsBreakdown` | Yes (opt-in; default display) |
| `ace_gunfire`, damage master | `GunFireEnabled`/`DamageEnabled` gates in `AceCombatActions.TryFire` | Yes |
| `ace_healthmod/armormod/ammomod`, `ace_spalling(+mult)`, `ace_kepush/hepush/recoilpush`, debris/wind/legacy-recoil | Recorded fields on `AceServerConfig` for parity | Not wired (need Damage-side hooks) |
| `ace_restrictinfo`, legality `ace_legal_*` | Recorded (`RestrictInfo`); legality checks themselves are a later slice | Not wired |
| rapid/large/smoke gun sub-limits | Not enforced (generic category spawner has no gun-class sub-counts yet) | Gap |

Probe: `AceConfigProbe` (lane z=5000) — limit 0 denial, limit-1 spawn, multiplier-0 denial,
per-player-full denial, global-cap denial, damage/gunfire toggle denial (ammo unconsumed),
points-budget denial (tiny budget destroys over-budget gun spawn), restore. Expected:
`[ACE] AceConfigProbe: PASS (limit 0/1, per-player multiplier, global cap, points budget, damage/gunfire toggles, restore)`.
No admin UI/convar surface exists (script limitation): host code sets `AceServerConfig.Current`
fields; users verify by spawning with a tightened limit via a probe/config snippet. Live (probe-run, clean ACE reopen, engine 26.12.15b, 02:30): **PASS** —
`[ACE] AceConfigProbe: PASS (limit 0/1, per-player multiplier, global cap, points budget, damage/gunfire toggles, restore)`.
Transcript: `/tmp/probe-run-ace-20261216-023041.log`. (First run exposed one probe bug only:
destroyed roots stay `IsValid` until next frame — probe now checks `IsDestroyed`.)

## UI parity pass 1 — ACE Menu vs ACE Armor Properties (2026-12-16)

User QA on the tool panel: armor settings had leaked onto the ACE Combat (spawn) tool while
the armor tool lacked thickness. Upstream `gmod_tool/stools/acearmorprop.lua` owns
material/thickness/ductility; `acemenu.lua` only spawns/link. Changes:

- **ACE Menu** (`AceCombatTool`, ClassName `ace_combat` unchanged, Title now `ACE Menu`):
  removed `MaterialId` / `Ductility` / `PlateThicknessMm` and the armor-plate spawn kind.
  `SpawnKind` is now `1=gun, 2=ammo crate` (default 1); LMB spawns gun/crate only. Armor
  plate spawning is removed — upstream flow is a stock prop + ACE Armor Properties.
- **ACE Armor Properties** (`AceArmorTool`, ClassName `ace_armor` unchanged, Title now
  `ACE Armor Properties`): properties `MaterialId`, `Thickness (mm)` (1..5000, default 1
  like upstream `acearmorprop_thickness`), `Ductility` as the upstream percent slider
  (-80..80). Custom sheet lists all 9 materials as pick buttons and shows the selected
  material's name/description/curve/mass scale/kinetic & chemical protection/year, followed
  by the stock property rows. LMB applies via the ACE thickness formula
  `mass = AreaCm2 * sqrt(1+D) * ThicknessMm * 0.00078 * Material.MassMod` then re-derives
  armor/health (stored MaxArmourMm equals the thickness value, since ACE_CalcArmor divides
  MassMod back out); RMB copies material/ductility/thickness into the panel; Reload now
  reports contraption info (parts, AcePoints breakdown, armor readout) instead of cycling
  material. HUD labels match upstream descriptions.
- `AceArmorActions` additions: `ApplyArmorWithThickness`, `ArmorMassKg`, `TryGetAreaCm2`,
  `PhysicalThicknessMm`; old `ApplyArmor` kept for existing callers.
- `AceArmorToolProbe` now drives the thickness path: 20mm RHA at ductility 0.2 → body mass
  override matches `ArmorMassKg` and MaxArmourMm=20; 30mm Ceramic → MaxArmourMm=30 with
  MassMod-scaled mass; access and unknown-material denials unchanged.
- **Info-label refresh fix (found by live UI-click testing):** `BuildSettingsSheet` built the
  selected-material description label once, so clicking a material button changed
  `MaterialId`/the `Armor material` row (via the stock sheet) but left the description
  stale. The pick handler now refreshes the label through `MaterialInfoText(...)`; verified
  by clicking Ceramic then RHA in one run (`material = Cer`, `material = RHA` in the
  transcript) with the final sheet showing RHA in both the description and the row
  (`docs/reports/logs/ui_ace_armor_ceramic_then_rha.log`,
  `docs/reports/screenshots/ui_ace_armor_ceramic_then_rha.png`).

Live evidence (probe-run, packages/ace, engine 26.12.15b):

- `AceArmorToolProbe` **PASS** 10:49 — `ensure on plain prop, thickness-material mass
  derivation RHA/Cer, readback, access/unknown-material denial, cleanup`
  (`/tmp/armor-ui-toolprobe2.log`); first run caught the wrong expectation (30mm Ceramic
  gives 30mm armor, not 36mm — MassMod cancels in ACE_CalcArmor), fixed in probe only.
- `AceCombatToolProbe` **PASS** 10:50 (`/tmp/armor-ui-combatprobe.log`) after the menu-tool
  refactor.
- `ui_panel_dump` (depth 28) with `ace_armor` equipped shows the sheet tree: title
  `ACE Armor Properties`, material buttons (RHA, Ceramic, …), selected-material info label,
  and fields `Armor material (RHA/CHA/Cer/Alum/ERA/DU/Rub/Texto/Ti)`, `Thickness (mm)`,
  `Ductility (-80..80)`; HUD hints show the three upstream actions. `ace_combat` HUD title
  is `ACE Menu`.

Resolved (2026-12-16 afternoon): rendered screenshots and real input are captured by the
editor augmenter (`tools/dev/editor-ctl` + `probe-run`; full reference in
`tools/dev/README.md`). Root causes of the earlier miss: `Input.SetAction` only survives
one input frame (it never holds a key or fires `Pressed`-driven tool actions), the action
name is `spawnmenu` (case-insensitive; display origin `Q`), `play_start` returns before the
local player spawns, and the default UI selector was `.toolstab` (class) instead of the
element name `toolstab`. The menu is now opened deterministically either by pinning
`SpawnMenuHost.TogglePin` (`--menu-hold`) or by injecting the real `Q` bind through
`Sandbox.Input.OnButton` (`--press spawnmenu@hold`); tool-sheet scrolling uses the panel's
native `TryScroll*` API (`.settings-body`, ACE Menu range 0→207 px; the armor sheet fits
without scrolling).

Live evidence with the new augmenter (2026-12-16, warm ACE editor; streamed transcripts
with milestone/timing/RESULT lines in `docs/reports/logs/`):

- `docs/reports/screenshots/ui_ace_armor_properties.png` — ACE Armor Properties sheet
  (RHA selected) rendered without a manual Q hold; `ui_ace_armor_properties.log`, 3.2 s
  run (`--ui-click text:RHA`, no `--wait` sleep).
- `docs/reports/screenshots/ui_ace_armor_ceramic_selected.png` — `--ui-click text:Ceramic`
  fired the material button's `onclick`; selected material switched to Ceramic and the
  info line/`Armor material` row updated; `ui_ace_armor_ceramic_selected.log`, 3.2 s run
  (transcript includes `AceArmorTool: material = Cer`; handler log collected after click).
- `docs/reports/screenshots/ui_ace_armor_ceramic_then_rha.png` — two clicks in one run
  (`text:Ceramic` then `text:RHA`); both console logs and the final RHA info+row are
  consistent (`ui_ace_armor_ceramic_then_rha.log`, 8.2 s including hotload settle).
- `docs/reports/screenshots/ui_ace_menu.png` and `ui_ace_menu_scrolled.png` — ACE Menu
  top and `--ui-scroll bottom` (offset y=207; `ui_ace_menu.log` 2.7 s and
  `ui_ace_menu_scrolled.log` 3.1 s, no `--wait` sleep — waited for menu open + panel
  layout).
- `docs/reports/screenshots/ui_ace_menu_via_q.png` — menu opened by the real `Q` bind
  (`--press spawnmenu@hold`, released after capture; 2.9 s run, `ui_ace_menu_via_q.log`).
  The armor sheet is active and shows Ceramic selected from the preceding run's live
  state; the point is that holding Q (no `--menu-hold` pin) opened the menu overlay.
- `--press reload` with the armor tool equipped ran the tool's registered Reload action
  (console: `AceArmorTool: aim at a prop first to get contraption information`), proving
  bind-driven tool input works, not just direct method calls (`press_reload.log`, 4.6 s).
- `AceArmorToolProbe` still **PASS** through `probe-run --scene scenes/testing_scene.scene
  --probe AceArmorToolProbe` (relaunch + cleanup, 56.1 s, `probe_armor_tool.log`).
- Regression `--until 'PASS setup gun'` through `probe-run --equip ace_armor`: 2.6 s, exit
  0. The marker is emitted during equip/setup; an earlier version swallowed it before the
  wait loop would see it (fixed in `probe-run`).

Known dev-augmenter limits (not tool bugs): no mouse-look/aim or UI text entry yet; see
`tools/dev/README.md` "Known gaps".

## Pass 2 — GMod ACE flow + stock S&box light redesign (2026-12-16)

The dark standalone armory was replaced with a stock-S&box-light tool sheet and
the ACE semantics were corrected end to end. Style rules, tokens and the
implementation checklist now live in [`docs/ace-ui-style.md`](../ace-ui-style.md)
(short operational copy: `docs/skills/ace-ui-style/SKILL.md`).

### UI changes (verified live)

- **ACE Menu sheet** (`AceArmorySheet.csx` + `ace_ui.scss`): fills the stock
  tool sheet; a collapsible tree on top (Guns → classes → guns; Missiles →
  `[AAM]`/`[SAM]`/`[UAR]` → missiles; Ammo → `Armor Piercing Rounds` /
  `High Explosive Rounds` → compact round codes `[AP]`, `[HE]`, `[HEAT-FS]`) and
  a separately scrolling detail pane below. Tree keeps its expansion state and
  reveals the selected row; no full-page tab switching, no home/category tiles,
  no hero headers.
- **Gun detail**: icon/title/meta (`id · cm · mass`), 2-line description,
  Calibre/Mass/Class/Year/(Magazine) and one note (`Link an ammo crate: R on the
  gun, then R on the crate.`). Round chips and loadout sliders are gone from the
  gun — guns spawn empty.
- **Missile detail**: same identity/stats plus a Rack block from the generated
  rack table and note that the rack spawns empty and Crate Config configures
  ammo/guidance/fuse. Mistral shows `Double Munition FIM-92 Rack (2x FIM-92)` /
  `2 missiles`; FIM-92 shows `Single Munition FIM-92 Rack (1x FIM-92)` / `1
  missile`.
- **Crate Config**: Length/Width/Height sliders (5–250 in, 0.5 step);
  `Configured weapon` inline select filtered to weapons allowed for the current
  round; `Guidance` and `Fuse` selects only for missile ammo; live stats
  (`Capacity`, `Muzzle velocity` for guns or `Filler mass` for missiles, `Max
  penetration`, `Base cost`); loadout sliders (propellant, projectile, HE
  filler). Changing any slider updates stats/readouts in place without
  rebuilding the pane. Loadout is clamped to the weapon's `MaxLengthCm` when
  switching weapons/rounds (`ClampLoadoutToWeapon`); the round converter still
  applies ACE propellant-mass and max-length limits.
- **Inline select** replaces native `DropDown`: script modules cannot reference
  `List<Sandbox.UI.Option>` (`requires unavailable type` at compile) and the
  native popup cannot scroll a 100-item weapon list. The inline `.ace-select`
  is a bordered button + max-height 150px scrollable option list inside the
  detail pane; it auto-scrolls to the selected option and selected rows use
  `$selected`.
- **ACE Armor Properties sheet** restyled to the same light stock-sheet language:
  thickness slider (nonlinear 0–100 → 1–5000mm, presets 10/25/50/100/200mm),
  ductility slider (-80..80%, presets), 3×3 material tile grid, compact material
  info. Sliders update readouts in place; material/preset clicks rebuild.
- **HUD** (`AceHud.csx` + `ace_hud.scss`): slim dark translucent aim card (title +
  state pill, sub line, big ammo + unit + optional round pill, three stats, heat
  bar for guns) and a single bottom-left tool strip that doubles as the link
  selection indicator. User feedback applied: pill text is centred
  (`min-width` 48px badges / 28px round pills + `text-align:center`); crate and
  rack cards no longer show a redundant round pill because the sub line and
  `Round`/`Warhead` stat already show the type; gun cards keep the round pill.
  Rack sub line no longer repeats `SAM · SAM`; crate sub is `HE · 100mmC ·
  40×20×20 in`.
- **Tool overlay labels** shortened so the stock tool header stays 1–2 lines:
  `Spawn gun` / `Spawn rack` / `Spawn crate`, `Fire / launch`, `Link / unlink
  (R)`; `Description` is two lines. Armor labels shortened likewise.
- **Procedural crate visual**: `BuildScalableCrateVisual` now scales a packaged
  crate model (`models/ammocrates/ammocrate_2x2x2.vmdl`, fallbacks
  `ammo_1x1x2`/`ammocrate_medium`) to the exact X:Y:Z size instead of showing a
  bare cube; fallback cube remains if no model loads. Rack visuals use the rack
  table model, then the missile model, then a cube (`BuildRackVisual`).
- **3D spinning model preview** in the detail pane (GMod ACE style) was asked
  about and explicitly deferred by the user: **not implemented**, recorded as
  the next visual-parity gap (S&box `ScenePanel` can host a `SceneWorld`).
- **Screenshots** (all under `docs/reports/screenshots/`):
  `ui_armory_guns.png`, `ui_armory_missiles.png` (Mistral 2x FIM-92 rack),
  `ui_armory_crate_config.png` + `ui_armory_crate_loadout.png` (100mmC AP,
  72×20×20 in, 30/60 cm → 50 rds, 461.2 m/s, 148.8 mm, 298.85 pts),
  `ui_armory_missile_crate.png` + `ui_armory_missile_loadout.png` (FIM-92 HE,
  40×20×20 in, Infrared/Contact → 196 rds, 0.83 kg filler, 73.66 pts),
  `ui_armory_weapon_select.png` (inline select open), `ui_armory_world.png`
  (gun, FIM-92 rack, scaled crate in world), `ui_hud_gun.png`,
  `ui_hud_crate.png`, `ui_hud_rack.png`, `ui_armor_sheet.png`.

### ACE correctness / linking changes

- **Ammo tree = rounds; Crate Config is the bottom config; crates are
  procedural.** `AceAmmoCrate` gained `LengthIn/WidthIn/HeightIn`,
  `PropLengthCm/ProjLengthCm/FillerVolume`, `GuidanceName/FuseName`,
  `LoadoutConfigured`, `Effective*` and mass; `AceSpawner.SpawnAmmoCrateScalable`
  spawns and configures crate geometry; `AceInfo.PreviewCrateScalable` computes
  capacity/round stats live. Capacity continues to follow ACE
  `AceAmmoCapacity.Compute` over the crate's inches and shell dimensions; old
  `AmmoCrateDef` rows remain only for legacy probes/creates.
- **Missiles menu spawns the rack only.** `AceMissileRack.Capacity` comes from
  the rack table (`DefaultRack`); the tool spawns `LoadedCount=0` and empty
  `WarheadRoundType`. No warhead/loaded-count selection at spawn. Missiles come
  only from a linked ammo crate (link or launch auto-draw up to capacity);
  `LoadFromLinkedStore` draws from the crate and adopts its round/loadout.
- **Round compatibility 1:1 with `ACE.AmmoBlacklist`.** The fixture/generator
  emits `AllowedRounds` per missile from the upstream `AmmoBlacklist` across
  runtime rounds; `AceInfo.IsMissileRoundAllowed` / `IsWeaponRoundAllowed`
  enforce it in crate config, weapon filter, spawning, link/load/launch and the
  tool RPCs. E.g. SPG-9 ASR allows HE/HEAT/HESH but refuses HEATFS/APFSDS/
  THEATFS; AAM classes refuse HEAT; 5V55 allows AP/APHE/HP/HE exactly as
  upstream's blacklist says. (User note: "good catch ... 1:1 ammo type
  permission wise.")
- **Link/unlink player flow.** `AceAmmoLink` (host-gated) links one crate to one
  gun/rack with ACE checks: edit access, not Refill, configured weapon match
  (strict when `LoadoutConfigured`), runtime round allowed for the weapon, link
  range `512in * max(caliber/10,1)^1.2`; rollback restores the previous link on
  failure for both guns and racks. Guns set their round and auto-load from the
  crate and adopt its propellant/projectile/filler loadout (`AceGun.ValidateLink`
  / `AceGun` fields); racks set `LinkedStore`, load up to `Capacity`, adopt
  round/loadout; `Unlink` clears links. In the ACE Menu tool, R selects an
  entity (aimed gun/rack/crate) and R on the other links; holding E while
  pressing R unlinks. E now reloads only linked guns/racks; unlinked guns deny
  with a pointer to the R link flow. While a link source is selected, E is
  treated as the unlink modifier rather than a reload.
- **Rack whitelist/default rack.** `TryLaunch` previously rejected 5V55's
  menu-spawned default rack (`1xRK` is absent from its upstream `racks`
  whitelist `1xVLS/4xVLS`). `RackAcceptsMissile` now accepts the missile's
  `DefaultRack`, enforces the upstream whitelist for other rack ids at
  `ValidateLink`/`TryLaunch`, and refuses empty `RackIds` for non-default racks.
  Upstream data is left unchanged.
- **Rack launch/load adoption + guidance/fuse.** Launching from a
  `LoadoutConfigured` crate adopts round, propellant/projectile/filler,
  guidance and fuse: `Dumb` leaves no `AceGuidance`; `Infrared` (and
  `TopAttackIR`, currently unused by data) attaches `AceGuidance` with
  `SeekerType="Infrared"`; unsupported guidance names warn and launch unguided.
  Fuse maps Contact/Timed/Radio/Optical; unsupported names (Overshoot/Altitude)
  warn and fall back to Contact. Legacy non-`LoadoutConfigured` racks keep the
  old manual `LoadedCount` path (no auto-draw) for existing probes.
- **Timed reload/unlink race fixed.** A reload started while linked captures the
  store; at completion `AceGun` now re-resolves `LinkedStore` and re-validates
  the link, so unlinking/relinking during a 7.35 s reload cannot transfer rounds
  from the detached crate. Verified live: unlink during reload → `reload did not
  complete: ammo link changed during reload`, gun ammo stayed 0.
- **Tool RPC gates.** `AceCombatTool.LaunchRack` now checks edit access and
  `AceServerConfig.GunFireEnabled`/`DamageEnabled` like gun fire and the
  Wirebox rack adapter. The 16-argument `Spawn` RPC was exercised live for gun,
  crate and rack (spawn logs show `tankgun_100mm.vmdl`, `ammocrate_2x2x2.vmdl`
  and `fim_92_1xrk.vmdl`; crate/rack/gun spawned with expected categories).
- `AceInfo.PreviewRound` now marks disallowed gun rounds non-fireable;
  `SpawnAmmoCrateScalable` gun branch requires `IsRuntimeRound`; rack
  `ValidateLink` checks both `IsRuntimeRound` and `IsMissileRoundAllowed`.

### Evidence

- **`AceLinkingProbe` PASS — 204 check lines, final summary PASS** (2026-12-16
  17:03, cold relaunch, warm editor left at pid 218546; command:
  `tools/dev/probe-run packages/ace --probe AceLinkingProbe --until
  'AceLinkingProbe\] (PASS \(|FAIL \()' --timeout 300`). Transcript:
  [`docs/reports/logs/ace_linking_probe.log`](logs/ace_linking_probe.log)
  (`RESULT OK`, 70.2 s, 0 script diagnostics). Covers data/blacklist/rack
  tables, gun empty→link→adopt loadout→fire→auto-load→unlink→deny, wrong
  weapon/round/Refill/out-of-range rollback, rack empty spawn/capacity/default
  rack/link/load/refusals, 5V55 Dumb/Contact launch, FIM-92 Infrared seeker
  attach + unsupported guidance/fuse fallback, SRAAM capacity-2 double launch,
  legacy rack path, and cleanup. First run caught the gun rollback bug and the
  5V55 default-rack mismatch; both fixed. Static review also caught the rack
  rollback gap and timed-reload race; both fixed and live-checked.
  Probe file: `packages/ace/Assets/tests/AceLinkingProbe.csx`.
- **Offline suites green after the changes**:
  `tests/damage/run.sh` → `TOTAL checks=65988 failures=0`;
  `tools/golden-compare/guns/run.sh` → 86 guns/16 classes, 5168 checks, 0
  failures; `tools/golden-compare/points/run.sh` → 149 cases, 200 checks, 0
  failures; `lua-extract/verify.py` PASS; `asset-pipeline/selftest.py
  --ace-root ../ArmoredCombatExtended` SELFTEST OK.
- **Live UI/tool RPC checks (warm editor, ad hoc `editor-ctl run`)**:
  custom select → weapon/guidance/fuse changes logged `AceArmory: crate weapon =
  '100mmC' ...`, `missile ammo guidance = Infrared`; sliders set via the same
  `SliderControl.OnValueChanged` path → capacity/muzzle/pen/cost updated live
  (e.g. 100mmC HE 40×20×20 30/60 500 cm³ → `25 rds, 482 m/s, 93.85 pts`; FIM-92
  HE 40×20×20 10/20 500 cm³ → `196 rds, 0.83 kg filler, 73.66 pts`); tool RPC
  `Spawn(16)` produced gun/crate/rack; `RequestLink` gun↔crate adopted
  `30/60/500`, started the 7.35 s timed reload; unlink during that reload
  blocked the transfer; rack↔FIM-92 crate linked and loaded `1/1`, and an
  out-of-range re-link preserved the previous rack link.
- **UI captures** listed above; HUD aim cards were captured with a full
  1600×900 `editor-ctl shot` after aiming the player at spawned objects.

### Known gaps after pass 2

1. **3D model preview** in gun/missile detail is not implemented (user deferred
   2026-12-16). Next visual-parity item.
2. Guidance runtime supports Dumb/Infrared only; other ACE guidance names are
   listed from data but warn/launch unguided. Fuse runtime supports
   Contact/Timed/Radio/Optical; Overshoot/Altitude fall back to Contact with a
   warning. `TopAttackIR` is accepted by the mapper but no data uses it.
   `AceGuidance.SeekerType` is always `Infrared` at attach time.
3. Rack mountpoints, multi-launch sequencing, dual-link (gun + rack to one
   crate) and reload timers for racks are not ported; capacity is modelled as
   `LoadedCount`/`Capacity` and launch fires one missile per call.
4. Adopted rack/gun values are host-side properties; client HUD sync for those
   adopted fields has not been verified in a two-client run (the earlier
   two-client wire sync covered gun ammo/charge).
5. Caller-supplied `GunId` in `AceCombatTool.Spawn(16)` RPC: verified live for
   host/owner spawns; untrusted client argument hardening is not separately
   tested.
6. Loadout sliders show raw propellant/projectile lengths; the converter clamps
   them to the weapon's max length/propellant mass, and `ClampLoadoutToWeapon`
   only clamps on weapon/round changes. Sliders are not dynamically coupled
   while dragging (ACE couples them live). The preview/stats use the clamped
   effective values.
7. The ACE Menu tree still omits upstream sections (Explosives, Mobility,
   Sensors, Tools, Crew, Extras, Options) and the Special Purpose rounds group
   (`FL` is intentionally hidden because the runtime rejects FL firing); legacy
   fixed crate definitions remain for older probes/creates.
8. The native `DropDown` is avoided due to script-runtime limits; the inline
   select is the supported control. Toolgun screen text is narrow stock art and
   can clip; short strings are used.
9. Crate visuals use a packaged crate model scaled to X:Y:Z; no bespoke
   procedural `rcube` art/decal system yet.

## Pass 3 — live UI / reload / wire feedback round (2026-12-16)

User feedback round on the Pass 2 menu, HUD, loadout and spawn flow, plus the
follow-up reload question. Every item was exercised live on the warm ACE editor
(`packages/ace`, S&box `26.12.15b`), and a targeted reload/wire probe was added.

This section **supersedes Pass 2's R-key link flow and fixed 3-slider loadout**
where they differ: the tool now links with RMB, E is only the unlink modifier,
R clears an in-progress selection, and the tool no longer fires or reloads
weapons (Wirebox drives guns/crates/racks).

### UI, flow and tool changes

- **Tree sorted by calibre, with category → calibre filtering.** Guns are
  grouped by class and ordered calibre-ascending (`Machinegun` … `Rocket
  Launcher`); the Crate Config replacement for the old flat `Configured weapon`
  select is two inline selects: **Category** (categories that can fire the
  selected round, calibre-ascending) → **Caliber** (options in that category,
  labelled e.g. `100 mm · Drum Autoloader` / `100 mm · Breech Autoloader`).
  Selecting a category/calibre clamps the current loadout, keeps the detail
  pane's scroll offset, and logs the resulting weapon/category
  (`AceArmory: crate category = 'AL' -> weapon '50mmBAL' (50 mm) round=HE`,
  `AceArmory: crate weapon = '100mmAL' (AL 100 mm) round=HE`).
- **Slow tree scroll.** The tree pane is an `AceSlowScrollPanel`
  (`WheelScale = 0.4`): measured wheel deltas were exactly 0.400× the unscaled
  panel (e.g. wheel 0.5 → 30.557 px vs 76.394 px); a raw full notch (~153 px,
  previously clamped to a full page) becomes ~61 px.
- **1:1 per-round loadout sliders.** Crate Config rebuilds the slider set from
  `AceLoadoutRules.ForRound(round)`: APFSDS has propellant/projectile; HE adds
  HE filler; THEAT adds second cone angle, HE allocation and filler; APHE adds
  fuse delay; etc. Ranges are the converter's live effective limits and update
  when another slider changes (e.g. APFSDS prop 0.01–48 cm / proj 15–49 cm;
  setting props 48 clamps proj max to 45; setting proj 40 raises prop max back
  to 53; HE filler max follows projectile length: 0–1870.49 at 0 cm, clamped to
  1178.22 after setting filler 1800 then proj 20; THEAT exposes 6 sliders with
  cone/slot limits and 50/50 allocation). Impossible rounds are prevented by
  clamping both the values and the ranges; a round-length summary line and a
  per-slider effect line (propellant/projectile mass) sit above the sliders.
- **Hover HUD dwell + fade.** The aim card stays hidden for the first **200 ms**
  of a new hover target, then fades/translates in over 220 ms. Original Pass 3
  shipped 2 s, was tuned to 1 s, then 400 ms, then 200 ms on user request
  (2026-12-16; see the follow-up sections at the end). The 400 ms live samples
  were: target acquired at `0.000–0.011 s`; `visible=False` at ages `0.100,
  0.211, 0.367, 0.411, 0.433 s`; first visible sample at `0.445–0.456 s`
  (HUD polls every 50 ms). Re-measure at 200 ms after the next cold restart.
  Scrolling on/off a target restarts the dwell.
- **Direct-feed vs magazine HUD, unlinked state.** Direct-feed guns (no ACE
  `magsize`, e.g. `100mmC`, `20mmMG`) show one big total (`ready + linked
  crate`) left-aligned with the same `rounds` unit as crate cards, and the
  round pill far right; magazine guns (`100mmAL`, HMGs, SAs) show
  `magazine / crate reserve` (`12 / 156`). An unlinked gun hides the round pill
  and its sub line says `· unlinked` (the tool still keeps a safe internal
  default round until a crate is linked); a linked gun shows the adopted round
  pill. The `Reload` stat is per-round for cannons (`100mmC`: `Reload 7.35 s`)
  and labelled `Mag reload` with the total for autoloaders (`100mmAL`:
  `Mag reload 37.2 s`, RPM 27.3), matching the `RELOADING 37.2s` countdown.
- **Tool no longer fires or reloads; wire does.** `AceCombatTool` spawns props
  and wires link/unlink only: left-click spawns; RMB on a gun/rack or crate
  selects it and RMB on the other side links; holding E while RMB unlinks; R
  clears the selection. Gun/rack/crate props carry `WireAceGun`,
  `WireMissileRack` and `WireAceAmmoCrate` (+ `WireNode`). The aim/pick traces
  still work on the live props.
- **Gravity + spawn clearance for live props.** Tool-spawned guns, crates and
  racks get `Rigidbody` motion + gravity enabled with ACE/derived mass, and
  `SeparateFromPlayer` shifts a new prop horizontally to a collider-sized
  clearance (≥ radius + 58 in, min 64 in; observed `spawn shifted to 86in from
  player`). Props fall and rest instead of floating; spawning at the player's
  feet no longer pushes them.
- **84mmAT4 no longer a cube.** Upstream `models/weapons/w_rocket_launcher.mdl`
  is absent even in ACE; `AceVisuals.ModelFallbacks` maps it to the packaged
  `models/launcher/rw61.vmdl` rocket-launcher tube. Live spawn shows
  `SkinnedModelRenderer asset='models/launcher/rw61.vmdl' bones=2 anims=1` (not
  a cube) and the HUD/overlay shows the launcher model in
  `ui_84mmAT4_rw61_fallback.png`.

### Reload semantics (100 mm autoloader question)

User question: *"why does a 100mm take so long to reload? Autoloaded too?"*
Two things were true:

1. **ACE data intentionally gives the drum autoloader a 35 s empty-magazine
   swap.** `100mmAL` (`100mm Drum Autoloader`) has `magsize=12`, `magreload=35`,
   `rofmod=0.7`; upstream `LoadAmmo(self.MagReload, false)` adds that 35 s on the
   last shot of a magazine (and on `ReloadMag` after a partial magazine).
   `100mmC` is direct-feed (no mag/reload fields), so its reload is the per-shot
   base only. The gun's tooltip/description literally promises rapid fire then a
   long reload.
2. **Our first-load path was wrong:** `TryReload` added `MagReloadSeconds`
   whenever `AmmoCount <= 0`, so linking an empty gun paid the swap (37.2 s)
   before the first shot. Fixed: a fresh load from empty (link, unload, crate
   ran dry) pays only the base reload; the `MagReload` swap is charged after the
   magazine has been fired, either automatically on the last shot (when a linked
   crate can supply the swap) or on a manual reload after ≥1 shot. `AceGun`
   tracks `MagazineSpent`; unloading resets it; a finished reload resets it.
   With no crate supply at the last shot, the next load is fresh (base only),
   matching upstream's empty-gun `LoadAmmo(false, true)`.

Live proof on the real 100mmAL tool gun (2.2 s base + 35 s mag):

| Event | Observed |
|---|---|
| Link empty 100mmAL from empty crate | `reload started (2.2s)`; ready `12/12`, crate `156/168` after 2.2 s (was 37.2 s before fix) |
| Fire all 12 rounds | auto `reload started (37.2s, incl. magazine swap 35s)`; HUD `0 / 156`, `RELOADING 37.2s`; ready `12/12`, crate `144/168` |
| Wire `Unload` (12 ready) | ammo 0, crate 156/168, `MagazineSpent` false |
| Wire `Reload` after unload | `reload started (2.2s)` (fresh load) |
| Wire `Fire` once, then `Reload` | `reload started (37.2s, incl. magazine swap 35s)` |
| 100mmC direct-feed linked HE | `Reload 7.35 s`; HUD `100 rounds` total + `HE` pill |

A faster version of the same rules is covered by `AceWireCrateProbe` with
`ReloadSeconds=0.1`, `MagReloadSeconds=0.2` (`0.1 s` fresh vs `0.3 s` swap), so
the regression test runs in seconds; the full 2.2 s/37.2 s behaviour is in the
live evidence above.

### Wirebox ports / gating (Pass 3)

- **`WireAceGun`** now defines `Fire`, `Reload`, `Unload` inputs (number,
  rising-edge) and outputs `Ready`, `AmmoCount` (ready + linked crate total),
  `ShotsLeft` (ready), `FireRate` (RPM), `MuzzleWeight` (g), `MuzzleVelocity`
  (m/s), `Heat` (°C), `OverHeat` (0/1), `GunId`, `Entity`. Live-checked on the
  real 100mmAL tool gun and in `AceWireGunProbe` (fire, unload, reload, outputs,
  server-config denial, AD3 capture/paste). `AmmoCount`/`ShotsLeft`/`Heat`/
  `OverHeat`/`MuzzleWeight`/`MuzzleVelocity` all track their live values.
- **`WireAceAmmoCrate`** defines `Active` input and `Munitions`, `Capacity`,
  `RoundType`, `WeaponId`, `Entity` outputs. `Active=0` sets
  `AceAmmoCrate.SupplyActive=false`: empty-gun fire and reload are refused with
  `linked ammo crate is inactive` (ready rounds already in the gun may still
  fire); `Active=1` restores supply. Verified in `AceWireCrateProbe` and live.
- **`WireMissileRack`** remains the existing 2 in/3 out adapter; rack loadout
  plumbing gained `ConeAngle2Deg`/`HEAllocation` (a leftover
  `WarheadConeAngle2Deg`/`WarheadHEAllocation` reference was fixed to the real
  fields; this was the exception caught by `AceVisualsProbe`).
- Tool-spawned props show their wire overlays in game; the 84mmAT4 screenshot
  shows the full new gun port list and live `FireRate 23.8449`,
  `MuzzleWeight 16659.466`, `MuzzleVelocity 210.0454` etc.

### Evidence

- **Probe runs (probe-run, relaunch + cold script load, all `RESULT OK` exit 0):**
  - `AceWireCrateProbe` — PASS, 60.0 s; transcript
    [`logs/ace_wire_crate_probe.log`](logs/ace_wire_crate_probe.log). Covers
    crate Active gating (empty-gun fire + reload refusal), crate/gun wire
    outputs, fresh-load vs magazine-swap timing, last-shot auto reload and
    crate draw, and unload/reload.
  - `AceWireGunProbe` — PASS, 56.2 s; transcript
    [`logs/ace_wire_gun_probe.log`](logs/ace_wire_gun_probe.log). Updated for
    `Unload`, new outputs and all ports; still covers button-driven fire,
    server config denial and AD3 dupe capture/paste re-fire.
  - `AceVisualsProbe` — PASS, 49.7 s; transcript
    [`logs/ace_visuals_probe.log`](logs/ace_visuals_probe.log). Updated for the
    rw61 84mmAT4 fallback and the disabled-component check
    (`Scene.GetAllComponents<T>()` skips disabled components, so the probe now
    inspects the spawned `TemporaryEffect`'s children); also validated the
    `ConeAngle2Deg`/`HEAllocation` rack fix via SPG-9 launch.
  - `AceLinkingProbe` — PASS (204 check lines), 58.5 s; transcript
    [`logs/ace_linking_probe.log`](logs/ace_linking_probe.log). All Pass 2
    linking/rack/fuse/guidance/refusal/legacy paths still pass after the reload
    and wire changes.
  - `AceAmmoProbe` — PASS, 54.1 s; transcript
    [`logs/ace_ammo_probe.log`](logs/ace_ammo_probe.log). Direct-feed linked
    auto-load/reload compatibility retained.
- **Offline suites green** (`logs/offline_suites_pass3.log`): damage golden
  `65,988 checks / 0 failures`; guns golden `86 guns, 16 classes, 5,168 checks /
  0 failures`; points golden `149 cases, 200 checks / 0 failures`; Lua fixture
  verify PASS; asset pipeline self-test SELFTEST OK.
- **Manual live checks on the warm editor:**
  - Reload timing/state before/after: [`logs/reload_manual_100mmAL.log`](logs/reload_manual_100mmAL.log).
  - Slow scroll, tree order, category/calibre switches, HUD text states:
    [`logs/ui_pass3_observations.log`](logs/ui_pass3_observations.log).
  - Screenshots added: `ui_armory_pass3_tree.png` (sorted tree + 84mm detail),
    `ui_armory_pass3_crate_100mmAL_HE.png` (Category Autoloader → 100 mm · Drum
    Autoloader, scroll preserved, clamped loadout),
    `ui_hud_100mmAL_ready.png` (`12 / 156`, `Mag reload 37.2 s`),
    `ui_hud_100mmAL_reloading.png` (`0 / 156`, `RELOADING 37.2s`),
    `ui_hud_100mmC_unlinked.png` (`0 rounds`, no pill, `unlinked`),
    `ui_hud_100mmC_linked.png` (`100 rounds` direct feed + `HE` pill),
    `ui_84mmAT4_rw61_fallback.png` (rw61 fallback + wire overlay).
  - `ui_armory_pass3_tree.png` was taken with the spawn menu open and HUD
    visible; the aim card remains rendered under the menu.

### Known gaps after pass 3

1. **3D spinning model preview** in gun/missile details is still deferred (user
   decision); the detail pane stays calm without it.
2. **Two-client verification** of the new HUD states (direct-feed vs magazine,
   `Mag reload`, unlinked pill) and `WireAceAmmoCrate`/rack `Active` sync has
   not been run; the earlier two-client PASS covered gun ammo/charge.
3. **Wirebox port gaps:** `WireAceGun` still lacks `FuseTime`/`ROFLimit`/other
   upstream inputs; rack ports and Pips coverage remain partial. `WireAceGun`
   `Fire` is level-held (rise fires once, holding repeats at the gun's cadence,
   `0` stops; zero-interval probe guns stay single-shot). `WireAceGun`
   Pips `[Property, Sync, SignalOutput]` still yields the pre-existing
   standalone `SB2000` warnings on cold editor start (ignored baseline; optional
   modules later attach).
4. **Tool action hotload caveat:** editing `.csx` while play is running can drop
   tool-action callbacks registered in `OnStart` ("Dropping a callback that
   can't call the new code"), leaving click/RMB input inert until play is
   restarted. Cold-start play after script changes you need to trust; do not
   judge UI input from a hotloaded session that logged those drops.
5. **`Active` meaning:** the crate's `Active=0` gates drawing/supplying; ready
   rounds already chambered in a gun can still fire (upstream supply semantics),
   and an operation started before the input changes may finish with its
   captured store. This is intentional but should be reflected in any future
   rack/crew UI copy.
6. **HUD totals / direct-feed feed:** for direct-feed guns the displayed total
   is `ready + linked crate`; the tool spawns an empty 1-round chamber and a
   linked crate feeds it. After each shot a timed direct-feed gun now starts its
   base reload immediately and auto-draws the next round from the linked crate
   (upstream `LoadAmmo(false, false)` semantics), so no Reload wire is needed
   once linked; instant/probe guns still lazy-load on the next `TryFire`.
   Magazine guns show `ready / crate` and fill only on reload completion,
   matching the reload countdown.
7. **84mmAT4 fallback** is a stand-in launcher tube (`rw61.vmdl`), not an AT4
   model; upstream's `models/weapons/w_rocket_launcher.mdl` is absent in ACE.
8. Legacy 3-slider loadout probe scripts (`test_sliders`, etc.) and old
   Pass 2 descriptions in this report predate the 1:1 per-round sliders and
   category/calibre selects; treat the Pass 3 section and
   `docs/ace-ui-style.md` as the current contract.

## Pass 3 follow-up — hover 400 ms, link feedback, MG feed, Wire HUD, scene restore (2026-12-16)

Second live feedback round after Pass 3. Evidence transcript:
`docs/reports/logs/ui_pass3_followup.log`; large-ammo screenshot:
`docs/reports/screenshots/ui_hud_large_ammo.png`. All checks ran live on the
warm editor (PID 325511, host play, clean `testing_scene`); runtime test props
were destroyed and no scene save was made.

### Scene pollution incident + fix (root cause of the "broken game")

An earlier cleanup had saved `testing_scene.scene` **while play mode was
running**, baking two copies of `player.prefab` (with default weapons, all
tool-mode components, HUD/SpawnMenu/Camera/PlayerInfo trees) into the saved
scene — +11,682 lines. After the next editor restart the game loaded those two
players and spawned a third: 3 local Players (two `PlayerData=null`), 3 HUDs /
SpawnMenus / Cameras / Inventories, one player at `health=-4.8`, overlapping
first-person viewmodels, unclickable spawn menu and `GameManager.OnDeath`
NREs. Restored `testing_scene.scene` from HEAD (147 lines, roots: `Map`,
`AceContraptionSelfTest`, `ACECombatProbe`); verified clean play: 1 player
(`health=100`, `data=ok`), 1 HUD/SpawnMenu/Camera/Vitals. Also removed the two
case-colliding placeholder materials (`Models_ammo_valvewheel001_skin2.vmat`,
`models_missiles_EYEGLASS.vmat`) that produced the editor's "2 assets failed"
compile popup. **Do not save a scene while play is active.**

### HUD changes

- **400 ms hover dwell** (`AimHoverDelaySeconds = 0.4`). Live: target set at
  `0.000–0.011 s`; hidden through `0.433 s`; first visible at `0.445–0.456 s`
  (50 ms HUD tick + 20 ms probes); card fades in over 220 ms as before.
- **Active-tool strip gating.** `AceHud.UpdateToolStrip` now reads
  `PlayerInventory.ActiveWeapon as Toolgun -> GetCurrentMode()` instead of
  `Player.FindLocalToolMode<T>()` (which returns disabled ACE tool-mode
  components on a holstered toolgun). Verified: physgun active ->
  `stripHidden=True sig='none'`; ACE Menu active -> strip visible with
  `ACE Menu|Crate Config · AP · 7.62mmMG`.
- **Large ammo counts fit.** `.aim-ammo-value` steps down `22 -> 18 -> 15 -> 13
  px` (`.compact/.condensed/.tiny`, chosen from text length) and both value and
  unit are `white-space: nowrap`; the unit no longer wraps vertically. Live at
  `123820 / 123823 rounds`: value `.condensed` rect `77x11`, unit rect `20x8`,
  no pill (crate card), card `136x85`; screenshot `ui_hud_large_ammo.png`.
- **Wirebox tip HUD suppressed.** Wirebox's `WireHud` shows port tips whenever
  any wire node is aimed at (it creates a `wire_hud` ScreenPanel). `AceHud`
  now hides that panel (`Display=None`) whenever the active weapon is not a
  Toolgun or the active mode is `AceCombatTool`/`AceArmorTool`; it remains
  visible for Wirebox's wiring/device tools (and other non-ACE tool modes).
  Verified `wireHudCount=1 display=None` while aiming at an MG with ACE Menu
  active; no Wirebox types are referenced.

### Linking feedback

`AceCombatTool` now outlines the selected link source (`HighlightStyle.Selected`)
and the currently aimed candidate (`HighlightStyle.Hovered`) until the link
completes or is cleared (`ObjectHighlight` static calls — extension-method
syntax is unavailable to Breen scripts), and calls `ShootEffects` on RMB
select/link/unlink/clear so the toolgun beams/sounds instead of being silent.
Live with real RMB presses: after selecting the crate `srcOutline=enabled
targets=1`, aiming at the gun `tgtOutline=enabled targets=1`; after RMB on the
gun `source=null`, both outlines disabled, `gunLinked=True`, log
`linked ammo crate/weapon` + `reloaded 1 rounds from linked crate (1/1 ready)`.

### 7.62 mm MG "acting like a cannon" (one-shot + hard reload) fix

Two causes, both fixed:

1. **Invalid gun loadout.** The tool spawns reused the Crate Config slider
   lengths (`52.8 / 40.2 cm` stale from a 100 mm config) for a 7.62 mm MG whose
   `maxlength` is 13 cm. ACE's coupled clamp collapsed propellant and
   projectile to `0.01 / 1.143 cm`, giving 61 m/s, 85.026 rps (5,101 RPM) and a
   0.012 s interval. `AceAmmoLoadout.ClampLengths` now scales `prop+proj` to the
   weapon max on gun spawn, crate spawn and linked-crate adoption. Live
   tool-spawned MG: `prop=7.381 proj=5.619 sum=13` (max 13), feel
   `rps=19.874 interval=0.05s reload=0.05s`, linked fire `muzzleVel=747.4 m/s`.
2. **No auto-feed for direct-feed guns.** `AceGun`'s post-shot auto-reload
   only handled magazine guns; a direct-feed chamber (MG/cannon, ready=1) went
   empty and needed a Reload input/refill. It now auto-starts the base reload
   and pulls the next round from the linked crate after every shot (magazine
   guns keep the MagReload swap; unlinked timed guns stay empty; instant probe
   guns still lazy-load on next `TryFire`). Live linked 7.62 mm MG, firing via
   `TryFireFrom` with **no Reload input**: both shots fired, each time log
   `chamber empty; auto-reload from linked crate started` then `reloaded 1
   rounds from linked crate (1/1 ready)`, crate decremented once per shot
   (`123822 -> 123821 -> 123820`), ready chamber back to 1 after each shot.
   Reload wiring is therefore optional once linked; it remains useful for
   manual/unlinked reloads and magazine guns.

### Held-`Fire` continuous auto-fire

User report: constant `Fire=1` fired an automatic gun only once; repeated rising
edges were needed. Upstream `acf_gun` sets `Firing = true` while `Fire > 0` and
`Think` repeats while `NextFire` elapsed. `WireAceGun` now stores `_fireHeld`
from `WireOnInput`, still fires immediately on the rising edge, and its
`WireOnTick` calls `TryHeldFire()` before pushing state. `TryHeldFire` enforces
host/ownership/config/`CanFire` gates and returns early when
`FireIntervalSeconds <= 0`, so zero-interval probe guns stay single-shot.

Live on a cold-restarted play, tool-spawned 7.62 mm MG + linked crate, driving
the Wire `Fire` port high for 650 ms: **12 shots fired** (1 rising edge + 11
held ticks at the 0.05 s interval/auto-reload cadence), crate went
`123822 -> 123811` during the hold and finished at `123810` with 1 round ready
after the last auto-reload (12 rounds removed for 12 shots). After setting
`Fire=0`, shot count stayed at 12 through +120 ms and +570 ms. Console showed
12 `fired AP` / `chamber empty; auto-reload...` / `reloaded 1 rounds...`
cycles and heat `79.8C -> 160.7C`, no errors. A zero-interval hold check
(`FireIntervalSeconds=0`, 360 ms hold) produced exactly **1 shot** and no
late shots. Evidence in `docs/reports/logs/ui_pass3_followup.log`.

## Pass 4 follow-up — tool removal, 200 ms HUD, link toast, armory scroll (2026-12-16)

Live feedback round after the Pass 3 follow-up. The editor (PID 325511) stayed in
the user's play session; no scene was saved. Diagnostic check scoped to the
current console window (`editor-ctl check --since 7789 --ignore
'compat/wirebox|acewire'`): **OK, 0 code errors, 0 script diagnostics**.

### Stock tools can remove ACE entities

Stock `RemoverTool.CanDestroy` only deletes objects tagged `removable` (or
`debris`). ACE-spawned roots only carried the `ace` tag, so Remover (and any
tool following the same convention) ignored guns, ammo crates and racks.
`AceTags.Removable` / `AceTags.MarkRemovable` now exist and `AceSpawner.Spawn`
tags every ACE root `removable` before the first network snapshot. Live probe
(22:11:58, bare root through `AceSpawner.Spawn`):
`spawn success=True removable=True ace=True`. Props spawned before this change
must be respawned to become removable.

### HUD hover dwell 400 -> 200 ms

`AimHoverDelaySeconds` is now `0.2` (the ACE Armor Properties tool's 50 ms path is
unchanged). The 220 ms fade and the dwell reset when the target changes are
unchanged. Not re-measured live yet; the 400 ms samples are in the Pass 3
follow-up section above.

### Link/unlink toast

After a successful `AceAmmoLink.Link`/`Unlink`, `AceCombatTool` sends the caller a
stock S&box notice (`Notices.SendNotice`; icon `link` in green for link, `link_off`
in white for unlink) instead of only logging. The notice type is present in the
running HUD (`TypeLibrary.GetType("Sandbox.UI.Notices")` resolves to `Notices`).
The link path still needs a live click check.

### ACE Menu tree stops jumping on selection

Selecting a gun/missile/round rebuilt the tree with `reveal=true`, which scrolled
the just-clicked (already visible) row to the top and felt like being thrown to
the bottom. Click-driven selections now rebuild without reveal and restore the
tree's previous scroll offset after the rebuild; only the initial `Bind` reveals
the current selection. The detail pane still resets to the top for a new item.

### Breen VM outline calls

`ObjectHighlight.Show`/`Hide` are extension methods and cannot be bound by the
Breen script VM (`Call 'Show'/'Hide' is unavailable on HighlightOutline`). The
link outlines now set `HighlightOutline.Color` / `ObscuredColor` / `Width` /
`Targets` / `Enabled` directly. Live probe on a bare outlined root:
`outline ok targets=0 enabled=False`; the `PlayerController.Update` exception
spam stopped after the fix (no `HighlightOutline` errors after 22:10).

### Gun material fidelity (task-4)

86 VMDL files / 113 remap targets were corrected so guns, launchers, ammo
crates and missiles no longer point at white `ace_missing` fallbacks or absent
materials:

- Heavy autocannons (`autocannon_20/30/40mm_compact`) now use the real
  `materials/models/autocannon/autocannon_sheet.vmat`, like the non-compact
  variants.
- Machineguns (`machinegun_20/30/40mm_compact`) resolve all ten materials; the
  five missing `mguns` materials were converted from the read-only ACE
  reference (1024² PNGs).
- 13 VMATs + PNGs were converted overall (mguns, shared glass, missile
  launcher/sheets, weapon scopes) and 6 materials with non-literal VMT texture
  paths were re-resolved. Ammo crates, munitions rounds, missiles, weapons,
  old tankguns, macc and grenade launchers were remapped to their real sheets.
- Remaining `ace_missing` references: 23 unique materials / 25 model uses,
  documented in the task handoff (mostly unused `cuttingtorch` viewmodels whose
  HL2/CSS sources are absent, plus out-of-scope vehicles/engines/bombs/logo).

Independent validation in this workspace:
`validate_output.py --assets packages/ace/Assets --manifest <empty>` checked
**510 vmdl, 1066 meshes, 266 vmat: errors=0 warnings=0**; the remap audit finds
**0 missing targets**; `selftest.py --ace-root ../ArmoredCombatExtended` is
`SELFTEST OK`; damage/guns/points/lua-extract suites are green. The new
VMAT/PNG sources still need an editor asset import to generate `.vmat_c`
files, so this batch is not live-verified in S&box yet.

### Howitzer models (task-3)

User report: "some howitzers have fucked models ... all but the 406mm". Root
cause: the 75-290 mm howitzers share a Source skeleton whose bind pose is not
the pose GMod displays. At bind `static_prop` is rotated -90° about Z while the
idle sequence poses it at identity, and the loading-tray/recoil bodyparts are
authored in bone space. With no sequence playing the skinned model rendered in
raw VVD vertex space (stubby/wide body, tray detached sideways). The 406 mm is a
different source model whose idle pose equals its bind pose, which is why it
looked right. A second defect dropped animation channels that were constant
across a clip but differed from bind (the howitzer root rotation).

Fix: `gltf_export.py` now keeps constant channels that differ from the node
rest; `s1convert.py` gained opt-in `--rest-pose idle` (bakes idle frame 0 as the
rest pose and rebases every take, so animated output is unchanged; the default
`bind` leaves other models untouched). All eight howitzer FBX files were
regenerated; the VMDLs are unchanged. Evidence and method:
`assets-src/evidence/howitzer-rest-pose-fix.txt`; scratch renders in
`/tmp/how_renders/`. Independent checks in this workspace:
`validate_output.py` over all 510 vmdl / 1,066 smd / 266 vmat: **0 errors, 0
warnings**; `selftest.py --ace-root ../ArmoredCombatExtended`: `SELFTEST OK`.
Not live-verified in S&box. Other skinned gun models keep the bind rest pose by
default; if their idle also differs from bind they may show the same raw-VVD
rest issue (only the howitzer batch was regenerated).

Round 2 (after the user said the tray still looked detached): the shipped FBX
rest pose now reproduces Source idle frame 0 exactly **per bone group** in
Source space (105 mm and 406 mm all groups error 0.0); the tray abuts the barrel
rear and the recoil parts sit at the breech. Blender's FBX importer is not
faithful for this skeleton (it rebuilds bone rests from its own head/tail/roll
convention), so the earlier Blender per-group numbers were misleading. The
406 mm "crossing X" was a render artifact of the orthographic bbox-axis
canonicalisation, not the mesh. New natural-orientation renders (perspective,
ground plane, one colour per bone group) are in
`assets-src/renders/howitzer/howitzer_<cal>_{hero,side,front,top}.png`. A live
runtime bone probe after recompiling the VMDLs reports a coherent one-axis
skeleton for 105 mm (all bones x=0, y -36..+31) and 406 mm (barrel +388, breech/
lock -114 on x). In-game visual confirmation is still the honest remaining step:
existing spawned instances may be stale, so spawn a fresh 105 mm howitzer.

### Crate Config / HUD penetration readouts and loadout optimiser

- **Dropdown wheel speed:** the Category/Caliber/Guidance/Fuse inline selects are
  now `AceSlowScrollPanel`s at 0.25x wheel, so the 150 px option list no longer
  overshoots.
- **THEAT:** the Crate Config penetration row is labelled `Penetration (1st)` and
  a second `Penetration (2nd)` row shows `MaxPen2` (previously only the first
  slug was visible).
- **HE:** ACE's HE display data has no MaxPen, so the UI now shows a clearly
  marked estimate (`Max penetration (est.)`, `~X mm`) using the contact-blast
  ceiling from ACE_HE's power term (`(filler*HEPower)^HEBlastPen * KEtoRHA`).
  This is an estimate, not a guaranteed armor-defeat value.
- **HUD:** the gun card's `Firepower` and the crate card's `Base cost` cells now
  show `Max pen` (THEAT compacted to `1st/2nd mm`).
- **Max-pen button:** for kinetic rounds only, a small `Max pen` pill sits at the
  right of the `Ammo loadout` heading. It walks a 32x32 propellant/projectile
  grid, converts each candidate, and applies the highest-`MaxPen` combination.
  Live C# probe on `50mmC` AP: best `prop=39.38 cm proj=23.63 cm pen=111 mm` in
  25 ms (the Breen button will be slower). Not clicked live yet.

### Console error counts

The huge counters were dominated by repeated Breen exceptions from earlier
hotloads (`GetType` on ToolModes, `TypeDescription.ClassName`, `HighlightOutline`
extension calls) plus very chatty per-shot ACE `Log.Info` lines. The 21:30 cold
restart cleared the stale VM exceptions. Remaining real asset errors in the log
were missing `materials/models/mguns/*` materials (handled by the texture pass)
plus map-owned missing flatgrass lightmaps, a missing `Sandbox.Mapping.Scaler`
on a map object, and a Vulkan-layer warning from the local environment. The
overlay counters are cumulative for the editor session; a restart resets them.

## Pass 4 model-fix round — rest-pose rebase, original HL2-sheet replacements, 170mm transparency, RAC spin (2026-12-17)

Live user-feedback round on freshly spawned models. Evidence:
`assets-src/evidence/rest-pose-rebase-fix.txt`,
`assets-src/evidence/launcher-autocannon-textures.txt`,
`assets-src/evidence/rac-spin-fix.txt`; renders under
`assets-src/renders/{launcher,rotarycannon,tankgun_new,howitzer}/`.

### Rest-pose rebase bug (howitzer link flip / `tankgun_new` clips)

The earlier rest-pose work (`--rest-pose idle`) was wrong in the animation
rebase: the parent-side correction in `gltf_export.py` was inverted
(`bind_parent @ idle_parent^-1` instead of `bind_parent^-1 @ idle_parent`). The
rest pose does not use that matrix, so rest still matched its Source target;
every **played** clip on a hierarchical skeleton was wildly wrong — howitzer
`load`/`shoot` up to 247 units off (linked howitzer flipped backwards,
breech/recoil parts to the side) and `tankgun_new/tankgun_170mm` up to 663
units off. With the corrected product all sampled clip frames are 0.0 error for
howitzer_105mm and tankgun_170mm (glTF/skin-space check,
`/tmp/verify_rest_rebase.py`).

30 FBXs were regenerated with `--rest-pose idle`: all 8 howitzers, 5
semiautocannons, 3 compact MGs (bodygroup export), 300mm mortar, 3 RACs, 4
`tankgun` and 6 `tankgun_new` (list in the evidence file); 406mm has
idle==bind, so its regenerated file is unchanged in pose. VMDLs are unchanged
apart from the material remaps below; 35 VMDLs compiled live. Existing spawned
props can be stale — spawn fresh ones. (Follow-up: the howitzer rest pose
chosen here — `idle` frame 0 — turned out to be the collapsed-breech frame;
see Pass 5.)

### Launcher / compact-autocannon HL2-material replacement

`20mmgl`, `40mmgl` and the compact autocannons reference HL2 materials
(`valvewheel001_skin2`, `prisonkitchen01`) absent from ACE. The previous remap
used unrelated ACE sheets, which painted six-chamber art across the GL body.
They now use two original sheets generated by
`tools/asset-pipeline/make_original_sheets.py` (no Valve textures shipped;
HL2 VTFs extracted to `/tmp/hl2ref/` for reference only):

- `autocannon/compact_sheet` — compact autocannons (accepted look kept) +
  `valvewheel001_skin2` on both GLs;
- `launcher/launcher_sheet` — `prisonkitchen01` on both GLs.

UV analysis (`40mmgl`: 644 tris, 695 verts): the `chambers` cylinder side
samples `launcher_sheet` x 113..217, y 178..461; the GL front face, both side
knob caps and the body end plates map the **bottom-left quadrant** of
`compact_sheet` (x 0..256, y 256..512) onto a circular cap. The first sheet put
its 6-bore plate at (165, 320) r=158 — off-centre/clipped in that quadrant
(centre (128, 384), inscribed radius 128), hence the user's "six cylider
clipping and being off center". The plate was redrawn centred on (128, 384)
(rim r 105..122, 6 bores on r=66, hub, rim bolts) and fits the cap rim. Renders:
`assets-src/renders/launcher/40mmgl_{before_centered_fix,centered_fix}_hero.png`
and `40mmgl_centered_fix_zoom.png`. `compact_sheet.vmat` recompiled live
(`Success: true`); `launcher_sheet.png` unchanged.

### 170mm Breech Autoloader transparency

`tankgun_new/tankgun_{smooth,sheet1,misc1}` Source VMTs say `$translucent 1`
but their VTFs are RGB-only, so GMod renders them opaque; V1 conversion emitted
`F_TRANSLUCENT` and the 170mm looked "cooked"/see-through. `vmt.py to_vmat` now
takes `base_alpha` and drops `F_TRANSLUCENT` when the decoded base PNG has no
alpha; `s1convert.py` computes it. The three VMATs were regenerated without
`F_TRANSLUCENT` and compiled; the 170mm FBX rest pose is the idle pose
(assembled), rendered in `assets-src/renders/tankgun_new/tankgun_170mm_idle.png`.

### RAC spin playback

`AceGunFx` restarted the 7.07 s `shoot` spin-up clip on every shot (sawtooth
while firing + full spin-up after the burst). For `GunClassId == "RAC"` the
shot no longer restarts the sequence: `EnsureSpinShot` selects `shoot`, zeroes
the playback rate and `UpdateSpin` drives `Sequence.TimeNormalized` through
frames 20..40/106 (one 360° turn) at up to 3 rev/s with 12 rev/s² acceleration,
8 rev/s² deceleration and a 0.14 s hold. Other gun classes keep the previous
behaviour. `editor-ctl check` reports 0 errors / 0 script diagnostics.

### Verification and remaining live steps

Offline after the round: damage 65,988 checks / 0 failures; guns 5,168 / 0;
points 200 / 0; lua-extract PASS; asset selftest `SELFTEST OK`;
`validate_output.py`: 510 vmdl, 1,066 smd, 268 vmat, 0 errors / 0 warnings.
`editor-ctl check` OK; asset compiles (`compact_sheet.vmat`, 35 VMDLs) OK;
`testing_scene.scene` clean (`git status --short packages/ace/Assets/scenes/`
empty) and no scene save was made during the active play session.

Not yet live-confirmed by the user (fresh spawns required): the centred GL
plate, howitzer link/load after the rebase fix, 170mm Breech Autoloader
opaque/assembled look, and the RAC spin while holding/releasing fire.

Deferred UI follow-up (user request, low priority, after models): the spawn
menu / ACE Menu is light-only and should support dark mode.

## Pass 5 — howitzer close animation, tool ballistics, ACE Menu dark mode (2026-12-17)

Follow-up round after the user confirmed the model fixes, reported the howitzer
breech/parts behaviour and asked for dark mode + real ballistics (drop/drag,
arcing artillery). Evidence: `assets-src/evidence/howitzer-rest-and-close-animation.txt`,
`assets-src/evidence/ballistics-tool-default.txt`,
`assets-src/evidence/ui-dark-mode.txt`; logs `docs/reports/logs/ace_model_ballistics_probe.log`,
`ace_visuals_probe_recheck.log`, `ace_flight_probe_recheck.log`,
`ui_ace_menu_{dark,light}.log`; screenshots `docs/reports/screenshots/howitzer_rest_live.png`
(+`_zoom`), `ui_ace_menu_dark.png` / `ui_ace_menu_light.png` and
`ui_ace_armor_dark.png` (log `ui_ace_armor_dark.log`).

### Howitzer rest pose: assembled breech at rest (`--rest-pose close`)

The Pass 4 rest pose (`idle` frame 0) was the **collapsed** frame: the
howitzer `idle`/`shoot` frame 0 has `slider`/`htch`/`glider` (breech block,
hatch, sliders) collapsed at the model origin; frame 1+ assembles them, and
`load` starts open and closes. GMod's `cl_init.lua` freezes on the **last frame
of `load`** at rest (its first Think jumps there), so the unlinked gun should
show the assembled, closed breech. Fix: `write_gltf(..., rest_pose_frame)`,
`--rest-pose close` (rest = `load` last frame, fallback `idle` last frame); the
seven 75-290mm howitzer FBXs were regenerated with `close` (406mm untouched;
its idle already equals bind), VMDLs recompiled. Rest vs Source `load`-last is
0.000 and all clips 0.0 error; the fresh unlinked 290mm in game now shows the
breech block/handle at rest (screenshot; user confirmed).

### Howitzer shoot -> close animation sequencing (`AceGunFx`)

Fire starts the auto-reload on the same tick; `PlayReloadFx` used to start
`load` first and `PlayShotFx` then replaced it with `shoot`, so the closing
take never played and the gun froze in `shoot`'s final open-breech pose (then
the next shot popped). Now: howitzer `shoot` starts at `TimeNormalized 0.01`
(skips the collapsed frame 0); a reload event that coincides with a shot is
deferred (`loadAnim=deferred(shot)`); once `shoot` ends, `load` starts when the
reload has `<= closeWindow` left (rate scaled to finish at reload end), and
for guns not reloading `load` runs right after `shoot` (returns barrel/breech
to rest). Non-`load` guns and RAC keep their old paths. Live probe:
`t=0.54 s seq=shoot`, `t=3.34 s seq=load (reloading, remaining 2.65 s)`,
`t=6.00 s seq=load tn=1 reloading=False loadAnimOk=True` — close plays and
freezes closed. `AceVisualsProbe` re-run PASS (manual 20mmAC reload still
plays `load`).

### Ballistics on by default for ACE Menu guns

`FlightMode` (gravity 600 in/s^2 + ACE quadratic drag, pure stepper
golden-proven in task-44) was opt-in and the ACE Menu spawn path never enabled
it, so tool guns flew hitscan. `ApplyGunFeel` now sets `FlightMode = true`,
`FlightStepSeconds = 0.008` (2x finer than ACE's 66 Hz tick, 8x cheaper than
2 ms), gravity 600, `RangeInches = 300000` + `FlightMaxSubsteps = 6500` (52 s)
for rps <= 1.5 (cannons/howitzers/mortars/autoloaders), and `80000 in` + `800`
steps (6.4 s) for faster guns; world penetration is no longer skipped in
FlightMode (same dig/exit path, velocity re-seeded at the exit). Spawner/probe
guns stay hitscan so existing golden probes are unchanged. Live probe:
- 290mmHW AP 461.1 m/s at 254 m: hit z=3907.1 vs pure model 3907.1, hitscan
  4000 -> **drop 92.9 in (2.36 m)**; full call 141 ms.
- 40mmGL HE at 24.6 m/s (very low velocity): from z=4000 it falls to the map
  floor at x=3329.8 (model 3329.4), flight 3.81 s — **100 m drop**; hitscan
  would fly past 152 m at z=4000.
- 290mmHW at 30 degrees: flight 32.7 s, ~6 km downrange (leaves the map and
  ends as a miss); call 120 ms.
- `AceFlightProbe` re-run PASS. Flight is still resolved synchronously at fire
  (no visible in-flight shell); arcing needs the gun prop tilted upward with
  the physgun/toolgun (shots follow the prop's +X forward). Budgets/caps are
  documented in the evidence file.

### ACE Menu / ACE Armor Properties dark mode

The sheets hard-coded Sandbox's light palette while the stock tool window
follows `sandbox.ui_theme` (Dark default, `.sandbox-light` root class = Light).
`ace_ui.scss` now wraps all rules in `@mixin ace-sheet-theme` and applies the
stock Light palette under `.sandbox-light` and the stock Dark palette by
default (tokens for text/surface/accent/selected/badges/sliders/controls).
Live screenshots in both themes: `ui_ace_menu_dark.png` (the user's Dark
setting), `ui_ace_armor_dark.png` (Armor Properties, same stylesheet) and
`ui_ace_menu_light.png` (unchanged light design); the setting was restored to
Dark after the test. HUD stays dark in both themes (overlay).
Note: `--menu-hold` (`SpawnMenuHost.TogglePin`) returned `menu-open=False` on
this editor build during the test; `spawnmenu@hold` (real Q bind) was used.

### Verification

Offline: see `docs/reports/logs/offline_suites_pass5.log` —
damage 65,988/0, guns 5,168/0, points 200/0, lua-extract PASS, selftest OK,
validator 510 vmdl / 1,066 smd / 268 vmat 0 errors/0 warnings (re-run after the
howitzer FBX and script edits). Live: `AceModelBallisticsProbe` PASS,
`AceVisualsProbe` PASS, `AceFlightProbe` PASS; `AceCombatProbe` and
`AceContraptionSelfTest` (auto-run in `testing_scene`) PASS in every run;
`editor-ctl check` 0 diagnostics. Scene clean (`git status --short
packages/ace/Assets/scenes/` empty).

## Pass 6 — visible shell travel time + tracer/traceless config; zero-round crates (2026-12-17)

Follow-up after the user confirmed all Pass 5/crate fixes live. Two requests:
(1) "there is no travel time in the shots! there is no actual 'bullet/shell'
being fired! can you change that? but! keep that shot arc line! its fine to
keep it! (Also maybe on ammo also add tracer/traceless shots and the ability
to add it like in ACE does)"; (2) crates too small for the selected round
should still be placeable with zero rounds (ACE behaviour) instead of a spawn
failure ("i think that's a bug... we shouldn't block players for putting down
crates even if they are too small for the rounds... you will simply get zero
rounds in the crate (Like ACE does it)"). Evidence:
`assets-src/evidence/projectile-travel-tracer.txt`; logs
`docs/reports/logs/ace_projectile_travel_probe.log`,
`ace_projectile_travel_check.log`, `zero_crate_check.log`,
`crate_ui_warning.log`, `crate_ui_toggle.log`, `offline_suites_pass6.log`;
screenshots `docs/reports/screenshots/ui_crate_warning_zero_rounds.png` and
`ui_crate_tracer_toggle_on.png`.

### Visible projectile travel (deferred first impact)

Before: `AceGun.TryFireFrom` ran the whole FlightMode trajectory synchronously
at fire; the impact/explosion happened on the fire frame and the only flight
visual was the `DebugOverlay` shot arc (gray segments + yellow hit, 3 s).

Now `AceGun.ProjectileTravel` (enabled for ACE Menu guns by
`ApplyGunFeel(..., visibleProjectile: true)`; spawner/probe default stays
synchronous so existing probes/goldens are unchanged):

- Fire: prediction with the same `AceProjectileFlightState` 8 ms steps and
  per-step traces finds the first hit/miss endpoint/time. The existing shot
  arc line is drawn exactly as before at fire (`DrawSegment` gray flight /
  yellow hit; `DebugDraw` honoured). The impact is queued in `_pendingShots`
  (`ResolveAt = Time.NowDouble + flightSeconds`) and `AceProjectileVisual` is
  spawned. `TryFireFrom` returns immediately with `Outcome="in-flight"`,
  `FlightTimeSeconds` = predicted flight, `Impacts.Count = 0`. Point-blank,
  start-solid, and <20 ms flights fall back to the synchronous resolver.
- Arrival: `AceGun.OnUpdate` runs the unchanged resolution loop (now extracted
  as `ResolveFlight(..., drawArc:false)`) when the clock reaches `ResolveAt`:
  armor/player/world impacts, spall, HE/HEAT detonations, impact sound and
  `ProcessExplosions` all happen at arrival. Heat, cooldown, `ShotCount` and
  auto-reload remain at fire time (gun reloads/fires while the shell is in
  flight). Diagnostics `PendingShotCount`, `LastResolvedShot`, `LastResolvedAt`.
- Visual: `AceProjectileVisual` (`core/visuals/`) is a local, unsaved,
  non-networked object with no collider that follows the same stepper/traces,
  so it reaches the target as the host resolves. Elongated calibre-scaled
  tinted shell; tracer rounds get a warm bright shell + warm overlay trail
  (0.55 s); traceless rounds get a plain dark shell with no trail. Clients
  reproduce it in `AceGunFx` from synced `LastShot*` metadata (origin/dir
  floats, speed, drag, gravity, step, range, substeps, calibre, tracer) when
  `!Networking.IsHost`; the host stays authoritative for damage.
- A `PointLight` on tracer shells was tried and removed: the first tracer shot
  hitched ~0.9 s (0.32 s flight resolved at 1.219 s); light-free arrival is
  0.341 s vs 0.336 s flight.
- Kept: the shot arc line (drawn at fire, same colors). Not redrawn on arrival.

Live: `AceProjectileTravelProbe` PASS
(`docs/reports/logs/ace_projectile_travel_probe.log`): traceless fire returned
`in-flight` with no impacts/pending=1/plate untouched/`Tracer=false` visual,
arrived 0.345 s (flight 0.336 s) with `outcome=penetrated`, impacts=1, plate
2222.3→2140.7; tracer crate/gun link adopted `TracerEnabled`, tracer shot
`round.Tracer=2 cm`, `visual.Tracer=true` (arrival in that run hitched on the
removed light). Final light-free exec check PASS
(`ace_projectile_travel_check.log`): traceless arrival 0.354 s, tracer arrival
0.341 s vs 0.336 s flight; both delayed hits, both visuals cleaned up.
`AceCombatProbe` and `AceContraptionSelfTest` auto-runs PASS in the same
sessions.

Limits: resolution is at first impact — multi-plate penetration, APHE fuse
travel and HEAT/THEAT slug flight are applied instantly at arrival and not
separately animated; a penetrating shot continues to its far endpoint inside
the same resolution; a clean miss flies to range/cap then resolves as miss;
client visuals are predictive (high-ROF dropped metadata could skip a
client-side shell); tracer colour does not follow crate colour yet;
two-client tracer visibility not live-verified.

### Tracer / traceless ammo config (ACE Crate Config parity)

`AceAmmoLoadout.TracerEnabled` (RPC string field 9, default false) flows
`AceCombatTool.TracerEnabled` → crate/gun `TracerEnabled` →
`AceGun.ValidateLink` crate adoption → `TryFireFrom`
(`PlayerData.Tracer = TracerEnabled ? 1 : 0`), so the existing conversion
applies ACE's tracer cavity (`min(caliber/5, 3)` cm) and clamps
propellant/projectile lengths to the case budget. Crate Config's Ammo loadout
block now has a checkbox row: `Enable tracer` / `Tracer: X cm` and note
`Traceless shell` / `Bright flight trail`; toggling re-converts the round and
mirrors the clamps. For 100 mm AP: round length 90.0→92.0/93 cm, label
`Tracer: 2 cm`. Screenshot `ui_crate_tracer_toggle_on.png` (light theme);
values verified in the UI dump after `ui-click .loadout-toggle`. Traceless is
still a visible dark shell (and the arc line stays).

### Zero-round crates (too small for the round)

`AceAmmoCrate.Configure` now succeeds with `Capacity=0, AmmoCount=0` when the
procedural dims cannot fit the round (only invalid dims/missing defs fail);
it logs "too small ... capacity 0, spawning empty (ACE behaviour)".
`AceInfo.PreviewCrateCore` returns `Valid=true` with capacity 0 (no error
string); the amber Crate Config banner (now above the dimensions) reads
"Crate too small for this round — spawns with 0 rounds. Increase the
dimensions below." Screenshot `ui_crate_warning_zero_rounds.png` shows the
10×10×10 in / 290mmHW case with Capacity 0 rds; `zero_crate_check.log`: 5×5×5
in 290mmHW AP spawns success=True, capacity=0, ammo=0, preview valid/cap 0.
`AceLinkingProbe` gained permanent assertions for this case.

### Verification / tooling notes

- S&box auto-updated from 26.12.15b to **26.12.17** during the editor restarts.
  In 26.12.17 `--press`/`editor-ctl press` fail with `button-code-type-missing`
  (`NativeEngine.ButtonCode` in `tools/dev/harness_input.py` no longer
  resolves); `--menu-hold` (`SpawnMenuHost.TogglePin`) now works
  (`menu-open=True`). Live UI/travel checks used `--menu-hold` + `--ui-click`
  + `--exec` (`run_csharp`) instead of key presses.
- Hot-reload caveat (added to `docs/dev-loop.md`): adding members used across
  live script types while a play session was active left that play session
  throwing `GetMember 'TracerEnabled' is unavailable on AceAmmoCrate` and
  `SetMember 'roundType' is unavailable on AceDamageRoundImpactInput`; a play
  stop/start did not clear it — closing and reopening the editor did. Batch
  `.csx` edits while stopped, then restart the editor before live tests/user
  play.
- Offline: `docs/reports/logs/offline_suites_pass6.log` — damage 65,988/0,
  guns 5,168/0, points 200/0, lua-extract PASS, asset selftest OK.
  `editor-ctl check` 0 diagnostics on the clean restart; scene clean
  (`git status --short packages/ace/Assets/scenes/` empty).
- After verification the editor was left running (warm, play stopped, clean
  scene, latest scripts) for the user.
