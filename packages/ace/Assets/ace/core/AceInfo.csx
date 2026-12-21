// Shared ACE display/stat helpers for the tool UI and HUD aim readout.
// Everything here is derived from the generated ACE data tables + the pure
// damage/points models; nothing is cached across frames.
using System;
using System.Collections.Generic;

/// <summary>Converted-round preview for tooltips and the armory detail card.</summary>
public sealed class AceRoundPreview
{
	public string GunId = "";
	public string Type = "";
	public bool Converted;
	public bool Fireable;
	public string Error = "";
	public double MuzzleVelMps;
	public double ProjMassKg;
	public double FillerMassKg;
	public double MaxPenMm;
	public double MaxPen2Mm;
	public double BlastRadiusM;
	public double Fragments;
	public double FragMassKg;
	public double FragVelMps;
	public double LimitVelMps;
	public double BaseCost;
	public double LethalityPenMm;
	public double DamageMult;
	public double BasePart;
	public double HolePart;
	public double BlastPart;
	public double FirepowerPoints;
	public double ConfiguredRps;
}

/// <summary>Capacity + round stats preview for an ammo crate before it is spawned.</summary>
public sealed class AceCratePreview
{
	public string CrateId = "";
	public string GunId = "";
	public string RoundType = "";
	public bool Valid;
	public bool Refill;
	public int Capacity;
	public bool TwoPiece;
	public AceRoundPreview Round;
	public string Error = "";
}

/// <summary>ACE UI/HUD text + computed-stat helpers.</summary>
public static class AceInfo
{
	public const string AmbientHeatC = "20";

	// Converted runtime rounds in ACE's display order. FL converts in the pure
	// model but the runtime rejects firing it, so it is listed as not fireable.
	public static readonly string[] RuntimeRoundOrder = new string[]
	{
		"AP", "APHE", "APDS", "APFSDS", "HVAP", "HP", "HE", "HESH", "HEAT", "HEATFS", "THEAT", "THEATFS", "FL",
	};

	public static string RoundName( string roundType )
	{
		if ( string.IsNullOrEmpty( roundType ) ) return "—";
		AceDamageRoundSpec spec = AceDamageRoundSpecData.Get( roundType );
		if ( spec != null && !string.IsNullOrEmpty( spec.Name ) ) return spec.Name;
		return roundType;
	}

	/// <summary>Compact round tag for the tree, e.g. "[AP]" or "[HEAT-FS]".</summary>
	public static string RoundCode( string roundType )
	{
		if ( string.IsNullOrEmpty( roundType ) ) return "—";
		string name = RoundName( roundType );
		if ( name.StartsWith( "[" ) )
		{
			int close = name.IndexOf( ']' );
			if ( close > 1 ) return name.Substring( 0, close + 1 );
		}
		return roundType;
	}

	/// <summary>True when the pure converter supports the round type (including FL).</summary>
	public static bool IsConvertedRound( string roundType )
	{
		return !string.IsNullOrEmpty( roundType ) && AceDamageRoundSpecData.Get( roundType ) != null;
	}

	/// <summary>True when the runtime can actually fire the round type (converted, FL excluded).</summary>
	public static bool IsRuntimeRound( string roundType )
	{
		return IsConvertedRound( roundType ) && roundType != AceDamageRoundTypes.FL;
	}

	/// <summary>
	/// Contact-blast penetration estimate for HE (ACE's HE display data has no MaxPen).
	/// Uses the blast energy term from ACE_HE: (filler mass * HEPower)^HEBlastPen * KEtoRHA.
	/// This is a best-case ceiling at the epicentre, not a guaranteed armor defeat value.
	/// </summary>
	public static double EstimatedHePenetrationMm( double fillerMassKg )
	{
		double power = Math.Max( fillerMassKg, 0.0 ) * AceDamageConstants.HEPower;
		return Math.Pow( power, AceDamageConstants.HEBlastPen ) * AceDamageConstants.KEtoRHA;
	}

