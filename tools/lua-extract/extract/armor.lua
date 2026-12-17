-- Dumps every ACE.ArmorTypes material table (lua/acf/shared/armor/*.lua) with SERVER=true,
-- so the presence of Material.ArmorResolution is observable. Material functions themselves
-- are not serialized; computed armor/ballistics goldens are Damage-owned.
local gmod = require("gmod")
local util = require("util")

return function(repo, opts)
	gmod.install({ server = true, verbose = opts.verbose })
	ACE = { ArmorTypes = {} }

	local files = util.list_lua(repo, "lua/acf/shared/armor")
	local source_by_id = {}
	for _, file in ipairs(files) do
		local before = {}
		for id in pairs(ACE.ArmorTypes) do before[id] = true end
		gmod.run_file(repo, "lua/acf/shared/armor/" .. file)
		for id in pairs(ACE.ArmorTypes) do
			if not before[id] then source_by_id[id] = "lua/acf/shared/armor/" .. file end
		end
	end

	local materials = {}
	for id, material in pairs(ACE.ArmorTypes) do
		local data = util.jsonify(gmod.plain(material, { Base = true }))
		data.has_ArmorResolution = type(material.ArmorResolution) == "function"
		data.has_GUI = type(material.gui) == "function"
		data.functions = util.function_names(material)
		data.source_file = source_by_id[id]
		materials[id] = data
	end

	return { {
		file = "armor_materials.json",
		data = {
			meta = util.meta(repo, {
				server = true,
				source_files = { "lua/acf/shared/armor/*.lua" },
				note = "All fields of each ACE.ArmorTypes table. has_ArmorResolution is true because modules loaded with SERVER=true. Field names match ACE exactly.",
			}),
			materials = materials,
		},
	} }
end
