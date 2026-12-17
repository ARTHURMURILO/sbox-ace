-- Dumps round metadata and registrations (lua/acf/shared/rounds/*.lua).
-- Computed convert()/hit-resolution goldens are Damage-owned (tests/fixtures/damage/**).
local gmod = require("gmod")
local ace = require("ace")
local util = require("util")

return function(repo, opts)
	gmod.install({ server = true, verbose = opts.verbose })
	ace.load_globals(repo)
	ace.load_translation(repo)
	ace.load_loader(repo)
	ace.load_points(repo)
	ace.load_functions(repo)
	ace.load_roundfunctions(repo)

	-- Round.convert needs ACE.Weapons.Guns; load all guns too.
	for _, file in ipairs(util.list_lua(repo, "lua/acf/shared/guns")) do
		gmod.run_file(repo, "lua/acf/shared/guns/" .. file)
	end

	local source_by_type = {}
	local files = util.list_lua(repo, "lua/acf/shared/rounds")
	for _, file in ipairs(files) do
		if file ~= "ace_roundfunctions.lua" then
			local before = {}
			for id in pairs(ACE.RoundTypes) do before[id] = true end
			gmod.run_file(repo, "lua/acf/shared/rounds/" .. file)
			for id in pairs(ACE.RoundTypes) do
				if not before[id] then source_by_type[id] = "lua/acf/shared/rounds/" .. file end
			end
		end
	end

	local rounds = {}
	for id, round in pairs(ACE.RoundTypes) do
		local data = util.jsonify(gmod.plain(round, { Base = true }))
		data.functions = util.function_names(round)
		data.source_file = source_by_type[id]
		rounds[id] = data
	end

	local id_rounds = {}
	for netid, id in pairs(ACE.IdRounds) do
		id_rounds[tostring(netid)] = id
	end

	local ammo_blacklist = {}
	for typ, list in pairs(ACE.AmmoBlacklist) do
		ammo_blacklist[typ] = util.jsonify(list)
	end

	local meta = util.meta(repo, {
		server = true,
		source_files = { "lua/acf/shared/rounds/*.lua" },
		note = "Round tables as registered into ACE.RoundTypes. Field names match ACE (type, name, model, desc, netid, Type). functions lists the callable API (create, convert, propimpact, ...). netid map is in id_rounds; per-round ammo blacklists in ammo_blacklist.",
	})
	return { {
		file = "rounds.json",
		data = {
			meta = meta,
			round_count = gmod.count_entries(ACE.RoundTypes),
			rounds = rounds,
			id_rounds = id_rounds,
			ammo_blacklist = ammo_blacklist,
		},
	} }
end
