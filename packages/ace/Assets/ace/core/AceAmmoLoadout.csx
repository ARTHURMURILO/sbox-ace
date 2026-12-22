// Shared ACE ammunition loadout state + per-round slider rules.
//
// GMod ACE's Crate Config edits one converted round at a time: propellant and
// projectile length are coupled to the case, then each round type exposes only
// its own parameters (sub-calibre size for APDS/APFSDS/HVAP, HE filler for the
// explosive families, cone angles/allocation for HEAT, cavity for HP, fuse
// delay for APHE). The same values are carried by the crate and adopted by
// linked guns/racks so the UI and the fired round agree.
using System;
using System.Collections.Generic;
using System.Globalization;

/// <summary>One complete editable round loadout (all ACE PlayerData slider fields we support).</summary>
public sealed class AceAmmoLoadout
{
	public float PropLengthCm = 30f;
	public float ProjLengthCm = 60f;
	public float FillerVolume;
	public float DetDelaySeconds;
	public float ConeAngleDeg = 45f;
	public float ConeAngle2Deg = 30f;
	public float HEAllocation = 0.5f;
	public float SubCaliberMult;
	public bool TracerEnabled;
	public float FuseTimerSeconds = 10f;
	public float FuseDistanceInches = 2000f;
	public float FusePrimerSeconds;
	public float FuseAltitudeInches = 5000f;
	public float FusePlungeDepthInches = 50f;
	public float FusePlungeDelaySeconds = 0.1f;

	public AceDamageRoundInput ToInput()
	{
		var input = new AceDamageRoundInput();
		input.PropLengthCm = PropLengthCm;
		input.ProjLengthCm = ProjLengthCm;
		input.FillerVolume = FillerVolume;
		input.DetDelay = DetDelaySeconds;
		input.ConeAngleDeg = ConeAngleDeg;
		input.ConeAngle2Deg = ConeAngle2Deg;
		input.HEAllocation = HEAllocation;
		input.SubCaliberMult = SubCaliberMult;
		input.Tracer = TracerEnabled ? 1.0 : 0.0;
		return input;
	}

	/// <summary>
	/// Scale propellant + projectile down proportionally when their sum exceeds the
	/// configured weapon's maximum round length. Tool spawns reuse the last Crate
	/// Config sliders, so a small-calibre MG can inherit 100 mm lengths; unclamped,
	/// ACE's cased-length math collapses both to minimums (tiny propellant mass,
	/// absurd ROF, 61 m/s muzzle velocity). Mirrors the Crate Config slider clamp.
	/// </summary>
	public void ClampLengths( double maxTotalCm )
	{
		float prop = PropLengthCm;
		float proj = ProjLengthCm;
		ClampLengths( ref prop, ref proj, maxTotalCm );
		PropLengthCm = prop;
		ProjLengthCm = proj;
	}

	public static void ClampLengths( ref float prop, ref float proj, double maxTotalCm )
	{
		if ( maxTotalCm <= 0.0 ) return;
		float limit = Math.Max( (float)maxTotalCm, 0.2f );
		const float minLen = 0.01f;
		prop = Math.Clamp( prop, minLen, 1000f );
		proj = Math.Clamp( proj, minLen, 1000f );
		if ( prop + proj <= limit ) return;

		float ratio = limit / ( prop + proj );
		prop = Math.Max( prop * ratio, minLen );
		proj = Math.Max( proj * ratio, minLen );
		while ( prop + proj > limit + 0.0001f && ( prop > minLen || proj > minLen ) )
		{
			if ( prop >= proj && prop > minLen ) prop = Math.Max( minLen, prop - 0.01f );
			else if ( proj > minLen ) proj = Math.Max( minLen, proj - 0.01f );
			else break;
		}
	}

	public static AceAmmoLoadout FromInput( AceDamageRoundInput input )
	{
		var loadout = new AceAmmoLoadout();
		if ( input == null ) return loadout;
		loadout.PropLengthCm = (float)input.PropLengthCm;
		loadout.ProjLengthCm = (float)input.ProjLengthCm;
		loadout.FillerVolume = (float)input.FillerVolume;
		loadout.DetDelaySeconds = (float)input.DetDelay;
		loadout.ConeAngleDeg = (float)input.ConeAngleDeg;
		loadout.ConeAngle2Deg = (float)input.ConeAngle2Deg;
		loadout.HEAllocation = (float)input.HEAllocation;
		loadout.SubCaliberMult = (float)input.SubCaliberMult;
		loadout.TracerEnabled = input.Tracer > 0.0;
		return loadout;
	}

