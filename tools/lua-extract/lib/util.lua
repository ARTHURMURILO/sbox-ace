local json = require("json")
local gmod = require("gmod")

local M = {}

local function shell_quote(s)
	return "'" .. tostring(s):gsub("'", "'\\''") .. "'"
end
M.shell_quote = shell_quote

function M.git_commit(repo)
	local pipe = io.popen("git -C " .. shell_quote(repo) .. " rev-parse HEAD 2>/dev/null")
	if not pipe then return nil end
	local out = pipe:read("*l")
	pipe:close()
	return out
end

-- Sorted list of .lua basenames directly inside `rel_dir` of the ACE repo.
function M.list_lua(repo, rel_dir)
	local dir = repo .. "/" .. rel_dir
	local pipe = io.popen("find " .. shell_quote(dir) .. " -maxdepth 1 -type f -name '*.lua' -printf '%f\\n' | sort")
	if not pipe then error("cannot list " .. dir) end
	local files = {}
	for line in pipe:lines() do files[#files + 1] = line end
	pipe:close()
	return files
end

-- Convert an arbitrary Lua value into JSON-encodable values. Tables with contiguous
-- 1..n integer keys become JSON arrays; everything else becomes an object.
function M.jsonify(value, seen)
	local tv = type(value)
	if tv == "number" or tv == "string" or tv == "boolean" or tv == "nil" then return value end
	if tv ~= "table" then return nil end
	if value.__vector then return { x = value.x, y = value.y, z = value.z } end
	if value.__angle then return { p = value.p, y = value.y, r = value.r } end
	seen = seen or {}
	if seen[value] then return "<cycle>" end
	seen[value] = true
	local count, max, array = 0, 0, true
	for k in pairs(value) do
		count = count + 1
		if type(k) ~= "number" or k < 1 or k % 1 ~= 0 then
			array = false
		elseif k > max then
			max = k
		end
	end
	local out
	if array and count > 0 and max == count then
		out = json.array({})
		for i = 1, count do out[i] = M.jsonify(value[i], seen) end
	else
		out = {}
		for k, v in pairs(value) do
			if type(k) == "number" then k = tostring(k) end
			if type(k) == "string" then out[k] = M.jsonify(v, seen) end
		end
	end
	seen[value] = nil
	return out
end

function M.meta(repo, fields)
	local meta = {
		schema = 1,
		generator = "tools/lua-extract/run.lua",
		repo_commit = M.git_commit(repo),
	}
	for k, v in pairs(fields or {}) do meta[k] = M.jsonify(v) end
	return meta
end

function M.write_json(out_dir, filename, data)
	local path = out_dir .. "/" .. filename
	local f, err = io.open(path, "wb")
	if not f then error("cannot open " .. path .. " for writing: " .. tostring(err)) end
	f:write(json.encode(data, true), "\n")
	f:close()
	io.stderr:write("wrote " .. path .. "\n")
end

function M.function_names(t)
	local names = {}
	for k, v in pairs(t) do
		if type(v) == "function" then names[#names + 1] = tostring(k) end
	end
	table.sort(names)
	return json.array(names)
end

-- Flatten a table that uses GMod's table.Inherit (Base field + __index metatable).
function M.flatten_inherited(tbl, skip)
	local out = gmod.plain(tbl, skip or { Base = true })
	local base = rawget(tbl, "Base")
	if type(base) == "table" then
		for k, v in pairs(base) do
			if k ~= "Base" and out[k] == nil and type(v) ~= "function" and type(v) ~= "table" then
				out[k] = v
			end
		end
	end
	return out
end

function M.sorted_keys(t)
	local keys = {}
	for k in pairs(t) do keys[#keys + 1] = k end
	table.sort(keys, function(a, b) return tostring(a) < tostring(b) end)
	return keys
end

return M
