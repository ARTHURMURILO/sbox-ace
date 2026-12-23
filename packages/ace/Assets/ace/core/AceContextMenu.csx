using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.UI;

/// <summary>
/// Inspector "Collisions" submenu for ACE props (task-10).
///
/// Stock Sandbox adds its Collisions submenu only to objects with a Prop/BuilderProp
/// component, and ACE roots intentionally have neither (ACE owns armor/health/break).
/// Scripts cannot register a stock [ContextMenu] provider: the provider signature takes
/// ContextMenuBuilder, a ref struct, and the script compiler rejects the type
/// ("Type 'ContextMenuBuilder' is unavailable"). AceContextMenuSystem therefore bridges at
/// the UI layer: the engine builds and opens the stock menu as usual, then we append our
/// own submenu to its root Menu. Labels reuse the stock phrase keys, the tags are the same
/// public contract Sandbox's Collision.config matches (nocollide_props / nocollide_world),
/// and the toggle is a host RPC that mirrors Sandbox's GameManager.SetCollisions access check
/// and Network.Refresh so every peer's next menu open reflects the host state.
/// </summary>
public static class AceContextMenu
{
	/// <summary>Stock tag: ignore collisions with other props (keeps world/player/bullet collisions).</summary>
	public const string NoPropCollisionsTag = "nocollide_props";

	/// <summary>Stock tag: ignore collisions with the world.</summary>
	public const string NoWorldCollisionsTag = "nocollide_world";

	/// <summary>Same icon as Sandbox's stock Collisions submenu.</summary>
	public const string CollisionsIcon = "layers";

	/// <summary>
	/// Resolves a stock phrase key the same way Sandbox's internal LocalizedText does for simple
	/// keys. The script host cannot bind the optional-argument GetPhrase(string) form, so pass the
	/// data dictionary explicitly; GetUiPhrase is a fallback, then the English stock label.
	/// </summary>
	static string Phrase( string key, string fallback )
	{
		try
		{
			Dictionary<string, object> data = null;
			var text = Game.Language.GetPhrase( key, data );
			if ( !string.IsNullOrEmpty( text ) && text != key ) return text;
		}
		catch ( Exception )
		{
		}

		try
		{
			var ui = Game.Language.GetUiPhrase( key );
			if ( !string.IsNullOrEmpty( ui ) && ui != key ) return ui;
		}
		catch ( Exception )
		{
		}

		return fallback;
	}

	/// <summary>Localized "Collisions" label, matching the stock prop menu.</summary>
	public static string CollisionsLabel()
	{
		return Phrase( "spawnmenu.inspect.collisions", "Collisions" );
	}

	/// <summary>Localized "Prop Collisions" label, matching the stock prop menu.</summary>
	public static string PropCollisionsLabel()
	{
		return Phrase( "spawnmenu.inspect.prop_collisions", "Prop Collisions" );
	}

	/// <summary>Localized "World Collisions" label, matching the stock prop menu.</summary>
	public static string WorldCollisionsLabel()
	{
		return Phrase( "spawnmenu.inspect.world_collisions", "World Collisions" );
	}

	/// <summary>
	/// True when the target is an ACE prop root: an AceEntity on the target or an ancestor, or
	/// the "ace" tag every ACE spawn carries. Players, the world and other scenes are excluded.
	/// </summary>
	public static bool IsAceTarget( GameObject target )
	{
		if ( target == null || !target.IsValid() || target.IsDestroyed ) return false;
		if ( target.Tags.Has( "player" ) || target.Tags.Has( "world" ) ) return false;
		if ( target.Scene == null || target.Scene != Game.ActiveScene ) return false;
		return AceTags.IsAcePart( target );
	}

	/// <summary>
	/// True when the ACE prop should receive the ACE Collisions submenu. Props and builder props
	/// already get Sandbox's stock submenu (same tags), so we skip those to avoid a duplicate.
	/// </summary>
	public static bool ShowsCollisionsMenu( GameObject target )
	{
		if ( !IsAceTarget( target ) ) return false;
		if ( target.GetComponent<Prop>().IsValid() ) return false;
		if ( target.GetComponent<BuilderProp>().IsValid() ) return false;
		return true;
	}

