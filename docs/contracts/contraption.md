# ACE contraption graph — contract (frozen v1.0)

Status: **FROZEN v1.0 — 2026-12-15**, after the live `AceContraptionSelfTest` PASS in ACE on S&box
build 26.12.15a. Owner: Core (task-12); frozen by Lead. Build against this contract; proposed changes
need a Lead migration note (see [README.md](README.md), change process).

## Provenance note (kept for traceability; licensing decision recorded)

The behaviour/algorithm here ports the GMod **CFW — Contraption Framework** (ACF-Team,
`https://github.com/ACF-Team/CFW`, reference commit `bf104ac2ae5b9238187002e77fa9abe9271dfd90`,
2026-11-25) plus ACE's CFW extension (`lua/cfw/extensions/ace_sv.lua` in ACE). **CFW's licence is
GPL-3.0**; ACE itself is MIT. The S&box implementation is new C# written by reading CFW semantics,
not a copy of its Lua, but its connect/merge/split/flood behaviour deliberately mirrors CFW.

**User decision (2026-12-15):** licensing review of the ACE/ACF scene is explicitly out of scope;
treat MIT as safe, do not gate work on licensing, do not contact ACE/ACF authors, and do not spend
agent time on legal remediation. Keep this provenance note for internal traceability only. (The
CFW reference repo is still GPL-3.0 on paper; this note is not legal advice.)

## Model

- **Part** (CFW `ent`): a GameObject with an enabled `Rigidbody` or `AceEntity` component.
  Helper GameObjects (weld/rope/filter anchors, `ConstraintCleanup`, etc.) that have neither are
  **not** parts; they resolve to their owning part through `GameObject.Parent`.
- **Scene scope:** the graph covers every physical part in the scene, including unrelated rigs
  that the official Sandbox play scene may spawn (live test scene had a player-like `Player` body
  and a 16-bone `gore_rehearsal_corpse` with jointed bones, plus `gore_chunk` debris). These form
  legitimate contraptions under physical-connectivity rules. They are **not filtered** by name or
  tag today; ACE consumers must select what they care about via AceEntity/AceType (e.g.
  `AceContraption.AceEntities`), and tests must not assume the scene contains only their objects.
  Excluding characters/ragdolls by component/tag is a possible later refinement, not a V1
  requirement. (In GMod, players/NPCs are excluded from CFW parent families and ragdoll bones
  are not separate entities; S&box ragdolls are GameObjects with Rigidbodies/Joints.)
- **Part id**: `GameObject.Id` (Guid). Stable for the lifetime of an object and within a save;
  AD3 paste creates new ids and remaps internal references (frozen core contract v1.1).
- **Edge**: CFW-style connection between two parts with a **count**. Multiple joints/links between
  the same pair stack like CFW links; removing one does not split while the count is > 0.
- **Contraption**: one connected component. It is a plain runtime object (not a component, not
  serialized). Its `Id` is a new Guid per session; the surviving contraption keeps its `Id` through
  adds, merges and splits. It is **not** stable across scene reloads or dupe pastes.
- The graph is a **local view on every machine** derived from the scene, like AceWorld. Gameplay
  mutations remain host-authoritative. Nothing here adds RPC/Sync; no multiplayer behaviour is
  asserted beyond each machine building the same shape from the same scene state.

## Edge sources (`AceContraptionGraph.RefreshNow`)

Every refresh rebuilds the desired edge counts from the scene and diffs them into the live graph.
Edges come from exactly these sources:

1. **Active joint components** — every enabled `Joint` component found in the scene except
   `PhysicsFilter`, while `IsBroken`/`StartBroken` are false. This covers FixedJoint (weld),
   HingeJoint, BallJoint, SliderJoint, SpringJoint (rope/elastic), WheelJoint, ControlJoint,
   UprightJoint and any custom Joint subclass.
   - Source endpoint = owning part of `joint.AnchorBody` if set, else `joint.GameObject`
     (then `joint.Object1` as a fallback).
   - Target endpoint = owning part of `joint.Body` (then `joint.Object2` as a fallback).
   - Resolving "owning part" walks the endpoint's `GameObject.Parent` chain to the nearest part,
     so both stock shapes work: joint on a helper child whose parent is prop A, body = helper/prop
     B; and single-anchor joints (Tools A Multi-Parent, Tools B Stacker) where `Body` is the other
     prop root.
   - A joint with no valid target (world anchor) or both endpoints resolving to the same part adds
     no edge. Broken joints are ignored until they become active.
   - **`PhysicsFilter` is not a connectivity link.** It is a Joint subclass used for no-collide
     collision suppression (stock NoCollide, Multi-Parent nocollide, Stacker nocollide). It does
     not join contraptions. (Matches GMod: NoCollide never connected CFW.)
