using System;

/// <summary>
/// Host -> player HUD notices, mirroring upstream ACE_SendNotify (GMod
/// GAMEMODE:AddNotify). Uses the parent Sandbox gamemode's Notices panel: the host's
/// own player gets a direct local notice, remote players get the RPC notice. Every
/// link/unlink result and engine start refusal goes through here so a failed tool
/// action is visible in-game, not just in the console.
/// </summary>
public static class AceNotify
{
	public static void Send( Connection target, string icon, Color color, string text, float seconds = 5f )
	{
		if ( string.IsNullOrEmpty( text ) ) return;
		try
		{
			if ( target == null || target == Connection.Local )
			{
				Notices.AddNotice( icon, color, text, seconds );
				return;
			}
			if ( Networking.IsHost )
				Notices.SendNotice( target, icon, color, text, seconds );
		}
		catch ( Exception ex )
		{
			AceLog.Warning( "AceNotify: " + ex.Message );
		}
	}

	public static void Info( Connection target, string icon, string text, float seconds = 5f )
	{
		Send( target, icon, new Color( 0.302f, 0.565f, 0.988f ), text, seconds );
	}

	public static void Success( Connection target, string icon, string text, float seconds = 5f )
	{
		Send( target, icon, new Color( 0.36f, 0.84f, 0.47f ), text, seconds );
	}

	public static void Fail( Connection target, string icon, string text, float seconds = 6f )
	{
		Send( target, icon, new Color( 0.95f, 0.42f, 0.36f ), text, seconds );
	}
}
