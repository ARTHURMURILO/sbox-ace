---
name: ace-ui-style
description: Use when building, extending, or restyling the ACE Menu, ACE Armor Properties or ACE HUD in the s&box ACE port — the stock S&box light tool-window look plus GMod ACE flow. Covers the palette/type tokens, tree + independently scrolling detail panes, sliders, the inline select, HUD cards and pills, QA screenshots, and the script-runtime pitfalls that shaped them.
---

# ACE UI style — stock S&box light window, GMod ACE flow

Repo-local skill. Canonical guide: [`docs/ace-ui-style.md`](../../ace-ui-style.md).
This file is the short operational version; read the canonical guide for complete
code snippets and QA notes.

Canonical code (paths from the repo root):
- `packages/ace/Assets/ace/ui/ace_ui.scss` + `AceArmorySheet.csx` + `AceArmorSheet.csx`
- `packages/ace/Assets/ace/ui/ace_hud.scss` + `AceHud.csx`
- tool labels/descriptions: `AceCombatTool.csx`, `AceArmorTool.csx`

## The look in one paragraph

The ACE Menu is **not** a standalone app and **not** dark. It lives inside the stock
S&box light tool window (`UISettingsPane`/`UISheet`): Inter 12px, white translucent
panes over the stock grey-blue host, one blue accent (`#3e83eb`), dark-grey text
(`#3d434b`, muted `#6e7782`), soft 1px borders, 4–6px radii, tight spacing.
Information architecture is GMod ACE: a collapsible file tree on top (Guns / Missiles
/ Ammo / Mobility / Options → classes/groups/entries → items) and a sparse detail pane below; **no hero headers,
no card grids, no category home page, no full-page tab swaps.** Tree leaves are
compact (`[AP]`, `[HE]`, `[HEAT-FS]`); full names/stats appear only on click. HUD uses
the stock S&box dark translucent card language instead.

## Non-negotiables

1. **Stock S&box first, GMod ACE second.** Check `$S/addons/sandbox/Code/UI/Theme/Light.scss`
   and stock Wirebox/Voice/Graphics sheets before inventing a color/control.
2. **Remove most text.** Details on click; notes are one short muted sentence.
3. **Two independently scrolling panes.** `.tree-pane` (`flex: 0 0 41%`) and
   `.detail-pane` (`flex: 1 1 0`), both `min-height: 0; overflow-y: scroll`. Selection
   rebuilds only details, keeps tree expansion, scrolls the selected row into view after
   layout. One row height 24px, 14px indent per tree level plus a 3px vertical guide
   line per ancestor level, colored by depth (blue/amber/violet tiers via
   `$tree-guide-1/2/3`, neutral `$tree-guide` fallback, both themes) so root and
   subfolder rails stay distinct and `Mobility > Fuel Tanks` reads as a child. The tree is an
   `AceSlowScrollPanel` (`WheelScale 0.4`; measured 0.400× unscaled wheel delta), and
   gun classes are sorted by calibre ascending. Options follows the same select-then-edit
   flow: tree has `Client` / `Server`; the detail pane holds checkboxes/sliders (no raw
   ON/OFF tree buttons).
4. **Sliders, not steppers.** Thickness 1–5000mm (nonlinear low-end-fine mapping),
   ductility -80..80%, crate X:Y:Z 5–250in (0.5in), and the per-round loadout slider set
   from `AceLoadoutRules.ForRound` (APFSDS propellant/projectile, HE adds filler, THEAT
   adds cone2/allocation/filler; ranges clamp live against the converter, e.g. HE filler
   max shrinks as projectile length grows). A custom readout label updates in
   `OnValueChanged`; never rebuild the pane per drag (only on round/category/caliber
   change, preserving detail scroll).
5. **ACE menu semantics drive the UI.** Guns spawn empty; Missiles spawn the missile's
   preferred **rack** (empty, capacity from rack def: `2x FIM-92` = 2); Ammo selects a
   round for **Crate Config** (procedural X:Y:Z; Category → Caliber selects filtered to
   weapons allowed for the round and sorted calibre-ascending; guidance/fuse only for
   missile ammo; 1:1 per-round loadout sliders; live capacity, muzzle/filler, pen, cost).
   Linking: **RMB** on a gun/rack or crate selects it, RMB on the other side links; hold E
   while RMB unlinks; R clears. The tool never fires/reloads — Wirebox inputs drive
   guns/crates/racks. No round or loadout controls on the gun card.
6. **Armor sheet** is one calm column: thickness + presets, ductility + presets, 3×3
   material tiles (selected blue), compact material info. No dark hero/footer.

