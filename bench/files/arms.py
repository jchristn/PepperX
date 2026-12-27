#!/usr/bin/env python3
"""The arms of bench/files.sh, run in its client container, one round a call:

  arms.py setup                          make containers, exports, shares, and accounts on the cluster
  arms.py setup-build SERVER...          the same on nodes without Warden
  arms.py ARM --round N --options JSON   measure one round; the rows go to /rounds/round-NNN.json

Each path of an arm is connected, measured, and disconnected before the next. The order changes with the round.
"""

import argparse
import fcntl
import json
import mmap
import os
import random
import secrets
import shutil
import statistics
import subprocess
import sys
import time
import urllib.request

import pxbench
from pxbench import MIB, MOUNT, STATE, Invalid, Path, Payload, S3, measured, parallel, rest, run, wait

NODE = "http://node-a:8000"
WARDEN = "http://warden:9000"


# ---- setup -----------------------------------------------------------------------------------------------------------

def offer(server, container):
    """An export and a share of a container on a node, and an account for the share. SMB encrypts only for an account."""
    base = "http://%s:8000" % server
    account = {"access": "bench", "secret": secrets.token_urlsafe(18) + "Aa1!"}
    rest(base, "POST", "/v1.0/admin/nfs/exports", {"Name": container, "ContainerName": container, "ClientNetworks": ["0.0.0.0/0"], "Squash": "None"})
    rest(base, "POST", "/v1.0/admin/smb/accounts", {"Name": account["access"], "Uid": 0, "Gid": 0, "Password": account["secret"]})
    rest(base, "POST", "/v1.0/admin/smb/shares", {"Name": container, "ContainerName": container, "ClientNetworks": ["0.0.0.0/0"], "Accounts": [account["access"]]})
    return {"container": container, "account": account}


def save(state):
    with open(os.open(STATE, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600), "w") as f:
        json.dump(state, f)


def setup():
    admin = {"x-api-key": os.environ["BENCH_ADMIN_KEY"]}

    def warden(method, path, body=None):
        return rest(WARDEN, method, path, body, admin)

    def containers():
        return {c["Name"] for c in rest(NODE, "GET", "/v1.0/containers?maxResults=1000")["Objects"]}

    tenant = "/v1.0/tenants/" + next(t["id"] for t in warden("GET", "/v1.0/tenants")["objects"] if t["name"] == "default")
    user = warden("PUT", tenant + "/users", {"firstName": "Files", "lastName": "Bench", "email": "bench@example.com", "password": secrets.token_urlsafe(18) + "Aa1!"})
    warden("PUT", tenant + "/userroleassignments", {"userId": user["id"], "roleName": "TenantAdmin", "resourceScope": "Tenant"})
    made = warden("PUT", tenant + "/credentials", {"userId": user["id"], "name": "bench", "authMode": "Hybrid"})
    credential = made["credential"]
    warden("PUT", tenant + "/credentialscopeassignments", {"credentialId": credential["id"], "roleName": "TenantAdmin", "resourceScope": "Tenant"})
    run("openssl", "req", "-x509", "-newkey", "rsa:2048", "-sha256", "-nodes", "-days", "30", "-subj", "/CN=files-bench-client",
        "-addext", "extendedKeyUsage=clientAuth", "-keyout", "/run/client.key", "-out", "/run/client.pem")
    warden("PUT", tenant + "/credentials/" + credential["id"] + "/certificates", {"name": "bench", "certificatePem": open("/run/client.pem").read(), "active": True})
    warden("PUT", tenant + "/file-protocols", {"nfs": {"enabled": True, "tls": "allowed"}, "smb": {"enabled": True, "accessKey": True, "encryption": "required"}})

    # One container for every path: the tenant's own name for it at Warden, the name Warden gave it on the node.
    account = {"access": credential["accessKey"], "secret": made["secretKey"]}
    known = containers()
    s3 = S3("warden", account["access"], account["secret"])
    s3.request("PUT", "/bench").read()
    s3.close()
    backend = containers() - known
    if len(backend) != 1:
        raise RuntimeError("cannot tell which container Warden made: %s" % sorted(backend))
    nodes = rest(NODE, "GET", "/v1.0/admin/storage/nodes")["Objects"]
    if len(nodes) != 3:
        raise RuntimeError("%d storage nodes and not 3, so not three copies" % len(nodes))
    save({"warden": {"container": "bench", "account": account}, "node-a": offer("node-a", backend.pop()), "knfsd": {"container": ""}})


