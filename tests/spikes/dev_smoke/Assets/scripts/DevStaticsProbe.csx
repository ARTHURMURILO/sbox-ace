using System;
using System.Collections.Generic;

// Probe: which static members are legal in script classes?
public class DevStaticsProbe
{
	public static readonly Dictionary<string, int> Map = new();
	public static int PublicStaticField;
	public static int StaticProperty { get; set; } = 7;

	public static int Read()
	{
		return PublicStaticField + StaticProperty + Map.Count;
	}
}
