/// <summary>Reference target component for the AD3 persistence fixture (test-only).</summary>
public sealed class ItPersistTarget : Component
{
	[Property] public string Tag { get; set; } = "target";
	[Property] public GameObject Friend { get; set; }
}
