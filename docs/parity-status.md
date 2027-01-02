# ACE → S&box parity status (updated 2027-01-02)

Snapshot of how much of GMod **ACE (Armored Combat Extended)** is ported to official
S&box Sandbox and what remains. Evidence is the code under `packages/ace/Assets/ace/`,
the per-feature reports in `docs/reports/`, and the live runs listed below. The GMod
reference is the read-only `../ArmoredCombatExtended` checkout (465 Lua files, ~92k lines).

## Where we are

**Playtest fixes batch** (2027-01-02, `docs/reports/playtest-fixes-2027-01-02.md`):

- Autocannon calibre labels are consistent across every category (a category with
  any repeated calibre suffixes every entry); verified across 170 category/round
  lists by `AceCrateConfigProbe`.
- HUD aim cards now cover ACE engines, gearboxes and fuel tanks (live state, links,
  health, RPM/throttle/fuel bars); engine cards show a color-coded fuel-type pill
  (Petrol amber, Diesel red, Electric cyan, Multifuel violet) and trimmed sub-lines
  that fit the 232 px card; `AceMobilityHudProbe` PASS.
- The 84mm AT4 uses a packaged converted `models/weapons/w_rocket_launcher.vmdl` +
  `w_rpg_sheet` material instead of the giant RW61 tube; the old fallback map is
  removed; `AceVisualsProbe` PASS.
- HMG long-barrel bodygroups survive Wiremod Port's part-model sync
  (`WmAceVisualGuard` restores the bodygroup mask); new stage `ace_hmg_barrel`
  FAILED pre-fix / PASS after (`docs/reports/logs/ace_hmg_barrel_before.log`,
  `ace_hmg_barrel_pass.log`).
- Crate Config HE filler no longer resets missile projectile length to
  `spec.LengthCm` (RW61 RA 193.1 cm stays put); 95 explosive-round missiles
  audited (`AceCrateConfigProbe`).
- ACE Menu > Options now has selectable `Client` and `Server` entries with grouped
  controls in the detail pane (the old raw tree rows are gone). Client options
  added: sound volume, lighting rendering, mobility rope links; Server pane has
  gunfire/damage/points toggles, health/armor multipliers and spalling gate +
  multiplier. Live UI toggles/slider callbacks verified; `AceClientOptionsProbe`
  PASS for client wiring.
- The tree draws 14 px indents with 3 px vertical guide lines for every ancestor
  level (Ammo, Mobility, Options, …), colored by depth (blue root branch / amber
  subfolder / violet deeper category), making `Mobility > Fuel Tanks` read as a
  child; screenshots `options_menu_client.png`, `options_menu_server.png`,
  `options_menu_mobility_tree.png`, `options_menu_missiles_tree.png` and
  `mobility_hud_fuel_pills.png`.

**FX / ballistics feedback / crates / slag / pass-by audio batch** (2026-12-18):

- **Bullet holes, visible shrapnel, tracer light, raised caps, continuation shell**
  (`docs/reports/ballistics-fx.md`, `docs/reports/impact-fx.md`):
  `AceBallisticsFxProbe` PASS 14:40:55 / RESULT OK (clean rerun; 100 mm AP through
  two 2 in RHA plates: arrival 0.347 s, 2 impacts, second plate 2222.3 -> 2140.7,
  replay keys=3 events=1 duration=1.4 s totalFlight=1.736 s and later mark spawned
  then cleaned up; 100 mm HE first-impact detonation leaves no replay; 24 spall
  shards + 15-32 HE shards; 100 mm tracer pass-by plays `large` crack);
  `AceImpactFxProbe` PASS 14:31:03 (single clean PASS all; nominal marks
  1.2/10/15.5/22 in, style-shaped scorch 0.45-1.35x, styles AP=penetration /
  dart=ap-dart / chem=detonation / ricochet=ricochet, parent-follow, lowered cap
  12 of 20 with 10 recycled, clear 0, shrapnel ballistics/caps/pass-by);
  `AcePassByProbe` PASS 13:07 (52 checks); `AceProjectileTravelProbe` PASS
  14:43:08 / RESULT OK (tracer and traceless flight + delayed hit + visual cleanup
  after the light/glow changes); `AceTracerLookProbe` RESULT OK 14:39:10;
  `ACECombatProbe` and `AceContraptionSelfTest` PASS in every latest play.
  Screenshots `fx_impact_and_shrapnel.png` (style marks + red-hot shrapnel arcs)
  and `tracer_light_midflight.png` (slow 100 mm tracer stream: warm glow/trail
  behind the shell and warm light on the plate); logs `ace_ballistics_fx_probe.log`,
  `ace_impact_fx_probe.log`, `ace_pass_by_probe.log`,
  `ace_projectile_travel_probe.log`, `ace_tracer_look_midflight.log`.
