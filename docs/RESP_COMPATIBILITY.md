# PepperX RESP Compatibility

This document lists how far PepperX's RESP listener goes in implementing Redis: every Redis command family and how
much of it PepperX answers, what behaves differently, what is not supported, and every command PepperX adds that
Redis does not have. It is a summary. The full reference is [`RESP_API.md`](RESP_API.md), and this document links to
it rather than repeating it.

PepperX answers as Redis 8.12.1. Its command table is built from that version's `COMMAND INFO` and `COMMAND DOCS`
replies (`src/PepperX.Core/Resp/Metadata/`), and the same table drives dispatch, arity errors, key extraction, and the
`denyoom` check, so `COMMAND`, `COMMAND LIST`, and `COMMAND DOCS` on a running controller list exactly what it runs.
To see the list yourself:

```
redis-cli -p 6379 COMMAND LIST
redis-cli -p 6379 COMMAND DOCS PEPPERX.SNAPSHOT.SELECT
```

---

## Contents

- [Summary](#summary)
- [Protocol and connection](#protocol-and-connection)
- [Command families](#command-families)
- [Subcommands not implemented](#subcommands-not-implemented)
- [Commands not supported](#commands-not-supported)
- [Behavior that differs from Redis](#behavior-that-differs-from-redis)
- [Keys that are not file paths](#keys-that-are-not-file-paths)
- [Commands beyond Redis](#commands-beyond-redis)
  - [`PEPPERX.SELECT`](#pepperxselect)
  - [`PEPPERX.SNAPSHOT.SELECT`](#pepperxsnapshotselect)
  - [`PEPPERX.SCRIPTCONTEXT`](#pepperxscriptcontext)
  - [`PEPPERX.SCRIPTDENIALS`](#pepperxscriptdenials)
- [Other additions beyond Redis](#other-additions-beyond-redis)
- [Through Warden](#through-warden)

---

## Summary

| | Count |
|---|---|
| Top-level commands in Redis 8.12.1's table (core and the bundled Redis 8 modules) | 461 |
| Of those, answered by PepperX | 389 |
| Of those, not supported (they answer as an unknown command) | 72 |
| Commands PepperX adds (`PEPPERX.*`) | 4 |

Every core Redis type and every Redis 8 type is implemented in both [modes](RESP_API.md#modes) with the same
replies: strings, bitmaps, HyperLogLog, hashes, lists, sets, sorted sets, geospatial indexes, streams, JSON, Bloom and
Cuckoo filters, Count-min sketches, Top-K, t-digest, time series, and vector sets, with the Query Engine (`FT.*`),
transactions, pub/sub, keyspace notifications, blocking commands, and Lua scripts and functions. What is left out is
replication, cluster, persistence and administration commands, and the Redis 8.12 additions listed under
[Commands not supported](#commands-not-supported).

Support levels used below:

| Level | Meaning |
|---|---|
| **Complete** | Every command Redis 8.12.1 has in the family, with Redis's replies and errors. Mode-specific costs and the listed differences may apply |
| **Partial** | Some commands or subcommands of the family are not implemented; they are named |
| **None** | No command of the family is implemented |

---

## Protocol and connection

| Area | Support | Notes |
|---|---|---|
| RESP2 and RESP3 | Complete | `HELLO 2` and `HELLO 3`, with RESP3 push frames for pub/sub. See [Protocol notes](RESP_API.md#protocol-notes) |
| `HELLO` reply | Complete | Reports `server redis`, `version 8.12.1`, `mode standalone`, `role master`, and no modules |
| `AUTH` | Complete, no password | The controller has no password: it behaves as Redis's `default` user with `nopass`, so `AUTH default <anything>` answers `OK`, another user answers `WRONGPASS`, and `AUTH <password>` alone answers Redis's "called without any password configured" error. Authentication is [Warden's](#through-warden) job |
| Databases (`SELECT n`) | Complete, mapped | Database `n` is the container `resp{n}`, or the container assigned index `n`. `Resp.DatabaseCount` (16 by default, 1 to 256). See [Mapping onto PepperX concepts](RESP_API.md#mapping-onto-pepperx-concepts) |
| Cluster protocol | None | Standalone only: `INFO cluster` reports `cluster_enabled:0`, and cluster clients fail when they connect. See [Clients that default to cluster mode](RESP_API.md#clients-that-default-to-cluster-mode) |
| Inline commands, pipelining | Complete | |
| PROXY protocol v2 | Addition | For a TCP load balancer in front of the listener. See [Behind a TCP load balancer](RESP_API.md#behind-a-tcp-load-balancer-proxy-protocol-v2) |
| TLS | None on a controller | Terminate TLS at Warden or a load balancer |
| Keys | Complete, with refusals | Byte strings, compared byte for byte, in both modes. Since 0.7.0 a key must also be a file path, so the empty key, NUL, and the other forms in [Keys that are not file paths](#keys-that-are-not-file-paths) are refused, unlike Redis. Durable mode caps a key at `Storage.MaxKeyBytes` (1024 bytes by default). See [Keys and values](RESP_API.md#keys-and-values) |
| Bulk argument size | Complete | `Resp.MaxValueBytes` (64 MiB by default), reported as `proto-max-bulk-len` |

---

## Command families

The families are the `group` values of Redis 8.12.1's `COMMAND DOCS`. The commands of each family are listed in
[Command families](RESP_API.md#command-families) of `RESP_API.md`, with every behavior note.

| Family | Commands in Redis 8.12.1 | Answered | Support | Differences and notes |
|---|---|---|---|---|
| Connection (`AUTH`, `CLIENT`, `ECHO`, `HELLO`, `PING`, `QUIT`, `RESET`, `SELECT`) | 8 | 8 | Partial: `CLIENT` subcommands | [Connection](RESP_API.md#connection). Missing `CLIENT` subcommands are [below](#subcommands-not-implemented) |
| Server | 32 | 9 (`COMMAND`, `CONFIG`, `DBSIZE`, `FLUSHALL`, `FLUSHDB`, `INFO`, `LASTSAVE`, `MEMORY`, `TIME`) | Partial | [Server](RESP_API.md#server). `CONFIG SET` changes one controller and is not saved; `MEMORY USAGE` is the only `MEMORY` subcommand; `LASTSAVE` is the controller's start time |
| Generic (keys, expiry, `DUMP`, `RESTORE`, `SORT`, `SCAN`) | 30 | 26 | Partial: no `BLESS`, `MIGRATE`, `WAIT`, `WAITAOF` | [Keys](RESP_API.md#keys), [Expiry](RESP_API.md#expiry), [DUMP and RESTORE](RESP_API.md#dump-and-restore) |
| String | 26 | 26 | Complete | [Strings](RESP_API.md#strings). `INCRBYFLOAT` adds in decimal |
| Bitmap | 8 | 8 | Complete | [Bitmaps and bitfields](RESP_API.md#bitmaps-and-bitfields) |
| HyperLogLog | 5 | 3 | Partial: no `PFDEBUG`, `PFSELFTEST` | [HyperLogLog](RESP_API.md#hyperloglog). Redis's exact representation and estimator |
| Hash, with field expiry | 29 | 28 | Partial: no `HIMPORT` | [Hashes](RESP_API.md#hashes) |
| List, with blocking forms | 24 | 24 | Complete | [Lists](RESP_API.md#lists) |
| Set, with member expiry | 29 | 29 | Complete | [Sets](RESP_API.md#sets) |
| Sorted set, with blocking forms | 38 | 38 | Complete | [Sorted sets](RESP_API.md#sorted-sets) |
| Geo | 10 | 10 | Complete | [Geospatial](RESP_API.md#geospatial) |
| Stream | 20 | 18 | Partial: no `XCFGSET`, `XIDMPRECORD` | [Streams](RESP_API.md#streams) |
| Pub/sub | 9 | 9 | Complete | [Pub/sub](RESP_API.md#pubsub), [Keyspace notifications](RESP_API.md#keyspace-notifications) |
| Transactions | 5 | 5 | Complete | [Transactions](RESP_API.md#transactions) |
| Scripting (`EVAL`, `EVALSHA`, the `_RO` forms, `SCRIPT`, `FUNCTION`, `FCALL`, `FCALL_RO`) | 8 | 8 | Complete | [Lua scripts](RESP_API.md#lua-scripts), [`SCRIPTING.md`](SCRIPTING.md). `Resp.Scripting.Enabled` false removes them |
| Cluster (`CLUSTER`, `ASKING`, `READONLY`, `READWRITE`) | 4 | 0 | None | |
| Array (`AR*`, new in Redis 8.12) | 18 | 0 | None | |
| JSON (`JSON.*`) | 25 | 25 | Complete | [JSON](RESP_API.md#json) |
| Bloom filter (`BF.*`) | 11 | 11 | Complete | [Bloom and Cuckoo filters](RESP_API.md#bloom-and-cuckoo-filters) |
| Cuckoo filter (`CF.*`) | 14 | 14 | Complete | Same section |
| Count-min sketch (`CMS.*`) | 6 | 6 | Complete | [Count-min, Top-K, and t-digest](RESP_API.md#count-min-top-k-and-t-digest) |
| Top-K (`TOPK.*`) | 7 | 7 | Complete | Same section |
| t-digest (`TDIGEST.*`) | 14 | 14 | Complete | Same section |
| Time series (`TS.*`) | 21 | 21 | Complete | [Time series](RESP_API.md#time-series). The cluster commands `TIMESERIES.CLUSTERSET` and `TIMESERIES.REFRESHCLUSTER` are not supported |
| Vector sets (`V*`) | 13 | 13 | Complete | [Vector sets](RESP_API.md#vector-sets) |
| Query Engine (`FT.*`) | 41 | 29 | Partial | [Query Engine](RESP_API.md#query-engine), [`SEARCH.md`](SEARCH.md). Not supported: the legacy document commands (`FT.ADD`, `FT.SAFEADD`, `FT.GET`, `FT.MGET`, `FT.DEL`, `FT.DROP`), the internal `FT._*IFNX` and `FT._*IFX` commands, `_FT.CONFIG`, `_FT.DEBUG`, `SEARCH.CLUSTERINFO`, and `SEARCH.CLUSTERREFRESH`. `FT.SUGADD`, `FT.SUGDEL`, `FT.SUGGET`, and `FT.SUGLEN` are in the table but refused with `ERR the FT.SUG* suggestion dictionaries are not supported`; `FT.SYNADD` replies as Redis does (`No longer supported, use FT.SYNUPDATE`) |

Indexes are per container, so `FT.CREATE` works only in database 0, as in Redis, and the other `FT.*` commands see
database 0's indexes only from database 0.

---

## Subcommands not implemented

A subcommand that is not implemented answers Redis's `ERR unknown subcommand '<name>'. Try <COMMAND> HELP.`

| Command | Implemented | Not implemented |
|---|---|---|
| `CLIENT` | `GETNAME`, `HELP`, `ID`, `INFO`, `LIST`, `NO-EVICT`, `NO-TOUCH`, `SETINFO`, `SETNAME`, `UNBLOCK` | `CACHING`, `GETREDIR`, `KILL`, `PAUSE`, `REPLY`, `TRACKING`, `TRACKINGINFO`, `UNPAUSE` |
| `CONFIG` | `GET`, `HELP`, `RESETSTAT`, `SET` | `REWRITE` |
| `MEMORY` | `USAGE` | `DOCTOR`, `HELP`, `MALLOC-STATS`, `PURGE`, `STATS` |
| `SCRIPT` | `DEBUG`, `EXISTS`, `FLUSH`, `HELP`, `KILL`, `LOAD` | None, but `SCRIPT DEBUG` accepts only `NO` (`OK`); `YES` and `SYNC` answer `ERR PepperX has no script debugger` |

`COMMAND`, `FUNCTION`, `PUBSUB`, `OBJECT`, `XGROUP`, `XINFO`, `FT.CONFIG`, and `FT.CURSOR` have every subcommand
Redis 8.12.1 has.

---

## Commands not supported

These 72 commands are not in PepperX's table. Each answers exactly as Redis answers an unknown command,
`ERR unknown command '<cmd>', with args beginning with: ...`, and `COMMAND INFO` returns nil for it. The reasons are in
[Not supported](RESP_API.md#not-supported).

| Area | Commands |
|---|---|
| Replication and durability waits | `WAIT`, `WAITAOF`, `REPLICAOF`, `SLAVEOF`, `FAILOVER`, `ROLE`, `PSYNC`, `SYNC`, `REPLCONF` |
| Cluster | `CLUSTER`, `ASKING`, `READONLY`, `READWRITE`, `RESTORE-ASKING`, `MIGRATE`, `TRIMSLOTS`, `SEARCH.CLUSTERINFO`, `SEARCH.CLUSTERREFRESH`, `TIMESERIES.CLUSTERSET`, `TIMESERIES.REFRESHCLUSTER` |
| Persistence | `SAVE`, `BGSAVE`, `BGREWRITEAOF`, `BACKUP` |
| Administration | `ACL`, `MODULE`, `MONITOR`, `DEBUG`, `SHUTDOWN`, `SWAPDB`, `LATENCY`, `SLOWLOG`, `HOTKEYS`, `LOLWUT` |
| Arrays (Redis 8.12) | `ARCOUNT`, `ARDEL`, `ARDELRANGE`, `ARGET`, `ARGETRANGE`, `ARGREP`, `ARINFO`, `ARINSERT`, `ARLASTITEMS`, `ARLEN`, `ARMGET`, `ARMSET`, `ARNEXT`, `AROP`, `ARRING`, `ARSCAN`, `ARSEEK`, `ARSET` |
| Other Redis 8.12 additions | `BLESS`, `HIMPORT`, `XCFGSET`, `XIDMPRECORD` |
| HyperLogLog internals | `PFDEBUG`, `PFSELFTEST` |
| Query Engine, legacy and internal | `FT.ADD`, `FT.SAFEADD`, `FT.GET`, `FT.MGET`, `FT.DEL`, `FT.DROP`, `FT._CREATEIFNX`, `FT._ALTERIFNX`, `FT._DROPIFX`, `FT._DROPINDEXIFX`, `FT._ALIASADDIFNX`, `FT._ALIASDELIFX`, `_FT.CONFIG`, `_FT.DEBUG` |

With `Resp.Scripting.Enabled` false, `EVAL`, `EVALSHA`, `EVAL_RO`, `EVALSHA_RO`, `SCRIPT`, `FCALL`, `FCALL_RO`,
`FUNCTION`, `PEPPERX.SCRIPTCONTEXT`, and `PEPPERX.SCRIPTDENIALS` leave the table too and answer as unknown commands.

---

## Behavior that differs from Redis

Everything not listed in [Differences from Redis](RESP_API.md#differences-from-redis) is intended to match Redis
8.12.1, and the [parity suites](RESP_API.md#how-parity-is-tested) check it against a pinned Redis under RESP2 and RESP3.
The differences, by area:

| Area | Difference | Details |
|---|---|---|
| Keys | Since 0.7.0 every key is a file path: the empty key, NUL, `a//b`, a leading `/`, a `.` or `..` part, a part over 255 bytes, and file/folder clashes are refused | [Keys that are not file paths](#keys-that-are-not-file-paths) |
| Numbers | `INCRBYFLOAT` and `HINCRBYFLOAT` add in decimal (28 digits), so `0.1` plus `0.2` is `0.3`; beyond about 7.9e28 as 64-bit doubles | [Strings](RESP_API.md#strings) |
| Expiry | The latest expiry is the end of the year 9999; a later one is stored as that moment | [Expiry](RESP_API.md#expiry) |
| Encodings | `SADD` and `ZADD` do not use the argument count as a size hint, and a list is modelled as one quicklist node; both only affect `OBJECT ENCODING` | [Sets](RESP_API.md#sets) |
| Sets | `SPOP` and `SRANDMEMBER` with a count are O(set size); `SUNIONCARD ... APPROX` counts exactly; expired members are removed as soon as a command reads the set | [Sets](RESP_API.md#sets) |
| Random counts | `SRANDMEMBER`, `HRANDFIELD`, `ZRANDMEMBER`, and `VRANDMEMBER` refuse a count below -1,073,741,823 | [Differences from Redis](RESP_API.md#differences-from-redis) |
| Geo, vector sets | Off Linux the last digit of a distance can differ; ties may reorder under `COUNT`; `VSIM` ties may reorder and `NOQUANT` scores differ by one unit in the last place | [Geospatial](RESP_API.md#geospatial), [Vector sets](RESP_API.md#vector-sets) |
| Time series | Rules work in every database; `EMPTY` makes at most 67,108,864 rows per series | [Time series](RESP_API.md#time-series) |
| Probabilistic | `CF.COMPACT` is saved and versioned although Redis flags it read-only; `RESTORE` refuses a Top-K decay outside (0, 1] | [Bloom and Cuckoo filters](RESP_API.md#bloom-and-cuckoo-filters) |
| `DUMP` and `RESTORE` | A stream's `IDMP` state is not carried | [DUMP and RESTORE](RESP_API.md#dump-and-restore) |
| Query Engine | Indexes are per container; `FT.SUG*` is refused | [`SEARCH.md`](SEARCH.md#differences-from-redis) |
| Scripts and functions | A script holds its container or its keys, not the server; limits on time, memory, and commands; function libraries do not keep local variables between calls; no debugger and no bytecode | [Lua scripts](RESP_API.md#lua-scripts) |
| Keyspace notifications | Flags `o`, `c`, `m`, and the hash-field flags `S`, `T`, `I`, `V` are accepted and produce no events; a container with no database index publishes nothing | [Keyspace notifications](RESP_API.md#keyspace-notifications) |
| `CONFIG SET` | Not saved, and in Durable mode applies to one controller; `stream-node-max-entries` accepts 0 to 1,000,000 | [Server](RESP_API.md#server) |
| `CLIENT NO-EVICT` | Accepted, no effect | [Connection](RESP_API.md#connection) |
| Memory mode | `used_memory` is PepperX's accounting; no `lrm` eviction policies; a transaction over the memory limit is refused at `EXEC` | [`MEMORY_MODE.md`](MEMORY_MODE.md) |
| Durable mode | Some commands cost more (rank and index lookups, set algebra, string rewrites); `OBJECT FREQ` refused; `INFO keyspace` reports `expires=0`; pub/sub messages capped at 7,900 bytes; blocking fairness and `PUBSUB` counts are per controller; keys capped at `Storage.MaxKeyBytes` | [Semantics by mode](RESP_API.md#semantics-by-mode) |
| Versioned containers | Reads see current objects only; writes and deletes keep versions; RESP has no command that addresses a version | [Versioned containers](RESP_API.md#versioned-containers) |

Errors that only PepperX sends, beyond Redis's own:

| Error | When |
|---|---|
| `ERR invalid key '<key>': <reason>` | A command that writes or renames to a key that cannot be a file path. See [Keys that are not file paths](#keys-that-are-not-file-paths) |
| `ERR key exceeds Storage.MaxKeyBytes (1024 bytes) in Durable mode` | A command that creates or renames a key longer than the limit (the configured value is quoted) |
| `ERR Cannot write: policy '...' needs ...` / `ERR Cannot read object '...'` | Durable mode, too few storage nodes reachable. Nothing was stored; retry later |
| `ERR message exceeds 7900 bytes in Durable mode` | `PUBLISH` or `SPUBLISH` of a larger message |
| `ERR the FT.SUG* suggestion dictionaries are not supported` | `FT.SUGADD`, `FT.SUGDEL`, `FT.SUGGET`, `FT.SUGLEN` |
| `ERR FT.CREATE is not allowed in a script or MULTI in Durable mode: ...` | An `FT` command that changes indexes, inside a script or `MULTI`, in Durable mode |
| `ERR PepperX has no script debugger` | `SCRIPT DEBUG YES` or `SYNC` |
| `ERR invalid container name: ...` | [`PEPPERX.SELECT`](#pepperxselect) with a name that breaks the naming rules |
| `READONLY You can't write against a read only snapshot. ...` | A write in a [snapshot session](#pepperxsnapshotselect) |

---

## Keys that are not file paths

Since 0.7.0 every key is also a file path, on every protocol, RESP included (`archive/FILE_PROTOCOLS_PLAN.md` F15): the same
object is reachable as `a/b/c.txt` over REST, S3, NFS, and SMB, so a key has to be a name those protocols can hold.
Redis accepts any byte string as a key. PepperX refuses the forms below on purpose. This is a deliberate incompatibility
with Redis, not a gap that a later release will close.

| Refused key | Example | Reason in the reply |
|---|---|---|
| The empty key | `SET "" v` | `it is empty; name the object` |
| A NUL byte anywhere | `SET "a\x00b" v` | `it contains a NUL byte` |
| An empty part between two slashes | `SET a//b v` | `it has an empty part between two slashes; write 'a/b' or name the part` |
| A leading `/` | `SET /a v` | `it starts with '/'; keys are relative, write 'a/b'` |
| A `.` or `..` part | `SET a/./b v`, `SET a/.. v`, `SET . v` | `a part is '.' or '..'` |
| A part over 255 bytes (UTF-8) | `SET <300 bytes> v` | `part '<part>' is 300 bytes, over the 255-byte limit` |
| A key inside a key that holds a value | `SET a/b v` when `a` exists | `'a' is a file, so nothing can be inside it` |
| A key that is already a folder of other keys | `SET a v` when `a/b` exists | `'a' is a folder, so it cannot also be a file` |
| Content under a key ending in `/` | `SET a/ v` | `a key ending in '/' is a folder and cannot hold content` |

The reply is one error, `ERR invalid key '<key>': <reason>`, with the key shown printable (a NUL byte appears as
`\x00`, a long key is cut short with `...`). For example:

```
127.0.0.1:6379> SET logs//a.txt v
(error) ERR invalid key 'logs//a.txt': it has an empty part between two slashes; write 'a/b' or name the part
127.0.0.1:6379> SET "" v
(error) ERR invalid key '': it is empty; name the object
```

What it means for commands:

- **Writes and renames** to such a key (`SET`, `HSET`, `RPUSH`, `RENAME`, `COPY`, `RESTORE`, the `STORE` forms, and
  every other command that creates a key) fail with the error and change nothing.
- **Reads** of such a key (`GET`, `EXISTS`, `TYPE`, `TTL`, and the rest) find nothing, as for a missing key, because
  no such key can exist. Errors that name such a key reply as Redis does (an `XREADGROUP` on a missing NUL key answers
  `NOGROUP` with the key bytes up to the NUL), and `COMMAND GETKEYS` returns the key bytes, since neither writes a key.
- Keys made only of other bytes keep working as in Redis: invalid UTF-8, control bytes other than NUL, spaces, `:`,
  and any other character, as long as each `/`-separated part is a valid name.
- Keys stored by 0.6.x that broke these rules were renamed by the upgrade and are listed by
  `GET /v1.0/admin/key-renames`; see [Binary keys and the empty key](REST_API.md#binary-keys-and-the-empty-key).

Clients that store keys PepperX refuses (an empty key, a NUL byte, or a separator scheme with `//`) need their key
names changed before they move to PepperX. Clients that use `:` or single `/` separators are unaffected, except
for file/folder clashes such as `user` and `user/1` both holding values.

The [parity suites](RESP_API.md#how-parity-is-tested) list the Redis comparison cases that use these key forms as
skipped with the reason `Known incompatibility (F15): <form> is not a valid key in PepperX` instead of running them;
the refusals themselves are tested against PepperX alone.

---

## Commands beyond Redis

PepperX adds four commands, all named `PEPPERX.*` so they cannot collide with a Redis command. Each is in the command
table: `COMMAND INFO`, `COMMAND DOCS`, `COMMAND LIST`, and `COMMAND COUNT` include them, in lower case.

| Command | Arity | Flags | ACL categories | `COMMAND DOCS` group | Complexity |
|---|---|---|---|---|---|
| `pepperx.select` | 2 | `loading`, `stale`, `fast` | `@fast`, `@connection` | `connection` | O(1) |
| `pepperx.snapshot.select` | -2 | `loading`, `stale`, `noscript` | `@connection`, `@read` | `connection` | O(1) |
| `pepperx.scriptcontext` | 2 | `admin`, `noscript`, `loading`, `stale` | `@admin`, `@dangerous`, `@scripting` | `scripting` | O(N) where N is the size of the context |
| `pepperx.scriptdenials` | 1 | `admin`, `noscript`, `loading`, `stale` | `@admin`, `@dangerous`, `@scripting` | `scripting` | O(N) where N is the number of refused commands |

None of them can be called from a script: `redis.call` answers `ERR This Redis command is not allowed from script`.
A command sent with too few or too many arguments for its arity answers
`ERR wrong number of arguments for '<command>' command`.

### `PEPPERX.SELECT`

```
PEPPERX.SELECT <container>
```

Selects a container by name, as `SELECT n` selects one by index. Redis addresses databases by number only, so this is
how a client reaches a container that has no database index. Full description:
[Selecting a container by name](RESP_API.md#selecting-a-container-by-name-pepperxselect).

| Reply | When |
|---|---|
| `+OK` | The name is valid. The container is not looked up: it is created the first time a command uses it |
| `-ERR invalid container name: use 3 to 63 lowercase letters, digits, or hyphens, starting and ending with a letter or digit` | The name breaks the container naming rules. The selection stays as it was |

- The selection lasts until the next `PEPPERX.SELECT`, `SELECT`, or `RESET` (which returns to database 0). It also
  leaves a [snapshot session](#pepperxsnapshotselect).
- `Resp.DatabaseCount` does not apply: any number of containers can be selected.
- `CLIENT INFO` and `CLIENT LIST` add `container=<name>` after `db` while a name is selected.
- Inside `MULTI` it is queued and moves the commands queued after it to its container, as a queued `SELECT` does.
- StackExchange.Redis sends `SELECT <db>` after any command it does not know, which ends the selection; remove
  `SELECT` from its command map ([example](RESP_API.md#selecting-a-container-by-name-pepperxselect)).

### `PEPPERX.SNAPSHOT.SELECT`

```
PEPPERX.SNAPSHOT.SELECT <container> <snapshot>
PEPPERX.SNAPSHOT.SELECT NONE
```

Makes the connection read one snapshot of a container, read-only, instead of live
data. `<snapshot>` is the snapshot's name or its identifier (`snp_...`). `NONE` (any case) returns to live data.
Snapshots are taken over REST (`POST /v1.0/containers/{container}/snapshots`) and work in Durable and Memory modes (a Memory-mode snapshot is lost on restart).

```
127.0.0.1:6379> PEPPERX.SNAPSHOT.SELECT orders nightly-2026-12-19
OK
127.0.0.1:6379> HGET order:1001 status
"paid"
127.0.0.1:6379> HSET order:1001 status refunded
(error) READONLY You can't write against a read only snapshot. Use PEPPERX.SNAPSHOT.SELECT NONE to return to live data.
127.0.0.1:6379> PEPPERX.SNAPSHOT.SELECT NONE
OK
```

| Reply | When |
|---|---|
| `+OK` | The snapshot was found and is ready; the session now reads it. Or `NONE`: the session ended (also when there was none) |
| `-ERR Container '<container>' has no snapshot named '<snapshot>'.` | No such snapshot. The connection stays where it was, in its earlier snapshot session if it had one |
| `-ERR Snapshot '<name>' is <state>; only a ready snapshot can be read or used.`, and what to do | The snapshot is still being taken, or is being deleted |
| `-ERR snapshots are not available on this node` | The node keeps no snapshots. `Snapshots.Enabled` set to false stops new snapshots, not reads of existing ones |
| `-ERR syntax error` | One argument other than `NONE` |
| `-ERR wrong number of arguments for 'pepperx.snapshot.select' command` | No argument, or more than two |

The container is named by its PepperX name, independent of the connection's selected database or container, and the
selection is kept: `NONE` returns the connection to the database or container it had before. A snapshot of a container
that has since been deleted can still be read by the container's old name.

**In a session:**

| Command | Answer |
|---|---|
| A read of named keys (`GET`, `HGETALL`, `LRANGE`, `ZRANGE`, `XRANGE`, `JSON.GET`, `TS.RANGE`, `TYPE`, `TTL`, `EXISTS`, `DUMP`, and every other read command) | Answered from the snapshot, with the same reply it gives on live data. Keys written after the snapshot do not exist; keys deleted since do. `TTL` counts down to the key's absolute expiry, and a key whose expiry has passed is gone |
| `SCAN`, `KEYS`, `DBSIZE`, `RANDOMKEY` | Answered from the snapshot's list of keys. `SCAN` returns small cursors of its own (the session remembers at most 64; a cursor it does not know ends the scan with `0`), and `COUNT` is clamped to 1 to 1,000 |
| Any write (`SET`, `DEL`, `HSET`, `EXPIRE`, `FLUSHDB`, `FT.CREATE`, a blocking pop, and the rest) | `-READONLY You can't write against a read only snapshot. Use PEPPERX.SNAPSHOT.SELECT NONE to return to live data.` |
| Other container-wide reads (`TS.MGET`, `TS.MRANGE`, `TS.MREVRANGE`, `TS.QUERYINDEX`, `TS.QUERYLABELS`) | `-ERR <NAME> is not available in a snapshot session` |
| `MULTI`, `WATCH` | `-ERR MULTI is not available in a snapshot session` (or `WATCH`) |
| `SCAN ... TYPE <type>` | Matches the names `TYPE` returns on live data, Redis 8 module types included (`ReJSON-RL`, `MBbloom--`, `TSDB-TYPE`, `vectorset`) |
| `EVAL`, `EVALSHA`, `EVAL_RO`, `EVALSHA_RO`, `FCALL`, `FCALL_RO` | `-ERR scripts are not available in a snapshot session` |
| `SELECT`, `PEPPERX.SELECT`, `RESET`, `PEPPERX.SNAPSHOT.SELECT NONE` | Leave the session (and do what they do otherwise). `PEPPERX.SNAPSHOT.SELECT` of another snapshot moves to it |
| Connection, server, and pub/sub commands (`PING`, `CLIENT`, `INFO`, `CONFIG`, `COMMAND`, `SUBSCRIBE`, `PUBLISH`), and `SCRIPT` and `FUNCTION` management | Work as usual, on the live server |

- A read loads the keys the command names from the snapshot into a scratch in-memory view, then runs the command
  there. That is why every read answers exactly as on live data, and also why a read of one field of a large hash
  costs the whole value.
- Blocking reads (`XREAD ... BLOCK`, `TS.READ ... BLOCK`) do not block.
- The `FT.*` read commands find no index in a session: the snapshot view holds keys, not search indexes.
- Inside `MULTI` it is answered at once with `-ERR PEPPERX.SNAPSHOT.SELECT is not allowed in a transaction`, and
  nothing is queued.
- Memory mode has snapshots too; they live in process memory and are lost when the node restarts.

### `PEPPERX.SCRIPTCONTEXT`

```
PEPPERX.SCRIPTCONTEXT <json>
```

Tells the controller what the scripts and functions of this connection may do: which containers, which commands in
each, the scope they share, and lower limits. It exists for a proxy that authorizes commands, such as PepperX.Warden,
which sees `EVAL` but not the commands a script calls. Commands sent outside scripts are not affected. The document's
properties are in [Rules for the scripts of a connection](RESP_API.md#rules-for-the-scripts-of-a-connection-pepperxscriptcontext).

| Reply | When |
|---|---|
| `+OK` | The document is valid; it replaces the connection's context |
| `-ERR invalid script context: <problem>` | The document is refused and the earlier context stays. `<problem>` is one of: `it has more than 1048576 bytes`, `it is null`, `the JSON is malformed or has a property that this version does not know`, `Scope is missing`, `Scope is longer than 128 characters`, `MaxDurationMs is negative`, `MaxConcurrent is negative`, `CommandSets is missing`, `a command set is null`, `a command name is null`, `it needs either Containers or AnyDatabase`, `a container has no valid name`, `a container is listed twice without a Database of its own, or with different Commands`, `a database number is negative or listed twice`, `there is no command set <n>` |

- It runs at once inside `MULTI` (it is not queued). `RESET` removes the context.
- A command a script may not run answers, inside the script,
  `ERR ACL failure in script: User default has no permissions to run the '<command>' command`, and is recorded for
  [`PEPPERX.SCRIPTDENIALS`](#pepperxscriptdenials).

### `PEPPERX.SCRIPTDENIALS`

```
PEPPERX.SCRIPTDENIALS
```

Returns the commands that the connection's script context refused to its scripts since the last call, and clears
the list. A script can hide a refusal from its caller with `pcall`; it cannot hide it from this command.

| Reply | When |
|---|---|
| Array of `[command, script, count]` | `command` is the refused command's name as in `COMMAND LIST`, `script` the script's SHA-1 or the function's name, `count` how many times. At most 32 entries; when there were more, one last entry has the command `*`, an empty name, and the number of the others |
| Empty array | Nothing was refused, or the connection has no script context |

It runs at once inside `MULTI`.

---

## Other additions beyond Redis

These are not commands, but a Redis client can see them:

| Addition | What it is |
|---|---|
| `INFO server` | `pepperx_version`, `pepperx_mode` (`memory` or `durable`), `pepperx_node_id` |
| `INFO memory` | `pepperx_memory_keys` and `pepperx_memory_oom_rejections` (Memory mode); `script_unread_reply_bytes` and `script_unread_replies_closed` ([Replies that clients do not read](RESP_API.md#replies-that-clients-do-not-read)) |
| `INFO persistence` | `pepperx_persistence`, `pepperx_structured_snapshots`, `pepperx_snapshot_delay_seconds` |
| `INFO stats` | `pepperx_evicted_bytes` |
| `CLIENT INFO`, `CLIENT LIST` | `container=<name>` after `db` while [`PEPPERX.SELECT`](#pepperxselect) has selected a container |
| One keyspace for every protocol | A key written over RESP is an object readable over REST, S3, WebSockets, and MCP, and the reverse. A write over another protocol publishes keyspace notifications as a RESP write does (`set` for a string, `restore` for a structured value), and moves `WATCH` versions |
| Expiry across protocols | A TTL set over RESP is visible over REST (`x-pepperx-expires-utc`) and S3 (`x-amz-meta-pepperx-expires-utc`), and the reverse; a container's default TTL applies to a new key written without an expiry option |
| `COPY` of module types | `COPY` copies Bloom, Cuckoo, Count-min, Top-K, t-digest, and vector set keys, which Redis refuses with `ERR not supported for this module key`. The copy is independent of its source |
| `RENAME` and object IDs | `RENAME` and `RENAMENX` move the name: the object keeps its ID, content, mode, owner, and times, and a file client that has it open keeps it. Of a file with several names (hard links) the one name moves, and `RENAME` between two names of one file removes the first. The value is written again under the new key, as a new object, by `MOVE`, in a versioned container (the source keeps its versions), and in Durable mode when the same transaction or script wrote the source |
| Object attributes | `COPY`, `RENAME`, and `MOVE` carry a string's S3 user metadata, content headers, and checksum to the new key; `SET` writes a new string without them. RESP has no command that reads them |
| Database index of a named container | `PUT /v1.0/containers/{container}/resp-index` assigns a container a database index, so `SELECT n` reaches it ([Addressing an arbitrarily named container](RESP_API.md#addressing-an-arbitrarily-named-container)) |
| The same commands over HTTP | The REST command and transaction endpoints, WebSockets, and MCP run the same data-type commands, with the same replies ([`DATA_TYPES.md`](DATA_TYPES.md)) |

---

## Through Warden

PepperX.Warden's RESP listener speaks the same protocol and adds authentication and tenants. What changes is in
[Through Warden](RESP_API.md#through-warden). For the commands in this document:

- `PEPPERX.SELECT` selects one of the tenant's containers by name, and `SELECT n` is rewritten to it.
- `PEPPERX.SCRIPTCONTEXT` and `PEPPERX.SCRIPTDENIALS` are always refused, because Warden uses them itself.
- `PEPPERX.SNAPSHOT.SELECT`, like every command Warden does not recognize, is refused for every principal:
  `-NOPERM 'PEPPERX.SNAPSHOT.SELECT' is not available through Warden`. Snapshot access through Warden is not
  available yet.
- The commands in [Commands not supported](#commands-not-supported) are refused the same way, with `-NOPERM`, rather
  than with the controller's unknown-command error.

---

## See also

- [`RESP_API.md`](RESP_API.md): the full RESP reference
- [`S3_COMPATIBILITY.md`](S3_COMPATIBILITY.md): the same summary for S3
- [`DATA_TYPES.md`](DATA_TYPES.md) · [`SCRIPTING.md`](SCRIPTING.md) · [`SEARCH.md`](SEARCH.md) · [`MEMORY_MODE.md`](MEMORY_MODE.md) · [`VERSIONING.md`](VERSIONING.md)
