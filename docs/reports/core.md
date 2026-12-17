# Core report — T2-CORE-3/4 gun data + spawn base (task-14)

Status (2026-12-15): gun/ammo generated data tables + golden compare complete; spawn base +
probe live-verified in ACE, including the typed `SpawnArmorProp`/`SpawnGunProp` helpers against
Damage's real `AceArmor`/`AceGun` components (clean editor rerun, 18:54). Reference repo: ArmoredCombatExtended
`58f39fe7e4fb4de27ec74e53cbb5a294e02c18ae` (MIT, read-only). No commits; no edits to Damage-owned
folders (`ace/combat/**`, `ace/damage/**`, `ace/data/armor|rounds/**`) or Tools B packages.

## T2-CORE-3 — generated guns/ammo data

Pipeline (repo root commands):

```sh
tools/lua-extract/regen.sh        # LuaJIT fixtures -> tests/fixtures/ace-data, then python3 tools/lua-extract/generate_guns.py
# (or individually)
luajit tools/lua-extract/run.lua guns --repo ../ArmoredCombatExtended --out tests/fixtures/ace-data
python3 tools/lua-extract/generate_guns.py [--check]
tools/golden-compare/guns/run.sh  # offline .NET 9 golden test
python3 tools/lua-extract/verify.py
```

Extractor change: the `guns` dataset now also loads rounds and derives per-class ammo availability
executing real ACE data: every `ACE.RoundTypes` id except `Refill`, minus classes in
`ACE.AmmoBlacklist[roundType]`, minus a class's own `ammoBlacklist` (FGL). This mirrors ACE's gun
link rejection (`acf_gun/init.lua`: Refill refused; round-type blacklist by gun class) and the menu
`AmmoSelect(ACE.AmmoBlacklist.*)` filtering. Output additions in `tests/fixtures/ace-data/guns.json`:
`round_types` (23) and `ammo_types_by_class` (16 classes).

Shipped data (`packages/ace/Assets/ace/data/guns/`):

| File | Contents |
|---|---|
| `AceGunTypes.csx` (hand-written) | `AceGunData`, `AceGunClassData` plain data classes; ACE names/units (caliber/lengths cm, weights kg); optional fields paired with `Has*` flags; `GetClass()`/`CanUseAmmo()` helpers |
| `AceGunDatabase.csx` (generated) | `AceGunDatabase`: `const GunCount = 86`, `All()`, `Get(id)` (null if missing), `Contains(id)`, `RoundTypes()` |
| `AceGunClassDatabase.csx` (generated) | `AceGunClassDatabase`: `const ClassCount = 16`, `All()`, `Get(id)`, `Contains(id)` |

