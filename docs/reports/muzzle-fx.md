# Muzzle FX: ACE-style per-class flash, smoke, sparks, ground dust and rocket backblast

Date: 2026-12-23. Branch: `stable`. Status: **implemented + live-verified** (probe PASS, before/after
camera screenshots). User report: "most guns seem to lack muzzle flash/smoke? like the howitzer
looks kinda dead because of it? (Maybe a little revisit to how ACE does it to replicate 1:1?)"
Follow-up direction from the user: smoke must come out of the barrel and dissipate much faster
than explosion smoke; the blast must not throw physics props around; rocket launchers should
have a backblast.

## What was wrong (before audit)

`AceGunFx.PlayShotFx` -> `AceVisuals.SpawnMuzzleFlash` cloned one stock engine prefab at the
muzzle (`prefabs/weapon_effects/shotgun_muzzleflash.prefab` for C/SBC/SC/AL/HW/RL/MO/GL/FGL,
`rifle_muzzleflash.prefab` otherwise). Those prefabs are tiny, one-size, single-look engine
effects:

- authors' particle scales are 3–6 / 4–12 world units at renderer scale 2, lifetimes 0.1–0.3 s,
  `MaxParticles` 1 per layer and a `TemporaryEffect` that destroys the root after 0.5 s;
- nothing scales with caliber or gun class; there is no smoke cloud, no ground dust, no light
  and no class distinction (7.62 mm MG and 203 mm howitzer showed the same tiny flash);
- for the rest-rebased 203 mm howitzer the validated shot origin is `root + MuzzleOffset`
  (60 in), which is 136 in *behind* the barrel tip (model bounds max X = 196.3 in); the old
  cloned flash therefore appeared inside/behind the gun body, not at the muzzle;
- at gameplay camera distance the clone is a few pixels for ~0.2 s; the before capture
  (`docs/reports/screenshots/muzzle_fx_before_howitzer.png`) shows an idle, dead howitzer
  with no visible flash/smoke at all, and the pre-fix log line reads
  `shot fx muzzle=(-49,550,395.6) ... flash=True 'prefabs/weapon_effects/shotgun_muzzleflash.prefab'`.

The stock prefab clone remains only as a last-resort fallback (`AceVisuals.SpawnMuzzleFlash`
unchanged semantics; `AceGunFx.LastMuzzleFxPath="prefab"`).

## ACE reference and class mapping

GMod ACE fires `lua/effects/ace_muzzleflash/init.lua` per shot. It derives
`Radius = Caliber/8` (caliber in mm), looks up the gun class's `muzzleflash` field in
`ACE.MuzzleFlashes` (registered via `ACE.DefineMuzzleFlash` in `lua/acf/shared/guns/*.lua`;
`Default` fallback), and builds a forward particle stack scaled from `Radius`:

- smoke puffs (`particles/smokey`, growing, with forward velocity + gun velocity),
- additive fire/flare layers (`effects/fire_cloud1/2`, `effects/ar2_altfire1b`,
  `sprites/orangeflare1`, `sprites/yellowflare`, `effects/muzzleflash1..4`, `effects/spark`),
- for classes `C` and `MO` only: `Shockwave()` — a downward `MASK_NPCWORLDSTATIC` trace from
  `Origin + up*Radius` to `Origin - up*Radius*25`, then a radial ground dust ring tinted from
  `ACE.DustMaterialColor` (Concrete/Dirt/Sand/Wood/Glass/Snow), with class `Smult` (C 1.3,
  MO 0.875) and `LTMult` 0.5,
- `ACE.RenderLight(Caliber*75, Color(255,128,48))`,
- screen shake scaled by propellant and player distance (`ACE.ScreenShake`).

S&box has no Source `.pcf`, so every recipe is rebuilt from runtime particle components with
engine content textures (same technique as `AceExplosionFx.csx`). The class data already
carries `MuzzleFlash` (generated from the Lua `muzzleflash` field), so no generated table
change was needed: `AceMuzzleFx.RecipeForData` reads `AceGunClassData.MuzzleFlash`.

