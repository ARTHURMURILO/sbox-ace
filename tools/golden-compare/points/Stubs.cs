// Minimal stand-ins for engine/combat types referenced by AcePoints.csx, so the pure points math
// can be golden-tested offline. Only shapes used by AcePoints are provided.
using System;
using System.Collections.Generic;

public class GameObject
{
	public string Name { get; set; }
	public Scene Scene { get; set; }
	public bool IsValid() => true;
	public T GetComponent<T>() where T : Component => default;
	public IEnumerable<T> GetComponents<T>() where T : Component => new List<T>();
}

public class Component
{
	public GameObject GameObject { get; set; }
	public bool IsValid() => GameObject != null && GameObject.IsValid();
}

public class Scene
{
	public T GetSystem<T>() where T : class => null;
}

public class Rigidbody : Component
{
	public float MassOverride { get; set; }
	public float Mass { get; set; }
}

public class AceArmor : Component
{
	public string MaterialId = "RHA";
	public float Ductility;
	public double ArmourMm;
	public double MaxArmourMm;
	public double Health;
	public double MaxHealth;
}

public class AceGun : Component
{
	public string GunId = "100mmC";
	public string RoundType = "AP";
	public float PropLengthCm = 30f;
	public float ProjLengthCm = 60f;
	public float FillerVolume;
	public float DetDelaySeconds;
}

public class AceContraption
{
	public List<GameObject> Parts { get; } = new List<GameObject>();
	public float Mass { get; set; }
}

public class AceContraptionGraph
{
	public AceContraption GetContraption( GameObject part ) => null;
}
