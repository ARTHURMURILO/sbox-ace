# ACE mobility port: engines, gearboxes, fuel tanks (runtime, links, wire, assets)

Date: 2026-12-23. Branch: `stable` (uncommitted worktree at time of writing).
Status: **implemented and live-verified** — offline suites green, live `AceMobilityProbe`
PASS on `packages/ace` with assets (models + loop sound), staged dual-wire probe PASS on
drivetrain, wire companion checks and damage checks verified live.

The user asked to port mobility from `experimental` to `stable` **without the experimental
inventions** — no vehicle HUD, no test car, no driver seat/`BaseChair` input, no custom
raycast `AceWheelDrive`, no `AceDrivetrainModel` clutch approximation — and with raw ACE
behaviour 1:1: all engine/gearbox/fueltank definitions, models, sounds, linking logic and
the wire surface expected of the ACE mobility system.

## What shipped (and what was deliberately left out)

| Piece | Status |
|---|---|
| 114 engine definitions (`AceEngineDatabase`) + data fields | ported, regenerated with model/sound/pitch/category/flywheel-override/transaxial |
| 151 gearbox definitions (`AceGearboxDatabase`) | ported, regenerated with the real ACE gear-table semantics + model/double-clutch/parentable |
| 50 fuel-tank sizes (`AceFuelTankDatabase`) + NoLinks/explosive metadata | ported, NoLinks fixed |
| Pure models: `AceEngineModel`, `AceFuelModel`, `AceGearboxModel`, `AceMobilityGraph` | ported from `experimental`; offline suite (now 3,402 checks) green |
| `AceEngineComponent`, `AceGearboxComponent`, `AceFuelTankComponent` | **rewritten** as ACE-faithful runtime entities (see below) |
| `AceMobilityLink` + ACE Menu RMB linking | new; engine-〉gearbox/fueltank, gearbox-〉wheel prop/gearbox, unlink, upstream rules |
| ACE Menu Mobility branch (Engines / Gearboxes / Fuel Tanks) + tool spawn kinds 4/5/6 | new |
| Wirebox companions `WireAceEngine`, `WireAceGearbox`, `WireAceFuelTank` | new |
| Wiremod Port companions `WmAceEngine`, `WmAceGearbox`, `WmAceFuelTank` + `WmAceParts` kinds | new |
| Engine loop sounds | 76 unique sources for 114 engines converted (~60.8 MB) by `mobility-assets`; see [mobility-assets.md](mobility-assets.md) |
| Models | engine 61 model groups / 114 engines, gearbox 13 / 151, fuel tank 45 / 50 already converted; `b6huge` case fixup added |
| Damage hooks | engine/fuel/gearbox get `AceInternalComponent` with ACE health formulas; engine health scales torque and shuts down at ≤2.5 %; destroyed fuel tank explodes once (`ACE_ScaledExplosion` fuel formula) and is removed |
| HUD / test car / driver seat / wheel-raycast drive | **not ported** (per request) |
| Crew-seat driver requirement / `RequiresDriver` | **not ported** (no crew seats); engines run when fuelled + Active |
| `AceDrivetrainModel` experimental clutch | **not ported** |

## Data extraction fixes (raw ACE 1:1)

The experimental extractor had several gearbox/data mistakes; all fixed in the tracked
generators (`tools/data-gen/generate_{engines,gearboxes,fueltanks}.{lua,py}`) and the data
is regenerated from `../ArmoredCombatExtended`:

- **Gear table semantics** (`acf_gearbox/init.lua`, `cl_acemenu_gui.lua`):
  - `FinalDrive` is `geartable[-1]` (the old generator hardcoded 1.0 and mis-read `[-1]` as reverse).
  - `ReverseRatio` is `geartable[-2]` for automatics (negative); CVT uses `[2] = -0.1` as gear 2 / reverse.
  - `NeutralRatio` is `geartable[0]` (1 for clutch/straight-through gearboxes; 0 normally).
  - CVT target band comes from `geartable[-3]` (min RPM) and `[-2]` (max RPM).
  - Manual gearboxes keep the upstream negative last gear (e.g. `4Gear-L-S`: 0.1/0.2/0.3/-0.1, final 0.5).
  - `DoubleClutch` and `Parentable` flags extracted (`Parentable` -> auto-shift speed reads the physical-parent body as upstream).
