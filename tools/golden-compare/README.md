# golden-compare

JSON comparator for ACE reference goldens. Expected files are produced by
`tools/lua-extract` (raw data/points) or by Damage's LuaJIT generation (computed goldens);
C# test runners write an `actual` JSON document with the same shape.

## Usage

```sh
python3 tools/golden-compare/compare.py EXPECTED.json ACTUAL.json
# tune tolerances / diff count
python3 tools/golden-compare/compare.py EXPECTED.json ACTUAL.json --rtol 1e-9 --atol 1e-9 --max-diffs 25
# comparator self-test (no fixtures required)
python3 tools/golden-compare/selftest.py
# smoke example: any fixture compares equal to itself
python3 tools/golden-compare/compare.py tests/fixtures/ace-data/points_model.json tests/fixtures/ace-data/points_model.json
```

Rules:

* Objects compare by key set and recursively (missing/unexpected keys are reported).
* Arrays compare by length and order.
* Numbers compare within `atol + rtol * |expected|` (defaults 1e-9 / 1e-9). Booleans are not
  treated as numbers.
* Strings, booleans and null compare exactly.
* Exit codes: `0` match, `1` mismatch, `2` usage or invalid JSON. Diffs are printed with a
  JSON-path such as `$.cases[12].expected[0]`.

## Consumer convention for `points_model.json`

Each entry of `cases` has `id`, `function_name`, `inputs` and `expected` (array of Lua return
values, with `null` for nil). A C# runner should write
`{"cases":[{"id":"...", "expected":[...]}, ...]}` (extra metadata is ignored) and compare it
against the fixture; the comparator will align arrays positionally. If the runner emits only
a subset, either emit all cases in fixture order or compare a filtered expected file.

The first real end-to-end consumer will be Damage's standalone .NET runner once the C# port
lands; this tool is format-agnostic beyond the rules above.
