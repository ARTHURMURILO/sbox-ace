-- Dumps ACE weapon classes and gun definitions (lua/acf/shared/guns/*.lua).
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

	local files = util.list_lua(repo, "lua/acf/shared/guns")
	local gun_source, class_source = {}, {}
	for _, file in ipairs(files) do
		local before_guns, before_classes = {}, {}
		for id in pairs(ACE.Weapons.Guns) do before_guns[id] = true end
		for id in pairs(ACE.Classes.GunClass) do before_classes[id] = true end
		gmod.run_file(repo, "lua/acf/shared/guns/" .. file)
		for id in pairs(ACE.Weapons.Guns) do
			if not before_guns[id] then gun_source[id] = "lua/acf/shared/guns/" .. file end
		end
		for id in pairs(ACE.Classes.GunClass) do
			if not before_classes[id] then class_source[id] = "lua/acf/shared/guns/" .. file end
		end
	end

	local guns = {}
	for id, gun in pairs(ACE.Weapons.Guns) do
		local data = util.jsonify(util.flatten_inherited(gun, { Base = true }))
		data.source_file = gun_source[id]
		guns[id] = data
	end

	local classes = {}
	for id, class in pairs(ACE.Classes.GunClass) do
		local data = util.jsonify(gmod.plain(class, { Base = true }))
		data.source_file = class_source[id]
		classes[id] = data
	end

	-- Derived ammo-type availability. ACE's gun link check rejects Refill crates, then rejects a
	-- round type whose ACE.AmmoBlacklist list contains the gun class. Gun classes can also carry an
	-- ammoBlacklist array (FGL); we apply it for the friendly "which rounds can this gun use" list.
	for _, file in ipairs(util.list_lua(repo, "lua/acf/shared/rounds")) do
		if file ~= "ace_roundfunctions.lua" then
			gmod.run_file(repo, "lua/acf/shared/rounds/" .. file)
		end
	end

	local round_types = {}
	for roundType in pairs(ACE.RoundTypes) do round_types[#round_types + 1] = roundType end
	table.sort(round_types)

	local ammo_types_by_class = {}
	for classId, class in pairs(ACE.Classes.GunClass) do
		local allowed = {}
		local classBlacklist = class.ammoBlacklist
		for _, roundType in ipairs(round_types) do
			local blocked = roundType == "Refill" -- ACE gun link refuses Refill crates outright
			local blacklist = ACE.AmmoBlacklist[roundType]
			if blacklist and table.HasValue(blacklist, classId) then blocked = true end
			if classBlacklist then
				for _, blockedType in ipairs(classBlacklist) do
					if blockedType == roundType then blocked = true end
				end
			end
			if not blocked then allowed[#allowed + 1] = roundType end
		end
		ammo_types_by_class[classId] = allowed
	end

	local muzzle_flashes = {}
	for id, flash in pairs(ACE.MuzzleFlashes or {}) do
		local data = util.jsonify(gmod.plain(flash, { Base = true }))
		data.functions = util.function_names(flash)
		muzzle_flashes[id] = data
	end

	local meta = util.meta(repo, {
		server = true,
		source_files = { "lua/acf/shared/guns/*.lua" },
		ace_year = ACE.Year,
		note = "Guns registered through ACE.DefineGun/ACE.DefineGunClass (the loader's ACE_Define* functions via the ACE metatable). Inherited ent/type fields are materialized from the Base table. Data filtered by ACE_DefineGun's year < ACE.Year rule, exactly as in game. ammo_types_by_class is derived by executing the loaded round definitions: every ACE.RoundTypes entry except Refill, minus classes listed in ACE.AmmoBlacklist[roundType], minus the class's own ammoBlacklist.",
	})
	return {
		{ file = "guns.json", data = {
			meta = meta,
			gun_count = gmod.count_entries(ACE.Weapons.Guns),
			guns = guns,
			round_types = util.jsonify(round_types),
			ammo_types_by_class = util.jsonify(ammo_types_by_class),
		} },
		{ file = "gun_classes.json", data = { meta = meta, gun_class_count = gmod.count_entries(ACE.Classes.GunClass), gun_classes = classes, muzzle_flashes = muzzle_flashes } },
	}
end
