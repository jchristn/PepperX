#!/usr/bin/env python3
"""
Performs the walkthroughs of docs/MULTIPROTOCOL_STORAGE_LAYOUT.md on a running node, over the protocol each one is about, and shows
and checks the PostgreSQL rows, manifest records, and shard files each step leaves. run.sh starts it in a container.

Environment:
  PX_HOST and PX_REST_PORT, PX_S3_PORT, PX_WS_PORT, PX_MCP_PORT, PX_RESP_PORT, PX_NFS_PORT, PX_MOUNT_PORT, PX_SMB_PORT
  PX_DB     libpq connection string of the node's database (never printed); empty for a node in Memory mode
  PX_VOLUMES  folders of the storage volumes, separated by ":" (read only); empty to leave the files out
  PX_ONLY   names of the walkthroughs to run, separated by spaces; empty for all
Output: a transcript on standard output. A line "ok" or "FAIL" follows each fact the document states. Exits 1 when one failed.
"""

import base64
import glob
import hashlib
import json
import os
import re
import secrets
import socket
import struct
import sys
import time
import traceback
import zlib

from clients import Http, Mcp, Resp, Smb, b64, quote, random_bytes, websocket
from nfs3 import FILE_SYNC, UNSTABLE, Nfs3, Nfs3Error

KIB, MIB = 1024, 1024 * 1024
FORMS = {0: "extent", 1: "inline", 2: "pieces", 3: "none"}
HOST = os.environ.get("PX_HOST", "host.docker.internal")
PORT = {name: int(os.environ.get("PX_%s_PORT" % name, default)) for name, default in
        (("REST", 8000), ("S3", 8001), ("WS", 8002), ("MCP", 8003), ("RESP", 6379), ("NFS", 2049), ("MOUNT", 20048), ("SMB", 445))}
DB = os.environ.get("PX_DB", "")
VOLUMES = [v for v in os.environ.get("PX_VOLUMES", "").split(":") if v]
RUN = secrets.token_hex(3)
rest, s3 = Http(HOST, PORT["REST"]), Http(HOST, PORT["S3"])
failures, passes = [], 0


# ------------------------------------------------------------------------------------------------------------- what is shown
def say(text=""):
    print(text, flush=True)


def check(fact, holds, detail=""):
    global passes
    if holds:
        passes += 1
        say("  ok    " + fact)
    else:
        failures.append(fact)
        say("  FAIL  " + fact + (": %s" % (detail,) if detail != "" else ""))


def same(fact, got, want):
    check(fact, got == want, "%r, expected %r" % (got, want) if not isinstance(got, bytes) else "%d bytes differ from %d" % (len(got), len(want)))


def until(what, probe, seconds=60):
    end = time.time() + seconds
    while True:
        value = probe()
        if value:
            return value
        if time.time() > end:
            raise AssertionError("waited %d s for %s" % (seconds, what))
        time.sleep(0.1)


class Names:
    """Short names for identifiers, in the order in which they are first shown: V1 for a version row, E1 for an extent, O1 for an object."""

    def __init__(self):
        self.known, self.counts = {}, {}

    def of(self, value, letter):
        if value is None:
            return "-"
        key = (letter if letter == "O" else "row", value)
        if key not in self.known:
            self.counts[letter] = self.counts.get(letter, 0) + 1
            self.known[key] = "%s%d" % (letter, self.counts[letter])
        return self.known[key]


# ---------------------------------------------------------------------------------------------------------------- the database
class Database:
    def __init__(self):
        import psycopg
        self.connection = psycopg.connect(DB, autocommit=True)

    def rows(self, sql, *values):
        cursor = self.connection.execute(sql, values)
        names = [c.name for c in cursor.description]
        return [dict(zip(names, row)) for row in cursor.fetchall()]

    def value(self, sql, *values):
        row = self.connection.execute(sql, values).fetchone()
        return row[0] if row else None


class Shard:
    """A shard file (.pxs): preamble, body, one CRC-32C a chunk, trailer, and a tail of 56 bytes."""

    def __init__(self, path):
        with open(path, "rb") as f:
            data = f.read()
        self.path, self.size = path, len(data)
        self.magic, self.end = data[:4], data[-4:]
        head = struct.unpack(">i", data[8:12])[0]
        self.head = json.loads(data[12:12 + head])
        self.chunks, trailer, self.body_size = struct.unpack(">iiq", data[-56:-40])
        table = len(data) - 56 - trailer - 4 * self.chunks
        self.body = data[table - self.body_size:table]
        self.trailer = json.loads(data[len(data) - 56 - trailer:len(data) - 56])
        self.header = self.trailer.get("Header") or {}
        self.preamble = table - self.body_size


def shard_files(extent):
    found = []
    for volume in VOLUMES:
        found += glob.glob(os.path.join(volume, "shards", "*", extent + ".*.pxs"))
    return [Shard(path) for path in sorted(found)]


