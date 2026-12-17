// Smoke-test component for the Phase 0 dev loop. Not part of any shipped addon.
public sealed class DevProbe : Component
{
	[Property] public string Message { get; set; } = "alive";

	protected override void OnStart()
	{
		Log.Info( $"[DevProbe] OnStart: {Message}" );
	}

	protected override void OnFixedUpdate()
	{
		if ( IsProxy ) return;
	}
}
