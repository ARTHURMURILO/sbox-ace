# Integration tests and spikes

Integration tests run in S&box against **staged combined addon projects**. S&box cannot load
several local addon projects together (see [the staging harness](../../tools/dev/staging/README.md)),
so `tools/dev/staging/stage.py` copies our scripts + the adopted Workshop addons' scripts into
one generated project under `_staged/`. Generated projects are git-ignored; the probes and
stage manifests here are ours and committed.

```bash
python3 tools/dev/staging/stage.py build all
# then the Lead opens:
#   tests/integration/_staged/it_ad3_persistence/it_ad3_persistence.sbproj
#   tests/integration/_staged/it_ace_combat_dupe/it_ace_combat_dupe.sbproj
#   tests/integration/_staged/it_ace_sync/it_ace_sync.sbproj
#   tests/integration/_staged/it_sync_probe/it_sync_probe.sbproj
#   tests/integration/_staged/it_interop/it_interop.sbproj
#   tests/integration/_staged/it_wire_spike/it_wire_spike.sbproj
```

Agents drive staged projects themselves with `tools/dev/probe-run`/`editor-ctl` (up to 2
editors, per-project lock, close idle ones). Rebuild the stage before a run if
`packages/**` or the probes changed (stages are snapshots, not links).

## Stages

### `ad3_persistence` — P0-04 AD3 round-trip

Project: `_staged/it_ad3_persistence/it_ad3_persistence.sbproj` (AD3 + ACE core/tests + probes).
Startup scene `it/ad3_persistence.scene` contains `ItPersistProbe`, which builds its own rig in
play mode and runs automatically **on the host**:

- two physics props (A, B) with a parented child V under A and a weld A↔B made exactly like the
  official Weld tool (two hidden `weld` helpers holding `ConstraintCleanup` + `FixedJoint`);
- `ItPersistData` on A (string/int/float/bool/Vector3/Rotation, `List<string>`, `List<int>`,
  `GameObject`/`Component`/`Rigidbody` refs, `List<GameObject>`/`List<Component>`, a raw string
  GUID, an unmarked auto-property, refs to an object outside the capture);
- `ItPersistFields` on A (`[Property]` field, plain public field, plain public auto-property,
  `[Sync]` property), set by **direct assignment** (the dynamic property setter cannot set
  fields), with original values and the captured JSON logged;
- `AceSelfTestEntity` on A with `Label = "ace-label-42"`; tags `ace` and `nostack` on A.

It captures with `DupeCapture.SerializeAsync([A, B], frame)`, runs
`DupeValidator.SanitizeAsync`, pastes with `DupePaste.RunWith(..., destination 300 units away,
freeze mode 2, constraints + parents)` and verifies the copy.

Expected console lines (`read_console '{"filter":"ItPersist"}'`):

- `[ItPersist] capture begin: roots=2 ...`
- `[ItPersist] capture ItPersistData snippet: ...` — proves `__type` = class name and shows the
  ref JSON (component refs carry `component_id`, `go`, `component_type`)
- `[ItPersist] capture AceSelfTestEntity snippet: ...`
- `[ItPersist] sanitize ok=True ... clearedRefs=2 ...` (external GameObject + Component refs)
- `[ItPersist] paste roots=2 problems=0`
- `[ItPersist] PASS (AD3 capture -> sanitize -> paste -> verify)` **or** `FAIL <reason>` lines +
  `FAILED with N failed check(s)`. Informational `expected-not-serialized:` / `expected:` lines
  record that members without `[Property]` (plain public field/property, unmarked auto-property,
  `[Sync]` without `[Property]`) are not persisted — those are expected, not failures.

What a PASS means: ACE/script components persist with values; internal GameObject/Component/
Rigidbody/list refs are remapped; external refs are nulled; raw string GUIDs matching captured
ids are rewritten; tags and children survive; the weld's `FixedJoint.Body` and
`ConstraintCleanup.Attachment` point at the pasted helpers; the pasted `AceSelfTestEntity` is
restored, visible to `AceWorld`, and its `[Property]` Label survives. `[Property]` works on both
properties and fields and is required for persistence (verified live 2026-12-15); `[Sync]` alone
does not serialize. Pasted objects/components get **new** ids; references are remapped.

