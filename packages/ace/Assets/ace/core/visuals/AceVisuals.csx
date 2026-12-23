// ACE model / prefab / surface-placement visuals.
//
// ACE model refs are Source `.mdl` paths; the asset pipeline converts them to
// `.vmdl` assets under packages/ace/Assets/models (or crate/missile assets).
// At runtime we load the `.vmdl`, pick a SkinnedModelRenderer for rigged models
// and a flat ModelRenderer otherwise, derive a BoxCollider from the model's
// bounds, and fall back to a scaled cube if the asset is missing.
//
// ACE's GMod particle effects (`.pcf`) have no S&box equivalent. Muzzle flashes are
// now built procedurally by AceMuzzleFx.csx (ACE class recipes: flash/smoke/sparks/
// ground dust/light, scaled by caliber); the engine `weapon_effects/*_muzzleflash`
// prefabs below remain only as a last-resort fallback. Explosions are built by
// AceExplosionFx.csx; the engine explosion prefab clone was the old presentation and
// carries RadiusDamage/SoundBoxComponent, which are disabled so ACE's own damage and
// sound stay authoritative.
using System;
using System.Collections.Generic;

/// <summary>Diagnostics for one visual construction (logging, probes).</summary>
public sealed class AceVisualBuild
{
	public string RequestedModel = "";
	public string AssetPath = "";
	public bool Loaded;
	public bool FallbackCube;
	public bool Skinned;
	public int Bones;
	public int Animations;
	public string AnimationNames = "";
	public bool LongBarrelApplied;
	public Vector3 ColliderCenter;
	public Vector3 ColliderSize;
	public string Error = "";
	/// <summary>Yaw applied to the rendered model so its nose points along entity +X (see ResolveModelYawDegrees).</summary>
	public float YawCorrection;
}

public static class AceVisuals
{
	const string FallbackGunCubeSize = "120,40,40";

	static readonly string[] MuzzlePrefabs =
	{
		"prefabs/weapon_effects/rifle_muzzleflash.prefab",
		"/prefabs/weapon_effects/rifle_muzzleflash.prefab",
	};

	static readonly string[] CannonMuzzlePrefabs =
	{
		"prefabs/weapon_effects/shotgun_muzzleflash.prefab",
		"/prefabs/weapon_effects/shotgun_muzzleflash.prefab",
		"prefabs/weapon_effects/rifle_muzzleflash.prefab",
		"/prefabs/weapon_effects/rifle_muzzleflash.prefab",
	};

	static readonly string[] ExplosionPrefabs =
	{
		"/prefabs/engine/explosion_med.prefab",
		"prefabs/engine/explosion_med.prefab",
	};

