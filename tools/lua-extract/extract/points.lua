-- Loads the pure ACE.Points model under Lua 5.1/LuaJIT semantics and records inputs/outputs
-- for its public pure functions. These are Core-owned golden values (no engine coupling).
local gmod = require("gmod")
local util = require("util")
local json = require("json")

return function(repo, opts)
	gmod.install({ server = true, verbose = opts.verbose })
	-- The points model is pure; ACE's own selftest loads it the same way.
	ACE = {}
	gmod.run_file(repo, "lua/acf/shared/sh_ace_points_model.lua")
	local P = ACE.Points

	local cases = {}
	local function add(id, func, inputs, ...)
		local r = { ... }
		-- Lua's vararg loses trailing nils; pad with explicit nulls up to the function's actual return count.
		local count = select("#", ...)
		local packed = json.array({})
		for i = 1, count do
			local v = r[i]
			if v == nil then packed[i] = json.null else packed[i] = util.jsonify(v) end
		end
		cases[#cases + 1] = {
			id = id,
			function_name = func,
			inputs = util.jsonify(inputs),
			expected = packed,
		}
	end

	-- Rounds exercise TYPE_MAP, payload handling, HEAT slug area, guidance, utility.
	local rounds = {
		{ id = "ap_100mm", round = { Type = "AP", maxPen = 136.48731019383, FrArea = 78.539816339745, blastMass = 0, guidance = "" } },
		{ id = "aphe_empty", round = { Type = "APHE", maxPen = 200, FrArea = 78.539816339745, blastMass = 0 } },
		{ id = "aphe_loaded", round = { Type = "APHE", maxPen = 200, FrArea = 78.539816339745, blastMass = 60 } },
		{ id = "he_6kg", round = { Type = "HE", maxPen = 10, FrArea = 50.265482457437, blastMass = 6, guidance = "Dumb" } },
		{ id = "heat_slug", round = { Type = "HEAT", maxPen = 300, FrArea = 78.539816339745, SlugCaliber = 2.0, blastMass = 1.2, guidance = "Dumb" } },
		{ id = "heatfs", round = { Type = "HEATFS", maxPen = 400, FrArea = 50, SlugCaliber = 1.5, blastMass = 0.8 } },
		{ id = "hesh", round = { Type = "HESH", maxPen = 20, FrArea = 78.539816339745, blastMass = 4 } },
		{ id = "apfsds", round = { Type = "APFSDS", maxPen = 500, FrArea = 20, blastMass = 0 } },
		{ id = "hp", round = { Type = "HP", maxPen = 5, FrArea = 10, blastMass = 0 } },
		{ id = "smoke", round = { Type = "SM", maxPen = 0, FrArea = 50, blastMass = 0 } },
		{ id = "refill", round = { Type = "Refill", maxPen = 0, FrArea = 0, blastMass = 0 } },
		{ id = "guided_radar", round = { Type = "HE", maxPen = 20, FrArea = 50, blastMass = 2, guidance = "Radar" } },
		{ id = "guided_unknown", round = { Type = "HE", maxPen = 20, FrArea = 50, blastMass = 2, guidance = "Custom_Guidance" } },
		{ id = "unknown_type", round = { Type = "ZZZ", maxPen = 100, FrArea = 40, blastMass = 0 } },
	}

	local round_functions = {
		"PostPenParts", "PostPenMult", "LethalityPen", "GuidanceMul",
		"IntrinsicValueMul", "BaseRoundCost", "GatePen", "RoundScore",
	}
	for _, entry in ipairs(rounds) do
		for _, fn in ipairs(round_functions) do
			add(entry.id .. "." .. fn, fn, { round = entry.round }, P[fn](entry.round))
		end
	end

	-- Gate(pen)
	for _, entry in ipairs({
		{ id = "gate_zero", pen = 0 },
		{ id = "gate_small", pen = 10 },
		{ id = "gate_half", pen = 548.5 },
		{ id = "gate_large", pen = 1000 },
		{ id = "gate_negative", pen = -5 },
	}) do
		add(entry.id, "Gate", { pen = entry.pen }, P.Gate(entry.pen))
	end

	-- MaterialEff
	for _, mat in ipairs({ "RHA", "CHA", "Cer", "DU", "Ti", "Alum", "ERA", "Rub", "Texto", "Unknown" }) do
		add("material_eff." .. mat, "MaterialEff", { mat = mat }, P.MaterialEff(mat))
	end

	-- SustainedRps(baseRps, magSize, magReload, gunClass, loaders)
	for _, entry in ipairs({
		{ id = "sustained_auto_mg", args = { 600, 30, 4, "MG", 0 } },
		{ id = "sustained_auto_mg_loaders", args = { 600, 30, 4, "MG", 2 } },
		{ id = "sustained_cannon_no_loader", args = { 2, 8, 2.5, "C", 0 } },
		{ id = "sustained_cannon_one_loader", args = { 2, 8, 2.5, "C", 1 } },
		{ id = "sustained_cannon_three_loaders", args = { 2, 8, 2.5, "C", 3 } },
		{ id = "sustained_no_mag", args = { 0.5, 0, 0, "C", 0 } },
		{ id = "sustained_zero", args = { 0, 30, 4, "MG", 0 } },
	} ) do
		add(entry.id, "SustainedRps", {
			baseRps = entry.args[1], magSize = entry.args[2], magReload = entry.args[3],
			gunClass = entry.args[4], loaders = entry.args[5],
		}, P.SustainedRps(unpack(entry.args)))
	end

	-- GunCost(sustainedRps, baseRoundCost, threat)
	for _, entry in ipairs({
		{ id = "gun_cost_normal", args = { 10, 20, 0.8 } },
		{ id = "gun_cost_floor", args = { 0.001, 1, 1 } },
		{ id = "gun_cost_large", args = { 100, 50, 0.2 } },
	} ) do
		add(entry.id, "GunCost", { sustainedRps = entry.args[1], baseRoundCost = entry.args[2], threat = entry.args[3] }, P.GunCost(unpack(entry.args)))
	end

	-- Rack functions
	for _, entry in ipairs({
		{ id = "rack_rate_default", args = { 0, 0 } },
		{ id = "rack_rate_10s_4missiles", args = { 10, 4 } },
		{ id = "rack_rate_fast", args = { 0.2, 0 } },
		{ id = "rack_rate_many_tubes", args = { 30, 100 } },
	} ) do
		add(entry.id, "RackRate", { reloadTime = entry.args[1], maxMissile = entry.args[2] }, P.RackRate(unpack(entry.args)))
	end
	for _, entry in ipairs({
		{ id = "rack_cost_from_rate_normal", args = { 0.1, 30 } },
		{ id = "rack_cost_from_rate_zero", args = { 0, 0.1 } },
	} ) do
		add(entry.id, "RackCostFromRate", { rate = entry.args[1], bestScore = entry.args[2] }, P.RackCostFromRate(unpack(entry.args)))
	end
	for _, entry in ipairs({
		{ id = "rack_cost_10s_4", args = { 10, 4, 30 } },
		{ id = "rack_cost_default", args = { 0, 0, 0 } },
	} ) do
		add(entry.id, "RackCost", { reloadTime = entry.args[1], maxMissile = entry.args[2], bestScore = entry.args[3] }, P.RackCost(unpack(entry.args)))
	end
	add("rate_floor", "RateFloor", {}, P.RateFloor())
	for _, filler in ipairs({ 0, 0.1, 1, 6, 25 }) do
		add("charge_cost." .. tostring(filler), "ChargeCost", { fillerKg = filler }, P.ChargeCost(filler))
	end

	-- Armor/effective points
	for _, entry in ipairs({
		{ id = "effective_mm_rha", args = { 100, 1, 1 } },
		{ id = "effective_mm_alum", args = { 100, 0.8325, 0.1665 } },
		{ id = "effective_mm_nil", args = { nil, nil, nil } },
	} ) do
		add(entry.id, "EffectiveMm", { armourMm = entry.args[1], ke = entry.args[2], chem = entry.args[3] }, P.EffectiveMm(unpack(entry.args)))
	end
	for _, entry in ipairs({
		{ id = "armor_prop_50mm_75hp", args = { 50, 75 } },
		{ id = "armor_prop_100mm_200hp", args = { 100, 200 } },
		{ id = "armor_prop_zero", args = { 0, 75 } },
	} ) do
		add(entry.id, "ArmorProp", { effMm = entry.args[1], maxHealth = entry.args[2] }, P.ArmorProp(unpack(entry.args)))
	end
	for _, entry in ipairs({
		{ id = "engine_cost_500hp_petrol", args = { 500, "Petrol" } },
		{ id = "engine_cost_500hp_diesel", args = { 500, "Diesel" } },
		{ id = "engine_cost_500hp_electric", args = { 500, "Electric" } },
		{ id = "engine_cost_unknown", args = { 100, "Fusion" } },
	} ) do
		add(entry.id, "EngineCost", { hp = entry.args[1], fuelType = entry.args[2] }, P.EngineCost(unpack(entry.args)))
	end
	add("crew_cost_seat", "CrewCost", { isLoader = false }, P.CrewCost(false))
	add("crew_cost_loader", "CrewCost", { isLoader = true }, P.CrewCost(true))

	-- IsBetterCandidate(candidate, best)
	for _, entry in ipairs({
		{ id = "better_none", candidate = { FinalScore = 1, RoundScore = 1, SourceIndex = 1 }, best = false },
		{ id = "better_higher_final", candidate = { FinalScore = 2, RoundScore = 1, SourceIndex = 3 }, best = { FinalScore = 1, RoundScore = 9, SourceIndex = 0 } },
		{ id = "better_lower_final", candidate = { FinalScore = 1, RoundScore = 9, SourceIndex = 0 }, best = { FinalScore = 2, RoundScore = 1, SourceIndex = 3 } },
		{ id = "better_tie_round", candidate = { FinalScore = 1, RoundScore = 2, SourceIndex = 3 }, best = { FinalScore = 1, RoundScore = 1, SourceIndex = 0 } },
		{ id = "better_tie_source", candidate = { FinalScore = 1, RoundScore = 1, SourceIndex = 1 }, best = { FinalScore = 1, RoundScore = 1, SourceIndex = 2 } },
	} ) do
		add(entry.id, "IsBetterCandidate", { candidate = entry.candidate, best = entry.best or false }, P.IsBetterCandidate(entry.candidate, entry.best or false))
	end

	local function_names = util.function_names(P)
	return { {
		file = "points_model.json",
		data = {
			meta = util.meta(repo, {
				source_files = { "lua/acf/shared/sh_ace_points_model.lua" },
				note = "Pure ACE.Points model loaded with ACE={} under LuaJIT 2.1 (Lua 5.1 semantics), matching ACE's own tests/lua/ace_points_model_luajit_selftest.lua. expected is always an array of return values; null means Lua nil. Gameplay constants are in constants (ACE.PointsModel).",
			}),
			constants = util.jsonify(ACE.PointsModel),
			functions = function_names,
			cases = json.array(cases),
		},
	} }
end
