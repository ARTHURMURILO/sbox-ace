# AD3 dupe persistence for ACE state (task-9)

Status: **live-verified PASS** on `it_ace_combat_dupe` (AD3 3848112733 + ACE, 2026-12-23).
Scope: `packages/ace/Assets/ace/combat/**`, `tests/integration/**`, `docs/reports/ad3-dupe.md`.
No commits/pushes; everything is in the shared worktree for the Lead to integrate.

2027-01-02 update: the second, independent AD3 build (A R II O N, Workshop `3859110213`,
tool id `advdupe`) is also supported and live-verified with **no ACE code change**; see
[`duplicator-ad3-2027-01-02.md`](duplicator-ad3-2027-01-02.md). Everything below is the
original roo AD3 (`3848112733`, tool id `advdupe3`) stage and evidence.

## TL;DR

- **Symptom:** an ACE ammo crate duplicated with Advanced Duplicator 3 came back empty (0/0
  rounds). AD3 persists only `[Property]` members of script components; `AceAmmoCrate.AmmoCount`
  and `Capacity` were `[Sync]`-only, so a pasted crate deserialized with its computed stock gone.
- **Fix:** `AmmoCount`/`Capacity` (and `SupplyActive`) are now `[Property, Sync]`; the same audit
  fixed the other real persistence gaps found across ACE: `AceInternalComponent.Health`/
  `IsDestroyed`, `AceGun.LinkedStores`/`FuseTimeSeconds`, `AceMissileRack.LinkedStores`, and
  `AceMissile`'s plunge-fuse + target fields.
- **Bug-proofing beyond the fields:** `AceInternalComponent.OnStart` no longer revives a persisted
  destroyed internal (`Health = MaxHealth` when Health 0); `AceAmmoCrate.OnStart` restores a
  **pre-fix** dupe (a crate whose file carried no `AmmoCount`/`Capacity`/`SupplyActive`) from its
  stored gun/round/loadout configuration, so old saved dupes paste stocked instead of 0/0.
- **Probe:** extended `ItAceCombatDupeProbe` to round-trip eight roots through the real AD3
  capture → sanitize → paste pipeline (gun, damaged armor, two 100mmC crates, SPG-9 rack, SPG-9
  crate, armed ATL mine, destroyed internal, plus `AceContraptionLink` refs), verify every field,
  then exercise the pasted state live (fire, reload from linked crate, launch from rack and
  auto-reload from linked crate), and finally paste a simulated **pre-fix** dupe and verify the
  restore path. **Live PASS** (see Evidence).

## Root cause (AD3 mechanics)

AD3 `dupecapture.csx` serializes each object with the engine's `GameObject.Serialize()`.
For script components that serializes `[Property]` members only (`[Sync]` does not imply
`[Property]`; a `[Sync]`-only property is not in the capture JSON). The validator keeps unknown
component types by default (`AllowUnknownComponents = true`) and keeps all their keys except event
hooks and ActionGraph-shaped values; references to objects inside the dupe are remapped on paste,
external references are nulled. So the rule is:

> **`[Property]` ⇒ persisted and reference-remapped. `[Sync]`/plain ⇒ lost on capture.**

The crate had config as `[Property]`, but the *live stock* (`AmmoCount`, `Capacity`, and the
wire-gate `SupplyActive`) as `[Sync]` only. Pasting produced a crate with `Capacity = 0` and
`AmmoCount = 0`: the 0/0 crate in the user's screenshot.

A `[Sync]` attribute was often added with `[Property]` for replicated config (e.g. `AceArmor`,
`AceGun.AmmoCount`), which is why those worked. The audit below lists everything that was
missing it, plus the members that must **not** be persisted because they are runtime/caches.

## What changed

