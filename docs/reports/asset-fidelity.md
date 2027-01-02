# Asset fidelity spike — bones, attachments and animation readiness for ACE gun models

**Task:** T5-ASSET-1 · **Owner:** Assets · **Date:** 2026-12-15 late · **Status:** **PASS** — one gun model (`autocannon_20mm`) is proven in-engine with correct bones and muzzle attachment; the pipeline emits both the skinned route and a flat fallback.

> **Follow-ups:** the task-27 addendum in section 10 resolves the “animations not implemented” items below: Source sequences now export as FBX takes + VMDL `AnimationList`, are live-verified on the autocannon, and exposed a 90° root-orientation bug that is fixed by baking the FBX axis correction into the skinned data (with `import_rotation = 0` on that route). The task-53 addendum in section 11 proves barrel-parent muzzle recoil via `SkinnedModelRenderer.GetAttachment("muzzle", true)`, **corrects the `Model.GetAttachment` space interpretation in sections 5 and 10** (it is bone-relative local, not model-space), and fixes multi-bodypart animation by merging default bodyparts into one skinned FBX.

**Environment:** s&box build `26.12.15b`, ACE checkout `../ArmoredCombatExtended` (commit `58f39fe7e4fb4de27ec74e53cbb5a294e02c18ae`), probe editor left/run via `tools/dev/probe-run` (self-serve harness), Assimp CLI for FBX conversion.

## 1. Result

- **Live PASS** in a standalone probe project generated from the pipeline (no ACE scripts needed): both the **glTF skin → Assimp FBX** model and the **flat FBX + model-space `AttachmentList`** model compile, expose one `muzzle` attachment, and return `Model.GetAttachment("muzzle")` at `(66, 0, 0)` (local = world at identity renderer transform). **Task-53 correction:** `Model.GetAttachment` is the attachment's parent-bone-relative local transform, not model-space; `(66,0,0)` coincides with model-space only because the autocannon's `static_prop` root is at the origin and the offset is X-aligned. See section 11.
- The skinned autocannon also exposes **3 bones** with the expected names and rest positions: `static_prop` `(0,0,0)`, `barrel` `(35.933,0,0)`, `revolver` `(0,0,-2.2)`. Its model bounds equal the Source mesh bounds (`size (82.702, 8.690, 11.394)`, `center (24.851, -0.055, -0.793)`).
- **The orientation fix from the earlier visual check was wrong.** The diagnostic probe showed the correct VMDL `import_rotation` for Assimp-exported FBX is **`[-90, 0, -90]`**, not `[90, 0, 0]`. Both routes now use the corrected rotation; the pipeline defaults were updated.
- **The pipeline now emits bones/attachments** with `s1convert.py --mesh-format fbx-skinned --attach-mode source` (chosen route) or a no-skeleton fallback `--mesh-format fbx --attach-mode model`. The existing flat 510-model conversion remains the default and was revalidated after the axis fix (510/510, 0 errors).
- **Animations were not implemented in the task-25 spike** (the skinned FBX reported `AnimationCount=0`). All 71 present gun models carry Source sequences; task-27 added sequence export and live-verified `idle/shoot/load` on the autocannon — see section 10. (The “animations not exported” wording in sections 1 and 7 is superseded by that addendum.)
- `probe-run` removed its probe object after the run; the probe project is in `/tmp`, not committed.

## 2. Gun-model audit (V1 priority)

`tools/asset-pipeline/audit_gun_models.py` joined the generated `AceGunDatabase.csx` / `AceGunClassDatabase.csx` with MDL data and wrote [gun-model-fidelity.json](../../assets-src/manifests/gun-model-fidelity.json).

> **Update 2027-01-02:** the one missing gun model, `models/weapons/w_rocket_launcher.mdl`
> (84mm AT4), was extracted from the local GMod/HL2 VPKs and converted to
> `models/weapons/w_rocket_launcher.vmdl` (plus `w_rpg_sheet` material), replacing the
> RW61 fallback. The audit table and gap item 8 below are kept as the earlier record; see
> [playtest-fixes-2027-01-02.md](playtest-fixes-2027-01-02.md) for the new file and
> provenance note.

Aggregate:

| Measure | Value |
|---|---|
| Gun definitions | 86 |
| Unique model paths | 72 |
| Present in ACE repo | 71 |
| Missing model file | 1: `models/weapons/w_rocket_launcher.mdl` (84mmAT4) |
| Present models with `muzzle` attachment | **71/71** |
| Models with `muzzle2` (`longbarrel`) | 3: `machinegun_20mm_compact`, `machinegun_30mm_compact`, `machinegun_40mm_compact` |
| Bone counts | 1: 9 models; 2: 7; 3: 20; 5: 11; 7: 13; 11: 3; 13: 8 |
| Sequence sets (present models) | `idle,shoot,load` ×44; `idle,shoot` ×14; `idle,shoot,newmag` ×4; `idle` ×8; `Idle` ×1 |
| Models with animation clips | 3 local animations per model (not yet exported) |

Top 10 models selected for the V1 combat slice (classes the runtime probes use or will exercise first: AC, C, BAL/SBC, AL, SC, MG, HMG, HW, M, GL):

| Model | Gun IDs | Bones | Attachments | Sequences |
|---|---|---:|---|---|
| `models/autocannon/autocannon_20mm.mdl` (spike sample) | 20mmAC, 25mmAC | 3 | `muzzle@static_prop` | idle, shoot, load |
| `models/tankgun/tankgun_100mm.mdl` | 100mmC (current combat probe) | 3 | `muzzle@barrel` | idle, shoot, load |
| `models/tankgun_new/tankgun_100mm.mdl` | 100mmBAL, 100mmSBC | 5 | `muzzle@barrel` | idle, shoot, load |
| `models/tankgun/tankgun_al_100mm.mdl` | 100mmAL | 7 | `muzzle@static_prop` | idle, shoot, load |
| `models/tankgun/tankgun_short_75mm.mdl` | 75mmSC | 3 | `muzzle@barrel` | idle, shoot, load |
| `models/machinegun/machinegun_762mm.mdl` | 7.62mmMG, 7.92mmATR | 5 | `muzzle@static_prop` | idle, shoot, **newmag** |
| `models/machinegun/machinegun_30mm_compact.mdl` | 30mmHMG, 30mmHMGShort | 11 | `muzzle@barrel`, `muzzle2@barrel` | idle, shoot |
| `models/howitzer/howitzer_105mm.mdl` | 105mmHW | 7 | `muzzle@barrel` | idle, shoot, load |
| `models/mortar/mortar_120mm.mdl` | 120mmM | 1 | `muzzle@static_prop` | idle only |
| `models/launcher/40mmgl.mdl` | 40mmCL, 40mmGL, 60mmFGL | 2 | `muzzle@static_prop` | idle, shoot, load |

Notes:
- `tankgun_new/tankgun_100mm.mdl`, `howitzer_105mm.mdl` and `machinegun_762mm.mdl` export **three default bodypart meshes**; each is currently a separate FBX with the full skeleton. Merging skeletons or verifying what ModelDoc does with duplicate bone names is a follow-up for multi-mesh models.
- `launcher/40mmgl.mdl` (and `20mmgl` / compact autocannons) reference external HL2 materials (`prisonkitchen01`, `valvewheel001_skin2`); the VMDLs now remap those to the original sheets `launcher/launcher_sheet.vmat` and `autocannon/compact_sheet.vmat` (`tools/asset-pipeline/make_original_sheets.py`; see `assets-src/evidence/launcher-autocannon-textures.txt`). No Valve textures are shipped.
- The missing 84mmAT4 model is external content referenced by the gun data; it is not in the ACE repo.

### Consumers in ACE code

