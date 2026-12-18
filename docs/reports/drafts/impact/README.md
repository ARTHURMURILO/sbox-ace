# ACE impact FX - design drafts, recipe and implementation roadmap

Date: 2026-12-18. Status: **draft review** (offline previews; not in-engine captures).
Owner: visual draft artist (subagent). Runtime implementation is owned by the Lead in
`packages/ace/Assets/ace/core/visuals/AceImpactFx.csx`; these drafts are the look target
and the recipe source for that work.

## 0. Direct answers first

- **Is this procedural or hand-painted?** Fully procedural. The four contact sheets are
  rendered by `tools/impact-drafts/render_drafts.py` from seeded numpy/Pillow code plus
  `style_data.json` (colors, sizes, labels). No impact mark is hand-painted, and no image
  editor was used to touch any output. The only imported bitmap inputs are the game's own
  engine impact decal PNGs (dirt, concrete, metal, wood color + height maps), used as base
  textures inside the procedurally generated marks. See section 5.
- **Are the backing grass / concrete / metal plates shipped?** No. The grass patch, dirt
  patch, concrete slab, olive steel plate, armor plate and wood planks are **test
  scaffolding only** - a controlled surface bed to show the mark in situ and to prove that
  the mark adapts to the material. They are not part of the mark, are not referenced by the
  runtime, and never ship. The shipped thing is the mark layer on real game surfaces:
  engine impact decal prefab as the base footprint plus the procedural overlays and
  palette rules in section 7. This is also stated on the sheets themselves (notes card on
  `draft_he_grass_options.png`, footer on `draft_props_vs_world.png`).
- **What is the "ready thing" for the implementer?** `IMPLEMENTATION_ROADMAP.md` next to
  this file is the handoff: data model, decal sizing table, overlay recipe per archetype,
  palette rules, runtime mapping, phases and acceptance checks. This README holds the design
  spec and the algorithm; the Lead already confirmed the engine side is being wired in
  `AceImpactFx.csx` using engine decal prefab clones as the base layer.

## 1. Deliverables

All in `docs/reports/drafts/impact/`:

| File | Size | What it shows |
|---|---|---|
| `draft_surface_matrix.png` | 3350 x 2470 | 6 surfaces x 7 archetypes at one fixed 40 in frame (10 in scale bar). Surfaces: Flatgrass grass/dirt blend, bare dirt, concrete/pavement, painted metal prop (olive drab), armor steel, wood. Archetypes: kinetic/AP, APFSDS dart, HE 155mm, HEAT, HESH, ricochet, shrapnel pock. |
| `draft_he_grass_options.png` | 2280 x 1765 | 155mm HE on Flatgrass: CURRENT (runtime today, grey discs + central hole) and options A-D (A recommended, large hero with callouts; B subtler scorch/ejecta star, no bowl; C wider churned-earth patch; D soil crater + dark central scorch, still no hole). Frame 52 in; 10 in scale bar. |
| `draft_armor_specials.png` | 3040 x 1052 | Armor steel and concrete rows x AP/APFSDS/HE/HEAT/HESH/ricochet columns at a fixed 22 in frame (5 in scale bar), so the tight kinetic vs cracked HESH vs tight HEAT vs blast scorch contrast reads. |
| `draft_props_vs_world.png` | 1316 x 2017 | Same archetype on a prop bed vs a world bed: kinetic (painted metal vs concrete), HEAT (armor vs concrete), HESH (painted metal vs concrete), HE 155mm (wood vs Flatgrass). |
| `README.md` | - | This spec: archetype table, palette table, algorithm, recommendation, feasibility, open questions. |
| `IMPLEMENTATION_ROADMAP.md` | - | Implementer handoff: mapping tables, decal sizes, overlay recipes, phase plan, acceptance checklist. |
| `impact_recipe.json` | - | Machine-readable handoff exported by `tools/impact-drafts/export_recipe.py`: archetypes/parts/sizes, surfaces + base decal prefabs + natural/canvas sizes + palettes, pock layout, runtime budgets, open questions. |

Renderer sources (outside docs, under `tools/impact-drafts/`):

| File | Role |
|---|---|
| `render_drafts.py` | One-command entry point; sheet layout, typography, callouts, parallel tile rendering. |
| `style_data.json` | Editable style data: sizes, palettes, copy/labels, frame sizes, seed. Tune here first. |
| `fx_common.py` | Shared engine: noise, blur, color maps, engine decal loader/placer, crack rasterizer, scatter helpers, lighting/grade. |
| `fx_surfaces.py` | Procedural test-bed surface builders (grass, dirt, concrete, painted metal, armor steel, wood). Preview scaffolding only. |
| `fx_impacts.py` | Soft-surface impact recipes plus shared helpers (scorch, pocks, star mask, furrow field, grass rim painting). |
| `fx_impacts_hard.py` | Hard-surface impact recipes (concrete, painted metal, armor steel, wood). |
| `export_recipe.py` | Builds `docs/reports/drafts/impact/impact_recipe.json` (runtime handoff) from `style_data.json` + the mapping constants; no runtime code touched. |
| `decals/engine/` | Copies of the engine impact decal `*_color.png` + `*_height.png` used as base textures (preview only; see section 9). |

### Regenerate everything with one command

```sh
python3 tools/impact-drafts/render_drafts.py
```

- Deterministic: fixed seed in `style_data.json` (`meta.seed`), per-tile seed from
  `crc32(surface|archetype)`. Re-running produces the same pixels.
