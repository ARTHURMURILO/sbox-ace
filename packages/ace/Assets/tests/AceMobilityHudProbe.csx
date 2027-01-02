using System;
using System.Collections.Generic;
using Sandbox.UI;

/// <summary>
/// Live check for the ACE HUD mobility aim cards (engine / gearbox / fuel tank). Spawns each
/// ACE mobility prop in front of the local player, points the view at it, waits for the HUD
/// dwell, then reads the AceHudPanel label texts and verifies the card shows the expected
/// identity and readouts. Logs "[MobHud]" and ends PASS/FAILED; cleans up its props.
/// Run with: tools/dev/probe-run packages/ace --probe AceMobilityHudProbe --until '\[MobHud\] (PASS|FAILED)'.
/// </summary>
public sealed class AceMobilityHudProbe : Component
{
	Connection _owner;
	GameObject _root;
	BoxCollider _collider;
	int _phase;
	int _kindIndex;
	int _tries;
	int _aimHits;
	TimeSince _since = 0f;
	readonly List<string> _failures = new List<string>();

	static readonly string[] Kinds = { "engine", "gearbox", "tank" };

	protected override void OnStart()
	{
		if ( !Game.IsPlaying ) return;
		if ( !Networking.IsHost )
		{
			Log.Info( "[MobHud] not the host; this probe runs on the host only." );
			_phase = 99;
			return;
		}
		_owner = Connection.Local;
		_phase = 0;
		_kindIndex = 0;
		_tries = 0;
		_aimHits = 0;
		_since = 0f;
		Log.Info( "[MobHud] begin (engine, gearbox, fuel tank aim cards)" );
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying || _phase < 0 || _phase > 90 ) return;
		Player player = Player.FindLocalPlayer();
		if ( player == null || !player.IsValid() ) return;

		if ( _phase == 0 )
		{
			if ( _kindIndex >= Kinds.Length )
			{
				Finish();
				_phase = 2;
				return;
			}
			SpawnTarget( player, Kinds[_kindIndex] );
			if ( _root == null ) { Finish(); _phase = 2; return; }
			_phase = 1;
			_tries = 0;
			_aimHits = 0;
			_since = 0f;
			return;
		}

