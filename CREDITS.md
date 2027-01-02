# Credits & third-party notices

`sbox-ace` is an unofficial port of **ACE (Armored Combat Extended)** to S&box
Sandbox. All models, textures, sounds and gameplay ideas/designs originate from
ACE, apart from the 84mm AT4 base-game model/texture addition noted below; only
the S&box implementation is new.

## ACE (Armored Combat Extended)

- **Upstream:** [ACE-Project-Team/ArmoredCombatExtended](https://github.com/ACE-Project-Team/ArmoredCombatExtended)
  (Garry's Mod addon; originally by Mr Marty, maintained by the ACE Project Team).
- **Website / docs:** [acegmod.com](https://acegmod.com) · [wiki](https://acegmod.com/wiki)
- **Steam Workshop:** [Armored Combat Extended](https://steamcommunity.com/sharedfiles/filedetails/?id=3282568819)
- **Pinned reference used for the port:** commit `58f39fe7e4fb4de27ec74e53cbb5a294e02c18ae`.
- ACE is the direct successor to **ACF-2**; [ACF-3](https://github.com/ACF-Team/ACF-3)
  shares the same ACF lineage and was used for provenance comparison (commit
  `63cd21e9057224bef8869b86c46cc84fd5216a78`).

ACE is distributed under the MIT License:

```
MIT License

Copyright (c) 2022 Mr Marty

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

### Asset provenance and third-party content

The converted models, materials and sounds under `packages/ace/Assets/` come
from the ACE checkout above, apart from the 84mm AT4 base-game addition listed
below. Per-file provenance (first author, date and commit in ACE's git history) is recorded in:

- `assets-src/manifests/model-provenance.csv` (510 models; ACE contributors
  include Mr Marty, RDC, KemGus, RedDeadlyCreeper, Agentgollem and others)
- `assets-src/manifests/material-provenance.csv`
- `assets-src/manifests/sound-provenance.csv`
- `assets-src/manifests/asset-audit.json`
- `docs/reports/assets.md` and `docs/reports/asset-fidelity.md` (audit and gaps)

### 84mm AT4 model (base-game source asset, added 2027-01-02)

`packages/ace/Assets/models/weapons/w_rocket_launcher.vmdl` (and its
`w_rocket_launcher_bp0_m0.fbx`) and
`packages/ace/Assets/materials/models/weapons/w_rocket_launcher/w_rpg_sheet.{vmat,png}`
are **not** from the ACE repository. They replace upstream ACE's missing
`models/weapons/w_rocket_launcher.mdl` reference for the 84mm AT4 and were
extracted from the local Garry's Mod / Half-Life 2 VPKs (`hl2_misc_dir.vpk`,
`hl2_textures_dir.vpk`) and converted with the project's Source-to-S&box pipeline.
They are Valve / Garry's Mod base-game content, not ACE's MIT-licensed assets;
provenance notes for this addition are in
`docs/reports/playtest-fixes-2027-01-02.md` (issue 3).

Some ACE models reference external Half-Life 2, Counter-Strike: Source or
Garry's Mod materials that are **not** part of the ACE repository and are not
MIT-licensed. Where those references are missing, the converter substitutes
original fallback sheets or placeholder materials rather than copying Valve
textures (for example the launcher/autocannon sheets; see
`docs/reports/asset-fidelity.md`). Per-file authors are in the manifests
above; review `docs/reports/assets.md` before redistributing the converted
asset set. The active decision for this project is recorded in
`docs/decisions.md` (decision #8).

### Workshop preview art

The Workshop preview images in `docs/workshop/` reuse the ACE Workshop icon by
the ACE Project Team (from the ACE Canary Workshop item, `3333669763`; ACE is
MIT), with "UNOFFICIAL S&BOX PORT" and "EARLY ALPHA - WIP" labels added. The
unmodified icon is kept at `docs/workshop/ace_icon_original.jpg`.

## Ecosystem addons (not bundled)

The addon integrates with these external Workshop items; their code is not
redistributed in this repository:

- **Wirebox (BETA):** `3845705274`, by Marc (Marczukii). Apache-2.0. ACE
  exposes signal adapters (`packages/ace/Assets/ace/compat/wirebox/`) on top
  of its `WireComponent`/`WireNode` API.
- **Advanced Duplicator 3:** `3848112733` (roo) and `3859110213` (A R II O N). Used for
  dupe/paste persistence (`[Property]` round-trips, linked entities, wires). ACE works with
  either build; enable only one at a time (their saves use separate folders and both declare
  a global `AdvDupeFile` script class).
- **Building Tools:** `3856952480` (by kekobka).
- **Datum:** `3856840668` (by Dark Prxphet). Adopted toolchain standards; not rebuilt
  here.
- **S&box Sandbox** (`facepunch.sandbox`): the parent package and built-in
  tools (Toolgun, Spawnmenu, physics, etc.).

## S&box / Facepunch / Valve

S&box is a trademark of Facepunch Studios. Garry's Mod, Half-Life and
Counter-Strike are trademarks of Valve Corporation. This project is an
unofficial fan port and is not affiliated with or endorsed by Facepunch
Studios, the ACE Project Team or Valve.

## License of this port

The S&box port code in this repository is released under the MIT License; see [LICENSE](LICENSE).
