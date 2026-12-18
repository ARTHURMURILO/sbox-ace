// Kill wreck ("slag") presentation. ACE GMod replaces a killed prop with ONE
// same-model ace_debris body (30 s lifetime, parent velocity + impulse). This port
// keeps the killed prop itself as the wreck (dupe/sync safety): the same model is
// tinted dark, its physics body is woken so it falls and settles, and it is hidden
// again after the ACE debris lifetime. Flying debris is left to the explosion
// prefab's particles instead of spawning cube chunks (the old divergence).
using System;
using System.Collections.Generic;

/// <summary>Timed presentation wrapper for a kill wreck: tints it as slag, then hides it.</summary>
public sealed class AceDebrisChunk : Component
{
	[Property, Title( "Lifetime (s)" )]
	public float LifetimeSeconds { get; set; } = 30f;

	/// <summary>Seconds of shrink-out before the wreck disappears (0 = pop).</summary>
	[Property, Title( "Phase out (s)" )]
	public float PhaseOutSeconds { get; set; } = 2.5f;

	/// <summary>Hide the renderers at the end instead of destroying the (synced) prop.</summary>
	[Property, Title( "Hide at end" )]
	public bool HideAtEnd { get; set; } = true;

	float _age;
	Vector3 _startScale;
	bool _captured;
	bool _physicsFrozen;

	protected override void OnUpdate()
	{
		if ( !_captured )
		{
			_startScale = GameObject.WorldScale;
			_captured = true;
		}
		_age += Time.Delta;
		float remaining = LifetimeSeconds - _age;
		if ( remaining > 0f && PhaseOutSeconds > 0.01f && remaining < PhaseOutSeconds )
		{
			// Phase out: stop being solid and stop simulating BEFORE shrinking. Scaling
			// a live physics body rebuilds its shapes every frame (mass and velocity go
			// wild) and a scaled-down solid can still hold other props up, so freeze the
			// wreck first and let the shrink be purely visual.
			FreezeWreckPhysics();
			float frac = Math.Clamp( remaining / PhaseOutSeconds, 0.01f, 1f );
			GameObject.WorldScale = _startScale * frac;
			return;
		}
		if ( remaining > 0f ) return;
		if ( HideAtEnd )
		{
			// Restore scale only after physics is gone, otherwise the collider pops back
			// to full size and anything resting on the wreck gets lifted.
			FreezeWreckPhysics();
			GameObject.WorldScale = _startScale;
			foreach ( ModelRenderer renderer in GameObject.GetComponentsInChildren<ModelRenderer>( true ) )
			{
				if ( renderer != null ) renderer.Enabled = false;
			}
			Enabled = false;
			return;
		}
		GameObject.Destroy();
	}

	/// <summary>
	/// Takes the wreck out of the physics world for the rest of its life: colliders off
	/// (no invisible solid leftover, nothing resting on a ghost) and the body frozen so
	/// the phase-out scale cannot rebuild shapes or fling it.
	/// </summary>
	void FreezeWreckPhysics()
	{
		if ( _physicsFrozen ) return;
		_physicsFrozen = true;

		// Freeze the body first (it still has shapes), then take the colliders away.
		Rigidbody body = AceDebris.FindBody( GameObject );
		if ( body != null )
		{
			body.MotionEnabled = false;
			body.Gravity = false;
		}

		foreach ( Collider collider in GameObject.GetComponentsInChildren<Collider>( true ) )
		{
			if ( collider != null ) collider.Enabled = false;
		}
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
	/// Turns a killed armor part into a dark slag wreck (same model, ACE debris
	/// lifetime, physics woken so it falls) and returns 1 when a wreck was made, 0
	/// otherwise. ERA (explosive-material) parts never leave a wreck (ACE rule).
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

		// Keep the wreck physically alive (gravity, resting on the world) instead of
		// freezing mid-air: the kill path disabled the colliders, so re-enable them.
		foreach ( Collider collider in armor.GameObject.GetComponentsInChildren<Collider>( true ) )
		{
			if ( collider != null ) collider.Enabled = true;
		}
		Rigidbody body = FindBody( armor.GameObject );
		if ( body != null )
		{
			body.MotionEnabled = true;
			body.Gravity = true;
			try
			{
				// The component flags alone can leave the actual body keyframed (mass 0,
				// shapes present, asleep), which makes the wreck hang in mid-air. These
				// direct setters were verified to execute in a Breen script module in the
				// dev editor; the try/catch is a guard for future engine API changes.
				if ( body.PhysicsBody.IsValid() )
				{
					body.PhysicsBody.MotionEnabled = true;
					body.PhysicsBody.GravityEnabled = true;
					body.PhysicsBody.Sleeping = false;
					body.Sleeping = false;
				}
			}
			catch ( Exception ex )
			{
				AceLog.Warning( $"AceDebris: could not wake wreck body for '{armor.GameObject.Name}': {ex.Message}" );
			}
		}

		AceDebrisChunk slag = armor.GameObject.AddComponent<AceDebrisChunk>();
		if ( slag != null )
		{
			slag.LifetimeSeconds = LifetimeSeconds;
			slag.HideAtEnd = true;
			slag.PhaseOutSeconds = 2.5f;
		}

		AceLog.Info( $"AceDebris: slag wreck for killed '{armor.GameObject.Name}' (radius={boundingRadius:0.#}in, renderers={renderers.Count}, physics kept, phases out)." );
		return 1;
	}

	/// <summary>
	/// The physics body that owns a wreck: the prop root normally, but a component or
	/// child hierarchy can put the Rigidbody above or below the armor object.
	/// </summary>
	public static Rigidbody FindBody( GameObject go )
	{
		if ( go == null || !go.IsValid() ) return null;
		Rigidbody body = go.GetComponent<Rigidbody>();
		if ( body != null ) return body;
		body = go.GetComponentInParent<Rigidbody>( true );
		if ( body != null ) return body;
		return go.GetComponentInChildren<Rigidbody>( true );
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
