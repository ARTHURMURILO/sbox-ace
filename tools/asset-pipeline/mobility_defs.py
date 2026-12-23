"""Read ACE mobility definition tables (engines, gearboxes, fuel tanks) from the GMod reference.

The asset pipeline needs the per-definition asset fields (`model`, `sound`, `pitch`)
that the experimental `<AceEngineData/AceGearboxData/AceFuelTankData>.csx`
generators did not emit. This module reads the source definitions directly:

  lua/acf/shared/engines/*.lua       ACE.DefineEngine( id, { ... } )
  lua/acf/shared/gearboxes/*.lua     ACE.DefineGearbox( id, { ... } )
  lua/acf/shared/fueltanks/basic.lua ACE.DefineFuelTank / ACE.DefineFuelTankSize

The files are never executed here; a small pure-Python Lua table reader handles
the subset used by ACE's definition tables: table constructors (including
`[n] = v` keys), string/number/boolean literals, `--` line and `--[[ ]]` block
comments, and bare identifier/expression values (kept as `("EXPR", text)` so
e.g. `weight = Gear4SW` or `desc = ACE.Translation.FuelTanks[1]` survives
without guessing; string concatenations such as `desc = "..." .. blurb` are
kept as expressions too). This is enough for the asset fields; canonical gameplay
numbers remain the job of `tools/data-gen/` (LuaJIT).

The parser output was checked against the experimental mobility fixtures
(`tests/fixtures/mobility/{engine,gearbox}_defs.json`: 114 engines / 151
gearboxes, all shared numeric fields equal) and against the 50 fuel-tank size
entries in `basic.lua`.
"""
from __future__ import annotations

import re
from pathlib import Path

__all__ = [
    "DEFAULT_ENGINE_PITCH",
    "load_engine_defs",
    "load_fuel_tank_defs",
    "load_gearbox_defs",
    "parse_definitions",
]

# GMod ACE treats a missing engine `pitch` as 100 percent (acf_engine/init.lua:
# `Engine.SoundPitch = Lookup.pitch or 100`). It is a percent multiplier fed
# into the RPM -> pitch formula, not a per-file pitch baked into a `.sound` event.
DEFAULT_ENGINE_PITCH = 100

_ENGINE_SKIP_FILES = {"ace_engine_properties.lua"}
_NUMBER_RE = re.compile(r"-?(?:\d+\.?\d*|\.\d+)(?:[eE][+-]?\d+)?")
_WORD_RE = re.compile(r"true\b|false\b|nil\b")
_KEY_RE = re.compile(r"([A-Za-z_][A-Za-z0-9_]*)\s*=")
_STRING_ESCAPES = {
    "a": "\a",
    "b": "\b",
    "f": "\f",
    "n": "\n",
    "r": "\r",
    "t": "\t",
    "v": "\v",
    "\\": "\\",
    '"': '"',
    "'": "'",
}


