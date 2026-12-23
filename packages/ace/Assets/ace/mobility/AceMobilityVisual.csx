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

	/// <summary>One-line build summary for logs/probes.</summary>
	public static string Describe( string kind, AceVisualBuild build )
	{
		if ( build == null ) return kind + ": no build";
		return kind + ": " + ( build.Loaded ? "loaded" : "FALLBACK" ) + " '" + build.AssetPath + "'"
			+ " bounds=(" + build.ColliderCenter + ")x(" + build.ColliderSize + ")"
			+ ( string.IsNullOrEmpty( build.Error ) ? "" : " error='" + build.Error + "'" );
	}
}