- Offline: no network, no installs, no game boot, no editor, no runtime scripts or scenes
  touched. Regenerating all four sheets takes about 65-70 s on this machine with 4 workers.
- Python: the system `python3` has Pillow but not numpy. The script detects a missing
  numpy and re-execs itself once with `/tmp/venv-assets/bin/python` when present (set
  `IMPACT_DRAFT_PYTHON` to override). You can also run
  `/tmp/venv-assets/bin/python tools/impact-drafts/render_drafts.py ...` directly. The
  re-exec compares absolute paths, not realpaths, because the venv python is a symlink
  chain back to `/usr/bin/python3`.
- Useful flags: `--only options|matrix|specials|props` (repeatable), `--workers N`,
  `--out-dir DIR`, `--help`.
- The renderer only writes PNGs (and `export_recipe.py` only writes `impact_recipe.json`)
  and never touches `packages/` or scenes. Nothing is committed by this work.
- To refresh the machine-readable handoff after tuning: `python3 tools/impact-drafts/export_recipe.py`.

## 2. The mark: archetypes, parts and size rules

Current runtime behavior being replaced: every mark is a flat grey set of flattened
sphere discs (scorch + darker overlap + a hot rim + a hole + radial slivers), with diameter
`clamp(caliber_cm * 1.0, 1.2, 22)` inches and a fixed per-surface-kind tint. That is why
155mm HE on Flatgrass reads as a grey ring with a hole, why a 120mm dart gets a 12 in grey
disc, and why nothing adapts to grass, paint, rust or wood.

Draft sizes are in inches and live in `style_data.json` -> `archetypes.*.sizes`. All
archetypes use the same skeleton: **base material decal footprint + procedural overlays**
(scorch, debris, cracks, spall, scrape, pocks), with the surface family choosing how each
part renders.

| Archetype | Hole? | Shape / parts | Size rule (draft) | Surface behavior |
|---|---|---|---|---|
| **Kinetic / AP** (30mm solid shot) | Yes, tight | Ragged dark pit ~2.2 in; bright bare-metal lip; small chipped/splintered ring; tight dust/soot halo; 3-4 short hairline cracks; a few chips/clods. No giant ring. | hole 2-3 in; halo <= 1.5x hole (4.6 in); old ring was 3 in. | Grass/dirt: small dark soil pock + light clods + 4.6 in soil/dust halo, a little torn turf. Concrete: chipped pale crater + dark core + radial hairline cracks + pale dust. Painted/armor: paint chip ring -> primer -> bare steel; dark hole + bright lip + soot; tiny coating flakes. Wood: pale splinter ring + charred hole + grain cracks + splinters. |
| **APFSDS dart** (120mm) | Yes, pin | Pin hole ~1.15 in; 4 short fin slivers in a cross; small flake patch; tight halo; soot; on concrete a 5-6 ray hairline crack star; on wood splinter rays along grain. | pin 1-1.3 in; fin slivers 2-3 in; halo 2.7 in; old ring was 12 in. | Metal: bright bare-steel fins around a pin hole, tiny spall flakes, short cracks. Concrete: dark pin + radial crack star + dust + tiny chips. Grass/dirt: tiny pinhole + soil fin grooves + dust. Wood: charred pin + splinter rays. |
| **HE 155mm** | **No** central hole | Grass/dirt (option A): shallow earth crater (bowl ~20.5 in, depth ~2.1 in), broken raised torn-turf rim (~26.5 in) with turf clods/sod and torn grass clumps, radial soil ejecta rays + light clods/spray out to ~40 in, flattened/pressed grass ring, damp char-flecked textured core (never a black puncture), scorch/char on the surrounding turf, 5 small shrapnel pocks. Concrete: 16-17 in spalled pale dish (engine concrete decal + fresh concrete + aggregate) with stepped edge, radial + partial concentric cracks, dark soot ring + soot rays, dusty scoured center (no hole), ejecta chips, pocks. Painted metal/armor: large soot patch, shallow dished dent (no puncture), ablated/flaked paint or coating -> primer/scale -> bare steel + heat tint, pitted dark scoured steel center, spall chips/flakes, paint/coating cracks, pocks. Wood: shallow splintered scoop, pale torn fibres, charred fibrous center, grain cracks + splinters, heavy scorch, splinter chips, pocks. | bowl 20.5 in; rim 26.5 in; ejecta reach ~40 in (roughly 2-3 ft blast site); old runtime: 15.5 in flat grey disc + central hole. | Grass/soil: real 3D-ish displaced earth here (bowl + rim + clods); everywhere else the "blast" is scorch + shallow spall/dent + ablation + debris. No clean hole in any surface. |
| **HEAT** | Yes, tight jet hole | Clean jet hole ~1.5 in with bright lip + thermal tint; localized star-shaped spall (~7.6 in across, irregular petals); 6 radial cracks; local soot ~11 in; bright droplets/chips. No crater. | jet ~1.5 in; spall star 7-10 in across; local soot ~11 in; no crater. | Metal: bright lip, jet hole, heat-tinted spall star -> bare steel, coating/paint flakes, cracks, spatter. Concrete: dark jet hole + pale chipped spall star + aggregate, radial cracks, dust. Grass/dirt: small shallow dish + 1.5 in charred jet hole + soil blast star to ~6.7 in + scorch; much smaller than HE. Wood: charred jet hole + splinter star + grain cracks. |
| **HESH** | **No** clean hole | Broad shallow scab/dish ~18 in (0.5-1.2 in deep depending on surface); radial cracks 10-12 + 2-3 partial concentric arcs; spall ring of chips/flakes/turf chunks at ~20-22 in; central rough spall plate (raw steel on metal; cracked dry soil/turf scab on grass/dirt; pale fresh concrete + aggregate on concrete; pale torn fibres + charred crush on wood); paint/coating flaking on metal; soot ring; no puncture. | scab 18 in; spall ring 22 in; cracks to ~11 in; no clean hole. | Armor: cracked/scabbed paint-scale + bright raw-steel central spall + coating flakes + spall ring. Painted metal: flaked paint + primer + bare steel + raw steel center + cracks. Concrete: cracked spalled dish with aggregate + chips. Grass/dirt: cracked turf/soil scab plate, lighter dry center, clods + sod ring. Wood: splintered scab dish, pale fibres, charred crush, grain cracks. |
| **Ricochet** | No | Elongated scrape/smear ~11 x 3.2 in at -20 deg, banana centerline, tapering tail, shallow groove + small raised edge; exposed material along the path; soot/smear; chips/clods at the edges. | 8-14 in scrape, ~3 in wide, no hole; old runtime was a 1.6x by 0.45x grey smear. | Painted metal: chipped paint edges -> primer -> bare steel smear + bright streak + heat tint + soot. Armor: raw steel gouge + bright streak + coating flakes + soot. Concrete: pale gouge + darker deepest line + dust + chips + short cracks. Grass/dirt: exposed soil furrow + torn/flattened grass edges + clods. Wood: pale torn-fibre furrow + char + splinters + grain cracks. |
| **Shrapnel pock** | Tiny pin-prick core only | Cluster of 5-7 small pocks (0.8-1.8 in) scattered within ~9.5 in: each is a small surface-colored chip/dimple with a tiny dark damp/char center and a few clods/splinters; no central mark and no big ring. | pocks 0.8-1.8 in; cluster of 6; no central mark. | Grass/dirt: small soil pock + clods + torn grass tufts. Concrete: pale chipped spot + dark core + dust. Painted/armor: chipped paint + bare steel dimple + tiny dark pit + soot. Wood: pale splinter dimple + dark pit + short splinters. |

