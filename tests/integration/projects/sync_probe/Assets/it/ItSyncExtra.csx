/// <summary>Component added to a networked object AFTER NetworkSpawn, for the Network.Refresh tests (test-only).</summary>
public sealed class ItSyncExtra : Component
{
	[Sync( SyncFlags.FromHost )] public int HostCounter { get; set; }
	[Sync] public int OwnerCounter { get; set; }
	[Sync( SyncFlags.FromHost )] public string HostLabel { get; set; } = "unset";

	protected override void OnStart()
	{
		Log.Info( $"[ItSync] ItSyncExtra start host={Networking.IsHost} proxy={IsProxy} values={HostCounter}/{OwnerCounter}/{HostLabel}" );
	}
}
