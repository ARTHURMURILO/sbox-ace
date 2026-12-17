-- Minimal deterministic JSON encoder for the ACE extraction harness (Lua 5.1 / LuaJIT).
-- Objects have their keys sorted; use json.array() for explicit arrays (including empty ones).

local json = {}

local array_mt = { __jsontype = "array" }

-- Explicit JSON null for places where a Lua nil return must be recorded.
json = { null = setmetatable({ __jsontype = "null" }, {}) }

function json.array(t)
	return setmetatable(t or {}, array_mt)
end

function json.is_array(t)
	return getmetatable(t) == array_mt
end

local function escape_char(c)
	local byte = string.byte(c)
	if byte == 34 then return '\\"' end
	if byte == 92 then return "\\\\" end
	if byte == 8 then return "\\b" end
	if byte == 9 then return "\\t" end
	if byte == 10 then return "\\n" end
	if byte == 12 then return "\\f" end
	if byte == 13 then return "\\r" end
	if byte < 32 then return string.format("\\u%04x", byte) end
	return c
end

function json.escape(s)
	s = s:gsub('[%z\1-\31\\"]', escape_char)
	return '"' .. s .. '"'
end

local function encode_number(n)
	if n ~= n then return "null" end -- NaN is not representable in JSON.
	if n == math.huge then return "null" end
	if n == -math.huge then return "null" end
	if n == 0 then return "0" end
	return string.format("%.17g", n)
end

local function sorted_keys(t)
	local keys = {}
	for k in pairs(t) do
		if type(k) ~= "string" and type(k) ~= "number" then
			error("cannot encode JSON key of type " .. type(k))
		end
		keys[#keys + 1] = k
	end
	table.sort(keys, function(a, b)
		if type(a) == type(b) then return a < b end
		return type(a) < type(b)
	end)
	return keys
end

local encode_value

local function encode_array(t, indent, level, seen)
	local parts = {}
	for i = 1, #t do
		parts[i] = encode_value(t[i], indent, level + 1, seen)
	end
	if #parts == 0 then return "[]" end
	if not indent then return "[" .. table.concat(parts, ",") .. "]" end
	local pad = string.rep(indent, level + 1)
	return "[\n" .. pad .. table.concat(parts, ",\n" .. pad) .. "\n" .. string.rep(indent, level) .. "]"
end

local function encode_object(t, indent, level, seen)
	local keys = sorted_keys(t)
	local parts = {}
	for i = 1, #keys do
		local k = keys[i]
		local v = t[k]
		if v ~= nil then
			local encoded_key = json.escape(tostring(k))
			if indent then
				parts[#parts + 1] = string.rep(indent, level + 1) .. encoded_key .. ": "
					.. encode_value(v, indent, level + 1, seen)
			else
				parts[#parts + 1] = encoded_key .. ":" .. encode_value(v, indent, level + 1, seen)
			end
		end
	end
	if #parts == 0 then return "{}" end
	if not indent then return "{" .. table.concat(parts, ",") .. "}" end
	return "{\n" .. table.concat(parts, ",\n") .. "\n" .. string.rep(indent, level) .. "}"
end

encode_value = function(v, indent, level, seen)
	if v == json.null then return "null" end
	local tv = type(v)
	if tv == "nil" then return "null" end
	if tv == "boolean" then return v and "true" or "false" end
	if tv == "number" then return encode_number(v) end
	if tv == "string" then return json.escape(v) end
	if tv ~= "table" then
		error("cannot encode JSON value of type " .. tv)
	end
	if v.__jsontype == "number" then
		return encode_number(v.value)
	end
	if v.__jsontype ~= nil and v.__jsontype ~= "array" then
		error("unknown __jsontype " .. tostring(v.__jsontype))
	end
	seen = seen or {}
	if seen[v] then error("cannot encode cyclic table") end
	seen[v] = true
	local ok, out
	if json.is_array(v) then
		ok, out = pcall(encode_array, v, indent, level, seen)
	else
		ok, out = pcall(encode_object, v, indent, level, seen)
	end
	seen[v] = nil
	if not ok then error(out, 0) end
	return out
end

-- Encode a value to a JSON string. Pass pretty=true for two-space indentation.
function json.encode(v, pretty)
	return encode_value(v, pretty and "  " or nil, 0, nil)
end

-- Helper for a value that must survive only as a number in JSON.
function json.number(value)
	return setmetatable({ __jsontype = "number", value = value }, array_mt)
end

function json.write(path, v, pretty)
	local data = json.encode(v, pretty ~= false) .. "\n"
	local f, err = io.open(path, "wb")
	if not f then error("cannot open " .. path .. " for writing: " .. tostring(err)) end
	f:write(data)
	f:close()
	return data
end

return json