- **Ammo crate cook-off, in-place update, undo labels**
  (`docs/reports/ammo-crates.md`): `AceCrateUpdateProbe` PASS 13:22 (same
  entity/size, ammo fraction kept, capacity recomputed, incompatible guns
  unlinked, Refill refused); `AceCrateCookoffProbe` PASS 14:24:19 (direct AP hit
  destroys the internal, cook-off pops=2 + finale, witness plate 268.039 -> 71.23;
  100 mm HE shell destroys the internal, pops=2 + finale, a shielded witness
  behind the crate is untouched by the shell (268.039) and then takes the cook-off
  damage (268.039 -> 1.157); crate removed after cook-off, destroyed Refill crate
  removed without cook-off); `AceAmmoProbe` PASS / RESULT OK 14:25:57 (auto-load
  42 -> 32, reload transfer, wrong-type and Refill refusals, unlinked compat).
  Logs `ace_crate_cookoff_probe.log`, `ace_crate_update_probe.log`,
  `ace_crate_ammo_probe_regression.log`.
- **Slag wreck physics** (`docs/reports/slag-wrecks.md`, updated 2026-12-30):
  `AceSlagPhysicsProbe` RESULT PASS 20:18:17 (ground kill moved 0.3 in with no pop;
  mid-air kill fell 619.9 in with maxUpStep 0 and settled; stack top fell through
  immediately and phase-out froze the body before shrink; pre-frozen prop fell;
  same-tick spawn+kill fell 700 in with no pop; wrecks passed through props and a
  player-tagged body; traces through the wreck hit none);
  `AceDebrisProbe` PASS 20:39:08 (world-only collider, trace + second ACE shot
  pass-through, phase-out/hide, ceramic shatter). Logs `ace_slag_physics_probe.log`,
  `ace_debris_probe.log`; baseline `ace_slag_baseline_2026-12-30.log`.

Offline suites are green after the 2027-01-02 changes:

- damage golden suite **66,111 checks / 0 failures** (includes 21 ACE_SquishyDamage cases for player HE/direct damage)
- mobility suite **3,443 checks / 0 failures**
- gun-data golden suite **5,168 checks / 0 failures** (86 guns, 16 classes)
- points golden suite **200 checks / 0 failures** (149 cases, 19 skipped)
- Lua fixture verification and asset-pipeline self-test **PASS**

Newest live proofs (S&box `26.12.26`):

- **Player HE blast/fragment damage** (2026-12-18 12:16, engine `26.12.18`):
  `AcePlayerHeProbe` PASS on the dev project (far blast ignored, fragment-only
  hit 100 -> 40.8 with blast raw damage 0, lethal blast 4521.5 killed the
  player, attacker resolved to `Arthur` via Ownable self-damage) and
  `AceExplosiveProbe` PASS after the explosion call-signature change; startup
  `AceCombatProbe` and `AceContraptionSelfTest` PASS in the same sessions.
  Offline `ACE_SquishyDamage` golden family added (21 cases, 66,093 total).
  Details: `docs/reports/player-he.md`; transcripts:
  `docs/reports/logs/ace_player_he_probe.log`,
  `docs/reports/logs/ace_explosive_probe.log`.
