// Standalone golden-test runner for the ACE damage port.
// Compiles the exact .csx script files (see AceDamageTests.csproj), loads the
// Lua-generated fixtures, and compares C# outputs with the Lua reference.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;

public static class Program
{
	static int _checks;
	static int _failures;
	static string _family = "";
	const int MaxPrintedFailures = 40;

	public static int Main(string[] args)
	{
		string root = Path.Combine(AppContext.BaseDirectory, "fixtures");
		Console.WriteLine("ACE damage golden tests");
		Console.WriteLine("fixtures: " + root);
		Console.WriteLine();

		Run("constants", () => TestConstants(root));
		Run("materials", () => TestMaterials(root));
		Run("ballistics", () => TestBallistics(root));
		Run("calc_damage", () => TestCalcDamage(root));
		Run("round_impact", () => TestRoundImpact(root));
		Run("round_convert", () => TestRoundConvert(root));
		Run("round_reference", () => TestRoundReference(root));
		Run("spall", () => TestSpall(root));
		Run("he_metrics", () => TestHeMetrics(root));
		Run("squishy_player", () => TestSquishyPlayer(root));
		Run("ammo_capacity", () => TestAmmoCapacity(root));
		Run("missile_flight", () => TestMissileFlight(root));
		Run("missile_fuse", () => TestMissileFuse(root));
		Run("missile_fuse_modes", () => TestMissileFuseModes());
		Run("guidance_seeker", () => TestGuidanceSeeker(root));
		Run("guidance_steering", () => TestGuidanceSteering(root));
		Run("explosive_masses", () => TestExplosiveMasses(root));
		Run("ew_rwr", () => TestEwRwr(root));
		Run("ew_jam", () => TestEwJam(root));
		Run("sensor_irst", () => TestSensorIrst(root));
		Run("sensor_sonar", () => TestSensorSonar(root));
		Run("projectile_flight", () => TestProjectileFlight(root));
		Run("internal_damage", () => TestInternalDamage(root));
		Run("ammo_cookoff", () => TestAmmoCookoff(root));
		Run("cookoff_schedule", () => TestCookoffSchedule(root));

		Console.WriteLine();
		Console.WriteLine("TOTAL checks=" + _checks + " failures=" + _failures);
		return _failures == 0 ? 0 : 1;
	}

	static void Run(string name, Action body)
	{
		_family = name;
		int checksBefore = _checks;
		int failuresBefore = _failures;
		try
		{
			body();
		}
		catch (Exception ex)
		{
			_checks++;
			_failures++;
			Fail("unhandled exception: " + ex.GetType().Name + ": " + ex.Message);
			Console.WriteLine(ex.StackTrace);
		}
		Console.WriteLine(string.Format("[{0}] checks={1} failures={2}", name, _checks - checksBefore, _failures - failuresBefore));
	}

	static void Fail(string message)
	{
		if (_failures <= MaxPrintedFailures) Console.WriteLine("  FAIL [" + _family + "] " + message);
	}

	static void Check(bool condition, string message)
	{
		_checks++;
		if (condition) return;
		_failures++;
		Fail(message);
	}

	static bool Approx(double actual, double expected)
	{
		if (double.IsNaN(expected)) return double.IsNaN(actual);
		if (double.IsInfinity(expected) || double.IsInfinity(actual)) return actual == expected;
		return Math.Abs(actual - expected) <= 1e-7 * Math.Max(1.0, Math.Max(Math.Abs(actual), Math.Abs(expected))); // 1e-7: cross-runtime acos last-bit divergence accumulates through the fin force
	}

	static void CheckNumber(double actual, double expected, string context)
	{
		_checks++;
		if (Approx(actual, expected)) return;
		_failures++;
		Fail(context + ": expected " + expected.ToString("R") + " got " + actual.ToString("R"));
	}

	// ------------------------------------------------------------------ JSON helpers

	static JsonElement Load(string root, string name)
	{
		string path = Path.Combine(root, name);
		if (!File.Exists(path)) throw new FileNotFoundException("fixture missing: " + path);
		using (JsonDocument document = JsonDocument.Parse(File.ReadAllText(path)))
		{
			return document.RootElement.Clone();
		}
	}

	static double N(JsonElement element, string name)
	{
		return element.GetProperty(name).GetDouble();
	}

	static string S(JsonElement element, string name)
	{
		return element.GetProperty(name).GetString();
	}

	static bool B(JsonElement element, string name)
	{
		return element.GetProperty(name).GetBoolean();
	}

	static double NOpt(JsonElement element, string name, double fallback)
	{
		return element.TryGetProperty(name, out JsonElement value) ? value.GetDouble() : fallback;
	}

	static bool BOpt(JsonElement element, string name, bool fallback)
	{
		return element.TryGetProperty(name, out JsonElement value) ? value.GetBoolean() : fallback;
	}

	static double[] A(JsonElement element)
	{
		double[] values = new double[element.GetArrayLength()];
		int index = 0;
		foreach (JsonElement item in element.EnumerateArray())
		{
			values[index] = item.GetDouble();
			index++;
		}
		return values;
	}

	// ------------------------------------------------------------------ constants

	static void TestConstants(string root)
	{
		JsonElement data = Load(root, "reference_constants.json");
		foreach (JsonProperty property in data.GetProperty("constants").EnumerateObject())
		{
			if (property.Value.ValueKind != JsonValueKind.Number) continue; // SpallingDistribution is a vector
			FieldInfo field = typeof(AceDamageConstants).GetField(property.Name, BindingFlags.Public | BindingFlags.Static);
			Check(field != null, "AceDamageConstants." + property.Name + " is missing");
			if (field == null) continue;
			CheckNumber(Convert.ToDouble(field.GetValue(null)), property.Value.GetDouble(), "constant " + property.Name);
		}
	}

	// ------------------------------------------------------------------ materials

	static readonly Dictionary<string, string> MaterialFieldMap = new Dictionary<string, string>
	{
		{ "id", "Id" }, { "name", "Name" }, { "sname", "Sname" }, { "desc", "Desc" }, { "year", "Year" },
		{ "massMod", "MassMod" }, { "curve", "Curve" }, { "effectiveness", "Effectiveness" }, { "resiliance", "Resiliance" },
		{ "spallresist", "SpallResist" }, { "spallmult", "SpallMult" }, { "ArmorMul", "ArmorMul" }, { "NormMult", "NormMult" },
		{ "HEATMul", "HeatMul" }, { "specialeffect", "SpecialEffect" }, { "Catchresiliance", "CatchResiliance" },
		{ "HEATeffectiveness", "HeatEffectiveness" }, { "HEATresiliance", "HeatResiliance" },
		{ "HEeffectiveness", "HeEffectiveness" }, { "HEresiliance", "HeResiliance" },
		{ "NCurve", "NCurve" }, { "Neffectiveness", "Neffectiveness" }, { "Nresiliance", "Nresiliance" },
		{ "APSensorFactor", "APSensorFactor" }, { "HEATSensorFactor", "HEATSensorFactor" },
		{ "Stopshock", "StopShock" }, { "IsExplosive", "IsExplosive" },
	};

	static void TestMaterials(string root)
	{
		JsonElement data = Load(root, "armor_materials.json");
		AceArmorMaterialRegistry registry = AceArmorMaterialDatabase.Registry;
		Check(registry.All.Length == 9, "registry material count expected 9 got " + registry.All.Length);

		foreach (JsonElement materialJson in data.GetProperty("materials").EnumerateArray())
		{
			string id = S(materialJson, "id");
			AceArmorMaterial material = registry.Find(id);
			Check(material != null, "missing material " + id);
			if (material == null) continue;

			foreach (KeyValuePair<string, string> pair in MaterialFieldMap)
			{
				FieldInfo field = typeof(AceArmorMaterial).GetField(pair.Value, BindingFlags.Public | BindingFlags.Instance);
				Check(field != null, "AceArmorMaterial." + pair.Value + " is missing");
				if (field == null) continue;
				object actual = field.GetValue(material);

				if (materialJson.TryGetProperty(pair.Key, out JsonElement expected))
				{
					if (expected.ValueKind == JsonValueKind.Number)
						CheckNumber(Convert.ToDouble(actual), expected.GetDouble(), id + "." + pair.Key);
					else if (expected.ValueKind == JsonValueKind.String)
						Check((string)actual == expected.GetString(), id + "." + pair.Key + " text mismatch");
					else if (expected.ValueKind == JsonValueKind.True || expected.ValueKind == JsonValueKind.False)
						Check((bool)actual == expected.GetBoolean(), id + "." + pair.Key + " bool mismatch");
				}
				else
				{
					// Missing optional field means the C# default (0 / false) must be used.
					if (actual is double number) CheckNumber(number, 0.0, id + "." + pair.Key + " (absent -> 0)");
					else if (actual is bool flag) Check(!flag, id + "." + pair.Key + " (absent -> false)");
					else if (actual is int integer) Check(integer == 0, id + "." + pair.Key + " (absent -> 0)");
				}
			}
		}

		Check(registry.GetLegacy(0) != null && registry.GetLegacy(0).Id == "RHA", "legacy 0 -> RHA");
		Check(registry.GetLegacy(1) != null && registry.GetLegacy(1).Id == "CHA", "legacy 1 -> CHA");
		Check(registry.GetLegacy(2) != null && registry.GetLegacy(2).Id == "Cer", "legacy 2 -> Cer");
		Check(registry.GetLegacy(3) != null && registry.GetLegacy(3).Id == "Rub", "legacy 3 -> Rub");
		Check(registry.GetLegacy(4) != null && registry.GetLegacy(4).Id == "ERA", "legacy 4 -> ERA");
		Check(registry.GetLegacy(5) != null && registry.GetLegacy(5).Id == "Alum", "legacy 5 -> Alum");
		Check(registry.GetLegacy(6) != null && registry.GetLegacy(6).Id == "Texto", "legacy 6 -> Texto");
		Check(registry.GetLegacy(7) == null, "legacy 7 -> null");
		Check(registry.Get("__missing__").Id == "RHA", "unknown material falls back to RHA");
	}

