// Calibre-ordered weapon catalogue for Crate Config + the ACE Menu tree.
//
// Crate Config picks a configured weapon the way GMod ACE does: first a weapon
// category (Autocannon, Autoloader, ... / Air-to-Air, ...), then a calibre in
// that category. Only weapons compatible with the selected round are listed,
// and both categories and calibres are ordered smallest calibre first.
using System;
using System.Collections.Generic;
using System.Globalization;

public sealed class AceWeaponChoice
{
	public string Id = "";
	public string Name = "";
	public string CategoryId = "";
	public string CategoryName = "";
	public double CaliberCm;
	public bool IsMissile;
}

public static class AceWeaponCatalog
{
	public static string CategoryLabel( string categoryId )
	{
		if ( string.IsNullOrEmpty( categoryId ) ) return "Other";
		AceGunClassData cls = AceGunClassDatabase.Get( categoryId );
		if ( cls != null && !string.IsNullOrEmpty( cls.Name ) ) return cls.Name;
		if ( categoryId == "AAM" ) return "Air-to-Air";
		if ( categoryId == "SAM" ) return "Surface-to-Air";
		if ( categoryId == "UAR" ) return "Unguided";
		return categoryId;
	}

	public static string FormatCaliber( double caliberCm )
	{
		double mm = caliberCm * 10.0;
		// Upstream ACE data has a few typo calibres (30mmAC, the short 30mm HMG and
		// the 20mm GL all carry caliber = 3.01 cm, which printed as "30.1 mm"). Snap
		// values within 0.1 mm of a whole millimetre for display; the data behind the
		// derived ballistics stays untouched.
		if ( mm >= 10.0 )
		{
			double whole = Math.Round( mm );
			if ( Math.Abs( mm - whole ) <= 0.1 + 1e-9 ) mm = whole;
		}
		if ( mm >= 10.0 ) return mm.ToString( "0.#", CultureInfo.InvariantCulture ) + " mm";
		return mm.ToString( "0.##", CultureInfo.InvariantCulture ) + " mm";
	}

	public static string CategoryOf( string weaponId )
	{
		AceGunData gun = AceGunDatabase.Get( weaponId );
		if ( gun != null ) return gun.GunClassId ?? "";
		AceMissileSpec missile = AceMissileDatabase.Find( weaponId );
		if ( missile != null ) return missile.GunClassId ?? "";
		return "";
	}

	public static double CaliberCmOf( string weaponId )
	{
		AceGunData gun = AceGunDatabase.Get( weaponId );
		if ( gun != null ) return gun.CaliberCm;
		AceMissileSpec missile = AceMissileDatabase.Find( weaponId );
		if ( missile != null ) return missile.CaliberCm;
		return 0.0;
	}

	public static AceWeaponChoice Find( string weaponId )
	{
		if ( string.IsNullOrEmpty( weaponId ) ) return null;
		AceGunData gun = AceGunDatabase.Get( weaponId );
		if ( gun != null )
		{
			return new AceWeaponChoice
			{
				Id = gun.Id,
				Name = string.IsNullOrEmpty( gun.Name ) ? gun.Id : gun.Name,
				CategoryId = gun.GunClassId ?? "",
				CategoryName = CategoryLabel( gun.GunClassId ),
				CaliberCm = gun.CaliberCm,
				IsMissile = false,
			};
		}
		AceMissileSpec missile = AceMissileDatabase.Find( weaponId );
		if ( missile == null ) return null;
		return new AceWeaponChoice
		{
			Id = missile.Id,
			Name = string.IsNullOrEmpty( missile.Name ) ? missile.Id : missile.Name,
			CategoryId = missile.GunClassId ?? "",
			CategoryName = CategoryLabel( missile.GunClassId ),
			CaliberCm = missile.CaliberCm,
			IsMissile = true,
		};
	}


