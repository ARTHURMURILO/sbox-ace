using System;
using System.Collections.Generic;

/// <summary>
/// ACE fuel tank on a prop, ported from GMod ACE `acf_fueltank/init.lua`.
/// A tank is spawned for one ACE tank size (`AceFuelTankDatabase`) and one fuel type
/// (Petrol / Diesel / Electric, matching ACE's FuelDensity keys). Capacity and empty
/// mass come from the size's surface area and volume (wall-thickness reduced inner
/// volume * realism factor), exactly as upstream. Fuel is stored in litres for
/// chemical fuels and in kWh for electric tanks (ACE's `Capacity * LiIonED`).
///
/// Links are engine-driven: an engine calls <see cref="BindEngine"/> / the engine's
/// LinkFuel path and burns fuel with <see cref="Consume"/>. The tank exposes the
/// upstream wire surface (`Active`, `Refuel Duty` in; `Fuel`, `Capacity`, `Leaking`,
/// `Entity` out) through the Wirebox / Wiremod Port companions.
///
/// Host-authoritative. Configuration is `[Property]` (AD3 dupes keep size/type and,
/// because FuelL is `[Property, Sync]`, the remaining fuel). No HUD.
/// </summary>
public sealed class AceFuelTankComponent : AceEntity
{
	public const string TypeId = "AceFuelTank";

	public override string AceType => TypeId;
	public override bool UniquePerRoot => true;

	/// <summary>ACE fuel tank size id (AceFuelTankDatabase); default 1x1x1.</summary>
	[Property, Title( "Tank size id" )]
	public string SizeId { get; set; } = "Tank_1x1x1";

	/// <summary>Petrol / Diesel / Electric (ACE FuelDensity keys).</summary>
	[Property, Title( "Fuel type" )]
	public string FuelType { get; set; } = "Petrol";

	/// <summary>Engines linked to this tank (kept in sync with AceEngineComponent.FuelLinks). Persisted for AD3.</summary>
	[Property, Title( "Linked engines" )]
	public List<GameObject> EngineLinks { get; set; } = new List<GameObject>();

	/// <summary>Fuel remaining: litres for chemical fuels, kWh for Electric tanks. -1 = uninitialised (filled on start).</summary>
	[Property, Sync, Title( "Fuel" )]
	public float FuelL { get; set; } = -1f;

	[Sync, Title( "Capacity" )]
	public float CapacityL { get; set; }

	[Sync, Title( "Empty mass (kg)" )]
	public float EmptyMassKg { get; set; }

	/// <summary>Upstream Active input default 1; wire input can turn the tank off.</summary>
	[Sync, Title( "Active" )]
	public bool Active { get; set; } = true;

	/// <summary>Upstream Refuel Duty input: while on, this tank tops up other same-fuel tanks nearby.</summary>
	public bool RefuelDuty { get; set; }

	AceFuelTankSizeDef _size;
	double _lastAppliedMass = -1.0;
	double _nextMassCheck;
	AceInternalComponent _internal;
	bool _exploded;

	/// <summary>ACE RefillDistance (gmu/inches) for Refuel Duty transfer.</summary>
	public const double RefillDistance = 400.0;

	public AceFuelTankSizeDef Size => _size;

	/// <summary>Density of this tank's fuel in kg per litre (ACE.FuelDensity).</summary>
	public double Density => AceFuelMath.Density( FuelType );

	/// <summary>Resolved ACE tank spec for the current size/type (capacity recomputed on access).</summary>
	public AceFuelTankSpec Spec
	{
		get
		{
			var spec = new AceFuelTankSpec();
			spec.Id = SizeId ?? "";
			spec.FuelType = string.IsNullOrEmpty( FuelType ) ? "Petrol" : FuelType;
			spec.CapacityL = CapacityL;
			spec.EmptyMassKg = EmptyMassKg;
			return spec;
		}
	}

	protected override void OnStart()
	{
		base.OnStart();
		_internal = GetComponent<AceInternalComponent>();
		ResolveSize();
		if ( FuelL < 0f ) FuelL = CapacityL;
		ApplyMass( true );
	}

