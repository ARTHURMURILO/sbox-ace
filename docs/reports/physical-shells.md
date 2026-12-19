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