2. **Hierarchy parenting** — every part links to its nearest **part** ancestor in its
   `GameObject.Parent` chain (non-part helper/group nodes are skipped). One edge per such link.
   Tools A parents with `child.SetParent(parent, true)`; Stacker never parents; stock tool anchor
   children are not parts and therefore do not create part-to-part edges.
   - A child part whose parent chain contains no part gets no parent edge.
   - **S&box root nuance:** root GameObjects report a Parent (the scene root GameObject, whose name
     is the scene name), not null. Parent-edge detection skips non-part ancestors, so root objects
     correctly get no parent edge. Baseplate and physical-parent rules below account for this.
   - Parent cycles are bounded (1024 steps) for safety; the engine normally prevents them.
3. **Explicit manual links** — each enabled `AceContraptionLink` component contributes one edge
   from its owning part to the owning part of its `Target` GameObject. It is the escape hatch for
   tool/system link shapes that are neither a Joint nor hierarchy parenting. Standard tool code
   must not add it; Tools A and B confirmed they use only stock joints/parenting and
   `PhysicsFilter` for no-collide.

Physics filters and Appearance/property components do not affect connectivity. Disabling a
joint/filter/link or a Rigidbody/AceEntity makes it disappear from the next scan, which removes
its edges.

## Refresh and lifecycle

`public sealed class AceContraptionGraph : GameObjectSystem` — one per scene, auto-created and
disposed with the scene (same verified mechanism as `AceWorld`). Access:
`Scene.GetSystem<AceContraptionGraph>()`. No static state.

- **Polling:** a `StartUpdate` listener refreshes at most every `RefreshInterval = 0.2f` seconds
  using `Time.Delta`, only while `Game.IsPlaying` and the scene is not an editor preview. It also
  refreshes immediately when `AceWorld.EntityAdded`/`EntityRemoved` fires (the graph subscribes
  lazily once AceWorld exists).
- **Tools may call `RefreshNow()`** after changing links/parenting/joints for same-frame
  visibility. Re-entrant calls from callbacks are ignored. Tools A/B deliberately do not depend
  on ACE types; the poll picks up their changes (up to ~0.2 s + frame latency).
- The full scene is scanned each refresh (`Rigidbody`, `AceEntity`, `Joint`,
  `AceContraptionLink` components). Topology is updated **incrementally**: the desired edge-count
  map is diffed against the live one; only count increases (connect) and decreases (disconnect)
  are applied. Additions are applied before removals to avoid transient splits when a part is
  reparented between two parts of the same contraption.
- Deterministic batch ordering: keys are sorted Guid-string pairs; changed edges are applied in
  that order. Exact CFW event order for simultaneous changes in one poll is not replicated
  (CFW processed Lua events in engine order). Final topology and per-connection callback ordering
  are CFW-like. **A single refresh can add several connections at once; depending on the sorted
  edge order it can create several contraptions and merge them** (so a five-part weld chain may
  fire more than one `ContraptionCreated`/`PartAdded` pair and one `ContraptionMerged` before it
  settles). This is the same incremental link semantics, just batched; event counts are not a
  stable function of final topology. Consumers must treat callbacks per applied connection, not
  per scene operation. Tools wanting CFW's one-connection-at-a-time event stream can call
  `RefreshNow()` after each connection.
- Edge kinds (joint/parent/manual) are not part of the visible count except for baseplate joint
  degree; a pair with a joint and a parent link counts as two connections, as CFW would.

## CFW lifecycle semantics (verified to match CFW's own tests conceptually)

