#!/usr/bin/env luajit
-- ACE reference-data extraction harness (LuaJIT 2.1 / Lua 5.1 semantics).
--
-- Usage (from sbox-ace/):
--   luajit tools/lua-extract/run.lua <dataset> [--repo PATH] [--out DIR] [--verbose]
-- Datasets: globals, armor, guns, rounds, points, legality, all
-- Default repo: $ACE_REPO or ../ArmoredCombatExtended (read-only reference checkout)
-- Default out:  tests/fixtures/ace-data

local function script_dir()
	local src = debug.getinfo(1, "S").source:sub(2)
	return src:match("^(.*)/[^/]*$") or "."
end

local here = script_dir()
package.path = here .. "/lib/?.lua;" .. here .. "/?.lua;" .. package.path

local datasets = {
	globals = require("extract.globals"),
	armor = require("extract.armor"),
	guns = require("extract.guns"),
	rounds = require("extract.rounds"),
	points = require("extract.points"),
	legality = require("extract.legality"),
}
local order = { "globals", "armor", "guns", "rounds", "points", "legality" }

local function usage()
	io.stderr:write("usage: luajit tools/lua-extract/run.lua <" .. table.concat(order, "|") .. "|all> [--repo PATH] [--out DIR] [--verbose]\n")
end

local positional = {}
local opts = {
	repo = os.getenv("ACE_REPO") or "../ArmoredCombatExtended",
	out = "tests/fixtures/ace-data",
	verbose = false,
}
local i = 1
while i <= #arg do
	local a = arg[i]
	if a == "--repo" then i = i + 1; opts.repo = assert(arg[i], "--repo needs a path")
	elseif a == "--out" then i = i + 1; opts.out = assert(arg[i], "--out needs a path")
	elseif a == "--verbose" then opts.verbose = true
	elseif a == "--help" or a == "-h" then usage(); os.exit(0)
	elseif a:sub(1, 1) == "-" then io.stderr:write("unknown option " .. a .. "\n"); usage(); os.exit(2)
	else positional[#positional + 1] = a end
	i = i + 1
end

local selected = positional[1]
if not selected then usage(); os.exit(2) end

local function resolve(repo)
	local p = io.popen("realpath " .. require("util").shell_quote(repo) .. " 2>/dev/null")
	local out = p and p:read("*l")
	if p then p:close() end
	if not out or out == "" then error("cannot resolve ACE repo path: " .. repo) end
	local ok = io.open(out .. "/lua/acf/shared/sh_ace_loader.lua", "rb")
	if not ok then error("not an ACE repo (missing lua/acf/shared/sh_ace_loader.lua): " .. out) end
	ok:close()
	return out
end

local repo = resolve(opts.repo)
-- Relative output paths are relative to the sbox-ace working directory.
local out_dir = opts.out
if selected ~= "all" then
	os.execute("mkdir -p " .. require("util").shell_quote(out_dir))
end

local list
if selected == "all" then
	list = order
else
	list = { selected }
end

for _, name in ipairs(list) do
	local extractor = datasets[name]
	if not extractor then
		io.stderr:write("unknown dataset: " .. name .. "\n"); usage(); os.exit(2)
	end
	-- Each dataset gets a fresh process-like global state. Run it in a child LuaJIT so one
	-- extraction cannot leak ACE globals into the next. `all` therefore shells out.
	if selected == "all" then
		local cmd = string.format("luajit %s %s --repo %s --out %s%s",
			require("util").shell_quote(here .. "/run.lua"), name,
			require("util").shell_quote(repo), require("util").shell_quote(out_dir),
			opts.verbose and " --verbose" or "")
		local rc = os.execute(cmd)
		if rc ~= 0 and rc ~= true then os.exit(1) end
	else
		local files = extractor(repo, opts)
		for _, item in ipairs(files) do
			require("util").write_json(out_dir, item.file, item.data)
		end
	end
end
