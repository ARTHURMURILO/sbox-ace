using System;
using System.Collections.Generic;

/// <summary>
/// Regression probe for the Steam Workshop report "Differential applies torque on the wrong
/// wheel axis". Builds Engine -> inline gearbox -> 1Gear-T-S T-shaped differential -> two
/// wheels, with the differential mounted stem-to-gearbox and the wheels hinged to its frozen
/// body about the lateral rolling axle (a suspension substitute).
///
/// The converted transaxial model's own Right axis points down the chassis in that mount. If
/// wheel torque comes from the differential's Right, the wheels get camber torque, the hinges
/// block it, CalcWheel reads ~0 and the engine stalls at idle. With the fix, wheel torque comes
/// from the wheel's rolling axle: the engine revs up and both wheels (one mirrored 180 deg)
/// spin the same way about the lateral axle without moving the hinged mounts.
/// Logs "[AceDiffAxis] ..." and one PASS/FAILED line; cleans up its objects.
/// </summary>
public sealed class AceDifferentialAxisProbe : Component
{
	const float SetupSettleSeconds = 1.0f;
	const float SpinUpSeconds = 6.0f;

	readonly List<GameObject> _created = new List<GameObject>();
	readonly List<string> _failures = new List<string>();
	TimeSince _since = 0f;
	int _phase = -1;

	GameObject _engineGo, _tankGo, _boxGo, _diffGo, _wheel0, _wheel1;
	AceEngineComponent _engine;
	AceGearboxComponent _box, _diff;
	Rigidbody _wheel0Body, _wheel1Body;
	Vector3 _diffRight;
	Vector3 _wheel0Start, _wheel1Start;

	protected override void OnStart()
	{
		if ( !Game.IsPlaying ) return;
		if ( !Networking.IsHost )
		{
			AceLog.Info( "[AceDiffAxis] skipped (not host)" );
			_phase = 99;
			return;
		}
		AceLog.Info( "[AceDiffAxis] begin (T differential wheel torque axis: Engine -> Gearbox -> 1Gear-T-S -> hinged wheels)" );
		_since = 0f;
		_phase = 0;
	}

	protected override void OnUpdate()
	{
		if ( _phase < 0 || _phase > 90 ) return;
		_since += Time.Delta;

		if ( _phase == 0 )
		{
			if ( _since < 0.1f ) return;
			_since = 0f;
			SpawnChain();
			_phase = 1;
			return;
		}
		if ( _phase == 1 )
		{
			if ( _since < SetupSettleSeconds ) return;
			_since = 0f;
			AttachHingesAndThrottle();
			_phase = 2;
			return;
		}
		if ( _phase == 2 )
		{
			if ( _since < SpinUpSeconds ) return;
			_since = 0f;
			SampleAndFinish();
			return;
		}
	}

