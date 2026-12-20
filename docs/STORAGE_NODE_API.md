# PepperX storage node API

The HTTP API through which controllers read and write shards on storage nodes. It is internal: clients use the
[REST](REST_API.md), [S3](S3_API.md), [RESP](RESP_API.md), [WebSockets](WEBSOCKETS_API.md), or [MCP](MCP_API.md) surface
of a controller, and operators manage storage nodes through the controller's
[storage routes](REST_API.md#storage). You need this page to diagnose a storage node directly, to check a network path or a
cluster key, or to work on PepperX itself. [STORAGE.md](STORAGE.md) explains shards, extents, and volumes.

Nobody but the controllers should be able to reach the port. A holder of the cluster key can read and delete every shard.

## Contents

- [Conventions](#conventions)
- [Signing a request](#signing-a-request)
- [A signing helper for the shell](#a-signing-helper-for-the-shell)
- [Routes](#routes)
- [Health](#health)
- [Status](#status)
- [Findings](#findings)
- [Settings](#settings)
- [Frames](#frames)
- [Shards](#shards)
- [Flush](#flush)
- [Verify](#verify)
- [Inventory](#inventory)
- [Errors](#errors)
- [Protocol versions](#protocol-versions)

---

## Conventions

A storage node listens on port 8010 (`Rest.Port`, `PEPPERX_STORAGE_NODE_PORT`), over HTTP unless `Rest.Ssl` is on. JSON
properties are PascalCase, times are ISO 8601 in UTC, and sizes are bytes.

A shard is named by three values: the ID of its extent, its index within the extent, and its generation. The extent ID has 1
to 64 letters, digits, `_`, or `-`. The index is 0 to 255. The generation starts at 1 and rises each time PepperX writes that
index again, for example when a repair replaces a damaged shard, so an old file can never be taken for a new one.

At most `Rest.MaxConcurrentRequests` (256) requests run at once. One more is answered with `429` and `Retry-After: 1`.
Health requests are never refused for that reason.

---

## Signing a request

Every request except `GET /v1.0/api/health` carries five headers:

| Header | Value |
|---|---|
| `x-pepperx-date` | The time in ISO 8601 UTC, such as `2026-12-19T15:04:05Z` |
| `x-pepperx-nonce` | 16 to 128 characters from `A-Z a-z 0-9 _ -`, new for each request |
| `x-pepperx-storage-node` | The ID of the storage node that the request is for. `*` is accepted only on `GET /v1.0/status`, which is how a caller learns the ID |
| `x-pepperx-content-sha256` | Lowercase hex SHA-256 of the body, or of nothing when there is no body. Writing a shard may send `UNSIGNED-PAYLOAD` instead |
| `x-pepperx-signature` | Lowercase hex HMAC-SHA256 of the string below |

The key of the HMAC is the cluster key as it is written: its UTF-8 bytes, so a key in hex is not decoded first. What is signed is
eight lines joined with `\n`, without a newline at the end:

```text
PEPPERX-STORAGE-1
{method, in capitals}
{path as sent, without the query}
{query: name=value pairs, RFC 3986 encoded, sorted by name and then value, joined with &; empty if there is none}
{x-pepperx-date}
{x-pepperx-nonce}
{x-pepperx-storage-node}
{x-pepperx-content-sha256}
```

`Range`, `Accept`, and `Content-Type` are not signed.

### Test vector

With the key `0123456789abcdef0123456789abcdef`, this string

```text
PEPPERX-STORAGE-1
GET
/v1.0/inventory
maxResults=2
2026-12-19T15:04:05Z
6f1d2c3b4a59687786950a1b2c3d4e5f
stn_mz1k4c2a_Qh7Tn2LxV9d
e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855
```

has the signature `fe0f730b8b2e27beff1b5504b68f15477d4396955c972e8c11e32a2c0177c419`.

### What is checked

The storage node checks the headers in this order, and the first failure is the answer:

| Check | Status | Message |
|---|---|---|
| All five headers are there | 401 | `Header {name} is missing. Sign the request as docs/STORAGE_NODE_API.md describes.` |
| The date is within `Auth.ClockSkewSeconds` (300) of the storage node's clock | 401 | `x-pepperx-date is {n} seconds from this storage node's clock, and the limit is {skew}. Synchronize the clocks (NTP).` |
| The signature matches `Auth.ClusterKey`, or else `Auth.PreviousClusterKey` | 401 | `The signature does not match. Check that Storage.Distributed.ClusterKey on the controller equals Auth.ClusterKey here.` |
| The request is for this storage node | 409 | `This is storage node {actual}, not {expected}. The address was reused; resolve the seeds again.` |
| An unsigned body belongs to a shard write | 401 | `UNSIGNED-PAYLOAD is accepted only when writing a shard. Send the SHA-256 of the body.` |
| The nonce is new | 401 | `This nonce was already used. Generate a new one for each request.` |

Nonces are remembered for twice the clock skew, and only those of `PUT`, `POST`, and `DELETE`. Somebody who records a `GET` can
therefore send it again until its date is too old. The body of a `POST`, and that of a `PUT` unless it is
`UNSIGNED-PAYLOAD`, is then compared with its digest
(`x-pepperx-content-sha256 does not match the body.`, 401). Refused requests are logged at Warn and counted in
`pepperx_storage_node_signatures_refused`.

The signature does not protect the bytes of a shard while they travel. Checksums inside the [frames](#frames) find
accidents, and an attacker who can change traffic can recompute them. Use TLS where the network is not yours alone.

---

## A signing helper for the shell

The examples on this page use this function. It runs in bash and zsh, with the `openssl` of macOS or Linux:

```bash
# pxs METHOD ROUTE [QUERY] [curl arguments...]   Pass QUERY sorted and encoded, or '' for none.
pxs() {
  local method=$1 route=$2 query=${3-} date nonce hash signature
  shift 2; [ $# -gt 0 ] && shift
  date=$(date -u +%Y-%m-%dT%H:%M:%SZ)
  nonce=$(openssl rand -hex 16)
  hash=${PXS_HASH:-e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855}
  signature=$(printf '%s\n%s\n%s\n%s\n%s\n%s\n%s\n%s' \
      PEPPERX-STORAGE-1 "$method" "$route" "$query" "$date" "$nonce" "${PXS_NODE:-*}" "$hash" \
    | openssl dgst -sha256 -hmac "$PXS_KEY" | sed 's/^.*= *//')
  curl -sS -X "$method" "$PXS_URL$route${query:+?$query}" \
    -H "x-pepperx-date: $date" -H "x-pepperx-nonce: $nonce" -H "x-pepperx-storage-node: ${PXS_NODE:-*}" \
    -H "x-pepperx-content-sha256: $hash" -H "x-pepperx-signature: $signature" "$@"
}

export PXS_URL=http://127.0.0.1:8010 PXS_KEY='the cluster key'
pxs GET /v1.0/status                              # find the storage node's ID
export PXS_NODE=stn_mz1k4c2a_Qh7Tn2LxV9d          # every other route needs it
pxs GET /v1.0/inventory 'maxResults=2'
```

`openssl` receives the key on its command line, where other users of the same machine can see it. Use the function on a machine
you trust.

The Postman collection
[`PepperX.StorageNode`](../postman/PepperX.StorageNode.postman_collection.json) signs its requests in the same way, from the
variables `storageNodeUrl`, `storageNodeId`, and `clusterKey`.

In Python, the signature takes a few lines:

```python
import hashlib, hmac, os, secrets, urllib.request
from datetime import datetime, timezone

date = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
nonce, digest = secrets.token_hex(16), hashlib.sha256(b"").hexdigest()
canonical = "\n".join(["PEPPERX-STORAGE-1", "GET", "/v1.0/status", "", date, nonce, "*", digest])
signature = hmac.new(os.environ["PXS_KEY"].encode(), canonical.encode(), hashlib.sha256).hexdigest()
request = urllib.request.Request("http://127.0.0.1:8010/v1.0/status", headers={
    "x-pepperx-date": date, "x-pepperx-nonce": nonce, "x-pepperx-storage-node": "*",
    "x-pepperx-content-sha256": digest, "x-pepperx-signature": signature})
print(urllib.request.urlopen(request).read().decode())
```

---

## Routes

| Route | Purpose |
|---|---|
| `GET /v1.0/api/health` | Liveness, without a signature |
| `GET /v1.0/status` | Identity, volumes, capacity, scrub progress, findings |
| `POST /v1.0/findings/acknowledge` | Forget findings that the controller has recorded |
| `PUT /v1.0/shards/{extentId}/{shardIndex}/{generation}` | Write a shard |
| `GET`, `HEAD /v1.0/shards/{extentId}/{shardIndex}/{generation}` | Read a shard, or only its headers |
| `DELETE /v1.0/shards/{extentId}/{shardIndex}/{generation}` | Delete a shard |
| `POST /v1.0/flush` | Make shards durable that were written with `deferFlush` |
| `POST /v1.0/verify` | Read shards completely and check their checksums |
| `PUT /v1.0/settings` | Change how often and how fast volumes are scrubbed |
| `GET /v1.0/inventory`, `POST /v1.0/inventory/enumerate` | List the shards on this storage node |

Any other path is `404 NotFound`.

---

## Health

`GET /v1.0/api/health` needs no signature, because the health check of a container cannot make one. It says only that the process
answers, not that its disks work:

```json
{ "Status": "Healthy", "Product": "PepperX.StorageNode", "Version": "0.4.0" }
```

---

## Status

`GET /v1.0/status` is what controllers poll, by default every 5 seconds. The optional query parameter `protocolVersion` is the
version that the caller speaks; see [Protocol versions](#protocol-versions).

```json
{
  "StorageNodeId": "stn_mz1k4c2a_Qh7Tn2LxV9d",
  "BootId": "0804094703cb469c9eb3c3837018b086",
  "Hostname": "storage-1",
  "Version": "0.4.0",
  "ProtocolVersion": "1.0",
  "Backend": "Disk",
  "FailureDomain": { "Zone": "a", "Rack": "default", "Host": "storage-1" },
  "StartedUtc": "2026-12-19T09:00:04.000000Z",
  "ClusterKeyMatch": "Current",
  "InventoryReady": true,
  "Volumes": [
    {
      "Id": "vol_mz1k4c7m_Wb3Kp8RtZ5f",
      "Path": "/data/volume1",
      "Health": "Healthy",
      "ShardCount": 260533,
      "TotalBytes": 549755813888,
      "UsedBytes": 274877906944,
      "FreeBytes": 273804165120,
      "ReservedBytes": 1073741824,
      "ErrorCount": 0,
      "Scrub": {
        "StartedUtc": "2026-12-19T14:00:00.000000Z",
        "CompletedUtc": "2026-12-12T18:31:20.000000Z",
        "BytesVerified": 91625968981,
        "BytesTotal": 274877906944
      }
    }
  ],
  "Findings": [],
  "FindingsRemaining": 0,
  "Settings": { "ScrubIntervalHours": 168, "ScrubBytesPerSecond": 52428800 }
}
```

| Field | Meaning |
|---|---|
| `BootId` | Changes with every start. A controller that sees a new one compares the inventory with the database |
| `Backend` | `Disk`, or `Memory`, which loses every shard when the process stops |
| `ClusterKeyMatch` | The key that signed this request: `Current` or `Previous`. See [rotating the cluster key](STORAGE.md#rotating-the-cluster-key) |
| `InventoryReady` | False while the storage node still lists its files after a start. Shards can be read and written meanwhile |
| `Volumes[].Health` | `Healthy`; `ReadOnly` after a failed write, until the process restarts; `Failed` when it cannot be read. `HealthReason` says why |
| `Volumes[].FreeBytes` | What new shards may use: the free space of the file system less `ReservedBytes` |
| `Volumes[].Scrub` | The read-through of all shards that the storage node does by itself. `StartedUtc` and `CompletedUtc` are absent until there is something to say |
| `Findings` | Damage that was found and not acknowledged yet, 100 at most. `FindingsRemaining` counts the others |

---

## Findings

When scrubbing or a read finds a damaged shard, the storage node keeps a finding in memory, 10,000 at most, and lists it in its status. Storage
nodes never call a controller: the controller reads the status, records the damage in the database, queues a repair, and then
acknowledges the finding.

| Field | Meaning |
|---|---|
| `Id` | `fnd_...` |
| `Kind` | `Corrupt` (a checksum is wrong), `Unreadable` (the disk gave an error), `Missing` (the file is gone) |
| `ExtentId`, `ShardIndex`, `Generation`, `VolumeId` | The shard, and where it is or was |
| `Detail`, `FoundUtc` | What was found, and when |

```text
POST /v1.0/findings/acknowledge
{ "FindingIds": ["fnd_mz1kd2u8_Aq5Wn3JtC7x"] }
```

Takes 1,000 IDs at most and answers `{ "Acknowledged": 1 }`. Unknown IDs are ignored. Do not acknowledge findings by hand:
the controllers would not learn of the damage until the next scrub.

---

## Settings

`PUT /v1.0/settings` changes how volumes are scrubbed while the storage node runs. `ScrubIntervalHours` is 1 to 8760 and `ScrubBytesPerSecond`
1048576 to 10737418240; one that is left out stays as it is, and one out of range is `400 BadRequest` and changes nothing. The answer, like
`Settings` in the status, is what applies now. The change lasts until the storage node starts again, which reads its settings file. Controllers send it when
the settings are [set for the whole cluster](REST_API.md#for-every-controller-scopecluster), and again whenever the status shows other values.

```json
{ "ScrubIntervalHours": 24, "ScrubBytesPerSecond": 104857600 }
```

---

## Frames

A shard travels as `application/vnd.pepperx.shard`, a sequence of frames. The sender does not know sizes and digests before it
has sent the payload, so they come in a trailer.

| Bytes | Content |
|---|---|
| 1 | Type |
| 4 | Length of the content, big-endian |
| 4 | CRC32C of the content, big-endian |
| length | Content |

| Type | Name | Content |
|---|---|---|
| 1 | Head | JSON, 64 KiB at most. Once, first |
| 2 | Data | One chunk of `ChunkBytes`. Only the last one may be shorter. None for an empty shard |
| 3 | Trailer | JSON, 80 MiB at most. Once |
| 4 | End | Empty. Once, last. A stream without it was cut short: a storage node does not keep it, and a reader must not trust it |
| 9 | Error | JSON with `Error`, `Message`, and `StatusCode`. Only in an answer that had begun when the problem was found. Nothing follows it |

A `PUT` sends head, data, trailer, end. An answer to a `GET` sends head, trailer, data, end, because a reader needs the header of
the object before its bytes, and the storage node already has the trailer.

### Head

```json
{
  "ExtentId": "ext_mz1k9x0b_R4tYw8NcJ2s",
  "ContainerId": "ctr_mry4fbo6_4XrvQxXgOey",
  "ShardIndex": 0,
  "ShardCount": 3,
  "Generation": 1,
  "LayoutVersion": 1,
  "PolicyId": "pol_default",
  "Scheme": "Replication",
  "DataShards": 0,
  "ParityShards": 0,
  "MinWriteShards": 2,
  "ChunkBytes": 1048576,
  "CreatedUtc": "2026-12-19T15:04:05Z",
  "WriterNodeId": "nod_mz1k4b8x_8Dnwa5RlgVv",
  "SystemVersion": 0
}
```

| Field | Meaning |
|---|---|
| `Scheme` | How this extent is stored: `Replication` or `ErasureCoding`. A small object under an erasure coding policy is kept as copies and says `Replication` |
| `ShardCount` | The number of copies, 1 or more, or `DataShards` plus `ParityShards` |
| `ShardIndex` | With erasure coding, an index of `DataShards` or more is a parity shard |
| `LayoutVersion` | Rises when the extent is rewritten with another scheme. Shards of different layout versions never belong together |
| `ChunkBytes` | 65,536 to 16,777,216 |
| `WriterNodeId` | The controller that wrote it |
| `SystemKind`, `SystemName`, `SystemVersion` | Set on what PepperX stores for itself: container and function manifests, expiry records, backup exports, and parts of multipart uploads. Absent on the extents of clients |

### Trailer

Every shard has the same trailer, parity shards included, so any one that survives can restore the metadata of its object:

```json
{
  "ExtentSizeBytes": 13,
  "ExtentSha256": "55229bd54e6320ae741000d93d175b26d302191fba12bf8484cebb4cf8ef27c7",
  "ExtentMd5": "b2e0627d3aa63939dc85d449c0570706",
  "Header": { "ExtentId": "ext_mz1k9x0b_R4tYw8NcJ2s", "Key": "greeting", "Labels": [], "Tags": {}, "ContentType": "text/plain" }
}
```

`Header` is the complete header of the object, shortened here. The digests cover the whole extent, not this shard.

---

## Shards

### Write

```text
PUT /v1.0/shards/{extentId}/{shardIndex}/{generation}?deferFlush=true&volumeId=vol_...
Content-Type: application/vnd.pepperx.shard
```

| Parameter | Meaning |
|---|---|
| `volumeId` | The volume to write to. Without it the storage node chooses one, in proportion to their free space |
| `deferFlush` | `true` answers before the data is flushed to disk. The shard counts as durable only after [`POST /v1.0/flush`](#flush). Default `false` |

The path and the head must name the same shard. Chunked transfer encoding works when the size is not known. The script below, saved as
`frames.py`, makes a body with nothing but Python's standard library. Its CRC is slow, so keep the payload small:

```python
"""Write a shard body in PepperX frames. Usage: frames.py PAYLOAD EXTENT_ID CONTAINER_ID KEY > shard.bin"""
import hashlib, json, struct, sys
from datetime import datetime, timezone

CHUNK = 1048576

def crc32c(data):
    crc = 0xFFFFFFFF
    for byte in data:
        crc ^= byte
        for _ in range(8):
            crc = (crc >> 1) ^ (0x82F63B78 if crc & 1 else 0)
    return crc ^ 0xFFFFFFFF

def frame(kind, content):
    sys.stdout.buffer.write(struct.pack(">BII", kind, len(content), crc32c(content)) + content)

payload = open(sys.argv[1], "rb").read()
extent, container, key = sys.argv[2:5]
digest = hashlib.sha256(payload).hexdigest()
now = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
frame(1, json.dumps({
    "ExtentId": extent, "ContainerId": container, "ShardIndex": 0, "ShardCount": 1, "Generation": 1,
    "LayoutVersion": 1, "PolicyId": "pol_default", "Scheme": "Replication", "DataShards": 0, "ParityShards": 0,
    "MinWriteShards": 1, "ChunkBytes": CHUNK, "CreatedUtc": now, "WriterNodeId": "manual"}).encode())
for start in range(0, len(payload), CHUNK):
    frame(2, payload[start:start + CHUNK])
frame(3, json.dumps({
    "ExtentSizeBytes": len(payload), "ExtentSha256": digest, "ExtentMd5": hashlib.md5(payload).hexdigest(),
    "Header": {"ExtentId": extent, "ContainerId": container, "Key": key, "ContentType": "text/plain",
               "SizeBytes": len(payload), "Sha256": digest, "Labels": [], "Tags": {}, "CreatedUtc": now}}).encode())
frame(4, b"")
```

```bash
SHARD=/v1.0/shards/ext_mz1k9x0b_R4tYw8NcJ2s/0/1
printf 'hello, shard\n' > hello.txt
python3 frames.py hello.txt ext_mz1k9x0b_R4tYw8NcJ2s ctr_mry4fbo6_4XrvQxXgOey greeting > shard.bin
PXS_HASH=UNSIGNED-PAYLOAD pxs PUT $SHARD '' -H 'Content-Type: application/vnd.pepperx.shard' --data-binary @shard.bin
```

The answer is `201`, sent only after the shard is on the disk (its file and directory, or the [journal](STORAGE.md#journal-for-small-shards)), unless `deferFlush` was set:

```json
{
  "ExtentId": "ext_mz1k9x0b_R4tYw8NcJ2s",
  "ShardIndex": 0,
  "Generation": 1,
  "VolumeId": "vol_mz1k4c7m_Wb3Kp8RtZ5f",
  "BodySizeBytes": 13,
  "BodySha256": "55229bd54e6320ae741000d93d175b26d302191fba12bf8484cebb4cf8ef27c7",
  "ChunkCount": 1,
  "Flushed": true
}
```

A shard is never overwritten. If the index and generation exist, the answer is `409 Conflict`, and the caller can compare
`BodySha256` with the headers of a `HEAD` to see whether its earlier attempt had succeeded.

A shard that you write by hand has no database row. After the grace period it is listed as an
[orphan](STORAGE.md#files-without-a-database-record), and it stays until somebody purges it, so delete it when you are done.

### Read

Without further headers, `GET` answers with the raw bytes of the shard: `200`, or `206` with `Content-Range` for a `Range` of one part.
`HEAD` gives the same headers and no body.

```bash
pxs GET $SHARD ''
pxs GET $SHARD '' -H 'Range: bytes=0-4'
pxs HEAD $SHARD '' --head
pxs GET $SHARD '' -H 'Accept: application/vnd.pepperx.shard' -o copy.bin
pxs DELETE $SHARD
```

```text
HTTP/1.1 200 OK
Content-Type: application/octet-stream
Content-Length: 13
x-pepperx-extent-id: ext_mz1k9x0b_R4tYw8NcJ2s
x-pepperx-sha256: 55229bd54e6320ae741000d93d175b26d302191fba12bf8484cebb4cf8ef27c7
x-pepperx-shard-index: 0
x-pepperx-generation: 1
x-pepperx-volume-id: vol_mz1k4c7m_Wb3Kp8RtZ5f
x-pepperx-shard-bytes: 13
Accept-Ranges: bytes
```

With `Accept: application/vnd.pepperx.shard` the answer is in [frames](#frames). Three query parameters narrow it:

| Parameter | Meaning |
|---|---|
| `firstChunk` | The first chunk to send, counted from 0. Default 0 |
| `chunkCount` | How many chunks to send. Default all; 0 sends only head, trailer, and end |
| `trailer` | `false` leaves the trailer out. Default `true` |

Checksums are verified on every read. In a framed answer of 1 MiB or less, damage is found before the status line, and the answer is
`500 ShardCorrupt`. In a longer one, an error frame ends the stream. A raw answer has begun by the time damage is found, so it ends
short of its `Content-Length`; compare the length, or use frames.

### Delete

`DELETE` answers `204`, also when the shard is not there. It drops a write of the same shard that is still under way.

---

## Flush

`POST /v1.0/flush` makes shards durable that were written with `deferFlush=true`. A transaction uses it to flush many small
writes together. The body names 1 to 1,000 shards:

```bash
body='{"Shards":[{"ExtentId":"ext_mz1k9x0b_R4tYw8NcJ2s","ShardIndex":0,"Generation":1}]}'
hash=$(printf %s "$body" | openssl dgst -sha256 | sed 's/^.*= *//')
PXS_HASH=$hash pxs POST /v1.0/flush '' -H 'Content-Type: application/json' --data "$body"
```

```json
{ "Results": [ { "ExtentId": "ext_mz1k9x0b_R4tYw8NcJ2s", "ShardIndex": 0, "Generation": 1, "Outcome": "Flushed" } ] }
```

`Outcome` is `Flushed`, `Missing`, or `Failed` with an `Error`. The status is `200` whatever the outcomes, so read each one. A shard that
could not be flushed is deleted, and its volume becomes `ReadOnly`.

---

## Verify

`POST /v1.0/verify` takes the same body as flush, reads each shard completely, and checks every chunk and the digest of the body:

```json
{
  "Results": [
    {
      "ExtentId": "ext_mz1k9x0b_R4tYw8NcJ2s",
      "ShardIndex": 0,
      "Generation": 1,
      "Outcome": "Valid",
      "BadChunks": [],
      "BodySha256": "55229bd54e6320ae741000d93d175b26d302191fba12bf8484cebb4cf8ef27c7"
    }
  ]
}
```

`Outcome` is `Valid`, `Corrupt`, `Missing`, or `Unreadable`. `BadChunks` lists up to 100 damaged chunks by number, and `Error` says what is
wrong. Storage nodes do the same work by themselves on a schedule, so there is no reason to verify everything through this route.

---

## Inventory

`GET /v1.0/inventory` lists the shard files in order of extent ID, index, and generation. `POST /v1.0/inventory/enumerate` takes
the same filters as a JSON body in PascalCase.

| Parameter | Meaning |
|---|---|
| `maxResults` | 1 to 1,000, which is also the default |
| `continuationToken` | The token of the page before |
| `volumeId` | Only this volume |
| `createdBeforeUtc` | Only files last written before this time |

Any other query parameter is `400 BadRequest`.

```json
{
  "Success": true,
  "MaxResults": 1,
  "Skip": 0,
  "ContinuationToken": "ext_mz1k9x0b_R4tYw8NcJ2s.0.1",
  "EndOfResults": false,
  "TotalRecords": 43,
  "RecordsRemaining": 42,
  "Objects": [
    {
      "ExtentId": "ext_mz1k9x0b_R4tYw8NcJ2s",
      "ShardIndex": 0,
      "Generation": 1,
      "VolumeId": "vol_mz1k4c7m_Wb3Kp8RtZ5f",
      "FileSizeBytes": 884,
      "LastWriteUtc": "2026-12-19T15:04:05.120465Z"
    }
  ]
}
```

After a start the storage node reads the names of all its files first. Until that is done, the inventory answers `503
InventoryNotReady` with `Retry-After: 5`. `InventoryReady` in the status says when it is complete.

---

## Errors

```json
{ "Error": "NotFound", "Message": "Shard ext_mz1k9x0b_R4tYw8NcJ2s/0/1 is not on this storage node.", "StatusCode": 404 }
```

| Status | `Error` | When | What a controller does |
|---|---|---|---|
| 400 | `BadRequest` | A parameter or body is wrong | Fails the operation |
| 400 | `InvalidFrame` | A frame is malformed or out of order, the body ends early, bytes follow the end frame, or `ShardCount` or `ChunkBytes` of the head is not allowed | Counts the shard as failed |
| 400 | `ChecksumMismatch` | A frame or the body does not match its digest. Nothing was stored | Counts the shard as failed |
| 401 | `NotAuthorized` | [The signature was refused](#what-is-checked) | Does not use the storage node, and shows the message as its `LastError` |
| 404 | `NotFound` | The shard is not here, or the route does not exist. A `DELETE` never gets it for a shard | Looks up the shards again, then reads another one |
| 409 | `Conflict` | The shard exists already | Compares the digests |
| 409 | `WrongStorageNode` | The request names another storage node | Finds out again who is where |
| 409 | `ProtocolMismatch` | The versions are too far apart | Does not use the storage node |
| 415 | `UnsupportedMediaType` | A shard was sent with another content type | Fails the operation |
| 416 | `RangeNotSatisfiable` | The range starts after the end | Fails the operation |
| 429 | `TooManyRequests` | `Rest.MaxConcurrentRequests` are under way. `Retry-After: 1` | Uses another storage node |
| 500 | `ShardCorrupt` | The shard failed a checksum | Reads another shard, and queues a repair |
| 500 | `InternalError` | Anything else | Uses another storage node |
| 503 | `VolumeReadOnly` | The volume takes no writes after an error | Uses another storage node |
| 503 | `InventoryNotReady` | The files are still being listed. `Retry-After: 5` | Asks again later |
| 507 | `InsufficientStorage` | The volume has no room beyond its reserve | Uses another storage node |

A write can move to another storage node only while the controller still has its first stripe in memory. Later, the shard is left out,
and repair adds it.

---

## Protocol versions

The protocol has its own version, `1.0`, apart from the version of the product. Two processes can work together when the major version is the same
and the minor versions differ by at most one, so storage nodes and controllers can be upgraded one after another. If a
controller sends a version that does not fit in `protocolVersion`, the status route answers `409 ProtocolMismatch` and names both:

```text
This storage node speaks protocol 1.0 and the controller 2.0. Upgrade the older one; they may differ by one minor version.
```

The controller then counts the storage node as unavailable and shows the message in `GET /v1.0/admin/storage/nodes`.

---

## See also

- [STORAGE.md](STORAGE.md): how shards are placed, checked, and repaired, and the [threat model](STORAGE.md#threat-model)
- [REST_API.md](REST_API.md#storage): the storage routes of a controller, which is what operators use