	// ------------------------------------------------------------------ pure ballistics math

	static void TestBallistics(string root)
	{
		JsonElement data = Load(root, "ballistics_cases.json");

		foreach (JsonElement c in data.GetProperty("kinetic").EnumerateArray())
		{
			JsonElement input = c.GetProperty("inputs");
			JsonElement expected = c.GetProperty("expected");
			string id = S(c, "id");
			AceDamageKineticEnergy energy;
			if (input.TryGetProperty("limit_vel_mps", out JsonElement limit))
				energy = AceDamageMath.Kinetic(N(input, "speed_in_per_sec"), N(input, "mass_kg"), limit.GetDouble());
			else
				energy = AceDamageMath.Kinetic(N(input, "speed_in_per_sec"), N(input, "mass_kg"));
			CheckNumber(energy.Kinetic, N(expected, "kinetic"), id + ".kinetic");
			CheckNumber(energy.Momentum, N(expected, "momentum"), id + ".momentum");
			CheckNumber(energy.Penetration, N(expected, "penetration"), id + ".penetration");
		}

		foreach (JsonElement c in data.GetProperty("calc_penetration").EnumerateArray())
		{
			JsonElement input = c.GetProperty("inputs");
			JsonElement expected = c.GetProperty("expected");
			double result;
			if (B(input, "has_pen_mul"))
				result = AceDamageMath.CalcPenetration(N(input, "energy_penetration"), N(input, "pen_area"), N(input, "pen_mul"));
			else
				result = AceDamageMath.CalcPenetration(N(input, "energy_penetration"), N(input, "pen_area"));
			CheckNumber(result, N(expected, "penetration_mm"), S(c, "id") + ".penetration_mm");
		}

		foreach (JsonElement c in data.GetProperty("muzzle_velocity").EnumerateArray())
		{
			JsonElement input = c.GetProperty("inputs");
			JsonElement expected = c.GetProperty("expected");
			CheckNumber(AceDamageMath.MuzzleVelocity(N(input, "propellant_kg"), N(input, "mass_kg")),
				N(expected, "muzzle_vel_mps"), S(c, "id") + ".muzzle_vel_mps");
		}

		foreach (JsonElement c in data.GetProperty("round_shell_capacity").EnumerateArray())
		{
			JsonElement input = c.GetProperty("inputs");
			JsonElement expected = c.GetProperty("expected");
			string id = S(c, "id");
			AceDamageShellCapacity capacity = AceDamageMath.RoundShellCapacity(
				N(input, "momentum"), N(input, "fr_area_cm2"), N(input, "caliber_cm"), N(input, "proj_length_cm"));
			CheckNumber(capacity.Volume, N(expected, "volume"), id + ".volume");
			CheckNumber(capacity.Length, N(expected, "length"), id + ".length");
			CheckNumber(capacity.Radius, N(expected, "radius"), id + ".radius");
		}

		foreach (JsonElement c in data.GetProperty("rico_probability").EnumerateArray())
		{
			JsonElement input = c.GetProperty("inputs");
			JsonElement expected = c.GetProperty("expected");
			string id = S(c, "id");
			AceDamageRicoProbabilityResult result = AceDamageMath.RicoProbability(N(input, "rico_angle"), N(input, "speed_mps"));
			CheckNumber(result.None, N(expected, "none"), id + ".none");
			CheckNumber(result.Mean, N(expected, "mean"), id + ".mean");
			CheckNumber(result.Max, N(expected, "max"), id + ".max");
		}

		foreach (JsonElement c in data.GetProperty("calculate_he_radius").EnumerateArray())
		{
			JsonElement input = c.GetProperty("inputs");
			JsonElement expected = c.GetProperty("expected");
			CheckNumber(AceDamageMath.CalculateHERadiusSourceUnits(N(input, "weight_kg")),
				N(expected, "radius_source_units"), S(c, "id") + ".radius_source_units");
		}

		foreach (JsonElement c in data.GetProperty("get_hit_angle").EnumerateArray())
		{
			JsonElement input = c.GetProperty("inputs");
			JsonElement expected = c.GetProperty("expected");
			double[] normal = A(input.GetProperty("normal"));
			double[] flight = A(input.GetProperty("flight"));
			double angle = AceDamageMath.GetHitAngleDegrees(normal[0], normal[1], normal[2], flight[0], flight[1], flight[2]);
			CheckNumber(angle, N(expected, "angle_deg"), S(c, "id") + ".angle_deg");
		}

		foreach (JsonElement c in data.GetProperty("get_post_penetration").EnumerateArray())
		{
			JsonElement input = c.GetProperty("inputs");
			JsonElement expected = c.GetProperty("expected");
			string id = S(c, "id");
			AceDamageKineticEnergy energy = new AceDamageKineticEnergy(N(input, "energy_kinetic"), 0.0, N(input, "energy_penetration"));
			AceDamagePostPenetration post = AceDamageMath.GetPostPenetration(
				N(input, "loss"), N(input, "overkill"), B(input, "kill"), B(input, "ricochet_selected"), energy);
			Check(post.Continue == B(expected, "continue_"), id + ".continue_ expected " + B(expected, "continue_") + " got " + post.Continue);
			CheckNumber(post.Loss, N(expected, "loss"), id + ".loss");
			CheckNumber(post.Remaining, N(expected, "remaining"), id + ".remaining");
			CheckNumber(post.IncomingKinetic, N(expected, "incoming_kinetic"), id + ".incoming_kinetic");
			CheckNumber(post.SpentKinetic, N(expected, "spent_kinetic"), id + ".spent_kinetic");
			CheckNumber(post.RemainingKinetic, N(expected, "remaining_kinetic"), id + ".remaining_kinetic");
			CheckNumber(post.RemainingPenetration, N(expected, "remaining_penetration"), id + ".remaining_penetration");
		}

		foreach (JsonElement c in data.GetProperty("calc_armor").EnumerateArray())
		{
			JsonElement input = c.GetProperty("inputs");
			JsonElement expected = c.GetProperty("expected");
			CheckNumber(AceDamageMath.CalcArmor(N(input, "area_cm2"), N(input, "ductility"), N(input, "mass_kg")),
				N(expected, "armor_mm"), S(c, "id") + ".armor_mm");
		}
	}

	// ------------------------------------------------------------------ armor side-effect checks

	static void CheckEffects(JsonElement effects, AceArmorResolveResult armor, string context, string materialId)
	{
		JsonElement calls = effects.GetProperty("he_calls");
		int expectedCalls = calls.GetArrayLength();
		Check(armor.ExplosionRequested == (expectedCalls > 0), context + ".effects.explosion_requested expected=" + (expectedCalls > 0));

		if (expectedCalls > 0)
		{
			JsonElement call = calls[0];
			CheckNumber(armor.ExplosionFillerMassKg, N(call, "filler"), context + ".effects.explosion_filler");
			CheckNumber(armor.ExplosionFragMassKg, N(call, "frag"), context + ".effects.explosion_frag");
			CheckNumber(armor.ExplosionBlastPenMul, N(call, "blastPenMul"), context + ".effects.explosion_blastPenMul");
			Check(!armor.ExplosionThrottled, context + ".effects.explosion_throttled expected false");
		}
		else
		{
			CheckNumber(armor.ExplosionFillerMassKg, 0.0, context + ".effects.explosion_filler_default");
			CheckNumber(armor.ExplosionFragMassKg, 0.0, context + ".effects.explosion_frag_default");
			CheckNumber(armor.ExplosionBlastPenMul, 0.0, context + ".effects.explosion_blastPenMul_default");
		}

		bool removed = B(effects, "removed");
		Check(armor.EntityRemoved == removed, context + ".effects.removed expected=" + removed);

		JsonElement sounds = effects.GetProperty("sounds");
		bool expectedSound = sounds.GetArrayLength() > 0;
		Check(armor.ShatterSound == expectedSound, context + ".effects.shatter_sound expected=" + expectedSound);
		if (expectedSound)
			Check(sounds[0].GetString() == "physics/concrete/concrete_break2.wav", context + ".effects.shatter_sound_name");

		if (materialId == "ERA" && removed && expectedCalls == 0)
			Check(armor.ExplosionThrottled, context + ".effects.era_explosion_throttled");
	}

	// ------------------------------------------------------------------ CalcDamage corpus

