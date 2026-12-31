# ACE mobility: engines, gearboxes, procedural fuel tanks, linking, ropes and sound

Date: 2026-12-23 (revision after user playtest feedback, plus radial engine loop sound
follow-up); updated **2026-12-29** for gearbox ratio sliders, in-place gearbox updates,
wire-control fixes and direction/mounting QA. Branch: `stable`. Base before the mobility
corrections: `545a781` (corrections committed in `4b8b025`); this file describes the corrected
build including the loop-sound fix and the 2026-12-29 gearbox-tune pass.

Status: **live-verified** on `packages/ace` (`AceMobilityProbe` PASS, all checks green), staged dual-wire
probe PASS (`mobility_wire_probe.log`, fails=0), damage/explosion probe, fuel-tank menu + tool
spawn/update and link-toast/rope capture, radial loop audio capture, transaxial side-link test.
2026-12-29 additions: gearbox tune live test, 5-family direction matrix, Wirebox + Wiremod Port
wire-control test and ACE Menu slider UI QA all PASS (§2.3–2.4, §6). Networking pass:
link-sync/mirror, client-audio path and spawn-health fixes verified in a single-editor host
smoke (client branches via tools; **no real two-client test**). Attachment nub correction: link
rules and rope anchors now use each model's real `driveshaft`/`input`/`driveshaftL/R`
attachments (verified across all 6 gearbox families + transaxial rule live).
Offline suites:
mobility **3,443** checks + loop-duration table, damage 66,111, guns 5,168, points 200,
lua-extract PASS, asset selftest OK.

## What the user reported after the first mobility port

1. Fuel tanks were exposed as 50 presets (`1×1×1` ...). ACE's current fuel tank is **procedural**:
   the menu offers a fuel type and an X:Y:Z size (like a Crate Config), not a preset list.
2. Linking was unusable: every attempt said "excessive driveshaft angle", nothing sensible could be
   linked, there was no in-game success/failure feedback, and there was no rope joining the two
   linkage points.
3. Engines powered on by themselves as soon as fuel was linked (no input), and there was no audible
   engine sound at all.

## 1. Procedural fuel tanks (upstream modern path)

Reference: `lua/entities/acf_fueltank/{init,cl_init}.lua` (`ACE_MakeFuelTank` scalable branch +
`ACE_FuelTankGUICreate` / `Update`), `ACE.ModelData` Box shape, `ACE.TankVolumeMul`,
`ACE.FuelDensity`, `ACE.LiIonED`.

- **Menu**: `Mobility > Fuel Tanks` is now a single config leaf (no size list), exactly like
  `Ammo > Crate Config`. It has:
  - Fuel type dropdown: **Petrol** (0.745 kg/L), **Diesel** (0.832 kg/L), **Electric** (Li-ion,
    capacity shown in kWh).
  - Tank dimensions: Length / Width / Height in inches, 5-250, 0.5 step, default 10×10×10 (Box).
  - Live stats: display name (`Petrol 1×1×1 Fuel Tank` / `1×1×1 Li-Ion Battery`, ACE's inches/10
    naming), Capacity (L, or kWh for Electric), Empty mass, Full mass, outer volume.
- **Formulas (1:1 upstream scalable branch)**:
  - outer volume = L·W·H; wall = 0.03937 in (1 mm);
  - inner volume = (L-2w)(W-2w)(H-2w); capacity = inner · 0.0163871 · TankVolumeMul(1) · 0.4774
    (Electric: × LiIonED 0.27 → kWh; the litre basis is kept for battery mass);
  - empty mass = (outer - inner) · 16.387 · 7.9/1000 kg;
  - mass = empty + fuel mass (electric: litre basis × 1.35 kg/L); full 10×10×10 Petrol =
    7.64 L / 3.03 kg empty / 8.73 kg full (live numbers match).
  - health (internal component, upstream `ACF_Activate`): `(L·W·H / 264.7) · 0.5`
    (10×10×10 → 1.89 hp; 20×20×20 → 15.11 hp).
- **Spawning** (`AceCombatTool` kind 6): builds a `fueltank_1x1x1` model scaled to the exact
  X:Y:Z box dimensions (cube fallback if the model is missing), places it on the surface, clears
  the player, spawns with `AceSpawner.SpawnFuelTankPropWithWire(root, L, W, H, fuelType, owner)`
  (category `misc`, upstream health, optional wire companions). Example live: `ACE Diesel
  2x1.5x1.2 Fuel Tank`, 20×15×12 in, 27.72 L, scale 1.93×1.43×1.19.
- **Editing an existing tank** (LMB while aiming at a tank, like updating a crate/upstream
  `acf_fueltank:Update`): `AceCombatTool.UpdateFuelTank` host RPC calls
  `AceFuelTankComponent.ApplyUpdate`: resizes and changes fuel type in place, **preserves the
  filled fraction**, recomputes capacity/mass/health-relevant volume, rescales the prop while
  keeping its bottom on the ground, and **unlinks engines when the fuel type changes**
  ("Fuel tank successfully updated. New fuel type loaded, fuel tank unlinked."). Live:
  20×15×12 Diesel → 16×10×10 Petrol, capacity 27.72 → 12.26 L, scale changed; probe verifies
  same-type resize keeps the engine link and full fill.
- Legacy preset data (`AceFuelTankData.csx`, 50 sizes) remains in the repo as upstream data /
  asset audit reference, but runtime, menu and tool no longer expose or use presets. 45 tank
  models remain in the asset tree; the procedural visual uses `fueltank_1x1x1.vmdl` scaled.
  Shapes other than Box (Wedge/Prism/Cylinder/Sphere/Cone) are not implemented; the Box shape
  is ACE's default and the one the Crate Config parity uses.
- AD3: `LengthIn`, `WidthIn`, `HeightIn`, `Shape`, `FuelType` are `[Property]` and `FuelL` is
  `[Property, Sync]`, so dupes persist dimension/type/remaining fuel.

## 2. Linking: model attachment nubs, rules, feedback, ropes

### Attachment-nub correction (this pass; supersedes the first port's made-up anchors)

The first port's rope endpoints and gearbox-output rule were **made up**: rope cubes floated at
collider centres / top-centre points, and gearbox→wheel demanded the target "beside the gearbox
on its left or right", so inline gearboxes (which output front/back) seemed to need sideways
connections and nothing sat on the visible nubs. The user's screenshots showed the gold cubes
in empty space next to the real nubs. Fixed:

- **Real Source attachments.** `AceMobilityVisual` reads the model's own attachments:
  engine `driveshaft`; gearbox `input`, `driveshaftL`, `driveshaftR`. The converted flat VMDLs
  store these as parent-bone-relative values in a Y-up frame; the axis map
  `(x, y, z) → (x, -z, y)` lands every sampled model's attachment on its visible nub (rendered
  markers: `docs/reports/screenshots/mobility_attachment_markers.png`; transaxial input on -Y,
  outputs on ±X; t5 input at one end, outputs at the other; linear outputs front/back, input on
  top). No geometry/collider anchor is used when an attachment exists; geometry is fallback only
  for placeholder models.
- **Engine -> gearbox** uses `OutPos = engine driveshaft nub`, `InPos = gearbox input nub`.
  The first gearbox-only pass kept ACE's entity-axis rule (`Forward`, or `-GetRight()` for
  transaxial), which is wrong in the converted S&box models whenever the output axis is not +X.
  The engine pass below (§2.1) replaces it with the centre→nub outward direction.
- **Gearbox -> wheel prop / nested gearbox** now selects a real output nub and points at its
  outward direction. `GearboxOutputWorlds` gives `driveshaftR`/`driveshaftL`; each outward
  direction is the horizontal (gearbox-local XY) vector from the model-bounds centre to that
  nub; `TryGetGearboxOutputForTarget` picks the output whose outward direction best matches the
  target. Target anchor is the nested gearbox `input` nub, or a wheel prop's **origin**
  (upstream `InPos = vector_origin`, not its collider centre). The rule is then
  `(targetAnchor - chosenOutputNub).normalized · outward >= 0.7`: the target must sit **in front
  of that nub** within 45°, not beside the gearbox. Rejection text now says "Place the wheel
  prop in front of one of this gearbox's output nubs (front/back for inline gearboxes, side for
  T5/flywheel), within 45°." (nested gearbox variant says target gearbox input).
