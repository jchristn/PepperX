#!/usr/bin/env python3
"""
summarize.py RESULTS_DIR [LABEL] [CONTAINER] - read the TAP logs run-inside.sh wrote and write:

  RESULTS_DIR/results.tsv    one row per test file: dir, file, status, planned, run, passed, failed, todo, missing
  RESULTS_DIR/failures.tsv   one row per failed test point: dir, file, point, what the test tried and got
  RESULTS_DIR/summary.txt    totals per directory and overall

A file is "skipped" when pjdfstest's quick_exit ran (it prints "1..1" and "ok 1" for a test that does not apply to
this operating system or filesystem, for example the FreeBSD-only md(4) and chflags cases). "missing" counts planned
points that never printed (the script stopped early or timed out). Python 3 standard library only.
"""

import os
import re
import sys


def main():
    results = sys.argv[1]
    label = sys.argv[2] if len(sys.argv) > 2 else "run"
    container = sys.argv[3] if len(sys.argv) > 3 else ""
    files = [l.strip() for l in open(os.path.join(results, "files.txt")) if l.strip()]
    rows = []
    fails = []
    for t in files:
        d = os.path.basename(os.path.dirname(t))
        f = os.path.basename(t)
        tap = os.path.join(results, "tap", "%s_%s.tap" % (d, f[:-2]))
        lines = open(tap, errors="replace").read().splitlines() if os.path.exists(tap) else []
        planned = 0
        passed = failed = todo = 0
        exitinfo = ""
        for line in lines:
            m = re.match(r"^1\.\.(\d+)", line)
            if m:
                planned = int(m.group(1))
                continue
            if line.startswith("# exit"):
                exitinfo = line[2:]
                continue
            m = re.match(r"^(not ok|ok)\s+(\d+)(.*)$", line)
            if not m:
                continue
            ok = m.group(1) == "ok"
            rest = m.group(3)
            if "# TODO" in rest:
                todo += 1
                continue
            if ok:
                passed += 1
            else:
                failed += 1
                msg = re.sub(r"pjdfstest_[0-9a-f]{32}", "N", rest.lstrip(" -").strip())
                if len(msg) > 300:
                    msg = msg[:150] + " ... " + msg[-120:]
                fails.append((d, f, m.group(2), msg))
        run = passed + failed + todo
        src = open(t, errors="replace").read()
        skipped = planned == 1 and run == 1 and passed == 1 and "quick_exit" in src
        missing = max(planned - run, 0)
        if skipped:
            status = "skipped"
        elif failed or missing:
            status = "fail"
        else:
            status = "pass"
        rows.append((d, f, status, planned, run, passed, failed, todo, missing, exitinfo))

    with open(os.path.join(results, "results.tsv"), "w") as out:
        out.write("dir\tfile\tstatus\tplanned\trun\tpassed\tfailed\ttodo\tmissing\texit\n")
        for r in rows:
            out.write("\t".join(str(x) for x in r) + "\n")
    with open(os.path.join(results, "failures.tsv"), "w") as out:
        out.write("dir\tfile\tpoint\tdetail\n")
        for r in fails:
            out.write("\t".join(r) + "\n")

    dirs = []
    for r in rows:
        if r[0] not in dirs:
            dirs.append(r[0])
    lines = []
    lines.append("pjdfstest against PepperX (%s)%s" % (label, ", container " + container if container else ""))
    lines.append("")
    hdr = "%-10s %6s %6s %8s %7s %7s %7s %6s %8s" % ("dir", "files", "skip", "points", "passed", "failed", "missing", "todo", "pass%")
    lines.append(hdr)
    lines.append("-" * len(hdr))
    tot = [0] * 7
    for d in dirs:
        rs = [r for r in rows if r[0] == d]
        live = [r for r in rs if r[2] != "skipped"]
        files = len(rs)
        skip = len(rs) - len(live)
        points = sum(r[3] for r in live)
        passed = sum(r[5] for r in live)
        failed = sum(r[6] for r in live)
        missing = sum(r[8] for r in live)
        todo = sum(r[7] for r in live)
        pct = (100.0 * passed / points) if points else 0.0
        lines.append("%-10s %6d %6d %8d %7d %7d %7d %6d %7.1f%%" % (d, files, skip, points, passed, failed, missing, todo, pct))
        for i, v in enumerate((files, skip, points, passed, failed, missing, todo)):
            tot[i] += v
    lines.append("-" * len(hdr))
    pct = (100.0 * tot[3] / tot[2]) if tot[2] else 0.0
    lines.append("%-10s %6d %6d %8d %7d %7d %7d %6d %7.1f%%" % ("total", tot[0], tot[1], tot[2], tot[3], tot[4], tot[5], tot[6], pct))
    lines.append("")
    lines.append("points: planned test points in files that ran (skipped files excluded); missing: planned but never printed")
    text = "\n".join(lines) + "\n"
    with open(os.path.join(results, "summary.txt"), "w") as out:
        out.write(text)
    sys.stdout.write(text)


if __name__ == "__main__":
    main()