	static void TestCalcDamage(string root)
	{
		JsonElement data = Load(root, "calc_damage_cases.json");
		AceArmorMaterialRegistry registry = AceArmorMaterialDatabase.Registry;
		int count = 0;

		foreach (JsonElement c in data.GetProperty("cases").EnumerateArray())
		{
			count++;
			string id = S(c, "id");
			JsonElement input = c.GetProperty("inputs");
			JsonElement expected = c.GetProperty("expected");
			string materialId = S(input, "material");
			AceArmorMaterial material = registry.Get(materialId);

			AceDamageKineticEnergy energy = new AceDamageKineticEnergy(
				N(input, "energy_kinetic"), N(input, "energy_momentum"), N(input, "energy_penetration"));
			AceDamageRandom rng = new AceDamageRandom(A(input.GetProperty("rolls")));

			AceArmorResolveResult result = AceDamageResolver.CalcDamage(
				material, N(input, "armor_mm"), N(input, "ductility"), N(input, "health"), N(input, "max_health"),
				energy, N(input, "pen_area"), N(input, "angle_deg"), S(input, "round_type"), rng,
				(int)N(input, "era_explosions_this_tick"));

			CheckNumber(result.Damage, N(expected, "damage"), id + ".damage");
			CheckNumber(result.Overkill, N(expected, "overkill"), id + ".overkill");
			CheckNumber(result.Loss, N(expected, "loss"), id + ".loss");
			Check(rng.Draws == (int)N(expected, "rng_draws"), id + ".rng_draws expected " + (int)N(expected, "rng_draws") + " got " + rng.Draws);
			CheckEffects(expected.GetProperty("effects"), result, id, materialId);
		}
		Check(count > 0, "calc_damage_cases.json has no cases");
	}

	// ------------------------------------------------------------------ round impact corpus

	static void TestRoundImpact(string root)
	{
		JsonElement data = Load(root, "round_impact_cases.json");
		AceArmorMaterialRegistry registry = AceArmorMaterialDatabase.Registry;
		int count = 0;

		foreach (JsonElement c in data.GetProperty("cases").EnumerateArray())
		{
			count++;
			string id = S(c, "id");
			JsonElement input = c.GetProperty("inputs");
			JsonElement expected = c.GetProperty("expected");
			string materialId = S(input, "material");

			AceDamageRoundImpactInput impact = new AceDamageRoundImpactInput();
			impact.Material = registry.Get(materialId);
			impact.ArmorMm = N(input, "armor_mm");
			impact.MaxArmourMm = N(input, "max_armour_mm");
			impact.Ductility = N(input, "ductility");
			impact.Health = N(input, "health");
			impact.MaxHealth = N(input, "max_health");
			impact.PenArea = N(input, "pen_area");
			impact.AngleDegrees = N(input, "angle_deg");
			impact.RoundType = S(input, "round_type");
			impact.Energy = new AceDamageKineticEnergy(
				N(input, "energy_kinetic"), N(input, "energy_momentum"), N(input, "energy_penetration"));
			impact.SpeedInchesPerSecond = N(input, "speed_in_per_sec");
			impact.BulletCaliber = N(input, "bullet_caliber_cm");
			impact.BulletHasRicochetAngle = true;
			impact.BulletRicochetAngle = N(input, "bullet_ricochet_angle");
			impact.BulletHasLimitVelocity = true;
			impact.BulletLimitVelocityMps = N(input, "bullet_limit_vel_mps");
			impact.BulletHasDetonatorAngle = B(input, "bullet_has_detonator_angle");
			impact.BulletDetonatorAngle = N(input, "bullet_detonator_angle");
			impact.BulletShovePower = N(input, "bullet_shove_power");
			impact.BulletRicochets = (int)N(input, "bullet_ricochets");
			impact.GunIsMissile = B(input, "gun_is_missile");
			impact.EraExplosionsThisTick = (int)N(input, "era_explosions_this_tick");

			AceDamageRandom rng = new AceDamageRandom(A(input.GetProperty("rolls")));
			AceDamageRoundImpactResult result = AceDamageResolver.ResolveRoundImpact(impact, rng);

			CheckNumber(result.Armor.Damage, N(expected, "damage"), id + ".damage");
			CheckNumber(result.Armor.Overkill, N(expected, "overkill"), id + ".overkill");
			CheckNumber(result.Armor.Loss, N(expected, "loss"), id + ".loss");
			Check(result.Kill == B(expected, "kill"), id + ".kill expected " + B(expected, "kill") + " got " + result.Kill);
			Check(result.Ricochet == B(expected, "ricochet"), id + ".ricochet expected " + B(expected, "ricochet") + " got " + result.Ricochet);
			Check(result.RicochetSelected == B(expected, "ricochet_selected"), id + ".ricochet_selected expected " + B(expected, "ricochet_selected") + " got " + result.RicochetSelected);
			Check(result.RicochetCountAfter == (int)N(expected, "ricochets_after"), id + ".ricochets_after expected " + (int)N(expected, "ricochets_after") + " got " + result.RicochetCountAfter);
			CheckNumber(result.TargetHealthAfter, N(expected, "health_after"), id + ".health_after");
			CheckNumber(result.TargetArmourAfter, N(expected, "armour_after"), id + ".armour_after");
			Check(rng.Draws == (int)N(expected, "rng_draws"), id + ".rng_draws expected " + (int)N(expected, "rng_draws") + " got " + rng.Draws);
			CheckEffects(expected.GetProperty("effects"), result.Armor, id, materialId);

			JsonElement postExpected = expected.GetProperty("post");
			AceDamagePostPenetration post = result.PostPenetration;
			Check(post.Continue == B(postExpected, "continue_"), id + ".post.continue_ expected " + B(postExpected, "continue_") + " got " + post.Continue);
			CheckNumber(post.Loss, N(postExpected, "loss"), id + ".post.loss");
			CheckNumber(post.Remaining, N(postExpected, "remaining"), id + ".post.remaining");
			CheckNumber(post.IncomingKinetic, N(postExpected, "incoming_kinetic"), id + ".post.incoming_kinetic");
			CheckNumber(post.IncomingPenetration, N(postExpected, "incoming_penetration"), id + ".post.incoming_penetration");
			CheckNumber(post.SpentKinetic, N(postExpected, "spent_kinetic"), id + ".post.spent_kinetic");
			CheckNumber(post.RemainingKinetic, N(postExpected, "remaining_kinetic"), id + ".post.remaining_kinetic");
			CheckNumber(post.RemainingPenetration, N(postExpected, "remaining_penetration"), id + ".post.remaining_penetration");

			Check(result.TargetRemoved == B(expected.GetProperty("effects"), "removed"), id + ".target_removed");
			Check(result.TargetValidAfter == !B(expected.GetProperty("effects"), "removed"), id + ".target_valid_after");
		}
		Check(count > 0, "round_impact_cases.json has no cases");
	}

	// ------------------------------------------------------------------ round conversion

	static AceDamageGunDefinition MakeGun(JsonElement gun)
	{
		AceDamageGunDefinition definition = new AceDamageGunDefinition();
		definition.Id = S(gun, "id");
		definition.GunClassId = S(gun, "gun_class_id");
		definition.ClassType = S(gun, "class_type");
		definition.CaliberCm = N(gun, "caliber_cm");
		definition.MaxLengthCm = N(gun, "max_length_cm");
		definition.PropWeightKg = N(gun, "prop_weight_kg");
		if (gun.TryGetProperty("round_min_proj_length_cm", out JsonElement roundLength))
		{
			definition.HasRoundMinProjLength = true;
			definition.RoundMinProjLengthCm = roundLength.GetDouble();
		}
		if (gun.TryGetProperty("round_min_proj_ratio", out JsonElement roundRatio))
		{
			definition.HasRoundMinProjRatio = true;
			definition.RoundMinProjRatio = roundRatio.GetDouble();
		}
		if (gun.TryGetProperty("min_proj_length_cm", out JsonElement gunLength))
		{
			definition.HasMinProjLength = true;
			definition.MinProjLengthCm = gunLength.GetDouble();
		}
		if (gun.TryGetProperty("min_proj_ratio", out JsonElement gunRatio))
		{
			definition.HasMinProjRatio = true;
			definition.MinProjRatio = gunRatio.GetDouble();
		}
		return definition;
	}

	static double RoundField(AceDamageRoundData data, string name)
	{
		switch (name)
		{
			case "BodyCaliber": return data.BodyCaliber;
			case "BoomPower": return data.BoomPower;
			case "Caliber": return data.Caliber;
			case "DetDelay": return data.DetDelay;
			case "DetonatorAngle": return data.DetonatorAngle;
			case "DragCoef": return data.DragCoef;
			case "FillerMass": return data.FillerMass;
			case "FrArea": return data.FrArea;
			case "KETransfert": return data.KETransfert;
			case "LimitVel": return data.LimitVel;
			case "MuzzleVel": return data.MuzzleVel;
			case "PenArea": return data.PenArea;
			case "ProjLength": return data.ProjLength;
			case "ProjMass": return data.ProjMass;
			case "PropLength": return data.PropLength;
			case "PropMass": return data.PropMass;
			case "Ricochet": return data.Ricochet;
			case "RoundVolume": return data.RoundVolume;
			case "ShovePower": return data.ShovePower;
			case "Tracer": return data.Tracer;
			case "TwoPiece": return data.TwoPiece;
			case "WarheadCaliber": return data.WarheadCaliber;
			case "BoomFillerMass": return data.BoomFillerMass;
			case "CasingMass": return data.CasingMass;
			case "SlugMass": return data.SlugMass;
			case "SlugCaliber": return data.SlugCaliber;
			case "SlugMV": return data.SlugMV;
			case "SlugPenArea": return data.SlugPenArea;
			case "SlugDragCoef": return data.SlugDragCoef;
			case "SlugRicochet": return data.SlugRicochet;
			case "SlugMass2": return data.SlugMass2;
			case "SlugCaliber2": return data.SlugCaliber2;
			case "SlugMV2": return data.SlugMV2;
			case "SlugPenArea2": return data.SlugPenArea2;
			case "SlugDragCoef2": return data.SlugDragCoef2;
			case "HEAllocation": return data.HEAllocation;
			case "MinCalMult": return data.MinCalMult;
			case "MaxCalMult": return data.MaxCalMult;
			case "PenModifier": return data.PenModifier;
			case "VelModifier": return data.VelModifier;
			case "SCalMult": return data.SCalMult;
			case "SubFrArea": return data.SubFrArea;
			case "CaliberMod": return data.CaliberMod;
			case "CavVol": return data.CavVol;
			case "ExpCaliber": return data.ExpCaliber;
			case "LengthAdj": return data.LengthAdj;
			case "MinFlechettes": return data.MinFlechettes;
			case "MaxFlechettes": return data.MaxFlechettes;
			case "Flechettes": return data.Flechettes;
			case "MinSpread": return data.MinSpread;
			case "MaxSpread": return data.MaxSpread;
			case "FlechetteSpread": return data.FlechetteSpread;
			case "FlechetteRadius": return data.FlechetteRadius;
			case "FlechetteArea": return data.FlechetteArea;
			case "FlechetteMass": return data.FlechetteMass;
			case "FlechettePenArea": return data.FlechettePenArea;
			case "FlechetteDragCoef": return data.FlechetteDragCoef;
			default: throw new Exception("unmapped round data field " + name);
		}
	}

