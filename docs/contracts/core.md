# ACE core contracts — v1.1 (frozen 2026-12-15)

Status: **FROZEN v1.1 by the Lead on 2026-12-15**, seeded from the Core-side draft and the live
`AceSelfTest` pass (S&box build 26.12.15a); v1.1 incorporates the AD3 persistence evidence from
[docs/reports/integration.md](../reports/integration.md). Source draft lives at
`packages/ace/Assets/ace/core/CONTRACTS.md`. Changes after freeze need a migration note.
Lead-owned index: [README.md](README.md).

## Runtime placement and script rules

- Addon logic is `.csx` under `Assets/`. ACE core lives in `packages/ace/Assets/ace/core/`, tests
  in `packages/ace/Assets/tests/`. There is no `Code/` for addon logic.
- No namespaces. Class names are global and must stay unique; every ACE runtime class starts
  with `Ace`. `AceDamage*`, `AceArmor*`, `AceRound*` belong to Damage (agreed).
- Static classes contain only `const`, `static readonly` and static methods. No static
  auto-properties, no mutable static fields, no `[ConVar]`/`[ConCmd]` (they do not register in
  scripts). Config/limits are component/tool `[Property]` fields or static readonly data.
- Per-scene state lives in per-scene components/`GameObjectSystem`s. No static dictionaries
  keyed by scene/game object (hot reload and scene unload leak).

## AceWorld — per-scene registry (GameObjectSystem)

`public sealed class AceWorld : GameObjectSystem`; S&box creates one per scene automatically
and disposes it with the scene. Access: `Scene.GetSystem<AceWorld>()`. There is no static
`Current` and no cross-scene state.

| Member | Contract |
|---|---|
| `Count` | Enabled registered ACE components on this machine |
| `All` | Snapshot list of those components |
| `Find(Guid componentId)` | Lookup by `AceEntity.EntityId` (`Component.Id`) |
| `OfType(string aceType)` | Lookup by C# class name, e.g. `"AceGun"` |
| `OnRoot(GameObject root)` | All enabled ACE components on one root |
| `Has(GameObject root, string aceType)` | Convenience for `OnRoot` + type |
| `EntityAdded` / `EntityRemoved` | Local callbacks (`Action<AceEntity>` auto-properties; script classes reject `event`) when an enabled component registers/unregisters |
| `EntityChanged` | Local callback (`Action<AceEntity, string>`) raised by `AceEntity.NotifyChanged(label)` |

Rules:

- Registration is **local to each machine**, not host-only: a networked prop's enabled ACE
  components register on host and clients; disabling/destroying unregisters. `AceWorld` is a
  view of enabled components, not a replicator.
- Callbacks are local notifications and may fire on any machine. Do not put gameplay mutations in
  them; mutations are host-authoritative (`Networking.IsHost` + `[Rpc.Host]`/`[Sync]` as
  appropriate, following AD3/Tool Tweaks patterns).
- After scene unload the whole system and its dictionary are gone. Nothing is cached globally.
- The `SceneLoaded` listener tries to log `[ACE] AceWorld ready on scene '...'` in non-editor
  scenes. The verified play-test output below did not include this line, so treat it as
  best-effort diagnostics; the `AceSelfTest` lines are the authoritative proof of readiness.
- Script classes reject C# `event`; use these public `Action<...>` auto-properties with `+=`/`-=`,
  or assign one delegate, and null to clear. This shape is runtime-verified.

## AceEntity — base component for ACE parts

`public class AceEntity : Component` (concrete: the script compiler rejected `abstract` on a component; virtual members still allow overrides).

| Member | Contract |
|---|---|
| `EntityId` | `Component.Id` (Guid from S&box serialization). Stable within an instance/save. AD3 paste creates new GameObject/Component IDs and remaps every matching GUID string (including raw GUID strings inside `[Property]` values); references to objects outside the captured set are nulled. Do not mint string ids |
| `RootId` | `GameObject.Id` (several ACE components may share a root) |
| `AceType` | Virtual property, default `"AceEntity"`. Reflection (`GetType`) is unavailable in script modules, so every concrete component **must override** it with its class name (e.g. `public override string AceType => "AceGun";`), ideally via a `TypeId` const. Class names remain the type ids |
| `World` | Cached `AceWorld`, null while disabled/unregistered |
| `Revision` | Local monotonic change counter (not networked/persisted) |
| `UniquePerRoot` | Virtual bool; true for components that may only exist once per root (future stacker policy) |
| `NotifyChanged(label)` | Bumps `Revision` and raises the local `AceWorld.EntityChanged` callback |
| `Register()` / `Unregister()` | Called from `OnEnabled`/`OnStart` and `OnDisabled`/`OnDestroy`; concrete code must not register manually |

