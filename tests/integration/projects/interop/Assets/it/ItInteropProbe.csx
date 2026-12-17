using System;
using System.Collections.Generic;
using System.Linq;

/// <summary>
/// Adopted-addon interop probe (test-only). Checks type discovery through TypeLibrary for the adopted addons'
/// script components/tool modes, enumerates ToolMode types, and exercises dynamic component creation and
/// property access by TypeDescription. Logs "[ItInterop]" lines. Does not modify adopted addon sources.
/// </summary>
public sealed class ItInteropProbe : Component
{
	TimeSince _since = 0f;
	int _phase;

	protected override void OnStart()
	{
		if ( !Game.IsPlaying ) return;
		_since = 0f;
		_phase = 1;
		Log.Info( "[ItInterop] start host=" + Networking.IsHost );
	}

	protected override void OnUpdate()
	{
		if ( _phase != 1 ) return;
		if ( _since < 1f ) return;
		_since = 0f;
		_phase = 2;
		Run();
	}

	void Run()
	{
		var names = new List<string>
		{
			"AdvDupe3Tool", "PrecisionTool", "StackerTool", "WireNode", "WirePlacementTool", "WireToolServices",
			"ToolTweaksDynamite", "ToolTweaksPhysicalProperties", "ToolTweaksWeightless", "ToolTweaksEditEntity",
			"ItInteropMarker", "AceSelfTestEntity", "NoSuchTypeForProbe"
		};

		int found = 0;
		foreach ( var name in names )
		{
			var type = TypeLibrary.GetType( name );
			if ( type != null )
			{
				found++;
				// TypeDescription members (ClassName/Title/FullName) are not readable from scripts:
				// "GetMember 'ClassName' is unavailable on TypeDescription". Null-checking the lookup
				// is the script-safe way to test whether a type name resolves.
				Log.Info( "[ItInterop] TypeLibrary resolved name=" + name );
			}
			else
			{
				Log.Info( "[ItInterop] TypeLibrary missing name=" + name );
			}
		}
		Log.Info( $"[ItInterop] type-name lookup: {found} of {names.Count} names resolved" );

		// Adopted tool modes should be in the global ToolMode registry that the toolgun reads.
		// Only enumerate/count here: TypeDescription members are unavailable to scripts.
		try
		{
			var tools = TypeLibrary.GetTypes<ToolMode>();
			int total = 0;
			foreach ( var tool in tools )
			{
				total++;
			}
			Log.Info( "[ItInterop] ToolMode registry enumerable count=" + total + " (type names are checked through TypeLibrary.GetType above)" );
		}
		catch ( Exception e )
		{
			Log.Warning( "[ItInterop] TypeLibrary.GetTypes<ToolMode>() threw: " + e.Message );
		}

		// Discovery + creation by name: what ACE can do with another addon's component without a compile-time ref.
		var markerType = TypeLibrary.GetType( "ItInteropMarker" );
		if ( markerType != null )
		{
			var go = new GameObject( true, "ItInteropMarkerObject" );
			go.WorldPosition = new Vector3( 0, 0, 260 );
			var marker = go.Components.Create( markerType, true );
			Log.Info( "[ItInterop] dynamic create marker=" + (marker != null) + " toString='" + (marker != null ? marker.ToString() : "null") + "'" );

			if ( marker != null )
			{
				TypeLibrary.SetProperty( marker, "Message", "set-by-typelibrary" );
				var readback = TypeLibrary.GetPropertyValue( marker, "Message" );
				Log.Info( "[ItInterop] marker property readback='" + (readback != null ? readback.ToString() : "null") + "'" );

				Component foundOnObject = null;
				foreach ( var component in go.GetComponents<Component>( true ) )
				{
					if ( component != null && component.ToString() == "ItInteropMarker" ) foundOnObject = component;
				}
				Log.Info( "[ItInterop] find by type-name string on object=" + (foundOnObject != null) + " sameInstance=" + (foundOnObject == marker) );
			}
		}
		else
		{
			Log.Warning( "[ItInterop] ItInteropMarker type missing; dynamic create test skipped" );
		}

		Log.Info( "[ItInterop] done" );
	}
}
