# PepperX Memory mode

Memory mode runs a single PepperX controller that keeps every container, object, and data-type value in
process memory. It needs no PostgreSQL, no storage nodes, and no data volume, it enforces a memory limit with Redis's
eviction policies, and it serves the same five protocols (REST, S3, WebSockets, MCP, and RESP) as a
Durable controller.

**A Memory-mode controller does not persist data.** Everything it holds is lost when the process stops,
restarts, or is upgraded. This is by design: when data has to survive a restart, use Durable mode.
Snapshot persistence (RDB- or AOF-style) for Memory mode is not planned.

This document covers PepperX v0.6.0, which is alpha software.

---

## Contents

- [The two modes](#the-two-modes)
- [Choosing a mode, or Redis](#choosing-a-mode-or-redis)
- [Selecting Memory mode](#selecting-memory-mode)
- [Configuration](#configuration)
- [Memory accounting](#memory-accounting)
- [Eviction policies](#eviction-policies)
- [Object content and file attributes](#object-content-and-file-attributes)
- [Versioned containers](#versioned-containers)
- [When memory runs out](#when-memory-runs-out)
- [Expiry and the controller clock](#expiry-and-the-controller-clock)
- [Single node only](#single-node-only)
- [Restart, rehydrate, backups, and the cache](#restart-rehydrate-backups-and-the-cache)
- [Observing a Memory controller](#observing-a-memory-controller)
- [Analytics in Memory mode](#analytics-in-memory-mode)
- [Sizing and operating](#sizing-and-operating)
- [Running it in Docker](#running-it-in-docker)
- [Moving a workload from Redis](#moving-a-workload-from-redis)
- [Differences from Redis](#differences-from-redis)
- [See also](#see-also)

---

## The two modes

| | Durable mode | Memory mode |
|---|---|---|
| Metadata | PostgreSQL | Process memory |
| Payloads | Files on [storage nodes](STORAGE.md), or on the disk of a single node | Process memory |
| Nodes | Any number of controllers and storage nodes, sharing one database | One |
| Survives a restart | Yes | No |
| Memory limit and eviction | None; capacity is disk and PostgreSQL | `Storage.Memory.MaxMemoryBytes` with Redis's eight policies |
| Expiry clock | PostgreSQL's clock, swept by the expiry sweeper | The controller's UTC clock, lazy checks plus an active sampler |
| Backups, rehydrate | Yes ([`BACKUPS.md`](BACKUPS.md)) | Refused |
| Container snapshots and clones | Yes, sharing payloads with live data ([`SNAPSHOTS.md`](SNAPSHOTS.md)) | Yes, as copies counted against the memory limit, lost on restart |
| Per-container read cache | Strings only | Not built |
| Data types, transactions, pub/sub, notifications, blocking commands, search | Yes | Yes |

Both modes run the same commands with the same replies. Each mode has its own data-type engine
(`MemoryDataTypeEngine` and `PostgresqlDataTypeEngine`), and both are tested against the same parity
scripts and the pinned Redis 8.12.1. [`DATA_TYPES.md`](DATA_TYPES.md) describes the types and how
each protocol reads and writes them.

The mode is reported by `GET /v1.0/api/health` and `GET /v1.0/admin/stats` (`"Mode": "Memory"`),
by RESP `INFO server` (`pepperx_mode:memory`), by the startup banner, by the telemetry resource
attribute `pepperx.mode`, and by a banner in the dashboard.

---

## Choosing a mode, or Redis

Use Memory mode when:

- the data can be rebuilt or lost (caches, sessions, rate-limit counters, job queues you can
  replay, leaderboards recomputed from a source of record);
- you want Redis data types and commands, plus PepperX's REST, S3, WebSockets, and MCP access to the
  same keys, and labels, tags, and metadata search over them;
- one controller is enough.

Use Durable mode when:

- the data has to survive a restart, a crash, or a lost database (the stored files can rebuild it);
- you need more than one controller, or backups;
- values are large (gigabytes per object) or the total is larger than memory.

Use Redis when you need anything on the [not supported](#differences-from-redis) list: modules beyond the types PepperX implements, replication, Redis Cluster, persistence
(RDB or AOF) for an in-memory dataset, or the lowest possible latency under deep pipelining.

---

## Selecting Memory mode

The mode is the pair `Storage.Driver` and `Database.Type` (decision D1 in [`archive/V020_PLAN.md`](../archive/V020_PLAN.md)):

| `Storage.Driver` | `Database.Type` | Mode |
|---|---|---|
| `Memory` | `Memory` | Memory |
| `Distributed` | `Postgresql` | Durable |
| any other pair | | Refused at startup |

A mixed pair stops the controller before it opens a port. It prints one line and exits with code 2:

```
PepperX cannot start: Storage.Driver is Memory but Database.Type is Postgresql: set both to Memory for Memory mode, or Storage.Driver to Distributed and Database.Type to Postgresql for Durable mode (or set PEPPERX_MODE to Memory or Durable).
```

Because both fields must change together, editing one field cannot switch a Durable controller to Memory
mode by accident.

`PEPPERX_MODE=Memory` (or `Durable`) sets both fields at once and wins over the settings file. Any
other value stops the controller with `PEPPERX_MODE '<value>' is not valid: use Memory or Durable.`

The repository ships [`docker/config/memory.json`](../docker/config/memory.json), a complete
Memory-mode settings file. Point the server at it with `PEPPERX_SETTINGS_FILE`:

```bash
PEPPERX_SETTINGS_FILE=docker/config/memory.json dotnet run --project src/PepperX.Server
```

On start, the controller logs a banner such as:

```
PepperX v0.6.0 started in Memory mode (node <id>): data is held in memory only and is lost when the process stops; limit 1207959552 bytes, policy noeviction
```

`PUT /v1.0/admin/settings` with a `Mode` field changes the mode for the next start. The response
carries a data-loss warning, because switching in either direction starts the controller on an empty
dataset (Memory mode has nothing to carry over, and a Durable controller does not import a Memory controller's
data).

---

## Configuration

Memory mode reads `Storage.Memory`:

```json
{
  "Database": { "Type": "Memory" },
  "Storage": {
    "Driver": "Memory",
    "Memory": {
      "MaxMemoryBytes": 0,
      "EvictionPolicy": "noeviction",
      "EvictionSampleSize": 5,
      "MaxObjectBytes": 536870912,
      "ActiveExpiryIntervalMs": 100,
      "ActiveExpirySampleSize": 20,
      "LockStripes": 4096
    }
  },
  "RequestHistory": { "MemoryMaxEntries": 10000 }
}
```

| Setting | Default | Range | Meaning | Applies |
|---|---|---|---|---|
| `Storage.Memory.MaxMemoryBytes` | `0` | `0`, or 16 MiB to 1 TiB | The memory limit. `0` means 75% of `GC.GetGCMemoryInfo().TotalAvailableMemoryBytes`, which follows a container's cgroup limit. | Live |
| `Storage.Memory.EvictionPolicy` | `noeviction` | The eight Redis names, case-insensitive; PascalCase (`AllKeysLru`) is also accepted | What to do when a write would pass the limit. Always saved and reported under the Redis name. | Live |
| `Storage.Memory.EvictionSampleSize` | `5` | 1 to 64 | Keys sampled per eviction round (Redis `maxmemory-samples`). | Live |
| `Storage.Memory.MaxObjectBytes` | `536870912` (512 MiB) | 1 KiB up to `Storage.MaxObjectBytes` | Largest string value (Redis's `proto-max-bulk-len` default). | Live |
| `Storage.Memory.ActiveExpiryIntervalMs` | `100` | 10 to 10,000 | How often the active expiry sampler runs. | Live |
| `Storage.Memory.ActiveExpirySampleSize` | `20` | 1 to 1,000 | Keys with an expiry sampled per round. | Live |
| `Storage.Memory.LockStripes` | `4096` | 64 to 65,536, rounded up to a power of two | Key lock stripes. Single-key commands take one stripe; multi-key commands take theirs in ascending order. | Restart |
| `RequestHistory.MemoryMaxEntries` | `10000` | 0 to 1,000,000 | Size of the request-history ring buffer. `0` turns capture off. Never counted against the memory limit. | Live |

Out-of-range numbers are clamped. An unknown eviction policy, or `MaxObjectBytes` above
`Storage.MaxObjectBytes`, fails validation: at startup the controller prints the reason and exits with
code 2, and `PUT /v1.0/admin/settings` answers `400` naming the field.

`Storage.Memory.MaxObjectBytes` may be larger than the memory limit, as `proto-max-bulk-len` may be
larger than `maxmemory` in Redis. A write that could never fit is refused at admission instead.

### Environment overrides

| Variable | Sets |
|---|---|
| `PEPPERX_MODE` | `Storage.Driver` and `Database.Type` together (`Memory` or `Durable`) |
| `PEPPERX_MEMORY_MAX_BYTES` | `Storage.Memory.MaxMemoryBytes` (a whole number of bytes) |
| `PEPPERX_MEMORY_EVICTION_POLICY` | `Storage.Memory.EvictionPolicy` |
| `PEPPERX_SETTINGS_FILE` | The settings file path (default `pepperx.json`) |

### Changing settings on a running controller

The live settings above change without a restart through any of:

- `PUT /v1.0/admin/settings` (fields `MemoryMaxMemoryBytes`, `MemoryEvictionPolicy`,
  `MemoryEvictionSampleSize`, `MemoryActiveExpiryIntervalMs`, `MemoryActiveExpirySampleSize`,
  `MemoryMaxObjectBytes`, `MemoryLockStripes`, `RequestHistoryMemoryMaxEntries`). The response lists
  what took effect in `AppliedLive` and what waits for the next start in `RestartRequired`. The
  change is saved to the settings file.
- `PUT /v1.0/admin/memory` (`MaxMemoryBytes`, `EvictionPolicy`, `EvictionSampleSize`,
  `ActiveExpiryIntervalMs`, `ActiveExpirySampleSize`), also saved to the settings file. It answers
  with the memory report after the change.
- RESP `CONFIG SET maxmemory`, `maxmemory-policy`, `maxmemory-samples`, `lfu-log-factor`, and
  `lfu-decay-time`. These change the running controller only; they are not written to the settings file.
  `CONFIG GET` reflects every change. `maxmemory` accepts Redis's units (`100mb`, `2gb`).

Lowering the limit below current usage starts eviction in the background under an evicting policy.
Under `noeviction` nothing is removed, and writes that grow memory are refused until usage falls
below the new limit.

The other blocks every controller reads (`Storage.MaxStructuredWriteBytes`, `Storage.MaxRenderMembers`,
`Storage.MaxJsonDocumentBytes`, and the `Resp` data-type settings) apply in Memory mode too; see
[`DATA_TYPES.md`](DATA_TYPES.md) and [`RESP_API.md`](RESP_API.md). Durable-only settings
(`Storage.StructuredSnapshotDelaySeconds`, `Storage.PendingExtentTimeoutSeconds`,
`Storage.VectorExactScanThreshold`, `Backups.*`, `Storage.Distributed`, `Storage.Disk`, and `Database` connection fields)
are accepted and ignored.

---

## Memory accounting

The memory limit is enforced against an accounted byte count, not against the process's real
memory. Every entry has an estimate computed from a fixed formula, so the same data always counts the
same and tests can assert it exactly.

```
entry       = 96 + 2 * key length (UTF-16 characters)
            + value bytes
            + per label: 2 * label length + 24
            + per tag:   2 * (tag key length + tag value length) + 48
            + metadata object bytes
            + object attributes, when the object has any (see below)

string      = payload length + 24 per 64 KiB (whatever the layout in memory)
hash        = per field: field length + value length + 64,
              plus 32 per field with an expiry
list        = per element: element length + 32
set         = per member: member length + 48,
              plus 32 per member with an expiry
sorted set  = per member: member length + 96
stream      = per entry: 64 + per field: field length + value length + 48
            + 128 per consumer group + 96 per consumer + 80 per pending entry
JSON        = 2 * canonical document text length + 32 per node
sketch      = allocated sketch bytes + 128   (Bloom, Cuckoo, Count-min, Top-K, t-digest)
time series = 16 per sample + 64 per chunk + label bytes + 96 per compaction rule
vector set  = per element: element length + quantized vector bytes + attribute bytes
            + 16 per HNSW link + 64
```

Lengths of members, fields, and values are in bytes. `MEMORY USAGE <key>` and `JSON.DEBUG MEMORY`
report this estimate for one key, and `GET /v1.0/admin/memory/top-keys` lists the largest keys by it.

A string written over S3 (or over REST, WebSockets, or MCP with the same fields) can carry user
metadata, content headers, a checksum, and a multipart part layout. Those count too, with lengths in
UTF-16 characters as for keys and labels:

```
attributes  = 64
            + per content header and the checksum value: 2 * length + 24
              (Content-Disposition, Content-Encoding, Content-Language, Cache-Control, Expires)
            + per user metadata entry: 2 * (name length + value length) + 48
            + part layout: 24 + 8 per part
            + part checksums: 24 + per part (2 * checksum length + 24)
```

An object with none of them costs nothing extra. Most object writes do carry one: a string written
over S3, REST, WebSockets, or MCP gets a CRC64NVME checksum by default (`S3.DefaultChecksumAlgorithm`),
so it counts 112 bytes more than the same bytes written with `SET` over RESP (the 64-byte base plus a
12-character checksum value). A RESP command that rewrites a string written over S3 or REST
(`SET`, `APPEND`, `SETRANGE`, `INCR`) leaves an entry without these fields, and its count drops back
to the plain formula.

Used bytes also include staged bytes: payloads no live entry owns yet, such as a string write in
progress, multipart parts, the payload of a deleted key that a reader still holds, and what file clients
hold outside the keys ([Files](#files)). Admission
reserves bytes atomically against the limit, so concurrent writers cannot push used bytes past it
together.

Query Engine indexes (`FT.CREATE`) count too. Their bytes are added to used bytes as documents are
indexed and released when the index is dropped, so a large index leaves less room for data. They are
not part of any key's `MEMORY USAGE`; `FT.INFO` reports each index's size.

What is not counted:

- request history (the ring buffer of `RequestHistory.MemoryMaxEntries` entries), so capturing
  requests can never evict user data;
- connection buffers, pub/sub output buffers, and the .NET runtime itself.

RESP `INFO memory` reports both views:

| Field | Meaning |
|---|---|
| `used_memory` | Accounted bytes, including staged bytes. The limit applies to this. |
| `used_memory_dataset` | Accounted bytes of live entries. |
| `used_memory_staged` | Staged bytes. |
| `used_memory_rss` | The process working set as the operating system reports it. |
| `mem_fragmentation_ratio` | `used_memory_rss / used_memory`. |
| `maxmemory`, `maxmemory_policy` | The resolved limit and the policy. |
| `pepperx_memory_keys`, `pepperx_memory_oom_rejections` | Key count and refused writes. |

`used_memory_rss` is always larger than `used_memory`, because it includes the runtime, the garbage
collector's free space, and buffers. Watch both.

### Compared with Redis's accounting

Redis counts what its allocator actually hands out: the key and value strings with their headers, the
object and dictionary entry structures, and the rounding of each allocation up to the allocator's size
class. PepperX's formula counts a fixed per-entry cost plus the payload, with no size-class rounding.
For the same data, PepperX therefore reports fewer bytes per key than Redis, and under the same
`maxmemory` it holds more keys before it starts evicting.

This is deliberate: the formula is exact and repeatable, so tests can assert it and `MEMORY USAGE`
means the same thing on every machine. PepperX does not inflate it to imitate Redis.

The effect is measurable. In the `cache-eviction` workload of
[`REDIS_PERFORMANCE_COMPARISON.md`](REDIS_PERFORMANCE_COMPARISON.md) (64 MiB limit, `allkeys-lru`,
200,000 keys of 1 KiB, skewed reads, set on miss), PepperX's hit rate was 52.5% and Redis's 49.2%,
because PepperX kept more of the keys resident.

When moving a workload from Redis and you want the same number of resident keys rather than the same
byte limit, load the same data into both, compare the key counts in `INFO keyspace` once both are
evicting, and scale PepperX's `MaxMemoryBytes` down by that ratio.

---

## Eviction policies

When a write would take used bytes past the limit, the controller applies the eviction policy. The names
and behavior are Redis's:

| Policy | Evicts from | Chooses |
|---|---|---|
| `noeviction` (default) | Nothing | The write is refused with an out-of-memory error |
| `allkeys-lru` | Every key | Least recently used |
| `allkeys-lfu` | Every key | Least frequently used |
| `allkeys-random` | Every key | A random key |
| `volatile-lru` | Keys with an expiry | Least recently used |
| `volatile-lfu` | Keys with an expiry | Least frequently used |
| `volatile-random` | Keys with an expiry | A random key |
| `volatile-ttl` | Keys with an expiry | The nearest expiry |

LRU, LFU, and TTL are approximated by sampling, as in Redis. Each round samples
`EvictionSampleSize` keys into a 16-entry eviction pool that keeps the best candidates across rounds,
and evicts the best one. Keys carry Redis's 24-bit LRU clock and its logarithmic LFU counter, with
`lfu-log-factor` and `lfu-decay-time` settable through `CONFIG SET`. `OBJECT IDLETIME` and
`OBJECT FREQ` report these values. Raising the sample size makes eviction closer to exact LRU or LFU
at more CPU per eviction.

The limit is global: eviction draws from every container. A key whose lock is held by a running
command or `EXEC` is skipped, so eviction never waits on a client. A file that a client has open, locked, or
partly written is skipped, and so is every folder ([Files and eviction](#files-and-eviction)). If a write cannot fit even after
every evictable key is gone (for example, one value larger than the limit), the controller refuses it
without evicting anything.

Each eviction:

- removes the key on every protocol at once;
- publishes a `Deleted` event with reason `Evicted` (WebSocket notifications, dashboards);
- publishes the `evicted` keyspace notification when the `e` flag is set in
  `Resp.NotifyKeyspaceEvents`;
- counts in `evicted_keys` (`INFO stats`), `EvictedKeys` and `EvictedBytes` (`GET /v1.0/admin/memory`),
  and the `pepperx.memory.evictions` metric.

Choosing a policy:

- **Cache** (every key can be rebuilt): `allkeys-lru`, or `allkeys-lfu` when a small set of hot keys
  should stay regardless of recent misses.
- **Mixed** (some keys are a cache with a TTL, others must stay until deleted): a `volatile-*`
  policy, and give the cache keys an expiry. Under a `volatile-*` policy, a full controller with no
  expiring keys refuses writes as `noeviction` does.
- **Primary data** (nothing may disappear silently): `noeviction`, and size the limit with headroom.

The Redis 8 `lrm` policies (`allkeys-lrm`, `volatile-lrm`) are not supported and fail validation.

---

## Object content and file attributes

Memory mode keeps the storage model Durable mode keeps ([STORAGE.md](STORAGE.md#object-content-and-manifests)): every object has an object
ID and file attributes (the container's defaults for a new object), and content can be one payload, inline, or a piece list. A piece
list holds references to immutable payloads, so a range write copies only the bytes it changes.
There are no manifest records, because nothing is rebuilt from storage.

### Files

A file written over NFS, SMB, or the filesystem API counts by the formulas above, with these additions:

```
piece          = 160 per piece of a piece list, plus the payload it reads
folder         = 160 + 2 * path length, for a folder that exists only through the names in it
                 (a folder with a key of its own, "docs/", counts as an entry)
file state     = 512 per NFS client, open, lock, delegation, SMB open, SMB lock, oplock, and lease
```

- **Shared content counts once.** Hard links, snapshots, and pieces that read the same payload count it once, for as long as any of
  them holds it. A `COPY` over RESP counts in full. A piece that reads one byte of a large payload keeps the whole payload, and the whole
  payload counts. The background compactor rewrites such pieces.
- **Holes cost nothing.** A write far past the end of a file counts what was written.
- **Buffered writes count** as staged bytes from the moment the node takes them until they are committed. A write that does not fit is
  refused before it is taken; what was buffered before stays.
- **Unlinked files count.** The content of a file deleted while a client has it open counts until the last handle closes.
- **Snapshots** count the inline content and payloads they keep.
- **File state is counted when the instance lease is renewed** (every third of `Files.LockLeaseSeconds`), so it can lag by that much.
  Opens and locks are never refused for lack of memory.
- **SMB oplocks and leases are broken as in Durable mode** ([SMB.md](SMB.md#what-breaks-a-clients-cache)), with one difference: a key that
  a Lua script writes without naming it in `KEYS` has its leases broken after the script, not before, because nothing can be waited for
  inside one.

The accounted size of a file is never less than the content held for it, and is at most 1024 bytes per name, 160 bytes per piece, and
24 bytes per 64 KiB more. For files of 1 MiB and up it is within 10% of what the process uses for them. The suite `MemoryFiles` checks
both, through create, sparse and random writes, truncate, folder rename, hard links, unlink while open, eviction, expiry, and container
delete, and that the count returns to where it started.

### Files and eviction

Under an evicting policy, eviction removes files like any other key: the name goes on every protocol, and an NFS client that still has
its handle gets `NFS3ERR_STALE` or `NFS4ERR_STALE`. It leaves alone:

- a file a client has open (NFSv4, SMB, or a handle of the filesystem API) or has locked;
- a file with written bytes that are not committed yet;
- every folder, whose owner and permissions nobody could restore.

NFSv3 has no opens. A file an NFSv3 client only reads can be evicted between two reads.

Evicting one name of a file with several (hard links) removes that name, and the file lives on under the others. It frees the content
only when the last name goes. An evicted file's folder goes with its last name unless it has a key of its own.

When everything left is in use, a write is refused as under `noeviction`. For a file share that holds the only copy of its files, use
`noeviction`.

## Versioned containers

[Object versioning](VERSIONING.md) works in Memory mode as in Durable mode, and its history lives in the
same memory as everything else:

- **Accounting.** A noncurrent string counts against `MaxMemoryBytes` by the same formula as a current
  string (its payload plus the per-entry cost). A noncurrent structured value is a full copy of the
  value, made by the command that changed it, and counts as a current value of its type does. A delete
  marker counts the per-entry cost, with no value bytes. The container's `ObjectCount` and `TotalBytes` still mean current objects;
  `NoncurrentVersionCount`, `NoncurrentBytes`, and `DeleteMarkerCount` report the rest.
- **Eviction order.** When a write needs room, eviction removes noncurrent versions first, oldest first,
  across every container, and only then evicts current keys by the policy. This holds under every
  policy except `noeviction`: under a `volatile-*` policy noncurrent versions are still evicted first,
  even though they carry no expiry. Under `noeviction` nothing is evicted, versions included, and a
  write that does not fit fails with the usual out-of-memory error.
- **Structured commands need room for their copy.** A command that changes a structured value in a
  versioned container first copies the whole value, and the copy is charged before anything changes.
  Under `noeviction` a small command on a large value (one `HSET` on a big hash, one `XADD` on a long
  stream) can be refused with the out-of-memory error because the copy does not fit, even though the
  command alone would; nothing is changed. Under the other policies the copy makes room by evicting, as
  any write does. Copying a vector set is the most expensive case, since its graph is rebuilt, and
  `RENAME` and `MOVE` copy the value instead of moving it. Keep large or busy structured values in an
  unversioned container, or set retention.
- **Evicted history is gone.** An evicted noncurrent version cannot be restored. On a controller near its
  limit, the history a versioned container keeps is whatever memory the current data leaves over. Set
  [retention](VERSIONING.md#retention) to keep it bounded and predictable, and size the limit with the
  history in mind.
- **Restart.** History is lost on restart along with everything else, and Memory mode has no backups.

---

## When memory runs out

A write that would pass the limit when nothing can be evicted fails on every protocol, and nothing is
changed:

| Protocol | Error |
|---|---|
| REST | `507 Insufficient Storage`, `ApiErrorEnum.InsufficientStorage` |
| S3 | `503 SlowDown`, naming the memory limit |
| RESP | `-OOM command not allowed when used memory > 'maxmemory'.` |
| WebSockets, MCP | `InsufficientStorage` |
| SMB | `STATUS_DISK_FULL` |
| NFS | `NFS3ERR_IO`, `NFS4ERR_IO` (OpenNFS 0.3.1 has no way for the host to answer "no space") |

Commands that only read, delete, or shrink a value still run. Inside `MULTI`, PepperX checks the limit
when `EXEC` runs the queue, so an over-limit write gets its `OOM` error at `EXEC`. Redis refuses it
earlier, when the command is queued.

REST and S3 refuse an oversized upload after reading (and discarding) up to 64 MiB of its body, so
clients see the error instead of a broken connection.

Refusals count in `OomRejections` (`GET /v1.0/admin/memory`), `pepperx_memory_oom_rejections`
(`INFO memory`), and the `pepperx.memory.oom_rejections` metric, and produce a rate-limited log line.

---

## Expiry and the controller clock

Memory mode uses Redis's expiry model on the controller's UTC clock with millisecond precision:

- **Lazy:** every access checks the key's expiry first. An expired key is invisible on every
  protocol from the moment it expires, and is removed on access.
- **Active:** every `ActiveExpiryIntervalMs`, a sampler takes `ActiveExpirySampleSize` keys that
  carry an expiry and removes the expired ones. It samples again while more than 25% of a sample had
  expired, within a 25 ms budget per pass. Hash fields and set members with their own expiry are
  sampled the same way. Keys whose lock is busy are skipped.

Removals publish `Expired` events and the `expired` keyspace notification (`hexpired` for hash
fields), and count in `expired_keys` and `expired_subkeys` (`INFO stats`).

Durable mode judges expiry by PostgreSQL's clock instead. Because Memory mode uses the controller's own
clock, changing the system time changes when keys expire. As in Redis, `DBSIZE` counts an expired key
until it is removed.

---

## Single node only

A Memory controller has no shared database, so it cannot coordinate with another controller. At startup it forces
two settings and logs a warning for each one it had to change:

- `Cluster.DeleteCoordinationMode` is forced to `Local`.
- `Notifications.ClusterFanout` is forced to `false`.

**Two Memory controllers behind a load balancer are two unrelated datasets.** A key written through one is
missing on the other, a `WATCH` on one does not see the other, and pub/sub messages do not cross
between them. Run one Memory controller per dataset. If you need several controllers, use Durable mode.

### Embedding the engine

Code that calls the Memory engine in process (`IDataTypeEngine`) gets its own byte arrays both
ways: the engine copies what a typed call passes in before storing it, and copies what it returns,
as it does for JSON envelopes (`ValueReadAsync`, `ValueReplaceAsync`). The arrays inside the request
are replaced by those copies. Only a caller that sets `DataTypeContext.SharesBuffers` skips the
copies. The RESP handler sets it: it parses fresh arguments for every command and serializes each
reply at once, so RESP traffic allocates nothing extra.

---

## Restart, rehydrate, backups, and the cache

**Restart.** `POST /v1.0/admin/restart` refuses on a Memory controller unless the request says it accepts
the loss:

```bash
curl -X POST 'http://127.0.0.1:8000/v1.0/admin/restart?confirmDataLoss=true'
```

Without `confirmDataLoss=true` the answer is `409 DataLossConfirmationRequired`, with a message
naming the keys and bytes the restart would discard. When the process stops for any reason, it logs
`Memory mode: discarding <n> keys and <bytes> bytes`.

**Rehydrate.** There are no extent files or database to rebuild from. `POST /v1.0/admin/rehydrate`
answers `409 NotSupportedInMode`, and the `rehydrate` command line prints one line and exits with
code 2.

**Backups.** Every backup route, WebSocket operation, and MCP tool answers `409 NotSupportedInMode`,
and the `Backups` section of `GET /v1.0/admin/stats` reports `"Applicable": false`. See
[`BACKUPS.md`](BACKUPS.md#memory-mode).

**Container cache.** Values already live in memory, so no per-container read cache is built. Cache
settings are accepted and stored but ignored, and `GET /v1.0/containers/{container}/cache` reports
`"Applicable": false`. See [`CACHING.md`](CACHING.md).

**Snapshots.** The structured-value snapshot writer does not run; the `Snapshots` section of
`GET /v1.0/admin/stats` reports `"Applicable": false`.

**Container snapshots and clones** work in Memory mode ([`SNAPSHOTS.md`](SNAPSHOTS.md#memory-mode)). A capture holds the
container's gate for its whole length, shares string payloads, and deep-copies every structured value; every copied
byte, shared payloads included, counts against `Storage.Memory.MaxMemoryBytes`, reserved all at once. A snapshot that does
not fit is refused with `507 InsufficientStorage` and nothing is evicted to make room; deleting a snapshot gives its bytes
back. Rollback, restore, and clones write through the ordinary write paths. Snapshot schedules, keep rules, and expiry run
as in Durable mode. Like everything else, snapshots are lost when the
process stops.

---

## Observing a Memory controller

### REST

`GET /v1.0/admin/memory` returns the memory report:

```json
{
  "Applicable": true,
  "Mode": "Memory",
  "MaxMemoryBytes": 1207959552,
  "UsedBytes": 48211456,
  "EntryBytes": 48209920,
  "StagedBytes": 1536,
  "UsedMemoryRssBytes": 212336640,
  "BytesByType": { "String": 30212096, "Hash": 17997824 },
  "EvictionPolicy": "allkeys-lru",
  "EvictionSampleSize": 5,
  "MaxObjectBytes": 536870912,
  "ActiveExpiryIntervalMs": 100,
  "ActiveExpirySampleSize": 20,
  "LockStripes": 4096,
  "KeysByType": { "String": 120000, "Hash": 4100 },
  "Containers": [
    { "Name": "resp0", "RespDatabaseIndex": 0, "Keys": 124100, "AccountedBytes": 48209920,
      "KeysByType": { "String": 120000, "Hash": 4100 } }
  ],
  "RequestHistoryEntries": 812,
  "RequestHistoryCapacity": 10000,
  "EvictionPasses": 0,
  "ActiveExpiryPasses": 5120,
  "Keys": 124100,
  "ExpiringKeys": 120000,
  "EvictedKeys": 0,
  "EvictedBytes": 0,
  "ExpiredKeys": 310,
  "ExpiredFields": 0,
  "OomRejections": 0,
  "KeyspaceHits": 990122,
  "KeyspaceMisses": 4410
}
```

`GET /v1.0/admin/memory/top-keys?count=20&container=resp0&valueType=Hash` lists the largest keys by
accounted bytes (`count` 1 to 1,000, default 20; `container` and `valueType` optional). Each entry
has `Container`, `Key`, `ValueType`, `AccountedBytes`, `MemberCount`, `ExpiresUtc`, and
`IdleSeconds`. The route scans every key once, so it is for diagnosis, not for polling.

`GET /v1.0/admin/stats` carries the same report in its `Memory` section, with `Mode` and `KeysByType`.

On a Durable controller both `GET` routes answer `200` with `"Applicable": false`, and
`PUT /v1.0/admin/memory` answers `409 NotSupportedInMode`. See [`REST_API.md`](REST_API.md).

### WebSockets and MCP

| Purpose | WebSocket operation | MCP tool |
|---|---|---|
| Memory report | `Memory` | `pepperx_memory_stats` |
| Largest keys | `MemoryTopKeys` (Body: `Count`, `Container`, `ValueType`) | `pepperx_memory_top_keys` (`count`, `container`, `valueType`) |
| Change limit or policy | `MemoryUpdate` (Body: the `PUT /v1.0/admin/memory` request) | `pepperx_memory_update` (`maxMemoryBytes`, `evictionPolicy`, `evictionSampleSize`) |

`Health` (WebSockets) and `pepperx_stats` (MCP) include the mode.

### RESP

`INFO memory`, `INFO stats` (`evicted_keys`, `expired_keys`, `keyspace_hits`, `keyspace_misses`),
`INFO keyspace`, `MEMORY USAGE`, `OBJECT IDLETIME`, `OBJECT FREQ` (under an LFU policy, as in Redis),
and `CONFIG GET maxmemory*`.

### Telemetry

With telemetry on, the controller exports:

| Instrument | Meaning |
|---|---|
| `pepperx.memory.used_bytes` | Accounted bytes |
| `pepperx.memory.limit_bytes` | The resolved limit |
| `pepperx.memory.rss_bytes` | Process working set |
| `pepperx.memory.keys` | Keys, by container and value type |
| `pepperx.memory.evictions`, `pepperx.memory.evicted_bytes` | Evictions, by policy |
| `pepperx.memory.oom_rejections` | Refused writes |
| `pepperx.memory.expired_keys`, `pepperx.memory.expired_fields` | Active and lazy expiry |
| `pepperx.memory.keyspace.hits`, `pepperx.memory.keyspace.misses` | Key lookups |

Eviction passes and active-expiry passes are traced as spans; individual Memory-mode commands get no
span beyond the RESP command span. The Grafana dashboard `pepperx-memory.json` (in
`docker/grafana/dashboards/`) charts these, and the overview dashboard shows the mode. Eviction
pressure and OOM refusals also produce rate-limited log lines. See [`TELEMETRY.md`](TELEMETRY.md).

---

## Analytics in Memory mode

A Memory controller records analytics like a Durable controller (request counts, latency, throughput, gauges,
slow requests, and top keys for every protocol; see [ANALYTICS.md](ANALYTICS.md)), but keeps the
rollups in process memory instead of PostgreSQL.

- **Separate from the memory limit.** Analytics memory is bounded by `Analytics.MemoryMaxBytes`
  (default 64 MiB, 1 MiB to 4 GiB) and is not counted against `Storage.Memory.MaxMemoryBytes`, the
  same rule as request history. Recording analytics can never evict a key or cause an `OOM` refusal.
- **Reported separately.** `GET /v1.0/admin/memory` shows `AnalyticsBytes` and `AnalyticsMaxBytes`
  beside the request-history counts, and the analytics catalog
  (`GET /v1.0/admin/analytics/catalog`) shows `StoredBytes` and `MaxBytes`.
- **When the bound is reached**, the oldest 1-minute buckets are dropped first, then 15-minute, hour,
  and six-hour buckets, so the long ranges survive longest. Slow requests are kept to at most 1,000
  entries.
- **Lost on restart**, like the data. A restarted controller starts with empty charts.
- **Mode-specific gauges.** A Memory controller samples `MemoryLimitBytes`, `MemoryUsedBytes`,
  `MemoryRssBytes`, and the keyspace counters (hits, misses, evictions, expirations, `OOM`
  rejections); the disk, database, and cache gauges belong to Durable mode and stay empty.

To turn analytics off on a Memory controller, set `Analytics.Enabled` to `false` in the settings file or
with `PUT /v1.0/admin/settings` (`AnalyticsEnabled`), or start it with
`PEPPERX_ANALYTICS_ENABLED=false`.

---

## Sizing and operating

1. **Leave headroom between the limit and the machine.** The limit covers accounted bytes only. The
   runtime, garbage collector, connection buffers, request history, and search indexes need memory
   too. With `MaxMemoryBytes: 0` the controller takes 75% of what the .NET runtime may use. In a container
   the runtime itself is capped at 75% of the cgroup limit, so a `2g` container gets a data limit of
   about 1.1 GiB. If you set an exact limit, keep it well below the container's memory limit,
   or the kernel can kill the process before the controller evicts.
2. **Compare `used_memory` and `used_memory_rss` under real load.** The accounting is an estimate.
   If `mem_fragmentation_ratio` stays high, lower the limit.
3. **Estimate a dataset** by writing a representative sample and reading `UsedBytes` and
   `BytesByType`, or by summing the formula above. Small strings cost about 120 bytes plus twice the
   key length plus the value.
4. **Pick the policy before the controller fills.** Under `noeviction`, a full controller refuses writes until
   you delete keys or raise the limit.
5. **Watch `OomRejections` and `EvictedKeys`.** A steady rise in either means the limit is too low for
   the workload.
6. **Keep large objects on Durable mode.** `Storage.Memory.MaxObjectBytes` defaults to 512 MiB;
   payloads that size sit in memory alongside everything else.
7. **Plan for loss.** Anything you need after a restart has to be re-created from its source, or
   exported through the API before the process stops.

---

## Running it in Docker

`docker/compose.memory.yaml` runs one Memory controller with its own dashboard, on ports that do not clash
with the Durable stack:

```bash
cd docker
docker compose -f compose.memory.yaml up -d
redis-cli -p 6381 INFO memory
```

It sets `PEPPERX_MODE=Memory`, mounts `docker/config/memory.json`, and sizes the container with
`mem_limit` from `PEPPERX_MEMORY_LIMIT` (default `2g`). `PEPPERX_MEMORY_MAX_BYTES` and
`PEPPERX_MEMORY_EVICTION_POLICY` pass through to the controller. The `telemetry` profile starts the stack's
own collector, Prometheus, Tempo, Loki, and Grafana. Ports, variables, and running beside the Durable
stack are in [`docker/README.md`](../docker/README.md#memory-mode).

---

## Moving a workload from Redis

1. **Check the command list.** Every command family a Redis 8 application uses is implemented,
   including the Redis 8 types, the Query Engine, and Lua scripts and functions
   ([`SCRIPTING.md`](SCRIPTING.md)). `WAIT`, `MIGRATE`, `SWAPDB`, and cluster commands are not. [`RESP_API.md`](RESP_API.md) has the full list.
2. **Map databases.** `SELECT n` addresses the container `resp{n}` (or a container assigned that
   RESP index), with `Resp.DatabaseCount` databases (16 by default). Keys in different databases are
   in different containers, visible over REST and S3 under those names.
3. **Copy the data with `DUMP` and `RESTORE`.** PepperX reads and writes Redis's serialization
   format (RDB value encoding with its version and CRC64 footer) for every type, including JSON,
   Bloom, Cuckoo, Count-min, Top-K, t-digest, time series, and vector sets. A script that runs
   `SCAN`, then `DUMP` and `PTTL` on Redis and `RESTORE key ttl payload REPLACE` on PepperX copies a
   dataset key by key:

   ```python
   import redis

   src = redis.Redis(host="redis-host", port=6379, db=0)
   dst = redis.Redis(host="pepperx-host", port=6379, db=0)

   for key in src.scan_iter(count=1000):
       payload = src.dump(key)
       if payload is None:
           continue
       ttl = src.pttl(key)
       dst.restore(key, ttl if ttl > 0 else 0, payload, replace=True)
   ```

   Search indexes are not keys and do not travel with `DUMP`; re-run `FT.CREATE` on PepperX and it
   indexes the restored data. A restored time series has no compaction rules (Redis's `DUMP` does not
   include them); re-create them with `TS.CREATERULE`. PepperX cannot load an `.rdb` or AOF file.
4. **Set the limit and policy** to match Redis's `maxmemory` and `maxmemory-policy`. Run
   `CONFIG SET notify-keyspace-events` (or set `Resp.NotifyKeyspaceEvents`) if the application uses
   keyspace notifications.
5. **Point the clients at PepperX** and run your test suite. Client libraries need no changes beyond
   the address.

---

## Differences from Redis

What a Redis user is most likely to meet in Memory mode:

- **No persistence, by design.** No RDB, no AOF, no `SAVE` or `BGSAVE`. `INFO persistence` reports
  `pepperx_persistence:disabled`. Use Durable mode for data that must survive a restart.
- **No replication, no Redis Cluster, one controller.** See [Single node only](#single-node-only).
- **Not supported:** `WAIT` and `WAITAOF`, `MEMORY STATS` (only
  `MEMORY USAGE`), the `lrm` eviction policies, `MONITOR`, `ACL`, `MODULE`, and the other commands
  listed in [`RESP_API.md`](RESP_API.md).
- **Lua scripts** hold their database while they run, not the whole server, and have limits for time, memory, and commands.
  Their own memory (`Resp.Scripting.MaxTotalMemoryBytes`, 512 MiB) is not part of `used_memory`. Function libraries are gone
  after a restart unless they are files in `Resp.Scripting.FunctionDirectory`. See [`SCRIPTING.md`](SCRIPTING.md).
- **Memory is accounted, not measured.** `used_memory` is the formula above, not allocator bytes, so
  the point at which eviction starts differs from Redis for the same data: PepperX holds more keys
  under the same limit. See [Compared with Redis's accounting](#compared-with-rediss-accounting).
- **`HINCRBYFLOAT` and `INCRBYFLOAT`** add in decimal where Redis uses long double, so only
  results beyond about 7.9e28 can differ, in the last digits.
- **`stream-node-max-entries`** and **`stream-node-max-bytes`** are read live, as in Redis, but
  changing either also re-lays existing streams for approximate trimming, `XINFO`, and `DUMP`, where
  Redis keeps the node boundaries it already has. `CONFIG SET stream-node-max-entries` accepts 0 to
  1,000,000 (Redis accepts any non-negative 64-bit value); `stream-node-max-bytes` accepts what Redis
  does.
- **`SPOP` and `SRANDMEMBER` with a count** take time proportional to the set's size.
- **Keyspace notification flags** `o`, `c`, and `m` are accepted but produce no events.
- **A large JSON write** may briefly overcommit memory while the document settles to its final size.

Durable mode has its own list of differences in [`RESP_API.md`](RESP_API.md) and
[`DATA_TYPES.md`](DATA_TYPES.md).

---

## See also

- [`DATA_TYPES.md`](DATA_TYPES.md): every data type, its JSON envelope, and the command interface
- [`RESP_API.md`](RESP_API.md): RESP commands, modes, and deviations
- [`REST_API.md`](REST_API.md): the memory, settings, and restart routes
- [`BACKUPS.md`](BACKUPS.md): backups (Durable mode)
- [`SNAPSHOTS.md`](SNAPSHOTS.md): container snapshots and clones, in both modes
- [`TELEMETRY.md`](TELEMETRY.md): metrics, traces, and dashboards
- [`docker/README.md`](../docker/README.md): the Memory-mode compose stack