Key `AceGunData` fields: `Id, Name, Desc, Model, Sound/HasSound, Ent, Type, SourceFile,
GunClassId, ClassType, ClassName, CaliberCm, WeightKg, Year, HasRofMod/RofMod, HasMaxRof/MaxRof,
GunnerException, HasMagSize/MagSize, HasMagReload/MagReload, NoMag, HasAutoSound/AutoSound,
RoundId, MaxLengthCm, PropWeightKg, HasMinProjLength/MinProjLengthCm, HasMinProjRatio/MinProjRatio,
HasRoundMinProjLength/RoundMinProjLengthCm, HasRoundMinProjRatio/RoundMinProjRatio, AmmoTypes`.
`AceGunClassData` mirrors ACE's class tables (`Type, RofMod, Spread, MuzzleFlash, Sound,
NoLoader, NoLights, ammoBlacklist, AllowedAmmoTypes`, optional year/maxrof/longbarrel/color).
Generator fails on unmapped fixture keys so ACE fields cannot be silently dropped.

Bridge: `packages/ace/Assets/ace/core/guns/AceGunAdapters.csx` (`ToDamageGunDefinition(gun/id)`)
maps only (no conversion math) onto Damage's `AceDamageGunDefinition`. Damage chose their own
`AceCombatGunLookup` mapping in `ace/combat/**`; the adapter is kept as an optional verified bridge
(not required by combat code).

Golden evidence:

```text
$ tools/golden-compare/guns/run.sh
ACE gun data golden tests: 86 guns, 16 classes
  checks=5168 failures=0
ACE gun data golden tests: PASS

$ python3 tools/lua-extract/generate_guns.py --check
gun data is up to date (86 guns, 16 classes)
$ python3 tools/lua-extract/verify.py   # PASS (incl. ammo derivation checks)
$ python3 tools/golden-compare/selftest.py  # PASS
```

The golden runner compiles the exact shipped `.csx` files and compares every raw gun/class field
(including optional-flag presence) plus derived `AmmoTypes`/`AllowedAmmoTypes` against the Lua
fixtures. Live `AceGunDataProbe` also passed in ACE (see below).

## T2-CORE-4 — spawn/prefab base

No prefab assets: pure component spawning following the stock spawner pattern
(`new GameObject(false, name)` → configure → `Ownable.Set` before snapshot → `NetworkSpawn(true, null)`).

Shipped (`packages/ace/Assets/ace/core/spawn/`):

- `AceSpawnConfig.csx` — `AceSpawnCategories` (`gun/armor/ammo/misc/rack/crewseat/explosive/probe`)
  and `AceSpawnConfig` (mutable-instance limits; defaults follow ACE convars:
  gun 32, ammo 100, rack 24, crewseat 100, explosive 20, misc 100; armor 100 chosen as no ACE
  default; probe 8 test-only) + `AceSpawnResult`.
- `AceSpawnedEntity.csx` — marker component (`[Property] Category`, `[Property] SpawnId`) for limits/tooling.
- `AceSpawner.csx` — static API: `Config` (static readonly), `CanSpawnHost()`, `NewRoot(...)`,
  `CountSpawned(scene, category)`, `IsAllowed(category)`, `Spawn(root, category, owner[, spawnId])`
  (host authority, allowlist, per-category limit, duplicate rejection, marker + `AceTags.Mark`,
  ownership, network spawn), plus typed helpers `SpawnArmorProp(...)` (adds Damage `AceArmor`) and
  `SpawnGunProp(...)` (adds Damage `AceGun`, validated against `AceGunDatabase`).

Probe (`Assets/tests/AceSpawnProbe.csx`, `AceSpawnProbeEntity.csx`): temporarily raises the probe
category limit, spawns test roots, and checks host authority, allowlist, marker/tag/owner/component
presence, duplicate rejection, limit rejection, cleanup and limit release. It does not save.

Live evidence (clean editor session, Lead-coordinated, 2026-12-15):

```text
[ACE] AceSpawnProbe: begin (baseline probe markers=0, temp limit=2, owner=connected)
[ACE] AceSpawnProbe: spawn/ownership/limit/allowlist checks done
[ACE] AceSpawnProbe: PASS (host spawn, component presence, ownership, limits, allowlist, cleanup)
[ACE] AceGunDataProbe: PASS (86 guns, 16 classes, 100mmC fields, derived ammo rules, adapter)
```

The probe was then extended to also call `SpawnArmorProp`/`SpawnGunProp` against Damage's real
`AceArmor`/`AceGun` components (verifying marker category, `AceType`, and configured
`MaterialId`/`GunId`/`RoundType`) and rerun in the clean relaunched editor at 18:54 with the same
result and no FAIL lines:

```text
[ACE] AceSpawnProbe: begin (baseline probe markers=0, temp limit=2, owner=connected)
[ACE] AceSpawnProbe: spawn/ownership/limit/allowlist checks done
[ACE] AceSpawnProbe: PASS (host spawn, component presence, ownership, limits, allowlist, cleanup)
[ACE] AceGunDataProbe: PASS (86 guns, 16 classes, 100mmC fields, derived ammo rules, adapter)
```

Rerun recipe: add `AceSpawnProbe` + `AceGunDataProbe` objects to the startup scene, play, filter
console by those names, expect the PASS lines, then remove the probe objects and save. (After the
18:54 run the temporary probe objects were removed and the scene saved; it retains the standard
`AceContraptionSelfTest` + `ACECombatProbe` objects.)

Constraints respected: host-authoritative only; no ConVars (config is a static-readonly object
with mutable instance fields); no prefab/asset files; no mobility; no E2; no combat logic duplicated
(spawn only attaches/configures Damage components).

## Existing self-tests

Core/contraption scripts unchanged by task-14 except additive spawn/gun files; the contraption
self-test was not re-run in this increment (no graph changes). Offline stub compile of all Core
scripts + gun data passes; gun golden test passes.

## Gaps / follow-ups

- (Resolved 18:54: extended armor/gun spawn probe live-verified in the clean editor alongside
  the contraption and combat probes, which all passed in the same session.)
- No S&box prefab (`prefab` asset) model and no spawn-menu integration yet (T2-CORE-7); spawner is
  a code API only. `NetworkSpawn(true, null)` with no owner connection is unverified on remote
  clients (single-player/host tested only).
- Spawn limits are scene-marker counts (all machines' local views) with no per-player quotas and
  no ACE rapid/large/smoke sub-limits; refine with the menu/server config work.
- Ammo-rack limit sub-categories (rapid/large/smoke gun convars) not enforced by the generic spawner.
- `AceGunAdapters` duplicates Damage's own mapping (kept as a verified convenience bridge; combat
  code uses `AceCombatGunLookup`).
- Muzzle/attachment hints beyond `Model`/`Ent`/`MuzzleFlash`/class fields are not generated (ACE gun
  tables carry no explicit muzzle attachment data in the extracted fields).
