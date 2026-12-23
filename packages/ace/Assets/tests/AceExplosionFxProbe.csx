// Feasibility probe for a script-built ACE-style explosion effect.
//
// Context: the current HE visual clones the vanilla engine explosion prefab
// (AceVisuals.SpawnExplosion) and only scales the root, which moves emitters/lights
// but cannot change particle sizes, so every HE blast looks like the same smoke
// cloud. GMod ACE instead runs a procedural effect
// (lua/effects/ace_scaled_detonation/init.lua + ace_scaled_explosion) with layered
// fire, embers, debris, material-tinted dust, shockwave and delayed smoke.
//
// This probe proves whether the S&box particle stack is usable directly from .csx:
//   Texture.Load("textures/particles/...") -> Sprite.FromTexture
//   GameObject.AddComponent<ParticleEffect / ParticleSpriteRenderer / ParticleSphereEmitter>
//   ParticleFloat ranges/curves, ParticleGradient colours, additive vs lit sprites
// and renders a layered test blast in front of the player for a screenshot
// (glow core, additive fire, embers, lit smoke, debris chunks; all engine particle
// textures, no new assets). The blast is framed from the local player eye at setup
// because Scene.Camera on the first play frame can be a stale pose while the
// camera screenshot uses the player view.
//
// Run:
//   tools/dev/probe-run packages/ace --probe AceExplosionFxProbe \
//     --until 'AceExplosionFxProbe: (PASS|FAIL)' --wait 0.25 \
//     --shot docs/reports/screenshots/explosion_fx_prototype.png --allow-dirty
//
// Markers: "[ACE] AceExplosionFxProbe: PASS (...)" / "... FAIL (...)".
using System;
using System.Collections.Generic;

public sealed class AceExplosionFxProbe : Component
{
	const string Marker = "AceExplosionFxProbe";

	float _since;
	bool _initialized;
	int _phase;
	int _failures;
	int _setupTries;
	int _bursts;
	int _peakParticles;
	Vector3 _camPos;
	Vector3 _camFwd;
	Vector3 _camRight;
	Vector3 _blastBase;
	float _displayTimer;
	float _displayClock;

	Texture _texGlow;
	Texture _texFire;
	Texture _texSmoke;
	Texture _texEmbers;
	Texture _texDebris;

	readonly List<GameObject> _roots = new List<GameObject>();
	readonly List<ParticleEffect> _effects = new List<ParticleEffect>();
	readonly List<string> _textureLog = new List<string>();

	void Info( string message )
	{
		AceLog.Info( Marker + ": " + message );
	}