- **Pass 3 — UI/reload/wire feedback round** (2026-12-16 19:28):
  `AceWireCrateProbe` PASS (crate `Active` gating, gun/crate wire outputs,
  fresh-load vs magazine-swap reload, last-shot auto reload), `AceWireGunProbe`
  PASS (Unload + new outputs, button fire, AD3 dupe/paste), `AceVisualsProbe`
  PASS (84mmAT4 → packaged `rw61` launcher fallback; `ConeAngle2Deg`/
  `HEAllocation` rack fix), `AceLinkingProbe` PASS (204 check lines) and
  `AceAmmoProbe` PASS. Live UI: sorted tree + slow scroll (exact 0.400× wheel
  scale), Category → Caliber selects preserving detail scroll, 1:1 per-round
  clamped loadout sliders, 200 ms dwell/fade HUD, direct-feed vs magazine HUD,
  unlinked pill hidden, 100mmAL reload fixed to 2.2 s fresh / 37.2 s empty-mag
  swap, wire Fire/Reload/Unload + crate Active verified. Transcripts in
  `docs/reports/logs/` (`ace_wire_crate_probe.log`, `ace_wire_gun_probe.log`,
  `ace_visuals_probe.log`, `ace_linking_probe.log`, `ace_ammo_probe.log`,
  `reload_manual_100mmAL.log`, `ui_pass3_observations.log`); screenshots
  `ui_hud_100mm*.png`, `ui_84mmAT4_rw61_fallback.png`,
  `ui_armory_pass3_*.png`; details in `docs/reports/playable-combat.md`
  "Pass 3".
- **ACE Menu redesign + ACE linking/missile-crate pass** (2026-12-16 17:03):
  `AceLinkingProbe` **PASS** (204 check lines, `RESULT OK`, 0 script diagnostics;
  `docs/reports/logs/ace_linking_probe.log`) covers procedural crate config +
  `ACE.AmmoBlacklist` 1:1 allowed rounds, rack spawn/capacity/default-rack,
  gun/rack link + rollback + unlink, loadout/guidance/fuse adoption on launch,
  5V55/FIM-92/SRAAM capacities, and legacy rack compat. Live UI/tool captures:
  `ui_armory_*`, `ui_hud_*`, `ui_armor_sheet.png` under
  `docs/reports/screenshots/`; details and known gaps in
  `docs/reports/playable-combat.md` "Pass 2". Offline suites remain green
  (65,988 damage checks, 5,168 gun checks, 200 points checks).
- **Wired two-client sync** (`it_wire_ace_probe`): `[WireSync] host PASS` and
  `[WireSync] client PASS` at 2026-12-16 10:39 — client baselined ammo=12 before the host
  fired, observed ammo 12→11 and charge 0→2→3 in order, host report matched exactly.
  See `docs/reports/wire-spike.md` "Two-client live PASS".
- **ACE Armor Properties tool** (`AceArmorToolProbe` PASS 10:49) and **ACE Menu tool**
  (`AceCombatToolProbe` PASS 10:50) after the UI parity pass: armor
  material/thickness/ductility live only on the armor tool; the spawn tool spawns
  guns/ammo crates only. See `docs/reports/playable-combat.md` "UI parity pass 1".

Still no public playable build, and no full 27-probe regression sweep after the later
tasks (the shared `qa-sweep.md` matrix predates tasks 31–54).

## Coverage by subsystem

Status terms: **live** = implemented and shown working in an engine probe; **partial** =
some ACE behaviour exists and is tested, major pieces missing; **assets** = pipeline proven
offline/live on samples, most content not packaged; **missing** = not implemented;
**deferred** = excluded by decision.