	void SpawnChain()
	{
		AceEngineSpec engineSpec = AceEngineDatabase.Find( "3.2-B4" );
		AceGearboxSpec boxSpec = AceGearboxDatabase.Find( "4Gear-L-S" );
		AceGearboxSpec diffSpec = AceGearboxDatabase.Find( "1Gear-T-S" );
		if ( engineSpec == null || boxSpec == null || diffSpec == null )
		{
			Check( false, "missing engine/gearbox specs" );
			Finish();
			_phase = 97;
			return;
		}

		Vector3 basePos = new Vector3( 0f, 1200f, 3200f );
		Vector3 engineForward = Vector3.Forward;

		// --- engine + fuel tank ---
		_engineGo = BuildPart( "DiffAxis_Engine", basePos, Rotation.Identity, engineSpec.Model, new Vector3( 40f, 30f, 30f ), (float)engineSpec.WeightKg );
		AceSpawner.SpawnEngineProp( _engineGo, "3.2-B4", Connection.Local );
		_engine = _engineGo.GetComponent<AceEngineComponent>();
		_engineGo.WorldRotation = Rotation.Identity;
		FreezeBody( _engineGo );
		Check( _engine != null, "SpawnEngineProp did not add AceEngineComponent" );

		_tankGo = AceSpawner.NewRoot( "DiffAxis_Tank", _engineGo.WorldPosition + engineForward * 5f + new Vector3( 0f, 60f, 0f ), Rotation.Identity );
		_created.Add( _tankGo );
		AceVisuals.BuildScalableFuelTankVisual( _tankGo, 20f, 20f, 20f );
		Rigidbody tankBody = _tankGo.AddComponent<Rigidbody>();
		if ( tankBody != null ) { tankBody.MotionEnabled = false; tankBody.Gravity = false; tankBody.MassOverride = 100f; }
		_tankGo.AddComponent<BoxCollider>();
		AceSpawner.SpawnFuelTankProp( _tankGo, 20f, 20f, 20f, "Petrol", Connection.Local );

		// --- main inline gearbox behind the engine ---
		_boxGo = BuildPart( "DiffAxis_Gearbox", _engineGo.WorldPosition + engineForward * 35f, Rotation.Identity, boxSpec.Model, new Vector3( 24f, 16f, 16f ), (float)boxSpec.WeightKg );
		AceSpawner.SpawnGearboxProp( _boxGo, "4Gear-L-S", Connection.Local );
		_box = _boxGo.GetComponent<AceGearboxComponent>();
		Vector3 engineOut = AceMobilityVisual.EngineOutputWorld( _engineGo );
		Vector3 boxInputOffset = AceMobilityVisual.GearboxInputWorld( _boxGo ) - _boxGo.WorldPosition;
		_boxGo.WorldPosition = engineOut - engineForward * 35f - boxInputOffset;
		FreezeBody( _boxGo );
		if ( _box != null ) _box.ReactionTorqueScale = 0f;
		Check( _box != null, "SpawnGearboxProp did not add main AceGearboxComponent" );

		// --- T-shaped differential, stem (its -Y input) facing the gearbox output ---
		Vector3 boxOutR, boxOutL, boxCenter;
		AceMobilityVisual.GearboxOutputWorlds( _boxGo, out boxOutR, out boxOutL, out boxCenter );
		Vector3 boxDirR = AceMobilityVisual.GearboxOutputDirection( _boxGo, boxOutR, boxCenter );
		Vector3 boxDirL = AceMobilityVisual.GearboxOutputDirection( _boxGo, boxOutL, boxCenter );
		Vector3 outNub = boxOutR;
		Vector3 outDir = boxDirR;
		if ( outDir.x > 0f ) { outNub = boxOutL; outDir = boxDirL; } // rearward output

		_diffGo = BuildPart( "DiffAxis_Differential", outNub + outDir * 35f, Rotation.Identity, diffSpec.Model, new Vector3( 24f, 16f, 16f ), (float)diffSpec.WeightKg );
		AceSpawner.SpawnGearboxProp( _diffGo, "1Gear-T-S", Connection.Local );
		_diff = _diffGo.GetComponent<AceGearboxComponent>();
		Rotation chosenRot = Rotation.FromYaw( 90f );
		_diffGo.WorldRotation = chosenRot;
		Vector3 inputProbe = AceMobilityVisual.GearboxInputWorld( _diffGo ) - _diffGo.WorldPosition;
		if ( inputProbe.Dot( outDir ) > 0f )
		{
			chosenRot = Rotation.FromYaw( -90f );
			_diffGo.WorldRotation = chosenRot;
		}
		Vector3 diffInputOffset = AceMobilityVisual.GearboxInputWorld( _diffGo ) - _diffGo.WorldPosition;
		_diffGo.WorldPosition = outNub + outDir * 35f - diffInputOffset;
		FreezeBody( _diffGo );
		if ( _diff != null ) _diff.ReactionTorqueScale = 0f;
		Check( _diff != null, "SpawnGearboxProp did not add differential AceGearboxComponent" );

		// --- links ---
		AceMobilityLinkResult fuelLink = AceMobilityLink.Link( _engineGo, _tankGo, Connection.Local );
		AceMobilityLinkResult gearLink = AceMobilityLink.Link( _engineGo, _boxGo, Connection.Local );
		AceMobilityLinkResult diffLink = AceMobilityLink.Link( _boxGo, _diffGo, Connection.Local );
		Check( fuelLink != null && fuelLink.Ok, "engine -> tank link failed: " + ( fuelLink != null ? fuelLink.Error : "null" ) );
		Check( gearLink != null && gearLink.Ok, "engine -> gearbox link failed: " + ( gearLink != null ? gearLink.Error : "null" ) );
		Check( diffLink != null && diffLink.Ok, "gearbox -> differential link failed: " + ( diffLink != null ? diffLink.Error : "null" ) );

		// --- two wheels on the differential outputs; one is mirrored 180 deg ---
		Vector3 dOutR, dOutL, dCenter;
		AceMobilityVisual.GearboxOutputWorlds( _diffGo, out dOutR, out dOutL, out dCenter );
		Vector3 dDirR = AceMobilityVisual.GearboxOutputDirection( _diffGo, dOutR, dCenter );
		Vector3 dDirL = AceMobilityVisual.GearboxOutputDirection( _diffGo, dOutL, dCenter );
		_wheel0 = BuildWheel( "DiffAxis_Wheel0", dOutR + dDirR * 40f, Rotation.Identity );
		_wheel1 = BuildWheel( "DiffAxis_Wheel1", dOutL + dDirL * 40f, Rotation.FromYaw( 180f ) );
		_wheel0Body = _wheel0.GetComponent<Rigidbody>();
		_wheel1Body = _wheel1.GetComponent<Rigidbody>();
		_wheel0Start = _wheel0.WorldPosition;
		_wheel1Start = _wheel1.WorldPosition;
		_diffRight = _diffGo.WorldRotation.Right;
		AceMobilityLinkResult wheel0Link = AceMobilityLink.Link( _diffGo, _wheel0, Connection.Local );
		AceMobilityLinkResult wheel1Link = AceMobilityLink.Link( _diffGo, _wheel1, Connection.Local );
		Check( wheel0Link != null && wheel0Link.Ok, "differential -> wheel0 link failed: " + ( wheel0Link != null ? wheel0Link.Error : "null" ) );
		Check( wheel1Link != null && wheel1Link.Ok, "differential -> wheel1 link failed: " + ( wheel1Link != null ? wheel1Link.Error : "null" ) );

		AceLog.Info( $"[AceDiffAxis] setup: diffRight={_diffRight} diffOutR={dOutR} dirR={dDirR} diffOutL={dOutL} dirL={dDirL} wheel0={_wheel0Start} wheel1={_wheel1Start}"
			+ $" | links fuel={( fuelLink != null && fuelLink.Ok )} gear={( gearLink != null && gearLink.Ok )} diff={( diffLink != null && diffLink.Ok )} w0={( wheel0Link != null && wheel0Link.Ok )} w1={( wheel1Link != null && wheel1Link.Ok )}" );
	}

