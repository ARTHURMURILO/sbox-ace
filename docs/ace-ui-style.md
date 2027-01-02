# ACE UI style guide — stock S&box tool window (light + dark), GMod ACE flow

This is the working style guide for ACE's in-game UI. It exists so a future change
(or another agent) can extend the ACE Menu, ACE Armor Properties and HUD without
turning them back into a generic dark standalone app. Screenshots of the current
state live in `docs/reports/screenshots/` (`ui_armory_*`, `ui_hud_*`,
`ui_armor_sheet.png`, `ui_armory_world.png`, plus Pass 3 captures
`ui_armory_pass3_*.png`, `ui_hud_100mm*_*.png`, `ui_84mmAT4_rw61_fallback.png`
(historical stand-in), and the theme captures `ui_ace_menu_dark.png` /
`ui_ace_menu_light.png`; the
2027-01-02 Options/tree captures are `options_menu_client.png`,
`options_menu_server.png`, `options_menu_mobility_tree.png` and
`options_menu_missiles_tree.png`; the mobility HUD fuel-pill sheet is
`mobility_hud_fuel_pills.png`).

**Theming (2026-12-17):** the tool sheets follow the active S&box interface
theme (`sandbox.ui_theme`, the sun/moon button in the spawn menu). Dark is the
default palette (matches stock `Code/UI/Theme/Dark.scss`); when the theme is
Light, `SpawnMenuHost` puts `.sandbox-light` on the root panel and the sheets
switch to the stock Light palette. All sheet colours live as tokens in the two
palette blocks of `Assets/ace/ui/ace_ui.scss`, applied through
`@mixin ace-sheet-theme` (`.sandbox-light { ... }` then the default Dark
include) — do not hard-code light colours inside rules. The HUD is a game
overlay and stays dark in both themes.

Reference hierarchy when a choice is unclear:

1. **Stock S&box tool window first.** The sheet lives inside the native tool
   window (`UISettingsPane` / `UISheet`), so it must read as native chrome in
   whichever theme is active: same palette (`UI/Theme/Dark.scss` default,
   `UI/Theme/Light.scss` under `.sandbox-light`), Inter, soft surfaces, one
   blue accent, native controls where they fit. Look at those palettes and the
   stock Wirebox/Voice/Graphics sheets before inventing something.
2. **GMod ACE information architecture second.** A file tree on top, sparse
   details on the bottom, progressive disclosure; not tabs, not a home page,
   not a card grid.
3. **Stock S&box HUD language for overlays.** The aim card is a small dark
   translucent neutral card with one blue accent, matching the stock HUD.

Do not make the ACE UI a dark standalone dashboard, do not add hero titles or
large decorative headers, and do not replace the stock tool host.

## Information architecture (ACE Menu)

```
ACE Menu sheet (fills the stock tool sheet)
┌──────────────────────────────────────┐
│ tree pane (slow scrolls on its own)  │  Guns → classes (calibre asc) → guns
│                                      │  Missiles → [AAM]/[SAM]/[UAR] → missiles
│                                      │  Ammo → AP / HE round groups → round codes
├──────────────────────────────────────┤
│ detail pane (scrolls on its own)     │  selected gun / missile-rack / Crate Config
└──────────────────────────────────────┘
```

