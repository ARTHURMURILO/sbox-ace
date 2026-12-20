# Physical shells experiment (branch `physical-shells`)

Owner: Lead. Branch: `physical-shells`, cut from `stable` (`b8d1e71` + the two stable
fixes). Purpose: test whether per-shell world objects with progressive impact resolution
are viable in S&box, as an alternative to the frozen-path resolve-at-arrival system.

## Why

Today a fired shell is simulated analytically at fire time (origin, direction, arrival
time), rendered as a client-side prediction, and resolved in one pass at arrival against
the live scene. That pass re-traces from the muzzle, so it can hit things the shell never
reached (a player standing in front of the barrel after the shot) and cannot express
"what the shell reaches, in order". GMod ACE shells are real entities that trace as they
move.

## Design

- **Host-side shell object** (`AcePhysicalShell : Component`) owns the same pure flight
  state (`AceProjectileFlightState`) the resolver uses, steps it every fixed tick, traces
  the segment it just flew, and on the first contact resolves the impact through the
  existing gun resolver, starting from the contact point.
- **The gun stays authoritative** for damage: the shell calls back into `AceGun` with the
  hit context, so armour, HE, spall, penetration continuation and FX keep one code path.
  The resolver's continuation logic still resolves the remainder of the path at that
  moment (documented approximation), but the shell's own contact is the only entry point.
- **Toggle** `AceGun.PhysicalShells` so the old pending-shot path and the shell path can
  be compared on the same probe (A/B).
- **Visual**: the existing predicted shell visual is kept for the first test so only the
  impact ordering changes. A networked shell entity is a later decision.

## Test plan

- Ordering: fire past a wall, then place a target behind the muzzle; the shell must not
  hit it retroactively.
- Accuracy: A/B the same shot (plate downrange) with both modes; damage and impact
  records must match.
- Performance: spawn 1/10/50/200 shells, measure frame and fixed-update cost, and compare
  with the pending-shot path.
- Multiplayer: confirm the visual and the host shell stay consistent, or document the
  gap.

## Performance data (2026-12-19, editor 26.12.18, host probe)

`AceShellPerfProbe` spawns shells directly (no gun log spam) and reports shell traces,
wall time to drain and the frame delta during the burst against an idle baseline.

Ungrouped (first implementation):

| shells | traces/shell | mean frame | baseline |
|---|---|---|---|
| 10 | 667 | 5.77 ms | 8.58 ms |
| 50 | 667 | 10.56 ms | 8.58 ms |
| 200 | 667 | 71.71 ms | 8.58 ms |
| 500 | 519 | 155.27 ms | 8.58 ms |

After conservative sweep grouping (one sphere sweep per 8 steps, exact replay on a
possible hit):

| shells | traces/shell | mean frame | baseline |
|---|---|---|---|
| 10 | 205 | 11.58 ms | 20.97 ms |
| 50 | 205 | 10.81 ms | 20.97 ms |
| 200 | 205 | 72.29 ms | 20.97 ms |
| 500 | 155 | 157.41 ms | 20.97 ms |

After inlining the ACE flight step into the shell (removes one Breen cross-module call per
step; same math, A/B probe re-passed):

| shells | traces/shell | mean frame | best frame | drain |
|---|---|---|---|---|
| 10 | 205 | 6.5 ms | 5.49 ms | 1377 ms |
| 50 | 205 | 6.72 ms | 5.5 ms | 1337 ms |
| 200 | 205 | 42.98 ms | 20.15 ms | 1590 ms |
| 500 | 205 | 91.97 ms | 74.63 ms | 3127 ms |

The baseline in that run was 264 ms (the editor was hitching during the sample), so compare
the best-frame column and the drain times rather than the mean. 500 shells now drain in
3.1 s where the earlier build had not drained after 8 s.

Conclusions:
- Grouping cut traced rays by 3.3x but did **not** change frame time. Tracing is not the
  bottleneck: the per-step script execution (Breen-interpreted loop) is.
- 10 to 50 concurrent shells are cheap, 200 costs roughly 50 ms per frame and 500 roughly
  135 ms, with shells falling behind wall time at 500.
- The next lever is fewer interpreted operations per shell: a manager component that
  advances all shells in one loop, coarser flight steps, or moving the step loop into a
  single pure-model call. Inlining the step removed the cross-module call and improved the
  drain time substantially, which supports that direction.
