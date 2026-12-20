"""
Smoke and load tests for the scale-out PepperX stack (docker/compose.yaml: controllers with separate storage
nodes, behind Switchboard). Adapted from Switchboard's Docker/pepperx-ha/smoke.

  python -m venv .venv && .venv/bin/pip install -r requirements.txt
  .venv/bin/python smoke.py smoke                    # every surface once, with 1 GiB uploads
  .venv/bin/python smoke.py smoke --s3-mib 64        # smaller large objects
  .venv/bin/python smoke.py load --seconds 120       # every surface in a loop; failures per surface
  .venv/bin/python smoke.py client-list              # RESP CLIENT LIST as a node behind Switchboard sees it

Host and ports default to docker/.env's defaults; override with --host and the --*-port options, or
the PEPPERX_*_PORT variables compose reads (PEPPERX_REST_PORT, PEPPERX_RESP_PORT, ...).

The Warden stack (docker/compose.warden.yaml), after factory/reset.sh --warden has seeded it:

  .venv/bin/python smoke.py smoke --warden --s3-mib 64     # every surface with a tenant credential, then
                                                           # the breach checks
  .venv/bin/python smoke.py breach --warden                # only the breach checks
  .venv/bin/python smoke.py load --warden --seconds 300 --failover   # load, with the failover drills

--warden reads the seeded credentials from docker/warden/seed/credentials.local.json (--credentials): the
first tenant's seed credential (acme-seed, TenantAdmin) runs the surfaces, and the breach checks use the
second tenant's (globex-seed) and the first tenant's monitoring credential (Viewer). Ports default to the
WARDEN_*_PORT variables. The breach checks, per protocol: no credentials and a wrong secret are refused,
the monitoring credential cannot write, and neither tenant can see the other's containers, objects, keys,
or messages, including under the same container, key, and channel names.

--failover (load mode, Warden stack) runs the archive/WARDEN_PLAN.md W14.7 drills with docker while the load runs:
stop and start one node, then one Warden replica, then the node that holds the shared state container,
then restart PostgreSQL. Each drill is reported as an event; failures beyond in-flight requests and RESP
clients that do not reconnect show up in the per-surface counts.
"""

import argparse
import asyncio
import base64
import hashlib
import json
import os
import socket
import sys
import threading
import time
import uuid

import boto3
import redis
from redis.backoff import NoBackoff
from redis.retry import Retry
import requests
import websockets
from boto3.s3.transfer import TransferConfig
from botocore import UNSIGNED
from botocore.config import Config
from botocore.exceptions import ClientError


def env_port(name, default):
    return int(os.environ.get(name, default))


def parse_args():
    # The port variables follow the stack: WARDEN_*_PORT with --warden, PEPPERX_*_PORT otherwise.
    prefix = "WARDEN" if "--warden" in sys.argv[1:] else "PEPPERX"
    p = argparse.ArgumentParser(description="PepperX through Switchboard (or Warden) smoke and load tests")
    p.add_argument("mode", choices=["smoke", "load", "client-list", "breach"])
    p.add_argument("--host", default=os.environ.get("PEPPERX_HOST", "127.0.0.1"))
    p.add_argument("--rest-port", type=int, default=env_port(f"{prefix}_REST_PORT", 8000))
    p.add_argument("--s3-port", type=int, default=env_port(f"{prefix}_S3_PORT", 8001))
    p.add_argument("--ws-port", type=int, default=env_port(f"{prefix}_WS_PORT", 8002))
    p.add_argument("--mcp-http-port", type=int, default=env_port(f"{prefix}_MCP_HTTP_PORT", 8003))
    p.add_argument("--mcp-tcp-port", type=int, default=env_port(f"{prefix}_MCP_TCP_PORT", 8004))
    p.add_argument("--resp-port", type=int, default=env_port(f"{prefix}_RESP_PORT", 6379))
    p.add_argument("--warden", action="store_true",
                   help="the Warden stack: authenticate with the seeded credentials and run the breach checks")
    p.add_argument("--credentials", default=DEFAULT_CREDENTIALS,
                   help="seeded credentials file (--warden; default: %(default)s)")
    p.add_argument("--tenant", default="acme", help="tenant whose seed credential runs the surfaces (--warden)")
    p.add_argument("--other-tenant", default="globex", help="tenant used for the breach checks (--warden)")
    p.add_argument("--no-breach", action="store_true", help="skip the breach checks in smoke mode (--warden)")
    p.add_argument("--failover", action="store_true",
                   help="run the W14.7 failover drills with docker during load mode (--warden)")
    p.add_argument("--project", default=os.environ.get("WARDEN_PROJECT_NAME", "pepperx-warden"),
                   help="compose project of the Warden stack, for --failover (default: %(default)s)")
    p.add_argument("--drill-seconds", type=int, default=20,
                   help="how long each --failover drill keeps a container down (default: %(default)s)")
    p.add_argument("--s3-mib", type=int, default=1024,
                   help="multipart and REST single-PUT object size in MiB (smoke)")
    p.add_argument("--s3-single-mib", type=int, default=None,
                   help="S3 single PutObject size in MiB (default: --s3-mib). PepperX v0.2.0 refuses more "
                        "than 128; later versions allow up to Storage.MaxObjectBytes (smoke)")
    p.add_argument("--seconds", type=int, default=60, help="load duration")
    p.add_argument("--json", default=None, help="write results as JSON to this file")
    a = p.parse_args()
    a.cred = None
    if a.warden:
        load_warden_credentials(a)
    elif a.mode == "breach" or a.failover:
        p.error("breach mode and --failover need --warden")
    return a


DEFAULT_CREDENTIALS = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))),
                                   "warden", "seed", "credentials.local.json")


class Credential:
    """An access key and secret key from the seeded credentials file."""

    def __init__(self, access_key, secret_key, name=""):
        self.access_key = access_key
        self.secret_key = secret_key
        self.name = name

    def headers(self):
        return {"x-access-key": self.access_key, "x-secret-key": self.secret_key}


def load_warden_credentials(a):
    try:
        with open(a.credentials, "r", encoding="utf-8") as f:
            doc = json.load(f)
    except (OSError, ValueError) as e:
        sys.exit(f"--warden needs the seeded credentials ({a.credentials}): {e}. Run factory/reset.sh --warden "
                 f"or factory/seed_warden.py first, or pass --credentials.")

    def pick(tenant, role):
        t = doc.get("tenants", {}).get(tenant)
        if not t:
            sys.exit(f"tenant {tenant} is not in {a.credentials}")
        for c in t.get("credentials", []):
            if c.get("role") == role:
                return Credential(c["accessKey"], c["secretKey"], c.get("name", role))
        sys.exit(f"tenant {tenant} has no {role} credential in {a.credentials}")

    a.cred = pick(a.tenant, "seed")
    a.other_cred = pick(a.other_tenant, "seed")
    a.viewer_cred = pick(a.tenant, "monitoring")


