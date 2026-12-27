#!/usr/bin/env python3
"""
The failover driver (run.sh and run.bat start it). It runs two nodes on one database, takes one of them away while clients
hold locks and write (every scenario but coherence), and checks what the clients and the database say afterwards. It controls the containers of the
compose project PROJECT through the Docker socket.

Scenarios (SCENARIOS, default all):
  kill          node-a is killed. Its client moves to node-b through the floating address, reclaims its lock, and goes on.
                A competitor asks for the lock on node-b all the time and must not get it until the holder unlocks.
  client-died   node-a is killed and the client that holds the lock loses its network at the same moment. The competitor
                must be refused until the grace period ends, and must get the lock then.
  short-pause   node-a is paused for longer than its lease and resumed inside the grace period; its client waits for it
                (pin-a). The client reclaims from the resumed node, and the competitor stays refused.
  long-pause    node-a is paused until the competitor has the lock, then resumed. The first client must not write under
                its lock any more, and node-a must serve new work again.
  coherence     No node goes. One client caches a file it reads over NFSv4 from node-a, under a delegation; another changes it
                over SMB, and over REST, on node-b. Then the other way round: the SMB client caches a file it keeps open, under
                a lease, and the NFS client changes it. Every open after a change must read what the change wrote.

Each scenario runs every protocol of PROTOCOLS ("3 4.0 4.1 smb") at the same time, on a file of its own. A listed
exception in expected-failures.txt (scenario.protocol.check) does not fail the run; one that passes does.

Results: /results/checks.txt, summary.txt (timings), and <scenario>/ with the clients' event logs and the nodes' logs.
Exit status: 0 as expected, 1 a check failed or a listed one passed, 3 when the cluster cannot be used.
"""

import json
import os
import signal
import subprocess
import sys
import time

PROJECT = os.environ["PROJECT"]
PROTOCOLS = os.environ.get("PROTOCOLS", "3 4.0 4.1 smb").split()
SCENARIOS = os.environ.get("SCENARIOS", "coherence kill client-died short-pause long-pause").split()
LEASE = int(os.environ.get("LEASE", "90"))
GRACE = int(os.environ.get("GRACE", "90"))
RESULTS = "/results"
JANITOR = 60            # Cluster.JanitorIntervalSeconds, the longest a lapsed lease can wait for its grace period
SLACK = 45              # reconnects, health checks, and a busy machine
ROUNDS = 30             # changes of each kind in the coherence scenario
SETTLE = 8              # seconds the holder writes before the node goes
RECORD = 64
REFUSED = ("EAGAIN", "EACCES")      # what fcntl says when another process has the lock; anything else is a fault

checks = []
notes = []


def log(text):
    print("%s %s" % (time.strftime("%H:%M:%S"), text), flush=True)


def docker(*args, check=True, timeout=600):
    done = subprocess.run(("docker",) + args, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=timeout)
    text = done.stdout.decode("utf-8", "replace")
    if check and done.returncode != 0:
        raise RuntimeError("docker %s: %s" % (" ".join(args), text.strip()[-500:]))
    return text


def box(service):
    return "%s-%s-1" % (PROJECT, service)


def run(service, command, check=True, timeout=600):
    return docker("exec", box(service), "sh", "-c", command, check=check, timeout=timeout)


def rest(method, path, body=None, node="node-b"):
    command = ["exec", box(node), "curl", "-s", "-f", "-X", method, "http://127.0.0.1:8000" + path]
    if body is not None:
        command += ["-H", "Content-Type: application/json", "-d", json.dumps(body)]
    return docker(*command)


def sql(text):
    return docker("exec", box("postgres"), "psql", "-U", "pepperx", "-d", "pepperx", "-At", "-c", text).strip()


def result(name, ok, detail=""):
    checks.append((name, ok, detail))
    log("%s %s%s" % ("PASS" if ok else "FAIL", name, " (" + detail + ")" if detail else ""))


