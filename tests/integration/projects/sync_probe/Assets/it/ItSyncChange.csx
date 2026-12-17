using System;

/// <summary>
/// [Change] callback probe (test-only). Kept in its own file so a script-compiler rejection of the
/// [Change] attribute (or its codegen) cannot break the other probes. The manager adds it by type name.
/// Host increments both properties; every local and received change should invoke the named callback.
/// </summary>
public sealed class ItSyncChange : Component
{
	[Sync( SyncFlags.FromHost ), Change( "OnHostNumberChanged" )] public int HostNumber { get; set; }
	[Sync, Change( "OnOwnerNumberChanged" )] public int OwnerNumber { get; set; }

	TimeSince _since = 0f;
	TimeSince _heartbeat = 0f;
	int _callbacks;
	int _seenHost = -1;
	int _seenOwner = -1;

	protected override void OnStart()
	{
		Log.Info( $"[ItSync] ItSyncChange start host={Networking.IsHost} proxy={IsProxy} callbacks={_callbacks}" );
	}

	protected override void OnUpdate()
	{
		if ( Networking.IsHost )
		{
			if ( _since < 2f ) return;
			_since = 0f;
			HostNumber = HostNumber + 1;
			OwnerNumber = OwnerNumber + 1;
			Log.Info( $"[ItSync] CHANGEPROBE host set HostNumber={HostNumber} OwnerNumber={OwnerNumber} localCallbacks={_callbacks}" );
			return;
		}

		if ( HostNumber != _seenHost || OwnerNumber != _seenOwner )
		{
			_seenHost = HostNumber;
			_seenOwner = OwnerNumber;
			Log.Info( $"[ItSync] CHANGEPROBE client values HostNumber={HostNumber} OwnerNumber={OwnerNumber} callbacks={_callbacks}" );
		}

		if ( _heartbeat >= 5f )
		{
			_heartbeat = 0f;
			Log.Info( $"[ItSync] CHANGEPROBE client heartbeat HostNumber={HostNumber} OwnerNumber={OwnerNumber} callbacks={_callbacks}" );
		}
	}

	void OnHostNumberChanged( int oldValue, int newValue )
	{
		_callbacks++;
		Log.Info( $"[ItSync] CHANGE HostNumber {oldValue} -> {newValue} (host={Networking.IsHost} proxy={IsProxy})" );
	}

	void OnOwnerNumberChanged( int oldValue, int newValue )
	{
		_callbacks++;
		Log.Info( $"[ItSync] CHANGE OwnerNumber {oldValue} -> {newValue} (host={Networking.IsHost} proxy={IsProxy})" );
	}
}
