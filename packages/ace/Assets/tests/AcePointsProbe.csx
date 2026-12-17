using System;
using System.Collections.Generic;

/// <summary>
/// Host-side evidence probe for task-24 (points readout). Spawns a plate + 100mmC gun via
/// AceSpawner helpers, links them into one contraption with AceContraptionLink, refreshes the
/// graph, then asserts AcePoints breakdown: total &gt; 0, armor &gt; 0, firepower &gt; 0,
/// lines sum to total, not over limit. Cleans up. Logs "[ACE] AcePointsProbe: PASS ...".
/// Lane z=4000.
/// </summary>
public sealed class AcePointsProbe : Component
{
	TimeSince _since = 0f;
	bool _initialized;
	int _phase;
	int _failures;
	Connection _owner;
	GameObject _plateRoot, _gunRoot;
	AceArmor _armor;
	AceGun _gun;
	readonly List<GameObject> _created = new();

	void Initialize()
	{
		_initialized = true;
		if ( !Networking.IsHost )
		{
			AceLog.Info( "AcePointsProbe: skipped (not host)" );
			_phase = 99;
			return;
		}
		_owner = Connection.Local;
		_phase = 0;
		AceLog.Info( "AcePointsProbe: begin (spawn plate+gun, link, price contraption)" );
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying || _phase >= 99 ) return;
		if ( !_initialized ) { Initialize(); return; }
		if ( _since < 0.25f ) return;
		_since = 0f;

		switch ( _phase )
		{
			case 0: Setup(); break;
			case 1: Price(); break;
			case 2: CleanupAndFinish(); break;
		}
	}

	void Setup()
	{
		_plateRoot = AceSpawner.NewRoot( "ace_points_probe_plate", new Vector3( 600f, 0f, 4000f ), Rotation.Identity );
		_created.Add( _plateRoot );
		var plateSize = new Vector3( 2f, 200f, 200f );
		var renderer = _plateRoot.AddComponent<ModelRenderer>();
		var cubeSize = Model.Cube.Bounds.Size;
		if ( cubeSize.x > 0f && cubeSize.y > 0f && cubeSize.z > 0f )
		{
			_plateRoot.WorldScale = new Vector3( plateSize.x / cubeSize.x, plateSize.y / cubeSize.y, plateSize.z / cubeSize.z );
			if ( renderer != null ) renderer.Model = Model.Cube;
		}
		var collider = _plateRoot.AddComponent<BoxCollider>();
		collider.Scale = cubeSize.x > 0f ? cubeSize : plateSize;
		collider.Center = Vector3.Zero;
		var plateBody = _plateRoot.AddComponent<Rigidbody>();
		if ( plateBody != null )
		{
			plateBody.MotionEnabled = false;
			plateBody.Gravity = false;
			plateBody.MassOverride = 40f;
		}
		var plateRes = AceSpawner.SpawnArmorProp( _plateRoot, "RHA", 0f, _owner );
		Check( plateRes != null && plateRes.Success, "plate spawn failed: " + ( plateRes == null ? "no result" : plateRes.FailureReason ) );
		_armor = _plateRoot.GetComponent<AceArmor>();
		Check( _armor != null, "plate AceArmor missing" );
		if ( _armor != null ) _armor.RecalculateFromPhysics( true );

		_gunRoot = AceSpawner.NewRoot( "ace_points_probe_gun", new Vector3( 0f, 0f, 4000f ), Rotation.Identity );
		_created.Add( _gunRoot );
		_gunRoot.AddComponent<BoxCollider>();
		var gunBody = _gunRoot.AddComponent<Rigidbody>();
		if ( gunBody != null )
		{
			gunBody.MotionEnabled = false;
			gunBody.Gravity = false;
			gunBody.MassOverride = 1400f;
		}
		var gunRes = AceSpawner.SpawnGunProp( _gunRoot, "100mmC", "AP", 30f, 60f, 0f, 12, _owner );
		Check( gunRes != null && gunRes.Success, "gun spawn failed: " + ( gunRes == null ? "no result" : gunRes.FailureReason ) );
		_gun = _gunRoot.GetComponent<AceGun>();
		Check( _gun != null, "AceGun missing" );

		var link = _gunRoot.AddComponent<AceContraptionLink>();
		if ( link != null ) link.Target = _plateRoot;

		var graph = Scene.GetSystem<AceContraptionGraph>();
		if ( graph != null ) graph.RefreshNow();

		AceLog.Info( "AcePointsProbe: setup (plate + gun linked)" );
		_phase = 1;
	}

	void Price()
	{
		var graph = Scene.GetSystem<AceContraptionGraph>();
		Check( graph != null, "no AceContraptionGraph" );
		if ( graph == null ) { CleanupAndFinish(); return; }
		graph.RefreshNow();

		var con = graph.GetContraption( _gunRoot );
		Check( con != null, "gun has no contraption after link" );
		Check( con != null && graph.GetContraption( _plateRoot ) == con, "plate and gun should share one contraption" );
		if ( con == null ) { CleanupAndFinish(); return; }

		var bd = AcePoints.ComputeForContraption( con );
		Check( bd != null, "breakdown is null" );
		if ( bd == null ) { CleanupAndFinish(); return; }

		Check( bd.Total > 0.0, $"total points {bd.Total}, expected > 0" );
		Check( bd.Armor > 0.0, $"armor points {bd.Armor}, expected > 0" );
		Check( bd.Firepower > 0.0, $"firepower points {bd.Firepower}, expected > 0" );

		double sum = 0.0;
		foreach ( var line in bd.Lines ) sum += line.Points;
		Check( Math.Abs( sum - bd.Total ) < 0.001, $"lines sum {sum} != total {bd.Total}" );
		Check( !bd.OverPointsLimit, "small probe contraption should not be over the points limit" );
		Check( !bd.OverWeightLimit, "small probe contraption should not be over the weight limit" );

		AceLog.Info( "AcePointsProbe: " + AcePoints.Describe( bd ) );
		foreach ( var line in bd.Lines )
			AceLog.Info( $"AcePointsProbe:   line {line.Kind} '{line.PartName}' {line.Points:0.#} pts ({line.Detail})" );

		_phase = 2;
	}

	void CleanupAndFinish()
	{
		foreach ( var go in _created )
		{
			if ( go != null && go.IsValid() ) go.Destroy();
		}
		_created.Clear();

		var graph = Scene.GetSystem<AceContraptionGraph>();
		if ( graph != null ) graph.RefreshNow();

		_phase = 99;
		if ( _failures == 0 )
			AceLog.Info( "AcePointsProbe: PASS (plate+gun contraption priced, breakdown sums, within limits, cleanup)" );
		else
			AceLog.Error( $"AcePointsProbe: FAILED with {_failures} failed check(s)" );
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		_failures++;
		AceLog.Warning( "AcePointsProbe: FAIL " + failure );
	}
}
