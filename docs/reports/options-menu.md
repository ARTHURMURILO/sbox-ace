# Options menu (ported from `experimental`)

Date: 2026-12-23. Branch: `stable`. Base: `545a781` + current working tree.
User request: bring the **Options** menu from `experimental` over once mobility was done.

## What was ported

- **ACE Menu > Options** section (host-local server settings, applied live). Ported from
  `experimental:packages/ace/Assets/ace/ui/AceArmorySheet.csx` (`BuildOptionsBranch`,
  `ToggleBoolOption`, `CycleNumberOption`, `NextPreset`) and `AceConfigModsProbe.csx`, adapted to
  the stable UI (which has extra Mobility/Context/fuel changes).
- Rows (click to toggle/cycle):
  - `Gunfire: ON/OFF` -> `AceServerConfig.GunFireEnabled` (existing fire gate in
    `AceCombatActions`/wire paths);
  - `Damage: ON/OFF` -> `DamageEnabled` (existing);
  - `Spalling: ON/OFF` -> `SpallingEnabled` (**newly wired** into `AceGun` penetration and HESH
    spall spawn gates);
  - `Spalling multiplier: 1/2/3/5` -> `SpallingMultiplier` (**new field**; passed through
    `AceDamageSpallMath.Compute` clamped 1..5, matching ACE `SpallMult`, including the 128 cap);
  - `Enforce points budget: ON/OFF` -> `EnforcePointsBudget` (existing spawner enforcement);
  - `Armor modifier: 0.5/1/2/5` -> `ArmorMod` (**newly wired** into `AceArmor` derived armour,
    clamped >= 0.01);
  - `Health modifier: 0.5/1/2/5` -> `HealthMod` (**newly wired** into `AceArmor` derived health,
    clamped >= 0.01).
- Clicking Options rows also shows an **Options detail pane** (current values + explanations);
  previously experimental only changed rows. Non-host clients see `Options > Host-only settings`
  and a detail note rather than editable rows (config is host-local and not synced, as in
  experimental).
- `AceServerConfig`: added `SpallingMultiplier = 1.0`; updated comments to mark
  `HealthMod`/`ArmorMod`/`SpallingEnabled`/`SpallingMultiplier` wired and `AmmoMod`/`RestrictInfo`
  still not enforced.
- Hooks taken from experimental, without pulling experimental's unrelated changes (e.g. its
  armor-wear removal or other mobility rewrite): only `AceArmor` modifier multiplication and
  `AceGun` spall multiplier/gate. `AceConfigModsProbe.csx` copied from experimental and extended
  with a spall-multiplier model check.

## Verification

- **`AceConfigModsProbe` PASS** live (`docs/reports/logs/options_menu_probe.log`):
  - baseline plate armour 50 mm / health 1023.423; with `ArmorMod=2`, `HealthMod=3` ->
    armour 100 / health 3070.268 (exact 2x / 3x);
  - spall math multiplier 1 -> count 100, multiplier 2 -> count 128 (capped);
  - config restored after the probe.
- **Real menu clicks** via `editor-ctl ui-click` on the Options tree (host):
  `Gunfire: ON` -> OFF, `Spalling: ON` -> OFF, `Enforce points budget: OFF` -> ON,
  `Armor modifier: 1` -> 2, `Health modifier: 1` -> 2, `Spalling multiplier: 1` -> 2; read back
  `gunfire=False damage=True spalling=False spallx=2 points=True armorx=2 healthx=2`; defaults
  restored afterwards. Log lines in `docs/reports/logs/options_menu_probe.log`.
- Screenshot `docs/reports/screenshots/options_menu.png` shows Options expanded with current
  values and the detail pane (`Gunfire: ON`, `Damage: ON`, `Spalling: ON`, `Spalling multiplier:
  1`, `Enforce points budget: OFF`, `Armor modifier: 2`, `Health modifier: 1`).
- Offline suites after the config hooks: mobility 3,402/0; damage 66,111/0; guns 5,168/0;
  points 200/0; lua-extract PASS; asset selftest OK.

## Limits / notes

- `AmmoMod` (upstream rack-refill bonus) and `RestrictInfo` remain recorded-but-unwired, as in
  experimental; debris/wind/recoil-push/legality fields are still not in the Options UI (they
  were not in experimental's menu either).
- Armor/Health modifiers apply when a prop's armour stats are (re)calculated (spawn, plate
  resize/edit, recalc); existing plates need a recalculation or respawn to pick up a change.
- Spalling gate/scale are host-side and apply to gun spalling; no client sync of config (same
  as experimental). Two-client UI/config sync untested.
- Options are host-local mutable runtime fields; they are not saved to disk and reset to
  defaults when the editor/session restarts (same as the experimental implementation).
- Single live spall-gate check (fire a shot with Spalling OFF) was not automated; the spall
  math multiplier is covered by the probe, the gate is a direct `SpallingEnabled` condition in
  the two `AceGun` spall branches.

## 2027-01-02 update — Options > Client / Server restructure

The raw ON/OFF tree rows described above were superseded in a playtest-fix pass. The tree now
contains `Options > Client` and `Options > Server` entries; selecting either fills the detail
pane with grouped controls (the same select-then-edit pattern as Ammo). The raw row helpers
(`OnOff`, `ToggleBoolOption`, `CycleNumberOption`, `NextPreset`) and the readout-only Options
table are gone.

- **Client pane** (new `AceClientConfig`, local-only, reset on session end): `Ambient overall
  sounds` slider (0-100%) wired into `AceAudio` playback, `Allow lighting rendering` checkbox
  gating ACE PointLights, `Draw mobility rope links` checkbox hiding/showing the drivetrain
  rope root. Upstream's tinnitus toggle and dupe-folder remount are not ported; the pane says
  so.
- **Server pane** (host-local, as before): `Enable gunfire`, `Enable damage`, `Enforce points
  budget`, `Health multiplier` / `Armor multiplier` sliders (0.1-10) and
  `Enable spalling` / `Spalling multiplier` (1-5). Non-hosts can select Server but see the
  host-only note.
- Live verification: screenshots `docs/reports/screenshots/options_menu_client.png` and
  `options_menu_server.png`; every toggle clicked through the UI; slider callbacks invoked
  through the live `SliderControl` panels; `AceClientOptionsProbe` PASS for volume scaling,
  explosion lighting gate and rope toggle. Evidence:
  `docs/reports/logs/options_menu_ui_2027-01-02.log` and
  `docs/reports/logs/ace_client_options_probe.log`.
- New tree guide lines (14 px indent, 3 px vertical guides per ancestor level, colored by depth:
  blue / amber / violet) are documented in `docs/reports/playtest-fixes-2027-01-02.md` and
  `docs/ace-ui-style.md`.

The earlier sections above remain as the 2026-12-23 record of the first Options port.
