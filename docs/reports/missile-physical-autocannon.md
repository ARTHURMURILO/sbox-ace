# Missile port, all-physical guns and the autocannon animation cycle (2026-12-20)

Branch: `stable`. Scope: catch the `experimental` missile work up into `stable`, make
every gun (high RPM included) fire physical shells, and fix the autocannon animation
cycle plus the `30.1mm` calibre label.

## 1. Missile port (from `experimental`)

The 27 missile specs and 56 rack definitions were already in the generated data; the
runtime was the dead part. Ported and extended:

- **Target position**: `AceMissileRack.TargetPosInches` / `HasTargetPos` are copied to
  the missile at launch; both wire companions expose a `Target Position` vector input.
- **Command guidance**: `AceGuidance` supports `SACLOS`, `Command`, `Wire` and `GPS`
  (steer the flight velocity at the launcher target point with the existing turn-rate /
  AoA model).
- **Radar and semiactive guidance** (new, beyond the experimental slice): `Radar` uses a
  live radar seeker over radar-reflective signatures (`AceCombatTags.RadarTarget`,
  running engines, live armor, in-flight missiles; flares act as chaff). `Semiactive`
  steers at any `AceTrackingRadar.LockedTarget` and falls back to the radar seeker when
  no radar has a lock.
- **Beam riding** (new): `Beam_Riding` rides the launcher's forward line (a point 35 m
  past the missile), like ACE `k_beamrider.lua`.
- **Heat homing is alive in normal play**: `GuidanceUseLiveSeeker` now defaults to true
  for rack launches, so `Infrared` / `TopAttackIR` lock live heat signatures (engines,
  warm airframes, flares, in-flight missiles) without a probe-supplied scripted target.
  The live-seeker off-bore reference no longer uses the scripted zero point after the
  first lock (that made live IR locks flicker off/on on alternate seek cycles).
