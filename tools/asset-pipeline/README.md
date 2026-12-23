# ACE asset pipeline (Source 1 → s&box)

This directory converts the ACE repository's Source 1 assets (MDL/VVD/VTX,
VMT/VTF) into s&box-native source assets (VMDL + FBX, VMAT + PNG). It is an
offline tool: it never launches S&box and never copies raw GMod assets into the
repo.

## What it does

`s1convert.py` reads each `.mdl` plus its `.vvd` and `.vtx` companions and
writes, under an output `Assets/` root:

- `models/<path>.vmdl` — ModelDoc model with a `MaterialGroupList` and one
  `RenderMeshFile` per exported body part (default route), or one
  `RenderMeshFile` per non-empty bodypart/model with `import_filter` plus a
  `BodyGroupList` under `--bodygroups`;
- `models/<path>_bp<N>_m0.fbx` — binary FBX converted by the system **Assimp**
  CLI. Only the **default body-group choice (model 0)** is exported. By default
  the FBX is flat (named-material OBJ → Assimp). With
  `--mesh-format fbx-skinned` it is written from a glTF skin (bones, joints,
  weights, inverse bind matrices, named materials; see `gltf_export.py`), so
  ModelDoc imports the Source skeleton. For models with several default
  bodyparts, the skinned route **merges all of them into one FBX / one
  `RenderMeshFile`** (`<stem>_bp<first>_m0.fbx`; 3→1 FBXs for howitzer/MG
  7.62/new 100mm tankgun) so legacy sequences play; `--no-merge-skinned-meshes`
  keeps the old one-FBX-per-bodypart output (task-53 proved multi-RenderMeshFile
  full-skeleton output reports `Sequence.Duration=0` at runtime);
- `--bodygroups` (skinned route) — exports **every model of every Source
  bodypart** as a separate mesh node (`bp<b>_m<m>`) in one skinned FBX, plus:
  - one `RenderMeshFile` per non-empty choice, all pointing at that FBX with
    `import_filter { exclude_by_default = true; exception_list = ["bp<b>_m<m>"] }`;
  - a `BodyGroupList` with one `BodyGroup` per Source bodypart (in Source order,
    preserving numeric bodygroup indices), and one `BodyGroupChoice` per Source
    model index whose `meshes` lists the matching RenderMeshFile (or `[]` for
    an empty choice).
  Source attachments (`muzzle`, `muzzle2`, ...) are still emitted for the whole
  model; this is what the ACE HMG `longbarrel = { index=2, submodel=4,
  newpos="muzzle2" }` rule needs (compact HMGs: bodypart 2 `muzzlebrake`, model
  4 = long barrel). It is opt-in because the bodygroup FBX carries all choices
  (e.g. compact HMG 8 mesh nodes / 11 bones vs the default 1 mesh; full gun
  batch 124 MB vs 38 MB).
- `AttachmentList` entries (optional) — `--attach-mode source` writes Source
  attachments (e.g. `muzzle`) parented to their Source bone; `--attach-mode
  model` writes them with `parent_bone = ""` in model space for flat FBX/OBJ
  (the no-skeleton fallback). `auto` = source for skinned, none for flat;
- `AnimationList` / `AnimFile` entries (skinned route) — Source sequences from
  `s1anim.py` are exported as glTF animation channels → Assimp FBX takes, and
  the VMDL names each take (`source_filename`, `take = N`, `name = sequence`)
  so ModelDoc exposes them as `Model.AnimationCount` sequences
  (`idle`, `shoot`, `load`, `newmag`, ...). `--anim-channels varying` (default)
  emits only channels whose values change; `all` keeps translation+rotation for
  every bone; `--no-animations` omits clips. **ModelDoc does not turn FBX takes
  into sequences without the AnimationList** (`AnimationCount = 0` in the
  task-27 probe);
