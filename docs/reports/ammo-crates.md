# Ammo crates: cook-off explosions, in-place update, undo labels

Date: 2026-12-18
Owner: crates
Task: task-5 (ACE Menu crate batch items 4, 5 and 8)

Three ACE Menu ammo-crate features:

- **A. Crates are damageable and cook off** when shot or hit by HE.
- **B. Left click on a placed crate updates it in place** from Crate Config.
- **C. Undo labels are descriptive** instead of "Undo ACE Menu".

Reference: `../ArmoredCombatExtended/lua/entities/acf_ammo/init.lua`,
`../ArmoredCombatExtended/lua/weapons/gmod_tool/stools/acemenu.lua` and
`../ArmoredCombatExtended/lua/acf/server/sv_acfdamage.lua` (ACE, MIT, Copyright (c)
2022 Mr Marty).

## A. Crate cook-off

### Upstream behaviour

- `acf_ammo:ACF_Activate` derives health as `(ACF.Volume / ACE.Threshold) / 20`
  where `ACF.Volume = PhysObj:GetVolume() * 16.38` (cm3) and `ACE.Threshold` is
  264.7. Ammo crates deliberately get 1/20 of a prop's health.
- `acf_ammo:ACF_OnDamage` applies normal ACE prop damage, trims the stored ammo to
  the remaining health fraction on small hits, and on a big hit calls
  `StartCookoff` (or removes a Refill crate).
- `acf_ammo:Think` runs the cook-off: accelerating pops, every other pop spawning a
  mini HE shell, then a scaled final explosion (`CookoffScale = 0.4`) and the crate
  is removed.

### Port

`AceAmmoCrate.Configure` now attaches and configures an `AceInternalComponent`
(`ComponentType` "Ammo") on the crate root. Both spawn paths go through
`Configure`, so the procedural scalable crate and the legacy
`AceSpawner.SpawnAmmoCrateProp` path get it, as do probe-built crates.

ACE-derived values (all from the configured weapon/round and the crate box):

| Field | Value |
|---|---|
| `MaxHealth` | `max( (L*W*H*16.38 / 264.7) / 20, 1 )` |
| `CookoffFillerKg` | `blast * 0.55`; `blast` = `BoomFillerMass`, else `FillerMass`, else `PropMass * 2 * (PBase/HEPower)`; 0 for Refill |
| `CookoffFragKg` | `max( CasingMass, 0.05 )` |
| `CookoffRoundVolume` | `round.RoundVolume` (`FrArea * (ProjLength + PropLength)`) |
| `CookoffAmmoCount` / `CookoffCapacity` | live `AmmoCount` / `Capacity` |
| machine gun / missile flags | gun class `MG` / `missile` |

Existing integration does the rest without editing other owners' files:

- A direct gun hit on the crate goes through `AceGun`'s non-ACE branch, which finds
  the `AceInternalComponent` and applies crit damage (the crate has no `AceArmor`;
  passive armor activation refuses ACE entities).
- HE blast and fragments collect `AceInternalComponent` targets in
  `AceCombatEffects.CollectHeTargets`.

Crate lifecycle (`AceAmmoCrate.OnUpdate`, host):

- Damaged crates trim stock to the remaining health fraction (ACE behaviour).
- The crate stays visible during the pops; when the finale has run
  (`AceInternalComponent.CookoffCompleted`) it is removed 0.1 s later.
- Refill crates are removed on destruction without a cook-off.
- A destroyed crate with no cook-off mass is removed after 0.5 s.

`AceInternalComponent` gained only read-only host state used by the crate/handoff
(`IsCookoffActive`, `CookoffCompleted`, `CookoffPops`) plus two cook-off hint
properties (machine gun, missile) passed to the existing `ComputeCookoffConfig`.

## B. In-place crate update

### Upstream behaviour

`acemenu.lua:LeftClick` calls `trace.Entity:Update(ArgTable)` when aiming at an
`acf_ammo` with `CanUpdate`. `acf_ammo:Update` refuses Refill, unlinks guns when the
weapon changed or the new round is blacklisted for a linked gun, then rebuilds the
ammo and sets `Ammo = floor(Capacity * oldAmmoFraction)`.

### Port

- `AceAmmoCrate.UpdateConfiguration(gunId, roundType, gunDef, round, loadout,
  guidance, fuse, out message)` is the host API. It keeps the entity, model and
  dimensions, recomputes capacity, restores the ammo fraction (floored and
  clamped), and refreshes the internal cook-off config/stock.
- `AceCombatTool.UpdateCrate` is the `[Rpc.Host(NetFlags.OwnerOnly)]` path,
  mirroring `Spawn`. `SpawnAtAim` routes to it when `SpawnKind == 2` and a crate is
  under the crosshair instead of spawning a new crate.