	void ResolveSize()
	{
		_size = AceFuelTankDatabase.Find( SizeId );
		if ( _size == null )
		{
			_size = AceFuelTankDatabase.Sizes != null && AceFuelTankDatabase.Sizes.Length > 0 ? AceFuelTankDatabase.Sizes[0] : null;
			if ( _size != null && string.IsNullOrEmpty( SizeId ) ) SizeId = _size.Id;
		}
		if ( _size == null ) return;
		bool electric = FuelType == "Electric";
		CapacityL = (float)AceFuelMath.CapacityLitres( _size.SurfaceArea, _size.Volume, electric );
		EmptyMassKg = (float)AceFuelMath.EmptyMassKg( _size.SurfaceArea );
	}

	/// <summary>Resolves the size definition if the component has not started yet (used by link validation).</summary>
	public void EnsureSize()
	{
		if ( _size == null ) ResolveSize();
	}

	/// <summary>True when this tank can feed an engine (enabled, Active, fuel remaining).</summary>
	public bool HasFuel() => Enabled && Active && FuelL > 0f;

	/// <summary>Mass of the fuel alone in kg. Electric tanks store kWh; upstream weighs the litre equivalent.</summary>
	public double FuelMassKg()
	{
		double fuel = Math.Max( FuelL, 0.0 );
		if ( FuelType == "Electric" )
			return ( fuel / AceFuelMath.LiIonEnergyDensity ) * AceFuelMath.Density( "Electric" );
		return fuel * AceFuelMath.Density( FuelType );
	}

	/// <summary>Total prop mass: empty tank + fuel (ACE UpdateFuelMass).</summary>
	public double TotalMassKg() => EmptyMassKg + FuelMassKg();

	/// <summary>Fuel fraction 0..1 for readouts/probes.</summary>
	public double Fraction()
	{
		if ( CapacityL <= 0f ) return 0.0;
		return AceEngineMath.Clamp( FuelL / CapacityL, 0.0, 1.0 );
	}

	/// <summary>Host: adds up to the room left; returns litres stored.</summary>
	public double Refill( double litres )
	{
		if ( !Networking.IsHost || litres <= 0.0 ) return 0.0;
		double room = Math.Max( CapacityL - FuelL, 0.0 );
		double added = Math.Min( litres, room );
		FuelL = (float)( Math.Max( FuelL, 0.0 ) + added );
		return added;
	}

	/// <summary>Host: draws up to the requested amount; returns what was actually taken.</summary>
	public double Consume( double amount )
	{
		if ( !Networking.IsHost || amount <= 0.0 ) return 0.0;
		double available = Math.Max( FuelL, 0.0 );
		double used = Math.Min( amount, available );
		FuelL = (float)( available - used );
		return used;
	}

	/// <summary>Wire input entry point (host). Mirrors acf_fueltank:TriggerInput.</summary>
	public void SetWireInput( string name, double value )
	{
		if ( !Networking.IsHost ) return;
		if ( name == "Active" ) Active = value != 0.0;
		else if ( name == "Refuel Duty" ) RefuelDuty = value != 0.0;
	}

	/// <summary>Engine link bookkeeping (called by AceEngineComponent.LinkFuel).</summary>
	public void BindEngine( GameObject engine )
	{
		if ( engine == null || !engine.IsValid() ) return;
		if ( EngineLinks == null ) EngineLinks = new List<GameObject>();
		if ( !EngineLinks.Contains( engine ) ) EngineLinks.Add( engine );
	}

