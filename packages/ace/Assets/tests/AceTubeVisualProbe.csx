// In-play numeric QA for rack tube-mount visuals: loaded missiles must sit
// centered on open rails (Spike-LR on 1x Javelin) and tucked inside pods
// (S-8KO rockets must not poke out of the 20x pod mouth), per upstream
// mountpoint placement (entity origin at mountpoint, scaledir offset).
using System;
using System.Collections.Generic;

public sealed class AceTubeVisualProbe : Component
{
	float _warmup = 7f;
	bool _initialized;
	float _settle;
	bool _checked;
	int _failures;
	readonly List<GameObject> _created = new List<GameObject>();

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying ) return;
		if ( _warmup > 0f ) { _warmup -= Time.Delta; return; }
		if ( !_initialized )
		{
			_initialized = true;
			try { Setup(); }
			catch ( Exception ex ) { Log.Error( "[AceTubeVisualProbe] setup failed: " + ex ); return; }
			Log.Info( "[AceTubeVisualProbe] READY (tube placement showcase)" );
			return;
		}
		_settle += Time.Delta;
		if ( _settle < 3f || _checked ) return;
		_checked = true;
		try { RunChecks(); }
		catch ( Exception ex ) { Log.Error( "[AceTubeVisualProbe] checks failed: " + ex ); _failures++; }
		if ( _failures == 0 ) Log.Info( "[AceTubeVisualProbe] PASS (tube visuals centered on rails, tucked in pods)" );
		else Log.Error( $"[AceTubeVisualProbe] FAIL ({_failures} failed check(s))" );
		foreach ( GameObject go in _created )
			if ( go != null && go.IsValid() ) go.Destroy();
	}

	void Check( bool ok, string what )
	{
		if ( ok ) Log.Info( $"[AceTubeVisualProbe] PASS {what}" );
		else { _failures++; Log.Warning( $"[AceTubeVisualProbe] FAIL {what}" ); }
	}

	GameObject SpawnRack( string name, Vector3 pos, string missileId, int loaded, float yawDeg = 0f )
	{
		var go = new GameObject( true, name );
		go.WorldPosition = pos;
		go.WorldRotation = Rotation.FromYaw( yawDeg );
		_created.Add( go );
		AceSpawnResult res = AceSpawner.SpawnMissileRackProp( go, missileId, loaded, null );
		Check( res != null && res.Success, $"{name} spawn ok ({( res == null ? "null" : res.FailureReason )})" );
		// The menu tool builds the rack visual outside the spawner; mirror it here.
		AceMissileRack rack = go.GetComponent<AceMissileRack>();
		AceMissileSpec spec = AceMissileDatabase.Find( missileId );
		AceRackDef def = rack != null ? AceRackDatabase.Find( rack.RackId ) : null;
		AceVisuals.BuildRackVisual( go, def, spec );
		return go;
	}

	static bool IsTubeRenderer( Component r )
	{
		GameObject go = r != null ? r.GameObject : null;
		while ( go != null )
		{
			if ( go.Name == "ACE_TubeMissile" ) return true;
			go = go.Parent;
		}
		return false;
	}

	static void Accumulate( Renderer r, ref Vector3 min, ref Vector3 max )
	{
		Vector3 c = r.Bounds.Center;
		Vector3 s = r.Bounds.Size;
		min = new Vector3( Math.Min( min.x, c.x - s.x * 0.5f ), Math.Min( min.y, c.y - s.y * 0.5f ), Math.Min( min.z, c.z - s.z * 0.5f ) );
		max = new Vector3( Math.Max( max.x, c.x + s.x * 0.5f ), Math.Max( max.y, c.y + s.y * 0.5f ), Math.Max( max.z, c.z + s.z * 0.5f ) );
	}

	void Setup()
	{
		SpawnRack( "TubeCheckSpike", new Vector3( 0f, 0f, 4000f ), "Spike-LR ASM", 1 );
		SpawnRack( "TubeCheckS8", new Vector3( 0f, 3000f, 4000f ), "S8KO", 20 );
		SpawnRack( "TubeCheckBgm", new Vector3( 0f, 6000f, 4000f ), "BGM-71E ASM", 1, 37f );
		SpawnRack( "TubeCheckJav", new Vector3( 0f, 9000f, 4000f ), "FGM-148 ASM", 1 );
		SpawnRack( "TubeCheckQuad", new Vector3( 0f, 12000f, 4000f ), "HVAR ASR", 4 );
	}

	void RunChecks()
	{
		if ( _created.Count < 5 ) { Check( false, "racks spawned" ); return; }
		CheckRackHidden( _created[0], "Spike (sealed Javelin tube)" );
		CheckRack( _created[1], "S8KO pod", false );
		CheckRackHidden( _created[2], "BGM tube (rotated, sealed)" );
		CheckRackHidden( _created[3], "Javelin tube (sealed)" );
		CheckRack( _created[4], "HVAR quad rail", true );
	}

	void CheckRack( GameObject root, string label, bool expectCentered )
	{
		Vector3 rackMin = new Vector3( 1e9f, 1e9f, 1e9f );
		Vector3 rackMax = new Vector3( -1e9f, -1e9f, -1e9f );
		Vector3 tubeMin = new Vector3( 1e9f, 1e9f, 1e9f );
		Vector3 tubeMax = new Vector3( -1e9f, -1e9f, -1e9f );
		int rackCount = 0;
		int tubeCount = 0;
		// Rack models may be skinned (SkinnedModelRenderer); tube missiles are flat.
		foreach ( ModelRenderer r in root.GetComponentsInChildren<ModelRenderer>( true ) )
		{
			if ( r == null || !r.IsValid() || !r.Enabled ) continue;
			if ( IsTubeRenderer( r ) ) { tubeCount++; Accumulate( r, ref tubeMin, ref tubeMax ); }
			else { rackCount++; Accumulate( r, ref rackMin, ref rackMax ); }
		}
		foreach ( SkinnedModelRenderer r in root.GetComponentsInChildren<SkinnedModelRenderer>( true ) )
		{
			if ( r == null || !r.IsValid() || !r.Enabled ) continue;
			if ( IsTubeRenderer( r ) ) { tubeCount++; Accumulate( r, ref tubeMin, ref tubeMax ); }
			else { rackCount++; Accumulate( r, ref rackMin, ref rackMax ); }
		}
		Log.Info( $"[AceTubeVisualProbe] {label}: rackRenderers={rackCount} tubeRenderers={tubeCount} rackMin={rackMin} rackMax={rackMax} tubeMin={tubeMin} tubeMax={tubeMax}" );
		Check( rackCount > 0, $"{label}: rack model renderer present" );
		Check( tubeCount > 0, $"{label}: tube missile visual present" );
		if ( rackCount == 0 || tubeCount == 0 ) return;

		Vector3 rackCenter = (rackMin + rackMax) * 0.5f;
		Vector3 tubeCenter = (tubeMin + tubeMax) * 0.5f;
		if ( expectCentered )
		{
			float latErr = Math.Abs( tubeCenter.y - rackCenter.y );
			float vertErr = Math.Abs( tubeCenter.z - rackCenter.z );
			Check( latErr < 10f, $"{label}: missile laterally centered on rail (err={latErr:0.#}in)" );
			Check( vertErr < 14f, $"{label}: missile vertically centered on rail (err={vertErr:0.#}in)" );
		}
		else
		{
			float frontOverhang = tubeMax.x - rackMax.x;
			float rearOverhang = rackMin.x - tubeMin.x;
			Check( frontOverhang <= 8f, $"{label}: rockets tucked (front overhang={frontOverhang:0.#}in)" );
			Check( rearOverhang <= 8f, $"{label}: rockets tucked (rear overhang={rearOverhang:0.#}in)" );
		}
	}

	/// <summary>Envelope check: tube missile bounds must stay inside the rack bounds
	/// laterally/vertically (fins breaching the launcher tube show up here).</summary>
	void CheckRackEnvelope( GameObject root, string label )
	{
		Vector3 rackMin = new Vector3( 1e9f, 1e9f, 1e9f );
		Vector3 rackMax = new Vector3( -1e9f, -1e9f, -1e9f );
		Vector3 tubeMin = new Vector3( 1e9f, 1e9f, 1e9f );
		Vector3 tubeMax = new Vector3( -1e9f, -1e9f, -1e9f );
		int rackCount = 0;
		int tubeCount = 0;
		foreach ( ModelRenderer r in root.GetComponentsInChildren<ModelRenderer>( true ) )
		{
			if ( r == null || !r.IsValid() || !r.Enabled ) continue;
			if ( IsTubeRenderer( r ) ) { tubeCount++; Accumulate( r, ref tubeMin, ref tubeMax ); }
			else { rackCount++; Accumulate( r, ref rackMin, ref rackMax ); }
		}
		foreach ( SkinnedModelRenderer r in root.GetComponentsInChildren<SkinnedModelRenderer>( true ) )
		{
			if ( r == null || !r.IsValid() || !r.Enabled ) continue;
			if ( IsTubeRenderer( r ) ) { tubeCount++; Accumulate( r, ref tubeMin, ref tubeMax ); }
			else { rackCount++; Accumulate( r, ref rackMin, ref rackMax ); }
		}
		Log.Info( $"[AceTubeVisualProbe] {label}: rackRenderers={rackCount} tubeRenderers={tubeCount} rackMin={rackMin} rackMax={rackMax} tubeMin={tubeMin} tubeMax={tubeMax}" );
		Check( rackCount > 0, $"{label}: rack model renderer present" );
		Check( tubeCount > 0, $"{label}: tube missile visual present" );
		if ( rackCount == 0 || tubeCount == 0 ) return;
		float latOver = Math.Max( rackMin.y - tubeMin.y, tubeMax.y - rackMax.y );
		float vertOver = Math.Max( rackMin.z - tubeMin.z, tubeMax.z - rackMax.z );
		Check( latOver <= 1f, $"{label}: no lateral fin breach (over={latOver:0.#}in)" );
		Check( vertOver <= 1f, $"{label}: no vertical fin breach (over={vertOver:0.#}in)" );
	}

	/// <summary>Sealed-tube racks (hidemissile) show the launcher only: rack
	/// renderers present, zero tube-missile renderers enabled.</summary>
	void CheckRackHidden( GameObject root, string label )
	{
		int rackCount = 0;
		int tubeCount = 0;
		foreach ( ModelRenderer r in root.GetComponentsInChildren<ModelRenderer>( true ) )
		{
			if ( r == null || !r.IsValid() || !r.Enabled ) continue;
			if ( IsTubeRenderer( r ) ) tubeCount++;
			else rackCount++;
		}
		foreach ( SkinnedModelRenderer r in root.GetComponentsInChildren<SkinnedModelRenderer>( true ) )
		{
			if ( r == null || !r.IsValid() || !r.Enabled ) continue;
			if ( IsTubeRenderer( r ) ) tubeCount++;
			else rackCount++;
		}
		Log.Info( $"[AceTubeVisualProbe] {label}: rackRenderers={rackCount} tubeRenderers={tubeCount}" );
		Check( rackCount > 0, $"{label}: rack model renderer present" );
		Check( tubeCount == 0, $"{label}: mounted round hidden inside sealed tube" );
	}

	/// <summary>Center-offset check in the rack's own basis (valid at any rotation):
	/// tube missile center must sit on the rack center along forward/right/up.</summary>
	void CheckRackRotated( GameObject root, string label )
	{
		Vector3 rackMin = new Vector3( 1e9f, 1e9f, 1e9f );
		Vector3 rackMax = new Vector3( -1e9f, -1e9f, -1e9f );
		Vector3 tubeMin = new Vector3( 1e9f, 1e9f, 1e9f );
		Vector3 tubeMax = new Vector3( -1e9f, -1e9f, -1e9f );
		int rackCount = 0;
		int tubeCount = 0;
		foreach ( ModelRenderer r in root.GetComponentsInChildren<ModelRenderer>( true ) )
		{
			if ( r == null || !r.IsValid() || !r.Enabled ) continue;
			if ( IsTubeRenderer( r ) ) { tubeCount++; Accumulate( r, ref tubeMin, ref tubeMax ); }
			else { rackCount++; Accumulate( r, ref rackMin, ref rackMax ); }
		}
		foreach ( SkinnedModelRenderer r in root.GetComponentsInChildren<SkinnedModelRenderer>( true ) )
		{
			if ( r == null || !r.IsValid() || !r.Enabled ) continue;
			if ( IsTubeRenderer( r ) ) { tubeCount++; Accumulate( r, ref tubeMin, ref tubeMax ); }
			else { rackCount++; Accumulate( r, ref rackMin, ref rackMax ); }
		}
		Log.Info( $"[AceTubeVisualProbe] {label}: rackRenderers={rackCount} tubeRenderers={tubeCount} rackMin={rackMin} rackMax={rackMax} tubeMin={tubeMin} tubeMax={tubeMax}" );
		Check( rackCount > 0, $"{label}: rack model renderer present" );
		Check( tubeCount > 0, $"{label}: tube missile visual present" );
		if ( rackCount == 0 || tubeCount == 0 ) return;
		Vector3 rackCenter = (rackMin + rackMax) * 0.5f;
		Vector3 tubeCenter = (tubeMin + tubeMax) * 0.5f;
		Vector3 rel = tubeCenter - rackCenter;
		float fwdErr = Math.Abs( rel.Dot( root.WorldRotation.Forward ) );
		float latErr = Math.Abs( rel.Dot( root.WorldRotation.Right ) );
		float vertErr = Math.Abs( rel.Dot( root.WorldRotation.Up ) );
		Check( fwdErr <= 8f, $"{label}: missile centered along tube axis (fwd err={fwdErr:0.#}in)" );
		Check( latErr <= 10f, $"{label}: missile laterally centered (err={latErr:0.#}in)" );
		Check( vertErr <= 14f, $"{label}: missile vertically centered (err={vertErr:0.#}in)" );
	}
}