- `materials/<path>.vmat` — source material converted to the `complex` shader.
  Default **V1** is the conservative approximation used by earlier tasks.
  Opt-in `--materials-v2` additionally maps Source phong exponents to GGX
  roughness (`$phongexponent` -> `g_flRoughnessScaleFactor`; green-channel
  `$phongexponenttexture` -> derived `<name>_rough.png`), `$additive` ->
  `F_TRANSLUCENT`+`F_ADDITIVE_BLEND`, `$alphatest` -> `F_ALPHA_TEST` +
  `g_flAlphaTestReference`, `$selfillum` -> `F_SELF_ILLUM` +
  `TextureSelfIllumMask` (mask texture or base PNG), and `$ao`/
  `$ambientocclusion`; V1 output remains byte-identical by default;
- `materials/<path>.png` — `$basetexture`, `$bumpmap` and
  `$phongexponenttexture` VTFs converted to PNG (under V2, exponent textures
  produce `<name>_rough.png` instead, plus `$selfillum`/AO maps when present);
- `materials/ace_missing/<name>.vmat` — neutral fallback used when the source
  VMT is not present (mainly HL2/CSS/GMod content the ACE repo references but
  does not contain).

**Why FBX:** s&box build `26.12.15a` ModelDoc rejects `.smd`
(`Supported types: FBX, DMX, OBJ, VOX`). The pipeline therefore emits
OBJ→FBX. `--mesh-format obj` skips Assimp and references the OBJ directly (not
validated); `--mesh-format smd` is kept only as an unsupported debug/reference
output.

**Axis fix:** Assimp-exported FBX is imported with a cyclic intrinsic axis map
(raw (x,y,z) → engine (z,x,y)); ModelDoc then applies `import_rotation`.
For **flat** `fbx` meshes a live probe on engine `26.12.15b` showed
`import_rotation = [-90, 0, -90]` cancels it: autocannon bounds
(82.702 × 8.690 × 11.394) and bone rest positions (`barrel` 35.933,0,0;
`revolver` 0,0,-2.2) match Source.

For **animated skinned** meshes the same `import_rotation` made the sequence
take play with a **90° root yaw mismatch** relative to the corrected rest pose
(task-27 scrub diagnostic: root angle 90°, barrel delta 50.8, revolver 180°;
rest was already correct). The skinned route therefore **bakes the correction
into the glTF/FBX data** (global pre-rotation quaternion
`(-0.5, -0.5, -0.5, 0.5)`, the same rotation as Angles(-90,0,-90)) and emits
`import_rotation = [0,0,0]`; live scrub + realtime playback then give root
0.03°, barrel delta 8.02 along X and revolver 90°, matching Source. The flat
route keeps `[-90,0,-90]`. The earlier [90,0,0] guess was wrong (it only made
the model look upright).

`audit_assets.py` produces inventory/provenance manifests (ACE/ACF overlap,
first git author, sound folders, conversion join). `audit_gun_models.py` maps
the generated AceGunDatabase to MDL attachments/bones/sequences and writes
`assets-src/manifests/gun-model-fidelity.json`. `selftest.py` runs fast
parser/sample checks. `validate_output.py` checks VMDL→mesh→VMAT→PNG references
offline (`--fbx-materials` asks Assimp for FBX material names).
`make_probe_project.py` + `probes/AssetFidelityProbe.csx` stage a throwaway
s&box project for the live attachment/bone probe;
`probes/AnimationFidelityProbe.csx` adds the task-27 animation scrub/realtime
verification; `probes/BarrelFidelityProbe.csx` adds the task-53 barrel-parent
muzzle + multi-mesh merged-skeleton checks (world-space vs static attachment
APIs, animated probe-bone travel, combined bounds, runtime bone sets).
`mobility_defs.py` reads ACE's engine/gearbox/fueltank definition tables (a
small pure-Python Lua table reader; the canonical gameplay extraction stays in
`tools/data-gen/`). `mobility_assets.py` audits the converted mobility models
and engine loop sounds, cross-checks the current `Ace*Data.csx` tables against
the ACE defs, writes `assets-src/manifests/mobility-assets.json`, and renders
`docs/reports/mobility-assets.md` (runtime asset map + data/generator deltas).
`convert_sounds.py` also converts the 76 engine loop sounds referenced by
`lua/acf/shared/engines/*.lua`; their `.sound` events use the same baseline as
the missile-motor loops, and the runtime loops the handle with
`SoundHandle.Loopback = true` (there is no loop key in `.sound` JSON).

## Requirements