class _LuaTableParser:
    """Recursive-descent reader for one Lua value inside a source text."""

    def __init__(self, text: str, pos: int = 0) -> None:
        self.text = text
        self.pos = pos
        self.length = len(text)

    def _error(self, message: str) -> ValueError:
        snippet = self.text[max(0, self.pos - 40):self.pos + 40]
        return ValueError(f"{message} at offset {self.pos}: {snippet!r}")

    def skip_trivia(self) -> None:
        while self.pos < self.length:
            char = self.text[self.pos]
            if char in " \t\r\n":
                self.pos += 1
            elif self.text.startswith("--", self.pos):
                self.pos += 2
                if self.text.startswith("[[", self.pos):
                    end = self.text.find("]]", self.pos + 2)
                    self.pos = self.length if end < 0 else end + 2
                else:
                    end = self.text.find("\n", self.pos)
                    self.pos = self.length if end < 0 else end + 1
            else:
                return

    def parse_string(self) -> str:
        quote = self.text[self.pos]
        self.pos += 1
        out: list[str] = []
        while self.pos < self.length:
            char = self.text[self.pos]
            if char == "\\":
                self.pos += 1
                if self.pos >= self.length:
                    break
                escape = self.text[self.pos]
                self.pos += 1
                if escape in _STRING_ESCAPES:
                    out.append(_STRING_ESCAPES[escape])
                elif escape == "x":
                    out.append(chr(int(self.text[self.pos:self.pos + 2], 16)))
                    self.pos += 2
                elif escape.isdigit():
                    digits = escape
                    while self.pos < self.length and len(digits) < 3 and self.text[self.pos].isdigit():
                        digits += self.text[self.pos]
                        self.pos += 1
                    out.append(chr(int(digits)))
                elif escape == "\n":
                    out.append("\n")
                else:
                    out.append(escape)
            elif char == quote:
                self.pos += 1
                return "".join(out)
            else:
                out.append(char)
                self.pos += 1
        raise self._error("unterminated string")

    def parse_value(self) -> object:
        self.skip_trivia()
        if self.pos >= self.length:
            raise self._error("unexpected end of input")
        char = self.text[self.pos]
        if char in "\"'":
            start = self.pos
            value = self.parse_string()
            after_string = self.pos
            self.skip_trivia()
            if self.text.startswith("..", self.pos):
                # String concatenation expression (`"desc" .. blurb`): keep raw.
                self.pos = start
                return self._parse_expr()
            self.pos = after_string
            return value
        if char == "{":
            return self.parse_table()
        if self.text.startswith("[[", self.pos):
            end = self.text.find("]]", self.pos + 2)
            if end < 0:
                raise self._error("unterminated long string")
            value = self.text[self.pos + 2:end]
            self.pos = end + 2
            return value
        match = _WORD_RE.match(self.text, self.pos)
        if match:
            self.pos = match.end()
            token = match.group(0)
            if token == "true":
                return True
            if token == "false":
                return False
            return None
        match = _NUMBER_RE.match(self.text, self.pos)
        if match:
            self.pos = match.end()
            raw = match.group(0)
            return float(raw) if any(c in raw for c in ".eE") else int(raw)

        return self._parse_expr()

    def _parse_expr(self) -> tuple[str, str]:
        """Consume a bare identifier/concatenation expression up to `,` / `}`."""
        start = self.pos
        depth = 0
        while self.pos < self.length:
            char = self.text[self.pos]
            if char in "\"'":
                self.parse_string()
                continue
            if char in "({[":
                depth += 1
            elif char in ")}]":
                if depth == 0:
                    break
                depth -= 1
            elif depth == 0 and (char == "," or self.text.startswith("--", self.pos)):
                break
            self.pos += 1
        return ("EXPR", self.text[start:self.pos].strip())

    def parse_table(self) -> object:
        self.skip_trivia()
        if self.pos >= self.length or self.text[self.pos] != "{":
            raise self._error("expected '{'")
        self.pos += 1
        mapping: dict[object, object] = {}
        array: list[object] = []
        while True:
            self.skip_trivia()
            if self.pos >= self.length:
                raise self._error("unterminated table")
            if self.text[self.pos] == "}":
                self.pos += 1
                break
            if self.text[self.pos] == "[":
                self.pos += 1
                self.skip_trivia()
                if self.pos < self.length and self.text[self.pos] in "\"'":
                    key: object = self.parse_string()
                else:
                    match = _NUMBER_RE.match(self.text, self.pos)
                    if not match:
                        raise self._error("unsupported table key")
                    key = int(match.group(0))
                    self.pos = match.end()
                self.skip_trivia()
                if self.pos >= self.length or self.text[self.pos] != "]":
                    raise self._error("expected ']'")
                self.pos += 1
                self.skip_trivia()
                if self.pos >= self.length or self.text[self.pos] != "=":
                    raise self._error("expected '='")
                self.pos += 1
                mapping[key] = self.parse_value()
            else:
                match = _KEY_RE.match(self.text, self.pos)
                if match:
                    self.pos = match.end()
                    mapping[match.group(1)] = self.parse_value()
                else:
                    array.append(self.parse_value())
            self.skip_trivia()
            if self.pos < self.length and self.text[self.pos] == ",":
                self.pos += 1
        if mapping and array:
            return {"__array": array, **mapping}
        return mapping if mapping else array


def parse_definitions(text: str, function_name: str) -> list[tuple[str | None, object]]:
    """Return `(id, table)` for every `ACE.<function_name>( id, { ... } )` call."""
    pattern = re.compile(r"ACE\." + re.escape(function_name) + r"\s*\(")
    results: list[tuple[str | None, object]] = []
    for match in pattern.finditer(text):
        parser = _LuaTableParser(text, match.end())
        parser.skip_trivia()
        ident: str | None = None
        if parser.pos < parser.length and parser.text[parser.pos] in "\"'":
            ident = parser.parse_string()
        parser.skip_trivia()
        if parser.pos < parser.length and parser.text[parser.pos] == ",":
            parser.pos += 1
        results.append((ident, parser.parse_value()))
    return results


def _read(path: Path) -> str:
    return path.read_text(encoding="utf-8", errors="replace")


def load_engine_defs(engines_dir: Path) -> list[dict]:
    """Parse every `ACE.DefineEngine` in `lua/acf/shared/engines/*.lua` (file order)."""
    engines: list[dict] = []
    for path in sorted(Path(engines_dir).glob("*.lua")):
        if path.name in _ENGINE_SKIP_FILES:
            continue
        for ident, data in parse_definitions(_read(path), "DefineEngine"):
            if ident is None or not isinstance(data, dict):
                continue
            engines.append({"file": path.name, "id": ident, **data})
    return engines


def load_gearbox_defs(gearbox_dir: Path) -> list[dict]:
    """Parse every `ACE.DefineGearbox` in `lua/acf/shared/gearboxes/*.lua` (file order)."""
    gearboxes: list[dict] = []
    for path in sorted(Path(gearbox_dir).glob("*.lua")):
        for ident, data in parse_definitions(_read(path), "DefineGearbox"):
            if ident is None or not isinstance(data, dict):
                continue
            gearboxes.append({"file": path.name, "id": ident, **data})
    return gearboxes


def load_fuel_tank_defs(fueltank_file: Path) -> tuple[list[dict], list[dict]]:
    """Parse `basic.lua` into `(tank_kinds, tank_sizes)`.

    `tank_kinds` are the `ACE.DefineFuelTank` menu entries (`Basic_FuelTank`);
    `tank_sizes` are the `ACE.DefineFuelTankSize` prop entries (`Tank_1x1x1`,
    `Fuel_Drum`, ...).
    """
    text = _read(Path(fueltank_file))
    kinds: list[dict] = []
    for ident, data in parse_definitions(text, "DefineFuelTank"):
        if ident is not None and isinstance(data, dict):
            kinds.append({"id": ident, **data})
    sizes: list[dict] = []
    for ident, data in parse_definitions(text, "DefineFuelTankSize"):
        if ident is not None and isinstance(data, dict):
            sizes.append({"id": ident, **data})
    return kinds, sizes
