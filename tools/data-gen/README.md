# Damage fixture generation

Computes the golden fixtures for the ACE armor/ballistics port by running the **real**
ACE Lua from the read-only reference checkout (`../ArmoredCombatExtended`) under
LuaJIT with the GMod shim in `tools/lua-extract/lib` (Core's harness). No ACE source
is modified.

## Pipeline

```bash
# from the sbox-ace repo root
tools/data-gen/run_fixtures.sh                  # ACE Lua -> tests/fixtures/damage/*.json
python3 tools/data-gen/generate_csx_data.py     # fixtures -> generated damage data .csx
python3 tools/data-gen/generate_ammo_crates.py  # ACE Lua -> crate fixture + generated .csx
python3 tools/data-gen/generate_missiles.py     # missile fixture -> generated .csx
tests/damage/run.sh                            # C# golden tests (needs .NET 9 SDK)
```

`run_fixtures.sh` requires `luajit` (installed) and the ACE checkout (env `ACE_REPO`
to override; default `../ArmoredCombatExtended` relative to this repo). It
records the ACE commit and whether the checkout was dirty in each fixture's `meta`.

## What the Lua generator does

- Loads `acf_globals.lua`, translation packs, `sh_ace_loader.lua`,
  `sh_ace_functions.lua`, `ace_roundfunctions.lua` via Core's `ace.lua`/`gmod.lua`.
- Loads `guns/cannon.lua`, `sv_acfbase.lua`, all nine `shared/armor/*.lua` files and
  `roundap.lua`/`roundhe.lua`/`roundaphe.lua`.
- `sv_acfdamage.lua` cannot be loaded whole under plain LuaJIT 2.1 because ACE uses
  GLua's `continue` statement. The generator extracts just the functions it needs
  from the source text: `ACE_CalculateHERadius`, `ACE_GetHitAngle`,
  `ACE_GetPostPenetration`, `ACE_RicochetVector`, `ACE_RoundImpact`, `ACE_Spall`
  and the pure prefix of `ACE_HE`. CRLF line endings are normalised first.
- Test-only instrumentation: a capture hook + early return is inserted after the
  numeric prefix of `ACE_Spall` and `ACE_HE` (their trace/explosion loops are
  engine-coupled and use `continue`). Everything captured is the unmodified ACE
  expression.
- `math.random()` is replaced by a per-case scripted queue; consumed draws are
  recorded. GMod's `math.Round`/`math.Clamp`/`math.Rand` semantics come from the
  shim (GMod `math.lua`: `floor(num * 10^idp + 0.5) / 10^idp`).
- Stubs: engine-only side effects of armor resolution are recorded instead of
  executed (`ACE.HE`, `Entity:Remove`, `Entity:EmitSound`, timers). For round-impact
  cases, `ACE_Damage` is routed to the real `ACE_PropDamage` so armor resolution and
  plate health/armour bookkeeping run; `ACE_APKill`, `ACE_KEShove` and
  `GetPhysicalParent` are no-ops, and `IsValid` treats a removed fake entity as
  invalid exactly like GMod. `VectorRand()` is fixed to zero because ricochet flight
  spread is visual/flight randomness not represented in the damage result.

## Outputs

- `tests/fixtures/damage/armor_materials.json` — raw material property tables.
- `tests/fixtures/damage/reference_constants.json` — ACE globals used by the port.
- `tests/fixtures/damage/ballistics_cases.json` — pure math function cases.
- `tests/fixtures/damage/calc_damage_cases.json` — `ACE_CalcDamage` corpus.
- `tests/fixtures/damage/round_impact_cases.json` — full `ACE_RoundImpact` corpus.
- `tests/fixtures/damage/round_convert_cases.json` — AP/HE/APHE conversion + display.
- `tests/fixtures/damage/rounds_reference.json` — round metadata/spec fields.
- `tests/fixtures/damage/spall_cases.json` — spall parameter math.
- `tests/fixtures/damage/he_metrics_cases.json` — `ACE_HE` initial metrics.
- `tests/fixtures/damage/squishy_cases.json`: `ACE_SquishyDamage` damage and dummy armor for player/HE targets.

`generate_csx_data.py` emits `AceDamageConstants.csx`, `AceArmorMaterialData.csx`
and `AceDamageRoundSpecData.csx` under `packages/ace/Assets/ace/damage/`.
`generate_ammo_crates.py` and `generate_missiles.py` emit `AceAmmoCrateData.csx`
and `AceMissileData.csx` under `packages/ace/Assets/ace/combat/`. The shipped model
embeds these tables so it has no runtime JSON/loader dependency; the JSON fixtures
under `tests/fixtures/damage/` are the source of truth and are not duplicated into
the addon package.

## Caveats

- Fixture values come from LuaJIT 2.1 executing the ACE code under the GMod shim,
  not from a live Garry's Mod process. The numeric code paths ported here use only
  basic Lua math; the shim's rounding semantics were checked against GMod's
  `garrysmod/lua/includes/extensions/math.lua`.
- `sv_acfdamage.lua` extraction relies on top-level functions ending with a
  column-0 `end`. Re-run the generator after updating ACE and inspect the diff if
  ACE reformats those files.
- The scripted RNG queues only cover damage + ricochet-selection draws. If future
  ACE code consumes extra draws before the captured point, generation fails loudly
  with "scripted RNG queue exhausted".
