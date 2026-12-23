using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.UI;

/// <summary>
/// Live evidence probe for task-10 (ACE context-menu Collisions submenu). Host play mode only.
/// Requires the Inspector menu mode to be open: pin the spawn menu first (editor-ctl menu on or
/// probe-run --menu-hold); the probe switches to ContextMenuHost itself and waits for the inspect
/// cursor. It spawns ACE armor/gun/crate props plus a plain non-ACE prop, then:
///  - opens the real Inspector context menu (Inspector.OpenContextMenu, the same call the
///    engine's right-click handler makes) and checks the Collisions submenu/rows/labels/checked state;
///  - opens the submenu and activates the toggles through the real row callbacks, checking tags,
///    row state and persistence across close/reopen;
///  - checks ACE gun + ACE ammo crate get the submenu too, and a plain non-ACE prop / player do not;
///  - checks the host RPC rejects non-ACE targets;
///  - checks the project collision rules and a falling-body physics proof for nocollide_props.
/// Logs "AceContextMenuProbe: PASS ..." / "FAIL ..." then a final PASS/FAIL summary.
/// </summary>
public sealed class AceContextMenuProbe : Component
{
	TimeSince _since = 0f;
	float _delay = 0.35f;
	bool _initialized;
	bool _loggedWaiting;
	int _phase;
	int _checks;
	int _failures;
	int _failCount;

	Connection _owner;
	Inspector _inspector;
	GameObject _armorRoot;
	GameObject _gunRoot;
	GameObject _crateRoot;
	GameObject _plainRoot;
	GameObject _playerRoot;
	GameObject _platformRoot;
	GameObject _fallerRoot;
	Rigidbody _fallerBody;
	Menu _armorMenu;
	Menu _armorCollisionsRow;
	Menu _armorPropsRow;
	Menu _armorWorldRow;
	float _fallerRestZ;

	readonly List<GameObject> _created = new List<GameObject>();

	void Initialize()
	{
		_initialized = true;
		if ( !Networking.IsHost )
		{
			AceLog.Info( "AceContextMenuProbe: skipped (not host)" );
			_phase = 99;
			return;
		}
		_owner = Connection.Local;
		_phase = 0;
		AceLog.Info( "AceContextMenuProbe: begin (context-menu Collisions submenu for ACE props)" );
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying || _phase >= 99 ) return;
		if ( !_initialized ) { Initialize(); return; }
		if ( _phase == 0 ) { WaitForInspector(); return; }
		if ( _since < _delay ) return;
		_since = 0f;
		_delay = 0.4f;