- Frame-delta baselines are noisy in the editor (one run sampled 264 ms); the best-frame
  column and per-shell trace counts are the reliable numbers.

## Performance mitigations to explore

- Simplified shell visuals and no light or trail beyond a distance.
- Cull updates for shells far from any player, or update at a lower rate.
- Reuse the existing projectile visual instead of a new mesh per shell.
- Cap concurrent physical shells with a fallback to the analytic path.

## QA split (requested by the user)

1. Performance reviewer: find optimisations that do not change the physical shell's
   behaviour or accuracy.
2. Code-quality reviewer: structure, state ownership, duplication with the analytic path,
   and probe quality.

## Parity hardening (final QA round)

Applied after the final reviews:
- Lifetime comes from the flight budget (`maxSteps * stepSeconds * 1.5`, at least 30 s), so
  long artillery arcs are not killed at 30 s.
- Range is clamped before the trace in the per-step path, matching the analytic resolver.
- The shell and the predicted visual each get their own copy of the ignore list, so the
  resolver can no longer mutate the list the visual iterates.
- If the shell cannot be created, the shot falls back to the analytic pending path instead
  of being lost.
- `PhysicalShells` defaults to off (existing probes keep the analytic path); the ACE Menu
  tool opts guns in on this branch, so the experiment is reachable in game.
- The inlined step uses `AceDamageConstants.DragDiv` instead of a magic 40.
- The perf probe now asserts that every burst drains and that grouped sweeps were used.

A Breen pitfall surfaced during this: a branch referencing a variable declared in the
other branch of an `if` is reported at runtime as the generic "This syntax is not
supported" from deferred compilation, not as a compile error.

## Review outcomes (2026-12-19)

Two QA subagents reviewed the first slice. Fixed in the follow-up commit:
- The impact resolution now receives the shell's real flight context: entry speed,
  traveled distance, elapsed time and the fire-time ignore list are handed to
  `ResolveFlight`, which seeds its flight state from them instead of restarting at
  muzzle speed from zero. Penetration and damage at the contact now use the shell's
  actual state.
- The magic `hitPos - dir * 0.5` backoff is gone: the shell passes the segment start it
  came from, so the resolver reproduces the same contact.
- Shell lifecycle guards: unconfigured/pasted shells, non-finite state, zero speed and a
  maximum lifetime; the shell object is marked `NotSaved`/`NotNetworked` with
  `NetworkMode.Never`.
- The pending-shot allocation now only happens on the analytic branch.
- The probe asserts the first resolved impact target (far plate for physical, blocker
  for analytic) and the lane comment matches the code.

Still open from the reviews (next work):
- Extract one shared flight-advance helper used by the gun prediction, the resolver and
  the shell (the duplication is real).
- Dedupe host traces in physical mode (gun prediction, host visual and shell trace the
  same path today).
- Conservative sweep grouping (trace one capsule, replay fine rays only on hit) for an
  estimated 4-8x fewer rays with identical results.
- Pool shells instead of one GameObject per shot for high counts.
- Client predicted first-impact FX can disagree with the host shell; sync or suppress it
  when `PhysicalShells` is on.
- The gun does not track spawned shells, and `PendingShotCount` excludes them.

## Networked shell entity, coverage and performance (2026-12-19 evening)

The remaining shell work is done on `stable`; the physical shell is now a real
networked entity instead of a host-only object with a separate client prediction.

### What changed

- **Networked shell (`AcePhysicalShell`)**: the host creates the shell and calls
  `NetworkSpawn(true, null)` (root `NetworkMode.Object`, `NotSaved`). Launch data is
  synced (`LaunchOrigin/Direction/Speed/Drag/Gravity/StepSeconds/RangeInches/
  LifetimeSeconds/RoundType/CaliberCm/Tracer/Model/Label/LightVisual/HasVisual/
  LaunchGun/LaunchReady`), and the host publishes the state index in `SimStepIndex`.
  The host publishes the launch state via `PublishNetworkLaunch()` right after the
  spawn (so the delta carries the full launch state even if the create snapshot only
  carries defaults); direct host-only users (perf probe) leave the object
  `NetworkMode.Never` and skip sync.
