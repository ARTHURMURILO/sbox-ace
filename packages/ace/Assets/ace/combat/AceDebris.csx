// Kill debris spawner (Damage-owned, task-52). ACE GMod replaces a killed prop
// with ONE same-model debris entity (ace_debris, 30s lifetime, parent velocity +
// impulse, mass x3); this slice decomposes the plate into N physical chunks
// instead (Lead task spec; divergence documented in docs/reports/combat.md).
// Chunk models use the Clipper/ToolsB Builder pattern: chained Model.Builder
// instance, explicit Vertex.Layout, opaque white vertices. Host-only spawn.
using System;
using System.Collections.Generic;

/// <summary>One physical debris chunk with lifetime fade/cleanup.</summary>
public sealed class AceDebrisChunk : Component
{
	[Property, Title( "Lifetime (s)" )]
	public float LifetimeSeconds { get; set; } = 30f;

	float _age;
	Vector3 _startScale;
	bool _captured;

	protected override void OnUpdate()
	{
		if ( !_captured )
		{
			_startScale = GameObject.WorldScale;
			_captured = true;
		}
		_age += Time.Delta;
		float remaining = LifetimeSeconds - _age;
		if ( remaining <= 0f )
		{
			GameObject.Destroy();
			return;
		}
		if ( remaining < 2f )
		{
			float frac = Math.Max( remaining / 2f, 0.01f );
			GameObject.WorldScale = _startScale * frac;
		}
	}
}

public static class AceDebris
{
	/// <summary>Perf cap: debris chunks per kill (ACE spawns 1 whole-prop debris; slice chunks are capped).</summary>
	public const int MaxChunksPerKill = 12;

	/// <summary>ACE.DebrisScale: props at/below this bounding radius spawn no debris (inches).</summary>
	public const double MinBoundingRadiusInches = 10.0;

	/// <summary>ACE ace_debris_lifetime default (seconds).</summary>
	public const float LifetimeSeconds = 30f;