- **Hot guns are IR-visible** (from the user's note): a gun's `TemperatureC` is part of
  the live IR candidate heat, so a firing tank gun or launcher heats up and can be
  locked (it cools back toward ambient, and a cold gun stays below the heat threshold).
- **Antimissile** forces the live IR seeker on; launched missiles get a collider and the
  heat tag, so they are valid targets.
- **Fuses**: `Overshoot`, `Altitude` and `Plunging` are ported in `AceMissileFuse`
  (closest-approach arming, target-altitude crossing, look-down jet with ACE's x0.3
  slug-speed reduction). `Contact`, `Timed`, `Radio` and `Optical` remain. The optical
  beam ignores other missiles like ACE.
- **Flare decoy entity**: `AceFlare` (`ace_flare/init.lua`): decaying thermal/radar
  signature, Flare tag for the IR seeker, visible sphere + warm trail + point light.
  `AceMissileRack.DeployFlare` spawns it; both wire backends expose `Deploy Flare`.
- **Salvo sequencing**: `AceMissileRack.SalvoSize` / `SalvoIntervalSeconds`; the wire
  `Fire` path launches a salvo from multi-tube pods.
- **Motor effects + model**: the fired missile keeps its spec model; a warm exhaust
  core trail, a wider smoke trail and a short warm exhaust light follow the boost/motor
  burn phases and stop at burnout/detonation.
- **Warhead fixes** (found in the audit):
  - HEAT/THEAT slug speed now uses the round's `SlugMV` (as `AceGun` does), not the
    carrier's flight speed; plunging scales the slug speed by 0.3.
  - APHE/HP now apply the kinetic hit and then the filler blast instead of becoming a
    pure HE blast (APHE lost its kinetic penetration before).
  - Plunging airburst resolves the surface below for both the armoured target and the
    impact normal (the old normal pointed along the flight direction).
- **Rack picker in the ACE Menu** (from the user's request): the Missile detail pane now
  has a `Rack` dropdown listing the missile's preferred rack plus every whitelisted rack
  (`AceWeaponCatalog.RackIdsForMissile`), with capacity/weight and the rack description.
  The chosen rack is spawned with its own model, capacity and mass
  (`AceSpawner.SpawnMissileRackPropWithWire(..., rackId)`), and a rack outside the
  missile's whitelist is refused.
- **All rack/missile models load**: 56/56 rack models and 27/27 missile models now load
  (case-mismatched upstream paths fixed in `AceVisuals.AssetPathFixups`; 380mm RW61 maps
  to the packaged `rw61`).
- **Crate defaults**: a fresh 10x10x10in Crate Config could not hold any missile (or most
  rounds), so the crate spawned empty and a linked launcher could never load. The armory
  now grows the crate dimensions to fit one round when the current size gives capacity
  0, and prefills the maximum filler for filler rounds when the slider is still empty
  (HE was exploding for nothing and HEAT fired an empty charge).
- **Rack adopts crate guidance/fuse**: loading from a configured crate keeps the adopted
  guidance/fuse on the rack if the crate is unlinked afterwards.

### Model orientation ("launchers shoot sideways")

Most missile and rack models were converted by the old flat/static route and ended up
with their long axis on model **Y** (rendered sideways against entity +X), and many
missile models were Y-long too, so fired missiles flew sideways relative to their own
body. Source geometry and the Source idle pose confirm the rendered nose is the raw -Y
end for all of them (SPG-9 included: its narrow muzzle is raw -Y; the flared venturi is
raw +Y even though the Source `muzzle` attachment is at +Y 40).

`AceVisuals.ResolveModelYawDegrees` now yaws Y-dominant missile/rack models by +90 onto
entity +X (exempt: the genuinely wide `4xRK` and `4x Strela-1` quad racks; guns and
crates never get yawed). The model renders on a child; the collider stays on the root
with swapped extents so placement and player separation still treat +Z as up.

## 2. Every gun is physical (high RPM included)

- Removed the per-gun 64-shell cap fallback to the analytic prediction path. A shot is
  physical or, only when shell creation/`NetworkSpawn` genuinely fails, falls back.
- High-RPM guns keep proper budgets: 16 ms (ACE tick parity) flight steps, 50,000in
  range / 320 steps (~5.1 s) for autocannons/HMGs, 30,000in / 120 steps (~1.9 s) for
  rotary cannons; low-rate guns keep 8 ms steps and full reach. Physical shell lifetime
  matches the gun's own flight budget (it used to linger 30 s, which piled up miss bursts
  and filled the old cap).
- High-RPM shells keep the physical shell presentation: the streak-only `lightShell`
  downgrade is gone from gun fire. The shared live-visual cap is 128 full shells, and
  physical shells past that cap downgrade to a light streak instead of becoming
  invisible (previously every shell past 48 was dropped permanently).
- Auto-fire cadence uses an absolute next-fire time (`_nextFireAt`) plus `ROFLimit`, so
  high-RPM shots are not frame-quantized, and `SetRoundType` is skipped when unchanged.
  `GunId`, `RoundType`, `FireIntervalSeconds`, `ReloadSeconds` and `RofLimitRpm` are
  synced so client animation/visual decisions match the host.
- A linked gun (including one placed before this change or through another spawn path)
  gets the full physical feel on link; `FuseTime` (wire) also self-detonates physical
  shells at the fuse time (`AcePhysicalShell.FuseSeconds`, synced for the client stop).
- Missiles already fly as host-authoritative physical trace entities (`AceMissile` steps
  the pure flight model and traces each 1/60 s segment); the warhead resolutions above
  now use the same armour resolver and HE blast path as gun shells. They remain
  host-authoritative; client replication of the missile body is still open (see limits).

## 3. Autocannon animation cycle and the calibre dropdown

- `AceGunFx` now implements the GMod `cl_init.lua` Animate/Think cycle for automatic
  guns whose shot interval is shorter than the natural shoot take: the shoot take is
  scrubbed 0→1 over `CloseTime = max(interval - 0.75, interval*0.75)`, then the closing
  `load` take is scrubbed over the rest of the interval, freezing on its final frame.
  The old code restarted the natural-speed shoot take on every shot, so a 30mmAC burst
  only ever played ~23% of the recoil while the barrel jittered near frame 0, then
  played the whole recoil/load late after the burst ended. Compact autocannons (no load
  take) scrub shoot to its end. Slow guns, howitzers/tankguns and the rotary cannon spin
  loop keep their existing paths.
- Calibre labels: the `30.1mm` entry came from upstream ACE data where `30mmAC` (and the
  short 30mm HMG, 20mm GL) use `caliber = 3.01` cm. `AceWeaponCatalog` now snaps labels
  within 0.01mm of a whole millimetre and disambiguates duplicates by short weapon name,
  so the Autocannon list reads `30 mm · Autocannon` / `30 mm · Heavy Autocannon`
  instead of `30.1mm`; derived ballistics keep the upstream data value.

## 4. Evidence (this branch, 2026-12-20)

All probes were run from `packages/ace` against a fresh/warm editor; transcripts are in
`docs/reports/logs/`.

| Probe | Result | Log |
|---|---|---|
| `AceMissileQaProbe` | PASS: 56/56 rack models load, 27/27 missile models load, all 27 specs launched along rack forward with model, trail, collider + heat tag; rack-picker spawn uses picked `4xRK` (capacity 4) and refuses SPG-9 on `4xRK`; SPG-9 HEAT slug (SlugMV 1023.8 m/s) + spall damages a 50 mm RHA plate | `ace_missile_qa_probe.log` |
| `AceGuidanceProbe` | PASS: scripted IR intercept, SACLOS command intercept, Overshoot airburst near target, Plunging downward jet, Altitude airburst at target altitude, Antimissile lock on a target missile; dumb twin misses | `ace_guidance_probe.log` |
| `AceMissileProbe` | PASS: SPG-9 HE dumb-fire impact detonation, rack empty + Refill refusals, 3-missile salvo sequence, flare deploy/tag/expiry | `ace_missile_probe.log` |
| `AceMissileLookProbe` | PASS: orientation showcase (SPG-9, 1xRK, 9M113, 2xRK, HVAR, AIM-9, 5V55, 9M311, 30mmAC aligned; 4xRK intentionally wide) and SPG-9 launch direction matches rack forward; screenshot `docs/reports/screenshots/missile_orientation_after.png` | `/tmp/missile_look_after2.log` |
| `AceGunAnimationProbe` | PASS: 30mmAC shoot scrubbed to 0.92 then load to 1 inside a 0.123 s interval; 20mmHAC shoot scrubbed to 1 with no load take | `ace_gun_animation_probe.log` |
| `AceHighRpmPhysicalProbe` | PASS: 20mmHAC (22.2 rps) 80-shot burst creates 80 simultaneous physical shells (old cap 64), full shell mesh visual (`round_100mm_shot.vmdl`), impact resolves past the old cap, all shells expire at the 5.1 s budget | `ace_highrpm_physical_probe.log` |
| `AcePhysicalShellProbe` | PASS: physical shell ordering, HE, destroyed gun, drift, multi-plate, MaxImpacts, duplicated gun | `ace_physical_shell_probe.log` |
| `AceProjectileTravelProbe` | PASS: tracer loadout/crate adoption, traceless + tracer visible flight and delayed hits, visual cleanup (sets `PhysicalShells=false` to keep analytic-path coverage) | `ace_projectile_travel_probe.log` |
| `AceVisualsProbe` | PASS: models, audio, FX, heat, timed reload, fallbacks (autocannon fast cycle + manual reload) | `ace_visuals_probe.log` |
| `AceModelBallisticsProbe` | PASS: howitzer close sequencing, tool flight drop, low-velocity drop, arcing shot | `ace_model_ballistics_probe.log` |
| `AceLinkingProbe` | PASS: data compatibility, gun link/reload/fire/unlink, rack spawn/capacity/link/refusals, loadout adoption (clamped to weapon max), IR/antimissile + Overshoot launch, SRAAM capacity-2 double launch, legacy rack | `ace_linking_probe.log` |

Offline suites: damage/armor/ballistics `TOTAL checks=66111 failures=0` (includes new
`missile_fuse` 29 and `missile_fuse_modes` 18); gun data golden 5,168 checks / 0 failures;
points golden 200 / 0 failures; Lua fixture verification PASS; asset pipeline self-test OK.

Rack picker verified live in the ACE Menu: the HVAR Rocket detail page shows the `Rack`
dropdown with all six allowed racks; selecting `Quad Universal Rack · 4 missiles · 125 kg`
logs `AceArmory: missile 'HVAR ASR' rack = '4xRK'` and updates Capacity to 4 missiles /
Rack mass to 125 kg. Screenshots: `docs/reports/screenshots/ace_missile_rack_picker.png`
and `ace_missile_rack_selected.png`. Calibre labels were checked through
`AceWeaponCatalog.CaliberOptionLabels` (the same option list Crate Config builds):
Autocannon now reads `20 mm · Autocannon`, `20 mm · Heavy Autocannon`, `25 mm`,
`30 mm · Autocannon`, `30 mm · Heavy Autocannon`, `40 mm · Autocannon`, `40 mm · Heavy
Autocannon`, `50 mm`; the 30.1mm entry is gone.

## 5. Known limits / follow-ups

- **Missile replication**: a fired missile is a host-authoritative physical trace entity
  (its flight model, collider, guidance, fuse and warhead are stepped on the host and it
  is not spawned as a networked object). Gun shells are networked (`AcePhysicalShell` +
  synced gun fields) and the host/client visuals stay in step; missile bodies and their
  motor trails are host-only, so a remote client does not see a launched missile or its
  explosion FX. This is the main remaining item for "missiles physical" in multiplayer.
- Radar and semiactive guidance are approximations (signature tags + flares/chaff + LOS
  trace, no RCS/clutter/notch/Doppler); Radio and Optical fuses approximate ACE
  (nearest armour ahead / beam along velocity) rather than full sensor models.
- Target position is a fixed point from the wire `Target Position` input (no tracked
  entity UI or radar lock UI yet).
- Wiremod Port companions were updated in the same pass (new gun inputs, rack inputs),
  but Wiremod Port was removed from the current library, so only Wirebox paths can be
  live-tested here. `WmAcePartsSystem` now checks for `WmWirePart` before calling
  `Register()`, so a library without Wiremod Port starts without the misleading
  "registering parts failed" warning; when the addon is reinstalled the parts register
  normally.
- `AceMissile` objects are kept (visuals/colliders disabled) after detonation instead of
  being destroyed, matching the probe's detonation bookkeeping; a future cleanup pass can
  destroy them after FX.
- Upstream gun/round data still carries `caliber = 3.01` cm for 30mmAC / 30mmHMGShort /
  20mmGL; only the display label was normalised, so the derived ballistics stay golden.
- Rocket motor/trail sound conversion and per-missile mountpoints/dual-link rack wiring
  remain open.

## 6. Playtest follow-up: tracer ribbons, shell blobs, tunnelling shrapnel, hole cap (2026-12-20, later)

Reported from live play on `stable` (branch confirmed `stable` @ `975bcb2`; user editor on
rebuilt `release/ace`): shots landed correctly but high-RPM fire looked wrong.

- **Giant arcing tracer ribbons**: `TrailRenderer` lifetimes were fixed (0.09 s shells,
  0.25-0.35 s fragments), so streak length was `speed x lifetime` - thousands of inches at
  APFSDS speeds, arcing under gravity. Trail lifetimes are now speed-scaled in
  `AceProjectileVisual` (driven and analytic), `AceShotReplay` and `AceShrapnelFragment`
  (~320 in shell streaks, ~110 in fragment streaks, capped at the old maxima for slow rounds).
- **1-frame shell blobs**: at 52,047 in/s a driven shell jumps ~830 in per tick (more per
  step-group), so the full shell mesh strobed as a chunk along the path. The mesh child is
  now hidden whenever a single update jumps >300 in (trails/glow/light stay); slow rounds
  (mortars, howitzers) keep their visible mesh. This reinstates the old streak-only look
  only where the mesh strobes; the shell entity, flight and impact stay fully physical.
- **Shrapnel visuals tunnelling through walls**: the damage-side spall traces in
  `AceCombatEffects.SpawnSpall` always stopped and made holes, but the glowing fragment
  visuals (`AceShrapnelFragment`) explicitly had no traces and flew through geometry for
  their whole lifetime. Fragments now raycast each step (prev->next, ignores threaded from
  the callers: penetrated armor/gun for spall, hit object for impact sparks, weapon/source
  for HE bursts) and die at the first surface. They still deal no damage; the authoritative
  traces are unchanged.
- **Hole/mark limits and recycling**: marks already recycled oldest-first, but bullet
  holes were separately gated by a 96-concurrent-real-decals budget with NO eviction (new
  holes were destroyed/skipped) and were coalesced away within 6 in / 0.3 s, so recycling
  never visibly engaged under full-auto spall. Now: mark cap 256 -> 1024, real-decal budget
  96 -> 256, bullet holes evict the oldest decal-carrying marks when the budget is full
  (`AceImpactMarkRegistry.RecycleOldestDecalMarks`, throttled 0.1 s) and skip coalescing
  (the 24-holes-per-penetration cap still bounds burst cost). Mark lifetime stays 90 s.
  Note the per-penetration hole cap (`holesSpawned < 24` in `SpawnSpall`) is unchanged.

Evidence: `AceImpactFxProbe` PASS (cap=1024; decal-budget section now lowers the budget
temporarily and uses dart marks, which are the marks that actually carry decals; the prop
decal-follow check now uses a dart because kinetic-on-metal/prop is procedural by design
since `1417108` - that check had been failing on HEAD since that commit), `AceBallisticsFxProbe`
PASS (continuation replay, spall/HE shrapnel with trace-stopped fragments), `AceHighRpmPhysicalProbe`
PASS (80-shell burst, impact past the old cap). Logs: `ace_impact_fx_probe.log`,
`ace_ballistics_fx_probe.log`, `ace_highrpm_physical_probe.log`.

## 7. Playtest follow-up 2: speed-scaled trails died between frames; streak meshes + hot-rim tone-down (2026-12-20, later)

The section-6 trail scaling floored lifetimes at 0.01-0.015 s, below a frame: at gun
speeds the trail points expired before the next render, so tracers and penetration
sparks vanished entirely in play (first fix was a dud). Corrected approach:

- **Streak meshes for fast shells**: when a driven/analytic/replay shell moves more
  than ~300 in in one update (or on its spawn frame), it now shows a fixed-length
  150 in elongated streak mesh (caliber-scaled width, warm tracer tint or plain
  metal) instead of the shell mesh + TrailRenderers. Constant world length at any
  speed/frame rate; no ribbons, no strobing mesh. Slower shells keep mesh + trails.
- **Trails that remain** (slow/medium shells, fragments): lifetimes floor at 0.03 s
  (about two frames) instead of 0.01 s, still length-scaled above that; fragment
  streaks target ~110 in as before. Glow-trail width halved (the 8 in-wide ribbon
  was most of the sky clutter).
- **The "blob" identified**: the impact hot-rim disc (pale cream
  `RimHot() = (1, 0.86, 0.58)`), a ~1.5 in flattened sphere at 30 mm - correct size
  (verified by enumerating mark children in a repro: discs are 0.6-2.8 in), but
  blown-out tint + smooth sphere shading reads as a ball at point-blank camera
  distance. Rim tints deepened to orange-red, kinetic/dart rim fractions reduced
  (0.52->0.36, 0.62->0.45, concrete likewise), and the disc hugs the surface
  (localX 0.11 -> 0.04 in).
- `ModelRenderer.CastShadows` does not exist in the script runtime; the first
  streak builders used it and every shell/replay spawn failed (caught by
  `AceBallisticsFxProbe`). Removed.

Evidence: `AceBallisticsFxProbe` PASS, `AceHighRpmPhysicalProbe` PASS (80-shell burst,
streak-mode visuals, impact), `AceImpactFxProbe` PASS on the final code. Logs:
`ace_ballistics_fx_probe.log`, `ace_highrpm_physical_probe.log`, `ace_impact_fx_probe.log`.

## 8. Playtest follow-up 3: streak rods removed, per-tick interpolated drives (2026-12-20, later)

The section-7 streak meshes read as offset white rods in play. Root cause found from the
report that post-penetration replay shells looked correct while primary shells lagged:
replay visuals interpolate by wall-clock every frame, but the driven physical-shell
visual only moved when sim steps ran (group advances teleported 8 steps at once, and
between drives the visual sat at the last step boundary). Fixed at the source:
`AcePhysicalShell.HostTick` now drives the visual every tick at the interpolated
position (state + fractional accumulator step), and group advances drive through every
intermediate group point. Streak mode (both visuals) removed: mesh + trails at all
speeds, trail lifetimes keep the 0.03s floor / 320in scaling from section 7.

Built to `release/ace` at user request without re-running probes (both editor slots
occupied by the user's session and another agent's); probes to be re-run when a slot
frees. The previous section-7 probe PASSes do not cover this change.

## 9. Playtest follow-up 4: driven visual trails born at world origin (2026-12-20, later)

The far-away sideways line across the ground was a TrailRenderer ribbon from world
origin to the muzzle. Root cause: `AceGun` created the physical shell GameObject with
`new GameObject(true, ...)` and never positioned it, so it sat at (0,0,0). The driven
visual root is parented to the shell object with local position zero, so its
TrailRenderers were born at (0,0,0); the first drive teleported the visual to the
muzzle, painting a segment from the origin across the scene (also the bend in the
first screenshot of section 6, and the "offset" primary shells vs correct-looking
replay shells, whose roots are positioned before their trails are built).

Fix: `AceGun` positions the shell object at the muzzle (position + LookAt(dir))
before adding the component. Verified by exec probe: immediately after a physical
shot the driven visual root and shell object both report the muzzle position
`(100,2400,3000)` in the repro lane (previously `(0,0,0)`), with the shell state
position matching. Client replicas inherit the positioned transform via
NetworkSpawn. Analytic visuals were unaffected (they position their root before
building trails), which is why this only showed on physical shells.

## 10. Playtest follow-up 5: one-frame unscaled mark primitives hidden until first update (2026-12-20, later)

Fixed origin-trail bug confirmed working in play. Remaining eyesore: a single-frame
star-shaped glitch at impacts on grass (and elsewhere) - the mark's procedural
primitives (fringe/ejecta/clods/discs) rendering at unscaled dev-model size for the
activation frame before their transforms settle. Mark roots are built disabled and
enabled at spawn end, but children enabled together with the root render one frame
with unsettled transforms.

Fix: `AceImpactFx` disables all child ModelRenderers at spawn (both full marks and
bullet holes); `AceImpactMark` re-enables them on its first update, by which time
transforms have settled. Marks therefore appear one frame after impact instead of
flashing unscaled primitives for one frame. Built to release at user
request for visual verification in play (no probe re-run for this change).

## 11. Playtest follow-up 6: reveal after three updates, not the first (2026-12-20, later)

Section 10's first-update reveal did not fix the one-frame star blob in play: a mark's
first `OnUpdate` can run in the spawn frame itself, re-enabling primitives on the very
activation frame the delay was meant to skip. `AceImpactMark` now counts updates and
reveals child renderers on the third update (marks appear ~2 frames after impact).
Spark/shrapnel fragments get the same guard (cube hidden until their third update):
they share the activation-frame transform risk and are the other warm-tinted primitive
spawned at impacts. Built to release for visual verification in play (no probe re-run,
per user request); full editor reopen recommended over play restart for script changes.

## 12. Playtest follow-up 7: zero owner immunity (2026-12-20, later)

Blob fix confirmed in play. New report: the autocannon could not kill the player even
standing in front of the stream. Cause: `AceGun.BuildFiringIgnores` added the shooter
(owner, falling back to the local player) to every shot's trace ignores - added
2026-12-19 after a live "intercepted at the muzzle" report, it made the owner immune
to direct shells at any range. Per user directive (zero owner immunity, any gun):
the shooter is no longer ignored. Safety is geometric (shells spawn at the muzzle
tip ahead of the weapon; a gunner behind the gun is not in the segment). HE blast
already allowed self-damage, missiles never ignored the player, and spall already
dropped the shooter beyond the plate; BuildSpallIgnores kept (now defensive only).
`AceShooterSelfDamageProbe` flipped to expect the downrange hit on the owner;
`AceSelfShotProbe` (hit expected, FX suppressed) was broken by the immunity since
2026-12-19 and aligns again. Built to release for visual verification in play;
probe re-runs queued pending an editor slot.

## 13. Playtest follow-up 8: zero-immunity probes + distance-visible sparks (2026-12-20, later)

`AceShooterSelfDamageProbe` PASS under zero immunity (own downrange shot hits the
shooter, own HE blast damages them). `AceSelfShotProbe` initially failed: its 155mm
shell at prop=4cm hits the player on the first prediction step (~0.008s flight),
below the 0.02s visible-flight scheduling floor, so the shot resolved synchronously
(outcome=kill, damage correct) and `LastResolvedShot` stayed null. Probe standoff
raised 180in -> 700in and prop 4cm -> 2cm so visible flight schedules as intended;
re-run queued pending an editor slot.

Sparks visibility at range (user request; up close was fine, lifespan/falloff
correct): fragment cubes for impact sparks were ~0.3-0.6in with ~1in trails -
subpixel past ~20m. `AceShrapnel.SpawnBurst` now scales fragment size (and with it
trail width) by local camera distance (x1 at 700in to x3.5 far, capped 6in; fragment
size clamp raised 3in -> 6in to allow it) and bright bursts use a hotter tint
(warm 1.0 -> 1.35). Counts, speeds, lifetimes and gravity unchanged. Built to
release for visual verification in play.

## 14. All upstream missile classes generated (2026-12-20, later)

Why only SAM/AAM/UAR before: the fixture generator hardcoded
`{missile_uar, missile_sam, missile_aam}` when loading ACE missile files.
Extended to all eleven (`atgm`, `asm`, `arty`, `bomb`, `gbu`, `naval`,
`mininaval`, `pod` added) and regenerated: 27 -> 95 specs (ATGM 13, ASM 9,
ARTY 8, BOMB 10, GBU 6, NAV 9, mNAV 9, FFAR 4 added; racks unchanged at 56,
only missiles.json changed in fixtures). New guidance names mapped:
Laser -> Command (target-point steering), AntiRadiation -> Radar,
GPS_TerrainAvoidant -> Command, Acoustic_* -> Infrared (live signatures),
Top_Attack_IR -> Infrared; Straight_Running deliberately launches unguided
(no seeker attached, no warning). Menu folders added for all new classes.
One model case fixup (RW61M). QA probe updated to 95 specs and re-run PASS (95/95 models load,
56/56 racks, all guidance/fuse names supported; 95/95 launches along
rack forward with model/trail/collider/heat - unpowered bombs judged
on drop motion, delayed-boost specs polled until movement). The M270
rack model issue is covered in section 16.

## 15. Workshop load failure without Wiremod Port (2026-12-20, later)

Workshop download with Wiremod Port absent logged "'WmAceGun' requires unavailable
type 'WmWirePart'" (x5 files) and surfaced "addon failed to load", although core ACE
loaded (AceWorld ready, tool active). Ours, not the user's environment: the Wiremod
drivers referenced `WmWirePart` at declaration level (fields, the `Part` property
type, `PushState(WmWirePart)` / `Capture(..., WmWirePart)` signatures), which Breen
resolves at declaration compile. Bodies were already deferred-safe and drivers are
only created when the part exists (AceSpawner TypeLibrary gate), and
`WmAceParts.csx` already loaded clean via deferred bodies + runtime guard.

Fix: declaration-level types are now `Component` (fields, Part property, PushState/
Capture parameters) with `as WmWirePart` casts at the top of deferred bodies.
Zero behavior change when Wiremod Port is present. Wirebox drivers still inherit
`WireComponent` by design (task-41; WireNode.Device is get-only WireComponent, so
sibling pattern cannot receive callbacks): without Wirebox those four files warn
but core is unaffected - restructuring them to input polling is a follow-up if
zero-warning-without-Wirebox is wanted.

## 16. Wirebox drivers converted to sibling pattern; M270 reconverted flat (2026-12-20, later)

Same workshop-load failure class as section 15, on the Wirebox side: the four
Wirebox drivers inherited `WireComponent` directly, so without Wirebox installed
they were rejected at declaration compile. `WireNode.Device` is get-only
`WireComponent`, so callbacks cannot be received by a plain sibling - the drivers
now poll their sibling WireNode's inputs each update (HandleInput logic unchanged,
edge detection preserved; crate Active change-gated because SetCrateActive logs),
define ports on the node at start, set WireName for the title (device icon lost),
and keep public `SetInputNumber` / `WireOnInput` passthroughs with clean signatures
for probes/tools. `AceWireGunProbe` PASS under Wirebox (fire/reload/outputs/denial,
AD3 dupe remap + pasted re-fire). Absence-case load cleanliness follows by
construction (no declaration-level Wirebox references remain), same proof shape
as section 15.