def wait(what, condition, seconds):
    end = time.time() + seconds
    while time.time() < end:
        value = condition()
        if value:
            return value
        time.sleep(0.5)
    log("  gave up waiting for %s after %d s" % (what, seconds))
    return None


def events(path):
    rows = []
    try:
        with open(path, encoding="utf-8") as lines:
            for line in lines:
                if line.endswith("\n"):
                    rows.append(json.loads(line))
    except FileNotFoundError:
        pass
    return rows


def first(rows, event, ok=True, after=0.0):
    for row in rows:
        if row["event"] == event and (row["error"] is None) == ok and row["t1"] > after:
            return row
    return None


class Pair:
    """The holder and the competitor of one protocol in one scenario."""

    def __init__(self, scenario, protocol, address):
        self.scenario = scenario
        self.protocol = protocol
        self.address = address
        self.name = "%s.%s" % (scenario, protocol)
        self.key = "lock-%s-%s" % (scenario, protocol)
        self.directory = "%s/%s" % (RESULTS, scenario)
        self.mount = "/mnt/%s-%s" % (scenario, protocol)
        self.hold_log = "%s/%s-holder.jsonl" % (self.directory, protocol)
        self.compete_log = "%s/%s-competitor.jsonl" % (self.directory, protocol)

    def mounted(self, client, address, export):
        if self.protocol == "smb":
            command = "mount -t cifs -o username=guest,password=,vers=3.1.1,actimeo=0,nosharesock //%s/%s %s" % (address, export, self.mount)
        else:
            command = "mount -t nfs -o vers=%s,proto=tcp,hard %s:/%s %s" % (self.protocol, address, export, self.mount)
        # A share or an export made on another node arrives within a third of the lease. A connection serves the shares that existed
        # when it was made (OpenCIFS 0.4.0), so every mount gets one of its own (nosharesock).
        run(client, "mkdir -p %s; for i in $(seq 30); do %s 2>/tmp/mount.err && exit 0; sleep 2; done; cat /tmp/mount.err; exit 1" % (self.mount, command))

    def start(self, client, role, path):
        stop = "%s/%s-%s.stop" % (self.directory, self.protocol, role)
        docker("exec", "-d", box(client), "sh", "-c", "python3 /opt/pxfailover/locker.py %s --file %s/%s --log %s --stop %s 2>%s.err"
               % (role, self.mount, self.key, path, stop, path))

    def stop(self, role):
        open("%s/%s-%s.stop" % (self.directory, self.protocol, role), "w").close()

    def holder(self):
        return events(self.hold_log)

    def competitor(self):
        return events(self.compete_log)

    def granted(self):
        return first(self.competitor(), "try")

    def check(self, name, ok, detail=""):
        result("%s.%s" % (self.name, name), ok, detail)

    def note(self, text):
        note("%s: %s" % (self.name, text))

    def check_overlap(self):
        """No write of the holder may succeed after the competitor was granted the lock and before the holder unlocked."""
        rows = self.holder()
        grant = self.granted()
        unlock = first(rows, "unlock")
        end = unlock["t0"] if unlock else float("inf")
        late = [r for r in rows if grant and r["event"] in ("write", "fsync") and r["error"] is None and grant["t1"] < r["t0"] < end]
        early = grant and unlock and grant["t1"] < unlock["t0"]
        if late:
            self.check("no-double-lock", False, "the holder wrote %d times over %.1f s after the competitor had the lock"
                       % (len(late), late[-1]["t1"] - grant["t1"]))
        else:
            self.check("no-double-lock", not early, "the competitor had the lock %.1f s before the holder unlocked it" % (unlock["t0"] - grant["t1"]) if early else "")

    def check_refusals(self):
        """Every try before the grant was refused because of the lock. An I/O error grants nothing, but it is not a refusal."""
        tries = [r for r in self.competitor() if r["event"] == "try"]
        other = [r["error"] for r in tries if r["error"] and r["error"] not in REFUSED]
        self.check("refused-as-locked", bool(tries) and not other, "%d of %d tries: %s" % (len(other), len(tries), ", ".join(sorted(set(other)))) if other else "%d tries" % len(tries))

    def check_data(self, export):
        """Every record the holder was told is durable must be in the object, and at the end every record it wrote."""
        rows = self.holder()
        durable = max([r["n"] for r in rows if r["event"] == "fsync" and r["error"] is None] or [0])
        written = len([r for r in rows if r["event"] == "write" and r["error"] is None])
        name = "/tmp/%s" % self.key
        run("node-b", "curl -s -f -o %s 'http://127.0.0.1:8000/v1.0/containers/%s/object?key=%s'" % (name, export, self.key))
        text = run("node-b", "cat " + name)
        lines = text.split("\n")
        bad = [n for n in range(durable) if n >= len(lines) or not lines[n].startswith("record %010d " % n)]
        self.check("committed-data", not bad, "%d of %d committed records are wrong, first %d" % (len(bad), durable, bad[0]) if bad else "%d records, %d written" % (durable, written))


