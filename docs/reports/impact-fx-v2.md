# Impact FX v2: material/round-aware marks, real engine decals, self-shot blacklist

Date: 2026-12-18. Status: **live** in the dev project (AceImpactFxProbe,
AceBallisticsFxProbe and AceSelfShotProbe PASS; see evidence below). Supersedes the
v1 write-up in [impact-fx.md](impact-fx.md) (kept for history; its "procedural discs
only" limits no longer apply).

Design look target and algorithm handoff: [drafts/impact/README.md](drafts/impact/README.md),
[drafts/impact/IMPLEMENTATION_ROADMAP.md](drafts/impact/IMPLEMENTATION_ROADMAP.md),
`drafts/impact/impact_recipe.json` and the four draft sheets in that folder. Those
sheets are offline, fully procedural previews (seeded Python renderer plus the game's
own decal PNGs as base textures). The grass/concrete/metal/wood plates in the previews
are **test scaffolding only** and never ship; runtime applies marks to real map
surfaces and props.

## What changed from v1

- v1 drew a flat procedural scorch/hole disc sized only by caliber (`MarkDiameterInches`),
  which made HE 155 mm look like a big grey disc with a central hole and made all round
  types look alike.
- v2 classifies the round (`kinetic`, `dart`, `he`, `heat`, `hesh`, `ricochet`, `flesh`),
  classifies the surface material (grass/dirt, concrete, metal, wood, plastic, glass,
  fabric, ceramic, cardboard, plaster, flesh) and builds each mark from:
  1. a **real engine surface decal prefab** (cloned `/prefabs/surface/<family>-bullet-decal.prefab`
     and scaled to the mark's footprint), as the base layer, plus
  2. **procedural overlays** built in code (`ModelRenderer` primitives with per-surface
     palettes): scorch cores, hot rims, ejecta, clods, clods/turf fringe, cracks, ring
     cracks, shrapnel pocks, paint chips, spall stars, fin slivers, lip slivers, scrapes.
- HE/HESH/ricochet on armor/metal skip the hole-bearing metal decal; HE is a blast
  mark with no central penetration hole everywhere. Player/remote-flesh hits get a
  flesh decal only (no ring, hole, cracks or primitives).
- HE direct hits on painted/armored metal and generic props now draw a single
  medium-grey soot patch (about 0.37 x footprint diameter) instead of the earlier
  near-black outer disc (0.55 x footprint) around a smaller grey disc. Playtest
  feedback: the old two-disc layer read as a large black ring on wooden crates. The
  ejecta streaks, paint chips, cracks, pocks and hot rim are unchanged. (The crates
  in that test classify as prop/metal rather than wood; wood-material detection on
  generic crates is a separate follow-up.)
- First-impact FX ownership moved to the **host resolver** for visible-flight shots;
  local player hits and near-local non-world hits are suppressed (self-shot bug fix).
- Decal clones are parented under the mark root, so they follow moving props and are
  destroyed with the mark on cap recycle, lifetime or clear.

## Archetypes and sizes

`AceImpactFx.ArchetypeFor(roundType, flags, speed)` uses the explicit round type from
the gun/resolver (synced to clients as `LastShotRoundType`). Ricochet flag wins; then
HESH, HE, HEAT/HEATFS/THEAT/THEATFS, APFSDS/APDS/HVAP as dart, AP/APHE/HP/FL as kinetic.
Legacy callers without a round type still infer HE from the detonated flag and dart
from high speed + penetrating; otherwise kinetic.

Footprint diameter in inches before the surface factor:

| Archetype | Formula | 7.62 mm | 100 mm | 155 mm | 406 mm |
|---|---|---|---|---|---|
| kinetic (AP/APHE/HP/FL) | clamp(1.2 + c*0.30, 1.8, 9) | 1.8 | 4.2 | 5.85 | 9 |
| dart (APFSDS/APDS/HVAP) | clamp(0.7 + c*0.24, 1.2, 4.8) | 1.2 | 3.1 | 4.42 | 4.8 |
| HE | clamp(10 + c*2.1, 12, 52) | 12 | 31 | 42.6 | 52 |
| HEAT | clamp(4 + c*1.2, 6, 18) | 6 | 16 | 18 | 18 |
| HESH | clamp(6 + c*2.0, 9, 38) | 9 | 26 | 37 | 38 |
| ricochet (scrape length) | clamp(6 + c*1.3, 8, 30) | 8 | 19 | 26 | 30 |

Surface factors: HE 0.84 on metal/prop, 0.92 on wood, 0.94 on concrete; HESH 0.92 on
metal/prop and 0.86 on grass/dirt; kinetic 0.92 on concrete, 0.95 on dirt/grass; HEAT
1.16 on concrete, 1.08 on wood. The old caliber x 1.0 in ring formula is gone from the
mark path (`MarkDiameterInches` is retained only as a legacy helper).

## Surface classification

`AceImpactFxBridge.SurfaceKindForHit(hit)` prefers the physics shape material
(`hit.Shape.SurfaceMaterial`), then the traced `Surface` resource / base surface name,
then the audio surface name, then the hit kind. Players always map to flesh; ACE
armor, crates and internal components map to metal. Flatgrass terrain reports a
grass/dirt surface, while the map roof/ground collision reports default and maps to
concrete. Live classifier checks (logged by `AceImpactFxProbe`): map roof -> concrete,
Flatgrass terrain -> grass. See `impact-surface-notes.md` for the API research.

## Engine decals: mapping, sizing, orientation, lifetime

| Surface family | Prefab | Natural size (in) |
|---|---|---|
| grass, dirt | `/prefabs/surface/dirt-bullet-decal.prefab` | 8 |
| concrete (incl. "world", default) | `/prefabs/surface/default-bullet-decal.prefab` | 6 |
| metal, prop/other | `/prefabs/surface/metal_bullet-decal.prefab` | 4 |
| wood | `/prefabs/surface/wood_bullet-decal.prefab` | 6 |
| flesh | `/prefabs/surface/flesh_bullet-decal.prefab` | 2 (random definition 2/3/6) |
| plastic / glass / fabric / ceramic / cardboard / plaster | matching `*-bullet-decal` prefab | 3 / 8 / 4 / 8 / 4 / 6 |

- `Decal.Scale = targetInches / naturalInches` (clamped 0.2-9). The actual projected
  face size is read back from `Decal.WorldBounds.Size` (random flesh definitions and
  prefab padding mean nominal size is not exact); `result.DiameterInches` reports it.
- Orientation: the prefab's `Decal` projects along local +X, so the decal is cloned at
  `Rotation.LookAt(-normal)` and `position - normal*0.2`.
- Render install sequence that was verified live: clone with `StartEnabled=false` at
  its world pose, set flags/name/NetworkMode, `Decal.Scale`, `Decal.LifeTime = 90`,
  `TemporaryEffect.DestroyAfterSeconds = 98`, `WaitForChildEffects = false`, then (if
  there is a mark root) set `fx.Parent = root`, restore `WorldPosition`/`WorldRotation`
  through the world setters, then set `fx.Enabled = true`. Do not write the wrapper's
  transform again after enabling; re-setting the transform after enable was observed to
  leave decals invisible even though `WorldBounds` looked valid.
- Wants a decal: all archetypes except HE/HESH/ricochet on metal/prop (the engine metal
  decal contains a central hole; those rounds should read as blast/scab/scrape, not a
  hole). If a clone fails, a surface-tinted procedural base patch is built instead and
  `DecalSource` says `procedural-fallback`.
- Lifecycle: the decal clone is a child of the mark root, so the root's cap recycle,
  lifetime expiry and `ClearAllMarks()` destroy it. `Decal.LifeTime` and the child
  `TemporaryEffect` timer are a backstop. Moving props: the root is parented to the
  hit prop and the decal follows it (checked by the probe).
- Surface palette and overlays are in `AceImpactFx.csx` (`BuildHE`, `BuildHesh`,
  `BuildHeat`, `BuildKinetic`, `BuildRicochet` and the `Add*` helpers). The draft
  sheets use richer art (more strokes/specks/pocks, painted surface beds); the runtime
  implements the same archetype/part logic in engine primitives and is intentionally
  lighter. See "Gaps vs drafts" below.

## Self-shot ring bug

Symptom: firing the cannon into the player's own body left a grey ring/metal mark at
the player; earlier tests with a surviving player produced a red `ACE Impact player`
mark parented to `Arthur`, and the player was launched by the hit impulse.

Cause: for visible-flight shells the local projectile visual traced the arrival and
spawned its own "first impact" FX while the authoritative resolver was resolving the
same impact. On a lethal self-shot the visual's trace could land on the ragdoll limb
(an `AceArmor` object with no `Player` parent), so it classified as metal and spawned a
metal ring; the resolver's player hit was not blacklisted either.

Fix (all in the runtime):

- The host resolver owns first-impact FX: `AceGun.HandleResolvedShotFx` spawns the
  first `FxEvent` with its full resolved data (position, normal, hit object, kind,
  surface family, caliber, flags, round type, direction) and skips the visual's
  pre-resolution guess. `AceProjectileVisual` spawns first-impact FX only on clients
  and now receives the synced `LastShotRoundType` so HE/HEAT/HESH/dart look correct
  there too. Later impacts still come from `AceShotReplay` on all peers.
- `AceShotFxEvent.SelfHit` is captured by the gun before `Player.OnDamage` is called
  (the local player may be dead/invalid/ragdolled by the time FX spawns) and passed
  through `AceImpactFxBridge.SpawnImpact`; `SpawnImpactResult` suppresses self hits,
  counts them in `Registry.SuppressedCount`, and creates no mark or decal.
- `AceImpactFx` also suppresses a non-world, non-flesh hit whose position is within
  12 in of the local eye/camera (client-side self hits / ragdoll limbs right at the
  camera); player/flesh detection is based on the hit object or `flesh` surface
  family. The guard was narrowed from 42 in after QA review so nearby props, crates
  and plates within arm's reach still get marks, sparks and decals.
- Shooter protection removed (user request): ignore lists skip nothing in the
  shooter's hierarchy, and the HE player target loop no longer skips the attacker.
  `AceShooterSelfDamageProbe` PASS: AP from a player-parented gun lowered health, and
  the player's own HE blast did too (`playersDamaged=1`, 200000 -> 195389.4).
- Remote/other-player hits now get a **flesh decal only** (`flesh-bullet-decal`, no
  ring, hole, cracks or primitives). Local player hits are blacklisted outright.

Live evidence (`docs/reports/logs/ace_self_shot_probe.log`,
`AceSelfShotProbe`): a 155 mm HE shell with zero filler fired from the local player's
own gun into their own torso at 180 in. Result: pre-shot ray hit `Arthur` (classify=2,
surface=flesh); resolver logged `hit player 'Arthur' region=torso rawDamage=4288.3
attacker='Arthur' health=100->0 killed=True`; event was `kind=2 surface='flesh'
round='HE' selfHit=True`; after 2.1 s the player was invalid (`playerValid=False
localNow=False`), marks stayed 0 (spawned delta 0, decals delta 0), suppressed counter
went +1. PASS. The non-lethal local-player suppression path and remote-flesh
decal-only path are also checked in `AceImpactFxProbe` (self/local-player hit
blacklisted; flesh mark primitives=0).

## Overpenetration through props (verified)

A 100 mm AP shell fired through a thick plain prop crate (passive armor activated on
first hit) continues out the far side and damages ACE armor plates 6 in and 130 in
behind it (`AceOverpenProbe` PASS, `docs/reports/logs/ace_overpen_probe.log`): the
resolver logs three impacts (crate, near plate, far plate), all three FX events at
their hit positions, and both plates lose health. The shot is a genuine visible
flight (`LastShotVisibleFlight=True`, pending=1) resolved by the host at arrival.

Related visual fix: when the second impact arrives within 3 ms of the first (a thin
plate right behind the entry face), the continuation replay used to start the shell
at the entry face and teleport it across the object in one frame, smearing the trail
through the prop. `AceShotReplayData.Build` now starts that continuation at the
second point, so the replay shell appears where the round actually continued.

Note: the shooter is NOT protected from their own shots. `BuildFiringIgnores` used to
ignore the weapon's root (the player for a held gun), and the engine's hierarchy
ignore then hid the player as well; contraption parts under the player had the same
effect. Nothing in the shooter's hierarchy is ignored now, and the HE target loop no
longer skips the firing player. Self damage works for rounds and for your own HE
(`AceShooterSelfDamageProbe` PASS): a player-carried gun's AP hit and the player's own
HE detonation both lower their health. The impact FX for a local-player hit is still
suppressed, so you take the damage without a ring pasted over your camera.

## Performance pass (full-auto)

Autocannons and rotary guns expose the impact path's cost: many marks per second,
each a decal prefab clone plus overlay primitive GameObjects, sustained at the live
cap. Changes in `AceImpactFx` (and two small allocation fixes elsewhere):

- **Full-auto coalescing:** a mark at the same spot (6 in) within 0.3 s is skipped
  (`CoalescedCount`, `AceImpactFxResult.Coalesced`). Probe: 40 same-spot impacts
  create 1 mark and coalesce 39.
- **Decal budget:** at most 96 concurrent real engine decals (`MaxLiveDecals`,
  tracked by `LiveDecals`/`SkippedDecals`); marks beyond it keep their procedural
  overlays without a projected decal. The prefab's own `TemporaryEffect` is disabled
  on each clone because the mark root owns the lifetime. Probe: after 200 marks
  `liveDecals=96/96`, 103 decal spawns skipped.
- **Caliber detail scaling:** overlay stroke/clod/pock counts scale with footprint
  (`DetailCount`), so small rounds stay cheap. Probe: HE 155 mm builds 51 primitive
  renderers, HE 20 mm builds 21 (counts used to be caliber-independent, so a 20 mm
  autocannon HE impact built the full artillery detail).
- **Cap enforcement:** `EnforceCap` is O(N) per spawn (monotonic ids, one directory
  scan for all victims) instead of rescanning every live id per recycled mark and
  running `Scene.GetAll` once per victim.
- **No untracked marks:** a missing `AceImpactMark` component now fails the spawn
  cleanly instead of leaving a mark without lifetime or cap accounting.
- Spall resolution reuses one ignore list and visit set across fragments instead of
  allocating them per fragment.

Rough spawn timing in `AceImpactFxProbe` (informational, machine-dependent, same
session): 20 mm kinetic mark about 554 us, 20 mm HE mark about 1643 us.

### High-RPM projectile visuals

`AceProjectileVisual` now has a light mode for high-rate guns (fire interval under
0.09 s, about 667 RPM and up: autocannons, rotary): one tracer streak on the root,
no shell mesh, no glow trail and no point light. The shell/trail/light objects are
the expensive part when dozens spawn per second, and at those rates the shell is a
flickering blur anyway. A shared live-visual cap (`AceProjectileVisual.Registry`,
48 concurrent, excess spawns counted as skipped) bounds a multi-gun lag machine.
The visual also starts one frame into its flight, so it is never rendered sitting
at the muzzle for one frame per shot, which was the muzzle flicker.

Live check `AceHighRpmProbe` PASS: light visual reports `LightVisual=True`,
`HasShellMesh=False`; cap test `live=48/48 skipped=12`; live slots return to zero
after the visuals are destroyed.

## NPC and generic damageable damage (fixed)

Before this fix ACE rounds and explosions ignored engine NPCs entirely: they were
neither Players nor AceArmor parts, so a direct hit only stopped the round and HE
did nothing to them (and no kill credit could be attributed). NPCs are
`Component.IDamageable` entities, so the damage path now hands hits to that API:

- `ace/combat/AceNpcImpact.csx`: `ApplyKinetic` resolves `IDamageable` in the hit
  hierarchy (Players excluded, they keep their own path), computes the same squishy
  kinetic damage as player hits and calls `OnDamage` with a `DamageInfo` carrying
  attacker and weapon. `ApplyExplosive` does the same for HE blast/fragment hits.
- `AceGun` calls it for every hit (so it also works after penetration) and keeps the
  round side effects (HE blast queue, HEAT detonation).
- The HE target loop in `AceCombatEffects` now collects `BaseNpc` targets (distance,
  line of sight, target area) and applies blast + fragments with attacker credit,
  counted as `npcsDamaged`.
- Spall fragments that hit an NPC now damage it through the same API, with the
  spall attacker passed from the gun (`AceCombatSystem.SpallAttacker`). Players are
  excluded from spall damage for now (unchanged PvP behavior).
- Kill credit: the damage carries `DamageInfo.Attacker`/`Weapon`, which is what
  `IDamageable` death events (`DeathEvent.Instigator`) and any gamemode credit
  listener read.

Script-runtime notes found while doing this: `BaseNpc.TakeDamage` and `Kill` are not
exposed to Breen scripts (only `IDamageable.OnDamage` is), and Breen reports
out-of-scope variables or unsupported call shapes as the generic
"This syntax is not supported" at deferred compile time.

Live check `AceNpcProbe` PASS (`docs/reports/logs/ace_npc_probe.log`): a 100 mm AP
round on a spawned combat NPC logs `hit damageable 'combat_npc' rawDamage=5358.4
health=100->0 attacker='Arthur' killed=True`; a direct `DetonateHe` blast near a
second NPC logs `HE on damageable 'combat_npc': rawDamage=7146.5 attacker='Arthur'
weapon='AceNpcProbe_Gun' health=100->0 accepted=True killed=True` with
`npcsDamaged=1`.

## Live verification

Run from the repo root (one editor slot; leaves it warm unless `--close`):

```sh
tools/dev/probe-run packages/ace --probe AceImpactFxProbe \
  --until 'AceImpactFxProbe\] (PASS all|FAIL)' --wait 1.4 --timeout 300 \
  --grep 'AceImpactFxProbe|AceImpactFx|decal|Decal|error|Error|Exception|CS[0-9]|still referenced' \
  --log docs/reports/logs/ace_impact_fx_probe.log \
  --shot docs/reports/screenshots/impact_fx_v2.png --shot-width 1600 --shot-height 900
tools/dev/probe-run packages/ace --probe AceBallisticsFxProbe \
  --until 'AceBallisticsFxProbe\] (PASS|FAIL) \(' \
  --log docs/reports/logs/ace_ballistics_fx_probe.log
tools/dev/probe-run packages/ace --probe AceSelfShotProbe \
  --until 'AceSelfShotProbe\] (PASS|FAIL)' --wait 1.0 --timeout 300 \
  --log docs/reports/logs/ace_self_shot_probe.log
```

Results (2026-12-18):

- **AceImpactFxProbe PASS all** 17:32:35 (`ace_impact_fx_probe.log`): kinetic sizes
  1.8/4.2/5.85/9 in with metal decal scales 0.45/1.05/1.46/2.25; archetype mapping
  AP=kinetic, APFSDS=dart, HEAT=heat, HESH=hesh, ricochet=ricochet; HE 155 mm grass
  footprint 42.6 in with dirt decal and 49 primitives, metal procedural=True, concrete
  default decal; self/local-player hit suppressed with counter +1; near-local guard
  test: 8 in hit suppressed, 30 in prop marked with 5 sparks and a real decal; flesh hit decal-only
  (4.2 in, primitives=0); map roof -> concrete and Flatgrass terrain -> grass;
  mark-cap recycle, lifetime cleanup, moving-prop follow, decal clones destroyed with
  marks (`cleanup emptied marks, fragments and decal clones`); display scene decals=13
  (the display marks plus live tick marks) with no leaked check-phase decals; shrapnel
  gravity/cap/pass-by checks pass; final counters marks live=16, spawned=60,
  recycled=8, suppressed=2. Screenshot: `docs/reports/screenshots/impact_fx_v2.png`
  (three tinted probe panels: dirt decals on grass, concrete decals on concrete, metal
  marks/decals on metal; the panels are probe scaffolding only).
- **AceBallisticsFxProbe PASS** 16:35:54 (`ace_ballistics_fx_probe.log`): AP fired
  through two plates; resolver first impact is owned by the host (`marks=1` at arrival,
  impacts=2, events=2, plate2 destroyed), continuation replay spawned with 1 later
  impact and marks=2, HE detonation no replay and its impact mark, pass-by crack.
- **AceSelfShotProbe PASS** 16:45:04 (`ace_self_shot_probe.log`): lethal self-shot as
  detailed above.

Offline/unchanged suites were not touched by these changes (no Lua/table/ballistics
math files changed); the Python draft renderer is separate from runtime.

## Drafts vs runtime (honest gaps)

The draft sheets were the look target and the roadmap is the recipe handoff. The
runtime is aligned on the big rules (archetype, surface family, sizes, engine decal
base, palette families, no HE hole, HESH scab, HEAT jet, dart fins, ricochet scrape,
decal-only flesh, prop vs world parenting) but is not a 1:1 port of every overlay:

- Runtime overlays are flat/tinted primitives; the drafts have painterly softening,
  painted surface beds, finer cracks/fibres and denser specks/clods. The draft's
  "art density" is not the runtime primitive budget.
- No baked overlay sprites/textures (draft Path B/C); only the engine's own decal
  prefabs plus procedural primitives. The draft recipe's exact per-mark canvas sizes
  were tuned for the preview renderer; runtime uses its own calibrated footprint
  formulas and engine natural sizes.
- No material-color sampling, LOD/distance culling beyond the global mark cap, or
  per-round custom decal tinting yet. Decals use the shipped prefab colors.
- Draft previews are 2.5D top-down; runtime projects in true 3D on the hit surface.
- The draft's open questions (explicit round-kind plumbing, surface signals, baked
  overlays, HE on thin metal/wood props, tint, LOD/perf budget) are tracked in the
  roadmap; explicit round type and surface classification are implemented now.

## Known limits (untested / next)

- **Independent QA review** (subagent `qa-impact-fx`, read-only, snapshot of the
  working tree before the final guard/probe tweaks) was run before release. It
  verified the engine-decal clone path, host first-impact single spawn, replay
  exclusion of event 0, HE no-replay, AP multi-plate keys, host self-hit capture
  before damage, decal lifecycle/parenting/cleanup, replay v1 old/new parsing,
  `LastShotRoundType` plumbing, no compile diagnostics, and no test scaffolding in
  the released package. Findings and disposition:
  - Fixed after review: near-local suppression was 42 in and could swallow nearby
    prop/armor marks and their sparks; narrowed to 12 in and covered by probe checks
    (8 in near-local suppressed vs 30 in prop marked with sparks + real decal).
    `AceImpactMark` component null is now a clean failure instead of an untracked
    mark; cardboard's natural decal size was corrected to 6 in (the prefab uses the
    6 in plaster definitions).
  - Open, client/multi-peer (HIGH, unverified with two peers): the client
    first-impact visual still passes `flags = 0` (`AceProjectileVisual`), so a
    client's first-impact look for ricochet, kill or penetration can differ from the
    host's flagged look even though the round type is synced; a first-impact look
    hint or replaying the flagged first event to clients is the fix. Related: a
    client-side self-shot ragdoll hit beyond the 12 in guard (e.g. third-person
    death camera) can still classify as metal because the local player is already
    invalid and ragdoll limbs have no `Player` parent; `SelfHit` is host-only today.
    This needs a two-client self-shot probe; host/local play is verified above.
  - Open, lower severity: `ClassifyHit` maps static non-`Rigidbody` props to World
    (concrete decal, unparented); hitscan/synchronous fallback has no client FX path
    (`LastImpactFxData` is only set for visible flight); client replay can start
    before the local visual's first impact for very short flights; `ClearAllMarks`
    can miss same-frame marks not yet visible to `Scene.GetAll`; registry cap
    recycles scan ids lazily; HE grass at 49 primitives is the heaviest mark and was
    not profiled under sustained fire; flesh decal prefabs pick random 2/3/6 in
    definitions so the reported actual size can exceed the nominal target (the
    probe now does not assert flesh size); replay parse caps the header counts but
    not per-line appends, and `HitObject` (later prop parenting on clients) is not
    serialized.
