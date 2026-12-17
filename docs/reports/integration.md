# Integration report — multi-addon harness, AD3 persistence, adopted-addon interop (task-9)

Status: **source findings complete; staging harness built; AD3 round-trip, Sync/RPC and interop
live-verified** (2026-12-15, build 26.12.15a). Follow-up live results: `ace_combat_dupe` **PASS**
at 20:51 and 20:55 (restaged at 20:56 with Damage's AceArmor persistence fix). The
handshake-gated `Network.Refresh` proof is live-verified (21:29–21:30, run 2): additions after
join need Refresh and all three overloads propagate in ~60 ms; the `[Rpc.Host] ClientReady`
handshake works. (The `clipper_dupe`/`mp_ace` stages and standalone tool packages were removed
in the 2026-12-16 ACE-only cleanup; their historical sections were trimmed from this report.)

**Task-20 `/ace_sync`** (two-client ACE combat state sync) **PASSED live at 21:56** on a clean
rerun (editor 216007 + client 216457, both closed; 82 files, 39 scripts; ACE scripts +
`ItAceSyncProbe`; console prefix `[AceSync]`). Host waited for ClientReady (21:56:19), spawned
the plate + gun after the handshake, fired at t=5.02 (health 1023.423→941.792, ammo 7→6),
broadcast its final values, and cleaned up at t=15.01; client baseline 1023.423/50/7, received
the host report at 21:56:24.6620, matched final synced values, and logged `[AceSync] client PASS`.
The stage includes Damage's `AceArmor` replica hardening (`DerivedAreaCm2`/`EffectiveMassKg` now
`[Property, Sync]`; non-host replicas skip local recalc when synced state is present). Details
in the ACE combat state sync section below.

Scope: P0-02 (adopted-addon interop), P0-04 (AD3 persistence), and the local multi-addon test
harness. Sources inspected read-only: AD3 `3848112733`, Precision Tool `3845075734`, Stacker
`3845938460`, Wirebox `3845705274`, Tool Tweaks `3855983319` (steamcmd copy), engine XML docs
and the sandbox addon source. No adopted addon source, engine file, Steam config or GMod install
was modified; nothing was published or committed.

## TL;DR

1. **Local multi-addon testing = staged combined project.** S&box has no supported way for one
   local addon project to depend on another local project. `PackageReferences` are Asset Party
   idents (cloud packages) that get installed/mounted; `CodePackageReferences` only exists in the
   published manifest. `tools/dev/staging/stage.py` copies our scripts + adopted addon scripts
   into one throwaway project under `tests/integration/_staged/<ident>/` (git-ignored). Seven
   stages exist: `ad3_persistence`, `sync_probe`, `interop`, `ace_combat_dupe`, `ace_sync`.
2. **AD3 already persists ACE components without changes** (by source): on the host,
   `AllowUnknownComponents` defaults to **true**; any non-denied component type survives validation
   with all its data except event hooks/ActionGraph-shaped values. References to objects inside the
   dupe are remapped; references to objects outside become null. Script components are typed by
   their simple class name (`__type`), and survive the same serialize/deserialize path as engine
   components.
