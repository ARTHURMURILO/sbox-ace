# QA sweep — full live regression matrix (task-30)

Date: 2026-12-16 00:36–01:55 (-03:00), engine **S&box 26.12.15b**
(`.version` 49636345402, build-pr, 15/12/2026 20:13:21).
Runner: `tools/dev/probe-run` (self-serve, host-only editor play; sequential runs).
Repo state: sweep started at HEAD `0a31cc9`, ended at `2e39472` (Lead committed the harness
fix below mid-sweep). Package sources were current at each run; the three integration stages
were rebuilt at 01:38 before their runs.

## Verdict summary

- **10 ACE suites + `ace_combat_dupe` PASS; `AceSelfTest` PASSES in isolation, 0 product
  failures.** `AceSelfTest` fails only when run alongside ACE's auto-start probes in the
  package testing scene (10 count assertions polluted by those probes); it **PASSES in
  isolation** (new `qa_ace_self` stage). No product regression found. Tool-package results
  were removed with the 2026-12-16 ACE-only cleanup.
- **1 skipped:** `ace_sync` two-client proof (see Skip justification).
- **Harness regression found and fixed** (see below): `probe-run --probe` added objects after
  the editor started, which `play_start` did not load; the sweep had also removed the saved
  `ProbeRun_*` objects that used to mask this. Fixed in `tools/dev/probe-run` (editor relaunch
  after scene changes), verified across all `--probe` suites.

## Matrix

| # | Suite / marker | Verdict | Transcript (`/tmp/qa-sweep/…`) | Notes |
|---|---|---|---|---|
| 1 | ACE `AceCombatSelfTest` (`[ACECombatProbe]`) | **PASS** | `ace-auto.log` | auto-start object; ran with AceContraptionSelfTest |
| 2 | ACE `AceCombatDepthSelfTest` (`[ACECombatDepthProbe]`) | **PASS** | `ace-depth.log` | added via fixed `--probe` (relaunch verified) |
| 3 | ACE `AceCombatToolProbe` | **PASS** | `ace-combat-tool.log` | ready via `--probe` |
| 4 | ACE `AceArmorToolProbe` | **PASS** | `ace-armor-tool.log` | ready via `--probe` |
| 5 | ACE `AcePointsProbe` | **PASS** | `ace-points.log` | points 24.7 = armor 0.1 + firepower 24.6 |
| 6 | ACE `AceContraptionSelfTest` | **PASS** | `ace-auto.log` | auto-start object |
| 7 | ACE `AceSpawnProbe` | **PASS** | `ace-spawn.log` | ready via `--probe` |
| 8 | ACE `AceGunDataProbe` | **PASS** | `ace-gundata.log` | ready via `--probe` |
| 9 | ACE `AceMuzzleProbe` | **PASS** | `ace-muzzle.log` | ready via `--probe`; muzzle `66,0,4000 fromAttachment=True` |
| 10 | ACE `AceSelfTest` | **FAIL in shared scene → PASS isolated** | `ace-selftest.log` (shared), `ace-selftest-isolated.log` (isolated) | shared-scene 10 count failures are interference from auto probes; isolated PASS. Owner: ACE test-scene isolation / Lead+Core; no product change needed |
| 11 | Integration `ace_combat_dupe` | **PASS** | `ace-combat-dupe.log` | current ACE sources (apex rebuilt 01:38); resolves earlier 20:56 timing formality |
| 12 | `ace_sync` two-client | **SKIP** | — | reason below |

Notes on transcripts: benign engine stack traces (`Texture.GetPixels` / `ReadPixels` readback
warnings from screenshots/HUD) appear in several transcripts; they are not probe failures.
All `FAIL`/`FAULT`/`Exception when calling` lines were checked per transcript. Engine version
in every run: 26.12.15b.

## Harness finding and fix (owner: Integration; committed as `2e39472`)

**Symptom.** After commit `5560281` ("per-project lock + ProbeRun sweep"), `probe-run --probe X`
runs produced no `X` lines: only the saved package scene objects ran. The same happened with a
manually added object.

