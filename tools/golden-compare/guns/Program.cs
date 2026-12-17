using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

static class Program
{
	static int _checks;
	static int _failures;

	static void Check( bool condition, string message )
	{
		_checks++;
		if ( condition ) return;
		_failures++;
		if ( _failures <= 80 ) Console.WriteLine( "FAIL: " + message );
	}

	static JsonElement Load( string path )
	{
		using var doc = JsonDocument.Parse( File.ReadAllText( path ) );
		return doc.RootElement.Clone();
	}

	static bool Has( JsonElement obj, string key )
	{
		return obj.TryGetProperty( key, out var v ) && v.ValueKind != JsonValueKind.Null;
	}

	static string S( JsonElement obj, string key )
	{
		return obj.TryGetProperty( key, out var v ) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
	}

	static double D( JsonElement obj, string key ) => obj.GetProperty( key ).GetDouble();
	static int I( JsonElement obj, string key ) => obj.GetProperty( key ).GetInt32();
	static bool B( JsonElement obj, string key ) => obj.TryGetProperty( key, out var v ) && v.ValueKind == JsonValueKind.True;

	static void Approx( double actual, double expected, string id, string field )
	{
		double tol = 1e-12 * Math.Max( 1.0, Math.Max( Math.Abs( actual ), Math.Abs( expected ) ) );
		Check( Math.Abs( actual - expected ) <= tol, $"{id}.{field}: got {actual:R}, expected {expected:R}" );
	}

	static bool StringArrayEquals( string[] actual, JsonElement expected )
	{
		if ( expected.ValueKind != JsonValueKind.Array ) return actual == null;
		int n = expected.GetArrayLength();
		if ( actual == null || actual.Length != n ) return false;
		int i = 0;
		foreach ( var item in expected.EnumerateArray() )
		{
			if ( actual[i] != item.GetString() ) return false;
			i++;
		}
		return true;
	}