	/// <summary>Full penetration readout: both THEAT slugs, HE estimate, or the kinetic value.</summary>
	public static string PenetrationText( AceRoundPreview preview, string roundType )
	{
		if ( preview == null || !preview.Converted ) return "—";
		if ( AceLoadoutRules.IsTheatRound( roundType ) )
			return preview.MaxPenMm.ToString( "0.#" ) + " / " + preview.MaxPen2Mm.ToString( "0.#" ) + " mm";
		if ( preview.MaxPenMm > 0.0 ) return preview.MaxPenMm.ToString( "0.#" ) + " mm";
		if ( roundType == AceDamageRoundTypes.HE )
			return "~" + EstimatedHePenetrationMm( preview.FillerMassKg ).ToString( "0.#" ) + " mm";
		return "0 mm";
	}

	/// <summary>Compact version for the narrow HUD stat cells.</summary>
	public static string PenetrationShortText( AceRoundPreview preview, string roundType )
	{
		if ( preview == null || !preview.Converted ) return "—";
		if ( AceLoadoutRules.IsTheatRound( roundType ) )
			return preview.MaxPenMm.ToString( "0" ) + "/" + preview.MaxPen2Mm.ToString( "0" ) + " mm";
		return PenetrationText( preview, roundType );
	}

	public static bool IsSupportedFor( AceGunData gun, string roundType )
	{
		return gun != null && gun.CanUseAmmo( roundType ) && IsRuntimeRound( roundType );
	}

	/// <summary>Gun's allowed rounds that the runtime can fire, in ACE display order.</summary>
	public static List<string> SupportedRounds( AceGunData gun )
	{
		var list = new List<string>();
		if ( gun == null ) return list;
		for ( int i = 0; i < RuntimeRoundOrder.Length; i++ )
		{
			string type = RuntimeRoundOrder[i];
			if ( IsRuntimeRound( type ) && gun.CanUseAmmo( type ) ) list.Add( type );
		}
		return list;
	}

	/// <summary>Gun's allowed rounds that are not yet ported/fireable, in ACE display order.</summary>
	public static List<string> UnsupportedRounds( AceGunData gun )
	{
		var list = new List<string>();
		if ( gun == null || gun.AmmoTypes == null ) return list;
		// Non-ported ACE types first, then converted-but-not-fireable (FL).
		for ( int i = 0; i < gun.AmmoTypes.Length; i++ )
		{
			string type = gun.AmmoTypes[i];
			if ( string.IsNullOrEmpty( type ) ) continue;
			if ( !IsConvertedRound( type ) ) list.Add( type );
		}
		for ( int i = 0; i < RuntimeRoundOrder.Length; i++ )
		{
			string type = RuntimeRoundOrder[i];
			if ( gun.CanUseAmmo( type ) && !IsRuntimeRound( type ) ) list.Add( type );
		}
		return list;
	}

	/// <summary>First round for a gun that both ACE allows and the runtime can fire (AP/HE preferred), or "AP".</summary>
	public static string DefaultRound( AceGunData gun )
	{
		if ( gun == null ) return "AP";
		string[] preferred = new string[] { "AP", "APHE", "APDS", "APFSDS", "HVAP", "HE", "HESH", "HEAT", "HEATFS", "THEAT", "THEATFS", "HP" };
		for ( int i = 0; i < preferred.Length; i++ )
		{
			if ( IsRuntimeRound( preferred[i] ) && gun.CanUseAmmo( preferred[i] ) ) return preferred[i];
		}
		List<string> supported = SupportedRounds( gun );
		if ( supported.Count > 0 ) return supported[0];
		if ( gun.AmmoTypes != null && gun.AmmoTypes.Length > 0 ) return gun.AmmoTypes[0];
		return "AP";
	}

	/// <summary>True when this missile class may be fed the given round (ACE.AmmoBlacklist applied at data generation).</summary>
	public static bool IsMissileRoundAllowed( AceMissileSpec spec, string roundType )
	{
		if ( spec == null || string.IsNullOrEmpty( roundType ) || roundType == "Refill" ) return false;
		if ( spec.AllowedRounds == null ) return false;
		for ( int i = 0; i < spec.AllowedRounds.Length; i++ )
		{
			if ( spec.AllowedRounds[i] == roundType ) return true;
		}
		return false;
	}

