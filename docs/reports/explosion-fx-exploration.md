# Explosion FX exploration: ACE-style procedural blast instead of the vanilla smoke cloud

> **Implemented (2026-12-22):** the port outlined here landed as
> `packages/ace/Assets/ace/core/visuals/AceExplosionFx.csx`, wired into
> `AceCombatEffects.DetonateHe`. See [explosion-fx.md](explosion-fx.md) for the
> implementation, current live probe, screenshots and evidence. This file stays as
> the feasibility/design record.

Date: 2026-12-22. Status: **feasibility proven live** (script-built layered blast rendered
in-game); port not started. Branch: `stable`.

## TL;DR

- **Why every HE blast looks the same:** `AceCombatEffects.DetonateHe` is the single
  presentation point for every HE/HEAT/APHE/missile/cook-off detonation, and it calls
  `AceVisuals.SpawnExplosion`. That clones one prefab
  (`prefabs/engine/explosion_med.prefab`) and can only scale the root transform and a
  light. S&box particle sizes come from `ParticleEffect.Scale` /
  `ParticleSpriteRenderer.Scale`, not the root transform, so the same dark smoke cloud,
  fire puff and spark burst play every time (see `he-ammo-audio.md` §2).
- **What ACE does:** `ace_scaled_detonation` (cook-offs) and `ace_scaled_explosion`
  (rounds/explosives/missiles) are fully procedural Source `ParticleEmitter` effects:
  glow/flash, fire clouds, embers, debris, material-tinted dust/smoke, ground shockwave
  ring, delayed smoke, dynamic light, screen shake, all driven by the real HE radius.
- **What S&box exposes:** the whole particle stack is public and usable directly from
  `.csx`: `Texture.Load`, `Sprite.FromTexture`, `ParticleEffect`,
  `ParticleSpriteRenderer`, `ParticleSphereEmitter` (and cone/box/ring emitters),
  `ParticleFloat` ranges/curves, `ParticleGradient` colours. No new assets are needed for
  a first pass: the engine content already ships a suitable smoke/fire/ember/glow/ring/
  debris texture library under `textures/particles/**`.
- **Proven live:** `AceExplosionFxProbe` builds a 5-group blast (glow, fire, embers,
  smoke, debris) from code; all 5 engine textures load, all groups emit, 99 particles
  are alive at 0.7 s, and the screenshot shows a layered fireball + embers + debris +
  lingering smoke. Evidence: `logs/ace_explosion_fx_probe.log`,
  `screenshots/explosion_fx_prototype.png`.
- **Effort:** ~**1–1.5 focused days** for a good pass 1 (size/material-aware multi-layer
  blast, integrated, probed, tuned in screenshots/playtest). Optional extras (exact
  ACE/GMod sprites, water splash, HEAT flavor, client replication) add ~0.5–1 day.
  Main work is art tuning and particle-count/cap discipline, not plumbing. Risk:
  low-to-moderate.
- **No exact ACE sprites available locally:** GMod here has no game VPK content and the
  ACE reference repo only ships `materials/ace_effects/vignette.vmt`; pass 1 uses the
  engine's own particle textures. 1:1 sprite parity would need sourcing/converting
  Source textures separately.

## 1. Current implementation and why it looks identical

- `AceCombatEffects.DetonateHe` (lines 95–120) computes
  `fxScale = clamp(pow(fillerMass*12, 0.16), 0.75, 2.2) * 1.8` (≈1.35–3.96, nearly
  constant across calibers) and calls `AceVisuals.SpawnExplosion(hitPos, fxScale)`.
- `AceVisuals.SpawnExplosion` clones `/prefabs/engine/explosion_med.prefab`
  (`smoke_particles` 200–400 smoke sprites + `fire_particles` additive fire +
  `sparky_particles` 20 collision sparks + sound), disables its `RadiusDamage` and
  `SoundBoxComponent`, sets the root `WorldScale`, and adds a `PointLight` +
  `AceExplosionFlash` (0.14 s). The prefab's `TemporaryEffect` owns the clone lifetime.
