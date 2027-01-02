using System;
using System.Collections.Generic;
using Sandbox;

/// <summary>
/// Mobility link rope visuals, mirroring upstream ACE's "Draw Mobility rope links"
/// (keyframe_rope between engine output and gearbox input, and between gearbox
/// output and wheel/gearbox targets). The port draws a thin sagging cable between
/// the link anchors with a small warm marker at each endpoint:
///   engine -> gearbox   engine `driveshaft` nub -> gearbox `input` nub
///   gearbox -> target   chosen `driveshaftL/R` nub -> wheel prop origin / nested gearbox `input` nub
/// Fuel-tank links have no rope (upstream ACE only ropes drivetrain links). Anchors
/// come from the model attachments (AceMobilityVisual), so cables/markers sit on the
/// actual visible nubs instead of made-up collider/top-centre positions.
/// Ropes are presentation only (no colliders, no physics, NotSaved + NotNetworked);
/// they are rebuilt from live link lists every frame, so they follow moving props and
/// vanish on unlink / stretch / angle violations. With the networking pass the link
/// lists are mirrored to clients, so the rope system also runs there (real two-client
/// rendering is still unverified).
/// </summary>
public sealed class AceMobilityRopeSystem : GameObjectSystem
{
	const float CableThickness = 1.0f;
	const float NodeSize = 2.2f;

	sealed class RopeDraw
	{
		public GameObject SegA;
		public GameObject SegB;
		public GameObject NodeA;
		public GameObject NodeB;
	}

	readonly List<RopeDraw> _pool = new List<RopeDraw>();
	GameObject _root;
	/// <summary>Number of ropes drawn by the last tick (probe/diagnostic).</summary>
	public int RopeCount { get; private set; }
	/// <summary>Last rope-object diagnostic (probe/tooling).</summary>
	public string DebugSummary { get; private set; } = "";
	double _nextDebug;
	Vector3 _cubeSize = Vector3.One;
	bool _cubeReady;

	public AceMobilityRopeSystem( Scene scene ) : base( scene )
	{
		Listen( GameObjectSystem.Stage.StartUpdate, 260, Tick, "ACE mobility ropes" );
	}

	void InitCube()
	{
		if ( _cubeReady ) return;
		_cubeReady = true;
		try
		{
			Vector3 size = Model.Cube.Bounds.Size;
			if ( size.x > 0.001f && size.y > 0.001f && size.z > 0.001f ) _cubeSize = size;
		}
		catch { _cubeSize = Vector3.One; }
	}

	GameObject MakePart( string name, Color tint )
	{
		if ( _root == null || !_root.IsValid() || Scene == null || !Scene.IsValid ) return null;
		// Create through the scene (a GameObjectSystem is not a Component, so a bare
		// `new GameObject` would not reliably join the active scene here), then parent
		// under the hidden rope root.
		GameObject go = Scene.CreateObject( true );
		if ( go == null ) return null;
		go.Name = name;
		go.Enabled = true;
		go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		go.NetworkMode = NetworkMode.Never;
		go.Parent = _root;
		go.LocalPosition = Vector3.Zero;
		go.LocalRotation = Rotation.Identity;
		go.LocalScale = Vector3.One;
		ModelRenderer renderer = go.AddComponent<ModelRenderer>();
		if ( renderer != null )
		{
			renderer.Model = Model.Cube;
			renderer.Tint = tint;
		}
		return go;
	}

	RopeDraw CreateRope()
	{
		var d = new RopeDraw();
		d.SegA = MakePart( "cable_a", new Color( 0.09f, 0.10f, 0.13f, 1f ) );
		d.SegB = MakePart( "cable_b", new Color( 0.09f, 0.10f, 0.13f, 1f ) );
		d.NodeA = MakePart( "node_a", new Color( 0.97f, 0.64f, 0.24f, 1f ) );
		d.NodeB = MakePart( "node_b", new Color( 0.97f, 0.64f, 0.24f, 1f ) );
		return d;
	}

	void EnsureRoot()
	{
		if ( _root != null && _root.IsValid() ) return;
		if ( Scene == null || !Scene.IsValid ) return;
		_root = Scene.CreateObject( false );
		if ( _root == null ) return;
		_root.Name = "AceMobilityRopes";
		_root.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		_root.NetworkMode = NetworkMode.Never;
		_root.Enabled = true;
		_pool.Clear();
		_cubeReady = false;
	}

