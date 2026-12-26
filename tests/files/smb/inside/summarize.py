#!/usr/bin/env python3
"""
summarize.py RESULTS_DIR EXPECTED_FILE LABEL - read what the parts wrote to RESULTS_DIR and compare with the expected
failures. Writes:

  RESULTS_DIR/results.tsv     every result: part, group, test, outcome, expected (yes/no), detail
  RESULTS_DIR/unexpected.tsv  failures not in the expected list
  RESULTS_DIR/summary.txt     pass, fail (expected and not), and skip counts per part and per group

Inputs: <part>-results.tsv (test, outcome, detail) from the torture, mount, smbclient, and cross parts, and the
pjdfstest TAP logs in pjdfstest/tap. Each failed pjdfstest point is one result named pjdfstest:<dir>/<file>:<point>.

Expected-failures format, one entry per line:  <pattern>  <mode>  <reason>
  pattern  a result name; * and ? match as in shell globs (smb2.create.aclfile, mount.*.rename-case-only).
           For pjdfstest: pjdfstest:<dir>/<file>.t:<points>, points as 1,4-9.
  mode     both, or the LABELs of the runs it applies to, separated by commas (Memory, Durable, Encrypted).
Exit status: 0 when every failure is expected and every listed test that ran still fails, 1 otherwise. A pattern with * or
?, and an entry whose reason says "intermittent", may pass. Python 3 standard library only.
"""

import fnmatch
import glob
import os
import re
import sys

FAIL = ("failure", "error", "timeout", "crash")


def parse_points(text):
    points = set()
    for part in text.split(","):
        part = part.strip()
        if not part:
            continue
        if "-" in part:
            a, b = part.split("-", 1)
            points.update(range(int(a), int(b) + 1))
        else:
            points.add(int(part))
    return points


def load_expected(path, label):
    plain = []
    pjd = {}
    if not os.path.exists(path):
        return plain, pjd
    for raw in open(path, encoding="utf-8"):
        line = raw.strip()
        if not line or line.startswith("#"):
            continue
        fields = line.split(None, 2)
        if len(fields) < 3:
            continue
        pattern, mode, reason = fields
        if mode != "both" and label.lower() not in [m.strip().lower() for m in mode.split(",")]:
            continue
        if pattern.startswith("pjdfstest:"):
            _, test, points = pattern.split(":", 2)
            pjd.setdefault(test, set()).update(parse_points(points))
        else:
            plain.append((pattern, reason))
    return plain, pjd


def group_of(part, test):
    if part == "torture":
        bits = test.split(".")
        return ".".join(bits[:2]) if len(bits) >= 2 else test
    if part == "pjdfstest":
        return test.split(":")[1].split("/")[0]
    bits = test.split(".")
    # mount.3.1.1.copy -> mount.3.1.1 ; smbclient.SMB3.put -> smbclient.SMB3 ; cross.x -> cross
    if part in ("mount", "python") and len(bits) > 2 and bits[1][:1].isdigit():
        return ".".join(b for b in bits[:-1])
    return ".".join(bits[:2]) if len(bits) > 2 else bits[0]


