// Regression probe for the BOMB filler measurement fix (2026-12-23 playtest):
// upstream bomb defs scale length down to fit crates but keep real weight, so the
// cylinder-volume filler cap stranded a 1000 kg bomb at ~256 kg of filler. For
// BOMB-class specs the converter now derives the filler ceiling (55% of weight)
// and projectile mass from the authoritative spec weight.
//
// Run:
//   tools/dev/probe-run packages/ace --probe AceBombFillerProbe \
//     --until 'AceBombFillerProbe: (PASS|FAIL)' --wait 0.3 --allow-dirty \
//     --log docs/reports/logs/ace_bomb_filler_probe.log
//
// Markers: "[ACE] AceBombFillerProbe: PASS — ..." / "... FAIL — ...".
using System;

public sealed class AceBombFillerProbe : Component
{
	bool _done;
	int _failures;

	void Info( string message )
	{
		AceLog.Info( "AceBombFillerProbe: " + message );
	}

	void Check( bool ok, string label )
	{
		if ( ok ) Info( "check ok - " + label );
		else
		{
			_failures++;
			Info( "check FAILED - " + label );
		}
	}

	static AceDamageRoundData ConvertFull( string weaponId, double propCm, double projCm )
	{
		AceDamageRoundInput input = new AceDamageRoundInput();
		input.PropLengthCm = propCm;
		input.ProjLengthCm = projCm;
		input.FillerVolume = 1.0e9; // absurd input: converter must clamp to its ceiling
		return AceInfo.ConvertRound( weaponId, "HE", input );
	}

	protected override void OnUpdate()
	{
		if ( _done || !Game.IsPlaying ) return;
		_done = true;
		try
		{
			RunChecks();
		}
		catch ( Exception ex )
		{
			_failures++;
			Info( "exception: " + ex.Message );
		}
		if ( _failures == 0 )
			Info( "PASS — BOMB filler ceiling derived from spec weight (1000 kg bomb > 540 kg filler), non-BOMB unchanged" );
		else
			Info( "FAIL — " + _failures + " check(s) failed" );
	}

	void RunChecks()
	{
		// 1000 kg bomb: old cylinder cap was ~256 kg at the physical 227 cm length.
		AceDamageRoundData big = ConvertFull( "1000kgBOMB", 1.0, 227.0 );
		Check( big != null, "1000kgBOMB converts" );
		if ( big != null )
		{
			Info( $"1000kgBOMB: FillerMass={big.FillerMass:0.#}kg ProjMass={big.ProjMass:0.#}kg MaxFillerVol={big.MaxFillerVol:0}cm3 ProjVolume={big.ProjVolume:0}cm3" );
			Check( big.FillerMass >= 540.0, "1000 kg bomb filler ceiling >= 540 kg (55% of weight; was ~256 kg)" );
			Check( Math.Abs( big.ProjMass - 1000.0 ) < 0.01, "1000 kg bomb projectile mass is authoritative spec weight (casing stays meaningful)" );
		}

		// 50 kg bomb: old cap was ~3 kg (5 cm caliber cylinder); real fill is ~26 kg.
		AceDamageRoundData small = ConvertFull( "50kgBOMB", 1.0, 90.0 );
		Check( small != null, "50kgBOMB converts" );
		if ( small != null )
		{
			Info( $"50kgBOMB: FillerMass={small.FillerMass:0.#}kg ProjMass={small.ProjMass:0.#}kg MaxFillerVol={small.MaxFillerVol:0}cm3 ProjVolume={small.ProjVolume:0}cm3" );
			Check( small.FillerMass >= 24.0, "50 kg bomb filler ceiling >= 24 kg (was ~3 kg)" );
			Check( Math.Abs( small.ProjMass - 50.0 ) < 0.01, "50 kg bomb projectile mass is spec weight" );
		}

		// Mk84 (~900 kg): weight/cylinder ceilings are comparable; must stay large.
		AceDamageRoundData mk84 = ConvertFull( "Mk84Bomb", 1.0, 320.0 );
		Check( mk84 != null, "Mk84Bomb converts" );
		if ( mk84 != null )
		{
			Info( $"Mk84Bomb: FillerMass={mk84.FillerMass:0.#}kg ProjMass={mk84.ProjMass:0.#}kg MaxFillerVol={mk84.MaxFillerVol:0}cm3 ProjVolume={mk84.ProjVolume:0}cm3" );
			Check( mk84.FillerMass >= 450.0, "Mk84 filler ceiling >= 450 kg" );
			Check( Math.Abs( mk84.ProjMass - 900.0 ) < 0.01, "Mk84 projectile mass is spec weight" );
		}

		// Non-BOMB control: converter unchanged (filler still bounded by cylinder volume).
		AceMissileSpec control = null;
		for ( int i = 0; i < AceMissileDatabase.Missiles.Length; i++ )
		{
			AceMissileSpec spec = AceMissileDatabase.Missiles[i];
			if ( spec != null && spec.GunClassId != "BOMB" && spec.WeightKg > 0.0 )
			{
				control = spec;
				break;
			}
		}
		Check( control != null, "found non-BOMB control missile" );
		if ( control != null )
		{
			AceDamageGunDefinition def = AceMissile.ToGunDefinition( control );
			AceDamageRoundInput input = new AceDamageRoundInput();
			input.PropLengthCm = 1.0;
			input.ProjLengthCm = control.LengthCm;
			input.FillerVolume = 1.0e9;
			AceDamageRoundData data = AceDamageRoundConverter.ConvertHE( def, input );
			Check( data != null, "control missile converts (" + control.Id + ")" );
			if ( data != null )
			{
				Info( $"control {control.Id} class={control.GunClassId}: FillerMass={data.FillerMass:0.#}kg ProjMass={data.ProjMass:0.#}kg FillerVol={data.FillerVol:0}cm3 ProjVolume={data.ProjVolume:0}cm3" );
				Check( data.FillerVol <= data.ProjVolume + 0.01, "non-BOMB filler still bounded by projectile cylinder volume" );
			}
		}
	}
}
