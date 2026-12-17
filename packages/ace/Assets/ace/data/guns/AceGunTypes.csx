// Hand-written data classes for the generated ACE gun tables (AceGunDatabase.csx /
// AceGunClassDatabase.csx). Plain fields mirror ACE's Lua gun-table names and units so the data can
// be compared field-by-field with tests/fixtures/ace-data/*.json. No engine/API dependencies.
//
// Units (same as ACE): caliber in cm, round lengths in cm, propellant weight / gun weight in kg.
// Optional ACE fields are paired with Has* flags so "absent" is distinguishable from zero.

/// <summary>One ACE gun definition registered through ACE.DefineGun. Field names/units follow ACE; AmmoTypes is derived.</summary>
public sealed class AceGunData
{
	public string Id;
	public string Name;
	public string Desc;
	public string Model;
	public string Sound;
	public bool HasSound;
	public string Ent;
	public string Type;
	public string SourceFile;

	public string GunClassId;
	public string ClassType;
	public string ClassName;

	public double CaliberCm;
	public double WeightKg;
	public int Year;

	public bool HasRofMod;
	public double RofMod;       // per-gun rate-of-fire override; ACE uses 1 if absent
	public bool HasMaxRof;
	public double MaxRof;       // per-gun max rate-of-fire override
	public bool GunnerException;
	public bool HasMagSize;
	public int MagSize;
	public bool HasMagReload;
	public double MagReload;
	public bool NoMag;
	public bool HasAutoSound;
	public string AutoSound;

	public string RoundId;
	public double MaxLengthCm;       // ACE round.maxlength
	public double PropWeightKg;      // ACE round.propweight
	public bool HasMinProjLength;    // gun-level minprojlength fallback
	public double MinProjLengthCm;
	public bool HasMinProjRatio;     // gun-level minprojratio fallback
	public double MinProjRatio;
	public bool HasRoundMinProjLength; // round.minprojlength
	public double RoundMinProjLengthCm;
	public bool HasRoundMinProjRatio;  // round.minprojratio
	public double RoundMinProjRatio;

	/// <summary>ACE round types this gun class may fire: ACE.RoundTypes except Refill, minus ACE.AmmoBlacklist[type] containing the class, minus the class ammoBlacklist.</summary>
	public string[] AmmoTypes;

	/// <summary>Resolve this gun's class table (never null for a gun from the generated database).</summary>
	public AceGunClassData GetClass()
	{
		return AceGunClassDatabase.Get( GunClassId );
	}

	/// <summary>True when the derived ACE ammo list contains this round type.</summary>
	public bool CanUseAmmo( string roundType )
	{
		if ( roundType == null || AmmoTypes == null ) return false;
		for ( int i = 0; i < AmmoTypes.Length; i++ )
		{
			if ( AmmoTypes[i] == roundType ) return true;
		}
		return false;
	}
}

/// <summary>One ACE gun class registered through ACE.DefineGunClass.</summary>
public sealed class AceGunClassData
{
	public string Id;
	public string Name;
	public string Desc;
	public string Type;              // ACE "type" field, e.g. "Gun"
	public bool HasYear;
	public int Year;
	public double RofMod;
	public bool HasMaxRof;
	public double MaxRof;
	public double Spread;
	public string MuzzleFlash;
	public string Sound;
	public bool HasSound;
	public bool NoLoader;
	public bool NoLights;
	public bool HasAutoSound;
	public string AutoSound;

	public bool HasLongBarrel;
	public int LongBarrelIndex;
	public string LongBarrelNewPos;
	public int LongBarrelSubmodel;

	public bool HasColor;
	public int[] Color;

	public string[] AmmoBlacklist;
	public string[] AllowedAmmoTypes; // derived, same rule as AceGunData.AmmoTypes
	public string SourceFile;

	public bool CanUseAmmo( string roundType )
	{
		if ( roundType == null || AllowedAmmoTypes == null ) return false;
		for ( int i = 0; i < AllowedAmmoTypes.Length; i++ )
		{
			if ( AllowedAmmoTypes[i] == roundType ) return true;
		}
		return false;
	}
}