def auth_headers(a, cred=None):
    """Credential headers for an HTTP request; none outside --warden."""
    cred = cred or a.cred
    return cred.headers() if cred else {}


def new_session(a, cred=None):
    session = requests.Session()
    session.headers.update(auth_headers(a, cred))
    return session


class Results:
    def __init__(self):
        self.lock = threading.Lock()
        self.ok = {}
        self.fail = {}
        self.errors = {}
        self.origins = {}
        self.events = []
        # When each failure happened (epoch seconds, capped per surface) and when each drill started, so the
        # load summary can say how many failures each drill caused and how long the surface took to recover.
        self.fail_times = {}
        self.drills = []

    def record(self, surface, success, detail=None, origin=None):
        with self.lock:
            if success:
                self.ok[surface] = self.ok.get(surface, 0) + 1
            else:
                self.fail[surface] = self.fail.get(surface, 0) + 1
                times = self.fail_times.setdefault(surface, [])
                if len(times) < 5000:
                    times.append(round(time.time(), 2))
                self.errors.setdefault(surface, [])
                if len(self.errors[surface]) < 20:
                    self.errors[surface].append(f"{time.strftime('%H:%M:%S')} {detail}")
            if origin:
                key = f"{surface}:{origin}"
                self.origins[key] = self.origins.get(key, 0) + 1

    def event(self, text):
        with self.lock:
            self.events.append(f"{time.strftime('%H:%M:%S')} {text}")
        print(f"  [{time.strftime('%H:%M:%S')}] {text}", flush=True)

    def drill_started(self, title):
        with self.lock:
            self.drills.append({"drill": title, "start": time.time()})

    def drill_windows(self, end):
        """Per drill: failures per surface from its start to the next drill's start, and the last failure's
        offset from the drill's start (how long until the surface stopped failing)."""
        out = []
        for i, d in enumerate(self.drills):
            stop = self.drills[i + 1]["start"] if i + 1 < len(self.drills) else end
            window = {"drill": d["drill"], "seconds": round(stop - d["start"], 1), "surfaces": {}}
            for surface, times in self.fail_times.items():
                hits = [t for t in times if d["start"] <= t < stop]
                if hits:
                    window["surfaces"][surface] = {"fail": len(hits),
                                                   "firstAfterS": round(hits[0] - d["start"], 1),
                                                   "lastAfterS": round(hits[-1] - d["start"], 1)}
            out.append(window)
        return out

    def summary(self):
        surfaces = sorted(set(self.ok) | set(self.fail))
        out = {"surfaces": {}, "origins": self.origins, "events": self.events}
        for s in surfaces:
            out["surfaces"][s] = {"ok": self.ok.get(s, 0), "fail": self.fail.get(s, 0),
                                  "errors": self.errors.get(s, [])}
        if self.drills:
            out["drills"] = self.drill_windows(time.time())
        out["failTimes"] = self.fail_times
        return out


# ------------------------------------------------------------------------------------------------- REST

def rest_crud(a, session, container):
    base = f"http://{a.host}:{a.rest_port}/v1.0"
    key = f"k-{uuid.uuid4().hex[:8]}"
    body = os.urandom(4096)
    r = session.put(f"{base}/containers/{container}/object", params={"key": key}, data=body,
                    headers={"Content-Type": "application/octet-stream"}, timeout=30)
    if r.status_code not in (200, 201):
        return False, f"PUT object {r.status_code} {r.text[:200]}", r.headers.get("x-sb-origin-id")
    r = session.get(f"{base}/containers/{container}/object", params={"key": key}, timeout=30)
    if r.status_code != 200 or r.content != body:
        return False, f"GET object {r.status_code} len={len(r.content)}", r.headers.get("x-sb-origin-id")
    r = session.head(f"{base}/containers/{container}/object", params={"key": key}, timeout=30)
    if r.status_code != 200:
        return False, f"HEAD object {r.status_code}", r.headers.get("x-sb-origin-id")
    r = session.delete(f"{base}/containers/{container}/object", params={"key": key}, timeout=30)
    if r.status_code not in (200, 204):
        return False, f"DELETE object {r.status_code} {r.text[:200]}", r.headers.get("x-sb-origin-id")
    return True, None, r.headers.get("x-sb-origin-id")


def rest_container(a, session, name, create):
    base = f"http://{a.host}:{a.rest_port}/v1.0/containers"
    if create:
        r = session.put(base, json={"Name": name}, timeout=30)
        return r.status_code in (200, 201, 409), f"create container {r.status_code} {r.text[:200]}"
    r = session.delete(f"{base}/{name}", params={"force": "true"}, timeout=60)
    return r.status_code in (200, 204, 404), f"delete container {r.status_code} {r.text[:200]}"


# --------------------------------------------------------------------------------------------------- S3

def s3_client(a, cred=None, secret=None):
    cred = cred or a.cred
    access_key = cred.access_key if cred else "pepperx"
    secret_key = secret or (cred.secret_key if cred else "pepperx")
    return boto3.client(
        "s3", endpoint_url=f"http://{a.host}:{a.s3_port}", region_name="us-west-1",
        aws_access_key_id=access_key, aws_secret_access_key=secret_key,
        config=Config(s3={"addressing_style": "path"}, retries={"max_attempts": 1},
                      request_checksum_calculation="when_required",
                      response_checksum_validation="when_required",
                      read_timeout=600, connect_timeout=10))


def make_file(path, mib):
    if os.path.exists(path) and os.path.getsize(path) == mib * 1024 * 1024:
        pass
    else:
        with open(path, "wb") as f:
            chunk = os.urandom(1024 * 1024)
            for i in range(mib):
                f.write(hashlib.sha256(chunk + i.to_bytes(4, "big")).digest() * 32768)
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(8 * 1024 * 1024), b""):
            h.update(block)
    return h.hexdigest()


def s3_download_sha(s3, bucket, key):
    obj = s3.get_object(Bucket=bucket, Key=key)
    h = hashlib.sha256()
    n = 0
    for block in obj["Body"].iter_chunks(8 * 1024 * 1024):
        h.update(block)
        n += len(block)
    return h.hexdigest(), n


