// Runtime ACE explosives/mines/grenades (Damage-owned, task-38), ported from
// lua/entities/ace_explosive, ace_mine, ace_grenade (MIT License,
// Copyright (c) 2022 Mr Marty). One component, three modes:
// - Charge: scalable command/timer charge; filler from physical volume via
//   AceExplosiveMasses (ACE_GetExplosiveMasses). Cooks off when its own armor dies.
// - Mine: arming delay, then proximity trigger (world-AABB approximation of
//   ACE's trigger hull trace) over AceArmor props; jumping mines (Bounding-APL
//   shouldjump) are deferred — they behave as static mines in this slice.
// - Grenade: arming is immediate, timer fuse (ACE default 4s) detonates.
// Detonation always goes through AceCombatEffects.DetonateHe (the ported ACE_HE
// loop) at the ACE offsets (mine +5in up, grenade/charge +8in up).
// Arm() enforces AceServerConfig's global explosive cap when set; per-player
// spawn limits remain the spawner's job (AceSpawner categories).
using System;
using System.Collections.Generic;
using System.Linq;

/// <summary>One ACE explosive/mine/grenade definition (hand table from ACE Lua, provenance inline).</summary>
public sealed class AceExplosiveSpec
{
	public string Id;
	public string Name;
	public string Mode; // Charge | Mine | Grenade
	public double HeWeightKg;
	public double FragMassKg;
	public double ArmDelayS;
	public double FuseTimeS;
	public double TriggerHalfXIn;
	public double TriggerHalfYIn;
	public double TriggerHalfZIn;
	public bool IgnorePlayers;
	public bool ShouldJump;
}

public static class AceExplosiveDatabase
{
	// Sources: lua/acf/shared/mines/mine_apl.lua (APL, Bounding-APL),
	// mine_at.lua (ATL), lua/entities/ace_grenade (HEWeight 0.5, frag 0.25,
	// FuseTime 4), lua/acf/shared/explosives/ace_explosives.lua (Charge).
	public static readonly AceExplosiveSpec[] All = new AceExplosiveSpec[]
	{
		new AceExplosiveSpec { Id = "APL", Name = "Conventional Anti-Personnel Landmine", Mode = "Mine", HeWeightKg = 0.5, FragMassKg = 0.1, ArmDelayS = 2.0, FuseTimeS = 0.0, TriggerHalfXIn = 60.0, TriggerHalfYIn = 60.0, TriggerHalfZIn = 40.0, IgnorePlayers = false, ShouldJump = false },
		new AceExplosiveSpec { Id = "Bounding-APL", Name = "Bounding Anti-Personnel Landmine", Mode = "Mine", HeWeightKg = 1.0, FragMassKg = 0.1, ArmDelayS = 2.0, FuseTimeS = 0.0, TriggerHalfXIn = 90.0, TriggerHalfYIn = 90.0, TriggerHalfZIn = 40.0, IgnorePlayers = false, ShouldJump = true },
		new AceExplosiveSpec { Id = "ATL", Name = "Conventional Anti-Tank Landmine", Mode = "Mine", HeWeightKg = 50.0, FragMassKg = 50.0, ArmDelayS = 2.0, FuseTimeS = 0.0, TriggerHalfXIn = 30.0, TriggerHalfYIn = 30.0, TriggerHalfZIn = 40.0, IgnorePlayers = true, ShouldJump = false },
		new AceExplosiveSpec { Id = "Grenade", Name = "Explosive Grenade", Mode = "Grenade", HeWeightKg = 0.5, FragMassKg = 0.25, ArmDelayS = 0.0, FuseTimeS = 4.0, TriggerHalfXIn = 0.0, TriggerHalfYIn = 0.0, TriggerHalfZIn = 0.0, IgnorePlayers = false, ShouldJump = false },
		new AceExplosiveSpec { Id = "ACE Explosive Charge", Name = "Explosive Charge", Mode = "Charge", HeWeightKg = 0.0, FragMassKg = 0.0, ArmDelayS = 0.0, FuseTimeS = 0.0, TriggerHalfXIn = 0.0, TriggerHalfYIn = 0.0, TriggerHalfZIn = 0.0, IgnorePlayers = false, ShouldJump = false },
	};

