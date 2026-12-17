-- Dumps points/legality inputs: ACE.Legal constants loaded from sv_legality.lua (with convar
-- defaults from acf_globals.lua) plus the server convar defaults created at bootstrap.
local gmod = require("gmod")
local ace = require("ace")
local util = require("util")

return function(repo, opts)
	gmod.install({ server = true, verbose = opts.verbose })
	ace.load_globals(repo)
	-- Let sv_legality read the convar defaults that acf_globals just created.
	gmod.return_convars = true
	gmod.run_file(repo, "lua/acf/server/sv_legality.lua")

	local legal = util.jsonify(gmod.plain(ACE.Legal, { Base = true }))
	legal.functions = util.function_names(ACE.Legal)

	local convars = {}
	for name, cv in pairs(gmod.convars) do
		convars[name] = cv.value
	end
	-- Snapshot the handful of constants legality/points care about with ACE names.
	local constants = {}
	for _, name in ipairs({
		"PointsLimit", "MaxWeight", "Threshold", "ArmorMod", "AmmoMod",
		"LargeGunsThreshold", "LargeGunsRequireGunners",
		"LargeEngineThreshold", "LargeEnginesRequireDrivers",
		"EnginesRequireFuel", "Spalling", "SpallMult", "SpallDamageMult",
		"UseLegacyRecoil", "NormalizationFactor",
	}) do
		constants[name] = ACE[name]
	end

	return { {
		file = "legality.json",
		data = {
			meta = util.meta(repo, {
				source_files = { "lua/acf/server/sv_legality.lua", "lua/acf/server/sv_contraptionlegality.lua", "lua/autorun/acf_globals.lua" },
				note = "ACE.Legal values computed from server convar defaults (GetConVar was made to return the convars acf_globals created). functions lists callables such as NextCheck. server_convars contains defaults of every convar acf_globals.lua created. points_limit/weight are in constants. sv_contraptionlegality.lua was read for context but not executed.",
			}),
			constants = constants,
			legal = legal,
			server_convars = convars,
		},
	} }
end
