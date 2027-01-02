# Playtest fixes (2027-01-02): caliber labels, mobility HUD cards, 84mm model, HMG long barrel with Wiremod Port, Crate Config filler length, Options Client/Server, tree guide lines

Date: 2027-01-02. Engine: 26.12.26. Base: `8bc5cbd` (`stable`). Status: all seven
user-reported playtest issues fixed and verified; issues 6-7 were the lower-priority
follow-ups requested during the same session. A same-day polish pass added the
color-coded fuel pill, trimmed the mobility card sub-lines, and colored the tree
guide lines by nesting depth.

Evidence (all under `docs/reports/logs/` unless noted):

- Issue 1 + 5: `ace_crate_config_probe.log`
- Issue 2: `ace_mobility_hud_probe.log`; screenshots
  `screenshots/mobility_hud_fuel_pills.png`
- Issue 3: `ace_visuals_probe_rocket.log` (final rerun on current code)
- Issue 4: `ace_hmg_barrel_before.log` (pre-fix control), `ace_hmg_barrel_pass.log`
- Issue 6 + 7: `ace_client_options_probe.log`, `options_menu_ui_2027-01-02.log`;
  screenshots `screenshots/options_menu_client.png`,
  `screenshots/options_menu_server.png`, `screenshots/options_menu_mobility_tree.png`,
  `screenshots/options_menu_missiles_tree.png`;
  `mobility_hud_tree_followup_2027-01-02.log`

## Summary

| # | User report | Root cause | Fix |
|---|---|---|---|
| 1 | Autocannon calibre list showed bare `25 mm` beside `20 mm · Autocannon` | Suffix added only to calibres that repeated in the category | If a category has any repeated displayed calibre, every entry in that category gets `· Short weapon name` |
| 2 | No ACE hover card when looking at engines, gearboxes or fuel tanks | `AceHud` aim detection only knew guns, crates and racks | Added engine/gearbox/fuel-tank detection, live signatures and full aim cards; engine card shows a color-coded fuel-type pill and trimmed sub-lines |
| 3 | 84mm AT4 rendered as the giant 380mm RW61 tube | Upstream path `models/weapons/w_rocket_launcher.mdl` was missing from ACE; `AceVisuals` mapped it to `rw61` | Packaged the GMod/HL2 rocket-launcher model + texture as `w_rocket_launcher.vmdl`; removed the RW61 fallback map |
| 4 | HMG long-barrel normal variants flashed the long barrel then collapsed to short/invisible with Wiremod Port | Re-assigning `ModelRenderer.Model` after Wiremod's part-box sync resets bodygroups to 0; the guard restored the model but not bodygroup 2 = 4 | `WmAceVisualGuard` captures and restores the renderer bodygroup mask with the model |
| 5 | Dragging HE filler snapped missile Projectile length back to 161 cm (RW61 RA) | Stale `RefreshLoadout` stopgap clobbered `_tool.ProjLengthCm` to `spec.LengthCm` while the row still showed the converted length | Removed the clamp; physical crate packing already handles fit. Audited all 95 explosive-round missiles |
| 6 | Options tree was a list of raw ON/OFF buttons instead of ACE's Client / Server entries | Old port listed settings directly as tree rows | Tree now has `Options > Client` and `Options > Server`; selecting either fills the detail pane with grouped checkboxes/sliders. Added the missing client-side options |
| 7 | Nested tree rows/dropdowns had weak contrast; Mobility > Fuel Tanks did not read as part of Mobility | Only indentation separated nested levels (10 px/level) | 14 px indent and bright vertical guide lines in the gutter for every ancestor level, colored by nesting depth (blue/amber/violet); applies to the whole tree |

## Issue 1 — 25 mm Autocannon calibre label

`AceWeaponCatalog.CaliberOptionLabels` used to suffix a weapon name only when that
specific displayed calibre occurred more than once in the category. In the
Autocannon category only some calibres repeat (20 mm and 30 mm), so 25mmAC and
50mmAC stayed bare while neighbours read `20 mm · Autocannon`, producing a
mixed list like `20 mm · Autocannon | 25 mm | 30 mm · Autocannon`.

