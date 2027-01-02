# Staging harness — testing several addons together locally

S&box loads **one local addon project** at a time, and a `.sbproj` has no supported way to
depend on another local project:

- `PackageReferences` is a list of **Asset Party idents** (cloud packages) that are installed
  alongside the project and auto-mounted (`Sandbox.DataModel.ProjectConfig.PackageReferences`;
  the MCP `asset_mount` tool appends idents to this list). It does not resolve local
  `packages/*` folders — there is no local-path or `local:` form documented or observed.
- `CodePackageReferences` only exists in the **published** package manifest
  (`Editor.ProjectPublisher.PackageManifest.CodePackageReferences`) that the publisher builds
  from what the code references. It is not a local loader and the editor never reads it from a
  local `.sbproj`.
- Installed/subscribed Workshop addons are mounted for the game you play (`facepunch.sandbox`),
  but they are not packages of our local addon project. A local project's play session is
  `ParentPackage` + that project. (This matches the observed project list in
  `<engine>/config/addons.json`, which only tracks opened local projects.)

So integrated tests stage a **combined throwaway addon project**: copy the scripts (and the
assets they need) of every addon under test into one generated project under
`tests/integration/_staged/<ident>/`, then have the Lead open that `.sbproj` in S&box like any
other local project. This is the supported fallback; when ACE, the tools and the adopted addons
are published, real `PackageReferences` get tested separately on the Workshop.

## Commands

Run from the `sbox-ace` repo root. Python 3 only, no dependencies.

```bash
python3 tools/dev/staging/stage.py list                 # manifests + built state
python3 tools/dev/staging/stage.py build all            # generate every stage
python3 tools/dev/staging/stage.py build ad3_persistence
python3 tools/dev/staging/stage.py clean                # delete generated projects
```

`build` recreates the output directory from scratch. Open the generated
`tests/integration/_staged/<ident>/<ident>.sbproj` with the normal dev loop
([docs/dev-loop.md](../../../docs/dev-loop.md)) via `tools/dev/probe-run` /
`tools/dev/editor-ctl warm` (up to 2 editors, per-project lock; close idle ones).

The source trees are only read. No engine, Steam config, Workshop content or adopted addon
source is modified; nothing is published; the generated projects are git-ignored
(`tests/integration/_staged/.gitignore`), so no third-party code is committed.

**Staleness:** a stage is a copy. Editing `packages/*` or the probe scripts does not update a
built stage — rerun `build` before the live run. The editor must be reopened for *new asset*
files (scripts hotload, new/renamed `.csx` files usually load; be conservative and rebuild +
reopen for a clean integration run).

## Manifest format

One JSON file per stage in `tests/integration/stages/<name>.json`:

```json
{
  "title": "IT - AD3 Persistence",
  "ident": "it_ad3_persistence",
  "startup_scene": "it/ad3_persistence.scene",
  "sources": [
    { "kind": "workshop", "id": "3848112733", "include": ["advdupe3"] },
    { "kind": "project", "path": "tests/integration/projects/ad3_persistence" },
    { "kind": "project", "path": "packages/ace", "include": ["ace/core/**", "tests/**"] }
  ]
}
```

| Field | Meaning |
|---|---|
| `title` | Project title shown in S&box |
| `ident` | Project ident/output folder; lowercase letters, digits, `_`; defaults to `it_<name>` |
| `startup_scene` | Asset-relative scene path that must exist in the staged `Assets/` |
| `sources[]` | Ordered list of copy sources (below) |
| `keep_template` | On a source: also copy `entity/PetMelon*`, `entity/pet_melon*`, `scenes/testing_scene.scene*` (off by default — every generated package has them and they collide) |

### Source kinds

**`project`** — a local package or test project. Its `Assets/` folder becomes the stage
`Assets/` root, preserving relative paths (`packages/ace/Assets/ace/core/AceWorld.csx` →
`Assets/ace/core/AceWorld.csx`, matching the published asset layout).

- `include` / `exclude`: optional globs relative to `Assets/` (e.g. `ace/core/**`). No include
  list = everything except the template files above.
- `override`: allow this source to replace files already staged (off by default; collisions
  are an error, so two addons shipping the same asset path are caught).

**`workshop`** — an installed Workshop addon's content folder. Without `include`, everything
except `metadata.json` is copied (its published layout is already flat, so paths keep working).
`include` lists top-level folders/files, e.g. `["advdupe3"]` or `["scripts","models","ui"]`.
Workshop `scenes/` are skipped unless included, because every addon's template scene would
collide.

Workshop sources resolve `<root>/<id>` and try, in order:

1. `$SBOX_WORKSHOP` if set,
2. the S&box Steam library's `steamapps/workshop/content/590830` (derived from `$SBOX_ENGINE`,
   the default Steam library, or a library mounted under `/mnt/*`),
3. `~/wsdl/sbox-ws/steamapps/workshop/content/590830` (a steamcmd research download; needed
   for addons that are no longer in the Steam workshop folder).

