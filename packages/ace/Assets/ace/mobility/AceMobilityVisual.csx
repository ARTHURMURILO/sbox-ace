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
/// <see cref="AttachmentModelPos"/>/<see cref="TryGetAttachmentWorld"/> apply the
/// conversion's attachment axis map so rope endpoints and link rules sit on the
/// real visible nubs (no made-up collider/top-centre anchors).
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
	/// Converts a converted-model attachment position to model space.
	/// The flat ACE engine/gearbox VMDLs store their Source attachments as
	/// parent-bone-relative coordinates authored in a Y-up frame; the conversion
	/// kept those raw numbers while the rendered FBX mesh is Z-up. Every sampled
	/// model's visible nub lands on the same map: (x, y, z) -> (x, -z, y). This is
	/// the axis fix used for all link anchors/rope endpoints (verified by rendering
	/// transaxial_s input/output nubs and t5small end nubs under marker cubes:
	/// transaxial input at -Y, outputs at +X/-X; t5 input at the -Y end, outputs at
	/// the +Y end; inline linear gearboxes output at +X/-X and input on top).
	/// </summary>
	public static Vector3 AttachmentModelPos( GameObject go, string attachmentName, out bool found )
	{
		found = false;
		if ( go == null || !go.IsValid() || string.IsNullOrEmpty( attachmentName ) ) return Vector3.Zero;
		ModelRenderer renderer = go.GetComponent<ModelRenderer>();
		if ( renderer == null ) renderer = go.GetComponentInChildren<ModelRenderer>( true );
		if ( renderer == null ) return Vector3.Zero;
		Model model = renderer.Model;
		if ( model == null || !model.IsValid() || model.IsError ) return Vector3.Zero;
		try
		{
			var attachment = model.GetAttachment( attachmentName );
			if ( attachment == null ) return Vector3.Zero;
			Vector3 raw = attachment.Value.Position;
			found = true;
			// Engine `driveshaft` attachments do not all share the gearbox axis map.
			// Verified against the rendered models (marker-cube overlays):
			// - inline/V families authored as raw (0, a, -b) (inline2/3/4/5/6, V4, V8, V12):
			//   the gearbox map (x,-z,y) threw the nub a=+b units out to the side in mid-air;
			//   the visible flywheel sits on the -X axis at (raw.z, 0, raw.y) = (-b, 0, a).
			// - turbine_* authored as raw (a, 0, 0): the visible side nub is on the -X face,
			//   so flip x. (V10 raw (-33, a, 0) is a different pattern and keeps the default map.)
			// Everything else (gearbox input/outputs, radial (0,0,-a), gasturbine (0,0,-a),
			// V10, origin attachments) keeps the (x,-z,y) map, which lands on the visible nub.
			if ( attachmentName == "driveshaft" )
			{
				if ( MathF.Abs( raw.x ) < 0.01f && raw.y > 0.5f && raw.z < -0.5f )
					return new Vector3( raw.z, 0f, raw.y );
				if ( MathF.Abs( raw.y ) < 0.01f && MathF.Abs( raw.z ) < 0.01f && MathF.Abs( raw.x ) > 0.5f )
					return new Vector3( -raw.x, 0f, 0f );
			}
			return new Vector3( raw.x, -raw.z, raw.y );
		}
		catch
		{
			return Vector3.Zero;
		}
	}

	/// <summary>
	/// Resolves a named attachment to world space. Skinned models use the live
	/// script-bound attachment (bone-driven, includes animation); flat ACE mobility
	/// models use <see cref="AttachmentModelPos"/> transformed by the renderer's
	/// object world transform.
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

		bool found;
		Vector3 modelPos = AttachmentModelPos( go, attachmentName, out found );
		if ( !found ) return false;
		ModelRenderer renderer = go.GetComponent<ModelRenderer>();
		if ( renderer == null ) renderer = go.GetComponentInChildren<ModelRenderer>( true );
		if ( renderer == null ) return false;
		world = renderer.GameObject.WorldTransform.PointToWorld( modelPos );
		return true;
	}

	// ------------------------------------------------------------------ link anchors
	// Rope endpoints and link-angle checks use the model's real Source attachment
	// points (engine driveshaft; gearbox input + driveshaftL/R), matching upstream
	// ACE's ACE_CreateLinkRope / Checkdriveshaft. The previous collider/top-centre
	// "anchors" were made-up positions and put the rope cubes in empty air away from
	// the visible nubs. Geometry is only a fallback for missing/placeholder models.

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

	/// <summary>Model-space bounds centre mapped to world (used as the gearbox hub for output direction).</summary>
	public static Vector3 ModelCenterWorld( GameObject go )
	{
		if ( go == null || !go.IsValid() ) return Vector3.Zero;
		ModelRenderer renderer = go.GetComponent<ModelRenderer>();
		if ( renderer == null ) renderer = go.GetComponentInChildren<ModelRenderer>( true );
		if ( renderer != null && renderer.Model != null && renderer.Model.IsValid() && !renderer.Model.IsError )
		{
			try
			{
				Vector3 c = renderer.Model.Bounds.Center;
				return renderer.GameObject.WorldTransform.PointToWorld( c );
			}
			catch { }
		}
		Vector3 center, size, scale;
		if ( ColliderWorld( go, out center, out size, out scale ) ) return center;
		return go.WorldPosition;
	}

	/// <summary>Model-space bounds centre (local to the prop root's renderer transform).</summary>
	public static Vector3 ModelCenterLocal( GameObject go )
	{
		if ( go == null || !go.IsValid() ) return Vector3.Zero;
		ModelRenderer renderer = go.GetComponent<ModelRenderer>();
		if ( renderer == null ) renderer = go.GetComponentInChildren<ModelRenderer>( true );
		if ( renderer != null && renderer.Model != null && renderer.Model.IsValid() && !renderer.Model.IsError )
		{
			try { return renderer.Model.Bounds.Center; }
			catch { }
		}
		return Vector3.Zero;
	}

	/// <summary>Engine output anchor: the engine model's <c>driveshaft</c> attachment (or root origin fallback).</summary>
	public static Vector3 EngineOutputWorld( GameObject engineGo )
	{
		if ( engineGo == null || !engineGo.IsValid() ) return Vector3.Zero;
		Vector3 world;
		if ( TryGetAttachmentWorld( engineGo, "driveshaft", out world ) ) return world;
		return engineGo.WorldPosition;
	}

	/// <summary>Gearbox input anchor: the gearbox model's <c>input</c> attachment (old top-centre fallback only if the model has no input).</summary>
	public static Vector3 GearboxInputWorld( GameObject gearboxGo )
	{
		if ( gearboxGo == null || !gearboxGo.IsValid() ) return Vector3.Zero;
		Vector3 world;
		if ( TryGetAttachmentWorld( gearboxGo, "input", out world ) ) return world;
		Vector3 center, size, scale;
		if ( !ColliderWorld( gearboxGo, out center, out size, out scale ) ) return gearboxGo.WorldPosition;
		float height = size.z * scale.z;
		return center + Vector3.Up * ( height * 0.35f );
	}

	/// <summary>
	/// World positions of a gearbox's two output attachments (<c>driveshaftR</c> and
	/// <c>driveshaftL</c>; on inline/linear models these are the front and back nubs,
	/// on t5/flywheel models the side nubs) plus the hub centre used to derive the
	/// outward direction for each output. Falls back to the old side-of-collider
	/// estimate only when the model exposes no driveshaft attachments.
	/// </summary>
	public static void GearboxOutputWorlds( GameObject gearboxGo, out Vector3 outR, out Vector3 outL, out Vector3 center )
	{
		outR = Vector3.Zero;
		outL = Vector3.Zero;
		center = gearboxGo != null && gearboxGo.IsValid() ? gearboxGo.WorldPosition : Vector3.Zero;
		if ( gearboxGo == null || !gearboxGo.IsValid() ) return;
		center = ModelCenterWorld( gearboxGo );
		bool hasR = TryGetAttachmentWorld( gearboxGo, "driveshaftR", out outR );
		bool hasL = TryGetAttachmentWorld( gearboxGo, "driveshaftL", out outL );
		if ( hasR && hasL ) return;
		if ( hasR ) { outL = outR; return; }
		if ( hasL ) { outR = outL; return; }
		Vector3 colCenter, size, scale;
		if ( ColliderWorld( gearboxGo, out colCenter, out size, out scale ) )
		{
			float halfWidth = size.y * scale.y * 0.5f;
			outR = colCenter + gearboxGo.WorldRotation * new Vector3( 0f, -halfWidth, 0f ) + Vector3.Up * ( size.z * scale.z * 0.1f );
			outL = colCenter + gearboxGo.WorldRotation * new Vector3( 0f, halfWidth, 0f ) + Vector3.Up * ( size.z * scale.z * 0.1f );
			return;
		}
		outR = center;
		outL = center;
	}

	/// <summary>
	/// Outward output direction for a gearbox output nub: from the hub centre to the
	/// output attachment, projected to the gearbox's horizontal plane (local XY).
	/// ACE's inline outputs point along the model's long axis (front/back); t5 and
	/// flywheel clutches point along the side axis; the vertical hub-to-nub drop is
	/// not part of the upstream angle rule.
	/// </summary>
	public static Vector3 GearboxOutputDirection( GameObject gearboxGo, Vector3 outputWorld, Vector3 centerWorld )
	{
		if ( gearboxGo == null || !gearboxGo.IsValid() ) return Vector3.Zero;
		Vector3 localOut = gearboxGo.WorldTransform.PointToLocal( outputWorld );
		Vector3 localCenter = gearboxGo.WorldTransform.PointToLocal( centerWorld );
		Vector3 d = localOut - localCenter;
		d.z = 0f;
		if ( d.LengthSquared < 1e-6f ) return Vector3.Zero;
		return ( gearboxGo.WorldRotation * d ).Normal;
	}

	/// <summary>
	/// Returns the semantically chosen gearbox output (R/L) for a target plus its
	/// outward horizontal direction and world position. Used by both the angle rule
	/// and the rope renderer so the check and the cable agree on the same nub.
	/// </summary>
	public static bool TryGetGearboxOutputForTarget( GameObject gearboxGo, GameObject target, out Vector3 outputWorld, out Vector3 outwardDir, out int side )
	{
		outputWorld = Vector3.Zero;
		outwardDir = Vector3.Zero;
		side = 0;
		Vector3 outR, outL, center;
		GearboxOutputWorlds( gearboxGo, out outR, out outL, out center );
		if ( gearboxGo == null || !gearboxGo.IsValid() ) return false;
		Vector3 dirR = GearboxOutputDirection( gearboxGo, outR, center );
		Vector3 dirL = GearboxOutputDirection( gearboxGo, outL, center );
		if ( target == null || !target.IsValid() )
		{
			outputWorld = outR;
			outwardDir = dirR;
			return dirR.LengthSquared > 0.01f;
		}
		Vector3 targetAnchor = TargetAnchorWorld( target );
		Vector3 toTarget = targetAnchor - center;
		toTarget = toTarget - Vector3.Up * toTarget.Dot( Vector3.Up );
		double dotR = toTarget.LengthSquared > 1e-6f && dirR.LengthSquared > 1e-6f ? toTarget.Normal.Dot( dirR ) : -2.0;
		double dotL = toTarget.LengthSquared > 1e-6f && dirL.LengthSquared > 1e-6f ? toTarget.Normal.Dot( dirL ) : -2.0;
		bool useR = dotR >= dotL;
		outputWorld = useR ? outR : outL;
		outwardDir = useR ? dirR : dirL;
		side = useR ? 0 : 1;
		return outwardDir.LengthSquared > 0.01f;
	}

	/// <summary>
	/// Picks the gearbox output whose outward direction best matches the target and
	/// returns that output's world position (rope endpoint). <paramref name="target"/>
	/// is a wheel prop (origin anchor) or nested gearbox (its input attachment).
	/// </summary>
	public static Vector3 GearboxOutputWorld( GameObject gearboxGo, GameObject target )
	{
		Vector3 outputWorld, outwardDir;
		int side;
		if ( TryGetGearboxOutputForTarget( gearboxGo, target, out outputWorld, out outwardDir, out side ) ) return outputWorld;
		if ( gearboxGo == null || !gearboxGo.IsValid() ) return Vector3.Zero;
		Vector3 outR, outL, center;
		GearboxOutputWorlds( gearboxGo, out outR, out outL, out center );
		return outR;
	}

	/// <summary>Target anchor for a gearbox link: nested gearbox input attachment, otherwise the prop origin (upstream InPos = vector_origin).</summary>
	public static Vector3 TargetAnchorWorld( GameObject target )
	{
		if ( target == null || !target.IsValid() ) return Vector3.Zero;
		if ( target.GetComponent<AceGearboxComponent>() != null ) return GearboxInputWorld( target );
		return target.WorldPosition;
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