The rule is now category-wide: if at least one displayed calibre repeats in the
category, every option gets `" · " + ShortWeaponName`; if every calibre is unique,
all options stay bare (e.g. calibres with no duplicates). The full Autocannon/AP
list now reads:

`20 mm · Autocannon | 20 mm · Heavy Autocannon | 25 mm · Light Autocannon | 30 mm · Heavy Autocannon | 30 mm · Autocannon | 40 mm · Autocannon | 40 mm · Heavy Autocannon | 50 mm · Autocannon`

`AceCrateConfigProbe` walks every category/round pair the Crate Config UI can
build (170 pairs) and checks that no list mixes bare and suffixed labels; it also
prints the Autocannon list above. PASS in `ace_crate_config_probe.log`.

## Issue 2 — Mobility hover cards

The HUD aim trace now falls through to `AceEngineComponent`, `AceGearboxComponent`
and `AceFuelTankComponent` after checking gun/crate/rack, using the existing
200 ms hover dwell and card fade. Each card reuses the ace HUD card chrome and
polls a quantized signature so live values update without rebuilding every frame.

- **Engine:** title = spec name (e.g. `2.0L Rotary`); badge
  `RUNNING` / `STALLED` / `NO FUEL` / `OFF` / `DESTROYED`; sub =
  `heat N °C · hp N% · N tank · N gearbox`; big = flywheel RPM; right pill =
  fuel type (`Petrol` / `Diesel` / `Electric` / `Multifuel`), color-coded in
  `ace_hud.scss`; stats `Torque Nm`, `Power kW`, `Fuel use L/min`; bar labelled
  **Throttle**.
- **Gearbox:** title = spec name; badge `GEAR n` / `NEUTRAL` / `REVERSE` /
  `DESTROYED`; sub = `Manual`/`Automatic`/`CVT` · `N engine` · `N output` ·
  `hp N%`; big = `InputRpm` with unit `input RPM`; stats `Gear`, `Ratio`,
  `Torque`; no bar.
- **Fuel tank:** title `Petrol Fuel Tank` / `Li-Ion Battery` (or the configured
  fuel type); badge `FULL` / percentage / `LOW` / `EMPTY` / `DESTROYED`; sub =
  `L × W × H in` · `N engine`; big = `fuel / capacity` with unit `L` or `kWh`;
  stats `Fuel type`, `Capacity`, `Health` (the old sub-line hp duplicated the
  Health stat and was removed); bar labelled **Fuel** (warn below 15%, danger at
  empty/destroyed).

The gun card resets its bar label to `Heat`; mobility cards explicitly reset it
before rendering.

**Same-day polish after the first playtest screenshot:** the engine sub-line was
clipped on the 232 px card and the `idle N` pill was not useful enough. The
engine ID (already represented by the title) and fuel type (now the pill) were
removed from the sub-line; gearbox ID, tank shape and duplicate tank hp were
removed as well. The fuel pill replaces `idle N` and uses these colors:

| Fuel | Pill color (dark HUD) |
|---|---|
| Petrol | amber (`#ffd98f` text, warm yellow pill) |
| Diesel | coral red (`#ffb3a2` text, redder pill) |
| Electric | cyan (`#8fe9ff` text) |
| Multifuel | violet (`#d7ccff` text) |

Measured in Inter Medium 10 px, the trimmed engine sub-line is about 196 px
wide (212 px content width; 204 px even with two-digit link counts); gearbox is
about 184 px (192 px with two-digit counts); tank is 124 px (145 px at
`250 × 250 × 250 in` with two-digit engine count). All fit without ellipsis.
Screenshot sheet `screenshots/mobility_hud_fuel_pills.png` shows the Petrol,
Diesel, Electric and Multifuel cards rendered live from the staged ACE build.

