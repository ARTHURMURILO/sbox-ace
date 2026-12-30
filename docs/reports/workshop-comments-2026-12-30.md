# Steam Workshop comments 2026-12-30: client model boxes and destroyed-prop floating

Date: 2026-12-30. Engine: 26.12.26. Base: `6864a5a` (tree identical to `03c37f8`, after the
2026-12-30 asset-warning revert). Status: both bugs reproduced live, fixed and probe/evidence
checked; `release/ace` rebuilt, **not published to the Workshop**.

## Comments

Source: two screenshots sent by the author on 2026-12-30 plus the user's own observation.

| Commenter | Comment | Finding |
|---|---|---|
| Glebenator (7h) | "when i spawn ACE components (engines, gearboxes, fuel tanks) as the host, other players see solid grey-beige placeholder boxes instead of the actual 3D models. Standard props and wheels render fine for them... It's just the custom ACE models failing to load for connected clients." | **Wiremod Port's `WmWirePart` replaced the wired ACE models with its tinted part boxes on the client** because `WmAceVisualGuard` failed to restore them there. Reproduced and fixed. Not missing Workshop assets. See §1. |
| Ballsack Dribling (23h) | "My friend see white cubes instead of ace models on my server. And me too if we play on his server." | Same client-only guard failure, in both directions. Wired parts on both hosts/two clients. See §1. |
| Ghost (2h) | "destroyed props after doing some testing. Often times they freeze in the air when blown up and shrink until they disappear, is this intended?" | Shrinking/phase-out is intended; the freeze/floating was a regression from `82714d0` (wrecks were frozen again). Fixed. See §2. |
| Arthur (author, 59m) | "freezing on the air is known bug i tried to fix a few times to little success... the shrinking is actually intended." | Now fixed: destroyed props fall and settle under gravity; phase-out still shrinks them. See §2. |

## 1. Multiplayer: clients see grey/white boxes instead of ACE models

### What the commenters saw

The pattern matches a **client-only visual overwrite on wired ACE parts** exactly:

- Host sees real ACE models; clients see **solid grey-beige cubes** where engines, gearboxes
  and fuel tanks were spawned. Standard props and wheels are fine, physics and constraints sync.
- It happens in both directions (each player hosting, the other joining), which rules out a
  missing file on one side or a one-way asset problem.
- The colours match ACE's Wiremod Port part definitions to the hundredth:
  engine `(0.45, 0.42, 0.34)` grey-beige (10x8x8 box), gearbox `(0.35, 0.35, 0.40)` grey
  (8x6x6), fuel tank `(0.45, 0.36, 0.28)` beige (8x8x8), gun `(0.35, 0.50, 0.30)` green.
  These are `WmAceParts.csx`'s `WmPartDef` tints/sizes, not S&box's white missing-model
  cube. The reported "solid grey-beige placeholder boxes" are Wiremod Port's part boxes.

### Root cause (reproduced live): the guard restores the model on the host but not on clients

`AceSpawner.AddWireCompanions` attaches `WmWirePart` + an ACE driver (`WmAceEngine`,
`WmAceGearbox`, `WmAceFuelTank`, `WmAceGun`, `WmAceCrate`, `WmMissileRack`,
`WmAceExplosive`) to every spawn when Wiremod Port (`3856907985`, listed as a required item
on the Workshop page) is present. Wiremod Port's `WmWirePart.OnUpdate` -> `UpdateModel()`
runs on **every machine** (not authority-gated) and, because ACE part defs have no model
path, `WmWireParts.SetModel` writes its box: first `ModelRenderer` -> `Model.Cube`,
`LocalScale = def.Size / 50`, `Tint = def.Tint`, and rewrites the root `BoxCollider`.

ACE's defence is `WmAceVisualGuard` (capture in `WmAceEngine.OnStart`, restore in
`OnUpdate`). The old guard only restored the renderer when all three held:
`Model == Model.Cube`, `Tint == def.Tint` **and** `LocalScale == def.Size / 50`.

