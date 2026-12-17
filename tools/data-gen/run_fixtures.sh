#!/usr/bin/env bash
# Regenerate the damage/armor golden fixtures from the read-only ACE reference repo.
#
# Usage: tools/data-gen/run_fixtures.sh
# Optional env: ACE_REPO=/path/to/ArmoredCombatExtended (default: ../../ArmoredCombatExtended)
#               LUAI=luajit
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
SBOX_ACE="$(cd "${SCRIPT_DIR}/../.." && pwd)"
WORKSPACE="$(cd "${SBOX_ACE}/.." && pwd)"

export SBOX_ACE
export ACE_REPO="${ACE_REPO:-${WORKSPACE}/ArmoredCombatExtended}"
export ACE_COMMIT="$(git -C "${ACE_REPO}" rev-parse HEAD 2>/dev/null || true)"
export ACE_DIRTY="$(git -C "${ACE_REPO}" status --porcelain 2>/dev/null | head -c 1 || true)"
export LUAI="${LUAI:-luajit}"

if [ ! -f "${ACE_REPO}/lua/acf/server/sv_acfdamage.lua" ]; then
	echo "ACE_REPO does not look like the ACE checkout: ${ACE_REPO}" >&2
	exit 2
fi

mkdir -p "${SBOX_ACE}/tests/fixtures/damage"
exec "${LUAI}" "${SCRIPT_DIR}/lua/generate_damage_fixtures.lua"
