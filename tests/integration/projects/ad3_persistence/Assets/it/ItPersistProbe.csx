using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

/// <summary>
/// Live AD3 persistence round-trip probe (test-only, host only).
/// Builds a two-prop rig with a parented child, a weld made the way the official Weld tool makes it,
/// custom components with values/references, and ACE's test entity. Then runs
/// DupeCapture.SerializeAsync -> DupeValidator.SanitizeAsync -> DupePaste.RunWith and verifies the copy.
/// Logs "[ItPersist]" lines and ends with PASS or FAILED. Add this component to a scene object and play.
/// </summary>
public sealed class ItPersistProbe : Component
{
	GameObject _rootA;
	GameObject _rootB;
	GameObject _child;
	GameObject _external;
	GameObject _h1;
	GameObject _h2;
	ItPersistData _data;
	ItPersistTarget _bTarget;
	ItPersistTarget _childTarget;
	ItPersistTarget _externalTarget;
	Component _fields;
	ItPersistFields _fieldsTyped;
	AceSelfTestEntity _ace;
	TimeSince _since = 0f;
	int _phase;
	int _failures;

	protected override void OnStart()
	{
		if ( !Game.IsPlaying ) return;
		if ( !Networking.IsHost )
		{
			Log.Info( "[ItPersist] not the host; this probe runs on the host only." );
			_phase = 99;
			return;
		}

		BuildRig();
		_phase = 1;
		Log.Info( "[ItPersist] rig built; capture starts in 1s" );
	}

	protected override void OnUpdate()
	{
		if ( _phase != 1 ) return;
		if ( _since < 1f ) return;
		_since = 0f;
		_phase = 2;
		RunAsync();
	}

	void BuildRig()
	{
		_rootA = new GameObject( true, "ItPersistA" );
		_rootA.WorldPosition = new Vector3( 0, 0, 160 );
		_rootA.Tags.Add( "ace" );
		_rootA.Tags.Add( "nostack" );
		var rA = _rootA.AddComponent<ModelRenderer>();
		rA.Model = Model.Cube;
		_rootA.AddComponent<BoxCollider>();
		_rootA.AddComponent<Rigidbody>();
		_data = _rootA.AddComponent<ItPersistData>();
		_ace = _rootA.AddComponent<AceSelfTestEntity>();

		_rootB = new GameObject( true, "ItPersistB" );
		_rootB.WorldPosition = new Vector3( 100, 0, 160 );
		var rB = _rootB.AddComponent<ModelRenderer>();
		rB.Model = Model.Cube;
		_rootB.AddComponent<BoxCollider>();
		var bodyB = _rootB.AddComponent<Rigidbody>();
		_bTarget = _rootB.AddComponent<ItPersistTarget>();
		_bTarget.Tag = "target-b";

		_child = new GameObject( true, "ItPersistChild" );
		_child.Parent = _rootA;
		_child.LocalPosition = new Vector3( 0, 40, 0 );
		var rC = _child.AddComponent<ModelRenderer>();
		rC.Model = Model.Cube;
		_childTarget = _child.AddComponent<ItPersistTarget>();
		_childTarget.Tag = "target-child";

		// Weld helpers, made the way the official Weld tool makes them (see addons/sandbox WeldTool.cs).
		_h1 = new GameObject( false, "weld" );
		_h1.Parent = _rootA;
		_h1.LocalPosition = Vector3.Zero;
		_h1.LocalRotation = Rotation.Identity;
		_h2 = new GameObject( false, "weld" );
		_h2.Parent = _rootB;
		_h2.LocalPosition = Vector3.Zero;
		_h2.LocalRotation = Rotation.Identity;
		var cleanup = _h1.AddComponent<ConstraintCleanup>();
		cleanup.Attachment = _h2;
		var joint = _h1.AddComponent<FixedJoint>();
		joint.Attachment = Joint.AttachmentMode.Auto;
		joint.Body = _h2;
		joint.EnableCollision = true;

		// A reference to something that is NOT part of the captured objects: the validator should clear it.
		_external = new GameObject( true, "ItPersistExternal" );
		_external.WorldPosition = new Vector3( 0, 0, 300 );
		_externalTarget = _external.AddComponent<ItPersistTarget>();
		_externalTarget.Tag = "external";

		_data.Label = "persist-42";
		_data.Number = 1234;
		_data.Ratio = 2.5f;
		_data.Flag = true;
		_data.Offset = new Vector3( 4, 5, 6 );
		_data.Turn = Rotation.FromYaw( 30f );
		_data.Names = new List<string> { "alpha", "beta", "gamma" };
		_data.Values = new List<int> { 3, 1, 4 };
		_data.Target = _rootB;
		_data.TargetComponent = _bTarget;
		_data.TargetBody = bodyB;
		_data.Others = new List<GameObject> { _rootB, _child };
		_data.OtherComponents = new List<Component> { _bTarget, _childTarget };
		_data.TargetIdText = _rootB.Id.ToString();
		_data.External = _external;
		_data.ExternalComponent = _externalTarget;
		_data.UnmarkedAutoProperty = "unmarked-override";
		_ace.Label = "ace-label-42";

		// Risky variants are added by name so a rejection in that one file can't break the rest of the probe.
		var fieldsType = TypeLibrary.GetType( "ItPersistFields" );
		if ( fieldsType != null )
		{
			_fields = _rootA.Components.Create( fieldsType, true );
			_fieldsTyped = _fields as ItPersistFields;
			if ( _fieldsTyped != null )
			{
				// Direct setter calls: TypeLibrary.SetProperty only reaches properties, so the
				// [Property] field test needs a real assignment to mean anything.
				_fieldsTyped.MarkedField = "marked-value";
				_fieldsTyped.PublicField = "public-field-value";
				_fieldsTyped.PublicAutoProperty = "public-auto-value";
				_fieldsTyped.SyncedNumber = 123;
				Log.Info( "[ItPersist] fields before capture: MarkedField='" + _fieldsTyped.MarkedField + "' PublicField='" + _fieldsTyped.PublicField + "' PublicAutoProperty='" + _fieldsTyped.PublicAutoProperty + "' SyncedNumber=" + _fieldsTyped.SyncedNumber );
			}
		}
		else
		{
			Log.Warning( "[ItPersist] ItPersistFields type is missing (did that file fail to compile?)" );
		}
	}