def note(text):
    notes.append(text)
    log("  " + text)


def lapse():
    return LEASE + JANITOR + SLACK


def grace_row():
    text = sql("SELECT extract(epoch FROM starts_utc), extract(epoch FROM ends_utc) FROM fs_grace WHERE protocol = 'Nfs' AND ends_utc > now()")
    return [float(v) for v in text.split("|")] if text else None


def go_home():
    """
    Lead every floating address to its own node again. The stick tables keep the node chosen last, on purpose, so after a scenario
    that killed node-a the address of node-a still leads to node-b, and the next scenario would kill a node nobody uses.
    """
    for vip in ("vip-a", "vip-b"):
        def answers():
            rows = [row.split(",") for row in run(vip, "echo 'show stat' | nc 127.0.0.1 9999").splitlines()]
            states = [row[17] for row in rows if len(row) > 17 and row[1] in ("first", "second")]
            return bool(states) and all(state == "UP" for state in states)
        if not wait("%s to see both nodes" % vip, answers, 120):
            raise RuntimeError("%s does not see both nodes" % vip)
        run(vip, "echo 'clear table chosen' | nc 127.0.0.1 9999")


def check_nodes(pairs, node):
    """
    Every holder must be on the node the scenario takes away; otherwise its results mean nothing. An SMB client that is alone with a
    file keeps its locks to itself (it has an oplock), so SMB is judged by its opens.
    """
    text = sql("SELECT protocol, node_id, count(*) FROM fs_locks WHERE protocol = 'Nfs' GROUP BY 1, 2 "
               "UNION ALL SELECT protocol, node_id, count(DISTINCT file_match) FROM fs_opens WHERE protocol = 'Smb' AND object_id IS NOT NULL GROUP BY 1, 2")
    held = {tuple(row.split("|")[:2]): int(row.split("|")[2]) for row in text.splitlines()}
    smb = len([p for p in pairs if p.protocol == "smb"])
    want = {key: count for key, count in ((("Nfs", node), len(pairs) - smb), (("Smb", node), smb)) if count}
    if held != want:
        raise RuntimeError("the holders are not all on %s: %s" % (node, text.replace("\n", ", ") or "none"))


def begin(scenario, address, export):
    os.makedirs("%s/%s" % (RESULTS, scenario), exist_ok=True)
    for name in os.listdir("%s/%s" % (RESULTS, scenario)):
        os.remove("%s/%s/%s" % (RESULTS, scenario, name))
    wait("no grace period", lambda: grace_row() is None, GRACE + JANITOR)
    go_home()
    pairs = [Pair(scenario, protocol, address) for protocol in PROTOCOLS]
    for pair in pairs:
        pair.mounted("client-1", address, export)
        pair.mounted("client-2", "vip-b", export)
        pair.start("client-1", "hold", pair.hold_log)
    for pair in pairs:
        if not wait("%s to lock" % pair.name, lambda: first(pair.holder(), "fsync"), 60):
            raise RuntimeError("%s: the holder did not lock and write: %s" % (pair.name, pair.holder()[-1:]))
    check_nodes(pairs, "node-a")
    for pair in pairs:
        pair.start("client-2", "compete", pair.compete_log)
    time.sleep(SETTLE)
    for pair in pairs:
        tries = pair.competitor()
        pair.check("refused-before", tries != [] and all(r["error"] in REFUSED for r in tries), ", ".join(sorted(set(str(r["error"]) for r in tries))) or "no tries")
    return pairs


