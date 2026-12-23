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
    `filler^0.33 * 8 m`, clamped 1–25 m) picks the recipe: **small** <10 m
    (<~1.95 kg filler), **medium** 10–20 m (~1.95–15.6 kg), **large** ≥20 m
    (≥~15.6 kg; visual radius still capped at ACE's 25 m).
  - Static-ground trace below the blast (`.IgnoreDynamic()`, source ignored, bounded by
    a snap distance `clamp(0.25*R_in, 48, 180) in`): surface detonations snap to
    `hit + normal*3`, pick the ground-material palette and add the ground shockwave
    ring + low dust wave; air bursts stay at the detonation point without shockwave.
  - Layers per blast: glow core, additive fireball, embers, lit main smoke, lit
    material debris chunks, ground ring + dust wave (surface only), delayed lingering
    smoke (built disabled, enabled by `AceExplosionFxLife`), plus a short
    `PointLight` + `AceExplosionFlash` (warm colour; ~0.09/0.12/0.16 s).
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
| delayed smoke (lit, enabled +0.6/0.8/0.9 s) | `smoke/smoke_loop_d` | 4 | 6 | 8 |
| **budget air / ground** | | **79 / 89** | **114 / 127** | **147 / 163** |

Not a particle layer: each root also carries one short warm `PointLight` (`LightColor`
(1, 0.62, 0.28), intensity 5, radius `clamp(R_m * 450/950/1100, 500, 6000)`) plus
`AceExplosionFlash` for 0.09/0.12/0.16 s, matching ACE's short `RenderLight`; it removes
itself after the flash (verified in the probe).

All layer sizes/spreads derive from the visual radius (`k = clamp(R_in, 80, 985)`):
e.g. fireball puffs grow `0.16k -> 0.5k`, smoke puffs `0.2k -> 0.6k`, debris chunks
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
- `AceExplosionFxLife` (on the root) enables the delayed smoke group at +0.6/0.8/0.9 s
  and destroys the root at 5.5/5.7/5.8 s (longest particle life + margin).
- `AceExplosionFx.Registry` (static readonly holder, no scene references): hard cap
  `MaxLive = 24`; over the cap `Spawn` returns `Ok=true, Skipped=true, Root=null` and
  increments `SkippedCap` — damage, sound and shrapnel still happen; only the layered
  visual is skipped. `ClearAll(scene)` destroys live roots (probe/cleanup).
- Particle budgets are 79–163 per blast (old prefab had up to 200 fire + 200 sparks +
  smoke per clone); no `ParticleLightRenderer`; one `PointLight` + `AceExplosionFlash`
  per blast, removed after its short flash.

## Verification

- `AceExplosionFxProbe` (new): **PASS**, `docs/reports/logs/ace_explosion_fx_live_probe.log`
  (159 lines, exit 0). Covers: radius/class thresholds (0.05 kg → 2.98 m small,
  3.3 kg → 11.9 m medium, 20 kg → 21.5 m large, clamp 25 m/floor 1 m), palette mappings
  and debris textures, recipe budgets, air blast (medium 3.3 kg: ground=no, 6 groups,
  114 particles, light=yes, life 5.7 s), ground blast (medium 8 kg: snapped, concrete,
  8 groups, shockwave, 127 particles, origin err 3 in), large air blast (20 kg: large,
  6 groups, 147), renderer/sprite wiring (enabled groups 5/5 and 7/7; delayed group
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
- Cap skips are silent visually by design (logged as `skipped=cap` when they happen);
  hard failures fall back to the vanilla prefab clone.
- Visual tuning (brightness/size/opacity) is empirical; exact per-weapon feel can be
  adjusted in the recipe constants in `AceExplosionFx.csx`.

## Evidence index

- `packages/ace/Assets/ace/core/visuals/AceExplosionFx.csx` (runtime module)
- `packages/ace/Assets/ace/combat/AceCombatEffects.csx` (integration + fallback)
- `packages/ace/Assets/tests/AceExplosionFxProbe.csx` (live checks + display)
- `docs/reports/logs/ace_explosion_fx_live_probe.log`
- `docs/reports/screenshots/explosion_fx_live.png`
- `docs/reports/logs/ace_npc_probe.log`, `docs/reports/logs/ace_crate_cookoff_probe.log`
- Design/feasibility background: `docs/reports/explosion-fx-exploration.md`