A source may set `"root": "<dir containing the addon id folders>"` to override that.

Useful ids: old AD3 `3848112733` (`advdupe3`), new AD3 `3859110213` (`tools/advdupe`; both
declare `AdvDupeFile`, so don't stage both in one project), Precision Tool `3845075734`,
Stacker `3845938460`, Wirebox `3845705274`, Tool Tweaks `3855983319` (steamcmd copy only).

### Checks the harness performs

- **Path collisions** between sources → error (lists both source files).
- **Duplicate script type names** across all staged `.csx` files → error. Script classes are
  global in the combined project (`class`, `struct`, `interface`, `enum`, `record` regex match);
  this catches adopting two addons with the same helper class name, or our probes colliding with
  an adopted class. This matters because adopted addons do not use namespaces.
- Startup scene must be staged.

It does **not** compile anything. Compile errors appear in the S&box console when the Lead opens
the generated project (`scripts/foo.csx(line,col): ...`).

## Current stages

| Stage | What it proves |
|---|---|
| `ad3_persistence` | AD3 capture → validate → paste round-trip with a custom script component (values, refs, lists, fields), tags, a parented child, a weld, an external ref and ACE's `AceSelfTestEntity`. Probe: `ItPersistProbe`; see `tests/integration/README.md`. |
| `sync_probe` | Script networking: `[Sync]`, `[Sync(FromHost)]`, Query mode, `[Rpc.Host]`/`[Rpc.Broadcast]`, `ClientReady` handshake, and `Network.Refresh()` / `Refresh(Component)` / `Refresh(GameObject)` with two clients (`[Change]` is unsupported in scripts and excluded). |
| `interop` | AD3 + Precision Tool + Stacker + Wirebox + Tool Tweaks + ACE core in one project; `TypeLibrary` name lookup, `ToolMode` registry enumeration, dynamic component create/property access, and compile-time cross-source type references. |
| `ace_combat_dupe` | ACE combat + AD3: spawn armor plate + 100mmC gun via AceSpawner, fire a scripted AP shot, AD3 capture/paste, verify AceArmor/AceGun state, tags, AceWorld, graph part status, then fire the pasted gun at the pasted plate. Probe `ItAceCombatDupeProbe`. |
| `ace_new_dupe` | New Advanced Duplicator 3 (A R II O N, `3859110213`) + ACE: capture via `DuplicationData`, `AdvDupeFile` round-trip, progressive `SpawnFromBlock` paste of an 8-object rig, verify ACE values and remapped one-way + reciprocal links, plus small stock-spawner pastes with an external ref cleared. Probe `ItAceNewDupeProbe`; see `docs/reports/duplicator-ad3-2027-01-02.md`. |
| `ace_hmg_barrel` | Wiremod Port (`3856907985`) + ACE HMG long-barrel bodygroup preservation: replicate the tool spawn path (`BuildGunVisual` bodygroup 2 = 4, `SpawnGunPropWithWire`, `ApplyGunFeel`), wait for Wiremod part model sync and guard restore, verify long barrels stay bodygroup 4/real model while short and no-wire controls stay correct. Probe `ItAceHmgBarrelProbe`; see `docs/reports/playtest-fixes-2027-01-02.md`. |
| `ace_sync` | Two-client ACE combat sync: host waits for `ClientReady`, then spawns/fires an armored plate + 100mmC gun; client polls `[Sync]` AceArmor/AceGun (Health/ArmourMm/IsDestroyed/AmmoCount) and asserts Health dropped, ammo decremented, material/ductility intact, final equals the host's report. Probe `ItAceSyncProbe`. |
| `wire_spike` | Wirebox BETA x ACE: load/ToolMode check, stock Button→adapter Fire and Button+Constant→AND gate→Fire, adapter outputs, Pips bridge limits, AD3 capture/paste of the wired chain with remapped `WireNode.Links` and re-fire from the pasted Button. Probe `ItWireSpikeProbe` + spike adapter `ItAceGunWireAdapter`; see `docs/reports/wire-spike.md`. |

## Adopted-addon deployment notes

- **Staging is for development only.** In published addons, declare the adopted addons in
  `PackageReferences` so subscribers get them installed/mounted alongside (subject to those
  addons existing as Asset Party packages). That path still needs a Workshop test.
- **ACE should not hard-compile against adopted script classes** (e.g. `AdvDupe3Tool`,
  `PrecisionTool`). Use `TypeLibrary.GetType("ClassName")` + component contracts
  (class name / `[Property]` keys / tags), as AD3 does for `WireNode`, so ACE still loads if an
  adopted addon is absent. The `interop` stage optionally proves direct compile-time references
  also resolve when the sources are in one project; that is a convenience, not a dependency
  strategy.
- **AD3 needs no changes for ACE components:** `AllowUnknownComponents` defaults to true and
  keeps any non-denied component type with its data. See
  [docs/reports/integration.md](../../../docs/reports/integration.md).