Remove/ignore this probe for normal ACE scenes; it is test-only and creates objects at runtime.
Run it without other lifecycle probes in the same scene: an AD3 paste registers an
`AceSelfTestEntity` in `AceWorld`, which breaks `AceSelfTest`'s exact world-count checks (observed
in run 1 — that failure was test cross-talk, not an ACE regression).

### `ace_combat_dupe` — ACE combat + AD3 dupe round-trip

Project: `_staged/it_ace_combat_dupe/it_ace_combat_dupe.sbproj` (AD3 scripts + `packages/ace/Assets/ace/**`
plus the probe; no client). Scene `it/ace_combat_dupe.scene` has `ItAceCombatDupeProbe`; console prefix
**`[ACECombatDupe]`**. Host only.

Steps: open the project → `play_start '{}'` → `read_console '{"filter":"ACECombatDupe"}'`. The
probe self-runs (about 5s) and cleans up.

What it does:

1. Spawns a 50 mm RHA plate (5×200×200 in, MassOverride from the known-good formula) and a
   100mmC AP gun (PropLengthCm 30, ProjLengthCm 60, AmmoCount 7) at z=2500 via
   `AceSpawner.SpawnArmorProp` / `SpawnGunProp` (host, `Connection.Local`).
2. Fires one real AP shot (`AceGun.TryFire`, scripted rolls `{0.0, 0.0, 0.99}`) — the
   Damage-verified non-lethal penetration (expected ArmourMm ≈ 50, damage ≈ 81.631, health drops,
   AmmoCount 7→6).
3. Snapshots `AceArmor` (MaterialId, Ductility, Health, MaxHealth, ArmourMm, MaxArmourMm,
   IsDestroyed) and `AceGun` config (GunId, RoundType, lengths, filler, fuse, AmmoCount, MaxAmmo,
   interval, range, max impacts, debug, muzzle offset).
4. AD3 `DupeCapture.SerializeAsync([gun, plate])` → `DupeValidator.SanitizeAsync` →
   `DupePaste.RunWith` at +2000 X (FreezeMode 1), logging the captured `AceArmor` / `AceGun`
   JSON snippets (shows `[Property]` + `[Sync]` fields being captured).
5. Verifies after 1s: armor fields equal (tolerance 0.01), gun config equal, new component ids,
   one component each, tags `ace`, `AceSpawnedEntity` markers (gun/100mmC, armor/RHA),
   `AceWorld.Has` for both, `graph.IsPart` for both.
6. Fires the **pasted** gun at the pasted plate (scripted rolls again): target = pasted plate,
   health drops again, AmmoCount 6→5 — the pasted runtime state is live.
7. Destroys all props; checks every watched `AceWorld` entity id is gone.

Expected `[ACECombatDupe]` lines: `spawned gun + plate …`; `first shot: fired=True … damage=… health A -> B ammo=6`;
`snapshot: armor material='RHA' … destroyed=False; gun id='100mmC' … ammo=6/10 …`;
`capture begin: roots=2 …`; `captured objects=2 … hasArmor=True hasGun=True hasSpawnMarks=True`;
`capture AceArmor snippet: …` / `capture AceGun snippet: …`;
`sanitize ok=True roots=2 … dropped=0`; `paste roots=2 problems=0`;
`pasted armor: …` / `pasted gun: …`; `graph parts: gun=True plate=True …`;
`second shot: fired=True target=ItAceCombatDupePlate damage=… health … ammo=5`;
then `[ACECombatDupe] PASS (spawn -> AP shot -> AD3 capture/sanitize/paste -> verify armor+gun+world+graph -> fire pasted -> cleanup)`
or `FAILED with N failed check(s)` + `FAIL` lines.

Notes: `AceArmor`'s `Health/MaxHealth/ArmourMm/MaxArmourMm/IsDestroyed` and `AceGun.AmmoCount` are
`[Property, Sync]`; AD3 captures them through `[Property]`, and `AceArmor.OnStart` recalculates
after paste while preserving the damage fraction (`Health/MaxHealth`). The second shot is the
runtime-live check. Offline csc check: the probe + staged ACE scripts compile with 0 errors
(AD3 capture/paste methods are stubbed for that check, because shipped AD3 uses engine-script-only
dynamic calls that plain csc cannot compile); live S&box compile/run is the Lead's slot.

