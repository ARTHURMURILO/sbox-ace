# HE explosion size, ammo detonation and gun audio (2026-12-19)

Owner: Lead. Status: code fixes on `stable`, live cook-off probe green, audio and UI
changes compile-verified (audible result and the filler slider need a playtest).

User report:
- A 406mm HE explosion is not much bigger than a 30mm HE one.
- HE does not trigger ammo explosions nicely, and the AOE may not damage ACE things.
- Gunfire beside the gun sounds quiet and muffled, and gets louder when stepping back.

## 1. Filler volume was carried across weapons (fixed)

`AceArmorySheet.ChangeCrateWeapon` switched the weapon but kept the previous filler
slider value. Upstream ACE only ever clamps the value down (`PlayerData.Data5` in
`round*.lua`), so a filler picked for a 30mm shell stayed 30mm-sized inside a 406mm shell:
same filler mass, same HE radius, same explosion. That is the "406mm is not different"
report.

The port now keeps the filler *fraction* across a weapon change: it records the old
weapon's maximum filler, switches, clamps the lengths, then rescales to the same fraction
of the new maximum (`MaxFillerVolumeFor` / `RescaleFiller`). A fully filled 30mm becomes a
fully filled 406mm.

The UI path is not probe-verified: the filler slider cannot be moved through the editor
augmenter (a synthetic click has no mouse position), so this fix is code-reviewed only
until a playtest drags the slider.

Radius math itself was already faithful: `radius = fillerMass^0.33 * 8 * 39.37 in`
(`AceDamageMath.CalculateHERadiusSourceUnits`), so a ~1200x filler mass difference gives a
~10x radius once the filler is right.

Note: selecting a filler round still starts the slider at 0 (upstream behaviour), so a
player must raise the filler before HE has any payload.

## 2. Explosion visuals do not scale with the particles (limitation)

`AceVisuals.SpawnExplosion` applies its scale to the cloned prefab root (and the added
PointLight radius). S&box sizes particles from `ParticleEffect.Scale` and
`ParticleSpriteRenderer.Scale`, which are `ParticleFloat` curves with no script-settable
operators, and there is no transform-scale mode for particle size. The root scale therefore
moves emitters and lights but the smoke/fire particles stay the size authored in
`explosion_med.prefab`.

The scale formula also compresses the range (`pow(filler*12, 0.16)` clamped 0.75..2.2,
times 1.8), so the visual difference between calibers is smaller than the damage
difference. This is documented rather than fixed; a future option is spawning several
explosion prefabs for large calibers.

> **Superseded (2026-12-22):** `AceCombatEffects.DetonateHe` now spawns the
> procedural, HE-radius/material-scaled `AceExplosionFx` blast instead of the prefab
> clone ([explosion-fx.md](explosion-fx.md)). The prefab clone remains only as a
> last-resort fallback if the particle stack fails to build.

## 3. Destroyed armor shielded internal components (fixed)

`CollectHeTargets` skipped every internal component whose GameObject had an `AceArmor`,
even after that armor was destroyed, so a crate that lost its armor became immune to HE.
It now skips only while the armor is alive (the armor branch already forwards blast and
fragment damage to the internal component).

Live check: `AceCrateCookoffProbe` PASS (AP and HE cook-off pops, finale, crate removal,
Refill crate removal), explosion FX `fx=True`.

## 4. Unarmored ACE entities are still not HE targets (known gap)

Guns, racks and missiles have no `AceArmor` and no `AceInternalComponent`, and the HE
prop pass skips `AceEntity` objects, so HE cannot damage them at all. GMod ACE gives every
solid entity health. Giving guns/racks a health model is an experimental-branch feature,
not a stable fix.

## 5. Gunfire audio: intended volume was used as fade-in time (fixed)

`AceAudio.PlayResolved` called `Sound.Play( path, position, volume )`. The third argument
of that overload is a **fade-in time**, not a volume, so a close shot (volume clamped to
1.0) started silent and ramped in over a full second: quiet and muffled beside the gun,
and progressively louder further away as the fade time shrank with the ACE distance
curve. The code now calls `Sound.Play( path, position )` and sets `handle.Volume` on the
returned handle. `AceArmor.PlayShatterSound` had the same mistake and is fixed too.

Asset layering was checked and is correct (close/medium/far events are identical apart
from their sound lists, and the close sources are the loudest). Audible confirmation is
still a playtest item.

## Files

- `packages/ace/Assets/ace/compat/AceWireCommon.csx` (shared actions)
- `packages/ace/Assets/ace/combat/AceGunSignals.csx` (Pips surface)
- `packages/ace/Assets/ace/audio/AceAudio.csx`, `ace/combat/AceArmor.csx` (audio)
- `packages/ace/Assets/ace/combat/AceCombatEffects.csx` (HE internals)
- `packages/ace/Assets/ace/ui/AceArmorySheet.csx` (filler rescale)
- `packages/ace/Assets/ace/core/visuals/AceVisuals.csx` (explosion scale note)
