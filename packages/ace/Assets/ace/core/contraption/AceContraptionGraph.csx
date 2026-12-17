using System;
using System.Collections.Generic;
using System.Linq;

/// <summary>Edge counts between two parts. Total is the current CFW-style link count; the per-source counts are refreshed each scan for baseplate/joint-degree queries.</summary>
public sealed class AceContraptionEdge
{
	public Guid A;
	public Guid B;
	public int Total;
	public int Joint;
	public int Parent;
	public int Manual;
}

/// <summary>
/// Per-scene ACE contraption graph (CFW port). S&box creates one GameObjectSystem per scene and
/// disposes it with the scene, so nothing is static or survives a scene unload.
///
/// Nodes ("parts") are GameObjects with an enabled Rigidbody or AceEntity component. Edges come from:
///   - enabled, non-broken Joint components except PhysicsFilter (FixedJoint, HingeJoint, BallJoint,
///     etc.): source is AnchorBody (or the joint's GameObject), target is Body. Each endpoint is
///     resolved up the GameObject.Parent chain to the nearest part, so stock tool anchors work;
///   - GameObject.Parent links: each part is linked to its nearest ancestor part;
///   - enabled AceContraptionLink components (explicit manual link with a Target).
/// PhysicsFilter is a Joint subclass used only for no-collide collision suppression; it is NOT a
/// connectivity link (matching GMod NoCollide not joining contraptions).
///
/// Discovery is by polling (~0.2 s) plus an immediate-ish refresh when AceWorld reports an entity
/// added/removed; tools that change links can call RefreshNow() for same-frame visibility. Topology
/// changes are applied incrementally as CFW link-count add/remove operations, including CFW's merge,
/// split, isolate-popping and callback ordering. This is a local view on every machine; gameplay
/// mutations remain host-authoritative.
/// </summary>
public sealed class AceContraptionGraph : GameObjectSystem
{
	/// <summary>Seconds between periodic link scans.</summary>
	public const float RefreshInterval = 0.2f;

	const int KindJoint = 0;
	const int KindParent = 1;
	const int KindManual = 2;

	readonly Dictionary<Guid, AceContraption> _contraptions = new();
	readonly Dictionary<Guid, AceContraption> _partOwner = new();
	readonly Dictionary<string, AceContraptionEdge> _edges = new();
	readonly Dictionary<Guid, HashSet<Guid>> _adjacency = new();
	readonly Dictionary<Guid, GameObject> _knownParts = new();
	readonly Dictionary<Guid, int> _jointDegrees = new();

	AceWorld _world;
	bool _wired;
	bool _dirty = true;
	bool _refreshing;
	float _sinceRefresh;

	// Script classes reject C# events; these are callable auto-properties like AceWorld's. Subscribe
	// with += / -= or assign a delegate. Invoke order follows CFW's hooks:
	//   new contraption: ContraptionCreated(empty), then PartAdded per part.
	//   merge: PartAdded for each moved part, then ContraptionMerged(absorbed, survivor); no PartRemoved.
	//   split: ContraptionCreated(new), PartRemoved/PartAdded per moved part, then ContraptionSplit(original, new).
	//   dissolution: PartRemoved for each part, then ContraptionRemoved when the last part leaves.
	public Action<AceContraption> ContraptionCreated { get; set; }
	public Action<AceContraption> ContraptionRemoved { get; set; }
	public Action<AceContraption, AceContraption> ContraptionMerged { get; set; }
	public Action<AceContraption, AceContraption> ContraptionSplit { get; set; }
	public Action<AceContraption, GameObject> PartAdded { get; set; }
	public Action<AceContraption, GameObject> PartRemoved { get; set; }

	public AceContraptionGraph( Scene scene ) : base( scene )
	{
		Listen( GameObjectSystem.Stage.StartUpdate, 100, OnStartUpdate, "ACE contraption graph" );
	}

