#!/usr/bin/env python3
"""
compare.py RESULTS_DIR EXPECTED_FILE MODE CODES - compares a pynfs run (RESULTS_DIR/results.json) with the expected
failures and writes RESULTS_DIR/summary.txt.

Expected-failures format, one test per line:  <code>  <mode>  <reason>
  mode  both, Durable, or Memory
Exit status: 1 when an unlisted test fails, or a listed test passes; 0 otherwise. Python 3 standard library only.
"""

import json
import os
import sys


def load_expected(path, mode):
    expected = {}
    for number, raw in enumerate(open(path, encoding="utf-8"), 1):
        line = raw.strip()
        if not line or line.startswith("#"):
            continue
        fields = line.split(None, 2)
        if len(fields) < 3 or fields[1] not in ("both", "Durable", "Memory"):
            sys.exit("%s line %d: expected <code> <both|Durable|Memory> <reason>" % (path, number))
        if fields[1] in ("both", mode):
            expected[fields[0]] = fields[2]
    return expected


def main():
    out_dir, expected_path, mode, codes = sys.argv[1:5]
    expected = load_expected(expected_path, mode)
    cases = json.load(open(os.path.join(out_dir, "results.json"), encoding="utf-8"))["testcase"]
    passed, skipped, listed, unlisted, fixed, absent = [], [], [], [], [], set(expected)
    for case in cases:
        code = case["code"]
        absent.discard(code)
        if "failure" in case:
            (listed if code in expected else unlisted).append((code, case["failure"].get("message", "").replace("\n", " ")[:300]))
        elif "skipped" in case:
            skipped.append(code)
        else:
            passed.append(code)
            if code in expected:
                fixed.append(code)

    lines = ["pynfs %s (%s): %d passed, %d failed as expected, %d failed unexpectedly, %d not run"
             % (os.path.basename(out_dir), mode, len(passed), len(listed), len(unlisted), len(skipped))]
    if skipped and codes.startswith("all"):
        lines.append("Not run (their flags leave them out of \"%s\", or a test they depend on failed; output.log names it):" % codes)
        lines.append("  " + " ".join(sorted(skipped)))
    if unlisted:
        lines.append("FAILED and not listed:")
        lines += ["  %s: %s" % row for row in unlisted]
    if fixed:
        lines.append("PASSED but listed as an expected failure (remove the line):")
        lines += ["  " + code for code in fixed]
    if absent and codes.startswith("all"):
        lines.append("Listed but not in this pynfs revision: " + " ".join(sorted(absent)))
    text = "\n".join(lines) + "\n"
    open(os.path.join(out_dir, "summary.txt"), "w", encoding="utf-8").write(text)
    sys.stdout.write(text)
    return 1 if unlisted or fixed else 0


if __name__ == "__main__":
    sys.exit(main())
