# ACE UI: click-to-edit numeric slider readouts (2026-12-29)

Follow-up to the gearbox-tune pass (`9ded55d`), from the user request:

> *"can you make so you can click on the numbers in here and edit them manually! (For more
> accurate tuning and stuff by manually typing it out) — and this would make the slider also
> visually self adjust ... Correct hitbox - no mistakes"*

The request applies **ACE-wide**: every numeric slider readout in the tool sheets is now a
clickable hitbox that turns into an inline numeric field.

## What it does

- **Shared control:** `packages/ace/Assets/ace/ui/AceInlineNumber.csx` (`AceInlineNumber : Panel`)
  replaces the plain `slider-val` label beside slider rows. It is the hitbox: padded, `pointer-events:
  all`, `cursor: text`, hover pill and blue editing highlight (`ace_ui.scss` `.slider-val-btn`).
- **Click a number:** the value label is swapped for a right-aligned `TextEntry` in the same
  header slot. The field starts empty with the current value as a placeholder (typing a full new
  value is immediate — no select-all step). Another readout clicked while editing commits the
  first edit (if text was typed) and opens the second; focus is re-requested during a short grace
  window so switching works reliably.
- **Commit rules:** **Enter** or losing focus/clicking away commits. Typed values are parsed
  (invariant; a comma decimal is also accepted), checked for NaN/Infinity, rounded to at most 6
  decimals, clamped to the control's min/max (and any owner/model clamp), then applied through the
  same callback as dragging. **Empty or invalid input closes without changing the value.**
  (Escape also blurs the field and therefore commits typed text, or does nothing if empty; there is
  no separate cancel key.)
- **Precision vs. dragging:** dragging still snaps to `SliderControl.Step` (e.g. 0.01 gear ratios,
  50 rpm, 0.5 in dims). Typing does **not** snap to Step, so players can enter e.g. `0.123456`,
  `12.25 in`, `123.45 mm` when the underlying model/data supports it. The slider handle is moved to
  the committed value (`slider.Value = actual`) and all linked readouts/stats refresh; the slider
  itself remains the same control (handle self-adjusts visually and functionally).
- **Correct-hitbox notes:** the whole readout panel (not just the glyphs) is clickable; nested
  label has `pointer-events: none`; about 88x34 CSS (roughly 52x20 screen px at the 1138x632 game
  window) with 8px horizontal padding, so misses beside short numbers still land on the hitbox and
  never on the slider track below. The field sits in the header, apart from the track.
- **Empty-blur guard:** S&box numeric `TextEntry` normalizes an empty field to `0` on blur, which
  made "open a readout, click another without typing" write 0. The inline field sets
  `Numeric = false` (validation/clamping is done on commit) and commits focus-loss using a
  per-frame snapshot of the focused entry text (`_lastText`), so an untouched editor closes without
  changing the value. The guard kept the previous value on click-away in live tests.

## Coverage (all ACE sheets)

| Sheet / selection | Editable readouts |
|---|---|
| ACE Menu → Mobility → **Gearboxes** | Gear 1..N ratio, automatic reverse ratio, final drive; CVT reverse ratio, Min/Max target RPM, final drive. Gearbox stats (`Ratios`, `Final drive`, `Reverse`, `CVT target`, detail notes) use up to 6 trimmed decimals. CVT min/max coupling still syncs both sliders/readouts after a typed value. |
| ACE Menu → Mobility → **Engines** | No numeric sliders (read-only stats). |
| ACE Menu → Mobility → **Fuel Tanks** | Length / Width / Height (inches). Typed input passes through `AceFuelTankComponent.ClampDimension` (0.1 in rounding, 5-250 clamp); the readout and slider show the applied value (e.g. typing `12.34` → `12.3 in`). |
| ACE Menu → **Ammo** (round + crate) → Crate Config | Crate Length/Width/Height; gun/missile fuse settings (fuse time, radio/beam/overshoot distance, detonation altitude, probe depth, plunge delay, fuse arming delay); loadout sliders — Propellant length, Projectile length, HE filler volume, Sub-caliber size, Detonation fuse delay, Crush cone angles (1st/2nd), HE filler distribution. Loadout values still pass through the round converter; the readout/handle show the resulting legal value. **HE filler distribution** is displayed `first/second %` (e.g. `70/30`) and typed as the second share percent (`30` → `70/30`). |
| ACE Menu → **Missiles** (Crate Config) | Same fuse/loadout controls when present for the selected missile. |
| **ACE Armor Properties** | Thickness (1-5000 mm, decimals allowed and shown in the readout; the log-mapped slider handle moves to the typed value) and Ductility (-80..+80%, one/two decimal display as typed). Material presets still rebuild the sheet. |
| ACE Menu → **Options** | No sliders (rows are click-to-toggle/cycle); unchanged. |

