"""What the arms of bench/files.sh share: REST and S3 calls, mounts, and the proof that a measurement went over the wire.

Every path is one way to the files. Only one is connected at a time, because the Linux client sends all NFSv4.1 mounts of one
server through the session it already has, whatever address they name.
"""

import contextlib
import datetime
import hashlib
import hmac
import http.client
import json
import os
import socket
import subprocess
import threading
import time
import urllib.parse

MIB = 1 << 20
STATE = "/run/bench.json"          # names, addresses, and this stack's credentials: stays in the container
RELAY = "127.0.0.2"
MOUNT = "/mnt/bench"

# name: (kind, server). "-tls" goes through tls_relay.py, as every NFS client of Warden does here, so node-tls against
# warden is Warden alone and not the relay.
PATHS = {
    "s3-node": ("s3", "node-a"),
    "nfs-node": ("nfs", "node-a"),
    "nfs-node-tls": ("nfs-tls", "node-a"),
    "smb-node": ("smb", "node-a"),
    "s3-warden": ("s3", "warden"),
    "nfs-warden": ("nfs-tls", "warden"),
    "smb-warden": ("smb", "warden"),
    "knfsd": ("nfs", "knfsd"),
}


class Invalid(Exception):
    """The measurement ran, but did not measure what it says."""


def run(*args, **kwargs):
    done = subprocess.run(args, capture_output=True, text=True, **kwargs)
    if done.returncode != 0:
        raise RuntimeError("%s: %s" % (args[0], (done.stderr or done.stdout).strip()[-600:]))
    return done.stdout


def rest(base, method, path, body=None, headers=None, ok=(200, 201, 204)):
    url = urllib.parse.urlsplit(base)
    connection = http.client.HTTPConnection(url.hostname, url.port, timeout=300)
    try:
        connection.request(method, path, None if body is None else json.dumps(body), {"Content-Type": "application/json", **(headers or {})})
        reply = connection.getresponse()
        data = reply.read()
    finally:
        connection.close()
    if reply.status not in ok:
        raise RuntimeError("%s %s: HTTP %d %s" % (method, path, reply.status, data[:300].decode("utf-8", "replace")))
    return json.loads(data) if data[:1] in (b"{", b"[") else None


# ---- S3 ---------------------------------------------------------------------------------------------------------------

class S3:
    """One S3 connection. Signature Version 4 with UNSIGNED-PAYLOAD when there are keys, anonymous otherwise."""

    def __init__(self, host, access=None, secret=None, region="us-west-1"):
        self.host, self.access, self.secret, self.region = host + ":8001", access, secret, region
        self.connection = http.client.HTTPConnection(host, 8001, timeout=600)
        self.connection.connect()
        self.connection.sock.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)

    def headers(self, method, path):
        headers = {"Host": self.host, "x-amz-content-sha256": "UNSIGNED-PAYLOAD"}
        if not self.access:
            return headers
        now = datetime.datetime.now(datetime.timezone.utc)
        stamp, day = now.strftime("%Y%m%dT%H%M%SZ"), now.strftime("%Y%m%d")
        headers["x-amz-date"] = stamp
        names = "host;x-amz-content-sha256;x-amz-date"
        canonical = "\n".join([method, path, "", "host:" + self.host, "x-amz-content-sha256:UNSIGNED-PAYLOAD", "x-amz-date:" + stamp, "", names, "UNSIGNED-PAYLOAD"])
        scope = "%s/%s/s3/aws4_request" % (day, self.region)
        text = "\n".join(["AWS4-HMAC-SHA256", stamp, scope, hashlib.sha256(canonical.encode()).hexdigest()])
        key = ("AWS4" + self.secret).encode()
        for part in (day, self.region, "s3", "aws4_request"):
            key = hmac.new(key, part.encode(), hashlib.sha256).digest()
        signature = hmac.new(key, text.encode(), hashlib.sha256).hexdigest()
        headers["Authorization"] = "AWS4-HMAC-SHA256 Credential=%s/%s, SignedHeaders=%s, Signature=%s" % (self.access, scope, names, signature)
        return headers

    def request(self, method, path, size=0, chunks=()):
        self.connection.putrequest(method, path, skip_host=True, skip_accept_encoding=True)
        for name, value in self.headers(method, path).items():
            self.connection.putheader(name, value)
        self.connection.putheader("Content-Length", str(size))
        self.connection.endheaders()
        for chunk in chunks:
            self.connection.sock.sendall(chunk)
        reply = self.connection.getresponse()
        if reply.status not in (200, 204):
            raise RuntimeError("S3 %s %s: HTTP %d %s" % (method, path, reply.status, reply.read()[:300].decode("utf-8", "replace")))
        return reply

    def put(self, path, size, chunks):
        self.request("PUT", path, size, chunks).read()

    def close(self):
        self.connection.close()