	static void CompareRoundData(AceDamageRoundData data, JsonElement expected, string context)
	{
		foreach (JsonProperty property in expected.EnumerateObject())
		{
			string name = property.Name;
			if (name == "Id")
			{
				Check(data.Id == property.Value.GetString(), context + ".Id expected " + property.Value.GetString() + " got " + data.Id);
				continue;
			}
			if (name == "Type")
			{
				Check(data.Type == property.Value.GetString(), context + ".Type expected " + property.Value.GetString() + " got " + data.Type);
				continue;
			}
			if (name == "HasPenned")
			{
				Check(data.HasPenned == property.Value.GetBoolean(), context + ".HasPenned mismatch");
				continue;
			}
			if (name == "NotFirstPen")
			{
				Check(data.NotFirstPen == property.Value.GetBoolean(), context + ".NotFirstPen mismatch");
				continue;
			}
			if (name == "Detonated")
			{
				if (property.Value.ValueKind == JsonValueKind.True || property.Value.ValueKind == JsonValueKind.False)
					Check(data.Detonated == property.Value.GetBoolean(), context + ".Detonated mismatch");
				else
					CheckNumber(data.DetonatedCount, property.Value.GetDouble(), context + ".DetonatedCount");
				continue;
			}
			CheckNumber(RoundField(data, name), property.Value.GetDouble(), context + "." + name);
		}
	}

	static void CompareRoundDisplay(AceDamageRoundDisplayData display, JsonElement expected, string context)
	{
		foreach (JsonProperty property in expected.EnumerateObject())
		{
			double actual;
			switch (property.Name)
			{
				case "MaxPen": actual = display.MaxPen; break;
				case "MaxPen2": actual = display.MaxPen2; break;
				case "MaxKETransfert": actual = display.MaxKETransfert; break;
				case "BlastRadius": actual = display.BlastRadius; break;
				case "Fragments": actual = display.Fragments; break;
				case "FragMass": actual = display.FragMass; break;
				case "FragVel": actual = display.FragVel; break;
				default: throw new Exception("unmapped round display field " + property.Name);
			}
			CheckNumber(actual, property.Value.GetDouble(), context + "." + property.Name);
		}
	}

	static void TestRoundConvert(string root)
	{
		JsonElement data = Load(root, "round_convert_cases.json");
		Dictionary<string, AceDamageGunDefinition> guns = new Dictionary<string, AceDamageGunDefinition>();
		foreach (JsonElement gun in data.GetProperty("guns").EnumerateArray())
		{
			AceDamageGunDefinition definition = MakeGun(gun);
			guns[definition.Id] = definition;
		}

		int count = 0;
		foreach (JsonElement c in data.GetProperty("cases").EnumerateArray())
		{
			count++;
			string id = S(c, "id");
			string roundType = S(c, "round_type");
			string gunId = S(c, "gun_id");
			Check(guns.ContainsKey(gunId), id + ": unknown gun " + gunId);
			if (!guns.ContainsKey(gunId)) continue;

			JsonElement playerJson = c.GetProperty("player");
			AceDamageRoundInput player = new AceDamageRoundInput();
			player.PropLengthCm = N(playerJson, "prop_length_cm");
			player.ProjLengthCm = N(playerJson, "proj_length_cm");
			player.Tracer = N(playerJson, "tracer");
			player.TwoPiece = N(playerJson, "two_piece");
			if (playerJson.TryGetProperty("filler_volume", out JsonElement filler)) player.FillerVolume = filler.GetDouble();
			if (playerJson.TryGetProperty("det_delay", out JsonElement det)) player.DetDelay = det.GetDouble();
			if (playerJson.TryGetProperty("cone_angle", out JsonElement cone)) player.ConeAngleDeg = cone.GetDouble();
			if (playerJson.TryGetProperty("cone_angle2", out JsonElement cone2)) player.ConeAngle2Deg = cone2.GetDouble();
			if (playerJson.TryGetProperty("he_allocation", out JsonElement alloc)) player.HEAllocation = alloc.GetDouble();
			if (playerJson.TryGetProperty("subcal_mult", out JsonElement subcal)) player.SubCaliberMult = subcal.GetDouble();
			if (playerJson.TryGetProperty("flechette_count", out JsonElement fcount)) player.FlechetteCount = fcount.GetDouble();
			if (playerJson.TryGetProperty("flechette_spread", out JsonElement fspread)) player.FlechetteSpread = fspread.GetDouble();

			AceDamageRoundData result = AceDamageRoundConverter.Convert(roundType, guns[gunId], player);
			Check(result != null, id + ": converter returned null");
			if (result == null) continue;

			CompareRoundData(result, c.GetProperty("expected"), id);
			AceDamageRoundDisplayData display = AceDamageRoundConverter.GetDisplayData(result, roundType);
			CompareRoundDisplay(display, c.GetProperty("display"), id + ".display");
		}
		Check(count > 0, "round_convert_cases.json has no cases");
	}

	static void TestRoundReference(string root)
	{
		JsonElement data = Load(root, "rounds_reference.json");
		foreach (JsonElement round in data.GetProperty("rounds").EnumerateArray())
		{
			string type = S(round, "round_type");
			AceDamageRoundSpec spec = AceDamageRoundSpecData.Get(type);
			Check(spec != null, "spec missing for round " + type);
			if (spec == null) continue;

			Check(spec.RoundType == type, type + ".RoundType");
			Check(spec.NetId == (int)N(round, "netid"), type + ".NetId");
			Check(spec.Name == S(round, "name"), type + ".Name");
			Check(spec.Model == S(round, "model"), type + ".Model");
			Check(spec.Desc == S(round, "desc"), type + ".Desc");
			CheckNumber(spec.LimitVelMps, N(round, "limit_vel_mps"), type + ".LimitVelMps");
			CheckNumber(spec.RicochetAngle, N(round, "ricochet_angle"), type + ".RicochetAngle");
			Check(spec.HasDetonatorAngle == B(round, "has_detonator_angle"), type + ".HasDetonatorAngle");
			CheckNumber(spec.DetonatorAngle, N(round, "detonator_angle"), type + ".DetonatorAngle");
			CheckNumber(spec.ShovePower, N(round, "shove_power"), type + ".ShovePower");
			CheckNumber(spec.KETransfert, N(round, "ket_transfert"), type + ".KETransfert");
		}
	}

	// ------------------------------------------------------------------ ammo capacity

	static void TestAmmoCapacity(string root)
	{
		JsonElement data = Load(root, "ammo_capacity_cases.json");
		int count = 0;
		foreach (JsonElement c in data.GetProperty("cases").EnumerateArray())
		{
			count++;
			string id = S(c, "id");
			JsonElement input = c.GetProperty("inputs");
			JsonElement expected = c.GetProperty("expected");
			AceAmmoCapacityResult result = AceAmmoCapacity.Compute(
				N(input, "dim_x_in"), N(input, "dim_y_in"), N(input, "dim_z_in"),
				N(input, "shell_width_in"), N(input, "shell_length_in"),
				N(input, "caliber_cm"), B(input, "two_piece_wanted"), B(input, "is_missile"));
			Check(result.Capacity == (int)N(expected, "capacity"),
				id + ".capacity expected " + (int)N(expected, "capacity") + " got " + result.Capacity);
			Check(result.TwoPieceUsed == B(expected, "two_piece_used"),
				id + ".two_piece_used expected " + B(expected, "two_piece_used") + " got " + result.TwoPieceUsed);
		}
		Check(count > 0, "ammo_capacity_cases.json has no cases");
	}

	// ------------------------------------------------------------------ missiles

	static string[] SArray(JsonElement element, string name)
	{
		JsonElement value = element.GetProperty(name);
		List<string> values = new List<string>();
		if (value.ValueKind == JsonValueKind.Array)
		{
			foreach (JsonElement item in value.EnumerateArray()) values.Add(item.GetString());
		}
		else if (value.ValueKind == JsonValueKind.Object)
		{
			List<KeyValuePair<int, string>> kv = new List<KeyValuePair<int, string>>();
			foreach (JsonProperty prop in value.EnumerateObject())
				kv.Add(new KeyValuePair<int, string>(int.Parse(prop.Name), prop.Value.GetString()));
			kv.Sort((a, b) => a.Key.CompareTo(b.Key));
			foreach (KeyValuePair<int, string> pair in kv) values.Add(pair.Value);
		}
		return values.ToArray();
	}