| sbox class | Name | ACE Lua source | `muzzleflash` | recipe built | forward groups | ground dust |
|---|---|---|---|---|---|---|
| AC | Autocannon | `autocannon.lua` | `AC` | AC | smoke, fire, sparks, flash | no |
| AL | Autoloader | `autoloader.lua` | `C` | C | smoke, fire, glow, flash, sparks | yes (C) |
| ATR | Anti-Tank Rifle | `atrifle.lua` | `MG` | MG | smoke, fire, sparks, flash | no |
| C | Cannon | `cannon.lua` | `C` | C | smoke, fire, glow, flash, sparks | yes (C) |
| FGL | Flare Launcher | `flarelauncher.lua` | `MO` | MO | smoke, fire, flash | yes (MO) |
| GL | Grenade Launcher | `grenadelauncher.lua` | `MO` | MO | smoke, fire, flash | yes (MO) |
| HMG | Heavy Machinegun | `heavymachinegun.lua` | `MG` | MG | smoke, fire, sparks, flash | no |
| HW | Howitzer | `howitzer.lua` | `C` | C | smoke, fire, glow, flash, sparks | yes (C) |
| MG | Machinegun | `machinegun.lua` | `MG` | MG | smoke, fire, sparks, flash | no |
| MO | Mortar | `mortar.lua` | `MO` | MO | smoke, fire, flash | yes (MO) |
| RAC | Rotary Autocannon | `rotaryautocannon.lua` | `RAC` | RAC | smoke, fire, flash | no |
| RL | Rocket Launcher | `launcher_ammo.lua` | `MO` | MO + **backblast** | smoke, fire, flash + rear smoke/flash/dust | yes (MO + rear) |
| SA | Semiautomatic Cannon | `semiauto.lua` | `AC` | AC | smoke, fire, sparks, flash | no |
| SBC | Smooth-Bore Cannon | `smoothcannon.lua` | `C` | C | smoke, fire, glow, flash, sparks | yes (C) |
| SC | Short-Barrel Cannon | `shortcannon.lua` | `MO` | MO | smoke, fire, flash | yes (MO) |
| SL | Smoke Launcher | `smokelauncher.lua` | `MO` | MO | smoke, fire, flash | yes (MO) |

`Default` (unknown/empty class) runs the AC recipe as a safe small-cannon fallback. The probe
asserts all 16 mappings.

## Recipes implemented (`packages/ace/Assets/ace/core/visuals/AceMuzzleFx.csx`)

Engine textures only (`textures/particles/**`, no new assets): `muzzleflash/muzzleflash.vtex`
(star flash), `flares/light_glow_01.vtex` (warm bloom), `flame/explosion/explosion_01.vtex`
(fire), `smoke/smoke_loop_d.vtex` (lit smoke/dust), `flame/fire_embers1.vtex` (sparks).

| recipe | class size scalar (`sz`) | smoke (lit) | fire (additive) | flash / glow | sparks | ground dust |
|---|---|---|---|---|---|---|
| C | `sz = Radius*0.5` | 6–24 puffs (203 mm: 13), `0.65–1` × 1.2–2.8 s, tight forward plume (25–90·R in/s), 2.6 damping, alpha 0.70 | 6–28 puffs (203 mm: 28), 0.34–0.64 s, sizes 1.5–3.2·R → 8–14·R, brightness 2.8 | 4 glow (2.4–4·R → 8–14·R, 0.28–0.46 s, brightness 5) + 3 star (2–3.2·R → 6–11·R, 0.16–0.28 s, brightness 12) | 5–26 embers, 0.45–1.0 s, gravity 640 | ring 8–110 puffs (203 mm: 110), 0.72 s, Smult 1.3, Concrete palette |
| MO | `sz = Radius*0.25` | 6–24 + 1 puffs, 0.65–1 × 0.9–2.2 s, forward | 4–16 puffs, 0.20–0.36 s | 2 star, 0.12–0.20 s, brightness 8 | — | ring 8–110, Smult 0.875 |
| MG | `sz = max(0.5·R, 2.2+0.9·R)` (7.62: 3.06) | 4 puffs, 0.32–0.95 s, alpha 0.62, tight forward | 3–4 puffs, 0.12–0.22 s | 1–2 star, 0.10–0.16 s, brightness 11 | 3–8 embers, 0.18–0.45 s | no |
| AC | `sz = max(0.5·R, 2.2+0.8·R)` (20: 4.2) | 4 puffs, 0.45–0.9 s, alpha 0.60 | 4 puffs, 0.12–0.22 s | 2 star, 0.10–0.16 s, brightness 11 | 4–10 embers, 0.25–0.55 s | no |
| RAC | `k = max(R, 2.8)` | 4 puffs, 0.55–1.2 s, alpha 0.60 | 3 puffs, 0.12–0.19 s | 2 star, 0.09–0.15 s, brightness 11 | — | no |
| RL | MO forward + backblast | rear jet 8–14 puffs, 0.45–1.1 s, backwards 14–55·R; ground dust ring under the rear | 2 rear fire puffs, 0.14–0.26 s | 2 star at muzzle, brightness 8 | — | MO forward ring + rear backblast dust ring (8–26) |