- **Client replica**: every client receives the shell component and simulates the
  same deterministic flight locally for its own presentation. It starts from step 0
  and catches up to the synced `SimStepIndex` (so a late joiner fast-forwards the same
  way), traces each segment with the gun's firing ignores to stop at its own local
  contact, and never calls `OnPhysicalShellImpact`: only the host applies damage. A
  clone/dupe gets a fresh `_physicalShells` list and does not track the original shell.
- **Visuals**: `AceProjectileVisual.SpawnDriven` builds the same shell mesh/trails/
  light/pass-by presentation on a local, non-networked child of the shell root and
  `DriveExternal` advances it from the shell state. The host no longer spawns the
  separate predicted visual for a physical shot, and clients skip the predicted
  `AceGunFx` visual when the synced `LastShotPhysicalShell` flag is set.
- **First-impact FX**: physical-mode `AceShotReplayData.Build(..., includeFirstEvent)`
  puts the first impact at `TimeSeconds 0` into the synced `LastImpactFxData`
  payload; clients spawn the authoritative event from it, while the host spawns it
  directly and skips event 0 in its own local replay. `AceShotReplay` handles an
  events-only payload (a stopping hit with no continuation) without building a
  shell visual.
- **Host prediction removed**: for a physical shot `TryScheduleVisibleFlight` no
  longer runs the full first-hit prediction trace before spawning the shell; the
  shell's own trace is authoritative. Analytic shots (and the physical cap fallback)
  keep the old prediction/visual path unchanged.
- **`MaxImpacts` in stepped flight**: `ResolveFlight` now counts resolved trace hits
  and stops when `MaxImpacts` is reached in `FlightMode` too (previously the cap only
  worked on the hitscan path; physical shells resolve through `FlightMode`).
- **Manager + step math**: a per-scene `AcePhysicalShellSystem : GameObjectSystem`
  advances every registered shell from one `StartFixedUpdate` callback (per-shell
  `OnFixedUpdate` is only a fallback if no system is available). The group advance
  keeps the 8-step conservative sphere sweep but runs the step math in local
  variables, and the drag step is algebraically rewritten as a velocity scale with
  the sqrt skipped when drag is zero; gravity remains on Z (the drift probe caught a
  transient Y-axis mistake during this change before it shipped). Pooling the shell
  object itself is not compatible with a network-spawned entity (one network identity
  per shell); the local visual is capped by `AceProjectileVisual.Registry.MaxLive=48`.

### Probe coverage: `AcePhysicalShellProbe`

`AcePhysicalShellProbe` keeps its original ordering A/B, HE warhead and destroyed-gun
cases and adds: inlined-step drift against the pure `AceProjectileFlightState.Step`
model, multi-plate penetration through the shell path, `MaxImpacts=1` in stepped
flight, and a duplicated gun (GameObject.Clone) while its shell is in flight.

Live PASS at 21:15:39 (`docs/reports/logs/physical_shell_coverage_probe.log`):

- Original cases: physical far=941.8 block=1023.4; analytic far=941.8 block=941.8;
  HE plate=907.9; destroyed-gun case active shells=0.
- Drift: `steps=29 posErr=0in velErr=0in/s drag=0.0002 gravity=600 stepDt=0.002`.
- Multi-plate: `impacts=2 first='PhysShellMultiA' second='PhysShellMultiB'
  A=941.792 B=941.792`.
- MaxImpacts: `MaxImpacts=1 impacts=1 first='PhysShellMaxA' outcome='penetrated'
  A=941.792 B=1023.423` (second plate untouched).
- Duplicated gun: `original pending=1, clone=True clonePending=0`; the original shell
  hit `PhysShellDupePlate` (health 941.792) and `cloneResolved=False`.

### Two-client networked shell: `it_shell_net`

New stage `tests/integration/stages/shell_net.json` and project
`tests/integration/projects/shell_net` (`ItShellNetProbe`, startup scene
`it/shell_net.scene`, no Wirebox/AD3 needed). Host waits for the client's
`ClientReady`, spawns a 50mm RHA plate + 100mmC AP gun via `AceSpawner`, waits for
`ClientBaseline`, fires one scripted physical shell, verifies the authoritative
resolution, waits for `ClientReport`, then cleans up. The client asserts the
networked shell arrived with launch data, its replica trajectory matches the
reference pure model, its local visual attached, the shell disappeared on impact,
the plate health synced, and the authoritative first-impact FX serial and
`LastShotPhysicalShell` flag arrived.