- Python 3.10+ with `no-vtf`, `Pillow`, `numpy` (see `requirements.txt`).
  `no-vtf`'s CLI currently fails on Python 3.15 due to a click/metaclass issue,
  but its library API (used here) works.
- **Assimp CLI** (`assimp`, tested 5.x/6.x at `/usr/bin/assimp`) for FBX
  conversion. Assimp is BSD-3-Clause and is not redistributed with the addon.
- The ACE reference repository (clone of
  `ACE-Project-Team/ArmoredCombatExtended`, MIT © 2022 Mr Marty) checked out
  read-only. The pipeline references it; it is not part of this repo.
- Optional: ACF-3 checkout for provenance comparison (`ACF-Team/ACF-3`, MIT
  © 2019 Stooberton).

Create a venv outside the repo or under an ignored path:

```bash
python3 -m venv /tmp/ace-assets-venv
/tmp/ace-assets-venv/bin/pip install -r sbox-ace/tools/asset-pipeline/requirements.txt
```

## Commands

From `sbox-ace/` (set `ACE_ROOT` to the ACE checkout; the reference checkout
currently lives at `../ArmoredCombatExtended`):

```bash
ACE_ROOT="../ArmoredCombatExtended"
PY=/tmp/ace-assets-venv/bin/python

# a single model (FBX is the default; used by the Phase 0 sample)
$PY tools/asset-pipeline/s1convert.py \
  --ace-root "$ACE_ROOT" --out packages/ace/Assets \
  --manifest /tmp/ace-sample-manifest.json \
  models/autocannon/autocannon_20mm.mdl models/munitions/shell_casing.mdl

# everything, to a scratch/output folder (not committed)
$PY tools/asset-pipeline/s1convert.py \
  --ace-root "$ACE_ROOT" --out /tmp/ace-assets \
  --manifest /tmp/ace-assets/manifest.json --all --quiet

# offline consistency check (0 errors expected)
$PY tools/asset-pipeline/validate_output.py \
  --assets /tmp/ace-assets --manifest /tmp/ace-assets/manifest.json
# optional, slower: FBX material names via Assimp
$PY tools/asset-pipeline/validate_output.py \
  --assets /tmp/ace-assets --manifest /tmp/ace-assets/manifest.json --fbx-materials

# skinned FBX (glTF skin/joints via Assimp) with bone-parented attachments and
# FBX animation takes + VMDL AnimationList (idle/shoot/load for the autocannon)
$PY tools/asset-pipeline/s1convert.py \
  --ace-root "$ACE_ROOT" --out /tmp/asset-skin \
  --mesh-format fbx-skinned --attach-mode source \
  models/autocannon/autocannon_20mm.mdl
# --anim-channels all   emit translation+rotation for every bone (debug/reference)
# --no-animations       omit clips/takes and the AnimationList
# --no-merge-skinned-meshes  keep one RenderMeshFile/FBX per default bodypart
#                            (old layout; multi-bodypart models do not animate)
# --bodygroups               export all bodypart/model choices as one multi-mesh
#                            FBX + VMDL BodyGroupList (for longbarrel/muzzle2)
# --materials-v2             opt-in V2 materials (roughness/blend/selfillum/AO)
# flat FBX fallback with model-space attachments
$PY tools/asset-pipeline/s1convert.py \
  --ace-root "$ACE_ROOT" --out /tmp/asset-flatattr \
  --mesh-format fbx --attach-mode model \
  models/autocannon/autocannon_20mm.mdl

# build and run the live probe project (self-serve; takes an editor slot)
python3 tools/asset-pipeline/make_probe_project.py \
  --skinned-out /tmp/asset-skin --flat-out /tmp/asset-flatattr \
  --dest /tmp/asset-fidelity-probe
tools/dev/probe-run /tmp/asset-fidelity-probe --probe AssetFidelityProbe \
  --until '\[AssetFidelity\] RESULT' --wait 2 --timeout 600 \
  --log /tmp/asset-fidelity-probe.log
# animation proof (same generated project; copies all probes sibling to --probe)
tools/dev/probe-run /tmp/asset-fidelity-probe --probe AnimationFidelityProbe \
  --until '\[AnimProbe\] RESULT' --wait 2 --timeout 600 \
  --log /tmp/asset-anim-final.log
# task-53 barrel-parent / multi-mesh probe (project with merged skinned outputs):
tools/dev/probe-run /tmp/asset-barrel-probe --probe BarrelFidelityProbe \
  --until '\[BarrelProbe\] RESULT' --wait 2 --timeout 600 \
  --log /tmp/asset-barrel-probe3.log
# bodygroup/muzzle2 probe (project staged with --bodygroups compact HMG outputs):
tools/dev/probe-run /tmp/asset-bg-probe --probe BodyGroupProbe \
  --until '\[BodyGroupProbe\] RESULT' --wait 2 --timeout 600 \
  --log /tmp/asset-bg-probe.log
# V2-material compile probe (project staged with --materials-v2 outputs):
tools/dev/probe-run /tmp/asset-v2-probe --probe V2MaterialProbe \
  --until '\[V2MatProbe\] RESULT' --wait 2 --timeout 600 \
  --log /tmp/asset-v2-probe.log

# fast parser/sample self-test (no S&box needed)
$PY tools/asset-pipeline/selftest.py --ace-root "$ACE_ROOT" \
  --assets packages/ace/Assets

# provenance/inventory manifests (written to assets-src/manifests/)
$PY tools/asset-pipeline/audit_assets.py \
  --ace-root "$ACE_ROOT" --acf-root /tmp/acf3 \
  --manifest /tmp/ace-assets/manifest.json \
  --outdir assets-src/manifests

# sound conversion (stdlib only) + mobility asset map/report
python3 tools/asset-pipeline/convert_sounds.py \
  --ace-root "$ACE_ROOT" --out packages/ace/Assets \
  --manifest assets-src/manifests/sound-conversion.json
python3 tools/asset-pipeline/mobility_assets.py \
  --ace-root "$ACE_ROOT" --assets packages/ace/Assets \
  --out assets-src/manifests/mobility-assets.json \
  --report docs/reports/mobility-assets.md --strict
```

