# Wiremod Port x ACE: dual wiremod support (2026-12-19)

Owner: Lead. Status: implemented and probe-verified on `stable` (2026-12-19).

## Goal

Let ACE users wire guns, crates, racks and explosives with **either** Wirebox (BETA)
(`3845705274`, by Marc) **or** Wiremod Port (`3856907985`, by Dedlike), and keep working
when both are loaded. Neither addon is required: without a wiremod ACE still exposes its
native Pips signal surface.

This supersedes decision #11's "keep Wiremod Port watch-only" (see decision #14).

## Why both can coexist

Both addons are script addons for `facepunch.sandbox` and do not collide:

| Surface | Wirebox (BETA) | Wiremod Port | Overlap |
|---|---|---|---|
| Script types | `Wire*`, `Gate*` (177) | `Wm*` (270) | none |
| Tool `ClassName`s | `wire_*` (63) | `wiremod*` (92) | none |
| Asset folders | `materials/wire`, `models/wire` | `materials/wiremod`, `models/wiremod` | none |
| Tool display name | "Wire" | "Wire" | cosmetic duplicate |

A staged project containing ACE, AD3, Wirebox and Wiremod Port compiles with zero script
diagnostics, and both wire tools appear in the Tools tab with separate "Wire" tabs.

## Architecture

- **One shared action layer** (`ace/compat/AceWireCommon.csx`): host-authoritative fire,
  reload, unload, crate active, rack launch/reload and explosive arm/disarm/detonate with
  the same `AceServerConfig` and `AceToolkit.CanEdit` gates as before. Both backends call
  it, so their semantics cannot drift.
- **Wirebox backend** (`ace/compat/wirebox/`): unchanged model, `WireComponent` subclasses
  plus `WireNode`.
- **Wiremod Port backend** (`ace/compat/wiremodport/`): Wiremod Port is data driven, so
  ACE registers `WmPartDef`s for `acegun`, `acecrate`, `acerack`, `aceexplosive` from a
  `GameObjectSystem` (its documented extension point for extra part files) and attaches a
  sealed engine `WmWirePart` plus an ACE driver component to each ACE entity. Drivers route
  ports to the shared actions and push outputs every tick.
- **Native Pips surface** (`ace/combat/AceGunSignals.csx`): the `[SignalInput]`/
  `[SignalOutput]` contract now lives on its own component, independent of any wiremod. It
  was removed from `WireAceGun` so a gun never has two signal inputs with the same id.
- **Visual guard** (`WmAceVisualGuard`): `WmWirePart.UpdateModel` calls
  `WmWireParts.SetModel` on its GameObject, which rewrites the first `ModelRenderer` and a
  root `BoxCollider`. The guard captures the entity state first and restores it whenever
  the renderer is Wiremod's part box (`Model.Cube` while the captured ACE model was a real
  model), and whenever the collider matches the part's box. It is not one-shot: a client's
  synced transform can reset the renderer scale after Wiremod writes it, and a second
  Wiremod write can arrive later; both are restored.

## Spawn and detection

`AceSpawner.AddWireCompanions` resolves companion types by name through `TypeLibrary`
(core never references wiremod types at compile time):

- Wirebox: `WireAceGun` + `WireNode` (or the crate/rack equivalents).
- Wiremod Port: `WmWirePart` + `WmAceGun` (or the crate/rack/explosive driver).

Each backend attaches only when its addon is present; when both are present both attach
and ACE logs one warning:

```
AceSpawner: both Wirebox (BETA) and Wiremod Port are loaded; ACE wires with both. Unsubscribe one to avoid duplicate wire tools.
```

## Port contract

Gun: inputs `Fire`, `Reload`, `Unload`; outputs `Ready`, `AmmoCount`, `ShotsLeft`,
`FireRate`, `MuzzleWeight`, `MuzzleVelocity`, `Heat`, `OverHeat`, `GunId`, `Entity`.

Crate: input `Active`; outputs `Munitions`, `Capacity`, `RoundType`, `WeaponId`,
`Entity`.

Rack: inputs `Fire`, `Reload`; outputs `ReadyCount`, `LoadedType`, `Entity`.

Explosive: inputs `Arm`, `Disarm`, `Detonate`; outputs `Armed`, `State`, `FillerMass`,
`Entity`.

## Evidence

Stage: `tests/integration/stages/wire_dual_probe.json` (ACE + AD3 + Wirebox + Wiremod
Port + `wire_ace_probe` scene), built with `SBOX_WORKSHOP` pointing at the S&box
library. Final transcripts: `docs/reports/logs/wiremod_dual_probe.log` and
`wiremod_dual_pips_probe.log`.

- `AceWireDualProbe` PASS (2026-12-19 01:49): both companions on one gun, ports, wire
  fire, unload/reload, outputs, gunfire-disabled denial, AD3 capture/sanitize/paste with
  `WmWirePart` + `WmAceGun`, pasted re-fire, entity visuals intact.
- `AceWirePipsProbe` PASS (01:51): Pips surface on `AceGunSignals`, rack launch, AD3
  paste.
- `AceWireGunProbe` PASS (00:23), `AceWireCrateProbe` PASS (00:28), `AceWireExplosiveProbe`
  PASS (00:30), `AceCrateCookoffProbe` PASS (01:18), all in the dual stage.
- **Two-client visual guard (2026-12-30):** host + local client, ACE + Wirebox + Wiremod
  Port enabled. Before the fix, the client saw `Model.Cube` tinted with Wiremod's part
  tints for every wired engine, gearbox, fuel tank and gun, while unwired parts rendered
  real ACE models and the host rendered everything. Root cause: the guard required
  `renderer.LocalScale == def.Size / 50`, but the client's synced transform put the ACE
  scale back after Wiremod wrote the box, so the guard never restored the model (the
  collider was not scale-gated and did restore). Fixed by restoring on any `Model.Cube`
  when the captured ACE model was a real model and removing the `_done` one-shot flag.
  After the fix all six parts log real models on both sides. Evidence:
  `docs/reports/logs/wiremod_client_models.log`,
  `docs/reports/screenshots/wiremod_client_before_fix.png`,
  `docs/reports/screenshots/wiremod_client_after_fix.png`; probe:
  `packages/ace/Assets/tests/AceWireClientProbe.csx`. Details and the user-facing
  investigation: `docs/reports/workshop-comments-2026-12-30.md`.

## QA

A QA subagent reviewed the full diff against both installed wiremod sources and the
script-runtime rules: no fixable defect found (port parity, gates, types, static checks and
the offline suites were clean). Its low-severity nits were addressed: probe null-check
order, host guard on the Pips emitter, stale spawner comments.

## Known limits

- Two wiremods loaded means two "Wire" tools and two wire tabs; the warning tells the user
  to unsubscribe one.
- Two-client **visuals** for wired ACE parts are now verified (2026-12-30, see above). The
  broader Wiremod Port wire input/output replication and the two-client Wirebox proof still
  rest on the earlier single-editor and `docs/reports/wire-spike.md` checks.
- E2 (shipped by Wiremod) stays out of scope per decision #2; ACE does not use it.
- Hotload: after an ACE hotload, Wiremod Port part definitions are re-registered on the
  next scene start (the registry keeps non-core kinds across a reset). Existing wired parts
  keep their old guard component state until the next spawn/scene load; a fresh session
  picks up guard changes.