def main():
    results_dir, expected_path, label = sys.argv[1], sys.argv[2], sys.argv[3]
    plain, pjd = load_expected(expected_path, label)
    rows = []
    for path in sorted(glob.glob(os.path.join(results_dir, "*-results.tsv"))):
        part = os.path.basename(path)[:-len("-results.tsv")]
        for line in open(path, encoding="utf-8", errors="replace"):
            line = line.rstrip("\n")
            if not line:
                continue
            fields = line.split("\t")
            while len(fields) < 3:
                fields.append("")
            rows.append([part, fields[0], fields[1], fields[2]])

    tap_dir = os.path.join(results_dir, "pjdfstest", "tap")
    pjd_files = []
    for tap in sorted(glob.glob(os.path.join(tap_dir, "*.tap"))):
        base = os.path.basename(tap)[:-4]
        d, f = base.split("_", 1)
        test = "%s/%s.t" % (d, f)
        planned = 0
        seen = set()
        for line in open(tap, encoding="utf-8", errors="replace"):
            m = re.match(r"^1\.\.(\d+)", line)
            if m:
                planned = int(m.group(1))
                continue
            m = re.match(r"^(not ok|ok)\s+(\d+)(.*)$", line)
            if not m:
                continue
            n = int(m.group(2))
            seen.add(n)
            if m.group(1) == "ok" or "# TODO" in m.group(3):
                rows.append(["pjdfstest", "pjdfstest:%s:%d" % (test, n), "success", ""])
            else:
                msg = re.sub(r"pjdfstest_[0-9a-f]{32}", "N", m.group(3).lstrip(" -").strip())
                msg = re.sub(r"[0-9a-f]{40,}", "LONGNAME", msg)
                if len(msg) > 300:
                    msg = msg[:150] + " ... " + msg[-140:]
                rows.append(["pjdfstest", "pjdfstest:%s:%d" % (test, n), "failure", msg])
        for n in range(1, planned + 1):
            if n not in seen:
                rows.append(["pjdfstest", "pjdfstest:%s:%d" % (test, n), "failure", "point never ran (the file stopped or timed out)"])
        pjd_files.append(test)

    unexpected = []
    stale = []
    used = set()
    for row in rows:
        part, test, outcome, detail = row
        expected = False
        if part == "pjdfstest":
            _, t, n = test.split(":")
            expected = int(n) in pjd.get(t, set())
        else:
            for pattern, reason in plain:
                if fnmatch.fnmatchcase(test, pattern):
                    expected = True
                    # A glob or an intermittent failure may pass; only an exact, steady entry is reported as stale.
                    if not any(ch in pattern for ch in "*?") and "intermittent" not in reason:
                        used.add(test)
                    break
        row.append("yes" if expected else "no")
        if outcome in FAIL and not expected:
            unexpected.append(row)
        if expected and outcome not in FAIL and outcome != "skip" and (part == "pjdfstest" or test in used):
            stale.append(row)

    with open(os.path.join(results_dir, "results.tsv"), "w", encoding="utf-8") as f:
        f.write("part\tgroup\ttest\toutcome\texpected\tdetail\n")
        for part, test, outcome, detail, exp in rows:
            f.write("\t".join([part, group_of(part, test), test, outcome, exp, detail]) + "\n")
    with open(os.path.join(results_dir, "unexpected.tsv"), "w", encoding="utf-8") as f:
        for part, test, outcome, detail, exp in unexpected:
            f.write("\t".join([part, test, outcome, detail]) + "\n")

    def tally(keyf):
        t = {}
        for part, test, outcome, detail, exp in rows:
            k = keyf(part, test)
            c = t.setdefault(k, [0, 0, 0, 0])
            if outcome in FAIL:
                c[2 if exp == "yes" else 3] += 1
            elif outcome == "skip":
                c[1] += 1
            else:
                c[0] += 1
        return t

    out = []
    out.append("SMB interop results (%s)" % label)
    out.append("%-36s %7s %7s %9s %11s" % ("part / group", "pass", "skip", "expected", "UNEXPECTED"))
    by_part = tally(lambda p, t: p)
    by_group = tally(group_of)
    for part in sorted(by_part):
        c = by_part[part]
        out.append("%-36s %7d %7d %9d %11d" % (part, c[0], c[1], c[2], c[3]))
    out.append("")
    for (part, test) in sorted(set((r[0], group_of(r[0], r[1])) for r in rows)):
        c = by_group[test]
        out.append("  %-34s %7d %7d %9d %11d" % (test, c[0], c[1], c[2], c[3]))
    tot = [sum(c[i] for c in by_part.values()) for i in range(4)]
    out.append("")
    out.append("%-36s %7d %7d %9d %11d" % ("total", tot[0], tot[1], tot[2], tot[3]))
    if unexpected:
        out.append("")
        out.append("Unexpected failures:")
        for part, test, outcome, detail, exp in unexpected:
            out.append("  %s [%s] %s" % (test, outcome, detail[:200]))
    if stale:
        out.append("")
        out.append("PASSED but listed as an expected failure (remove the line):")
        for part, test, outcome, detail, exp in stale:
            out.append("  %s" % test)
    text = "\n".join(out) + "\n"
    open(os.path.join(results_dir, "summary.txt"), "w", encoding="utf-8").write(text)
    sys.stdout.write(text)
    return 1 if unexpected or stale else 0


if __name__ == "__main__":
    sys.exit(main())