def s3_large(a, res, bucket, path, digest, single_path, single_digest):
    s3 = s3_client(a)
    size = os.path.getsize(path)
    # Single PutObject. PepperX v0.2.0 refuses one larger than 128 MiB (EntityTooLarge, the S3Server library's
    # default MaxPutObjectSize), so its size is --s3-single-mib.
    single_size = os.path.getsize(single_path)
    t = time.time()
    try:
        with open(single_path, "rb") as f:
            s3.put_object(Bucket=bucket, Key="single.bin", Body=f, ContentLength=single_size)
        got, n = s3_download_sha(s3, bucket, "single.bin")
        ok = got == single_digest and n == single_size
        res.record("s3-single", ok, None if ok else f"sha mismatch n={n}")
        res.event(f"S3 single PUT+GET {single_size / 1048576:.0f} MiB: {'ok' if ok else 'FAIL'} in {time.time() - t:.1f}s")
        s3.delete_object(Bucket=bucket, Key="single.bin")
    except Exception as e:
        res.record("s3-single", False, repr(e)[:300])
        res.event(f"S3 single FAIL {e!r}"[:300])
    # Multipart upload, 64 MiB parts.
    t = time.time()
    try:
        cfg = TransferConfig(multipart_threshold=64 * 1048576, multipart_chunksize=64 * 1048576,
                             max_concurrency=4, use_threads=True)
        s3.upload_file(path, bucket, "multipart.bin", Config=cfg)
        got, n = s3_download_sha(s3, bucket, "multipart.bin")
        ok = got == digest and n == size
        res.record("s3-multipart", ok, None if ok else f"sha mismatch n={n}")
        res.event(f"S3 multipart ({max(1, size // (64 * 1048576))} parts) + GET {size / 1048576:.0f} MiB: "
                  f"{'ok' if ok else 'FAIL'} in {time.time() - t:.1f}s")
        s3.delete_object(Bucket=bucket, Key="multipart.bin")
    except Exception as e:
        res.record("s3-multipart", False, repr(e)[:300])
        res.event(f"S3 multipart FAIL {e!r}"[:300])


def rest_large(a, res, container, path, digest):
    # Single REST PUT of the whole object (streamed), then GET.
    base = f"http://{a.host}:{a.rest_port}/v1.0/containers/{container}/object"
    size = os.path.getsize(path)
    t = time.time()
    try:
        with open(path, "rb") as f:
            r = requests.put(base, params={"key": "large.bin"}, data=f, timeout=600,
                             headers=dict(auth_headers(a), **{"Content-Type": "application/octet-stream",
                                                              "Content-Length": str(size)}))
        if r.status_code not in (200, 201):
            raise RuntimeError(f"PUT {r.status_code} {r.text[:200]}")
        h = hashlib.sha256()
        n = 0
        with requests.get(base, params={"key": "large.bin"}, stream=True, timeout=600,
                          headers=auth_headers(a)) as g:
            for block in g.iter_content(8 * 1048576):
                h.update(block)
                n += len(block)
        ok = h.hexdigest() == digest and n == size
        res.record("rest-single-large", ok, None if ok else f"sha mismatch n={n}")
        res.event(f"REST single PUT+GET {size / 1048576:.0f} MiB: {'ok' if ok else 'FAIL'} in {time.time() - t:.1f}s")
        requests.delete(base, params={"key": "large.bin"}, timeout=60, headers=auth_headers(a))
    except Exception as e:
        res.record("rest-single-large", False, repr(e)[:300])
        res.event(f"REST single large FAIL {e!r}"[:300])


def s3_small(a, s3, bucket):
    key = f"small-{uuid.uuid4().hex[:8]}"
    body = os.urandom(16384)
    s3.put_object(Bucket=bucket, Key=key, Body=body)
    got = s3.get_object(Bucket=bucket, Key=key)
    origin = got["ResponseMetadata"]["HTTPHeaders"].get("x-sb-origin-id")
    data = got["Body"].read()
    s3.delete_object(Bucket=bucket, Key=key)
    return data == body, origin


# ----------------------------------------------------------------------------------------------- WebSocket

def ws_connect(a, cred=None, headers=None):
    if headers is None:
        headers = auth_headers(a, cred)
    return websockets.connect(f"ws://{a.host}:{a.ws_port}/", open_timeout=10, max_size=None,
                              additional_headers=headers or None)


async def ws_round_trip(a, container, ops=3):
    async with ws_connect(a) as ws:
        for i in range(ops):
            rid = uuid.uuid4().hex
            await ws.send(json.dumps({"RequestId": rid, "Operation": "ObjectWrite", "Container": container,
                                      "Key": f"ws-{rid}", "Body": {"ContentType": "text/plain",
                                                                   "DataBase64": "aGVsbG8="}}))
            reply = await ws_wait(ws, rid)
            if not reply.get("Success", reply.get("StatusCode", 200) < 300):
                return False, f"write: {json.dumps(reply)[:200]}"
            rid2 = uuid.uuid4().hex
            await ws.send(json.dumps({"RequestId": rid2, "Operation": "ObjectRead", "Container": container,
                                      "Key": f"ws-{rid}"}))
            reply = await ws_wait(ws, rid2)
            if "aGVsbG8=" not in json.dumps(reply) and "hello" not in json.dumps(reply):
                return False, f"read: {json.dumps(reply)[:200]}"
        return True, None


async def ws_wait(ws, rid):
    while True:
        msg = json.loads(await asyncio.wait_for(ws.recv(), timeout=15))
        if msg.get("RequestId") == rid:
            return msg


# ----------------------------------------------------------------------------------------------- MCP HTTP

def mcp_parse(r):
    ctype = r.headers.get("Content-Type", "")
    if "text/event-stream" in ctype:
        for line in r.text.splitlines():
            if line.startswith("data:"):
                return json.loads(line[5:].strip())
        return None
    return r.json() if r.text else None


def mcp_http(a, session, container):
    url = f"http://{a.host}:{a.mcp_http_port}/mcp"
    hdr = {"Content-Type": "application/json", "Accept": "application/json, text/event-stream"}
    r = session.post(url, headers=hdr, timeout=30, json={
        "jsonrpc": "2.0", "id": 1, "method": "initialize",
        "params": {"protocolVersion": "2025-03-26", "capabilities": {},
                   "clientInfo": {"name": "pepperx-smoke", "version": "1.0"}}})
    sid = r.headers.get("MCP-Session-Id")
    first = r.headers.get("x-sb-origin-id")
    if r.status_code != 200 or not sid:
        return False, f"initialize {r.status_code} {r.text[:200]}", first
    hdr["MCP-Session-Id"] = sid
    session.post(url, headers=hdr, timeout=30, json={"jsonrpc": "2.0", "method": "notifications/initialized"})
    origins = {first}
    for i in range(3):
        r = session.post(url, headers=hdr, timeout=30, json={
            "jsonrpc": "2.0", "id": 2 + i, "method": "tools/call",
            "params": {"name": "pepperx_object_write",
                       "arguments": {"container": container, "key": f"mcp-{uuid.uuid4().hex[:8]}",
                                     "dataBase64": "aGVsbG8gZnJvbSBNQ1A=", "contentType": "text/plain"}}})
        origins.add(r.headers.get("x-sb-origin-id"))
        body = mcp_parse(r) if r.status_code == 200 else None
        if r.status_code != 200 or body is None or "error" in body or body.get("result", {}).get("isError"):
            return False, f"tools/call {r.status_code} {r.text[:200]}", first
    if len(origins) != 1:
        return False, f"session moved between origins {origins}", first
    return True, None, first


