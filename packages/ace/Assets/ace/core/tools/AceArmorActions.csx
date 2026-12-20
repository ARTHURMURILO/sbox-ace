using System;

/// <summary>
/// Host-side armor set/read logic shared by AceArmorTool (RPCs) and AceArmorToolProbe. Damage owns
/// AceArmor; this helper only calls its public APIs and enforces Core ownership/access.
/// Breen note: callers of out-arg helpers must pass predeclared typed locals (no var/null args).
/// </summary>
public static class AceArmorActions
{
	/// <summary>Get the AceArmor on a root, adding one when the prop is a physical part. Caller must have access.</summary>
	public static bool EnsureArmor( GameObject root, Connection caller, out AceArmor armor, out string error )
	{
		armor = null;
		error = "";

		if ( root == null || !root.IsValid() )
		{
			error = "no target";
			return false;
		}
		if ( !AceToolkit.CanEdit( root, caller ) )
		{
			error = "access denied for this prop";
			return false;
		}

		armor = root.GetComponent<AceArmor>();
		if ( armor != null ) return true;

		bool hasBody = root.GetComponent<Rigidbody>() != null;
		bool hasEntity = root.GetComponent<AceEntity>() != null;
		if ( !hasBody && !hasEntity )
		{
			error = "target needs a rigidbody (or ACE entity) for armor";
			return false;
		}

		armor = root.AddComponent<AceArmor>();
		if ( armor == null )
		{
			error = "could not add AceArmor";
			return false;
		}
		return true;
	}

	/// <summary>Apply material + ductility to an AceArmor and re-derive armour/health from physics (force).</summary>
	public static bool ApplyArmor( AceArmor armor, string materialId, float ductility, Connection caller, out string error )
	{
		error = "";
		if ( armor == null || !armor.IsValid() )
		{
			error = "no ACE armor";
			return false;
		}
		if ( !AceToolkit.CanEdit( armor.GameObject, caller ) )
		{
			error = "access denied for this prop";
			return false;
		}
		if ( string.IsNullOrEmpty( materialId ) || AceArmorMaterialDatabase.Find( materialId ) == null )
		{
			error = "unknown armor material '" + materialId + "'";
			return false;
		}

		armor.MaterialId = materialId;
		armor.Ductility = Math.Clamp( ductility, -0.8f, 0.8f );
		if ( !armor.RecalculateFromPhysics( true ) )
		{
			error = "could not derive armor from physics (needs collider bounds + rigidbody mass)";
			return false;
		}
		armor.NotifyChanged( "armor-apply" );
		return true;
	}

	/// <summary>
	/// ACE Armor Properties left-click path (upstream acearmorprop): set material, ductility and
	/// physical thickness (mm). The ACE formula mass = Area * sqrt(1 + D) * Thickness * 0.00078
	/// * MassMod is written to the rigidbody, then armour/health are re-derived from it.
	/// </summary>
	public static bool ApplyArmorWithThickness( AceArmor armor, string materialId, float ductility, float thicknessMm, Connection caller, out string error )
	{
		error = "";
		if ( armor == null || !armor.IsValid() )
		{
			error = "no ACE armor";
			return false;
		}
		if ( !AceToolkit.CanEdit( armor.GameObject, caller ) )
		{
			error = "access denied for this prop";
			return false;
		}
		var material = AceArmorMaterialDatabase.Find( materialId );
		if ( string.IsNullOrEmpty( materialId ) || material == null )
		{
			error = "unknown armor material '" + materialId + "'";
			return false;
		}
		var body = armor.GetComponent<Rigidbody>();
		if ( body == null )
		{
			error = "target needs a rigidbody for armor thickness";
			return false;
		}
		double area = 0.0;
		if ( !TryGetAreaCm2( armor.GameObject, out area ) )
		{
			error = "could not derive surface area (needs collider or model bounds)";
			return false;
		}

		float clampedDuctility = Math.Clamp( ductility, -0.8f, 0.8f );
		float clampedThickness = Math.Clamp( thicknessMm, 0.1f, 5000f );
		double mass = ArmorMassKg( area, clampedThickness, clampedDuctility, material );
		body.MassOverride = (float)mass;

		armor.MaterialId = materialId;
		armor.Ductility = clampedDuctility;
		if ( !armor.RecalculateFromPhysics( true ) )
		{
			error = "could not derive armor from physics (needs collider bounds + rigidbody mass)";
			return false;
		}
		armor.NotifyChanged( "armor-apply-thickness" );
		return true;
	}

	/// <summary>Upstream acearmorprop CalcArmor mass formula (Area in cm^2, thickness in mm).</summary>
	public static double ArmorMassKg( double areaCm2, double thicknessMm, float ductility, AceArmorMaterial material )
	{
		double d = Math.Clamp( ductility, -0.8f, 0.8f );
		double t = Math.Clamp( thicknessMm, 0.1f, 5000f );
		double massMod = material != null ? material.MassMod : 1.0;
		return areaCm2 * Math.Sqrt( 1.0 + d ) * t * 0.00078 * massMod;
	}

