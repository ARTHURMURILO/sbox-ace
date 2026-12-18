# Damage golden tests (offline)

Runs the pure C# damage model against fixtures computed by executing the real ACE
Lua reference. The test project compiles the **exact same `.csx` files** that ship
in `packages/ace/Assets/ace/damage/`, so any compile error or behaviour drift in
the addon scripts is caught here without launching S&box.

## Run

```bash
# from the sbox-ace repo root
tests/damage/run.sh
# or
~/.dotnet/dotnet run --project tests/damage/AceDamageTests.csproj
```

.NET 9 SDK is installed at `~/.dotnet/dotnet` (not on PATH). Tests need no engine
assembly. A pass prints family summaries and exits 0; any mismatch exits 1.

## Fixtures

`tests/fixtures/damage/` (generated; see `tools/data-gen/README.md`):

| file | contents | cases |
|---|---|---|
| `armor_materials.json` | all 9 ACE armor property tables | 9 materials |
| `reference_constants.json` | ACE globals used by the port | 76 numeric constants |
| `ballistics_cases.json` | Kinetic / CalcPenetration / MuzzleVelocity / RoundShellCapacity / RicoProbability / CalculateHERadius / GetHitAngle / GetPostPenetration / CalcArmor | 251 cases |
| `calc_damage_cases.json` | `ACE_CalcDamage` for every material × 8 round types × 8 scenarios × 3 roll scripts, plus ERA per-tick cap cases | 1,731 |
| `round_impact_cases.json` | `ACE_RoundImpact` (calc damage + prop health update + ricochet + post-penetration) for 9 materials × 5 types × 7 scenarios × 4 roll scripts | 1,260 |
| `round_convert_cases.json` | AP / HE / APHE `convert` + `getDisplayData` for 6 guns × player-input sets | 204 |
| `rounds_reference.json` | round metadata/spec fields observable on conversion | 3 |
| `spall_cases.json` | `ACE_Spall` pure parameter math across materials/KE/caliber/SpallMult | 166 |
| `he_metrics_cases.json` | `ACE_HE` initial metrics | 21 |
| `squishy_cases.json` | `ACE_SquishyDamage` damage and dummy-target armor for torso/head/arm/leg, masses, health caps and blast/frag-like energies | 21 |

Total: **66,093 checks** across constants, materials, math, armor, hits, rounds,
spall, HE metrics and squishy player damage (see `docs/reports/player-he.md` for
the latest run).

## What is compared

- Every numeric field with tolerance `1e-9 * max(1, |actual|, |expected|)`
  (JSON values are round-tripped at 17 significant digits).
- RNG draw counts per case (proves the C# draws at the same points as ACE).
- Armor side effects: recorded `ACE.HE` calls (filler/frag/blastPenMul), entity
  removal, and ceramic's `EmitSound` path. The C# API reports them as flags.
- Round conversion returns every primitive ACE field returned by `convert`
  (including Id/Type from ServerData) and `getDisplayData`.
- Full-pipeline impacts: Damage/Overkill/Loss, Kill, Ricochet/RicochetSelected,
  ricochet count, post health/armour, PostPenetration contract fields, effect
  flags and RNG draws.
- Squishy targets: `ACE_SquishyDamage` TakeDamage amount plus the dummy RHA target
  armor (BoneArmor + FleshThickness) that feeds the HE power-loss accounting. The
  fixture target is a non-player squishy because the S&box mapping passes
  bodyArmorMm = 0 and lets stock `Player.OnDamage` subtract flat `Player.Armour`.

## Notes

- The model uses ACE **string** round type identifiers (`AP`, `HE`, `HEATFS`, …)
  rather than an enum, mirroring the Lua branch tables.
- `AceArmorMaterialDatabase`, `AceDamageConstants` and `AceDamageRoundSpecData`
  are generated C# data tables; tests validate them against the raw extraction
  before using them.
- The harness itself is normal compiled .NET (generics/reflection/JSON allowed);
  the shipped `.csx` scripts avoid those features per the S&box script
  restrictions.