- **Per-family live results** (`docs/reports/logs/mobility_nub_rules.log`; engine 3.2-B4,
  6 gearbox models, wheels 38 in along +X/-X/+Y/-Y):
  - `linear_s`, `linear_m`, `linear_l` (4Gear-L-S/M/L): outputs R/L at model x = +8/-9.6,
    +12/-14.4, +20/-24 in, z = 3.2/4.8/8 in; input on top (z = 11.6/17.4/29). Front(+X) and
    back(-X) wheels **link** (angle 0.997, rope 28.1 in); both side wheels **rejected**.
  - `transaxial_s` (4Gear-T-S): outputs front/back (±8 in, z 3.2), input on -Y side (-8 in);
    front/back link, sides rejected.
  - `t5small` (4Gear-ST-S): both outputs at +Y 20 in, input at the -Y end (origin); +Y wheel
    links, front/back/-Y rejected.
  - `flywheelclutchs` (Clutch-S-S): outputs at +Y 3 in, input at origin; +Y wheel links, all
    other directions rejected.
  All six models' engine/gearbox anchors matched the expected attachment positions exactly
  (`anchors=OK`).
- **Fuel-tank links have no rope** (upstream ACE only ropes drivetrain links; the old
  engine→tank rope and its upper-centre anchor were made up). Drivetrain ropes only:
  engine `driveshaft` nub → gearbox `input` nub; chosen gearbox output nub → wheel origin /
  nested `input` nub. Live probe now reports 4 ropes for its 4 drivetrain links (was 7 with the
  three fuel links); the sync smoke reports 2 (tank link + engine→gearbox + gearbox→wheel).
- Screenshot of the corrected links: `docs/reports/screenshots/mobility_nub_links.png`
  (b4med rear driveshaft nub → linear_s top input nub; linear_s back output nub → wheel origin;
  no tank rope; no floating cubes).

### 2.1 Engine nubs per family (follow-up from user screenshots)

The gearbox fix used one axis map `(x,-z,y)` for every attachment. User screenshots showed that
leaves several **engine** nubs sideways in mid-air (V12/V8/V4 cubes floating beside the engine,
inline L2–L6 cubes at the bottom/side, turbine nub on the wrong side) and several engines
connecting in the wrong direction (radial/AGT sideways, rotary to its right). Marker-cube renders
plus Source attachment/bounds data give per-family corrections, all in
`AceMobilityVisual.AttachmentModelPos` (driveshaft only; gearbox attachments unchanged):

- **Inline + V4/V8/V12 authored raw `(0, a, -b)`** (`inline2s/3*/4*/5*/6*`, `v4m/s`, `v8l/m/s`,
  `v12l/lbig/m/s`): the gearbox map put the nub at `(0, b, a)` — `b` inches out to the side in
  mid-air. Correct flywheel position is **`(raw.z, 0, raw.y) = (-b, 0, a)`** on the -X axis
  (e.g. inline6l `(-30,0,11)`, v12l `(-34,0,7.3)`, v8l `(-25.6,0,7.4)`, inline2s `(-6,0,4)`).
  Verified: nub exactly at those coordinates; gearbox beyond the rear nub links, opposite side
  rejected (12-model matrix in `mobility_transaxial_link.log`).
- **Turbine (`turbine_s/m/l`, incl. transaxial) authored raw `(a,0,0)`**: visible side nub is on
  the **-X face** — flip x: `(-a,0,0)` (turbine_s `(-7.5,0,0)`). Marker render shows the green
  candidate on the casing side protrusion; the old +X cube sat on the opposite side.
- **Kept on the default `(x,-z,y)` map** (verified on-nub): radial (`(0,12,0)` hub centre for
  radial7l — user screenshot shows the cube already centred; only the direction was wrong),
  gasturbine/AGT (`(0,21,0)` end face for gasturbine_s), V10 (`(-33,0,7.2)` rear face), V6
  (near-origin), and all origin attachments (B4/B6/1-cyl/e-motors/V-twin/wankel `(0,0,0)`).
- **Engine output direction** is now the horizontal **model-centre → nub** vector (same form as
  the gearbox output rule): `(gearboxInputNub - engineDriveshaftNub) · outward >= 0.7`, i.e. the
  gearbox must sit **in front of the engine's driveshaft nub**. This fixes radial (+Y face),
  AGT/gasturbine (+Y end), rotary/wankel (axis along Y; nub at origin end, outward -Y), turbine
  side nub (-X), and inline/V rear flywheels (-X) in one rule. Fallback to ACE's
  Forward/`-GetRight` axes only when the nub sits at the model centre. Note this supersedes the
  ACE Forward vs transaxial `-GetRight` split: in the converted models both turbine variants
  share the side/end nub, and the user-facing rule is "in front of the nub". Live:
  `Turbine-Small-Trans` (turbine_s) links beyond -X, rejects +X/-Y; normal `Turbine-Small`
  (gasturbine_s) links beyond the +Y end, rejects -Y/-X (`mobility_transaxial_link.log`).
- Screenshot: `docs/reports/screenshots/mobility_engine_nubs.png` (inline6l flywheel rope +
  radial hub rope; no sideways floating cubes).

### 2.2 Wheel props must be plain props — S&box Wheel/Motor tools rejected (Steam Workshop report, 2026-12-24)

A Workshop commenter reported: 0.8L I2 diesel → 4-speed manual transaxle → an "S&box wheel",
then an "S&box motor": both links accepted, but in gear no power and the engine refused to
rev above idle even with the contraption lifted off the ground. Reproduced on the exact rig
(static welded chassis, engine + Diesel tank + `4Gear-T-S`, gear 1; `mobility_comment_rig.log`):

| Target at the transaxle -X output | Engine (full throttle) | Wheel / target omega | Result |
|---|---|---|---|
| C1 plain free wheel prop | 500 → **2950 rpm** | 0 → **15.45 rad/s** | works as intended |
| C2 S&box Wheel-tool prefab, aligned with gearbox Right | 500 → **2950 rpm** | 0 → **15.45 rad/s** | works only while aligned |
| C3 same Wheel prefab rotated 90° (WheelJoint axle misaligned) | **pinned at idle 500** | ~0 about gearbox axis | wheel joint blocks drive; request stays 640 |
| C4 S&box Motor-tool prop (HingeJoint + MotorEntity, inactive) | **pinned at idle 500** | ~1.8 rad/s on its own axis, 0 about gearbox | request stays 639 |

- **Root cause:** ACE gearboxes drive a linked prop by writing angular velocity about the
  gearbox `Right` axis and read wheel RPM about that same axis (`CalcWheel`). (Since the
  2026-12-31 wheel-axle fix in §2.5, both use the wheel's rolling axle instead.) S&box's Wheel tool
  puts `WheelJoint` + `WheelEntity` on its prefab (spinning on the joint's axle, with
  suspension/steering); the Motor tool puts `HingeJoint` + `MotorEntity` on a hinge prop. If
  the wheel's axle doesn't match the gearbox Right axis (very common; the wheel prefab is
  rotated by the tool) or the motor hinge holds it, the wheel does not turn about the gearbox
  axis → `WheelRpm` stays 0 → request `(InputRpm - 0) * InputInertia` stays high → the ACE
  split `min(TorqueDiff, TotalReq)/Inertia` eats every bit of idle torque, so the engine sits
  at idle and no power appears at the wheels. Linking both targets leaves at least one stalled
  target; it is not an engine or gearbox calculation bug (C1/C2 rev to 2950).
- **Fix:** `AceGearboxComponent.LinkWheel` now rejects targets carrying S&box Wheel/Motor tool
  components via `AceMobilityLink.SboxToolDriveKind`: `WheelJoint`/`WheelEntity` anywhere in
  the target subtree, or `MotorEntity` on the target / on a scene joint whose Body or anchor
  is the target (covers both Motor-tool props). The link fails with a concrete notice:
  *"That wheel is driven by S&box's Wheel tool (WheelJoint/WheelEntity). ACE gearboxes drive
  plain wheel props — remove the S&box Wheel tool and link a normal prop instead."* (motor
  variant names the Motor tool). Plain props still link and drive.
- **Live evidence:** `docs/reports/logs/mobility_sbox_tool_reject.log` — plain wheel accepted &
  drove (2950 rpm, 15.45 rad/s); Wheel-tool prefab, Motor-tool prop and Motor-tool base all
  rejected with the tool-specific message; `WheelLinks=0`. Breen note: `Object.GetType()` is
  unavailable in `.csx` scripts (throws `ScriptException`), so detection uses `is` / generic
  component lookups, not type-name reflection.
