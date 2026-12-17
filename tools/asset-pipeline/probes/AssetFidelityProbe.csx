using System;
using System.Collections.Generic;

/// <summary>
/// Asset-fidelity spike probe (task-25). Builds in play mode and logs:
///  - Model.BoneCount / bone names for the skinned glTF->FBX autocannon,
///  - AttachmentCount / names / local + world transforms of the muzzle attachment
///    for both a bone-parented (skinned) and a model-space (flat FBX fallback) VMDL,
/// and compares the muzzle world position with the Source model-space value
/// (66, 0, 0) when the renderer sits at the world origin with identity rotation.
/// Logs "[AssetFidelity] ROUTE ..." and a final "[AssetFidelity] RESULT: PASS ..." or
/// "FAILED ..." line, then destroys its objects. Expects the probe project prepared by
/// tools/asset-pipeline/make_probe_project.py.
/// </summary>
public sealed class AssetFidelityProbe : Component
{
	const string SkinnedModelPath = "models/autocannon/autocannon_20mm.vmdl";
	const string FlatModelPath = "models/autocannon_flat/autocannon_20mm.vmdl";
	static readonly Vector3 ExpectedMuzzleWorld = new Vector3( 66f, 0f, 0f );
	const float Tolerance = 0.75f;

	bool _setupDone;
	bool _finished;
	TimeSince _since;
	int _failures;
	int _skinnedFailures;
	int _flatFailures;

