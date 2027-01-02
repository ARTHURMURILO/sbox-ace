# ACE Workshop page copy

Copy for the Steam Workshop item. The Workshop Publisher dialog takes the title, preview image, visibility, addon types and change log; the long description can be pasted into the description field (or onto the item page after it is created). Everything below is plain text, with no markdown or BBCode, so it reads the same in the dialog and on the Workshop page.

## Title

ACE (Armored Combat Extended) - Unofficial S&box Port [Early Alpha]

## Short description (one line)

Early Alpha, unofficial fan port of ACE to S&box: armor, ballistics, guns, ammo crates, missile racks, engines/gearboxes/fuel tanks and the ACE Menu. Not full ACE yet.

## Preview image

- In the Workshop Publisher dialog: `docs/workshop/ace_workshop_preview_512.png`. The dialog's preview slot is square, and this one reads well there.
- For a wide page banner or sharing: `docs/workshop/ace_workshop_preview_1600x900.png` (16:9).

Both use the ACE Workshop icon with the red UNOFFICIAL pill and the amber EARLY ALPHA - WIP pill added. Source art credit is in `CREDITS.md`.

## First upload settings

- **Visibility:** Unlisted (new items start Unlisted; use this for the friend / clean-install test first). Friends only also works for the friend test; switch to Public after it passes.
- **Addon types:** pick whatever Sandbox offers that fits (Tools, Weapons, Building), or leave empty if the list is not shown.
- **Change log:** the v0.1.0 text below.

## Change log (v0.4.7 update, published 2026-12-31)

```
Fixed T-shaped differentials tilting the wheels and stalling the engine instead of driving.
```

## Change log (v0.4.8 update, next upload)

```
v0.4.8 - Playtest fixes and Options menu rework
- Fixed the 25 mm Autocannon showing only "25 mm" in the calibre list next to named weapons.
- Engines, gearboxes and fuel tanks now show live HUD aim cards (RPM, torque, gear, ratio, fuel, links, health); engine cards show a color-coded fuel pill.
- Fixed the 84 mm AT4 rendering as a huge launcher tube; it now uses the base-game rocket launcher model.
- Fixed long-barrel HMGs losing their long barrel after spawning with Wiremod Port installed.
- Fixed the Crate Config HE filler slider dragging missile Projectile length back to the weapon length.
- Reworked Options into Client and Server entries that show their controls in the lower panel, with client sound volume, lighting and rope-link options and server sliders.
- Added depth-colored tree guide lines (blue, amber, violet) so nested sections (Ammo, Mobility, Options, etc.) are easier to read.
```

## Change log (v0.4.6 update, next upload)

```
v0.4.6 - Multiplayer model and destroyed-prop fixes
- Fixed: clients saw solid grey-beige placeholder boxes instead of ACE engines, gearboxes, fuel tanks and other wired parts when Wiremod Port was installed. Wiremod Port's wire-part box was replacing the ACE model on clients; the client visual guard now restores the ACE model (verified host + client).
- Fixed: destroyed props froze in mid-air, popped up on the kill frame and did not fall. Wrecks now keep real gravity and world collision, fall and settle, never block shots or shove props/players, and still shrink out as before.
- No change to assets or how addons are loaded. Hosts running the ACE Workshop addon already deliver it to clients; dedicated servers need ACE listed in config/workshop.json or the host_workshop_collection.
```

## Change log (v0.2 update, next upload)

```
v0.2.0 - Combat feedback and polish update
- Bullet holes scaled by shell caliber, impact sparks, visible red-hot spall and explosion shrapnel.
- Penetrating shells keep flying after punching armor or world objects, leaving marks on every plate they pass through.
- Short tracer light and glow halo behind flying shells.
- Sonic crack and incoming-shell whistle when rounds pass near you, with a lesser crack for shrapnel.
- Ammo crates now cook off when destroyed, and can be reconfigured in place with the ACE Menu tool (weapon, round, loadout) without replacing the crate.
- Fixed: slagged props no longer float up or freeze in mid-air.
- Fixed: undo toasts now name the gun, ammo box or missile rack instead of "Undo ACE Menu".
- Raised penetration and spall limits: up to 64 impacts per shot, 128 spall fragments with 250 segments each.
- Still early alpha: no vehicles, no infantry weapons, some round and guidance types missing.
```

