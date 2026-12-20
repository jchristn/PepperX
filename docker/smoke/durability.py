#!/usr/bin/env python3
"""Durable mode crash test: no acknowledged write may be lost (docs/REDIS_PERFORMANCE_COMPARISON.md, gate G5).

Starts PostgreSQL, three storage nodes, and two controllers (called nodes here) in containers of its own, on random
loopback ports, and writes through both controllers while it kills them with SIGKILL. Every write a node acknowledged is logged here, and afterwards each one is
read back from restarted nodes (so nothing is answered from a cache). Then the metadata is rebuilt from the storage
nodes alone, and the strings, objects, and structured values are compared with what they were before the rebuild.

    docker build -f docker/server/Dockerfile -t pepperx-server:local .
    docker build -f docker/storage/Dockerfile -t pepperx-storage:local .
    python3 docker/smoke/durability.py --image pepperx-server:local --storage-image pepperx-storage:local

Needs Docker and Python 3.9 or later, nothing else. Takes about two minutes. Removes everything it starts, and exits 1
when a check fails.
"""
import argparse
import http.client
import json
import os
import re
import socket
import subprocess
import sys
import tempfile
import threading
import time
import uuid

HERE = os.path.dirname(os.path.abspath(__file__))
TIMEOUT = 20


def docker(*args, check=True, stdin=None):
    p = subprocess.run(["docker", *args], capture_output=True, text=True, input=stdin)
    if check and p.returncode != 0:
        raise RuntimeError(f"docker {' '.join(args)}: {p.stderr.strip()}")
    return p.stdout.strip()


class ReplyError(Exception):
    """The server answered with an error: the command did not take effect."""


class Resp:
    """A RESP2 client small enough to know exactly when a reply arrived."""

    def __init__(self, port):
        self.sock = socket.create_connection(("127.0.0.1", port), timeout=TIMEOUT)
        self.sock.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
        self.file = self.sock.makefile("rb")

    def close(self):
        self.file.close()
        self.sock.close()

    def send(self, *args):
        parts = [b"*%d\r\n" % len(args)]
        for a in args:
            b = a if isinstance(a, bytes) else str(a).encode()
            parts.append(b"$%d\r\n%s\r\n" % (len(b), b))
        self.sock.sendall(b"".join(parts))

    def reply(self):
        line = self.file.readline()
        if not line.endswith(b"\r\n"):
            raise ConnectionError("connection closed")
        kind, rest = line[:1], line[1:-2]
        if kind == b"+":
            return rest
        if kind == b"-":
            raise ReplyError(rest.decode("utf-8", "replace"))
        if kind == b":":
            return int(rest)
        if kind == b"$":
            n = int(rest)
            if n < 0:
                return None
            data = self.file.read(n + 2)
            if len(data) != n + 2:
                raise ConnectionError("connection closed")
            return data[:-2]
        if kind == b"*":
            return [self.reply() for _ in range(int(rest))]
        raise ConnectionError(f"unexpected reply {line[:40]!r}")

    def call(self, *args):
        self.send(*args)
        return self.reply()