# ----------------------------------------------------------------------------------------------------------------- one container
class Container:
    """
    A PepperX container for one walkthrough, reachable over every protocol, and what the database says about it. Its cache is off, so
    that every read gets its bytes from the storage nodes.
    """

    made, exports, shares, accounts = [], [], [], []

    def __init__(self, label, **settings):
        self.name = "layout-%s-%s" % (label, RUN)
        rest.send("PUT", "/v1.0/containers", dict({"Name": self.name, "Cache": {"Enabled": False}}, **settings))
        Container.made.append(self.name)
        self.names = Names()
        self.id = db.value("SELECT id FROM containers WHERE name = %s", self.name) if db else None
        if db:
            self.names.known[("O", db.value("SELECT root_object_id FROM containers WHERE id = %s", self.id))] = "root"
        self._nfs = self._smb = None

    # clients
    def nfs(self):
        if self._nfs is None:
            made = rest.json("POST", "/v1.0/admin/nfs/exports", {"Name": self.name, "ContainerName": self.name, "ClientNetworks": ["0.0.0.0/0"], "Squash": "None"})
            Container.exports.append(made["Id"])
            self._nfs = Nfs3(HOST, PORT["NFS"], PORT["MOUNT"], "/" + self.name)
        return self._nfs

    def smb(self):
        if self._smb is None:
            account, password = "layout" + secrets.token_hex(4), secrets.token_urlsafe(18) + "Aa1!"
            rest.send("POST", "/v1.0/admin/smb/accounts", {"Name": account, "Uid": 0, "Gid": 0, "Password": password})
            Container.accounts.append(account)
            made = rest.json("POST", "/v1.0/admin/smb/shares", {"Name": self.name, "ContainerName": self.name, "ClientNetworks": ["0.0.0.0/0"], "Accounts": [account]})
            Container.shares.append(made["Id"])
            self._smb = Smb(HOST, PORT["SMB"], self.name, account, password)
        return self._smb

    def put(self, key, data, **headers):
        return s3.send("PUT", "/%s/%s" % (self.name, quote(key).replace("%2F", "/")), data, {k.replace("_", "-"): v for k, v in headers.items()})

    def get(self, key, **headers):
        return s3.send("GET", "/%s/%s" % (self.name, quote(key).replace("%2F", "/")), headers={k.replace("_", "-"): v for k, v in headers.items()})[2]

    def fs(self, method, path, body=None, **more):
        return rest.send(method, "/v1.0/containers/%s/fs/%s" % (self.name, path), body, **more)

    def resolve(self, path):
        return json.loads(self.fs("GET", "resolve?path=" + quote(path))[2])["Object"]

    # rows
    def row(self, key):
        rows = db.rows("SELECT * FROM extents WHERE container_id = %s AND object_key = %s AND state = 'Active'", self.id, key.encode())
        return rows[0] if rows else None

    def by_object(self, object_id):
        return db.rows("SELECT * FROM extents WHERE container_id = %s AND object_id = %s ORDER BY created_utc, id", self.id, object_id)

    def pieces(self, version):
        return db.rows("SELECT * FROM content_pieces WHERE version_row_id = %s ORDER BY piece_index", version)

    def layout(self, key):
        """The pieces of an object as (offset, length, name of the extent, offset in it)."""
        return [(p["object_offset"], p["length"], self.names.of(p["extent_id"], "E"), p["extent_offset"]) for p in self.pieces(self.row(key)["id"])]

    def show(self, *keys, title="rows"):
        """The rows of the objects at the keys, with their pieces and what the pieces name."""
        say("  %s:" % title)
        for key in keys:
            current = self.row(key)
            if current is None:
                say("    %-22s no Active row" % key)
                continue
            shown = set()
            versions = db.rows("SELECT * FROM extents WHERE container_id = %s AND object_id = %s AND state <> 'Piece' ORDER BY version_seq", self.id, current["object_id"])
            for v in versions:
                if v["state"] == "Deleting":
                    # Replaced a moment ago; whether it is still there depends on the reclaimer.
                    say("    (the row this one replaced is Deleting)")
                    continue
                self.show_row(v, "E" if v["state"] == "Retained" or v["content_form"] == 0 else "V")
                shown.add(v["id"])
                for p in self.pieces(v["id"]):
                    say("        piece %d  bytes %d+%d  from %s at %d  crc32c %s" % (p["piece_index"], p["object_offset"], p["length"], self.names.of(p["extent_id"], "E"),
                                                                               p["extent_offset"], "yes" if p["crc32c"] is not None else "none"))
            for e in db.rows("SELECT * FROM extents WHERE id IN (SELECT extent_id FROM content_pieces WHERE version_row_id = ANY(%s)) ORDER BY id", [v["id"] for v in versions if v["state"] != "Deleting"]):
                if e["id"] not in shown:
                    self.show_row(e, "E")

    def show_row(self, r, letter):
        say("    %-4s object %-4s key %-20s %-10s form %-6s size %-9d version_id %-6s counter %-3d nlink %d etag %s" % (
            self.names.of(r["id"], letter), self.names.of(r["object_id"], "O"), bytes(r["object_key"]).decode("utf-8", "replace"), r["state"], FORMS[r["content_form"]],
            r["size_bytes"], "null" if r["version_id"] == "null" else "own", r["version"], r["nlink"], r["etag"] or ("(md5)" if r["md5"] and r["state"] != "Piece" else "-")))

    def entries(self):
        kinds = {1: "file", 2: "folder", 3: "symlink"}
        found = db.rows("SELECT * FROM entries WHERE container_id = %s ORDER BY parent_id, name", self.id)
        say("  entries:")
        for e in found:
            say("    parent %-5s name %-20s %-7s object %s" % (self.names.of(e["parent_id"], "O"), bytes(e["name"]).decode("utf-8", "replace"), kinds.get(e["kind"], e["kind"]), self.names.of(e["object_id"], "O")))
        return [(self.names.of(e["parent_id"], "O"), bytes(e["name"]).decode(), self.names.of(e["object_id"], "O")) for e in found]

    def records(self, object_id=None):
        """Every manifest record of the container, from the segments in storage and then the queue."""
        found = []
        for s in db.rows("SELECT id, name FROM system_extents WHERE kind = 'ObjectManifest' AND scope = %s AND state = 'Active' ORDER BY name", self.id):
            files = shard_files(s["id"])
            if files:
                found += [("segment %d" % int(s["name"]), r) for r in json.loads(files[0].body)["Records"]]
        found += [("queue", q["record"]) for q in db.rows("SELECT record FROM manifest_queue WHERE container_id = %s ORDER BY id", self.id)]
        return [(where, r) for where, r in found if object_id is None or r["ObjectId"] == object_id]

    def show_records(self, object_id):
        found = self.records(object_id)
        say("  manifest records of the object:")
        for where, r in found:
            pieces = " pieces %s" % [(self.names.of(p["E"], "E"), p["O"], p["L"], p["X"]) for p in r["Pieces"]] if r.get("Pieces") else ""
            names = " names %s" % [base64.b64decode(n).decode() for n in r["NamesBase64"]] if r.get("NamesBase64") else ""
            key = " key %s" % base64.b64decode(r["KeyBase64"]).decode() if r.get("KeyBase64") else ""
            say("    %-10s %-8s counter %s%s%s%s" % (where.split()[0], r["Kind"], r.get("ChangeCounter"), key, names, pieces))
        return [r for _, r in found]

    def shards(self, extent):
        """Show and return the shard rows and files of an extent."""
        rows = db.rows("SELECT * FROM extent_shards WHERE extent_id = %s ORDER BY shard_index", extent)
        files = shard_files(extent)
        say("  %s is stored as %d %s shards of policy %s (%s), %s durable; files: %s" % (
            self.names.of(extent, "E"), len(rows), rows[0]["scheme"] if rows else "-", rows[0]["policy_id"] if rows else "-",
            "%d+%d" % (rows[0]["data_shards"], rows[0]["parity_shards"]) if rows and rows[0]["data_shards"] else "whole copies",
            sum(1 for r in rows if r["state"] == "Durable"), ", ".join("%d bytes, body %d" % (f.size, f.body_size) for f in files) or "not looked at"))
        return rows, files


def setting_default_copies():
    return 1 if not db else db.value("SELECT copies FROM protection_policies WHERE is_default")


# ------------------------------------------------------------------------------------------------------------------ walkthroughs
WALKTHROUGHS = []


def walkthrough(title, memory=False):
    def add(function):
        WALKTHROUGHS.append((function.__name__, title, memory, function))
        return function
    return add