	void OnStartUpdate()
	{
		if ( !Game.IsPlaying || Scene == null || Scene.IsEditor ) return;

		EnsureWired();

		_sinceRefresh += Time.Delta;
		if ( !_dirty && _sinceRefresh < RefreshInterval ) return;

		RefreshNow();
	}

	void EnsureWired()
	{
		if ( _wired ) return;

		_world = Scene.GetSystem<AceWorld>();
		if ( _world == null ) return;

		_world.EntityAdded += OnAceEntityChanged;
		_world.EntityRemoved += OnAceEntityChanged;
		_wired = true;
	}

	void OnAceEntityChanged( AceEntity entity )
	{
		_dirty = true;
	}

	/// <summary>
	/// Rebuilds the desired edge set from the current scene and applies only the differences to the
	/// graph topology (CFW connect/disconnect semantics). Safe to call from tools after changing links;
	/// re-entrant calls from callbacks are ignored.
	/// </summary>
	public void RefreshNow()
	{
		if ( _refreshing ) return;
		if ( Scene == null || !Scene.IsValid ) return;

		_dirty = false;
		_sinceRefresh = 0f;
		_refreshing = true;
		try
		{
			RefreshCore();
		}
		finally
		{
			_refreshing = false;
		}
	}

	void RefreshCore()
	{
		// --- Current part candidates ---
		var currentParts = new Dictionary<Guid, GameObject>();

		foreach ( var body in Scene.GetAllComponents<Rigidbody>() )
		{
			if ( body == null ) continue;
			var go = body.GameObject;
			if ( go == null || !go.IsValid() ) continue;
			currentParts[go.Id] = go;
		}

		// Hosts of enabled ACE components are parts even without a Rigidbody (parent-only builds).
		foreach ( var entity in Scene.GetAllComponents<AceEntity>() )
		{
			if ( entity == null ) continue;
			var go = entity.GameObject;
			if ( go == null || !go.IsValid() ) continue;
			currentParts[go.Id] = go;
		}
		if ( _world != null )
		{
			foreach ( var entity in _world.All )
			{
				if ( entity == null ) continue;
				var go = entity.GameObject;
				if ( go == null || !go.IsValid() ) continue;
				currentParts[go.Id] = go;
			}
		}

		// --- Desired edges, rebuilt from the scene ---
		var desired = new Dictionary<string, AceContraptionEdge>();

		void AddDesired( GameObject partA, GameObject partB, int kind )
		{
			if ( partA == null || partB == null || !partA.IsValid() || !partB.IsValid() ) return;
			if ( !currentParts.ContainsKey( partA.Id ) || !currentParts.ContainsKey( partB.Id ) ) return;

			var a = partA.Id;
			var b = partB.Id;
			if ( a == b ) return;
			if ( CompareGuid( a, b ) > 0 ) { var t = a; a = b; b = t; }

			var key = MakeEdgeKey( a, b );
			if ( !desired.TryGetValue( key, out var edge ) )
			{
				edge = new AceContraptionEdge { A = a, B = b };
				desired[key] = edge;
			}

			edge.Total++;
			if ( kind == KindJoint ) edge.Joint++;
			else if ( kind == KindParent ) edge.Parent++;
			else edge.Manual++;
		}

		// Parent links: each part links to its nearest ancestor part, skipping helper/group nodes.
		foreach ( var part in currentParts.Values )
		{
			var parent = part.Parent;
			int steps = 0;
			while ( parent != null && parent.IsValid() && steps < 1024 )
			{
				if ( currentParts.ContainsKey( parent.Id ) )
				{
					AddDesired( part, parent, KindParent );
					break;
				}
				parent = parent.Parent;
				steps++;
			}
		}

		// Joint links. PhysicsFilter is a Joint subclass used for no-collide, not connectivity.
		foreach ( var joint in Scene.GetAllComponents<Joint>() )
		{
			if ( joint == null ) continue;
			if ( joint is PhysicsFilter ) continue;
			if ( joint.IsBroken || joint.StartBroken ) continue;

			var source = joint.AnchorBody;
			if ( !IsLive( source ) ) source = joint.GameObject;
			if ( !IsLive( source ) ) source = joint.Object1;

			var target = joint.Body;
			if ( !IsLive( target ) ) target = joint.Object2;

			if ( !IsLive( source ) || !IsLive( target ) ) continue;

			var partA = GetOwningPart( source );
			var partB = GetOwningPart( target );
			AddDesired( partA, partB, KindJoint );
		}

		// Explicit manual links.
		foreach ( var link in Scene.GetAllComponents<AceContraptionLink>() )
		{
			if ( link == null ) continue;
			if ( !IsLive( link.GameObject ) || !IsLive( link.Target ) ) continue;
			var partA = GetOwningPart( link.GameObject );
			var partB = GetOwningPart( link.Target );
			AddDesired( partA, partB, KindManual );
		}

		// Keep old part objects while removals are processed, add new ones for additions.
		foreach ( var pair in currentParts )
		{
			_knownParts[pair.Key] = pair.Value;
		}

		// --- Apply differences (additions before removals, deterministic key order) ---
		var keys = new List<string>();
		foreach ( var key in _edges.Keys ) keys.Add( key );
		foreach ( var key in desired.Keys ) if ( !_edges.ContainsKey( key ) ) keys.Add( key );
		keys.Sort( ( x, y ) => x.CompareTo( y ) );

		foreach ( var key in keys )
		{
			int have = _edges.TryGetValue( key, out var existing ) ? existing.Total : 0;
			int want = desired.TryGetValue( key, out var wanted ) ? wanted.Total : 0;
			for ( int i = have; i < want; i++ )
			{
				var e = desired[key];
				ConnectParts( e.A, e.B );
			}
		}

		foreach ( var key in keys )
		{
			int have = _edges.TryGetValue( key, out var existing ) ? existing.Total : 0;
			int want = desired.TryGetValue( key, out var wanted ) ? wanted.Total : 0;
			for ( int i = have; i > want; i-- )
			{
				var e = _edges[key];
				DisconnectParts( e.A, e.B );
			}
		}

		// Record per-kind counts for the surviving edges and refresh baseplate joint degrees.
		foreach ( var pair in _edges )
		{
			if ( desired.TryGetValue( pair.Key, out var d ) )
			{
				pair.Value.Joint = d.Joint;
				pair.Value.Parent = d.Parent;
				pair.Value.Manual = d.Manual;
			}
		}

		_jointDegrees.Clear();
		foreach ( var edge in _edges.Values )
		{
			if ( edge.Joint <= 0 ) continue;
			AddJointDegree( edge.A, edge.Joint );
			AddJointDegree( edge.B, edge.Joint );
		}

		// Forget parts that no longer exist in the scene.
		var stale = new List<Guid>();
		foreach ( var id in _knownParts.Keys )
		{
			if ( !currentParts.ContainsKey( id ) ) stale.Add( id );
		}
		foreach ( var id in stale ) _knownParts.Remove( id );
	}