- **Tree order is meaningful.** Gun classes are sorted by their smallest calibre
  (ascending), so the list reads as a progression: Machinegun, Anti-Tank Rifle,
  Rotary Autocannon, Autocannon, Heavy Machinegun, Smoke Launcher,
  Semiautomatic Cannon, Grenade Launcher, Cannon, Short-Barrel Cannon, Flare
  Launcher, Autoloader, Mortar, Smooth-Bore Cannon, Howitzer, Rocket Launcher;
  Missiles and Ammo follow. Round groups use ACE's names (`Armor Piercing
  Rounds`, `High Explosive Rounds`) with compact leaves (`[AP]`, `[HE]`,
  `[HEAT-FS]`).
- **Tree wheel is slowed (~0.4×).** `.tree-pane` is an `AceSlowScrollPanel`
  (`WheelScale = 0.4`, see `AceArmorySheet.csx`): one raw wheel notch (~153 px)
  becomes ~61 px, so a 20-row tree does not jump a page per notch. `ui-scroll`
  drives `ScrollTo`/`TryScroll` directly and bypasses the wheel scale; measure
  `OnMouseWheel` at `WheelScale 0.4` vs `1.0` to verify it (observed ratio
  exactly 0.400).
- **Tree selection never swaps the whole page.** Selecting a row rebuilds only
  the detail pane; the tree stays mounted, keeps expansion state, and scrolls
  the selected row into view after layout (`ScrollTo`, delayed 2 ticks).
- **Rows are short.** Folders and leaves use a 14px-per-level indent, a chevron
  (folders) and small icons; category folders carry a tinted chip (`guns` blue,
  `missiles` peach, `ammo` amber, `mobility` green, `options` settings). Round
  leaves show only the ACE code (`[AP]`, `[HEAT-FS]`) so the narrow pane never
  truncates names — the full name and meta appear in the detail header once
  clicked.
- **Tree guide lines (2027-01-02).** Every row at depth `d` draws one 3px
  vertical guide in the gutter before each ancestor level's children
  (`AddTreeGuides`; `.tree-guide` absolute within the relative `.tree-row`).
  Rows are contiguous 24px strips, so guides join into continuous lines through
  expanded branches and through each descendant level; a collapsed folder draws
  no child guides. Indent is `4px + 14px * depth`; guide `c` sits at row-local
  left `c * 14 - 2`. Guides are colored by ancestor depth: `guide-1` blue
  (root branch), `guide-2` amber (subfolder), `guide-3` violet (deeper
  category); depth `c` uses `(c - 1) % 3 + 1`. Tokens in both themes:
  `$tree-guide-1/2/3` (dark blue `rgba(125,180,255,.55)`, amber
  `rgba(255,196,110,.55)`, violet `rgba(192,166,255,.55)`; light blue
  `rgba(45,105,200,.48)`, amber `rgba(184,112,22,.46)`, violet
  `rgba(112,78,190,.48)`), with neutral `$tree-guide` as fallback. The guide is
  visible on selected rows too. This is what makes `Mobility > Fuel Tanks` read
  as a child of Mobility and separates root rails from subfolder rails.
- **Two independent scroll panes.** `.tree-pane` is `flex: 0 0 41%; overflow-y:
  scroll`, `.detail-pane` is `flex: 1 1 0; min-height: 0; overflow-y: scroll`.
  Both need `min-height`/`flex` handling; without `min-height: 0` the sheet
  overflows the stock window.
- **No detail while nothing is selected.** Cold start selects the tool's persisted
  `SpawnKind` (or the first gun); the detail always shows the selected item.
- **Link flow is now RMB.** The tool description/actions say: LMB spawns; RMB
  selects a gun/rack or crate, then RMB on the other side links; hold E while
  RMB to unlink; R clears the selection. Tool firing/reloading was removed —
  Wirebox inputs drive guns/crates/racks. Update any older copy that still says
  `R on the gun, then R on the crate` or `E reloads`.

### What each detail view contains

- **Gun:** identity icon + title + meta (`id · caliber · mass`) + 2-line
  description, four stat rows (Calibre, Mass, Class, Year, optional Magazine),
  one note: `Link an ammo crate: RMB the gun, then RMB the crate (hold E to
  unlink).` No loadout sliders, no round chips on the gun —
  guns spawn empty and get ammo from a linked crate. The class row shows the
  ACE class id/name; the HUD shows live `Mag reload` when the gun has a
  magazine (`100mmAL` = 37.2 s = 2.2 s base + 35 s swap).
- **Missile:** same identity/stats block, a Rack block (`Rack name (id)`,
  `Capacity N missile(s)`), and a note: `Spawns empty. Link a crate to load;
  configure ammo in Crate Config.` No warhead selector or loaded-count slider
  at spawn; the ammo crate owns those.
- **Crate Config (ammo tree):** an amber warning banner above the dimensions
  when the selected round does not fit (`Crate too small for this round —
  spawns with 0 rounds. Increase the dimensions below.`; the crate is still
  placeable with Capacity 0, ACE behaviour) → `Crate dimensions` sliders
  (Length/Width/Height, 5–250 in, 0.5 in step) → **Category** inline select (categories that
  can fire the selected round, calibre-ascending) → **Caliber** inline select
  (weapons in that category, options labelled like `100 mm · Drum Autoloader`
  / `100 mm · Breech Autoloader`) → `Guidance` / `Fuse` selectors only for
  missile ammo → live stats (`Capacity`, `Muzzle velocity` for guns or `Filler
  mass` for missiles, `Max penetration`, `Base cost`) → `Ammo loadout` with
  the **1:1 per-round slider set** from `AceLoadoutRules.ForRound(round)`:
  propellant length, projectile length, HE filler volume, APHE fuse delay,
  HEAT cone angle, THEAT second cone angle / HE allocation, subcalibre
  multiplier, etc. Sliders carry a per-slider effect line (propellant mass,
  projectile mass) and a round-length summary; ranges and values are clamped
  live against the converter (e.g. HE filler max shrinks when projectile length
  grows; `ResetRoundLoadout` on round changes keeps shared lengths but resets
  round-specific values). Category/calibre switches rebuild the detail controls
  but keep the scroll spot. The penetration stat labels THEAT as
  `Penetration (1st)` and adds a `Penetration (2nd)` row; HE is marked
  `Max penetration (est.)` because ACE's HE display data has no MaxPen. A small
  `Max pen` pill at the right of the `Ammo loadout` heading (kinetic rounds only)
  grid-searches propellant/projectile length and applies the highest-penetration
  combination. The `Ammo loadout` block also has an `Enable tracer` checkbox
  row (`Tracer: X cm` + `Bright flight trail` when on, `Traceless shell` when
  off; X = ACE's `min(caliber/5, 3)` cm tracer cavity); toggling re-converts
  the round and updates the round-length summary and loadout clamps.
  while preserving the detail pane's scroll offset; stats update live while
  dragging without rebuilding.

### Mobility and Options detail views (2027-01-02)

- **Mobility branch:** `Mobility` → `Engines` (grouped by ACE category), `Gearboxes`
  (grouped by category), and the depth-1 `Fuel Tanks` config leaf. Engine/gearbox
  leaves show their spec name under the category; `Fuel Tanks` opens the
  procedural fuel-type + L/W/H config, like Crate Config. All are covered by the
  tree guide lines, so the leaf at depth 1 lines up under the Mobility guide.
- **Options branch:** `Options` → `Client` and `Server` selectable leaves (the
  same select-then-edit pattern as Ammo). Selecting either sets `_kind = "options"`
  and `_optionsSide`, rebuilds the tree highlight and fills the detail pane.
  - Client: `Sounds` block with `Ambient overall sounds` slider (0–100%), then
    `Rendering` block with `Allow lighting rendering` and `Draw mobility rope
    links` checkbox rows, each with a muted note. Footer states upstream's
    tinnitus and Dupe Loader entries are not implemented.
  - Server: `General` (Enable gunfire, Enable damage, Enforce points budget),
    `Damage Scaling` (Health multiplier, Armor multiplier sliders 0.1–10) and
    `Debris & Spalling` (Enable spalling, Spalling multiplier 1–5). Non-hosts get
    a single host-only note; the Server tree row uses a lock icon.
  - Checkbox rows reuse `.loadout-toggle` / `.loadout-toggle-box` /
    `.loadout-toggle-label`; notes use `.detail-note.option-note` indented under
    the box. Sliders reuse `AddSlider` (click-to-edit readout included). Each
    click/change logs through `LogClientOptions` / `LogServerOptions`.

## ACE Armor Properties

One calm column, no hero/footer:

- `Thickness` slider with a low-end-fine nonlinear mapping (0–100 → 1–5000 mm,
  0.1 mm steps) and preset chips `10 mm / 25 mm / 50 mm / 100 mm / 200 mm`.
- `Ductility` slider (-80..80, 1% steps) and preset chips `-25% / 0% / +25% /
  +50%`.
- 3×3 material tile grid (all nine ACE materials in a stable order). The
  selected tile is the only blue-filled thing in the sheet; pocket material
  info beneath it (name/year, 2–3 line description, Curve, Mass, Kinetic
  protection, Chemical protection, Year).

Sliders update the readout label in place; material/preset clicks rebuild the
sheet because selection changed.

## Palette and type

Use the SCSS variables in `ace/ui/ace_ui.scss` rather than literal colours:

| Token | Value | Use |
|---|---|---|
| `$accent` / `$accent-deep` | `#3e83eb` / `#2f6fd6` | active slider fill, links/focus |
| `$selected` | `#2967ba` | selected tree row / selected option |
| `$accent-soft` / `$accent-faint` | `rgba(62,131,235,.14/.08)` | hover row, selected material, soft fills |
| `$surface` / `$surface-strong` | `rgba(255,255,255,.72/.88)` | pane and control fills over the stock grey-blue host |
| `$line` / `$line-soft` | `rgba(0,0,0,.085/.055)` | 1px borders, stat separators |
| `$tree-guide-1/2/3` | blue / amber / violet (light and dark values above); `$tree-guide` neutral fallback | 3px depth-colored tree guide lines |
| `$text` / `$text-soft` / `$text-muted` | `#3d434b` / `#5c646e` / `#6e7782` | primary text, descriptions, meta/notes |
| `$well` | `rgba(0,0,0,.035)` | recessed tracks/chips if needed |