Old ring reminder: `diameter_in = clamp(caliber_cm * 1.0, 1.2, 22)`. Examples: 30mm AP -> 3 in
ring; 120mm dart -> 12 in ring; 155mm HE -> 15.5 in ring. New marks are sized by damage
footprint (hole / jet / scab / scrape / blast), with the halo kept tight on kinetic rounds.

## 3. HE on Flatgrass: recommended direction

`draft_he_grass_options.png` compares CURRENT with A-D at one frame and scale.

- **CURRENT** (in-game today): 19.4 in flat light-grey scorch discs + darker overlap +
  ~4.4 in dark central hole (as seen in the user's screenshots) + radial crack slivers.
  No soil, no rim, no ejecta, no surface adaptation. Reads as a sticker on the grass.
- **Option A (recommended)**: earthy shallow crater, no hole. Torn turf rim, radial soil
  ejecta + clods, damp char-flecked core, flattened grass ring, a few shrapnel pocks.
  The crater floor uses the real engine dirt decal (blown up ~3x) for gravel/clod texture;
  the rim breaks into exposed soil, sod chunks and torn grass clumps; ejecta rays land as
  fresh light soil over the scorched ring; the pocks are small soil pocks, not black holes.
  This is the strongest read: it looks like displaced earth rather than a painted ring and
  keeps the "no penetration hole" rule obvious.
- **B**: subtler scorch/ejecta star, no raked crater. Blistered charred soil patch at the
  center, radial soil rays and clods, flattened grass, no rim. Cheapest to implement
  (no crater geometry needed) and a good fallback if deformation is not feasible; slightly
  more "sunburst" than A.
- **C**: wider churned-earth blast patch. Broader, shallower dish, a wide flattened grass
  ring, more ejecta and clods, no hole. Best for "big blast in turf", but covers more
  ground and competes with other nearby marks.
- **D**: soil crater with a small dark central scorch. Same earthy bowl and torn rim as A,
  but the damp core is a distinct soft charred patch - still no hole. Good if the game's
  HE needs a hotter/more scorched read; D's core is easier to misread as a hole than A's.

Recommendation: **ship A as the default HE-on-soft-ground look; keep B as the low-cost
fallback; C and D are tuning variants** (the recipe is the same code path with size/core
parameters).

## 4. Surfaces and palettes

Colors live in `style_data.json` -> `surfaces.*.palette`. The mark never uses a hardcoded
grey: base decal + overlays read these palettes, and exposed material always comes from the
surface under the hit. The preview test-bed looks are built from these palettes; runtime
uses the same palettes (optionally tinted by a sampled material color, see section 7.5).

| Family | Base material | Exposed / fresh material | Scorch / char / soot | Special accents & response |
|---|---|---|---|---|
| **Flatgrass** (world, terrain) | Grass greens `#4a5e27`..`#9aa74e` over earth `#3f3222`..`#927a50`; dry thatch `#6f5c3a`..`#b89e60`; trampled `#4d5c2b`..`#746a3f` | Earth palette + engine dirt decal; damp core `#2e2418`; light dry rim soil + dust `#b9a57d` | Char `#191510`, warm char `#2a1d12`, ash `#b9ad98` | Torn turf rim/clumps, sod chunks, flattened grass ring, clods `#927a50`/`#9b7d52`, pebbles, soil spray, pocks. HE gets a real bowl; HESH a cracked turf/soil scab; kinetic a tiny soil pock. |
| **Bare dirt** (world, terrain) | Earth `#4a3724`..`#ac8a58`, soil `#43311f`..`#a58454`, pebbles `#918674`..`#b1a48d`, thatch, dust `#c2a878`, damp `#33271a` | Same soil palette + engine dirt decal; no turf fringe | Char `#1a1510`, warm `#2b1e13`, ash `#c4b69e` | Everything reads as soil: clod crater (HE), cracked dry crust scab (HESH), soil furrow (ricochet), small pocks with clods. |
| **Concrete / pavement** (world, map) | Warm grey `#6c675d`..`#aaa497`, stains `#5d584f`, aggregate specks `#5c574e`..`#a2947a`, pores, small pits, control joint | Fresh chipped concrete `#a59f91`..`#c4bdb0` + aggregate + engine concrete decal | Soot `#1f1d1a`, char `#1b1916`, crack `#302d29`, dust `#d8d1c2` | Pale chipped spall, aggregate specks, hairline radial + concentric cracks, dust halo, soot ring + soot rays. HE = scorch + spalled dish + cracks; HEAT = jet + spall star; HESH = cracked scab + spall ring; kinetic = small chip + crack star + dust. |
| **Painted metal prop** (olive drab steel) | Paint `#2d3721`..`#5d6a40`, highlight `#788254`, grime/soot patina, rolled streaks, scratches, worn rivets `#565a5c`/`#8a8e90`, rust blooms `#643b22`..`#935a33` | Primer `#7c6a48`; bare steel `#434648`..`#8a8e90`; heat tint `#7a5c3c`..`#a17d4c`; bright lip `#c6c9c8`; engine metal decal as soot | Soot `#1a1816`, char `#141210` | Chipped paint -> primer -> bare steel; rust at edges/chips; soot; rivets; thin paint cracks. HE = ablated paint + dished steel; HESH = flaked paint scab + cracked plates; kinetic = tight chip ring. |
| **Armor steel** (dark RHA plate) | Gunmetal `#181a1d`..`#42484e`, brushed streaks, mill banding, oil/heat stains, scratches, small dings, corner bolts, sparse rust film | Bare steel `#4a4f53`..`#959a9f`; raw spall `#3a3e42`..`#888e93`; bright lip `#c9cdce`; heat tint `#8a6842`..`#ad8854`; engine metal decal as soot | Soot `#111110`, char `#0c0b0a` | Dark soot, bright bare-metal lips, torn raw steel spall, flaked scale/coating, heat tint, cracks. No paint layer. HE = blast scorch + dished dent + ablated scale; HEAT = jet + spall star; HESH = broad spalled cracked scab; kinetic = tight punched hole. |
| **Wood** (crate planks) | Planks `#3c2818`..`#88603b`, grain dark `#2e1e12` / light `#9a7850`, knots, seams, nails `#4c4a46`/`#8a867d`, splits | Pale torn fibre `#917044`..`#cdae79`, splinter `#d8bd8f`; engine wood decal as splinter patch | Char `#16100c`, warm `#332318`, soot `#1e1611`, ash `#a99b84`, dust `#bfa572` | Pale splinter rings/furrows, charred fibrous centers, grain cracks + splits, splinters, char flecks, ash; HE/HESH never show a clean round hole. |

## 5. What is procedural vs imported

Procedural (all generated by the scripts):

- The six preview surface beds: terrain mottling, grass blade/straw/pebble painting, soil
  clods, concrete mottling/aggregate/pores/joint, painted steel paint/grime/chips/rivets,
  armor brushing/scale/bolts/scratches, wood planks/grain/knots/seams/nails/splits.
- All impact geometry and parts: crater bowls, raised/broken rims, radial ejecta rays,
  clods and sod, flattened/torn turf strokes, scorch/char/soot masks and flecks, ash,
  radial/concentric crack networks, spall stars, paint/coating flakes, dished dents, jet
  holes, bright bare-metal lips, fin slivers, heat tint rings, furrows and smears, shrapnel
  pocks, splinter chips, charred fibre centers.
- Lighting, cast shadows (light-marched height field), contact AO, specular, light pool,
  vignette, grain, grade, and the whole sheet layout/typography/callouts.

Imported bitmaps (preview-only, engine assets):

- `tools/impact-drafts/decals/engine/` holds copies of the game's engine impact decal
  `*_color.png` + `*_height.png` from
  `<sbox>/core/decals/impact/{dirt,concrete,metal,wood}/` (dirt 01/02, concrete 01-04,
  metal 01/02, wood 01-04; 24 files). They are used as **base texture layers**: dirt as
  soil/gravel/clod floor, concrete as chipped pale concrete, wood as pale splinter patch,
  metal (greyscale) as a soot/scorch layer.
- Natural engine decal world sizes (confirmed live by the Lead): **dirt 8 in, concrete /
  default bullet decal 6 in, metal 4 in, wood 6 in, flesh 2 in**. Preview decal "canvas
  sizes" in the tables below are chosen relative to those; the decal opaque region is
  smaller than the canvas, so scale factors are a starting point to tune visually.
- Engine base-decal prefab mapping confirmed live by the Lead: grass/dirt -> dirt decal;
  concrete -> default bullet decal; metal -> `metal_bullet_decal`; wood ->
  `wood_bullet_decal`; flesh -> `flesh_bullet_decal`. Correct orientation from script:
  local +X into the surface, `Rotation.LookAt(-normal)`. Prefabs clone and render in-game.
- The copied decal PNGs are **not** added to `packages/` and are not part of the shipped
  addon; they exist only so the offline preview can use the same base textures. The runtime
  should use the engine decal prefabs directly (no new bitmap dependency).

## 6. Algorithm: how the offline preview is generated

Per tile (see `render_drafts.py` -> `render_tile`):

1. **Seed and frame**: display tile size, supersample (`ss`) and frame width in inches
   (matrix 40 in, specials 22 in, options 52 in, props 40 in). A deterministic seed comes
   from `meta.seed + crc32(surface|archetype)`; a tiny jitter offsets the mark center for
   an in-situ feel. `Ctx` builds world-inch coordinate grids (`X`, `Y`, `R`, `TH`),
   `px_per_in`, and cached low/mid/high noise fields.
2. **Test-bed surface** (`fx_surfaces.build_surface`): albedo (RGB), height field (world
   inches), specular map, shininess and aux material maps (earth/soil map, fresh concrete
   map, steel/primer/rust maps, bare/spall maps, fibre map, cover masks). This stage is
   preview scaffolding only; runtime skips it and uses real surfaces + decals.
3. **Archetype/surface dispatch** (`fx_impacts*`): merge archetype sizes with the HE grass
   option overrides (`he_options.*.sizes`/`mode`) and call e.g. `impact_grass(...,
   "he155", sizes, mode)`. Each recipe runs in a fixed order:
   - geometry (bowl/rim/dent/groove/furrow height changes, rim lumps, clod bumps);
   - base decal composite (`place_decal`/`apply_decal`: tinted to a palette target mean,
     masked by the exposed/affected region; height map added as relief);
   - exposed material + core treatment (damp/charred soil, warm fibrous wood, fresh
     concrete, raw steel, heat tint, etc.);
   - scorch/soot (`apply_scorch`: warped irregular mask, mottled, `hollow` keeps the raw
     crater floor or spalled center from turning into a black blob);
   - ejecta/scorch rays, clods/sod/pebbles/specks (windowed gaussian stamps);
   - cracks (`add_radial_cracks`: jagged radial paths + branches + optional arcs, rasterized
     and blended dark with a shallow emboss);
   - pocks (`_pock`/`pock_cluster`/`_he_pocks`);
   - grass-only PIL pass: flattened ring strokes, torn turf clumps, pock tufts, char/ash
     flecks (`paint_grass_details`), or furrow-edge grass (`paint_furrow_grass`).
4. **Lighting/grade** (`finish_tile`): normal from height (relief gain, slightly blurred),
   directional key light from upper-left + warm sun / cool sky ambient, marched cast
   shadows, cavity + broad AO, specular (metal/lips), light pool, vignette, saturation,
   contrast, film grain. Downsample to display size with Lanczos.
5. **Sheet compositing**: rounded tile masks, scale bar in the tile corner, header/badges,
   column/row labels, captions with old-ring notes, callouts, notes card, footer, palette
   chips. All text is ASCII; no em/en dashes.

The runtime does not need to reproduce the test-bed surface or the renderer's lighting.
The recipe for the mark itself is the list of parts, masks, sizes, colors and draw order in
steps 3; the sheets show what that recipe is supposed to look like on a material.

## 7. Implementation roadmap (in-engine)

Detailed handoff tables are in `IMPLEMENTATION_ROADMAP.md`. Summary:

### 7.1 Direction and what is already proven

- Lead has confirmed live that engine impact decal prefabs clone and render in-game:
  dirt, concrete/default, metal, wood and flesh; orientation is local +X into the surface,
  `Rotation.LookAt(-normal)`; dirt natural 8 in, concrete/default 6 in, metal 4 in, wood
  6 in, flesh 2 in; real decals look good and are the base layer.
- The current helper already proves the rest of the machinery needed: local-only marks
  (`NotSaved|NotNetworked`, `NetworkMode.Never`), per-hit parenting (props follow, world
  never parents), finite lifetime, live cap + oldest-first recycling, position-seeded
  determinism, flattened procedural primitives, and sparks.
- Draft target: `AceImpactFx` goes from "flat grey discs inferred from flags/speed" to:
  explicit round-kind archetype + surface family -> base engine decal prefab (footprint)
  + procedural overlay layers from the palette + material-aware colors.

### 7.2 Data -> archetype/surface selection

1. **Archetype key** (`kinetic`, `apfsds`, `he155`, `heat`, `hesh`, `ricochet`, `shrapnel`).
   Prefer an explicit round-kind from the caller over inference. Today `StyleFor` only
   sees flags/speed (`FlagDetonated` -> `detonation` for both HE and HEAT; `ap-dart` only
   by speed >= 40000 + penetrating), so HE and HEAT cannot be visually separated. Add a
   round-kind parameter/overload and keep the old inference as a fallback:
   `he`/`heat` split, `apfsds` explicit, `hesh` explicit, `ricochet` from flag, `shrapnel`
   for fragments (e.g. explosion shrapnel pocks; also usable for cluster/munition
   fragments). If the caller cannot be changed in one pass, map `detonation` to a
   size/blast-appropriate hybrid and add the explicit kind as the next step.
2. **Surface family** (`flatgrass`, `dirt`, `concrete`, `painted_metal`, `armor_steel`,
   `wood`, later `flesh` etc.). Today `surfaceKind` is coarse (`metal`, `world`, `prop`,
   `wood`, `dirt`, ...). Split `metal` into armor vs painted prop, and `world` into
   grass/terrain vs concrete/pavement. Sources, in order of preference: explicit
   surface-family hint from the hit/round resolver; hit object tags/materials/entity type
   (armor plates/vehicles vs painted props vs terrain); engine surface material at the
   hit; fallback table; then default. Keep `NormalizeSurfaceKind` compatibility.
3. **World vs prop flags**: world marks never parent and use the world family palette;
   prop marks parent to the hit object and use its family palette (painted metal, wood,
   armor, ...). Follow the existing `IsWorldKind` / `FlagWorld` logic.

### 7.3 Base decal + procedural overlays

- Place the family's engine decal prefab first, scaled to the archetype's target footprint
  (see the sizing table in `IMPLEMENTATION_ROADMAP.md`), oriented `LookAt(-normal)`,
  parented per world/prop rules, with a subtle deterministic rotation (e.g. +/- 25 deg)
  and alpha ~0.9-0.96 so it sits in the surface. Its job is the footprint + micro texture.
- Then add procedural overlays in the layer order of the recipe: scorch/soot, ejecta rays
  + clods/spray, exposed-material patches, cracks, spall/scab, scrape, jet hole/lip,
  fin slivers, pocks, turf fringe/tufts. Overlays can be built from flattened primitives
  (discs, thin slivers/cubes, tiny clods, elongated ellipses) using the existing
  `CreateDisc`/`CreateSliver` patterns, or from a small set of baked overlay sprites if
  custom textures become available. Use palette colors from the surface family, not grey.
- Per-archetype overlay counts and recommended runtime budgets are in
  `IMPLEMENTATION_ROADMAP.md`. The preview is a look target, not a primitive budget: it
  paints hundreds of grass strokes, clods and specks. In-engine, aim for a base decal +
  a bounded number of overlays per mark (roughly 6-20 primitives or 1-3 overlay sprites
  for kinetic/HEAT/ricochet/pocks; more for HE/HESH), with a distance/quality LOD that
  drops small clods/specks/pocks first.
- Existing mechanics stay: deterministic variation from world position (+ sequence id),
  lifetime, live cap, recycling, local-only, no network, no scene saves, no lights.

### 7.4 Sizing and palette

- Sizes come from the archetype table (section 2) and the sizing table in
  `IMPLEMENTATION_ROADMAP.md`. Replace `caliber * 1.0 in` ring sizing with per-archetype
  hole/jet/scab/footprint sizes (optionally scaled a little by caliber within the
  archetype). Kinetic marks must be small relative to HE: AP 2-3 in hole with a <= 1.5x
  halo; APFSDS 1.1 in pin with 2-3 in fins; old 12 in dart ring is gone. HE stays a 2-3 ft
  blast site. HESH is a 1-2 ft scab. HEAT is a 1.5 in jet + 7-10 in local spall star.
- Palette: color each overlay from the surface family's palette entry (exposed
  material, scorch/char, debris, bare metal, heat tint, fibre, aggregate, dust). Never
  hardcode grey. Derive from `style_data.json` (or a runtime copy of the same tables).