## Change log (v0.3 update, next upload)

```
v0.3.0 - Ballistics overhaul update
- Every gun now fires real physical shells, even autocannons at full auto - no more hitscan shortcuts.
- Autocannon recoil/load animation fixed: it now cycles at full-auto speed instead of stuttering at the start of the shot.
- Tracers and impact sparks reworked: readable at distance, no giant ribbons, and spall now stops at walls instead of flying through them.
- Massive bullet-hole budget (1024 max, oldest fade out first), so full-auto fire actually peppers walls.
- No more owner immunity: standing in front of any firing gun, even your own, will get you killed.
- Missiles: all 27 types and their racks now spawn and launch correctly in the ACE Menu (previously broken), with a rack picker, full guidance and fuses. Barely working beats not working - still early, missile bodies are host-only in multiplayer for now.
- Still early alpha: no vehicles, no infantry weapons, guidance/rendering still being polished.
```

## Change log (v0.4.5 update, next upload)

```
v0.4.5 - Gearbox ratio sliders, in-place updates and wire-control fixes
- ACE Menu > Mobility > Gearboxes now has sliders: each gear ratio + final drive (plus automatic reverse), or CVT reverse, min/max target RPM and final drive.
- Click any numeric slider value across ACE Menu and ACE Armor Properties to type an exact value (Enter or click away applies; the slider handle and stats update). Manual typing is finer than the slider step and clamped to the legal range (fuel/crate dims, fuse settings, crate loadout sliders, armor thickness/ductility).
- LMB spawns the gearbox with your tune; LMB an existing gearbox of the same model updates its ratios/id in place and keeps links, health and Wirebox/Wiremod Port controls.
- Wired gearboxes keep working: Gear / Gear Up / Gear Down / Clutch / Brake / CVT Ratio inputs drive the tuned ratios, and Ratio / Current Gear / Min/Max Target RPM outputs follow the tune (including CVT target RPM).
- Direction/mounting guide: inline/transaxial gearboxes output front/back; straight/T5 and clutch gearboxes output on +Y, so mount those transverse with wheel axles coaxial. All families drive forward/reverse correctly when mounted for their axis.
- Wheels still must be plain physics props; S&box Wheel-tool and Motor-tool targets are rejected (v0.4.4).
```

## Change log (v0.4.4 update, next upload)

```
v0.4.4 - Mobility linking: S&box Wheel/Motor tools rejected, plain wheel props only
- ACE gearboxes now reject S&box Wheel-tool wheel prefabs (WheelJoint/WheelEntity) and Motor-tool hinge props (HingeJoint/MotorEntity) with a clear hint instead of accepting a dead link that pins the engine at idle.
- Wheel props must be plain physics props, with the axle lined up with the gearbox's Right axis; weld engine/gearbox to the chassis if you want it to stay oriented. A linked engine sitting at idle in gear means the wheel is blocked/welded/jointed and not turning.
- Verified with the reported 0.8L-I2 + 4-Speed Transaxial transaxle: plain wheel revs to 2950 rpm and spins 15.4 rad/s; S&box wheel (misaligned WheelJoint) and S&box motor targets were the idle-pin cause and are now rejected.
```

## Change log (v0.4.3 update)

```
v0.4.3 - Mobility networking pass + attachment-nub link fixes + stability
- Link connection points now sit on the models' real nubs (engine `driveshaft`, gearbox `input`/`driveshaftL`/`driveshaftR`): inline gearboxes output front/back and take input on top, T5/flywheel output to the side, transaxial side input is on -Y. Gearbox->wheel now requires the wheel in front of a real output nub instead of beside the gearbox; fuel-tank links have no rope (like ACE).
- Link state now mirrors host -> clients (reliable broadcast RPC, full refresh for joining clients), so clients can render link ropes and see the link graph like the host. Client engines/gearboxes play the engine loop and shift clunk from synced RPM/throttle/gear (host keeps its own audio).
- Synced EngineId/GearboxId/SoundEnabled/Throttle, tank dimensions/type/shape and contraption mass readouts; link/tank-update RPCs are ownership-checked and now also range-limited (1024 in) for remote callers.
- Fixed an intermittent fresh-spawn internal health=0 (engine looked destroyed) and made internal start-up defensive; health initialization verified x4.
- Engine driveshaft nubs tuned per family (inline/V rear flywheel, radial hub face, turbine side/end flipped to the visible nub, AGT end face, rotary end); engines now connect in front of their nub instead of sideways. Transaxial Turbine-*-Trans links beyond its side nub; normal turbines beyond their end nub.
- Clutch/gearbox reaction no longer spin-ups a free-floating clutch like a wheel (welded builds unaffected); engine load verified against ACE clutch-torque math (small clutch slips behind a big engine by design - fit a larger clutch/gearbox to slow it).
- Single-editor smoke only: ropes/audio on a real second client, late join, MP dupes and client-side missile/tank FX are not yet verified.
```