	/// <summary>Compact wire payload for the tool RPC (RPC argument count stays small).</summary>
	public string Serialize()
	{
		return string.Join( "|", new string[]
		{
			PropLengthCm.ToString( "R", CultureInfo.InvariantCulture ),
			ProjLengthCm.ToString( "R", CultureInfo.InvariantCulture ),
			FillerVolume.ToString( "R", CultureInfo.InvariantCulture ),
			DetDelaySeconds.ToString( "R", CultureInfo.InvariantCulture ),
			ConeAngleDeg.ToString( "R", CultureInfo.InvariantCulture ),
			ConeAngle2Deg.ToString( "R", CultureInfo.InvariantCulture ),
			HEAllocation.ToString( "R", CultureInfo.InvariantCulture ),
			SubCaliberMult.ToString( "R", CultureInfo.InvariantCulture ),
			TracerEnabled ? "1" : "0",
			FuseTimerSeconds.ToString( "R", CultureInfo.InvariantCulture ),
			FuseDistanceInches.ToString( "R", CultureInfo.InvariantCulture ),
			FusePrimerSeconds.ToString( "R", CultureInfo.InvariantCulture ),
			FuseAltitudeInches.ToString( "R", CultureInfo.InvariantCulture ),
			FusePlungeDepthInches.ToString( "R", CultureInfo.InvariantCulture ),
			FusePlungeDelaySeconds.ToString( "R", CultureInfo.InvariantCulture ),
		} );
	}

	public static AceAmmoLoadout Parse( string text )
	{
		var loadout = new AceAmmoLoadout();
		if ( string.IsNullOrWhiteSpace( text ) ) return loadout;
		string[] parts = text.Split( '|' );
		loadout.PropLengthCm = ParseFloat( parts, 0, loadout.PropLengthCm );
		loadout.ProjLengthCm = ParseFloat( parts, 1, loadout.ProjLengthCm );
		loadout.FillerVolume = ParseFloat( parts, 2, loadout.FillerVolume );
		loadout.DetDelaySeconds = ParseFloat( parts, 3, loadout.DetDelaySeconds );
		loadout.ConeAngleDeg = ParseFloat( parts, 4, loadout.ConeAngleDeg );
		loadout.ConeAngle2Deg = ParseFloat( parts, 5, loadout.ConeAngle2Deg );
		loadout.HEAllocation = ParseFloat( parts, 6, loadout.HEAllocation );
		loadout.SubCaliberMult = ParseFloat( parts, 7, loadout.SubCaliberMult );
		loadout.TracerEnabled = ParseFloat( parts, 8, loadout.TracerEnabled ? 1f : 0f ) > 0f;
		loadout.FuseTimerSeconds = ParseFloat( parts, 9, loadout.FuseTimerSeconds );
		loadout.FuseDistanceInches = ParseFloat( parts, 10, loadout.FuseDistanceInches );
		loadout.FusePrimerSeconds = ParseFloat( parts, 11, loadout.FusePrimerSeconds );
		loadout.FuseAltitudeInches = ParseFloat( parts, 12, loadout.FuseAltitudeInches );
		loadout.FusePlungeDepthInches = ParseFloat( parts, 13, loadout.FusePlungeDepthInches );
		loadout.FusePlungeDelaySeconds = ParseFloat( parts, 14, loadout.FusePlungeDelaySeconds );
		return loadout;
	}

	static float ParseFloat( string[] parts, int index, float fallback )
	{
		if ( parts == null || index < 0 || index >= parts.Length ) return fallback;
		float value;
		if ( !float.TryParse( parts[index], NumberStyles.Float, CultureInfo.InvariantCulture, out value ) ) return fallback;
		if ( float.IsNaN( value ) || float.IsInfinity( value ) ) return fallback;
		return value;
	}
}

/// <summary>One per-round loadout slider exposed by Crate Config.</summary>
public sealed class AceLoadoutSliderDef
{
	public string Key;
	public string Title;
	public string Unit;
	public int Decimals;
	public float Step;
}

