/// <summary>
/// Field/property serialization variants for the AD3 persistence spike (test-only). Live result
/// (26.12.15a): [Property] on a field serializes; plain public fields, plain public properties and
/// [Sync]-only properties do not. The driver sets all four by direct assignment, logs the original
/// values and the captured JSON, then verifies the [Property] field round-trips.
/// </summary>
public sealed class ItPersistFields : Component
{
	[Property] public string MarkedField = "marked-field-default";
	public string PublicField = "public-field-default";
	public string PublicAutoProperty { get; set; } = "public-auto-default";
	[Sync] public int SyncedNumber { get; set; } = 99;
	private string PrivateField = "private-field-default";
}