	async Task RunAsync()
	{
		var frame = new Transform( _rootA.WorldPosition );
		var objects = new List<GameObject> { _rootA, _rootB };
		var progress = new DupeProgress();
		Log.Info( $"[ItPersist] capture begin: roots={objects.Count} idA={_rootA.Id} idB={_rootB.Id} fields={_fields != null}" );

		DuplicationData captured = await DupeCapture.SerializeAsync( objects, frame, this.Task, progress );
		string captureJson = Json.Serialize( captured );
		bool hasData = captureJson.Contains( "\"ItPersistData\"" );
		bool hasAce = captureJson.Contains( "\"AceSelfTestEntity\"" );
		Log.Info( $"[ItPersist] captured objects={captured.Objects.Count} bytes={captureJson.Length} hasData={hasData} hasAce={hasAce}" );
		int at = captureJson.IndexOf( "\"ItPersistData\"" );
		if ( at >= 0 )
		{
			int start = Math.Max( 0, at - 60 );
			Log.Info( "[ItPersist] capture ItPersistData snippet: " + captureJson.Substring( start, Math.Min( 1000, captureJson.Length - start ) ) );
		}
		int aceAt = captureJson.IndexOf( "\"AceSelfTestEntity\"" );
		if ( aceAt >= 0 )
		{
			int start = Math.Max( 0, aceAt - 20 );
			Log.Info( "[ItPersist] capture AceSelfTestEntity snippet: " + captureJson.Substring( start, Math.Min( 300, captureJson.Length - start ) ) );
		}
		int fieldsAt = captureJson.IndexOf( "\"ItPersistFields\"" );
		if ( fieldsAt >= 0 )
		{
			int start = Math.Max( 0, fieldsAt - 20 );
			Log.Info( "[ItPersist] capture ItPersistFields snippet: " + captureJson.Substring( start, Math.Min( 500, captureJson.Length - start ) ) );
		}
		else
		{
			Log.Warning( "[ItPersist] capture has no ItPersistFields component" );
		}

		AdvDupeReport report = await DupeValidator.SanitizeAsync( captured, this.Task, progress );
		Log.Info( $"[ItPersist] sanitize ok={report.Ok} roots={report.Roots} objects={report.Objects} constraints={report.Constraints} dropped={report.Dropped.Count} clearedRefs={report.ClearedReferences} clearedEvents={report.ClearedEvents} summary={report.Summary()}" );
		if ( !report.Ok )
		{
			Fail( "sanitize refused the dupe: " + report.Summary() );
			Finish();
			return;
		}

		var destination = new Transform( _rootA.WorldPosition + new Vector3( 300, 0, 0 ) );
		var options = new DupePasteOptions();
		options.FreezeMode = 2;
		options.Constraints = true;
		options.Parents = true;
		options.SortConstraints = true;
		options.Protect = false;
		var problems = new List<string>();
		var entities = new List<GameObject>();

		List<GameObject> pasted = await DupePaste.RunWith( captured, destination, null, options, this.Task, () => true, problems, progress, entities );
		Log.Info( $"[ItPersist] paste roots={pasted.Count} problems={problems.Count}" );
		foreach ( var problem in problems ) Log.Warning( "[ItPersist] paste problem: " + problem );

		Verify( pasted );
		Finish();
	}