The full 510-model flat FBX conversion currently takes ~85–115 s and produces
**~476 MB** (331 MB FBX, 145 MB materials), so **do not commit it**; treat it as
a build artifact generated into `packages/ace/Assets` for a release or test.
The raw ACE repo is never copied in full.

## Known gaps / not validated yet

- **API verdict (task-53, corrects task-25/27 wording):**
  - `Model.GetAttachment("muzzle")` returns the attachment's **parent-bone-
    relative local transform** (the VMDL `relative_origin`), not model-space,
    and is static during sequences. Autocannon only coincided because its
    `static_prop` root is at the origin and the offset is X-aligned; at rest it
    is off by 35.25u on tankgun_100mm, 120.2u on howitzer, 24u on tankgun_new,
    0.06u on MG 7.62.
  - `SkinnedModelRenderer.GetAttachment("muzzle", true)` **is script-bound and
    live-verified**: returns the animated world transform including renderer
    transform; `false` returns the local animated transform. Tankgun_100mm
    (`muzzle@barrel`) muzzle world `(673.25,-0.016,4000)` at tn=0 follows
    shoot recoil up to **12.459u** at tn=.15 (Source expected 13.036u at
    frame 11; returns to 0 at .75/1.0), while `Model.GetAttachment` stays at
    `(138,0,0)` (35.25u behind at rest, 0 motion). Howitzer 11.496u (expected
    11.508), tankgun_new 9.9u (expected 10.028); static-parent autocannon and
    MG 7.62 stay fixed (0 motion; barrel/bolt probe bones move 8.02u / 1.916u).
  - **AceGun implication:** current `Model.GetAttachment`+`PointToWorld` is
    wrong for skinned/bone-parented attachments. Use
    `SkinnedModelRenderer.GetAttachment("muzzle", true).Value.Position` when the
    renderer is a `SkinnedModelRenderer`; keep `Model.GetAttachment` for flat
    model-space (`parent_bone=""`) fallback only. (See report §11.3; no
    ace/combat edits by Assets.)
  - `Model.Attachments.All` is rejected by the Breen compiler;
    `ModelRenderer.GetAttachmentObject` returns null in scripts.