Deviations from literal ACE, on purpose:

- **Muzzle smoke dissipates much faster than explosion smoke** (user direction): C 1.2–2.8 s,
  MO 0.9–2.2 s, MG 0.42–0.95 s, AC 0.45–0.9 s, RAC 0.55–1.2 s, RL rear 0.45–1.1 s. ACE's
  howitzer smoke lives `3*size/4` ≈ 9.5 s; that read like an explosion cloud, not muzzle smoke.
  Root lifetimes drop accordingly (howitzer 3.15 s, MO 2.55 s, MG 0.82–1.3 s, AC 0.9–1.1 s, RAC
  1.15–1.55 s, RL 2.55 s), which also keeps high-RPM roots bounded.
- **Smoke streams out of the barrel**: spawn anchor is at the muzzle tip (not `-6·Radius`
  behind it) with a narrow lateral spread and forward speed 25–90·R in/s damped at 2.6, so the
  plume rolls forward along the bore and fades; the earlier iteration scattered puffs across
  the sky (see `muzzle_fx_after_howitzer_display.png`, superseded by
  `muzzle_fx_after_howitzer.png`).
- **Low-caliber readability floor**: ACE's raw 7.62 mm sizes are sub-inch and invisible at
  gameplay distance; MG/AC/RAC use the `sz`/`k` floors above (ratios and counts still follow
  the source recipe). This is the only class-scaling deviation.
- **Engine content textures** replace the Source sprites (not packaged in the reference tree).
- **Rocket launcher backblast** is a scripted extension: ACE's `launcher_ammo.lua` only maps
  RL to `MO`; the user asked for a backblast. `AceGunFx` passes a rear venturi origin derived
  from the launcher model's rear bounds extreme; `AceMuzzleFx` adds a backward smoke/dust jet,
  a rear fire flash and a ground dust ring kicked up under the rear (see table). Only 84mmAT4
  is class RL in the current gun database.
- **Muzzle position for the rest-rebased howitzer**: `AceGunFx.ResolveMuzzle` keeps the
  validated shot origin (`root + MuzzleOffset` when the attachment is rejected) for ballistics
  and now refines only the *visible FX* origin to the model's forward bounds extreme (barrel
  tip, +196 in; matches the VMDL `muzzle` attachment `relative_origin 125.76` + barrel bone).
  This is within `AceGunFx.csx` (visual scope); the shot origin in `AceGun.csx` is unchanged
  (the shell still starts inside the barrel, hidden by the model, and exits the tip).
- **Light**: one `PointLight` on the FX root, colour (1, 0.502, 0.188) = ACE (255,128,48),
  radius `clamp(caliber*8, 120, 2400)` in, intensity 6, lifetime `0.07 + 0.0005*caliber`
  clamped 0.07–0.16 s, removed by the existing `AceExplosionFlash`; one light per shot (no
  `ParticleLightRenderer`).
- **Screen shake**: `CameraComponent.AddShake(amplitude, 32 Hz, duration)` gated by
  `dist <= clamp(caliber*40, 220, 9000)` in and ACE's propellant/distance amplitude formula
  (scaled to S&box camera units: `clamp(amp*0.35, 0.12, 7) * distanceFalloff`, duration
  `clamp(amp*0.1, 0.1, 0.8)` s). The camera fold is transient/render-only (never moves the
  player or aim). `AceMuzzleFx.Registry.ShakeEnabled=false` disables it for clean captures.
- **Gun velocity**: smoke/sparks/dust inherit `Rigidbody.PhysicsBody.Velocity * 1.5` (ACE
  `GunVelocity*1.5`), zero for static guns.

## Not throwing anything around (physics safety)