class Stack:
    """PostgreSQL, three storage nodes, and two controllers on a network and volumes of their own."""

    CLUSTER_KEY = "pepperx-crash-test-cluster-key-not-for-production"

    def __init__(self, image, storage_image):
        self.id = "pepperx-crash-" + uuid.uuid4().hex[:8]
        self.image = image
        self.storage_image = storage_image
        self.storage = [f"{self.id}-storage{i}" for i in (1, 2, 3)]
        self.pg = self.id + "-pg"
        self.nodes = [self.id + "-node1", self.id + "-node2"]
        self.ports = {}
        self.dir = tempfile.mkdtemp(prefix="pepperx-crash-")

    def up(self):
        docker("network", "create", self.id)
        docker("volume", "create", self.id + "-pg")
        for name in self.storage:
            docker("volume", "create", name)
            docker("run", "-d", "--restart", "unless-stopped", "--name", name, "--network", self.id, "-v", name + ":/data/volume1",
                   "-e", "PEPPERX_STORAGE_NODE_CLUSTER_KEY=" + self.CLUSTER_KEY, "-e", "PEPPERX_STORAGE_NODE_HOST=" + name, self.storage_image)
        # PostgreSQL's default of 100 connections on purpose: two nodes at their default pool sizes must not need more
        # under this load.
        docker("run", "-d", "--name", self.pg, "--network", self.id, "--network-alias", "postgres",
               "-v", self.id + "-pg:/var/lib/postgresql/data", "-e", "POSTGRES_USER=pepperx",
               "-e", "POSTGRES_PASSWORD=pepperx", "-e", "POSTGRES_DB=pepperx", "postgres:17")
        self.wait_postgres()
        for name in self.storage:
            self.wait_storage(name)
        with open(os.path.join(HERE, "..", "config", "node.json"), encoding="utf-8") as f:
            settings = json.load(f)
        settings.setdefault("Storage", {})["StructuredSnapshotDelaySeconds"] = 1
        settings["Storage"]["Distributed"] = {"Seeds": self.storage, "ClusterKey": self.CLUSTER_KEY}
        path = os.path.join(self.dir, "node.json")
        with open(path, "w", encoding="utf-8") as f:
            json.dump(settings, f)
        os.chmod(path, 0o666)
        # Restarted like the stacks' nodes: one that starts while PostgreSQL is still recovering exits and tries again.
        for node in self.nodes:
            docker("run", "-d", "--restart", "unless-stopped", "--name", node, "--network", self.id, "-v", path + ":/app/pepperx.json",
                   "-p", "127.0.0.1::8000", "-p", "127.0.0.1::6379", self.image)
        for node in self.nodes:
            self.wait_node(node)

    def down(self):
        docker("rm", "-f", "-v", *self.nodes, *self.storage, self.pg, check=False)
        docker("volume", "rm", self.id + "-pg", *self.storage, check=False)
        docker("network", "rm", self.id, check=False)
        try:
            os.remove(os.path.join(self.dir, "node.json"))
            os.rmdir(self.dir)
        except OSError:
            pass

    def sql(self, query):
        return docker("exec", self.pg, "psql", "-U", "pepperx", "-d", "pepperx", "-Atc", query)

    def wait_postgres(self):
        deadline = time.time() + 60
        while time.time() < deadline:
            # Over TCP: the image's first start runs a temporary server that listens on the socket only.
            p = subprocess.run(["docker", "exec", self.pg, "pg_isready", "-h", "127.0.0.1", "-U", "pepperx"], capture_output=True)
            if p.returncode == 0:
                return
            time.sleep(0.2)
        raise RuntimeError("PostgreSQL did not start")

    def wait_storage(self, name):
        deadline = time.time() + 60
        while time.time() < deadline:
            p = subprocess.run(["docker", "exec", name, "curl", "-fs", "http://127.0.0.1:8010/v1.0/api/health"], capture_output=True)
            if p.returncode == 0:
                return
            time.sleep(0.2)
        raise RuntimeError(f"{name} did not start")

    def wait_node(self, node):
        """Wait until a node is healthy. A restarted container gets new host ports."""
        deadline = time.time() + 60
        while time.time() < deadline:
            try:
                ports = {p: int(docker("port", node, f"{p}/tcp").splitlines()[0].rsplit(":", 1)[1]) for p in (8000, 6379)}
                c = http.client.HTTPConnection("127.0.0.1", ports[8000], timeout=2)
                c.request("GET", "/v1.0/api/health")
                ok = c.getresponse().status == 200
                c.close()
                if ok:
                    # The RESP listener starts a moment after the REST one that answers the health check.
                    r = Resp(ports[6379])
                    r.call("PING")
                    r.close()
                    self.ports[node] = ports
                    return
            except (OSError, RuntimeError, IndexError, ValueError, http.client.HTTPException):
                pass
            time.sleep(0.1)
        raise RuntimeError(f"{node} did not become healthy: " + docker("logs", "--tail", "20", node, check=False))

    def rest(self, node, method, path, body=None, headers=None):
        c = http.client.HTTPConnection("127.0.0.1", self.ports[node][8000], timeout=120)
        try:
            c.request(method, path, body=body, headers=headers or {})
            r = c.getresponse()
            return r.status, r.read()
        finally:
            c.close()


