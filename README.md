# sbox-ace

**ACE (Armored Combat Extended), ported to S&box.**

An unofficial port of [ACE (Armored Combat Extended)](https://github.com/ACE-Project-Team/ArmoredCombatExtended),
the Garry's Mod armor, ballistics and ordnance framework, to **official S&box Sandbox**.
ACE's combat core is being rebuilt as an S&box addon written in `.csx` script assets:
armor and penetration math, guns, ammunition and crates, missiles and racks, sensors,
wiring, and the ACE Menu / HUD.

![ACE Menu with a linked ammo crate and HUD](docs/reports/screenshots/ui_hud_large_ammo.png)

> **Credit where it's due.** This is a fan port. Every model, texture, sound and the
> gameplay design in this repository comes from **ACE (Armored Combat Extended)** and its
> contributors. See [Credits](#credits). We only bring the ideas and assets to S&box.

---

## Status (17 December 2026)

Live-tested on S&box Sandbox builds `26.12.15b` to `26.12.17` (the editor updated to
`26.12.17` on 2026-12-17). Still a work in progress; not yet published to the Workshop or
asset.party.

### Working today

- **Armor & ballistics:** ACE's penetration / ricochet / spall / HE math ported to C#
  (65,988 golden checks); 13 of 23 round types (AP, APHE, HE, HEAT, HEAT-FS, APFSDS, APDS,
  HESH, HP, …); passive RHA armor on plain props; world/map penetration; player direct-hit
  damage.
- **Guns:** 86 guns across 16 classes from ACE's data; ACE Menu spawn with packaged models;
  gravity + ACE quadratic drag flight built in; **visible shell travel** (the round's own
  shell model flies the trajectory and impact/explosion resolves when it arrives; the
  full-path arc line is now DebugDraw-only, off by default); **tracer / traceless**
  rounds (tracer adds a warm glow streak); reload/ROF/heat; howitzer shoot → close animation; 84 mm AT4 → `rw61` fallback.
- **Ammo crates:** procedural X:Y:Z **Crate Config** with ACE capacity formula, per-round
  allowed lists, 1:1 per-round loadout sliders (propellant / projectile / filler), tracer
  toggle, missile guidance/fuse; crates too small for the round now spawn with **zero
  rounds** (ACE behaviour); linking/unlinking with loadout adoption.
- **Missiles & racks:** 27 specs, empty racks with capacity, crate-fed loading/launching,
  Dumb + IR guidance, Contact/Timed/Radio/Optical fuses, rack wiring.
- **Ordnance & damage:** `AceExplosive` (timed cook-off), internal critical damage, burning
  DoT, kill debris and ceramic shatter.
- **Sensors & EW:** search radar, tracking radar, IRST, sonar, ECM, RWR.
- **Wiring & persistence:** Wirebox (BETA) adapters: gun `Fire`/`Reload`/`Unload` + 10
  outputs, crate, rack, explosive; Pips signals; AD3 dupe/paste; two-client state and wired
  sync live PASS (on the earlier gun ammo/charge surfaces).
- **UI:** **ACE Menu** (stock S&box-styled tree: Guns, Missiles, Ammo / Crate Config; dark +
  light themes; slow 0.4× scroll), **ACE Armor Properties**, and the HUD (ammo/round/heat/
  reload, direct-feed vs magazine layouts, link outlines + toolgun beam, hover armor card).
- **Core:** ACE world/entity/tags/contraption graph, spawner, points, server config; ACE
  Menu applies ROF/reload/heat feel and links crates to guns/racks.

More screenshots: [Crate Config](docs/reports/screenshots/ui_armory_crate_config.png) ·
[tracer toggle](docs/reports/screenshots/ui_crate_tracer_toggle_on.png) ·
[too-small crate warning](docs/reports/screenshots/ui_crate_warning_zero_rounds.png)

### Verified

| Check | Result |
|---|---|
| Damage golden suite | 65,988 checks / 0 failures |
| Gun data golden suite | 5,168 checks / 0 failures (86 guns, 16 classes) |
| Points golden suite | 200 checks / 0 failures |
| Lua fixture verification / asset-pipeline self-test | PASS |
| Live probes (`AceCombatProbe`, `AceContraptionSelfTest`, `AceProjectileTravelProbe`, `AceLinkingProbe`, `AceWireGunProbe`, `AceWireCrateProbe`, `AceVisualsProbe`, `AceAmmoProbe`, …) | PASS (see `docs/reports/`) |
| Two-client wired sync (`it_wire_ace_probe`) | host PASS + client PASS |

Evidence lives in [docs/reports/](docs/reports/) and
[assets-src/evidence/](assets-src/evidence/). The full subsystem matrix and gap list is
[docs/parity-status.md](docs/parity-status.md); the latest change report is
"Pass 6" in [docs/reports/playable-combat.md](docs/reports/playable-combat.md).

### Known limits

- Resolution is at **first impact**: multi-plate penetration, APHE fuse travel and
  HEAT/THEAT slug flight are applied when the shell arrives, not separately animated.
- Tracer colour does not follow crate colour; client shell visuals are predicted from
  synced metadata (not network entities); two-client tracer/HUD visibility is not
  live-verified.
- Still partial: 10 of 23 round types, 14 of 16 missile guidance types and 3 fuse modes,
  ammo-crate round-robin loading and refill area, remaining explosives/mines,
  sensors/radar HUD, server config/permissions/legality, sounds/particles/animation
  playback, collision/hitboxes/LOD and some external materials.
- ACE Menu still misses the Explosives / Mobility / Sensors / Tools / Crew / Extras /
  Options sections and the 3D model preview.
- The 41 ACE infantry weapons (`weapon_ace_*`) are not ported.
- **Mobility** (engines, gearboxes, fuel, wheels/tracks, crew seats) is deferred by design.
- **Multiplayer:** S&box mirrors scripts to clients joining an editor session, but not the
  addon's assets. Without the project installed, a friend sees the ACE menu code with
  **no styles** (one character per line) and missing models. See [Multiplayer](#multiplayer).
- No Workshop / asset.party release yet. An Early Alpha release project and page copy are prepared in [docs/workshop/](docs/workshop/).

## Roadmap

### V1: combat parity

1. **Assets**: finish packaging: missing external materials, collision/hitboxes/LOD,
   remaining sounds/particles and animation playback.
2. **Packaging & release**: build and publish the addon to asset.party / Workshop so
   friends can join by subscribing instead of cloning the project.
3. **Round families**: remaining 10 round types; HEAT ground-penetration case; HE
   blast/spall affecting players and NPCs/vehicles.
4. **ACE Menu & HUD**: remaining tree sections, 3D spinning model preview, radar/RWR/crew
   HUD panels.
5. **Ammo crates**: one-round round-robin loading, refill area, legacy row cleanup.
6. **Missiles & ordnance**: remaining guidance/fuse types, rack mountpoints and
   multi-launch, flare/countermeasures; remaining explosives, mines, smoke/flares/bombs.
7. **Sensors & EW**: missing heat/wind/g-force/optical-computer entities and radar models;
   radar/RWR HUD.
8. **Config & permissions**: remaining `AceServerConfig` modifiers, spalling/push/legality,
   inspect/change surface.
9. **Regression & two-client sweep**: full probe/integration pass, two-client checks for
   HUD, tracer visuals, crate `Active` and the new wire ports.

### Later

- ACE's 41 infantry weapons (`weapon_ace_*`): firearms, launchers, deployables, mine
  detector, torch.
- Mobility: engines, gearboxes, fuel tank, wheels/tracks, crew seats and vehicle
  integration (the core is designed for it, but it is out of V1).
- GMod ACE dupe-data import (plain AD3 dupe support already works).

### Out of scope for now

- E2 / Starfall: use native Pips + Wirebox (Wiremod's S&box addon handles E2).
- Rebuilding building tools: adopt the Workshop addons **Building Tools** (`3856952480`)
  and **Datum** (`3856840668`), as decided in [docs/decisions.md](docs/decisions.md).

## Install & play

### Requirements

- **S&box** (official Sandbox, app `590830`; tested on Linux with builds `26.12.15b` to
  `26.12.17`). The addon is engine-side `.csx` scripts; `Code/` is not used.
- Optional / recommended Workshop addons used in testing: **Wirebox (BETA)**
  `3845705274`, **Advanced Duplicator 3** `3848112733`, **Building Tools** `3856952480`,
  **Datum** `3856840668`.
- For development only: .NET 9 SDK (`DOTNET=...`), Python 3, `luajit`, Linux for the
  editor harness.

### Getting started

```sh
git clone https://github.com/ARTHURMURILO/sbox-ace.git
```

1. Open `packages/ace/ace.sbproj` in the S&box editor (add / open local project).
2. Let it compile the converted models/materials on first open. The repo ships roughly
   500 MB of Source-converted assets; `.sbox/` is local cache and is git-ignored.
3. Press **Play**; the project's startup scene is `testing_scene`.
4. In game, open the spawn menu (`Q`) → **Tools** → Building → **ACE Menu**.

### Quick controls

- **ACE Menu**: pick a gun in the tree and **LMB** to spawn it; pick a missile to spawn
  its rack; pick **Ammo → a round** to open **Crate Config** (dimensions, allowed weapon,
  loadout sliders, tracer toggle, missile guidance/fuse) and **LMB** to spawn the crate.
- **Link**: with ACE Menu, **RMB** a crate or gun/rack to select it, then **RMB** the
  other side to link; hold **E** while clicking the second entity to unlink; **R** clears
  the selection.
- **Fire**: guns and racks are driven by **Wirebox** (e.g. wire a Button to the gun's
  `Fire` input; `Reload` tops up from the linked crate) or Pips signals. Shells fly visibly
  and resolve on arrival.
- **Armor**: **ACE Armor Properties** tool: **LMB** applies material/thickness/ductility
  to the aimed prop, **RMB** reads its settings, **R** cycles material.

### Multiplayer

S&box mirrors **scripts** to clients joining an editor-hosted session, but **assets
(SCSS, models, textures, sounds) come from the installed project/addon**. A friend who
only joins your session without the project gets the ACE Menu code with no stylesheet
(text collapses into one-letter-per-line columns) and missing models. Until the addon is
published to the Workshop, have them clone this repo and open `packages/ace/ace.sbproj`
on their machine first, then join. Host and client should run the same project state.

## Repository layout

```
packages/ace/                    the S&box addon project (ace.sbproj)
  Assets/ace/core/               entity/world/tags/toolkit, config, contraption, points,
                                 spawn, ammo loadout, visuals, audio
  Assets/ace/damage/             pure damage/armor/ballistics/missile/sensor models
                                 plus generated data tables
  Assets/ace/combat/             AceArmor, AceGun, ammo crates, missiles/racks, sensors,
                                 EW, debris/effects, generated crate/missile tables
  Assets/ace/ui/                 ACE Menu, ACE Armor Properties, HUD, SCSS themes
  Assets/ace/data/               generated gun database tables
  Assets/ace/compat/wirebox/     Wirebox signal adapters
  Assets/models/, materials/, sounds/   converted ACE assets
  Assets/tests/                  all probes, self-tests and test entities (test-only)
  Assets/scenes/                 testing_scene.scene
docs/                            contracts, decisions, dev-loop, parity status, reports,
                                 logs and screenshots
assets-src/                      asset manifests/provenance, renders, evidence
tools/                           asset pipeline, data generators, golden checks,
                                 lua extractor, dev harness
tests/                           damage golden runner, fixtures, integration stages
```

## Development

Addon code is `.csx` script assets under `packages/ace/Assets/`; probes and self-tests
live only under `packages/ace/Assets/tests/` and must not be referenced by runtime code.
Read [AGENTS.md](AGENTS.md) (working rules), [docs/dev-loop.md](docs/dev-loop.md) (S&box
script limits, editor harness) and [docs/decisions.md](docs/decisions.md) (scope decisions)
before changing things. This port is developed with AI coding agents under human
direction; `docs/` keeps the working notes and evidence trail.

### Offline tests

```sh
tests/damage/run.sh                              # C# damage golden suite
tools/golden-compare/guns/run.sh                 # generated gun data golden checks
tools/golden-compare/points/run.sh               # points/legality golden checks
python3 tools/lua-extract/verify.py              # structural checks on extracted fixtures
python3 tools/asset-pipeline/selftest.py --ace-root ../ArmoredCombatExtended
```

The golden suites use the committed fixtures and need only a .NET 9 SDK (set `DOTNET`
if `dotnet` is not on `PATH`). Regenerating fixtures and the asset self-test expect the
read-only ACE reference checkout at `../ArmoredCombatExtended`
([ACE-Project-Team/ArmoredCombatExtended](https://github.com/ACE-Project-Team/ArmoredCombatExtended)).

### Live S&box runs

The live harness drives the S&box editor through its local MCP bridge on Linux:

```sh
tools/dev/probe-run packages/ace --probe AceCombatProbe --wait 2 --shot /tmp/ace.png
tools/dev/editor-ctl status packages/ace
```

See [tools/dev/README.md](tools/dev/README.md) and [docs/dev-loop.md](docs/dev-loop.md).
`tools/dev/sbox-cli` / `sbox-editor` auto-discover the S&box install; set `SBOX_ENGINE`
to override. Do not save a scene while play is active, and never commit runtime test props
or scene changes.

## Credits

### ACE (Armored Combat Extended)

All models, textures, sounds and gameplay ideas/designs are from **ACE (Armored Combat
Extended)** for Garry's Mod, originally by Mr Marty and now maintained by the
[ACE Project Team](https://github.com/ACE-Project-Team/ArmoredCombatExtended)
([acegmod.com](https://acegmod.com),
[Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3282568819)).
ACE is the successor to ACF-2; [ACF-3](https://github.com/ACF-Team/ACF-3) shares the same
lineage and was used for provenance comparison. ACE is MIT-licensed (© 2022 Mr Marty);
per-model/material/sound provenance is recorded in `assets-src/manifests/`.

This is an unofficial fan port and is **not** affiliated with or endorsed by the ACE
Project Team or Facepunch Studios. S&box is a trademark of Facepunch Studios; Garry's Mod
and Half-Life are trademarks of Valve Corporation.

### Ecosystem addons (not bundled)

[Wirebox (BETA)](https://steamcommunity.com/sharedfiles/filedetails/?id=3845705274) by
Marc (Apache-2.0), [Advanced Duplicator 3](https://steamcommunity.com/sharedfiles/filedetails/?id=3848112733),
[Building Tools](https://steamcommunity.com/sharedfiles/filedetails/?id=3856952480),
[Datum](https://steamcommunity.com/sharedfiles/filedetails/?id=3856840668), and S&box's
own Sandbox tools. ACE adapters integrate with them; their code is not redistributed here.

### License

- **Port code:** MIT. See [LICENSE](LICENSE).
- **Upstream ACE assets and design:** MIT © 2022 Mr Marty. Full notices and asset
  provenance notes are in [CREDITS.md](CREDITS.md).