- `PrimaryAction` reads "Update crate" when aimed at a crate; the Crate Config
  detail pane shows a live note while aiming at a placed crate.
- Unlink rules: a linked `AceGun`/`AceMissileRack` is unlinked when the configured
  weapon changes or when it cannot use the new round; otherwise it adopts the new
  round type.
- Refill updates are refused with ACE's message.
- `GunId` and `RoundId` are now `[Property, Sync]` so clients see the identity
  change; `Capacity`/`AmmoCount` were already `[Sync]`. Wire outputs read the live
  crate each tick, and the visual is untouched.

## C. Undo labels

`AceCombatTool` called `AddUndoObject(root, Name)`, so every ACE Menu spawn was
labelled with the tool name. It now passes a per-spawn label:

- gun: `ACE Gun <gun id>` (for example `ACE Gun 100mmC`)
- rack: `Missile Rack <missile id>`
- crate: `Ammo box <weapon id> <round>` (for example `Ammo box 100mmC AP`)

## Verification

Offline suites (all green, log `docs/reports/logs/ace_crate_offline_suites.log`):

| Suite | Result |
|---|---|
| `tests/damage/run.sh` | TOTAL checks=66093 failures=0 |
| `tools/golden-compare/guns/run.sh` | checks=5168 failures=0, PASS |
| `tools/golden-compare/points/run.sh` | checks=200 failures=0, PASS |
| `python3 tools/lua-extract/verify.py` | ACE fixture verification: PASS |
| `python3 tools/asset-pipeline/selftest.py --ace-root ../ArmoredCombatExtended` | SELFTEST OK |

Live probes (dev project, `tools/dev/probe-run packages/ace --probe ...`):

- `AceCrateUpdateProbe` PASS (`docs/reports/logs/ace_crate_update_probe.log`):
  capacity 100 with a 0.67 fraction; same-weapon update kept the entity,
  dimensions and fraction (67/100), kept the compatible gun and unlinked the
  incompatible one; weapon change to 7.62mmMG unlinked the remaining gun and
  recomputed capacity 100 -> 159201 with ammo 106664 = floor(159201 * 0.67);
  Refill update refused.
- `AceCrateCookoffProbe` PASS (`docs/reports/logs/ace_crate_cookoff_probe.log`):
  - Internal config on a 40x40x40 crate: health 198.02, filler 0.544 kg, frag
    0.05 kg, round volume 7068.6, ammo 100/100.
  - AP: a direct AP hit destroyed the internal (not a silent stop), the cook-off
    started with 2 pops over 0.594 s, pops + finale ran, the witness went
    268.039 -> 71.230 (killed by the finale), the crate stayed present during the
    pops and was removed after the finale.
  - HE: the shell explosion destroyed the internal and started a 2-pop,
    0.698 s cook-off with 3 processed explosions; the crate was removed after
    the finale. The shielded witness (behind the crate, unreachable by the shell)
    stayed at 268.039 after the shell and was driven to 1.157 (killed) by the
    cook-off, which proves the cook-off damage causally. A 5x300x300 / 540 kg
    front witness (2266.15 HP) was killed by the HE shell itself, so it logs the
    shell split rather than gating the cook-off.
  - Legacy `SpawnAmmoCrateProp` crate got the internal; a destroyed Refill crate
    was removed without a cook-off.
- `AceAmmoProbe` PASS (`docs/reports/logs/ace_crate_ammo_probe_regression.log`):
  linked depletion 42 -> 32, reload transfer, wrong-type and Refill refusals,
  empty-store denials and unlinked compatibility all unchanged.

## Known gaps

- Client-side HUD for the full crate loadout still reads `[Property]` fields
  (only `GunId`/`RoundType` are synced). The crate is host-authoritative; a client
  may show stale loadout slider values until the crate is re-selected.
- Unlinking a gun sets `AceGun.LinkedStore`, which is `[Property]` (not synced) in
  another owner's file; host behaviour is correct but a client HUD may lag.
- The cook-off is ACE's slice: pops are queued mini HE detonations (ACE pops real
  shells) and the ammo count is not decremented per pop; the crate is removed at
  the end.
- A single 100 mm HE blast chips rather than kills a large crate's ACE health
  (~198 for a 40 in box, matching ACE's HP formula), so the HE probe weakens the
  internal first to exercise the cook-off trigger. AP direct hits destroy the
  internal and cook the crate off; HE needs repeat or bigger filler. Crate HP was
  deliberately not tuned to make the test pass.
- Undo labels are not machine-verified (the undo toast is user-visible only); the
  code path is the engine `AddUndoObject(go, name)` already used by stock tools.
- Multiplayer was not two-client tested; [Sync] properties were verified in
  single-player host only.