	static AceMissileSpec MakeMissileSpec(JsonElement spec)
	{
		AceMissileSpec result = new AceMissileSpec();
		result.Id = S(spec, "id");
		result.Name = S(spec, "name");
		result.Model = S(spec, "model");
		result.GunClassId = S(spec, "gun_class_id");
		result.ClassType = S(spec, "class_type");
		result.CaliberCm = N(spec, "caliber_cm");
		result.WeightKg = N(spec, "weight_kg");
		result.LengthCm = N(spec, "length_cm");
		result.ModelDiameterCm = N(spec, "model_diameter_cm");
		result.MaxLengthCm = N(spec, "max_length_cm");
		result.PropWeightKg = N(spec, "prop_weight_kg");
		result.ArmourMm = N(spec, "armour_mm");
		result.TurnRate = N(spec, "turn_rate");
		result.FinEfficiency = N(spec, "fin_efficiency");
		result.ThrusterTurnRate = N(spec, "thruster_turn_rate");
		result.ThrustMps2 = N(spec, "thrust_mps2");
		result.BurnTimeS = N(spec, "burn_time_s");
		result.BurnDelayS = N(spec, "burn_delay_s");
		result.LaunchKickMps = N(spec, "launch_kick_mps");
		result.BoostAccelMps2 = N(spec, "boost_accel_mps2");
		result.BoostTimeS = N(spec, "boost_time_s");
		result.BoostDelayS = N(spec, "boost_delay_s");
		result.FuseTimeS = N(spec, "fuse_time_s");
		result.DragCoef = N(spec, "drag_coef");
		result.VelMul = N(spec, "vel_mul");
		result.RoundVelMul = N(spec, "round_vel_mul");
		result.ArmDelayS = N(spec, "arm_delay_s");
		result.GuidanceNames = SArray(spec, "guidance");
		result.FuseNames = SArray(spec, "fuses");
		result.RackIds = SArray(spec, "racks");
		return result;
	}

	static void TestMissileFlight(string root)
	{
		JsonElement data = Load(root, "missile_flight_cases.json");
		int count = 0;
		foreach (JsonElement c in data.GetProperty("cases").EnumerateArray())
		{
			count++;
			string id = S(c, "id");
			JsonElement input = c.GetProperty("inputs");
			AceMissileSpec spec = MakeMissileSpec(input.GetProperty("spec"));
			double[] dir = A(input.GetProperty("dir"));
			double dt = N(input, "dt");
			int steps = (int)N(input, "steps");
			int sampleEvery = (int)N(input, "sample_every");

			AceMissileFlightState state = new AceMissileFlightState();
			state.Init(0.0, 0.0, 0.0, dir[0], dir[1], dir[2], spec);

			int sampleIndex = 0;
			JsonElement samples = c.GetProperty("expected").GetProperty("samples");
			for (int step = 1; step <= steps; step++)
			{
				state.Step(dt, spec);
				if (step % sampleEvery != 0 && step != steps) continue;
				JsonElement sample = samples[sampleIndex];
				sampleIndex++;
				string ctx = id + "/sample" + sampleIndex;
				CheckNumber(state.Time, N(sample, "t"), ctx + ".t");
				double[] pos = A(sample.GetProperty("pos_in"));
				double[] vel = A(sample.GetProperty("vel_mps"));
				CheckNumber(state.PosXIn, pos[0], ctx + ".pos.x");
				CheckNumber(state.PosYIn, pos[1], ctx + ".pos.y");
				CheckNumber(state.PosZIn, pos[2], ctx + ".pos.z");
				CheckNumber(state.VelX, vel[0], ctx + ".vel.x");
				CheckNumber(state.VelY, vel[1], ctx + ".vel.y");
				CheckNumber(state.VelZ, vel[2], ctx + ".vel.z");
			}
			Check(sampleIndex == samples.GetArrayLength(), id + ": sample count mismatch");
		}
		Check(count > 0, "missile_flight_cases.json has no cases");
	}

	static void TestMissileFuse(string root)
	{
		JsonElement data = Load(root, "missile_fuse_cases.json");
		int count = 0;
		foreach (JsonElement c in data.GetProperty("cases").EnumerateArray())
		{
			count++;
			string id = S(c, "id");
			JsonElement input = c.GetProperty("inputs");
			JsonElement expected = c.GetProperty("expected");

			AceMissileFuse fuse = new AceMissileFuse();
			fuse.Mode = S(input, "mode");
			fuse.PrimerSeconds = N(input, "primer_s");
			fuse.TimerSeconds = N(input, "timer_s");
			fuse.LifetimeSeconds = N(input, "lifetime_s");
			fuse.ActivationTime = N(input, "activation_s");
			fuse.DistanceInches = N(input, "distance_in");

			double radioDist = N(input, "radio_distance_in");
			if (radioDist < 0.0) radioDist = double.MaxValue;

			Check(fuse.IsArmed(N(input, "t")) == B(expected, "armed"), id + ".armed mismatch");
			bool detonate = fuse.ShouldDetonate(N(input, "t"), B(input, "impact"), radioDist, B(input, "optical_hit"),
				BOpt(input, "has_target", false), NOpt(input, "target_distance_in", 0.0),
				NOpt(input, "missile_z", 0.0), NOpt(input, "target_z", 0.0), BOpt(input, "ground_below", false));
			Check(detonate == B(expected, "detonate"), id + ".detonate expected " + B(expected, "detonate") + " got " + detonate);
		}
		Check(count > 0, "missile_fuse_cases.json has no cases");
	}

	/// <summary>Overshoot, Altitude and Plunging need several calls of state, so they are not fixture cases.</summary>
	static void TestMissileFuseModes()
	{
		var fuse = new AceMissileFuse { Mode = "Overshoot", PrimerSeconds = 0.0, DistanceInches = 2000.0 };
		Check(!fuse.ShouldDetonate(1.0, false, double.MaxValue, false, true, 3000.0, 0.0, 0.0, false), "overshoot far must not detonate");
		Check(!fuse.ShouldDetonate(1.1, false, double.MaxValue, false, true, 1500.0, 0.0, 0.0, false), "overshoot inside range must arm, not detonate");
		Check(fuse.OvershootArmed, "overshoot must arm under distance");
		Check(!fuse.ShouldDetonate(1.2, false, double.MaxValue, false, true, 1000.0, 0.0, 0.0, false), "overshoot closing must not detonate");
		Check(fuse.ShouldDetonate(1.3, false, double.MaxValue, false, true, 1200.0, 0.0, 0.0, false), "overshoot must detonate when range grows");

		var lost = new AceMissileFuse { Mode = "Overshoot", PrimerSeconds = 0.0, DistanceInches = 2000.0 };
		lost.ShouldDetonate(1.0, false, double.MaxValue, false, true, 1000.0, 0.0, 0.0, false);
		Check(lost.ShouldDetonate(1.1, false, double.MaxValue, false, false, 0.0, 0.0, 0.0, false), "overshoot must detonate when the target is lost after arming");

		var alt = new AceMissileFuse { Mode = "Altitude", PrimerSeconds = 0.0 };
		Check(!alt.ShouldDetonate(1.0, false, double.MaxValue, false, true, 0.0, 5000.0, 1000.0, false), "altitude above target must not detonate");
		Check(!alt.ShouldDetonate(1.1, false, double.MaxValue, false, true, 0.0, 2000.0, 1000.0, false), "altitude still above target must not detonate");
		Check(alt.ShouldDetonate(1.2, false, double.MaxValue, false, true, 0.0, 500.0, 1000.0, false), "altitude must detonate crossing down");

		var altUp = new AceMissileFuse { Mode = "Altitude", PrimerSeconds = 0.0 };
		Check(!altUp.ShouldDetonate(1.0, false, double.MaxValue, false, true, 0.0, 0.0, 1000.0, false), "altitude below target must not detonate");
		Check(altUp.ShouldDetonate(1.1, false, double.MaxValue, false, true, 0.0, 1500.0, 1000.0, false), "altitude must detonate crossing up from below");

		var noTarget = new AceMissileFuse { Mode = "Altitude", PrimerSeconds = 0.0 };
		Check(!noTarget.ShouldDetonate(1.0, false, double.MaxValue, false, false, 0.0, 5000.0, 1000.0, false), "altitude without target must not detonate");

		var plunge = new AceMissileFuse { Mode = "Plunging", PrimerSeconds = 0.0, PlungingDelaySeconds = 0.1 };
		Check(!plunge.ShouldDetonate(1.0, false, double.MaxValue, false, false, 0.0, 0.0, 0.0, false), "plunging without ground must not detonate");
		Check(!plunge.ShouldDetonate(1.05, false, double.MaxValue, false, false, 0.0, 0.0, 0.0, true), "plunging must wait for the delay");
		Check(plunge.ShouldDetonate(1.2, false, double.MaxValue, false, false, 0.0, 0.0, 0.0, true), "plunging must detonate after the delay");
		Check(plunge.PlungingFired, "plunging must flag a downward detonation");

		var plungeHit = new AceMissileFuse { Mode = "Plunging", PrimerSeconds = 0.0, PlungingDelaySeconds = 0.5 };
		Check(plungeHit.ShouldDetonate(1.0, true, double.MaxValue, false, false, 0.0, 0.0, 0.0, true), "plunging top impact must detonate on contact");
		Check(plungeHit.PlungingFired, "plunging top impact must send the jet down");
	}

	// ------------------------------------------------------------------ missile guidance

