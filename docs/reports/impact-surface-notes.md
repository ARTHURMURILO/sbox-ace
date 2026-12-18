# Impact surface detection and real decal feasibility (ACE S&box impact-FX redesign)

Date: 2026-12-18. Status: research notes. No runtime scripts or scenes were modified
and the game/editor was not booted. Only this file was written.

Purpose: answer what the engine actually exposes for (a) trace surface/material
detection, (b) real decal placement from `.csx`, and (c) a surface classifier and
replay-sync design for ACE. This file supersedes the "real decals are not possible
from script" claims in `docs/reports/impact-fx.md:113-122,198-199,216-218` and
`docs/reports/ballistics-fx.md:102,304-305` where they conflict with the evidence
below. Those notes were written before `Surface.PlaceSplatter` and related APIs
were probed; the previous probe only asked `TypeLibrary` about type names.

## Sources and confidence

- Engine install: `/mnt/fcef5714-9d37-4eb2-bf71-a82ea6022280/steamapps/common/sbox`.
  `.version`: `26.12.18`, `build-pr`, `50282914365`, built `18/12/2026 11:11:03`.
- Managed XML docs (line numbers cited below are from this install):
  `<engine>/bin/managed/Sandbox.Engine.xml` and `Sandbox.Graphics.xml`.
- Engine source: `Facepunch/sbox-public` on GitHub, `master` tree
  `15c3d861b9814897fca8fd627fbba87aed56fe01` (pushed 2026-12-18, matching this
  build's XML). Cited as `sbox-public:<path>:<line>`. The local DLL strings,
  XML member list and the public source agree on every API named here. The XML
  includes internal members too (e.g. `Surface.All`), so source is used to
  distinguish public from internal. A live probe remains the final authority for
  runtime behavior and for anything marked "needs live probe".
- Stock assets: `<engine>/core/surfaces/*.surface`, `<engine>/core/prefabs/surface/*`,
  `<engine>/core/prefabs/engine/scorch.prefab`, `<engine>/core/decals/**`,
  `<engine>/addons/citizen/Assets/models/citizen/**`.
- Flatgrass: `/mnt/fcef5714-9d37-4eb2-bf71-a82ea6022280/steamapps/workshop/content/590830/3819030036`
  (built-in `facepunch.flatgrass`; `maps/flatgrass.vpk`, compiled `materials/**/*.vmat_c`).
- ACE code: `packages/ace/Assets/ace/**` (line numbers from the current worktree).
- Installed-DLL metadata: the public/internal/return-type claims below were also
  checked against the actual `<engine>/bin/managed/Sandbox.Engine.dll` and
  `Sandbox.Graphics.dll` with `dnfile` (for example `get_BaseSurface` returns
  `string`, `get_AudioSurface` returns `Sandbox.AudioSurface`, `get_All` is
  internal, `PlaceSplatter` is public, `ImpactPrefab` is public static,
  `Decal.Decals` is a public get/set, `Resource.ResourceName` is public). Where
  source and installed metadata could differ, the DLL metadata wins. `dnfile`
  was installed to `/tmp/pydeps` only; no repo or user environment was changed.
- External workshop addons on the same install are cited only as evidence that
  an API compiles/runs from `.csx`; they are not dependencies.
- Live probe evidence: `docs/reports/logs/ace_impact_diag_probe.log` (128 lines,
  RESULT OK exit 0, 2026-12-18 15:44),
  `docs/reports/screenshots/impact_diag.png`, and the current
  `packages/ace/Assets/tests/AceImpactDiagProbe.csx`; plus Lead live checks
  reported separately (self-hit / 155mm HE player-mark pipeline and static-helper
  clone). See "Live probe results" below. `AceImpactDiagProbe.csx` and
  `AceShotFx.csx` were being edited concurrently while these notes were written;
  line numbers for uncommitted code are as of about 15:45 - re-check before
  relying on them.

## TL;DR

1. `SceneTraceResult.Surface` is a public field and IS populated on normal physics
   traces: `SceneTrace` defaults to `IncludePhysicsWorld = true`, and
   `PhysicsTraceResult.From` sets `Surface = Surface.FindByIndex(result.SurfaceProperty)`.
   It is resolved, not the raw material name; `Surface.FindByIndex` falls back to
   default/first, so it is effectively non-null for physics hits. `hit.Shape`
   (`PhysicsShape`) also exposes the raw string `SurfaceMaterial`
   (`native.GetMaterialName()`), which is the best place to see names like
   `concrete` or `metal.sheet` before fallback. Mesh traces (`UseRenderMeshes`,
   editor-only) and `UsePhysicsWorld(false)` leave `Surface` null.
2. `Surface.PlaceSplatter(Vector3 position, Vector3 direction, GameObject hitObject = null)`
   IS public and callable from `.csx` (source `Surface.Splatter.cs:56`). It is NOT a
   bullet-hole path: it traces BEHIND the hit object along the incoming travel
   direction and puts that surface's `Splatter` decals on whatever is within
   `Distance`. Stock surfaces only define `Splatter` on `flesh.surface` (blood
   splatters, Distance 82). So on Flatgrass walls/props it returns null; on a
   player hit it can put blood on the wall/floor behind the player.
3. Real bullet-hole decals ARE script-accessible, via the surface prefab path:
   `hit.Surface.PrefabCollection.BulletImpactDecal` (a `GameObject` prefab) cloned
   with `prefab.Clone(new CloneConfig { Transform = new Transform(pos, Rotation.LookAt(-normal, Vector3.Random)), StartEnabled = true })`,
   or `GameObject.Clone("/prefabs/surface/<surface>-bullet-decal.prefab", config)`.
   The engine's own public `BaseCombatWeapon.ImpactPrefab(hitObject, surface,
   position, normal[, direction])` does this plus the stock particle prefab and
   splatter in one call (and is used from a workshop `.csx`, so it is callable).
   A `Decal` component can also be built directly: `Decal.Decals` is a public
   `List<DecalDefinition>` setter, and `ResourceLibrary` is a public static class
   (the earlier `ResourceLibrary=missing` result was only `TypeLibrary.GetType`
   not knowing a non-exposed static helper; it was never a compile test).
4. Decal orientation: local +X is the projection/depth axis. Engine impact code
   uses `Rotation.LookAt(-normal, Vector3.Random)` (local +X points INTO the
   surface); `PlaceSplatter` uses `Rotation.LookAt(-tr.Normal)`; a workshop gore
   script uses `Rotation.LookAt(-surface.Normal)` and comments "looks into the
   surface". `Decal.Size` is `Vector2`; `Decal.Scale`/`Rotation`/`LifeTime` are
   `ParticleFloat` (implicit from `float`); `ColorTint` is `ParticleGradient`
   (implicit from `Color`); `Depth` is `float` (default 8). World quad size =
   `Size.x * def.Width * Scale` by `Size.y * def.Height * Scale`.
   Live 4-variant test confirmed ONLY `Rotation.LookAt(-normal)` renders; the
   other three variants had valid `WorldBounds` but were invisible in the
   screenshot. Bounds/size checks cannot substitute for a visual orientation
   check.
5. `TemporaryEffect` (`DestroyAfterSeconds = 1`, `WaitForChildEffects = true`) does
   NOT kill a cloned decal after 1 second. A `Decal` with `LifeTime = 0` stays
   `ITemporaryEffect.IsActive == true` forever, so the TemporaryEffect waits; the
   decal root lives until transient eviction (`maxdecals`, default 1000), a set
   `decal.LifeTime`, parent destruction, or its Decal component being destroyed
   (then TemporaryEffect cleans up the root). Set `decal.LifeTime` (for example
   90 s to match ACE marks) if a finite life is wanted.
   Live: all 16 diag-probe clones were still alive 2.6 s later. That probe
   overrides `TemporaryEffect` to `DestroyAfterSeconds = 120` and
   `WaitForChildEffects = false` (`AceImpactDiagProbe.csx:338-339`), so the run is
   consistent with, but does not by itself prove, the stock `1 s / true` behavior;
   a default-TE clone test is still worthwhile.
6. Flatgrass's compiled materials carry `PhysicsSurfaceProperties`: concrete 9,
   metal 8, metal.sheet 3, wood 4, grass 4, brick 3, plastic 4, plastic.sheet 1,
   ceramic 1, glass 1, rubber 1 (39 materials; 14 have none). There is no
   `concrete.surface` or `brick.surface` in stock `core/surfaces`; those material
   names are expected to resolve/fall back to the default surface, whose
   `BulletImpactDecal` is `default-bullet-decal.prefab` (concrete decals).
   Live probe confirmed the Flatgrass path: the map floor/roof hits
   `'Collision 0'` (parent `'World'`, components `[Collider]`) and reports
   `base='surfaces/default.surface' audio='Generic' desc='The default surface.'`;
   the far `Terrain` hits `'Terrain'` (parent `'terrain'`) and reports
   `base='surfaces/dirt.surface' audio='Curtain'` - that is the `grass` surface
   (`grass.surface` has base `surfaces/dirt.surface` and AudioSurface `Curtain`),
   so grass/dirt terrain uses `dirt-bullet-decal.prefab`. Concrete/brick also
   collapse to default -> concrete decals. `hit.Surface.ResourceName` and
   `hit.Shape.SurfaceMaterial` were not logged in that run; raw `concrete`/`brick`
   shape names remain unverified. Note the built-in-map hit object is `'Collision
   0'` under `'World'`, NOT the `'World Physics'` + `MapCollider` object that
   `MapInstance` creates for workshop maps - both paths must be handled.
7. Recommended ACE classifier: normalize to grass, dirt, concrete, metal_painted,
   armor_steel, wood, flesh, plastic, glass, other; use component context first
   (`Player` -> flesh; `AceArmor` -> armor_steel; `AceInternalComponent` ->
   armor_steel; `AceAmmoCrate` -> metal_painted), then raw shape/surface name
   (`hit.Shape.SurfaceMaterial`, `hit.Surface.ResourceName`, then BaseSurface/
   AudioSurface), map/world context (`MapInstance`/`Terrain`/`MapCollider`/
   `hit.HasTag("world")`, or built-in-map: bare `Collider` object named
   `Collision N` under parent `World` with no renderer/Rigidbody), then
   renderer/model/material names only as fallback. Do NOT use "no Rigidbody ->
   world": static non-map props with colliders are misclassified by the current
   `ClassifyHit` (`AceShotFx.csx:244-254`). Live: `AceDiagWall`
   (`ModelRenderer,BoxCollider,Collider`, no Rigidbody) reports default surface,
   while map floor is a bare `[Collider]` `'Collision 0'`; renderer presence is a
   useful prop-vs-map hint.
8. Visible-flight first impact already has a full local `SceneTraceResult` on host
   and clients (`AceProjectileVisual.csx:399-417`), so no sync is needed for it.
   Later replay impacts have no surface: carry one normalized `SurfaceFamily` int
   (and, only if replayed blood splatter matters, travel direction) in
   `AceShotFxEvent` / the `v1` payload (bump to `v2` or append an optional field).
   Replay has `hitGo = null`; `BaseCombatWeapon.ImpactPrefab` will spawn particles
   but NO decal prefab without a valid hit object. Hitscan/synchronous fallback
   events are spawned host-only with `hitGo = null` today; verify whether that
   path is ever used by an ACE Menu gun before promising client decals there.
9. Color sampling: feasible for props only (`ModelRenderer.Tint`,
   `ModelRenderer.Materials`, `Material.Name`/`ResourcePath`,
   `Material.GetTexture("g_tColor")`/`FirstTexture`, `Texture.AverageColor`,
   `Texture.GetPixels(mip)`), NOT for Flatgrass map geometry: the map hit's
   GameObject is `'Collision 0'` (parent `'World'`, `[Collider]`) on the built-in
   map path - or `'World Physics'` / `MapCollider` on MapInstance maps - and
   exposes no renderer/material name per triangle. Recommend surface-family
   palette + real decal textures as the primary look, with optional cached prop
   tint/material-name blending, not per-impact texture readback.
10. Recommendation: wire real decals as a guarded experiment, decal-prefab clone
    (or direct Decal as fallback), parented as a child of the ACE mark root so
    ACE's 90 s lifetime and 256 cap also bound decals; keep the procedural discs
    for fallback and style overlays (hot ring, cracks, detonation scorch); use
    `scorch.prefab` for HE/HEAT detonation scorch; call `PlaceSplatter` only for
    flesh hits (experimental, capped); avoid `ImpactPrefab` unless ACE drops its
    own sparks/dust because it also spawns stock particle prefabs (metal includes
    an `impact.sparks` `ParticleLightRenderer`, a hit/hitch risk).

---

## Live probe results (2026-12-18 15:44, `AceImpactDiagProbe`)

Evidence: `docs/reports/logs/ace_impact_diag_probe.log` (128 lines, RESULT OK exit
0), `docs/reports/screenshots/impact_diag.png`, current
`packages/ace/Assets/tests/AceImpactDiagProbe.csx`; Lead separately reported the
self-hit/static-helper checks below. "Confirmed" means observed in that run or by
the Lead's direct check; "still open" means not exercised there.

Follow-up runs after this section was first written:
`ace_impact_diag_probe2.log` (15:52) and `ace_impact_diag_probe3.log` (15:55)
repeated the same Flatgrass/player surface results and the 16/16 decal clones.
They also added the actual 155mm HE visible-flight self-shot on the host
(`probe2` log 76-92: `outcome='hit-player'`, `fxEvents=1`, host resolver spawned
`ACE Impact player` parented to `'Arthur'`, then 7 marks; `probe3` added wall
"tint" tests). See the integration update below for what changed in the code
after these probes.

Confirmed:

1. Flatgrass world surfaces: `map-down-at-eye` and `map-ahead-down` hit
   `go='Collision 0'` (parent `'World'`, components `[Collider]`) with
   `base='surfaces/default.surface' audio='Generic' desc='The default surface.'`
   (log lines 69-72). `map-far-down` hits `go='Terrain'` (parent `'terrain'`,
   `[Terrain,Collider]`) with `base='surfaces/dirt.surface' audio='Curtain'
   desc=''` (lines 73-74) - the `grass` surface, so terrain/grass uses
   `dirt-bullet-decal`. Concrete/brick material names are not visible through
   `BaseSurface`; the resolved surface is default. Raw `hit.Shape.SurfaceMaterial`
   and `hit.Surface.ResourceName` were not logged.