- **Engines**: `Model`, `Sound`, `SoundPitch`, `Category`, `FlywheelOverride`, `IsTrans`
  (`istrans`: 6 transaxial turbines use `-Right` as driveshaft direction). `iselec` is
  equivalent to `FuelType == "Electric"` in the current defs (verified 21/21).
- **Fuel tanks**: `NoLinks` now parsed from the full definition block — `Transport_Tank`,
  `Storage_Tank`, `Gas_Pump` are `NoLinks = true` (the old regex stopped at `dims` and
  always produced false). 3/50 tanks.
- Asset audit (`docs/reports/mobility-assets.md` + `assets-src/manifests/mobility-assets.json`):
  114 engines -> 61 model groups, 151 gearboxes -> 13 model groups, 50 tanks -> 45
  converted models; the only case mismatch across all refs is `models/engines/b6huge.mdl`
  -> converted `B6Huge.vmdl`, handled by `AceMobilityVisual` (verified live).
  5 fuel sizes use GMod/HL2 world props with no model in the ACE repo (Fuel_Drum,
  Jerry_Can, Transport_Tank, Storage_Tank, Gas_Pump); they stay in the data table but are
  hidden from the Fuel Tanks menu rather than shown as placeholder cubes.

## Runtime (upstream formulas)

### Engine (`AceEngineComponent : AceEntity`, `AceType "AceEngine"`)

- Properties: `EngineId`, `RequiresFuel` (default true, `ACE.EnginesRequireFuel = 1`),
  `SoundEnabled`, `FuelLinks`, `GearLinks` (both `[Property]` for AD3). Wire inputs
  `Active` (unwired default 1, upstream default input) and `Throttle` (0..100 -> 0..1).
- Runtime tick = upstream `acf_engine:CalcRPM`:
  - First usable linked tank (`Fuel > 0 && Active`) feeds fuel; consumption uses the
    previous tick's torque/RPM: petrol `Load(0.3+0.7*throttle) * FuelUse * (rpm/PeakPowerRpm) * dt / density`,
    electric `(Torque*RPM/9548.8) * FuelUse * dt` (`FuelUse = 10 * Efficiency * PeakPowerKw / 3600`;
    electric rate `4/(eff*3600)`). Fuel is drawn with `tank.Consume` (host).
  - `torque = throttle * curve(remap(RPM, idle, limit)) * PeakTorque * (RPM < limit)`,
    `PeakTorque = spec.TorqueNm * DamageTorqueMultiplier(engineType, healthRatio)`
    (`clamp(((1-torqueScale)/0.5)*(health-1)+1, torqueScale, 1)`), drag with
    `PowerbandMaxRpm` (electric: `FlywheelOverride`), then
    `RPM = clamp(RPM + torque/inertia - drag, 0, limit)` (`inertia = flywheelMass * 3.1416²`).
  - Gearboxes: `ReqTq = gb.Calc(RPM, inertia)` for each valid `GearLinks` entry;
    `torqueDiff = max(RPM-idle,0)*inertia`; `availRatio = min(torqueDiff/TotalReqTq/Boxes, 1)`;
    each `gb.Act(ReqTq*availRatio*massRatio, dt, massRatio)`; then
    `RPM -= min(torqueDiff, TotalReqTq)/inertia`. `massRatio = physMass/totalMass` using
    the verified `AceContraptionGraph` (external wheel contraptions add their mass to the
    denominator, upstream `CalcMassRatio`).
  - 10-sample smoothed RPM drives `PowerKw`, sound pitch/volume and the synced readouts:
    `RPM`, `Torque`, `Power`, `Fuel Use` (L/min), `Total Fuel`, `Has Fuel`, `Running`,
    `EngineHeat` (upstream `ACE_HeatFromEngine`: petrol 0.005 / diesel 0.003 / electric
    0.00125 / turbine 0.0025 coefficient, ambient 20 C, cool 0.25 %/tick).
  - Loop sound: event `AceAudio.SourceToEventPath(spec.Sound)`; `SoundHandle.Loopback = true`,
    `SetParent(GameObject)`; per tick `Pitch = SoundPitchValue/100` (`min(20 + smoothRpm*(pitch/100)/50, 255)`),
    `Volume = 0.25 + (0.1+0.9*(rpm/limit)^1.5)*throttle/1.5`. Stop cuts volume, unloops,
    0.25 s fade (same pattern as the missile motor loop).
  - `RequiresFuel`: when true, no usable fuel means engine stops; dry tank live test: running=False, RPM=0.
  - Internal health: optional `AceInternalComponent`; health ratio scales torque; destroyed
    or ≤2.5 % health stops the engine (ACE shock/heat self-damage is not simulated yet).
