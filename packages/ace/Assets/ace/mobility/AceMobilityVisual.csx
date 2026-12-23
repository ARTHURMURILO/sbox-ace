using System;
using System.Collections.Generic;

/// <summary>
/// Model + collider builder for ACE mobility parts (engine, gearbox, fuel tank).
/// Kept separate from AceVisuals' gun/rack builders so mobility never touches the
/// weapon visual path. Uses the same converted-asset naming as weapons
/// (`models/engines/*.mdl` -> `models/engines/*.vmdl`) and the public
/// <see cref="AceVisuals.TryLoadModel"/> loader/fallbacks.
///
/// The converted engine/gearbox/fueltank models keep their Source attachments
/// (`driveshaft` on engines; `input`, `driveshaftL`, `driveshaftR` on gearboxes);
/// <see cref="TryGetAttachmentWorld"/> reads them in model space, matching the
/// flat/no-skeleton route the asset pipeline used for these 80+ models.
/// </summary>
public static class AceMobilityVisual
{
	/// <summary>Builds a flat ModelRenderer + BoxCollider from an ACE Source model path, with cube fallback.</summary>
	public static AceVisualBuild Build( GameObject root, string aceModelSource, Vector3 fallbackSize )
	{
		var build = new AceVisualBuild();
		build.RequestedModel = aceModelSource ?? "";
		if ( root == null || !root.IsValid() ) return build;

		// Asset pipeline kept the original case for two engine models; map the Source
		// paths whose converted VMDL file name differs only by case.
		string source = aceModelSource ?? "";
		if ( string.Equals( source, "models/engines/b6huge.mdl", StringComparison.OrdinalIgnoreCase ) )
			source = "models/engines/B6Huge.mdl";
		Model model = AceVisuals.TryLoadModel( source, out string assetPath, out string error );
		build.AssetPath = assetPath;

		if ( model != null )
		{
			build.Loaded = true;
			build.Skinned = false;
			try { build.Bones = model.BoneCount; } catch { build.Bones = 0; }
			ModelRenderer renderer = root.AddComponent<ModelRenderer>();
			if ( renderer != null ) renderer.Model = model;
			try
			{
				build.Animations = model.AnimationCount;
				build.AnimationNames = "";
			}
			catch { }

			Vector3 size = fallbackSize;
			Vector3 center = Vector3.Zero;
			try
			{
				BBox bounds = model.Bounds;
				if ( bounds.Size.x > 0.01f && bounds.Size.y > 0.01f && bounds.Size.z > 0.01f )
				{
					size = bounds.Size;
					center = bounds.Center;
				}
			}
			catch { }
			build.ColliderCenter = center;
			build.ColliderSize = size;
			BoxCollider collider = root.AddComponent<BoxCollider>();
			if ( collider != null )
			{
				collider.Center = center;
				collider.Scale = size;
			}
			return build;
		}

		// Missing model: scaled cube placeholder so the part is still usable.
		build.FallbackCube = true;
		build.Error = error;
		Vector3 cubeSize = Model.Cube.Bounds.Size;
		if ( cubeSize.x <= 0.0001f || cubeSize.y <= 0.0001f || cubeSize.z <= 0.0001f ) cubeSize = new Vector3( 1f, 1f, 1f );
		Vector3 place = fallbackSize;
		if ( place.x <= 0.01f || place.y <= 0.01f || place.z <= 0.01f ) place = new Vector3( 40f, 30f, 30f );
		root.WorldScale = new Vector3( place.x / cubeSize.x, place.y / cubeSize.y, place.z / cubeSize.z );
		ModelRenderer fallbackRenderer = root.AddComponent<ModelRenderer>();
		if ( fallbackRenderer != null ) fallbackRenderer.Model = Model.Cube;
		BoxCollider fallbackCollider = root.AddComponent<BoxCollider>();
		if ( fallbackCollider != null )
		{
			fallbackCollider.Center = Vector3.Zero;
			fallbackCollider.Scale = cubeSize;
		}
		build.ColliderCenter = Vector3.Zero;
		build.ColliderSize = cubeSize;
		return build;
	}

	/// <summary>
	/// Resolves a named attachment to world space. Skinned models use the bone-driven
	/// world transform; flat models (engines/gearboxes/fueltanks) use the model-space
	/// attachment transformed by the renderer's WorldTransform.
	/// </summary>
	public static bool TryGetAttachmentWorld( GameObject go, string attachmentName, out Vector3 world )
	{
		world = Vector3.Zero;
		if ( go == null || !go.IsValid() || string.IsNullOrEmpty( attachmentName ) ) return false;

		SkinnedModelRenderer skinned = go.GetComponent<SkinnedModelRenderer>();
		if ( skinned == null ) skinned = go.GetComponentInChildren<SkinnedModelRenderer>( true );
		if ( skinned != null )
		{
			try
			{
				var attachment = skinned.GetAttachment( attachmentName, true );
				if ( attachment.HasValue )
				{
					world = attachment.Value.Position;
					return true;
				}
			}
			catch { }
			return false;
		}

		ModelRenderer renderer = go.GetComponent<ModelRenderer>();
		if ( renderer == null ) renderer = go.GetComponentInChildren<ModelRenderer>( true );
		if ( renderer == null ) return false;
		Model model = renderer.Model;
		if ( model == null || !model.IsValid() || model.IsError ) return false;
		try
		{
			var attachment = model.GetAttachment( attachmentName );
			if ( attachment == null ) return false;
			world = renderer.GameObject.WorldTransform.PointToWorld( attachment.Value.Position );
			return true;
		}
		catch
		{
			return false;
		}
	}