	/// <summary>Known upstream-model -> packaged-asset fixes (Linux asset paths are case-sensitive).</summary>
	static readonly Dictionary<string, string> AssetPathFixups = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase )
	{
		{ "models/missiles/5v55.vmdl", "models/missiles/5V55.vmdl" },
		{ "models/macc/9m38m1.vmdl", "models/macc/9M38M1.vmdl" },
		{ "models/missiles/lmur_rack1x.vmdl", "models/missiles/lmur_Rack1x.vmdl" },
		{ "models/missiles/lmur_rack2x.vmdl", "models/missiles/lmur_Rack2x.vmdl" },
		{ "models/missiles/kornetrack2.vmdl", "models/missiles/KornetRack2.vmdl" },
		{ "models/missiles/kornetrack4.vmdl", "models/missiles/KornetRack4.vmdl" },
		{ "models/launcher/rw61.vmdl", "models/launcher/rw61.vmdl" },
		{ "models/missiles/rw61m.vmdl", "models/missiles/rw61m.vmdl" },
		// Folded rack-round models (rackmdl) converted with upstream-case filenames.
		{ "models/macc/9m317me_folded.vmdl", "models/macc/9M317ME_folded.vmdl" },
		{ "models/macc/mgm-140_closed.vmdl", "models/macc/MGM-140_closed.vmdl" },
		{ "models/macc/tomahawk_folded.vmdl", "models/macc/Tomahawk_Folded.vmdl" },
		{ "models/macc/storm_shadow_closed.vmdl", "models/macc/Storm_Shadow_Closed.vmdl" },
		// Torpedo launchers: upstream data uses lower-case "torpedolaunchers" and
		// lower-case size prefixes; the packaged assets are mixed-case.
		{ "models/golem/torpedolaunchers/375x1xtorpedolauncher.vmdl", "models/golem/TorpedoLaunchers/375x1xTorpedoLauncher.vmdl" },
		{ "models/golem/torpedolaunchers/375x2xtorpedolauncher.vmdl", "models/golem/TorpedoLaunchers/375x2xTorpedoLauncher.vmdl" },
		{ "models/golem/torpedolaunchers/375x3xtorpedolauncher.vmdl", "models/golem/TorpedoLaunchers/375x3xTorpedoLauncher.vmdl" },
		{ "models/golem/torpedolaunchers/375x4xtorpedolauncher.vmdl", "models/golem/TorpedoLaunchers/375x4xTorpedoLauncher.vmdl" },
		{ "models/golem/torpedolaunchers/375x5xtorpedolauncher.vmdl", "models/golem/TorpedoLaunchers/375x5xTorpedoLauncher.vmdl" },
		{ "models/golem/torpedolaunchers/375x6xtorpedolauncher.vmdl", "models/golem/TorpedoLaunchers/375x6xTorpedoLauncher.vmdl" },
		{ "models/golem/torpedolaunchers/1x1xtorpedolauncher.vmdl", "models/golem/TorpedoLaunchers/1x1xTorpedoLauncher.vmdl" },
		{ "models/golem/torpedolaunchers/1x2xtorpedolauncher.vmdl", "models/golem/TorpedoLaunchers/1x2xTorpedoLauncher.vmdl" },
		{ "models/golem/torpedolaunchers/1x3xtorpedolauncher.vmdl", "models/golem/TorpedoLaunchers/1x3xTorpedoLauncher.vmdl" },
		{ "models/golem/torpedolaunchers/1x4xtorpedolauncher.vmdl", "models/golem/TorpedoLaunchers/1x4xTorpedoLauncher.vmdl" },
		{ "models/golem/torpedolaunchers/1x5xtorpedolauncher.vmdl", "models/golem/TorpedoLaunchers/1x5xTorpedoLauncher.vmdl" },
		{ "models/golem/torpedolaunchers/1x6xtorpedolauncher.vmdl", "models/golem/TorpedoLaunchers/1x6xTorpedoLauncher.vmdl" },
	};

	/// <summary>
	/// Stand-in models for upstream paths that do not exist in ACE (the 84mm AT4 points at
	/// GMod's base-game w_rocket_launcher.mdl). rw61 is the packaged rocket-launcher tube,
	/// so the one otherwise-missing gun renders as a launcher instead of a grey cube.
	/// </summary>
	static readonly Dictionary<string, string> ModelFallbacks = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase )
	{
		{ "models/weapons/w_rocket_launcher.mdl", "models/launcher/rw61.mdl" },
	};

	/// <summary>
	/// Per-model yaw corrections for models whose long axis ended up along model +Y
	/// instead of Source +X when they were converted (the old flat/static pipeline
	/// rotates raw Source space 90 degrees). Every Y-dominant missile/rack model is
	/// nose -Y in engine space (Source idle pose rotates raw -Y to the rendered +X
	/// nose; SPG-9 included: its narrow muzzle is the raw -Y end, the flared venturi
	/// is raw +Y even though the Source "muzzle" attachment sits at +Y 40) and needs
	/// +90 yaw to face entity forward. The two wide quad racks really are long across
	/// Y (missiles side by side), so they stay unrotated.
	/// </summary>
	static readonly Dictionary<string, float> ModelYawFixups = new Dictionary<string, float>( StringComparer.OrdinalIgnoreCase )
	{
		{ "models/missiles/rack_quad.vmdl", 0f },
		{ "models/missiles/9m31_rk4.vmdl", 0f },
	};

	/// <summary>
	/// Yaw (degrees, about +Z) that turns a loaded model's nose toward entity +X.
	/// The flat/static conversion route rotated many missile and rack models so
	/// their long axis lies on model Y (nose -Y); rendering them on an entity whose
	/// forward is +X made launchers and missiles point sideways and fly across
	/// their own barrel. X-dominant models (every gun model, most new-route
	/// missiles) are left alone.
	/// </summary>
	public static float ResolveModelYawDegrees( string assetPath, Model model )
	{
		if ( string.IsNullOrEmpty( assetPath ) || model == null || !model.IsValid() ) return 0f;
		float fix;
		if ( ModelYawFixups.TryGetValue( assetPath, out fix ) ) return fix;
		Vector3 size = Vector3.Zero;
		try { size = model.Bounds.Size; } catch { return 0f; }
		if ( size.x <= 0.01f || size.y <= 0.01f || size.z <= 0.01f ) return 0f;
		bool yDominant = size.y > size.x && size.y >= size.z;
		return yDominant ? 90f : 0f;
	}

	/// <summary>ACE Source model path (`models/...mdl`) -> s&box asset path (`models/...vmdl`).</summary>
	public static string ToAssetModelPath( string aceModelPath )
	{
		if ( string.IsNullOrWhiteSpace( aceModelPath ) ) return "";
		string path = aceModelPath.Trim().Replace( '\\', '/' );
		if ( path.StartsWith( "/" ) ) path = path.TrimStart( '/' );
		if ( path.EndsWith( ".mdl", StringComparison.OrdinalIgnoreCase ) )
			path = path.Substring( 0, path.Length - 4 ) + ".vmdl";
		else if ( !path.EndsWith( ".vmdl", StringComparison.OrdinalIgnoreCase ) )
			path += ".vmdl";
		string fixedPath;
		if ( AssetPathFixups.TryGetValue( path, out fixedPath ) ) path = fixedPath;
		return path;
	}

	/// <summary>Data-table gun id (e.g. `100mmC`) — true when HMG bodygroup 2 = 4 long barrel should be used.</summary>
	public static bool ShouldUseLongBarrel( string gunId )
	{
		AceGunData data = AceGunDatabase.Get( gunId );
		if ( data == null ) return false;
		AceGunClassData cls = data.GetClass();
		if ( cls == null || !cls.HasLongBarrel ) return false;
		return !( data.Id.EndsWith( "Short", StringComparison.OrdinalIgnoreCase ) );
	}

	/// <summary>The ACE gun model source path for a gun id (empty when unknown).</summary>
	public static string GunModelSource( string gunId )
	{
		AceGunData data = AceGunDatabase.Get( gunId );
		return data != null ? data.Model : "";
	}

	static Model TryLoad( string aceModelSource, out string assetPath, out string error )
	{
		assetPath = ToAssetModelPath( aceModelSource );
		error = "";
		if ( string.IsNullOrEmpty( assetPath ) )
		{
			error = "model path empty";
			return null;
		}
		Model model = TryLoadPath( assetPath, out error );
		if ( model != null ) return model;

		string fallback;
		if ( ModelFallbacks.TryGetValue( aceModelSource ?? "", out fallback ) )
		{
			string fallbackPath = ToAssetModelPath( fallback );
			string fallbackError = "";
			Model fallbackModel = TryLoadPath( fallbackPath, out fallbackError );
			if ( fallbackModel != null )
			{
				assetPath = fallbackPath;
				error = "";
				return fallbackModel;
			}
			error += "; fallback '" + fallbackPath + "' failed: " + fallbackError;
		}
		return null;
	}

	/// <summary>Loads an ACE model by source path (with the shared fallbacks) for one-off visuals such as in-flight shells. Null on failure.</summary>
	public static Model TryLoadModel( string aceModelSource, out string assetPath, out string error )
	{
		return TryLoad( aceModelSource, out assetPath, out error );
	}

	static Model TryLoadPath( string assetPath, out string error )
	{
		error = "";
		try
		{
			Model model = Model.Load( assetPath );
			if ( model == null || !model.IsValid() || model.IsError )
			{
				error = "model not mounted: " + assetPath;
				return null;
			}
			return model;
		}
		catch ( Exception ex )
		{
			error = "load failed: " + ex.Message;
			return null;
		}
	}

	/// <summary>
	/// Builds a renderer + collider for the model on root; falls back to a scaled cube
	/// on failure. allowYawCorrection enables the sideways-model fix for missile/rack
	/// models; guns/crates have their own model orientation and never get yawed.
	/// </summary>
	static AceVisualBuild BuildModelOn( GameObject root, string aceModelSource, Vector3 fallbackSize, Vector3 fallbackCenter, bool preferSkinned, bool allowYawCorrection = false )
	{
		var build = new AceVisualBuild();
		build.RequestedModel = aceModelSource ?? "";
		Model model = TryLoad( aceModelSource, out string assetPath, out string error );
		build.AssetPath = assetPath;

		if ( model != null )
		{
			build.Loaded = true;
			int bones = 0;
			try { bones = model.BoneCount; } catch { bones = 0; }
			build.Bones = bones;
			build.Skinned = preferSkinned && bones > 0;
			float yaw = allowYawCorrection ? ResolveModelYawDegrees( assetPath, model ) : 0f;
			build.YawCorrection = yaw;

			// Sideways-converted models render on a child yawed so the nose faces
			// entity +X; the collider stays on the root with rotated extents so
			// spawning placement and separation keep treating root +Z as up.
			GameObject renderRoot = root;
			if ( MathF.Abs( yaw ) > 0.01f )
			{
				renderRoot = new GameObject( true, "model" );
				renderRoot.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
				renderRoot.NetworkMode = NetworkMode.Never;
				renderRoot.Parent = root;
				renderRoot.LocalPosition = Vector3.Zero;
				renderRoot.LocalRotation = Rotation.FromYaw( yaw );
				renderRoot.LocalScale = Vector3.One;
			}

			ModelRenderer renderer;
			if ( build.Skinned )
			{
				SkinnedModelRenderer skinned = renderRoot.AddComponent<SkinnedModelRenderer>();
				if ( skinned != null )
				{
					skinned.UseAnimGraph = false;
					skinned.PlaybackRate = 1f;
				}
				renderer = skinned;
			}
			else
			{
				renderer = renderRoot.AddComponent<ModelRenderer>();
			}
			if ( renderer != null )
			{
				renderer.Model = model;
			}

			string anims = "";
			int animCount = 0;
			try
			{
				animCount = model.AnimationCount;
				var names = new List<string>();
				for ( int i = 0; i < animCount && i < 16; i++ )
					names.Add( model.GetAnimationName( i ) );
				anims = string.Join( ",", names );
			}
			catch { }
			build.Animations = animCount;
			build.AnimationNames = anims;

			Vector3 size = Vector3.Zero;
			Vector3 center = Vector3.Zero;
			bool boundsValid = false;
			try
			{
				BBox bounds = model.Bounds;
				size = bounds.Size;
				center = bounds.Center;
				boundsValid = size.x > 0.01f && size.y > 0.01f && size.z > 0.01f;
			}
			catch { }
			if ( !boundsValid )
			{
				size = fallbackSize;
				center = fallbackCenter;
			}

			build.ColliderCenter = center;
			build.ColliderSize = size;
			BoxCollider collider = root.AddComponent<BoxCollider>();
			if ( collider != null )
			{
				Vector3 colliderCenter = center;
				Vector3 colliderSize = size;
				if ( MathF.Abs( yaw - 90f ) < 1f )
				{
					colliderCenter = new Vector3( -center.y, center.x, center.z );
					colliderSize = new Vector3( size.y, size.x, size.z );
				}
				else if ( MathF.Abs( yaw + 90f ) < 1f )
				{
					colliderCenter = new Vector3( center.y, -center.x, center.z );
					colliderSize = new Vector3( size.y, size.x, size.z );
				}
				collider.Center = colliderCenter;
				collider.Scale = colliderSize;
				build.ColliderCenter = colliderCenter;
				build.ColliderSize = colliderSize;
			}
			return build;
		}

		// Missing model: scaled cube placeholder (keeps the prop visible and collidable).
		build.FallbackCube = true;
		build.Error = error;
		Vector3 cubeSize = Model.Cube.Bounds.Size;
		if ( cubeSize.x <= 0.0001f || cubeSize.y <= 0.0001f || cubeSize.z <= 0.0001f )
			cubeSize = new Vector3( 1f, 1f, 1f );
		Vector3 place = fallbackSize;
		if ( place.x <= 0.01f || place.y <= 0.01f || place.z <= 0.01f )
			place = new Vector3( 120f, 40f, 40f );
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

	/// <summary>Builds the visual for an ACE gun: converted model, per-model collider and optional HMG long barrel.</summary>
	public static AceVisualBuild BuildGunVisual( GameObject root, AceGunData data, bool longBarrel )
	{
		Vector3 fallbackSize = new Vector3( 120f, 40f, 40f );
		Vector3 fallbackCenter = new Vector3( 30f, 0f, 20f );
		AceGunClassData cls = data != null ? data.GetClass() : null;
		bool wantLong = longBarrel && cls != null && cls.HasLongBarrel;
		bool applied = false;

		AceVisualBuild build = BuildModelOn( root, data != null ? data.Model : "", fallbackSize, fallbackCenter, true );
		if ( wantLong && !build.FallbackCube )
		{
			ModelRenderer renderer = root.GetComponent<ModelRenderer>();
			if ( renderer == null ) renderer = root.GetComponentInChildren<ModelRenderer>( true );
			if ( renderer != null )
			{
				try
				{
					renderer.SetBodyGroup( cls.LongBarrelIndex, cls.LongBarrelSubmodel );
					applied = renderer.GetBodyGroup( cls.LongBarrelIndex ) == cls.LongBarrelSubmodel;
				}
				catch { applied = false; }
			}
		}
		build.LongBarrelApplied = applied;
		return build;
	}

	/// <summary>Builds crate visuals from an ACE ammo crate definition's converted model.</summary>
	public static AceVisualBuild BuildCrateVisual( GameObject root, AceAmmoCrateDef def )
	{
		Vector3 fallbackSize = def != null
			? new Vector3( (float)def.LengthIn, (float)def.WidthIn, (float)def.HeightIn )
			: new Vector3( 40f, 40f, 40f );
		if ( fallbackSize.x <= 0.01f || fallbackSize.y <= 0.01f || fallbackSize.z <= 0.01f )
			fallbackSize = new Vector3( 40f, 40f, 40f );
		return BuildModelOn( root, def != null ? def.Model : "", fallbackSize, Vector3.Zero, false );
	}

	/// <summary>Builds a visual for an ACE missile spec (also used for missile rack props).</summary>
	public static AceVisualBuild BuildMissileVisual( GameObject root, AceMissileSpec spec, string modelOverride = "" )
	{
		float len = spec != null ? Math.Max( (float)spec.LengthCm, 20f ) : 120f;
		float dia = spec != null ? Math.Max( (float)spec.ModelDiameterCm, 5f ) : 10f;
		Vector3 fallbackSize = new Vector3( len, dia, dia );
		Vector3 fallbackCenter = new Vector3( len * 0.5f, 0f, dia * 0.5f );
		string chosen = !string.IsNullOrEmpty( modelOverride ) ? modelOverride : ( spec != null ? spec.Model : "" );
		return BuildModelOn( root, chosen, fallbackSize, fallbackCenter, true, true );
	}

	/// <summary>
	/// Builds the rack prop visual for a missile: the rack's own model when it is
	/// packaged (upstream missile menu spawns the preferred rack, not the missile).
	/// Falls back to the missile model, then the scaled cube.
	/// </summary>
	public static AceVisualBuild BuildRackVisual( GameObject root, AceRackDef rack, AceMissileSpec spec )
	{
		string chosen = "";
		if ( rack != null && !string.IsNullOrEmpty( rack.Model ) )
		{
			string assetPath;
			string loadError;
			if ( TryLoad( rack.Model, out assetPath, out loadError ) != null ) chosen = rack.Model;
		}
		if ( chosen == "" && spec != null && !string.IsNullOrEmpty( spec.Model ) )
		{
			string assetPath;
			string loadError;
			if ( TryLoad( spec.Model, out assetPath, out loadError ) != null ) chosen = spec.Model;
		}
		float len = spec != null ? Math.Max( (float)spec.LengthCm, 20f ) : 80f;
		float dia = spec != null ? Math.Max( (float)spec.ModelDiameterCm, 5f ) : 20f;
		Vector3 fallbackSize = new Vector3( len, dia * 2f, dia );
		return BuildModelOn( root, chosen, fallbackSize, Vector3.Zero, false, true );
	}

	/// <summary>
	/// Builds a procedural crate visual (ACE Crate Config X:Y:Z): a scaled box
	/// whose collider and mesh follow the configured dimensions. This mirrors
	/// upstream's scalable rcube box; no legacy crate art is used.
	/// </summary>
	public static AceVisualBuild BuildScalableCrateVisual( GameObject root, float lengthIn, float widthIn, float heightIn )
	{
		Vector3 size = new Vector3(
			Math.Clamp( lengthIn, 5f, 250f ),
			Math.Clamp( widthIn, 5f, 250f ),
			Math.Clamp( heightIn, 5f, 250f ) );

		// Procedural crate dimensions: use a packaged crate model scaled to the exact
		// X:Y:Z size so the prop reads as a crate (not a bare placeholder cube). If no
		// crate model loads, BuildModelOn falls back to the scaled cube.
		string chosen = "";
		string[] candidates = new string[] { "models/ammocrates/ammocrate_2x2x2.mdl", "models/ammocrates/ammo_1x1x2.mdl", "models/ammocrate_medium.mdl" };
		for ( int i = 0; i < candidates.Length; i++ )
		{
			string assetPath;
			string error;
			if ( TryLoad( candidates[i], out assetPath, out error ) != null )
			{
				chosen = candidates[i];
				break;
			}
		}
		AceVisualBuild build = BuildModelOn( root, chosen, size, Vector3.Zero, false );
		if ( !build.FallbackCube && build.ColliderSize.x > 0.01f && build.ColliderSize.y > 0.01f && build.ColliderSize.z > 0.01f )
		{
			root.WorldScale = new Vector3( size.x / build.ColliderSize.x, size.y / build.ColliderSize.y, size.z / build.ColliderSize.z );
		}
		return build;
	}

	/// <summary>
	/// Procedural fuel tank visual (ACE's modern scalable fuel tank): one tank model
	/// scaled to the exact X:Y:Z dimensions in inches. Upstream builds a box from
	/// geometry; the S&amp;box port scales the smallest ACE tank model so it reads as a
	/// fuel tank while keeping the procedural size. Falls back to a scaled cube when no
	/// tank model loads.
	/// </summary>
	public static AceVisualBuild BuildScalableFuelTankVisual( GameObject root, float lengthIn, float widthIn, float heightIn )
	{
		Vector3 size = new Vector3(
			Math.Clamp( lengthIn, 5f, 250f ),
			Math.Clamp( widthIn, 5f, 250f ),
			Math.Clamp( heightIn, 5f, 250f ) );

		string chosen = "";
		string[] candidates = new string[] { "models/fueltank/fueltank_1x1x1.mdl", "models/fueltank/fueltank_1x1x2.mdl", "models/fueltank/fueltank_2x2x2.mdl" };
		for ( int i = 0; i < candidates.Length; i++ )
		{
			string assetPath;
			string error;
			if ( TryLoad( candidates[i], out assetPath, out error ) != null )
			{
				chosen = candidates[i];
				break;
			}
		}
		AceVisualBuild build = BuildModelOn( root, chosen, size, Vector3.Zero, false );
		if ( !build.FallbackCube && build.ColliderSize.x > 0.01f && build.ColliderSize.y > 0.01f && build.ColliderSize.z > 0.01f )
		{
			root.WorldScale = new Vector3( size.x / build.ColliderSize.x, size.y / build.ColliderSize.y, size.z / build.ColliderSize.z );
		}
		return build;
	}

	/// <summary>
	/// Rescales an existing scalable prop (crate/tank model or cube fallback) in place
	/// to new X:Y:Z inches, keeping its bottom at the same world height. The collider
	/// scales with the root; its base center/size stay as built.
	/// </summary>
	public static void RescaleScalableVisual( GameObject root, float lengthIn, float widthIn, float heightIn )
	{
		if ( root == null || !root.IsValid() ) return;
		BoxCollider collider = root.GetComponent<BoxCollider>();
		if ( collider == null || !collider.IsValid() ) return;
		Vector3 baseSize = collider.Scale;
		if ( baseSize.x <= 0.01f || baseSize.y <= 0.01f || baseSize.z <= 0.01f ) return;
		Vector3 size = new Vector3(
			Math.Clamp( lengthIn, 5f, 250f ),
			Math.Clamp( widthIn, 5f, 250f ),
			Math.Clamp( heightIn, 5f, 250f ) );
		Vector3 oldScale = root.WorldScale;
		if ( oldScale.x <= 0.0001f || oldScale.y <= 0.0001f || oldScale.z <= 0.0001f ) oldScale = Vector3.One;
		float localBottom = collider.Center.z - baseSize.z * 0.5f;
		float oldBottomWorld = root.WorldPosition.z + localBottom * oldScale.z;
		Vector3 newScale = new Vector3( size.x / baseSize.x, size.y / baseSize.y, size.z / baseSize.z );
		root.WorldScale = newScale;
		Vector3 pos = root.WorldPosition;
		pos.z = oldBottomWorld - localBottom * newScale.z;
		root.WorldPosition = pos;
	}

	/// <summary>
	/// Applies the HMG long-barrel bodygroup to an existing gun renderer (used when a
	/// gun component is configured after its visual). Returns true when the bodygroup
	/// now reports the long-barrel choice.
	/// </summary>
	public static bool ApplyLongBarrel( GameObject root, AceGunClassData cls, bool longBarrel )
	{
		if ( root == null || !root.IsValid() || cls == null || !cls.HasLongBarrel ) return false;
		ModelRenderer renderer = root.GetComponent<ModelRenderer>();
		if ( renderer == null ) renderer = root.GetComponentInChildren<ModelRenderer>( true );
		if ( renderer == null ) return false;
		try
		{
			renderer.SetBodyGroup( cls.LongBarrelIndex, longBarrel ? cls.LongBarrelSubmodel : 0 );
			return renderer.GetBodyGroup( cls.LongBarrelIndex ) == ( longBarrel ? cls.LongBarrelSubmodel : 0 );
		}
		catch
		{
			return false;
		}
	}

	/// <summary>
	/// Places root so its collider's lowest point rests on the given surface point
	/// (placement transforms are yaw-only, so local +Z maps to world up). Uses
	/// the collider bounds captured at build time, because engine collider
	/// components are only queryable after the root is spawned.
	/// </summary>
	public static void PlaceOnSurface( GameObject root, Vector3 surfacePosition, AceVisualBuild build )
	{
		if ( root == null || !root.IsValid() ) return;
		float minLocalZ = 0f;
		if ( build != null && ( build.ColliderSize.x > 0.001f || build.ColliderSize.z > 0.001f ) )
		{
			minLocalZ = build.ColliderCenter.z - build.ColliderSize.z * 0.5f;
		}
		else
		{
			BoxCollider collider = root.GetComponent<BoxCollider>();
			if ( collider != null ) minLocalZ = collider.Center.z - collider.Scale.z * 0.5f;
		}
		float worldMinZ = minLocalZ * root.WorldScale.z;
		Vector3 position = surfacePosition;
		position.z = surfacePosition.z - worldMinZ + 0.35f;
		root.WorldPosition = position;
	}

	/// <summary>Fallback placement using a live BoxCollider (post-spawn roots only).</summary>
	public static void PlaceOnSurface( GameObject root, Vector3 surfacePosition )
	{
		PlaceOnSurface( root, surfacePosition, null );
	}

	/// <summary>
	/// Muzzle flash prefab best matching the gun class (bigger flash for cannon classes).
	/// Fallback only: AceMuzzleFx.csx builds the ACE-style procedural effect per shot.
	/// </summary>
	public static string MuzzleFlashPrefabFor( AceGunData data )
	{
		AceGunClassData cls = data != null ? data.GetClass() : null;
		string id = cls != null ? cls.Id : "";
		if ( id == "C" || id == "SBC" || id == "SC" || id == "AL" || id == "HW" || id == "RL" || id == "MO" || id == "GL" || id == "FGL" )
			return "prefabs/weapon_effects/shotgun_muzzleflash.prefab";
		return "prefabs/weapon_effects/rifle_muzzleflash.prefab";
	}

	/// <summary>
	/// Clones a mounted one-shot muzzle flash prefab at the true muzzle. Never throws.
	/// Fallback only (AceMuzzleFx is the primary muzzle effect); the stock prefabs are
	/// tiny single-flash clones with no smoke, no class scaling and no ground dust.
	/// </summary>
	public static bool SpawnMuzzleFlash( Vector3 position, Rotation rotation, AceGunData data, out string prefabUsed, out string error )
	{
		prefabUsed = "";
		error = "";
		string[] candidates = MuzzleFlashPrefabFor( data ) == "prefabs/weapon_effects/shotgun_muzzleflash.prefab"
			? CannonMuzzlePrefabs
			: MuzzlePrefabs;
		var tx = new Transform( position, rotation );
		for ( int i = 0; i < candidates.Length; i++ )
		{
			try
			{
				GameObject fx = GameObject.Clone( candidates[i], new CloneConfig { Transform = tx, StartEnabled = true } );
				if ( fx != null && fx.IsValid() )
				{
					fx.Enabled = true;
					prefabUsed = candidates[i];
					return true;
				}
				error = "clone returned invalid object for '" + candidates[i] + "'";
			}
			catch ( Exception ex )
			{
				error = "clone failed for '" + candidates[i] + "': " + ex.Message;
			}
		}
		return false;
	}

	/// <summary>
	/// Clones the engine medium explosion prefab at position with its damage/sound
	/// components disabled (ACE damage and ACE audio stay authoritative), adds a
	/// short warm light flash and a position-derived yaw so repeated blasts differ.
	/// ACE's own explosion is a Source .pcf particle that cannot be converted, so
	/// this is the closest mounted approximation. Never throws.
	/// </summary>
	public static bool SpawnExplosion( Vector3 position, float scale, out string prefabUsed, out string error )
	{
		prefabUsed = "";
		error = "";
		// Deterministic variety from the blast position (no shared mutable RNG).
		float yaw = (float)( Math.Abs( position.x * 7.3 + position.y * 11.1 + position.z * 3.7 ) % 360.0 );
		var tx = new Transform( position, Rotation.FromYaw( yaw ) );
		for ( int i = 0; i < ExplosionPrefabs.Length; i++ )
		{
			try
			{
				// Clone disabled, strip the prefab's damage and sound, then enable: if the
				// prefab is cloned enabled, its SoundBoxComponent can start its own
				// (weak, close-sounding) explosion before we get to disable it.
				GameObject fx = GameObject.Clone( ExplosionPrefabs[i], new CloneConfig { Transform = tx, StartEnabled = false } );
				if ( fx == null || !fx.IsValid() )
				{
					error = "clone returned invalid object for '" + ExplosionPrefabs[i] + "'";
					continue;
				}
				RadiusDamage radius = fx.GetComponentInChildren<RadiusDamage>( true );
				if ( radius != null ) radius.Enabled = false;
				SoundBoxComponent soundBox = fx.GetComponentInChildren<SoundBoxComponent>( true );
				if ( soundBox != null ) soundBox.Enabled = false;
				// Note: a root transform scale moves the emitters and lights but does not
				// scale the particles themselves, and the particle size knobs
				// (ParticleEffect.Scale, ParticleSpriteRenderer.Scale) are ParticleFloat
				// curves with no script-settable operators. The blast light and emitter
				// spread are scaled; particle size stays authored in the prefab.
				float clampedScale = Math.Clamp( scale, 0.5f, 12.0f );

				fx.Enabled = true;
				if ( scale > 0.01f && MathF.Abs( scale - 1f ) > 0.01f )
				{
					try { fx.WorldScale = Vector3.One * clampedScale; } catch { }
				}
				try
				{
					PointLight light = fx.AddComponent<PointLight>();
					if ( light != null )
					{
						light.Radius = Math.Clamp( 900f * Math.Clamp( scale, 0.5f, 12f ), 400f, 6000f );
						light.LightColor = new Color( 1f, 0.62f, 0.28f );
						light.Intensity = 5f;
					}
					AceExplosionFlash flash = fx.AddComponent<AceExplosionFlash>();
					if ( flash != null ) flash.LifetimeSeconds = 0.14f;
				}
				catch ( Exception flashEx )
				{
					error = "flash skipped: " + flashEx.Message;
				}
				prefabUsed = ExplosionPrefabs[i];
				return true;
			}
			catch ( Exception ex )
			{
				error = "clone failed for '" + ExplosionPrefabs[i] + "': " + ex.Message;
			}
		}
		return false;
	}

	/// <summary>One-line build summary for logs/probes.</summary>
	public static string DescribeBuild( AceVisualBuild build )
	{
		if ( build == null ) return "no build";
		string kind = build.Loaded ? ( build.Skinned ? "SkinnedModelRenderer" : "ModelRenderer" ) : "FallbackCube";
		string text = $"{kind} asset='{build.AssetPath}' bones={build.Bones} anims={build.Animations} bounds=({build.ColliderCenter})x({build.ColliderSize})";
		if ( build.LongBarrelApplied ) text += " longbarrel=True";
		if ( !string.IsNullOrEmpty( build.Error ) ) text += $" error='{build.Error}'";
		return text;
	}
}

/// <summary>
/// Short-lived explosion light: fades a point light's intensity to zero and removes
/// the flash object afterwards. Added next to the cloned explosion prefab.
/// </summary>
public sealed class AceExplosionFlash : Component
{
	public float LifetimeSeconds { get; set; } = 0.14f;
	public float StartIntensity { get; set; } = 5f;

	float _age;
	PointLight _light;
	float _peak;

	protected override void OnStart()
	{
		_light = GetComponent<PointLight>();
		_peak = _light != null ? _light.Intensity : StartIntensity;
	}

	protected override void OnUpdate()
	{
		_age += Time.Delta;
		float frac = Math.Clamp( 1f - _age / Math.Max( LifetimeSeconds, 0.01f ), 0f, 1f );
		if ( _light != null ) _light.Intensity = _peak * frac * frac;
		if ( _age >= LifetimeSeconds )
		{
			// Remove only the flash light, not the prefab fx it was added to.
			if ( _light != null ) _light.Destroy();
			Destroy();
		}
	}
}
