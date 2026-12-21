# Changelog

## Unreleased (stable, 2026-12-20) — base `b87c199`

### Missiles, racks, guidance and fuses

- All 27 missile specs and 56 rack models load and launch; Y-long rack/missile
  models yaw-corrected so launchers and missiles no longer render sideways
  (56/56 racks, 27/27 missiles verified in play/probes).
- Guidance ported/extended: live Infrared/TopAttackIR (including hot gun barrels
  as lockable heat sources), SACLOS/Command/Wire/GPS command steering, Radar and
  Semiactive seekers, Beam_Riding, Antimissile. All data fuse names work:
  Contact, Timed, Radio, Optical, Overshoot, Altitude, Plunging.
- ACE Menu **Rack picker**: missile detail page lists every whitelisted rack;
  the chosen rack spawns with its own model/capacity/mass, invalid racks refused.
- Salvo sequencing for multi-tube pods; `AceFlare` decoy with wire Deploy Flare;
  motor/smoke trails and exhaust light; target-position wire input on racks.
- Warhead fixes: HEAT slug uses SlugMV, APHE keeps kinetic + blast, plunging jet
  aims down, missile penetrations spawn spall like gun rounds.
- Crate Config auto-grows too-small crates to fit a round and prefills filler for
  filler rounds; racks keep adopted guidance/fuse after unlinking the crate.

### Guns: physical rounds everywhere, autocannon cycle

- Every ACE Menu gun fires physical trace shells at all RPMs — the 64-shell
  analytic fallback is gone. High-RPM budgets (16ms steps, 50k in / 320 steps),
  rotary 30k / 120; absolute next-fire timing + ROFLimit wire input; FuseTime
  self-detonation for physical shells; linked guns migrate to physical on link.
- Autocannon animation fast cycle (GMod parity): shoot scrubbed over CloseTime,
  then load over the rest of the real fire interval. Calibre labels snapped
  (`30 mm · Autocannon` instead of upstream-typo `30.1mm`).
- Shell visuals driven every tick at interpolated sim positions; shell objects
  are positioned at the muzzle before their trails are born (no more ribbons
  from world origin across the scene).

### Impact FX

- Speed-scaled trail lifetimes with a 0.03s floor; fragment streaks ~110in.
- Shrapnel/spark fragment visuals now trace-stop at surfaces instead of flying
  through walls (damage traces unchanged and authoritative).
- Hole/mark caps raised: 1024 marks (oldest-first recycle), 256 concurrent real
  decals with oldest-decal eviction for bullet holes; bullet holes no longer
  coalesced away. 90s mark lifetime and the 24-holes-per-penetration cap unchanged.
- Impact sparks scale size/brightness with camera distance so hits read at range.
- Mark/fragment primitives hidden until their third update (no one-frame
  unscaled-prims star blob at impacts); hot-rim tint deepened and shrunk.

### Misc

- Wirebox + Wiremod Port: ROFLimit/FuseTime gun inputs, rack Target Position /
  Deploy Flare inputs. Wiremod Port bootstrap now skips cleanly when the addon
  is absent instead of warning.
- Zero owner immunity: the shooter is no longer trace-ignored by any gun;
  standing downrange in front of a firing gun (including your own) is lethal.
  HE blast self-damage already worked that way.

### Known limits

- Launched missiles are host-authoritative physical entities; remote clients do
  not see missile bodies/trails yet (no replication).
- Radar/semiactive guidance are simplified (signature tags, no RCS/clutter/notch);
  Radio/Optical fuses approximate ACE. Target position is a fixed wire point
  (no tracked-entity lock UI). Rocket motor sounds not converted.
- Wiremod Port companions updated but untested live (addon removed from library).