- **Muzzle position (critical):** `ArmoredCombatExtended/lua/entities/acf_gun/init.lua:322-336` sets `Gun.Muzzle = WorldToLocal(GetAttachment(LookupAttachment("muzzle")).Pos)`. For a class with `longbarrel`, when bodygroup `longbarrel.index` equals `longbarrel.submodel`, it re-reads the attachment named by `longbarrel.newpos` (HMG class: `muzzle2`; index 2, submodel 4). `init.lua:600-610` repeats this on bodygroup property change. `init.lua:993-1008` uses `LocalToWorld(self.Muzzle)` as the projectile origin and `GetForward()` as direction — **the attachment's rotation is not used for firing direction, only its position**.
- **Recoil/traverse:** KE recoil (`init.lua:848-855`) calls `ACE_KEShove(self, self:GetPos(), Dir, self.KERecoil*self.CurrentRecoil)` — it uses the gun origin, not the muzzle (the muzzle-position recoil lines are commented out). Visual recoil comes from the `shoot` sequence. ACE's `acf_gun` has no traverse loop; traverse is a tank/turret (post-V1 mobility) concern. The muzzle attachment's gameplay role is therefore the projectile/fire origin and the muzzle-flash effect position; its rotation is not used for firing direction.
- **Animations:** `lua/entities/acf_gun/cl_init.lua:17-18` does `LookupSequence("shoot")` and `LookupSequence("load")`; `cl_init.lua:60-83` plays them with `SetCycle`/`PlaybackRate` on fire/reload. Models whose sequence set is `idle,shoot,newmag` or `idle` simply lack one or both and ACE falls back to no close/fire animation accordingly.
- **Current S&box runtime gap:** `packages/ace/Assets/ace/combat/AceGun.csx:119-120` has a `[Property] MuzzleOffset` default `(60,0,0)` and line 196 fires from `WorldPosition + WorldRotation*MuzzleOffset`; `AceCombatTool.csx:149` uses the same offset for visuals. The per-gun muzzle offset from the model attachment is not consumed yet. The autocannon sample's true Source muzzle is `(66,0,0)`; the runtime should eventually read the attachment (or a generated per-gun offset) rather than the fixed 60.

## 3. Routes tested

### 3.1 Chosen: glTF skin → Assimp FBX → bone-parented VMDL attachments

`gltf_export.py` (new) writes one skinned glTF 2.0 file per default bodypart mesh:

- nodes for every Source bone (name, local translation, quaternion from the MDL bone `quaternion` field; parent/child hierarchy);
- a `skin` with all joints and inverse bind matrices computed from the Source bind pose; per-vertex `JOINTS_0`/`WEIGHTS_0` from the VVD (max 3, normalized, bone-count-0 → bone 0 weight 1);
- positions/normals/UVs in Source model space, one primitive per material, material names equal to the VMDL remap keys;
- no animation clips yet.

`assimp export model.gltf model.fbx` produces binary FBX (BSD-3-Clause tool, not redistributed). The intermediate glTF is deleted. The VMDL references the FBX and (with `--attach-mode source`) writes an `AttachmentList` whose entries use the Source attachment name, `parent_bone` (sanitized Source bone name), and Source bone-local `relative_origin`/`relative_angles`. Source attachments are parsed from the MDL 92-byte attachment records.

**Offline check:** the glTF → Assimp FBX for autocannon has 1906 faces, 3 bones, 1 material `autocannon_sheet`, bounds `(-16.5,-4.4,-6.49)..(66.2,4.29,4.9)` before engine import.

**Live result (probe run 2026-12-15 23:22, engine 26.12.15b):**

```
[AssetFidelity] skinned: BoneCount=3 AttachmentCount=1 AnimationCount=0
[AssetFidelity] skinned: bounds size=(82.702,8.69,11.394) center=(24.851,-0.055,-0.793)
[AssetFidelity] skinned: bone[0]='static_prop' bone[1]='barrel' bone[2]='revolver'
[AssetFidelity] skinned: boneWorld[barrel]=(35.933,-0,-0)
[AssetFidelity] skinned: boneWorld[revolver]=(0,-0,-2.2)
[AssetFidelity] skinned: Model.GetAttachment('muzzle') local=(66,0,0) world=(66,0,0)
[AssetFidelity] skinned: muzzle distance from expected (66,0,0) = 0
[AssetFidelity] ROUTE skinned: PASS (0 failures)
```

### 3.2 Working fallback: flat FBX + model-space AttachmentList

`s1convert.py --mesh-format fbx --attach-mode model` keeps the flat named-material OBJ→FBX geometry and writes attachments with `parent_bone = ""` and model-space origins composed through the Source bone hierarchy (`gltf_export.attachment_model_matrix`). It needs no skeleton and produced:

```
[AssetFidelity] flat: BoneCount=0 AttachmentCount=1 AnimationCount=0
[AssetFidelity] flat: bounds size=(82.702,8.69,11.394) center=(24.851,-0.055,-0.793)
[AssetFidelity] flat: Model.GetAttachment('muzzle') local=(66,0,0) world=(66,0,0)
[AssetFidelity] flat: muzzle distance from expected (66,0,0) = 0
[AssetFidelity] ROUTE flat: PASS (0 failures)
```

This covers games/entities that only need a static attachment point. It cannot animate a muzzle/bone or provide `SkinnedModelRenderer` bone transforms.

### 3.3 DMX — considered, not implemented

The current ModelDoc compiler's error list includes **DMX** as an accepted mesh format, and the reference community converter has a binary DMX writer (`DmeModel`/`DmeJoint`/`DmeVertexData`/`DmeFaceSet`) for its morph path. That writer depends on a Valve `Datamodel` library and the reference repo has **no licence file**, so it was not vendored. We did not write a DMX exporter for this spike. Because glTF→FBX already compiled with bones and attachments, DMX was deprioritised; it remains the fallback if a future ModelDoc regression rejects FBX skeletons or if glTF/FBX animation conversion fails.

### 3.4 SMD

Already proven rejected by this ModelDoc build in the Phase 0 asset task (`Supported types: FBX, DMX, OBJ, VOX`); not retried.

## 4. Axis fix and scale (important correction)

The earlier task-3 visual check used `import_rotation = [90, 0, 0]` because it made the shell casing stand up in the editor. That was a partial fix. The fidelity probe logged the engine's `Angles.ToRotation` basis maps and the actual compiled bounds/bone positions:

- `Angles(90,0,0)` maps (basis) `X→-Z, Y→Y, Z→X`. With the intrinsic Assimp-FBX import map the net engine coordinates under `[90,0,0]` were `(x,y,z)_source → (y,x,-z)` — a 90° yaw plus Z flip plus X/Y swap.
- Under `[90,0,0]` the autocannon engine bounds were `size=(8.690,82.702,11.394) center=(-0.055,24.851,0.793)`, and bone rest positions were `barrel (0,35.933,0)`, `revolver (0,0,2.2)` — not Source.
- `Angles(-90,0,-90)` maps `X→Z, Y→X, Z→Y`. This cancels the intrinsic cyclic map `(x,y,z)_raw → (z,x,y)`. Under **`[-90,0,-90]`** the engine bounds become exactly the Source mesh bounds, the bone rest positions match Source, and the muzzle attachment is `(66,0,0)`.

The pipeline default for `--mesh-format fbx` and `fbx-skinned` is now `import_rotation = [-90, 0, -90]`; an optional `--axis-fix pitch,yaw,roll` CLI flag exists for experiments. Scale remains `import_scale = 1.0` (no unit conversion needed). The modification path is **VMDL `RenderMeshFile.import_rotation`**, not baked geometry. Direct-OBJ mode (`--mesh-format obj`) is unvalidated and kept at its old value; it is not used by the FBX routes.