- Root scale only moves the emitters and lights; the particle `ParticleFloat` curves
  keep the authored sizes (documented in `he-ammo-audio.md` §2). All blasts therefore
  show essentially the same smoke/fire/spark cloud, differing only by yaw and light
  radius.
- Already separate and worth keeping: `AceCombatEffects` spawns ACE hot-shrapnel shards
  (`AceShrapnel.SpawnBurst`) and `AceAudio.PlayExplosion` plays ACE explosion audio.

## 2. What ACE does (GMod reference)

Files:

- `lua/effects/ace_scaled_detonation/init.lua` — server cook-off / `sv_acfdamage.lua:1687`
  calls `ACE_Scaled_Detonation` with `Radius = min(HE radius, 1000 in)`; `sv_acfdamage`
  sets `Normal = -vector_up`.
- `lua/effects/ace_scaled_explosion/init.lua` — round/explosive/missile detonations
  (`roundhe.lua`, `roundaphe.lua`, `roundhefs.lua`, `roundhesh.lua`, `ace_explosive`,
  `ace_missile`, ... call `ACE_Scaled_Explosion`); `ace_heat_explosion` delegates to it.
- `lua/acf/shared/sh_ace_functions.lua` — HE radius `filler^0.33 * 8 * 39.37 in`
  (= `filler^0.33 * 8 m`, already mirrored by `AceDamageMath.CalculateHERadiusMeters`).
- `lua/autorun/acf_globals.lua` — `ACE.DustMaterialColor`:
  Concrete (150,130,130), Dirt (93,80,56), Sand (225,202,130), Glass/Snow (255,255,255),
  Wood (117,101,70), alpha 150.
- `lua/acf/client/cl_acfrender.lua` — `ACE_RenderLight` (dynamic light);
  `cl_soundbase.lua` — `ACE_SBlast`; `sh_ace_functions.lua` — `ACE.ScreenShake`.

Effect structure (`ace_scaled_detonation`, the newer/more detailed one):

- **Radius** = server radius / 39.4 (≈ metres), clamped to `MAX_VISUAL_RADIUS = 25`.
  Class by **filler mass** (`R = filler^0.33 * 8`):
  - small: `R < 10` → filler < ~1.95 kg
  - medium: `10 <= R < 20` → filler ~1.95–15.6 kg
  - large: `R >= 20` → filler >= ~15.6 kg (radius still clamped to 25 m visually)
- `Init`: downward ground trace + water trace; ground material → `DustMaterialColor`
  tinted by ambient light; origin snaps to ground hit; final flash + glow layers;
  `Shockwave` ring on ground (noisy `warp2_warp` ring + smoke ring), `Water` splash if
  water, `Dirt`/`Concrete` debris otherwise; `DelayedSmoke`; dynamic light
  `RenderLight(0, R*450/950/1100, (255,90,15))` for 0.08/0.12/0.16 s; screen shake;
  `SBlast` sound.
- `ExplosionSmall`: glow flare (`orangeflare1`, 0.15 s, 1.5R→97.5R), fire flash
  (`fire_cloud1/2`, 0.15 s, 3R→12R), two dust-streak layers (`ar2_altfire1b` and
  `splash4`, ~`0.5*clamp(6R..10R,3,600)` each, 0.25–0.4 s, gravity −340), two dark smoke
  puffs (0.2/0.3 s, 0→30R / 30R→67.5R, alpha 75–150, gray 50).
- `ExplosionMedium`: glow (`orangeflare1` 0.25 s 1.5R→110R), yellow flare 0.5 s
  1.5R→130R, fire-cloud flashes (`~0.5*clamp(5R,3,600)`), `ar2` fire flashes, dust
  streaks (`~0.5*clamp(8R,3,600)`, gravity −740), embers (`~0.5*clamp(15R,3,600)`,
  0.4–0.7 s, gravity −840), splash4 dust (`~0.5*clamp(2R,3,600)`, 0.7–1.0 s, gravity
  −540), smoke puffs (`~0.5*clamp(0.75R,3,300)`, delayed 0.8–1.15 s, 3.2–5 s, 3R→7R,
  gravity −110R).
