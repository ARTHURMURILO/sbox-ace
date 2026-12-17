// Play-mode probe for task-52 (kill debris + ceramic shatter). Add
// AceDebrisProbe to a GameObject, play, filter console for AceDebrisProbe /
// AceDebris / shatter. AP kill of a weakened plate spawns physical chunks with
// forward velocity inheritance; chunks fade out after lifetime; direct huge-
// energy hit on ceramic triggers the shatter path. Lane z=4000. OnUpdate only.
using System;
using System.Collections.Generic;

public sealed class AceDebrisProbe : Component
{
	float _since = 0f;
	bool _initialized;
	int _phase;
	int _failures;
	int _pollTicks;

	AceGun _gun;
	AceArmor _plate;
	AceArmor _ceramic;
	readonly List<GameObject> _created = new List<GameObject>();

	void Initialize()
	{
		_initialized = true;
		_phase = 0;
		Log.Info( "[AceDebrisProbe] begin (kill debris + shatter)" );
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying || _phase >= 90 ) return;
		if ( !_initialized ) { Initialize(); return; }
		_since += Time.Delta;
		if ( _since < 0.3f ) return;
		_since = 0f;

		try
		{
			RunPhase();
		}
		catch ( Exception ex )
		{
			ProbeFail( "exception in phase " + _phase + ": " + ex.Message );
			Finish();
		}
	}

	void RunPhase()
	{
		switch ( _phase )
		{
			case 0: Setup(); break;
			case 1: KillPlate(); break;
			case 2: PollCleanup(); break;
			case 3: CeramicShatter(); break;
			case 4: CleanupAndFinish(); break;
		}
	}

	void Setup()
	{
		var gunGo = Scene.CreateObject( true );
		if ( gunGo == null ) { ProbeFail( "could not create gun object" ); Finish(); return; }
		gunGo.Name = "ACEDebrisGun";
		gunGo.WorldPosition = new Vector3( 0f, 0f, 4000f );
		_created.Add( gunGo );

		_gun = gunGo.AddComponent<AceGun>();
		if ( _gun == null ) { ProbeFail( "could not add AceGun" ); Finish(); return; }
		_gun.GunId = "100mmC";
		_gun.RoundType = "AP";
		_gun.PropLengthCm = 30f;
		_gun.ProjLengthCm = 60f;
		_gun.AmmoCount = 99;
		_gun.FireIntervalSeconds = 0f;
		_gun.DebugDraw = false;

		_plate = CreatePlate( "ACEDebrisPlate", new Vector3( 600f, 0f, 4000f ), new Vector3( 5f, 200f, 200f ), "RHA" );
		_ceramic = CreatePlate( "ACEDebrisCeramic", new Vector3( 600f, 900f, 4000f ), new Vector3( 5f, 200f, 200f ), "Cer" );
		if ( _plate == null || _ceramic == null ) { ProbeFail( "could not create plates" ); Finish(); return; }

		// Weaken both plates: a single damaging hit kills and spawns debris.
		_plate.Health = 1.0;
		_ceramic.Health = 1.0;

		ProbePass( "setup gun + weakened RHA/ceramic plates" );
		_phase = 1;
	}

	void KillPlate()
	{
		bool fired = _gun.TryFireFrom( new Vector3( 0f, 0f, 4000f ), new Vector3( 1f, 0f, 0f ), out AceGunFireResult result, out string error );
		Check( fired, "kill shot failed: " + error );
		Check( _plate.IsDestroyed, "plate should be destroyed by the AP hit" );

		int chunks = CountChunks();
		Check( chunks >= 2, $"debris chunks spawned={chunks}, expected >=2" );

		float maxForwardVel = 0f;
		foreach ( AceDebrisChunk chunk in Scene.GetAllComponents<AceDebrisChunk>() )
		{
			if ( chunk == null || !chunk.GameObject.IsValid() ) continue;
			chunk.LifetimeSeconds = 2f; // shorten for probe cleanup timing
			Rigidbody body = chunk.GameObject.GetComponent<Rigidbody>();
			if ( body != null && body.PhysicsBody.IsValid() )
				maxForwardVel = Math.Max( maxForwardVel, body.PhysicsBody.Velocity.x );
		}
		Check( maxForwardVel > 20f, $"chunk velocity should inherit forward burst (max vx={maxForwardVel:0.#} in/s)" );

		var renderer = _plate.GameObject.GetComponent<ModelRenderer>();
		Check( renderer == null || !renderer.Enabled, "killed plate renderer should be hidden (debris carries the visual)" );

		Log.Info( $"[AceDebrisProbe] kill: chunks={chunks} maxForwardVel={maxForwardVel:0.#}in/s outcome={result.Outcome}" );
		if ( chunks >= 2 && maxForwardVel > 20f )
			ProbePass( "kill spawned debris chunks with forward velocity inheritance" );
		_phase = 2;
	}

	void PollCleanup()
	{
		_pollTicks++;
		int chunks = CountChunks();
		if ( chunks > 0 )
		{
			if ( _pollTicks > 20 )
			{
				ProbeFail( $"debris chunks did not clean up within 6s (remaining={chunks})" );
				_phase = 3;
			}
			return;
		}

		ProbePass( "debris chunks faded/cleaned up after lifetime" );
		_phase = 3;
	}

	void CeramicShatter()
	{
		AceDamageRoundImpactInput input = new AceDamageRoundImpactInput();
		input.PenArea = 78.5;
		input.AngleDegrees = 0.0;
		input.RoundType = "AP";
		input.Energy = AceDamageMath.Kinetic( 60000.0, 37.0, 999999.0 );
		input.SpeedInchesPerSecond = 60000.0;
		input.BulletCaliber = 10.0;
		input.BulletHasRicochetAngle = true;
		input.BulletRicochetAngle = 70.0;
		input.BulletHasLimitVelocity = true;
		input.BulletLimitVelocityMps = 999999.0;
		input.BulletShovePower = 1.0;
		_ceramic.LastHitDirection = new Vector3( 1f, 0f, 0f );

		bool applied = _ceramic.ApplyRoundImpact( input, out AceArmorHitResult result );
		Check( applied, "ceramic direct hit rejected: " + result.Failure );
		Check( result.ShatterSound, "ceramic full penetration should flag ShatterSound" );
		Check( _ceramic.IsDestroyed, "ceramic plate should be destroyed (health was 1)" );
		int chunks = CountChunks();
		Log.Info( $"[AceDebrisProbe] ceramic: applied={applied} shatter={result.ShatterSound} destroyed={_ceramic.IsDestroyed} chunksNow={chunks}" );
		Check( chunks >= 2, $"ceramic kill should also spawn debris chunks (count={chunks})" );
		if ( result.ShatterSound && _ceramic.IsDestroyed )
			ProbePass( "ceramic shatter path triggered (sound attempt logged; see ACE log line)" );
		_phase = 4;
	}

	void CleanupAndFinish()
	{
		foreach ( AceDebrisChunk chunk in Scene.GetAllComponents<AceDebrisChunk>() )
		{
			if ( chunk != null && chunk.GameObject.IsValid() && chunk.GameObject.Name.StartsWith( "ACE_Debris" ) )
				chunk.GameObject.Destroy();
		}
		foreach ( GameObject go in _created )
		{
			if ( go != null && go.IsValid() ) go.Destroy();
		}
		_created.Clear();
		Finish();
	}

	int CountChunks()
	{
		int count = 0;
		foreach ( AceDebrisChunk chunk in Scene.GetAllComponents<AceDebrisChunk>() )
		{
			if ( chunk != null && chunk.GameObject.IsValid() && chunk.GameObject.Name.StartsWith( "ACE_Debris" ) )
				count++;
		}
		return count;
	}

	AceArmor CreatePlate( string name, Vector3 pos, Vector3 size, string materialId )
	{
		var go = Scene.CreateObject( true );
		if ( go == null ) return null;
		go.Name = name;
		go.WorldPosition = pos;
		_created.Add( go );

		double area = (size.x * size.y + size.x * size.z + size.y * size.z) * 6.45;

		var renderer = go.AddComponent<ModelRenderer>();
		Vector3 cubeSize = Model.Cube.Bounds.Size;
		if ( cubeSize.x > 0f && cubeSize.y > 0f && cubeSize.z > 0f )
		{
			go.WorldScale = new Vector3( size.x / cubeSize.x, size.y / cubeSize.y, size.z / cubeSize.z );
			if ( renderer != null ) renderer.Model = Model.Cube;
		}

		var collider = go.AddComponent<BoxCollider>();
		collider.Scale = cubeSize.x > 0f ? cubeSize : size;
		collider.Center = Vector3.Zero;

		var body = go.AddComponent<Rigidbody>();
		body.MotionEnabled = false;
		body.Gravity = false;
		body.MassOverride = (float)(50.0 * area * 0.78 / 1000.0);

		AceArmor armor = go.AddComponent<AceArmor>();
		if ( armor == null ) return null;
		armor.MaterialId = materialId;
		armor.RecalculateFromPhysics();
		return armor;
	}

	void Finish()
	{
		_phase = 90;
		if ( _failures == 0 )
			Log.Info( "[AceDebrisProbe] PASS (kill debris chunks + velocity inheritance, lifetime cleanup, ceramic shatter, cleanup)" );
		else
			Log.Error( $"[AceDebrisProbe] FAIL ({_failures} failed check(s))" );
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		ProbeFail( failure );
	}

	void ProbePass( string message )
	{
		Log.Info( "[AceDebrisProbe] PASS " + message );
	}

	void ProbeFail( string message )
	{
		_failures++;
		Log.Warning( "[AceDebrisProbe] FAIL " + message );
	}
}