	public static AceExplosiveSpec Find( string id )
	{
		if ( id == null ) return null;
		for ( int i = 0; i < All.Length; i++ )
		{
			if ( All[i] != null && All[i].Id == id ) return All[i];
		}
		return null;
	}
}

/// <summary>Deployable explosive (charge/mine/grenade). Host-stepped arm/trigger state machine.</summary>
public sealed class AceExplosive : AceEntity
{
	public const string TypeId = "AceExplosive";

	public const int StateDisarmed = 0;
	public const int StateArming = 1;
	public const int StateArmed = 2;
	public const int StateDetonated = 3;

	[Property, Title( "Mode" )]
	public string Mode { get; set; } = "Mine";

	[Property, Title( "Explosive type" )]
	public string ExplosiveId { get; set; } = "";

	[Property, Sync, Title( "State" )]
	public int State { get; set; }

	[Property, Title( "Filler mass (kg)" )]
	public double FillerMassKg { get; set; }

	[Property, Title( "Frag mass (kg)" )]
	public double FragMassKg { get; set; }

	[Property, Title( "Arm delay (s)" )]
	public float ArmDelaySeconds { get; set; }

	[Property, Title( "Fuse time (s)" )]
	public float FuseTimeSeconds { get; set; }

	[Property, Title( "Trigger half extent X (in)" )]
	public float TriggerHalfXIn { get; set; } = 60f;

	[Property, Title( "Trigger half extent Y (in)" )]
	public float TriggerHalfYIn { get; set; } = 60f;

	[Property, Title( "Trigger half extent Z (in)" )]
	public float TriggerHalfZIn { get; set; } = 40f;

	[Property, Title( "Charge length (in)" )]
	public float ChargeLengthIn { get; set; } = 12f;

	[Property, Title( "Charge width (in)" )]
	public float ChargeWidthIn { get; set; } = 12f;

	[Property, Title( "Charge height (in)" )]
	public float ChargeHeightIn { get; set; } = 12f;

	public bool IsDetonated => State == StateDetonated;

	float _armTimer;
	float _fuseTimer;
	float _scanTimer;

	public override string AceType => TypeId;
	public override bool UniquePerRoot => true;

	/// <summary>Configures mode/masses/triggers from the spec table. Charge masses derive from ChargeLength/Width/Height volume.</summary>
	public bool ConfigureFromSpec( string explosiveId )
	{
		AceExplosiveSpec spec = AceExplosiveDatabase.Find( explosiveId );
		if ( spec == null )
		{
			AceLog.Warning( $"AceExplosive '{GameObject.Name}': unknown explosive type '{explosiveId}'." );
			return false;
		}

		ExplosiveId = spec.Id;
		Mode = spec.Mode;
		ArmDelaySeconds = (float)spec.ArmDelayS;
		TriggerHalfXIn = (float)spec.TriggerHalfXIn;
		TriggerHalfYIn = (float)spec.TriggerHalfYIn;
		TriggerHalfZIn = (float)spec.TriggerHalfZIn;

		if ( spec.Mode == "Charge" )
		{
			double volume = ChargeLengthIn * ChargeWidthIn * ChargeHeightIn;
			AceExplosiveMassResult masses = AceExplosiveMasses.GetExplosiveMasses( volume, AceDamageConstants.ExplosiveFillerFraction );
			FillerMassKg = masses.FillerMassKg;
			FragMassKg = masses.FragMassKg;
		}
		else
		{
			FillerMassKg = spec.HeWeightKg;
			FragMassKg = spec.FragMassKg;
			FuseTimeSeconds = (float)spec.FuseTimeS;
		}

		NotifyChanged( "explosive-configured" );
		return true;
	}