- `Shockwave`: ring density ≈ R, velocity 160R, 0.55R/4 s life, 40R→0; smoke ring
  density 12R, velocity 220R, 1.1R/4 s, 5R→55R, tinted smoke color.
- `Dirt`: `9R` cement flecks + `2R` dust puffs (`particles/smokey`), material-tinted.
- `DelayedSmoke`: one staged smoke layer at +0.9 s (3.5–4.2 s life, 3R–7R, gravity
  −110R, smoke tint).
- `ace_scaled_explosion` (rounds) is the same family with slightly different thresholds
  (<7 / <15 / clamp?) and no material dust / delayed smoke; `ACE_Scaled_Detonation` is
  the richer canonical look and what the cook-off path uses.

Sprites used: `effects/fire_cloud1/2`, `effects/ar2_altfire1b`, `effects/splash4`,
`effects/fire_embers1/2`, `effects/splashwake3`, `effects/fleck_tile1/2`,
`effects/fleck_cement1`, `particle/smokesprites_0001-9`, `sprites/orangeflare1`,
`sprites/yellowflare`, `particle/warp2_warp`, `particles/smokey`.

## 3. What S&box exposes (verified in this environment)

Particle prefabs are plain JSON and the particle components are directly script-usable.
From `Sandbox.Engine.dll` / `Sandbox.Graphics.dll` / `Sandbox.System.dll` (public API):

- `Texture.Load(string path, bool)` (also with a filesystem), `Sprite.FromTexture(Texture)`
  / `Sprite.FromTextures(...)`.
- `ParticleEffect`: `MaxParticles`, `Lifetime`, `Scale`, `Alpha`, `InitialScale`,
  `Gradient`, `Brightness`, `Tint`, `InitialVelocity`, `Damping`, `Force`,
  `ForceDirection`, `ForceScale`, `Roll/Pitch/Yaw`, `AngularVelocity`, `ApplyColor`,
  `ApplyAlpha`, `ApplyRotation`, `ApplyShape`, `Space`, `Timing`, `StartDelay`,
  `PreWarm`, `Stretch`, `ParticleCount`, `ParticleBounds`, `Emit(...)`, `Clear()`,
  `ResetEmitters()`, `Step(...)`.
- `ParticleSpriteRenderer`: `Sprite`, `Texture`, `Additive`, `Lighting`, `Shadows`,
  `Opaque`, `Scale`, `DepthFeather`, `FogStrength`, `SortMode`, `Alignment`,
  `TextureFilter`; `ParticleRenderer.ParticleEffect` binds it to an effect.
- Emitters: `ParticleSphereEmitter` (`Burst`, `Radius`, `Velocity`, `Duration`, `Loop`,
  `Delay`, `Rate`, `DestroyOnEnd`, `RadialVelocity`, ...), plus cone/box/ring/model
  emitters; renderers: sprite, light, trail, model, text.
- Value types: `ParticleFloat` (`Constant` / `Range` / `Curve` / `CurveRange`; implicit
  `float`; `ConstantA/B/Value`; `CurveA/B` (`Curve.AddPoint/Fix`); `CurveRange`);
  `ParticleGradient` (implicit `Color`; `Constant`/`Range`/`Gradient`); `ParticleVector3`
  (`X/Y/Z` `ParticleFloat`s, implicit from `Vector3`).
- `Sandbox.Engine.dll` in this install has the full particle implementation; there is no
  custom-prefab requirement. A prefab-authored approach is also possible (JSON, cloned
  with `GameObject.Clone`), but script-built groups avoided new assets and re-indexing.

Engine texture library under `textures/particles/**` (`core/content`):

- smoke: `smoke/smoke_loop_a..e`, `smoke_burst_a..d`, `smoke_curls_a..c`,
  `smoke_wispy_a/b`, `smoke_wispy_burst`, `smoke_static_a/b`