	// ------------------------------------------------------------------ link anchors
	// Rope endpoints / link distances. Upstream uses the model's driveshaft/input
	// attachments; the converted engine/gearbox VMDLs keep their Source attachments
	// as raw bone-local coordinates (some float outside the mesh). These geometry
	// based anchors keep the rope attached to the visible prop while the angle rules
	// themselves use root positions (see AceEngineComponent/AceGearboxComponent).

	static bool ColliderWorld( GameObject go, out Vector3 center, out Vector3 size, out Vector3 scale )
	{
		center = go != null && go.IsValid() ? go.WorldPosition : Vector3.Zero;
		size = new Vector3( 20f, 20f, 20f );
		scale = Vector3.One;
		if ( go == null || !go.IsValid() ) return false;
		BoxCollider collider = go.GetComponent<BoxCollider>();
		if ( collider == null || !collider.IsValid() ) return false;
		Vector3 s = go.WorldScale;
		if ( s.x <= 0.0001f || s.y <= 0.0001f || s.z <= 0.0001f ) s = Vector3.One;
		scale = s;
		size = new Vector3( MathF.Abs( collider.Scale.x ), MathF.Abs( collider.Scale.y ), MathF.Abs( collider.Scale.z ) );
		Vector3 localCenter = new Vector3( collider.Center.x * s.x, collider.Center.y * s.y, collider.Center.z * s.z );
		center = go.WorldPosition + go.WorldRotation * localCenter;
		return true;
	}

	/// <summary>Engine output anchor: the engine's prop origin (rear driveshaft on most ACE engine models).</summary>
	public static Vector3 EngineOutputWorld( GameObject engineGo )
	{
		if ( engineGo == null || !engineGo.IsValid() ) return Vector3.Zero;
		return engineGo.WorldPosition;
	}

	/// <summary>Gearbox input anchor: top-centre of the gearbox prop (where the engine's rope meets it).</summary>
	public static Vector3 GearboxInputWorld( GameObject gearboxGo )
	{
		Vector3 center, size, scale;
		if ( !ColliderWorld( gearboxGo, out center, out size, out scale ) ) return gearboxGo != null && gearboxGo.IsValid() ? gearboxGo.WorldPosition : Vector3.Zero;
		float height = size.z * scale.z;
		return center + Vector3.Up * ( height * 0.35f );
	}

	/// <summary>Gearbox output anchor on the target's side: left (+Y) or right (-Y) face of the gearbox.</summary>
	public static Vector3 GearboxOutputWorld( GameObject gearboxGo, Vector3 targetWorld )
	{
		Vector3 center, size, scale;
		if ( !ColliderWorld( gearboxGo, out center, out size, out scale ) ) return gearboxGo != null && gearboxGo.IsValid() ? gearboxGo.WorldPosition : Vector3.Zero;
		if ( gearboxGo == null || !gearboxGo.IsValid() ) return center;
		Vector3 local = gearboxGo.WorldTransform.PointToLocal( targetWorld );
		float sideSign = local.y < 0f ? -1f : 1f;
		Vector3 sideDir = gearboxGo.WorldRotation * new Vector3( 0f, sideSign, 0f );
		float halfWidth = size.y * scale.y * 0.5f;
		float height = size.z * scale.z;
		return center + sideDir * halfWidth + Vector3.Up * ( height * 0.1f );
	}

	/// <summary>Fuel tank anchor: upper-centre of the tank prop.</summary>
	public static Vector3 TankAnchorWorld( GameObject tankGo )
	{
		Vector3 center, size, scale;
		if ( !ColliderWorld( tankGo, out center, out size, out scale ) ) return tankGo != null && tankGo.IsValid() ? tankGo.WorldPosition : Vector3.Zero;
		float height = size.z * scale.z;
		return center + Vector3.Up * ( height * 0.35f );
	}

	/// <summary>Target anchor for a gearbox link: nested gearbox input, tank top, or a wheel prop's centre.</summary>
	public static Vector3 TargetAnchorWorld( GameObject target )
	{
		if ( target == null || !target.IsValid() ) return Vector3.Zero;
		if ( target.GetComponent<AceGearboxComponent>() != null ) return GearboxInputWorld( target );
		if ( target.GetComponent<AceFuelTankComponent>() != null ) return TankAnchorWorld( target );
		Vector3 center, size, scale;
		if ( ColliderWorld( target, out center, out size, out scale ) ) return center;
		return target.WorldPosition + Vector3.Up * 10f;
	}

	/// <summary>One-line build summary for logs/probes.</summary>
	public static string Describe( string kind, AceVisualBuild build )
	{
		if ( build == null ) return kind + ": no build";
		return kind + ": " + ( build.Loaded ? "loaded" : "FALLBACK" ) + " '" + build.AssetPath + "'"
			+ " bounds=(" + build.ColliderCenter + ")x(" + build.ColliderSize + ")"
			+ ( string.IsNullOrEmpty( build.Error ) ? "" : " error='" + build.Error + "'" );
	}
}