	/// <summary>Surface area in cm^2 from the same collider/model bounds AceArmor derives from.</summary>
	public static bool TryGetAreaCm2( GameObject root, out double areaCm2 )
	{
		areaCm2 = 0.0;
		if ( root == null || !root.IsValid() ) return false;
		Vector3 size = Vector3.Zero;
		Vector3 scale = root.WorldScale;
		var box = root.GetComponent<BoxCollider>();
		if ( box != null )
		{
			size = new Vector3(
				Math.Abs( box.Scale.x * scale.x ),
				Math.Abs( box.Scale.y * scale.y ),
				Math.Abs( box.Scale.z * scale.z ) );
		}
		else
		{
			var renderer = root.GetComponent<ModelRenderer>();
			if ( renderer != null && renderer.Model != null && renderer.Model.IsValid() )
			{
				Vector3 bounds = renderer.Model.Bounds.Size;
				size = new Vector3(
					Math.Abs( bounds.x * scale.x ),
					Math.Abs( bounds.y * scale.y ),
					Math.Abs( bounds.z * scale.z ) );
			}
		}
		if ( size.x <= 0f || size.y <= 0f || size.z <= 0f ) return false;
		areaCm2 = ( size.x * size.y + size.x * size.z + size.y * size.z ) * 6.45;
		return areaCm2 > 0.0;
	}

	/// <summary>
	/// Thickness slider value that reproduces this armor. The ACE thickness formula sets body mass
	/// from the material's MassMod and ACE_CalcArmor divides that MassMod back out, so the stored
	/// MaxArmourMm equals the applied thickness slider value (upstream right-click copies MaxArmour).
	/// </summary>
	public static float PhysicalThicknessMm( AceArmor armor )
	{
		if ( armor == null || !armor.IsValid() ) return 0f;
		return (float)armor.MaxArmourMm;
	}

	/// <summary>
	/// The passive RHA armor a plain rigidbody prop would activate with on first
	/// contact (ACE_Check -> ACE_Activate): armour/health derived from its own
	/// surface area and rigidbody mass at ductility 0. Used by the hover card so
	/// unarmored props show the armor that actually applies instead of a tool
	/// preview. Read-only; never mutates the prop.
	/// </summary>
	public static bool TryDerivePassiveArmor( GameObject hitGo, out double armourMm, out double health )
	{
		armourMm = 0.0;
		health = 0.0;
		if ( hitGo == null || !hitGo.IsValid() ) return false;
		Rigidbody body = hitGo.GetComponentInParent<Rigidbody>( true );
		if ( body == null || !body.IsValid() ) return false;
		GameObject root = body.GameObject;
		if ( root == null || !root.IsValid() ) return false;

		double mass = 0.0;
		if ( body.MassOverride > 0f ) mass = body.MassOverride;
		else
		{
			var physicsBody = body.PhysicsBody;
			if ( physicsBody.IsValid() ) mass = physicsBody.Mass;
		}
		if ( mass <= 0.0 ) return false;

		double area = 0.0;
		if ( !TryGetAreaCm2( root, out area ) )
		{
			// Composite props: child renderer/collider bounds (mirrors
			// AceArmor.TryGetWorldSize fallbacks used by real activation).
			Vector3 size = Vector3.Zero;
			ModelRenderer childRenderer = root.GetComponentInChildren<ModelRenderer>( true );
			if ( childRenderer != null && childRenderer.Model != null && childRenderer.Model.IsValid() )
			{
				Vector3 bounds = childRenderer.Model.Bounds.Size;
				Vector3 childScale = childRenderer.GameObject.WorldScale;
				size = new Vector3( Math.Abs( bounds.x * childScale.x ), Math.Abs( bounds.y * childScale.y ), Math.Abs( bounds.z * childScale.z ) );
			}
			if ( size.x <= 0f || size.y <= 0f || size.z <= 0f )
			{
				Collider anyCollider = root.GetComponentInChildren<Collider>( true );
				if ( anyCollider != null )
				{
					BBox local = anyCollider.LocalBounds;
					Vector3 colliderScale = anyCollider.GameObject.WorldScale;
					size = new Vector3( Math.Abs( local.Size.x * colliderScale.x ), Math.Abs( local.Size.y * colliderScale.y ), Math.Abs( local.Size.z * colliderScale.z ) );
				}
			}
			if ( size.x <= 0f || size.y <= 0f || size.z <= 0f ) return false;
			area = ( size.x * size.y + size.x * size.z + size.y * size.z ) * 6.45;
		}
		if ( area <= 0.0 ) return false;

		// RHA MassMod is 1.0 and passive ductility is 0, matching TryActivatePassive.
		armourMm = AceDamageMath.CalcArmor( area, 0.0, mass );
		health = AceDamageMath.CalcHealth( area, 0.0 );
		return armourMm > 0.0 && health > 0.0;
	}

	/// <summary>One-line readout: material/ductility/armour/health (and destroyed state).</summary>
	public static string FormatStatus( AceArmor armor )
	{
		if ( armor == null || !armor.IsValid() ) return "no ACE armor";
		return string.Format( "{0} duct={1:0.00} armour={2:0.#}/{3:0.#}mm health={4:0.#}/{5:0.#}{6}",
			armor.MaterialId, armor.Ductility, armor.ArmourMm, armor.MaxArmourMm, armor.Health, armor.MaxHealth,
			armor.IsDestroyed ? " DESTROYED" : "" );
	}

	/// <summary>Next material id in database order (for the tool's cycle action).</summary>
	public static string NextMaterialId( string current )
	{
		var all = AceArmorMaterialDatabase.All();
		if ( all == null || all.Length == 0 ) return "RHA";
		int start = 0;
		for ( int i = 0; i < all.Length; i++ )
		{
			if ( all[i] != null && all[i].Id == current ) { start = i; break; }
		}
		var next = all[( start + 1 ) % all.Length];
		return next != null ? next.Id : "RHA";
	}
}
