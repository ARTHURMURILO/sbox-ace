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

## 203mm howitzer vs 25mm containers (2026-12-19 evening)

User report: 203mm AP "Max pen" rounds (467 m/s, 328.4 mm pen, prop 53.6 cm /
proj 104.4 cm) fired at two 25 mm RHA containers from a roof-mounted howitzer did
nothing: no overpenetration, no spall. Two new probes isolated it.

`AceHowitzerOverpenProbe` (explicit origin, physical shells): the round penetrates
both 25 mm plates and both 25 mm container-sized targets with continued=True and
101-spall bursts (damage 272.019 per plate, overkill ~256-302 mm). The armor
resolver and continuation are correct.

`AceHowitzerMuzzleProbe` (real 203mm howitzer visual on a roof slab):
AceGun.TryFire resolves the shot origin from the model "muzzle" attachment.
For the rest-rebased howitzer FBX, SkinnedModelRenderer.GetAttachment("muzzle",
true) permanently returns the unposed bind-pose bone position: fwd=0in,
right=+195.6in, up=-2.1in relative to the root (sampled 16 times over 3.2 s, never
settles). Shots therefore started 196 in sideways and below the roofline:
outcome='blocked', 0 impacts. Wire fire used root + MuzzleOffset and worked,
but from inside the barrel at root height.

Fix: AceGun.TryGetMuzzleAttachmentWorldPosition now validates the candidate
(IsUsableMuzzleAttachment: finite, at least 5 in ahead of the root, near the
barrel axis) and rejects unposed reports; new AceGun.ResolveMuzzleWorldPosition
is the single origin used by TryFire, AceWireActions.FireGun (wire/Pips), and
AceGunFx.ResolveMuzzle (flash). Howitzer shots fall back to root + MuzzleOffset
until the model attachment reports a posed position.

Re-run after the fix: both paths hit past the roof edge (damage 272.019,
penetrated), muzzleFromAttachment=False logged for the howitzer.

Logs: docs/reports/logs/ace_howitzer_overpen_probe.log,
ace_howitzer_muzzle_probe_prefix.log (pre-fix FAILED),
ace_howitzer_muzzle_probe.log (PASS), ace_howitzer_attach_probe.log.

## Damageable props bypass armor (203mm vs containers, second report)

Follow-up from the user's live session (release editor log, 22:20-22:23): every
203mm AP shot at the 25mm containers logged

    hit damageable 'prop' rawDamage=12047.8 health=0->0 attacker='Arthur' killed=True
    physical shell impact ... outcome=kill impacts=0

Root cause: ResolveFlight checks engine damageables (IDamageable) BEFORE armor.
Stock destructible props (shipping containers) implement IDamageable, so hits on
container parts named "prop" took the squishy NPC path and never reached the
armor resolver: no penetration, no spall, no continuation, impacts=0. The user's
build was current (the new `muzzleFromAttachment=False` wire log line proves the
muzzle fix was in). His deliberately slow round (231.9 m/s, ~13cm propellant to
watch it fly) still penetrates 25mm many times over, so velocity was not the issue.

Fix: the damageable branch now only runs when the hit hierarchy has no AceArmor.
Explicit armor wins; plain damageables (NPCs, unarmored destructibles) keep the
squishy path, and passive activation still runs after it for plain rigidbody props.

Regression probe `AceDamageableArmorProbe` (real combat NPCs): lane A npc with
25mm RHA now resolves through armor (damage 272.019, spall 101, penetrated,
armor destroyed, npc health untouched at 100); lane B plain npc still takes the
damageable kill. PASS. `AceNpcProbe` re-run PASS (no regression).

Logs: docs/reports/logs/ace_damageable_armor_probe.log,
docs/reports/logs/ace_npc_probe_postfix.log.

## Passive armor first + spall vs players (same session)

Follow-ups from the user after the damageable fix landed:

1. **Unarmored props ate rounds and hovered as "NO ARMOR / Tool preview".**
   ACE parity check (sv_acfbase.lua ACE_Check/ACE_Activate): armor is derived
   lazily on first damage/look from surface area + physics mass, for every
   non-squishy prop. The port already passive-activated on first hit, but the
   direct-hit order ran the damageable branch first, so destructible props
   without explicit armor never activated. ResolveFlight now matches ACE_Check:
   player -> passive activation (non-NPC hierarchies) -> armor resolution ->
   damageable only when no armor resolved. Plain props therefore always take
   weight-derived RHA (even if only a few mm), with spall and continuation.
   The armor hover card drops the tool preview: plain rigidbodies now show the
   derived passive values (RHA, thickness mm, health) that a hit would use
   (AceArmorActions.TryDerivePassiveArmor, same CalcArmor/CalcHealth formulas).
   Probe lane C (warehouse container, never tooled): passiveArmor=7.086mm,
   penetrated with spall=101. AceDamageableArmorProbe PASS (3 lanes);
   AceNpcProbe PASS.

2. **Spall dealt no damage to players.** SpawnSpall explicitly excluded Player
   hierarchies and passive activation refused them too, so fragments vanished
   on players; fragment traces also inherited the shooter ignore. Fixes:
   fragments hitting a Player now apply squishy damage through Player.OnDamage
   (attacker + weapon credited), and BuildSpallIgnores drops the shooter from
   fragment ignores when he stands on the far side of the plate (ACE has no
   spall shooter immunity). AceSpallPlayerProbe PASS: shot 1 through a 25mm
   plate, spall traces hits=2, player health 100->0.

Note: spall fragments are analytic traces (SpawnSpall), not physical shell
entities; the visible shards are cosmetic. Projectile deceleration through
props already existed (post-penetration remaining kinetic energy recomputes
speed per impact; see the speed sequence in the first section of this report).

Logs: docs/reports/logs/ace_damageable_armor_probe.log,
docs/reports/logs/ace_spall_player_probe.log,
docs/reports/logs/ace_npc_probe_postfix.log.

## Magnesium penetration-spall visual (user request)

Penetration spall was damage-correct but visually dead (24 dim sub-inch flecks,
brightHot off). Penetration spall now uses an opt-in magnesium burst treatment
(AceShrapnel magnesiumBurst, passed only from SpawnSpall): HDR white-gold
fragments that cool through orange to dull red while shrinking, wider/longer
trails (roughly a 6 m streak at visual speeds, fading with age), more/faster
shards (8-32, floor speed 1600 in/s), and one brief capped origin flash light
per burst (max 4 live). Normal spall, HE shards and impact sparks keep their
previous look; the treatment is gated by the explicit magnesium flag, not by
brightHot. AceSpallVisualProbe PASS with screenshot
(docs/reports/screenshots/spall_visual_probe.png).

## Impact mark flicker + entry hole size (high-RPM report)

Two visual defects in AceImpactFx/AceShrapnel, both confirmed in code:

1. **One-frame flicker at high RPM.** Mark roots, discs and shrapnel fragments
   were created enabled at the world origin and posed/scaled synchronously
   afterwards; new enabled objects can render that first-frame state before
   transform propagation settles, and the hot rim disc also popped between its
   creation scale and the hot-rim component's first-update scale. Marks and
   fragments now spawn disabled, are fully posed/scaled, and enable once at the
   end of the build; the hot rim disc starts at its first-update scale.
   (Decal bounds read while disabled returned stale sizes, so the decal visual
   diameter is now the nominal scale*natural again.)
2. **Entry hole far too small, fin-like slivers.** The procedural hole disc was
   a flat 32% of footprint (203mm AP read as ~2in), and kinetic metal marks drew
   bright "lip slivers" — long near-white rectangles across the hole that read
   as APFSDS fins. Fixes: kinetic footprint now scales with caliber
   (clamp(1.2 + c*0.55, 1.8, 24)in), the hole disc tracks projectile diameter
   (caliber*0.394in torn +15%, capped by footprint), penetrating/killing
   full-caliber kinetic hits on metal go procedural instead of the engine
   decal (whose clean hole is a small fixed fraction), and lip slivers are
   removed. Darts keep tight punctures with fin slivers. AceImpactFxProbe PASS.
   Log: docs/reports/logs/ace_impact_fx_probe_holefix.log.