- **Guidance (README/workshop; updated 2026-12-31):** wheels must be plain physics props; their
  rolling axle (snapped to the wheel's nearest local X/Y/Z axis from the engine/root lateral
  axis) is the drive axle, so a T-shaped differential or transaxial gearbox may be mounted
  stem-to-gearbox with the wheels on its lateral outputs (§2.5). Weld engine/gearbox to the
  chassis if you want it to stay oriented.
  An engine sitting at idle in gear means the linked wheel is blocked/held/jointed and not
  turning; a small clutch can also slip behind a big engine (fit a bigger clutch/gearbox).

### 2.3 Gearbox ratio tuning, in-place update and wire control (2026-12-29)

Steam Workshop comment: *"Is it possible to change gear ratios in gearboxes? I cant find any
sliders or smth"*. Upstream ACE Menu (`../ArmoredCombatExtended/lua/entities/acf_gearbox/cl_init.lua`:
`ACE_GearboxGUICreate` / `ACE_GearsSlider`) exposes non-CVT gear ratios, automatic reverse
ratio, final drive and (automatic) shift-point sliders; CVT gets reverse, Min/Max target RPM
and final drive. Our port previously generated static gearbox specs with no sliders.

**Implemented**

- **Tune model (`AceGearboxTune` in `AceGearboxModel.csx`):** canonical CSV
  `final=<v>;gears=<g1,g2,...>;reverse=<v>;cvtmin=<v>;cvtmax=<v>`. Empty/malformed values fall
  back to spec defaults; ratios/final/reverse clamp to the upstream slider range **-2..2**;
  CVT target RPM clamps to **1..20000** and keeps `max >= min + 100` (a `max` dragged below
  `min` is raised to `min+100`, not reset). `FromSpec` copies the spec ratio array explicitly
  (Breen cannot call `Double[].Clone()`). `UpdateRatio` takes the tune for forward, reverse,
  final-drive and CVT band math.
- **Component (`AceGearboxComponent`):** `[Property, Sync] string GearTuneCsv` (empty =
  defaults; canonicalized/clamped back onto the property); parsed over the spec on init,
  `Calc`, fixed update, `ApplyRatio`/`RatioForGear` and when read by wire adapters.
  `ApplyGearboxUpdate(newGearboxId, tuneCsv, out message)` mirrors upstream
  `acf_gearbox:Update`: it accepts a new id only when the **model path is the same**, resets
  the gear state to gear 1/neutral, updates rigidbody mass, and preserves `EngineLinks`,
  `WheelLinks`, health and all wire companions. Messages: `"Gearbox ratios updated."`,
  `"Gearbox updated: <Name>."`, or `"The new gearbox must have the same model!"`.
- **Spawner/tool:** `SpawnGearboxProp/WithWire(..., tuneCsv)` overloads set the tune at spawn;
  `AceCombatTool` carries `GearboxTuneCsv` and `AimedGearbox`. With kind 5 aimed at an
  existing gearbox, the action label becomes **Update gearbox** and LMB calls the new
  `[Rpc.Host(NetFlags.OwnerOnly)] UpdateGearbox(...)` (access/range-checked, FireToolAction/
  notification/post-hook) instead of spawning. Plain spawns still add `WireAceGearbox` +
  `WmAceGearbox` companions.
- **ACE Menu sliders (`AceArmorySheet`):** selecting a gearbox shows a **Gearbox tune**
  block below the stats:
  - manual/automatic: `Gear 1..N ratio` (manual 4-speed's gear 4 is the negative reverse
    ratio, e.g. `-0.1`), automatic `Reverse ratio (gear N+1)`, `Final drive`;
  - CVT: `Reverse ratio`, `Min target RPM`, `Max target RPM`, `Final drive`.
  Ranges: ratios/final drive -2..2 step 0.01; RPM 1..20000 step 50. Slider readouts use
  decimals (not the legacy integer slider formatter); the live stats (`Ratios`, `Final drive`,
  `Reverse`, `CVT target`) update with the sliders; values are cached per gearbox id while
  browsing; after clamping/coupling `SyncGearSliders` pushes the canonical values back into
  every slider handle/readout (e.g. CVT min/max). The description/notes explain negative
  ratios, final drive, LMB spawn/update and RMB linking.
- **Wirebox + Wiremod Port (important):** both companions (`WireAceGearbox` and
  `WmAceGearbox`) drive the same component, so `Gear`, `Gear Up/Down`, `Clutch`, `Brake`,
  `CVT Ratio`, `Steer Rate`, `Hold Gear`, `Shift Speed Scale` all act on tuned ratios.
  Outputs `Ratio` / `Current Gear` report live ratios; **fixed this pass:** `ChangeDrive` uses
  the tuned reverse ratio/final drive immediately, and `Min Target RPM` / `Max Target RPM`
  now report the tuned CVT band via `EffectiveCvtMinRpm`/`EffectiveCvtMaxRpm` (falling back
  to spec) instead of always reporting spec defaults. In-place update keeps both adapters,
  their input/probe state (e.g. a held `Gear=2` re-applies reverse after the reset) and
  refreshes outputs on the next poll/fixed tick. Added probe helpers `ProbeOutputNumber` to
  both adapters for wire-output QA.
- **Not ported yet:** automatic shift-point sliders / unit dropdown / generator, the CVT
  "Invert Final drive" button, changing a gearbox's gear count (same-model rule keeps the
  ratio array length). Floating-point slider readouts keep up to 2 decimals (`0.##`).

**Follow-up (same day):** all numeric slider readouts across ACE Menu and Armor Properties (including the gearbox sliders here) are now click-to-edit: click a number, type an exact value, Enter/click away applies and the handle/stats follow. See `docs/reports/ui-editable-readouts.md`.

**Evidence:** `mobility_gearbox_tune.log` (tuned spawn + links + drive + shift, same-id
update, same-model `4Gear-LD-S` swap, different-model rejection, clamp canonical CSV, tuned
CVT), `mobility_gearbox_wire.log` (Wirebox + Wiremod Port auto reverse, Gear Up/Down pulses,
update keeping companions, CVT band outputs + `Calc`), `mobility_gearbox_tune_ui.log` with
screenshots `mobility_gearbox_sliders.png` (manual) and `mobility_gearbox_cvt_sliders.png`
(CVT), and `mobility_gearbox_probe.log` (`AceMobilityProbe` RESULT OK).

### 2.4 Gearbox output direction / mounting QA and comment answers (2026-12-29)

A Workshop commenter (`memes4life034`, 24 Dec) reported that straight and transaxial gearboxes
"neither worked" after an investigation with Claude, which suspected they turned the wrong
direction; they had not tested other gearbox families. Live matrix on all five families
(3.2-B4 petrol engine, static welded chassis, one plain free wheel placed at a valid output
nub, full throttle; script `/tmp/gearbox_dir_test.cs`, log `mobility_gearbox_direction.log`):

| Family / test id | Output nub (world, +X right) | Forward | Reverse | Result |
|---|---|---|---|---|
| Inline `4Gear-L-S` | `(8, 0, 3.2)` front/back | ratio 0.05, `omega.Right=-19.27`, bottom vX `-6.36` | gear 4, ratio -0.05, `omega.Right=+13.41` | rolls +X forward; reverse flips |
| Transaxial `4Gear-T-S` | `(8, 0, 3.2)` front/back | ratio 0.05, `omega.Right=-19.27`, bottom vX `-6.36` | gear 4, ratio -0.05, `omega.Right=+13.75` | same; no sign bug |
| Straight/T5 `4Gear-ST-S` | `(0, 20, 0)` +Y | ratio 0.10, `omega.Right=-38.45`, bottom vX `-12.70` | gear 4, ratio -0.10, `omega.Right=+22.97` | same when mounted on its intended axis |
| Clutch `Clutch-S-S` | `(0, 3, 0)` +Y | ratio 1, `omega.Right=-39.27` (S&box cap), bottom vX `-12.97` | n/a (pass-through, no reverse gear) | forward drive; no reverse ratio |
| Automatic `3Gear-A-L-S` | `(8, 0, 3.2)` front/back | ratio 0.05, `omega.Right=-19.27`, bottom vX `-6.36` | Drive=2, gear 4, ratio -0.05, `omega.Right=+13.41` | forward/reverse OK |

