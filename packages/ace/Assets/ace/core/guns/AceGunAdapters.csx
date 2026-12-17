/// <summary>
/// Bridge between the generated gun/ammo tables (AceGunDatabase) and Damage's pure round-conversion
/// model (AceDamageGunDefinition in ace/damage/AceDamageRoundConversion.csx). Kept outside the
/// generated files so the data tables have no dependency on the combat runtime. Mapping only; no
/// conversion math is duplicated here.
/// </summary>
public static class AceGunAdapters
{
	public static AceDamageGunDefinition ToDamageGunDefinition( AceGunData gun )
	{
		if ( gun == null ) return null;

		var definition = new AceDamageGunDefinition();
		definition.Id = gun.Id;
		definition.GunClassId = gun.GunClassId;
		definition.ClassType = gun.ClassType;
		definition.CaliberCm = gun.CaliberCm;
		definition.MaxLengthCm = gun.MaxLengthCm;
		definition.PropWeightKg = gun.PropWeightKg;
		definition.HasRoundMinProjLength = gun.HasRoundMinProjLength;
		definition.RoundMinProjLengthCm = gun.RoundMinProjLengthCm;
		definition.HasRoundMinProjRatio = gun.HasRoundMinProjRatio;
		definition.RoundMinProjRatio = gun.RoundMinProjRatio;
		definition.HasMinProjLength = gun.HasMinProjLength;
		definition.MinProjLengthCm = gun.MinProjLengthCm;
		definition.HasMinProjRatio = gun.HasMinProjRatio;
		definition.MinProjRatio = gun.MinProjRatio;
		return definition;
	}

	public static AceDamageGunDefinition ToDamageGunDefinition( string gunId )
	{
		return ToDamageGunDefinition( AceGunDatabase.Get( gunId ) );
	}
}