Live PASS 2026-12-19 21:21 (host 1226334 + spawned client 1228246; both closed):

- Host: `host resolved: outcome='penetrated' impacts=1 plateHealth 994.182 ->
  912.551 hostSteps=19 replay=153chars`; `host PASS (networked shell spawned,
  authoritative impact, client report pass='objects=True shell=True visual=True
  gone=True damage=True fxSync=True physFlag=True simSteps=159 driftFail=False')`.
- Client: `client received networked shell: origin=0,0,8000 dir=1,0,0
  speed=18155.4 drag=0.0002 gravity=600 step=0.002 range=20000 simStep=159`;
  `client deterministic flight check: step=159 actual=5687.79,0,7970.149
  reference=5687.79,0,7970.149 dist=0in`; `client shell visual attached`;
  `client received authoritative impact FX serial=1 physical=True replay=153chars`;
  `client saw synced plate damage: 994.182 -> 912.551`; `client PASS (...)`.

Logs: `docs/reports/logs/shell_net_two_client_host.log`,
`docs/reports/logs/shell_net_two_client_client.log`.

### Performance re-measure (`AceShellPerfProbe`, 500 shells, loaded editor)

`docs/reports/logs/shell_perf_final.log` (2026-12-19 21:13, baseline mean 220.03
ms, manager registered = systemCount for every burst, traces/shell = 205):

| shells | drain ms | mean frame ms | best frame ms |
|---|---|---|---|
| 10 | 1548 | 18.21 | 11.04 |
| 50 | 1597 | 24.19 | 5.56 |
| 200 | 3270 | 96.18 | 37.47 |
| 500 | 5977 | 175.8 | 147.61 |

For a same-load comparison, `docs/reports/logs/shell_perf_oldcode_compare.log`
ran the old code (`99dd31d`) at 21:06 with baseline mean 139.47 ms: 200 drain 3394
ms / mean 99.81 ms / min 54.43 ms; 500 drain 7473 ms / mean 219.8 ms / min 189.26
ms; traces/shell 205. Under this load the final build drained 500 shells about 20%
faster and cut the 500-shell mean frame about 20%, with only ~4% at 200. The much
lower earlier table (`shell_perf_inlined.log`: 200 drain 1590 ms / mean 42.98 ms,
500 drain 3127 ms / mean 91.97 ms) was measured on a quieter machine; the machine
was roughly 2x slower in these evening runs (10-shell frame min 11 ms vs 5.5 ms).
The remaining cost is still the interpreted per-step loop; the manager and inlined
step reduce overhead but do not change the 0.002 s flight step or trace counts.

### Offline suites after the changes

- `tests/damage/run.sh`: 66,093 checks, 0 failures.
- `tools/golden-compare/guns/run.sh`: 86 guns, 5,168 checks, 0 failures.
- `tools/golden-compare/points/run.sh`: 149 cases, 200 checks, 0 failures.
- `python3 tools/lua-extract/verify.py`: PASS.
- `python3 tools/asset-pipeline/selftest.py --ace-root ../ArmoredCombatExtended`: OK.
- `release/ace` rebuilt with `prep_release.py`: 2,358 asset files, 93 runtime
  scripts, 198 vmdl / 202 fbx, 96 vmat / 138 png, 215.1 MB.

### Remaining gaps

- Late-joiner mid-flight delivery is supported by the design (the networked shell
  plus synced `SimStepIndex` catch-up) but was not separately live-tested with a
  client joining while a shell is already in the air; the two-client run covers
  post-join receipt and catch-up from step 0 to the host's current index.
- The dupe case is tested with `GameObject.Clone`; full AD3 capture/paste of a gun
  with a shell in flight was not re-run in a staged AD3 project. The shell is
  `NotSaved`, has no Ownable/collider/links and is not referenced by the gun, so AD3
  capture does not include it.
- Client-side visuals of the synced first-impact/later-impact FX events were checked
  through the synced serial/payload and replay spawn path, not by a visual
  screenshot; HE/continuation replay on a remote client remains visually unverified.
- 500 concurrent shells still cost about 148 to 176 ms per frame on this loaded
  machine; practical bursts stay well below 200 shells.
