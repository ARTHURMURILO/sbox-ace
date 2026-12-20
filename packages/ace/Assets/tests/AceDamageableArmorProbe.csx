using System;
using System.Collections.Generic;

/// <summary>
/// Play-mode probe: an explicit AceArmor must win over the engine damageable
/// shortcut in AceGun.ResolveFlight. Stock destructible props (shipping
/// containers) and NPCs implement IDamageable; routing hits there skipped armor,
/// spall and penetration continuation entirely (203mm AP vs 25mm containers:
/// "hit damageable, outcome=kill, impacts=0"). Targets are real combat NPCs:
/// A carries 25mm RHA AceArmor (armor must resolve), B has no armor (the
/// damageable hit must still land). C is a plain shipping-container prop never
/// touched by the armor tool: passive weight-derived armor must activate and
/// resolve the hit. Lanes z=12000/13000/14000, host only.
/// </summary>
public sealed class AceDamageableArmorProbe : Component
{
	const string Marker = "AceDamageableArmorProbe";
	const string NpcPrefab = "entities/sents/npc/combat_npc.prefab";

	AceGun _gun;
	BaseNpc _npcA;
	BaseNpc _npcB;
	AceArmor _armorA;
	GameObject _npcAGo;
	GameObject _npcBGo;
	GameObject _contGo;
	bool _contHasDamageable;
	double _armorHealthBefore;
	float _npcBHealthBefore;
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
			StartArmored();
			return;
		}
		if ( _phase == 1 )
		{
			if ( _gun != null && _gun.LastResolvedShot != null )
			{
				FinishArmored();
				_phase = 2;
				_since = 0f;
				return;
			}
			if ( _since > 6f ) { Check( false, "armored shot did not resolve" ); _phase = 2; _since = 0f; }
			return;
		}
		if ( _phase == 2 )
		{
			if ( _since < 0.2f ) return;
			_since = 0f;
			StartPlain();
			return;
		}
		if ( _phase == 3 )
		{
			if ( _gun != null && _gun.LastResolvedShot != null )
			{
				FinishPlain();
				_phase = 4;
				_since = 0f;
				return;
			}
			if ( _since > 6f ) { Check( false, "plain npc shot did not resolve" ); _phase = 4; _since = 0f; }
			return;
		}
		if ( _phase == 4 )
		{
			if ( _since < 0.2f ) return;
			_since = 0f;
			StartPlainProp();
			return;
		}
		if ( _phase == 5 )
		{
			if ( _gun != null && _gun.LastResolvedShot != null )
			{
				FinishPlainProp();
				Finish();
				return;
			}
			if ( _since > 6f ) { Check( false, "plain prop shot did not resolve" ); Finish(); }
			return;
		}
	}

	BaseNpc SpawnNpc( string name, Vector3 pos, out GameObject go )
	{
		go = AceDmgArmorSpawn.Clone( NpcPrefab, new Transform( pos, Rotation.LookAt( new Vector3( -1f, 0f, 0f ) ) ) );
		if ( go == null || !go.IsValid() ) return null;
		go.Name = name;
		_created.Add( go );
		BaseNpc npc = go.GetComponentInChildren<BaseNpc>( true );
		return npc;
	}

	AceGun MakeGun( string name, float laneZ )
	{
		GameObject go = Scene.CreateObject( true );
		if ( go == null ) return null;
		go.Name = name;
		go.WorldPosition = new Vector3( 0f, 0f, laneZ );
		_created.Add( go );
		AceGun gun = go.AddComponent<AceGun>();
		if ( gun == null ) return null;
		var loadout = new AceAmmoLoadout();
		loadout.PropLengthCm = 53.6f;
		loadout.ProjLengthCm = 104.4f;
		loadout.TracerEnabled = true;
		gun.GunId = "203mmHW";
		gun.RoundType = "AP";
		gun.AmmoCount = 5;
		gun.MaxAmmo = 5;
		gun.FireIntervalSeconds = 0f;
		gun.ReloadSeconds = 0f;
		gun.VisualFxEnabled = false;
		gun.HeatEnabled = false;
		gun.ProjectileTravel = true;
		gun.FlightMode = true;
		gun.FlightStepSeconds = 0.002f;
		gun.FlightMaxSubsteps = 20000;
		gun.FlightGravityInPerSec2 = 600f;
		gun.RangeInches = 20000f;
		gun.TracerEnabled = true;
		gun.DebugDraw = false;
		gun.MaxImpacts = 64;
		gun.PhysicalShells = false;
		gun.ApplyLoadout( loadout );
		return gun;
	}

	void FireAt( AceGun gun, BaseNpc npc, float laneZ )
	{
		AceCombatSystem combat = Scene != null ? Scene.GetSystem<AceCombatSystem>() : null;
		if ( combat != null ) combat.SetScriptedRolls( new double[] { 0.0, 0.0, 0.0, 0.0, 0.99, 0.99 } );
		Vector3 origin = new Vector3( 0f, 0f, laneZ );
		Vector3 target = npc.EyePosition;
		Vector3 dir = ( target - origin ).Normal;
		AceGunFireResult result = null;
		string error = "";
		bool fired = gun.TryFireFrom( origin, dir, out result, out error );
		Check( fired, "shot should fire: " + error );
		AceLog.Info( $"{Marker}: fired={fired} err='{error}' outcome={( result != null ? result.Outcome : "null" )} eye={target}" );
	}

	void StartArmored()
	{
		_gun = MakeGun( "DmgArmorGunA", 12000f );
		if ( _gun == null ) { Check( false, "could not create gun A" ); Finish(); return; }
		_npcA = SpawnNpc( "DmgArmorNpcA", new Vector3( 1200f, 0f, 12000f - 32f ), out _npcAGo );
		if ( _npcA == null ) { Check( false, "could not spawn npc A" ); Finish(); return; }
		GameObject armorGo = _npcA.GameObject;
		// The damageable binding must exist for the pre-fix bug to be exercised.
		IDamageable dmg = _npcAGo.GetComponentInParent<IDamageable>( true );
		Check( dmg != null, "npc A must be an IDamageable (regression setup)" );
		_armorA = armorGo.AddComponent<AceArmor>();
		string err = "";
		bool ok = AceArmorActions.ApplyArmorWithThickness( _armorA, "RHA", 0f, 25f, Connection.Local, out err );
		if ( !ok )
		{
			AceLog.Warning( $"{Marker}: armor apply on npc A failed ({err}); adding rigidbody+box and retrying" );
			var body = armorGo.GetComponent<Rigidbody>();
			if ( body == null ) body = armorGo.AddComponent<Rigidbody>();
			if ( body != null ) body.MassOverride = 5000f;
			var box = armorGo.GetComponent<BoxCollider>();
			if ( box == null ) box = armorGo.AddComponent<BoxCollider>();
			if ( box != null ) { box.Scale = new Vector3( 40f, 40f, 72f ); box.Center = new Vector3( 0f, 0f, 36f ); }
			ok = AceArmorActions.ApplyArmorWithThickness( _armorA, "RHA", 0f, 25f, Connection.Local, out err );
		}
		Check( ok, "could not apply 25mm armor to npc A: " + err );
		if ( _armorA != null )
			AceLog.Info( $"{Marker}: npc A armor={_armorA.ArmourMm:0.#}/{_armorA.MaxArmourMm:0.#}mm health={_armorA.Health:0.#} npcHealth={_npcA.Health:0.#} armorGo='{armorGo.Name}'" );
		_armorHealthBefore = _armorA != null ? _armorA.Health : 0.0;
		FireAt( _gun, _npcA, 12000f );
		_phase = 1;
		_since = 0f;
	}

	void FinishArmored()
	{
		AceGunFireResult res = _gun.LastResolvedShot;
		bool npcValid = _npcA != null && _npcA.IsValid();
		float npcHealth = npcValid ? _npcA.Health : 0f;
		AceLog.Info( $"{Marker}: A resolved outcome='{res.Outcome}' impacts={res.Impacts.Count} armorHealth {_armorHealthBefore:0.###}->{( _armorA != null ? _armorA.Health : 0.0 ):0.###} destroyed={( _armorA != null && _armorA.IsDestroyed )} npcHealth={npcHealth:0.#}" );
		for ( int i = 0; i < res.Impacts.Count; i++ )
		{
			AceGunImpactRecord r = res.Impacts[i];
			if ( r == null ) continue;
			AceLog.Info( $"{Marker}: A impact[{i}] target='{r.TargetName}' damage={r.Damage:0.###} continued={r.Continued} spall={r.SpallCount}" );
		}
		Check( res.Impacts.Count >= 1, "armored damageable must resolve through armor (impacts=" + res.Impacts.Count + ")" );
		// ACE kill semantics: damage >= health destroys the part and leaves health
		// unsubtracted, so accept either a health drop or destruction.
		Check( _armorA != null && ( _armorA.Health < _armorHealthBefore - 0.001 || _armorA.IsDestroyed ), "armored npc must lose armor health or be destroyed" );
		Check( res.Outcome != "kill" && res.Outcome != "hit-npc", "armored npc must not take the damageable shortcut (outcome='" + res.Outcome + "')" );
	}

	void StartPlain()
	{
		_gun = MakeGun( "DmgArmorGunB", 13000f );
		if ( _gun == null ) { Check( false, "could not create gun B" ); Finish(); return; }
		_npcB = SpawnNpc( "DmgArmorNpcB", new Vector3( 1200f, 0f, 13000f - 32f ), out _npcBGo );
		if ( _npcB == null ) { Check( false, "could not spawn npc B" ); Finish(); return; }
		_npcBHealthBefore = _npcB.Health;
		AceLog.Info( $"{Marker}: npc B health={_npcBHealthBefore:0.#} armorPresent={_npcBGo.GetComponentInParent<AceArmor>( true ) != null}" );
		FireAt( _gun, _npcB, 13000f );
		_phase = 3;
		_since = 0f;
	}

	void FinishPlain()
	{
		AceGunFireResult res = _gun.LastResolvedShot;
		bool valid = _npcB != null && _npcB.IsValid();
		float health = valid ? _npcB.Health : 0f;
		AceLog.Info( $"{Marker}: B resolved outcome='{res.Outcome}' impacts={res.Impacts.Count} npcHealth {_npcBHealthBefore:0.#}->{health:0.#} valid={valid}" );
		Check( !valid || health < _npcBHealthBefore - 0.001f, "plain npc without armor must still take the damageable hit" );
		Check( res.Outcome == "kill" || res.Outcome == "hit-npc", "plain npc outcome should be kill/hit-npc (got '" + res.Outcome + "')" );
	}

	void StartPlainProp()
	{
		_gun = MakeGun( "DmgArmorGunC", 14000f );
		if ( _gun == null ) { Check( false, "could not create gun C" ); Finish(); return; }
		_contGo = Scene.CreateObject( true );
		if ( _contGo == null ) { Check( false, "could not create container C" ); Finish(); return; }
		_contGo.Name = "DmgPlainContainer";
		_contGo.WorldPosition = new Vector3( 1500f, 0f, 14000f );
		_created.Add( _contGo );
		Vector3 size = new Vector3( 281f, 98f, 112f );
		bool usedModel = false;
		string[] candidates = new string[]
		{
			"models/sbox/warehouse/shipping_container/shipping_container_01.vmdl",
			"models/rust_props/shipping_containers/shipping_container_900_a.vmdl"
		};
		for ( int i = 0; i < candidates.Length && !usedModel; i++ )
		{
			Model model = null;
			try { model = Model.Load( candidates[i] ); } catch { model = null; }
			bool ok = model != null && model.IsValid() && !model.IsError;
			AceLog.Info( $"{Marker}: container candidate '{candidates[i]}' ok={ok}" );
			if ( ok )
			{
				usedModel = true;
				var renderer = _contGo.AddComponent<ModelRenderer>();
				if ( renderer != null ) renderer.Model = model;
				var collider = _contGo.AddComponent<ModelCollider>();
				if ( collider != null ) collider.Model = model;
				size = model.Bounds.Size;
				if ( size.x <= 0f || size.y <= 0f || size.z <= 0f ) size = new Vector3( 281f, 98f, 112f );
			}
		}
		if ( !usedModel )
		{
			Vector3 cube = Model.Cube.Bounds.Size;
			if ( cube.x <= 0f ) cube = Vector3.One;
			var renderer = _contGo.AddComponent<ModelRenderer>();
			if ( renderer != null ) renderer.Model = Model.Cube;
			_contGo.WorldScale = new Vector3( size.x / cube.x, size.y / cube.y, size.z / cube.z );
			var collider = _contGo.AddComponent<BoxCollider>();
			if ( collider != null ) collider.Scale = cube;
		}
		var body = _contGo.AddComponent<Rigidbody>();
		if ( body != null )
		{
			body.MotionEnabled = false;
			body.Gravity = false;
			body.MassOverride = 2500f;
		}
		_contHasDamageable = _contGo.GetComponentInParent<IDamageable>( true ) != null;
		bool armorBefore = _contGo.GetComponentInParent<AceArmor>( true ) != null;
		AceLog.Info( $"{Marker}: container C model={usedModel} size={size} damageable={_contHasDamageable} armorBefore={armorBefore}" );
		Check( !armorBefore, "container C must start with no AceArmor (never touched by the armor tool)" );
		AceCombatSystem combat = Scene != null ? Scene.GetSystem<AceCombatSystem>() : null;
		if ( combat != null ) combat.SetScriptedRolls( new double[] { 0.0, 0.0, 0.0, 0.0, 0.99, 0.99 } );
		Vector3 origin = new Vector3( 0f, 0f, 14000f );
		Vector3 target = new Vector3( 1500f, 0f, 14000f + size.z * 0.3f );
		Vector3 dir = ( target - origin ).Normal;
		AceGunFireResult result = null;
		string error = "";
		bool fired = _gun.TryFireFrom( origin, dir, out result, out error );
		Check( fired, "container C shot should fire: " + error );
		AceLog.Info( $"{Marker}: C fired={fired} err='{error}' outcome={( result != null ? result.Outcome : "null" )}" );
		_phase = 5;
		_since = 0f;
	}

	void FinishPlainProp()
	{
		AceGunFireResult res = _gun.LastResolvedShot;
		AceArmor armorAfter = _contGo != null && _contGo.IsValid() ? _contGo.GetComponentInParent<AceArmor>( true ) : null;
		string armorText = "none";
		if ( armorAfter != null ) armorText = armorAfter.MaxArmourMm.ToString( "0.###" ) + "mm";
		AceLog.Info( $"{Marker}: C resolved outcome='{res.Outcome}' impacts={res.Impacts.Count} damageable={_contHasDamageable} passiveArmor={armorText}" );
		for ( int i = 0; i < res.Impacts.Count; i++ )
		{
			AceGunImpactRecord r = res.Impacts[i];
			if ( r == null ) continue;
			AceLog.Info( $"{Marker}: C impact[{i}] target='{r.TargetName}' damage={r.Damage:0.###} continued={r.Continued} spall={r.SpallCount}" );
		}
		Check( armorAfter != null, "plain prop must passively activate armor on first hit" );
		Check( res.Impacts.Count >= 1, "plain prop hit must resolve through armor (impacts=" + res.Impacts.Count + ")" );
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
			AceLog.Info( $"{Marker}: PASS (explicit armor wins over damageable; plain npc still hit; plain prop passively activates)" );
		else
			AceLog.Error( $"{Marker}: FAILED ({_failures.Count} check(s))" );
		for ( int i = 0; i < _created.Count; i++ )
			if ( _created[i] != null && _created[i].IsValid() ) _created[i].Destroy();
		_created.Clear();
	}
}

/// <summary>Breen binds GameObject.Clone to the Component.GameObject property inside components; spawn via a static helper instead.</summary>
public static class AceDmgArmorSpawn
{
	public static GameObject Clone( string prefab, Transform tx )
	{
		return GameObject.Clone( prefab, new CloneConfig { Transform = tx, StartEnabled = true } );
	}
}
