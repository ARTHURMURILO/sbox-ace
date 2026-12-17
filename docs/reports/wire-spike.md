# Wirebox BETA x ACE spike (task-36)

Date: 2026-12-16 02:55–02:59 (-03:00), engine **S&box 26.12.15b** (build-pr).
Owner: Integration. Status: **PASS live** — Wirebox BETA loads cleanly with ACE, stock
Button → AND gate (with Constant) → `AceGun` fire works through numeric wire ports, and the
wired five-root chain survives an AD3 capture/sanitize/paste with every `WireLink` remapped to
the pasted nodes and re-fires from the pasted Button. No production adapter code was added.

Transcript: `/tmp/wire-spike.log` (177 lines; full console, engine 26.12.15b).
Staged project: `tests/integration/_staged/it_wire_spike/it_wire_spike.sbproj`
(509 files / 116 scripts; AD3 `3848112733` + Wirebox `3845705274` + `packages/ace` `ace/**` +
the spike project). No files under `packages/ace`, the Wirebox install, or AD3 were modified.

## 1. Install location and provenance

Wirebox (BETA) is the user's subscribed Workshop install (no download was performed):

```
<steam-library>/steamapps/workshop/content/590830/3845705274/
```

`metadata.json`: `Title: "Wirebox (BETA)"`, `WorkshopId: 3845705274`, `ApiVersion: 33`,
`ParentPackage: facepunch.sandbox`, `StartupScene: scenes/testing_scene.scene`,
`CodePackageReferences: []`. 27 `.csx` scripts under `scripts/wire/` (core, 14 device files,
gate catalog/library, 5 tool files, HUD/tab UI, bridge, model catalog), plus
`materials/`, `models/`, `scenes/` and `ui/`. Notice/licence: `wirebox_notice.txt` (Apache 2.0,
based on Wiremod; lists derived gate/device files) and `models/wire/WIREMOD_LICENSE.txt`.
The staged copy is test-only; the Workshop install is untouched.

## 2. Staged project and load check

Manifest `tests/integration/stages/wire_spike.json`:
`advdupe3` (`3848112733`, include `advdupe3`) + Wirebox (`3845705274`, include
`scripts`, `materials`, `models`, `ui`) + `packages/ace` (`ace/**`) +
`tests/integration/projects/wire_spike` (scene `it/wire_spike.scene` = `Map` +
`ItWireSpikeProbe`; scripts `ItWireSpikeProbe.csx` + `ItAceGunWireAdapter.csx`).
Run with `tools/dev/probe-run` (host only; scene already contains the probe, so no temp probe
or editor relaunch was needed):

```sh
python3 tools/dev/staging/stage.py build wire_spike
tools/dev/probe-run tests/integration/_staged/it_wire_spike/it_wire_spike.sbproj \
  --until '\[WireSpike\] (PASS|FAILED)' --wait 3 --grep 'WireSpike' \
  --timeout 420 --close --log /tmp/wire-spike.log
```

Live load evidence (verbatim from `/tmp/wire-spike.log`):

```
[WireSpike] begin host=True engine-scripting=live wireSystem=True registered=True
[WireSpike] spawned gun=WireSpikeGun plate=WireSpikePlate button=WireSpikeButton gate=WireSpikeGate constant=WireSpikeConstant at z=2500
[WireSpike] load: TypeLibrary resolved 14/14 names
[WireSpike] load: ToolMode registry count=111 WireWiringTool.GetType=True WireWiringTool.asToolMode=True WireMeta.types=196 WireMeta.sandboxPorts=78
[WireSpike] ports button: inputs=[] outputs=[Out:NORMAL, Activator:ENTITY]
[WireSpike] ports gate(and): inputs=[A:NORMAL, B:NORMAL, C:NORMAL, D:NORMAL, E:NORMAL, F:NORMAL, G:NORMAL, H:NORMAL] outputs=[Out:NORMAL]
[WireSpike] ports constant: inputs=[] outputs=[Value1:NORMAL]
[WireSpike] ports adapter: inputs=[Fire:NORMAL, Reload:NORMAL] outputs=[Ready:NORMAL, AmmoCount:NORMAL, Entity:ENTITY]
```

- `WireSystem` is auto-created per scene as a script `GameObjectSystem` and registers itself
  in `WireGlobal.SystemFor(Scene)` (`registered=True`).
- All 14 looked-up names resolved: `WireNode`, `WireButton`, `WireGate`, `WireConstantValue`,
  `WireSandboxAdapter`, `WireWiringTool`, `WirePlacementTool`, `WireToolServices`, `WireLink`,
  `WireValue`, `WireBuilder`, `AceGun`, `AceArmor`, `ItAceGunWireAdapter`.
- `WireWiringTool` resolves both by `TypeLibrary.GetType` and as a `ToolMode` via
  `TypeLibrary.GetType<ToolMode>("WireWiringTool")`; the ToolMode registry enumerates 111
  entries (`GetTypes<ToolMode>()`). `WireMeta` (196 addon types, 78 generated Sandbox ports)
  is live, confirming the Wirebox assembly loaded and its generated metadata is usable.
- Transcript has **no `.csx` diagnostics, no `error CS`, no `Exception when calling`, and no
  class-collision warnings**. (The usual unrelated engine `Mapping.Scaler`/`TacBase*` missing
  component warnings and `Texture.GetPixels` readback stack traces are present in every stage
  transcript; see `docs/reports/qa-sweep.md`.) The `[WireSpike]` probe has no FAIL lines in the
  final run.

## 3. Live evidence — Button → Fire, gate, outputs, Pips bridge, AD3 dupe

All lines below are verbatim from `/tmp/wire-spike.log` (02:58:13–02:58:27).

### 3.1 Direct wire: stock Button.Out → adapter.Fire

Wiring is programmatic host-side `WireNode.Link(WireLink)` (the same `Links` list the
`WireWiringTool` writes):