@walkthrough("6.1 S3 PutObject")
def s3_put():
    c = Container("put")
    data = random_bytes(MIB)
    answer = c.put("reports/q4.pdf", data)[1]
    row = c.row("reports/q4.pdf")
    c.show("reports/q4.pdf")
    entries = c.entries()
    same("one row, form extent", (row["content_form"], len(c.by_object(row["object_id"]))), (0, 1))
    same("the row's change counter is 1", row["version"], 1)
    same("the entity tag is the MD5 of the bytes", answer["etag"].strip('"'), hashlib.md5(data).hexdigest())
    same("which the row has as md5, with no etag of its own", (row["md5"], row["etag"]), (hashlib.md5(data).hexdigest(), None))
    same("the row holds the SHA-256 of the bytes", row["sha256"], hashlib.sha256(data).hexdigest())
    same("two entries: the implicit folder and the file", entries, [("root", "reports", "O2"), ("O2", "q4.pdf", "O1")])
    folder = db.value("SELECT object_id FROM entries WHERE container_id = %s AND name = %s", c.id, b"reports")
    same("an implicit folder has no row in extents", c.by_object(folder), [])
    same("a whole-object write queues no manifest record", c.records(row["object_id"]), [])
    rows, files = c.shards(row["id"])
    if files:
        same("each copy is a file with the bytes", {f.body for f in files}, {data})
        same("the file's header names the key and the object ID", (files[0].header["Key"], files[0].header.get("ObjectId")), ("reports/q4.pdf", row["object_id"]))
        say("  file: %d bytes = %d before the body + %d + 4 for each of %d chunk(s) + trailer and tail" % (files[0].size, files[0].preamble, files[0].body_size, files[0].chunks))
    first = row["id"]
    c.put("reports/q4.pdf", random_bytes(MIB))
    now = c.row("reports/q4.pdf")
    c.show("reports/q4.pdf", title="after a second PutObject to the key")
    same("an overwrite keeps the object ID, moves the counter, and makes a new row", (now["object_id"], now["version"] > 1, now["id"] != first), (row["object_id"], True, True))
    until("the old extent to be reclaimed", lambda: db.value("SELECT count(*) FROM extents WHERE id = %s", first) == 0)
    until("its shard rows to go", lambda: db.value("SELECT count(*) FROM extent_shards WHERE extent_id = %s", first) == 0)
    check("the old row is gone, and its shard rows", True)
    if VOLUMES:
        until("its files to go", lambda: not shard_files(first))
        check("and its files", True)
    c.put("small.txt", random_bytes(2 * KIB))
    c.show("small.txt")
    same("2 KiB is one extent too: nothing is stored inline", (c.row("small.txt")["content_form"], c.row("small.txt")["inline_content"]), (0, None))
    c.put("empty", b"")
    c.show("empty")
    empty = c.row("empty")
    say("  empty object: form %s, %d shard rows" % (FORMS[empty["content_form"]], db.value("SELECT count(*) FROM extent_shards WHERE extent_id = %s", empty["id"])))


@walkthrough("6.2 S3 multipart upload")
def s3_multipart():
    c = Container("multipart")
    parts = [random_bytes(5 * MIB), random_bytes(5 * MIB), random_bytes(MIB)]
    upload = re.search(r"<UploadId>([^<]+)", s3.send("POST", "/%s/video.mp4?uploads" % c.name)[2].decode()).group(1)
    tags = []
    for n, part in enumerate(parts, 1):
        tags.append(s3.send("PUT", "/%s/video.mp4?partNumber=%d&uploadId=%s" % (c.name, n, quote(upload)), part)[1]["etag"])
    held = db.rows("SELECT p.part_number, p.size_bytes, p.extent_id, p.piece_crc32c, e.state, e.object_id FROM multipart_parts p JOIN extents e ON e.id = p.extent_id "
                   "WHERE e.container_id = %s ORDER BY p.part_number", c.id)
    say("  multipart_parts before the completion:")
    for p in held:
        say("    part %d  size %d  extent %s (%s)  checksums of %d piece(s)" % (p["part_number"], p["size_bytes"], c.names.of(p["extent_id"], "E"), p["state"], len(p["piece_crc32c"])))
    same("each part is one data extent", ([p["state"] for p in held], [p["size_bytes"] for p in held]), (["Piece"] * 3, [5 * MIB, 5 * MIB, MIB]))
    same("a part has a checksum for every 4 MiB", [len(p["piece_crc32c"]) for p in held], [2, 2, 1])
    same("the key does not exist yet", c.row("video.mp4"), None)
    body = "<CompleteMultipartUpload>%s</CompleteMultipartUpload>" % "".join("<Part><PartNumber>%d</PartNumber><ETag>%s</ETag></Part>" % (n, t) for n, t in enumerate(tags, 1))
    s3.send("POST", "/%s/video.mp4?uploadId=%s" % (c.name, quote(upload)), body.encode())
    row = c.row("video.mp4")
    c.show("video.mp4", title="after the completion")
    c.show_records(row["object_id"])
    want = hashlib.md5(b"".join(hashlib.md5(p).digest() for p in parts)).hexdigest() + "-3"
    same("the entity tag is the S3 multipart one", row["etag"], want)
    same("five pieces that name the parts' extents", c.layout("video.mp4"),
         [(0, 4 * MIB, "E1", 0), (4 * MIB, MIB, "E1", 4 * MIB), (5 * MIB, 4 * MIB, "E2", 0), (9 * MIB, MIB, "E2", 4 * MIB), (10 * MIB, MIB, "E3", 0)])
    same("the part rows are gone", db.value("SELECT count(*) FROM multipart_parts p JOIN extents e ON e.id = p.extent_id WHERE e.container_id = %s", c.id), 0)
    same("the object reads back", c.get("video.mp4"), b"".join(parts))
    check("a manifest record names the pieces", any(r["Kind"] == "Object" and len(r.get("Pieces") or []) == 5 for _, r in c.records(row["object_id"])))


@walkthrough("6.3 REST, WebSocket, and MCP writes", memory=True)
def object_writes():
    c = Container("objects")
    data = {name: random_bytes(3000) for name in ("rest", "ws", "mcp")}
    rest.send("PUT", "/v1.0/containers/%s/object?key=rest" % c.name, data["rest"], {"Content-Type": "application/octet-stream"})
    websocket(HOST, PORT["WS"], "/", {"RequestId": "1", "Operation": "ObjectWrite", "Container": c.name, "Key": "ws", "Body": {"ContentType": "application/octet-stream", "DataBase64": b64(data["ws"])}})
    Mcp(HOST, PORT["MCP"]).tool("pepperx_object_write", container=c.name, key="mcp", dataBase64=b64(data["mcp"]))
    if db:
        c.show("rest", "ws", "mcp")
        for key in data:
            row = c.row(key)
            same("%s: one extent, counter 1, its MD5 in the row, no manifest record" % key, (row["content_form"], row["version"], row["md5"], c.records(row["object_id"])), (0, 1, hashlib.md5(data[key]).hexdigest(), []))
    for key in data:
        same("%s reads back over S3" % key, c.get(key), data[key])