/// <summary>ACE 1:1 slider set + order for each runtime round type.</summary>
public static class AceLoadoutRules
{
	public static AceLoadoutSliderDef[] ForRound( string roundType )
	{
		string type = roundType ?? "";
		var list = new List<AceLoadoutSliderDef>();
		list.Add( new AceLoadoutSliderDef { Key = "prop", Title = "Propellant length", Unit = "cm", Decimals = 1, Step = 0.1f } );
		list.Add( new AceLoadoutSliderDef { Key = "proj", Title = "Projectile length", Unit = "cm", Decimals = 1, Step = 0.1f } );

		if ( type == AceDamageRoundTypes.AP ) return list.ToArray();

		if ( type == AceDamageRoundTypes.APHE )
		{
			list.Add( Filler( "HE filler volume" ) );
			list.Add( new AceLoadoutSliderDef { Key = "detdelay", Title = "Detonation fuse delay", Unit = "s", Decimals = 2, Step = 0.01f } );
			return list.ToArray();
		}

		if ( type == AceDamageRoundTypes.APDS || type == AceDamageRoundTypes.APFSDS || type == AceDamageRoundTypes.HVAP )
		{
			list.Add( new AceLoadoutSliderDef { Key = "subcal", Title = "Sub-caliber size", Unit = "×", Decimals = 2, Step = 0.01f } );
			return list.ToArray();
		}

		if ( type == AceDamageRoundTypes.HE || type == AceDamageRoundTypes.HESH )
		{
			list.Add( Filler( "HE filler volume" ) );
			return list.ToArray();
		}

		if ( type == AceDamageRoundTypes.HP )
		{
			list.Add( Filler( "Hollow-point cavity volume" ) );
			return list.ToArray();
		}

		if ( type == AceDamageRoundTypes.HEAT || type == AceDamageRoundTypes.HEATFS )
		{
			list.Add( new AceLoadoutSliderDef { Key = "cone", Title = "Crush cone angle", Unit = "°", Decimals = 0, Step = 1f } );
			list.Add( Filler( "HE filler volume" ) );
			return list.ToArray();
		}

		if ( type == AceDamageRoundTypes.THEAT || type == AceDamageRoundTypes.THEATFS )
		{
			list.Add( new AceLoadoutSliderDef { Key = "cone", Title = "Crush cone angle (1st)", Unit = "°", Decimals = 0, Step = 1f } );
			list.Add( new AceLoadoutSliderDef { Key = "cone2", Title = "Crush cone angle (2nd)", Unit = "°", Decimals = 0, Step = 1f } );
			list.Add( Filler( "HE filler volume" ) );
			list.Add( new AceLoadoutSliderDef { Key = "healloc", Title = "HE filler distribution", Unit = "alloc", Decimals = 0, Step = 0.01f } );
			return list.ToArray();
		}

		return list.ToArray();
	}

	static AceLoadoutSliderDef Filler( string title )
	{
		return new AceLoadoutSliderDef { Key = "filler", Title = title, Unit = "cm³", Decimals = 0, Step = 1f };
	}

	public static bool IsFillerRound( string roundType )
	{
		return roundType == AceDamageRoundTypes.HE || roundType == AceDamageRoundTypes.APHE
			|| roundType == AceDamageRoundTypes.HEAT || roundType == AceDamageRoundTypes.HEATFS
			|| roundType == AceDamageRoundTypes.THEAT || roundType == AceDamageRoundTypes.THEATFS
			|| roundType == AceDamageRoundTypes.HESH || roundType == AceDamageRoundTypes.HP;
	}

	public static bool IsSubcaliberRound( string roundType )
	{
		return roundType == AceDamageRoundTypes.APDS || roundType == AceDamageRoundTypes.APFSDS || roundType == AceDamageRoundTypes.HVAP;
	}

	public static bool IsTheatRound( string roundType )
	{
		return roundType == AceDamageRoundTypes.THEAT || roundType == AceDamageRoundTypes.THEATFS;
	}

	public static bool IsHeatRound( string roundType )
	{
		return roundType == AceDamageRoundTypes.HEAT || roundType == AceDamageRoundTypes.HEATFS
			|| roundType == AceDamageRoundTypes.THEAT || roundType == AceDamageRoundTypes.THEATFS;
	}

	/// <summary>Rounds whose penetration is driven by propellant/projectile length (not chemical filler).</summary>
	public static bool IsKineticPenRound( string roundType )
	{
		return roundType == AceDamageRoundTypes.AP || roundType == AceDamageRoundTypes.APHE
			|| roundType == AceDamageRoundTypes.APDS || roundType == AceDamageRoundTypes.APFSDS
			|| roundType == AceDamageRoundTypes.HVAP || roundType == AceDamageRoundTypes.HP
			|| roundType == AceDamageRoundTypes.FL;
	}

	/// <summary>Resets only the round-specific fields when switching round; shared lengths stay.</summary>
	public static void ResetRoundSpecific( AceAmmoLoadout loadout, string roundType )
	{
		if ( loadout == null ) return;
		loadout.FillerVolume = 0f;
		loadout.DetDelaySeconds = 0f;
		loadout.ConeAngleDeg = 45f;
		loadout.ConeAngle2Deg = 30f;
		loadout.HEAllocation = 0.5f;
		loadout.SubCaliberMult = 0f;
		// Tracer is a shared/global round setting in ACE (not round-specific), kept across switches.
	}
}