	void Tick()
	{
		if ( !Game.IsPlaying || Scene == null || !Scene.IsValid ) { RopeCount = 0; return; }
		EnsureRoot();
		if ( _root == null || !_root.IsValid() ) { RopeCount = 0; return; }

		// Client option ace_mobility_rope_links: hide the whole rope root when off.
		bool showRopes = AceClientConfig.Current.ShowMobilityRopes;
		if ( _root.Enabled != showRopes ) _root.Enabled = showRopes;
		if ( !showRopes ) { RopeCount = 0; return; }

		InitCube();

		int used = 0;
		foreach ( AceEngineComponent engine in Scene.GetAllComponents<AceEngineComponent>() )
		{
			if ( engine == null || !engine.IsValid() || !engine.Enabled ) continue;
			Vector3 engineOut = AceMobilityVisual.EngineOutputWorld( engine.GameObject );
			// Upstream ACE only creates link ropes for drivetrain links (engine -> gearbox,
			// gearbox -> wheel/nested gearbox). Fuel-tank links have no rope in ACE, so the
			// old engine-to-tank line (with a made-up tank anchor) is gone.
			if ( engine.GearLinks != null )
			{
				for ( int i = 0; i < engine.GearLinks.Count; i++ )
				{
					GameObject boxGo = engine.GearLinks[i];
					if ( boxGo == null || !boxGo.IsValid() ) continue;
					if ( boxGo.GetComponent<AceGearboxComponent>() == null ) continue;
					used = AddRope( used, engineOut, AceMobilityVisual.GearboxInputWorld( boxGo ) );
				}
			}
		}

		foreach ( AceGearboxComponent gearbox in Scene.GetAllComponents<AceGearboxComponent>() )
		{
			if ( gearbox == null || !gearbox.IsValid() || !gearbox.Enabled ) continue;
			if ( gearbox.WheelLinks == null ) continue;
			for ( int i = 0; i < gearbox.WheelLinks.Count; i++ )
			{
				GameObject target = gearbox.WheelLinks[i];
				if ( target == null || !target.IsValid() ) continue;
				Vector3 outPos = AceMobilityVisual.GearboxOutputWorld( gearbox.GameObject, target );
				Vector3 inPos = AceMobilityVisual.TargetAnchorWorld( target );
				used = AddRope( used, outPos, inPos );
			}
		}

		RopeCount = used;
		double nowDbg = Time.NowDouble;
		if ( nowDbg >= _nextDebug && used > 0 && _pool.Count > 0 )
		{
			_nextDebug = nowDbg + 1.0;
			RopeDraw d0 = _pool[0];
			GameObject s0 = d0 != null ? d0.SegA : null;
			ModelRenderer r0 = s0 != null && s0.IsValid() ? s0.GetComponent<ModelRenderer>() : null;
			string msz = r0 != null && r0.Model != null ? r0.Model.Bounds.Size.ToString() : "none";
			DebugSummary = $"root={( _root != null && _root.IsValid() )} seg={( s0 != null && s0.IsValid() )} scene={( s0 != null && s0.Scene != null )} pos={( s0 != null ? s0.WorldPosition.ToString() : "-" )} scale={( s0 != null ? s0.WorldScale.ToString() : "-" )} model={( r0 != null && r0.Model != null )} msize={msz} enabled={( s0 != null && s0.Enabled )} ren={( r0 != null && r0.Enabled )} pool={_pool.Count}";
		}
		for ( int i = used; i < _pool.Count; i++ )
		{
			RopeDraw d = _pool[i];
			if ( d.SegA != null && d.SegA.IsValid() ) d.SegA.Enabled = false;
			if ( d.SegB != null && d.SegB.IsValid() ) d.SegB.Enabled = false;
			if ( d.NodeA != null && d.NodeA.IsValid() ) d.NodeA.Enabled = false;
			if ( d.NodeB != null && d.NodeB.IsValid() ) d.NodeB.Enabled = false;
		}
	}

	int AddRope( int index, Vector3 a, Vector3 b )
	{
		if ( index >= 64 ) return index; // hard cap; more links than a normal contraption
		while ( _pool.Count <= index ) _pool.Add( CreateRope() );
		RopeDraw d = _pool[index];
		if ( d == null || d.SegA == null || !d.SegA.IsValid() ) return index;
		Vector3 delta = b - a;
		float length = delta.Length;
		if ( length < 0.05f )
		{
			d.SegA.Enabled = false;
			d.SegB.Enabled = false;
			d.NodeA.Enabled = false;
			d.NodeB.Enabled = false;
			return index;
		}
		float thickness = MathF.Min( MathF.Max( length * 0.014f, CableThickness ), 1.7f );
		Vector3 mid = ( a + b ) * 0.5f - Vector3.Up * MathF.Min( 8f, length * 0.08f );
		PlaceSegment( d.SegA, a, mid, thickness );
		PlaceSegment( d.SegB, mid, b, thickness );
		PlaceNode( d.NodeA, a );
		PlaceNode( d.NodeB, b );
		return index + 1;
	}

	void PlaceSegment( GameObject seg, Vector3 a, Vector3 b, float thickness )
	{
		if ( seg == null || !seg.IsValid() ) return;
		Vector3 delta = b - a;
		float length = delta.Length;
		if ( length < 0.01f ) { seg.Enabled = false; return; }
		seg.Enabled = true;
		seg.WorldPosition = ( a + b ) * 0.5f;
		seg.WorldRotation = Rotation.LookAt( delta / length );
		seg.WorldScale = new Vector3( length / _cubeSize.x, thickness / _cubeSize.y, thickness / _cubeSize.z );
	}

	void PlaceNode( GameObject node, Vector3 pos )
	{
		if ( node == null || !node.IsValid() ) return;
		node.Enabled = true;
		node.WorldPosition = pos;
		node.WorldRotation = Rotation.Identity;
		node.WorldScale = new Vector3( NodeSize / _cubeSize.x, NodeSize / _cubeSize.y, NodeSize / _cubeSize.z );
	}
}
