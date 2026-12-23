-- Generates tests/fixtures/mobility/engine_cases.json from the GMod ACE math.
--
-- Source of the ported formulas:
--   lua/acf/shared/sh_ace_functions.lua        ACE_CalcCurve, ACE_CalcEnginePerformanceData
--   lua/entities/acf_engine/init.lua           CalcRPM torque/drag/flywheel/fuel block
--   lua/acf/shared/engines/ace_engine_properties.lua  FuelDensity, Efficiency, generic curves
--
-- Run from the repo root with LuaJIT:
--   luajit tools/mobility-gen/generate_engine_fixtures.lua > tests/fixtures/mobility/engine_cases.json
--
-- GMod's math.Remap/math.Clamp are not in stock LuaJIT, so they are defined here.

local floor = math.floor

local function Clamp(v, lo, hi)
	return math.max(lo, math.min(hi, v))
end

local function Remap(value, inMin, inMax, outMin, outMax)
	return outMin + (value - inMin) * (outMax - outMin) / (inMax - inMin)
end

local function CalcCurve(Points, Pos)
	local Count = #Points
	if Count < 3 then return 0 end

	if Pos <= 0 then
		return Points[1]
	elseif Pos >= 1 then
		return Points[Count]
	end

	local T = (Pos * (Count - 1)) % 1
	local Current = floor(Pos * (Count - 1) + 1)
	local P0 = Points[Clamp(Current - 1, 1, Count - 2)]
	local P1 = Points[Clamp(Current, 1, Count - 1)]
	local P2 = Points[Clamp(Current + 1, 2, Count)]
	local P3 = Points[Clamp(Current + 2, 3, Count)]

	return 0.5 * ((2 * P1) +
		(P2 - P0) * T +
		(2 * P0 - 5 * P1 + 4 * P2 - P3) * T ^ 2 +
		(3 * P1 - P0 - 3 * P2 + P3) * T ^ 3)
end

local function CalcEnginePerformanceData(curve, maxTq, idle, redline)
	local peakTq = 0
	local peakTqRPM
	local peakPower = 0
	local peakPowerRPM
	local powerTable = {}
	local res = 32

	for i = 0, res do
		local rpm = i / res * redline
		local perc = Remap(rpm, idle, redline, 0, 1)
		local curTq = CalcCurve(curve, perc)
		local power = maxTq * curTq * rpm / 9548.8
		powerTable[i] = power
		if power > peakPower then
			peakPower = power
			peakPowerRPM = rpm
		end
		if Clamp(curTq, 0, 1) > peakTq then
			peakTq = curTq
			peakTqRPM = rpm
		end
	end

	local powerbandMinRPM
	local powerbandMaxRPM
	for i = 0, res do
		local powerFrac = powerTable[i] / peakPower
		local rpm = i / res * redline
		if powerFrac > 0.9 and not powerbandMinRPM then
			powerbandMinRPM = rpm
		end
		if (powerbandMinRPM and powerFrac < 0.9 and not powerbandMaxRPM) or (i == res and not powerbandMaxRPM) then
			powerbandMaxRPM = rpm
		end
	end

	return {
		peak_tq_rpm = peakTqRPM,
		peak_power_kw = peakPower,
		peak_power_rpm = peakPowerRPM,
		powerband_min_rpm = powerbandMinRPM,
		powerband_max_rpm = powerbandMaxRPM,
	}
end

-- ACE.Efficiency, only the types used by the fixture engines.
local Efficiency = {
	GenericPetrol = 0.203,
	GenericDiesel = 0.162,
	Turbine = 0.25,
	Electric = 0.6,
}

local function FuelUse(engineType, peakKw)
	return 10 * Efficiency[engineType] * peakKw / (60 * 60)
end

