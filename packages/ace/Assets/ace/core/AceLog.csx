// ACE core logging. Every runtime message goes through here so console output is greppable
// by the "[ACE]" prefix and easy to filter in S&box's console.
using System;

public static class AceLog
{
	/// <summary>Prefix shared by every ACE log line.</summary>
	public const string Prefix = "[ACE]";

	public static void Info( string message )
	{
		Log.Info( Prefix + " " + message );
	}

	public static void Warning( string message )
	{
		Log.Warning( Prefix + " " + message );
	}

	public static void Error( string message )
	{
		Log.Error( Prefix + " " + message );
	}

	/// <summary>Editor-safe informational line: only emitted while a game is playing.</summary>
	public static void PlayInfo( string message )
	{
		if ( Game.IsPlaying ) Log.Info( Prefix + " " + message );
	}
}
