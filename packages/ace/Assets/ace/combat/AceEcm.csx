// Runtime ECM jammer (Damage-owned, task-40), ported from
// lua/entities/ace_ecm/init.lua (MIT License, Copyright (c) 2022 Mr Marty).
// Directional jammer: strength falls off-beam per ACE's formula
// 1/(1+((|pitch|+|yaw|)/10)*3) (AceEcmModel). Consumers: AceTrackingRadar lock
// retention and AceGuidance live-seeker lock retention (host-side rolls).
using System;

/// <summary>Directional ECM jammer. Place on the protected airframe/prop.</summary>
public sealed class AceEcm : AceEntity
{
	public const string TypeId = "AceEcm";

	[Property, Title( "Active" )]
	public bool Active { get; set; } = true;

	[Sync, Title( "Jamming" )]
	public bool IsJamming { get; set; }

	[Property, Title( "Jam direction (local)" )]
	public Vector3 JamDirectionLocal { get; set; } = new Vector3( 1f, 0f, 0f );

	[Property, Title( "Jam strength scale" )]
	public float JamStrengthScale { get; set; } = 1f;

	public override string AceType => TypeId;
	public override bool UniquePerRoot => true;

	protected override void OnStart()
	{
		base.OnStart();
		IsJamming = Active;
	}

	/// <summary>Host-side toggle (synced via IsJamming).</summary>
	public bool SetActive( bool on )
	{
		if ( !Networking.IsHost ) return false;
		Active = on;
		IsJamming = on;
		NotifyChanged( "ecm-state" );
		return true;
	}

	/// <summary>
	/// Computes jamming strength against a radar/seeker at fromPosition (inches):
	/// off-boresight angles from this jammer's beam direction through AceEcmModel.
	/// </summary>
	public bool TryGetJamStrength( Vector3 fromPositionIn, out double strength )
	{
		strength = 0.0;
		if ( !IsJamming ) return false;

		Vector3 jamDir = GameObject.WorldRotation * JamDirectionLocal;
		if ( jamDir.LengthSquared < 0.0001f )
			jamDir = GameObject.WorldRotation.Forward;
		jamDir = jamDir.Normal;

		Vector3 toFrom = fromPositionIn - GameObject.WorldPosition;
		double dist = toFrom.Length;
		if ( dist < 0.001 ) return false;
		Vector3 dirN = toFrom.Normal;

		double pitchDeg, yawDeg;
		AceMissileSeeker.LocalAnglesDeg(
			jamDir.x, jamDir.y, jamDir.z,
			dirN.x, dirN.y, dirN.z,
			out pitchDeg, out yawDeg );

		strength = AceDamageRoundTypes.Clamp(
			AceEcmModel.JamStrength( pitchDeg, yawDeg ) * JamStrengthScale, 0.0, 1.0 );
		return true;
	}
}