def finish(pairs, export, holder_alive=True):
    for pair in pairs:
        pair.stop("hold")
    if holder_alive:
        for pair in pairs:
            wait("%s to unlock" % pair.name, lambda: first(pair.holder(), "close") or any(r["error"] for r in pair.holder()), 60)
    for pair in pairs:
        pair.check("granted-after", bool(wait("%s competitor" % pair.name, pair.granted, 60)), "")
        pair.check_overlap()
        pair.check_refusals()
        pair.stop("compete")
    time.sleep(3)
    for pair in pairs:
        pair.check_data(export)
    for node in ("node-a", "node-b"):
        docker("cp", box(node) + ":/app/logs/pepperx.log", "%s/%s/%s.log" % (RESULTS, pairs[0].scenario, node), check=False)


def restore():
    """Both nodes up, no client mounted. A mount left behind by a client would hang sync on the whole machine."""
    docker("unpause", box("node-a"), check=False)
    docker("start", box("node-a"), check=False)
    if "client-1" not in docker("network", "inspect", "-f", "{{range .Containers}}{{.Name}} {{end}}", PROJECT + "_default"):
        docker("network", "connect", "--alias", "client-1", PROJECT + "_default", box("client-1"), check=False)
    node_up("node-a")
    for client in ("client-1", "client-2"):
        run(client, "pkill -f '[l]ocker.py'; for i in 1 2 3; do umount -a -f -t nfs,nfs4,cifs; done; umount -a -l -t nfs,nfs4,cifs", check=False)


def node_up(node):
    wait(node, lambda: "healthy" in docker("inspect", "-f", "{{.State.Health.Status}}", box(node)).split(), 120)


def grant_note(pair, since, what):
    grant = pair.granted()
    pair.note("the competitor got the lock %.1f s after %s" % (grant["t1"] - since, what) if grant else "the competitor never got the lock")


def delegations():
    return int(sql("SELECT count(*) FROM fs_caching_grants WHERE protocol = 'Nfs' AND recall_requested_utc IS NULL"))


def leases(name):
    """SMB leases that let a client cache reads of a file."""
    return int(sql("SELECT count(*) FROM fs_caching_grants WHERE protocol = 'Smb' AND lease_state & 1 = 1 AND object_id IN (SELECT object_id FROM entries WHERE name = '%s')" % name))


