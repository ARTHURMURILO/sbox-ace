# Ballistics FX round: bullet holes, visible shrapnel, shell continuation, tracer light, raised caps

Date: 2026-12-18. Status: **live** (probes PASS on the dev project; see evidence below).
This report covers the Lead-owned pieces of the 8-item FX/ballistics batch: items 1, 2,
3 and the item 7 pass-by integration. The other items have their own reports:

- `docs/reports/impact-fx.md` - `AceImpactFx` / `AceShrapnel` helpers and probe
- `docs/reports/passby-audio.md` - pass-by sound assets, `AcePassByTracker`, probe
- `docs/reports/ammo-crates.md` - crate cook-off, in-place crate update, undo labels
- `docs/reports/slag-wrecks.md` - slag wreck physics, freeze and phase-out

## User items in this report

1. Visible bullet holes / decals scaled by shell caliber (e.g. 155 mm AP), visible AP
   spall, shells that do not vanish after puncturing armor/world (replay until stopped
   or detonated), visible shrapnel that is dim red-hot, very fast and gravity-dropped.
2. Limits in penetration/ballistics (multiple penetrations) raised or removed.
3. Tracer light behind shells (light and short), wide/short blur-warp halo around
   shells, plus impact sparks.
7. Sonic crack / incoming-shell "zooming" pass-by audio near the listener, with a
   lesser version for shrapnel (the audio assets and tracker are in `passby-audio.md`;
   this report covers the runtime wiring into `AceProjectileVisual` and `AceShrapnel`).

## Files

New runtime files:

- `packages/ace/Assets/ace/core/visuals/AceShotFx.csx` - bridge between the combat code
  and the impact/shrapnel helpers: `AceImpactKinds` (0 metal, 1 world, 2 player, 3 prop),
  `AceImpactFlags` (same bit values as `AceImpactFx.Flag*`), `AceShotFxEvent`,
  `AceShotReplayKey`, `AceShotReplayData` (deterministic `Build` / `Serialize` /
  `Parse` of the post-first-impact continuation payload) and `AceImpactFxBridge`
  (`ClassifyHit`, `SpawnImpact`, `SpawnShrapnelBurst`, `ClearAll`, live counts).
- `packages/ace/Assets/ace/core/visuals/AceShotReplay.csx` - standalone component that
  replays a shell's continuation after its first impact: keyframed flight positions
  (interpolated along the recorded polyline), the shell model, tracer/glow/light and
  pass-by tracker, then the later impacts' marks + sparks at their recorded times
  (total flight times from the muzzle). Destroys itself at the end of the path.
  Kept separate from `AceProjectileVisual` so existing travel probes and visual
  counts are unchanged.

Modified runtime files (Lead-owned parts):

- `packages/ace/Assets/ace/combat/AceGun.csx` - impact records carry `Normal` and
  `TimeSeconds`; `AceGunFireResult.FxEvents` records every resolved impact (world,
  armor, player, prop, internal, fuse/detonation stops, HEAT slug expiry, HESH gate,
  APHE fuse/stop); `LastImpactFxSerial` / `LastImpactFxData` `[Sync]` properties
  publish the continuation payload when a visible-flight shot resolves; raised caps
  and world-penetration loop (see table).
- `packages/ace/Assets/ace/combat/AceCombatEffects.csx` - raised spall/HE caps,
  per-penetration segment budget, visible spall and HE shrapnel bursts, counters in
  the logs.
- `packages/ace/Assets/ace/combat/AceCombatSystem.csx` - explosion queue pump per
  frame 32 -> 128 with leftovers kept queued for the next pump.
- `packages/ace/Assets/ace/core/visuals/AceProjectileVisual.csx` - tracer-only warm
  `PointLight` behind the shell, wide short glow trail (tracer warm, traceless faint
  cool), pass-by tracker stepped on every substep, local impact mark + sparks on
  the visual's hit.
- `packages/ace/Assets/ace/core/visuals/AceGunFx.csx` - clients watch
  `LastImpactFxSerial` and spawn `AceShotReplay` from `LastImpactFxData`.
- `packages/ace/Assets/ace/core/audio/AceAudio.csx` / `AcePassBy.csx` (audio agent) -
  sound events and tracker; wired from the visual.

Probes:

- `packages/ace/Assets/tests/AceBallisticsFxProbe.csx` - caps, AP two-plate
  continuation replay + later impact marks, spall/explosion shrapnel, HE
  no-replay detonation, pass-by crack through `AceProjectileVisual`.