`AceMuzzleFx` is presentation-only: roots and children are `[NotNetworked]|[NotSaved]`
`NetworkMode.Never` GameObjects carrying only `ParticleEffect` + `ParticleSpriteRenderer` +
emitters, an optional `PointLight` + `AceExplosionFlash`, and an `AceMuzzleFxLife` watchdog.
There are **no colliders, no rigidbodies, no physics forces, no impulses, no damage and no
network objects**; nothing in the scene is moved, pushed or spawned physically. Ground dust is
a sprite ring. Camera shake is a render-only camera effect. The separate `AceExplosionFx`
module is likewise sprites + light only; any physical throwing of props/debris elsewhere
(shrapnel/damage physics) is outside this module and untouched by this change. The muzzle FX
also never spawns a physics shell or impact (`AceGunFx` only reads shot metadata).

## Performance and limits

- **One root per shot**, self-destroyed after its longest layer (0.82–3.3 s); no pooling.
  Particle budgets: C 203 mm 184 (incl. 110 dust), C 100 mm ~54 (incl. dust if ground hit),
  MO 120 mm 56 (incl. 35 dust), RL 84 mm 79 (MO 42 + backblast 37), MG 7.62 mm 11, AC 20 mm 14,
  RAC 30 mm 9. Ground dust only exists when the downward static trace hits within
  `Radius*25` (capped 6000 in); off a roof/high muzzle, C loses 110 and MO loses 35 particles.
- **Live-root cap**: `AceMuzzleFx.Registry.MaxLive = 48` by default (O(1) count maintained by
  `AceMuzzleFxLife` on destroy; `Resync`/`CountLive` for probes). Over the cap `Spawn` returns
  `Ok=true, Skipped=true, Root=null`, increments `SkippedCap`, and `AceGunFx` records
  `LastMuzzleFxPath="capped"`; **only the visual is skipped** (shot, ballistics, sound and
  shell continue, no prefab fallback spam). At the measured high rates (7.62 mm MG ~19.9 rps,
  root 0.82 s -> ~17 roots; 20 mm HAC ~22.2 rps, root ~0.93 s -> ~21 roots) the cap is not
  reached. A hypothetical >55 rps stream would skip visuals, never break firing.
- Each group creates one GO + three components and loads an engine `Texture` (cached by
  `Texture.Load`) + `Sprite.FromTexture`; **4 groups/shot** for MG/AC, 3 for RAC, 6 for C, 4–7
  for MO/RL. No `ParticleLightRenderer`, no new assets, no `ParticleEffect.Collision`.
- Root cap/counters live in the `static readonly AceMuzzleFx.Registry` holder (no mutable
  static fields); no cross-scene references are kept by the module. `ClearAll(Scene)` is the
  probe/cleanup path.
- Client-side: `AceGunFx` runs on every peer that observes `ShotCount` changes; FX are local
  visuals (no network traffic) and share the same cap/registry. Client muzzle position uses the
  same attachment/refinement logic; `AceGunFx.LastMuzzleFxPosition` is local per peer.

## Verification

- **Probe** `packages/ace/Assets/tests/AceMuzzleFxProbe.csx` (new) — see result below.
  Covers: all-16 class mapping + spot checks via real gun data; radius/caliber budget scaling;
  direct `AceMuzzleFx.Spawn` builds for C 203 mm, MO 120 mm, MG 7.62 mm, AC 20 mm, RAC 30 mm
  and RL 84 mm backblast (groups, particle budgets, renderer/sprite wiring, live particle
  counts at 0.5 s, ground dust presence/absence per class, light attach + removal);
  end-to-end `AceGunFx` on real 203mmHW, 7.62mmMG, 20mmAC and 84mmAT4 models (diagnostic
  fields, barrel-tip howitzer origin vs `root+MuzzleOffset`, 6/4/4/7 groups, dust/backblast
  layers); a 6-shot MG burst (no cap skips, live roots grow); the live-root cap (3 over-cap
  spawns skipped, `SkippedCap` +3, no roots); `ClearAll`; `VisualFxEnabled=false` gun (fires
  normally, no `AceGunFx`, no FX root); lifetime self-destruction of an MG root; then a display
  loop (howitzer every ~0.85 s, MG burst, AC burst) for the post-marker camera screenshot.
- **Display harness** `packages/ace/Assets/tests/AceMuzzleShotProbe.csx` (new, display only):
  builds the 203mmHW / 20mmAC / 7.62mmMG on the roof relative to the player, fires a cycle
  (MG burst -> AC burst -> howitzer) with follow-up shots around each `SHOT` marker so the
  probe-run camera capture lands within ~0.1–0.3 s of a shot. `--until 'AceMuzzleShotProbe:
  SHOT 203mmHW'` etc. Used for the before/after screenshots.
