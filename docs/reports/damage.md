# Damage / armor / ballistics port — T3-DMG report

**Status (2026-12-15):** pure model, data tables, golden fixtures and offline C#
golden tests are complete. S&box script compile/play validation is requested from the
Lead and not yet confirmed. Work is in `packages/ace/Assets/ace/damage/`,
`packages/ace/Assets/ace/data/guns/`, `tests/damage/`,
`tests/fixtures/damage/` and `tools/data-gen/`. No ACE, GMod or engine files
were modified and nothing was committed.

Reference: **ArmoredCombatExtended (ACE)**, commit `58f39fe7e4fb4de27ec74e53cbb5a294e02c18ae`
(clean worktree), MIT License © 2022 Mr Marty. All numeric behaviour was extracted by
executing that Lua under LuaJIT 2.1 with the shared GMod shim, not from ACE docs or
GMod wiki descriptions.

## Ported scope (V1-combat priority)

- All **9 armor materials** with their real `ArmorResolution` branches:
  `RHA`, `CHA` (Cast), `Alum`, `Cer`, `ERA`, `DU`, `Rub`, `Texto`, `Ti`.
- `ACE.CalcDamage` wrapper (LOS armor / LOS armor health / max penetration /
  caliber / per-type damage multiplier) and material lookup/legacy numeric map.
- `ACE.Kinetic`, `ACE.CalcPenetration`, `ACE.MuzzleVelocity`,
  `ACE.RoundShellCapacity`, `ACE.RicoProbability`, `ACE_CalculateHERadius`,
  `ACE_GetHitAngle`, `ACE_GetPostPenetration`, `ACE_CalcArmor` and the
  `ACE_Activate` health formula.
- `ACE_RoundImpact` + `ACE_PropDamage` flow for **prop armor targets**: damage,
  plate health/armour weakening, `Kill`, ricochet selection/application, the
  post-penetration contract and side-effect flags.
- **AP, HE and APHE round conversion** (`ACE_RoundBaseGunpowder` + the three
  `Round.convert` functions), including `getDisplayData` (MaxPen / BlastRadius /
  Fragments / FragMass / FragVel), round spec data (netid, LimitVel, Ricochet,
  DetonatorAngle, ShovePower, KETransfert) and display/UI inputs.
- **Spall parameters** from `ACE_Spall` (count, weights, velocity, area, fragment
  energy budget) and **HE initial metrics** from `ACE_HE` (radius, power, amp,
  fragment count/weight/velocity/area).
- Out of scope per approved decisions: E2/Starfall, mobility, GMod ACE dupe import,
  assets.

## Files

### Shipped `.csx` scripts (`packages/ace/Assets/ace/damage/`)

| file | contents |
|---|---|
| `AceDamageConstants.csx` | generated `const` mirror of the ACE globals used |
| `AceDamageTypes.csx` | ACE round-type string constants; `IsHeat`/`IsHe`/`Spall`; `ACE.CalcDamage` damage-multiplier switch; clamp helper; outcome strings |
| `AceDamageRandom.csx` | `AceDamageRandom` (System.Random, seedable, or scripted draw array); counts draws |
| `AceDamageMath.csx` | pure ballistics math and result classes (`AceDamageKineticEnergy`, post-penetration, etc.) |
| `AceArmorMaterial.csx` | `AceArmorMaterial` data class + `AceArmorMaterialRegistry` with fallback/legacy lookup |
| `AceArmorMaterialData.csx` | generated `AceArmorMaterialDatabase.Registry` (9 materials) |
| `AceArmorResolver.csx` | `AceArmorResolver.Resolve` — per-material armor resolution |
| `AceDamageResolver.csx` | `CalcDamage` wrapper and `ResolveRoundImpact` (plate update + ricochet + post-penetration) |
| `AceDamageSpall.csx` | `AceDamageSpallMath.Compute` |
| `AceDamageHe.csx` | `AceDamageHeMath.ComputeInitialMetrics` |
| `AceDamageRoundConversion.csx` | AP/HE/APHE conversion + display data |
| `AceDamageRoundSpecData.csx` | generated round spec tables (`AP`, `HE`, `APHE`) |