Category-icon chip tints (soft pastels, not saturated): guns `#e6effc`/`#3e83eb`,
missiles `#fdf0e1`/`#bd7832`, ammo `#faf1d9`/`#9c7620`.

Type: Inter. 12px tree rows, 11.5px body/control text, 11px labels/notes,
10–11px muted notes. Tree rows are 24px high; control height is 28px. Labels
never carry big display sizes in the sheet.

## Reusable patterns and gotchas

### Native controls are the default, with two script-runtime exceptions

- `SliderControl`: set `Min`, `Max`, `Step`, `Value`, `ShowTextEntry = false`,
  `ShowRange = false`, `ShowValueTooltip = false`; put a custom readout in the
  row header and update it inside `OnValueChanged` (do not rebuild the pane per
  drag). Armor thickness uses a custom nonlinear mapping; crate dims/loadout
  use linear steps. **Do not set `align-items: center` on `.slidercontrol
  .inner`** — it collapses the track to a few pixels; leave the stretch
  default and style `.track`, `.track-active`, `.thumb` only.
- `DropDown` cannot be used with options from `.csx`: its `Options` property
  takes `List<Sandbox.UI.Option>`, which script modules cannot reference
  (`'AceArmorySheet' requires unavailable type 'List<Sandbox.UI.Option>'`), and
  script `using` aliases are unsupported. Its native popup also does not scroll
  a 100-item weapon list. **Use the inline `.ace-select`** in
  `AceArmorySheet`: a bordered button (`.ace-select-button`, current value +
  `expand_more`) and a hidden `.ace-select-list` (max-height 150px,
  `overflow-y: scroll`, an `AceSlowScrollPanel` at 0.25x wheel) of
  `.ace-select-option` rows. Rows are added with
  `AddClickable(...)` (`onclick` listener), selected row uses `$selected`, and
  the list scrolls to the selected option two ticks after opening. The option
  list lives inside the detail pane, so it scrolls with the pane and works with
  `ui-click` synthetic events (useful for QA).

