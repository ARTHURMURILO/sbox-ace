# Airburst fixes: floating crater marks + stale fuse timer detonating Contact shells

Date: 2026-12-22. Branch: `stable`. Status: **fixed and probe-verified** (red before,
green after). Release rebuilt.

Playtest report (203 mm HE, 95 m/s, Contact fuse, ~75 kg filler):

1. A mid-air fuse detonation with nothing struck left a crater-like impact mark
   hanging in the air.
2. Arcing 203 mm HE detonated early mid-flight despite Contact fuse.

## Bug 1 — floating crater on airbursts (fixed)

Root cause: `AceGun.ExplodeFuseAt` (gun Timed/Radio/Optical airbursts, APHE fuse)
synthesized an `AceShotFxEvent` at the detonation point with `Kind=World`,
`SurfaceKind="world"` and `Flags=0`. `HandleResolvedShotFx` then spawned a normal
surface impact mark there (`AceImpactFxBridge.SpawnImpact` → HE crater/blast mark),
and clients replayed the same fake impact. The real explosion already came from
`AceCombatEffects.DetonateHe`; the mark was pure decoration in the wrong place.

Fix:

- New `AceImpactFlags.Airburst = 32` (`AceShotFx.csx`).
- `ExplodeFuseAt` now sets `Detonated | Airburst`; the APHE-fuse event in
  `ResolveFlight` likewise; HEAT slug expiry (stops mid-air, no surface) also carries
  `Airburst`.
- `AceImpactFx.SpawnImpactResult` early-returns as suppressed (`airburst`) when the
  flag is set — no crater, no sparks, on host and clients. `AceExplosionFx` blast +
  sound from `DetonateHe` are unaffected. Real surface detonations (HE hitting
  armor/ground/props) keep their `Detonated` flag *without* `Airburst` and still get
  crater marks at the actual surface.

Known limit (unchanged): clients still get no explosion-blast replica for detonations
(host-local FX, same as before); they now simply get no mark either instead of a
floating crater.

## Bug 2 — stale 10 s fuse timer detonating Contact shells (fixed)

Root cause: `AceAmmoLoadout.FuseTimerSeconds` and `AceAmmoCrate.FuseTimerSeconds`
default to **10 s**. Gun adoption copies the timer unconditionally
(`FuseTimeSeconds = store.FuseTimerSeconds`, even when the adopted mode is Contact).
The analytic pending-shot path correctly gated self-detonation on
`FuseMode == "Timed"`, but the physical-shell spawn passed `FuseTimeSeconds` straight
into `AcePhysicalShell.Configure` — and the shell self-detonates whenever its fuse
seconds elapse, with no mode check. Result: every Contact HE shell from a linked
crate airburst at 10 s of flight. Fast flat-fire shells hit their target first and
nobody noticed; a 95 m/s lob (flight ~12 s) burst mid-air — the reported bug.

Fix: shell spawn now passes
`FuseMode == "Timed" ? FuseTimeSeconds : 0f` (mirrors the analytic gate). Wire
`FuseTime` gates are unaffected — they already imply Timed mode when > 0 on both
backends. Missile fuses already gate by mode in `AceMissileFlight` and were not
affected.

## Shell lifetime/range budgets (question answered, no change)

Yes, physical shells have a flight budget, and it differs per gun class. The lifetime
is `FlightMaxSubsteps × FlightStepSeconds` (set per shell at spawn); range is
`RangeInches`. ACE Menu tool-spawned guns (`AceCombatTool` feel setup):

| class | step | substeps | lifetime | range |
|---|---|---|---|---|
| artillery/howitzer/mortar (rps ≤ 1.5) | 8 ms | 6500 | **52 s** | 300000 in (**7.6 km**) |
| rotary (rps > 40) | 16 ms | 120 | **1.92 s** | 30000 in (762 m) |
| autocannon/HMG/MG (rps > 8) | 16 ms | 320 | **5.12 s** | 50000 in (1270 m) |
| other single-shot/low-rate | 8 ms | 800 | **6.4 s** | 80000 in (2032 m) |
| defaults (spawner/probe guns, no tool feel) | 2 ms | 20000 | 40 s | 20000 in (508 m) — range binds first |

Expiry behaviour (verified in probe): when lifetime or range runs out the shell is
**silently removed** (`Stop()` destroys shell + visual) — no detonation, no mark.
So lifetime expiry never explained the mid-air burst; the stale 10 s timer did. The
reported 203 mm gun is artillery-class (52 s / 7.6 km), far beyond a ~12 s lob.

Interference assessment on large S&box maps: mostly fine for artillery/tank guns.
The binding constraints are the high-RPM range caps (1270 m / 762 m — shells vanish
silently past them) and the 508 m default range on non-tool guns. Budgets exist to
bound concurrent live shells during sustained bursts (e.g. 22 rps × long flights);
ACE also removes bullets eventually (out-of-skybox after 100 s in GMod). Left
unchanged this pass; raising the high-RPM/default ranges is a possible follow-up if
long-range autocannon play feels cut off.

## Evidence

- `AceAirburstProbe` (new, `docs/reports/logs/ace_airburst_probe.log`):
  - **Before fix (red, 6 failed checks):** Contact + stale 0.35 s timer →
    `HE fuse detonation at 909.926,0,5784.263 after 0.352s`, explosions 1→2,
    marks 0→1. Timed airburst → marks 1→2 (floating crater).
  - **After fix (green PASS):** Contact shell still flying at 1.0 s (`activeShells=1`),
    range-stop silent; Timed airburst processed with marks 0→0; 0.2 s lifetime
    expiry silent (no explosion, no mark).
- `AceFuseProbe` regression **PASS** (`docs/reports/logs/ace_fuse_probe.log`): gun
  Timed/Radio airbursts, missile Timed adoption, wire Fuse Time gate all unchanged.
- Release rebuilt at the fix commit (`release/ace` gitignored; upload from there).