	/// <summary>
	/// Appends the stock-style Collisions submenu to an already-open Inspector root menu.
	/// Called by AceContextMenuSystem after the engine has built the stock menu. Rows derive
	/// their checked state from the tags at menu-open time, just like the stock provider.
	/// </summary>
	public static void AddCollisionsMenu( GameObject target, Menu rootMenu )
	{
		if ( rootMenu == null || !ShowsCollisionsMenu( target ) ) return;

		var menu = rootMenu.AddMenu( CollisionsLabel(), CollisionsIcon );

		// The engine toggles the row's Checked state and passes the new value here. The other
		// axis uses the current tags (the peer's synced copy on clients), matching the stock
		// provider's props/world pair. Callbacks must not capture the builder (ref struct).
		Action<bool> onProps = state => SetCollisions( target, state, !target.Tags.Has( NoWorldCollisionsTag ) );
		var props = menu.AddOption( PropCollisionsLabel(), onProps );
		props.Checked = !target.Tags.Has( NoPropCollisionsTag );
		props.StaysOpen = true;

		Action<bool> onWorld = state => SetCollisions( target, !target.Tags.Has( NoPropCollisionsTag ), state );
		var world = menu.AddOption( WorldCollisionsLabel(), onWorld );
		world.Checked = !target.Tags.Has( NoWorldCollisionsTag );
		world.StaysOpen = true;
	}

	/// <summary>
	/// Host-authoritative collision toggle for an ACE prop, mirroring Sandbox's
	/// GameManager.SetCollisions: validate target authority, apply the stock tags and refresh
	/// the network object so clients' next menu open shows the host's state. The RPC is
	/// callable from every peer's local menu; only the host mutates state, after the same
	/// ownership/access check the stock menu uses.
	/// </summary>
	[Rpc.Host]
	public static void SetCollisions( GameObject target, bool props, bool world )
	{
		if ( target == null || !target.IsValid() || target.IsDestroyed || target.IsProxy ) return;
		if ( !IsAceTarget( target ) ) return;
		if ( !OwnableExtensions.HasAccess( target, Rpc.Caller ) ) return;

		target.Tags.Set( NoPropCollisionsTag, !props );
		target.Tags.Set( NoWorldCollisionsTag, !world );

		if ( target.Network.Active )
		{
			target.Network.Refresh();
		}

		AceLog.Info( $"AceContextMenu: '{target.Name}' propCollisions={props} worldCollisions={world} (nocollide_props={target.Tags.Has( NoPropCollisionsTag )}, nocollide_world={target.Tags.Has( NoWorldCollisionsTag )})" );
	}
}

/// <summary>
/// Appends the ACE Collisions submenu to the Inspector's right-click menu while the inspect
/// cursor is open. Sandbox builds the stock menu per open and exposes no event for providers
/// outside compiled code, so this mirrors the working community pattern: when a new context
/// popup appears, find its root Menu and append our rows once. Each open creates a fresh
/// Menu, so the checked state is always rebuilt from the current tags.
/// </summary>
public sealed class AceContextMenuSystem : GameObjectSystem
{
	Menu _lastMenu;

	public AceContextMenuSystem( Scene scene ) : base( scene )
	{
		Listen( GameObjectSystem.Stage.FinishUpdate, 50, OnFinishUpdate, "ACE context menu" );
	}

	void OnFinishUpdate()
	{
		if ( !Game.IsPlaying || Scene == null || Scene.IsEditor || Scene != Game.ActiveScene ) return;
		if ( Connection.Local == null ) return;
		if ( !InspectCursor.IsOpen ) return;

		ExtendInspector();
	}

	void ExtendInspector()
	{
		var host = SpawnMenuHost.GetActiveMode() as ContextMenuHost;
		if ( host == null || host.Inspector == null ) return;

		var inspector = host.Inspector;
		var layer = inspector.FindPopupPanel();
		if ( layer == null ) return;

		// The context menu popup is sourced from the Inspector; its first Menu row is a child
		// of the root Menu (reach the root through RootMenu). Submenu popups are sourced from
		// their row, not the Inspector, so they are skipped. Take the last matching popup so a
		// newer menu is preferred while a closed popup is still being deleted.
		Menu rootMenu = null;
		foreach ( var child in layer.Children )
		{
			var popup = child as Popup;
			if ( popup == null || popup.IsDeleting || popup.PopupSource != inspector ) continue;

			var first = popup.Children.OfType<Menu>().FirstOrDefault();
			if ( first == null || first.ParentMenu == null ) continue;

			rootMenu = first.RootMenu;
		}

		if ( rootMenu == null || rootMenu == _lastMenu ) return;
		_lastMenu = rootMenu;

		// OpenContextMenu selects the clicked root before building the menu; Hovered is the
		// fallback for a menu opened from a pip without a lingering selection.
		var target = inspector.Selected.LastOrDefault();
		if ( target == null || !target.IsValid() ) target = inspector.Hovered;
		if ( target == null || !target.IsValid() ) return;

		AceContextMenu.AddCollisionsMenu( target, rootMenu );
	}
}
