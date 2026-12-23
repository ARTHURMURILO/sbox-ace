# Explosion FX: ACE-style procedural blasts (smoke, fire, embers, debris, shockwave)

Date: 2026-12-22. Branch: `stable`. Status: **implemented**; live probe PASS plus existing
HE/cook-off probes PASS; release rebuilt. Supersedes the prefab-only visual limitation in
[he-ammo-audio.md](he-ammo-audio.md) §2 and implements the design in
[explosion-fx-exploration.md](explosion-fx-exploration.md).

## What changed

- New `packages/ace/Assets/ace/core/visuals/AceExplosionFx.csx`:
  - `AceExplosionFx.Spawn( Scene, Vector3 position, double fillerMassKg, GameObject ignoreRoot, string label )`
    builds one layered ACE-style blast from code; returns an `AceExplosionFxResult`
    (class/material/radius/groups/budget/origin/root/errors).
  - Real HE radius from filler mass (`AceDamageMath.CalculateHERadiusMeters`, i.e.
    `filler^0.33 * 8 m`, **no upper clamp**, 1 m floor) picks the recipe: **small** <10 m
    (<~1.95 kg filler), **medium** 10–20 m (~1.95–15.6 kg), **large** ≥20 m
    (≥~15.6 kg). The clamp was removed at user request after playtesting: ~80 kg filler
    (203 mm HE) is a 34 m radius and must dwarf smaller blasts, matching ACE's round
    effect (`ace_scaled_explosion`, unclamped; ACE's cook-off effect caps at 25 m, but
    every path scales alike here). Particle sizes follow the raw radius via
    `k = max(R_in, 80)` with no upper clamp either.
  - Static-ground trace below the blast (`.IgnoreDynamic()`, source ignored, bounded by
    a snap distance `clamp(0.25*R_in, 48, 180) in`): surface detonations snap to
    `hit + normal*3`, pick the ground-material palette and add the ground shockwave
    ring + low dust wave; air bursts stay at the detonation point without shockwave.
  - Layers per blast: glow core, additive fireball, embers, lit main smoke, lit
    material debris chunks, ground ring + dust wave (surface only), delayed lingering
    smoke (staged behind the fireball via effect `StartDelay`: main +0.12 s, lingering
    +0.35–0.55 s), plus a short
    `PointLight` + `AceExplosionFlash` (warm colour; ~0.09/0.12/0.16 s).
  - **Duration knob (separate from size):** soft layers (main smoke, delayed smoke,
    dust wave, shockwave ring) live `LifetimeScale(R) = clamp(R/6, 1, 6)` times longer
    — 20 mm-class (≤6 m) unchanged, 12 m → 2×, 24 m → 4×, huge → 6× cap. Debris uses
    the square root of that factor; fire/glow/embers keep fixed short lives (as in ACE,
    whose ground layers die at ~R/3–2R/3 while flashes stay fixed). So ~80 kg filler
    (34 m) lingers ~26 s instead of the old flat ~5.8 s, while a 20 mm pop is unchanged.
    Root lifetime = 4.4 × scale + 0.5 s.
  - No new assets: engine content textures under `textures/particles/**` only.
- `packages/ace/Assets/ace/combat/AceCombatEffects.csx`: the presentation block of
  `DetonateHe` now calls `AceExplosionFx.Spawn(...)` and logs one summary line.
  `AceVisuals.SpawnExplosion` (the old `explosion_med.prefab` clone) remains only as a
  last-resort fallback if `Spawn` hard-fails (`Ok=false`, not a cap skip). Cap skips do
  not fall back, so heavy chains cannot resurrect prefab spam.
- Unchanged: `AceAudio.PlayExplosion`, `AceShrapnel` hot shrapnel bursts,
  damage/armor/fuse logic. The legacy `AceVisualsProbe` still exercises
  `AceVisuals.SpawnExplosion` as the fallback path.

## Recipes

Particle counts per layer (all `ParticleSphereEmitter` groups; counts are the emitted
burst, bounded by `MaxParticles`):

| layer | texture (`textures/particles/...`) | small | medium | large |
|---|---|---|---|---|
| glow core (additive, 0.22 s) | `flares/light_glow_01` | 3 | 4 | 5 |
| fireball (additive, 0.4–0.95 s) | `flame/explosion/explosion_01` | 22 | 32 | 42 |
| embers (additive, gravity, 0.5–1.4 s) | `flame/fire_embers1` | 26 | 38 | 48 |
| smoke (lit, 2.2–4.2 s) | `smoke/smoke_loop_d` | 14 | 20 | 26 |
| debris (lit, gravity, 1.2–2.3 s) | per palette (below) | 10 | 14 | 18 |
| shockwave ring (additive, 0.34 s) | `particle_ring_wave_10` | 2 | 3 | 4 |
| ground dust wave (lit, 0.9–1.5 s) | `smoke/smoke_loop_d` | 8 | 10 | 12 |
| delayed smoke (lit, `StartDelay` +0.35/0.45/0.55 s) | `smoke/smoke_loop_d` | 4 | 6 | 8 |
| **budget air / ground** | | **79 / 89** | **114 / 127** | **147 / 163** |