### Event behaviour in `.csx`

- Script modules have no `GetType()`/reflection and no type aliases; build UI
  from plain `Panel` + `Label` + engine controls, and capture local variables
  in closures. Loop variables in `for` loops are shared — copy `string
  optionValue = values[i];` inside the loop before the lambda.
- `ui-click` fires `onclick` on the matched panel and lets it bubble. That is
  why tree rows, material tiles and custom select options are plain `Panel`s
  with `onclick` listeners (not buttons relying on `OnClick` overrides).
  Native `SliderControl` drags are not synthesised by `ui-click`; a QA script
  can set `slider.Value` and call `slider.OnValueChanged?.Invoke(v)` through
  `editor-ctl run` to exercise the same callback path.
- CSS hides `.hidden { display: none; }`; keep hidden list toggling to
  `SetClass("hidden", bool)` / `AddClass`/`RemoveClass` rather than raw styles.

### Flexbox traps we hit (keep these fixed)

- A wrapping `Label` directly in a scrolling flex column **must** have
  `flex-shrink: 0`; otherwise it can be shrunk to one line while drawing two
  and overlap the next block. `.detail-note`, `.detail-desc`, `.detail-head`,
  `.detail-block` and `.stats` are all `flex-shrink: 0`.
- The detail pane itself needs `min-height: 0`; the sheet needs
  `overflow: hidden; min-height: 0`. `fills-sheet` lets the sheet take the
  stock host height.