M270 (6xUARRK, models/missiles/6pod_rk) rendered as exploded black shards in play:
the batch had converted it skinned with 7 tube bones; a static rack does not need
skinning. Reconverted flat (`s1convert.py` default fbx route): 0 bones, 0
animations, sane bounds with length on X, materials regenerated (roughness factor
normalized). Numeric verification: bounds 125.6x35.5x23.5in, length on X, loads
with no fallback; in-play visual check by user on reopen.

## 17. Missile pass-by audio; no physics collider on flying missiles (2026-12-20, later)

Two playtest reports: (1) no audio when a missile zooms past; (2) missiles feel
"bouncy" - they physically shove/fling props and players on contact while only
direct trace strikes deal damage.

(2) Root cause: `AceMissile.Launch` added a real BoxCollider to the flying body so
seekers/radar could see it. The body teleports along its trace path every substep,
so the static collider repeatedly landed inside props/players and the physics
solver spat them out (and often pushed the player out of the damage segment
entirely). There is no script-accessible trigger/group-rule API to make that
collider trace-only, so the collider is gone: flight is trace-based, the heat tag
remains, and `AceGuidance` now enumerates in-flight `AceMissile` components
directly as seeker candidates (with real lead velocity via a new
`VelocityInPerSec` accessor). Side effect: bullets/fragments now trace through
missile bodies instead of striking them (missiles have no health model; their
own fuse/guidance is unaffected).

