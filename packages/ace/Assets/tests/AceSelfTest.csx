using System;
using System.Linq;

/// <summary>
/// Play-mode smoke test for the ACE core. Add this component to any GameObject in the startup
/// scene and read the console for "[ACE]" lines ending in "AceSelfTest: PASS".
/// It creates a temporary root with two AceSelfTestEntity components, checks registration,
/// change events, disable/enable and destruction. It never saves itself and makes no network
/// mutations. Only runs while a game is playing.
/// </summary>
public sealed class AceSelfTest : Component
{
	TimeSince _since = 0f;
	AceWorld _world;
	GameObject _root;
	AceSelfTestEntity _first;
	AceSelfTestEntity _second;
	int _baseline;
	int _added;
	int _removed;
	int _changed;
	string _lastChange = "";
	int _phase;
	int _failures;
	bool _initialized;

	// Initialization is lazy: OnStart can run before Game.IsPlaying is true in some launch paths,
	// and this component must never create test objects while the editor is not in play mode.
	void Initialize()
	{
		_initialized = true;
		_world = Scene.GetSystem<AceWorld>();
		if ( _world == null )
		{
			AceLog.Error( "AceSelfTest: no AceWorld system in scene (FAIL)" );
			_phase = 99;
			return;
		}

		_world.EntityAdded += OnAdded;
		_world.EntityRemoved += OnRemoved;
		_world.EntityChanged += OnChanged;
		_baseline = _world.Count;
		_phase = 0;
		AceLog.Info( $"AceSelfTest: begin (baseline entities={_baseline})" );
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying || _phase >= 6 ) return;
		if ( !_initialized )
		{
			Initialize();
			return;
		}
		if ( _since < 0.2f ) return;
		_since = 0f;

		switch ( _phase )
		{
			case 0:
				_root = Scene.CreateObject( true );
				_root.Name = "ACE SelfTest Root";
				_first = _root.AddComponent<AceSelfTestEntity>();
				_second = _root.AddComponent<AceSelfTestEntity>();
				if ( _first == null || _second == null )
				{
					Fail( "could not add AceSelfTestEntity components" );
					Finish();
					return;
				}
				AceLog.Info( "AceSelfTest: created root with two AceSelfTestEntity components" );
				_phase = 1;
				break;

			case 1:
				Check( _world.Count == _baseline + 2, $"world count {_world.Count}, expected {_baseline + 2}" );
				Check( _added == 2, $"added events {_added}, expected 2" );
				Check( _world.OnRoot( _root ).Count() == 2, "OnRoot should find two entities" );
				Check( _world.OfType( nameof( AceSelfTestEntity ) ).Count() == 2, "OfType should find two entities" );
				Check( _world.Has( _root, nameof( AceSelfTestEntity ) ), "Has(root, type) should be true" );
				Check( _first.World == _world, "entity.World should be the scene AceWorld" );
				Check( _first.AceType == nameof( AceSelfTestEntity ), $"entity.AceType was '{_first.AceType}'" );
				Check( _first.EntityId != Guid.Empty, "entity id should not be empty" );
				Check( _first.RootId == _root.Id, "entity root id should match the root GameObject" );
				AceLog.Info( "AceSelfTest: registration checks done" );
				_first.NotifyChanged( "selftest" );
				_phase = 2;
				break;

			case 2:
				Check( _changed == 1, $"changed events {_changed}, expected 1" );
				Check( _first.Revision == 1, $"entity revision {_first.Revision}, expected 1" );
				Check( _lastChange == "selftest", $"last change label was '{_lastChange}'" );
				AceLog.Info( "AceSelfTest: changed-event checks done" );
				_first.Enabled = false;
				_phase = 3;
				break;

			case 3:
				Check( _world.Count == _baseline + 1, $"world count after disable {_world.Count}, expected {_baseline + 1}" );
				Check( _removed == 1, $"removed events {_removed}, expected 1" );
				Check( _world.Find( _first.EntityId ) == null, "disabled entity should not be findable" );
				AceLog.Info( "AceSelfTest: disable checks done" );
				_first.Enabled = true;
				_phase = 4;
				break;

			case 4:
				Check( _world.Count == _baseline + 2, $"world count after re-enable {_world.Count}, expected {_baseline + 2}" );
				Check( _added == 3, $"added events after re-enable {_added}, expected 3" );
				Check( _world.Find( _first.EntityId ) == _first, "re-enabled entity should be findable" );
				AceLog.Info( "AceSelfTest: re-enable checks done" );
				_root.Destroy();
				_phase = 5;
				break;

			case 5:
				Check( _world.Count == _baseline, $"world count after destroy {_world.Count}, expected {_baseline}" );
				Check( _removed == 3, $"removed events after destroy {_removed}, expected 3" );
				AceLog.Info( "AceSelfTest: destroy checks done" );
				Finish();
				break;
		}
	}

	void OnAdded( AceEntity entity ) => _added++;
	void OnRemoved( AceEntity entity ) => _removed++;
	void OnChanged( AceEntity entity, string change )
	{
		_changed++;
		_lastChange = change ?? "";
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		Fail( failure );
	}

	void Fail( string message )
	{
		_failures++;
		AceLog.Warning( "AceSelfTest: FAIL " + message );
	}

	void Finish()
	{
		_phase = 6;
		if ( _world != null )
		{
			_world.EntityAdded -= OnAdded;
			_world.EntityRemoved -= OnRemoved;
			_world.EntityChanged -= OnChanged;
		}
		if ( _failures == 0 )
			AceLog.Info( "AceSelfTest: PASS (lifecycle, registry, change/disable/enable/destroy)" );
		else
			AceLog.Error( $"AceSelfTest: FAILED with {_failures} failed check(s)" );
	}
}