# ---- the wire --------------------------------------------------------------------------------------------------------

def wire():
    """Bytes and packets of this container's network: everything to a server passes here, and nothing a cache answers does."""
    received = sent = packets = 0
    for line in open("/proc/net/dev"):
        name, _, rest_of_line = line.partition(":")
        if rest_of_line and name.strip() != "lo":
            fields = rest_of_line.split()
            received, sent, packets = received + int(fields[0]), sent + int(fields[8]), packets + int(fields[9])
    return received, sent, packets


def peers():
    """Addresses of the servers with an established connection to a file or S3 port, the kernel's sockets included."""
    found = set()
    for line in open("/proc/net/tcp").read().splitlines()[1:]:
        fields = line.split()
        address, port = fields[2].split(":")
        if fields[3] == "01" and int(port, 16) in (2049, 445, 8001):
            address = socket.inet_ntoa(bytes.fromhex(address)[::-1])
            if not address.startswith("127."):
                found.add(address)
    return found


def rpcs():
    """Calls by operation of the NFS mount, from the kernel's own counters."""
    counts, inside, operations = {}, False, False
    for line in open("/proc/self/mountstats"):
        if line.startswith("device "):
            inside, operations = " mounted on " + MOUNT + " " in line, False
        elif inside and "per-op statistics" in line:
            operations = True
        elif inside and operations and ":" in line:
            name, _, values = line.strip().partition(":")
            values = values.split()
            # The kernel counts an open by filehandle apart.
            name = "OPEN" if name == "OPEN_NOATTR" else name
            counts[name] = counts.get(name, 0) + int(values[0])
    return counts


@contextlib.contextmanager
def measured(row, reads=0, writes=0, calls=0):
    """Times a block, and refuses the time when fewer bytes or packets crossed the network than the work needs."""
    before, before_rpcs = wire(), rpcs()
    start = time.perf_counter()
    yield
    row["Seconds"] = time.perf_counter() - start
    after, after_rpcs = wire(), rpcs()
    row["WireReceived"], row["WireSent"], row["WirePackets"] = (after[i] - before[i] for i in range(3))
    row["Rpcs"] = {name: count - before_rpcs.get(name, 0) for name, count in after_rpcs.items() if count != before_rpcs.get(name, 0)}
    for what, needed, got in (("received", reads, row["WireReceived"]), ("sent", writes, row["WireSent"]), ("packets sent", calls, row["WirePackets"])):
        if got < needed:
            raise Invalid("%s: %d %s on the network, but the work needs %d: a cache answered" % (row.get("Workload", "?"), got, what, needed))


# ---- mounts ----------------------------------------------------------------------------------------------------------