```
[WireSpike] link Button.Out -> adapter.Fire: ok=True targetLinks=1 sourceDevice=True
[WireSpike] direct wire state: buttonOut=0 adapterFire=0 adapterLinks=1 fireLinked=True
[WireSpike] direct press begin: health=1023.423 ammo=7 adapterFire=0
[WireSpike] adapter Fire -> fired=True err='' impacts=1 target=WireSpikePlate damage=81.631 penetrated=True ammo=6
[WireSpike] direct result: health 1023.423 -> 941.792 ammo 7 -> 6 buttonOut=1 adapterFire=1
```

`ItAceGunWireAdapter` (spike-only, sealed `WireComponent` companion on the gun) sees the rising
edge on its `Fire` Number input, calls `AceGun.TryFire`, and the existing ACE AP path hits the
50 mm RHA plate for the golden 81.631 damage; `AmmoCount` 7→6. The button was released and the
chain returned to 0 before the gate test.

### 3.2 Gate path: Button.Out + Constant.Value1 → AND.Out → adapter.Fire

```
[WireSpike] link Gate.Out -> adapter.Fire: ok=True targetLinks=1 sourceDevice=True
[WireSpike] link Button.Out -> AND.A: ok=True targetLinks=1 sourceDevice=True
[WireSpike] link Constant.Value1 -> AND.B: ok=True targetLinks=2 sourceDevice=True
[WireSpike] gate chain state: A=0 B=1 Out=0 wiredA=True wiredB=True adapterFire=0 adapterLinks=1 gateId=and
[WireSpike] gate press begin: health=941.792 ammo=6 gate A=0 B=1 Out=0 adapterFire=0
[WireSpike] adapter Fire -> fired=True err='' impacts=1 target=WireSpikePlate damage=81.631 penetrated=True ammo=5
[WireSpike] gate result: health 941.792 -> 860.16 ammo 6 -> 5 gate A=1 B=1 Out=1 adapterFire=1
```

The stock `WireGate` was configured with `GateId = "and"` (default), inputs `A..H`, output `Out`.
`WireGate`'s `and` behaviour is `AllOn(Compact())`; `GateDefinition.CompactInputs` for `and` is
**2**, so a single wired input is padded with a second zero and would never turn on — the
`WireConstantValue` (`Values = "1"`, output `Value1`) is what makes the two-input AND real. The
gate output went 0→1 only on press; the adapter fired once. `NOT` (`not` is `B(!On(N(0)))`,
`CompactInputs = 0`) is also usable in the same gate API but was not needed for the live proof.

### 3.3 Adapter outputs, release, and Pips/Sandbox bridge limits

```
[WireSpike] adapter outputs: Ready=1 AmmoCount=5 EntityIsGun=True (gun ammo=5, released gateOut=0, adapterFire=0)
[WireSpike] bridge/Pips: WireBridgeScan.Discover(gun)=0 HasPorts(gun)=False WireMeta.PortsOf(AceGun)=0 WireMeta.PortsOf(ItAceGunWireAdapter)=0 WirePorts.HasAny(gun)=True WirePorts inputs=[Fire,Reload] outputs=[Ready,AmmoCount,Entity]
```

- Outputs: `Ready` (Number, `AceGun.CanFire`), `AmmoCount` (Number), `Entity` (Entity, the gun
  GameObject via `WireDeviceOut.Entity`). Release propagates 0 through the gate to `Fire`.
- **Pips/Sandbox signal bridge:** Wirebox's bridge (`WireSandboxAdapter` + `WireBridgeScan`)
  only discovers Sandbox-native signal ports from the generated `WireMeta` table
  (`WireMeta.AllSandboxPorts()`); it explicitly skips `WireComponent`/`WireNode` components.
  `AceGun`/`AceArmor`/the adapter are not in that table, so the live gun reported
  `Discover=0`, `HasPorts=False`, `PortsOf(AceGun)=0`, `PortsOf(adapter)=0`. From the Wirebox
  side the adapter **is** reachable: `WirePorts.HasAny(gun)=True`, inputs `Fire,Reload`,
  outputs `Ready,AmmoCount,Entity`. **There is no Pips/SignalInput port on the gun to drive
  today** — ACE components expose none — so a Pips signal cannot reach the ACE gun without an
  explicit adapter port (`[SignalInput]` method on the adapter, or a separate bridge
  component). The stock bridge remains useful only for stock Sandbox devices; ACE wiring must
  be Wirebox-side (`WireComponent`).

### 3.4 AD3 capture → sanitize → paste → re-fire from the pasted Button

The capture included five roots: gun (+adapter), plate, button, gate, constant. The chain was
idle (Button released, gate 0, adapter Fire 0, health 860.16, ammo 5) when captured.

```
[WireSpike] capture begin: roots=5 (gun+adapter, plate, button, gate, constant)
[WireSpike] captured objects=5 bytes=30979 hasWireNode=True hasLinks=True hasSourceAfterLinks=True hasWireLinkTypeName=False (inline expected) hasAdapter=True hasAceGun=True hasAceArmor=True hasButton=True hasGate=True hasConstant=True
[WireSpike] sanitize ok=True roots=5 objects=8 constraints=0 dropped=0 clearedRefs=0 summary=clean
[WireSpike] paste roots=5 problems=0
[WireSpike] pasted components: gun=True armor=True adapter=True button=True gate=True constant=True nodes: gun=True button=True gate=True constant=True
[WireSpike] pasted links: fire present=True remapped=True (source=WireNode); AND.A present=True remapped=True; AND.B present=True remapped=True; adapterLinks=1 gateLinks=2
[WireSpike] pasted state: armor health=860.16/1023.423 gun ammo=5 buttonOut=0 gateOut=0 adapterFire=0 (originals: health=860.16 ammo=5)
[WireSpike] pasted press begin: health=860.16 ammo=5 originalHealth=860.16
[WireSpike] adapter Fire -> fired=True err='' impacts=1 target=WireSpikePlate damage=81.631 penetrated=True ammo=4
[WireSpike] pasted fire result: health 860.16 -> 778.529 ammo 5 -> 4 gateOut=1 adapterFire=1 original plate health 860.16 -> 860.16
[WireSpike] cleanup destroyed originals and pasted roots
[WireSpike] cleanup checked 4 entity ids
[WireSpike] PASS (load check -> Button->adapter Fire -> Button+Constant->AND->Fire -> outputs/Pips bridge check -> AD3 wired dupe -> pasted wire fire -> cleanup)
```

