# assets-src

The raw Source 1 / GMod assets are **not** stored in this repository (1.48 GB).
`assets-src/` holds generated, committed provenance and conversion manifests:

- `manifests/asset-audit.json` — counts, sizes, authors, ACF-3 overlap, sound
  folders and conversion summary;
- `manifests/model-provenance.csv` — one row per ACE model (510 rows);
- `manifests/material-provenance.csv` — one row per `.vmt`/`.vtf`;
- `manifests/sound-provenance.csv` — one row per sound file;
- `manifests/mobility-assets.json` — mobility runtime asset map (114 engine
  defs → model + engine-loop `.sound` event + pitch; 151 gearboxes; 50 fuel tank
  sizes; supporting seat/pod models) plus the engine-loop conversion state and
  the current `Ace{Engine,Gearbox,FuelTank}Data.csx` cross-check; rendered
  report: `../docs/reports/mobility-assets.md`;
- `../tools/asset-pipeline/` — the converter, auditor, validator and self-test;
- `../docs/reports/assets.md` — the Phase 0 asset report.

The source of truth is the ACE reference checkout, pinned at commit
`58f39fe7e4fb4de27ec74e53cbb5a294e02c18ae`:

- repo: `ACE-Project-Team/ArmoredCombatExtended` (MIT © 2022 Mr Marty)
- local read-only reference path during Phase 0:
  `../ArmoredCombatExtended`
- published workshop item inspected: `3333669763` (canary GMA)

Provenance comparison used `ACF-Team/ACF-3` at commit
`63cd21e9057224bef8869b86c46cc84fd5216a78` (MIT © 2019 Stooberton).

Regenerate the manifests and converted assets with the commands in
[the pipeline README](../tools/asset-pipeline/README.md). The converted V1
assets the addon currently uses are committed under
`packages/ace/Assets/models/`, `packages/ace/Assets/materials/` and
`packages/ace/Assets/sounds/` (~480 MB of VMDL/FBX/VMAT/PNG/audio sources);
S&box's compiled `*_c` caches and `.sbox/` are editor-generated and
git-ignored. (The earlier 632 MB SMD output is rejected by the engine.) The
raw ACE Source 1 checkout remains outside this repository.

Editor visual-check screenshots are in `screenshots/` (not shipped content).
`manifests/gun-model-fidelity.json` and `manifests/asset-fidelity-evidence.json`
are the task-25 gun/bone/attachment audit and live-probe results;
`manifests/animation-fidelity-evidence.json` plus the `evidence/` transcript
excerpts (`asset-fidelity-probe-live.txt`, `animation-fidelity-probe-live.txt`,
`animation-orientation-diag.txt`) record the task-27 animation/pre-rotation
results. `manifests/barrel-fidelity-evidence.json` and the
`evidence/barrel-fidelity-probe-live.txt` / `barrel-multimesh-isolation.txt`
excerpts record task-53's barrel-parent muzzle proof, the `Model.GetAttachment`
bone-local API correction, and the multi-mesh merged-FBX fix. See
[docs/reports/asset-fidelity.md](../docs/reports/asset-fidelity.md) (section 11)
and [docs/reports/assets.md](../docs/reports/assets.md) for the reports and gaps.

ACE-only follow-up (2026-12-16, task-53 follow-up): `manifests/gun-batch-conversion.json`
plus `evidence/gun-batch-conversion.txt` record the full 71-present-gun batch
(merged skinned FBX default), the 71-model `--bodygroups` batch and the
`--materials-v2` runs; `evidence/bodygroup-format.txt` documents the
BodyGroupList/import_filter format for the compact HMG longbarrel + `muzzle2`
export; `evidence/bodygroup-probe-live.txt` and `evidence/v2-material-probe-live.txt`
record the live probe results; `evidence/v2-material-conversion.txt` records the
V2 material feature outputs. See `docs/reports/asset-fidelity.md` section 12 and
`docs/reports/assets.md` (ACE-only follow-up).