Not a particle layer: each root also carries one short warm `PointLight` (`LightColor`
(1, 0.62, 0.28), intensity 5, radius `clamp(R_m * 450/950/1100, 500, 6000)`) plus
`AceExplosionFlash` for 0.09/0.12/0.16 s, matching ACE's short `RenderLight`; it removes
itself after the flash (verified in the probe).

All layer sizes/spreads derive from the visual radius (`k = max(R_in, 80)`):
e.g. fireball puffs grow `0.16k -> 0.5k`, main smoke is born at `0.35k` expanding to
`1.0k` behind the fireball and delayed smoke `0.6k -> 1.0k` (born-big so the cloud
has no gaps), debris chunks
`~6–12 + 0.006–0.02k`, velocities `0.16k–1.15k in/s`. So a 30 mm HE (~3 m radius) is a
small compact burst, a 100–155 mm HE (~12–16 m) a medium fireball + smoke column, and a
big bomb/cook-off (~20–25 m, clamped) the large recipe.

## Materials

Ground trace material via `AceImpactFxBridge.SurfaceKindForHit` (plus raw
sand/snow token overrides) selects smoke/debris palette from ACE's `DustMaterialColor`:

| palette | smoke dark → light | debris tint | debris texture |
|---|---|---|---|
| Concrete (concrete/metal/prop/default) | (0.40,0.35,0.35) → (0.72,0.63,0.63) | (0.34,0.32,0.30) → (0.64,0.60,0.56) | `impact/concrete_chunks` |
| Dirt (dirt/grass/mud) | (0.24,0.20,0.14) → (0.50,0.42,0.29) | (0.28,0.22,0.15) → (0.55,0.44,0.29) | `impact/rock_chunks_01` |
| Sand | (0.62,0.55,0.35) → (0.94,0.87,0.63) | (0.55,0.46,0.29) → (0.86,0.76,0.52) | `impact/rock_chunks_01` |
| Wood | (0.30,0.25,0.17) → (0.60,0.51,0.35) | (0.32,0.23,0.14) → (0.60,0.44,0.27) | `impact/wood_chunks_01` |
| Glass | (0.68,0.72,0.76) → (0.94,0.96,0.99) | (0.48,0.58,0.64) → (0.86,0.92,0.97) | `impact/glass_chunks_01` |
| Snow | (0.76,0.80,0.86) → (0.99,0.99,1.0) | (0.75,0.79,0.85) → (0.98,0.99,1.0) | `impact/rock_chunks_01` |

Fire/glow/ember colours are warm oranges fixed in the recipes; debris/smoke use the
palette.

## Lifecycle, caps and performance

- Root is a local `[NotNetworked]|[NotSaved]` GameObject (`NetworkMode.Never`) built
  disabled and enabled once after every child is configured (no first-frame origin
  flicker). Children are particle groups (`ParticleEffect` +
  `ParticleSpriteRenderer` + `ParticleSphereEmitter`) — see the exploration report for
  why this is scriptable.
- `AceExplosionFxLife` (on the root) destroys the root at delayed-enable +
  4.4 × duration-scale + 0.5 s (longest particle life + margin): ~5.2 s small,
  ~9.7 s for the probe's 3.3 kg medium, ~16.8 s for 20 kg large, ~27.4 s at the 6× cap.
  Smoke staging (two user playtest iterations): alpha-from-0 left clean air for
  ~0.5 s after the fireball; born-visible-at-full-alpha then obscured the fireball
  from frame one. Final: flash/fire first, main smoke joins at +0.12 s via
  `ParticleEffect.StartDelay` (alpha 0.45 → 0.58 peak, born 0.35k expanding behind
  the fireball), lingering smoke at +0.35/0.45/0.55 s (alpha 0.30 → 0.38, born 0.6k).
  Staging uses the effect clock, not the watchdog timer (watchdog ticks lag during
  first-blast hitches — caught by the probe).
- `AceExplosionFx.Registry` (static readonly holder, no scene references): **no live-root
  cap by default** (`DefaultMaxLiveBlasts = 0` = unlimited; removed at user request after
  20 mm autocannon fire visibly waited for old blasts to expire). Roots self-destruct
  after ~5.5–5.8 s, so the live count is bounded by spawn rate × lifetime in practice.
  Setting `Registry.MaxLive > 0` re-enables an opt-in cap (probe use only): over the cap
  `Spawn` returns `Ok=true, Skipped=true, Root=null` and increments `SkippedCap` —
  damage, sound and shrapnel still happen; only the layered visual is skipped.
  `ClearAll(scene)` destroys live roots (probe/cleanup).
