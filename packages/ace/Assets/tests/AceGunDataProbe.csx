using System;

/// <summary>
/// Small play-mode probe for the generated gun/ammo tables and the bridge to Damage's
/// AceDamageGunDefinition. Checks counts, representative fields, derived ammo types, class data and
/// the adapter, then logs "[ACE] AceGunDataProbe: PASS ...". It mutates nothing.
/// </summary>
public sealed class AceGunDataProbe : Component
{
	bool _ran;
	int _failures;

	protected override void OnUpdate()
	{
		if ( _ran || !Game.IsPlaying ) return;
		_ran = true;

		Check( AceGunDatabase.GunCount == 86, $"GunCount={AceGunDatabase.GunCount}, expected 86" );
		Check( AceGunDatabase.All() != null && AceGunDatabase.All().Length == 86, "All() length is not 86" );
		Check( AceGunClassDatabase.ClassCount == 16, $"ClassCount={AceGunClassDatabase.ClassCount}, expected 16" );
		Check( AceGunDatabase.RoundTypes() != null && AceGunDatabase.RoundTypes().Length == 23, "RoundTypes() length is not 23" );
		Check( AceGunDatabase.Get( null ) == null, "Get(null) should be null" );
		Check( AceGunDatabase.Get( "__missing__" ) == null, "Get(missing) should be null" );

		var gun = AceGunDatabase.Get( "100mmC" );
		Check( gun != null, "100mmC missing" );
		if ( gun != null )
		{
			Check( gun.Name == "100mm Cannon", $"100mmC Name='{gun.Name}'" );
			Check( gun.GunClassId == "C", $"100mmC GunClassId='{gun.GunClassId}'" );
			Check( gun.ClassType == "Gun", $"100mmC ClassType='{gun.ClassType}'" );
			Check( gun.CaliberCm == 10.0, $"100mmC CaliberCm={gun.CaliberCm}" );
			Check( gun.WeightKg == 1400.0, $"100mmC WeightKg={gun.WeightKg}" );
			Check( gun.MaxLengthCm == 93.0, $"100mmC MaxLengthCm={gun.MaxLengthCm}" );
			Check( gun.PropWeightKg == 9.5, $"100mmC PropWeightKg={gun.PropWeightKg}" );
			Check( gun.HasRoundMinProjRatio == false, "100mmC should not have round.minprojratio" );
			Check( gun.CanUseAmmo( "AP" ) && gun.CanUseAmmo( "HE" ), "100mmC should accept AP and HE" );
			Check( !gun.CanUseAmmo( "APFSDS" ), "100mmC (class C) must reject APFSDS" );
			Check( !gun.CanUseAmmo( "Refill" ), "Refill is never a gun ammo type" );
			Check( gun.AmmoTypes != null && gun.AmmoTypes.Length > 0, "100mmC AmmoTypes empty" );
			var cls = gun.GetClass();
			Check( cls != null && cls.Id == "C" && cls.Type == "Gun", "100mmC GetClass did not return class C" );
			Check( cls != null && cls.RofMod == 1.5, $"class C RofMod={cls?.RofMod}" );
			Check( cls != null && cls.NoLoader == false, "class C NoLoader expected false" );

			var def = AceGunAdapters.ToDamageGunDefinition( gun );
			Check( def != null, "adapter returned null for 100mmC" );
			if ( def != null )
			{
				Check( def.Id == "100mmC", $"adapter Id={def.Id}" );
				Check( def.GunClassId == "C", $"adapter GunClassId={def.GunClassId}" );
				Check( def.ClassType == "Gun", $"adapter ClassType={def.ClassType}" );
				Check( def.CaliberCm == 10.0, $"adapter CaliberCm={def.CaliberCm}" );
				Check( def.MaxLengthCm == 93.0, $"adapter MaxLengthCm={def.MaxLengthCm}" );
				Check( def.PropWeightKg == 9.5, $"adapter PropWeightKg={def.PropWeightKg}" );
			}
		}

		var mg = AceGunDatabase.Get( "7.62mmMG" );
		Check( mg != null && mg.GunClassId == "MG" && !mg.CanUseAmmo( "APFSDS" ), "7.62mmMG class/ammo check failed" );

		if ( _failures == 0 )
			AceLog.Info( "AceGunDataProbe: PASS (86 guns, 16 classes, 100mmC fields, derived ammo rules, adapter)" );
		else
			AceLog.Error( $"AceGunDataProbe: FAILED with {_failures} failed check(s)" );
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		_failures++;
		AceLog.Warning( "AceGunDataProbe: FAIL " + failure );
	}
}