- Two-client/multiplayer verification is still pending: the client first-impact
  visual path, replay payload over the network, and client-side suppression of a
  ragdoll hit depend on the same synced fields but were not exercised with two peers.
  Host/local results are verified above.
- Near-local suppression is a 12 in radius for non-world, non-flesh hits: a prop or
  plate literally in front of the camera is suppressed (intended safety margin).
  The probe checks both sides: a non-world hit 8 in from the eye is suppressed as
  `near-local-player`, while a prop 30 in ahead still gets a decal, mark and sparks.
- Decals rely on the hit surface being an opaque decal-receiving renderer; decals on
  in-world skinned player-models are not used (players get the flesh decal at the
  impact point).
- High-rate impact performance (256 mark cap with two decals/wrapper effects each)
  was not profiled under sustained fire; each mark is a small set of primitive
  `ModelRenderer`s plus one cloned decal plus a `TemporaryEffect`.
- Decal clone failures fall back to procedural overlays; the fallback is logged only
  through `DecalSource` diagnostics, not a user-facing message.
- Impact marks and shrapnel remain local-only visuals; spall and HE shards do not
  damage. Explosion particles and some sounds remain placeholders.

## Files

- Runtime: `packages/ace/Assets/ace/core/visuals/AceImpactFx.csx` (rewritten),
  `AceShotFx.csx` (event fields, replay v1 optional tail, bridge), `AceShotReplay.csx`,
  `AceProjectileVisual.csx`, `AceGunFx.csx`, `packages/ace/Assets/ace/combat/AceGun.csx`.
- Probes: `packages/ace/Assets/tests/AceImpactFxProbe.csx` (updated for decal sizing,
  archetypes, suppression and decal lifecycle/parent checks), `AceSelfShotProbe.csx`
  (new), and the existing `AceBallisticsFxProbe.csx` (unchanged; re-run green against
  the host-resolver-owned first-impact path).
- Drafts/tooling: `tools/impact-drafts/**`, `docs/reports/drafts/impact/**`.
- Research: `docs/reports/impact-surface-notes.md`.