The scripts use no namespaces, enums, structs, generics, abstract classes, events,
reflection, `async`, or static properties. Static classes contain only `const` /
`static readonly` fields and static methods (per the Lead's S&box script findings).
All runtime data is embedded in generated `static readonly` fields; the JSON under
`Assets/ace/data/` is a reference/UI copy, not required at runtime.

### Reference data

- `packages/ace/Assets/ace/data/armor/armor_materials.json` — raw ACE material
  property tables (plus `has_armor_resolution`, `source_file`).
- `packages/ace/Assets/ace/data/rounds/rounds.json` — round metadata/spec fields.

### Tests and fixtures

- `tests/damage/AceDamageTests.csproj`, `Program.cs`, `run.sh` — offline .NET 9
  golden runner that compiles the exact `.csx` files.
- `tests/fixtures/damage/` — nine fixture files (details in `tests/damage/README.md`).
- `tools/data-gen/run_fixtures.sh`, `lua/generate_damage_fixtures.lua`,
  `generate_csx_data.py` — regeneration pipeline.

## Units and conventions (explicit)

| concept | convention |
|---|---|
| armor thickness, LOS armor, max penetration | **mm** |
| gun caliber / round lengths in conversion | **cm** (ACE gun data is cm) |
| resolver caliber / bullet `Caliber` | **mm** for `CaliberMm`; bullet `Caliber` is ACE's **cm** and is compared as `Caliber * 3.33 > ArmourMm` |
| areas | `FrArea` in cm²; the resolver's `PenArea` argument (`FrArea^0.85`) is passed by ACE into `ArmorResolution` under the misleading parameter name `FrArea` |
| kinetic energy object | `Kinetic` kJ, `Momentum`, `Penetration` (ACE `Energy` table) |
| `AceDamageMath.Kinetic` speed | **inches/second** (ACE divides by 39.37) |
| `AceDamageMath.MuzzleVelocity` | **m/s** |
| `AceDamageMath.RicoProbability` speed | **m/s** (ACE callers pass `MuzzleVel * VelScale`) |
| `ResolveRoundImpact.SpeedInchesPerSecond` | **in/s** (ACE `Bullet.Flight:Length() / VelScale` convention) |
| angles | degrees; `GetHitAngleDegrees` negates the flight vector and clamps to 89.999 |
| HE radius | `CalculateHERadiusSourceUnits` returns **Source units (inches)**; the UI's BlastRadius is metres (`weight^0.33*8`) |

`AceDamageResolver.CalcDamage` mirrors ACE and reconstructs caliber from `PenArea`
with ACE's literal `3.1416` divisor (so a 100 mm gun reports ~100.0013 mm).

## Armor semantics and preserved ACE quirks

The port keeps the original per-material branch structure and quirks; these were
found and pinned by the golden corpus:

- **All steel-like materials (RHA/CHA/Alum/Ti/DU)**: `ductilitymult = 2/(2 + d*1.25*1.5)`.
  Breach → penetration (squared damage) → non-penetration (linear damage).
  DU adds an `ACE.HE` cook-off when a breach or full overmatch occurs:
  `HEWeight = min(maxPenetration * 0.001, 30)`, filler = frag = HEWeight, blastPenMul 1.
- **CHA (Cast)** is the one steel-family material whose **breach branch omits
  `ductilitymult`** (`FrArea * resiliance * damageMult`); all other branches include it.
- **Alum** multiplies HEAT-family damage by `HEATMul = 5` (HEAT/THEAT/HEATFS/THEATFS).
- **Ceramic**: no breach branch; `dmul = losArmor/armor`, ×15 against HE/HESH only,
  ×4 plus a `concrete_break2` sound when fully penetrated; ductility multiplier is
  `4/(4 + d*1.25*1.5)`. `Frag` does **not** get the ×15.
- **Textolite**: ignores `damageMult` entirely; separate HEAT, HE+Spall+HESH, and
  kinetic sub-resolvers; non-penetration damage is squared in the HEAT and
  other-impact branches; HEAT non-penetration uses LOS armor (not LOS health); HEAT
  breach compares `maxPen > armor * HEATeffectiveness`. `Frag` is kinetic here.
- **Rubber**: HEAT branch has a dead `DmgResist` assignment overwritten by
  `local DmgResist = 1` (kept as 1); kinetic Spall swaps effectiveness to
  `spallresist` and non-penetration uses `Catchresiliance`; only exact type `HE`
  uses the HE-specific effectiveness; HE breach caliber is ×10. Rubber's HEAT
  non-penetration uses LOS armor (not LOS health) and squares the ratio.
- **ERA**: HEAT/HE/kinetic have distinct `blastArmor`, resiliance and sensor
  thresholds; HE/HESH/Frag never satisfy the penetration test and only detonate if
  health ratio < 0.15. On detonation the brick is removed (`EntityRemoved`), result
  is `Damage = 9999999999999`, `Overkill = clamp(maxPen - blastArmor, 0, 1)`,
  `Loss = clamp(blastArmor/maxPen, 0, 0.98)`; at most 3 explosions per tick
  (`ExplosionThrottled` when already ≥3 this tick), others still remove the brick.
  Otherwise it resolves with `NCurve`/`Neffectiveness`/`Nresiliance` and no
  ductility multiplier. `HEWeight = min(armor * 0.2, 200)`, blastPenMul 0.1.
- **Probability rolls** use the exact ACE sigmoid constants/clamps
  (`43.9445`, 0.0015..0.9985, /0.997); breach uses
  `clamp((caliber/armor/effectiveness - 1.3)/5.7, 0, 1)` (ERA fallback divides by
  `7-1.3`).

`ACE_CalcDamage`'s damage multiplier switch is also mirrored exactly, including its
quirk that only `"HEAT"` (not `THEAT`/`HEATFS`/`THEATFS`) gets `HEATDamageMult` 6 and
`Frag` gets 1.

## RNG and ordering

- ACE uses `math.random()` (float in [0,1)). Our `AceDamageRandom.NextUnit()` plays
  that role; each resolution consumes draws in this order:
  1. breach roll — **always drawn first** when the material has a breach branch,
     even if `maxPenetration <= armor` makes the breach condition fail;
  2. penetration roll (only if breach branch not taken);
  3. ricochet roll at the end of `ResolveRoundImpact` — drawn even when the angle
     test cannot pass, and even for missile-class guns (ACE leaves `ricoProb = 1`
     and still evaluates `ricoProb < math.Rand(0,1)`).
- Ceramic has no breach roll (one penetration roll); ERA detonation consumes no
  roll; `ACE_Spall` parameter math consumes none.
- `ResolveRoundImpact` computes the ricochet sigmoid from the **post-damage**
  armour value (ACE_PropDamage updates `Entity.ACF.Armour` before ACE computes
  ricochet), and requires `IsValid(Target)` to actually redirect the bullet. ERA's
  self-removal therefore makes `RicochetSelected = true` possible while
  `Ricochet` (applied) stays false.
- Because Lua's `math.Rand(0,1)` is `math.random()`, scripted RNG arrays and the
  recorded draw counts are compared per case.

## Side-effect contract (engine adapter must execute)

`AceArmorResolveResult` / `AceDamageRoundImpactResult` never touch entities,
physics, sounds, or explosions. They report intent:

| flag | meaning / engine action |
|---|---|
| `ExplosionRequested`, `ExplosionFillerMassKg`, `ExplosionFragMassKg`, `ExplosionBlastPenMul` | ACE would call `ACE.HE(entPos, up, filler, frag, owner, ent, ent, blastPenMul)`. DU uses blastPenMul 1; ERA 0.1. The HE blast target loop is **not** ported (see gaps). |
| `ExplosionThrottled` | ERA detonated but the per-tick explosion cap (3) suppressed the `ACE.HE` call; the brick was still removed. |
| `EntityRemoved` | ERA detonation: ACE calls `Entity:Remove()`. Remove the brick. |
| `ShatterSound` | Ceramic full penetration: play `physics/concrete/concrete_break2.wav`. |
| `Kill` | `ACE_PropDamage` kill (Damage >= Health); ACE then calls APKill/debris and does not lower Health. Engine destroys/handles the prop. |
| `RicochetSelected` / `Ricochet` | Selected is terminal for the post-penetration contract; `Ricochet` means the flight should be redirected and ricochet count incremented (<5 and target still valid). Vector reflection is engine-side. |
| `PostPenetration` | Use `Continue`; reuse `Remaining*` (and never reinterpret Overkill/Loss independently, per ACE's documented contract). |
| `TargetRemoved`, `TargetValidAfter` | convenience copies for the caller. |
| `Armor.Outcome` | diagnostic: breach / penetration / non_penetration / era_detonated. |

For the V1 first slice the simplest integration is: server armor component holds
material/ductility/health/maxHealth/armour/maxArmour; on a hit build
`AceDamageRoundImpactInput`, call `AceDamageResolver.ResolveRoundImpact`, then
apply flags. The explosion and spall dispatch are the next work items.

## Integration notes for Core

- **Call server-side only** and replicate results/state through your component
  events. Use one `AceDamageRandom` per world/component (seedable or scripted for
  tests); do not recompute damage on clients with a different RNG. `AceDamageRandom.Draws`
  is exposed for test/telemetry.
- **Armor state input**: ACE_Activate computes `Area`, clamps ductility to
  [-0.8, 0.8], then `Armour = ACE.CalcArmor(Area, ductility, mass/massMod)` and
  `Health = (Area/Threshold)*(1+ductility)`. The S&box area/mass extraction from the
  collider/mesh is an engine adapter (ACE used physics mesh surface area × 6.45 ×
  0.52505066107, else OBB face sum × 6.45). `AceDamageMath.CalcArmor/CalcHealth`
  are pure and golden-tested; the material lookup uses `AceArmorMaterialDatabase`.
  Health/armour updates on hits follow `ACE_PropDamage` (see `ResolveRoundImpact`).
- **Bullet/ordnance inputs**: `RoundType` must be the ACE identifier (`"AP"`, `"HE"`,
  `"APHE"`, `"HEATFS"`, `"Spall"`, …). `PenArea` is the bullet's converted
  `Data.PenArea` (`FrArea^0.85`), `Caliber` is the ACE cm caliber, `Ricochet`,
  `LimitVel`, `DetonatorAngle`, `ShovePower` come from round data, and
  `AngleDegrees` should be computed with `AceDamageMath.GetHitAngleDegrees(nx,ny,nz,fx,fy,fz)`
  from the impact normal and projectile flight. The pure model does not mutate
  bullet vectors; reflect the flight and increment the count when `Ricochet` is true.
- **ERA per-tick cap**: pass the number of ERA detonations already resolved this
  tick as `EraExplosionsThisTick`, increment it for every ERA detonation
  (including throttled ones), and reset each server tick / on the equivalent of
  ACE's 0.01 s timer. ERA's `ExplosionThrottled` tells you the explosion was skipped.
- **Health/armour sync and persistence**: material id, ductility, health, max health,
  armour and max armour are the state to replicate/persist. The pure model does not
  touch S&box networking, undo or dupe; use your component fields for AD3/custom
  persistence and schedule a dupe round-trip once the components exist.
- **Guns/ammo**: `AceDamageGunDefinition` maps the ACE gun fields
  (`caliber`, `gunclass` type, `round.maxlength/propweight/minproj*`).
  `AceDamageRoundConverter.Convert("AP"|"HE"|"APHE", gun, playerInput)` returns
  `AceDamageRoundData`; `GetDisplayData` gives UI numbers. Round definitions/specs
  are in `AceDamageRoundSpecData`. The pure model does not implement flight/drag/
  fuses; that stays with the projectile/ordnance system.
- **Data/authoring**: generated data lives in `.csx` scripts; JSON copies under
  `Assets/ace/data/` are for reference/tools/UI. If you prefer loading JSON at
  runtime, the data shapes are documented in `tests/fixtures/damage/*.json`.

## First combat scenarios (golden suite)

Representative verified cases (all computed by the real ACE Lua; IDs are in the
fixture files):

- **AP vs steel, breach**: `calc/RHA/AP/S2_50mm_0deg_pen1.2/low` — 50 mm RHA plate,
  0°, 120 mm of penetration, RNG 0.0. Damage 81.631, Overkill 10, Loss 0.833333
  (breach branch, one RNG draw). `impact/RHA/AP/I1_80mm_0deg/low_rico_hi` adds the
  plate bookkeeping: Damage 2.774, Health 100→97.226, Armour 80→78.890, bullet
  continues after penetration.
- **HE vs steel**: `calc/RHA/HE/S2_50mm_0deg_pen1.2/low` and
  `impact/RHA/HE/I1_80mm_0deg/low_rico_hi` — same armor branch as AP (HE damage
  multiplier is also 2), Loss 1 in the impact case (no penetration) so
  `PostPenetration.Continue` is false.
- **Angled ceramic**: `calc/Cer/HE/S4_50mm_60deg_pen1.5/low` — ceramic's angular
  `dmul` makes the non-penetrating HE hit deal 4512.727 damage at 60° (Loss 1).
- **ERA vs HEAT**: `calc/ERA/HEAT/S3_50mm_0deg_pen5/low` — detonates: Damage
  9999999999999, Loss 0.98, zero RNG draws, brick removed, one `ACE.HE` call
  (filler = frag = 10 kg, blastPenMul 0.1).
- **Rubber vs spall**: `calc/Rub/Spall/S2_50mm_0deg_pen1.2/low` — rubber's spall
  effectiveness (0.15) and catch-resiliance path: Damage 0.2857, Overkill 21.977,
  Loss 0.6337.
- **DU overmatch cook-off**: `calc/DU/AP/S3_50mm_0deg_pen5/low` — 250 mm
  penetration vs 50 mm DU: Damage 4.386, Loss 0.7587, one `ACE.HE` call recorded.
- **Ricochet**: `impact/RHA/AP/I3_50mm_85deg/low_rico_hi` — 100 mm AP at 85° on
  50 mm RHA: the hit still deals 11.261 damage but the bullet is redirected
  (`Ricochet=true`, count 1, Loss 0.8), `PostPenetration.Continue=false`.
- **Kill**: `impact/DU/AP/I5_30mm_kill/low_rico_hi` — Damage 4.569 ≥ health 0.1:
  `Kill=true`, Health/Armour left at 0.1/30 (ACE_PropDamage kills without
  subtracting health), post-penetration still continues.

## Verification

Golden fixtures were generated from ACE `58f39fe` using LuaJIT 2.1 with Core's
`tools/lua-extract/lib` shim. Offline test run (2026-12-15):

```text
$ tests/damage/run.sh     # ~/.dotnet/dotnet 9.0.319, net9.0
ACE damage golden tests
[constants] checks=76 failures=0
[materials] checks=505 failures=0
[ballistics] checks=551 failures=0
[calc_damage] checks=17523 failures=0
[round_impact] checks=32813 failures=0
[round_convert] checks=5929 failures=0
[round_reference] checks=36 failures=0
[spall] checks=1398 failures=0
[he_metrics] checks=148 failures=0

TOTAL checks=58979 failures=0
```

The test project compiles the exact shipped `.csx` files with the .NET 9 SDK, so
this also proves the pure C# compiles outside S&box. Fixture generation found and
fixed three issues during development: Cast's missing `ductilitymult` on breach,
missile-gun ricochet rolls still being consumed, and a fixture-generator boolean
encoding bug.

**S&box compile check (Lead-run, confirmed):** after a clean reopen the ACE project
console shows **zero `.csx` diagnostics** for the full 13-file damage set; the
editor had earlier reported `IsCompiling=false`, `LastCompileSucceeded=true`,
`LastCompileErrors=0` and `read_console` filtered on `scripts/` and `damage` found no
matching diagnostics. The editor also generated `.csx.meta` files, i.e. indexed the
scripts. The large `static readonly` initializers compiled.

**S&box script runtime capabilities (Lead-run inline probe, confirmed):**
`new System.Random(123)` and throwing/catching `InvalidOperationException` both work
inside S&box script modules (logged `[McpRandomProbe] 98:probe`). `AceDamageRandom`
therefore needs no LCG/callback fallback for availability reasons. **Still not
verified:** executing the damage classes themselves inside a live S&box play session
(the Lead's Damage runtime probe will cover this) and multiplayer/dupe wiring.

## Known gaps and follow-ups

1. **HE blast target loop (ACE_HE) not ported** — LOS/target discovery, area share,
   feathering, blast penetration, fragment damage application, cook-off chain and
   explosion push/vignette remain engine-side. Only the initial metrics are ported;
   `AceDamageHeMath.ComputeInitialMetrics` matches ACE's prefix. Needed for the
   first combat slice's explosive damage.
2. **Spall trace/recursion not ported** — `AceDamageSpallMath.Compute` covers the
   parameters; ACE_SpallTrace's raycasting, spread, visited-set and depth budget
   belong in the S&box trace/impact adapter.
3. **Target-kind damage not ported** — ACE_Damage's Squishy (players/NPCs),
   Vehicle and SpecialDamage/`func_breakable` paths and `ACE_Check`/activation are
   engine-coupled. The port covers prop armor plates.
4. **Other round conversions** — only AP/HE/APHE. HEAT/HEATFS/THEAT/THEATFS,
   APDS/APFSDS, HVAP, HESH, HP, FL conversions, HESH-specific spalling, HEAT slug
   behavior and heaters/missiles are not ported. The armor resolver already accepts
   their type strings.
5. **Flight model / hooks / effects** — ACE.CalcBulletFlight, fuses, KEShove,
   APKill/HEKill debris, ACE_BulletDamage/ACE_OnDamage hooks, effects and audio
   beyond the `ShatterSound` flag are out of scope here.
6. **ACE quirks documented for UI** — HE display `FragVel` uses ×1000 while
   ACE_HE's actual fragment velocity uses ×50000 (both mirrored faithfully);
   `BlastRadius` display is metres while `CalculateHERadiusSourceUnits` is Source
   units; `NormalizationFactor` and other uncalled constants are recorded but not
   used.
7. **S&box runtime** — script compilation passed and `System.Random` /
   `InvalidOperationException` are confirmed available in script modules (see
   Verification). Still pending: a live Damage runtime probe, server component
   wiring, sync, undo and dupe persistence (Core's next steps). No E2/Starfall, no
   mobility.

## Provenance / licence

All behavioral code is a port of files from ArmoredCombatExtended (ACE), MIT
License, Copyright © 2022 Mr Marty: `lua/autorun/acf_globals.lua`,
`lua/acf/shared/sh_ace_functions.lua`, `lua/acf/shared/rounds/ace_roundfunctions.lua`,
`lua/acf/shared/rounds/round{ap,he,aphe}.lua`, `lua/acf/shared/armor/*.lua`,
`lua/acf/shared/sh_ace_loader.lua` (gun class/definitions helpers),
`lua/acf/server/sv_acfbase.lua`, `lua/acf/server/sv_acfdamage.lua` and
`lua/acf/shared/guns/cannon.lua` (100mmC/37mmC/120mmC gun data used in fixtures).
No assets were copied. ACE includes vendored/third-party content elsewhere in its
tree; that was not touched here. Fixture generator and data headers record the ACE
commit; re-check licences before redistributing any vendored ACE content later.

## Runtime slice update (task-13, 2026-12-15)

The pure model now has a live runtime consumer: `AceArmor`/`AceGun`/
`AceCombatSystem`/`AceCombatSelfTest` under `packages/ace/Assets/ace/combat/` (see
[combat.md](combat.md)). The probe passed live in the clean ACE editor — AP
penetration damage 81.631 matches golden case `calc/RHA/AP/S2_50mm_0deg_pen1.2/low`
exactly, plus double penetration, 85° ricochet, HE detonation (blast placeholder),
kill and cleanup. Integration adjustments vs the notes above: the per-world RNG
lives in `AceCombatSystem` (`SetSeed`/`SetScriptedRolls`, ERA tick counter);
`AceArmor.ApplyRoundImpact` fills armor state itself and applies the side-effect
flags (ERA → `GameObject.Destroy()`, kill → destroyed + colliders disabled,
shatter/explosion → placeholder logs). HE blast loop and spall traces remain the
documented next work; no changes to the golden model were needed.

## Task-18 runtime update (2026-12-15)

HE blast and spall are now real runtime effects (`AceCombatEffects`): `ACE_HE`'s
target loop (LOS, area share, feathering, blast `"HE"` + frag `"Frag"` CalcDamage
calls, LoopKill rescans, push) and `ACE_SpallTrace` (jittered segments,
spallresist divide + floor, post-penetration carry-over, visited-set termination)
run against AceArmor parts via the new `AceArmor.ApplyCalcDamage` entry, backed by
a shared pure `AceDamageResolver.ApplyPropDamage` helper (golden suite unchanged:
58,979/0). DU/ERA explosion intents execute through `AceCombatSystem`'s detonation
queue (pumped at the end of `AceGun.TryFireFrom`). Remaining placeholders: debris
bodies, shatter sound, crit-ent blast precheck/retry (no runtime crit ents yet),
and the AD3/two-client evidence pending Integration stages + a Lead live slot.
Details in [combat.md](combat.md).

## Task-23 update (2026-12-15)

Round conversions extended to HEAT, HEATFS, THEAT, THEATFS, APDS, APFSDS, HVAP,
HESH, HP and FL (354 golden cases; suite now **64,461 checks / 0 failures**),
including HEAT ConeCalc/filler quirks (`/1450` filler density divisor, unclamped
first-pass cone, slug mass ×16 / MV ÷4), per-gun-class subcaliber tables for
APDS/APFSDS, HP's right-associative `^` pen-area quirk, and FL `LengthAdj=0.5`.
Runtime: HEAT slug state machine (carrier detonation → slug with air-gap decay,
0.95 layer factor, family spall quirks, fuse budgets; THEAT two-stage), APHE
distance-based fuse, HESH threshold + impact-mass gate (shockwave spall
approximated), FL firing rejected with a clear error (conversion only).
Live depth-probe verification pending a Lead slot; details in [combat.md](combat.md).
