using System;

/// <summary>
/// Countermeasure flare: a hot, short-lived decoy. Ported from ace_flare/init.lua
/// (thermal and radar signature decay linearly with the remaining life, then the
/// entity is removed). The IR seeker treats anything tagged
/// <see cref="AceCombatTags.Flare"/> as a decoy candidate, so a flare deployed near
/// a missile can pull an infrared lock off its target.
///
/// Spawned by AceMissileRack.DeployFlare (host); the lifetime and signature state
/// are synced for clients. A small glowing sphere and a fading point light make the
/// decoy visible in flight (the old placeholder was an invisible collider).
/// </summary>
public sealed class AceFlare : AceEntity
{
	public const string TypeId = "AceFlare";

	[Property, Title( "Life (s)" )]
	public float LifeSeconds { get; set; } = 6f;

	[Property, Title( "Thermal signature (C)" )]
	public float ThermalC { get; set; } = 513f;

	[Property, Title( "Radar signature" )]
	public float RadarSig { get; set; } = 1f;

	[Sync] public float RemainingSeconds { get; set; }
	[Sync] public float CurrentThermalC { get; set; }
	[Sync] public float CurrentRadarSig { get; set; }

	PointLight _light;
	ModelRenderer _renderer;
	TrailRenderer _trail;
	TimeSince _since;

	public override string AceType => TypeId;
	public override bool UniquePerRoot => true;

	protected override void OnStart()
	{
		if ( !Game.IsPlaying ) return;

		_since = 0f;
		RemainingSeconds = LifeSeconds;
		CurrentThermalC = ThermalC;
		CurrentRadarSig = RadarSig;
		AceTags.Mark( GameObject );
		if ( !GameObject.Tags.Has( AceCombatTags.Flare ) ) GameObject.Tags.Add( AceCombatTags.Flare );

		try
		{
			_renderer = GameObject.AddComponent<ModelRenderer>();
			if ( _renderer != null )
			{
				_renderer.Model = Model.Sphere;
				_renderer.Tint = new Color( 1f, 0.82f, 0.5f, 1f );
				Vector3 sphere = Model.Sphere.Bounds.Size;
				if ( sphere.x <= 0.001f || sphere.y <= 0.001f || sphere.z <= 0.001f ) sphere = new Vector3( 1f, 1f, 1f );
				float diameter = 7f;
				GameObject.WorldScale = new Vector3( diameter / sphere.x, diameter / sphere.y, diameter / sphere.z );
			}
		}
		catch ( Exception e )
		{
			AceLog.Warning( $"AceFlare '{GameObject.Name}': visual failed: {e.Message}" );
		}

		try
		{
			_trail = GameObject.AddComponent<TrailRenderer>();
			if ( _trail != null )
			{
				_trail.MaxPoints = 40;
				_trail.PointDistance = 8f;
				_trail.LifeTime = 0.9f;
				_trail.Emitting = true;
				_trail.Opaque = false;
				_trail.CastShadows = false;
				_trail.BlendMode = BlendMode.Lighten;
				_trail.Color = new Gradient(
					new Gradient.ColorFrame( 0f, new Color( 1f, 0.7f, 0.35f, 0.85f ) ),
					new Gradient.ColorFrame( 1f, new Color( 0.8f, 0.35f, 0.12f, 0f ) ) );
				_trail.Width = new Curve(
					new Curve.Frame( 0f, 9f ),
					new Curve.Frame( 1f, 1f ) );
				_trail.Texturing = _trail.Texturing with { Texture = Texture.White, WorldSpace = true };
			}
		}
		catch ( Exception e )
		{
			AceLog.Warning( $"AceFlare '{GameObject.Name}': trail failed: {e.Message}" );
		}

		if ( AceClientConfig.Current.EnableLighting )
		{
			try
			{
				_light = GameObject.AddComponent<PointLight>();
				if ( _light != null )
				{
					_light.LightColor = new Color( 1f, 0.55f, 0.2f );
					_light.Radius = 900f;
					_light.Intensity = 4f;
				}
			}
			catch ( Exception e )
			{
				AceLog.Warning( $"AceFlare '{GameObject.Name}': light failed: {e.Message}" );
			}
		}
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying ) return;
		if ( !Networking.IsHost ) return;

		float life = Math.Max( LifeSeconds, 0.01f );
		RemainingSeconds = Math.Max( life - (float)_since, 0f );
		float fraction = RemainingSeconds / life;
		CurrentThermalC = ThermalC * fraction;
		CurrentRadarSig = RadarSig * fraction;
		if ( _light != null && _light.IsValid() ) _light.Intensity = 4f * fraction;
		if ( _trail != null && _trail.IsValid() ) _trail.Emitting = fraction > 0.05f;

		if ( RemainingSeconds <= 0f ) GameObject.Destroy();
	}
}
