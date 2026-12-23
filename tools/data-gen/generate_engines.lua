-- Runs the GMod ACE engine definition files with a stubbed ACE table and prints data
-- for tools/data-gen/generate_engines.py:
--   #curve|<engine type>|<v1,v2,...>          generic torque curves
--   <id>|<name>|<fuel>|<engine type>|<torque>|<flywheelmass>|<idlerpm>|<limitrpm>|<weight>|<curve or empty>|<category>|<model>|<sound>|<pitch>|<flywheeloverride>|<istrans>
--
-- Usage: luajit tools/data-gen/generate_engines.lua <path to lua/acf/shared/engines>

local path = arg[1]
if not path then
	io.stderr:write("usage: luajit generate_engines.lua <engines dir>\n")
	os.exit(2)
end

ACE = {}

local lines = {}

function ACE.DefineEngine( id, data )
	local curve = ""
	if data.torquecurve then
		curve = table.concat( data.torquecurve, "," )
	end
	lines[#lines + 1] = table.concat( {
		id,
		data.name or "",
		data.fuel or "",
		data.enginetype or "",
		tostring( data.torque or 0 ),
		tostring( data.flywheelmass or 0 ),
		tostring( data.idlerpm or 0 ),
		tostring( data.limitrpm or 0 ),
		tostring( data.weight or 0 ),
		curve,
		data.category or "",
		data.model or "",
		data.sound or "",
		tostring( data.pitch or 100 ),
		tostring( data.flywheeloverride or 0 ),
		tostring( data.istrans or false ),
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

if ACE.GenericTorqueCurves then
	local names = {}
	for name in pairs( ACE.GenericTorqueCurves ) do names[#names + 1] = name end
	table.sort( names )
	for _, name in ipairs( names ) do
		print( "#curve|" .. name .. "|" .. table.concat( ACE.GenericTorqueCurves[name], "," ) )
	end
end

for _, line in ipairs( lines ) do
	print( line )
end
