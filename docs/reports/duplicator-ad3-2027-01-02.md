# Second Advanced Duplicator 3 build (A R II O N, Workshop 3859110213) and ACE

Date: 2027-01-02. Engine: 26.12.26. Base: `d712a53`. Status: investigated, live-verified
with a new integration stage (`it_ace_new_dupe`); **no ACE runtime code change was needed**.
Both Advanced Duplicator 3 Workshop builds are supported; keep the old one documented too.
Evidence: [`logs/ace_new_dupe_pass.log`](logs/ace_new_dupe_pass.log).

## Why this was checked

The ACE port's dupe support (crates keeping ammo/capacity, guns/racks keeping linked stores
and fuse config, armor/internal health and mobility links surviving, legacy crate restore)
was built and verified against roo's Advanced Duplicator 3 (`3848112733`, tool id
`advdupe3`, saves in `advdupe3/`). A second, independently written Workshop item uses the
same title, Advanced Duplicator 3, by A R II O N (`3859110213`, tool id `advdupe`, saves in
`advdupe/`). It is more recently updated and the author added it to their ACE game preset
(replacing the old build there), so the question was whether ACE still duplicates correctly
and whether both builds can be kept.

## The two Workshop items

| | Old build | New build |
|---|---|---|
| Workshop id | [`3848112733`](https://steamcommunity.com/sharedfiles/filedetails/?id=3848112733) | [`3859110213`](https://steamcommunity.com/sharedfiles/filedetails/?id=3859110213) |
| Author | roo | A R II O N |
| Page | [old page](https://steamcommunity.com/sharedfiles/filedetails/?id=3848112733) | [new page](https://steamcommunity.com/sharedfiles/filedetails/?id=3859110213) |
| Posted (page time) | 29 Nov 2026 | 19 Dec 2026 |
| Updated (page time) | 19 Dec 2026 @ 7:27pm | 2 Jan 2027 @ 6:12am |
| Size / files | 421.165 KB, 30 files | 524.284 KB, 11 files |
| Change notes | 19 | 16 (latest note: v0.4.4 beta; page description still says v0.4.2) |
| Subscribers / favourites | 903 / 34 | 78 / 7 |
| Required items | none | SliceTool (`3864011940`) + Make Spherical (`3863167487`) |
| Tool class / id / title | `AdvDupe3Tool` / `advdupe3` / "Advanced Dupe 3" | `AdvancedDuplicatorTool` / `advdupe` / "Advanced Duplicator 3" |
| Scripts folder | `advdupe3/` | `tools/advdupe/` |
| Data / save folder | `advdupe3/` (`.dupe.json` with `AdvDupe3`, `Info`, `Origin`, `Dupe`) | `advdupe/` (`.advdupe` JSON with `Format`, `Stats`, `DupeJson`) |
| Capture/paste path | AD3's own `DupeCapture` / `DupeValidator` / `DupePaste` | `DuplicationData.CreateFromObjects`; `.advdupe` wraps the stock `DuplicationData` JSON; own progressive `AdvDupePasteSplit` / `PasteBatch` (>= 8 objects) or stock `DuplicatorSpawner` (small dupes) |
| Extras | GMod AdvDupe2/AdvDupe1 import (codecs 1-5 + legacy), AdvDupe2 export, area copy, spawner, auto-save, limits | own dupe window with previews/tags/favourites/search, free-shape zone, share codes, spawner block, undo/redo, auto-save, 7 languages, experimental GMod AdvDupe2 import (cuts / spheres rebuilt with SliceTool + Make Spherical) |

They are **different codebases, not a fork**: no shared file layout, different tool classes
and ids, different save formats and data folders. Both target `facepunch.sandbox` at
ApiVersion 40 and register in the Building tool group.

The new page lists SliceTool and Make Spherical as required items, so subscribing pulls
those three addons; its latest change note says the two are optional in practice (only
needed to rebuild GMod import cuts and spheres) and that the GMod dupe is still imported
without them. The user's ACE preset includes all three (`3859110213`, `3864011940`,
`3863167487`).

## Does ACE need compatibility code for the new AD3?

No. Unlike the two wiremods, which required ACE-side adapters and a spawner choice
(`ace/compat/wirebox/`, `ace/compat/wiremodport/`), a duplicator just has to round-trip the
engine's own component serialization:

- ACE state is persisted by `[Property]` members (audited in `docs/reports/ad3-dupe.md`).
  The new AD3 captures with `DuplicationData.CreateFromObjects`, which calls
  `GameObject.Serialize`, exactly like the old build's capture. No ACE type or field is
  special-cased by either duplicator.
- On paste the new AD3 rewrites every serialized GUID to a fresh one (same shape as the old
  build's remap), clears references to objects outside the dupe, and deserializes inside
  `Scene.BatchGroup()` scopes. That resolves both one-way references (gun -> crates,
  `AceContraptionLink.Target`) and the reciprocal mobility lists (engine <-> tank,
  engine <-> gearbox, gearbox -> wheel).
- Production ACE has no compile-time reference to either duplicator (`grep` over
  `packages/ace/Assets/ace`; only test probes reference AD3 types), so nothing in the addon
  builds against one of them.

So the "wiremod situation" is easier here: support is documentation + a probe, not a new
compatibility layer.

## Live verification

New stage: [`tests/integration/stages/ace_new_dupe.json`](../../tests/integration/stages/ace_new_dupe.json)
(`it_ace_new_dupe`, scene `it/ace_new_dupe.scene`, probe
`tests/integration/projects/ace_new_dupe/Assets/it/ItAceNewDupeProbe.csx`). Sources: the new
AD3's `tools/advdupe` plus `packages/ace` `ace/**`; 257 files, 131 scripts.

Rig: gun + two linked 100mmC/AP crates (one supply-off), damaged RHA plate, engine + fuel
tank + gearbox in a reciprocal link cycle, gearbox -> wheel, and an
`AceContraptionLink` crateA -> gun. The probe:

1. captures with `DuplicationData.CreateFromObjects`, checks the JSON carries the ACE
   components, link lists and evidence fields, and round-trips the new AD3's own
   `AdvDupeFile` (`Json.Serialize` / `Deserialize`, `Stats.Objects == 8`);
2. pastes the resulting `DuplicationData` through the new AD3's real paste pipeline:
   `AdvancedDuplicatorTool.SpawnFromBlock` -> `AdvDupePasteRunner` -> proportional
   `AdvDupePasteSplit`/`PasteBatch` path (8 objects) using `new DuplicatorSpawner(dupe, json)`;
3. verifies all ACE values and every reference remap, then does two small 2-object pastes
   (gun-first and crate-first) that exercise the stock `DuplicatorSpawner` at-once path with
   one crate link outside the dupe (external reference must be cleared);
4. cleans up and checks `AceWorld` no longer has any entity id.

Command (editor warmed on the staged project, 2027-01-02 local):

```bash
tools/dev/probe-run tests/integration/_staged/it_ace_new_dupe/it_ace_new_dupe.sbproj \
  --no-take-slot --timeout 150 --wait 2 --until '\[ACENewDupe\] (PASS|FAILED)' \
  --grep 'ACENewDupe|AdvDupe|Unknown GameObject|FAIL|PASS|Exception|Error:' \
  --log /tmp/ace_new_dupe_3.log
```

Result: **PASS** (exit 0; 38.5 s total, 1.4 s progressive paste) on the first run and
**PASS** again (exit 0; 40.1 s) from a clean `stage.py build ace_new_dupe` rebuild; the two
transcripts are [`logs/ace_new_dupe_pass.log`](logs/ace_new_dupe_pass.log) and
[`logs/ace_new_dupe_pass2.log`](logs/ace_new_dupe_pass2.log) (same values). Key lines:

```text
[ACENewDupe] main new roots=8 [ItNewDupeCrateB, ItNewDupeGun, ItNewDupeCrateA, ItNewDupePlate, ItNewDupeWheel, ItNewDupeEngine, ItNewDupeTank, ItNewDupeGearbox]
[ACENewDupe] main verify: gun ammo=7/10 linkedStores=2 crateA=39/49 crateB=41/49 supply=False armorHealth=900.612 engine.FuelLinks=1 engine.GearLinks=1 tank.EngineLinks=1 box.EngineLinks=1 box.WheelLinks=1 linkTarget=ItNewDupeGun
[ACENewDupe] small1 verify: gun ammo=7/10 linkedStores=2 resolved=1 crate=39/49 externalCleared=True
[ACENewDupe] small2 verify: gun ammo=7/10 linkedStores=2 resolved=1 crate=39/49 externalCleared=True
[ACENewDupe] PASS (new AD3 capture + AdvDupeFile round-trip -> progressive paste -> verify ACE state and remapped links -> at-once small pastes bonus)
```

That proves the new AD3 preserves crates' ammo/capacity/SupplyActive, gun ammo/identity,
linked-store lists (both pasted crates, primary `LinkedStore`), armor health/max-health and
material, `AceContraptionLink.Target`, and both directions of the mobility link cycles
(`engine.FuelLinks`/`GearLinks`, `tank.EngineLinks`, `gearbox.EngineLinks`/`WheelLinks`),
with every reference pointing at the new copies, not the originals. The small pastes show
the stock at-once path also remaps internal refs regardless of capture order and clears the
external crateB link (`ResolveLinkedStores().Count == 1`). The two
`Unknown GameObject 00000000-0000-0000-0000-000000000000` console lines are the expected
clearing of that external reference.

Notes from the run:

- The staged project has no ACE model assets, so the engine/gearbox/wheel are cube fallbacks.
  The first synthetic placement tripped ACE's normal driveshaft/rope validation, which
  auto-unlinked engine.GearLinks, gearbox.EngineLinks and gearbox.WheelLinks within the 1 s
  verify wait (crates/gun/armor/contraption link and engine<->tank were unaffected). The
  probe now places the gearbox 80 in behind the engine along -Forward and the wheel 40 in
  front of a fallback gearbox output, and the same ACE validation keeps all links alive. This
  was a test-rig geometry issue, not a duplicator failure.
- `AceArmor` initializes lazily (at spawn: `0/0` thickness; by capture: `900.612/1023.423`,
  derived thickness `0.473 mm`). After paste, `AceArmor.OnStart` recalculates derived
  thickness from the pasted plate (`0.445 mm` in this cube rig) while health/max-health
  persist exactly; the probe checks health/max-health/material and logs the derived value.
- The `[AdvDupe] Annulation officielle indisponible...` warning appears because the probe
  drives `AdvancedDuplicatorTool.SpawnFromBlock` on a disabled bare tool (no held-tool
  undo/redo context). It is new AD3's undo fallback message and does not affect the paste.

### What was not exercised

- Rack/missile/mine/internal/legacy-restore fields and wired companions are covered for the
  old AD3 by `it_ace_combat_dupe` (`docs/reports/ad3-dupe.md`), not in this new stage. They
  use the same generic `[Property]` serialization path; the new probe covers the same
  reference/list mechanics plus mobility cycles.
- Wirebox / Wiremod Port components were not staged here; see
  `docs/reports/wiremod-dual.md` for the old AD3 wired evidence and residual limits.
- The real toolgun click flow and the new AD3's own dupe window/GMod import/share codes were
  not driven; paste went through the tool's public `SpawnFromBlock` entry (the same job
  pipeline a normal left-click paste uses). The tool itself loaded in the real game log
  (`[AdvDupe] Panneau de l'outil ...`, 13:35 local).
- No two-client dupe test, and no migration of old saved files (below).

## Coexistence and saves

- **Both builds define a global script class `AdvDupeFile`** (old:
  `advdupe3/advdupefile.csx`; new: `tools/advdupe/advdupefile.csx`). That is the only
  duplicate script type name between the two addons (old: 55 types, new: 58). S&box's script
  loader reports duplicate type declarations with a console message such as
  `'GmodText' is declared in both 'advdupe3/gmoddupe.csx' and 'gmod/gmodtext.csx'.` (seen in
  the same game log for old AD3 and another addon) and the game still loads. Enabling both
  duplicators at once was **not live-tested** here; a duplicate `AdvDupeFile` warning and
  type-name ambiguity is likely, so the safe setup is: keep both subscribed/installed, but
  **enable only one duplicator per game/preset**. The user's ACE preset currently enables
  only the new build and includes its two required addons; old AD3 stays subscribed for old
  saves.
- **Saves are not shared.** The old build reads/writes `advdupe3/*.dupe.json`
  (`AdvDupe3`/`Info`/`Origin`/`Dupe`); the new build reads/writes `advdupe/*.advdupe`
  (`Format`/`Stats`/`DupeJson`). Existing old dupes (for example the user's 2026-12-23
  `Simple ACE turret.dupe.json`) will not appear in the new tool and there is no built-in
  old-AD3 -> new-AD3 importer. Keep the old build around until those files are re-saved with
  the new tool (or convert them separately).
- The new build has its own `.advdupe` format compatible with the stock Sandbox `dupe`
  folder idea (`DupeJson` is stock `DuplicationData`), but not with old AD3's wrapper.

## Decision

- Keep both Workshop items supported and documented: old link first for existing save
  libraries, new link alongside as the actively updated build.
- No ACE code changes; new integration stage `ace_new_dupe` + probe `ItAceNewDupeProbe` are
  committed as the regression test for the new build.
- Use one duplicator at a time; their save libraries are separate.
- No Workshop publication was done for this check (it is docs/tests only).
