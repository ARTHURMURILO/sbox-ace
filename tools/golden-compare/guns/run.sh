#!/usr/bin/env bash
# Golden-compare the generated ACE gun data tables against the Lua extraction fixtures.
# Requires the .NET 9 SDK (present at ~/.dotnet/dotnet on this machine; not on PATH).
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")"
DOTNET_BIN="${DOTNET:-${HOME}/.dotnet/dotnet}"
if [ ! -x "${DOTNET_BIN}" ]; then DOTNET_BIN="$(command -v dotnet || true)"; fi
if [ -z "${DOTNET_BIN}" ]; then echo "dotnet SDK not found (set DOTNET=/path/to/dotnet)" >&2; exit 2; fi
exec "${DOTNET_BIN}" run --project AceGunGolden.csproj "$@"