**Conclusion (mounting note updated 2026-12-31; see §2.5):** there is no per-family
sign/direction bug in the gearbox math. The straight/T5
(`t5small`) and flywheel/clutch models have their output nubs on **+Y**, which is parallel to
the gearbox's torque/Right axis; they are intended to be mounted **transverse** with their
wheel axle coaxial with +Y. Inline/transaxial outputs point front/back. Rotating a straight
or transaxial gearbox 90° to "point it rearward" turns its torque axis along the chassis
instead of across it, so wheels linked after the rotation spin on the wrong axis or are
blocked — which matches the reported Claude-assisted failure. That last sentence described the
old gearbox-Right axis code: as of the 2026-12-31 wheel-axle fix (§2.5), a T-shaped
differential or transaxial gearbox mounted stem-to-gearbox drives the wheels about their
lateral rolling axle instead. The earlier plain-prop rule
(§2.2) still applies: S&box Wheel/Motor-tool targets are rejected; use plain wheel props.
If a build still fails, ask the tester for the exact gearbox id/model and a screenshot of the
mount and wheel position/axis.

The full comment investigation (all five comments, including the friend/video requests and
the separate-branch/raycast-suspension question) is in
`docs/reports/workshop-comments-2026-12-29.md` with paste-ready replies.

### 2.5 Wheel torque axis and T-shaped differentials (2026-12-31)

A Workshop commenter (Ballsack Dribling) reported that Engine -> Gearbox -> T-shaped
Differential -> Wheels cambered the wheels into their suspension and stalled the engine at
idle. Live-reproduced and fixed; full write-up and reply draft are in
[`workshop-comments-2026-12-31.md`](workshop-comments-2026-12-31.md).

- **Root cause:** the drive axis was the gearbox/differential's own `WorldRotation.Right` in
  both `CalcWheel` and `ActWheel` (and reaction torque). The converted `linear_*` /
  `transaxial_*` models render in their **bind pose**, which is yawed 90° from ACE/GMod's
  runtime `idle` pose: in the port's attachment map `driveshaftR/L` are on local ±X and
  `input` is on local −Y (`transaxial_s`: R `(8,0,3.2)`, L `(-8,0,3.2)`, input `(0,-8,3.2)`).
  Mounting a T differential stem-to-gearbox rotates it 90°, so its `Right` points down the
  chassis while the wheels sit left/right with lateral axles. Torque around `Right` rolled
  the wheels sideways; the hinges held them, `CalcWheel` read 0, the request stayed high and
  the engine pinned near idle. The nested gearbox inertia/request math matches upstream.
- **Fix (`AceGearboxComponent`):** a root gearbox uses the linked engine's `Right` as the
  lateral drive reference (falling back to its own `Right` without an engine); nested
  gearboxes inherit that reference. Each linked wheel's drive axis is the reference snapped
  to the wheel's nearest local X/Y/Z axis, signed to agree with it. `CalcWheel`, `ActWheel`
  (torque, clutch target, brake) and the reaction torque use that wheel axle. This mirrors
  ACF-3's wheel-owned axis work (PR #694 wheel's own Right, PR #702 snap to wheel-local axis)
  while using the engine/root reference so the bind-frame T model cannot pick its fore-aft
  `Right`. Mirrored wheels (180° yaw) now spin the same way.
- **Evidence:** new `AceDifferentialAxisProbe` (Engine 3.2-B4 -> 4Gear-L-S -> 1Gear-T-S stem
  to gearbox -> two plain wheels hinged to the frozen differential about the lateral axle):
  old code FAILED with engine 1059.1 rpm at full throttle, wheels `(0,0,0)`, diff request
  3484.3 Nm; fixed code PASSED with engine 2807.3 rpm, both wheels `(0, 3.5782, 0)` (one
  mirrored), drift 0 in, 2 links. `AceMobilityProbe` still PASSED with the old inline values
  (rpm 958.1, wheelOmega -5.174). Logs:
  `docs/reports/logs/ace_diff_axis_probe_before.log`,
  `ace_diff_axis_probe_after.log`, `mobility_wheel_axis_regression.log`.
- **Guidance:** wheel props are driven about their rolling axle as long as that axle is
  closest to one of their local X/Y/Z axes; mount the wheel so its rolling axle is lateral.
  T-shaped differentials (`1Gear-T-*`, `1Gear-TD-*`, `DoubleDiff-T-*`) and transaxial
  gearboxes work mounted stem-to-gearbox. Inline/straight/clutch layouts with engine,
  gearbox and wheel aligned as before produce the same world axis and unchanged behavior.
- **Remaining limits:** 90° local-axis snap (no per-wheel override UI yet); `WheelSide` still
  classifies left/right by gearbox-local Y, so left/right clutch/brake and DoubleDiff steering
  may not split a transverse T differential's two outputs (plain differential drive is
  unaffected); reaction torque is still applied to the gearbox body rather than the physical
  parent; the test rig uses cube wheels on hinges, not a real tire/suspension model; no
  two-client wheel-torque run.

### Angle / distance rules (host-authoritative, attachment-based)

- **Engine -> gearbox**: `(gearboxInputNub - engineDriveshaftNub)·outward >= 0.7` where outward
  is the horizontal centre→driveshaft-nub direction (per §2.1; ACE Forward/`-GetRight` fallback
  only for centre nubs). Error: "Cannot link due to excessive driveshaft angle! Place the gearbox
  input nub behind the engine's driveshaft nub along its output direction (or on a transaxial
  turbine's side output), within 45°."
- **Gearbox -> wheel prop / nested gearbox**: choose `driveshaftR/L` by horizontal outward
  direction; require target anchor in front of the chosen nub (cos >= 0.7). Wheel props are
  angle-checked like upstream (the first port skipped this). Rejection text above.
- Other upstream rules unchanged: duplicate/double-link, engine↔engine, gearbox→tank, wrong
  fuel type (Multifuel accepts non-Electric), 512 in fuel max distance, rope stretch (>1.5×
  attachment distance, links re-checked every 0.5 s) and angle re-validation for engine→gearbox
  and gearbox→target.
- Engine↔tank link has no angle rule (upstream); distance 512 in, same fuel type, no rope.

### Feedback (success and failure, including single-player/host)

- New `AceNotify` helper uses the parent Sandbox gamemode's `Notices` panel: local host/single-
  player gets `Notices.AddNotice` (the previous code only called `Notices.SendNotice` when
  `Rpc.Caller != null`, so single-player saw nothing); remote callers get the RPC notice.
- `AceCombatTool.RequestLink` is now `[Rpc.Host(NetFlags.OwnerOnly)]` so a client's RMB link
  request actually reaches the host (previously the client failed with "not host").
  Authorisation runs host-side: `AceMobilityLink.Link/Unlink` calls `AceToolkit.CanEdit` on both
  roots (Sandbox `OwnableExtensions.HasAccess`), and the networking pass added
  `AceToolkit.CallerCanReach` (remote callers must have a live player within 1024 in of both
  endpoints; host/local exempt) to both `RequestLink` and `UpdateFuelTank`. Note the game's
  default `sandbox.ownership.checks=false` lets `HasAccess` pass for everyone, so the range check
  is the practical guard on default servers; full permission/team policy is not implemented.
- Tool feedback:
  - selecting a part: "Selected engine 3.2-B4. RMB a target to link (hold E to unlink, R to
    clear)."
  - success: "Linked: engine 3.2-B4 ↔ gearbox 4Gear-L-S." / "… ↔ fuel tank Petrol 2x2x2 Fuel
    Tank." / "prop DemoWheel ↔ gearbox 4Gear-L-S." (unlink: "Unlinked: …");
  - failure: "Link failed: <upstream reason + placement hint>" in red;
  - clear/Selection: "Link selection cleared." / "Aim at an ACE part (or a wheel prop) and RMB
    to select it."
  - Console logs keep the full pair/reason too.
- Live screenshot (`docs/reports/screenshots/mobility_links_ropes.png`) shows three green link
  notices, one red rejection with the behind-45° hint, ropes and endpoint markers. That capture
  predates the attachment-nub correction (its cubes sit at the old made-up anchors and include
  the old tank rope); the corrected endpoints are in `mobility_nub_links.png`.

### Rope visuals (`AceMobilityRopeSystem`)

- A per-scene `GameObjectSystem` rebuilds rope visuals every frame from the live link lists
  (presentation only: `NotSaved | NotNetworked`, no colliders/physics) so ropes follow moving
  props and disappear on unlink, stretch, angle violation, destruction or tank fuel-type
  change.