3. **Interop is by type name + serialization contract, not by compile-time references.** Shipped
   scripts use `TypeLibrary.GetType("Name")`, `GameObject.Components.Create(TypeDescription, …)`
   and `TypeLibrary.Get/SetPropertyValue` to work with optional addons (AD3 does this for
   Wirebox's `WireNode`). ACE should follow that pattern for adopted addons; no package reference
   is needed to *load* ACE, but the other addon must be installed/loaded for its types to exist.
   **Live-verified:** in a combined project with AD3 + Precision Tool + Stacker + Wirebox + Tool
   Tweaks + ACE, all 12 expected names resolved through `TypeLibrary.GetType`, the control name
   did not, the ToolMode registry enumerated 118 types, dynamic create from a description worked,
   `TypeLibrary.SetProperty/GetPropertyValue` round-tripped, and a component found by its
   `ToString()` name was the same instance. Cross-source compile-time references also resolve in
   one combined project (but keep ACE's shipped code dependency-free).
4. **Script limitations found by the Lead's live tests** (relevant to every probe/port): no
   `struct`/tuples, no `abstract` classes, no `event` declarations, no `async void` (use
   `async Task`), no `GetType()` at runtime ("Function 'GetType' is unavailable in this script
   module"), no `[ConVar]`/`[ConCmd]` registration (`[ConCmdAttribute] requires C# code generation
   and is not supported on script declarations`). Class names are global; addons do not use
   namespaces.
   **`[Change]` is also unsupported:** console warning
   `[ChangeAttribute] requires C# code generation and is not supported on script declarations.
   Use a native component base for this contract.` In the first `it_sync_probe` open, the
   presence of `[Change]` in `ItSyncChange.csx` left the whole script module unregistered: every
   `ItSync*` component type was missing (`get_component_type` failed) and the scene logged
   `Missing Component: couldn't find Component type ItSyncProbe`. Removing that file restored
   script loading. Detect changes by polling in `OnUpdate`, via `[Sync]` + `[Rpc.*]`, or
   `Network.Refresh`.
   **`TypeDescription` members are also unreadable in scripts:** `GetMember 'ClassName' is
   unavailable on TypeDescription` (same for `Title`/`FullName` and likely the rest). `TypeLibrary.
   GetType(name)` returns a usable description for null checks and `Components.Create`, but
   scripts can't enumerate type names or tool names from descriptions.
5. **Live results:** AD3 round-trip **PASS** on 2026-12-15 (runs 1+2): a script component with
   `[Property]` members, object/component/list references, tags, a parented child and a weld
   survives capture → sanitize → paste; `AceSelfTestEntity` restores and registers in
   `AceWorld`. `[Property]` works on properties and fields and is required (public members and
   `[Sync]`-only properties do not persist); paste gives new ids and remaps references; external
   references become null. **Interop passed live** (type lookup, ToolMode count 118, dynamic
   create/properties). **Script networking is confirmed working:**
   `[Sync]` (owner), `[Sync(SyncFlags.FromHost)]`, Query mode, `[Rpc.Host]` and `[Rpc.Broadcast]`
   replicate on `.csx` components (host + spawned local client). `[Change]` is rejected and can
   stop the whole script module from registering. `Network.Refresh` calls run without error but
   their propagation is **not yet proven** (client was still loading during the first timeline).

## 1. Local multi-addon test harness

### What was investigated and found

| Mechanism | Verdict |
|---|---|
| `.sbproj` `PackageReferences` | List of **Asset Party idents** ("packages this package depends on … installed alongside"). The editor/MCP `asset_mount` flow appends idents here so they auto-mount. It is not a local path/ident loader: local `packages/*` folders are not Asset Party packages. No local-path or `local:` syntax is documented or observed (engine API docs `Sandbox.DataModel.ProjectConfig.PackageReferences`, `Editor.ProjectPublisher.PackageManifest`, sbox.game API/docs). |
| `CodePackageReferences` | Field of the **published** `PackageManifest` ("list of packages that the code references"), populated by `ProjectPublisher.AddCodePackageReference`/`StandaloneExporter`. Not part of a local `.sbproj`; not a local loader. |
| Workshop subscriptions | Installed under the Steam library's `workshop/content/590830/<id>`; the user's S&box has 61 there. They are mounted with the *game* you play, but a local addon project opened in the editor is just `ParentPackage` + that project (local project list lives in `<engine>/config/addons.json`). They are not dependencies of our project. AD3's own docs say GMod models need the GMod mount; Workshop addons are pre-installed before a game starts. |
| Multiple local projects in one editor | Opening several local projects as separate editors works (Lead confirmed two editors can coexist), but they are separate worlds; one project's play session does not load another's scripts. |
| **Staged combined project** | **Chosen fallback.** Copy our scripts/assets and the adopted addon sources/assets into one generated addon project. Preserves the published flat asset layout; works with the existing dev loop (`sbox-dev -mcp -project <file>.sbproj`). |

Consequences for deployment: our packages will need real `PackageReferences` (Asset Party idents of
the adopted addons) in their published `.sbproj` so subscribers get them installed; that path can
only be verified after those addons/tools exist as Asset Party packages (P0-09/licensing/release).
Until then, staging is the integration environment. `interop` also checks that the scripts
coexist; it cannot prove the published dependency flow.

### Implementation

- `tools/dev/staging/stage.py` — builds/cleans/lists stages. Manifest JSON per stage in
  `tests/integration/stages/`; probe sources in `tests/integration/projects/<stage>/Assets/`;
  output in `tests/integration/_staged/<ident>/` (git-ignored via
  `tests/integration/_staged/.gitignore`). Full format and rules in
  `tools/dev/staging/README.md`; test steps in `tests/integration/README.md`.
- Sources: local `project` (copies `<path>/Assets/**`, optionally filtered with include/exclude
  globs, template PetMelon/scene files skipped by default) and `workshop` (installed addon
  content; `include` top-level dirs; `metadata.json` excluded; falls back from the Steam workshop
  dir to the steamcmd research copy for Tool Tweaks).
- Checks: path collisions across sources are errors; duplicate script type names across all
  staged `.csx` files are errors; startup scene must exist. Build does not compile or launch
  S&box.
- Stages built on 2026-12-15: `ad3_persistence` (41 files/39 scripts), `sync_probe` (7/6),
  `interop` (1987 files/92 scripts, includes AD3 + Precision Tool + Stacker + Wirebox + Tool
  Tweaks + ACE core). All built with no duplicate type names.
- Limits: stage is a snapshot (rebuild before runs); new/renamed asset files need an editor
  reopen, `.csx` hotloads; no compile status offline.

## 2. AD3 persistence (P0-04) — source findings

Sources: `advdupe3/{dupelimits,dupeschema,dupeentity,dupecapture,dupevalidator,dupepaste,dupejson,dupeguard,dupemap,dupesettings}.csx`.
(Line references are to those files in Workshop 3848112733, ApiVersion 38.)

### Config and limits

- `DupeLimits.Current` (static readonly singleton) is loaded by `DupeMapSystem.StartMapLoad()`
  once on the host on the scene's first frame (skipped in editor / non-host). File:
  `FileSystem.Data/advdupe3/config.json`. Missing file → written with defaults; broken file →
  warning and defaults kept. Clients don't read it; the host enforces limits.
- **`AllowUnknownComponents` default `true`** (comment: "Keep components of any type that isn't
  denied, with all their data but event hooks (on by default, like AdvDupe2)"). With it `false`,
  only `DupeSchema.Keys` types (generated engine/Sandbox list) and `AllowComponents` (server map
  `type -> allowed keys`) survive. `AllowComponents` can never allow a `DenyTypes` name.
- `DupeSettings` defaults: `MaxEntities 2000`, `MaxObjects 10000`, `MaxConstraints 600`,
  `SpawnRate 4`, `PasteCooldown 2s`, `MaxFileKb 8192`, `MaxSize 65536`, `MaxArea 30720`,
  `MaxScale 1000`, `MaxPackages 32`, `Strict false`. Config adds `SpawnersPerPlayer 5`,
  `SpawnerMaxEntities 50`, `SpawnerMaxConstraints 100`, `LoadMap 0`, `MapFileName ""`.
  `Strict true` refuses a whole dupe if anything was dropped.
- `DenyTypes` (never kept, before base-type guard): Player/PlayerData/Inventory/Loadout/...,
  GameManager, Ownable, Sandbox.PlayerController, CameraComponent, ScreenPanel, NetworkHelper,
  SpawnPoint, MapInstance, DirectionalLight, AmbientLight, SkyBox2D, Toolgun, Physgun,
  ViewModel, AmmoPickup, HealthPickup, and any `Sandbox.Npcs.` prefix. `DupeGuard` checks the
  built components again by base type (`Player`, `BaseCombatWeapon`, `BasePickup`,
  `CameraComponent`, etc.) and removes them — so a renamed/subclassed denied type still can't
  get through. `Ownable` is removed in validation and set again on paste.
- Captions of relevant code comments confirm design intent: validator keeps "every component
  from any addon … with all of its data, like AdvDupe2 in GMod, so nothing has to be set up for a
  new addon"; removed are event hooks (ActionGraph delegates that would run file logic on the
  host), links to objects outside the dupe, prefab instances, denied types. Floats/tags/scale are
  clamped; reserved tags (`world`, `player`, `noclip`, `map`, `debris_world`) are stripped.

### Capture (copy)

- Tool flows call `DupeCapture.Contraption/Area/Everything(...)` (host): these collect objects
  with `LinkedGameObjectBuilder`, `RejectPlayers = true`, filter by `OwnableExtensions.HasAccess`,
  then `FollowNoCollides` and `FollowReferences`, then `AddWorldAnchors`. `FollowReferences`
  reads **serialized component JSON** for `{"_type":"gameobject"|"component","go":guid}` at any
  depth and pulls in player-spawned (`Ownable`) objects referenced by components, both ways,
  until closure. This works for any addon without knowing its types (AD3 comment) — so ACE link
  components holding GameObject/Component references will pull their targets into the copy
  automatically (access permitting). Plain string GUIDs are *not* followed.
- `SerializeAsync(objects, frame, task, progress)` takes the roots and writes each with
  `GameObject.Serialize()`. Prefab instances are rebuilt in a throwaway editor scene and
  "unprefabbed" so every component is written out (the validator rejects foreign prefab
  instance data/patches). One object's serialization includes its children (`Children`).
- Positions/rotations/scales are stored relative to the capture frame; bounds become preview
  models. Spawn-menu entities (`.sent`/`.prefab`) get `AdvEntity`/`AdvWeapon` root keys;
  the entity is spawned for real on paste (`DupeEntity`), and only a listed set of settings is
  copied from its parts.
- Script components: capture is the engine's `GameObject.Serialize()`; for a `.csx` component the
  engine writes `"__type": "<simple class name>"` plus its serialized members (`[Property]`
  values; see live results for which members count). Our dev scene already shows
  `"__type": "DevProbe"`.

### Validation (sanitize)

- Every dupe (copied or uploaded) is sanitized on the host. Serialized ids are checked for
  uniqueness and non-empty; roots are removed if broken. Tags/flags/scale are clamped; stub
  children with no components (bones/anchors) pruned in entity mode; root `NetworkMode` forced to
  `Object`.
- Component types: denied by name → dropped; when `AllowUnknownComponents` is true, any other
  type is allowed, with `allowed = null` meaning **all keys except event hooks**. Event hook
  names (`DupeSchema.Events`: OnComponent*, OnTrigger*, OnBreak, …) are removed. A value shaped
  like an ActionGraph (`Nodes` + `Links`/`__version`) or a path ending in `.action` is removed
  at any depth. References (`_type` gameobject/component, `go` not an id in the dupe) are set to
  `null` and counted (`ClearedReferences`); nested arrays/objects are scrubbed too.
- Joints and link helper types are classified: `Sandbox.FixedJoint/HingeJoint/BallJoint/
  SliderJoint/SpringJoint/UprightJoint/WheelJoint` plus `ConstraintCleanup`, `ManualLink`,
  `BallSocketPairEntity`, `LengthConstraintEntity`, `LightToolRope`, `MotorEntity`,
  `Sandbox.VerletRope`. A non-joint link whose other end is outside the dupe is dropped; a joint
  with an external end loses that reference (null) and anchors to the world. A child helper
  whose link was dropped is removed. The old `FixedJoint` schema keys include Body, AnchorBody
  etc.; `DupeSchema.Joints` is also used by paste to lift helpers.
- `PhysicalProperties`/`MorphState` can be re-added at paste if missing. Report counts
  roots/objects/constraints, dropped types, cleared events/refs; strict mode turns any drop into
  refusal.
- Packages: `Cloud.ResolvePrimaryAssetsFromJson(objects)` works out needed cloud packages; the
  client list isn't trusted.

### Paste (deserialize)

- `DupePaste.RunWith(dupe, destination, owner, options, task, keepGoing, problems, progress, entities)`:
  `DupePasteOptions` controls freeze mode (0 all frozen / 1 as saved / 2 unfrozen), constraints,
  parents, disable-parent-physics, sort-constraints, protect (noclip tag during paste), rate,
  and an `OnSpawned` callback. `DupePaste.Run(dupe, destination, owner, freezeMode, constraints, …)`
  is the simpler overload.
- Every `__guid` anywhere is collected and mapped to a new GUID (`DupeJson.CollectGuids`), then
  `DupeJson.Replace` rewrites **every string value that parses as a mapped GUID**, across all
  keys and nesting — including `component_id`, `go`, and arbitrary string fields. This is how
  internal references (and raw GUID strings stored in custom components) are remapped.
- **Script components**: paste builds `new GameObject(false)` and calls
  `go.Deserialize(json, options)` (roots) / `go.Deserialize(linkJson)` (lifted constraint
  helpers), then `NetworkSpawn`. The engine resolves each component's `__type` through the type
  library, so a component class must be loaded on the host. Missing types are the main risk
  (likely a whole-object/paste problem reported via `problems` + console; not yet tested live).
  Component ids are new after paste (the GUID map replaces them).
- Objects are spawned in phases: helpers lifted out; props without cross refs spawn per frame;
  the rest + constraints in one batch (so both ends exist); spawned-entity roots via
  `DupeEntity.Create`/`Apply` (matches parts by type/name, applies changed settings only);
  bodies get their saved motion back unless freeze mode 0. Bodies are frozen while spawning;
  vehicles/npcs are never frozen.
- `DupeGuard.Strip` runs after deserialize, before enabling/network: removes forbidden base
  types; merged `Ownable` set; `Prop`/`ModelRenderer` etc. normal. Failed objects are skipped with
  a `problems` entry, not necessarily the whole paste (pasting is per-root try/catch).

### What ACE needs for persistence (from the above + Core's constraints)

- Keep **component class names stable** — they are the serialized `__type` and part of the
  data contract. Renaming a shipped component is a data migration.
- Persist configuration only in `[Property]` members; keep runtime state (caches, registry
  references, delegates/callbacks) out of serialized members. `AceWorld` is rebuilt locally and
  must not be serialized.
  **Live-verified (runs 1–2):** a `.csx` component serializes `[Property]` **properties and
  fields**; public fields/properties without `[Property]`, an unmarked auto-property, and a
  `[Sync]`-only property are absent from the capture JSON and come back as defaults after paste.
  `[Sync]` is networking, not persistence.
- `Component.Id`/`GameObject.Id` are the identity; AD3's remap gives fresh ids on paste and
  rewrites internal references. Do not hex-encode custom ids as strings and expect them to stay
  untouched if they happen to equal an object/component GUID; other strings survive.
- References to objects outside the copied set become null by design — ACE link/contraption
  components must tolerate null targets and re-derive them from the local `AceWorld`/scene.
  References to props in the same contraption can be pulled into capture by AD3's
  `FollowReferences` when copying via the tool (requires props to have `Ownable` and access).
- `AllowUnknownComponents` is a server setting: on a host that sets it to false, ACE components
  would be dropped unless that host lists every `Ace*` type + key in `AllowComponents` (could be
  documented as a server requirement if it ever happens; default is safe).
- Tags survive (except reserved ones) — `ace`, `nostack` are fine.
- Engine event hooks are stripped by design; do not rely on a serialized delegate to re-run
  logic. Use `[Sync]`/RPIs and OnEnabled hooks.

### Live round-trip probe

`tests/integration/projects/ad3_persistence` builds a rig and runs the full pipeline; expected
lines and checks are listed in `tests/integration/README.md`. It covers: values, lists,
GameObject/Component/Rigidbody/list references, raw string GUIDs, external refs, tags, parented
child, official-style weld, `AceSelfTestEntity` (`[Property]` Label + `AceWorld` registration),
and field/property serialization variants (`[Property]` field, plain public field, plain
auto-property, `[Sync]` property, unmarked auto-property). Live results below when the Lead runs it.

## 3. Adopted-addon interop (P0-02)

### Runtime component/type discovery

- `TypeLibrary.GetType("Name")` returns a `TypeDescription` (also `GetTypes<T>()` to enumerate
  types deriving from `T`). Confirmed **in shipped script addons**:
  - AD3 `dupespawner.csx`: `TypeLibrary.GetType("WireNode")` → `if (type == null) return;` →
    `GameObject.Components.Create(type, true)` → uses the created node (ports) and destroys it
    if the spawner is removed. This is exactly the optional-dependency pattern ACE should use for
    Wirebox/Pips integration.
  - Wirebox uses `TypeLibrary.GetType(typeName)`, `TypeLibrary.GetPropertyValue`, and keeps its
    own metadata table keyed by class name; `Component.ToString()` is documented there as giving
    the type name (used instead of `GetType()`, which scripts cannot call).
  - Tool Tweaks uses `Game.TypeLibrary.GetSerializedObject(...)` for settings sheets.
- Our `interop` stage's `ItInteropProbe` performs the same lookups against AD3/Precision Tool/
  Stacker/Wirebox/Tool Tweaks classes, enumerates `TypeLibrary.GetTypes<ToolMode>()` (the global
  tool registry the toolgun reads), creates a component by `TypeDescription`, sets/reads a
  property via `TypeLibrary.SetProperty/GetPropertyValue`, and finds it on the object by
  `ToString()` name. Expected `[ItInterop]` output is documented in `tests/integration/README.md`.
- Direct compile-time references to another script addon's classes do resolve **when both source
  trees are in one project** (`ItCrossSourceProbe.csx` references `AdvDupe3Tool`, `PrecisionTool`,
  `StackerTool`, `WireNode`). That is a combined-project fact, not a deployment strategy:
  published ACE should avoid hard dependencies on adopted classes so it still loads if one is
  absent. The adopted addons themselves are independent (no `CodePackageReferences` in their
  metadata) and Wirebox is optional to AD3.
- **Dependencies:** none needed for runtime type lookup by name. Loading the other addon's types
  does require that addon to be installed/mounted (`PackageReferences` on published addons, or
  Workshop subscription for the game). In staging, all copies load into one script assembly, so
  class names must be globally unique — the harness rejects duplicate type names (this matters
  because adopted addons use no namespaces).

### Component contracts ACE will rely on

- AD3 persists unknown script components automatically (section 2); the contract is class name +
  `[Property]` keys + tags. No allowlist/config change is needed for ACE on defaults.
- Wirebox discovery by type name (`WireNode`) and by `[SignalInput]`/`[SignalOutput]`/component
  properties: AD3 adds a node at runtime and calls/converts ports; ACE can do the same or expose
  native Pips signals. (Runtime test with ACE/Pips signals is later work, not part of this task.)
- Toolgun/tool claims: each addon registers `ToolMode` classes globally (AD3, PrecisionTool,
  StackerTool, WirePlacementTool, ToolTweaks* confirmed in source). Two addons must not define the
  same class name; tool settings UI is drawn by the owner addon.
- Publish-time: if ACE later wants types from another package in compiled code, the package
  manifest has `CodePackageReferences`; for script-only addons with runtime discovery this is not
  required. For content/package dependencies use `PackageReferences`.

## Live verification

### AD3 round-trip (`it_ad3_persistence`) — run 1, 2026-12-15 17:15 (host, single editor)

Console (`read_console '{"filter":"ItPersist"}'`), exact sequence:

```
[ItPersist] rig built; capture starts in 1s
[ItPersist] capture begin: roots=2 idA=94abcdd7-... idB=24436c7e-... fields=True
[ItPersist] captured objects=2 bytes=17275 hasData=True hasAce=True
[ItPersist] capture ItPersistData snippet: ... "__type": "ItPersistData", "__guid": "...",
    "External": { "_type": "gameobject", "go": "c85802e2-..." },
    "ExternalComponent": { "_type": "component", "component_id": "06d826af-...",
        "go": "c85802e2-...", "component_type": "ItPersistTarget" },
    "Flag": true, "Label": "persist-42", "Names": [...], "Number": 1234, "Offset": "4,5,6", ...
[ItPersist] captured objects=2 ... (AceSelfTestEntity snippet: "__type": "AceSelfTestEntity", "Label": "ace-label-42")
[ItPersist] sanitize ok=True roots=2 objects=5 constraints=1 dropped=0 clearedRefs=2 clearedEvents=0
            summary=cleared 2 links to objects outside the dupe
[ItPersist] paste roots=2 problems=0
[ItPersist] FAIL unmarked auto property: got 'unmarked-auto' (default means it was not serialized)
[ItPersist] FAIL ItPersistFields.MarkedField (marked field) was not serialized
[ItPersist] FAIL ItPersistFields.PublicField (plain public field) was not serialized
[ItPersist] FAIL ItPersistFields.PublicAutoProperty (plain public property) was not serialized
[ItPersist] FAIL ItPersistFields.SyncedNumber ([Sync] property) was not serialized
[ItPersist] FAILED with 5 failed check(s)
```

No script compile warnings for the probes. **All AD3 persistence checks passed** except the
field/unmarked variants:

- **Verified:** simple values (string/int/float/bool/Vector3/Rotation), `List<string>`, `List<int>`,
  `GameObject`, `Component`, `Rigidbody`, `List<GameObject>`, `List<Component>` references; raw
  string GUIDs stored in a `[Property]` got remapped to the pasted object's new id; refs to
  objects outside the capture were cleared (sanitize reported 2, post-paste values null); tags
  `ace` + `nostack` survived; parented child survived; the weld helpers (`ConstraintCleanup` +
  `FixedJoint`) survived with `Body`/`Attachment` remapped to the pasted helpers; AD3's own
  `FixedJoint` constraint count = 1; `AceSelfTestEntity` was restored with `Label` and
  registered in `AceWorld`. Capture JSON shows `__type` is the **simple class name** and the
  component-reference shape (`_type`, `component_id`, `go`, `component_type`).
- **`[Property]` is required on script properties:** `ItPersistData.UnmarkedAutoProperty` was set
  to `"unmarked-override"` directly and came back as the constructor default `"unmarked-auto"`.
  A `[Property]` auto-property (`Label`, etc.) round-tripped.
- **Field variants need a rerun to interpret:** the four `ItPersistFields` checks were set with
  `TypeLibrary.SetProperty`, whose documented purpose is properties; it may not have set the
  fields at all. The staged probe was updated to set members by direct assignment, log the
  original values and the captured `ItPersistFields` JSON, then verify by direct reads. Result
  of run 2 goes below.
- **Test cross-talk:** an `AceSelfTest` component (added to the staged scene in the editor) ran
  at the same time; the pasted `AceSelfTestEntity` inflated its world count (4 vs 3) and its
  `OfType` check, so its run reported FAIL. That is not an ACE regression — the probe's own
  pasted-entity/AceWorld checks passed. Run one lifecycle probe at a time for clean evidence.

### AD3 round-trip — run 2 (field variants, direct assignment)

Run 2, 17:20:49–50, after updating the probe to set members by direct assignment (and deleting a
stray `AceSelfTest` object from the staged scene):

```
[ItPersist] fields before capture: MarkedField='marked-value' PublicField='public-field-value'
            PublicAutoProperty='public-auto-value' SyncedNumber=123
[ItPersist] capture ItPersistFields snippet: "__type": "ItPersistFields", "__guid": "...",
            "__enabled": true, "Flags": 0, "MarkedField": "marked-value", "OnComponentDestroy": null, ...
[ItPersist] sanitize ok=True ... clearedRefs=2 clearedEvents=0
[ItPersist] paste roots=2 problems=0
[ItPersist] FAIL unmarked auto property: got 'unmarked-auto' ...
[ItPersist] FAIL ItPersistFields.PublicField (plain public field): got 'public-field-default'
[ItPersist] FAIL ItPersistFields.PublicAutoProperty (plain public property): got 'public-auto-default'
[ItPersist] FAIL ItPersistFields.SyncedNumber ([Sync] property): got 99
[ItPersist] FAILED with 4 failed check(s)
```

The four FAILs are the probe's **expected negatives**, now conclusive because the original values
were set by direct assignment and the captured JSON was logged:

- **`[Property]` on a public field serializes** (`MarkedField` appears in the capture JSON and
  round-tripped; no FAIL for it).
- **No `[Property]` = not serialized**, even when public and set: plain public field, plain public
  auto-property, unmarked auto-property, and a `[Sync]` property without `[Property]` all came
  back as constructor defaults. `[Sync]` handles networking; it does not make a member persist.
- Everything else in run 1 stayed green (paste roots=2, problems=0, same sanitize summary).

The probe source was then changed to treat these as informational expectations so future runs end
in `PASS`; the staged copy still reports the 4 intentional FAILs from this run. **Effective
result: AD3 round-trip PASS for the ACE persistence contract** — `[Property]` **properties or
fields** serialize; references remap; external refs null; tags/children/joints survive; ACE
components restore and register.

### Script networking (`it_sync_probe`, two clients)

Run 1 confirmed `[Sync]`, `[Sync(FromHost)]`, Query mode and `[Rpc.Host]`/`[Rpc.Broadcast]`; run 2
confirmed the `Network.Refresh` proof and the `ClientReady` handshake (see below). Note: `Network.Refresh()` is on `GameObject.Network`
(`NetworkAccessor.Refresh()`, `Refresh(GameObject)`, `Refresh(Component)`; XML docs), and shipped
addons call `go.Network.Refresh()` / `go.Network.Refresh(flame)` /
`if (Network.Active) Network.Refresh()`. A static `Network.Refresh` type was not found in the
engine docs/XML; the manager uses `gameObject.Network.Refresh(...)`.

First attempt (17:25): the project opened, script import finished, but no `ItSync*` component
types registered because `ItSyncChange.csx` used `[Change]` (see the TL;DR). The stage was
rebuilt with that file excluded and the scene cleaned of the stray `AceSelfTest` inherited from
the ACE template; second attempt follows.

### Script networking run 1 — host + spawned client, 17:29–17:32

Client log is `<engine>/logs/sbox.log` (the editor/host console is `sbox-dev.log`; the client
process opened `logs/sbox.log`). Host: `ItSyncProbe` loaded cleanly (no ChangeAttribute/Missing
Component warnings), started hosting at 17:29:55. The host's `Connection.All.Count > 1` became
true at ~17:30:54 and the 60s timeline ran 17:30:54–17:31:54 (Pre spawned, 8s extra,
16s Refresh(extra), 24s child, 32s Refresh(child), 40s extraB, 48s Refresh(), 60s done;
`Network.Refresh(...) active=True`, no errors). The spawned client (`sbox -joinlocal …`,
pid 64479) wrote its scene logs only from **17:31:51** — i.e. the connection existed ~57s before
the client's scene/scripts were live.

Confirmed from the client log (`ItSyncNet start host=False proxy=True networkActive=True`):

- **`[Sync]` owner-authoritative works on scripts:** 44 `CLIENT received HostCounter=N OwnerCounter=N*10 HostLabel=tick-N` lines (HostCounter 0→~102 over the run; Vector3 was also in the heartbeat, e.g. `Vector=97,0,0`). The host owns the objects so both `[Sync]` and `[Sync(FromHost)]` update.
- **Query mode works too:** 44 `CLIENT received HostPolled=N*100 (SyncFlags.Query)` lines. (Both setter and Query paths replicated; Query is a viable fallback, not a necessity.)
- **RPC works on script components:** client `RPC client calling HostPing(42)` at 17:31:54.899 → host `RPC host received HostPing value=42 caller=Ralph` → host `RPC broadcast received ClientPong value=43 host=True` → client `RPC broadcast received ClientPong value=43 host=False proxy=True` at 17:31:56.182. `[Rpc.Host]`/`[Rpc.Broadcast]` runtime + caller identity verified.
- **`[Change]` absent** as expected (component not staged; zero CHANGE lines).
- **`Network.Refresh` was NOT proven by run 1** (proven in run 2 below; the client was still loading
  during this run's timeline). The client's scene initialized at 17:31:51 with `ItSyncExtra … values=77/88/extra-77`, `ItSyncExtraB … values=123/extra-b` already present, and the watcher logged `SAW ItSyncExtra / ItSyncExtraB / child` at 17:31:54.9. All additions had happened host-side by 17:31:34; the client got the final state through late-join/initial spawn, not through the refresh calls. The calls themselves completed without console errors. A re-run with the timeline starting only after the client scene is live is needed for Refresh-specific proof.

Probe update for run 2 (staged): the host now waits for a `[Rpc.Host] ClientReady` handshake sent
by the client's `ItSyncProbe` ~2s after its scene is live (90s-after-connection fallback) before
spawning and starting the 60s refresh timeline; this should isolate which additions need which
refresh overload.

### Script networking run 2 — handshake-gated Refresh proof, 2026-12-15 21:29–21:30: PASS

Editor pid 186905 + spawned client 187571 (both closed); client log `<engine>/logs/sbox.log`
(line 326 marks the handshake). Exact sequence from the Lead's probe-run:

- **Handshake:** client sends `ClientReady` at 21:29:52.2363; host receives it at 21:29:52.2941
  and then spawns `ItSyncPre` + `ItSyncRefreshTarget` (watcher only). The host did not start its
  timeline on `Connection.All.Count > 1` alone; the client's scene was already live.
- **Component added without Refresh is NOT replicated:** host adds `ItSyncExtra`
  (77/88/extra-77) **without Refresh** at 21:30:00.3211; client heartbeats at 21:30:00.0663 and
  21:30:04.8204 show `extra=False`.
- **`Network.Refresh(Component)` propagates:** host calls `Network.Refresh(ItSyncExtra)` at
  21:30:08.2896; client logs `ItSyncExtra start host=False proxy=True values=77/88/extra-77`
  at 21:30:08.3498 and `refresh-target SAW ItSyncExtra` at 21:30:08.3765 (**~60 ms after the
  Refresh**; note the component's OnStart ran on the client even though its root property values
  arrived as part of the refresh).
- **`Network.Refresh(GameObject)` propagates:** the child `ItSyncLateChild` is added without a
  refresh at 21:30:16.2986; host calls `Network.Refresh(ItSyncLateChild)` at 21:30:24.2846 and
  the client logs `SAW child` at 21:30:24.8518.
- **`Network.Refresh()` (whole object) propagates:** after adding `ItSyncExtraB` without refresh,
  the whole-object refresh at ~21:30:32 makes the final client heartbeats report
  `extra=True extraB=True child=True` (both sides).
- **Std Sync/Query keep flowing throughout:** timeline completes tick-75; the client receives
  every `[Sync]` HostCounter/OwnerCounter value and every Query-mode HostPolled value, with
  final heartbeats `extra=True extraB=True child=True` on both sides.

**Conclusion:** post-join component/child additions are not network-replicated by default and
**require `Network.Refresh`**; `Refresh(Component)`, `Refresh(GameObject)` and `Refresh()` all
propagate within ~60 ms on this build. The `[Rpc.Host]` `ClientReady` handshake works (client→host
on the scene manager component). This closes the script sync contract: `[Sync]`,
`[Sync(SyncFlags.FromHost)]`, Query mode, `[Rpc.Host]`, `[Rpc.Broadcast]`, and all three
`Network.Refresh` overloads are now live-verified.

### Interop (`it_interop`) — run 1, 17:41–17:42

Project opened, play started. Confirmed:

- **Cross-source compile-time references work when the addons are in one script module:**
  `[ItInterop] cross-source refs compiled: advNull=True precisionNull=True stackerNull=True wireNull=True`
  (from `ItCrossSourceProbe`/`ItCrossSourceBoot`, which reference `AdvDupe3Tool`, `PrecisionTool`,
  `StackerTool`, `WireNode`). The console showed no `scripts/...` compile warnings for the staged
  scripts.
- Play logged `[ItInterop] start host=True`, then failed in the probe:
  `Breen.ScriptException: GetMember 'ClassName' is unavailable on TypeDescription for these arguments.
  The receiver resolved as an instance of 'Sandbox.TypeDescription'.` **Scripts cannot read
  `TypeDescription` members** (`ClassName`, `Title`, `FullName`, and likely `Name`/`Properties`).
  `TypeLibrary.GetType(name)` itself works and returns a usable description (AD3 passes it to
  `Components.Create`), but only the engine side can read its metadata. Type checks in scripts
  must therefore be "lookup returned non-null" plus component/interface checks on instances, not
  name enumeration.
- The probe was fixed (null-check lookup only; ToolMode registry enumerated/counted without
  reading members) and hotloaded; a play restart was requested for the full run. The probe also
  still needs to prove `GameObject.Components.Create(TypeDescription, true)`,
  `TypeLibrary.SetProperty/GetPropertyValue`, and find-by-`ToString()` for a dynamically added
  component. Results go below when available.

Run 2 (17:44:30–32, hotloaded fixed probe, no script warnings) — **full pass**:

```
[ItInterop] start host=True
[ItInterop] TypeLibrary resolved name=AdvDupe3Tool
[ItInterop] TypeLibrary resolved name=PrecisionTool
[ItInterop] TypeLibrary resolved name=StackerTool
[ItInterop] TypeLibrary resolved name=WireNode
[ItInterop] TypeLibrary resolved name=WirePlacementTool
[ItInterop] TypeLibrary resolved name=WireToolServices
[ItInterop] TypeLibrary resolved name=ToolTweaksDynamite
[ItInterop] TypeLibrary resolved name=ToolTweaksPhysicalProperties
[ItInterop] TypeLibrary resolved name=ToolTweaksWeightless
[ItInterop] TypeLibrary resolved name=ToolTweaksEditEntity
[ItInterop] TypeLibrary resolved name=ItInteropMarker
[ItInterop] TypeLibrary resolved name=AceSelfTestEntity
[ItInterop] TypeLibrary missing name=NoSuchTypeForProbe
[ItInterop] type-name lookup: 12 of 13 names resolved
[ItInterop] ToolMode registry enumerable count=118 (type names are checked through TypeLibrary.GetType above)
[ItInterop] dynamic create marker=True toString='ItInteropMarker'
[ItInterop] marker property readback='set-by-typelibrary'
[ItInterop] find by type-name string on object=True sameInstance=True
[ItInterop] done
```

So runtime type discovery by name works for every adopted tool/component class in the combined
project; `TypeLibrary.GetTypes<ToolMode>()` enumerates (118 types registered); a component can
be created from a `TypeDescription`; `TypeLibrary.SetProperty`/`GetPropertyValue` work; and a
component found by `ToString()` type name is the same instance. This validates the ACE interop
pattern (name lookup + null checks + dynamic create/props) without compile-time dependencies.

## ACE combat + AD3 dupe stage (task-19; live PASS 20:51, restaged 20:56)

`ace_combat_dupe` = Workshop AD3 (`advdupe3`) + `packages/ace/Assets/ace/**` (core, spawn,
contraption, damage, combat, data/guns, core/tools) + `ItAceCombatDupeProbe` +
`it/ace_combat_dupe.scene`; manifest `tests/integration/stages/ace_combat_dupe.json`; staged at
`tests/integration/_staged/it_ace_combat_dupe/` (106 files, 65 scripts; restaged 20:56 with Damage's `AceArmor.csx` persistence fix and Core's final `AceCombatTool.csx`). Console prefix `[ACECombatDupe]`.

Host-only sequence (full steps and expected lines in `tests/integration/README.md`): spawn 50mm
RHA plate + 100mmC AP gun via `AceSpawner` at z=2500, fire one scripted AP shot
(`{0.0, 0.0, 0.99}`, the Damage-verified non-lethal penetration), snapshot `AceArmor` fields and
`AceGun` config/AmmoCount, AD3 capture → sanitize → paste both roots (+2000 X, FreezeMode 1),
verify data/tags/spawn markers/AceWorld/graph parts, fire the **pasted** gun at the **pasted**
plate (health drops again, AmmoCount 6→5), then destroy all and assert AceWorld removal. It also
logs the captured `AceArmor`/`AceGun` JSON snippets, exercising the `[Property] + [Sync]`
serialization path. `AceArmor.OnStart` recomputes after paste and preserves the damage fraction;
that behavior is exactly what the field comparison asserts.

Coordination: Damage (task-18) confirmed the stable surface (`TryFire`, `TryFireFrom`,
`ApplyRoundImpact`; new `MaxAmmo`/`TryReload`/`SetRoundType`/`CanFire`/`ApplyCalcDamage`), the
scripted AP setup, and that sources are final for staging; Core confirmed the spawner signatures
and the new `SpawnGunProp` overload (probe uses the stable old overload and explicit property
assignment). **Offline compile:** `ItAceCombatDupeProbe` + all staged ACE scripts compiled with
0 errors under the engine-assembly csc recipe, with AD3 methods stubbed (shipped AD3 uses
engine-script-only late-bound calls that plain csc cannot compile). Live S&box compile + run is
the Lead's slot.

**Live result (2026-12-15 20:51, Lead probe-run): PASS.** Transcript
`/tmp/probe-run-it_ace_combat_dupe-20261215-205152.log`: spawn plate mass=10565.1; first shot
fired, outcome=penetrated, target=ItAceCombatDupePlate, damage=81.631, health
1023.423→941.792, ammo 7→6; snapshot RHA ductility 0 health 941.792/1023.423 armour 48.006/50
destroyed=False, gun 100mmC AP ammo 6/10; capture objects=2, hasArmor/Gun/SpawnMarks=True;
sanitize clean (roots=2 objects=2 constraints=0 dropped=0); paste roots=2 problems=0; pasted
armor health 941.792/1023.423 armour 48.006/50, pasted gun ammo 6/10; graph parts true (lone
parts, no contraption); second shot fired at the pasted plate with damage=81.631 and health
941.792→860.16, ammo=5; cleanup checked 4 entity ids; `[ACECombatDupe] PASS (...)`. The stage
was restaged at 20:56 with Damage's `AceArmor` persistence fix. A 20:55 rerun (transcript
`/tmp/probe-run-it_ace_combat_dupe-20261215-205548.log`) PASSED with the same values
(`first shot … damage=81.631 … health 1023.423 -> 941.792 ammo=6`, pasted `941.792/1023.423
armour=48.006/50`, second shot `health 941.792 -> 860.16 ammo=5`, cleanup 4 ids). **Timing
note:** that transcript (mtime 20:55:48) completed before the 20:56:05 restage that added the
AceArmor fix, so the final 20:56 stage has not itself had a live run; Damage states the
physics-unchanged path re-derives identically, and the probe's plate/gun masses do not drift
across the paste. Damage notes the AceArmor fix itself is live-proven end-to-end (20:57 run,
combat shots + dupe + graph in one stage), and ace_combat_dupe's physics-unchanged
path is identical by construction. A rerun on the final stage is a formality for the Lead if
desired.

## ACE combat state sync stage (task-20; live PASS 21:56)

`ace_sync` = `packages/ace/Assets/ace/**` + `ItAceSyncProbe` + `it/ace_sync.scene` (no AD3);
manifest `tests/integration/stages/ace_sync.json`; staged at
`tests/integration/_staged/it_ace_sync/` (82 files, 39 scripts). Console prefix **`[AceSync]`**.
Offline csc (ACE + probe, no AD3 stubs needed): **0 errors**. The stage was restaged at 21:36
after Damage's `AceArmor` replica hardening landed: `DerivedAreaCm2`/`EffectiveMassKg` are now
`[Property, Sync]` (the derivation snapshot replicates), and `AceArmor.OnStart` only recalculates
on the host (or when `MaxHealth <= 0`), so remote replicas keep synced Health/ArmourMm state.

Design (host and client both run `ItAceSyncProbe` on the startup scene object; manager RPCs
`[Rpc.Host] ClientReady` and `[Rpc.Broadcast] HostState(float health, float armour, bool destroyed,
int ammo)`):

- **Host flow:** waits for `ClientReady` (90s-after-connection fallback). Only after receiving it:
  spawns `AceSyncPlate` (50mm RHA, 5×200×200, frozen) and `AceSyncGun` (100mmC AP, 7 rounds via
  the `AceSpawner.SpawnGunProp` overload, then `SetRoundType("AP")` through the public API), logs
  baseline (`host t=0.00`), waits 5s, fires one scripted AP shot (`{0.0, 0.0, 0.99}`), logs and
  broadcasts final values, then destroys both props at `host t≈15.00`.
- **Client flow:** sends `ClientReady` ~2s after its scene is live; polls the network-spawned
  `AceArmor`/`AceGun` by name every 0.25s; logs first sight and a baseline after 1s; polls
  synced Health/ArmourMm/IsDestroyed/AmmoCount and logs every change; waits for the host report
  and two consecutive polls where its synced values match it. It asserts Health dropped from the
  baseline, AmmoCount decremented by 1, MaterialId/Ductility/IsDestroyed intact, and final
  values equal the host report (health/armour tolerance 0.1; ammo/destroyed exact). Final
  `[AceSync] client PASS (...)` / `FAILED` goes to the client log `<engine>/logs/sbox.log`.
- **Why this is a sync proof:** the client's scene is fully live before any prop exists, and the
  props are spawned only after the handshake. The client cannot get them from a late-join
  snapshot; it observes a pre-fire baseline and then the `[Sync]` updates. No `Network.Refresh`
  is involved; the only post-spawn additions are the ordinary `NetworkSpawn`s themselves.
  Manager RPC handshake and post-join networking were already live-verified in `it_sync_probe`
  run 2 (client `ClientReady` → host within ~60 ms; host→client `[Rpc.Broadcast]` verified on a
  script component); the `HostState` broadcast uses the same manager component and was proven in
  the live run below.

Exact live steps (for the Lead):

1. Open `tests/integration/_staged/it_ace_sync/it_ace_sync.sbproj` (single editor; no AD3/other
   stages needed).
2. `network_start_hosting` (enters play mode if needed). Host log:
   `[AceSync] host manager waiting for the client's ClientReady handshake (start a client instance)`.
3. `network_spawn_instance {"windowed":true}`; wait for the client to join. The client's manager
   sends `ClientReady` ~2s after its scene is live; host logs
   `[AceSync] host received ClientReady from <name> ... spawning next frame`.
4. Wait ~20s (or until the host cleanup line at `t≈15`). Host console filter `AceSync`; client
   log `<engine>/logs/sbox.log` filter `AceSync`.
   Expected host: `host t=0.00 spawned ... health=1023.423/1023.423 armour=50.000/50.000 ... ammo=7/7`,
   `host t=5.00 fire OK ... target=AceSyncPlate damage=81.631 ... health=941.792/1023.423 armour=48.006/50.000 ... ammo=6`,
   `host t=5.00 report broadcast health=941.792 armour=48.006 destroyed=False ammo=6`,
   `host t=15.00 cleanup: destroyed plate + gun`.
   Expected client: `client t=... first saw ...`, `baseline ... health=1023.423 ... ammo=7`,
   `client received host state report: health=941.792 armour=48.006 ... ammo=6`,
   `observed ... health=941.792/1023.423 ... ammo=6 hostReport=True`,
   `final: health=1023.423 -> 941.792 (host 941.792); armour=50.000 -> 48.006 (host 48.006); ammo=7 -> 6 (host 6); ...`,
   `[AceSync] client PASS (Health dropped from 1023.423 to 941.792, AmmoCount 7 -> 6, material/ductility intact, final equals host report)`.
5. Failure modes to watch (client logs `[AceSync] client t=... <reason>` then
   `client FAILED with N failed check(s)`): no host-spawned objects (handshake/delivery),
   baseline already post-fire (host fired before client baseline; host waits 5s after spawn so
   this would mean serious lag), Health did not drop, AmmoCount did not decrement, values differ
   from the host report (sync or client recalc issue), or timeout at 40s. Send host+client
   `[AceSync]` lines to Integration/Damage.

### Live result — 2026-12-15 21:56: PASS

Clean rerun after the initial slot race: editor **216007** + client **216457**, both closed. Log
sequence:

- **Client startup / handshake:** `[AceSync] client manager started` at 21:56:06;
  `client t=2.04 sending ClientReady RPC` at 21:56:19.1041; host logged
  `[AceSync] host received ClientReady from Barney at host t=0.00; spawning next frame` at
  21:56:19.
- **Host spawn (after the handshake):** `host t=0.00 spawned plate + gun` — health
  1023.423/1023.423, armour 50.000/50.000, material RHA, ammo 7/7, `SetRoundType(AP)` ok.
- **Host fire:** `host t=5.02 fire OK ... damage=81.631 ... health=941.792/1023.423
  armour=48.006/50.000 ammo=6`; then `report broadcast health=941.792 armour=48.006
  destroyed=False ammo=6`.
- **Client:** first sight + `baseline: health=1023.423/1023.423 armour=50.000/50.000
  material='RHA' ductility=0 destroyed=False ammo=7`; `client received host state report:
  health=941.792 armour=48.006 destroyed=False ammo=6` at 21:56:24.6620; then observed/final
  match and `[AceSync] client PASS (Health dropped from 1023.423 to 941.792, AmmoCount 7 -> 6,
  material/ductility intact, final equals host report)`.
- **Host cleanup:** `host t=15.01 cleanup: destroyed plate + gun`.

**Slot race observed:** the first `ace_sync` attempt was interrupted when a concurrent
`probe-run` closed the `ace_sync` editor (pid 214906) mid-handshake. The `probe-run` flock only
serializes probe-run vs probe-run; manually hosted two-client runs (`network_start_hosting` +
`network_spawn_instance`) need an announced window and must not overlap another agent's
probe-run. The clean rerun above passed; both the `HostState` broadcast and `[Sync]` polling are
now proven post-join.

## Follow-ups

- **Sync contract closed:** the handshake-gated `Network.Refresh` proof passed at 21:29–21:30
  (run 2). Additions after join require Refresh; `Refresh(Component)`, `Refresh(GameObject)` and
  `Refresh()` propagate in ~60 ms. The original three stages have been run live.
- **Task-19:** `ace_combat_dupe` PASSED at 20:51 and 20:55. The stage was restaged at 20:56
  with Damage's AceArmor persistence fix. The only formality: the 20:55
  `ace_combat_dupe` transcript predates the 20:56 restage that added the AceArmor fix; Damage
  states the physics-unchanged path re-derives identically, so a rerun on the final stage is
  optional. The Lead may schedule a clean rerun with the next integration slot.
- **Task-20 complete:** `ace_sync` **PASSED live at 21:56** — two-client post-join ACE combat
  state sync (`ClientReady` handshake, host spawns/fires after it, client `[Sync]` baseline →
  Health 1023.423→941.792, AmmoCount 7→6, material/ductility intact, final equals host report;
  `HostState` broadcast and `[Sync]` polling both proven). `Network.Refresh` proof also complete
  (run 2). Slot protocol: probe-run's flock does not guard manually hosted network runs; announce
  a window before `network_start_hosting` + `network_spawn_instance`, because a concurrent
  probe-run can close the editor mid-handshake.
- Core/Lead: fold the verified persistence wording into the contracts — `[Property]` on
  properties **or fields** is required; `[Sync]` alone does not persist; AD3 paste assigns new
  object/component ids and remaps references (ids are stable within a saved instance, not across
  a duplicate paste).
- Before public release: create real `PackageReferences` for adopted addons, test on a Workshop
  host, and re-audit licenses of any staged-only sources (Tool Tweaks copy).
