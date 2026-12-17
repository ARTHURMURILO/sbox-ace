using System.Collections.Generic;

/// <summary>
/// Persistence fixture for the AD3 round-trip (test-only, never ships).
/// Covers simple values, lists, tags, and every reference shape ACE may want later:
/// GameObject, Component, Rigidbody, lists of references, plus a raw string GUID.
/// </summary>
public sealed class ItPersistData : Component
{
	[Property] public string Label { get; set; } = "unset";
	[Property] public int Number { get; set; }
	[Property] public float Ratio { get; set; }
	[Property] public bool Flag { get; set; }
	[Property] public Vector3 Offset { get; set; }
	[Property] public Rotation Turn { get; set; } = Rotation.Identity;
	[Property] public List<string> Names { get; set; } = new List<string>();
	[Property] public List<int> Values { get; set; } = new List<int>();
	[Property] public GameObject Target { get; set; }
	[Property] public Component TargetComponent { get; set; }
	[Property] public Rigidbody TargetBody { get; set; }
	[Property] public List<GameObject> Others { get; set; } = new List<GameObject>();
	[Property] public List<Component> OtherComponents { get; set; } = new List<Component>();
	[Property] public string TargetIdText { get; set; } = "";
	[Property] public GameObject External { get; set; }
	[Property] public Component ExternalComponent { get; set; }

	/// <summary>No [Property]: checks whether a plain public auto-property is serialized anyway.</summary>
	public string UnmarkedAutoProperty { get; set; } = "unmarked-auto";
}
