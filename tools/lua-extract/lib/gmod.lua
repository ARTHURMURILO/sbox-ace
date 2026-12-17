-- Minimal Garry's Mod API shims for loading ACE Lua data modules under LuaJIT/Lua 5.1.
-- Only what the selected ACE modules touch at load/invocation time is implemented.
-- Unknown GMod namespaces are permissive no-op tables; real misses surface as errors
-- from ACE code rather than from the shim.

local M = {}

M.loaded_includes = {}

local function new_convar(name, default)
	local cv = { name = name, value = tostring(default or "") }
	function cv:GetString() return self.value end
	function cv:GetInt() return math.floor(tonumber(self.value) or 0) end
	function cv:GetFloat() return tonumber(self.value) or 0 end
	function cv:GetBool() return self:GetInt() ~= 0 end
	function cv:GetName() return self.name end
	function cv:SetString(v) self.value = tostring(v) end
	function cv:SetInt(v) self.value = tostring(v) end
	function cv:SetFloat(v) self.value = tostring(v) end
	return cv
end

-- A simple Source-style vector sufficient for the globals/functions that run at load.
local VectorMT = {}
VectorMT.__index = VectorMT
local function make_vector(x, y, z)
	return setmetatable({ __vector = true, x = x or 0, y = y or 0, z = z or 0 }, VectorMT)
end
function VectorMT:Length() return math.sqrt(self.x * self.x + self.y * self.y + self.z * self.z) end
function VectorMT:LengthSqr() return self.x * self.x + self.y * self.y + self.z * self.z end
function VectorMT:GetNormalized()
	local l = self:Length()
	if l == 0 then return make_vector(0, 0, 0) end
	return make_vector(self.x / l, self.y / l, self.z / l)
end
function VectorMT:Dot(o) return self.x * o.x + self.y * o.y + self.z * o.z end
function VectorMT:Cross(o)
	return make_vector(self.y * o.z - self.z * o.y, self.z * o.x - self.x * o.z, self.x * o.y - self.y * o.x)
end
function VectorMT:Distance(o) return (self - o):Length() end
function VectorMT:Angle() return setmetatable({ __angle = true, p = 0, y = 0, r = 0 }, { __index = {} }) end
-- Lua 5.1 resolves `scalar op vector` through the vector's metatable with the scalar as
-- self, so every operator must accept a number on the left as well as on the right.
local function components(v) return v.x, v.y, v.z end
function VectorMT:__add(o)
	if type(self) == "number" and type(o) == "table" then
		local x, y, z = components(o)
		return make_vector(self + x, self + y, self + z)
	end
	if type(self) == "table" and type(o) == "number" then
		return make_vector(self.x + o, self.y + o, self.z + o)
	end
	return make_vector(self.x + o.x, self.y + o.y, self.z + o.z)
end
function VectorMT:__sub(o)
	if type(self) == "number" and type(o) == "table" then
		local x, y, z = components(o)
		return make_vector(self - x, self - y, self - z)
	end
	if type(self) == "table" and type(o) == "number" then
		return make_vector(self.x - o, self.y - o, self.z - o)
	end
	return make_vector(self.x - o.x, self.y - o.y, self.z - o.z)
end
function VectorMT:__mul(o)
	if type(self) == "number" and type(o) == "table" then
		local x, y, z = components(o)
		return make_vector(self * x, self * y, self * z)
	end
	if type(self) == "table" and type(o) == "number" then
		return make_vector(self.x * o, self.y * o, self.z * o)
	end
	return make_vector(self.x * o.x, self.y * o.y, self.z * o.z)
end
function VectorMT:__div(o)
	if type(self) == "number" and type(o) == "table" then
		local x, y, z = components(o)
		return make_vector(self / x, self / y, self / z)
	end
	if type(self) == "table" and type(o) == "number" then
		return make_vector(self.x / o, self.y / o, self.z / o)
	end
	return make_vector(self.x / o.x, self.y / o.y, self.z / o.z)
end
function VectorMT:__unm() return make_vector(-self.x, -self.y, -self.z) end
function VectorMT:__eq(a, b) return a.x == b.x and a.y == b.y and a.z == b.z end
function VectorMT:__tostring() return string.format("Vector(%g, %g, %g)", self.x, self.y, self.z) end

