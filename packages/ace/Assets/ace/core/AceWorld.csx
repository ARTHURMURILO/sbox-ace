using System;
using System.Collections.Generic;
using System.Linq;

/// <summary>
/// Per-scene ACE registry and lifecycle hub. S&box creates one GameObjectSystem per scene and
/// disposes it with the scene, so there is no static state, no cross-scene leak, and maps/
/// hot reloads get a fresh registry. Components find it with Scene.GetSystem&lt;AceWorld&gt;().
///
/// Registration is local to each machine: on the host and on clients every enabled ACE
/// component registers when it spawns and unregisters when disabled/destroyed. Events are
/// local notifications; gameplay mutations and replication are the responsibility of the
/// owning component (host-authoritative).
/// </summary>
public sealed class AceWorld : GameObjectSystem
{
	readonly Dictionary<Guid, AceEntity> _entities = new();
	readonly Dictionary<string, HashSet<AceEntity>> _byType = new();

	// Script classes reject `event` declarations, so observers are plain Action auto-properties
	// (the same shape AD3 uses for its OnSpawned callback). Subscribe with += / -= or assign a
	// delegate; set to null to clear. Callbacks run on the machine where the change happens.
	// EntityAdded: an enabled ACE entity registered.
	public Action<AceEntity> EntityAdded { get; set; }

	// EntityRemoved: an ACE entity was disabled or destroyed.
	public Action<AceEntity> EntityRemoved { get; set; }

	// EntityChanged: AceEntity.NotifyChanged(entity, optional label).
	public Action<AceEntity, string> EntityChanged { get; set; }

	public AceWorld( Scene scene ) : base( scene )
	{
		Listen( GameObjectSystem.Stage.SceneLoaded, 0, OnSceneLoaded, "ACE world lifecycle" );
	}

	void OnSceneLoaded()
	{
		// Game.IsPlaying can still be false during the SceneLoaded stage of play_start; the scene's
		// IsEditor flag is the reliable "this is not an editor preview" test here.
		if ( Scene != null && !Scene.IsEditor )
		{
			AceLog.Info( $"AceWorld ready on scene '{Scene.Name}' (host={Networking.IsHost})." );
		}
	}

	/// <summary>Number of enabled registered ACE components.</summary>
	public int Count => _entities.Count;

	/// <summary>Snapshot of every enabled registered ACE component.</summary>
	public IReadOnlyList<AceEntity> All => _entities.Values.ToList();

	/// <summary>Find an entity by its stable Component.Id.</summary>
	public AceEntity Find( Guid entityId )
	{
		_entities.TryGetValue( entityId, out var entity );
		return entity;
	}

	/// <summary>All enabled ACE components whose class name equals <paramref name="aceType"/>.</summary>
	public IEnumerable<AceEntity> OfType( string aceType )
	{
		if ( aceType == null || !_byType.TryGetValue( aceType, out var set ) ) return Enumerable.Empty<AceEntity>();
		return set;
	}

	/// <summary>All enabled ACE components on a root GameObject.</summary>
	public IEnumerable<AceEntity> OnRoot( GameObject root )
	{
		if ( !root.IsValid() ) return Enumerable.Empty<AceEntity>();
		return _entities.Values.Where( e => e.GameObject == root );
	}

	/// <summary>True when the root has an enabled ACE component of this class name.</summary>
	public bool Has( GameObject root, string aceType )
	{
		return OnRoot( root ).Any( e => e.AceType == aceType );
	}

	internal void Register( AceEntity entity )
	{
		if ( entity == null || entity.GameObject == null ) return;
		var id = entity.EntityId;
		if ( _entities.ContainsKey( id ) ) return;

		_entities[id] = entity;
		var type = entity.AceType;
		if ( !_byType.TryGetValue( type, out var set ) )
		{
			set = new HashSet<AceEntity>();
			_byType[type] = set;
		}
		set.Add( entity );

		var added = EntityAdded;
		if ( added != null ) added( entity );
	}

	internal void Unregister( AceEntity entity )
	{
		if ( entity == null ) return;
		if ( !_entities.Remove( entity.EntityId ) ) return;

		if ( _byType.TryGetValue( entity.AceType, out var set ) )
		{
			set.Remove( entity );
			if ( set.Count == 0 ) _byType.Remove( entity.AceType );
		}

		var removed = EntityRemoved;
		if ( removed != null ) removed( entity );
	}

	internal void NotifyChanged( AceEntity entity, string change )
	{
		if ( entity == null || !_entities.ContainsKey( entity.EntityId ) ) return;
		entity.BumpRevision();
		var changed = EntityChanged;
		if ( changed != null ) changed( entity, change );
	}
}