	/// <summary>Gun categories that have at least one gun, ordered by smallest calibre.</summary>
	public static List<string> GunCategoriesByCaliber()
	{
		var categories = new List<string>();
		var minimum = new Dictionary<string, double>();
		foreach ( AceGunData gun in AceGunDatabase.All() )
		{
			if ( gun == null ) continue;
			AddCategory( categories, minimum, gun.GunClassId ?? "", gun.CaliberCm );
		}
		SortCategories( categories, minimum );
		return categories;
	}

	/// <summary>All guns in one category, calibre ascending.</summary>
	public static List<AceWeaponChoice> GunsInCategory( string categoryId )
	{
		var list = new List<AceWeaponChoice>();
		if ( string.IsNullOrEmpty( categoryId ) ) return list;
		foreach ( AceGunData gun in AceGunDatabase.All() )
		{
			if ( gun == null || gun.GunClassId != categoryId ) continue;
			AceWeaponChoice choice = Find( gun.Id );
			if ( choice != null ) list.Add( choice );
		}
		list.Sort( ( a, b ) => CompareByCaliber( a, b ) );
		return list;
	}

	/// <summary>Missile groups that have at least one missile, ordered by smallest calibre.</summary>
	public static List<string> MissileCategoriesByCaliber()
	{
		var categories = new List<string>();
		var minimum = new Dictionary<string, double>();
		for ( int i = 0; i < AceMissileDatabase.Missiles.Length; i++ )
		{
			AceMissileSpec spec = AceMissileDatabase.Missiles[i];
			if ( spec == null ) continue;
			AddCategory( categories, minimum, spec.GunClassId ?? "", spec.CaliberCm );
		}
		SortCategories( categories, minimum );
		return categories;
	}

	/// <summary>All missiles in one group, calibre ascending.</summary>
	public static List<AceWeaponChoice> MissilesInCategory( string categoryId )
	{
		var list = new List<AceWeaponChoice>();
		if ( string.IsNullOrEmpty( categoryId ) ) return list;
		for ( int i = 0; i < AceMissileDatabase.Missiles.Length; i++ )
		{
			AceMissileSpec spec = AceMissileDatabase.Missiles[i];
			if ( spec == null || spec.GunClassId != categoryId ) continue;
			AceWeaponChoice choice = Find( spec.Id );
			if ( choice != null ) list.Add( choice );
		}
		list.Sort( ( a, b ) => CompareByCaliber( a, b ) );
		return list;
	}

	/// <summary>
	/// Rack ids the player may pick for a missile in the ACE Menu: the missile's
	/// preferred rack first, then every whitelisted rack (duplicates removed).
	/// </summary>
	public static List<string> RackIdsForMissile( AceMissileSpec spec )
	{
		var list = new List<string>();
		if ( spec == null ) return list;
		if ( !string.IsNullOrEmpty( spec.DefaultRack ) ) list.Add( spec.DefaultRack );
		if ( spec.RackIds != null )
		{
			for ( int i = 0; i < spec.RackIds.Length; i++ )
			{
				string id = spec.RackIds[i];
				if ( !string.IsNullOrEmpty( id ) && !list.Contains( id ) ) list.Add( id );
			}
		}
		return list;
	}

	/// <summary>Dropdown label for a rack option: rack name + capacity + weight.</summary>
	public static string RackOptionTitle( string rackId )
	{
		AceRackDef rack = AceRackDatabase.Find( rackId );
		if ( rack == null ) return string.IsNullOrEmpty( rackId ) ? "Rack" : rackId;
		string what = string.IsNullOrEmpty( rack.Name ) ? rack.Id : rack.Name;
		string cap = Math.Max( rack.MagSize, 1 ) + ( rack.MagSize == 1 ? " missile" : " missiles" );
		return what + " · " + cap + " · " + rack.WeightKg.ToString( "0.#", CultureInfo.InvariantCulture ) + " kg";
	}

	static void SortCategories( List<string> categories, Dictionary<string, double> minimum )
	{
		categories.Sort( ( a, b ) =>
		{
			double ma = minimum.ContainsKey( a ) ? minimum[a] : 0.0;
			double mb = minimum.ContainsKey( b ) ? minimum[b] : 0.0;
			int cmp = ma.CompareTo( mb );
			if ( cmp != 0 ) return cmp;
			return string.CompareOrdinal( CategoryLabel( a ), CategoryLabel( b ) );
		} );
	}

