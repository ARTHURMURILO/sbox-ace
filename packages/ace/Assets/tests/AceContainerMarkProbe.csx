using System;
using System.Collections.Generic;

/// <summary>
/// Play-mode probe for missing impact marks on shipping containers: applies
/// 25mm Alum armor to a warehouse container (matching the user report), fires
/// a 203mm AP through it, then inspects where impact marks actually are
/// (position, scale, parent chain) near the entry point, plus a direct
/// SpawnImpactResult call at the same spot. Lane z=12000, host only.
/// </summary>
public sealed class AceContainerMarkProbe : Component
{
	const string Marker = "AceContainerMarkProbe";
	const float LaneZ = 12000f;

	AceGun _gun;
	GameObject _contGo;
	AceArmor _armor;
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
		_contGo = Scene.CreateObject( true );
		if ( _contGo == null ) { Check( false, "could not create container" ); Finish(); return; }
		_contGo.Name = "MarkProbeContainer";
		_contGo.WorldPosition = new Vector3( 1500f, 0f, LaneZ );
		_created.Add( _contGo );
		Model model = null;
		try { model = Model.Load( "models/sbox/warehouse/shipping_container/shipping_container_01.vmdl" ); } catch { model = null; }
		bool ok = model != null && model.IsValid() && !model.IsError;
		Vector3 size = new Vector3( 281f, 98f, 112f );
		if ( ok )
		{
			var renderer = _contGo.AddComponent<ModelRenderer>();
			if ( renderer != null ) renderer.Model = model;
			var collider = _contGo.AddComponent<ModelCollider>();
			if ( collider != null ) collider.Model = model;
			size = model.Bounds.Size;
			AceLog.Info( $"{Marker}: container model ok size={size} boundsCenter={model.Bounds.Center}" );
		}
		else
		{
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
		AceLog.Info( $"{Marker}: alum25 applied={applied} err='{err}' armour={( _armor != null ? _armor.ArmourMm : 0f ):0.#}mm health={( _armor != null ? _armor.Health : 0f ):0.#} contScale={_contGo.WorldScale} children={_contGo.Children.Count}" );

		GameObject gunGo = Scene.CreateObject( true );
		if ( gunGo == null ) { Check( false, "could not create gun" ); Finish(); return; }
		gunGo.Name = "MarkProbeGun";
		gunGo.WorldPosition = new Vector3( 0f, 0f, LaneZ );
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
		Vector3 origin = new Vector3( 0f, 0f, LaneZ );
		Vector3 target = new Vector3( 1500f, 0f, LaneZ + size.z * 0.3f );
		Vector3 dir = ( target - origin ).Normal;
		AceGunFireResult result = null;
		string error = "";
		bool fired = _gun.TryFireFrom( origin, dir, out result, out error );
		Check( fired, "container shot should fire: " + error );
		AceLog.Info( $"{Marker}: fired={fired} err='{error}' outcome={( result != null ? result.Outcome : "null" )} modelOk={ok} size={size}" );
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

		// Where are the marks now?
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
				int primCount = go.GetComponentsInChildren<ModelRenderer>( true ).Length;
				if ( primCount > nearPrims ) nearPrims = primCount;
				ModelRenderer[] renderers = go.GetComponentsInChildren<ModelRenderer>( true );
				string parentName = go.Parent != null && go.Parent.IsValid() ? go.Parent.Name : "none";
				string parentScale = go.Parent != null && go.Parent.IsValid() ? go.Parent.WorldScale.ToString() : "none";
				AceLog.Info( $"{Marker}: mark near entry dist={dist:0.#}in pos={go.WorldPosition} scale={go.WorldScale} enabled={go.Enabled} prims={renderers.Length} parent='{parentName}' parentScale={parentScale} rootScale={go.Root.WorldScale}" );
				try
				{
					for ( int pi = 0; pi < renderers.Length && pi < 3; pi++ )
					{
						ModelRenderer prim = renderers[pi];
						if ( prim == null || !prim.IsValid() ) continue;
						GameObject first = prim.GameObject;
						if ( first == null || !first.IsValid() ) continue;
						AceLog.Info( $"{Marker}: prim[{pi}] '{first.Name}' worldPos={first.WorldPosition} worldScale={first.WorldScale} enabled={first.Enabled} bounds={prim.WorldBounds.Size}" );
					}
				}
				catch { }
			}
		}
		AceLog.Info( $"{Marker}: marks total={total} nearEntry={near} registry={AceImpactFx.Describe()}" );
		Check( res.Impacts.Count >= 1, "shot must impact the container" );
		Check( near >= 1, "an impact mark must exist near the entry point (near=" + near + ")" );
		Check( nearPrims >= 3, "entry mark must carry base discs (prims=" + nearPrims + ")" );

		// Direct API cross-check offset along the face (same-spot calls coalesce).
		Vector3 directPos = _hitPos + Vector3.Up * 40f;
		AceImpactFxResult direct = AceImpactFx.SpawnImpactResult( Scene, directPos, _hitNormal, _contGo, "metal", 20.3f, 18000f, AceImpactFx.FlagPenetrating, "AP", Vector3.Forward );
		AceLog.Info( $"{Marker}: direct SpawnImpactResult spawned={direct.Spawned} err='{direct.Error}' source='{direct.DecalSource}' usedDecal={direct.UsedRealDecal} visualDia={direct.VisualDiameterInches:0.#}in prims={direct.Primitives} markPos={( direct.Mark != null && direct.Mark.IsValid() ? direct.Mark.WorldPosition.ToString() : "none" )}" );
		Check( direct.Primitives >= 3, "direct penetrating kinetic mark must build base discs (prims=" + direct.Primitives + ")" );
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
			AceLog.Info( $"{Marker}: PASS (container entry mark present)" );
		else
			AceLog.Error( $"{Marker}: FAILED ({_failures.Count} check(s))" );
		for ( int i = 0; i < _created.Count; i++ )
			if ( _created[i] != null && _created[i].IsValid() ) _created[i].Destroy();
		_created.Clear();
	}
}