- **Before screenshots** (authentic old look: temporary 2-line legacy switch forced
  `AceMuzzleFx.Spawn` to fail -> `AceGunFx` prefab fallback + disabled barrel-tip refinement;
  reverted before "after" captures; log lines show `fx=prefab-fallback(...)` and
  `'prefabs/weapon_effects/{shotgun,rifle}_muzzleflash.prefab'`):
  - `docs/reports/screenshots/muzzle_fx_before_howitzer.png` — three idle looking guns, dead
    roof; `muzzle_fx_before_howitzer.log`
  - `docs/reports/screenshots/muzzle_fx_before_mg.png` — `muzzle_fx_before_mg.log`
  - `docs/reports/screenshots/muzzle_fx_before_ac.png` — `muzzle_fx_before_ac.log`
  - `docs/reports/screenshots/muzzle_fx_before_howitzer_oldscreen.png` — the first pre-fix
    capture on the old framing (also shows the unrelated NavForge popup from the first play).
- **After screenshots** (procedural path):
  - `docs/reports/screenshots/muzzle_fx_after_howitzer.png` — the 203 mm howitzer fired: large
    orange fireball at the barrel tip, tight grey smoke plume out of the barrel, warm ground
    dust around the muzzle; no smoke scattered across the sky (that earlier iteration is kept
    as `muzzle_fx_after_howitzer_display.png`); `muzzle_fx_after_howitzer.log`
    (`procedural:C fx=C cal=203mm groups=6 particles~184 shockwave=True light=True`).
  - `docs/reports/screenshots/muzzle_fx_after_mg.png` — 7.62 mm MG burst: muzzle flash + short
    smoke, AC also firing; `muzzle_fx_after_mg.log` (`procedural:MG ... groups=4 particles~11`).
  - `docs/reports/screenshots/muzzle_fx_after_ac.png` — 20 mm AC burst: flash + short smoke at
    the muzzle; `muzzle_fx_after_ac.log` (`procedural:AC ... groups=4 particles~14`).
  - `docs/reports/screenshots/muzzle_fx_probe_live.png` — post-PASS capture from the check
    probe's display loop: the hero "alive" frame — a large orange fireball with a white-hot
    core at the 203 mm barrel tip, a grey smoke cloud rolling forward out of the barrel, and
    the MG/AC muzzle flashes in the same frame (the gun models are lit warm by the flash
    `PointLight`).