		try
		{
			RunPhase();
		}
		catch ( Exception ex )
		{
			Check( false, "exception in phase " + _phase + ": " + ex.Message );
			Cleanup();
			Finish( false );
		}
	}

	void WaitForInspector()
	{
		if ( !SpawnMenuHost.IsOpen )
		{
			if ( !_loggedWaiting )
			{
				_loggedWaiting = true;
				AceLog.Info( "AceContextMenuProbe: waiting for the spawn menu to be pinned (editor-ctl menu on / probe-run --menu-hold)" );
			}
			return;
		}

		var mode = SpawnMenuHost.GetActiveMode() as ContextMenuHost;
		if ( mode == null )
		{
			SpawnMenuHost.SwitchMode( "ContextMenuHost", false );
			return;
		}

		if ( !InspectCursor.IsOpen ) return;
		if ( mode.Inspector == null ) return;

		_inspector = mode.Inspector;
		SetupProps();
		_since = 0f;
		_delay = 0.6f;
		_phase = 1;
	}

	void SetupProps()
	{
		// Lane far above the map (z=5200) and away from other probes' x/y lanes.
		_armorRoot = CreateAceArmorRoot( "ace_ctx_probe_armor", new Vector3( 1600f, 0f, 5200f ), "RHA" );
		Check( _armorRoot != null && _armorRoot.GetComponent<AceArmor>() != null, "spawned ACE armor prop" );
		Check( _armorRoot != null && _armorRoot.Tags.Has( AceTags.Ace ), "ACE armor prop carries the ace tag" );
		Check( _armorRoot != null && AceContextMenu.IsAceTarget( _armorRoot ), "ACE armor prop is an ACE target" );
		Check( _armorRoot != null && AceContextMenu.ShowsCollisionsMenu( _armorRoot ), "ACE armor prop shows the ACE Collisions menu" );

		_gunRoot = AceSpawner.NewRoot( "ace_ctx_probe_gun", new Vector3( 1760f, 0f, 5200f ), Rotation.Identity );
		_created.Add( _gunRoot );
		MakeStaticBody( _gunRoot, new Vector3( 100f, 100f, 30f ), 1400f );
		var gunRes = AceSpawner.SpawnGunProp( _gunRoot, "100mmC", "AP", _owner );
		Check( gunRes != null && gunRes.Success, "spawned ACE gun prop" + ( gunRes == null ? "" : ": " + gunRes.FailureReason ) );
		Check( AceContextMenu.ShowsCollisionsMenu( _gunRoot ), "ACE gun prop shows the ACE Collisions menu" );

		_crateRoot = AceSpawner.NewRoot( "ace_ctx_probe_crate", new Vector3( 1920f, 0f, 5200f ), Rotation.Identity );
		_created.Add( _crateRoot );
		MakeStaticBody( _crateRoot, new Vector3( 80f, 60f, 60f ), 40f );
		var crateRes = AceSpawner.SpawnAmmoCrateProp( _crateRoot, "AmmoMedium", "100mmC", "AP", 30f, 60f, 0f, _owner );
		Check( crateRes != null && crateRes.Success, "spawned ACE ammo crate prop" + ( crateRes == null ? "" : ": " + crateRes.FailureReason ) );
		Check( AceContextMenu.ShowsCollisionsMenu( _crateRoot ), "ACE ammo crate prop shows the ACE Collisions menu" );

		// Negative controls: a plain non-ACE rigidbody prop and the local player.
		var plain = Scene.CreateObject( true );
		plain.Name = "ace_ctx_probe_plain";
		plain.WorldPosition = new Vector3( 2080f, 0f, 5200f );
		MakeStaticBody( plain, new Vector3( 100f, 100f, 10f ), 40f );
		_plainRoot = plain;
		_created.Add( plain );
		Check( !AceContextMenu.ShowsCollisionsMenu( _plainRoot ), "plain non-ACE prop does not show the ACE Collisions menu" );

		var player = Player.FindLocalPlayer();
		if ( player != null ) _playerRoot = player.GameObject;
		Check( _playerRoot != null && !AceContextMenu.ShowsCollisionsMenu( _playerRoot ), "player does not show the ACE Collisions menu" );

		// Static ACE armor platform for the physics fall-through proof (tAG applied later).
		_platformRoot = CreateAceArmorRoot( "ace_ctx_probe_platform", new Vector3( 2500f, 0f, 5200f ), "RHA" );
		Check( _platformRoot != null && _platformRoot.GetComponent<AceArmor>() != null, "spawned ACE armor platform for physics test" );
	}

	GameObject CreateAceArmorRoot( string name, Vector3 position, string materialId )
	{
		var root = AceSpawner.NewRoot( name, position, Rotation.Identity );
		_created.Add( root );
		MakeStaticBody( root, new Vector3( 100f, 100f, 10f ), 40f );
		var res = AceSpawner.SpawnArmorProp( root, materialId, 0f, _owner );
		if ( res == null || !res.Success ) return null;
		return root;
	}

	static void MakeStaticBody( GameObject go, Vector3 boxSize, float mass )
	{
		if ( go == null || !go.IsValid() ) return;
		var collider = go.AddComponent<BoxCollider>();
		if ( collider != null )
		{
			collider.Scale = boxSize;
			collider.Center = Vector3.Zero;
		}
		var body = go.AddComponent<Rigidbody>();
		if ( body != null )
		{
			body.MotionEnabled = false;
			body.Gravity = false;
			body.MassOverride = mass;
		}
	}

	void RunPhase()
	{
		switch ( _phase )
		{
			case 1: PhaseOpenArmor(); break;
			case 2: PhaseInspectArmorMenu(); break;
			case 3: PhaseOpenSubmenu(); break;
			case 4: PhaseToggledProps(); break;
			case 5: PhaseToggledWorld(); break;
			case 6: PhaseReopen(); break;
			case 7: PhaseInspectReopened(); break;
			case 8: PhaseReenabledProps(); break;
			case 9: PhaseReenabledWorld(); break;
			case 10: PhaseOpenGun(); break;
			case 11: PhaseInspectGun(); break;
			case 12: PhaseOpenCrate(); break;
			case 13: PhaseInspectCrate(); break;
			case 14: PhaseOpenPlain(); break;
			case 15: PhaseInspectPlain(); break;
			case 16: PhaseRpcAndRules(); break;
			case 17: PhasePhysicsRest(); break;
			case 18: PhasePhysicsFallThrough(); break;
			case 19: PhaseCleanup(); break;
		}
	}

	void PhaseOpenArmor()
	{
		_inspector.OpenContextMenu( _armorRoot );
		_delay = 0.9f;
		_phase = 2;
	}

	void PhaseInspectArmorMenu()
	{
		_armorMenu = FindRootMenu( _inspector );
		Check( _armorMenu != null, "right-click menu opened for ACE armor prop" );
		if ( _armorMenu == null ) { Cleanup(); Finish( false ); return; }

		var row = FindOption( _armorMenu, AceContextMenu.CollisionsLabel() );
		Check( row != null, "ACE armor prop menu contains a Collisions submenu" );
		Check( row != null && row.HasOptions, "Collisions row is a submenu" );
		Check( row != null && row.Icon == AceContextMenu.CollisionsIcon, "Collisions submenu uses the stock layers icon" );
		Check( row != null && row.Options.Count == 2, "Collisions submenu has Prop + World toggles" );
		if ( row == null ) { Cleanup(); Finish( false ); return; }

		_armorCollisionsRow = row;
		_armorPropsRow = FindOption( row, AceContextMenu.PropCollisionsLabel() );
		_armorWorldRow = FindOption( row, AceContextMenu.WorldCollisionsLabel() );
		Check( _armorPropsRow != null, "Collisions submenu has Prop Collisions row" );
		Check( _armorWorldRow != null, "Collisions submenu has World Collisions row" );
		Check( _armorPropsRow != null && _armorPropsRow.Checked, "Prop Collisions starts checked" );
		Check( _armorWorldRow != null && _armorWorldRow.Checked, "World Collisions starts checked" );
		Check( !_armorRoot.Tags.Has( AceContextMenu.NoPropCollisionsTag ) && !_armorRoot.Tags.Has( AceContextMenu.NoWorldCollisionsTag ), "ACE armor prop starts without nocollide tags" );
		if ( _armorPropsRow == null || _armorWorldRow == null ) { Cleanup(); Finish( false ); return; }

		row.Activate();
		_delay = 0.8f;
		_phase = 3;
	}

	// Submenu popup is open; checks the rows again, then flips Prop Collisions through its real row callback.
	void PhaseOpenSubmenu()
	{
		Check( _armorCollisionsRow != null && _armorCollisionsRow.Options.Count == 2, "Collisions submenu options readable after opening" );
		Check( SubmenuPopupOpen( _armorCollisionsRow ), "Collisions submenu popup opened" );
		Check( _armorPropsRow != null && _armorPropsRow.Checked, "Prop Collisions checked while submenu opens" );
		Check( _armorWorldRow != null && _armorWorldRow.Checked, "World Collisions checked while submenu opens" );
		if ( _armorPropsRow == null || _armorWorldRow == null ) { Cleanup(); Finish( false ); return; }
		_armorPropsRow.Activate();
		_delay = 0.8f;
		_phase = 4;
	}

	void PhaseToggledProps()
	{
		Check( _armorRoot.Tags.Has( AceContextMenu.NoPropCollisionsTag ), "toggling Prop Collisions sets nocollide_props" );
		Check( !_armorRoot.Tags.Has( AceContextMenu.NoWorldCollisionsTag ), "toggling Prop Collisions leaves nocollide_world absent" );
		Check( _armorPropsRow != null && !_armorPropsRow.Checked, "Prop Collisions row unchecked after toggle" );
		Check( _armorWorldRow != null && _armorWorldRow.Checked, "World Collisions row stays checked after toggle" );
		if ( _armorWorldRow == null ) { Cleanup(); Finish( false ); return; }
		_armorWorldRow.Activate();
		_delay = 0.8f;
		_phase = 5;
	}

	void PhaseToggledWorld()
	{
		Check( _armorRoot.Tags.Has( AceContextMenu.NoPropCollisionsTag ) && _armorRoot.Tags.Has( AceContextMenu.NoWorldCollisionsTag ), "toggling World Collisions sets both stock tags" );
		Check( _armorPropsRow != null && !_armorPropsRow.Checked && _armorWorldRow != null && !_armorWorldRow.Checked, "both rows unchecked after toggles" );
		if ( _armorMenu != null ) _armorMenu.Close();
		_delay = 0.7f;
		_phase = 6;
	}

	void PhaseReopen()
	{
		Check( _armorRoot.Tags.Has( AceContextMenu.NoPropCollisionsTag ) && _armorRoot.Tags.Has( AceContextMenu.NoWorldCollisionsTag ), "tags persist on the ACE prop after closing the menu" );
		_inspector.OpenContextMenu( _armorRoot );
		_delay = 0.9f;
		_phase = 7;
	}

	void PhaseInspectReopened()
	{
		var menu = FindRootMenu( _inspector );
		Check( menu != null && menu != _armorMenu, "reopening builds a fresh root menu" );
		var row = menu == null ? null : FindOption( menu, AceContextMenu.CollisionsLabel() );
		var propsRow = row == null ? null : FindOption( row, AceContextMenu.PropCollisionsLabel() );
		var worldRow = row == null ? null : FindOption( row, AceContextMenu.WorldCollisionsLabel() );
		Check( propsRow != null && !propsRow.Checked, "reopened menu derives unchecked Prop Collisions from nocollide_props" );
		Check( worldRow != null && !worldRow.Checked, "reopened menu derives unchecked World Collisions from nocollide_world" );
		if ( propsRow == null || worldRow == null ) { Cleanup(); Finish( false ); return; }
		propsRow.Activate();
		_delay = 0.8f;
		_phase = 8;
	}

	void PhaseReenabledProps()
	{
		Check( !_armorRoot.Tags.Has( AceContextMenu.NoPropCollisionsTag ), "re-enabling Prop Collisions clears nocollide_props" );
		Check( _armorRoot.Tags.Has( AceContextMenu.NoWorldCollisionsTag ), "re-enabling Prop Collisions leaves nocollide_world set" );
		Check( _armorWorldRow != null && !_armorWorldRow.Checked, "World Collisions still unchecked during this step" );
		// The reopened menu is the current root; find its world row and flip it back on.
		var menu = FindRootMenu( _inspector );
		var row = menu == null ? null : FindOption( menu, AceContextMenu.CollisionsLabel() );
		var worldRow = row == null ? null : FindOption( row, AceContextMenu.WorldCollisionsLabel() );
		Check( worldRow != null, "reopened World Collisions row present" );
		if ( worldRow == null ) { Cleanup(); Finish( false ); return; }
		worldRow.Activate();
		_delay = 0.8f;
		_phase = 9;
	}

	void PhaseReenabledWorld()
	{
		Check( !_armorRoot.Tags.Has( AceContextMenu.NoPropCollisionsTag ) && !_armorRoot.Tags.Has( AceContextMenu.NoWorldCollisionsTag ), "re-enabling both clear both stock tags" );
		var menu = FindRootMenu( _inspector );
		var row = menu == null ? null : FindOption( menu, AceContextMenu.CollisionsLabel() );
		var propsRow = row == null ? null : FindOption( row, AceContextMenu.PropCollisionsLabel() );
		var worldRow = row == null ? null : FindOption( row, AceContextMenu.WorldCollisionsLabel() );
		Check( propsRow != null && propsRow.Checked && worldRow != null && worldRow.Checked, "both rows checked after re-enabling" );
		if ( menu != null ) menu.Close();
		_delay = 0.7f;
		_phase = 10;
	}

	void PhaseOpenGun()
	{
		_inspector.OpenContextMenu( _gunRoot );
		_delay = 0.9f;
		_phase = 11;
	}

	void PhaseInspectGun()
	{
		var menu = FindRootMenu( _inspector );
		var row = menu == null ? null : FindOption( menu, AceContextMenu.CollisionsLabel() );
		Check( row != null && row.HasOptions && row.Options.Count == 2, "ACE gun prop menu has the Collisions submenu with 2 toggles" );
		var propsRow = row == null ? null : FindOption( row, AceContextMenu.PropCollisionsLabel() );
		var worldRow = row == null ? null : FindOption( row, AceContextMenu.WorldCollisionsLabel() );
		Check( propsRow != null && propsRow.Checked && worldRow != null && worldRow.Checked, "ACE gun prop toggles default checked" );
		if ( menu != null ) menu.Close();
		_delay = 0.7f;
		_phase = 12;
	}

	void PhaseOpenCrate()
	{
		_inspector.OpenContextMenu( _crateRoot );
		_delay = 0.9f;
		_phase = 13;
	}

	void PhaseInspectCrate()
	{
		var menu = FindRootMenu( _inspector );
		var row = menu == null ? null : FindOption( menu, AceContextMenu.CollisionsLabel() );
		Check( row != null && row.HasOptions && row.Options.Count == 2, "ACE ammo crate prop menu has the Collisions submenu with 2 toggles" );
		var propsRow = row == null ? null : FindOption( row, AceContextMenu.PropCollisionsLabel() );
		var worldRow = row == null ? null : FindOption( row, AceContextMenu.WorldCollisionsLabel() );
		Check( propsRow != null && propsRow.Checked && worldRow != null && worldRow.Checked, "ACE ammo crate prop toggles default checked" );
		if ( menu != null ) menu.Close();
		_delay = 0.7f;
		_phase = 14;
	}

	void PhaseOpenPlain()
	{
		_inspector.OpenContextMenu( _plainRoot );
		_delay = 0.9f;
		_phase = 15;
	}

	void PhaseInspectPlain()
	{
		var menu = FindRootMenu( _inspector );
		Check( menu != null, "stock menu opened for a plain non-ACE prop" );
		var row = menu == null ? null : FindOption( menu, AceContextMenu.CollisionsLabel() );
		Check( row == null, "plain non-ACE prop menu has no ACE Collisions submenu" );
		if ( menu != null ) menu.Close();

		// Host RPC must reject non-ACE targets even if a client calls it directly.
		AceContextMenu.SetCollisions( _plainRoot, false, false );
		if ( _playerRoot != null ) AceContextMenu.SetCollisions( _playerRoot, false, false );
		_delay = 0.8f;
		_phase = 16;
	}

	void PhaseRpcAndRules()
	{
		Check( !_plainRoot.Tags.Has( AceContextMenu.NoPropCollisionsTag ) && !_plainRoot.Tags.Has( AceContextMenu.NoWorldCollisionsTag ), "host RPC rejects a plain non-ACE target (no tags written)" );
		Check( _playerRoot == null || ( !_playerRoot.Tags.Has( AceContextMenu.NoPropCollisionsTag ) && !_playerRoot.Tags.Has( AceContextMenu.NoWorldCollisionsTag ) ), "host RPC rejects the player target (no tags written)" );

		var rules = Scene.PhysicsWorld;
		Check( rules.GetCollisionRule( "nocollide_props", "solid" ).ToString() == "Ignore", "project collision rule: nocollide_props + solid -> Ignore" );
		Check( rules.GetCollisionRule( "nocollide_world", "world" ).ToString() == "Ignore", "project collision rule: nocollide_world + world -> Ignore" );
		Check( rules.GetCollisionRule( "nocollide_props", "world" ).ToString() == "Collide", "project collision rule: nocollide_props + world -> Collide" );
		AceLog.Info( "AceContextMenuProbe: physics gravity=" + Scene.PhysicsWorld.Gravity + " rules nocollide_props+solid=" + rules.GetCollisionRule( "nocollide_props", "solid" ) );

		// Physics proof: drop a plain dynamic box onto the ACE armor platform with no tags.
		_fallerRoot = Scene.CreateObject( true );
		_fallerRoot.Name = "ace_ctx_probe_faller";
		_fallerRoot.WorldPosition = new Vector3( 2500f, 0f, 5260f );
		var col = _fallerRoot.AddComponent<BoxCollider>();
		if ( col != null ) { col.Scale = new Vector3( 20f, 20f, 20f ); col.Center = Vector3.Zero; }
		_fallerBody = _fallerRoot.AddComponent<Rigidbody>();
		if ( _fallerBody != null )
		{
			_fallerBody.MotionEnabled = true;
			_fallerBody.Gravity = true;
			_fallerBody.MassOverride = 5f;
			_fallerBody.Velocity = Vector3.Zero;
		}
		_delay = 1.8f;
		_phase = 17;
	}

	void PhasePhysicsRest()
	{
		_fallerRestZ = _fallerRoot.WorldPosition.z;
		Check( _fallerRestZ > 5205f && _fallerRestZ < 5250f, "falling prop rests on the ACE armor platform (rest z=" + _fallerRestZ.ToString( "0.#" ) + ")" );

		// Same platform, now with the stock nocollide_props tag: props must fall through it.
		_platformRoot.Tags.Set( AceContextMenu.NoPropCollisionsTag, true );
		_fallerRoot.WorldPosition = new Vector3( 2500f, 0f, 5260f );
		if ( _fallerBody != null ) _fallerBody.Velocity = Vector3.Zero;
		_delay = 1.2f;
		_phase = 18;
	}

	void PhasePhysicsFallThrough()
	{
		var z = _fallerRoot.WorldPosition.z;
		Check( z < _fallerRestZ - 60f, "ACE platform tagged nocollide_props lets props fall through (z=" + z.ToString( "0.#" ) + ", rest was " + _fallerRestZ.ToString( "0.#" ) + ")" );
		_platformRoot.Tags.Set( AceContextMenu.NoPropCollisionsTag, false );
		_delay = 0.5f;
		_phase = 19;
	}

	void PhaseCleanup()
	{
		Cleanup();
		Finish( _failures == 0 );
	}

	void Cleanup()
	{
		for ( int i = _created.Count - 1; i >= 0; i-- )
		{
			var go = _created[i];
			if ( go != null && go.IsValid() ) go.Destroy();
		}
		_created.Clear();
	}

	void Finish( bool pass )
	{
		int passed = _checks - _failures;
		if ( pass && _failures == 0 )
			AceLog.Info( $"AceContextMenuProbe: PASS ({passed}/{_checks} checks)" );
		else
			AceLog.Warning( $"AceContextMenuProbe: FAIL ({_failures} failed, {passed}/{_checks} checks passed)" );
		_phase = 99;
	}

	void Check( bool condition, string message )
	{
		_checks++;
		if ( condition )
		{
			AceLog.Info( "AceContextMenuProbe: PASS " + message );
			return;
		}
		_failures++;
		AceLog.Warning( "AceContextMenuProbe: FAIL " + message );
	}

	bool SubmenuPopupOpen( Menu row )
	{
		if ( row == null || _inspector == null ) return false;
		var layer = _inspector.FindPopupPanel();
		if ( layer == null ) return false;
		foreach ( var child in layer.Children )
		{
			var popup = child as Popup;
			if ( popup != null && !popup.IsDeleting && popup.PopupSource == row ) return true;
		}
		return false;
	}

	static Menu FindRootMenu( Inspector inspector )
	{
		if ( inspector == null ) return null;
		var layer = inspector.FindPopupPanel();
		if ( layer == null ) return null;

		Menu found = null;
		foreach ( var child in layer.Children )
		{
			var popup = child as Popup;
			if ( popup == null || popup.IsDeleting || popup.PopupSource != inspector ) continue;
			var first = popup.Children.OfType<Menu>().FirstOrDefault();
			if ( first == null || first.ParentMenu == null ) continue;
			found = first.RootMenu;
		}
		return found;
	}

	static Menu FindOption( Menu menu, string text )
	{
		if ( menu == null ) return null;
		foreach ( var option in menu.Options )
		{
			if ( option != null && option.Text == text ) return option;
		}
		return null;
	}
}