(1) Missiles now feed the existing `AcePassByTracker` per flight segment (sonic
crack + incoming whistle near the listener, same as shells). Launch/motor sounds
still not ported (no converted missile-launch assets in the package yet).

Built to release for verification in play; `AceGuidanceProbe` (antimissile lock
via the new enumeration) and `AceMissileProbe` re-runs queued pending an editor
slot. `AceMissileQaProbe` collider expectation updated to the heat-tag contract.

## 18. Missile launch + motor audio (2026-12-20, later)

You were right - it was mostly plumbing. The fixture extractor now carries each
missile's ACE `sound` (gun override or gun-class default) and `effect` through
`missiles.json` into `AceMissileSpec.Sound/Effect` (damage suite still 66,111
checks green). `convert_sounds.py` now also scans `AceMissileData.csx` and copies
the missile sets: per-type launch sounds under `acf_extra/ACE/missiles/Launch/`
(TOW, Javelin, SAM, Strela, Tor, MLRS, huge/basic), class defaults
(`airfx/rocket_fire2.wav` etc.), `tankfx/clunk.wav` (bomb class), and the motor
loops (`MotorSmall/Medium/Large`, `RocketMotor1`). `WT/Misc/bomb_drop.wav` is
absent from the ACE checkout itself; the RocketBasic fallback covers it.