## 5. Engine APIs and script caveats (evidence from the probe)

| API | Result |
|---|---|
| `Model.BoneCount`, `Model.GetBoneName(i)`, `Model.GetBoneTransform(i)` | Work in `.csx`; skinned model returns 3 Source bone names and bind transforms. |
| `SkinnedModelRenderer.TryGetBoneTransform(name, out ...)` | Worked in the probe's `DescribeModel` using `out var`; returned world-space bone transforms `(0,0,0)`, `(35.933,0,0)`, `(0,0,-2.2)`. One application of the same `out var` pattern in a different helper triggered a Breen deferred-compile error (`ref and out arguments are supported only on method and local function calls`), so avoid `out` args in complex/helper expressions until understood. |
| `Model.Bounds` (`Size`, `Center`) | Works; used to prove the axis fix. |
| `Model.AttachmentCount` | Works; 1 for both autocannon variants. |
| `Model.GetAttachment(string)` | Works (returns `System.Nullable<Transform>`); for `muzzle` returned `(66,0,0)`. **Marked obsolete.** **Task-53 correction:** empirically this is the attachment's parent-bone-relative local transform (VMDL `relative_origin`), static, NOT model-space; autocannon only coincided because `static_prop` is at the origin with an X-aligned offset (see section 11; errors at rest: tankgun_100mm 35.25u, howitzer 120.2u, tankgun_new 24u, mg762 0.06u). |
| `ModelRenderer.GetAttachmentObject("muzzle")` | Compiled but returned **null** in both routes even though `AttachmentCount=1` and `Model.GetAttachment` works. Do not use it in runtime code without further investigation. |
| `Model.Attachments.All` | **Rejected by the script compiler:** `GetMember 'All' is unavailable on ModelAttachments for these arguments`. This is used in Precision Alignment's scripted attachment pick; that path likely fails if exercised. No script-verified replacement was tested here beyond `Model.GetAttachment`. |
| `SkinnedModelRenderer.GetAttachment(name, worldSpace)` | **Task-53: script-bound and live-verified.** `true` returns the animated world `Transform` (includes renderer world transform; follows barrel recoil); `false` returns the local animated transform. AceGun should use `true`; see section 11. |
| `renderer.WorldTransform.PointToWorld(localPosition)` | Used to convert the model-space attachment transform to world when the renderer is not at the origin (same pattern as Precision Alignment). |

The live transcript excerpt is saved at [assets-src/evidence/asset-fidelity-probe-live.txt](../../assets-src/evidence/asset-fidelity-probe-live.txt) and summarised in [asset-fidelity-evidence.json](../../assets-src/manifests/asset-fidelity-evidence.json) (raw scratch transcript: `/tmp/asset-fidelity-probe3.log`). The probe project is reproducible with `tools/asset-pipeline/make_probe_project.py` (section 8).

## 6. Pipeline changes

| File | Change |
|---|---|
| `tools/asset-pipeline/s1convert.py` | New `--mesh-format fbx-skinned` (glTF skin → Assimp FBX) and `--axis-fix pitch,yaw,roll` override; new `--attach-mode {auto,source,model,none}`; corrected default axis fix `[-90,0,-90]` for `fbx`/`fbx-skinned`; attachment export for bone-parented and model-space modes; manifest now records `skinned` and `attachment_names`. Existing flat 510-model default remains supported. |
| `tools/asset-pipeline/gltf_export.py` | New glTF 2.0 skinned-mesh writer (nodes/bones, skin, inverse bind matrices, weights/joints, material names, Source UVs/normals) plus `attachment_model_matrix` helper. |
| `tools/asset-pipeline/s1model.py` | Bone `quaternion` parsed from the MDL bone record; sequence count/offset and 212-byte `mstudioseqdesc_t` labels parsed (`idle`, `shoot`, `load`, `newmag`). |
| `tools/asset-pipeline/audit_gun_models.py` | New: joins gun DB/class DB with MDL attachments, bones, sequences; emits `assets-src/manifests/gun-model-fidelity.json`. |
| `tools/asset-pipeline/make_probe_project.py` + `tools/asset-pipeline/probes/AssetFidelityProbe.csx` | New: generate an isolated `/tmp` s&box project with skinned + flat variants and a play-mode component probe; no ACE/package edits needed. |
| `tools/asset-pipeline/README.md` | Updated route, commands, axis fix, live results and gaps. |
| `docs/reports/assets.md` | Corrections to the provisional axis-fix text, skeleton/attachment status and known gaps, pointing here. |

The 510-model default route was re-run after the default rotation change: **510/510, 639 FBX, 211 source materials + 49 fallbacks, 306 PNG, 0 failures, 111.1 s**, validator **0 errors / 0 warnings**, all 510 VMDLs carry `import_rotation = [-90.0, 0.0, -90.0]`. The 10 priority gun models were also converted with the skinned route: **10/10, 23,885 triangles, 13 materials, 0 failures**, skinned attachments emitted (`muzzle` for 10, plus `muzzle2` for `machinegun_30mm_compact`), validator clean.

**Sample staging:** the task write scope did not include `packages/ace/Assets`. The pre-existing sample in that package (`autocannon_20mm` flat, no attachment, old `[90,0,0]` rotation) therefore predates this fix. The current generated variants live in the probe project (`/tmp/asset-fidelity-probe`) and scratch outputs (`/tmp/asset-skin2`, `/tmp/asset-flat2`, `/tmp/asset-top10-skin`). The Lead/pipeline owner should copy the skinned sample (or regenerate with `s1convert.py`) and decide whether the ACE addon's runtime gun visual should adopt the skinned FBX now.

## 7. Gaps and next steps

1. **Animation clip export (next fidelity task).** Every present gun model has 2–4 Source sequences (`idle/shoot/load`, `idle/shoot`, `idle/shoot/newmag`, or `idle`). The skinned route currently has `AnimationCount=0`. Next: parse and export Source bone animation channels as glTF `animations` (Assimp → FBX), or implement a DMX animation writer; verify with a live probe that `Model.AnimationCount > 0`, `SkinnedModelRenderer.Sequence`/`Animation` APIs see `shoot`/`load`/`newmag`, and bone motion matches the expected Source pose (barrel recoil / load). `SkinnedModelRenderer` already exposes animation/sequence and bone-transform APIs in the engine XML, so the runtime side exists.
2. **Body groups / longbarrel.** Only default bodygroup model 0 is exported. The three compact HMG models need `muzzle` vs `muzzle2` selection driven by class `longbarrel` (index 2, submodel 4); export full `BodyGroupList` choices and test bodygroup switching and attachment re-resolution.
3. **Multi-mesh models.** `howitzer_105mm`, `machinegun_762mm`, `tankgun_new_100mm` export multiple bodypart FBXs each with the full skeleton; validate how ModelDoc merges duplicate bone names or merge default meshes into one skinned FBX with one skeleton.
4. **Non-root attachment parent resolution.** Attachment world placement was verified only on `muzzle` parented to root `static_prop` (autocannon). Most tank guns parent `muzzle` to `barrel`; verify that the skeleton bone transform is applied to the attachment in-engine, preferably with a barrel-parented model in a follow-up probe.
5. **Runtime integration.** Replace `AceGun.MuzzleOffset` hard-coded default `(60,0,0)` / `AceCombatTool`'s use with the per-gun attachment transform (or generated per-gun offsets). The autocannon's actual muzzle is `(66,0,0)`; other priority models have different offsets. Decide API: `Model.GetAttachment` (works but obsolete) vs `SkinnedModelRenderer.GetAttachment(name, worldspace)` (test it in scripts). ACE gameplay uses only the muzzle position; the entity forward defines the firing direction.
6. **Collision/hitboxes and LODs** remain unimplemented: `.phy`/Source hitboxes are not exported, and only LOD0 is read; model colliders must be authored or generated separately.
7. **Material and UV fidelity** remains approximate (VMT→complex shader, heuristic metalness; UV-V/normal-map convention not compared to GMod). Visual validation of the skinned model under play-mode lighting and a matching GMod reference screenshot is still to do.
8. **84mm AT4** lacked its source model (`models/weapons/w_rocket_launcher.mdl`); resolved
   2027-01-02 by packaging the converted GMod/HL2 base-game model and texture (see the
   update note above). `40mmgl` uses missing external HL2 materials and gets fallback VMATs.