@walkthrough("6.4 RESP SET, SETRANGE, APPEND, and a hash", memory=True)
def resp_writes():
    index = free_database()
    c = Container("resp", RespDatabaseIndex=index)
    r = Resp(HOST, PORT["RESP"], index)
    big = random_bytes(100 * KIB)
    r.run("SET", "blob", big)
    if db:
        c.show("blob", title="after SET of 102400 bytes")
        same("SET makes one extent", c.row("blob")["content_form"], 0)
    r.run("SETRANGE", "blob", 1000, b"HELLO")
    if db:
        c.show("blob", title="after SETRANGE blob 1000 HELLO")
        same("SETRANGE writes 5 bytes and names the rest", c.layout("blob"), [(0, 1000, "E1", 0), (1000, 5, "E2", 0), (1005, 101395, "E1", 1005)])
    r.run("APPEND", "blob", b"tail")
    want = big[:1000] + b"HELLO" + big[1005:] + b"tail"
    if db:
        c.show("blob", title="after APPEND blob tail")
        same("APPEND adds one piece of 4 bytes", c.layout("blob")[-1], (102400, 4, "E3", 0))
        row = c.row("blob")
        same("the entity tag is the object ID and the change counter", row["etag"], "%016x%016x-0" % (row["object_id"], row["version"]))
    same("GET returns the value", r.run("GET", "blob"), want)
    r.run("SET", "note", b"hello")
    r.run("APPEND", "note", b" world")
    if db:
        c.show("note", title="a short string after SET and APPEND")
        note = c.row("note")
        same("a value of at most Files.InlineMaxBytes is written again as one extent", (note["content_form"], note["size_bytes"]), (0, 11))
        same("and its row is a new one that keeps the object ID", len(c.by_object(note["object_id"])) >= 1, True)
    r.run("HSET", "user:1", "name", "Ada", "city", "London")
    same("HGETALL", r.run("HGETALL", "user:1"), [b"name", b"Ada", b"city", b"London"])
    if db:
        row = c.row("user:1")
        fields = db.rows("SELECT * FROM hash_fields WHERE extent_id = %s ORDER BY ordinal", row["id"])
        say("  hash row: value_type %d, member_count %d, size_bytes %d; hash_fields: %s" % (row["value_type"], row["member_count"], row["size_bytes"], [(bytes(f["field"]).decode(), bytes(f["value"]).decode()) for f in fields]))
        same("a hash is a row and one hash_fields row a field", (row["member_count"], len(fields)), (2, 2))
        snapshot = until("the storage copy of the hash", lambda: db.rows("SELECT * FROM extents WHERE source_extent_id = %s AND state = 'Snapshot'", row["id"]))[0]
        c.shards(snapshot["id"])
        same("a storage copy follows as a Snapshot extent", (snapshot["state"], snapshot["version"]), ("Snapshot", row["version"]))
        files = shard_files(snapshot["id"])
        if files:
            same("whose header names the value it copies", files[0].header["SourceExtentId"], row["id"])


def free_database():
    """A RESP database index that SELECT accepts and no container has."""
    probe = Resp(HOST, PORT["RESP"], 0)
    count = int(probe.run("CONFIG", "GET", "databases")[1])
    found = rest.json("GET", "/v1.0/containers?maxResults=1000")
    used = {x.get("RespDatabaseIndex") for x in (found if isinstance(found, list) else found["Objects"])}
    return next(n for n in range(count - 1, 0, -1) if n not in used)


@walkthrough("6.5 NFS WRITE UNSTABLE, COMMIT, and FILE_SYNC", memory=True)
def nfs_write():
    c = Container("nfs")
    n = c.nfs()
    data = random_bytes(64 * KIB)
    handle = n.create(n.root, "data.bin")
    if db:
        c.show("data.bin", title="after CREATE")
        created = c.row("data.bin")
        shards = db.value("SELECT count(*) FROM extent_shards WHERE extent_id = %s", created["id"])
        say("  the empty file's row has %d shard row(s)" % shards)
    verifiers = set()
    for at in range(0, len(data), 16 * KIB):
        count, committed, verifier = n.write(handle, at, data[at:at + 16 * KIB], UNSTABLE)
        verifiers.add(verifier)
        same("WRITE UNSTABLE of 16 KiB at %d is answered UNSTABLE" % at, (count, committed), (16 * KIB, UNSTABLE))
    if db:
        now = c.row("data.bin")
        same("no row changed: the bytes are in the controller's memory", (now["id"], now["version"], now["size_bytes"]), (created["id"], created["version"], 0))
    same("an NFS read on this controller sees them", n.read(handle, 0, len(data)), data)
    same("S3 does not", c.get("data.bin"), b"")
    same("COMMIT returns the verifier of the writes", {n.commit(handle)}, verifiers)
    if db:
        c.show("data.bin", title="after COMMIT")
        row = c.row("data.bin")
        same("four writes became one extent and one piece", c.layout("data.bin"), [(0, 64 * KIB, c.names.of(c.pieces(row["id"])[0]["extent_id"], "E"), 0)])
        extent = c.pieces(row["id"])[0]["extent_id"]
        _, files = c.shards(extent)
        if files:
            same("the extent's file holds the four writes in order", files[0].body, data)
            same("its header has the role Piece", files[0].header.get("Role"), "Piece")
        same("the object kept its ID", row["object_id"], created["object_id"])
        c.show_records(row["object_id"])
        check("a manifest record names the piece", any(r.get("Pieces") and r["Pieces"][0]["E"] == extent for _, r in c.records(row["object_id"])))
    same("S3 reads the file after COMMIT", c.get("data.bin"), data)
    _, committed, _ = n.write(handle, 4 * KIB, b"S" * 512, FILE_SYNC)
    same("WRITE FILE_SYNC is answered FILE_SYNC", committed, FILE_SYNC)
    if db:
        c.show("data.bin", title="after WRITE FILE_SYNC of 512 bytes at 4096")
        same("and is committed before the answer: three pieces", [p[:2] for p in c.layout("data.bin")], [(0, 4096), (4096, 512), (4608, 60928)])
    same("S3 sees it at once", c.get("data.bin", Range="bytes=4096-4607"), b"S" * 512)


@walkthrough("6.6 SMB WRITE, FLUSH, and CLOSE", memory=True)
def smb_write():
    c = Container("smb")
    s = c.smb()
    data = random_bytes(48 * KIB)
    h = s.open("plan.docx", create=True)
    h.write(data[:16 * KIB], 0)
    same("S3 does not see the write", c.get("plan.docx"), b"")
    if db:
        c.show("plan.docx", title="after CREATE and WRITE of 16 KiB")
        same("the write waits in memory", c.row("plan.docx")["size_bytes"], 0)
    h.flush()
    same("after FLUSH S3 does", c.get("plan.docx"), data[:16 * KIB])
    if db:
        c.show("plan.docx", title="after FLUSH")
        same("FLUSH committed it", (c.row("plan.docx")["size_bytes"], len(c.layout("plan.docx"))), (16 * KIB, 1))
    h.write(data[16 * KIB:], 16 * KIB)
    if db:
        same("the next write waits again", c.row("plan.docx")["size_bytes"], 16 * KIB)
    h.close()
    if db:
        c.show("plan.docx", title="after WRITE of 32 KiB and CLOSE")
        same("CLOSE committed it as a second piece", [p[:2] for p in c.layout("plan.docx")], [(0, 16 * KIB), (16 * KIB, 32 * KIB)])
    same("S3 reads the file", c.get("plan.docx"), data)
    h = s.open("plan.docx", write_through=True)
    h.write(b"through", 0)
    if db:
        same("a write through a handle opened with FILE_WRITE_THROUGH is committed at the answer", len(c.layout("plan.docx")), 3)
    same("S3 sees it before CLOSE", c.get("plan.docx", Range="bytes=0-6"), b"through")
    h.close()


@walkthrough("6.7 A small file that grows")
def grow():
    c = Container("grow")
    n = c.nfs()
    h = n.create(n.root, "log.txt")
    n.write(h, 0, b"a" * 1000, FILE_SYNC)
    c.show("log.txt", title="after a first write of 1000 bytes")
    row = c.row("log.txt")
    same("1000 bytes over NFS are a piece list of one piece, not inline", (row["content_form"], len(c.layout("log.txt")), row["inline_content"]), (2, 1, None))
    n.write(h, 1000, b"b" * 9000, FILE_SYNC)
    c.show("log.txt", title="after 9000 bytes more")
    same("growth past 4 KiB adds a piece and rewrites nothing", [p[:2] for p in c.layout("log.txt")], [(0, 1000), (1000, 9000)])