`AceMobilityHudProbe` (new, `packages/ace/Assets/tests/`) spawns an engine,
gearbox and fuel tank in front of the local player, aims at each, waits for the
aim card and traverses the live `AceHudPanel` labels to check the title, sub
line, big value/unit, pill and stat labels/values. It now also checks the
fuel-type pill is the `Petrol` label, that no `idle` text remains, that the
engine ID is gone from the trimmed sub-line, and the trimmed gearbox/tank sub
text. Live PASS in `ace_mobility_hud_probe.log` (`engine card ok`, `gearbox card
ok`, `tank card ok`).

## Issue 3 — 84mm AT4 model

ACE's gun table points `84mmAT4` at `models/weapons/w_rocket_launcher.mdl`, a
Garry's Mod / Half-Life 2 base-game asset that is not present in the ACE
repository. The port had a single-entry `AceVisuals.ModelFallbacks` map sending
that path to `models/launcher/rw61.vmdl`, which is the 380mm RW61 launcher tube, so
the 84mm AT4 looked enormous.

What changed:

- Extracted the base-game model and texture from the local GMod VPKs
  (`hl2_misc_dir.vpk` and `hl2_textures_dir.vpk`) and ran them through the
  S&box asset pipeline (`s1convert.py --mesh-format fbx-skinned --attach-mode
  source`). The result is 490 triangles, one material, `idle` / `attack1`
  animations and the model's muzzle/missile/exhaust attachments.
- Packaged:
  `models/weapons/w_rocket_launcher.vmdl` (+ `w_rocket_launcher_bp0_m0.fbx`) and
  `materials/models/weapons/w_rocket_launcher/w_rpg_sheet.{vmat,png}` with their
  `.meta` files.
- Removed `AceVisuals.ModelFallbacks` and the fallback branch from
  `AceVisuals.TryLoad`. `TryLoad` now returns the packaged model or `null`; the
  usual scaled-cube fallback in `BuildModelOn` remains for genuinely missing
  models (for example `9M38M1 SAM`, which `AceVisualsProbe` still expects to fall
  back to a cube).
- Updated `AceVisualsProbe` to expect
  `models/weapons/w_rocket_launcher.vmdl` and to confirm the mounted renderer is
  a real model with a `BoxCollider`.

Final live `AceVisualsProbe` run on current code: PASS
(`ace_visuals_probe_rocket.log`). The log shows
`gun model loaded for 84mmAT4: SkinnedModelRenderer asset='models/weapons/w_rocket_launcher.vmdl' bones=1 anims=2`,
then `84mmAT4 mounts the rocket-launcher model (not a cube)` and
`84mmAT4 model has BoxCollider`; all other visual/audio/fx/heat/reload checks
also passed.

Provenance and limits:

- These two assets are **HL2/GMod base-game content**, not from the ACE
  repository and not covered by ACE's MIT license; see the new note in
  `CREDITS.md`. The model is the stock HL2/GMod rocket launcher, not a bespoke
  AT4 mesh.
- `docs/reports/asset-fidelity.md`, `assets.md`, `playable-combat.md` and
  `missile-physical-autocannon.md` still describe the earlier RW61 stand-in as
  history; this report and `docs/parity-status.md` record the current state.

## Issue 4 — HMG long-barrel variants with Wiremod Port

With Wiremod Port installed, `WmWirePart.UpdateModel` replaces the gun renderer's
model with its wire-part box; `WmAceGun` runs `WmAceVisualGuard`, which puts the
ACE model (and scale/tint/collider state) back. The long-barrel HMG variants are
built with bodygroup 2 = 4 (`AceVisuals.BuildGunVisual(..., longBarrel)`), and
`Wirebox`/`Wiremod Port` part sync only restores a `Model`, not bodygroups.
Re-assigning `ModelRenderer.Model` resets bodygroups to the model default (0 =
short barrel), so the long barrel appeared for a moment at spawn and then
collapsed to the short barrel while the collider stayed long.

Fix in `packages/ace/Assets/ace/compat/wiremodport/WmAceVisualGuard.csx`:

- `Capture` reads `_renderer.HasBodyGroups` and, when true, stores
  `_renderer.BodyGroups` as a `ulong` mask (`ModelRenderer.BodyGroups` is
  `UInt64`, get/set; `HasBodyGroups` guards models without bodygroups).
- `Restore` sets `_renderer.Model = _model`, scale and tint as before, then
  writes the captured `_bodyGroups` back (inside a try/catch). Short variants keep
  their default 0 mask; models without bodygroups are untouched.

New integration stage `ace_hmg_barrel`
(`tests/integration/stages/ace_hmg_barrel.json`, project
`tests/integration/projects/ace_hmg_barrel/`), staged with Wiremod Port
(`3856907985`, `include: ["wire"]`), the ACE project's gun models/materials, and
the probe. The probe spawns 40mmHMG long, 40mmHMGShort, 30mmHMG long plus
no-wire controls, first through `AceVisuals.BuildGunVisual` exactly like the tool
then through `SpawnGunPropWithWire`, and waits at least 4 update frames so
Wiremod's part update and the guard's restore both run before checking:

- `WmAceVisualGuard` pre-fix (control run): 40mm and 30mm long-barrel wire cases
  failed — `bodygroup after spawn/updates is 0, expected 4`; short and no-wire
  controls passed. `ace_hmg_barrel_before.log` (RESULT FAILED, 2 failed checks).
- With the bodygroup restore: **PASS** — long wire cases keep bodygroup 2 = 4 and
  a real model, short cases stay 0, no-wire controls keep long/short.
  `ace_hmg_barrel_pass.log`.

Limit: this stage runs host-side single-editor with Wiremod Port loaded; the
guard code path is shared by host and clients, but this bodygroup fix was not
re-run in a two-client session.

## Issue 5 — Crate Config HE filler snapping Projectile length

`AceArmorySheet.RefreshLoadout` used to end with a stopgap from commit `6144a38`:

```csharp
AceMissileSpec loadoutSpec = CratesConfiguredMissile();
if ( loadoutSpec != null && loadoutSpec.LengthCm > 0.0 && _tool.ProjLengthCm > loadoutSpec.LengthCm )
    _tool.ProjLengthCm = (float)loadoutSpec.LengthCm;
```

For RW61 RA, `spec.LengthCm` is 161 cm while `MaxLengthCm` is 200 cm. A player
projectile length of 193.1 cm was silently rewritten to 161 on every refresh
(including the HE filler slider change) while the filler row still displayed the
converted 193.1; the next slider event then moved the Projectile length display
to 161. That is the jump the user saw. The clamp was only a UI fit aid from before
physical crate packing; `AceInfo.PreviewCrateScalable`, `AceAmmoCrate` capacity
and `EnsureCrateFitsRound` now use the physical dimensions/converted values, so
the clamp was removed (with a comment explaining why it must not come back).

`AceCrateConfigProbe` verifies:

- RW61 RA HEAT with propellant 3.9 / projectile 193.1 / tracer 1:
  - empty filler: `ProjLength = 193.1`; propellant converts to 3.86 cm because
    the 7 kg propellant mass limit binds at 3.86, not 3.9. The propellant stays
    unchanged when filler changes.
  - high filler (`FillerVolume = 171140` cm³): `ProjLength = 193.1` (not 161),
    propellant still 3.86; filler mass 194.75 kg.
- All 95 missile specs with an explosive round (HE, APHE, HESH, HEAT, HEATFS,
  THEAT, THEATFS, HP): converting with empty filler vs an over-max filler leaves
  both projectile length and propellant length unchanged. PASS in
  `ace_crate_config_probe.log`.

The clamp was inside the missile-only branch (`CratesConfiguredMissile()`), so gun
ammo/crates never ran it; the audit covers every missile spec in the database.

No other clamp rewrites missile projectile length in `RefreshLoadout`; the only
remaining length clamp is the generic total-length coupling against the weapon's
`MaxLengthCm` in the converter.