9. **Direct OBJ mode** (`--mesh-format obj`) and the `--axis-fix` override are experimental and not part of the validated route.

## 8. Reproduce

```bash
cd sbox-ace
ACE_ROOT="../ArmoredCombatExtended"
PY=/tmp/venv-assets/bin/python      # venv with tools/asset-pipeline/requirements.txt
# Assimp CLI required for FBX conversion (/usr/bin/assimp)

# The chosen skinned route (now default [-90,0,-90], source attachments)
$PY tools/asset-pipeline/s1convert.py --ace-root "$ACE_ROOT" \
  --out /tmp/asset-skin --mesh-format fbx-skinned --attach-mode source \
  models/autocannon/autocannon_20mm.mdl
# Flat fallback with model-space attachments
$PY tools/asset-pipeline/s1convert.py --ace-root "$ACE_ROOT" \
  --out /tmp/asset-flatattr --mesh-format fbx --attach-mode model \
  models/autocannon/autocannon_20mm.mdl
# Gun audit
$PY tools/asset-pipeline/audit_gun_models.py --ace-root "$ACE_ROOT"

# Generate an isolated probe project and run the live probe (self-serve slot)
python3 tools/asset-pipeline/make_probe_project.py \
  --skinned-out /tmp/asset-skin --flat-out /tmp/asset-flatattr \
  --dest /tmp/asset-fidelity-probe
tools/dev/probe-run /tmp/asset-fidelity-probe --probe AssetFidelityProbe \
  --until '\[AssetFidelity\] RESULT' --wait 2 --timeout 600 \
  --log /tmp/asset-fidelity-probe.log
```

The generated project uses a minimal scene copied from the dev-smoke scene with the dev probe object removed; `probe-run` adds the `AssetFidelityProbe` component, plays, waits for `[AssetFidelity] RESULT`, stops, removes the component and leaves the editor warm (close with `tools/dev/editor-ctl close` when done).

## 9. Evidence summary

- Live probe (engine 26.12.15b, 2026-12-15 23:22): skinned and flat routes **PASS**, 0 failures; log lines quoted above; `AnimationCount=0` for both. Transcript excerpt: `assets-src/evidence/asset-fidelity-probe-live.txt`; summary: `assets-src/manifests/asset-fidelity-evidence.json`.
- Offline: 10 priority models skinned **10/10**, validator clean; full 510 default route re-run after axis fix **510/510**, validator clean; gun audit JSON written.
- Axis maps observed: `Angles(90,0,0)` = `X→-Z, Y→Y, Z→X` and `Angles(-90,0,-90)` = `X→Z, Y→X, Z→Y`. Correct final `import_rotation = [-90,0,-90]`.
- Known script/API restrictions recorded in section 5, including `ModelAttachments.All` rejection, `GetAttachmentObject` returning null, and the obsolete-but-working `Model.GetAttachment`; these are important inputs for the runtime integration and for Precision Alignment's scripted attachment picker.

---

## 10. Addendum — task-27: Source animation export, pre-rotation fix and ACE sample regeneration (2026-12-16)

**Status:** **PASS** — `autocannon_20mm` now carries `idle`/`shoot`/`load` sequences that ModelDoc imports and `SkinnedModelRenderer` plays in-engine with the Source motion; the corrected skinned sample is staged in `packages/ace/Assets/models/autocannon/`; the runtime ACE muzzle probe confirms the attachment-true branch. Top-10 priority models convert skinned with animations offline, validator clean.

### 10.1 Animation route

- **Decoder:** new `tools/asset-pipeline/s1anim.py` independently implements the Source studio animation structures: `mstudioanimdesc_t` (100 B), `mstudioseqdesc_t` (212 B), `mstudioanimsections_t`, primitive bone bases, and per-bone RLE/raw animation channels. It decodes the **primary animation of each sequence** into per-frame local bone positions and rotation quaternions. All 71 present gun models decoded: **181 clips / 8,557 frames**, no warnings (external anim blocks, delta clips and multi-blend sequences are not present in the current gun set; only the primary blend would be exported if they were).
- **Export:** `gltf_export.py` writes glTF 2.0 `animations` (one animation per sequence, translation + rotation channels targeting joint nodes; an explicit closing key gives duration `frames/fps`). `s1convert.py --mesh-format fbx-skinned` writes those clips into the FBX (only the first exported bodypart mesh for multi-mesh models), and emits a VMDL `AnimationList`. `--anim-channels varying` (default) keeps only channels whose values change and one constant fallback channel for a still clip; `--anim-channels all` keeps every bone's translation+rotation; `--no-animations` omits clips and the AnimationList.
- **ModelDoc requires explicit AnimFile entries.** FBX takes alone gave `Model.AnimationCount=0`. Adding a VMDL `AnimationList` with one `AnimFile` per clip (`name`, `source_filename = the FBX`, `take = N`, `looping`, `start_frame = -1`, `end_frame = -1`, `framerate = -1.0`) made the takes available as named sequences: `Model.AnimationCount=3`, `GetAnimationName(0..2) = idle, shoot, load`; the take index is the glTF animation order. This matches the schema seen in the engine's `citizen_animationlist*.vmdl_prefab` examples; the ModelDoc “Add Simple Animations” feature was not invoked from the GUI.
- **Runtime API:** `SkinnedModelRenderer.UseAnimGraph=false`, `PlaybackRate`, `Sequence.Name="shoot"`, `Sequence.Duration` (0.542 s), `Sequence.TimeNormalized` (settable; used for deterministic scrubbing), `Sequence.Time` all work in `.csx`. Scrub-based verification avoids frame-hitch noise in the first play-mode frames.

Autocannon source clips (from the MDL): `idle` 1 frame @30 fps (no motion), `shoot` 61 frames @120 fps (barrel recoils 8.02 units along −X; revolver spins 90° about X), `load` 61 frames @60 fps (barrel returns to rest). The same decoder produced the expected sequences for the top-10 models (`idle/shoot/load`, `idle/shoot`, `idle/shoot/newmag`, `idle`).

### 10.2 Pre-rotation bug and fix (important for any animated skinned model with non-zero `import_rotation`)

While the `shoot` take played, the animated skeleton was **yawed 90° relative to the rest pose**, even though the rest bounds/bones/attachment were exact:

| Variant (scrub at tn 0…1) | Rest | root max angle | barrel max delta | revolver max angle |
|---|---|---:|---:|---:|
| baseline: full channels, `import_rotation=[-90,0,-90]` | correct Source | **90.0°** | **50.817** | **180°** |
| same FBX, `import_rotation=[0,0,0]` | unrotated (wrong) | 0.02° | 8.02 | 90° |
| pre-rotated FBX, `import_rotation=[0,0,0]`, all channels | correct Source | 0.03° | 8.02 | 90° |
| pre-rotated FBX, `import_rotation=[0,0,0]`, varying channels | correct Source | 0.03° | 8.02 | 90° |