	static AceSeekerConfig MakeSeekerConfig(JsonElement cfg)
	{
		AceSeekerConfig config = new AceSeekerConfig();
		config.ViewConeDeg = N(cfg, "view_cone");
		config.SeekConeDeg = N(cfg, "seek_cone");
		config.HeatAboveAmbient = N(cfg, "heat_above");
		config.AmbientTempC = N(cfg, "ambient");
		config.SeekSensitivity = N(cfg, "seek_sensitivity");
		config.MinimumDistanceIn = N(cfg, "min_dist");
		config.MaximumDistanceIn = N(cfg, "max_dist");
		config.SeekReduction = N(cfg, "seek_reduction");
		config.HasIRCCM = B(cfg, "has_irccm");
		return config;
	}

	static void TestGuidanceSeeker(string root)
	{
		JsonElement data = Load(root, "missile_seeker_cases.json");
		int count = 0;
		foreach (JsonElement c in data.GetProperty("cases").EnumerateArray())
		{
			count++;
			string id = S(c, "id");
			JsonElement input = c.GetProperty("inputs");
			JsonElement expected = c.GetProperty("expected");

			AceSeekerConfig cfg = MakeSeekerConfig(input.GetProperty("config"));
			double[] mpos = A(input.GetProperty("missile_pos_in"));
			double[] fwd = A(input.GetProperty("missile_fwd"));
			double[] mvel = A(input.GetProperty("missile_vel_in"));

			List<AceSeekerCandidate> candidates = new List<AceSeekerCandidate>();
			foreach (JsonElement cand in input.GetProperty("candidates").EnumerateArray())
			{
				double[] pos = A(cand.GetProperty("pos_in"));
				double[] vel = A(cand.GetProperty("vel_in"));
				AceSeekerCandidate candidate = new AceSeekerCandidate();
				candidate.PosXIn = pos[0]; candidate.PosYIn = pos[1]; candidate.PosZIn = pos[2];
				candidate.VelXInPerSec = vel[0]; candidate.VelYInPerSec = vel[1]; candidate.VelZInPerSec = vel[2];
				candidate.HeatTempC = N(cand, "heat");
				candidates.Add(candidate);
			}
			List<AceSeekerFlare> flares = new List<AceSeekerFlare>();
			foreach (JsonElement flare in input.GetProperty("flares").EnumerateArray())
			{
				double[] pos = A(flare.GetProperty("pos_in"));
				AceSeekerFlare f = new AceSeekerFlare();
				f.PosXIn = pos[0]; f.PosYIn = pos[1]; f.PosZIn = pos[2];
				f.Thermal = N(flare, "thermal");
				flares.Add(f);
			}

			AceSeekerResult result = AceMissileSeeker.Evaluate(
				cfg,
				mpos[0], mpos[1], mpos[2],
				fwd[0], fwd[1], fwd[2],
				mvel[0], mvel[1], mvel[2],
				N(input, "missile_speed_mps"), N(input, "activation_age_s"),
				B(input, "has_target"), N(input, "offbore_pitch_deg"), N(input, "offbore_yaw_deg"),
				candidates.ToArray(), flares.ToArray());

			Check(result.Locked == B(expected, "locked"), id + ".locked expected " + B(expected, "locked") + " got " + result.Locked);
			Check(result.DecoyRejected == B(expected, "decoy_rejected"), id + ".decoy_rejected mismatch");
			Check(result.Dropped == B(expected, "dropped"), id + ".dropped mismatch");
			Check(result.TargetIndex == (int)N(expected, "target_index"), id + ".target_index expected " + (int)N(expected, "target_index") + " got " + result.TargetIndex);
			Check(result.FlareIndex == (int)N(expected, "flare_index"), id + ".flare_index expected " + (int)N(expected, "flare_index") + " got " + result.FlareIndex);
			Check(result.HasAim == B(expected, "has_aim"), id + ".has_aim mismatch");
			CheckNumber(result.TimeToGoS, N(expected, "ttime_s"), id + ".ttime_s");
			CheckNumber(result.Heat, N(expected, "heat"), id + ".heat");
			CheckNumber(result.Score, N(expected, "score"), id + ".score");
			double[] aim = A(expected.GetProperty("aim_in"));
			CheckNumber(result.AimXIn, aim[0], id + ".aim.x");
			CheckNumber(result.AimYIn, aim[1], id + ".aim.y");
			CheckNumber(result.AimZIn, aim[2], id + ".aim.z");
		}
		Check(count > 0, "missile_seeker_cases.json has no cases");
	}

	static void TestGuidanceSteering(string root)
	{
		JsonElement data = Load(root, "missile_steering_cases.json");
		int count = 0;
		foreach (JsonElement c in data.GetProperty("cases").EnumerateArray())
		{
			count++;
			string id = S(c, "id");
			JsonElement input = c.GetProperty("inputs");
			JsonElement expected = c.GetProperty("expected");
			double[] vel = A(input.GetProperty("vel_mps"));
			double[] tdir = A(input.GetProperty("target_dir"));
			double dt = N(input, "dt");
			double aoaRad = N(input, "angle_of_attack_deg") * Math.PI / 180.0;
			double speed = Math.Sqrt(vel[0] * vel[0] + vel[1] * vel[1] + vel[2] * vel[2]);

			double rateDeg = AceMissileSteering.AdjustedRateDegPerStep(
				N(input, "turn_rate"), N(input, "thruster_turn_rate"), speed, aoaRad, dt);
			CheckNumber(rateDeg, N(expected, "adjusted_rate_deg"), id + ".adjusted_rate_deg");

			AceMissileFlightState state = new AceMissileFlightState();
			state.VelX = vel[0];
			state.VelY = vel[1];
			state.VelZ = vel[2];
			AceMissileSteering.RotateVelocityToward(state, tdir[0], tdir[1], tdir[2], rateDeg * Math.PI / 180.0);

			double[] outVel = A(expected.GetProperty("vel_mps"));
			CheckNumber(state.VelX, outVel[0], id + ".vel.x");
			CheckNumber(state.VelY, outVel[1], id + ".vel.y");
			CheckNumber(state.VelZ, outVel[2], id + ".vel.z");
		}
		Check(count > 0, "missile_steering_cases.json has no cases");
	}

	// ------------------------------------------------------------------ explosive masses

	static void TestExplosiveMasses(string root)
	{
		JsonElement data = Load(root, "explosive_masses_cases.json");
		int count = 0;
		foreach (JsonElement c in data.GetProperty("cases").EnumerateArray())
		{
			count++;
			string id = S(c, "id");
			JsonElement input = c.GetProperty("inputs");
			JsonElement expected = c.GetProperty("expected");
			AceExplosiveMassResult result = AceExplosiveMasses.GetExplosiveMasses(
				N(input, "volume_cu_in"), N(input, "filler_fraction"));
			CheckNumber(result.FillerMassKg, N(expected, "filler_mass_kg"), id + ".filler_mass_kg");
			CheckNumber(result.FragMassKg, N(expected, "frag_mass_kg"), id + ".frag_mass_kg");
			CheckNumber(result.PhysMassKg, N(expected, "phys_mass_kg"), id + ".phys_mass_kg");
		}
		Check(count > 0, "explosive_masses_cases.json has no cases");
	}

	// ------------------------------------------------------------------ EW (RWR/ECM)

	static void TestEwRwr(string root)
	{
		JsonElement data = Load(root, "ew_cases.json");
		int count = 0;
		foreach (JsonElement c in data.GetProperty("rwr_cases").EnumerateArray())
		{
			count++;
			string id = S(c, "id");
			JsonElement input = c.GetProperty("inputs");
			double[] rcvPos = A(input.GetProperty("receiver_pos_in"));
			double[] rcvFwd = A(input.GetProperty("receiver_fwd"));

			List<AceRwrEmitter> emitters = new List<AceRwrEmitter>();
			foreach (JsonElement em in input.GetProperty("emitters").EnumerateArray())
			{
				double[] pos = A(em.GetProperty("pos_in"));
				double[] fwd = A(em.GetProperty("fwd"));
				AceRwrEmitter emitter = new AceRwrEmitter();
				emitter.PosXIn = pos[0]; emitter.PosYIn = pos[1]; emitter.PosZIn = pos[2];
				emitter.FwdX = fwd[0]; emitter.FwdY = fwd[1]; emitter.FwdZ = fwd[2];
				emitter.Kind = S(em, "kind");
				emitter.ConeDeg = N(em, "cone_deg");
				emitter.ScanYawDeg = N(em, "scan_yaw_deg");
				emitters.Add(emitter);
			}

			AceRwrDetection[] detections = AceRwrModel.Detect(
				rcvPos[0], rcvPos[1], rcvPos[2],
				rcvFwd[0], rcvFwd[1], rcvFwd[2],
				N(input, "receiver_cone_deg"), N(input, "range_in"),
				emitters.ToArray());

			JsonElement expectedDetections = c.GetProperty("expected").GetProperty("detections");
			Check(detections.Length == expectedDetections.GetArrayLength(),
				id + ".detection_count expected " + expectedDetections.GetArrayLength() + " got " + detections.Length);
			int n = Math.Min(detections.Length, expectedDetections.GetArrayLength());
			for (int i = 0; i < n; i++)
			{
				JsonElement exp = expectedDetections[i];
				string ctx = id + "/det" + i;
				Check(detections[i].Index == (int)N(exp, "index"), ctx + ".index mismatch");
				Check(detections[i].Level == (int)N(exp, "level"), ctx + ".level mismatch");
				CheckNumber(detections[i].BearingDeg, N(exp, "bearing_deg"), ctx + ".bearing_deg");
				CheckNumber(detections[i].PitchDeg, N(exp, "pitch_deg"), ctx + ".pitch_deg");
				CheckNumber(detections[i].RangeInches, N(exp, "range_in"), ctx + ".range_in");
			}
		}
		Check(count > 0, "ew_cases.json has no rwr cases");
	}

