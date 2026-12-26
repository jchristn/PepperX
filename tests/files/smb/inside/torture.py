#!/usr/bin/env python3
"""
torture.py OUT_DIR SUITE [SUITE ...] - runs Samba smbtorture suites against the PepperX share and records one row per
subtest in OUT_DIR/torture-results.tsv (test, outcome, first line of the reason). Logs go to OUT_DIR/torture/.

Environment: SMB_HOST, SMB_PORT, SMB_SHARE, SMB_AUTHFILE (smbtorture -A file, so no password is on a command line),
TORTURE_TIMEOUT (seconds per suite run, default 600), TORTURE_SUBTEST_TIMEOUT (seconds per subtest when a suite is
resumed after a hang, default 180), TORTURE_DIALECT (pins smbtorture to one dialect: SMB2_02, SMB2_10, SMB3_00,
SMB3_02, or SMB3_11), TORTURE_OPTIONS (extra smbtorture arguments, split as a shell would, so quote an option that
holds spaces: "'--option=client smb encrypt=required'").

Each suite runs under coreutils timeout. When a suite is killed, or smbtorture exits while a subtest is running, that
subtest is recorded with outcome "timeout" or "crash" and the rest of the suite runs one subtest at a time.
Outcomes: success, failure, error, skip, xfail, timeout, crash. Python 3 standard library only.
"""

import os
import re
import shlex
import subprocess
import sys


def env(name, default):
    v = os.environ.get(name, "")
    return v if v else default


HOST = env("SMB_HOST", "host.docker.internal")
PORT = env("SMB_PORT", "445")
SHARE = env("SMB_SHARE", "share")
AUTH = env("SMB_AUTHFILE", "/tmp/px-smb.auth")
SUITE_TIMEOUT = int(env("TORTURE_TIMEOUT", "600"))
# maxfid holds 16384 files open at once, which takes a Durable node 5 to 25 minutes.
LONG_SUITES = {"smb2.maxfid": 3600}
SUB_TIMEOUT = int(env("TORTURE_SUBTEST_TIMEOUT", "180"))
EXTRA = shlex.split(os.environ.get("TORTURE_OPTIONS", ""))
if os.environ.get("TORTURE_DIALECT", ""):
    EXTRA = ["--option=client min protocol=" + os.environ["TORTURE_DIALECT"],
             "--option=client max protocol=" + os.environ["TORTURE_DIALECT"]] + EXTRA


def run(test, timeout):
    args = ["timeout", "-s", "KILL", str(timeout), "smbtorture", "//%s/%s" % (HOST, SHARE), "-p", PORT,
            "-A", AUTH, "--option=torture:sharedelay=0"] + EXTRA + [test]
    p = subprocess.run(args, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
    out = p.stdout.decode("utf-8", "replace").splitlines()
    return out, p.returncode


def result_name(suite, name):
    name = name.strip()
    if name == suite or name.startswith(suite + "."):
        return name
    if suite.endswith("." + name):
        return suite
    return suite + "." + name


def parse(suite, lines, results):
    """Adds (test, outcome, reason) rows; returns the subtest that started and never reported, or None."""
    started = None
    i = 0
    while i < len(lines):
        line = lines[i]
        m = re.match(r"^test: (.+?)\s*$", line)
        if m:
            started = result_name(suite, m.group(1))
            i += 1
            continue
        m = re.match(r"^(success|failure|error|skip|xfail): (.+?)( \[.*)?$", line)
        if m:
            name = result_name(suite, m.group(2))
            reason = ""
            if m.group(3) is not None:
                # The reason follows on the next lines up to a line holding only "]".
                j = i + 1
                body = []
                while j < len(lines) and lines[j].strip() != "]":
                    body.append(lines[j].strip())
                    j += 1
                reason = " ".join(b for b in body if b)[:300]
                i = j
            results.append((name, m.group(1), reason))
            if name == started:
                started = None
        i += 1
    return started


def list_subtests(suite):
    p = subprocess.run(["smbtorture", "--list", suite], stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
    names = []
    for line in p.stdout.decode("utf-8", "replace").splitlines():
        line = line.strip()
        if not line.startswith(suite + "."):
            continue
        # smbtorture lists "smb2.lease.request.request"; the runnable name is the first part past the suite.
        parts = line[len(suite) + 1:].split(".")
        name = suite + "." + parts[0]
        if name not in names:
            names.append(name)
    return names


def main():
    out_dir = sys.argv[1]
    suites = sys.argv[2:]
    logs = os.path.join(out_dir, "torture")
    os.makedirs(logs, exist_ok=True)
    results = []
    for suite in suites:
        lines, rc = run(suite, max(SUITE_TIMEOUT, LONG_SUITES.get(suite, 0)))
        open(os.path.join(logs, suite + ".log"), "w").write("\n".join(lines) + "\n# exit %d\n" % rc)
        before = len(results)
        hung = parse(suite, lines, results)
        # coreutils timeout exits 124 or 137; -9 is the timeout process itself killed by SIGKILL.
        timed_out = rc in (124, 137, -9)
        if hung is None and not timed_out and rc != 0 and len(results) == before:
            # smbtorture could not run the suite at all (connection refused, unknown test name).
            results.append((suite, "error", " ".join(lines[-3:])[:300]))
        if hung is None and not timed_out:
            print("torture %s: %d subtests (exit %d)" % (suite, len(results) - before, rc), flush=True)
            continue
        outcome = "timeout" if timed_out else "crash"
        if hung is None:
            hung = suite + ".(suite)"
        results.append((hung, outcome, "smbtorture exit %d" % rc))
        print("torture %s: %s ended with %s; running the rest one at a time" % (suite, hung, outcome), flush=True)
        done = set(r[0] for r in results)
        for sub in list_subtests(suite):
            if sub in done:
                continue
            sl, src = run(sub, SUB_TIMEOUT)
            open(os.path.join(logs, sub + ".log"), "w").write("\n".join(sl) + "\n# exit %d\n" % src)
            got = len(results)
            h = parse(sub, sl, results)
            if h is not None or src in (124, 137, -9):
                results.append((h or sub, "timeout" if src in (124, 137, -9) else "crash", "smbtorture exit %d" % src))
            elif len(results) == got:
                results.append((sub, "error", " ".join(sl[-3:])[:300]))
        print("torture %s: %d subtests after resuming" % (suite, len(results) - before), flush=True)
    with open(os.path.join(out_dir, "torture-results.tsv"), "w") as f:
        for name, outcome, reason in results:
            f.write("%s\t%s\t%s\n" % (name, outcome, reason.replace("\t", " ")))


if __name__ == "__main__":
    main()