- **AD3 keeps the wire graph.** `WireNode` (including `[Property, Hide] List<WireLink> Links`),
  the custom `ItAceGunWireAdapter` subclass, and the stock `WireButton`/`WireGate`/
  `WireConstantValue` all survive sanitize/paste (`dropped=0`). `WireLink.Source` component
  references remap to the **pasted** `WireNode`s (`remapped=True` for Fire, AND.A and AND.B),
  not the originals. The pasted Button press fired the pasted gun at the pasted plate
  (81.631 damage, 860.16→778.529, ammo 5→4) and left the original plate at 860.16.
- The capture JSON does not emit a literal `"WireLink"` type name: AD3 inlines the `[Property]`
  list elements (`"Links":[{"Input":"Fire","Source":{...}}]`); presence is proven by `Links`
  + `Source` after it. My first run (`02:54`) wrongly checked for `"WireLink"` and was the only
  failure; `hasLinks=True`/`hasSourceAfterLinks=True` and the remap assertions were already
  green. The check now validates `Links`/`Source` instead.
- **Test-methodology note:** `AceCombatSystem.SetScriptedRolls` is a one-shot random queue
  (each shot consumes rolls). My first run set it once; shots 2–3 fell back to random rolls
  (damage 3.072/3.073). The probe now resets `{0.0, 0.0, 0.99}` before every shot, yielding
  81.631 for all three live shots. Not a Wirebox/ACE defect.
- **Not tested here:** clients/multiplayer replication of the wired chain, Toolgun/UI placement
  with `WireWiringTool`, Undo, an Entity-typed link (adapter `Entity` output was read, not linked
  into an Entity input), and Pips-driven stock-device bridge traffic. AD3 run used defaults
  (`AllowUnknownComponents=true`); see risks for allowlist-off servers.

## 4. Wirebox API surface for an ACE adapter

Source references are to the installed copy under
`.../workshop/content/590830/3845705274/scripts/wire/`.

### 4.1 Component and port API (`wirecomponent.csx`)

- Base class: `public class WireComponent : Component` (line 1); sealed device classes inherit
  it. Companion `WireNode` is on the same GameObject (the private `Node` getter looks it up or
  adds it on host, line 7-13). Ports are declared on the node, not stored as component fields.
- Hooks: `WireDefinePorts()` (line 65), `WireOnInput(string)` (67), `WireOnStart()` (70),
  `WireOnTick()` (73, host each fixed tick), `WireOnUpdate()` (76, every client every frame),
  `WireOnDestroy()`. Lifecycle/authority: host starts, pulls wired inputs, then calls
  `WireOnStart`; `WireNode.OnFixedUpdate` drives `WireOnTick` (host); `OnUpdate` drives
  `WireOnUpdate` (all clients). Input callbacks and `SetOutput` are host-side.
- Ports: `AddInput(name[, type[, description]])` / `AddOutput(...)` (protected, lines 92-97);
  `WireType` = `Number`, `String`, `Vector`, `Angle`, `Entity` (`wirecore.csx:4-11`). Default is
  Number. Read: `InputNumber`, `InputOn`, `InputString`, `InputVector`, `InputAngle`,
  `InputEntity`, `InputText`, `IsLinked`. Write: `SetOutput(name, double)` and typed siblings;
  **Entity outputs must use `WireDeviceOut.Entity(this, name, go)`** (lines 122-129 and
  `wirecomponent.csx:153-160`) because inherited script classes cannot pass engine objects to
  their own methods. Host tools can push with `SetInputNumber`.
- Device metadata: `DeviceTitle` / `DeviceIcon` default to the generated `WireMeta` entry
  (`[Title]`/`[Icon]`/`[ClassName]` are not readable at runtime for script classes); an adapter
  not in `WireMeta` falls back to `ToString()` and icon `"memory"` unless it overrides those
  properties or is added to the Wirebox generator.
- **Runtime state rule:** a script class that others inherit from cannot hold object-typed
  fields or accept engine objects in its own methods (`wirecomponent.csx:198-240`); Wirebox
  keeps shared state in `WireState`/`WireStateRegistry` and passes object ids (`Guid`).
  A **sealed** adapter subclass with primitive fields (`bool`/`double`) is safe; it should look
  up its ACE component via `GetComponent<AceGun>()` when needed instead of caching it.

### 4.2 Wiring model (`wirenode.csx`, `wirecore.csx`)

- `WireNode` (sealed) holds `[Property, Hide] List<WireLink> Links` (line 20) and
  `[Sync]` display/visual text; it declares ports via `Device.WireDefinePorts()` on OnStart.
- `WireLink` (`wirecore.csx:224-247`): `Input` (string), `Source` (`Component` = source
  `WireNode`), `Output` (string), target/source positions, bend `Points`, colour/width/style;
  `SourceDevice => Source as WireNode`.
- Host link API: `WireNode.Link(WireLink)` (line 191) validates port names/types, replaces any
  existing wire on that input, appends, invalidates routes, and immediately delivers the
  source's current output into the target input. `Unlink(input)` zeros that input;
  `RebuildPorts()` re-declares ports after config changes and prunes links that no longer fit.
