# Phase 0 asset audit and conversion route

**Owner:** Assets · **Status:** Phase 0 baseline; superseded in places by the task-25 fidelity spike ([asset-fidelity.md](asset-fidelity.md)) · **Date:** 2026-12-15

This report answers P0-03/P0-11: what ACE's Source 1 assets are, where they came
from and under what licence, what the official GMod mount can do for us, and
how we convert the assets into a distributable s&box addon. It is based on the
actual ACE checkout and engine installation below, not on guesses.

| Input | Value |
|---|---|
| ACE reference checkout | `../ArmoredCombatExtended`, commit `58f39fe7e4fb4de27ec74e53cbb5a294e02c18ae` (2026-11-23) |
| Published ACE workshop item | `3333669763`, `gmpublisher.gma`, 1,485,558,062 bytes, 5800 entries |
| ACF-3 comparison checkout | `ACF-Team/ACF-3`, commit `63cd21e9057224bef8869b86c46cc84fd5216a78` (2026-11-20) |
| s&box | build `26.12.15a`, engine at `<sbox-install>` |
| GMod installation | `<steam-library>/steamapps/common/GarrysMod`; workshop content 734 items / 93 GB |

## Result at a glance

- **510 ACE models convert with no failures** to s&box ModelDoc (`510` VMDL,
  `639` binary FBX meshes) covering ~1.85 M triangles using default body-group
  choices. Mesh output is OBJ→**FBX via Assimp**; **the current ModelDoc build
  rejects `.smd`** (see the compile finding below).
- **The FBX sample compiles cleanly in ModelDoc** (build 26.12.15a at the
  time; later verified on 26.12.15b): both
  `models/autocannon/autocannon_20mm.vmdl` and
  `models/munitions/shell_casing.vmdl` returned `Success: true`, produced
  `.vmdl_c` files and logged no warnings.
- **Orientation correction (updated by task-25):** the first editor check used
  `import_rotation = [90, 0, 0]` because it made the shell casing stand up, but
  the task-25 numeric probe showed that rotation still left a 90° yaw/flip. The
  correct rotation for Assimp-exported FBX is **`import_rotation = [-90, 0, -90]`**;
  with it the autocannon mesh bounds and bone rest positions equal the Source
  data exactly. The pipeline now emits that. The old screenshots in
  `assets-src/screenshots/` predate the correction and are not orientation
  evidence; see [asset-fidelity.md](asset-fidelity.md).
- **211 source materials** convert to `VMAT` + `PNG`; missing-name fallbacks add
  49 neutral VMATs. The converter took 85 s for the full FBX set (the earlier
  SMD-only run took 68 s).