def setup_build(servers):
    state = {}
    for server in servers:
        rest("http://%s:8000" % server, "PUT", "/v1.0/containers", {"Name": "bench"})
        state[server] = offer(server, "bench")
    save(state)


# ---- arms ------------------------------------------------------------------------------------------------------------

class Round:
    def __init__(self, arm, number, options):
        self.arm, self.number, self.options = arm, number, options
        self.state = json.load(open(STATE))
        self.rows, self.problems, self.notes = [], [], []

    def order(self, names):
        """Another path first in every round, and every second round backwards, so that no path always follows the same one."""
        shift = (self.number - 1) % len(names)
        turned = names[shift:] + names[:shift]
        return turned[::-1] if self.number % 2 == 0 else turned

    def row(self, path, workload, **figures):
        row = {"Arm": path, "Workload": workload, "Round": self.number, **figures}
        self.rows.append(row)
        return row

    def each(self, names, work, options=lambda path: ""):
        """work(connected path) for each. One that fails is a problem of the round, not the end of it."""
        for name in self.order(names):
            count = len(self.rows)
            try:
                with Path(name, self.state, options(name)) as path:
                    work(path)
            except Exception as ex:  # noqa: BLE001 - reported with the results
                # The row that was being measured has no result.
                self.rows[count:] = [r for r in self.rows[count:] if r.pop("Done", False)]
                self.problems.append("round %d, %s: %s: %s" % (self.number, name, type(ex).__name__, ex))
                print("*** " + self.problems[-1], flush=True)
            for row in self.rows[count:]:
                row.pop("Done", None)
                figures = {k: round(v, 3) if isinstance(v, float) else v for k, v in row.items() if k in ("MiBPerSecond", "Iops", "P50Ms", "P99Ms", "Seconds")}
                print("  %-16s %-22s %s" % (row["Arm"], row["Workload"], figures), flush=True)

    def sequential(self):
        """H-F1, H-F2, H-F6: a whole object written and read, over every path."""
        payload = Payload(self.options["mib"])
        own = "own-%d" % self.number
        for source, name in (("s3-node", "base"), ("knfsd", "base")):
            if self.number == 1:
                with Path(source, self.state) as path:
                    pxbench.write_whole(path, name, payload)

        def rate(row):
            row["MiBPerSecond"], row["Done"] = payload.mib / row["Seconds"], True

        def work(path):
            row = self.row(path.name, "write", MiB=payload.mib)
            with measured(row, writes=payload.size):
                pxbench.write_whole(path, own, payload)
            rate(row)
            # read: the object that S3 wrote, so all paths read the same extents. read-own: what this path wrote.
            for workload, name in (("read", "base"), ("read-own", own)):
                # Once without a clock, so that every path finds the server's caches as warm; then without the client's.
                pxbench.read_whole(path, name, payload.mib)
                path.fresh()
                row = self.row(path.name, workload, MiB=payload.mib)
                with measured(row, reads=payload.size):
                    pxbench.read_whole(path, name, payload.mib)
                rate(row)
            pxbench.remove(path, own)

        self.each(self.options["paths"], work)

    def random(self):
        """H-F3: 4 KiB writes at random places. The kernel sends them UNSTABLE and then one COMMIT for each fsync."""
        payload = Payload(self.options["mib"])

        def work(path):
            name = "random-%d" % self.number
            pxbench.write_whole(path, name, payload)
            for workload, options, every in (("randwrite-commit-1m", ["--fsync=256"], 256), ("randwrite-sync", ["--direct=1"], 0)):
                path.fresh()
                row = self.row(path.name, workload)
                with measured(row):
                    text = run("fio", "--name=" + workload, "--filename=" + path.root + "/" + name, "--rw=randwrite", "--bs=4k", "--size=%dM" % payload.mib,
                               "--ioengine=psync", "--time_based", "--runtime=%d" % self.options["seconds"], "--end_fsync=1", "--randrepeat=0", "--output-format=json", *options)
                write = json.loads(text[text.index("{"):])["jobs"][0]["write"]
                row["Writes"], row["Iops"] = write["total_ios"], write["total_ios"] / (write["runtime"] / 1000)
                # Pages written twice between two fsyncs go out once; with these sizes that is under a tenth.
                if row["WireSent"] < write["total_ios"] * 4096 * 0.9:
                    raise Invalid("%s: %d writes, but %d bytes on the network" % (workload, write["total_ios"], row["WireSent"]))
                if every and path.kind.startswith("nfs"):
                    row["Commits"] = row["Rpcs"].get("COMMIT", 0)
                    if row["Commits"] < write["total_ios"] // every * 0.9 or row["Rpcs"].get("WRITE", 0) < write["total_ios"] * 0.5:
                        raise Invalid("not one COMMIT for each MiB of UNSTABLE 4 KiB writes: %s for %d writes" % (row["Rpcs"], write["total_ios"]))
                row["Done"] = True
            pxbench.remove(path, name)

        self.each(self.options["paths"], work)

    def git(self):
        """H-F4: git clone of a repository with many files, from the client's own disk to the mount."""
        files = self.options["files"]
        source = "/scratch/source-%d.git" % files
        if not os.path.exists(source):
            make_repository(source, files)

        def work(path):
            target = "%s/clone-%d" % (path.root, self.number)
            row = self.row(path.name, "git-clone", Files=files)
            with measured(row, calls=2 * files):
                run("git", "clone", "-q", "--no-hardlinks", source, target)
                run("sync", "-f", path.root)
            row["Done"] = True
            path.fresh()
            row = self.row(path.name, "git-status-cold", Files=files)
            with measured(row, calls=files // 100):
                changed = run("git", "-C", target, "status", "--porcelain")
            count = len(run("git", "-C", target, "ls-files").splitlines())
            on_disk = sum(len(names) for folder, _, names in os.walk(target) if "/.git" not in folder)
            if changed or count != files or on_disk != files:
                raise RuntimeError("the clone is not whole: %d of %d files, git status says %r" % (on_disk, files, changed[:200]))
            row["Done"] = True

        self.each(self.options["paths"], work)

    def rename(self):
        """H-F5: rename of a folder with many descendants, and whether the new names hold at once for this path and for S3."""
        files, node = self.options["files"], self.state["node-a"]["container"]
        prefix = "/" + node + "/"
        if self.number == 1:
            parallel(files, 32, lambda: S3("node-a"), lambda s3, i: s3.put(prefix + "tree/d%04d/f%07d" % (i // 100, i), 8, [b"%08d" % i]))
            found = rest(NODE, "POST", "/v1.0/containers/%s/objects/enumerate" % node, {"Prefix": "tree/d", "MaxResults": 1})["TotalRecords"]
            if found < files:
                raise RuntimeError("only %d of %d descendants" % (found, files))
        samples = [0, files // 2, files - 1]

        def settled():
            jobs = rest(NODE, "GET", "/v1.0/admin/jobs?kind=Rename&maxResults=100")["Objects"]
            if any(j["State"] == "Failed" for j in jobs):
                raise RuntimeError("a Rename job failed")
            return all(j["State"] in ("Completed", "Cancelled") for j in jobs)

        def work(path):
            names = ["tree", "tree-moved"]
            times = []
            row = self.row(path.name, "rename", Descendants=files)
            for _ in range(self.options["repeat"]):
                # The keys of the last rename are rewritten by a job. A folder at rest is what the hypothesis is about.
                wait(settled, 600, "the Rename job")
                old, new = path.root + "/" + names[0], path.root + "/" + names[1]
                one = {"Workload": "rename"}
                with measured(one, calls=1):
                    os.rename(old, new)
                times.append(one["Seconds"] * 1000)
                names.reverse()
                s3 = S3("node-a")
                for i in samples:
                    name = "/d%04d/f%07d" % (i // 100, i)
                    if open(new + name, "rb").read() != b"%08d" % i or s3.request("GET", prefix + names[0] + name).read() != b"%08d" % i:
                        raise RuntimeError("wrong content at the new name")
                s3.close()
                if os.path.exists(old):
                    raise RuntimeError("the old name is still there")
            if names[0] != "tree":
                wait(settled, 600, "the Rename job")
                os.rename(path.root + "/" + names[0], path.root + "/tree")
            wait(settled, 600, "the Rename job")
            row.update(latencies(times), Done=True)

        # Without cached names, so that the checks after a rename ask the server.
        self.each(self.options["paths"], work, no_attribute_cache)

    def metadata(self):
        """H-F7: single operations, one at a time, with the client's attribute and name caches off."""
        self.each(self.options["paths"], lambda path: self.operations(path, path.name, ""), no_attribute_cache)

    def telemetry(self):
        """FP14.4: the same operations on nodes of two builds. A few short turns each, not one long one."""
        for _ in range(self.options["turns"]):
            paths = [kind + ":" + server for kind in ("nfs", "smb") for server in self.options["servers"]]
            self.each(paths, lambda path: self.operations(path, path.server, path.kind + "-"), no_attribute_cache)
            self.number += self.options["rounds"]      # another order for the next turn
        for row in self.rows:
            row["Round"] = self.options["round"]
        # That telemetry was on, seen from the collector: it counts what the nodes sent it.
        with urllib.request.urlopen("http://otel:8888/metrics") as reply:
            counters = [line.rsplit(" ", 1) for line in reply.read().decode().splitlines() if line.startswith("otelcol_receiver_accepted_")]
        for kind in ("metric_points", "spans"):
            if not sum(float(value) for name, value in counters if name.startswith("otelcol_receiver_accepted_" + kind)):
                self.problems.append("round %d: the collector received no %s, so telemetry was not on" % (self.options["round"], kind))

    def operations(self, path, arm, prefix):
        count = self.options["count"]
        folder = "%s/ops-%s" % (path.root, secrets.token_hex(4))
        os.mkdir(folder)
        listed = folder + "/listed"
        os.mkdir(listed)
        for i in range(100):
            open("%s/%d" % (listed, i), "w").close()
        for i in range(count):
            os.close(os.open("%s/f%d" % (folder, i), os.O_CREAT | os.O_WRONLY, 0o644))
        block = mmap.mmap(-1, 4096)
        block.write(os.urandom(4096))
        big = folder + "/big"
        with open(big, "wb") as f:
            f.write(os.urandom(4 * MIB))
        # Unmount and mount: whatever the server let the client keep for the new files (delegations, leases) is given back.
        path.fresh()
        direct = os.open(big, os.O_RDWR | os.O_DIRECT)
        places = random.Random(17)
        held = open(folder + "/lock", "w+")

        def name(i):
            return "%s/f%d" % (folder, i)

        def create(i):
            os.close(os.open(name(i) + ".new", os.O_CREAT | os.O_EXCL | os.O_WRONLY, 0o644))

        def touch_listed(i):
            # A changed folder: the client has to read it again.
            os.mkdir(listed + "/new")
            os.rmdir(listed + "/new")

        def lock(i):
            fcntl.lockf(held, fcntl.LOCK_EX, 1, i)
            fcntl.lockf(held, fcntl.LOCK_UN, 1, i)

        def move(i):
            os.rename(name(i), name(i) + ".r")

        # Workload, what it does, the NFS calls it cannot do without, and what goes before it without a clock. getattr is first,
        # on files this mount never opened, so no delegation can answer it.
        steps = [
            ("getattr", lambda i: os.stat(name(i)), ["GETATTR"], None),
            ("open", lambda i: os.close(os.open(name(i), os.O_RDONLY)), ["OPEN"], None),
            ("create", create, ["OPEN"], None),
            ("setattr", lambda i: os.utime(name(i), (i, i)), ["SETATTR"], None),
            ("lock", lock, ["LOCK", "LOCKU"], None),
            ("readdir", lambda i: len(os.listdir(listed)) == 100 or fail("readdir"), ["READDIR"], touch_listed),
            ("read-4k", lambda i: os.preadv(direct, [block], places.randrange(1024) * 4096), ["READ"], None),
            ("write-4k", lambda i: os.pwritev(direct, [block], places.randrange(1024) * 4096), ["WRITE"], None),
            ("rename", move, ["RENAME"], None),
            ("unlink", lambda i: os.unlink(name(i) + ".r"), ["REMOVE"], None),
        ]
        try:
            for workload, step, needed, before in steps:
                row = self.row(arm, prefix + workload, Operations=count)
                times = []
                try:
                    with measured(row, calls=count):
                        for i in range(count):
                            if before:
                                before(i)
                            start = time.perf_counter()
                            step(i)
                            times.append((time.perf_counter() - start) * 1000)
                    for call in needed if path.kind.startswith("nfs") else []:
                        if row["Rpcs"].get(call, 0) < count:
                            raise Invalid("%d operations, but %d %s calls" % (count, row["Rpcs"].get(call, 0), call))
                    row.update(latencies(times), Done=True)
                except Invalid as ex:
                    # A server that grants delegations lets the client do some of these alone. That is no fault, and no latency either.
                    self.rows.remove(row)
                    self.notes.append("round %d, %s, %s: not measured, the client answered itself (%s)" % (self.options["round"], path.name, prefix + workload, ex))
                    print("  " + self.notes[-1], flush=True)
        finally:
            os.close(direct)
            held.close()
            shutil.rmtree(folder, ignore_errors=True)


def fail(what):
    raise RuntimeError(what + " gave the wrong answer")


def no_attribute_cache(path):
    return "actimeo=0" if path.startswith("smb") else "actimeo=0,lookupcache=none"


def latencies(times):
    times = sorted(times)
    return {"P50Ms": statistics.median(times), "P99Ms": times[min(len(times) - 1, int(len(times) * 0.99))], "MeanMs": statistics.fmean(times), "MaxMs": times[-1], "Samples": len(times)}


def make_repository(path, files):
    """A bare repository with one commit: folders of 50 files of 1 to 8 KiB of text, the same in every run."""
    made = path + ".part"
    shutil.rmtree(made, ignore_errors=True)
    run("git", "init", "-q", "--bare", "-b", "main", made)
    words = random.Random(17)
    process = subprocess.Popen(["git", "-C", made, "fast-import", "--quiet"], stdin=subprocess.PIPE)
    out = process.stdin
    out.write(b"commit refs/heads/main\ncommitter Bench <bench@example.com> 1700000000 +0000\ndata 5\nfiles\n")
    for i in range(files):
        data = words.randbytes(words.randrange(512, 4096)).hex().encode()
        out.write(b"M 100644 inline src/%02d/%03d/file%06d.txt\ndata %d\n%s\n" % (i // 2500, i // 50, i, len(data), data))
    out.write(b"done\n")
    out.close()
    if process.wait() != 0:
        raise RuntimeError("git fast-import failed")
    os.rename(made, path)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("arm")
    parser.add_argument("servers", nargs="*")
    parser.add_argument("--round", type=int, default=1)
    parser.add_argument("--options", default="{}")
    args = parser.parse_args()
    if args.arm == "setup":
        return setup()
    if args.arm == "setup-build":
        return setup_build(args.servers)
    options = {"round": args.round, **json.loads(args.options)}
    this = Round(args.arm, args.round, options)
    getattr(this, args.arm)()
    out = "/rounds/round-%03d.json" % args.round
    with open(out + ".tmp", "w") as f:
        json.dump({"Rows": this.rows, "Problems": this.problems, "Notes": this.notes}, f)
    os.rename(out + ".tmp", out)
    return 1 if this.problems else 0


if __name__ == "__main__":
    sys.exit(main())