-- One engine tick (the torque/flywheel/fuel block of acf_engine CalcRPM).
local function Step(engine, perf, state, dt, density)
	local inertia = engine.flywheelmass * 3.1416 ^ 2
	local rpmBefore = state.rpm
	local perc = Remap(state.rpm, engine.idlerpm, engine.limitrpm, 0, 1)
	local torque = state.throttle * CalcCurve(engine.curve, perc) * engine.torque
		* ((state.rpm < engine.limitrpm) and 1 or 0)

	local drag = engine.torque * (math.max(state.rpm - engine.idlerpm, 0) / perf.powerband_max_rpm)
		* (1 - state.throttle) / inertia
	local load = state.load or 0
	state.rpm = Clamp(state.rpm + (torque - load) / inertia - drag, 0, engine.limitrpm)

	local consumption
	if engine.fueltype == "Electric" then
		consumption = (torque * rpmBefore / 9548.8) * (4 / (Efficiency.Electric * 3600)) * dt
	else
		local fuelUse = FuelUse(engine.enginetype, perf.peak_power_kw)
		local load = 0.3 + state.throttle * 0.7
		consumption = load * fuelUse * (rpmBefore / perf.peak_power_rpm) * dt / density
	end
	return torque, state.rpm, consumption
end

local GenericCurves = {
	GenericPetrol = { 0.3, 0.55, 0.7, 0.85, 1, 0.9, 0.7 },
	GenericDiesel = { 0.3, 0.9, 0.97, 1, 0.95, 0.9, 0.8, 0.65 },
	Turbine = { 0.8, 1, 0.9, 0.8, 0.6, 0.4, 0.2, 0.1 },
	Electric = { 1, 0.99, 0.95, 0.6, 0.2 },
}

local Engines = {
	{ id = "1.4-B4", enginetype = "GenericPetrol", torque = 158, flywheelmass = 0.06, idlerpm = 600, limitrpm = 4500, fueltype = "Petrol" },
	{ id = "3.2-B4", enginetype = "GenericPetrol", torque = 378, flywheelmass = 0.15, idlerpm = 900, limitrpm = 6500, fueltype = "Petrol" },
	{ id = "2.4-B4", enginetype = "GenericDiesel", torque = 372, flywheelmass = 0.4, idlerpm = 550, limitrpm = 2800, fueltype = "Multifuel" },
	{ id = "Electric-Small", enginetype = "Electric", torque = 564, flywheelmass = 0.07, idlerpm = 0, limitrpm = 18215, fueltype = "Electric" },
}

local function Num(v)
	return string.format("%.17g", v)
end

local function JoinPoints(points)
	local parts = {}
	for i = 1, #points do parts[i] = Num(points[i]) end
	return table.concat(parts, ", ")
end

local out = {}

table.insert(out, "{")
table.insert(out, '  "source": "GMod ACE sh_ace_functions.lua + acf_engine/init.lua (generated by tools/mobility-gen/generate_engine_fixtures.lua)",')

