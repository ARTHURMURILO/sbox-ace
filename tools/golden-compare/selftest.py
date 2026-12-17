#!/usr/bin/env python3
"""Self-test for the golden comparator (no ACE/C# required)."""
from __future__ import annotations

import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from compare import compare_documents  # noqa: E402


def main() -> int:
    failures = []

    def check(name: str, cond: bool) -> None:
        if not cond:
            failures.append(name)
        print(("ok   " if cond else "FAIL ") + name)

    check("identical objects", compare_documents({"a": [1, 2, {"b": True}]}, {"a": [1, 2, {"b": True}]}) == [])
    check("float within tolerance", compare_documents({"x": 0.30000000000000004}, {"x": 0.3}) == [])
    check("float outside tolerance", bool(compare_documents({"x": 0.3}, {"x": 0.30001})))
    check("missing key", bool(compare_documents({"a": 1, "b": 2}, {"a": 1})))
    check("extra key", bool(compare_documents({"a": 1}, {"a": 1, "b": 2})))
    check("array length", bool(compare_documents({"a": [1, 2]}, {"a": [1]})))
    check("array order", bool(compare_documents({"a": [1, 2]}, {"a": [2, 1]})))
    check("bool is not int", bool(compare_documents({"a": True}, {"a": 1})))
    check("null matches null", compare_documents({"a": None}, {"a": None}) == [])
    check("string vs number", bool(compare_documents({"a": "1"}, {"a": 1})))
    check("nested path in message", any("$.a[1]" in d for d in compare_documents({"a": [1, 2]}, {"a": [1, 3]})))

    if failures:
        print(f"FAILED: {len(failures)} check(s): {', '.join(failures)}")
        return 1
    print("golden-compare selftest: PASS")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
