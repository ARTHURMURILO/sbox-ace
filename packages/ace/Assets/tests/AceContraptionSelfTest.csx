using System;
using System.Collections.Generic;

/// <summary>
/// Play-mode self-test for the ACE contraption graph. Add this component to a startup-scene object
/// and read the console for "[ACE] AceContraptionSelfTest: PASS". It creates temporary Rigidbody
/// props and stock FixedJoint/PhysicsFilter helpers, then checks weld, parent, cycle, isolate, split,
/// merge, PhysicsFilter-not-a-link, physical-parent, baseplate, mass and ACE-entity integration.
/// It never saves and makes no network mutations.
///
/// The graph covers the whole scene, and the official Sandbox play scene may spawn unrelated
/// rigs (gore/ragdoll/player props) while the probe runs. All callback counters below are therefore
/// filtered to this test's own part ids and contraption ids; checks never assume the scene has no
/// other contraptions. The test also tolerates batch-refresh semantics: several new links applied
/// in one refresh can create temporary contraptions and merge them, so only topology plus filtered
/// callbacks for one-connection operations are asserted.
/// </summary>
public sealed class AceContraptionSelfTest : Component
{
	TimeSince _since = 0f;
	bool _initialized;
	int _phase;
	int _failures;

	AceContraptionGraph _graph;
	readonly List<GameObject> _created = new();
	readonly HashSet<Guid> _trackedPartIds = new();
	readonly HashSet<Guid> _testContraptionIds = new();
	readonly HashSet<Guid> _countedCreatedIds = new();
	readonly HashSet<Guid> _createdIds = new();
	GameObject _p0, _p1, _p2, _p3, _p4;
	GameObject _w0, _w1, _w2, _w3;
	AceContraptionLink _link;

	int _createdCount, _removedCount, _mergedCount, _splitCount, _addedCount, _removedPartCount;
	int _lastMergedAbsorbedCount, _lastMergedSurvivorCount, _lastSplitOriginalCount, _lastSplitNewCount;

	void Initialize()
	{
		_initialized = true;
		_graph = Scene.GetSystem<AceContraptionGraph>();
		if ( _graph == null )
		{
			AceLog.Error( "AceContraptionSelfTest: no AceContraptionGraph system in scene (FAIL)" );
			_phase = 99;
			return;
		}

		_graph.ContraptionCreated += OnContraptionCreated;
		_graph.ContraptionRemoved += OnContraptionRemoved;
		_graph.ContraptionMerged += OnContraptionMerged;
		_graph.ContraptionSplit += OnContraptionSplit;
		_graph.PartAdded += OnPartAdded;
		_graph.PartRemoved += OnPartRemoved;

		_graph.RefreshNow();
		_phase = 0;
		AceLog.Info( $"AceContraptionSelfTest: begin (scene contraptions={_graph.ContraptionCount}, parts={_graph.Parts.Count}; unrelated scene rigs are ignored by the checks)" );
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying || _phase >= 99 ) return;
		if ( !_initialized )
		{
			Initialize();
			return;
		}
		if ( _since < 0.2f ) return;
		_since = 0f;