Playback: launch is a planned one-shot at the rack (distance-delayed via
AceAudio), and while thrusting a looped motor sound follows the missile
(caliber-bucketed Small <12cm / Medium <25cm / Large; ACE effect names are
particle effects, preserved in data but not yet mapped to sounds), fading out
at burnout/detonation. Combined with section 17's pass-by tracker, missiles now
whoosh on launch, roar while burning, crack past your head, and whistle when
incoming. `AceMissileProbe` PASS with the audio code live. Release rebuilt;
in-play loudness/bucket tuning is the user's call.

## 19. Motor loop follows the missile (SetParent) and stops cleanly (2026-12-20, later)

Section 18's motor loop placed the voice with `Sound.Play` at the start position and
chased it via `handle.Position` - which does not move the playing voice (the setter
was silently failing in its try/catch), so the loop stayed parked near launch,
loud, for the rest of its 6-14s sample after `Loopback=false` at burnout.
Fix: handle is parented with `SoundHandle.SetParent(GameObject)` (documented:
"follow this GameObject's position"), assigned before the parent call so a binding
failure cannot retrigger voices every frame; volume 0.85 -> 0.55; stop now cuts
volume to 0 first (there is no Stop() in this API), then unloops with a short fade.
`AceMissileProbe` PASS with the audio code live (no exceptions).

