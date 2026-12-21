--[[
	generate_damage_fixtures.lua

	Runs the real ACE reference Lua (read-only checkout) under the GMod shim and
	writes computed golden fixtures for the damage/armor/ballistics port.

	Run through tools/data-gen/run_fixtures.sh (sets SBOX_ACE / ACE_REPO).

	Provenance: ArmoredCombatExtended (ACE), MIT License, Copyright (c) 2022 Mr Marty.
	Only the Lua files are executed here; no ACE source is modified. Functions that
	live in sv_acfdamage.lua (which uses GLua-only `continue`, unsupported by plain
	LuaJIT 2.1) are extracted from the source text by name. ACE_Spall and ACE_HE get
	a test-only capture hook inserted after their pure calculation block; they are
	still the unmodified ACE expressions up to that point.
]]

local SBOX_ACE = assert(os.getenv("SBOX_ACE"), "SBOX_ACE env var missing")
local ACE_REPO = assert(os.getenv("ACE_REPO"), "ACE_REPO env var missing")
local ACE_COMMIT = os.getenv("ACE_COMMIT") or ""
local ACE_DIRTY = (os.getenv("ACE_DIRTY") or "") ~= ""
local OUT_DIR = SBOX_ACE .. "/tests/fixtures/damage"

package.path = SBOX_ACE .. "/tools/lua-extract/lib/?.lua;" .. package.path
local gmod = require("gmod")
local json = require("json")

gmod.install({ verbose = true })
local ace = require("ace")

ace.load_globals(ACE_REPO)
ace.load_translation(ACE_REPO)
ace.load_loader(ACE_REPO)
ace.load_functions(ACE_REPO)
ace.load_roundfunctions(ACE_REPO)

local function load_rel(relative)
	return gmod.run_file(ACE_REPO, relative)
end

load_rel("lua/acf/shared/guns/cannon.lua")
load_rel("lua/acf/server/sv_acfbase.lua")

local MATERIAL_FILES = {
	{ file = "rha", id = "RHA" },
	{ file = "cast", id = "CHA" },
	{ file = "aluminum", id = "Alum" },
	{ file = "ceramic", id = "Cer" },
	{ file = "era", id = "ERA" },
	{ file = "du", id = "DU" },
	{ file = "titanium", id = "Ti" },
	{ file = "rubber", id = "Rub" },
	{ file = "textolite", id = "Texto" },
}
local MATERIAL_IDS = { "Alum", "Cer", "CHA", "DU", "ERA", "RHA", "Rub", "Ti", "Texto" }

for _, entry in ipairs(MATERIAL_FILES) do
	load_rel("lua/acf/shared/armor/" .. entry.file .. ".lua")
end
for _, name in ipairs({ "roundap", "roundhe", "roundaphe", "roundheat", "roundheatfs", "roundtheat", "roundtheatfs", "roundapds", "roundapfsds", "roundhvap", "roundhesh", "roundhp", "roundfl" }) do
	load_rel("lua/acf/shared/rounds/" .. name .. ".lua")
end
if ACE.DefineModelData == nil then ACE.DefineModelData = function() end end
load_rel("lua/acf/shared/ammocrates/ammocrates.lua")
for _, name in ipairs({ "missile_uar", "missile_sam", "missile_aam", "missile_atgm", "missile_asm", "missile_arty", "missile_bomb", "missile_gbu", "missile_naval", "missile_mininaval", "missile_pod" }) do
	load_rel("lua/acf/shared/missiles/" .. name .. ".lua")
end
-- Rack definitions (used by the missile menu: a selected missile spawns its
-- preferred rack, and the rack carries the magazine size / model).
load_rel("lua/acf/shared/missiles/rack.lua")
load_rel("lua/acf/shared/missiles/pod.lua")

-- ---------------------------------------------------------------------------
-- Small helpers
-- ---------------------------------------------------------------------------

local function copy_array(t)
	local out = {}
	for i = 1, #t do out[i] = t[i] end
	return out
end

local function to_array(t)
	return json.array(copy_array(t or {}))
end

local function primitive_fields(t)
	local out = {}
	for k, v in pairs(t) do
		local tv = type(v)
		if tv == "number" or tv == "string" or tv == "boolean" then
			out[k] = v
		end
	end
	return out
end

local function make_meta(extra)
	local meta = {
		source = "ArmoredCombatExtended (ACE)",
		ace_commit = ACE_COMMIT,
		ace_worktree_dirty = ACE_DIRTY,
		generated_by = "sbox-ace/tools/data-gen/lua/generate_damage_fixtures.lua",
		gmod_shim = "sbox-ace/tools/lua-extract/lib/gmod.lua",
		lua_runtime = (jit and jit.version) or _VERSION,
		rng = "math.random() is replaced by a scripted queue per case; every draw is recorded.",
		provenance = "ACE is MIT (Copyright (c) 2022 Mr Marty); vendored code/assets must be audited separately.",
	}
	if extra then
		for k, v in pairs(extra) do meta[k] = v end
	end
	return meta
end

local function write_fixture(name, value, pretty)
	json.write(OUT_DIR .. "/" .. name, value, pretty)
	print(string.format("[fixtures] wrote %s", name))
end

-- Verify that the GMod shim math.Round used by ACE_RicoProbability matches real GMod:
-- garrysmod/lua/includes/extensions/math.lua: math.floor(num * mult + 0.5) / mult.
-- (Positive values only are used here.)
assert(math.Round(1.5) == 2 and math.Round(54.4) == 54 and math.Round(54.5) == 55, "math.Round shim check failed")

-- ---------------------------------------------------------------------------
-- Scripted RNG
-- ---------------------------------------------------------------------------

local rng = { queue = {}, index = 0, draws = 0 }

math.random = function(a, b)
	if a ~= nil or b ~= nil then
		error("fixture generator only supports no-argument math.random()", 2)
	end
	rng.draws = rng.draws + 1
	local value = rng.queue[rng.index + 1]
	if value == nil then
		error("scripted RNG queue exhausted at draw #" .. rng.draws, 2)
	end
	rng.index = rng.index + 1
	return value
end

local function run_with_rolls(case_id, rolls, fn)
	rng.queue = rolls
	rng.index = 0
	rng.draws = 0
	local ok, result = pcall(fn)
	if not ok then
		error("case " .. case_id .. " failed: " .. tostring(result), 0)
	end
	return result, rng.draws
end

-- ---------------------------------------------------------------------------
-- Fake entity and side-effect capture
-- ---------------------------------------------------------------------------

local he_calls = {}

