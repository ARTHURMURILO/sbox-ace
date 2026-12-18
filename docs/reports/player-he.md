# Player HE blast and fragment damage

Date: 2026-12-18. Status: **live** (single-client host probe + offline golden cases).

## Problem

`AceCombatEffects.DetonateHe` ported the ACE_HE target loop for ACE armor parts,
plain rigidbody props and internal components. Players were skipped in the plain
prop pass, had no `AceArmor`, and were not collected as targets, so an HE shell,
charge, mine, grenade or missile could not hurt a player. In GMod ACE, players
are ordinary `Squishy` targets inside `ACE_HE` and take both the blast and the
fragment calls through `ACE_SquishyDamage` -> `Entity:TakeDamage`.

## Mapping decision (S&box)

HE blast and fragment energy is mapped through the same `ACE_SquishyDamage`
math the port already uses for direct bullet hits, then applied through stock
`Player.OnDamage`:

- **Math:** `AceDamageSquishy.Compute` (new pure script under `ace/damage/`) is
  the old `AceGun.ComputeSquishyDamage` body extracted for reuse. It implements
  ACE's body mass ratio, region bone armor, flesh thickness penetration fraction,
  caliber/base damage, limb caps and absorbed kinetic energy. Both `AceGun`
  direct hits and HE use it.
- **Body armor:** ACE uses `BodyArmor = 3 * (1 + Armor/100)` inside the squishy
  math. The port passes `bodyArmorMm = 0`, because stock `Player.OnDamage`
  already subtracts flat `Player.Armour`; applying both would double-mitigate.
  This matches the existing direct-hit mapping.
- **Target geometry:** `CollectHeTargets` now collects players. The target area
  follows `ACE_Activate`'s OBB fallback: the `PlayerController` capsule width
  (`2 * BodyRadius`, 32 in) and current height (72 in standing, 36 in ducked),
  box face sum times 6.45. Distance uses the player root position (`WorldPosition`,
  the feet/hull origin), like `Tar:GetPos()`. The trace point is the body center.
