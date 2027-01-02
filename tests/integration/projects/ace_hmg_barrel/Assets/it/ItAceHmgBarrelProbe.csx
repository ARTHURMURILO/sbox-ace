using System;
using System.Collections.Generic;

/// <summary>
/// Live check that HMG normal (long-barrel) guns keep the long-barrel bodygroup after spawn
/// when Wiremod Port is installed. Wiremod Port's WmWirePart replaces the renderer model with
/// its part cube on its first update; ACE's WmAceVisualGuard restores the real ACE model, and
/// assigning Model resets bodygroups to the short default unless the guard restores the
/// captured bodygroup mask too.
///
/// Spawns the same way AceCombatTool does (BuildGunVisual with the long-barrel choice, then
/// SpawnGunPropWithWire / SpawnGunProp, then ApplyGunFeel), once with Wiremod companions and
/// once without, for a normal and a shortened HMG. Logs "[ACEHmgBarrel]" and ends PASS/FAILED.
/// </summary>
public sealed class ItAceHmgBarrelProbe : Component
{
	sealed class GunCase
	{
		public string Label = "";
		public string GunId = "";
		public bool Long;
		public bool WithWire;
		public GameObject Root;
		public AceGun Gun;
		public ModelRenderer Renderer;
		public int BodyGroupAtBuild = -99;
		public int BodyGroupNow = -99;
		public bool ModelReal;
		public bool HasWirePart;
		public bool HasWireGun;
		public bool Spawned;
		public string Error = "";
	}

	Connection _owner;
	readonly List<GunCase> _cases = new List<GunCase>();
	readonly List<GameObject> _created = new List<GameObject>();
	readonly List<string> _failures = new List<string>();
	TimeSince _since = 0f;
	int _phase = -1;
	int _updates;

	protected override void OnStart()
	{
		if ( !Game.IsPlaying ) return;
		if ( !Networking.IsHost )
		{
			Log.Info( "[ACEHmgBarrel] not the host; this probe runs on the host only." );
			_phase = 99;
			return;
		}
		_owner = Connection.Local;
		SpawnCase( "40mm-long-wire", "40mmHMG", true );
		SpawnCase( "40mm-short-wire", "40mmHMGShort", true );
		SpawnCase( "30mm-long-wire", "30mmHMG", true );
		SpawnCase( "40mm-long-nowire", "40mmHMG", false );
		SpawnCase( "40mm-short-nowire", "40mmHMGShort", false );
		_phase = 0;
		_since = 0f;
	}

	protected override void OnUpdate()
	{
		if ( _phase == 0 )
		{
			// Wait several update frames: WmWirePart swaps the renderer for its cube on
			// its first update, and WmAceGun's visual guard restores the real model (and
			// bodygroups) later in that update sequence. A wall-clock wait alone can fire
			// before the restore on a hitching first frame.
			_updates++;
			if ( _updates < 4 && _since < 15f ) return;
			_phase = 1;
			Verify();
			Finish();
		}
	}

	void SpawnCase( string label, string gunId, bool withWire )
	{
		var c = new GunCase { Label = label, GunId = gunId, WithWire = withWire };
		_cases.Add( c );
		AceGunData data = AceGunDatabase.Get( gunId );
		if ( data == null ) { Fail( label + ": unknown gun id '" + gunId + "'" ); return; }
		AceGunClassData cls = data.GetClass();
		if ( cls == null || !cls.HasLongBarrel ) { Fail( label + ": gun class has no longbarrel bodygroup" ); return; }

		bool longBarrel = AceVisuals.ShouldUseLongBarrel( gunId );
		c.Long = longBarrel;
		Vector3 pos = new Vector3( 500f + _cases.Count * 180f, 0f, 3200f );
		GameObject root = AceSpawner.NewRoot( "HmgBarrel_" + label, pos, Rotation.Identity );
		if ( root == null ) { Fail( label + ": NewRoot returned null" ); return; }
		c.Root = root;
		_created.Add( root );

		AceVisualBuild build = AceVisuals.BuildGunVisual( root, data, longBarrel );
		if ( !build.Loaded || build.FallbackCube )
		{
			c.Error = "gun model missing (" + build.Error + ")";
			Fail( label + ": gun model did not load (" + build.Error + ")" );
		}
		c.Renderer = root.GetComponentInChildren<ModelRenderer>( true );
		if ( c.Renderer != null ) c.BodyGroupAtBuild = c.Renderer.GetBodyGroup( cls.LongBarrelIndex );

		var body = root.AddComponent<Rigidbody>();
		if ( body != null )
		{
			body.MotionEnabled = false;
			body.Gravity = false;
			body.MassOverride = MathF.Max( (float)data.WeightKg, 1f );
		}

		string round = AceInfo.DefaultRound( data );
		int magSize = AceInfo.MagazineSize( data );
		AceAmmoLoadout loadout = new AceAmmoLoadout();
		AceSpawnResult res = withWire
			? AceSpawner.SpawnGunPropWithWire( root, data.Id, round, loadout, magSize, _owner )
			: AceSpawner.SpawnGunProp( root, data.Id, round, loadout, magSize, _owner );
		c.Spawned = res != null && res.Success;
		if ( !c.Spawned ) { c.Error = res != null ? res.FailureReason : "null result"; Fail( label + ": spawn failed: " + c.Error ); return; }

		c.Gun = root.GetComponent<AceGun>();
		if ( c.Gun != null )
		{
			c.Gun.MaxAmmo = magSize;
			c.Gun.AmmoCount = 0;
			c.Gun.ApplyLoadout( loadout );
			AceCombatTool.ApplyGunFeel( c.Gun, data, longBarrel, true );
		}
		else Fail( label + ": spawned root has no AceGun" );

		c.HasWirePart = root.GetComponent<WmWirePart>() != null;
		c.HasWireGun = root.GetComponent<WmAceGun>() != null;
		Log.Info( "[ACEHmgBarrel] spawned " + label + " gun=" + gunId + " longBarrel=" + longBarrel + " withWire=" + withWire
			+ " model=" + build.AssetPath + " fallbackCube=" + build.FallbackCube + " bodygroupAtBuild=" + c.BodyGroupAtBuild
			+ " expectedLongBodygroup=" + cls.LongBarrelSubmodel + " bodygroupIndex=" + cls.LongBarrelIndex
			+ " WmWirePart=" + c.HasWirePart + " WmAceGun=" + c.HasWireGun );
	}