		if ( _phase == 1 )
		{
			_tries++;
			if ( _root == null || !_root.IsValid() ) { Fail( Kinds[_kindIndex] + ": target disappeared before verify" ); NextKind(); return; }

			Vector3 eye = player.EyeTransform.Position;
			Vector3 target = _collider != null ? _root.WorldTransform.PointToWorld( _collider.Center ) : _root.WorldPosition;
			Vector3 want = ( target - eye ).Normal;
			if ( want.LengthSquared > 0.001f )
			{
				Rotation look = Rotation.LookAt( want );
				player.Controller.EyeAngles = look.Angles();
			}

			Ray ray = player.EyeTransform.ForwardRay;
			SceneTraceResult hit = Scene.Trace.Ray( ray, 1000f ).UseHitPosition( true ).IgnoreGameObjectHierarchy( player.GameObject ).Run();
			bool hitTarget = hit.Hit && hit.GameObject != null && hit.GameObject.IsValid() && ( hit.GameObject == _root || hit.GameObject.Root == _root );
			if ( hitTarget ) _aimHits++;
			else _aimHits = 0;

			if ( _aimHits >= 4 && _since >= 0.7f )
			{
				VerifyHud( Kinds[_kindIndex] );
				NextKind();
				return;
			}
			if ( _tries > 300 )
			{
				Fail( Kinds[_kindIndex] + ": aim trace never settled (hits=" + _aimHits + ", lastHit=" + ( hit.Hit && hit.GameObject != null ? hit.GameObject.Name : "none" ) + ")" );
				NextKind();
			}
		}
	}

	void SpawnTarget( Player player, string kind )
	{
		Vector3 eye = player.EyeTransform.Position;
		Vector3 lookDir = player.EyeTransform.Forward;
		if ( lookDir.LengthSquared < 0.001f ) lookDir = Vector3.Forward;
		lookDir = lookDir.Normal;
		Vector3 spot = eye + lookDir * 175f;

		GameObject root = AceSpawner.NewRoot( "ProbeRun_MobHud_" + kind, spot, Rotation.Identity );
		if ( root == null ) { Fail( kind + ": NewRoot returned null" ); return; }
		_root = root;
		var renderer = root.AddComponent<ModelRenderer>();
		if ( renderer != null ) renderer.Model = Model.Cube;
		_collider = root.AddComponent<BoxCollider>();
		if ( _collider != null ) _collider.Scale = new Vector3( 40f, 40f, 40f );
		var body = root.AddComponent<Rigidbody>();
		if ( body != null ) { body.MotionEnabled = false; body.Gravity = false; body.MassOverride = 100f; }

		AceSpawnResult res = null;
		if ( kind == "engine" )
		{
			res = AceSpawner.SpawnEngineProp( root, "3.2-B4", _owner );
			if ( res != null && res.Success )
			{
				var engine = root.GetComponent<AceEngineComponent>();
				if ( engine != null )
				{
					engine.Throttle = 0.42f;
					engine.EngineHeatC = 67.0;
					engine.HasFuel = true;
					engine.Running = true;
				}
			}
		}
		else if ( kind == "gearbox" )
		{
			res = AceSpawner.SpawnGearboxProp( root, "4Gear-L-S", _owner );
			if ( res != null && res.Success )
			{
				var box = root.GetComponent<AceGearboxComponent>();
				if ( box != null )
				{
					box.Gear = 3;
					box.GearRatio = 0.3;
					box.InputRpm = 1500.0;
					box.RequestedTorque = 220.0;
					box.InGear = true;
				}
			}
		}
		else
		{
			res = AceSpawner.SpawnFuelTankProp( root, 40f, 30f, 30f, "Petrol", _owner );
			if ( res != null && res.Success )
			{
				var tank = root.GetComponent<AceFuelTankComponent>();
				if ( tank != null )
				{
					tank.EnsureInitialized();
					tank.FuelL = tank.CapacityL * 0.75f;
				}
			}
		}

		if ( res == null || !res.Success )
		{
			Fail( kind + ": spawn failed: " + ( res != null ? res.FailureReason : "null result" ) );
			DestroyTarget();
			return;
		}
		Log.Info( "[MobHud] spawned " + kind + " at " + spot + " (root=" + root.Name + ")" );
	}

	void NextKind()
	{
		DestroyTarget();
		_kindIndex++;
		_phase = 0;
		_aimHits = 0;
		_tries = 0;
		_since = 0f;
	}

	void DestroyTarget()
	{
		if ( _root != null && _root.IsValid() ) _root.Destroy();
		_root = null;
		_collider = null;
	}

	AceHudPanel FindHud()
	{
		foreach ( ScreenPanel screen in Scene.GetAllComponents<ScreenPanel>() )
		{
			if ( screen == null || !screen.IsValid() ) continue;
			Panel root = screen.GetPanel();
			AceHudPanel found = FindHudIn( root );
			if ( found != null ) return found;
		}
		return null;
	}

	static AceHudPanel FindHudIn( Panel panel )
	{
		if ( panel == null ) return null;
		AceHudPanel hud = panel as AceHudPanel;
		if ( hud != null ) return hud;
		foreach ( Panel child in panel.Children )
		{
			AceHudPanel found = FindHudIn( child );
			if ( found != null ) return found;
		}
		return null;
	}

	static void CollectLabels( Panel panel, List<string> texts )
	{
		if ( panel == null ) return;
		Label label = panel as Label;
		if ( label != null && !string.IsNullOrEmpty( label.Text ) ) texts.Add( label.Text );
		foreach ( Panel child in panel.Children ) CollectLabels( child, texts );
	}

	static bool HasText( List<string> texts, string expected )
	{
		for ( int i = 0; i < texts.Count; i++ )
			if ( texts[i] == expected ) return true;
		return false;
	}

	static bool HasFragment( List<string> texts, string fragment )
	{
		for ( int i = 0; i < texts.Count; i++ )
			if ( texts[i] != null && texts[i].Contains( fragment ) ) return true;
		return false;
	}

	void VerifyHud( string kind )
	{
		AceHudPanel hud = FindHud();
		if ( hud == null ) { Fail( kind + ": AceHudPanel not found" ); return; }
		var texts = new List<string>();
		CollectLabels( hud, texts );
		string prefix = kind + ": ";
		int before = _failures.Count;

		if ( kind == "engine" )
		{
			Check( HasText( texts, "3.2L Flat 4 Petrol" ), prefix + "engine title missing" );
			Check( HasText( texts, "Petrol" ), prefix + "engine fuel-type pill missing" );
			Check( !HasFragment( texts, "3.2-B4" ), prefix + "engine id should be dropped from the trimmed sub line" );
			Check( HasFragment( texts, "heat " ), prefix + "engine heat missing from sub line" );
			Check( HasFragment( texts, " · hp " ), prefix + "engine health missing from sub line" );
			Check( HasFragment( texts, "0 tank · 0 gearbox" ), prefix + "engine link counts missing from sub line" );
			Check( !HasFragment( texts, "idle" ), prefix + "old idle pill should be replaced by the fuel type" );
			Check( HasText( texts, "RPM" ), prefix + "engine RPM unit missing" );
			Check( HasText( texts, "Torque" ) && HasText( texts, "Power" ) && HasText( texts, "Fuel use" ), prefix + "engine stats missing (Torque/Power/Fuel use)" );
			Check( HasText( texts, "Throttle" ), prefix + "engine throttle gauge label missing" );
		}
		else if ( kind == "gearbox" )
		{
			Check( HasText( texts, "4-Speed, Inline, Small" ), prefix + "gearbox title missing" );
			Check( !HasFragment( texts, "4Gear-L-S" ), prefix + "gearbox id should be dropped from the trimmed sub line" );
			Check( HasFragment( texts, "Manual · 0 engine · 0 output · hp " ), prefix + "gearbox mode/link/health sub line missing" );
			Check( HasText( texts, "input RPM" ), prefix + "gearbox input RPM unit missing" );
			Check( HasText( texts, "Gear" ) && HasText( texts, "Ratio" ) && HasText( texts, "Torque" ), prefix + "gearbox stats missing (Gear/Ratio/Torque)" );
			Check( HasText( texts, "Neutral" ) || HasText( texts, "Reverse" ) || HasFragment( texts, "Gear " ), prefix + "gearbox gear label missing" );
		}
		else if ( kind == "tank" )
		{
			Check( HasText( texts, "Petrol Fuel Tank" ), prefix + "fuel tank title missing" );
			Check( HasFragment( texts, "40 × 30 × 30 in · 0 engine" ), prefix + "tank dimensions/links missing from trimmed sub line" );
			Check( HasText( texts, "Fuel type" ) && HasText( texts, "Capacity" ) && HasText( texts, "Health" ), prefix + "tank stats missing" );
			Check( HasText( texts, "Fuel" ), prefix + "tank fuel gauge label missing" );
			Check( HasText( texts, "75%" ), prefix + "tank 75% fill readout missing" );
			Check( HasText( texts, "L" ), prefix + "tank litre unit missing" );
			var tank = _root != null && _root.IsValid() ? _root.GetComponent<AceFuelTankComponent>() : null;
			if ( tank != null )
			{
				string amount = tank.FuelL.ToString( "0.#" ) + " / " + tank.CapacityL.ToString( "0.#" );
				Check( HasText( texts, amount ), prefix + "tank amount '" + amount + "' missing" );
			}
		}

		if ( _failures.Count > before )
			Log.Info( "[MobHud] " + kind + " labels: [" + string.Join( " | ", texts ) + "]" );
		else
			Log.Info( "[MobHud] " + kind + " card ok" );
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		Fail( failure );
	}

	void Fail( string message )
	{
		_failures.Add( message );
		Log.Warning( "[MobHud] FAIL " + message );
	}

	void Finish()
	{
		DestroyTarget();
		if ( _failures.Count == 0 )
			Log.Info( "[MobHud] PASS (engine, gearbox and fuel tank aim cards show identity, state, units and live readouts)" );
		else
			Log.Error( "[MobHud] FAILED with " + _failures.Count + " failed check(s)" );
	}
}
