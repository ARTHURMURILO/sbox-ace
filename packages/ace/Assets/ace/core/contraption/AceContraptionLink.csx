using System;

/// <summary>
/// Explicit contraption connection for links that are neither a physics Joint nor a GameObject.Parent
/// relationship. Put it on a member part (or a helper below it) and set Target to the other part (or
/// a helper below it). Each enabled link contributes one CFW-style connection; duplicates count, so
/// removing one of two links does not split the contraption. Target is a [Property] and therefore
/// participates in S&box/AD3 persistence.
///
/// Standard contracts should use stock joints (FixedJoint etc.) or hierarchy parenting instead; this
/// is the escape hatch for tools/systems with a custom link shape.
/// </summary>
[Title( "ACE Contraption Link" )]
public sealed class AceContraptionLink : Component
{
	[Property] public GameObject Target { get; set; }
}