**Root cause (verified live).** S&box plays the scene as loaded when the editor starts. Objects
created/removed through MCP after launch are written by `save_scene`, but `play_start` does not
include them; `close_scene` + `open_scene` does not refresh the play scene either. Evidence:
`QA_TempDepth` was present in the editor (`find_game_objects`) and in
`packages/ace/Assets/scenes/testing_scene.scene`, yet absent from the play `scene_tree` and from
the console; after closing and relaunching the editor (same scene file) it ran and
`[ACECombatDepthProbe] PASS (HE falloff/…)` appeared. Before the sweep, leftover saved
`ProbeRun_*` objects in the testing scenes masked this; `5560281` cleaned two of them, and the
sweep deletes the rest before play, exposing the bug.

**Fix in `tools/dev/probe-run`.** Track whether the scene was modified (sweep deleted a
`ProbeRun_*` object and/or a `--probe` object was added). After saving, **close and relaunch the
editor**, wait for ready, re-read the console cursor, and re-find the temp probe by name before
`play_start`. Logs `probe-run: scene changed (sweep/probe); relaunching editor so play loads it`
and `relaunching editor pid …`. `--reopen`, cleanup, screenshots and transcripts are otherwise
unchanged. Cost: one extra editor launch (~80 s) when a temp probe or sweep is involved.
Verified by all `--probe` suites above. (A `--probe` run without the fix produced the empty
transcript `ace-depth-final.log`; not a suite verdict.)

`tools/dev/probe-run` change was committed by the Lead as `2e39472`
("probe-run: relaunch editor after adding temp probe (MCP objects not in play scene)").

**Side effects / cleanup.** The sweep removed leftover `ProbeRun_*` objects at run time from
`packages/ace/Assets/scenes/testing_scene.scene` (AceCombatToolProbe). That file was restored
to HEAD after the sweep; future `probe-run` runs sweep + relaunch as needed. (The leftover
`ProbeRun_AceEwProbe`/`ProbeRun_AceCombatDepthSelfTest` object was removed from the scene in the
2026-12-16 cleanup.)

**Test-isolation stage added.** `tests/integration/projects/qa_ace_self` +
`tests/integration/stages/qa_ace_self.json` (ACE scripts `ace/**` + `tests/**`, clean scene
`Map` + `AceSelfTest` only; no auto probes) → `it_qa_ace_self.sbproj`. Used for the isolated
AceSelfTest verdict; 0 package edits.

## Per-suite verbatim verdict lines

### ACE (all in `packages/ace`, via probe-run; auto tests run concurrently on every run)

```
00:38:23 [Generic] Info: [ACECombatProbe] PASS (gun setup, AP penetration, double penetration, ricochet, HE detonation, kill, cleanup)
00:38:24 [Generic] Info: [ACE] AceContraptionSelfTest: PASS (weld, parent, cycle, isolate, split, merge, filter, physical-parent, ACE entities)
01:13:56 [Generic] Info: [ACECombatDepthProbe] PASS (HE falloff/exactly-once, spall rear damage, ERA neighbor, DU cook-off, HEAT RHA, HEAT ERA, APFSDS, APHE fuse, cleanup)
01:15:41 [Generic] Info: [ACE] AceCombatToolProbe: PASS (spawn plate+gun, AP fire, HE switch, reload, access/empty denial, cleanup)
01:17:17 [Generic] Info: [ACE] AceArmorToolProbe: PASS (ensure on plain prop, apply RHA/Cer, readback, access/unknown-material denial, cleanup)
01:18:47 [Generic] Info: [ACE] AcePointsProbe: PASS (plate+gun contraption priced, breakdown sums, within limits, cleanup)
01:20:15 [Generic] Info: [ACE] AceSpawnProbe: PASS (host spawn, component presence, ownership, limits, allowlist, cleanup)
01:21:43 [Generic] Info: [ACE] AceGunDataProbe: PASS (86 guns, 16 classes, 100mmC fields, derived ammo rules, adapter)
01:23:13 [Generic] Info: [AceMuzzleProbe] PASS (muzzle origin path + recoil surface)
```

AcePoints extra lines: `AcePointsProbe: points 24.7 (armor 0.1 + firepower 24.6) mass 1440kg`;
gun line 24.6 pts, armor line 0.1 pts. AceMuzzleProbe: `PASS muzzle attachment origin used
(autocannon (66,0,0) model-space)`, `lastMuzzle=66,0,4000 fromAttachment=True shotCount=1`.

**AceSelfTest — shared ACE testing scene: FAIL (test interference, not product):**