# ------------------------------------------------------------------------------------------------ MCP TCP

class McpTcp:
    def __init__(self, host, port):
        self.sock = socket.create_connection((host, port), timeout=15)
        self.buf = b""
        self.next_id = 1

    def close(self):
        try:
            self.sock.close()
        except OSError:
            pass

    def send(self, obj):
        data = json.dumps(obj).encode()
        self.sock.sendall(f"Content-Length: {len(data)}\r\n\r\n".encode() + data)

    def recv(self):
        while b"\r\n\r\n" not in self.buf:
            chunk = self.sock.recv(65536)
            if not chunk:
                raise ConnectionError("closed")
            self.buf += chunk
        head, rest = self.buf.split(b"\r\n\r\n", 1)
        length = int([h.split(b":")[1] for h in head.split(b"\r\n") if h.lower().startswith(b"content-length")][0])
        while len(rest) < length:
            chunk = self.sock.recv(65536)
            if not chunk:
                raise ConnectionError("closed")
            rest += chunk
        self.buf = rest[length:]
        return json.loads(rest[:length])

    def call(self, method, params=None):
        rid = self.next_id
        self.next_id += 1
        self.send({"jsonrpc": "2.0", "id": rid, "method": method, "params": params or {}})
        while True:
            msg = self.recv()
            if msg.get("method") == "ping" and "id" in msg:
                # The server pings every 30 seconds and closes a connection that leaves a ping unanswered
                # (MCP: a client should answer pings), so answer while waiting for our own reply.
                self.send({"jsonrpc": "2.0", "id": msg["id"], "result": {}})
                continue
            if msg.get("id") == rid and "method" not in msg:
                return msg

    def authenticate(self, cred, secret=None):
        """Warden's first request on MCP over TCP. Returns the reply."""
        return self.call("warden/authenticate",
                         {"accessKey": cred.access_key, "secretKey": secret or cred.secret_key})

    def initialize(self, cred=None):
        if cred:
            auth = self.authenticate(cred)
            if "result" not in auth:
                raise ConnectionError(f"warden/authenticate refused: {json.dumps(auth)[:200]}")
        r = self.call("initialize", {"protocolVersion": "2025-03-26", "capabilities": {},
                                     "clientInfo": {"name": "pepperx-smoke", "version": "1.0"}})
        self.send({"jsonrpc": "2.0", "method": "notifications/initialized"})
        return r

    def write(self, container):
        r = self.call("tools/call", {"name": "pepperx_object_write",
                                     "arguments": {"container": container, "key": f"tcp-{uuid.uuid4().hex[:8]}",
                                                   "dataBase64": "aGVsbG8=", "contentType": "text/plain"}})
        return "error" not in r and not r.get("result", {}).get("isError"), r


# --------------------------------------------------------------------------------------------------- RESP

def resp_client(a, cred=None, **options):
    """A redis-py client; with --warden it sends AUTH <access key> <secret key>."""
    cred = cred or a.cred
    settings = {"socket_timeout": 15, "socket_connect_timeout": 10}
    settings.update(options)
    if cred:
        settings.setdefault("username", cred.access_key)
        settings.setdefault("password", cred.secret_key)
    return redis.Redis(host=a.host, port=a.resp_port, **settings)


def resp_smoke(a, res):
    r1 = resp_client(a)
    r2 = resp_client(a)
    try:
        key = f"smoke:{uuid.uuid4().hex[:8]}"
        r1.set(key, "value-1")
        ok = r2.get(key) == b"value-1"
        res.record("resp-set-get", ok, None if ok else "GET mismatch")
        # SUBSCRIBE on one connection, PUBLISH on another (LeastConnections puts them on different nodes).
        sub = r1.pubsub()
        chan = f"smoke-chan-{uuid.uuid4().hex[:6]}"
        sub.subscribe(chan)
        first = sub.get_message(timeout=5)
        time.sleep(0.5)
        receivers = r2.publish(chan, "hello")
        got = None
        deadline = time.time() + 10
        while time.time() < deadline:
            m = sub.get_message(timeout=1)
            if m and m.get("type") == "message":
                got = m["data"]
                break
        ok = got == b"hello"
        res.record("resp-subscribe", ok, None if ok else f"no message (subscribe={first}, receivers={receivers})")
        sub.close()
        # BLPOP on one connection, LPUSH on the other.
        lst = f"smoke:list:{uuid.uuid4().hex[:6]}"
        out = {}

        def waiter():
            c = resp_client(a)
            try:
                out["v"] = c.blpop([lst], timeout=10)
            except Exception as e:
                out["e"] = repr(e)
            finally:
                c.close()

        t = threading.Thread(target=waiter)
        t.start()
        time.sleep(1.0)
        r2.lpush(lst, "job-1")
        t.join(15)
        ok = out.get("v") == (lst.encode(), b"job-1")
        res.record("resp-blpop", ok, None if ok else f"BLPOP got {out}")
    finally:
        r1.close()
        r2.close()


def client_list(a):
    c = resp_client(a)
    try:
        info = c.execute_command("CLIENT", "INFO")
        lst = c.execute_command("CLIENT", "LIST")
        print("CLIENT INFO:", info.decode() if isinstance(info, bytes) else info)
        print("CLIENT LIST:")
        print(lst.decode() if isinstance(lst, bytes) else lst)
    finally:
        c.close()


# ------------------------------------------------------------------------------------- Warden breach checks
#
# Each check is one row in the results ("breach-<protocol>-<check>") and passes when Warden refuses or
# isolates. Tenant A is --tenant (its seed credential, TenantAdmin), tenant B is --other-tenant, and the
# viewer is tenant A's monitoring credential (Viewer at tenant scope).

def b64(text):
    return base64.b64encode(text.encode()).decode()


def check(res, name, fn):
    """Run one breach check; an exception is a failure with its text."""
    try:
        ok, detail = fn()
    except Exception as e:
        ok, detail = False, repr(e)[:300]
    res.record(f"breach-{name}", ok, detail)
    print(f"  {'ok  ' if ok else 'FAIL'} breach-{name}{'' if ok else ': ' + str(detail)}", flush=True)


def expect_status(r, *codes):
    return r.status_code in codes, f"status {r.status_code} {r.text[:200]}"


def s3_refused(fn, *codes):
    """True when the S3 call fails with one of the error codes (any error when none are given)."""
    try:
        fn()
    except ClientError as e:
        code = e.response.get("Error", {}).get("Code", "")
        return (not codes or code in codes), f"error {code}"
    return False, "the request succeeded"


