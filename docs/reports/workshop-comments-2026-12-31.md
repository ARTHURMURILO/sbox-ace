# Steam Workshop comment 2026-12-31: differential applied torque on the wrong wheel axis

Date: 2026-12-31. Engine: 26.12.26. Base: `4aa34b1`. Status: reproduced live, fixed,
probe-verified and **published to the Steam Workshop** on 2026-12-31 (item `3857938310`,
1,962 files, 125,007,060 bytes, Public preserved; change note: "Fixed T-shaped differentials
tilting the wheels and stalling the engine instead of driving."). Publication evidence:
[`logs/workshop_publish_2026-12-31.log`](logs/workshop_publish_2026-12-31.log).

## Comment

Ballsack Dribling (1h ago, screenshot sent by the author):

> **Bug Report: Differential applies torque on the wrong wheel axis (S&box ACE port)**
>
> **Description:** When connecting an Engine -> Gearbox -> T-shaped Differential -> Wheels via
> ACE Link, the wheels do not spin forward/backward when applying throttle. Instead, the torque
> tries to tilt/camber the wheels sideways (leaning the top of the wheels to the left), which
> hits the suspension constraints, locks up the drivetrain, and stalls the engine back to idle
> RPM on any gear.
>
> **Expected Behavior:** The differential should apply angular torque along the wheel's rolling
> axis so the vehicle drives forward/backward.
>
> **Actual Behavior:** Torque is applied along the wrong local axis (rolling/cambering the wheel
> sideways instead of spinning it), causing the drivetrain to bind and bog down the engine
> immediately.

## Verdict

**Real port bug, not a mounting error.** The wheel-drive code applied torque around the
gearbox/differential's own `Right` axis. In this port the converted T-shaped differential
(`1Gear-T-*`, model `transaxial_s/m/l`) renders in its bind pose, which is yawed 90° from the
pose ACE drives in. When the T is mounted the natural way — stem/input toward the gearbox,
outputs to the wheels — its `Right` axis points down the chassis. Torque then rolls the wheels
around the longitudinal axis (camber) instead of about their lateral axle; suspension/hinges
hold them, `CalcWheel` reads ~0, the torque request stays high and the engine is pinned near
idle. The fix makes wheel drive, wheel-speed measurement, braking and reaction torque use the
wheel's rolling axle (snapped to its nearest local axis from the engine/root lateral reference).

## Reproduction

Live editor, new probe `packages/ace/Assets/tests/AceDifferentialAxisProbe.csx`:

- Engine `3.2-B4` (petrol tank linked) -> `4Gear-L-S` inline gearbox (output rearward) ->
  `1Gear-T-S` differential, yawed so its `-Y` stem input faces the gearbox output.
- Two plain 20 in wheel props at the differential's two output nubs (one yawed 180° to mirror
  it), each held by a `HingeJoint` to the frozen differential body about the **world lateral
  axle** `(0, 1, 0)` — a deterministic suspension substitute.
- Engine, tank, gearbox and differential are frozen; gearbox and differential
  `ReactionTorqueScale = 0`; full throttle for 6 s.

Fixture orientation from the logs: `diffRight = (1, 0, 0)` (fore-aft), outputs at
`(-89.2, 1208.0, 3191.6)` and `(-89.2, 1192.0, 3191.6)` (world ±Y), hinge axles `(0, 1, 0)`.

| | Old code | Fixed code |
|---|---|---|
| Engine RPM after 6 s full throttle (idle 900) | **1059.1** (idle-pinned) | **2807.3** (revving) |
| Differential requested torque | 3484.3 Nm (pinned) | 728 Nm (falling) |
| Wheel 0 angular velocity | `(0, 0, 0)` | `(0, 3.5782, 0)` |
| Wheel 1 angular velocity (mirrored 180°) | `(0, 0, 0)` | `(0, 3.5782, 0)` (same direction) |
| Hinged mount drift / links kept | 0 in / 2 | 0 in / 2 |
| Probe result | **FAILED** (4 checks) | **PASS** |

An earlier unconstrained live run before the fix showed the same failure in the free-wheel
form: the wheels spun around the differential's `Right` (fore-aft world X) instead of their
lateral rolling axle; a free wheel reached 8.5 rad/s about X, so the torque axis was clearly
the differential's Right and not the wheel axle.