-- Curve cases.
table.insert(out, '  "curve_cases": [')
local curvePoints = GenericCurves.GenericPetrol
local positions = { 0.0, 0.05, 0.1, 0.25, 0.4, 0.5, 0.65, 0.75, 0.9, 1.0 }
for i = 1, #positions do
	local pos = positions[i]
	table.insert(out, string.format('    { "pos": %s, "expected": %s }%s',
		Num(pos), Num(CalcCurve(curvePoints, pos)), i < #positions and "," or ""))
end
table.insert(out, "  ],")
table.insert(out, '  "curve_points": [ ' .. JoinPoints(curvePoints) .. " ],")

-- Performance cases.
table.insert(out, '  "performance_cases": [')
for i = 1, #Engines do
	local e = Engines[i]
	local curve = GenericCurves[e.enginetype]
	local perf = CalcEnginePerformanceData(curve, e.torque, e.idlerpm, e.limitrpm)
	table.insert(out, string.format(
		'    { "id": "%s", "engine_type": "%s", "max_torque": %s, "idle_rpm": %s, "redline_rpm": %s, "curve": [ %s ], "expected": { "peak_tq_rpm": %s, "peak_power_kw": %s, "peak_power_rpm": %s, "powerband_min_rpm": %s, "powerband_max_rpm": %s } }%s',
		e.id, e.enginetype, Num(e.torque), Num(e.idlerpm), Num(e.limitrpm),
		JoinPoints(curve),
		Num(perf.peak_tq_rpm), Num(perf.peak_power_kw), Num(perf.peak_power_rpm),
		Num(perf.powerband_min_rpm), Num(perf.powerband_max_rpm), i < #Engines and "," or ""))
end
table.insert(out, "  ],")

-- Step cases: two ticks at full throttle from idle, one at part throttle mid range.
table.insert(out, '  "step_cases": [')
local stepCases = {
	{ id = "1.4-B4/idle_full", engine = Engines[1], throttle = 1.0, dt = 0.1, rpm = 600, steps = 2, density = 0.745 },
	{ id = "3.2-B4/mid_part", engine = Engines[2], throttle = 0.5, dt = 0.05, rpm = 3000, steps = 2, density = 0.745 },
	{ id = "2.4-B4/idle_full", engine = Engines[3], throttle = 1.0, dt = 0.1, rpm = 550, steps = 2, density = 0.832 },
	{ id = "1.4-B4/loaded", engine = Engines[1], throttle = 1.0, dt = 0.1, rpm = 600, steps = 2, density = 0.745, load = 50 },
	{ id = "Electric-Small/launch", engine = Engines[4], throttle = 1.0, dt = 0.1, rpm = 1000, steps = 2, density = 1.35 },
}
for i = 1, #stepCases do
	local c = stepCases[i]
	local e = c.engine
	local curve = GenericCurves[e.enginetype]
	local perf = CalcEnginePerformanceData(curve, e.torque, e.idlerpm, e.limitrpm)
	local engine = { flywheelmass = e.flywheelmass, torque = e.torque, idlerpm = e.idlerpm, limitrpm = e.limitrpm, enginetype = e.enginetype, fueltype = e.fueltype, curve = curve }
	local state = { rpm = c.rpm, throttle = c.throttle, load = c.load }
	local torque, rpm = 0, c.rpm
	local totalFuel = 0
	for _ = 1, c.steps do
		local consumed
		torque, rpm, consumed = Step(engine, perf, state, c.dt, c.density)
		totalFuel = totalFuel + consumed
	end
	table.insert(out, string.format(
		'    { "id": "%s", "throttle": %s, "dt": %s, "start_rpm": %s, "steps": %d, "density": %s, "load": %s, "expected": { "rpm": %s, "last_torque": %s, "fuel_l": %s } }%s',
		c.id, Num(c.throttle), Num(c.dt), Num(c.rpm), c.steps, Num(c.density), Num(c.load or 0),
		Num(rpm), Num(torque), Num(totalFuel), i < #stepCases and "," or ""))
end
table.insert(out, "  ]")
-- ------------------------------------------------------------------ gearbox
out[#out] = out[#out] .. ","
-- acf_gearbox/init.lua: Calc ratio/auto-shift block, CalcWheel, Act torque request.
local function GearRatio(spec, state, inputRpm, tmin, tmax)
	if state.reverse then
		state.gearRatio = spec.reverse * spec.final
		return state.gearRatio
	end
	if spec.cvt and state.gear == 1 then
		local ratio
		if state.cvtRatio and state.cvtRatio > 0 then
			ratio = Clamp(state.cvtRatio, 0.01, 1)
		else
			local span = tmax - tmin
			if math.abs(span) < 1e-9 then span = 1 end
			ratio = Clamp((inputRpm - tmin) / span, 0.05, 1)
		end
		state.gearRatio = ratio * spec.final
	else
		local g = 0
		if state.gear == 0 then g = spec.neutral or 0
		elseif state.gear >= 1 and state.gear <= #spec.ratios then g = spec.ratios[state.gear] end
		state.gearRatio = g * spec.final
	end
	return state.gearRatio
end

local function ShiftPoint(points, gear)
	if gear < 0 or gear > #points then return -1 end
	return points[gear + 1]
end

local function AutoShift(spec, state, speed)
	if not spec.auto or not state.inGear then return state.gear end
	local gear = state.gear
	local up = ShiftPoint(state.shiftPoints, gear) * state.shiftScale
	local down = ShiftPoint(state.shiftPoints, gear - 1) * state.shiftScale
	if speed > up and gear < spec.gears and not state.hold then gear = gear + 1
	elseif speed < down then gear = gear - 1 end
	state.gear = Clamp(gear, 1, math.max(spec.gears, 1))
	return state.gear
end

local function WheelRpm(ang, ratio)
	if math.abs(ratio) < 1e-12 then return 0 end
	return ang / ratio / -6
end

local function RequestTorque(inputRpm, wheelRpm, inertia, clutch, ratio)
	if math.abs(ratio) < 1e-12 then return 0 end
	local pushing = false
	if inputRpm > 0 then pushing = wheelRpm < inputRpm
	elseif inputRpm < 0 then pushing = wheelRpm > inputRpm end
	if not pushing then return 0 end
	return math.min(clutch, (inputRpm - wheelRpm) * inertia)
end

local function SteerTorque(spec, steerRate, inputRpm, wheelRpm, inertia, clutch, ratio, side)
	local ntq = RequestTorque(inputRpm, wheelRpm, inertia, clutch, ratio)
	if math.abs(ratio) < 1e-12 then return 0 end
	local sign = 0
	if math.abs(steerRate) > 1e-9 then sign = steerRate / math.abs(steerRate) end
	local wheelTerm = side == 0 and (-wheelRpm * sign) or (wheelRpm * sign)
	local dtq = Clamp(steerRate * ((inputRpm * (math.abs(steerRate) + 1)) + wheelTerm) * inertia, -spec.maxTq, spec.maxTq)
	if side == 0 then return ntq + dtq end
	return ntq - dtq
end

local function TotalRequest(reqs, maxTq)
	local total = 0
	for i = 1, #reqs do total = total + math.abs(reqs[i]) end
	return math.min(total, maxTq)
end

local Ratios = { 0.1, 0.2, 0.3, -0.1 }

table.insert(out, '  "gearbox_ratio_cases": [')
local ratioCases = {
	{ cvt = false, gear = 0, cvtRatio = 0, input = 1000 },
	{ cvt = false, gear = 1, cvtRatio = 0, input = 1000 },
	{ cvt = false, gear = 3, cvtRatio = 0, input = 1000 },
	{ cvt = false, gear = 4, cvtRatio = 0, input = 1000 },
	{ cvt = true, gear = 1, cvtRatio = 0, input = 2000 },
	{ cvt = true, gear = 1, cvtRatio = 0.4, input = 2000 },
	{ cvt = true, gear = 2, cvtRatio = 0.4, input = 2000 },
	{ cvt = false, gear = 1, cvtRatio = 0, input = 1000, reverse = true },
}
for i = 1, #ratioCases do
	local c = ratioCases[i]
	local spec = { cvt = c.cvt, final = 2.5, ratios = Ratios, reverse = -0.5, neutral = 1.0 }
	local state = { gear = c.gear, cvtRatio = c.cvtRatio, gearRatio = 0, reverse = c.reverse }
	local ratio = GearRatio(spec, state, c.input, 800, 4000)
	table.insert(out, string.format(
		'    { "cvt": %s, "gear": %d, "cvt_ratio": %s, "input_rpm": %s, "target_min": 800, "target_max": 4000, "final": 2.5, "neutral_ratio": 1.0, "ratios": [ %s ], "reverse_ratio": -0.5, "reverse": %s, "expected_ratio": %s, "expected_cvt_ratio": %s }%s',
		c.cvt and "true" or "false", c.gear, Num(c.cvtRatio), Num(c.input), JoinPoints(Ratios), c.reverse and "true" or "false", Num(ratio), Num(state.cvtRatio), i < #ratioCases and "," or ""))
end
table.insert(out, "  ],")

table.insert(out, '  "gearbox_shift_cases": [')
local shiftCases = {
	{ gear = 1, speed = 100, hold = false },
	{ gear = 1, speed = 250, hold = false },
	{ gear = 2, speed = 450, hold = false },
	{ gear = 3, speed = 450, hold = false },
	{ gear = 3, speed = 650, hold = false },
	{ gear = 1, speed = 250, hold = true },
}
local shiftPoints = { -1, 200, 400, 600 }
for i = 1, #shiftCases do
	local c = shiftCases[i]
	local spec = { auto = true, gears = 4 }
	local state = { gear = c.gear, inGear = true, shiftPoints = shiftPoints, shiftScale = 1, hold = c.hold }
	local gear = AutoShift(spec, state, c.speed)
	table.insert(out, string.format(
		'    { "gear": %d, "speed": %s, "hold": %s, "shift_points": [ %s ], "shift_scale": 1, "expected_gear": %d }%s',
		c.gear, Num(c.speed), c.hold and "true" or "false", JoinPoints(shiftPoints), gear, i < #shiftCases and "," or ""))
end
table.insert(out, "  ],")

table.insert(out, '  "gearbox_torque_cases": [')
local torqueCases = {
	{ input = 2000, wheel = 500, inertia = 0.5, clutch = 1000, ratio = 0.25 },
	{ input = 2000, wheel = 2500, inertia = 0.5, clutch = 1000, ratio = 0.25 },
	{ input = -500, wheel = 200, inertia = 0.5, clutch = 1000, ratio = 0.25 },
	{ input = 1000, wheel = 500, inertia = 2.0, clutch = 300, ratio = 0.5 },
}
for i = 1, #torqueCases do
	local c = torqueCases[i]
	local torque = RequestTorque(c.input, c.wheel, c.inertia, c.clutch, c.ratio)
	table.insert(out, string.format(
		'    { "input_rpm": %s, "wheel_rpm": %s, "inertia": %s, "clutch": %s, "gear_ratio": %s, "expected": %s }%s',
		Num(c.input), Num(c.wheel), Num(c.inertia), Num(c.clutch), Num(c.ratio), Num(torque), i < #torqueCases and "," or ""))
end
table.insert(out, "  ],")

table.insert(out, '  "gearbox_steer_cases": [')
local steerCases = {
	{ rate = 0.3, input = 2000, wheel = 500, inertia = 0.5, clutch = 1000, ratio = 0.25, side = 0 },
	{ rate = 0.3, input = 2000, wheel = 500, inertia = 0.5, clutch = 1000, ratio = 0.25, side = 1 },
	{ rate = -0.5, input = 1500, wheel = 400, inertia = 0.4, clutch = 900, ratio = 0.3, side = 0 },
}
for i = 1, #steerCases do
	local c = steerCases[i]
	local spec = { maxTq = 1650 }
	local torque = SteerTorque(spec, c.rate, c.input, c.wheel, c.inertia, c.clutch, c.ratio, c.side)
	table.insert(out, string.format(
		'    { "steer_rate": %s, "input_rpm": %s, "wheel_rpm": %s, "inertia": %s, "clutch": %s, "gear_ratio": %s, "max_torque": 1650, "side": %d, "expected": %s }%s',
		Num(c.rate), Num(c.input), Num(c.wheel), Num(c.inertia), Num(c.clutch), Num(c.ratio), c.side, Num(torque), i < #steerCases and "," or ""))
end
table.insert(out, "  ],")

table.insert(out, '  "gearbox_total_cases": [')
local totalCases = {
	{ reqs = { 100, -250, 50 }, max = 300 },
	{ reqs = { 100, 250, 50 }, max = 300 },
	{ reqs = { -100, -100 }, max = 1650 },
}
for i = 1, #totalCases do
	local c = totalCases[i]
	local total = TotalRequest(c.reqs, c.max)
	table.insert(out, string.format(
		'    { "requests": [ %s ], "max_torque": %s, "expected": %s }%s',
		JoinPoints(c.reqs), Num(c.max), Num(total), i < #totalCases and "," or ""))
end
table.insert(out, "  ]")

table.insert(out, "}")



print(table.concat(out, "\n"))
