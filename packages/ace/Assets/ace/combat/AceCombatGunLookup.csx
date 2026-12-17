// Gun-definition lookup for the combat runtime (Damage-owned). Core's generated
// AceGunDatabase (task-14, Assets/ace/data/guns) is the long-term source; this
// helper maps AceGunData onto the pure-model AceDamageGunDefinition so the firing
// loop never changes when the table is regenerated. Two fixture guns (100mmC,
// 37mmC) are kept as fallback definitions if the database is unavailable.
using System;

public static class AceCombatGunLookup
{
	public static AceDamageGunDefinition Get( string gunId )
	{
		AceGunData gun = AceGunDatabase.Get( gunId );
		if ( gun != null ) return Map( gun );
		return Fallback( gunId );
	}

	public static AceGunData GetCoreGun( string gunId )
	{
		return AceGunDatabase.Get( gunId );
	}

	static AceDamageGunDefinition Map( AceGunData gun )
	{
		AceDamageGunDefinition def = new AceDamageGunDefinition();
		def.Id = gun.Id;
		def.GunClassId = gun.GunClassId;
		def.ClassType = gun.ClassType;
		def.CaliberCm = gun.CaliberCm;
		def.MaxLengthCm = gun.MaxLengthCm;
		def.PropWeightKg = gun.PropWeightKg;
		def.HasRoundMinProjLength = gun.HasRoundMinProjLength;
		def.RoundMinProjLengthCm = gun.RoundMinProjLengthCm;
		def.HasRoundMinProjRatio = gun.HasRoundMinProjRatio;
		def.RoundMinProjRatio = gun.RoundMinProjRatio;
		def.HasMinProjLength = gun.HasMinProjLength;
		def.MinProjLengthCm = gun.MinProjLengthCm;
		def.HasMinProjRatio = gun.HasMinProjRatio;
		def.MinProjRatio = gun.MinProjRatio;
		return def;
	}

	static AceDamageGunDefinition Fallback( string gunId )
	{
		if ( gunId == "100mmC" )
		{
			return new AceDamageGunDefinition
			{
				Id = "100mmC", GunClassId = "C", ClassType = "Gun",
				CaliberCm = 10.0, MaxLengthCm = 93.0, PropWeightKg = 9.5,
			};
		}
		if ( gunId == "37mmC" )
		{
			return new AceDamageGunDefinition
			{
				Id = "37mmC", GunClassId = "C", ClassType = "Gun",
				CaliberCm = 3.7, MaxLengthCm = 48.0, PropWeightKg = 1.125,
			};
		}
		return null;
	}
}