2. Player traces: `player-ray` (plain physics ray) hit `'Arthur'`
   `[Player,Rigidbody]` with the default surface (`base='surfaces/default.surface'
   audio='Generic'`, lines 75-76), while the pre-shot trace (same plain
   `Scene.Trace.Ray(...).UseHitPosition(true).Run()` call as the projectile
   visual, different approach) hit `'Arthur'` with `surface=flesh` and
   `classify=2` (line 77). So player hits can report default OR flesh depending
   on which shape is hit; always classify `Player` by component, not by surface
   alone. The Lead's live self-hit and 155mm HE runs spawned a red `ACE Impact
   player` mark (not the grey ring) and the parent became `testing_scene` after
   the player died.
3. Prefab clone path works with the leading slash: all 16 clones from
   `/prefabs/surface/{dirt,default,metal,wood,flesh}-bullet-decal.prefab` were
   created (`decal=True`), both from the probe's instance helper and (Lead
   check) from a static helper. `WorldBounds` matched the size formula:
   dirt 8x24x24 at scale 3; default/concrete 8x15x15 at 2.5; metal 8x8x8 at 2;
   wood 4x12x12 at 2; flesh 8x9x9 or 8x4.5x4.5 at 1.5 (random definition pick;
   Width 6 vs 3). Depth was 8 (4 for wood), `Transient=True`, `Size=(1,1)`,
   `Scale` a `ParticleFloat`; centers sat 0.2 units inside the wall because the
   probe placed them at `hitPos - n*0.2`.
4. Orientation: all four variants produced valid decals/bounds, but the
   screenshot showed ONLY `Rotation.LookAt(-normal)` (local +X into the surface).
   `LookAt(n)`, `LookAt(right,n)` and `LookAt(right,-n)` were not visible - so
   orientation must be verified visually, not by bounds/component presence.
5. Persistence: `decals alive after 2.6s: 16/16`; 16 `scene Decal` entries still
   enabled/transient. Caveat: the probe overrides TE to `DestroyAfterSeconds=120,
   WaitForChildEffects=false`, so this run does not test the stock `1 s / true`
   TemporaryEffect behavior; source behavior (section 2 / TL;DR 5) still points
   to "waits while Decal is active". A default-clone lifetime test remains open.
6. Current old `AceImpactFx` path still produced `ACE Impact metal` marks for the
   self-shot display and a red player mark for direct self-hits; the diag run did
   not yet spawn real decals through the production `AceProjectileVisual`/
   `AceShotReplay` callers (they still pass only the old `int kind`).

Still open (not exercised by that run; see section 9): raw `Shape.SurfaceMaterial`
/ `ResourceName` values for concrete/brick/metal/wood; `Surface.PlaceSplatter`;
`BaseCombatWeapon.ImpactPrefab`; direct `Decal` + `ResourceLibrary.Get`; stock
`scorch.prefab`; default-TE lifetime; parent-follow on a moving prop / player
bone; replay sync and 2-peer duplication; hitscan fallback; `SurfaceKindForHit`
wiring into callers. See section 8 for a worktree advisory on the uncommitted
`SurfaceKindForHit` helper.

## Post-research integration update (15:57)

While these notes were being written, the Lead integrated the redesign in the
worktree (6 modified files: `AceShotFx.csx`, `AceImpactFx.csx`,
`AceProjectileVisual.csx`, `AceGun.csx`, `AceShotReplay.csx`, `AceGunFx.csx`).
The research facts above still hold; the "current-code" details in 6.2b and
section 8 describe the 15:45 snapshot and are superseded by this section for
line numbers/state.

What the current code does (checked at about 15:57):

- `AceShotFx.SurfaceKindForHit` now reads `hit.Shape.SurfaceMaterial` (raw), then
  `hit.Surface.ResourceName`, then the base surface's `ResourceName`, then
  `Surface.AudioSurface`, and maps the combined string to grass / dirt / wood /
  metal / glass / plastic / fabric / ceramic / cardboard / plaster / concrete /
  prop. Early returns: `Player` -> flesh, `Metal` -> metal. `World` fallback ->
  concrete; `default`/unknown prop -> metal. This fixes the earlier BaseSurface
  gap; the earlier `StringToken` comment is still present but harmless (installed
  DLL says `string`/enum).
- `AceImpactFx.NormalizeSurfaceKind` now accepts the new family names and keeps
  old aliases; `DecalPrefabFor` maps families to `/prefabs/surface/*-bullet-decal.prefab`
  (grass/dirt -> dirt; concrete -> default; metal/prop -> metal; etc.);
  `DecalNaturalSizeInches` supplies nominal widths; `TryAddDecal` clones the
  prefab with `StartEnabled=false`, sets `Decal.Scale = clamp(target/natural,
  0.2, 9)`, `Decal.LifeTime = DefaultMarkLifetimeSeconds` (90), TE
  `DestroyAfterSeconds = 98`, `WaitForChildEffects = false`, parents to the mark
  root at `position - normal * 0.2`, sets `WorldRotation = LookAt(-normal)`, then
  enables it; flags `NotSaved|NotNetworked`, `NetworkMode.Never`. The file header
  says local/self player hits are blacklisted and other players get a small
  blood mark; HE/HEAT/HESH/APFSDS/ricochet archetypes layer procedural detail on
  top (some archetypes deliberately skip the engine decal).
- Replay: `AceShotFxEvent` now has `Direction`, `SurfaceKind` (string),
  `RoundType`, and host-only `HitObject` (never serialized). `Serialize` is still
  `v1` with an optional tail (`SurfaceKind|RoundType|direction...`); `Parse`
  tolerates old payloads; `Build` copies the new fields to later events.
  `AceShotReplay` passes `ev.HitObject` (null for replayed events) and
  `ev.SurfaceKind`/`RoundType`/`Direction`.
- First-impact ownership changed: the host resolver now spawns the first event
  (`AceGun.HandleResolvedShotFx`, `result.FxEvents[0]`, with the host-only
  `HitObject`) and only clients spawn the first impact locally in
  `AceProjectileVisual` (host visual no longer spawns it). Later impacts come
  from replay on both. Hitscan/synchronous fallback spawns all events in the
  resolver (still host-only, no replay payload). The comment above
  `HandleResolvedShotFx` still says the first impact was spawned by the local
  visual - stale text; the code/comment inside the method is correct.
- Current live evidence for the production real-decal path is still absent:
  `probe3`'s wall tint tests logged `decal=False source='procedural'` for
  flesh/wood/grass/concrete (`probe3` log 111-114), likely before the
  `TryAddDecal` wiring landed; probes 1-3 only exercised the direct prefab
  clones. A fresh probe/screenshot of the production `SpawnImpactResult` path is
  needed.

Current-code cautions worth a look:

1. `DecalNaturalSizeInches` does not match every prefab's actual `DecalDefinition`
   widths: cardboard nominal 4 but `cardboard-bullet-decal` uses plaster defs of
   width 6; flesh nominal 2 but `flesh_bullet-decal` picks randomly among widths
   2/3/6; fabric nominal 4 but the prefab contains a 2.5 def. `TryAddDecal` sets
   `Scale = target / natural` and reports `actualInches = scale * natural`
   without reading `Decal.WorldBounds`; the visible decal can be up to 3x the
   target for flesh and ~1.5x for cardboard. Pin a single definition or compute
   from the chosen def if exact sizing matters; a probe should compare
   `Decal.WorldBounds` with `result.VisualDiameterInches`.
2. `SurfaceKindForHit` returns engine surface families, not the prompt's
   `metal_painted`/`armor_steel` split; both armor and painted metal are "metal"
   (early `kind == Metal`). `default`/unknown props become "metal" rather than
   "other"/prop. This is a defensible choice for the engine decal look, but it is
   not the 10-kind normalized list from the brief; record the decision.
3. Replay events have `HitObject = null`; their real decal is parented under an
   unparented mark root. World hits are fine; a later impact on a moving prop or
   player will leave the decal where it was (as predicted in 6.3). Verify with a
   moving prop / 2-peer run.
4. `TryAddDecal` parents via `fx.Parent = root` and then sets world transform
   (`position - normal*0.2`, `LookAt(-normal)`); `probe3`'s direct clones used
   `hitPos - n*0.2` and rendered, so the -0.2 offset is consistent with the
   successful test. The 0.2 in-front offset and `Depth` 8 are untested for thin
   props/bleed-through.
5. The probe2 self-shot ran before the self/local-player blacklist and produced
   `ACE Impact player` on `'Arthur'`; current header says local/self hits are
   blacklisted. Verify the final behavior with the actual pipeline (self, other
   player, ragdoll) and don't rely on the probe2 snapshot.

## 1. `SceneTraceResult.Surface` and the `Sandbox.Surface` API

### 1.1 Is it populated?

- XML: `F:Sandbox.SceneTraceResult.Surface` (`Sandbox.Engine.xml:48781`, "The
  physical properties of the hit surface"); sibling fields: `GameObject` 48756,
  `Component` 48761, `Collider` 48766, `Body` 48771, `Shape` 48776, `Surface`
  48781, `Bone` 48786, `Direction` 48791, `Triangle` 48796, `Hitbox` 48811,
  `HasTag(StringToken)` 48801, `Tags` (obsolete) 48806.
- Source: `sbox-public:engine/Sandbox.Engine/Scene/Scene/Scene.Trace.cs:890`
  declares `public Surface Surface;` on `public struct SceneTraceResult` (line 810).
  - `SceneTrace` constructor sets `IncludePhysicsWorld = true` (lines 185-190).
  - `RunTrace` (lines 97-109) runs the physics trace when `IncludePhysicsWorld`,
    then `bestResult = SceneTraceResult.From(this, physicsResult)`.
  - `SceneTraceResult.From(in PhysicsTraceResult r)` copies `Surface = r.Surface`
    (line 952).
  - `PhysicsTraceResult.From` sets `Surface = Surface.FindByIndex(result.SurfaceProperty)`
    (`sbox-public:engine/Sandbox.Engine/Systems/Physics/PhysicsTraceResult.cs:117`).
  - `Surface.FindByIndex` (`sbox-public:engine/Sandbox.Engine/Resources/Surface.cs:180-190`)
    is internal but never returns null: it looks up `All[index]`, else returns the
    first value in `All`, else the static `_defaultSurface`.
- Therefore default gameplay traces (`Scene.Trace.Ray(...).Run()`, `RunAll`,
  `UseHitPosition`, `WithoutTags`, `IgnoreGameObjectHierarchy`, etc.) populate
  `hit.Surface`. ACE's traces are ordinary physics traces (`AceGun.csx:1092`,
  `AceProjectileVisual.csx:399`), so `hit.Surface` is available there.
- Exceptions: the mesh-trace backend (`IncludeRenderMeshes`, only enabled by
  `UseRenderMeshes` and only in editor - `Scene.Trace.cs:530-547`) builds
  `SceneTraceResult` with `Surface = default` (line 993) and `Shape = default`.
  `UsePhysicsWorld(false)` likewise skips the physics branch. Trace providers can
  also return custom results. Null-check anyway.
- Resolved vs raw: `hit.Surface` is the resolved `Surface` from the surface INDEX;
  unknown indices fall back (default or first registered). Live: Flatgrass
  floor/roof hits resolve to the default surface (see "Live probe results").
  Whether `concrete`/`brick` raw names are visible through `hit.Shape.SurfaceMaterial`
  is still unverified. The raw material/shape name is available separately
  through `hit.Shape.SurfaceMaterial` (see 1.3).
- Player traces are not surface-consistent: in the live run a plain physics ray
  to the player's body reported the default surface, while the projectile-style
  trace to the torso reported `flesh`. Treat `Surface` as secondary for players
  and classify `Player` by component (see 4.2).

### 1.2 Public `Surface` members (and what is NOT public)

`Sandbox.Surface` is `public partial class Surface : GameResource`
(`sbox-public:engine/Sandbox.Engine/Resources/Surface.cs:14`, XML `T:Sandbox.Surface`
at `Sandbox.Engine.xml:22633`). It is a `GameResource` with `.surface` files.

| Member | Accessibility | Meaning / evidence |
|---|---|---|
| `BaseSurface` | public `string { get; set; }` (installed DLL getter returns `string`; XML 22645; source `Surface.cs:37`) | Filepath of the base surface, not an object and not a name. Stock: `"surfaces/default.surface"` for almost everything; `grass.surface` has `"surfaces/dirt.surface"`; `default.surface` points to itself. IMPORTANT: metal, metal.sheet, wood, wood.sheet, plastic, plastic.sheet, rubber, glass, ceramic, fabric, cardboard and flesh ALL have `BaseSurface == "surfaces/default.surface"`, so `BaseSurface` alone CANNOT distinguish them. Only `grass` (base dirt) and `dirt` differ. Read `ResourceName` / `Shape.SurfaceMaterial` first. |
| `GetBaseSurface()` | public `Surface` | Resolves `BaseSurface` to a loaded Surface; excludes self; for default (`Index == 0`) returns null; for other surfaces returns `All[0]` if the path did not match. Source `Surface.cs:95-101`, XML 22696. |
| `AudioSurface` | public enum `Sandbox.AudioSurface { get; set; }` (installed DLL getter returns the enum; XML 22650; source `Surface.cs:42`) | Secondary classifier hint. Stock values: grass=Curtain, dirt=Soil, metal=Metal, metal.sheet=Steel, wood=Wood, plastic/plastic.sheet/slippy_wheels=Linoleum, rubber=Foam, glass=Glass, ceramic=Ceramic, fabric=Fabric, cardboard=Paper, flesh=Leather, default=Generic. `Curtain` is grass, so do not map AudioSurface without the raw name/kind. |
| `Description` | public `string { get; set; }` | Mostly empty; stock default = `"The default surface."`, metal = `"Generic metal"`, metal.sheet = `"Thin/Hollow Metal"`, ceramic = `"Ceramic/Porcelain/Pottery"`. Not a reliable primary signal. XML 22655; source `Surface.cs:47`. |
| `Splatter` | public `SplatterData { get; set; }` | Decals drawn behind hits; see section 2. XML 22939; source `Surface.Splatter.cs:45`. |
| `PlaceSplatter` | public `GameObject` instance method | See 2.1. XML 22944; source `Surface.Splatter.cs:56`. |
| `PrefabCollection` | public `SurfacePrefabCollection { get; set; }` | Modern bullet impact prefabs: `BulletImpact`, `BulletImpactDecal`, `BluntImpact` (each a `GameObject` prefab reference). XML 22844; source `Surface.Prefabs.cs:31`. |
| `ImpactEffects` | public but `[Obsolete, Hide, EditorBrowsable(Never)]` | Legacy lists (`Regular`, `Bullet`, `BulletDecal`, `SoftParticles`, `SoftDecal`, `HardParticles`, `HardDecal`, `List<string>`). All null in every stock `.surface`; do not use. XML 22769; source `Surface.Obsoletes.cs:11-55`. |
| `Tags` | public `string { get; set; }` | One space-separated string; plus public `HasTag(string)`, `HasAllTags(params string[])`, `HasAnyTags(params string[])`. All stock surfaces have `"Tags": null`. XML 22970-23000; source `Surface.Tags.cs:17-58`. |
| `All` | `internal static Dictionary<int, Surface>` | NOT script-accessible despite being in XML (22638). Use `FindByName`, `hit.Surface`, `GetBaseSurface()`, or `ResourceLibrary.GetAll<Surface>()`. Source `Surface.cs:20`. |
| `FindByName(string)` | public static `Surface` | Looks up by physics name (`PhysicsName` = `ResourceName` for core surfaces; full mount path for mounted ones); may synchronously load mounted paths. Source `Surface.cs:209-214`, XML 22719. |
| `FindByIndex(int)`, `FindByNameHash(uint)`, `GetSplatter(Surface)`, `PhysicsName`, `Index`, `NameHash`, `TagList` | internal/private | Not for scripts. XML documents several anyway; do not rely on XML presence as proof of access. |
| `ResourcePath`, `ResourceName` | public (inherited `Resource`) | `ResourceName` = file name without extension (`"metal.sheet"`, `"grass"`, `"flesh"`, `"default"`); `ResourcePath` = `"surfaces/metal.sheet.surface"` for core assets. `Sandbox.Graphics.xml:1863,1868`; `sbox-public:engine/Sandbox.Graphics/Resources/Resource.cs:34,40,104`. Workshop scripts classify with `trace.Surface.ResourceName` (`3854806914/.../motorbike.csx:882`, `3855854397/pac/src/parts/pacevents2.csx:509`, `3847505906/.../picassofxsceneworld.csx:81`). |

Advisory for the current worktree: the uncommitted `SurfaceKindForHit` in
`AceShotFx.csx` (see section 8) derives the family from `hit.Surface.BaseSurface`
plus `AudioSurface` only for `curtain` (all other AudioSurface values are
ignored). Because `BaseSurface` is `surfaces/default.surface` for
metal/wood/plastic/glass/etc., that helper currently maps those raw names to
`metal` or the `kind` fallback (so wood/glass/plastic props become `metal`), and
`kind == World` (old `ClassifyHit` mislabels static non-map props) becomes
`concrete`. A bare `dirt` surface is also missed: it has base
`surfaces/default.surface` + AudioSurface `Soil`, so only `grass` (base dirt +
Curtain) is detected. Its comment that "Surface fields are StringToken" is also inaccurate:
installed DLL metadata shows `get_BaseSurface` returns `string` and
`get_AudioSurface` returns the `AudioSurface` enum; `Convert.ToString(...)` is
harmless but not needed for those two. Prefer `hit.Surface.ResourceName` (for
example `"grass"`, `"dirt"`, `"metal"`, `"metal.sheet"`, `"wood"`, `"wood.sheet"`,
`"plastic"`, `"plastic.sheet"`, `"rubber"`, `"glass"`, `"ceramic"`, `"fabric"`,
`"cardboard"`, `"default"`) and `hit.Shape?.SurfaceMaterial` (raw, unverified),
then BaseSurface/AudioSurface fallbacks. `ResourceName` is public `string` in the
installed `Sandbox.Graphics.dll`; verify the actual values on the probe hit.

`SplatterData` (public struct, XML 22909; source `Surface.Splatter.cs:8-40`):
`List<DecalDefinition> Decals`, `float Distance = 96`, `RangedFloat Scale = 1`,
`float FadeIn = 0.25`, `float CoverageRange = 0.33`. Stock `flesh.surface` overrides
with blood decals, `Distance: 82`, `Scale: "1.5 2.0999999"`, `FadeIn: 0.37`.

### 1.3 `hit.Shape.SurfaceMaterial` and map hit shape

- `SceneTraceResult.Shape` is `Sandbox.PhysicsShape` (public class;
  `sandbox-public:engine/Sandbox.Engine/Systems/Physics/PhysicsShape.cs:8`).
  Public getter `string SurfaceMaterial` (`PhysicsShape.cs:104-107`) returns
  `_shape?.SurfaceMaterial`; `PhysicsShape3d.SurfaceMaterial` getter is
  `native.GetMaterialName()` (`Systems/Physics/3d/PhysicsShape3d.cs:277-280`).
  `PhysicsShape.Surface` (public `Surface`, source `PhysicsShape.cs:110-114`) is
  the resolved object. `Surfaces` (`Surface[]`) is setter-only (used by mesh /
  heightfield collision), so you cannot read the per-triangle list; `hit.Surface`
  is the per-triangle resolved surface.
- For MapInstance-built maps, `MapInstance` builds mesh shapes with
  `UseShapeSurface(mesh.Surface, mesh.Surfaces)` (`MapInstance.Collision.cs:128`)
  from `world_physics.vphys`; the hit GameObject/body is the map's "World Physics"
  object (`MapInstance.cs:345-352`: name `"World Physics"`, tag `"world"`, parented
  to the MapInstance, `MapCollider`), and `UpdateTags`/`SetCollisionAttributes`
  copy tags onto shapes (`MapInstance.Collision.cs:37-60,140-198`). Current ACE
  detects map hits via `GetComponentInParent<MapInstance>(true)` (`AceShotFx.csx:251`).
- Live Flatgrass (the built-in `facepunch.flatgrass` in the dev/probe scene) did
  NOT go through that object: map floor traces hit `go='Collision 0'`, parent
  `'World'`, components `[Collider]` (no `MapInstance`, no `MapCollider`, no
  `ModelRenderer`, no `Rigidbody`); terrain hit `go='Terrain'`, parent `'terrain'`,
  `[Terrain,Collider]`. So world detection must cover both: (a) `MapInstance` /
  `Terrain` / `MapCollider` / `hit.HasTag("world")`, and (b) the built-in-map
  shape: bare `Collider` (no renderer, no Rigidbody) named `Collision N` under
  parent `World`, or simply "no `ModelRenderer`/`SkinnedModelRenderer` and no
  `Rigidbody`" as a fallback. Do not treat a static prop that HAS a renderer
  (for example `AceDiagWall`: `[ModelRenderer,BoxCollider,Collider]`, no
  Rigidbody) as world.
- `hit.HasTag("world")` was not logged in the live run and remains unverified;
  `hit.GameObject.Tags` was not logged either. `MapGeometry.WorldTags` exists
  for the mesh-trace path (`Scene.Trace.cs`), but the built-in physics path's
  tags need a probe.
- Expect `hit.Shape.SurfaceMaterial` to be the raw material name (for example
  `"concrete"`, `"brick"`, `"metal.sheet"`, `"grass"`) even when `hit.Surface`
  has fallen back to default. Live run did not log `Shape.SurfaceMaterial` or
  `hit.Surface.ResourceName`; both remain the top missing measurements for
  confirming concrete/brick vs default and for deciding whether `ResourceName`
  is a simpler primary signal than BaseSurface/AudioSurface.
- `SceneTraceResult` also has `Direction` (trace travel direction), `Normal`,
  `HitPosition` (requires `UseHitPosition(true)`), `Bone`, `Hitbox`, `Collider`,
  `Component`, `Body`, `Triangle` (mesh physics shape only), and shape tags
  `HasTag(StringToken)` (the `string[] Tags` property is obsolete). There is no
  material name lookup via `Triangle`.

## 2. Real decal placement from script

### 2.1 `Surface.PlaceSplatter` - exact semantics

Signature (public instance method, source `sbox-public:engine/Sandbox.Engine/Resources/Surface.Splatter.cs:56-63`;
XML 22944-22953): `public GameObject PlaceSplatter( Vector3 position, Vector3 direction, GameObject hitObject = null )`.

- `position`: where the hit landed. `direction`: the direction the hit was
  TRAVELLING (incoming shot direction, not the surface normal). `hitObject`: what
  was hit; the trace passes through it. Returns the decal's GameObject, or null.
- Guards: dedicated server or `direction.IsNearlyZero()` -> null; splatter has no
  decals or `Distance <= 0` -> null; scene invalid -> null.
- Splatter resolution: `HasSplatter ? Splatter : GetBaseSurface()?.Splatter ?? default`
  (lines 65-70); `HasSplatter` is `Splatter.Decals is { Count: > 0 }`. So a surface
  with no own Splatter inherits its base surface's Splatter (none in stock except
  flesh).
- Trace: `scene.Trace.Ray(position, position + direction * splatter.Distance)`,
  then `TraceBehind` (lines 117-138):
  - if `hitObject` is invalid/null: plain `trace.Run()` from `position`.
  - if `hitObject` has a `MapCollider` component (map geometry): it finds the
    entry shape via `Ray(position - direction, position + direction)`, runs
    `trace.RunAll()` from the hit position inward, and takes the first hit with
    `Shape != entryShape`, `!StartedSolid`, and `Distance > 0.5f` (that is, a
    surface behind/on the far side of the map collider).
  - otherwise (a player/ragdoll/prop): it traces from the hit position along the
    incoming direction while ignoring the hit object's `ModelPhysics` hierarchy
    (whole ragdoll) or the hit object itself.
  - So the decal is placed on whatever is BEHIND the hit object, not on the
    object/surface that was hit.
- Spawn: `go = scene.CreateObject(false)`, name `"splatter"`,
  `Flags |= NotSaved | NotNetworked`, transform at `tr.HitPosition` with
  `Rotation.LookAt(-tr.Normal)`; adds `TemporaryEffect`, adds `Decal`:
  `Decals = [random DecalDefinition from Splatter.Decals]`,
  `Scale = splatter.Scale.GetValue()`, `CoverageFadeIn = splatter.FadeIn`,
  `CoverageRange = splatter.CoverageRange`, `Transient = true`; note it does NOT
  set `Size`, `Depth`, `LifeTime`, or `ColorTint` (defaults: Size 1,1, Depth 8,
  LifeTime 0, white). Then `BaseCombatWeapon.AttachToHit(go, tr.GameObject,
  tr.HitPosition)` (bone/hit-object parenting) and `go.Enabled = true` (lines
  72-113).
- Stock use: only `flesh.surface` has Splatter:
  `decals/blood/blood_splatter_02.decal`, `_03` (both Width 32), `_04` (Width 16);
  Distance 82; Scale 1.5-2.1. With default Size (1,1), placed blood decals are
  48-67 world units (02/03) or 24-33.6 (04) across - large. Not live-tested yet:
  the 15:44 diag probe did not call `PlaceSplatter`; screenshot/cap it before
  wiring it for kills.
- Verdict: `PlaceSplatter` is a blood-behind-the-target effect, NOT a general
  bullet-hole path. On Flatgrass world surfaces (no Splatter) it returns null. A
  direct call on a wall with the `flesh` surface would only place blood if a
  different traceable shape lies inside 82 units along the bullet's continuation;
  do not use it as a decal router.

### 2.2 `Surface.Splatter`, `ImpactEffects`, and `PrefabCollection`

- `Splatter` is covered above.
- `ImpactEffects` / `ImpactEffectData` are legacy and `[Obsolete, Hide,
  EditorBrowsable(Never)]`. Every stock `.surface` has `ImpactEffects` fields all
  null (verified by parsing all 18 `core/surfaces/*.surface`); all real bullet
  decal wiring is via `PrefabCollection`. `ImpactEffects.BulletDecal` is
  `List<string>` of `.decal` paths (source `Surface.Obsoletes.cs:27`), not a
  `GameObject` prefab; do not build on it.
- `PrefabCollection.BulletImpactDecal` is a `GameObject` prefab reference
  (`Surface.Prefabs.cs:18`). Stock values are the `core/prefabs/surface/*-decal.prefab`
  files (table in section 3). `BulletImpact` is the particle prefab. Both are
  public.
- `BaseCombatWeapon.ImpactPrefab` resolves the same fallback chain: own prefab,
  else `GetBaseSurface()?.PrefabCollection.*` (`BaseCombatWeapon.Effects.cs:225-228`).
  For a default surface `GetBaseSurface()` is null, so own prefabs are used.

### 2.3 `BaseCombatWeapon.ImpactPrefab` / `ImpactEffect` - public static, callable

Source: `sbox-public:engine/Sandbox.Engine/Scene/Components/Game/Weapon/BaseCombatWeapon.Effects.cs`.
XML: `BaseCombatWeapon.ImpactEffect` 31393-31409, `ImpactPrefab` 31411-31425.

- `public static void ImpactEffect( SceneTraceResult tr )` (line 164): no-op if
  `!tr.Hit`; otherwise plays the surface's `SoundCollection.Bullet` (or base) and
  calls `ImpactPrefab(hitObject, surface, position, normal, tr.Direction)`.
- `public static void ImpactEffect( in ShotEffect shot )` (line 173) and
  `public static void ImpactEffect( in ShotEffect shot, Vector3 direction )`
  (line 178): same via a `ShotEffect`; direction defaults to zero.
- `public static void ImpactPrefab( GameObject hitObject, Surface surface,
  Vector3 position, Vector3 normal )` (line 207): forwards
  `direction = Vector3.Zero` (skips Splatter).
- `public static void ImpactPrefab( GameObject hitObject, Surface surface,
  Vector3 position, Vector3 normal, Vector3 direction )` (line 218):
  - returns on dedicated server or invalid surface;
  - picks `BulletImpact` / `BulletImpactDecal` from `surface.PrefabCollection`,
    falling back to base surface;
  - spawns the particle prefab (`becomeOrphan: true`) regardless of hit object;
  - spawns the decal prefab ONLY `if (hitObject.IsValid())` (`becomeOrphan: false`);
  - calls `Surface.PlaceSplatter(surface.GetSplatter(baseSurface), position,
    direction, hitObject)` (line 237).
- `SpawnImpactPrefab` (lines 240-263): `prefab.Clone(new CloneConfig { Transform =
  new Transform(position, Rotation.LookAt(-normal, Vector3.Random)), StartEnabled
  = true })`; `Flags |= NotSaved | NotNetworked`; sets `TemporaryEffect.BecomeOrphan`
  from the parameter; `AttachToHit(impact, hitObject, position)`.
- `AttachToHit` (lines 265-285, internal): if hit object valid, looks for a
  `SkinnedModelRenderer` in children with `CreateBoneObjects == true`; if found,
  parents to the closest bone object (`GetClosestBone` -> `GetBoneObject`), else
  `impact.SetParent(hitObject, true)`.
- These statics are callable from `.csx` even though ACE's `AceGun` is not a
  `BaseCombatWeapon`: a shipped workshop weapon calls
  `BaseCombatWeapon.ImpactPrefab(shot.HitObject, shot.Surface, shot.HitPosition,
  shot.Normal)` (`3855778202/weapons/dnf/dnfweapon.csx:895`), and another calls
  `BaseCombatWeapon.ImpactEffect(tr)` (`3842105935/scripts/attack_helicopter.csx:1171`).
- Trade-off: `ImpactPrefab` always spawns the stock particle prefab as well as
  the decal. Stock `*-bullet.prefab` files contain `ParticleEffect` smoke ring /
  smoke / fleks children; `metal_bullet.prefab` adds an `impact.sparks` particle
  with a `ParticleLightRenderer`. ACE already spawns its own sparks/shrapnel and
  previously avoided lights because of a first-use hitch (`impact-fx.md:135`).
  So prefer `ImpactPrefab` only if ACE deliberately replaces its own impact
  sparks/dust; otherwise clone the decal prefab directly (2.4).
- There is no public decal-only static helper that returns the decal object.
  `AttachToHit` is internal; script code must parent itself (or use `ImpactPrefab`).

### 2.4 Cloning the decal prefab vs creating `Decal` directly

**Prefab clone (recommended first try).**
- `Surface.PrefabCollection.BulletImpactDecal` is a `GameObject` prefab; engine
  code clones it with `prefab.Clone(new CloneConfig { Transform = ..., StartEnabled
  = true })` (`BaseCombatWeapon.Effects.cs:245-249`). `GameObject.Clone(in
  CloneConfig)` is public (`GameObject.Clone.cs:19`).
- Path clone: `public static GameObject Clone( string prefabPath, CloneConfig?
  config = default )` (`GameObject.Clone.cs:277-281`) -> `ResourceLibrary.Get<PrefabFile>(prefabPath)`
  -> `Clone(prefabFile, config)`. `Resource.FixPath` trims a leading `/`
  (`Resource.cs:73-83`), so both `"/prefabs/surface/dirt-bullet-decal.prefab"` and
  `"prefabs/surface/dirt-bullet-decal.prefab"` normalize the same. `CloneConfig`
  is `public struct CloneConfig { public bool StartEnabled; public Transform
  Transform; public string Name; public GameObject Parent; ... }` plus ctor
  `(Transform, GameObject, bool, string)` (`GameObject.Clone.cs:345-361`); XML
  `T:Sandbox.CloneConfig` 42926.
- Live 15:44: the leading-slash path clone worked for all 16 test clones
  (`/prefabs/surface/{dirt,default,metal,wood,flesh}-bullet-decal.prefab`), from
  the probe's instance helper (`AceImpactDiagProbe.SpawnDecal`); the Lead also
  confirmed it working from a static helper. Clone returned a valid object with a
  `Decal` child each time; bounds matched `Width * Scale` (dirt 24 at 3,
  default/concrete 15 at 2.5, metal 8 at 2, wood 12 at 2, flesh 9 or 4.5 at 1.5
  because the random definition pick saw Width 6 vs 3). Path cloning is therefore
  the proven path; keep the clone call in a static helper (as `AceImpactFx` is
  static) and verify the final caller once.
- Which to use: cloning `surface.PrefabCollection.BulletImpactDecal` (with
  `GetBaseSurface()` and finally `Surface.FindByName("default")` fallback) is
  closest to engine behavior and uses already-loaded prefab data; path clone is
  simpler for a fixed family map (and now live-proven). Clone
  `surface.PrefabCollection.BulletImpactDecal` when you want the map/config's own
  prefab or a per-surface override; path clone for the fixed family map / replay.
  If the path clone ever returns null (prefab not cached), fall back to the
  surface property or to `BaseCombatWeapon.ImpactPrefab`. `GameObject.Clone(string)` calls
  `ResourceLibrary.Get<PrefabFile>` (cached lookup), not a guaranteed disk load.
- Prefab shape (all 12 stock `*-bullet-decal.prefab`): root with `TemporaryEffect`
  (`DestroyAfterSeconds = 1`, `WaitForChildEffects = true`, `BecomeOrphan =
  false`), one child named `Decal` with `Sandbox.Decal`: `Decals` = 2-7 paths,
  `Size = (1,1)`, `Depth = 8` (4 for fabric/wood), `Scale` = ParticleFloat range
  `0.75-1.25` (flesh 0.75-1.5, cardboard 0.3-1.0, fabric 0.6-1.0), `Rotation` =
  0-360 range, `Transient = true`, `LifeTime = 0`, `AttenuationAngle = 1`,
  `ColorMix = 1`, `ColorTint` white. `GetComponentInChildren<Decal>(true)` gets
  the component; set `decal.Scale` (float works) to size it. See section 3 for
  natural sizes.
- Cloning `/prefabs/engine/scorch.prefab` gives a single GameObject with BOTH
  `TemporaryEffect` and `Sandbox.Decal` on the root (not a child), using
  `decals/scorchmarks/decal_scorchmark_01.decal` (Width 128; 02 is 64), Size
  (1,1), Depth 8, Scale 1, Transient true, LifeTime 0, white tint. Good for
  detonation/HE scorch; natural size is huge (128 units at Scale 1), so shrink
  with `decal.Scale` (for example 0.1-0.4) and verify visually.
- Prefab caveat: `Decal` size = `Size.x * def.Width * Scale` by
  `Size.y * def.Height * Scale` (`Decal.cs:287-300`). If you want ACE's caliber
  diameter exactly, either accept the prefab's natural engine sizes (4-10 units)
  or pin a single definition (`decal.Decals = new List<DecalDefinition> {
  chosen }`) and set `Scale = diameterInches / chosen.Width`. Real engine decal
  natural sizes are larger than ACE's 7.62 mm mark (1.2 in), so a 1:1 caliber
  mapping needs a deliberate scale policy.
- Live orientation: in the 4-variant test, all of `LookAt(n)`, `LookAt(-n)`,
  `LookAt(right,n)` and `LookAt(right,-n)` cloned with valid bounds, but only
  `Rotation.LookAt(-normal)` was visible in the screenshot (Lead + image
  `docs/reports/screenshots/impact_diag.png`). Use only `LookAt(-normal)` (or the
  engine's `LookAt(-normal, Vector3.Random)` roll variant); the other orientations
  are not valid decal placements.

**Direct `Decal` (full control / fallback).**
- `Decal` is `[Expose] public sealed partial class Decal : Component, ...`
  (`sbox-public:engine/Sandbox.Engine/Scene/Components/Render/Decal.cs:16`;
  XML 37646). `Decals` is public settable
  `List<DecalDefinition>` (line 19; no XML doc entry, but public; a workshop gore
  script does `decal.Decals = new List<DecalDefinition> { look }` at
  `3851749755/scripts/gore/game/film/gorebloodfilms.csx:326-327`).
- Exact property types/defaults (`Decal.cs:40-127`):
  `LifeTime` `ParticleFloat` = 0; `Looped` bool; `Transient` bool; `Size` `Vector2`
  = 1; `Scale` `ParticleFloat` = 1; `Rotation` `ParticleFloat` = new(0,360);
  `Depth` float = 8; `Parallax` `ParticleFloat` = 1; `ColorTint` `ParticleGradient`
  = Color.White; `ColorMix` `ParticleFloat` = 1; `AttenuationAngle` float = 1;
  `CoverageAmount` `ParticleFloat` = 1; `CoverageRange` float = 0.07;
  `CoverageFadeIn` float = 0; `SortLayer` uint; `WorldBounds` public `BBox`
  getter. `ParticleFloat` has `implicit operator ParticleFloat(float)` (`ParticleFloat.cs:97`);
  `ParticleGradient` has `implicit operator ParticleGradient(Color)` (`ParticleGradient.cs:35`).
- `DecalDefinition` is `public sealed class DecalDefinition : GameResource`
  (`DecalDefinition.cs:11`; XML 18356), `.decal` assets; public `Width`/`Height`
  float defaults 16 (lines 92-97; XML 18418/18423), `Tint` Color, `ColorMix`,
  `BlendMode`, `ColorTexture`, `NormalTexture`, `HeightTexture`, etc. A runtime
  `new DecalDefinition()` with runtime textures also works from script (gore
  script, `gorebloodfilms.csx:317-326`), but for stock impact decals cloning the
  prefab is far less code.
- Loading a definition by path: `ResourceLibrary.Get<DecalDefinition>("decals/...decal")`
  is public (`ResourceLibrary.cs:972`, XML 21484) but only returns CACHED
  resources; `GameResource.Load<T>` (`GameResource.cs:249`) likewise returns
  cached/mounted only; `ResourceLibrary.LoadAsync<T>` (`ResourceLibrary.cs:1005`)
  can load. Decal definitions referenced by a loaded decal prefab are already
  cached, so clone/load the prefab before calling `Get`, and verify non-null live.
- Lifecycle for direct `Decal`: if you add `Decal` to an ACE mark root, either
  leave `Transient = false` (ACE's own 256 cap + 90 s mark lifetime bound it; the
  `Decal` component is destroyed with the root) or keep `Transient = true` and
  accept `DecalGameSystem` eviction (1000 default, oldest first) as an extra
  safety net. Do NOT rely on a bare `Decal` component being cleaned up by
  `DecalGameSystem` unless a `TemporaryEffect` is present: eviction destroys the
  `Decal` component only, leaving an empty GameObject
  (`Decal.cs:66-70`, `DecalGameSystem.cs:31-48`).
- Decal projection/transform: `GetDecalVolume` returns
  `new Vector3(Depth, Size.x, Size.y)` then multiplies Y by `def.Width * scale`
  and Z by `def.Height * scale` (`Decal.cs:287-300`); `UpdateToDelta` builds
  `Transform.World.WithScale(Transform.World.Scale * size)` and applies the
  `Rotation` as a local-Z angle (`Decal.cs:310-314`). Local +X is depth, local Y/Z
  are the face. Engine spawns decals at the hit position with
  `Rotation.LookAt(-normal, Vector3.Random)` (`BaseCombatWeapon.Effects.cs:247`),
  i.e. local +X points INTO the surface; `PlaceSplatter` uses
  `Rotation.LookAt(-tr.Normal)` (`Surface.Splatter.cs:98`); workshop gore uses
  `Rotation.LookAt(-surface.Normal)` with the comment "looks into the surface"
  and positions at `surface.HitPosition + surface.Normal`
  (`3851749755/scripts/gore/game/goresurface.csx:78-86`). Follow
  `Rotation.LookAt(-normal)` (or the engine's random-up variant); do not assume
  `LookAt(+normal)` is correct.
- `Decal.WorldBounds` (`Decal.cs:303`; XML 37742) is public and useful for probes
  (actual world size/center).

### 2.5 Reconciling the earlier `ResourceLibrary=missing` probe

- The old probe (`AceImpactFxProbe.csx:176-198`) called
  `TypeLibrary.GetType("Sandbox.ResourceLibrary")` and got null, then logged
  `Decal=available DecalDefinition=available ResourceLibrary=missing Surface=available`
  (`docs/reports/logs/ace_impact_fx_probe.log:24`). That is a TypeLibrary lookup:
  `Decal`, `DecalDefinition` and `Surface` are `[Expose]`/GameResource/component
  types and are indexed; `ResourceLibrary` is a `public static class` helper
  (`ResourceLibrary.cs:957`) that TypeLibrary does not register. Null from
  TypeLibrary says nothing about compile-time/public API access.
- `ResourceLibrary` is in `Sandbox` (Sandbox.Engine.dll), public, and is used from
  `.csx` in shipped workshop scripts, for example
  `ResourceLibrary.GetAll<BaseAmmoResource>()` at
  `3855854397/pac/src/parts/pacevents2.csx:100`. `GameObject.Clone(string)` uses
  `ResourceLibrary.Get<PrefabFile>` internally. `BaseCombatWeapon.ImpactPrefab`
  is likewise called directly from `.csx` (`dnfweapon.csx:895`).
- `PlaceSplatter` is a public method on `Surface`; the old notes listed it as
  "available in principle ... untested" (`impact-fx.md:216-218`), not as
  unavailable. It was not called by any probe.
- Action: correct the "real decals not possible" wording in `impact-fx.md` and
  `ballistics-fx.md`, and make the next probe call the real APIs
  (`ResourceLibrary.Get<DecalDefinition>`, path/prefab clone, `PlaceSplatter`,
  `ImpactPrefab`) instead of only `TypeLibrary.GetType`. Note that
  `ResourceLibrary.Get`/`GameResource.Load` only return cached resources; a null
  result means "not preloaded", not "API unavailable".

## 3. Engine decal assets, stock surfaces, and Flatgrass

### 3.1 Decal assets under `core/decals/impact/**`

`<engine>/core/decals/impact/` has 10 surface directories (definition counts):
`ceramic` (3), `concrete` (4), `dirt` (2), `fabric` (3), `flesh` (7), `glass` (6),
`metal` (2), `plaster` (3), `plastic` (3), `wood` (4). Each def is
`decal_impact_<family>_NN.decal` plus color/normal/height textures (and `_RMO`
where present). Definition `Width`/`Height` (world units at Size 1, Scale 1):
ceramic 8, concrete 6, dirt 8, fabric 4 or 2.5, flesh 2/3/6, glass 8, metal 4,
plaster 6, plastic 3, wood 6. ColorMix: concrete 0.33, glass 0.4, metal 0.4,
wood 0.4 (others 1); these are tuned to blend into surfaces.

Other relevant stock decals: `core/decals/blood/blood_splatter_01..04.decal`
(01-03 Width 32, 04 Width 16); `core/decals/scorchmarks/decal_scorchmark_01.decal`
(Width 128) and `_02` (Width 64); `core/prefabs/engine/scorch.prefab` uses 01.

### 3.2 Do stock surfaces reference Splatter / impact prefabs?

Parsed all 18 `core/surfaces/*.surface`; results:

| Surface | BaseSurface | BulletImpactDecal prefab | Splatter |
|---|---|---|---|
| `default` | `surfaces/default.surface` (self) | `prefabs/surface/default-bullet-decal.prefab` (concrete 01-04) | none |
| `grass` | `surfaces/dirt.surface` | `prefabs/surface/dirt-bullet-decal.prefab` (dirt 01-02) | none |
| `dirt` | `surfaces/default.surface` | `dirt-bullet-decal.prefab` | none |
| `metal` | `surfaces/default.surface` | `metal_bullet-decal.prefab` (metal 01-02) | none |
| `metal.sheet` | `surfaces/default.surface` | `metal_bullet-decal.prefab` | none |
| `wood` | `surfaces/default.surface` | `wood_bullet-decal.prefab` (wood 01-04) | none |
| `wood.sheet` | `surfaces/default.surface` | `wood_bullet-decal.prefab` | none |
| `flesh` | `surfaces/default.surface` | `flesh_bullet-decal.prefab` (flesh 01-07) | blood_splatter_02/03/04, Distance 82, Scale 1.5-2.1, FadeIn 0.37 |
| `plastic` | `surfaces/default.surface` | `plastic_bullet-decal.prefab` (plastic 01-03) | none |
| `plastic.sheet` | `surfaces/default.surface` | `plastic_bullet-decal.prefab` | none |
| `rubber` | `surfaces/default.surface` | `plastic_bullet-decal.prefab` | none |
| `glass` | `surfaces/default.surface` | `glass_bullet-decal.prefab` (glass 01-04) | none |
| `ceramic` | `surfaces/default.surface` | `ceramic-bullet-decal.prefab` (ceramic 01-03) | none |
| `fabric` | `surfaces/default.surface` | `fabric_bullet-decal.prefab` (fabric 01-03) | none |
| `cardboard` | `surfaces/default.surface` | `cardboard-bullet-decal.prefab` (plaster 01-03) | none |
| `water` | `surfaces/default.surface` | none | none |
| `slippy_wheels` | none | none | none |
| (emitted `default-bullet-decal` = concrete decals) | | | |

Also: all stock `ImpactEffects` fields are null. `cardboard-bullet-decal` really
does point at `decals/impact/plaster/*` (verified in the prefab). `BulletImpact`
particle prefabs are `*-bullet.prefab`: default/cardboard/ceramic/dirt/plastic/
wood/glass/metal/plaster have smoke ring + smoke/fleks variants; metal has an
`impact.sparks` particle with `ParticleLightRenderer`; flesh has
`impact.flesh.mist`, `blood.squirt`, `blood droplets`; fabric only smoke.
`TemporaryEffect` root on every `*-bullet.prefab` (so `ImpactPrefab` particle
effects clean themselves up).

### 3.3 Flatgrass: material -> physics surface -> expected decal

`materials/**/*.vmat_c` in the Flatgrass content (workshop 3819030036, built-in
`facepunch.flatgrass`) embeds the material's physics surface name next to
`PhysicsSurfaceProperties` (same key as source `.vmat`: e.g.
`download/assets/materials/concrete/floor/concrete_polished_02_blend.*.vmat:51`
`PhysicsSurfaceProperties "concrete"`, `materials/wood/...:45` `"wood"`).
Extracted mapping (39 materials with a value; 14 without):

| PhysicsSurface | Count | Flatgrass materials (examples / full groups) |
|---|---|---|
| `concrete` | 9 | `concrete/wall/concrete_rough_a`, `concrete_polished_02_blend`, `floor_tile_blend_02`, `generic/concrete_glossy_used_blend`, `roofing/roof_bitumen_panels`, `hotspots/roof_bitumen_panels_hs`, `trims/pavement_trim_a_blend_old`, `trimsheets/concrete/concrete_trim_damaged_blend_01/02` |
| `metal` | 8 | `trimsheets/metal/{iron_trim_metal_blend, metal_trim_02, metal_trim_clean, metal_trim_galvanized, metal_trim_painted_02, metal_trim_painted_blend_01, metal_trim_painted_blend_03}`, `trimsheets/metal_details/metal_details` |
| `metal.sheet` | 3 | `metal/corrugated_wall_b_rust_blend`, `generic/floor_steel_diamond_plate_blend_a`, `hotspots/roof_metal_panels_a1_hs` |
| `wood` | 4 | `trimsheets/wood/{plywood_trim_painted, wood_trim_01, wood_trim_painted, wood_trim_polished}` |
| `grass` | 4 | `grass/floor_grass_dirt_blend_a`, `nature/leaves_a`, `nature/leaves_green_a`, `nature/leaves_snow_a` |
| `brick` | 3 | `generic/wall_brick_b`, `wall_brick_b_trim_noalpha`, `wall_brick_c_trim_noalpha` |
| `plastic` | 4 | `generic/trash_a`, `trimsheets/plastic/{plastic_trim, plastic_trim_clean_blend, plastic_trim_dirty_blend}` |
| `plastic.sheet` | 1 | `tiles/ceiling/ceiling_tiles_a` |
| `ceramic` | 1 | `generic/floor_tile_c` |
| `glass` | 1 | `glass/glass_a` |
| `rubber` | 1 | `cables/cable_a` |
| none | 14 | skybox, dev, tools/*, `lightroom_white`, `black_matte`, `pvc/pvc_trim/pvc_trim`, `decals/decal_pole_hole_a`, `generic/floor_concrete_ramp_a`, `generic/floor_drain_a`, `trims/pavement_trim_a_vc` |

`maps/flatgrass.vpk` world-node strings confirm these materials are actually used
by map geometry: e.g. `agg5_2_concrete_rough_a`, `agg8_2_concrete_glossy_used_blend`,
`agg17_4_floor_grass_dirt_blend_a`, `agg14_1_wall_brick_b`,
`agg19_1_roof_metal_panels_a1_hs`, `agg32_1_metal_trim_clean`,
`agg42_2_wood_trim_painted`.

Implications:
- Grass/terrain hits: `grass.surface` -> `dirt-bullet-decal.prefab` (dirt decals).
  Live (`map-far-down`, `Terrain` `[Terrain,Collider]`): `base='surfaces/dirt.surface'
  audio='Curtain' desc=''` - that is the `grass` surface. `hit.Surface.ResourceName`
  is expected to be `"grass"` (not yet logged); `hit.Surface.BaseSurface` is the
  dirt path, so match on `AudioSurface == Curtain` or on `ResourceName`.
- Metal/metal.sheet/wood/glass/ceramic/plastic/plastic.sheet/rubber hits map to
  their `*.surface` and decal prefabs.
- Concrete and brick have NO `.surface` resource in stock (`core/surfaces` has no
  concrete/brick; no map-local surfaces in the VPK). Live 15:44: Flatgrass map
  floor/roof hits are `'Collision 0'` (parent `'World'`, `[Collider]`) and resolve
  to `base='surfaces/default.surface' audio='Generic' desc='The default surface.'`
  -> `default-bullet-decal.prefab` (concrete 01-04). That is the intended look for
  concrete, but it also means concrete and brick are indistinguishable through
  the resolved Surface. Whether `hit.Shape.SurfaceMaterial` still exposes the raw
  `"concrete"`/`"brick"` name is still unverified (the diag probe did not log it);
  it does not matter for the default concrete look, only if you want a brick
  variant. `Surface.FindByName("concrete")` returns null.
- `PlaceSplatter` in Flatgrass: no world surface has Splatter, so it returns null
  on every Flatgrass wall/floor/prop hit. Only a `flesh` hit (player) can spawn
  blood behind the target, when a traceable surface lies within 82 units along the
  shot continuation. Do not expect PlaceSplatter to produce bullet holes in
  Flatgrass.

## 4. Inferring a useful surface family at a hit

### 4.1 Signals and access

| Signal | Accessible from `.csx`? | Value / reliability |
|---|---|---|
| `hit.Surface` (`SceneTraceResult.Surface`) | yes, public field | Resolved `Surface`; non-null on physics hits; resolved fallback can hide raw material name. Live: Flatgrass floor/roof -> default surface; terrain -> grass surface; player body ray -> default; player torso/projectile trace -> flesh. |
| `hit.Shape.SurfaceMaterial` | yes, public getter (`PhysicsShape.cs:104-107`) | Raw shape material name string (`native.GetMaterialName()`); may be empty/null for shapes without material; expected to be the best raw signal for Flatgrass map shapes (e.g. raw `concrete`/`brick`/`metal.sheet`); check `hit.Shape != null`. NOT logged in the 15:44 live run; still needs probe. |
| `hit.Surface.ResourceName` | yes, public (installed DLL: public `string` getter in Sandbox.Graphics) | `"metal"`, `"metal.sheet"`, `"wood"`, `"wood.sheet"`, `"grass"`, `"dirt"`, `"flesh"`, `"plastic"`, `"plastic.sheet"`, `"rubber"`, `"glass"`, `"ceramic"`, `"fabric"`, `"cardboard"`, `"default"` (base fallback). Workshop precedent: motorbike/car scripts and `voxelrasterizer.csx:1491` (`shape.SurfaceMaterial` then `shape.Surface?.ResourceName`). NOT logged yet in diag probe; use as the primary surface-name signal (BaseSurface cannot distinguish metal/wood/plastic/glass - see 1.2). |
| `hit.Surface.BaseSurface`, `GetBaseSurface()` | yes, public | Base path/object; grass -> dirt, everything else -> default. Useful for fallback decal prefab/palette. |
| `hit.Surface.Description` | yes, public | Only a few stock surfaces have text; low value. |
| `hit.Surface.AudioSurface` | yes, public enum | Fallback hint when name unknown: Metal/Steel -> metal; Wood -> wood; Concrete/Brick/Ceramic/Plaster -> concrete-ish; Soil/Gravel/Sand -> dirt; Glass -> glass; Linoleum/Foam -> plastic; Leather -> flesh-ish; Curtain is grass (!), so do not use AudioSurface alone. |
| `hit.Surface.Tags`, `HasTag/HasAnyTags` | yes, public | All stock null/empty; cheap support for custom surfaces. |
| `hit.HasTag(StringToken)` / obsolete `Tags` | yes | Shape tags from physics. Logged components for Flatgrass `Collision 0` were only `[Collider]`, for `Terrain` `[Terrain,Collider]`; tag values were not logged. MapInstance maps likely carry `"world"` (`MapInstance.cs:345-352` + `MapInstance.Collision.cs:37-60`); needs live probe on both paths. |
| `hit.GameObject` components | yes (`GetComponentInParent<T>(true)`) | `Player` -> flesh; `AceArmor` -> armor_steel; `AceInternalComponent` -> armor_steel; `AceAmmoCrate` -> metal_painted; `MapInstance` / `Terrain` -> world; `MapCollider` -> map (MapInstance maps); `Rigidbody` -> dynamic prop (not a surface signal); `SkinnedModelRenderer` -> creature/ragdoll; `ModelRenderer` -> prop renderer; `BoxCollider`/`CapsuleCollider` -> generic collider. Live built-in Flatgrass floor: `'Collision 0'` under `'World'`, only `[Collider]` (no MapInstance/MapCollider/ModelRenderer/Rigidbody); terrain: `'Terrain'`, `[Terrain,Collider]`; `AceDiagWall`: `[ModelRenderer,BoxCollider,Collider]`. |
| `hit.Component`, `hit.Collider`, `hit.Body` | yes | `Component` is body's component; `Collider`/`Shape` are the collider/shape; live flatgrass `Collision 0` components were `[Collider]`; MapInstance maps may give `MapCollider`; validate. `hit.Shape` non-null / `SurfaceMaterial` still unverified. |
| `hit.GameObject.Name` / `hit.GameObject.Tags` | yes | Weak heuristics; live built-in map floor is `"Collision 0"` parent `"World"` (not `"World Physics"`); MapInstance maps use `"World Physics"` with tag `"world"`. A static prop wall is `"AceDiagWall"` with a renderer. |
| `ModelRenderer` / `SkinnedModelRenderer` on hit object or parent | yes | `.Model.ResourcePath`, `.Tint` (public Color; `MapInstance` sets it from brush `rendercolor` at `MapInstance.cs:549`), `.MaterialOverride`, `.Materials` (public `MaterialAccessor`: `Count`, `GetOriginal(i)`, `GetOverride(i)`; `ModelRenderer.Materials.cs:122,64,72,82`). Live map hits have NO ModelRenderer on `Collision 0` / `Terrain`; map geometry material names are not exposed per hit. Static props (`AceDiagWall`) DO have ModelRenderer - use that as a prop-vs-map hint. |
| `Material.Name` / `.ResourcePath` / `.ResourceName` | yes | `Name` public get (internal set; `Material.cs:31`); `FilePath` is internal, use `ResourcePath`. Material names on Flatgrass props/models are content-dependent; heuristic only. |
| `Material.GetTexture("g_tColor")` / `FirstTexture` / `GetColor` | yes | `FirstTexture` public (`Material.Parameters.cs:56`); `GetTexture(string)` public (line 99); `GetColor`/`GetVector4` public (XML `Sandbox.Graphics.xml:1564,1569,1602`). |
| `Texture.AverageColor` / `GetPixels(mip)` / `GetBitmap(mip)` | yes | `AverageColor` public `Color?` compile-time average (`Texture.Description.cs:80`, XML 2718); `GetPixels(int mip = 0)` public `Color32[]` blocking (`Texture.Read.cs:15`, XML 2778); `GetBitmap(int)` blocking (XML 2783); `Width`/`Height` public. Workshop voxel addon reads mip pixels (`3854794621/voxel_everything/voxelrasterizer.csx:430,558-608`). |
| `Surface.All` | NO (internal) | Do not compile against it. `FindByName`, `GetBaseSurface`, `ResourceLibrary.GetAll<Surface>()` instead. |
| `Surface.ImpactEffects` | obsolete/hidden | Compile warning and null data; avoid. |
| `Material.FilePath` | internal | Use `Material.ResourcePath` / `ResourceName`. |
| `SceneTrace.UseRenderMeshes` | editor-only | Not for gameplay; gives `Surface = null`. |

### 4.2 Evidence for player and map context

- Player/citizen collision is `flesh`: `addons/citizen/Assets/models/citizen/prefabs/citizen_hitboxsetlist.vmdl_prefab`
  has `surface_property = "flesh"` on its hitboxes (e.g. lines 21, 32, 43, ...);
  `citizen.vmdl_c` strings contain `flesh` and `referenced_surface_property_0`;
  `flesh.surface` is the only surface with Splatter and has a flesh bullet-decal
  prefab. A gore workshop addon sets `shape.SurfaceMaterial = "flesh"` on its
  chunks (`3851749755/scripts/gore/game/gorechunks.csx:70,333`) and builds hulls
  with `.WithSurface("flesh")` (line 461). Current ACE detects players by
  `GetComponentInParent<Player>(true)` (`AceShotFx.csx:247`, returns
  `AceImpactKinds.Player`), not by surface. Still log
  `hit.Surface.ResourceName` and `hit.Shape.SurfaceMaterial` on a local-player
  body trace and a hitbox trace.
  Live 15:44 caveat: two plain physics traces to the same local player reported
  different surfaces - `player-ray` hit the body/capsule and reported
  `default`/`Generic`, while the pre-shot projectile-style trace reported
  `flesh` (`log:75-77`). Both hit `'Arthur'` `[Player,Rigidbody]`. So treat
  `Player` component as authoritative for flesh; `hit.Surface` is only a
  secondary signal. The pre-shot ray (same call as `AceProjectileVisual`) did
  report `flesh`, so first-impact player FX will normally see flesh, but do not
  depend on it. `hit.Surface.ResourceName` / `Shape.SurfaceMaterial` were not
  logged even for the player hit.
- Map: `MapInstance` world physics object is `"World Physics"`, tag `"world"`,
  `MapCollider` component, parented to the MapInstance (`MapInstance.cs:345-352`);
  `hit.GameObject.GetComponentInParent<MapInstance>(true)` works in current ACE
  for those maps. But the live built-in Flatgrass world is different: map floor
  hits are `go='Collision 0'`, parent `'World'`, components `[Collider]` (no
  `MapInstance`, no `MapCollider`, no `ModelRenderer`, no `Rigidbody`); terrain
  hits are `go='Terrain'`, parent `'terrain'`, `[Terrain,Collider]` (log
  lines 69-74). So the classifier must handle both the MapInstance path and the
  built-in `Collision N`/`World` path. `Terrain` is itself a `Collider`
  (`Terrain.cs:10`) and `TerrainMaterial` has a public `Surface`
  (`TerrainMaterial.cs:62`); the far-terrain hit's surface is the grass surface
  (`base=dirt`, `audio=Curtain`). `MapCollider` is a `Collider` subclass
  (`MapCollider.cs:10-12`); `hit.HasTag("world")` / `hit.Component` were not
  logged and remain unverified. A static prop with a `ModelRenderer` and
  `BoxCollider` but no `Rigidbody` (`AceDiagWall`) is NOT a map object - it
  reported the default surface too, so map detection must not be "no Rigidbody"
  alone.
- Current classifier weaknesses (`AceShotFx.csx:244-254`):
  - returns World when `GetComponentInParent<Rigidbody>(true) == null`, so any
    static non-map prop (brush, crate without Rigidbody, the probe's own
    `BoxCollider` wall) is classified World; the new classifier should treat only
    `MapInstance` / `Terrain` / `MapCollider` / world tag / world-tagged physics
    as map/world and otherwise use the surface + prop fallback.
  - returns Metal for all `AceArmor`, `AceInternalComponent`, `AceAmmoCrate`, with
    no distinction between armor steel and painted metal; and no wood/glass/
    plastic/grass/dirt/concrete distinction.
  - ignores `hit.Surface`, `hit.Shape.SurfaceMaterial`, renderer/model names, and
    `Player` surface entirely.
- `hit.GameObject` for ACE armor/crates: `AceArmor` is a Component on a prop;
  `AceAmmoCrate` and `AceInternalComponent` similarly in parent chain. Existing
  `ClassifyHit` order: Player, AceArmor, AceInternalComponent, AceAmmoCrate,
  MapInstance, Terrain, Rigidbody. Keep component context ahead of raw surface
  where ACE semantics override the model's physical material (armor plates are
  steel even if the hosting prop's surface is default).

### 4.3 Compile-risk notes

- `Surface.All`, `FindByIndex`, `FindByNameHash`, `GetSplatter`, `PhysicsName`,
  `TagList` are internal; do not use from `.csx` (XML lists some of them because
  doc generation includes internals).
- `Surface.ImpactEffects` and `ImpactEffectData` are `[Obsolete, Hide,
  EditorBrowsable(Never)]`; avoid.
- `SceneTraceResult.Tags` is `[Obsolete]`; use `HasTag("world")`.
- `Surface` and `Decal` are real public types; `Decal.Decals` is public but has
  no XML doc entry; `ModelRenderer.Tint` and `SkinnedModelRenderer.CreateBoneObjects`
  are public in source with no XML member; `TemporaryEffect` is in the GLOBAL
  namespace (`T:TemporaryEffect` in XML, source has no namespace), not
  `Sandbox.TemporaryEffect`.
- `PhysicsShape` is a sealed class (not struct); `hit.Shape` can be null; access
  `hit.Shape?.SurfaceMaterial`.
- `Material.FilePath` is internal; `Material.Name` getter is public but setter
  internal; `Material.ResourcePath` is public.
- `ResourceLibrary` is public but not in TypeLibrary; `ResourceLibrary.Get` only
  returns cached resources. `GameObject.Clone(string)` also relies on cached
  prefab. Preload via surface prefab reference/`BaseCombatWeapon.ImpactPrefab`, or
  use `ResourceLibrary.LoadAsync<T>` if async is acceptable.
- `ImpactPrefab`/`PlaceSplatter` touch `BaseCombatWeapon.AttachToHit` and
  `SkinnedModelRenderer` bone APIs (`CreateBoneObjects` public,
  `SkinnedModelRenderer.cs:17`; `GetClosestBone` line 217; `GetBoneObject` line 14)
  - fine to call, but the internal `AttachToHit` itself is not callable; implement
  your own parent/bone attach if not using `ImpactPrefab`.
- `Application.IsDedicatedServer` is public (XML 43; `Networking.IsDedicatedServer`
  also public, XML 59197); `ImpactPrefab` and `PlaceSplatter` already no-op on
  dedicated servers. For manual clones, guard on it (ACE's existing marks are
  local-only and checks are usually done by callers, but a dedi host calling
  `AceProjectileVisual` is unlikely).

## 5. Color sampling

Feasible for props; not for Flatgrass map geometry. Details:

- `ModelRenderer.Tint` is a public `Color` (source `ModelRenderer.cs:44-60`; default
  `#FFFFFF`). Map brush entities set it from `rendercolor` (`MapInstance.cs:548`),
  and props/tools may tint; many models are pure white, so treat it as an optional
  multiplier/blend, not a color source. `SkinnedModelRenderer` derives from
  `ModelRenderer` and exposes the same.
