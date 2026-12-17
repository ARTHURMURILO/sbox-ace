#!/usr/bin/env python3
"""Compare an expected golden JSON document with an actual JSON document.

Numbers match within an absolute/relative tolerance (Lua -> JSON round-trips are exact
doubles; tolerance is for C# math). Objects compare by key set, arrays by length/order,
booleans/null/strings exactly. Exit code: 0 match, 1 mismatch, 2 usage/load error.

Usage:
  python3 tools/golden-compare/compare.py expected.json actual.json [--rtol 1e-9] [--atol 1e-9]
                                                   [--max-diffs 25]
"""
from __future__ import annotations

import argparse
import json
import math
import sys
from typing import Any


def _num(x: Any) -> bool:
    return isinstance(x, (int, float)) and not isinstance(x, bool)


def compare(expected: Any, actual: Any, path: str, diffs: list[str],
            rtol: float, atol: float, max_diffs: int) -> None:
    if len(diffs) >= max_diffs:
        return
    if isinstance(expected, dict):
        if not isinstance(actual, dict):
            diffs.append(f"{path}: expected object, got {type(actual).__name__}")
            return
        for key in sorted(set(expected) | set(actual)):
            child = f"{path}.{key}" if path else key
            if key not in expected:
                diffs.append(f"{child}: unexpected key in actual")
            elif key not in actual:
                diffs.append(f"{child}: missing key in actual")
            else:
                compare(expected[key], actual[key], child, diffs, rtol, atol, max_diffs)
            if len(diffs) >= max_diffs:
                return
    elif isinstance(expected, list):
        if not isinstance(actual, list):
            diffs.append(f"{path}: expected array, got {type(actual).__name__}")
            return
        if len(expected) != len(actual):
            diffs.append(f"{path}: array length {len(expected)} != {len(actual)}")
            return
        for i, (e, a) in enumerate(zip(expected, actual)):
            compare(e, a, f"{path}[{i}]", diffs, rtol, atol, max_diffs)
            if len(diffs) >= max_diffs:
                return
    elif _num(expected) and _num(actual):
        e, a = float(expected), float(actual)
        if math.isnan(e) and math.isnan(a):
            return
        if math.isinf(e) or math.isinf(a):
            if e == a:
                return
        elif abs(e - a) <= atol + rtol * abs(e):
            return
        diffs.append(f"{path}: expected {expected!r}, got {actual!r} (delta {a - e:.6g})")
    elif type(expected) is not type(actual):
        diffs.append(f"{path}: expected {type(expected).__name__} {expected!r}, got {type(actual).__name__} {actual!r}")
    elif expected != actual:
        diffs.append(f"{path}: expected {expected!r}, got {actual!r}")


def compare_documents(expected: Any, actual: Any, rtol: float = 1e-9,
                      atol: float = 1e-9, max_diffs: int = 25) -> list[str]:
    diffs: list[str] = []
    compare(expected, actual, "$", diffs, rtol, atol, max_diffs)
    return diffs


def load(path: str) -> Any:
    with open(path, "r", encoding="utf-8") as f:
        return json.load(f)


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("expected")
    parser.add_argument("actual")
    parser.add_argument("--rtol", type=float, default=1e-9)
    parser.add_argument("--atol", type=float, default=1e-9)
    parser.add_argument("--max-diffs", type=int, default=25)
    args = parser.parse_args(argv)

    try:
        expected = load(args.expected)
        actual = load(args.actual)
    except (OSError, ValueError) as exc:
        print(f"compare error: {exc}", file=sys.stderr)
        return 2

    diffs = compare_documents(expected, actual, args.rtol, args.atol, args.max_diffs)
    if diffs:
        print(f"MISMATCH: {len(diffs)} difference(s) (showing at most {args.max_diffs})")
        for d in diffs:
            print("  " + d)
        return 1
    print(f"MATCH: {args.expected} ~= {args.actual} (rtol={args.rtol}, atol={args.atol})")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