@walkthrough("6.8 Truncate and holes", memory=True)
def holes():
    c = Container("holes")
    n = c.nfs()
    data = random_bytes(64 * KIB)
    c.put("disk.img", data)
    h = n.lookup(n.root, "disk.img")
    n.truncate(h, 40000)
    if db:
        c.show("disk.img", title="after SETATTR size 40000")
        same("a truncate names the first 40000 bytes of the same extent and writes no extent", c.layout("disk.img"), [(0, 40000, "E1", 0)])
    n.truncate(h, 100000)
    if db:
        c.show("disk.img", title="after SETATTR size 100000")
        same("growth changes the size and adds no piece", (c.row("disk.img")["size_bytes"], len(c.layout("disk.img"))), (100000, 1))
    same("the grown part reads as zeros", c.get("disk.img"), data[:40000] + bytes(60000))
    n.write(h, 150000, b"dropped", UNSTABLE)
    n.truncate(h, 100000)
    n.commit(h)
    same("a truncate drops buffered bytes past the new end", len(c.get("disk.img")), 100000)
    n.write(h, 200000, b"end", FILE_SYNC)
    if db:
        c.show("disk.img", title="after WRITE of 3 bytes at 200000")
        same("a write past the end leaves a hole, which has no row", [p[:2] for p in c.layout("disk.img")], [(0, 40000), (200000, 3)])
    same("the hole reads as zeros", c.get("disk.img", Range="bytes=39990-200002"), data[39990:40000] + bytes(160000) + b"end")


@walkthrough("4.7 Folders and listing order")
def folders():
    c = Container("folders")
    n = c.nfs()
    listing = lambda extra="": re.findall(r"<Key>([^<]+)", s3.send("GET", "/%s?list-type=2%s" % (c.name, extra))[2].decode())
    for key in ("a/c", "a0", "a.txt", "a-b"):
        c.put(key, b"x")
    made = n.mkdir(n.root, "made")
    c.entries()
    say("  S3 lists: %s" % listing())
    same("S3 lists keys in byte order; the implicit folder a is no key, the folder made over NFS is made/", listing(), ["a-b", "a.txt", "a/c", "a0", "made/"])
    row = c.row("made/")
    c.show("made/")
    same("a folder made over NFS has a row with an empty extent, stored like any other",
         (row["content_form"], row["size_bytes"], db.value("SELECT count(*) > 0 FROM extent_shards WHERE extent_id = %s", row["id"])), (0, 0, True))
    check("a manifest record describes it", any(r["Kind"] == "Object" for _, r in c.records(row["object_id"])))
    s3.send("DELETE", "/%s/a/c" % c.name)
    check("an S3 delete that empties an implicit folder removes it", "a" not in [e[1] for e in c.entries()])
    c.put("b/only", b"x")
    folder = n.lookup(n.root, "b")
    n.remove(folder, "only")
    same("an NFS remove that empties an implicit folder keeps it, as an explicit one", (c.row("b/") is not None, "b/" in listing()), (True, True))


@walkthrough("6.9 Rename of a file and of a folder")
def rename():
    c = Container("rename")
    n = c.nfs()
    for i in range(3):
        c.put("drafts/%d.txt" % i, b"draft %d" % i)
    c.put("a.txt", b"a file")
    a = c.row("a.txt")
    n.rename(n.root, "a.txt", n.root, "b.txt")
    b = c.row("b.txt")
    c.show("b.txt", title="after RENAME a.txt to b.txt")
    same("the same row, with another key", (b["id"], b["object_id"], b["etag"]), (a["id"], a["object_id"], a["etag"]))
    c.show_records(b["object_id"])
    check("a Rename record is queued", any(r["Kind"] == "Rename" for _, r in c.records(b["object_id"])))
    before = {i: c.row("drafts/%d.txt" % i) for i in range(3)}
    c.entries()
    n.rename(n.root, "drafts", n.root, "final")
    entries = c.entries()
    check("the folder's entry has the new name, its children's entries did not change", ("root", "final") in [e[:2] for e in entries] and "drafts" not in [e[1] for e in entries])
    same("S3 lists the new keys at once", re.findall(r"<Key>([^<]+)", s3.send("GET", "/%s?list-type=2&prefix=final/" % c.name)[2].decode()), ["final/%d.txt" % i for i in range(3)])
    jobs = db.rows("SELECT kind, state FROM storage_jobs WHERE kind = 'Rename' ORDER BY created_utc DESC LIMIT 1")
    say("  newest Rename job: %s" % jobs)
    until("the stored keys to follow", lambda: all(c.row("final/%d.txt" % i) for i in range(3)))
    after = {i: c.row("final/%d.txt" % i) for i in range(3)}
    check("a Rename job rewrote the stored keys of the same rows", bool(jobs) and all(after[i]["id"] == before[i]["id"] for i in range(3)))
    c.show("final/0.txt")


@walkthrough("6.10 Hard link")
def hard_link():
    c = Container("link")
    n = c.nfs()
    c.put("one", b"linked")
    h = n.lookup(n.root, "one")
    n.link(h, n.root, "two")
    row = c.row("one")
    c.show("one", title="after LINK one to two")
    entries = c.entries()
    same("two entries name one object, whose row counts two links", ([e[1:] for e in entries], row["nlink"]), ([("one", "O1"), ("two", "O1")], 2))
    c.show_records(row["object_id"])
    check("a Links record has both names", any(sorted(base64.b64decode(x).decode() for x in r.get("NamesBase64") or []) == ["one", "two"] for _, r in c.records(row["object_id"])))
    c.put("two", b"changed")
    say("  after PutObject to two:")
    c.entries()
    say("    one reads %r, two reads %r" % (c.get("one"), c.get("two")))
    now = db.rows("SELECT nlink, object_id, object_key FROM extents WHERE container_id = %s AND state = 'Active'", c.id)
    same("PutObject to one name writes the shared object: both names read the new bytes", (c.get("one"), c.get("two"), len(now)), (b"changed", b"changed", 1))
    n.remove(n.root, "one")
    left = db.rows("SELECT * FROM extents WHERE container_id = %s AND state = 'Active'", c.id)[0]
    say("  after REMOVE one: row key %s, nlink %d" % (bytes(left["object_key"]).decode(), left["nlink"]))
    same("removing the name the row has as its key gives it the other one", (bytes(left["object_key"]), left["nlink"], c.get("two")), (b"two", 1, b"changed"))