- Delivery: `WireNode.SetOutput` updates the port and calls `WireSystem.Propagate` (line 464),
  which walks the route table synchronously (depth limit 64; loops are deferred to the next
  fixed tick via `Tick()`). `WireNode.OnFixedUpdate` calls `system.Tick()`. A read of the
  source port's `Value` or `GetPortInfos()` is available for inspection.
- `WireSystem` is a per-scene `GameObjectSystem` (`wirecore.csx:389-501`), auto-created and
  registered in `WireGlobal.Registry`; `WireGlobal.SystemFor(Scene)` returns it.

### 4.3 Devices and gates (`devices/inputoutputdevices.csx`, `gates/`)

- `WireButton` (line 93): `Out` Number + `Activator` Entity outputs; `Toggle`, `ValueOn`,
  `ValueOff` [Property, Sync]; implements `Component.IPressable`; a press sets `Out` to
  `ValueOn` (1), release to `ValueOff` (0). Called in the spike via `Press(Event)`/`Release`.
- `WireConstantValue` (line 2): `Values` string (`"1"`); outputs `Value1..N`.
- `WireGate` (`gates/wiregate.csx:2`): `GateId` [Property, Sync] selects a `GateDefinition`;
  ports are the definition's inputs/outputs. `GateLibrary` (`gatecatalog.csx:143-149`) defines
  `not` (`A→Out`, `CompactInputs=0`) and `and`/`or`/`xor`/… (`A..H→Out`, `CompactInputs=2`,
  `and` = `AllOn(Compact())`). A gate evaluates on input change and on start; `GateContext`
  carries `N(i)/S(i)/V(i)/A(i)/E(i)` and `Set(...)`.
- `WireButton`/gate/constant roots were built the same way the stock tool does
  (`wireplacementtool.csx:344-374`): `WireBuilder.CreateBody(...)` (disabled root), add the
  device component, add `WireNode`, configure `[Property]` fields, `NetworkSpawn(true, null)`.
  For an ACE gun, add adapter + `WireNode` **before** `AceSpawner.SpawnGunProp` / network spawn
  so OnStart orders ports before wiring.

### 4.4 Pips/Sandbox bridge (`wirebridge.csx`, `wiremeta.csx`)

- `WireMeta` (generated; 196 addon types, 78 Sandbox ports) has `PortsOf(componentTypeName)`
  for stock Sandbox signal ports only (`WireMeta.AllSandboxPorts`). `WireBridgeScan.Discover`
  walks components, skips `WireComponent`/`WireNode`, looks up each component's
  `ToString()` in `WireMeta` and returns `WireBridgePort`s.
- `WireSandboxAdapter` (`wirebridge.csx:83-207`) is a `WireComponent` added by
  `WirePorts.ResolveOwner` when a stock Sandbox port is wired. It exposes Sandbox outputs as
  Wirebox Number outputs (at most **8** bridged outputs, `BridgedOutputs`, driven through its
  `Wirebox1..8` `[SignalInput]` methods) and drives Sandbox inputs via a private
  `SignalOutput.Emit` each tick. All bridge ports are `Number`: Float/Bool/Trigger collapse to
  `>0`. `WirePorts.For(root, outputs)` reports adapter WirePorts plus, only when no
  `WireSandboxAdapter` exists, discovered stock Sandbox ports.
- Consequence: Wirebox↔Pips works for stock Sandbox components in the generated table; **ACE
  components and custom `WireComponent`s are not auto-discovered**. Pips→ACE needs an explicit
  `[SignalInput]` surface on the adapter (e.g., a `SignalInput` method calling
  `SetInputNumber`/`WireOnInput`) or a separate Pips adapter component; Wirebox→ACE already
  works through the adapter's Wirebox ports.

## 5. Recommended adapter shape (design, no production code yet)

**Recommendation: a thin, sealed `WireComponent` companion per ACE component type, kept
outside ACE core in a Wirebox compatibility package/folder, with ports declared as data and
normal ACE APIs called from host hooks.** Do not make `AceGun`/`AceArmor` inherit
`WireComponent` (they already inherit `Component`, own `[Property, Sync]`/AD3/network state,
and inherited script composition is constrained). Do not rely on the Pips bridge to expose ACE.