	/// <summary>Arms the explosive (host only). Denied when detonated or over the global explosive cap.</summary>
	public bool Arm( out string error )
	{
		error = "";
		if ( !Networking.IsHost ) { error = "not host"; return false; }
		if ( State == StateDetonated ) { error = "already detonated"; return false; }

		int globalLimit = AceServerConfig.Current.GlobalExplosiveLimit;
		if ( globalLimit > 0 && World != null )
		{
			int count = World.OfType( TypeId ).Count();
			if ( count > globalLimit )
			{
				error = "explosive limit reached";
				return false;
			}
		}

		_armTimer = 0f;
		_fuseTimer = 0f;
		_scanTimer = 0f;
		State = ArmDelaySeconds > 0f ? StateArming : StateArmed;
		NotifyChanged( "explosive-armed" );
		return true;
	}

	/// <summary>Disarms before detonation (host only). A disarmed explosive never triggers.</summary>
	public bool Disarm()
	{
		if ( !Networking.IsHost ) return false;
		if ( State == StateDetonated ) return false;
		State = StateDisarmed;
		NotifyChanged( "explosive-disarmed" );
		return true;
	}

	/// <summary>Command detonation (ACE wire Detonate input equivalent).</summary>
	public bool DetonateNow()
	{
		if ( !Networking.IsHost ) return false;
		if ( State == StateDetonated ) return false;
		Detonate( "command" );
		return true;
	}

	protected override void OnUpdate()
	{
		if ( !Networking.IsHost ) return;
		float dt = Math.Min( Time.Delta, 0.25f );

		if ( State == StateArming )
		{
			_armTimer += dt;
			if ( _armTimer >= ArmDelaySeconds )
			{
				State = StateArmed;
				NotifyChanged( "explosive-armed-ready" );
			}
			return;
		}

		if ( State != StateArmed ) return;

		// Cook-off approximation: own armor destroyed => detonate (ACE uses a
		// per-hit probabilistic roll; documented deviation).
		AceArmor ownArmor = GetComponent<AceArmor>();
		if ( ownArmor != null && ownArmor.IsDestroyed )
		{
			Detonate( "cook-off" );
			return;
		}

		if ( Mode == "Grenade" || (Mode == "Charge" && FuseTimeSeconds > 0f) )
		{
			_fuseTimer += dt;
			if ( _fuseTimer >= FuseTimeSeconds )
				Detonate( "timer" );
			return;
		}

		if ( Mode == "Mine" )
		{
			_scanTimer += dt;
			if ( _scanTimer < 0.1f ) return;
			_scanTimer = 0f;
			if ( ProximityTriggered() )
				Detonate( "proximity" );
		}
	}

	bool ProximityTriggered()
	{
		if ( Scene == null ) return false;
		Vector3 center = GameObject.WorldPosition;
		foreach ( AceArmor armor in Scene.GetAllComponents<AceArmor>() )
		{
			if ( armor == null || !armor.Enabled || armor.IsDestroyed ) continue;
			GameObject go = armor.GameObject;
			if ( go == null || !go.IsValid() || go == GameObject ) continue;
			Vector3 pos = go.WorldPosition;
			if ( Math.Abs( pos.x - center.x ) <= TriggerHalfXIn
				&& Math.Abs( pos.y - center.y ) <= TriggerHalfYIn
				&& Math.Abs( pos.z - center.z ) <= TriggerHalfZIn )
				return true;
		}
		return false;
	}

	void Detonate( string label )
	{
		if ( State == StateDetonated ) return;
		State = StateDetonated;
		NotifyChanged( "explosive-detonated" );

		Vector3 offset = Mode == "Mine" ? new Vector3( 0f, 0f, 5f ) : new Vector3( 0f, 0f, 8f );
		Vector3 pos = GameObject.WorldPosition + offset;

		AceCombatSystem combat = Scene != null ? Scene.GetSystem<AceCombatSystem>() : null;
		AceLog.Info( $"AceExplosive '{GameObject.Name}' ({Mode}/{ExplosiveId}) detonated [{label}] filler={FillerMassKg:0.###}kg frag={FragMassKg:0.###}kg at {pos}." );
		if ( combat != null )
		{
			AceCombatEffects.DetonateHe( Scene, combat, pos, FillerMassKg, FragMassKg, 1.0, GameObject, AceCombatEffects.ResolveOwnerObject( GameObject ), GameObject, Mode + " " + label );
			combat.ProcessExplosions();
		}
	}
}