- Material-aware tint (when available): sample the hit object's renderer/material tint or
  surface color and blend it into the family palette's base/base-decal tint (e.g. 25-40%
  toward the sampled hue, clamped), and let exposed-material colors stay family-true (soil
  brown on grass, fresh pale concrete on concrete, bare steel on metal, pale fibre on
  wood). If no sample is available, use the family palette: grass/soil is still earth,
  concrete is pale warm grey, painted metal is olive+primer+steel, armor is dark steel,
  wood is brown+pale fibre. This is a visual fallback, not a hardcoded ring.
- Optional later: wetness/dust/night tint modulation; caliber micro-scaling; day/night
  exposure; special surface variants (mud, sand, snow, plaster, glass, plastic, fabric,
  flesh) - only after the main families look right.

### 7.5 World vs prop

- World: use world families (Flatgrass terrain -> soil/turf; concrete/pavement -> pale
  dust/aggregate; etc.), never parent, never inherit a prop's tint (except optional
  material color sampling of the map surface). HE on world grass gets the earth crater look.
- Prop: parent to the hit object so it follows moving props; use the prop's family
  (painted metal, armor steel, wood, ...). The same archetype on a prop vs world differs
  in decal base, palette and response: e.g. HEAT on armor = soot + spall star + bare
  steel + heat tint, on concrete = pale spalled star + aggregate + cracks; HE on wood =
  splintered scoop + charred fibre, on grass = earth crater + turf rim + ejecta; HESH on
  painted metal = flaked paint + primer + cracked scab, on concrete = pale cracked dish +
  chips; kinetic on painted metal = paint chip ring -> primer -> steel, on concrete =
  pale chip + crack star + dust. `draft_props_vs_world.png` shows four of these pairs.