def coherence(export):
    """A client that caches and a client that writes, on two nodes and over two protocols. The mounts keep attributes for ten minutes, so only a recall makes them ask."""
    if "smb" not in PROTOCOLS or not [p for p in PROTOCOLS if p.startswith("4")]:
        log("  coherence needs smb and an NFSv4 version in PROTOCOLS")
        return
    directory = "%s/coherence" % RESULTS
    os.makedirs(directory, exist_ok=True)
    wait("no grace period", lambda: grace_row() is None, GRACE + JANITOR)
    go_home()
    # Without closetimeo=0 the client keeps a file open for a second after its program closed it, and an open to write keeps a file
    # from being delegated.
    smb = "/mnt/coherence-smb"
    run("client-2", "mkdir -p %s; for i in $(seq 30); do mount -t cifs -o username=guest,password=,vers=3.1.1,actimeo=600,closetimeo=0,nosharesock //vip-b/%s %s 2>/tmp/mount.err "
        "&& exit 0; sleep 2; done; cat /tmp/mount.err; exit 1" % (smb, export, smb))
    for version in [p for p in PROTOCOLS if p.startswith("4")]:
        name = "coherence.%s" % version
        nfs = "/mnt/coherence-%s" % version
        run("client-1", "mkdir -p %s; for i in $(seq 30); do mount -t nfs -o vers=%s,proto=tcp,hard,actimeo=600 vip-a:/%s %s 2>/tmp/mount.err && exit 0; sleep 2; done; cat /tmp/mount.err; exit 1"
            % (nfs, version, export, nfs))
        time.sleep(3)       # nothing is delegated in the first moments of an export
        shared = "read-by-nfs-%s" % version
        run("client-2", "echo first > %s/%s" % (smb, shared))
        run("client-1", "cat %s/%s" % (nfs, shared))
        writers = {
            "smb": lambda text: run("client-2", "echo '%s' > %s/%s" % (text, smb, shared)),
            "rest": lambda text: run("node-b", "echo '%s' | curl -s -f -o /dev/null -X PUT --data-binary @- 'http://127.0.0.1:8000/v1.0/containers/%s/object?key=%s'" % (text, export, shared)),
        }
        for writer, write in writers.items():
            stale, cached, slow = [], 0, 0.0
            for n in range(ROUNDS):
                text = "%s %d" % (writer, n)
                start = time.time()
                write(text)
                slow = max(slow, time.time() - start)
                for look in range(2):
                    got = run("client-1", "cat %s/%s" % (nfs, shared)).strip()
                    if got != text:
                        stale.append("%r instead of %r" % (got, text))
                cached += delegations()
            result("%s.%s-write-is-read-over-nfs" % (name, writer), not stale, "%d of %d reads: %s" % (len(stale), 2 * ROUNDS, stale[0]) if stale else "%d changes" % ROUNDS)
            result("%s.%s-reader-had-delegations" % (name, writer), cached >= ROUNDS / 2, "after %d of %d reads" % (cached, ROUNDS))
            result("%s.%s-write-does-not-wait-long" % (name, writer), slow < 10, "%.1f s at most" % slow)

        kept = "read-by-smb-%s" % version
        run("client-1", "echo first > %s/%s" % (nfs, kept))
        stale, leased = [], 0
        for n in range(ROUNDS):
            text = "nfs %d" % n
            # A program that has read the file and keeps it open keeps the lease, until the change breaks it. An open file does not get
            # a broken lease back, so each change has a program of its own.
            docker("exec", "-d", box("client-2"), "sh", "-c", "exec 3<%s/%s; cat <&3 >/dev/null; exec sleep 600" % (smb, kept))
            leased += wait("the SMB client's lease", lambda: leases(kept) > 0, 5) is not None
            run("client-1", "echo '%s' > %s/%s" % (text, nfs, kept))
            for look in range(2):
                got = run("client-2", "cat %s/%s" % (smb, kept)).strip()
                if got != text:
                    stale.append("%r instead of %r" % (got, text))
            run("client-2", "pkill -f '[s]leep 600'", check=False)
        result("%s.nfs-write-is-read-over-smb" % name, not stale, "%d of %d reads: %s" % (len(stale), 2 * ROUNDS, stale[0]) if stale else "%d changes" % ROUNDS)
        result("%s.smb-reader-had-leases" % name, leased >= ROUNDS / 2, "before %d of %d changes" % (leased, ROUNDS))
        run("client-1", "umount %s" % nfs)
    run("client-2", "umount %s || umount -l %s" % (smb, smb))
    for node in ("node-a", "node-b"):
        docker("cp", box(node) + ":/app/logs/pepperx.log", "%s/%s.log" % (directory, node), check=False)