**Live result (2026-12-15 20:51, Lead probe-run): PASS.** Spawned plate mass 10565.1; first
shot fired, outcome=penetrated, target=ItAceCombatDupePlate, damage=81.631, health
1023.423→941.792, ammo 7→6; snapshot RHA ductility 0, health 941.792/1023.423, armour 48.006/50,
destroyed=False, gun 100mmC AP ammo 6/10; capture objects=2 (hasArmor/Gun/SpawnMarks True);
sanitize clean; paste roots=2 problems=0; pasted armor and gun identical (health/armour exact);
graph parts True; second shot on the pasted plate fired, damage 81.631, health 941.792→860.16,
ammo=5; cleanup checked 4 entity ids; `[ACECombatDupe] PASS (…)`. Transcripts
`/tmp/probe-run-it_ace_combat_dupe-20261215-205152.log` (20:51) and
`/tmp/probe-run-it_ace_combat_dupe-20261215-205548.log` (20:55 rerun, same PASS values). Timing
note: the 20:55 rerun completed before the 20:56 restage that added Damage's AceArmor persistence
fix to this stage; the physics-unchanged path re-derives identically (Damage), so the final
stage is expected to be unchanged, but that exact stage has not had its own live run. Damage notes the AceArmor fix itself is live-proven end-to-end (20:57 run, combat shots + dupe + graph in one stage).

### `ace_sync` — ACE combat state, two clients

Project: `_staged/it_ace_sync/it_ace_sync.sbproj` (`packages/ace` scripts + `ItAceSyncProbe`;
no AD3). Startup scene `it/ace_sync.scene` has only `Map` + `ItAceSyncProbe`. Console prefix
**`[AceSync]`**. Manager RPCs: `[Rpc.Host] ClientReady` (client → host), `[Rpc.Broadcast]
HostState(float health, float armour, bool destroyed, int ammo)` (host → client).

Live steps (one editor + one local client, like `sync_probe`):

1. Open the project. Host: `network_start_hosting` (enters play mode if needed). The host logs
   `[AceSync] host manager waiting for the client's ClientReady handshake (start a client instance)`.
2. `network_spawn_instance '{"windowed":true}'`; poll `network_status` until the client connects.
   The client's scene starts and ~2s later sends the `ClientReady` RPC; host logs
   `host received ClientReady from <name> ... spawning next frame`. (A 90s-after-connection
   fallback exists but is not the intended path.)
3. Host `t=0.00` spawns `AceSyncPlate` (50mm RHA, 5×200×200 in, frozen) and `AceSyncGun`
   (100mmC AP, 7 rounds via the `SpawnGunProp` overload + `SetRoundType("AP")`) via `AceSpawner`.
   It waits 5s, fires one AP shot with scripted rolls `{0.0, 0.0, 0.99}`, broadcasts its final
   values, then at `t≈15.0` destroys both props. The client is fully loaded before any spawned
   object exists, so this is a real post-join sync proof, not a late-join snapshot.
4. The client polls the networked `AceArmor`/`AceGun` by name every 0.25s, logs its first sight
   and a baseline after 1s, logs every observed change, receives the host's state report, and
   asserts Health dropped, AmmoCount decremented by 1, MaterialId/Ductility/IsDestroyed intact,
   and final synced values equal the host report (health/armour tolerance 0.1, ammo/destroyed
   exact).
5. Client prints its final PASS/FAIL in `<engine>/logs/sbox.log`; the host console (editor) has
   the host lines. Let it run to `host t≈15` for the cleanup line.

Expected host lines (timestamps vary; `t` is seconds after spawn):

```
[AceSync] host manager waiting for the client's ClientReady handshake (start a client instance)
[AceSync] host received ClientReady from Ralph at host t=0.00; spawning next frame
[AceSync] host t=0.00 spawned plate + gun: SetRoundType(AP) ok=True err='' armor health=1023.423/1023.423 armour=50.000/50.000 material='RHA' ductility=0 destroyed=False; gun id='100mmC' round='AP' ammo=7/7 …
[AceSync] host t=5.00 fire OK err='' impacts=1 target=AceSyncPlate damage=81.631 penetrated=True armor health=941.792/1023.423 armour=48.006/50.000 destroyed=False ammo=6
[AceSync] host t=5.00 report broadcast health=941.792 armour=48.006 destroyed=False ammo=6
[AceSync] host t=15.00 cleanup: destroyed plate + gun
```