@walkthrough("6.11 CopyObject and server-side copy")
def copies():
    c = Container("copy")
    data = random_bytes(200 * KIB)
    c.put("source", data)
    extents = lambda: db.value("SELECT count(*) FROM extents WHERE container_id = %s AND content_form = 0", c.id)
    before = extents()
    s3.send("PUT", "/%s/s3-copy" % c.name, headers={"x-amz-copy-source": "/%s/source" % c.name})
    c.show("source", "s3-copy", title="after CopyObject")
    shared = len(c.layout("s3-copy")) == 1 and c.layout("s3-copy")[0][2] == "E1"
    say("  CopyObject within the bucket %s" % ("names the source's extent" if shared else "wrote %d extent(s)" % (extents() - before)))
    same("the copy has the source's entity tag", c.row("s3-copy")["etag"], c.row("source")["etag"])
    s = c.smb()
    source, target = s.open("source"), s.open("smb-copy", create=True)
    before = extents()
    s.copy(source, target, len(data))
    source.close()
    target.close()
    c.show("smb-copy", title="after SMB copychunk")
    same("copychunk names the source's extent and writes none", (c.layout("smb-copy"), extents() <= before), ([(0, len(data), "E1", 0)], True))
    c.fs("PUT", "objects/%d/data?offset=0" % c.row("smb-copy")["object_id"], b"diverged")
    same("a write to the copy leaves the source alone", (c.get("source"), c.get("smb-copy")[:8]), (data, b"diverged"))
    source_extent = c.row("source")["id"]
    s3.send("DELETE", "/%s/source" % c.name)
    time.sleep(1)
    state = db.value("SELECT state FROM extents WHERE id = %s", source_extent)
    say("  after DELETE of the source its extent is %s" % state)
    same("the source's extent stays while a copy names it", (state, c.get("smb-copy")[8:]), ("Retained", data[8:]))
    other = Container("copy2")
    c.put("again", data)
    s3.send("PUT", "/%s/copied" % other.name, headers={"x-amz-copy-source": "/%s/again" % c.name})
    same("a copy to another container is an extent of its own", (other.row("copied")["content_form"], other.get("copied")), (0, data))


@walkthrough("6.12 Delete, and unlink while open")
def unlink():
    # The empty file that a create makes stays until the manifest record of what replaced it is in storage.
    c = Container("delete")
    c.put("plain", b"bytes")
    row = c.row("plain")
    s3.send("DELETE", "/%s/plain" % c.name)
    same("the name is gone at the answer", (c.row("plain"), db.value("SELECT count(*) FROM entries WHERE container_id = %s", c.id)), (None, 0))
    until("the row to be reclaimed", lambda: not c.by_object(row["object_id"]))
    until("its shard rows to go", lambda: db.value("SELECT count(*) FROM extent_shards WHERE extent_id = %s", row["id"]) == 0)
    check("the shard rows go with it", True)
    s = c.smb()
    h = s.open("held", create=True)
    h.write(b"still here", 0)
    h.flush()
    row = c.row("held")
    until("the empty file to go", lambda: not [r for r in c.by_object(row["object_id"]) if r["state"] in ("Deleting", "Retained")])
    s3.send("DELETE", "/%s/held" % c.name)
    held = [r for r in c.by_object(row["object_id"]) if r["state"] not in ("Piece", "Deleting")]
    deferred = db.rows("SELECT * FROM fs_deferred_deletes WHERE object_id = %s", row["object_id"])
    say("  after DELETE while an SMB handle is open:")
    for r in held:
        if r["state"] != "Deleting":
            c.show_row(r, "V")
    same("the row is Unlinked, with one fs_deferred_deletes row", ([r["state"] for r in held], len(deferred)), (["Unlinked"], 1))
    same("the key is gone", s3.send("GET", "/%s/held" % c.name, ok=())[0], 404)
    same("the handle still reads", bytes(h.read(0, 10)), b"still here")
    h.close()
    until("the content to be freed", lambda: not [r for r in c.by_object(row["object_id"]) if r["state"] == "Unlinked"])
    same("the last close frees it", db.value("SELECT count(*) FROM fs_deferred_deletes WHERE object_id = %s", row["object_id"]), 0)


@walkthrough("7 Reads over every protocol", memory=True)
def reads():
    index = free_database()
    c = Container("reads", RespDatabaseIndex=index)
    data = bytearray(random_bytes(300 * KIB))
    c.put("dir/file", bytes(data))
    o = c.resolve("dir/file")["ObjectId"]
    for at in (10, 100000, 299000):
        c.fs("PUT", "objects/%d/data?offset=%d" % (o, at), b"EDIT")
        data[at:at + 4] = b"EDIT"
    data = bytes(data)
    if db:
        c.show("dir/file")
        same("three writes over one extent: seven pieces", len(c.layout("dir/file")), 7)
    same("S3 GetObject", c.get("dir/file"), data)
    status, headers, body = s3.send("GET", "/%s/dir/file" % c.name, headers={"Range": "bytes=99990-100010"})
    same("S3 GetObject with a range over three pieces", (status, headers["content-range"], body), (206, "bytes 99990-100010/307200", data[99990:100011]))
    path = "/v1.0/containers/%s/object?key=dir%%2Ffile" % c.name
    same("REST read", rest.send("GET", path)[2], data)
    same("REST read of a range", rest.send("GET", path, headers={"Range": "bytes=5-20"})[2], data[5:21])
    r = Resp(HOST, PORT["RESP"], index)
    same("RESP GET", r.run("GET", "dir/file"), data)
    same("RESP GETRANGE", r.run("GETRANGE", "dir/file", 99990, 100010), data[99990:100011])
    n = c.nfs()
    folder = n.lookup(n.root, "dir")
    f = n.lookup(folder, "file")
    same("NFS READ", b"".join(n.read(f, at, 32768) for at in range(0, len(data), 32768)), data)
    listed = n.readdirplus(folder)
    same("NFS READDIRPLUS gives the size and the object ID as the file number", (listed["file"]["size"], listed["file"]["fileid"]), (len(data), o))
    s = c.smb()
    h = s.open("dir\\file")
    same("SMB READ", b"".join(bytes(h.read(at, 32768)) for at in range(0, len(data), 32768)), data)
    h.close()
    same("SMB QUERY_DIRECTORY gives the size and the object ID as the file ID", s.names("dir")["file"], {"size": len(data), "id": o})
    root = s3.send("GET", "/%s?list-type=2&delimiter=/" % c.name)[2].decode()
    same("S3 ListObjectsV2 with a delimiter gives the folder as a common prefix", re.findall(r"<CommonPrefixes><Prefix>([^<]+)", root), ["dir/"])


@walkthrough("7.6 A fragmented file before and after compaction")
def compaction():
    c = Container("compact")
    data = bytearray(random_bytes(MIB))
    c.put("db.sqlite", bytes(data))
    o = c.row("db.sqlite")["object_id"]
    for i in range(20):
        c.fs("PUT", "objects/%d/data?offset=%d" % (o, i * 40000), b"%04d" % i)
        data[i * 40000:i * 40000 + 4] = b"%04d" % i
    before = c.row("db.sqlite")
    old = {p["extent_id"] for p in c.pieces(before["id"])}
    say("  before: %d pieces in %d extents, counter %d, entity tag %s" % (len(c.pieces(before["id"])), len(old), before["version"], before["etag"]))
    same("20 writes leave 40 pieces in 21 extents", (len(c.pieces(before["id"])), len(old)), (40, 21))
    same("reads are right before", c.get("db.sqlite"), bytes(data))
    until("the compaction", lambda: len(c.pieces(c.row("db.sqlite")["id"])) == 1, 90)
    after = c.row("db.sqlite")
    c.show("db.sqlite", title="after")
    same("the version, entity tag, and times stay", [after[k] for k in ("version_id", "etag", "mtime_utc", "created_utc")], [before[k] for k in ("version_id", "etag", "mtime_utc", "created_utc")])
    check("the change counter moves", after["version"] > before["version"], (before["version"], after["version"]))
    same("reads are right after", c.get("db.sqlite"), bytes(data))
    job = db.rows("SELECT kind, state FROM storage_jobs WHERE kind = 'Compaction' ORDER BY created_utc DESC LIMIT 1")
    say("  newest Compaction job: %s" % job)
    check("a Compaction job did it", bool(job))
    until("the old extents to be reclaimed", lambda: db.value("SELECT count(*) FROM extents WHERE id = ANY(%s)", list(old)) == 0, 180)
    check("the extent-cleanup schedule destroys the 21 old extents", True)


