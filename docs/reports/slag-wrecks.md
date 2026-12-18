# Slag wreck physics: floating and frozen killed props

Date: 2026-12-18. Status: **live validated** (AceSlagPhysicsProbe RESULT PASS, AceDebrisProbe PASS).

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

Because `IgnoreTraces` is not available, the wreck stays solid to traces for its lifetime
and only becomes non-solid at phase-out. A ray through the wreck during its life hits it
(`trace through 'A': hit=True`), which is consistent with ACE debris being a real physics
entity. A kill-path change to keep colliders enabled with `ColliderFlags.IgnoreTraces`
was considered but not taken: the enum member would have to be named in script and the
`PhysicsShape` route is proven unavailable.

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
- **Same-tick spawn and kill.** If a prop is created and killed in the same frame, the
  wreck still pops (108.52 in up, 137 in sideways) and ends with
  `colliders=0 shapes=0 mass=0` frozen. This is a residual edge case, not the reported
  gameplay bug; it is logged by scenario E of the probe as a diagnostic.
- **Frozen props cannot be passively armored.** Armor derivation needs a rigidbody mass,
  and a frozen body reports mass 0, so `TryActivatePassive` refuses it before any of this
  path runs. The frozen scenario in the probe gives the prop armor before freezing it.
- **Joints and constraints are not removed.** ACE removes all constraints before creating
  debris; a welded wreck may stay attached to a contraption. Not tested.
- **Wreck is solid to traces during its lifetime** (see capability table). Only physics
  collision is guaranteed; it becomes non-solid at phase-out.
- **Stale comment.** `AceArmor.OnArmorKilled` still says "Colliders are already disabled by
  the kill path, so the prop is non-solid", which no longer describes the wreck (it is
  solid while falling). Left for the Lead to update to avoid editing during live runs.
