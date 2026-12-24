using System;
using System.Collections.Generic;

/// <summary>
/// ACE fuel tank on a prop, ported from GMod ACE `acf_fueltank/init.lua`.
/// Fuel tanks are PROCEDURAL like upstream's modern path: the ACE Menu gives the
/// fuel type (Petrol / Diesel / Electric) and an X:Y:Z size in inches, sized like an
/// ammo crate (5..250 in, default 10x10x10, Box shape). Capacity, empty mass and full
/// mass come from the wall-thickness-reduced box volume exactly as upstream
/// (`ACE_MakeFuelTank` scalable branch: IsScalable / UpdateFuelTank).
///
/// Fuel is stored in litres for chemical fuels and in kWh for electric tanks
/// (ACE's `Capacity * LiIonED`). Links are engine-driven: an engine calls
/// <see cref="BindEngine"/> / the engine's LinkFuelTank path and burns fuel with
/// <see cref="Consume"/>. The tank exposes the upstream wire surface (`Active`,
/// `Refuel Duty` in; `Fuel`, `Capacity`, `Leaking`, `Entity` out) through the
/// Wirebox / Wiremod Port companions.
///
/// Host-authoritative. Configuration is `[Property]` (AD3 dupes keep dimensions,
/// shape and type; FuelL is `[Property, Sync]` so remaining fuel survives).
/// </summary>
public sealed class AceFuelTankComponent : AceEntity
{
	public const string TypeId = "AceFuelTank";
	public const float MinSizeIn = 5f;
	public const float MaxSizeIn = 250f;
	public const float DefaultSizeIn = 10f;

	public override string AceType => TypeId;
	public override bool UniquePerRoot => true;

	/// <summary>Procedural tank length in inches (ACE Crate Config X; 5..250).</summary>
	[Property, Sync, Title( "Length (in)" )]
	public float LengthIn { get; set; } = DefaultSizeIn;

	/// <summary>Procedural tank width in inches (ACE Crate Config Y; 5..250).</summary>
	[Property, Sync, Title( "Width (in)" )]
	public float WidthIn { get; set; } = DefaultSizeIn;

	/// <summary>Procedural tank height in inches (ACE Crate Config Z; 5..250).</summary>
	[Property, Sync, Title( "Height (in)" )]
	public float HeightIn { get; set; } = DefaultSizeIn;

	/// <summary>Petrol / Diesel / Electric (ACE FuelDensity keys).</summary>
	[Property, Sync, Title( "Fuel type" )]
	public string FuelType { get; set; } = "Petrol";

	/// <summary>Shape id; upstream modern tanks default to Box and the S&amp;box port implements Box (L*W*H).</summary>
	[Property, Sync, Title( "Shape" )]
	public string Shape { get; set; } = "Box";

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

	/// <summary>Outer box volume in cubic inches (ACE ACF.Volume for health = Volume / 264.7 * 0.5).</summary>
	[Sync, Title( "Outer volume (in3)" )]
	public float OuterVolumeIn3 { get; set; }

	/// <summary>Upstream Active input default 1; wire input can turn the tank off.</summary>
	[Sync, Title( "Active" )]
	public bool Active { get; set; } = true;

	/// <summary>Upstream Refuel Duty input: while on, this tank tops up other same-fuel tanks nearby.</summary>
	public bool RefuelDuty { get; set; }

	/// <summary>Litre basis of an electric tank (kWh capacity * 1/LiIonED) for the battery mass.</summary>
	double _litreBasis;
	double _lastAppliedMass = -1.0;
	double _nextMassCheck;
	AceInternalComponent _internal;
	bool _exploded;

	/// <summary>ACE RefillDistance (gmu/inches) for Refuel Duty transfer.</summary>
	public const double RefillDistance = 400.0;

	/// <summary>Density of this tank's fuel in kg per litre (ACE.FuelDensity).</summary>
	public double Density => AceFuelMath.Density( FuelType );

	/// <summary>Total outer volume in cubic inches (L*W*H).</summary>
	public double OuterVolumeIn3Value => AceFuelMath.BoxOuterVolumeIn3( LengthIn, WidthIn, HeightIn );

	/// <summary>Upstream tank name: "Petrol 1x1x1 Fuel Tank" / "1x1x1 Li-Ion Battery".</summary>
	public string DisplayName
	{
		get
		{
			string dims = AceFuelMath.DimensionLabel( LengthIn, WidthIn, HeightIn );
			if ( FuelType == "Electric" ) return dims + " Li-Ion Battery";
			return FuelType + " " + dims + " Fuel Tank";
		}
	}

	public static bool IsValidFuelType( string fuelType )
	{
		return fuelType == "Petrol" || fuelType == "Diesel" || fuelType == "Electric";
	}

	protected override void OnStart()
	{
		base.OnStart();
		_internal = GetComponent<AceInternalComponent>();
		Recalculate( FuelType == "Electric" );
		if ( FuelL < 0f ) FuelL = CapacityL;
		ApplyMass( true );
	}

	/// <summary>Clamp + round a dimension like ACE's ParseScale (min 5, max 250, 1 decimal).</summary>
	public static float ClampDimension( float value )
	{
		float rounded = MathF.Round( value, 1 );
		return Math.Clamp( rounded, MinSizeIn, MaxSizeIn );
	}

