/// <summary>
/// Tiny concrete ACE component used only by <see cref="AceSelfTest"/>. Kept in Assets/tests so
/// it never ships as a gameplay component.
/// </summary>
public sealed class AceSelfTestEntity : AceEntity
{
	public const string TypeId = "AceSelfTestEntity";

	public override string AceType => TypeId;

	[Property] public string Label { get; set; } = "self-test";
}