- `Label { pointer-events: none; }` inside the sheet is fine for `onclick`
  bubbling, but if a future interaction needs hover/drag on the label itself,
  put `pointer-events: all` on the clickable row instead.

### HUD aim card

Dark translucent neutral (`rgba(20,22,26,.86)`), 1px light border, 8px radius,
blur, Inter; 232px wide, placed right of the crosshair. Structure:
title row (title + state pill) → sub line → ammo row (`0 / 12` big, unit,
optional round pill) → three stat cells → optional heat bar. Tool strip is a
single compact chip at bottom-left. The card is hidden until the player has
looked at a target for **200 ms** (`AimHoverDelaySeconds`), then fades/translates
in over 220 ms (`.hud-aim` opacity/transform transition); changing target
restarts the dwell.

- **Ammo layouts (Pass 3):**
  - *Magazine guns* (`GunUsesMagazine`, e.g. `100mmAL`, HMGs, SAs): big
    `ready / crate reserve` (`12 / 156`), unit `rounds`, round pill far right.
  - *Direct-feed guns* (no ACE `magsize`, e.g. `100mmC`, `20mmMG`): **one**
    big total = ready + linked crate (`100`), same `rounds` unit at its lower
    right, round pill far right. Do **not** centre `.single` or hide the unit;
    this mirrors the crate card layout and the user's final preference.
  - *Unlinked gun:* the card still shows the safe internal default round in
    state, but hides the round pill and the sub line ends `· unlinked`; a
    linked gun shows `· linked` and the adopted round pill. Empty unlinked guns
    show `0` + `rounds` and no pill.
- **Large counts:** `.aim-ammo-value` steps down `22 → 18 → 15 → 13 px`
  (`.compact` / `.condensed` / `.tiny`, chosen from the rendered text length)
  and both value and `.aim-ammo-unit` are `white-space: nowrap`; `rounds`
  never wraps vertically and big crate values (e.g. `123820 / 123823`) stay on
  one line inside the 232 px card.
