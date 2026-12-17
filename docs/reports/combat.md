# First-combat runtime slice — task-13 report (Damage)

**Status (2026-12-15): task-13 slice DONE; task-18 depth LIVE-PASS; AD3 dupe LIVE-PASS; task-23 (HEAT/APFSDS/APDS-family conversions + runtime + APHE fuse) LIVE-PASS (depth probe 23:14-23:15 run). Two-client sync LIVE-PASS via Integration `ace_sync` (below).**
`AceArmor` + `AceGun` runtime components and the
`AceCombatSelfTest` probe live in `packages/ace/Assets/ace/combat/` and **pass live**
in the ACE editor (S&box build 26.12.15a). The probe fires real AP/HE shots from a
real `AceGun` component through real scene traces into real `AceArmor` plates,
applying the pure ACE resolver (58,979 golden checks, see
[damage.md](damage.md)). No mobility, no E2/Starfall. No commits made; Core's
`ace/core`, `ace/contraption`, `ace/data/guns`, `ace/tests` untouched.

## What exists

| file | contents |
|---|---|
| `AceCombatSystem.csx` | Per-scene `GameObjectSystem`: shared `AceDamageRandom` (seedable `SetSeed`, scriptable `SetScriptedRolls` for tests) + `ERABoomPerTick` counter reset every 0.01 s at `StartUpdate`. |
| `AceArmor.csx` | `AceArmor : AceEntity` (AceType `AceArmor`, UniquePerRoot). `[Property]` `MaterialId`, `Ductility`; `[Property, Sync]` `Health`, `MaxHealth`, `ArmourMm`, `MaxArmourMm`, `IsDestroyed` (AD3-persisted + host→client). `RecalculateFromPhysics()` derives ACE armour/health; `ApplyRoundImpact(input, out AceArmorHitResult)` is the host-side hit API. |
| `AceCombatGunLookup.csx` | Maps Core's `AceGunData` (`AceGunDatabase.Get`, 86 guns) onto pure-model `AceDamageGunDefinition`; hardcoded `100mmC`/`37mmC` fallback if the table is missing. |
| `AceGun.csx` | `AceGun : AceEntity` (AceType `AceGun`, UniquePerRoot). `[Property]` gun/round/lengths/filler/fuse/interval/range/max-impacts/debug/muzzle offset; `[Sync]` `AmmoCount`. `TryFire()` / `TryFireFrom(origin, direction, ...)` host-authoritative trace loop returning `AceGunFireResult` + per-impact `AceGunImpactRecord`s. |
| `AceCombatSelfTest.csx` | Probe component (plain `Component`, OnUpdate state machine, no await). Builds gun + plates in a clear lane, fires scripted-RNG shots, checks outcomes, cleans up. Logs `[ACECombatProbe] ...`. |
| `AceCombatEffects.csx` | **task-18:** real `ACE_HE` blast loop (`DetonateHe`) + `ACE_SpallTrace` segment traces (`SpawnSpall`) over AceArmor targets. |
| `AceCombatDepthSelfTest.csx` | **task-18 probe:** HE falloff/exactly-once, spall rear-plate isolation, ERA neighbor damage, DU cook-off execution. Logs `[ACECombatDepthProbe] ...`. Lane z=4000. |

Result/side-effect contract: the pure resolver flags (`Kill`, ricochet selected/
applied, post-penetration `Continue`, ERA removal, DU/ERA explosion requests,
ceramic shatter) are applied by `AceArmor`: health/armour update on non-kill,
`IsDestroyed` + collider disable on kill (debris placeholder), `GameObject.Destroy()`
on ERA detonation, warnings for placeholder sound/explosion. The gun loop consumes
`Ricochet` (reflect + count), `Continued` (penetrate, ignore part, recompute speed
from remaining kinetic), HE detonation stop, and `Removed`.

Armor derivation (`RecalculateFromPhysics`, ACE_Activate mirror):

- Area: box-collider (or model-bounds) world size face sum × 6.45 → cm² (ACE OBB
  fallback formula; GMod mesh surface area is engine work later).