- For a prop hit, find `ModelRenderer` (or `SkinnedModelRenderer`) on the hit
  object/parent; `renderer.Materials` is public (`ModelRenderer.Materials.cs:122`)
  and gives `MaterialAccessor`: `Count` (64), `GetOriginal(i)` -> `Model.Materials[i]`
  (72), `GetOverride(i)` (82). Use override if present, else original.
  `Material.Name` and `Material.ResourcePath`/`ResourceName` are readable and are
  good family hints (`metal`, `wood`, `concrete`, `plastic`, `glass`,
  `fabric`, etc.), though Flatgrass trimsheet/material names mix words.
- Base-color sampling: `Material.GetTexture("g_tColor") ?? Material.GetTexture("Color")
  ?? Material.GetTexture("g_tColorA") ?? Material.FirstTexture` is the pattern used
  by workshop voxel/asset scripts (`voxelrasterizer.csx:430`, `pacassets.csx:210`).
  From the texture, `tex.AverageColor` (public `Color?`, compile-time average; may
  be null) is the cheapest color; otherwise `tex.GetPixels(mip)` / `GetBitmap(mip)`
  can read pixels (blocking; the voxel addon downsamples to a small mip and
  caches). `Material.GetColor("g_vColorTint")`/`GetVector4` reads a material color
  parameter if the shader/material has one; Flatgrass materials are texture-driven
  so expect white/zero.