Limit: the probe exercises the converter and config path; a real mouse drag of
the filler slider was not synthesized. The stale UI-only assignment is gone and
the UI row now reads the same converted values the probe checks.

## Issue 6 — Options restructure (Client / Server)

The old Options branch mirrored the experimental port: seven raw rows
(`Gunfire: ON`, `Damage: ON`, `Spalling: ON`, `Spalling multiplier: 1`, …)
appeared directly in the tree and clicking a row toggled/cycled it. A non-host
saw one `Host-only settings` row. The detail pane was only a readout table.

The tree now follows GMod ACE's Settings folder shape while keeping our `Options`
root name:

- `Options` folder → `Client` (person icon) and `Server` (settings icon, or lock
  for non-hosts) rows. Clicking either sets `_kind = "options"` and
  `_optionsSide`, selects the row, and rebuilds the tree/detail pane exactly like
  selecting a round in Ammo. Selecting `Options` itself only expands/collapses
  the folder; it does not show a raw button list.
- Raw tree rows and the old `OnOff` / `ToggleBoolOption` / `CycleNumberOption` /
  `NextPreset` helpers were removed.

### Client pane

New `packages/ace/Assets/ace/core/config/AceClientConfig.csx` (`Current`, local
to the client, never synced, defaults restored each session) with:

| Option | Control | Field | Wiring |
|---|---|---|---|
| `Ambient overall sounds` | slider 0–100%, step 5 | `SoundVolume` (0..1) | `AceAudio.PlayResolved` multiplies every playback volume by `SoundVolume`; `VolumeUsed` and the `SoundHandle.Volume` reflect the applied value |
| `Allow lighting rendering` | checkbox | `EnableLighting` (default true) | Gates the short `PointLight`s in `AceExplosionFx.Spawn`, `AceMuzzleFx.AddLight`, `AceProjectileVisual.BuildTracerLight`, `AceShotReplay.BuildLight`, `AceShrapnelFlash.Setup`, the `AceVisuals` explosion-prefab light, `AceFlare.OnStart`, and `AceMissile`'s exhaust light |
| `Draw mobility rope links` | checkbox | `ShowMobilityRopes` (default true) | `AceMobilityRopeSystem.Tick` enables/disables its rope root and sets `RopeCount = 0` while hidden, without unlinking anything |

