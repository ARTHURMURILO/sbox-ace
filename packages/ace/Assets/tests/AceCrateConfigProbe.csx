using System;
using System.Collections.Generic;
using System.Text;

/// <summary>
/// Regression probe for the 2027-01-02 Crate Config reports:
///  1) the Autocannon "Calibre" dropdown mixed bare and suffixed entries — 25mmAC/50mmAC
///     showed just "25 mm"/"50 mm" beside "20 mm · Autocannon". A category with any duplicate
///     displayed calibre now suffixes every entry; categories with all-unique calibres keep
///     bare labels. Verified across every category/round pair the UI can build.
///  2) dragging HE filler on a missile crate snapped Projectile length back to the physical
///     spec.LengthCm (e.g. RW61 RA 193.1 -> 161.0) and fought the user. The stale
///     UI-only missile cap is gone; the converter must keep ProjLength unchanged when only
///     filler changes, up to each weapon's MaxLengthCm. Audited for every missile with an
///     explosive round (HE/APHE/HESH/HEAT/HEATFS/THEAT/THEATFS/HP).
///     
/// Logs "[CrateCfg]" and ends PASS/FAILED. No spawning needed; run with:
///   tools/dev/probe-run packages/ace --probe AceCrateConfigProbe \
///     --until '\[CrateCfg\] (PASS|FAILED)' --wait 0.3
/// </summary>
public sealed class AceCrateConfigProbe : Component
{
	bool _done;
	readonly List<string> _failures = new List<string>();

	static readonly string[] RuntimeRounds =
	{
		"AP", "APHE", "APDS", "APFSDS", "HVAP", "HP", "HE", "HESH", "HEAT", "HEATFS", "THEAT", "THEATFS",
	};