At baseline tn=0 the root basis was `(0,1,0)/(1,0,0)` vs rest `(1,0,0)/(0,0,1)`, and the barrel sat at `(0,35.93,0)` (world Y) instead of `(35.93,0,0)`; at tn=1 it was `(0,27.91,0)`. With `import_rotation=0` the animation was internally consistent with its (unrotated) rest, proving the VMDL `import_rotation` was applied to the rest skeleton but not to the take's root frame. Full transcripts: `assets-src/evidence/animation-orientation-diag.txt` (scratch `/tmp/asset-anim-diag2.log`); summary in `animation-fidelity-evidence.json`.

**Fix:** for the skinned route, bake the same `Angles(-90,0,-90)` correction into the glTF/FBX data as a global world-space pre-rotation (quaternion `(-0.5,-0.5,-0.5,0.5)`) and set the VMDL `import_rotation = [0,0,0]`. `write_gltf(pre_rotation=...)` rotates mesh positions/normals, root-bone bind transforms, inverse bind matrices and root animation channels; non-root local channels are unchanged. The flat route keeps `import_rotation = [-90,0,-90]`. At rest the corrected skinned model is again identical to Source — bounds `(82.702, 8.69, 11.394)` / center `(24.851, -0.055, -0.793)`, `muzzle` local/world `(66,0,0)` — and animations now move along the correct world axes.

### 10.3 Live animation proof

Engine 26.12.15b, pipeline output `/tmp/asset-skin-anim3` staged into `/tmp/asset-anim-final` (generated with `make_probe_project.py`), probe `AnimationFidelityProbe.csx`. Evidence: `assets-src/evidence/animation-fidelity-probe-live.txt`; summary `assets-src/manifests/animation-fidelity-evidence.json`; raw scratch log `/tmp/asset-anim-final.log`.

- Import: `Model.AnimationCount=3` → `idle`, `shoot`, `load`; `Sequence.Name='shoot'` readback `'shoot'`, `Duration=0.542`.
- Rest checks: bounds Source-exact; `Model.GetAttachment("muzzle")` local=world `(66,0,0)`; rest `barrelPos=(35.933,0,0)`, `revFwd=(1,0,0)`, `revLeft=(0,0,1)`, root at origin.
- Scrub of `shoot` (`TimeNormalized` at 0, 0.25, 0.5, 0.75, 1.0; root static at 0.03°; barrel along +X; revolver about X) compared with the Source clip:

| engine tn | engine seqTime | barrel delta / pos | Source ref frame | Source barrel delta | engine rev angle | Source rev angle |
|---:|---:|---|---:|---:|---:|---:|
| 0.00 | 0.000 | 0.00 / (35.93,0,0) | 0 | 0.000 | 0.03° | 0.00° |
| 0.25 | 0.135 | 1.344 / (34.59,0,0) | 16 | 1.285 | 3.20° | 2.61° |
| 0.50 | 0.271 | 4.539 / (31.39,0,0) | 32 | 4.438 | 37.41° | 35.74° |
| 0.75 | 0.406 | 7.349 / (28.58,0,0) | 49 | 7.399 | 80.25° | 81.03° |
| 1.00 | 0.542 | 8.020 / (27.91,0,0) | 60 | 8.020 | 90.00° | 90.00° |

  (Differences are sub-frame time-mapping/interpolation; root stays at origin with orientation unchanged.)
- Realtime playback (`PlaybackRate=1`, `TimeNormalized` reset to 0): 45 sampled frames over 2.445 s, max `TimeNormalized=0.998`; `barrelMaxDelta=8.02`, `revolverMaxAngle=90.0°`, `rootMaxAngle=0.03°`. Final summary: `failures=0 animations=3`; **`[AnimProbe] RESULT: PASS`**.
- This run was on the pipeline's default configuration (pre-rotation + `import_rotation=[0,0,0]` + `varying` channels + AnimationList), not a hand-patched model.

### 10.4 ACE sample regeneration and runtime verification

Replaced under the same ACE asset paths (write scope: `packages/ace/Assets/models/autocannon/**` and materials):

- `packages/ace/Assets/models/autocannon/autocannon_20mm.vmdl` — new skinned VMDL: `import_rotation=[0,0,0]`, `AttachmentList` `muzzle` parented to `static_prop` (relative origin `(66,0,0)`), `AnimationList` with `idle`/`shoot`/`load` AnimFile entries.
- `packages/ace/Assets/models/autocannon/autocannon_20mm_bp0_m0.fbx` — new pre-rotated skinned FBX (3 bones, 3 takes, 348,096 bytes).
- Removed stale `autocannon_20mm.vmdl_c`; no `.smd` files in the directory. Materials were hash-identical to the regenerated VMAT/PNGs so the existing files were kept unchanged.
- The old flat, no-attachment, `[90,0,0]` sample is gone, so existing `models/autocannon/autocannon_20mm.vmdl` consumers (AceGun, AceCombatTool, tests) now load the animated skinned model at rest and can play sequences via `SkinnedModelRenderer`.

**Runtime ACE verification — PASS (Damage task-28, engine 26.12.15b, 2026-12-16 00:37, clean reopen):** `AceMuzzleProbe` on the staged sample logged `HasMuzzleAttachment=True`, `PASS muzzle attachment origin used (autocannon (66,0,0) model-space)`, `lastMuzzle=66,0,4000 fromAttachment=True shotCount=1`, second shot increments, final PASS. AceGun's shipped composition (`Model.GetAttachment("muzzle")` → `renderer.GameObject.WorldTransform.PointToWorld(att.Position)`) takes the attachment-true branch on the corrected sample. **Task-53 correction (section 11):** `Model.GetAttachment` is bone-relative local, not model-space; that autocannon PASS worked because its `static_prop` root is at the origin with an X-aligned offset. For barrel-parented guns this path is wrong at rest and does not follow recoil — AceGun must switch to `SkinnedModelRenderer.GetAttachment("muzzle", true)`. Scratch transcript: `/tmp/probe-run-ace-20261216-003736.log`.

**Visual evidence / screenshot caveat:** `editor-ctl`/ACE `asset_thumbnail` on the staged compiled sample produced `assets-src/screenshots/autocannon_anim_sample_thumbnail.png` (rendered in the ACE editor from `models/autocannon/autocannon_20mm.vmdl`): the corrected skinned model renders with its texture intact. Damage's attempted **in-game** ACE camera screenshot (`docs/reports/screenshots/ace_muzzle_autocannon.png`) frames the player spawn + NavForge dialog, not the probe lane at z=4000, so it does not evidence orientation. Orientation is therefore evidenced numerically above (rest basis, scrub poses match Source, root static) and by the isolated probe project; a camera screenshot framing the runtime gun in ACE editor was not obtained with the available game camera. The earlier task-25 screenshots predate the axis correction and are not orientation evidence.

### 10.5 Top-10 priority models — offline batch prep and attachment parents

`--mesh-format fbx-skinned --attach-mode source` on all ten priority models: **10/10, failed 0, 23,885 triangles, 27 clips, 13 materials, 4.0 s**; `validate_output.py --fbx-materials` reports **0 errors / 0 warnings**. Output scratch `/tmp/asset-top10-anim`; per-model clip names in `animation-fidelity-evidence.json`.

