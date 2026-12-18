# Impact FX and hot shrapnel visuals

Date: 2026-12-18. Status: **live** (AceImpactFxProbe PASS in the dev project).

> Superseded for impact-mark behavior by [impact-fx-v2.md](impact-fx-v2.md): the
> flat caliber-sized scorch/hole discs described here were replaced by round- and
> surface-aware marks built from real engine surface decal prefabs plus procedural
> overlays, with host-resolver-owned first-impact FX and the self-shot blacklist.
> This page remains as the v1 record (shrapnel, registry and bridge basics still apply).

## What this adds

Two standalone, self-contained visual helpers wired into the combat code through
`AceImpactFxBridge` (AceShotFx.csx):

- `packages/ace/Assets/ace/core/visuals/AceImpactFx.csx` - caliber-scaled impact
  marks (bullet holes) on armor, props, world surfaces and players, plus impact
  sparks. Marks parent to the hit object so they follow moving props, are
  `NotSaved|NotNetworked` with `NetworkMode.Never` (never a network object, never
  in a scene save), have a finite lifetime and a hard live cap.
- `packages/ace/Assets/ace/core/visuals/AceShrapnel.csx` - hot, dim red-orange
  shrapnel fragments with a short additive trail, stepped ballistically under
  gravity and drag. No collider, no trace, no light, no networking, bounded count.
  Each fragment owns an `AcePassByTracker` and feeds it
  `Step(prev, next, speed, caliber, shrapnel: true)` for the lesser shrapnel
  sonic crack.
- `packages/ace/Assets/tests/AceImpactFxProbe.csx` - live play-mode probe.

## API

### AceImpactFx (static class)

```csharp
public static bool SpawnImpact( Scene scene, Vector3 position, Vector3 normal, GameObject hitGo,
                                string surfaceKind, float caliberCm, float speedInPerSec, int flags )
public static bool SpawnImpact( Scene scene, Vector3 position, Vector3 normal, GameObject hitGo,
                                int kind, float caliberCm, float speedInPerSec, int flags )
public static AceImpactFxResult SpawnImpactResult( Scene scene, Vector3 position, Vector3 normal, GameObject hitGo,
                                                   string surfaceKind, float caliberCm, float speedInPerSec, int flags )
public static float MarkDiameterInches( float caliberCm )
public static string NormalizeSurfaceKind( string surfaceKind )
public static string SurfaceKindName( int kind )
public static string DecalPathFor( string surfaceKind )
public static bool IsWorldKind( string surfaceKind )
public static int SparkCountFor( float caliberCm, int flags )
public static string StyleFor( int flags, float speedInPerSec )
public static int LiveMarkCount()
public static void ClearAllMarks()
public static string Describe()
```

- `surfaceKind`: `"metal"` (armor, crates, internal components), `"world"`
  (map/terrain/concrete), `"player"` (flesh), `"prop"`, plus `"wood"`, `"dirt"`,
  `"plastic"`, `"glass"`, `"fabric"`, `"ceramic"`. Aliases are normalized
  (`"armor"`->metal, `"concrete"`/`"terrain"`->world, `"flesh"`->player, ...).
- `kind` (int overload): `AceImpactKinds` values - 0 metal, 1 world, 2 player, 3 prop.
- `flags`: bit values identical to `AceImpactFlags` - `FlagPenetrating = 1`,
  `FlagKill = 2`, `FlagDetonated = 4`, `FlagRicochet = 8`, `FlagContinued = 16`,
  plus optional `FlagWorld = 32` to force the no-parent world path.
- Parenting: the mark root is parented to `hitGo` for non-world surfaces (follows a
  moving prop); world surfaces are never parented.
- Sizing: `clamp(caliberCm * 1.0, 1.2, 22)` inches. 7.62 mm -> 1.2 in, 100 mm ->
  10 in, 155 mm -> 15.5 in, 406 mm -> 22 in (capped).
- `AceImpactFxResult`: `Spawned`, `UsedRealDecal`, `DecalSource`, `Style`,
  `SurfaceKind`, `DecalPath`, `DiameterInches`, `VisualDiameterInches` (the actual
  rendered scorch size read back from the world scale), `Sparks`, `Mark`, `Error`
  and `Describe()`.

### Mark styles (what impacted it)

The caller does not pass a round type, so the style is inferred honestly from the
flags and impact speed (`StyleFor`):

