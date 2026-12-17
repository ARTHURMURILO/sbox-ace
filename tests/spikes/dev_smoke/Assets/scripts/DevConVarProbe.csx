using System;

public static class DevCommandProbe
{
	[ConCmd( "dev_probe_cmd" )]
	public static void Hello()
	{
		Log.Info( "[DevProbeCmd] hello from script command" );
	}
}
