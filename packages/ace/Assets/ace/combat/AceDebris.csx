// Kill wreck ("slag") presentation. ACE GMod replaces a killed prop with ONE
// same-model ace_debris body (30 s lifetime, parent velocity + impulse). This port
// keeps the killed prop itself as the wreck: its colliders are already disabled by
// the kill path, so the slag is the same model, non-solid, tinted dark and hidden
// again after the ACE debris lifetime. Flying debris is left to the explosion
// prefab's particles instead of spawning cube chunks (the old divergence).
using System;
using System.Collections.Generic;

/// <summary>Timed presentation wrapper for a kill wreck: tints it as slag, then hides it.</summary>
public sealed class AceDebrisChunk : Component
{
	[Property, Title( "Lifetime (s)" )]
	public float LifetimeSeconds { get; set; } = 30f;

	/// <summary>Hide the renderers at the end instead of destroying the (synced) prop.</summary>
	[Property, Title( "Hide at end" )]
	public bool HideAtEnd { get; set; } = true;

	float _age;

	protected override void OnUpdate()
	{
		_age += Time.Delta;
		if ( _age < LifetimeSeconds ) return;
		if ( HideAtEnd )
		{
			foreach ( ModelRenderer renderer in GameObject.GetComponentsInChildren<ModelRenderer>( true ) )
			{
				if ( renderer != null ) renderer.Enabled = false;
			}
			Enabled = false;
			return;
		}
		GameObject.Destroy();
	}
}

public static class AceDebris
{
	/// <summary>ACE.DebrisScale: props at/below this bounding radius spawn no debris (inches).</summary>
	public const double MinBoundingRadiusInches = 10.0;

	/// <summary>ACE ace_debris_lifetime default (seconds).</summary>
	public const float LifetimeSeconds = 30f;

	// Dark scorched-metal tint standing in for ACE's debris material override.
	public static readonly Color SlagTint = new Color( 0.22f, 0.2f, 0.18f, 1f );

	/// <summary>
	/// Turns a killed armor part into a non-solid slag wreck (same model, dark tint,
	/// ACE debris lifetime) and returns 1 when a wreck was made, 0 otherwise.
	/// ERA (explosive-material) parts never leave a wreck (ACE rule).
	/// </summary>
	public static int SpawnSlagForArmor( AceArmor armor, Vector3 hitDirection, AceDamageRandom rng )
	{
		if ( armor == null || !armor.GameObject.IsValid() ) return 0;
		if ( !Networking.IsHost ) return 0;
		if ( armor.GameObject.GetComponent<AceDebrisChunk>() != null ) return 0;

		AceArmorMaterial material = AceArmorMaterialDatabase.Get( armor.MaterialId );
		if ( material != null && material.IsExplosive ) return 0;

		Vector3 size = GetWorldSize( armor.GameObject );
		double boundingRadius = 0.5 * Math.Max( size.x, Math.Max( size.y, size.z ) );
		if ( boundingRadius <= MinBoundingRadiusInches ) return 0;

		// The wreck is the killed prop: keep its model visible with a slag tint.
		List<ModelRenderer> renderers = new List<ModelRenderer>();
		ModelRenderer own = armor.GameObject.GetComponent<ModelRenderer>();
		if ( own != null ) renderers.Add( own );
		foreach ( ModelRenderer child in armor.GameObject.GetComponentsInChildren<ModelRenderer>( true ) )
		{
			if ( child != null && child != own ) renderers.Add( child );
		}
		if ( renderers.Count == 0 ) return 0;

		foreach ( ModelRenderer renderer in renderers )
		{
			renderer.Enabled = true;
			renderer.Tint = SlagTint;
		}

		AceDebrisChunk slag = armor.GameObject.AddComponent<AceDebrisChunk>();
		if ( slag != null )
		{
			slag.LifetimeSeconds = LifetimeSeconds;
			slag.HideAtEnd = true;
		}

		AceLog.Info( $"AceDebris: slag wreck for killed '{armor.GameObject.Name}' (radius={boundingRadius:0.#}in, renderers={renderers.Count}, non-solid)." );
		return 1;
	}

	static Vector3 GetWorldSize( GameObject go )
	{
		Vector3 scale = go.WorldScale;
		var box = go.GetComponent<BoxCollider>();
		if ( box != null )
		{
			return new Vector3(
				Math.Abs( box.Scale.x * scale.x ),
				Math.Abs( box.Scale.y * scale.y ),
				Math.Abs( box.Scale.z * scale.z ) );
		}
		var renderer = go.GetComponent<ModelRenderer>();
		if ( renderer != null && renderer.Model != null && renderer.Model.IsValid() )
		{
			Vector3 bounds = renderer.Model.Bounds.Size;
			return new Vector3(
				Math.Abs( bounds.x * scale.x ),
				Math.Abs( bounds.y * scale.y ),
				Math.Abs( bounds.z * scale.z ) );
		}
		return new Vector3( 20f, 20f, 20f );
	}
}