| Style | Inferred from | Look |
|---|---|---|
| `detonation` | `FlagDetonated` (HE/HEAT) | pin-sized dark puncture, wide scorch (1.25x), long orange hot ring, extra cracks |
| `ap-dart` | speed >= 40000 in/s + `FlagPenetrating` | tight deep black hole, short white-hot ring, four fin-indent slivers in a cross |
| `penetration` | `FlagPenetrating` | moderate hole, tighter scorch (0.82x), normal warm ring |
| `ricochet` | `FlagRicochet` | elongated graze smear (1.6x by 0.45x), almost no hole |
| `standard` | anything else | irregular scorch, warm ring, offset puncture |

Every mark is also varied deterministically from its world position (no shared
RNG): overlapping scorch ellipses with different offsets/aspect, an off-center
puncture, radial crack slivers for marks over 2 in, and a short-lived hot ring
component. The "hot ring" is a separate flattened disc between the scorch and the
puncture that shrinks away in 0.12 to 0.45 s, so the mark reads as molten metal
for a moment instead of a solid ball.

### AceShrapnel (static class)

```csharp
public static int SpawnBurst( Scene scene, Vector3 origin, Vector3 direction,
                              float baseSpeedInPerSec, float spreadRadians, int count,
                              float caliberCm, float lifetimeSeconds,
                              float gravityInPerSec2, float dragPerSec, bool brightHot )
public static AceShrapnelFragment SpawnFragment( Scene scene, Vector3 origin,
                              Vector3 velocityInPerSec, float sizeInches, float lifetime,
                              Color tint, float trailSeconds, float gravity,
                              float dragPerSec = 0f )
public static int LiveFragmentCount()
public static void ClearAllFragments()
public static string Describe()
public static float Hash01( int seed )
```

- Gravity: positive magnitude along world down (`-Z`), in/s^2. Drag: exponential
  velocity damping per second (velocity multiplied by `exp(-drag * dt)`).
- `SpawnBurst` returns how many fragments actually spawned. `count` is clamped to
  `MaxBurstCount` (64) per call and to the global live cap (`MaxLiveFragments`,
  192); over-cap fragments are dropped and counted in `Registry.Dropped`.
- `AceShrapnelFragment` diagnostics: `VelocityInPerSec`, `SpeedInPerSec`,
  `AgeSeconds`, `LifetimeSeconds`, `Steps`, `Finished`, `PassBySoundsPlayed`,
  `PassByCrackPlayed`.
- No PointLight is created (a previous tracer light caused a first-use hitch); the
  hot look is a warm tint plus an additive trail.

## Implementation notes

