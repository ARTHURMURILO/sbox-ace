using System;

// Probe: do network attributes compile and register on script components?
public sealed class DevNetProbe : Component
{
	[Sync] public int Counter { get; set; } = 42;
	[Property] public bool Flag { get; set; }

	[Rpc.Host]
	public void ProbeHost()
	{
		Log.Info( "[DevNetProbe] host rpc" );
	}

	[Rpc.Broadcast]
	public void ProbeBroadcast()
	{
		Log.Info( "[DevNetProbe] broadcast rpc" );
	}
}