	// --- Topology (CFW connect/disconnect semantics) ---

	void ConnectParts( Guid aId, Guid bId )
	{
		if ( aId == bId ) return;
		if ( CompareGuid( aId, bId ) > 0 ) { var t = aId; aId = bId; bId = t; }

		var key = MakeEdgeKey( aId, bId );
		if ( _edges.TryGetValue( key, out var existing ) )
		{
			existing.Total++;
			return;
		}

		var goA = GetKnownPart( aId );
		var goB = GetKnownPart( bId );
		if ( !IsLive( goA ) || !IsLive( goB ) ) return;

		_edges[key] = new AceContraptionEdge { A = aId, B = bId, Total = 1 };
		AddAdjacency( aId, bId );

		var ca = GetContraptionById( aId );
		var cb = GetContraptionById( bId );

		if ( ca != null && cb != null )
		{
			if ( ca != cb ) MergeSurvivor( ca, cb );
		}
		else if ( ca != null )
		{
			AddPartTo( ca, bId );
		}
		else if ( cb != null )
		{
			AddPartTo( cb, aId );
		}
		else
		{
			var con = CreateContraption();
			AddPartTo( con, aId );
			AddPartTo( con, bId );
		}
	}

	// CFW keeps the bigger contraption on a merge. Equal sizes keep the contraption with the lower
	// Guid string (deterministic; CFW's own tie depended on argument order).
	void MergeSurvivor( AceContraption ca, AceContraption cb )
	{
		AceContraption survivor;
		AceContraption absorbed;

		if ( ca.Count > cb.Count ) { survivor = ca; absorbed = cb; }
		else if ( cb.Count > ca.Count ) { survivor = cb; absorbed = ca; }
		else if ( CompareGuid( ca.Id, cb.Id ) <= 0 ) { survivor = ca; absorbed = cb; }
		else { survivor = cb; absorbed = ca; }

		var ids = absorbed.PartIdsSorted();
		foreach ( var id in ids )
		{
			// CFW's Merge calls Add on every entity; it does not fire entityRemoved for the absorbed
			// contraption's members and it leaves the absorbed member table intact for the hook.
			AddPartTo( survivor, id );
		}

		absorbed.MarkRemoved();
		_contraptions.Remove( absorbed.Id );

		var handlers = ContraptionMerged;
		if ( handlers != null ) handlers( absorbed, survivor );
	}

