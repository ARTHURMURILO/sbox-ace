# ACE (Armored Combat Extended) for S&box

> **EARLY ALPHA / WIP. UNOFFICIAL FAN PORT. Stuff will be broken.**

This is an unofficial, fan-made port of ACE (Armored Combat Extended) for Garry's Mod to S&box Sandbox. It is not the full ACE experience yet: combat core plus the ACE mobility layer (engines, gearboxes, procedural fuel tanks, linking ropes) and Options menu are in; no infantry weapons, crew seats or vehicle HUD.

This is a spare-time fan project, so stuff is missing and it is still being worked on. It started mostly out of impatience for an official ACF/ACE port. It tries to stay close to ACE upstream for the most part (being exactly 1:1 is obviously impossible), and it aims to capture most of the feel of the original. Much love to the ACE team. Do not expect a complete build that is 1:1 with Garry's Mod: an official build from the ACE developers would be preferable, so treat this as a placeholder. Building it has also been quite fun, since S&box allows for more crazy stuff than Garry's Mod does.

(Badly cropped GIF below)

![ACE Menu with a linked ammo crate and HUD](https://images.steamusercontent.com/ugc/15159657161081784973/4E7C100FB3CCB8BD28DE05402D749057D5E13402/?imw=637&imh=358&ima=fit&impolicy=Letterbox&imcolor=%23000000&letterbox=true)

> **Credit where it's due.** Every model, texture, sound and gameplay idea comes from ACE (Armored Combat Extended) and the ACE Project Team (MIT license). This project only brings them to S&box. It is not affiliated with or endorsed by the ACE Project Team.

## Feature status

Legend: ✅ works, 🟡 partial, ❌ not here yet.

| Feature | Status | Notes |
|---|---|---|
| Armor and ballistics | ✅ | ACE penetration, ricochet, spall and HE math; RHA armor on plain props; world penetration; player hits, including HE blast and fragment damage to players (ACE squishy math through stock Player.OnDamage). Material- and round-aware impact marks (engine surface decal plus procedural overlays for AP, APFSDS, HE, HEAT, HESH, ricochet, shrapnel and flesh), sparks, visible dim red-hot spall and HE shrapnel, raised penetration/spall caps, and sonic-crack / incoming-shell pass-by audio near the listener. |
| Guns | ✅ | 86 guns from ACE's data tables, gravity and drag ballistics, visible shells with real travel time (a penetrating shell keeps flying to later plates via a continuation replay), tracer and traceless rounds with a short warm tracer light and wide short glow halo, reload / ROF / heat, howitzer shoot and close animation. The 84mm AT4 uses its referenced rocket-launcher model (converted from GMod/HL2 base content) instead of the 380mm RW61 tube (2027-01-02). |
| Ammo crates | ✅ | Crate Config with X:Y:Z dimensions, capacity, per-round loadout sliders, allowed rounds, tracer toggle and missile guidance / fuse. Crates can be reconfigured in place with the tool (same crate and size, ammo fraction kept, incompatible guns unlinked) and cook off when their internal component is destroyed. |
| Missile racks | ✅ | 27 missile specs, crate-fed loading and launch. Missiles are mostly untested. |
| ACE Menu, Armor Properties and HUD | ✅ | ACE Menu and ACE Armor Properties tools, plus the HUD (ammo, round, heat, reload, linked state). HUD aim cards now also cover engines, gearboxes and fuel tanks (live status, links, RPM, throttle, fuel); engine cards show a color-coded fuel-type pill (Petrol amber, Diesel red, Electric cyan, Multifuel violet). The menu tree draws depth-colored guide lines (blue/amber/violet) per ancestor level, and Options has selectable Client and Server entries with editable controls in the detail pane (2027-01-02). |
| Wiring (Wirebox / Wiremod Port, Pips) | ✅ | Wirebox (BETA) and Wiremod Port inputs and outputs (either or both), Pips signals. Wired ACE parts keep their ACE models on clients with Wiremod Port (client visual guard fixed and verified two-client, 2026-12-30); HMG long-barrel bodygroups now survive the same sync (2027-01-02, stage `ace_hmg_barrel`). |
| AD3 dupes | ✅ | Duplicate and paste support through either Advanced Duplicator 3 build (roo's `3848112733` or A R II O N's newer `3859110213`; enable one at a time — their save folders are separate): crates keep ammo/capacity, guns/racks keep linked stores and fuse config, armor/internal health and mobility links survive; legacy pre-fix dupes are restored from their crate config. The new build was live-verified on 2027-01-02 (`ace_new_dupe`). |
| Explosives, cook-off and debris | ✅ | Timed cook-off and internal damage, plus ammo crate cook-off pops. A destroyed prop becomes a dark slag wreck that falls and settles under gravity, collides with the world only (props/players pass through, shots/tools ignore it) and phases out (colliders off before shrinking); flying debris comes from the explosion particles. |
| Vehicles and mobility | 🟡 | ACE engines (114), gearboxes (151) and **procedural** fuel tanks with real models, gapless looping engine sounds (radial 24L verified by audio capture), ACE Menu Mobility section, RMB linking using the models' real attachment nubs (inline gearboxes output front/back and take input on top; T5/flywheel output to the side; engines connect in front of their per-family driveshaft nub — inline/V flywheels at the rear, radial hub face, turbine side/end, rotary end), clear success/failure toasts and visible link ropes on those nubs (drivetrain links only; no fuel-tank rope), Wirebox/Wiremod Port inputs/outputs and internal health/explosions. Fuel tanks are configured like Crate Config (fuel type + X:Y:Z inches 5-250, capacity/mass from ACE's box formulas; LMB an existing tank to resize/retype it, keeping fill and unlinking engines on fuel-type change). Gearboxes now have **ACE Menu ratio sliders** (Gear 1..N / automatic reverse / Final drive; CVT Reverse, Min/Max target RPM and Final drive): **LMB** spawns the tuned gearbox, or updates an existing same-model gearbox in place, keeping links, health and Wirebox/Wiremod Port controls; wire **Gear / Gear Up / Gear Down / Clutch / Brake / CVT Ratio** still drive it and outputs `Ratio`, `Current Gear`, `Min Target RPM` and `Max Target RPM` follow the tune. **Click-to-edit values:** every numeric slider readout across the ACE sheets (gearbox ratios/reverse/final drive/CVT target RPM, fuel-tank and crate dimensions, fuse settings, crate loadout sliders, Armor Properties thickness/ductility) is a hitbox — click the number, type an exact value and press **Enter** (or click away) to apply; the slider handle and linked stats/readouts update. Manual entry is clamped to the control's range but not snapped to the drag step, so it can be finer than the slider (up to 6 decimals); an empty or invalid entry just closes without changing the value. See `docs/reports/ui-editable-readouts.md`. **Wheel drive axis (2026-12-31):** wheel drive now follows the linked wheel's rolling axle (snapped to the wheel's nearest local X/Y/Z axis from the engine/root lateral axis), so mirrored wheels spin the same way and a T-shaped differential or transaxial gearbox can be mounted stem-to-gearbox with wheels on its lateral outputs instead of rolling them about the chassis. Straight/T5 and flywheel/clutch gearboxes still output on +Y; mount those transverse with the wheel axles lateral. Engines stay off until a wire Active signal turns them on (dry tank clears Active; refuel needs a new signal). Wheel props linked in front of a gearbox output nub are driven like ACE's prop wheel link (torque turns the wheel prop, never the gearbox or engine body). **Wheel props must be plain physics props** — S&box's Wheel-tool wheel prefab (`WheelJoint`/`WheelEntity`) and Motor-tool hinge props (`HingeJoint`/`MotorEntity`) have their own drive and are rejected with a hint instead of silently pinning the engine; a plain wheel is driven about its rolling axle (its local axis nearest the engine/root lateral axis). Engine load follows ACE clutch-torque math: a small clutch behind a big engine slips and lets it rev against resistance — fit a larger clutch/gearbox (or a lower gear) to bog the engine down; if the engine stays at idle in gear, the linked wheel(s) are not turning (blocked/welded/jointed). Link state, ropes and engine/shift audio are mirrored to clients by a host link-sync RPC and a client audio system (host-authoritative; **single-editor smoke only, no two-client test yet**). Fuel tanks and engines link from their own model `input`/`driveshaft` anchors; gearbox→wheel links must sit in front of a real output nub instead of beside the gearbox. No crew seats/driver requirement, no built-in vehicle/HUD/test car, no tracked vehicles; ACE's legacy preset sizes are not shown in the menu. |
| Infantry weapons | ❌ | ACE's 41 SWEPs are not ported. |
| Round types | 🟡 | 13 of 23 (AP, APHE, HE, HEAT, HESH, APFSDS, HVAP, HP and more). 10 are missing. |
| Missile guidance and fuses | 🟡 | Dumb and IR guidance, Contact / Timed / Radio / Optical fuses. Most guidance types and some fuses are missing. |
| ACE Menu sections | 🟡 | Guns, Missiles, Ammo / Crate Config, Mobility (Engines / Gearboxes / Fuel Tanks) and Options are there. Options follows ACE's Client / Server tabs: Client has sound volume, lighting rendering and mobility rope links; Server has gunfire/damage/points-budget toggles, armor/health multipliers and spalling gate + multiplier. Remaining upstream Server settings (debris, wind, recoil, legality, protection) and the Client tinnitus/dupe-remount entries are not implemented. Explosives, Sensors, Tools, Crew and Extras sections are missing. Every ACE prop also gets the stock-style right-click Collisions (Prop / World Collisions) submenu. |
| 3D model preview | ❌ | Not implemented. |
| Radar / RWR HUD | ❌ | Not implemented. |
| Server config, permissions and legality | 🟡 | Partial. |
| Gun spread | ✅ | ACE gun-class dispersion cone applied to ACE Menu guns (biased random spread, like ACE). |
| E2 / Starfall | ❌ | Not supported by ACE (decision #2). Use native Pips and the wiremod of your choice (Wirebox BETA or Wiremod Port). |

The full subsystem matrix and gap list is in [docs/parity-status.md](docs/parity-status.md). Test evidence and screenshots are in [docs/reports/](docs/reports/).

## Known limits

- Shots resolve at first impact: multi-plate penetration, APHE fuse travel and HEAT slug flight are applied when the shell arrives. The shell's continuation to later plates and their impact marks are replayed afterward as a visual catch-up; HE detonations and hitscan shots have no replay.
- Client shell visuals are predicted from synced data. Continuation replay sync and two-client HUD/tracer sync are not verified with two clients yet. The client first-impact look still lacks the host's resolved flags (so ricochet/kill/penetration details can differ on clients), and the client-side self-shot ragdoll blacklist is only covered by a camera-proximity guard; host/local self-shots are verified by `AceSelfShotProbe`.
- Impact marks combine real engine surface decal prefabs (cloned from `/prefabs/surface/*-bullet-decal.prefab`: dirt, concrete/default, metal, wood, flesh and others) with procedural overlays selected by round archetype and surface family. HE is a blast mark with no central penetration hole (on metal/props its soot is one medium-grey patch, not a large black ring), HESH is a broad cracked scab, HEAT is a small jet hole plus spall star, APFSDS is a pin hole with fin slivers, kinetic AP is a tight ragged hole, ricochet is a scrape, and player/remote-flesh hits get a blood decal only; armor/metal hits skip the hole-bearing decal for HE/HESH/ricochet. Decal clones are parented under the mark so they follow moving props and are destroyed with the mark at the live cap, lifetime or clear. Marks and shrapnel shards are local-only visuals; spall and HE shards do not damage.
- Full-auto impact load is bounded: same-spot impacts within 0.3 s coalesce into one mark, real engine decals are budgeted (96 concurrent), overlay detail scales with caliber, and the live cap is enforced in O(N). A 20 mm HE mark builds about 21 primitive renderers instead of the full 51 of a 155 mm blast. High-RPM guns (under 0.09 s fire interval) use a streak-only projectile visual (no shell mesh, glow trail or point light), concurrent projectile visuals are capped, and the shell visual starts one frame into flight so it does not strobe at the muzzle.
- Options: server settings stay host-local, unsynced and reset when the session ends; client settings are local-only and also reset on restart. Only the wired subset above is exposed (no debris/legality/protection settings yet). The 84mm AT4 mesh and texture are converted from GMod/HL2 base-game content, not from ACE, and the mesh is the stock rocket launcher rather than a custom AT4; see CREDITS.md.
- NPCs and other `IDamageable` engine entities take ACE round and HE damage (direct hits also after penetration, spall, blast and fragments) with attacker/weapon attribution for kill credit. Players keep their own squishy path.
- Local-player hits leave no ring or mark in front of the camera (the damage still applies: there is no shooter protection for rounds or HE), and the host resolver owns first-impact FX so it cannot race the player's death state; client visuals suppress hits near the local eye and the resolver tallies a suppressed-hit counter. See [docs/reports/impact-fx-v2.md](docs/reports/impact-fx-v2.md) and the design drafts plus implementation roadmap in [docs/reports/drafts/impact/](docs/reports/drafts/impact/) (offline previews; the preview backing plates are test scaffolding and never ship).
- HE blasts and fragments hurt players through ACE's squishy math and stock Player.OnDamage (health, flat armour, PvP, godmode, spawn protection, death and knockback). Spall fragments still do not damage players.
- Pass-by sonic cracks and incoming-shell whistles are verified by tracker state and sound playback handles, not by ear; there is no occlusion or speed-of-sound delay.
- A few missile rack models fall back to a cube.
- Some guns have wrong animations or texture/model mistakes.
- Mobility networking (host→client link mirror, client ropes, client engine-shift audio, synced gearbox tune/CVT wire outputs) is verified by single-editor smoke checks only — no real two-client run for those yet. Wired ACE parts (engines, gearboxes, fuel tanks, guns, crates, racks, explosives) rendering their ACE models on a client with Wiremod Port are verified two-client (2026-12-30); see docs/reports/workshop-comments-2026-12-30.md. Client missile motor audio and client tank-explosion FX are not replicated.
- Numeric readouts accept typed manual values (up to 6 decimals, clamped to range, not snapped to the drag step); press Enter or click away to apply — Escape is not a separate cancel (empty/invalid input leaves the value unchanged). Typed values still pass through each control's own rules, so crate loadout converters may clamp a value back to a legal one; the readout/handle update to the actual value. HE filler distribution is typed as the second share percent (e.g. `30` → `70/30`).
- Gearbox sliders cover ratios/reverse/final drive and CVT target RPM; ACE Menu automatic shift-point sliders (shift speed/unit dropdown/generator), the CVT "Invert Final drive" button and changing a gearbox's gear count are not ported yet. In-place update requires the same model, and gearbox updates are host-authoritative. Direction QA: linear/transaxial output front/back; straight/T5 and flywheel/clutch output +Y (parallel to the torque axis), so mount those transverse; all families drive forward/reverse correctly when mounted for their axis (`docs/reports/mobility.md` §2.4, `mobility_gearbox_direction.log`). Since the 2026-12-31 wheel-axle fix, a T-shaped differential or transaxial gearbox mounted stem-to-gearbox drives the wheels about their lateral rolling axle (§2.5); remaining: 90° local-axis snap (no per-wheel override), `WheelSide` still local-Y for left/right clutch/brake and DoubleDiff steering, reaction applied to the gearbox body rather than physical parent, test rig uses cube wheels on hinges not real suspension, and no two-client wheel-torque run.
- S&box caps rigidbody angular velocity at 39.27 rad/s (2250°/s), so linked wheel props max out around 375 rpm shaft speed no matter the gearing.
- S&box's Wheel tool (`WheelJoint`/`WheelEntity`) and Motor tool (`HingeJoint`/`MotorEntity`) are their own vehicle systems; ACE gearboxes only drive plain props and reject linking those tool-driven parts. If a plain linked wheel is blocked, or its rolling axle doesn't match the wheel's nearest local X/Y/Z axis to the drivetrain lateral axis, or it is welded/held by a joint, it won't spin and the engine will idle-pin at full throttle; nothing is broken in the engine/gearbox then.
- Some effects, sounds and animations are placeholders and explosions are still an approximation of ACE's (ACE's own explosion particles are Source `.pcf` files that cannot be converted).

Expect bugs, missing content and rough edges. This is an early build.

## Install and play

### Requirements

- **S&box** (official Sandbox, app `590830`). The addon is engine-side `.csx` scripts.
- **Wirebox (BETA)** or **Wiremod Port** for wiring (both optional in code; ACE supports either or both, and also exposes native Pips signals). The Workshop page lists Wiremod Port as a required item; wired ACE parts keep their ACE models on clients after the 2026-12-30 guard fix.
- **A duplicator is optional; either Advanced Duplicator 3 build works** (ACE needs no adapter for either): [roo's `3848112733`](https://steamcommunity.com/sharedfiles/filedetails/?id=3848112733) saves to `advdupe3/`, [A R II O N's newer `3859110213`](https://steamcommunity.com/sharedfiles/filedetails/?id=3859110213) saves to `advdupe/` and lists SliceTool + Make Spherical as required items. Enable only one duplicator at a time: both declare the global script class `AdvDupeFile`, and their saves are not interchangeable.

### Getting started

```sh
git clone https://github.com/ARTHURMURILO/sbox-ace.git
```

1. Open `packages/ace/ace.sbproj` in the S&box editor (add or open a local project).
2. Let it compile the converted models and materials on first open. The repo ships several hundred MB of Source-converted assets; `.sbox/` is local cache and is git-ignored.
3. Press **Play**. The startup scene is `testing_scene`.
4. In game, open the spawn menu (Q), then **Tools**, **Building**, **ACE Menu**.

### Quick controls

- **ACE Menu:** pick a gun in the tree and **LMB** to spawn it; pick a missile to spawn its rack; pick **Ammo**, then a round, to open **Crate Config** (dimensions, allowed weapon, loadout sliders, tracer toggle, missile guidance / fuse) and **LMB** to spawn the crate.
- **Link:** with ACE Menu, **RMB** a crate or gun/rack to select it, then **RMB** the other side to link. Hold **E** while clicking the second entity to unlink, and **R** clears the selection.
- **Mobility:** pick Engines / Gearboxes / Fuel Tanks in the ACE Menu tree and **LMB** to spawn, then RMB-link engine ↔ gearbox/fuel tank and gearbox ↔ wheel prop at the model nubs (gearbox input on top/side; wheel in front of an output nub). **Gearbox tune:** selecting a gearbox shows ratio sliders below its stats — each gear ratio (gear 4 is reverse on manual 4-speed), automatic reverse, final drive; CVT gets reverse, min/max target RPM and final drive. Drag a slider, **or click its number and type a value** (Enter/click away applies; the handle follows), then **LMB** to spawn the gearbox with that tune, or **LMB** an existing gearbox of the same model to update its ratios in place (it must use the same model; links, health and Wirebox/Wiremod controls stay). Engines need a linked fuel tank plus a wire **Active** signal to start; wire **Throttle** controls revs. Gearboxes take wire **Gear** (manual 0 = neutral, 1..N; automatic 0 neutral / 1 forward / 2 reverse), **Gear Up/Down**, **Clutch**, **Brake**, **CVT Ratio**, **Hold Gear** and **Shift Speed Scale**; outputs include **Ratio**, **Current Gear** and the tuned **Min/Max Target RPM**. **Mounting:** wheel torque follows the wheel's rolling axle (snapped to its local axis nearest the engine/root lateral axis), so T-shaped differentials and transaxial gearboxes can be mounted stem-to-gearbox with wheels on their lateral outputs; straight/T5 and clutch gearboxes output on +Y, so mount those transverse. **Wheels must be plain physics props** (e.g. a tire prop), not S&box's Wheel-tool wheel prefab or Motor-tool hinge props — those are rejected with a hint because they have their own joints/drive; keep each wheel's rolling axle lateral and weld engine/gearbox to your chassis if you want it to stay put.
- **Fire:** guns and racks are driven by **Wirebox** or **Wiremod Port** (for example, wire a Button to the gun's `Fire` input; `Reload` tops up from the linked crate) or by Pips signals. Shells fly visibly and resolve on arrival.
- **Armor:** the **ACE Armor Properties** tool. **LMB** applies material, thickness and ductility to the aimed prop, **RMB** reads its settings, and **R** cycles material.
- **Options:** open the **Options** folder in the ACE Menu tree, select **Client** or **Server**, and use the checkbox/slider controls in the lower pane (same select-then-edit flow as Ammo). Client settings (sound volume, lighting, rope links) are local to you; Server settings are editable on the host only and apply live.

### Multiplayer

S&box handles multiplayer addon delivery itself:

- A host that runs the **ACE Workshop addon** (subscribed and enabled) advertises it to joining clients; the engine installs and mounts it for them automatically. Clients do not need to pre-install ACE, and a client's own Addons toggles are not used when joining a server.
- Clients always receive ACE's **scripts** through the host's code archive, so ACE code runs even when the client has no ACE addon; its models and UI then fail to load and S&box/ACE fall back to placeholder geometry. That is why the host must be running the ACE Workshop addon, not only the local project. When hosting from the GitHub/editor project, also subscribe to ACE and enable it in Sandbox > Addons before hosting. Dedicated servers must list ACE (and Wiremod Port if used) in `config/workshop.json` or `+host_workshop_collection` so the server installs and advertises it.
- If a client sees placeholder/error geometry in a normal host session, check that the client's ACE Workshop copy is current (mobility models were added on 23 Dec) and rejoin; the two-client investigation and evidence are in `docs/reports/workshop-comments-2026-12-30.md`.
- Wired ACE parts (engines, gearboxes, fuel tanks, guns, crates, missile racks, explosives) render their ACE model rather than Wiremod Port's part box on clients since the 2026-12-30 visual-guard fix. The previously reported grey-beige boxes were caused by that client-only guard bug, not by missing Workshop assets.

## Suggested addons

- [Advanced Duplicator 3 (roo)](https://steamcommunity.com/sharedfiles/filedetails/?id=3848112733): classic build; saves in `advdupe3/` (keeps existing `.dupe.json` files loadable).
- [Advanced Duplicator 3 (A R II O N)](https://steamcommunity.com/sharedfiles/filedetails/?id=3859110213): newer, actively updated BETA build with its own dupe window, free-shape zone and share codes; saves in `advdupe/`. Its page lists SliceTool and Make Spherical as required items. Enable only one Advanced Duplicator 3 at a time; see `docs/reports/duplicator-ad3-2027-01-02.md`.
- [Building Tools](https://steamcommunity.com/sharedfiles/filedetails/?id=3856952480): the building toolchain standard for this project.
- [Wirebox (BETA)](https://steamcommunity.com/sharedfiles/filedetails/?id=3845705274) by Marc, or [Wiremod Port](https://steamcommunity.com/sharedfiles/filedetails/?id=3856907985) by Dedlike: either one wires guns, crates, racks and explosives. If both are installed ACE wires with both and warns once.

## Development

Addon code is `.csx` script assets under `packages/ace/Assets/`; probes and self-tests live only in `packages/ace/Assets/tests/` and must not be referenced by runtime code. Working rules are in [AGENTS.md](AGENTS.md), script runtime limits and the editor harness are in [docs/dev-loop.md](docs/dev-loop.md), scope decisions are in [docs/decisions.md](docs/decisions.md), and the full status matrix is in [docs/parity-status.md](docs/parity-status.md). Workshop release notes and page copy are in [docs/workshop/](docs/workshop/).

Offline checks (they need a .NET 9 SDK; set `DOTNET` if `dotnet` is not on `PATH`):

```sh
tests/damage/run.sh                 # C# damage golden suite
tools/golden-compare/guns/run.sh    # generated gun data golden checks
tools/golden-compare/points/run.sh  # points / legality golden checks
python3 tools/lua-extract/verify.py # structural checks on extracted fixtures
```

The asset pipeline self-test also needs the read-only ACE reference checkout at `../ArmoredCombatExtended`:

```sh
python3 tools/asset-pipeline/selftest.py --ace-root ../ArmoredCombatExtended
```

Repository layout:

- `packages/ace/`: the S&box addon project. `Assets/ace/` holds runtime scripts (core, damage, combat, ui, data, compat), `Assets/tests/` holds test-only probes, and `Assets/models`, `materials` and `sounds` hold converted ACE assets.
- `docs/`: contracts, decisions, dev-loop notes, parity status, reports, logs, screenshots and Workshop notes.
- `tools/` and `tests/`: asset pipeline, data generators, golden checks, Lua extractor, dev harness, fixtures and integration stages.
- `assets-src/`: asset manifests, provenance, renders and evidence.

## Credits

### ACE (Armored Combat Extended)

All models, textures, sounds and gameplay ideas/designs are from **ACE (Armored Combat Extended)** for Garry's Mod, originally by Mr Marty and now maintained by the ACE Project Team. ACE is MIT-licensed.

- Upstream: [ACE-Project-Team/ArmoredCombatExtended](https://github.com/ACE-Project-Team/ArmoredCombatExtended)
- Website: [acegmod.com](https://acegmod.com)
- Steam Workshop: [Armored Combat Extended](https://steamcommunity.com/sharedfiles/filedetails/?id=3282568819)

Workshop art: the ACE Workshop icon, with UNOFFICIAL and EARLY ALPHA labels added.

Wirebox (BETA) by Marc.

S&box Sandbox by Facepunch Studios. S&box is a trademark of Facepunch Studios; Garry's Mod and Half-Life are trademarks of Valve Corporation.

This is an unofficial fan port and is not affiliated with or endorsed by the ACE Project Team or Facepunch Studios.

### License

- **Port code:** MIT. See [LICENSE](LICENSE).
- **Upstream ACE assets and design:** MIT, copyright 2022 Mr Marty. Full notices and asset provenance notes are in [CREDITS.md](CREDITS.md).

Source, roadmap and full status: [ARTHURMURILO/sbox-ace](https://github.com/ARTHURMURILO/sbox-ace).

---

*For transparency: this port was built with AI coding help. That is another reason to want an official ACE version, since the ACE team could do it much better.*