Rules:

- Concrete gameplay components **derive from `AceEntity`**, override normal component hooks if
  needed, and call `NotifyChanged` after changing runtime state. They may add `[SignalInput]` /
  `[SignalOutput]` methods directly (native Pips); there is no E2 wrapper.
- Persisted per-instance configuration must be marked `[Property]` so S&box serialization and
  AD3 dupes carry it. Live AD3 run 2 (direct assignment, clean probe): `[Property]` works on
  **both properties and fields**; public members without `[Property]`, unmarked auto-properties,
  and `[Sync]`-only properties did not serialize. Constructor/runtime-only fields are transient.
- Runtime state that must be the same on all machines is host-authoritative; replicate with
  `[Sync]` (simple values) or RPCs (validated inputs, e.g. `[Rpc.Host]` then a broadcast), never
  by mutating registry entries directly.
- Type ids are C# class names. Renaming a shipped component class is a breaking change; treat it
  like a data migration. Keep gameplay data out of core (Damage owns generated data files);
  mobility components are future `AceEntity` subclasses and require no core edits.
- `AceSelfTestEntity` (`Assets/tests`) is the reference concrete subclass (overrides `AceType`) and is test-only.

## Logging

`AceLog.Info/Warning/Error` emit `[ACE] ...` through S&box `Log`. `AceLog.PlayInfo` logs only
while `Game.IsPlaying` (editor-quiet). Use these for all core/ACE runtime messages so console
filters and bug reports can key off `[ACE]`.

## Tags and classification

`AceTags` defines stable lowercase tags: `ace` (ACE root part), `nostack` (unique part that
stackers must refuse, agreed with Tools B), `ace_constraint` (tool-created constraint helper).
`AceTags.Mark/IsMarked/IsAcePart/MarkNoStack/IsNoStack` wrap `GameObject.Tags`.

The installed public API exposes tags, not collision-layer enums. Use tags for classification;
project collision rules may match tags. Do not add physics-layer helpers that pretend that API
exists.

## Tool helpers and undo

Tool modes derive from the engine `ToolMode` (as the adopted addons do). `AceToolkit` provides
`IsAceRoot`, `OwnerOf`, `CanEdit(root, caller)` (uses Sandbox's `Ownable`/`OwnableExtensions`
access check), and `PlayerKey`. Undo for tool actions uses `ToolMode`'s protected
`AddUndoObject(go, name, group)` (engine-provided, used by Stacker/AD3); modifications that the
engine undo stack cannot capture need an explicit ACE action record once tools define one. No
ConVar-based limits; limits/settings are tool/component properties or static readonly config.

## Extension seams (no implementation now)

- **Mobility (V1 deferred):** no engines/gearboxes/fuel/wheels/crew-seat driving code in core.
  Future mobility components derive `AceEntity`; nothing in `AceWorld`/`AceEntity` assumes a
  vehicle model.
- **Signals:** native Pips only. A future ACE signal facade (if any) must map onto Pips
  `[SignalInput]`/`[SignalOutput]` / Wirebox rather than inventing a parallel wire system.
- **Contraption graph (next task):** will be an `AceEntity`/system in this world; core reserves
  no component fields for it, and it can subscribe to `EntityAdded`/`EntityRemoved`.
- **Dupes/persistence:** AD3 is the standard (`AllowUnknownComponents` default). `[Property]`
  members serialize; IDs are stable within an instance/save but pasted copies get new IDs with
  internal references remapped (raw GUID strings included) and external references nulled. Live
  AD3 evidence verified custom components, GameObject/Component/Rigidbody references, lists,
  tags, parented children, weld + cleanup remapping, and that pasted ACE entities register in
  `AceWorld`. Do not add custom serialization to core unless AD3 round-trip evidence requires it.
- **Data:** raw fixtures live in `tests/fixtures/ace-data`, generated game data belongs under
  `Assets/ace/data/**` (Damage owns armor/rounds). Core ships no hardcoded armor/round values.

## Test recipe (live, Lead-run)

Project: `packages/ace/ace.sbproj` (scripts under `Assets/ace/core` and `Assets/tests`).

1. Open the project; check the console for `scripts/...csx(line,col)` warnings. Expected: none
   for the core/tests files. Read `scripts/ace/core/*.csx`, `scripts/tests/*.csx` warnings.