	void DisconnectParts( Guid aId, Guid bId )
	{
		if ( aId == bId ) return;
		if ( CompareGuid( aId, bId ) > 0 ) { var t = aId; aId = bId; bId = t; }

		var key = MakeEdgeKey( aId, bId );
		if ( !_edges.TryGetValue( key, out var edge ) ) return;

		if ( edge.Total > 1 )
		{
			edge.Total--;
			return;
		}

		_edges.Remove( key );
		RemoveAdjacency( edge.A, edge.B );

		// CFW's link:Remove unlinks both endpoints and pops any endpoint that has no other links.
		// If an endpoint popped, disconnect stops here: no flood fill and no split event.
		bool popped = false;
		if ( !HasAdjacency( edge.A ) )
		{
			var conA = GetContraptionById( edge.A );
			if ( conA != null )
			{
				RemovePartFrom( conA, edge.A );
				popped = true;
			}
		}
		if ( !HasAdjacency( edge.B ) )
		{
			var conB = GetContraptionById( edge.B );
			if ( conB != null )
			{
				RemovePartFrom( conB, edge.B );
				popped = true;
			}
		}
		if ( popped ) return;

		// Both endpoints still have other links. If they can still reach each other the contraption
		// stays whole; otherwise split it.
		if ( IsReachable( edge.A, edge.B ) ) return;

		var original = GetContraptionById( edge.A );
		if ( original == null ) return;

		var reachable = ReachableSet( edge.A );
		var sideA = new List<Guid>();
		var sideB = new List<Guid>();
		foreach ( var id in original.PartIdsSorted() )
		{
			if ( reachable.Contains( id ) ) sideA.Add( id );
			else sideB.Add( id );
		}

		if ( sideA.Count == 0 || sideB.Count == 0 ) return;

		// Smaller side moves to a new contraption (so a vehicle losing a part keeps its contraption).
		// Equal sizes move the side whose lowest part id sorts first (deterministic).
		List<Guid> moved;
		if ( sideA.Count < sideB.Count ) moved = sideA;
		else if ( sideB.Count < sideA.Count ) moved = sideB;
		else if ( CompareGuid( sideA[0], sideB[0] ) < 0 ) moved = sideA;
		else moved = sideB;

		var newContraption = CreateContraption();
		foreach ( var id in moved )
		{
			RemovePartFrom( original, id );
			AddPartTo( newContraption, id );
		}

		var handlers = ContraptionSplit;
		if ( handlers != null ) handlers( original, newContraption );
	}