- Mass: `Rigidbody.MassOverride` when > 0 else `PhysicsBody.Mass` (the contraption
  graph's effective-mass rule).
- `ArmourMm = AceDamageMath.CalcArmor(area, clamp(ductility,-0.8,0.8), mass/massMod)`,
  `Health = CalcHealth(area, ductility)`; a pre-existing damage fraction
  (deserialized dupe/save) is preserved like ACE_Activate(Recalc).
- Component tags the GameObject with the `ace` tag (`AceTags.Mark`).

Gun loop details:

- Conversion via `AceDamageRoundConverter.Convert(RoundType, lookup.Get(GunId), player)`
  with `AceGunData.CanUseAmmo` validation when the core table has the gun.
- Trace: `Scene.Trace.Ray(pos, pos+dir*Range).UseHitPosition(true)` with
  `IgnoreGameObjectHierarchy` for (a) the firing contraption's `Parts` from
  `AceContraptionGraph.GetContraption(gun)` else the gun root, and (b) each
  penetrated part for the rest of the shot.
- Targets resolve in order: `Player` (direct-hit squishy damage by body region),
  existing `AceArmor` via parent, plain `Rigidbody` props via lazily activated
  passive RHA armor, then world/map penetration; other non-ACE hits stop the
  shot; `StartedSolid` stops the shot.
- Angle via `AceDamageMath.GetHitAngleDegrees(normal, dir)`; energy via
  `AceDamageMath.Kinetic(speedInPerSec, ProjMass, LimitVel)`; post-hit speed from
  `PostPenetration.RemainingKinetic` (`sqrt(KE*2000/m)*39.37` in/s, ACE's formula).
- Debug lines drawn per segment when `DebugDraw` (default on).

## Real vs placeholder (honest list)

**Real (task-13 + task-18):** armor derivation from physics, resolver application
incl. RNG draw order, health/armour weakening, kill marking, ERA brick removal +
per-tick explosion cap counter, ricochet reflection, penetration continuation,
ammo/cooldown host checks, `CanUseAmmo` validation, contraption bullet filtering,
debug draw — plus now:

- **HE blast (`AceCombatEffects.DetonateHe`)**: ACE_HE-faitful target discovery
  (frag radius = 2× blast radius), center LOS traces with overshoot fallback,
  projected-area share, feathering (blast + frag), blast-penetration energy
  (`PowerFraction^0.4 × AreaAdjusted`, type `"HE"`), fragment damage (shared
  decaying `FragVel`, type `"Frag"`, 1500 limit-vel), `PowerSpent` accounting,
  LoopKill rescans (cap 8 iterations), best-effort KEShove-style impulse on
  moving bodies, and exactly-once damage per target per detonation (ACE removes
  hit targets from FRTargets the same way). HE shells detonate at
  `hitPos − dir×3` on armor/world hits, pumped once per shot
  (`AceCombatSystem.ProcessExplosions`, cap 32 queued detonations per pump).
- **Spall (`AceCombatEffects.SpawnSpall`)**: ACE_SpallTrace-faitful per-fragment
  jittered segments (separate spall RNG stream), `Penetration /= clamp(spallresist,1,999)`
  + floor before each `"Spall"` damage call, `GetPostPenetration` carry-over of
  remaining kinetic/penetration, visited-set (`EntityId` + rounded hitpos,
  ACE's GetSpallVisitKey) termination, kill/debris ignore for later segments.
  Caps: 64 fragment traces, 16 segments/fragment (ACE: 128 / depth 250).
- **Explosion intents execute**: DU cook-off and ERA detonations enqueue onto
  `AceCombatSystem` and run as real `ACE_HE` blasts (ERA filler/min(armor·0.2,200),
  blastPenMul 0.1; DU filler=min(pen·0.001,30), mul 1). APHE detonates on stop
  (fuse timing still placeholder).
- **Reload/ammo API for Core's input layer**: `AceGun.MaxAmmo` `[Property]`,
  `TryReload(out)` (instant, host-only), `SetRoundType(type, out)` (host-only,
  `CanUseAmmo`-validated), `CanFire(out)` diagnostic. `TryFire`/`TryFireFrom`
  signatures unchanged.
- **HEAT-family slug model (task-23)**: carrier detonates on first ACE/world hit
  (boom queued), projectile becomes the ACE slug (slug mass/caliber/pen-area,
  999999 limit-vel, SlugRicochet 500) with air-gap decay, 0.95 layer factor,
  per-family spall spent/caliber quirks, and fuse-length travel budgets.
  THEAT fires its precursor slug first; on failure to penetrate it detonates the
  second charge in place and spawns the main slug. APDS/APFSDS/HVAP/HP run the
  standard loop on their converted pen area/mass. HESH uses ACE's threshold gate
  + impact mass + head-on angle, with shockwave spall approximated by normal
  spall traces on filler energy. FL conversion is golden-proven but runtime
  firing rejects it with a clear error (bundle split not ported).
- **APHE fuse timing (task-23)**: distance-based — fuse arms on first penetration
  (`DetDelay` seconds at current speed), detonates mid-flight at the expiry point
  (`fuse-detonated` outcome) or on stop; replaces the old stop-only placeholder.

**Documented deviations / remaining placeholders:**

- The ACE_HE blast-penetration precheck and timer-delayed crit-ent retry apply
  only to ACE crit ents (ammo/fuel/guns/racks) — no runtime equivalents yet, so
  not ported. When ammo/fuel components land, port `ACE_LOSMultiTrace` precheck.
- Spall visclip-skip branch: no visclips in this slice (segments terminate on
  first non-AceArmor hit).
- Kill debris (`ACE_APKill`/`ACE_HEKill` debris spawn): part marked destroyed +
  colliders disabled; no debris bodies. Ceramic shatter sound: log only.
- Flight: **superseded by the 2026-12-17 updates below** — ACE Menu tool-spawned
  guns now default to `FlightMode` (gravity 600 in/s^2 + quadratic drag);
  spawner/probe guns keep hitscan. Since Pass 6 ACE Menu shots also fly a
  visible shell (`AceProjectileVisual`) and resolve the first impact when the
  shell arrives; the shot arc line stays. Remaining: multi-plate penetration,
  APHE fuse travel and HEAT/THEAT slug flight resolve instantly at first
  arrival (not separately animated), no underwater drag/skybox rules, and
  APHE/HEAT-slug budgets are segment-level approximations. Accidental chain
  detonations are bounded by the queue cap (32/pump) and logged when hit.
- World/map penetration: AP, APDS, APFSDS, APHE, HVAP, HP and HEAT-family slugs
  (`heatStage >= 1`) dig up to `GroundMaxDigInches` through static world/map
  geometry, lose speed by `thickness / maxDig`, and continue from the exit.
  Terrain is one-sided and blocks. **Since 2026-12-17 this path also runs in
  FlightMode** (velocity re-seeded at the exit; previously skipped).
- Area from collider/model bounds only (no mesh surface area). Player direct
  hits use ACE squishy math (flesh/bone by body region; stock `OnDamage`
  applies health/armour). HE blast, spall fragments, mines and missile splash
  still do not damage players; vehicles/APCs remain non-ACE stops.
- Two-client sync **LIVE-PASS** via Integration `ace_sync` (Lead-reported):
  host spawns plate+gun, fires scripted AP; client matched host report exactly
  (health/armour/destroyed/ammo). Replica hardening that shipped first:
  derivation snapshot became `[Sync]` and non-host replicas skip local
  recalculation when synced state exists (`AceArmor.OnStart`).

## Probe design

`AceCombatSelfTest` (lane: gun at origin, plates down +X, **z=2500** — moved off
z=1000 after the contraption self-test lane collision, see Evidence). Plate size
200×200 in faces; thickness/mass chosen so derived armour is exactly 50 mm
(penetration) or 200 mm (ricochet). Per-shot scripted RNG queues make outcomes
deterministic. Scenarios: setup/registration → AP penetration (81.631 damage,
matches golden `calc/RHA/AP/S2_50mm_0deg_pen1.2/low` breach value) → AP double
penetration → 85° ricochet on 200 mm RHA → HE detonation (filler 3.3 kg,
PLACEHOLDER blast) → kill at health=1 → cleanup/world-removal check. Phases tick
every 0.25 s; temporary objects are destroyed each scenario.

## Evidence

Offline compile (normal C#, engine assemblies, Tools-B recipe pattern in /tmp):
all **39** `packages/ace/Assets/**/*.csx` compile, **0 errors** (final run after the
lane fix; an interim CS0006 was only a stale precompile-dll hash in the response
file, refreshed to `sandbox.744dd032…dll`). Pure-model suite unchanged:
`tests/damage/run.sh` still passes (see damage.md).

Live runs (clean relaunched ACE editor pid 105080, `testing_scene` with
`AceContraptionSelfTest` + `ACECombatProbe` saved, play stopped afterwards):

```text
Run 1 (z=1000 lane, won the race):
18:51:55 [ACECombatProbe] PASS setup gun 100mmC registered as contraption part
18:51:56 [ACECombatProbe] PASS AP penetration damaged plate (damage=81.631)
18:51:56 [ACECombatProbe] PASS AP penetrated two plates in one shot (continuation works)
18:51:56 [ACECombatProbe] PASS ricochet at 85deg reflected the shot
18:51:56 [ACECombatProbe] PASS HE detonated on plate (filler=3.3kg, blast PLACEHOLDER)
18:51:56 [ACECombatProbe] PASS lethal AP hit killed the plate (IsDestroyed)
18:51:57 [ACECombatProbe] PASS (gun setup, AP penetration, double penetration, ricochet, HE detonation, kill, cleanup)

Run 2 (z=1000, lost the race to AceContraptionSelfTest part B at x=75):
  FAILs with `hit non-ACE B at 75,0,1000; shot stopped` — lanes collided.

Run 3 (z=2500 lane, final):
18:53:50 [ACECombatProbe] begin (first-combat slice self-test)
18:53:51 [ACECombatProbe] PASS setup gun 100mmC registered as contraption part
18:53:52 [ACECombatProbe] PASS AP penetration damaged plate (damage=81.631)
18:53:52 [ACECombatProbe] PASS AP penetrated two plates in one shot (continuation works)
18:53:52 [ACECombatProbe] PASS ricochet at 85deg reflected the shot
18:53:53 [ACECombatProbe] PASS HE detonated on plate (filler=3.3kg, blast PLACEHOLDER)
18:53:53 [ACECombatProbe] PASS lethal AP hit killed the plate (IsDestroyed)
18:53:53 [ACECombatProbe] PASS (gun setup, AP penetration, double penetration, ricochet, HE detonation, kill, cleanup)
```

Script-subset fixes found live (editor hotload stricter than offline csc):
conditional-in-interpolation (CS8361) rewritten; `params` parameter rejected →
array parameter. Probe timer bug (`_since` float never incremented) found by Lead,
fixed. Stale-editor episode: first editor (opened before combat files existed)
never indexed `AceCombatSelfTest`; Lead relaunched clean — after that, zero
`ace/combat` diagnostics. Lesson recorded in dev-loop terms: **clean reopen after
adding new script files; hotload alone is unreliable on Linux**.

## Exact live test recipe (reproduce)

1. Ensure a clean ACE editor on `packages/ace/ace.sbproj` (reopen if combat files
   were added while it was open). Check console: no `scripts/ace/combat` warnings;
   `get_component_type AceCombatSelfTest` resolves.
2. Scene `testing_scene` must contain object `ACECombatProbe` with component
   `AceCombatSelfTest` (currently saved; add via
   `create_game_object '{"name":"ACECombatProbe","components":"AceCombatSelfTest","position":"0,0,64"}'`
   + `save_scene '{}'` if missing).
3. `play_start '{}'` (parent load can take minutes cold). Wait ~10 s after join.
4. `read_console '{"filter":"ACECombatProbe"}'` — expect the 8 lines of Run 3
   above (begin + 6 PASS + final PASS). `play_stop '{}'` when done; probe cleans
   up its own props, so repeated plays are safe. Keep z=2500 lane clear while the
   contraption self-test (z=1000) shares the scene.

## Task-18 evidence

### Live depth-probe PASS (2026-12-15 19:34, clean editor, engine 26.12.15b per Lead)

Combined session with `AceContraptionSelfTest` + `ACECombatProbe` + depth probe in
`testing_scene` (Lead-run, pid 119803):

```text
[ACECombatDepthProbe] PASS HE blast falloff: near plate damaged, far plate untouched (detonations=1)
[ACECombatDepthProbe] spall record: count=50 note=spall traces hits=8
[ACECombatDepthProbe] PASS spall fragments damaged the rear plate behind the penetration
[ACECombatDepthProbe] PASS ERA detonated and damaged its neighbor (detonations=1)
[ACECombatDepthProbe] PASS DU overmatch cook-off executed and damaged neighbor (detonations=1)
[ACECombatDepthProbe] PASS (HE falloff/exactly-once, spall rear damage, ERA neighbor, DU cook-off, cleanup)
[ACECombatProbe] PASS (gun setup, AP penetration, double penetration, ricochet, HE detonation, kill, cleanup)
```

Regression notes from the same session: task-13 probe re-verified 7/7 (HE now runs
the real ACE_HE loop); first depth run exposed scripted-RNG queue exhaustion
(blast/frag/spall draw more rolls than the old 3-roll queues) — fixed with 512-roll
probe queues + seeded RNG fallback (`AceDamageRandom(rolls, true)` via
`AceCombatSystem.SetScriptedRolls`; golden strict mode unchanged) and probe
try/catch phase guards. DU scenario initially used 50 mm DU (stops the shell, no
cook-off — correct resolver behavior); geometry corrected to 10 mm DU.

### Offline evidence (pre-live)

- Offline csc (engine assemblies, all `packages/ace/Assets/**/*.csx`): **0 errors**
  over this folder set (43 files; the single full-tree error was Core's new
  `AceCombatTool.csx` `Ray.Direction`, flagged to Core, excluded for this check).
- Pure-model golden suite re-run after the `ApplyPropDamage` refactor:
  **58,979 checks / 0 failures** (behavior-identical).
- Script-subset audit of the new code: no structs/tuples/abstract/events/`params`/
  `await`/`GetType`/`typeof`; remaining PLACEHOLDER strings are only debris + sound.
- Live depth-probe evidence: see the 19:34 run above (all scenarios green,
  including the tuning-sensitive spall rear-plate and DU-neighbor assertions).
- Task-23 live run (2026-12-15 23:14-23:15, self-serve probe-run, clean scene):
  `[ACECombatDepthProbe] PASS (HE falloff/exactly-once, spall rear damage, ERA
  neighbor, DU cook-off, HEAT RHA, HEAT ERA, APFSDS, APHE fuse, cleanup)` with
  `HEAT carrier boom + slug penetrated RHA (detonations=1)`,
  `HEAT vs ERA: carrier + ERA detonations executed (detonations=2)`,
  `APFSDS penetrated 120mm RHA` (120mmSBC subcal 0.5, damage=1.719
  overkill=41.423), `APHE fuse detonated behind the front plate and damaged the
  rear plate (detonations=1)`; `ACECombatProbe` regression 7/7 PASS in the same
  session. Ops note: crashed probe-run attempts left saved `ProbeRun_` duplicates
  in `testing_scene` (three concurrent instances colliding in one lane); cleaned
  by excising the unreferenced leaf objects from the scene JSON, after which the
  single-instance run above passed clean. Transcript:
  `/tmp/probe-run-ace-20261215-231514.log`.

### AD3 dupe evidence (2026-12-15 ~20:55-20:57, Lead probe-runs, engine 26.12.15b)

Integration stages `ace_combat_dupe` + `mp_ace` (task-19), restaged with the
derivation-snapshot fix below; both **PASS**:

- `ace_combat_dupe`: `first shot damage=81.631 health 1023.423->941.792 ammo=6` →
  capture/paste → `pasted armor health=941.792/1023.423 armour=48.006/50` →
  `second shot damage=81.631 health->860.16 ammo=5` → PASS. Damaged plate + loaded
  gun state round-trip AD3 and the pasted pair fires live.
- `mp_ace`: one contraption (plain + weld children), shot through the trigger child
  damages parent armor only (81.631), AD3 capture/paste preserves parent
  `health=941.792/1023.423 armour=48.006` and children armour (8.282), unparent
  restore OK → `[MpAce] PASS (...)`.

Fix recorded: first `mp_ace` run collapsed pasted parent armour to 0.0005 mm
because `OnStart` recalculation re-derived armour from the post-paste 0.1 kg
tool-weight body mass (health, being mass-independent + fraction-preserved,
round-tripped exactly). `AceArmor` now persists its derivation snapshot
(`DerivedAreaCm2`/`EffectiveMassKg` as `[Property]`); `RecalculateFromPhysics`
keeps persisted armour when live mass/area drift from the snapshot (explicit
`force=true` re-derives for armor-property tooling). Transcripts:
`/tmp/probe-run-it_ace_combat_dupe-20261215-205548.log`,
`/tmp/probe-run-it_mp_ace-20261215-205722.log`.

### Task-23 offline evidence (live depth-probe run pending)

- Fixtures regenerated from ACE (LuaJIT): 354 round-convert cases
  (HEAT/HEATFS 25+25, THEAT/THEATFS 8+8, APDS/APFSDS 30+30, HVAP 4, HESH 8, HP 6,
  FL 6, plus existing AP/HE/APHE), 13 round specs, 88 constants (HEATMVScale,
  HEATMVScaleTan, ShellPenMul, HEATAirGapFactor, HEATPenLayerMul added).
- Golden suite: **64,461 checks / 0 failures** (was 58,979; round-convert
  5,929→11,279 checks). Only mismatch found en route: HP `BoomPower` (PropMass
  vs ProjMass), fixed in the port.
- Full ACE-tree offline csc: clean for combat+damage sets (one unrelated error
  in Core's in-progress `AceCombatTool.csx` `AcePoints` reference at time of
  writing; flagged to Core/Lead).
- New depth-probe scenarios (pending live run): HEAT vs 50mm RHA (carrier boom +
  slug pen), HEAT vs ERA (both detonations), APFSDS (subcal 0.5) vs 120mm RHA,
  APHE fuse (10 ms) damaging an offset rear plate. Expected console prefix
  remains `[ACECombatDepthProbe]`; sample folded magnitudes from fixtures:
  HEAT MaxPen ≈241mm, HEATFS ≈527mm, APFSDS ≈394mm (100mmC defaults).

### Task-18 live recipe (depth probe)

1. Clean-reopen `packages/ace/ace.sbproj` (new files must index; check console for
   `ace/combat` diagnostics — expect none).
2. Add object `ACECombatDepthProbe` with component `AceCombatDepthSelfTest`
   (create_game_object + save_scene), play, filter `ACECombatDepthProbe`.
   Expected: begin, PASS setup, PASS HE falloff (detonations=1), PASS spall rear
   damage, PASS ERA neighbor, PASS DU cook-off, final PASS. Also re-filter
   `ACECombatProbe` to confirm the task-13 probe still passes (HE now blasts,
   AP now spawns spall traces into empty space).
3. `play_stop`; remove the depth-probe object from the saved scene afterwards
   (task-13 probe object stays per Lead decision).

## Gaps / follow-ups

1. ~~Live verification of the task-18 depth probe~~ — DONE 19:34 (see Evidence).
   Task-23 depth scenarios (HEAT/ERA/APFSDS/APHE-fuse) DONE 23:14 live (see Evidence).
2. Flight model: drag/gravity/fuse timing (APHE DetDelay), underwater drag factor,
   skybox handling — ordnance system work; placeholder APHE currently penetrates
   like AP.
3. Kill debris + damage visuals; ceramic shatter sound asset; muzzle effects.
4. ~~AD3 dupe proof~~ — DONE (ace_combat_dupe + mp_ace PASS, see Evidence).
   Remaining: two-client sync slot for AceArmor/AceGun state replication.
5. Area derivation via mesh surface area; multi-collider parts; player blast/
   spall damage (direct projectile hits are handled); vehicle/APC damage paths;
   gun input/toolgun layer (probe calls `TryFire` directly).
6. Probe lane discipline: any future probe sharing `testing_scene` must pick its
   own z lane (contraption z=1000, combat z=2500).

## Integration notes for Core (spawner)

Class/property surface sent to Core during the task: `AceArmor` (MaterialId,
Ductility, Health/MaxHealth, ArmourMm/MaxArmourMm, IsDestroyed) and `AceGun`
(GunId, RoundType, PropLengthCm, ProjLengthCm, FillerVolume, DetDelaySeconds,
AmmoCount, FireIntervalSeconds, RangeInches, MaxImpacts, DebugDraw, MuzzleOffset).
`AceCombatGunLookup.Get(gunId)` maps `AceGunData` → damage definition; prefer it
over fixture defs; `CanUseAmmo` is enforced in `TryFireFrom`.

## Task-28 addendum: muzzle attachment + recoil surface (2026-12-15)

`AceGun.TryFire` (not `TryFireFrom`, which stays explicit-origin authoritative)
now resolves its origin from the gun model's `muzzle` attachment when available:

- Lookup (re-read on every shot, so model swaps/clipper rebuilds are picked up —
  no stale cache): `ModelRenderer` on the gun GameObject, else in children;
  `Model.GetAttachment("muzzle")` (nullable model-space `Transform`;
  `Attachments.All` is Breen-rejected and `GetAttachmentObject` returns null in
  scripts — neither is used; the string overload is obsolete-warned in csc but
  is the Assets-proven script path). World position via
  `renderer.GameObject.WorldTransform.PointToWorld(att.Position)` (Assets-proven route).
- Fallback (absent/invalid/error model): previous behavior —
  `GameObject.WorldPosition + WorldRotation * MuzzleOffset` (default `(60,0,0)`).
  Direction always stays entity/caller forward (ACE: attachment = origin/flash
  point, entity forward = direction), including on the attachment path.
- Surface: `HasMuzzleAttachment` (live re-read), `LastMuzzleWorldPosition`,
  `LastShotFromAttachment` — probe/tests can assert which path fired honestly.

Recoil/animation hook surface (no animation code yet): `[Sync] ShotCount`
(increments on every successful fire, host→client replicated) and
`[Sync] LastShotTime` (`Time.NowDouble` of the last shot, 0 = never). The
effects/animation layer (Assets task-27 `shoot` sequence, UI) polls `ShotCount`
changes — synced, so it works on remote clients too. Core's input tools keep
using `TryFire/TryFireFrom` + `TryReload/SetRoundType` unchanged.

Probe: `AceMuzzleProbe` (temp object via probe-run) builds a gun prop with the
autocannon model when loadable, fires twice at a plate, and asserts the honest
branch: attachment present → origin ≈ attachment world pos (autocannon
`(66,0,0)` model-space) and `LastShotFromAttachment`; absent (stale/flat package
model) → exact `MuzzleOffset` fallback origin. Either way `ShotCount` 0→1→2 and
plate damage are asserted. Live evidence (2026-12-15 23:45, self-serve probe-run): autocannon model loads
(`models/autocannon/autocannon_20mm.vmdl`) but `HasMuzzleAttachment=False` on the
current package build (stale/flat sample; Assets task-27 regeneration pending), so
the probe proved the honest fallback: `lastMuzzle=60,0,4000 fromAttachment=False`,
`ShotCount` 0→1→2 with `LastShotTime` set, plate damaged on both shots
(health 1023→941.8→860.2), final `[AceMuzzleProbe] PASS (muzzle origin path +
recoil surface)`. The attachment branch (expected origin ≈(66,0,4000) on the gun
GO) is asserted by the same probe and will pass-fire once the regenerated model
with the `muzzle` attachment lands; until then fallback is the proven path.
Offline csc clean (only the expected CS0612 obsolete warning).

**Attachment-true live PASS (2026-12-16 00:37, corrected skinned sample staged by
Assets task-27, clean reopen):** `[AceMuzzleProbe] gun ready:
HasMuzzleAttachment=True`, `PASS muzzle attachment origin used (autocannon
(66,0,0) model-space)`, `lastMuzzle=66,0,4000 fromAttachment=True shotCount=1`,
second shot increments to 2, final `[AceMuzzleProbe] PASS (muzzle origin path +
recoil surface)`. Transcript: `/tmp/probe-run-ace-20261216-003736.log`. A
same-session screenshot (`docs/reports/screenshots/ace_muzzle_autocannon.png`)
frames player spawn, not the z=4000 lane, so it does not evidence the model
orientation — Assets' isolated anim probe remains the orientation proof.

**Task-54 follow-up (2026-12-16, Assets task-53 API verdict):** `Model.GetAttachment`
returns the bone-relative local origin (static) for skinned/bone-parented
attachments, so the earlier `PointToWorld` composition was off at rest on real
tank guns (35-120 in; the autocannon PASS was coincidental because its static
root and X-aligned offset make local == model-space). `AceGun.
TryGetMuzzleAttachmentWorldPosition` now uses
`SkinnedModelRenderer.GetAttachment("muzzle", true)` worldspace (animated,
follows barrel recoil) when the renderer is skinned, falls back to
`MuzzleOffset` when the worldspace read fails, and keeps the model-space path
only for flat renderers. `AceMuzzleProbe` now adds `SkinnedModelRenderer`;
**live PASS 09:12** (`HasMuzzleAttachment=True`, `lastMuzzle=66,0,4000
fromAttachment=True`, shotCount=1) `/tmp/probe-run-ace-20261216-091231.log`.

## Task-31 addendum: ammo crates, linking, reload (2026-12-16)

ACE semantics researched from `lua/entities/acf_gun/init.lua` (Ammo Link /
FindNextCrate / LoadAmmo), `lua/entities/acf_ammo/init.lua`
(BuildAmmoCapacity, Refill), `lua/acf/shared/rounds/ace_roundfunctions.lua`
(`ACE_AmmoCapacity`) and `lua/acf/shared/ammocrates/*`:

- **Capacity**: `AceAmmoCapacity.Compute` (pure, in ace/damage) ports the exact
  ACE formula — best of 3 axis orientations by
  `floor(dim/shellLength)·floor(dim/width)·floor(dim/width)`, two-piece variant
  only when it fits more (caliber ≥5cm, round allows, non-missile). Shell width
  from full gun caliber, length from converted Prop+Proj lengths (÷2.54).
  Golden cases: `ammo_capacity_cases.json` (8 cases over Shell* crates).
  Crate table (43 crates: 6 `Shell*` + legacy modular boxes) generated by
  `tools/data-gen/generate_ammo_crates.py` into `AceAmmoCrateDatabase`.
- **`AceAmmoCrate`**: `[Property]` CrateId/GunId/RoundType; `[Sync]` AmmoCount/
  Capacity. `Configure(gunId, roundType, gunDef, round)` fills to capacity
  (ACE spawns full). `TryDraw/TryStow` host-only. Refill-configured crates get
  ACE's 99,999,999 capacity but refuse gun linking (below).
- **Linking (slice contract)**: `AceGun.LinkedStore` `[Property] GameObject`
  (AD3-persistable; resolves `AceAmmoCrate` on it or a child). Validation at
  fire/reload time mirrors ACE link rules: store must exist, must not be Refill
  (`"Refill crates cannot be linked to guns"`), configured GunId/RoundType must
  match when set (`"wrong ammo type/round type: ..."`), distance ≤
  `LinkRangeInches(512) · max(caliberCm/10,1)^1.2`. `SetRoundType` also refuses
  types mismatching a configured linked crate.
- **Feeding**: gun keeps its internal ready count (`AmmoCount`/`MaxAmmo`).
  When linked and ready hits 0, `TryFire` auto-loads a bulk transfer
  (`min(MaxAmmo, store)`) then fires; `TryReload` transfers the same way
  (partial allowed). Denials are distinct: `"no ammo"` (unlinked empty) vs
  `"no ammo: linked ammo store empty"`. Unlinked guns keep exact task-13
  internal-count behavior.
- **Deviations from ACE (documented)**: ACE loads one round at a time,
  round-robin across multiple linked crates in the contraption, with gun
  BulletData taken from the crate; this slice bulk-transfers into the gun's
  ready count from one explicitly linked store. ACE one-round loading + reload
  timers/loader stamina are future work. Missile racks (`acf_rack`) are a
  separate launcher system — deferred. Refill crates' area refill effect on
  other crates is not ported (refusal only). Per-caliber crate auto-selection
  is explicit via `Configure` (spawner/tool layer chooses).

Evidence (offline): capacity goldens 17/17; full suite **64,482 checks / 0
failures**; full ACE-tree csc clean. Live PASS (2026-12-16 02:02, self-serve probe-run): `AceAmmoProbe` — crate
configured capacity=42 (AmmoMedium/100mmC AP), auto-load on empty gun
(crate 42→32, gun 10→9 after shot 3), `TryReload` transfer (crate→31),
wrong-round-type refusal at fire time, distinct store-empty denials for
fire/reload, Refill link refusal, unlinked compat — final
`[AceAmmoProbe] PASS (linked depletion, reload transfer, wrong-type + refill
refusals, store-empty denials, unlinked compat, cleanup)`. Transcript:
`/tmp/probe-run-ace-20261216-020243.log`.

## Task-33 addendum: missile base (flight, fuse, dumb-fire)

Pure model (`ace/damage/AceMissileFlight.csx`, golden-proven):

- `AceMissileSpec` + generated `AceMissileDatabase` (27 missile definitions from
  `missile_uar/s_am/aam.lua` via `generate_damage_fixtures.lua` → `missiles.json`
  → `generate_missiles.py`): motor (thrust/burn/boost/kick/drag), fuse time,
  guidance/fuse/rack name lists, `VelMul` (effective MissileVelocityMul).
- `AceMissileFlightState.Step` mirrors ace_missile Think order: kick → boost →
  main motor → gravity (9.8) → integrate (×39.37 in) → quadratic drag. Thrust
  acts along velocity direction (ACE: entity forward kept near flight dir by
  fin alignment — skipped, documented). Golden: `missile_flight_cases.json`
  (SPG-9 ASR boost-only, FIM-92 SAM, AIM-9 AAM; level + 10° up, dt=0.05).
- `AceMissileFuse`: Contact arming (Primer, floored by spec `armdelay` at launch),
  Timed expiry, Radio distance, Optical beam-hit flag, lifetime scuttle
  (activation-relative). Overshoot/Altitude/Plunging fuses not ported.
  Golden: `missile_fuse_cases.json` (14 cases).

Runtime (`AceMissile`, `AceMissileRack` in ace/combat):

- `AceMissile.Launch(origin, dir, ignoreRoot)` host-only; steps at 60 Hz substeps
  in OnUpdate, traces each segment (hitscan-step standing in for ACE physics
  flight + payload LOS trace), evaluates fuse per substep (impact / optical beam
  trace / radio nearest-armor-ahead distance / timed / lifetime).
- Detonation: HEAT-family warheads enqueue the carrier boom and resolve the slug
  direct hit; HE/APHE warheads enqueue the ACE_HE blast at the impact point;
  kinetic warheads resolve a direct hit — all through existing
  AceDamageResolver/AceCombatEffects paths, shell speed scaled by spec VelMul.
  Motor smoke/particles and the 0.5 s post-detonation linger are placeholders
  (wreck component stays until cleanup, renderer disabled).
- `AceMissileRack.TryLaunch`: spec + rack-whitelist validation, gun-style link
  validation (Refill refused — same strings), LoadedCount consumption, spawns a
  configured `AceMissile`. Mountpoint-accurate multi-launch sequencing deferred.

Probe `AceMissileProbe`: SPG-9 ASR (HE warhead) via rack at a 50mm RHA plate
3000in downrange; asserts impact-fuse detonation damage, rack-empty and Refill
refusals, cleanup. **Live PASS (2026-12-16 02:18, self-serve probe-run):**
`AceMissile 'SPG-9 ASR' detonated at 2997.5,0,3958.979 (HE warhead,
shellSpeed=589.7 m/s)`, plate health 1023.4→916.7, rack-empty + Refill refusals,
final `[AceMissileProbe] PASS (dumb-fire impact detonation, rack empty + Refill
refusals, cleanup)`. Transcript: `/tmp/probe-run-ace-20261216-021833.log`.
Offline: golden suite **65,176 checks / 0 failures** (flight 665, fuse 29),
full-tree csc clean.

## Task-34 addendum: missile guidance pure model + stub (2026-12-16)

Pure model (`ace/damage/AceMissileGuidance.csx`, golden-proven):

- `AceMissileSeeker.Evaluate` mirrors ACE IR guidance (`d_infrared.lua`
  AcquireLock/GetGuidance): heat distance falloff `1-min(d/47244,1)`, threshold
  `Ambient + HeatAboveAmbient/Sensitivity`, seek-cone gate with searching
  expansion (×3) vs locked `SeekReduction`, bore-heat scoring
  `Heat·(4−((|p|+|y|)/180)·3)`, flare compare against raw best heat (ACE quirk
  preserved) with IRCCM rejection, min-distance only inside the first 0.5 s
  after activation, max-range skip, ViewCone retention drop, and lead
  time-to-go (closing-speed clamp 0..5 s, else `dist/speed/39.37` fallback).
  Defaults (IR class): SeekCone 6°, ViewCone 70°, HeatAboveAmbient 100°C over
  AmbientTemp 20°C, min 200in / max 20000in, SeekDelay 0.1 s.
- `AceMissileSteering`: ACE `adjustedrate` clamp verbatim
  (`TurnRate·dt·(Speed²/10000)·cos(AoA) + ThrusterTurnRate·dt`, DMul=1) plus a
  Rodrigues velocity-rotation clamp standing in for ACE's entity-angle steering
  + fin alignment (documented simplification; speed preserved).
- Golden: `missile_seeker_cases.json` (13 cases: on-axis, crossing lead,
  receding fallback, cold, seek-cone search vs locked narrowing, retention
  drop, flare win, IRCCM reject, min-dist early/late, max-range, best-of-two)
  and `missile_steering_cases.json` (6 cases). Suite: **65,358 checks / 0
  failures**. Radar/laser share the lead math in ACE; radar-specific clutter/
  notching and all real sensors are next-slice work.

Runtime stub:

- `AceGuidance` component (attach to missile GameObject before launch;
  `AceMissileRack.AttachGuidance` presets it) consumes a scripted snapshot
  (`SetScriptedTarget(posIn, velInPerSec, heatC)`, optional flare) — no real
  sensor yet. Seeker re-evaluates at `SeekDelay` cadence with ACE-style
  off-boresight clamp between evaluations (`±(ViewCone−SeekCone)`).
- `AceMissile` applies steering before each flight substep when a guidance
  component is present, and syncs its GameObject to the simulated position/
  velocity direction each frame. Dumb-fire behavior is unchanged when guidance
  is absent.

Probe `AceGuidanceProbe`: FIM-92 from a 10°-yawed rack — dumb twin passes
~1000in wide (plate undamaged), guided twin (scripted IR snapshot of the plate)
steers to intercept and detonates on it. **Live PASS (2026-12-16 02:32,
self-serve probe-run):** `AceMissile 'FIM-92 SAM' detonated at
5997.5,0.0183,3999.911` (plate face, dead center), plate damaged, dumb twin
missed clean, final `[AceGuidanceProbe] PASS (dumb miss vs guided intercept,
cleanup)`. Transcript: `/tmp/probe-run-ace-20261216-023254.log`. First guided
attempt exposed a zero-speed lead-fallback NaN (missile speed 0 pre-kick →
infinite TTime → NaN aim): fixed in pure seeker (ttime 0 at speed 0, golden
case added), runtime aim/position NaN guards added; suite **65,370 checks / 0
failures**, full-tree csc clean.

## Task-37 addendum: real seeker sensors (2026-12-16)

Signatures are tag-based (`AceCombatTags` in ace/combat), mapped from ACE's
heat model (`sv_heat.lua` InfraredHeatFromProp + entity heat):

- `ace_engine_on` — running engine: entity temp ambient+250 (slice constant
  standing in for ACE engine-entity heat).
- `ace_heat` — warm airframe: ambient+60.
- Friction/airborne term for every candidate: `speed(in/s)/35.2` plus +150 when
  no ground within 500in below (ACE formula preserved), heat =
  friction + max(ambient, entityTemp).
- `ace_flare` — decoy candidates with ACE 40mm flare thermal ≈513.
- `ace_radar_target` — radar-reflective airframes for the radar stubs.

`AceGuidance.UseLiveSeeker` switches snapshot building from scripted to a
throttled scene scan (same SeekDelay cadence as ACE re-seek, default 0.1 s):
collider GameObjects that are AceArmor parts or carry signature tags become
candidates (velocity from Rigidbody physics, else zero), flares become decoy
candidates; AceArmor-less tagged props are included. The pure seeker
(`AceMissileSeeker.Evaluate`) is unchanged — live mode only changes where
candidate snapshots come from. Scripted mode remains the default and the
task-34 probe behavior is preserved.

Radar stubs: `AceSearchRadar` (throttled scan, `[Sync] TrackCount`, nearest
track log) and `AceTrackingRadar` (locks nearest track, transient
`LockedTarget`). Ranges default 80,000in (~2 km) per ACE search-radar class
figures; tag-based detection only (no RCS/clutter/notching/ECM — deferred).

Probe `AceSeekerProbe`: yawed rack — dumb twin misses the engine-on plate,
live-seeker twin locks and intercepts, flare decoy (tagged, on the dumb
trajectory) steals the third launch (plate untouched), tracking radar holds
the plate track. **Live PASS (2026-12-16 02:46, self-serve probe-run):**
dumb miss clean; guided detonation at `5997.5,0.0316,3999.859` (plate face,
dead center); flare detonation at `2497.5,439.56,3979.916` (flare position,
plate untouched); `AceTrackingRadar ... lock ACESeekerPlate (tracks=1)`;
final `[AceSeekerProbe] PASS (live lock + intercept, flare decoy, radar track,
cleanup)`. Transcript: `/tmp/probe-run-ace-20261216-024616.log`. Two bugs found
en route: Breen rejects `protected set` auto-properties (radar NearestTrack →
`private set`), and the guidance gate early-returned before the live branch
(fixed with probe preset `GuidanceUseLiveSeeker=true`).

## Task-38 addendum: explosives (2026-12-16)

Deployables reuse the ported ACE_HE blast loop unchanged
(`AceCombatEffects.DetonateHe`). Specs (hand table in `AceExplosive.csx` with
Lua provenance): APL (0.5kg/0.1 frag, arm 2s), Bounding-APL (1/0.1, jumper —
jump deferred, behaves as static mine), ATL (50/50, arm 2s, ignore-players),
Grenade (0.5/0.25, fuse 4s), ACE Explosive Charge (scalable; masses from
`AceExplosiveMasses.GetExplosiveMasses` — golden-proven, 12in cube ≈3.64kg HE).

`AceExplosive` modes: Mine (arming delay → proximity scan at 10 Hz over
AceArmor props inside a trigger box; world-AABB approximation of ACE's hull
trace), Grenade (timer), Charge (command `DetonateNow`, optional timer fuse).
Cook-off: own `AceArmor` destroyed while armed detonates (ACE per-hit
probabilistic roll is approximated by destroyed-only — documented deviation).
`[Sync] State` (Disarmed/Arming/Armed/Detonated); `Arm()` enforces
`AceServerConfig.Current.GlobalExplosiveLimit` when set (per-player spawn
limits remain the spawner's category system). Jumping mines, SLAM/claymore
variants, aerial bombs (mobility-era), smoke grenades, and vehicle-borne
throwing physics are deferred/placeholders.

Probe `AceExplosiveProbe`: disarmed mine safe beside plate → armed proximity
detonation damages plate; grenade 1s timer with far-plate falloff untouched;
arm+immediate-disarm prevents detonation through the arming window; command
charge damages plate. Live PASS (2026-12-16 02:56, self-serve probe-run): disarmed mine stayed safe;
armed mine proximity-detonated (APL 0.5kg at 450,120,4005) and damaged the plate;
grenade 1s timer detonated with far-plate falloff untouched; arm+immediate-disarm
prevented detonation through the arming window; command charge (3.644kg)
damaged the plate — final `[AceExplosiveProbe] PASS (mine proximity, grenade
timer falloff, disarm prevention, command charge, cleanup)`. Transcript:
`/tmp/probe-run-ace-20261216-025655.log`. First attempt exposed probe-geometry
LOS blocking (spent mine collider on the grenade→plate line); geometry fixed.

## Task-40 addendum: ECM/RWR (2026-12-16)

Pure model (`ace/damage/AceRwrEcm.csx`, golden-proven):

- `AceRwrModel.Detect`: ACE cone gates per emitter kind — Track
  (`|p|,|y| < Cone+8`), Search (elevation disabled, yaw around current scan
  angle at `Cone/4+8`), Omni (always in-cone) — plus receiver cone (sphere =
  omnidirectional, dir = 50° ACE default) and range. Levels: Track 2, else 1.
  Golden: `ew_cases.json` (10 detection cases incl. range edges).
- `AceEcmModel.JamStrength(p,y) = 1/(1+((|p|+|y|)/10)·3)` (ace_ecm verbatim),
  retention roll `roll >= strength` survives. Golden: 5 jam cases.

Runtime:

- `AceEcm` (`[Sync] IsJamming`, directional `JamDirectionLocal` property-based
  beam): `TryGetJamStrength(fromPos)` through the pure formula × scale.
- `AceRwr` (host-polled at `PollIntervalSeconds`, default 0.2 s): builds
  emitters from `AceSearchRadar`/`AceTrackingRadar` components (Track/Search by
  type) and launched `AceMissile`s; logs warning-level changes with
  bearing/range/emitter; `[Sync] WarningLevel/LastBearingDeg/LastRangeInches/
  LastEmitter`. ACE's ±3° bearing jitter and world-only LOS trace are not
  modeled in this slice (documented).
- Jam hooks (host-side, combat RNG): `AceTrackingRadar` retention roll per scan
  (failed roll breaks lock + logs); `AceGuidance` live-seeker lock suppression
  (failed roll = no lock this seek cycle). With ECM absent both paths are
  behavior-identical to task-37 (regression-verified by the unchanged probes).

Probe `AceEwProbe`: tracking radar locks the engine-on plate and sphere RWR
warns level 2; ECM on → radar lock drops by retention rolls; live-guided FIM-92
then cannot hold lock and misses like dumb-fire. **Live PASS (2026-12-16 03:04, self-serve probe-run):** tracking radar locked
the plate and sphere RWR warned (`WARN level=2 from ACEewRadar bearing=176.2deg
range=3013.3in`); ECM on → `lock on ACEewPlate broken by ECM
(strength=0.636 ...)`; live-guided FIM-92 suppressed (`lock suppressed by ECM
(strength=0.995 ...)`) and missed like dumb-fire — final
`[AceEwProbe] PASS (radar lock + RWR warn, ECM breaks lock, jammed guided miss,
cleanup)`. Transcript: `/tmp/probe-run-ace-20261216-030505.log`. Offline suite
**65,451 checks / 0 failures**, csc clean.
IRST/sonar remain documented stubs (no ACE signature model ported yet).

## Task-42 addendum: IRST + sonar stubs (2026-12-16)

Pure models (`ace/damage/AceSensorModels.csx`, golden-proven):

- `AceIrstModel.Detect` mirrors ace_irst ScanForContraptions: effective heat
  falls off over 2400m, gates view cone + `Ambient+10` + LOS, then sweet-spot
  (7°) vs outer (3° × (1+Heat/100·8)) regions. Resolution dial-in accumulation
  deferred.
- `AceSonarModel`: ACE MaximumDistance (300m × powerscale × beam scaling
  `(beam/−243+19/9)·(maxAngle/270)`, doubling at 27° beam), SONARIsInCone yaw
  gates with wrap, passive noise halving every 200m with the
  `noise·(1.34·powerscale) > 1` audibility gate. Water-medium factors
  (depth/shadow-zone/washout) simplified to flat 1 — documented deviation.

Runtime: `AceIrst` (0.25 s polls, heat model shared with task-37 signatures,
`[Sync]` contact count/heat/bearing/range, LOS-gated) and `AceSonar`
(active pings at PulseIntervalSeconds default 6 s, passive engine polls at
0.5 s, `[Sync]` active/passive counts). ECM/RWR interplay: none in ACE for
IRST (passive IR) and none modeled for sonar (documented independence).

Probe `AceSensorProbe`: IRST acquires the warm engine-on plate (cold grounded
plate below threshold excluded), sonar active-pings the hull plate in range,
passives hear the engine-on prop. **Live PASS (2026-12-16 03:14, self-serve probe-run):** IRST
`contacts=3 strongest=ACESensorEngineProp heat=410.9C range=2039.6in` (warm
plates acquired, cold grounded plate below threshold excluded); sonar
`active contacts=2 nearest=... range=2010in` + `passive contacts=1`; final
`[AceSensorProbe] PASS (IRST warm acquisition, sonar active + passive contacts,
cleanup)`. Transcript: `/tmp/probe-run-ace-20261216-031441.log`. Offline suite
**65,525 checks / 0 failures**. Offline csc note: the
full-tree check now also surfaces pre-existing cross-package errors in
wirebox-compat files (external package refs) and Core's AceSpawner
TypeLibrary resolution — zero errors in Damage-scope files.

## Task-44 addendum: projectile flight model (2026-12-16)

Pure stepper (`ace/damage/AceProjectileModel.csx`, golden-proven with 299
checks): mirrors ACE_CalcBulletFlight step order — quadratic drag
`(DragCoef·|v|²/40)` clamped to 90% of speed per step, position integrates the
pre-update velocity, gravity 600 in/s² (sv_gravity) applied to velocity.
DragCoef/SlugDragCoef come from converted round data (per-family ACE formulas
already in the converter). Goldens: APFSDS/AP flat, HE lobbed 10°, HEAT flat
at dt=1/66.

Runtime: `AceGun.FlightMode` (opt-in, default OFF — hitscan behavior identical
when off). On: the fire loop steps the pure model per subsegment
(`FlightStepSeconds` default 0.002 s, gravity `FlightGravityInPerSec2` default
600) and traces each subsegment through the existing impact/ricochet/
penetration resolution; segment fuse accounting naturally becomes time-based
(APHE DetDelay measured in flight time since penetration). Caps (documented):
`FlightMaxSubsteps` default 20,000 per shot (≈40 s at 2 ms), `RangeInches`
still bounds total travel; heat-stage transitions swap to slug drag
coefficients. ACE's traceback-compensated hull sweep and visclip retries are
not modeled (segment rays stand in).

Probe `AceFlightProbe`: hitscan AP baseline vs FlightMode drop at 254 m
matching the pure prediction within 8in, APHE time-fuse detonation window
behind the plate, lobbed HE drop below the hitscan line matching prediction.
**Live PASS (2026-12-16 04:03, self-serve probe-run):** hitscan AP baseline
penetrated at z=4000; FlightMode AP hit z=3906.1 == pure-model prediction
3906.1 (drop 94in at 254m, flightTime 1.31s); APHE time-fuse detonated at
x=10777 behind the plate; lobbed HE flight z=4838.6 == prediction 4838.6,
below the hitscan line 4875.1 — final `[AceFlightProbe] PASS (flight drop
matches pure model, APHE time fuse, lobbed HE, cleanup)`. Transcript:
`/tmp/probe-run-ace-20261216-040312.log`. Two integration bugs found en route:
per-substep velocity re-sync discarding gravity tilt (flight state now
authoritative between impacts), and float range-clamp never snapping traveled
to range (zero-length segments to the substep cap — now snapped). Offline
suite **65,824 checks / 0 failures**, Damage-scope csc clean; hitscan path
unchanged when FlightMode off (combat probe golden hits 81.631 observed
in-session).

### Post-task-44 update (2026-12-17): FlightMode on for ACE Menu guns

User feedback: low-velocity rounds did not drop ("no drop off and wind
resistance"), wants arcing artillery. `FlightMode` was opt-in and the ACE Menu
spawn path never enabled it. `AceCombatTool.ApplyGunFeel` now sets it for
ACE-Menu spawns: gravity 600 in/s^2, `FlightStepSeconds = 0.008` (2x finer
than ACE's 66 Hz tick, 8x fewer traces than 2 ms; 30-45 degree range differs
<1 m from the 2 ms model), `RangeInches = 300000` / `FlightMaxSubsteps = 6500`
(52 s) for rps <= 1.5 and `80000` / `800` (6.4 s) for faster guns. Spawner/probe
guns keep the hitscan default (existing goldens/probes unchanged). World
penetration in FlightMode is enabled (same `TryPenetrateWorld` path, velocity
re-seeded at exit). Live probe `AceModelBallisticsProbe` (log
`docs/reports/logs/ace_model_ballistics_probe.log`): 290mmHW AP 461.1 m/s at
254 m drops 92.9 in and matches the pure model (3907.1 == 3907.1; hitscan
4000, 141 ms call); 40mmGL HE at 24.6 m/s falls 100 m to the map floor at
x=3329.8 (model 3329.4, 3.81 s); 290mmHW at 30 degrees flies 32.7 s / ~6 km
before leaving the map (120 ms call). `AceFlightProbe` re-run PASS. Limits:
arcing needs the gun prop tilted upward; range/time budgets are per-shot caps.
Details: `assets-src/evidence/ballistics-tool-default.txt`.

### Pass 6 update (2026-12-17): visible shell travel + tracer/traceless

`AceGun.ProjectileTravel` (ACE Menu guns via
`ApplyGunFeel(..., visibleProjectile:true)`; spawner/probe default off) makes
the shot a real travelling shell: at fire the flight model/traces predict the
first hit and the existing `DebugOverlay` arc is drawn (gray flight / yellow
hit); the impact resolution (the unchanged loop, now `ResolveFlight`) runs
when the shell arrives (`_pendingShots` wall-clock timer in `OnUpdate`).
`AceProjectileVisual` follows the same stepper/traces locally (tracer: warm
shell + warm trail; traceless: dark shell, no trail; the arc line stays).
Clients reproduce the visual from synced `LastShot*` metadata in `AceGunFx`.
`AceGun.TracerEnabled` (from Crate Config's new "Enable tracer" checkbox,
crate → gun via `ValidateLink`) feeds `PlayerData.Tracer`, activating ACE's
existing converter tracer cavity (`min(caliber/5, 3)` cm). First impact is the
only deferred event: penetrations beyond it, APHE fuse travel and HEAT/THEAT
slug flight resolve at arrival. Probe `AceProjectileTravelProbe` PASS; final
exec check: traceless/tracer flights 0.336 s, arrivals 0.354 s / 0.341 s, both
`in-flight` at fire with the plate untouched, both `penetrated` on arrival.
Evidence: `assets-src/evidence/projectile-travel-tracer.txt`, logs
`docs/reports/logs/ace_projectile_travel_{probe,check}.log`.

## Task-48 addendum: internal component damage (2026-12-16)

Pure model (`ace/damage/AceInternalDamage.csx`, golden-proven): crit damage
`Penetration/PenArea × Multiplier × max(cos(angle),0.1)` — documented slice
reduction (ACE crit damage runs through per-entity ACF health pools in
`ACE_OnDamage` handlers, not a portable closed form). Ammo cookoff config is
ACE's `GetCookoffConfig` verbatim (size/severity/ammo-fraction Lerps, MG and
missile variants, 0.45 s floor) — golden-proven.

Runtime `AceInternalComponent` (`[Sync]` Health/Destroyed/area, type +
multiplier + cook-off props): damage arrives via three paths — spall fragments
(ACE_SpallTrace crit handling; fragment consumed on crit hit), HE blast/frag
(internal targets collected alongside armor in `CollectHeTargets`, skipped when
the GO also has AceArmor), and direct shell hits in the AceGun loop (shell
continues at half speed; HEAT carriers and HE shells keep their detonation
precedence). Ammo-type destruction queues the cook-off finale through the
existing explosion queue (ACE's timed multi-pop sequence over the config
duration is deferred; the config is computed and logged).

Probe `AceInternalDamageProbe`: AP penetrates the front plate and spall
crit-damages the ammo box behind it; weakened, a second shot destroys it and
the cook-off finale damages the neighbor plate. **Live PASS (2026-12-16 04:24, self-serve probe-run):** AP penetration spall
damaged the ammo internal behind the plate (1000→770.2, survived); weakened to
2 HP, second shot destroyed it by Spall and the ammo cook-off finale
(`HE[Ammo cook-off]: filler=2kg frag=3kg ... damaged=2`) dropped the neighbor
plate 1023.4→1023.1 — final `[AceInternalDamageProbe] PASS (spall crit damage,
ammo cook-off finale, cleanup)`. Transcript:
`/tmp/probe-run-ace-20261216-042411.log`. Offline suite **65,880 checks / 0
failures**.

## Task-50 addendum: timed cook-off pops + burning DoT (2026-12-16)

Pure schedule (`AceCookoffScheduleModel`, golden-proven): ACE pop delays
`max(MinDelay, BaseDelay·exp(−4T))` with T = elapsed/duration, plus the slice
burn tick `rate × intensity × dt`.

Runtime (`AceInternalComponent`): ammo destruction now starts ACE's timed
sequence — immediate first pop, accelerating delays from the ported config,
alternating mini-HE pops (filler share 0.5/planned-pops at random in-bounds
positions, pumped immediately) and a 0.4-scale finale at duration end
(ACE CookoffScale). Burning state (`[Sync] Burning/BurnIntensity`, stack cap
3, 4 Hz ticks): Engine/Fuel auto-ignite on destroy; fire-destroyed components
chain-ignite Fuel/Engine neighbors within 200in at half intensity. ACE's
per-pop shell launches and GMod Ignite visuals are placeholders (log lines;
timed finale replaces the task-48 single-shot finale).

Probe `AceFireProbe`: cook-off pops damage the neighbor monotonically with
counted explosions; ignited fuel drains then burns out alive; weakened
burning fuel destroyed by fire chain-ignites its neighbor. **Live PASS (2026-12-16 04:35, self-serve probe-run):** cook-off sequence
(pops=2, duration 0.939s) damaged the neighbor monotonically with counted
explosions (pops=3 incl. finale); ignited fuel drained 600→420 over its 6 s
burn (30/s × 6 s exact) and burned out alive; weakened burning fuel destroyed
by fire chain-ignited its neighbor (200in, intensity 0.5) — final
`[AceFireProbe] PASS (timed cook-off pops, burning DoT burnout, chain ignition,
cleanup)`. Transcript: `/tmp/probe-run-ace-20261216-043516.log`. Task-48
AceInternalDamageProbe regression PASS with the timed sequence (04:41,
transcript `/tmp/probe-run-ace-20261216-044138.log`). Offline suite
**65,988 checks / 0 failures**, Damage-scope csc clean.

## Task-52 addendum: kill debris + ceramic shatter (2026-12-16)

ACE replaces a killed prop with ONE same-model debris entity (ace_debris,
30 s lifetime, parent velocity + impulse, mass ×3, ERA excluded). This slice
decomposes the plate into N physical chunks instead (Lead task spec):
`AceDebris.SpawnChunksForArmor` builds a unit-cube chunk model via the
Clipper-verified Builder pattern (chained `Model.Builder`, explicit
`Vertex.Layout`, opaque white), scales chunks from the plate bounds
(count = clamp(area/500, 2, 12)), inherits parent velocity plus a
hit-direction burst (callers stamp `AceArmor.LastHitDirection`: gun shots,
spall, HE), spins them, and fades them out over the last 2 s of the 30 s
ACE lifetime. Caps: 12 chunks/kill, bounding radius gate 10in (ACE
DebrisScale), ERA materials never debris. The killed plate GO remains as an
invisible non-colliding wreck (dupe/sync-safe divergence from ACE removal;
renderer hidden, chunks carry the visual).

Ceramic shatter: ACE plays `physics/concrete/concrete_break2.wav` (GMod
stock). No converted ACE sound assets exist in the package yet, so the armor
now attempts `Sound.Play` on that exact path inside a guarded try/catch and
logs the outcome (played vs unavailable with the exact missing path) —
converted sounds remain an Assets-pipeline task.

Probe `AceDebrisProbe`: AP kill of a weakened plate spawns chunks with
forward velocity inheritance and a hidden wreck; chunks clean up after
lifetime; direct huge-energy ceramic hit flags ShatterSound, kills, and
debris. **Live PASS (2026-12-16 05:03, self-serve probe-run):** `AceDebris:
spawned 12 chunks for killed 'ACEDebrisPlate' (area=270900cm2 radius=100in)`,
`maxForwardVel=70in/s`, chunks cleaned up, ceramic hit logged
`ceramic shatter sound played (physics/concrete/concrete_break2.wav)` (the
stock path resolves in-engine) + 12 ceramic chunks, final
`[AceDebrisProbe] PASS (kill debris chunks + velocity inheritance, lifetime
cleanup, ceramic shatter, cleanup)`. Transcript:
`/tmp/probe-run-ace-20261216-050347.log`. Depth probe regression PASS with
debris active (09:07, 8/8 checks incl. HE falloff, spall rear plate, ERA, DU
cook-off, HEAT, APFSDS, APHE; `/tmp/probe-run-ace-20261216-090716.log`).