	/// <summary>
	/// Spawns physical chunks for a killed armor part. Returns chunk count.
	/// ERA (explosive-material) parts never debris (ACE rule).
	/// </summary>
	public static int SpawnChunksForArmor( AceArmor armor, Vector3 hitDirection, AceDamageRandom rng )
	{
		if ( armor == null || !armor.GameObject.IsValid() ) return 0;
		if ( !Networking.IsHost ) return 0;

		AceArmorMaterial material = AceArmorMaterialDatabase.Get( armor.MaterialId );
		if ( material != null && material.IsExplosive ) return 0;

		if ( rng == null ) rng = new AceDamageRandom();

		Vector3 size = GetWorldSize( armor.GameObject );
		double boundingRadius = 0.5 * Math.Max( size.x, Math.Max( size.y, size.z ) );
		if ( boundingRadius <= MinBoundingRadiusInches ) return 0;

		int count = (int)AceDamageRoundTypes.Clamp( Math.Round( armor.DerivedAreaCm2 / 500.0 ), 2.0, MaxChunksPerKill );

		Model chunkModel = BuildChunkModel();
		if ( chunkModel == null || !chunkModel.IsValid() ) return 0;

		Vector3 parentVelocity = Vector3.Zero;
		Rigidbody parentBody = armor.GameObject.GetComponent<Rigidbody>();
		if ( parentBody != null && parentBody.PhysicsBody.IsValid() )
			parentVelocity = parentBody.PhysicsBody.Velocity;

		Vector3 burstDir = hitDirection;
		if ( burstDir.LengthSquared < 0.001f )
			burstDir = parentVelocity.LengthSquared > 0.001f ? parentVelocity.Normal : new Vector3( 1f, 0f, 0f );

		int spawned = 0;
		for ( int i = 0; i < count; i++ )
		{
			float chunkInches = Math.Max( 4f, (float)(boundingRadius * (0.25 + rng.NextUnit() * 0.3)) );
			Vector3 offset = new Vector3(
				(float)((rng.NextUnit() * 2.0 - 1.0) * size.x * 0.35f),
				(float)((rng.NextUnit() * 2.0 - 1.0) * size.y * 0.35f),
				(float)((rng.NextUnit() * 2.0 - 1.0) * size.z * 0.35f) );

			GameObject go = armor.Scene.CreateObject( true );
			if ( go == null ) continue;
			go.Name = "ACE_Debris_" + armor.GameObject.Name;
			go.WorldPosition = armor.GameObject.WorldPosition + offset;
			go.WorldRotation = armor.GameObject.WorldRotation;
			go.WorldScale = new Vector3( chunkInches / 10f, chunkInches / 10f, chunkInches / 10f );

			var renderer = go.AddComponent<ModelRenderer>();
			if ( renderer != null ) renderer.Model = chunkModel;

			var collider = go.AddComponent<BoxCollider>();
			collider.Scale = new Vector3( 10f, 10f, 10f );
			collider.Center = Vector3.Zero;

			var body = go.AddComponent<Rigidbody>();
			body.MassOverride = Math.Max( chunkInches * chunkInches * chunkInches * 0.001f, 0.05f );
			body.LinearDamping = 0.3f;

			AceDebrisChunk chunk = go.AddComponent<AceDebrisChunk>();
			if ( chunk != null ) chunk.LifetimeSeconds = LifetimeSeconds;

			if ( body.PhysicsBody.IsValid() )
			{
				Vector3 spread = new Vector3(
					(float)(rng.NextUnit() * 2.0 - 1.0),
					(float)(rng.NextUnit() * 2.0 - 1.0),
					(float)(rng.NextUnit() * 2.0 - 1.0) );
				Vector3 velocity = parentVelocity + burstDir * (150f + (float)(rng.NextUnit() * 250.0)) + spread * 80f;
				body.PhysicsBody.Velocity = velocity;
				body.PhysicsBody.AngularVelocity = new Vector3(
					(float)((rng.NextUnit() * 2.0 - 1.0) * 360f),
					(float)((rng.NextUnit() * 2.0 - 1.0) * 360f),
					(float)((rng.NextUnit() * 2.0 - 1.0) * 360f) );
			}

			spawned++;
		}

		AceLog.Info( $"AceDebris: spawned {spawned} chunks for killed '{armor.GameObject.Name}' (area={armor.DerivedAreaCm2:0.#}cm2 radius={boundingRadius:0.#}in)." );
		return spawned;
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

	static Model BuildChunkModel()
	{
		try
		{
			Material material = Material.Load( "materials/default.vmat" );
			if ( material == null ) return null;

			float h = 5f;
			Vector3[] corners =
			{
				new Vector3( -h, -h, -h ), new Vector3( h, -h, -h ), new Vector3( h, h, -h ), new Vector3( -h, h, -h ),
				new Vector3( -h, -h, h ), new Vector3( h, -h, h ), new Vector3( h, h, h ), new Vector3( -h, h, h ),
			};
			int[][] faces =
			{
				new int[] { 0, 1, 2, 3 }, new int[] { 5, 4, 7, 6 },
				new int[] { 4, 0, 3, 7 }, new int[] { 1, 5, 6, 2 },
				new int[] { 3, 2, 6, 7 }, new int[] { 4, 5, 1, 0 },
			};
			Vector3[] normals =
			{
				new Vector3( 0f, 0f, -1f ), new Vector3( 0f, 0f, 1f ),
				new Vector3( -1f, 0f, 0f ), new Vector3( 1f, 0f, 0f ),
				new Vector3( 0f, 1f, 0f ), new Vector3( 0f, -1f, 0f ),
			};

			List<Vertex> vertices = new List<Vertex>();
			List<int> indices = new List<int>();
			for ( int f = 0; f < faces.Length; f++ )
			{
				int[] quad = faces[f];
				int baseIndex = vertices.Count;
				for ( int v = 0; v < 4; v++ )
				{
					Vertex vertex = new Vertex();
					vertex.Position = corners[quad[v]];
					vertex.Normal = normals[f];
					vertex.Color = Color32.White;
					vertices.Add( vertex );
				}
				indices.Add( baseIndex );
				indices.Add( baseIndex + 1 );
				indices.Add( baseIndex + 2 );
				indices.Add( baseIndex );
				indices.Add( baseIndex + 2 );
				indices.Add( baseIndex + 3 );
			}

			var mesh = new Mesh( material );
			mesh.CreateVertexBuffer( vertices.Count, Vertex.Layout, vertices );
			mesh.CreateIndexBuffer( indices.Count, indices );
			BBox bounds = new BBox( new Vector3( -h, -h, -h ), new Vector3( h, h, h ) );
			mesh.Bounds = bounds;

			ModelBuilder builder = Model.Builder;
			builder = builder.AddMesh( mesh );
			builder = builder.AddCollisionBox( new Vector3( h, h, h ), Vector3.Zero );
			Model model = builder
				.WithHullBounds( bounds )
				.WithViewBounds( bounds )
				.WithName( "ace_debris_chunk" )
				.Create();
			return model;
		}
		catch ( Exception e )
		{
			AceLog.Warning( $"AceDebris: chunk model build failed: {e.Message}" );
			return null;
		}
	}
}
