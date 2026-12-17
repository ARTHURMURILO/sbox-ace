/// <summary>Tiny component created by name in the interop probe (test-only).</summary>
public sealed class ItInteropMarker : Component
{
	[Property] public string Message { get; set; } = "default-message";
	[Property] public int Count { get; set; } = 3;
}