2. Add a probe object in the startup scene with component `AceSelfTest`:
   `create_game_object '{"name":"AceSelfTest","components":"AceSelfTest","position":"0,0,64"}'`
   (or add the component to any scene object), then `save_scene '{}'`.
3. `play_start '{}'`. Wait for the parent game (cold ~3.5 min).
4. `read_console '{"filter":"AceSelfTest"}'`. Verified in a clean editor session on
   2026-12-15 (Lead-run, S&box 26.12.15a); the play-test printed:
   - `[ACE] AceSelfTest: created root with two AceSelfTestEntity components`
   - `[ACE] AceSelfTest: registration checks done`
   - `[ACE] AceSelfTest: changed-event checks done`
   - `[ACE] AceSelfTest: disable checks done`
   - `[ACE] AceSelfTest: re-enable checks done`
   - `[ACE] AceSelfTest: destroy checks done`
   - `[ACE] AceSelfTest: PASS (lifecycle, registry, change/disable/enable/destroy)`
   No `FAIL`/`FAILED` or script warnings. (The `begin` and `AceWorld ready` lines may also
   appear; they were not part of the confirmed output.)
5. `play_stop '{}'`. Remove the probe object before saving real test scenes.

The self-test creates and destroys its own temporary root; it never saves and makes no network
mutations. If `AceWorld` is missing, it logs `AceSelfTest: no AceWorld system in scene (FAIL)`;
that would mean script `GameObjectSystem` auto-creation is unavailable and the Lead should be
notified before anyone builds on it.


## Verified runtime facts (S&box 26.12.15a, clean editor session)

The Lead ran the self-test in a freshly reopened ACE project on 2026-12-15 and reported:
`[ACE] AceSelfTest: PASS (lifecycle, registry, change/disable/enable/destroy)`. That single
play session verified all of the following shapes actually work at runtime, not just compile:

- script `GameObjectSystem` types are auto-created per scene and `Scene.GetSystem<AceWorld>()`
  returns the instance;
- script component inheritance (`AceSelfTestEntity : AceEntity`) and inherited lifecycle
  overrides (`OnEnabled`, `OnStart`, `OnDisabled`, `OnDestroy`) are dispatched;
- virtual property overrides (`AceType`) and `nameof(...)`-based type ids work;
- `Action<...>` auto-property callbacks subscribe with `+=`/`-=` and invoke;
- `Scene.CreateObject(true)`, `GameObject.AddComponent<T>()`, `Component.Enabled` toggling and
  `GameObject.Destroy()` behave as assumed for registry add/remove;
- `Scene.GetSystem<AceWorld>()` itself is callable from a script component.

Not exercised by that self-test (compiled clean, but still needs a first real use): the
`AceTags` / `AceToolkit` helper methods, `AceWorld.All`, `AceEntity.UniquePerRoot`,
`AceLog.Warning/Error/PlayInfo`, and `AceWorld.OfType` with a missing/unknown type. The
verification claims above are limited to what the passing test actually exercised.

The first play attempt failed with `Name 'AceLog' is unavailable in this script module` and
stale `GetType` errors after rapid hot edits. A clean project reopen fixed it without code
changes beyond the fixes listed below. **If a runtime "Name 'X' is unavailable in this script
module" error appears after adding/renaming script files, reopen the project before redesigning.**

### Script-language constraints met while building this core

These come from live compiler/runtime feedback on this build (also see `docs/dev-loop.md`):

- `abstract` script component classes are rejected (`Unsupported or duplicate type
  declaration`). `AceEntity` is concrete with virtual members.
- C# `event` declarations are rejected (`This syntax is not supported`). Use delegate
  auto-properties (above).
- `GetType()` is unavailable at runtime in script modules. Type ids must be explicit overrides
  (`AceType`), not reflection. `nameof(...)` is safe (compile-time).
- `async void` is unsupported; use `async Task`/`Task<T>`.
- `[ConVar]`/`[ConCmd]` do not register on script declarations; do not use them for config.
- No namespaces. Static classes may only contain static methods and const/static readonly
  fields (no static auto-properties or mutable statics).
- Cross-team limit for future RPC-bearing classes: an enum-typed `[Property]` with an
  enum-member initializer (`= Enum.Value`) together with any `[Rpc.*]` method on the same class
  triggers `Script class metadata requires literal arguments`; use an int or initialize the
  enum elsewhere.