	/// <summary>Runtime-selectable rounds a crate can be configured with for a gun or missile id.</summary>
	public static List<string> AllowedRoundsForWeapon( string weaponId )
	{
		var list = new List<string>();
		AceGunData gun = AceGunDatabase.Get( weaponId );
		if ( gun != null )
		{
			for ( int i = 0; i < RuntimeRoundOrder.Length; i++ )
			{
				string type = RuntimeRoundOrder[i];
				if ( IsRuntimeRound( type ) && gun.CanUseAmmo( type ) ) list.Add( type );
			}
			return list;
		}
		AceMissileSpec spec = AceMissileDatabase.Find( weaponId );
		if ( spec != null )
		{
			for ( int i = 0; i < RuntimeRoundOrder.Length; i++ )
			{
				string type = RuntimeRoundOrder[i];
				if ( IsRuntimeRound( type ) && IsMissileRoundAllowed( spec, type ) ) list.Add( type );
			}
		}
		return list;
	}

	/// <summary>True when the weapon (gun or missile) can be configured with the round at runtime.</summary>
	public static bool IsWeaponRoundAllowed( string weaponId, string roundType )
	{
		if ( string.IsNullOrEmpty( weaponId ) || string.IsNullOrEmpty( roundType ) ) return false;
		AceGunData gun = AceGunDatabase.Get( weaponId );
		if ( gun != null ) return IsRuntimeRound( roundType ) && gun.CanUseAmmo( roundType );
		AceMissileSpec spec = AceMissileDatabase.Find( weaponId );
		return spec != null && IsRuntimeRound( roundType ) && IsMissileRoundAllowed( spec, roundType );
	}

	public static string WeaponDisplayName( string weaponId )
	{
		AceGunData gun = AceGunDatabase.Get( weaponId );
		if ( gun != null ) return gun.Name ?? gun.Id;
		AceMissileSpec spec = AceMissileDatabase.Find( weaponId );
		if ( spec != null ) return spec.Name ?? spec.Id;
		return weaponId ?? "";
	}

	/// <summary>ACE round.maxlength for a gun or missile id (cm); 0 when unknown.</summary>
	public static double MaxTotalLengthForWeapon( string weaponId )
	{
		AceGunData gun = AceGunDatabase.Get( weaponId );
		if ( gun != null ) return gun.MaxLengthCm > 0.0 ? gun.MaxLengthCm : 0.0;
		AceMissileSpec spec = AceMissileDatabase.Find( weaponId );
		if ( spec != null ) return spec.MaxLengthCm > 0.0 ? spec.MaxLengthCm : 0.0;
		return 0.0;
	}

	/// <summary>Next selectable round for cycling (supported rounds of the gun in display order, else ACE's supported set).</summary>
	public static string NextRound( AceGunData gun, string current )
	{
		if ( gun == null ) return "AP";
		List<string> rounds = SupportedRounds( gun );
		if ( rounds.Count == 0 ) return current ?? "AP";
		int start = rounds.IndexOf( current );
		return rounds[(start + 1) % rounds.Count];
	}

	public static string GunModelSource( string gunId )
	{
		AceGunData data = AceGunDatabase.Get( gunId );
		return data != null ? data.Model : "";
	}

	public static string ClassName( AceGunData data )
	{
		if ( data == null ) return "";
		AceGunClassData cls = data.GetClass();
		return cls != null && !string.IsNullOrEmpty( cls.Name ) ? cls.Name : ( data.ClassName ?? data.GunClassId ?? "" );
	}

	public static string StripPlaceholder( string desc )
	{
		if ( string.IsNullOrEmpty( desc ) ) return "";
		string text = desc.Trim();
		if ( text.StartsWith( "PLACEHOLDER.", StringComparison.OrdinalIgnoreCase ) )
			text = text.Substring( "PLACEHOLDER.".Length ).Trim();
		return text.Replace( "\n", " " );
	}