| File | Change |
|---|---|
| `packages/ace/Assets/ace/combat/AceAmmoCrate.csx` | `AmmoCount`, `Capacity`, `SupplyActive` → `[Property, Sync]`. New host-only `OnStart` → `RestoreLegacyDupeState()`: when a pasted crate has a complete config (`LoadoutConfigured`, `GunId`, `RoundType`) but `Capacity <= 0 && AmmoCount <= 0`, re-run `Configure` from the stored dimensions/loadout (same path a fresh spawn takes). New dupes always carry stock and skip it; a legitimately too-small crate recomputes to 0 again. |
| `packages/ace/Assets/ace/combat/AceInternalComponent.csx` | `Health`, `IsDestroyed` → `[Property, Sync]`. `OnStart`: `if ( Health <= 0.0 && !IsDestroyed ) Health = MaxHealth` so a persisted destroyed internal keeps `Health 0 / IsDestroyed true` instead of being revived while still flagged destroyed. |
| `packages/ace/Assets/ace/combat/AceGun.csx` | `LinkedStores` (`List<GameObject>`, all crate links) → `[Property]` so multi-crate links are captured and every internal reference is remapped. `FuseTimeSeconds` → `[Property]` (adopted from the linked crate's `FuseTimerSeconds` / timed-fuse wire input; previously plain, so a Timed-fuse gun lost its delay). |
| `packages/ace/Assets/ace/combat/AceMissileRack.csx` | `LinkedStores` → `[Property]` (same multi-crate link fix as the gun). |
| `packages/ace/Assets/ace/combat/AceMissile.csx` | `FusePlungeDepthInches`, `FusePlungeDelaySeconds`, `TargetPosInches`, `HasTargetPos` → `[Property]` (rack-adopted fuse/target config). |
| `tests/integration/projects/ace_combat_dupe/Assets/it/ItAceCombatDupeProbe.csx` | Expanded round-trip probe (details below). |
| `tests/integration/README.md` | `ace_combat_dupe` section updated for the new rig, checks and expected lines. |

No changes were needed in `ace/core/**` (contraption links and spawn markers already persisted),
`ace/compat/**` (wire companions hold no ACE state) or `ace/core/visuals/**` (runtime FX only).

## Persistence audit — every ACE component

Legend: **P** = persisted via `[Property]` (kept in sync with `[Sync]` where clients read it);
**R** = rebuilt/recomputed or runtime-only (intentionally not persisted); **NEW** = added in this
task.

### Combat entities (`ace/combat/**`)

| Component | Persisted (P) | Not persisted (R) and why |
|---|---|---|
| `AceEntity` (base) | — (engine `Component.Id` is the identity; `AceWorld` registration is rebuilt on `OnEnabled`/`OnStart`) | `Revision`, `_world` cache. |
| `AceAmmoCrate` | CrateId, GunId, RoundType, procedural Length/Width/Height, loadout (PropLength, ProjLength, FillerVolume, TracerEnabled, DetDelay, SubCaliberMult, ConeAngle/ConeAngle2, HEAllocation), GuidanceName, FuseName, FuseTimerSeconds, FuseDistanceInches, FusePrimerSeconds, FuseAltitudeInches, FusePlungeDepth/Delay, LoadoutConfigured; **NEW** `AmmoCount`, `Capacity`, `SupplyActive` | `IsTwoPiece` (derived by `Configure`, recomputed by the legacy path), `_internal` (lazy `GetComponent`), `_removalRequested`/`_removeAt` (runtime removal timer). |
| `AceInternalComponent` | ComponentType, MaxHealth, DamageMultiplier, cook-off Filler/Frag/RoundVolume/AmmoCount/Capacity, Burn damage/duration, AutoIgniteOnDestroy, CookoffMachineGun/Missile; **NEW** `Health`, `IsDestroyed` | `DerivedAreaCm2` (recomputed in `OnStart` from collider/model), `Burning`/`BurnIntensity` (a dupe does not resume a burn; its health damage persists), `CookoffCompleted`/`_cookoff*`/`_burn*`/`_worldSize` (runtime timers), `CookoffPops`. |
| `AceArmor` | MaterialId, Ductility, Health, MaxHealth, ArmourMm, MaxArmourMm, IsDestroyed, DerivedAreaCm2, EffectiveMassKg (already `[Property, Sync]`; verified) | `LastHitDirection` (runtime visual hint); `OnStart` recalculates on host / preserves damage fraction; destroyed plates disable colliders. |
| `AceGun` | GunId, RoundType, Prop/Proj length, Filler, DetDelay, cones, HEAllocation, SubCaliberMult, FlechetteCount/Spread, TracerEnabled, AmmoCount, MaxAmmo, FireIntervalSeconds, FuseMode, FuseDistance, PhysicalShells, Range, MaxImpacts, Inaccuracy, DebugDraw, MuzzleOffset, ReloadSeconds/MagReloadSeconds, HeatEnabled/MaxHeatC, VisualFxEnabled, LongBarrel, LinkedStore, LinkRangeInches, FlightMode/FlightStep/FlightMaxSubsteps/FlightGravity, ProjectileTravel, MaxPhysicalShells; **NEW** `LinkedStores`, `FuseTimeSeconds` | `RofLimitRpm` (wire-driven every tick; zeroed when the wire is absent), `TemperatureC` (cooling is transient), `ShotCount`, `LastShotTime`, `LastShot*` flight/replay data, `LastImpactFx*`, `IsReloading`, `ReloadRemainingSeconds`, `ReloadSerial` (must NOT persist: the backing `_reloadRemaining`/`_reloadStore` are runtime; persisting `IsReloading=true` would complete a phantom reload and refill the gun), `_pendingShots`, `_physicalShells`, `_magSpent`, `_nextFireAt`, `_lastFireError`, last-resolved/muzzle caches. `AceGunFx` child is re-added by `OnStart`. |
| `AceGunSignals` | `PipsReady`, `PipsAmmo` (`[Property, Sync]`, already) | `_last*` edge trackers (runtime). Port bindings are Wirebox/Pips state, not ACE state. |
| `AceMissileRack` | MissileId, RackId, LoadedCount, Capacity, LinkedStore, LinkRangeInches, all Warhead* loadout fields, FuseMode/Primer/Timer/Distance/Plunge, AttachGuidance/Guidance*, TargetPos/HasTargetPos, SalvoSize/Interval, ReloadCooldownSeconds, MountDelaySeconds; **NEW** `LinkedStores` | `FireHeld`, `SalvoLaunched`, `SalvoRemaining`, `_nextSalvoTime`, `_nextHeldShotAt` (in-progress salvo/hold), `_tubes`/`_readyCount`/`_lastLoadedSync`/`_nextTubeLoadAt` (rebuilt from `LoadedCount`/`Capacity` on the first host tick via `ReconcileExternalLoaded`; tube visuals are `NotSaved` children rebuilt lazily, loading-in-progress restarts from linked crates). |
| `AceMissile` | MissileId, all Warhead* fields, FuseMode, FusePrimerSeconds, FuseTimerSeconds, ProximityDistanceInches, **NEW** FusePlungeDepth/PlungeDelay, TargetPosInches/HasTargetPos, DebugDraw | In-flight state: `_launched`, `_state`, `_fuse`, `_spec`, `_launcher`, `_ignores`, `_guidance`, `_passBy`, `_warheadRound`, `HasDetonated`, `PlungingDetonation`, position/velocity. Missiles are runtime-launched; a captured/unlaunched missile keeps its config only. |
| `AceExplosive` | Mode, ExplosiveId, State (`[Property, Sync]`), FillerMassKg, FragMassKg, ArmDelaySeconds, FuseTimeSeconds, TriggerHalf X/Y/Z, ChargeLength/Width/Height (already `[Property]`; verified) | `_armTimer`/`_fuseTimer`/`_scanTimer` (after paste, Arming restarts its delay; Armed is immediately live; Detonated stays detonated). |
| `AceFlare` | LifeSeconds, ThermalC, RadarSig (already `[Property]`) | `RemainingSeconds`/`Current*` (reset in `OnStart`; flares are runtime-spawned decoys). |
| `AceGuidance` | SeekerType, View/Seek cones, heat threshold, min/max distance, seek delay/reduction, HasIRCCM, UseLiveSeeker (already `[Property]`) | Lock/tracking/scripted-target runtime state (reacquired). |
| `AceSearchRadar` / `AceTrackingRadar` | RangeInches, ConeDeg, ScanIntervalSeconds (already `[Property]`) | `TrackCount` (sync runtime), `NearestTrack`, `LockedTarget` (reacquired each scan). |
| `AceRwr` | Mode, ConeDeg, RangeInches, PollIntervalSeconds (already `[Property]`) | WarningLevel/Bearing/Range/LastEmitter (sync runtime). |
| `AceIrst` | ConeDeg, ScanIntervalSeconds, HeatAboveAmbient (already `[Property]`) | ContactCount/LastEffHeat/LastBearing/LastRange (sync runtime). |
| `AceSonar` | PowerScale, MaxAngleDeg, BeamWidthDeg, ActiveTransmitting, PulseIntervalSeconds, PassivePollSeconds (already `[Property]`) | ContactCount/PassiveContactCount/LastRange/LastBearing (sync runtime). |
| `AceEcm` | Active, JamDirectionLocal, JamStrengthScale (already `[Property]`) | `IsJamming` (sync runtime, re-derived from `Active` in `OnStart`). |
| `AcePhysicalShell` | — | Runtime projectile: `GunRoot`, `Round`, `Origin/Direction/Speed/Drag/Gravity/Range/Fuse`, `Ignored`, `Stats`, tick state. In-flight shells should never be dupe state. |
| `AceDebrisChunk` | LifetimeSeconds, PhaseOutSeconds, HideAtEnd (already `[Property]`) | Debris age/lifetime tickers; debris is runtime-spawned visual wrecks. |

### Contraption, spawn, wire, tools, visuals, services

| Component | Persisted (P) | Not persisted / rebuilt (R) |
|---|---|---|
| `AceContraptionLink` | `Target` (already `[Property]`; verified remap → pasted target and graph connection). | Graph topology/contraption objects are per-scene (rebuilt by `AceContraptionGraph` scanning joints/parents/links ~0.2 s). |
| `AceSpawnedEntity` | Category, SpawnId (already `[Property]`; verified all categories). | — |
| Wirebox companions `WireAceAmmoCrate`, `WireAceGun`, `WireAceExplosive`, `WireMissileRack` | `WireMissileRack.TubeCount` (`[Property]`, already). | Hold no ACE state: cast `GetComponent<Ace*>()` per call; `_nodeComp` re-resolved / `WireNode` re-added in `OnStart`; output ports re-pushed; `_lastFire`/`_lastReload`/... edge trackers reset (a persisted wire input that is already high can produce one edge on the first tick — Wirebox input persistence/behavior, untested in this stage). |
| Wiremod Port companions `WmAceAmmoCrate`, `WmAceGun`, `WmAceExplosive`, `WmMissileRack` | `WmMissileRack.TubeCount` (`[Property]`, already). | Same: stateless drivers resolving `GetComponent<Ace*>()` / `WmWirePart` lazily; `WmWirePart` is a separate addon component AD3 keeps/validates. |
| `AceArmorTool`, `AceCombatTool` | Tool settings `[Property]` live on the player/toolgun, not on duped props; AD3 denies Player/Toolgun. | — |
| Visual FX components (`AceGunFx`, `AceImpactMark`, `AceImpactHotRim`, `AceExplosionFxLife`, `AceProjectileVisual`, `AceShotReplay`, `AceShrapnelFragment/Flash`, `AceExplosionFlash`) | None (no `[Property]` state). | Entirely runtime; recreated by gameplay. Owned by `ace/core/visuals/**`; untouched here. |
| Systems (`AceWorld`, `AceCombatSystem`, `AceContraptionGraph`, `AcePhysicalShellSystem`, `AceHudSystem`, `WmAcePartsSystem`), UI panels | — | Per-scene services; `AceWorld` re-registers pasted `AceEntity` components on `OnEnabled`/`OnStart`; contraptions and UI rebuild from the scene. |
| Test-only (`AceSelfTestEntity`, probes) | test fixtures | — |

### Notes on the link fields

- `AceGun.LinkedStores`/`AceMissileRack.LinkedStores` are `List<GameObject>`; AD3 captures lists and
  remaps each internal reference (proven by the earlier `ItPersistData` probe and now by the gun/rack
  clone checks). `LinkedStore` (primary/first) was already `[Property]`; persisting the list keeps
  every additional crate link. External links (target not inside the dupe) are nulled by AD3's
  sanitizer and skipped by `ResolveLinkedStores`.
- `AceContraptionLink.Target` is a `[Property]` `GameObject`; remapped and re-read by the graph
  scanner. `FixedJoint.Body`/`ConstraintCleanup.Attachment` were already proven remapped by
  `it_ad3_persistence`.
- Wire companions are rebuilt from components on the same root; `AceAmmoCrate.SupplyActive` now
  persists so a wire-gated crate stays gated across a dupe even if the wire is not carried over.

## Probe: `ItAceCombatDupeProbe` (stage `it_ace_combat_dupe`)

Built on the existing stage (`tests/integration/stages/ace_combat_dupe.json`: Workshop AD3
`3848112733` + `packages/ace/Assets/ace/**` + the probe project). Host only, self-runs on play.
All rig objects are spawned through `AceSpawner` (markers, tags, ownership, network spawn):

1. **Gun + plate:** 100mmC AP (`30/60` cm, 7/10 rounds) and a 50 mm RHA plate (5×200×200 in); one
   scripted AP shot (`{0.0, 0.0, 0.99}`) → `damage=81.631`, health 1023.423→941.792, gun 7→6.
2. **Crates + links:** crateA and crateA2 (40×30×30 in, 100mmC/AP, full loadout, fuse timer 7.5,
   distance 1800, primer 0.25, altitude 4200, plunge 35/0.2, guidance Dumb). `AceAmmoLink.Link`
   crateA → gun (reloads 4: gun 10/10, crateA 45/49), crateA2 → gun (gun full, crateA2 49/49), then
   `crateA2.SupplyActive = false`. `crateA` is damaged through `ApplyInternalDamage(2500 pen / 100
   area = 25 dmg)` → 86.386/111.387 health, and the crate's next tick trims stock to 39/49.
3. **Rack + crateB:** SPG-9 ASR on `1x SPG9` (1/1 loaded, `ReloadCooldownSeconds=0`), linked to
   crateB (30×30×30 in, SPG-9 ASR/HE, loadout 12/70/1500, fuse timer 6.5, ammo 225/225).
4. **Mine + destroyed internal:** ATL mine configured and `Arm()`ed (2 s arm delay; probe waits for
   `StateArmed` before capturing); a destroyed `Engine` internal (Health 0, IsDestroyed=true,
   AutoIgniteOnDestroy=false) on a plain prop.
5. **Contraption links:** `AceContraptionLink` crateA→gun, crateB→rack.
6. **Capture:** `DupeCapture.SerializeAsync` on the 8 roots → log component snippets (AceArmor,
   AceGun, AceAmmoCrate, AceInternalComponent, AceMissileRack, AceExplosive, AceContraptionLink) and
   assert the capture JSON contains the component types plus `AmmoCount`, `Capacity`, `SupplyActive`,
   `LinkedStores`. Also build a **simulated pre-fix dupe** by removing `AmmoCount`/`Capacity`/
   `SupplyActive` from the three `AceAmmoCrate` components in the capture JSON.
7. **Sanitize + paste:** `DupeValidator.SanitizeAsync` → `DupePaste.RunWith` at +2000 X (FreezeMode
   1). Legacy copy sanitized and pasted at +4000 X/+1500 Y (off the firing lane).
8. **Verify** every persisted field above, component ids, tags, spawn markers, `AceWorld.Has`,
   remapped links (`LinkedStore`/`LinkedStores`/`ResolveLinkedStores`), both `AceContraptionLink`
   targets and `AreConnected` for the pasted pairs only, and that originals were not mutated.
9. **Live pasted state:** fire the pasted gun at the pasted plate (damage 81.631, health
   941.792→860.16, ammo 10→9); `TryReload` draws exactly 1 round from pasted crateA (39→38), skips
   the inactive crateA2 (49→49); `TryLaunch` from the pasted rack fires the loaded SPG-9 (adopts
   crateB's HE / 12/70/1500 / Contact, no seeker) and the rack auto-reloads from pasted crateB
   (225→224, `LoadedCount` 1, rack adopts 12/70/1500). Originals unchanged throughout.
10. **Legacy paste verify:** both stripped crates are restored from stored config (capacity 49/49
    and 225/225; crateA 39/49 after its persisted internal-health trim), legacy gun keeps 10 rounds
    and resolves both pasted legacy crates.
11. **Cleanup:** destroys originals + main copies + legacy copies and asserts every watched
    `AceWorld` entity id is gone (33 ids).

Offline check: `ItAceCombatDupeProbe` + staged combat/core/damage/data/audio/visuals/mobility
scripts compiled with `csc` (engine `managed` + `package.facepunch.sandbox` + .NET 11 runtime
assemblies; AD3 capture/validator/paste stubbed because shipped AD3 uses script-only dynamic
calls). Only expected stub/preprocessor diagnostics in unrelated files remain; no errors in the
probe or any file changed by this task (the engine `DuplicationData` type exists; the probe also
uses AD3's public `DupeJson.TypeName`). Live S&box compile/run is the authoritative check.

## Evidence — live run

PASS transcript: `docs/reports/logs/ad3_combat_dupe_pass.log` (probe-run exit 0; console filter
`ACECombatDupe`). Editor was warmed first (`editor-ctl warm`), then the probe run on the warm
staged editor; the stage was not rebuilt while the editor was open for the passing run.

Two consecutive live runs passed on the rebuilt stage (2026-12-23, probe-run exit 0):

- **Run 1 — `docs/reports/logs/ad3_combat_dupe_pass.log`** (editor 281607, 14:44–14:45, total 62.6 s;
  first run on the cold editor, so the mine took ~23 s of wall clock to reach `StateArmed` in
  capped game-time ticks — the probe waits for the state itself).
- **Run 2 — `docs/reports/logs/ad3_combat_dupe_pass2.log`** (same warm editor, 14:46, total 27.8 s;
  `--close` closed the staged editor afterwards).

Key lines (identical values in both runs):

```text
[ACECombatDupe] spawned gun + plate at z=2500 (plate mass=10565.1)
[ACECombatDupe] first shot: fired=True outcome=penetrated target=ItAceCombatDupePlate damage=81.631 penetrated=True health 1023.423 -> 941.792 ammo=6
[ACECombatDupe] crateA internal damaged: damage=25 health=86.386/111.387 destroyed=False
[ACECombatDupe] setup: gun ammo=10/10 linkedStores=2 crateA=45/49 crateA2=49/49 supply=False crateB=225/225 rack=1/1 mineState=1
[ACECombatDupe] snapshot: armor material='RHA' ductility=0 health=941.792/1023.423 armour=48.006/50 destroyed=False; gun id='100mmC' round='AP' ammo=10/10 ... fuseMode='Contact' fuseTime=7.5 fuseDist=1800 linkedStores=2
[ACECombatDupe] snapshot: crateA gun='100mmC' round='AP' ammo=39/49 supply=True dims=40x30x30 loadout=30/60/0 fuse='Contact' timer=7.5 dist=1800 internal=86.386/111.386 destroyed=False
[ACECombatDupe] snapshot: crateA2 ammo=49/49 supply=False internal=111.386; crateB gun='SPG-9 ASR' round='HE' ammo=225/225 loadout=12/70/1500 fuse='Contact' timer=6.5 internal=83.54/83.54
[ACECombatDupe] snapshot: rack missile='SPG-9 ASR' rackId='1x SPG9' loaded=1/1 round='HE'; mine mode='Mine' id='ATL' state=2 filler=50 frag=50 armDelay=2; internal destroyed=True health=0/100
[ACECombatDupe] captured objects=8 bytes=52637 hasArmor=True hasGun=True hasCrate=True hasRack=True hasExplosive=True hasInternal=True hasLink=True hasSpawnMarks=True hasStock=True hasSupply=True hasLinkedStores=True
[ACECombatDupe] legacy dupe simulation: crates=3 strippedStockKeys=9 (pre-fix [Sync]-only AmmoCount/Capacity/SupplyActive)
[ACECombatDupe] sanitize ok=True roots=8 objects=8 constraints=0 dropped=0 clearedRefs=0 clearedEvents=0 summary=clean
[ACECombatDupe] paste roots=8 problems=0
[ACE] AceAmmoCrate 'ItAceCombatDupeCrateA2': legacy dupe carried no persisted stock (0/0); restored capacity=49 ammo=49 from its stored 100mmC/AP configuration.
[ACE] AceAmmoCrate 'ItAceCombatDupeCrateB': legacy dupe carried no persisted stock (0/0); restored capacity=225 ammo=225 from its stored SPG-9 ASR/HE configuration.
[ACE] AceAmmoCrate 'ItAceCombatDupeCrateA': legacy dupe carried no persisted stock (0/0); restored capacity=49 ammo=49 from its stored 100mmC/AP configuration.
[ACECombatDupe] legacy sanitize ok=True roots=8 objects=8 dropped=0 summary=clean
[ACECombatDupe] legacy paste roots=8 problems=0
[ACECombatDupe] pasted armor: material='RHA' health=941.792/1023.423 armour=48.006/50 destroyed=False
[ACECombatDupe] pasted gun: id='100mmC' round='AP' ammo=10/10 fuseMode='Contact' fuseTime=7.5 fuseDist=1800 linkedStores=2 primary='ItAceCombatDupeCrateA'
[ACECombatDupe] pasted crateA: gun='100mmC' round='AP' ammo=39/49 supply=True dims=40x30x30 loadout=30/60/0 guidance='Dumb' fuse='Contact' timer=7.5 dist=1800 internal=86.386/111.387
[ACECombatDupe] pasted crateA2: ammo=49/49 supply=False internal=111.386
[ACECombatDupe] pasted crateB: gun='SPG-9 ASR' round='HE' ammo=225/225 supply=True loadout=12/70/1500 fuse='Contact' timer=6.5
[ACECombatDupe] pasted rack: missile='SPG-9 ASR' rackId='1x SPG9' loaded=1/1 round='HE' cooldownOverride=0 linkedStores=1 primary='ItAceCombatDupeCrateB'
[ACECombatDupe] pasted mine: mode='Mine' id='ATL' state=2 filler=50 frag=50 armDelay=2 triggers=30/30/40 charge=12/12/12
[ACECombatDupe] pasted internal: type='Engine' destroyed=True health=0/100 area=7740
[ACECombatDupe] graph: crateA-gun=True crateB-rack=True copyToOriginal=False gun-plateCopy=False linkTargetA='ItAceCombatDupeGun'
[ACECombatDupe] graph parts: gun=True plate=True crateA=True rack=True mine=True world: crateA=True rack=True mine=True internal=True
[ACECombatDupe] second shot: fired=True target=ItAceCombatDupePlate damage=81.631 health 941.792 -> 860.16 ammo 10 -> 9
[ACECombatDupe] pasted reload: gun ammo 9 -> 10; pasted crateA 39 -> 38; pasted crateA2 49 -> 49 (supply=False); originals unchanged
[ACECombatDupe] pasted rack launch: missile='SPG-9 ASR' round='HE' loadout=12/70/1500 fuse='Contact' loadedAfter=0 crateB=225/225
[ACECombatDupe] pasted rack auto-reload: LoadedCount=1 crateB ammo 225 -> 224 adopted loadout=12/70/1500
[ACECombatDupe] legacy paste verify: crateA=39/49 (restored from config; snapshot was 39/49) crateA2=49/49 internalA=86.386/111.387 gunAmmo=10 gunStores=2
[ACECombatDupe] cleanup checked 33 entity ids
[ACECombatDupe] PASS (spawn -> shot -> links -> AD3 capture/sanitize/paste -> verify armor+gun+crates+rack+mine+internal+links -> fire/reload pasted gun -> launch/reload pasted rack -> legacy dupe restore -> cleanup)
```

The capture JSON snippets in the transcript confirm the persisted members directly: e.g.
`"__type": "AceAmmoCrate"` with `"AmmoCount": 39, "Capacity": 49` (and `"SupplyActive"`, flagged
by `hasSupply=True`); `"__type": "AceInternalComponent"` (Health/IsDestroyed; `hasInternal=True`);
`"AceGun"` with `"AmmoCount": 10` (`hasLinkedStores=True`); `"AceExplosive"` (`"State": 2` per
`pasted mine ... state=2`); `"AceContraptionLink"` (`Target` remapped to the pasted gun per
`linkTargetA='ItAceCombatDupeGun'`); `sanitize ... clearedRefs=0` shows every link stayed internal
and was remapped rather than dropped.

The first full run (`docs/reports/logs/ad3_combat_dupe_run5.log`, before the probe wait fix) passed
every check except the mine-state pair: the probe's fixed 2.6 s wait was too short on a cold,
contended editor (the mine's arm timer advances in capped game-time steps, `min(Time.Delta,
0.25s)`), so the snapshot caught `StateArming` (1) and the paste continued arming to `StateArmed`
(2) by verify time (`FAIL mine State did not persist armed: 2 vs 1`). The probe now waits for
`StateArmed` itself (up to 25 s) before snapshotting; no production behaviour changed for that
fix. `ad3_combat_dupe_run1..4.log` were editor-startup/contention timeouts with no probe run and
were removed after the clean runs.

## Known limits / notes

- **Pre-fix dupes can only be restored to full stock.** Old dupe files have no ammo/capacity
  fields, so `RestoreLegacyDupeState` recomputes capacity from the stored gun/round/dimensions and
  fills the crate. A crate that was partially depleted before an old dupe was saved comes back
  full; an old damaged crate also lacked internal `Health`/`IsDestroyed` (they were `[Sync]`-only),
  so it comes back at full internal health and full stock (the simulated legacy dupe in the probe
  keeps the internally-damaged crate at 39/49 because it only strips the three crate keys).
- `Burning`/`BurnIntensity` and an in-progress cook-off are not persisted; the destroyed internal
  and its damage are. A mine/grenade duplicated mid-arm resumes arming from zero; one duplicated
  while `Armed` stays armed; one duplicated `Detonated` stays detonated.
- Gun reload state (`IsReloading`, remaining time), heat (`TemperatureC`), shot counters, last-shot
  replay data and rack salvo state are intentionally not persisted (see audit). A duplicated gun
  starts cool/idle with its ammo intact; a duplicated rack keeps `LoadedCount`/`Capacity` and its
  tubes rebuild ready/empty from those on the first host tick, then reload from linked crates.
- `AceMissile` config persists, but flight state does not: a missile object captured before launch
  comes back un-launched; in-flight missiles are runtime objects and not dupe state.
- Wire companions were not exercised in this stage (it mounts AD3 + ACE only, no Wirebox/Wiremod
  Port). They hold no ACE state; `TubeCount` was already `[Property]`; `AceAmmoCrate.SupplyActive`
  is now persisted. Wire input values (`Active`, `ROFLimit`, `FuseTime`, `Fire`) belong to
  `WireNode`/`WmWirePart`; if those addons persist inputs, their drivers re-apply them on load.
  `WireAceGun`/`WmAceGun` overwrite `RofLimitRpm` and `FuseTimeSeconds` from wire inputs every
  tick when loaded, so wire input remains the source of truth for those in a wired setup.
- AD3's `Ownable` is removed by validation and re-applied on paste (AD3 behavior); spawn markers,
  tags, `AceWorld` registration and contraption parts were verified on the pasted copies.
- Probe timing: on a cold/contended editor the play scene's first frames can take seconds; the
  probe waits on game state (mine armed) rather than a fixed delay, and the scripted shot values
  are deterministic. A full stage rebuild while an editor is open can wedge its asset/script
  compile (content build against a replaced directory) — close/reopen the editor after rebuilding.
