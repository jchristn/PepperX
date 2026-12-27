#!/usr/bin/env python3
"""Merges the rounds of one pass of bench/files.sh into one results file: report.py ROUNDS_DIRECTORY OUTPUT

Every comparison is a ratio (or a plain figure) taken within each round, given as the geometric mean over the rounds with
its 95% interval (Student's t on the logarithms), as bench/scripts.sh does. A hypothesis is met or missed only when the whole
interval is on one side of its limit and there are at least three rounds; otherwise it is not decided.
"""

import datetime
import glob
import json
import math
import statistics
import sys

T95 = [12.706, 4.303, 3.182, 2.776, 2.571, 2.447, 2.365, 2.306, 2.262, 2.228, 2.201, 2.179, 2.160, 2.145, 2.131, 2.120, 2.110, 2.101, 2.093, 2.086]
METADATA = ["getattr", "open", "create", "setattr", "lock", "readdir", "rename", "unlink"]


def interval(values):
    logs = [math.log(v) for v in values]
    mean = statistics.fmean(logs)
    if len(logs) < 2:
        return math.exp(mean), None, None
    half = T95[min(len(logs) - 2, len(T95) - 1)] * statistics.stdev(logs) / math.sqrt(len(logs))
    return math.exp(mean), math.exp(mean - half), math.exp(mean + half)


