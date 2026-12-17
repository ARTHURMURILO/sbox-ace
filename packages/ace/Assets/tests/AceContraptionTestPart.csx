/// <summary>
/// Test-only ACE component placed on a part in <see cref="AceContraptionSelfTest"/> to prove that
/// AceEntity hosts become graph parts and show up in AceContraption.AceEntities / BulletFilter.
/// </summary>
public sealed class AceContraptionTestPart : AceEntity
{
	public const string TypeId = "AceContraptionTestPart";

	public override string AceType => TypeId;
}
