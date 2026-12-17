using System;

/// <summary>
/// Baseline script networking probe (test-only). Host increments [Sync] properties every second; a client
/// logs every received change. Uses auto-properties so the engine's setter codegen can mark them dirty.
/// </summary>
public sealed class ItSyncNet : Component
{
	[Sync] public int OwnerCounter { get; set; }
	[Sync( SyncFlags.FromHost )] public int HostCounter { get; set; }
	[Sync( SyncFlags.FromHost )] public string HostLabel { get; set; } = "init";
	[Sync( SyncFlags.FromHost )] public Vector3 HostVector { get; set; }
	// Fallback probe: Query mode polls the getter for changes instead of relying on the setter's dirty marking.
	[Sync( SyncFlags.FromHost | SyncFlags.Query )] public int HostPolled { get; set; }

	TimeSince _since = 0f;
	TimeSince _heartbeat = 0f;
	int _ticks;
	int _seenHost = -1;
	int _seenOwner = -1;
	string _seenLabel = "";
	int _seenPolled = -1;

	protected override void OnStart()
	{
		Log.Info( $"[ItSync] ItSyncNet start host={Networking.IsHost} proxy={IsProxy} networkActive={GameObject.Network.Active}" );
	}

	protected override void OnUpdate()
	{
		if ( Networking.IsHost )
		{
			if ( _since < 1f ) return;
			_since = 0f;
			_ticks++;
			HostCounter = _ticks;
			OwnerCounter = _ticks * 10;
			HostLabel = "tick-" + _ticks;
			HostVector = new Vector3( _ticks, 0, 0 );
			HostPolled = _ticks * 100;
			Log.Info( $"[ItSync] HOST set HostCounter={HostCounter} OwnerCounter={OwnerCounter} HostLabel={HostLabel}" );
			return;
		}

		if ( HostPolled != _seenPolled )
		{
			_seenPolled = HostPolled;
			Log.Info( $"[ItSync] CLIENT received HostPolled={HostPolled} (SyncFlags.Query)" );
		}

		if ( HostCounter != _seenHost || OwnerCounter != _seenOwner || HostLabel != _seenLabel )
		{
			_seenHost = HostCounter;
			_seenOwner = OwnerCounter;
			_seenLabel = HostLabel;
			Log.Info( $"[ItSync] CLIENT received HostCounter={HostCounter} OwnerCounter={OwnerCounter} HostLabel={HostLabel}" );
		}

		if ( _heartbeat >= 5f )
		{
			_heartbeat = 0f;
			Log.Info( $"[ItSync] CLIENT heartbeat HostCounter={HostCounter} OwnerCounter={OwnerCounter} HostLabel={HostLabel} Vector={HostVector}" );
		}
	}
}