class Report:
    def __init__(self, directory):
        self.facts = dict(line.rstrip("\n").split("=", 1) for line in open(directory + "/facts.txt") if "=" in line)
        self.rows, self.problems, self.notes, self.comparisons = [], [], [], []
        self.arm, self.smoke = self.facts["arm"], self.facts["smoke"] == "1"
        for name in sorted(glob.glob(directory + "/round-*.json")):
            data = json.load(open(name))
            if "Runs" in data:
                self.harness(data)
            else:
                self.rows += data["Rows"]
                self.problems += data["Problems"]
                self.notes += data.get("Notes", [])
        for line in open(directory + "/problems.txt"):
            self.problems.append(line.strip())
        self.load = [json.loads(line) for line in open(directory + "/load.jsonl")]

    def harness(self, data):
        """A round of Test.Performance --mode scripts."""
        for run in data["Runs"]:
            if run["Errors"] or run.get("VerifyFailure") or not run["Operations"]:
                self.problems.append("round %d, %s on %s: %s errors, %s" % (data["Round"], run["Workload"], run["Target"], run["Errors"], run.get("VerifyFailure") or run.get("LastError")))
                continue
            self.rows.append({"Arm": run["Target"], "Workload": data["Group"] + ":" + run["Workload"], "Round": data["Round"], "Operations": run["Operations"],
                              "OpsPerSecond": run["Operations"] / run["DurationSeconds"], "P50Ms": run["P50Ms"], "P99Ms": run["P99Ms"], "ServerCpuSeconds": run.get("ServerCpuSeconds")})

    def by_round(self, arm, workload, figure):
        found = {}
        for row in self.rows:
            if row["Arm"] == arm and row["Workload"] == workload and row.get(figure):
                found.setdefault(row["Round"], []).append(row[figure])
        return {number: statistics.fmean(values) for number, values in found.items()}

    def compare(self, hypothesis, workload, figure, arm, references=(), at_least=None, below=None):
        """arm over the mean of the references, round by round; without references the figure itself."""
        mine = self.by_round(arm, workload, figure)
        others = [self.by_round(r, workload, figure) for r in references]
        rounds = [n for n in mine if all(n in o for o in others)]
        values = [mine[n] / statistics.fmean(o[n] for o in others) if others else mine[n] for n in rounds]
        result = {"Hypothesis": hypothesis, "Workload": workload, "Figure": figure, "Subject": arm, "Reference": " and ".join(references) or None, "Rounds": len(values),
                  "Limit": None if at_least is None and below is None else (">= %g" % at_least if at_least is not None else "< %g" % below)}
        if values:
            result["Value"], result["Low"], result["High"] = interval(values)
        result["Verdict"] = self.verdict(result, at_least, below)
        self.comparisons.append(result)

    def verdict(self, result, at_least, below):
        if not result["Rounds"]:
            return "not measured"
        if result["Limit"] is None:
            return "no limit"
        if self.smoke or self.facts.get("busy") or any("busy machine" in p for p in self.problems):
            return "void"
        if result["Rounds"] < 3:
            return "not decided"
        if at_least is not None:
            return "met" if result["Low"] >= at_least else "missed" if result["High"] < at_least else "not decided"
        return "met" if result["High"] < below else "missed" if result["Low"] >= below else "not decided"

    def judge(self):
        workloads = sorted({row["Workload"] for row in self.rows})
        if self.arm == "sequential":
            self.compare("H-F1", "write", "MiBPerSecond", "nfs-node", ["s3-node"], at_least=0.70)
            self.compare("H-F2", "read", "MiBPerSecond", "nfs-node", ["s3-node"], at_least=0.80)
            self.compare("H-F6", "read", "MiBPerSecond", "smb-node", ["nfs-node"], at_least=0.60)
        elif self.arm == "random":
            self.compare("H-F3", "randwrite-commit-1m", "Iops", "nfs-node", at_least=2000)
        elif self.arm == "git":
            self.compare("H-F4", "git-clone", "Seconds", "nfs-node", ["knfsd"], below=3)
        elif self.arm == "rename":
            for path in sorted({row["Arm"] for row in self.rows}):
                self.compare("H-F5" if path.endswith("-node") else "H-F5 through Warden", "rename", "P50Ms", path, below=50)
        elif self.arm == "metadata":
            for workload in METADATA:
                self.compare("H-F7", workload, "P50Ms", "nfs-warden", ["nfs-node-tls"], below=2)
        elif self.arm == "telemetry":
            for workload in workloads:
                self.compare("FP14.4 noise: old build against itself", workload, "P50Ms", "before-again", ["before"])
                self.compare("FP14.4", workload, "P50Ms", "after", ["before", "before-again"])
                self.compare("FP14.4 telemetry on against off", workload, "P50Ms", "after", ["after-off"])
        elif self.arm == "regression":
            for workload in workloads:
                name = "FP1.9 search" if "search" in workload or "aggregate" in workload else "H-F0"
                self.compare(name + " noise: old build against itself", workload, "P50Ms" if ":mcp-" in workload else "OpsPerSecond", "before-again", ["before"])
                if ":mcp-" not in workload:      # at a fixed rate, below the node's limit of tool calls
                    self.compare(name, workload, "OpsPerSecond", "after", ["before", "before-again"], at_least=0.95)
                for figure in ("P50Ms", "P99Ms"):
                    self.compare(name, workload, figure, "after", ["before", "before-again"], below=1.05)

    def medians(self):
        groups = {}
        for row in self.rows:
            groups.setdefault((row["Workload"], row["Arm"]), []).append(row)
        result = []
        for (workload, arm), rows in sorted(groups.items()):
            entry = {"Workload": workload, "Arm": arm, "Rounds": len({r["Round"] for r in rows})}
            for figure in ("MiBPerSecond", "Iops", "OpsPerSecond", "Seconds", "P50Ms", "P99Ms"):
                values = [r[figure] for r in rows if r.get(figure) is not None]
                if values:
                    entry[figure] = statistics.median(values)
            result.append(entry)
        return result

    def write(self, path):
        self.judge()
        reasons = []
        if self.smoke:
            reasons.append("this was a smoke run")
        if self.facts.get("busy"):
            reasons.append("the machine was busy: " + self.facts["busy"])
        if self.problems:
            reasons.append("%d problems" % len(self.problems))
        document = {
            "Harness": "bench/files.sh " + self.arm + " (archive/FILE_PROTOCOLS_PLAN.md FP17)",
            "TimestampUtc": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
            "Commit": self.facts["commit"], "Before": self.facts.get("before"), "After": self.facts.get("after"),
            "Host": self.facts["host"], "Docker": self.facts["docker"], "Images": self.facts["images"], "Cpus": self.facts["cpus"],
            "Command": self.facts["command"], "Options": json.loads(self.facts["options"]), "ElapsedSeconds": int(self.facts["elapsed"]),
            "Valid": not reasons, "NotValidBecause": reasons, "Problems": self.problems, "Notes": self.notes, "Load": self.load,
            "Comparisons": self.comparisons, "Medians": self.medians(), "AllRuns": self.rows,
        }
        with open(path, "w") as f:
            json.dump(document, f, indent=1)
            f.write("\n")
        for c in self.comparisons:
            span = "" if c.get("Low") is None else " (%.3g to %.3g)" % (c["Low"], c["High"])
            print("  %-42s %-28s %-13s %-13s %s%s, limit %s: %s" % (c["Hypothesis"], c["Workload"], c["Figure"], c["Subject"], "%.3g" % c["Value"] if "Value" in c else "-", span, c["Limit"] or "none", c["Verdict"]))
        for text in self.notes:
            print("  note: " + text)
        for text in self.problems:
            print("  problem: " + text)
        print("==> %s" % ("valid" if not reasons else "NOT VALID: " + "; ".join(reasons)))
        return 1 if self.problems else 0


if __name__ == "__main__":
    sys.exit(Report(sys.argv[1]).write(sys.argv[2]))