Reading layout note: the detail pane scrolls; readouts below the visible area work programmatically too,
but a real mouse click must be on the visible (scrolled-in) readout; tests scrolled the pane where
needed.

## Live QA (dev editor + release/stable smoke)

Dev editor (pid 114281, `packages/ace`), real kwin mouse/keyboard and `editor-ctl` checks:

- **Hitbox click:** real mouse click on the Gear 1 ratio number opened the inline field; typing
  `0.123456` + Enter committed; readout `0.123456`, stats `Ratios = 0.123456 / 0.2 / 0.3 / -0.1`,
  tool `GearboxTuneCsv = final=0.5;gears=0.123456,0.2,0.3,-0.1;...`; slider handle moved.
- **Clamp:** typing `9` for a gear ratio applied `2` and readout/stat showed `2`.
- **CVT coupling:** typing `1000` for Max target RPM with Min 3000 applied `cvtmax=3100`; readouts
  showed `3000 rpm` / `3100 rpm`, stat `3000 - 3100 r` and tool CSV `cvtmin=3000;cvtmax=3100`.
- **Generic AddSlider:** typing `12.34` for fuel Length applied `12.3 in` (readout + tool
  `FuelTankLengthIn=12.3`); typing `12.25` for crate Length applied `12.25 in` (tool
  `CrateLengthIn=12.25`, not snapped); Fuse sliders use the same helper.
- **Loadout slider:** after scrolling, typing `0.25` for Propellant length applied `0.25 cm`
  (tool `PropLengthCm=0.25`); typing an above-maximal value was clamped by the converter.
  `HEAT`/`THEAT` loadout lists expose cone/delay/HE filler; `THEAT` HE filler distribution typed
  `30` applied `healloc=0.3` and showed `70/30`.
- **Armor sheet:** typing `123.45` mm applied `ThicknessMm=123.45` and showed `123.45 mm` with the
  slider handle ~68% along the log-mapped track; typing `-33.5` applied `Ductility=-33.5` and
  showed `-33.5%` with the handle left of centre.
- **Click-away / empty guard:** opening Gear 2 (value `0.777`) and clicking Gear 3 without typing
  left Gear 2 at `0.777` and moved editing to Gear 3; typing `0.55` in Gear 1 then clicking Gear 2
  committed Gear 1 `0.55` and opened Gear 2 at its previous value. (Before the empty-blur guard
  this wrote `0` to the untouched value.)
- **Out-of-range / invalid:** out-of-range clamps as above; invalid/empty input is rejected by the
  parser and leaves the old value (no apply callback).
- **No runtime errors:** editor check 0 errors / 0 script diagnostics; console swept for
  `Exception when calling`/`Breen.ScriptException` during the flows (none).

Release/stable smoke (rebuilt `release/ace`, `ACE - Unofficial S&box Port (Early Alpha)`):
run the same typed gearbox value and Armor Properties values in the clean profile; screenshots
below come from that build. Evidence: `docs/reports/logs/ace_editable_readouts_ui.log`,
`docs/reports/screenshots/mobility_gearbox_typed.png`,
`docs/reports/screenshots/armor_editable_readouts.png`; the gearbox slider UI log/screens from
`9ded55d` remain valid.

## Implementation files

- `packages/ace/Assets/ace/ui/AceInlineNumber.csx` — new shared hitbox/editor widget.
- `packages/ace/Assets/ace/ui/AceArmorySheet.csx` — `AddNumberReadout`, gearbox slider rework
  (6-decimal display, typed path not step-snapped), `AddSlider` + fuel read-back, loadout rows incl.
  HE allocation percent mapping.
- `packages/ace/Assets/ace/ui/AceArmorSheet.csx` — thickness/ductility readouts switched to the
  widget, decimal-aware formatting, slider handle sync.
- `packages/ace/Assets/ace/ui/ace_ui.scss` — `.slider-val-btn` hitbox/hover/editing styles and
  `.slider-entry` inline field styles (shared by both sheets); slider header alignment centered.

## Known limits

- One-line numeric entry only; no arithmetic expressions, units, or range sliders. Units are shown
  on the readout, not accepted in the typed field (e.g. type `12.3`, not `12.3 in`).
- Typing is limited to 6 decimals (float) and to the slider's min/max plus the owner callback's
  own clamp; loadout converters may round/clamp back to a legal value.
- Escape is not a dedicated cancel: it blurs the field and commits typed text (empty stays
  unchanged). Enter and clicking away are the documented apply actions.
- Values rebuilt by a converter/selection change update the readout; an editor open during such a
  rebuild is discarded with the old pane (normal selection rebuild).