	void Verify( List<GameObject> pasted )
	{
		var aCopy = pasted.FirstOrDefault( x => x.IsValid() && x.Name == "ItPersistA" );
		var bCopy = pasted.FirstOrDefault( x => x.IsValid() && x.Name == "ItPersistB" );
		Check( aCopy != null, "pasted root ItPersistA is missing" );
		Check( bCopy != null, "pasted root ItPersistB is missing" );
		if ( aCopy == null || bCopy == null ) return;

		Check( aCopy.Id != _rootA.Id && bCopy.Id != _rootB.Id, "pasted roots reused the original object ids" );
		Check( aCopy != _rootA && bCopy != _rootB, "paste returned the original objects" );
		Check( aCopy.Network.Active, "pasted root is not networked (Network.Active false)" );
		Check( aCopy.Tags.Has( "ace" ) && aCopy.Tags.Has( "nostack" ), "tags on pasted root: '" + aCopy.Tags + "' (expected ace and nostack)" );

		var childCopy = aCopy.Children.FirstOrDefault( x => x.IsValid() && x.Name == "ItPersistChild" );
		Check( childCopy != null, "parented child ItPersistChild did not survive" );
		if ( childCopy != null )
		{
			var childTargetCopy = childCopy.GetComponent<ItPersistTarget>();
			Check( childTargetCopy != null && childTargetCopy.Tag == "target-child", "child ItPersistTarget missing or Tag wrong" );
		}

		var data = aCopy.GetComponent<ItPersistData>();
		Check( data != null, "ItPersistData component missing on pasted root" );
		if ( data != null )
		{
			Check( data.Label == "persist-42", "Label: '" + data.Label + "'" );
			Check( data.Number == 1234, "Number: " + data.Number );
			Check( Math.Abs( data.Ratio - 2.5f ) < 0.0001f, "Ratio: " + data.Ratio );
			Check( data.Flag, "Flag was not true" );
			Check( data.Offset == new Vector3( 4, 5, 6 ), "Offset: " + data.Offset );
			Check( Math.Abs( data.Turn.Yaw() - 30f ) < 0.01f, "Rotation Turn lost: " + data.Turn );
			Check( data.Names != null && data.Names.Count == 3 && data.Names[1] == "beta", "Names list" );
			Check( data.Values != null && data.Values.Count == 3 && data.Values[2] == 4, "Values list" );
			Check( data.Target == bCopy, "Target GameObject ref: " + (data.Target != null ? data.Target.Name : "null") );
			Check( data.TargetComponent == bCopy.GetComponent<ItPersistTarget>(), "TargetComponent ref was not remapped" );
			Check( data.TargetBody == bCopy.GetComponent<Rigidbody>(), "TargetBody (Rigidbody) ref was not remapped" );
			Check( data.Others != null && data.Others.Any( x => x == bCopy ) && data.Others.Any( x => x == childCopy ), "Others list refs were not remapped" );
			Check( data.OtherComponents != null && data.OtherComponents.Any( x => x == bCopy.GetComponent<ItPersistTarget>() ) && data.OtherComponents.Any( x => x == childCopy.GetComponent<ItPersistTarget>() ), "OtherComponents list refs were not remapped" );
			Check( data.TargetIdText == bCopy.Id.ToString(), $"string GUID text: got '{data.TargetIdText}', expected remapped '{bCopy.Id}' (original '{_rootB.Id}')" );
			Check( data.External == null, "external GameObject ref was NOT cleared (got " + (data.External != null ? data.External.Name : "null") + ")" );
			Check( data.ExternalComponent == null, "external Component ref was NOT cleared" );
			// Expected negative: only [Property] members are serialized by script components (verified live).
			if ( data.UnmarkedAutoProperty == "unmarked-override" )
				Log.Info( "[ItPersist] note: unmarked auto-property was serialized (not needed, but harmless)" );
			else
				Log.Info( "[ItPersist] expected: unmarked auto-property not serialized (got '" + data.UnmarkedAutoProperty + "')" );
		}

		var ace = aCopy.GetComponent<AceSelfTestEntity>();
		Check( ace != null, "AceSelfTestEntity missing on pasted root" );
		if ( ace != null )
		{
			Check( ace.Label == "ace-label-42", "AceSelfTestEntity.Label: '" + ace.Label + "'" );
			Check( ace.AceType == "AceSelfTestEntity", "AceSelfTestEntity.AceType: " + ace.AceType );
			var world = Scene.GetSystem<AceWorld>();
			Check( world != null && world.Has( aCopy, "AceSelfTestEntity" ), "pasted AceSelfTestEntity is not registered in AceWorld" );
		}

		if ( _fieldsTyped != null )
		{
			Component fieldsCopy = null;
			foreach ( var component in aCopy.GetComponents<Component>( true ) )
			{
				// GetType() is unavailable in script modules; Component.ToString() gives the type name.
				if ( component != null && component.ToString() == "ItPersistFields" ) fieldsCopy = component;
			}
			Check( fieldsCopy != null, "ItPersistFields component missing after paste" );
			if ( fieldsCopy != null )
			{
				var fields = fieldsCopy as ItPersistFields;
				Check( fields != null, "ItPersistFields could not be cast to its script type" );
				if ( fields != null )
				{
					Check( fields.MarkedField == "marked-value", "ItPersistFields.MarkedField ([Property] field): got '" + fields.MarkedField + "'" );
					// Expected negatives: members without [Property] are not serialized (verified live).
					Log.Info( "[ItPersist] expected-not-serialized: PublicField='" + fields.PublicField + "' PublicAutoProperty='" + fields.PublicAutoProperty + "' SyncedNumber=" + fields.SyncedNumber + " ([Sync] alone does not persist)" );
				}
			}
		}

		var joints = aCopy.GetComponentsInChildren<FixedJoint>( true ).ToList();
		Check( joints.Count == 1, "FixedJoint count under pasted root: " + joints.Count );
		if ( joints.Count > 0 )
		{
			var jointCopy = joints[0];
			Check( jointCopy.Body != null && jointCopy.Body.IsValid(), "joint.Body is missing after paste" );
			Check( jointCopy.Body != null && jointCopy.Body.IsValid() && jointCopy.Body.Root == bCopy, "joint.Body is not under pasted ItPersistB" );
			var cleanups = aCopy.GetComponentsInChildren<ConstraintCleanup>( true ).ToList();
			Check( cleanups.Count == 1, "ConstraintCleanup count under pasted root: " + cleanups.Count );
			if ( cleanups.Count > 0 )
				Check( cleanups[0].Attachment == jointCopy.Body, "ConstraintCleanup.Attachment was not remapped to the joint body helper" );
		}
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		Fail( failure );
	}

	void Fail( string message )
	{
		_failures++;
		Log.Warning( "[ItPersist] FAIL " + message );
	}

	void Finish()
	{
		if ( _failures == 0 )
			Log.Info( "[ItPersist] PASS (AD3 capture -> sanitize -> paste -> verify)" );
		else
			Log.Error( $"[ItPersist] FAILED with {_failures} failed check(s)" );
	}
}