## 20. Warhead continuation + exhaust light stuck on (2026-12-20, later)

Two playtest reports: ATGMs were "eaten" by raw unarmored props (container took
surface damage, no penetration), and spent missiles left persistent glowing
pools on the ground.

Light: `Detonate` disables the exhaust light/trails, but the same frame's thrust
toggle (computed from the motor window, not `_launched`) immediately re-enabled
them, and post-detonation updates early-return before the toggle could correct
it - light stayed on forever at the detonation point. Thrusting now requires
`_launched && !HasDetonated`.

Warheads: missile HEAT/kinetic branches applied exactly one hit and stopped,
unlike guns whose slugs/penetrator continue through successive plates with
remaining energy. `ContinueWarheadHits` now mirrors AceGun: penetrating slug
crosses air gaps with ACE decay and a fuse-time travel budget, kinetic
penetrators continue with remaining-kinetic speed (ricochets reflect, max 3),
penetrated armor joins the ignores (hollow-prop interiors take spall, as guns).
First run caught a wrong field name in the continuation input
(`SpeedInPerSec` vs `SpeedInchesPerSecond`, deferred-compile exception);
fixed and re-verified: `AceGuidanceProbe` PASS, `AceMissileProbe` PASS.
Known remaining simplification: jet vs world/non-armor surfaces stops the
continuation (no world digging for warhead jets), THEAT second slug not simulated.

## 21. Missile crates pack by physical missile dimensions (2026-12-21)

Bombs over ~100kg could not fit any crate, even 250in cubed. Cause chain: the HE
converter derives projectile length from filler volume, and the filler prefill
sets it to the case maximum, so a 1000kg bomb's "round" became 697cm of
projectile (274in) - longer than the largest crate, capacity 0 at any size, and
the auto-fit guard refused to grow past 250in. Missile crates now pack by the
missile's physical length/diameter (spec LengthCm / ModelDiameterCm) in both
the preview and spawn capacity paths, auto-fit uses the same physical dims,
and the loadout write-back caps projectile slider at the physical length for
missile crates. Verified numerically: 1000kgBOMB autofit 90x11x11in capacity 1,
max crate 1152; Mk84/909kgGBU autofit 126x8x8 capacity 1.

## 22. Rack reload cooldown + ready sound (2026-12-21)