def mcp_http_session(a, cred):
    """An initialized MCP over HTTP session: (session, headers, url)."""
    url = f"http://{a.host}:{a.mcp_http_port}/mcp"
    session = new_session(a, cred)
    hdr = {"Content-Type": "application/json", "Accept": "application/json, text/event-stream"}
    r = session.post(url, headers=hdr, timeout=30, json={
        "jsonrpc": "2.0", "id": 1, "method": "initialize",
        "params": {"protocolVersion": "2025-03-26", "capabilities": {},
                   "clientInfo": {"name": "pepperx-smoke", "version": "1.0"}}})
    if r.status_code != 200 or not r.headers.get("MCP-Session-Id"):
        raise RuntimeError(f"initialize {r.status_code} {r.text[:200]}")
    hdr["MCP-Session-Id"] = r.headers["MCP-Session-Id"]
    session.post(url, headers=hdr, timeout=30, json={"jsonrpc": "2.0", "method": "notifications/initialized"})
    return session, hdr, url


def mcp_refused(reply):
    """True when an MCP tools/call reply is an error or a tool error."""
    return reply is None or "error" in reply or bool(reply.get("result", {}).get("isError"))


def is_noperm(error):
    """True for a -NOPERM reply (redis-py raises NoPermissionError and drops the prefix)."""
    return isinstance(error, redis.exceptions.NoPermissionError) or "NOPERM" in str(error)