- Start: `RPM = 1.5 * idle`, `Torque = spec.TorqueNm * multiplier`, sound starts (upstream `ACFInit`).

### Gearbox (`AceGearboxComponent : AceEntity`, `AceType "AceGearbox"`)

- Properties: `GearboxId`, `EngineLinks`, `WheelLinks` (`[Property]`), `ShiftPointsCsv`
  (empty = ACE menu default 10 km/h per gear = 109.36 in/s), `ShiftScale`,
  `WheelTorqueScale`, `ReactionTorqueScale`. Synced: `Gear`, `Drive`, `GearRatio`,
  `RequestedTorque`, `InputRpm`, `InGear`.
- `Calc(inputRpm, inputInertia)`: auto-shift (`AutoShift` while Drive=1, upshift above
  `ShiftPoints[gear]*ShiftScale`, downshift below `ShiftPoints[gear-1]*ShiftScale`, Hold
  disables upshifts, shift switch time from the def; `Parentable` uses the physical parent
  body speed); ratio block (`UpdateRatio`: CVT gear 1 computed/fixed, auto reverse =
  `ReverseRatio*FinalDrive`, manual/CVT gear = `ForwardRatios[gear-1]*FinalDrive`, neutral
  = `NeutralRatio*FinalDrive`); per-wheel request:
  - wheel prop: `rpm = CalcWheel` = `(wheelAngVel - gearboxAngVel)·Right * 57.29578 / gearRatio / -6`
    (upstream `CalcWheel` with rad/s -> deg/s), `ReqTq = min(clutch, (inputRpm - rpm)*inputInertia)`
    while pushing; double-diff adds the clamped steering torque term;
  - nested gearbox: `childReq = nextBox.Calc(inputRpm*ratio, inertia/ratio)` and
    `ReqTq = min(clutch, |childReq*ratio|)`.
  - Returns `min(TotalReqTq, MaxTorqueNm)`; wheel requests cached for `Act`.
- `Act(torque, dt, massRatio)`: torque loss from internal health
  (`clamp(((1-0.4)/0.5)*(health-1)+1, 0.4, 1)`), automatic slop 0.9,
  `availTq = min(|torque|/TotalReqTq,1)/GearRatio * sign * loss * slop`, wheel torque
  `ReqTq*availTq`; nested gearboxes recurse; reaction on the gearbox body (scaled; welded
  chassis absorbs it in a real contraption).
- **Wheel drive in S&box**: upstream applies `ApplyTorqueCenter(axis * clamp(deg(-T - brake)*dt, ...))`.
  This engine build's `Rigidbody.ApplyTorque` and `PhysicsBody.ApplyTorque` are no-ops
  (live test: -3 and -300 on a free 40 kg body left `AngularVelocity` at 0,0,0, while
  setting `PhysicsBody.AngularVelocity` gave 0,-5,0). The component therefore applies the
  same ACE idea directly: `delta = -wheelTorque / estimatedWheelInertia * dt * WheelTorqueScale`
  (solid-cylinder estimate from collider size/mass), clamped to 60 % of the clutch target
  gap and ±3 rad/s per tick, wakes the body (`Sleeping = false`), then sets
  `PhysicsBody.AngularVelocity = current + Right*delta`. Brake opposes current rotation
  (scaled 8*dt). `WheelTorqueScale`/`ReactionTorqueScale` are exposed tunables.
- Wire inputs: `Gear` (manual gear / auto drive 0-1-2), `Gear Up`/`Gear Down` (rising edge),
  `Clutch`, `Brake`, `Left/Right Clutch`, `Left/Right Brake`, `CVT Ratio`, `Steer Rate`,
  `Hold Gear`, `Shift Speed Scale`. Outputs: `Ratio`, `Current Gear`, `Min/Max Target RPM`,
  `Entity`.