- `packages/ace/Assets/tests/AceTracerLookProbe.csx` - display probe for the tracer
  light / glow / impact screenshot (slowed 520 in/s 100 mm tracer crossing ~450 in
  to a 3 in RHA plate on a dark backing wall).
- `packages/ace/Assets/tests/AceImpactFxProbe.csx`, `AcePassByProbe.csx` (other
  agents) - helper-level coverage.

## 1. Impact marks (bullet holes)

`AceImpactFx.SpawnImpact(...)` creates a mark on every resolved impact:

- Diameter `clamp(caliberCm * 1.0, 1.2, 22)` inches: 7.62 mm -> 1.2 in, 100 mm ->
  10 in, 155 mm -> 15.5 in, 406 mm -> 22 in. The probe checks the formula, that
  sizes grow with caliber, and that the rendered scorch disc stays within a sane
  0.45-1.35x of the nominal diameter (styles vary the scorch shape on purpose).
- Procedural fallback (no real decals): flattened sphere discs oriented to the hit
  normal (root `Rotation.LookAt(n)`; the thin axis is local X), parented to the hit
  object for props/armor/players and never parented for world surfaces. Marks live
  90 s and are capped at 256 live marks, oldest recycled first; `NotSaved |
  NotNetworked`, `NetworkMode.Never`.
- The look varies with what happened (`AceImpactFx.StyleFor(flags, speed)`), since
  the resolver does not pass a round type: `detonation` (HE/HEAT, `FlagDetonated`)
  is a wide burn with a long orange ring and a pin-sized puncture; `ricochet`
  (`FlagRicochet`) is an elongated graze smear with almost no hole; `ap-dart`
  (`FlagPenetrating` and speed >= 40,000 in/s, i.e. APFSDS-class darts) is a tight
  deep hole with a short white-hot ring and a four-sliver fin cross; `penetration`
  sits in between; `standard` is the plain mark. Every mark is built from two
  overlapping irregular scorch ellipses, a short-lived warm hot ring
  (`AceImpactHotRim`: 0.45 s detonation, 0.22 s plain, 0.12 s ap-dart), an
  off-center dark puncture, and radial crack slivers on marks 2 in or larger
  (6+ for detonations). Offsets, sizes and cracks are derived from a deterministic
  hash of the hit position, so no two marks are identical. `AceImpactFxResult.Style`
  reports which style was used.
- Real `DecalDefinition` decals cannot be loaded from script in this build
  (`ResourceLibrary=missing`; see `impact-fx.md`), so the fallback is what renders.
- Impact sparks: `AceImpactFx.SpawnImpact` also spawns 2-14 tiny `AceShrapnel`
  fragments back out of the surface (`brightHot`, 0.14-0.26 s lifetime) based on
  caliber and flags (more on kills/penetration, fewer on detonations).
- Where they come from: first hits on visible-flight shells are spawned locally by
  `AceProjectileVisual` on each peer; later hits (replay) and every hit of
  hitscan/fallback shots are spawned from `AceGun.HandleResolvedShotFx`. The host
  skips the first impact in its own resolver pass when the shot arrived through
  the visible-flight path to avoid doubling the mark.

Screenshot: `docs/reports/screenshots/fx_impact_and_shrapnel.png` (probe display:
four sizes 7.62 mm / 2 cm-class / 10 cm / 15.5 cm on a 300 in plate; the 13:57 fix
run recaptured it after the disc-orientation bug was fixed).

## 2. Visible shrapnel

`AceShrapnel` fragments are dim red-hot (`brightHot=false` for spall/HE, no
per-fragment light), fast, strongly gravity-dropped, with a short additive trail:

- AP spall (`AceCombatEffects.SpawnSpall`, called for penetrating non-HE/HEAT/HESH
  hits): one visual shard per two spall traces, clamped 4-24 per penetration;
  speed `clamp(spallVelocity * 1.2, 900, 12000)` in/s, spread 0.9 rad, lifetime
  1.4 s, gravity 1000 in/s^2, drag 0.7/s. The ACE spall trace math still owns damage;
  visual shards are cosmetic.
- HE detonation (`AceCombatEffects.DetonateHe`): `clamp(6 + fragMass*6 +
  fillerMass*2, 6, 32)` shards, speed `clamp(fragVel * 0.9, 900, 15000)` in/s,
  spread 1.45 rad, lifetime 2.0 s, gravity 1200 in/s^2, drag 0.9/s, launched
  upward from the blast point.