class Writer(threading.Thread):
    """Runs one kind of write in a loop and logs what was acknowledged. A failed write's outcome is unknown: it may have
    taken effect or not, and either is correct. On a failure the writer moves to the other node."""

    def __init__(self, stack, index, stop):
        super().__init__(daemon=True)
        self.stack, self.index, self.stop = stack, index, stop
        self.kind = ("set", "incr", "append", "hash", "list", "rest", "multi", "set")[index % 8]
        self.acked = {}          # n -> value, for writes with a place of their own
        self.count = 0           # acknowledged increments
        self.unknown = []        # writes that failed, by n
        self.unknown_keys = set()
        self.errors = {}
        self.ack_times = []

    def run(self):
        target, conn, n = self.index, None, 0
        while not self.stop.is_set():
            node = self.stack.nodes[target % 2]
            try:
                if conn is None:
                    conn = Resp(self.stack.ports[node][6379]) if self.kind != "rest" else node
                n += 1
                self.write(conn, n)
                self.ack_times.append(time.time())
            except (OSError, ReplyError, http.client.HTTPException) as e:
                self.unknown.append(n)
                if self.kind in ("set", "multi", "rest"):
                    prefix = {"set": "s", "multi": "m", "rest": "r"}[self.kind]
                    self.unknown_keys.add(f"{prefix}:{self.index}:{self.slot(n)}".encode())
                shared = {"incr": "counter", "append": "log", "multi": f"mc:{self.index}"}.get(self.kind)
                if shared:
                    self.unknown_keys.add(shared.encode())
                key = f"{type(e).__name__}: {str(e)[:90]}"
                self.errors[key] = self.errors.get(key, 0) + 1
                if conn is not None and self.kind != "rest":
                    conn.close()
                conn = None
                target += 1
                time.sleep(0.05)
        if conn is not None and self.kind != "rest":
            conn.close()

    def slot(self, n):
        """The key a write goes to. Every tenth SET overwrites an earlier key, so replaced files are reclaimed too."""
        return n // 2 if self.kind == "set" and n % 10 == 0 else n

    def write(self, conn, n):
        i, value = self.index, f"{self.index}:{n}:" + "x" * (n % 200)
        if self.kind == "set":
            slot = self.slot(n)
            self.acked.pop(slot, None)
            conn.call("SET", f"s:{i}:{slot}", value)
            self.acked[slot] = value
        elif self.kind == "incr":
            conn.call("INCR", "counter")
            self.count += 1
        elif self.kind == "append":
            conn.call("APPEND", "log", f"<{i}.{n}>")
            self.acked[n] = f"<{i}.{n}>"
        elif self.kind == "hash":
            conn.call("HSET", f"h:{i % 2}", f"{i}.{n}", value)
            self.acked[n] = value
        elif self.kind == "list":
            conn.call("RPUSH", f"l:{i}", value)
            self.acked[n] = value
        elif self.kind == "multi":
            conn.send("MULTI"), conn.send("SET", f"m:{i}:{n}", value), conn.send("INCR", f"mc:{i}"), conn.send("EXEC")
            for _ in range(3):
                conn.reply()
            conn.reply()
            self.acked[n] = value
            self.count += 1
        else:
            status, body = self.stack.rest(conn, "PUT", f"/v1.0/containers/resp0/object?key=r:{i}:{n}", value.encode())
            if status not in (200, 201):
                raise ReplyError(f"HTTP {status} {body[:60]!r}")
            self.acked[n] = value


class Checks:
    def __init__(self):
        self.failed = 0

    def __call__(self, ok, title, detail=""):
        self.failed += 0 if ok else 1
        print(f"  {'ok  ' if ok else 'FAIL'} {title}" + (f": {detail}" if detail and not ok else ""), flush=True)


