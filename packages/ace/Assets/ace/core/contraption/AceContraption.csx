using System;
using System.Collections.Generic;
using System.Linq;

/// <summary>
/// One connected component of the ACE contraption graph. A contraption is a plain object owned by
/// <see cref="AceContraptionGraph"/>; it is never serialized, and S&box's per-scene graph rebuilds
/// contraptions when a scene loads. Its <see cref="Id"/> stays the same while parts are added,
/// merged or split (the surviving side of a merge/split keeps its identity).
///
/// A member is a "part": a GameObject with an enabled Rigidbody or AceEntity (see the graph
/// contract). ACE entity components are the AceEntity components on those member roots.
/// </summary>
public sealed class AceContraption
{
	readonly AceContraptionGraph _graph;
	readonly Dictionary<Guid, GameObject> _parts = new();

	internal AceContraption( AceContraptionGraph graph, Guid id )
	{
		_graph = graph;
		Id = id;
	}

	/// <summary>Stable per-session identity. It is preserved through add/merge/split on the surviving contraption.</summary>
	public Guid Id { get; private set; }

	/// <summary>True once this contraption was merged away or dissolved. Removed contraptions are dead snapshots (CFW keeps their member table for the removed/merged callback).</summary>
	public bool IsRemoved { get; private set; }

	/// <summary>Number of member parts.</summary>
	public int Count => _parts.Count;

	/// <summary>Snapshot of member parts, ordered by GameObject id for deterministic callbacks/tests.</summary>
	public IReadOnlyList<GameObject> Parts
	{
		get
		{
			var list = new List<GameObject>();
			foreach ( var id in SortedIds() )
			{
				if ( _parts.TryGetValue( id, out var part ) ) list.Add( part );
			}
			return list;
		}
	}

	/// <summary>Live sum of member Rigidbody masses: MassOverride when > 0, else Rigidbody.Mass. CFW recomputes mass through PhysObj:SetMass; S&box has no such hook, so this is computed on read. (A freshly created frozen body can report Mass 0 while MassOverride is already set; the override is the effective mass.)</summary>
	public float Mass
	{
		get
		{
			float total = 0f;
			foreach ( var part in _parts.Values )
			{
				if ( part == null || !part.IsValid() ) continue;
				var body = part.GetComponent<Rigidbody>();
				if ( body == null || !body.IsValid() ) continue;
				// MassOverride overrides the body mass when > 0. A freshly created/frozen body can
				// report Mass == 0 until its physics body is realised, so prefer the override.
				total += body.MassOverride > 0f ? body.MassOverride : body.Mass;
			}
			return total;
		}
	}

	/// <summary>
	/// ACE entity components currently on member roots (the CFW "aceEntities" idea). This is computed live
	/// from components, so entity registration/removal after the part joined the contraption is reflected.
	/// </summary>
	public IReadOnlyList<AceEntity> AceEntities
	{
		get
		{
			var list = new List<AceEntity>();
			foreach ( var part in _parts.Values )
			{
				if ( part == null || !part.IsValid() ) continue;
				foreach ( var entity in part.GetComponents<AceEntity>() )
				{
					if ( entity != null ) list.Add( entity );
				}
			}
			list.Sort( CompareEntities );
			return list;
		}
	}

	/// <summary>
	/// Parts a projectile from this contraption should ignore: every member root that carries at least one
	/// AceEntity component. This mirrors the CFW ACE extension, which fills con.BulletFilter only with
	/// ACE/ACF entities (plain armor props were not class-prefixed in GMod). Use Parts when a consumer
	/// needs every member. Does not yet apply itself to any S&box trace.
	/// </summary>
	public IReadOnlyList<GameObject> BulletFilter
	{
		get
		{
			var list = new List<GameObject>();
			foreach ( var id in SortedIds() )
			{
				if ( !_parts.TryGetValue( id, out var part ) || part == null || !part.IsValid() ) continue;
				foreach ( var entity in part.GetComponents<AceEntity>() )
				{
					if ( entity != null )
					{
						list.Add( part );
						break;
					}
				}
			}
			return list;
		}
	}

	/// <summary>True when the part id is a member of this contraption.</summary>
	public bool Contains( Guid partId ) => _parts.ContainsKey( partId );

	/// <summary>True when the GameObject's id is a member of this contraption.</summary>
	public bool Contains( GameObject part ) => part != null && _parts.ContainsKey( part.Id );

	/// <summary>
	/// CFW GetACEBaseplate equivalent: the hierarchy-unparented member with the most joint edges (all
	/// active joint components count, not just welds), falling back to any hierarchy-unparented member.
	/// "Unparented" means no ancestor is a part: root GameObjects (whose Parent is the scene root
	/// GameObject in S&box) and parts under non-part groups qualify; parts under Multi-Parent do not.
	/// Null when the contraption has no such member with a Rigidbody.
	/// </summary>
	public GameObject GetACEBaseplate()
	{
		if ( _parts.Count == 0 ) return null;

		GameObject best = null;
		GameObject fallback = null;
		int bestCount = -1;

		foreach ( var id in SortedIds() )
		{
			if ( !_parts.TryGetValue( id, out var part ) || part == null || !part.IsValid() ) continue;

			var body = part.GetComponent<Rigidbody>();
			if ( body == null || !body.IsValid() ) continue;

			// Root GameObjects in S&box are parented to the scene root GameObject, so "unparented"
			// cannot be Parent == null. A part is hierarchy-parented (for baseplate purposes) only
			// when its parent chain contains another part (e.g. Multi-Parent).
			if ( part.Parent != null && _graph.GetOwningPart( part.Parent ) != null ) continue;

			fallback = part;
			int count = _graph.GetJointDegree( part.Id );
			if ( count > bestCount )
			{
				bestCount = count;
				best = part;
			}
		}

		if ( best != null ) return best;
		return fallback;
	}

	internal GameObject GetPartObject( Guid id )
	{
		_parts.TryGetValue( id, out var part );
		return part;
	}

	internal List<Guid> PartIdsSorted() => SortedIds();

	internal void AddInternal( GameObject part )
	{
		if ( part == null ) return;
		_parts[part.Id] = part;
	}

	internal bool RemoveInternal( Guid id ) => _parts.Remove( id );

	internal void MarkRemoved()
	{
		IsRemoved = true;
	}

	List<Guid> SortedIds()
	{
		var ids = _parts.Keys.ToList();
		ids.Sort( CompareIds );
		return ids;
	}

	int CompareIds( Guid a, Guid b )
	{
		return a.ToString().CompareTo( b.ToString() );
	}

	int CompareEntities( AceEntity a, AceEntity b )
	{
		int type = a.AceType.CompareTo( b.AceType );
		if ( type != 0 ) return type;
		return a.EntityId.ToString().CompareTo( b.EntityId.ToString() );
	}
}