- Each rope is a thin dark cable (2 sagging segments, 1.0-1.7 in thick) between two warm amber
  endpoint markers sitting on the model attachments (`AceMobilityVisual`):
  - engine output → engine `driveshaft` nub;
  - gearbox input / target nested gearbox → gearbox `input` nub;
  - gearbox output → chosen `driveshaftL` or `driveshaftR` nub (rope and angle rule agree);
  - wheel prop → prop origin (centre of the wheel prop);
  - fuel tank → no rope (upstream has no fuel-link rope).
- Rope count is exposed for probes; live probe sees 4 ropes for its 4 drivetrain links (tank
  links excluded); `mobility_sync_smoke.log` sees 2; screenshots `mobility_nub_links.png` +
  `mobility_attachment_markers.png`.
- Upstream `ace_mobility_rope_links` defaults to 1; ropes are always on here (no convar).
  The rope system runs on every peer. Link lists are mirrored to clients by the networking
  pass below, so client ropes are expected to appear; end-to-end two-client rendering is not
  verified (see §4).

## 3. Engine start state and sound

### Off until an Active input (upstream `acf_engine`)

- `AceEngineComponent.Active` now defaults **false** (upstream `Initialize`: `self.Active =
  false`). Linking fuel alone does nothing: no start, no RPM, no sound.
- Only `TriggerActiveInput(true)` (upstream `TriggerInput("Active", value > 0)`) starts it, and
  only when it has usable linked fuel (`RequiresFuel` true) - otherwise the request is refused
  (`LastStartRefused = "no usable linked fuel"`, "Active input ignored" log). Upstream warns the
  owner to fuel/activate in the right order.
- Dry tank: when fuel runs out, the engine stops, clears `Active` (upstream `TriggerInput
  ("Active", 0)` inside CalcRPM) and the loop stops. Refuelling alone does **not** restart it;
  a fresh Active signal is required. Live probe covers: off after fuel link → Active starts →
  dry stop clears Active → Active requested while dry refused → refill stays off → Active
  starts → Active off stops.
- Destroyed/low-health (≤2.5%) also clears Active and stops (upstream health branch).
- Wire companions updated to upstream **edge-triggered** semantics: `WireAceEngine` and
  `WmAceEngine` poll `Active` and call `TriggerActiveInput` once per value change (and once for
  the first wired value); unwired engines stay off. A wire held at 1 through a dry-out/refill
  will not auto-restart (must toggle 0→1), matching upstream; a refused start while fuel is
  missing also does not retry until the wire changes. `Throttle` remains a live 0-100 poll.
  Old "unwired default 1" behaviour and the adapters writing `engine.Active` directly every
  tick are gone.

### Audible loop sound: two bugs, then the radial "looping is a little off" fix