	void AttachHingesAndThrottle()
	{
		if ( _diffGo == null || _wheel0 == null || _wheel1 == null || _engine == null ) { Finish(); _phase = 97; return; }
		AttachHinge( _wheel0, _diffGo );
		AttachHinge( _wheel1, _diffGo );
		_engine.Throttle = 1f;
		_engine.TriggerActiveInput( true );
		AceLog.Info( $"[AceDiffAxis] hinges attached (axle=0,1,0); throttle=1 active={_engine.Active} rpm={_engine.FlywheelRpm:0.#}" );
	}

	void AttachHinge( GameObject wheel, GameObject anchor )
	{
		Vector3 axle = new Vector3( 0f, 1f, 0f ); // world lateral rolling axle
		Rotation frameRot = Rotation.FromToRotation( Vector3.Up, axle );
		HingeJoint hinge = wheel.AddComponent<HingeJoint>();
		hinge.Attachment = Joint.AttachmentMode.LocalFrames;
		hinge.LocalFrame1 = new Transform( Vector3.Zero, wheel.WorldRotation.Inverse * frameRot );
		hinge.LocalFrame2 = new Transform( anchor.WorldTransform.PointToLocal( wheel.WorldPosition ), anchor.WorldRotation.Inverse * frameRot );
		hinge.MinAngle = -7200f;
		hinge.MaxAngle = 7200f;
		hinge.LimitEnabled = false;
		hinge.Friction = 0f;
		hinge.Motor = HingeJoint.MotorMode.Disabled;
		hinge.EnableCollision = false;
		hinge.Body = anchor;
	}