def kill(export):
    pairs = begin("kill", "vip-a", export)
    gone = time.time()
    docker("kill", box("node-a"))
    log("killed node-a")
    grace = wait("the grace period", grace_row, lapse()) if any(p.protocol != "smb" for p in pairs) else None
    if grace:
        note("kill: the grace period began %.1f s after the kill and is due to end %.1f s after it" % (grace[0] - gone, grace[1] - gone))
    end = (grace[0] if grace else time.time()) + GRACE + JANITOR + SLACK
    for pair in pairs:
        back = wait("%s to go on" % pair.name, lambda: first(pair.holder(), "write", after=gone + 1) or first(pair.holder(), "write", ok=False) or first(pair.holder(), "fsync", ok=False),
                    max(1, end - time.time()))
        ok = bool(back) and back["error"] is None
        pair.check("holder-goes-on", ok, "" if ok else "holder: %s" % back)
        if ok:
            before = [r for r in pair.holder() if r["t1"] <= gone]
            pair.note("the holder's writes stopped for %.1f s" % (back["t1"] - before[-1]["t1"]))
    # A lock that was not reclaimed goes when the grace period ends, so the check outlasts it.
    time.sleep(max(0, (grace[1] if grace else gone + lapse()) + JANITOR / 2 - time.time()))
    for pair in pairs:
        grant = pair.granted()
        pair.check("lock-kept", grant is None, "" if grant is None else "the competitor got the lock %.1f s after the kill" % (grant["t1"] - gone))
    docker("start", box("node-a"))
    finish(pairs, export)
    node_up("node-a")


def client_died(export):
    pairs = begin("client-died", "vip-a", export)
    gone = time.time()
    # Not docker kill: a client's NFS state lives in the kernel, which would go on without the container.
    network = PROJECT + "_default"
    docker("network", "disconnect", network, box("client-1"))
    docker("kill", box("node-a"))
    log("killed node-a and cut client-1 off")
    limit = gone + lapse() + GRACE + JANITOR + SLACK
    grace = wait("the grace period", grace_row, lapse())
    for pair in pairs:
        wait("%s competitor" % pair.name, pair.granted, max(1, limit - time.time()))
        grant = pair.granted()
        pair.check("granted-in-the-end", grant is not None)
        if grant:
            grant_note(pair, gone, "the kill")
            pair.check("refused-while-leased", grant["t1"] >= gone + LEASE * 2 / 3 - 2, "%.1f s after the kill" % (grant["t1"] - gone))
            if pair.protocol != "smb":
                pair.check("refused-in-grace", bool(grace) and grant["t1"] >= grace[1] - 0.5,
                           "%.1f s from the end of grace" % (grant["t1"] - grace[1]) if grace else "no grace period was seen")
    docker("start", box("node-a"))
    node_up("node-a")
    docker("network", "connect", "--alias", "client-1", network, box("client-1"))
    finish(pairs, export, holder_alive=False)


def pause(scenario, export, until_granted):
    pairs = begin(scenario, "pin-a", export)
    gone = time.time()
    docker("pause", box("node-a"))
    log("paused node-a")
    grace = wait("the grace period", grace_row, lapse())
    if until_granted:
        for pair in pairs:
            wait("%s competitor" % pair.name, pair.granted, GRACE + JANITOR + SLACK)
            grant_note(pair, gone, "the pause")
    else:
        time.sleep(5)
    resumed = time.time()
    docker("unpause", box("node-a"))
    log("resumed node-a after %.1f s" % (resumed - gone))
    for pair in pairs:
        row = wait("%s holder" % pair.name, lambda: next((r for r in pair.holder() if r["event"] in ("write", "fsync") and r["t1"] > (gone if r["error"] else resumed + 1)), None), GRACE + JANITOR + SLACK)
        if until_granted:
            pair.check("holder-told", bool(row) and row["error"] is not None, "the holder's next call: %s" % (row and (row["error"] or "succeeded")))
        else:
            pair.check("holder-goes-on", bool(row) and row["error"] is None, "%s" % (row and row["error"] or ""))
        if row and row["t1"] > resumed:
            pair.note("the holder heard from node-a %.1f s after it resumed" % (row["t1"] - resumed))
    if not until_granted:
        time.sleep(max(0, (grace[1] if grace else 0) + JANITOR / 2 - time.time()))
        for pair in pairs:
            grant = pair.granted()
            pair.check("lock-kept", grant is None, "" if grant is None else "the competitor got the lock %.1f s after the pause" % (grant["t1"] - gone))
    # node-a serves again: a new mount, a new file, and a lock on it.
    for pair in pairs:
        run("client-1", "umount -f -l %s" % pair.mount, check=False)
        served = wait("%s on node-a" % pair.name, lambda: try_serve(pair, export), GRACE + JANITOR)
        pair.check("serves-again", bool(served))
        if served:
            pair.note("node-a took a new mount, file, and lock %.1f s after it resumed" % (served - resumed))
    finish(pairs, export)


