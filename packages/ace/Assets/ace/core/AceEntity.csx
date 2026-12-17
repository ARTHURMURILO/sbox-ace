using System;

/// <summary>
/// Base component for every ACE entity/part. Derive concrete ACE components from this class
/// (one or more per root prop is allowed). Identity is the component's own stable Guid
/// (<see cref="Component.Id"/>, used by S&box serialization and dupes), and its type id is
/// the C# class name (e.g. "AceGun"). Registering/unregistering with the scene's
/// <see cref="AceWorld"/> is automatic for the enabled lifetime of the component.
/// </summary>
public class AceEntity : Component
{
	AceWorld _world;

	/// <summary>The per-scene world this entity is registered with (null while disabled or before registration).</summary>
	public AceWorld World => _world;

	/// <summary>
	/// Stable type identifier. Reflection (GetType) is unavailable to script modules, so every
	/// concrete component must override this with its own class name, e.g.
	/// `public override string AceType => "AceGun";`.
	/// </summary>
	public virtual string AceType => "AceEntity";

	/// <summary>Stable per-instance id. Survives dupes/saves through S&box component serialization.</summary>
	public Guid EntityId => Id;

	/// <summary>The root GameObject id; several ACE components may share one root.</summary>
	public Guid RootId => GameObject.Id;

	/// <summary>Monotonic local change counter. Bumped by <see cref="NotifyChanged"/>.</summary>
	public int Revision { get; private set; }

	/// <summary>True when this component may only exist once on a root prop (tools/stackers query this).</summary>
	public virtual bool UniquePerRoot => false;

	protected override void OnEnabled()
	{
		Register();
	}

	protected override void OnStart()
	{
		// Retry once at start in case the component woke before the scene's systems existed.
		if ( _world == null ) Register();
	}

	protected override void OnDisabled()
	{
		Unregister();
	}

	protected override void OnDestroy()
	{
		Unregister();
	}

	/// <summary>Lazily resolves the scene's AceWorld and registers this entity.</summary>
	protected void Register()
	{
		if ( _world != null ) return;

		var scene = Scene;
		if ( scene == null || !scene.IsValid ) return;

		_world = scene.GetSystem<AceWorld>();
		if ( _world == null )
		{
			AceLog.Warning( $"{AceType}: no AceWorld system in scene; entity is not registered." );
			return;
		}

		_world.Register( this );
	}

	void Unregister()
	{
		if ( _world == null ) return;
		var world = _world;
		_world = null;
		world.Unregister( this );
	}

	/// <summary>
	/// Reports a local state change. The world bumps the revision and raises EntityChanged for
	/// subscribers. Concrete components should call this after changing runtime (non-serialized)
	/// state; it does not itself send anything over the network.
	/// </summary>
	public void NotifyChanged( string change = null )
	{
		if ( _world == null ) return;
		_world.NotifyChanged( this, change );
	}

	internal void BumpRevision()
	{
		Revision++;
	}
}
