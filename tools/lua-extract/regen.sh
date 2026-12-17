#!/bin/sh
# Regenerate every Core-owned ACE reference fixture in tests/fixtures/ace-data,
# then regenerate the C# gun tables from the gun fixtures.
# Usage: tools/lua-extract/regen.sh [path-to-ACE-repo]
set -eu
here=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
root=$(CDPATH= cd -- "$here/../.." && pwd)
repo=${1:-${ACE_REPO:-$root/../ArmoredCombatExtended}}
mkdir -p "$root/tests/fixtures/ace-data"
cd "$root"
for dataset in globals armor guns rounds points legality; do
	luajit tools/lua-extract/run.lua "$dataset" --repo "$repo" --out tests/fixtures/ace-data
done
python3 tools/lua-extract/generate_guns.py
