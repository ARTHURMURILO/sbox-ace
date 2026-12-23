# Bomb filler measurement fix: weight-authoritative ceiling for BOMB class

Date: 2026-12-23. Branch: `stable`. Status: **fixed and probe-verified**; damage
suite unchanged (66,111 checks, 0 failures); release rebuilt.

## Report

A 1000 kg bomb could not be configured past ~256 kg of HE filler — the filler
slider "fought" drags past that point — and smaller bombs were worse (50 kg bomb
capped at ~3 kg). Crate fit at full power was impossible to reach.

## Root cause

Upstream ACE bomb definitions deliberately scale bomb *length* down to fit ammo
crates while keeping real *weight* ("Don't scale down the weight though!",
`missile_bomb.lua`). The HE converter derives the filler ceiling from cylinder
volume at the scaled dims (`caliber × projLength`), so geometry and weight
disagree: a 1000 kg bomb at 30 cm × 227 cm is a 160 L cylinder ≈ 256 kg of HE at
full fill, and a 50 kg bomb at 5 cm × 90 cm is 1.8 L ≈ 3 kg. The earlier
physical-length cap on missile projectile length (crate-fit fix `6144a38`) removed
the only workaround (lengthening the round toward `maxlength` to gain volume).

## Fix

For `GunClassId == "BOMB"` definitions with authoritative spec weight
(`AceDamageGunDefinition.WeightKg`, plumbed from `AceMissileSpec.WeightKg` in
`AceMissile.ToGunDefinition`):

- Filler ceiling = `max(cylinder/shell-capacity cap, 55% of spec weight)` converted
  to volume at `AceDamageConstants.HEDensity`. 55% is the typical GP-bomb fill
  fraction (FAB-1000 ≈549 kg of 1000 kg); it is a ceiling, sliders can go lower.
- Projectile mass = spec weight, so casing mass (weight − filler) stays meaningful
  for fragmentation instead of collapsing to ~0 when filler volume exceeds the
  scaled cylinder.

Non-BOMB missiles and all guns are unchanged (golden damage suite unaffected: no
BOMB conversion fixtures exist). Crate packing still uses physical dims, so a
full-power bomb fits exactly as before.

## Evidence (`AceBombFillerProbe`, `logs/ace_bomb_filler_probe.log` PASS)

| weapon | filler ceiling (was) | projectile mass (was) |
|---|---|---|
| 1000kgBOMB | **550 kg** (~256 kg) | **1000 kg** (299 kg) |
| 50kgBOMB | **27.5 kg** (~3 kg) | **50 kg** |
| Mk84Bomb | 846 kg (cylinder cap already higher; kept) | 900 kg |
| 227kgGBU (non-BOMB control) | 209 kg, still cylinder-bounded | 248 kg (unchanged) |

Offline damage suite: `TOTAL checks=66111 failures=0` (unchanged count).
UI effect: the HE filler slider maximum for bombs now follows the weight-based
ceiling (via the same `AceInfo.ConvertRound` path), and the prefill-to-max on
first selection fills to it.