- Flesh/player: out of scope for this matrix; keep the current red palette as a family
  with the same archetype skeleton (pock for kinetic/fragments, smear for HEAT/ricochet,
  larger blood/char for HE/HESH) if needed, but do not block the main pass on it.

### 7.6 Suggested phase plan

- **P0 (foundation, mostly wiring)**: explicit round-kind + surface-family resolution
  (with fallbacks); engine base decal prefab per family at archetype footprint size,
  correct orientation/parenting; keep current cap/lifetime/local-only mechanics. Verify
  live: no grey ring for HE, dart tiny, HE/HEAT distinguishable, decals sit in the surface
  on Flatgrass, concrete, armor, painted prop, wood.
- **P1 (kinetic/HEAT/ricochet/pocks)**: tight hole + bare lip + chip/flake ring + cracks
  for kinetic; pin + 4 fins + crack star for APFSDS; jet hole + local spall star + heat
  tint for HEAT; elongated scrape/smear with exposed material for ricochet; pock clusters
  for shrapnel/HE secondary. These are the easiest overlays and immediately remove the
  "giant grey ring on AP" complaint.
- **P2 (HE + HESH)**: HE on grass/dirt as a real displaced-earth look (dirt decal base +
  earth/rim/ejecta/clods/turf fringe/flattened ring, no hole); HE on other surfaces as
  scorch + dished spall/ablation + cracks + debris + pocks, no hole; HESH as cracked scab
  + radial/concentric cracks + spall ring + flaked paint/coating + raw steel center, no
  clean hole. Reuse the HE grass option structure (A recommended, B fallback, C/D
  variants as parameters).