	AceContraption CreateContraption()
	{
		var con = new AceContraption( this, Guid.NewGuid() );
		_contraptions[con.Id] = con;

		var handlers = ContraptionCreated;
		if ( handlers != null ) handlers( con );

		return con;
	}

	void RemoveContraption( AceContraption con )
	{
		if ( !_contraptions.Remove( con.Id ) ) return;
		con.MarkRemoved();

		var handlers = ContraptionRemoved;
		if ( handlers != null ) handlers( con );
	}

	void AddPartTo( AceContraption con, Guid partId )
	{
		if ( con == null || con.Contains( partId ) ) return;

		var part = GetKnownPart( partId );
		if ( part == null ) return;

		con.AddInternal( part );
		_partOwner[partId] = con;

		var handlers = PartAdded;
		if ( handlers != null ) handlers( con, part );
	}

	void RemovePartFrom( AceContraption con, Guid partId )
	{
		if ( con == null ) return;

		var part = con.GetPartObject( partId );
		if ( !con.RemoveInternal( partId ) ) return;

		if ( _partOwner.TryGetValue( partId, out var owner ) && owner == con )
		{
			_partOwner.Remove( partId );
		}

		var handlers = PartRemoved;
		if ( handlers != null ) handlers( con, part );

		if ( con.Count == 0 ) RemoveContraption( con );
	}

	// --- Adjacency / reachability ---

	HashSet<Guid> AdjacencyFor( Guid id )
	{
		if ( !_adjacency.TryGetValue( id, out var set ) )
		{
			set = new HashSet<Guid>();
			_adjacency[id] = set;
		}
		return set;
	}

	void AddAdjacency( Guid a, Guid b )
	{
		AdjacencyFor( a ).Add( b );
		AdjacencyFor( b ).Add( a );
	}

	void RemoveAdjacency( Guid a, Guid b )
	{
		if ( _adjacency.TryGetValue( a, out var setA ) )
		{
			setA.Remove( b );
			if ( setA.Count == 0 ) _adjacency.Remove( a );
		}
		if ( _adjacency.TryGetValue( b, out var setB ) )
		{
			setB.Remove( a );
			if ( setB.Count == 0 ) _adjacency.Remove( b );
		}
	}

	bool HasAdjacency( Guid id )
	{
		return _adjacency.TryGetValue( id, out var set ) && set.Count > 0;
	}

	bool IsReachable( Guid from, Guid to )
	{
		if ( from == to ) return true;

		var visited = new HashSet<Guid>();
		var queue = new Queue<Guid>();
		visited.Add( from );
		queue.Enqueue( from );

		while ( queue.Count > 0 )
		{
			var current = queue.Dequeue();
			if ( !_adjacency.TryGetValue( current, out var neighbors ) ) continue;
			foreach ( var next in neighbors )
			{
				if ( next == to ) return true;
				if ( visited.Add( next ) ) queue.Enqueue( next );
			}
		}

		return false;
	}

	HashSet<Guid> ReachableSet( Guid from )
	{
		var visited = new HashSet<Guid>();
		var queue = new Queue<Guid>();
		visited.Add( from );
		queue.Enqueue( from );

		while ( queue.Count > 0 )
		{
			var current = queue.Dequeue();
			if ( !_adjacency.TryGetValue( current, out var neighbors ) ) continue;
			foreach ( var next in neighbors )
			{
				if ( visited.Add( next ) ) queue.Enqueue( next );
			}
		}

		return visited;
	}

	// --- Lookups ---

	/// <summary>Snapshot of every live contraption, ordered by Guid for deterministic iteration.</summary>
	public IReadOnlyList<AceContraption> Contraptions
	{
		get
		{
			var list = _contraptions.Values.ToList();
			list.Sort( ( a, b ) => CompareGuid( a.Id, b.Id ) );
			return list;
		}
	}

	public int ContraptionCount => _contraptions.Count;