	/// <summary>ACE gun/missile definition for a configured weapon id (null when unknown).</summary>
	public static AceDamageGunDefinition DefinitionForWeapon( string weaponId )
	{
		AceGunData gun = AceGunDatabase.Get( weaponId );
		if ( gun != null ) return AceGunAdapters.ToDamageGunDefinition( gun );
		AceMissileSpec spec = AceMissileDatabase.Find( weaponId );
		if ( spec != null ) return AceMissile.ToGunDefinition( spec );
		return null;
	}

	/// <summary>Runs the pure ACE round converter for a configured weapon + full loadout. Never throws.</summary>
	public static AceDamageRoundData ConvertRound( string weaponId, string roundType, AceDamageRoundInput player )
	{
		if ( string.IsNullOrEmpty( roundType ) || player == null ) return null;
		AceDamageGunDefinition definition = DefinitionForWeapon( weaponId );
		if ( definition == null ) return null;
		try
		{
			return AceDamageRoundConverter.Convert( roundType, definition, player );
		}
		catch
		{
			return null;
		}
	}

	/// <summary>Converts a round for a gun + lengths/filler and computes ACE display/points values. Legacy overload.</summary>
	public static AceRoundPreview PreviewRound( string gunId, string roundType, float propLengthCm, float projLengthCm, float fillerVolumeCm3 )
	{
		var player = new AceDamageRoundInput();
		player.PropLengthCm = propLengthCm;
		player.ProjLengthCm = projLengthCm;
		player.FillerVolume = fillerVolumeCm3;
		return PreviewRound( gunId, roundType, player );
	}

	/// <summary>Converts a round for a gun + full loadout and computes ACE display/points values. Never throws.</summary>
	public static AceRoundPreview PreviewRound( string gunId, string roundType, AceDamageRoundInput player )
	{
		var preview = new AceRoundPreview();
		preview.GunId = gunId ?? "";
		preview.Type = roundType ?? "";
		AceGunData data = AceGunDatabase.Get( gunId );
		AceMissileSpec missileSpec = data == null ? AceMissileDatabase.Find( gunId ) : null;
		if ( data == null && missileSpec == null )
		{
			preview.Error = "unknown gun or missile '" + gunId + "'";
			return preview;
		}
		if ( string.IsNullOrEmpty( roundType ) )
		{
			preview.Error = "no round selected";
			return preview;
		}
		AceDamageRoundSpec spec = AceDamageRoundSpecData.Get( roundType );
		preview.Converted = spec != null;
		if ( spec == null )
		{
			preview.Error = "round '" + roundType + "' not ported to the damage model";
			return preview;
		}
		if ( player == null ) player = new AceDamageRoundInput();
		try
		{
			AceDamageGunDefinition definition = data != null ? AceGunAdapters.ToDamageGunDefinition( data ) : AceMissile.ToGunDefinition( missileSpec );
			AceDamageRoundData roundData = AceDamageRoundConverter.Convert( roundType, definition, player );
			if ( roundData == null )
			{
				preview.Error = "round conversion failed";
				return preview;
			}
			preview.Fireable = IsRuntimeRound( roundType ) && ( data != null ? data.CanUseAmmo( roundType ) : IsMissileRoundAllowed( missileSpec, roundType ) );
			preview.MuzzleVelMps = roundData.MuzzleVel;
			preview.ProjMassKg = roundData.ProjMass;
			preview.FillerMassKg = roundData.FillerMass;
			preview.LimitVelMps = roundData.LimitVel;

			AceDamageRoundDisplayData display = AceDamageRoundConverter.GetDisplayData( roundData, roundType );
			if ( display != null )
			{
				preview.MaxPenMm = display.MaxPen;
				preview.MaxPen2Mm = display.MaxPen2;
				preview.BlastRadiusM = display.BlastRadius;
				preview.Fragments = display.Fragments;
				preview.FragMassKg = display.FragMass;
				preview.FragVelMps = display.FragVel;
			}

			var pointsRound = new AcePointsRound();
			pointsRound.Type = roundType;
			pointsRound.MaxPen = preview.MaxPenMm;
			pointsRound.FrArea = roundData.FrArea;
			pointsRound.BlastMass = roundData.FillerMass;
			pointsRound.SlugCaliber = roundData.SlugCaliber;
			pointsRound.Guidance = "";

			preview.LethalityPenMm = AcePoints.LethalityPen( pointsRound );
			double basePart, holePart, blastPart;
			AcePoints.PostPenParts( pointsRound, out basePart, out holePart, out blastPart );
			preview.BasePart = basePart;
			preview.HolePart = holePart;
			preview.BlastPart = blastPart;
			preview.DamageMult = basePart + holePart + blastPart;
			preview.BaseCost = AcePoints.BaseRoundCost( pointsRound );

			// Missiles have no gun ROF/firepower; the crate/rack HUD only needs
			// round ballistics and base cost from this preview.
			if ( data == null )
			{
				preview.ConfiguredRps = 0.0;
				preview.FirepowerPoints = 0.0;
				return preview;
			}

			AceGunClassData cls = data.GetClass();
			double rps = AcePoints.ConfiguredRps( data, cls, roundData );
			preview.ConfiguredRps = rps;
			double magSize = data.HasMagSize ? data.MagSize : 0.0;
			double magReload = data.HasMagReload ? data.MagReload : 0.0;
			double sustained = AcePoints.SustainedRps( rps, magSize, magReload, data.GunClassId, 0 );
			double threat = AcePoints.Gate( AcePoints.GatePen( pointsRound ) );
			preview.FirepowerPoints = AcePoints.GunCost( sustained, preview.BaseCost, threat );
		}
		catch ( Exception ex )
		{
			preview.Error = ex.Message;
			preview.Fireable = false;
		}
		return preview;
	}