On a **client**, the object's transform is driven by the network sync; after Wiremod writes
`Size/50`, the synced transform puts the ACE scale back (1, or 5.78 for the scaled fuel
tank). The guard's scale test is then false forever, so it leaves `Model.Cube` and the
Wiremod tint in place. Its collider restore was not scale-gated, so the collider went back
to ACE's bounds - exactly what the client probe measured (real ACE collider, cube model,
Wiremod tint, ACE scale). On the host there is no incoming transform sync, the scale stays
`Size/50`, the guard matches and restores the model - so the host looked fine. The
one-shot `_done` flag also meant a second Wiremod write (late settings sync) could never be
repaired.

The earlier "healthy" two-client run never exercised this path: its host log had
`'WmAceEngine' requires unavailable type 'WmWirePart'` and `'WmAceGearbox' ...`, i.e.
Wiremod Port was not loaded on that host, so no `WmWirePart` companions were added.

### Fix (`packages/ace/Assets/ace/compat/wiremodport/WmAceVisualGuard.csx`)

- Restore the captured ACE model/scale/tint whenever the renderer is `Model.Cube` **while
  the captured ACE model was a real model**. ACE never changes an existing real part model
  to a cube at runtime (the fallback cube only exists when the model never loaded, in which
  case the captured model is already a cube and the guard leaves it alone).
- Remove the `_done` one-shot flag; keep checking every frame so late/second Wiremod writes
  and client transform resets are repaired.
- Collider restore is unchanged (and still worked on clients).

### Evidence (host + client, Wiremod Port and Wirebox enabled)

Probe: `packages/ace/Assets/tests/AceWireClientProbe.csx` runs on both machines and logs
each wired/unwired part's renderer at t=2/5/10/16 s. Raw transcript:
[`logs/wiremod_client_models.log`](logs/wiremod_client_models.log).

Spawned: wired engine (3.2-B4), wired gearbox, wired fuel tank (60x40x40), wired gun
(100mmC), plus unwired controls (3.2-B4 engine, B6Huge engine). Host: ACE editor project
with ACE + Wirebox + Wiremod Port enabled. Client: local `-joinlocal` instance on the same
Linux machine with the same Workshop install mounted.

| Part | Host before fix | Client before fix | Client after fix |
|---|---|---|---|
| Wired Engine | real model, tint white | **cube**, tint `0.45,0.42,0.34`, ACE collider | real model, tint white |
| Wired Gearbox | real model | **cube**, tint `0.35,0.35,0.40` | real model |
| Wired FuelTank | real model | **cube**, tint `0.45,0.36,0.28`, ACE scale 5.78 | real model |
| Wired Gun | real model | **cube**, tint `0.35,0.50,0.30` | real model |
| Plain Engine | real model | real model | real model |
| Plain B6Huge Engine | real model | real model | real model |

Screenshots: [`screenshots/wiremod_client_before_fix.png`](screenshots/wiremod_client_before_fix.png)
(shows grey-beige/grey boxes next to a real unwired engine),
[`screenshots/wiremod_client_after_fix.png`](screenshots/wiremod_client_after_fix.png)
(all wired parts show ACE models).

The client probe showed `cube=True` at t=2, 5, 10 and 16 s before the fix (stable, not a
one-frame flicker) and `cube=False` with white tint at the same times after the fix in a
fresh session. A hotload cross-check on a still-connected pre-fix client also showed the
pre-existing parts staying cubes while newly spawned wired parts restored correctly, which
confirms the guard code is the difference.

### What the engine does - and does not - do with Workshop assets

This was checked against `Facepunch/sbox-public` source (engine 26.12.26) and live logs,
because the previous explanation ("enable ACE in Sandbox > Addons") does not fit normal
Workshop hosts:

- **Published ACE item is complete and current.** Item `3857938310` (public, tags `addon` +
  `target_ident:facepunch.sandbox`, updated 2026-12-29 17:30) has 394 `vmdl_c`, 179 `vmat_c`,
  243 `vtex_c`, 121 scripts. Every script is byte-identical to the current repo scripts,
  every model->material reference resolves, and every model referenced by ACE data/scripts
  exists (except 5 unused legacy fuel-tank presets and `w_rocket_launcher`, which has a
  packaged fallback). So missing/renamed files in the item are not the cause.
- **Normal Sandbox hosts advertise enabled ACE.** A host that starts Sandbox with the ACE
  Workshop addon subscribed and enabled loads it in `GameInstance.LoadAsync` and publishes
  its id/version in the `WorkshopItems` string table. Joining clients install/mount the
  host's advertised items automatically (Steam `DownloadItem`, even unsubscribed, cached
  temporarily). A failed install/mount aborts the join with "Failed to download or load a
  required Workshop item" - it does not silently show cubes.
- **Joining clients ignore their own enabled addons.** They only install host-advertised
  item ids. That is why "both sides have ACE installed and enabled" is not the mechanism:
  if the host's ACE comes from a local project (editor play or GitHub build) and the ACE
  Workshop addon is not also enabled on the host, the host advertises no ACE, clients get
  ACE scripts through the host's code archive, and every client without another copy sees
  missing models regardless of what the client has installed. This remains true for
  dedicated servers that run ACE from a local project/addons folder instead of listing it in
  `config/workshop.json` or `+host_workshop_collection`. A correctly configured dedicated
  server installs and advertises its listed items.
- **No addon asset fallback exists.** For a remote Workshop game package, network file
  transfer returns early and never streams addon mounts; clients must get the Workshop item.
- **Wiremod Port is the only mechanism found that turns loaded ACE models into grey-beige
  boxes on clients while the host is fine**, and it reproduces the exact report. It does not
  depend on host setup (both players having ACE + Wiremod Port produces it in both
  directions).

### Ruled out or secondary

- **Case-sensitive model lookup (B6Huge and missile/rack CamelCase names):** the publisher
  lowercases file paths but ACE scripts request 47 CamelCase model paths. Tested live: the
  unwired **B6Huge** engine rendered its real model on the Linux client from the lowercase
  Workshop mount (see table/log), and all other engines/gearboxes/fuel tanks are lowercase
  anyway. Not the reported cause. (A lowercase fallback is still worth considering for Linux
  robustness on the remaining missile/rack families, but it was not needed for this bug.)
- **Stale client ACE copy:** mobility models entered the Workshop item on 23 Dec; a client
  still holding a pre-23 Dec cache would lack engine/gearbox/fuel-tank models and show
  missing-model cubes while guns still work. Engine code can mount a stale copy when
  Steam's item query fails/times out or after a "successful" download that did not change
  the installed revision. This is a real secondary failure mode, not what the live test
  above hit (client had the current copy and still saw cubes before the guard fix).
- **`LoadResourcesAsync` disabling the addon after join:** not reachable on joining clients;
  client resource loads skip addon script compilation because the host's script archive is
  authoritative, and install failures disconnect earlier.
- **Host-side asset-health warnings:** reverted; none are in this tree (`6864a5a`).

### Limits

- The two-client test used the Linux editor host + a local client and covered **rendering of
  wired parts**. It did not re-test the full Wiremod Port wire input/output replication
  (fire/reload/crate/rack actions) or Wirebox two-client; those rest on the earlier
  single-editor probes and `docs/reports/wire-spike.md`.
- Dedicated-server behaviour was verified from engine source/docs, not with an installed
  `sbox-server` (not present on this machine).
- A genuinely clean, unsubscribed client auto-download was not tested end-to-end; the
  previous "clean client" attempt had corrupted Steam state. The engine flow is documented
  above and an already-installed client mount was observed live.