- **P3 (material-aware + polish)**: sample/tint from hit material; world vs prop nuance;
  overlay LOD/perf tuning; live screenshot comparison against these sheets; adjust
  palettes/sizes from feedback; optional baked overlay sprites or custom decal assets if
  texture loading permits (see section 8).
- **P4 (optional)**: persistence/network policy for marks (currently local-only), extra
  surface families, caliber micro-scaling, wet/dust/night variation, prop-specific edge
  cases.

### 7.7 Acceptance checklist (visual + engine)

- No flat grey discs on any surface; HE on Flatgrass reads as an earthy blast site
  (soil/turf/clods/ejecta/scorch), not a grey ring, and has **no central penetration
  hole**; A-D all pass the "no hole" test (dark center is textured damp soil/char).
- Kinetic/AP and APFSDS are small tight punctures with tight halos; APFSDS has fin slivers
  or a crack star; old 12 in dart ring and 3 in AP ring are gone. HE is clearly much larger
  than kinetic in the same frame.
- HEAT is a tight jet hole + localized soot/spall star, clearly different from HE.
- HESH is a broad cracked/scabbed dish with radial + concentric cracks, spall ring and no
  clean hole; on armor it shows flaked scale/coating + raw steel spall; on concrete a pale
  cracked dish with aggregate; on grass a cracked turf/soil scab; on wood a splintered scab.