- Global caps: 64 per burst, 192 live fragments; over-cap bursts drop fragments
  and count them in `Registry.Dropped`. Each fragment steps its own
  `AcePassByTracker` with `shrapnel=true` for the lesser crack.

Log evidence from `ace_ballistics_fx_probe.log`:

```text
AceCombatEffects spall[AP penetration]: traces=50 hits=25 segments=50 velocity=85.4 shards=24
AceCombatEffects HE[HE shell]: filler=3.3kg frag=21.428kg blastPenMul=1 radius=467.1in damaged=1 playersDamaged=0 attacker='Arthur' iterations=1 shards=32
```

## 3. Shells do not vanish on the first penetration

For visible-flight shots the shell is resolved when it arrives (existing model).
The first impact's mark/sparks were already spawned locally by `AceProjectileVisual`.
After resolution, `AceGun` builds `AceShotReplayData` from the result and spawns
`AceShotReplay` on the host, and the same payload is synced (`LastImpactFxData` /
`LastImpactFxSerial`) so clients spawn the replay too:

- The replay starts at the first impact time (`FxEvents[0].TimeSeconds`) and follows
  the remaining resolved path (keys = `[first impact, intermediate points, end]`).
  The shell model / glow / tracer light / pass-by tracker fly to each later impact
  and spawn that impact's mark + sparks at its recorded flight time. Total duration
  is the last key's time (`totalFlight`), e.g. 1.736 s for the two-plate AP probe.
- Stops where the shell ends (stopped, detonated, blocked, ricochet, kill, miss)
  simply have no further keys; the replay ends and destroys itself.
- HE detonating on the first impact produces no continuation, so no replay and no
  serial bump (the probe checks `serial` unchanged and no replay object).
- Hitscan / synchronous shots spawn every impact's FX directly in the resolver
  (no replay object), so both paths are covered.
- Only the shell's post-first-hit continuation is replayed; damage for later plates
  is still applied in the one resolver pass at first-hit arrival. The replay is a
  cosmetic catch-up for the already-resolved path.

Probe evidence (100 mm AP through two 2 in RHA plates, 600 in apart):

```text
AceBallisticsFxProbe AP fired: flight=0.336s pending=1
AceGun '100mmC': shot continuation replay spawned=True keys=3 events=1 duration=1.4s serial=1
AceShotReplay: start 'ACE Shot Replay AP' keys=3 events=1 duration=1.4s tracer=False cal=10cm model='models/munitions/round_100mm_shot.mdl'
AceBallisticsFxProbe AP arrival after 0.341s: outcome=penetrated impacts=2 events=2 plate2=2140.7 totalFlight=1.736s replay=True marks=7 shards=53 dataLen=171
AceBallisticsFxProbe replay FX: replayGone=True impactsSpawned=1 marks=8 marksNow=8
```

`replayGone=True` confirms the replay cleans up after itself; `marks 7 -> 8` is the
later impact's mark appearing through the replay; `shards=53` includes the 24-shard
spall burst and impact sparks. HE control:

```text
AceBallisticsFxProbe HE fired: flight=0.336s serialBefore=1 marksBefore=8
AceBallisticsFxProbe HE arrival: outcome=detonated impacts=1 events=1 serial=1 shards=19 marks=9
```

## 4. Raised limits (item 2)

| Limit | Before | After | Notes |
|---|---|---|---|
| `AceGun.MaxImpacts` (hitscan path) | 8 | 64 | Per-shot hit segments; `FlightMode` uses `FlightMaxSubsteps` separately |
| `TryPenetrateWorld` probe loop iterations | 12 | 32 | Thick world/terrain layers can keep digging |
| `AceCombatEffects.MaxHeIterations` | 8 | 64 | ACE loops until blast power runs out; rescan only when a target dies with power left |
| `AceCombatEffects.MaxFragmentTraces` | 64 | 128 | Matches ACE_Spall's fragment-count cap |
| `AceCombatEffects.MaxSegmentsPerFragment` | 16 | 250 | Matches ACE's depth budget default |
| `AceCombatEffects.MaxSpallSegmentsPerPenetration` | none (unbounded) | 8192 | New safety valve so pathological plate stacks cannot stall a frame; logged when hit |
| Explosion queue pump per frame (`AceCombatSystem`) | 32 | 128 | Leftover explosions stay queued and run on the next pump instead of being dropped; warning text fixed |
| `AceImpactFx.MaxLiveMarks` | n/a (new) | 256 | Oldest recycled first |
| `AceShrapnel` live fragments / per burst | n/a (new) | 192 / 64 | Over-cap droppped and counted |