local AngleMT = { __index = {} }
local function make_angle(p, y, r)
	return setmetatable({ __angle = true, p = p or 0, y = y or 0, r = r or 0 }, AngleMT)
end

local function make_color(r, g, b, a)
	return { r = r or 255, g = g or 255, b = b or 255, a = a or 255 }
end

local function passthrough()
	local t = {}
	setmetatable(t, {
		__index = function(self, key)
			local fn = function() return nil end
			rawset(self, key, fn)
			return fn
		end,
	})
	return t
end

local function extend_table_helpers()
	function table.Inherit(tbl1, tbl2)
		tbl1 = tbl1 or {}
		tbl1.Base = tbl2.Base or tbl2
		setmetatable(tbl1, { __index = tbl2 })
		return tbl1
	end

	function table.Merge(dest, src)
		if not dest then return dest end
		if not src then return dest end
		if dest == src then return dest end
		for k, v in pairs(src) do
			if type(v) == "table" and type(dest[k]) == "table" then
				table.Merge(dest[k], v)
			else
				dest[k] = v
			end
		end
		return dest
	end

	function table.Copy(src, lookup)
		lookup = lookup or {}
		if lookup[src] then return lookup[src] end
		local dst = {}
		lookup[src] = dst
		for k, v in pairs(src) do
			if type(v) == "table" then
				dst[k] = table.Copy(v, lookup)
			else
				dst[k] = v
			end
		end
		return setmetatable(dst, getmetatable(src))
	end

	function table.IsEmpty(t) return next(t) == nil end
	function table.Count(t) local n = 0 for _ in pairs(t) do n = n + 1 end return n end
	function table.GetKeys(t)
		local keys = {}
		for k in pairs(t) do keys[#keys + 1] = k end
		return keys
	end
	function table.HasValue(t, v)
		for _, value in pairs(t) do if value == v then return true end end
		return false
	end
	function table.Random(t)
		local keys = table.GetKeys(t)
		if #keys == 0 then return nil end
		local k = keys[math.random(1, #keys)]
		return t[k], k
	end
	function table.Add(dst, src)
		for _, v in ipairs(src) do dst[#dst + 1] = v end
		return dst
	end

	function math.Clamp(x, min, max)
		if x < min then return min end
		if x > max then return max end
		return x
	end
	function math.Remap(x, inMin, inMax, outMin, outMax)
		if inMin == inMax then return outMin end
		return outMin + (x - inMin) * (outMax - outMin) / (inMax - inMin)
	end
	-- GMod: garrysmod/lua/includes/extensions/math.lua math.Round
	--   mult = 10^(idp or 0); return math.floor(num * mult + 0.5) / mult
	-- (same floor formula for negatives; math.Truncate is the towards-zero helper).
	function math.Round(x, decimals)
		local mult = 10 ^ (decimals or 0)
		return math.floor(x * mult + 0.5) / mult
	end
	function math.Rand(a, b) return a + math.random() * (b - a) end
	function math.NormalizeAngle(a) return a end
	function math.Approach(cur, target, inc)
		if cur < target then return math.min(cur + inc, target) end
		return math.max(cur - inc, target)
	end
	-- ACE code sometimes uses capitalised aliases.
	math.Min = math.min
	math.Max = math.max
	math.Abs = math.abs
	math.Floor = math.floor
	math.Ceil = math.ceil

	function string.Explode(sep, str, withpattern)
		if sep == "" then return { str } end
		local out = {}
		local pattern = withpattern and sep or ("(" .. sep:gsub("([^%w])", "%%%1") .. ")")
		local first = 1
		while true do
			local s, e = string.find(str, pattern, first)
			if not s then out[#out + 1] = string.sub(str, first) break end
			out[#out + 1] = string.sub(str, first, s - 1)
			first = e + 1
		end
		return out
	end
	function string.Split(str, sep) return string.Explode(sep, str) end
	function string.StartWith(str, prefix) return string.sub(str, 1, #prefix) == prefix end
	function string.EndsWith(str, suffix) return suffix == "" or string.sub(str, -#suffix) == suffix end
	function string.Trim(str) return (str:gsub("^%s+", ""):gsub("%s+$", "")) end
	function string.Left(str, n) return string.sub(str, 1, n) end
	function string.Right(str, n) return string.sub(str, -n) end
end

-- Install the GMod environment into the real global table. The ACE modules use
-- plain globals (AddCSLuaFile, include, SERVER, ACE, ...), so this is intentional.
function M.install(opts)
	opts = opts or {}
	M.convars = {}
	M.hooks = {}
	M.timers = {}
	M.print_calls = {}
	extend_table_helpers()

	SERVER = opts.server ~= false
	CLIENT = not SERVER

	AddCSLuaFile = function(path) end
	include = function(path)
		M.loaded_includes[#M.loaded_includes + 1] = path
		return nil -- deliberate no-op: callers load selected modules explicitly
	end
	RunConsoleCommand = function() end
	Msg = function() end
	MsgN = function() end
	PrintTable = function() end
	ErrorNoHalt = function() end
	ErrorNoHaltWithStack = function() end
	Error = function() end
	if not opts.verbose then
		local real_print = print
		print = function(...)
			M.print_calls[#M.print_calls + 1] = table.concat({ ... }, " ")
		end
	end

	Vector = make_vector
	Angle = make_angle
	Color = make_color
	VectorRand = function() return make_vector(math.random() * 2 - 1, math.random() * 2 - 1, math.random() * 2 - 1):GetNormalized() end
	vector_origin = make_vector(0, 0, 0)
	vector_up = make_vector(0, 0, 1)
	angle_zero = make_angle(0, 0, 0)
	NULL = setmetatable({}, { __tostring = function() return "NULL" end })

	-- Source/GMod enums referenced at load time by some ACE modules.
	COLLISION_GROUP_NONE = 0
	COLLISION_GROUP_WORLD = 1
	COLLISION_GROUP_VEHICLE = 2
	COLLISION_GROUP_INTERACTIVE = 4
	COLLISION_GROUP_PLAYER = 5
	COLLISION_GROUP_PASSABLE_DOOR = 14
	COLLISION_GROUP_IN_VEHICLE = 10
	COLLISION_GROUP_DEBRIS = 3
	MOVECOLLIDE_DEFAULT = 0
	SOLID_NONE = 0
	SOLID_BSP = 1
	SOLID_BBOX = 2
	SOLID_OBB = 3
	SOLID_OBBRUSH = 4
	SOLID_VPHYSICS = 6
	SOLID_CAPSULE = 7
	MAT_DEFAULT = 0
	MAT_ALIENFLESH = 1

	function IsValid(x) return type(x) == "table" and x ~= NULL end
	function istable(x) return type(x) == "table" end
	function isstring(x) return type(x) == "string" end
	function isnumber(x) return type(x) == "number" end
	function isbool(x) return type(x) == "boolean" end
	function isfunction(x) return type(x) == "function" end
	function isvector(x) return type(x) == "table" and x.__vector == true end
	function isangle(x) return type(x) == "table" and x.__angle == true end
	function isentity(x) return false end
	function ispanel(x) return false end
	function tobool(x)
		if type(x) == "string" then return x ~= "" and x ~= "0" end
		return x and true or false
	end

	file = {
		Exists = function() return false end,
		Find = function() return {} end,
		Read = function() return nil end,
		Write = function() end,
		Append = function() end,
		Delete = function() return false end,
		Time = function() return 0 end,
		Size = function() return 0 end,
	}
	hook = {
		Add = function(name, id, fn) M.hooks[#M.hooks + 1] = { name = name, id = id, fn = fn } end,
		Run = function() return nil end,
		Call = function() end,
		Remove = function() end,
		GetTable = function() return {} end,
	}
	game = {
		AddDecal = function() end,
		SinglePlayer = function() return false end,
		GetMap = function() return "ace_harness" end,
		GetIPAddress = function() return "127.0.0.1" end,
		GetGameFolder = function() return "garrysmod" end,
	}
	timer = {
		Simple = function(delay, fn) return 0 end,
		Create = function(name, delay, reps, fn) M.timers[#M.timers + 1] = { name = name } end,
		Exists = function() return false end,
		Remove = function() end,
	}
	cleanup = {
		Register = function() end,
		Add = function() end,
	}
	net = passthrough()
	cvars = {
		AddChangeCallback = function() end,
		RemoveChangeCallback = function() end,
	}
	util = passthrough()
	language = { Add = function() end }
	list = {
		Set = function() end,
		Get = function() return nil end,
		Add = function() end,
	}
	spawnmenu = passthrough()
	ents = { GetAll = function() return {} end, FindByClass = function() return {} end, GetByIndex = function() return nil end }
	player = { GetAll = function() return {} end, GetByID = function() return nil end }
	precache = { AddModel = function() end, AddSound = function() end, AddSent = function() end, Particle = function() end }
	resource = passthrough()
	concommand = { Add = function() end, Remove = function() end }
	render = passthrough()
	surface = passthrough()
	draw = passthrough()
	constraint = passthrough()
	safer = passthrough()
	menus = passthrough()
	matproxy = { Add = function() end }
	duplicator = passthrough()
	properties = { Add = function() end }
	player_manager = passthrough()
	ai = passthrough()
	navmesh = passthrough()
	effects = passthrough()
	sound = passthrough()
	sound = passthrough()
	GAMEMODE = {}
	GAMEMODE.AddNotify = function() end
	CurTime = function() return 0 end
	SysTime = function() return 0 end
	RealTime = function() return 0 end
	UnPredictedCurTime = function() return 0 end
	LocalPlayer = function() return nil end
	-- By default GetConVar returns nil: acf_globals' startup sync would otherwise feed
	-- string convar values into numeric math (GMod tolerates this; Lua 5.1 does not).
	-- Toggle M.return_convars when a module genuinely needs convar values.
	GetConVar = function(name)
		if M.return_convars then return M.convars[name] end
		return nil
	end
	CreateConVar = function(name, default)
		local cv = new_convar(name, default)
		M.convars[name] = cv
		return cv
	end
	CreateClientConVar = function(name, default)
		local cv = new_convar(name, default)
		M.convars[name] = cv
		return cv
	end
	GetGlobalString = function() return "" end
	GetGlobalInt = function() return 0 end
	GetGlobalFloat = function() return 0 end
	GetGlobalBool = function() return false end
end

function M.reset_convar(name, value)
	if M.convars[name] then M.convars[name]:SetString(tostring(value)) end
end

-- Load a Lua file into the global environment. `relative` is relative to the ACE repo.
function M.run_file(repo, relative)
	local path = repo .. "/" .. relative
	local chunk, err = loadfile(path)
	if not chunk then
		error("failed to load " .. path .. ": " .. tostring(err), 0)
	end
	local ok, result = xpcall(chunk, function(e)
		return debug.traceback("error in " .. relative .. ": " .. tostring(e), 2)
	end)
	if not ok then error(result, 0) end
	return result
end

function M.read(repo, relative)
	local f, err = io.open(repo .. "/" .. relative, "rb")
	if not f then error("cannot read " .. relative .. ": " .. tostring(err), 0) end
	local data = f:read("*a")
	f:close()
	return data
end

-- Copies plain data out of an ACE table, dropping functions and metatable-inherited Base links.
-- `skip` optionally maps key -> true to drop specific fields.
function M.plain(value, skip, seen)
	seen = seen or {}
	local tv = type(value)
	if tv == "string" or tv == "number" or tv == "boolean" then return value end
	if tv ~= "table" then return nil end
	if seen[value] then return "<cycle>" end
	seen[value] = true
	local out = {}
	for k, v in pairs(value) do
		if not (skip and skip[k]) and type(v) ~= "function" then
			if type(k) == "string" or type(k) == "number" then
				if type(v) == "table" then
					out[k] = M.plain(v, nil, seen)
				elseif type(v) == "string" or type(v) == "number" or type(v) == "boolean" then
					out[k] = v
				end
			end
		end
	end
	seen[value] = nil
	return out
end

function M.function_names(t)
	local names = {}
	for k, v in pairs(t) do
		if type(v) == "function" then names[#names + 1] = tostring(k) end
	end
	table.sort(names)
	return names
end

function M.count_entries(t)
	local n = 0
	for _ in pairs(t) do n = n + 1 end
	return n
end

return M
