# Slag wreck physics: floating and frozen killed props

Date: 2026-12-18, updated 2026-12-30. Status: **live validated** (AceSlagPhysicsProbe RESULT
PASS, AceDebrisProbe PASS, 2026-12-30).

## Update 2026-12-30: freeze regression and final fix

Commit `82714d0` (2026-12-21, "Armor wear wash; destroyed wrecks stop blocking shots and
props") froze wrecks again to keep them from blocking shots/props. That brought the user
reported bug back, with a second symptom: the kill path still called `DisableColliders()`
on a still-dynamic `Rigidbody`, then `AceDebris.SpawnSlagForArmor` set `MotionEnabled =
false` and no gravity. Removing all shapes from a live dynamic body makes the engine
rewrite the transform to the body offset; on the 900x250x250 shipping container that is
**+108.52 in up and 137 in sideways in one frame** on a pure AP kill (no explosion impulse
needed). The wreck then stayed frozen at that point until phase-out. The shrink/phase-out
itself was intended and is unchanged.

Baseline before this fix: [`logs/ace_slag_baseline_2026-12-30.log`](logs/ace_slag_baseline_2026-12-30.log)
(A/B/E all pop and freeze; mid-air B pops +101.95 in and never falls).

### Fix (current code)

- `AceArmor` kill paths no longer call `DisableColliders()`. Wrecks keep real gravity
  physics: colliders stay enabled, the body is woken (component flags plus direct
  `PhysicsBody` motion/gravity/sleep setters), and the wreck is made non-obstructive:
  - root and every child collider GameObject are tagged `nocollide_props`; the stock
    Sandbox `ProjectSettings/Collision.config` rules give `+ world = Collide`, `+ solid =
    Ignore`, `+ player = Ignore`, `+ ragdoll = Ignore` (all verified live via
    `GetCollisionRule` and pass-through tests);
  - every collider gets `ColliderFlags.IgnoreTraces`, so raw traces, ACE shots, spall and
    tools pass through while the colliders remain live for world contact; the existing
    `AceGun` destroyed-armor pass-through stays.
- Wrecks with no slag (small parts / ERA) freeze the body first and then disable colliders
  (`StopHuskPhysics`), so they do not snap either.
- `AceDebrisChunk` phase-out still freezes the body before disabling colliders and before
  shrinking, and restores scale only after physics is gone.
- `AceArmor.OnStart` skips the old husk collider disable when a live `AceDebrisChunk`
  exists, fixing the same-tick spawn+kill pop/freeze.
- `GameObject.Network.Refresh()` runs after the kill so clients receive the added chunk,
  tags and collider flags.

Files: `packages/ace/Assets/ace/combat/AceDebris.csx`,
`packages/ace/Assets/ace/combat/AceArmor.csx`,
`packages/ace/Assets/tests/AceSlagPhysicsProbe.csx`,
`packages/ace/Assets/tests/AceDebrisProbe.csx`.

### Live evidence (2026-12-30)

- `AceSlagPhysicsProbe`: **PASS** —
  [`logs/ace_slag_physics_probe.log`](logs/ace_slag_physics_probe.log).
  - A ground kill: moved 0.3 in, stays dynamic (10 shapes, 2200 kg, world-only collision);
    trace through the wreck `hit=none`.
  - B mid-air kill: fell 619.9 in, `maxUpStep=0` (was +101.95 in), first velocity
    `-553.7 in/s`, landed z=8000, settled.
  - C stack: top container fell through immediately (`topZ=8000`, `topRise=0` at hide);
    phase-out froze the wreck (`colliders=0 shapes=0 motion=False`) before scaling; hidden
    wreck left no colliders/shapes/renderers and drifted 0.
  - D pre-frozen prop killed in air: fell and landed (mass 129396 kg, known caveat).
  - E same-tick spawn+kill: fell 700 in, `maxUpStep=0`, first shapes=10 (was pop + freeze).
  - F1/F2: wreck fell through a resting container and a container dropped onto a resting
    wreck both passed through; resting objects moved 0.
  - G player-tagged box passed through a resting wreck to the world; wreck unmoved.
- `AceDebrisProbe`: **PASS** —
  [`logs/ace_debris_probe.log`](logs/ace_debris_probe.log): visible slag wreck with
  `nocollide_props` + `IgnoreTraces`, gravity on, trace and second ACE shot pass through,
  phase-out/hide, ceramic shatter, cleanup.
- Offline suites: see [`logs/offline_suites_2026-12-30.log`](logs/offline_suites_2026-12-30.log)
  (damage, guns, points, lua verify, asset selftest).

### Remaining limits

- Frozen-prop wreck mass inflation (129396 kg) remains.
- Joints/constraints are not removed from wrecks.
- Wreck fall/phase-out replication to a remote client was not tested live in this pass
  (`Network.Refresh` was added; the host physics transform is synced as before). Client
  chunk lifetime starts on refresh receipt, so phase-out can lag by an RTT; collider
  tag/flag replication on a large network root is unverified.
- The world-only collision relies on the stock Sandbox `Collision.config` rules, which the
  ACE editor host loads via its `facepunch.sandbox` parent. A host using a game package
  without those rule tags would still fall/settle but keep full prop collisions. Map
  geometry must carry the `world` tag; non-world static geometry is passed through.
- A wreck still moving when phase-out starts (27.5 s after the kill) freezes and shrinks in
  place. Multi-rigidbody models only wake/freeze the primary body.
- Other manual kill-dependent probes (`AceCrateCookoffProbe`, `AceBallisticsFxProbe`,
  `AcePhysicalShell*`, etc.) were not rerun in this pass; auto combat and contraption
  probes passed during the live runs.

## Problem

After commit `01d2de6` ("Give slag wrecks real physics and a phase-out") the user still saw
slagged props, in particular shipping containers, floating in mid-air and frozen after
being killed. The screenshots showed several containers stacked or hovering with nothing
visible under them.

The previous fix re-enabled the killed prop's colliders and set `Rigidbody.MotionEnabled`
and `Rigidbody.Gravity`, added a shrink-out phase, and the probe only checked those flags
right after the kill. It never checked that the wreck actually moved.

## Root cause (reproduced live)

Three separate defects, all in the kill to wreck to hide path:

1. **The wreck could stay frozen in mid-air.** The kill path calls `DisableColliders()`,
   which removes the prop's physics shapes. `AceDebris.SpawnSlagForArmor` re-enabled the
   colliders and set the `Rigidbody` component flags, but the underlying
   `PhysicsBody` could stay keyframed (mass 0, shapes missing, asleep). In the pre-fix
   reproduction a container killed in mid-air moved 108.52 in **up** in one frame and then
   sat still forever: `shapes=0 mass=0 sleep=True`, 400 in above the ground. Setting the
   component flags alone does not convert the body back to a simulating dynamic body, and
   it does not unfreeze a prop that was frozen before the kill (a frozen body reports
   mass 0 and motion/gravity off).
2. **Phase-out scaled a live physics body.** Shrinking the wreck rebuilt its shapes every
   frame while it was still simulating. Measured in the pre-fix run: mass went from
   2200 kg to 102828 kg, velocity reached about -2841 in/s, and the wreck was flung off
   across the map. The scale was also restored at hide while the collider was still solid,
   so anything resting on the wreck popped back up.
3. **The hidden wreck stayed solid.** At the end of the lifetime only the renderers were
   disabled. The colliders and the physics body stayed enabled forever, leaving an
   invisible solid wreck. Other props could rest on it and look like they float in mid-air
   while asleep. Measured: `bottomColliders=1` after hide, and the container stacked on
   top did not fall (it rose 50.68 in instead).

Reference behaviour: ACE GMod removes the killed prop and its constraints, then creates a
fresh `ace_debris` physics entity (mass `max(3 * original, 300)`), inheriting the parent
velocity and applying an impulse. This port keeps the same object as the wreck for
dupe/sync safety and does not remove joints.

## Fix

Files:

- `packages/ace/Assets/ace/combat/AceDebris.csx`
- `packages/ace/Assets/ace/combat/AceArmor.csx` (log wording only; the kill path itself is unchanged)
- `packages/ace/Assets/tests/AceSlagPhysicsProbe.csx` (new live probe)

`AceDebris.SpawnSlagForArmor` wake sequence, after re-enabling the colliders:

```csharp
Rigidbody body = FindBody( armor.GameObject );   // self, then parent, then child
body.MotionEnabled = true;
body.Gravity = true;
if ( body.PhysicsBody.IsValid() )
{
    body.PhysicsBody.MotionEnabled = true;
    body.PhysicsBody.GravityEnabled = true;
    body.PhysicsBody.Sleeping = false;
    body.Sleeping = false;
}
```

The block is guarded by try/catch with a warning log so a future engine API change cannot
break the kill path. `FindBody` covers props whose `Rigidbody` is not on the armor object.

`AceDebrisChunk` now owns the lifetime:

- **Phase-out start:** freeze the body (`Rigidbody.MotionEnabled = false`,
  `Rigidbody.Gravity = false`) and disable the colliders **before** the first scale step.
  The shrink is purely visual.
- **Hide:** freeze again (idempotent), restore the original scale, disable the renderers
  and disable the chunk. No invisible solid is left and nothing can rest on the wreck
  after it disappears.

## Script capability findings

The wreck path relies only on members proven to execute in a Breen script module in the
dev editor:

| Member | Result |
|---|---|
| `Rigidbody.MotionEnabled` set | works |
| `Rigidbody.Gravity` set | works |
| `Rigidbody.Sleeping` set | works |
| `Rigidbody.PhysicsBody.MotionEnabled` set | works |
| `Rigidbody.PhysicsBody.GravityEnabled` set | works |
| `Rigidbody.PhysicsBody.Sleeping` set | works |
| `Collider.ColliderFlags` get and set | works |
| `PhysicsShape.IgnoreTraces` set | **unavailable** in script |
| `Rigidbody.BroadcastToColliders()` / `UpdateBody()` | **unavailable** in script |

At the time of the 2026-12-18 pass, `PhysicsShape.IgnoreTraces` was unavailable in script,
so that fix kept the wreck solid to traces until phase-out (a ray through it hit;
`trace through 'A': hit=True`). The 2026-12-30 update instead uses
`ColliderFlags.IgnoreTraces` on `Collider`, which is script-usable and live-verified (raw
trace through the wreck `hit=none`, second ACE shot reaches the backstop); the current
design is the "Update 2026-12-30" section at the top of this report.

## Live evidence

Probe: `AceSlagPhysicsProbe`, lane ground platform at z=8000, real shipping container
model `models/sbox/warehouse/shipping_container/shipping_container_01.vmdl`
(281.4 x 97.9 x 112.3 in, `ModelCollider`, 10 shapes, 2200 kg).

Final run, `docs/reports/logs/ace_slag_physics_probe.log`, RESULT PASS at 14:11:09:

| Scenario | What it does | Measured |
|---|---|---|
| A ground kill | container resting on the ground is killed | stays put, no upward step, never sleeps in air, mass 2200, shapes 10 |
| B mid-air kill | container killed while falling | fell 625 in, max airborne up step 0, never slept in air, settled at ground (one 8.88 in bounce after impact) |
| C stack leftover | bottom of a stack killed, lifetime shortened to 5 s | wreck stayed put; phase-out: body frozen, shapes 0, colliders 0, scale 0.943 to 0.037; hide restored scale 1; the top container fell 112.11 in to the ground; `bottomColliders=0` |
| D frozen prop | container frozen after armor, then killed in mid-air | after kill `pbMotion=True pbGravity=True pbSleep=False`, fell and settled |

Pre-fix reproduction and diagnostics:

- `docs/reports/logs/ace_slag_physics_probe_diag3.log` (before the fix): B popped 108.52 in
  and froze with `shapes=0 mass=0`; C mass exploded to 102828 kg with the scale shrink and
  the hidden wreck kept 1 collider.
- `docs/reports/logs/ace_slag_physics_probe_diag4.log`: `PhysicsShape.IgnoreTraces` is
  unavailable in script.
- `docs/reports/logs/ace_debris_probe.log`: `AceDebrisProbe` PASS at 14:13:18 (visible
  wreck keeps colliders and gravity, phases out and hides, ceramic shatter path).

Commands:

```sh
tools/dev/probe-run packages/ace --no-take-slot --probe AceSlagPhysicsProbe \
  --until 'AceSlagPhysicsProbe\] RESULT (PASS|FAIL)' \
  --grep 'AceSlagPhysicsProbe' --log docs/reports/logs/ace_slag_physics_probe.log

tools/dev/probe-run packages/ace --no-take-slot --probe AceDebrisProbe \
  --until 'AceDebrisProbe\] (PASS|FAIL) \(' \
  --grep 'AceDebrisProbe|AceDebris' --log docs/reports/logs/ace_debris_probe.log
```

## Offline suites

`tests/damage/run.sh`, `tools/golden-compare/guns/run.sh`,
`tools/golden-compare/points/run.sh`, `python3 tools/lua-extract/verify.py` and
`python3 tools/asset-pipeline/selftest.py --ace-root ../ArmoredCombatExtended` all pass
(exit 0). These suites do not compile `.csx` scripts, so the wreck changes are covered by
the live probes above, not by the offline suites.

## Known gaps

- **Frozen-prop wreck mass inflation.** When a prop that was frozen is unfrozen by the
  `PhysicsBody` setter path, the body reports mass 129396 kg instead of the prop's
  original 2200 kg (PhysX density-derived mass, because the `Rigidbody` mass configuration
  is bypassed). The wreck falls correctly, but it is very heavy. The `PhysicsBody`
  setters are the only script route that actually unfreezes the body.
- **Same-tick spawn and kill.** Fixed 2026-12-30 (see update above): scenario E now falls
  700 in, maxUpStep=0, firstShapes=10.
- **Frozen props cannot be passively armored.** Armor derivation needs a rigidbody mass,
  and a frozen body reports mass 0, so `TryActivatePassive` refuses it before any of this
  path runs. The frozen scenario in the probe gives the prop armor before freezing it.
- **Joints and constraints are not removed.** ACE removes all constraints before creating
  debris; a welded wreck may stay attached to a contraption. Not tested.
- **Wreck is solid to traces during its lifetime.** Fixed 2026-12-30: colliders carry
  `ColliderFlags.IgnoreTraces`, so traces/ACE shots pass through while the colliders stay
  live for world contact. Physically it collides only with the world (`nocollide_props`).
- **Stale comment.** Updated 2026-12-30: `AceArmor.OnArmorKilled`, `AceDebris` and the
  probes now describe the world-only, trace-ignored wreck and the freeze-before-disable
  husk/phase-out rules.
