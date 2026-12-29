// Standalone test runner for the ACE mobility foundation models.
// Compiles the exact .csx script files (see AceMobilityTests.csproj), loads the
// LuaJIT-generated engine fixtures, and compares the C# port with the Lua reference.
using System;
using System.IO;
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
		JsonElement engineDefs = Load(root, "engine_defs.json");
		int expectedEngineCount = engineDefs.GetProperty("count").GetInt32();
		Console.WriteLine("ACE mobility foundation tests");
		Console.WriteLine("fixtures: " + root);
		Console.WriteLine();

		Run("engine_curve", () => TestEngineCurve(root));
		Run("engine_performance", () => TestEnginePerformance(root));
		Run("engine_step", () => TestEngineStep(root));
		Run("engine_database", () => TestEngineDatabase(expectedEngineCount));
		Run("fuel_tank", TestFuelTank);
		Run("gearbox_ratio", () => TestGearboxRatio(root));
		Run("gearbox_shift", () => TestGearboxShift(root));
		Run("gearbox_torque", () => TestGearboxTorque(root));
		Run("gearbox_steer", () => TestGearboxSteer(root));
		Run("gearbox_total", () => TestGearboxTotal(root));
		Run("mobility_graph", TestMobilityGraph);
		Run("fuel_tank_sizes", () => TestFuelTankSizes(root));
		Run("gearbox_database", () => TestGearboxDatabase(root));
		Run("gearbox_tune", TestGearboxTune);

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
		return Math.Abs(actual - expected) <= 1e-9 * Math.Max(1.0, Math.Max(Math.Abs(actual), Math.Abs(expected)));
	}

	static void CheckNumber(double actual, double expected, string context)
	{
		_checks++;
		if (Approx(actual, expected)) return;
		_failures++;
		Fail(context + ": expected " + expected.ToString("R") + " got " + actual.ToString("R"));
	}

	// ------------------------------------------------------------------ fixtures

	static JsonElement Load(string root, string name)
	{
		string path = Path.Combine(root, name);
		if (!File.Exists(path)) throw new FileNotFoundException("fixture missing: " + path);
		using (JsonDocument document = JsonDocument.Parse(File.ReadAllText(path)))
		{
			return document.RootElement.Clone();
		}
	}

	static double N(JsonElement element, string name) => element.GetProperty(name).GetDouble();

	static string S(JsonElement element, string name) => element.GetProperty(name).GetString();

	static double NOpt(JsonElement element, string name, double fallback)
	{
		return element.TryGetProperty(name, out JsonElement value) ? value.GetDouble() : fallback;
	}

	static double[] A(JsonElement element)
	{
		double[] values = new double[element.GetArrayLength()];
		int index = 0;
		foreach (JsonElement item in element.EnumerateArray())
		{
			values[index++] = item.GetDouble();
		}
		return values;
	}

	// ------------------------------------------------------------------ tests

	static void TestEngineCurve(string root)
	{
		JsonElement data = Load(root, "engine_cases.json");
		double[] points = A(data.GetProperty("curve_points"));
		int count = 0;
		foreach (JsonElement c in data.GetProperty("curve_cases").EnumerateArray())
		{
			count++;
			double pos = N(c, "pos");
			double expected = N(c, "expected");
			CheckNumber(AceEngineMath.CalcCurve(points, pos), expected, "curve pos=" + pos.ToString("R"));
		}
		Check(count > 0, "engine_cases.json has no curve cases");
	}

	static void TestEnginePerformance(string root)
	{
		JsonElement data = Load(root, "engine_cases.json");
		int count = 0;
		foreach (JsonElement c in data.GetProperty("performance_cases").EnumerateArray())
		{
			count++;
			string id = S(c, "id");
			double[] curve = A(c.GetProperty("curve"));
			AceEnginePerformance perf = AceEngineMath.CalcPerformance(curve, N(c, "max_torque"), N(c, "idle_rpm"), N(c, "redline_rpm"));
			JsonElement expected = c.GetProperty("expected");
			CheckNumber(perf.PeakTorqueRpm, N(expected, "peak_tq_rpm"), id + ".peak_tq_rpm");
			CheckNumber(perf.PeakPowerKw, N(expected, "peak_power_kw"), id + ".peak_power_kw");
			CheckNumber(perf.PeakPowerRpm, N(expected, "peak_power_rpm"), id + ".peak_power_rpm");
			CheckNumber(perf.PowerbandMinRpm, N(expected, "powerband_min_rpm"), id + ".powerband_min_rpm");
			CheckNumber(perf.PowerbandMaxRpm, N(expected, "powerband_max_rpm"), id + ".powerband_max_rpm");
		}
		Check(count > 0, "engine_cases.json has no performance cases");
	}

	static void TestEngineStep(string root)
	{
		JsonElement data = Load(root, "engine_cases.json");
		int count = 0;
		foreach (JsonElement c in data.GetProperty("step_cases").EnumerateArray())
		{
			count++;
			string fullId = S(c, "id");
			string engineId = fullId.Split('/')[0];
			AceEngineSpec spec = AceEngineDatabase.Find(engineId);
			Check(spec != null, fullId + ": engine '" + engineId + "' missing from AceEngineDatabase");
			if (spec == null) continue;

			AceEnginePerformance perf = AceEngineMath.CalcPerformance(spec.TorqueCurve, spec.TorqueNm, spec.IdleRpm, spec.LimitRpm);
			var state = new AceEngineState();
			state.FlywheelRpm = N(c, "start_rpm");
			state.Throttle = N(c, "throttle");
			double dt = N(c, "dt");
			double density = N(c, "density");
			int steps = c.GetProperty("steps").GetInt32();
			for (int i = 0; i < steps; i++)
				AceEngineMath.Step(spec, perf, state, dt, true, density, NOpt(c, "load", 0.0));

			JsonElement expected = c.GetProperty("expected");
			CheckNumber(state.FlywheelRpm, N(expected, "rpm"), fullId + ".rpm");
			CheckNumber(state.TorqueNm, N(expected, "last_torque"), fullId + ".last_torque");
			CheckNumber(state.FuelUsedL, N(expected, "fuel_l"), fullId + ".fuel_l");
			Check(state.HasFuel, fullId + ".HasFuel should be true");
		}
		Check(count > 0, "engine_cases.json has no step cases");
	}

	static void TestEngineDatabase(int expectedCount)
	{
		Check(AceEngineDatabase.Engines.Length == expectedCount, "engine database should have " + expectedCount + " engines");
		Check(AceEngineDatabase.Find("1.4-B4") != null, "1.4-B4 missing");
		Check(AceEngineDatabase.Find("2.4-B4") != null, "2.4-B4 missing");
		Check(AceEngineDatabase.Find("nope") == null, "unknown engine should not resolve");
		AceEngineSpec spec = AceEngineDatabase.Find("2.4-B4");
		if (spec != null) Check(spec.TorqueCurve.Length == 8, "diesel curve should have 8 points");

		// Asset fields the runtime needs (models/sounds/categories from the GMod defs).
		int models = 0;
		int sounds = 0;
		int categories = 0;
		foreach (AceEngineSpec engine in AceEngineDatabase.Engines)
		{
			if (!string.IsNullOrEmpty(engine.Model) && engine.Model.StartsWith("models/")) models++;
			if (!string.IsNullOrEmpty(engine.Sound) && engine.Sound.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)) sounds++;
			if (!string.IsNullOrEmpty(engine.Category)) categories++;
		}
		Check(models == expectedCount, "every engine should carry a Source model path, got " + models + "/" + expectedCount);
		Check(sounds == expectedCount, "every engine should carry a Source sound path, got " + sounds + "/" + expectedCount);
		Check(categories == expectedCount, "every engine should carry a category, got " + categories + "/" + expectedCount);
		int trans = 0;
		foreach (AceEngineSpec engine in AceEngineDatabase.Engines) if (engine.IsTrans) trans++;
		Check(trans == 6, "expected 6 transaxial (istrans) engines, got " + trans);
		AceEngineSpec b4 = AceEngineDatabase.Find("1.4-B4");
		if (b4 != null)
		{
			Check(b4.Category == "B4", "1.4-B4 category should be B4, got '" + b4.Category + "'");
			Check(b4.Model == "models/engines/b4small.mdl", "1.4-B4 model, got '" + b4.Model + "'");
			Check(b4.Sound == "acf_engines/b4_petrolsmall.wav", "1.4-B4 sound, got '" + b4.Sound + "'");
			Check(!b4.IsTrans, "1.4-B4 is not a transaxial engine");
			CheckNumber(b4.SoundPitch, 100.0, "1.4-B4 default sound pitch");
		}

		// Raw ACE damaged-engine torque curve + loop sound formulas.
		CheckNumber(AceEngineMath.DamageTorqueMultiplier("GenericPetrol", 1.0), 1.0, "full-health petrol torque multiplier");
		CheckNumber(AceEngineMath.DamageTorqueMultiplier("GenericPetrol", 0.0), 0.25, "zero-health petrol torque multiplier");
		CheckNumber(AceEngineMath.DamageTorqueMultiplier("GenericDiesel", 0.0), 0.35, "zero-health diesel torque multiplier");
		CheckNumber(AceEngineMath.DamageTorqueMultiplier("GenericPetrol", 0.75), 0.625, "75%-health petrol torque multiplier");
		CheckNumber(AceEngineMath.DamageTorqueMultiplier("GenericPetrol", 0.5), 0.25, "half-health petrol torque multiplier clamps at torque scale");
		CheckNumber(AceEngineMath.DamageTorqueMultiplier("GenericPetrol", -4.0), 0.25, "negative health clamps to torque scale");
		CheckNumber(AceEngineMath.DamageTorqueMultiplier("GenericPetrol", 9.0), 1.0, "over-full health clamps to 1");
		CheckNumber(AceEngineMath.TorqueScale("Turbine"), 0.2, "turbine torque scale");
		CheckNumber(AceEngineMath.SoundPitchValue(600.0, 100.0), 32.0, "engine pitch at 600 rpm");
		CheckNumber(AceEngineMath.SoundPitchValue(4500.0, 100.0), 110.0, "engine pitch at 4500 rpm");
		CheckNumber(AceEngineMath.SoundPitchValue(4500.0, 200.0), 200.0, "engine pitch with 200% sample pitch");
		CheckNumber(AceEngineMath.SoundPitchValue(60000.0, 100.0), 255.0, "engine pitch caps at 255");
		CheckNumber(AceEngineMath.SoundVolume(0.0, 4500.0, 0.0), 0.25, "idle volume");
		CheckNumber(AceEngineMath.SoundVolume(4500.0, 4500.0, 1.0), 0.25 + 1.0 / 1.5, "full throttle redline volume");
		CheckNumber(AceEngineMath.SoundVolume(2250.0, 4500.0, 1.0), 0.25 + (0.1 + 0.9 * 0.3535533905932738) / 1.5, "mid-rpm full throttle volume");
	}

	static void TestFuelTank()
	{
		CheckNumber(AceFuelMath.Density("Petrol"), 0.745, "petrol density");
		CheckNumber(AceFuelMath.Density("Diesel"), 0.832, "diesel density");
		CheckNumber(AceFuelMath.Density("Electric"), 1.35, "electric density");
		CheckNumber(AceFuelMath.Density("Multifuel"), 0.832, "multifuel density");
		CheckNumber(AceFuelMath.Density("Unobtainium"), 0.745, "unknown fuel density");

		var spec = new AceFuelTankSpec { FuelType = "Petrol", CapacityL = 100.0, EmptyMassKg = 10.0 };
		var state = new AceFuelTankState { FuelL = 50.0 };
		CheckNumber(AceFuelMath.TotalMassKg(spec, state), 47.25, "tank mass with 50L petrol");
		Check(AceFuelMath.HasFuel(state), "tank with fuel should feed an engine");
		CheckNumber(AceFuelMath.Fraction(spec, state), 0.5, "fuel fraction");

		CheckNumber(AceFuelMath.Consume(state, 20.0), 20.0, "consume 20L");
		CheckNumber(state.FuelL, 30.0, "fuel after 20L");
		CheckNumber(AceFuelMath.Consume(state, 100.0), 30.0, "consume clamps to what is left");
		CheckNumber(state.FuelL, 0.0, "tank empty");
		Check(!AceFuelMath.HasFuel(state), "empty tank should not feed an engine");

		state.Active = false;
		state.FuelL = 10.0;
		Check(!AceFuelMath.HasFuel(state), "inactive tank should not feed an engine");
	}

	static void TestGearboxRatio(string root)
	{
		JsonElement data = Load(root, "engine_cases.json");
		int count = 0;
		foreach (JsonElement c in data.GetProperty("gearbox_ratio_cases").EnumerateArray())
		{
			count++;
			var spec = new AceGearboxSpec();
			spec.Cvt = c.GetProperty("cvt").GetBoolean();
			spec.FinalDrive = N(c, "final");
			spec.ForwardRatios = A(c.GetProperty("ratios"));
			spec.ReverseRatio = N(c, "reverse_ratio");
			spec.NeutralRatio = N(c, "neutral_ratio");
			var state = new AceGearboxState();
			state.Gear = c.GetProperty("gear").GetInt32();
			state.CvtRatio = N(c, "cvt_ratio");
			state.Reverse = c.GetProperty("reverse").GetBoolean();
			double ratio = AceGearboxMath.UpdateRatio(spec, state, N(c, "input_rpm"), N(c, "target_min"), N(c, "target_max"));
			string id = "ratio gear=" + state.Gear + " cvt=" + spec.Cvt;
			CheckNumber(ratio, N(c, "expected_ratio"), id + ".ratio");
			CheckNumber(state.CvtRatio, N(c, "expected_cvt_ratio"), id + ".cvt_ratio");
		}
		Check(count > 0, "no gearbox ratio cases");
	}

	static void TestGearboxShift(string root)
	{
		JsonElement data = Load(root, "engine_cases.json");
		int count = 0;
		foreach (JsonElement c in data.GetProperty("gearbox_shift_cases").EnumerateArray())
		{
			count++;
			var spec = new AceGearboxSpec();
			spec.Automatic = true;
			spec.Gears = 4;
			var state = new AceGearboxState();
			state.Gear = c.GetProperty("gear").GetInt32();
			state.ShiftPoints = A(c.GetProperty("shift_points"));
			state.ShiftScale = N(c, "shift_scale");
			state.Hold = c.GetProperty("hold").GetBoolean();
			double speed = N(c, "speed");
			int gear = AceGearboxMath.AutoShift(spec, state, speed);
			Check(gear == c.GetProperty("expected_gear").GetInt32(), $"shift from {state.Gear} at {speed}: expected {c.GetProperty("expected_gear").GetInt32()} got {gear}");
		}
		Check(count > 0, "no gearbox shift cases");
	}

	static void TestGearboxTorque(string root)
	{
		JsonElement data = Load(root, "engine_cases.json");
		int count = 0;
		foreach (JsonElement c in data.GetProperty("gearbox_torque_cases").EnumerateArray())
		{
			count++;
			double torque = AceGearboxMath.RequestTorque(N(c, "input_rpm"), N(c, "wheel_rpm"), N(c, "inertia"), N(c, "clutch"), N(c, "gear_ratio"));
			CheckNumber(torque, N(c, "expected"), "torque in=" + N(c, "input_rpm") + " wheel=" + N(c, "wheel_rpm"));
		}
		Check(count > 0, "no gearbox torque cases");
	}

	static void TestGearboxSteer(string root)
	{
		JsonElement data = Load(root, "engine_cases.json");
		int count = 0;
		foreach (JsonElement c in data.GetProperty("gearbox_steer_cases").EnumerateArray())
		{
			count++;
			var spec = new AceGearboxSpec();
			spec.MaxTorqueNm = N(c, "max_torque");
			double torque = AceGearboxMath.SteerTorque(spec, N(c, "steer_rate"), N(c, "input_rpm"), N(c, "wheel_rpm"),
				N(c, "inertia"), N(c, "clutch"), N(c, "gear_ratio"), c.GetProperty("side").GetInt32());
			CheckNumber(torque, N(c, "expected"), "steer side=" + c.GetProperty("side").GetInt32());
		}
		Check(count > 0, "no gearbox steer cases");
	}

	static void TestGearboxTotal(string root)
	{
		JsonElement data = Load(root, "engine_cases.json");
		int count = 0;
		foreach (JsonElement c in data.GetProperty("gearbox_total_cases").EnumerateArray())
		{
			count++;
			double total = AceGearboxMath.TotalRequest(A(c.GetProperty("requests")), N(c, "max_torque"));
			CheckNumber(total, N(c, "expected"), "total request");
		}
		Check(count > 0, "no gearbox total cases");
	}

	static AceMobilityNode Node(string id, string kind, double mass, string parent = null)
	{
		var node = new AceMobilityNode();
		node.Id = id;
		node.Kind = kind;
		node.MassKg = mass;
		node.ParentId = parent ?? "";
		return node;
	}

	static void TestMobilityGraph()
	{
		var graph = new AceMobilityGraph();
		AceMobilityNode engine = Node("E", "engine", 500);
		engine.ConstraintLinks.Add("H");
		engine.ConstraintLinks.Add("G");
		engine.DriveLinks.Add("G");
		graph.Add(engine);

		AceMobilityNode hull = Node("H", "prop", 1000);
		hull.ConstraintLinks.Add("E");
		hull.ConstraintLinks.Add("W1");
		graph.Add(hull);

		AceMobilityNode gearbox = Node("G", "gearbox", 100);
		gearbox.DriveLinks.Add("W1");
		gearbox.DriveLinks.Add("W2");
		graph.Add(gearbox);

		AceMobilityNode wheel1 = Node("W1", "wheel", 50);
		wheel1.ConstraintLinks.Add("H");
		graph.Add(wheel1);

		AceMobilityNode wheel2 = Node("W2", "wheel", 50);
		wheel2.ConstraintLinks.Add("P");
		graph.Add(wheel2);

		graph.Add(Node("P", "prop", 200));
		graph.Add(Node("C", "prop", 150, "P"));
		graph.Add(Node("D", "prop", 25, "C"));

		System.Collections.Generic.List<string> phys = AceMobilityGraphMath.AllPhysicalConstraints(graph, "E");
		Check(phys.Count == 4, "physical constraints count " + phys.Count + ", expected 4");
		Check(phys.Contains("E") && phys.Contains("H") && phys.Contains("G") && phys.Contains("W1"), "physical constraints set wrong");

		System.Collections.Generic.List<string> wheels = AceMobilityGraphMath.LinkedWheels(graph, "E");
		Check(wheels.Count == 2 && wheels.Contains("W1") && wheels.Contains("W2"), "linked wheels should be W1+W2");

		System.Collections.Generic.List<string> children = AceMobilityGraphMath.AllChildren(graph, "P");
		Check(children.Count == 3 && children.Contains("P") && children.Contains("C") && children.Contains("D"), "children of P should be P+C+D");
		Check(AceMobilityGraphMath.AllChildren(graph, "D").Count == 1, "leaf children should be itself");

		AceMassRatioResult ratio = AceMobilityGraphMath.MassRatio(graph, "E");
		CheckNumber(ratio.PhysicalMassKg, 1900.0, "physical mass");
		CheckNumber(ratio.MassKg, 2075.0, "total mass");
		CheckNumber(ratio.Ratio, 1900.0 / 2075.0, "mass ratio");

		var loopGraph = new AceMobilityGraph();
		AceMobilityNode loopEngine = Node("E2", "engine", 10);
		loopEngine.DriveLinks.Add("G1");
		loopGraph.Add(loopEngine);
		AceMobilityNode g1 = Node("G1", "gearbox", 10);
		g1.DriveLinks.Add("G2");
		loopGraph.Add(g1);
		AceMobilityNode g2 = Node("G2", "gearbox", 10);
		g2.DriveLinks.Add("G1");
		loopGraph.Add(g2);
		Check(AceMobilityGraphMath.LinkedWheels(loopGraph, "E2").Count == 0, "gearbox loop should terminate with no wheels");
		Check(AceMobilityGraphMath.AllPhysicalConstraints(loopGraph, "missing").Count == 0, "unknown start should be empty");
	}

	static void TestFuelTankSizes(string root)
	{
		JsonElement data = Load(root, "fueltank_cases.json");
		int count = 0;
		int nolinks = 0;
		foreach (JsonElement c in data.GetProperty("cases").EnumerateArray())
		{
			count++;
			string id = S(c, "id");
			double surface = N(c, "surface_area");
			double volume = N(c, "volume");
			CheckNumber(AceFuelMath.CapacityLitres(surface, volume, false), N(c, "expected_capacity_l"), id + ".capacity");
			CheckNumber(AceFuelMath.EmptyMassKg(surface), N(c, "expected_empty_mass_kg"), id + ".empty_mass");
			bool expectedNoLinks = c.TryGetProperty("nolinks", out JsonElement nolinksValue) && nolinksValue.GetBoolean();
			if (expectedNoLinks) nolinks++;
			AceFuelTankSizeDef def = AceFuelTankDatabase.Find(id);
			Check(def != null, id + " missing from the fuel tank database");
			if (def != null) Check(def.NoLinks == expectedNoLinks, id + ".nolinks expected " + expectedNoLinks + " got " + def.NoLinks);
			if (def != null) Check(!string.IsNullOrEmpty(def.Model) && def.Model.StartsWith("models/"), id + ".model should be a Source model path");
		}
		Check(nolinks == 3, "expected 3 NoLinks tanks (Transport_Tank, Storage_Tank, Gas_Pump), got " + nolinks);
		Check(AceFuelTankDatabase.Find("Transport_Tank") != null && AceFuelTankDatabase.Find("Transport_Tank").NoLinks, "Transport_Tank should be NoLinks");
		Check(AceFuelTankDatabase.Find("Tank_1x1x1") != null && !AceFuelTankDatabase.Find("Tank_1x1x1").NoLinks, "Tank_1x1x1 should allow links");
		Check(count == 50, "expected 50 fuel tank sizes, got " + count);
		Check(AceFuelTankDatabase.Sizes.Length == 50, "fuel tank database should have 50 sizes");
		Check(AceFuelTankDatabase.Find("Tank_1x1x1") != null, "Tank_1x1x1 missing from the database");
		Check(AceFuelTankDatabase.Find("nope") == null, "unknown tank size should not resolve");
	}

	static void TestGearboxDatabase(string root)
	{
		JsonElement data = Load(root, "gearbox_defs.json");
		int count = 0;
		foreach (JsonElement c in data.GetProperty("cases").EnumerateArray())
		{
			count++;
			string id = S(c, "id");
			AceGearboxSpec spec = AceGearboxDatabase.Find(id);
			Check(spec != null, "gearbox '" + id + "' missing from AceGearboxDatabase");
			if (spec == null) continue;

			CheckNumber(spec.MaxTorqueNm, N(c, "maxtq"), id + ".maxtq");
			CheckNumber(spec.SwitchSeconds, N(c, "switch"), id + ".switch");
			CheckNumber(spec.WeightKg, N(c, "weight"), id + ".weight");
			Check(spec.Gears == c.GetProperty("gears").GetInt32(), id + ".gears");
			Check(spec.Cvt == c.GetProperty("cvt").GetBoolean(), id + ".cvt");
			Check(spec.Automatic == c.GetProperty("auto").GetBoolean(), id + ".auto");
			Check(spec.DoubleDiff == c.GetProperty("diff").GetBoolean(), id + ".diff");
			Check(spec.DoubleClutch == c.GetProperty("dual").GetBoolean(), id + ".dual");
			Check(spec.Parentable == c.GetProperty("parentable").GetBoolean(), id + ".parentable");
			CheckNumber(spec.ReverseRatio, N(c, "reverse"), id + ".reverse");
			CheckNumber(spec.FinalDrive, N(c, "final"), id + ".final");
			CheckNumber(spec.NeutralRatio, N(c, "neutral"), id + ".neutral");
			if (c.GetProperty("cvt").GetBoolean())
			{
				CheckNumber(spec.CvtTargetMinRpm, N(c, "cvt_min"), id + ".cvt_min");
				CheckNumber(spec.CvtTargetMaxRpm, N(c, "cvt_max"), id + ".cvt_max");
			}
			Check(!string.IsNullOrEmpty(spec.Model) && spec.Model.StartsWith("models/"), id + ".model should be a Source model path");

			double[] ratios = A(c.GetProperty("ratios"));
			Check(spec.ForwardRatios.Length == ratios.Length, id + ".ratio count " + spec.ForwardRatios.Length + " vs " + ratios.Length);
			for (int i = 0; i < Math.Min(spec.ForwardRatios.Length, ratios.Length); i++)
				CheckNumber(spec.ForwardRatios[i], ratios[i], id + ".ratio[" + (i + 1) + "]");
		}
		Check(count == data.GetProperty("count").GetInt32(), "fixture count mismatch");
		Check(AceGearboxDatabase.Gearboxes.Length == count, "database count " + AceGearboxDatabase.Gearboxes.Length + " vs fixture " + count);
		Check(AceGearboxDatabase.Find("nope") == null, "unknown gearbox should not resolve");
	}
	static void TestGearboxTune()
	{
		AceGearboxSpec manual = AceGearboxDatabase.Find( "4Gear-L-S" );
		AceGearboxSpec auto = AceGearboxDatabase.Find( "3Gear-A-L-S" );
		AceGearboxSpec cvt = AceGearboxDatabase.Find( "CVT-L-S" );
		AceGearboxSpec clutch = AceGearboxDatabase.Find( "Clutch-S-S" );
		Check( manual != null && auto != null && cvt != null && clutch != null, "gearbox tune fixtures missing" );
		if ( manual == null || auto == null || cvt == null || clutch == null ) return;

		// Defaults round-trip through the stored CSV.
		foreach ( var spec in new[] { manual, auto, cvt, clutch } )
		{
			AceGearboxTune def = AceGearboxTune.FromSpec( spec );
			AceGearboxTune back = AceGearboxTune.Parse( def.Serialize(), spec );
			Check( Math.Abs( back.FinalDrive - def.FinalDrive ) < 1e-9, spec.Id + ": final drive round-trip" );
			Check( back.ForwardRatios.Length == def.ForwardRatios.Length, spec.Id + ": gear count round-trip" );
			for ( int i = 0; i < def.ForwardRatios.Length; i++ )
				Check( Math.Abs( back.ForwardRatios[i] - def.ForwardRatios[i] ) < 1e-9, spec.Id + ": gear " + ( i + 1 ) + " round-trip" );
			Check( Math.Abs( back.ReverseRatio - def.ReverseRatio ) < 1e-9, spec.Id + ": reverse round-trip" );
			Check( Math.Abs( back.CvtMinRpm - def.CvtMinRpm ) < 1e-9 && Math.Abs( back.CvtMaxRpm - def.CvtMaxRpm ) < 1e-9, spec.Id + ": cvt band round-trip" );
		}

		// Empty / malformed strings fall back to spec defaults; malformed gear list keeps spec list.
		AceGearboxTune empty = AceGearboxTune.Parse( "", manual );
		Check( Math.Abs( empty.FinalDrive - manual.FinalDrive ) < 1e-9 && empty.ForwardRatios.Length == manual.ForwardRatios.Length, "empty tune uses spec defaults" );
		AceGearboxTune bad = AceGearboxTune.Parse( "final=abc;gears=1,2;reverse=zzz", manual );
		Check( Math.Abs( bad.FinalDrive - manual.FinalDrive ) < 1e-9 && bad.ForwardRatios.Length == manual.ForwardRatios.Length, "malformed tune falls back" );
		Check( Math.Abs( bad.ForwardRatios[0] - manual.ForwardRatios[0] ) < 1e-9, "malformed gear list keeps spec ratios" );

		// Clamping matches the upstream slider ranges and CVT band rules.
		AceGearboxTune clamped = AceGearboxTune.Parse( "final=9;gears=5,-5,0.25,1;reverse=-9;cvtmin=0;cvtmax=1", manual );
		Check( Math.Abs( clamped.FinalDrive - AceGearboxTune.MaxRatio ) < 1e-9, "final drive clamps to +2" );
		Check( Math.Abs( clamped.ForwardRatios[0] - AceGearboxTune.MaxRatio ) < 1e-9 && Math.Abs( clamped.ForwardRatios[1] - AceGearboxTune.MinRatio ) < 1e-9, "gear ratios clamp to -2..2" );
		Check( Math.Abs( clamped.ReverseRatio - AceGearboxTune.MinRatio ) < 1e-9, "reverse ratio clamps to -2" );
		AceGearboxTune cvtTune = AceGearboxTune.Parse( "final=1;gears=0,-0.1;reverse=0;cvtmin=15000;cvtmax=10000", cvt );
		Check( cvtTune.CvtMinRpm >= 1.0 && cvtTune.CvtMaxRpm >= cvtTune.CvtMinRpm + 100.0 - 1e-9 && cvtTune.CvtMaxRpm <= AceGearboxTune.MaxCvtRpm + 1e-9, "cvt band clamps with min+100 gap" );
		AceGearboxTune cvtLowMax = AceGearboxTune.Parse( "final=1;gears=0,-0.1;reverse=0;cvtmin=2500;cvtmax=1000", cvt );
		CheckNumber( cvtLowMax.CvtMinRpm, 2500.0, "cvt low max keeps min" );
		CheckNumber( cvtLowMax.CvtMaxRpm, 2600.0, "cvt low max is raised to min+100" );

		// Custom tune drives UpdateRatio (gear ratio * final drive, reverse, CVT band).
		AceGearboxTune tuned = AceGearboxTune.Parse( "final=1;gears=0.25,0.5,0.75,-0.2;reverse=-0.1", manual );
		var st = new AceGearboxState();
		st.Gear = 1;
		double r1 = AceGearboxMath.UpdateRatio( manual, st, 1000.0, 3000.0, 5000.0, tuned );
		Check( Math.Abs( r1 - 0.25 ) < 1e-9 && Math.Abs( st.GearRatio - 0.25 ) < 1e-9, "tuned gear 1 ratio" );
		st.Gear = 2;
		double r2 = AceGearboxMath.UpdateRatio( manual, st, 1000.0, 3000.0, 5000.0, tuned );
		Check( Math.Abs( r2 - 0.5 ) < 1e-9, "tuned gear 2 ratio" );
		st.Gear = 4;
		double r4 = AceGearboxMath.UpdateRatio( manual, st, 1000.0, 3000.0, 5000.0, tuned );
		Check( Math.Abs( r4 - -0.2 ) < 1e-9, "tuned manual negative gear 4" );
		var stAuto = new AceGearboxState();
		stAuto.Reverse = true;
		double rr = AceGearboxMath.UpdateRatio( auto, stAuto, 1000.0, 3000.0, 5000.0, AceGearboxTune.Parse( "final=0.5;gears=0.1,0.2,0.3;reverse=-0.3", auto ) );
		Check( Math.Abs( rr - -0.15 ) < 1e-9, "tuned automatic reverse ratio" );

		// CVT band comes from the tune's target RPM values.
		AceGearboxTune cvtCustom = AceGearboxTune.Parse( "final=1;gears=0,-0.1;reverse=0;cvtmin=2000;cvtmax=6000", cvt );
		var stCvt = new AceGearboxState();
		stCvt.Gear = 1;
		double rcvt = AceGearboxMath.UpdateRatio( cvt, stCvt, 4000.0, cvtCustom.CvtMinRpm, cvtCustom.CvtMaxRpm, cvtCustom );
		Check( Math.Abs( rcvt - 0.5 ) < 1e-9, "tuned cvt ratio at mid band (got " + rcvt + ")" );

		// Serialize is canonical and stable.
		Check( tuned.Serialize() == AceGearboxTune.Parse( tuned.Serialize(), manual ).Serialize(), "tune serialize canonical round-trip" );
	}

}