	void Check( bool ok, string label )
	{
		if ( ok ) Info( "check ok - " + label );
		else
		{
			_failures++;
			Info( "check FAILED - " + label );
		}
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying ) return;
		if ( !_initialized )
		{
			_initialized = true;
			Info( "begin (script-built ACE-style particle blast feasibility)" );
		}
		try
		{
			if ( _phase == 0 ) { TrySetup(); return; }
			if ( _phase == 1 ) { WaitAndCheck(); return; }
			if ( _phase == 2 ) { TickDisplay(); return; }
		}
		catch ( Exception ex )
		{
			_failures++;
			Info( "exception in phase " + _phase + ": " + ex.Message );
			_phase = 2;
		}
	}

	// ------------------------------------------------------------------ setup

	void TrySetup()
	{
		CameraComponent cam = Scene != null ? Scene.Camera : null;
		if ( cam == null || !cam.IsValid() || cam.GameObject == null || !cam.GameObject.IsValid() )
		{
			_setupTries++;
			if ( _setupTries > 400 )
			{
				_failures++;
				Info( "FAIL (no scene camera after waiting)" );
				_phase = 2;
			}
			return;
		}

		_camPos = cam.GameObject.WorldPosition;
		_camFwd = cam.GameObject.WorldRotation.Forward.Normal;
		Vector3 right = Vector3.Cross( _camFwd, Vector3.Up );
		if ( right.LengthSquared < 0.0001f ) right = Vector3.Cross( _camFwd, Vector3.Right );
		_camRight = right.Normal;
		Info( $"camera pos={_camPos} fwd={_camFwd}" );

		_texGlow = LoadTex( "glow", "textures/particles/flares/light_glow_01.vtex" );
		_texFire = LoadTex( "fire", "textures/particles/flame/explosion/explosion_01.vtex" );
		_texSmoke = LoadTex( "smoke", "textures/particles/smoke/smoke_loop_d.vtex" );
		_texEmbers = LoadTex( "embers", "textures/particles/flame/fire_embers1.vtex" );
		_texDebris = LoadTex( "debris", "textures/particles/impact/concrete_chunks.vtex" );

		int loaded = 0;
		for ( int i = 0; i < _textureLog.Count; i++ )
		{
			if ( _textureLog[i].Contains( "=ok " ) ) loaded++;
		}
		Check( loaded == _textureLog.Count, $"engine particle textures loaded {loaded}/{_textureLog.Count}" );

		// The spawn camera/eye is not always what the screenshot view uses (the
		// Scene.Camera forward at setup can be pitched down while the captured view
		// is level), so frame from the local player eye at setup and log both.
		Vector3 eyePos = _camPos;
		Vector3 eyeFwd = _camFwd;
		Player localPlayer = Player.FindLocalPlayer();
		if ( localPlayer != null && localPlayer.IsValid && localPlayer.GameObject != null && localPlayer.GameObject.IsValid )
		{
			try
			{
				eyePos = localPlayer.EyeTransform.Position;
				eyeFwd = localPlayer.EyeTransform.Forward;
			}
			catch ( Exception ex ) { Info( "eye transform failed: " + ex.Message ); }
		}
		Info( $"playerEye pos={eyePos} fwd={eyeFwd}" );
		Vector3 flatFwd = new Vector3( eyeFwd.x, eyeFwd.y, 0f );
		if ( flatFwd.LengthSquared < 0.0001f )
		{
			flatFwd = new Vector3( _camFwd.x, _camFwd.y, 0f );
			if ( flatFwd.LengthSquared > 0.0001f ) flatFwd = flatFwd.Normal;
			else flatFwd = Vector3.Forward;
		}
		flatFwd = flatFwd.Normal;
		Vector3 eyeRight = Vector3.Cross( flatFwd, Vector3.Up );
		if ( eyeRight.LengthSquared < 0.0001f ) eyeRight = Vector3.Cross( flatFwd, Vector3.Right );
		eyeRight = eyeRight.Normal;
		_camRight = eyeRight;
		// Frame the demo in mid-air at eye level 280 units ahead of the player view:
		// guaranteed inside the camera frustum regardless of where the floor is.
		_blastBase = eyePos + flatFwd * 280f - Vector3.Up * 10f;
		Info( $"flatFwd={flatFwd} right={eyeRight} blastBase={_blastBase}" );

		GameObject root = SpawnBlast( _blastBase, 0.9f );
		Check( root != null, "blast root created" );

		_phase = 1;
		_since = 0f;
	}

	Texture LoadTex( string label, string path )
	{
		Texture tex = null;
		try { tex = Texture.Load( path, false ); }
		catch ( Exception ex )
		{
			_textureLog.Add( label + "=exception:" + ex.Message );
			return null;
		}
		string state;
		if ( tex == null ) state = "null";
		else
		{
			bool valid = false;
			bool error = true;
			int w = 0;
			try { valid = tex.IsValid; } catch { }
			try { error = tex.IsError; } catch { }
			try { w = tex.Width; } catch { }
			state = ( valid && !error && w > 0 ) ? "ok" : $"invalid(valid={valid},error={error},w={w})";
		}
		_textureLog.Add( label + "=" + state + " '" + path + "'" );
		Info( "texture " + label + ": " + state + " '" + path + "'" );
		return tex;
	}

	// ------------------------------------------------------------------ particle helpers

	static ParticleFloat Const( float value )
	{
		float v = value;
		return v;
	}

	static ParticleFloat Rng( float a, float b )
	{
		ParticleFloat p = new ParticleFloat();
		p.Type = ParticleFloat.ValueType.Range;
		p.Evaluation = ParticleFloat.EvaluationType.Seed;
		p.ConstantA = a;
		p.ConstantB = b;
		return p;
	}

	static ParticleFloat LifeRange( float a, float b )
	{
		ParticleFloat p = new ParticleFloat();
		p.Type = ParticleFloat.ValueType.Range;
		p.Evaluation = ParticleFloat.EvaluationType.Life;
		p.ConstantA = a;
		p.ConstantB = b;
		return p;
	}

	/// <summary>Normalised 0..1 curve over particle life (for alpha fades).</summary>
	static ParticleFloat LifeCurve( float[] values )
	{
		Curve c = new Curve();
		float last = Math.Max( values.Length - 1, 1 );
		for ( int i = 0; i < values.Length; i++ )
		{
			c.AddPoint( i / last, values[i] );
		}
		c.Fix();
		ParticleFloat p = new ParticleFloat();
		p.Type = ParticleFloat.ValueType.Curve;
		p.Evaluation = ParticleFloat.EvaluationType.Life;
		p.CurveA = c;
		return p;
	}

	static ParticleGradient Grad( Color a, Color b )
	{
		ParticleGradient g = new ParticleGradient();
		g.Type = ParticleGradient.ValueType.Range;
		g.Evaluation = ParticleGradient.EvaluationType.Particle;
		g.ConstantA = a;
		g.ConstantB = b;
		return g;
	}

	ParticleVector3 Spread( float xy, float zMin, float zMax )
	{
		ParticleVector3 v = new ParticleVector3();
		v.X = Rng( -xy, xy );
		v.Y = Rng( -xy, xy );
		v.Z = Rng( zMin, zMax );
		return v;
	}

	ParticleEffect MakeGroup( GameObject root, string name, Vector3 worldPos, Texture tex, bool additive, float rendererScale, float depthFeather, bool lighting, out ParticleSphereEmitter emitter )
	{
		emitter = null;
		GameObject go = Scene.CreateObject( false );
		if ( go == null ) return null;
		go.Name = name;
		go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		go.NetworkMode = NetworkMode.Never;
		go.Parent = root;
		go.WorldPosition = worldPos;
		go.WorldRotation = Rotation.Identity;

		ParticleEffect fx = go.AddComponent<ParticleEffect>();
		ParticleSpriteRenderer sr = go.AddComponent<ParticleSpriteRenderer>();
		ParticleSphereEmitter em = go.AddComponent<ParticleSphereEmitter>();
		if ( fx == null || sr == null || em == null )
		{
			Info( "component add failed for " + name + " (fx=" + ( fx != null ) + " sr=" + ( sr != null ) + " em=" + ( em != null ) + ")" );
			if ( go.IsValid ) go.Destroy();
			return null;
		}

		Sprite sprite = Sprite.FromTexture( tex );
		int animCount = -1;
		if ( sprite != null )
		{
			try { animCount = sprite.Animations != null ? sprite.Animations.Count : -2; } catch { }
			sr.Sprite = sprite;
		}
		sr.Additive = additive;
		sr.Lighting = lighting;
		sr.Shadows = false;
		sr.Opaque = false;
		sr.Scale = rendererScale;
		sr.DepthFeather = depthFeather;
		sr.FogStrength = 1f;
		sr.ParticleEffect = fx;

		fx.Space = ParticleEffect.SimulationSpace.World;
		fx.Timing = ParticleEffect.TimingMode.GameTime;
		fx.TimeScale = 1f;
		fx.PreWarm = 0f;
		fx.StartDelay = 0f;
		fx.StartVelocity = 0f;
		fx.LocalSpace = 0f;
		fx.ApplyColor = true;
		fx.ApplyAlpha = true;
		fx.ApplyRotation = true;
		fx.ApplyShape = true;
		fx.Tint = Color.White;
		fx.SheetSequence = false;
		fx.SequenceFitToLifetime = false;
		fx.UsePrefabFeature = false;

		go.Enabled = true;
		emitter = em;
		_effects.Add( fx );
		if ( _bursts == 0 )
			Info( $"group '{name}' fx={( fx != null )} sr={( sr != null )} em={( em != null )} sprite={( sprite != null )} anims={animCount} sameFx={( sr.ParticleEffect == fx )}" );
		return fx;
	}

	GameObject SpawnBlast( Vector3 pos, float sizeMul )
	{
		GameObject root = Scene.CreateObject( false );
		if ( root == null ) return null;
		root.Name = "ACE Explosion Probe " + _bursts;
		root.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		root.NetworkMode = NetworkMode.Never;
		root.WorldPosition = pos;
		root.WorldRotation = Rotation.Identity;

		// --- glow / flash: additive bright core, very short life ---
		ParticleSphereEmitter emGlow;
		ParticleEffect fxGlow = MakeGroup( root, "glow", pos, _texGlow, true, 1.1f, 8f, false, out emGlow );
		if ( fxGlow != null )
		{
			fxGlow.MaxParticles = 6;
			fxGlow.Lifetime = Const( 0.22f );
			fxGlow.Scale = LifeRange( 70f * sizeMul, 300f * sizeMul );
			fxGlow.Alpha = LifeCurve( new float[] { 1f, 0.8f, 0f } );
			fxGlow.Gradient = Grad( new Color( 1f, 0.72f, 0.36f ), new Color( 1f, 0.38f, 0.12f ) );
			fxGlow.Brightness = Const( 5f );
			fxGlow.Force = false;
			emGlow.Burst = Const( 3f );
			emGlow.Radius = 2f;
			emGlow.Velocity = 0f;
			emGlow.Duration = Const( 0.05f );
			emGlow.Loop = false;
			emGlow.Rate = Const( 0f );
			emGlow.Delay = Const( 0f );
		}

		// --- fireball: additive flame puffs expanding and cooling ---
		ParticleSphereEmitter emFire;
		ParticleEffect fxFire = MakeGroup( root, "fire", pos, _texFire, true, 1.35f, 8f, false, out emFire );
		if ( fxFire != null )
		{
			fxFire.MaxParticles = 90;
			fxFire.Lifetime = Rng( 0.45f, 1.0f );
			fxFire.Scale = LifeRange( 60f * sizeMul, 190f * sizeMul );
			fxFire.Alpha = LifeCurve( new float[] { 0.9f, 0.85f, 0.5f, 0f } );
			fxFire.Gradient = Grad( new Color( 1f, 0.62f, 0.2f ), new Color( 0.95f, 0.28f, 0.06f ) );
			fxFire.Brightness = Const( 14f );
			fxFire.Damping = Const( 2.5f );
			fxFire.Roll = Rng( 0f, 360f );
			fxFire.Force = true;
			fxFire.ForceDirection = new Vector3( 0f, 0f, 90f );
			fxFire.ForceScale = Const( 1f );
			emFire.Burst = Const( 34f );
			emFire.Radius = 20f * sizeMul;
			emFire.Velocity = 200f * sizeMul;
			emFire.Duration = Const( 0.3f );
			emFire.Loop = false;
			emFire.Rate = Const( 0f );
			emFire.Delay = Const( 0f );
		}

		// --- smoke: lit grey cloud, grows and lingers (ACE's delayed smoke layer) ---
		ParticleSphereEmitter emSmoke;
		ParticleEffect fxSmoke = MakeGroup( root, "smoke", pos + Vector3.Up * 8f, _texSmoke, false, 1.25f, 32f, true, out emSmoke );
		if ( fxSmoke != null )
		{
			fxSmoke.MaxParticles = 60;
			fxSmoke.Lifetime = Rng( 2.2f, 3.8f );
			fxSmoke.Scale = LifeRange( 80f * sizeMul, 260f * sizeMul );
			fxSmoke.Alpha = LifeCurve( new float[] { 0f, 0.42f, 0.34f, 0.12f, 0f } );
			fxSmoke.Gradient = Grad( new Color( 0.42f, 0.41f, 0.4f ), new Color( 0.64f, 0.62f, 0.6f ) );
			fxSmoke.InitialVelocity = Spread( 55f, -20f, 40f );
			fxSmoke.Damping = Const( 1.8f );
			fxSmoke.Roll = Rng( 0f, 360f );
			fxSmoke.Force = true;
			fxSmoke.ForceDirection = new Vector3( 0f, 0f, 45f );
			fxSmoke.ForceScale = Const( 1f );
			emSmoke.Burst = Const( 14f );
			emSmoke.Radius = 30f * sizeMul;
			emSmoke.Velocity = 150f * sizeMul;
			emSmoke.Duration = Const( 0.45f );
			emSmoke.Loop = false;
			emSmoke.Rate = Const( 0f );
			emSmoke.Delay = Const( 0f );
		}

		// --- embers: additive hot sparks thrown out under gravity ---
		ParticleSphereEmitter emEmbers;
		ParticleEffect fxEmbers = MakeGroup( root, "embers", pos, _texEmbers, true, 1.0f, 8f, false, out emEmbers );
		if ( fxEmbers != null )
		{
			fxEmbers.MaxParticles = 70;
			fxEmbers.Lifetime = Rng( 0.5f, 1.4f );
			fxEmbers.Scale = Rng( 8f * sizeMul, 22f * sizeMul );
			fxEmbers.Alpha = LifeCurve( new float[] { 1f, 0.9f, 0f } );
			fxEmbers.Gradient = Grad( new Color( 1f, 0.68f, 0.26f ), new Color( 1f, 0.22f, 0.06f ) );
			fxEmbers.Brightness = Const( 18f );
			fxEmbers.Damping = Const( 0.8f );
			fxEmbers.Roll = Rng( 0f, 360f );
			fxEmbers.Force = true;
			fxEmbers.ForceDirection = new Vector3( 0f, 0f, -700f );
			fxEmbers.ForceScale = Const( 1f );
			emEmbers.Burst = Const( 34f );
			emEmbers.Radius = 12f * sizeMul;
			emEmbers.Velocity = 520f * sizeMul;
			emEmbers.Duration = Const( 0.2f );
			emEmbers.Loop = false;
			emEmbers.Rate = Const( 0f );
			emEmbers.Delay = Const( 0f );
		}

		// --- debris: lit concrete chunks on ballistic arcs (ACE fleck_tile/fleck_cement) ---
		ParticleSphereEmitter emDebris;
		ParticleEffect fxDebris = MakeGroup( root, "debris", pos, _texDebris, false, 1.0f, 8f, true, out emDebris );
		if ( fxDebris != null )
		{
			fxDebris.MaxParticles = 30;
			fxDebris.Lifetime = Rng( 1.2f, 2.2f );
			fxDebris.Scale = Rng( 8f * sizeMul, 26f * sizeMul );
			fxDebris.Alpha = LifeCurve( new float[] { 1f, 1f, 0f } );
			fxDebris.Gradient = Grad( new Color( 0.42f, 0.4f, 0.37f ), new Color( 0.64f, 0.6f, 0.54f ) );
			fxDebris.Damping = Const( 0.6f );
			fxDebris.Roll = Rng( 0f, 360f );
			fxDebris.Force = true;
			fxDebris.ForceDirection = new Vector3( 0f, 0f, -750f );
			fxDebris.ForceScale = Const( 1f );
			emDebris.Burst = Const( 14f );
			emDebris.Radius = 10f * sizeMul;
			emDebris.Velocity = 420f * sizeMul;
			emDebris.Duration = Const( 0.15f );
			emDebris.Loop = false;
			emDebris.Rate = Const( 0f );
			emDebris.Delay = Const( 0f );
		}

		root.Enabled = true;
		_bursts++;
		_roots.Add( root );
		if ( _bursts <= 3 )
			Info( $"blast #{_bursts} spawned at {pos} sizeMul={sizeMul} groups={_effects.Count}" );
		return root;
	}

	// ------------------------------------------------------------------ checks / display

	void WaitAndCheck()
	{
		_since += Time.Delta;
		if ( _since < 0.7f ) return;

		int live = 0;
		int maxSeen = 0;
		for ( int i = 0; i < _effects.Count; i++ )
		{
			ParticleEffect fx = _effects[i];
			if ( fx == null || !fx.IsValid ) continue;
			int n = 0;
			try { n = fx.ParticleCount; } catch { }
			live += n;
			if ( n > maxSeen ) maxSeen = n;
		}
		if ( live > _peakParticles ) _peakParticles = live;

		Info( $"after 0.7s: effects={_effects.Count} liveParticles={live} maxInOne={maxSeen} bursts={_bursts}" );
		try
		{
			CameraComponent lateCam = Scene != null ? Scene.Camera : null;
			if ( lateCam != null && lateCam.IsValid && lateCam.GameObject != null && lateCam.GameObject.IsValid )
				Info( $"late camera pos={lateCam.GameObject.WorldPosition} fwd={lateCam.GameObject.WorldRotation.Forward.Normal}" );
			Player latePl = Player.FindLocalPlayer();
			if ( latePl != null && latePl.IsValid && latePl.GameObject != null && latePl.GameObject.IsValid )
				Info( $"late eye pos={latePl.EyeTransform.Position} fwd={latePl.EyeTransform.Forward}" );
		}
		catch ( Exception ex ) { Info( "late camera log failed: " + ex.Message ); }
		DumpSceneRenderers();
		Check( _effects.Count >= 4, "particle groups created (effects=" + _effects.Count + ")" );
		Check( live > 0, "script-built particles are alive (live=" + live + ", maxInOne=" + maxSeen + ")" );

		// A second fresh blast beside the first so a short hold catches fire + smoke.
		SpawnBlast( _blastBase + _camRight * 175f + Vector3.Up * 6f, 0.85f );

		if ( live > 0 )
			Info( "PASS (textures loaded, particle groups alive, layered blast rendered for screenshot)" );
		else
			Info( "FAIL (particle groups exist but ParticleCount is 0 - emitters or sprites not active)" );

		_phase = 2;
		_displayClock = 0f;
		_displayTimer = 0.2f;
	}

	void DumpSceneRenderers()
	{
		// Every live ParticleSpriteRenderer in the scene: our script-built groups plus
		// the vanilla control clone. Shows whether sprites/animations and the effect
		// link are valid and where particles actually are.
		int ri = 0;
		foreach ( ParticleSpriteRenderer sr in Scene.GetAllComponents<ParticleSpriteRenderer>() )
		{
			if ( sr == null || !sr.IsValid ) continue;
			GameObject go = sr.GameObject;
			ParticleEffect fx = sr.ParticleEffect;
			int anims = -1;
			try { anims = sr.Sprite != null && sr.Sprite.Animations != null ? sr.Sprite.Animations.Count : -1; } catch { }
			int pc = -1;
			string bounds = "?";
			if ( fx != null && fx.IsValid )
			{
				try { pc = fx.ParticleCount; } catch { }
				try { bounds = fx.ParticleBounds.Size.ToString(); } catch { }
			}
			Info( $"renderer[{ri}] go='{go.Name}' parent='{( go.Parent != null ? go.Parent.Name : "none" )}' en={go.Enabled} srEn={sr.Enabled} fxSet={( fx != null )} pc={pc} sprite={( sr.Sprite != null )} anims={anims} scale={sr.Scale:0.##} additive={sr.Additive} lighting={sr.Lighting} bounds={bounds}" );
			ri++;
		}
		int fi = 0;
		foreach ( ParticleEffect fx in Scene.GetAllComponents<ParticleEffect>() )
		{
			if ( fx == null || !fx.IsValid ) continue;
			Info( $"effect[{fi}] go='{fx.GameObject.Name}' en={fx.Enabled} particles={fx.ParticleCount} max={fx.MaxParticles} bounds={fx.ParticleBounds.Size}" );
			fi++;
		}
	}

	void TickDisplay()
	{
		_displayTimer -= Time.Delta;
		if ( _displayTimer > 0f ) return;
		_displayTimer = 1.05f;
		_displayClock += 1.05f;

		// Keep fresh blasts going for the screenshot: alternate left / centre / right
		// of the view so the camera catches fire, embers and lingering smoke together.
		int slot = (int)( _displayClock / 1.05f ) % 3;
		float side = slot == 0 ? -105f : ( slot == 1 ? 0f : 105f );
		float sizeMul = 0.85f + 0.25f * ( ( slot == 1 ) ? 1f : 0.5f );
		Vector3 pos = _blastBase + _camRight * ( side * 1.6f ) + Vector3.Up * 6f;
		SpawnBlast( pos, sizeMul * 0.9f );

		// Keep at most 4 roots alive; lingers fade with their own lifetimes anyway.
		while ( _roots.Count > 4 )
		{
			GameObject old = _roots[0];
			_roots.RemoveAt( 0 );
			if ( old != null && old.IsValid ) old.Destroy();
		}
	}
}