	/// <summary>All weapons compatible with roundType, grouped by category (smallest category first), calibre ascending in each.</summary>
	public static List<AceWeaponChoice> ForRound( string roundType )
	{
		var categories = CategoriesForRound( roundType );
		var result = new List<AceWeaponChoice>();
		for ( int i = 0; i < categories.Count; i++ )
		{
			List<AceWeaponChoice> inCat = InCategory( roundType, categories[i] );
			for ( int j = 0; j < inCat.Count; j++ ) result.Add( inCat[j] );
		}
		return result;
	}

	/// <summary>Categories that have at least one weapon compatible with roundType, ordered by their smallest calibre.</summary>
	public static List<string> CategoriesForRound( string roundType )
	{
		var categories = new List<string>();
		var minimum = new Dictionary<string, double>();
		foreach ( AceGunData gun in AceGunDatabase.All() )
		{
			if ( gun == null || !AceInfo.IsWeaponRoundAllowed( gun.Id, roundType ) ) continue;
			string cat = gun.GunClassId ?? "";
			AddCategory( categories, minimum, cat, gun.CaliberCm );
		}
		for ( int i = 0; i < AceMissileDatabase.Missiles.Length; i++ )
		{
			AceMissileSpec spec = AceMissileDatabase.Missiles[i];
			if ( spec == null || !AceInfo.IsWeaponRoundAllowed( spec.Id, roundType ) ) continue;
			string cat = spec.GunClassId ?? "";
			AddCategory( categories, minimum, cat, spec.CaliberCm );
		}
		categories.Sort( ( a, b ) =>
		{
			double ma = minimum.ContainsKey( a ) ? minimum[a] : 0.0;
			double mb = minimum.ContainsKey( b ) ? minimum[b] : 0.0;
			int cmp = ma.CompareTo( mb );
			if ( cmp != 0 ) return cmp;
			return string.CompareOrdinal( CategoryLabel( a ), CategoryLabel( b ) );
		} );
		return categories;
	}

	static void AddCategory( List<string> categories, Dictionary<string, double> minimum, string categoryId, double caliberCm )
	{
		if ( !minimum.ContainsKey( categoryId ) )
		{
			minimum[categoryId] = caliberCm;
			categories.Add( categoryId );
		}
		else if ( caliberCm < minimum[categoryId] )
		{
			minimum[categoryId] = caliberCm;
		}
	}

	/// <summary>Compatible weapons in one category, calibre ascending (name/id tiebreak).</summary>
	public static List<AceWeaponChoice> InCategory( string roundType, string categoryId )
	{
		var list = new List<AceWeaponChoice>();
		if ( string.IsNullOrEmpty( categoryId ) ) return list;
		foreach ( AceGunData gun in AceGunDatabase.All() )
		{
			if ( gun == null || gun.GunClassId != categoryId ) continue;
			if ( !AceInfo.IsWeaponRoundAllowed( gun.Id, roundType ) ) continue;
			AceWeaponChoice choice = Find( gun.Id );
			if ( choice != null ) list.Add( choice );
		}
		for ( int i = 0; i < AceMissileDatabase.Missiles.Length; i++ )
		{
			AceMissileSpec spec = AceMissileDatabase.Missiles[i];
			if ( spec == null || spec.GunClassId != categoryId ) continue;
			if ( !AceInfo.IsWeaponRoundAllowed( spec.Id, roundType ) ) continue;
			AceWeaponChoice choice = Find( spec.Id );
			if ( choice != null ) list.Add( choice );
		}
		list.Sort( ( a, b ) => CompareByCaliber( a, b ) );
		return list;
	}