- Ricochet is an elongated scrape/smear with exposed material and no hole; shrapnel is a
  cluster of small pocks with no central mark.
- Colors adapt: grass = earth/green/thatch/char; concrete = pale dust/aggregate; painted
  metal = chipped paint/primer/bare steel/rust/soot; armor = soot/bare steel/spall/heat
  tint; wood = pale fibres/char/splinters. No hardcoded grey in overlays.
- World vs prop: same archetype differs in base decal, palette and parts; prop marks
  parent to props; world marks do not; world does not inherit prop tint.
- Mechanics preserved: local-only, no network objects, no scene-save writes, lifetime,
  live cap + oldest-first recycling, no per-mark lights, no errors, no console spam; marks
  do not leak or stay referenced after scene destroy; performance acceptable in bursts.
- Live evidence: screenshots on Flatgrass (HE + kinetics + HEAT + HESH + ricochet), armor
  steel surface, concrete/pavement, painted/wood prop, moving prop, and a multi-mark loop
  (cap behavior). Compare side by side with the four draft sheets.

## 8. Runtime feasibility: options and recommendation

Three viable paths; they can be mixed.

- **Path A - live composition (current Lead direction, recommended):** engine decal
  prefab as the base footprint + procedural overlays (flattened primitives and/or a small
  palette-driven overlay kit) selected by round-kind + surface family, tinted from the
  surface palette. Pros: no new asset pipeline, already proven in-game, works with any
  surface, fully adaptive to material palettes and sizes, deterministic. Cons: fine
  details (torn grass fringe, splinter fibres, flake edges, aggregate) are approximate with
  primitives; primitive budget needs care; HE/HESH look is simpler than the preview; needs
  explicit round-kind + surface-family plumbing.
- **Path B - baked overlay sprites:** export transparent RGBA mark kits from this renderer
  (or a simplified variant): per archetype/surface: scorch, ejecta/clod layer, cracks,
  scab, spall star, scrape, pock cluster, turf fringe; then render base decal + 1-3
  overlay quads/decals at runtime (palette tint or pre-baked variants per family). Pros:
  much closer to these sheets, cheap runtime. Cons: needs a way to ship/load custom
  textures or decal assets from script (`ResourceLibrary` / custom `DecalDefinition`
  paths are currently unproven; engine decal prefabs are the only confirmed path), asset
  pipeline + licensing/provenance, less flexible to arbitrary surface tint, and a naive
  overlay would carry the preview test-bed texture inside it unless authored mark-only.
- **Path C - premade full decal set:** bake complete surface-specific marks (grass HE,
  concrete HESH, armor HEAT, ...) and ship as project decal resources; runtime clones one
  decal per impact. Pros: highest fidelity, trivial runtime. Cons: needs custom decal
  assets registered in the project (not script-only), more assets, material adaptation is
  baked per family, world/prop and tint variation limited, and it does not reuse the
  engine base decals the Lead has already confirmed. Good as an optional high-fidelity
  layer for the hardest looks (HE grass, HESH armor) only if custom decals can be added.

Recommendation: ship **Path A** now (Lead is already wiring it), using the sheets as the
look/recipe target and keeping overlay counts bounded; keep **Path B** as the fidelity
upgrade if custom overlay textures or decal assets become easy; treat **Path C** as an
optional later fallback for the hero looks, not a requirement. The preview's test-bed
plates are never part of any path.

## 9. Provenance and repo hygiene

- Engine decal PNGs were copied read-only from
  `/mnt/fcef5714-.../steamapps/common/sbox/core/decals/impact/{dirt,concrete,metal,wood}/`
  into `tools/impact-drafts/decals/engine/` purely so the offline renderer can use the
  same base textures. They are not added to `packages/`, not referenced by runtime code,
  and not shipped; the game's own decal prefabs remain the runtime source.