The world-penetration loop and the resolver caps are the answer to "what limited
penetration": a shot used to stop after 8 impacts (and a world-digging loop of 12
steps). Multi-plate AP now resolves up to 64 impacts; normal stacks are far below
that. Spall traces now get ACE's real 128 x 250 budget, with an 8192-segment
per-penetration safety budget that logs `(segment budget reached)` if ever hit.

## 5. Tracer light and motion-blur halo (item 3)

In `AceProjectileVisual`:

- Tracer rounds (`Tracer == true` or per-round tracer) get a small warm `PointLight`
  child positioned 10 in behind the shell and moved with it each step:
  radius `clamp(130 + caliberCm * 8, 140, 460)` in, color `(1.0, 0.62, 0.30)`,
  intensity `clamp(1.4 + caliberCm * 0.04, 1.4, 2.8)` (100 mm: radius 210 in,
  intensity 1.8; compare the explosion light at 5.0). "Light and short" by
  construction; the replay uses the same light and fades it toward 0.5 over the
  continuation.
- Every round gets a wide short additive glow trail (`BlendMode.Lighten`, white
  texture, world space): tracer = 4.5x shell diameter wide (min 8 in), 0.07 s
  lifetime, warm `(1, 0.78, 0.45, 0.42)` to `(1, 0.5, 0.2, 0)`. Traceless rounds get
  a cool, faint 3x diameter, 0.05 s, alpha 0.1 halo so the air disturbance still
  reads. The original bright core trail stays tracer-only.
- First-use risk: a `PointLight` in an earlier experiment coincided with a frame
  hitch; the dev-editor runs in this batch show long frames around content compile
  and hotload in every session, so the hitch is not attributed to the light
  specifically. No per-fragment light is used on shrapnel; only the single
  per-shell tracer light.

Display screenshot `docs/reports/screenshots/tracer_light_midflight.png`
(captured 14:38:59, `AceTracerLookProbe`): the probe fires slow 450 in/s 100 mm
tracers every 0.30 s from just left of the eye towards a 3 in RHA plate on a
~1100 x 650 in mid-dark backing wall. Because the stream is continuous, any
camera frame has a tracer aged 0.3-0.6 s mid-view (dark shell body, warm glow and
a wide short orange trail) and one aged 0.6-0.9 s close to the plate/wall (warm
light pooling on the plate and wall around it). The captured frame shows exactly
that: a dark 100 mm shell left of the plate with its orange glow/trail, a second
shell at the plate, a warm lit patch on the plate, and the style marks already on
the plate. No separate tracer impact shot is needed: the impact marks and sparks are in
`fx_impact_and_shrapnel.png`.

## 7. Pass-by audio wiring

- `AceProjectileVisual` steps its `AcePassByTracker` on every flight substep with
  `(prev, visualPos, speed, caliberCm, shrapnel: false)`. The tracker checks the
  local player's eye: supersonic shells trigger the caliber-sized sonic crack
  (`large` >= 100 mm, `medium`, `small`) and, when the miss distance is under the
  whistle range, the descending incoming-shell whistle. A 100 mm pass at a 3077.7 in
  miss in the probe plays the crack only (`crackPlayed=True`, `crackSize='large'`,
  `crackEvent='sounds/acf_other/fly/cracks/large.sound'`, no whistle), which is the
  intended distance gating.
- `AceShrapnel` fragments step the same tracker with `shrapnel: true`: clamped to
  the small crack and no whistle, so shrapnel only gets the lesser sound.
- No player / dedicated server: tracker no-ops safely.
- Audio is verified by tracker state and `Sound.Play` result handles, not by ear;
  timing is immediate (no speed-of-sound delay or occlusion). See `passby-audio.md`.

## Live evidence

Probe commands (dev project, one editor at a time, no script edits while a probe
is playing; logs are full transcripts):