local function make_entity(material, armor, ductility, health, max_health)
	local ent = {
		ACF = {
			Armour = armor,
			MaxArmour = armor,
			Ductility = ductility or 0,
			Material = material,
			Health = health or 100,
			MaxHealth = max_health or 100,
			Type = "Prop",
		},
		__removedCount = 0,
		__sounds = {},
		__takeDamageCalls = 0,
	}
	function ent:Remove()
		self.__removedCount = self.__removedCount + 1
		self.__removed = true
	end
	function ent:GetPos() return Vector(0, 0, 0) end
	function ent:GetAngles() return Angle(0, 0, 0) end
	function ent:CPPIGetOwner() return nil end
	function ent:EmitSound(snd)
		self.__sounds[#self.__sounds + 1] = tostring(snd)
	end
	function ent:TakeDamage(amount)
		self.__takeDamageCalls = self.__takeDamageCalls + 1
	end
	return ent
end

Sound = function(path) return path end
CHAN_WEAPON = CHAN_WEAPON or 0

-- ARMOR SIDE EFFECT STUBS ---------------------------------------------------
-- DU cook-off and ERA detonation call ACE.HE; ceramic's penetrating hit plays a
-- sound. We record the calls instead of running the engine-coupled explosion.
ACE.HE = function(hitpos, normal, fillerMass, fragMass, inflictor, noOcc, gun, blastPenMul)
	he_calls[#he_calls + 1] = {
		filler = fillerMass,
		frag = fragMass,
		blastPenMul = blastPenMul or 1,
	}
end
ACE.CalculateHERadius = function(weight) return weight ^ 0.33 * 8 * 39.37 end
ACE.ERABoomPerTick = 0

-- ACE_Check/IsValid treat a removed entity as invalid in GMod. The shim's
-- IsValid only checks the table type, so mirror removal for round impact runs.
local shim_is_valid = IsValid
IsValid = function(value)
	if type(value) == "table" and value.__removed then return false end
	return shim_is_valid(value)
end

-- ACE_RoundImpact uses VectorRand() * spread when an applied ricochet changes the
-- bullet flight. That is presentation/flight randomness, not part of the damage
-- model we port; fix it so the RNG queue only covers damage + ricochet-selection
-- draws that the C# model reproduces.
VectorRand = function() return Vector(0, 0, 0) end

local function effects_for(ent)
	local calls = {}
	for i, call in ipairs(he_calls) do
		calls[i] = { filler = call.filler, frag = call.frag, blastPenMul = call.blastPenMul }
	end
	local sounds = {}
	for i, snd in ipairs(ent.__sounds or {}) do sounds[i] = snd end
	return {
		he_calls = to_array(calls),
		removed = (ent.__removedCount or 0) > 0,
		sounds = to_array(sounds),
	}
end

-- ---------------------------------------------------------------------------
-- Extract the pure functions from sv_acfdamage.lua
-- ---------------------------------------------------------------------------

local function read_source(relative)
	local text = gmod.read(ACE_REPO, relative)
	text = text:gsub("\r\n", "\n")
	text = text:gsub("\r", "\n")
	return text
end

local damage_source = read_source("lua/acf/server/sv_acfdamage.lua")

local function function_span(name)
	local start = damage_source:find("\nfunction " .. name .. "%b()", 1)
	assert(start, "function not found: " .. name)
	start = start + 1
	local finish = damage_source:find("\nend\n", start, true)
	assert(finish, "function end not found: " .. name)
	return start, finish + 4
end

local function function_text(name)
	local start, finish = function_span(name)
	return damage_source:sub(start, finish)
end

local function intro_chunk(code, label)
	local chunk, err = loadstring(code, label)
	if not chunk then error("cannot compile " .. label .. ": " .. tostring(err), 0) end
	chunk()
end

PI = math.pi
DebugExplosion = function(...) end

intro_chunk(function_text("ACE_CalculateHERadius"), "ACE_CalculateHERadius")
intro_chunk(function_text("ACE_GetHitAngle"), "ACE_GetHitAngle")
intro_chunk(function_text("ACE_GetPostPenetration"), "ACE_GetPostPenetration")
intro_chunk(function_text("ACE_RicochetVector"), "ACE_RicochetVector")

-- ACE_HE: keep only the prefix through the initial metric block. The rest uses
-- GLua `continue` and takes the engine's trace/entity path; the pure prefix is
-- followed by a capture hook and ends the function early.
do
	local start = damage_source:find("\nfunction ACE_HE%b()", 1)
	assert(start, "ACE_HE not found")
	start = start + 1
	local anchor = damage_source:find("local FragArea", start, true)
	assert(anchor, "ACE_HE FragArea anchor not found")
	local line_end = damage_source:find("\n", anchor, true)
	assert(line_end, "ACE_HE FragArea line end not found")
	local prefix = damage_source:sub(start, line_end)
	local code = prefix
		.. "\tif __aceHeCapture then __aceHeCapture({ Radius = Radius, Power = Power, Amp = Amp, Fragments = Fragments, FragWeight = FragWeight, FragVel = FragVel, FragArea = FragArea }) end\n"
		.. "\treturn\n"
		.. "end\n"
	intro_chunk(code, "ACE_HE(prefix)")
end

-- ACE_Spall: full function with a capture hook and early return inserted after
-- SpallEnergy. (No GLua-only syntax appears in this function.)
do
	local code = function_text("ACE_Spall")
	local anchor = code:find("local SpallEnergy = ACE.Kinetic", 1, true)
	assert(anchor, "ACE_Spall SpallEnergy anchor not found")
	local line_end = code:find("\n", anchor, true)
	assert(line_end, "ACE_Spall SpallEnergy line end not found")
	local hook = table.concat({
		"",
		"\t\tif __aceSpallCapture then",
		"\t\t\tlocal capture = { Spall = Spall }",
		"\t\t\tif Spall > 0 then",
		"\t\t\t\tcapture.TotalWeight = TotalWeight",
		"\t\t\t\tcapture.SpallWeight = SpallWeight",
		"\t\t\t\tcapture.SpallVel = SpallVel",
		"\t\t\t\tcapture.SpallArea = SpallArea",
		"\t\t\t\tcapture.SpallEnergyKinetic = SpallEnergy.Kinetic",
		"\t\t\t\tcapture.SpallEnergyMomentum = SpallEnergy.Momentum",
		"\t\t\t\tcapture.SpallEnergyPenetration = SpallEnergy.Penetration",
		"\t\t\tend",
		"\t\t\t__aceSpallCapture(capture)",
		"\t\t\treturn",
		"\t\tend",
		"",
	}, "\n")
	code = code:sub(1, line_end) .. hook .. code:sub(line_end + 1)
	intro_chunk(code, "ACE_Spall")
end

-- ACE_RoundImpact uses these via the ACE_* global fallback metatable.
intro_chunk(function_text("ACE_RoundImpact"), "ACE_RoundImpact")

ACE.CalculateHERadius = function(weight) return ACE_CalculateHERadius(weight) end
ACE.SpallMax = 250
ACE.CurSpallIndex = 0
ACE.SpallTraces = {}
ACE.SpallTrace = function() end
ACE.Spalling = true
ACE.SpallMult = 1
ACE.SpallTraceMaxDepth = 250

-- Round impact: run real ACE_PropDamage (armor + health bookkeeping) through the
-- ACE_Damage alias, and stub only engine side effects.
ACE.Damage = function(entity, energy, frArea, angle, inflictor, bone, gun, type)
	return ACE_PropDamage(entity, energy, frArea, angle, inflictor, bone, type)
end
ACE.APKill = function() return nil end
ACE.KEShove = function() end
ACE.GetPhysicalParent = function()
	return { GetPhysicsObject = function() return { GetVelocity = function() return Vector(0, 0, 0) end } end }
end
GetConVar = function()
	return {
		GetFloat = function() return 1 end,
		GetInt = function() return 0 end,
		GetBool = function() return false end,
	}
end

-- ---------------------------------------------------------------------------
-- armors: raw material tables
-- ---------------------------------------------------------------------------

do
	local materials = {}
	local seen = {}
	for id, material in pairs(ACE.ArmorTypes) do
		seen[id] = true
		local dump = gmod.plain(material)
		dump.has_armor_resolution = type(material.ArmorResolution) == "function"
		dump.source_file = "lua/acf/shared/armor/unknown.lua"
		for _, entry in ipairs(MATERIAL_FILES) do
			if entry.id == id then dump.source_file = "lua/acf/shared/armor/" .. entry.file .. ".lua" end
		end
		materials[#materials + 1] = dump
	end
	for _, id in ipairs(MATERIAL_IDS) do
		assert(seen[id], "missing armor material " .. id)
	end
	assert(#materials == #MATERIAL_IDS, "unexpected armor material count: " .. #materials)
	table.sort(materials, function(a, b) return a.id < b.id end)

	write_fixture("armor_materials.json", {
		meta = make_meta({
			description = "Raw ACE.ArmorTypes property tables (functions and metatables dropped; has_armor_resolution added).",
		}),
		materials = json.array(materials),
	}, true)
end

-- ---------------------------------------------------------------------------
-- constants snapshot
-- ---------------------------------------------------------------------------

do
	local names = {
		"PBase", "PScale", "MVScale", "PDensity", "DragDiv", "VelScale",
		"HEPower", "HEDensity", "HEFrag", "HEBlastPen", "HEBlastPenMinPow",
		"HEBlastPenetration", "HEBlastPenRadiusMul", "HEBlastPenLossAtMaxDist",
		"HEBlastPenLossExponent", "HEFragRadiusMul", "HEFeatherExp", "HEFragDragFactor",
		"KEtoRHA", "KinFudgeFactor", "PenAreaMod", "NormalizationFactor",
		"SpallDamageMult", "APDamageMult", "APHEDamageMult", "APDSDamageMult",
		"HVAPDamageMult", "FLDamageMult", "HEATDamageMult", "HEDamageMult",
		"HESHDamageMult", "HPDamageMult", "Threshold", "SlopeEffectFactor",
		"KEtoSpall", "SpallMult", "ArmorMod", "GroundtoRHA", "Spalling",
		"SpallingDistribution",
		"HEATMVScale", "HEATMVScaleTan", "ShellPenMul", "HEATAirGapFactor", "HEATPenLayerMul", "HEATPlungingReduction",
		"AmmoLengthMul", "AmmoWidthMul",
		"ExplosiveFillerFraction", "ExplosiveHEMul", "ExplosiveCasingMul", "ExplosiveCookoffMul", "ExplosiveCookoffLowHP",
	}
	local constants = {}
	for _, name in ipairs(names) do
		local value = ACE[name]
		assert(value ~= nil, "missing ACE constant " .. name)
		if type(value) == "table" then
			constants[name] = primitive_fields(value)
		else
			constants[name] = value
		end
	end
	write_fixture("reference_constants.json", {
		meta = make_meta({
			description = "ACE globals used by the damage/ballistics port, read from the live ACE table after loading acf_globals.lua.",
		}),
		constants = constants,
	}, true)
end

-- ---------------------------------------------------------------------------
-- ballistics: pure math functions
-- ---------------------------------------------------------------------------

local ballistics = {
	kinetic = json.array({}),
	calc_penetration = json.array({}),
	muzzle_velocity = json.array({}),
	round_shell_capacity = json.array({}),
	rico_probability = json.array({}),
	calculate_he_radius = json.array({}),
	get_hit_angle = json.array({}),
	get_post_penetration = json.array({}),
	calc_armor = json.array({}),
}

do
	-- ACE.Kinetic( Speed, Mass, LimitVel ); Speed is in Source units/second
	-- (inches/second) and is divided by 39.37 internally.
	local speeds = { 0, 393.7, 15748, 31496, 59055 }
	local masses = { 0.5, 5, 15, 50 }
	local limits = { 100, 750, 1200, 99999 }
	for _, speed in ipairs(speeds) do
		for _, mass in ipairs(masses) do
			for _, limit in ipairs(limits) do
				local energy = ACE_Kinetic(speed, mass, limit)
				ballistics.kinetic[#ballistics.kinetic + 1] = {
					id = string.format("kinetic/speed%s/mass%s/limit%s", tostring(speed), tostring(mass), tostring(limit)),
					inputs = { speed_in_per_sec = speed, mass_kg = mass, limit_vel_mps = limit },
					expected = { kinetic = energy.Kinetic, momentum = energy.Momentum, penetration = energy.Penetration },
				}
			end
		end
	end
	-- default LimitVel (nil) path
	for _, speed in ipairs({ 31496, 59055 }) do
		for _, mass in ipairs({ 5, 15 }) do
			local energy = ACE_Kinetic(speed, mass)
			ballistics.kinetic[#ballistics.kinetic + 1] = {
				id = string.format("kinetic/default-limit/speed%s/mass%s", tostring(speed), tostring(mass)),
				inputs = { speed_in_per_sec = speed, mass_kg = mass },
				expected = { kinetic = energy.Kinetic, momentum = energy.Momentum, penetration = energy.Penetration },
			}
		end
	end

	-- ACE.CalcPenetration(Energy, PenArea, PenMul)
	local energies = { 0, 1, 50, 500, 5000 }
	local areas = { 0, 0.1, 1, 10, 100 }
	for _, e in ipairs(energies) do
		for _, area in ipairs(areas) do
			for _, mul in ipairs({ false, 1.5 }) do
				local energyTable = { Penetration = e }
				local result
				if mul then
					result = ACE_CalcPenetration(energyTable, area, 1.5)
				else
					result = ACE_CalcPenetration(energyTable, area)
				end
				ballistics.calc_penetration[#ballistics.calc_penetration + 1] = {
					id = string.format("calc_pen/energy%s/area%s/mul%s", tostring(e), tostring(area), mul and "1.5" or "none"),
					inputs = { energy_penetration = e, pen_area = area, has_pen_mul = mul ~= false, pen_mul = mul and 1.5 or 0 },
					expected = { penetration_mm = result },
				}
			end
		end
	end

	-- ACE.MuzzleVelocity(Propellant, Mass)
	for _, propellant in ipairs({ 0.1, 0.5, 1, 5, 20 }) do
		for _, mass in ipairs({ 0.1, 1, 5, 10, 50 }) do
			ballistics.muzzle_velocity[#ballistics.muzzle_velocity + 1] = {
				id = string.format("muzzle/prop%s/mass%s", tostring(propellant), tostring(mass)),
				inputs = { propellant_kg = propellant, mass_kg = mass },
				expected = { muzzle_vel_mps = ACE_MuzzleVelocity(propellant, mass) },
			}
		end
	end

	-- ACE.RoundShellCapacity(Momentum, FrArea, Caliber, ProjLength)
	local capacities = {
		{ momentum = 10, area = 78.5398, caliber = 10, length = 50 },
		{ momentum = 100, area = 78.5398, caliber = 10, length = 60 },
		{ momentum = 500, area = 176.71, caliber = 15, length = 80 },
		{ momentum = 0, area = 78.5398, caliber = 10, length = 50 },
		{ momentum = 1000, area = 12.566, caliber = 4, length = 20 },
		{ momentum = 100, area = 78.5398, caliber = 10, length = 0 },
	}
	for i, c in ipairs(capacities) do
		local volume, length, radius = ACE_RoundShellCapacity(c.momentum, c.area, c.caliber, c.length)
		ballistics.round_shell_capacity[#ballistics.round_shell_capacity + 1] = {
			id = "capacity/" .. i,
			inputs = { momentum = c.momentum, fr_area_cm2 = c.area, caliber_cm = c.caliber, proj_length_cm = c.length },
			expected = { volume = volume, length = length, radius = radius },
		}
	end

	-- ACE.RicoProbability(Rico, SpeedMps) returns None, Mean, Max
	for _, rico in ipairs({ 30, 50, 70, 85, 90 }) do
		for _, speed in ipairs({ 0, 100, 400, 800, 1200, 2000 }) do
			local none, mean, max = ACE_RicoProbability(rico, speed)
			ballistics.rico_probability[#ballistics.rico_probability + 1] = {
				id = string.format("rico/angle%s/speed%s", tostring(rico), tostring(speed)),
				inputs = { rico_angle = rico, speed_mps = speed },
				expected = { none = none, mean = mean, max = max },
			}
		end
	end

	-- ACE.CalculateHERadius(HEWeight) returns Source units (inches)
	for _, weight in ipairs({ 0.001, 0.01, 0.1, 1, 10, 100, 1000 }) do
		ballistics.calculate_he_radius[#ballistics.calculate_he_radius + 1] = {
			id = string.format("he_radius/%s", tostring(weight)),
			inputs = { weight_kg = weight },
			expected = { radius_source_units = ACE_CalculateHERadius(weight) },
		}
	end

	-- ACE.GetHitAngle(HitNormal, HitVector): HitVector is the incoming flight vector.
	local angle_cases = {
		{ name = "head-on", normal = { 0, 0, 1 }, flight = { 0, 0, -1 } },
		{ name = "30deg", normal = { 0, 0, 1 }, flight = { -math.sin(math.rad(30)), 0, -math.cos(math.rad(30)) } },
		{ name = "45deg", normal = { 0, 0, 1 }, flight = { -math.sin(math.rad(45)), 0, -math.cos(math.rad(45)) } },
		{ name = "60deg", normal = { 0, 0, 1 }, flight = { -math.sin(math.rad(60)), 0, -math.cos(math.rad(60)) } },
		{ name = "75deg", normal = { 0, 0, 1 }, flight = { -math.sin(math.rad(75)), 0, -math.cos(math.rad(75)) } },
		{ name = "85deg", normal = { 0, 0, 1 }, flight = { -math.sin(math.rad(85)), 0, -math.cos(math.rad(85)) } },
		{ name = "89.9deg", normal = { 0, 0, 1 }, flight = { -math.sin(math.rad(89.9)), 0, -math.cos(math.rad(89.9)) } },
		{ name = "back-facing", normal = { 0, 0, 1 }, flight = { 0, 0, 1 } },
		{ name = "side-on", normal = { 1, 0, 0 }, flight = { 0, 1, 0 } },
		{ name = "zero-normal", normal = { 0, 0, 0 }, flight = { 0, 0, -1 } },
		{ name = "zero-flight", normal = { 0, 0, 1 }, flight = { 0, 0, 0 } },
		{ name = "oblique", normal = { 0.3, 0.4, 0.8660254037844386 }, flight = { -0.5, 0.5, -0.7071067811865475 } },
	}
	for _, c in ipairs(angle_cases) do
		local normal = Vector(c.normal[1], c.normal[2], c.normal[3])
		local flight = Vector(c.flight[1], c.flight[2], c.flight[3])
		ballistics.get_hit_angle[#ballistics.get_hit_angle + 1] = {
			id = "hit_angle/" .. c.name,
			inputs = { normal = to_array(c.normal), flight = to_array(c.flight) },
			expected = { angle_deg = ACE_GetHitAngle(normal, flight) },
		}
	end

	-- ACE.GetPostPenetration(HitRes, Energy)
	local pp_hits = {
		{ loss = 0, overkill = 100, kill = false, selected = false },
		{ loss = 0.25, overkill = 100, kill = false, selected = false },
		{ loss = 0.6, overkill = 0, kill = false, selected = false },
		{ loss = 0.6, overkill = 0, kill = true, selected = false },
		{ loss = 0.6, overkill = 1, kill = false, selected = true },
		{ loss = 1, overkill = 1, kill = false, selected = false },
		{ loss = -0.2, overkill = 1, kill = false, selected = false },
		{ loss = 1.3, overkill = 1, kill = false, selected = false },
		{ loss = 0.2, overkill = 0, kill = true, selected = false },
		{ loss = 0.01, overkill = 0.5, kill = true, selected = false },
	}
	for i, h in ipairs(pp_hits) do
		local hit = { Loss = h.loss, Overkill = h.overkill, Kill = h.kill, RicochetSelected = h.selected }
		local energy = { Kinetic = 80, Penetration = 100, Momentum = 10 }
		local res = ACE_GetPostPenetration(hit, energy)
		ballistics.get_post_penetration[#ballistics.get_post_penetration + 1] = {
			id = "post/" .. i,
			inputs = {
				loss = h.loss, overkill = h.overkill, kill = h.kill, ricochet_selected = h.selected,
				energy_kinetic = energy.Kinetic, energy_penetration = energy.Penetration,
			},
			expected = {
				continue_ = res.Continue, loss = res.Loss, remaining = res.Remaining,
				incoming_kinetic = res.IncomingKinetic, incoming_penetration = res.IncomingPenetration,
				spent_kinetic = res.SpentKinetic, remaining_kinetic = res.RemainingKinetic,
				remaining_penetration = res.RemainingPenetration,
			},
		}
	end

	-- ACE_CalcArmor(Area, Ductility, Mass) -> RHA-equivalent thickness, mm
	for _, area in ipairs({ 100, 1000, 5000 }) do
		for _, ductility in ipairs({ -0.8, 0, 0.8 }) do
			for _, mass in ipairs({ 10, 100, 1000 }) do
				ballistics.calc_armor[#ballistics.calc_armor + 1] = {
					id = string.format("calc_armor/area%s/duct%s/mass%s", tostring(area), tostring(ductility), tostring(mass)),
					inputs = { area_cm2 = area, ductility = ductility, mass_kg = mass },
					expected = { armor_mm = ACE_CalcArmor(area, ductility, mass) },
				}
			end
		end
	end
end

write_fixture("ballistics_cases.json", {
	meta = make_meta({
		description = "ACE pure ballistics math evaluated by running the ACE functions under LuaJIT.",
		units = {
			kinetic = "ACE.Kinetic(speed_in_per_sec, mass_kg, limit_vel_mps) -> {Kinetic kJ, Momentum, Penetration}",
			calc_penetration = "ACE.CalcPenetration({Penetration}, pen_area, [pen_mul]) -> mm RHA",
			muzzle_velocity = "ACE.MuzzleVelocity(propellant_kg, projectile_mass_kg) -> m/s",
			get_hit_angle = "ACE.GetHitAngle(HitNormal, FlightVector) -> degrees",
			gamma = "ACE_GetHitAngle takes HitVector (incoming flight); it negates it internally.",
		},
	}),
	kinetic = ballistics.kinetic,
	calc_penetration = ballistics.calc_penetration,
	muzzle_velocity = ballistics.muzzle_velocity,
	round_shell_capacity = ballistics.round_shell_capacity,
	rico_probability = ballistics.rico_probability,
	calculate_he_radius = ballistics.calculate_he_radius,
	get_hit_angle = ballistics.get_hit_angle,
	get_post_penetration = ballistics.get_post_penetration,
	calc_armor = ballistics.calc_armor,
}, false)

-- ---------------------------------------------------------------------------
-- ACE.CalcDamage: armor resolution across all materials/types/scenarios
-- ---------------------------------------------------------------------------

local CALC_TYPES = { "AP", "APHE", "HE", "HEAT", "HEATFS", "HESH", "Spall", "Frag" }
local CALC_SCENARIOS = {
	{ name = "S1_50mm_0deg_pen0.4", armor = 50, angle = 0, pen_ratio = 0.4, ductility = 0, health_ratio = 1, caliber_cm = 10 },
	{ name = "S2_50mm_0deg_pen1.2", armor = 50, angle = 0, pen_ratio = 1.2, ductility = 0, health_ratio = 1, caliber_cm = 10 },
	{ name = "S3_50mm_0deg_pen5", armor = 50, angle = 0, pen_ratio = 5, ductility = 0, health_ratio = 1, caliber_cm = 10 },
	{ name = "S4_50mm_60deg_pen1.5", armor = 50, angle = 60, pen_ratio = 1.5, ductility = 0, health_ratio = 1, caliber_cm = 10 },
	{ name = "S5_100mm_45deg_pen3_duct0.6", armor = 100, angle = 45, pen_ratio = 3, ductility = 0.6, health_ratio = 1, caliber_cm = 10 },
	{ name = "S6_25mm_75deg_pen2_duct-0.6", armor = 25, angle = 75, pen_ratio = 2, ductility = -0.6, health_ratio = 1, caliber_cm = 10 },
	{ name = "S7_100mm_0deg_pen1.5_health0.1", armor = 100, angle = 0, pen_ratio = 1.5, ductility = 0, health_ratio = 0.1, caliber_cm = 10 },
	{ name = "S8_10mm_30deg_pen8_cal37", armor = 10, angle = 30, pen_ratio = 8, ductility = 0, health_ratio = 1, caliber_cm = 3.7 },
}
local CALC_ROLLS = {
	{ name = "low", rolls = { 0.0, 0.0 } },
	{ name = "breachfail_pen", rolls = { 0.999, 0.0 } },
	{ name = "breachfail_penfail", rolls = { 0.999, 0.999 } },
}

local calc_cases = json.array({})

local function calc_pen_area(caliber_cm)
	return (math.pi * (caliber_cm / 2) ^ 2) ^ ACE.PenAreaMod
end

local function run_calc_case(case_id, material_id, kind, scenario, rolls, extra)
	local ent = make_entity(material_id, scenario.armor, scenario.ductility,
		scenario.health_ratio * 100, 100)
	local pen_area = calc_pen_area(scenario.caliber_cm)
	local max_pen = scenario.pen_ratio * scenario.armor
	local energy = {
		Kinetic = 1,
		Momentum = 1,
		Penetration = max_pen * pen_area / ACE.KEtoRHA,
	}
	he_calls = {}
	ACE.ERABoomPerTick = (extra and extra.era_count) or 0
	local result, draws = run_with_rolls(case_id, rolls, function()
		return ACE_CalcDamage(ent, energy, pen_area, scenario.angle, kind)
	end)
	ACE.ERABoomPerTick = 0

	local inputs = {
		material = material_id,
		armor_mm = scenario.armor,
		ductility = scenario.ductility,
		health = scenario.health_ratio * 100,
		max_health = 100,
		angle_deg = scenario.angle,
		round_type = kind,
		pen_area = pen_area,
		energy_penetration = energy.Penetration,
		energy_kinetic = energy.Kinetic,
		energy_momentum = energy.Momentum,
		era_explosions_this_tick = (extra and extra.era_count) or 0,
		rolls = to_array(rolls),
	}
	return {
		id = case_id,
		scenario = scenario.name,
		inputs = inputs,
		expected = {
			damage = result.Damage,
			overkill = result.Overkill,
			loss = result.Loss,
			rng_draws = draws,
			effects = effects_for(ent),
		},
	}
end

for _, material_id in ipairs(MATERIAL_IDS) do
	for _, kind in ipairs(CALC_TYPES) do
		for _, scenario in ipairs(CALC_SCENARIOS) do
			for _, roll_script in ipairs(CALC_ROLLS) do
				local id = string.format("calc/%s/%s/%s/%s", material_id, kind, scenario.name, roll_script.name)
				calc_cases[#calc_cases + 1] = run_calc_case(id, material_id, kind, scenario, roll_script.rolls, nil)
			end
		end
	end
end

-- ERA per-tick detonation cap (ACE.ERABoomPerTick > 3 skips the explosion but the
-- brick was already removed and the hit result is still returned).
for _, count in ipairs({ 2, 3, 4 }) do
	local scenario = CALC_SCENARIOS[3]
	local rolls = { 0.0, 0.0 }
	calc_cases[#calc_cases + 1] = run_calc_case(
		string.format("calc/ERA/AP/S3_50mm_0deg_pen5/eraCount%s", tostring(count)),
		"ERA", "AP", scenario, rolls, { era_count = count })
end

write_fixture("calc_damage_cases.json", {
	meta = make_meta({
		description = "ACE.CalcDamage(Entity, Energy, PenArea, AngleDeg, Type) evaluated by running ACE_CalcDamage and the real ACE.ArmorTypes resolvers.",
		inputs = "armor_mm = Entity.ACF.Armour, pen_area = the ACE 'FrArea' argument (already FrArea^0.85), health/max_health for ERA.",
		expected = "Damage/Overkill/Loss plus RNG draws consumed and recorded ACE.HE/Remove/EmitSound side effects.",
		matrix = "#{materials} materials x #{types} types x #{scenarios} scenarios x #{rolls} roll scripts",
	}),
	cases = calc_cases,
}, false)

-- ---------------------------------------------------------------------------
-- ACE_RoundImpact: damage + ricochet + post-penetration + prop health update
-- ---------------------------------------------------------------------------

local IMPACT_TYPES = {
	{ type = "AP", ricochet = 53, limit_vel = 750, shove = 0.2, detonator = nil },
	{ type = "APHE", ricochet = 54, limit_vel = 700, shove = 0.1, detonator = nil },
	{ type = "HE", ricochet = 70, limit_vel = 100, shove = 0.1, detonator = 70 },
	{ type = "HEAT", ricochet = 80, limit_vel = 100, shove = 0.1, detonator = 80 },
	{ type = "HESH", ricochet = 62, limit_vel = 100, shove = 0.1, detonator = 62 },
}
local IMPACT_SCENARIOS = {
	{ name = "I1_80mm_0deg", armor = 80, angle = 0, speed_mps = 900, mass_kg = 15, health = 100, ricochets = 0 },
	{ name = "I2_120mm_30deg", armor = 120, angle = 30, speed_mps = 700, mass_kg = 15, health = 100, ricochets = 0 },
	{ name = "I3_50mm_85deg", armor = 50, angle = 85, speed_mps = 500, mass_kg = 10, health = 100, ricochets = 0 },
	{ name = "I4_200mm_0deg", armor = 200, angle = 0, speed_mps = 400, mass_kg = 5, health = 100, ricochets = 0 },
	{ name = "I5_30mm_kill", armor = 30, angle = 0, speed_mps = 900, mass_kg = 15, health = 0.1, ricochets = 0 },
	{ name = "I6_50mm_85deg_ricochet_cap", armor = 50, angle = 85, speed_mps = 500, mass_kg = 10, health = 100, ricochets = 5 },
	{ name = "I7_50mm_85deg_missile_gun", armor = 50, angle = 85, speed_mps = 500, mass_kg = 10, health = 100, ricochets = 0, gun_is_missile = true },
}
local IMPACT_ROLLS = {
	{ name = "low_rico_hi", rolls = { 0.0, 0.0, 0.99 } },
	{ name = "breachfail_geo_pen_rico_hi", rolls = { 0.999, 0.0, 0.99 } },
	{ name = "fail_rico_hi", rolls = { 0.999, 0.999, 0.99 } },
	{ name = "low_rico_lo", rolls = { 0.0, 0.0, 0.01 } },
}

local impact_cases = json.array({})

local function run_impact_case(id, material_id, type_spec, scenario, roll_script)
	local armor = scenario.armor
	local caliber_cm = 10
	local pen_area = calc_pen_area(caliber_cm)
	local speed_in_per_sec = scenario.speed_mps * 39.37
	local energy = ACE_Kinetic(speed_in_per_sec, scenario.mass_kg, type_spec.limit_vel)

	local angle = math.rad(scenario.angle)
	local normal = Vector(0, 0, 1)
	local flight = Vector(-math.sin(angle), 0, -math.cos(angle))
	local angle_deg = ACE_GetHitAngle(normal, flight)

	local bullet = {
		Ricochets = scenario.ricochets or 0,
		Caliber = caliber_cm,
		Ricochet = type_spec.ricochet,
		LimitVel = type_spec.limit_vel,
		ShovePower = type_spec.shove,
		Flight = flight,
		PenArea = pen_area,
		Type = type_spec.type,
		Filter = {},
	}
	if type_spec.detonator then bullet.DetonatorAngle = type_spec.detonator end
	if scenario.gun_is_missile then
		bullet.Gun = { GetClass = function() return "ace_missile" end }
	end

	local ent = make_entity(material_id, armor, 0, scenario.health, 100)
	-- make_entity defaults MaxHealth to 100 and MaxArmour to armour.
	he_calls = {}
	ACE.ERABoomPerTick = 0

	local hitpos = Vector(0, 0, 0)
	local result, draws = run_with_rolls(id, roll_script.rolls, function()
		return ACE_RoundImpact(bullet, speed_in_per_sec, energy, ent, hitpos, normal, 0)
	end)
	ACE.ERABoomPerTick = 0

	local post = result.PostPenetration
	return {
		id = id,
		scenario = scenario.name,
		inputs = {
			material = material_id,
			round_type = type_spec.type,
			armor_mm = armor,
			max_armour_mm = armor,
			ductility = 0,
			health = scenario.health,
			max_health = 100,
			angle_deg = angle_deg,
			pen_area = pen_area,
			energy_kinetic = energy.Kinetic,
			energy_momentum = energy.Momentum,
			energy_penetration = energy.Penetration,
			speed_in_per_sec = speed_in_per_sec,
			bullet_caliber_cm = caliber_cm,
			bullet_ricochet_angle = type_spec.ricochet,
			bullet_limit_vel_mps = type_spec.limit_vel,
			bullet_has_detonator_angle = type_spec.detonator ~= nil,
			bullet_detonator_angle = type_spec.detonator or 0,
			bullet_shove_power = type_spec.shove,
			bullet_ricochets = scenario.ricochets or 0,
			gun_is_missile = scenario.gun_is_missile == true,
			era_explosions_this_tick = 0,
			rolls = to_array(roll_script.rolls),
		},
		expected = {
			damage = result.Damage,
			overkill = result.Overkill,
			loss = result.Loss,
			kill = result.Kill,
			ricochet = result.Ricochet,
			ricochet_selected = result.RicochetSelected,
			ricochets_after = bullet.Ricochets,
			health_after = ent.ACF.Health,
			armour_after = ent.ACF.Armour,
			rng_draws = draws,
			effects = effects_for(ent),
			post = {
				continue_ = post.Continue,
				loss = post.Loss,
				remaining = post.Remaining,
				incoming_kinetic = post.IncomingKinetic,
				incoming_penetration = post.IncomingPenetration,
				spent_kinetic = post.SpentKinetic,
				remaining_kinetic = post.RemainingKinetic,
				remaining_penetration = post.RemainingPenetration,
			},
		},
	}
end

for _, material_id in ipairs(MATERIAL_IDS) do
	for _, type_spec in ipairs(IMPACT_TYPES) do
		for _, scenario in ipairs(IMPACT_SCENARIOS) do
			for _, roll_script in ipairs(IMPACT_ROLLS) do
				local id = string.format("impact/%s/%s/%s/%s", material_id, type_spec.type, scenario.name, roll_script.name)
				impact_cases[#impact_cases + 1] = run_impact_case(id, material_id, type_spec, scenario, roll_script)
			end
		end
	end
end

write_fixture("round_impact_cases.json", {
	meta = make_meta({
		description = "ACE_RoundImpact with ACE_Damage routed through ACE_PropDamage (real armor resolution + plate health/armour update) and engine-only side effects stubbed.",
		notes = "Angle is computed with ACE_GetHitAngle from HitNormal (0,0,1) and Bullet.Flight. The ricochet roll is the final math.random() draw of the case.",
	}),
	cases = impact_cases,
}, false)

-- ---------------------------------------------------------------------------
-- Spall parameters (ACE_Spall pure prefix)
-- ---------------------------------------------------------------------------

local spall_cases = json.array({})
__aceSpallCapture = nil
local spall_capture
local function set_spall_capture(result) spall_capture = result end
__aceSpallCapture = function(result) spall_capture = result end

do
	local function spall_case(id, material_id, spent_kinetic, caliber_cm, spalling, spall_mult)
		spall_capture = nil
		he_calls = {}
		ACE.Spalling = spalling
		ACE.SpallMult = spall_mult
		ACE.KEtoSpall = 1
		ACE.CurSpallIndex = 0
		ACE.SpallTraces = {}
		local ok, err = pcall(ACE_Spall, Vector(0, 0, 0), Vector(1, 0, 0), {}, spent_kinetic, caliber_cm, 0, nil, material_id)
		if not ok then error("spall case " .. id .. ": " .. tostring(err), 0) end
		local expected
		if not spall_capture then
			expected = { enabled = false }
		elseif spall_capture.Spall <= 0 then
			expected = { enabled = true, count = 0, no_effect = true }
		else
			expected = {
				enabled = true,
				count = spall_capture.Spall,
				total_weight = spall_capture.TotalWeight,
				spall_weight = spall_capture.SpallWeight,
				spall_velocity = spall_capture.SpallVel,
				spall_area = spall_capture.SpallArea,
				spall_energy_kinetic = spall_capture.SpallEnergyKinetic,
				spall_energy_momentum = spall_capture.SpallEnergyMomentum,
				spall_energy_penetration = spall_capture.SpallEnergyPenetration,
			}
		end
		return {
			id = id,
			inputs = {
				material = material_id,
				spent_kinetic = spent_kinetic,
				caliber_cm = caliber_cm,
				spalling = spalling,
				spall_mult = spall_mult,
				ke_to_spall = 1,
			},
			expected = expected,
		}
	end

	for _, material_id in ipairs(MATERIAL_IDS) do
		for _, ke in ipairs({ 10, 100, 500, 2000 }) do
			for _, caliber in ipairs({ 3.5, 5, 10, 20 }) do
				local id = string.format("spall/%s/ke%s/cal%s/mul1", material_id, tostring(ke), tostring(caliber))
				spall_cases[#spall_cases + 1] = spall_case(id, material_id, ke, caliber, true, 1)
			end
		end
	end
	-- Global SpallMult convar variations.
	for _, mul in ipairs({ 2, 5 }) do
		for _, material_id in ipairs({ "RHA", "DU", "Rub" }) do
			for _, caliber in ipairs({ 5, 10, 20 }) do
				local id = string.format("spall/%s/ke500/cal%s/mul%s", material_id, tostring(caliber), tostring(mul))
				spall_cases[#spall_cases + 1] = spall_case(id, material_id, 500, caliber, true, mul)
			end
		end
	end
	-- Toggle and small-caliber edge cases.
	spall_cases[#spall_cases + 1] = spall_case("spall/RHA/ke500/cal10/spalling-off", "RHA", 500, 10, false, 1)
	spall_cases[#spall_cases + 1] = spall_case("spall/RHA/ke500/cal3/below-min-caliber", "RHA", 500, 3, true, 1)
	spall_cases[#spall_cases + 1] = spall_case("spall/RHA/ke0/cal10/zero-ke", "RHA", 0, 10, true, 1)
	spall_cases[#spall_cases + 1] = spall_case("spall/Rub/ke500/cal3.5/tiny-mult", "Rub", 500, 3.5, true, 1)

	ACE.SpallMult = 1
	ACE.Spalling = true
end

write_fixture("spall_cases.json", {
	meta = make_meta({
		description = "ACE_Spall parameter math (count, total weight, spall weight/velocity/area/energy) from the pure prefix of ACE_Spall, captured before the trace loop.",
		notes = "Spall trace spawning, spread, sound and recursion are engine-side and not part of this fixture.",
	}),
	cases = spall_cases,
}, false)

-- ---------------------------------------------------------------------------
-- HE initial explosion metrics (ACE_HE pure prefix)
-- ---------------------------------------------------------------------------

local he_metric_cases = json.array({})
__aceHeCapture = nil
local he_capture
__aceHeCapture = function(result) he_capture = result end

do
	for _, filler in ipairs({ 0.01, 0.1, 0.5, 1, 5, 20, 100 }) do
		for _, frag in ipairs({ 1, 5, 20 }) do
			he_capture = nil
			local ok, err = pcall(ACE_HE, Vector(0, 0, 0), nil, filler, frag, nil, nil, nil, nil)
			if not ok then error("he metrics case: " .. tostring(err), 0) end
			assert(he_capture, "ACE_HE capture hook did not fire")
			he_metric_cases[#he_metric_cases + 1] = {
				id = string.format("he_metrics/filler%s/frag%s", tostring(filler), tostring(frag)),
				inputs = { filler_mass_kg = filler, frag_mass_kg = frag },
				expected = {
					radius_source_units = he_capture.Radius,
					power_kj = he_capture.Power,
					amp = he_capture.Amp,
					fragments = he_capture.Fragments,
					frag_weight_kg = he_capture.FragWeight,
					frag_velocity = he_capture.FragVel,
					frag_area = he_capture.FragArea,
				},
			}
		end
	end
end
__aceHeCapture = nil

write_fixture("he_metrics_cases.json", {
	meta = make_meta({
		description = "Initial ACE.HE metrics: Radius = ACE.CalculateHERadius(FillerMass), Power, Amp, Fragments, FragWeight, FragVel, FragArea captured from the unmodified ACE_HE prefix.",
		notes = "Blast-radius target loop, traces, falloff and fragment damage application are engine-side and not in this file.",
	}),
	cases = he_metric_cases,
}, false)

-- ---------------------------------------------------------------------------
-- ACE_SquishyDamage math (players/NPCs in HE and direct player hits)
-- ---------------------------------------------------------------------------
-- Runs the real ACE_SquishyDamage from sv_acfbase.lua against a fake squishy
-- target. The fake target is not a "player" (IsPlayer -> false), so ACE's
-- BodyArmor = 3*(1+Armor/100) thickness is 0; the S&box port deliberately
-- passes bodyArmorMm = 0 because stock Player.OnDamage applies flat
-- Player.Armour, and supplies body armor through that system instead.
-- ACE_SquishyDamage ends with ACE.CalcDamage against a dummy RHA target
-- (BoneArmor + FleshThickness) purely for HitRes.Loss; that call is stubbed to
-- capture the dummy armor and avoid engine material/RNG dependencies.

local squishy_cases = json.array({})

local function add_squishy_case(id, region_name, region, bone, mass, max_health, kinetic, penetration, fr_area, round_type)
	local ent = {
		__lastDamage = nil,
		__takeDamageCalls = 0,
	}
	function ent:GetPhysicsObject()
		return { GetMass = function() return mass end }
	end
	function ent:GetMaxHealth() return max_health end
	function ent:IsPlayer() return false end
	function ent:TakeDamage(amount, inflictor, attacker)
		self.__takeDamageCalls = self.__takeDamageCalls + 1
		self.__lastDamage = amount
	end

	local energy = { Kinetic = kinetic, Momentum = 0, Penetration = penetration }
	local dummy = {}
	ACE.CalcDamage = function(target, en, fa, angle, typ)
		dummy.armor = target.ACF.Armour
		dummy.frArea = fa
		dummy.angle = angle
		dummy.type = typ
		return { Damage = 0, Overkill = 0, Loss = 0, Kill = false }
	end
	local ok, err = pcall(ACE_SquishyDamage, ent, energy, fr_area, 0, nil, bone, nil, round_type)
	ACE.CalcDamage = nil
	if not ok then error("squishy case " .. id .. ": " .. tostring(err), 0) end
	assert(ent.__takeDamageCalls == 1, "squishy case " .. id .. ": TakeDamage not called once")
	assert(dummy.armor ~= nil, "squishy case " .. id .. ": ACE.CalcDamage dummy target not captured")

	squishy_cases[#squishy_cases + 1] = {
		id = "squishy/" .. id,
		inputs = {
			region_name = region_name,
			region = region,
			bone = bone,
			mass_kg = mass,
			max_health = max_health,
			energy = { kinetic = kinetic, momentum = 0, penetration = penetration },
			fr_area_cm2 = fr_area,
			round_type = round_type,
		},
		expected = {
			damage = ent.__lastDamage,
			dummy_armor_mm = dummy.armor,
		},
	}
end

-- Torso (ACE Bone 0): low / partial / full penetration, blast-like and frag-like.
add_squishy_case("torso_below_armor", "torso", 0, 0, 90, 100, 0, 1.0, 1, "AP")
add_squishy_case("torso_partial", "torso", 0, 0, 90, 100, 0, 4.5, 10, "AP")
add_squishy_case("torso_full_kinetic", "torso", 0, 0, 90, 100, 5.0, 100, 50, "AP")
add_squishy_case("torso_body_bone2", "torso", 0, 2, 90, 100, 0, 4.5, 10, "AP")
add_squishy_case("torso_body_bone3", "torso", 0, 3, 90, 100, 0, 4.5, 10, "AP")
add_squishy_case("torso_blast_like", "torso", 0, 0, 90, 100, 0, 3300, 120, "HE")
add_squishy_case("torso_frag_like", "torso", 0, 0, 90, 100, 64, 302, 100, "Frag")
add_squishy_case("torso_high_health", "torso", 0, 0, 90, 200, 0, 100, 50, "AP")
add_squishy_case("torso_light_target", "torso", 0, 0, 45, 100, 0, 1.25, 5, "AP")
add_squishy_case("torso_heavy_target", "torso", 0, 0, 180, 100, 0, 2.3, 5, "AP")
add_squishy_case("torso_tiny_fr_area", "torso", 0, 0, 90, 100, 0.01, 10, 0.001, "AP")

-- Head (ACE Bone 1): skull armor and the x2.5 multiplier.
add_squishy_case("head_partial", "head", 1, 1, 180, 100, 0, 12.2, 30, "HE")
add_squishy_case("head_full_kinetic", "head", 1, 1, 90, 100, 2.0, 50, 20, "AP")
add_squishy_case("head_below_skull", "head", 1, 1, 90, 100, 0, 3.0, 20, "AP")

-- Arm (ACE Bone 4): no bone armor, x0.5 and MaxHealth*0.2 cap before kinetic.
add_squishy_case("arm_cap", "arm", 2, 4, 90, 100, 0, 300, 100, "AP")
add_squishy_case("arm_cap_with_kinetic", "arm", 2, 4, 90, 100, 8.0, 300, 100, "Frag")
add_squishy_case("arm_partial", "arm", 2, 4, 45, 100, 0, 1.25, 5, "Frag")

-- Leg (ACE Bone 6): x0.7 and MaxHealth*0.3 cap before kinetic.
add_squishy_case("leg_cap", "leg", 3, 6, 90, 60, 0, 300, 100, "AP")
add_squishy_case("leg_cap_with_kinetic", "leg", 3, 6, 90, 60, 3.0, 300, 100, "Frag")
add_squishy_case("leg_partial", "leg", 3, 6, 180, 100, 0, 9.0, 20, "AP")

write_fixture("squishy_cases.json", {
	meta = make_meta({
		description = "ACE_SquishyDamage damage amount and dummy-target armor (BoneArmor + FleshThickness) captured from the unmodified sv_acfbase.lua function for a non-player squishy target (BodyArmor 0).",
		notes = "The S&box mapping delegates Player.Armour to stock Player.OnDamage and calls AceDamageSquishy with bodyArmorMm = 0. Region values are port regions: 0 torso, 1 head, 2 arm, 3 leg; the bone input records the upstream ACE Bone used (0 body, 1 head, 4 arm, 6 leg).",
	}),
	cases = squishy_cases,
}, false)

-- ---------------------------------------------------------------------------
-- Round conversions: BASE/AP/HE/APHE
-- ---------------------------------------------------------------------------

local function add_synthetic_guns()
	local function add(id, data)
		ACE.Weapons.Guns[id] = data
	end
	add("test_minproj_round", {
		id = "test_minproj_round", gunclass = "C", caliber = 7.5,
		round = { maxlength = 80, propweight = 4.0, minprojratio = 2.0 },
	})
	add("test_minproj_gun", {
		id = "test_minproj_gun", gunclass = "C", caliber = 7.5,
		round = { maxlength = 80, propweight = 4.0 }, minprojratio = 1.8,
	})
	add("test_minproj_length", {
		id = "test_minproj_length", gunclass = "C", caliber = 9.0,
		round = { maxlength = 70, propweight = 6.0, minprojlength = 25 },
	})
	add("test_ac", {
		id = "test_ac", gunclass = "AC", caliber = 3.0,
		round = { maxlength = 120, propweight = 0.6 },
	})
	add("test_rac", {
		id = "test_rac", gunclass = "RAC", caliber = 4.0,
		round = { maxlength = 140, propweight = 1.2 },
	})
	add("test_sa", {
		id = "test_sa", gunclass = "SA", caliber = 2.0,
		round = { maxlength = 90, propweight = 0.35 },
	})
	add("test_mg", {
		id = "test_mg", gunclass = "MG", caliber = 1.27,
		round = { maxlength = 60, propweight = 0.08 },
	})
end
add_synthetic_guns()

local GUN_IDS = { "37mmC", "100mmC", "120mmC", "test_minproj_round", "test_minproj_gun", "test_minproj_length" }

local function gun_definition(gun_id)
	local gun = assert(ACE.Weapons.Guns[gun_id], "unknown gun " .. gun_id)
	local class = ACE.Classes.GunClass[gun.gunclass] or {}
	local round = assert(gun.round, "gun " .. gun_id .. " has no round table")
	local def = {
		id = gun_id,
		gun_class_id = gun.gunclass,
		class_type = class.type or "Gun",
		caliber_cm = gun.caliber,
		max_length_cm = round.maxlength,
		prop_weight_kg = round.propweight,
	}
	if round.minprojlength then def.round_min_proj_length_cm = round.minprojlength end
	if round.minprojratio then def.round_min_proj_ratio = round.minprojratio end
	if gun.minprojlength then def.min_proj_length_cm = gun.minprojlength end
	if gun.minprojratio then def.min_proj_ratio = gun.minprojratio end
	return def
end

local function convert_round(kind, gun_id, player)
	local proto = assert(ACE.RoundTypes[kind], "unknown round " .. kind)
	local player_data = {
		Id = gun_id,
		Type = kind,
		PropLength = player.prop_length_cm or 0,
		ProjLength = player.proj_length_cm or 0,
		Tracer = player.tracer or 0,
		TwoPiece = player.two_piece or 0,
	}
	local isSubcal = kind == "APDS" or kind == "APFSDS" or kind == "HVAP"
	if kind == "FL" then
		if player.flechette_count ~= nil then player_data.Data5 = player.flechette_count end
		if player.flechette_spread ~= nil then player_data.Data6 = player.flechette_spread end
	elseif isSubcal then
		if player.subcal_mult ~= nil then player_data.Data5 = player.subcal_mult end
	elseif kind == "THEAT" or kind == "THEATFS" then
		if player.filler_volume ~= nil then player_data.Data5 = player.filler_volume end
		if player.cone_angle ~= nil then player_data.Data6 = player.cone_angle end
		if player.cone_angle2 ~= nil then player_data.Data13 = player.cone_angle2 end
		if player.he_allocation ~= nil then player_data.Data14 = player.he_allocation end
	elseif kind == "HEAT" or kind == "HEATFS" then
		if player.filler_volume ~= nil then player_data.Data5 = player.filler_volume end
		if player.cone_angle ~= nil then player_data.Data6 = player.cone_angle end
	else
		if player.filler_volume ~= nil then player_data.Data5 = player.filler_volume end
		if player.det_delay ~= nil then player_data.Data6 = player.det_delay end
	end
	local data = assert(proto.convert(nil, player_data), "convert returned nil")
	return data
end

local function round_spec(kind)
	local proto = assert(ACE.RoundTypes[kind], "unknown round " .. kind)
	local player = { prop_length_cm = 30, proj_length_cm = 60 }
	if kind == "HE" then player.filler_volume = 100 end
	if kind == "APHE" then player.filler_volume = 100; player.det_delay = 0 end
	if kind == "HEAT" or kind == "HEATFS" then player.filler_volume = 100; player.cone_angle = 45 end
	if kind == "THEAT" or kind == "THEATFS" then player.filler_volume = 100; player.cone_angle = 45; player.cone_angle2 = 30; player.he_allocation = 0.5 end
	if kind == "HESH" then player.filler_volume = 100 end
	if kind == "HP" then player.filler_volume = 100 end
	if kind == "FL" then player.flechette_count = 10; player.flechette_spread = 5 end
	local data = convert_round(kind, "100mmC", player)
	return {
		round_type = kind,
		netid = proto.netid,
		name = proto.name,
		model = proto.model,
		desc = proto.desc,
		limit_vel_mps = data.LimitVel,
		ricochet_angle = data.Ricochet,
		has_detonator_angle = data.DetonatorAngle ~= nil,
		detonator_angle = data.DetonatorAngle or 0,
		shove_power = data.ShovePower,
		ket_transfert = data.KETransfert,
	}
end

local round_guns = json.array({})
for _, gun_id in ipairs(GUN_IDS) do
	round_guns[#round_guns + 1] = gun_definition(gun_id)
end
local SUBCAL_GUN_IDS = { "100mmC", "test_ac", "test_rac", "test_sa", "test_mg" }
for _, gun_id in ipairs(SUBCAL_GUN_IDS) do
	if gun_id ~= "100mmC" then
		round_guns[#round_guns + 1] = gun_definition(gun_id)
	end
end

local round_cases = json.array({})

local function add_round_case(kind, gun_id, player)
	local data = convert_round(kind, gun_id, player)
	local proto = ACE.RoundTypes[kind]
	local display = proto.getDisplayData(data)
	local player_json = {
		prop_length_cm = player.prop_length_cm,
		proj_length_cm = player.proj_length_cm,
		tracer = player.tracer or 0,
		two_piece = player.two_piece or 0,
	}
	if player.filler_volume ~= nil then player_json.filler_volume = player.filler_volume end
	if player.det_delay ~= nil then player_json.det_delay = player.det_delay end
	if player.cone_angle ~= nil then player_json.cone_angle = player.cone_angle end
	if player.cone_angle2 ~= nil then player_json.cone_angle2 = player.cone_angle2 end
	if player.he_allocation ~= nil then player_json.he_allocation = player.he_allocation end
	if player.subcal_mult ~= nil then player_json.subcal_mult = player.subcal_mult end
	if player.flechette_count ~= nil then player_json.flechette_count = player.flechette_count end
	if player.flechette_spread ~= nil then player_json.flechette_spread = player.flechette_spread end

	local parts = { kind, gun_id, "prop", tostring(player.prop_length_cm), "proj", tostring(player.proj_length_cm) }
	if player.tracer and player.tracer > 0 then parts[#parts + 1] = "tracer" .. tostring(player.tracer) end
	if player.two_piece and player.two_piece > 0 then parts[#parts + 1] = "two" end
	if player.filler_volume ~= nil then parts[#parts + 1] = "filler" .. tostring(player.filler_volume) end
	if player.det_delay ~= nil then parts[#parts + 1] = "det" .. tostring(player.det_delay) end
	if player.cone_angle ~= nil then parts[#parts + 1] = "cone" .. tostring(player.cone_angle) end
	if player.cone_angle2 ~= nil then parts[#parts + 1] = "cone2" .. tostring(player.cone_angle2) end
	if player.he_allocation ~= nil then parts[#parts + 1] = "alloc" .. tostring(player.he_allocation) end
	if player.subcal_mult ~= nil then parts[#parts + 1] = "subcal" .. tostring(player.subcal_mult) end
	if player.flechette_count ~= nil then parts[#parts + 1] = "count" .. tostring(player.flechette_count) end
	if player.flechette_spread ~= nil then parts[#parts + 1] = "spread" .. tostring(player.flechette_spread) end
	round_cases[#round_cases + 1] = {
		id = table.concat(parts, "/"),
		round_type = kind,
		gun_id = gun_id,
		player = player_json,
		expected = primitive_fields(data),
		display = primitive_fields(display),
	}
end

-- AP
local ap_players = {
	{ prop_length_cm = 0, proj_length_cm = 0 },
	{ prop_length_cm = 10, proj_length_cm = 20 },
	{ prop_length_cm = 30, proj_length_cm = 60 },
	{ prop_length_cm = 40, proj_length_cm = 80, tracer = 1, two_piece = 0 },
	{ prop_length_cm = 20, proj_length_cm = 80, tracer = 10, two_piece = 1 },
	{ prop_length_cm = 500, proj_length_cm = 500 },
}
for _, gun_id in ipairs(GUN_IDS) do
	for _, player in ipairs(ap_players) do
		add_round_case("AP", gun_id, player)
	end
end

-- HE
local he_bases = {
	{ prop_length_cm = 0, proj_length_cm = 0 },
	{ prop_length_cm = 10, proj_length_cm = 60 },
	{ prop_length_cm = 30, proj_length_cm = 60 },
	{ prop_length_cm = 500, proj_length_cm = 500 },
}
for _, gun_id in ipairs(GUN_IDS) do
	for _, base in ipairs(he_bases) do
		for _, filler in ipairs({ 0, 100, 10000 }) do
			local player = {}
			for k, v in pairs(base) do player[k] = v end
			player.filler_volume = filler
			add_round_case("HE", gun_id, player)
		end
	end
end

-- APHE
local aphe_bases = {
	{ prop_length_cm = 0, proj_length_cm = 0 },
	{ prop_length_cm = 10, proj_length_cm = 60 },
	{ prop_length_cm = 30, proj_length_cm = 60 },
	{ prop_length_cm = 500, proj_length_cm = 500 },
}
for _, gun_id in ipairs(GUN_IDS) do
	for _, base in ipairs(aphe_bases) do
		for _, filler in ipairs({ 0, 10000 }) do
			for _, det in ipairs({ 0, 2.5 }) do
				local player = {}
				for k, v in pairs(base) do player[k] = v end
				player.filler_volume = filler
				player.det_delay = det
				add_round_case("APHE", gun_id, player)
			end
		end
	end
end

-- HEAT family
for _, kind in ipairs({ "HEAT", "HEATFS" }) do
	for _, gun_id in ipairs({ "100mmC", "37mmC" }) do
		for _, base in ipairs({ { prop_length_cm = 30, proj_length_cm = 60 }, { prop_length_cm = 10, proj_length_cm = 40 } }) do
			for _, filler in ipairs({ 0, 2000 }) do
				for _, cone in ipairs({ 0, 45, 80 }) do
					local player = {}
					for k, v in pairs(base) do player[k] = v end
					player.filler_volume = filler
					player.cone_angle = cone
					add_round_case(kind, gun_id, player)
				end
			end
		end
	end
	add_round_case(kind, "100mmC", { prop_length_cm = 0, proj_length_cm = 0, filler_volume = 0, cone_angle = 45 })
end

-- THEAT family (tandem cones + HE allocation)
for _, kind in ipairs({ "THEAT", "THEATFS" }) do
	for _, gun_id in ipairs({ "100mmC", "37mmC" }) do
		for _, combo in ipairs({
			{ cone_angle = 45, cone_angle2 = 30, he_allocation = 0.5 },
			{ cone_angle = 0, cone_angle2 = 0, he_allocation = 0 },
			{ cone_angle = 60, cone_angle2 = 20, he_allocation = 0.25 },
		}) do
			local player = { prop_length_cm = 30, proj_length_cm = 60, filler_volume = 2000 }
			for k, v in pairs(combo) do player[k] = v end
			add_round_case(kind, gun_id, player)
		end
		add_round_case(kind, gun_id, { prop_length_cm = 30, proj_length_cm = 60, filler_volume = 0, cone_angle = 45, cone_angle2 = 45, he_allocation = 0.5 })
	end
end

-- APDS / APFSDS (subcaliber multiplier per gun class)
for _, kind in ipairs({ "APDS", "APFSDS" }) do
	for _, gun_id in ipairs(SUBCAL_GUN_IDS) do
		for _, base in ipairs({ { prop_length_cm = 30, proj_length_cm = 60 }, { prop_length_cm = 50, proj_length_cm = 80 } }) do
			for _, subcal in ipairs({ false, 0.3, 0.8 }) do
				local player = {}
				for k, v in pairs(base) do player[k] = v end
				if subcal ~= false then player.subcal_mult = subcal end
				add_round_case(kind, gun_id, player)
			end
		end
	end
end

-- HVAP
for _, gun_id in ipairs({ "100mmC", "test_ac" }) do
	for _, subcal in ipairs({ false, 0.5 }) do
		local player = { prop_length_cm = 30, proj_length_cm = 60 }
		if subcal ~= false then player.subcal_mult = subcal end
		add_round_case("HVAP", gun_id, player)
	end
end

-- HESH
for _, gun_id in ipairs({ "100mmC", "37mmC" }) do
	for _, base in ipairs({ { prop_length_cm = 30, proj_length_cm = 60 }, { prop_length_cm = 10, proj_length_cm = 60 } }) do
		for _, filler in ipairs({ 0, 2000 }) do
			local player = {}
			for k, v in pairs(base) do player[k] = v end
			player.filler_volume = filler
			add_round_case("HESH", gun_id, player)
		end
	end
end

-- HP (cavity volume in filler_volume slot)
for _, gun_id in ipairs({ "100mmC", "37mmC" }) do
	for _, cav in ipairs({ 0, 1000, 10000 }) do
		add_round_case("HP", gun_id, { prop_length_cm = 30, proj_length_cm = 60, filler_volume = cav })
	end
end

-- FL (flechette bundle; LengthAdj 0.5 in ACE convert)
for _, gun_id in ipairs({ "100mmC", "37mmC" }) do
	for _, combo in ipairs({
		{ flechette_count = 0, flechette_spread = 0 },
		{ flechette_count = 10, flechette_spread = 5 },
		{ flechette_count = 50, flechette_spread = 30 },
	}) do
		local player = { prop_length_cm = 30, proj_length_cm = 60 }
		for k, v in pairs(combo) do player[k] = v end
		add_round_case("FL", gun_id, player)
	end
end

write_fixture("round_convert_cases.json", {
	meta = make_meta({
		description = "ACE.RoundTypes[*].convert(PlayerData) plus getDisplayData(Data) for all ported round types, run through ACE_RoundBaseGunpowder/guns under the shim (SERVER realm).",
		notes = "expected contains the primitive fields ACE returns from convert (Data merged with ServerData Id/Type); display contains getDisplayData's fields.",
	}),
	guns = round_guns,
	cases = round_cases,
}, false)

local rounds_ref = json.array({})
for _, kind in ipairs({ "AP", "HE", "APHE", "HEAT", "HEATFS", "THEAT", "THEATFS", "APDS", "APFSDS", "HVAP", "HESH", "HP", "FL" }) do
	rounds_ref[#rounds_ref + 1] = round_spec(kind)
end

write_fixture("rounds_reference.json", {
	meta = make_meta({
		description = "Round metadata and spec fields observable on ACE round conversion output (used to generate the C# round spec data).",
	}),
	rounds = rounds_ref,
}, true)

-- ---------------------------------------------------------------------------
-- Ammo capacity: ACE_AmmoCapacity (menu version) over Shell* crates
-- ---------------------------------------------------------------------------

do
	acemenupanel = { AmmoData = { Data = { id = "100mmC" }, Id = "Shell100mm" } }
	local cases = json.array({})
	local case_defs = {
		{ gun = "100mmC", crate = "Shell100mm", player = { prop_length_cm = 30, proj_length_cm = 60 } },
		{ gun = "100mmC", crate = "Shell100mm", player = { prop_length_cm = 30, proj_length_cm = 60, two_piece = 1 } },
		{ gun = "100mmC", crate = "Shell75mm", player = { prop_length_cm = 30, proj_length_cm = 60 } },
		{ gun = "37mmC", crate = "Shell120mm", player = { prop_length_cm = 20, proj_length_cm = 40 } },
		{ gun = "120mmC", crate = "Shell120mm", player = { prop_length_cm = 50, proj_length_cm = 70, two_piece = 1 } },
		{ gun = "120mmC", crate = "Shell170mm", player = { prop_length_cm = 60, proj_length_cm = 80 } },
		{ gun = "100mmC", crate = "Shell140mm", player = { prop_length_cm = 40, proj_length_cm = 80, two_piece = 1 } },
		{ gun = "37mmC", crate = "Shell75mm", player = { prop_length_cm = 10, proj_length_cm = 30 } },
	}
	for i, def in ipairs(case_defs) do
		local data = convert_round("AP", def.gun, def.player)
		local crate = assert(ACE.Weapons.Ammo[def.crate], "missing crate def " .. def.crate)
		local gun = ACE.Weapons.Guns[def.gun]
		acemenupanel.AmmoData.Data.id = def.gun
		acemenupanel.AmmoData.Id = def.crate
		local cap, rofNerf, twoPieceUsed = ACE_AmmoCapacity(data)
		local toInch = 2.54
		cases[#cases + 1] = {
			id = string.format("capacity/%s/%s/case%d", def.crate, def.gun, i),
			inputs = {
				dim_x_in = crate.Lenght,
				dim_y_in = crate.Width,
				dim_z_in = crate.Height,
				shell_width_in = gun.caliber / ACE.AmmoWidthMul / toInch,
				shell_length_in = ((data.PropLength or 0) + (data.ProjLength or 0)) / ACE.AmmoLengthMul / toInch,
				caliber_cm = gun.caliber,
				two_piece_wanted = (data.TwoPiece or 0) > 0,
				is_missile = false,
			},
			expected = {
				capacity = cap,
				two_piece_used = twoPieceUsed and true or false,
			},
		}
	end
	write_fixture("ammo_capacity_cases.json", {
		meta = make_meta({
			description = "ACE_AmmoCapacity (ace_roundfunctions.lua) evaluated with ACE.Weapons.Ammo Shell* crate definitions from lua/acf/shared/ammocrates/ammocrates.lua.",
		}),
		cases = cases,
	}, false)
end

-- ---------------------------------------------------------------------------
-- Missiles: spec dump + flight/fuse reference goldens (task-33)
-- Simplified dumb-fire step mirroring ace_missile Think order:
-- kick -> boost -> motor -> gravity -> integrate -> drag (fin alignment and
-- guidance intentionally excluded; thrust along velocity direction).
-- ---------------------------------------------------------------------------

local function missile_spec(gun)
	local round = gun.round or {}
	local cls = ACE.Classes.GunClass[gun.gunclass] or {}
	local guidance = {}
	for _, v in ipairs(gun.guidance or {}) do guidance[#guidance + 1] = v end
	local fuses = {}
	for _, v in ipairs(gun.fuses or {}) do fuses[#fuses + 1] = v end
	local racks = {}
	for k in pairs(gun.racks or {}) do racks[#racks + 1] = tostring(k) end
	table.sort(racks)
	-- Ammo types this missile class may be fed (ACE.AmmoBlacklist[round] must
	-- not contain the missile class). Runtime rounds in display order.
	local allowed_rounds = {}
	for _, round_type in ipairs({ "AP", "APHE", "APDS", "APFSDS", "HVAP", "HP", "HE", "HESH", "HEAT", "HEATFS", "THEAT", "THEATFS", "FL" }) do
		if ACE.RoundTypes[round_type] then
			local blocked = false
			for _, blocked_class in ipairs(ACE.AmmoBlacklist[round_type] or {}) do
				if blocked_class == gun.gunclass then blocked = true break end
			end
			if not blocked then allowed_rounds[#allowed_rounds + 1] = round_type end
		end
	end
	return {
		id = gun.id,
		name = gun.name or "",
		desc = gun.desc or "",
		model = gun.model or "",
		sound = gun.sound or cls.sound or "",
		effect = gun.effect or cls.effect or "",
		gun_class_id = gun.gunclass or "",
		class_type = cls.type or "",
		caliber_cm = gun.caliber or 0,
		weight_kg = gun.weight or 0,
		length_cm = gun.length or 0,
		model_diameter_cm = gun.modeldiameter or 0,
		max_length_cm = round.maxlength or 0,
		prop_weight_kg = round.propweight or 0,
		armour_mm = round.armour or 0,
		turn_rate = round.turnrate or 0,
		fin_efficiency = round.finefficiency or 0,
		thruster_turn_rate = round.thrusterturnrate or 0,
		thrust_mps2 = round.thrust or 0,
		burn_time_s = round.burntime or 0,
		burn_delay_s = round.startdelay or 0,
		launch_kick_mps = round.launchkick or 0,
		boost_accel_mps2 = round.boostacceleration or 0,
		boost_time_s = round.boostertime or 0,
		boost_delay_s = round.boostdelay or 0,
		fuse_time_s = round.fusetime or 0,
		drag_coef = round.dragcoef or 0,
		vel_mul = gun.velmul or 3,
		round_vel_mul = round.velmul or 0,
		arm_delay_s = gun.armdelay or 0,
		reload_delay = round.reloaddelay or 0,
		reload_speed = round.reloadspeed or 0,
		spread_deg = gun.spread or cls.spread or 0,
		rack_model = (round and round.rackmdl) or gun.rackmdl or "",
		guidance = guidance,
		fuses = fuses,
		racks = racks,
		default_rack = gun.rack or "",
		allowed_rounds = allowed_rounds,
	}
end

do
	local specs = {}
	local ids = {}
	for id, gun in pairs(ACE.Weapons.Guns) do
		local cls = ACE.Classes.GunClass[gun.gunclass] or {}
		if cls.type == "missile" then ids[#ids + 1] = id end
	end
	table.sort(ids)
	for _, id in ipairs(ids) do
		specs[#specs + 1] = missile_spec(ACE.Weapons.Guns[id])
	end
	write_fixture("missiles.json", {
		meta = make_meta({
			description = "Missile gun definitions (class type missile) from lua/acf/shared/missiles/*.lua (uar/sam/aam/atgm/asm/arty/bomb/gbu/naval/mininaval/pod); vel_mul is effective MissileVelocityMul fallback chain top. default_rack is the missile's preferred rack; allowed_rounds applies ACE.AmmoBlacklist for the missile class.",
		}),
		missiles = json.array(specs),
	}, true)
	print(string.format("[fixtures] missiles: %d specs", #specs))
end

do
	local racks = {}
	for id, rack in pairs(ACE.Weapons.Racks or {}) do
		local mount_count = 0
		for _ in pairs(rack.mountpoints or {}) do mount_count = mount_count + 1 end
		local mag_size = tonumber(rack.magsize) or mount_count
		if mag_size < 1 then mag_size = 1 end
		local mounts = {}
		for key, mp in pairs(rack.mountpoints or {}) do
			local n = tonumber(string.match(tostring(key), "%d+")) or 0
			mounts[#mounts + 1] = { n = n, x = (mp.pos and mp.pos.x) or 0, y = (mp.pos and mp.pos.y) or 0, z = (mp.pos and mp.pos.z) or 0, sx = (mp.scaledir and mp.scaledir.x) or 0, sy = (mp.scaledir and mp.scaledir.y) or 0, sz = (mp.scaledir and mp.scaledir.z) or 0 }
		end
		table.sort(mounts, function(a, b) return a.n < b.n end)
		local hide_missile = false
		if rack.hidemissile ~= nil then
			hide_missile = rack.hidemissile
		else
			local rack_class = (ACE.Classes.Rack or {})[rack.gunclass]
			if rack_class and rack_class.hidemissile ~= nil then hide_missile = rack_class.hidemissile end
		end
		local mountpoints = {}
		local mountdirs = {}
		for i, m in ipairs(mounts) do mountpoints[i] = { m.x, m.y, m.z }; mountdirs[i] = { m.sx, m.sy, m.sz } end
		racks[#racks + 1] = {
			id = id,
			name = rack.name or "",
			desc = rack.desc or "",
			model = rack.model or "",
			gun_class_id = rack.gunclass or "",
			weight_kg = rack.weight or 0,
			year = rack.year or 0,
			mag_size = mag_size,
			spread_deg = rack.spread or ((ACE.Classes.Rack or {})[rack.gunclass] or {}).spread or (ACE.Classes.GunClass[rack.gunclass] or {}).spread or 0,
			hidemissile = hide_missile,
			mount_count = mount_count,
			mountpoints = mountpoints,
			mountdirs = mountdirs,
		}
	end
	table.sort(racks, function(a, b) return a.id < b.id end)
	write_fixture("racks.json", {
		meta = make_meta({
			description = "Missile rack definitions (lua/acf/shared/missiles/{rack,pod}.lua): preferred rack models and magazine capacities used by the missile menu and rack runtime.",
		}),
		racks = json.array(racks),
	}, true)
	print(string.format("[fixtures] racks: %d specs", #racks))
end

local function ref_flight_case(spec, dirx, diry, dirz, dt, steps, sampleEvery)
	local vx, vy, vz = 0.0, 0.0, 0.0
	local px, py, pz = 0.0, 0.0, 0.0
	local t = 0.0
	local boostLeft = spec.boost_time_s
	local activation = 0.0
	local first = true
	local samples = {}
	local bx, by, bz = dirx, diry, dirz
	local function thrustAlong(accelDt)
		vx = vx + bx * accelDt
		vy = vy + by * accelDt
		vz = vz + bz * accelDt
	end
	local function alignBody(dt)
		local sp = math.sqrt(vx * vx + vy * vy + vz * vz)
		if sp <= 1.0 then return end
		local vdx, vdy, vdz = vx / sp, vy / sp, vz / sp
		local dot = bx * vdx + by * vdy + bz * vdz
		if dot > 1.0 then dot = 1.0 elseif dot < -1.0 then dot = -1.0 end
		local angle = math.acos(dot)
		if angle <= 1e-12 then return end
		local ax, ay, az = by * vdz - bz * vdy, bz * vdx - bx * vdz, bx * vdy - by * vdx
		local alen = math.sqrt(ax * ax + ay * ay + az * az)
		if alen <= 1e-12 then return end
		ax, ay, az = ax / alen, ay / alen, az / alen
		local theta = angle * math.min(1.0, 2.0 * dt)
		local c, sn = math.cos(theta), math.sin(theta)
		local cx, cy, cz = ay * bz - az * by, az * bx - ax * bz, ax * by - ay * bx
		bx, by, bz = bx * c + cx * sn, by * c + cy * sn, bz * c + cz * sn
	end
	for step = 1, steps do
		if first then
			vx = vx + dirx * spec.launch_kick_mps
			vy = vy + diry * spec.launch_kick_mps
			vz = vz + dirz * spec.launch_kick_mps
			first = false
		end
		if boostLeft > 0 and t >= spec.boost_delay_s then
			thrustAlong(spec.boost_accel_mps2 * dt)
			boostLeft = boostLeft - dt
			if boostLeft <= 0 then activation = t + dt end
		end
		local motorT = t - activation
		if motorT > spec.burn_delay_s and motorT < spec.burn_delay_s + spec.burn_time_s then
			thrustAlong(spec.thrust_mps2 * dt)
		end
		vz = vz - 9.8 * dt
		px = px + vx * 39.37 * dt
		py = py + vy * 39.37 * dt
		pz = pz + vz * 39.37 * dt
		do
			local spf = math.sqrt(vx * vx + vy * vy + vz * vz)
			if spf > 0 then
				local vdx, vdy, vdz = vx / spf, vy / spf, vz / spf
				local fdot = bx * vdx + by * vdy + bz * vdz
				if fdot > 1.0 then fdot = 1.0 elseif fdot < -1.0 then fdot = -1.0 end
				local aoa = math.min(math.acos(fdot), 0.785)
				local finAccel = (spf * spf / 25.0) * math.cos(aoa) * spec.fin_efficiency
				vx = vx + (bx - vdx) * finAccel * dt
				vy = vy + (by - vdy) * finAccel * dt
				vz = vz + (bz - vdz) * finAccel * dt
			end
		end
		local sp = math.sqrt(vx * vx + vy * vy + vz * vz)
		if sp > 0 then
			local dragStep = spec.drag_coef * sp * sp * dt
			vx = vx - (vx / sp) * dragStep
			vy = vy - (vy / sp) * dragStep
			vz = vz - (vz / sp) * dragStep
		end
		alignBody(dt)
		t = t + dt
		if step % sampleEvery == 0 or step == steps then
			samples[#samples + 1] = {
				t = t,
				pos_in = json.array({ px, py, pz }),
				vel_mps = json.array({ vx, vy, vz }),
			}
		end
	end
	return samples
end

do
	local wanted = {
		{ id = "SPG-9 ASR", steps = 240 },
		{ id = "FIM-92 SAM", steps = 400 },
		{ id = "AIM-9 AAM", steps = 300 },
	}
	local cases = json.array({})
	for _, def in ipairs(wanted) do
		local gun = assert(ACE.Weapons.Guns[def.id], "missing missile gun " .. def.id)
		local spec = missile_spec(gun)
		local dirs = {
			{ name = "level", x = 1.0, y = 0.0, z = 0.0 },
			{ name = "up10", x = math.cos(math.rad(10)), y = 0.0, z = math.sin(math.rad(10)) },
		}
		for _, dir in ipairs(dirs) do
			cases[#cases + 1] = {
				id = string.format("flight/%s/%s", def.id, dir.name),
				inputs = {
					spec = spec,
					dir = json.array({ dir.x, dir.y, dir.z }),
					dt = 0.05,
					steps = def.steps,
					sample_every = 20,
				},
				expected = { samples = json.array(ref_flight_case(spec, dir.x, dir.y, dir.z, 0.05, def.steps, 20)) },
			}
		end
	end
	write_fixture("missile_flight_cases.json", {
		meta = make_meta({
			description = "Dumb-fire flight reference steps (kick/boost/motor/gravity/integrate/drag) mirroring ace_missile Think order without guidance/fin alignment; positions in Source inches, velocities m/s.",
		}),
		cases = cases,
	}, true)
end

do
	-- Fuse reference: armed = t>=primer; detonate = lifetime expiry OR (armed AND
	-- (impact OR timed expiry OR radio distance OR optical hit)). Contact fuse
	-- itself only arms (payload LOS trace handles contact in ACE Think).
	local function refDetonate(c)
		if c.t > c.activation + c.lifetime then return true end
		if c.t < c.primer then return false end
		if c.impact then return true end
		if c.mode == "Timed" and c.t >= c.timer then return true end
		if c.mode == "Radio" and c.radio_distance ~= nil and c.radio_distance <= c.distance then return true end
		if c.mode == "Optical" and c.optical_hit then return true end
		return false
	end
	local raw = {
		{ id = "contact_unarmed_impact", mode = "Contact", primer = 0.15, timer = 0, lifetime = 60, activation = 0, t = 0.1, impact = true },
		{ id = "contact_armed_impact", mode = "Contact", primer = 0.15, timer = 0, lifetime = 60, activation = 0, t = 0.2, impact = true },
		{ id = "contact_armed_clean", mode = " amplified", primer = 0, timer = 0, lifetime = 60, activation = 0, t = 5, impact = false },
		{ id = "timed_before", mode = "Timed", primer = 0, timer = 10, lifetime = 60, activation = 0, t = 9.95, impact = false },
		{ id = "timed_at", mode = "Timed", primer = 0, timer = 10, lifetime = 60, activation = 0, t = 10.0, impact = false },
		{ id = "timed_unarmed_early", mode = "Timed", primer = 2, timer = 1, lifetime = 60, activation = 0, t = 1.5, impact = false },
		{ id = "radio_far", mode = "Radio", primer = 0, timer = 0, lifetime = 19, activation = 0.9, t = 3, impact = false, radio_distance = 5000, distance = 2000 },
		{ id = "radio_near", mode = "Radio", primer = 0, timer = 0, lifetime = 19, activation = 0.9, t = 3, impact = false, radio_distance = 1500, distance = 2000 },
		{ id = "radio_at_limit", mode = "Radio", primer = 0, timer = 0, lifetime = 19, activation = 0.9, t = 3, impact = false, radio_distance = 2000, distance = 2000 },
		{ id = "optical_hit", mode = "Optical", primer = 0, timer = 0, lifetime = 19, activation = 0.9, t = 3, impact = false, optical_hit = true },
		{ id = "optical_miss", mode = "Optical", primer = 0, timer = 0, lifetime = 19, activation = 0.9, t = 3, impact = false, optical_hit = false },
		{ id = "lifetime_expiry_unarmed", mode = "Contact", primer = 100, timer = 0, lifetime = 19, activation = 0.9, t = 20.0, impact = false },
		{ id = "lifetime_before", mode = "Contact", primer = 0, timer = 0, lifetime = 19, activation = 0.9, t = 19.8, impact = false },
		{ id = "lifetime_after_boost", mode = "Contact", primer = 0, timer = 0, lifetime = 60, activation = 1.8, t = 61.9, impact = false },
	}
	local cases = json.array({})
	for _, c in ipairs(raw) do
		local mode = tostring(c.mode):gsub("^%s+", "")
		local input = {
			mode = mode,
			primer_s = c.primer,
			timer_s = c.timer,
			lifetime_s = c.lifetime,
			activation_s = c.activation,
			t = c.t,
			impact = c.impact and true or false,
			radio_distance_in = c.radio_distance or -1,
			distance_in = c.distance or 2000,
			optical_hit = c.optical_hit and true or false,
		}
		local probe = {
			t = c.t, primer = c.primer, timer = c.timer, lifetime = c.lifetime, activation = c.activation,
			mode = mode, impact = c.impact, radio_distance = c.radio_distance, distance = c.distance, optical_hit = c.optical_hit,
		}
		cases[#cases + 1] = {
			id = "fuse/" .. c.id,
			inputs = input,
			expected = { detonate = refDetonate(probe), armed = c.t >= c.primer },
		}
	end
	write_fixture("missile_fuse_cases.json", {
		meta = make_meta({
			description = "Fuse arming/detonation reference from ACE fuse classes (Contact IsArmed, Timed GetDetonate, Think lifetime scuttle).",
		}),
		cases = cases,
	}, true)
end

-- ---------------------------------------------------------------------------
-- Missile guidance (task-34): IR seeker evaluation + steering rotation refs.
-- Basis convention (shared Lua/C#): forward f, upRef=(0,0,1) (fallback (0,1,0)
-- when parallel), right=norm(cross(f,upRef)), trueUp=cross(right,f);
-- pitch=atan2(dot(dir,trueUp),dot(dir,f)), yaw=atan2(dot(dir,right),dot(dir,f)).
-- ---------------------------------------------------------------------------

local function vsub(a, b) return { a[1] - b[1], a[2] - b[2], a[3] - b[3] } end
local function vdot(a, b) return a[1] * b[1] + a[2] * b[2] + a[3] * b[3] end
local function vcross(a, b) return { a[2] * b[3] - a[3] * b[2], a[3] * b[1] - a[1] * b[3], a[1] * b[2] - a[2] * b[1] } end
local function vlen(a) return math.sqrt(vdot(a, a)) end
local function vnorm(a)
	local l = vlen(a)
	if l <= 0 then return { 0, 0, 0 } end
	return { a[1] / l, a[2] / l, a[3] / l }
end
local function localAngles(fwd, dir)
	local upRef = { 0, 0, 1 }
	if math.abs(vdot(fwd, upRef)) > 0.99 then upRef = { 0, 1, 0 } end
	local right = vnorm(vcross(fwd, upRef))
	local trueUp = vcross(right, fwd)
	local pitch = math.deg(math.atan2(vdot(dir, trueUp), vdot(dir, fwd)))
	local yaw = math.deg(math.atan2(vdot(dir, right), vdot(dir, fwd)))
	return pitch, yaw
end

local function refSeek(cfg, mpos, fwd, speedMps, missileVelIn, activationAge, hasTarget, offP, offY, cands, flares)
	local seekMul = hasTarget and cfg.seek_reduction or 3
	local seekExpanded = cfg.seek_cone * seekMul
	local checkTemp = cfg.ambient + cfg.heat_above / cfg.seek_sensitivity
	local bestScore = -math.huge
	local bestIdx = -1
	local bestHeatRaw = 1
	local function heatMulFromDist(d) return 1 - math.min(d / 47244, 1) end
	for i, cand in ipairs(cands) do
		local rel = vsub(cand.pos, mpos)
		local dist = vlen(rel)
		if dist >= cfg.min_dist or activationAge >= 0.5 then
			if dist <= cfg.max_dist then
				local heat = cand.heat * heatMulFromDist(dist)
				if heat > checkTemp then
					local dir = vnorm(rel)
					local pitch, yaw = localAngles(fwd, dir)
					if hasTarget then
						pitch = pitch - offP
						yaw = yaw - offY
					end
					local absP, absY = math.abs(pitch), math.abs(yaw)
					if absP < seekExpanded and absY < seekExpanded then
						local boreMul = 4 - ((absP + absY) / 180 * 3)
						local score = heat * boreMul
						if score > bestScore then
							bestScore = score
							bestIdx = i - 1
							bestHeatRaw = heat
						end
					end
				end
			end
		end
	end
	local hottestCM = 0
	local cmIdx = -1
	for i, fl in ipairs(flares) do
		local dist = vlen(vsub(fl.pos, mpos))
		local heat = fl.thermal * heatMulFromDist(dist)
		if heat > hottestCM then
			hottestCM = heat
			cmIdx = i - 1
		end
	end
	if hottestCM > bestHeatRaw and hottestCM > 0 then
		if cfg.has_irccm then
			return { locked = false, decoy_rejected = true, dropped = false, target_index = -1, flare_index = cmIdx, aim = { 0, 0, 0 }, has_aim = false, ttime = 0, heat = hottestCM, score = 0 }
		end
		return { locked = true, decoy_rejected = false, dropped = false, target_index = -1, flare_index = cmIdx, aim = flares[cmIdx + 1].pos, has_aim = true, ttime = 0, heat = hottestCM, score = hottestCM }
	end
	if bestIdx < 0 then
		return { locked = false, decoy_rejected = false, dropped = false, target_index = -1, flare_index = -1, aim = { 0, 0, 0 }, has_aim = false, ttime = 0, heat = 0, score = 0 }
	end
	local cand = cands[bestIdx + 1]
	local rel = vsub(cand.pos, mpos)
	local dist = vlen(rel)
	local dir = vnorm(rel)
	if vdot(fwd, dir) < math.cos(math.rad(cfg.view_cone)) then
		return { locked = false, decoy_rejected = false, dropped = true, target_index = bestIdx, flare_index = -1, aim = { 0, 0, 0 }, has_aim = false, ttime = 0, heat = bestHeatRaw, score = bestScore }
	end
	local relVel = vsub(cand.vel, missileVelIn)
	local closing = -vdot(relVel, dir)
	local ttime
	if closing > 0 then
		ttime = math.min(math.max(dist / closing, 0), 5)
	else
		ttime = speedMps > 0 and (dist / speedMps / 39.37) or 0
	end
	local aim = { cand.pos[1] + cand.vel[1] * ttime, cand.pos[2] + cand.vel[2] * ttime, cand.pos[3] + cand.vel[3] * ttime }
	return { locked = true, decoy_rejected = false, dropped = false, target_index = bestIdx, flare_index = -1, aim = aim, has_aim = true, ttime = ttime, heat = bestHeatRaw, score = bestScore }
end

do
	local baseCfg = {
		view_cone = 70, seek_cone = 6, heat_above = 100, ambient = 20, seek_sensitivity = 1,
		min_dist = 200, max_dist = 20000, seek_reduction = 1, has_irccm = false,
	}
	local function dirFromDeg(yawDeg, pitchDeg, distIn)
		local yaw = math.rad(yawDeg)
		local pitch = math.rad(pitchDeg)
		local d = { math.cos(pitch) * math.cos(yaw), math.cos(pitch) * math.sin(yaw), math.sin(pitch) }
		return { d[1] * distIn, d[2] * distIn, d[3] * distIn }
	end
	local rawCases = {
		{ id = "onaxis_hot", cfg = {}, mpos = { 0, 0, 0 }, fwd = { 1, 0, 0 }, speed = 300, mvel = { 11811, 0, 0 }, age = 1, hasTarget = false, offP = 0, offY = 0,
			cands = { { pos = { 10000, 0, 0 }, vel = { 0, 0, 0 }, heat = 300 } }, flares = {} },
		{ id = "lead_crossing", cfg = {}, mpos = { 0, 0, 0 }, fwd = { 1, 0, 0 }, speed = 300, mvel = { 11811, 0, 0 }, age = 1, hasTarget = false, offP = 0, offY = 0,
			cands = { { pos = { 10000, 0, 0 }, vel = { 0, 2000, 0 }, heat = 300 } }, flares = {} },
		{ id = "receding_fallback", cfg = {}, mpos = { 0, 0, 0 }, fwd = { 1, 0, 0 }, speed = 300, mvel = { 11811, 0, 0 }, age = 1, hasTarget = false, offP = 0, offY = 0,
			cands = { { pos = { 10000, 0, 0 }, vel = { 15000, 0, 0 }, heat = 300 } }, flares = {} },
		{ id = "cold_target", cfg = {}, mpos = { 0, 0, 0 }, fwd = { 1, 0, 0 }, speed = 300, mvel = { 11811, 0, 0 }, age = 1, hasTarget = false, offP = 0, offY = 0,
			cands = { { pos = { 10000, 0, 0 }, vel = { 0, 0, 0 }, heat = 100 } }, flares = {} },
		{ id = "offaxis_searching", cfg = {}, mpos = { 0, 0, 0 }, fwd = { 1, 0, 0 }, speed = 300, mvel = { 11811, 0, 0 }, age = 1, hasTarget = false, offP = 0, offY = 0,
			cands = { { pos = dirFromDeg(10, 0, 10000), vel = { 0, 0, 0 }, heat = 300 } }, flares = {} },
		{ id = "offaxis_locked_narrow", cfg = {}, mpos = { 0, 0, 0 }, fwd = { 1, 0, 0 }, speed = 300, mvel = { 11811, 0, 0 }, age = 1, hasTarget = true, offP = 0, offY = 0,
			cands = { { pos = dirFromDeg(10, 0, 10000), vel = { 0, 0, 0 }, heat = 300 } }, flares = {} },
		{ id = "retention_drop", cfg = {}, mpos = { 0, 0, 0 }, fwd = { 1, 0, 0 }, speed = 300, mvel = { 11811, 0, 0 }, age = 1, hasTarget = true, offP = 0, offY = -75,
			cands = { { pos = dirFromDeg(80, 0, 10000), vel = { 0, 0, 0 }, heat = 300 } }, flares = {} },
		{ id = "flare_wins", cfg = {}, mpos = { 0, 0, 0 }, fwd = { 1, 0, 0 }, speed = 300, mvel = { 11811, 0, 0 }, age = 1, hasTarget = false, offP = 0, offY = 0,
			cands = { { pos = { 10000, 0, 0 }, vel = { 0, 0, 0 }, heat = 200 } },
			flares = { { pos = { 5000, 0, 0 }, thermal = 500 } } },
		{ id = "flare_irccm_reject", cfg = { has_irccm = true }, mpos = { 0, 0, 0 }, fwd = { 1, 0, 0 }, speed = 300, mvel = { 11811, 0, 0 }, age = 1, hasTarget = false, offP = 0, offY = 0,
			cands = { { pos = { 10000, 0, 0 }, vel = { 0, 0, 0 }, heat = 200 } },
			flares = { { pos = { 5000, 0, 0 }, thermal = 500 } } },
		{ id = "min_dist_early", cfg = {}, mpos = { 0, 0, 0 }, fwd = { 1, 0, 0 }, speed = 300, mvel = { 11811, 0, 0 }, age = 0.2, hasTarget = false, offP = 0, offY = 0,
			cands = { { pos = { 100, 0, 0 }, vel = { 0, 0, 0 }, heat = 300 } }, flares = {} },
		{ id = "min_dist_late", cfg = {}, mpos = { 0, 0, 0 }, fwd = { 1, 0, 0 }, speed = 300, mvel = { 11811, 0, 0 }, age = 1.0, hasTarget = false, offP = 0, offY = 0,
			cands = { { pos = { 100, 0, 0 }, vel = { 0, 0, 0 }, heat = 300 } }, flares = {} },
		{ id = "max_range_skip", cfg = {}, mpos = { 0, 0, 0 }, fwd = { 1, 0, 0 }, speed = 300, mvel = { 11811, 0, 0 }, age = 1, hasTarget = false, offP = 0, offY = 0,
			cands = { { pos = { 25000, 0, 0 }, vel = { 0, 0, 0 }, heat = 1000 } }, flares = {} },
		{ id = "zero_speed_fallback", cfg = {}, mpos = { 0, 0, 0 }, fwd = { 1, 0, 0 }, speed = 0, mvel = { 0, 0, 0 }, age = 1, hasTarget = false, offP = 0, offY = 0,
			cands = { { pos = { 10000, 0, 0 }, vel = { 0, 0, 0 }, heat = 300 } }, flares = {} },
		{ id = "best_of_two", cfg = {}, mpos = { 0, 0, 0 }, fwd = { 1, 0, 0 }, speed = 300, mvel = { 11811, 0, 0 }, age = 1, hasTarget = false, offP = 0, offY = 0,
			cands = {
				{ pos = dirFromDeg(8, 0, 10000), vel = { 0, 0, 0 }, heat = 200 },
				{ pos = { 8000, 0, 0 }, vel = { 0, 0, 0 }, heat = 250 },
			}, flares = {} },
	}
	local cases = json.array({})
	for _, rc in ipairs(rawCases) do
		local cfg = {}
		for k, v in pairs(baseCfg) do cfg[k] = v end
		for k, v in pairs(rc.cfg or {}) do cfg[k] = v end
		local expected = refSeek(cfg, rc.mpos, rc.fwd, rc.speed, rc.mvel, rc.age, rc.hasTarget, rc.offP, rc.offY, rc.cands, rc.flares)
		local candJson = json.array({})
		for _, cand in ipairs(rc.cands) do
			candJson[#candJson + 1] = { pos_in = json.array(cand.pos), vel_in = json.array(cand.vel), heat = cand.heat }
		end
		local flareJson = json.array({})
		for _, fl in ipairs(rc.flares) do
			flareJson[#flareJson + 1] = { pos_in = json.array(fl.pos), thermal = fl.thermal }
		end
		cases[#cases + 1] = {
			id = "seeker/" .. rc.id,
			inputs = {
				config = cfg,
				missile_pos_in = json.array(rc.mpos),
				missile_fwd = json.array(rc.fwd),
				missile_vel_in = json.array(rc.mvel),
				missile_speed_mps = rc.speed,
				activation_age_s = rc.age,
				has_target = rc.hasTarget and true or false,
				offbore_pitch_deg = rc.offP,
				offbore_yaw_deg = rc.offY,
				candidates = candJson,
				flares = flareJson,
			},
			expected = {
				locked = expected.locked,
				decoy_rejected = expected.decoy_rejected,
				dropped = expected.dropped,
				target_index = expected.target_index,
				flare_index = expected.flare_index,
				has_aim = expected.has_aim,
				aim_in = json.array({ expected.aim[1], expected.aim[2], expected.aim[3] }),
				ttime_s = expected.ttime,
				heat = expected.heat,
				score = expected.score,
			},
		}
	end
	write_fixture("missile_seeker_cases.json", {
		meta = make_meta({
			description = "IR seeker evaluation reference (d_infrared.lua AcquireLock/GetGuidance math): heat distance falloff, cone gates, bore heat scoring, flare compare/IRCCM, view-cone retention, lead time-to-go.",
		}),
		cases = cases,
	}, true)
end

do
	-- Steering reference: adjustedrate (ace_missile Think) + velocity rotation clamp.
	local function refAdjustedDeg(turnRate, thrusterRate, speed, aoaDeg, dt)
		return turnRate * dt * (speed * speed / 10000) * math.cos(math.rad(aoaDeg)) + thrusterRate * dt
	end
	local function refRotate(vel, targetDir, maxDeg)
		local speed = vlen(vel)
		if speed <= 0 then return vel end
		local vdir = vnorm(vel)
		local tdir = vnorm(targetDir)
		local dot = math.max(-1, math.min(1, vdot(vdir, tdir)))
		local angle = math.acos(dot)
		local maxRad = math.rad(maxDeg)
		if angle <= 1e-12 or maxRad <= 0 then return vel end
		local axis = vnorm(vcross(vdir, tdir))
		if vlen(axis) <= 0 then return vel end
		local theta = math.min(angle, maxRad)
		local c, s = math.cos(theta), math.sin(theta)
		local rot = {
			vdir[1] * c + vcross(axis, vdir)[1] * s,
			vdir[2] * c + vcross(axis, vdir)[2] * s,
			vdir[3] * c + vcross(axis, vdir)[3] * s,
		}
		return { rot[1] * speed, rot[2] * speed, rot[3] * speed }
	end
	local raw = {
		{ id = "small_partial", vel = { 300, 0, 0 }, tdir = { math.cos(math.rad(10)), math.sin(math.rad(10)), 0 }, turn = 240, thrustTurn = 0, aoa = 0, dt = 1 / 60 },
		{ id = "large_clamped", vel = { 300, 0, 0 }, tdir = { 0, 1, 0 }, turn = 240, thrustTurn = 0, aoa = 0, dt = 1 / 60 },
		{ id = "zero_angle", vel = { 300, 0, 0 }, tdir = { 1, 0, 0 }, turn = 240, thrustTurn = 0, aoa = 0, dt = 1 / 60 },
		{ id = "pitch_up_slow", vel = { 250, 0, 40 }, tdir = { 1, 0, 0.3 }, turn = 7, thrustTurn = 0, aoa = 9, dt = 1 / 60 },
		{ id = "thruster_only", vel = { 50, 0, 0 }, tdir = { math.cos(math.rad(30)), 0, math.sin(math.rad(30)) }, turn = 0, thrustTurn = 100, aoa = 0, dt = 0.05 },
		{ id = "high_aoa", vel = { 200, 100, 0 }, tdir = { 1, 0, 0 }, turn = 120, thrustTurn = 10, aoa = 45, dt = 1 / 60 },
	}
	local cases = json.array({})
	for _, rc in ipairs(raw) do
		local speed = vlen(rc.vel)
		local rateDeg = refAdjustedDeg(rc.turn, rc.thrustTurn, speed, rc.aoa, rc.dt)
		local outVel = refRotate(rc.vel, rc.tdir, rateDeg)
		cases[#cases + 1] = {
			id = "steering/" .. rc.id,
			inputs = {
				vel_mps = json.array(rc.vel),
				target_dir = json.array(rc.tdir),
				turn_rate = rc.turn,
				thruster_turn_rate = rc.thrustTurn,
				angle_of_attack_deg = rc.aoa,
				dt = rc.dt,
			},
			expected = {
				adjusted_rate_deg = rateDeg,
				vel_mps = json.array(outVel),
			},
		}
	end
	write_fixture("missile_steering_cases.json", {
		meta = make_meta({
			description = "Steering reference: ACE adjustedrate formula + velocity rotation clamp (pure-model simplification of entity-angle steering + fin alignment).",
		}),
		cases = cases,
	}, true)
end

-- ---------------------------------------------------------------------------
-- Explosive charge masses: ACE_GetExplosiveMasses (ace_explosive/init.lua)
-- ---------------------------------------------------------------------------

do
	local function refMasses(volCuIn, fillerFraction)
		local f = fillerFraction or ACE.ExplosiveFillerFraction or 0.65
		local mul = ACE.ExplosiveHEMul or 0.12
		local cm3 = volCuIn * 16.387
		local fillerVol = cm3 * f
		local casingVol = cm3 * (1 - f)
		local fillerMass = fillerVol * ACE.HEDensity / 1000 * mul
		local fragMass = casingVol * 7.9 / 1000
		local physMass = fillerMass + fragMass * (ACE.ExplosiveCasingMul or 0.08)
		return fillerMass, fragMass, math.max(physMass, 1)
	end
	local cases = json.array({})
	for _, vol in ipairs({ 0.5, 100, 1728, 10000, 1953125 }) do
		local fillerMass, fragMass, physMass = refMasses(vol, nil)
		cases[#cases + 1] = {
			id = string.format("explosive_masses/vol%s", tostring(vol)),
			inputs = { volume_cu_in = vol, filler_fraction = ACE.ExplosiveFillerFraction },
			expected = { filler_mass_kg = fillerMass, frag_mass_kg = fragMass, phys_mass_kg = physMass },
		}
	end
	local fillerMass, fragMass, physMass = refMasses(1728, 0.5)
	cases[#cases + 1] = {
		id = "explosive_masses/vol1728/custom_fraction",
		inputs = { volume_cu_in = 1728, filler_fraction = 0.5 },
		expected = { filler_mass_kg = fillerMass, frag_mass_kg = fragMass, phys_mass_kg = physMass },
	}
	write_fixture("explosive_masses_cases.json", {
		meta = make_meta({
			description = "ACE_GetExplosiveMasses reference (ace_explosive/init.lua): filler = vol*16.387*f*HEDensity/1000*ExplosiveHEMul; frag = casingVol*7.9/1000; phys = filler + frag*ExplosiveCasingMul (min 1).",
		}),
		cases = cases,
	}, true)
end

-- ---------------------------------------------------------------------------
-- EW (task-40): RWR emission detection + ECM jam strength references.
-- Mirrors ace_rwr_sphere/dir cone gates and ace_ecm JamStrength formula.
-- ---------------------------------------------------------------------------

do
	local function refDetect(rcvPos, rcvFwd, rcvCone, rangeIn, emitters)
		local out = {}
		for i, em in ipairs(emitters) do
			local rel = vsub(rcvPos, em.pos)
			local dist = vlen(rel)
			if dist <= rangeIn and dist > 0 then
				local dirToRcv = vnorm(rel)
				local ep, ey = localAngles(em.fwd, dirToRcv)
				local gateP, gateY
				if em.kind == "Track" then
					gateP = em.cone + 8
					gateY = em.cone + 8
				elseif em.kind == "Search" then
					ey = ey - (em.scan_yaw or 0)
					gateP = 99999
					gateY = em.cone / 4 + 8
				else
					gateP = 99999
					gateY = 99999
				end
				if math.abs(ep) < gateP and math.abs(ey) < gateY then
					local toEm = vnorm(vsub(em.pos, rcvPos))
					local rp, ry = localAngles(rcvFwd, toEm)
					if math.abs(rp) < rcvCone and math.abs(ry) < rcvCone then
						local level = em.kind == "Track" and 2 or 1
						out[#out + 1] = { index = i - 1, level = level, bearing_deg = ry, pitch_deg = rp, range_in = dist }
					end
				end
			end
		end
		return out
	end

	local function refJamStrength(pitchDeg, yawDeg)
		return 1 / (1 + (math.abs(pitchDeg) / 10 + math.abs(yawDeg) / 10) * 3)
	end

	local function dirFromDeg2(yawDeg, pitchDeg, distIn)
		local yaw = math.rad(yawDeg)
		local pitch = math.rad(pitchDeg)
		local d = { math.cos(pitch) * math.cos(yaw), math.cos(pitch) * math.sin(yaw), math.sin(pitch) }
		return { d[1] * distIn, d[2] * distIn, d[3] * distIn }
	end

	local rawDetect = {
		{ id = "track_in_cone", rcvPos = dirFromDeg2(5, 0, 10000), rcvFwd = { 1, 0, 0 }, rcvCone = 99999, range = 80000,
			emitters = { { pos = { 0, 0, 0 }, fwd = { 1, 0, 0 }, kind = "Track", cone = 70, scan_yaw = 0 } } },
		{ id = "track_out_of_cone", rcvPos = dirFromDeg2(85, 0, 10000), rcvFwd = { 1, 0, 0 }, rcvCone = 99999, range = 80000,
			emitters = { { pos = { 0, 0, 0 }, fwd = { 1, 0, 0 }, kind = "Track", cone = 70, scan_yaw = 0 } } },
		{ id = "search_aligned", rcvPos = dirFromDeg2(30, 40, 10000), rcvFwd = { 1, 0, 0 }, rcvCone = 99999, range = 80000,
			emitters = { { pos = { 0, 0, 0 }, fwd = { 1, 0, 0 }, kind = "Search", cone = 40, scan_yaw = -30 } } },
		{ id = "search_misaligned", rcvPos = dirFromDeg2(60, 0, 10000), rcvFwd = { 1, 0, 0 }, rcvCone = 99999, range = 80000,
			emitters = { { pos = { 0, 0, 0 }, fwd = { 1, 0, 0 }, kind = "Search", cone = 40, scan_yaw = 0 } } },
		{ id = "omni_always", rcvPos = dirFromDeg2(170, 60, 5000), rcvFwd = { 1, 0, 0 }, rcvCone = 99999, range = 80000,
			emitters = { { pos = { 0, 0, 0 }, fwd = { 1, 0, 0 }, kind = "Omni", cone = 0, scan_yaw = 0 } } },
		{ id = "receiver_dir_out", rcvPos = { 10000, 0, 0 }, rcvFwd = { 0, 1, 0 }, rcvCone = 50, range = 80000,
			emitters = { { pos = { 0, 0, 0 }, fwd = { 1, 0, 0 }, kind = "Track", cone = 70, scan_yaw = 0 } } },
		{ id = "receiver_dir_in", rcvPos = { 10000, 0, 0 }, rcvFwd = { -1, 0, 0 }, rcvCone = 50, range = 80000,
			emitters = { { pos = { 0, 0, 0 }, fwd = { 1, 0, 0 }, kind = "Track", cone = 70, scan_yaw = 0 } } },
		{ id = "range_edge_in", rcvPos = { 80000, 0, 0 }, rcvFwd = { 1, 0, 0 }, rcvCone = 99999, range = 80000,
			emitters = { { pos = { 0, 0, 0 }, fwd = { 1, 0, 0 }, kind = "Omni", cone = 0, scan_yaw = 0 } } },
		{ id = "range_edge_out", rcvPos = { 80001, 0, 0 }, rcvFwd = { 1, 0, 0 }, rcvCone = 99999, range = 80000,
			emitters = { { pos = { 0, 0, 0 }, fwd = { 1, 0, 0 }, kind = "Omni", cone = 0, scan_yaw = 0 } } },
		{ id = "multi_mixed", rcvPos = { 10000, 1000, 0 }, rcvFwd = { 1, 0, 0 }, rcvCone = 99999, range = 80000,
			emitters = {
				{ pos = { 0, 0, 0 }, fwd = { 1, 0, 0 }, kind = "Search", cone = 40, scan_yaw = 0 },
				{ pos = { 5000, -2000, 0 }, fwd = { 1, 0, 0 }, kind = "Track", cone = 70, scan_yaw = 0 },
			} },
	}
	local cases = json.array({})
	for _, rc in ipairs(rawDetect) do
		local detections = refDetect(rc.rcvPos, rc.rcvFwd, rc.rcvCone, rc.range, rc.emitters)
		local emJson = json.array({})
		for _, em in ipairs(rc.emitters) do
			emJson[#emJson + 1] = {
				pos_in = json.array(em.pos), fwd = json.array(em.fwd), kind = em.kind,
				cone_deg = em.cone, scan_yaw_deg = em.scan_yaw or 0,
			}
		end
		local detJson = json.array({})
		for _, d in ipairs(detections) do
			detJson[#detJson + 1] = {
				index = d.index, level = d.level, bearing_deg = d.bearing_deg, pitch_deg = d.pitch_deg, range_in = d.range_in,
			}
		end
		cases[#cases + 1] = {
			id = "rwr/" .. rc.id,
			inputs = {
				receiver_pos_in = json.array(rc.rcvPos),
				receiver_fwd = json.array(rc.rcvFwd),
				receiver_cone_deg = rc.rcvCone,
				range_in = rc.range,
				emitters = emJson,
			},
			expected = { detections = detJson },
		}
	end

	local jamCases = json.array({})
	for _, jc in ipairs({
		{ id = "on_axis", p = 0, y = 0 },
		{ id = "pitch10", p = 10, y = 0 },
		{ id = "yaw20", p = 0, y = 20 },
		{ id = "both_negative", p = -15, y = -5 },
		{ id = "far_off", p = 60, y = 60 },
	}) do
		jamCases[#jamCases + 1] = {
			id = "ecm_jam/" .. jc.id,
			inputs = { pitch_deg = jc.p, yaw_deg = jc.y },
			expected = { strength = refJamStrength(jc.p, jc.y) },
		}
	end

	write_fixture("ew_cases.json", {
		meta = make_meta({
			description = "RWR emitter detection (ace_rwr_sphere/dir cone gates) + ECM JamStrength (ace_ecm formula) references.",
		}),
		rwr_cases = cases,
		jam_cases = jamCases,
	}, true)
end

-- ---------------------------------------------------------------------------
-- IRST/sonar (task-42): IRST detection regions + sonar range/cone/passive refs.
-- ---------------------------------------------------------------------------

do
	local function refIrstDetect(cfg, spos, sfwd, cands)
		local out = {}
		local minHeat = cfg.ambient + cfg.heat_above
		for i, cand in ipairs(cands) do
			local rel = vsub(cand.pos, spos)
			local dist = vlen(rel)
			local effHeat = cand.heat * (1 - math.min(dist / 94488, 1))
			local dir = vnorm(rel)
			local angleDeg = math.deg(math.acos(math.max(-1, math.min(1, vdot(dir, sfwd)))))
			local detected = false
			local sweet = false
			if angleDeg < cfg.cone and effHeat > minHeat and cand.los_clear then
				local regionMul = 1 + (effHeat / 100) * cfg.heat_region_mul
				local outer = cfg.base_outer_cone * regionMul
				if angleDeg < cfg.sweet_spot then
					detected = true
					sweet = true
				elseif angleDeg < outer then
					detected = true
				end
			end
			out[#out + 1] = { index = i - 1, detected = detected, sweet = sweet, eff_heat = effHeat, angle_deg = angleDeg }
		end
		return out
	end

	local function refSonarMaxRange(powerScale, beamWidth, maxAngle)
		local base = 300 * 39.37 * powerScale
		return base * (beamWidth / -243 + (19 / 9)) * (maxAngle / 270)
	end
	local function refNormalizeAngle(a)
		a = a % 360
		if a > 180 then a = a - 360 end
		if a < -180 then a = a + 360 end
		return a
	end
	local function refInCone(targetYaw, beamYaw, beamWidth)
		return math.abs(refNormalizeAngle(targetYaw - beamYaw)) < beamWidth / 2
	end
	local function refPassiveAudible(sourceNoise, distIn, powerScale)
		local noise = sourceNoise * (0.5 ^ ((distIn / 39.37) / 200))
		return noise * (1.34 * powerScale) > 1, noise
	end

	local irstCfg = { cone = 15, heat_above = 10, ambient = 20, heat_region_mul = 8, base_outer_cone = 3, sweet_spot = 7 }
	local function dirDeg(yawDeg, pitchDeg, distIn)
		local yaw = math.rad(yawDeg)
		local pitch = math.rad(pitchDeg)
		local d = { math.cos(pitch) * math.cos(yaw), math.cos(pitch) * math.sin(yaw), math.sin(pitch) }
		return { d[1] * distIn, d[2] * distIn, d[3] * distIn }
	end
	local rawIrst = {
		{ id = "onaxis_hot", cands = { { pos = { 8000, 0, 0 }, heat = 420, los_clear = true } } },
		{ id = "outer_region", cands = { { pos = dirDeg(10, 0, 8000), heat = 420, los_clear = true } } },
		{ id = "cold_below_threshold", cands = { { pos = { 8000, 0, 0 }, heat = 25, los_clear = true } } },
		{ id = "beyond_cone", cands = { { pos = dirDeg(20, 0, 8000), heat = 420, los_clear = true } } },
		{ id = "beyond_outer", cands = { { pos = dirDeg(14, 0, 8000), heat = 40, los_clear = true } } },
		{ id = "los_blocked", cands = { { pos = { 8000, 0, 0 }, heat = 420, los_clear = false } } },
		{ id = "far_falloff", cands = { { pos = { 90000, 0, 0 }, heat = 420, los_clear = true } } },
		{ id = "two_targets", cands = {
			{ pos = { 8000, 0, 0 }, heat = 420, los_clear = true },
			{ pos = dirDeg(-12, 0, 20000), heat = 200, los_clear = true },
		} },
	}
	local irstCases = json.array({})
	for _, rc in ipairs(rawIrst) do
		local results = refIrstDetect(irstCfg, { 0, 0, 0 }, { 1, 0, 0 }, rc.cands)
		local candJson = json.array({})
		for _, cand in ipairs(rc.cands) do
			candJson[#candJson + 1] = { pos_in = json.array(cand.pos), heat = cand.heat, los_clear = cand.los_clear }
		end
		local resJson = json.array({})
		for _, r in ipairs(results) do
			resJson[#resJson + 1] = { index = r.index, detected = r.detected, sweet = r.sweet, eff_heat = r.eff_heat, angle_deg = r.angle_deg }
		end
		irstCases[#irstCases + 1] = {
			id = "irst/" .. rc.id,
			inputs = { config = irstCfg, sensor_pos_in = json.array({ 0, 0, 0 }), sensor_fwd = json.array({ 1, 0, 0 }), candidates = candJson },
			expected = { results = resJson },
		}
	end

	local sonarCases = json.array({})
	local function addSonarCase(id, inputs, expected)
		sonarCases[#sonarCases + 1] = { id = "sonar/" .. id, inputs = inputs, expected = expected }
	end
	for _, rc in ipairs({
		{ id = "range_large_omni", ps = 1.0, beam = 270, maxang = 270 },
		{ id = "range_narrow_beam", ps = 1.0, beam = 27, maxang = 270 },
		{ id = "range_small_omni", ps = 0.34, beam = 360, maxang = 360 },
		{ id = "range_medium_directed", ps = 0.75, beam = 90, maxang = 360 },
	}) do
		addSonarCase(rc.id, { power_scale = rc.ps, beam_width_deg = rc.beam, max_angle_deg = rc.maxang },
			{ max_range_in = refSonarMaxRange(rc.ps, rc.beam, rc.maxang) })
	end
	for _, rc in ipairs({
		{ id = "cone_center", tyaw = 45, byaw = 45, beam = 90 },
		{ id = "cone_edge_in", tyaw = 89, byaw = 45, beam = 90 },
		{ id = "cone_edge_out", tyaw = 91, byaw = 45, beam = 90 },
		{ id = "cone_wrap", tyaw = -179, byaw = 179, beam = 90 },
		{ id = "cone_omni", tyaw = 179, byaw = -45, beam = 360 },
	}) do
		addSonarCase(rc.id, { target_yaw_deg = rc.tyaw, beam_yaw_deg = rc.byaw, beam_width_deg = rc.beam },
			{ in_cone = refInCone(rc.tyaw, rc.byaw, rc.beam) })
	end
	for _, rc in ipairs({
		{ id = "passive_close", noise = 4.0, dist = 3937, ps = 0.5 },
		{ id = "passive_mid", noise = 2.0, dist = 11811, ps = 0.5 },
		{ id = "passive_far", noise = 2.0, dist = 39370, ps = 0.5 },
		{ id = "passive_quiet", noise = 0.2, dist = 3937, ps = 1.0 },
	}) do
		local audible, noiseNow = refPassiveAudible(rc.noise, rc.dist, rc.ps)
		addSonarCase(rc.id, { source_noise = rc.noise, dist_in = rc.dist, power_scale = rc.ps },
			{ audible = audible, noise_now = noiseNow })
	end

	write_fixture("sensor_cases.json", {
		meta = make_meta({
			description = "IRST detection regions (ace_irst: cone+heat gates, 2400m falloff, sweet/outer regions) and sonar range/cone/passive formulas (ace_sonar MaximumDistance + SONARIsInCone + passive noise halving).",
		}),
		irst_cases = irstCases,
		sonar_cases = sonarCases,
	}, true)
end

-- ---------------------------------------------------------------------------
-- Projectile flight (task-44): ACE_CalcBulletFlight reference steps.
-- Order per sv_acfballistics.lua:371-435 (DragDiv=40, VelScale=1):
--   Drag = NormFlight * min((DragCoef*|Flight|^2/DragDiv)*dt, 0.9*|Flight|)
--   NextPos = Pos + Flight*dt;  Flight += Accel*dt - Drag;  Pos = NextPos
-- Units: Flight in in/s, gravity in in/s^2 (sv_gravity 600).
-- ---------------------------------------------------------------------------

do
	local function refFlightSteps(spec, dt, steps, sampleEvery)
		local px, py, pz = spec.pos[1], spec.pos[2], spec.pos[3]
		local vx, vy, vz = spec.vel[1], spec.vel[2], spec.vel[3]
		local t = 0.0
		local samples = {}
		for step = 1, steps do
			local len = math.sqrt(vx * vx + vy * vy + vz * vz)
			local dvx, dvy, dvz = 0.0, 0.0, 0.0
			if len > 0 then
				local dragMag = (spec.drag_coef * len * len) / 40
				local clamped = math.min(dragMag * dt, len * 0.9)
				dvx = (vx / len) * clamped
				dvy = (vy / len) * clamped
				dvz = (vz / len) * clamped
			end
			local nx = px + vx * dt
			local ny = py + vy * dt
			local nz = pz + vz * dt
			vx = vx - dvx
			vy = vy - dvy
			vz = vz - spec.gravity * dt - dvz
			px, py, pz = nx, ny, nz
			t = t + dt
			if step % sampleEvery == 0 or step == steps then
				samples[#samples + 1] = {
					t = t,
					pos_in = json.array({ px, py, pz }),
					vel_in = json.array({ vx, vy, vz }),
				}
			end
		end
		return samples
	end

	local function flightCase(id, roundType, gunId, player, dirx, diry, dirz, steps)
		local data = convert_round(roundType, gunId, player)
		assert(data.DragCoef, "no DragCoef for " .. roundType)
		local speedIn = data.MuzzleVel * 39.37
		local spec = {
			pos = { 0.0, 0.0, 0.0 },
			vel = { dirx * speedIn, diry * speedIn, dirz * speedIn },
			drag_coef = data.DragCoef,
			gravity = 600,
		}
		return {
			id = "flight/" .. id,
			inputs = {
				drag_coef = spec.drag_coef,
				gravity_in_s2 = spec.gravity,
				dt = 1 / 66,
				steps = steps,
				sample_every = 60,
				init_pos_in = json.array(spec.pos),
				init_vel_in = json.array(spec.vel),
			},
			expected = { samples = json.array(refFlightSteps(spec, 1 / 66, steps, 60)) },
		}
	end

	local cases = json.array({})
	cases[#cases + 1] = flightCase("apfsds_flat", "APFSDS", "100mmC", { prop_length_cm = 55, proj_length_cm = 60 }, 1, 0, 0, 600)
	cases[#cases + 1] = flightCase("ap_flat", "AP", "100mmC", { prop_length_cm = 30, proj_length_cm = 60 }, 1, 0, 0, 600)
	cases[#cases + 1] = flightCase("he_lobbed", "HE", "100mmC", { prop_length_cm = 40, proj_length_cm = 50, filler_volume = 2000 }, math.cos(math.rad(10)), 0, math.sin(math.rad(10)), 900)
	cases[#cases + 1] = flightCase("heat_flat", "HEAT", "100mmC", { prop_length_cm = 10, proj_length_cm = 60, cone_angle = 45 }, 1, 0, 0, 400)

	write_fixture("projectile_flight_cases.json", {
		meta = make_meta({
			description = "ACE_CalcBulletFlight reference steps (drag quadratic clamped 90%/step, gravity 600 in/s^2, position integrates pre-update velocity). DragCoef from converted round data.",
		}),
		cases = cases,
	}, true)
end

-- ---------------------------------------------------------------------------
-- Internal component damage (task-48): slice crit formula + ACE ammo cookoff
-- config (GetCookoffConfig, acf_ammo/init.lua) evaluated verbatim.
-- ---------------------------------------------------------------------------

do
	local function refInternalDamage(snap, penEnergy, penArea, angleDeg)
		local pen = penArea > 0 and (penEnergy / penArea) or 0
		local dmg = pen * snap.mult * math.max(math.cos(math.rad(angleDeg)), 0.1)
		local healthAfter = math.max(snap.health - dmg, 0)
		return {
			damage = dmg,
			health_after = healthAfter,
			destroyed = healthAfter <= 0,
			damage_frac = snap.max_health > 0 and (dmg / snap.max_health) or 0,
		}
	end

	local function refCookoffConfig(volume, ammoCount, capacity, severity, isMG, isMissile)
		local function clamp(x, a, b) return math.max(a, math.min(x, b)) end
		local function lerp(t, a, b) return a + (b - a) * t end -- GLua Lerp(t, from, to)
		local sizeFactor = clamp((math.sqrt(math.max(volume, 1))) / 15, 0, 1)
		local ammoFrac = clamp(ammoCount / math.max(capacity, 1), 0, 1)
		local severityScale = clamp((severity or 0) / 0.2, 0, 1)
		local baseDuration = lerp(sizeFactor, 2.2, 0.9)
		local duration = lerp(severityScale, baseDuration, baseDuration * 0.6) * lerp(ammoFrac, 0.7, 1.1)
		if isMG then duration = duration * 2.4 end
		duration = math.max(duration, 0.45)
		local baseDelay = lerp(sizeFactor, 0.35, 0.08)
		local minDelay = lerp(sizeFactor, 0.1, 0.03)
		baseDelay = lerp(severityScale, baseDelay, baseDelay * 0.6)
		minDelay = lerp(severityScale, minDelay, minDelay * 0.6)
		if isMG then
			baseDelay = baseDelay * 0.75
			minDelay = minDelay * 0.75
		end
		local roundsScale = lerp(sizeFactor, 0.08, 0.02)
		local maxRounds = clamp(math.ceil(ammoCount * roundsScale), 4, 40)
		if isMG then maxRounds = clamp(math.ceil(maxRounds * 4), 20, 220) end
		local minRounds = clamp(math.ceil(maxRounds * 0.35), 2, maxRounds)
		if isMissile then
			maxRounds = clamp(maxRounds, 1, 3)
			minRounds = clamp(math.ceil(maxRounds * 0.4), 1, maxRounds)
		end
		return {
			size_factor = sizeFactor,
			duration_s = duration,
			base_delay_s = baseDelay,
			min_delay_s = minDelay,
			max_rounds = maxRounds,
			min_rounds = minRounds,
		}
	end

	local dmgCases = json.array({})
	for _, rc in ipairs({
		{ id = "spall_frag", snap = { health = 100, max_health = 100, mult = 1 }, pen_energy = 300, pen_area = 50, angle = 10 },
		{ id = "direct_shell", snap = { health = 500, max_health = 500, mult = 1 }, pen_energy = 60000, pen_area = 80, angle = 0 },
		{ id = "grazing", snap = { health = 100, max_health = 100, mult = 1 }, pen_energy = 1000, pen_area = 50, angle = 80 },
		{ id = "engine_armored", snap = { health = 2000, max_health = 2000, mult = 0.4 }, pen_energy = 5000, pen_area = 100, angle = 25 },
		{ id = "fuel_high_mult", snap = { health = 100, max_health = 100, mult = 2.0 }, pen_energy = 1000, pen_area = 50, angle = 0 },
		{ id = "zero_area", snap = { health = 100, max_health = 100, mult = 1 }, pen_energy = 500, pen_area = 0, angle = 0 },
	}) do
		local r = refInternalDamage(rc.snap, rc.pen_energy, rc.pen_area, rc.angle)
		dmgCases[#dmgCases + 1] = {
			id = "internal/" .. rc.id,
			inputs = {
				health = rc.snap.health, max_health = rc.snap.max_health, damage_multiplier = rc.snap.mult,
				pen_energy = rc.pen_energy, pen_area = rc.pen_area, angle_deg = rc.angle,
			},
			expected = {
				damage = r.damage, health_after = r.health_after,
				destroyed = r.destroyed, damage_frac = r.damage_frac,
			},
		}
	end

	local cookCases = json.array({})
	for _, rc in ipairs({
		{ id = "ammo_base", vol = 225, count = 200, cap = 200, sev = 0.2, mg = false, mis = false },
		{ id = "ammo_low_severity", vol = 50, count = 50, cap = 100, sev = 0, mg = false, mis = false },
		{ id = "mg_high_severity", vol = 1000, count = 1000, cap = 1000, sev = 0.5, mg = true, mis = false },
		{ id = "missile_ammo", vol = 300, count = 30, cap = 30, sev = 0.1, mg = false, mis = true },
		{ id = "near_empty", vol = 225, count = 4, cap = 200, sev = 0.05, mg = false, mis = false },
	}) do
		local r = refCookoffConfig(rc.vol, rc.count, rc.cap, rc.sev, rc.mg, rc.mis)
		cookCases[#cookCases + 1] = {
			id = "cookoff/" .. rc.id,
			inputs = {
				round_volume = rc.vol, ammo_count = rc.count, capacity = rc.cap,
				severity = rc.sev, is_machine_gun = rc.mg, is_missile = rc.mis,
			},
			expected = r,
		}
	end

	write_fixture("internal_damage_cases.json", {
		meta = make_meta({
			description = "Internal component crit damage (slice KE-scaled formula; ACE crit damage is entity-ACF-health coupled) + ACE ammo cookoff config (GetCookoffConfig verbatim).",
		}),
		damage_cases = dmgCases,
		cookoff_cases = cookCases,
	}, true)
end

-- ---------------------------------------------------------------------------
-- Timed cook-off schedule (task-50): ACE pop-delay formula
-- Delay_k = max(MinDelay, BaseDelay * exp(-4 * T_k)), T_k = elapsed/Duration.
-- ---------------------------------------------------------------------------

do
	local function refSchedule(cfg, popCount, durationJitter)
		local duration = cfg.duration_s + durationJitter
		local span = math.max(duration, 0.01)
		local delays = {}
		local t = 0.0
		for i = 1, popCount do
			local frac = math.min(math.max(t / span, 0), 1)
			local delay = math.max(cfg.min_delay_s, cfg.base_delay_s * math.exp(-4 * frac))
			delays[#delays + 1] = delay
			t = t + delay
		end
		return { pop_count = popCount, duration_s = duration, delays = delays }
	end

	local cases = json.array({})
	for _, rc in ipairs({
		{ id = "ammo_base", cfg = { duration_s = 0.594, base_delay_s = 0.048, min_delay_s = 0.03 }, pops = 4, jitter = 0.1 },
		{ id = "mg_long", cfg = { duration_s = 1.4256, base_delay_s = 0.036, min_delay_s = 0.0225 }, pops = 84, jitter = 0.0 },
		{ id = "short_missile", cfg = { duration_s = 0.792, base_delay_s = 0.064, min_delay_s = 0.04 }, pops = 3, jitter = 0.2 },
		{ id = "single_pop", cfg = { duration_s = 1.4285, base_delay_s = 0.2227, min_delay_s = 0.1271 }, pops = 1, jitter = 0.05 },
	}) do
		local r = refSchedule(rc.cfg, rc.pops, rc.jitter)
		cases[#cases + 1] = {
			id = "cookoff_schedule/" .. rc.id,
			inputs = {
				duration_s = rc.cfg.duration_s, base_delay_s = rc.cfg.base_delay_s, min_delay_s = rc.cfg.min_delay_s,
				pop_count = rc.pops, duration_jitter = rc.jitter,
			},
			expected = { pop_count = r.pop_count, duration_s = r.duration_s, delays = json.array(r.delays) },
		}
	end

	local burnCases = json.array({})
	for _, rc in ipairs({
		{ id = "tick_quarter", rate = 25, intensity = 1, dt = 0.25 },
		{ id = "tick_stacked", rate = 25, intensity = 2.5, dt = 0.25 },
		{ id = "tick_full_second", rate = 40, intensity = 1.5, dt = 1.0 },
	}) do
		burnCases[#burnCases + 1] = {
			id = "burn/" .. rc.id,
			inputs = { rate_per_sec = rc.rate, intensity = rc.intensity, dt = rc.dt },
			expected = { damage = rc.rate * rc.intensity * rc.dt },
		}
	end

	write_fixture("cookoff_schedule_cases.json", {
		meta = make_meta({
			description = "ACE ammo cook-off pop-delay schedule (acf_ammo Think: Delay=max(MinDelay, BaseDelay*exp(-4*T)), T=elapsed/duration) + slice burn DoT tick formula.",
		}),
		schedule_cases = cases,
		burn_cases = burnCases,
	}, true)
end

print("[fixtures] done")