- **Mobility cards (2027-01-02):** the same card slot now follows engine,
  gearbox and fuel-tank components after gun/crate/rack. Engine: spec title,
  RUNNING/STALLED/NO FUEL/OFF/DESTROYED badge, `heat °C · hp% · N tank · N
  gearbox` sub, RPM big value, **fuel-type pill** at right (Petrol amber, Diesel
  coral red, Electric cyan, Multifuel violet; replaces the old idle pill),
  Torque/Power/Fuel use stats and a Throttle bar. Gearbox: spec title,
  GEAR n/NEUTRAL/REVERSE/DESTROYED badge, `mode · N engine · N output · hp%`
  sub, input RPM big value, Gear/Ratio/Torque stats (no bar). Tank: `Petrol Fuel
  Tank` / `Li-Ion Battery`, FULL/percent/LOW/EMPTY/DESTROYED badge, `L × W × H
  in · N engine` sub, fuel/capacity big value in L or kWh, Fuel type/Capacity/
  Health stats and a Fuel bar. Sub-lines are trimmed to fit the 232 px card
  without ellipsis (engine id/gearbox id/tank shape and duplicate tank hp
  removed). Dwell is the shared 200 ms; `AceMobilityHudProbe` checks the text
  and the fuel pill; `mobility_hud_fuel_pills.png` shows all four fuel colors.
- **Tool strip visibility:** the bottom-left chip only appears when the
  **active** weapon is a Toolgun whose current mode is `AceCombatTool` or
  `AceArmorTool`. Do not use `Player.FindLocalToolMode<T>()` for this: every
  toolgun carries all tool modes (disabled), so that helper reports ACE Menu
  while the player holds the physgun/crowbar.
- **Armor Properties hover card:** while `AceArmorTool` is active, the same card
  slot shows a **50 ms**-dwell inspection card (`ArmorAimHoverDelaySeconds`;
  short because it is a preview, not combat information). An armor target shows
  its name, an `INTACT` / `DAMAGED` / `DESTROYED` / `NO DATA` badge, the full
  material name + short material pill, `current / max mm armour`, and
  Thickness / Ductility / Health stats (heat hidden). A plain prop shows
  `NO ARMOR`, its name, `Tool preview · <material>`, and the tool's current
  thickness in mm. It reuses the existing card classes; no new SCSS.
  Screenshot `ui_hud_armor_tool.png`; evidence
  `docs/reports/logs/armor_hover_hud.log`.
- **Wirebox tip HUD:** Wirebox's global `wire_hud` ScreenPanel (device port
  tips for any aimed wire node) is hidden by `AceHud` while the active weapon
  is not a Toolgun or the active tool is an ACE tool; it stays visible for
  Wirebox wiring/device tools. This is a display toggle on the runtime
  `wire_hud` panel only; no Wirebox files or types are touched.
- **Reload stat:** per-round gun time (`Reload 7.35 s`) for direct feed; for
  guns with a magazine swap the label is `Mag reload` and the value is the full
  empty-magazine time (`100mmAL`: `37.2 s` = 2.2 s per-round + 35 s
  `magreload`). `RPM` shows the per-round rate (`27.3`), so the countdown
  `RELOADING 37.2s` agrees with the stat card. Fresh-load-from-empty pays only
  the base time; the swap applies after firing (`MagazineSpent`).
- **Stats (Pass 4):** the gun card is `RPM` / `Max pen` / `Reload` (or
  `Mag reload`); the crate card is `Round` / `Muzzle vel` (or `Filler mass`) /
  `Max pen`. `Max pen` replaces the old `Firepower` and `Base cost` cells.
  THEAT is compacted to `1st/2nd mm`; HE shows a marked contact-blast estimate
  (`~X mm`) because ACE's HE display has no MaxPen.

- **Pills:** `.aim-badge` (`EMPTY`/`ARMED`/`FULL`/`IN USE`) and `.aim-ammo-note`
  (round pill) are text-sized labels with `text-align: center` and a
  `min-width` (48px / 28px) so the text is optically centred regardless of
  word length. Without the min-width, short words such as `FULL` looked
  shifted left.