	void Verify()
	{
		foreach ( GunCase c in _cases )
		{
			if ( c.Root == null || !c.Root.IsValid() ) { Fail( c.Label + ": root disappeared" ); continue; }
			AceGunData data = AceGunDatabase.Get( c.GunId );
			AceGunClassData cls = data != null ? data.GetClass() : null;
			if ( cls == null ) continue;
			if ( c.Renderer == null || !c.Renderer.IsValid() ) c.Renderer = c.Root.GetComponentInChildren<ModelRenderer>( true );
			if ( c.Renderer == null ) { Fail( c.Label + ": no ModelRenderer after spawn" ); continue; }

			Model currentModel = c.Renderer.Model;
			bool modelCube = currentModel != null && currentModel == Model.Cube;
			bool modelBad = currentModel == null || !currentModel.IsValid() || currentModel.IsError;
			c.ModelReal = !modelCube && !modelBad;
			bool hasBodyGroups = false;
			string probeError = "";
			try { hasBodyGroups = c.Renderer.HasBodyGroups; } catch ( Exception ex ) { probeError += "HasBodyGroups:" + ex.Message; }
			if ( hasBodyGroups )
			{
				try { c.BodyGroupNow = c.Renderer.GetBodyGroup( cls.LongBarrelIndex ); }
				catch ( Exception ex ) { c.BodyGroupNow = -1; probeError += " GetBodyGroup:" + ex.Message; }
			}
			else c.BodyGroupNow = -1;
			int expected = c.Long ? cls.LongBarrelSubmodel : 0;
			Log.Info( "[ACEHmgBarrel] check " + c.Label + " gun=" + c.GunId + " long=" + c.Long + " bodygroupAtBuild=" + c.BodyGroupAtBuild
				+ " bodygroupNow=" + c.BodyGroupNow + " expected=" + expected + " modelReal=" + c.ModelReal + " modelCube=" + modelCube + " modelBad=" + modelBad + " hasBodyGroups=" + hasBodyGroups
				+ " wirePart=" + ( c.Root.GetComponent<WmWirePart>() != null ) + " wireGun=" + ( c.Root.GetComponent<WmAceGun>() != null )
				+ " gunLongBarrel=" + ( c.Gun != null && c.Gun.LongBarrel ) + " renderer=" + c.Renderer.GameObject.Name + ( probeError.Length > 0 ? " ERR=" + probeError : "" ) );

			Check( c.BodyGroupAtBuild == expected, c.Label + ": bodygroup right after BuildGunVisual was " + c.BodyGroupAtBuild + ", expected " + expected );
			Check( c.BodyGroupNow == expected, c.Label + ": bodygroup after spawn/updates is " + c.BodyGroupNow + ", expected " + expected + " (long-barrel bodygroup was reset)" );
			Check( c.ModelReal, c.Label + ": renderer model is missing/cube after updates" );
			if ( c.WithWire ) Check( c.Root.GetComponent<WmWirePart>() != null && c.Root.GetComponent<WmAceGun>() != null, c.Label + ": Wiremod Port companions missing from the spawn" );
			else Check( c.Root.GetComponent<WmWirePart>() == null, c.Label + ": unexpected WmWirePart on the no-wire case" );
			if ( c.Gun != null ) Check( c.Gun.LongBarrel == c.Long, c.Label + ": AceGun.LongBarrel=" + c.Gun.LongBarrel + ", expected " + c.Long );
		}
	}

	void Cleanup()
	{
		for ( int i = 0; i < _created.Count; i++ )
			if ( _created[i] != null && _created[i].IsValid() ) _created[i].Destroy();
		_created.Clear();
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		Fail( failure );
	}

	void Fail( string message )
	{
		_failures.Add( message );
		Log.Warning( "[ACEHmgBarrel] FAIL " + message );
	}

	void Finish()
	{
		if ( _failures.Count == 0 )
			Log.Info( "[ACEHmgBarrel] PASS (HMG long-barrel bodygroup and real model survive Wiremod Port part model sync; short variants stay short; no-wire controls stay long/short)" );
		else
			Log.Error( "[ACEHmgBarrel] FAILED with " + _failures.Count + " failed check(s)" );
		Cleanup();
	}
}
