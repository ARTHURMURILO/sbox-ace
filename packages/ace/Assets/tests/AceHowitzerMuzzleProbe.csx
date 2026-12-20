using System;
using System.Collections.Generic;

/// <summary>
/// Play-mode probe for the 203mm howitzer-on-a-roof report: builds a roof-like platform
/// at lane altitude, places a real howitzer visual (AceVisuals.BuildGunVisual +
/// PlaceOnSurface) on it and fires the same shot twice: once through the wire Fire
/// action (AceWireActions.FireGun, which historically used root + MuzzleOffset) and
/// once through AceGun.TryFire (which resolves the model muzzle attachment). It logs
/// the muzzle origins and whether the 25mm target at roof height is hit.
/// </summary>
public sealed class AceHowitzerMuzzleProbe : Component
{
	const string Marker = "AceHowitzerMuzzleProbe";
	const float RunAZ = 12000f;
	const float RunBZ = 14000f;
	const float RoofTop = 0f;
	const float RoofThickness = 40f;
	const float TargetX = 1500f;
	const float GunX = -500f;

	AceGun _wireGun;
	AceGun _tryGun;
	AceArmor _wireTarget;
	AceArmor _tryTarget;
	AceArmor _wireRoofArmor;
	AceArmor _tryRoofArmor;
	readonly List<GameObject> _created = new List<GameObject>();
	readonly List<string> _failures = new List<string>();
	TimeSince _since;
	int _phase = -1;
	float _muzzleHeightA;
	float _muzzleHeightB;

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
			SetupRunA();
			_phase = 1;
			return;
		}
		if ( _phase == 1 )
		{
			if ( _wireGun != null && _wireGun.LastResolvedShot != null ) { LogShot( "A(wire)", _wireGun, _wireTarget ); _phase = 2; _since = 0f; return; }
			if ( _since > 8f ) { Check( false, "wire run did not resolve" ); _phase = 2; _since = 0f; }
			return;
		}
		if ( _phase == 2 )
		{
			if ( _since < 0.2f ) return;
			_since = 0f;
			SetupRunB();
			_phase = 3;
			return;
		}
		if ( _phase == 3 )
		{
			if ( _tryGun != null && _tryGun.LastResolvedShot != null ) { LogShot( "B(TryFire)", _tryGun, _tryTarget ); Finish(); return; }
			if ( _since > 8f ) { Check( false, "TryFire run did not resolve" ); Finish(); }
			return;
		}
	}

	void SetupRunA()
	{
		_muzzleHeightA = BuildRun( "A(wire)", RunAZ, true, out _wireGun, out _wireTarget, out _wireRoofArmor );
		_since = 0f;
	}

	void SetupRunB()
	{
		_muzzleHeightB = BuildRun( "B(try)", RunBZ, false, out _tryGun, out _tryTarget, out _tryRoofArmor );
		_since = 0f;
	}

	float BuildRun( string label, float laneZ, bool wire, out AceGun gun, out AceArmor target, out AceArmor roofArmor )
	{
		gun = null; target = null; roofArmor = null;
		AceGunData data = AceGunDatabase.Get( "203mmHW" );
		if ( data == null ) { Check( false, label + ": no 203mmHW data" ); return 0f; }

		// Roof-like platform: top at z = laneZ, thick slab; wide enough that the
		// wire-origin shell can hit it before the target.
		GameObject roof = CreateBox( label + "Roof", new Vector3( -350f, 0f, laneZ - RoofThickness * 0.5f ), new Vector3( 1300f, 1000f, RoofThickness ) );
		roofArmor = AddArmor( roof, 50f );

		// Howitzer root with the actual model visual, placed on the roof surface.
		GameObject root = Scene.CreateObject( true );
		if ( root == null ) { Check( false, label + ": no root" ); return 0f; }
		root.Name = "HowitzerMuzzle_" + label;
		root.WorldPosition = new Vector3( GunX, 0f, laneZ );
		_created.Add( root );
		AceVisualBuild build = AceVisuals.BuildGunVisual( root, data, false );
		AceLog.Info( $"{Marker} {label}: visual loaded={build.Loaded} skinned={build.Skinned} bounds={build.ColliderSize} center={build.ColliderCenter}" );
		AceVisuals.PlaceOnSurface( root, new Vector3( GunX, 0f, laneZ ), build );
		var body = root.AddComponent<Rigidbody>();
		if ( body != null ) { body.MotionEnabled = false; body.Gravity = false; body.MassOverride = (float)data.WeightKg; }
		AceGun created = root.AddComponent<AceGun>();
		if ( created == null ) { Check( false, label + ": no AceGun" ); return 0f; }
		gun = created;
		gun.GunId = data.Id;
		gun.RoundType = "AP";
		var loadout = new AceAmmoLoadout();
		loadout.PropLengthCm = 53.6f;
		loadout.ProjLengthCm = 104.4f;
		loadout.TracerEnabled = true;
		gun.AmmoCount = 5;
		gun.MaxAmmo = 5;
		gun.FireIntervalSeconds = 0f;
		gun.ReloadSeconds = 0f;
		gun.VisualFxEnabled = false;
		gun.HeatEnabled = false;
		gun.ProjectileTravel = true;
		gun.FlightMode = true;
		gun.FlightStepSeconds = 0.008f;
		gun.FlightMaxSubsteps = 6500;
		gun.FlightGravityInPerSec2 = 600f;
		gun.RangeInches = 300000f;
		gun.PhysicalShells = true;
		gun.TracerEnabled = true;
		gun.DebugDraw = false;
		gun.MaxImpacts = 64;
		gun.ApplyLoadout( loadout );

		Vector3 rootPos = root.WorldPosition;
		Vector3 attachPos;
		bool hasAttach = gun.TryGetMuzzleAttachmentWorldPosition( out attachPos );
		Vector3 offsetPos = rootPos + root.WorldRotation * gun.MuzzleOffset;
		float h = hasAttach ? attachPos.z - rootPos.z : 0f;
		AceLog.Info( $"{Marker} {label}: rootZ={rootPos.z:0.##} attachPos={( hasAttach ? attachPos.ToString() : "none" )} attachHeight={h:0.##}in rootOffsetPos={offsetPos} skinnedRenderer={root.GetComponent<SkinnedModelRenderer>() != null} flatRenderer={root.GetComponent<ModelRenderer>() != null}" );

		// Target at the barrel-muzzle height so a correct shot flies at it, while the
		// root-height wire shot drops onto the roof first.
		Vector3 targetPos = new Vector3( TargetX, 0f, laneZ + ( hasAttach ? h : 0f ) );
		GameObject targetGo = CreateBox( label + "Target", targetPos, new Vector3( 2f, 200f, 200f ) );
		target = AddArmor( targetGo, 25f );
		AceLog.Info( $"{Marker} {label}: target at {targetPos} armor={( target != null ? target.MaxArmourMm : 0f ):0.#}mm health={( target != null ? target.Health : 0f ):0.###}" );

		// Aim yaw along +X; root rotation is identity (PlaceOnSurface keeps yaw 0).
		if ( wire )
		{
			bool fired = AceWireActions.FireGun( gun, "HowitzerMuzzleProbeWire" );
			Check( fired, label + ": wire fire failed" );
			AceLog.Info( $"{Marker} {label}: fired via AceWireActions.FireGun ok={fired}" );
		}
		else
		{
			AceGunFireResult result = null;
			string error = "";
			bool fired = gun.TryFire( out result, out error );
			Check( fired, label + ": TryFire failed: " + error );
			AceLog.Info( $"{Marker} {label}: fired via AceGun.TryFire ok={fired} err='{error}' fromAttachment={gun.LastShotFromAttachment} muzzle={gun.LastMuzzleWorldPosition}" );
		}
		return h;
	}

	void LogShot( string label, AceGun gun, AceArmor target )
	{
		AceGunFireResult res = gun != null ? gun.LastResolvedShot : null;
		if ( res == null ) { Check( false, label + ": no resolved shot" ); return; }
		AceLog.Info( $"{Marker} {label}: resolved outcome='{res.Outcome}' impacts={res.Impacts.Count}" );
		for ( int i = 0; i < res.Impacts.Count; i++ )
		{
			AceGunImpactRecord r = res.Impacts[i];
			if ( r == null ) continue;
			AceLog.Info( $"{Marker} {label}: impact[{i}] target='{r.TargetName}' pos={r.Position} damage={r.Damage:0.###} continued={r.Continued}" );
		}
		// Both fire paths resolve the same validated muzzle origin: the howitzer's
		// unposed attachment (fwd=0, right=+196in) is rejected, so both shots leave
		// from root + MuzzleOffset and must hit the target past the roof edge.
		string wantTarget = label.StartsWith( "A" ) ? "A(wire)Target" : "B(try)Target";
		Check( res.Impacts.Count > 0 && res.Impacts[0].TargetName == wantTarget, label + " shot should hit its target (got '" + ( res.Impacts.Count > 0 ? res.Impacts[0].TargetName : "none" ) + "')" );
		Check( target != null && target.Health < target.MaxHealth - 0.001, label + " shot should damage its target (health=" + ( target != null ? target.Health : 0f ) + ")" );
	}

	GameObject CreateBox( string name, Vector3 pos, Vector3 size )
	{
		GameObject go = Scene.CreateObject( true );
		if ( go == null ) return null;
		go.Name = name;
		go.WorldPosition = pos;
		_created.Add( go );
		Vector3 cube = Model.Cube.Bounds.Size;
		if ( cube.x <= 0.001f ) cube = Vector3.One;
		var renderer = go.AddComponent<ModelRenderer>();
		if ( renderer != null ) renderer.Model = Model.Cube;
		go.WorldScale = new Vector3( size.x / cube.x, size.y / cube.y, size.z / cube.z );
		var collider = go.AddComponent<BoxCollider>();
		if ( collider != null ) { collider.Scale = cube; collider.Center = Vector3.Zero; }
		var body = go.AddComponent<Rigidbody>();
		if ( body != null ) { body.MotionEnabled = false; body.Gravity = false; body.MassOverride = 2000f; }
		return go;
	}

	AceArmor AddArmor( GameObject go, float thicknessMm )
	{
		if ( go == null ) return null;
		var armor = go.AddComponent<AceArmor>();
		if ( armor == null ) return null;
		string err = "";
		if ( !AceArmorActions.ApplyArmorWithThickness( armor, "RHA", 0f, thicknessMm, Connection.Local, out err ) )
			AceLog.Warning( $"{Marker}: armor apply failed on '{go.Name}': {err}" );
		return armor;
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
			AceLog.Info( $"{Marker}: PASS (validated muzzle origin: wire and TryFire both hit past the roof edge)" );
		else
			AceLog.Error( $"{Marker}: FAILED ({_failures.Count} check(s))" );
		for ( int i = 0; i < _created.Count; i++ )
			if ( _created[i] != null && _created[i].IsValid() ) _created[i].Destroy();
		_created.Clear();
	}
}