Callbacks are public `Action<...>` auto-properties on the graph (scripts reject C# `event`).
Subscribe with `+=`/`-=`; assigning replaces all listeners. They fire locally on the machine
where the refresh runs. No gameplay mutation belongs in them.

| CFW hook | C# callback | Arguments / timing |
|---|---|---|
| `cfw.contraption.created` | `ContraptionCreated` | `(contraption)`. Fires when the contraption is registered and still empty, before any `PartAdded`. |
| `cfw.contraption.entityAdded` | `PartAdded` | `(contraption, part GameObject)`. Fires after the part is a member and part→contraption lookup points at it; `contraption.Count` already includes it. |
| `cfw.contraption.entityRemoved` | `PartRemoved` | `(contraption, part GameObject)`. Fires after removal; `Count` already excludes it. If the last part left, the contraption is then removed. |
| `cfw.contraption.merged` | `ContraptionMerged` | `(absorbed, survivor)`. After every absorbed part was `PartAdded` to survivor. No `PartRemoved` for absorbed members (CFW does not fire them). The absorbed contraption has `IsRemoved == true`, is out of the registry, and keeps its old member table for inspection. |
| `cfw.contraption.split` | `ContraptionSplit` | `(original, newContraption)`. After the new contraption was created (its `ContraptionCreated` fires first with 0 parts) and the moved parts were `PartRemoved`/`PartAdded`. |
| `cfw.contraption.removed` | `ContraptionRemoved` | `(contraption)`. After its last part was removed; it is unregistered and `IsRemoved == true`. |

Topology rules:

- **Connect two lone parts:** `ContraptionCreated` (empty), then `PartAdded` A, `PartAdded` B.
- **Connect a lone part to an existing contraption:** only `PartAdded` for the lone part.
- **Connect two contraptions:** merge; the larger survives (by part count). **Tie-break (our
  deterministic choice, differs from CFW's argument-order tie):** the contraption whose `Id` Guid
  sorts lower survives. Every absorbed part gets `PartAdded` on the survivor, then
  `ContraptionMerged(absorbed, survivor)`.
- **Remove a connection:** if its count > 1, only the count drops, no topology/callback changes.
  If the count reaches 0, both endpoints lose adjacency; any endpoint with no other links is
  removed (CFW `link:Remove` behaviour). If either endpoint was popped, **stop** — no flood fill
  and **no split event** (a two-part contraption dissolved by removing its only link produces
  `PartRemoved`/`ContraptionRemoved`, not `ContraptionSplit`, as in CFW). Otherwise flood-fill
  from the remaining sides: still reachable ⇒ nothing; not reachable ⇒ the **smaller side** moves
  to a new contraption (`ContraptionCreated` for the new one first), then
  `ContraptionSplit(original, new)`. **Tie-break for equal side sizes:** the side whose lowest
  part-id string sorts first moves.
- Ids of parts and survivor contraption are preserved; ordering inside a batch is deterministic
  by Guid string.
- `PartAdded` callbacks during a merge are for the moved parts only; the survivor's existing parts
  do not re-fire.

## `AceContraption` API (runtime, read-only to consumers)

| Member | Meaning |
|---|---|
| `Guid Id` | Stable per-session identity (survives add/merge/split on the surviving object). Not serialized. |
| `bool IsRemoved` | True after merge/removal. Do not use a removed contraption for gameplay. |
| `int Count` | Member part count. |
| `IReadOnlyList<GameObject> Parts` | Snapshot of member parts, sorted by part id. |
| `float Mass` | Live sum of member effective mass: `Rigidbody.MassOverride` when > 0, otherwise `Rigidbody.Mass` (parts without Rigidbody contribute 0). Live test finding: a freshly created frozen body can report `Mass=0` while `MassOverride=5`; the override is authoritative. Not cached; no mass-changed callback. |
| `IReadOnlyList<AceEntity> AceEntities` | Live list of AceEntity components on member roots (sorted by `AceType`, then component id). |
| `IReadOnlyList<GameObject> BulletFilter` | Member roots that carry at least one AceEntity component (CFW ACE extension semantics). Plain armor props without AceEntity are not included; use `Parts` if all members are needed. Not yet wired into any S&box trace. |
| `GameObject GetACEBaseplate()` | Hierarchy-unparented member with the most joint edges (all non-PhysicsFilter joints count); fallback any hierarchy-unparented member with a Rigidbody; else null. "Unparented" means no **part** ancestor — root GameObjects (Parent = scene root GameObject) and parts under non-part groups qualify; Multi-Parented parts do not. Computed live. |
| `bool Contains(GameObject/Guid)` | Membership test. |

`AceContraptionGraph` lookups for damage/ordnance/tools:

| Member | Meaning |
|---|---|
| `GetContraption(GameObject go)` | Resolves `go` to its nearest owning part, returns its contraption or null. Unconnected parts return null (CFW semantics: no contraption until connected). |
| `GetContraption(Guid partId)` | Lookup by part GameObject id. |
| `AreConnected(GameObject a, GameObject b)` | Same non-null contraption. |
| `GetOwningPart(GameObject go)` | Nearest self-or-ancestor part, skipping helpers; null if none. |
| `GetPhysicalParent(GameObject go)` | Topmost ancestor **part** of `go`'s owning part (the part itself when it has no part ancestor). Equivalent role to `ACE.GetPhysicalParent` (walk parents to the root); helper/group nodes are skipped; no 10-second cache. |
| `IsPart(GameObject go)` | True only for the part itself (helpers return false). |
| `Parts` | Snapshot of all currently known part candidates. |
| `Contraptions`, `ContraptionCount` | Live registry snapshot/count. |
| `GetJointDegree(Guid partId)` | Joint-edge count from the last refresh (baseplate rule). |
| `RefreshNow()` | Force a scan/diff now. |
| `ContraptionCreated`, `ContraptionRemoved`, `ContraptionMerged`, `ContraptionSplit`, `PartAdded`, `PartRemoved` | Callback auto-properties described above. |

`AceContraptionLink` (`Assets/ace/core/contraption/`): plain component with
`[Property] public GameObject Target`. Put it on a member part or helper; each enabled instance is
one connection. Target survives AD3 dupes via `[Property]`; graph state itself is rebuilt, never
serialized.

## Integration notes

- **AceWorld:** graph subscribes to `EntityAdded`/`EntityRemoved` to mark dirty; it does not
  modify AceWorld. Entities on member parts are found via `GetComponents<AceEntity>()`; a
  registered `AceEntity` on a part without Rigidbody still makes that GameObject a part.
- **Tools A (Multi-Parent):** confirmed `child.SetParent(parent, true)`; no-collide = helper child
  + stock `PhysicsFilter`; weld = helper child + stock `FixedJoint`, Body = parent prop; no
  custom connectivity components; polling is fine (they do not call RefreshNow). Disabling a
  child's colliders does not remove its Rigidbody/AceEntity, so it stays a part.
- **Tools B (Improved Stacker):** confirmed stock `FixedJoint` on helper child GOs with Body =
  target anchor/root, plus a cleanup component; no parenting; no-collide = `PhysicsFilter`;
  polling is fine; no dependency on ACE types.
- **Ordnance/damage (future):** use `GetContraption`/`GetPhysicalParent`/`Parts`/`Mass`; a gun's
  `BulletFilter` can be derived from `Contraption.BulletFilter`/`Parts` but S&box trace filtering
  must be implemented by the firing code. No missing-mobility code: graph never inspects engines,
  wheels or gearboxes.

## Live verification (2026-12-15)

Project `packages/ace/ace.sbproj`, ACE editor with only the startup Map + `AceContraptionSelfTest`
probe, play mode. Console (read with `read_console '{"filter":"AceContraptionSelfTest"}'`):

```
[ACE] AceContraptionSelfTest: begin (scene contraptions=0, parts=1; unrelated scene rigs are ignored by the checks)
[ACE] AceContraptionSelfTest: scenario 1 constructed (weld A-B, weld A-D, parent C->A, filter C-B)
[ACE] AceContraptionSelfTest: scenario 2 constructed (five-part weld chain)
[ACE] AceContraptionSelfTest: scenario 3 constructed (two-part and three-part chains)
[ACE] AceContraptionSelfTest: scenario 4 constructed (PhysicsFilter only)
[ACE] AceContraptionSelfTest: PASS (weld, parent, cycle, isolate, split, merge, filter, physical-parent, ACE entities)
```

That run verified, in the real engine: graph system auto-creation and access via
`Scene.GetSystem<AceContraptionGraph>()`; stock FixedJoint helper anchors resolved through the
owning-part chain; hierarchy parenting via `SetParent(..., true)`; manual `AceContraptionLink`
forming a redundant cycle without splitting; disabling a joint removing the isolated part
(PartRemoved, no split); disabling the redundant link; a five-part chain split 3/2 with
`ContraptionSplit(original,new)` and the expected created/added/removed callbacks; a 2+3 merge
with `ContraptionMerged(absorbed,survivor)` and moved parts re-added; `PhysicsFilter` not
connecting; baseplate selection A (root Parent is the scene root GameObject, handled); effective
mass 20 from four `MassOverride=5` frozen bodies; physical-parent resolution; AceEntity marker
showing up in `AceEntities`/`BulletFilter`; and `AceTags.Mark/IsMarked`.

Specifically discovered live and encoded in the implementation/contract:
- Root GameObjects' `Parent` is the scene root GameObject, not null ⇒ baseplate uses "no part
  ancestor", not `Parent == null`.
- `Rigidbody.Mass` can be 0 on freshly created/frozen bodies while `MassOverride > 0` ⇒ effective
  mass uses the override.
- The official Sandbox scene spawns unrelated rigs (`Player`, gore corpse bones, `gore_chunk`)
  after play starts ⇒ callbacks/baselines must be filtered to one's own parts; graph stays
  physically complete.

Reproduce: put `AceContraptionSelfTest` on a GameObject in the startup scene (`packages/ace`,
`Assets/tests/AceContraptionSelfTest.csx`), play, filter the console by its name, and wait ~10 s.
Remove the probe from saved scenes before shipping.

## Known gaps / follow-ups

- Polling (0.2 s) can miss sub-interval transients and adds scene-wide scan cost; measure on a
  large build scene and consider engine events/optimized candidate lists in Phase 1/2.
- Event order for simultaneous edge changes in one poll is deterministic but not identical to
  CFW's engine-order event stream; single-change behaviour matches CFW's rules.
- Baseplate uses joint-edge degree (all joint kinds) and "no **part** ancestor" (root GameObjects
  report the scene root as `Parent`, so `Parent == null` is not a valid test in S&box); CFW's
  per-constraint accounting is approximated by joint edges. Parent-linked-only parts with no
  Rigidbody can't be baseplate.
- `Mass` is computed on read and includes parented child bodies as separate parts; CFW's
  `totalMass` cache and `SetMass` hook are not ported. Effective mass prefers `MassOverride` when
  set because a not-yet-realised/frozen Rigidbody can report `Mass=0` (observed live).
- Unrelated scene rigs (ragdoll/gore/player props) appear as graph parts/contraptions and generate
  callbacks; no exclusions are applied. ACE consumers and tests must filter. The self-test counts
  only its own part ids/contraption ids and does not assume a baseline of zero contraptions.
- Root GameObjects have `Parent = scene root GameObject` (name = scene name) in S&box. Do not use
  `Parent == null` to mean unparented; use the owning-part chain. Baseplate/physical-parent logic
  follows this.
- `BulletFilter` semantics may need adjustment when ACE armor becomes an `AceEntity` component:
  CFW's filter included only class-prefixed ACE/ACF entities (not plain armor props). Currently
  defined as parts with any AceEntity. No trace filtering integration yet.
- No `GetPos`/`GetAABB`/`GetAltitude`/heat helpers from CFW/ACE extensions yet; add on demand.
- Static colliders (no Rigidbody) without AceEntity are not parts; engine joints attached via a
  custom shape not matching AnchorBody/GameObject + Body are only supported through
  `AceContraptionLink`.
- Multiplayer: each machine builds its own local graph; two-client sync/dupe tests and RPC
  behaviour are not done. The graph does not replicate itself.
- The graph includes unrelated scene rigs (gore/ragdoll/player props) by design; see Scene scope.
  This was confirmed live (the probe's baseline had a player part and the official play scene
  spawned a 16-bone gore corpse mid-run). If consumers need a character/ragdoll exclusion, that
  needs a reliable marker and is a follow-up, not implemented.


## What consumers may rely on (frozen surface)

- `Scene.GetSystem<AceContraptionGraph>()` per scene; no static state; graph rebuilt on scene load.
- Lookup API in the table above; callbacks are `Action<...>` auto-properties (subscribe with `+=`/`-=`).
- `Parts`/`AceEntities`/`BulletFilter` are snapshots; `Mass` is computed live; `IsRemoved` marks dead
  contraptions; `Id` survives add/merge/split on the surviving object but is not persisted.
- Edge sources: active non-`PhysicsFilter` Joints, part-to-nearest-part-parent hierarchy links, and
  enabled `AceContraptionLink` components. `PhysicsFilter` never connects parts.
- Baseplate: hierarchy-unparented (no part ancestor) member with most joint edges; fallback any
  hierarchy-unparented member with a Rigidbody; else null.
- Tools that only use stock joints/parenting/`PhysicsFilter` need no ACE dependency; they do not need
  to call `RefreshNow()` (the 0.2 s poll catches up); calling it just makes the change visible sooner.
- "Unparented" always means "no **part** ancestor" (helpers/groups skipped), never `Parent == null`.

## Contract change history

| Version | Date | Change |
|---|---|---|
| v1.0 | 2026-12-15 | Frozen from Core draft v0.2 after live self-test PASS. Fixed baseplate wording (no part ancestor, not `Parent == null`). |
