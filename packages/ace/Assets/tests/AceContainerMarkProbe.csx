using System;
using System.Collections.Generic;

/// <summary>
/// Play-mode probe for impact marks on a shipping container: applies 25mm Alum
/// armor to a warehouse container placed ahead of the local eye, fires a 203mm
/// AP through its near face, then inspects the entry mark prims (names/bounds)
/// and takes a screenshot (marks persist ~90s). Regression coverage for:
/// procedural kinetic base discs missing (hole vanished) and the engine-decal
/// "fried egg" on corrugated props. Enemy of cooked eggs everywhere.
/// </summary>
public sealed class AceContainerMarkProbe : Component
{
	const string Marker = "AceContainerMarkProbe";

	AceGun _gun;
	GameObject _contGo;
	GameObject _backGo;
	Vector3 _backFront;
	AceArmor _armor;
	Player _player;
	Vector3 _hitPos;
	Vector3 _hitNormal = Vector3.Backward;
	readonly List<GameObject> _created = new List<GameObject>();
	readonly List<string> _failures = new List<string>();
	TimeSince _since;
	int _phase = -1;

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
			if ( _since < 0.2f ) return;
			_since = 0f;
			Setup();
			return;
		}
		if ( _phase == 1 )
		{
			if ( _gun != null && _gun.LastResolvedShot != null ) { Inspect(); Finish(); return; }
			if ( _since > 8f ) { Check( false, "container shot did not resolve" ); Finish(); }
			return;
		}
	}

	void Setup()
	{
		_player = Player.FindLocalPlayer();
		if ( _player == null || !_player.IsValid() )
		{
			if ( _since > 4f ) { Check( false, "no local player" ); Finish(); }
			return;
		}
		Vector3 eye = _player.EyeTransform.Position;
		Vector3 fwd = _player.EyeTransform.Forward;
		if ( fwd.LengthSquared < 0.0001f ) fwd = Vector3.Forward;
		fwd = fwd.Normal;

		Model model = null;
		try { model = Model.Load( "models/sbox/warehouse/shipping_container/shipping_container_01.vmdl" ); } catch { model = null; }
		bool ok = model != null && model.IsValid() && !model.IsError;
		Vector3 size = new Vector3( 281f, 98f, 112f );
		Vector3 boundsCenter = new Vector3( 0f, 0f, 56f );

		_contGo = Scene.CreateObject( true );
		if ( _contGo == null ) { Check( false, "could not create container" ); Finish(); return; }
		_contGo.Name = "MarkProbeContainer";
		Vector3 contPos = eye + fwd * 500f;
		contPos.z = eye.z - boundsCenter.z + 8f;
		_contGo.WorldPosition = contPos;
		_created.Add( _contGo );
		if ( ok )
		{
			var renderer = _contGo.AddComponent<ModelRenderer>();
			if ( renderer != null ) renderer.Model = model;
			var collider = _contGo.AddComponent<ModelCollider>();
			if ( collider != null ) collider.Model = model;
			size = model.Bounds.Size;
			boundsCenter = model.Bounds.Center;
			AceLog.Info( $"{Marker}: container model ok size={size} boundsCenter={boundsCenter} at {contPos}" );
		}
		else
		{
			Vector3 cube = Model.Cube.Bounds.Size;
			if ( cube.x <= 0f ) cube = Vector3.One;
			var renderer = _contGo.AddComponent<ModelRenderer>();
			if ( renderer != null ) renderer.Model = Model.Cube;
			_contGo.WorldScale = new Vector3( size.x / cube.x, size.y / cube.y, size.z / cube.z );
			var collider = _contGo.AddComponent<BoxCollider>();
			if ( collider != null ) collider.Scale = cube;
			AceLog.Info( $"{Marker}: warehouse container model missing, using fallback box" );
		}
		var body = _contGo.AddComponent<Rigidbody>();
		if ( body != null )
		{
			body.MotionEnabled = false;
			body.Gravity = false;
			body.MassOverride = 2500f;
		}
		_armor = _contGo.AddComponent<AceArmor>();
		string err = "";
		bool applied = AceArmorActions.ApplyArmorWithThickness( _armor, "Alum", 0f, 25f, Connection.Local, out err );
		AceLog.Info( $"{Marker}: alum25 applied={applied} err='{err}' armour={( _armor != null ? _armor.ArmourMm : 0f ):0.#}mm health={( _armor != null ? _armor.Health : 0f ):0.#}" );

		// Back plate behind the container: spall exiting the far side should
		// leave plain default bullet holes on its front face.
		Vector3 backCenter = contPos + fwd * 450f;
		backCenter.z = contPos.z + boundsCenter.z;
		_backFront = backCenter - fwd * 1f;
		_backGo = Scene.CreateObject( true );
		if ( _backGo != null )
		{
			_backGo.Name = "MarkProbeBackPlate";
			_backGo.WorldPosition = backCenter;
			_backGo.WorldRotation = Rotation.LookAt( fwd );
			_created.Add( _backGo );
			Vector3 cube = Model.Cube.Bounds.Size;
			if ( cube.x <= 0f ) cube = Vector3.One;
			var backRenderer = _backGo.AddComponent<ModelRenderer>();
			if ( backRenderer != null ) backRenderer.Model = Model.Cube;
			_backGo.WorldScale = new Vector3( 2f / cube.x, 300f / cube.y, 300f / cube.z );
			var backCollider = _backGo.AddComponent<BoxCollider>();
			if ( backCollider != null ) backCollider.Scale = cube;
			var backBody = _backGo.AddComponent<Rigidbody>();
			if ( backBody != null )
			{
				backBody.MotionEnabled = false;
				backBody.Gravity = false;
				backBody.MassOverride = 2000f;
			}
			AceArmor backArmor = _backGo.AddComponent<AceArmor>();
			string backErr = "";
			bool backOk = AceArmorActions.ApplyArmorWithThickness( backArmor, "Alum", 0f, 25f, Connection.Local, out backErr );
			AceLog.Info( $"{Marker}: backplate applied={backOk} err='{backErr}' at {backCenter} front={_backFront}" );
		}

		Vector3 gunPos = eye + fwd * 150f;
		GameObject gunGo = Scene.CreateObject( true );
		if ( gunGo == null ) { Check( false, "could not create gun" ); Finish(); return; }
		gunGo.Name = "MarkProbeGun";
		gunGo.WorldPosition = gunPos;
		_created.Add( gunGo );
		_gun = gunGo.AddComponent<AceGun>();
		if ( _gun == null ) { Check( false, "could not add AceGun" ); Finish(); return; }
		var loadout = new AceAmmoLoadout();
		loadout.PropLengthCm = 53.6f;
		loadout.ProjLengthCm = 104.4f;
		loadout.TracerEnabled = true;
		_gun.GunId = "203mmHW";
		_gun.RoundType = "AP";
		_gun.AmmoCount = 5;
		_gun.MaxAmmo = 5;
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
		if ( combat != null ) combat.SetScriptedRolls( new double[] { 0.0, 0.0, 0.0, 0.0, 0.99, 0.99 } );
		Vector3 target = contPos + boundsCenter;
		Vector3 dir = ( target - gunPos ).Normal;
		AceGunFireResult result = null;
		string error = "";
		bool fired = _gun.TryFireFrom( gunPos, dir, out result, out error );
		Check( fired, "container shot should fire: " + error );
		AceLog.Info( $"{Marker}: fired={fired} err='{error}' outcome={( result != null ? result.Outcome : "null" )} modelOk={ok} eye={eye} fwd={fwd}" );
		_phase = 1;
		_since = 0f;
	}

	void Inspect()
	{
		AceGunFireResult res = _gun.LastResolvedShot;
		AceLog.Info( $"{Marker}: resolved outcome='{res.Outcome}' impacts={res.Impacts.Count} fx={res.FxEvents.Count}" );
		for ( int i = 0; i < res.Impacts.Count; i++ )
		{
			AceGunImpactRecord r = res.Impacts[i];
			if ( r == null ) continue;
			AceLog.Info( $"{Marker}: impact[{i}] target='{r.TargetName}' pos={r.Position} damage={r.Damage:0.#} continued={r.Continued}" );
			if ( i == 0 ) { _hitPos = r.Position; _hitNormal = r.Normal; }
		}
		if ( res.FxEvents.Count > 0 )
		{
			AceShotFxEvent ev = res.FxEvents[0];
			AceLog.Info( $"{Marker}: fx0 kind={ev.Kind} surface='{ev.SurfaceKind}' flags={ev.Flags} hitObj='{( ev.HitObject != null && ev.HitObject.IsValid() ? ev.HitObject.Name : "none" )}' round='{ev.RoundType}'" );
		}

		int near = 0;
		int total = 0;
		int nearPrims = 0;
		foreach ( AceImpactMark mark in Scene.GetAllComponents<AceImpactMark>() )
		{
			if ( mark == null || !mark.IsValid() ) continue;
			total++;
			GameObject go = mark.GameObject;
			if ( go == null || !go.IsValid() ) continue;
			float dist = ( go.WorldPosition - _hitPos ).Length;
			if ( dist < 60f )
			{
				near++;
				ModelRenderer[] renderers = go.GetComponentsInChildren<ModelRenderer>( true );
				if ( renderers.Length > nearPrims ) nearPrims = renderers.Length;
				AceLog.Info( $"{Marker}: mark near entry dist={dist:0.#}in pos={go.WorldPosition} scale={go.WorldScale} enabled={go.Enabled} prims={renderers.Length}" );
				for ( int pi = 0; pi < renderers.Length; pi++ )
				{
					try
					{
						ModelRenderer prim = renderers[pi];
						if ( prim == null || !prim.IsValid() ) continue;
						GameObject pgo = prim.GameObject;
						if ( pgo == null || !pgo.IsValid() ) continue;
						AceLog.Info( $"{Marker}: prim[{pi}] '{pgo.Name}' worldPos={pgo.WorldPosition} worldScale={pgo.WorldScale} enabled={pgo.Enabled} bounds={prim.WorldBounds.Size}" );
					}
					catch { }
				}
				try
				{
					Decal[] decals = go.GetComponentsInChildren<Decal>( true );
					AceLog.Info( $"{Marker}: mark decals={decals.Length}" );
				}
				catch { }
			}
		}
		AceLog.Info( $"{Marker}: marks total={total} nearEntry={near} registry={AceImpactFx.Describe()}" );
		Check( res.Impacts.Count >= 1, "shot must impact the container" );
		Check( near >= 1, "an impact mark must exist near the entry point (near=" + near + ")" );
		Check( nearPrims >= 3, "entry mark must carry base discs (prims=" + nearPrims + ")" );

		Vector3 directPos = _hitPos + Vector3.Up * 40f;
		AceImpactFxResult direct = AceImpactFx.SpawnImpactResult( Scene, directPos, _hitNormal, _contGo, "metal", 20.3f, 18000f, AceImpactFx.FlagPenetrating, "AP", Vector3.Forward );
		AceLog.Info( $"{Marker}: direct SpawnImpactResult spawned={direct.Spawned} err='{direct.Error}' source='{direct.DecalSource}' usedDecal={direct.UsedRealDecal} visualDia={direct.VisualDiameterInches:0.#}in prims={direct.Primitives}" );
		Check( direct.Primitives >= 3, "direct penetrating kinetic mark must build base discs (prims=" + direct.Primitives + ")" );
		Check( !direct.UsedRealDecal, "kinetic metal must be procedural (no engine decal egg)" );

		// Spall bullet holes: engine-decal marks on the back plate front face.
		int spallHoles = 0;
		foreach ( AceImpactMark mark in Scene.GetAllComponents<AceImpactMark>() )
		{
			if ( mark == null || !mark.IsValid() ) continue;
			GameObject mgo = mark.GameObject;
			if ( mgo == null || !mgo.IsValid() ) continue;
			if ( ( mgo.WorldPosition - _backFront ).Length > 150f ) continue;
			try
			{
				if ( mgo.GetComponentsInChildren<Decal>( true ).Length > 0 ) spallHoles++;
			}
			catch { }
		}
		AceLog.Info( $"{Marker}: spall bullet holes near back plate={spallHoles}" );
		Check( spallHoles >= 1, "spall fragments must leave default bullet holes on the back plate (holes=" + spallHoles + ")" );
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		_failures.Add( failure );
		AceLog.Warning( $"{Marker}: FAIL " + failure );
	}

	void Finish()
	{
		if ( _phase == 96 ) return;
		_phase = 96;
		if ( _failures.Count == 0 )
			AceLog.Info( $"{Marker}: PASS (container entry mark present, procedural hole discs)" );
		else
			AceLog.Error( $"{Marker}: FAILED ({_failures.Count} check(s))" );
		// Leave container + marks in place for the screenshot; play stop cleans up.
	}
}