- **Live-verified probes:**
  - Task-25: skinned glTF→FBX autocannon compiles with `BoneCount=3`, correct
    bounds, `AttachmentCount=1`; flat fallback works with `BoneCount=0`.
  - Task-27: with `AnimationList`/`AnimFile`, `Model.AnimationCount=3`
    (`idle`, `shoot`, `load`); `SkinnedModelRenderer.Sequence.Name="shoot"`
    scrub gives root 0.03°, barrel 0→8.02 along +X, revolver 0→90° and matches
    Source frames 16/32/49/60; realtime playback reaches barrel 8.02 / revolver
    90°. `Sequence.Duration/Looping/Blending/Time/TimeNormalized` work in `.csx`.
  - Task-53: all 3 multi-bodypart candidates failed to play sequences
    (`Duration=0`) even in isolation as multi-FBX models; after merging default
    bodyparts into one skinned FBX they initialize (`howitzer` 3.375s, MG 7.62
    0.375s, tankgun_new 0.542s), report **MeshCount=1**, exact combined Source
    bounds, runtime bone lists that are ordered duplicate-free subsets of the
    Source set (ModelDoc culls unweighted bones), and animated probe bones
    (howitzer barrel 11.496u, MG bolt 1.916u, tankgun_new barrel 9.9u). Live
    probe `RESULT: PASS`, 0 failures on the 5 models. 5/5 offline conversion
    13,266 tris, 11 materials, validator clean.
- **Bodygroups + `muzzle2` (ACE-only follow-up):** `--bodygroups` exports all
  Source bodyparts/models into a single multi-mesh-node FBX plus VMDL
  `BodyGroupList` and per-node `RenderMeshFile.import_filter` (structure
  evidence: `assets-src/evidence/bodygroup-format.txt`). Offline full gun
  batch: 71/71 models, 215 bodygroups / 765 choice slots / 656 exported mesh
  nodes, 719,223 triangles across choices, 21 materials, 124 MB, validator
  0 errors/0 warnings with `--fbx-materials`. Compact HMG bodygroups are
  `Body[1], Gun_Model[3], muzzlebrake[5], ammobox[2]`; `muzzlebrake` choice 4
  is the long barrel, and `muzzle`/`muzzle2` are both emitted parented to
  `barrel` (Source `heavymachinegun.lua` longbarrel = index 2 / submodel 4 /
  newpos `muzzle2`). Live `BodyGroupProbe` verification is recorded in
  `assets-src/evidence/bodygroup-probe-live.txt`.
- **Bodygroup runtime wiring is ACE script work, not exported by Assets.**
  ACE/GMod read `GetBodygroup(longbarrel.index)==longbarrel.submodel` and swap
  the attachment to `muzzle2`; the S&box ACE runtime must call
  `SkinnedModelRenderer.SetBodyGroup(2, 4)` (or `"muzzlebrake"`) and then pick
  `GetAttachment("muzzle2", true)` vs `GetAttachment("muzzle", true)`. Bodygroup
  switching is not yet wired in `AceGun`; only default model-0 visuals are used
  until an ACE script changes the bodygroup. Only the 3 compact HMGs need the
  longbarrel rule; the other 50 multi-choice gun models get bodygroups for
  visual/cosmetic parity.
- **Multi-bodypart animation now works via a merged single FBX** (task-53):
  `fbx-skinned` merges all default bodyparts into one `RenderMeshFile` by
  default; the old release/no-merge multi-FBX layout reported
  `Sequence.Duration=0` even in isolation. Live proof covers tankgun_100mm,
  howitzer_105mm, MG 7.62, tankgun_new_100mm and autocannon; merged geometry
  bounds match Source exactly and MeshCount=1, but per-mesh vertex-level skinning
  was not visually inspected. ModelDoc culls some Source bones at runtime
  (tankgun_100mm 1/3, howitzer 6/7, tankgun_new 1/5; autocannon 3/3, MG 7.62
  5/5); an attachment parented to a culled bone would fail — a `BoneMarkupList`
  to pin required bones is a follow-up. The exact bone-cull rule is not fully
  understood.