Racks could fire full-auto (click/wire spam ignored any reload). Upstream ACE uses
a rack-global NextFire cooldown: ReloadDelay from the missile's round table
(SPG-9 7s, TOW 13s, Stinger 20s, 1000kg bomb 100s), floor 0.2s. Ported via the
generator (round.reloaddelay/reloadspeed now extracted into
AceMissileSpec.ReloadDelay/ReloadSpeed): `AceMissileRack` gates TryLaunch and
salvo starts on `_nextLaunchAt` (salvo-internal shots bypass), plays the
converted tankfx reload clunk when the tube cycles ready, and exposes
`ReloadCooldownSeconds` (-1 = spec; probes set 0 where they reuse racks).
Per-tube parallel reload queues are not modeled (upstream is rack-global too).

## 23. Armor wear wash + destroyed props stop blocking (2026-12-21)

Wear: `AceArmor.RefreshWear` tints the part's renderers toward dust grey-brown
as integrity (min of health/armour fractions) drops, captured original tints
restored proportionally; destroyed parts keep the slag look instead.

Destroyed props: the kill path already disabled colliders, but the slag wreck
re-enabled them and woke the body for its whole lifetime, so wrecks blocked
shots/props for 30s; and `AceGun` explicitly stopped shots on destroyed armor.
Now the wreck stays frozen with colliders disabled (shots/missiles trace
straight through, props phase through, slag texture + phase-out unchanged),
and the gun resolver passes through destroyed armor instead of blocking.
Missile flight segments likewise only meet disabled colliders on wrecks.
`AceDebrisProbe` updated to the new semantics and PASS (no live colliders,
frozen body, phases out, ceramic shatter intact).

## 24. Per-tube mountpoint visuals + loading-visible reload (2026-12-21)

Open racks now show their missiles: each tube mounts a missile visual at its
upstream mountpoint (extracted from gundef.mountpoints through the generator
into AceRackDef.TubeOffsets, grid fallback) the moment loading starts, and it
becomes ready after the per-tube reload delay (spec ReloadDelay; ACE
AddMissile + NextFire). Tubes load sequentially paced by reloadspeed
(NextReload), draw from the first supplying configured crate in link order,
and fire from the fired tube's mountpoint. LoadedCount counts ready tubes
(manual sets reconcile tube states for spawner/probe compatibility). HUD rack
card shows a RELOADING badge + countdown; Wirebox/Wiremod racks gained a
ReloadTime output. Verified: AceMissileProbe, AceLinkingProbe (expectations
updated to continuous ACE reload), AceGuidanceProbe all PASS.

## 25. Body-axis aerodynamics: fin alignment + fin force (2026-12-21)

Bombs fell flat and the flight model was "not 1:1 with ACE": thrust acted along
the velocity vector and nothing pitched the body over. Ported upstream's model
(ace_missile Think): thrust along the BODY axis; body weathercocks toward the
velocity (DifFacing exponential, 2*dt); fin aerodynamic force bends velocity
toward the nose proportional to speed^2/25 * cos(AoA capped 45deg) *
FinEfficiency (upstream line 535). Guidance now steers the body
(RotateBodyToward); velocity follows via thrust + fin force, which is also
what turns guided missiles after burnout. Bombs now nose over as gravity
bends their velocity and glide modestly (static racks give no carrier speed,
so no long glide without launch velocity -- correct physics). Visual nose
follows body direction. Lua flight goldens mirror the new step order; damage
suite tolerance loosened to 1e-7 relative for cross-runtime acos divergence
through the fin force. Verified: AceGuidanceProbe (intercept/SACLOS/plunging/
antimissile), AceMissileProbe, AceMissileQaProbe 95/95 all PASS.

## 26. Tube missiles hang from their mounts (scaledir placement)

First tube-visual pass centered the missile on the mountpoint, which swallowed
small rails (1000kg bomb on 1xRK visibly replaced the rack). Upstream
mountpoints carry a scaledir: the missile center offsets from the mount along
it by its half-extent (bombs hang below the hooks on (0,0,-1) racks; a few
mount side/up). Extracted scaledir through the generator (AceRackDef.TubeDirs);
tube visuals now sit ahead of the mount by half-length and hang along
scaledir by half-extent (1.5in embed). Launch origin follows the fired tube's
visual. Verified visually (profile shot: bomb hangs under the mount hooks,
tail at the rail) and AceMissileProbe PASS.

## 27. Centered tube placement, mount delay, hold-to-fire (2026-12-21)

First tube pass offset missiles half-length forward of the mountpoint, which
poked pod rockets out of their tubes and off-centered rail missiles. Upstream
places the missile entity origin AT the mountpoint (pod/Javelin mounts have
scaledir 0, x=0), so tube visuals now center at mount + scaledir*half-extent
only. New AceTubeVisualProbe (in-play numeric bounds): Spike lateral err
2.8in / vertical 1.7in; S-8KO rockets tucked 7.7in inside the pod mouth.

Mount delay: a loading missile visibly mounts after MountDelaySeconds
(default 0.4s, crew putting it on the rack) instead of popping in; ready
transitions always show it. Per-tube sequential loading was already the model
(one tube mounts at a time, paced by reloadspeed, each ready after its own
reloaddelay).

Hold-to-fire: AceMissileRack.FireHeld ripples ready tubes at
SalvoIntervalSeconds while held (ACE full-auto pods/racks). Both wire backends
drive it from the Fire input level (Wirebox + Wiremod Port), cleared on
driver disable. Per-tube launch origin already varied by fired tube.

## 28. Sequential per-round tube loading (no bulk instant reloads)

Placing/linking a rack or pressing wire Reload used to start every empty tube
at once (all timers together, pod instantly full again after a dump). Loads
are now sequential like ACE Reload(): one tube mounts per TubeLoadInterval
(reloadspeed pacing, explicit load kicks the first), each round becoming
ready after its own ReloadDelay measured from its own mount start -- per-round
timers, exactly as ACE. The HUD/wire ReloadRemainingSeconds is the minimum
over loading tubes (nearest ready). Wire Reload input now kicks off loading
via LoadFromLinkedStore instead of instantly setting LoadedCount to full;
unlinked manual racks no longer magic-refill (ACE: racks reload from crates).
Verified: AceMissileProbe + AceLinkingProbe PASS.