- Not published to the Workshop; the two-client fix only reaches players in the next upload.

### Suggested reply (multiplayer)

> Found it - this was a client-side model bug, not missing assets. When Wiremod Port is
> installed, its wire-part component replaces the model of wired ACE parts with its own
> grey-beige part box. My guard restored the ACE model on the host but failed on clients
> (the synced transform reset the scale it checked), so only clients saw the boxes, in both
> directions. It is fixed for the next update. If you still see boxes after updating, make
> sure both sides have the current ACE and Wiremod Port versions and send the client
> `sbox.log` lines mentioning `models/engines/...vmdl_c` or `Wire` helpers.

## 2. Destroyed props pop up, freeze and fail to fall

### Root cause

Two things combined in `82714d0` ("Armor wear wash; destroyed wrecks stop blocking shots
and props"):

1. The kill path called `DisableColliders()` on the prop while its `Rigidbody` was still
   dynamic. Removing every shape from a live dynamic body makes the engine rewrite the
   transform to the body offset: **+108.52 in up and 137 in sideways** in the first frame
   for the 900x250x250 in shipping container, independent of any explosion impulse (a pure
   AP kill does it too). That is the "pops higher" the user noticed.
2. `AceDebris.SpawnSlagForArmor` then set the body frozen (`MotionEnabled = false`, no
   gravity). The wreck stayed at the popped/hovering position until hidden - the "freezes
   in the air" Ghost reported. The shrink/phase-out itself was intended and unchanged.

Baseline measurements (`AceSlagPhysicsProbe`, before the fix): ground kill pops +108.52 in
up and 137 in sideways in one frame, then freezes with shapes=0, mass=0, motion=False;
mid-air kill pops +101.95 in and never falls; stacked top container sits on the frozen
wreck; a pre-frozen prop also freezes after a kill. The earlier phase-out never popped
because it freezes the body **before** disabling colliders.

### Fix

- `AceArmor` kill paths no longer call `DisableColliders()`. Wrecks keep real physics:
  colliders stay enabled, the body is woken (component flags plus direct `PhysicsBody`
  motion/gravity/sleep setters), and the wreck is made non-obstructive with the stock
  collision rules and trace flag:
  - tag the root and every child collider GameObject `nocollide_props` (stock Sandbox
    `ProjectSettings/Collision.config`: `nocollide_props + world = Collide`,
    `+ solid = Ignore`, `+ player = Ignore`, `+ ragdoll = Ignore`), so it falls and settles
    on world geometry while props, ragdolls and players pass through it;
  - set `ColliderFlags.IgnoreTraces` on every collider so ACE rounds, traces and tools pass
    through (the gun resolver's destroyed-armor pass-through also stays);
  - `AceGun`'s existing destroyed-armor pass-through and the collider/world-only rules keep
    the wreck non-blocking without freezing it.
- Wrecks with no slag (small parts / ERA) now freeze the body first and then disable the
  colliders (`StopHuskPhysics`), so they do not snap either.
- `AceDebrisChunk` phase-out still freezes the body before disabling colliders and before
  shrinking, and restores scale only after physics is gone.
- `AceArmor.OnStart` skips the old destroyed-husk collider disable when a live
  `AceDebrisChunk` is present, fixing the same-tick spawn+kill edge case.
- `GameObject.Network.Refresh()` is called after the kill so clients receive the added
  wreck component, tags and collider flags.

Files: `packages/ace/Assets/ace/combat/AceDebris.csx`,
`packages/ace/Assets/ace/combat/AceArmor.csx`,
`packages/ace/Assets/tests/AceSlagPhysicsProbe.csx`,
`packages/ace/Assets/tests/AceDebrisProbe.csx`.

### Evidence

`AceSlagPhysicsProbe` (live, current engine): **PASS** -
[`logs/ace_slag_physics_probe.log`](logs/ace_slag_physics_probe.log). Before/after:

- A ground kill: moved 0.3 in (was +108.52 in up / 137 in sideways); body stays dynamic
  with 10 shapes, 2200 kg, world-only collision; raw trace through the wreck hits none.
- B mid-air kill: fell 619.9 in with maxUpStep=0 (was +101.95 in up and hung), first
  vertical velocity -553.7 in/s, landed at ground z=8000.
- C stack: top container fell through immediately and landed at z=8000 (topRise=0); phase
  out froze the wreck (`colliders=0 shapes=0 motion=False`) before scaling; hidden wreck
  left no colliders/shapes/renderers.
- D pre-frozen prop killed in air: falls and lands (known mass-inflation caveat below).
- E same-tick spawn+kill: fell 700 in, maxUpStep=0, firstShapes=10 (was pop + freeze).
- F1/F2: a wreck falling through a resting container and a container dropped onto a resting
  wreck both pass through; neither the resting prop nor the wreck moves.
- G player-tagged box dropped onto a resting wreck passes through to world, wreck unmoved.

`AceDebrisProbe` (live): **PASS** - visible slag wreck with tag + `IgnoreTraces` + gravity,
raw trace and a second ACE shot pass through to the backstop, phase-out hides it, ceramic
shatter path still triggers; see
[`logs/ace_debris_probe.log`](logs/ace_debris_probe.log). Baseline before fix:
[`logs/ace_slag_baseline_2026-12-30.log`](logs/ace_slag_baseline_2026-12-30.log).

### Limits

- Frozen-prop wrecks (a prop that was already frozen before armoring) still get the known
  PhysX mass inflation (~129 t instead of ~2.2 t) when the `PhysicsBody` setters unfreeze
  them; it falls correctly but is very heavy.
- Joints/constraints are still not removed from a wreck (ACE removes constraints before
  spawning debris); a welded wreck can stay attached.
- Multiplayer replication of the wreck's added component/tags and its fall/phase-out was
  not exercised with a second client in this pass; the kill RPC calls `Network.Refresh()`
  and the existing transform sync drives the physics, but this is unverified live.
- The wreck is non-solid to props/players and ignored by traces while falling; it is still
  a real dynamic body to the world (and to its own collider shapes). World-only collision
  relies on map geometry carrying the stock `world` tag; if a host project lacks the stock
  collision rules, the wreck still falls/settles but keeps prop collisions (traces still
  ignore it).
- A wreck that is still moving when phase-out begins (27.5 s after the kill, e.g. falling
  into a void) freezes and shrinks in place. Multi-rigidbody models only get their primary
  body woken/frozen; child colliders do get the tags/flags.
- Other manual kill-dependent probes (`AceCrateCookoffProbe`, `AceBallisticsFxProbe`,
  `AcePhysicalShell*`) were not rerun in this pass; the auto combat/contraption probes ran
  and passed during the live runs, and the offline suites are green.
- No new in-game notices or warnings were added (per the revert request).

### Suggested reply (destroyed props)

> Shrinking is intended (it replaces a pop-out with a phase-out). The freezing/floating was
> a bug: destroyed props were being frozen in place on the kill frame, and disabling their
> colliders on a live body caused the upward jump. Fixed for the next update: wrecks now
> fall and settle under gravity, still collide only with the world (not with props or
> players), shots pass through them, and they still shrink away after the debris lifetime.

## QA / release state

- Live: two-client Wiremod visual check (before/after) and both wreck physics probes as
  above; offline suites re-run after the final code (see
  [`logs/offline_suites_2026-12-30.log`](logs/offline_suites_2026-12-30.log)); full
  transcript is in the commit's QA log.
- `release/ace` rebuilt with `python3 tools/dev/publish/prep_release.py`; release script
  checksums match the fixed sources. The Workshop item was not uploaded.
- Editor left warm/clean, play stopped; `config/workshop-addons.json` is byte-identical to
  its pre-test backup; no test props remain in `testing_scene`.