- This work writes only under `tools/impact-drafts/**` and
  `docs/reports/drafts/impact/**`; no runtime scripts, scenes, tests or packages were
  modified, and nothing was committed.
- The sheets are offline previews. They are 2D top-down height-field mockups with painted
  grass strokes, not in-engine captures and not a guarantee of exact in-engine pixels; the
  in-engine target is the parts/palette/sizing recipe.

## 10. Known limits, strongest and weakest parts

Strongest:

- HE on Flatgrass option A: earthy crater, torn rim, ejecta, flattened ring and damp core
  read as a blast site; strongly different from CURRENT; no hole.
- Armor steel kinetic / APFSDS / HEAT / HESH: dark brushed plate + soot + bright bare lips
  + spall stars + heat tint; kinetic is tiny and tight, HESH is a broad cracked scab.
- Concrete HESH and ricochet, wood HESH/kinetic/ricochet, and the HE grass B/C/D options:
  material response and relative scale read clearly.
- Matrix layout and scale: old-ring notes next to new sizes make the "kinetic was way too
  big" point at a glance.

Weakest / limits:

- The preview is top-down 2.5D (height-field shading), not real 3D: bowl depth, rim
  overhang and spall thickness are faked with shading, AO and cast shadows. In-engine
  decals + primitives will read flatter from grazing angles unless overlay geometry or
  baked sprites add depth.
- Armor HESH / painted HESH pale centers are still somewhat cloud-like at the 22 in
  "specials" zoom, and armor HE keeps a slightly warm/tan center from the heat tint;
  cracks and soot carry the read more than the spall flakes do.
- Concrete HE / HEAT spall reads as a pale cracked dish rather than a deep crater (by
  design, no hole), and the pale dish can look like a light plate at a glance; soot ring +
  cracks + ejecta carry the blast read.
- Wood HE is the least convincing single tile in the matrix (pale splinter scoop reads
  closer to a scorch/knot than a torn-out scoop); it is usable but a good candidate for a
  baked overlay or in-engine tuning.
- The preview grass fringe, clods and spall flecks are painted at a stroke/speck density
  that is not a primitive budget. Runtime should use the recipe with bounded overlays, not
  copy the counts.
- Decal natural-size mapping is a starting estimate: preview decal canvas sizes include
  transparent padding and are sometimes masked/tinted; tune against the sheets live.
- No flesh/player row in the delivered sheets, and no night/wet/rain variation; out of
  scope for this pass.

## 11. Open questions for the Lead / user

1. **Round-kind plumbing**: can the caller pass an explicit round kind (HE vs HEAT vs
   APFSDS vs HESH vs kinetic vs ricochet) to `AceImpactFx`, or should the first pass keep
   inferring from flags/speed? HE vs HEAT cannot be separated visually without it.
2. **Surface-family resolution**: what is available at the hit to distinguish armor steel
   vs painted metal prop, and Flatgrass grass vs concrete/pavement vs bare dirt? Tags,
   entity types, engine surface materials, or a caller hint? What fallback order is
   acceptable when nothing is known?
3. **Material color sampling**: can the helper read the hit renderer's material/tint or an
   average surface color? If yes, should we blend the palette toward it (recommended
   25-40%) or use it just for soot/char modulation? Any perf or API constraints?
4. **Overlay implementation**: flattened primitives only, or can we add a small set of
   overlay sprite textures / custom decal assets? This decides how close the in-engine
   look gets to the preview (Path A vs B).
5. **HE grass option**: confirm A as default; is B acceptable as the cheaper fallback if
   crater geometry/deformation is too heavy? Any preference among C/D?
6. **HE on metal/wood**: should HE on painted metal/armor/wood stay a blast scorch +
   dished spall/ablation (current draft, no hole), or do you want a small penetration
   dent/puncture for HE on thin props? The draft follows the user's "HE must not have a
   central penetration hole" rule across all surfaces.
7. **Performance budget**: expected simultaneous marks in heavy combat (the cap is 256),
   acceptable primitive count per mark, and whether a distance LOD is fine. This drives
   how many clods/specks/pocks survive in-engine.
8. **Persistence/network**: marks are local-only today; keep that for the new look, or is
   syncing expected later? (Draft assumes local-only.)
9. **Flesh/player + extra families**: keep the current red palette as a family with the
   same skeleton, or defer entirely?
10. **Engine decal tinting**: the preview uses the metal decal as a greyscale soot layer
   and tints the color decals to palette targets. In-engine, should the metal decal be
   tinted dark for soot, and should concrete/dirt decals be tinted per material, or left
   as shipped colors? Lead's live observation that real decals look good may make tinting
   optional; the palette overlays can carry the material adaptation.

## 12. Verification evidence

- One-command regeneration: `python3 tools/impact-drafts/render_drafts.py` (auto re-exec
  to `/tmp/venv-assets/bin/python` when numpy is missing; verified `--help` works under
  system `python3` and full render completes in ~68 s with 4 workers).
- Determinism: fixed seed in `style_data.json`; per-tile seed from crc32; repeated runs
  produce the same images.
- Outputs were opened and visually checked with the image reader at full sheet and close
  crop level (callout placement, row labels, captions, scale bars, notes card, props
  header, kinetic/HEAT/HESH crops). The final four PNGs are listed with sizes in section 1.
- No game/editor launch, no runtime `.csx` edits, no scene writes, no commits.