	public void UnbindEngine( GameObject engine )
	{
		if ( engine == null || EngineLinks == null ) return;
		EngineLinks.Remove( engine );
	}

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost ) return;
		if ( _size == null ) ResolveSize();
		if ( FuelL < 0f ) FuelL = CapacityL;
		if ( _internal == null || !_internal.IsValid() ) _internal = GetComponent<AceInternalComponent>();
		if ( _internal != null && _internal.IsDestroyed && !_exploded )
		{
			Explode();
			return;
		}
		if ( RefuelDuty ) TickRefuelDuty();
		ApplyMass( false );
	}

	/// <summary>
	/// Fuel tank destruction, upstream ACE_ScaledExplosion for acf_fueltank:
	/// HE weight = (min(Fuel, Capacity) / FuelDensity[Type]) * 0.01 (FuelExplosionScale).
	/// The tank is removed after the blast like upstream's `ACE_ScaledExplosion(self, true)`.
	/// </summary>
	void Explode()
	{
		if ( _exploded ) return;
		_exploded = true;
		double fuel = Math.Max( Math.Min( FuelL, CapacityL ), 0.0 );
		double density = Density;
		double heWeight = density > 0.0 ? ( fuel / density ) * 0.01 : 0.0;
		AceLog.Info( $"AceFuelTank '{GameObject.Name}': destroyed -> fuel explosion HE={heWeight:0.###}kg (fuel={fuel:0.##}/{CapacityL:0.##}, {FuelType})" );
		if ( heWeight > 0.001 && Scene != null )
		{
			AceCombatSystem combat = Scene.GetSystem<AceCombatSystem>();
			if ( combat != null )
			{
				combat.EnqueueExplosion( GameObject.WorldPosition, heWeight, 0.0, 1.0, GameObject, AceCombatEffects.ResolveOwnerObject( GameObject ), GameObject, "Fuel tank explosion" );
				combat.ProcessExplosions();
			}
		}
		GameObject.Destroy();
	}

	/// <summary>
	/// ACE Refuel Duty: a tank acting as a fuel supply tops up other same-fuel tanks
	/// within ACE.RefillDistance (400) that are not themselves on Refuel Duty. The
	/// upstream 15/200 litres per think (1/200 for electric) is applied per tick here.
	/// Sound cues (newspark04 / jetski_no_gas_start) are GMod base sounds and are not
	/// shipped, so the transfer is silent for now.
	/// </summary>
	void TickRefuelDuty()
	{
		if ( Scene == null || FuelL <= 0f || string.IsNullOrEmpty( FuelType ) ) return;
		double exchange = ( FuelType == "Electric" ? 1.0 : 15.0 ) / 200.0;
		Vector3 from = GameObject.WorldPosition;
		foreach ( AceFuelTankComponent other in Scene.GetAllComponents<AceFuelTankComponent>() )
		{
			if ( other == null || other == this || !other.IsValid() || !other.Enabled ) continue;
			if ( other.RefuelDuty || other.FuelType != FuelType ) continue;
			double room = other.CapacityL - other.FuelL;
			if ( room <= 0.1 ) continue;
			double dist = ( other.GameObject.WorldPosition - from ).Length;
			if ( dist > RefillDistance ) continue;
			double moved = Math.Min( exchange, Math.Min( FuelL, room ) );
			if ( moved <= 0.0 ) continue;
			FuelL = (float)( FuelL - moved );
			other.FuelL = (float)( other.FuelL + moved );
			if ( FuelL <= 0f ) break;
		}
	}

	void ApplyMass( bool force )
	{
		Rigidbody body = GetComponent<Rigidbody>();
		if ( body == null || !body.IsValid() ) return;
		double total = TotalMassKg();
		double now = Time.NowDouble;
		if ( !force && Math.Abs( total - _lastAppliedMass ) < 5.0 && now < _nextMassCheck ) return;
		_lastAppliedMass = total;
		_nextMassCheck = now + 12.0;
		try { body.MassOverride = (float)Math.Max( total, 0.5 ); } catch { }
	}

	/// <summary>Probe/diagnostic summary.</summary>
	public string Describe()
	{
		return $"tank '{SizeId}' type={FuelType} fuel={FuelL:0.##}/{CapacityL:0.##} L mass={TotalMassKg():0.##}kg active={Active} links={EngineLinks?.Count ?? 0}";
	}
}