	/// <summary>Recomputes capacity, empty mass and outer volume from the current dimensions/type.</summary>
	void Recalculate( bool electric )
	{
		LengthIn = ClampDimension( LengthIn );
		WidthIn = ClampDimension( WidthIn );
		HeightIn = ClampDimension( HeightIn );
		double outer = AceFuelMath.BoxOuterVolumeIn3( LengthIn, WidthIn, HeightIn );
		double inner = AceFuelMath.BoxInnerVolumeIn3( LengthIn, WidthIn, HeightIn );
		double litreCapacity = inner * AceFuelMath.CuInchToLitre * AceFuelMath.TankVolumeMultiplier * AceFuelMath.CapacityRealism;
		_litreBasis = litreCapacity;
		OuterVolumeIn3 = (float)outer;
		CapacityL = (float)( electric ? litreCapacity * AceFuelMath.LiIonEnergyDensity : litreCapacity );
		EmptyMassKg = (float)AceFuelMath.BoxEmptyMassKg( LengthIn, WidthIn, HeightIn );
	}

	/// <summary>Makes sure capacity/fuel are initialised even before the first tick (links can arrive on the spawn frame).</summary>
	public void EnsureInitialized()
	{
		if ( CapacityL <= 0f ) Recalculate( FuelType == "Electric" );
		if ( FuelL < 0f ) FuelL = CapacityL;
	}

	/// <summary>True when this tank can feed an engine (enabled, Active, fuel remaining).</summary>
	public bool HasFuel()
	{
		EnsureInitialized();
		return Enabled && Active && FuelL > 0f;
	}

	/// <summary>Mass of the fuel alone in kg. Electric tanks store kWh; upstream weighs the litre equivalent.</summary>
	public double FuelMassKg()
	{
		double fuel = Math.Max( FuelL, 0.0 );
		if ( FuelType == "Electric" )
			return _litreBasis * ( ( CapacityL > 0f ) ? ( fuel / CapacityL ) : 1.0 ) * AceFuelMath.Density( "Electric" );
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

	/// <summary>Host: adds up to the room left; returns litres/kWh stored.</summary>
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

	/// <summary>Engine link bookkeeping (called by AceEngineComponent.LinkFuelTank).</summary>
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

	/// <summary>
	/// ACE acf_fueltank:Update: edits an existing tank like an ammo crate. Keeps the
	/// filled fraction, recomputes capacity/mass for the new dimensions, and unlinks
	/// engines when the fuel type changes (upstream: "New fuel type loaded, fuel tank
	/// unlinked."). The caller rescales the prop visual/collider. Host only.
	/// </summary>
	public bool ApplyUpdate( float lengthIn, float widthIn, float heightIn, string fuelType, out string message )
	{
		message = "";
		if ( !Networking.IsHost )
		{
			message = "fuel tank update is host-authoritative";
			return false;
		}
		string type = string.IsNullOrEmpty( fuelType ) ? "Petrol" : fuelType;
		if ( !IsValidFuelType( type ) )
		{
			message = "unknown ACE fuel type '" + type + "'";
			return false;
		}

		double pct = CapacityL > 0f ? Math.Clamp( FuelL / CapacityL, 0.0, 1.0 ) : 1.0;
		bool typeChanged = type != FuelType;
		if ( typeChanged )
		{
			if ( EngineLinks != null )
			{
				var engines = new List<GameObject>( EngineLinks );
				for ( int i = 0; i < engines.Count; i++ )
				{
					GameObject go = engines[i];
					if ( go == null || !go.IsValid() ) continue;
					AceEngineComponent engine = go.GetComponent<AceEngineComponent>();
					if ( engine != null && engine.IsValid() )
					{
						string ignored = "";
						engine.UnlinkFuelTank( this, out ignored );
					}
				}
				EngineLinks.Clear();
			}
			FuelType = type;
		}

		LengthIn = ClampDimension( lengthIn );
		WidthIn = ClampDimension( widthIn );
		HeightIn = ClampDimension( heightIn );
		Shape = "Box";
		Recalculate( FuelType == "Electric" );
		FuelL = (float)( pct * CapacityL );
		ApplyMass( true );

		message = "Fuel tank successfully updated." + ( typeChanged ? " New fuel type loaded, fuel tank unlinked." : "" );
		AceLog.Info( $"AceFuelTank '{GameObject.Name}': update {LengthIn:0.#}x{WidthIn:0.#}x{HeightIn:0.#}in type={FuelType} capacity={CapacityL:0.##} fuel={FuelL:0.##} full={Fraction():0.###}" );
		return true;
	}

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost ) return;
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
	/// A fuel tank is removed after the blast like upstream's `ACE_ScaledExplosion(self, true)`.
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
		return $"tank {LengthIn:0.#}x{WidthIn:0.#}x{HeightIn:0.#}in type={FuelType} fuel={FuelL:0.##}/{CapacityL:0.##} L mass={TotalMassKg():0.##}kg active={Active} links={EngineLinks?.Count ?? 0}";
	}
}