## Palette/type tokens (`ace_ui.scss`)

| Token | Value | Use |
|---|---|---|
| `$accent` / `$accent-deep` | `#3e83eb` / `#2f6fd6` | active slider fill, links/focus |
| `$selected` | `#2967ba` | selected tree row / option |
| `$accent-soft` / `$accent-faint` | `rgba(62,131,235,.14/.08)` | hover, selected tiles |
| `$surface` / `$surface-strong` | `rgba(255,255,255,.72/.88)` | pane / control fills |
| `$line` / `$line-soft` | `rgba(0,0,0,.085/.055)` | borders, row separators |
| `$text` / `$text-soft` / `$text-muted` | `#3d434b` / `#5c646e` / `#6e7782` | text, desc, meta/notes |

Category chip tints: guns `#e6effc`/`#3e83eb`, missiles `#fdf0e1`/`#bd7832`, ammo
`#faf1d9`/`#9c7620`. Font: Inter.

## Script-runtime patterns and traps

- **Native `SliderControl`**: `Min`, `Max`, `Step`, `Value`, `ShowTextEntry=false`,
  `ShowRange=false`, `ShowValueTooltip=false`; custom readout in the label header. Do
  **not** set `align-items: center` on `.slidercontrol .inner` (collapses the track);
  style `.track`, `.track-active`, `.thumb`.
- **Do not use native `DropDown` options from `.csx`**: `List<Sandbox.UI.Option>` is
  unavailable to scripts (`'AceArmorySheet' requires unavailable type
  'List<Sandbox.UI.Option>'`) and `using` aliases are rejected. Its native popup also
  cannot scroll a 100-item weapon list. Use the inline `.ace-select` (button + hidden
  scrollable `.ace-select-list` (an `AceSlowScrollPanel`, 0.25x wheel) + `.ace-select-option` rows with `onclick`; selected row
  `$selected`; deferred `ScrollTo` to the selected option). It lives inside the detail
  pane and works with `ui-click`.
- **Plain `Panel`s + `onclick`** for rows/tiles/options: `ui-click` fires `onclick` and
  bubbles; it does not drag sliders, hover or type. For QA, walk `ScreenPanel` roots in
  `editor-ctl run`, then `slider.Value = v; slider.OnValueChanged?.Invoke(v)`.
- **Flexbox trap**: any wrapping `Label` directly in a scrolling flex column needs
  `flex-shrink: 0` (`.detail-note`, `.detail-desc`, `.detail-head`, `.detail-block`,
  `.stats`) or it shrinks to one line while drawing two and overlaps the next block.
- **Closures**: script modules have no `GetType()`/reflection/type aliases; copy loop
  variables (`string optionValue = values[i];`) before capturing in a lambda.
- **Hotload**: small edits may hotload in warm play, but structural changes or a failed
  script compile can leave a stale assembly; `compile_status` only covers `Code/`.
  Cold-start when you need to trust a script build (`probe-run --probe X` relaunches on
  scene changes). Editing `.csx` while playing can also drop tool-action callbacks
  registered in `OnStart` ("Dropping a callback that can't call the new code") — restart
  play before judging RMB/LMB tool input.
- **QA gotchas**: `Scene.GetAllComponents<T>()` skips disabled components (inspect the
  `TemporaryEffect` clone for `SpawnExplosion`); HUD hover needs a collider on the target;
  `ui-click --text` does not trigger tree rows (labels are `pointer-events:none`) — use
  row paths from `ui-dump`; slow scroll must call `OnMouseWheel`, not `ui-scroll`;
  `probe-run --until` must match the final summary (a broad marker stops mid-probe).

## HUD rules (from user feedback)

- Dark translucent neutral card (`rgba(20,22,26,.86)`), 232px, right of crosshair:
  title + state pill, sub line, big ammo + unit, 3 stat cells, heat bar for guns;
  bottom-left single tool-strip chip.
- **Centre pills**: `.aim-badge` `min-width: 48px; text-align: center`,
  `.aim-ammo-note` `min-width: 28px; text-align: center`. Short words like `FULL`
  looked left-shifted without this.
- **No redundant ammo-type pills**: gun cards keep the round pill (not in stats);
  crate/rack cards hide it — the sub line / `Round` or `Warhead` stat already shows it.
  Unlinked guns hide the pill too and show `· unlinked`.
