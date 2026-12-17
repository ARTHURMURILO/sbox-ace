using System;

/// <summary>
/// Compile-time cross-addon reference check (test-only). This file references script classes declared by the
/// adopted addon sources in the same staged project. It only proves that a combined project resolves such
/// references; the shipped ACE architecture should still use TypeLibrary lookup for optional addons.
/// </summary>
public static class ItCrossSourceProbe
{
	public static string Describe( AdvDupe3Tool adv, PrecisionTool precision, StackerTool stacker, WireNode wire )
	{
		return "cross-source refs compiled: advNull=" + (adv == null) + " precisionNull=" + (precision == null)
			+ " stackerNull=" + (stacker == null) + " wireNull=" + (wire == null);
	}
}