- Shift sound: upstream uses GMod's base `buttons/lever7.wav` (not in ACE assets); the
  converted ACE `acf_extra/tankfx/clunk.wav` is used instead (`sounds/acf_extra/tankfx/clunk.sound`).
- Link rules (`LinkWheel`): accepts wheel props (any Rigidbody non-engine/non-tank root,
  the `prop_physics` path) and nested gearboxes; rejects engines/tanks; gearbox→gearbox
  uses the upstream 0.7 driveshaft cosine (engine→gearbox uses the same rule, live angle
  0.981 for a gearbox 60 in behind the engine); wheel props are not angle-gated.
  `CheckRopes` semantics: engine unlinks a gearbox when the distance exceeds 1.5× the
  link-time distance or the driveshaft angle fails; fuel link distance 512 in.

### Fuel tank (`AceFuelTankComponent : AceEntity`, `AceType "AceFuelTank"`)

- Properties: `SizeId`, `FuelType`, `EngineLinks`, `FuelL` (`[Property, Sync]` so AD3
  keeps remaining fuel; -1 sentinel = fill to capacity on first start). `CapacityL` and
  `EmptyMassKg` come from `AceFuelMath.CapacityLitres/EmptyMassKg` (wall-thickness
  reduced inner volume, realism factor; `Capacity * LiIonED` for Electric).
- Host mass: `EmptyMassKg + fuel mass` (electric: litre-equivalent * density), applied to
  `Rigidbody.MassOverride` at start and when it changes by ≥5 kg or 12 s (upstream
  `UpdateFuelMass`).
- Inputs `Active` (default true), `Refuel Duty`; outputs `Fuel`, `Capacity`, `Leaking` (0),
  `Entity`. `Refuel Duty` transfers `(electric ? 1 : 15)/200` per tick to same-fuel,
  non-refuel-duty tanks within 400 in (upstream `RefillDistance`), with no sound yet.
- Link rules: engine fuel type must match exactly, except `Multifuel` accepts any
  non-Electric tank; `NoLinks` tanks reject links; 512 in max distance; duplicates rejected.
- Destruction: `AceInternalComponent` (`ComponentType "Fuel"`, ACE health
  `(size.Volume/264.7)*0.5`, auto-ignite); when destroyed, tank explodes once with
  `HE = (min(Fuel,Capacity)/FuelDensity)*0.01` (upstream `ACE_ScaledExplosion` fuel branch;
  live: 31.36 L Petrol -> 0.421 kg HE), using `AceCombatEffects`' HE queue/FX/audio, then
  the tank is destroyed like upstream `ACE_ScaledExplosion(self, true)`. On-damage
  probabilistic explosion/leak chance is not simulated yet.

### Linking UX (ACE Menu)