	static void TestEwJam(string root)
	{
		JsonElement data = Load(root, "ew_cases.json");
		int count = 0;
		foreach (JsonElement c in data.GetProperty("jam_cases").EnumerateArray())
		{
			count++;
			string id = S(c, "id");
			JsonElement input = c.GetProperty("inputs");
			JsonElement expected = c.GetProperty("expected");
			CheckNumber(AceEcmModel.JamStrength(N(input, "pitch_deg"), N(input, "yaw_deg")),
				N(expected, "strength"), id + ".strength");
		}
		Check(count > 0, "ew_cases.json has no jam cases");
	}

	// ------------------------------------------------------------------ sensors (IRST/sonar)

	static void TestSensorIrst(string root)
	{
		JsonElement data = Load(root, "sensor_cases.json");
		int count = 0;
		foreach (JsonElement c in data.GetProperty("irst_cases").EnumerateArray())
		{
			count++;
			string id = S(c, "id");
			JsonElement input = c.GetProperty("inputs");
			JsonElement cfgJson = input.GetProperty("config");

			AceIrstConfig cfg = new AceIrstConfig();
			cfg.ConeDeg = N(cfgJson, "cone");
			cfg.HeatAboveAmbient = N(cfgJson, "heat_above");
			cfg.AmbientTempC = N(cfgJson, "ambient");
			cfg.HeatRegionMul = N(cfgJson, "heat_region_mul");
			cfg.BaseOuterConeDeg = N(cfgJson, "base_outer_cone");
			cfg.SweetSpotDeg = N(cfgJson, "sweet_spot");

			double[] spos = A(input.GetProperty("sensor_pos_in"));
			double[] sfwd = A(input.GetProperty("sensor_fwd"));
			List<AceIrstCandidate> candidates = new List<AceIrstCandidate>();
			foreach (JsonElement cand in input.GetProperty("candidates").EnumerateArray())
			{
				double[] pos = A(cand.GetProperty("pos_in"));
				AceIrstCandidate candidate = new AceIrstCandidate();
				candidate.PosXIn = pos[0]; candidate.PosYIn = pos[1]; candidate.PosZIn = pos[2];
				candidate.HeatTempC = N(cand, "heat");
				candidate.LosClear = B(cand, "los_clear");
				candidates.Add(candidate);
			}

			AceIrstDetection[] results = AceIrstModel.Detect(cfg, spos[0], spos[1], spos[2], sfwd[0], sfwd[1], sfwd[2], candidates.ToArray());
			JsonElement expectedResults = c.GetProperty("expected").GetProperty("results");
			Check(results.Length == expectedResults.GetArrayLength(), id + ".result_count mismatch");
			int n = Math.Min(results.Length, expectedResults.GetArrayLength());
			for (int i = 0; i < n; i++)
			{
				JsonElement exp = expectedResults[i];
				string ctx = id + "/r" + i;
				Check(results[i].Index == (int)N(exp, "index"), ctx + ".index mismatch");
				Check(results[i].Detected == B(exp, "detected"), ctx + ".detected expected " + B(exp, "detected") + " got " + results[i].Detected);
				Check(results[i].SweetSpot == B(exp, "sweet"), ctx + ".sweet mismatch");
				CheckNumber(results[i].EffHeat, N(exp, "eff_heat"), ctx + ".eff_heat");
				CheckNumber(results[i].AngleDeg, N(exp, "angle_deg"), ctx + ".angle_deg");
			}
		}
		Check(count > 0, "sensor_cases.json has no irst cases");
	}

	static void TestSensorSonar(string root)
	{
		JsonElement data = Load(root, "sensor_cases.json");
		int count = 0;
		foreach (JsonElement c in data.GetProperty("sonar_cases").EnumerateArray())
		{
			count++;
			string id = S(c, "id");
			JsonElement input = c.GetProperty("inputs");
			JsonElement expected = c.GetProperty("expected");

			if (input.TryGetProperty("power_scale", out _) && input.TryGetProperty("beam_width_deg", out _) && input.TryGetProperty("max_angle_deg", out _))
			{
				double range = AceSonarModel.MaximumDistanceInches(
					N(input, "power_scale"), N(input, "beam_width_deg"), N(input, "max_angle_deg"));
				CheckNumber(range, N(expected, "max_range_in"), id + ".max_range_in");
			}
			if (input.TryGetProperty("target_yaw_deg", out _))
			{
				bool inCone = AceSonarModel.InCone(N(input, "target_yaw_deg"), N(input, "beam_yaw_deg"), N(input, "beam_width_deg"));
				Check(inCone == B(expected, "in_cone"), id + ".in_cone mismatch");
			}
			if (input.TryGetProperty("source_noise", out _))
			{
				double dist = N(input, "dist_in");
				CheckNumber(AceSonarModel.NoiseAtRange(N(input, "source_noise"), dist), N(expected, "noise_now"), id + ".noise_now");
				Check(AceSonarModel.PassiveAudible(N(input, "source_noise"), dist, N(input, "power_scale")) == B(expected, "audible"),
					id + ".audible mismatch");
			}
		}
		Check(count > 0, "sensor_cases.json has no sonar cases");

		// NormalizeAngle wrap sanity via InCone edge behavior is covered by cone_wrap case.
		CheckNumber(AceSonarModel.NormalizeAngleDeg(-179.0), -179.0, "normalize -179");
		CheckNumber(AceSonarModel.NormalizeAngleDeg(181.0), -179.0, "normalize 181 -> -179");
	}
	// ------------------------------------------------------------------ projectile flight

	static void TestProjectileFlight(string root)
	{
		JsonElement data = Load(root, "projectile_flight_cases.json");
		int count = 0;
		foreach (JsonElement c in data.GetProperty("cases").EnumerateArray())
		{
			count++;
			string id = S(c, "id");
			JsonElement input = c.GetProperty("inputs");
			double[] pos = A(input.GetProperty("init_pos_in"));
			double[] vel = A(input.GetProperty("init_vel_in"));
			double dt = N(input, "dt");
			int steps = (int)N(input, "steps");
			int sampleEvery = (int)N(input, "sample_every");
			double dragCoef = N(input, "drag_coef");
			double gravity = N(input, "gravity_in_s2");

			AceProjectileFlightState state = new AceProjectileFlightState();
			state.PosXIn = pos[0]; state.PosYIn = pos[1]; state.PosZIn = pos[2];
			state.VelXInPerSec = vel[0]; state.VelYInPerSec = vel[1]; state.VelZInPerSec = vel[2];

			int sampleIndex = 0;
			JsonElement samples = c.GetProperty("expected").GetProperty("samples");
			for (int step = 1; step <= steps; step++)
			{
				state.Step(dt, dragCoef, gravity);
				if (step % sampleEvery != 0 && step != steps) continue;
				JsonElement sample = samples[sampleIndex];
				sampleIndex++;
				string ctx = id + "/sample" + sampleIndex;
				CheckNumber(state.Time, N(sample, "t"), ctx + ".t");
				double[] spos = A(sample.GetProperty("pos_in"));
				double[] svel = A(sample.GetProperty("vel_in"));
				CheckNumber(state.PosXIn, spos[0], ctx + ".pos.x");
				CheckNumber(state.PosYIn, spos[1], ctx + ".pos.y");
				CheckNumber(state.PosZIn, spos[2], ctx + ".pos.z");
				CheckNumber(state.VelXInPerSec, svel[0], ctx + ".vel.x");
				CheckNumber(state.VelYInPerSec, svel[1], ctx + ".vel.y");
				CheckNumber(state.VelZInPerSec, svel[2], ctx + ".vel.z");
			}
			Check(sampleIndex == samples.GetArrayLength(), id + ": sample count mismatch");
		}
		Check(count > 0, "projectile_flight_cases.json has no cases");
	}

	// ------------------------------------------------------------------ internal damage / cookoff

	static void TestInternalDamage(string root)
	{
		JsonElement data = Load(root, "internal_damage_cases.json");
		int count = 0;
		foreach (JsonElement c in data.GetProperty("damage_cases").EnumerateArray())
		{
			count++;
			string id = S(c, "id");
			JsonElement input = c.GetProperty("inputs");
			JsonElement expected = c.GetProperty("expected");

			AceInternalSnapshot snapshot = new AceInternalSnapshot();
			snapshot.Health = N(input, "health");
			snapshot.MaxHealth = N(input, "max_health");
			snapshot.DamageMultiplier = N(input, "damage_multiplier");

			AceInternalDamageResult result = AceInternalDamageModel.Apply(
				snapshot, N(input, "pen_energy"), N(input, "pen_area"), N(input, "angle_deg"));

			CheckNumber(result.Damage, N(expected, "damage"), id + ".damage");
			CheckNumber(result.HealthAfter, N(expected, "health_after"), id + ".health_after");
			Check(result.Destroyed == B(expected, "destroyed"), id + ".destroyed mismatch");
			CheckNumber(result.DamageFrac, N(expected, "damage_frac"), id + ".damage_frac");
		}
		Check(count > 0, "internal_damage_cases.json has no damage cases");
	}

