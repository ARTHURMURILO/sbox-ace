-- Loads selected ACE Lua modules under the GMod shim, mirroring the real bootstrap order
-- without executing engine-coupled files. All paths are relative to the ACE repo root.

local gmod = require("gmod")
local M = {}

M.SOURCE_FILES = {
	globals = "lua/autorun/acf_globals.lua",
	translation = "lua/autorun/translation/ace_translationpacks.lua",
	loader = "lua/acf/shared/sh_ace_loader.lua",
	functions = "lua/acf/shared/sh_ace_functions.lua",
	points = "lua/acf/shared/sh_ace_points_model.lua",
	roundfunctions = "lua/acf/shared/rounds/ace_roundfunctions.lua",
}

-- Load acf_globals.lua. Its include() calls are no-ops; this only installs constants,
-- the ACE namespace/metatable and helper definitions.
function M.load_globals(repo)
	gmod.run_file(repo, M.SOURCE_FILES.globals)
	return ACE
end

function M.load_translation(repo)
	gmod.run_file(repo, M.SOURCE_FILES.translation)
	return ACE.Translation
end

-- Defines ACE_DefineGun/ACE_DefineGunClass etc. The folder scan inside the loader is a
-- no-op under the shim, leaving ACE.Classes/ACE.Weapons pointing at empty tables that
-- ACE_Define* fills when data files are loaded afterwards.
function M.load_loader(repo)
	gmod.run_file(repo, M.SOURCE_FILES.loader)
	return ACE
end

-- Pure points model. It only needs ACE; load it into a fresh ACE table like ACE's own
-- LuaJIT self-test does.
function M.load_points_only(repo)
	ACE = ACE or {}
	gmod.run_file(repo, M.SOURCE_FILES.points)
	return ACE.Points
end

function M.load_points(repo)
	gmod.run_file(repo, M.SOURCE_FILES.points)
	return ACE.Points
end

function M.load_functions(repo)
	gmod.run_file(repo, M.SOURCE_FILES.functions)
	return ACE
end

function M.load_roundfunctions(repo)
	gmod.run_file(repo, M.SOURCE_FILES.roundfunctions)
	return ACE
end

return M