	/// <summary>Current configured shots/sec for a gun's live state (falls back to FireIntervalSeconds).</summary>
	public static double ConfiguredRps( AceGun gun )
	{
		if ( gun == null || !gun.IsValid() ) return 0.0;
		AceGunData data = AceGunDatabase.Get( gun.GunId );
		if ( data != null )
		{
			try
			{
				AceDamageGunDefinition def = AceGunAdapters.ToDamageGunDefinition( data );
				AceDamageRoundData roundData = AceDamageRoundConverter.Convert( gun.RoundType, def, gun.BuildInput() );
				if ( roundData != null )
				{
					double rps = AcePoints.ConfiguredRps( data, data.GetClass(), roundData );
					if ( rps > 0.0 ) return rps;
				}
			}
			catch { }
		}
		if ( gun.FireIntervalSeconds > 0f ) return 1.0 / gun.FireIntervalSeconds;
		return 0.0;
	}

	/// <summary>Rounds per minute for the live gun (ACE rate; falls back to the configured interval).</summary>
	public static double RoundsPerMinute( AceGun gun )
	{
		double rps = ConfiguredRps( gun );
		return rps > 0.0 ? rps * 60.0 : 0.0;
	}

	public static double FirepowerForGun( AceGun gun )
	{
		if ( gun == null || !gun.IsValid() ) return 0.0;
		try { return AcePoints.GunPointsFor( gun ); } catch { return 0.0; }
	}

	/// <summary>Builds a preview for a live gun's current state.</summary>
	public static AceRoundPreview PreviewForGun( AceGun gun )
	{
		if ( gun == null || !gun.IsValid() ) return new AceRoundPreview();
		return PreviewRound( gun.GunId, gun.RoundType, gun.BuildInput() );
	}

	/// <summary>Builds a preview for a live ammo crate's full loadout.</summary>
	public static AceRoundPreview PreviewForCrate( AceAmmoCrate crate )
	{
		if ( crate == null || !crate.IsValid() ) return new AceRoundPreview();
		return PreviewRound( crate.GunId, crate.RoundType, crate.BuildInput() );
	}