## Change log (v0.4.2 update)

```
v0.4.2 - Engine loop sound fix (radial)
- Fixed the engine looping sound: instead of restarting the WAV after it finished (which left a short silent dip every loop, most noticeable on the short 1.42 s radial 24.0-R7 engine sound), the loop now seeks back to the start before the clip ends, so it plays through without gaps. Pitch/volume still follow RPM/throttle like ACE. Missile motor loops use the same fix. Verified by recording the game's audio output before/after (before: periodic 150-250 ms dropouts; after: continuous).
- Everything from v0.4.1 stays: procedural fuel tanks, working/explained linking with ropes and notices, Active-input engines, Options menu.
```

## Change log (v0.4.1 update)

```
v0.4.1 - Mobility corrections + Options menu
- Fuel tanks are now procedural like ACE: Mobility > Fuel Tanks is a Crate-Config-like panel (fuel type Petrol/Diesel/Electric + Length/Width/Height 5-250 in, default 10x10x10) with live capacity/empty/full mass stats; LMB spawns, LMB an existing tank updates it in place (keeps fill level, unlinks engines if the fuel type changes). Size presets are no longer listed.
- Mobility linking fixed and explained: engine <-> gearbox must mount the gearbox behind the engine's driveshaft (or on a transaxial turbine's side output), gearbox <-> wheel prop/gearbox must sit beside the gearbox on the left or right within 45 degrees. Success and failure now show real notices with the reason, and ropes with endpoint markers connect the linkage points (tank/engine, engine/gearbox, gearbox/wheel).
- Engines no longer auto-start from fuel: Active is 0 by default and only a wire Active signal starts the engine (when it has fuel); running dry stops it and clears Active, refuelling needs a fresh Active signal. Engine loop sound fixed (was muted by a misused SoundHandle.Loopback flag), pitched by RPM and restarted when the clip ends; the missile motor loop got the same fix.
- New ACE Menu > Options section (from the experimental branch): Gunfire, Damage, Spalling, Spalling multiplier, Enforce points budget, Armor modifier and Health modifier, applied live on the host.
- All v0.4.0 features remain: AD3 dupe persistence overhaul, right-click Collisions submenu for ACE props, per-class muzzle flash/smoke and howitzer blast, rocket backblast.
- Still early alpha: no infantry weapons, crew seats or vehicle HUD, some round/guidance types and UI sections missing.
```

## Change log (first upload)

```
v0.1.0 - Early Alpha
- First public test build of the ACE combat core port for S&box.
- Armor and ballistics, 86 guns with visible shell travel and tracer / traceless rounds.
- Crate Config ammo crates, missile racks, ACE Menu, ACE Armor Properties and HUD.
- Wirebox (BETA) or Wiremod Port, AD3 support, explosives, debris.
- Known limits: no vehicles or infantry weapons; 10 round types and most missile guidance types missing; some UI sections and server config missing.
```

## Description (paste as-is)

