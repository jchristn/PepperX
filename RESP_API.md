# PepperX RESP API

PepperX speaks the Redis Serialization Protocol, so any Redis client — `redis-cli`,
StackExchange.Redis, `redis-py`, `ioredis`, `go-redis` — can read and write PepperX objects with no
PepperX-specific code.

This is a **string keyspace over durable storage**, not a Redis replacement. Values are persisted as
immutable extents on disk and indexed in PostgreSQL, the same objects the other four protocols see.
That makes them durable and searchable, and it makes this much slower than an in-memory cache. Do not
put PepperX on a hot cache path expecting Redis latency.

Default port: **6379**.

---

## Contents

- [Mapping onto PepperX concepts](#mapping-onto-pepperx-concepts)
- [Connecting](#connecting)
- [Supported commands](#supported-commands)
- [What is not supported](#what-is-not-supported)
- [Notes on semantics](#notes-on-semantics)

---

## Mapping onto PepperX concepts

| Redis | PepperX |
|---|---|
| Database index `n` (`SELECT n`) | Container named `resp{n}` |
| Key | Object key |
| String value | Extent payload |

`SELECT 0` targets the container `resp0`, `SELECT 3` targets `resp3`, and so on up to
`Resp.DatabaseCount` (16 by default). The prefix is configurable via `Resp.ContainerPrefix`.

Containers are created on first write. A `GET` against a database whose container does not exist
returns a nil reply rather than an error, which is what a Redis client expects from a missing key.

### Addressing an arbitrarily named container

Redis addresses databases by **integer only** — `SELECT <n>` — so a client such as RedisInsight can
never send a container *name*. By default an index therefore resolves to `{prefix}{index}`, and names
like `foo` or `bar` are unreachable over RESP (use REST, S3, or the dashboard for those).

When you want a specific index to reach a specific named container, assign that container a **RESP
database index** — a property of the container, stored in the metadata database. A Redis client that
issues `SELECT n` with a container's assigned index then addresses that container; every index no
container has claimed still resolves to `resp{index}`.

Assign it over REST (or in the dashboard, or at create time):

```bash
# Make SELECT 5 address the container "foo"
curl -X PUT http://localhost:8000/v1.0/containers/foo/resp-index \
  -H 'Content-Type: application/json' -d '{"Index":5}'

# Clear the mapping
curl -X PUT http://localhost:8000/v1.0/containers/foo/resp-index \
  -H 'Content-Type: application/json' -d '{"Index":null}'
```

The index is **unique across containers** — the database enforces it, so claiming an index another
container already holds fails with `409 Conflict`. A negative index is rejected with `400`. The index
must also be within `Resp.DatabaseCount` (16 by default) to be selectable by a client. In RedisInsight,
pick database index `5` and you are working in `foo`. See
[`REST_API.md`](REST_API.md#put-v10containerscontainerresp-index) for the full endpoint.

Objects written over RESP carry no labels and no metadata object, but they are ordinary PepperX
objects: visible over REST, listed in the dashboard, and searchable by key prefix.

---

## Connecting

### redis-cli

```bash
redis-cli -p 6379

127.0.0.1:6379> SELECT 0
OK
127.0.0.1:6379> SET greeting "hello from RESP"
OK
127.0.0.1:6379> GET greeting
"hello from RESP"
127.0.0.1:6379> STRLEN greeting
(integer) 15
127.0.0.1:6379> KEYS *
1) "greeting"
```

### redis-py

```python
import redis

client = redis.Redis(host="localhost", port=6379, db=0, decode_responses=True)
client.set("metrics:cpu", "0.42")
print(client.get("metrics:cpu"))
print(client.dbsize())
```

### StackExchange.Redis

```csharp
using ConnectionMultiplexer redis = await ConnectionMultiplexer.ConnectAsync("localhost:6379");
IDatabase db = redis.GetDatabase(0);

await db.StringSetAsync("metrics:cpu", "0.42");
string? value = await db.StringGetAsync("metrics:cpu");
```

Some clients probe with `CLUSTER` or `CONFIG` commands at connect time. PepperX answers the handshake
commands (`HELLO`, `PING`, `CLIENT`, `COMMAND`, `CONFIG GET`, `INFO`) with enough to satisfy them.

---

## Supported commands

### Connection

| Command | Notes |
|---|---|
| `PING [message]` | |
| `ECHO message` | |
| `HELLO [protover]` | RESP2 and RESP3 |
| `SELECT index` | Switches container |
| `CLIENT ID` / `CLIENT GETNAME` / `CLIENT SETNAME` | |
| `COMMAND` / `CONFIG GET` / `INFO` | Minimal replies, for client handshakes |
| `QUIT` | |

### Strings

| Command | Notes |
|---|---|
| `GET key` | |
| `SET key value [NX \| XX] [GET] [EX s \| PX ms \| EXAT ts \| PXAT ts-ms \| KEEPTTL]` | Redis semantics; see [Expiry](#expiry) |
| `SETNX key value` | |
| `SETEX key seconds value` / `PSETEX key milliseconds value` | |
| `GETEX key [EX s \| PX ms \| EXAT ts \| PXAT ts-ms \| PERSIST]` | |
| `GETSET key value` | Clears the TTL, as in Redis |
| `GETDEL key` | |
| `MGET key [key ...]` | |
| `MSET key value [key value ...]` | Clears the TTL of each key, as in Redis |
| `STRLEN key` | |
| `INCR` / `DECR` / `INCRBY` / `DECRBY` / `INCRBYFLOAT` | Compare-and-swap; see below. Keeps the key's TTL |

### Keyspace

| Command | Notes |
|---|---|
| `EXISTS key [key ...]` | |
| `DEL key [key ...]` / `UNLINK key [key ...]` | `UNLINK` is a synonym; deletes are not lazy |
| `TYPE key` | Always `string` or `none` |
| `KEYS pattern` | Glob matching |
| `SCAN cursor [MATCH pattern] [COUNT n]` | Cursor-based iteration |
| `DBSIZE` | Objects in the current container |
| `FLUSHDB` | **Deletes every object in the current container** |

### Expiry

| Command | Notes |
|---|---|
| `EXPIRE key seconds [NX \| XX \| GT \| LT]` / `PEXPIRE key milliseconds [...]` | |
| `EXPIREAT key unix-seconds [...]` / `PEXPIREAT key unix-milliseconds [...]` | |
| `PERSIST key` | |
| `TTL key` / `PTTL key` | `-2` missing, `-1` no expiry |
| `EXPIRETIME key` / `PEXPIRETIME key` | `-2` missing, `-1` no expiry |

Expiry follows Redis semantics, and the test suite holds PepperX to them: one command script runs
against PepperX and against a real Redis 7.4, and every reply must match.

- `NX` sets only when the key has no expiry, `XX` only when it has one, `GT` only when the new time is
  later, `LT` only when it is earlier. A key with no expiry counts as an infinite TTL, so `GT` never
  sets it and `LT` always does. `NX` with any other option, and `GT` with `LT`, are errors with the
  Redis messages.
- A time at or before now (`EXPIRE key 0`, a negative `PEXPIRE`, a past `EXPIREAT`) expires the key at
  once and returns `1`. `SET ... EXAT` with a past time replies `OK` and the key is gone.
- `SET` without `KEEPTTL`, `GETSET`, and `MSET` replace the value and clear the TTL. `SET ... KEEPTTL`
  and the `INCR` family keep it.
- `EX`/`PX`/`SETEX` with zero or a negative amount fail with `ERR invalid expire time in '<command>'
  command`, as in Redis.
- An expired key is gone immediately for every command (`GET` is nil, `EXISTS` is 0, `DEL` returns 0,
  `KEYS`/`SCAN`/`DBSIZE` skip it) and on every other protocol, even before the background sweeper
  removes it.

Expiry is stored on the object itself, so a TTL set over RESP is visible over REST
(`x-pepperx-expires-utc`), S3 (`x-amz-meta-pepperx-expires-utc`), WebSockets, and MCP, and vice versa.
A container's default TTL (`PUT /v1.0/containers/{container}/default-ttl`) applies to a `SET` without
an expiry option, just as it does to a write on any other protocol.

Times are evaluated against the PostgreSQL server's clock, which every node shares. `TTL` is computed
on the node from that stored time, so a node whose clock is off reports a skewed remaining time but
never changes when the key actually expires.

---

## What is not supported

### Data types

Only strings. Lists, hashes, sets, sorted sets, streams, bitmaps, HyperLogLog, and geospatial types
are not implemented — a PepperX value is an opaque byte payload, and modeling server-side data
structures over immutable extents would mean rewriting the whole extent on every element mutation.

### Server features

Pub/sub, transactions (`MULTI`/`EXEC`), Lua scripting, `WATCH`, blocking commands, replication,
cluster mode, keyspace notifications, and persistence commands (`SAVE`, `BGSAVE`) are not
implemented. For change notifications (including expirations), subscribe over the
[WebSocket API](WEBSOCKETS_API.md#notifications) instead. `INFO` reports zero for the keyspace
`keys`/`expires` counts; use `DBSIZE` for the key count.

---

## Notes on semantics

### Values are size-capped

`Resp.MaxValueBytes` (64 MiB by default) bounds a single value. Larger payloads belong on the REST or
S3 surface, which stream rather than buffering the value in the protocol layer.

### The INCR family is compare-and-swap, not atomic

Redis increments in memory under a single-threaded loop. PepperX has to read the extent, compute, and
write a new one, and other nodes may be doing the same thing to the same key. The implementation
reads, computes, and writes conditionally on the value not having changed, retrying up to
`Resp.CasRetryCount` times (8 by default) before returning an error.

The result is correct under contention but not free, and a caller hammering one counter from many
connections will see occasional failures rather than unbounded waiting. If you need a high-rate
counter, this is the wrong store for it.

### FLUSHDB is a real delete

There is no in-memory dataset to drop. `FLUSHDB` deletes every object in the container, going through
the same tombstone-and-drain path as any other delete. On a large container it takes time proportional
to the object count.

### Keys are not namespaced beyond the container

A RESP key maps directly to an object key inside `resp{n}`. Colon-delimited conventions like
`user:1000:profile` work exactly as they do in Redis — they are just keys — and are visible over REST
as objects with that literal key.

---

## See also

- [`REST_API.md`](REST_API.md) — labels, tags, metadata objects, and search
- [`S3_API.md`](S3_API.md) · [`WEBSOCKETS_API.md`](WEBSOCKETS_API.md) · [`MCP_API.md`](MCP_API.md)