- Particle budgets are 79–163 per blast (old prefab had up to 200 fire + 200 sparks +
  smoke per clone); no `ParticleLightRenderer`; one `PointLight` + `AceExplosionFlash`
  per blast, removed after its short flash.

## Verification

- `AceExplosionFxProbe` (new): **PASS**, `docs/reports/logs/ace_explosion_fx_live_probe.log`
  (159 lines, exit 0). Covers: radius/class thresholds (0.05 kg → 2.98 m small,
  3.3 kg → 11.9 m medium, 20 kg → 21.5 m large, clamp 25 m/floor 1 m), palette mappings
  and debris textures, recipe budgets, duration knob pure checks (3 m/6 m → 1×,
  12 m → 2×, 24 m → 4×, 36 m+ → 6× cap), air blast (medium 3.3 kg: ground=no, 6 groups,
  114 particles, light=yes, lifex=1.98×, life 9.7 s), ground blast (medium 8 kg: snapped,
  concrete, 8 groups, shockwave, 127 particles, origin err 3 in), large air blast
  (20 kg: large, 6 groups, 147, lifex=3.58×, life 16.8 s), renderer/sprite wiring
  (enabled groups 6/6 and 8/8 with every group wired; delayed group
  disabled then enabled+wired+alive with 6 particles after its delay), 108/121 live
  particles at 0.65 s, `PointLight`+`AceExplosionFlash` attached on spawn and both gone
  after the short flash, cap test (`MaxLive=4`: 4 spawned, 2 skipped, `SkippedCap 0->2`,
  skipped results `Ok`/rootless), `ClearAll` (0 live after clear), and lifetime cleanup
  (root destroyed at 5.5 s). Combined counters: spawned=13, skippedCap=3, ground=7,
  air=6, live=4 at pass. A concurrent self-test HE shell hit the temporary cap during
  that window and logged `explosion fx skipped=cap live=4 R=11.9m`, while its damage
  checks still passed.
- Integration callers on the final runtime: `AceNpcProbe` **PASS** (22:02:50) — its HE
  shell and direct `DetonateHe` blast both logged `AceCombatEffects ... explosion fx
  class=medium material=Concrete R=11.9m groups=6 particles~114 ground=no ... light=yes
  life=5.7s` and the damage checks are unchanged
  (`docs/reports/logs/ace_npc_probe.log`). `AceCrateCookoffProbe` **PASS** (22:04:35) —
  HE shell, ammo cook-off pop and finale each logged the new blast (small/medium,
  `light=yes`), with pops/finale/removal, Refill removal and witness damage unchanged
  (`docs/reports/logs/ace_crate_cookoff_probe.log`).
- Screenshot: `docs/reports/screenshots/explosion_fx_live.png` — live probe display
  captured right after the marker (fresh medium blast): orange/yellow fireball with a
  white-hot core, embers, flying concrete debris chunks, a dark rising smoke column and
  lingering smoke from earlier blasts (engine textures; no new assets). Shockwave
  ring/dust-wave groups are verified by the probe (and visible in earlier probe frames
  as the low ground band).
- `AceVisualsProbe` fallback path (`AceVisuals.SpawnExplosion` prefab clone) untouched
  by this change.

## Known limits

- **Host-local visuals.** `AceCombatEffects.DetonateHe` is host-authoritative and the
  FX root is `NetworkMode.Never`, so remote clients do not see explosion blasts — the
  same replication gap already documented for missile bodies/trails and other ACE
  presentation. Adding a synced FX broadcast is a separate follow-up.
- **Engine textures, not ACE's Source sprites** (deliberate: the GMod/HL2 particle
  sprites are not in the reference repo/GMod content here; the engine library reads
  well). Look is an approximation tuned in screenshots/playtest, not a 1:1 sprite port.
- **Shockwave is billboard particles** (a growing ring sprite + ground dust wave), not
  a ground-plane mesh; reads as a blast ring/dust band from the player view.
- No water splash layer; no camera shake (no script-visible shake API found in this
  S&box build); ambient-light tinting uses lit smoke rather than sampling
  `AmbientLight`.
- First-use particle pipeline compilation can produce a one-off frame hitch on Linux
  Vulkan (a ~5 s first-blast frame appeared in probe logs, consistent with earlier
  particle/light experiments); later blasts are smooth. Not addressed here.