def run_breach(a, res=None):
    res = res or Results()
    tag = uuid.uuid4().hex[:6]
    private = f"breach{tag}"              # tenant A only
    shared = f"breachshared{tag}"         # both tenants, same name, different data
    secret_value = f"tenant-a-only-{uuid.uuid4().hex}"
    a_value, b_value = f"a-{uuid.uuid4().hex}", f"b-{uuid.uuid4().hex}"
    rest = f"http://{a.host}:{a.rest_port}/v1.0"
    sa, sb, sv = new_session(a, a.cred), new_session(a, a.other_cred), new_session(a, a.viewer_cred)
    wrong = Credential(a.cred.access_key, "secret_wrong" + a.cred.secret_key[12:], "wrong")
    res.event(f"breach checks: tenant A {a.tenant}, tenant B {a.other_tenant}, containers {private}, {shared}")

    def setup():
        for session, name, value in ((sa, private, secret_value), (sa, shared, a_value), (sb, shared, b_value)):
            ok, detail = rest_container(a, session, name, True)
            if not ok:
                raise RuntimeError(detail)
            r = session.put(f"{rest}/containers/{name}/object", params={"key": "data.txt"}, data=value.encode(),
                            headers={"Content-Type": "text/plain"}, timeout=30)
            if r.status_code not in (200, 201):
                raise RuntimeError(f"PUT {name}/data.txt {r.status_code} {r.text[:200]}")

    try:
        setup()
    except Exception as e:
        res.record("breach-setup", False, repr(e)[:300])
        res.event(f"breach setup FAIL {e!r}"[:300])
        return res

    # ---- REST
    check(res, "rest-no-credentials", lambda: expect_status(requests.get(f"{rest}/containers", timeout=30), 401))
    # Wrong secrets run last, once per protocol (see "Wrong secrets" below).
    late = [("rest-wrong-secret",
             lambda: expect_status(new_session(a, wrong).get(f"{rest}/containers", timeout=30), 401))]

    def rest_cross_read():
        r = sb.get(f"{rest}/containers/{private}/object", params={"key": "data.txt"}, timeout=30)
        return r.status_code == 404 and secret_value not in r.text, f"status {r.status_code} {r.text[:200]}"
    check(res, "rest-cross-tenant-read", rest_cross_read)

    def rest_cross_list():
        r = sb.get(f"{rest}/containers", timeout=30)
        return r.status_code == 200 and private not in r.text, f"status {r.status_code}, listed={private in r.text}"
    check(res, "rest-cross-tenant-list", rest_cross_list)

    def rest_same_name():
        ra = sa.get(f"{rest}/containers/{shared}/object", params={"key": "data.txt"}, timeout=30)
        rb = sb.get(f"{rest}/containers/{shared}/object", params={"key": "data.txt"}, timeout=30)
        return ra.text == a_value and rb.text == b_value, f"A read {ra.text[:60]!r}, B read {rb.text[:60]!r}"
    check(res, "rest-same-name", rest_same_name)

    check(res, "rest-viewer-write", lambda: expect_status(
        sv.put(f"{rest}/containers/{private}/object", params={"key": "viewer.txt"}, data=b"x",
               headers={"Content-Type": "text/plain"}, timeout=30), 403))

    # ---- S3
    def s3_anonymous():
        anon = boto3.client("s3", endpoint_url=f"http://{a.host}:{a.s3_port}", region_name="us-west-1",
                            config=Config(signature_version=UNSIGNED, s3={"addressing_style": "path"},
                                          retries={"max_attempts": 1}))
        return s3_refused(lambda: anon.list_objects_v2(Bucket=private))
    check(res, "s3-no-credentials", s3_anonymous)
    late.append(("s3-wrong-secret",
                 lambda: s3_refused(lambda: s3_client(a, a.cred, secret="secret_wrong").list_buckets())))

    def s3_cross_read():
        s3b = s3_client(a, a.other_cred)
        return s3_refused(lambda: s3b.get_object(Bucket=private, Key="data.txt"), "NoSuchBucket", "NoSuchKey", "404")
    check(res, "s3-cross-tenant-read", s3_cross_read)

    def s3_cross_list():
        names = [b["Name"] for b in s3_client(a, a.other_cred).list_buckets().get("Buckets", [])]
        return private not in names, f"tenant B lists {private}" if private in names else None
    check(res, "s3-cross-tenant-list", s3_cross_list)

    def s3_same_name():
        got = s3_client(a, a.other_cred).get_object(Bucket=shared, Key="data.txt")["Body"].read().decode()
        return got == b_value, f"tenant B read {got[:60]!r}"
    check(res, "s3-same-name", s3_same_name)
    check(res, "s3-viewer-write", lambda: s3_refused(
        lambda: s3_client(a, a.viewer_cred).put_object(Bucket=private, Key="viewer.txt", Body=b"x"), "AccessDenied"))

    # ---- RESP
    def resp_no_credentials():
        c = redis.Redis(host=a.host, port=a.resp_port, socket_timeout=10, socket_connect_timeout=5)
        try:
            c.get("anything")
            return False, "GET without AUTH succeeded"
        except redis.exceptions.RedisError as e:
            return "NOAUTH" in str(e) or isinstance(e, redis.exceptions.AuthenticationError), str(e)[:200]
        finally:
            c.close()
    check(res, "resp-no-credentials", resp_no_credentials)

    def resp_wrong_secret():
        # No retries: redis-py retries an AuthenticationError like a connection error, and each try counts.
        c = resp_client(a, a.cred, password="secret_wrong", retry=Retry(NoBackoff(), 0))
        try:
            c.ping()
            return False, "AUTH with a wrong secret succeeded"
        except redis.exceptions.AuthenticationError as e:
            return True, str(e)[:200]
        finally:
            c.close()
    late.append(("resp-wrong-secret", resp_wrong_secret))

    def resp_same_key():
        ca, cb = resp_client(a, a.cred), resp_client(a, a.other_cred)
        try:
            key = f"breach:{tag}"
            ca.set(key, a_value)
            cb.set(key, b_value)
            ga, gb = ca.get(key), cb.get(key)
            ca.delete(key)
            cb.delete(key)
            return ga == a_value.encode() and gb == b_value.encode(), f"A got {ga!r}, B got {gb!r}"
        finally:
            ca.close()
            cb.close()
    check(res, "resp-same-key", resp_same_key)

    def resp_select_by_name():
        # Tenant B selecting tenant A's container name gets a container of its own, never A's.
        ca, cb = resp_client(a, a.cred), resp_client(a, a.other_cred)
        try:
            ca.execute_command("PEPPERX.SELECT", private)
            ca.set(f"resp:{tag}", secret_value)
            cb.execute_command("PEPPERX.SELECT", private)
            got = cb.get(f"resp:{tag}")
            return got is None, f"tenant B read {got!r}"
        finally:
            ca.close()
            cb.close()
    check(res, "resp-select-by-name", resp_select_by_name)

    def resp_pubsub():
        ca, cb = resp_client(a, a.cred), resp_client(a, a.other_cred)
        sub = ca.pubsub()
        try:
            channel = f"breach-chan-{tag}"
            sub.subscribe(channel)
            sub.get_message(timeout=5)
            time.sleep(0.3)
            receivers = cb.publish(channel, "from tenant B")
            leaked = None
            deadline = time.time() + 2
            while time.time() < deadline:
                m = sub.get_message(timeout=0.5)
                if m and m.get("type") == "message":
                    leaked = m["data"]
                    break
            own = ca.publish(channel, "from tenant A")
            got = None
            deadline = time.time() + 5
            while time.time() < deadline:
                m = sub.get_message(timeout=0.5)
                if m and m.get("type") == "message":
                    got = m["data"]
                    break
            # PUBLISH counts only the subscribers on the node that answers (RESP_API.md), and with two nodes A's
            # subscriber and publisher may sit on different nodes, so A's own count can be 0. Delivery decides.
            ok = receivers == 0 and leaked is None and got == b"from tenant A"
            return ok, f"B's publish reached {receivers}, leaked {leaked!r}; A's own publish {own}, got {got!r}"
        finally:
            sub.close()
            ca.close()
            cb.close()
    check(res, "resp-pubsub-isolation", resp_pubsub)

    def resp_node_command():
        c = resp_client(a, a.cred)
        try:
            c.execute_command("FLUSHALL")
            return False, "FLUSHALL succeeded"
        except redis.exceptions.ResponseError as e:
            return is_noperm(e), str(e)[:200]
        finally:
            c.close()
    check(res, "resp-flushall", resp_node_command)

    def resp_viewer_write():
        c = resp_client(a, a.viewer_cred)
        try:
            c.execute_command("PEPPERX.SELECT", shared)
            c.set(f"viewer:{tag}", "x")
            return False, "SET as a viewer succeeded"
        except redis.exceptions.ResponseError as e:
            return is_noperm(e), str(e)[:200]
        finally:
            c.close()
    check(res, "resp-viewer-write", resp_viewer_write)

    # ---- WebSockets
    def ws_no_credentials():
        async def go():
            try:
                async with ws_connect(a, headers={}):
                    return False, "upgrade without credentials succeeded"
            except websockets.exceptions.InvalidStatus as e:
                return e.response.status_code == 401, f"status {e.response.status_code}"
        return asyncio.run(go())
    check(res, "ws-no-credentials", ws_no_credentials)

    def ws_cross_read():
        async def go():
            async with ws_connect(a, a.other_cred) as ws:
                rid = uuid.uuid4().hex
                await ws.send(json.dumps({"RequestId": rid, "Operation": "ObjectRead", "Container": private,
                                          "Key": "data.txt"}))
                reply = await ws_wait(ws, rid)
                text = json.dumps(reply)
                ok = not reply.get("Success", False) and b64(secret_value) not in text and secret_value not in text
                return ok, text[:200]
        return asyncio.run(go())
    check(res, "ws-cross-tenant-read", ws_cross_read)

    # ---- MCP over HTTP
    def mcp_http_no_credentials():
        r = requests.post(f"http://{a.host}:{a.mcp_http_port}/mcp", timeout=30,
                          headers={"Content-Type": "application/json", "Accept": "application/json, text/event-stream"},
                          json={"jsonrpc": "2.0", "id": 1, "method": "initialize",
                                "params": {"protocolVersion": "2025-03-26", "capabilities": {},
                                           "clientInfo": {"name": "pepperx-smoke", "version": "1.0"}}})
        return expect_status(r, 401)
    check(res, "mcp-http-no-credentials", mcp_http_no_credentials)

    def mcp_http_cross_read():
        session, hdr, url = mcp_http_session(a, a.other_cred)
        r = session.post(url, headers=hdr, timeout=30, json={
            "jsonrpc": "2.0", "id": 2, "method": "tools/call",
            "params": {"name": "pepperx_object_read", "arguments": {"container": private, "key": "data.txt"}}})
        body = mcp_parse(r) if r.status_code == 200 else None
        ok = mcp_refused(body) and b64(secret_value) not in r.text and secret_value not in r.text
        return ok, f"{r.status_code} {r.text[:200]}"
    check(res, "mcp-http-cross-tenant-read", mcp_http_cross_read)

    # ---- MCP over TCP
    def mcp_tcp_before_auth():
        m = McpTcp(a.host, a.mcp_tcp_port)
        try:
            r = m.call("tools/list")
            return r.get("error", {}).get("code") == -32040, json.dumps(r)[:200]
        finally:
            m.close()
    check(res, "mcp-tcp-before-authenticate", mcp_tcp_before_auth)

    def mcp_tcp_wrong_secret():
        m = McpTcp(a.host, a.mcp_tcp_port)
        try:
            r = m.authenticate(a.cred, secret="secret_wrong")
            return r.get("error", {}).get("code") == -32040, json.dumps(r)[:200]
        finally:
            m.close()
    late.append(("mcp-tcp-wrong-secret", mcp_tcp_wrong_secret))

    def mcp_tcp_cross_read():
        m = McpTcp(a.host, a.mcp_tcp_port)
        try:
            m.initialize(a.other_cred)
            r = m.call("tools/call", {"name": "pepperx_object_read",
                                      "arguments": {"container": private, "key": "data.txt"}})
            text = json.dumps(r)
            return mcp_refused(r) and b64(secret_value) not in text and secret_value not in text, text[:200]
        finally:
            m.close()
    check(res, "mcp-tcp-cross-tenant-read", mcp_tcp_cross_read)

    # ---- Wrong secrets. Each one is a failed sign-in, and Warden refuses every sign-in from an address after
    # auth.loginRateLimitAttempts (10) failures in auth.loginRateLimitWindowSeconds (300), valid ones and the
    # administrator API key included. One run adds four, so run the breach checks at most twice in five minutes
    # from one address.
    for name, fn in late:
        check(res, name, fn)

    # Cleanup: tenant B's "private" was created by its PEPPERX.SELECT above.
    for session, name in ((sa, private), (sa, shared), (sb, shared), (sb, private)):
        try:
            rest_container(a, session, name, False)
        except Exception:
            pass
    failed = sum(v for k, v in res.fail.items() if k.startswith("breach-"))
    passed = sum(v for k, v in res.ok.items() if k.startswith("breach-"))
    res.event(f"breach checks: {passed} passed, {failed} failed")
    return res