- **No redundant pills:** gun cards keep the round pill (the round is not in
  the gun's stats); crate and rack cards hide it because the sub line / `Round`
  or `Warhead` stat already shows it. Unlinked guns also hide the pill (no
  real loaded round yet). This was a user-requested cleanup.
- State colours: blue default; `.warn` amber; `.danger` coral. Use colour only
  for state (empty, armed, overheating), never as decoration.

### Tool-host labels

The stock tool overlay prints `Description`, `PrimaryAction`,
`SecondaryAction`, `ReloadAction` and `ToolgunScreenText`. Keep them short so
the overlay stays one or two lines. Current copy:
`Description = "Spawn ACE guns, ammo crates and missile racks. RMB selects and
links a crate to a weapon (hold E while linking to unlink); R clears the
selection. Drive wired guns/racks/crates with Wirebox inputs."`; actions
`Spawn gun` / `Spawn crate` / `Spawn rack`, `Select / link (hold E to unlink)`,
`Clear link selection`. The toolgun's text display is narrow; prefer short
strings (`RACK`, `CRATE`, gun id). No firing/launching/reloading happens from
the tool — Wirebox ports drive those (see `docs/reports/playable-combat.md`
Pass 3 and `WireAceGun`/`WireAceAmmoCrate`/`WireMissileRack`).

## Visual QA loop

The full live loop is in `tools/dev/README.md`. The short version:

```bash
# whole scenario: open menu, screenshot the stock tool panel (354×534 at the
# 1138×632 game window), dump the panel tree
tools/dev/probe-run packages/ace --equip ace_combat --menu-hold \
  --ui-shot docs/reports/screenshots/ui_armory_crate_config.png \
  --panel toolstab --dump /tmp/armory.json --dump-depth 24

# warm-editor loop for clicks/scrolls/state:
tools/dev/editor-ctl play --pid <pid>
tools/dev/editor-ctl equip ace_combat --pid <pid>
tools/dev/editor-ctl menu on --pid <pid>
tools/dev/editor-ctl ui-click <row path from ui-dump> --pid <pid>   # e.g. Ammo folder row
tools/dev/editor-ctl ui-dump --depth 12 .tree-pane --pid <pid>     # find child row paths
tools/dev/editor-ctl ui-scroll 100 --panel .detail-pane --pid <pid>
tools/dev/editor-ctl ui-shot /tmp/crate.png --panel toolstab --pid <pid>
```

Notes for reading screenshots:

- `--panel toolstab` is the stock tool window including the tool list. A
  full game `shot` (1600×900) is needed to see HUD aim cards, toolgun text or
  in-world models; the toolpanel crop does not include HUD overlays or popups.
- `ui_panel_dump` rects are in the same 1138×632 game window; the toolpanel
  screenshot is a crop of that window (354×534 at the current 1080p setup).
- Set sliders in QA with a tiny `editor-ctl run` script that walks
  `ScreenPanel` roots, finds `SliderControl`s in order and calls
  `slider.Value = v; slider.OnValueChanged?.Invoke(v)`. Do not judge a stats
  callback by assigning `.Value` alone — it does not fire the callback.
- **Tree rows need panel paths, not `ui-click --text`.** Labels are
  `pointer-events: none`; click the `panel.tree-row...` path. Dump `.tree-pane`
  at depth 6–7, copy the row path, click it, then re-dump to find newly exposed
  child rows (e.g. `Ammo` → `High Explosive Rounds` → `[HE]`).
- **Selects are inline panels.** Click `.ace-select-button` (the path under
  `.detail-pane`), then click the desired `.ace-select-option` path; the
  option's `onclick` calls `ChangeCrateCategory`/`ChangeCrateWeapon`. Verify
  the log (`AceArmory: crate category/weapon = ...`), the detail `meta`, and
  that `.detail-pane` `ScrollOffset` stays put across the rebuild.
- **Slow-scroll QA** calls `OnMouseWheel` on the `AceSlowScrollPanel` via a
  `run_csharp` script at `WheelScale 0.4` and `1.0` from the same reset
  offset; `ui-scroll` only drives `ScrollTo`/`TryScroll` and is unscaled.
- **HUD hover/capture needs a collider.** `AceHudPanel` uses the aim trace, so
  a directly spawned `AceGun` without a `BoxCollider` is invisible to hover;
  spawn via the tool (adds collider/visual) or add a BoxCollider for HUD
  probes. Aim with `player.Controller.EyeAngles = Rotation.LookAt(...)`, wait
  >200 ms dwell, then dump/`ui-shot .hud-aim`.
- **`Scene.GetAllComponents<T>()` skips disabled components.** To verify
  `SpawnExplosion` disabled `RadiusDamage`, inspect the spawned
  `TemporaryEffect` object's children via `GetComponentInChildren<RadiusDamage>(true)`
  rather than expecting a disabled component in `GetAllComponents`.
- **Script edits / hotload / markers:** small hotloads sometimes apply to a
  warm play session, but structural changes and failed compiles can leave a
  stale assembly. **Editing a `.csx` while playing can also drop tool-action
  callbacks registered in `OnStart`** ("Dropping a callback that can't call the
  new code"), after which RMB/LMB tool input does nothing until play is
  restarted. Cold-start play (`stop`/`play` or `probe-run`, which relaunches
  when the probe object changes the scene) after script changes you need to
  trust; `compile_status` only covers compiled `Code/`, not `.csx`.
- **`probe-run --until` should target the final summary.** A broad marker like
  `AceLinkingProbe\] PASS` matches early per-check lines and stops the run
  mid-probe; use the final line, e.g. `AceLinkingProbe\] PASS \(data
  compatibility` or `AceWireCrateProbe: PASS`. Keep `--timeout` modest so a
  wrong marker does not sit for minutes; repeated cold relaunches also rotate
  the engine logs (copy evidence logs into `docs/reports/logs/` promptly).

## Known gaps / future work

- **3D spinning model preview in the detail pane** (guns/missiles) is not
  implemented. GMod ACE shows a rotating model below the config; S&box exposes
  `ScenePanel`/`ScenePanel` constructors that could host a `SceneWorld` in the
  sheet, but this was explicitly deferred by the user (2026-12-16). Record it
  as the next visual-parity item; leave the empty lower detail area calm for
  now.
- **Two-client HUD/wire-crate checks are still pending.** The HUD computes
  adopted rack/gun fields on the local component; `WireAceAmmoCrate` `Active`
  and the new HUD layouts have not been verified against a joined client. The
  earlier two-client wire PASS covered gun ammo/charge only.
- Legacy fixed crate rows (`AmmoMedium` etc.) are still used by older probes
  and exotic crates; the Crate Config uses the procedural X:Y:Z path only.
- **84mmAT4 model (updated 2027-01-02):** now uses the packaged converted
  `models/weapons/w_rocket_launcher.vmdl` + `w_rpg_sheet` material, extracted from
  GMod/HL2 base-game content (the stock rocket launcher). The earlier `rw61`
  stand-in is history. Other missing model paths (e.g. `9M38M1 SAM`) still fall
  back to a cube.
- **Wire ports remain partial:** `WireAceGun` has Fire/Reload/Unload and the
  Pass 3 outputs but not `FuseTime`/`ROFLimit`; rack ports/Pips coverage are
  still limited. Standalone ACE cold start still logs the pre-existing
  `WireAceGun` Pips `SB2000` warnings (optional Wirebox baseline).
- **Loadout slider handling:** the 1:1 per-round sliders clamp against the
  converter on every change and reset round-specific values on round switch;
  coupling is implemented by recomputing/clamping the whole set (not by
  disabling out-of-range sliders mid-drag). Legacy probe scripts written for
  the old three-slider set need updating before reuse.
- The toolgun text screen is narrow and can clip/refresh; strings are kept
  short, but the screen itself is stock model art.
- Native `DropDown` is avoided in `.csx`; if S&box exposes `Option` to scripts
  later, the inline select can be swapped back without changing the sheet
  layout.