def try_serve(pair, export):
    try:
        pair.mounted("client-1", "pin-a", export)
        run("client-1", "cd %s && timeout 30 flock -x again-%s sh -c 'echo yes > again-%s' && grep -q yes again-%s; code=$?; cd /; umount -l %s; exit $code"
            % ((pair.mount,) + (pair.key,) * 3 + (pair.mount,)), timeout=120)
        return time.time()
    except (RuntimeError, subprocess.TimeoutExpired) as failure:
        log("  %s: %s" % (pair.name, str(failure)[-200:]))
        return None


def expected():
    path = "/opt/pxfailover/expected-failures.txt"
    rows = {}
    for raw in open(path, encoding="utf-8"):
        line = raw.strip()
        if line and not line.startswith("#"):
            name, reason = line.split(None, 1)
            rows[name] = reason
    return rows


def stopped(number, frame):
    raise KeyboardInterrupt


def main():
    signal.signal(signal.SIGTERM, stopped)      # docker stop: unmount the clients before leaving
    export = "failover-%d" % int(time.time())
    try:
        rest("PUT", "/v1.0/containers", {"Name": export})
        rest("POST", "/v1.0/admin/nfs/exports", {"Name": export, "ContainerName": export, "ClientNetworks": ["0.0.0.0/0"], "Squash": "None"})
        rest("POST", "/v1.0/admin/smb/shares", {"Name": export, "ContainerName": export, "ClientNetworks": ["0.0.0.0/0"], "GuestAccess": "ReadWrite"})
    except RuntimeError as failure:
        log("cannot set up: %s" % failure)
        return 3
    steps = {"coherence": coherence, "kill": kill, "client-died": client_died, "short-pause": lambda e: pause("short-pause", e, False), "long-pause": lambda e: pause("long-pause", e, True)}
    for scenario in SCENARIOS:
        log("== %s" % scenario)
        try:
            steps[scenario](export)
        except (RuntimeError, subprocess.TimeoutExpired) as failure:
            result("%s.ran" % scenario, False, str(failure)[-400:])
        finally:
            restore()

    listed = expected()
    unlisted = [c for c in checks if not c[1] and c[0] not in listed]
    fixed = [c for c in checks if c[1] and c[0] in listed]
    with open(RESULTS + "/checks.txt", "w", encoding="utf-8") as out:
        for name, ok, detail in checks:
            out.write("%s %s%s\n" % ("PASS" if ok else ("EXPECTED" if name in listed else "FAIL"), name, " (" + detail + ")" if detail else ""))
    lines = ["failover, lease %d s, grace %d s: %d passed, %d failed as expected, %d failed unexpectedly"
             % (LEASE, GRACE, len([c for c in checks if c[1]]), len([c for c in checks if not c[1] and c[0] in listed]), len(unlisted))]
    lines += ["  FAILED and not listed: %s %s" % (c[0], c[2]) for c in unlisted]
    lines += ["  PASSED but listed as an expected failure (remove the line): %s" % c[0] for c in fixed]
    lines += ["Timings:"] + ["  " + note for note in notes]
    text = "\n".join(lines) + "\n"
    open(RESULTS + "/summary.txt", "w", encoding="utf-8").write(text)
    print(text, flush=True)
    return 1 if unlisted or fixed else 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except KeyboardInterrupt:
        log("interrupted")
        sys.exit(130)