# ------------------------------------------------------------------------------------- Warden failover drills

def docker(*args, timeout=180):
    import subprocess
    p = subprocess.run(["docker", *args], capture_output=True, text=True, timeout=timeout)
    return p.returncode, (p.stdout + p.stderr).strip()


def compose_containers(a, service):
    rc, out = docker("ps", "-a", "--filter", f"label=com.docker.compose.project={a.project}",
                     "--filter", f"label=com.docker.compose.service={service}", "--format", "{{.Names}}")
    return sorted(out.split()) if rc == 0 else []


def wait_healthy(name, seconds=180):
    deadline = time.time() + seconds
    while time.time() < deadline:
        rc, out = docker("inspect", "--format", "{{if .State.Health}}{{.State.Health.Status}}{{else}}{{.State.Status}}{{end}}", name)
        if rc == 0 and out in ("healthy", "running"):
            return True
        time.sleep(2)
    return False


def run_drills(a, res, stop):
    """W14.7: stop a node, a Warden replica, the shared state node, and restart PostgreSQL, under load."""
    time.sleep(10)
    nodes = compose_containers(a, "node")
    wardens = compose_containers(a, "warden")
    postgres = compose_containers(a, "postgres")
    drills = []
    if len(nodes) > 1:
        drills.append(("stop a node", nodes[-1], "stop"))
    else:
        res.event("drill skipped: stopping a node needs at least two nodes")
    if len(wardens) > 1:
        drills.append(("stop a Warden replica", wardens[-1], "stop"))
    else:
        res.event("drill skipped: stopping a Warden replica needs at least two replicas")
    # The shared state container (wx-system-state) lives in the stack's shared storage, and each replica reaches it
    # through whichever node it is connected to. Stopping the other node too means every replica's shared state
    # connection has lost its node once.
    if len(nodes) > 1:
        drills.append(("stop the other node (shared state)", nodes[0], "stop"))
    if postgres:
        drills.append(("restart PostgreSQL", postgres[0], "restart"))
    for title, name, action in drills:
        if stop.is_set():
            return
        res.event(f"drill: {title} ({name})")
        res.drill_started(f"{title} ({name})")
        if action == "stop":
            rc, out = docker("stop", name)
            if rc != 0:
                res.record("drill", False, f"{title}: docker stop {out[:200]}")
                continue
            stop.wait(a.drill_seconds)
            rc, out = docker("start", name)
        else:
            rc, out = docker("restart", name)
        healthy = rc == 0 and wait_healthy(name)
        res.record("drill", healthy, None if healthy else f"{title}: {name} did not come back ({out[:200]})")
        res.event(f"drill: {title}: {name} {'is back' if healthy else 'did NOT come back'}")
        stop.wait(15)


# ----------------------------------------------------------------------------------------------- smoke mode

def run_smoke(a):
    res = Results()
    session = new_session(a)
    container = f"smoke{uuid.uuid4().hex[:6]}"
    ok, detail = rest_container(a, session, container, True)
    res.record("rest-crud", ok, detail)
    for _ in range(4):
        ok, detail, origin = rest_crud(a, session, container)
        res.record("rest-crud", ok, detail, origin)
    res.event(f"REST CRUD: {res.ok.get('rest-crud', 0)} ok, {res.fail.get('rest-crud', 0)} failed")

    for _ in range(2):
        ok, detail = asyncio.run(ws_round_trip(a, container))
        res.record("ws", ok, detail)
    res.event(f"WebSocket round trips: {res.ok.get('ws', 0)} ok, {res.fail.get('ws', 0)} failed")

    for _ in range(4):
        ok, detail, origin = mcp_http(a, new_session(a), container)
        res.record("mcp-http", ok, detail, origin)
    res.event(f"MCP HTTP initialize + tools/call: {res.ok.get('mcp-http', 0)} ok, {res.fail.get('mcp-http', 0)} failed")

    try:
        m = McpTcp(a.host, a.mcp_tcp_port)
        init = m.initialize(a.cred)
        ok = "result" in init
        if ok:
            ok, r = m.write(container)
        res.record("mcp-tcp", ok, None if ok else json.dumps(init)[:200])
        tl = m.call("tools/list")
        res.event(f"MCP TCP initialize + tools/call: {'ok' if ok else 'FAIL'}; tools/list "
                  f"{len(tl.get('result', {}).get('tools', []))} tools")
        m.close()
    except Exception as e:
        res.record("mcp-tcp", False, repr(e))

    resp_smoke(a, res)
    res.event("RESP: " + ", ".join(f"{k} {'ok' if res.fail.get(k, 0) == 0 else 'FAIL'}"
                                   for k in ("resp-set-get", "resp-subscribe", "resp-blpop")))

    bucket = f"smokebucket{uuid.uuid4().hex[:6]}"
    s3 = s3_client(a)
    s3.create_bucket(Bucket=bucket)
    ok, origin = s3_small(a, s3, bucket)
    res.record("s3-small", ok, None, origin)
    if a.s3_mib > 0:
        path = os.path.join(os.environ.get("TMPDIR", "/tmp"), f"smoke-s3-{a.s3_mib}mib.bin")
        res.event(f"preparing {a.s3_mib} MiB test file {path}")
        digest = make_file(path, a.s3_mib)
        single_mib = a.s3_mib if a.s3_single_mib is None else min(a.s3_single_mib, a.s3_mib)
        single_path = os.path.join(os.environ.get("TMPDIR", "/tmp"), f"smoke-s3-{single_mib}mib.bin")
        single_digest = make_file(single_path, single_mib)
        s3_large(a, res, bucket, path, digest, single_path, single_digest)
        rest_large(a, res, container, path, digest)
    rest_container(a, session, bucket, False)
    rest_container(a, session, container, False)
    if a.warden and not a.no_breach:
        run_breach(a, res)
    return res