	/// <summary>
	/// Preview an ammo crate's capacity using the same ACE geometry formula as
	/// AceAmmoCrate.Configure (AceAmmoCapacity.Compute). Refill crates report the
	/// ACE sentinel capacity (99999999) and cannot be linked to guns.
	/// </summary>
	public static AceCratePreview PreviewCrate( AceAmmoCrateDef def, string gunId, string roundType, float propLengthCm, float projLengthCm, float fillerVolumeCm3 )
	{
		var input = new AceDamageRoundInput();
		input.PropLengthCm = propLengthCm;
		input.ProjLengthCm = projLengthCm;
		input.FillerVolume = fillerVolumeCm3;
		return PreviewCrateCore( def != null ? def.Id : "", def != null ? def.LengthIn : 0.0, def != null ? def.WidthIn : 0.0, def != null ? def.HeightIn : 0.0, gunId, roundType, input );
	}

	/// <summary>Preview a procedural (Crate Config) crate: X:Y:Z inches + gun/missile + round + loadout.</summary>
	public static AceCratePreview PreviewCrateScalable( float lengthIn, float widthIn, float heightIn, string weaponId, string roundType, float propLengthCm, float projLengthCm, float fillerVolumeCm3 )
	{
		var input = new AceDamageRoundInput();
		input.PropLengthCm = propLengthCm;
		input.ProjLengthCm = projLengthCm;
		input.FillerVolume = fillerVolumeCm3;
		return PreviewCrateCore( "", lengthIn, widthIn, heightIn, weaponId, roundType, input );
	}

	/// <summary>Procedural crate preview with the complete loadout (dynamic slider values).</summary>
	public static AceCratePreview PreviewCrateScalable( float lengthIn, float widthIn, float heightIn, string weaponId, string roundType, AceDamageRoundInput input )
	{
		return PreviewCrateCore( "", lengthIn, widthIn, heightIn, weaponId, roundType, input );
	}

	static AceCratePreview PreviewCrateCore( string crateId, double lengthIn, double widthIn, double heightIn, string gunId, string roundType, AceDamageRoundInput player )
	{
		var preview = new AceCratePreview();
		preview.CrateId = crateId ?? "";
		preview.GunId = gunId ?? "";
		preview.RoundType = roundType ?? "";
		if ( lengthIn <= 0.0 || widthIn <= 0.0 || heightIn <= 0.0 )
		{
			preview.Error = "invalid crate dimensions";
			return preview;
		}
		if ( roundType == "Refill" )
		{
			if ( AceGunDatabase.Get( gunId ) == null )
			{
				preview.Error = "Refill is only available for gun crates";
				return preview;
			}
			preview.Refill = true;
			preview.Valid = true;
			preview.Capacity = 99999999;
			return preview;
		}
		if ( player == null ) player = new AceDamageRoundInput();
		preview.Round = PreviewRound( gunId, roundType, player );
		if ( !preview.Round.Converted )
		{
			preview.Error = preview.Round.Error;
			return preview;
		}
		AceGunData data = AceGunDatabase.Get( gunId );
		AceMissileSpec missileSpec = data == null ? AceMissileDatabase.Find( gunId ) : null;
		if ( data == null && missileSpec == null )
		{
			preview.Error = "unknown weapon '" + gunId + "'";
			return preview;
		}
		if ( data != null && !data.CanUseAmmo( roundType ) )
		{
			preview.Error = "round '" + roundType + "' not allowed for gun '" + gunId + "'";
			return preview;
		}
		if ( missileSpec != null && !IsMissileRoundAllowed( missileSpec, roundType ) )
		{
			preview.Error = "round '" + roundType + "' not allowed for missile '" + gunId + "'";
			return preview;
		}
		try
		{
			AceDamageGunDefinition gunDef = data != null ? AceGunAdapters.ToDamageGunDefinition( data ) : AceMissile.ToGunDefinition( missileSpec );
			AceDamageRoundData roundData = AceDamageRoundConverter.Convert( roundType, gunDef, player );
			if ( roundData == null )
			{
				preview.Error = "round conversion failed";
				return preview;
			}
			double shellWidthIn = gunDef.CaliberCm / AceDamageConstants.AmmoWidthMul / 2.54;
			double shellLengthIn = ( roundData.PropLength + roundData.ProjLength ) / AceDamageConstants.AmmoLengthMul / 2.54;
			if ( missileSpec != null )
			{
				// Missiles are physical objects: pack by the missile's own length/diameter,
				// not the gun-style loadout lengths (the HE converter derives projectile
				// length from filler volume, which balloons past any crate for bombs).
				if ( missileSpec.LengthCm > 0.0 ) shellLengthIn = missileSpec.LengthCm / 2.54;
				double diamCm = missileSpec.ModelDiameterCm > 0.0 ? missileSpec.ModelDiameterCm : missileSpec.CaliberCm;
				if ( diamCm > 0.0 ) shellWidthIn = diamCm / AceDamageConstants.AmmoWidthMul / 2.54;
			}
			AceAmmoCapacityResult result = AceAmmoCapacity.Compute(
				lengthIn, widthIn, heightIn,
				shellWidthIn, shellLengthIn,
				gunDef.CaliberCm, roundData.TwoPiece > 0.0, gunDef.ClassType == "missile" );
			preview.Capacity = result.Capacity;
			preview.TwoPiece = result.TwoPieceUsed;
			// Capacity 0 is a valid crate (ACE still places it; it just holds zero
			// rounds), so the preview must not read as an error. The Crate Config
			// banner warns about the zero capacity from preview.Capacity.
			preview.Valid = true;
		}
		catch ( Exception ex )
		{
			preview.Error = ex.Message;
		}
		return preview;
	}