```
EARLY ALPHA / WIP - UNOFFICIAL FAN PORT

This is an unofficial, fan-made port of ACE (Armored Combat Extended) for Garry's Mod to S&box Sandbox. It is NOT the full ACE experience yet: only the combat core is in so far. No vehicles, no infantry weapons.

All models, textures, sounds and gameplay ideas come from ACE by Mr Marty and the ACE Project Team (MIT license). This project only brings them to S&box. It is not affiliated with or endorsed by the ACE Project Team or Facepunch Studios.

WHAT WORKS RIGHT NOW
- Armor and ballistics: ACE penetration, ricochet, spall and HE math; 13 of 23 round types (AP, APHE, HE, HEAT, HESH, APFSDS, HVAP, HP and more); RHA armor on plain props; world penetration; player hits, including HE blast and fragment damage to players. Caliber-scaled impact marks with sparks, visible red-hot spall and explosion shrapnel.
- Guns: 86 guns from ACE's data tables, gravity and drag ballistics, visible shells with real travel time, tracer and traceless rounds with a short tracer light and glow halo, reload / ROF / heat, howitzer shoot and close animation. A penetrating shell keeps flying to later plates as a visual continuation after its first impact. The 84mm AT4 uses the base-game rocket-launcher model instead of the 380mm RW61 tube.
- Ammo crates: Crate Config with X:Y:Z dimensions, capacity, per-round loadout sliders, allowed rounds, tracer toggle and missile guidance / fuse. Crates too small for the round spawn empty (0 rounds), like ACE. Crates can be reconfigured in place with the ACE Menu tool and cook off when destroyed.
- Missile racks: 27 missile specs, Dumb and IR guidance, Contact / Timed / Radio / Optical fuses, crate-fed loading and launch.
- ACE Menu (Guns, Missiles, Ammo, Mobility, Options) and ACE Armor Properties tools, plus the HUD (ammo, round, heat, reload, linked state; mobility aim cards for engines, gearboxes and fuel tanks, with a color-coded fuel-type pill on engine cards). The tree draws depth-colored guide lines (blue, amber, violet) for nested sections.
- Numeric slider readouts across ACE Menu and Armor Properties are click-to-edit: type exact values (up to 6 decimals) and the slider handle/stats follow; empty or invalid input leaves the value unchanged.
- Mobility: 114 engines, 151 gearboxes and procedural fuel tanks (fuel type + X:Y:Z inches like Crate Config, editable in place); spawn from ACE Menu > Mobility, RMB-link engine <-> gearbox/fuel tank and gearbox <-> wheel props using the models' real attachment nubs (inline/transaxial outputs front/back, input top/side; T5/straight and clutch outputs on +Y; engines in front of their driveshaft nub; gearbox->wheel in front of an output nub) with angle rules, success/fail notices and drivetrain-only link ropes; **gearbox ratio sliders** (each gear + automatic reverse + final drive; CVT reverse + min/max target RPM + final drive) and in-place same-model gearbox updates that keep links/health/wire controls; audible engine loop sounds (wire Active turns engines on), gearbox shifting, internal health/explosions; Wirebox or Wiremod Port inputs/outputs, with tuned CVT target RPM and ratio reported on the wire outputs. Wheel drive follows the wheel prop's rolling axle (snapped to its nearest local X/Y/Z axis from the engine/root lateral axis), so a T-shaped differential or transaxial gearbox can be mounted stem-to-gearbox with wheels on its lateral outputs and mirrored wheels spin the same way. Link state/ropes and engine/shift audio are mirrored to clients from the host (single-editor smoke tested; real two-client run still pending).
- Options: Client and Server entries, each showing its controls in the lower panel. Client has sound volume, lighting rendering and mobility rope links. Server has gunfire/damage/spalling (+ multiplier) gates, points budget enforcement, and armor/health modifiers (host-local and live).
- Right-clicking any ACE prop adds a stock-style Collisions submenu (Prop Collisions / World Collisions).
- Wirebox (BETA) or Wiremod Port inputs and outputs, Pips signals, AD3 dupe support (either Advanced Duplicator 3 build; enable one at a time).
- Explosives with timed cook-off, internal damage and debris; slagged props fall, settle and phase out.
- Wired engines, gearboxes, fuel tanks, guns, crates, racks and explosives keep their ACE models on clients when Wiremod Port is installed.
- Sonic-crack and incoming-shell pass-by audio near the listener, including a lesser crack for shrapnel.

NOT HERE YET
- No crew seats, driver requirements, vehicle HUD, test car, tire/suspension/steering-angle physics or tracked vehicles (wheels are props you link to a gearbox, like ACE). Fuel tanks are Box-only; legacy preset sizes are data-only. No fuel leaks/probabilistic tank explosions/refuel sounds.
- Gearbox sliders cover ratios/reverse/final drive and CVT target RPM; ACE Menu automatic shift-point sliders (unit dropdown/generator) and the CVT "Invert Final drive" button are not in the menu yet. In-place update requires the same model. Straight/T5 and clutch gearboxes output on +Y, so mount those transverse with wheel axles lateral; T-shaped differentials and transaxial gearboxes can be mounted stem-to-gearbox with the wheels on their lateral outputs. Wheel-axle snapping assumes the rolling axle is close to one of the wheel's local X/Y/Z axes (no per-wheel override yet); left/right clutch-brake and DoubleDiff steering still use gearbox-local Y side detection, so they may not split a transverse T differential's two outputs.
- Client presentation is partial: link state/ropes and engine/shift audio are mirrored to clients, but there has been no real two-client test yet; client missile motor audio, tank-explosion FX on clients, and client-local wire inputs driving host engines are not implemented.
- Options only wires the settings listed above; the rest of ACE's Client tab (tinnitus, dupe folder restore) and Server sections (debris, explosions, legality, protection) are not implemented yet. Options are runtime-only and reset on restart; Server settings are host-local and not synced.
- No infantry weapons (ACE's 41 SWEPs).
- 10 round types, most missile guidance types and some fuses are missing.
- Missing ACE Menu sections (Explosives, Sensors, Tools, Crew, Extras), the 3D model preview and radar / RWR HUD.
- Server config, permissions and legality are partial.
- Some effects, sounds and animations are placeholders.
- The 84mm AT4 model and texture are converted from GMod/HL2 base-game content, not from ACE; the mesh is the stock rocket launcher rather than a custom AT4.
- Spall fragments still do not hurt players (HE blast and fragments do).
- No E2 / Starfall support (use native Pips + your wiremod).
- Duplicators: either Advanced Duplicator 3 build works, but enable only one at a time; their saves use separate folders and are not interchangeable (old `advdupe3/*.dupe.json` files stay with roo's build).

HOW TO USE
1. Subscribe to ACE, then start S&box Sandbox with ACE loaded (singleplayer, or host a game). The host's enabled ACE Workshop addon is sent to joining clients automatically; they do not need to pre-install it. If you host from the GitHub/editor project, also enable the ACE Workshop addon in Sandbox > Addons before hosting. Dedicated servers: add ACE to config/workshop.json or pass +host_workshop_collection.
2. Open the spawn menu (Q), go to Tools, and pick ACE Menu.
3. Pick a gun to spawn it, a missile to spawn its rack, Ammo > a round to open Crate Config, or Mobility > Engines / Gearboxes / Fuel Tanks. For a gearbox, drag the ratio/final-drive/target-RPM sliders first — or click any value and type a number (Enter/click away applies; the handle follows) — then LMB spawns it with that tune, or LMB an existing same-model gearbox to update it in place (links and wire controls stay). The same click-to-type works on tank/crate dimensions, fuse settings, crate loadout sliders and Armor Properties thickness/ductility.
4. Linking: RMB a crate or a gun / rack to select it, then RMB the other side. Mobility: RMB an engine/gearbox/tank (or a wheel prop), then RMB the other side; hold E while clicking to unlink. R clears the selection. Engine Active/Throttle and gearbox inputs (Gear, Gear Up/Down, Clutch, Brake, CVT Ratio) are wire inputs, like ACE; wire outputs include Ratio, Current Gear and the tuned Min/Max Target RPM. For a T-shaped differential, point its input stem at the gearbox output and put the wheels on its lateral outputs; wheel drive follows the wheel's rolling axle, and straight/T5 or clutch gearboxes still mount transverse.
5. Guns and racks need a signal to fire. With Wirebox (BETA) or Wiremod Port, wire a Button to the gun's Fire input; Reload refills from the linked crate.
6. ACE Armor Properties: LMB applies armor material, thickness and ductility to the aimed prop, RMB reads its settings, R cycles material.
7. Duplication: either Advanced Duplicator 3 build works with ACE parts (roo's `3848112733` or A R II O N's `3859110213`). Enable only one at a time; their save libraries are separate.
8. Options: open Options in the ACE Menu tree, select Client or Server, then edit the checkbox and slider controls in the lower panel. Client settings only affect you; Server settings are host-only and apply live.

KNOWN LIMITS
- Shots resolve at first impact: multi-plate penetration, APHE fuse travel and HEAT slug flight are applied when the shell arrives. The shell's continuation to later plates and their impact marks are replayed afterward as a visual catch-up.
- Client shell visuals are predicted from synced data. Continuation replay sync and two-client HUD/tracer sync are not verified yet.
- Impact marks are procedural scorch/hole discs, not textured decals; marks and shrapnel are local-only visuals.
- A few missile rack models fall back to a cube.
- Expect bugs, missing content and rough edges. This is an early build.

SUGGESTED ADDONS
- Wirebox (BETA): https://steamcommunity.com/sharedfiles/filedetails/?id=3845705274
- Wiremod Port: https://steamcommunity.com/sharedfiles/filedetails/?id=3856907985
- Advanced Duplicator 3 (roo, saves in `advdupe3/`): https://steamcommunity.com/sharedfiles/filedetails/?id=3848112733
- Advanced Duplicator 3 (A R II O N, newer BETA; page lists SliceTool + Make Spherical as required; saves in `advdupe/`): https://steamcommunity.com/sharedfiles/filedetails/?id=3859110213
- Building Tools: https://steamcommunity.com/sharedfiles/filedetails/?id=3856952480
- Datum - Precision Alignment Tool: https://steamcommunity.com/sharedfiles/filedetails/?id=3856840668

CREDITS
- ACE - Armored Combat Extended (Garry's Mod), by Mr Marty and the ACE Project Team. All models, textures, sounds and gameplay ideas come from ACE. MIT license.
  https://github.com/ACE-Project-Team/ArmoredCombatExtended
  https://acegmod.com
  https://steamcommunity.com/sharedfiles/filedetails/?id=3282568819
- 84mm AT4 launcher model and texture: converted from Garry's Mod / Half-Life 2 base-game content (the stock rocket launcher), not from ACE.
- Workshop art: ACE Workshop icon, with UNOFFICIAL and EARLY ALPHA labels added.
- Wirebox (BETA) by Marc or Wiremod Port by Dedlike, Advanced Duplicator 3 by roo and Advanced Duplicator 3 by A R II O N, Building Tools by kekobka, Datum by Dark Prxphet.
- S&box Sandbox by Facepunch.

SOURCE, ROADMAP AND FULL STATUS
https://github.com/ARTHURMURILO/sbox-ace
The README has the full feature state and roadmap; docs/reports has the test evidence.
```

## Optional screenshots for the item page

Upload four or five of these after the item exists (they are already in the repo):

1. `docs/reports/screenshots/ui_hud_large_ammo.png` - ACE Menu, linked crate and HUD.
2. `docs/reports/screenshots/options_menu_client.png` - Options > Client (sound, lighting, rope links).
3. `docs/reports/screenshots/howitzer_rest_live.png` - howitzers and ammo crates in world.
4. `docs/reports/screenshots/ui_hud_armor_tool.png` - ACE Armor Properties tool and HUD.
5. `docs/reports/screenshots/ui_crate_tracer_toggle_on.png` - Crate Config tracer toggle.
6. `docs/reports/screenshots/mobility_gearbox_sliders.png` - Gearbox ratio sliders in ACE Menu.
7. `docs/reports/screenshots/mobility_gearbox_cvt_sliders.png` - CVT target RPM sliders in ACE Menu.
8. `docs/reports/screenshots/mobility_gearbox_typed.png` - Typed gearbox ratio (click-to-edit).
9. `docs/reports/screenshots/armor_editable_readouts.png` - Typed thickness/ductility in Armor Properties.
10. `docs/reports/screenshots/options_menu_server.png` - Options > Server (host settings).
11. `docs/reports/screenshots/options_menu_mobility_tree.png` - Mobility tree with guide lines.
12. `docs/reports/screenshots/options_menu_missiles_tree.png` - Missiles tree with blue/amber guide lines.
13. `docs/reports/screenshots/mobility_hud_fuel_pills.png` - Engine HUD cards with Petrol, Diesel, Electric and Multifuel pills.

The older `ui_84mmAT4_rw61_fallback.png` is kept with the repo history but is not a page candidate: it shows the superseded RW61 stand-in. Capture the new 84mm model before using a 84mm screenshot.

Note: a few screenshots show the player name "Arthur" in the stock OWNER panel (same as the repo owner).