class Path:
    """One way to the files. Use as a context manager: connects, checks where the connection goes, and disconnects."""

    def __init__(self, name, state, options=""):
        self.name, self.options = name, options
        # A path that is not in the table is kind:server, such as nfs:before.
        self.kind, self.server = PATHS.get(name) or name.split(":")
        self.state = state[self.server]
        self.address = socket.gethostbyname(self.server)
        self.relay = None
        self.s3 = None

    def __enter__(self):
        try:
            self.connect()
        except BaseException:
            self.disconnect()
            raise
        return self

    def __exit__(self, *_):
        self.disconnect()

    def connect(self):
        bucket = self.state["container"]
        if self.kind == "s3":
            keys = self.state["account"] if self.server == "warden" else {}
            self.s3 = S3(self.address, keys.get("access"), keys.get("secret"))
            self.root = "/" + bucket
        else:
            os.makedirs(MOUNT, exist_ok=True)
            if os.path.ismount(MOUNT):
                raise RuntimeError(MOUNT + " is still mounted")
            self.mount(bucket)
            self.root = MOUNT
            os.stat(MOUNT)
        found = peers()
        if found != {self.address}:
            raise Invalid("%s: connected to %s and not to %s (%s) alone" % (self.name, sorted(found), self.server, self.address))

    def mount(self, bucket):
        extra = "," + self.options if self.options else ""
        if self.kind == "smb":
            account = self.state["account"]
            # A file and not the command line. Encrypted, as H-F6 asks; closetimeo=0 lets no close wait in the client.
            with open("/run/smb.cred", "w") as f:
                os.chmod("/run/smb.cred", 0o600)
                f.write("username=%s\npassword=%s\n" % (account["access"], account["secret"]))
            run("mount", "-t", "cifs", "//%s/%s" % (self.address, bucket), MOUNT, "-o",
                "credentials=/run/smb.cred,vers=3.1.1,seal,nosharesock,closetimeo=0,uid=0,gid=0" + extra)
            mounted = [line for line in open("/proc/mounts") if " " + MOUNT + " " in line][0]
            if ",seal" not in mounted or "vers=3.1.1" not in mounted:
                raise Invalid("not SMB 3.1.1 with encryption: " + mounted)
            return
        address = self.address
        if self.kind == "nfs-tls":
            command = ["python3", "/bench/tls_relay.py", "--listen", RELAY, "--server", self.address, "--ports", "2049", "--rpcbind-port", "0"]
            if self.server == "warden":
                command += ["--cert", "/run/client.pem", "--key", "/run/client.key"]
            self.relay = subprocess.Popen(command, stderr=open("/run/relay.log", "w"))
            wait(lambda: "listening" in open("/run/relay.log").read(), 20, "the TLS relay")
            address = RELAY
        export = "/" + bucket
        run("mount", "-t", "nfs", "-o", "vers=4.1,proto=tcp,hard,timeo=600" + extra, address + ":" + export, MOUNT, timeout=120)

    def disconnect(self):
        if self.s3:
            self.s3.close()
            self.s3 = None
        if os.path.ismount(MOUNT):
            os.sync()
            run("umount", MOUNT)
        if self.relay:
            self.relay.kill()
            self.relay.wait()
            self.relay = None
        # The kernel closes its connections a moment after umount; the next path must not meet them.
        wait(lambda: not peers(), 30, "the connections of " + self.name + " to close")

    def fresh(self):
        """Disconnect and connect again: the client's page cache and attributes for this mount are gone."""
        self.disconnect()
        self.connect()


def wait(ready, seconds, what):
    end = time.monotonic() + seconds
    while not ready():
        if time.monotonic() > end:
            raise RuntimeError("waited %d s for %s" % (seconds, what))
        time.sleep(0.05)


# ---- data ------------------------------------------------------------------------------------------------------------

class Payload:
    """Bytes that do not compress, the same for every path. Each MiB starts with its number, so a wrong or missing one shows."""

    def __init__(self, mib):
        self.mib, self.size = mib, mib * MIB
        self.pool = [bytearray(os.urandom(MIB)) for _ in range(min(mib, 32))]

    def chunks(self):
        for index in range(self.mib):
            chunk = self.pool[index % len(self.pool)]
            chunk[:8] = index.to_bytes(8, "big")
            yield chunk

    @staticmethod
    def check(index, buffer):
        if int.from_bytes(buffer[:8], "big") != index:
            raise RuntimeError("MiB %d has the wrong content" % index)


def write_whole(path, name, payload):
    """A whole object or file, durable when this returns: S3 answers after its commit, a file is synced and closed."""
    if path.s3:
        path.s3.put(path.root + "/" + name, payload.size, payload.chunks())
        return
    with open(path.root + "/" + name, "wb", buffering=0) as f:
        for chunk in payload.chunks():
            if f.write(chunk) != MIB:
                raise RuntimeError("short write")
        os.fsync(f.fileno())


def read_whole(path, name, mib):
    buffer = memoryview(bytearray(MIB))
    source = path.s3.request("GET", path.root + "/" + name) if path.s3 else open(path.root + "/" + name, "rb", buffering=0)
    with source:
        for index in range(mib):
            filled = 0
            while filled < MIB:
                count = source.readinto(buffer[filled:])
                if not count:
                    raise RuntimeError("%s ended after %d bytes" % (name, index * MIB + filled))
                filled += count
            Payload.check(index, buffer)
        if source.readinto(buffer):
            raise RuntimeError(name + " is longer than it should be")


def remove(path, name):
    if path.s3:
        path.s3.request("DELETE", path.root + "/" + name).read()
    else:
        os.unlink(path.root + "/" + name)


def parallel(count, workers, make, work):
    """work(own, i) for i in range(count), over workers threads that each have their own connection from make()."""
    failures, position, lock = [], iter(range(count)), threading.Lock()

    def loop():
        try:
            own = make()
            while not failures:
                with lock:
                    i = next(position, None)
                if i is None:
                    break
                work(own, i)
            own.close()
        except Exception as ex:  # noqa: BLE001 - reported below
            failures.append(ex)

    threads = [threading.Thread(target=loop) for _ in range(workers)]
    for t in threads:
        t.start()
    for t in threads:
        t.join()
    if failures:
        raise failures[0]