	/// <summary>GMod-style lethality summary line: "AP 26mm pen × 1.02 dmg (1 + 0.02 hole + 0.00 blast)".</summary>
	public static string LethalityLine( AceRoundPreview preview )
	{
		if ( preview == null || !preview.Converted ) return "Lethality: —";
		string type = string.IsNullOrEmpty( preview.Type ) ? "?" : preview.Type;
		return string.Format( "Lethality: {0} {1:0.#}mm pen × {2:0.00} dmg ({3:0.##} + {4:0.00} hole + {5:0.00} blast)",
			type, preview.LethalityPenMm, preview.DamageMult, preview.BasePart, preview.HolePart, preview.BlastPart );
	}

	public static string GunStatus( AceGun gun )
	{
		if ( gun == null || !gun.IsValid() ) return "—";
		if ( gun.IsReloading ) return gun.ReloadRemainingSeconds > 0f ? $"RELOADING {gun.ReloadRemainingSeconds:0.0}s" : "RELOADING";
		if ( gun.IsOverheated ) return "OVERHEATED";
		if ( gun.AmmoCount <= 0 && !GunHasAmmo( gun ) ) return "EMPTY";
		if ( gun.IsOverheated == false && gun.HeatEnabled && gun.TemperatureC >= gun.MaxHeatC * 0.85f ) return "HOT";
		return "READY";
	}

	public static bool GunHasAmmo( AceGun gun )
	{
		if ( gun == null || !gun.IsValid() ) return false;
		if ( gun.AmmoCount > 0 ) return true;
		foreach ( AceAmmoCrate linked in gun.ResolveLinkedStores() )
			if ( linked != null && linked.SupplyActive && linked.AmmoCount > 0 ) return true;
		return false;
	}

	/// <summary>Rounds available across the gun's active linked crates (0 when unlinked or supply inactive).</summary>
	public static int LinkedStoreAmmo( AceGun gun )
	{
		if ( gun == null || !gun.IsValid() ) return 0;
		int total = 0;
		foreach ( AceAmmoCrate linked in gun.ResolveLinkedStores() )
			if ( linked != null && linked.SupplyActive ) total += linked.AmmoCount;
		return total;
	}

	/// <summary>True for guns with a real magazine (autoloaders, GLs, HMGs, SA...); false for direct-feed guns.</summary>
	public static bool GunUsesMagazine( AceGun gun )
	{
		if ( gun == null || !gun.IsValid() ) return false;
		AceGunData data = AceGunDatabase.Get( gun.GunId );
		return data != null && data.HasMagSize && data.MagSize > 1;
	}

	/// <summary>Magazine capacity for a gun: ACE magsize when present, otherwise 1 (direct feed).</summary>
	public static int MagazineSize( AceGunData data )
	{
		if ( data == null ) return 1;
		return data.HasMagSize && data.MagSize > 1 ? data.MagSize : 1;
	}