- fire: `flame/flame_01_side/above`, `flame/explosion/explosion_01`,
  `flame/fire_embers1..3`, `flame/ember`, `flame/fleck_ash1..3`
- glow/flare: `flares/light_glow_01..06`, `flares/light_flare_01`,
  `flares/particle_flare_1..8`
- ring/shockwave: `particle_ring_wave*`, `ring_wave_radial`, `noise_ring`,
  `warp5_explosion`, `particle_ring_soft_inner`
- debris: `impact/concrete_chunks`, `brick_chunks_01/02`, `wood_chunks_01`,
  `glass_chunks_01`, `tile_chunks`, `asphalt_chunks`, `rock_chunks_01`, ...
- sparks: `sparks`, `spark_white`; fluids/splash: `fluid/splashwake1/2`,
  `fluid/watersplash_bullet`, `fluid/water_drop`, ...

## 4. Prototype (live evidence)

New probe: `packages/ace/Assets/tests/AceExplosionFxProbe.csx`. It builds one blast root
with five child groups — glow core, additive fireball, embers, lit smoke, debris
chunks — using only engine textures and `AddComponent<ParticleEffect /
ParticleSpriteRenderer / ParticleSphereEmitter>`, then spawns fresh blasts for a camera
screenshot.

Command:

```sh
tools/dev/probe-run packages/ace --probe AceExplosionFxProbe \
  --until 'AceExplosionFxProbe: (PASS|FAIL)' --wait 0.25 \
  --shot docs/reports/screenshots/explosion_fx_prototype.png --allow-dirty
```

Result: **PASS** (`logs/ace_explosion_fx_probe.log`, 102 lines, `RESULT OK exit 0`):

```
textures loaded 5/5: flare glow, fire (explosion_01), smoke (smoke_loop_d),
                     embers (fire_embers1), debris (concrete_chunks)
5 groups created; renderers bound to effects (fxSet=true); sprite anims=1
after 0.7 s: effects=5 liveParticles=99 maxInOne=34
  debris 14, embers 34, smoke 14, fire 34, glow 3
PASS (textures loaded, particle groups alive, layered blast rendered for screenshot)
```

Screenshot: `screenshots/explosion_fx_prototype.png` — fireball with embers + flying
concrete chunks (left), earlier smoke puffs lingering behind/right. This is a rough
first look (fire core is over-bright, smoke not yet material-tinted, no ground
shockwave/delayed smoke, no size classes); it proves the rendering path, not the final
art.

Gotchas found while probing:

- **`Scene.Camera` can be stale on the first play frame.** At setup it reported
  `pos=-267,-380,298 fwd=(0.47,0.64,-0.61)`; by 0.7 s both `Scene.Camera` and
  `Player.FindLocalPlayer().EyeTransform` were `pos=96,384,446 fwd=(-1,0,0)`, which is
  what the camera screenshot actually shows. Frame probe displays from the player eye
  (or re-read the camera after a tick), not the first-frame `Scene.Camera`.
- `Sprite.FromTexture(Texture.Load("textures/particles/...", false))` yields a usable
  sprite (`Animations.Count == 1`); `ParticleSpriteRenderer.Sprite` + `.ParticleEffect`
  binding works when both components are on the same GameObject added before enabling.
- `ParticleEmitter.Delay` did not behave as a simple emission delay in testing (a
  0.08 s delay made smoke absent at 0.7 s); keep `Delay = 0` and stagger via
  `ParticleEffect.StartDelay` or spawning timing instead.
- Root transform scale does not scale particles (same limitation as before); sizes must
  come from `ParticleEffect.Scale` / `ParticleSpriteRenderer.Scale` and emitter spread.
- Avoid `ParticleLightRenderer` (known light hitch noted in `impact-surface-notes.md`);
  one `PointLight` + `AceExplosionFlash` per blast is enough.