- **Constant-channel animation fidelity (fixed):** `--anim-channels varying`
  used to drop channels whose values are constant even when they differ from
  bind (e.g., raw root rotations on howitzer/tankgun_new; tankgun_new barrel
  frame0 translation `(-0.003,-23.997,0)` vs bind `(-24,0,0)`). It now keeps a
  constant channel when its value differs from the node rest transform, so the
  howitzer `static_prop` idle rotation is no longer lost.
- **Rest pose (`--rest-pose idle`, opt-in):** the skinned FBX rest pose is the
  Source bind pose, but the pose GMod displays is the idle sequence's first
  frame. When the runtime never plays `idle` (the ACE gun runtime only plays
  `shoot`/`load`), models whose idle differs from bind render in raw VVD space.
  `--rest-pose idle` bakes idle frame 0 as the rest pose and rebases every take
  so the rendered result is unchanged; the default `bind` keeps the previous
  output. The parent-side rebase correction must be
  `A[k] = inv(bind_parent) @ idle_parent` (an earlier inverted product left the
  rest pose correct but broke every played clip on hierarchical skeletons —
  howitzer link flip / `tankgun_new` off by hundreds of units). 30 FBXs were
  regenerated on 2026-12-17 with `--rest-pose idle`: howitzers,
  semiautocannons, compact MGs, 300mm mortar, RACs, `tankgun` and
  `tankgun_new` (406mm idle == bind, unchanged in pose). **Howitzer rest is
  actually `--rest-pose close`:** the `idle`/`shoot` frame 0 of the 75-290mm
  howitzers has the breech block/hatch/slider collapsed at the model origin and
  GMod freezes on the last frame of `load`; `close` bakes the last `load` frame
  (fallback: last `idle` frame) and takes a `rest_pose_frame`
  (`write_gltf(..., rest_pose_frame=N)`). The seven non-406 howitzers were
  regenerated with `close` (rest vs source `load`-end 0.0; old idle-0 rest
  differed by 21.8-85.0 units). Evidence:
  `assets-src/evidence/howitzer-rest-pose-fix.txt`,
  `assets-src/evidence/rest-pose-rebase-fix.txt`,
  `assets-src/evidence/howitzer-rest-and-close-animation.txt`.
- **V2 materials (`--materials-v2`, opt-in; default V1 unchanged):**
  V2 maps Source phong exponents to GGX roughness (derived `<name>_rough.png`
  from the green channel of `$phongexponenttexture` for 33 ACE materials;
  scalar `$phongexponent` -> `g_flRoughnessScaleFactor` for 49 materials),
  `$additive` -> `F_TRANSLUCENT`+`F_ADDITIVE_BLEND`, `$alphatest` ->
  `F_ALPHA_TEST`+`g_flAlphaTestReference`, `$selfillum` -> `F_SELF_ILLUM`+
  `TextureSelfIllumMask` (GLOW dot/haze/lense/line materials and the turbine
  sheet), and `$ao`/`$ambientocclusion`. Offline: full gun batch V2 clean
  (71/71, validator 0/0; 9 VMATs get roughness scale 1.161-1.292, RAC_512 gets
  alpha test); targeted 4-model feature set clean (turbine_m selfillum,
  30mmrac alpha test, lmur/Zaslin derived roughness PNGs); material-only
  survey 23/23 additive/selfillum/alphatest VMTs. **Not covered in V2:**
  `$detail` textures (5 VMTs incl. tankgun_sheet), envmap-mask metalness maps,
  `$color`/`$color2` tints, unlit shaders, and no GMod visual comparison;
  roughness/selfillum mapping is a documented approximation. V2 material
  compile validation is recorded in `assets-src/evidence/v2-material-probe-live.txt`.
- **Remaining runtime gaps:** bodygroup switching / `longbarrel` muzzle2
  selection in ACE runtime (Assets exports the data; live probe covers
  `SetBodyGroup`/`GetAttachment` APIs); `muzzle2`/attachments on culled bones;
  multi-blend sequences (only the primary blend is exported), external `.ani`
  blocks (skipped with warning; none in the current gun set), delta animations,
  root-motion clips, loops in the current gun set; merged FBX visual check;
  AceGun switching to `SkinnedModelRenderer.GetAttachment("muzzle", true)`
  (report §11.3); V2 detail/metalness/color maps and visual review; bodygroup
  rendering of all choices not visually reviewed.
