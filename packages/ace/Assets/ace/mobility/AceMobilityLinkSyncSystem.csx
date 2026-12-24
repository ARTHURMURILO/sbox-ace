using System;
using System.Collections.Generic;
using Sandbox;

/// <summary>
/// Host -> client link-state replication for mobility.
///
/// The authoritative link lists (engine.FuelLinks/GearLinks, gearbox.EngineLinks/
/// WheelLinks, tank.EngineLinks) are [Property] (save/dupe) and are only mutated on the
/// host. Clients therefore had empty lists: no link ropes (AceMobilityRopeSystem reads
/// those lists), no link state in menus/tools. This system diffs the live host edge set
/// and broadcasts each added/removed edge via Rpc.Broadcast (reliable), and re-sends the
/// whole edge set when a client joins. It also covers links created outside the tool
/// (AD3 paste, stretch/angle auto-unlink, probes) because it observes the lists rather
/// than hooking individual call sites.
///
/// Edge kinds: 0 engine->fuel tank, 1 engine->gearbox, 2 gearbox->wheel/nested gearbox.
/// In singleplayer (no remote clients) no RPC is sent; the last edge set is still kept
/// so the first joining client gets a full refresh.
/// </summary>
public sealed class AceMobilityLinkSyncSystem : GameObjectSystem
{
	// Must match AceMobilityLink.MirrorKind* (literals here: Breen does not resolve a
	// const initializer that names another script class's const; it logs a warning and
	// falls back to the default value — which would have made all three kinds 0).
	const int KindFuel = 0;
	const int KindGear = 1;
	const int KindWheel = 2;

	sealed class LinkEdge
	{
		public GameObject Master;
		public GameObject Target;
		public int Kind;
	}

	readonly Dictionary<string, LinkEdge> _sent = new Dictionary<string, LinkEdge>();
	double _nextScan;
	int _lastClientCount = -1;

	/// <summary>Diagnostics: edges broadcast as added / removed / full refresh resends (probe/tooling).</summary>
	public int EdgesAdded { get; private set; }
	public int EdgesRemoved { get; private set; }
	public int FullRefreshes { get; private set; }
	public int ClientCount { get; private set; }
	/// <summary>Number of link edges currently tracked from host lists (diagnostic).</summary>
	public int TrackedEdges => _sent.Count;

	public AceMobilityLinkSyncSystem( Scene scene ) : base( scene )
	{
		Listen( GameObjectSystem.Stage.StartUpdate, 255, Tick, "ACE mobility link sync" );
	}

	static string KeyFor( GameObject master, GameObject target, int kind )
	{
		return master.Id.ToString( "N" ) + ":" + target.Id.ToString( "N" ) + ":" + kind;
	}

	static void AddEdge( Dictionary<string, LinkEdge> edges, GameObject master, GameObject target, int kind )
	{
		if ( master == null || !master.IsValid() || target == null || !target.IsValid() ) return;
		string key = KeyFor( master, target, kind );
		if ( edges.ContainsKey( key ) ) return;
		LinkEdge edge = new LinkEdge();
		edge.Master = master;
		edge.Target = target;
		edge.Kind = kind;
		edges[key] = edge;
	}

	void CollectEdges( Dictionary<string, LinkEdge> edges )
	{
		foreach ( AceEngineComponent engine in Scene.GetAllComponents<AceEngineComponent>() )
		{
			if ( engine == null || !engine.IsValid() || engine.GameObject == null ) continue;
			GameObject engineGo = engine.GameObject;
			if ( engine.FuelLinks != null )
			{
				for ( int i = 0; i < engine.FuelLinks.Count; i++ )
					AddEdge( edges, engineGo, engine.FuelLinks[i], KindFuel );
			}
			if ( engine.GearLinks != null )
			{
				for ( int i = 0; i < engine.GearLinks.Count; i++ )
					AddEdge( edges, engineGo, engine.GearLinks[i], KindGear );
			}
		}
		foreach ( AceGearboxComponent gearbox in Scene.GetAllComponents<AceGearboxComponent>() )
		{
			if ( gearbox == null || !gearbox.IsValid() || gearbox.GameObject == null ) continue;
			GameObject gearboxGo = gearbox.GameObject;
			if ( gearbox.WheelLinks != null )
			{
				for ( int i = 0; i < gearbox.WheelLinks.Count; i++ )
					AddEdge( edges, gearboxGo, gearbox.WheelLinks[i], KindWheel );
			}
		}
	}

	void Tick()
	{
		if ( !Game.IsPlaying || Scene == null || !Scene.IsValid() || !Networking.IsHost ) return;
		double now = Time.NowDouble;
		if ( now < _nextScan ) return;
		_nextScan = now + 0.15;

		int clientCount = 0;
		try
		{
			foreach ( Connection c in Connection.All )
				if ( c != null && !c.IsHost ) clientCount++;
		}
		catch { clientCount = 0; }
		ClientCount = clientCount;

		Dictionary<string, LinkEdge> current = new Dictionary<string, LinkEdge>();
		CollectEdges( current );

		bool joined = clientCount > 0 && clientCount > _lastClientCount;
		_lastClientCount = clientCount;

		// Track the authoritative set even with no clients, so the first joining client
		// can be sent a full refresh.
		if ( clientCount <= 0 )
		{
			_sent.Clear();
			foreach ( KeyValuePair<string, LinkEdge> kv in current ) _sent[kv.Key] = kv.Value;
			return;
		}

		if ( joined )
		{
			// Give the newly connected peer every current edge. Existing peers get
			// duplicates, which ApplyMirroredEdge ignores.
			foreach ( KeyValuePair<string, LinkEdge> kv in current )
			{
				LinkEdge edge = kv.Value;
				if ( edge.Master == null || edge.Target == null || !edge.Master.IsValid() || !edge.Target.IsValid() ) continue;
				AceEngineComponent.RpcMobilityLinkMirror( edge.Master, edge.Target, edge.Kind, true );
				EdgesAdded++;
			}
			FullRefreshes++;
		}
		else
		{
			foreach ( KeyValuePair<string, LinkEdge> kv in current )
			{
				if ( _sent.ContainsKey( kv.Key ) ) continue;
				LinkEdge edge = kv.Value;
				AceEngineComponent.RpcMobilityLinkMirror( edge.Master, edge.Target, edge.Kind, true );
				EdgesAdded++;
			}
			List<string> removed = new List<string>();
			foreach ( KeyValuePair<string, LinkEdge> kv in _sent )
			{
				if ( !current.ContainsKey( kv.Key ) ) removed.Add( kv.Key );
			}
			for ( int i = 0; i < removed.Count; i++ )
			{
				LinkEdge edge = _sent[removed[i]];
				// Destroyed endpoints cannot be sent over the network; the client's
				// rope renderer already ignores invalid references.
				if ( edge.Master == null || edge.Target == null || !edge.Master.IsValid() || !edge.Target.IsValid() ) continue;
				AceEngineComponent.RpcMobilityLinkMirror( edge.Master, edge.Target, edge.Kind, false );
				EdgesRemoved++;
			}
		}

		_sent.Clear();
		foreach ( KeyValuePair<string, LinkEdge> kv in current ) _sent[kv.Key] = kv.Value;
	}
}