		switch ( _phase )
		{
			case 0: SetupScenario1(); break;
			case 1: ValidateScenario1Initial(); break;
			case 2: ValidateScenario1Cycle(); break;
			case 3: ValidateScenario1LinkDisabled(); break;
			case 4: ValidateScenario1AfterJointRemoved(); break;
			case 5: SetupScenario2(); break;
			case 6: ValidateScenario2Chain(); break;
			case 7: ValidateScenario2Split(); break;
			case 8: SetupScenario3(); break;
			case 9: ValidateScenario3TwoContraptions(); break;
			case 10: ValidateScenario3Merge(); break;
			case 11: SetupScenario4(); break;
			case 12: ValidateScenario4FilterOnly(); break;
			case 13: ValidateScenario4Welded(); break;
			case 14: FinishAfterCleanup(); break;
		}
	}

	// --- Scenarios ---

	void SetupScenario1()
	{
		ResetCounters();
		_p0 = AddPart( "A", 0f );
		_p1 = AddPart( "B", 100f );
		_p2 = AddPart( "C", 200f );
		_p3 = AddPart( "D", 300f );
		if ( _p0 == null || _p1 == null || _p2 == null || _p3 == null ) { Abort( "could not create scenario 1 parts" ); return; }

		_w0 = AddWeld( _p0, _p1, "weld-a-b" );
		_w1 = AddWeld( _p0, _p3, "weld-a-d" );
		_w2 = AddFilter( _p2, _p1, "filter-c-b" );
		_p2.SetParent( _p0, true );
		_p2.AddComponent<AceContraptionTestPart>();
		AceTags.Mark( _p0 );

		_graph.RefreshNow();
		AceLog.Info( "AceContraptionSelfTest: scenario 1 constructed (weld A-B, weld A-D, parent C->A, filter C-B)" );
		_phase = 1;
	}

	void ValidateScenario1Initial()
	{
		_graph.RefreshNow();

		var con = _graph.GetContraption( _p0 );
		Check( con != null, "scenario 1: no contraption for A" );
		if ( con == null ) { _phase = 99; return; }

		Check( _graph.GetContraption( _p1 ) == con && _graph.GetContraption( _p2 ) == con && _graph.GetContraption( _p3 ) == con, "scenario 1: A/B/C/D should share one contraption" );
		Check( con.Count == 4, $"scenario 1: count {con.Count}, expected 4" );
		Check( _createdCount == 1, $"scenario 1: test contraption created count {_createdCount}, expected 1" );
		Check( _addedCount == 4, $"scenario 1: test part-added count {_addedCount}, expected 4" );
		Check( _removedPartCount == 0 && _mergedCount == 0 && _splitCount == 0 && _removedCount == 0, "scenario 1: unexpected removal/merge/split callbacks" );

		Check( _graph.GetPhysicalParent( _p2 ) == _p0, "scenario 1: physical parent of C should be A" );
		Check( _graph.GetPhysicalParent( _p1 ) == _p1, "scenario 1: physical parent of lone B should be B" );
		Check( _graph.GetOwningPart( _w0 ) == _p0, "scenario 1: a weld helper should belong to its anchor's part" );
		Check( _graph.GetOwningPart( _w2 ) == _p2, "scenario 1: the filter helper should belong to its anchor's part" );
		Check( _graph.IsPart( _p0 ), "scenario 1: A should be a part" );
		Check( !_graph.IsPart( _w0 ), "scenario 1: a weld helper should not be a part" );

		Check( con.GetACEBaseplate() == _p0, $"scenario 1: baseplate was {(con.GetACEBaseplate() == null ? "null" : con.GetACEBaseplate().Name)}, expected A" );

		var entities = con.AceEntities;
		Check( entities.Count == 1, $"scenario 1: AceEntities count {entities.Count}, expected 1" );
		if ( entities.Count == 1 )
		{
			Check( entities[0].GameObject == _p2, "scenario 1: AceEntities should contain C's marker" );
			Check( entities[0].AceType == AceContraptionTestPart.TypeId, $"scenario 1: marker AceType was '{entities[0].AceType}'" );
		}
		var filter = con.BulletFilter;
		Check( filter.Count == 1 && filter[0] == _p2, $"scenario 1: BulletFilter count {filter.Count}, expected only C" );
		Check( AceTags.IsMarked( _p0 ), "scenario 1: AceTags.Mark/IsMarked should work" );

		var mass = con.Mass;
		Check( MathF.Abs( mass - 20f ) < 0.01f, $"scenario 1: mass {mass}, expected 20 (four 5 kg bodies)" );

		// One explicit manual link adds a cycle D-B; the contraption must stay one contraption.
		_link = _p3.AddComponent<AceContraptionLink>();
		if ( _link != null ) _link.Target = _p1;
		_graph.RefreshNow();
		Check( _createdCount == 1, $"scenario 1 cycle: created callbacks {_createdCount}, expected 1" );
		Check( _addedCount == 4, $"scenario 1 cycle: part-added callbacks {_addedCount}, expected 4" );
		Check( _graph.GetContraption( _p0 ) == con && con.Count == 4, "scenario 1 cycle: manual link should not create a new contraption" );

		_phase = 2;
	}

	void ValidateScenario1Cycle()
	{
		_graph.RefreshNow();
		var con = _graph.GetContraption( _p0 );
		Check( con != null && con.Count == 4, "scenario 1 cycle: count changed while idle" );
		Check( _createdCount == 1 && _addedCount == 4 && _splitCount == 0, "scenario 1 cycle: unexpected topology callbacks" );

		if ( _link != null ) _link.Enabled = false;
		_graph.RefreshNow();
		_phase = 3;
	}

	void ValidateScenario1LinkDisabled()
	{
		_graph.RefreshNow();
		var con = _graph.GetContraption( _p0 );
		Check( con != null && con.Count == 4, "scenario 1 link disable: count should stay 4" );
		Check( _createdCount == 1 && _addedCount == 4 && _splitCount == 0 && _removedPartCount == 0, "scenario 1 link disable: removing one side of a cycle must not split or emit callbacks" );

		DisableJoint( _w1 );
		_graph.RefreshNow();
		_phase = 4;
	}

	void ValidateScenario1AfterJointRemoved()
	{
		_graph.RefreshNow();

		Check( _graph.GetContraption( _p3 ) == null, "scenario 1 isolate: D should have no contraption after its only joint was disabled" );
		var con = _graph.GetContraption( _p0 );
		Check( con != null, "scenario 1 isolate: A should still have a contraption" );
		if ( con == null ) { _phase = 99; return; }

		Check( con.Count == 3, $"scenario 1 isolate: count {con.Count}, expected 3" );
		Check( _graph.GetContraption( _p0 ) == con && _graph.GetContraption( _p1 ) == con && _graph.GetContraption( _p2 ) == con, "scenario 1 isolate: A/B/C should stay together" );
		Check( _removedPartCount == 1, $"scenario 1 isolate: test part-removed callbacks {_removedPartCount}, expected 1" );
		Check( _splitCount == 0, $"scenario 1 isolate: split callbacks {_splitCount}, expected 0" );
		Check( _removedCount == 0, $"scenario 1 isolate: contraption-removed callbacks {_removedCount}, expected 0" );
		Check( _createdCount == 1, $"scenario 1 isolate: created callbacks {_createdCount}, expected 1" );

		CleanupCreated();
		_graph.RefreshNow();
		_phase = 5;
	}

	void SetupScenario2()
	{
		_graph.RefreshNow();
		ResetCounters();

		_p0 = AddPart( "P1", 0f );
		_p1 = AddPart( "P2", 100f );
		_p2 = AddPart( "P3", 200f );
		_p3 = AddPart( "P4", 300f );
		_p4 = AddPart( "P5", 400f );
		if ( _p0 == null || _p1 == null || _p2 == null || _p3 == null || _p4 == null ) { Abort( "could not create scenario 2 parts" ); return; }

		_w0 = AddWeld( _p0, _p1, "weld-p1-p2" );
		_w1 = AddWeld( _p1, _p2, "weld-p2-p3" );
		_w2 = AddWeld( _p2, _p3, "weld-p3-p4" );
		_w3 = AddWeld( _p3, _p4, "weld-p4-p5" );

		_graph.RefreshNow();
		AceLog.Info( "AceContraptionSelfTest: scenario 2 constructed (five-part weld chain)" );
		_phase = 6;
	}

	void ValidateScenario2Chain()
	{
		_graph.RefreshNow();
		var con = _graph.GetContraption( _p0 );
		Check( con != null, "scenario 2: no contraption for the chain" );
		if ( con == null ) { _phase = 99; return; }

		Check( con.Count == 5 && _graph.GetContraption( _p4 ) == con, "scenario 2: P1..P5 should be one five-part contraption" );
		Check( _graph.GetContraption( _p0 ) == con && _graph.GetContraption( _p1 ) == con && _graph.GetContraption( _p2 ) == con && _graph.GetContraption( _p3 ) == con, "scenario 2: every chain part should be a member" );
		Check( _removedPartCount == 0 && _splitCount == 0, "scenario 2: unexpected removal/split while building the chain" );

		// A batch refresh applies the four new connections in sorted edge-key order, so (depending on
		// ids) it can create more than one contraption and merge them. Only the final shape is asserted
		// here; split deltas below are measured from a reset counter baseline.
		ResetCounters();

		DisableJoint( _w2 );
		_graph.RefreshNow();
		_phase = 7;
	}

	void ValidateScenario2Split()
	{
		_graph.RefreshNow();

		var left = _graph.GetContraption( _p0 );
		var right = _graph.GetContraption( _p3 );
		Check( left != null && right != null, "scenario 2 split: both pieces should have a contraption" );
		if ( left == null || right == null ) { _phase = 99; return; }

		Check( left != right, "scenario 2 split: the two pieces should be different contraptions" );
		Check( left.Count == 3, $"scenario 2 split: original piece count {left.Count}, expected 3" );
		Check( right.Count == 2, $"scenario 2 split: new piece count {right.Count}, expected 2" );
		Check( _graph.GetContraption( _p0 ) == left && _graph.GetContraption( _p1 ) == left && _graph.GetContraption( _p2 ) == left, "scenario 2 split: P1/P2/P3 should stay together" );
		Check( _graph.GetContraption( _p3 ) == right && _graph.GetContraption( _p4 ) == right, "scenario 2 split: P4/P5 should stay together" );
		Check( _splitCount == 1, $"scenario 2 split: split callbacks {_splitCount}, expected 1" );
		Check( _createdCount == 1, $"scenario 2 split: created callbacks {_createdCount}, expected 1 (new contraption)" );
		Check( _addedCount == 2, $"scenario 2 split: part-added callbacks {_addedCount}, expected 2" );
		Check( _removedPartCount == 2, $"scenario 2 split: part-removed callbacks {_removedPartCount}, expected 2" );
		Check( _lastSplitOriginalCount == 3, $"scenario 2 split: split callback original count {_lastSplitOriginalCount}, expected 3" );
		Check( _lastSplitNewCount == 2, $"scenario 2 split: split callback new count {_lastSplitNewCount}, expected 2" );
		Check( _mergedCount == 0, "scenario 2 split: unexpected merge callback" );

		CleanupCreated();
		_graph.RefreshNow();
		_phase = 8;
	}

	void SetupScenario3()
	{
		_graph.RefreshNow();
		ResetCounters();

		_p0 = AddPart( "M1", 0f );
		_p1 = AddPart( "M2", 100f );
		_p2 = AddPart( "M3", 200f );
		_p3 = AddPart( "M4", 300f );
		_p4 = AddPart( "M5", 400f );
		if ( _p0 == null || _p1 == null || _p2 == null || _p3 == null || _p4 == null ) { Abort( "could not create scenario 3 parts" ); return; }

		_w0 = AddWeld( _p0, _p1, "weld-m1-m2" );
		_w1 = AddWeld( _p2, _p3, "weld-m3-m4" );
		_w2 = AddWeld( _p3, _p4, "weld-m4-m5" );

		_graph.RefreshNow();
		AceLog.Info( "AceContraptionSelfTest: scenario 3 constructed (two-part and three-part chains)" );
		_phase = 9;
	}

	void ValidateScenario3TwoContraptions()
	{
		_graph.RefreshNow();
		var small = _graph.GetContraption( _p0 );
		var large = _graph.GetContraption( _p2 );

		Check( small != null && large != null, "scenario 3: both chains should have a contraption" );
		if ( small == null || large == null ) { _phase = 99; return; }

		Check( small != large, "scenario 3: the chains should initially be different contraptions" );
		Check( small.Count == 2 && _graph.GetContraption( _p1 ) == small, "scenario 3: first chain should have two parts" );
		Check( large.Count == 3 && _graph.GetContraption( _p3 ) == large && _graph.GetContraption( _p4 ) == large, "scenario 3: second chain should have three parts" );
		Check( _createdCount == 2, $"scenario 3: created callbacks {_createdCount}, expected 2" );
		Check( _addedCount == 5, $"scenario 3: part-added callbacks {_addedCount}, expected 5" );

		_w3 = AddWeld( _p1, _p2, "weld-m2-m3" );
		_graph.RefreshNow();
		_phase = 10;
	}

	void ValidateScenario3Merge()
	{
		_graph.RefreshNow();

		var con = _graph.GetContraption( _p0 );
		Check( con != null, "scenario 3 merge: no merged contraption" );
		if ( con == null ) { _phase = 99; return; }

		Check( con.Count == 5, $"scenario 3 merge: count {con.Count}, expected 5" );
		Check( _graph.GetContraption( _p1 ) == con && _graph.GetContraption( _p2 ) == con && _graph.GetContraption( _p3 ) == con && _graph.GetContraption( _p4 ) == con, "scenario 3 merge: every part should be in the survivor" );
		Check( _mergedCount == 1, $"scenario 3 merge: merged callbacks {_mergedCount}, expected 1" );
		Check( _splitCount == 0, "scenario 3 merge: unexpected split callback" );
		Check( _createdCount == 2, $"scenario 3 merge: created callbacks {_createdCount}, expected 2 (no new contraption on merge)" );
		Check( _addedCount == 7, $"scenario 3 merge: part-added callbacks {_addedCount}, expected 7 (2 moved parts)" );
		Check( _removedPartCount == 0, $"scenario 3 merge: part-removed callbacks {_removedPartCount}, expected 0" );
		Check( _lastMergedAbsorbedCount == 2, $"scenario 3 merge: absorbed count {_lastMergedAbsorbedCount}, expected 2" );
		Check( _lastMergedSurvivorCount == 5, $"scenario 3 merge: survivor count in callback was {_lastMergedSurvivorCount}, expected 5 (all moved parts already added)" );

		CleanupCreated();
		_graph.RefreshNow();
		_phase = 11;
	}

	void SetupScenario4()
	{
		_graph.RefreshNow();
		ResetCounters();

		_p0 = AddPart( "F1", 0f );
		_p1 = AddPart( "F2", 100f );
		if ( _p0 == null || _p1 == null ) { Abort( "could not create scenario 4 parts" ); return; }

		_w0 = AddFilter( _p0, _p1, "filter-f1-f2" );
		_graph.RefreshNow();
		AceLog.Info( "AceContraptionSelfTest: scenario 4 constructed (PhysicsFilter only)" );
		_phase = 12;
	}

	void ValidateScenario4FilterOnly()
	{
		_graph.RefreshNow();
		Check( _graph.GetContraption( _p0 ) == null && _graph.GetContraption( _p1 ) == null, "scenario 4 filter: PhysicsFilter must not create a connectivity link" );
		Check( _createdCount == 0 && _addedCount == 0, "scenario 4 filter: PhysicsFilter must not create a contraption or add parts" );

		_w1 = AddWeld( _p0, _p1, "weld-f1-f2" );
		_graph.RefreshNow();
		_phase = 13;
	}

	void ValidateScenario4Welded()
	{
		_graph.RefreshNow();
		var con = _graph.GetContraption( _p0 );
		Check( con != null, "scenario 4 weld: no contraption after adding a FixedJoint" );
		if ( con != null )
		{
			Check( con.Count == 2 && _graph.GetContraption( _p1 ) == con, "scenario 4 weld: both parts should now share a contraption" );
			Check( _createdCount == 1, $"scenario 4 weld: created callbacks {_createdCount}, expected 1" );
			Check( _addedCount == 2, $"scenario 4 weld: part-added callbacks {_addedCount}, expected 2" );
		}

		CleanupCreated();
		_graph.RefreshNow();
		_phase = 14;
	}

	void FinishAfterCleanup()
	{
		_graph.RefreshNow();

		if ( _graph != null )
		{
			_graph.ContraptionCreated -= OnContraptionCreated;
			_graph.ContraptionRemoved -= OnContraptionRemoved;
			_graph.ContraptionMerged -= OnContraptionMerged;
			_graph.ContraptionSplit -= OnContraptionSplit;
			_graph.PartAdded -= OnPartAdded;
			_graph.PartRemoved -= OnPartRemoved;
		}

		_phase = 99;
		if ( _failures == 0 )
			AceLog.Info( "AceContraptionSelfTest: PASS (weld, parent, cycle, isolate, split, merge, filter, physical-parent, ACE entities)" );
		else
			AceLog.Error( $"AceContraptionSelfTest: FAILED with {_failures} failed check(s)" );
	}

	// --- Object construction ---

	GameObject AddPart( string name, float x )
	{
		var go = Scene.CreateObject( true );
		if ( go == null ) return null;

		go.Name = name;
		go.WorldPosition = new Vector3( x, 0f, 1000f );
		go.AddComponent<BoxCollider>();
		var body = go.AddComponent<Rigidbody>();
		if ( body != null )
		{
			body.MotionEnabled = false;
			body.Gravity = false;
			body.MassOverride = 5f;
		}
		else
		{
			Fail( name + ": no Rigidbody was added" );
		}

		_created.Add( go );
		_trackedPartIds.Add( go.Id );
		return go;
	}

	GameObject AddWeld( GameObject source, GameObject target, string name )
	{
		var helper = Scene.CreateObject( true );
		if ( helper == null ) return null;

		helper.Name = name;
		helper.SetParent( source, true );
		var joint = helper.AddComponent<FixedJoint>();
		if ( joint == null ) { Fail( name + ": no FixedJoint was added" ); return helper; }

		joint.Body = target;
		joint.EnableCollision = true;
		joint.LinearFrequency = 0f;
		joint.AngularFrequency = 0f;
		_created.Add( helper );
		return helper;
	}

	GameObject AddFilter( GameObject source, GameObject target, string name )
	{
		var helper = Scene.CreateObject( true );
		if ( helper == null ) return null;

		helper.Name = name;
		helper.SetParent( source, true );
		var filter = helper.AddComponent<PhysicsFilter>();
		if ( filter != null ) filter.Body = target;
		else Fail( name + ": no PhysicsFilter was added" );
		_created.Add( helper );
		return helper;
	}

	// --- Helpers ---

	void DisableJoint( GameObject helper )
	{
		if ( helper == null || !helper.IsValid() ) return;
		var joint = helper.GetComponent<Joint>();
		if ( joint != null ) joint.Enabled = false;
	}

	void CleanupCreated()
	{
		foreach ( var go in _created )
		{
			if ( go != null && go.IsValid() ) go.Destroy();
		}
		_created.Clear();
		_trackedPartIds.Clear();
		_p0 = null; _p1 = null; _p2 = null; _p3 = null; _p4 = null;
		_w0 = null; _w1 = null; _w2 = null; _w3 = null;
		_link = null;
	}

	// Clears per-scenario callback counters and contraption bookkeeping. Tracked part ids are kept so
	// events for parts that were created before this reset (e.g. before a split) are still counted.
	void ResetCounters()
	{
		_createdCount = 0; _removedCount = 0; _mergedCount = 0; _splitCount = 0;
		_addedCount = 0; _removedPartCount = 0;
		_lastMergedAbsorbedCount = 0; _lastMergedSurvivorCount = 0;
		_lastSplitOriginalCount = 0; _lastSplitNewCount = 0;
		_testContraptionIds.Clear();
		_countedCreatedIds.Clear();
		_createdIds.Clear();
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		Fail( failure );
	}

	void Fail( string message )
	{
		_failures++;
		AceLog.Warning( "AceContraptionSelfTest: FAIL " + message );
	}

	void Abort( string message )
	{
		Fail( message );
		CleanupCreated();
		_phase = 99;
		AceLog.Error( "AceContraptionSelfTest: ABORTED" );
	}

	// --- Filtered callbacks: only this probe's parts/contraptions are counted ---

	void OnContraptionCreated( AceContraption con )
	{
		_createdIds.Add( con.Id );
	}

	void OnContraptionRemoved( AceContraption con )
	{
		if ( !_testContraptionIds.Contains( con.Id ) ) return;
		_removedCount++;
	}

	void OnContraptionMerged( AceContraption absorbed, AceContraption survivor )
	{
		if ( !_testContraptionIds.Contains( absorbed.Id ) && !_testContraptionIds.Contains( survivor.Id ) ) return;
		_mergedCount++;
		_lastMergedAbsorbedCount = absorbed.Count;
		_lastMergedSurvivorCount = survivor.Count;
	}

	void OnContraptionSplit( AceContraption original, AceContraption newContraption )
	{
		if ( !_testContraptionIds.Contains( original.Id ) && !_testContraptionIds.Contains( newContraption.Id ) ) return;
		_splitCount++;
		_lastSplitOriginalCount = original.Count;
		_lastSplitNewCount = newContraption.Count;
	}

	void OnPartAdded( AceContraption con, GameObject part )
	{
		if ( part == null || !_trackedPartIds.Contains( part.Id ) ) return;

		_addedCount++;
		_testContraptionIds.Add( con.Id );

		if ( !_countedCreatedIds.Contains( con.Id ) )
		{
			_countedCreatedIds.Add( con.Id );
			_createdCount++;
			if ( !_createdIds.Contains( con.Id ) )
				Fail( $"part '{part.Name}' joined contraption {con.Id} without a ContraptionCreated callback" );
		}
	}

	void OnPartRemoved( AceContraption con, GameObject part )
	{
		if ( part == null || !_trackedPartIds.Contains( part.Id ) ) return;
		_removedPartCount++;
	}
}