- `AceMobilityLink` mirrors upstream `linkEnts`: an engine on either side is master and
  links gearboxes/fuel tanks (tank-first or engine-first both work); otherwise the
  gearbox is master and links wheel props or nested gearboxes. Unlink with Hold-E (the
  tool's existing modifier). Engine↔engine, gearbox↔tank-as-wheel, duplicates, wrong fuel
  type, NoLinks, too-far and angle/stretch violations return upstream-style errors.
  Access checks (`AceToolkit.CanEdit`) apply to both roots.
- `AceCombatTool` spawn kinds 4 (engine), 5 (gearbox), 6 (fuel tank); builds the converted
  model, per-model collider, rigidbody with ACE weight, places on surface, clears the
  player, spawns through `AceSpawner.SpawnEnginePropWithWire/SpawnGearboxPropWithWire/
  SpawnFuelTankPropWithWire` (category `misc` = upstream `_ace_misc`), attaches the
  internal health component and wire companions.
- `AceArmorySheet` Mobility branch: Engines grouped by category (B4/B6/V8/...), Gearboxes
  grouped by category (4-Speed/Automatic/CVT/...), Fuel Tanks (45 sizes; 5 HL2-prop sizes
  hidden); detail pane shows spec stats and a Petrol/Diesel/Electric dropdown for tanks;
  clicking a leaf sets the tool's spawn kind + id.
- `AceSpawner` spawns through the normal host-authoritative path (ownership, limits,
  marker, tags, `NetworkSpawn`), so AD3 persistence and material-bank undo labels
  ("ACE Engine <id>", "ACE Gearbox <id>", "ACE Fuel Tank <size> <fuel>") apply.

## Damage integration (wired to the existing internal-component system)

- Engine: `AceInternalComponent` `ComponentType "Engine"`, `MaxHealth =
  (boxSurfaceAreaCm2/264.7) * EngineHPMult[engineType]` (petrol 0.2, diesel 0.5, turbine /
  Wankel 0.125, radial 0.3, electric 0.75), auto-ignite; health ratio scales torque and
  stops the engine at destroyed/≤2.5 % (live: 10.23 hp -> half = 55.1 Nm vs 194.6 Nm full,
  destroyed = running false / RPM 0).
- Fuel tank: `ComponentType "Fuel"`, `(volume/264.7)*0.5`, auto-ignite; destroyed ->
  fuel explosion + removal (live above).
- Gearbox: generic internal health, `(boxArea/264.7)`; health ratio feeds the `Act` loss
  (not live-damage-tested yet).
- Existing `AceGun` direct hits / HE blast / spall on non-armor props already resolve
  `AceInternalComponent` in the parent chain, so engines/tanks/gearboxes are valid targets
  without new damage code. GMod's HEAT-on-engine/fuel bonus multipliers are not
  additionally applied (the internal damage model governs).

## Verification

Offline (2026-12-23, `/tmp/offline_suites_final.log`):

| Suite | Result |
|---|---|
| `tests/mobility/run.sh` | **3402 checks, 0 failures** (pure models + new engine/gearbox/fuel data field checks: models/sounds/category, gear-table final/reverse/neutral/CVT, double-clutch/parentable, NoLinks, damage torque multiplier, sound pitch/volume formulas) |
| `tests/damage/run.sh` | 66,111 checks, 0 failures |
| `tools/golden-compare/guns/run.sh` | 5,168 checks, 0 failures |
| `tools/golden-compare/points/run.sh` | 200 checks, 0 failures |
| `python3 tools/lua-extract/verify.py` | PASS |
| `python3 tools/asset-pipeline/selftest.py --ace-root ../ArmoredCombatExtended` | SELFTEST OK |

Live:

- `AceMobilityProbe` on `packages/ace` (assets mounted): **PASS**, `probe-run` RESULT OK
  exit 0, `docs/reports/logs/ace_mobility_probe_pass.log` (editor 328613, 12.0 s, play
  0.4 s). Covers: spawn via `AceSpawner` for engine/gearbox/tank; converted models load
  (`b4med.vmdl`, `b4small.vmdl`, `linear_s.vmdl`, `fueltank_1x2x2.vmdl`,
  `fueltank_1x1x1.vmdl`, `B6Huge.vmdl` case fixup); link rules (tank-first, engine→gearbox,
  wheel→gearbox, duplicates, incompatible Diesel tank for a Petrol engine, `Transport_Tank`
  NoLinks, 900 in too-far, gearbox→tank wrong master); tank capacity 31.36 L/mass 31.47 kg;
  gear-1 ratio 0.05; idle 900 RPM with loop sound `sounds/acf_engines/b4_petrollarge.sound`
  playing; throttle 1.0 -> 1603.7 RPM, 180 Nm, 26.7 kW, 2.56 L/min, fuel 31.356 -> 31.341 L,
  heat 20.19 -> 20.83 C; linked wheel prop spins to omega -8.638 rad/s; gearbox requests up
  to 171.2 Nm; manual Gear=2 -> ratio 0.1 + shift sound `clunk.sound`; automatic upshifts
  1 -> 3 at 300 in/s; reverse Drive=2 -> gear 4, ratio -0.05; wheel unlink + second unlink
  rejection; dry tank -> running=False, RPM 0, sound stopped.
- Isolated staged run (`it_wire_dual_probe`, no model/sound assets): **PASS** drivetrain
  with assets checks skipped (`docs/reports/logs/ace_mobility_gearbox_diag6.log`, RESULT OK
  exit 0, 20.9 s). Used to isolate the Breen/deferred-compiler issues without editor
  contention.
- Wire companions live in `it_wire_dual_probe` (`docs/reports/logs/mobility_wire_probe.log`):
  `SpawnEnginePropWithWire`/`SpawnGearboxPropWithWire`/`SpawnFuelTankPropWithWire` attach
  both `WireAce*` + `WireNode` and `WmAce*` + `WmWirePart`; Wirebox Throttle 50 -> engine
  0.5, Wiremod Port Throttle 25 -> engine 0.25; Wirebox Gear 3 -> ratio 0.15, Wm Gear 1 ->
  ratio 0.05; Wirebox Refuel Duty -> tank.RefuelDuty true (Tank_1x1x1 capacity 7.8 L).
  Both adapters attached to one gearbox in the dual stage wilfully fight over inputs on
  alternating ticks (documented dual-wiremod caveat: install one; ACE already warns).
- Damage (`docs/reports/logs/mobility_damage_probe.log`): engine internal 10.23/10.23 hp
  -> half health torque 55.1 vs 194.6 Nm (ratio 0.5) -> destroyed stops engine; fuel tank
  destroyed -> `fuel explosion HE=0.421kg`, tank removed.
- Menu/tool (`docs/reports/logs/mobility_menu_tool_probe.log`,
  `docs/reports/screenshots/mobility_menu_engine.png`): ACE Menu > Mobility > Engines >
  B4 > 3.2L Flat 4 Petrol selected live (`AceArmory: selected engine '3.2-B4'`), detail
  pane renders the real spec (GenericPetrol, 198.3 kW @ 5484 rpm, 378 Nm @ 4672 rpm,
  900/6500 rpm, 0.15 kg flywheel, 210 kg, b4med model, loop sound path). Toolgun primary
  spawn for kind 4 verified on the equipped `AceCombatTool` (`AceCombatTool: spawned 'ACE
  Engine 3.2L Flat 4 Petrol' category=misc id=3.2-B4 owner=caller`, engine + wire
  companion created at the aimed ground position). The real LMB press could not be
  injected in engine 26.12.18 (`editor-ctl press attack1` returns
  `button-code-type-missing`; same harness limit noted for 26.12.17), so the RPC was
  invoked reflectively on the equipped tool instead. Gearbox/tank tool branches use the
  same pattern and spawner calls (static path verified by the probe); only engine was
  invoked through the tool itself.
- `editor-ctl check --pid 328613`: OK, 0 Code errors, 0 script diagnostics (at 15:21).

## Breen / S&box findings (for future ports)

- **Deferred-method syntax limit:** the monolithic gearbox `Calc` body compiled fine
  offline but threw `Breen.ScriptException: This syntax is not supported.` at the first
  call, caught by a surrounding try/catch. Splitting it into small methods with hoisted
  locals (no duplicate/conditional locals) compiled and ran; exact offending construct
  was not isolated. Keep large tick bodies in small helpers and keep a stage label in the
  catch message when debugging.
- **`Rigidbody.ApplyTorque` and `PhysicsBody.ApplyTorque` are no-ops** in this build
  (verified live); apply angular-velocity changes through
  `Rigidbody.PhysicsBody.AngularVelocity = ...`.
- **Sleeping bodies must be woken** (`wb.Sleeping = false`) before script-applied drive
  changes take effect (same as the experimental wheel spike finding).
- `Rigidbody.PhysicsBody.AngularVelocity` reads in rad/s; `VH` geometry world units are
  Source inches, so the upstream `deg/s / -6` conversion stays as written.
- `Simulate` rest of notes: `SoundHandle` has no `Stop()` — loop stop = Volume 0, Loopback
  false, Fadeout; `Sound.Play(event, pos)` takes no volume; `.sound` events don't have a
  loop key, so loop via `Loopback = true` + `SetParent` (the missile motor pattern).

## Menu / docs notes

- 5 fuel sizes hidden: Fuel_Drum, Jerry_Can, Transport_Tank, Storage_Tank, Gas_Pump (HL2
  props not in ACE repo assets).
- Gearbox shift audio uses the ACE clunk instead of GMod's base `buttons/lever7.wav`;
  fuel refuel/leak sounds (`ambient/energy/newspark04.wav`, `vehicles/jetski/...`) are
  GMod base sounds and not converted; refuel transfer is silent for now.
- No HUD card, no vehicle seat/driver input, no test vehicle spawn, no built-in raycast
  wheel drive (all explicitly excluded by the request). Wheels are linked props as in
  ACE's gearbox `WheelLink` path; ACF's `tire` entity class is not available in the
  reference checkout.
- Two-client mobility sync is not tested; simulation is host-authoritative with `[Sync]`
  readouts and the standard spawner/ownership path.