| Subsystem | GMod ACE source | S&box state | Main remaining gap |
|---|---|---|---|
| Core: world/entities/tags/toolkit/contraption graph/spawner/points | `lua/cfw/extensions/ace_sv.lua`, `sv_contraption.lua`, `sh_ace_points_model.lua` | **live** (`AceEntity/World/Tags/ContraptionGraph/Spawner/Points`; `ace_combat_dupe` PASS) | points: 19 model cases skipped, engines/crew/charges price 0; no permission/legality modes |
| Armor + ballistics math | 9 `shared/armor/*`, `sh_ace_functions.lua`, `sv_acfdamage.lua` | **live**, 66,093 golden checks; passive RHA armor on plain props; world/map penetration; player direct-hit squishy damage; **HE blast and fragment damage to players** (ACE_HE player targets use ACE_SquishyDamage math through Player.OnDamage; `AcePlayerHeProbe` PASS; see `docs/reports/player-he.md`); **caliber-scaled impact marks + sparks, visible red-hot spall/HE shrapnel, raised caps** (`AceBallisticsFxProbe`/`AceImpactFxProbe` PASS; see `docs/reports/ballistics-fx.md`) | 13 of 23 round types converted (missing CAP, CHE, CHEAT, CHF, FLR, GLATGM, GLATGM-HE, HEFS, Refill, SM); no NPC/Vehicle targets; spall fragments still do not damage players; HEAT ground-pen test; marks are procedural discs (no real decals: `ResourceLibrary` missing) |
| Gun data | `shared/guns/*` | **live** (86 guns, 16 classes golden) | all 72 unique gun model paths packaged, including the 84mm AT4's converted GMod/HL2 `w_rocket_launcher.vmdl` (2027-01-02); other non-gun referenced model paths still missing |
| Gun runtime | `acf_gun/init.lua` (1,260 lines) | **partial live** (`AceGun`, `AceCombatEffects`, muzzle/flight probes; ACE Menu applies ROF/reload/heat feel and linked-crate ammo/loadout; first load base only vs `MagReload` swap after fired magazine, auto reload on last shot, `MagazineSpent` state; **direct-feed MG/cannon auto-loads next round from linked crate after each shot (no Reload wire needed when linked); tool-spawned gun/crate loadout lengths clamped to the weapon max**; unload; wire Fire/Reload/Unload; passive armor on plain props, world/map penetration, player direct-hit damage and HE blast/fragment damage; **ACE Menu guns fly with gravity + ACE quadratic drag by default (FlightMode on in ApplyGunFeel: 8 ms steps, artillery 300k in / 52 s, others 80k in / 6.4 s; world penetration also in flight; howitzer shoot -> close sequencing and load-end rest pose)**; **ACE Menu guns (high RPM included) all fly physical trace shells (`AcePhysicalShell`; no 64-shell analytic fallback; high-RPM 16 ms / 50k in / 320-step budget, rotary 30k / 120; full shell visuals up to 128 live then light-streak downgrade instead of invisibility; absolute next-fire timing + ROFLimit; linked guns migrate to physical; FuseTime self-detonation; auto-weapon fast animation cycle; GunId/RoundType/FireInterval/ReloadSeconds synced)**; arc line DebugDraw-only; ACE class dispersion cone; tracer/traceless Crate Config toggle)**) | no loader stamina; animation playback/sounds/casings only partial; resolution is at first impact (multi-plate penetration/APHE fuse/HEAT slug flight apply on arrival, not separately animated); client visuals are predictive (no network object per shot), a penetrating shell's continuation and later marks are replayed as cosmetic catch-up after the first-impact resolve (synced `LastImpactFxData`); tracer colour does not follow crate colour; arcing needs the gun prop tilted; no traverse/crew; direct-feed `AceGun` ready rounds not 1:1 with upstream current-shot counter; spall fragments still do not damage players; **tracer light + wide short glow halo, sonic crack / incoming-shell pass-by audio; raised caps: 64 impacts, 128 spall traces x 250 segments, 64 HE rescans, world-dig 32 steps, explosion pump 128** |
| Player weapons (SWEPs) | 41 `lua/weapons/weapon_ace_*` | **missing 0/41** | all firearms, launchers, deployables, mine detector, torch, ammo menus |
| Ammo crates | `acf_ammo` (1,091 lines), 43 crate defs | **partial live** (`AceAmmoCrate`, procedural Crate Config X:Y:Z + capacity formula, Category→Caliber + 1:1 per-round clamped loadout + Tracer enabled, `ACE.AmmoBlacklist` rounds, linking/unlinking, bulk transfer + loadout adoption; **crates too small for the round still spawn with Capacity/AmmoCount 0 (ACE behaviour); Crate Config auto-grows the dimensions to fit one round when a fresh 10x10x10 crate would be empty, and prefills maximum filler for filler rounds when empty; HE filler changes no longer rewrite missile projectile length (`AceCrateConfigProbe`, 95 missiles, 2027-01-02)**; `WireAceAmmoCrate` Active/Munitions/Capacity/RoundType/WeaponId/Entity; scaled crate model visual; **cook-off on internal destruction (pops then crate removed), in-place reconfiguration via tool (same entity/size, ammo fraction kept, incompatible guns/racks unlinked, Refill refused), synced GunId/RoundType, undo labels name gun/ammo box/rack**; see `docs/reports/ammo-crates.md`) | one-round round-robin loading, refill area effect, legacy crate rows still used by probes, no bespoke rcube art; two-client Active sync unverified; client HUD loadout slider values not synced |
| Missiles / racks / guidance | 13 missile files, 27 specs, 16 guidance/7 fuse types, `acf_rack` | **live** (27/27 specs and 56/56 rack models load; all data guidance names work: Dumb, Infrared/TopAttackIR live IR with hot guns + flares + IRCCM, SACLOS/Command/Wire/GPS command steering to target position, Radar and Semiactive radar seekers, Beam_Riding, Antimissile; all data fuses: Contact, Timed, Radio, Optical, Overshoot, Altitude, Plunging; rack picker in ACE Menu spawns any whitelisted rack with its own capacity/model; salvo sequencing; AceFlare decoy; motor trails/exhaust light; crate-fed load/launch and guidance/fuse adoption; HEAT slug uses SlugMV, APHE keeps kinetic + blast; see `docs/reports/missile-physical-autocannon.md`) | radar/semiactive are simplified (no RCS/clutter/notch/Doppler; Semiactive prefers a tracking radar lock then falls back to radar seeker); target position is a fixed point from the wire input (no tracked entity UI); Radio/Optical approximate ACE; no network replication of the fired missile (host-authoritative physical entity); no convert of rocket motor sounds; rack mountpoints/dual-link still absent |
| Explosives / mines / ordnance | 10 entities (`ace_explosive*`, mines, SLAM, grenade, smoke, flare, 3 bombs) | **partial live** (`AceExplosive`, 5 specs, timed cook-off) | SLAM/claymore/jumping mines/smoke/flare/bombs/prebuilt/throwables; cook-off probability approximated |
| Sensors / EW | 12 entities, 6 radar files, `sv_heat.lua` | **partial live** (search radar, tracking radar, IRST, sonar, ECM, RWR; Ew/Sensor probes) | no `vheat_source`, `wind_sensor`, `gforce_meter`, `acf_missileradar`, `acf_opticalcomputer`; no RCS/clutter/notching/LOS/jitter/water; no radar/RWR HUD |
| Internal damage / cook-off / debris | `sv_acfdamage` + cook-off, `ace_debris` | **live** (internal crit, timed pops, burning DoT, slag wreck with cook-off on crates; see `docs/reports/slag-wrecks.md`, `ammo-crates.md`) | per-pop shell launches/effects are logs; a killed prop becomes a dark-tinted slag wreck that keeps real gravity, collides with the world only (`nocollide_props` on root + child colliders), is ignored by traces (`ColliderFlags.IgnoreTraces`), falls and settles, then phase-out freezes before disabling colliders/shrinking and hides/removes; a frozen prop (mass 0) unfreezes via PhysicsBody setters but comes out very heavy (129 t, engine-derived mass); joints are not removed; same-tick spawn+kill fixed 2026-12-30; flying debris is explosion particles; ceramic shatter only tries a stock sound path |
| UI / menus / HUD | ~3,250 client Lua lines (`cl_acemenu_gui.lua` 1,885, missile UI, ballistics, render) | **partial live** (stock-s&box ACE Menu tree sorted by calibre + slow 0.4× wheel + 200 ms dwell/fade HUD + Category→Caliber Crate Config + 1:1 clamped per-round loadout sliders + **Tracer checkbox (`Enable tracer` / `Tracer: X cm`) in Ammo loadout, amber too-small warning above the dimensions (spawns 0 rounds)**; HUD direct-feed/mag layouts, large-count font fit, active-tool strip gating, Wirebox tip HUD hidden outside non-ACE tools, link source/target outlines + toolgun beam; Mag reload stat, linked/unlinked pill; Armor Properties sheet + 50 ms armor/plain hover card; **ACE Menu / Armor Properties follow the interface theme (Dark default, `.sandbox-light` = stock Light)**; **mobility aim cards for engines, gearboxes and fuel tanks (`AceMobilityHudProbe` PASS 2027-01-02)**; **tree guide lines + 14 px indent and `Options > Client / Server` panes (2027-01-02)**; 3D model preview deferred; **missile Rack picker dropdown (any whitelisted rack, capacity/weight/description) and clean calibre labels (`30 mm · Autocannon`; repeated-calibre categories suffix every entry, mixed bare/suffixed lists fixed 2027-01-02)**) | Explosives/Sensors/Tools/Crew/Extras sections, 3D spinning model preview, missile/ballistics UI, remaining settings pages, Special Purpose rounds group; two-client HUD sync unverified |
| Tools | 5 stools (1,801 lines) | **partial** (ACE Menu with RMB select/link, E-unlink modifier, R-clear, missile-rack spawn + procedural crates and wire props; **click-to-edit numeric slider readouts across ACE Menu and Armor Properties**; no tool fire/reload; ACE Armor Properties) | `acecopy`, `acesound`, `acechaircam`; jumping/crew UI; remaining link-stage polish |
| Config / permissions / legality | `sv_acfpermission` 708, `sv_legality` 155, `sv_contraptionlegality` 911 | **partial/stub** (`AceServerConfig` + new `AceClientConfig`; ACE Menu > Options > Client / Server panes live 2027-01-02) | wired: gunfire, damage, points-budget enforcement, armor/health multipliers, spalling gate + multiplier, client sound volume/lighting/rope links. Not wired/exposed: debris lifetime/wind/recoil pushes, legality, prop/damage protection, permissions, rest of upstream Server panel. Config is runtime-only (reset on session end), host-local for Server and unsynced; no permission modes |
| Signals / Wirebox + Wiremod Port | WireLib ports (gun 5 in/9 out; rack 6/8) | **partial live** (both backends: Wirebox and Wiremod Port; gun 5 in/10 out — Fire/Reload/Unload/ROFLimit/FuseTime; crate 1 in/5 out — Active; rack 4 in/3 out — Fire/Reload/Target Position/Deploy Flare — with salvo launch and decoy flare; explosive 3/4; host, Pips, dupe, **two-client wired PASS on earlier gun ammo/charge**; **HMG long-barrel bodygroup preserved through Wiremod Port model sync (`ace_hmg_barrel` PASS 2027-01-02)**; new wire inputs ported from the experimental branch, staged wire probe not yet rerun on this branch) | missing gun ports beyond those; two-client sync not yet rerun for new gun/crate/rack ports; HMG bodygroup fix single-editor only; no radio/ECM port surface; E2/Starfall out of scope (decision #2) |
| Assets / animation / sounds | 510 MDL, 364 VMT + 451 VTF, 2,436 sounds, 6 PCF | **packaging in progress in working tree** (gun/crate/missile VMDL+VMAT present; runtime resolves gun/rack/crate model paths through `AceVisuals`, cube fallback when missing; **84mm AT4 now uses packaged converted `w_rocket_launcher.vmdl` + `w_rpg_sheet`; RW61 fallback removed 2027-01-02**; `tankgun_100mm`, `tankgun_al_100mm`, `rw61`, `ammocrate_2x2x2`, `fim_92_1xrk` loaded live) | other non-gun referenced model paths missing; 0 missing material remap targets (23 documented placeholders remain); collision/hitboxes/LOD; curated sounds converted (layered gunfire, explosions, impacts, autoloader, pass-by crack small/medium/large + incoming-shell whistle; `convert_sounds.py`), 6 PCF not convertible; bodygroups/V2 materials and animation playback only partially live |
| Mobility | 114 engines, 151 gearboxes, procedural scalable fuel tanks + ACE `acf_engine`/`acf_gearbox`/`acf_fueltank` runtime | **live** (`AceMobilityProbe` PASS, wire + damage/explosion + menu/tool/link/rope + gearbox tune/wire-control checks; mobility offline 3,443; `docs/reports/mobility.md`; HUD aim cards for engine/gearbox/fuel tank `AceMobilityHudProbe` PASS 2027-01-02) | engines, gearboxes and procedural fuel tanks (fuel type + L/W/H 5-250 in like Crate Config, editable in place) with converted models, audible gapless Time-seek looping engine sounds (radial 24L audio-captured), ACE Menu Mobility branch, angle-checked RMB linking on the models' real attachment nubs (inline gearbox outputs front/back, input top; T5/flywheel side; engines in front of per-family driveshaft nub — inline/V rear flywheel, radial hub, turbine side/end, rotary end; gearbox→wheel in front of a real output nub) with success/fail toasts and drivetrain-only link ropes (client option `Draw mobility rope links` can hide them), host→client link/rope mirror + client engine/shift audio + owned/range-limited link RPCs (host smoke only; two-client untested), Wirebox + Wiremod Port I/O, **ACE Menu gearbox ratio/target-RPM/final-drive sliders (plus click-to-edit typed values) with in-place same-model update** (links, health and wire companions/subscriptions kept; tuned CVT band exposed on `Min/Max Target RPM` outputs), internal health/explosions, gearbox→wheel-prop drive on plain wheel props (S&box Wheel/Motor-tool targets rejected) with ACE clutch-torque load math (small clutch slips behind a big engine by design; S&box 39.27 rad/s wheel-speed cap worked around in requests); **wheel torque now follows the wheel's rolling axle (snapped local X/Y/Z from the engine/root lateral reference), fixing T-shaped differentials mounted stem-to-gearbox (`AceDifferentialAxisProbe` PASS 2026-12-31; remaining: 90° snap/no override, `WheelSide` local-Y for L/R clutch+DoubleDiff, reaction still on gearbox body)**; engines off until wire Active; **no** crew seats/driver requirement, vehicle HUD, test car or custom raycast wheel drive; legacy fuel presets hidden; wheels are props (ACF `tire` entity absent); no tracked vehicles/turret traverse; auto shift-point sliders/CVT invert button not ported; gearbox tune sync single-editor only; client missile motor audio/tank FX not replicated |

## How far to go

**(a) Parity-enough V1 combat**

1. **Deliver the assets that are already converted.** Package the 71-gun batch (71 VMDL,
   71 merged FBX, 19 VMAT, 38 MB, validator clean) and wire `BuildGunVisual` to the gun
   database's model path instead of the hard-coded autocannon; then package the 70
   additional V1-referenced props (crates, missiles, rounds, macc). This is the single
   biggest visible win per unit of work.
2. **Combat feel and gun fidelity:** reload/ROF timers, heat/overheat, loader stamina,
   shoot/load animation playback, muzzle flash/sound/casing effects, converted sounds and
   particles, and finishing the remaining round families.
3. **ACE Menu + HUD + settings UI:** finish the remaining tree sections (Explosives,
   Mobility placeholders, Sensors, Tools, Crew, Extras, Options), the spinning 3D model
   preview in the detail pane, remaining HUD panels (RWR/radar/crew) and config surface.
4. **Server config/legality/permissions** and the remaining armor/ammo/spalling modifiers.
5. **Targets beyond armor plates:** players/NPCs/props/vehicles and the ACE weapon set
   (41 SWEPs) if V1 parity is meant to include infantry combat; that scope decision is
   still open.
6. **Full regression + playable/Workshop build:** run all probes/integration stages in one
   sweep and produce a public build (the repo currently has no published build).

**(b) Full 1:1 including mobility**

All of (a), plus the entire mobility subtree (engines, gearboxes, fuel, wheels/tracks,
crew seats, vehicle integration) and the remaining 14 missile guidance types, 3 fuse modes,
10+ missing entities, permissions/legality, and all assets. Decision #12 gates mobility on
"UI and other systems parity-enough" and calls for the measured wheel-model spike first.
E2/Starfall stays out of scope (decision #2).

## Suggested next work (ordered)

| # | Work | Size | Depends on | Notes |
|---|---|---|---|---|
| 1 | Package + wire the 71-gun batch and remaining V1-referenced props | S/M | — | 71-gun batch already validated offline in scratch; check crate/missile model references |
| 2 | Live-verify bodygroups/`muzzle2` + V2 materials, then wire runtime bodygroup switching and muzzle2 | M | 1 | Offline only today; manifest says `live_verification: PENDING` |
| 3 | Effects/sounds/animation playback | M/L | 1 | 0 sounds / 0 particles converted; 2,436 GMod source sounds |
| 4 | ACE Menu remaining sections + 3D preview + remaining tool sheets | M/L | 1 | Pass 2 landed stock-s&box tree, Crate Config, linking, HUD; Explosives/Mobility/Sensors/Options and model preview remain |
| 5 | Config completion + host inspect/change + legality/permission modes | M | 4 | `AceServerConfig` fields exist but are not wired |
| 6 | Combat depth: reload/ROF/heat, crate round-robin/refill, rack mountpoints, remaining rounds | M/L | 1-4 | Highest gameplay impact after assets |
| 7 | Player weapons (41 SWEPs) + player/NPC/vehicle targets | L | 4-6 | Scope decision needed for V1 |
| 8 | Full probe/integration regression sweep + playable build | M | 1-7 | Also refresh the stale `qa-sweep.md` matrix |
| 9 | Mobility (engines, gearboxes, fuel, wheels/tracks, crew seats) | XL | 4, 8 | Deferred by decision #12; needs wheel-model spike |

## Known stale docs / follow-ups

- `assets-src/README.md` and `tools/asset-pipeline/README.md` cite live-evidence files
  that do not exist (`bodygroup-probe-live.txt`, `v2-material-probe-live.txt`); treat
  bodygroups and V2 materials as offline-only until live runs are captured.
- `docs/reports/assets.md` and `asset-fidelity.md` still contain older baseline statements
  (animations not exported, remaining 61-model batch) that the 71-gun batch and live
  animations supersede.
- The existing `docs/reports/qa-sweep.md` 10-suite matrix predates tasks 31–54.
- The two-client wire-sync probe's charge sits in the gun's line of fire; the sync PASS
  is valid, but a future variant that wants synced plate damage from the gun should move
  the charge off the lane.