The pane mirrors upstream's Client tab copy for these three options, groups them
under **Sounds** and **Rendering**, and states that upstream's `Allow tinnitus
noise` and `Dupe Loader` folder restore are not implemented in this port. It also
notes that engine and some mechanic sounds keep their own levels (matching
upstream's help text; engine loops do not go through `AceAudio`).

### Server pane

Host-only, with the same client-side note when not host. Groups and controls:

- **General:** `Enable gunfire` → `GunFireEnabled`; `Enable damage` →
  `DamageEnabled`; `Enforce points budget` → `EnforcePointsBudget`.
- **Damage Scaling:** `Health multiplier` and `Armor multiplier` sliders
  (0.1–10, step 0.05) → `HealthMod`, `ArmorMod` (clamped 0.1..10; applied when
  armor/health stats are recalculated).
- **Debris & Spalling:** `Enable spalling` → `SpallingEnabled`;
  `Spalling multiplier` slider (1–5, step 0.25) → `SpallingMultiplier`.
- Footer note lists the remaining upstream Server sections not implemented here
  (debris lifetime, explosions, legality, prop protection/damage protection).

Every control logs its new state through `LogClientOptions` / `LogServerOptions`.
Clients can open the Server entry (it shows a lock icon) but only see the
host-only explanation; `AceServerConfig` is still host-local and not synced.

### Live verification

- Tree/selection and screenshots: `options_menu_client.png`,
  `options_menu_server.png`; selecting each logs `AceArmory: opened Options >
  client` / `server`. The Client pane shows the volume slider and both checked
  toggles; the Server pane shows the three groups with readouts.
- Every Client and Server toggle was clicked twice through the live UI
  (`probe-run --ui-click text:...`) and logged transitions:
  gunfire OFF→ON, points ON→OFF, damage OFF→ON, lighting OFF→ON, ropes OFF→ON.
- Slider callbacks were invoked through the live `SliderControl` panels in a
  manual editor session (`slider.Value = v; slider.OnValueChanged?.Invoke(v)`):
  Client volume slider 50 → `SoundVolume = 0.5`; Server sliders set spalling 2.5,
  armor 3, health 2 → config read back `health=2 armor=3 spall=2.5`; all options
  restored afterwards.
- New `AceClientOptionsProbe` PASS (`ace_client_options_probe.log`):
  - `SoundVolume=1` → `PlayExplosion.VolumeUsed=1`; `0.5` → `0.5`.
  - `EnableLighting=false` → explosion `HasLight=false` and no `PointLight` on
    the FX root; `true` → both true.
  - One engine + gearbox link: `RopeCount > 0` normally, `0` with
    `ShowMobilityRopes=false`, `> 0` again after re-enabling. Options restored.
- `options_menu_ui_2027-01-02.log` records the raw UI run excerpts and slider
  results; `docs/reports/options-menu.md` has a dated follow-up section.

Limits:

- Only the wired subset above is exposed; upstream's tinnitus, dupe remount,
  debris/wind/recoil/legality/prop-protection server settings are not
  implemented.
- Server settings remain host-local and unsynced (as before); Client settings are
  local-only. Both reset on session/editor restart and are not written to disk.
- Active lights/blasts already spawned keep their state until they expire; a
  toggle applies to effects created afterwards. Ropes apply immediately.

## Issue 7 — Tree guide lines and clearer nesting

Tree rows used a 10 px-per-level indent with no connector, so deeper levels were
only implied by horizontal offset; `Mobility > Fuel Tanks` (a depth-1 leaf)
especially did not read as a child of Mobility.

Changes in `AceArmorySheet.csx` / `ace_ui.scss`:

- Per-level indent changed from 10 px to **14 px** (`TreeBasePad = 4`,
  `TreeIndent = 14`), leaving a gutter for a 3 px guide.
- Every row at depth `d` gets `d` absolute guide panels, one per ancestor level,
  at row-local left `c * 14 - 2` (3 px wide, full row height). The first guide
  sits just left of depth-1 content, the second just left of depth-2 content,
  and so on. Rows are contiguous 24 px strips, so guides join into continuous
  lines through an expanded branch and through each descendant level; a
  collapsed folder draws no child guides.
- `.tree-row` is `position: relative`; `.tree-guide` is
  `position:absolute; top:0; bottom:0; width:3px; border-radius:2px;
  pointer-events:none;`.
- **Depth-colored guides (same-day polish):** the first pass drew every guide in
  the same `$tree-guide` color, which still merged root and subfolder rails in
  the user's screenshot. Guides now get tier classes `guide-1` / `guide-2` /
  `guide-3` (depth `c` uses `(c - 1) % 3 + 1`), with palette tokens in both
  themes:
  - guide-1 (root branch): dark `rgba(125,180,255,0.55)`, light
    `rgba(45,105,200,0.48)` (blue)
  - guide-2 (subfolder): dark `rgba(255,196,110,0.55)`, light
    `rgba(184,112,22,0.46)` (amber)
  - guide-3 (deeper category): dark `rgba(192,166,255,0.55)`, light
    `rgba(112,78,190,0.48)` (violet)
  - `$tree-guide` remains the neutral fallback. Selected rows keep the guides
    visible (drawn over the row background before the icon/label).
- Guides are added centrally in `AddTreeGuides` from `AddFolderRow`/`AddLeafRow`,
  so Guns, Missiles, Ammo, Mobility and Options all use them; no per-section
  markup.

Visual check:

- `options_menu_mobility_tree.png` (Ammo/Missiles collapsed, Mobility, Engines
  and B4 expanded) now shows all three tiers at once: blue beside Engines and
  the category rows, amber beside the category rows, and violet beside the B4
  engine leaves. `Fuel Tanks` uses the blue depth-1 guide when scrolled into
  view.
- `options_menu_missiles_tree.png` shows the same depth coloring on the Missiles
  branch from the user's screenshot: blue for the root branch (groups + child
  rows) and amber for each expanded group's children.
- `options_menu_client.png` shows the blue depth-1 guide through `Client` and
  `Server` under `Options`; the Options views were recaptured after the color
  change.
- UI dump geometry from the final Mobility run (logical 1138×632 units at the
  current 0.65 UI scale): rows are 15 units high and contiguous; depth-1 guide at
  X=805, depth-2 at X=813, depth-3 at X=821, width 2 (CSS 3 px); dump counts
  `guide-1: 29`, `guide-2: 26`, `guide-3: 7`. The Missiles run has blue/amber
  guide rects in the same positions.

## Verification summary

Live:

- `AceCrateConfigProbe`: PASS (caliber label consistency across 170 lists; 95
  explosive-round missiles; RW61 RA projectile kept at 193.1 with filler).
- `AceMobilityHudProbe`: PASS (engine, gearbox, fuel tank aim cards).
- Follow-up `AceMobilityHudProbe` on the updated cards: PASS; fuel pill and
  trimmed sub-lines verified in `ace_mobility_hud_probe.log`.
- Fuel pill screenshots live for Petrol, Diesel, Electric and Multifuel:
  `screenshots/mobility_hud_fuel_pills.png`.
- `AceVisualsProbe`: PASS on final code (84mm uses
  `models/weapons/w_rocket_launcher.vmdl`; all existing visual/audio/fx/heat/
  reload checks green).
- `ace_hmg_barrel` stage: pre-fix control FAILED (2 long-barrel checks), fixed
  PASS with Wiremod Port.
- `AceClientOptionsProbe`: PASS (volume scaling, blast lighting gate, rope
  toggle; defaults restored).
- Options UI: Client and Server panes render; toggles and slider callbacks
  verified through the live UI; screenshots saved.
- Tree guide tiers: blue/amber/violet rendered on Missiles and three-level
  Mobility; screenshots recaptured. Options screenshots recaptured too.
- Editor compile/check after final code: `editor-ctl check` OK (Code errors 0,
  script diagnostics 0).

Offline (all on current tree):

- damage golden suite: **66,111 checks / 0 failures**
- mobility suite: **3,443 checks / 0 failures**
- gun-data golden suite: **5,168 checks / 0 failures**
- points golden suite: **200 checks / 0 failures**
- Lua fixture verification: PASS
- asset pipeline self-test: SELFTEST OK

Not verified / limits:

- No real full in-game session was run for these fixes; live checks ran in the
  editor play harness (host, `testing_scene`), and the Wiremod Port/HMG stage in
  its staged single-editor project.
- Two-client verification was not repeated for the bodygroup restore or the new
  Options/HUD work.
- The filler-slider fix was verified through the converter and code path, not
  with a real mouse drag; the Options sliders used the `SliderControl` callback
  path directly (documented above).
- The 84mm model/texture are HL2/GMod base-game assets (see `CREDITS.md`), and
  the mesh is the stock rocket launcher, not a custom AT4.
- No Workshop publication was done for this work.

## Related docs updated

- `docs/reports/options-menu.md` — dated follow-up for the Client/Server
  restructure (historical raw-row description kept).
- `docs/parity-status.md` — 84mm model, Options/Client, mobility HUD cards,
  tree guides, HMG/Wiremod and config rows updated.
- `README.md`, `CHANGELOG.md`, `CREDITS.md`, `docs/ace-ui-style.md`,
  `docs/skills/ace-ui-style/SKILL.md`, `docs/workshop/workshop-page.md`,
  `tests/integration/README.md`, `tools/dev/staging/README.md`.
- `docs/reports/asset-fidelity.md` and `docs/reports/assets.md` keep the earlier
  missing-`w_rocket_launcher` audit as history; see the 2027-01-02 note added
  there.