```sh
tools/dev/probe-run packages/ace --probe AceBallisticsFxProbe \
  --until 'AceBallisticsFxProbe\] (PASS|FAIL) \(' \
  --log docs/reports/logs/ace_ballistics_fx_probe.log
tools/dev/probe-run packages/ace --probe AceProjectileTravelProbe \
  --until 'AceProjectileTravelProbe\] (PASS|FAIL)' \
  --log docs/reports/logs/ace_projectile_travel_probe.log
tools/dev/probe-run packages/ace --probe AceTracerLookProbe \
  --until 'AceTracerLookProbe\] READY' --wait 0.10 --no-ui \
  --shot docs/reports/screenshots/tracer_light_midflight.png \
  --log docs/reports/logs/ace_tracer_look_midflight.log
```

- **AceBallisticsFxProbe** PASS 14:40:55 / `RESULT OK` (clean single PASS line;
  log `docs/reports/logs/ace_ballistics_fx_probe.log`). The earlier 13:11 run was
  also PASS but its probe cleanup loop logged PASS every frame; fixed with a
  `_finished` guard before this rerun. Final lines: AP arrival after 0.347 s,
  outcome=penetrated impacts=2 events=2 plate2=2140.7 totalFlight=1.736 s
  replay=True marks=7 shards=53; `AceShotReplay: start ... keys=3 events=1
  duration=1.4s`; HE arrival outcome=detonated impacts=1 events=1 serial=1
  shards=15 marks=9 (no replay); pass-by tracer miss=3077.7in crackPlayed=True
  crackSize='large' sounds=1.
- **AceProjectileTravelProbe** PASS 14:43:08 / `RESULT OK` (tracer loadout/crate
  adoption, traceless flight + delayed hit, tracer flight + delayed hit, visuals
  cleanup) after the tracer light/glow changes; log
  `docs/reports/logs/ace_projectile_travel_probe.log`.
- **ACECombatProbe** (gun setup, AP penetration, two-plate continuation, ricochet,
  HE detonation, kill) and **AceContraptionSelfTest** run automatically in every
  play and PASS in all five latest runs (14:24, 14:25, 14:30, 14:40, 14:43).
- **AceImpactFxProbe** PASS 14:31:03 (single `PASS all`, cap `scene=12 mine=12 of
  20`, clear 0, styles AP=penetration / dart=ap-dart / chem=detonation /
  ricochet=ricochet); screenshot `fx_impact_and_shrapnel.png` recaptured 14:31:10
  showing style marks plus red-hot curved shrapnel arcs. Details in
  `impact-fx.md`.
- **AcePassByProbe** PASS 13:07 (52 checks) in `passby-audio.md`.
- **AceTracerLookProbe** RESULT OK 14:39:10; screenshot
  `tracer_light_midflight.png` at 14:38:59.
- **AceCrateCookoffProbe** PASS 14:24:19, **AceCrateUpdateProbe** PASS 13:22,
  **AceAmmoProbe** PASS 14:25:57 (`ammo-crates.md`); **AceSlagPhysicsProbe**
  PASS 14:11:09 and **AceDebrisProbe** PASS 14:13:18 (`slag-wrecks.md`).

## Limits and gaps

- The continuation replay is cosmetic catch-up: damage for later plates and
  detonations is applied in the single resolver pass when the shell first arrives.
  Visual impact times match the recorded flight model, not a live simulation.
- Impact marks are procedural discs, not real decals (`ResourceLibrary` missing).
- Marks are local-only: each peer spawns its own. The replay payload sync is
  single-player host-verified only; a two-client test is still pending.
- Spall/HE shrapnel are host-local visuals, not synced; they do not damage, and
  spall fragments still do not hurt players (damage stays in the ACE spall math).
- The tracer glow/light is a visual approximation (additive trails + point light),
  not an engine radial blur. Tracer colour still does not follow crate colour.
- The tracer light is verified visually only in the bright daytime test arena
  (warm pool on the plate/wall close to the shell); its strength in dark maps or
  on matte surfaces has not been tuned beyond that, and light radius is still in
  engine units guessed from the explosion light (`AceVisuals` uses 400-6000 at
  intensity 5).
- The mark style is inferred from flags and speed because the resolver does not
  pass the round type (AP vs APFSDS is only distinguished by speed >= 40,000 in/s;
  HE and HEAT both read as detonation). Scorch colour is a fixed per-surface
  palette, not sampled from the hit material.
- The engine's "Scene is still referenced 30 s after it was destroyed" play-stop
  warning is pre-existing in older logs and is not caused by this round.
