using System;
using System.Linq;

/// <summary>
/// Watcher that sits on the refresh-target object from the moment it is network-spawned. It logs when
/// components/children added after spawn show up on this machine, which is what Network.Refresh should cause
/// on a client. Also heartbeats every 5s so an absence of components is visible in the console (test-only).
/// </summary>
public sealed class ItSyncLate : Component
{
	TimeSince _since = 0f;
	TimeSince _heartbeat = 0f;
	bool _sawExtra;
	bool _sawExtraB;
	bool _sawChild;
	bool _sawOriginalChild;

	protected override void OnStart()
	{
		Log.Info( $"[ItSync] refresh-target watcher start host={Networking.IsHost} proxy={IsProxy} objectId={GameObject.Id}" );
	}

	protected override void OnUpdate()
	{
		if ( _since < 0.5f ) return;
		_since = 0f;

		var extra = GameObject.GetComponent<ItSyncExtra>();
		if ( extra != null && !_sawExtra )
		{
			_sawExtra = true;
			Log.Info( $"[ItSync] refresh-target SAW ItSyncExtra host={Networking.IsHost} HostCounter={extra.HostCounter} OwnerCounter={extra.OwnerCounter} HostLabel={extra.HostLabel}" );
		}

		var extraB = GameObject.GetComponent<ItSyncExtraB>();
		if ( extraB != null && !_sawExtraB )
		{
			_sawExtraB = true;
			Log.Info( $"[ItSync] refresh-target SAW ItSyncExtraB host={Networking.IsHost} Value={extraB.Value} Text={extraB.Text}" );
		}

		var child = GameObject.Children.FirstOrDefault( x => x.IsValid() && x.Name == "ItSyncLateChild" );
		if ( child != null && !_sawChild )
		{
			_sawChild = true;
			Log.Info( $"[ItSync] refresh-target SAW child ItSyncLateChild host={Networking.IsHost} id={child.Id}" );
		}

		if ( _heartbeat >= 5f )
		{
			_heartbeat = 0f;
			Log.Info( $"[ItSync] refresh-target heartbeat host={Networking.IsHost} extra={_sawExtra} extraB={_sawExtraB} child={_sawChild}" );
		}
	}
}