	static void TestAmmoCookoff(string root)
	{
		JsonElement data = Load(root, "internal_damage_cases.json");
		int count = 0;
		foreach (JsonElement c in data.GetProperty("cookoff_cases").EnumerateArray())
		{
			count++;
			string id = S(c, "id");
			JsonElement input = c.GetProperty("inputs");
			JsonElement expected = c.GetProperty("expected");

			AceAmmoCookoffConfig cfg = AceInternalDamageModel.ComputeCookoffConfig(
				N(input, "round_volume"), (int)N(input, "ammo_count"), (int)N(input, "capacity"),
				N(input, "severity"), B(input, "is_machine_gun"), B(input, "is_missile"));

			CheckNumber(cfg.SizeFactor, N(expected, "size_factor"), id + ".size_factor");
			CheckNumber(cfg.DurationS, N(expected, "duration_s"), id + ".duration_s");
			CheckNumber(cfg.BaseDelayS, N(expected, "base_delay_s"), id + ".base_delay_s");
			CheckNumber(cfg.MinDelayS, N(expected, "min_delay_s"), id + ".min_delay_s");
			Check(cfg.MaxRounds == (int)N(expected, "max_rounds"), id + ".max_rounds expected " + (int)N(expected, "max_rounds") + " got " + cfg.MaxRounds);
			Check(cfg.MinRounds == (int)N(expected, "min_rounds"), id + ".min_rounds expected " + (int)N(expected, "min_rounds") + " got " + cfg.MinRounds);
		}
		Check(count > 0, "internal_damage_cases.json has no cookoff cases");
	}

	// ------------------------------------------------------------------ cookoff schedule / burn

	static void TestCookoffSchedule(string root)
	{
		JsonElement data = Load(root, "cookoff_schedule_cases.json");
		int count = 0;
		foreach (JsonElement c in data.GetProperty("schedule_cases").EnumerateArray())
		{
			count++;
			string id = S(c, "id");
			JsonElement input = c.GetProperty("inputs");
			JsonElement expected = c.GetProperty("expected");

			AceAmmoCookoffConfig cfg = new AceAmmoCookoffConfig();
			cfg.DurationS = N(input, "duration_s");
			cfg.BaseDelayS = N(input, "base_delay_s");
			cfg.MinDelayS = N(input, "min_delay_s");

			AceCookoffSchedule schedule = AceCookoffScheduleModel.ComputeSchedule(
				cfg, (int)N(input, "pop_count"), N(input, "duration_jitter"));

			Check(schedule.PopCount == (int)N(expected, "pop_count"), id + ".pop_count mismatch");
			CheckNumber(schedule.DurationS, N(expected, "duration_s"), id + ".duration_s");
			double[] expectedDelays = A(expected.GetProperty("delays"));
			Check(schedule.Delays.Length == expectedDelays.Length, id + ".delays length mismatch");
			int n = Math.Min(schedule.Delays.Length, expectedDelays.Length);
			for (int i = 0; i < n; i++)
				CheckNumber(schedule.Delays[i], expectedDelays[i], id + ".delays[" + i + "]");
		}
		Check(count > 0, "cookoff_schedule_cases.json has no schedule cases");

		foreach (JsonElement c in data.GetProperty("burn_cases").EnumerateArray())
		{
			count++;
			string id = S(c, "id");
			JsonElement input = c.GetProperty("inputs");
			JsonElement expected = c.GetProperty("expected");
			CheckNumber(
				AceCookoffScheduleModel.BurnTickDamage(N(input, "rate_per_sec"), N(input, "intensity"), N(input, "dt")),
				N(expected, "damage"), id + ".damage");
		}
	}

	// ------------------------------------------------------------------ spall and HE metrics

	static void TestSpall(string root)
	{
		JsonElement data = Load(root, "spall_cases.json");
		AceArmorMaterialRegistry registry = AceArmorMaterialDatabase.Registry;
		int count = 0;

		foreach (JsonElement c in data.GetProperty("cases").EnumerateArray())
		{
			count++;
			string id = S(c, "id");
			JsonElement input = c.GetProperty("inputs");
			JsonElement expected = c.GetProperty("expected");
			AceArmorMaterial material = registry.Get(S(input, "material"));

			AceDamageSpallResult result = AceDamageSpallMath.Compute(
				material, N(input, "spent_kinetic"), N(input, "caliber_cm"), B(input, "spalling"),
				N(input, "spall_mult"), N(input, "ke_to_spall"));

			Check(result.Enabled == B(expected, "enabled"), id + ".enabled expected " + B(expected, "enabled") + " got " + result.Enabled);
			if (!B(expected, "enabled"))
			{
				Check(!result.HasSpall && result.Count == 0, id + ".disabled should have no spall");
				continue;
			}

			if (expected.TryGetProperty("no_effect", out _))
			{
				Check(result.Count == 0, id + ".count expected 0 got " + result.Count);
				Check(!result.HasSpall, id + ".no_effect should have HasSpall=false");
				continue;
			}

			CheckNumber(result.Count, N(expected, "count"), id + ".count");
			CheckNumber(result.TotalWeight, N(expected, "total_weight"), id + ".total_weight");
			CheckNumber(result.SpallWeight, N(expected, "spall_weight"), id + ".spall_weight");
			CheckNumber(result.SpallVelocity, N(expected, "spall_velocity"), id + ".spall_velocity");
			CheckNumber(result.SpallArea, N(expected, "spall_area"), id + ".spall_area");
			CheckNumber(result.Energy.Kinetic, N(expected, "spall_energy_kinetic"), id + ".spall_energy_kinetic");
			CheckNumber(result.Energy.Momentum, N(expected, "spall_energy_momentum"), id + ".spall_energy_momentum");
			CheckNumber(result.Energy.Penetration, N(expected, "spall_energy_penetration"), id + ".spall_energy_penetration");
			Check(result.HasSpall, id + ".has_spall");
		}
		Check(count > 0, "spall_cases.json has no cases");
	}

	static void TestHeMetrics(string root)
	{
		JsonElement data = Load(root, "he_metrics_cases.json");
		int count = 0;
		foreach (JsonElement c in data.GetProperty("cases").EnumerateArray())
		{
			count++;
			string id = S(c, "id");
			JsonElement input = c.GetProperty("inputs");
			JsonElement expected = c.GetProperty("expected");
			AceDamageHeMetrics metrics = AceDamageHeMath.ComputeInitialMetrics(N(input, "filler_mass_kg"), N(input, "frag_mass_kg"));
			CheckNumber(metrics.RadiusSourceUnits, N(expected, "radius_source_units"), id + ".radius_source_units");
			CheckNumber(metrics.PowerKj, N(expected, "power_kj"), id + ".power_kj");
			CheckNumber(metrics.Amp, N(expected, "amp"), id + ".amp");
			CheckNumber(metrics.Fragments, N(expected, "fragments"), id + ".fragments");
			CheckNumber(metrics.FragWeightKg, N(expected, "frag_weight_kg"), id + ".frag_weight_kg");
			CheckNumber(metrics.FragVelocity, N(expected, "frag_velocity"), id + ".frag_velocity");
			CheckNumber(metrics.FragArea, N(expected, "frag_area"), id + ".frag_area");
		}
		Check(count > 0, "he_metrics_cases.json has no cases");
	}

	// ACE_SquishyDamage golden cases (sv_acfbase.lua) plus the player HE target
	// area helper. The port passes bodyArmorMm = 0 and lets stock Player.OnDamage
	// subtract flat Player.Armour; the fixture target is a non-player squishy for
	// exactly that reason.
	static void TestSquishyPlayer(string root)
	{
		JsonElement data = Load(root, "squishy_cases.json");
		int count = 0;
		foreach (JsonElement c in data.GetProperty("cases").EnumerateArray())
		{
			count++;
			string id = S(c, "id");
			JsonElement input = c.GetProperty("inputs");
			JsonElement expected = c.GetProperty("expected");
			JsonElement energyElement = input.GetProperty("energy");
			AceDamageKineticEnergy energy = new AceDamageKineticEnergy(
				N(energyElement, "kinetic"), N(energyElement, "momentum"), N(energyElement, "penetration"));
			AceDamageSquishyResult result = AceDamageSquishy.Compute(
				energy, N(input, "fr_area_cm2"), (int)N(input, "region"), N(input, "mass_kg"), N(input, "max_health"), 0.0);
			CheckNumber(result.Damage, N(expected, "damage"), id + ".damage");
			CheckNumber(result.DummyArmorMm, N(expected, "dummy_armor_mm"), id + ".dummy_armor_mm");
			Check(result.PenetrationFraction >= 0.0 && result.PenetrationFraction <= 1.0, id + ".fraction in [0,1]");
			CheckNumber(result.EnergyAbsorbedKj, result.PenetrationFraction * energy.Kinetic, id + ".absorbed = fraction * kinetic");
			Check(result.FleshThicknessMm > 0.0, id + ".flesh thickness > 0");
		}
		Check(count > 0, "squishy_cases.json has no cases");

		// Player HE target area: ACE_Activate OBB face sum for the controller's
		// capsule width (2*16in) and standing/ducked heights (72/36in).
		CheckNumber(AceDamageSquishy.BoxFaceAreaCm2(32.0, 32.0, 72.0), 36326.4, "player standing area cm2");
		CheckNumber(AceDamageSquishy.BoxFaceAreaCm2(32.0, 32.0, 36.0), 21465.6, "player ducked area cm2");
		Check(AceDamageSquishy.BoxFaceAreaCm2(0.0, 32.0, 72.0) == 0.0, "zero width area");
		Check(AceDamageSquishy.Compute(null, 10.0, 0, 90.0, 100.0, 0.0).Damage == 0.0, "null energy is zero damage");
	}
}