- The 84mm AT4 gun model `models/weapons/w_rocket_launcher.mdl` is not in the
  ACE repo; 72 unique gun models resolve to 71 present + 1 missing.
- Only the default body-group choice is exported (see above). Collision
  (`.phy`), Source hitboxes and morphs/flexes are not exported. Gameplay
  colliders must be authored as S&box colliders or added to the pipeline later.
- VMT→`complex` is an approximation: `$basetexture` and `$bumpmap` map to
  colour/normal; `$phongexponenttexture` approximates roughness; metalness is a
  heuristic. `$translucent`/`$nocull` flags are emitted but not verified.
- Missing materials: 49 unique material names (141 references across 98
  models) are not present in the ACE repo; most are HL2/CSS/GMod props
  (`valvewheel001_skin2`, `prisonkitchen01`, `eyeglass`, …), four are
  placeholders (`no_material`, `main`), and six ACE VMTs reference a missing
  VTF. They get fallback VMATs and will look wrong until resolved or replaced.
  Exception: the launcher/compact-autocannon HL2 references
  (`valvewheel001_skin2`, `prisonkitchen01`) are remapped to the original
  sheets generated by `make_original_sheets.py`
  (`autocannon/compact_sheet`, `launcher/launcher_sheet`); no Valve textures
  are shipped. Layout/evidence: `assets-src/evidence/launcher-autocannon-textures.txt`.
- `make_original_sheets.py` (numpy + Pillow, asset venv) redraws those two
  original sheets in the UV regions the converted meshes sample. Its
  bottom-left quadrant maps onto round caps (GL front face, knob caps, compact
  autocannon barrel discs), so the 6-bore plate is centred on (128, 384) inside
  the quadrant's inscribed circle; the GL chambers cylinder samples the
  `launcher_sheet` strip x 113..217, y 178..461.
- Particles (`.pcf`, 6 files) are not mountable/converted and need recreation
  in S&box. A curated sound subset (gun and gun-class fire sounds, layered
  close/medium/far gunfire, explosions, metal impacts, autoloader, pass-by
  crack/whistle, penetration, and the 76 engine loop sounds referenced by ACE's
  114 engine definitions) is converted by `tools/asset-pipeline/convert_sounds.py`;
  the rest of the 2436 sound files (710 MB) are not converted and have unresolved
  provenance/licensing. Mobility asset map and gaps (engine/gearbox/fueltank
  models, engine loops, GMod base-game gaps): `docs/reports/mobility-assets.md`
  and `assets-src/manifests/mobility-assets.json`.
- FBX units/scale and orientation were confirmed live for the autocannon
  (scale correct with `import_scale = 1.0`). Flat route:
  `import_rotation = [-90,0,-90]`; skinned+animated route: axis correction
  baked into the FBX data, `import_rotation = [0,0,0]` (the VMDL field alone
  desynchronised take root orientation). UV-V direction and normal-map
  convention were not compared against GMod, and winding has not been checked
  on asymmetric meshes across the full set.

## Source format notes (for future maintainers)

- MDL header layout follows the Source SDK `studiohdr_t`; bone stride 216,
  attachment stride 92, mesh stride 116, body-part stride 16, model stride 148.
- VTX strip groups are 33 bytes on MDL v49+ and 25 bytes on earlier versions.
  ACE models are v48 (508) and v44 (2); strip groups therefore use the short
  form. Triangles are resolved through VTX `originalMeshVertexIndex +
  bodypart vertex base + mesh vertex offset`.
- Some GMod files have mixed-case companions (`aim9m.mdl` / `AIM9M.vvd`); the
  companion lookup is case-insensitive.
- `find_companion()` prefers `.dx90.vtx`, then `.dx80.vtx`, `.sw.vtx`, `.vtx`.
- Some VMTs close the block with `]` instead of `}` and some use literal
  backslashes in quoted paths; the parser tolerates both.
- The old `write_smd` path remains available via `--mesh-format smd` as a
  reference for the Source skeleton layout, but it is dead for current s&box.
