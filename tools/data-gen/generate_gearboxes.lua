-- Runs the GMod ACE gearbox definition files with a stubbed ACE table and prints one
-- TSV line per gearbox for tools/data-gen/generate_gearboxes.py:
--   id|name|maxtq|switch|gears|cvt|auto|doublediff|weight|category|0=0;1=0.1;...;-1=0.5|model|doubleclutch|parentable
--
-- Usage: luajit tools/data-gen/generate_gearboxes.lua <path to lua/acf/shared/gearboxes>

local path = arg[1]
if not path then
	io.stderr:write("usage: luajit generate_gearboxes.lua <gearboxes dir>\n")
	os.exit(2)
end

ACE = {}

local lines = {}

function ACE.DefineGearbox( id, data )
	local keys = {}
	if data.geartable then
		for k in pairs( data.geartable ) do keys[#keys + 1] = k end
	end
	table.sort( keys, function( a, b ) return tonumber( a ) < tonumber( b ) end )

	local parts = {}
	for i = 1, #keys do
		parts[i] = tostring( keys[i] ) .. "=" .. tostring( data.geartable[keys[i]] )
	end

	lines[#lines + 1] = table.concat( {
		id,
		data.name or "",
		tostring( data.maxtq or 0 ),
		tostring( data.switch or 0 ),
		tostring( data.gears or 0 ),
		tostring( data.cvt or false ),
		tostring( data.auto or false ),
		tostring( data.doublediff or false ),
		tostring( data.weight or 0 ),
		data.category or "",
		table.concat( parts, ";" ),
		data.model or "",
		tostring( data.doubleclutch or false ),
		tostring( data.parentable or false ),
	}, "|" )
end

local pipe = io.popen( 'ls "' .. path .. '"' )
local files = {}
for file in pipe:lines() do
	if file:match( "%.lua$" ) then files[#files + 1] = file end
end
pipe:close()
table.sort( files )

for _, file in ipairs( files ) do
	dofile( path .. "/" .. file )
end

for _, line in ipairs( lines ) do
	print( line )
end