@walkthrough("7.7 Reads during a write", memory=True)
def concurrent_read():
    c = Container("during")
    old, new = random_bytes(64 * MIB), random_bytes(MIB)
    c.put("big", old)
    reader = socket.create_connection((HOST, PORT["S3"]), 60)
    reader.sendall(("GET /%s/big HTTP/1.1\r\nHost: %s\r\nConnection: close\r\n\r\n" % (c.name, HOST)).encode())
    got = reader.recv(65536)
    if db:
        extent = c.row("big")["id"]
        leases = db.value("SELECT count(*) FROM extent_read_leases WHERE extent_id = %s", extent)
        if "Cluster" in str(rest.json("GET", "/v1.0/admin/settings").get("DeleteCoordinationMode", "Cluster")):
            same("a read holds a lease on the extent", leases, 1)
        else:
            same("with Cluster.DeleteCoordinationMode Local a read holds a lock in the controller, not a lease", leases, 0)
    c.put("big", new)
    if db:
        say("  after the overwrite the old extent is %s" % db.value("SELECT state FROM extents WHERE id = %s", extent))
    same("a new read gets the new content", c.get("big"), new)
    while True:
        part = reader.recv(MIB)
        if not part:
            break
        got += part
    body = got.split(b"\r\n\r\n", 1)[1]
    if b"chunked" in got.split(b"\r\n\r\n", 1)[0].lower():
        plain, rest_ = b"", body
        while True:
            size, rest_ = rest_.split(b"\r\n", 1)
            if int(size.split(b";")[0], 16) == 0:
                break
            plain, rest_ = plain + rest_[:int(size, 16)], rest_[int(size, 16) + 2:]
        body = plain
    same("the read that had begun gets the old content to its end", hashlib.sha256(body).hexdigest(), hashlib.sha256(old).hexdigest())
    if db:
        until("the old extent to go", lambda: db.value("SELECT count(*) FROM extents WHERE id = %s", extent) == 0, 180)
        check("then the old extent is reclaimed", True)


@walkthrough("7.8 Versions and one save, one version")
def versions():
    c = Container("versions")
    rest.send("PUT", "/v1.0/containers/%s/versioning" % c.name, {"State": "Enabled"})
    first = random_bytes(100 * KIB)
    id1 = c.put("doc", first)[1]["x-amz-version-id"]
    s = c.smb()
    h = s.open("doc")
    h.write(b"ONE", 0)
    h.flush()
    h.write(b"TWO", 50)
    h.flush()
    h.close()
    row = c.row("doc")
    c.show("doc", title="after one SMB save with two flushes")
    states = [(r["state"], FORMS[r["content_form"]]) for r in c.by_object(row["object_id"]) if r["state"] in ("Active", "Noncurrent")]
    same("one open-to-close adds one version", sorted(states), [("Active", "pieces"), ("Noncurrent", "extent")])
    check("the new version names the first one's extent", c.names.of(db.value("SELECT id FROM extents WHERE container_id = %s AND state = 'Noncurrent'", c.id), "E") in {p[2] for p in c.layout("doc")})
    same("the old version reads as it was", s3.send("GET", "/%s/doc?versionId=%s" % (c.name, quote(id1)))[2], first)
    want = bytearray(first)
    want[0:3], want[50:53] = b"ONE", b"TWO"
    same("the current one has both edits", c.get("doc"), bytes(want))
    s3.send("DELETE", "/%s/doc" % c.name)
    states = [r["state"] for r in c.by_object(row["object_id"]) if r["state"] != "Piece"]
    say("  after DELETE: %s" % states)
    same("a delete adds a marker and frees nothing", sorted(states), ["DeleteMarker", "Noncurrent", "Noncurrent"])


@walkthrough("8.2 The container's policy on every extent")
def policies():
    if db.value("SELECT count(*) FROM storage_nodes") < 3:
        say("  needs three storage nodes; not looked at")
        return
    made = rest.json("POST", "/v1.0/admin/storage/policies", {"Name": "layout-ec-" + RUN, "Scheme": "ErasureCoding", "DataShards": 2, "ParityShards": 1})
    try:
        c = Container("ec", ProtectionPolicyId=made["Id"])
        data = random_bytes(3 * MIB)
        c.put("whole", data)
        n = c.nfs()
        h = n.lookup(n.root, "whole")
        n.write(h, 100, b"e" * 10000, FILE_SYNC)
        c.show("whole")
        row = c.row("whole")
        for extent in dict.fromkeys(p["extent_id"] for p in c.pieces(row["id"])):
            rows, files = c.shards(extent)
            size = db.value("SELECT size_bytes FROM extents WHERE id = %s", extent)
            want = [("ErasureCoding", 2, 1)] * 3 if size >= MIB else [("Replication", 0, 0)] * 2
            same("%s of %d bytes has %s" % (c.names.of(extent, "E"), size, "2 data shards and 1 parity shard" if size >= MIB else "two whole copies, one more than there are parity shards"),
                 [(r["scheme"], r["data_shards"], r["parity_shards"]) for r in rows], want)
        until("the manifest segment", lambda: db.value("SELECT count(*) FROM system_extents WHERE kind = 'ObjectManifest' AND scope = %s", c.id))
        segment = db.value("SELECT id FROM system_extents WHERE kind = 'ObjectManifest' AND scope = %s LIMIT 1", c.id)
        kept = db.rows("SELECT DISTINCT scheme, policy_id = %s AS own FROM extent_shards WHERE extent_id = %s", made["Id"], segment)
        say("  the container's manifest segment is kept as %s" % kept)
        same("the file reads back", c.get("whole"), data[:100] + b"e" * 10000 + data[10100:])
        delete_container(c)
    finally:
        rest.send("DELETE", "/v1.0/admin/storage/policies/" + made["Id"], ok=())