| Model | Clips exported | Attachment parent(s) | Live status |
|---|---|---|---|
| `autocannon/autocannon_20mm` | idle, shoot, load | `muzzle@static_prop` | **live proof** (anim scrub/realtime, muzzle at (66,0,0), ACE AceMuzzleProbe) |
| `tankgun/tankgun_100mm` | idle, shoot, load | `muzzle@barrel` | offline; barrel-parent runtime check next |
| `tankgun_new/tankgun_100mm` | idle, shoot, load | `muzzle@barrel` | offline; 3 meshes |
| `tankgun/tankgun_al_100mm` | idle, shoot, load | `muzzle@static_prop` | offline |
| `tankgun/tankgun_short_75mm` | idle, shoot, load | `muzzle@barrel` | offline |
| `machinegun/machinegun_762mm` | idle, shoot, newmag | `muzzle@static_prop` | offline; 3 meshes; no `load` sequence |
| `machinegun/machinegun_30mm_compact` | idle, shoot | `muzzle@barrel`, `muzzle2@barrel` | offline; HMG `longbarrel` bodygroup needed for muzzle2 |
| `howitzer/howitzer_105mm` | idle, shoot, load | `muzzle@barrel` | offline; 3 meshes |
| `mortar/mortar_120mm` | idle | `muzzle@static_prop` | offline; single bone/idle only |
| `launcher/40mmgl` | idle, shoot, load | `muzzle@static_prop` | offline; 2 missing external HL2 materials (fallback VMATs) |

Decoded `shoot` motion relevant to barrel-parent attachments (max local travel from the Source clips): `tankgun_100mm` barrel 13.0u, `howitzer_105mm` barrel 11.5u (plus slider up to 28.4u), `tankgun_new/100mm` barrel 10.0u, `tankgun_short_75mm` barrel 9.8u. `machinegun_30mm_compact` parented `muzzle`/`muzzle2` to `barrel` but its only `shoot` motion is the `shells` bone rotating 40° (barrel static in the available clips), so it is a poor first barrel-parent test. `tankgun_100mm` (single mesh, 3 bones) is the primary candidate.

**`muzzle@barrel` verification plan:** build a probe project containing `tankgun_100mm` (and/or `howitzer_105mm`) via the same `make_probe_project.py` pipeline; in play mode at `shoot` scrub tn=0/0.5/1 log `SkinnedModelRenderer.GetAttachment("muzzle", true)` (the documented world-space API) and/or the attachment GameObject's world position. Expected for `muzzle@barrel` under `tankgun_100mm`: the muzzle world position translates with the barrel recoil (≈13.0 units along the barrel axis) while the root stays static; for `muzzle@static_prop` (autocannon, already proven) the muzzle should remain at `(66,0,0)`. `Model.GetAttachment("muzzle")` alone remains the rest model-space transform and should not be used for moving barrel parents. This test also determines whether runtime code should prefer `SkinnedModelRenderer.GetAttachment(name, worldspace)` over `Model.GetAttachment` for animated guns.

Also confirm multi-mesh models (`howitzer`, `machinegun_762mm`, `tankgun_new/100mm`) after ModelDoc merges their three FBXs: animations are emitted only on the first FBX; check `Model.AnimationCount`/playback and that the other two meshes skin with the shared skeleton during `shoot`.

### 10.6 Remaining gaps / next steps

1. **Barrel-parent attachment runtime probe** per plan above; `SkinnedModelRenderer.GetAttachment(name,worldspace)` remains script-untested.
2. **Bodygroups / HMG `muzzle2`**: only default model 0 is exported; ACE's longbarrel rule (class `longbarrel`, index 2/submodel 4) needs bodygroup export and runtime attachment selection. Same for weapon/turret variants.
3. **Multi-mesh animation merge**: verify ModelDoc behavior when several RenderMeshFiles with duplicate bone names and animation channels on the first file are merged; consider merging default meshes into one skinned FBX.
4. **Clip coverage limits:** only primary sequence blends; external `.ani` blocks skipped with warning; delta clips and root-motion clips not handled/tested; loop flags from sequence flags are emitted as AnimFile `looping` but not yet exercised in the gun set; no animation graph/fire-recoil integration in AceGun yet (Sequence.Name/PlaybackRate API is verified).
5. **ACE visual orientation screenshot** still not captured (game camera framing; see 10.4). The isolated probe gives numeric rest/scrub evidence; a dedicated editor/inspection camera would be needed for a visual frame.
6. Full 510-model run is still flat-geometry only; animations/skeleton coverage for non-gun static props is not needed, and bulk animation conversion for the remaining 61 present gun models (beyond top-10) is not batched yet.
7. Unchanged from section 7: collisions/hitboxes/PHY, LODs, morphs, V2 materials/UV checks, missing external materials, particles/sounds.

Items 1 and 3 above (barrel-parent runtime probe and multi-mesh animation) were executed in task-53 — see section 11.

### 10.7 Reproduce (task-27)

```bash
cd sbox-ace
ACE_ROOT="../ArmoredCombatExtended"
PY=/tmp/venv-assets/bin/python

# animated skinned sample (pre-rotation baked; AnimationList; varying channels default)
$PY tools/asset-pipeline/s1convert.py --ace-root "$ACE_ROOT" --out /tmp/asset-skin-anim \
  --mesh-format fbx-skinned --attach-mode source models/autocannon/autocannon_20mm.mdl
# flat fallback (existing route) for the probe project generator
$PY tools/asset-pipeline/s1convert.py --ace-root "$ACE_ROOT" --out /tmp/asset-flatattr \
  --mesh-format fbx --attach-mode model models/autocannon/autocannon_20mm.mdl
python3 tools/asset-pipeline/make_probe_project.py \
  --skinned-out /tmp/asset-skin-anim --flat-out /tmp/asset-flatattr \
  --dest /tmp/asset-anim-final --force
tools/dev/probe-run /tmp/asset-anim-final --probe AnimationFidelityProbe \
  --until '\[AnimProbe\] RESULT' --wait 2 --timeout 600 \
  --log /tmp/asset-anim-final.log

# top-10 skinned + animation offline batch
$PY tools/asset-pipeline/s1convert.py --ace-root "$ACE_ROOT" --out /tmp/asset-top10-anim \
  --manifest /tmp/asset-top10-anim/manifest.json \
  --mesh-format fbx-skinned --attach-mode source \
  models/autocannon/autocannon_20mm.mdl models/howitzer/howitzer_105mm.mdl \
  models/launcher/40mmgl.mdl models/machinegun/machinegun_30mm_compact.mdl \
  models/machinegun/machinegun_762mm.mdl models/mortar/mortar_120mm.mdl \
  models/tankgun/tankgun_100mm.mdl models/tankgun/tankgun_al_100mm.mdl \
  models/tankgun/tankgun_short_75mm.mdl models/tankgun_new/tankgun_100mm.mdl
$PY tools/asset-pipeline/validate_output.py --assets /tmp/asset-top10-anim \
  --manifest /tmp/asset-top10-anim/manifest.json --fbx-materials
```

The sample staged in `packages/ace/Assets` is the `/tmp/asset-skin-anim` output for `autocannon/autocannon_20mm.mdl` (VMDL+FBX copied; materials unchanged). `s1anim.read_clips` decoded all 71 present gun models with zero warnings.

---

## 11. Addendum — task-53: barrel-parent muzzle verification, API correction and merged multi-mesh FBX (2026-12-16)

**Status:** **PASS** — `tankgun_100mm` (muzzle parented to `barrel`) proves the muzzle follows recoil through `SkinnedModelRenderer.GetAttachment("muzzle", true)`; `Model.GetAttachment` is confirmed **bone-relative and static**, so the current AceGun path is wrong for non-autocannon guns; multi-bodypart models failed to play sequences until all default bodyparts were merged into a single skinned FBX (now the default), after which all four merged/controlled models animate.

Evidence: `assets-src/evidence/barrel-fidelity-probe-live.txt` (final probe), `assets-src/evidence/barrel-multimesh-isolation.txt` (pre-merge isolation), `assets-src/manifests/barrel-fidelity-evidence.json`; scratch transcripts `/tmp/asset-barrel-probe3.log`, `/tmp/asset-multimesh-probe.log`, `/tmp/asset-barrel-probe2.log`. Offline output `/tmp/asset-barrel-merged` (5 models, 13,266 tris, 11 materials, validator 0 errors/0 warnings with `--fbx-materials`).