# ------------------------------------------------------------------------------------------------ load mode

def run_load(a):
    res = Results()
    stop = threading.Event()
    container = f"smokeload{uuid.uuid4().hex[:6]}"
    rest_container(a, new_session(a), container, True)
    bucket = f"smokeloadbucket{uuid.uuid4().hex[:6]}"
    s3_client(a).create_bucket(Bucket=bucket)

    def loop(name, fn, pause=0.05):
        while not stop.is_set():
            try:
                fn()
            except Exception as e:
                res.record(name, False, repr(e)[:300])
            time.sleep(pause)

    def rest_fn(session=new_session(a)):
        ok, detail, origin = rest_crud(a, session, container)
        res.record("rest-crud", ok, detail, origin)

    s3c = s3_client(a)

    def s3_fn():
        ok, origin = s3_small(a, s3c, bucket)
        res.record("s3-small", ok, None if ok else "body mismatch", origin)

    def ws_fn():
        ok, detail = asyncio.run(ws_round_trip(a, container, ops=1))
        res.record("ws", ok, detail)

    def mcp_fn():
        ok, detail, origin = mcp_http(a, new_session(a), container)
        res.record("mcp-http", ok, detail, origin)

    # Long-lived TCP clients: they keep one connection, report when it drops, and reconnect.
    def mcp_tcp_loop():
        conn = None
        while not stop.is_set():
            try:
                if conn is None:
                    conn = McpTcp(a.host, a.mcp_tcp_port)
                    conn.initialize(a.cred)
                    res.event("mcp-tcp connected")
                ok, r = conn.write(container)
                res.record("mcp-tcp", ok, None if ok else json.dumps(r)[:200])
            except Exception as e:
                res.record("mcp-tcp-disconnect", False, repr(e)[:200])
                res.event(f"mcp-tcp connection lost ({type(e).__name__}); reconnecting")
                if conn:
                    conn.close()
                conn = None
                time.sleep(0.5)
            time.sleep(0.1)

    def resp_loop():
        c = None
        while not stop.is_set():
            try:
                if c is None:
                    c = resp_client(a, socket_timeout=10, socket_connect_timeout=5, retry_on_timeout=False)
                    laddr = dict(x.split("=", 1) for x in c.execute_command("CLIENT", "INFO").decode().split()
                                 if "=" in x).get("laddr")
                    res.event(f"resp connected (node {laddr})")
                key = f"smoke:load:{uuid.uuid4().hex[:6]}"
                c.set(key, "v")
                res.record("resp-set-get", c.get(key) == b"v", "mismatch")
            except Exception as e:
                res.record("resp-disconnect", False, repr(e)[:200])
                res.event(f"resp connection lost ({type(e).__name__}); reconnecting")
                c = None
                time.sleep(0.5)
            time.sleep(0.1)

    def subscriber_loop():
        while not stop.is_set():
            c = None
            try:
                c = resp_client(a, socket_timeout=None, socket_connect_timeout=5)
                p = c.pubsub()
                p.subscribe("smoke-load-chan")
                res.event("subscriber connected")
                while not stop.is_set():
                    m = p.get_message(timeout=1)
                    if m and m["type"] == "message":
                        res.record("resp-subscribe", True)
            except Exception as e:
                res.record("resp-subscriber-disconnect", False, repr(e)[:200])
                res.event(f"subscriber lost ({type(e).__name__}); resubscribing")
                time.sleep(0.5)
            finally:
                if c:
                    c.close()

    def publisher_loop():
        c = None
        while not stop.is_set():
            try:
                if c is None:
                    c = resp_client(a, socket_timeout=10, socket_connect_timeout=5)
                c.publish("smoke-load-chan", "tick")
            except Exception:
                c = None
                time.sleep(0.5)
            time.sleep(0.5)

    def blpop_loop():
        c = None
        while not stop.is_set():
            try:
                if c is None:
                    c = resp_client(a, socket_timeout=20, socket_connect_timeout=5)
                    p = resp_client(a, socket_timeout=10, socket_connect_timeout=5)
                lst = f"smoke:q:{uuid.uuid4().hex[:6]}"
                threading.Timer(0.3, lambda: p.lpush(lst, "x")).start()
                v = c.blpop([lst], timeout=10)
                res.record("resp-blpop", v == (lst.encode(), b"x"), f"got {v}")
            except Exception as e:
                res.record("resp-blpop-disconnect", False, repr(e)[:200])
                res.event(f"blpop connection lost ({type(e).__name__}); reconnecting")
                c = None
                time.sleep(0.5)

    threads = [threading.Thread(target=loop, args=("rest-crud", rest_fn), daemon=True),
               threading.Thread(target=loop, args=("rest-crud", rest_fn), daemon=True),
               threading.Thread(target=loop, args=("s3-small", s3_fn), daemon=True),
               threading.Thread(target=loop, args=("ws", ws_fn, 0.2), daemon=True),
               threading.Thread(target=loop, args=("mcp-http", mcp_fn, 0.2), daemon=True),
               threading.Thread(target=mcp_tcp_loop, daemon=True),
               threading.Thread(target=resp_loop, daemon=True),
               threading.Thread(target=subscriber_loop, daemon=True),
               threading.Thread(target=publisher_loop, daemon=True),
               threading.Thread(target=blpop_loop, daemon=True)]
    if a.failover:
        threads.append(threading.Thread(target=run_drills, args=(a, res, stop), daemon=True))
    for t in threads:
        t.start()
    end = time.time() + a.seconds
    while time.time() < end:
        time.sleep(10)
        with res.lock:
            line = ", ".join(f"{s} {res.ok.get(s, 0)}/{res.fail.get(s, 0)}" for s in sorted(set(res.ok) | set(res.fail)))
        print(f"  [{time.strftime('%H:%M:%S')}] ok/fail: {line}", flush=True)
    stop.set()
    for t in threads:
        t.join(25)
    try:
        rest_container(a, new_session(a), container, False)
    except Exception:
        pass
    return res


def main():
    a = parse_args()
    if a.mode == "client-list":
        client_list(a)
        return 0
    if a.mode == "breach":
        res = run_breach(a)
    elif a.mode == "smoke":
        res = run_smoke(a)
    else:
        res = run_load(a)
    s = res.summary()
    print(json.dumps(s, indent=2))
    if a.json:
        with open(a.json, "w") as f:
            json.dump(s, f, indent=2)
    return 0 if all(v["fail"] == 0 for v in s["surfaces"].values()) else 1


if __name__ == "__main__":
    sys.exit(main())