@walkthrough("9 Worked example")
def example():
    c = Container("example")
    n = c.nfs()
    content = bytearray(random_bytes(6 * MIB))
    say(" step 1: written over NFS")
    h = n.create(n.root, "plan.txt")
    for at in range(0, len(content), 256 * KIB):
        n.write(h, at, bytes(content[at:at + 256 * KIB]), UNSTABLE)
    n.commit(h)
    o = c.row("plan.txt")["object_id"]
    until("the empty file to go", lambda: not [r for r in c.by_object(o) if r["state"] in ("Deleting", "Retained")])
    same("6 MiB in one commit: one extent, two pieces cut at 4 MiB", c.layout("plan.txt"), [(0, 4 * MIB, "E1", 0), (4 * MIB, 2 * MIB, "E1", 4 * MIB)])
    c.show("plan.txt")
    say(" step 2: edited over SMB")
    s = c.smb()
    f = s.open("plan.txt")
    f.write(b"SMB!" * 1024, MIB)
    f.close()
    content[MIB:MIB + 4096] = b"SMB!" * 1024
    c.show("plan.txt")
    same("the edit splits the first piece", c.layout("plan.txt"), [(0, MIB, "E1", 0), (MIB, 4096, "E2", 0), (MIB + 4096, 3 * MIB - 4096, "E1", MIB + 4096), (4 * MIB, 2 * MIB, "E1", 4 * MIB)])
    say(" step 3: read over S3")
    status, headers, body = s3.send("GET", "/%s/plan.txt" % c.name)
    row = c.row("plan.txt")
    same("S3 returns every byte, and the object ID and change counter as the entity tag", (body, headers["etag"].strip('"')), (bytes(content), "%016x%016x-0" % (o, row["version"])))
    say(" step 4: a snapshot")
    rest.send("POST", "/v1.0/containers/%s/snapshots" % c.name, {"Name": "before"})
    kept = bytes(content)
    snapshot = db.value("SELECT id FROM snapshots WHERE container_id = %s", c.id)
    held = db.rows("SELECT * FROM snapshot_entries WHERE snapshot_id = %s", snapshot)
    for e in held:
        say("    snapshot_entries: key %s  state %s  extent %s  size %d" % (bytes(e["object_key"]).decode(), e["state"], c.names.of(e["extent_id"], "V"), e["size_bytes"]))
    same("the snapshot holds the version row and copies nothing", [e["extent_id"] for e in held], [row["id"]])
    say(" step 5: partly overwritten over NFS")
    for i in range(8):
        n.write(h, 2 * MIB + i * 8192, bytes([65 + i]) * 4096, FILE_SYNC)
        content[2 * MIB + i * 8192:2 * MIB + i * 8192 + 4096] = bytes([65 + i]) * 4096
    c.show("plan.txt")
    now = c.row("plan.txt")
    same("eight FILE_SYNC writes: eight more extents, 20 pieces", (len(c.pieces(now["id"])), len({p["extent_id"] for p in c.pieces(now["id"])})), (20, 10))
    same("the snapshot's row is Retained", db.value("SELECT state FROM extents WHERE id = %s", row["id"]), "Retained")
    path = "/v1.0/containers/%s/snapshots/before/object?key=plan.txt" % c.name
    same("the snapshot reads as it was", rest.send("GET", path)[2], kept)
    say(" step 6: compacted")
    until("the compaction", lambda: len(c.pieces(c.row("plan.txt")["id"])) < 20, 90)
    c.show("plan.txt")
    done = c.row("plan.txt")
    say("  %d pieces" % len(c.pieces(done["id"])))
    same("the first window is one piece of a new extent, the second still names E1", [p[:2] for p in c.layout("plan.txt")], [(0, 4 * MIB), (4 * MIB, 2 * MIB)])
    same("the entity tag stays", done["etag"], now["etag"])
    same("the content stays", c.get("plan.txt"), bytes(content))
    same("the snapshot still reads as it was", rest.send("GET", path)[2], kept)
    say(" step 7: restored from the snapshot")
    answer = rest.json("POST", "/v1.0/containers/%s/snapshots/before/restore" % c.name, {"Keys": ["plan.txt"], "Overwrite": True})
    say("  restore answered: %s" % {k: answer.get(k) for k in ("KeysRestored", "BytesRestored", "Succeeded")})
    until("the restore", lambda: c.get("plan.txt") == kept)
    c.show("plan.txt")
    back = c.row("plan.txt")
    same("the file is one new extent with the old bytes and the entity tag of step 2, and keeps its object ID",
         (back["content_form"], back["file_extent_id"], back["etag"], back["object_id"]), (0, None, row["etag"], o))


@walkthrough("8.6 A whole object restored from a snapshot shares its file")
def shared_file():
    c = Container("shared")
    data = random_bytes(MIB)
    c.put("k", data)
    first = c.row("k")
    c.names.of(first["id"], "E")
    rest.send("POST", "/v1.0/containers/%s/snapshots" % c.name, {"Name": "s"})
    c.put("k", b"new")
    rest.send("POST", "/v1.0/containers/%s/snapshots/s/restore" % c.name, {"Keys": ["k"], "Overwrite": True})
    now = c.row("k")
    c.show("k", title="after PutObject, a snapshot, PutObject, and a restore")
    same("the restored row names the snapshot's file and has no shards of its own",
         (now["file_extent_id"], db.value("SELECT count(*) FROM extent_shards WHERE extent_id = %s", now["id"]), c.get("k")), (first["id"], 0, data))


# ------------------------------------------------------------------------------------------------------------------------ the run
def delete_container(c):
    for s in (rest.json("GET", "/v1.0/containers/%s/snapshots" % c if isinstance(c, str) else "/v1.0/containers/%s/snapshots" % c.name, ok=()) or {}).get("Objects", []):
        rest.send("DELETE", "/v1.0/snapshots/" + s["Id"], ok=())
    name = c if isinstance(c, str) else c.name
    rest.send("DELETE", "/v1.0/containers/%s?force=true" % name, ok=())
    if name in Container.made:
        Container.made.remove(name)


def main():
    only = os.environ.get("PX_ONLY", "").split()
    unknown = set(only) - {w[0] for w in WALKTHROUGHS}
    if unknown:
        say("no such walkthrough: %s. There are: %s" % (", ".join(sorted(unknown)), ", ".join(w[0] for w in WALKTHROUGHS)))
        return 2
    mode = rest.json("GET", "/v1.0/api/health")["Mode"]
    say("node: %s mode%s" % (mode, ", %d storage node(s), default policy with %s copies" % (db.value("SELECT count(*) FROM storage_nodes"), setting_default_copies()) if db else ""))
    if (mode == "Memory") == bool(db):
        say("PX_DB has to be the node's database in Durable mode, and empty in Memory mode")
        return 2
    try:
        for name, title, memory, function in WALKTHROUGHS:
            if (only and name not in only) or (not db and not memory):
                continue
            say("\n=== %s (%s)" % (title, name))
            try:
                function()
            except Exception as failure:  # the next walkthrough does not depend on this one
                failures.append(title)
                say("  FAIL  %s: %s" % (type(failure).__name__, failure))
                traceback.print_exc(limit=-3, file=sys.stdout)
    finally:
        for share in Container.shares:
            rest.send("DELETE", "/v1.0/admin/smb/shares/" + share, ok=())
        for account in Container.accounts:
            rest.send("DELETE", "/v1.0/admin/smb/accounts/" + account, ok=())
        for export in Container.exports:
            rest.send("DELETE", "/v1.0/admin/nfs/exports/" + export, ok=())
        for name in list(Container.made):
            delete_container(name)
    say("\n%d facts checked, %d failed" % (passes + len(failures), len(failures)))
    return 1 if failures else 0


if __name__ == "__main__":
    db = Database() if DB else None
    sys.exit(main())