1. **No sound at all (first port):** `SoundHandle.Loopback` is not loop playback - S&box
   documents it as the local voice-loopback filter ("won't be played unless voice_loopback is
   1"). The first port (and the existing missile motor) set `Loopback = true`, muting the loop.
   Removed; playback is a normal positional `Sound.Play(event, pos, 0.5f)` handle parented to
   the prop; pitch = ACE `SoundPitchValue / 100` (GMod 20..255 percent mapped to S&box
   multiplier); volume = ACE's formula unchanged.
2. **Radial loop "a little off" (reported after 4b8b025):** restarting the clip when
   `SoundHandle.Finished` fired left an audible hole every loop. Reconstructed by recording the
   game output via PipeWire (`pw-record --target sink-sunshine-stereo.monitor`) with a 24.0-R7
   radial engine (sound `r7_petrollarge.wav`, 1.421 s - the shortest common radial clip):
   - baseline RMS envelope (11.3 s capture): 25 ten-ms windows below 40% of the local median,
     clustered at 5.57-5.63 s, 7.59-7.66 s and 9.20-9.28 s (the loop restarts); RMS fell from
     ~0.06-0.08 to 0.011-0.015 for ~150-250 ms each time (lowest 50 ms RMS 0.013 vs 0.074
     median, 17%). At idle pitch 0.35 the 1.42 s clip loops every 4.06 s; at full RPM pitch
     0.90 every 1.58 s - periodic dropouts, not a seam click.
   - `SoundHandle.Loopback` was already removed; the remaining problem was purely the
     restart-on-finished loop strategy.
3. **Why not native audio-engine loop:** `SoundFile.FromWav(loop:true)` + `Sound.PlayFile`
   loops natively and was verified in a Roslyn diagnostic (Time wraps at 1.421 s, 0 gaps;
   capture: 0 low windows, min 50 ms RMS 0.042 vs 0.061 med). But gameplay scripts are compiled
   by Breen, whose binder rejects `SoundFile.FromWav/FromPcm` because they take
   `Span<byte>` (`Call 'FromWav' is unavailable on SoundFile ... (String, Span`1, Boolean)`),
   and `SoundFile.LoadAsync` + `PlayFile` on the compiled resource does not loop (finishes at
   4.4 s at pitch 0.35). So the fix uses the event handle and loops it by **seeking
   `SoundHandle.Time` back to 0** before the clip ends.
4. **Final loop (AceLoopSound.csx + AceEngineComponent):**
   - `AceLoopSound` holds the source clip durations (76 engine WAVs + 4 missile motor WAVs,
     frames/rate) and plays/configures the event handle; `AceEngineComponent.UpdateSound`
     compares `Sound.Time` against `duration - margin` and sets `Sound.Time = 0` (max one seek
     per 0.15 s). No `Sound.Play` restart; no silence.
   - Margin is a real-time guard of 0.15 s at the current pitch, clamped to 0.05 s..12% of the
     clip, widened after a tick hitch (`dt > 0.035 s`). For 24.0-R7: 0.0525 s source at idle
     pitch 0.35 (3.7% of the clip) and 0.135 s at full pitch 0.90 (9.5%). The clipped last
     samples of `r7_petrollarge.wav` are cut off by this guard too.
   - `StopSound` now calls `SoundHandle.Stop(0.2 s)` fade (a playing/looped handle must be
     stopped, not merely Volume=0'd).
   - Missile motor loop (`AceMissile`) uses the same helper and seek loop; `AceMissileProbe`
     PASS after the change (motor loop not auditioned by ear, but no sound errors and the
     helper/table cover MotorSmall/Medium/Large 14.0/11.03/6.0 s).
5. **After-fix radial capture (same script, 12.5 s):** console reports idle pitch 0.385,
   dur=1.421, seeks=0, restarts=0; half pitch 0.753 seeks=1 restarts=0; full pitch 0.90
   seeks=3 restarts=0; no fallback warnings. RMS analysis: **0 low-energy windows** (vs 25),
   **0 quiet windows** after onset (vs dips to 0.011-0.015), lowest 50 ms RMS 0.032 vs 0.063
   median (50%, normal idle trough), continuous RMS across the three Time-seek wraps;
   Active-off fades in ~0.2 s. Standalone seek test cut at 1.10/1.25/1.38 s also gave 0 low
   windows and no click spikes. Full measurements/commands: `docs/reports/logs/radial_engine_loop_fix.log`.
6. Live probe: the 1.26 s Turbine-Small loop now reports `seeking loop` fields - `seekLoop=True,
   dur=1.262, seeks=1, attempts=1, restarts=0, loopback=False` (probe starts that engine after
   the scene-load stall window so it measures steady-state wrapping). `AceMobilityProbe` PASS
   twice in a row; main engine loop check uses `SoundSeekLoop`, duration and no error.

## 4. Multiplayer sync and client presentation (networking pass)

Goal: close the "host-only mobility" gaps identified before releasing a stable build. **All
checks in this section are single-editor host smoke checks; no real second client has been run**
(see §7). No gameplay simulation logic moved off the host: engines/gearboxes/tanks stay
host-authoritative and still replicate readouts via `[Sync]`.

### 4.1 What is synced / mirrored

- **Link state (host → clients):** the authoritative lists (`engine.FuelLinks/GearLinks`,
  `gearbox.EngineLinks/WheelLinks`, `tank.EngineLinks`) stay `[Property]` on the host. A new
  scene system `AceMobilityLinkSyncSystem` scans all host lists every 0.15 s, tracks edge keys
  (`kind: 0 engine→fuel tank, 1 engine→gearbox, 2 gearbox→wheel/nested gearbox`), diffs against
  the last set, and broadcasts additions/removals through
  `AceEngineComponent.RpcMobilityLinkMirror` (`[Rpc.Broadcast(NetFlags.HostOnly | NetFlags.Reliable)]`).
  When a remote client count appears (or increases), the host re-sends every current edge;
  singleplayer sends no RPC at all. This observes the lists rather than hooking call sites, so
  tool links/unlinks, automatic stretch/angle unlinks and AD3-pasted links are all covered.
  Clients run `AceMobilityLink.ApplyMirroredEdge` → `MirrorEdgeLists`, which updates the same
  lists (idempotent add/remove, no validation, no physics) and ignores the host. Invalid/
  destroyed endpoints are skipped on removal; clients simply keep a stale invalid reference
  that the rope renderer ignores.
- **Client ropes:** `AceMobilityRopeSystem` already runs on every peer and builds from those
  lists. With mirrored lists, client link cables/markers should render; the host smoke only
  covers the mirror list helper + host ropes=3 (the actual client-side rope cost/render is
  untested).
- **Client audio:** new `AceMobilityClientAudioSystem` (GameObjectSystem, StartUpdate 265)
  runs on non-host peers only. It reads synced `Running`, `SoundEnabled`, `EngineId`,
  `FlywheelRpm`, `Throttle`, `Gear`, resolves the engine spec from `EngineId`, and:
  - drives an engine loop via the same `AceLoopSound` event/Time-seek helpers as the host
    (pitch/volume from synced RPM/Throttle with local smoothing; 0.15 s real-time seek guard;
    falls back to a fresh handle if a clip ends; stops with a 0.2 s fade when Running=false);
  - plays ACE's shift `clunk` edge-triggered on synced `Gear` changes (0.12 s rate limit);
  - does not run on the host, so the host's verified audio path is unchanged and there is no
    double playback there.
  Missile motor audio remains host-only (the missile component exposes no synced flight state
  to drive a client loop); vehicle/explosion FX on clients remain outside this pass.
- **Newly synced config/readouts:** `EngineId`, `SoundEnabled`, `Throttle` (engine);
  `GearboxId` (gearbox); tank `LengthIn/WidthIn/HeightIn/FuelType/Shape` (so in-place tank
  updates and type labels can reach clients); `ContraptionMassKg`/`PhysicalMassKg` (engine
  wire `Mass`/`Physical Mass` outputs now read these synced values instead of host-only
  readouts). Existing synced readouts are unchanged (RPM/torque/power/fuel/heat/health/running;
  gear/drive/ratio/requested torque/input RPM/in-gear; fuel/capacity/mass/volume/Active;
  internal health/destroyed/burning). Wire inputs remain host-authoritative: client-local
  wire logic still cannot drive a host engine/gearbox (only the host's wire graph can).
- **Spawn health fix:** `AceSpawner.AddMobilityInternal` now sets `Health = maxHealth` (and
  computes `DerivedAreaCm2`) directly after configuring a freshly spawned mobility internal
  component instead of relying only on `AceInternalComponent.OnStart`. `OnStart` is now
  defensive: a Breen receiver-type error seen intermittently when spawning via scripted host
  contexts (`Exception when calling 'Start' on AceInternalComponent`) is caught/logged and the
  idempotent initialisation still runs. Smoke: four fresh engines consecutively all read
  16.08/16.08 (previously an occasional 0/16.08 caused a fresh engine to look destroyed).

### 4.2 RPC hardening

- Ownership: link/unlink/tank-update already pass through `AceToolkit.CanEdit` /
  `OwnableExtensions.HasAccess` (host always; otherwise owner/admin, or anyone when the game's
  ownership checks convar is off, which is the default). Added `AceToolkit.CallerCanReach`
  (1024 in) to `RequestLink` (both endpoints) and `UpdateFuelTank`; remote callers with no
  live player or out-of-range targets are rejected with a notice (`"Link failed: you are too
  far from the target."` / tank update denied). Host/local calls are exempt. Client spawn
  remains per-owner limited via `AceSpawner`. Not implemented: team/faction policies,
  per-contraption edit locks, or anti-spam rate limits beyond the 1024 in radius.

### 4.3 Transaxial turbine link rule (live-verified; superseded by §2.1 nub-front rule)

Earlier passes used ACE's entity-axis direction (`-GetRight()` for `IsTrans`). With converted
model axes that accepted the wrong side (user: turbine nub on the wrong side, connecting at its
front). Current rule (§2.1): gearbox input must sit beyond the driveshaft nub along
centre→nub. `Turbine-Small-Trans` (turbine_s, side nub `(-7.5,0,0)`) links beyond -X and rejects
+X/-Y; normal `Turbine-Small` (gasturbine_s, end nub `(0,21,0)`) links beyond +Y and rejects
-Y/-X. Log: `docs/reports/logs/mobility_transaxial_link.log` (also contains the 12-model engine
nub matrix).

### 4.4 Host smoke evidence (single editor)

`docs/reports/logs/mobility_sync_smoke.log` (editor pid 407800, `testing_scene`, host):
- fixtures: 3 links (tank→engine→gearbox→wheel) → `AceMobilityLinkSyncSystem` exists,
  `trackedEdges=3` (singleplayer: no broadcasts), ropes=3;
- `MirrorEdgeLists` for kinds 0/1/2 adds all mirrored entries then removes them
  (`added=True removed=True`); calling the broadcast RPC from the host is safe/no-op on host
  lists;
- spawn health ×4: `16.08/16.08` each;
- client-audio path via its `ForceForTest` hook (runs the client-only system on the host
  alongside host audio): B4 + Turbine-Small fixtures active/throttled → `voices=2 seeks=2
  shifts=0 err=''`; gearbox shift `Gear=2` → `shifts=1`; clearing the hook → `voices=0`.
`AceMobilityProbe` now also asserts the systems exist in singleplayer: `linkSync=True
trackedEdges=7 clientAudio=True clientVoices=0` and still PASS (`net systems` line in the probe
log).

### 4.5 Still not covered (honest limits)

- **No real two-client test.** The editor harness here runs one peer; client branches were
  exercised through host tools (`MirrorEdgeLists`, `ForceForTest`, host-safe broadcast call).
  Replication, late-join refresh, client ropes rendering and client audible output over a real
  network remain unverified.
- Link edges whose endpoint is destroyed are not broadcast as removals (client keeps a stale
  invalid reference; rope renderer ignores it). Late-join full refresh is implemented (client
  count increase) but not exercised.
- Client audio is engine loop + shift clunk only: no client missile motor loop, no client
  engine start/stop one-shots (same as host), no attenuation tuning against the network; pitch/
  volume are driven from synced `FlywheelRpm`/`Throttle` (which update at network rate and are
  smoothed locally).
- Wheel angular velocity / rigidbody mass changes are still host-set without an explicit
  synced wheel field; clients rely on S&box rigidbody network replication for wheel rotation/
  transforms (untested). Tank in-place `ApplyUpdate` rescale on clients relies on transform/
  scale replication (untested).
- Tank explosion/burning FX remain host-only like the rest of the project's FX (no broadcast
  FX RPCs outside this pass).
- Client-local Wirebox/Wiremod input graphs still do not drive host engines/gearboxes; host
  wiring remains the supported path.
- AD3/link state in multiplayer (paste on host vs client) is untested.

## 5. Other runtime details (kept from the first port)

- Engines (114 defs), gearboxes (151 defs) from ACE data with models/sounds; extraction fixes:
  real gear-table semantics (final drive `[-1]`, auto reverse `[-2]`, neutral `[0]`, CVT targets
  `[-3]/[-2]`, double-clutch, parentable, transaxial), engine `Model`/`Sound`/`SoundPitch`/
  `Category`/`FlywheelOverride`/`IsTrans`, `b6huge` case fixup.
- Engine torque curve/drag/flywheel, fuel consumption (petrol/diesel density formula, electric
  branch), heat, mass ratio via `AceContraptionGraph`, health-scaled torque, loop sound.
- Gearbox auto/manual/CVT shifting, reverse, double-differential steering, nested gearboxes;
  wheel props driven by direct angular-velocity integration (`Rigidbody.ApplyTorque` is a no-op
  in this engine build; `ActWheel` uses estimated wheel inertia, 60% gap clamp and ±3 rad/s/tick,
  wakes sleeping bodies). Shift sound = ACE `clunk` (GMod `lever7` absent).
- Fuel tanks: Refuel Duty (400 in, 15/200 L or 1/200 kWh per tick) to nearby same-fuel non-duty
  tanks; mass update; destruction explodes with `(min(Fuel,Capacity)/density)*0.01` kg HE and
  removes the tank. No leak/probabilistic on-damage explosion or refuel sounds yet.