- `ParticleEffect.Space` / `Timing` nested enums:
  `ParticleEffect.SimulationSpace.World`, `ParticleEffect.TimingMode.GameTime`;
  `ParticleFloat.ValueType.{Constant,Range,Curve,CurveRange}`,
  `ParticleFloat.EvaluationType.{Life,Frame,Seed,Particle}`.

## 5. Proposed port

New runtime module `packages/ace/Assets/ace/core/visuals/AceExplosionFx.csx` (same
pattern as `AceImpactFx`/`AceShrapnel`: static spawn API + shared `static readonly`
registry, local-only `[NotNetworked]|[NotSaved]` GameObjects, hard caps, no mutable
statics).

### Entry point and call site

```
AceExplosionFx.Spawn( Scene scene, Vector3 position, Vector3 incomingDir,
                      double radiusMeters, string surfaceKind, int seed,
                      bool groundBlast ) -> AceExplosionFxResult
```

- `AceCombatEffects.DetonateHe` (presentation block) computes
  `radiusMeters = AceDamageMath.CalculateHERadiusMeters(fillerMassKg)` (already exists;
  replace the `fxScale` prefab call) and calls `AceExplosionFx.Spawn(...)`.
- Keep `AceVisuals.SpawnExplosion` as an error fallback and for existing probes until
  `AceVisualsProbe` is updated.
- Pass `incomingDir` through `AcePendingExplosion`/`EnqueueExplosion` (or default to
  `Vector3.Up`; gun/missile call sites already know the direction) so the flash/glow
  offsets opposite the approach like ACE's `DirVec`.
- Before spawning: `Scene.Trace.Ray` down from the detonation point (ignoring the
  exploding entity) to find ground, surface normal and surface family via
  `AceImpactFxBridge.SurfaceKindForHit(hit)`; ground blasts use the hit point + normal
  for shockwave/dust; mid-air blasts get the Dirt dust layer only. Water detection
  optional pass 2.

### Size classes (from ACE)

| class | condition | filler mass | examples |
|---|---|---|---|
| small | R < 10 m | < ~2 kg | 20–40 mm HE, grenades, small rockets |
| medium | 10 ≤ R < 20 m | ~2–16 kg | 100–155 mm HE, bombs, small missiles |
| large | R ≥ 20 m (visual clamp 25 m) | ≥ ~16 kg | big bombs, ammo/fuel cook-offs |

`R` is the real ACE radius (`filler^0.33*8 m`), so a 406 mm HE / bomb / cook-off is
visibly much larger than a 30 mm HE — the current `fxScale` formula does not do this.

### Layers per blast (ACE-faithful ordering)

1. **Glow/core flash** — additive flare sprite (0.15–0.25 s, 1.5R→~100R), warm orange.
2. **Fire cloud** — additive flame puffs (0.2–1.0 s, 20–40 puffs, orange→red gradient,
   rising/expanding).
3. **Embers** — additive `fire_embers` (0.4–1.4 s, gravity ~−800, 20–60).
4. **Dust/smoke** — lit non-additive `smoke_loop`/`smoke_burst` puffs, material-tinted,
   grow 80→300 units over 2.2–5 s, alpha in/out; plus 2–3 delayed big smoke puffs
   (+0.8–1.2 s) for the medium/large look.
5. **Debris** — lit chunk sprites per surface family (concrete/brick/wood/glass/...),
   ballistic gravity, tinted per material, 1.2–2.2 s.
6. **Ground shockwave ring** — expanding ring sprite (additive or lit) plus low smoke
   ring along the ground plane when the ground trace hits; skip in mid-air.
7. **Light** — `PointLight` (255,90,15) + `AceExplosionFlash`; ACE durations
   0.08/0.12/0.16 s by size; radius scaled from R (clamped to engine-friendly range).
8. Existing `AceShrapnel` hot shards + `AceAudio.PlayExplosion` stay as they are.
   Camera shake has no script-visible API in this S&box build — skip (or approximate
   later if a camera component hook appears).