- **Real decals: not possible from script in this build.** Live probe evidence:
  `Decal=available DecalDefinition=available ResourceLibrary=missing Surface=available`.
  The `Decal` component and `DecalDefinition` type exist, but `ResourceLibrary`
  (the way to load a `DecalDefinition` by path from script) is not available to
  script modules, matching the existing note in AceAudio. The brief's fallback is
  implemented: flattened `Model.Sphere` discs oriented to the surface normal
  (`Rotation.LookAt(n)`; S&box is X-forward, so the discs' thin axis is local X),
  tinted per surface kind, with the style and hot-ring variation above.
  `DecalPathFor` keeps the engine decal path mapping ready for a future
  real-decal path (e.g. `Surface.PlaceSplatter`, untested).
- Sparks reuse `AceShrapnel.SpawnBurst` with tiny lifetimes and high gravity,
  flying back out of the surface with an upward bias.
- Marks/fragments are created with `scene.CreateObject(true)` (or as children) and
  flagged `NotSaved|NotNetworked`, `NetworkMode.Never`; nothing touches scene saves.
- No mutable static fields: shared cap/counters live on registry objects held by
  `static readonly` holders (the documented static-readonly-object pattern).
- **Cap bookkeeping has no object references.** `AceImpactMarkRegistry` keeps
  integer id lists only (`Alive`, `DestroyRequested`). `EnforceCap` treats ids in
  `DestroyRequested` as already gone, because `GameObject.Destroy()` and
  `OnDestroy` are end-of-frame in S&box: newly added marks are not visible to
  `Scene.GetAll` during the same frame, so an over-cap mark is flagged and
  destroys itself on its next `OnUpdate` when the scene directory cannot find it
  yet. `AceImpactMark.OnDestroy` calls `NotifyDestroyed(SequenceId)` to keep the
  bookkeeping exact. This makes the cap correct for a 20-mark loop and a
  300-mark single-frame burst, and the static holder can never keep a destroyed
  scene alive.
- The engine's "Scene 'Scene' is still referenced 30 s after it was destroyed"
  warning at play stop is **pre-existing** and unrelated to these helpers: it also
  appears in older transcripts from before this task (e.g.
  `docs/reports/logs/ace_explosive_probe.log`, `press_reload.log`).

## Offline evidence

`docs/reports/logs/ace_impact_fx_offline_suites.log` (2026-12-18):

```text
tests/damage/run.sh                    TOTAL checks=66093 failures=0
tools/golden-compare/guns/run.sh        checks=5168 failures=0  PASS
tools/golden-compare/points/run.sh      checks=200 failures=0   PASS
python3 tools/lua-extract/verify.py     ACE fixture verification: PASS
python3 tools/asset-pipeline/selftest.py --ace-root ../ArmoredCombatExtended   SELFTEST OK
```

## Live evidence

Command (dev project; the user's release editor is never touched):

```sh
tools/dev/probe-run packages/ace --probe AceImpactFxProbe \
  --until 'AceImpactFxProbe\] (PASS all|FAIL)' \
  --grep 'AceImpactFxProbe|AceImpactFx|AceShrapnel|decal capability|PassBy' \
  --log docs/reports/logs/ace_impact_fx_probe.log \
  --shot docs/reports/screenshots/fx_impact_and_shrapnel.png --no-ui
```

Final run 2026-12-18 14:31: `RESULT OK (exit 0)` (editor engine 26.12.18),
single `PASS all` line. Key lines:

```text
[AceImpactFxProbe] camera pos=352,576,446 fwd=-1,0,0 | player eye=352,576,446 eyeFwd=-1,0,0
[AceImpactFxProbe] decal capability Decal=available DecalDefinition=available ResourceLibrary=missing Surface=available
[AceImpactFxProbe] PASS caliber 0.762cm -> mark 1.2in sparks=2
[AceImpactFxProbe] PASS caliber 10cm -> mark 10in sparks=5
[AceImpactFxProbe] PASS caliber 15.5cm -> mark 15.5in sparks=7
[AceImpactFxProbe] PASS caliber 40.6cm -> mark 22in sparks=10
[AceImpactFxProbe] PASS styles AP=penetration dart=ap-dart chem=detonation ricochet=ricochet
[AceImpactFxProbe] PASS mark follows moving prop
[AceImpactFxProbe] cap counts scene=12 activeScene=12 sameScene=True mine=12 of 20
[AceImpactFxProbe] PASS mark cap recycles oldest marks
[AceImpactFxProbe] after clear: alive=0 reported=0 sameScene=True mine=0
[AceImpactFxProbe] PASS mark lifetime cleanup
[AceImpactFxProbe] PASS shrapnel ballistics moved=277.5in vz 120->-306.7
[AceImpactFxProbe] pass-by fragment crackPlayed=True sounds=1
[AceImpactFxProbe] PASS shrapnel cap and cleanup
[AceImpactFxProbe] PASS cleanup emptied both registries
[AceImpactFxProbe] PASS all (...) marks=live=5 spawned=43 recycled=10 cap=256 fragments=live=29 spawned=316 dropped=1 bursts=50 cap=192
```

Screenshot: `docs/reports/screenshots/fx_impact_and_shrapnel.png` (14:31) - the
display slab in front of the camera with style-varied marks (dart cluster with
cracks, large detonation ring, ricochet smear) and red-hot curved shrapnel arcs
mid-air, captured 0.8 s after the marker.

## Limits and known gaps

- Real `DecalDefinition` decals cannot be loaded from script (`ResourceLibrary`
  missing); marks are procedural discs, not textured decals.
- **Style is inferred from flags/speed, not the round type.** AP and APFSDS are
  only told apart by speed (`ap-dart` above 40000 in/s); HE and HEAT both map to
  `detonation`. Passing an explicit round type would need a caller change.
- **Scorch colour is per surface kind, not sampled from the hit material.** The
  mark colours are fixed palettes (metal/world/wood/flesh...), so they can look
  even rather than burnt into the prop's own colour. Inheriting the hit
  renderer's tint/material colour and adding a char gradient is a good follow-up
  (user feedback, 2026-12-18) but needs another live visual pass.
- Marks are local-only visuals: nothing is synced, so each peer that wants marks
  must spawn them (the bridge is called on host and visual clients).
- Sparks/shards are visual only; they do not collide or damage. Damage stays in
  `AceCombatEffects` (spall/HE).
- No per-fragment light (deliberate: hitch risk).
- Shrapnel pass-by audio depends on the local listener existing; it is a no-op on
  a dedicated server or before the local player spawns.
- Cap counters live in a static readonly holder and reset on script hotload.
- `Surface.PlaceSplatter` (stock surface decals) is available in principle
  (`Surface=available`) but was not wired or tested.
- The probe's display loop keeps spawning marks/shards until play stops so the
  screenshot is populated; display shards use a deliberately large caliber and
  low speed so they read in the shot (the physics assertions use normal values).