- ACE Menu Mobility: Engines/Gearboxes tree as before; Fuel Tanks config as above; engine detail
  now says Active is 0 by default; gearbox detail explains placement; no test car/HUD/seat.
- Not ported (per user): vehicle HUD, test car, driver seat/input, custom raycast wheel drive,
  crew-seat requirement, tracked vehicles; wheels are linked props (ACF `tire` class absent).

## 6. Verification (this revision)

| Check | Result / evidence |
|---|---|
| `AceMobilityProbe` (`packages/ace`, models+sounds mounted) | **PASS** (final log has seeks=1, restarts=0; `net systems: linkSync=True trackedEdges=7 clientAudio=True clientVoices=0`; attachment-nub rules; 4 drivetrain-only ropes), `probe-run` RESULT OK exit 0 - `docs/reports/logs/ace_mobility_probe_pass_v2.log` |
| `AceMobilityProbe` (2026-12-29 gearbox-tune revision) | **PASS**, RESULT OK exit 0 (final rerun; loop seek/restarts clean, link/rope rules, tank formulas) - `docs/reports/logs/mobility_gearbox_probe.log` |
| Gearbox ratio tune live test | **PASS**: tuned spawn `4Gear-L-S` (`final=1;gears=0.2,0.4,0.6,-0.2;reverse=-0.15`) → gear 1 ratio 0.2, links, drive wheel, shift gear 2 ratio 0.4; same-id update (`final=0.5;gears=0.3,0.6,0.9,-0.3`) ratio 0.15 links 1/1; same-model `4Gear-LD-S` swap OK links 1/1; different-model `4Gear-T-S` rejected *"The new gearbox must have the same model!"*; extreme tune clamps to `final=2;gears=2,-2,0.25,1;reverse=-2;cvtmin=0;cvtmax=0` ratio 4; tuned CVT spawn ratio 0.5 - `docs/reports/logs/mobility_gearbox_tune.log` |
| Gearbox direction matrix (5 families) | **PASS**: inline/transaxle/straight/clutch/auto; forward `omega.Right<0`, bottom vX<0 (roll +X); manual gear 4 / auto Drive=2 reverse flips positive; clutch pass-through - `docs/reports/logs/mobility_gearbox_direction.log` (table §2.4) |
| Gearbox wire control (Wirebox + Wiremod Port) | **PASS**: auto tuned `reverse=-0.4;final=0.5` → `Gear=2` gives drive 2/gear 4/ratio -0.2 on both adapters' `Ratio` output; in-place update keeps both companions + input state and gives ratio -0.35; manual Gear Up ×2 / Gear Down pulses shift tuned ratios 0.2→0.3→0.2; CVT tuned band `2500-6500` appears on both adapters' `Min/Max Target RPM`, `Calc(4500)` ratio 0.5; update to `4000-6000;final=1.2` → outputs 4000/6000 and `Calc(5000)` ratio 0.6 - `docs/reports/logs/mobility_gearbox_wire.log` |
| Gearbox sliders UI QA | **PASS**: ACE Menu tree → Mobility → Gearboxes; manual detail shows 5 sliders (gear 1-4 + final drive) and stats update live on slider callback (0.42 → reset 0.1); automatic shows reverse (gear 4) slider; CVT shows reverse/min/max RPM/final drive; CVT max=1000 under min 2500 clamps to 2600 and the slider readout syncs; screenshots `mobility_gearbox_sliders.png`, `mobility_gearbox_cvt_sliders.png` - `docs/reports/logs/mobility_gearbox_tune_ui.log` |
| Click-to-edit numeric readouts (all ACE sheets) | **PASS** (dev + release/stable smoke): typed gearbox ratio `0.123456` committed + slider/stats moved; out-of-range `9` clamped `2`; CVT max 1000 → 3100 coupling; fuel `12.34` → `12.3 in`; crate `12.25 in`; loadout propellant `0.25 cm`; THEAT HE filler `30` → `70/30`; armor thickness `123.45 mm` / ductility `-33.5%`; click-away with no typing preserves value and switches editor; no runtime errors. Screenshots `mobility_gearbox_typed.png`, `armor_editable_readouts.png`; log `ace_editable_readouts_ui.log`; report `docs/reports/ui-editable-readouts.md` |
| Networking/client-presentation host smoke | `sync trackedEdges=3`, `ropes=2` (drivetrain only), mirror add/remove OK, host broadcast safe, health ×4 `16.08/16.08`, client-audio `voices=2 seeks=2 shifts=0 err=''` → after `Gear=2`: `shifts=1` → hook off: `voices=0` - `docs/reports/logs/mobility_sync_smoke.log` |
| Attachment-nub link rules (6 gearbox models) | **PASS**: all anchors match model attachment positions (`anchors=OK`); linear/transaxial front+back OK & sides rejected; t5/flywheel +Y OK & others rejected; engine→gearbox behind OK for all - `docs/reports/logs/mobility_nub_rules.log` |
| Transaxial turbine side link rule (corrected sign) | superseded by nub-front rule (§2.1/§4.3): transaxial beyond -X OK, +X/-Y rejected; normal beyond +Y end OK - `docs/reports/logs/mobility_transaxial_link.log` |
| Engine nub placement + direction (12 models) | **PASS**: inline6l/inline2s/inline4m/v12l/v8l/v4m/v10big/radial7l/turbine_s/gasturbine_s/wankel_3_med/b4med nubs at expected flywheel/hub positions; beyond-nub gearbox links, opposite side rejected - `docs/reports/logs/mobility_transaxial_link.log` |
| Engine nub demo screenshot | `docs/reports/screenshots/mobility_engine_nubs.png` (inline6l flywheel + radial hub ropes on nubs) |
| Workshop report rig (0.8L-I2 + 4Gear-T-S) | Plain wheel: 500→2950 rpm, wheel 15.45 rad/s; aligned S&box wheel prefab: same; misaligned S&box wheel prefab: idle-pinned 500 (req 640); S&box Motor-tool prop: idle-pinned 500 (req 639) - `docs/reports/logs/mobility_comment_rig.log` |
| S&box Wheel/Motor tool target rejection | **PASS**: plain wheel accepted & drove; Wheel-tool prefab/Motor-tool prop/Motor-tool base rejected with tool hint; `WheelLinks=0` - `docs/reports/logs/mobility_sbox_tool_reject.log` |
| Clutch reaction + engine load | Fixed wheel: 1.4-B4 pinned at idle 600 at full throttle (req 403, clutchOm 0 after fix; was spinning to 1.71 rad/s). Free wheel revs to 4410 with cap-aware requests (wheel capped at 39.27 rad/s) - `docs/reports/logs/mobility_clutch_load.log` |
| V8 load vs clutch size (ACE slip) | Fixed wheel, full throttle: Clutch-S-S (1140 Nm) → 2474 rpm (slips); Clutch-S-L (14000 Nm) → 500 rpm idle. Cap probe: setting 120 rad/s clamps to 39.27 - `docs/reports/logs/mobility_v8_load.log` |
| Nub-anchored rope demo | `mobility_nub_links.png`: driveshaft→input and output→wheel ropes on visible nubs, 2 ropes, no tank rope; markers `mobility_attachment_markers.png` |
| Radial 24.0-R7 loop audio (before/after) | Before: 25 low-energy RMS windows (150-250 ms dropouts every loop; min 50 ms RMS 0.013 vs 0.074 median). After: 0 low windows, 0 quiet windows after onset, min 0.032 vs 0.063; seeks=3/restarts=0 - `docs/reports/logs/radial_engine_loop_fix.log` |
| `AceMissileProbe` after motor loop change | **PASS** (`RESULT OK`) - `docs/reports/logs/ace_missile_probe_soundfix.log` |
| Staged dual-wire mobility test (`it_wire_dual_probe`) | **RESULT OK**, `fails=0` - `docs/reports/logs/mobility_wire_probe.log` |
| Health / tank explosion (procedural) | Engine full (torque 80.2 @ throttle .5) → half health ratio 0.5 torque 20.9 → destroyed active=False/running=False; 10×10×10 Petrol destroyed → HE=0.103 kg, tank removed - `docs/reports/logs/mobility_damage_probe.log` |
| Fuel Tank Config UI | `mobility_tank_menu_smoke.log`, screenshot `docs/reports/screenshots/mobility_fuel_tank_config.png` |
| Tank tool spawn + update | `ACE Diesel 2x1.5x1.2 Fuel Tank` 20×15×12 → updated 16×10×10 Petrol, 27.72 → 12.26 L, scale changed - `docs/reports/logs/mobility_tank_tool_probe.log` |
| Link feedback + ropes | `mobility_links_ropes_demo.log`; screenshot `docs/reports/screenshots/mobility_links_ropes.png` (3 success toasts + 1 red rejection to the right; old made-up anchor positions, superseded by `mobility_attachment_markers.png` + `mobility_nub_links.png`) |
| Offline (2026-12-29 rerun) | mobility **3,443** / 0 (`gearbox_tune` 41 checks; + `check_loop_durations.py` PASS, 80 engine/motor WAV loops match `AceLoopSound.LoopSeconds`); damage 66,111 / 0; guns 5,168 / 0; points 200 / 0; lua-extract PASS; asset selftest OK |