	/// <summary>Total fireable ammo shown on the HUD: magazine + linked crate reserve for mag guns, ready + crate for direct feed.</summary>
	public static int TotalAvailableAmmo( AceGun gun )
	{
		if ( gun == null || !gun.IsValid() ) return 0;
		return Math.Max( gun.AmmoCount, 0 ) + LinkedStoreAmmo( gun );
	}

	/// <summary>GMod-ACF style gun tooltip title: gun.Name or id.</summary>
	public static string GunTitle( AceGun gun )
	{
		if ( gun == null || !gun.IsValid() ) return "ACE Gun";
		AceGunData data = AceGunDatabase.Get( gun.GunId );
		return data != null && !string.IsNullOrEmpty( data.Name ) ? data.Name : gun.GunId;
	}

	public static string GunClassLine( AceGun gun )
	{
		if ( gun == null || !gun.IsValid() ) return "";
		AceGunData data = AceGunDatabase.Get( gun.GunId );
		if ( data == null ) return gun.GunId ?? "";
		return $"{data.GunClassId} · {ClassName( data )} · {data.CaliberCm:0.#}cm · {gun.GunId}";
	}

	public static string CrateTitle( AceAmmoCrate crate )
	{
		if ( crate == null || !crate.IsValid() ) return "ACE Ammo Crate";
		if ( crate.IsScalable || crate.Definition == null ) return "Ammo Crate";
		AceAmmoCrateDef def = crate.Definition;
		if ( def != null && !string.IsNullOrEmpty( def.Name ) && def.Name != "Modular Ammo Crate" )
			return def.Name;
		return "Ammo Crate " + crate.CrateId;
	}

	public static string CrateClassLine( AceAmmoCrate crate )
	{
		if ( crate == null || !crate.IsValid() ) return "";
		string size = crate.EffectiveLengthIn > 0.0
			? $"{crate.EffectiveLengthIn:0.##}×{crate.EffectiveWidthIn:0.##}×{crate.EffectiveHeightIn:0.##} in"
			: "—";
		string gun = string.IsNullOrEmpty( crate.GunId ) ? "unconfigured" : crate.GunId;
		string round = string.IsNullOrEmpty( crate.RoundType ) ? "—" : crate.RoundType;
		return $"{round} · {gun} · {size}";
	}

	public static string CrateAmmoLine( AceAmmoCrate crate )
	{
		if ( crate == null || !crate.IsValid() ) return "—";
		return $"{crate.AmmoCount} / {crate.Capacity}";
	}

	public static string CrateSizeLine( AceAmmoCrateDef def )
	{
		if ( def == null ) return "Size: —";
		return $"Size: {def.LengthIn:0.##}x{def.WidthIn:0.##}x{def.HeightIn:0.##} in";
	}

	public static string FormatMass( double kg )
	{
		if ( kg >= 1000.0 ) return ( kg / 1000.0 ).ToString( "0.##" ) + " t";
		return kg.ToString( "0.##" ) + " kg";
	}

	public static string LimitChip( Scene scene, string category, int limit )
	{
		if ( scene == null ) return $"{category} —";
		return $"{category} {AceSpawner.CountSpawned( scene, category )}/{limit}";
	}

	/// <summary>Compact limits line shared by armory screens.</summary>
	public static string LimitsLine( Scene scene )
	{
		if ( scene == null ) return "ACE limits unavailable";
		int guns = AceSpawner.CountSpawned( scene, AceSpawnCategories.Gun );
		int armor = AceSpawner.CountSpawned( scene, AceSpawnCategories.Armor );
		int ammo = AceSpawner.CountSpawned( scene, AceSpawnCategories.Ammo );
		int racks = AceSpawner.CountSpawned( scene, AceSpawnCategories.Rack );
		return $"Guns {guns}/{AceSpawner.Config.GunLimit} · Armor {armor}/{AceSpawner.Config.ArmorLimit} · Ammo {ammo}/{AceSpawner.Config.AmmoLimit} · Racks {racks}/{AceSpawner.Config.RackLimit}";
	}
}
