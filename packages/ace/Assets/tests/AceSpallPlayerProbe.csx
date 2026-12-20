using System;
using System.Collections.Generic;

/// <summary>
/// Play-mode probe: spall fragments from a penetrating AP round must damage the
/// local player standing behind the plate (the shooter fired remotely, so the
/// player is on the far side of the plate and also the shot attacker). Pre-fix,
/// SpawnSpall excluded Players outright and the fragment traces inherited the
/// shooter ignore, so spall dealt zero damage to players. Layout is built from
/// the live eye transform each shot: gun -> 25mm plate (120in ahead of the eye)
/// -> player eye. Up to 3 shots (spall cone is wide); seeded spall RNG.
/// </summary>
public sealed class AceSpallPlayerProbe : Component
{
	const string Marker = "AceSpallPlayerProbe";
	const int MaxShots = 3;

	AceGun _gun;
	GameObject _gunGo;
	GameObject _plateGo;
	AceArmor _plate;
	Player _player;
	float _healthBefore;
	float _armourBefore;
	int _shots;
	readonly List<GameObject> _created = new List<GameObject>();
	readonly List<string> _failures = new List<string>();
	TimeSince _since;
	int _phase = -1;
	bool _ready;

	protected override void OnStart()
	{
		if ( !Game.IsPlaying ) return;
		if ( !Networking.IsHost ) { AceLog.Info( $"{Marker}: skipped (not host)" ); _phase = 99; return; }
		_phase = 0;
		_since = 0f;
		AceLog.Info( $"{Marker}: begin (host)" );
	}

	protected override void OnUpdate()
	{
		if ( _phase < 0 || _phase > 90 ) return;
		_since += Time.Delta;
		if ( _phase == 0 )
		{
			if ( _since < 0.3f ) return;
			_since = 0f;
			Setup();
			return;
		}
		if ( _phase == 1 )
		{
			if ( _gun != null && _gun.LastResolvedShot != null && _gun.LastResolvedShot != _lastSeen ) { AfterShot(); return; }
			if ( _since > 6f ) { Check( false, "spall shot did not resolve" ); Finish(); }
			return;
		}
	}

	void Setup()
	{
		_player = Player.FindLocalPlayer();
		if ( _player == null || !_player.IsValid() )
		{
			AceLog.Info( $"{Marker}: waiting for local player" );
			return;
		}
		_healthBefore = _player.Health;
		_armourBefore = _player.Armour;
		Vector3 eye = _player.EyeTransform.Position;
		Vector3 fwd = _player.EyeTransform.Forward;
		if ( fwd.LengthSquared < 0.0001f ) fwd = Vector3.Forward;
		fwd = fwd.Normal;

		Vector3 platePos = eye + fwd * 120f;
		Vector3 gunPos = eye + fwd * 700f;
		_shotDir = ( eye - gunPos ).Normal;
		_eyePos = eye;

		_plateGo = CreateBox( "SpallPlayerPlate", platePos, new Vector3( 2f, 200f, 200f ), Rotation.LookAt( _shotDir ), true );
		_plate = _plateGo != null ? _plateGo.GetComponent<AceArmor>() : null;
		if ( _plate != null )
		{
			_plate.MaterialId = "RHA";
			string err = "";
			if ( !AceArmorActions.ApplyArmorWithThickness( _plate, "RHA", 0f, 25f, Connection.Local, out err ) )
				AceLog.Warning( $"{Marker}: plate armor apply failed: {err}" );
			AceLog.Info( $"{Marker}: setup eye={eye} fwd={fwd} plateArmour={_plate.ArmourMm:0.#}mm plateHealth={_plate.Health:0.#} playerHealth={_healthBefore:0.#} playerArmour={_armourBefore:0.#}" );
		}

		_gunGo = Scene.CreateObject( true );
		if ( _gunGo == null ) { Check( false, "could not create gun" ); Finish(); return; }
		_gunGo.Name = "SpallPlayerGun";
		_gunGo.WorldPosition = gunPos;
		_created.Add( _gunGo );
		_gun = _gunGo.AddComponent<AceGun>();
		if ( _gun == null ) { Check( false, "could not add AceGun" ); Finish(); return; }
		var loadout = new AceAmmoLoadout();
		loadout.PropLengthCm = 53.6f;
		loadout.ProjLengthCm = 104.4f;
		loadout.TracerEnabled = true;
		_gun.GunId = "203mmHW";
		_gun.RoundType = "AP";
		_gun.AmmoCount = 9;
		_gun.MaxAmmo = 9;
		_gun.FireIntervalSeconds = 0f;
		_gun.ReloadSeconds = 0f;
		_gun.VisualFxEnabled = false;
		_gun.HeatEnabled = false;
		_gun.ProjectileTravel = true;
		_gun.FlightMode = true;
		_gun.FlightStepSeconds = 0.002f;
		_gun.FlightMaxSubsteps = 20000;
		_gun.FlightGravityInPerSec2 = 600f;
		_gun.RangeInches = 20000f;
		_gun.TracerEnabled = true;
		_gun.DebugDraw = false;
		_gun.MaxImpacts = 64;
		_gun.PhysicalShells = true;
		_gun.ApplyLoadout( loadout );

		AceCombatSystem combat = Scene != null ? Scene.GetSystem<AceCombatSystem>() : null;
		if ( combat != null ) combat.SetSpallSeed( 20261219 );
		_ready = true;
		_phase = 1;
		_since = 0f;
		Fire();
	}