- **Line of sight:** trace from the blast to the body center and accept a hit on
  the player; if blocked or missed, retry the nearest body-box point, eyes and
  feet (the nearest-first fallback from `ACE_HE`'s Squishy branch). A blast
  inside/touching the player's box counts as direct LOS.
- **Blast:** `Blast.Penetration = PowerFraction ^ HEBlastPen * AreaAdjusted`,
  `Kinetic = 0`, type `"HE"`, applied as a torso hit.
- **Fragments:** `FragHit = Fragments * AreaFraction`, per-target drag on
  `FragVel`, `Kinetic(FragVel, FragWeight * FragHit, 1500)`, penetration area
  `FragArea * FragHit`, type `"Frag"`, applied as a torso hit. Fragment energy
  can kill even when the blast feathering is tiny; both calls can apply in one
  detonation, as in ACE.
- **Power accounting:** after an accepted blast, the HE loop computes the same
  dummy RHA loss against `BoneArmor + FleshThickness` that `ACE_SquishyDamage`
  returns for `BlastRes.Loss` and spends `PowerFraction * Loss / 2`. A blocked
  target (godmode, spawn protection, PvP) spends nothing, matching the early
  return in `canDamagePlayer`.
- **`Player.OnDamage`:** one `DamageInfo` per accepted blast/fragment call, with
  `Origin = blast position`, `Position = body center`, `Tags = Explosion`, and a
  blast impulse for the death ragdoll. Stock code then owns health, flat armour,
  PvP, godmode, spawn protection, damage indicators, death/ragdoll and the
  blast knockback on living players. Damage below 1.0 is skipped, same threshold
  as the direct-hit player path.
- **Blame:** gun HE shells pass the gun owner (the existing
  `ResolveOwnerPlayer`, with local-player fallback for unowned test guns) and the
  gun GameObject as attacker/weapon. Explosives, mines, missiles and cook-off
  sources pass the owning player resolved from `Ownable` on the source, plus the
  source GameObject as weapon; unowned/world explosions have no attacker. Self
  damage is allowed by stock `Player.OnDamage` (`attacker == victim`), PvP-off
  blocks other players' HE, and kills credit the owner.
- **Direct hits:** a HE shell that directly hits a player applies the direct
  squishy hit and then its own detonation applies blast/fragments, matching
  upstream `roundhe.lua` (`propimpact` then `endflight` -> `ACE_HE`).

## Reference

- `ArmoredCombatExtended/lua/acf/server/sv_acfdamage.lua` `ACE_HE`: target list,
  Squishy fallback trace, blast/fragment formulas and power spending.
- `ArmoredCombatExtended/lua/acf/server/sv_acfbase.lua` `ACE_SquishyDamage`,
  `ACE_Damage` and `ACE_Activate` (player OBB area).
- Stock Sandbox `Code/Player/Player.cs` `OnDamage`, `GetExplosionKnockback`,
  `DamageBlame` and `RagdollPush` for the S&box integration points.

## Changes

- `packages/ace/Assets/ace/damage/AceDamageSquishy.csx` (new): pure squishy
  damage math + player box area helper.
- `packages/ace/Assets/ace/combat/AceCombatEffects.csx`: player target
  collection, LOS fallback, blast/fragment application, dummy loss, owner
  resolution and player logging; target `AreaCm2` recorded for all target kinds.
- `packages/ace/Assets/ace/combat/AceCombatSystem.csx`: queued explosions carry
  attacker and weapon.
- `AceGun.csx`, `AceExplosive.csx`, `AceArmor.csx`, `AceInternalComponent.csx`,
  `AceMissile.csx`: pass attacker/weapon at all explosion call sites; gun
  `ComputeSquishyDamage` delegates to `AceDamageSquishy`.
- `packages/ace/Assets/tests/AcePlayerHeProbe.csx` (new): live probe.
- `tools/data-gen/lua/generate_damage_fixtures.lua`: 21 new `ACE_SquishyDamage`
  golden cases generated by running the unmodified reference function.
- `tests/fixtures/damage/squishy_cases.json` (new), `tests/damage/Program.cs`,
  `tests/damage/README.md`, `tools/data-gen/README.md`.
- `README.md`, `docs/parity-status.md`, `docs/workshop/workshop-page.md`.

## Offline evidence

```text
tests/damage/run.sh                    TOTAL checks=66093 failures=0  (was 65988; +105 checks)
tools/golden-compare/guns/run.sh       checks=5168 failures=0  PASS
tools/golden-compare/points/run.sh     checks=200 failures=0  PASS
python3 tools/lua-extract/verify.py    ACE fixture verification: PASS
python3 tools/asset-pipeline/selftest.py --ace-root ../ArmoredCombatExtended  SELFTEST OK
```

The new `squishy_player` family has 21 golden cases (torso/head/arm/leg, ACE
Bones 0/1/2/3/4/6, masses 45/90/180 kg, MaxHealth caps 60/100/200, below/partial/
full penetration, blast-like and frag-like energies, tiny FrArea). The fixture
target is a non-player squishy (`IsPlayer() -> false`) so ACE's player-only
`BodyArmor` is 0, matching the port's `bodyArmorMm = 0` mapping. It compares the
`TakeDamage` amount and the dummy `BoneArmor + FleshThickness` target armor used
for power loss. The build also checks the player box area helper (32x32x72 =
36,326.4 cm2, 32x32x36 = 21,465.6 cm2).

## Live evidence

`tools/dev/probe-run packages/ace --probe AcePlayerHeProbe --until
'AcePlayerHeProbe\] (PASS|FAIL)' --grep 'AcePlayerHeProbe|AceCombatEffects.*player|player .*health' --log docs/reports/logs/ace_player_he_probe.log`
returned **RESULT OK (exit 0)** on 2026-12-18 12:16. Transcript:
`docs/reports/logs/ace_player_he_probe.log` (80 console lines).

Probe charges are real `AceExplosive` components command-detonated through the
queued `AceCombatEffects.DetonateHe` loop, owned by the local host player via
`Ownable.Set`, so attacker resolution and self-damage blame are exercised too:

1. **Far blast ignored:** filler 0.001 kg / frag 0.1 kg charge 100 in away
   (frag radius 64.5 in): `playersDamaged=0`, health 100 -> 100.
2. **Frag-only non-lethal:** same charge at chest height 50 in horizontally
   (`distToOrigin=61.61 in`, outside the 32.2 in blast radius, inside the
   64.5 in fragment radius):
   - `HE HE on player 'Arthur': rawDamage=0 below 1.0 threshold, skipped (health=100).`
   - `HE Frag on player 'Arthur': rawDamage=59.2 attacker='Arthur' weapon='ProbeRun_PlayerHeExplosive' health=100->40.8 armour=0->0 accepted=True killed=False.`
   - `playersDamaged=1 attacker='Arthur'`.
   This matches the offline prediction for the same geometry (blast 0,
   fragments ~59.18 on a lone 90 kg, 100 hp player).
3. **Lethal blast:** filler 0.5 kg / frag 0.25 kg charge 20 in horizontally at
   chest height (`distToOrigin=41.18 in`):
   - `HE HE on player 'Arthur': rawDamage=4521.5 attacker='Arthur' weapon='ProbeRun_PlayerHeExplosive' health=100->0 armour=0->0 accepted=True killed=True.`
   - No `Frag` line follows: the player is already dead/invalid, so the
     fragment call is skipped (as upstream's second `TakeDamage` on a removed
     entity). `playersDamaged=1`.
4. Cleanup removed the probe and its charge objects; no scene save.
5. In the same play session, the scene's startup self-tests also passed:
   `[ACECombatProbe] PASS (gun setup, AP penetration, double penetration,
   ricochet, HE detonation, kill, cleanup)` and `AceContraptionSelfTest: PASS`.
   The HE shell test there logs `damaged=1 playersDamaged=0` because no player is
   inside that lane's radius.

The `AceExplosiveProbe` regression (disarmed mine safe, mine proximity, grenade
timer falloff, arm + immediate disarm, command charge, plate damage) was rerun
after the call-signature change and passed: `[AceExplosiveProbe] PASS (mine
proximity, grenade timer falloff, disarm prevention, command charge, cleanup)`
at 12:20:21, `RESULT OK (exit 0)`; its transcript is
`docs/reports/logs/ace_explosive_probe.log` (75 console lines). Every detonation
in that lane logged `playersDamaged=0` because the player spawn is far from
z=4000, and its `HE shell` line from the startup self-test logged
`attacker='Arthur'`, confirming gun HE blame resolution.

## Known limits

- **Spall fragments still do not hurt players.** Only HE blast and HE fragments
  are mapped; `SpawnSpall` traces on a player still break out without damage.
- **Single-client evidence only.** The probe runs host + local player. PvP-off
  blocking of another player's HE and two-client health sync were not measured;
  attribution uses the same `DamageBlame` path as the already-probed direct
  player hits.
- **No view punch.** GMod ACE also calls `Tar:ViewPunch` at the end of `ACE_HE`;
  that presentation step is not ported. Torso-only: HE always applies to the
  torso (`Bone = 0`), matching upstream; limb/head region caps only matter for
  direct bullet hits.
- **Tiny damage is skipped.** Raw damage below 1.0 does not call `OnDamage`
  (same threshold as direct hits); a target at the very edge of a tiny charge can
  therefore take no damage instead of a fraction of 1 hp.
- **HE is lethal in the open.** For an exposed lone player, ACE's area-share
  math assigns all fragments to the player and blast scales with the player's
  large target area, so a normal charge kills at close range and fragments can
  kill out to `2 * HE radius` when no props share the area. This is upstream
  behavior, not a tuning choice.
- **Dummy loss RNG:** the accepted-blast path consumes RHA resolver draws for
  `BlastRes.Loss` like upstream; the unused dummy loss for the fragment call is
  not computed (upstream computes it, consuming two more draws). This does not
  affect damage, only the shared RNG stream order after a surviving player hit.
- **Player area approximation:** S&box has no GMod physics OBB, so the controller
  capsule width/current height substituted for the box. Ducking halves the
  target's height and area; other posture/scale changes are not reflected.