Shape (the spike's `ItAceGunWireAdapter.csx` is a working reference; rename for production):

```csharp
public sealed class AceGunWireAdapter : WireComponent
{
    bool _lastFire; bool _lastReload;           // primitive edge state only
    public override void WireDefinePorts()
    {
        AddInput("Fire", WireType.Number, "Fire once on a rising edge (1)");
        AddInput("Reload", WireType.Number, "Reload once on a rising edge (1)");
        AddOutput("Ready", WireType.Number, "1 when CanFire is true");
        AddOutput("AmmoCount", WireType.Number, "Current ammo");
        AddOutput("Entity", WireType.Entity, "The gun GameObject");
    }
    public override void WireOnStart() => PushState();
    public override void WireOnInput(string input) { /* rising-edge -> AceGun.TryFire/TryReload */ }
    public override void WireOnTick() => PushState();   // host: refresh Ready/AmmoCount/Entity
}
```

Design points:

1. **Ports as data, fixed names**: `Fire`, `Reload` inputs; `Ready`, `AmmoCount`, `Entity`
   outputs (GMod-parity); descriptions for the Wirebox HUD; numeric for control/state, Entity
   for the gun reference. Per-type adapters keep the schema explicit. A generic
   `AceWireAdapter` with a `[Property] string TargetType` plus lookup is possible, but gives up
   compile-time access to ACE APIs and makes `WireMeta`/port discovery/allowed-types harder;
   prefer one small sealed file per ACE type (gun, then armor or other signal surfaces).
2. **Rising-edge semantics**: `WireOnInput` is called on every value change; `Fire`/`Reload`
   should trigger once on 0→1 (as the spike adapter does). Note `WireNode.Link` delivers the
   current source value immediately, so wiring to an already-on signal can fire at link time;
   either accept that (matches a held trigger) or document/toggle. `WireOnTick` should only
   push outputs when they change (`SetOutput` already suppresses equal values).
3. **Host authority / safety**: guard write actions with `Networking.IsHost`; keep `WireOnUpdate`
   visual-only; never put gameplay state on clients. Wirebox's tool enforces ownership for
   placing/editing wires, but **any wire signal reaching the adapter will fire the gun** —
   production should decide whether owner/permission checks are needed on `Fire`/`Reload`
   (e.g., require the gun's `Ownable.Owner` to match the wire's source/Activator, or restrict
   wiring in the tool/adapter) before exposing weapon triggers to arbitrary gates/timers.
4. **Attachment**: add the adapter + `WireNode` in the same lifecycle step that spawns the ACE
   gun (before `NetworkSpawn`, like the spike), so the companion is included in the network
   spawn/AD3 capture. For existing spawned guns/dupes without an adapter, either lazily attach
   on first Wirebox placement/tool use, or accept that legacy guns are not wireable until
   re-spawned/duplicated. The adapter must be included in AD3 allowlists when
   `AllowUnknownComponents=false` (add `AceGunWireAdapter`/`WireNode` to `AllowComponents`);
   with defaults it already survives as shown.
5. **WireMeta metadata**: script classes cannot read `[Title]`/`[Icon]`; either override
   `DeviceTitle`/`DeviceIcon` on the adapter (simple, no generator change) or regenerate
   WireMeta with the adapter type/title/icon. The spike adapter has no `[Title]`, so its
   fallback title is `"ItAceGunWireAdapter"`; production should give a proper label.
6. **Pips**: if Pips/SignalInput compatibility is requested, add explicit `[SignalInput]`
   methods on the adapter (e.g. `Fire`, `Reload` on/off) that call the same edge logic; do not
   expect `WireBridgeScan` to discover it. Keep the stock bridge for stock devices; ACE's
   adapter is the Wirebox side. (Pips→Wirebox for stock components remains available.)
7. **Dupe/undo/network**: `WireNode.Links` is `[Property, Hide]`, device config is
   `[Property, Sync]`; AD3 keeps the graph with component references remapped (proven here).
   ACE's own spawner/undo path must include the adapter component for duplication; a dupe of a
   gun *without* its companion has no wire ports. Client-side replication of links/visuals and
   wired firing was not part of this host-only spike and needs a two-client follow-up.
8. **Isolation/fallback**: keep the adapter files and attachment hooks separable from ACE core
   (optional Wirebox integration) so a Wirebox BETA breakage/ApiVersion bump can be removed or
   swapped for Pips-only signals without touching ACE damage/combat logic.

## 5b. Adoption verdict for this spike

**Core proof passes; no blocker found for adopting Wirebox BETA behind the adapter boundary.**
The two live results the investigation required before adapter work — Button/AND-gate → ACE gun
fire and AD3 round-trip of the wired chain — both passed on 26.12.15b, and Wirebox loaded with
ACE without collisions or script diagnostics. Recommendation: adopt A (Wirebox BETA) behind a
thin Wirebox-adapter package as designed in §5; keep B watch-only. Still required before a
production adapter ships: Toolgun/UI placement via `WireWiringTool`, undo, Entity-type links,
a two-client sync run, and a stock Pips bridge smoke test; these are outside this host-only
spike. If Wirebox breaks on a future engine update, the adapter boundary keeps ACE combat
intact and the fallback remains Pips-only ACE signals.

## 6. Risks / open questions

- **Wirebox BETA maturity**: single author, ApiVersion 33, ~3 weeks without updates at the time
  of the investigation, open bug reports (Entity-marker `ScriptException`, explosives, Cam
  Controller, wire tool unable to link Entity-type inputs, single-value Constant, missing Wire
  Map). It loaded and ran cleanly here on 26.12.15b, but every engine bump is a compatibility
  risk; the adapter boundary above is the mitigation. The `not`/`and` gate behavior and
  `WireButton`/`WireConstantValue` worked; not all 63 tools were exercised.
- **Entity links**: the adapter's `Entity` output (via `WireDeviceOut.Entity`) was read live
  (`EntityIsGun=True`) but not wired into an Entity input; an entity-target gate/marker link
  remains untested (the investigation flagged a reported tool bug there).
- **Toolgun/UI**: this spike wires programmatically through `WireNode.Link` (the same list the
  tool writes) and presses `WireButton` via `IPressable`. `WireWiringTool`/placement-tool
  UI interaction, ownership checks, undo, and the Wire tab were not exercised. ToolMode
  registration was verified through `TypeLibrary`.
- **Multiplayer/client**: host-only; no client replication of links/ports/outputs or wired
  firing was tested; `WireNode` syncs `PortDisplay`/`LinkVisuals` as text and links are
  `[Property]`, so a two-client run is the next proof.
- **AD3 allowlist**: defaults (`AllowUnknownComponents=true`) worked; a hardened server with
  unknown components off must whitelist `WireNode` and the adapter (and Wirebox devices as
  needed).
- **Port semantics**: GMod parity details (e.g., Fire level vs edge, Ready meaning, Reload
  timing/flight-time reload, ammo type output) are design decisions for the adapter; the spike
  chose rising-edge Fire/Reload and `Ready = CanFire`.
- **Bridge scope**: Pips bridge is Number-only and 8-output-capped for stock ports; it cannot
  carry Entity or custom ACE data.

## 7. Verification artifacts and cleanup

- `tests/integration/projects/wire_spike/Assets/it/ItWireSpikeProbe.csx` (spike orchestrator,
  `[WireSpike]` logs/checks), `ItAceGunWireAdapter.csx` (spike adapter),
  `wire_spike.scene`; manifest `tests/integration/stages/wire_spike.json`; staged project
  `tests/integration/_staged/it_wire_spike/`. These were committed by the Lead in the commits
  up to `bd3f1e5`; no production adapter or `packages/**` edits were made by this task.
- Offline csc check: the two spike scripts + all staged ACE scripts compile with 0 errors
  against the real Wirebox API (TypeLibrary/AD3 stubbed for plain Roslyn). The full Wirebox
  script set is not plain-Roslyn-clean (script-compiler-only idioms such as `Color` conversions,
  ambiguous `GateContext.Set` overloads, init-only `ExplosionEvent.Source`, and a global
  `TypeLibrary` accessor); live script load was clean, which is authoritative.
- Transcripts: `/tmp/wire-spike.log` (final PASS, 177 lines); the earlier 02:54 run was
  overwritten by the final run. Engine 26.12.15b.
- Repro: `stage.py build wire_spike` then the `probe-run` command in §2 (host only; scene
  contains `ItWireSpikeProbe`; no temp probe needed). If ACE/Wirebox sources change, rebuild the
  stage first.

## 8. Production adapter (task-41, Core, 2026-12-15)

Shipped in `packages/ace/Assets/ace/compat/wirebox/WireAceGun.csx` (sealed `WireComponent`
companion, following the §5 shape): inputs `Fire`/`Reload`/`Unload` (Number), outputs
`Ready`/`AmmoCount` (Number), `GunId` (String), `Entity` (Entity).
**Fire is level-held** (later Pass 3 follow-up, matching upstream `acf_gun`):
the rising edge fires immediately and a held `Fire > 0` repeats at the gun's
fire interval in `WireOnTick`; `0` stops. Zero-interval probe guns stay
single-shot on the rising edge. `Reload`/`Unload` remain rising-edge.
`DeviceTitle`/`DeviceIcon` overridden ("ACE Gun" / sports_esports) instead of WireMeta
regeneration. Fire path: host guard → `AceServerConfig` gunfire/damage gates → ownership
(`Ownable.Owner` via `AceToolkit.CanEdit`, falling back to the host connection for unowned
guns) → `AceCombatActions.TryFire` (muzzle from `MuzzleOffset`, gun-forward direction).
Reload path: host + access → `AceGun.TryReload`. No Pips `[SignalInput]` surface in this
slice (documented follow-up; Wirebox ports are the contract).

Attach/spawn: `AceSpawner.SpawnGunPropWithWire(...)` adds `WireAceGun` + `WireNode` via
`TypeLibrary.GetType(name)` + `Components.Create(type, true)` **before** network spawn
(spike-proven ordering). Graceful degradation: core has **no compile-time reference** to
Wirebox types (verified by grep); without Wirebox the lookup returns null, the spawner logs
"Wirebox adapter unavailable ... spawning plain gun" and returns a normal gun. The adapter
file itself fails to load alone in a Wirebox-less project (console warning only; nothing in
core depends on it). `AceWireGunProbe` likewise only loads in Wirebox-staged projects.

Live evidence (isolated staged project `it_wire_ace_probe` — AD3 + Wirebox + ACE, built by
Integration; probe-run clean reopen, engine 26.12.15b, transcript `/tmp/wire-ace-probe.log`):

```text
[ACE] AceWireGunProbe: spawned gun=AceWireGunProbeGun plate=AceWireGunProbePlate button=AceWireGunProbeButton at z=5000
[ACE] AceWireGunProbe: linked Button.Out -> WireAceGun.Fire ok=True
[ACE] AceWireGunProbe: direct shot plate health 1023.4 -> 941.8, ammo 12 -> 11
[ACE] AceWireGunProbe: reload + outputs done
[ACE] AceWireGunProbe: gunfire-disabled denial done
[ACE] AceWireGunProbe: paste roots=3 problems=0
[ACE] AceWireGunProbe: pasted shot plate health 941.8 -> 938.7, ammo 12 -> 11
[ACE] AceWireGunProbe: PASS (wire fire/reload/outputs/denial, AD3 dupe remap + pasted re-fire, cleanup)
```

Adapter contract: ports are data (fixed names above); state is pushed on tick (Ready via
`CanFire`, AmmoCount, GunId, Entity); edge state is primitive bools only (no object fields,
per WireComponent runtime constraint); AD3 persists the adapter + `WireNode.Links`
(`[Property]`) and remaps them on paste (proven above); with `AllowUnknownComponents=false`
servers must allowlist `WireAceGun` + `WireNode` (spike §5.4). Two-client replication of
wire firing remains follow-up (host-only proof here, as in the spike).

## 9. Pips bridge + WireMissileRack (task-43, Core, 2026-12-15)

Pips surface on `WireAceGun` (same companion file; no separate Pips component — the wire
ports and Pips ports share `FireOnce`/`ReloadOnce`/`PushState`):
`[SignalInput(Id="Fire", Default=true)] PipsFire()` and `[SignalInput(Id="Reload")]
PipsReload()` (parameterless methods: fire once when the signal turns on, per
`SignalInputAttribute` docs), plus `[Property, Sync, Hide, SignalOutput.Bool] PipsReady`
and `[SignalOutput.Analog] PipsAmmo` emitted from `PushState` via `SignalOutput.Emit`.
Member names/ids are saved-wire names. As a bonus, Wirebox's bridge discovers these
`SignalOutput` properties, so Pips↔Wirebox interop comes free in that direction.

`WireMissileRack` companion (`ace/compat/wirebox/WireMissileRack.csx`): Fire (rising-edge
launch via `AceMissileRack.TryLaunch`, host + `AceServerConfig` gates + `AceToolkit`
ownership), Reload (rising-edge refill: companion-side `LoadedCount = TubeCount`
`[Property]`, since the rack has no reload API yet — Damage confirmed this split; crate-linked
transfer is a later Damage hook), outputs ReadyCount/LoadedType/Entity. Spawner helpers
`SpawnMissileRackProp[WithWire]` mirror the gun helper (TypeLibrary lookup, plain fallback
without Wirebox; no compile-time Wirebox refs outside `ace/compat/wirebox/` — grep-verified).

Live (isolated stage `it_wire_ace_probe`, probe-run clean reopen, transcript
`/tmp/wire-pips-probe.log`):

```text
[ACE] AceWirePipsProbe: begin (Pips gun lane z=6000, rack lane z=7000)
[ACE] AceWirePipsProbe: pips shot plate health 1023.4 -> 941.8, ammo 12 -> 11
[ACE] AceWirePipsProbe: pips fire + reload done
[ACE] AceWirePipsProbe: rack launch loaded 2 -> 1, missiles 0 -> 1
[ACE] AceWirePipsProbe: rack denial done
[ACE] AceWirePipsProbe: paste roots=3 problems=0
[ACE] AceWirePipsProbe: pasted rack loaded 1 -> 0, missiles 1 -> 2
[ACE] AceWirePipsProbe: PASS (pips fire+reload via ButtonEntity, rack wire launch, denial, AD3 rack paste re-launch, cleanup)
```

Pips discovery note: `SignalSystem.GetInputs` is internal to the sandbox assembly, so the
probe proves discovery by delivery — a stock `ButtonEntity.Pressed` output wired via
`SignalConnection` into `WireAceGun`'s Fire/Reload inputs fires/reloads the gun. Two-client
Pips replication remains follow-up (host-only proof, as in §8).

## 10. WireAceExplosive + two-client sync prep (task-45, Core, 2026-12-15)

`WireAceExplosive` (`ace/compat/wirebox/WireAceExplosive.csx`): Arm/Disarm/Detonate inputs
(rising-edge), outputs Armed/State/FillerMass/Entity. Host + `AceServerConfig.DamageEnabled`
+ ownership gates (same pattern as gun/rack). Detonate is companion-gated to
arming/armed only — Damage's `DetonateNow()` also fires from Disarmed, but a wire pulse
must not bypass an explicit Disarm. No Damage hook was needed (`Arm(out error)`, `Disarm()`,
`DetonateNow()`, synced `State`, `FillerMassKg` are the public surface; the explosive cap is
already enforced inside `AceExplosive.Arm` via `GlobalExplosiveLimit`).

Live (isolated stage `it_wire_ace_probe`, transcript `/tmp/wire-explosive-probe.log`):

```text
[ACE] AceWireExplosiveProbe: charge filler=3.6kg state=0
[ACE] AceWireExplosiveProbe: after Arm state=2
[ACE] AceWireExplosiveProbe: after Disarm state=0
[ACE] AceWireExplosiveProbe: disarm-prevents-detonate verified
[ACE] AceWireExplosiveProbe: paste roots=3 problems=0
[ACE] AceWireExplosiveProbe: pasted detonate state=3 plate 1023.4 -> 920.1
[ACE] AceWireExplosiveProbe: original detonate state=3 plate 1023.4 -> 920.1
[ACE] AceWireExplosiveProbe: PASS (wire arm/disarm/detonate, disarm gate, AD3 paste re-detonate, cleanup)
```

### Two-client wired sync — prep + Lead runbook (execution pending Lead window)

Prepared observer: `AceWireSyncProbe` (`ace/tests/`, peer-agnostic, spawns nothing): logs
`[WireSync]` lines on every `AceExplosive.State` / `AceGun.AmmoCount` transition with
`host=True/False`, so host/client transcripts can be diffed transition-by-transition.

Exact Lead run (announced window, manual hosting — probe-run is single-editor):
1. Stage: `python3 tools/dev/staging/stage.py build wire_ace_probe` (includes
   `AceWireSyncProbe` via `tests/**`), open `it_wire_ace_probe.sbproj`, start a hosted play
   session (Lead's handshake flow, cf. `it_sync_probe`).
2. On the host, place named roots `AceWireSyncGun` (gun + `WireAceGun` + `WireNode`, linked
   WireButton) and `AceWireSyncCharge` (charge + `WireAceExplosive` + `WireNode`, linked
   Arm/Detonate buttons) — reuse `AceWireGunProbe`/`AceWireExplosiveProbe` setup code with
   those names — and add `AceWireSyncProbe` objects on host and client scenes.
3. Client joins. Host presses the gun Fire button, then the charge Arm button, then Detonate.
   Assertions: host log `[WireSync] gun ammo 12 -> 11 host=True`, `charge state 0 -> 2`, `2 -> 3`;
   client log shows the same transitions (order may lag a tick) with `host=False`; no client
   transition may precede its host counterpart. Adapter `[Sync]` AmmoCount/PipsAmmo and
   `AceExplosive.State` are the observed fields; wire-node output values themselves are
   host-computed (Wirebox devices tick on host), so client-side output assertions are limited
   to the synced ACE state — that boundary is the documented expectation, not a failure.
4. Negative check: client presses a button it owns wired to a gun it does not own — host log
   must show the `WireAceGun` access-denied warning and no ammo transition on either peer.

Status: prep complete (observer + runbook); the two-client execution itself is Lead-run
pending an announced window — precisely the remaining blocker for the "two-client PASS" half
of task-45's done-when. Single-host wire explosive proof above is live PASS.

### Execution addendum (task-46): host orchestrator implemented

`AceWireSyncProbe` is now a complete two-client test (host orchestration + client verdict),
following the `ItAceSyncProbe` handshake pattern:
- **Host**: waits for `[Rpc.Host] ClientReady` from the client (90s-after-connection and
  120s-absolute fallbacks; `[Property] SkipClient` skips the wait for smoke runs), spawns
  `AceWireSyncGun` (via `SpawnGunPropWithWire`) + `AceWireSyncPlate` + `AceWireSyncCharge`
  (charge + `WireAceExplosive`) + three WireButtons, links Fire/Arm/Detonate, then runs a
  timestamped sequence: Fire@1s → Arm@3s → Detonate@4.5s → gunfire-disabled negative check
  @6s (programmatic denial path; ownership-negative remains the manual check from the
  runbook above, since the companion derives its caller from the gun owner by design) →
  `[Rpc.Broadcast] HostState(health, ammo, chargeState)` @7.5s → cleanup @20s.
  Host verdict line: `[WireSync] host PASS (orchestrated fire/arm/detonate + negative denial)`.
- **Client**: sends ClientReady ~2s after scene live, polls the named roots, and verdicts
  `[WireSync] client PASS (...)` only on: baseline ammo seen, ammo transition down, charge
  states observed in forward order with Armed/Arming before Detonated (regression = fail),
  and host-report exact match (ammo, charge state, plate health ±0.1). Timeout 150s → FAIL.

Lead steps (only hosting + spawn remain): rebuild stage
(`python3 tools/dev/staging/stage.py build wire_ace_probe`), open
`tests/integration/_staged/it_wire_ace_probe/it_wire_ace_probe.sbproj`, add
`AceWireSyncProbe` to host + client scenes (or use probe-run `--probe AceWireSyncProbe` for
the host editor in a manual hosting flow), start hosted play, spawn the client instance.
Expected: host lines as in the smoke transcript below; client `[WireSync] client PASS ...`.

Host-only smoke (probe-run, 120s fallback, transcript `/tmp/wire-sync-smoke4.log`):
`host starting on fallback` → links ok → `WireAceGun: fired=True ammo=11` →
`WireAceExplosive: armed=True state=2` → `detonated=True state=3` (plate 920.1) →
negative denial `ammo 11 -> 11 denied=True` → `host PASS`. The two-client leg itself
remains the Lead-run step above; client verdict logic is implemented and stub-compiled,
exercised host-side only in smoke.

### Timing fix (task-47): BaselineReady handshake

First two-client run (Lead, 04:07): host PASS; client observed charge 2->3 + report match but
verdict FAIL timeout `ammoDrop=False` — the client's first poll landed at its t=4.1s, after the
host had already fired at t=1.3s, so its baseline was ammo=11 (post-fire) and no drop was ever
observed. Sync itself was correct; verdict timing was the flaw.

Fix (no weakened assertions; client criteria unchanged):
- Client sends a second `[Rpc.Host]` — `BaselineReady()` — after its first successful poll of
  **both** gun and charge (baseline now requires both props).
- Host spawns on `ClientReady` as before, but the press sequence only starts counting after
  `BaselineReady` (150s post-spawn fallback if it never arrives; `SkipClient` marks it ready
  up front). Sequence timings are relative to sequence start.
- Cleanup moved to sequence+25s (broadcast+17.5s) so the client verdict window always fits.
- Absolute no-connection fallback shortened 120s -> 45s (a real client connects within seconds
  of hosting; shorter fallback got host smoke killed less often by editor-slot contention).

Host-only smoke after the fix (probe-run, transcript `/tmp/wire-sync-smoke47d.log`):
`host starting on fallback` -> spawns/links ok -> `host sequence starting on 30s fallback
(no BaselineReady)` -> Fire (ammo 12->11) -> Arm state=2 -> Detonate state=3 (plate 920.1)
-> negative denial -> `[WireSync] host PASS`. Lead two-client rerun with the restaged
`it_wire_ace_probe` (stage.py build wire_ace_probe) is the remaining confirmation.

### Two-client live PASS (2026-12-16 10:39, task-47 close-out)

The real two-client run passed on the restaged stage (573 files, 149 scripts; Wirebox BETA
`3845705274` + AD3 `3848112733` + ACE). Editor 57194 hosted after `probe-run` added
`AceWireSyncProbe` to the staged scene; `network_spawn_instance {"windowed":true}` spawned
client pid 57821. Timeline:

- **Join / handshake:** client connected 10:39:21; its scene went live 10:39:41.2047
  (`[WireSync] client observer started`), sent `ClientReady` at t=2 (10:39:46.9184). Host
  received it from `Smithers` at 10:39:46.9751, spawned gun/plate/charge (`success=True`),
  linked Fire/Arm/Detonate (`ok=True`).
- **Baseline:** client logged `t=2.3 baseline ammo=12 chargeState=0` and sent `BaselineReady`
  at 10:39:47.6573, *before* the host fired. Host received it 10:39:47.6851 and started the
  sequence 10:39:47.6884.
- **Transitions:** host Fire 10:39:48.7688 `WireAceGun: fired=True ammo=11`; Arm 10:39:50.6930
  `state=2`; Detonate 10:39:52.1794 `state=3`, plate health 920.1. Client saw
  `ammo transition 12 -> 11` (t=4.1), `charge state 0 -> 2` (t=6.2), `2 -> 3` (t=7.7) — in
  order, all after the corresponding host event.
- **Negative check:** host 10:39:53.6861 `fire denied by server config`, `ammo 11 -> 11
  denied=True`.
- **Verdict:** host broadcast `health=920.1 ammo=11 chargeState=3` at 10:39:55.1935; client
  received the report at 10:39:55.2090 and logged `[WireSync] client PASS (baseline, ammo
  transition, charge 0->armed->detonated in order, host report match)` at 10:39:55.2135.
  Host: `[WireSync] host PASS (orchestrated fire/arm/detonate + negative denial)` at
  10:39:55.1935, cleanup 10:40:12.6819.

Transcripts: `/tmp/wire-sync-pass/client_wire.log`, `/tmp/wire-sync-pass/host_wire.log`
(also in the engine `logs/sbox.log` client and `logs/sbox-dev.log` host).

Test-design observation: the charge sits in the gun's line of fire (x=450, lane y=0), so the
AP shot logs `hit non-ACE AceWireSyncCharge at 444,0,9000; shot stopped.` — the ammo
decrement proves the wire fired, but the plate's health drop (1023.4 -> 920.1) is from the
charge blast only. Move the charge off the firing lane if a future variant wants synced
plate damage from the gun as well; this does not affect the PASS criteria (ammo, charge
order, host-report match).