- Cost and correctness: `Materials` access, `GetTexture`, and file-header readback
  should not run per impact at machine-gun rate; cache per material/texture (the
  repo's static-readonly-holder pattern, or accept a small bounded cache). Texture
  readback blocks; prefer `AverageColor` and material-name heuristics. Trimsheet /
  blend materials mean `FirstTexture` may be one layer, not the visually dominant
  albedo.
- Map hits: `hit.GameObject` is `'Collision 0'` (parent `'World'`, `[Collider]`)
  on the built-in Flatgrass path, or `'World Physics'` (`MapCollider`) on
  MapInstance maps; neither has a `ModelRenderer`; `hit.Triangle` has no material
  lookup; the map's rendered geometry is separate from the hit GameObject. There
  is no per-hit map material color or material name API beyond
  `hit.Shape.SurfaceMaterial`/`hit.Surface`. So do not design map mark/color
  sampling around renderer/material access.
- Fallback recommendation: (1) use the real engine decal texture for the color and
  normal/PBR response (it already inherits surface PBR: `Decal` docs, XML 37646;
  concrete/glass/metal/wood definitions use low `ColorMix` to blend); (2) for
  procedural fallback or overlays, keep a fixed palette per normalized family
  (current `ScorchTint`/`HoleTint` in `AceImpactFx.csx:600-640` is the seed; add
  grass/concrete/metal_painted/armor_steel/flesh and keep values dark and
  desaturated); (3) optionally blend a small amount of `ModelRenderer.Tint` and/or
  material-name-sampled color for props, clamped so a white/odd material cannot
  produce a garish scorch; (4) leave decal `ColorTint` white by default. Never
  mutate a shared `DecalDefinition.Tint` (asset-wide, bumps `ChangeVersion`); set
  `decal.ColorTint` on the instance or build a runtime `DecalDefinition` (gore
  pattern) if per-instance tinting is wanted.

## 6. Recommended ACE surface classification and sync design

### 6.1 Normalized kinds and mapping

Proposed `AceSurfaceKind` int codes (payload-friendly, order arbitrary):

| Code | Kind | Primary signals | Real decal prefab (stock) | Palette/notes |
|---|---|---|---|---|
| 0 | `grass` | raw `grass`, `leaves`, `foliage` (or map + grass surface) | `prefabs/surface/dirt-bullet-decal.prefab` (grass surface points at dirt decals) | green-brown dust, low sparks; Flatgrass `floor_grass_dirt_blend_a` -> `grass` |
| 1 | `dirt` | raw `dirt`, `soil`, `sand`, `gravel`, `mud` | `dirt-bullet-decal.prefab` | brown dust; `dirt.surface` |
| 2 | `concrete` | raw `default` + map/world context; `concrete`, `brick`, `plaster`, `stone`, `rock`, `asphalt`, `cement`; fallback for map hits | `prefabs/surface/default-bullet-decal.prefab` (concrete 01-04); `plaster`/`ceramic` exotic optional | grey/brown scorch; live Flatgrass floor/roof `Collision 0` = default surface, so concrete+brick land here |
| 3 | `metal_painted` | raw `metal`, `metal.sheet`, `steel`, `iron`, `galvanized`, `aluminum` (non-ACE); `AceAmmoCrate`; prop with metal material | `metal_bullet-decal.prefab` | dark grey/blue scorch + warm rim; stock metal prefab has 4-unit decals |
| 4 | `armor_steel` | `AceArmor` or `AceInternalComponent` in parent chain; steel plate prop (component context beats raw default) | `metal_bullet-decal.prefab` (or skip real decal and keep ACE AP-dart style) | dark steel + hot rim; AP-dart style currently keyed by speed+penetration |
| 5 | `wood` | raw `wood`, `wood.sheet`, `timber`, `plywood`; prop model/material with wood | `wood_bullet-decal.prefab` | brown splinter scorch |
| 6 | `flesh` | `Player` in parent chain; raw `flesh`; creature/ragdoll; gore chunks set `flesh` | `flesh_bullet-decal.prefab`; optional `PlaceSplatter` blood behind target | dark red; no metal sparks |
| 7 | `plastic` | raw `plastic`, `plastic.sheet`, `rubber`, `pvc`, `vinyl`; prop model/material | `plastic_bullet-decal.prefab` | dark neutral; low sparks |
| 8 | `glass` | raw `glass`; prop model/material with glass | `glass_bullet-decal.prefab` | dark grey; maybe no scorch, glass chips optional |
| 9 | `other` | unresolved prop/default; ceramic, fabric, cardboard, water, leaves on non-map; unknown | `default-bullet-decal.prefab` or none (skip real decal) | generic grey; `ceramic`/`fabric` exotic optional extension |

`ceramic`, `fabric`, `cardboard` can either be treated as `other` or as an
internal extension because stock has dedicated prefabs; they are rare in Flatgrass
(ceramic 1 material, tiles; no fabric/cardboard materials in the Flatgrass list).
Keep `Kind` (existing Metal/World/Player/Prop) for coarse context and `Flags`, and
add `SurfaceKind` as the family code so old payloads can still map Kind -> default
family.

### 6.2 Decision order (single helper used by both first-impact and resolver)

Pseudo-order, each step only fills an unset family or map/world flag:

1. Determine map/world context: `hit.HasTag("world")` (verify) OR
   `hit.GameObject` has `MapCollider`/`MapInstance`/`Terrain` in parent chain OR
   `hit.Component`/`hit.Collider` is `MapCollider` OR the built-in-map fallback:
   the hit object has no `Rigidbody` and no `ModelRenderer`/`SkinnedModelRenderer`
   on self/parents (live: `'Collision 0'` under `'World'`, `[Collider]`), optionally
   name `"Collision N"` / parent `"World"`. The rendered-world path (`Terrain` or
   map) keeps `isMap` separate from `family`; a static prop with a renderer
   (`AceDiagWall`) is NOT map. Also treat `hit.GameObject == null` as map/other.
2. Component context (highest priority for ACE semantics):
   - `Player` in parent chain -> `flesh`.
   - `AceArmor` or `AceInternalComponent` in parent chain -> `armor_steel`.
   - `AceAmmoCrate` in parent chain -> `metal_painted`.
   (Optionally: if `Terrain`/`MapInstance` then raw surface decides grass/dirt/
   concrete/metal/wood/etc.)
3. Raw surface name: normalize `hit.Shape?.SurfaceMaterial` (preferred raw) and
   `hit.Surface?.ResourceName` (resolved) and `hit.Surface?.GetBaseSurface()?.ResourceName`;
   lowercase, strip mount prefix and `.surface`/`_c`; map through the table in
   6.1. If `default` + `isMap` -> `concrete`. If `default` + prop -> leave unset
   for step 4. Do NOT derive the family from `BaseSurface` alone: metal, wood,
   plastic, glass, ceramic, fabric and cardboard all have
   `BaseSurface = "surfaces/default.surface"`, and `grass` has `surfaces/dirt.surface`
   (only `ResourceName`/`Shape.SurfaceMaterial`/`AudioSurface` separate them).
   `AudioSurface` is a fallback only (Curtain=grass, Soil=dirt, etc.).
4. Renderer/model/material fallback for props: `ModelRenderer` parent chain ->
   `Model.ResourcePath`, material names (`GetOverride ?? GetOriginal`), token
   keywords; `hit.GameObject.Name`/tags last. If still unknown -> `other`.
5. `Surface.AudioSurface` fallback only if name/text missing; never override a
   recognized raw name.
6. `hit.Surface == null` (mesh trace/non-physics): component fallback (Player ->
   flesh, AceArmor -> armor_steel, isMap -> concrete, prop renderer heuristics ->
   family, else other).

Notes:
- `Surface.Tag`/`HasTag` custom surfaces: if a surface has tags, check them before
  the table (cheap; no stock values but useful for maps/custom surfaces).
- Do not parse `BaseSurface` as a name; `GetBaseSurface()`/`ResourceName` are
  cleaner. If a mounted surface's `ResourceName` is still just the file name after
  a mount path, normalize the path segment from `ResourcePath`/`PhysicsName` too.
- Live evidence for the built-in map: `Collision 0` floor -> default surface ->
  concrete family -> `default-bullet-decal`; `Terrain` -> grass surface (base
  dirt, audio Curtain) -> `dirt-bullet-decal`. `hit.Surface.ResourceName` /
  `hit.Shape.SurfaceMaterial` still need one probe log line to confirm the exact
  values and to see whether raw concrete/brick names are exposed.
- The resolver (`AceGun.ResolveFlight`) already has the full `SceneTraceResult hit`
  at each trace (`AceGun.csx:1092`); pass `hit` (or `hit.Surface`/`hitGo`/raw name)
  into `AddFx` so both first impact and replay use the same classifier.
- `AceProjectileVisual` has `hit` in scope (`AceProjectileVisual.csx:386-419`);
  replace `ClassifyHit(hit.GameObject)` with the new classifier and pass the
  family to `SpawnImpact`/the bridge. Keep `hitGo` and `normal` as today.

### 6.2b Historical review of the 15:45 `SurfaceKindForHit` draft (superseded)

SUPERSEDED (15:57): the Lead's later edits fixed the main gaps. Current
`SurfaceKindForHit` (in `AceShotFx.csx`) reads `hit.Shape.SurfaceMaterial`, then
`ResourceName`, the base surface name and the full `AudioSurface` string; the
new family names are accepted by `AceImpactFx.NormalizeSurfaceKind`; callers are
wired; `AceImpactFx` has `DecalPrefabFor`/`TryAddDecal`. The list below is kept
as review history only. The `StringToken` comment is still in the file (harmless
but wrong); the early `kind == Metal`/`Player` returns, the `default` prop ->
`metal` fallback, and the "no armor_steel/metal_painted split" notes still apply
to the current helper. See "Post-research integration update" for current state
and remaining cautions.

At 15:45 the worktree had an uncommitted addition to `AceShotFx.csx`
(`SurfaceKindForHit(SceneTraceResult)` at line 277 and
`SurfaceKindForHit(SceneTraceResult, int)` at line 283). It had three concrete
issues against the evidence:

1. It derived material from `hit.Surface.BaseSurface` + `AudioSurface`, not from
   `ResourceName` or `Shape.SurfaceMaterial`, and `AudioSurface` is only compared
   to `curtain` (the other enum values are ignored). That works for grass (base
   dirt + Curtain) and for map default (kind World -> concrete), but metal, wood,
   plastic, glass, ceramic, fabric and cardboard surfaces all have BaseSurface
   `surfaces/default.surface`; their names are never seen. A bare `dirt` surface
   (base default + AudioSurface Soil) is also missed. On a prop (kind `Prop`)
   with a wood/plastic/glass/dirt surface, the helper falls through to
   `return "metal"`. Fix: read `hit.Surface.ResourceName` (and
   `hit.Shape?.SurfaceMaterial`) first; use BaseSurface and the full AudioSurface
   enum only as fallbacks.
2. It checked `if (kind == AceImpactKinds.Metal) return "metal"` before reading
   the surface. That is fine for ACE armor/crates/internals but prevents a
   non-ACE metal prop from ever being distinguished; for the normalized list it
   is acceptable (armor vs painted needs an `AceArmor` check, not the coarse
   kind). Consider classifying `armor_steel` vs `metal_painted` from the
   component check inside the helper and leaving `Kind` coarse.
3. Its `kind == World` fallback becomes `concrete`; because old `ClassifyHit`
   returns World for any static non-map prop without a Rigidbody (`AceDiagWall`),
   static wood/metal props would become concrete. Either fix `ClassifyHit`'s map
   test or classify props before the World fallback using the renderer.
4. The comment "Surface fields are StringToken (value type)" is inaccurate for
   the installed build: `get_BaseSurface` returns `string`, `get_AudioSurface`
   returns the `AudioSurface` enum (see section 1.2). `Convert.ToString` still
   works; `hit.Surface.BaseSurface` can be used directly as a string.
5. Its returned names (`grass`, `concrete`, `cardboard`, `plaster`, `prop`, ...)
   are not all accepted by the current `AceImpactFx.NormalizeSurfaceKind`
   (`AceImpactFx.csx:264-284`): `"grass"` falls through to `"prop"`,
   `"cardboard"` to `"prop"`, `"concrete"`/`"plaster"` to `"world"`, while
   `"dirt"`/`"flesh"`/`"metal"`/`"wood"`/`"glass"`/`"plastic"`/`"fabric"`/
   `"ceramic"` map as expected. Wire the two together deliberately rather than
   passing the new strings into the old normalizer.

### 6.3 Host/client availability and replay sync

Current flow (verified in code):

- Visible flight: `AceGun.TryScheduleVisibleFlight` spawns `AceProjectileVisual`
  on the host (`AceGun.csx:996`); clients spawn it in `AceGunFx.SpawnClientProjectile`
  when `ShotCount` advances and `LastShotVisibleFlight` (`AceGunFx.csx:166-200`).
  Each peer's `AceProjectileVisual.AdvanceStep` runs its own trace and currently
  calls `AceImpactFxBridge.SpawnImpact(..., hit.HitPosition, hit.Normal,
  hit.GameObject, ClassifyHit(hit.GameObject), _caliberCm, speed, 0)`
  (`AceProjectileVisual.csx:399-417`). So the FIRST impact has full local trace
  data (`hit.Surface`, `hit.Shape`, `hit.GameObject`, components, normal,
  direction) on host AND clients; nothing needs syncing for it.
  Current worktree (15:45): `SurfaceKindForHit` was added to `AceShotFx.csx` but
  is not wired into `AceProjectileVisual` yet; callers still pass the old
  `ClassifyHit` int kind. The diag probe only called `SurfaceKindForHit` on the
  player trace (`classify=2 surface=flesh`), not on the wall/map traces.
- Later impacts: host's `ResolveFlight` traces each segment (`AceGun.csx:1092`),
  records `AceShotFxEvent` via `AddFx` (`AceGun.csx:1993-2007`), builds a replay
  by copying `Position`, `Normal`, `Kind`, `Flags`, `CaliberCm`, `TimeSeconds`
  (`AceShotFx.csx:88-104`), serializes in `AceShotReplayData.Serialize` (v1 header
  `v1|...`, event line `e|time|pos|normal|kind|flags|caliber`, lines 158-182) and
  syncs it as `LastImpactFxData` + `LastImpactFxSerial` (`AceGun.csx:1600-1601`).
  Clients parse it in `AceGunFx` (`AceGunFx.csx:142-148`) and `AceShotReplay`
  spawns later impacts with `SpawnImpact(..., ev.Position, ev.Normal, null,
  ev.Kind, ev.CaliberCm, 0f, ev.Flags)` (`AceShotReplay.csx:257`). Host's
  `HandleResolvedShotFx` skips first-impact FX for visible flight and only
  builds the replay (`AceGun.csx:1589-1604`); its `AddFx` `Kind` values are
  hardcoded per resolver branch (Player/World/Prop/Metal), NOT actual surface
  truth.
- Hitscan/synchronous fallback: `AceGun.TryFire` calls `ResolveFlight` directly
  (`AceGun.csx:859`) when visible flight is not scheduled; `HandleResolvedShotFx`
  with `visibleFlightArrival == false` spawns ALL events with `hitGo = null`
  (`AceGun.csx:1608-1611`) and writes no replay payload. Clients only spawn a
  visible projectile when `LastShotVisibleFlight` (`AceGunFx.csx:171`), so this
  path appears host-only for impact FX. Verify with a no-travel/hitscan ACE gun
  before relying on client decals there; it is a pre-existing gap, not introduced
  by decals.

What to add:

1. `AceShotFxEvent`: add `public int SurfaceKind;` (normalized family code, or a
   named enum; do not overload `Kind`). Set it in `AddFx` from the new classifier
   for real surface hits; for synthetic events (APHE fuse detonation, slug-expired,
   HE/HEAT carrier detonation when no trace hit) use the best fallback from the
   branch (`Metal`/`World`/`Prop`) or `other`; optionally add a second field only
   if you need direction for replayed blood.
2. `AceShotReplayData.Build`: copy `relEvent.SurfaceKind = ev.SurfaceKind`.
3. `Serialize`/`Parse`: append the family to the event line (`...|caliber|surface`)
   and bump the header from `v1` to `v2`, or keep `v1` and treat a missing field
   as `Kind`-mapped fallback. `Parse` currently requires `f.Length >= 11` and
   lines 200-213; update counts. Keep the existing `Key`/event caps.
4. `AceShotReplay`: pass `ev.SurfaceKind` to the FX helper; since replay has no
   `hitGo`, real decals must be cloned at the event position unparented (or, if
   parent/local hit object matters, run a guarded short local re-trace around
   `ev.Position` to recover `hitGo`; see below). For first impact, pass the full
   `hit` context.
5. Optional: also carry `Direction` (or derive from the previous key/event
   position) if replay should call `PlaceSplatter` for blood; for first impact,
   `AceProjectileVisual` has `segDir`/`_currentDir` and the trace direction.
   Decals themselves do not need direction (only normal + position).
6. Keep `Kind` for coarse rules and backward compatibility; `SurfaceKind` drives
   palette, real decal prefab choice, spark color/count, and audio if ever unified.

Replay hit-object options (trade-off):
- No parent (simplest): clone real decal at `ev.Position` unparented. Correct for
  world/map hits (most penetration/later events); a decal on a moving prop/player
  will stay at the old world spot. Acceptable for later impacts, which are
  usually world/armor; skip real decals for replay `flesh`/prop if it looks wrong.
- Local re-trace at event time: `Scene.Trace.Ray(ev.Position + ev.Normal * 2f,
  ev.Position - ev.Normal * 2f).UseHitPosition(true).Run()` (or a short segment
  around the normal), accept only if `Hit`, hit position is within a few units of
  `ev.Position`, and normal dot is close (for example > 0.7 or < -0.7 depending
  on sign convention); then use `tr.GameObject` as `hitGo` and optionally
  `tr.Surface` for parent/orientation. This can recover a moving prop/player on
  the client when geometry matches, but may miss or hit an occluder; treat as
  best-effort and verify live with a moving prop and a 2-peer test.
- Do not send a `GameObject`/network id in the replay payload; positions are
  already in world space and decals are local-only.

First-impact nuance: host and clients trace independently. If a prop/player moved
between host resolution and client visual arrival, the first-impact surface can
differ between peers. That is already true for the current mark classification and
is acceptable for local-only visuals; the replay family from the host is the
authoritative one for later events only.

## 7. Real-decal recommendation, risks, guarded call, and live probe

### 7.1 Recommendation

Do it in phases, guarded:

- Phase 1 (first impact): real decal for hits where `hitGo` and surface are known;
  choose the prefab from the normalized family (armor_steel/metal_painted ->
  `metal_bullet-decal`; concrete -> `default-bullet-decal`; wood -> `wood_bullet-decal`;
  grass/dirt -> `dirt-bullet-decal`; flesh -> `flesh_bullet-decal`; plastic ->
  `plastic_bullet-decal`; glass -> `glass_bullet-decal`; other -> default or
  skip). Clone the prefab and parent the clone under the ACE mark root (with world
  transform preserved) so ACE's 90 s `AceImpactMark` lifetime and 256-mark cap
  also remove the decal; the mark root is already parented to `hitGo` for non-world
  surfaces, so moving props/players work. Alternatively add `Decal` directly to
  the mark root for exact caliber sizing and no prefab/TE bookkeeping, but then
  replicate the prefab's definition list/Depth/coverage settings and manage
  `Transient`/`LifeTime` yourself.
  Live status: path clone, `LookAt(-normal)` orientation, all 16 clones live,
  and the `Width * Scale` bounds are proven (section "Live probe results").
  Parent-under-mark-root and moving-prop follow are NOT yet live-tested; the
  Lead's old-path self-hit/155mm runs showed a player mark parent became
  `testing_scene` after the player died, consistent with the parent object being
  destroyed and the child falling back to the scene root.
- Keep the procedural mark as fallback and as style overlay: the current scorch,
  hot rim (short-lived), hole, AP fin slivers, cracks and detonation style are
  still useful; real decals are a single fixed texture and do not express
  ricochet smears/AP-dart rings/detonation flash. Until a visual pass approves,
  spawn real decal + reduced procedural (or procedural only when clone
  fails/unknown family). For detonation/HE, add `scorch.prefab` scaled down
  (0.1-0.4) as the wide burn instead of a bullet hole, or keep procedural scorch.
- Splatter (flesh only): optional experimental call
  `hit.Surface.PlaceSplatter(hit.HitPosition, incomingDirection, hit.GameObject)`
  on player hits, with a per-hit cap and short lifetime (`decal.LifeTime` on the
  returned root's `Decal`); verify size/appearance first. Never call it for
  non-flesh hits expecting a decal (it returns null).
- Avoid `BaseCombatWeapon.ImpactPrefab` as the default path because it also spawns
  stock particle prefabs (and metal's particle light), duplicating ACE sparks and
  reviving the light-hitch risk; consider it only if ACE drops its own
  sparks/dust in favor of stock particles. If used, call the 5-arg overload with
  the incoming direction so flesh splatter has a direction; note it still skips
  the decal when `hitGo` is invalid (replay/`hitGo == null`).
- Prefer `surface.PrefabCollection.BulletImpactDecal` when the surface object is
  known (fallback `GetBaseSurface()?.PrefabCollection.BulletImpactDecal`, then
  `Surface.FindByName("default")?.PrefabCollection.BulletImpactDecal`), or the
  now-live-proven leading-slash `GameObject.Clone("/prefabs/surface/<family>-bullet-decal.prefab",
  config)`. Both should map to the same prefab; path clone is simplest for the
  fixed family map and for replay where no Surface object is in hand. Keep the
  clone call in a static helper (the Lead confirmed that context; the probe's
  instance helper also worked).
- Add diagnostics to `AceImpactFxResult` (already has `UsedRealDecal`,
  `DecalSource`, `DecalPath`, `VisualDiameterInches`, `Error`) and log
  `surfaceName`, `shapeSurface`, `family`, prefab, clone non-null, decal count,
  `WorldBounds.Size`, progress in the probe.

### 7.2 Risks and limits

| Risk | Detail / mitigation |
|---|---|
| Unknown/incorrect surface family | Wrong decal prefab (for example concrete on a painted metal prop). Live: static prop `AceDiagWall` reports default surface, map `Collision 0` also reports default, so the surface alone cannot tell them apart. Use component context + renderer presence + `Shape.SurfaceMaterial`/`ResourceName`; for `default` on non-map props prefer `other`/skip real decal; fall back to procedural. |
| Color/size mismatch with ACE style | Stock decal natural sizes are 4-10 units; ACE's 7.62 mm mark is 1.2 in. Accept engine natural look or pin one definition and set `Scale = diameter / def.Width`; screenshot at rifle and cannon calibers. |
| Duplicate/stacked visuals | Real decal + full procedural mark can look busy/double. Start with real decal + reduced scorch/rim, or gate styles. |
| Persistence | `TemporaryEffect` + `LifeTime = 0` + `WaitForChildEffects = true` means the decal persists until transient eviction (1000), parent destroy, or scene unload; `DestroyAfterSeconds = 1` is not a 1 s life. Exactly what the stock prefab intends. Set `decal.LifeTime` (for example 90 s) if finite life is required. Live: 16/16 clones survived 2.6 s (probe overrode TE to 120 s / WaitForChildEffects=false); the stock default-TE case is source-derived and still worth a direct check. |
| Cap and performance | `DecalGameSystem.MaxDecals = 1000` (`maxdecals`, protected/saved convar) evicts oldest transients; ACE's 256 mark cap does not automatically bound separately-spawned decals. Parenting the decal clone under the mark root ties it to ACE's 90 s/256 bound; still measure fire-rate stress and first-use prefab load hitch. |
| Transient eviction vs ACE mark | If a decal is evicted (`Decal` component destroyed) while the ACE mark root remains, TemporaryEffect cleans the decal root; the procedural mark persists. If the decal is a child of the mark root, the decal root disappears and the mark root/procedural stays. |
| Parent/destroy | Engine `AttachToHit` parents to `hitGo` or nearest `SkinnedModelRenderer` bone (when `CreateBoneObjects`); `BecomeOrphan = false` means the decal dies with the parent. If the decal is a child of the ACE mark root, it inherits the mark root's parent (currently hitGo root, not a bone). For replay/`hitGo == null`, the clone is unparented. Verify moving prop and player/ragdoll behavior live. |
| Host/client and dedicated | Everything is local-only: `NotSaved | NotNetworked`, no network object; each peer must call it. `ImpactPrefab`/`PlaceSplatter` no-op on dedicated servers; guard manual clones on `Application.IsDedicatedServer` (or rely on the visual-only caller). Do not expect server-authoritative decals. No scene-save pollution (`NotSaved`); check `git status`/scene after probes (and never save during play). |
| Replay without hit object | `ImpactPrefab` spawns only particles when `hitGo` is invalid (no decal). Manual clone at event position works but is unparented; moving prop/player later impacts can float. Use family + optional local re-trace, or restrict replay real decals to world/concrete etc. |
| Hitscan/synchronous fallback | Host-only FX today (`AceGun.csx:1608-1611`), no replay payload; clients may see none. Verify whether ACE Menu guns ever take that path; fix separately if needed. |
| Prefab load/caching | `GameObject.Clone(path)` uses cached `PrefabFile`; surface prefab property is already loaded. A null path clone is a caching issue, not necessarily a missing asset. First-use clone can hitch; warm up or limit. |
| Projection depth | `Depth` default 8 (4 wood/fabric); decals project through thin geometry up to ~8 units around the hit; thin walls/props can show bleed-through. Consider reducing `Depth` for thin props if observed (needs live probe). |
| Orientation | Live confirmed: only `Rotation.LookAt(-normal)` (local +X into surface) rendered; `LookAt(n)`, `LookAt(right,n)`, `LookAt(right,-n)` all had valid `WorldBounds` but were invisible. Always use `LookAt(-normal[, Vector3.Random])` and verify visually. |
| External clear/convar | `r_cleardecals` destroys all transient decals; `maxdecals` may be lowered by user/config. Treat decal presence as best-effort. |
| ResourceLibrary false negatives | `Get`/`GameResource.Load` only return cached objects; preload/clone prefab first or use `LoadAsync`; `TypeLibrary` is not an access check. |
| Player/ragdoll | Live: a player body ray reported the default surface; the projectile-style torso trace reported `flesh`. Classify `Player` by component for flesh; bone attach only if `CreateBoneObjects`; parent-to-hit-root is acceptable but the decal may slide with animation. The Lead's 155mm HE direct-self mark's parent became `testing_scene` after death. Verify on the actual player model and a ragdoll. |
| Static non-map props | Do not classify them as World (current `ClassifyHit` bug); live `AceDiagWall` (`ModelRenderer,BoxCollider,Collider`, no Rigidbody) reports default surface and old `ClassifyHit` would return World. World context should be map/terrain/MapCollider/world tag or the built-in `Collision N` shape with no renderer/Rigidbody; use renderer presence as a prop hint. |

### 7.3 Guarded experimental call sketch (for the integration owner; not applied)

```csharp
// Candidate shape only; naming/integration belongs in AceImpactFx*.csx.
static bool TrySpawnRealDecal( Scene scene, Transform hitWorld, GameObject hitGo,
                               Vector3 position, Vector3 normal, string family,
                               GameObject markRoot, AceImpactFxResult result )
{
    if ( Application.IsDedicatedServer || scene == null || !scene.IsValid ) return false;
    string prefabPath = DecalPrefabFor( family ); // concrete/metal/wood/dirt/flesh/plastic/glass/null
    if ( string.IsNullOrEmpty( prefabPath ) ) return false;

    try
    {
        // Preferred: clone the surface's own prefab reference when available;
        // fallback: static Clone(path, config). Both must be tested live.
        GameObject prefab = ResolveSurfaceDecalPrefab( hitGo ); // hitGo's surface property, or cached reference
        GameObject clone = prefab != null
            ? prefab.Clone( new CloneConfig { StartEnabled = true,
                 Transform = new Transform( position, Rotation.LookAt( -normal, Vector3.Random ) ) } )
            : GameObject.Clone( prefabPath, new CloneConfig { StartEnabled = true,
                 Transform = new Transform( position, Rotation.LookAt( -normal, Vector3.Random ) ) } );
        if ( clone == null || !clone.IsValid() ) return false;

        clone.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
        clone.NetworkMode = NetworkMode.Never;
        // Child of ACE mark root: root lifetime/cap then also bounds the decal.
        if ( markRoot != null && markRoot.IsValid() )
            clone.SetParent( markRoot, true );

        Decal decal = clone.GetComponentInChildren<Decal>( true );
        if ( decal == null ) { clone.Destroy(); return false; }
        // Optional: finite life aligned with AceImpactFx.DefaultMarkLifetimeSeconds.
        decal.LifeTime = AceImpactFx.DefaultMarkLifetimeSeconds;
        result.UsedRealDecal = true;
        result.DecalSource = "engine-prefab";
        result.DecalPath = prefabPath;
        return true;
    }
    catch ( Exception ex )
    {
        result.Error = "real decal: " + ex.Message;
        return false;
    }
}
```

Notes on the sketch: `ResolveSurfaceDecalPrefab` would need the `Surface` object
or family-to-prefab map (`Surface.FindByName` fallback); do not call it with a null
surface. If real decal and procedural scorch are both kept, the root's procedural
discs should be toned down so the decal reads as the hole; if real decal is spawned
without an ACE mark root (for example in replay), it has no ACE cap/lifetime, so
set `LifeTime` and track/destroy it or parent it to a mark root. For the `flesh`
blood experiment, call `hit.Surface.PlaceSplatter(hit.HitPosition, direction,
hit.HitObject)` separately and set `decal.LifeTime` on the returned object's
`Decal`; do not treat its return as the bullet-hole decal.

### 7.4 Live probe checklist

Live status: the 15:44 run of the (still untracked) `AceImpactDiagProbe.csx`
confirmed surface traces on map/terrain/player, the leading-slash clone path for
all 16 decals, the size formula, and `LookAt(-normal)` orientation; see "Live
probe results" and `docs/reports/logs/ace_impact_diag_probe.log`. The checklist
below is updated: `[DONE]` / `[PARTIAL]` / `[OPEN]` reflect what that run or the
Lead's direct checks covered. The probe overrides `TemporaryEffect` to
`DestroyAfterSeconds = 120; WaitForChildEffects = false`, so its 2.6 s survival
check does NOT prove the stock default TemporaryEffect behavior - test a
default clone separately.

Must verify live (in priority order):

1. `[PARTIAL]` Surface truth on Flatgrass and player:
   - DONE: map floor/roof `Collision 0` default/Generic; terrain `Terrain` grass
     (base dirt + audio Curtain); player body ray default vs pre-shot torso trace
     flesh; components for map/terrain/player/static prop wall.
   - OPEN: log `hit.Surface.ResourceName`, `ResourcePath`,
     `GetBaseSurface()?.ResourceName`, `hit.Shape?.SurfaceMaterial`,
     `hit.HasTag("world")`, `hit.GameObject.Tags` on each of those traces; check
     metal/wood props and a static non-map prop.
   - map floor/wall traces: `hit.Surface` non-null; log `ResourceName`,
     `ResourcePath`, `BaseSurface`, `GetBaseSurface()?.ResourceName`, `AudioSurface`,
     `Description`, `Tags`, `hit.Shape?.SurfaceMaterial`, `hit.HasTag("world")`,
     `hit.GameObject.Name`, `hit.GameObject.Tags`, components (`MapCollider`/
     `MapInstance`/`Terrain`/`ModelRenderer`); expected: concrete/brick raw name
     with resolved `default` (or some first fallback) and `default-bullet-decal`
     mapping; grass -> `grass`; metal -> `metal.sheet`/`metal`; wood -> `wood`.
   - player trace: `hit.Surface.ResourceName == "flesh"`, `hit.Shape.SurfaceMaterial
     == "flesh"` (or hitbox surface), `Player` in parent chain, `SkinnedModelRenderer`
     and `CreateBoneObjects` value.
   - prop traces: wood/glass/plastic/metal props and static non-map box; check
     `Shape.SurfaceMaterial` vs `Surface.ResourceName` and `ModelRenderer.Materials`
     (`Count`, names, `Tint`, `FirstTexture`, `AverageColor`, `GetPixels(mip)`).
2. `[PARTIAL]` Clone/prefab:
   - DONE: all 16 path clones from `/prefabs/surface/...` succeed
     (`GetComponentInChildren<Decal>(true)` non-null, bounds logged);
     `LookAt(-normal)` is the only visible orientation. Lead also confirmed
     static-helper path cloning.
   - OPEN: `hit.Surface.PrefabCollection.BulletImpactDecal` non-null/cloneable
     and whether it matches the path prefab; `Surface.FindByName("default")`
     prefab; `Decals[0].ResourcePath`; `scorch.prefab` scale test.
   - `GameObject.Clone("/prefabs/surface/{dirt,default,metal,wood,flesh}-bullet-decal.prefab",
     new CloneConfig{ Transform=..., StartEnabled=true })` returns non-null for all;
     `GetComponentInChildren<Decal>(true)` non-null; `Decals.Count > 0`; log
     `Decals[0].ResourcePath`; `WorldBounds.Size`.
   - `hit.Surface.PrefabCollection.BulletImpactDecal` non-null and cloneable;
     compare actual prefab path with the family table; test
     `Surface.FindByName("default").PrefabCollection.BulletImpactDecal`.
   - orientation: screenshot the 4 variants (`LookAt(n)`, `LookAt(-n)`,
     `LookAt(right,n)`, `LookAt(right,-n)`); expected only `LookAt(-n)`/engine
     orientation reads correctly; check whether `LookAt(n)` is mirrored/offset.
   - `scorch.prefab` clone, scale 0.1/0.25/0.5; screenshot; expected visible wide
     scorch, not a 128-unit decal.
3. `[PARTIAL]` TemporaryEffect/lifetime:
   - DONE: 16/16 clones alive at 2.6 s (with TE override to 120 s /
     WaitForChildEffects=false); `scene Decal` entries enabled/transient.
   - OPEN: default TE (no override) at 10 s; `decal.LifeTime = 3f`; parent destroy
     / moving prop; transient eviction > `maxdecals` and TE cleanup.
   - default clone (no overrides): alive after 2.6 s and 10 s; TE root not destroyed
     at 1 s; `Decal` still in `Scene.GetAllComponents<Decal>()`; `WorldBounds`.
   - clone with `decal.LifeTime = 3f`: alive at ~2 s, gone after ~3-4 s; root gone.
   - clone parented to a moving prop: `WorldBounds.Center`/transform follows;
     screenshot before/after; parent destroyed -> decal gone (`BecomeOrphan=false`).
   - transient eviction: spawn enough transient decals (or raise/lower `maxdecals`
     via available console path) to confirm oldest eviction and TE cleanup; verify
     no orphan roots left.
4. `[OPEN]` PlaceSplatter:
   - wall hit (metal/concrete/wood): returns null; no new Decal.
   - player hit with `hit.Surface` (flesh): call `PlaceSplatter(hit.HitPosition,
     travelDirection, hit.GameObject)`; log return GO/name/parent/decals/WorldBounds;
     screenshot; expected blood on wall/floor behind player, not on the body; if
     null, log whether anything is within 82 units and the trace; verify zero
     direction returns null.
   - direct `fleshSurface.PlaceSplatter` on a wall with/without a surface behind;
     confirm TraceBehind semantics.
5. `[OPEN]` `BaseCombatWeapon.ImpactPrefab`:
   - 4-arg and 5-arg with valid hitGo: no exception; decal count increases; log
     spawned children/components (stock `impact.sparks` light on metal); measure
     hitch.
   - with `hitGo = null`: confirm particles only, no decal prefab (this decides the
     replay path).
6. `[OPEN]` Direct Decal:
   - `go.AddComponent<Decal>()`; `decal.Decals = new List<DecalDefinition> {
     ResourceLibrary.Get<DecalDefinition>("decals/impact/metal/decal_impact_metal_01.decal") }`;
     verify non-null; set `Size`, `Scale`, `Depth`, `Transient`, `LifeTime`;
     `ColorTint = new Color(...)`; screenshot; test `ResourceLibrary.Get` before a
     prefab clone (null?) vs after (non-null) to confirm caching.
7. `[OPEN]` Replay/sync (2-peer if possible):
   - host + client first impact: each spawns its own mark/decal once (no
     duplicates); listen-server host sees one; dedicated (if feasible) none.
   - replay event with family: client decodes and spawns same family; no `hitGo`
     handling errors; check parentless decal on world hit; test moving prop and
     player later impact; check `LastImpactFxData` version/parse old-payload
     fallback.
   - hitscan/no-travel gun: observe whether clients get impacts; confirm current
     host-only gap.
8. `[OPEN]` Cap/perf/visual:
   - 20-50 rapid impacts: `Scene.GetAllComponents<Decal>()`, mark count, frame
     time/hitches, decal eviction; clear via mark cap/`r_cleardecals`; no scene
     save changes after play (`git status --short packages/ace/Assets/scenes/`).
   - final look pass: real decal + reduced procedural, HE/HEAT scorch, AP dart,
     ricochet, flesh, metal, wood, grass, concrete at 7.62 mm and cannon calibers;
     compare with the current screenshot `docs/reports/screenshots/fx_impact_and_shrapnel.png`.

## 8. Current-code touch points (15:57 snapshot; supersedes the 15:45 notes in 6.2b)

The Lead integrated the redesign while this file was being written. Current
functions/line numbers (re-check before editing; files are changing):

- `packages/ace/Assets/ace/core/visuals/AceShotFx.csx`
  - `AceShotFxEvent` 42-58: `Direction`, `Kind`, `Flags`, `CaliberCm`,
    `TimeSeconds`, `SurfaceKind` (string family), `RoundType`, host-only
    `HitObject` (not serialized).
  - `Build` copies Direction/SurfaceKind/RoundType to later events; `Serialize`
    178-196 keeps `v1` with an optional tail; `Parse` 198-245 accepts old
    payloads. `ClassifyHit` is still component-only (Rigidbody->World bug);
    `SurfaceKindForHit` 303/309 now reads `Shape.SurfaceMaterial` ->
    `ResourceName` -> base name -> audio and maps to surface families (the
    `StringToken` comment at 320-321 is still inaccurate but harmless).
  - `SpawnImpact` overloads 353/370: 11-arg overload takes `surfaceKind`,
    `roundType`, `direction`; `parentGo = kind == World ? null : hitGo`.
- `packages/ace/Assets/ace/core/visuals/AceProjectileVisual.csx`
  - local trace ~399; first-impact FX now only for clients (~414-430);
    `SurfaceKindForHit(hit, kind)`, `_roundType`, `segDir` passed; host resolver
    owns first impact.
- `packages/ace/Assets/ace/combat/AceGun.csx`
  - `_fxSurfaceKind` 269; trace ~1092 / `_fxSurfaceKind = SurfaceKindForHit(hit)`
    1170; `AddFx` calls 1119-1577 (resolver branches still record `Kind`, but
    `AddFx` now also records `_fxSurfaceKind`, `_fxRoundType`, `_fxDirection`,
    `_fxHitObject`); `HandleResolvedShotFx` 1607-1642 (host first event 1619,
    replay build 1626-1636, hitscan loop 1637-1642); `AddFx` 2020-2035.
- `packages/ace/Assets/ace/core/visuals/AceShotReplay.csx:257`: passes
  `ev.HitObject` (null in replay), `ev.SurfaceKind`, `ev.RoundType`,
  `ev.Direction`; parentless replay events.
- `packages/ace/Assets/ace/core/visuals/AceGunFx.csx:142-148,166-200`: client
  replay parse and visible-projectile spawn (unchanged role).
- `packages/ace/Assets/ace/core/visuals/AceImpactFx.csx`
  - header 1-25 (real decal + archetypes + self-hit blacklist); surface
    constants 238-250; `NormalizeSurfaceKind` 332; `DecalPrefabFor` 365;
    `DecalNaturalSizeInches` 387; `DecalPathFor` 409; `SpawnImpact` 450/456/462;
    `SpawnImpactResult` 468/479; `WantsDecal`/`TryAddDecal` call ~578-600 and
    `TryAddDecal` 699; `AceImpactMark` 1424; `AceImpactHotRim` 1465.
  - `TryAddDecal`: `GameObject.Clone(DecalPrefabFor(...), CloneConfig
    { StartEnabled=false, Transform = (position, LookAt(-normal)) })`; sets
    `Scale`, `LifeTime` 90, TE 98 / `WaitForChildEffects=false`; parents to mark
    root; world pos `position - normal*0.2`; `Enabled=true`; flags
    `NotSaved|NotNetworked`, `NetworkMode.Never`.
- `packages/ace/Assets/tests/AceImpactDiagProbe.csx` (433+ lines, untracked) and
  logs `ace_impact_diag_probe{,2,3}.log`: map/terrain/player traces, 16 clones,
  4 orientations, self-shot, wall tint tests. Still does not log
  `ResourceName`/`Shape.SurfaceMaterial`/tags, `PlaceSplatter`, `ImpactPrefab`,
  direct `Decal`, moving-prop parent, or a 2-peer replay.
- Report corrections still pending: `docs/reports/impact-fx.md:113-122,198-199,
  216-218`, `docs/reports/ballistics-fx.md:102,304-305`; the `ResourceLibrary`
  comment in `AceAudio.csx:119`; the `StringToken` comment in
  `AceShotFx.csx:320-321`; the stale first-impact comment above
  `HandleResolvedShotFx` (`AceGun.csx:1601-1606`).

## 9. Open items / needs live probe

Confirmed (do not re-open unless something changes):

- Flatgrass floor/roof -> `Collision 0` under `World`, default surface (Generic);
  terrain -> `Terrain` under `terrain`, grass surface (base dirt, audio Curtain);
  player torso/projectile trace -> flesh, player body ray -> default; static prop
  wall (`AceDiagWall`) -> default; components as listed in section 4.
- Path clone (`/prefabs/surface/...-bullet-decal.prefab`, leading slash) works in
  the diag probe and from a static helper; 16/16 decals spawned and stayed alive
  2.6 s (TE override caveat); bounds follow `Width * Scale` (dirt 24 at 3,
  concrete 15 at 2.5, metal 8 at 2, wood 12 at 2, flesh 9 or 4.5 at 1.5); only
  `Rotation.LookAt(-normal)` renders (A/C/D invisible in the screenshot).
- probe2 (15:52) actual 155mm HE visible-flight self-shot on the host:
  `outcome='hit-player'`, `fxEvents=1`, host resolver spawned `ACE Impact player`
  parented to `'Arthur'`; probe1/Lead old-path self-hit confirmed a red player
  mark (not the grey ring), parent became `testing_scene` after death. The
  current header says local/self hits are blacklisted; this was added after
  probe2, so the final self/other-player behavior still needs a fresh live check.

Still open:

- `hit.Surface.ResourceName` values (expected `"grass"` for terrain, `"default"` for
  map/concrete, `"metal"`/`"wood"`/etc. for matching props), `hit.Shape?.SurfaceMaterial`
  raw names (concrete/brick/metal.sheet?), `hit.HasTag("world")`, shape/GameObject
  tags; whether `hit.Shape` is non-null on map/terrain hits. Current
  `SurfaceKindForHit` reads these, but the 15:44-15:55 logs still only print
  BaseSurface/AudioSurface/Description, so the actual values are unconfirmed.
- Production real-decal path (`TryAddDecal` in the current worktree) is not yet
  observed live: probe3's wall tint tests logged `decal=False
  source='procedural'` (likely before wiring). Verify with a fresh probe and
  screenshot; compare `Decal.WorldBounds` with `result.VisualDiameterInches`
  because `DecalNaturalSizeInches` disagrees with flesh (2 vs random 2/3/6),
  cardboard (4 vs plaster 6) and fabric (4 vs 2.5) definition widths.
- `Surface.PrefabCollection.BulletImpactDecal` non-null/cloneable and identity vs
  the path prefab; `Surface.FindByName("default")`; direct `Decal` +
  `ResourceLibrary.Get<DecalDefinition>` (before/after prefab load); pinning a
  single definition and exact caliber `Scale`; `ColorTint` assignment; `scorch.prefab`.
- Default TemporaryEffect (no probe override) on a cloned decal prefab: persists
  past 1 s and 10 s; `decal.LifeTime` override; moving-prop parent follow; parent
  destroy; transient eviction at `maxdecals` (1000) and TE cleanup; `r_cleardecals`.
- `PlaceSplatter` (not used by the current integration) and
  `BaseCombatWeapon.ImpactPrefab` (not used either; current code clones the decal
  prefab directly) remain optional follow-ups: player-hit blood size/placement
  48-67 units; `ImpactPrefab` particle-light hitch / particles-only on null hitGo.
- Replay/host-client duplication and family propagation; parentless decal on
  replay world hits; moving prop/player later impact; hitscan/no-travel path
  client FX; 2-peer and dedicated (if feasible).
- Color sampling on real props: `ModelRenderer.Materials.Count`/names for
  Flatgrass/ACE props, `Tint` values, `FirstTexture`, `AverageColor` availability,
  `GetPixels(mip)` cost; whether material names are useful for family fallback.
- Current helper caveats: `StringToken` comment; unknown/default prop -> metal;
  no armor_steel vs metal_painted split (early `kind == Metal`); static non-map
  prop with `ModelRenderer` should not become "concrete" via old `ClassifyHit`'s
  World test.
- Screenshot/look approval for real decal + procedural mix, scorch scale, flesh
  blood splatter, sizes at rifle/cannon calibers, and armor vs painted metal
  differentiation; rapid-fire cap/perf and first-use clone hitch; scene-save check
  after play.
- Custom/mounted surfaces: `BaseSurface` may be a mount path; `ResourceName` may
  need path normalization; `hit.Surface` null on non-physics/mesh traces.

## 10. Evidence index (key lines)

Engine XML (`<engine>/bin/managed/`):
- `Sandbox.Engine.xml`: `T:Sandbox.Surface` 22633; `Surface.All` 22638;
  `Surface.BaseSurface` 22645; `Surface.AudioSurface` 22650; `Surface.Description`
  22655; `Surface.GetBaseSurface` 22696; `Surface.FindByName` 22719;
  `ImpactEffectData.BulletDecal` 22744; `Surface.ImpactEffects` 22769;
  `SurfacePrefabCollection.BulletImpactDecal` 22834; `Surface.PrefabCollection`
  22844; `T:Sandbox.Surface.SplatterData` 22909; `SplatterData.Decals` 22914;
  `.Distance` 22919; `.Scale` 22924; `.FadeIn` 22929; `.CoverageRange` 22934;
  `Surface.Splatter` 22939; `Surface.PlaceSplatter` 22944; `Surface.Tags` 22970;
  `Surface.HasTag` 22975; `BaseCombatWeapon.ImpactEffect(SceneTraceResult)` 31393;
  `BaseCombatWeapon.ImpactPrefab` 31411, 31417; `MapInstance.MapName` 34183;
  `T:Sandbox.Decal` 37646; `Decal.LifeTime` 37652; `Decal.Transient` 37662;
  `Decal.Size` 37672; `Decal.Scale` 37677; `Decal.Rotation` 37682; `Decal.Depth`
  37687; `Decal.ColorTint` 37697; `Decal.ColorMix` 37702; `Decal.CoverageAmount`
  37714; `Decal.CoverageRange` 37720; `Decal.CoverageFadeIn` 37725;
  `Decal.WorldBounds` 37742; `ModelRenderer.Materials` 38113;
  `GameObject.Clone(string, CloneConfig?)` 41875; `T:Sandbox.CloneConfig` 42926;
  `F:Sandbox.GameObjectFlags.NotSaved` 42936; `F:...NotNetworked` 42971;
  `F:Sandbox.SceneTraceResult.Shape` 48776; `F:...Surface` 48781;
  `P:Sandbox.PhysicsShape.SurfaceMaterial` 62726; `TemporaryEffect` (global
  namespace) 82583, fields 82591/82596/82601.
- `Sandbox.Graphics.xml`: `Material.Name` 1410; `Material.FirstTexture` 1545;
  `Material.GetTexture` 1564; `Material.GetVector4` 1569; `Material.GetColor` 1602;
  `Resource.ResourcePath` 1863; `Resource.ResourceName` 1868; `Texture.Width`
  2578; `Texture.Height` 2583; `Texture.AverageColor` 2718; `Texture.GetPixels`
  2778; `Texture.GetBitmap` 2783.

Engine source (`sbox-public:engine/...`, tree 15c3d86):
- `Sandbox.Engine/Resources/Surface.Splatter.cs`: SplatterData 8-40; `Splatter` 45;
  `PlaceSplatter` 56-63; `HasSplatter` 65; `GetSplatter` 70; internal
  `PlaceSplatter` 72-113; `TraceBehind` 117-138.
- `Sandbox.Engine/Resources/Surface.cs`: `All` internal 20; `BaseSurface` 37;
  `AudioSurface` 42; `Description` 47; `GetBaseSurface` 95-101; `FindByIndex`
  180-190; `FindByName` 209-214.
- `Sandbox.Engine/Resources/Surface.Splatter.cs`, `Surface.Prefabs.cs`,
  `Surface.Tags.cs`, `Surface.Obsoletes.cs`: as listed above.
- `Sandbox.Engine/Resources/DecalDefinition.cs`: Width 92, Height 97.
- `Sandbox.Engine/Scene/Components/Render/Decal.cs`: `Decals` 19; LifeTime 40;
  Transient 57; Size 63; Scale 69; Rotation 75; Depth 81; ColorTint 93; ColorMix
  100; AttenuationAngle 107; CoverageAmount 114; CoverageRange 120; CoverageFadeIn
  127; OnEnabled/AddTransient 182-189; `_isActive = false` 280; GetDecalVolume
  287-300; WorldBounds 303; UpdateToDelta 307-325 (WithScale 318).
- `Sandbox.Engine/Scene/GameObjectSystems/DecalGameSystem.cs`: `MaxDecals = 1000`
  6; AddTransient 31-48; ClearDecals 21-29.
- `Sandbox.Engine/Scene/Components/Effects/TemporaryEffect.cs`: fields 19/24/30;
  OnUpdate 49; HasActiveEffects 55-81; OnParentDestroy 83-99.
- `Sandbox.Engine/Scene/GameObject/GameObject.Clone.cs`: instance Clone 19;
  Clone(string) 277-281; Clone(PrefabFile) 292-297; CloneConfig 345-361.
- `Sandbox.Engine/Scene/Components/Game/Weapon/BaseCombatWeapon.Effects.cs`:
  ShotEffect 41; ImpactEffect 164/173/178; internal ImpactEffect 186-200;
  ImpactPrefab 207/218; SpawnImpactPrefab 240-263; AttachToHit 265-285.
- `Sandbox.Engine/Resources/ResourceLibrary.cs`: class 957; Get 972; TryGet 986;
  LoadAsync 1005.
- `Sandbox.Engine/Resources/GameResource.cs`: Load 249-260.
- `Sandbox.Graphics/Resources/Resource.cs`: ResourcePath 34; ResourceName 40;
  FixPath 73-83.
- `Sandbox.Graphics/Resources/Material.cs`: Name 31; `Material.Parameters.cs`:
  FirstTexture 56; GetTexture 99; GetVector4 135; GetColor 239.
- `Sandbox.Graphics/Textures/Texture.Description.cs`: AverageColor 80;
  `Texture.Read.cs`: GetPixels 15; `Texture.cs`: Width 240, Height 245.
- `Sandbox.Engine/Scene/Components/Render/ModelRenderer.cs`: Model 18, Tint 45;
  `ModelRenderer.Materials.cs`: MaterialOverride 16, Materials 122; `MaterialAccessor.cs`:
  Count 64, GetOriginal 72, GetOverride 82.
- `Sandbox.Engine/Scene/Components/Render/SkinnedModelRenderer.cs`:
  CreateBoneObjects 17; `SkinnedModelRenderer.Bones.cs`: GetBoneObject 14,
  GetClosestBone 217.
- `Sandbox.Engine/Scene/Scene/Scene.Trace.cs`: defaults 185-190; RunTrace 97-109;
  `SceneTraceResult` 810; Surface 890; From 934-966 (Surface 952, mesh Surface 993);
  UseRenderMeshes 530-547; UsePhysicsWorld 565-571.
- `Sandbox.Engine/Systems/Physics/PhysicsTraceResult.cs`: Surface 53; From 117.
- `Sandbox.Engine/Systems/Physics/PhysicsShape.cs`: Tags 99; SurfaceMaterial 104-107;
  Surface 110-114; `3d/PhysicsShape3d.cs`: SurfaceMaterial 277-288; Surface 300-315;
  SetSurfaces 334-343.
- `Sandbox.Engine/Scene/Components/Map/MapInstance.cs`: MapName 23; World Physics
  345-352; CreateBrush tint 549. `MapInstance.Collision.cs`: UpdateTags 37-60;
  UseShapeSurface 128; SetCollisionAttributes 140-198. `MapCollider.cs`: class
  10-12. `Terrain.cs`: class 10; `Resources/Terrain/TerrainMaterial.cs`: Surface
  62.
- `Sandbox.System/Math/Rotation.cs`: LookAt(forward, up) 219; LookAt(forward) 278.
- `Sandbox.Engine/Scene/Components/Particles/ParticleFloat.cs`: implicit 97;
  `ParticleGradient.cs`: implicit 35.

ACE code:
- Historical 15:45 refs (used by 6.2b and the original research): the 15:45
  `SurfaceKindForHit` draft was at `AceShotFx.csx:277-310`, `SpawnImpact` at
  320-329; callers still passed the old `int kind`.
- Current 15:57 refs (integrated redesign; see "Post-research integration
  update" and section 8): `AceShotFx.csx` event 42-58, `Serialize` 178-196,
  `Parse` 198-245, `ClassifyHit`/`SurfaceKind` 250-290, `SurfaceKindForHit`
  303/309, `SpawnImpact` 353/370; `AceImpactFx.csx` constants 238-250,
  `NormalizeSurfaceKind` 332, `DecalPrefabFor` 365, `DecalNaturalSizeInches` 387,
  `DecalPathFor` 409, `SpawnImpact` 450/456/462, `SpawnImpactResult` 468/479,
  `TryAddDecal` 699, `AceImpactMark` 1424, `AceImpactHotRim` 1465;
  `AceProjectileVisual.csx` clients-only first impact ~414-430; `AceGun.csx`
  `_fxSurfaceKind` 269, trace 1092/1170, `HandleResolvedShotFx` 1607-1642,
  `AddFx` 2020-2035; `AceShotReplay.csx:257`; `AceGunFx.csx:142-148,166-200`.
- Reports: `docs/reports/impact-fx.md:113-122,135,198-218`;
  `docs/reports/ballistics-fx.md:102,304-318`; `docs/reports/logs/ace_impact_fx_probe.log:24`.

Live probe evidence (2026-12-18 15:44, `AceImpactDiagProbe` probe1; probe2 15:52
and probe3 15:55 repeated the same surface/clone results):
- `docs/reports/logs/ace_impact_diag_probe.log` (128 lines, `RESULT OK (exit 0)`):
  map/terrain traces 69-74; player-ray and pre-shot trace 75-77; static wall trace
  78-79; decal clones + bounds 80-95; `decals alive after 2.6s: 16/16` 96;
  `scene Decal` entries 97-112; mark display/READY 113-128.
- `docs/reports/logs/ace_impact_diag_probe2.log` (173 lines, 15:52):
  same surface/clone results; host 155mm HE visible-flight self-shot 76-92
  (`outcome='hit-player'`, `fxEvents=1`, `ACE Impact player` parent `'Arthur'`);
  `ace_impact_diag_probe3.log` (134 lines, 15:55): same surface/clone results
  plus wall tint tests 111-114 (`flesh/wood/grass/concrete`, all
  `decal=False source='procedural'` at that time).
- `docs/reports/screenshots/impact_diag.png` (1600x900): only the
  `Rotation.LookAt(-normal)` decals are visible on the wall; the A/C/D variants
  are not visible even though they have `WorldBounds`; `impact_diag2.png` /
  `impact_diag3.png` are the follow-up runs.
- `packages/ace/Assets/tests/AceImpactDiagProbe.csx` (433 lines, untracked):
  map/terrain/player traces and `pre-shot player trace` (~105-121), self-shot
  155mm visible-flight check (~128-187), 16 decal clones + 4 orientations
  (~190-268), TE override `DestroyAfterSeconds = 120f; WaitForChildEffects =
  false` at 338-339, `RotFor` 356-362.
- Worktree at 15:45 had only `AceShotFx.csx` modified (`SurfaceKindForHit` draft
  277-310); by 15:57 six files were modified with the integrated redesign (see
  "Post-research integration update" and section 8).
- Installed-DLL metadata checks with `dnfile` (independent of XML/source):
  `Sandbox.Surface.get_BaseSurface` signature bytes `20 00 0e` = instance, 0
  params, return `ELEMENT_TYPE_STRING`; `get_AudioSurface` returns
  `Sandbox.AudioSurface`; `get_All` is internal static; `PlaceSplatter` is public;
  `BaseCombatWeapon.ImpactPrefab` is public static (both overloads);
  `BaseCombatWeapon.ImpactEffect(SceneTraceResult)` is public static;
  `Decal.Decals` has public get/set and its type is a generic instantiation;
  `ResourceLibrary` is public static; `Sandbox.Resource.get_ResourceName` is
  public in `Sandbox.Graphics.dll`.

Assets:
- `core/decals/impact/{ceramic,concrete,dirt,fabric,flesh,glass,metal,plaster,plastic,wood}/`.
- `core/decals/blood/blood_splatter_01..04.decal`;
  `core/decals/scorchmarks/decal_scorchmark_01.decal` (Width 128), `_02` (64).
- `core/prefabs/surface/*-bullet-decal.prefab`, `*-bullet.prefab`;
  `core/prefabs/engine/scorch.prefab`.
- `core/surfaces/{default,grass,dirt,metal,metal.sheet,wood,wood.sheet,flesh,plastic,
  plastic.sheet,rubber,glass,ceramic,fabric,cardboard,water,slippy_wheels}.surface`.
- Flatgrass: `materials/**/*.vmat_c` (PhysicsSurfaceProperties), `maps/flatgrass.vpk`
  (world node names), `metadata.json` (`facepunch.flatgrass`).

External script-usage evidence (same install, non-ACE):
- `3855854397/pac/src/parts/pacevents2.csx:100` `ResourceLibrary.GetAll<...>()`;
  `:509` `res.Surface.ResourceName`.
- `3855778202/weapons/dnf/dnfweapon.csx:895` `BaseCombatWeapon.ImpactPrefab(...)`.
- `3842105935/scripts/attack_helicopter.csx:1171` `BaseCombatWeapon.ImpactEffect(tr)`.
- `3851749755/scripts/gore/game/film/gorebloodfilms.csx:317-327` runtime
  `new DecalDefinition()`, `AddComponent<Decal>()`, `decal.Decals = ...`.
- `3851749755/scripts/gore/game/goresurface.csx:64-86` prefab clone + decal on
  traced surface, `Rotation.LookAt(-surface.Normal)`, parent to hit object.
- `3851749755/scripts/gore/game/gorechunks.csx:70,333,461` `shape.SurfaceMaterial
  = "flesh"`, `.WithSurface("flesh")`.
- `3854794621/voxel_everything/voxelrasterizer.csx:430,558-608,1491` material
  texture reads (`GetTexture("g_tColor") ?? ... ?? FirstTexture`, mip pixel
  averaging), `shape.SurfaceMaterial` / `shape.Surface?.ResourceName`.
- `3854806914/scripts/tacbase/shell/tacbaseweaponvfxruntime.csx:318-323` prefab
  clone for bullet impact (prefab field).
- `3851749755/scripts/gore/game/colour/gorebloodcolours.csx:59` comment referencing
  `BaseCombatWeapon.ImpactPrefab` as the engine impact path.