	public static int CompareByCaliber( AceWeaponChoice a, AceWeaponChoice b )
	{
		if ( a == null || b == null ) return 0;
		int cmp = a.CaliberCm.CompareTo( b.CaliberCm );
		if ( cmp != 0 ) return cmp;
		cmp = string.CompareOrdinal( a.Name ?? "", b.Name ?? "" );
		if ( cmp != 0 ) return cmp;
		return string.CompareOrdinal( a.Id ?? "", b.Id ?? "" );
	}

	public static AceWeaponChoice FirstForRound( string roundType )
	{
		List<AceWeaponChoice> all = ForRound( roundType );
		return all.Count > 0 ? all[0] : null;
	}

	public static AceWeaponChoice FirstInCategory( string roundType, string categoryId )
	{
		List<AceWeaponChoice> list = InCategory( roundType, categoryId );
		return list.Count > 0 ? list[0] : null;
	}

	/// <summary>
	/// Per-option labels for the calibre dropdown. A category where every calibre is unique
	/// can show bare calibres; if any calibre repeats in the category (e.g. 20mmAC/20mmHAC)
	/// every option in that category carries its weapon name, so the list never mixes bare
	/// and suffixed calibres (25mmAC used to show as just "25 mm" beside "20 mm · Autocannon").
	/// </summary>
	public static List<string> CaliberOptionLabels( List<AceWeaponChoice> choices )
	{
		var labels = new List<string>();
		if ( choices == null ) return labels;
		bool hasDuplicateCalibre = false;
		for ( int i = 0; i < choices.Count && !hasDuplicateCalibre; i++ )
		{
			string label = FormatCaliber( choices[i].CaliberCm );
			for ( int j = i + 1; j < choices.Count; j++ )
			{
				// Duplicate = the same displayed calibre, so a snapped 30.1mm and a
				// 30mm weapon in one category are disambiguated by name.
				if ( FormatCaliber( choices[j].CaliberCm ) == label ) { hasDuplicateCalibre = true; break; }
			}
		}
		for ( int i = 0; i < choices.Count; i++ )
		{
			AceWeaponChoice choice = choices[i];
			string label = FormatCaliber( choice.CaliberCm );
			if ( hasDuplicateCalibre ) label += " · " + ShortWeaponName( choice );
			labels.Add( label );
		}
		return labels;
	}


	static string ShortWeaponName( AceWeaponChoice choice )
	{
		string name = choice.Name ?? choice.Id ?? "";
		string prefix = FormatCaliber( choice.CaliberCm ).Replace( " ", "" );
		if ( name.StartsWith( prefix + " ", StringComparison.OrdinalIgnoreCase ) )
			return name.Substring( prefix.Length ).Trim();
		return name;
	}

	/// <summary>Calibre-ordered gun choices for the top tree; each gun carries its category.</summary>
	public static List<AceWeaponChoice> SortedGuns()
	{
		var categories = new List<string>();
		var minimum = new Dictionary<string, double>();
		foreach ( AceGunData gun in AceGunDatabase.All() )
		{
			if ( gun == null ) continue;
			AddCategory( categories, minimum, gun.GunClassId ?? "", gun.CaliberCm );
		}
		categories.Sort( ( a, b ) =>
		{
			double ma = minimum.ContainsKey( a ) ? minimum[a] : 0.0;
			double mb = minimum.ContainsKey( b ) ? minimum[b] : 0.0;
			int cmp = ma.CompareTo( mb );
			if ( cmp != 0 ) return cmp;
			return string.CompareOrdinal( CategoryLabel( a ), CategoryLabel( b ) );
		} );

		var result = new List<AceWeaponChoice>();
		for ( int c = 0; c < categories.Count; c++ )
		{
			var inCat = new List<AceWeaponChoice>();
			foreach ( AceGunData gun in AceGunDatabase.All() )
			{
				if ( gun == null || gun.GunClassId != categories[c] ) continue;
				AceWeaponChoice choice = Find( gun.Id );
				if ( choice != null ) inCat.Add( choice );
			}
			inCat.Sort( ( a, b ) => CompareByCaliber( a, b ) );
			for ( int i = 0; i < inCat.Count; i++ ) result.Add( inCat[i] );
		}
		return result;
	}
}