	static void Main()
	{
		string dir = Path.Combine( AppContext.BaseDirectory, "fixtures" );
		var gunFixture = Load( Path.Combine( dir, "guns.json" ) );
		var classFixture = Load( Path.Combine( dir, "gun_classes.json" ) );
		var gunsRaw = gunFixture.GetProperty( "guns" );
		var classesRaw = classFixture.GetProperty( "gun_classes" );
		var ammoByClass = gunFixture.GetProperty( "ammo_types_by_class" );

		var rawIds = new List<string>();
		foreach ( var p in gunsRaw.EnumerateObject() ) rawIds.Add( p.Name );
		var rawClassIds = new List<string>();
		foreach ( var p in classesRaw.EnumerateObject() ) rawClassIds.Add( p.Name );
		rawIds.Sort( StringComparer.Ordinal );
		rawClassIds.Sort( StringComparer.Ordinal );

		Check( AceGunDatabase.GunCount == rawIds.Count, $"GunCount {AceGunDatabase.GunCount} != fixture {rawIds.Count}" );
		Check( AceGunDatabase.GunCount == 86, "expected 86 guns in fixture" );

		var allGuns = AceGunDatabase.All();
		Check( allGuns != null && allGuns.Length == rawIds.Count, "AceGunDatabase.All() length mismatch" );
		for ( int i = 0; i < rawIds.Count && i < allGuns.Length; i++ )
		{
			Check( allGuns[i].Id == rawIds[i], $"gun order mismatch at {i}: {allGuns[i].Id} vs {rawIds[i]}" );
		}

		int gunsChecked = 0;
		foreach ( string id in rawIds )
		{
			var raw = gunsRaw.GetProperty( id );
			var gun = AceGunDatabase.Get( id );
			Check( gun != null, $"{id}: missing from AceGunDatabase" );
			if ( gun == null ) continue;
			gunsChecked++;

			Check( ReferenceEquals( gun, AceGunDatabase.Get( id ) ), $"{id}: Get does not return stable instance" );
			Check( AceGunDatabase.Contains( id ), $"{id}: Contains false" );

			Check( gun.Id == id, $"{id}: Id field {gun.Id}" );
			Check( gun.Name == S( raw, "name" ), $"{id}.Name" );
			Check( gun.Desc == S( raw, "desc" ), $"{id}.Desc" );
			Check( gun.Model == S( raw, "model" ), $"{id}.Model" );
			Check( gun.Ent == S( raw, "ent" ), $"{id}.Ent" );
			Check( gun.Type == S( raw, "type" ), $"{id}.Type" );
			Check( gun.SourceFile == S( raw, "source_file" ), $"{id}.SourceFile" );

			bool hasSound = Has( raw, "sound" );
			Check( gun.HasSound == hasSound, $"{id}.HasSound" );
			Check( gun.Sound == ( hasSound ? S( raw, "sound" ) : null ), $"{id}.Sound" );

			string classId = S( raw, "gunclass" );
			var clsRaw = classesRaw.GetProperty( classId );
			Check( gun.GunClassId == classId, $"{id}.GunClassId" );
			Check( gun.ClassType == S( clsRaw, "type" ), $"{id}.ClassType" );
			Check( gun.ClassName == S( clsRaw, "name" ), $"{id}.ClassName" );
			Check( ReferenceEquals( gun.GetClass(), AceGunClassDatabase.Get( classId ) ), $"{id}.GetClass" );

			Approx( gun.CaliberCm, D( raw, "caliber" ), id, "CaliberCm" );
			Approx( gun.WeightKg, D( raw, "weight" ), id, "WeightKg" );
			Check( gun.Year == I( raw, "year" ), $"{id}.Year" );

			bool hasRof = Has( raw, "rofmod" );
			Check( gun.HasRofMod == hasRof, $"{id}.HasRofMod" );
			if ( hasRof ) Approx( gun.RofMod, D( raw, "rofmod" ), id, "RofMod" );
			bool hasMaxRof = Has( raw, "maxrof" );
			Check( gun.HasMaxRof == hasMaxRof, $"{id}.HasMaxRof" );
			if ( hasMaxRof ) Approx( gun.MaxRof, D( raw, "maxrof" ), id, "MaxRof" );
			Check( gun.GunnerException == B( raw, "gunnerexception" ), $"{id}.GunnerException" );
			bool hasMag = Has( raw, "magsize" );
			Check( gun.HasMagSize == hasMag, $"{id}.HasMagSize" );
			if ( hasMag ) Check( gun.MagSize == I( raw, "magsize" ), $"{id}.MagSize" );
			bool hasMagReload = Has( raw, "magreload" );
			Check( gun.HasMagReload == hasMagReload, $"{id}.HasMagReload" );
			if ( hasMagReload ) Approx( gun.MagReload, D( raw, "magreload" ), id, "MagReload" );
			Check( gun.NoMag == B( raw, "nomag" ), $"{id}.NoMag" );
			bool hasAuto = Has( raw, "autosound" );
			Check( gun.HasAutoSound == hasAuto, $"{id}.HasAutoSound" );
			Check( gun.AutoSound == ( hasAuto ? S( raw, "autosound" ) : null ), $"{id}.AutoSound" );

			var roundRaw = raw.GetProperty( "round" );
			Check( gun.RoundId == S( roundRaw, "id" ), $"{id}.RoundId" );
			Approx( gun.MaxLengthCm, D( roundRaw, "maxlength" ), id, "MaxLengthCm" );
			Approx( gun.PropWeightKg, D( roundRaw, "propweight" ), id, "PropWeightKg" );
			bool hasRoundMinLen = Has( roundRaw, "minprojlength" );
			Check( gun.HasRoundMinProjLength == hasRoundMinLen, $"{id}.HasRoundMinProjLength" );
			if ( hasRoundMinLen ) Approx( gun.RoundMinProjLengthCm, D( roundRaw, "minprojlength" ), id, "RoundMinProjLengthCm" );
			bool hasRoundMinRatio = Has( roundRaw, "minprojratio" );
			Check( gun.HasRoundMinProjRatio == hasRoundMinRatio, $"{id}.HasRoundMinProjRatio" );
			if ( hasRoundMinRatio ) Approx( gun.RoundMinProjRatio, D( roundRaw, "minprojratio" ), id, "RoundMinProjRatio" );
			bool hasGunMinLen = Has( raw, "minprojlength" );
			Check( gun.HasMinProjLength == hasGunMinLen, $"{id}.HasMinProjLength" );
			if ( hasGunMinLen ) Approx( gun.MinProjLengthCm, D( raw, "minprojlength" ), id, "MinProjLengthCm" );
			bool hasGunMinRatio = Has( raw, "minprojratio" );
			Check( gun.HasMinProjRatio == hasGunMinRatio, $"{id}.HasMinProjRatio" );
			if ( hasGunMinRatio ) Approx( gun.MinProjRatio, D( raw, "minprojratio" ), id, "MinProjRatio" );

			var expectedAmmo = ammoByClass.GetProperty( classId );
			Check( StringArrayEquals( gun.AmmoTypes, expectedAmmo ), $"{id}.AmmoTypes does not match ammo_types_by_class[{classId}]" );
			foreach ( var roundType in expectedAmmo.EnumerateArray() )
			{
				Check( gun.CanUseAmmo( roundType.GetString() ), $"{id}.CanUseAmmo({roundType.GetString()}) false" );
			}
			Check( !gun.CanUseAmmo( "Refill" ), $"{id}.CanUseAmmo(Refill) should be false" );
			Check( !gun.CanUseAmmo( null ), $"{id}.CanUseAmmo(null) should be false" );
			Check( !gun.CanUseAmmo( "__no_such_round__" ), $"{id}.CanUseAmmo(unknown) should be false" );
		}

		Check( gunsChecked == rawIds.Count, $"checked {gunsChecked} guns of {rawIds.Count}" );
		Check( AceGunDatabase.Get( null ) == null, "Get(null) should be null" );
		Check( AceGunDatabase.Get( "__missing__" ) == null, "Get(missing) should be null" );
		Check( !AceGunDatabase.Contains( "__missing__" ), "Contains(missing) should be false" );

		Check( AceGunClassDatabase.ClassCount == rawClassIds.Count, $"ClassCount {AceGunClassDatabase.ClassCount} != fixture {rawClassIds.Count}" );
		Check( AceGunClassDatabase.ClassCount == 16, "expected 16 classes in fixture" );
		var allClasses = AceGunClassDatabase.All();
		Check( allClasses != null && allClasses.Length == rawClassIds.Count, "AceGunClassDatabase.All() length mismatch" );
		for ( int i = 0; i < rawClassIds.Count && i < allClasses.Length; i++ )
		{
			Check( allClasses[i].Id == rawClassIds[i], $"class order mismatch at {i}" );
		}

		foreach ( string id in rawClassIds )
		{
			var raw = classesRaw.GetProperty( id );
			var cls = AceGunClassDatabase.Get( id );
			Check( cls != null, $"{id}: missing from AceGunClassDatabase" );
			if ( cls == null ) continue;

			Check( cls.Id == id, $"{id}.Id" );
			Check( cls.Name == S( raw, "name" ), $"{id}.Name" );
			Check( cls.Desc == S( raw, "desc" ), $"{id}.Desc" );
			Check( cls.Type == S( raw, "type" ), $"{id}.Type" );
			bool hasYear = Has( raw, "year" );
			Check( cls.HasYear == hasYear, $"{id}.HasYear" );
			if ( hasYear ) Check( cls.Year == I( raw, "year" ), $"{id}.Year" );
			Approx( cls.RofMod, D( raw, "rofmod" ), id, "RofMod" );
			bool hasMaxRof = Has( raw, "maxrof" );
			Check( cls.HasMaxRof == hasMaxRof, $"{id}.HasMaxRof" );
			if ( hasMaxRof ) Approx( cls.MaxRof, D( raw, "maxrof" ), id, "MaxRof" );
			Approx( cls.Spread, D( raw, "spread" ), id, "Spread" );
			Check( cls.MuzzleFlash == S( raw, "muzzleflash" ), $"{id}.MuzzleFlash" );
			bool hasSound = Has( raw, "sound" );
			Check( cls.HasSound == hasSound, $"{id}.HasSound" );
			Check( cls.Sound == ( hasSound ? S( raw, "sound" ) : null ), $"{id}.Sound" );
			Check( cls.NoLoader == B( raw, "noloader" ), $"{id}.NoLoader" );
			Check( cls.NoLights == B( raw, "nolights" ), $"{id}.NoLights" );
			bool hasAuto = Has( raw, "autosound" );
			Check( cls.HasAutoSound == hasAuto, $"{id}.HasAutoSound" );
			Check( cls.AutoSound == ( hasAuto ? S( raw, "autosound" ) : null ), $"{id}.AutoSound" );

			bool hasBarrel = raw.TryGetProperty( "longbarrel", out var barrel ) && barrel.ValueKind == JsonValueKind.Object;
			Check( cls.HasLongBarrel == hasBarrel, $"{id}.HasLongBarrel" );
			if ( hasBarrel )
			{
				if ( barrel.TryGetProperty( "index", out var bi ) ) Check( cls.LongBarrelIndex == bi.GetInt32(), $"{id}.LongBarrelIndex" );
				if ( barrel.TryGetProperty( "newpos", out var bp ) ) Check( cls.LongBarrelNewPos == bp.GetString(), $"{id}.LongBarrelNewPos" );
				if ( barrel.TryGetProperty( "submodel", out var bs ) ) Check( cls.LongBarrelSubmodel == bs.GetInt32(), $"{id}.LongBarrelSubmodel" );
			}
			bool hasColor = raw.TryGetProperty( "color", out var color ) && color.ValueKind == JsonValueKind.Array;
			Check( cls.HasColor == hasColor, $"{id}.HasColor" );
			if ( hasColor )
			{
				var expectedColor = color.EnumerateArray().Select( v => v.GetInt32() ).ToArray();
				Check( cls.Color != null && cls.Color.SequenceEqual( expectedColor ), $"{id}.Color" );
			}
			bool hasBlacklist = raw.TryGetProperty( "ammoBlacklist", out var bl ) && bl.ValueKind == JsonValueKind.Array;
			if ( hasBlacklist ) Check( StringArrayEquals( cls.AmmoBlacklist, bl ), $"{id}.AmmoBlacklist" );
			else Check( cls.AmmoBlacklist == null, $"{id}.AmmoBlacklist should be null when absent" );

			Check( StringArrayEquals( cls.AllowedAmmoTypes, ammoByClass.GetProperty( id ) ), $"{id}.AllowedAmmoTypes" );
			foreach ( var roundType in ammoByClass.GetProperty( id ).EnumerateArray() )
			{
				Check( cls.CanUseAmmo( roundType.GetString() ), $"{id}.CanUseAmmo({roundType.GetString()}) false" );
			}
			Check( cls.SourceFile == S( raw, "source_file" ), $"{id}.SourceFile" );
		}

		Check( AceGunClassDatabase.Get( null ) == null, "class Get(null) should be null" );
		Check( AceGunClassDatabase.Get( "__missing__" ) == null, "class Get(missing) should be null" );

		var roundTypes = gunFixture.GetProperty( "round_types" );
		Check( StringArrayEquals( AceGunDatabase.RoundTypes(), roundTypes ), "RoundTypes() differs from fixture round_types" );

		Console.WriteLine( $"ACE gun data golden tests: {gunsChecked} guns, {rawClassIds.Count} classes" );
		Console.WriteLine( $"  checks={_checks} failures={_failures}" );
		if ( _failures == 0 ) Console.WriteLine( "ACE gun data golden tests: PASS" );
		Environment.Exit( _failures == 0 ? 0 : 1 );
	}
}
