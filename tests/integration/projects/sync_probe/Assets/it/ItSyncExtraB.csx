/// <summary>Second late-added component, for the full Network.Refresh() test (test-only).</summary>
public sealed class ItSyncExtraB : Component
{
	[Sync( SyncFlags.FromHost )] public int Value { get; set; }
	[Sync( SyncFlags.FromHost )] public string Text { get; set; } = "unset";

	protected override void OnStart()
	{
		Log.Info( $"[ItSync] ItSyncExtraB start host={Networking.IsHost} proxy={IsProxy} values={Value}/{Text}" );
	}
}
