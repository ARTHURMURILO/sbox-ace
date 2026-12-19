# Penetration investigation (2026-12-19)

Question from the user: penetration feels weird on `stable` after the physical
shell work. Investigated with the overpenetration probe plus instrumented logs.

## What was measured

- Overpenetration scenario (AP through a crate, then two plates) runs end to end
  through both the analytic and the physical shell paths: 3 impacts, both plates
  damaged, probe PASS.
- Per-impact speed decreases normally along the path: 18099.9 -> 17688.6 ->
  16429.1 in/s for the crate and the two plates. Energy bookkeeping is not reset.

## Why the damage numbers look wrong

The huge and sometimes identical damage values come from ACE's **breach**
branch, not from a broken continuation. Upstream `rha.lua`:

```
breachProb = clamp((caliber / armor / effectiveness - 1.3) / 5.7, 0, 1)
if breachProb > random() and maxPenetration > armor then
    Damage = FrArea * resiliance * damageMult * ductilitymult
```

Breach damage depends only on the projectile frontal area and material, never
on the remaining energy, so a later thin plate can take exactly the same damage
as the first one. The port's `AceArmorResolver` uses the same formula, so this
is faithful behaviour, not a regression.

Outcomes are also random: the breach and penetration rolls draw from the combat
RNG, which is why the same shot shows 81.6 damage on one run and 3.7 on another.

## Physical shells consequence

The physical path resolves at contact time, so the RNG draw order can differ
from the analytic arrival path. A/B damage is therefore not guaranteed to be
identical even when the geometry is; both are valid draws of the same model.

## Probe coverage added

`AcePhysicalShellProbe` now also covers:
- an HE warhead through the shell path (plate 1023.4 -> 907.9),
- a gun destroyed mid-flight (shell cleans itself up, active shells 0).

Both PASS.

## Conclusion

No penetration defect found. The perceived weirdness is ACE's breach mechanic
plus random rolls. A deterministic A/B would need scripted rolls in the probe.