def verify(stack, node, writers, check):
    c = Resp(stack.ports[node][6379])
    entries = {}
    for entry in re.findall(rb"<[^>]*>", c.call("GET", "log") or b""):
        entries[entry] = entries.get(entry, 0) + 1
    incr = sum(w.count for w in writers if w.kind == "incr")
    maybe = sum(len(w.unknown) for w in writers if w.kind == "incr")
    total = int(c.call("GET", "counter") or 0)
    check(incr <= total <= incr + maybe, f"INCR total {total}: {incr} acknowledged, {maybe} unknown", "lost or applied twice")
    acked = 0
    for w in writers:
        lost = []
        if w.kind in ("set", "multi", "rest"):
            prefix = {"set": "s", "multi": "m", "rest": "r"}[w.kind]
            items = list(w.acked.items())
            for at in range(0, len(items), 200):
                part = items[at:at + 200]
                for n, _ in part:
                    c.send("GET", f"{prefix}:{w.index}:{n}")
                for n, value in part:
                    try:
                        if c.reply() != value.encode():
                            lost.append(n)
                    except ReplyError as e:
                        lost.append(f"{n} ({e})")
            if w.kind == "multi":
                got = int(c.call("GET", f"mc:{w.index}") or 0)
                if not w.count <= got <= w.count + len(w.unknown):
                    lost.append(f"counter {got} for {w.count} acknowledged")
        elif w.kind == "append":
            lost = [n for n, v in w.acked.items() if entries.get(v.encode(), 0) != 1]
        elif w.kind == "hash":
            lost = [n for n, v in w.acked.items() if c.call("HGET", f"h:{w.index % 2}", f"{w.index}.{n}") != v.encode()]
        elif w.kind == "list":
            have, known = c.call("LRANGE", f"l:{w.index}", "0", "-1"), {x.encode() for x in w.acked.values()}
            seen = [v for v in have if v in known]
            lost = [] if seen == [v.encode() for v in w.acked.values()] else ["order or content differs"]
        if w.kind != "incr":
            acked += len(w.acked)
            check(not lost, f"writer {w.index} {w.kind}: {len(w.acked)} acknowledged, {len(w.unknown)} unknown", f"lost {lost[:5]}")
    c.close()
    return acked + incr