Probe cold-start note (2026-12-29): one probe run immediately after several rapid editor relaunches hit the known
startup frame-hitch flake (idle RPM stayed 900 under throttle and the 1.26 s loop handle ended before its
seek; no exception or script error). An immediate rerun on the warm editor passed cleanly and is the
saved `mobility_gearbox_probe.log`; the same flake class is documented in §7 / `dev-loop.md`.

Probe v2 coverage: procedural tank formulas (10×10×10 Petrol 7.64 L / 3.03 kg / 8.73 kg,
health 1.89; 20×20×20 Petrol 61.85 L), same-type resize preserves link/fill, fuel-type change
unlinks and capacities match, attachment-nub link rules + clear rejection messages (front
gearbox, side wheel), duplicate/diesel/far/gearbox-tank rejections, engine off after fuel link,
Active starts, sound playing + seek loop active + Loopback false, 1.26 s turbine loop Time-seek
wrap (seeks≥1, restarts≤1), throttle/fuel/heat, wheel spin via gearbox (wheel behind the
inline output nub), gearbox request peaks, manual gear 2, automatic 1→3, reverse, unlink,
dry-tank Active clear, refused dry Active, refill no auto-start, reactivate, Active-off stop,
rope count 4 (drivetrain links only).

## 7. Known limits / honest gaps

- Fuel tank shapes beyond Box are not implemented; legacy preset sizes are data-only (not shown
  in the menu); tank model is `fueltank_1x1x1` scaled to the box (upstream's procedural tank is
  a plain scaled cube, so the look is a scaled tank prop).
- Gearbox tune sliders cover per-gear ratios, automatic reverse, final drive and CVT
  reverse/min/max target RPM; ACE's automatic shift-point sliders (shift speed, unit dropdown,
  generator), CVT "Invert Final drive" and changing gear count are not ported. In-place update
  requires the same model and keeps health rather than recalculating it. Tune sync is via
  `[Sync] GearTuneCsv`; like the rest of mobility networking it is single-editor smoke only.
- Gearbox direction/mounting: inline and transaxial outputs are front/back; straight/T5 and
  flywheel/clutch outputs are on +Y (parallel to the torque axis), so mount those transverse
  with wheel axles coaxial. All families drive forward/reverse correctly when mounted for
  their axis (§2.4). **Updated 2026-12-31 (§2.5):** wheel drive now follows the wheel's
  rolling axle (snapped to its nearest local X/Y/Z axis from the engine/root lateral
  reference), so a T-shaped differential or transaxial gearbox mounted stem-to-gearbox drives
  the wheels correctly instead of rolling them about the chassis. A linked wheel must still
  be a plain physics prop. Remaining: 90° snap/no per-wheel override; `WheelSide` local-Y
  left/right split for L/R clutch/brake and DoubleDiff; reaction applied to the gearbox body
  rather than physical parent; real tire/suspension and two-client torque untested.
- **Networking was verified in a single-editor host smoke only** (see §4.5): link mirror lists,
  host link-sync tracking, client-audio path via `ForceForTest`, host-safe RPC and spawn health.
  A real two-client run (client ropes, client audible engine/shift audio, remote RPC notices,
  late join, dupe in MP, wheel transform sync) has not been done. Client-side missile motor
  audio and client tank-explosion FX are not implemented. Feedback toasts use Sandbox's
  Notices; the remote path (`Notices.SendNotice(Rpc.Caller, …)`) is untested with a real client.
- Engine↔fuel-tank links get a rope here although GMod only ropes drivetrain links (extra
  clarity; no convar toggle).
- Looping uses `SoundHandle.Time = 0` before the clip ends because Breen cannot call
  `SoundFile.FromWav(loop:true)`. The seek guard shortens each loop slightly (radial 24L:
  3.7% at idle, 9.5% at full RPM; capped at 12% for any clip) while keeping pitch/RPM
  unchanged. A main-thread stall longer than the guard (~0.1-0.15 s) lets the clip finish and
  logs a restart fallback; frame hitches during probe startup did this once (logged in
  `LastSoundEndInfo`), steady-state loops do not. Native loop was verified clean in Roslyn but
  is not callable from gameplay scripts without engine/Breen Span support or compiled asset
  loop points.
- Engine pitch at idle is low (ACE raw formula kept); missile motor loop uses the same seek
  helper and passes `AceMissileProbe` but was not auditioned by ear and has no client-side loop.
- Drivetrain torque reaches linked wheel props (live single-wheel bench: linked sphere wheel
  spun up and rolled; gearbox reaction torque also applied to its body — scaled per-second
  since the clutch-spin report so a free-floating gearbox no longer spin-ups like a wheel;
  welded builds absorb it, and `ReactionTorqueScale` can zero it). Engine load through a
  clutch matches ACE math (inertia `flywheelmass·π²`, req capped by clutch torque, load
  subtracts `min(TorqueDiff, TotalReq)/Inertia`): a small clutch behind a big engine slips
  and lets it rev against a fixed wheel, a large clutch pins it near idle
  (`mobility_v8_load.log`: 19.0-V8 fixed wheel — Clutch-S-S 1140 Nm → 2474 rpm, Clutch-S-L
  14000 Nm → 500 rpm idle). S&box physics hard-caps body angular velocity at 39.27 rad/s
  (2250°/s, no per-body API to raise it), so direct-drive wheels max at 375 rpm; the
  request calculation treats a capped wheel as matched (clutch slipping at the cap) so a
  free wheel no longer pins a small engine at idle (`mobility_clutch_load.log`: free wheel
  revs to 4410, fixed wheel holds 600). A scripted 4-wheel
  jointed-chassis smoke rig did not move because the ad-hoc rig hovered ~2 in above the roof
  (my test-rig issue); full car traction/drive was not verified and was deprioritised per user
  ("mostly trust the drivetrain"). Wheel props need to rotate freely relative to the chassis
  (hinge/wheel joint, not a rigid weld) and touch the ground for contact friction.
- Transaxial turbine side rule now live-verified with the corrected side sign (see §4.3).
  Ropes now use real model attachment nubs (no geometry anchors for loaded models); rope
  rendering on a real client is still unverified.
- Attachment nubs: all 6 gearbox families and 12 representative engine models (inline2/4/6,
  V4/V8/V10/V12, radial, turbine, gasturbine/AGT, wankel, B4) verified live against visible
  flywheels/hubs (§2.1). Remaining engine models share those families' attachment patterns
  (same raw `(0,a,-b)` / `(a,0,0)` / origin forms), so the pattern mapping applies; they were
  checked against Source bounds data but not each rendered. Nub points taken from ACE attachment
  data can sit slightly inside the flywheel housing (e.g. inline6l at x=-30 vs face at -39.5);
  the cable emerges from the flywheel face centre, which reads correctly in game.
- Fuel-tank links have no rope now (matches ACE; only drivetrain links are roped).
- RPC hardening is ownership (`CanEdit`) + 1024 in range only; default servers have
  `sandbox.ownership.checks=false`, so any nearby player can still edit/link unowned props;
  team/faction/anti-spam policies are not implemented.
- Still no fuel leak/probabilistic damage explosion, no refuel sounds, no engine heat/self-
  damage, no on-damage explosion chance; shift sound is ACE `clunk`; `Leaking` wire output is 0.
- `AceEngineComponent` Active is wire/default-driven only (no E2/Starfall default-active API).
- Engine health internal component is on the root; half-health torque capture at redline can
  read 0 at full throttle, so the damage probe uses throttle 0.5.
- Development tooling: the harness cannot inject LMB/RMB (`editor-ctl press` fails with
  `button-code-type-missing` in 26.12.18), so tool spawn/update/link were exercised through the
  real tool methods via reflection while playing, and menu clicks through `editor-ctl ui-click`.