- The full converted output is **476 MB** (331 MB FBX, 145 MB materials).
  It must be generated, not committed; see
  [Output size and repository strategy](#output-size-and-repository-strategy).
- **Skeleton/attachments have an opt-in route now (task-25); animations and
  physics do not.** The default flat `fbx` output is still geometry-only, but
  `--mesh-format fbx-skinned` emits glTF skin/joints through Assimp to FBX and
  `--attach-mode source` adds bone-parented VMDL attachments. The live probe
  proved the autocannon with 3 bones and `muzzle` at `(66,0,0)`; a flat
  FBX + model-space `AttachmentList` fallback also works. Animations
  (Source sequences exist on every gun), bodygroups/`muzzle2`, PHY collision
  and hitboxes remain unimplemented. Details: [asset-fidelity.md](asset-fidelity.md).
- **49 material names (141 references, 98 models) are not in the ACE repo.**
  They are overwhelmingly standard HL2/CSS/GMod content (`valvewheel001_skin2`,
  `prisonkitchen01`, `eyeglass`, …), plus four placeholder names and six ACE
  VMTs with missing VTFs. They get fallback materials and need a decision (see
  [Missing material dependencies](#missing-material-dependencies)).
- **ACE and ACF-3 are both MIT.** 174 of the 510 ACE model companion sets are
  byte-identical to ACF-3 files; 8 more are partly identical. This is a strong
  provenance signal, not a per-file artist release. The MIT notices must be
  carried and ACE/ACF should be credited.
- **Sounds (2436 files, 710 MB) are not covered by the model pipeline and
  their provenance is unverified.** At least one commit credits an external
  author ("Surge's F-22 Betty Sounds"). Do not redistribute sounds until the
  ACE team confirms their licence.
- **GMod mount:** official, all features ✅ for GMod; it can be the development
  shortcut. The mount code reads `.mdl/.vvd/.vtx`, `.vmt/.vtf/.png`,
  `.wav/.mp3/.ogg` and `.bsp`, and indexes `.gma`/`.vpk` archives from the
  GMod app filesystem. It has **no `.pcf` particle support**, and its code does
  not mention Steam Workshop content — a live test is still required to know
  whether the subscribed ACE GMA is visible without copying it into GMod's
  `addons` folder.
- **Distribution route:** package converted models/materials (user decision
  #4). The conversion pipeline here does that; the GMod mount remains a
  development shortcut only.

## 1. Source asset audit

Inventory of the ACE checkout (`du`/`find`, 2026-12-15):

| Tree | Files | Bytes | Notes |
|---|---:|---:|---|
| `models/` | 2037 | 228,089,019 (~217 MiB) | 510 `.mdl`, 510 `.vvd`, 511 `.vtx`, 506 `.phy` |
| `materials/` | 858 | 542,701,703 (~518 MiB) | 451 `.vtf`, 364 `.vmt`, 43 `.png` |
| `sound/` | 2436 | 709,862,259 (~677 MiB) | 1422 `.wav`, 1014 `.mp3` |
| `particles/` | 6 | 244,651 | 6 `.pcf` |
| `lua/` | 465 | 3,123,624 | not an asset; code ported separately |
| **Total assets** | | **1,480,897,632 (~1.38 GiB)** | models + materials + sound + particles |

The published workshop GMA has the same models/materials/sounds counts
(`models` 2037, `materials` 858, `sound` 2436) and 456 Lua files instead of the
checkout's 465. So the repo and the published canary workshop item are
effectively the same asset set; the GMA does not contain extra missing
materials.

Model shape (parsed from the MDL headers):

- 508 MDL v48 and 2 MDL v44 — GMod-era Source 2013 models.
- **147 models carry the static-prop header flag (0x10)**; 363 are non-static. The converter applies the Source static-prop coordinate transform (y, −x, z) to those mesh vertices/normals, so this is the main orientation risk to check visually.
- Body parts per model: 372×1, 71×2, 41×3, 20×4, 6×10 (average 1.48).
  348 models have at least one attachment; 312 models have exactly one bone,
  99 have two. ACE's turrets/guns mostly use 1–13 bones for barrels/hatches and
  an attachment (e.g. `muzzle`).
- The 510 MDLs contain 1,395 texture entries; 1,233 resolve to VMT/VTF files
  inside the ACE `materials/` tree before conversion (per-material breakdown is
  in the conversion manifest).

Top model roots by file count: missiles 125, engines 80, fueltank 45, macc 35,
munitions 34, ammocrates 32, tankgun 26, bombs 17, golem 13, autocannon 12.
There are also loose models directly under `models/` (ammocrate sizes).

### What the conversion uses

`s1convert.py` exports a model's **default body-group state** (body part model
0) for every body part. That is the visual GMod shows before tool/entity code
sets body groups. It does not export alternate muzzle brakes, ammo magazines or
other selectable body groups yet. 639 meshes were produced from 510 models
because multi-body-part models (muzzlebrake, AmmoMag, etc.) contribute multiple
default meshes (some default choices are intentionally empty and skipped).

## 2. Provenance and licences

### Licences

- **ACE repository:** MIT, "Copyright (c) 2022 Mr Marty" (`LICENSE.md`);
  README says "ACE is open source under the MIT license". This is a code
  licence statement. It does not enumerate art assets or third-party artists.
- **ACF-3:** MIT, "Copyright (c) 2019 Stooberton" (`LICENSE`). ACE's README
  describes ACE as the direct successor to ACF-2, and ACE contains an embedded
  `lua/acf` tree.
- **Both projects' MIT texts require the copyright notice and permission
  notice to be included with copies or substantial portions.** Ship ACE's and
  ACF's licence texts and a credits/provenance file with the addon.
- **Third-party Source content is not MIT.** ACE models reference HL2, CSS and
  GMod materials that are not part of the ACE repo (see below). Those remain
  Valve/Facepunch content and must not be copied into a redistributable
  package without permission. The GMod mount can provide them only if each
  player owns/installs the relevant game content.
- **Artist contributions.** Git history shows models and sounds added with
  explicit external credit, e.g. `7c1831ee` "Add Huge B6 model. Thanks Golem",
  `265187c4` "Swapped out SAKR-10 rocket with Golem's model", `42c3cecc`
  "added Zaslin APS model & textures" (Agentgollem), and `1569af9c` "Added
  Surge's F-22 Betty Sounds". Model directories named `golem`, `kali`, `macc`,
  `mcace` are evidence of contributed content. Contributed models were added
  to the MIT-licensed repo, but the project has no per-file artist licence
  manifest in the repo. Before a public release, ask ACE-Project-Team /
  ACF-Team to confirm that repository assets are covered by the MIT licence
  and to provide credits for the named contributors.
- **Sound provenance is the weakest point.** 2436 files are spread across
  `acf_extra` (1166 files, 503 MB), `acf_new` (135, 83 MB), `acf_engines` (82,
  60 MB), `acf_other` (212, 25 MB), `ace_weapons` (802, 30 MB) and `weapons`
  (39, 9 MB). First-add authors: RDC 1209, Mr Marty 1103,
  RedDeadlyCreeper 38, and 86 files with no detected first-add commit. ACF-3
  shares **no** sound paths with ACE. Commit messages name external sources.
  Treat sounds as **not cleared for redistribution** until the ACE team
  confirms. This is out of the model/packaging approval scope for now.

### Mapping all 510 models

`assets-src/manifests/model-provenance.csv` has one row per model with:

- first git commit, author, date and subject for `models/**/*.mdl`;
- ACF-3 classification: **174 identical** companion sets, **8 partly
  identical/different**, **328 ACE-only**;
- conversion result: VMDL path, triangle count, attachments, and any missing
  material names.

First-add model authors: RDC 394, RedDeadlyCreeper 86 (RDC's earlier GitHub
name), Mr Marty 20, Agentgollem 6, KemGus 1, Matt 1, 2 not matched by the git
scan. This is authorship of repository additions, not necessarily original
artists.

Materials: 815 `.vmt`/`.vtf` files, 347 also present in ACF-3, 277 byte-identical.
`assets-src/manifests/material-provenance.csv` and `sound-provenance.csv`
contain the file-level rows; `assets-src/manifests/asset-audit.json` is the
summary.

### Missing material dependencies

The converter currently treats a missing material as a **neutral fallback
VMAT** (`materials/ace_missing/<sanitized name>.vmat`) and records it. Current
numbers: **49 unique missing names, 141 references, 98 of 510 models** affected
in the default-body-group export.

| Category | References | Examples |
|---|---:|---|
| HL2 props (`valvewheel001_skin2`, `prisonkitchen01`) | 100 | pipe valves, prison kitchen props |
| HL2/Episode/Combine/vehicle props | 20 | `eyeglass`, `powerbox001`, `scanner_sheet`, `borealis_vent001b`, `innerpod_sheet`, buggy seats |
| Weapon viewmodels/models | 12 | `v_hand_sheet`, `v_grenade` models, `w_sniper`, `viewfiender_mat` |
| ACE-local names not found in repo | 5 | `macc/9M317ME_Screws`, `models/weapon/*_mat`, `models/ace_logo/main` |
| Placeholders / unresolved local names | 4 | `no_material` (×3), `main` |

The ACE repo itself has six VMTs whose `$basetexture` VTF is absent
(`bgm_71e*`, `mim146`, `v_sniper/amr_scope`, `chairs_playerstart/gray.vmt`
referencing `editor/gray`). Models using them convert with the default texture.

**Options:** (a) require GMod/HL2/CSS mounted for these referenced materials
(dev and maybe runtime), (b) load only when available and show placeholders,
(c) replace the few external props with original/CC0 materials, or (d) get
explicit permission to package them. Recommendation: (b) for V1, with a
priority pass replacing the most visible missing props; do not ship Valve
textures.

## 3. Official GMod mount

Source inspected: `Facepunch/sbox-mounts` (pushed 2026-12-15), `SourceEngine`
project, and the installed `mounts/SourceEngine/package.local.source1.dll`.
The README table lists **Garry's Mod (`gmod`, Steam app 4000)** as ✅ for maps,
NPCs, weapons, models, animations, sounds and materials.

What the mount code shows:

- It indexes loose files and `.gma`/`.vpk` archives from the GMod app's
  filesystem (`ScanContent` in `SourceEngine/Code/Mounts/Source/Files.cs`).
  `GmaArchive` supports GMA versions 1–3; the ACE `gmpublisher.gma` is v3 and
  parses (5800 entries via sourcepp independently).
- Supported Source resource types: `.bsp`, `.mdl`, `.vmt`, `.vtf`, `.png`,
  `.raw`, `.wav`, `.mp3`, `.ogg`; model companions `.vvd` and `.dx90.vtx`/
  `.vtx` are required for a model to be offered. **No `.pcf` particle type.**
- GMod content sources include the base GMod filesystem and its `garrysmod`
  VPK. The code contains **no reference to Steam Workshop content**. The ACE
  GMA on this machine is at
  `~/.local/share/Steam/steamapps/workshop/content/4000/3333669763/gmpublisher.gma`
  (and the 93 GB library is on the other Steam library). Whether the S&box
  `GetFileSystem(4000)` exposes workshop content is **not proven by this
  code**. Older community guidance says subscribed GMod addons must have their
  `.gma` visible to the mount, and the usual workaround is to copy/extract the
  `.gma` into the GMod `garrysmod/addons` folder. That changes the GMod
  installation and is outside our scope without user/Lead approval. **Live
  check required: enable the mount, play in S&box, and try to spawn
  `models/autocannon/autocannon_20mm.mdl` (or check whether it appears in the
  asset browser).**
- `_legacy.bin` (old GMod workshop archive) is **not** handled by the GMA/VPK
  readers; only `.gma` and `.vpk` are recognised. ACE itself is a `.gma`, so
  it is the favourable case. Some other GMod addons on this machine
  (Precision Alignment, Multi-Parent, some old ball-socket tools) are
  `_legacy.bin` only; their assets will not appear through the mount.
- The mount converts Source content (MDL/VVD/VTX, VMT/VTF, WAV/MP3/OGG, BSP)
  at runtime into S&box resources; this is the development shortcut, not a
  packaging format.
- Pattern evidence: a downloaded workshop package installed on 2026-12-15
  (`playermodelports.cssgign`; log shows "Installing server package") ships
  converted assets in the engine's `download/assets/` store as
  `gmod_swat/css_gign.<hash>.vmdl` referencing an FBX and remapped VMAT/PNG
  files. This confirms the VMDL + FBX + VMAT/PNG pattern our pipeline targets,
  though it is not our conversion output.
- The mount is enabled globally in the engine config (`config/mounts.json`,
  `"gmod": {"Enabled": true}`), but the project `.sbproj` has `"Mounts": null`.
  The live test above still needs to confirm that this project session sees
  the GMod content.

**Development shortcut verdict:** acceptable for looking at ACE content
without waiting for conversion, subject to the live workshop-content check.
It is not the release route (user decision #4) and does not cover PCFs.

## 4. Conversion routes evaluated

**Compile finding (2026-12-15, build `26.12.15a`):** the first staged sample
used `.smd`. The ModelDoc compiler picked it up and **rejected SMD**:

```
models/autocannon/autocannon_20mm.vmdl:  [bp0_m0]: LoadModelFile( ".../autocannon_20mm_bp0_m0.smd" )
Failed: Unknown/unsupported geometry/model format in specified filename,
Supported types: FBX, DMX, OBJ, VOX
models/autocannon/autocannon_20mm.vmdl:  [bp0_m0]: Node 'bp0_m0' resolve failure
models/autocannon/autocannon_20mm.vmdl: describe failed
```

The materials from that run did compile (VMAT `_c` and generated VTEX files
were written). This contradicts the older ModelDoc FAQ that still lists SMD.
The pipeline was therefore changed to emit **binary FBX via the installed
Assimp CLI**: our writer emits a named-material OBJ and `assimp export`
converts it to FBX. The staged sample now uses `.fbx` and **both sample VMDLs
compile successfully** with `asset_compile` (see section 6).

| Route | Finding | Verdict |
|---|---|---|
| Official ModelDoc | The 26.12.15a compiler accepts **FBX, DMX, OBJ, VOX** for `RenderMeshFile` (SMD rejected with the message above). `EditorUtility.CreateModelFromMeshFile` still exists for mesh files. Docs still list SMD, so the engine is authoritative. | FBX is the target. |
| `resourcecompiler` CLI | Exists at `<engine>/bin/linuxsteamrt64/resourcecompiler`, but cannot resolve addon content outside an editor project: `Couldn't convert 'models/dev/cube.smd' to full content path for mod ''`; pointing `-game` at a scratch directory is rejected as "not a game root". | Not usable for offline validation; editor compile is the test path. |
| `cmg-divined/mdl-to-vmdl-converter` | Source 1 MDL→VMDL converter with SMD/DMX, bones, bodygroups, attachments, hitboxes, PHY, animations, VMT/VTF. Last push 2026-02-14, 10 stars, **no LICENSE file**, Windows Forms/.NET 10; release assets are source archives, no ready binary found. It writes SMD for normal meshes (which this engine now rejects) and DMX only when morphs exist. | Studied as reference; **not vendored** (no licence). |
| `subzerostudios.gmodassetimporter` library | s&box editor library, engine v29, 41 files/163 KB, Oct 2026, "Simple tool to import gmod models and materials (excluding playermodels)", toolbar button. Manifest hidden on sbox.watch; not verified/source-inspected. | Could be a manual fallback/UI helper. Not a reproducible build tool. |
| sbox.cool Model Importer | Web service with Source 1 MDL/VVD/VTX, VMDL "source1" pipeline; FBX/OBJ input, bulk up to 100 models. Third-party external service. | Not used (uploads, external dependency). |
| **This repo's pipeline** | Own Python MDL/VVD/VTX reader; OBJ writer → **Assimp** (`/usr/bin/assimp`, BSD-3-Clause tool, not redistributed) → binary FBX; own VMT/VTF→VMAT/PNG conversion. | **Selected.** Reproducible, auditable, works offline; adds one documented build-time tool. |

### Visual finding and axis fix (provisional editor check, 2026-12-15)

> **Corrected by the task-25 fidelity probe.** This section records the first
> editor-only pass, which guessed `import_rotation = [90, 0, 0]` because the
> shell casing appeared to stand up. The later numeric probe (bounds, bone rest
> transforms, attachment transforms; see
> [asset-fidelity.md](asset-fidelity.md)) showed the Assimp-FBX importer's
> intrinsic map is cyclic (raw `(x,y,z)` → engine `(z,x,y)`), so the correct
> `import_rotation` is **`[-90, 0, -90]`**. Under `[90,0,0]` the autocannon was
> still yawed 90° and Z-flipped (engine bounds were `8.690 × 82.702 × 11.394`).
> The screenshots from this pass demonstrate scale and textured materials but
> are **not** orientation evidence.

After compilation passed, I spawned `ModelRenderer` probes for both staged
VMDLs in the ACE editor's `testing_scene` and inspected editor views plus asset
thumbnails:

- **Scale:** no 2.54×/0.3937× error. The shell casing is ~25 Source units tall
  and the autocannon ~82 units long, matching their VVD bounds and plausible
  scene scale. `import_scale = 1.0` stays.
- **Materials/UVs:** both show their textures (gray sheet-metal autocannon,
  brass shell casing with seam/ring detail) and no fallback/default material.
  No visible missing faces, inverted culling (backfaces) or obvious UV stretch
  in these views. Exact UV V orientation versus GMod and the normal-map Y
  convention were not independently compared.
- **Console:** no warnings/errors for either model after compile.
- **Cleanup:** both probe objects were deleted, the scene was reloaded from
  disk (`HasUnsavedChanges: false`, no probe objects), and the editor camera
  was restored. Screenshots (provisional orientation) are in
  [assets-src/screenshots/](../../assets-src/screenshots/)
  (`autocannon_shell_fbx_editor.png`, `shell_casing_upright_after_axis_fix.png`).

## 5. The pipeline

Tool directory: `tools/asset-pipeline/`.

| File | Role |
|---|---|
| `s1model.py` | MDL/VVD/VTX parsing: header, bones, attachments, body parts/models/meshes, textures, VVD vertices, VTX triangle strips (v48/v49 layouts, case-insensitive companions). |
| `vmt.py` | KeyValues VMT parser (including `Patch` and tolerant `]` terminators), material/texture lookup, `complex` VMAT generation, VTF→PNG decoding. |
| `s1convert.py` | CLI: converts selected models or `--all`, resolves/writes materials, emits VMDL/FBX (default), VMAT/PNG and a JSON manifest. `--mesh-format obj` skips Assimp; `--mesh-format smd` exists only as a debug/reference path (current ModelDoc rejects SMD). |
| `validate_output.py` | Offline reference check: VMDL mesh references, material remaps, SMD/OBJ material names, VMAT textures. `--fbx-materials` additionally asks Assimp for FBX material names (slow). |
| `audit_assets.py` | Inventory, git-first-author, ACF-3 overlap, sound directories and conversion join → manifests in `assets-src/manifests/`. |
| `selftest.py` | Fast parser/unit checks against real ACE models plus staged-sample and FBX material-name checks. |
| `README.md` | Commands, requirements, format notes and known gaps. |

Build-time requirements: Python venv (`requirements.txt`) and the `assimp` CLI
for FBX conversion. Neither is shipped in the addon.

### Commands

See [the pipeline README](../../tools/asset-pipeline/README.md) for the venv
setup. The exact commands used for this report:

```bash
# from sbox-ace/, using a venv with tools/asset-pipeline/requirements.txt
ACE_ROOT="../ArmoredCombatExtended"

# Phase 0 sample, staged in the ACE addon for editor compile testing
python tools/asset-pipeline/s1convert.py --ace-root "$ACE_ROOT" \
  --out packages/ace/Assets --manifest /tmp/ace-sample-manifest.json \
  models/autocannon/autocannon_20mm.mdl models/munitions/shell_casing.mdl

# Full conversion (not committed); FBX is the default
python tools/asset-pipeline/s1convert.py --ace-root "$ACE_ROOT" \
  --out /tmp/ace-assets --manifest /tmp/ace-assets/manifest.json --all --quiet
python tools/asset-pipeline/validate_output.py \
  --assets /tmp/ace-assets --manifest /tmp/ace-assets/manifest.json
# optional detailed check for a sample:
python tools/asset-pipeline/validate_output.py \
  --assets /tmp/ace-assets --manifest /tmp/ace-assets/manifest.json --fbx-materials

# Provenance manifests
python tools/asset-pipeline/audit_assets.py --ace-root "$ACE_ROOT" \
  --acf-root /tmp/acf3 --manifest /tmp/ace-assets/manifest.json \
  --outdir assets-src/manifests
```

### Output layout and path conventions

The output root is an addon `Assets/` directory. Model paths keep their GMod
relative path:

```
Assets/models/autocannon/autocannon_20mm.vmdl
Assets/models/autocannon/autocannon_20mm_bp0_m0.fbx
Assets/materials/models/autocannon/autocannon_sheet.vmat
Assets/materials/models/autocannon/autocannon_sheet.png
Assets/materials/models/autocannon/autocannon_sheet_normal.png
```

Checked conventions (confirmed against the engine's generated VMDL examples
and by `validate_output.py`):

- `RenderMeshFile.filename` is relative to the `Assets` root:
  `models/autocannon/autocannon_20mm_bp0_m0.fbx`.
- `MaterialGroupList` remaps `from = "<material name>.vmat"` (the Source
  texture name, e.g. `autocannon_sheet.vmat`) to
  `to = "materials/models/autocannon/autocannon_sheet.vmat"` (asset-relative).
  Assimp preserves the OBJ `usemtl` material name into the FBX; the old SMD
  `triangles` material names used the same convention.
- VMAT `TextureColor`/`TextureNormal`/… are asset-relative paths with the
  `materials/` prefix, e.g. `materials/models/autocannon/autocannon_sheet.png`.
  Engine defaults (`materials/default/default_*.tga`) exist in the engine's
  `core/materials/default` tree.
- **No `AttachmentList` is written in FBX mode yet.** The OBJ→FBX route has no
  skeleton; attachments are deferred (see known gaps). Source attachment data
  is still parsed and its count is recorded in the audit JSON.
- Names are sanitised for asset identifiers (invalid character → `_`, leading
  digits prefixed, duplicates suffixed); collisions are rare in the default
  export.

### Output size and repository strategy

- Full output: **476 MB** — 510 VMDL + 639 FBX (331 MB) + 260 VMAT + 306 PNG
  (145 MB total materials) + manifest. The previous SMD output was 632 MB;
  FBX is smaller and is accepted by the engine.
- Do **not** commit the full generated tree. Options for release: generate it
  in CI/build into `packages/ace/Assets`, or attach it as a release artifact /
  Git-LFS if a source checkout must include it. Future size reductions:
  fewer decimal places, vertex dedup, omitting unused body-group variants, or
  a native DMX/glTF→FBX skeleton path.
- The repo keeps only the scripts, manifests and the small Phase 0 sample
  (2 models + 2 materials, 9 committed source files plus editor-generated
  `.meta` files; ~1.6 MB): the autocannon and shell-casing files already
  present under `packages/ace/Assets/`.
- Raw ACE source (1.4 GiB) stays outside the repo; provenance is pinned by
  commit hash and the generated manifest.

## 6. Validation evidence

Offline (2026-12-15):

| Check | Result |
|---|---|
| Parse all 510 MDL + VVD + VTX | 510/510 converted, 0 failures (both v44 and v48; mixed-case companion names e.g. `aim9m.mdl` / `AIM9M.vvd` handled) |
| Geometry sanity | Default-body-group triangle counts match VTX data for sampled models; bounds lie inside MDL hulls (hull includes non-default body groups) |
| Full conversion to FBX (corrected axis fix) | Re-run after task-25: 510 VMDL + 639 FBX + 260 VMAT + 306 PNG, 0 failures, 111.1 s; all 510 VMDLs carry `import_rotation = [-90,0,-90]`; validator 0 errors; 476 MB |
| `validate_output.py` on full FBX output | 510 VMDL, 639 meshes, 260 VMAT checked; **0 errors, 0 warnings** |
| Assimp material names | `assimp info` reports the source material names (`autocannon_sheet`, `round_shell`); `validate_output.py --fbx-materials` over **all 639 FBX** confirms every FBX material name has a VMDL remap (0 errors) |
| Missing-material report | 49 unique names, 141 refs, 98 models; six ACE VMTs have missing VTFs |
| VTF conversion | Sampled 512×512 DXT5 `round_shell.vtf` decoded to a valid PNG via no_vtf; all 306 referenced PNGs written |
| Stage sample | `models/autocannon/autocannon_20mm.{vmdl,fbx}` and `models/munitions/shell_casing.{vmdl,fbx}` plus `materials/models/{autocannon,ammo}/*` are in `packages/ace/Assets` |
| Self-test (`selftest.py`) | Passes: triangle counts/bounds, static-prop flag, VMT edge cases, all MDL headers + companions, staged sample paths, FBX material names |
| Editor asset compile, SMD attempt | **Failed as expected:** materials compiled, VMDL rejected because SMD is unsupported (error quoted in section 4) |
| Editor asset compile, FBX | **Passed (2026-12-15 17:36).** After reopening the ACE editor, `asset_compile` returned `Success: true` for `models/autocannon/autocannon_20mm.vmdl` and `models/munitions/shell_casing.vmdl`, producing `autocannon_20mm.vmdl_c` (38,106 B) and `shell_casing.vmdl_c` (6,988 B). `read_console` filtered for either name returned no warnings/errors. |
| Editor visual check | **Provisional pass (edit mode)** with `import_rotation = [90,0,0]`; textured and scaled correctly. That rotation was later superseded by `[-90,0,-90]` after the task-25 bounds/bone probe; the screenshots are not orientation evidence. |
| Play-mode / in-game visual check | **Not done.** The editor view is the visual evidence so far; physics, lighting in play mode and material behaviour under gameplay lighting are untested. |
| GMod mount live test | **Not done.** Needs a permission-approved session with a spawn attempt for the mounted ACE model and a check of workshop GMA visibility |

The GMod mount and ModelDoc import support (FBX/DMX/OBJ/VOX, no direct MDL)
were confirmed from the installed engine/addon sources and the live compiler
output; the `resourcecompiler` CLI limitation is reproduced locally.

## 7. What is not done / known gaps

1. **Live validation covers one model.** The task-25 probe verified the
   autocannon (bounds, all 3 bones, `muzzle` attachment at 66,0,0) under the
   corrected `import_rotation = [-90,0,-90]`; the full 510-model flat batch was
   regenerated offline with that rotation and validates cleanly, but is not
   live-compiled per model. UV-V orientation, normal-map convention, winding on
   asymmetric meshes and gameplay-lighting materials are still unverified.
2. **Skeleton/attachments are opt-in, not the default.** The flat OBJ→FBX
   route remains geometry-only by default. `--mesh-format fbx-skinned` (glTF
   skin/joints→Assimp FBX) and `--attach-mode source` now emit bones and
   bone-parented VMDL attachments; the live probe passed for the autocannon,
   and a flat FBX + model-space `AttachmentList` fallback also passed. See
   [asset-fidelity.md](asset-fidelity.md). Multi-mesh gun models and non-root
   attachment parents are not yet live-probed.
3. **Body groups.** Only default model 0 per body part is exported. ACE tool /
   entity code must later select variants (muzzle brakes, ammo magazines) or
   the pipeline must export all choices with a BodyGroupList. This affects
   cosmetic/functional variants, not the default appearance.
4. **Collision and hitboxes.** `.phy` (506 files) and Source hitboxes are not
   exported. S&box gameplay needs colliders (BoxCollider/convex hulls) per
   component; model colliders can be generated separately (ModelDoc
   CreateModelFromMeshFile or PHY conversion) later. This is important for ACE
   armor/turret usage but does not block a visual compile test.
5. **Animations/sequences** are not exported. ACE radar antenna spin uses a
   model sequence in GMod (`0d855721` average) and every present gun model has
   Source sequences (`idle/shoot/load`, `idle/shoot`, `idle/shoot/newmag` or
   `idle`). The skinned route carries the skeleton but reports
   `AnimationCount=0`; animation clips can be exported next as glTF animations
   through Assimp/ FBX (or DMX) for S&box's animation system.
6. **Morphs/flexes** are not exported. ACE models appear to be mechanical
   props; not currently a blocker.
7. **VMT→PBR is approximate.** `complex` has no Source equivalent of
   `$envmap`, `$phong*`, proxies; we map base/normal/roughness and use a
   heuristic metalness. Plan a visual pass with representative materials and
   possibly a custom shader for metals/translucency.
8. **Missing materials** (external HL2/CSS/GMod content) – 98 models affected.
   Fallback materials are visibly wrong. Decide how to source/replace them.
9. **Particles.** Six `.pcf` files are not mountable by the GMod mount and not
   part of the converter; recreate in s&box (VPFX) for muzzle flashes,
   explosions, flares, impacts, rocket motors.
10. **Sounds.** Not converted; licensing unresolved. S&box supports WAV/MP3/OGG
   via Source mount, but packaging needs a separate conversion/ownership pass.
11. **GMod ACE-specific dupes/spawner** are out of scope (user decision #5).
12. **Size/performance**: 476 MB source output; 1.85 M triangles across all
    default models. Per-model triangle counts are in the manifest. The heaviest
    models may need LODs or decimation for gameplay; LOD1+ are ignored by the
    current exporter. S&box model compilation time and runtime memory are not
    measured yet.

## 8. Recommended next steps

1. **Lead:** reopen `packages/ace` and compile
   `models/autocannon/autocannon_20mm.vmdl` (FBX version); report compile
   diagnostics. Then stage a scene/prefab with the autocannon and the shell
   casing, verify materials/scale/orientation in Play mode and take a
   screenshot. This validates the whole route end-to-end.
2. **Assets follow-up (after compile):** fix any compile/visual issues; then
   implement the skeleton-bearing route so attachments/bones/animations are
   available (glTF→FBX via Assimp is the shortest likely path; a native DMX
   writer is the fallback). After that add body-group export, collision
   generation (PHY or convex-box per mesh) and LOD/decimation options.
3. **Lead/Assets:** decide the V1 subset of models (weapons, ammo, armor
   plates, guns, radar, ammo crates) and generate only those into the ACE
   addon; keep the full list as a build target for later phases. ACE V1 no
   mobility excludes engines/fuel/wheels from the first package.
4. **User/Lead:** ask ACE-Project-Team (and ACF-Team for the shared assets) to
   confirm that repository art is MIT-covered and to supply credits; ask about
   the sounds separately. Do not redistribute sounds until answered. Add the
   MIT notices + credits to the addon.
5. **User/Lead:** decide policy for missing HL2/CSS/GMod materials
   (require mounts vs. replace them). Recommended: require mounts for V1 and
   replace the visible props with original assets over time.
6. **Lead:** run the GMod mount live test (and consider copying the ACE GMA to
   the GMod `addons` folder only with user approval) to confirm the dev
   shortcut; document exact steps in the report afterward.
7. **Assets:** optionally add a wrapper build script and a curated model list
   for the release; add the sample compile/visual evidence and new findings to
   this report once available.

## Appendix A — Sample compilable content currently staged

| File | Size |
|---|---:|
| `packages/ace/Assets/models/autocannon/autocannon_20mm.vmdl` | 1.2 KB |
| `packages/ace/Assets/models/autocannon/autocannon_20mm_bp0_m0.fbx` | 353 KB |
| `packages/ace/Assets/models/munitions/shell_casing.vmdl` | 1.2 KB |
| `packages/ace/Assets/models/munitions/shell_casing_bp0_m0.fbx` | 56 KB |
| `packages/ace/Assets/materials/models/autocannon/autocannon_sheet.vmat` | 1.1 KB |
| `packages/ace/Assets/materials/models/autocannon/autocannon_sheet.png` | 367 KB |
| `packages/ace/Assets/materials/models/autocannon/autocannon_sheet_normal.png` | 375 KB |
| `packages/ace/Assets/materials/models/ammo/round_shell.vmat` | 1.1 KB |
| `packages/ace/Assets/materials/models/ammo/round_shell.png` | 178 KB |

These two models together contain 2,134 triangles and two materials. The Source
files have one attachment (`muzzle`) and three bones, but those are **not** in
the staged FBX/VMDL yet (the sample baked here is the flat Phase 0 export and
its `import_rotation` is the superseded `[90,0,0]`; the task-25 probe generated
corrected skinned/flat variants with attachments outside this package — see the
Addendum). Editor-generated `.meta` files for these assets (and ignored compiled
`_c` caches) are also present after the first asset scan.

The current scratch copy of the full FBX manifest (re-run with the corrected
`import_rotation = [-90,0,-90]`) is `/tmp/asset-final-all/manifest.json`.

## Appendix B — Manifest files

Generated into `assets-src/manifests/` (committed, small; raw source assets are
not):

| File | Contents |
|---|---|
| `asset-audit.json` | Counts, bytes, git authors, ACF-3 status, sound folders, conversion summary |
| `model-provenance.csv` | One row per model: provenance + ACF status + conversion result + missing materials |
| `material-provenance.csv` | One row per `.vmt`/`.vtf` with author and ACF-3 status |
| `sound-provenance.csv` | One row per sound file with folder, author, first commit and ACF presence |
| `gun-model-fidelity.json` | 72 unique gun models: gun IDs/classes, bones, attachments, sequences, priority list (task-25) |
| `asset-fidelity-evidence.json` | Live probe + offline conversion results for task-25 |

The full conversion manifest (including a per-material list of converted
textures and flags) is generated beside the output; the current scratch copy
is `/tmp/asset-final-all/manifest.json`. Live probe transcript excerpt:
`assets-src/evidence/asset-fidelity-probe-live.txt`.

## Addendum — T5-ASSET-1 asset fidelity spike (2026-12-15 late)

Full report: [asset-fidelity.md](asset-fidelity.md).

- **Live probe PASS (engine 26.12.15b).** A pipeline-generated standalone probe
  project proved `autocannon_20mm` with an opt-in skinned route
  (`--mesh-format fbx-skinned --attach-mode source`): ModelDoc imported the
  glTF→Assimp FBX skeleton (`BoneCount=3`: `static_prop`, `barrel`, `revolver`)
  and the bone-parented `muzzle` attachment. `Model.GetAttachment("muzzle")`
  returned local/world `(66,0,0)`, matching the Source value, and the model
  bounds matched Source (`82.702 × 8.690 × 11.394`). A flat FBX with
  model-space attachments (`--attach-mode model`) also PASSED with
  `BoneCount=0`. The probe project is generated outside the repo with
  `tools/asset-pipeline/make_probe_project.py`; no ACE package files were
  edited.
- **Axis fix corrected to `import_rotation = [-90, 0, -90]`.** The provisional
  `[90, 0, 0]` value in the main report only made the shell casing look upright;
  the compiled autocannon was still yawed/flipped (bounds
  `8.690 × 82.702 × 11.394`). The probe's basis-map logging and Source-vs-engine
  bounds/bone comparison show the FBX importer's intrinsic cyclic map is
  cancelled by `[-90,0,-90]`. The pipeline default was updated; the 510-model
  flat route was re-run offline (**510/510, 0 failures**, validator clean) with
  that rotation.
- **All 71 present gun models have a `muzzle` attachment and Source sequences**
  (86 gun definitions → 72 unique models; one model, the 84mm AT4
  `models/weapons/w_rocket_launcher.mdl`, is absent from the repo). Three
  compact HMG models also have `muzzle2` for ACE's `longbarrel` bodygroup rule.
  *(Update 2027-01-02: the missing 84mm model was extracted from the local
  GMod/HL2 VPKs and converted to `models/weapons/w_rocket_launcher.vmdl` with its
  `w_rpg_sheet` material; the RW61 fallback map is gone. See
  `docs/reports/playtest-fixes-2027-01-02.md`.)*
  The top-10 priority set converts skinned offline (10/10). At task-25 time the
  skinned FBX reported `AnimationCount=0` and sequence/audio handling was not
  done; **task-27 added animation export and live-verified `idle/shoot/load`**
  (see the task-27 follow-up below and section 10 of
  [asset-fidelity.md](asset-fidelity.md)).
- **Script API findings for runtime work:** `Model.Attachments.All` is rejected
  by the Breen script compiler; `Model.GetAttachment(string)` works (obsolete API,
  returns `Transform?`); `ModelRenderer.GetAttachmentObject("muzzle")` compiled but
  returned null in both routes; `Model.Bounds`, bone names/rest transforms and
  `SkinnedModelRenderer.TryGetBoneTransform` work. See section 5 of the fidelity
  report for the evidence and caveats.
- **Existing `packages/ace/Assets` sample is stale.** It is the flat,
  no-attachment autocannon with the old `[90,0,0]` rotation (the fidelity task's
  write scope excluded `packages/ace`). The Lead/pipeline owner should regenerate
  or copy the skinned sample and decide when the runtime adopts attachment-based
  muzzle positions instead of `AceGun.MuzzleOffset` default `(60,0,0)`.

### Task-27 follow-up (2026-12-16) — animation export, pre-rotation fix, ACE sample replaced

Full details: [asset-fidelity.md](asset-fidelity.md) section 10;
evidence summary `assets-src/manifests/animation-fidelity-evidence.json`.

- **Animation live PASS.** Source sequences decode (`s1anim.py`: 181 clips /
  8,557 frames across the 71 present gun models) and export as glTF animation
  channels → Assimp FBX takes → VMDL `AnimationList`/`AnimFile` entries. In the
  pipeline-generated probe project, the staged autocannon reports
  `Model.AnimationCount=3` (`idle`, `shoot`, `load`); scrubbing `shoot` gives a
  static root (0.03°), barrel recoil 0→8.02 along +X and revolver 0→90°,
  matching the Source frames; realtime playback (45 frames/2.445 s) reaches
  barrel 8.02 / revolver 90°; `RESULT: PASS`, 0 failures.
- **Pre-rotation fix for animated skinned FBX.** With VMDL
  `import_rotation=[-90,0,-90]` the rest pose was correct but sequence playback
  was yawed 90° (root max angle 90°, barrel max delta 50.8, revolver 180°). The
  skinned route now bakes the same correction into the FBX/glTF data
  (pre-rotation quaternion `(-0.5,-0.5,-0.5,0.5)`) and uses
  `import_rotation=[0,0,0]`; the flat route keeps `[-90,0,-90]`.
- **ACE sample replaced at the same paths** (task-27 write scope):
  `packages/ace/Assets/models/autocannon/autocannon_20mm.vmdl` — skinned VMDL
  with `muzzle` parented to `static_prop`, `AnimationList` idle/shoot/load,
  `import_rotation=[0,0,0]` — and
  `models/autocannon/autocannon_20mm_bp0_m0.fbx` (pre-rotated skinned FBX,
  3 bones/takes). Stale `vmdl_c` removed, no `.smd`; materials unchanged.
- **Runtime verification (Damage task-28, 00:37):** `AceMuzzleProbe` rerun on
  the corrected sample, clean reopen → `HasMuzzleAttachment=True`,
  `PASS muzzle attachment origin used (autocannon (66,0,0) model-space)`,
  `lastMuzzle=66,0,4000 fromAttachment=True shotCount=1`, second shot
  increments, final PASS. The attachment-true branch is live; the
  `MuzzleOffset` fallback is no longer used for this sample.
- **Top-10 skinned+animation offline batch:** 10/10, 23,885 triangles,
  27 clips, 13 materials, 4.0 s, validator 0 errors/0 warnings
  (`/tmp/asset-top10-anim`). Per-model clip lists and `muzzle@barrel`
  verification plan are in section 10.5 of the fidelity report.
- **Caveat:** the ACE camera screenshot attempt (`docs/reports/screenshots/ace_muzzle_autocannon.png`)
  frames the player spawn + NavForge dialog, not the z=4000 probe lane, so it is
  not orientation evidence; orientation is proven by the rest/scrub/realtime
  numeric probe. Remaining gaps: barrel-parent runtime attachment probe,
  bodygroups/`muzzle2`, multi-mesh animation merge verification, full-batch
  animation conversion, and variants/loops/root motion.