- Cap skips only occur if a probe/user explicitly sets `Registry.MaxLive > 0` (default
  unlimited); hard failures fall back to the vanilla prefab clone.
- Very large fillers now produce proportionally enormous particle sizes (k follows the
  raw radius with no upper clamp) and, via the duration knob, soft layers linger up to
  ~26 s at the 6× cap. Counts stay bounded by class, but fill-rate cost grows with
  screen coverage and time — accepted at user request (massive ACE-style blasts).
  Tune via `AceExplosionFx.LifeScaleStartMeters` / `MaxLifeScale`.
- Visual tuning (brightness/size/opacity) is empirical; exact per-weapon feel can be
  adjusted in the recipe constants in `AceExplosionFx.csx`.

## First-use freeze investigation (2026-12-22)

User report: a sudden freeze happens when firing guns into stuff, and it pre-dates the
procedural explosion FX. Investigation replayed the captured probe logs (no new code
path was needed to reproduce the pattern) and ranked hypotheses:

1. **First-use asset/render stalls on Linux Vulkan (most likely).** Multi-second
   `Borealis.Vulkan: Frame N took X s; frame thread outside the device` warnings cluster
   at the *first* rendering of new content, not during sustained fire:
   - `ace_ballistics_fx_probe.log`: 9.7 s spike on the first setup frame after the three
     probe `begin` lines, before the first shot resolves; earlier 6.3 s spike at scene
     load.
   - `ace_explosion_fx_live_probe.log`: 5.0 s spike immediately after the first three
     blast roots register/enable (first particle render), 1.9 s at scene load.
   - `ace_crate_update_probe.log` / `ace_crate_cookoff_probe.log`: 6.8 s / 4.8 s spikes
     at probe begin during setup — neither probe is sustained gunfire.
   - `ace_highrpm_physical_probe.log`: only spike ≥2 s is the 2.7 s scene-load spike;
     the 80-shell burst, shell visuals and impact resolution (18:12:53–18:13:00) have
     **no** ≥1 s spikes. Sustained trace/spall/HE logic is therefore not producing
     multi-second stalls in the captured runs.
   Prediction matches the user symptom: in a fresh session the first shots into a
   surface are also the first renders of that shell model, muzzle-flash particles,
   impact decal prefab (per surface kind), spark/shrapnel looks and (for HE) explosion
   particles — each first clone/load/render can stall the frame thread for seconds on
   this editor/Vulkan stack while the GPU queue sits idle (`Graphics reached N of N
   flushed`). Prior reports documented the same class of hitch: first tracer
   `PointLight` hitched ~0.9 s (`playable-combat.md`), first-use prefab clone hitch
   warnings (`impact-surface-notes.md`), long frames around content compile/hotload in
   every editor session (`ballistics-fx.md`).
2. **Synchronous impact-resolution cost (spall/HE traces).** Would predict repeats
   scaling with RPM/penetrations. Not seen at ≥1 s scale in the high-RPM capture; the
   8192-segment spall budget remains a theoretical worst case on dense plate stacks,
   but the logs do not indict it as the reported freeze.
3. **Per-impact prefab clones (decals/muzzle/explosion fallback).** First clones load
   and compile; repeat clones are cached (`GameObject.Clone` prefab caching noted in
   `impact-surface-notes.md`). Contributes to (1), not a per-shot recurring stall.

Conclusion: the freeze is pre-existing first-use render/asset compilation in the
editor play session, triggered by whatever renders first — for live play that is
usually the first shots/impacts, which is why it reads as "firing into stuff freezes".
No fix implemented in this pass (per user sequencing: patch later). Candidate
mitigations when it is picked up: warm up the common first-use set at session start
(one disabled clone+enable+destruct of each decal prefab, muzzle flash, explosion
blast and shell model, off-camera/under the map during load), accepting the stall
moves to startup; or measure in the user's release session whether it repeats every
launch or only until the on-disk shader/pipeline caches are warm. Billboard note:
ACE's Source particles are camera-facing sprites, and S&box particles here render the
same way (`ParticleSpriteRenderer` look-at-camera) — billboard smoke/fire is faithful
to the source technique, not a deviation.

## Evidence index

- `packages/ace/Assets/ace/core/visuals/AceExplosionFx.csx` (runtime module)
- `packages/ace/Assets/ace/combat/AceCombatEffects.csx` (integration + fallback)
- `packages/ace/Assets/tests/AceExplosionFxProbe.csx` (live checks + display)
- `docs/reports/logs/ace_explosion_fx_live_probe.log`
- `docs/reports/screenshots/explosion_fx_live.png`
- `docs/reports/logs/ace_npc_probe.log`, `docs/reports/logs/ace_crate_cookoff_probe.log`
- Design/feasibility background: `docs/reports/explosion-fx-exploration.md`