Material tint mapping from `AceImpactFxBridge.SurfaceKindForHit` to
`DustMaterialColor`: concrete → Concrete; dirt/grass → Dirt; sand → Sand (add a "sand"
branch or map via raw material); wood → Wood; glass → Glass; metal/prop → Concrete.
Optional ambient tint via the scene's `AmbientLight` component colour.

### Lifecycle, caps, performance

- Build the root disabled, attach/configure all child groups, then enable once
  (existing pattern avoids first-frame origin flicker); add a small
  `AceExplosionFxLife` watchdog destroying the root after the longest particle life
  (~6 s), tracked by the same registry.
- Cap live blast roots (e.g., 24); when over cap, drop the oldest or skip small
  cook-off pops; keep per-group `MaxParticles` bounded (target ≤ ~120 small, ~250
  medium, ~350 large including the ring) so HE spam/cook-off chains stay safe.
- One PointLight per blast, no `ParticleLightRenderer`. Creation cost is ~6–8
  GameObjects + components + property sets per blast (cheap); measure a cook-off chain
  in the probe log if needed.

### Integration/testing plan

1. `AceExplosionFx.csx` + `AceExplosionFxProbe` (extend this probe: small/medium/large
   radii, ground vs air, concrete/dirt/wood material colours, cap/cleanup, duration,
   no exceptions).
2. Swap `AceVisuals.SpawnExplosion` for `AceExplosionFx.Spawn` in
   `AceCombatEffects.DetonateHe`; update `AceVisualsProbe`'s explosion check (currently
   asserts the vanilla prefab clone and disabled `RadiusDamage`/`SoundBoxComponent`).
3. Rerun existing HE probes to confirm the damage path is untouched: `AceVisualsProbe`,
   `AcePlayerHeProbe`, `AceNpcProbe`, `AceFuseProbe`, `AceCrateCookoffProbe`,
   `AceFireProbe`.
4. Screenshots for small/medium/large + material variants; then playtest (30 mm HE,
   100 mm HE, 155 mm HE/bomb, ammo/fuel cook-off chain) and tune brightness, smoke
   opacity/colour, layer counts.

## 6. Effort estimate

| scope | estimate | notes |
|---|---|---|
| feasibility/prototype | done (~1 h) | probe + screenshot; no runtime changes |
| pass 1: `AceExplosionFx` + integration + probe + tuning | **~1–1.5 days** | engine textures; size classes, material tint, ground shockwave, delayed smoke, light; screenshots + playtest |
| optional: exact ACE sprites | +0.5 day | needs Source VTF → PNG → VTEX import; not present in reference repo/GMod install here |
| optional: water splash, HEAT-specific flavor | +0.25–0.5 day | water detection/mapping |
| optional: client replication of explosion FX | +0.5 day | current explosion FX is host-only (same gap as missiles); needs a synced FX event + two-client test |

Risks: low-to-moderate. Everything required is exposed and live-verified; the real
work is iterative art tuning (S&box textures vs ACE's Source sprites) and keeping
particle counts / live roots bounded under cook-off chains.

## 7. Evidence

- Probe: `packages/ace/Assets/tests/AceExplosionFxProbe.csx`
- Log: `docs/reports/logs/ace_explosion_fx_probe.log` (PASS, 102 lines, exit 0)
- Screenshot: `docs/reports/screenshots/explosion_fx_prototype.png`
- Reference: `../ArmoredCombatExtended/lua/effects/ace_scaled_detonation/init.lua`,
  `ace_scaled_explosion/init.lua`, `ace_heat_explosion/init.lua`,
  `lua/acf/server/sv_acfdamage.lua:1687`, `lua/autorun/acf_globals.lua` (dust colors),
  `lua/acf/client/cl_acfrender.lua`, `lua/acf/client/cl_soundbase.lua`
- S&box check: `prefabs/engine/explosion_med.prefab` in the engine content, the managed
  API in `Sandbox.Engine.dll`/`Sandbox.Graphics.dll`, and the existing limitation note in
  `he-ammo-audio.md` §2.