```
01:24:42 [ACE] AceSelfTest: FAIL world count 5, expected 2
01:24:42 [ACE] AceSelfTest: FAIL added events 5, expected 2
01:24:42 [ACE] AceSelfTest: FAIL changed events 31, expected 1
01:24:42 [ACE] AceSelfTest: FAIL last change label was 'shot-resolved'
01:24:43 [ACE] AceSelfTest: FAIL world count after disable 4, expected 1
01:24:43 [ACE] AceSelfTest: FAIL removed events 4, expected 1
01:24:44 [ACE] AceSelfTest: FAIL world count after re-enable 5, expected 2
01:24:44 [ACE] AceSelfTest: FAIL added events after re-enable 10, expected 3
01:24:44 [ACE] AceSelfTest: FAIL world count after destroy 2, expected 0
01:24:44 [ACE] AceSelfTest: FAIL removed events after destroy 9, expected 3
01:24:44 [Generic] Error: [ACE] AceSelfTest: FAILED with 10 failed check(s)
```

Cause: `AceContraptionSelfTest` + `ACECombatProbe` are auto-start objects in the same scene and
were concurrently creating ACE entities and firing (`shot-resolved` change event), so the
world/event counts are polluted. **Isolated run (`qa_ace_self` stage):**

```
01:50:59 [Generic] Info: [ACE] AceSelfTest: PASS (lifecycle, registry, change/disable/enable/destroy)
```

### Integration stages (host-only; rebuilt 01:38 from current sources)

```
[ACECombatDupe] first shot: fired=True outcome=penetrated target=ItAceCombatDupePlate damage=81.631 penetrated=True health 1023.423 -> 941.792 ammo=6
[ACECombatDupe] pasted armor: material='RHA' health=941.792/1023.423 armour=48.006/50 destroyed=False
[ACECombatDupe] pasted gun: id='100mmC' round='AP' ammo=6/10
[ACECombatDupe] second shot: fired=True target=ItAceCombatDupePlate damage=81.631 health 941.792 -> 860.16 ammo=5
[ACECombatDupe] PASS (spawn -> AP shot -> AD3 capture/sanitize/paste -> verify armor+gun+world+graph -> fire pasted -> cleanup)
```

## Failures / follow-ups with owners

1. **`AceSelfTest` in the shared ACE testing scene — 10 false failures (owner: ACE test-scene
   isolation; Lead/Core).** Auto-start `AceContraptionSelfTest` + `ACECombatProbe` run in the
   same scene and pollute entity/event counts. Product PASS in isolation (`qa_ace_self` stage):
   `[ACE] AceSelfTest: PASS (lifecycle, registry, change/disable/enable/destroy)`. Fix options:
   keep `AceSelfTest` on a clean scene (like `qa_ace_self`), or move auto probes out of the
   startup scene for self-test runs. No ACE runtime code change indicated.
2. **`ace_sync` two-client — SKIPPED this sweep.** Self-serve `probe-run` is single-editor/
   host-only; `ace_sync` needs a manual network host + spawned local client
   (`network_start_hosting` + `network_spawn_instance`) plus reading `<engine>/logs/sbox.log`.
   The task allows a skip when no dedicated slot window/memory budget is available; this sweep
   ran under slot contention and needed the editor for many sequential suites. Last verified PASS
   was 21:56 (`docs/reports/integration.md`); ACE sources have changed since (muzzle/points/etc.)
   — a fresh two-client run in a dedicated window is the remaining follow-up (Lead).
3. **Harness bug (fixed; owner Integration; committed `2e39472`).** See the harness section.
   The package testing scene swept during the run was restored to HEAD afterwards, so no
   package files remain modified by QA.

## Repro / housekeeping

- All transcripts: `/tmp/qa-sweep/*.log` (full console; header line contains project, pid and
  args). Successful-run log names used in the matrix are stable; ignore the earlier diagnostic
  `ace-depth2.log`, `ace-depth-final.log`, `ace-qareopen.log`; the matrix `ace-depth.log` is
  the clean relaunch-fixed run. `ace-selftest.log` is the shared-scene failure;
  `ace-selftest-isolated.log` is the isolated pass.
- `tools/dev/probe-run` now relaunches the editor when a `--probe` object is added or a
  leftover `ProbeRun_*` object is swept; plan ~80 s extra per such run.
- New QA-only stage: `tests/integration/stages/qa_ace_self.json` +
  `tests/integration/projects/qa_ace_self/` (clean AceSelfTest scene).
- No product code was edited by this sweep; no commits were made by Integration. Lead
  committed the probe-run fix (`2e39472`); the docs/screenshots/QA stage above are uncommitted.