## Root cause

- `AceGearboxComponent.CalcWheel` and `ActWheel` both used
  `Vector3 axisWorld = WorldRotation.Right` (the gearbox/differential's own Right axis) for
  the wheel-RPM measurement, applied angular velocity, clutch target and brake. Reaction
  torque also used `WorldRotation.Right`.
- The converted `linear_*`/`transaxial_*` gearbox models (inline and transaxial gearboxes,
  including the T differentials) render in the **bind pose**; ACE/GMod's runtime pose is the
  `idle` frame, which rotates `static_prop` +90° about Z. The port's attachment map
  `(x, -z, y)` therefore puts `driveshaftR/L` on local ±X and `input` on local −Y
  (`transaxial_s`: R `(8,0,3.2)`, L `(-8,0,3.2)`, input `(0,-8,3.2)`), whereas GMod's idle
  frame has outputs on ±Y (= Right) and the stem on +X.
- Mounting the T differential stem-to-gearbox requires yawing it 90°; its `Right` then points
  fore-aft. The wheels sit on its outputs left/right, and their rolling axles are lateral. The
  old code applied torque 90° from their axle → camber/lean into the suspension.
- Truck/engine math is not the cause: nested gearbox `Calc`/`Act` inertia and torque split
  match upstream; only the axis was wrong. This also explains why previous single-wheel
  direction tests passed: they used an unconstrained identity wheel at an unrotated gearbox's
  ±X output and measured `omega.Right`; that tests the ratio/sign math but not a transverse T
  mount with the wheel axles on its outputs.

Upstream notes: ACE's own `acf_gearbox` caches `GetRight()` in the wheel's local frame, so it
has the same "gearbox Right is the axle" assumption. ACF-3 has since moved to wheel-owned axes:
[PR #694](https://github.com/ACF-Team/ACF-3/pull/694) links with the target wheel's own Right;
[PR #702](https://github.com/ACF-Team/ACF-3/pull/702) snaps the desired axis to the wheel's
nearest local X/Y/Z axis and adds a per-wheel override. This port adopts the same idea, but
derives the desired axis from the **engine/root lateral reference** rather than the immediate
gearbox Right, because the converted T model's own Right is wrong in the natural mount.

## Fix

`packages/ace/Assets/ace/mobility/AceGearboxComponent.csx`:

- `ResolveAxisReferenceWorld()` returns the linked engine's Right axis for a root gearbox
  (falling back to the gearbox's own Right when no engine is linked). Nested gearboxes inherit
  the parent's reference through `_pendingAxisReference` set before `Calc`/`Act`; no per-link
  serialized data was added.
- `WheelDriveAxis(wheel)` snaps that reference to the wheel's nearest local X/Y/Z axis and
  signs it to agree with the reference. This is the wheel's rolling axle; it also fixes
  mirrored wheels (left/right spin the same way) and wheel props whose axle is on local X or Z.
- `CalcWheel` (RPM measurement) and `ActWheel` (torque, clutch target, brake) use
  `WheelDriveAxis(wheel)`.
- `Act` applies the gearbox reaction torque about the same reference axis instead of
  `WorldRotation.Right`, so a T differential no longer gets a roll reaction about the chassis.
- Removed the dead `_calcAxisWorld` field/assignment.
- Standard inline/transaxial/straight/clutch setups with identity-aligned engine, gearbox and
  wheel axes produce the same world axis as before; the existing mobility probe reproduced
  its old values exactly.

New regression probe: `packages/ace/Assets/tests/AceDifferentialAxisProbe.csx` (+ `.meta`).
It is excluded from `release/ace` by `prep_release.py` like the other tests.

## Verification

| Check | Result |
|---|---|
| `AceDifferentialAxisProbe` on fixed code | **PASS**, `probe-run` RESULT OK (exit 0), see `docs/reports/logs/ace_diff_axis_probe_after.log` |
| same probe on old code (`git checkout` baseline) | **FAILED** (4 checks: engine 1059.1 rpm, wheels `(0,0,0)`), see `docs/reports/logs/ace_diff_axis_probe_before.log` |
| `AceMobilityProbe` regression | **PASS**, RESULT OK (exit 0); throttle values identical to the pre-change log (rpm 958.1, req 74, wheelOmega -5.174), see `docs/reports/logs/mobility_wheel_axis_regression.log` |
| Engine/gearbox script diagnostics | `editor-ctl check`: 0 code errors, 0 script diagnostics |
| Offline suites | all exit 0: damage 66,111 checks, guns PASS, points PASS, Lua fixture verify PASS, asset selftest OK — `docs/reports/logs/offline_suites_2026-12-31.log` |

Test-stability note: one cold `AceMobilityProbe` run sampled its near-threshold throttle check
at idle (900 rpm; historical pass value is 958.1 against a >950 check) while the automatic
combat/contraption probes were running during play start; an immediate clean rerun passed with
the exact baseline values above. No change was made to that probe's threshold.

## Residual limits / follow-ups

- The test rig uses plain cube wheels on hinge joints, not a real tire model/suspension.
  Wheel axle snapping assumes the wheel's rolling axle lies close to one of its local X/Y/Z
  axes (ACF-3 PR #702 has the same 90° snap limitation; it has a builder override, which this
  port does not yet have).
- `WheelSide` still classifies left/right by the gearbox-local Y of the wheel. On a T
  differential mounted stem-to-gearbox both outputs can classify the same side, so
  left/right clutch/brake inputs and Double Differential steering may not split them
  correctly. Plain differential drive (the reported case) is fixed; leave the side/clutch
  split for a follow-up.
- Reaction torque is still applied to the gearbox/differential body rather than the physical
  parent/chassis. Its axis is now the wheel axle, and a welded chassis is expected to absorb
  it as before; no two-client or welded-chassis reaction measurement was added.
- The converted inline/transaxial models remain in their bind pose (not re-exported). Link
  anchors, rope rules and existing saves are unchanged; only the wheel torque axis changed.
- Not tested with a real second client (wheel torque is host physics; client wheels follow
  engine Rigidbody sync as before). The five-family direction matrix was not rerun as a
  separate probe; the inline + automatic paths are covered by `AceMobilityProbe` and the
  T-differential path by the new probe.

## Publication

Published 2026-12-31 17:23:58 UTC to [item 3857938310](https://steamcommunity.com/sharedfiles/filedetails/?id=3857938310)
from `release/ace` using the editor's `Editor.ProjectPublisher` (the same publish path as
the Workshop Publisher UI). The upload took about 60 seconds and staged **1,962 files /
125,007,060 bytes**: the 1,567 previewed files (121 scripts, 2 stylesheets, 394 models,
179 materials, 440 sound variants, 187 sound events, 1 scene) plus 394 model thumbnails and
`metadata.json`.

The public page and changelog now show:

- Updated 31 Dec 2026 17:23:58 UTC (Steam page: 31 Dec @ 9:23am), 20 change notes.
- Change note: `Fixed T-shaped differentials tilting the wheels and stalling the engine instead of driving.`
- Preserved: title `ACE - Unofficial S&box Port (Early Alpha)`, Public visibility,
  tags `addon` / `target_ident:facepunch.sandbox`, thumbnail, description and 673 subscribers.
- Log: [`logs/workshop_publish_2026-12-31.log`](logs/workshop_publish_2026-12-31.log).

## Reply draft

> Good catch — reproduced and fixed. The wheel-drive code was using the differential's own
> Right axis as the spin axis. In the port the T-shaped differential model is rotated 90° from
> ACE's runtime pose, so when its input stem faces the gearbox its Right points fore-aft;
> throttle was applying roll/camber torque around the chassis axis instead of around the wheel
> axle, which your suspension blocked until the engine bogged down to idle. Fixed and now live
> on the Workshop: wheel drive uses the wheel's rolling axle (snapped to the wheel's nearest
> local axis from the engine/drivetrain lateral axis), including mirrored wheels. Verified
> with an Engine -> Gearbox -> 1Gear-T-S -> hinged-wheel test rig: engine revs and both wheels
> spin on the lateral axle. If you still see it after updating, tell me the exact
> gearbox/differential IDs and how the differential and wheels are mounted.
