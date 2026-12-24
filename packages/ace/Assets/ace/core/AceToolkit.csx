using System;

/// <summary>
/// Small shared helpers for ACE tool modes and other ACE subsystems. ToolMode itself already
/// provides protected undo registration (AddUndoObject) and the player reference; ACE tool
/// modes derive from ToolMode and use these helpers for ACE-specific classification/ownership.
/// No ConVars: limits/config belong on tool properties or component properties.
/// </summary>
public static class AceToolkit
{
	/// <summary>True when the object itself is an ACE root part.</summary>
	public static bool IsAceRoot( GameObject go ) => AceTags.IsMarked( go );

	/// <summary>The connection that owns the root prop, or null if unowned/unavailable.</summary>
	public static Connection OwnerOf( GameObject root )
	{
		if ( !root.IsValid() ) return null;
		var ownable = root.GetComponentInParent<Ownable>( true );
		return ownable?.Owner;
	}

	/// <summary>
	/// Ownership check matching Sandbox's tool/prop protection: null caller (dedicated server or
	/// no local connection) is denied; otherwise the shared Ownable access check decides.
	/// The caller should still gate mutations on Networking.IsHost before changing state.
	/// </summary>
	public static bool CanEdit( GameObject root, Connection caller )
	{
		if ( !root.IsValid() || caller == null ) return false;
		return OwnableExtensions.HasAccess( root, caller );
	}

	/// <summary>
	/// Maximum distance (in) between the requesting player and a world entity for remote
	/// tool RPCs (linking / tank edits). Host callers are never range-limited. This is a
	/// griefing guard for servers running with sandbox ownership checks off (the default),
	/// where Ownable would otherwise allow any client to edit any prop.
	/// </summary>
	public const float RemoteToolRangeIn = 1024f;

	/// <summary>
	/// True when a host RPC from <paramref name="caller"/> may touch these world objects:
	/// host/local callers always pass; a remote client must have a live player within
	/// RemoteToolRangeIn of every valid target. Missing player/target fails closed for
	/// remote callers.
	/// </summary>
	public static bool CallerCanReach( GameObject a, GameObject b, Connection caller )
	{
		if ( caller == null || caller.IsHost ) return true;
		Player player = Player.FindForConnection( caller );
		if ( player == null || !player.IsValid() ) return false;
		Vector3 pos = player.WorldPosition;
		if ( a != null && a.IsValid() && a.WorldPosition.Distance( pos ) > RemoteToolRangeIn ) return false;
		if ( b != null && b.IsValid() && b.WorldPosition.Distance( pos ) > RemoteToolRangeIn ) return false;
		return true;
	}

	/// <summary>
	/// Builds a deterministic key for per-player maps (undo groups, cooldowns, ...). Using the
	/// Steam id instead of a Connection object survives reconnects.
	/// </summary>
	public static string PlayerKey( Connection connection )
	{
		return connection == null ? "" : connection.SteamId.ToString();
	}
}
