-- Dumps ACE scalar/table constants from lua/autorun/acf_globals.lua with engine-coupled
-- includes disabled. Function helpers are not serialized (they live on ACE_* globals
-- and in lua/acf/shared/sh_ace_functions.lua).
local gmod = require("gmod")
local ace = require("ace")
local util = require("util")

return function(repo, opts)
	gmod.install({ server = true, verbose = opts.verbose })
	ace.load_globals(repo)

	local values = {}
	for k, v in pairs(ACE) do
		if type(v) ~= "function" then
			values[k] = util.jsonify(v)
		end
	end

	return { {
		file = "globals.json",
		data = {
			meta = util.meta(repo, {
				source_files = { ace.SOURCE_FILES.globals },
				ace_version = ACE.Version,
				ace_year = ACE.Year,
				note = "Values of the ACE globals table after acf_globals.lua, with includes disabled. Keys match ACE names; function helpers are excluded.",
			}),
			values = values,
		},
	} }
end
