# ACE Lua 5.1 extraction harness

Offline reference harness for ACE data and pure modules. It loads selected files from the
read-only ACE checkout (`../ArmoredCombatExtended` by default), with minimal GMod stubs, and
writes deterministic JSON fixtures consumed by the C# port and its tests.

This is **not** a GMod runtime and **not** a Lua-to-C# transpiler. It executes ACE's own Lua
with the ACE source untouched and records values; all gameplay logic is transliterated into
`.csx` scripts separately.

## Interpreter

Use **`luajit` 2.1** (installed at `/usr/bin/luajit`; Lua 5.1 semantics). ACE's own test
runner (`tests/run_luajit_tests.py`) targets LuaJIT too. System `lua` is 5.5.1 and is **not**
a valid target for GMod behavior; do not use it. No PUC Lua 5.1 binary is installed; the
harness only uses Lua 5.1 APIs (`loadfile`, `unpack`, `setfenv`-free) so a PUC 5.1 build can
run it later if byte-exact behavior ever matters.

## Commands

Run from `sbox-ace/`:

```sh
# Regenerate all Core-owned fixtures (tests/fixtures/ace-data/*.json)
tools/lua-extract/regen.sh
# or: luajit tools/lua-extract/run.lua all --repo ../ArmoredCombatExtended --out tests/fixtures/ace-data

# Single dataset
luajit tools/lua-extract/run.lua armor --repo ../ArmoredCombatExtended --out tests/fixtures/ace-data

# Structural checks of the generated fixtures
python3 tools/lua-extract/verify.py

# Show values printed by the shimmed ACE load (verbose keeps Lua print output)
luajit tools/lua-extract/run.lua globals --verbose
```

Datasets: `globals`, `armor`, `guns`, `rounds`, `points`, `legality`, `all`. Each dataset runs
in a fresh LuaJIT process (`all` spawns children) so ACE globals cannot leak between them.
Options: `--repo PATH` (or `ACE_REPO`), `--out DIR`, `--verbose`.

## Files

| Path | Purpose |
|---|---|
| `run.lua` | CLI dispatcher and dataset list |
| `regen.sh` | Regenerate everything into `tests/fixtures/ace-data` |
| `verify.py` | Structural checks (counts, ids, required fields, spot values) |
| `lib/json.lua` | Deterministic JSON encoder (sorted keys, `json.array`, explicit `null`) |
| `lib/gmod.lua` | GMod shims (convar/file/hook/net/timer stubs, `table.Inherit`/`Merge`, `math.Clamp`/`Round`, `Vector`) |
| `lib/ace.lua` | ACE module loader in real bootstrap order (`globals → translation → loader → points → functions → roundfunctions`) |
| `lib/util.lua` | Repo commit, file listing, JSON-friendly conversion, `table.Inherit` flattening, fixture writer |
| `extract/*.lua` | One dataset per file |

Other agents may reuse the library from their own Lua scripts, e.g. in
`tools/data-gen/`: prepend `tools/lua-extract/lib/?.lua`
to `package.path`, call `require("gmod").install({server=true})`, then `require("ace")` helpers.
`gmod.return_convars = true` makes `GetConVar` return the convar objects created by
`acf_globals.lua` (needed by `sv_legality.lua`); by default it returns `nil` because
`acf_globals`' startup sync feeds convar strings into numeric math, which GMod tolerates but
Lua 5.1 does not.

## Datasets and sources

| Dataset | Source files | Output | Contents |
|---|---|---|---|
| `globals` | `lua/autorun/acf_globals.lua` | `globals.json` | Every non-function `ACE` table value after bootstrap (121 values), including all tunables requested by Damage (`PBase`, `PDensity`, `HEDensity`, `KEtoRHA`, damage multipliers, ...) |
| `armor` | `lua/acf/shared/armor/*.lua` | `armor_materials.json` | All 9 material tables, every field, `has_ArmorResolution`/`functions`/`source_file` |
| `guns` | `lua/acf/shared/guns/*.lua` | `guns.json`, `gun_classes.json` | 86 guns, 16 classes, muzzle-flash metadata; inherited `ent`/`type` materialized from `Base` |
| `rounds` | `lua/acf/shared/rounds/*.lua` | `rounds.json` | 23 round tables (fields + callable function names), netid map, `ACE.AmmoBlacklist` |
| `points` | `lua/acf/shared/sh_ace_points_model.lua` | `points_model.json` | Calibrated `ACE.PointsModel` constants and 168 input/output cases for the pure functions |
| `legality` | `lua/acf/server/sv_legality.lua`, `lua/autorun/acf_globals.lua` | `legality.json` | `ACE.Legal` values from convar defaults, points/legality constants, defaults of all 43 server convars created at bootstrap |

The metadata block in every fixture records the ACE checkout's git commit, schema version,
source paths and dataset notes. There are no timestamps, so the same commit regenerates
byte-identical JSON. Keys mirror ACE field names. JSON arrays carry Lua sequence tables;
Lua `nil` return values are recorded as JSON `null` (in `points_model.json`, `expected` is
always an array of one entry per Lua return value).

### What loads and what needs stubs

* **Pure, no shims beyond `ACE = {}`:** `sh_ace_points_model.lua` (its Section 2 adapter
  functions are defined but only callable with engine/ACE helpers), the translation pack.
* **Loads with the GMod shims:** `acf_globals.lua` (its `include()` calls are deliberately
  disabled), `sh_ace_loader.lua` (`file.Find` returns `{}`, so its folder scan does nothing
  and data files are loaded explicitly afterwards), `sh_ace_functions.lua` (`math.Clamp`
  and friends; nested includes disabled), `ace_roundfunctions.lua`, all 9 armor files, the 23 round
  data files (plus ace_roundfunctions.lua) and all 16 gun files. `sv_legality.lua` loads when convar defaults are
  exposed and `COLLISION_GROUP_*` constants exist.
* **Verified callable without engine state:** `Round.convert` for AP/HE against real gun
  definitions (e.g. `100mmC`: AP/HE with `Id`, `Type`, `PropLength`, `ProjLength`, `Tracer`,
  `TwoPiece`, and `Data5` filler for HE), `Round.getDisplayData`, and the pure points model.
  A quick manual check gave AP 100mm `MuzzleVel=532.48878279027`, `MaxPen=136.48731019383`
  for `PropLength=30`, `ProjLength=45`; those computed values are **not** fixtures here —
  Damage owns computed armor/ballistics/round goldens under `tests/fixtures/damage/**`.
* **Engine-coupled, not extracted:** `lua/entities/**`, `lua/weapons/**`, stools/tools,
  server damage/ballistics/heat/contraption modules, client UI, E2/Starfall adapters.
  Loaded files may *define* functions that need GMod entities; those bodies are unverified
  here. All chosen data files load successfully; the harness never silently skips one.

## Scope split (agreed with Damage)

Core owns raw ACE data in `tests/fixtures/ace-data/**` and the comparator. Damage owns
computed goldens in `tests/fixtures/damage/**` (armor resolution, hit resolution, round
conversion, kinetic/penetration/ricochet/spall math) and the pure C# damage port in
`packages/ace/Assets/ace/damage/`. Do not duplicate those computations here.