	/// <summary>Snapshot of the parts known to the last refresh (all candidates, including unconnected ones).</summary>
	public IReadOnlyList<GameObject> Parts
	{
		get
		{
			var list = new List<GameObject>();
			var ids = _knownParts.Keys.ToList();
			ids.Sort( CompareGuid );
			foreach ( var id in ids )
			{
				if ( _knownParts.TryGetValue( id, out var part ) && IsLive( part ) ) list.Add( part );
			}
			return list;
		}
	}

	/// <summary>Contraption containing the part with this GameObject id, or null if unconnected/not refreshed yet.</summary>
	public AceContraption GetContraption( Guid partId )
	{
		_partOwner.TryGetValue( partId, out var con );
		return con;
	}

	/// <summary>Contraption containing the nearest owning part of this GameObject, or null.</summary>
	public AceContraption GetContraption( GameObject part )
	{
		var owning = GetOwningPart( part );
		if ( owning == null ) return null;
		return GetContraption( owning.Id );
	}

	/// <summary>True when both GameObjects resolve to parts in the same live contraption.</summary>
	public bool AreConnected( GameObject a, GameObject b )
	{
		var ca = GetContraption( a );
		var cb = GetContraption( b );
		return ca != null && ca == cb;
	}

	/// <summary>Nearest part in the GameObject's self-or-parent chain, skipping helper/group GameObjects.</summary>
	public GameObject GetOwningPart( GameObject go )
	{
		if ( go == null || !go.IsValid() ) return null;

		var current = go;
		int steps = 0;
		while ( current != null && current.IsValid() && steps < 1024 )
		{
			if ( IsPartObject( current ) ) return current;
			current = current.Parent;
			steps++;
		}
		return null;
	}

	/// <summary>True when the GameObject itself is a part (Rigidbody or AceEntity host), not a helper.</summary>
	public bool IsPart( GameObject go )
	{
		return go != null && go.IsValid() && IsPartObject( go );
	}

	/// <summary>
	/// ACE.GetPhysicalParent equivalent: the topmost part in the GameObject's parent chain (the part
	/// itself when it has no part ancestor). Helper/group nodes are skipped. ACE's ten-second cache is
	/// intentionally not ported; the walk is short and always current.
	/// </summary>
	public GameObject GetPhysicalParent( GameObject go )
	{
		var part = GetOwningPart( go );
		if ( part == null ) return null;

		var root = part;
		var parent = part.Parent;
		int steps = 0;
		while ( parent != null && parent.IsValid() && steps < 1024 )
		{
			if ( IsPartObject( parent ) ) root = parent;
			parent = parent.Parent;
			steps++;
		}
		return root;
	}

	/// <summary>Number of joint edges incident to a part from the last refresh (used for baseplate selection).</summary>
	public int GetJointDegree( Guid partId )
	{
		_jointDegrees.TryGetValue( partId, out var count );
		return count;
	}

	// --- Helpers ---

	bool IsPartObject( GameObject go )
	{
		if ( go == null || !go.IsValid() ) return false;
		return go.GetComponent<Rigidbody>() != null || go.GetComponent<AceEntity>() != null;
	}

	bool IsLive( GameObject go ) => go != null && go.IsValid();

	GameObject GetKnownPart( Guid id )
	{
		_knownParts.TryGetValue( id, out var go );
		return go;
	}

	AceContraption GetContraptionById( Guid partId )
	{
		_partOwner.TryGetValue( partId, out var con );
		return con;
	}

	int AddJointDegree( Guid partId, int count )
	{
		_jointDegrees.TryGetValue( partId, out var existing );
		existing += count;
		_jointDegrees[partId] = existing;
		return existing;
	}

	string MakeEdgeKey( Guid a, Guid b )
	{
		return a.ToString() + "|" + b.ToString();
	}

	int CompareGuid( Guid a, Guid b )
	{
		return a.ToString().CompareTo( b.ToString() );
	}
}