### 11.1 API verdict (corrects sections 5 and 10)

| API | Empirical result (engine 26.12.15b, scripts) |
|---|---|
| `Model.GetAttachment("muzzle")` | Returns `Nullable<Transform>` = **parent-bone-relative local transform** (the VMDL `relative_origin`), **static** during sequences. Not model-space. Earlier reports inferred model-space from the autocannon, where `static_prop` is at the origin and the `(66,0,0)` offset is X-aligned, so local == model-space by coincidence. |
| `SkinnedModelRenderer.GetAttachment("muzzle", true)` | **Script-bound and live-verified.** Returns the animated **world** transform (includes the renderer's world transform): follows barrel recoil. |
| `SkinnedModelRenderer.GetAttachment("muzzle", false)` | Returns the animated **local** (renderer/model-space) transform. |
| `ModelRenderer.GetAttachmentObject("muzzle")` / `Model.Attachments.All` | Still `null` / rejected by Breen; not used. |

`Model.GetAttachment` rest errors observed across the five live models (returned bone-local vs true model-space rest muzzle):

| Model | Parent bone | Returned bone-local | True model-space rest | Error at rest |
|---|---|---|---:|---:|
| `autocannon_20mm` | `static_prop` | `(66, 0, 0)` | `(66, 0, 0)` | 0 (coincidence) |
| `tankgun_100mm` | `barrel` | `(138, 0, 0)` | `(173.25, -0.016, 0)` | **35.25u** |
| `howitzer_105mm` | `barrel` | `(64.992, 0, -3.385)` | `(0, -101.082, -1.084)` | **120.195u** |
| `machinegun_762mm` | `static_prop` | `(26.5, 0, 0)` | `(26.527, 0, -0.053)` | 0.059u |
| `tankgun_new_100mm` | `barrel` | `(0, -175, 0)` | bind `(-24, -175, 0)`; animated frame0 `(-0.003, -198.997, 0)` | 24.0u (bind) / 23.997u (frame0) |

The live probe also confirmed that `Model.GetAttachment` returns the same value at every scrub step and realtime frame (max local drift 0, max static-path world movement 0): it never follows animation.

### 11.2 Barrel-parent proof — `tankgun_100mm` (primary)

`muzzle` is parented to `barrel`; `shoot` is 62 frames @120 fps (engine duration 0.542 s). Source expected maximum muzzle travel is **13.036u** at 0-based source frame 11 (last frame index 61); the barrel travels along its axis X. Renderer at origin `(500, 0, 4000)`, identity rotation. `SkinnedModelRenderer.GetAttachment("muzzle", true)` at tn=0 returns `(673.25, -0.016, 4000)` = origin + true rest local `(173.25, -0.016, 0)`.

| Scrub `TimeNormalized` | seqTime (s) | world-space muzzle (world) | travel from tn=0 | `false` local |
|---:|---:|---|---:|---|
| 0.00 | 0.000 | `(673.25, -0.016, 4000)` | 0.000 | `(173.25, -0.016, 0)` |
| 0.05 | 0.027 | `(670.292, -0.016, 4000)` | 2.958 | `(170.292, -0.016, 0)` |
| 0.10 | 0.054 | `(666.202, -0.016, 4000)` | 7.048 | `(166.202, -0.016, 0)` |
| 0.15 | 0.081 | `(660.791, -0.016, 4000)` | **12.459** | `(160.791, -0.016, 0)` |
| 0.20 | 0.108 | `(660.925, -0.016, 4000)` | 12.325 | `(160.925, -0.016, 0)` |
| 0.25 | 0.135 | `(661.973, -0.016, 4000)` | 11.277 | `(161.973, -0.016, 0)` |
| 0.35 | 0.190 | `(665.706, -0.016, 4000)` | 7.544 | `(165.706, -0.016, 0)` |
| 0.50 | 0.271 | `(671.025, -0.016, 4000)` | 2.225 | `(171.025, -0.016, 0)` |
| 0.75 / 1.00 | 0.406 / 0.542 | `(673.25, -0.016, 4000)` | 0.000 | `(173.25, -0.016, 0)` |

The `barrel` bone travel (`TryGetBoneTransform("barrel")`) matches the muzzle travel at every step (max **12.459u**), confirming the muzzle is rigidly following the animated barrel parent. The 0.577u difference from the 13.036u Source peak is because the peak (engine tn≈0.18 for source frame 11) falls between the 0.15/0.20 scrub samples; the realtime pass saw a lower max of 5.384u (playback/reset timing in this run, still clear motion), so the probe's `max(world-space travel)` is the scrub maximum 12.459u, within the ±2u tolerance. The source animation returns to rest at the end, matching tn 0.75–1.00.

Meanwhile the AceGun-style path (`Model.GetAttachment("muzzle")` → `PointToWorld`) returns the constant bone-local `(138, 0, 0)`, so its "world" is `(638, 0, 4000)`: **35.25u behind the true rest muzzle**, and it stays there while the true muzzle moves ~12.5u and back. For tankgun_100mm, the static path's error is 35.25u at rest and ranges down to ~22.8u at the recoil peak — it neither starts at the muzzle nor tracks it.

Other models confirm the same API split:
- `autocannon_20mm` (control, muzzle@`static_prop`): world-space muzzle fixed at `(66, 0, 4000)` at every step; `barrel` probe bone moves 8.02u (shoot animation active); static path coincides (error 0).
- `howitzer_105mm` (muzzle@`barrel`): world-space muzzle from `(1000.003, -101.082, 3998.916)` at rest, peak travel **11.496u** at tn=0.05 (Source expected 11.508u at frame 5), returns to rest; `barrel` matches; static path is 120.195u off at rest and static.
- `tankgun_new_100mm` (muzzle@`barrel`): world-space rest at `(1999.997, -198.997, 4000)` = origin + effective frame0 local `(-0.003, -198.997, 0)`; max travel **9.9u** (Source expected 10.028u at frame 9), returns; static path is 23.997u off and static.
- `machinegun_762mm` (muzzle@`static_prop`): world-space muzzle fixed at `(1526.527, 0, 3999.947)`; `bolt` probe bone moves **1.916u** (expected 1.996u), confirming its merged animation plays; static path 0.059u off and static.

### 11.3 AceGun implication (reported to Lead/Damage; no ace/combat edits)

Current `packages/ace/Assets/ace/combat/AceGun.csx:305-327` `TryGetMuzzleAttachmentWorldPosition` does:

```csharp
var attachment = model.GetAttachment( "muzzle" );
worldPosition = renderer.GameObject.WorldTransform.PointToWorld( attachment.Value.Position );
```

For skeleton/skinned assets this is incorrect: it treats a bone-local static offset as model-space. **Recommended runtime behaviour:**

```csharp
ModelRenderer renderer = GetComponent<ModelRenderer>()
    ?? GetComponentInChildren<ModelRenderer>( true );
if ( renderer == null ) return false;
Model model = renderer.Model;
if ( model == null || !model.IsValid() || model.IsError ) return false;

// Preferred for skinned guns: animated world-space attachment (follows barrel recoil).
if ( renderer is SkinnedModelRenderer skinned )
{
    Transform? ws = skinned.GetAttachment( "muzzle", true );
    if ( ws.HasValue ) { worldPosition = ws.Value.Position; return true; }
    return false; // do not misuse Model.GetAttachment (bone-local) as model-space
}
// Flat/no-skeleton model-space attachments (parent_bone == "") only:
Transform? attachment = model.GetAttachment( "muzzle" );
if ( attachment == null ) return false;
worldPosition = renderer.GameObject.WorldTransform.PointToWorld( attachment.Value.Position );
return true;
```

- `AceMuzzleProbe`/entities currently add a plain `ModelRenderer`; to exercise the world-space path they need a `SkinnedModelRenderer` on the gun (it derives from `ModelRenderer`, so existing component lookups still find it; a runtime `as SkinnedModelRenderer` cast or `GetComponent<SkinnedModelRenderer>()` is needed for the world-space call).
- `SkinnedModelRenderer.GetAttachment(name, true)` also handles the rest pose correctly for every model (not just while animating).
- If a skinned model's world-space read returns null, falling back to `MuzzleOffset` is safer than using `Model.GetAttachment` as if model-space.
- For autocannon, switching to the world-space API returns the same position `(66,0,0)` at rest and remains static during shoot (muzzle parent=`static_prop`), so the existing AceMuzzleProbe behavior is preserved; for barrel-parented guns it now follows recoil.

### 11.4 Multi-mesh candidates: failure, fix, live verification

**Pre-merge failure (3 RenderMeshFiles per model, each FBX carrying the full skeleton):** every multi-mesh candidate reported `Sequence.Duration = 0` and never animated, both in the combined 5-renderer probe and **when loaded alone** (`barrel-multimesh-isolation.txt`): `howitzer_105mm`, `machinegun_762mm`, `tankgun_new_100mm` all `duration=0` after 4 attempts, while the single-mesh `tankgun_100mm` control in the same probe initialized at `0.542` and showed 11.277u barrel/muzzle travel at tn=0.25. The combined pre-merge probe had 13 failed checks, all on the three multi-mesh models. Root cause is structural to the multiple-RenderMeshFile/full-skeleton-FBX layout, not renderer count, ordering, lazy init or asset compile (AnimationCount=3 and correct bones/bounds on all).

**Fix:** for the `fbx-skinned` route, `s1convert.py` now merges all exported default bodyparts into **one skinned FBX per model** (one `RenderMeshFile`, one mesh containing all bodyparts and one skin/skeleton); `--no-merge-skinned-meshes` restores the old one-FBX-per-bodypart output. Single-bodypart models are unchanged (autocannon VMDL byte-identical). Multi-mesh conversions become: `howitzer_105mm` 3 FBXs→1, `machinegun_762mm` 3→1, `tankgun_new_100mm` 3→1. Offline: 5/5 models, 13,266 tris, 11 materials, validator `0 errors / 0 warnings --fbx-materials`. A merged-default rerun of the task-27 top-10 batch is also clean: **10/10, 23,885 tris, 13 materials, 10 FBXs total (one per model), 3.4 s, validator 0 errors/0 warnings** (`/tmp/asset-top10-merged`).

**Post-merge live proof (`/tmp/asset-barrel-probe3.log`, PASS 0 failures):** all sequences initialized on the first settle (attempts=0): durations `autocannon_20mm 0.542`, `tankgun_100mm 0.542`, `howitzer_105mm 3.375`, `machinegun_762mm 0.375`, `tankgun_new_100mm 0.542`. Combined bounds match Source exactly (sizeErr=0, centerErr=0) for every model; `MeshCount=1` for all (merged single FBX). Runtime `BoneCount`/names are ordered duplicate-free subsets of Source (ModelDoc culls unweighted/unreferenced bones):

| Model | Source bones | Runtime bones | Runtime bone names | MeshCount | Combined bounds |
|---|---:|---:|---|---:|---|
| `autocannon_20mm` | 3 | 3 | `static_prop,barrel,revolver` | 1 | exact |
| `tankgun_100mm` | 3 | 1 | `barrel` | 1 | exact |
| `howitzer_105mm` | 7 | 6 | `static_prop,barrel,slider,htch,glider,loadingtray1` (`loadingtray2` culled) | 1 | exact |
| `machinegun_762mm` | 5 | 5 | `static_prop,cover,flap,belt,bolt` | 1 | exact |
| `tankgun_new_100mm` | 5 | 1 | `barrel` (`static_prop` also culled in merged build) | 1 | exact |

With the sequences running, the animated probe bones move as expected (see table in 11.2): `howitzer` barrel/muzzle 11.496u, `tankgun_new` barrel/muzzle 9.9u, `machinegun_762mm` bolt 1.916u, `autocannon` barrel 8.02u, `tankgun_100mm` 12.459u. Thus the merged single skeleton is animating all geometry represented by the exact combined bounds (single model/one FBX; no duplicate or renamed bones). **Caveat:** this is numeric/model-level evidence (bounds + bone transforms + attachment transforms); per-mesh vertex skinning wasn't visually inspected.

### 11.5 Remaining gaps / follow-ups

1. **Bone culling:** ModelDoc silently drops some Source bones at runtime (see table); the attachment parent bones needed for these muzzles (`barrel`/`static_prop`) survive, but an attachment parented to a culled bone (e.g., `loadingtray2`, `breechblock`, `static_prop` on `tankgun_new`/`tankgun_100mm`) would fail to resolve. A `BoneMarkupList` / "Do Not Discard" or a cull-type setting in the VMDL can pin required bones; not implemented. The exact culling rule vs VVD weights is not fully understood (some weighted bones were culled).
2. **Constant-channel animation fidelity:** `--anim-channels varying` drops constant channels even when their value differs from bind (e.g., raw root rotations for howitzer/tankgun_new; `tankgun_new` barrel frame0 translation is `(-0.003,-23.997,0)` vs bind `(-24,0,0)`, giving effective muzzle frame0 `(-0.003,-198.997,0)`). Merge did not cause this; Source pose fidelity for these models needs a review (possibly keeping constant non-bind channels or a full-channel export) and should be checked against GMod. For tankgun_100mm/autocannon/mg762, effective rest/frame0 matches Source.
3. **HMG `muzzle2`/bodygroups** unchanged (only default bodygroup model 0; three compact HMG models need longbarrel bodygroup selection).
4. **Top-10 / wider batch with merged FBX:** task-27's top-10 evidence was pre-merge; the merged-default rerun is clean (10/10, 23,885 tris, 13 materials, 10 FBXs, validator 0 errors/0 warnings, 3.4 s; `/tmp/asset-top10-merged`). Multi-mesh visual confirmation and the remaining 61 gun models' animation batch remain.
5. Loop/root-motion/delta/external-ANI/multi-blend animation coverage unchanged from §10.6.
6. PHY collision/hitboxes, LODs, morphs, V2 materials, missing external materials (40mmgl), sounds/particles unchanged.

### 11.6 Reproduce (task-53)

```bash
cd sbox-ace
ACE_ROOT="../ArmoredCombatExtended"
PY=/tmp/venv-assets/bin/python
# merged-FBX default skinned conversion (the five task-53 models)
$PY tools/asset-pipeline/s1convert.py --ace-root "$ACE_ROOT" --out /tmp/asset-barrel-merged \
  --manifest /tmp/asset-barrel-merged/manifest.json --mesh-format fbx-skinned --attach-mode source \
  models/autocannon/autocannon_20mm.mdl models/tankgun/tankgun_100mm.mdl \
  models/howitzer/howitzer_105mm.mdl models/machinegun/machinegun_762mm.mdl \
  models/tankgun_new/tankgun_100mm.mdl
$PY tools/asset-pipeline/validate_output.py --assets /tmp/asset-barrel-merged \
  --manifest /tmp/asset-barrel-merged/manifest.json --fbx-materials
# live probe: stage the project assets from the merged output, then:
tools/dev/probe-run /tmp/asset-barrel-probe --probe BarrelFidelityProbe \
  --until '\[BarrelProbe\] RESULT' --wait 2 --timeout 600 \
  --log /tmp/asset-barrel-probe3.log
```