- **Probe result: PASS** (2026-12-23 15:34:21, `RESULT OK` exit 0, **194 checks ok / 0 failed**;
  `docs/reports/logs/ace_muzzle_fx_live_probe.log`, 388 console lines; run took 131.4 s
  including a 90.9 s editor relaunch for the added probe object). Verified in that run:
  - all 16 class mappings + recipe normalisation; radius = caliber/8; budget ordering
    C203 (184) > C100 (~54) > AC20 (14) > MG7.62 (11); RL84 forward MO = 42 before backblast;
  - direct builds: C 203 mm 6 groups/184 particles (shockwave Concrete, light, 3.15 s life),
    MO 120 mm 4/56 (shockwave, 2.55 s), MG 7.62 mm 4/11, AC 20 mm 4/14, RAC 30 mm 3/9, RL
    84 mm 7/79 (forward MO 4 + backblast smoke/flash/dust 3, 37 backblast particles; the
    probe measured 23 live backblast-dust particles and 25 forward ground-dust particles at
    0.5 s); all groups enabled with `ParticleSpriteRenderer` sprite + effect wired; C light
    (`PointLight` + `AceExplosionFlash`) attached at spawn and removed by the time the
    howitzer FX is inspected (>1 s later);
  - end-to-end `AceGunFx`: howitzer `procedural:C`, 6 groups / 184 particles, shockwave+light,
    original 84 mm flow `procedural:MO` 7 groups / 79 particles with backblast, MG
    `procedural:MG` 4/11, AC `procedural:AC` 4/14; howitzer FX origin at the barrel tip (bounds
    tip match dist=0 in, 196 in ahead of root, vs the 60 in `MuzzleOffset` shot origin);
  - 6-shot MG burst (3 + 3 shots across two frames): 6 roots spawned by the MG
    (`mgSpawnedDelta=6`; total registry delta 7 includes a concurrent self-test root), 0 cap
    skips, 17 live roots at the check; note `AceGunFx` deliberately plays at most 3 pending
    shots per update, so a single-frame 6-shot burst would only show 3 – real fire cadence
    never bursts >3 in one frame;
  - live-root cap: with `MaxLive=1`, 3 over-cap spawns all returned `Ok+Skipped` with no root
    and `SkippedCap` +3;
  - `ClearAll` -> 0 live roots / registry resynced; a `VisualFxEnabled=false` 100mmC gun fired
    normally with no `AceGunFx` component and no FX roots; direct MG root (0.82 s life)
    self-destroyed and live returned to 0; then the display loop fired the howitzer for the
    post-marker screenshot (`muzzle_fx_probe_live.png`).
  The shared testing scene's auto-probes (`AceCombatSelfTest`, etc.) also fire guns with the
  new FX, so the probe asserts per-gun `LastMuzzleFx*` fields and spawn deltas rather than
  absolute scene-wide root counts; `AceContraptionSelfTest` scenario failures seen in some
  earlier shared transcripts are from that unrelated self-test (it passed in other runs and is
  not touched here). The RL forward ground-dust check needs the muzzle over ground within
  `Radius*25`; the probe places the RL on the centre roof (off a roof edge the forward dust
  legitimately skips, while the backblast dust traces under the launcher's rear).
- Unrelated noise seen in some shared-editor transcripts: `AceContraptionSelfTest` scenario
  fails (other owner's self-test, flaky under hitches), NavForge/GoreRehearsal "script closure
  is no longer current" hotload warnings, and `AceCombatProbe` self-test lines. None are
  produced by the muzzle scripts; the probe's own checks and result are the signal.

## Files changed

- `packages/ace/Assets/ace/core/visuals/AceMuzzleFx.csx` (new) — recipes, particles, ground
  shockwave, backblast, light, shake, registry/cap, lifecycle; public API:
  `RecipeForData`, `UsesBackblast`, `NormalizeRecipe`, `RadiusFor`, `EstimateParticleBudget`,
  `Spawn(...)`, `Describe`, `LiveCount`, `ClearAll`.
- `packages/ace/Assets/ace/core/visuals/AceGunFx.csx` — procedural muzzle FX primary path
  (prefab fallback retained), barrel-tip visual muzzle refinement for rest-rebased howitzers,
  rear origin for RL backblast, new `LastMuzzleFx*` / `LastMuzzleFxPosition` /
  `MuzzleFxSpawned` diagnostics (existing `LastMuzzleFlashOk/Prefab/Error` kept meaningful:
  `LastMuzzleFlashPrefab` = `procedural:<recipe>` or prefab path).
- `packages/ace/Assets/ace/core/visuals/AceVisuals.csx` — comments only; prefab clone remains
  as the fallback path.
- `packages/ace/Assets/tests/AceMuzzleFxProbe.csx` (new) — live verification probe.
- `packages/ace/Assets/tests/AceMuzzleShotProbe.csx` (new) — screenshot display harness.
- `docs/reports/muzzle-fx.md` (this file), `docs/reports/logs/muzzle_fx_*`,
  `docs/reports/logs/ace_muzzle_fx_live_probe.log`, `docs/reports/screenshots/muzzle_fx_*`.
- No generated gun tables edited (`MuzzleFlash` already present); `AceGun.csx` / combat code
  untouched.

## Known limits / follow-ups

- Smoke/fire are engine content textures, not ACE's Source sprites; the look is an
  approximation tuned in live screenshots, not a sprite-exact port.
- No water-splash layer; no layered delayed smoke (muzzle smoke is intentionally short).
- Ground shockwave is a `ParticleRingEmitter` dust ring (billboard sprites + radial velocity),
  not a ground-plane mesh; C/MO only, matching ACE's `Shockwave`.
- The rest-rebased howitzer still *shoots* from `root + MuzzleOffset` (60 in) in `AceGun.csx`
  (combat scope); its visible FX is at the barrel tip (+196 in). A combat-side follow-up could
  use the forward-bounds tip as the shot origin too (would need `AceGun`/probe updates).
- Camera shake (`CameraComponent.AddShake`) and multi-peer local FX were only verified on the
  single-player host probe; two-client visual parity and shake feel are not live-verified.
- At very high sustained fire (>~55 rps for MG-class lifetimes) the 48-root cap skips visuals
  by design; tune `AceMuzzleFx.Registry.MaxLive` if needed.
- `AceMuzzleFx` shares engine textures with `AceExplosionFx`; first-use particle pipeline
  compilation can still hitch once per session (observed editor behaviour, not specific to
  muzzle FX).