	void SampleAndFinish()
	{
		if ( _engine == null || _diff == null || _wheel0Body == null || _wheel1Body == null || _wheel0 == null || _wheel1 == null )
		{
			Check( false, "drivetrain objects disappeared before sampling" );
			Finish();
			_phase = 97;
			return;
		}

		Vector3 w0 = _wheel0Body.PhysicsBody != null ? _wheel0Body.PhysicsBody.AngularVelocity : Vector3.Zero;
		Vector3 w1 = _wheel1Body.PhysicsBody != null ? _wheel1Body.PhysicsBody.AngularVelocity : Vector3.Zero;
		float w0Drift = _wheel0.WorldPosition.Distance( _wheel0Start );
		float w1Drift = _wheel1.WorldPosition.Distance( _wheel1Start );
		int links = _diff.WheelLinks != null ? _diff.WheelLinks.Count : -1;

		AceLog.Info( $"[AceDiffAxis] after {SpinUpSeconds:0.#}s throttle: rpm={_engine.FlywheelRpm:0.#} diffReq={_diff.RequestedTorque:0.#} diffRight={_diffRight} wheelOmega0={w0} wheelOmega1={w1} drift0={w0Drift:0.##} drift1={w1Drift:0.##} links={links}" );

		Check( MathF.Abs( _diffRight.x ) > 0.9f, $"fixture: differential Right should be longitudinal there (got {_diffRight})" );
		Check( _engine.FlywheelRpm > 1500.0, $"engine should rev past idle on the T differential (rpm={_engine.FlywheelRpm:0.#})" );
		Check( MathF.Abs( w0.y ) > 2.0 || MathF.Abs( w1.y ) > 2.0, $"wheels should spin about the lateral rolling axle (w0={w0}, w1={w1})" );
		Check( MathF.Abs( w0.y ) > 2.0, $"wheel0 should spin about the lateral rolling axle (w0={w0})" );
		Check( MathF.Abs( w1.y ) > 2.0, $"wheel1 should spin about the lateral rolling axle (w1={w1})" );
		Check( Math.Sign( w0.y ) == Math.Sign( w1.y ), $"mirrored wheels should spin the same way (w0={w0}, w1={w1})" );
		Check( MathF.Abs( w0.x ) < 0.5f && MathF.Abs( w1.x ) < 0.5f, $"wheels must not spin/camber about the differential Right axis (w0={w0}, w1={w1})" );
		Check( MathF.Abs( w0.z ) < 0.5f && MathF.Abs( w1.z ) < 0.5f, $"wheels must not spin about the vertical axis (w0={w0}, w1={w1})" );
		Check( links == 2, $"differential should keep both wheel links (links={links})" );
		Check( w0Drift < 2f && w1Drift < 2f, $"hinged wheels should stay on their mounts (drift0={w0Drift:0.##}, drift1={w1Drift:0.##})" );

		Finish();
		_phase = 97;
	}

	GameObject BuildPart( string name, Vector3 position, Rotation rotation, string model, Vector3 fallback, float mass )
	{
		GameObject go = AceSpawner.NewRoot( name, position, rotation );
		_created.Add( go );
		AceMobilityVisual.Build( go, model, fallback );
		Rigidbody body = go.AddComponent<Rigidbody>();
		if ( body != null )
		{
			body.MotionEnabled = false;
			body.Gravity = false;
			body.MassOverride = Math.Max( mass, 1f );
		}
		return go;
	}

	GameObject BuildWheel( string name, Vector3 position, Rotation rotation )
	{
		GameObject go = new GameObject( true, name );
		go.WorldPosition = position;
		go.WorldRotation = rotation;
		_created.Add( go );
		BoxCollider collider = go.AddComponent<BoxCollider>();
		if ( collider != null ) collider.Scale = new Vector3( 20f, 20f, 20f );
		Rigidbody body = go.AddComponent<Rigidbody>();
		if ( body != null )
		{
			body.MotionEnabled = true;
			body.Gravity = false;
			body.MassOverride = 40f;
		}
		return go;
	}

	static void FreezeBody( GameObject go )
	{
		if ( go == null || !go.IsValid() ) return;
		Rigidbody body = go.GetComponent<Rigidbody>();
		if ( body == null ) return;
		body.MotionEnabled = false;
		body.Gravity = false;
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		_failures.Add( failure );
		AceLog.Warning( "[AceDiffAxis] FAIL " + failure );
	}

	void Finish()
	{
		if ( _failures.Count == 0 )
			AceLog.Info( "[AceDiffAxis] PASS (T differential mounted stem-to-gearbox: engine revs, both hinged wheels spin about the lateral rolling axle, mirrored wheel spins the same way, mounts held, links kept)" );
		else
			AceLog.Error( $"[AceDiffAxis] FAILED ({_failures.Count} check(s): {string.Join( "; ", _failures )})" );

		for ( int i = 0; i < _created.Count; i++ )
		{
			GameObject go = _created[i];
			if ( go != null && go.IsValid() ) go.Destroy();
		}
		_created.Clear();
	}
}
