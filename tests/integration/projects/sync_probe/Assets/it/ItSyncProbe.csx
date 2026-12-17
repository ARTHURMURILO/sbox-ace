using System;

/// <summary>
/// Host driver for the script networking probe (test-only). Waits for a second connection, spawns two networked
/// objects (ItSyncPre with sync components, ItSyncRefreshTarget with only the watcher), then runs a timed
/// Network.Refresh test: add a component without a refresh, refresh just that component, add a child without a
/// refresh, refresh just that child, add another component, then refresh the whole object. Logs "[ItSync]" lines.
/// A client only needs to join; all client-side logging is done by the components themselves.
/// </summary>
public sealed class ItSyncProbe : Component
{
	GameObject _pre;
	GameObject _target;
	GameObject _child;
	ItSyncExtra _extra;
	ItSyncExtraB _extraB;
	TimeSince _wait = 0f;
	TimeSince _helloSince = 0f;
	TimeSince _connectedSince = 0f;
	float _elapsed;
	bool _started;
	bool _done;
	bool _clientReady;
	bool _helloSent;
	bool _sawConnection;
	int _step;

	protected override void OnStart()
	{
		if ( !Game.IsPlaying ) return;
		if ( !Networking.IsHost )
		{
			Log.Info( "[ItSync] client manager idle; the host drives the probe." );
			return;
		}
		Log.Info( "[ItSync] host manager waiting for a second connection (start a client, then watch [ItSync] lines)." );
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying ) return;

		// Client: tell the host that this machine now has the scene loaded. The host waits for this
		// before starting the refresh timeline, because a connection exists while the client is still
		// loading the world (observed ~57s between connect and first component start in the first run).
		if ( !Networking.IsHost )
		{
			if ( _helloSent ) return;
			if ( _helloSince < 2f ) return;
			_helloSince = 0f;
			_helloSent = true;
			Log.Info( "[ItSync] client manager sending ClientReady RPC to host" );
			ClientReady();
			return;
		}

		if ( _done ) return;

		if ( !_started )
		{
			if ( Connection.All.Count > 1 && !_sawConnection )
			{
				_sawConnection = true;
				_connectedSince = 0f;
				Log.Info( "[ItSync] host sees a connection; waiting for the client's ClientReady handshake (90s fallback)" );
			}

			if ( _clientReady || (_sawConnection && _connectedSince >= 90f) )
			{
				if ( !_clientReady ) Log.Info( "[ItSync] host starting timeline on the 90s fallback (no ClientReady received)" );
				Start();
			}
			else if ( _wait >= 5f )
			{
				_wait = 0f;
				Log.Info( "[ItSync] host manager still waiting for a client (connections=" + Connection.All.Count + ")" );
			}
			return;
		}

		_elapsed += Time.Delta;
		if ( _step == 0 && _elapsed >= 8f ) { _step = 1; AddExtra(); }
		else if ( _step == 1 && _elapsed >= 16f ) { _step = 2; RefreshExtra(); }
		else if ( _step == 2 && _elapsed >= 24f ) { _step = 3; AddChild(); }
		else if ( _step == 3 && _elapsed >= 32f ) { _step = 4; RefreshChild(); }
		else if ( _step == 4 && _elapsed >= 40f ) { _step = 5; AddExtraB(); }
		else if ( _step == 5 && _elapsed >= 48f ) { _step = 6; RefreshAll(); }
		else if ( _step == 6 && _elapsed >= 60f ) { _step = 7; _done = true; Log.Info( "[ItSync] host manager timeline finished" ); }
	}

	/// <summary>Called by the client's copy of this component once its scene is running (host receives it).</summary>
	[Rpc.Host]
	public void ClientReady()
	{
		if ( !Networking.IsHost ) return;
		if ( _clientReady ) return;
		_clientReady = true;
		var who = "unknown";
		if ( Rpc.Caller != null ) who = Rpc.Caller.DisplayName;
		Log.Info( "[ItSync] host received ClientReady from " + who + " (client scene is live); starting handshake check" );
	}

	void Start()
	{
		_started = true;
		_elapsed = 0f;

		_pre = new GameObject( true, "ItSyncPre" );
		_pre.WorldPosition = new Vector3( 0, 0, 180 );
		_pre.AddComponent<ItSyncNet>();

		// Isolated: [Change] may be rejected by the script compiler; add by name so ItSyncNet still runs.
		var changeType = TypeLibrary.GetType( "ItSyncChange" );
		Component change = null;
		if ( changeType != null ) change = _pre.Components.Create( changeType, true );
		else Log.Warning( "[ItSync] ItSyncChange type not found: the [Change] probe did not compile or load (see script warnings)." );

		// Isolated the same way: RPC attributes are verified at runtime by the component itself.
		var rpcType = TypeLibrary.GetType( "ItSyncRpc" );
		Component rpc = null;
		if ( rpcType != null ) rpc = _pre.Components.Create( rpcType, true );
		else Log.Warning( "[ItSync] ItSyncRpc type not found: the RPC probe did not compile or load (see script warnings)." );

		_pre.NetworkSpawn();
		Log.Info( "[ItSync] host spawned ItSyncPre (ItSyncNet + " + (change != null ? "ItSyncChange" : "no ItSyncChange") + " + " + (rpc != null ? "ItSyncRpc" : "no ItSyncRpc") + ")" );

		_target = new GameObject( true, "ItSyncRefreshTarget" );
		_target.WorldPosition = new Vector3( 200, 0, 180 );
		_target.AddComponent<ItSyncLate>();
		_target.NetworkSpawn();
		Log.Info( "[ItSync] host spawned ItSyncRefreshTarget with watcher only (extra/extraB/child come later)" );
	}

	void AddExtra()
	{
		_extra = _target.AddComponent<ItSyncExtra>();
		_extra.HostCounter = 77;
		_extra.OwnerCounter = 88;
		_extra.HostLabel = "extra-77";
		Log.Info( "[ItSync] host added ItSyncExtra (77/88/extra-77) WITHOUT Network.Refresh; waiting 8s" );
	}

	void RefreshExtra()
	{
		Log.Info( "[ItSync] host calling Network.Refresh(ItSyncExtra) active=" + _target.Network.Active );
		_target.Network.Refresh( _extra );
	}

	void AddChild()
	{
		_child = new GameObject( true, "ItSyncLateChild" );
		_child.Parent = _target;
		_child.LocalPosition = new Vector3( 0, 0, 20 );
		var renderer = _child.AddComponent<ModelRenderer>();
		renderer.Model = Model.Cube;
		Log.Info( "[ItSync] host added child ItSyncLateChild WITHOUT Network.Refresh; waiting 8s" );
	}

	void RefreshChild()
	{
		Log.Info( "[ItSync] host calling Network.Refresh(ItSyncLateChild)" );
		_target.Network.Refresh( _child );
	}

	void AddExtraB()
	{
		_extraB = _target.AddComponent<ItSyncExtraB>();
		_extraB.Value = 123;
		_extraB.Text = "extra-b";
		Log.Info( "[ItSync] host added ItSyncExtraB (123/extra-b) WITHOUT Network.Refresh; waiting 8s" );
	}

	void RefreshAll()
	{
		Log.Info( "[ItSync] host calling Network.Refresh() (whole object)" );
		_target.Network.Refresh();
	}
}