def state(stack, node):
    """Every key's type and value, as DUMP-free text."""
    c = Resp(stack.ports[node][6379])
    out, cursor = {}, "0"
    while True:
        cursor, keys = c.call("SCAN", cursor, "COUNT", "1000")
        for k in keys:
            t = c.call("TYPE", k)
            if t == b"string":
                out[k] = c.call("GET", k)
            elif t == b"hash":
                flat = c.call("HGETALL", k)
                out[k] = sorted(zip(flat[::2], flat[1::2]))
            else:
                out[k] = c.call("LRANGE", k, "0", "-1")
        if cursor == b"0":
            break
    c.close()
    return out


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--image", default="pepperx-server:local", help="controller image to test")
    ap.add_argument("--storage-image", default="pepperx-storage:local", help="storage node image to test")
    ap.add_argument("--writers", type=int, default=16, help="writer threads (default 16)")
    ap.add_argument("--pause", type=float, default=5, help="seconds of load around each kill (default 5)")
    ap.add_argument("--keep", action="store_true", help="leave the containers running")
    a = ap.parse_args()

    stack, check, stop = Stack(a.image, a.storage_image), Checks(), threading.Event()
    try:
        stack.up()
        print(f"{stack.id}: up, {a.writers} writers", flush=True)
        writers = [Writer(stack, i, stop) for i in range(a.writers)]
        for w in writers:
            w.start()
        time.sleep(a.pause)

        drills = [("SIGKILL node 1", [stack.nodes[0]]), ("SIGKILL PostgreSQL", [stack.pg]),
                  ("SIGKILL node 2 and PostgreSQL together", [stack.nodes[1], stack.pg]),
                  ("SIGKILL everything", [*stack.nodes, stack.pg])]
        for title, names in drills:
            at = time.time()
            docker("kill", "-s", "KILL", *names)
            docker("start", *names)
            if stack.pg in names:
                stack.wait_postgres()
            for node in stack.nodes:
                stack.wait_node(node)
            up = time.time()
            time.sleep(a.pause)
            # The longest silence any writer saw, and the time until every writer had a write acknowledged again.
            silence, back = 0.0, 0.0
            for w in writers:
                t = [at] + [x for x in list(w.ack_times) if x > at] + ([] if w.ack_times and w.ack_times[-1] > at else [time.time()])
                silence = max([silence] + [b - x for x, b in zip(t, t[1:])])
                back = max(back, next((x for x in t[1:] if x >= up), time.time()) - at)
            print(f"  {title}: containers healthy after {up - at:.1f} s, every writer served again after {back:.1f} s, "
                  f"longest silence {silence:.1f} s", flush=True)
            check(all(w.ack_times and w.ack_times[-1] > up for w in writers), f"{title}: every writer recovered")
        stop.set()
        for w in writers:
            w.join(TIMEOUT + 5)
        check(not any(w.is_alive() for w in writers), "no client is stuck")

        print("restart both nodes, then read every acknowledged write back", flush=True)
        docker("restart", *stack.nodes)
        for node in stack.nodes:
            stack.wait_node(node)
        total = 0
        for node in stack.nodes:
            total = verify(stack, node, writers, check)
        print(f"  {total} acknowledged writes checked on each node", flush=True)

        row = stack.sql("SELECT k.n = e.n AND k.b = e.b, k.n, e.n, k.b, e.b FROM "
                        "(SELECT sum(object_count) n, sum(total_bytes) b FROM container_counters WHERE container_id = (SELECT id FROM containers WHERE name = 'resp0')) k, "
                        "(SELECT count(*) n, sum(size_bytes) b FROM extents WHERE container_id = (SELECT id FROM containers WHERE name = 'resp0') AND state = 'Active') e;")
        check(row.startswith("t|"), "container counters match the live rows", row)

        print("rebuild the metadata from the storage nodes alone", flush=True)
        deadline = time.time() + 60
        while time.time() < deadline and stack.sql(
                "SELECT count(*) FROM extents e WHERE state = 'Active' AND value_type <> 0 AND NOT EXISTS "
                "(SELECT 1 FROM extents s WHERE s.source_extent_id = e.id AND s.state = 'Snapshot' AND s.version = e.version);") != "0":
            time.sleep(0.5)
        before = state(stack, stack.nodes[0])
        status, body = stack.rest(stack.nodes[0], "POST", "/v1.0/admin/rehydrate", b'{"Mode":"Verify"}', {"Content-Type": "application/json"})
        report = json.loads(body)
        # One drift is allowed: the file of a write whose client saw an error. Intent rows are committed without waiting for
        # PostgreSQL's disk, so when the node and PostgreSQL die together the row can be lost and the file left behind.
        # Verify counts such a file as an object, so the container's count may differ by exactly that many.
        unknown = set().union(*(w.unknown_keys for w in writers))
        found = report.get("Drift") or []
        left = [d for d in found if any(f"({k.decode()})" in d and "present in storage" in d for k in unknown)]
        # Its shards on the storage nodes are reported too, without a key: at most one extent for each failed write. A write
        # that was cut off before enough shards were on disk is reported as not restored.
        shards = [d for d in found if "present on storage nodes but missing" in d or "so it is not restored" in d]
        if len(shards) <= len(unknown):
            left += shards
        drift = [d for d in found if d not in left and not (left and f"counters drift: count {len(left)}," in d)]
        check(status == 200 and not drift, "Verify finds no drift", str(drift or report)[:400])
        if report.get("Drift"):
            print(f"  {len(left)} files of failed writes left behind", flush=True)
        # The database is lost: the nodes come back on an empty one.
        docker("stop", *stack.nodes)
        docker("exec", stack.pg, "psql", "-U", "pepperx", "-d", "postgres", "-c", "DROP DATABASE pepperx WITH (FORCE)", "-c", "CREATE DATABASE pepperx")
        docker("start", *stack.nodes)
        for node in stack.nodes:
            stack.wait_node(node)
        status, body = stack.rest(stack.nodes[0], "POST", "/v1.0/admin/rehydrate", b'{"Mode":"Rebuild"}', {"Content-Type": "application/json"})
        report = json.loads(body)
        check(status == 200 and report.get("Success"), "Rebuild succeeds", str(body)[:400])
        print(f"  {report.get('RowsAdded')} rows rebuilt, {report.get('UnreferencedFiles')} files left over", flush=True)
        docker("restart", *stack.nodes)
        for node in stack.nodes:
            stack.wait_node(node)
        after = state(stack, stack.nodes[1])
        differ = [k for k in before.keys() | after.keys() if before.get(k) != after.get(k)]
        # A write that failed during a kill can have left its file behind for the janitor, and a rebuild that comes first
        # brings it back. Its client saw an error, so either outcome is correct; any other difference is a fault.
        wrong = [k for k in differ if k not in unknown]
        check(not wrong, f"{len(before)} keys are the same after the rebuild", f"{len(wrong)} differ: {wrong[:5]}")
        print(f"  {len(differ)} writes with an unknown outcome came back with the rebuild", flush=True)

        errors = {}
        for w in writers:
            for k, v in w.errors.items():
                errors[k] = errors.get(k, 0) + v
        print("errors the clients saw during the kills:")
        for k, v in sorted(errors.items(), key=lambda x: -x[1])[:12]:
            print(f"  {v:5} {k}")
    finally:
        stop.set()
        if a.keep:
            print(f"left running: {stack.id}")
        else:
            stack.down()
    print("PASS" if check.failed == 0 else f"FAIL: {check.failed} checks")
    return 1 if check.failed else 0


if __name__ == "__main__":
    sys.exit(main())