## 29. Launch dispersion (ACE rack spread)

Missiles launched laser-straight: upstream applies the rack's Inaccuracy cone
at fire time (uniform-square random in the missile frame, center-biased by
GunInaccuracyBias=2, scaled by tan(cone)). Cone source precedence matches
acf_rack: per-rack gundef spread, else rack gunclass spread (RK 1deg, POD
0.5deg, SPG9 pod rack 0.1deg), falling back to the missile class spread
(UAR 0.2deg, most 1deg) -- both extracted through the generator
(AceRackDef.SpreadDeg / AceMissileSpec.SpreadDeg). Perturbation applies to
the launch direction (kick, thrust, body initial dir); guidance corrects it
in flight as in ACE. Verified: AceGuidanceProbe, AceMissileProbe,
AceMissileQaProbe 95/95 (launch-dot checks tolerate <=1.4deg cones) all PASS.

## 30. Tube racks: x-centering + folded rack models (rackmdl)

The BGM-71E single tube showed the missile poking ~21in out of the launcher
mouth: upstream mountpoints were authored against GMod rack-model origins, and
the BGM mount sits 15.8in forward of our converted rack's bounds center. Tube
visuals now correct in X by (rack renderers' bounds center - mountpoint x), so
missiles center on their launcher tubes (BGM: 5in overhang each end, matching
the 58in missile in the 48in tube). Mounted rounds also use upstream's
rackmdl folded variants where defined (31 specs differ: _folded/_closed
models, extracted through the generator; case fixups for macc paths), while
flight keeps the regular missile model. AceTubeVisualProbe extended with the
BGM tube (front/rear overhang checks) PASS; AceMissileProbe PASS.

## 31. X-centering correction must be in rack-local space

The section-30 correction subtracted the mountpoint's local X from the rack
bounds center's WORLD X -- only valid at identity rotation. On rotated /
contraption-mounted racks (the normal case) the missile got shoved sideways
off its tube (user screenshot: BGM floating out of the launcher). Correction
now converts the rack bounds center through the rack's WorldTransform to
local space first. AceTubeVisualProbe gained a yaw-rotated BGM rack with
basis-relative center checks: fwd/lat/vert errors all 0in.

## 32. Tube centering in Y/Z from rack bounds (Javelin launcher)

X-only correction left rail missiles off-axis where the converted rack model's
origin isn't on the tube axis (Javelin launcher: tube axis ~3in from origin,
missile fins breached the tube wall). Desired center now bases all axes on the
rack renderers' bounds center (local space) plus the mountpoint's lateral/
vertical grid offsets and scaledir hang offset. AceTubeVisualProbe gained a
Javelin envelope check (missile bounds inside rack bounds): lateral -1.6in,
vertical -2.2in margins, PASS. (Screenshot protrusions under the Javelin tube
are the launcher's own bipod, not missile fins.)

## 33. Sealed-tube racks hide the mounted round (hidemissile)

ACE racks with `hidemissile` (BGM-71E tubes, Javelin, Kornet, Ataka, SPG9,
9m311) keep the loaded round hidden inside the launcher -- only the tube
shows, the missile appears at launch. Extracted per-rack through the
generator with upstream nil-check precedence (rack entry, else rack class;
POD class defaults true but most pod entries explicitly override false).
Tube visuals never build on hidden racks. Also reverts the section-32 Y/Z
bounds-centering (rack bounds include bipod/sight protrusions that skew the
center off the bore; mountpoint Y/Z is the authored axis) and drops the
fin-thinning workaround. AceTubeVisualProbe: sealed racks assert zero tube
renderers, HVAR quad rail centered (lat err 0.1in), PASS.

## 34. Configurable fuses (missiles + guns) and live HUD signatures

Crate Config fuse was a dead dropdown. Fuse parameters now ride the loadout
(FuseTimerSeconds/FuseDistanceInches/FusePrimerSeconds/FuseAltitudeInches/
FusePlungeDepthInches/FusePlungeDelaySeconds through AceAmmoLoadout ->
AceAmmoCrate -> adoption): racks adopt timer/proximity/primer/plunge +
altitude target-Z; guns adopt mode (Contact/Timed/Radio/Optical) + timer +
distance. UI: per-fuse sliders appear/disappear with the selected fuse
(missile: all modes + arming delay; gun: Contact/Timed/Radio/Optical with
timer/distance sliders; APHE det-delay unchanged). Gun resolver gains
Radio/Optical airbursts (per-segment fuse traces, hitscan chunked at the
fuse distance with lookahead so bursts land at the exact trigger range;
Timed scheduling now gated by mode).

HUD aim-card signatures now include the ticking fields (gun reload
remaining + fuse mode/time; rack IsReloading + reload remaining + any-link;
plain-prop health at 0.1 precision) so cards live-update instead of freezing
between signature events.

New AceFuseProbe: gun Timed airburst (plate ~88% after 53m standoff
fragments), gun Radio airburst at exactly 302.5in (300in fuse + plate half
thickness), missile Timed adopted from crate (detonates 2045in short of
plate). All PASS; damage suite green.

## 35. Wire fuse gates (post-placement fuse control)

Guns already had the FuseTime wire input (ACE parity); it now also implies
Timed mode when > 0 (mode-gated scheduling would otherwise ignore a wired
timer on a Contact-mode gun). Missile racks had no fuse wire inputs upstream
(crate-only in ACE); added Fuse Time / Fuse Mode / Fuse Distance inputs to
both wire backends (Wirebox: string mode; Wiremod Port: numeric enum
0 Contact..6 Plunging, since its string accessor isn't used in this port).
Fuse Time > 0 also selects Timed mode on racks. AceFuseProbe gained a wire
phase (driver Fuse Time gate sets rack timer + Timed mode) PASS;
AceWireGunProbe PASS (its marker pattern misses the [ACE] prefix format,
log-verified PASS).