	static readonly string[] ExplosiveRounds =
	{
		"HE", "APHE", "HESH", "HEAT", "HEATFS", "THEAT", "THEATFS", "HP",
	};

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		_failures.Add( failure );
		Log.Warning( "[CrateCfg] FAIL " + failure );
	}

	protected override void OnUpdate()
	{
		if ( _done || !Game.IsPlaying ) return;
		_done = true;
		try
		{
			CheckCaliberLabels();
			CheckMissileLengthStability();
		}
		catch ( Exception ex )
		{
			Check( false, "probe exception: " + ex.Message );
		}

		if ( _failures.Count == 0 )
			Log.Info( "[CrateCfg] PASS (caliber labels consistent across categories; missile projectile length stays put while HE filler changes for every explosive-round missile)" );
		else
			Log.Error( "[CrateCfg] FAILED with " + _failures.Count + " failed check(s)" );
	}

	// ---------------------------------------------------------------- issue 1: labels
	void CheckCaliberLabels()
	{
		// The reported case: Autocannon category, AP round. 25mmAC (Light Autocannon) and
		// 50mmAC (Autocannon) must now carry their weapon names like the 20/30/40mm entries.
		List<AceWeaponChoice> ac = AceWeaponCatalog.InCategory( "AP", "AC" );
		List<string> acLabels = AceWeaponCatalog.CaliberOptionLabels( ac );
		Check( acLabels.Contains( "25 mm · Light Autocannon" ), "AC/AP: missing '25 mm · Light Autocannon' (labels=" + string.Join( ", ", acLabels ) + ")" );
		Check( acLabels.Contains( "50 mm · Autocannon" ), "AC/AP: missing '50 mm · Autocannon' (labels=" + string.Join( ", ", acLabels ) + ")" );
		Check( acLabels.Contains( "20 mm · Autocannon" ) && acLabels.Contains( "20 mm · Heavy Autocannon" ), "AC/AP: 20mm entries lost their suffixes" );
		Check( acLabels.Contains( "30 mm · Heavy Autocannon" ) && acLabels.Contains( "30 mm · Autocannon" ), "AC/AP: 30mm entries lost their suffixes" );
		Check( acLabels.Contains( "40 mm · Autocannon" ) && acLabels.Contains( "40 mm · Heavy Autocannon" ), "AC/AP: 40mm entries lost their suffixes" );
		for ( int i = 0; i < acLabels.Count; i++ )
			Check( acLabels[i].Contains( " · " ), "AC/AP: entry '" + acLabels[i] + "' is still a bare calibre in a mixed list" );
		Log.Info( "[CrateCfg] AC/AP labels: " + string.Join( " | ", acLabels ) );

		// No category/round list may mix bare and suffixed calibres. Also, if any displayed
		// calibre repeats, every entry in that list must be suffixed (see CaliberOptionLabels).
		int checkedLists = 0;
		for ( int r = 0; r < RuntimeRounds.Length; r++ )
		{
			string round = RuntimeRounds[r];
			List<string> categories = AceWeaponCatalog.CategoriesForRound( round );
			for ( int c = 0; c < categories.Count; c++ )
			{
				List<AceWeaponChoice> choices = AceWeaponCatalog.InCategory( round, categories[c] );
				if ( choices == null || choices.Count == 0 ) continue;
				List<string> labels = AceWeaponCatalog.CaliberOptionLabels( choices );
				checkedLists++;
				bool anySuffix = false;
				bool allSuffix = true;
				for ( int i = 0; i < labels.Count; i++ )
				{
					bool suffixed = labels[i].Contains( " · " );
					if ( suffixed ) anySuffix = true;
					else allSuffix = false;
				}
				Check( !anySuffix || allSuffix, "mixed bare/suffixed calibre labels in " + round + "/" + categories[c] + ": " + string.Join( ", ", labels ) );

				bool duplicates = false;
				for ( int i = 0; i < choices.Count && !duplicates; i++ )
				{
					string baseLabel = AceWeaponCatalog.FormatCaliber( choices[i].CaliberCm );
					for ( int j = i + 1; j < choices.Count; j++ )
						if ( AceWeaponCatalog.FormatCaliber( choices[j].CaliberCm ) == baseLabel ) { duplicates = true; break; }
				}
				if ( duplicates ) Check( allSuffix, "duplicate calibres in " + round + "/" + categories[c] + " but some labels lack the weapon name: " + string.Join( ", ", labels ) );
			}
		}
		Log.Info( "[CrateCfg] checked " + checkedLists + " category/round calibre lists for mixed bare/suffixed labels" );
		Check( checkedLists > 20, "expected many category/round lists, got " + checkedLists );
	}

	// ---------------------------------------------------------------- issue 5: length vs filler
	void CheckMissileLengthStability()
	{
		// Reported case: RW61 RA, HEAT, prop 3.9 cm, projectile 193.1 cm (193.1 > spec.LengthCm 161,
		// total 200.0 with 3 cm tracer = MaxLengthCm). Raising the filler slider must not move
		// ProjLength to 161 cm.
		const float rwProp = 3.9f;
		const float rwProj = 193.1f;
		const float rwFillerHigh = 171140f;
		AceDamageRoundInput baseInput = new AceDamageRoundInput();
		baseInput.PropLengthCm = rwProp;
		baseInput.ProjLengthCm = rwProj;
		baseInput.Tracer = 1.0;
		baseInput.FillerVolume = 0.0;
		AceDamageRoundData baseData = AceInfo.ConvertRound( "RW61 RA", "HEAT", baseInput );
		Check( baseData != null, "RW61 RA HEAT converts at prop 3.9 / proj 193.1" );
		if ( baseData != null )
		{
			Check( Math.Abs( baseData.ProjLength - rwProj ) < 0.01, "RW61 RA HEAT proj length with empty filler = " + baseData.ProjLength.ToString( "0.###" ) + ", expected " + rwProj );
			// Propellant length is capped by the 7 kg propellant mass (about 3.86 cm), not by 3.9;
			// what matters is that it stays the same when only the filler changes.
			Check( baseData.PropLength > 3.5 && baseData.PropLength <= rwProp + 0.01, "RW61 RA HEAT prop length = " + baseData.PropLength.ToString( "0.###" ) + ", expected within (3.5, 3.9]" );
			Info( "RW61 RA HEAT empty: prop=" + baseData.PropLength.ToString( "0.##" ) + " proj=" + baseData.ProjLength.ToString( "0.##" ) + " maxFiller=" + baseData.MaxFillerVol.ToString( "0" ) + " total=" + ( baseData.PropLength + baseData.ProjLength + baseData.Tracer ).ToString( "0.##" ) + "/" + baseData.MaxTotalLength.ToString( "0.#" ) );
		}

		AceDamageRoundInput filledInput = new AceDamageRoundInput();
		filledInput.PropLengthCm = rwProp;
		filledInput.ProjLengthCm = rwProj;
		filledInput.Tracer = 1.0;
		filledInput.FillerVolume = rwFillerHigh;
		AceDamageRoundData filledData = AceInfo.ConvertRound( "RW61 RA", "HEAT", filledInput );
		Check( filledData != null, "RW61 RA HEAT converts with raised filler" );
		if ( filledData != null && baseData != null )
		{
			Check( Math.Abs( filledData.ProjLength - rwProj ) < 0.01, "RW61 RA HEAT proj length after raising filler = " + filledData.ProjLength.ToString( "0.###" ) + ", expected " + rwProj + " (was snapping to spec.LengthCm 161)" );
			Check( Math.Abs( filledData.PropLength - baseData.PropLength ) < 0.01, "RW61 RA HEAT prop length changed with filler (" + baseData.PropLength.ToString( "0.###" ) + " -> " + filledData.PropLength.ToString( "0.###" ) + ")" );
			Check( filledData.FillerVol > baseData.FillerVol + 1.0, "RW61 RA HEAT filler did not respond to the raised input (" + baseData.FillerVol.ToString( "0" ) + " -> " + filledData.FillerVol.ToString( "0" ) + ")" );
			Info( "RW61 RA HEAT filled: prop=" + filledData.PropLength.ToString( "0.##" ) + " proj=" + filledData.ProjLength.ToString( "0.##" ) + " filler=" + filledData.FillerVol.ToString( "0" ) + "/" + filledData.MaxFillerVol.ToString( "0" ) + " mass=" + filledData.FillerMass.ToString( "0.##" ) + "kg" );
		}

		// Audit every missile that can take an explosive round: changing only filler must not
		// change the converted projectile/propellant lengths (the clamp class of bug).
		int audited = 0;
		for ( int m = 0; m < AceMissileDatabase.Missiles.Length; m++ )
		{
			AceMissileSpec spec = AceMissileDatabase.Missiles[m];
			if ( spec == null || string.IsNullOrEmpty( spec.Id ) || spec.AllowedRounds == null ) continue;
			string round = "";
			for ( int r = 0; r < ExplosiveRounds.Length; r++ )
			{
				if ( Array.IndexOf( spec.AllowedRounds, ExplosiveRounds[r] ) >= 0 ) { round = ExplosiveRounds[r]; break; }
			}
			if ( round.Length == 0 || spec.MaxLengthCm <= 0.0 ) continue;

			float maxTotal = (float)spec.MaxLengthCm;
			float prop = 0.02f * maxTotal;
			float proj = 0.9f * maxTotal;
			if ( prop < 0.02f ) prop = 0.02f;
			if ( proj < 0.05f ) proj = 0.05f;
			// Stay inside MaxLengthCm including the tracer if the round shows one.
			float tracer = 0f;
			if ( round != "APHE" && round != "HP" )
			{
				double cal = spec.CaliberCm;
				tracer = (float)Math.Min( cal / 5.0, 3.0 );
			}
			if ( prop + proj + tracer > maxTotal ) proj = Math.Max( 1.0f, maxTotal - prop - tracer );

			AceDamageRoundInput cold = new AceDamageRoundInput();
			cold.PropLengthCm = prop; cold.ProjLengthCm = proj; cold.FillerVolume = 0.0; cold.Tracer = tracer > 0f ? 1.0 : 0.0;
			AceDamageRoundData coldData = AceInfo.ConvertRound( spec.Id, round, cold );
			AceDamageRoundInput hot = new AceDamageRoundInput();
			hot.PropLengthCm = prop; hot.ProjLengthCm = proj; hot.FillerVolume = 1.0e9; hot.Tracer = tracer > 0f ? 1.0 : 0.0;
			AceDamageRoundData hotData = AceInfo.ConvertRound( spec.Id, round, hot );
			if ( coldData == null || hotData == null ) continue;
			audited++;
			bool projSame = Math.Abs( coldData.ProjLength - hotData.ProjLength ) < 0.01;
			bool propSame = Math.Abs( coldData.PropLength - hotData.PropLength ) < 0.01;
			Check( projSame && propSame, spec.Id + " " + round + ": filler changed lengths (proj " + coldData.ProjLength.ToString( "0.##" ) + " -> " + hotData.ProjLength.ToString( "0.##" ) + ", prop " + coldData.PropLength.ToString( "0.##" ) + " -> " + hotData.PropLength.ToString( "0.##" ) + ")" );
		}
		Log.Info( "[CrateCfg] audited " + audited + " explosive-round missiles for filler-induced length changes" );
		Check( audited >= 20, "expected many explosive-round missiles, got " + audited );
	}

	void Info( string message )
	{
		Log.Info( "[CrateCfg] " + message );
	}
}