	Vector3 _eyePos;
	Vector3 _shotDir = Vector3.Backward;

	AceGunFireResult _lastSeen;

	void Fire()
	{
		_shots++;
		_lastSeen = _gun.LastResolvedShot;
		AceCombatSystem combat = Scene != null ? Scene.GetSystem<AceCombatSystem>() : null;
		if ( combat != null ) combat.SetScriptedRolls( new double[] { 0.0, 0.0, 0.99, 0.0 } );
		Vector3 gunPos = _gunGo.WorldPosition;
		AceGunFireResult result = null;
		string error = "";
		bool fired = _gun.TryFireFrom( gunPos, _shotDir, out result, out error );
		Check( fired, "spall probe shot should fire: " + error );
		AceLog.Info( $"{Marker}: shot {_shots} fired={fired} err='{error}' outcome={( result != null ? result.Outcome : "null" )}" );
		_since = 0f;
	}

	void AfterShot()
	{
		AceGunFireResult res = _gun.LastResolvedShot;
		float healthNow = _player != null && _player.IsValid() ? _player.Health : 0f;
		float armourNow = _player != null && _player.IsValid() ? _player.Armour : 0f;
		string note = "";
		if ( res.Impacts.Count > 0 && res.Impacts[0] != null ) note = res.Impacts[0].Note;
		AceLog.Info( $"{Marker}: shot {_shots} resolved outcome='{res.Outcome}' impacts={res.Impacts.Count} spallNote='{note}' playerHealth {_healthBefore:0.#}->{healthNow:0.#} playerArmour {_armourBefore:0.#}->{armourNow:0.#}" );
		bool damaged = healthNow < _healthBefore - 0.001f || armourNow < _armourBefore - 0.001f;
		Check( res.Impacts.Count >= 1, "shot must penetrate the plate and record an impact" );
		if ( damaged )
		{
			AceLog.Info( $"{Marker}: PASS (spall damaged the player behind the plate on shot {_shots})" );
			RestorePlayer();
			FinishInternal( true );
			return;
		}
		if ( _shots >= MaxShots )
		{
			Check( false, "spall dealt no damage after " + MaxShots + " penetrating shots" );
			RestorePlayer();
			FinishInternal( false );
			return;
		}
		Fire();
	}

	void RestorePlayer()
	{
		try
		{
			if ( _player != null && _player.IsValid() )
			{
				_player.Health = _healthBefore;
				_player.Armour = _armourBefore;
			}
		}
		catch { }
	}

	GameObject CreateBox( string name, Vector3 pos, Vector3 size, Rotation rot, bool withArmor )
	{
		GameObject go = Scene.CreateObject( true );
		if ( go == null ) return null;
		go.Name = name;
		go.WorldPosition = pos;
		go.WorldRotation = rot;
		_created.Add( go );
		Vector3 cube = Model.Cube.Bounds.Size;
		if ( cube.x <= 0.0001f ) cube = Vector3.One;
		var renderer = go.AddComponent<ModelRenderer>();
		if ( renderer != null ) renderer.Model = Model.Cube;
		go.WorldScale = new Vector3( size.x / cube.x, size.y / cube.y, size.z / cube.z );
		var collider = go.AddComponent<BoxCollider>();
		if ( collider != null ) { collider.Scale = cube; collider.Center = Vector3.Zero; }
		var body = go.AddComponent<Rigidbody>();
		if ( body != null )
		{
			body.MotionEnabled = false;
			body.Gravity = false;
			body.MassOverride = 2000f;
		}
		if ( withArmor ) go.AddComponent<AceArmor>();
		return go;
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		_failures.Add( failure );
		AceLog.Warning( $"{Marker}: FAIL " + failure );
	}

	void FinishInternal( bool shotOk )
	{
		if ( _phase == 96 ) return;
		_phase = 96;
		if ( _failures.Count == 0 && shotOk )
			AceLog.Info( $"{Marker}: PASS (spall damages player behind penetrated plate)" );
		else
			AceLog.Error( $"{Marker}: FAILED ({_failures.Count} check(s))" );
		for ( int i = 0; i < _created.Count; i++ )
			if ( _created[i] != null && _created[i].IsValid() ) _created[i].Destroy();
		_created.Clear();
	}

	void Finish()
	{
		FinishInternal( false );
	}
}
