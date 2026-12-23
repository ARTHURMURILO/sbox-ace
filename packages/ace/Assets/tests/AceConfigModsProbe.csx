using System;
using System.Collections.Generic;

/// <summary>
/// Play-mode probe for the server settings multipliers: spawns two identical armour
/// plates, the second with ArmorMod 2 and HealthMod 3, and checks that its derived
/// armour and health scale exactly. Host only, lane z=3000. Restores the config after.
/// Logs "[ACE] AceConfigModsProbe: PASS ..." or FAIL lines.
/// </summary>
public sealed class AceConfigModsProbe : Component
{
	GameObject _plateA, _plateB;
	AceArmor _armorA, _armorB;

	readonly List<string> _failures = new List<string>();
	TimeSince _since = 0f;
	int _phase = -1;

	protected override void OnStart()
	{
		if ( !Game.IsPlaying ) return;
		if ( !Networking.IsHost )
		{
			AceLog.Info( "AceConfigModsProbe: skipped (not host)" );
			_phase = 99;
			return;
		}
		_since = 0f;
		_phase = 0;
		AceLog.Info( "AceConfigModsProbe: begin (host, armor/health multipliers + spalling multiplier)" );
	}

	protected override void OnUpdate()
	{
		if ( _phase < 0 || _phase > 90 ) return;
		_since += Time.Delta;

		if ( _phase == 0 )
		{
			if ( _since < 0.3f ) return;
			_since = 0f;
			AceServerConfig.Current.ArmorMod = 1.0;
			AceServerConfig.Current.HealthMod = 1.0;
			AceServerConfig.Current.SpallingMultiplier = 1.0;
			AceServerConfig.Current.SpallingEnabled = true;
			_plateA = MakePlate( "AceConfigModsPlateA", new Vector3( 0f, 0f, 3000f ) );
			_armorA = _plateA != null ? _plateA.GetComponent<AceArmor>() : null;
			Check( _armorA != null, "baseline plate missing AceArmor" );
			_phase = 1;
			return;
		}
		if ( _phase == 1 )
		{
			if ( _since < 0.3f ) return;
			_since = 0f;
			AceServerConfig.Current.ArmorMod = 2.0;
			AceServerConfig.Current.HealthMod = 3.0;
			_plateB = MakePlate( "AceConfigModsPlateB", new Vector3( 400f, 0f, 3000f ) );
			_armorB = _plateB != null ? _plateB.GetComponent<AceArmor>() : null;
			Check( _armorB != null, "modified plate missing AceArmor" );
			_phase = 2;
			return;
		}
		if ( _phase == 2 )
		{
			if ( _since < 0.3f ) return;
			_since = 0f;
			if ( _armorA != null && _armorB != null )
			{
				AceLog.Info( $"AceConfigModsProbe: base armour={_armorA.MaxArmourMm:0.###} health={_armorA.MaxHealth:0.###}; modded armour={_armorB.MaxArmourMm:0.###} health={_armorB.MaxHealth:0.###}" );
				Check( Math.Abs( _armorB.MaxArmourMm / _armorA.MaxArmourMm - 2.0 ) < 0.01, "ArmorMod 2 should double the derived armour" );
				Check( Math.Abs( _armorB.MaxHealth / _armorA.MaxHealth - 3.0 ) < 0.01, "HealthMod 3 should triple the derived health" );
			}
			// Spalling multiplier feeds ACE.SpallMult through the spall model (1..5 clamp).
			AceArmorMaterial material = AceArmorMaterialDatabase.Get( "RHA" );
			AceDamageSpallResult sp1 = AceDamageSpallMath.Compute( material, 40.0, 20.0, true, 1.0, 1.0 );
			AceDamageSpallResult sp2 = AceDamageSpallMath.Compute( material, 40.0, 20.0, true, 2.0, 1.0 );
			AceLog.Info( $"AceConfigModsProbe: spall multiplier 1 -> count={sp1.Count} has={sp1.HasSpall}; multiplier 2 -> count={sp2.Count} has={sp2.HasSpall}" );
			Check( sp1.HasSpall && sp2.HasSpall, "spall math should produce fragments for the test round" );
			Check( sp2.Count >= sp1.Count, $"SpallingMultiplier 2 should not reduce the spall count ({sp1.Count} -> {sp2.Count})" );
			Check( sp2.Count > sp1.Count || sp1.Count >= 128, $"SpallingMultiplier 2 should raise the spall count unless already at the 128 cap ({sp1.Count} -> {sp2.Count})" );
			AceServerConfig.Current.ArmorMod = 1.0;
			AceServerConfig.Current.HealthMod = 1.0;
			AceServerConfig.Current.SpallingMultiplier = 1.0;
			AceServerConfig.Current.SpallingEnabled = true;
			Finish();
			_phase = 97;
			return;
		}
	}

	GameObject MakePlate( string name, Vector3 position )
	{
		var go = Scene.CreateObject( true );
		if ( go == null ) return null;
		go.Name = name;
		go.WorldPosition = position;

		Vector3 size = new Vector3( 5f, 200f, 200f );
		double area = ( size.x * size.y + size.x * size.z + size.y * size.z ) * 6.45;
		Vector3 cube = Model.Cube.Bounds.Size;

		var renderer = go.AddComponent<ModelRenderer>();
		if ( cube.x > 0f && cube.y > 0f && cube.z > 0f )
		{
			go.WorldScale = new Vector3( size.x / cube.x, size.y / cube.y, size.z / cube.z );
			if ( renderer != null ) renderer.Model = Model.Cube;
		}

		var collider = go.AddComponent<BoxCollider>();
		collider.Scale = cube.x > 0f ? cube : size;
		collider.Center = Vector3.Zero;

		var body = go.AddComponent<Rigidbody>();
		body.MotionEnabled = false;
		body.Gravity = false;
		body.MassOverride = (float)( 50.0 * area * 0.78 / 1000.0 );

		var armor = go.AddComponent<AceArmor>();
		if ( armor != null )
		{
			armor.MaterialId = "RHA";
			armor.RecalculateFromPhysics();
		}
		return go;
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		_failures.Add( failure );
		AceLog.Warning( "AceConfigModsProbe: FAIL " + failure );
	}

	void Finish()
	{
		if ( _failures.Count == 0 )
			AceLog.Info( "AceConfigModsProbe: PASS (armor/health multipliers applied to derived stats, spall multiplier scales the spall model, config restored)" );
		else
			AceLog.Error( $"AceConfigModsProbe: FAILED ({_failures.Count} check(s): {string.Join( "; ", _failures )})" );

		if ( _plateA != null && _plateA.IsValid() ) _plateA.Destroy();
		if ( _plateB != null && _plateB.IsValid() ) _plateB.Destroy();
	}
}