- **Hover**: 200 ms dwell then 220 ms opacity/translate fade; changing target restarts dwell.
  The Armor Properties tool uses a 50 ms dwell for its armor/plain inspection card
  (badge, material, `cur / max mm`, thickness/ductility/health; plain props show the
  tool's thickness preview).
- **Ammo layout**: magazine guns `ready / crate` (`12 / 156`); direct-feed guns one big
  total (`ready + crate`) left-aligned, `rounds` lower/right, round pill far right
  (never centred; do not hide the unit).
- **Large counts**: step the ammo value down (`22/18/15/13px` by text length) and keep
  value + unit `white-space: nowrap`; `rounds` must never wrap vertically
  (`123820 / 123823 rounds` fits on one line).
- **Tool strip / Wirebox HUD**: show the bottom-left strip only when the **active**
  weapon is a Toolgun running ACE Menu/Armor (not `FindLocalToolMode`, which finds
  disabled modes on a holstered toolgun). Hide Wirebox's `wire_hud` ScreenPanel unless
  a non-ACE tool mode is active.
- **Link feedback**: the RMB link source stays outlined and the aimed candidate gets the
  hover outline until link/clear; RMB select/link/unlink/clear also calls `ShootEffects`.
  In Breen scripts use `ObjectHighlight.Show/Hide(outline, ...)` static calls, not the
  extension-method syntax.
- **Reload stat**: direct feed `Reload 7.35 s`; magazine guns `Mag reload 37.2 s`
  (base 2.2 s + 35 s swap), matching `RELOADING 37.2s`. Fresh load from empty is base
  only; the swap applies after firing (`MagazineSpent`).
- Blue = normal, amber `.warn`, coral `.danger`; colour only for state.
- Tool overlay labels: keep `Description`, `PrimaryAction`, `SecondaryAction`,
  `ReloadAction`, `ToolgunScreenText` short (`Spawn gun`/`Spawn crate`/`Spawn rack`,
  `Select / link (hold E to unlink)`, `Clear link selection`, `RACK`/`CRATE`/gun id);
  the stock overlay stays 1–2 lines and the toolgun text display is narrow. No
  fire/launch/reload actions in the tool.

## Visual QA recipe

```bash
# screenshot the stock tool sheet (354×534 at 1138×632)
tools/dev/probe-run packages/ace --equip ace_combat --menu-hold \
  --ui-shot docs/reports/screenshots/ui_armory_crate_config.png \
  --panel toolstab --dump /tmp/armory.json --dump-depth 24

# warm-editor loop for clicks/scrolls/state
tools/dev/editor-ctl play --pid <pid>; tools/dev/editor-ctl equip ace_combat --pid <pid>
tools/dev/editor-ctl menu on --pid <pid>
tools/dev/editor-ctl ui-click <tree-row path from ui-dump> --pid <pid>
tools/dev/editor-ctl ui-scroll 100 --panel .detail-pane --pid <pid>
tools/dev/editor-ctl ui-shot /tmp/crate.png --panel toolstab --pid <pid>
```

`--panel toolstab` crops the stock window; it does **not** include HUD overlays, popups
or in-world models — use a full `editor-ctl shot` for those. Current reference images:
`docs/reports/screenshots/ui_armory_*.png`, `ui_hud_*.png`, `ui_armor_sheet.png`,
`ui_armory_world.png`, plus Pass 3 `ui_armory_pass3_*.png`, `ui_hud_100mm*_*.png`,
`ui_84mmAT4_rw61_fallback.png` (historical stand-in), and `options_menu_client.png`,
`options_menu_server.png`, `options_menu_mobility_tree.png`,
`options_menu_missiles_tree.png`, `mobility_hud_fuel_pills.png` (2027-01-02).

## Known gaps (record, don't hide)

- **No spinning 3D model preview** in the gun/missile detail pane (GMod ACE had one).
  User explicitly deferred it (2026-12-16); S&box `ScenePanel` could host a `SceneWorld`
  later.
- Native `DropDown` remains avoided; legacy fixed crate rows remain for probes; HUD
  adopted rack/gun values plus new HUD layouts and `WireAceAmmoCrate.Active` are host-side
  and not two-client verified; 84mmAT4 now uses the packaged converted
  `models/weapons/w_rocket_launcher.vmdl` (HL2/GMod base-game mesh, not a custom AT4;
  the old `rw61` screenshot is history); wire ports remain partial
  (`FuseTime`/`ROFLimit`, rack ports); toolgun screen text is stock art and may clip;
  Mobility HUD aim cards exist (engine/gearbox/tank; engine card shows a color-coded
  fuel-type pill, Petrol amber / Diesel red / Electric cyan / Multifuel violet) and
  Options has Client/Server panes, but Explosives/Sensors/Crew/Extras sections and the
  remaining upstream Options entries are still missing.