Expected client lines (`read` `<engine>/logs/sbox.log`, or the client log folder):

```
[AceSync] client manager started; will send ClientReady in ~2s
[AceSync] client t=2.00 sending ClientReady RPC to host
[AceSync] client t=… first saw networked plate/gun: armor health=1023.423 armour=50.000 material='RHA' ductility=0 destroyed=False; gun id='100mmC' round='AP' ammo=7
[AceSync] client t=… baseline: health=1023.423/1023.423 armour=50.000/50.000 material='RHA' ductility=0 destroyed=False ammo=7
[AceSync] client received host state report: health=941.792 armour=48.006 destroyed=False ammo=6
[AceSync] client t=… observed: health=941.792/1023.423 armour=48.006/50.000 destroyed=False material='RHA' ductility=0 ammo=6 hostReport=True
[AceSync] client t=… final: health=1023.423 -> 941.792 (host 941.792); armour=50.000 -> 48.006 (host 48.006); ammo=7 -> 6 (host 6); material='RHA' ductility=0 destroyed=False; hostReport destroyed=False
[AceSync] client PASS (Health dropped from 1023.423 to 941.792, AmmoCount 7 -> 6, material/ductility intact, final equals host report)
```

On failure the client logs one or more `[AceSync] client t=… <check reason>` warnings and
`[AceSync] client FAILED with N failed check(s)` (e.g. never saw the objects, Health didn't drop,
Ammo didn't decrement, values differ from the host report, or timeout after 40s). Host-side
lines always carry `host t=`; client-side lines carry `client t=` (client clock starts at its
scene start, so use the engine timestamps to line up the two logs). HostState uses floats for
health/armour; the client tolerance is 0.1. No `Network.Refresh` is needed for synced properties;
the only post-spawn additions are the ordinary networked spawns themselves, made after the
client's scene is live.

Notes: the stage was restaged 21:36 with Damage's `AceArmor` replica hardening — `DerivedAreaCm2`/
`EffectiveMassKg` now `[Property, Sync]`, and `AceArmor.OnStart` only recalculates on the host
(or when `MaxHealth <= 0`), so a remote replica does not re-derive over synced
Health/ArmourMm state. Without that, the client baseline could differ from the host's before the
shot. Client timing values (`client t=`) are measured from the client manager's scene start,
while host `t=` values are measured from spawn; use the engine timestamps to correlate the two
logs. The client's PASS requires the host's `HostState` broadcast, not just a local change, so
the final synced values are compared to the host's own numbers.

**Live result (2026-12-15 21:56): PASS** (clean rerun; editor 216007 + client 216457, both
closed). Client manager started 21:56:06 → `client t=2.04 sending ClientReady RPC` 21:56:19.1041
→ host `received ClientReady from Barney at host t=0.00; spawning next frame` 21:56:19; host
`t=0.00` spawned health 1023.423 / armour 50 / ammo 7/7, `t=5.02` fire OK `damage=81.631`
→ health 941.792/1023.423, armour 48.006, ammo 6; report broadcast; `t=15.01` cleanup. Client
baseline 1023.423/50/ammo 7; `received host state report health=941.792 armour=48.006
destroyed=False ammo=6` at 21:56:24.6620; observed/final match; `[AceSync] client PASS (Health
dropped from 1023.423 to 941.792, AmmoCount 7 -> 6, material/ductility intact, final equals host
report)`. `HostState` broadcast + `[Sync]` polling both proven post-join.

**Slot protocol:** the first attempt was interrupted when a concurrent `probe-run`
closed the ace_sync editor (pid 214906) mid-handshake. `probe-run`'s flock serializes
probe-run vs probe-run only; a manually hosted two-client run (`network_start_hosting` +
`network_spawn_instance`) needs an announced window and must not overlap another agent's
probe-run. The clean rerun above passed.

### `wire_spike` — Wirebox BETA x ACE (task-36)

Project: `_staged/it_wire_spike/it_wire_spike.sbproj` — AD3 (`3848112733`) + Wirebox BETA
(`3845705274`: scripts, materials, models, ui) + `packages/ace` `ace/**` + the spike project
`tests/integration/projects/wire_spike` (`ItWireSpikeProbe.csx`, `ItAceGunWireAdapter.csx`,
`it/wire_spike.scene` = `Map` + probe). Host only; the probe is saved in the scene (no
`--probe`/relaunch needed). Full findings and API-surface notes:
[docs/reports/wire-spike.md](../../docs/reports/wire-spike.md).

```sh
python3 tools/dev/staging/stage.py build wire_spike
tools/dev/probe-run tests/integration/_staged/it_wire_spike/it_wire_spike.sbproj \
  --until '\[WireSpike\] (PASS|FAILED)' --wait 3 --grep 'WireSpike' \
  --timeout 420 --close --log /tmp/wire-spike.log
```

What it proves (all live on engine 26.12.15b, 2026-12-16 02:58): Wirebox loads with ACE without
`.csx` diagnostics/class collisions (`WireWiringTool` resolves as a `ToolMode`; 196 Wirebox
meta types); a stock `WireButton.Out` wired to the spike adapter's `Fire` input fires the
`AceGun` (golden AP 81.631, health 1023.423→941.792, ammo 7→6); `Button.Out` + `Constant.Value1`
→ stock `WireGate` (`GateId="and"`) → `Fire` fires on press (health →860.16, ammo 6→5); adapter
outputs `Ready/AmmoCount/Entity` update; the Pips/Sandbox bridge reports 0 ports for the ACE gun
(stock bridge only covers generated Sandbox ports); and AD3 captures/sanitizes/pastes the five
wired roots with `WireNode.Links`/`WireLink.Source` remapped to the pasted nodes, then the
pasted Button fires the pasted gun at the pasted plate (860.16→778.529, ammo 5→4) without
touching the originals. The adapter is spike-only; see the report for the recommended
production adapter shape, Pips limits, ownership/allowlist and multiplayer open items.

Expected key lines:

```
[WireSpike] load: TypeLibrary resolved 14/14 names
[WireSpike] load: ToolMode registry count=111 WireWiringTool.GetType=True WireWiringTool.asToolMode=True WireMeta.types=196 WireMeta.sandboxPorts=78
[WireSpike] direct result: health 1023.423 -> 941.792 ammo 7 -> 6 buttonOut=1 adapterFire=1
[WireSpike] gate result: health 941.792 -> 860.16 ammo 6 -> 5 gate A=1 B=1 Out=1 adapterFire=1
[WireSpike] adapter outputs: Ready=1 AmmoCount=5 EntityIsGun=True (gun ammo=5, released gateOut=0, adapterFire=0)
[WireSpike] bridge/Pips: WireBridgeScan.Discover(gun)=0 HasPorts(gun)=False WireMeta.PortsOf(AceGun)=0 WireMeta.PortsOf(ItAceGunWireAdapter)=0 WirePorts.HasAny(gun)=True WirePorts inputs=[Fire,Reload] outputs=[Ready,AmmoCount,Entity]
[WireSpike] pasted links: fire present=True remapped=True (source=WireNode); AND.A present=True remapped=True; AND.B present=True remapped=True; adapterLinks=1 gateLinks=2
[WireSpike] pasted fire result: health 860.16 -> 778.529 ammo 5 -> 4 gateOut=1 adapterFire=1 original plate health 860.16 -> 860.16
[WireSpike] PASS (load check -> Button->adapter Fire -> Button+Constant->AND->Fire -> outputs/Pips bridge check -> AD3 wired dupe -> pasted wire fire -> cleanup)
```

Notes: reset `AceCombatSystem.SetScriptedRolls({0,0,0.99})` before every shot (one-shot queue;
otherwise later shots fall back to random rolls and still deal damage but not 81.631). AD3
inlines `WireLink` property objects, so no literal `"WireLink"` type name appears in the capture
JSON; check `WireNode.Links` + its `Source` field instead. The full Wirebox script set is not
plain-csc-clean (script-compiler-only idioms); live load is authoritative. Wirebox's install
path and licence notice are recorded in the report; only the staged copy is used.

### `wire_ace_probe` — wired two-client sync (task-47)

Stage `tests/integration/stages/wire_ace_probe.json` (Wirebox BETA + AD3 + ACE + probe scene).
Rebuild with `python3 tools/dev/staging/stage.py build wire_ace_probe`, open the staged
`.sbproj`, add `AceWireSyncProbe` to the startup scene (or use
`tools/dev/probe-run ... --probe AceWireSyncProbe --timeout 5 --no-cleanup --keep-open`),
then `network_start_hosting` and `network_spawn_instance {"windowed":true}` via
`tools/dev/sbox-cli`. **Live PASS 2026-12-16 10:39:** client baseline ammo=12 before the
host fired, client observed ammo 12->11 and charge 0->2->3 in order, host report
(health=920.1 ammo=11 chargeState=3) matched exactly; both peers logged `[WireSync] ... PASS`.
Evidence and transcript paths: [docs/reports/wire-spike.md](../../docs/reports/wire-spike.md)
"Two-client live PASS".

### `sync_probe` — script networking capability (two clients)

Project: `_staged/it_sync_probe/it_sync_probe.sbproj`. Scene `it/sync_probe.scene` has
`ItSyncProbe`.

1. Host opens the project and uses the editor's network tools:
   `network_start_hosting` (hosts and enters play if needed), then
   `network_spawn_instance '{"windowed":true}'` and poll `network_status` until the client
   connects. (The spawned client logs to `<engine>/logs/sbox.log`; the host console is the
   editor's console/`sbox-dev.log`.) The manager logs
   `[ItSync] host manager waiting for a second connection`.
2. A connection existing does **not** mean the client's scene is loaded: in the first run the
   connection appeared ~57s before the client's components started, so the whole timeline ran
   too early. The manager therefore waits for the client's `[Rpc.Host] ClientReady` handshake
   (sent by the client's `ItSyncProbe` ~2s after its scene is live; host logs
   `host received ClientReady from <name>`), with a 90s-after-connection fallback. Then the host spawns
   `ItSyncPre` (components `ItSyncNet`, and `ItSyncChange` added by type name) and
   `ItSyncRefreshTarget` (only `ItSyncLate` watcher) with `NetworkSpawn()`.
3. `ItSyncNet` (host) sets `[Sync]` owner-authoritative values and
   `[Sync(SyncFlags.FromHost)]` values every second. The client logs `CLIENT received ...` and a
    5-second heartbeat. It also sets a `[Sync(SyncFlags.FromHost | SyncFlags.Query)]` property
   (`HostPolled`) as a fallback probe: Query mode polls the getter, so if normal setter sync fails
   but `CLIENT received HostPolled` appears, Query mode is the working pattern.
4. `[Change]` is **not supported** in scripts on this build: the console logs
   `[ChangeAttribute] requires C# code generation and is not supported on script declarations`,
   and in the first live attempt its presence stopped the whole script module from registering
   (no component types, `Missing Component` for the probe). `ItSyncChange.csx` stays in the
   project sources as the repro but is **excluded** from the stage manifest; the manager logs
   `ItSyncChange type not found` and continues. Use polling/`[Sync]` + `Network.Refresh`/RPC
   instead. (Test RPC is step 5.)
5. `ItSyncRpc` (added by type name, so RPC codegen problems can't break the sync test): 3 seconds
   after the client receives the object it calls `[Rpc.Host] HostPing(42)`; the host logs the
   caller and calls `[Rpc.Broadcast] ClientPong(43)`. Watch for
   `RPC client calling HostPing`, `RPC host received HostPing` and `RPC broadcast received ClientPong`
   on host/client respectively. Missing lines point at the failing hop.
6. Refresh timeline on the host (8s apart, only after ClientReady): add `ItSyncExtra` → `Refresh(extra)` → add child →
   `Refresh(child)` → add `ItSyncExtraB` → `Refresh()` (whole object). The watcher logs
   `refresh-target SAW ...` when each addition arrives (with `host=False` on the client), plus a
   5-second heartbeat of what it has seen.

Interpretation notes: host-side `SAW` lines are expected for locally added objects; the client's
lines prove what crossed the network. **Absence** of `CLIENT received`/`CHANGE`/client `SAW`
lines (while heartbeats show the watcher is running) is the negative result. Compile errors for
`[Change]` appear as `scripts/it/itSyncChange.csx...` warnings; in that case the manager logs
`ItSyncChange type not found`.

`Network.Refresh` API used: `gameObject.Network.Refresh()`, `.Refresh(Component)`,
`.Refresh(GameObject)` (`Sandbox.GameObject.NetworkAccessor`, docs: refresh whole object / a
child object / one component). Adopted addons already call `go.Network.Refresh()` (AD3) and
`go.Network.Refresh( flame )` (Tool Tweaks), `if (Network.Active) Network.Refresh()`.

**Live run 2 (2026-12-15 21:29–21:30) — handshake + Refresh proof: PASS.** Editor 186905 +
client 187571 (log `sbox.log:326`). Client `ClientReady` 21:29:52.2363 → host received
21:29:52.2941 and spawned `ItSyncPre` + `ItSyncRefreshTarget`. Host added `ItSyncExtra`
(77/88/extra-77) **without** Refresh at 21:30:00.3211; client heartbeats at 21:30:00.0663 and
21:30:04.8204 showed `extra=False`. Host `Network.Refresh(ItSyncExtra)` at 21:30:08.2896 →
client `ItSyncExtra start host=False proxy=True values=77/88/extra-77` at 21:30:08.3498 and
`SAW ItSyncExtra` at 21:30:08.3765 (~60 ms). Child added without Refresh at 21:30:16.2986 →
`Refresh(ItSyncLateChild)` 21:30:24.2846 → client `SAW child` 21:30:24.8518. After adding
`ItSyncExtraB` and calling whole-object `Refresh()`, final heartbeats report
`extra=True extraB=True child=True`; the timeline completes tick-75 with every `[Sync]`
(HostCounter/OwnerCounter) and Query (HostPolled) value received on the client. **Post-join
additions require `Network.Refresh`; all three overloads propagate in ~60 ms; the
`[Rpc.Host] ClientReady` handshake works.**

### `interop` — P0-02 adopted addon interop

Project: `_staged/it_interop/it_interop.sbproj` — AD3, Precision Tool, Stacker, Wirebox, Tool
Tweaks (from the steamcmd copy), ACE core, and `ItInteropProbe`. This is the biggest stage
(~2000 asset files, 92 scripts) and proves the adopted addons' scripts coexist in one project.

On load, `ItCrossSourceProbe.csx` logs a direct compile-time cross-addon reference check. In play
mode `ItInteropProbe` logs:

- `TypeLibrary found name=AdvDupe3Tool ...`, `PrecisionTool`, `StackerTool`, `WireNode`,
  `ToolTweaks*`, `AceSelfTestEntity`, plus a control `NoSuchTypeForProbe` that must be missing;
- `ToolMode registry count=...` and adopted `ToolMode` entries — confirms the toolgun's global
  tool list includes the adopted tools;
- dynamic create of `ItInteropMarker` by `TypeDescription`, `TypeLibrary.SetProperty` /
  `GetPropertyValue` round-trip, and find-by-type-name-string on the object.

Expected: no duplicate-type/path errors from staging, no script compile warnings for our probes,
all adopted type names resolved, adopted ToolMode entries listed. If one adopted addon's script
fails to compile in the combined project, its type is missing — compare against the per-addon
console lines. This stage is optional for the first live pass; it may surface pre-existing
compilation quirks in adopted addons that don't affect ACE.

## Adding a test

1. Put probe scripts/assets under `tests/integration/projects/<name>/Assets/...` (use an `it/`
   folder to keep names unique; component class names global — prefix with `It`).
2. Add `tests/integration/stages/<name>.json` listing sources (see the harness README).
3. Add a scene with your probe component object; set `startup_scene`.
4. Build and ask the Lead to open the generated `.sbproj`; document expected `[...]` console lines.

Keep test scenes to the map + your own probe object. Templates can pick up other components
over time (the first probe scenes inherited an `AceSelfTest` object from ACE's saved template,
which then failed its exact-count checks and logged `Missing Component` in projects without ACE).
An unsupported attribute in one staged script can also stop the whole script module from
registering — if every `It*` component is "missing", check the console for attribute/codegen
warnings *before* assuming the probe logic is wrong.

Script limits to respect (confirmed on build 26.12.15a): no namespaces in adopted addons (types
are global); no struct/tuple/abstract class/event declarations; no `async void` (use
`async Task`); no `GetType()` at runtime; no `[ConVar]`/`[ConCmd]`; static classes hold only
static methods/const/static-readonly fields; `[Sync]`, `[Sync(Flags)]`, `[Rpc.*]`, `[Change]`
compile but networking behavior must be verified live (that is this stage's job).
