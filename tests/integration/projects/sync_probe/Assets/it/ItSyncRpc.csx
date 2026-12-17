using System;

/// <summary>
/// RPC runtime probe (test-only). A client waits 3 seconds after the object reaches it, then calls a
/// [Rpc.Host] method; the host logs the caller and calls a [Rpc.Broadcast] method so the client (and
/// any other client) sees the return path. Added to the object by the manager via type name, so a
/// compile/codegen rejection of the RPC attributes cannot break the sync probe.
/// </summary>
public sealed class ItSyncRpc : Component
{
	TimeSince _since = 0f;
	bool _requested;

	protected override void OnStart()
	{
		Log.Info( $"[ItSync] ItSyncRpc start host={Networking.IsHost} proxy={IsProxy} networkActive={GameObject.Network.Active}" );
	}

	protected override void OnUpdate()
	{
		if ( Networking.IsHost ) return;
		if ( _requested ) return;
		if ( _since < 3f ) return;
		_since = 0f;
		_requested = true;
		Log.Info( "[ItSync] RPC client calling HostPing(42)" );
		HostPing( 42 );
	}

	[Rpc.Host]
	public void HostPing( int value )
	{
		var callerName = "null";
		if ( Rpc.Caller != null ) callerName = Rpc.Caller.DisplayName;
		Log.Info( $"[ItSync] RPC host received HostPing value={value} caller={callerName}" );
		ClientPong( value + 1 );
	}

	[Rpc.Broadcast]
	public void ClientPong( int value )
	{
		Log.Info( $"[ItSync] RPC broadcast received ClientPong value={value} host={Networking.IsHost} proxy={IsProxy}" );
	}
}