## Missing marks on containers after the hole-size change

Follow-up regression from the entry-hole fix: penetrating kinetic hits on metal
went procedural (no engine decal), but BuildKinetic draws no base/hole discs of
its own — those came from the decal-failure fallback, which the procedural path
never called. Result: only the 0.14s hot rim drew, then nothing (flat props kept
the engine decal on non-penetrating hits, containers showed no hole at all).
Procedural kinetic marks now build the fallback base (base/edge/caliber hole
discs) too. AceContainerMarkProbe PASS: warehouse container Alum 25mm entry
mark carries 4 primitives at the hit point. (A final AceImpactFxProbe re-run
was aborted by the user as unnecessary; the container probe covers the changed
path directly.)

## "Fried egg" marks on containers replaced

User report: container hits showed a white/grey "fried egg" disc (single shot
too), while flat props showed a clean small hole. The egg is the stock engine
metal decal (white splat texture with a small dark center) scaled up: invisible
splat on grey tile, glaring on teal corrugated containers. Kinetic-on-metal
marks are now always procedural (no engine decal at any flags value): dark
base/edge discs plus a caliber-sized torn hole disc, hot rim, cracks on kill.
Mark discs/clods/slivers and the hot rim also switched from WorldScale to
LocalScale (mark root world scale is forced to 1), so scaled container parts
cannot mis-size them. AceContainerMarkProbe PASS (prims=4 at entry,
decals=0, direct procedural check prims=4); AceImpactFxProbe expectations
updated for procedural kinetic metal.

## Spall ricochet/decay, penetration sounds, HUD range/camera gate

User-approved spall upgrade (ACE_SpallTrace parity, sv_acfdamage.lua):
fragments now carry their penetration budget across segments with distance
bleed (exp(-travel/1500in)); on a non-penetrating armor hit they ricochet
(reflected off the normal, budget x0.45, max 3 bounces/fragment) instead of
vanishing; the initial cone is straighter (0.35 jitter scale, widening after
hits); magnesium visuals spawn along the ACTUAL first-segment directions
(cap 40) with one capped origin flash. Probe: AceSpallPlayerProbe PASS
(player 100->0 shot 1), self-test spall line shows ricochets=50 in plate
stacks; AceDamageableArmorProbe PASS.

Penetration sound (ACE_SPenetration): converted
acf_other/penetratingshots/penetrations/large/close/pen1-3.mp3 (aggregate
event sounds/acf_other/penetratingshots/penetrations/pen.sound via
convert_sounds.py). AceAudio.PlayPenetration mirrors ACE's caliber
pitch/volume fixes (entity pen*0.4-0.9 pitch by caliber; world pens use the
impact sounds louder); called from AceGun on continued/killing armor impacts
and successful world penetrations. Verified in probe logs (ok=True).

HUD aim card: range 6000in -> 400in (~10m, one shared trace), and the card
hides while a placed camera is being viewed (CameraViewSystem.ActiveCamera)
or photo mode is active (PhotoModeSystem.IsActive) for clean recording.
AceHudAimProbe READY + screenshot shows the card at 175in in normal play.

Spall bullet holes: SpawnSpall now leaves plain default bullet-hole decals
(AceImpactFx.SpawnBulletHole: engine decal prefab at natural size only, no
procedural layers) on armor/internal/plain-surface hits, capped at 24/burst
with the usual coalescing/cap registries. Player/NPC hits keep their existing
handling. AceContainerMarkProbe: 21 spall holes on the back plate.

Spall compartment behavior (user report: cone phased through a second
container, no interior ricochet): fragments ignored the whole penetrated prop
hierarchy, so hollow containers' exit/interior walls were never struck, and
the budget barely decayed per wall. Spall ignores now exclude only the actual
entry part (hitGo), each jumped layer costs an extra x0.55 budget on top of
penetration loss + distance bleed, initial jitter widened 0.35 -> 0.5 and
post-penetration jitter tightened 1.0 -> 0.6. Containers now get shredded
from inside and fragments die/ricochet within a compartment or two instead
of tunneling in a perfect cone. AceContainerMarkProbe + AceSpallPlayerProbe
PASS.