	GameObject _skinGo;
	GameObject _flatGo;
	SkinnedModelRenderer _skinRenderer;
	ModelRenderer _flatRenderer;
	readonly List<GameObject> _created = new List<GameObject>();

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying ) return;

		if ( !_setupDone )
		{
			_setupDone = true;
			_since = 0f;
			Setup();
			return;
		}

		if ( _finished ) return;
		if ( _since < 1.0f ) return;
		_finished = true;

		EvaluateRoutes();
		Cleanup();

		bool anyPass = _skinnedFailures == 0 || _flatFailures == 0;
		Log.Info( $"[AssetFidelity] skinnedRoute={( _skinnedFailures == 0 ? "PASS" : "FAILED" )} flatRoute={( _flatFailures == 0 ? "PASS" : "FAILED" )} totalFailures={_failures}" );
		if ( anyPass )
			Log.Info( "[AssetFidelity] RESULT: PASS (at least one attachment route verified; see ROUTE lines)" );
		else
			Log.Info( $"[AssetFidelity] RESULT: FAILED with {_failures} failed check(s)" );
	}

	void Setup()
	{
		Log.Info( "[AssetFidelity] begin" );
		Log.Info( "[AssetFidelity] expected Source muzzle model-space position = (66, 0, 0); bones expected: static_prop, barrel, revolver" );
		LogRotationMap( 0f, 0f, 0f );
		LogRotationMap( 90f, 0f, 0f );
		LogRotationMap( -90f, 0f, 90f );
		LogRotationMap( 90f, 0f, 90f );
		LogRotationMap( 90f, 0f, -90f );
		LogRotationMap( -90f, 0f, -90f );
		LogRotationMap( 0f, 90f, 0f );
		LogRotationMap( 0f, -90f, 0f );

		_skinGo = Scene.CreateObject( true );
		if ( _skinGo != null )
		{
			_skinGo.Name = "AssetFidelitySkinned";
			_skinGo.WorldPosition = Vector3.Zero;
			_skinGo.WorldRotation = Rotation.Identity;
			_created.Add( _skinGo );
			_skinRenderer = _skinGo.AddComponent<SkinnedModelRenderer>();
			if ( _skinRenderer != null )
			{
				var model = Model.Load( SkinnedModelPath );
				if ( model != null && model.IsValid() ) _skinRenderer.Model = model;
			}
		}

		_flatGo = Scene.CreateObject( true );
		if ( _flatGo != null )
		{
			_flatGo.Name = "AssetFidelityFlat";
			_flatGo.WorldPosition = Vector3.Zero;
			_flatGo.WorldRotation = Rotation.Identity;
			_created.Add( _flatGo );
			var flatRenderer = _flatGo.AddComponent<ModelRenderer>();
			_flatRenderer = flatRenderer;
			if ( _flatRenderer != null )
			{
				var model = Model.Load( FlatModelPath );
				if ( model != null && model.IsValid() ) _flatRenderer.Model = model;
			}
		}
	}

	void LogRotationMap( float pitch, float yaw, float roll )
	{
		var rotation = new Angles( pitch, yaw, roll ).ToRotation();
		Vector3 vx = rotation * new Vector3( 1f, 0f, 0f );
		Vector3 vy = rotation * new Vector3( 0f, 1f, 0f );
		Vector3 vz = rotation * new Vector3( 0f, 0f, 1f );
		Log.Info( $"[AssetFidelity] rot({pitch:0},{yaw:0},{roll:0}): X=({vx.x:0.###},{vx.y:0.###},{vx.z:0.###}) Y=({vy.x:0.###},{vy.y:0.###},{vy.z:0.###}) Z=({vz.x:0.###},{vz.y:0.###},{vz.z:0.###})" );
	}

	void EvaluateRoutes()
	{
		_skinnedFailures = 0;
		_flatFailures = 0;

		Log.Info( "[AssetFidelity] ROUTE skinned: model=" + SkinnedModelPath );
		int skinnedBefore = _failures;
		if ( _skinRenderer == null )
		{
			Check( false, "skinned", "SkinnedModelRenderer missing" );
		}
		else
		{
			var model = _skinRenderer.Model;
			if ( model == null || !model.IsValid() )
			{
				Check( false, "skinned", "model not loaded (compile missing?)" );
			}
			else
			{
				DescribeModel( "skinned", model, true );
				InspectAttachments( "skinned", _skinRenderer, model, true );
			}
		}
		_skinnedFailures = _failures - skinnedBefore;
		Log.Info( $"[AssetFidelity] ROUTE skinned: {( _skinnedFailures == 0 ? "PASS" : "FAILED" )} ({_skinnedFailures} failures)" );

		Log.Info( "[AssetFidelity] ROUTE flat: model=" + FlatModelPath );
		int flatBefore = _failures;
		if ( _flatRenderer == null )
		{
			Check( false, "flat", "ModelRenderer missing" );
		}
		else
		{
			var model = _flatRenderer.Model;
			if ( model == null || !model.IsValid() )
			{
				Check( false, "flat", "model not loaded (compile missing?)" );
			}
			else
			{
				DescribeModel( "flat", model, false );
				InspectAttachments( "flat", _flatRenderer, model, false );
			}
		}
		_flatFailures = _failures - flatBefore;
		Log.Info( $"[AssetFidelity] ROUTE flat: {( _flatFailures == 0 ? "PASS" : "FAILED" )} ({_flatFailures} failures)" );
	}

	void DescribeModel( string route, Model model, bool expectSkeleton )
	{
		Log.Info( $"[AssetFidelity] {route}: BoneCount={model.BoneCount} AttachmentCount={model.AttachmentCount} AnimationCount={model.AnimationCount}" );
		Vector3 boundsSize = model.Bounds.Size;
		Vector3 boundsCenter = model.Bounds.Center;
		Log.Info( $"[AssetFidelity] {route}: bounds size=({boundsSize.x:0.###},{boundsSize.y:0.###},{boundsSize.z:0.###}) center=({boundsCenter.x:0.###},{boundsCenter.y:0.###},{boundsCenter.z:0.###})" );

		bool hasStatic = false;
		bool hasBarrel = false;
		bool hasRevolver = false;
		for ( int i = 0; i < model.BoneCount; i++ )
		{
			string boneName = model.GetBoneName( i );
			Log.Info( $"[AssetFidelity] {route}: bone[{i}]='{boneName}'" );
			if ( boneName == "static_prop" ) hasStatic = true;
			if ( boneName == "barrel" ) hasBarrel = true;
			if ( boneName == "revolver" ) hasRevolver = true;
		}

		if ( expectSkeleton )
		{
			Check( model.BoneCount >= 3, route, "BoneCount < 3 (skeleton not imported)" );
			Check( hasStatic, route, "bone 'static_prop' missing" );
			Check( hasBarrel, route, "bone 'barrel' missing" );
			Check( hasRevolver, route, "bone 'revolver' missing" );
		}
		else
		{
			// Flat FBX has no skeleton, but do not fail if the importer adds one:
			// only the attachment route is being judged for the flat variant.
			Log.Info( $"[AssetFidelity] {route}: flat model BoneCount={model.BoneCount}" );
		}

		if ( expectSkeleton )
		{
			var skinned = _skinRenderer;
			for ( int i = 0; i < model.BoneCount; i++ )
			{
				string boneName = model.GetBoneName( i );
				if ( skinned != null && skinned.TryGetBoneTransform( boneName, out var boneTransform ) )
					Log.Info( $"[AssetFidelity] {route}: boneWorld[{boneName}]=({boneTransform.Position.x:0.###},{boneTransform.Position.y:0.###},{boneTransform.Position.z:0.###})" );
				Vector3 bindPos = model.GetBoneTransform( i ).Position;
				Log.Info( $"[AssetFidelity] {route}: boneBind[{boneName}]=({bindPos.x:0.###},{bindPos.y:0.###},{bindPos.z:0.###})" );
			}
		}
	}

	void InspectAttachments( string route, ModelRenderer renderer, Model model, bool expectSkeleton )
	{
		Check( model.AttachmentCount >= 1, route, "AttachmentCount < 1" );

		// Model.Attachments.All is rejected by the script compiler ("GetMember
		// 'All' is unavailable on ModelAttachments").  Model.GetAttachment(name)
		// is an older API but returns the model-space Transform (nullable) and is
		// the one transform reader used as primary evidence here.
		Transform? muzzleLocal = model.GetAttachment( "muzzle" );
		if ( !muzzleLocal.HasValue )
		{
			Check( false, route, "Model.GetAttachment('muzzle') returned null" );
		}
		else
		{
			Transform localTransform = muzzleLocal.Value;
			Vector3 localPos = localTransform.Position;
			Vector3 worldPos = renderer.WorldTransform.PointToWorld( localPos );
			Log.Info( $"[AssetFidelity] {route}: Model.GetAttachment('muzzle') local=({localPos.x:0.###},{localPos.y:0.###},{localPos.z:0.###}) world=({worldPos.x:0.###},{worldPos.y:0.###},{worldPos.z:0.###})" );
			float distance = (worldPos - ExpectedMuzzleWorld).Length;
			Log.Info( $"[AssetFidelity] {route}: muzzle distance from expected (66,0,0) = {distance:0.####}" );
			Check( distance <= Tolerance, route, $"muzzle world position off by {distance:0.###} (> {Tolerance})" );
		}

		// Informational: this compiled but returned null in the first corrected run;
		// keep logging it so the result stays visible.
		GameObject muzzleObject = renderer.GetAttachmentObject( "muzzle" );
		Log.Info( $"[AssetFidelity] {route}: GetAttachmentObject('muzzle') is {( muzzleObject == null ? "null" : "non-null" )}" );
	}

	void Check( bool condition, string route, string message )
	{
		if ( condition ) return;
		_failures++;
		Log.Warning( $"[AssetFidelity] FAIL [{route}] {message}" );
	}

	void Cleanup()
	{
		for ( int i = 0; i < _created.Count; i++ )
		{
			var go = _created[i];
			if ( go != null && go.IsValid() ) go.Destroy();
		}
		_created.Clear();
		Log.Info( "[AssetFidelity] cleanup done" );
	}
}
