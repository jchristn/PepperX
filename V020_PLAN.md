# PepperX v0.2.0: Native Data Types and Memory Mode

PepperX v0.2.0 does two things.

1. **Native Redis data types in every deployment.** Hashes, lists, sets, sorted sets, streams,
   geospatial indexes, HyperLogLog, bitmaps, and bitfields become first-class PepperX values, next
   to the strings PepperX stores today. So do the types Redis 8 added: JSON documents, Bloom and
   Cuckoo filters, Count-min sketches, Top-K, t-digest, time series, and vector sets, plus the
   Query Engine (`FT.*`) that indexes and searches hashes and JSON documents. They are atomic, they work across a multi-node cluster, and
   they work in both modes below. RESP gains the commands that operate on them, plus transactions,
   pub/sub, keyspace notifications, and blocking commands. REST, S3, WebSockets, and MCP can read
   and write the same values as JSON, and REST, WebSockets, and MCP can also run data-type commands
   directly.
2. **Memory mode.** A new single-node deployment that keeps everything in process memory, needs no
   PostgreSQL and no extent volume, enforces a memory limit with Redis's eviction policies, and is
   built for the latency Redis users expect. The existing deployment (PostgreSQL metadata, extent
   files on disk, any number of nodes, full persistence) is now called **Durable mode**. It keeps
   every capability it has today and gains the data types.

Every surface of the product changes: the server, all five protocols, the REST API and its OpenAPI
document, the PostgreSQL schema, the extent format, the dashboard, the three SDKs, the Postman
collection, the docker assets, telemetry, every document in the repository, and the test suites.

**Status:** Not started. This is the build guide for v0.2.0; annotate it while implementing.

**Branch:** all work happens on **`feature/v0.2.0`**. Nothing is merged to `main` until the last
phase (M23), after the documentation is complete.

**Version:** `0.2.0` for the server, dashboard, images, SDK packages, and Postman collection, with
no `-alpha` suffix. The README's Status section and badge state that the release is alpha. The
owner has approved this version and its label; the bump itself happens in M23.

---

## Contents

- [0. How to use this document](#0-how-to-use-this-document)
- [1. Goals and non-goals](#1-goals-and-non-goals)
- [2. Decision Log](#2-decision-log)
- [3. Architecture](#3-architecture)
- [4. Settings and configuration](#4-settings-and-configuration)
- [5. Data types on the other protocols](#5-data-types-on-the-other-protocols)
- [6. RESP command coverage](#6-resp-command-coverage)
- [7. Error mapping](#7-error-mapping)
- [8. New and modified files](#8-new-and-modified-files)
- [9. Conformance rules that apply most here](#9-conformance-rules-that-apply-most-here)
- [Phases M0 to M23](#phase-m0-foundations)
- [Appendix A: Test catalog](#appendix-a-test-catalog)
- [Appendix B: Performance targets](#appendix-b-performance-targets)
- [Appendix C: Progress Log](#appendix-c-progress-log)

---

## 0. How to use this document

Work the phases in order, **M0 through M23** (with M11A to M11E after M11, and M24 and M25 before M23). The dependency graph is:

```
M0 -> M1 -> (M2 -> M3 -> M4 -> M5 -> M6)        Memory mode engine
         -> (M7 -> M8)                            Durable mode engine
M8 -> M8A                                         backups and extent references
M6 + M8A -> M9 -> M10 -> M10A -> M11 -> M12       RESP surface, both engines
M11 -> M11A -> (M11B, M11C, M11D) -> M11E -> M11F Redis 8 types; Query Engine; DUMP/RESTORE
M11E + M12 -> M13 to M19                         (parallel) API, protocols, telemetry,
                                                  dashboard, SDKs, Postman, docker
M20 runs alongside from M2 onward                 test infrastructure and cross-cutting suites
M21 -> M24 -> M25 -> M22 -> M23                   performance, binary keys, analytics, docs, release
```

Each task is a checkbox, `- [ ] **Mxx-yy**`; flip it to `- [x]` when done and append an entry to the
[Progress Log](#appendix-c-progress-log) at each phase gate. A phase is not closed until its **gate**
passes. Test work is not deferred: every phase names the test IDs from
[Appendix A](#appendix-a-test-catalog) that must be green before its gate closes.

All C# follows the Non-Negotiable Code Conformance Rules in [`PEPPERX_PLAN.md` §6](PEPPERX_PLAN.md),
distilled from `~/Code/agents/requirements/CODE_STYLE.md` and `BACKEND_ARCHITECTURE.md`. Dashboard
work follows `FRONTEND_ARCHITECTURE.md`, `DASHBOARD_STYLE_AND_USABILITY.md`, and `I18N.md`. Every
document follows `WRITING_DOCUMENTS.md`: **no em-dashes anywhere**, and every prose document gets a
humanizer pass before it is closed.

Decisions in [§2](#2-decision-log) are settled. If a phase discovers one cannot be met, record the new
decision in the table and in the Progress Log; do not drift silently.

---

## 1. Goals and non-goals

### Goals

1. **Every Redis data type, natively, in both modes.** A PepperX value has a type: string,
   hash, list, set, sorted set, stream, JSON, Bloom filter, Cuckoo filter, Count-min sketch, Top-K,
   t-digest, time series, or vector set. Geospatial indexes are sorted sets, HyperLogLog values
   and bitmaps are strings, exactly as in Redis. Each type is stored in a structure built for it
   (not serialized into a blob and rewritten on every change), so `HSET` on a hash with a million
   fields touches one field. Search indexes (`FT.CREATE`) are maintained in the same atomic step as
   the write that changes an indexed key, in both modes.
2. **Atomic commands everywhere.** `INCR`, `HINCRBY`, `LPOP`, `SPOP`, `ZINCRBY`, `XADD`, and every
   other command are atomic. In Durable mode they are atomic across every node in the cluster. A
   counter hammered from 200 connections spread over two nodes ends at exactly the right value with
   zero errors. The compare-and-swap retry loop that `INCR` uses today goes away in both modes.
3. **The Redis server features people build on:** `MULTI`/`EXEC`/`WATCH`, pub/sub, keyspace
   notifications, and blocking commands (`BLPOP`, `BZPOPMIN`, `XREAD BLOCK`, and the rest), in both
   modes, cluster-wide in Durable mode.
4. **Reply-for-reply parity with Redis.** Every supported command, including its error strings,
   gives the same reply as the pinned Redis release, proven by scripts that run against PepperX in
   both modes and against a real Redis.
5. **Data types on every protocol, clearly documented.** REST, S3, WebSockets, and MCP read a hash or
   a stream as JSON, write one by sending the same JSON, and (REST, WebSockets, MCP) run data-type
   commands without a Redis client. A new document, `DATA_TYPES.md`, explains every rule.
6. **Memory mode at Redis-class latency** on a single node, with a memory limit and Redis's eviction
   policies, so it can serve as a cache, session store, rate limiter, queue, or leaderboard.

### Non-goals for v0.2.0

- **Persistence of a Memory-mode node.** A Memory-mode node keeps its data in process memory only,
  so its data is gone when the process stops. This is a property of Memory mode alone. **Durable
  mode keeps full persistence** (PostgreSQL plus extent files, rehydration, multiple nodes), now
  extended to the new data types. Optional snapshots for Memory mode are the lead v0.3.0 candidate.
- **Multi-node Memory mode**, replication, and the Redis Cluster protocol. Durable mode is the
  multi-node option.
- **Lua scripting and functions** (`EVAL`, `EVALSHA`, `SCRIPT`, `FUNCTION`, `FCALL`), **ACLs**,
  **loading third-party modules** (`MODULE LOAD`), `MONITOR`, `CLIENT KILL`/`PAUSE`, `DEBUG`, `MIGRATE`, `SWAPDB`,
  `MOVE`, and sharded pub/sub (`SSUBSCRIBE`). These are server or cluster features, not data types.

---

## 2. Decision Log

| # | Decision | Resolution |
|---|---|---|
| **D1** | How the mode is selected *(owner: agreed)* | **`Storage.Driver` and `Database.Type` together.** `Memory` + `Memory` is Memory mode; `Disk` + `Postgresql` is Durable mode. Any mixed pair fails startup with one line naming the fix, so a durable node can never be switched by editing one field. `PEPPERX_MODE=Memory` or `Durable` sets both (docker). |
| **D2** | Memory-mode topology | **Single node.** With no shared database a Memory node cannot coordinate with peers. At startup it forces `Cluster.DeleteCoordinationMode = Local` and `Notifications.ClusterFanout = false`, logging a warning for each forced value. Two Memory nodes behind a load balancer are two unrelated datasets; the docs say so in bold. |
| **D3** | Which Redis types are in scope *(owner: all of them in v0.2.0)* | **Core Redis types:** strings (including bitmaps, bitfields, and HyperLogLog, which Redis stores as strings), hashes (including per-field expiration), lists, sets, sorted sets, streams (including consumer groups), and geospatial indexes (which Redis stores as sorted sets). **Redis 8 types:** JSON, Bloom filters, Cuckoo filters, Count-min sketches, Top-K, t-digest, time series, and vector sets, plus the Query Engine (`FT.*`) over hashes and JSON. Each gets its own phase (M11A to M11E) and is native in both modes. `TYPE` replies with Redis's module type names (`ReJSON-RL`, `MBbloom--`, `MBbloomCF`, `CMSk-TYPE`, `TopK-TYPE`, `TDIS-TYPE`, `TSDB-TYPE`, `vectorset`). |
| **D4** | Redis baseline for parity | **The current stable Redis 8.x image, pinned to an exact tag in M0**, replacing `redis:7.4` in `docker/compose.test.yaml`. The existing expiry parity scripts are re-baselined against it. Redis 8.0 hash commands (`HGETDEL`, `HGETEX`, `HSETEX`) are therefore in scope. |
| **D5** | One value model, two engines | **`IDataTypeEngine`** (Core) defines every data-type operation once: `HashSetAsync`, `ListPushAsync`, `SortedSetRangeAsync`, `StreamAddAsync`, and so on, each taking a container, a key, and typed arguments, and returning typed results. `MemoryDataTypeEngine` implements it over `MemoryStore`; `PostgresqlDataTypeEngine` implements it over PostgreSQL member tables. RESP, the REST command endpoint, WebSockets, and MCP all call the engine, so each command's semantics live in exactly one place per mode, and the parity scripts run against both engines. |
| **D6** | Durable storage of structured values | **Members live in PostgreSQL tables, one family per type** (`hash_fields`, `list_items`, `set_members`, `zset_members`, `stream_entries`, `stream_meta`, `stream_groups`, `stream_consumers`, `stream_pending`), keyed by the extent id of the value's `extents` row, added by migration 7. A mutation touches only the members it changes. The `extents` row gains `value_type`, `version`, `member_count`, `member_bytes`, `snapshot_utc`, and `encoding_hint`. PostgreSQL is already the durable, shared, authoritative store, so structured values are durable and cluster-wide from the moment a command returns. |
| **D7** | Rehydration of structured values | **Extent snapshots, written after the change.** Rehydration (rebuilding the database from extent files) is the disaster-recovery path; it needs a structured value on disk too. After a structured value changes, the snapshot writer writes a typed extent snapshot (PXE1 format version 2, [§3.4](#34-durable-mode-structured-values)) within `Storage.StructuredSnapshotDelaySeconds` (default 5; `0` writes it synchronously before the command returns, at a latency cost). `rehydrate --mode Rebuild` restores structured values as of their last snapshot; `--mode Verify` reports values whose snapshot is older than their last change. Strings are unchanged: their extent file is the value. |
| **D8** | Atomicity in Durable mode | **One PostgreSQL transaction per command, serialized per key by a transaction-scoped advisory lock** (`pg_advisory_xact_lock` on a 64-bit hash of container id and key). Multi-key commands take their locks in ascending lock-id order, so they cannot deadlock. This also makes the string commands (`INCR`, `SETNX`, `GETSET`, `APPEND`, `SETBIT`, and the rest) atomic across nodes, replacing the compare-and-swap loop. `Resp.CasRetryCount` is kept for compatibility, ignored, and marked obsolete in the docs. |
| **D9** | Atomicity in Memory mode | **Striped async key locks plus a per-container gate.** Single-key commands take one of `Storage.Memory.LockStripes` stripes (default 4,096). Multi-key commands take their stripes in ascending order. Container-wide commands (`FLUSHDB`, `KEYS`, `SCAN` pages, `DBSIZE`, `RANDOMKEY`) take the container gate's write side; all others take its read side. |
| **D10** | Transactions | **`MULTI`/`EXEC`/`DISCARD`/`WATCH`/`UNWATCH` in both modes.** Memory: `EXEC` takes the stripes of every key in the queue (or the gate's write side if a queued command is container-wide). Durable: `EXEC` runs the queue in one PostgreSQL transaction holding every key's advisory lock, so it is atomic and isolated across nodes. Queuing errors reply `EXECABORT`; runtime errors are returned per command without rollback, as in Redis. `WATCH` compares each key's `version` (bumped by every write path on every protocol, by expiry, and by eviction) inside the `EXEC` lock. String writes inside a Durable `EXEC` write their extent files before commit; if the transaction aborts, the janitor removes the orphaned files (M8-09). |
| **D11** | Mutating structured values in place *(owner: agreed)* | Structured values change in place under the key lock, in both modes. The extent-immutability rule in PEPPERX.md stays as it is for strings and is documented as applying to string payloads. Readers on other protocols get a consistent snapshot taken under the lock. |
| **D12** | Data types on the other protocols | **Read and write as JSON; run commands natively.** Reading a structured value over REST, S3, WebSockets, or MCP returns its JSON envelope ([§5](#5-data-types-on-the-other-protocols)). Writing the same envelope with `Content-Type: application/vnd.pepperx.value+json` creates or replaces a structured value of the type the envelope names. A write with any other content type stores a string, which matches Redis, where `SET` replaces a hash. REST, WebSockets, and MCP also get a command interface (D13). |
| **D13** | Command interface outside RESP | **`POST /v1.0/containers/{c}/command`** runs one data-type command against one key, and **`POST /v1.0/containers/{c}/transaction`** runs a list of commands atomically (the equivalent of `MULTI`/`EXEC`, with optional `Watch`). The same pair is a WebSocket operation (`Command`, `Transaction`) and an MCP tool pair (`pepperx_command`, `pepperx_transaction`). Arguments are JSON strings or numbers, replies are typed JSON ([§5.4](#54-the-command-interface)). Blocking commands, pub/sub, and connection commands are excluded. |
| **D14** | Persistence by mode *(owner: corrected wording)* | **Durable mode is the persistent mode and is unchanged in that respect**: PostgreSQL and extent files hold everything, including the new data types (D6, D7), and rehydration and multi-node operation work as before. **A Memory-mode node does not persist data**: its data is lost when the process stops. In Memory mode, rehydrate is refused with a clear message, and `POST /v1.0/admin/restart` requires `?confirmDataLoss=true`. Memory-mode snapshots are a v0.3.0 candidate. |
| **D15** | Memory limit and eviction (Memory mode) | **`Storage.Memory.MaxMemoryBytes` with Redis's eight policies under Redis's names:** `noeviction` (default), `allkeys-lru`, `allkeys-lfu`, `allkeys-random`, `volatile-lru`, `volatile-lfu`, `volatile-random`, `volatile-ttl`. LRU and LFU are approximated by sampling, as in Redis (sample size 5, a 16-entry eviction pool). The limit is global. `0` means 75% of `GC.GetGCMemoryInfo().TotalAvailableMemoryBytes`, which honors a container's cgroup limit. Durable mode has no memory limit; its capacity is disk and PostgreSQL, as today. |
| **D16** | Read leases and delete drain | **Memory mode:** not needed. A string payload is an immutable buffer that a reader keeps until it finishes; the lease methods are no-ops. **Durable mode:** strings keep today's leases and drain. Structured values never touch an extent file on the read path (members come from PostgreSQL), so they take no lease. |
| **D17** | Expiry | **Both modes keep the existing key-expiry semantics.** Memory mode uses Redis's model, lazy on access plus an active sampler every `Storage.Memory.ActiveExpiryIntervalMs` (default 100), on the node's UTC clock with millisecond precision. Durable mode keeps the PostgreSQL clock and the existing sweeper. **Hash field expiration** (`HEXPIRE`, `HPEXPIRE`, `HEXPIREAT`, `HPEXPIREAT`, `HTTL`, `HPTTL`, `HEXPIRETIME`, `HPEXPIRETIME`, `HPERSIST`, `HGETEX`, `HSETEX`) is implemented with the same lazy-plus-active model per field. |
| **D18** | Pub/sub *(owner: agreed)* | **Both modes.** Memory: an in-process broker. Durable: cluster-wide fan-out through the existing `LISTEN`/`NOTIFY` channel mechanism; PostgreSQL caps a notification at 8,000 bytes, so Durable mode rejects a message over 7,900 bytes with `-ERR message exceeds 7900 bytes in Durable mode`. |
| **D19** | Keyspace notifications | **Redis `notify-keyspace-events` semantics in both modes**, set by `Resp.NotifyKeyspaceEvents` (default empty, which is off) or at runtime by `CONFIG SET`. Driven by `ObjectEventBus`, so a REST write, an expiry, or an eviction produces the same `__keyspace@<db>__` and `__keyevent@<db>__` messages as a RESP write. Cluster-wide in Durable mode through the existing fan-out. |
| **D20** | Blocking commands | **Both modes.** A per-node wait registry holds blocked clients per key in arrival order. In Durable mode a push on any node publishes a small wake-up on the `pepperx_resp_wakeup` channel, and the waiting node retries the pop inside its own key lock, so a waiter on node B is served by a push on node A. Fairness is per node (arrival order on that node) and documented as such. |
| **D21** | Per-container cache | **Durable mode:** caches strings only; structured values bypass it (their reads are member queries, not extent reads). **Memory mode:** not constructed; cache settings are accepted, stored, and ignored, and `GET /v1.0/containers/{c}/cache` returns `Applicable: false`. |
| **D22** | New event type | **`Modified`** joins `ObjectEventTypeEnum` for in-place changes to a structured value, carrying `ValueType` and `Command` (for example `hset`). Strings keep emitting `Written`. |
| **D23** | Server mode reporting | **`ServerModeEnum { Durable, Memory }`**, derived from settings, reported by health, stats, RESP `INFO server`, the startup banner, the telemetry resource attribute `pepperx.mode`, and the dashboard's Memory-mode banner. |
| **D24** | Request history in Memory mode | A ring buffer, `RequestHistory.MemoryMaxEntries` (default 10,000), reported separately and never counted against `MaxMemoryBytes`, so request capture cannot evict user data. |
| **D25** | Value size ceilings | Strings: `Storage.MaxObjectBytes` (Durable, unchanged) and `Storage.Memory.MaxObjectBytes` (Memory, default 512 MiB, Redis's limit); `Resp.MaxValueBytes` still caps a RESP argument. Structured values: no total cap beyond memory or disk, as in Redis; each member is capped by `Resp.MaxValueBytes`. A JSON envelope written over another protocol is capped by `Storage.MaxStructuredWriteBytes` (default 64 MiB), because it is parsed in memory. |
| **D26** | Test strategy | **Every suite that can run per mode does.** `DbTest`, `ServiceStack`, and the shared servers gain a target dimension (Durable, Memory). Memory cases always run; Durable cases skip when PostgreSQL is unavailable, as today. Every RESP command family has a parity script run against both targets and against the pinned Redis. Durable mode also gets two-node cases for every atomicity, blocking, transaction, and pub/sub behavior. |
| **D27** | Branch and release | **All work on `feature/v0.2.0`.** The final phase updates the version, completes the documentation, merges `feature/v0.2.0` into `main`, commits and pushes, then runs `build-all v0.2.0`. |
| **D28** | JSON documents | **RedisJSON semantics, both JSONPath (`$...`) and legacy (`.`) paths, every `JSON.*` command the pinned Redis ships.** Memory: a mutable document tree per key. Durable: the document's canonical text in `json_documents`, read and rewritten under the key lock (RedisJSON also rewrites the tree in memory; a document is capped by `Storage.MaxJsonDocumentBytes`, default 64 MiB). Key order is preserved as written, numbers keep Redis's formatting (integers stay integers, doubles use its shortest round-trip form), and `JSON.GET` formatting options (`INDENT`, `NEWLINE`, `SPACE`) match byte for byte. The envelope's `Value` is the document itself, so a JSON value reads over REST as plain JSON inside the envelope. |
| **D29** | Probabilistic types | **Bloom (`BF.*`, scaling and non-scaling), Cuckoo (`CF.*`), Count-min sketch (`CMS.*`), Top-K (`TOPK.*`), and t-digest (`TDIGEST.*`), with Redis's algorithms, hash functions, and defaults, so the same inputs give the same answers as Redis.** Memory: native structures. Durable: the sketch's bytes in `sketch_pages` (1 MiB pages; a write rewrites only the pages it touched), under the key lock. `BF.SCANDUMP`/`BF.LOADCHUNK` and `CF.SCANDUMP`/`CF.LOADCHUNK` use Redis's chunk format, so a filter dumped from Redis loads into PepperX and the reverse. The envelope carries the parameters, the `INFO` fields, and the raw sketch as base64 (in the `SCANDUMP` format for Bloom and Cuckoo). |
| **D30** | Time series | **`TS.*` with retention, duplicate policies, `IGNORE`, labels, compaction rules with every aggregator, `TS.MRANGE`/`TS.MREVRANGE`/`TS.MGET`/`TS.QUERYINDEX` with Redis's label filter syntax, `GROUPBY`/`REDUCE`, `FILTER_BY_TS`, `FILTER_BY_VALUE`, `ALIGN`, `BUCKETTIMESTAMP`, and `EMPTY`.** Memory: chunked sample arrays per series with a label inverted index per container. Durable: `ts_samples` (one row per sample), `ts_meta`, `ts_labels`, and `ts_rules`; compaction rules run in the same transaction as the `TS.ADD` that feeds them. Retention trimming runs lazily on write and in the sweeper. |
| **D31** | Vector sets | **`V*` commands (`VADD`, `VSIM`, `VREM`, `VCARD`, `VDIM`, `VEMB`, `VGETATTR`, `VSETATTR`, `VINFO`, `VLINKS`, `VRANDMEMBER`, and the rest of the pinned release) with `Q8`, `BIN`, and `NOQUANT` quantization, `REDUCE` random projection, `FILTER` expressions over attributes, `EF`, `EPSILON`, and `TRUTH`.** Memory: an HNSW graph per key with Redis's `M` and `EF` defaults. Durable: elements, quantized vectors, and attributes in `vset_elements`, with a per-node HNSW cache keyed by extent id and version, rebuilt from rows on first use and updated in place by local writes; `VSIM ... TRUTH` and sets below `Storage.VectorExactScanThreshold` (default 1,000) use an exact scan. Results are approximate as in Redis; tests compare recall against exact search and require exact equality only where Redis's results are deterministic (`TRUTH`, small sets). |
| **D32** | Query Engine | **`FT.*` over hashes and JSON documents in the same container (RESP database): `FT.CREATE` with `ON HASH|JSON`, `PREFIX`, `FILTER`, `LANGUAGE`, `SCORE`, `STOPWORDS`, and `TEXT`, `TAG`, `NUMERIC`, `GEO`, `GEOSHAPE`, and `VECTOR` (`FLAT`, `HNSW`) fields; `FT.SEARCH` and `FT.AGGREGATE` (with `FT.CURSOR`) in every query dialect the pinned Redis supports; `FT.EXPLAIN`, `FT.PROFILE`, `FT.INFO`, `FT._LIST`, `FT.ALTER`, `FT.DROPINDEX [DD]`, aliases, dictionaries, synonyms, `FT.TAGVALS`, `FT.SPELLCHECK`, and `FT.CONFIG`.** The index is updated inside the same atomic step as the write that changes an indexed key, on every protocol: Memory under the key's stripe, Durable in the same PostgreSQL transaction (`search_indexes`, `search_terms`, `search_numeric`, `search_tags`, `search_geo`, `search_vectors`). So a search on any node sees every committed write. Tokenizing, stop words, and Snowball stemming follow Redis; scoring uses the pinned Redis's default scorer, and parity tests compare order exactly and scores to six significant digits. `FT.CREATE` on existing data indexes in the background and reports `indexing` and `percent_indexed` in `FT.INFO`, as Redis does. |
| **D33** | Keyless commands on the command interface | `FT.*`, `TS.MGET`, `TS.MRANGE`, `TS.MREVRANGE`, `TS.QUERYINDEX`, and `JSON.MGET`/`JSON.MSET` address several keys or none. On `/command` they are sent with no `key`; every key they name must be in the URL's container. |
| **D34** | Target framework *(owner: decided)* | **.NET 10 only.** Every C# project (server, tests, C# SDK) targets `net10.0`; .NET 8 is dropped. The server image builds on `sdk:10.0-alpine` and runs on `runtime:10.0-alpine`, and CI runs one framework. |
| **D35** | Npgsql *(owner: decided)* | **Upgrade to Npgsql 11.x in v0.2.0.** It was held at 10.0.4 only because 11.x drops .NET 8 (D34 removes that constraint). Done after the M8 merge, with the full regression and two-node suites rerun; breaking changes noted in the CHANGELOG. |
| **D36** | Commands beyond §6 *(owner: decided)* | **Keep the Redis 8.12 core additions** the contract parses (`DELEX`, `DIGEST`, `MSETEX`, `INCREX`, `SET IFEQ` and related, `LMOVEM`, `ZMOVE`, `XNACK`, `SORT`, `SORT_RO`), in both engines. **Add three the contract left out:** `FLUSHALL` (every container that maps to a RESP database, under each container's gate or lock, honoring the admin and safety settings), set-member expiry (the Redis 8.x per-member TTL commands for sets, lazy plus active in both modes like hash fields; a nullable `expires_utc` on `set_members` in migration 7, which is unreleased), and `DUMP`/`RESTORE` (Redis's RDB value serialization with its version and CRC64 footer, for every type including the Redis 8 types, so a value dumped from Redis restores into PepperX and the reverse). Still excluded: `AR*` arrays, `HIMPORT`, `HOTKEYS`, `XCFGSET`, `XIDMPRECORD`, and `MEMORY` other than `USAGE`. |
| **D37** | Backups and extent references *(owner: decided)* | **Backups are first-class records in the database, and an extent file is destroyed only when nothing references it.** A `backups` table holds each backup (id, name, container scope or whole node, state, created and completed times, object count, bytes, metadata export location, retention). `backup_extents (backup_id, extent_id)` references both, with `ON DELETE CASCADE` from `backups` (deleting a backup releases its references) and `ON DELETE RESTRICT` from `extents` (the database refuses to drop an extent a backup still needs). An extent is referenced when it is the live version of an object or appears in `backup_extents`; the reference count is computed with an indexed `EXISTS`, not stored, so it cannot drift after a crash. Deleting, replacing, expiring, or evicting an object whose extent a backup references moves the extent to a new state, `Retained`: invisible to reads, listing, search, and counters, file kept until its last reference goes, then reclaimed by the janitor as a deleting extent is today. Structured values change in place, so a backup references an immutable snapshot extent written at backup time: snapshots become one extent record per snapshot instead of an overwritten file. Files are never judged garbage by the absence of a row: a file write is preceded by an intent row (state `Pending`), committed to active in the same transaction as the value, and the janitor reclaims only `Pending` rows past a timeout; a file with no row at all is reported (log and metric), never deleted. Restore is a server operation (`rehydrate --from-backup <id>` and the API), not a raw database restore. This replaces the M8-09 orphan deletion. Memory mode refuses backups with `NotSupportedInMode` (D14). Whole product: REST, OpenAPI, WebSockets, MCP, dashboard, telemetry, SDKs, Postman, documentation, and tests. |
| **D38** | RESP request framing *(owner: decided)* | **Fix the RedisRespServer library rather than replace it.** The library only recognises RESP type prefixes, so an inline command stalls the connection. The fix (inline commands per Redis's `processInlineBuffer`/`sdssplitargs`, Redis's protocol errors ordered behind earlier pipelined replies, the `POST`/`Host:` guard, `proto-max-bulk-len`, byte-based parsing) is planned in `~/Code/RedisRespServer/BUG_FROM_PEPPERX.md` and done by the owner in the library (0.2.3). PepperX's own parser (held branch, commit `7349fee`) is the reference; PepperX adopts the library release, restores `PING_INLINE` in the benchmark scripts, and ports tests T-INL-01..15. |
| **D39** | Binary keys *(owner: decided)* | **Full binary key support, end to end.** A key is an arbitrary byte string, as in Redis: RESP passes raw bytes, both engines store and compare keys as bytes, and `SCAN`/`KEYS` patterns match bytes. Protocols that carry keys as text (REST, S3, WebSockets, MCP, the command interface, events) use a defined encoding for keys that are not valid UTF-8. Designed in Phase M24. |
| **D40** | The empty key *(owner: decided)* | **`""` is a valid key over RESP and the command interface in both modes**, as in Redis. The REST, S3, WebSocket, and MCP object operations cannot address it and refuse it with a documented message pointing to the command interface. Designed in Phase M24, which runs before M23. |
| **D41** | Analytics *(owner: requested and decided)* | **An Analytics page in the dashboard's OBSERVABILITY group, built on pre-aggregated rollups rather than raw request history.** Every request on every protocol (REST, S3, RESP per command, WebSockets, MCP over HTTP and TCP) is recorded into per-node, per-minute accumulators keyed by protocol, operation, and status class: counts, bytes in and out, and mergeable log-linear histograms for time to first byte and total time (p50, p95, p99, p99.9, average, max), plus request and response size histograms. A flusher writes them into four tiers (1, 15, 60, and 360 minutes, matching the dashboard's hour, day, week, and month ranges) with per-tier retention. A sampler records gauges (connections, multipart uploads, capacity, container and object counts, keyspace and cache counters) on the same tiers. Durable mode stores rollups in PostgreSQL (tables added to the unreleased migration 7), one row set per node, merged at query time for a cluster-wide view; Memory mode keeps them in process memory under `Analytics.MemoryMaxBytes` (default 64 MiB), reported separately and never counted against `MaxMemoryBytes`, as D24 does for request history. Recording allocates nothing and costs one volatile read when disabled. REST routes under `/v1.0/admin/analytics`, a WebSocket `Analytics` operation, and an MCP `pepperx_analytics` tool. Keys are captured by default (`Analytics.CaptureKeys`, default on, which operators can turn off) and follow M24's `Key`/`KeyBase64` rule. Recording is on by default, subject to the M25-17 overhead gate. Request history keeps its routes, storage, and REST-only capture and becomes the first Analytics tab; it leaves the sidebar and `/requests` redirects. Designed in Phase M25, which runs before M23. |
| **D42** | Real clients in the test strategy *(owner: decided)* | **Every protocol is exercised with the real third-party clients people use, whenever they are available, in addition to PepperX's own harness.** S3 with the AWS CLI (`aws s3` and `aws s3api`) and the MinIO client (`mc`); RESP with `redis-cli` (RESP2 and RESP3), `redis-benchmark`, redis-py, and ioredis; REST and MCP over HTTP with cURL (and `jq`); WebSockets with `websocat` or `wscat`; the collection with Newman. A tool is used from the `PATH` first, then from its pinned Docker image (`redis:8.12.1` for `redis-cli` and `redis-benchmark`, `pgsty/mc` for `mc` because `minio/mc` is no longer published, `amazon/aws-cli`, and `ghcr.io/vi/websocat`, each pinned to a tag in `tests/clients.env`), and otherwise its cases are skipped with a reason that names the tool. The scenarios run in two forms: cross-platform scripts in `tests/` (`.sh` and `.bat` with the same steps, exiting non-zero on a mismatch) and `ExternalClientSuite`, which runs them from the console, xUnit, and NUnit runners against both targets, asserting exact output. Every phase that adds protocol behavior adds cases here. Phase M20-08 and M20-09. |

---

## 3. Architecture

### 3.1 Value model (shared)

`ValueTypeEnum { String, Hash, List, Set, SortedSet, Stream, Json, BloomFilter, CuckooFilter,
CountMinSketch, TopK, TDigest, TimeSeries, VectorSet }` is added to `Extent`,
`ObjectMetadata`, `ObjectEvent`, and every object response. Geospatial keys report `SortedSet`, and
HyperLogLog and bitmap keys report `String`, because Redis reports them that way (`TYPE` returns
`zset` and `string`) and clients depend on it. An `EncodingHint` (`hyperloglog`, `geo`) is exposed
on metadata where PepperX can tell (an HLL string starts with Redis's `HYLL` header; a geo key was
last written by a `GEO*` command), for the dashboard and docs only.

Every value, whatever its type, keeps what PepperX objects have today: a container, a key, an
extent id, labels, tags, a metadata object, created and updated times, and an optional expiry. So
a leaderboard sorted set can be labeled, tagged, searched, and listed in the dashboard.

### 3.2 Component map

```
   RESP          REST / WebSockets / MCP                    REST / S3 / WebSockets / MCP
     |           command and transaction endpoints          object read and write
     v                 |                                            |
 RespProtocolHandler   |                                            v
 (framing, dispatch,   |                              ObjectWriteService / ObjectReadService
  RespCommandTable)    |                              (JSON envelope in and out, strings
     |                 |                               as today)
     v                 v                                            |
   +---------------------------+                                    |
   |      IDataTypeEngine      | <----------------------------------+
   +---------------------------+
      |                      |
      v                      v
 MemoryDataTypeEngine    PostgresqlDataTypeEngine
      |                      |  member tables, advisory locks,
      v                      |  StructuredSnapshotWriter -> extent files
  MemoryStore                v
  (Memory mode)          PostgreSQL + IExtentStorageDriver (Durable mode)

 Cross-cutting: ObjectEventBus (events, keyspace notifications), PubSubBroker
 (Memory: in-process, Durable: LISTEN/NOTIFY), BlockingRegistry (per node, wake-ups
 over LISTEN/NOTIFY in Durable mode), TransactionCoordinator, expiry service per mode.
```

String reads and writes from REST and S3 keep going through the existing services and drivers, so
streaming, ranges, multipart, checksums, caching, and leases are untouched for strings in Durable
mode. String commands from RESP go through the engine (D5), which in Durable mode calls the same
services inside its key lock.

### 3.3 Memory mode

One `MemoryStore` per process holds everything. `MemoryMetadataDatabaseDriver` (implements
`IMetadataDatabaseDriver`) and `MemoryExtentStorageDriver` (implements `IExtentStorageDriver`) are
adapters over it, so every service runs unchanged. `MemoryDataTypeEngine` works on the same store.

- `MemoryContainer`: the `Container` model, a `ConcurrentDictionary<string, MemoryEntry>`, live
  counters, the ordered key index for paging, `KEYS`, and `SCAN`, label and tag inverted indexes
  for search, and the container gate.
- `MemoryEntry`: key, extent id, value type, labels, tags, metadata object, content type, MD5 and
  SHA-256 for strings, created and updated UTC, `ExpiresUtc`, `Version`, the LRU clock and LFU
  counter (as Redis keeps them), accounted bytes, and the value:
  - `MemoryStringValue`: immutable `MemoryPayload` (one array up to 64 KiB, otherwise chained 64 KiB
    segments, so nothing lands on the large object heap).
  - `MemoryHashValue`: field to value dictionary over `ByteKey`, plus a per-field expiry map.
  - `MemoryListValue`: a growable ring-buffer deque.
  - `MemorySetValue`: `HashSet<ByteKey>`.
  - `MemorySortedSetValue`: a skip list ordered by (score, member) plus a member-to-score map, with
    Redis's complexity for insert, rank, and range.
  - `MemoryStreamValue`: entries in a B+ tree keyed by stream id (milliseconds, sequence), last id,
    max deleted id, entries-added counter, and consumer groups (last delivered id, consumers, and a
    pending-entries list indexed by id and by consumer).
- `ByteKey`: a struct over `byte[]` with ordinal equality and a cached hash, so members are
  binary-safe and never converted to strings.
- `MemoryAccountant`, `MemoryEvictor`, `MemoryExpiryIndex`, `MemoryActiveExpiry`, as described in
  M4 and M5.

**Accounting formula** (deterministic, so tests assert it exactly):

```
entry bytes = 96 + 2 * key length (UTF-16)
            + value bytes
            + sum(label length * 2 + 24) + sum((tag key + tag value length) * 2 + 48)
            + metadata object bytes
string     = payload length + 24 per 64 KiB segment
hash       = sum(field + value length + 64) + 32 per field with an expiry
list       = sum(element length + 32)
set        = sum(member length + 48)
sorted set = sum(member length + 96)
stream     = sum(entry field and value lengths + 48 per field + 64 per entry)
           + per group 128 + per consumer 96 + per pending entry 80
json       = canonical document text length * 2 + 32 per node
sketches   = allocated sketch bytes + 128 (Bloom, Cuckoo, CMS, Top-K, t-digest)
time series= 16 per sample + 64 per chunk + label bytes + 96 per rule
vector set = per element: element length + quantized vector bytes + attribute bytes
             + 16 * (links in the HNSW graph) + 64
search     = per index: postings bytes + 48 per document, reported per index in FT.INFO
```

`INFO memory` reports `used_memory` (accounted) and `used_memory_rss` (real working set), so
operators see both.

### 3.4 Durable mode: structured values

**Schema (migration 7, "Native data types"),** idempotent and applied at startup like migrations
1 to 6:

```sql
ALTER TABLE extents ADD COLUMN IF NOT EXISTS value_type    SMALLINT NOT NULL DEFAULT 0;
ALTER TABLE extents ADD COLUMN IF NOT EXISTS version       BIGINT   NOT NULL DEFAULT 0;
ALTER TABLE extents ADD COLUMN IF NOT EXISTS member_count  BIGINT   NOT NULL DEFAULT 0;
ALTER TABLE extents ADD COLUMN IF NOT EXISTS member_bytes  BIGINT   NOT NULL DEFAULT 0;
ALTER TABLE extents ADD COLUMN IF NOT EXISTS snapshot_utc  TIMESTAMPTZ NULL;
ALTER TABLE extents ADD COLUMN IF NOT EXISTS encoding_hint VARCHAR(16) NULL;

CREATE TABLE IF NOT EXISTS hash_fields (
  extent_id VARCHAR(64) NOT NULL REFERENCES extents(id) ON DELETE CASCADE,
  field BYTEA NOT NULL, value BYTEA NOT NULL, expires_utc TIMESTAMPTZ NULL,
  PRIMARY KEY (extent_id, field));
CREATE INDEX IF NOT EXISTS ix_hash_fields_expiry ON hash_fields (expires_utc) WHERE expires_utc IS NOT NULL;

CREATE TABLE IF NOT EXISTS list_items (
  extent_id VARCHAR(64) NOT NULL REFERENCES extents(id) ON DELETE CASCADE,
  position BIGINT NOT NULL, value BYTEA NOT NULL,
  PRIMARY KEY (extent_id, position));

CREATE TABLE IF NOT EXISTS set_members (
  extent_id VARCHAR(64) NOT NULL REFERENCES extents(id) ON DELETE CASCADE,
  member BYTEA NOT NULL, PRIMARY KEY (extent_id, member));

CREATE TABLE IF NOT EXISTS zset_members (
  extent_id VARCHAR(64) NOT NULL REFERENCES extents(id) ON DELETE CASCADE,
  member BYTEA NOT NULL, score DOUBLE PRECISION NOT NULL,
  PRIMARY KEY (extent_id, member));
CREATE INDEX IF NOT EXISTS ix_zset_order ON zset_members (extent_id, score, member);

CREATE TABLE IF NOT EXISTS stream_entries (
  extent_id VARCHAR(64) NOT NULL REFERENCES extents(id) ON DELETE CASCADE,
  id_ms BIGINT NOT NULL, id_seq BIGINT NOT NULL, fields BYTEA NOT NULL,
  PRIMARY KEY (extent_id, id_ms, id_seq));
CREATE TABLE IF NOT EXISTS stream_meta (...);       -- last id, max deleted id, entries added
CREATE TABLE IF NOT EXISTS stream_groups (...);     -- name, last delivered id, entries read
CREATE TABLE IF NOT EXISTS stream_consumers (...);  -- group, name, seen and active times
CREATE TABLE IF NOT EXISTS stream_pending (...);    -- group, entry id, consumer, delivery time, count

CREATE TABLE IF NOT EXISTS json_documents (...);    -- extent id, canonical document text (BYTEA)
CREATE TABLE IF NOT EXISTS sketch_pages (...);      -- extent id, page number, page bytes (1 MiB pages)
CREATE TABLE IF NOT EXISTS sketch_meta (...);       -- extent id, kind, parameters, counters
CREATE TABLE IF NOT EXISTS ts_samples (...);        -- extent id, timestamp ms, value; PK (extent_id, ts)
CREATE TABLE IF NOT EXISTS ts_meta (...);           -- retention, chunk size, duplicate policy, ignore
CREATE TABLE IF NOT EXISTS ts_labels (...);         -- extent id, name, value; index on (container, name, value)
CREATE TABLE IF NOT EXISTS ts_rules (...);          -- source, destination, aggregator, bucket, alignment
CREATE TABLE IF NOT EXISTS vset_elements (...);     -- extent id, element, quantized vector, attributes
CREATE TABLE IF NOT EXISTS vset_meta (...);         -- dimensions, quantization, projection, M, EF
CREATE TABLE IF NOT EXISTS search_indexes (...);    -- container, name, definition (JSON), state, aliases
CREATE TABLE IF NOT EXISTS search_terms (...);      -- index, field, term, extent id, frequency, positions
CREATE TABLE IF NOT EXISTS search_numeric (...);    -- index, field, extent id, value
CREATE TABLE IF NOT EXISTS search_tags (...);       -- index, field, tag, extent id
CREATE TABLE IF NOT EXISTS search_geo (...);        -- index, field, extent id, geohash, longitude, latitude
CREATE TABLE IF NOT EXISTS search_vectors (...);    -- index, field, extent id, vector
CREATE TABLE IF NOT EXISTS search_documents (...);  -- index, extent id, document length, score, payload
CREATE TABLE IF NOT EXISTS search_dictionaries (...); -- container, dictionary, term
CREATE TABLE IF NOT EXISTS search_synonyms (...);   -- index, group id, term
```

All SQL lives in `Database/Postgresql/Queries/`, handwritten and parameterized, per
`BACKEND_ARCHITECTURE.md`. The column types for ids match the existing `extents.id` column.

**Lists** use sparse positions: `LPUSH` takes `min(position) - 2^20`, `RPUSH` takes
`max(position) + 2^20`, and `LINSERT` takes the midpoint of its neighbors. When a gap is exhausted,
the list is renumbered inside the same transaction. `LINDEX` and `LRANGE` use `ORDER BY position
OFFSET n`, which is O(n) like Redis's `LINDEX`.

**Sorted-set rank** (`ZRANK`, `ZRANGE` by rank) uses the `(extent_id, score, member)` index with a
count, which is O(rank) rather than Redis's O(log n). That is acceptable for Durable mode and noted
in `DATA_TYPES.md`; Memory mode keeps O(log n).

**Atomicity** (D8). Each command opens a transaction, takes `pg_advisory_xact_lock(key_lock_id)` for
each key in ascending order, reads the `extents` row (creating it for a new key), applies the
change to the member table, updates `version`, `member_count`, `member_bytes`, `last_update_utc`,
and container counters, and commits. Events are published after commit.

**Snapshots** (D7). `StructuredSnapshotWriter` keeps a set of dirty extent ids. Every
`StructuredSnapshotDelaySeconds` it reads each dirty value in one repeatable-read transaction,
writes a PXE1 version 2 extent file (the header gains `ValueType`; the payload is the canonical
binary encoding of the members, not JSON), and updates `snapshot_utc`. A node that dies before
writing leaves the value dirty in PostgreSQL (tracked by `snapshot_utc < last_update_utc`), and any
node's writer picks it up. Rehydration reads version 2 files and rebuilds member rows; version 1
readers (older nodes) skip version 2 files with a warning, which is why the CHANGELOG says all nodes
must be upgraded together.

**Replacement.** Writing a string to a key that holds a structured value (or the reverse) follows the
existing replace path: a new extent row becomes active, the old one is marked deleting, and the
janitor deletes its member rows (cascade) and snapshot file.

### 3.5 The parity checklist

Every behavior below must hold the same whatever protocol writes a key, in both modes.
`ProtocolParitySuite` (extended) has one case per row and direction.

| # | Behavior |
|---|---|
| P1 | The container is auto-created on first write where the protocol allows it (RESP and the command endpoint do; REST object writes require the container, as today). |
| P2 | Container default TTL applies to a write with no expiry, including the first write that creates a structured value. |
| P3 | Key, value, and member size limits are enforced with each protocol's error. |
| P4 | `Written`, `Modified`, `MetadataUpdated`, `Deleted`, `ExpiryChanged`, and `Expired` events are published once, with the right type, key, container, and value type. |
| P5 | Memory mode accounting moves by exactly the entry estimate on create, replace, mutate, and delete. |
| P6 | Memory mode eviction is triggered by a write from any path. |
| P7 | An expired key (and an expired hash field) is invisible on every protocol immediately. |
| P8 | Counters in `GET /v1.0/admin/stats` agree with `DBSIZE` and `INFO keyspace`. |
| P9 | ETag/MD5 of a string written over RESP matches a REST read of the same bytes. |
| P10 | Telemetry counters move for every path. |
| P11 | Keyspace notifications fire for writes from every path. |
| P12 | `WATCH` notices a change made over any protocol between `WATCH` and `EXEC`. |
| P13 | A structured value written as JSON over REST reads back identically over RESP, and the reverse. |

### 3.6 Background services by mode

| Service | Durable mode | Memory mode |
|---|---|---|
| `NodeHeartbeatService` | As today | Runs against the one-row in-memory node table |
| `JanitorService` | As today, plus purging member rows and snapshot files of replaced structured values, and orphaned extent files from aborted transactions | Purges abandoned multipart uploads only |
| `ExpirySweeperService` | As today, plus hash-field expiry | Replaced by `MemoryActiveExpiry` (keys and hash fields) |
| `StructuredSnapshotWriter` | New (D7) | Not constructed |
| `ObjectEventBus` | As today (cluster fan-out) | Local only |
| `RequestHistoryCaptureService` | As today | Ring buffer (D24) |
| `ContainerCacheManager` | Strings only (D21) | Not constructed |
| `RehydrationService` | As today, plus version 2 snapshots | Not constructed; refused (D14) |

---

## 4. Settings and configuration

Setters clamp rather than throw, as `ContainerCacheSettings` does, and `Validate(out string? error)`
reports cross-field errors so `PUT /v1.0/admin/settings` can return `400`.

**Memory mode** (`pepperx.json`):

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
  }
}
```

**Durable mode** keeps today's blocks and adds:

```json
{
  "Storage": {
    "StructuredSnapshotDelaySeconds": 5,
    "MaxStructuredWriteBytes": 67108864,
    "MaxRenderMembers": 100000,
    "MaxJsonDocumentBytes": 67108864,
    "VectorExactScanThreshold": 1000
  }
}
```

**Both modes:**

```json
{
  "Resp": {
    "NotifyKeyspaceEvents": "",
    "MaxTransactionCommands": 10000,
    "MaxSubscriptionsPerConnection": 10000,
    "PubSubOutputBufferBytes": 33554432,
    "StreamNodeMaxEntries": 100,
    "StreamNodeMaxBytes": 4096
  },
  "RequestHistory": { "MemoryMaxEntries": 10000 }
}
```

| Setting | Range | Notes |
|---|---|---|
| `Storage.Memory.MaxMemoryBytes` | `0`, or 16 MiB to 1 TiB | `0` = 75% of available memory (D15) |
| `Storage.Memory.EvictionPolicy` | The eight Redis names, case-insensitive; PascalCase also accepted | Serialized as the Redis name |
| `Storage.Memory.EvictionSampleSize` | 1 to 64 | Redis `maxmemory-samples` |
| `Storage.Memory.MaxObjectBytes` | 1 KiB to `Storage.MaxObjectBytes` | D25 |
| `Storage.Memory.ActiveExpiryIntervalMs` | 10 to 10,000 | D17 |
| `Storage.Memory.ActiveExpirySampleSize` | 1 to 1,000 | D17 |
| `Storage.Memory.LockStripes` | 64 to 65,536, rounded up to a power of two | D9 |
| `Storage.StructuredSnapshotDelaySeconds` | 0 to 3,600 | `0` = synchronous snapshot (D7) |
| `Storage.MaxStructuredWriteBytes` | 1 KiB to 1 GiB | D25 |
| `Storage.MaxRenderMembers` | 1 to 10,000,000 | [§5.1](#51-reading-a-structured-value) |
| `Storage.MaxJsonDocumentBytes` | 1 KiB to 1 GiB | D28; both modes |
| `Storage.VectorExactScanThreshold` | 0 to 1,000,000 | D31; Durable mode |
| `Resp.NotifyKeyspaceEvents` | Redis flag string | Invalid flags: `400`, and Redis's error from `CONFIG SET` |
| `Resp.MaxTransactionCommands` | 1 to 1,000,000 | |
| `Resp.MaxSubscriptionsPerConnection` | 1 to 1,000,000 | |
| `Resp.PubSubOutputBufferBytes` | 1 MiB to 1 GiB | A subscriber past this is disconnected, like Redis's pubsub output buffer limit |
| `Resp.StreamNodeMaxEntries` | 0 to 1,000,000 | Exposed as `stream-node-max-entries` (`CONFIG GET`/`SET`); `0` means no entry limit (nodes close at 4096 bytes only). Both engines read it live for approximate trims (`~`, default `LIMIT` 100 times it), `XINFO STREAM` node counts, and `DUMP` |
| `Resp.StreamNodeMaxBytes` | 0 or more | Exposed as `stream-node-max-bytes` (`CONFIG GET`/`SET`, memory units); `0` means no byte limit. Read live with `StreamNodeMaxEntries` for node layout |
| `RequestHistory.MemoryMaxEntries` | 0 to 1,000,000 | Memory mode only; `0` disables capture |
| `Analytics.Enabled` | `true` or `false` (default `true`) | D41; live; recording costs one volatile read when off |
| `Analytics.FlushIntervalSeconds` | 5 to 60 (default 15) | Live |
| `Analytics.SampleIntervalSeconds` | 10 to 3,600 (default 60) | Gauge sampler; live |
| `Analytics.MinuteRetentionHours`, `QuarterHourRetentionDays`, `HourRetentionDays`, `SixHourRetentionDays` | Defaults 26, 8, 35, 90 (M25.4) | Live, at the next prune |
| `Analytics.MemoryMaxBytes` | 1 MiB to 4 GiB (default 64 MiB) | Memory mode only; outside `MaxMemoryBytes` |
| `Analytics.MaxSeries` | 100 to 100,000 (default 2,000) | New series past it go to `(other)` |
| `Analytics.MaxContainers` | 10 to 100,000 (default 500) | New containers past it go to `(other)` |
| `Analytics.RecorderStripes` | `0` (auto), or 1 to 64 rounded to a power of two | Restart required |
| `Analytics.ExcludePaths` | Globs (default `/v1.0/admin/analytics*`) | Live |
| `Analytics.SlowRequestThresholdMs` | 1 to 600,000 (default 100) | Live |
| `Analytics.SlowRequestMaxPerMinute` | 0 to 10,000 (default 60; `0` disables) | Live |
| `Analytics.SlowRequestRetentionDays` | 1 to 90 (default 7) | Memory keeps at most 1,000 entries |
| `Analytics.CaptureKeys` | `true` or `false` (default `true`) | Top keys and slow request keys; live |
| `Analytics.KeySampleRate` | 1 to 1,000,000 (default 100) | One in N requests feeds the top-keys sketch; live |
| `Analytics.TopKeysPerContainer` | 8 to 1,024 (default 32) | Live |
| `Analytics.CaptureClients` | `true` or `false` (default `true`) | RESP lib-name, HTTP User-Agent product, MCP client name; live |

**Live changes without restart:** eviction policy, memory limit (lowering it evicts immediately or,
under `noeviction`, refuses growth), sample size, keyspace notification flags, `stream-node-max-entries`, `stream-node-max-bytes`, active-expiry knobs,
snapshot delay. They change through `PUT /v1.0/admin/settings` and RESP `CONFIG SET`; `CONFIG GET`
reflects them. Changes that need a restart say so in the response and the dashboard, and a change
of mode in either direction carries a data-loss warning.

**Environment overrides:** `PEPPERX_MODE`, `PEPPERX_MEMORY_MAX_BYTES`,
`PEPPERX_MEMORY_EVICTION_POLICY`, `PEPPERX_ANALYTICS_ENABLED`.

---

## 5. Data types on the other protocols

`DATA_TYPES.md` is written from this section and the shipped behavior. The rules have to be
simple enough to state in a paragraph each.

### 5.1 Reading a structured value

Reading a hash, list, set, sorted set, or stream over REST (`GET /object`), S3 (`GetObject`),
WebSockets (`Read`), or MCP (`pepperx_object_read`) returns its **JSON envelope** with
`Content-Type: application/vnd.pepperx.value+json`. Strings are returned as their bytes, exactly as
today.

```json
{ "Type": "Hash", "Encoding": "Utf8", "Count": 2,
  "Value": { "name": "Ada", "visits": "42" },
  "FieldExpiresUtc": { "visits": "2026-12-06T00:00:00.000Z" } }

{ "Type": "List", "Encoding": "Utf8", "Count": 3, "Value": [ "job-1", "job-2", "job-3" ] }

{ "Type": "Set", "Encoding": "Utf8", "Count": 2, "Value": [ "blue", "red" ] }

{ "Type": "SortedSet", "Encoding": "Utf8", "Count": 2,
  "Value": [ { "Member": "ada", "Score": 120 }, { "Member": "grace", "Score": 99.5 } ] }

{ "Type": "Stream", "Encoding": "Utf8", "Count": 2, "LastId": "1733400000000-1",
  "Value": [ { "Id": "1733400000000-0", "Fields": [ "temp", "21.5" ] },
             { "Id": "1733400000000-1", "Fields": [ "temp", "21.7" ] } ],
  "Groups": [ { "Name": "workers", "LastDeliveredId": "1733400000000-0",
                "EntriesRead": 1, "Consumers": [ "w1" ], "Pending": 1 } ] }

{ "Type": "Json", "Value": { "name": "Ada", "langs": [ "en", "fr" ], "age": 36 } }

{ "Type": "BloomFilter", "Parameters": { "ErrorRate": 0.01, "Capacity": 1000, "Expansion": 2,
  "NonScaling": false }, "Info": { "Filters": 1, "Items": 2, "SizeBytes": 1880 },
  "Data": [ { "Iterator": 1, "Chunk": "<base64, BF.SCANDUMP format>" } ] }

{ "Type": "TopK", "Parameters": { "K": 3, "Width": 8, "Depth": 7, "Decay": 0.9 },
  "Value": [ { "Item": "page:/home", "Count": 412 } ], "Data": "<base64>" }

{ "Type": "TimeSeries", "Retention": 86400000, "DuplicatePolicy": "BLOCK",
  "Labels": { "sensor": "t1" }, "Rules": [ { "DestinationKey": "t1:hourly",
  "Aggregation": "avg", "BucketDuration": 3600000, "AlignTimestamp": 0 } ],
  "Count": 2, "Value": [ [ 1733400000000, 21.5 ], [ 1733400060000, 21.7 ] ] }

{ "Type": "VectorSet", "Dimensions": 3, "Quantization": "Q8", "Count": 1,
  "Value": [ { "Element": "doc:1", "Vector": [ 0.12, -0.4, 0.9 ],
               "Attributes": { "year": 1999 } } ] }
```

The other probabilistic types follow the Top-K shape: `CuckooFilter` (parameters, `Info`, and
`CF.SCANDUMP` chunks), `CountMinSketch` (`Width`, `Depth`, `Count`, `Data`), and `TDigest`
(`Compression`, `Count`, `Min`, `Max`, `Data`). Search indexes are not keys and have no envelope;
REST exposes them read-only at `GET /v1.0/containers/{c}/indexes` and `/indexes/{name}` (the
`FT.INFO` fields as JSON), and they are created and changed with `FT.*` over RESP or `/command`.

Rules that `DATA_TYPES.md` states one by one:

- **Order is deterministic.** Hash fields by field bytes, sets by member bytes, sorted sets by score
  then member (Redis order), lists by position, streams by id. Two reads of an unchanged value
  return identical bytes and the same ETag.
- **Encoding.** If any field, member, element, or stream field is not valid UTF-8, `Encoding` is
  `Base64` and every string inside `Value` (and the `FieldExpiresUtc` keys) is base64.
- **Scores** are JSON numbers, shortest round-trip; `inf` and `-inf` are the strings `"inf"` and
  `"-inf"`.
- **Stream fields** are a flat array of field, value pairs, because Redis allows repeated field
  names within one entry.
- **`Count`** is the total member count, even when the body is paged or truncated.
- **Size.** Values with more than `Storage.MaxRenderMembers` members are truncated with
  `"Truncated": true`. `?offset=&count=` pages through members of any structured value.
- **Headers.** `x-pepperx-value-type`, `x-pepperx-member-count`, and `x-pepperx-version` on REST GET
  and HEAD; `x-amz-meta-pepperx-value-type` on S3. `Content-Length` and ETag describe the JSON body.
  Range requests apply to the JSON body.
- **Listing.** Enumeration, search, and S3 `ListObjectsV2` show `ValueType`; `SizeBytes` (and S3
  `Size`) for a structured value is the member byte total, not the JSON length.
- **Geospatial and HyperLogLog** keys are a sorted set and a string respectively, exactly as Redis
  stores them, so a geo key reads as a `SortedSet` envelope whose scores are 52-bit geohashes. The
  metadata `EncodingHint` says `geo` or `hyperloglog`.
- **Over RESP**, `GET` on a structured key replies `WRONGTYPE`, as in Redis.
- **JSON** values put the document itself in `Value`, with key order and number formatting as
  stored. Non-UTF-8 does not arise (JSON strings are Unicode).
- **Sketches** (Bloom, Cuckoo, Count-min, Top-K, t-digest) are opaque: `Data` is base64 of the
  sketch, readable only by writing it back (or, for Bloom and Cuckoo, by `LOADCHUNK` on Redis).
  `Info` and Top-K's `Value` are informational and ignored on write.
- **Vector sets** report vectors as the stored (quantized) values converted back to floats, so a
  `Q8` or `BIN` set reads back with quantization error. Writing an envelope quantizes again.
- **Time series** samples are `[timestamp ms, value]` pairs in timestamp order. Compaction rules are
  written with the series; a destination key a rule names must already exist when the envelope is
  written.

### 5.2 Writing a structured value

**Send the same envelope you read**, with `Content-Type: application/vnd.pepperx.value+json`, to
REST `PUT /object`, S3 `PutObject`, WebSockets `Write` (`ValueType` plus `Value` fields), or MCP
`pepperx_object_write` (`valueType` plus `value`). The key's existing value (of any type) is
replaced with a new value of the envelope's `Type`, the same way `SET` replaces any value. Labels,
tags, metadata object, and expiry are set exactly as for a string write.

- `Count`, `Truncated`, and `LastId` are ignored on write. A stream envelope may include `Groups`
  (restored with their last delivered ids; pending entries are not restored) and must give entry
  ids in increasing order.
- Duplicate hash fields or set members in the envelope are a `400`. A list may contain duplicates.
- An envelope larger than `Storage.MaxStructuredWriteBytes` is a `413`.
- Any other `Content-Type`, including plain `application/json`, stores the body as a **string**.
  That is how PepperX behaves today, and it means an application that stores its own JSON documents
  is unaffected.
- Multipart uploads always produce strings.
- An empty structured value (no members) is not stored and the key is deleted, because Redis never
  keeps an empty hash, list, set, or sorted set. A stream with no entries but with `Groups` is kept,
  as Redis keeps it.

### 5.3 Metadata and expiry on structured values

`PUT /object/metadata` (labels, tags, metadata object) and `PUT /object/expiry` work on every type
and never change the value. Over RESP, `EXPIRE`, `TTL`, `PERSIST`, and the rest apply to any type.
Hash field expiry is available over RESP and the command interface.

### 5.4 The command interface

```
POST /v1.0/containers/{container}/command?key={key}
{ "Command": "HINCRBY", "Arguments": [ "visits", 1 ] }

200 { "Reply": 43 }
```

```
POST /v1.0/containers/{container}/transaction
{ "Watch": [ { "Key": "stock:42", "Version": 17 } ],
  "Commands": [
    { "Key": "stock:42", "Command": "DECRBY", "Arguments": [ 1 ] },
    { "Key": "orders",   "Command": "RPUSH",  "Arguments": [ "order-981" ] } ] }

200 { "Executed": true, "Replies": [ 6, 12 ] }
200 { "Executed": false, "Replies": null }        (a watched key changed)
```

- The key is in the URL (or in each transaction entry), never in `Arguments`, which are the
  command's remaining arguments. Commands with more than one key (`SMOVE`, `ZUNIONSTORE`, `LMOVE`,
  `RENAME`) take the extra keys as arguments, and they must be in the same container.
- Allowed: every data-type, string, bit, HyperLogLog, geo, stream, and key command in
  [§6](#6-resp-command-coverage) that is not blocking, pub/sub, connection, server, or transaction
  control.
- **Reply mapping** (documented as a table in `DATA_TYPES.md`): simple and bulk strings become
  JSON strings (base64 with `"ReplyEncoding": "Base64"` when not UTF-8), integers become numbers,
  doubles become numbers (`"inf"`, `"-inf"`, `"nan"` as strings), nil becomes `null`, arrays become
  arrays, maps become objects (or arrays of pairs when keys are not strings), sets become arrays,
  and booleans become booleans. A Redis error reply becomes `400` with `ApiErrorEnum.CommandError`
  and the Redis message verbatim (for example `WRONGTYPE Operation against a key holding the wrong
  kind of value`).
- `Version` for `Watch` comes from `x-pepperx-version` on any read, or from metadata.
- Keyless commands (D33) such as `FT.SEARCH`, `TS.MRANGE`, and `JSON.MGET` omit `?key=`; the index
  name or keys go in `Arguments`, and every key they reach must be in the URL's container.
- WebSockets `Command`/`Transaction` and MCP `pepperx_command`/`pepperx_transaction` take the same
  JSON and return the same replies.

---

## 6. RESP command coverage

All commands below work in **both modes** unless the Mode column says otherwise. Every family has a
parity script (T-RPS) and client interop cases (T-RIO). `COMMAND`, `COMMAND INFO`, and
`COMMAND DOCS` are generated from one `RespCommandTable` (arity, flags, key specs, ACL categories),
which the handler also uses for dispatch, arity errors, and key extraction.

| Family | Commands | Mode |
|---|---|---|
| Connection | `PING`, `ECHO`, `HELLO`, `SELECT`, `QUIT`, `RESET`, `AUTH` (error), `CLIENT ID/GETNAME/SETNAME/INFO/LIST/NO-EVICT/NO-TOUCH`, `COMMAND`, `COMMAND COUNT/INFO/DOCS/LIST`, `CONFIG GET/SET/RESETSTAT`, `INFO` (all sections, real values), `TIME`, `LASTSAVE`, `DBSIZE` | Both |
| Strings | `GET`, `SET` (all options), `SETNX`, `SETEX`, `PSETEX`, `GETEX`, `GETSET`, `GETDEL`, `MGET`, `MSET`, `MSETNX`, `STRLEN`, `APPEND`, `GETRANGE`, `SUBSTR`, `SETRANGE`, `INCR`, `DECR`, `INCRBY`, `DECRBY`, `INCRBYFLOAT`, `LCS` | Both |
| Bitmaps and bitfields | `SETBIT`, `GETBIT`, `BITCOUNT`, `BITPOS`, `BITOP` (every operation the pinned Redis supports), `BITFIELD`, `BITFIELD_RO` | Both |
| HyperLogLog | `PFADD`, `PFCOUNT`, `PFMERGE` | Both |
| Keys | `DEL`, `UNLINK`, `EXISTS`, `TYPE`, `KEYS`, `SCAN` (with `TYPE`), `RENAME`, `RENAMENX`, `COPY` (same db), `MOVE`, `TOUCH`, `RANDOMKEY`, `OBJECT ENCODING/FREQ/IDLETIME/REFCOUNT/HELP`, `MEMORY USAGE/STATS`, `DUMP`, `RESTORE` (REPLACE/ABSTTL/IDLETIME/FREQ, D36) | Both (`OBJECT FREQ/IDLETIME` and `MEMORY` report real values in Memory mode and documented approximations in Durable mode) |
| Flush | `FLUSHDB [ASYNC\|SYNC]`, `FLUSHALL [ASYNC\|SYNC]` | Both (`FLUSHALL` clears every RESP-mapped container) |
| Expiry | `EXPIRE`, `PEXPIRE`, `EXPIREAT`, `PEXPIREAT`, `PERSIST`, `TTL`, `PTTL`, `EXPIRETIME`, `PEXPIRETIME` | Both |
| Hashes | `HSET`, `HSETNX`, `HGET`, `HMGET`, `HMSET`, `HGETALL`, `HDEL`, `HEXISTS`, `HLEN`, `HSTRLEN`, `HKEYS`, `HVALS`, `HINCRBY`, `HINCRBYFLOAT`, `HRANDFIELD`, `HSCAN`, `HGETDEL`, `HGETEX`, `HSETEX` | Both |
| Hash field expiry | `HEXPIRE`, `HPEXPIRE`, `HEXPIREAT`, `HPEXPIREAT`, `HTTL`, `HPTTL`, `HEXPIRETIME`, `HPEXPIRETIME`, `HPERSIST` | Both |
| Lists | `LPUSH`, `RPUSH`, `LPUSHX`, `RPUSHX`, `LPOP`, `RPOP`, `LLEN`, `LRANGE`, `LINDEX`, `LSET`, `LINSERT`, `LREM`, `LTRIM`, `LPOS`, `LMOVE`, `RPOPLPUSH`, `LMPOP` | Both |
| Sets | `SADD`, `SREM`, `SMEMBERS`, `SISMEMBER`, `SMISMEMBER`, `SCARD`, `SPOP`, `SRANDMEMBER`, `SMOVE`, `SINTER`, `SINTERCARD`, `SINTERSTORE`, `SUNION`, `SUNIONSTORE`, `SDIFF`, `SDIFFSTORE`, `SSCAN` | Both |
| Sorted sets | `ZADD` (NX/XX/GT/LT/CH/INCR), `ZINCRBY`, `ZREM`, `ZCARD`, `ZSCORE`, `ZMSCORE`, `ZRANK`, `ZREVRANK` (WITHSCORE), `ZCOUNT`, `ZLEXCOUNT`, `ZRANGE` (BYSCORE/BYLEX/REV/LIMIT/WITHSCORES), `ZRANGESTORE`, `ZREVRANGE`, `ZRANGEBYSCORE`, `ZREVRANGEBYSCORE`, `ZRANGEBYLEX`, `ZREVRANGEBYLEX`, `ZREMRANGEBYRANK`, `ZREMRANGEBYSCORE`, `ZREMRANGEBYLEX`, `ZPOPMIN`, `ZPOPMAX`, `ZMPOP`, `ZRANDMEMBER`, `ZUNION`, `ZINTER`, `ZDIFF`, `ZUNIONSTORE`, `ZINTERSTORE`, `ZDIFFSTORE`, `ZINTERCARD`, `ZSCAN` | Both |
| Geospatial | `GEOADD` (NX/XX/CH), `GEOPOS`, `GEODIST`, `GEOHASH`, `GEOSEARCH`, `GEOSEARCHSTORE`, `GEORADIUS`, `GEORADIUSBYMEMBER`, `GEORADIUS_RO`, `GEORADIUSBYMEMBER_RO` | Both |
| Streams | `XADD` (NOMKSTREAM, MAXLEN/MINID with `=`/`~` and LIMIT, explicit, `*`, and `ms-*` ids), `XLEN`, `XRANGE`, `XREVRANGE`, `XREAD` (COUNT, BLOCK, `$`, `+`), `XDEL`, `XTRIM`, `XSETID`, `XGROUP CREATE/CREATECONSUMER/DELCONSUMER/DESTROY/SETID`, `XREADGROUP` (`>`, ids, NOACK, BLOCK), `XACK`, `XPENDING` (summary and extended, IDLE), `XCLAIM` (all options), `XAUTOCLAIM`, `XINFO STREAM [FULL]/GROUPS/CONSUMERS` | Both |
| JSON | `JSON.SET` (NX/XX), `JSON.GET` (paths, INDENT/NEWLINE/SPACE), `JSON.MGET`, `JSON.MSET`, `JSON.MERGE`, `JSON.DEL`, `JSON.FORGET`, `JSON.TYPE`, `JSON.CLEAR`, `JSON.TOGGLE`, `JSON.NUMINCRBY`, `JSON.NUMMULTBY`, `JSON.STRAPPEND`, `JSON.STRLEN`, `JSON.ARRAPPEND`, `JSON.ARRINDEX`, `JSON.ARRINSERT`, `JSON.ARRLEN`, `JSON.ARRPOP`, `JSON.ARRTRIM`, `JSON.OBJKEYS`, `JSON.OBJLEN`, `JSON.RESP`, `JSON.DEBUG MEMORY` | Both (D28) |
| Bloom and Cuckoo | `BF.RESERVE`, `BF.ADD`, `BF.MADD`, `BF.INSERT`, `BF.EXISTS`, `BF.MEXISTS`, `BF.CARD`, `BF.INFO`, `BF.SCANDUMP`, `BF.LOADCHUNK`, `CF.RESERVE`, `CF.ADD`, `CF.ADDNX`, `CF.INSERT`, `CF.INSERTNX`, `CF.EXISTS`, `CF.MEXISTS`, `CF.DEL`, `CF.COUNT`, `CF.INFO`, `CF.SCANDUMP`, `CF.LOADCHUNK` | Both (D29) |
| Count-min, Top-K, t-digest | `CMS.INITBYDIM`, `CMS.INITBYPROB`, `CMS.INCRBY`, `CMS.QUERY`, `CMS.MERGE`, `CMS.INFO`, `TOPK.RESERVE`, `TOPK.ADD`, `TOPK.INCRBY`, `TOPK.QUERY`, `TOPK.COUNT`, `TOPK.LIST`, `TOPK.INFO`, `TDIGEST.CREATE`, `TDIGEST.ADD`, `TDIGEST.MERGE`, `TDIGEST.RESET`, `TDIGEST.QUANTILE`, `TDIGEST.CDF`, `TDIGEST.RANK`, `TDIGEST.REVRANK`, `TDIGEST.BYRANK`, `TDIGEST.BYREVRANK`, `TDIGEST.MIN`, `TDIGEST.MAX`, `TDIGEST.TRIMMED_MEAN`, `TDIGEST.INFO` | Both (D29) |
| Time series | `TS.CREATE`, `TS.ALTER`, `TS.ADD`, `TS.MADD`, `TS.INCRBY`, `TS.DECRBY`, `TS.DEL`, `TS.GET`, `TS.MGET`, `TS.RANGE`, `TS.REVRANGE`, `TS.MRANGE`, `TS.MREVRANGE`, `TS.QUERYINDEX`, `TS.INFO [DEBUG]`, `TS.CREATERULE`, `TS.DELETERULE` | Both (D30) |
| Vector sets | `VADD`, `VSIM`, `VREM`, `VCARD`, `VDIM`, `VEMB`, `VGETATTR`, `VSETATTR`, `VINFO`, `VLINKS`, `VRANDMEMBER`, and any other `V*` command in the pinned release | Both (D31) |
| Query Engine | `FT.CREATE`, `FT.ALTER`, `FT.DROPINDEX`, `FT.INFO`, `FT._LIST`, `FT.SEARCH`, `FT.AGGREGATE`, `FT.CURSOR READ/DEL`, `FT.EXPLAIN`, `FT.EXPLAINCLI`, `FT.PROFILE`, `FT.ALIASADD/UPDATE/DEL`, `FT.TAGVALS`, `FT.SPELLCHECK`, `FT.DICTADD/DEL/DUMP`, `FT.SYNUPDATE/SYNDUMP`, `FT.CONFIG GET/SET` | Both (D32) |
| Redis 8.x additions (D36) | `SORT`, `SORT_RO`, `DELEX`, `DIGEST`, `MSETEX`, `INCREX`, `SET IFEQ` and related, `LMOVEM`, `BLMOVEM`, `ZMOVE`, `ZMOVEMEMBER`, `BZMOVE`, `SDIFFCARD`, `SUNIONCARD`, `BITRANGEINTARRAY`, `XACKDEL`, `XDELEX`, `XNACK`, `TS.READ`, `TS.NRANGE`, `TS.QUERYLABELS`, `VISMEMBER`, `VRANGE`, `JSON.NUMPOWBY`, set-member expiry (`SADDEX`, `SEXPIRE` family, `STTL`, `SPERSIST`). `RESP_API.md` is the complete list, generated from `COMMAND LIST`. | Both |
| Blocking | `BLPOP`, `BRPOP`, `BLMOVE`, `BRPOPLPUSH`, `BLMPOP`, `BZPOPMIN`, `BZPOPMAX`, `BZMPOP`, `XREAD BLOCK`, `XREADGROUP BLOCK` | Both (D20) |
| Transactions | `MULTI`, `EXEC`, `DISCARD`, `WATCH`, `UNWATCH` | Both (D10) |
| Pub/sub | `SUBSCRIBE`, `UNSUBSCRIBE`, `PSUBSCRIBE`, `PUNSUBSCRIBE`, `PUBLISH`, `PUBSUB CHANNELS/NUMSUB/NUMPAT`, sharded `SSUBSCRIBE`, `SUNSUBSCRIBE`, `SPUBLISH`, `PUBSUB SHARDCHANNELS/SHARDNUMSUB` | Both (D18) |
| Keyspace notifications | `__keyspace@<db>__:<key>`, `__keyevent@<db>__:<event>`, all Redis flag classes including hash-field-expiry events | Both (D19) |
| Not supported | `EVAL*`, `SCRIPT`, `FUNCTION`, `FCALL*`, `ACL`, `MODULE`, `MONITOR`, `CLIENT KILL/PAUSE/UNPAUSE/UNBLOCK/TRACKING`, `DEBUG`, `SAVE`, `BGSAVE`, `BGREWRITEAOF`, `REPLICAOF`, `SLAVEOF`, `CLUSTER`, `SWAPDB`, `MIGRATE`, `WAIT`, `WAITAOF`, `FAILOVER`, `SHUTDOWN`, `PFDEBUG`, `PFSELFTEST`, `FT.ADD`/`FT.GET` and other commands the pinned Redis itself no longer ships | Reply `-ERR unknown command '<cmd>', with args beginning with: ...` exactly as Redis words it |

**HyperLogLog** uses Redis's exact representation (the `HYLL` header, sparse and dense encodings,
MurmurHash64A, the same register estimator), so `PFCOUNT` returns the same number Redis does for the
same inputs, and an HLL string copied between PepperX and Redis with `GET`/`SET` keeps working.

**Geospatial** uses Redis's 52-bit geohash interleaving, its WGS84 bounds, and its haversine
distance with the same earth radius, so `GEOPOS`, `GEODIST`, `GEOHASH`, and search ordering match
Redis to the digit.

---

## 7. Error mapping

| Condition | REST | S3 | RESP | WebSockets / MCP |
|---|---|---|---|---|
| Memory mode: write exceeds `MaxMemoryBytes`, nothing evictable | `507 Insufficient Storage`, `InsufficientStorage` | `503 SlowDown` naming the memory limit | `-OOM command not allowed when used memory > 'maxmemory'.` | `InsufficientStorage` |
| String over the size ceiling | `413 ObjectTooLarge` | `EntityTooLarge` | `-ERR string exceeds maximum allowed size (proto-max-bulk-len)` | `ObjectTooLarge` |
| Envelope over `MaxStructuredWriteBytes` | `413 ObjectTooLarge` | `EntityTooLarge` | n/a | `ObjectTooLarge` |
| Malformed envelope (bad JSON, unknown `Type`, duplicate members, decreasing stream ids, bad base64, non-numeric score) | `400 InvalidValueEnvelope` naming the problem and the JSON path | `400 InvalidArgument` | n/a | `InvalidValueEnvelope` |
| Command against the wrong type | `400 CommandError` with the Redis text | n/a | `-WRONGTYPE Operation against a key holding the wrong kind of value` | `CommandError` |
| Any other Redis error from a command | `400 CommandError` with the Redis text | n/a | The Redis text | `CommandError` |
| Command not allowed on the command interface | `400 CommandNotAllowed` | n/a | n/a | `CommandNotAllowed` |
| Transaction aborted by a watched key | `200` with `Executed: false` | n/a | Null array (RESP2 `*-1`, RESP3 `_`) | `Executed: false` |
| Durable pub/sub message over 7,900 bytes | n/a | n/a | `-ERR message exceeds 7900 bytes in Durable mode` | n/a |
| Rehydrate in Memory mode | `409 NotSupportedInMode` | n/a | n/a | n/a |
| Restart in Memory mode without confirmation | `409 DataLossConfirmationRequired` | n/a | n/a | n/a |
| Memory-only endpoint in Durable mode (`/admin/memory`) | `404 NotSupportedInMode` | n/a | n/a | `NotSupportedInMode` |

---

## 8. New and modified files

### New files (one public type per file)

**Core, shared (`src/PepperX.Core/DataTypes/`):** `IDataTypeEngine.cs`, `DataTypeEngineFactory.cs`,
`ValueEnvelope.cs`, `ValueEnvelopeReader.cs`, `ValueEnvelopeWriter.cs`, `ValueSnapshotCodec.cs`
(binary encoding for PXE1 v2), `StreamId.cs`, `StreamEntry.cs`, `StreamGroupInfo.cs`,
`StreamPendingEntry.cs`, `ScoreBound.cs`, `LexBound.cs`, `ScoreFormatter.cs`, `GeoHash.cs`,
`GeoMath.cs`, `HyperLogLog.cs`, `MurmurHash64A.cs`, `BitOperations.cs`, `BitFieldOperation.cs`,
`GlobPattern.cs`, `CommandReply.cs` (typed reply tree), `CommandReplyJsonMapper.cs`,
`KeyLockOrder.cs`, plus request and result types per operation family (`HashSetResult.cs`,
`ListPopResult.cs`, `SortedSetRangeQuery.cs`, `StreamReadQuery.cs`, and so on; named types, no
tuples).

**Core, cross-cutting:** `Services/TransactionCoordinator.cs`, `Services/IPubSubBroker.cs`,
`Services/LocalPubSubBroker.cs`, `Services/PostgresqlPubSubBroker.cs`,
`Services/BlockingRegistry.cs`, `Services/StructuredSnapshotWriter.cs`,
`Services/HashFieldExpiryService.cs`, `Enums/ValueTypeEnum.cs`, `Enums/ServerModeEnum.cs`,
`Enums/EvictionPolicyEnum.cs`, `Settings/MemoryStorageSettings.cs`,
`Exceptions/CommandException.cs`, `Exceptions/InsufficientStorageException.cs`,
`Exceptions/InvalidValueEnvelopeException.cs`.

**Memory mode (`src/PepperX.Core/Memory/`, `Database/Memory/`, `Storage/Memory/`):** `MemoryStore`,
`MemoryContainer`, `MemoryContainerGate`, `MemoryEntry`, `MemoryValue` and one subclass per type,
`SkipList`, `StreamTree`, `ByteKey`, `MemoryPayload`, `MemoryPayloadStream`, `MemoryLockTable`,
`MemoryAccountant`, `MemoryEvictor`, `EvictionPool`, `MemoryExpiryIndex`, `MemoryActiveExpiry`,
`MemoryDataTypeEngine`, `MemoryStatistics`, `MemoryMetadataDatabaseDriver` with
`Implementations/Memory*Methods.cs` for each interface, and `MemoryExtentStorageDriver`.

**Durable mode (`src/PepperX.Core/Database/Postgresql/`):** `PostgresqlDataTypeEngine.cs`,
`Implementations/PostgresqlHashMethods.cs`, `PostgresqlListMethods.cs`, `PostgresqlSetMethods.cs`,
`PostgresqlSortedSetMethods.cs`, `PostgresqlStreamMethods.cs`, `PostgresqlKeyLockMethods.cs`,
`Queries/` files for each, and migration 7 in `PostgresqlMigrations.cs`.

**Server (`src/PepperX.Server/Api/Resp/`):** `RespCommandTable.cs`, `RespCommandSpec.cs`,
`RespKeySpec.cs`, one file per family (`RespStringCommands`, `RespBitCommands`,
`RespHyperLogLogCommands`, `RespKeyCommands`, `RespHashCommands`, `RespListCommands`,
`RespSetCommands`, `RespSortedSetCommands`, `RespGeoCommands`, `RespStreamCommands`,
`RespTransactionCommands`, `RespPubSubCommands`, `RespServerCommands`), `RespReplyWriter.cs`
(`CommandReply` to RESP2 and RESP3), and `RespKeyspaceNotifier.cs`. `RespProtocolHandler.cs` (958
lines today) shrinks to framing, connection state, and dispatch.

**Redis 8 types (`src/PepperX.Core/DataTypes/Json/`, `Probabilistic/`, `TimeSeries/`, `Vectors/`,
`Search/`):** `JsonDocument`, `JsonPath` (JSONPath and legacy parser and evaluator),
`JsonFormatter`; `BloomFilter`, `ScalingBloomFilter`, `CuckooFilter`, `CountMinSketch`, `TopK`
(HeavyKeeper), `TDigest`, `ChunkDumpCodec`; `TimeSeriesChunk`, `Aggregator` (one per aggregation),
`LabelFilter`, `CompactionRule`; `HnswGraph`, `VectorQuantizer`, `RandomProjection`,
`VectorFilterExpression`; `SearchIndexDefinition`, `Tokenizer`, `SnowballStemmer`, `StopWords`,
`QueryParser` (per dialect), `QueryPlan`, `Scorer` (BM25STD, BM25, TFIDF, TFIDF.DOCNORM, DISMAX,
DOCSCORE, HAMMING), `AggregatePipeline`, `Reducer` (one per reducer), `ApplyExpression`,
`SearchCursorTable`, `MemorySearchIndex`, `PostgresqlSearchIndex`. RESP families
`RespJsonCommands`, `RespBloomCommands`, `RespCuckooCommands`, `RespCountMinCommands`,
`RespTopKCommands`, `RespTDigestCommands`, `RespTimeSeriesCommands`, `RespVectorSetCommands`,
`RespSearchCommands`.

**Server REST:** `Api/Rest/CommandRoutes.cs` (command and transaction), `Api/Rest/MemoryRoutes.cs`,
`Api/Rest/IndexRoutes.cs`.

**Analytics (D41, Phase M25):** `src/PepperX.Core/Analytics/` (`AnalyticsRecorder`, stripes, series
and container handles, `AnalyticsHistogram` and its codec, `AnalyticsSizeHistogram`, `SpaceSavingSketch`,
`AnalyticsOperationRegistry`, `RestRouteNormalizer`, `AnalyticsPathFilter`, the minute rollups and
`AnalyticsMinuteFlusher`, `AnalyticsRollupWriter`, `AnalyticsFlushService`, `AnalyticsSampler`,
`AnalyticsQuery` and `AnalyticsQueryService`, `IAnalyticsStore` and `MemoryAnalyticsStore`),
`Database/Postgresql/Implementations/PostgresqlAnalyticsStore.cs` (tables in migration 7),
`Settings/AnalyticsSettings.cs`, the `Analytics*Enum` enums and the `Responses/Analytics*` models;
`src/PepperX.Server/Analytics/` (`AnalyticsHost`, `AnalyticsComposition`, `AnalyticsGaugeCollector`,
`AnalyticsArguments`), `Api/Rest/AnalyticsRoutes.cs`, `Api/Rest/AnalyticsOpenApi.cs`,
`Api/Websockets/WsAnalyticsRequest.cs`, `Api/Resp/RespAnalyticsState.cs`; tests
`AnalyticsHistogramSuite`, `AnalyticsRecorderSuite`, `AnalyticsRollupSuite`, `AnalyticsClusterSuite`,
`AnalyticsProtocolSuite`, `AnalyticsApiSuite`, `AnalyticsTestApi.cs`; the dashboard's
`views/AnalyticsView.jsx`, `views/analytics/*Panel.jsx`, `components/analytics/` (toolbar, view select,
`ChartFrame`, the four charts, `ShareMenu`), `components/AnalyticsSettings.jsx`,
`hooks/useAnalyticsParams.js`, `utils/analytics.js`, `utils/analyticsMock.js`, `qa/downloads.mjs`; the
SDKs' `PepperXRestClient.Analytics.cs`, `PepperXWebsocketClient.Analytics.cs`, and `Models/Analytics*`
(C#), `pepperx/analytics.py`, `src/analytics.ts`, and the fixtures under `sdk/fixtures/analytics/`;
`ANALYTICS.md`.

**Tests:** `TestTarget.cs`, `TestTargetEnum.cs`, `SharedMemoryServer.cs`, `TwoNodeCluster.cs`,
`RedisScript.cs` (generalized from `RespScriptStep`), `RedisParityRunner.cs`,
`MultiConnectionScript.cs`, `RedisFuzzer.cs`, `Fixtures/` (a v0.1.4 database dump for migration
tests), and the suites in Appendix A.

**Docs and assets:** `DATA_TYPES.md`, `MEMORY_MODE.md`, `SEARCH.md`, `docker/compose.memory.yaml`,
`docker/config/memory.json`, `pepperx.memory.json`, `docker/grafana/dashboards/pepperx-memory.json`,
`docker/grafana/dashboards/pepperx-data-types.json`, `tests/RedisBenchmark.sh` and `.bat`,
`tests/redis-py/interop.py`, `tests/ioredis/interop.mjs`, `tests/newman.sh` and `.bat`.

### Modified files (highlights)

`StorageDriverTypeEnum`, `DatabaseTypeEnum`, `StorageSettings`, `RespSettings`,
`RequestHistorySettings`, `SettingsManager`, `MetadataDatabaseDriverFactory`, a new
`ExtentStorageDriverFactory` (replacing direct construction in `PepperXServer` and `Bootstrapper`),
`PepperXServer`, `Bootstrapper`, `Extent`, `ObjectMetadata`, `ObjectEvent`, `ObjectEventTypeEnum`,
`EnumerationQuery`, `Converters`, `PostgresqlExtentMethods` (new columns, version bump on write),
`ExtentHeader`, `ExtentFormatConstants`, `ExtentFormatReader`, `ExtentFormatWriter` (format version
2), `RehydrationService`, `JanitorService`, `ExpirySweeperService`, `ObjectReadService`,
`ObjectWriteService`, `ObjectDeleteService`, `StatisticsService`, `ContainerCacheManager` call
sites, every REST route file, the S3, WebSocket, and MCP handlers, `PepperXTelemetry`,
`TelemetryModule`, `ApiErrorEnum`, `docker/compose.test.yaml`.

---

## 9. Conformance rules that apply most here

- **No `var`, no tuples, usings inside the namespace, one public type per file, XML docs on public
  members, `_PascalCase` private fields, `ConfigureAwait(false)` on every await in Core and Server,
  a `CancellationToken` on every async method, `TreatWarningsAsErrors`.** The engine interface has
  well over a hundred operations; each returns a named type.
- **SQL only in `Database/Postgresql/Queries/`**, handwritten and parameterized. Member values are
  always parameters (`bytea`), never interpolated.
- **No `lock` around an `await`.** Memory stripes and gates are async-aware. Lock order is always
  ascending, in both modes, and `KeyLockOrder` is the single place that computes it.
- **No hidden allocations on the Memory-mode hot path.** `GET`/`SET`/`INCR`/`HGET`/`HSET` must not
  allocate beyond the reply buffer and the value: no LINQ, no capturing closures, no binary-to-string
  conversions except the cached object key.
- **Core references no protocol types.** `CommandReply` is a Core type; RESP framing stays in Server.
- **Tunables are properties over private defaults**, not `const`.
- **Existing interfaces keep their shape.** New capabilities go on new interfaces
  (`IDataTypeEngine`, `IPubSubBroker`); if an existing interface needs a member, it gets a default
  implementation and a Progress Log note.
- **Docs: no em-dashes, humanizer pass on every prose document.**

---

## Phase M0: Foundations

- [x] **M0-01** Add `Memory` to `StorageDriverTypeEnum` and `DatabaseTypeEnum`.
- [x] **M0-02** `ValueTypeEnum`, `ServerModeEnum`, `EvictionPolicyEnum` (Redis-name serialization,
  PascalCase accepted).
- [x] **M0-03** `MemoryStorageSettings` and the new `Storage`, `Resp`, and `RequestHistory` settings
  per [§4](#4-settings-and-configuration), with clamped setters, `Validate`, and `Clone`.
- [x] **M0-04** `PepperXSettings.Mode` (computed) and mode validation (D1); `SettingsManager`
  environment overrides; a startup failure prints one line and exits non-zero.
- [x] **M0-05** `ExtentStorageDriverFactory` and the `Memory` branch in
  `MetadataDatabaseDriverFactory` (throwing until M2 and M3 land, under a test that expects it).
- [x] **M0-06** `ApiErrorEnum`: `InsufficientStorage`, `NotSupportedInMode`,
  `DataLossConfirmationRequired`, `InvalidValueEnvelope`, `CommandError`, `CommandNotAllowed`, with
  HTTP mapping in `RouteHelpers`.
- [x] **M0-07** Pin the Redis 8.x parity image (D4) in `docker/compose.test.yaml`; re-run the
  existing `RespRedisParitySuite` against it and re-baseline any reply that changed since 7.4,
  recording each change in the Progress Log.
- [x] **M0-08** Owner confirmation of D3 recorded in the Progress Log: all Redis 8 types are in
  v0.2.0.

**Tests:** T-SET-01 to T-SET-40. **Gate:** zero-warning build on net10.0; all existing
suites green.

---

## Phase M1: Value model, envelope, and codecs

- [x] **M1-01** `ValueType`, `Version`, `MemberCount`, `MemberBytes`, `EncodingHint` on `Extent`,
  `ObjectMetadata`, `ObjectEvent`, and response DTOs; `Modified` event type and `Command` (D22).
- [x] **M1-02** `IDataTypeEngine` with every operation family, its request and result types, and
  `CommandReply`. Document each operation's Redis command and complexity in XML docs.
- [x] **M1-03** `ValueEnvelopeWriter` and `ValueEnvelopeReader` per
  [§5](#5-data-types-on-the-other-protocols), with deterministic ordering, UTF-8 detection and
  base64, score formatting, paging, truncation, and error reporting by JSON path.
- [x] **M1-04** `ValueSnapshotCodec`: compact binary encoding of each type for PXE1 version 2, and
  `ExtentFormat*` support for version 2 headers with `ValueType`. Version 1 files still read.
- [x] **M1-05** Shared algorithms, each unit-tested against vectors captured from the pinned Redis:
  `ScoreFormatter` (RESP2 and RESP3 double formatting), `ScoreBound`, `LexBound`, `GlobPattern`,
  `StreamId` (parse, compare, increment, `*` and `ms-*` generation), `GeoHash` and `GeoMath`,
  `HyperLogLog` with `MurmurHash64A` (sparse, dense, merge, estimator), `BitOperations`, and
  `BitFieldOperation`.
- [x] **M1-06** `CommandReplyJsonMapper` per [§5.4](#54-the-command-interface).

**Tests:** T-ENV-01 to T-ENV-60, T-ALG-01 to T-ALG-80. **Gate:** codecs and algorithms match Redis
vectors exactly.

---

## Phase M2: Memory storage driver

- [x] **M2-01** `MemoryPayload` and `MemoryPayloadStream` (segmented, immutable, seekable, ranges).
- [x] **M2-02** `MemoryExtentStorageDriver` implementing all of `IExtentStorageDriver`, hashing while
  reading and enforcing `MaxObjectBytes` before buffering an oversized body.
- [x] **M2-03** Expiry records, manifests, capacity (limit and accounted bytes), multipart parts
  counted against the memory limit, temp cleanup returning 0.

**Tests:** T-MSD-01 to T-MSD-40 and the storage contract suite T-CON-S for both drivers. **Gate:**
contract parity with the disk driver.

---

## Phase M3: Memory metadata driver

- [x] **M3-01** `MemoryStore`: containers, RESP index map (unique), ordered key index, label and tag
  indexes, side tables.
- [x] **M3-02** `MemoryContainerMethods`, `MemoryExtentMethods` (the full active/deleting state
  machine, expiry conditions with `beforeCommit`, claim, counts, enumeration with every
  `EnumerationQuery` field), `MemoryReadLeaseMethods` (D16), `MemoryNodeMethods`,
  `MemoryEventMethods`, `MemoryRequestHistoryMethods` (ring buffer, D24), `MemoryMultipartMethods`.
- [x] **M3-03** `MemoryMetadataDatabaseDriver`; enumeration stable under concurrent writes.

**Tests:** T-MMD-01 to T-MMD-60, plus every `Database*Suite` case on the Memory target. **Gate:**
metadata contract suites green on both drivers with identical case lists.

---

## Phase M4: Memory accounting and eviction

- [x] **M4-01** `MemoryAccountant` with the formula in [§3.3](#33-memory-mode), and `MemoryStatistics`.
- [x] **M4-02** Admission under the key stripe: reserve, evict if needed, retry once, else
  `InsufficientStorageException`. Shrinking writes never fail.
- [x] **M4-03** `MemoryEvictor` and `EvictionPool` with all eight policies, Redis-style LRU clock and
  logarithmic LFU counter with decay (`lfu-log-factor` 10, `lfu-decay-time` 1). Eviction publishes
  `Deleted` with reason `Evicted` and the `evicted` notification.
- [x] **M4-04** Live limit and policy changes; background eviction after lowering the limit.

**Tests:** T-ACC-01 to T-ACC-30, T-EVI-01 to T-EVI-45. **Gate:** exact accounting for every type;
each policy picks the right victims.

---

## Phase M5: Memory expiry

- [x] **M5-01** `MemoryExpiryIndex`, lazy expiry on every access path, `Expired` emitted once.
- [x] **M5-02** `MemoryActiveExpiry` for keys and hash fields (D17), with the `pepperx.expiry.*`
  metrics, a 25 ms budget per pass, and an injectable clock for tests.
- [x] **M5-03** All existing expiry semantics hold in Memory mode.

**Tests:** T-EXP-01 to T-EXP-40. **Gate:** expiry parity with Durable mode and Redis.

---

## Phase M6: Memory engine and server wiring

- [x] **M6-01** `MemoryDataTypeEngine` for every operation in `IDataTypeEngine` (strings, bits, HLL,
  keys, hashes with field expiry, lists, sets, sorted sets, geo, streams), atomic under stripes
  (D9), honoring the parity checklist.
- [x] **M6-02** `PepperXServer` in Memory mode: drivers from the factories; skip the cache manager,
  rehydration service, snapshot writer, and Durable sweeper; start active expiry; force the D2
  settings with warnings; startup banner; shutdown log of discarded keys and bytes.
- [x] **M6-03** `Bootstrapper` rehydrate refuses in Memory mode (exit code 2, one line).
- [x] **M6-04** `StatisticsService` mode and memory section.

**Tests:** T-SRV-01 to T-SRV-35; every existing suite that is not inherently Durable runs on the
Memory target. **Gate:** the whole existing product works in Memory mode before new RESP features.

---

## Phase M7: Durable schema

- [x] **M7-01** Migration 7 per [§3.4](#34-durable-mode-structured-values): idempotent, version-gated,
  a no-op on a second start, and safe on a database with v0.1.4 data (existing extents become
  `value_type = String`, `version = 0`).
- [x] **M7-02** `Converters` and `PostgresqlExtentMethods` read and write the new columns; every
  write path bumps `version`.
- [x] **M7-03** Queries for each member table, in `Queries/`.
- [x] **M7-04** The Redis 8 type tables (JSON, sketches, time series, vector sets, search) in the same
  migration, so a v0.2.0 database has one schema version; their queries land with each type's phase.

**Tests:** T-DMG-01 to T-DMG-15. **Gate:** migration clean on a fresh database and on a copy of a
v0.1.4 database (fixture dump committed under `src/Test.Shared/Fixtures/`).

---

## Phase M8: Durable engine

- [x] **M8-01** `PostgresqlKeyLockMethods`: 64-bit lock ids from container id and key, ascending
  acquisition, transaction scope.
- [x] **M8-02** `PostgresqlDataTypeEngine` for every operation in `IDataTypeEngine`, one transaction
  per command (D8), using the member tables. String commands run the existing services inside the
  key lock, so strings keep their extent files, checksums, cache, and leases.
- [x] **M8-03** Replace the compare-and-swap loop for the `INCR` family and the other read-modify-write
  string commands with the key lock; `Resp.CasRetryCount` becomes ignored and documented as obsolete.
- [x] **M8-04** List position allocation and renumbering; sorted-set rank queries; stream id
  generation under the key lock; consumer-group pending-entries bookkeeping.
- [x] **M8-05** Hash field expiry: lazy checks in every hash query (`expires_utc > now()`), and the
  sweeper extended to delete expired fields (and the key when the last field expires), with
  `hexpired` notifications.
- [x] **M8-06** `StructuredSnapshotWriter` (D7): dirty tracking, debounced writes, synchronous mode at
  `0`, pickup of dirty values left by a dead node, and the `snapshot_utc` column.
- [x] **M8-07** `RehydrationService`: version 2 snapshots rebuild member rows; `Verify` reports stale
  snapshots; `Rebuild` restores values as of their snapshot.
- [x] **M8-08** Replacement between string and structured values through the existing replace path;
  janitor purges member rows (cascade) and snapshot files.
- [x] **M8-09** Janitor removes extent files with no `extents` row older than one hour (orphans from
  aborted Durable transactions, D10), logged at Info.
- [x] **M8-10** Cache manager bypass for structured values (D21).

**Tests:** T-DEN-01 to T-DEN-60, T-DSN-01 to T-DSN-25. **Gate:** every engine operation passes the
same engine contract suite (T-ENG) as the Memory engine; two-node atomicity cases green.

---

## Phase M8A: Backups and extent references (D37)

- [x] **M8A-01** Migration 7 (unreleased, so the same migration): `backups`, `backup_extents` with the
  foreign keys in D37, extent states `Pending` and `Retained`, snapshot extent records (one per
  snapshot of a structured value), and the indexes the reference check needs.
- [x] **M8A-02** Write path: an intent row (`Pending`) before every extent file write (strings,
  multipart completion, snapshots), promoted in the committing transaction; aborted writes leave a
  `Pending` row the janitor reclaims after `Storage.PendingExtentTimeoutSeconds` (default 3,600).
- [x] **M8A-03** Delete, replace, expiry, container delete, and flush: an extent referenced by a
  backup becomes `Retained` instead of deleting; the janitor destroys a file only when the extent is
  neither live nor referenced. Read leases and delete drain apply as today.
- [x] **M8A-04** `BackupService`: create a backup of a container or the node (forces a snapshot of
  every dirty structured value, records every live extent, writes a metadata export file through the
  storage driver), list, read, delete (releases references), retention (`Backups.RetentionDays`,
  `Backups.MaxBackups`), and progress for long backups.
- [x] **M8A-05** Restore: into the same or a new container, and `rehydrate --from-backup <id>` for a
  whole node; restored objects get new live references to the same extents (no copying of payloads).
- [x] **M8A-06** The janitor's M8-09 orphan deletion is replaced by reporting: a file with no row is
  logged at Warn and counted (`pepperx.storage.unreferenced_files`, `pepperx.storage.unreferenced_bytes`),
  and `rehydrate --mode Verify` lists them.
- [x] **M8A-07** Events (`BackupCreated`, `BackupDeleted`, `BackupRestored`), telemetry (backup
  duration, bytes, retained extents and bytes), and the stats endpoint's backup section.
- [x] **M8A-08** Memory mode refuses backups with `NotSupportedInMode`; the surfaces report
  `Applicable: false`.
- [x] **M8A-09** Whole product, each in its phase: REST routes and OpenAPI (M13: `POST/GET
  /v1.0/backups`, `GET/DELETE /v1.0/backups/{id}`, `POST /v1.0/backups/{id}/restore`), WebSocket and
  MCP operations (M14), Grafana panels (M15), a Backups page in the dashboard (M16), SDK methods in
  C#, Python, and JavaScript (M17), a Postman folder (M18), docs in `PEPPERX.md`, `REST_API.md`,
  `DATA_TYPES.md`, and a new `BACKUPS.md` (M22).

**Tests:** T-BKP-01 to T-BKP-50. **Gate:** no extent referenced by a backup is ever destroyed, under
delete, replace, expiry, container delete, janitor runs, and a restored older database; restore
returns every object byte for byte.

---

## Phase M9: RESP restructuring, strings, bits, HyperLogLog, keys, server commands

- [x] **M9-01** `RespCommandTable` for every command in [§6](#6-resp-command-coverage); `COMMAND`,
  `COMMAND INFO`, `COMMAND DOCS`, `COMMAND COUNT`, and `COMMAND LIST` generated from it; arity errors
  in Redis's text.
- [x] **M9-02** Split `RespProtocolHandler` into framing, dispatch, and per-family files over
  `IDataTypeEngine`; `RespReplyWriter` for RESP2 and RESP3; `denyoom` refusal in Memory mode;
  telemetry once in dispatch.
- [x] **M9-03** String, bit, HyperLogLog, and key families, both modes.
- [x] **M9-04** `INFO` with real `server`, `clients`, `memory`, `stats`, `persistence` (Durable:
  PostgreSQL and snapshot state; Memory: disabled), `keyspace`, `commandstats`, and `errorstats`
  sections; `CONFIG GET/SET` for the keys in §4 plus the read-only keys clients probe.
- [x] **M9-05** `OBJECT` and `MEMORY` per mode; `CLIENT INFO/LIST/NO-EVICT/NO-TOUCH`; `RESET`.

**Tests:** T-STR, T-BIT, T-HLL, T-KEY, T-SRVC, and their T-RPS scripts, per target. **Gate:**
existing RESP suites green on both targets; new parity scripts match Redis byte for byte.

---

## Phase M10: Hashes, lists, sets, sorted sets

- [x] **M10-01** Hash family including `HGETDEL`, `HGETEX`, `HSETEX`, and field expiry commands.
- [x] **M10-02** List family including `LPOS` options and `LMPOP`.
- [x] **M10-03** Set family including `SINTERCARD` and the store variants.
- [x] **M10-04** Sorted-set family with every range form, `WEIGHTS`/`AGGREGATE`, and Redis's flag
  conflict errors.
- [x] **M10-05** `*SCAN` cursors for hashes, sets, and sorted sets in both modes (Durable cursors
  encode the last member seen, so they stay valid across nodes).
- [x] **M10-06** Empty values delete the key; `Modified` events and type-specific notifications for
  every mutating command; `WRONGTYPE` on every cross-type command; `OBJECT ENCODING` reports
  Redis-compatible encodings (`listpack`, `hashtable`, `quicklist`, `intset`, `skiplist`) by Redis's
  size thresholds.

**Tests:** T-HSH, T-HFE, T-LST, T-SETD, T-ZST, their T-RPS scripts, T-ATM cases for each, per
target. **Gate:** parity scripts match Redis; two-node atomicity green.

---

## Phase M10A: FLUSHALL and set-member expiry (D36)

- [x] **M10A-01** Contract: `FLUSHALL [ASYNC|SYNC]` on `IKeyEngine`, and the set-member expiry commands
  of the pinned Redis on `ISetEngine`, with parsers, reply mappers, and T-ENG cases captured from
  Redis 8.12.1.
- [x] **M10A-02** Memory engine: set-member expiry in `MemorySetValue`, the expiry index, and
  `MemoryActiveExpiry`; accounting adds 32 bytes per member with an expiry. `FLUSHALL` takes every
  container gate's write side in ascending order.
- [x] **M10A-03** Durable engine: nullable `expires_utc` on `set_members` (in migration 7) with lazy
  checks in every set query and the sweeper extended; `FLUSHALL` locks and purges each container.
- [x] **M10A-04** RESP wiring and parity scripts against Redis for both modes.

**Tests:** T-SME-01 to T-SME-30, T-FLA-01 to T-FLA-10. **Gate:** parity with Redis in both modes.

---

## Phase M11: Geospatial and streams

- [x] **M11-01** Geo family over sorted sets, with Redis's geohash, distance, unit, and ordering
  rules, `ANY`, `COUNT`, `ASC`/`DESC`, `WITHCOORD`/`WITHDIST`/`WITHHASH`, `STOREDIST`.
- [x] **M11-02** Stream entries: `XADD` (all id forms, trimming with exact and approximate `MAXLEN`
  and `MINID`, `LIMIT`, `NOMKSTREAM`), `XLEN`, `XRANGE`/`XREVRANGE` (exclusive `(` bounds, `COUNT`),
  `XDEL`, `XTRIM`, `XSETID`, and non-blocking `XREAD`.
- [x] **M11-03** Consumer groups: `XGROUP` subcommands, non-blocking `XREADGROUP` (`>` and history),
  `XACK`, `XPENDING` (summary, extended, `IDLE`, consumer filter), `XCLAIM` (`IDLE`, `TIME`,
  `RETRYCOUNT`, `FORCE`, `JUSTID`, `LASTID`), `XAUTOCLAIM` (deleted-id reporting),
  `XINFO STREAM [FULL]`, `XINFO GROUPS`, `XINFO CONSUMERS`, with entries-read and lag as Redis
  computes them. Blocking forms land in M12.

**Tests:** T-GEO, T-XST, T-XGR, their T-RPS scripts, per target. **Gate:** geo values match Redis to
the digit; stream parity scripts match.

---

## Phase M11A: JSON

- [x] **M11A-01** `JsonDocument` (ordered objects, Redis number semantics), `JsonPath` (JSONPath with
  filters, recursive descent, slices, unions, and legacy paths with their single-value replies),
  `JsonFormatter` (byte-identical `JSON.GET` output with `INDENT`/`NEWLINE`/`SPACE`).
- [x] **M11A-02** Engine operations in both engines (D28); `Storage.MaxJsonDocumentBytes`.
- [x] **M11A-03** `RespJsonCommands` for every command in §6, RESP2 and RESP3 reply shapes, Redis's
  error texts (`ERR new objects must be created at the root`, path errors, wrong types).
- [x] **M11A-04** JSON envelope reads and writes on every protocol; `Modified` events and `json.*`
  keyspace notifications.

**Tests:** T-JSN, its T-RPS scripts, T-ATM JSON cases, per target. **Gate:** parity scripts match Redis
byte for byte, including formatting and number output.

---

## Phase M11B: Probabilistic types

- [x] **M11B-01** `BloomFilter`/`ScalingBloomFilter` and `CuckooFilter` with Redis's hash functions,
  sizing, expansion, and `SCANDUMP`/`LOADCHUNK` chunk format (`ChunkDumpCodec`).
- [x] **M11B-02** `CountMinSketch`, `TopK` (HeavyKeeper with Redis's decay and lookup table), and
  `TDigest` (Redis's merging digest, compression, and interpolation).
- [x] **M11B-03** Engine operations in both engines (D29); Durable page-level writes in `sketch_pages`.
- [x] **M11B-04** RESP families for `BF`, `CF`, `CMS`, `TOPK`, `TDIGEST`; envelopes; events and
  notifications.

**Tests:** T-BLM, T-CUK, T-CMS, T-TPK, T-TDG, their T-RPS scripts, per target. **Gate:** identical
answers to Redis for the same inputs; a filter dumped from Redis loads into PepperX in both modes and
the reverse.

---

## Phase M11C: Time series

- [x] **M11C-01** `TimeSeriesChunk` (Memory), every `Aggregator` (`avg`, `sum`, `min`, `max`, `range`,
  `count`, `first`, `last`, `std.p`, `std.s`, `var.p`, `var.s`, `twa`, and any others in the pinned
  release), `LabelFilter` (`=`, `!=`, `=(a,b)`, `!=(a,b)`, empty-value forms), `CompactionRule`.
- [x] **M11C-02** Engine operations in both engines (D30), including duplicate policies, `IGNORE`,
  retention trimming, and compaction inside the write.
- [x] **M11C-03** `RespTimeSeriesCommands`; multi-key commands over the container's label index;
  `GROUPBY`/`REDUCE`; envelopes; events and `ts.*` notifications.

**Tests:** T-TSR, its T-RPS scripts, per target. **Gate:** parity scripts match Redis, including every
aggregator and bucket-alignment case.

---

## Phase M11D: Vector sets

- [x] **M11D-01** `HnswGraph` (insert, delete with relinking, search with `EF` and `EPSILON`),
  `VectorQuantizer` (`Q8`, `BIN`, `NOQUANT`), `RandomProjection` for `REDUCE`, and
  `VectorFilterExpression` (Redis's filter grammar over JSON attributes).
- [x] **M11D-02** Engine operations in both engines (D31), including the Durable per-node graph cache
  and exact scan below `Storage.VectorExactScanThreshold`.
- [x] **M11D-03** `RespVectorSetCommands` with `VALUES`/`FP32` input forms, `WITHSCORES`,
  `WITHATTRIBS`, `COUNT`, `FILTER-EF`, `TRUTH`, `NOTHREAD` (accepted); envelopes; events and
  notifications.

**Tests:** T-VEC, its T-RPS scripts, per target. **Gate:** exact results equal Redis; approximate
results reach recall of at least 0.95 at the default `EF` on a 100,000-element set.

---

## Phase M11E: Query Engine

- [x] **M11E-01** `SearchIndexDefinition` and `FT.CREATE`/`FT.ALTER`/`FT.DROPINDEX`/`FT.INFO`/`FT._LIST`,
  aliases, background indexing of existing keys with progress in `FT.INFO`, index persistence in
  both modes (Durable: `search_indexes`; Memory: lost on restart with the data).
- [x] **M11E-02** Index maintenance inside the write path on every protocol, both modes (D32): hash and
  JSON writes, field expiry, key expiry, eviction, rename, delete, and type change all update or
  remove the document.
- [x] **M11E-03** `Tokenizer`, `StopWords`, `SnowballStemmer` (every language the pinned Redis
  supports), field weights, `NOSTEM`, `PHONETIC`, `SORTABLE`, `UNF`, `NOINDEX`, `WITHSUFFIXTRIE`,
  `INDEXEMPTY`, `INDEXMISSING`, `CASESENSITIVE`, `SEPARATOR`.
- [x] **M11E-04** `QueryParser` for each dialect: terms, phrases, `SLOP`/`INORDER`, prefix, suffix,
  infix, wildcard, fuzzy, numeric ranges, tags, geo radius and `GEOSHAPE` (`WITHIN`, `CONTAINS`,
  `INTERSECTS`, `DISJOINT`), vector KNN and range queries with `PARAMS`, boolean, negation,
  optional terms, field modifiers, attributes (`$weight`, `$slop`, `$inorder`, `$phonetic`).
- [x] **M11E-05** `FT.SEARCH` options: `NOCONTENT`, `VERBATIM`, `NOSTOPWORDS`, `WITHSCORES`,
  `WITHPAYLOADS`, `WITHSORTKEYS`, `FILTER`, `GEOFILTER`, `INKEYS`, `INFIELDS`, `RETURN` (with `AS`
  and JSON paths), `SUMMARIZE`, `HIGHLIGHT`, `SCORER`, `EXPLAINSCORE`, `SORTBY`, `LIMIT`, `TIMEOUT`,
  `PARAMS`, `DIALECT`; every `Scorer`.
- [x] **M11E-06** `FT.AGGREGATE`: `LOAD`, `GROUPBY` with every `Reducer`, `APPLY` with every function in
  Redis's expression language, `FILTER`, `SORTBY` with `MAX`, `LIMIT`, `WITHCURSOR`, `FT.CURSOR`.
- [x] **M11E-07** `FT.EXPLAIN`, `FT.EXPLAINCLI`, `FT.PROFILE`, `FT.TAGVALS`, `FT.SPELLCHECK` with
  dictionaries, synonyms, `FT.CONFIG`.
- [x] **M11E-08** REST `GET /indexes` and `/indexes/{name}`; Durable two-node consistency (a write on
  node A is searchable on node B as soon as it commits).

**Tests:** T-FTS, its T-RPS scripts, T-ATM search cases, per target and 2N. **Gate:** parity scripts
match Redis (result order exactly, scores to six significant digits); search consistent across
nodes; 1,000,000-document index built and searched within the Appendix B targets.

---

## Phase M11F: DUMP and RESTORE (D36)

- [x] **M11F-01** `RdbValueCodec` in Core: Redis's RDB value encoding for every type (strings with
  integer and LZF forms, listpack and quicklist lists, intset and listpack sets, listpack and skiplist
  sorted sets, listpack and hashtable hashes with field expiry, stream listpacks with groups, and the
  module types JSON, Bloom, Cuckoo, CMS, Top-K, t-digest, time series, and vector sets in the module
  value format the pinned Redis writes), the RDB version trailer, and CRC64 (Jones).
- [x] **M11F-02** `DUMP` and `RESTORE` (`REPLACE`, `ABSTTL`, `IDLETIME`, `FREQ`) on the contract and
  both engines, with the payload-version and checksum errors Redis gives.
- [x] **M11F-03** Round trips in both directions against Redis 8.12.1: a value dumped from Redis
  restores into PepperX and reads back identically, and the reverse, for every type and encoding.

**Tests:** T-RDB-01 to T-RDB-60. **Gate:** byte-for-byte `DUMP` equality with Redis where Redis's
encoding is deterministic, and successful cross-restores for every type.

---

## Phase M12: Transactions, pub/sub, notifications, blocking

- [x] **M12-01** `TransactionCoordinator` and the RESP transaction commands, both modes (D10);
  `MaxTransactionCommands`; `WATCH` against `version`.
- [x] **M12-02** `IPubSubBroker`: `LocalPubSubBroker` (Memory) and `PostgresqlPubSubBroker` (Durable,
  D18) with a per-node echo filter; RESP2 subscribe-mode restrictions and RESP3 push frames;
  bounded per-subscriber output; `PUBSUB` introspection (counts are node-local in Durable mode,
  matching Redis Cluster's per-node behavior, and documented as such).
- [x] **M12-03** `RespKeyspaceNotifier` (D19) over `ObjectEventBus`.
- [x] **M12-04** `BlockingRegistry` (D20) for every blocking command including `XREAD BLOCK` and
  `XREADGROUP BLOCK`; cross-node wake-ups in Durable mode; blocking commands inside `MULTI` behave
  as non-blocking.

**Tests:** T-TXN, T-PUB, T-KSN, T-BLK, their T-RPS scripts, T-RIO, per target, plus two-node cases.
**Gate:** transactions atomic under 200 connections across two nodes; pub/sub and blocking identical
to Redis in the parity scripts.

---

## Phase M13: REST API and OpenAPI

- [x] **M13-01** Typed reads and writes on the object routes per
  [§5.1](#51-reading-a-structured-value) and [§5.2](#52-writing-a-structured-value): envelope content
  type, headers, member paging, `x-pepperx-version`, and the `valueType` filter on enumeration and
  search.
- [x] **M13-02** `CommandRoutes`: `POST /command` and `POST /transaction` per
  [§5.4](#54-the-command-interface).
- [x] **M13-03** Health and stats `Mode`; `GET /v1.0/admin/memory` and
  `/v1.0/admin/memory/top-keys` (Memory); Durable stats gain per-type key counts and snapshot lag.
- [x] **M13-04** Settings GET and PUT with the new blocks, live-versus-restart reporting, and
  data-loss warnings on mode changes; restart confirmation and rehydrate refusal in Memory mode
  (D14); cache `Applicable` (D21).
- [x] **M13-05** Fluent OpenAPI annotations for every new and changed route, with schemas for each
  envelope type, request and response examples, the new error codes, and a `Data Types` tag.
- [x] **M13-06** Request history captures the new routes.

**Tests:** T-API-01 to T-API-70, T-CMD-01 to T-CMD-50. **Gate:** `/openapi.json` validates and
Swagger UI renders every new route with examples.

---

## Phase M14: S3, WebSockets, and MCP

- [x] **M14-01** S3: envelope reads and writes keyed on `Content-Type`,
  `x-amz-meta-pepperx-value-type`, `ListObjectsV2` sizes, `503 SlowDown` on Memory-mode OOM.
- [x] **M14-02** WebSockets: `ValueType` and `Value` on read and write, `Command` and `Transaction`
  operations, `Modified` events, `ValueTypes` subscription filter, a `Memory` stats operation.
- [x] **M14-03** MCP: `valueType`/`value` on object tools, `pepperx_command`, `pepperx_transaction`,
  `pepperx_memory_stats`, `pepperx_memory_top_keys`, `mode` in `pepperx_stats`, and tool
  descriptions that explain data types and the mode, so an agent can use them without reading the
  docs.

**Tests:** T-S3T, T-WST, T-MCT, per target. **Gate:** parity checklist T-PAR green on both targets.

---

## Phase M15: Telemetry and Grafana

- [x] **M15-01** Instruments: `pepperx.memory.used_bytes`, `.limit_bytes`, `.rss_bytes`, `.keys` (by
  container and type), `.evictions` (by policy), `.oom_rejections`, `.keyspace.hits`, `.misses`;
  `pepperx.datatype.operations` and `.operation.duration` (by type and command);
  `pepperx.resp.pubsub.messages`, `.subscribers`; `pepperx.resp.transactions` (by outcome);
  `pepperx.resp.blocked_clients`; `pepperx.snapshot.writes`, `.lag_seconds`, `.dirty`.
- [x] **M15-02** Resource attribute `pepperx.mode`.
- [x] **M15-03** No span per Memory-mode command beyond the RESP command span; spans for eviction
  passes, active expiry passes, snapshot passes, and Durable data-type transactions.
- [x] **M15-04** Grafana: `pepperx-memory.json` (Memory) and `pepperx-data-types.json` (both modes:
  operations by type, latency by command, transactions, pub/sub, blocked clients, snapshot lag), and
  a mode row on the overview dashboard.
- [x] **M15-05** Rate-limited log lines for eviction pressure, OOM refusals, snapshot lag, and
  policy or limit changes. Keys only at Debug; values never.

**Tests:** T-TEL-01 to T-TEL-25. **Gate:** both dashboards show live data in the compose repro.

---

## Phase M16: Dashboard

- [x] **M16-01** `api.js`: mode, memory stats, top keys, typed reads with paging, typed writes,
  command and transaction calls, restart with confirmation, the new settings.
- [x] **M16-02** Memory-mode banner in the shell: persistent, not dismissable, theme-token colors,
  "Memory mode: single node, data is lost on restart".
- [x] **M16-03** Home: per-type key counts in both modes; in Memory mode a memory gauge, hit rate,
  evictions, expirations, and the policy; in Durable mode snapshot lag.
- [x] **M16-04** Capacity: mode-aware (memory per container, type distribution, top keys in Memory
  mode; disk and database as today in Durable mode).
- [x] **M16-05** Objects view: `ValueType` column and filter; a value viewer per type (hash table with
  field TTLs, list with index, set, sorted set with score and rank, stream entries with id and
  fields plus a consumer-group panel with pending counts, geo members with longitude and latitude,
  HyperLogLog showing its estimated cardinality, a JSON tree with path copy, Bloom and Cuckoo info
  with a membership tester, Count-min and Top-K tables, t-digest quantile chart, time-series chart
  with range and aggregation pickers and rules, vector set elements with attributes and a
  similarity tester), paged, binary-safe with a base64 toggle, and copy-as-envelope.
- [x] **M16-05A** **Search** view: indexes in the container with `FT.INFO` details, indexing
  progress, a query box with dialect and options, results with scores and highlighting, and an
  aggregate builder.
- [x] **M16-06** Object editor: create or replace a structured value from an envelope with validation
  messages by JSON path, and a **command console** on the object (runs the command endpoint, shows
  the typed reply, keeps a short history).
- [x] **M16-07** Containers: cache panel replaced by an explanation in Memory mode.
- [x] **M16-08** Settings: Storage section with mode, memory settings, snapshot delay, keyspace
  notification flag checkboxes, live-versus-restart labels, and a typed confirmation (`memory` or
  `durable`) for a mode change.
- [x] **M16-09** Restart in Memory mode states the keys and bytes that will be discarded and requires
  typing `restart`.
- [x] **M16-10** Setup wizard explains both modes; Connect view shows client snippets for hashes,
  streams, transactions, and pub/sub, and the command endpoint with curl.
- [x] **M16-11** Observability links to both new Grafana dashboards; API Explorer lists the new
  routes.
- [x] **M16-12** i18n for every new string in all six locales with key parity; formatters for bytes,
  counts, scores, and stream ids; empty, loading, and error states; keyboard focus order in new
  modals; light and dark themes.

**Tests:** T-DSH-01 to T-DSH-70 (vitest) and the Playwright sweeps in both modes, both themes, and
six locales. **Gate:** `npm run lint` (zero warnings), `npm test`, `npm run build` clean; sweep
screenshots reviewed.

---

## Phase M17: SDKs (C#, Python, JavaScript)

The SDKs remain REST plus WebSockets. They now cover data types through the envelope and the
command interface, so an application can use hashes or streams without a Redis client.

- [x] **M17-01** Models: `ValueType`, `ServerMode`, `ValueEnvelope` with typed subclasses
  (`HashValue`, `ListValue`, `SetValue`, `SortedSetValue`, `StreamValue` with `StreamEntry` and
  `StreamGroup`, `JsonValue`, `BloomFilterValue`, `CuckooFilterValue`, `CountMinSketchValue`,
  `TopKValue`, `TDigestValue`, `TimeSeriesValue`, `VectorSetValue`), `SearchIndexInfo`, `CommandRequest`, `CommandReply` (typed, with helpers `AsInteger`, `AsString`,
  `AsArray`, `AsMap`), `TransactionRequest`/`TransactionResult`, `MemoryStatistics`,
  `TopKeysResponse`, new settings, `Modified` events, `Version` on metadata.
- [x] **M17-02** Methods: typed read (`ReadValueAsync<T>`) and write (`WriteValueAsync`), member
  paging, `ExecuteCommandAsync`, `ExecuteTransactionAsync`, and convenience wrappers for the common
  operations of each type (`HashSetAsync`, `HashGetAllAsync`, `ListPushAsync`, `SortedSetAddAsync`,
  `SortedSetRangeAsync`, `StreamAddAsync`, `StreamRangeAsync`, `JsonGetAsync`, `JsonSetAsync`,
  `BloomAddAsync`, `TimeSeriesAddAsync`, `TimeSeriesRangeAsync`, `VectorAddAsync`,
  `VectorSimilarAsync`, `SearchAsync`, `AggregateAsync`, and so on, each a thin call to the command
  endpoint); index listing and details; memory stats and top keys; restart with confirmation. Same surface over
  WebSockets.
- [x] **M17-03** Errors: `InsufficientStorage`, `NotSupportedInMode`, `DataLossConfirmationRequired`,
  `InvalidValueEnvelope` (with JSON path), `CommandError` (with the Redis message),
  `CommandNotAllowed`.
- [x] **M17-04** Console apps and examples: a data-types walkthrough (leaderboard, session hash, job
  queue with a stream and consumer group, atomic transfer with a transaction) that runs in either
  mode.
- [x] **M17-05** SDK READMEs and `sdk/README.md`.

**Tests:** T-SDK-CS-01 to 60, T-SDK-PY-01 to 60, T-SDK-JS-01 to 60, against both modes. **Gate:** all
SDK suites green; console apps run end to end.

---

## Phase M18: Postman

- [x] **M18-01** Environment: `memoryBaseUrl` beside `baseUrl`.
- [x] **M18-02** Folder **Data types**: write and read an envelope for each type, member paging,
  enumeration by `valueType`, a malformed envelope (`400` example), the command endpoint for each
  type, a transaction that commits and one aborted by a watched version, a command error example.
- [x] **M18-02A** Folder **Redis 8 types and search**: envelope write and read for JSON, each sketch,
  a time series, and a vector set; `JSON.GET`, `TS.RANGE`, `VSIM`, `FT.CREATE`, `FT.SEARCH`, and
  `FT.AGGREGATE` through `/command`; `GET /indexes` and `/indexes/{name}`.
- [x] **M18-03** Folder **Memory mode**: health mode, memory stats, top keys, live policy and limit
  change, restart with and without confirmation, rehydrate refused, a `507` example, cache
  `Applicable: false`.
- [x] **M18-04** Saved responses on every existing object request updated with `ValueType`,
  `Version`, and the new headers.
- [x] **M18-05** `pm.test` assertions on every request so Newman runs clean; descriptions with no
  em-dashes.

**Tests:** T-PST-01 to T-PST-06. **Gate:** Newman green against a Durable stack and a Memory node.

---

## Phase M19: Docker and deployment

- [x] **M19-01** `docker/config/memory.json`, root `pepperx.memory.json`.
- [x] **M19-02** `docker/compose.memory.yaml`: one Memory node, the dashboard, optional bundled
  telemetry, no PostgreSQL, `mem_limit` from `PEPPERX_MEMORY_LIMIT` (default `2g`).
- [x] **M19-03** `docker/.env` additions; factory reset scripts handle Memory mode.
- [x] **M19-04** Durable compose: confirm migration 7 runs on the existing volume on upgrade.
- [x] **M19-05** `docker/README.md`: Memory mode, upgrading a Durable stack to 0.2.0 (all nodes
  together, D7), the RedisInsight checklist, and running Memory mode beside the Durable stack.

**Gate:** both compose files come up healthy from a clean machine; redis-cli, the dashboard, and
Grafana work against each.

---

## Phase M20: Test infrastructure and cross-cutting suites

Runs alongside M2 onward; each piece lands before the first phase that needs it.

- [x] **M20-01** `TestTarget` dimension (D26) in `DbTest`, `ServiceStack`, and the shared servers;
  case ids suffixed `@Durable` and `@Memory`; inherently Durable suites stay Durable-only and say so.
- [x] **M20-02** `SharedMemoryServer` and `TwoNodeCluster` (two Durable nodes on one PostgreSQL, used
  by every cross-node case). The Memory shared server is `SharedServer` with a `TestTargetEnum.Memory`
  instance rather than a separate `SharedMemoryServer` type.
- [x] **M20-03** `RedisScript`, `MultiConnectionScript`, and `RedisParityRunner`: scripts run against
  PepperX Memory, PepperX Durable, and the pinned Redis (`PEPPERX_TEST_REDIS`, default
  `127.0.0.1:6391`), under RESP2 and RESP3, requiring byte-identical replies (with documented,
  per-step tolerances only for wall-clock values and stream ids generated from time).
- [x] **M20-04** Engine contract suite (T-ENG): every `IDataTypeEngine` operation tested directly
  against both engines with identical expectations.
- [x] **M20-05** `RespDifferentialFuzzSuite`: seeded random commands over the whole command table,
  compared with Redis, printing the seed and the first divergent command.
- [x] **M20-06** Register every suite in `PepperXSuites.All`; xUnit and NUnit pick them up through
  `PepperXSuiteProvider`.
- [x] **M20-07** External interop scripts in `tests/` (redis-py, ioredis, `redis-benchmark`) and the
  Newman script, each exiting non-zero on a mismatch.

- [x] **M20-08** Real clients (D42): `Test.Shared/ExternalClients/` resolves each tool (environment
  override `PEPPERX_CLIENT_<TOOL>=<path>|docker|off`, then `PATH`, then the pinned image from
  `tests/clients.env`, run with the server reachable from the container: `host.docker.internal` on
  macOS and Windows, `--network host` on Linux), runs it with a timeout, and captures exit code, stdout,
  and stderr; a missing tool skips its cases with a reason naming it. Cross-platform scripts:
  `tests/AwsCliTest.sh`, `MinioClientTest.sh`, `RedisClientTest.sh`, `RestClientTest.sh` (cURL),
  `McpClientTest.sh` (cURL, Streamable HTTP with the session id), and `WebsocketClientTest.sh`, each
  matching its `.bat` step for step (the `.bat` files are brought up to date with the S3 ETag and
  CopyObject, search, memory, backup, and settings routes); `tests/clients.sh`/`.bat` runs them all
  against a base URL and prints one summary.
- [x] **M20-09** `ExternalClientSuite` (T-EXT), per target: AWS CLI (bucket create, list, and delete;
  `cp` up and down with a byte-for-byte compare; a multipart upload by size; `s3api put-object` and
  `head-object` ETags; `copy-object` with COPY and REPLACE directives; tagging; ranged `get-object`;
  `delete-objects`; a structured value read as its envelope); MinIO client (`mb`, `cp`, `cat`, `stat`,
  `ls --recursive`, `mirror`, server-side `cp`, `rm --recursive`); `redis-cli` (one script per family
  in RESP2 and `-3`, `--pipe` mass insert, `--scan --pattern`, `MULTI`/`EXEC`, `SUBSCRIBE` with a
  publisher, `--raw` output of binary values); `redis-benchmark` (a short run of `SET`, `GET`, `INCR`,
  `LPUSH`, `HSET`, and `-P 16` that must finish with no errors); cURL (every REST route family, the
  `/command` and `/transaction` endpoints, envelope reads and writes, OpenAPI fetch and parse, MCP
  `initialize`, `tools/list`, and `tools/call`); `websocat` or `wscat` (connect, `Health`, a command,
  an event subscription that sees a write). redis-py, ioredis, and Newman keep their scripts and are
  also run by the suite when Python, Node, and Newman are available.

**Gate:** Appendix A implemented, registered, and green on all three runners (console on
net10.0, xUnit, NUnit), three consecutive runs for the concurrency and soak suites.

---

## Phase M21: Performance

- [x] **M21-01** `Test.Performance`: `--mode memory` (in-process), `--mode durable` (existing docker
  stack), and `--compare-redis`.
- [x] **M21-02** Workloads: `get-set-small`, `set-large`, `incr-hot-key`, `pipeline-16`,
  `hash-session`, `hash-field-ttl`, `list-queue`, `zset-leaderboard`, `geo-search`,
  `stream-consumer-group`, `pfadd-pfcount`, `json-get-set`, `json-numincrby`, `bf-add-exists`,
  `topk-add`, `ts-add-range`, `ts-mrange`, `vsim-knn`, `ft-search-text`, `ft-search-hybrid`,
  `ft-aggregate`, `pubsub-fanout`, `multi-exec`, `cache-eviction`
  (Memory), `rest-command`, `rest-envelope-read`, and `mixed-protocol`.
- [x] **M21-03** Output with a PepperX versus Redis column and ratio, p50 to p99.9 latency, ops/s,
  allocated bytes per op, and GC counts; JSON results archived.
- [x] **M21-04** Profile and fix to the [Appendix B](#appendix-b-performance-targets) targets, or
  record the gap and cause for the owner.
- [x] **M21-05** One-hour Memory soak at 90% of the limit under `allkeys-lru`, and one-hour Durable
  soak on a two-node stack with mixed data types: no errors, no accounting drift, stable RSS, no
  growing snapshot lag.
  Owner decision (2026-12-06): 15-minute soaks instead of one hour, run on the final tree.

M21-04 gaps for the owner (measured under concurrent load, best of 3, 50 connections; to be rerun
on a quiet machine; results in `src/Test.Performance/results/m21-*.json`):

- Allocation: about 2.8 KB per op on `get-set-small` against the 256 B target; about 2 KB of it is
  allocated inside RedisRespServer 0.2.2 (Latin-1 string per argument, buffer re-stringified per
  read, `Substring` per message). The same library causes the `set-large` gap (0.13 of Redis, MBs
  per op from quadratic buffering) and the `pipeline-16` p99 (6.99 ms). The owner decided to fix the
  library rather than replace it (D38); its byte-based incremental parser (requirement 5 of
  `~/Code/RedisRespServer/BUG_FROM_PEPPERX.md`) is the fix, and these numbers are its acceptance
  evidence. Recheck these three after PepperX adopts RedisRespServer 0.2.3.
- `get-set-small` p50 0.33 ms: a closed loop at 50 connections gives p50 of about connections over
  throughput (Little's law); throughput is 2.7 times the Docker Redis.
- `geo-search` 0.38 of Redis: searches on one key serialize on its key lock, and distances use the
  exact glibc-rounded trigonometry the parity tests need.
- `ft-search-hybrid` p99 200 ms (Redis 184) and `ft-aggregate` p99 170 ms (Redis 67.5): ratios are
  met; p99 is bounded by full result materialization.
- REST: `rest-command` p99 12.9 ms and `rest-envelope-read` p99 19.9 ms, from the Kestrel and JSON
  pipeline under host load.
- Durable was measured on one in-process node against a private PostgreSQL, not the two-node
  compose stack. At 4 connections hash, JSON and TopK meet their p50 and p99 targets; strings are
  bound by extent file create plus fsync (about 700 files/s on this host); Bloom, HyperLogLog, and
  sorted sets load the whole value per command (Bloom 3.5 MB per op) and miss.

M21-05: 15-minute soaks only; the one-hour soaks remain for the owner's release machine. Memory
(512 MiB, `allkeys-lru`, filled to 90%): no errors, 5.25 million evictions, zero accounting drift
after FLUSHALL, p99 1.25 to 1.59 ms, RSS up 28%; committed GC memory tracks RSS and the heap falls
to 30 MiB after a full GC, so the growth is Server GC retention, not a leak. Durable (two in-process
nodes, mixed types): no errors, counters exact (99,351 of 99,351), RSS flat, but snapshot lag grew
to 868 s with the sequential writer; with parallel snapshot writes lag rises and recovers (max 227 s
in 6 minutes), to confirm in the one-hour soak.

**Gate:** targets met or gaps accepted by the owner; results committed.

---

## Phase M22: Documentation

Written against the running product, following `WRITING_DOCUMENTS.md`, with a humanizer pass on each
prose document. **The data-type documentation has to be clear enough that a reader who has never
used PepperX knows, for any type and any protocol, exactly what a read returns and exactly what a
write does.**

- [x] **M22-01** **`DATA_TYPES.md`** (new): each type, how it is stored in each mode, the JSON
  envelope with a full example per type, the encoding, ordering, paging, and truncation rules, how
  to write each type from REST, S3, WebSockets, and MCP (with curl, AWS CLI, and SDK examples), what
  happens when the type changes, the command interface with the full reply-mapping table, the
  transaction endpoint and `Watch`, metadata and expiry on structured values, how geo and
  HyperLogLog appear, durability and snapshots in Durable mode, complexity differences between the
  modes, and a "which protocol for which job" section. Covers every Redis 8 type with the same
  depth: JSON paths and formatting, sketch envelopes and dump portability with Redis, time-series
  envelopes and rules, vector quantization on round-trip.
- [x] **M22-01A** **`SEARCH.md`** (new): the Query Engine in PepperX: creating indexes on hashes and JSON,
  field types, how and when the index is updated (atomically with the write, on every protocol, in
  both modes), query syntax by dialect, scoring, aggregation, cursors, vector search, consistency
  across Durable nodes, limits, and differences from Redis (if any remain at release).
- [x] **M22-02** **`MEMORY_MODE.md`** (new): what Memory mode is, choosing between the modes and
  Redis, configuration, the accounting formula, eviction policies with guidance, expiry and the node
  clock, single-node constraints, what restart does, operating and sizing it, and moving a workload
  from Redis.
- [x] **M22-03** **README.md**: Status "Alpha, v0.2.0" with the alpha badge; the two modes; native
  data types; replace "Not a Redis replacement" with an accurate statement of where each mode fits
  and what is not supported (Lua, loading third-party modules, cluster protocol, Memory-mode
  persistence); the Redis 8 types and search listed under Capabilities; Capabilities
  and Deployment shapes updated; test count updated.
- [x] **M22-04** **RESP_API.md**: rewritten around [§6](#6-resp-command-coverage): one section per
  family, mode notes, semantics notes (atomicity per mode, Durable complexity differences, blocking
  fairness per node, pub/sub size cap in Durable mode, `OBJECT`/`MEMORY` per mode), the parity
  claim and how it is tested; the old "INCR is compare-and-swap" and "Only strings" sections
  removed.
- [x] **M22-05** **REST_API.md**, **S3_API.md**, **WEBSOCKETS_API.md**, **MCP_API.md**: typed reads and
  writes, the command and transaction interfaces, new headers, errors, events, operations, tools,
  and admin endpoints, each linking to `DATA_TYPES.md` rather than restating it.
- [x] **M22-06** **TELEMETRY.md** (new instruments, dashboards, troubleshooting), **CACHING.md** (strings
  only in Durable mode; not applicable in Memory mode), **MULTIPART.md** (multipart always produces
  strings).
- [x] **M22-07** **PEPPERX.md** and **PEPPERX_PLAN.md**: decision-log entry pointing to this plan;
  immutability now stated as applying to string payloads (D11); rehydration covering structured
  values through snapshots (D7).
- [x] **M22-08** **docker/README.md**, **DOCKERHUB_README.md**, **dashboard/README.md**,
  **sdk/README.md** and each SDK README.
- [x] **M22-09** **CHANGELOG.md** `0.2.0`: Added (data types including JSON, probabilistic types, time
  series, vector sets, and the Query Engine, commands, transactions, pub/sub,
  notifications, blocking, command interface, envelope reads and writes, Memory mode, eviction,
  endpoints, tools, metrics, dashboards, SDK APIs), Changed (`ValueType` and `Version` in
  responses, `Modified` events, real `INFO`/`COMMAND`, atomic `INCR` family in Durable mode,
  `Resp.CasRetryCount` obsolete, PXE1 format version 2), Upgrade notes (migration 7 runs at
  startup; upgrade all Durable nodes together), Known issues.
- [x] **M22-10** Em-dash check (`grep -rn $'\xe2\x80\x94'` over every changed document returns
  nothing, including the existing one in README.md's Status paragraph) and a final humanizer pass.

**Gate:** every document matches the shipped behavior; links resolve; no em-dashes.

---

## Phase M23: Release

Every step here happens after M22 is closed.

- [x] **M23-01** Conformance sweep across `src/` and `sdk/csharp/` (the scripted greps from
  CACHING.md C9-07) and the backend, test, frontend, and i18n requirement documents; findings fixed
  or filed in the Progress Log.
- [x] **M23-02** Release build with zero warnings on net10.0; dashboard lint, test, and
  build clean; Python and JS SDK tests and lint clean.
- [x] **M23-03** Full green run: console runner (net10.0), xUnit, NUnit, dashboard vitest
  and Playwright, SDK suites, Newman, external interop scripts, `ExternalClientSuite` with every real
  client available (D42; the Docker fallback counts, and no T-EXT case is skipped), and the Redis parity
  suites with the pinned Redis present (no parity case skipped).
  Owner decision (2026-12-06): one full run of the console runner on net10.0 at the end, plus the
  client checks already run per merge; no xUnit or NUnit full runs.
- [x] **M23-04** Fire drill on both compose stacks with telemetry: every type through redis-cli,
  including JSON, each sketch, a time series with a rule, a vector set, and an `FT.SEARCH` over
  hashes written by REST on the other node;
  `redis-benchmark -q -n 100000`; a stream consumer group across both Durable nodes; a transaction
  across nodes; pub/sub across nodes; keyspace notifications from a REST write; an envelope written
  over S3 and read over RESP; the dashboard viewers and command console; Memory-mode eviction
  visible in the dashboard and Grafana; Memory restart with confirmation coming back empty; a
  Durable rehydrate `Verify` and `Rebuild` restoring structured values; an upgrade of a v0.1.4
  Durable volume to v0.2.0. Recorded in the Progress Log.
  Owner decision (2026-12-06): a smoke test instead: start each compose stack and make one request
  per protocol.
- [x] **M23-05** Version `0.2.0` (no `-alpha`) in `src/Directory.Build.props`, `Constants.cs`, the SDK
  manifests, `dashboard/package.json` and lock (preserving CRLF), `docker/.env`, compose files, build
  scripts, `DOCKERHUB_README.md`, the Postman collection, and the README version badge, with the
  README stating the release is alpha.
- [x] **M23-06** Commit the final changes on `feature/v0.2.0`, merge `feature/v0.2.0` into `main`,
  and push `main` (and the branch) to GitHub.
- [x] **M23-07** Run `build-all.sh v0.2.0` from `main` and confirm the `v0.2.0` and `latest` tags of
  `jchristn77/pepperx-server` and `jchristn77/pepperx-dashboard` are published.
- [x] **M23-08** Remind the owner to integrate v0.2.0 into Switchboard.

**Definition of done:** every Redis data type (core and Redis 8, plus the Query Engine) is native in both modes, atomic, cluster-wide in
Durable mode, and reply-identical to the pinned Redis; Memory mode serves them on a single node
within the Appendix B targets and a memory limit; every protocol reads and writes them as documented
in `DATA_TYPES.md`; Durable mode keeps full persistence and rehydration, now including structured
values; every test in Appendix A is green on every runner; the documentation describes the product
as shipped; and `main` carries the merged work with v0.2.0 images published.

---

## Phase M24: Binary keys and the empty key (D39, D40)

A key becomes what it is in Redis: an arbitrary byte string, `""` included. RESP already delivers
raw bytes; the work is to stop losing them where a key turns into text (the parser, replies,
locks, PostgreSQL, JSON, events) and to give the text protocols a defined encoding for keys that are
not valid UTF-8. The phase is designed so each step builds and passes on its own, and so the shared
plumbing lands first and the rest runs in parallel.

### M24.1 Current behavior (evidence)

- **RESP arguments are already raw bytes.** The listener decodes each argument as Latin-1 and
  `RespProtocolHandler.ExtractArgs` re-encodes it as Latin-1, which is lossless
  (`src/PepperX.Server/Api/Resp/RespProtocolHandler.cs:1057-1071`).
- **Keys become text in the parser.** `CommandArguments.Key(int)` decodes with `KeyEncoding`, which
  defaults to `new UTF8Encoding(false)` (`src/PepperX.Core/DataTypes/Parsing/CommandArguments.cs:59`,
  `:127-130`). That encoder replaces every invalid sequence with U+FFFD, so `"\xff"`, `"\x80"`, and
  `"\xef\xbf\xbd"` all decode to `"�"` and **name the same value**: `SET "\xff" a`,
  `SET "\x80" b`, `GET "\xff"` returns `b` today. This is silent data corruption, not only a
  round-trip problem.
- **The engine is string-keyed throughout.** `DataTypeRequest.GetKeys()` returns
  `IReadOnlyList<string>` (`src/PepperX.Core/DataTypes/Engine/DataTypeRequest.cs`); about 200 request
  types implement it, 188 public `string` key properties (`Key`, `Destination`, `Source`,
  `DestinationKey`, ...), and about 247 parser call sites use `Key`/`Keys`.
- **Memory store.** `MemoryContainer` holds `ConcurrentDictionary<string, MemoryEntry>` and a
  `SortedSet<string>(StringComparer.Ordinal)` key index
  (`src/PepperX.Core/Memory/MemoryContainer.cs:185-186`). `ByteKey`
  (`src/PepperX.Core/Memory/ByteKey.cs`) is used for members, fields, and elements only. The Memory
  REST listing sorts with `String.CompareOrdinal` (`Database/Memory/Implementations/MemoryExtentMethods.cs:596-602`).
- **Replies.** `CommandReply.Bulk(string)` encodes with `Encoding.UTF8`
  (`src/PepperX.Core/DataTypes/CommandReply.cs:103-105`); `KeyReplies` builds `KEYS`, `SCAN`, and
  `RANDOMKEY` replies through it (`DataTypes/KeySpace/KeyReplies.cs:49,61,121,270`).
- **Other UTF-8 conversions of keys:** `KeyLockOrder.LockId` (`DataTypes/KeyLockOrder.cs:55-58`);
  `MemoryKeyOperations.MatchesKey` (glob, `Memory/Engine/MemoryKeyOperations.cs:705`) and the `SORT
  BY`/`GET` substitution (`:934`); `PostgresqlEngineHelpers.KeyBytes`/`KeyFromBytes`
  (`Database/Postgresql/Engine/PostgresqlEngineHelpers.cs:79-92`); `WATCH`
  (`RespProtocolHandler.cs:704-705`) and the `TYPE` probe (`:661`); `DataTypeService.Prepare`
  (`Services/DataTypeService.cs:227`); the blocking wake-up payload
  (`Services/BlockingRegistry.cs:450`, `:529`); keyspace channels
  (`src/PepperX.Server/Api/Resp/RespKeyspaceNotifier.cs:346`); the time series DUMP payload, which
  embeds the key name (`DataTypes/Rdb/RdbTimeSeriesModuleCodec.cs:76`).
- **JSON is lossy for anything but valid text.** Measured on .NET 10: `System.Text.Json` writes a
  lone surrogate as `�` without error, and refuses to read `"\udc80"`
  ("Cannot read invalid UTF-16 JSON text as string"). Events cross nodes as JSON
  (`Events/ObjectEventBus.cs:340`), extent headers are JSON (`Storage/Format/ExtentFormatWriter.cs:58`),
  and backup exports are JSON (`Models/BackupObjectRecord.cs`).
- **Durable schema.** `extents.object_key varchar(1024)` (migration 1), with
  `ix_extents_container_state_key ... (object_key text_pattern_ops)` and the unique
  `ux_extents_active_key`; migration 7 adds `ix_extents_scan` over `hashtext(object_key)`,
  `search_changes.object_key varchar(1024)`, and `ts_rules.destination_key varchar(1024)`
  (`Database/Postgresql/PostgresqlMigrations.cs`). A NUL byte fails with PostgreSQL error 22021. The
  test database's collation is `en_US.utf8` (checked on `pepperx-test-postgres`), so `ORDER BY
  object_key` is locale order while Memory sorts UTF-16 ordinal: REST listing order already differs
  between modes for mixed-case keys.
- **Key length.** `Storage.MaxKeyBytes` (default 1024, clamped 1..4096,
  `Settings/StorageSettings.cs:170-178`) is checked only in `ObjectWriteService.ValidateKey`
  (`Services/ObjectWriteService.cs:684-689`). The Durable string path reaches it through `StageAsync`
  (`:429`) and maps the failure to the misleading `StringTooLong`
  (`Database/Postgresql/Engine/PostgresqlEngineSession.cs`, around `:920`); structured values are not
  checked and fail in PostgreSQL past 1024 characters. `varchar(1024)` counts characters, so a
  1024-character CJK key is 3072 bytes, over the B-tree tuple limit (about 2704 bytes).
- **The empty key.** `Extent.Key` throws `ArgumentNullException` on `""`
  (`Models/Extent.cs:60`); the Memory engine builds an `Extent` (`Memory/Engine/MemoryEngineCore.cs:473`),
  which is the leaked "Value cannot be null. (Parameter 'Key')". Durable refuses in
  `ObjectWriteService.ValidateKey` ("Object key must not be empty."). Further guards:
  `PostgresqlExtentMethods.cs:89,143,171,431`, `MemoryExtentMethods.cs:84,117,149,305`,
  `PostgresqlReadLeaseMethods.cs:44`, `MemoryReadLeaseMethods.cs:52`, `Caching/ContainerCache.cs:107,159`,
  `Caching/CachedObject.cs:62`, `DataTypeService.cs:225` (command interface) and `:255`, MCP collapses
  `""` to null (`Api/Mcp/McpProtocolHandler.cs:319`), WebSocket `Command` ignores an empty envelope key
  (`Api/Websockets/WebsocketProtocolHandler.cs:353`). `RESP_API.md:179-184` documents all of this.
- **REST and S3 addressing.** REST object routes take the key from the `key` query parameter, not
  the path (`Api/Rest/RouteHelpers.cs:105-110`, `HttpUtility.UrlDecode`, so `%80` becomes U+FFFD).
  S3 takes it from the path; ListObjects writes `meta.Key` into XML (`Api/S3/S3ProtocolHandler.cs:328`).
- **Search.** Index definitions are persisted as base64 `FT.CREATE`/`FT.ALTER` arguments
  (`Database/Postgresql/Engine/PostgresqlSearchOperations.cs:423-445`), so they are binary-safe, but
  `PREFIX` values are parsed as text and matched as strings (`DataTypes/Search/Index/MemorySearchIndex.cs:161-162`,
  `SearchQueries.ScanKeys` uses `LIKE`).
- **File paths do not involve keys.** Extent files are named from container id and extent id
  (`Storage/Disk/DiskExtentStorageDriver.cs:129`), so nothing on disk is named after a key.
- **Tests.** T-STR-51 is a placeholder skipped with "PepperX refuses the empty key"
  (`src/Test.Shared/Suites/RespStringSuite.cs:567-568`). `RedisScript` already carries raw bytes
  (`\xHH` escapes, `src/Test.Shared/RedisScript.cs:14`) and T-STR-49 uses a valid UTF-8 key. But
  `RawResp.CommandAsync(string[])` encodes UTF-8 (`src/Test.Shared/RawResp.cs:51`) while replies are
  read as Latin-1 (`:126`), so `RedisParityRunner.CleanAsync` (`RedisParityRunner.cs:272-300`) and the
  fuzz suite's cleanup (`Suites/RespDifferentialFuzzSuite.cs:263-285`) cannot delete a key holding a
  byte at or above 0x80, and a key without the `{p}` prefix (such as `""`) is never cleaned.

### M24.2 The canonical in-process key

Three representations were weighed:

| Option | Correct | Churn | Hot path | Failure mode when a boundary is missed |
|---|---|---|---|---|
| A. A byte key struct (`RedisKey`) in every request, result, model, and driver interface | Yes | About 200 request types, both engines, every metadata interface (`IExtentMethods`, `IMetadataDatabaseDriver`), events, services; breaks §9 "existing interfaces keep their shape" | Best | Compile error |
| B. `string` holding Latin-1 (one char per byte) | Yes | Every text boundary (REST, S3, JSON, PostgreSQL data, dashboard, logs) must convert, or `café` shows as `cafÃ©` | Good | Silent mojibake for every non-ASCII UTF-8 key, the common case |
| C. `string` holding UTF-8 text, with each byte that is not part of a well-formed sequence escaped as U+DC80..U+DCFF (Python's `surrogateescape`, PEP 383) | Yes | Only the byte/string conversions and the text boundaries listed in M24.1 | Same allocations as today | Silent U+FFFD for invalid-UTF-8 keys only (today's behavior), caught by the guards below |

**Decision: C.** Every valid UTF-8 key (every key in existing data and in practice) has exactly the
string it has today, so REST, S3, PostgreSQL text, the dashboard, logs, and every existing test are
unaffected. Interfaces keep their shape (`string key` everywhere). The mapping is a bijection between
byte strings and "key strings":

- **Decode** (`RedisKeyCodec.Decode(ReadOnlySpan<byte>)`): at each position, if `Rune.DecodeFromUtf8`
  reads a well-formed scalar (Unicode Table 3-7: no overlongs, no encoded surrogates, nothing above
  U+10FFFF), emit it; otherwise emit `(char)(0xDC00 + b)` for that one byte and advance one byte. Only
  bytes 0x80..0xFF can be ill-formed, so escapes are always U+DC80..U+DCFF.
- **Encode** (`RedisKeyCodec.Encode(string)` and `Encode(string, Span<byte>)`): a surrogate pair
  becomes its four UTF-8 bytes; a lone U+DC80..U+DCFF becomes the single byte; any other lone
  surrogate is an invariant violation (`ArgumentException`).
- **Why it is a bijection:** decoded well-formed text never contains a lone surrogate, so escapes are
  distinguishable; `Encode(Decode(b)) == b` by construction; and a text key `t` (no lone surrogates)
  encodes to its UTF-8 and decodes back to `t`. Text arriving over JSON cannot contain a lone
  surrogate (System.Text.Json refuses it), and query strings decode to U+FFFD, never to a surrogate;
  `RedisKeyCodec.ValidateText` still rejects one defensively on every text input path.

Rules every M24 step follows (checked by T-BIN-91):

- **R1.** Bytes and key strings convert only through `RedisKeyCodec`. A key is built from parts in
  bytes and decoded once (concatenating key strings can create a non-canonical string, for example a
  trailing escape followed by a continuation byte).
- **R2.** A key string reaches JSON, XML, or a PostgreSQL text column only when
  `RedisKeyCodec.IsText(key)` is true; otherwise its base64 travels instead (M24.6).
- **R3.** Any output ordered by key uses `RedisKeyComparer` (unsigned byte order, as Redis and
  PostgreSQL `bytea` order). It compares chars up to `CommonPrefixLength` (vectorized) and only falls
  back to encoding the two suffixes when the first differing char is a surrogate; for BMP text, UTF-16
  order already equals UTF-8 byte order.
- **R4.** Matching a key against a byte prefix or pattern uses bytes (`RedisKeyCodec.StartsWith`,
  `GlobPattern.IsMatch` over `Encode(key, stackalloc span)`), because a byte prefix that ends inside
  a multi-byte character (`caf\xc3`) is a prefix of `café` in bytes but not in decoded strings.

**Hot path (§9).** Today a `GET` allocates the key string in `CommandArguments.Key` and hashes UTF-8
bytes into a stack buffer in `KeyLockOrder.LockId`. After M24: `Decode` runs
`System.Text.Unicode.Utf8.ToUtf16(..., replaceInvalidSequences: false)` into a stack buffer and
allocates the same one string when it returns `Done` (one vectorized pass, no extra allocation); only an
`InvalidData` status takes the escaping slow path. `KeyLockOrder` checks
`key.AsSpan().IndexOfAnyInRange('\uDC80', '\uDCFF') < 0` (vectorized) and then encodes into the same
stack buffer as today. No new allocations, so §9 holds; M24-14 measures it.

**Staging.** M24 delivers C completely and correctly. A typed key (option A) stays a v0.3.0
candidate, worth doing only if profiling or a missed boundary justifies the churn; C's codec and
comparer would become its implementation.

### M24.3 Durable storage

**Migration 7 changes** (migration 7 is unreleased; no new migration). Exactly these columns change
type; everything else that looks key-like stays as it is:

| Table.column | Before | After | Notes |
|---|---|---|---|
| `extents.object_key` | `varchar(1024)` (migration 1) | `bytea` | Converted in migration 7 with `USING convert_to(object_key, 'UTF8')`, so v0.1.4 keys keep their exact bytes |
| `search_changes.object_key` | `varchar(1024)` | `bytea` | In its `CREATE TABLE`; the trigger copies `NEW.object_key`, so the types must match |
| `ts_rules.destination_key` | `varchar(1024)` | `bytea` | In its `CREATE TABLE`; primary key and `ix_ts_rules_destination` unchanged |

Unchanged on purpose: `multipart_uploads.object_key` (S3 only; S3 keys are valid UTF-8 and S3 refuses
NUL, M24.6), `ts_labels.name/value` (labels are not keys), `search_indexes.name`, aliases,
dictionaries, synonyms, `backups.container_name`, `extent_labels`, `extent_tags`.

Statement order inside `NativeDataTypes()`, before anything else that references the column (all
verified on PostgreSQL 17 in a rolled-back transaction):

```sql
DROP INDEX IF EXISTS ix_extents_container_state_key;   -- text_pattern_ops refuses bytea
DROP INDEX IF EXISTS ix_extents_scan;                  -- hashtext(text) does not take bytea
DO $$ BEGIN
  IF (SELECT data_type FROM information_schema.columns
      WHERE table_name = 'extents' AND column_name = 'object_key') <> 'bytea' THEN
    ALTER TABLE extents ALTER COLUMN object_key TYPE bytea USING convert_to(object_key, 'UTF8');
  END IF;
END $$;
CREATE INDEX IF NOT EXISTS ix_extents_container_state_key ON extents (container_id, state, object_key);
CREATE INDEX IF NOT EXISTS ix_extents_scan ON extents
  (container_id, ((hashtext(encode(object_key, 'hex'))::bigint & 4294967295)), object_key) WHERE state = 'Active';
```

`ux_extents_active_key` is rebuilt by the `ALTER` itself. The `ALTER` must run before
`QueryEngineChangeLog()` creates `trg_extents_search_update ... UPDATE OF ... object_key`: PostgreSQL
refuses to change the type of a column named in a trigger's column list ("cannot alter type of a
column used in a trigger definition", verified). Databases already at an earlier build of migration 7
(developer and agent containers such as `pepperx-merge-postgres`, `pg-m21`) are not re-run by the
version gate and must be recreated with the reset scripts; fresh and v0.1.4 databases get the change.
The `ALTER` rewrites `extents` under an exclusive lock on upgrade; the CHANGELOG says so.

**Queries.** A new `PostgresqlKeys` helper (`Database/Postgresql/PostgresqlKeys.cs`, no SQL) binds a
key as `bytea` (`Param(name, key)`), a key list as `bytea[]` (`NpgsqlDbType.Array | NpgsqlDbType.Bytea`,
explicitly, not inferred), and reads one back (`Read(reader, ordinal)`). Every key bind and read moves
to it: `Queries/EngineQueries.cs` (`ReadLiveWhere`, `ReadLiveManyWhere`, rename `@dkey`, `KEYS`
keyset `@after::text` becomes `@after::bytea`, `SCAN` and `RANDOMKEY` hash expressions),
`ExtentReferenceQueries.cs`, `StructuredValueQueries.cs`, `HashQueries.cs:149`, `SetQueries.cs:143`,
`SearchQueries.cs:107,120-129`, `TimeSeriesQueries.cs` (rules, `ANY(@keys)`, label joins),
`Implementations/PostgresqlExtentMethods.cs`, `PostgresqlReadLeaseMethods.cs`,
`PostgresqlHashMethods.cs:474`, `PostgresqlSetMethods.cs:481`, `PostgresqlTimeSeriesMethods.cs:453,490`,
`Engine/PostgresqlDataTypeEngine.Keys.cs:222,244,283,466`, `PostgresqlSearchOperations.cs:655,754,838`,
and `Converters.cs:173,330`. A missed site cannot fail silently: binding text against a `bytea`
column is a PostgreSQL type error, so the Durable regression finds every one.

- **Prefix listing.** `object_key LIKE @prefix` becomes `object_key >= @lo AND (@hi IS NULL OR
  object_key < @hi)`, with `@hi` the prefix's byte successor (null when the prefix is all 0xFF), which
  the plain B-tree serves (a `bytea LIKE` prefix is also index-assisted, verified, but the range is
  explicit). The suffix filter stays `LIKE` with a `bytea` pattern and escape (verified);
  `Converters.EscapeLike` gains a byte form. `SearchQueries.ScanKeys` gets the same range.
- **Ordering.** `ORDER BY object_key` is now unsigned byte order: REST listing, `KEYS`,
  `TS.MRANGE`/`TS.MGET`/`TS.QUERYINDEX`, and rule lists. Memory adopts `RedisKeyComparer` for the
  key index and its listing sort, so both modes order identically for the first time (Durable listings
  change from locale order to byte order: uppercase before lowercase; CHANGELOG).
- **Advisory locks.** `KeyLockOrder.LockId` hashes the codec bytes. Lock ids of text keys do not
  change (golden test), so no cross-node inconsistency for existing keys; binary keys stop sharing the
  U+FFFD lock id.
- **LISTEN/NOTIFY.** Event payloads carry `KeyBase64` for non-text keys (M24.5); the blocking wake-up
  already base64-encodes, it only switches to the codec bytes. A base64 key of `Storage.MaxKeyBytes`
  (at most 2048, below) costs 2,732 characters, well inside the existing 7,900-byte cap, which still
  drops (with the `payload_too_large` metric) rather than truncates.
- **Extent files and snapshots.** The PXE1 header is JSON with `Key`; it gains `KeyBase64`, written
  only for non-text keys (`Key` then null). Readers prefer `KeyBase64`. The structured snapshot
  payload is binary and keyed by extent id; the only keys inside it are time series `SourceKey` and
  rule `DestinationKey`, written by `TimeSeriesEnvelopeCodec` (`:251-252`) as length-prefixed UTF-8,
  which switches to codec bytes (same layout, so no snapshot version bump). Rehydration
  (`RehydrationService`) reads the header key through the codec.
- **Backups.** `BackupObjectRecord` gains `KeyBase64` (export JSON), restore and `rehydrate
  --from-backup` read it; warnings that quote keys use a display form.
- **Key length (owner: confirmed).** `bytea` has no length, but the unique B-tree tuple
  limit is about 2704 bytes including `container_id`. Proposal: clamp `Storage.MaxKeyBytes` to
  1..2048 (default 1024, unchanged), measure it in codec bytes, and enforce it in Durable mode on every
  path that creates or renames a key (both engines' write paths, not only `StageAsync`), with
  `ERR key exceeds Storage.MaxKeyBytes (1024 bytes) in Durable mode`, in the style of D18. Memory mode
  keeps Redis's behavior (no key limit beyond `Resp.MaxValueBytes`); REST, S3, WebSocket, and MCP
  object writes keep `MaxKeyBytes` in both modes as today.

### M24.4 Patterns and keys inside values

- **`SCAN`/`KEYS` `MATCH`, `SCAN TYPE`:** glob over codec bytes in both engines (`GlobPattern` is
  already byte-based); `?` matches one byte, as in Redis.
- **`RANDOMKEY`:** unchanged logic; replies through the codec.
- **`SORT ... BY`/`GET` patterns:** substitution already happens in bytes; the result decodes through
  the codec (`MemoryKeyOperations.cs:934`, `PostgresqlEngineHelpers.KeyFromBytes`).
- **`RENAME`/`RENAMENX`/`COPY`/`MOVE`/`OBJECT`/`TYPE`/`EXISTS`/`TOUCH`/`UNLINK`:** no logic change;
  Durable rename binds `@dkey` as `bytea`.
- **`DUMP`/`RESTORE`:** the RDB payload has no key except the time series module value, which embeds
  the key name: `RdbTimeSeriesModuleCodec.Encode` uses codec bytes, so a binary-keyed series dumps
  byte-identical to Redis.
- **Time series:** `TS.CREATERULE` source and destination, `TS.INFO` rule and `sourceKey` replies,
  `RENAME` re-pointing, and `ts_rules.destination_key` all carry codec bytes.
- **Query Engine:** `FT.CREATE ... PREFIX` arguments decode with `Key()` (not `Text()`); prefix tests use
  `RedisKeyCodec.StartsWith` with the prefix's bytes (cached on the definition); `FT.INFO` replies
  prefixes as bytes; document ids (`FT.SEARCH`, `FT.AGGREGATE LOAD @__key`, cursors) reply through the
  codec; Durable change-log keys are `bytea`. Index names, field names, tags, and dictionary terms are
  not keys and stay out of scope.
- **`JSON.MGET`/`JSON.MSET`, multi-key sketch merges, `TS.MADD`, `XREAD` stream lists, `LMPOP`,
  `ZUNIONSTORE`, and every other multi-key command:** covered by the parser change, since all parse keys
  through `CommandArguments.Key`/`Keys`; the generic key-position test (T-BIN-93) and the fuzz run
  (T-BIN-94) catch a parser that used `Text()` for a key.
- **`COMMAND GETKEYS`:** returns argument bytes; tested with binary keys.

### M24.5 Events and notifications

- **`ObjectEvent`** keeps `string Key`; its JSON form follows M24.6 (`Key` null plus `KeyBase64` for a
  non-text key) through `RedisKeyJsonConverter` on the property and an `IJsonOnDeserialized` hook that
  applies `KeyBase64` after the object is read. This one change covers the cluster fan-out payload, the
  WebSocket subscription stream, and any SDK event model.
- **Keyspace notifications:** `RespKeyspaceNotifier` builds `__keyspace@<db>__:<key>` and the
  `__keyevent@<db>__:<event>` message from codec bytes, so channels carry the raw key, including `""`
  (channel `__keyspace@0__:`). Pub/sub channels and payloads are already `byte[]` end to end
  (`PostgresqlPubSubBroker`, `LocalPubSubBroker`).
- **Blocking wake-ups:** `BlockingRegistry` base64-encodes codec bytes instead of UTF-8.
- **`ObjectEventFilter.KeyPrefix`** stays text: a text prefix matches decoded keys correctly with
  `StartsWith` (UTF-8 is self-synchronizing). A byte-prefix filter is not added.
- **Telemetry** records no key attributes (checked: `DataTypeTelemetry` and spans tag operations, not
  keys), so nothing changes. **Request history** stores HTTP bodies and URLs, which carry base64 or
  percent-encoding already.

### M24.6 Encoding on the text protocols

**One convention everywhere a key is JSON:** an object that carries a key has `Key` (string) and
`KeyBase64` (string, standard base64). For a text key, `Key` is the key (including `""`) and
`KeyBase64` is absent. For a non-text key, `Key` is **null** and `KeyBase64` holds the bytes, so a
client that ignores `KeyBase64` fails visibly instead of acting on a lossy look-alike that may be a
different, real key. Lists of plain strings follow the same rule with a parallel field (FT
`Prefixes`/`PrefixesBase64`); time series envelopes use `SourceKey`/`SourceKeyBase64` and
`DestinationKey`/`DestinationKeyBase64`. Requests accept either field, or both when they name the same
bytes (clarification 3); fields that name different bytes are refused (400), as is invalid base64 (400).

Models that gain `KeyBase64`: `Models/ObjectMetadata`, `Models/Extent` (where serialized),
`Models/BackupObjectRecord`, `Storage/Format/ExtentHeader`, `Events/ObjectEvent`,
`Responses/ObjectWriteResponse`, `Responses/ObjectExpiryResponse`, `Responses/MemoryKeyUsage`
(top keys), `Requests/CommandRequest`, `Requests/TransactionWatch`,
`Api/Websockets/WsRequestEnvelope`, `Api/Mcp/McpToolArgs`, plus the time series envelope and the
search index info (`PrefixesBase64`).

| Protocol | Binary keys | The empty key |
|---|---|---|
| RESP | Raw bytes, as Redis | Yes, as Redis |
| Command interface: REST `/command` and `/transaction`, WebSocket `Command`/`Transaction`, MCP `pepperx_command`/`pepperx_transaction` | `KeyBase64` in the body (and `?keyBase64=` on REST `/command`); `Watch[i].KeyBase64`; keys inside `Arguments` with `ArgumentEncoding: "Base64"` as today; replies use the existing `"ReplyEncoding": "Base64"` (`CommandReplyJsonMapper`), which already covers `SCAN`, `KEYS`, `FT.SEARCH` ids, and `TS.QUERYINDEX` | **Yes:** `"Key": ""` is the empty key; an absent or null `Key` means a keyless command. `DataTypeService.cs:225` stops refusing `""`; MCP (`:319`) and WebSocket (`:353`) stop collapsing `""` to null. `Watch[i].Key` may be `""` |
| REST object routes (`?key=`) | `?keyBase64=` (standard or URL-safe alphabet, padding optional); and `?key=` is now percent-decoded to **octets** from the raw query string and then through the codec, so `?key=%FF` addresses byte 0xFF (today it addresses U+FFFD). The implementer reads the undecoded query from Watson 8 (`RouteHelpers.Key`) rather than the decoded `Query` collection; both parameters at once is 400 | **No** (D40): `key=` or `keyBase64=` empty returns 400 "The empty key is reachable only over RESP and the command interface." Listings still return it (`"Key": ""`) |
| REST listings and searches (`/objects`, `/objects/enumerate`, label/tag search, `/admin/memory/top-keys`, `/indexes/{name}`, backups) | `Key` null plus `KeyBase64`; `Prefix`/`Suffix` filters stay text | Listed as `"Key": ""` |
| S3 | **Not addressable** (S3Server decodes the path as text). ListObjects omits keys that are not valid UTF-8 or contain a character XML 1.0 cannot carry (U+0000..U+0008, U+000B, U+000C, U+000E..U+001F, U+FFFE, U+FFFF), counted in a debug log line, instead of emitting broken XML as today. PUT refuses a key containing NUL (400 `InvalidArgument`), which also keeps `multipart_uploads.object_key` text-safe | Not addressable; omitted from listings |
| WebSocket object operations | Envelope `KeyBase64` | Refused (`RequireKey`), pointing to `Command` |
| MCP object tools | `keyBase64` argument | Refused, pointing to `pepperx_command` |
| Events (WebSocket subscriptions, SDK event models) | `Key` null plus `KeyBase64` | `"Key": ""` |

The empty-key refusal moves out of the shared services: `ObjectWriteService.ValidateKey` keeps the
length check and takes an `allowEmpty` flag (the engine path passes true), and the REST, S3,
WebSocket, and MCP object handlers refuse `""` themselves. `Extent.Key` accepts `""` and still refuses
null; the `IsNullOrEmpty` guards listed in M24.1 become null checks.

**Contract clarifications (2026-12-06, from building the clients against this section).** These are
binding for M24-07 and the server tests:

1. On `/command`, an empty `?key=` means no key (a keyless command). The empty key is sent in the body
   only, as `"Key": ""` or `"KeyBase64": ""`.
2. `"KeyBase64": ""` (and `?keyBase64=` with an empty value) is the empty key, because zero bytes
   encode to the empty string. Object routes refuse it like `""`.
3. A request may name its key in several places (`?key=`, `?keyBase64=`, body `Key`, body `KeyBase64`,
   and the WebSocket envelope's key). A `null` counts as absent. Every source given must name the same
   bytes; otherwise the request is refused with `400`.
4. `PrefixesBase64` is a top-level field of `/indexes/{name}`, a list parallel to `Prefixes` with
   `null` for each prefix that is text, present only when at least one prefix is not text.
5. Time series: `SourceKeyBase64` sits beside `SourceKey` and `DestinationKeyBase64` beside every
   `DestinationKey`, in every shape that carries one. On writes both are ignored, as `SourceKey` is.
6. For a key that is not text, `Key` is written as an explicit `null`, never omitted.
7. The refusals (empty key on an object route, two disagreeing key sources, invalid base64) are
   `400` with `"Error": "BadRequest"` on REST; WebSocket and MCP use the same message text. The
   empty-key message is "The empty key is reachable only over RESP and the command interface."
8. `ReplyEncoding: "Base64"` keeps its meaning: every bulk string in the reply is base64, including
   key names in `KEYS` and `SCAN` and stream names in `XREAD`/`XREADGROUP` maps.
9. MCP: `key` becomes optional and `keyBase64` is declared on every object tool, and on the command
   and watch items of `pepperx_transaction`.
10. REST multipart uploads (`multipart-uploads?key=`) take text keys only, since they share S3's text
    `multipart_uploads.object_key`; a non-text or empty key is refused with `400`.
11. A keyless command sent with `"Key": ""` or a `KeyBase64` is refused with `400` ("this command takes
    no key").
12. The listing filters `Prefix`, `Suffix`, and the event `KeyPrefix` stay text. This is by design and
    documented: no client can filter by non-text bytes.
13. SDKs: `Key` is nullable on every response model (a breaking type change in the unreleased 0.2.0,
    noted in the CHANGELOG); the C# typed helpers (`HashSetAsync` and the rest) gain `byte[]`
    overloads, not only the generic command and envelope methods.

### M24.7 Dashboard, SDKs, Postman, documentation

- **Dashboard** (`dashboard/src/utils/api.js`, `components/DataTable.jsx`, `ObjectModals.jsx`,
  `values/ObjectValueModal.jsx`, `values/CommandConsole.jsx`, `values/ReplyView.jsx`,
  `values/TimeSeriesViewer.jsx`, `views/HomeView.jsx`, `views/SearchView.jsx`, `views/CapacityView.jsx`
  for top keys, the event views): a `formatKey(key, keyBase64)` helper renders a binary key in redis-cli
  quoted form (`"\xff\x00abc"`) with a "binary" badge and `""` with an "empty key" badge; every API call
  for a binary key sends `keyBase64`; actions on the empty key that need object routes are disabled
  with a tooltip pointing to the command console, which can send `"Key": ""`. i18n strings in all six
  locales.
- **SDKs.** C# (`sdk/csharp/src/PepperX.Sdk`): `byte[]` key overloads on `PepperXRestClient`,
  `PepperXWebsocketClient`, and the data-type extensions (interfaces gain members only with default
  implementations, per §9), `KeyBytes` on `ObjectMetadata`, `ObjectEvent`, `TopKeyEntry`,
  `ObjectWriteResponse`, `ObjectExpiryResponse`, `TransactionWatch`, `CommandRequest`, `TimeSeriesValue`,
  `SearchIndexInfo`. Python (`sdk/python/pepperx/rest.py`, `websocket.py`, `values.py`, `models.py`,
  `datatypes.py`): keys accept `str | bytes`; models expose `key` and `key_bytes`. JavaScript
  (`sdk/js/src/client.ts`, `websocket.ts`, `values.ts`, `types.ts`, `mappers.ts`, `datatypes.ts`): keys
  accept `string | Uint8Array`; models expose `key` and `keyBytes`. All three treat `""` as a key and
  `undefined`/`None`/null as keyless on the command interface.
- **Postman** (`postman/PepperX.postman_collection.json`): a "Binary and empty keys" folder:
  `/command` with `KeyBase64`, with `"Key": ""`, a transaction watching a binary key, object write and
  read with `keyBase64`, the empty-key 400, a listing showing `KeyBase64`.
- **Docs:** `RESP_API.md` (replace `:179-184` with binary-safe and empty-key behavior and the Durable
  key length), `REST_API.md` (`keyBase64`, octet `key`, the `Key`/`KeyBase64` convention, empty key not
  addressable, byte-order listings), `S3_API.md` (not addressable, listing omissions, NUL refused),
  `WEBSOCKETS_API.md`, `MCP_API.md`, `DATA_TYPES.md` (being written in M22), `CHANGELOG.md` (keys are
  bytes; the `extents` rewrite on upgrade; Durable listing order; `?key=%XX` now means octets),
  `README.md` feature line.

### M24.8 Conflicts with the M21 performance branch

The M21 branch (`worktree-agent-a965d6bafa75a7a2c`, head `840f712`) changes
`RespProtocolHandler.cs` (+109 lines, reply batching), `RespOutbound.cs`, `ObjectEventBus.cs`
(copy-on-write subscription snapshot), `MemoryStore.cs`, `MemoryEvictor.cs`, `IdGenerator.cs` (extent
ids), `PostgresqlEngineSession.cs`, `PostgresqlSearchOperations.cs`, `SearchQueries.cs`,
`MemorySearchIndex.cs`, and the search engine files. Design points likely to conflict:

- **M24-02 in `RespProtocolHandler.cs`** (`WatchAsync`, the `TYPE` probe): small edits, but in a file
  M21 rewrote in part. `ExtractArgs` is also where D38's byte-based library (0.2.3) lands; M24 does not
  touch it.
- **`CommandArguments.Key` and `CommandReply.Bulk(string)`**: if M21 optimizes argument parsing or reply
  building, the codec call must sit inside its fast path; M24-14 re-runs the M21 workloads.
- **Search** (`MemorySearchIndex` prefix matching, `PostgresqlSearchOperations` key reads,
  `SearchQueries.ScanKeys`): direct overlap with M21's search fixes.
- **`PostgresqlEngineSession`**: key binding and the `MaxKeyBytes` check against M21's counter fixes.
- **Event bus**: M24 changes only the `ObjectEvent` model and its JSON form, not `ObjectEventBus`, to
  stay clear of the dispatch rewrite.
- **Memory eviction and extent ids**: no M24 change, except the top-keys response model.

Recommendation: merge M21 into `feature/v0.2.0` before M24 starts; if that is not possible, M24-01
(pure additions) can start, and M24-02 rebases onto M21.

### M24.9 Risks

1. **A missed text boundary corrupts silently** (option C's weakness). Mitigations: R1 to R4; a source
   guard test (T-BIN-91) that fails on `Encoding.UTF8`/`Encoding.ASCII`/`Encoding.Latin1`
   `GetBytes`/`GetString` applied to an identifier containing `key` outside `RedisKeyCodec`, and on
   `GetString` of `object_key`/`destination_key` columns; one shared "nasty key set" run through
   every protocol and persistence path (T-BIN-11 to 20, 61 to 90); the collision cases.
2. **Non-canonical strings** from concatenating key strings (R1); guarded by `Encode` throwing on a
   stray surrogate, which turns the bug into a loud error.
3. **Migration rewrite of `extents`** on a large v0.1.4 database: exclusive lock for the rewrite;
   documented; T-BIN-62 upgrades the v0.1.4 fixture with non-ASCII keys.
4. **Ordering change** in Durable listings (locale to byte order) and the `TS.MRANGE` family. Byte
   order is what PostgreSQL `bytea` and Redis's radix-tree indexes give; the parity scripts confirm it
   against the reference for `TS.MRANGE`/`TS.QUERYINDEX`, and use `@unordered` wherever Redis's order is
   not defined.
5. **Key length** cap in Durable (owner: confirmed, M24.3).
6. **Npgsql `bytea[]` binding** must be explicit; a wrong inference fails loudly in the Durable suites.
7. **`Key` null in JSON** for non-text keys is a contract choice third-party consumers must learn; it is
   documented with examples and every PepperX client handles it.
8. **REST `?key=%XX` octets** changes the meaning of invalid percent-encodings (today U+FFFD). Valid
   UTF-8 percent-encoding is unchanged.
9. **Reference Redis hygiene.** The reference at `localhost:6391` must never see `FLUSHALL` or `CONFIG
   SET`. Binary-key scripts keep `{p}` as the first bytes of every key so cleanup by `MATCH {p}*` finds
   them, and cleanup sends raw bytes. Empty-key scripts run in a dedicated database (13), delete `""`
   at the start and end, and take a lock so two runs never share it. Notifications are off on the
   reference, so notification tests assert exact bytes directly rather than by parity.
10. **Mixed versions.** An older node would mis-read `KeyBase64` events and headers; v0.2.0 already
    requires all nodes to be upgraded together (D7), and the CHANGELOG repeats it.

### M24.10 Order, size, and parallel tracks

Each step builds and passes on its own. Sizes are agent-days for one agent, including tests.

| Step | Depends on | Size | Track |
|---|---|---|---|
| M24-01 codec, comparer, JSON converter, unit tests | none | 0.5 | Serial |
| M24-02 Core and RESP boundaries (Memory fully binary-correct) | 01 | 1.0 | Serial |
| M24-03 empty key in both engines, T-STR-51 | 02 | 0.5 | Serial |
| M24-04 Durable schema and SQL | 03 | 1.0 | A |
| M24-05 Durable key length | 04 | 0.25 | A |
| M24-06 persisted formats (header, snapshots, backups, events) | 03 | 0.5 | B |
| M24-07 JSON models, REST, WebSocket, MCP, OpenAPI | 03 | 1.0 | B |
| M24-08 S3 | 07 | 0.25 | B |
| M24-09 dashboard | contract in M24.6 | 0.75 | D |
| M24-10 SDKs (one agent per language possible) | contract in M24.6 | 1.0 | E |
| M24-11 Postman | 07 | 0.25 | F |
| M24-12 docs | 07 | 0.5 | F |
| M24-13 parity scripts and runner fixes | 02 (Memory), 04 (Durable) | 1.0 | C |
| M24-14 guards, fuzz, performance check, full regression | all | 0.5 | Serial |

M24-01 to M24-03 touch the shared plumbing (`CommandArguments`, `CommandReply`,
`RespProtocolHandler`, engines) and run serially on one agent. Then tracks A (Durable:
`PostgresqlMigrations`, `Database/Postgresql/**`), B (formats and protocols: `Storage/Format`,
`Models`, `Responses`, `Requests`, `Events/ObjectEvent`, `TimeSeriesEnvelopeCodec`, `BackupService`,
`Api/Rest|Websockets|Mcp|S3`), and C (tests, mostly new files in `Test.Shared`) run in parallel with
low overlap (B and A meet only where `RehydrationService` and `BackupService` read keys; agree that B
owns those two files). D, E, and F work from the contract in M24.6 and can start with A to C; they
verify against a server built from B. About 9 agent-days in total, about 4 elapsed with five agents.

---

- [x] **M24-01** `RedisKeyCodec` (`Core/DataTypes/RedisKeyCodec.cs`: `Decode`, `Encode` to array and
  span, `GetByteCount`, `IsText`, `ValidateText`, `StartsWith`, `ToBase64`, `FromBase64`, `Display`
  for logs and errors), `RedisKeyComparer` (`Core/DataTypes/RedisKeyComparer.cs`, byte order with the
  `CommonPrefixLength` fast path), and `RedisKeyJsonConverter` (`Core/Serialization/RedisKeyJsonConverter.cs`,
  `Key` null for non-text keys). Pure additions; T-BIN-01 to 10.
- [x] **M24-02** Every byte/string key conversion through the codec: `CommandArguments.Key`, `Keys`,
  `FromStrings` (the `KeyEncoding` hook and the `keyEncoding` parameters of `DataTypeCommandParser.Parse`,
  `ProbabilisticCommandParser.Parse`, and `SearchCommandParser` are removed); `CommandReply.Bulk(string)`,
  `Simple`, `Verbatim`; `KeyLockOrder.LockId`; `RespProtocolHandler` `WATCH` and `TYPE` probe;
  `DataTypeService.Prepare`; `MemoryKeyOperations` glob and `SORT` substitution;
  `PostgresqlEngineHelpers.KeyBytes`/`KeyFromBytes`; `BlockingRegistry`; `RespKeyspaceNotifier`;
  `RdbTimeSeriesModuleCodec`; FT `PREFIX` parsing (`Key()`), byte-prefix matching
  (`MemorySearchIndex`, `SearchIndexHandle`), and `FT.INFO`. `MemoryContainer` key index and the Memory
  listing sort use `RedisKeyComparer`, as do the Memory time series and search outputs ordered by key.
  Memory mode is then binary-correct end to end over RESP; Durable binary cases stay skipped until
  M24-04.
- [x] **M24-03** The empty key (D40): `Extent.Key` accepts `""`; the guards in M24.1 become null checks;
  `ObjectWriteService.ValidateKey(key, allowEmpty)`; the REST, S3, WebSocket, and MCP object handlers
  refuse `""` with the documented message; the command interface treats `"Key": ""` as the empty key
  (`DataTypeService.cs:225`, `McpProtocolHandler.cs:319`, `WebsocketProtocolHandler.cs:353`,
  `TransactionWatch`). No error text containing "Value cannot be null" or "(Parameter '" can reach a
  client. T-STR-51 becomes a real parity script; T-EMK on both targets.
- [x] **M24-04** Durable storage: the migration 7 changes in M24.3 (three columns, two indexes recreated,
  statement order before the search triggers); `PostgresqlKeys`; every key bind and read in
  `Queries/`, `Implementations/`, `Engine/`, and `Converters`; prefix ranges and byte-form `LIKE`
  escaping; the `SCAN`/`RANDOMKEY` hash expression; `ORDER BY` byte order. Durable NUL and binary keys
  work; Durable T-BIN cases un-skipped.
- [x] **M24-05** Key length (owner: confirmed): `Storage.MaxKeyBytes` clamped 1..2048,
  counted in codec bytes, enforced on every Durable key-creating and renaming path with the M24.3
  error; `StageAsync` no longer maps it to `StringTooLong`; settings docs and OpenAPI updated.
- [x] **M24-06** Persisted text formats: PXE1 header `KeyBase64` (writer and reader, rehydration),
  time series snapshot keys as codec bytes, `BackupObjectRecord.KeyBase64` (export, restore,
  `rehydrate --from-backup`), `ObjectEvent` JSON (cluster fan-out), blocking wake-up payloads. Two-node
  cases for notifications and wake-ups with binary keys.
- [x] **M24-07** JSON models and protocols per M24.6: `KeyBase64` on every listed model with the
  converter; REST `keyBase64` and octet `key` on every object route and `/command`; WebSocket envelope and
  MCP arguments; `Watch[i].KeyBase64`; time series envelope `SourceKeyBase64`/`DestinationKeyBase64`;
  index info `PrefixesBase64`; OpenAPI (`DataTypeOpenApi`, `AdminOpenApi`, object routes) documents
  both fields and the empty-key refusal.
- [x] **M24-08** S3: ListObjects (v1 and v2) omits keys that are not valid UTF-8 or not XML 1.0
  representable, with a debug log line; PUT, multipart initiate, and copy refuse keys containing NUL
  (400 `InvalidArgument`).
- [x] **M24-09** Dashboard: `formatKey`, badges, `keyBase64` on every object call, empty-key action
  gating, command console `KeyBase64` and `""`, i18n in six locales, vitest and Playwright cases.
- [x] **M24-10** SDKs: binary keys and the empty key in C#, Python, and JavaScript per M24.7, models
  with `KeyBytes`/`key_bytes`/`keyBytes`, READMEs and walkthroughs, tests against both modes.
- [x] **M24-11** Postman "Binary and empty keys" folder with saved examples and `pm.test` assertions;
  Newman green.
- [x] **M24-12** Documentation per M24.7, humanizer pass, no em-dashes.
- [x] **M24-13** Tests: T-BIN and T-EMK parity scripts for every family in RESP2 and RESP3 against
  Redis 8.12.1 on both targets; `RedisParityRunner.CleanAsync` and the fuzz cleanup send raw bytes
  (`RawResp.CommandAsync(byte[][])`); `RedisScript.Database` 13 plus a cross-run lock for empty-key
  scripts; the fuzz generator gains a binary key alphabet (`PEPPERX_FUZZ_KEYS=binary`).
- [x] **M24-14** Guards and performance: T-BIN-91 source guard; the generic key-position test
  (T-BIN-93); 10,000-command binary-key fuzz per seed clean; M21 workloads `get-set-small`,
  `pipeline-16`, and `hash-session` show no change in allocated bytes per op and no latency regression
  beyond noise; full regression on net10.0 (replaced by the owner's rule: only the affected suites
  run, no full regression).

**Tests:** T-BIN-01 to 95 and T-EMK-01 to 38, per target, with 2N cases; additions to T-DSH,
T-SDK, T-PST, and T-EXT (D42): `redis-cli` with escaped binary keys (`"\xff\x00"`) and `""` across every
family, cURL with `?keyBase64=`, octet `?key=`, and the documented empty-key refusals, and the AWS CLI
and `mc` refusing NUL and listing around non-text keys. **Gate:** every family's binary-key and empty-key parity scripts match Redis byte
for byte on both targets; no key collisions; Durable stores NUL; notifications, events, backups, and
rehydration keep key bytes exactly; T-STR-51 runs; M21 workloads unchanged; full regression green.

---

## Phase M25: Analytics (D41)

The dashboard gains an **Analytics** page in the OBSERVABILITY group, with tabs for request history,
requests by protocol, latency, error rates, throughput and payloads, active connections, active
multipart uploads, capacity, and containers and objects, plus two extra tabs (keyspace activity
and hot spots, M25.12). One time range control, outside every chart and above the tab content,
drives every chart in the active tab. The server gains a recorder on every protocol, rollups in
both modes, a gauge sampler, query routes on REST, WebSockets, and MCP, settings, telemetry for the
recorder itself, SDK methods, a Postman folder, and documentation.

Dependencies: M21 merged (the RESP hook is written against M21's reply batching), M24-01 (the key
codec and `RedisKeyJsonConverter`, for the key outputs). Runs before M23.

### M25.1 Current behavior (evidence)

- **Request history is REST only, per request, with bodies.** `RequestHistoryCaptureService.Capture`
  (`src/PepperX.Server/Services/RequestHistoryCaptureService.cs`) is called from the REST server's
  PostRouting hook (`src/PepperX.Server/PepperXServer.cs`, `PostRoutingAsync`, about line 649); S3,
  RESP, WebSockets, and MCP record nothing there. Each `RequestHistoryEntry`
  (`src/PepperX.Core/Models/RequestHistoryEntry.cs`) holds method, `Path` (the raw path; its XML doc
  says "matched route template", but `Build` stores `Url.RawWithoutQuery`), URL, status code,
  `DurationMs` (Watson `Timestamp.TotalMs`, set in PreRouting and PostRouting), source IP, redacted
  headers, bodies truncated to `MaxRequestBodyBytes`/`MaxResponseBodyBytes`, body byte counts, and
  created and completed times. There is no protocol, container, time to first byte, or route template.
- **Storage.** Durable: the `request_history` table from migration 1
  (`src/PepperX.Core/Database/Postgresql/PostgresqlMigrations.cs`, lines 92 to 113), pruned by
  `JanitorService` at `RequestHistory.RetentionDays` (default 30, `JanitorService.cs:166`). Its SQL
  lives in `Implementations/PostgresqlRequestHistoryMethods.cs`, not in `Queries/` (it predates §9).
  Memory: `MemoryRequestHistoryMethods` keeps a linked list capped by `MemoryStore.RequestHistoryCapacity`
  (`RequestHistory.MemoryMaxEntries`, default 10,000, D24), reported as `RequestHistoryEntries` and
  `RequestHistoryCapacity` in `MemoryStatisticsResponse`. At 1,000 REST requests per second the ring
  holds ten seconds, so analytics cannot be computed from it.
- **Routes.** `GET /v1.0/api/request-history` (paged, filters `method`, `statusCode`, `pathContains`,
  `fromUtc`, `toUtc`), `GET .../summary` (`fromUtc`, `toUtc`, `bucketMinutes`, returning
  `TotalCount`, `TotalSuccess`, `TotalFailure`, `AverageDurationMs`, `Buckets[]` of
  `BucketStartUtc`, `BucketEndUtc`, `SuccessCount`, `FailureCount`, `AverageDurationMs`),
  `GET`/`DELETE .../{id}`, and bulk `DELETE` (`src/PepperX.Server/Api/Rest/RequestHistoryRoutes.cs`).
  Request history is not exposed over WebSockets or MCP; admin stats and memory are
  (`WsOperationEnum.AdminStats`, `Memory`, `MemoryTopKeys`; MCP `pepperx_stats`,
  `pepperx_memory_stats`, `pepperx_memory_top_keys`).
- **Telemetry already measures durations, but each protocol measures something different**
  (`src/PepperX.Core/Telemetry/PepperXTelemetry.cs`):
  - REST: `pepperx.http.server.request.duration` from PreRouting to PostRouting, tagged method,
    normalized route (`NormalizeRoute` in `PepperXServer.cs`), and status. `RecordHttpMetrics` passes
    `-1` for the response size, so `pepperx.http.server.response.body.size` is never recorded.
  - S3: `pepperx.s3.operation.duration` around the S3Server callback only
    (`S3ProtocolHandler.cs`, the four `Instrument*` wrappers, lines 150 to 250). A GetObject callback
    returns an `S3Object` whose `Data` stream S3Server sends afterwards, so the send is not timed.
  - RESP: `pepperx.resp.command.duration` around `ExecuteAsync` in `PumpAsync`
    (`RespProtocolHandler.cs`, about line 1022): queue wait and the reply write are excluded.
    `RespCommandStatistics` keeps Redis's `commandstats` and `errorstats`.
  - WebSockets: `pepperx.ws.operation.duration` around `DispatchAsync`; serialization and
    `SendAsync` in `OnMessageReceived` are excluded.
  - MCP: `pepperx.mcp.tool.duration` around the tool handler in `Wrap` (`McpProtocolHandler.cs:710`),
    tagged transport; Voltaic serializes and sends afterwards.
- **Connections.** RESP: `_States` (one `RespConnectionState` per client, with `LibraryName` from
  `CLIENT SETINFO`, `RemoteAddress`, `BytesIn`, `BytesOut`) and the `pepperx.resp.connections`
  up-down counter. WebSockets: `ClientConnected`/`ClientDisconnected` on `WatsonWsServer` and the
  `_Subscriptions` map (`WebsocketProtocolHandler.cs:73`). MCP: Voltaic 2.4.1's `McpHttpServer`
  exposes `GetActiveSessions()`, `ClientConnected`, `ClientDisconnected`, `RequestReceived`, and
  `ResponseSent`; Voltaic's `JsonRpcServer` has `ClientConnected`, `ClientDisconnected`,
  `GetConnectedClients()`, and `ResponseSent`, which `McpTcpServer` is expected to inherit (M25-03
  confirms). Nothing samples any of these over time.
- **Multipart uploads.** `IMultipartMethods.ListActiveUploadIdsAsync` (all containers) and
  `ListUploadsAsync` (one container) exist in both modes (`MemoryMultipartMethods`); the dashboard's
  `UploadsView` lists uploads per container only.
- **Capacity and counts.** `StatisticsService.GetAsync` returns `ContainerCount`, `ObjectCount`,
  `TotalBytes`, per-container `ObjectCount` and `TotalBytes`, `StorageTotalBytes`,
  `StorageFreeBytes` (extent volume), `DatabaseSizeBytes`, `KeysByType`, and in Memory mode
  `MemoryStatisticsResponse` (`MaxMemoryBytes`, `UsedBytes`, `UsedMemoryRssBytes`, per-container
  `AccountedBytes`, `KeyspaceHits`/`Misses`, `EvictedKeys`, `ExpiredKeys`, `ExpiredFields`,
  `OomRejections`). Durable per-container cache counters are in `ContainerCacheResponse`
  (`HitCount`, `MissCount`, `EvictionCount`). All are point-in-time; nothing is kept over time except
  in Prometheus.
- **Dashboard.** No chart library: `ActivityChart.jsx` (stacked success/failure bars, SVG),
  `values/LineChart.jsx`, and CSS usage bars. The range control is a segmented group built into
  `ActivityChart.jsx` (lines 178 to 190), and `TIME_RANGES` there pairs hour, day, week, and month
  with 1, 15, 60, and 360-minute buckets. OBSERVABILITY in `components/Sidebar.jsx` (lines 42 to 49)
  holds Capacity, Request History (`/requests`), and Observability (Grafana links). There is no
  shared tab component; `.tabs`/`.tab`/`.tab-panel` CSS exists (`styles/components.css`, about line
  1747) and `values/ObjectValueModal.jsx` (lines 70 to 87) has the ARIA roles without arrow keys.
- **Libraries checked for timing hooks.** Watson 8.0.0 has `Events.ResponseStarting`,
  `ResponseSent`, and `ResponseCompleted` with `ResponseEventArgs.TotalMs` and
  `ResponseContentLength`, plus `HttpContextBase.Route` and `Metadata`. S3Server 8.1.2 exposes its
  `Webserver` and a `PostRequestHandler`. These are described in the packages' XML docs; M25-03 starts
  by confirming that `ResponseStarting` fires when the status line and headers are flushed.

### M25.2 What is measured, and what "first byte" means per protocol

Each request produces one record: protocol, operation, status class, container (when known), start
timestamp, first-byte timestamp, end timestamp, bytes in, bytes out. Times use
`Stopwatch.GetTimestamp()`.

| Protocol | Start | First byte (TTFB) | Total | Bytes in / out |
|---|---|---|---|---|
| REST | Watson PreRouting (request line and headers parsed) | Watson `ResponseStarting` (status line and headers handed to the socket) | PostRouting, after the handler's `Send` returns | `Request.ContentLength` / `ResponseEventArgs.ResponseContentLength` |
| S3 | Same events on `S3Server.Webserver` | Same | Same; covers the `S3Object.Data` send that telemetry misses today | Same |
| RESP | The command parsed off the socket (`Enqueue`; the timestamp travels with the arguments) | Reply ready: the reply appended to the connection's output buffer (M21's batch writer) | The flush carrying the reply has been handed to `RespOutbound`; commands pipelined into one flush share its end time | Argument bytes of the command / reply bytes |
| WebSocket | `OnMessageReceived` | Response serialized, `SendAsync` begins | `SendAsync` returns | Message length / UTF-8 bytes sent |
| MCP HTTP, MCP TCP | Voltaic `RequestReceived` if it carries a correlatable id, else the tool wrapper's start | Not observable separately: Voltaic serializes after the handler, so TTFB is recorded as handler completion | Voltaic `ResponseSent` when it can be matched to the call; otherwise total equals TTFB and the series is marked `TotalMeasured: false` | Request and response sizes when Voltaic's events carry them; otherwise 0 and `BytesMeasured: false` |

Honest limits, stated in `ANALYTICS.md` and in the dashboard's tooltips:

- RESP and WebSockets have no headers, so "first byte" means "the reply is ready to send". For RESP
  with pipelining, the difference between TTFB and total is the time to fill and flush the batch;
  neither includes network transit or the client's read.
- **Blocking and push traffic is not latency.** RESP commands with the `@blocking` ACL category
  (`BLPOP`, `XREAD BLOCK`, and the rest) include their wait; they are counted but excluded from
  latency percentiles by default (`excludeBlocking=true`). Pub/sub messages, keyspace notifications,
  and WebSocket event deliveries are not requests and are not counted; `SUBSCRIBE` and
  `Subscribe` themselves are.
- MCP requests that Voltaic refuses before the handler (schema validation) are not seen.
- Durations are server-side only. The analytics total is never shorter than the matching Prometheus
  duration, which covers processing only (M25.9).

**Operation names** (low cardinality, from fixed sets): REST `METHOD template` from one shared
normalizer (`RestRouteNormalizer`, moved out of `PepperXServer.NormalizeRoute`, preferring Watson's
matched `HttpContextBase.Route` when present), for example `GET /v1.0/containers/{container}/object`;
S3 the existing operation names (`ObjectRead`, `UploadPart`); RESP the command table name, with
subcommands as Redis's `commandstats` writes them (`CONFIG|GET`), and `(unknown)` for anything not in
`RespCommandTable`; WebSockets the `WsOperationEnum` name; MCP the tool name.

**Status classes** (`AnalyticsStatusClassEnum`: `Success`, `ClientError`, `ServerError`): HTTP status
below 400, 400 to 499, and 500 and up (S3 and REST; `503 SlowDown` and `507` are server errors).
RESP: `-OOM` and replies built from a caught non-`PepperXException` are server errors; every other
error reply is a client error; nil is success. WebSockets and MCP use the `StatusCode` of the
`PepperXException` they map, and any other exception is a server error. A `404` on an object read is a
client error, as in HTTP; the Errors tab has a toggle that hides `404` (M25.10).

**Excluded paths:** `Analytics.ExcludePaths` (default `["/v1.0/admin/analytics*"]`), so watching the
Analytics page does not change what it shows. Request history keeps capturing them as today.

### M25.3 Recording on the hot path

New Core types in `src/PepperX.Core/Analytics/` (one public type per file):

- **`AnalyticsHistogram`**: log-linear buckets over microseconds, 16 sub-buckets per power of two
  (the HDR layout with 4 significant bits), linear below 16 µs, clamped at 2^37 µs (about 38 hours):
  560 buckets. The index comes from `BitOperations.Log2` and a shift, with no floating point. Reported
  percentiles use the bucket midpoint, so the relative error is at most 1/32 (3.2%); average and max
  are exact (kept as a sum and a max beside the buckets). Merging is element-wise addition, so it is
  associative and commutative, and a merge of minute histograms equals the histogram of the
  union. **`AnalyticsSizeHistogram`**: the same idea for bytes with power-of-two buckets (0 to 2^40,
  42 buckets). **`AnalyticsHistogramCodec`**: sparse varint encoding (index delta, count) for storage;
  a typical minute of one series encodes in 60 to 200 bytes.
- **`AnalyticsRecorder`**: the only type the protocols call.
  `Record(AnalyticsSeriesHandle series, long startTicks, long firstByteTicks, long endTicks, long
  bytesIn, long bytesOut)` plus `RecordContainer(...)`. A series handle is resolved once per
  operation: RESP keeps one per `RespCommandSpec` (an `AnalyticsOperationId` assigned when
  `RespCommandTable` is built), S3, WebSockets, and MCP one per operation name at registration, and
  REST one per route template, cached. Each handle owns three status-class slots; each slot owns
  `Analytics.RecorderStripes` stripes (default `min(8, ProcessorCount)`, rounded to a power of two),
  chosen by `Thread.GetCurrentProcessorId()`. A stripe holds `int` bucket counts for both histograms,
  the two size histograms, and `long` sums, updated with `Interlocked`. Stripe arrays are allocated
  the first time a series is recorded on that stripe and reused for the life of the process, so
  steady-state recording allocates nothing. With `Analytics.Enabled` false, `Record` is one volatile
  read and a return.
- **Containers** are a second, smaller accumulator per (container id, protocol): count, errors,
  bytes, total-time histogram. RESP caches the accumulator on `RespConnectionState` with the
  recorder's epoch, so a RESP command does no lookup; other protocols use a `ConcurrentDictionary`
  lookup by container id. `Analytics.MaxContainers` (default 500) bounds them; the rest go to an
  `(other)` accumulator.
- **Bounds:** `Analytics.MaxSeries` (default 2,000 handles across protocols) caps the number of
  series; anything past the cap (which only a route bug could produce) maps to `(other)`. A stripe is
  about 4.8 KB (`int` counts), and stripes are allocated per slot only on the cores that actually
  record it, so a slot used from one core holds one stripe. The theoretical worst case (every series,
  every class, every stripe) is far above what real traffic touches; the recorder reports its own
  bytes (`pepperx.analytics.recorder.bytes`) and T-ANL-22 measures a storm of `MaxSeries` series.
- **Draining.** `AnalyticsFlushService` runs every `Analytics.FlushIntervalSeconds` (default 15). It
  drains each stripe with `Interlocked.Exchange(ref cell, 0)` and merges the result into the open
  buckets of all four tiers that it holds in its own memory. No count is lost; a record that races
  the drain lands in the next interval, which can blur attribution at a minute boundary by at most
  the drain time (milliseconds).
- **§9 conformance on the Memory hot path.** RESP recording uses no LINQ, no closures, no strings
  (the operation id is resolved from the spec, and M21's `RespCommandNames` already interns names),
  and no allocation. Budget: under 50 ns per command and 0 extra bytes allocated per operation,
  measured in M25-17 with the M21 workloads.

### M25.4 Rollups, retention, and storage

**Tiers** match the dashboard's ranges, so each range reads one tier with no re-bucketing:

| Tier (bucket) | Serves | Points per range | Default retention | Setting |
|---|---|---|---|---|
| 1 minute | hour, and custom windows under 6 hours | 60 | 26 hours | `Analytics.MinuteRetentionHours` (1 to 168) |
| 15 minutes | day | 96 | 8 days | `Analytics.QuarterHourRetentionDays` (1 to 90) |
| 60 minutes | week | 168 | 35 days | `Analytics.HourRetentionDays` (1 to 400) |
| 360 minutes | month, and longer custom windows | 120 | 90 days | `Analytics.SixHourRetentionDays` (1 to 3,650) |

Buckets are aligned to UTC multiples of their width (six-hour buckets start at 00, 06, 12, and 18
UTC). The flusher keeps one open bucket per tier and writes all four on every flush, so no separate
compaction job exists and a minute row and its hour row can never disagree.

**Cube rows.** Each flush also writes per-protocol rows (`operation = ''`) and an all-protocol row
(`protocol = 0`), so the Protocols tab and the page totals read a handful of rows instead of merging
every operation.

**Durable mode.** Tables join migration 7 (unreleased), appended in their own method
(`AnalyticsTables()`) after `NativeDataTypesWithBackups()` so the diff does not overlap M24's
migration 7 edits. A development database that already applied migration 7 needs a reset, as M24.3
notes for its own changes. All SQL in `src/PepperX.Core/Database/Postgresql/Queries/AnalyticsQueries.cs`.

```sql
CREATE TABLE IF NOT EXISTS analytics_rollups (
    tier smallint NOT NULL,                 -- bucket width in minutes: 1, 15, 60, 360
    bucket_utc timestamptz NOT NULL,
    node_id varchar(64) NOT NULL,
    protocol smallint NOT NULL,             -- AnalyticsProtocolEnum; 0 = every protocol (cube row)
    operation varchar(160) NOT NULL,        -- '' = every operation of the protocol (cube row)
    status_class smallint NOT NULL,
    request_count bigint NOT NULL,
    bytes_in bigint NOT NULL,
    bytes_out bigint NOT NULL,
    ttfb_sum_us bigint NOT NULL,
    total_sum_us bigint NOT NULL,
    total_max_us bigint NOT NULL,
    ttfb_histogram bytea NOT NULL,
    total_histogram bytea NOT NULL,
    request_size_histogram bytea NOT NULL,
    response_size_histogram bytea NOT NULL,
    PRIMARY KEY (tier, bucket_utc, node_id, protocol, operation, status_class)
);
CREATE TABLE IF NOT EXISTS analytics_container_rollups (
    tier smallint NOT NULL, bucket_utc timestamptz NOT NULL, node_id varchar(64) NOT NULL,
    container_id varchar(64) NOT NULL, protocol smallint NOT NULL,
    request_count bigint NOT NULL, error_count bigint NOT NULL,
    bytes_in bigint NOT NULL, bytes_out bigint NOT NULL,
    total_sum_us bigint NOT NULL, total_histogram bytea NOT NULL,
    PRIMARY KEY (tier, bucket_utc, node_id, container_id, protocol)
);
CREATE TABLE IF NOT EXISTS analytics_samples (
    tier smallint NOT NULL, bucket_utc timestamptz NOT NULL,
    scope_node_id varchar(64) NOT NULL,     -- '' = cluster scope
    metric smallint NOT NULL,               -- AnalyticsGaugeEnum
    dimension varchar(160) NOT NULL DEFAULT '',   -- protocol, container id, or value type
    value_last bigint NOT NULL, value_min bigint NOT NULL, value_max bigint NOT NULL,
    value_sum bigint NOT NULL, sample_count int NOT NULL,
    PRIMARY KEY (tier, bucket_utc, scope_node_id, metric, dimension)
);
CREATE TABLE IF NOT EXISTS analytics_dimension_counts (
    tier smallint NOT NULL, bucket_utc timestamptz NOT NULL, node_id varchar(64) NOT NULL,
    kind smallint NOT NULL,                 -- StatusCode, RespErrorKind, Client
    protocol smallint NOT NULL, value varchar(160) NOT NULL, count bigint NOT NULL,
    PRIMARY KEY (tier, bucket_utc, node_id, kind, protocol, value)
);
CREATE TABLE IF NOT EXISTS analytics_slow_requests (
    id varchar(64) PRIMARY KEY, node_id varchar(64) NOT NULL, created_utc timestamptz NOT NULL,
    protocol smallint NOT NULL, operation varchar(160) NOT NULL, container_id varchar(64),
    object_key bytea,                       -- only with Analytics.CaptureKeys; bytes per M24
    status_class smallint NOT NULL, status_code int NOT NULL,
    ttfb_us bigint NOT NULL, total_us bigint NOT NULL, bytes_in bigint NOT NULL, bytes_out bigint NOT NULL,
    client varchar(160)
);
CREATE INDEX IF NOT EXISTS ix_analytics_slow_created ON analytics_slow_requests (created_utc DESC);
CREATE TABLE IF NOT EXISTS analytics_top_keys (
    tier smallint NOT NULL, bucket_utc timestamptz NOT NULL, node_id varchar(64) NOT NULL,
    container_id varchar(64) NOT NULL, object_key bytea NOT NULL,
    count bigint NOT NULL, error_bound bigint NOT NULL,
    PRIMARY KEY (tier, bucket_utc, node_id, container_id, object_key)
);
```

- **Writes.** Each flush is one transaction per node: `INSERT ... ON CONFLICT DO UPDATE` that replaces
  the open buckets' values (only the owning node writes rows with its `node_id`, so a replace is safe
  and there are no cross-node conflicts). Rows are sent as arrays through `unnest`, one statement per
  table. At 200 active series that is about 3,200 row upserts a minute per node.
- **Restart.** On start, a node reads back its own rows for the open bucket of each tier and seeds the
  flusher, so a restart mid-hour neither drops nor double counts (T-ANL-34).
- **Cluster view.** Queries read every node's rows and merge histograms in C#; percentiles of the
  merge equal percentiles of the union. `node` filters to one node. Each response lists
  `Nodes[]` with `NodeId`, `LastFlushUtc` (the newest 1-minute bucket of that node), and `IsAlive`
  (from the `nodes` heartbeat); `Partial` is true when a live node's last flush is older than two
  flush intervals, or when the window starts before the tier's retention.
- **Cluster-scope gauges** (capacity of the shared database, container and object counts,
  multipart uploads) are sampled by one node only: the live node with the lowest id in `nodes`. If it
  dies, the next takes over within one heartbeat interval. Node-scope gauges (disk of that node's
  extent volume, connections) are sampled by every node.
- **Pruning** by `JanitorService` per tier, beside the request history prune, with
  `DELETE ... WHERE tier = @t AND bucket_utc < @cutoff` (the primary key's leading columns), in batches.
- **Memory mode.** `MemoryAnalyticsStore` holds the same rows per tier in sorted bucket lists. It
  estimates its own size (fixed row overhead plus encoded histogram bytes) and enforces
  `Analytics.MemoryMaxBytes` (default 64 MiB, 1 MiB to 4 GiB): when over, it drops the oldest 1-minute
  buckets first, then the oldest 15-minute, then hour, then six-hour, so long ranges survive longest.
  The size is reported as `AnalyticsBytes` and `AnalyticsMaxBytes` in `MemoryStatisticsResponse`,
  beside `RequestHistoryEntries`, and is never counted against `MaxMemoryBytes`: analytics cannot cause
  an eviction or an OOM refusal. Analytics in Memory mode is lost on restart, like the data (D14).
  Sizing: 50 active series at about 350 bytes a row for 26 hours of minutes is about 27 MB; the coarser
  tiers add under 10 MB.
- **New interface, not a change to an old one.** `IAnalyticsStore` (`WriteAsync`, `ReadRollupsAsync`,
  `ReadContainerRollupsAsync`, `ReadSamplesAsync`, `ReadDimensionCountsAsync`, `ReadSlowRequestsAsync`,
  `ReadTopKeysAsync`, `PruneAsync`, `ResetAsync`, `SizeBytesAsync`) with `MemoryAnalyticsStore` and
  `PostgresqlAnalyticsStore`, chosen in `PepperXServer` by mode. `IMetadataDatabaseDriver` keeps its
  shape. `IMultipartMethods` gains `ListActiveUploadsAsync(int maxUploads, CancellationToken)` with a
  default implementation over `ListActiveUploadIdsAsync` and `ReadUploadAsync` (Progress Log note, §9).

### M25.5 Sampled gauges

`AnalyticsSampler` runs every `Analytics.SampleIntervalSeconds` (default 60, 10 to 3,600) and folds each
reading into the open bucket of every tier as last, min, max, sum, and count. Readings come from
counters and statistics that already exist; nothing new runs on a request path.

| Gauge (`AnalyticsGaugeEnum`) | Dimension | Scope | Source |
|---|---|---|---|
| `Connections` | protocol | node | RESP `_States.Count`; WebSocket connected clients; MCP HTTP `GetActiveSessions().Count`; MCP TCP `GetConnectedClients().Count` |
| `ConnectionsPeak`, `ConnectionsOpened`, `ConnectionsClosed` | protocol | node | Counted by the recorder on connect and disconnect events, so the peak inside an interval is exact rather than sampled |
| `WebsocketSubscriptions` | none | node | `_Subscriptions` |
| `MultipartUploadsActive`, `MultipartStagedBytes` | container | cluster | `ListActiveUploadsAsync` and part sizes |
| `MultipartInitiated`, `Completed`, `Aborted`, `Expired` | none | node | Counted by `MultipartUploadService` and the janitor's purge |
| `ContainerCount`, `ObjectCount` | none | cluster | `StatisticsService` |
| `ContainerObjects`, `ContainerBytes` | container (top `MaxContainers` by bytes, rest `(other)`) | cluster | `ReadAllStatisticsAsync` (Durable), `MemoryContainerUsage` (Memory: keys and `AccountedBytes`) |
| `KeysByType` | value type | cluster | `KeysByType` |
| `DiskTotalBytes`, `DiskFreeBytes` | none | node | `_Storage.GetCapacityAsync` (Durable) |
| `DatabaseBytes` | none | cluster | `GetDatabaseSizeBytesAsync` (Durable) |
| `MemoryLimitBytes`, `MemoryUsedBytes`, `MemoryRssBytes` | none | node | `MemoryStatisticsResponse` (Memory) |
| `KeyspaceHits`, `KeyspaceMisses`, `EvictedKeys`, `ExpiredKeys`, `ExpiredFields`, `OomRejections` | none | node | Memory counters, stored as deltas per interval |
| `CacheHits`, `CacheMisses`, `CacheEvictions` | container | node | Durable per-container cache (`ContainerCacheResponse` counters), as deltas |
| `ExpirySwept`, `ExpiredOnRead` | none | node | New read-only counters on `ExpirySweeperService` and `ObjectReadService` next to the existing telemetry calls |

Disk gauges are per node and never summed: two Durable nodes may or may not share one extent volume,
and PepperX cannot tell. The capacity tab shows each node's volume separately.

### M25.6 REST API and OpenAPI

All routes are `GET` under `/v1.0/admin/analytics` (the admin family, like `/admin/stats` and
`/admin/memory`), tag **Analytics** in `AnalyticsOpenApi.cs` with parameter docs, response schemas, and
an example per route. JSON is PascalCase like every other PepperX body.

**Common query parameters:**

| Parameter | Values | Notes |
|---|---|---|
| `range` | `hour`, `day`, `week`, `month` | Default `day`. Picks the tier and bucket in the table above |
| `fromUtc`, `toUtc` | ISO-8601 | Instead of `range` (both at once is `400`). Bucket = the smallest of 1, 15, 60, 360 minutes giving at most 360 points; raised to the next tier if the window starts before the finer tier's retention. More than 1,000 points is `400` |
| `bucketMinutes` | 1, 15, 60, 360 | Optional override, validated against the window and retention |
| `protocol` | `Rest`, `S3`, `Resp`, `Websocket`, `McpHttp`, `McpTcp`; comma-separated | Filter |
| `operation` | operation name; comma-separated | Filter (case-insensitive for RESP) |
| `container` | container name | Filter; resolved to its id |
| `node` | node id | Filter; Durable only |
| `statusClass` | `Success`, `ClientError`, `ServerError` | Filter |
| `groupBy` | `none`, `protocol`, `operation`, `container`, `node`, `statusClass`, `commandFamily` | `commandFamily` groups RESP commands by their data-type ACL category (`@string`, `@hash`, ...), derived at query time |
| `top` | 1 to 50, default 8 | Groups past `top` (by request count) are merged into one `(other)` group, so groups always sum to the total |
| `latency` | `ttfb`, `total` | Default `total` |
| `excludeBlocking` | `true`/`false` | Default `true`: `@blocking` RESP commands leave latency percentiles (still counted) |

**Routes and responses** (every response also carries `Mode`, `FromUtc`, `ToUtc` (aligned),
`BucketMinutes`, `Resolution` (`Minute`, `QuarterHour`, `Hour`, `SixHour`), `Partial`, and `Nodes[]`):

1. `GET /v1.0/admin/analytics/series?metric=requests|errors|latency|throughput` returns
   `AnalyticsSeriesResponse`: `Metric`, `Latency`, `Totals` (`AnalyticsSummary`), `Series[]`
   (`AnalyticsSeries`: `Name`, `Protocol`, `Operation`, `ContainerName`, `NodeId`, `StatusClass`, each
   null unless grouped by it, and `Points[]`). Every bucket in the window is present (empty buckets
   are zeros), and the last point carries `Open: true` while its bucket is still filling.
   `AnalyticsPoint`: `BucketStartUtc`, `Count`, `SuccessCount`, `ClientErrorCount`, `ServerErrorCount`,
   `ErrorRate`, `RequestsPerSecond`, `BytesIn`, `BytesOut`, `BytesInPerSecond`, `BytesOutPerSecond`,
   and for `metric=latency` `AverageMs`, `P50Ms`, `P95Ms`, `P99Ms`, `P999Ms`, `MaxMs` (null when
   `Count` is 0), plus `Open`.
   `AnalyticsSummary`: `Count`, `ErrorRate`, `PeakRequestsPerSecond`, `PeakBucketStartUtc`, `BytesIn`,
   `BytesOut`, `TtfbAverageMs`, `TtfbP50Ms`, `TtfbP95Ms`, `TtfbP99Ms`, `TtfbP999Ms`, `TotalAverageMs`,
   `TotalP50Ms`, `TotalP95Ms`, `TotalP99Ms`, `TotalP999Ms`, `TotalMaxMs`.
2. `GET /v1.0/admin/analytics/breakdown?groupBy=...&orderBy=count|errors|errorRate|p99|bytes&limit=50`
   returns `AnalyticsBreakdownResponse`: `Rows[]` of `AnalyticsBreakdownRow`: `Protocol`, `Operation`,
   `ContainerName`, `NodeId`, `StatusClass`, `Count`, `SharePercent`, `ClientErrorCount`,
   `ServerErrorCount`, `ErrorRate`, `BytesIn`, `BytesOut`, `RequestBytesAverage`, `RequestBytesP95`,
   `ResponseBytesAverage`, `ResponseBytesP95`, `Ttfb` and `Total` (each an `AnalyticsLatencyStats`:
   `AverageMs`, `P50Ms`, `P95Ms`, `P99Ms`, `P999Ms`, `MaxMs`), `TotalMeasured`, `BytesMeasured`.
   `groupBy=statusCode` and `groupBy=client` read `analytics_dimension_counts` and return `Value` and
   `Count` only.
3. `GET /v1.0/admin/analytics/histogram?measure=ttfb|total|requestBytes|responseBytes` returns
   `AnalyticsHistogramResponse`: `Measure`, `Unit` (`ms` or `bytes`), `Count`, `Bins[]` of
   `AnalyticsHistogramBin` (`LowerBound`, `UpperBound`, `Count`), adjacent empty bins coalesced, at
   most 120 bins.
4. `GET /v1.0/admin/analytics/gauges?metric=<AnalyticsGaugeEnum>[,...]&groupBy=none|protocol|container|node|valueType`
   returns `AnalyticsGaugeResponse`: `Series[]` of `AnalyticsGaugeSeries` (`Metric`, `Dimension`,
   `NodeId`, `Points[]` of `AnalyticsGaugePoint`: `BucketStartUtc`, `Last`, `Min`, `Max`, `Average`,
   `SampleCount`; `SampleCount: 0` means no reading, which the dashboard draws as a gap, not a zero),
   and for capacity metrics `Projection` (`AnalyticsCapacityProjection`: `GrowthBytesPerDay`,
   `ProjectedFullUtc`, null when flat or shrinking; extra E8).
5. `GET /v1.0/admin/analytics/live` returns `AnalyticsLiveResponse`, read now rather than from rollups:
   `Connections[]` (`AnalyticsConnectionCount`: `Protocol`, `NodeId`, `Current`, `PeakLastHour`),
   `WebsocketSubscriptions`, `RespClients[]` (`AnalyticsClientGroup`: `Client` (lib-name or
   `unknown`), `Connections`, `CommandsPerSecond`), `MultipartUploads[]` (`AnalyticsUploadInfo`:
   `UploadId`, `ContainerName`, `Key`, `KeyBase64`, `InitiatedUtc`, `ExpiresUtc`, `PartCount`,
   `StagedBytes`; at most `maxUploads`, default 200), `MultipartUploadCount`, and `Capacity`
   (`AnalyticsCapacityNow`: `DiskTotalBytes`, `DiskFreeBytes`, `DatabaseBytes`, `MemoryLimitBytes`,
   `MemoryUsedBytes`, `LogicalBytes`, `ContainerCount`, `ObjectCount`). In Durable mode the connection
   counts are this node's live values plus the other nodes' latest samples (no cross-node call).
6. `GET /v1.0/admin/analytics/slow-requests?limit=100` returns `AnalyticsSlowRequestPage`: `Entries[]`
   of `AnalyticsSlowRequest` (`Id`, `NodeId`, `CreatedUtc`, `Protocol`, `Operation`, `ContainerName`,
   `Key`, `KeyBase64`, `StatusClass`, `StatusCode`, `TtfbMs`, `TotalMs`, `BytesIn`, `BytesOut`, `Client`).
7. `GET /v1.0/admin/analytics/top-keys?container=&limit=20` returns `AnalyticsTopKeysResponse`:
   `Applicable` (false while `CaptureKeys` is off, as `/admin/memory/top-keys` does on Durable),
   `SampleRate`, `Keys[]` of `AnalyticsTopKey` (`ContainerName`, `Key`, `KeyBase64`, `EstimatedCount`,
   `ErrorBound`).
8. `GET /v1.0/admin/analytics/catalog` returns `AnalyticsCatalog`: `Enabled`, `Protocols[]`,
   `Operations[]` seen in the window (`Protocol`, `Operation`, `Count`), `Containers[]`, `Nodes[]`,
   `Tiers[]` (`BucketMinutes`, `RetentionHours`, `OldestBucketUtc`), `StoredBytes`, `MaxBytes`
   (Memory), `Series`, `OverflowedSeries`, `Settings` (the `AnalyticsSettingsView`). The dashboard
   fills its filter lists from it.
9. `DELETE /v1.0/admin/analytics?confirm=true` clears every tier on every node (Durable) or the node
   (Memory); without `confirm`, `400` with `ConfirmationRequired`. Returns `DeletedRows`.

Errors use the existing `ApiErrorEnum` and `RouteHelpers` mapping (`400 BadRequest` with the parameter
named). While `Analytics.Enabled` is false, routes still answer from whatever is stored, with
`Enabled: false` in the catalog.

**Contract clarifications (2026-12-06, from building the clients against this section).** These are
binding for M25-06 to M25-08 and the server tests:

1. Breakdown rows carry a string `Value` (the status code, client name, or other group value) beside
   their numeric fields.
2. Query parameters: `top` (1 to 50, default 8) caps the groups of a series; `limit` caps the rows of
   breakdown, slow-requests, and top-keys. Slow-requests and top-keys accept the `protocol`,
   `operation`, `container`, and `node` filters; gauges accept `groupBy=container|node`.
3. The WebSocket `Analytics` operation takes the REST query names and values as body fields; a
   multi-valued filter is a comma-joined string, as in the query string.
4. MCP `pepperx_analytics` `view` values are camelCase: `series`, `breakdown`, `histogram`, `gauges`,
   `live`, `slowRequests`, `topKeys`, `catalog`.
5. Every response except `live` carries the window fields (`Mode`, `FromUtc`, `ToUtc`,
   `BucketSeconds`, `Resolution`, `Nodes`, `Partial`); `live` carries `Mode`, `Nodes`, and `AsOfUtc`.
6. `ErrorRate` is a fraction from 0 to 1; `SharePercent` is 0 to 100.
7. Catalog: `Containers` is a list of objects (`Id`, `Name`); the series count is `SeriesCount`;
   `MaxBytes` is `null` in Durable mode. Mode-specific fields in `live` are `null` in the other mode,
   never `0`.
8. Multipart gauges are named `MultipartInitiated`, `MultipartCompleted`, `MultipartAborted`, and
   `MultipartExpired`.
9. Reset without `confirm=true` is `400` with `"Error": "BadRequest"`.
10. Enum values in responses are PascalCase, as in the rest of the API; "every protocol" is `All`.
11. Top keys: `Applicable` follows `CaptureKeys` (on by default, owner decision 4), so the Postman
    case asserts it against the catalog's `CaptureKeys`, not `false`.
12. `groupBy` accepts `protocol`, `operation`, `container`, `node`, `statusClass`, `statusCode`,
    `client`, and `errorKind` (RESP error prefixes such as `WRONGTYPE`, and S3 error codes).
13. The series route accepts `excludeStatus` (comma-joined status codes, for example `404`), applied
    before aggregation, so charts and tiles agree.
14. Gauge points carry `Sum` beside `Average`, `Min`, `Max`, and `SampleCount`, for counter gauges.
15. The capacity projection is one response-level `Projection` object (fill date, rate, confidence),
    not per series.
16. Gauge and breakdown container dimensions carry both `ContainerId` and `ContainerName`.
17. Catalog `Nodes` entries are objects (`Id`, `Name`, `Live`); `Protocols` are PascalCase strings.
18. Largest payloads are the breakdown route with `orderBy=bytes`; no separate route.
19. `live` reports `RequestHistoryBytes` and `AnalyticsBytes` in Memory mode (`null` in Durable).
20. Peak requests per second per protocol is computed by clients from the grouped series.
21. `live` takes `maxUploads` (default 20, 1 to 100) and no other parameters.
22. On gauges only the `container` and `node` filters apply; `protocol` or `operation` there is refused
    with `400`.
23. Gauge metric names in query parameters are PascalCase, matched case-insensitively.
24. `TotalMeasured` and `BytesMeasured` appear on series groups as well as breakdown rows.

### M25.7 WebSockets and MCP

Admin stats and memory are on both protocols, so analytics is too, with one entry point each:

- WebSocket operation **`Analytics`** (`WsOperationEnum`, next value after `MemoryUpdate`), body
  `WsAnalyticsRequest`: `View` (`Series`, `Breakdown`, `Histogram`, `Gauges`, `Live`, `SlowRequests`,
  `TopKeys`, `Catalog`) and the same fields as the REST query parameters. The `Result` is the REST
  response body for that view. Reset is not offered over WebSockets.
- MCP tool **`pepperx_analytics`** with `view` and the same arguments in camelCase, every schema with
  `additionalProperties: false`; the description explains each view, the ranges, the TTFB definitions,
  and that keys appear only with `CaptureKeys`, so an agent can use it without the docs. Read-only;
  no reset tool.

### M25.8 Settings

`AnalyticsSettings` (`src/PepperX.Core/Settings/AnalyticsSettings.cs`, clamped setters, `Validate`,
`Clone`), block `Analytics` in `pepperx.json`:

| Setting | Default | Range | Live |
|---|---|---|---|
| `Enabled` | `true` | | yes |
| `FlushIntervalSeconds` | 15 | 5 to 60 | yes |
| `SampleIntervalSeconds` | 60 | 10 to 3,600 | yes |
| `MinuteRetentionHours`, `QuarterHourRetentionDays`, `HourRetentionDays`, `SixHourRetentionDays` | 26, 8, 35, 90 | see M25.4 | yes (next prune) |
| `MemoryMaxBytes` | 67108864 | 1 MiB to 4 GiB | yes; Memory mode only |
| `MaxSeries` | 2,000 | 100 to 100,000 | new series only |
| `MaxContainers` | 500 | 10 to 100,000 | new containers only |
| `RecorderStripes` | 0 (auto) | 0, or 1 to 64 rounded to a power of two | restart |
| `ExcludePaths` | `["/v1.0/admin/analytics*"]` | globs, as `RequestHistory.ExcludeBodyPaths` | yes |
| `SlowRequestThresholdMs` | 100 | 1 to 600,000 | yes |
| `SlowRequestMaxPerMinute` | 60 | 0 to 10,000 (0 disables) | yes |
| `SlowRequestRetentionDays` | 7 | 1 to 90; Memory keeps at most 1,000 entries | yes |
| `CaptureKeys` | `true` | | yes |
| `KeySampleRate` | 100 (one in 100) | 1 to 1,000,000 | yes |
| `TopKeysPerContainer` | 32 | 8 to 1,024 | yes |
| `CaptureClients` | `true` | | yes |

Exposure follows M13-04: flat optional fields on `UpdateSettingsRequest` (`AnalyticsEnabled`,
`AnalyticsFlushIntervalSeconds`, ... `AnalyticsCaptureClients`), a block view `Analytics`
(`AnalyticsSettingsView`) on `ServerSettingsResponse`, names such as `Analytics.Enabled` in
`AppliedLive` and `RestartRequired`, the same through WebSocket and MCP settings paths where settings
are exposed today, environment override `PEPPERX_ANALYTICS_ENABLED`, SDK settings models in all three
SDKs, and an Analytics section in the dashboard's Settings view. §4 gains these rows.

### M25.9 Relationship with telemetry and Grafana

- **Different jobs.** Prometheus and Grafana (M15) are the operator's fleet tooling: cumulative
  instruments scraped every few seconds, long retention under Prometheus's control, alerting, and
  correlation with traces and logs. Analytics is built in: it works with no telemetry stack (the
  common case for a single Memory node), it splits latency into first byte and total, it has
  per-container and per-key views Prometheus cannot hold without a cardinality explosion, and it
  covers request history in the same place. The dashboard keeps linking to Grafana; no Grafana
  dashboard is added for analytics data, and Prometheus gains no per-container or per-key labels.
- **They agree on counts.** Analytics counts exactly the requests that `pepperx.http.server.requests`,
  `pepperx.s3.operations`, `pepperx.resp.commands`, `pepperx.ws.operations`, and
  `pepperx.mcp.tool.calls` count (minus `ExcludePaths` and `OPTIONS`), with the same error split.
  T-ANL-62 checks this with a `MeterListener`. Durations differ by definition, and `ANALYTICS.md` and
  `TELEMETRY.md` give the mapping: the Prometheus duration is processing time, at most the analytics
  TTFB.
- **Fixes and additions to telemetry.** REST response sizes are recorded from
  `ResponseEventArgs.ResponseContentLength` (today `-1`). New instruments for the recorder itself:
  `pepperx.analytics.series` (gauge), `pepperx.analytics.recorder.bytes` (gauge),
  `pepperx.analytics.stored.bytes` (gauge), `pepperx.analytics.flushes` (counter, by outcome),
  `pepperx.analytics.flush.duration` (histogram, seconds, with the M15-04 bucket advice),
  `pepperx.analytics.overflow` (counter, by kind: series, container). One "Analytics recorder" row on
  `docker/grafana/dashboards/pepperx-overview.json` for those. No new per-request instrument, so the
  hot path does not pay twice.

### M25.10 Dashboard

**Navigation and routes.** In `components/Sidebar.jsx`, OBSERVABILITY becomes Capacity, **Analytics**
(`/analytics`, `nav.analytics`, a chart icon added to `Icons.jsx`), and Observability. Request History
leaves the sidebar; `/requests` redirects to `/analytics/requests`, keeping its query string, so old
links and the Home chart's bar click (`HomeView.jsx`) still land on the same data. The Capacity page
stays: it shows the present and holds actions (rehydrate); the Analytics capacity tab shows history
and links to it.

Routes in `App.jsx`: `analytics/:tab` with `analytics` redirecting to `analytics/protocols`. Tab keys:
`requests`, `protocols`, `latency`, `errors`, `throughput`, `connections`, `uploads`, `capacity`,
`inventory`, `keyspace` (extra), `hotspots` (extra). An unknown tab falls back to `protocols`.
Range and filters live in the query string (`range`, `from`, `to`, `protocol`, `operation`,
`container`, `node`, `latency`), parsed and written by one hook, `hooks/useAnalyticsParams.js`, with the
`URLSearchParams` pattern from `ObjectsView.jsx` (lines 48 to 59). Switching tabs keeps the query
string, so one deep link pins a tab, a range, and filters: `/analytics/latency?range=week&protocol=Resp&operation=GET`.

**Layout and the shared range control.**

```
PageHeader: Analytics: <current view>                [mode badge] [Grafana link]
AnalyticsToolbar  View [Latency v]  [Hour|Day|Week|Month] [custom window chip x]
                  Protocol  Operation  Container  Node  [filter chips x]
                  [TTFB|Total] (latency view only)   AutoRefresh  Refresh
View content: KPI tiles, charts, tables; every chart reads the toolbar's state
```

- `components/TimeRangeControl.jsx` is extracted from `ActivityChart.jsx` (lines 178 to 190): the
  same `TIME_RANGES`, now an `aria-pressed` button group inside `role="group"` with an `aria-label`
  (not a tablist; Pneuma's `ChartRangeControls.jsx` misuses that role). `ActivityChart` keeps an
  optional built-in control (`showRangeControl`, default true) so Home is unchanged; inside Analytics
  it is always off. The toolbar sits above the view content, outside every chart, and
  every chart in a view takes `from`, `to`, and bucket from it. A bar click or a table row sets the
  custom window or a filter in the URL, shown as a removable chip.
- **View selector (owner decision, replacing a tab row that scrolled sideways).** The eleven views are
  chosen with one labelled native `<select>` ("View") at the start of the toolbar row, on the same row
  as the range control and outside every chart, with the views grouped by `<optgroup>`: Traffic
  (Request history, Requests by protocol, Throughput and payloads), Performance (Latency, Error rates),
  Resources (Active connections, Multipart uploads, Capacity, Containers and objects), and Insights
  (Keyspace, Hot spots). The view stays in the route (`/analytics/:tab`); changing it navigates and
  keeps the query string, and back and forward work. The page heading names the current view and the
  content region is labelled by it. No width scrolls horizontally. Only the active view mounts; each
  is `React.lazy`.
- **Filters apply to every chart.** Each chart's request carries every toolbar filter that applies to
  it (`protocol`, `operation`, `container`, `node`, `excludeStatus`), and selected filters show as
  clearable chips and live in the URL. Gauge charts accept only `container` and `node`; where the
  toolbar has a protocol or operation set, those charts say that it does not apply instead of ignoring
  it silently. The development mock applies filters exactly as the server will.
- **Per-node charts take a node selector** (owner decision). A chart that has one series per node,
  such as "Disk used and free", has a labelled node `<select>` whose first option, **All**, shows the
  combined totals across every node (the sum per bucket), followed by one option per node (marked when
  not live); it writes the same `node` URL parameter as the toolbar's Node filter, so the two always
  agree. The title names the selected node or "All nodes". In Memory mode there is one node and no
  selector.
- **Every chart has a share menu** (owner decision): an icon button in `ChartFrame`'s header
  (`aria-haspopup="menu"`, arrow keys, Escape returns focus) offering **Download CSV** (the rows of
  the chart's data table as displayed, RFC 4180, UTF-8 with a BOM, ISO 8601 UTC timestamps, raw
  numbers with units in the headers) and **Download PNG** (the SVG with the current theme's computed
  styles inlined, drawn at least at 2x with a caption naming the chart, range, and filters), each where
  it applies. Downloads use a `Blob`, an object URL, and a temporary `<a download>`, never the Web
  Share API or the clipboard, so they work over http and https on any host, localhost or not. Files
  are named `pepperx-<view>-<chart>-<range>-<yyyyMMdd-HHmmss>.csv|png`.
- `AnalyticsToolbar.jsx`: the range control, filters filled from `/catalog` (Node only in Durable
  mode), `AutoRefresh` with key `analytics` (existing component, default 30 s), and a refresh button.
  Refresh skips a tick while the previous load is still running, as Pneuma's
  `AutoRefreshControl.jsx` does with `busyRef`, and every load goes through `hooks/useAsync.js` so a
  slow response never overwrites a newer one.

**Charts** (hand-rolled SVG, no new dependency, following `ActivityChart.jsx` and
`values/LineChart.jsx`, fixed viewBox with `width="100%"`):

- `ChartFrame.jsx`: a `<figure>` with title, legend, the chart, `<figcaption>`; loading, empty, and
  error states from `EmptyState.jsx` (`LoadingState`, `EmptyState`, `ErrorBanner` with retry); a
  "Show data table" toggle that renders the same points in `DataTable`; and an aria summary sentence
  built from the data ("Requests by protocol, last day in 15-minute buckets: 1.2 million requests,
  peak 1,240 per second at 14:15, RESP 82%."). Empty states distinguish "analytics is disabled" (link
  to Settings), "no requests in this window", "older than retention" (`Partial`), "not applicable in
  this mode", and gaps (`SampleCount: 0`) from real zeros, as Armada's `UsageOverTimeChart.tsx` does.
- `StackedBarChart.jsx` (N series per bucket; generalizes `ActivityChart`'s success/failure stack),
  `MultiLineChart.jsx` (percentile lines p50, p95, p99, p99.9 and a dashed average; generalizes
  `LineChart.jsx`'s `chartGeometry`; optional reference line for a limit), `HistogramChart.jsx`
  (log-scale bins), `StackedAreaChart.jsx` (used versus free capacity). Data points are focusable with
  arrow-key movement and an HTML tooltip with `role="tooltip"` (Armada `UsageOverTimeChart.tsx`, lines
  217 to 260 and 489), so the charts do not depend on a mouse.
- Colors: `--color-chart-1..4` exist in `src/index.css` (light lines 38 to 42, dark 104 to 108); add
  `--color-chart-5..8` in both themes, and a fixed protocol-to-color map so REST, S3, RESP, WebSocket,
  MCP HTTP, and MCP TCP keep their colors on every tab. Lines also differ by dash pattern, and every
  chart has its table, so color never carries meaning alone.

**Tabs.**

| Tab | Contents |
|---|---|
| Request history | Today's `RequestHistoryView` as a panel: metric grid, `ActivityChart` (range control off), filters, table, detail modal, bulk delete. The toolbar's range and custom window replace its own `rangeId` state (line 51) and its from/to fields; method, status, and path filters stay in the tab. Protocol and container filters are disabled with a tooltip ("Request history records REST requests") |
| Requests by protocol | Stacked bars of requests per bucket by protocol; toggle requests or bytes; table by protocol (count, share, average and peak requests per second, error rate); RESP command family mix (extra E4) |
| Latency | KPI tiles (avg, p50, p95, p99, p99.9 for the selected measure); percentile lines over time; small multiples of p99 per protocol; table by API (count, TTFB and total each with avg, p50, p95, p99, p99.9, max), sortable, a row click sets the `operation` filter; latency distribution histogram (extra E9) |
| Error rates | Stacked client and server errors per bucket with an error-rate line; tables by protocol and by API (errors, error rate); status codes and RESP error kinds (extra E1); "hide 404" toggle |
| Throughput and payloads | Bytes in and out per second by protocol; requests per second; request and response size histograms; per-API average and p95 sizes; largest payloads |
| Active connections | Connections per protocol over time (last and peak), opened and closed per bucket; live table per protocol and node; RESP clients by library and WebSocket subscriptions (extra E7) |
| Multipart uploads | Active uploads and staged bytes over time; initiated, completed, aborted, expired per bucket; live list (container, key, upload id, initiated, expires, parts, bytes) linking to `/uploads?container=` |
| Capacity | Durable: each node's disk used and free (stacked area), database size, logical bytes by container (top 8 and other), projected full date (extra E8). Memory: used against `MaxMemoryBytes` (limit line), RSS, bytes by container; analytics and request-history overhead shown separately, as the server reports it |
| Containers and objects | Container count and object (key) count over time; objects and bytes by container; keys by value type over time |
| Keyspace (extra) | Memory: hit ratio, hits and misses, evictions, expired keys and fields, OOM refusals per bucket. Durable: per-container cache hit ratio (strings only, D21), expiry sweeper deletions, expirations on read |
| Hot spots (extra) | Top containers by requests, bytes, and errors; top keys (when `CaptureKeys` is on; otherwise an explanation with a link to Settings); slow requests; clients |

Keys display through M24's `formatKey(key, keyBase64)` with its binary and empty-key badges.

**i18n, themes, tests.** Every string under `analytics.*` (`analytics.tabs.*`, `analytics.filters.*`,
`analytics.metrics.*`, `analytics.empty.*`, `analytics.aria.*`, `analytics.settings.*`) in all six
locale files (`src/i18n/{en,es,fr,de,zh,ja}.json`), counts with `_one`/`_other` and `{{count, number}}`;
the existing key parity test in `components/__tests__/components.test.jsx` (lines 90 to 124) covers
them. Formatters in `hooks/useFormatters.js` gain latency with automatic units (µs, ms, s), rates per
second, and percent with one decimal. Both themes use tokens only. Vitest cases use the
`routedFetch` and `renderWithApp` helpers in `datatypes.components.test.jsx` (lines 36 to 91). The
Playwright scripts `qa/visual.mjs` (routes at lines 18 to 35) and `qa/locales.mjs` (lines 15 to 25)
list routes by hand, so each tab gets an entry (`['analytics-latency', '/analytics/latency?range=day']`,
and so on), and `qa/modals.mjs` gains a tab keyboard check. Sweeps run in both modes, both themes, and
six locales.

### M25.11 SDKs, Postman, documentation

- **SDKs** (REST and WebSockets, as M17). C# (`sdk/csharp/src/PepperX.Sdk`): `AnalyticsQuery`
  (range or from/to, bucket, filters, groupBy, top, latency, excludeBlocking), and on
  `PepperXRestClient` `AnalyticsSeriesAsync`, `AnalyticsBreakdownAsync`, `AnalyticsHistogramAsync`,
  `AnalyticsGaugesAsync`, `AnalyticsLiveAsync`, `AnalyticsSlowRequestsAsync`, `AnalyticsTopKeysAsync`,
  `AnalyticsCatalogAsync`, `ResetAnalyticsAsync(bool confirm)`, the same reads on
  `PepperXWebsocketClient` through the `Analytics` operation, and the models of M25.6 with enums
  `AnalyticsProtocolEnum`, `AnalyticsRangeEnum`, `AnalyticsMetricEnum`, `AnalyticsGroupByEnum`,
  `AnalyticsStatusClassEnum`, `AnalyticsLatencyMeasureEnum`, `AnalyticsGaugeEnum`,
  `AnalyticsResolutionEnum`, plus `KeyBytes` on the key-bearing models (M24.7). Python
  (`sdk/python/pepperx/rest.py`, `websocket.py`, `models.py`): `analytics_series(...)` and the rest in
  snake_case, models with `key` and `key_bytes`. JavaScript (`sdk/js/src/client.ts`, `websocket.ts`,
  `types.ts`, `mappers.ts`): `analyticsSeries(query)` and the rest, typed, with `keyBytes`. Settings
  models gain the Analytics fields. Tests against a Durable and a Memory node; a short "watch your
  traffic" example in each SDK README.
- **Postman** (`postman/PepperX.postman_collection.json`): folder **Analytics** under REST, after
  Request history: catalog, series for each metric and each range, a custom from/to window, breakdown
  by operation and by status code, histogram, gauges for connections and capacity, live, slow
  requests, top keys (asserting `Applicable: false` by default), the `400` cases (range with from/to,
  too many points, unknown metric), and reset without and with `confirm` (last, like restart). Each
  request has a saved example and `pm.test` assertions on shape and on `Mode`-dependent fields; Newman
  green against a Durable stack and a Memory node.
- **Documentation**: **`ANALYTICS.md`** (new): what is recorded and what is not, the TTFB table per
  protocol with its limits, status classes, tiers, retention and resolution, percentile accuracy
  (3.2%), Memory bounds and why they do not count against `MaxMemoryBytes`, cluster aggregation and
  `Partial`, privacy (`CaptureKeys`, `CaptureClients`, no bodies), settings, every route with curl,
  the WebSocket and MCP forms, the difference from Grafana and the duration mapping, measured
  overhead from M25-17, and troubleshooting. Updates: `REST_API.md` (an Analytics section linking to
  `ANALYTICS.md`), `WEBSOCKETS_API.md` (`Analytics`), `MCP_API.md` (`pepperx_analytics`), `TELEMETRY.md`
  (relationship, new instruments, REST response size now recorded), `MEMORY_MODE.md` (analytics memory
  is separate and lost on restart), `dashboard/README.md` and `dashboard/qa/README.md` (the page and
  the sweep routes), the SDK READMEs, `README.md` (one Capabilities line), `CHANGELOG.md` 0.2.0 (Added:
  analytics; Changed: Request History moved into Analytics with a redirect, REST response size metric
  recorded). Humanizer pass; no em-dashes.

### M25.12 Extras beyond the owner's list

Each is cheap given the rollups, or opt-in where it is not.

| # | Extra | Why it earns its place | Cost |
|---|---|---|---|
| E1 | Status code and RESP error kind distribution (Errors tab) | "Errors went up" is not actionable; "409s on PUT" or "WRONGTYPE on HGET" is | `analytics_dimension_counts`, capped at 64 values per bucket |
| E2 | Top containers by requests, bytes, errors (Hot spots) | Finds the tenant or workload behind a spike | Container rollups, already needed for the container filter |
| E3 | Top keys by traffic (Hot spots), on by default with `CaptureKeys` | Hot keys are the classic Redis performance problem | Space-Saving sketch per container on a 1-in-`KeySampleRate` sample; the sampled path may allocate (key copy), which is why it is off by default; keys are user data |
| E4 | RESP command family mix (Protocols tab) | Shows which data types carry the load | None stored: derived from the command table's ACL categories at query time |
| E5 | Keyspace hit ratio, evictions, expirations (Memory) and cache hit ratio (Durable) (Keyspace tab) | The first questions about a cache | Deltas of counters that exist |
| E6 | Slow requests (Hot spots) | Percentiles say that something was slow; this says what | Rate-limited ring (Memory) or table (Durable); keys only with `CaptureKeys` |
| E7 | Clients: RESP `lib-name`, HTTP `User-Agent` product token, MCP client name (Connections and Hot spots) | Tells an operator which application changed behavior | `analytics_dimension_counts`, capped at 32 per bucket, `CaptureClients` to turn off |
| E8 | Capacity projection (Capacity tab) | "Full in 12 days" is what capacity history is for | Least-squares slope over the window, server-side |
| E9 | Latency and payload size distributions (Latency, Throughput tabs) | Percentiles hide bimodal shapes | Histograms already stored |
| E10 | Node split (every tab, Durable) | Two nodes behind a balancer should look alike; when they do not, it shows | `groupBy=node`, rows already per node |

### M25.13 Conflicts with M21 and M24

- **M21** (`worktree-agent-a965d6bafa75a7a2c`, now at `3fffbdf`): it rewrites `PumpAsync` in
  `RespProtocolHandler.cs` (reply batching into an `ArrayBufferWriter`, `Flush`), changes
  `RespOutbound.cs`, adds `RespCommandNames` (interned command names), and changes `MemoryStore.cs`,
  `MemoryEvictor.cs`, `ObjectEventBus.cs`, and `Test.Performance` (`Program.cs`, `PerfOptions.cs`,
  `WorkloadCatalog.cs`, `AllocationSampler.cs`). The RESP hook (reply-ready and flush timestamps)
  only makes sense on M21's batching, so **merge M21 first**; M25-01, M25-02, M25-04, the dashboard,
  SDK, and docs tracks can start before. Analytics keeps out of `MemoryStore.cs` and
  `MemoryEvictor.cs`: its bytes are read from `MemoryAnalyticsStore` by `StatisticsService` and
  `MemoryStatisticsResponse`, not stored on the store. M25-17 adds an `--analytics on|off` option to
  M21's harness and reuses its `AllocationSampler`.
- **M24**: keys in analytics output (top keys, slow requests, the live upload list) follow M24.6's
  `Key`/`KeyBase64` rule through `RedisKeyJsonConverter` (M24-01) and are stored as `bytea`, matching
  M24-04. The dashboard uses M24's `formatKey`. Both phases add to migration 7; analytics adds only new
  tables in a separate method and never touches `extents`, so the edits do not overlap. If M24-07 has
  not landed, the key-bearing outputs (E3, E6, the upload list) wait for it; everything else does not.
- **Shared files** with other open work: `PepperXServer.cs` (wiring and the shared route normalizer),
  `S3ProtocolHandler.cs`, `WebsocketProtocolHandler.cs`, `McpProtocolHandler.cs`, `JanitorService.cs`,
  `UpdateSettingsRequest.cs`, `ServerSettingsResponse.cs`, `SettingsUpdateService.cs`, `api.js`,
  `Sidebar.jsx`, `App.jsx`, the six locale files, and the Postman collection. Additions only, each in
  its own region.

### M25.14 Risks and owner decisions

Risks:

1. **Hot-path overhead in Memory mode.** Mitigated by the allocation-free recorder, striping, and a
   measured gate (M25-17: under 2% throughput, no change in allocated bytes per operation). If the gate
   fails, the fallback is to record RESP TTFB only and take total from the flush per batch, not per
   command.
2. **Library hooks behave differently than their docs say** (Watson `ResponseStarting`, Voltaic
   `ResponseSent` correlation). M25-03 starts with a spike; where a hook is missing, TTFB falls back to
   the first `Send` call (REST, S3) or to handler completion (MCP), and `TotalMeasured` or
   `BytesMeasured` say so in every response.
3. **Durable write load.** About 3,200 small upserts a minute per node at 200 series; measured in M25-17
   on the two-node stack; `FlushIntervalSeconds` raises the interval if needed.
4. **Cardinality.** Operations come from fixed tables; containers and dimension values are capped with
   `(other)`; keys are sampled and capped.
5. **Privacy.** No bodies and no headers. Keys are captured by default; `CaptureKeys = false` removes them from every analytics output and stops storing them; client names can be turned off.

Owner decisions (decided 2026-12-06):

1. **Navigation:** Request History leaves the sidebar and becomes the first Analytics tab;
   `/requests` redirects there.
2. **On by default**, subject to the M25-17 overhead gate (if the gate fails, it ships off by default).
3. **Defaults accepted:** `MemoryMaxBytes` 64 MiB outside `MaxMemoryBytes` (as D24), retention 26 hours,
   8 days, 35 days, 90 days.
4. **Keys: captured by default** (`CaptureKeys` default `true`), with the ability to turn it off. The
   key-sampling path for top keys may allocate, so it is measured by the M25-17 gate with capture on.
5. **Route family:** `/v1.0/admin/analytics`.
6. **Migration 7** (unreleased).
7. **MCP limits accepted:** for MCP, time to first byte equals handler completion; no Voltaic change.

### M25.15 Order, size, and parallel tracks

Sizes are agent-days for one agent, including tests.

| Step | Depends on | Size | Track |
|---|---|---|---|
| M25-01 histograms, codec, sketch, enums, settings | none | 0.75 | Serial |
| M25-02 recorder, registry, flusher, Memory store with bounds | 01 | 1.25 | Serial |
| M25-03 protocol hooks (REST, S3, WebSockets, MCP; RESP after M21) | 02, M21 merged | 1.5 | A |
| M25-04 Durable store, migration 7 tables, queries, election, pruning | 02 | 1.25 | B |
| M25-05 gauge sampler and new counters | 02 | 0.75 | B |
| M25-06 query service (tiers, merge, top-N, percentiles, cluster, projection) | 02 (Memory), 04 (Durable) | 1.0 | B |
| M25-07 REST routes, OpenAPI, settings API, stats fields | 06 | 0.75 | B |
| M25-08 WebSocket `Analytics`, MCP `pepperx_analytics` | 07 | 0.5 | B |
| M25-09 telemetry instruments, response size fix, Grafana row | 03 | 0.25 | A |
| M25-10 dashboard foundation (range control, tabs, toolbar, URL state, chart kit, colors) | contract in M25.6 | 1.5 | D |
| M25-11 dashboard tabs and Settings section | 10 | 2.0 | D |
| M25-12 dashboard i18n, vitest, Playwright sweeps | 11, server from 07 | 1.0 | D |
| M25-13 SDKs (one agent per language possible) | contract in M25.6 | 1.25 | E |
| M25-14 Postman folder, Newman | 07 | 0.25 | F |
| M25-15 documentation | 07 | 0.75 | F |
| M25-16 server suites T-ANL (unit cases from 01; per-target and 2N as steps land) | 01 onward | 1.25 | C |
| M25-17 performance gate with the M21 workloads | 03, 04 | 0.5 | Serial |
| M25-18 extras needing keys (E3, E6 keys, upload list keys), full regression | M24-07, all | 0.5 | Serial |

M25-01 and M25-02 define the recorder and store contracts and run on one agent. Then A (protocol
files), B (`Database/Postgresql/**`, `Core/Analytics` queries, `Api/Rest`, WebSocket and MCP admin
paths), and C (new suites in `Test.Shared`) run in parallel; A and B meet only in `PepperXServer.cs`
wiring, which B owns. D, E, and F work from the contract in M25.6 and verify against a server built
from B. About 17 agent-days in total, about 6 elapsed with five agents.

---

- [x] **M25-01** `AnalyticsHistogram` (log-linear, 16 sub-buckets per octave, 560 buckets, midpoint
  percentiles, exact sum and max, merge), `AnalyticsSizeHistogram`, `AnalyticsHistogramCodec` (sparse
  varint, refuses corrupt input), `SpaceSavingSketch` (top keys, mergeable), the enums of M25.6, and
  `AnalyticsSettings` with clamped setters, `Validate`, `Clone`, and `PepperXSettings.Analytics`.
  T-ANL-01 to 12.
- [x] **M25-02** `AnalyticsRecorder` (series handles, status-class slots, lazy stripes, `Interlocked`
  updates, container accumulators with cap, connection counters, a disabled fast path),
  `AnalyticsOperationRegistry` (REST templates through `RestRouteNormalizer`, S3, WebSocket, MCP names;
  an `AnalyticsOperationId` on `RespCommandSpec`), `AnalyticsFlushService` (drain, four open tiers,
  cube rows), `IAnalyticsStore`, and `MemoryAnalyticsStore` with `MemoryMaxBytes` and oldest-finest-first
  dropping. T-ANL-13 to 22, T-ANL-35 to 39 on the Memory target.
- [x] **M25-03** Protocol hooks per M25.2: REST and S3 on Watson `ResponseStarting` and
  `ResponseCompleted` (S3 through `S3Server.Webserver`), with the spike recorded in the Progress Log
  and the documented fallbacks; RESP on M21's pump (start in `Enqueue`, reply-ready, flush end;
  `@blocking` flagged; status classes); WebSockets around serialization and `SendAsync`; MCP on the
  wrapper plus Voltaic events with `TotalMeasured` and `BytesMeasured`; connection open and close
  counters on all four; multipart counters; `ExcludePaths`; slow request capture with the per-minute
  limit; client names. T-ANL-51 to 61.
- [x] **M25-04** Durable store: the migration 7 tables of M25.4 in `AnalyticsTables()`,
  `Queries/AnalyticsQueries.cs`, `PostgresqlAnalyticsStore` (unnest upserts, read-back of open buckets
  on start, node flush times), cluster-scope sampler election from `nodes`, per-tier pruning and slow
  request pruning in `JanitorService`. T-ANL-23 to 39 on the Durable target, T-ANL-43 to 50 (2N).
- [x] **M25-05** `AnalyticsSampler` and the gauges of M25.5, including `ListActiveUploadsAsync` (default
  implementation, Progress Log note) and the new read-only counters on `ExpirySweeperService` and
  `ObjectReadService`. T-ANL-63 to 72.
- [x] **M25-06** `AnalyticsQueryService`: tier and bucket choice, alignment, empty-bucket fill, open
  bucket from local accumulators, filters, groupBy (including `commandFamily`), top-N with `(other)`,
  histogram merges and percentiles, node merge, `Partial`, `Nodes[]`, and the capacity projection.
- [x] **M25-07** REST routes and `AnalyticsOpenApi` per M25.6 (tag **Analytics**, schemas, examples, the
  `400` cases); settings fields and block view with `AppliedLive`/`RestartRequired` and the environment
  override; `AnalyticsBytes`/`AnalyticsMaxBytes` in Memory statistics. T-ANL-73 to 88.
- [x] **M25-08** WebSocket `Analytics` operation (`WsAnalyticsRequest`) and MCP `pepperx_analytics`
  (camelCase schema, descriptive text), both answering with the REST body for each view.
- [x] **M25-09** Telemetry per M25.9: REST response sizes recorded, the six recorder instruments,
  the overview dashboard row. T-TEL-31 to 37.
- [x] **M25-10** Dashboard foundation: `TimeRangeControl` extracted (Home unchanged),
  `AnalyticsView`, the grouped view selector, `AnalyticsToolbar`, `useAnalyticsParams`,
  routes and the `/requests` redirect, sidebar entry, `ChartFrame`, `StackedBarChart`,
  `MultiLineChart`, `HistogramChart`, `StackedAreaChart`, chart colors 5 to 8 in both themes, `api.js`
  functions for every route.
- [x] **M25-11** Dashboard views per M25.10 (eleven panels, request history embedded with the shared
  range; filters on every chart; node selectors with All; the CSV and PNG share menu), formatters, empty, loading, error, and gap states, and an Analytics section in Settings.
- [x] **M25-12** i18n for every new string in all six locales with key parity and plural forms; vitest
  cases T-DSH-101 to 130; `qa/visual.mjs`, `qa/locales.mjs`, and `qa/modals.mjs` cover every tab; sweeps
  in both modes, both themes, six locales, screenshots reviewed.
- [x] **M25-13** SDKs per M25.11 in C#, Python, and JavaScript, with settings models, README examples,
  and tests against both modes. T-SDK-CS/PY/JS-61 to 72.
- [x] **M25-14** Postman **Analytics** folder per M25.11 with saved examples and `pm.test` assertions.
  T-PST-07, T-PST-08.
- [x] **M25-15** Documentation per M25.11: `ANALYTICS.md` and the listed updates, §4 settings rows, §8
  file list, humanizer pass, no em-dashes.
- [x] **M25-16** Server suites `AnalyticsHistogramSuite`, `AnalyticsRecorderSuite`,
  `AnalyticsRollupSuite`, `AnalyticsClusterSuite`, `AnalyticsProtocolSuite`, `AnalyticsApiSuite`,
  registered in `PepperXSuites.All` and green on the console runner, xUnit, and NUnit.
  Owner decision (2026-12-06): under xUnit and NUnit only the six analytics suites run, not the full
  set.
- [x] **M25-17** Performance gate: M21 workloads `get-set-small`, `pipeline-16`, `hash-session`,
  `rest-command`, and `mixed-protocol` with analytics on and off, Memory and Durable (two nodes);
  throughput within 2%, p99 within run-to-run noise, allocated bytes per operation unchanged; Durable
  flush cost recorded. T-ANL-95 to 98. Results in the Progress Log and in `ANALYTICS.md`.
  Decision (2026-12-06, owner cut the time; owner's silence on this item taken as accepting the
  recommendation): the allocation rule is met (follow-ups entry); the idle-machine throughput rerun is
  cut and analytics ships on by default as M25.14 decided.
- [x] **M25-18** Key-bearing outputs (top keys, keys on slow requests, keys in the live upload list)
  with `Key`/`KeyBase64` once M24-07 has landed; T-ANL-89 to 94; full regression on net10.0.

**Tests:** T-ANL-01 to 98 (per target where marked, with 2N cases); T-TEL-31 to 37; T-DSH-101 to 130
and the Playwright sweeps in both modes, both themes, and six locales; T-SDK-CS/PY/JS-61 to 72 against
both modes; T-PST-07 and T-PST-08; T-EXT (D42): a known number of AWS CLI, `mc`, `redis-cli`, cURL,
and WebSocket operations is generated, then the series, breakdown, and live routes (fetched with cURL)
must count exactly those requests per protocol and operation, with that many samples in the TTFB and
total-time histograms. **Gate:** every tab shows live data from a Durable two-node stack and
a Memory node; analytics counts match the Prometheus counters for the same window; percentiles
within 3.2% of exact on the reference distributions; Memory analytics stays under `MemoryMaxBytes`
and never triggers an eviction; M21 workloads within the M25-17 budget; `/openapi.json` validates;
dashboard lint, test, and build clean; SDK suites and Newman green; no em-dashes in changed documents;
full regression green.

---

## Appendix A: Test catalog

Each ID is one Touchstone case unless marked **per target** (one case for Durable and one for
Memory) or **per command** (one case per command in the family). Suites live in
`src/Test.Shared/Suites/`. **2N** marks cases that also run on `TwoNodeCluster` in Durable mode.

### T-SET: Settings and mode (`ModeSettingsSuite`)

T-SET-01 to T-SET-40: defaults for every new setting (1); clamping of each new numeric setting at
both ends (13); eviction policy parsing by Redis name and PascalCase, rejection of unknown names,
serialization to Redis names (4); mode validation for all four combinations of driver and database
type (4); `PEPPERX_MODE` values `Memory`, `Durable`, and invalid (3); `PEPPERX_MEMORY_*` overrides
(2); keyspace notification flags (valid combinations, `A` expansion, invalid flags, flags without `K`
or `E`) (4); a Memory settings file with no database connection fields loads (1); a v0.1.4 settings
file loads as Durable with defaults (1); JSON round-trip of every new field (1); `Clone` is deep (1);
null blocks coalesce to defaults (1); derived memory limit from available memory (1);
`StructuredSnapshotDelaySeconds = 0` selects synchronous mode (1); `CasRetryCount` still parses and
is ignored (1); `Validate` messages name the field (1).

### T-ENV and T-ALG: Envelope and algorithms (`ValueEnvelopeSuite`, `DataTypeAlgorithmSuite`)

T-ENV-01 to T-ENV-60: write-then-read of each type with UTF-8 content (5); the same with binary
content switching to Base64 (5); ordering rules for each type (5); score rendering for `0`, `-0`,
`1e-300`, max double, `inf`, `-inf`, and six representative values (1); deterministic bytes and ETag
(1); paging with offset and count at start, middle, end, and past the end (4); truncation (1);
`Count` with paging and truncation (1); stream envelope with repeated field names (1); stream groups
restored on write and pending entries not restored (2); hash field expiry in and out of the envelope
(2); every malformed-envelope case with its JSON path (unknown type, missing `Value`, wrong `Value`
shape per type, duplicate hash field, duplicate set member, non-numeric score, `nan` score,
decreasing stream ids, invalid stream id, bad base64, unknown `Encoding`, envelope over the size cap)
(16); empty envelope deletes the key for each collection type (4); stream with groups and no entries
is kept (1); plain `application/json` stores a string (1); `Count`, `Truncated`, `LastId` ignored on
write (1); snapshot codec round-trip for each type, including 1,000,000-member values (5); version 1
extent files still read, and version 2 files read by the new reader (2); plus 2 cases for envelope
writes over 1 MiB that stream through the parser without exceeding twice their size in allocations.

T-ALG-01 to T-ALG-80, each checked against vectors captured from the pinned Redis: RESP2 and RESP3
double formatting (10); score bound parsing (6); lex bound parsing (5); glob matching with every
pattern form and escapes (10); stream id parsing, comparison, increment at sequence overflow, `*`
monotonic under a clock that goes backwards, `ms-*` (8); geohash encode and decode at the poles, the
antimeridian, and the equator, distance in every unit, radius and box search membership at the edges
(15); HyperLogLog `PFADD` changed flag, `PFCOUNT` at 0, 1, 100, 10,000, and 1,000,000 elements equal
to Redis, sparse-to-dense promotion at Redis's threshold, `PFMERGE`, and a Redis-produced HLL string
loaded with `SET` then counted (12); `MurmurHash64A` vectors (2); `BITCOUNT`, `BITPOS`, and `BITOP`
vectors (6); `BITFIELD` signed and unsigned types with each overflow mode (6).

### T-MSD and T-CON-S: Memory storage driver

T-MSD-01 to T-MSD-40: round-trip at sizes 0, 1, 64 KiB minus 1, 64 KiB, 64 KiB plus 1, 1 MiB, and
100 MiB (7); hashes match `HashHelper` (1); range reads at start, middle, end, across a segment
boundary, of length 0, and past the end (6); oversize write fails early (1); no allocation over
85,000 bytes during a 10 MiB write (1); cancelled and faulting writes leave nothing behind (2); header
read (1); delete true then false (1); a reader finishes after delete (1); exists (1); expiry record
round-trip (1); manifests (1); container delete frees all bytes (1); capacity (1); multipart parts
written, opened, deleted, counted against the limit, bulk-deleted, and orphans cleaned (6); temp
cleanup returns 0 (1); 64 parallel writers and 64 parallel readers (2); reads racing deletes never
partial (1); payload stream seek semantics, write rejection, span and array reads agree,
`CopyToAsync`, idempotent dispose (5). T-CON-S converts every `DiskStorageDriverSuite` case to run
per driver.

### T-MMD: Memory metadata driver

Every case of `DatabaseContainerSuite`, `DatabaseContainerCacheSuite`, `DatabaseExtentSuite`,
`DatabaseLeaseSuite`, `DatabaseEnumerationSuite`, `DatabaseRequestHistorySuite`, and
`DatabaseMultipartSuite` runs per target. Memory-specific cases T-MMD-01 to T-MMD-60: container
create, read, exists, duplicate name, duplicate RESP index, clearing an index (6); enumeration
ordering, paging, continuation, tag filters (4); each container update method (4); counters exact
under 64 parallel adjusters (1); statistics (1); extent create, read, replace, mark deleting with
`liveOnly` on live and expired extents, purge, exists (8); enumeration by each `EnumerationQuery`
field including `ValueTypes` (12); enumeration under 32 concurrent writers (1); `UpdateExpiryAsync`
for each condition with and without an expiry (10); `beforeCommit` ordering and rollback (2); claim
under 8 parallel claimers, counts, deleting list (3); leases are no-ops (1); one-row nodes table (1);
request history operations and ring eviction (5).

### T-ACC and T-EVI: Memory accounting and eviction

T-ACC-01 to T-ACC-30: formula exactness for a string at four sizes (4); labels, tags, and metadata
(3); each structured type at 1, 100, and 10,000 members (6, one per type); replace, delete, and expiry
release (3); each member mutation adjusts exactly (one case per mutating family, 6); `FLUSHALL`
returns to zero (1); per-container and per-type totals (1); 200 concurrent mixed writers match a
recount (1); failed writes change nothing (1); `MEMORY USAGE` equals the entry (1); `INFO memory` (1);
request history excluded (1); 5-minute soak keeps the heap within 1.6 times accounted bytes plus
baseline (1).

T-EVI-01 to T-EVI-45: `noeviction` refusal on every protocol (5); reads, deletes, and shrinking writes
allowed at the limit (3); `denyoom` gating (1); each `allkeys-*` policy chooses the right victims in a
crafted pattern (3); LFU decay (1); each `volatile-*` policy only touches keys with a TTL (4);
`volatile-*` with no candidates behaves as `noeviction` (4); `volatile-ttl` order (1); global limit
across containers (1); eviction events and notifications (2); stats and telemetry (2); live limit
lowering under each policy family (2); live policy change through `CONFIG SET` (1); `CONFIG SET
maxmemory` units (1); a value larger than the limit (1); slow reader of an evicted key (1); no eviction
of keys inside a running `EXEC` (1); 200 writers never exceed the limit (1); no deadlock with
multi-key commands (1); `OBJECT FREQ` and `IDLETIME` per policy (2); `TOUCH` and `CLIENT NO-TOUCH`
(2); multipart refused at the limit (1); request history untouched (1); blocked client on an evicted
key (1); eviction storm does not stall `PING` beyond 50 ms (1); hot set stays resident under
`allkeys-lru` (1).

### T-EXP and T-HFE: Expiry and hash field expiry (per target)

T-EXP-01 to T-EXP-40: an expired key is invisible on each of 15 read paths across the five protocols
(15); lazy expiry emits once under 32 racing readers (1); active expiry removes unread keys (1);
repeat-while-over-25% (1, Memory); 25 ms budget with a million expiring keys (1, Memory); events and
notifications (2); metrics (1); millisecond precision (1); each structured type expires (5);
`PERSIST` on a structured value (1); expiry kept by `RENAME` and copied by `COPY` (2); default TTL on
the first structured write (1); `KEEPTTL` replacing a structured value (1); `INFO keyspace` expires
and `avg_ttl` (1); `WATCH` aborted by expiry (1); blocked client on an expiring key (1); every
existing `ObjectExpirySuite` and `ExpiryProtocolSuite` case (1, grouped); Durable sweeper removes
expired structured values and their member rows (1); 2N expiry seen by both nodes (1).

T-HFE-01 to T-HFE-40: each field-expiry command with every condition flag (`NX`, `XX`, `GT`, `LT`)
and its per-field return codes (`-2`, `0`, `1`, `2`) (20); past times delete the field at once (2);
the last field expiring deletes the key (1); `HGETEX` and `HSETEX` with every option (`EX`, `PX`,
`EXAT`, `PXAT`, `PERSIST`, `KEEPTTL`, `FNX`, `FXX`) (8); `HGETDEL` (2); `hexpired` notifications (1);
field TTLs in the envelope (1); expired fields invisible to `HGETALL`, `HLEN`, `HSCAN`, and envelope
reads (4); active and lazy field expiry in Memory mode, sweeper in Durable mode (1).

### T-ENG: Engine contract (`DataTypeEngineContractSuite`, per target)

One case per `IDataTypeEngine` operation (well over 150 operations), calling the engine directly with
identical expectations for both engines, including error results. This suite is what keeps the two
engines from drifting.

### T-SRV: Mode wiring (`ModeServerSuite`)

T-SRV-01 to T-SRV-35: Memory node starts without PostgreSQL (1); forced settings with warnings (2);
banner (1); health and stats mode (2); one node listed (1); rehydrate refused over REST and CLI (2);
restart with and without confirmation (2); cache `Applicable: false` (1); shutdown log (1); all five
protocols serve the same object (1); janitor in Memory mode (1); Durable sweeper not running in Memory
mode (1); request history bounded (1); Durable server unchanged for strings (every pre-0.2.0 case
green) (1); mode mismatch fails startup (1); settings PUT mode-switch warning (1); live policy change
(1); two Memory servers in one process are independent (1); `pepperx.mode` attribute (1); OTLP log
bridge in Memory mode (1); library telemetry in Memory mode (1); active expiry survives an exception
(1); startup under 1 second (1); Durable startup runs migration 7 once (1); snapshot writer started in
Durable mode and not in Memory mode (2); `PEPPERX_MODE` in a container (1, docker smoke); every
existing protocol suite on the Memory target (1, grouped).

### T-DMG, T-DEN, T-DSN: Durable schema, engine, and snapshots

T-DMG-01 to T-DMG-15: migration 7 on a fresh database (1); on the committed v0.1.4 fixture (1); a
second start is a no-op (1); every new column and table with correct types, defaults, keys, and
indexes (8); existing extents read as strings with version 0 (1); existing objects still readable,
searchable, and deletable after migration (3).

T-DEN-01 to T-DEN-60: advisory lock ids are stable and collision-tested over 10 million keys (2);
ascending lock order under random multi-key commands (1); 2N runs of the T-ATM cases grouped by
family (10); list position allocation at both ends, midpoint insert, renumbering when a gap is
exhausted, order preserved through renumbering (5); `LINDEX` and `LRANGE` on a 1,000,000-element list
within budget (2); sorted-set rank correctness with ties (2); stream ids strictly increasing under
concurrency across two nodes (1); consumer-group pending list consistency across two nodes (2);
`SCAN` cursors valid across nodes (3); replacement between string and each structured type and back
(10); janitor purges replaced member rows and snapshot files (2); orphaned extent files from aborted
transactions removed after one hour and not before (2); cache bypass for structured values with
strings still cached (2); `INCR` family atomic with no retries and `CasRetryCount` ignored (2); a
PostgreSQL connection drop mid-command rolls back cleanly (1); a deadlock-prone pair of multi-key
commands never deadlocks over 60 seconds (1); an injected failure mid-command leaves no partial
member changes, one case per type (5); plus 7 cases for Durable `KEYS`, `SCAN`, `DBSIZE`, and
`RANDOMKEY` across a 1,000,000-key container within budget.

T-DSN-01 to T-DSN-25: snapshot written within the delay after a change (1); synchronous snapshot with
delay `0` (1); repeated changes within the delay produce one write (1); dirty values left by a killed
node are picked up by the other (1, 2N); `snapshot_utc` tracking (1); `rehydrate Verify` reports stale
snapshots (1); `rehydrate Rebuild` restores each type exactly as of its snapshot, including stream
groups and hash field TTLs (6); rebuild with a mix of strings and structured values (1); a version 1
reader (simulated) skips version 2 files with a warning (1); snapshot of a 1,000,000-member value
does not block commands on that key beyond its read (1); snapshot metrics and lag (2); deleting a
value removes its snapshot (1); snapshot corruption detected by checksum (2); snapshot writer absent
in Memory mode (1); snapshots survive a node restart (1); container delete removes snapshots (1);
expiry removes snapshots (1); an empty value never gets a snapshot (1).

T-BKP-01 to T-BKP-50: backup of a container and of a node records every live extent (2); a structured
value is snapshotted at backup time and the backup references that snapshot (5, one per core type);
delete, replace, expiry, eviction-free Durable delete paths, container delete, and flush of an object
a backup covers leave the extent `Retained` and its file present (6); the extent is reclaimed once the
last backup referencing it is deleted (2); `ON DELETE RESTRICT` refuses a direct extent delete (1);
`Pending` rows from an aborted write are reclaimed after the timeout, and a committed write never is
(3); a file with no row is reported, never deleted, including after restoring an older database over
newer storage (3); restore into the same container, a new container, and a whole node via
`rehydrate --from-backup` returns every object byte for byte with labels, tags, metadata, and expiry
(4); restore shares extents rather than copying them (1); retention by age and by count (2); events
and telemetry (4); concurrent backup and writes give a consistent point in time (2, 2N); a backup
during a long write completes (1); listing, paging, and reading backups (3); REST, WebSockets, and
MCP backup operations with their errors (6); Memory mode refuses backups on every surface (2);
backups survive a node restart and are visible from the other node (2, 2N); a version 0.1.4
database upgrades with no backups and no data loss (1).

### T-STR, T-BIT, T-HLL, T-KEY, T-SRVC: Strings, bits, HyperLogLog, keys, server (per target)

T-STR-01 to T-STR-70: every existing string case (1, grouped); `APPEND` (4); `GETRANGE` and `SUBSTR`
(5); `SETRANGE` including padding, an empty value on a missing key, and the offset ceiling (5);
`MSETNX` (3); `LCS` with each option (6); `INCR` error texts (4); `INCRBYFLOAT` formatting (1);
`inf`/`nan` errors (1); every legal and illegal `SET` option combination (12); `WRONGTYPE` from each
string command on a structured key (per command); `SET` over each structured type replaces it (5);
binary-safe values (1); empty values and keys (2); size boundary (2); `MGET` across types (1); RESP and
REST byte and MD5 parity (1); 2N `APPEND` and `SETRANGE` from two nodes (2); plus 14 cases for the
Durable string path inside the key lock (each read-modify-write command once).

T-BIT-01 to T-BIT-45: `SETBIT` and `GETBIT` at five offsets and errors (7); `BITCOUNT` forms (4);
`BITPOS` forms (8); each `BITOP` operation the pinned Redis supports, with equal and unequal lengths
and missing keys (12); `BITOP NOT` arity error (1); `BITFIELD` types, `#` offsets, overflow modes, and
`u64` rejection (10); `BITFIELD_RO` (1); `WRONGTYPE` (1); 2N concurrent `SETBIT` (1).

T-HLL-01 to T-HLL-25: `PFADD` changed flag and creation (3); `PFCOUNT` single and multi-key equal to
Redis at five cardinalities (6); `PFMERGE` into new, existing, and missing destinations (3); sparse to
dense promotion (1); `GET` returns Redis-compatible bytes (1); a Redis-made HLL loaded by `SET` counts
correctly (1); a corrupted HLL string gives Redis's `INVALIDOBJ` error (1); `TYPE` is `string` and
`EncodingHint` is `hyperloglog` (1); envelope and REST reads show a string (1); 200 concurrent `PFADD`
connections (1, 2N); `PFCOUNT` cache-flag behavior matches Redis (1); HLL through the command endpoint
(1); `PFDEBUG` and `PFSELFTEST` unknown (2); `OBJECT ENCODING` (1); parity script (1).

T-KEY-01 to T-KEY-50: `RENAME` cases, metadata kept, each type renamed, `RENAMENX` (13); `COPY` cases
and independence of the copy for each type (9); `TOUCH` (1); `RANDOMKEY` empty, single, coverage,
never expired (4); `OBJECT ENCODING` for every encoding (8); `OBJECT REFCOUNT` and `HELP` (2);
`MEMORY USAGE` and `STATS` per mode (3); `SCAN TYPE` for each type (6); `SCAN` coverage under churn,
completion, `COUNT`, and `MATCH` (4).

T-SRVC-01 to T-SRVC-30: `COMMAND COUNT` and `LIST` (2); `COMMAND INFO` matches Redis (per command);
`COMMAND DOCS` (1); unknown-command text (1); arity errors (per command); `INFO` per section (per
section); `INFO keyspace`, `commandstats`, and `errorstats` (3); `CONFIG GET` globs (1); `CONFIG SET`
per supported key and the unsupported-key error (per key); `CONFIG RESETSTAT` (1); `TIME` and
`LASTSAVE` (2); `CLIENT INFO` and `LIST` parse with redis-py (2); `RESET` clears five kinds of state
(5); `HELLO 2`, `HELLO 3`, and `HELLO AUTH` (3); `SELECT` bounds (1); `FLUSHALL` (1).

### T-HSH, T-LST, T-SETD, T-ZST: Collections (per target)

T-HSH-01 to T-HSH-70: `HSET` counts and odd arity, `HSETNX`, `HGET`, `HMGET`, `HMSET`, `HGETALL` in
RESP2 and RESP3, `HDEL` including last-field deletion, `HEXISTS`, `HLEN`, `HSTRLEN`, `HKEYS`, `HVALS`,
`HINCRBY` errors and overflow, `HINCRBYFLOAT` formatting, `HRANDFIELD` count forms and `WITHVALUES`,
`HSCAN` with `MATCH`, `COUNT`, and `NOVALUES` (46); `WRONGTYPE` (per command); binary fields (1); a
1,000,000-field hash within budget (1); `Modified` events and `hset` notifications (2); 200-connection
`HINCRBY` (1, 2N); `HGETALL` never torn under concurrent `HSET` (1); parity script blocks (7);
envelope round-trip through REST then RESP (1).

T-LST-01 to T-LST-75: push and pushx forms (8); pop forms with counts and nil forms (10); last pop
deletes the key (1); `LLEN` (2); `LRANGE` forms (5); `LINDEX` (3); `LSET` (3); `LINSERT` (4); `LREM`
(3); `LTRIM` (3); `LPOS` options (6); `LMOVE` four directions and rotation (5); `RPOPLPUSH` (1);
`LMPOP` (3); `WRONGTYPE` (per command); a 1,000,000-element list at both ends (1); deque wrap-around
(1, Memory); 200-connection `LPUSH` (1, 2N); `LMOVE` under contention (1, 2N); events and
notifications (1, grouped); parity script blocks (7); plus 2 cases for Durable renumbering under
concurrent `LINSERT`.

T-SETD-01 to T-SETD-60: `SADD`, `SREM`, `SMEMBERS` in RESP2 and RESP3, `SISMEMBER`, `SMISMEMBER`,
`SCARD`, `SPOP` and `SRANDMEMBER` forms, `SPOP` uniformity, `SMOVE` cases, set algebra with 1, 2, and
5 keys, store variants overwriting any type and deleting on empty results, `SINTERCARD`, `SSCAN` (42);
`intset` to `hashtable` conversion (1); `WRONGTYPE` (per command); 200-connection `SADD` (1, 2N); store
commands never deadlock (1, 2N); binary members (1); events (1); parity script blocks (13).

T-ZST-01 to T-ZST-95: `ZADD` with each flag, illegal combinations, `nan`, and infinities (13);
`ZINCRBY` (3); `ZREM`, `ZCARD`, `ZSCORE`, `ZMSCORE` (4); ranks with `WITHSCORE` (6); tie ordering (1);
`ZCOUNT` and `ZLEXCOUNT` bounds (8); `ZRANGE` in every form and illegal combination (10); legacy range
commands (5); `ZRANGESTORE` (2); remove-range commands (3); pops and `ZMPOP` (6); `ZRANDMEMBER` (4);
`ZUNION`, `ZINTER`, and `ZDIFF` with `WEIGHTS`, `AGGREGATE`, and plain sets as inputs (8); store
variants (3); `ZINTERCARD` (1); `ZSCAN` (1); score formatting in RESP2 and RESP3 (1); `WRONGTYPE` (per
command); skip list invariants after a million random operations (1, Memory); Durable rank
correctness at 100,000 members (1, Durable); 200-connection `ZINCRBY` (1, 2N); leaderboard top 10 of
100,000 within budget (1); events (1); parity script blocks and a sorted-set fuzz seed set (6); plus
5 cases for score edge values through the envelope and the command endpoint.

### T-GEO: Geospatial (per target)

T-GEO-01 to T-GEO-40: `GEOADD` with `NX`, `XX`, `CH`, and invalid coordinates (5); `GEOPOS` for present
and missing members (2); `GEODIST` in `m`, `km`, `mi`, and `ft` (4); `GEOHASH` strings equal to Redis
(1); `GEOSEARCH` with `FROMMEMBER` and `FROMLONLAT`, `BYRADIUS` and `BYBOX`, `ASC` and `DESC`, `COUNT`
with and without `ANY`, `WITHCOORD`, `WITHDIST`, and `WITHHASH` (14); `GEOSEARCHSTORE` with and without
`STOREDIST` (2); legacy `GEORADIUS*` forms including `_RO` (6); searches near the poles and across the
antimeridian equal to Redis (2); geo keys read as sorted sets with `EncodingHint: geo` (1); `ZRANGE`
and `ZREM` on geo keys (2); parity script (1).

### T-XST and T-XGR: Streams and consumer groups (per target)

T-XST-01 to T-XST-50: `XADD` with `*`, explicit ids, `ms-*`, ids at or below the last (error text),
`0-0` (error), and `NOMKSTREAM` (7); trimming by exact and approximate `MAXLEN` and `MINID`, with
`LIMIT` (6); `XLEN` (1); `XRANGE` and `XREVRANGE` with `-` and `+`, exclusive bounds, and `COUNT` (6);
`XDEL` (2); `XTRIM` forms (4); `XSETID` with `ENTRIESADDED` and `MAXDELETEDID` and their errors (4);
non-blocking `XREAD` with `COUNT`, multiple streams, `$`, and `+` (5); `XINFO STREAM` and `FULL`
fields equal to Redis (2); stream envelope round-trip (1); `TYPE stream` and `WRONGTYPE` (2); unique,
increasing ids from 200 concurrent `XADD`s (1, 2N); `XADD` on a 10,000,000-entry stream within budget
(1); events and `xadd`, `xtrim`, and `xdel` notifications (3); parity script blocks (5).

T-XGR-01 to T-XGR-50: `XGROUP CREATE` with `$`, an id, `MKSTREAM`, `ENTRIESREAD`, and the duplicate
group error (5); `CREATECONSUMER`, `DELCONSUMER` returning its pending count, `DESTROY`, `SETID` (4);
`XREADGROUP` with `>`, history ids, `COUNT`, `NOACK`, and a missing group error (5); `XACK` counts (2);
`XPENDING` summary, extended with `IDLE`, consumer filter, and ranges (5); `XCLAIM` with each option
(7); `XAUTOCLAIM` with `COUNT`, `JUSTID`, and deleted-entry reporting (4); `XINFO GROUPS` lag and
entries-read as Redis computes them, including after `XDEL` and `XTRIM` (4); `XINFO CONSUMERS` (2);
delivery counts increment (1); 10 consumers across two nodes process 100,000 entries exactly once
with acks (1, 2N); a crashed consumer's entries reclaimed with `XAUTOCLAIM` (1, 2N); group state
restored by rehydrate (1, Durable); parity script blocks (8).

### T-JSN: JSON (per target)

T-JSN-01 to T-JSN-120: `JSON.SET` root creation, nested creation errors, `NX`/`XX`, and replacing
other types (8); `JSON.GET` with no path, one path, several paths, legacy and JSONPath forms, and
formatting options byte for byte (12); JSONPath features: wildcards, recursive descent, slices with
negative steps, unions, filters with comparison, logical, and regex operators, and filter paths on
missing members (20); `JSON.MGET` across present, missing, and wrong-type keys (3); `JSON.MSET`
atomicity (2); `JSON.MERGE` RFC 7396 cases including null deletion (6); `DEL`/`FORGET`/`CLEAR`/`TOGGLE`
(6); number commands with integer and double results, overflow, and Redis number formatting (10);
string commands (4); array commands with negative indexes, out-of-range indexes, and `ARRTRIM`
edge cases (16); object commands (4); `JSON.TYPE` and `JSON.RESP` (4); `JSON.DEBUG MEMORY` (1, value
documented per mode); legacy-path single replies versus JSONPath array replies (6); Unicode, escaped
characters, and deep nesting limits (5); the document size cap (1); envelope round-trip with key
order preserved (2); `Modified` events and notifications (2); concurrent `NUMINCRBY` on one path from
200 connections (1, 2N); rehydrate restores a document (1, Durable); parity script blocks (6).

### T-BLM, T-CUK, T-CMS, T-TPK, T-TDG: Probabilistic types (per target)

T-BLM-01 to T-BLM-40: `BF.RESERVE` options and errors (6); `ADD`/`MADD`/`INSERT` with `NOCREATE`,
`CAPACITY`, `ERROR`, `EXPANSION`, `NONSCALING` (8); `EXISTS`/`MEXISTS` with zero false negatives over
1,000,000 items (2); measured false-positive rate within the configured bound (2); scaling adds
sub-filters at Redis's thresholds (2); `BF.CARD` and `BF.INFO` fields equal to Redis (4);
`SCANDUMP`/`LOADCHUNK` round-trip in both modes and across PepperX and Redis in both directions (4);
non-scaling filter full error (1); envelope round-trip (2); Durable page-level writes touch only the
changed pages (1, Durable); 200-connection `BF.ADD` (1, 2N); parity script blocks (7).

T-CUK-01 to T-CUK-40: the same shape for Cuckoo filters, plus `ADDNX`, `INSERTNX`, `DEL` of a
duplicate-added item, `COUNT` upper bounds, bucket size and max iterations, and filter-full behavior
(40).

T-CMS-01 to T-CMS-25: `INITBYDIM` and `INITBYPROB` sizing equal to Redis (4); `INCRBY` and `QUERY`
estimates equal to Redis for a fixed input (4); never under-counting (1); `MERGE` with and without
weights and dimension-mismatch errors (5); `INFO` (1); overflow handling (2); envelope round-trip (1);
atomicity (1, 2N); parity script blocks (6).

T-TPK-01 to T-TPK-25: `RESERVE` defaults (2); `ADD` returning expelled items exactly as Redis (4);
`INCRBY` (2); `QUERY`, `COUNT`, and `LIST [WITHCOUNT]` equal to Redis for a fixed input (6);
`INFO` (1); decay behavior (2); envelope round-trip (1); atomicity (1, 2N); parity script blocks (6).

T-TDG-01 to T-TDG-35: `CREATE` with `COMPRESSION` (2); `ADD` with NaN and infinity errors (3);
`QUANTILE`, `CDF`, `RANK`, `REVRANK`, `BYRANK`, `BYREVRANK` at the edges and inside (12); `MIN`,
`MAX`, `TRIMMED_MEAN` (4); `MERGE` with `COMPRESSION` and `OVERRIDE` (4); `RESET` (1); `INFO` (1);
results equal to Redis to 12 significant digits for a fixed input (2); envelope round-trip (1);
parity script blocks (5).

### T-TSR: Time series (per target)

T-TSR-01 to T-TSR-110: `TS.CREATE` and `TS.ALTER` with every option and error (12); `TS.ADD` with `*`,
explicit timestamps, and auto-create (4); each duplicate policy on insert and on `ON_DUPLICATE`
override (8); `IGNORE` thresholds (4); retention trimming on write and in the sweeper (4); `TS.MADD`
partial errors (2); `TS.INCRBY`/`TS.DECRBY` with timestamps (4); `TS.DEL` ranges (3); `TS.GET` with
`LATEST` (2); `TS.RANGE`/`TS.REVRANGE` with `COUNT`, `FILTER_BY_TS`, `FILTER_BY_VALUE`, `ALIGN`
(`start`, `end`, a value), every aggregator, `BUCKETTIMESTAMP` forms, and `EMPTY` (30); label
filter syntax for every operator in `TS.MGET`, `TS.MRANGE`, and `TS.QUERYINDEX` (12); `WITHLABELS`
and `SELECTED_LABELS` (3); `GROUPBY`/`REDUCE` with each reducer (8); compaction rules created,
deleted, fed by `ADD` and `MADD`, and the `LATEST` partial bucket (6); `TS.INFO` fields (2);
envelope round-trip with rules (2); concurrent `TS.ADD` from 200 connections (1, 2N); a
10,000,000-sample series ranged within budget (1); rehydrate restores samples, labels, and rules
(1, Durable); parity script blocks (8).

### T-VEC: Vector sets (per target)

T-VEC-01 to T-VEC-70: `VADD` with `VALUES` and `FP32`, `REDUCE`, each quantization, `CAS` (accepted),
`SETATTR`, `M`, `EF`, and dimension-mismatch errors (12); `VSIM` by vector and by element, with
`WITHSCORES`, `WITHATTRIBS`, `COUNT`, `EF`, `EPSILON`, `TRUTH`, and `FILTER` (14); the filter
expression grammar: arithmetic, comparison, logical, `in`, string and number literals, missing
attributes (12); `VREM` relinking keeps recall (2); `VCARD`, `VDIM`, `VEMB [RAW]`, `VGETATTR`,
`VSETATTR`, `VINFO`, `VLINKS [WITHSCORES]`, `VRANDMEMBER` with counts (10); `TRUTH` results equal to
Redis (3); recall of at least 0.95 on 100,000 vectors (1); Durable graph cache rebuilt after a write
on another node (1, 2N); exact-scan threshold (1, Durable); quantization error within bounds on
envelope round-trip (2); events and notifications (2); concurrent `VADD` from 200 connections (1,
2N); parity script blocks (8).

### T-FTS: Query Engine (per target, with 2N cases)

T-FTS-01 to T-FTS-220: `FT.CREATE` on hashes and JSON with every field type and option, prefixes,
`FILTER`, `LANGUAGE`, `SCORE`, `STOPWORDS`, and errors (25); background indexing of existing keys and
`FT.INFO` progress (3); index updates on write, partial update, delete, expiry, field expiry,
eviction, rename, and type change from every protocol (14); text queries: terms, phrases, slop,
in-order, prefix, suffix, infix, wildcard, fuzzy at distances 1 to 3, stemming per language, stop
words, field modifiers, weights, optional and negated terms, and unions (30); numeric ranges with
exclusive and infinite bounds (6); tags with separators, case sensitivity, escaping, and empty and
missing values (8); geo radius and `GEOSHAPE` predicates (8); vector KNN, range queries, hybrid
queries with prefilters, and `PARAMS` (10); each dialect's differences (8); `FT.SEARCH` options from
M11E-05 (24); every scorer with `EXPLAINSCORE` (8); `FT.AGGREGATE` with each reducer, `APPLY`
functions, `FILTER`, `SORTBY ... MAX`, `LIMIT`, and cursors including expiry and `FT.CURSOR DEL`
(30); `FT.EXPLAIN`, `FT.EXPLAINCLI`, `FT.PROFILE` (4); `FT.TAGVALS` (2); `FT.SPELLCHECK` with
dictionaries and distances (5); synonyms (3); aliases (4); `FT.ALTER` reindexing (2); `FT.DROPINDEX`
with and without `DD` (2); `FT.CONFIG` (2); timeouts and `ON_TIMEOUT` (2); 2N a write on one node
searchable on the other immediately after commit (2); 200 concurrent writers and searchers never see
a half-indexed document (1, 2N); a 1,000,000-document index (1); REST `/indexes` (3); parity script
blocks (14).

### T-TXN, T-PUB, T-KSN, T-BLK: Server features (per target, with 2N cases)

T-TXN-01 to T-TXN-55: queued replies and `EXEC` (1); `DISCARD` (1); misuse errors (3); nested
`MULTI` (1); `EXECABORT` on queuing errors (2); runtime errors in place (1); `WATCH` with no change,
with a change over RESP, REST, S3, WebSockets, and MCP, by expiry, by eviction (Memory), by creation
of a missing key, and by `FLUSHDB` (10); `UNWATCH` and watches cleared by `EXEC` and `DISCARD` (2);
`WATCH` inside `MULTI` (1); optimistic-lock loop with 200 connections ends exact (1, 2N); a
1,000-command transaction never observed half-applied (1, 2N); no deadlock with concurrent multi-key
commands (1, 2N); a transaction containing `FLUSHDB` (1); queue limit (1); blocking commands inside
`MULTI` (2); `SELECT` inside `MULTI` (1); connection drop during `MULTI` (1); `denyoom` inside `EXEC`
(1, Memory); string writes in an aborted Durable `EXEC` leave an orphan the janitor removes (1,
Durable); a transaction spanning every data type (1); the REST transaction endpoint with and without
`Watch`, aborted, with a runtime error in place, and with a disallowed command (5); WebSocket and MCP
transactions (2); StackExchange.Redis `ITransaction` with three condition kinds (3); redis-py
`pipeline(transaction=True)` with `watch` (1, script); parity script blocks (9).

T-PUB-01 to T-PUB-45: subscribe confirmations (2); `PUBLISH` counts and order (1); pattern forms (5);
channel-plus-pattern double delivery (1); unsubscribe forms (4); RESP2 subscribe-mode restrictions
(1); RESP3 push interleaving (1); `PUBSUB` introspection (4); binary channels and payloads (1); 1,000
subscribers (1); slow-subscriber disconnect (1); disconnect cleanup (1); subscription limit (1);
`RESET` (1); pub/sub leaves the keyspace and accounting alone (1); 2N a publish on one node reaches
subscribers on both (1); 2N no self-echo duplicates (1); Durable size cap (1); StackExchange.Redis
`ISubscriber` (2); telemetry (1); parity script blocks with two connections (12).

T-KSN-01 to T-KSN-40: off by default (1); `K` and `E` separately (2); each class flag gates its events
(10); `A` alias as the pinned Redis defines it (1); event names grouped by family (8); lazy and active
`expired` (2); `evicted` (1, Memory); REST and S3 writes produce notifications (2); db index from the
container mapping (1); unmapped containers silent (1); runtime `CONFIG SET` (1); `new` with `n` (1);
2N a write on one node notifies a subscriber on the other (1); parity of the captured stream with
Redis (1); plus 7 cases for hash-field-expiry and stream consumer-group events.

T-BLK-01 to T-BLK-50: immediate service when data exists (2); served by a later push (1); served by an
`EXEC` (1); timeouts and nil forms (2); fractional and zero timeouts (2); negative timeout error (1);
multiple keys (1); arrival-order fairness (1); one push serving several waiters (1); disconnect
cleanup and `blocked_clients` (1); `BLMOVE` and `BRPOPLPUSH` (2); `BLMPOP` (1); `BZPOPMIN`,
`BZPOPMAX`, and `BZMPOP` immediate and waiting (6); key deleted, renamed, or expired while blocked
(3); wrong type (1); `XREAD BLOCK` with `$` served by a later `XADD`, with `+`, and with multiple
streams (3); `XREADGROUP BLOCK` with `>` (2); a producer and consumer queue of 100,000 items with no
loss (1); 10,000 simultaneously blocked clients (1); shutdown unblocks waiters (1); 2N a waiter on
node B served by a push on node A for lists, sorted sets, and streams (3); 2N two waiters on
different nodes and one push, exactly one served (1); parity script blocks with multiple connections
(10).

### T-ATM: Atomicity under contention (per target, 2N in Durable)

T-ATM-01 to T-ATM-45, each with 200 connections, asserting exact final state and zero errors:
`INCR`, `INCRBY`, `INCRBYFLOAT`, `SETNX`, `SET NX`, a `GETSET` chain, `GETDEL`, `MSETNX`, `APPEND`,
`SETRANGE`, `RENAME` ping-pong, `COPY` racing writes, `EXPIRE GT`, `DEL` racing `SET`, a rate-limiter
pattern, `HINCRBY`, `HSETNX`, `HEXPIRE GT`, an `LPUSH`/`RPOP` queue, `LMOVE` rotation, `SADD`/`SREM`
churn, `SPOP`, `SMOVE`, `ZINCRBY`, `ZADD GT`, `ZPOPMIN`, `SINTERSTORE` racing `SADD`, `GEOADD` racing
`GEOSEARCH`, `XADD` id ordering, `XREADGROUP` exactly-once, an `XCLAIM` race, `PFADD`,
`BITFIELD INCRBY`, `SETBIT`, REST writes racing RESP `INCR`, command-endpoint `HINCRBY` racing RESP
`HINCRBY`, and a lock pattern with `SET NX PX` and a watched delete (37); the 8 most important
repeated with RESP3 and pipelining depth 16 (8).

### T-PAR: Cross-protocol parity (per target)

One case per checklist row P1 to P13 in each direction (26), plus every existing
`ProtocolParitySuite` case per target.

### T-RPS and T-FUZ: Redis parity and differential fuzzing

T-RPS: one parity suite per family (connection, strings, bits, HyperLogLog, keys, expiry, hashes, hash
field expiry, lists, sets, sorted sets, geo, streams, consumer groups, transactions, pub/sub, keyspace
notifications, blocking, server and config, errors and arity, JSON, Bloom, Cuckoo, Count-min,
Top-K, t-digest, time series, vector sets, and the Query Engine: 29 suites), each with four cases
(documented replies, PepperX Memory against Redis, PepperX Durable against Redis, RESP3 variant): 116
cases. The scripts total at least 8,000 commands. The fuzzer (T-FUZ) covers the Redis 8 types too.

T-FUZ-01 to T-FUZ-40: 20 fixed seeds of 10,000 commands each, against each target.

### T-RIO: Client interop

T-RIO-01 to T-RIO-25: StackExchange.Redis per family (14); its default connect handshake without
warnings (1); redis-py per family under RESP2 and RESP3 (1, script); ioredis per family including
pipelines and `multi` (1, script); `redis-cli --scan`, `--bigkeys`, `--memkeys`, and `--stat` (4);
`redis-benchmark` default tests with zero errors per target (2); the RedisInsight manual checklist for
browsing and editing every type (1, documented); a BullMQ-style queue smoke test over lists and
streams (1, script).

### T-API and T-CMD: REST (per target where applicable)

T-API-01 to T-API-70: health and stats mode (4); `/admin/memory` and top keys, and their Durable `404`
(6); settings GET, live PUT changes, invalid values per field, and the mode-switch warning (12);
restart and rehydrate in Memory mode (4); `507` body (1); GET, HEAD, and metadata for each type (15);
envelope PUT for each type (5); replacing across types in each direction (5); member paging
validation (3); `valueType` filter in query string and body (4); `x-pepperx-version` (2); cache
`Applicable` (1); OpenAPI completeness (1); request history (1); CORS and header fixes on new routes
(1); every existing `RestApiSuite` case per target (1, grouped); a stream envelope with groups (1); an
envelope over the size cap (1); a range request on an envelope (1); a concurrent envelope PUT and RESP
mutation leaving one complete value (1).

T-CMD-01 to T-CMD-50: one command per family through `/command` with its typed reply (14); every reply
kind in the mapping table, including base64 replies, nil, maps with binary keys, doubles, and
infinities (10); Redis error passthrough with exact text (3); disallowed commands (blocking, pub/sub,
connection, transaction control) (4); multi-key commands with extra keys in arguments (3); keys in
another container refused (1); `/transaction` commits, aborts on `Watch`, returns runtime errors in
place, refuses disallowed commands, and respects the queue limit (5); auto-creation of the container
(1); request history and telemetry (2); WebSocket `Command` and `Transaction` (2); MCP
`pepperx_command` and `pepperx_transaction` over HTTP and TCP (4); numeric and string argument types
(1).

### T-S3T, T-WST, T-MCT: Other protocols (per target)

T-S3T-01 to T-S3T-25: GET and HEAD of each type (10); envelope `PutObject` for each type (5); a plain
`PutObject` replaces a structured value with a string (1); `ListObjectsV2` sizes and metadata (2);
Memory-mode `503` on `PutObject`, `UploadPart`, and `CompleteMultipartUpload` (3); multipart produces
strings (1); `DeleteObjects` across types (1); object tags on a hash (1); the AWS SDK and MinIO
client against a Memory node (1).

T-WST-01 to T-WST-30: read and write of each type (10); `Modified` events per family (6); `ValueTypes`
subscription filter (2); `InsufficientStorage` (1); the `Memory` operation (1); eviction and expiry
events (2); every existing `WebsocketProtocolSuite` case per target (1, grouped); 10,000 events per
second to 10 subscribers without drops (1); burst edge cases such as unsubscribe during a burst and
disconnect during delivery (6).

T-MCT-01 to T-MCT-30: `valueType` and `value` on object tools for each type (10); memory tools in each
mode (4); `mode` in `pepperx_stats` (1); OOM tool error (1); camelCase schema validation of every new
tool (4); HTTP and TCP transports (2); every existing `McpProtocolSuite` case per target (1, grouped);
tool descriptions mention data types and the mode (1); paging through a large value (2); command and
transaction tool replies cross-checked with REST (4).

### T-TEL: Telemetry

T-TEL-01 to T-TEL-25: each new instrument publishes with its documented name, unit, and attributes
(20); `pepperx.mode` in an OTLP export (1); no per-command span for Memory-mode commands beyond the
RESP span (1); spans for eviction, active expiry, and snapshot passes (3).

### T-DSH: Dashboard (vitest and Playwright)

T-DSH-01 to T-DSH-100 (the extra 30 cover the Redis 8 type viewers and the Search view): Memory banner shown only in Memory mode and not dismissable (2); Home tiles per
mode, with memory thresholds at 50%, 80%, and 95% (5); Capacity per mode (2); top keys table (2);
Objects `ValueType` column and filter (2); a value viewer for each type including field TTLs,
consumer groups, geo coordinates, HLL cardinality, paging, and the base64 toggle (14); envelope
editor validation by JSON path for each malformed case (8); command console runs, renders each reply
kind, shows Redis errors, and keeps history (6); Containers cache explanation (1); Settings fields and
validation (6); notification flag checkboxes compose and parse the flag string (2); mode-switch typed
confirmation (2); restart typed confirmation with live counts (2); setup wizard (2); Connect snippets
(2); API Explorer routes (1); locale key parity (1); formatters for bytes, counts, scores, and stream
ids (4); empty, loading, and error states for each new panel (4); focus order in new modals (2).
Playwright sweeps screenshot every view in both modes, both themes, and all six locales.

### T-SDK: SDKs (each against both modes)

T-SDK-CS-01 to 60, T-SDK-PY-01 to 60, T-SDK-JS-01 to 60, the same matrix in each language: health mode
(1); typed read and write of each Redis 8 type (8); search and aggregate wrappers and index details
(4); JSON, time-series, and vector wrappers (3); memory stats and top keys, and their Durable errors (4); typed read of each type with paging and
base64 (10); typed write of each type (5); replacing across types (1); envelope errors with JSON path
(2); a command for each family with typed replies (10); transaction commit, watch abort, and runtime
error (3); `Modified` events over WebSockets (1); WebSocket command and memory operations (2); 507
and 409 exception types (3); restart with confirmation (1); settings round-trip (1); model
deserialization from recorded JSON fixtures (1). The JS suite adds `tsc --noEmit` type tests for every
new type.

### T-PST: Postman (Newman)

T-PST-01 the full collection against a Durable stack; T-PST-02 against a Memory node with
Durable-only requests skipped by a variable; T-PST-03 the Data types folder alone; T-PST-04 the Memory
mode folder alone; T-PST-05 every saved example's status matches the live response; T-PST-06 every
request has a `pm.test`.

### T-EXT: Real clients (per target) (`ExternalClientSuite`, D42)

T-EXT-01 to T-EXT-58, each per target, against a server with every listener enabled (S3 keys random per
run, passed to the clients only through their environment). A tool comes from `PEPPERX_CLIENT_<TOOL>`
(`<path>`, `docker`, or `off`), then the `PATH`, then its pinned image in `tests/clients.env`; a case
whose tool is unavailable is skipped with a reason that names the tool. AWS CLI (9): `s3 mb`,
`list-buckets`, `s3 rb`, and `head-bucket` after the delete; `s3 cp` up, down, and to standard output
byte for byte, with `s3 ls`; a 20 MiB `s3 cp` as a three-part multipart upload with the S3 multipart
ETag; `put-object`, `head-object`, and `list-objects-v2` ETags, including an envelope put; `copy-object`
with the COPY and REPLACE directives, tagging REPLACE, and the self-copy rule; object and bucket tagging;
ranged `get-object`, including a suffix range; `delete-objects`; a hash and a sorted set read as their
envelopes with the value type metadata. MinIO client (7): `mb`, `ls`, and `rb`; `cp` and `cat`; `stat`;
`ls --recursive`; `mirror` up and back down; a server-side `cp` across buckets; `rm --recursive`.
`redis-cli` (15): one script per family under RESP2 and `-3`, compared with what Redis 8.12.1 prints
for the same script (strings, keys, hashes, lists, sets, sorted sets, streams, HyperLogLog and bits,
geo, JSON, and `MULTI`/`EXEC`) (11); `--pipe` mass insert of 10,000 keys (1); `--scan --pattern` (1);
`SUBSCRIBE` with a `redis-cli` publisher (1); `-x` and `--raw` with binary values (1).
`redis-benchmark` (2): `SET`, `GET`, `INCR`, `LPUSH`, and `HSET`, unpipelined and with `-P 16`, with no
errors. cURL with jq (15): `GET /`, `HEAD /`, and health; containers; objects (`HEAD` with the
`Content-Length` a `GET` sends, range, metadata, expiry, JSON writes, `nooverwrite`); listing,
enumeration, and search indexes; REST multipart; `/command` for each reply kind; `/transaction`;
envelopes for four types, paging, and a malformed envelope; `/openapi.json`; admin and request history;
the memory routes in each mode; backups in each mode; MCP `initialize` with the session id; `tools/list`
(exactly the 28 tools); `tools/call`. websocat (3): `Health`; `Command`; a subscription that sees a
write made with cURL. Interop scripts (3): redis-py (`tests/redis-py/interop.py`, strict), ioredis
(`tests/ioredis/interop.mjs`, strict), and the Postman collection with Newman. The same scenarios, as
far as a script can check them, are in `tests/*.sh` and `tests/*.bat`, run together by
`tests/clients.sh` and `tests/clients.bat`. Binary keys and the empty key (4, M24-07/08): cURL with jq writes a binary key through `KeyBase64` and reads it through
`?keyBase64=` in both alphabets and octet `?key=`, with `Key` null plus `KeyBase64` in metadata, listing,
and write results; cURL gets the empty-key refusal on the object routes, 400 for disagreeing key sources,
invalid base64, and a malformed `%` escape, and `/command` with `"Key": ""`, an empty `?keyBase64=`, and
an empty `?key=` (no key); the AWS CLI (`list-objects-v2`, `list-objects`, `s3 ls`) and `mc ls
--recursive` list around keys S3 cannot carry (not UTF-8, NUL, a C0 control, U+FFFE, `""`). The CLIs
cannot send NUL in a key, so the NUL refusal is T-BIN-88 (SDK).

### T-BIN and T-EMK: Binary keys and the empty key (per target, with 2N cases) (`BinaryKeySuite`, `EmptyKeySuite`, `KeyCodecSuite`)

The "nasty key set" used throughout: a NUL at the start, middle, and end; a lone `\x80` and `\xff`;
`\xef\xbf\xbd` (the U+FFFD encoding); an overlong `\xc0\x80`; an encoded surrogate `\xed\xa0\x80`; a
truncated sequence `\xe2\x82`; a valid two-, three-, and four-byte character (`\xc3\xa9`, `\xe2\x82\xac`,
`\xf0\x9f\x98\x80`); `\r\n\t` and a space; a key of all `\xff`. Every key starts with the run's `{p}`.

T-BIN-01 to T-BIN-10 (codec, once): every 1- and 2-byte string and 1,000,000 random strings round-trip
through `Decode`/`Encode` (1); valid UTF-8 decodes exactly as `Encoding.UTF8` (1); escapes only in
U+DC80..U+DCFF (1); `Encode` throws on a stray surrogate (1); `RedisKeyComparer` equals unsigned
`memcmp` on random pairs and on surrogate edges (1); `StartsWith` with a prefix ending inside a
character (1); `IsText`, base64 helpers, and `ValidateText` (1); `KeyLockOrder` ids of text keys equal
golden values from before M24, and binary keys get distinct ids (1); `RedisKeyJsonConverter` writes `Key`
null plus `KeyBase64` and reads `KeyBase64` in preference whatever the property order (1); `Decode`
of a valid key allocates only the string (1).

T-BIN-11 to T-BIN-20 (identity, per target): `\xff`, `\x80`, and `\xef\xbf\xbd` are three keys (1);
each key of the nasty set round-trips through `SET`/`GET`/`KEYS`/`SCAN` (1); NUL keys in Durable,
including the extents row bytes (1, Durable); two keys differing in one invalid byte (1); `MSET`/`MGET`
over the whole set (1); `DEL` of the whole set in one call (1); `EXISTS` counts (1); `TYPE` per type on
a binary key (1); `OBJECT ENCODING` (1); `MEMORY USAGE` and Memory accounting for a binary key are
exact (1, Memory).

T-BIN-21 to T-BIN-60 (parity scripts, RESP2 and RESP3, Redis 8.12.1): strings including `APPEND`,
`SETRANGE`, `LCS` across two binary keys, `MSETNX`, `GETDEL`, `SET ... GET` (2); bits, `BITOP` into a
binary destination (1); HyperLogLog, `PFMERGE` (1); keys: `RENAME`, `RENAMENX`, `COPY`, `MOVE`,
`EXPIRE`/`TTL`/`PERSIST`, `TOUCH`, `UNLINK`, `RANDOMKEY` on a one-key database (4); `KEYS` and `SCAN
MATCH` with `*`, `?` (one byte, so `caf?` misses `café` and `caf??` matches), `[\x80-\xff]`, escaped
metacharacters, and `SCAN TYPE` (3); `SORT` with `BY` and `GET` patterns holding binary bytes (1);
`DUMP`/`RESTORE` of every type at a binary key, and a time series `DUMP` byte-equal to Redis (2);
hashes with field expiry (2); lists including `LMOVE`, `LMPOP`, and `BLMOVE` between binary keys (2);
sets including `SMOVE` and `SINTERSTORE` (2); sorted sets including `ZUNIONSTORE` and `ZRANGESTORE` (2);
geo `GEOSEARCHSTORE` (1); streams including `XREAD` and `XREADGROUP` over several binary keys (2);
JSON including `JSON.MGET` and `JSON.MSET` (1); Bloom, Cuckoo, Count-min (`CMS.MERGE`), Top-K,
t-digest (`TDIGEST.MERGE`) (5); time series `TS.CREATERULE` from and to binary keys, `TS.INFO` rule
and source bytes, `TS.MRANGE`/`TS.MGET`/`TS.QUERYINDEX` order across keys differing in case and high
bytes (3); vector sets (1); Query Engine: `PREFIX` with high bytes, a prefix ending inside a character,
document ids in `FT.SEARCH` and `FT.AGGREGATE LOAD @__key`, `FT.INFO` prefixes (3); `MULTI`/`EXEC` and
`WATCH` on binary keys (1); `COMMAND GETKEYS` (1).

T-BIN-61 to T-BIN-75 (Durable storage and server features): column types of `extents.object_key`,
`search_changes.object_key`, and `ts_rules.destination_key` are `bytea`, the two indexes exist, and no
`text_pattern_ops` index remains (1, Durable); a v0.1.4 fixture with ASCII, accented, CJK, and emoji keys
upgrades with every key's bytes unchanged and readable over REST and RESP (1, Durable); `SCAN` coverage
and completion with the new hash expression (1, Durable); REST prefix listing, including a prefix of
all `\xff` and an empty result (1); listing order is byte order and identical in both modes (1);
Durable key length: at the limit, one byte over on `SET`, `HSET`, `RENAME`, and `COPY` with the
documented error (1, Durable); keyspace notification channels and messages for a binary key carry the
exact bytes, asserted directly (2); 2N: a notification for a binary key written on node A reaches a
subscriber on node B with exact bytes (1); 2N: `BLPOP` on a binary key on node B is served by `RPUSH`
on node A (1); `rehydrate --mode Rebuild` restores a binary-keyed string and a binary-keyed hash from
extent files (1, Durable); a structured snapshot with binary time series rule keys restores (1,
Durable); backup and restore of binary keys byte-exact, into the same and a new container (1, Durable);
the backup export holds `KeyBase64` (1, Durable); `Memory`-mode eviction and top keys report binary keys
(1, Memory).

T-BIN-76 to T-BIN-90 (protocols): `/command` with `KeyBase64` writes and reads back the bytes (1);
key sources that name different bytes, invalid base64, and a lone surrogate in `Key` are 400, and
agreeing sources are accepted (1); a `SCAN` reply holding binary keys
comes back with `ReplyEncoding: Base64` (1); a transaction watching a `KeyBase64` key aborts after a
RESP write (1); REST object routes (write, read, head, metadata, expiry, delete) with `keyBase64` (1);
REST `?key=%FF` addresses byte 0xFF (1); an envelope read of a binary-keyed hash (1); `/objects` and
`/objects/enumerate` return `Key` null plus `KeyBase64`, and label search does too (1); WebSocket
`Command` and object operations with `KeyBase64`, and a subscription event for a binary key (2); MCP
`pepperx_command` and an object tool with `keyBase64` (1); S3 ListObjects omits non-text keys and keys
with control characters and stays valid XML, S3 PUT with NUL is 400 (2); parity rows P4, P9, P11, and
P13 with a binary key written over REST and read over RESP and the reverse (1); `/indexes/{name}`
reports `PrefixesBase64` (1).

T-BIN-91 to T-BIN-95 (guards): the source guard test over `src/PepperX.Core` and `src/PepperX.Server`
(1); no error reply anywhere in the suite contains "(Parameter '" (1); the generic key-position test,
which takes every captured command in the parity fixtures, replaces the arguments at its `COMMAND INFO`
key-spec positions with nasty-set keys, parses it, and checks `GetKeys()` re-encodes to those bytes (1);
differential fuzz with the binary key alphabet, 25 commands per seed by default (1); allocation per
`GET`/`SET` unchanged from the M21 baseline (1, Memory).

T-EMK-01 to T-EMK-38: T-STR-51, the empty key as a string (`SET`, `GET`, `APPEND`, `STRLEN`, `INCR`,
`GETRANGE`, `SETRANGE`, `GETDEL`, `MSET`/`MGET` with `""`) (1); the empty key as each type: hash, list,
set, sorted set, geo, stream with a consumer group, JSON, each sketch, time series with a rule from and
to `""`, vector set, and a hash indexed by `FT.CREATE ... PREFIX 1 ""` (15); `TYPE`, `EXISTS`, `DEL`,
`EXPIRE`/`TTL`, `OBJECT ENCODING`, `TOUCH` on `""` (1); `KEYS *` and `SCAN` return `""` and `SCAN MATCH ""`
matches only it (1); `RENAME "" x`, `RENAME x ""`, `COPY "" y`, `MOVE ""` (1); `DUMP ""` and `RESTORE ""` (1);
`SORT ... BY` where the substituted key is `""` (1); `WATCH ""` with `MULTI`/`EXEC` (1); a keyspace
notification on channel `__keyspace@0__:` and message `""` for `__keyevent@0__:set`, asserted directly
(1); 2N `BLPOP ""` served from the other node (1); the command interface: `"Key": ""` is the empty key,
an absent or null `Key` is keyless, on REST, WebSocket, and MCP (3); `Watch[i].Key` of `""` (1); REST
object routes with `key=` and `keyBase64=` empty return the documented 400, on every route (1); WebSocket
and MCP object operations refuse `""` with the pointer to the command interface (1); listings and the
dashboard data show `"Key": ""` (1); S3 listings omit it (1); Durable stores it as an empty `bytea` and a
second empty key in another container is independent (1, Durable); backup, restore, and
`rehydrate --mode Rebuild` keep `""` (1, Durable); Memory eviction can evict `""` and accounts it (1,
Memory); `INFO keyspace` and `DBSIZE` count it (1); events for `""` over WebSocket carry `"Key": ""` (1);
the scripts run in database 13 under the cross-run lock and leave it empty (1).

Added in M24-13: T-BIN-45B, `NOGROUP` errors name a binary key as Redis does, its raw bytes up to the first
NUL (1); T-EMK-39, bits at the empty key, `BITOP` into, from, and over it (1); T-EMK-40, HyperLogLog at the
empty key, `PFMERGE` into and from it (1); T-EMK-41, the empty key beside binary keys in `LCS`,
`SINTERSTORE`, `ZUNIONSTORE`, `RENAME`, `XREAD`, and `COMMAND GETKEYS` (1). T-BIN-91 and T-BIN-93 run once
in `BinaryKeyGuardSuite`; T-BIN-94 runs per target in `BinaryKeySuite`.

Additions elsewhere: T-DSH binary and empty key display, `keyBase64` calls, and action gating (4);
T-SDK binary and empty keys in each SDK against both modes (3 per SDK); T-PST the new folder (1).

### T-ANL: Analytics (per target, with 2N cases) (`AnalyticsHistogramSuite`, `AnalyticsRecorderSuite`, `AnalyticsRollupSuite`, `AnalyticsClusterSuite`, `AnalyticsProtocolSuite`, `AnalyticsApiSuite`)

T-ANL-01 to T-ANL-12, histograms and sketches (`AnalyticsHistogramSuite`): bucket index and bounds at
every power of two and the clamps at both ends (2); p50, p95, p99, and p99.9 within 3.2% of the exact
value for uniform, log-normal, bimodal, and constant samples from 1 µs to one hour (4); merge is
associative and commutative, and merging per-minute histograms equals recording the union (2); codec
round trip including empty, single-bucket, and maximum counts, and corrupt input refused (2); average
and max exact (1); Space-Saving top-K recall above 0.95 for Zipf traffic, and merge keeps the error
bound (1).

T-ANL-13 to T-ANL-22, recorder (`AnalyticsRecorderSuite`): 64 threads recording for 10 seconds give
exact totals (1); draining during recording loses no count (1); status class mapping for every
protocol (1); series cap sends new series to `(other)` and counts the overflow (1);
container cap likewise (1); disabled recording records nothing and allocates nothing (1); zero bytes
allocated per RESP `Record`, measured with `GC.GetAllocatedBytesForCurrentThread` (1); unknown RESP
command maps to `(unknown)` and REST paths map to templates (1); stripes merge to the same result as one
stripe (1); a storm of `MaxSeries` series stays within the reported recorder bytes (1).

T-ANL-23 to T-ANL-34, rollups and queries (per target, `AnalyticsRollupSuite`): every tier equals a
direct aggregation of the same records (2); bucket alignment and point count for hour, day, week, and
month (4); custom from/to picks the documented bucket and `Resolution` (1); a window older than
retention sets `Partial` (1); top-N plus `(other)` sums to the total (1); filters by protocol,
operation, container, node, and status class (1); cube rows equal the sum of detail rows (1); a restart
mid-hour neither drops nor double counts (1, Durable).

T-ANL-35 to T-ANL-42, retention and bounds (per target): each tier pruned at its retention (2); a
shorter retention applies at the next prune (1); under a series storm Memory stays under
`MemoryMaxBytes`, dropping the oldest minute buckets first and keeping coarser tiers (2, Memory);
analytics bytes are reported separately and never cause an eviction or OOM refusal at a full
`MaxMemoryBytes` (1, Memory); request history routes and capture unchanged (1); reset with and without
`confirm` (1).

T-ANL-43 to T-ANL-50, cluster (2N, Durable, `AnalyticsClusterSuite`): different loads on two nodes sum
exactly (1); the node filter isolates one node (1); cluster-scope gauges written once per interval with
two nodes (1); the sampler moves to the other node when the first stops (1); a stopped node's rows still
count until retention, and a lagging live node sets `Partial` (1); two seconds of clock skew stays
within one bucket (1); percentiles of the merged nodes equal those of the union (1); concurrent flushes
from both nodes raise no conflict (1).

T-ANL-51 to T-ANL-62, protocol instrumentation (per target, `AnalyticsProtocolSuite`): REST TTFB at the
headers and below total on a deliberately slow streamed body (1); REST bytes in and out (1); S3
GetObject of a large object with TTFB below total (1); S3 operation names (1); RESP per-command counts
equal `INFO commandstats` calls (1); RESP pipeline of 16 shares one flush end time (1); RESP error kinds
and `@blocking` exclusion from percentiles (1); WebSocket TTFB, total, and sizes (1); MCP over HTTP and
TCP with `TotalMeasured` and `BytesMeasured` as documented (1); connections opened, closed, and peak per
protocol (1); multipart initiated, completed, aborted, and expired counts (1); counts agree with the
Prometheus instruments through a `MeterListener` (1).

T-ANL-63 to T-ANL-72, gauges (per target): Durable disk, database, and per-container bytes (1, Durable);
Memory used, limit, RSS, and per-container bytes (1, Memory); container and object counts (1); keyspace
hits, misses, evictions, and expirations as deltas (1, Memory); per-container cache hit ratio (1,
Durable); active multipart uploads and staged bytes (1); connections gauge with gaps where no sample
exists (1); capacity projection for growing, flat, and shrinking data (1); deleted and renamed
containers display correctly (1); container cap folds the rest into `(other)` (1).

T-ANL-73 to T-ANL-88, API contract (per target, `AnalyticsApiSuite`): each of the eight read routes
returns its documented schema (8); `400` for `range` with `fromUtc`, `fromUtc` after `toUtc`, more than
1,000 points, an unknown metric, groupBy, or protocol (1); top keys `Applicable: false` while
`CaptureKeys` is off (1); keys in top keys and slow requests use `Key`/`KeyBase64` with binary and empty
keys (1); OpenAPI lists every route with examples (1); WebSocket `Analytics` matches REST for each view
(1); MCP `pepperx_analytics` matches REST over HTTP and TCP (1); settings GET and PUT of every Analytics
field with `AppliedLive` and `RestartRequired` (1); `ExcludePaths` keeps the analytics routes out of the
data (1).

T-ANL-89 to T-ANL-94, extras (per target): slow requests honor the threshold, the per-minute limit, the
Memory ring size, and Durable pruning (2); top keys find the hot keys of a Zipf workload on a 1-in-100
sample (1); RESP command families (1); status code and RESP error kind distribution with its cap (1);
client names from `lib-name`, `User-Agent`, and MCP with the cap and `CaptureClients` off (1).

T-ANL-95 to T-ANL-98, overhead (`Test.Performance`, M21 harness): `get-set-small`, `pipeline-16`,
`hash-session`, and `rest-command` with analytics on and off: throughput within 2%, p99 within noise,
allocated bytes per operation unchanged (4).

Additions elsewhere: T-TEL-31 to 37 (the six recorder instruments and the REST response size); T-DSH-101
to 130: URL state parse and write, deep links per tab, and the `/requests` redirect (4); tab keyboard
navigation and ARIA (2); one range control drives every chart in a tab, and a tab switch keeps range and
filters (3); each chart kind renders loading, empty, gap, error, and data (4); data table toggle and aria
summary (2); request history embedded with the shared range (2); Durable-only and Memory-only panels per
mode (3); filters from the catalog and row clicks setting filters (3); top keys disabled state (1);
formatters for latency units, rates, and percent (3); Settings Analytics section validation (2); locale
parity covers `analytics.*` (1); T-SDK-CS/PY/JS-61 to 72 in each language against both modes: each read
method (8), WebSocket `Analytics` (1), reset with confirmation (1), settings round trip (1), model
deserialization from recorded fixtures including `KeyBase64` (1); T-PST-07 the Analytics folder alone,
T-PST-08 the Analytics folder against a Memory node.

### Totals

| Group | Minimum new cases |
|---|---|
| Settings, envelope, algorithms | about 180 |
| Memory driver, metadata, accounting, eviction, expiry | about 280 |
| Durable schema, engine, snapshots | about 100 |
| Engine contract (per target) | about 300 |
| Strings, bits, HyperLogLog, keys, server | about 330 (more with per-command cases) |
| Hashes, field expiry, lists, sets, sorted sets | about 620 |
| Geo, streams, consumer groups | about 280 |
| Transactions, pub/sub, notifications, blocking, atomicity | about 470 |
| JSON, probabilistic types, time series, vector sets, Query Engine | about 1,370 (per target) |
| Parity, fuzzing, interop | about 180 |
| REST, command interface, S3, WebSockets, MCP, telemetry | about 380 |
| Existing suites re-run on the Memory target | about 200 |
| Binary keys and the empty key (M24) | about 135 (per target) |
| Analytics (M25) | about 100 (98 ids, most per target, 8 with 2N), plus about 75 in telemetry, the dashboard, SDKs, and Postman |
| Real clients (D42) | 108 (54 ids per target) |
| **Server-side Touchstone total** | **about 4,800, up from 257** |
| Dashboard, SDKs, Postman | about 290 |

---

## Appendix B: Performance targets

Measured by `Test.Performance` (M21) on one host, with the pinned Redis (persistence off) given the
same cores, the load generator on the same host, loopback networking, 50 connections unless stated,
and 30-second runs after a 10-second warm-up. Ratios are PepperX divided by Redis.

**Memory mode**

| Workload | Throughput | Latency |
|---|---|---|
| `get-set-small`, no pipelining | at least 0.6 of Redis | p50 under 0.3 ms, p99 under 1.5 ms |
| `get-set-small`, pipeline 16 | at least 0.4 of Redis | p99 under 3 ms |
| `set-large` (64 KiB) | at least 0.5 of Redis | p99 under 5 ms |
| `incr-hot-key` (200 connections) | at least 0.5 of Redis, zero errors | p99 under 5 ms |
| `hash-session`, `hash-field-ttl` | at least 0.5 of Redis | p99 under 2 ms |
| `list-queue` | at least 0.5 of Redis | end-to-end p99 under 5 ms |
| `zset-leaderboard`, `geo-search` | at least 0.4 of Redis | p99 under 3 ms |
| `stream-consumer-group` | at least 0.4 of Redis | end-to-end p99 under 10 ms |
| `pfadd-pfcount` | at least 0.4 of Redis | p99 under 3 ms |
| `pubsub-fanout` (100 subscribers) | at least 0.4 of Redis messages delivered | p99 delivery under 10 ms |
| `multi-exec` | at least 0.4 of Redis | p99 under 5 ms |
| `cache-eviction` | at least 0.4 of Redis; hit rate within 3 points of Redis | p99 under 5 ms |
| `json-get-set`, `json-numincrby`, `bf-add-exists`, `topk-add`, `ts-add-range` | at least 0.4 of Redis | p99 under 3 ms |
| `ts-mrange` (1,000 series), `vsim-knn` (100,000 x 384, `Q8`) | at least 0.3 of Redis | p99 under 20 ms |
| `ft-search-text`, `ft-search-hybrid`, `ft-aggregate` (1,000,000 docs) | at least 0.3 of Redis | p99 under 25 ms |
| `rest-command`, `rest-envelope-read` | n/a | p50 under 1 ms, p99 under 5 ms |
| Allocation | at most 256 bytes per `GET`/`SET`/`HGET`/`HSET` beyond the value | n/a |

**Durable mode** (two nodes, compose stack, PostgreSQL on the same host). Durable mode pays a
PostgreSQL transaction per command, so it is not compared with Redis on throughput. Its targets are
absolute: p50 under 3 ms and p99 under 15 ms for single-key data-type commands; zero errors and exact
results in every contention workload; snapshot lag under `StructuredSnapshotDelaySeconds` plus 5
seconds at the `hash-session` rate. Numbers are recorded for every workload so later releases can
track them.

The Memory targets are deliberately below Redis: Redis is single-threaded C with no managed heap,
and PepperX pays for .NET, async dispatch, and a richer object model. If M21 shows a target cannot be
reached without breaking a decision above, the gap and its cause go to the owner before release.

---

## Appendix C: Progress Log

Append one entry per phase gate: date, phase, what was verified, test counts by runner, and any
deviation from this plan (new decisions go into §2 as well).

- **2026-12-05: Plan revised.** Owner agreed to D1, D11, and D18. D14 reworded: Durable mode keeps
  full persistence; only a Memory-mode node does not persist. Native data types are required in both
  modes (D3, D5 to D8, D10, D12, D13). Version is `0.2.0` without `-alpha`, with the README stating
  alpha. All work on `feature/v0.2.0`; merge, push, and `build-all v0.2.0` are the last steps, after
  documentation (D27). Open for the owner: D3, whether any Redis 8 module type (JSON first) belongs
  in v0.2.0.
- **2026-12-05: D3 settled.** Owner: every Redis 8 type is in v0.2.0. Added D28 to D33, phases M11A
  to M11E, the Redis 8 tables in migration 7, `SEARCH.md`, and the T-JSN, T-BLM, T-CUK, T-CMS,
  T-TPK, T-TDG, T-TSR, T-VEC, and T-FTS catalogs. M0 started.
- **2026-12-05: M0 closed.** Enums (`Memory` driver and database, `ValueTypeEnum` with all 14 types,
  `ServerModeEnum`, `EvictionPolicyEnum`, `KeyspaceEventClassEnum`), every new setting with clamping,
  `Validate`, and `Clone`, mode selection (`GetMode`, `SetMode`, `ValidateMode`), `PEPPERX_MODE` and
  `PEPPERX_MEMORY_*` overrides, startup refusal (exit code 2, one line), `ExtentStorageDriverFactory`
  (server and rehydrate now use it), the six new `ApiErrorEnum` values with exceptions and S3 mapping.
  Redis pinned to **8.12.1** (`redis:8.12.1`; bundles JSON, Bloom, TimeSeries, Search, and vector
  sets; 461 commands). Its `notify-keyspace-events` grammar is wider than Redis 7: valid characters
  are `Ag$lshzxeKEtmdnocaSTIV` plus `b`, and `A` now means `g$lshzxetdba`; `KeyspaceEventFlags`
  matches it, including the canonical `CONFIG GET` order, verified against the live server. The
  existing `RespRedisParitySuite` passes against 8.12.1 unchanged, so nothing needed re-baselining.
  Deviation: `Storage.Memory.MaxObjectBytes` may exceed the memory limit (as `proto-max-bulk-len` may
  exceed `maxmemory` in Redis); admission refuses such a write instead of validation. Tests: T-SET-01
  to T-SET-41 (41 cases; T-SET-41 asserts the factories refuse the Memory drivers until M2 and M3 and
  changes then). Console runner: 298 cases, 297 passed, 1 skipped (the opt-in cache soak), on both
  net8.0 and net10.0. Core and Server build with zero warnings; the test projects carry one
  pre-existing NuGet warning on net8.0 (`System.IO.Hashing` 11.0.0 via AWSSDK.Core), to resolve in
  M23-02.
- **2026-12-05: M1-05 done (T-ALG-01 to T-ALG-80, 80 of 80 passing on net8.0 and net10.0).** The
  algorithms live in `PepperX.Core.DataTypes` (`RedisDouble` stands in for the planned
  `ScoreFormatter`, `RedisBitOperations` for `BitOperations`). Findings from the differential run:
  (1) Redis formats doubles with grisu2 (fpconv), which does not always give the shortest digits, so
  `Grisu2` is a direct port and .NET's round-trip formatting is not used. (2) Redis 8 parses decimal
  scores with fast_float, not strtod: a decimal is refused when its 19-digit mantissa's exponent is
  outside [-342, 308], or, with more than 19 significant digits, when it rounds to zero or infinity;
  otherwise underflow gives 0 and overflow gives `inf`. Hexadecimal input keeps the strtod `ERANGE`
  rule. (3) Stream id parts use Redis `string2ull`, which falls back to `strtoull`, so leading
  whitespace, `+`, and `01` are accepted, and the first `-` splits the id (`-0` is invalid).
  (4) An empty score bound parses as 0. (5) `SSCAN ... MATCH *` skips matching, so it returns the
  empty member even though `*` does not glob-match an empty string. (6) Deviation: the reference
  Redis in `docker/compose.test.yaml` is pinned to `linux/amd64`. GCC fuses multiply-adds on arm64,
  so arm64 Redis differs from x86-64 Redis in the last digits of `GEOPOS` and `GEODIST`; PepperX
  matches x86-64, which is verified under emulation on Apple silicon. `RespRedisParitySuite` still
  passes against the amd64 container.
- **2026-12-05: M1 closed.** `ValueType`, `Version`, `MemberCount`, `MemberBytes`, and `EncodingHint`
  on `Extent`, `ObjectMetadata`, `ExtentHeader`, and the read, search, write, cache, and rehydration
  mappings; `ValueType` and `Version` on `ObjectWriteResponse`; `ObjectEventTypeEnum.Modified` and
  `ObjectEvent.ValueType`, `Command`, and `Version` (D22). They persist in PostgreSQL with migration 7
  (M7). `CommandReply` (one kind per RESP3 type, with RESP2 null-array distinction) and
  `CommandReplyJsonMapper` (`{ "Reply": ... }`, `ReplyEncoding`, maps as objects or pair arrays,
  nested errors as `{ "Error": ... }`, transaction bodies); its tests are in T-CMD (M13). Envelopes
  live in `PepperX.Core.DataTypes.Envelopes` (`HashEnvelope`, `ListEnvelope`, `SetEnvelope`,
  `SortedSetEnvelope`, `StreamEnvelope`, `JsonEnvelope`), with `ValueEnvelopePager` (ordering,
  paging, truncation), `ValueEnvelopeWriter`, and `ValueEnvelopeReader`. The reader streams over
  `Utf8JsonReader` in two passes and builds JSON paths only on error, so a 1.5 MiB envelope reads in
  under twice its size in allocations. `ValueSnapshotCodec` (`PXV` codec version 1) keeps what the
  envelope does not: a stream's pending entries, `entries-added`, and `max-deleted-entry-id`. PXE1
  version 2 carries the value type; strings still write version 1 so nodes that predate v0.2.0 read
  them during an upgrade, and only structured values write version 2. Deviations: (1) `IDataTypeEngine`
  is a composition of one interface per operation family, and each family's interface (with its
  request and result types) is added in the phase that implements it, instead of all families in M1.
  (2) The envelope types, pager, reader, and writer cover the Redis 8 types in their own phases (M11A
  to M11E); until then a `BloomFilter` or other Redis 8 envelope is refused with "not supported yet".
  (3) Envelope group and consumer names follow `Encoding` too. Tests: T-ENV-01 to T-ENV-60 (54 pass;
  T-ENV-45 to T-ENV-50 need the engine and object routes and are skipped with that reason until M6 and
  M14).
- **2026-12-05: .NET 8 dropped (D34).** Owner: remove net8.0 from the entire solution. Both `Directory.Build.props` files (server solution and C# SDK) now set `TargetFramework` to `net10.0`; the server image builds on `sdk:10.0-alpine` and runs on `runtime:10.0-alpine`; CI runs net10.0 only. The net8.0-only `System.IO.Hashing` NuGet warning is gone with it, so the whole solution builds with zero warnings. Console runner on net10.0: 438 cases, 431 passed, 0 failed, 7 skipped.
- **2026-12-05: M7 closed (agent track, merged).** Migration 7 ("Native data types"), version-gated and
  idempotent: six new `extents` columns plus a partial stale-snapshot index, the core member tables, and
  the Redis 8 tables, all cascading from `extents`. `Converters` and `PostgresqlExtentMethods` carry the
  new columns, and every write path bumps `version` (create, replace, expiry change, mark deleting,
  sweeper claim, expired tombstone). New SQL is in `Queries/`; row methods are
  `Postgresql{Hash,List,Set,SortedSet,Stream,KeyLock,StructuredValue}Methods`. The v0.1.4 fixture is a
  `pg_dump --inserts` of a database written by a real v0.1.4 node over REST and RESP, with its extent
  files, under `src/Test.Shared/Fixtures/v014/`. Tests: DurableSchema 17 of 17 (T-DMG-01 to T-DMG-15
  plus two), DurableMemberQuery 6 of 6. Deviations: (1) the elided column lists were filled from D28 to
  D32; (2) stream id parts are stored in `bigint` with the sign bit flipped so ids above 2^63 sort as in
  Redis, and entry fields are one varint-framed `bytea`; (3) a structured value's `size_bytes` equals
  `member_bytes`; (4) older implementation files keep their inline SQL, only new tables' SQL is in
  `Queries/`; (5) `IMetadataDatabaseDriver.StructuredValues` (default null) and `Extent.SnapshotUtc`;
  (6) `ExpiryMigrationSuite` accepts schema v6 or later; (7) upserts' prior-state CTEs are
  `MATERIALIZED` without `FOR UPDATE` (the key lock serializes writers, and `FOR UPDATE` hid the prior
  row from `RETURNING`).
- **2026-12-05: M8 part 1 (agent track, merged).** M8-01 (`KeyLockOrder`, `PostgresqlKeyLockMethods`),
  M8-06 (`StructuredSnapshotWriter`, started only when `StructuredValues` is present, flushed on
  shutdown), M8-07 (version 2 rehydration, `StaleSnapshots` and `StructuredRestored` in the report),
  M8-09 (`JanitorService.RemoveOrphanExtentsAsync`, hourly, Info), and M8-10 (cache bypass in the read
  and write services). M8-08's janitor half is done; the replacement half waits for the engine. Tests:
  DurableEngine 10 passed and 11 skipped, DurableSnapshot 24 passed and 4 skipped, skipped cases marked
  "Needs the Durable engine (M8-02)". Deviations: (1) an orphan file is removed only when its container
  exists in the database and the extent is newer than the container row, so a fresh database pointed at
  existing storage keeps files rehydration needs (a restored older backup with newer storage can still
  lose files of containers that existed at backup time; documented in M22); (2) file age comes from a new
  default member `IExtentStorageDriver.GetLastWriteUtcAsync` (null skips the file);
  (3) `IExtentMethods.ReadExistingIdsAsync` is a default member; (4) a structured value with no snapshot
  yet has no expiry sidecar, and its first snapshot carries the expiry; (5) the snapshot payload is
  encoded in memory, not paged. Merged regression on net10.0: 510 cases, 488 passed, 0 failed,
  22 skipped.
- **2026-12-05: Engine contract (agent track, merged; M1-02 completed for the core types).**
  `IDataTypeEngine` composes `IStringEngine` (16 operations), `IBitEngine` (7), `IHyperLogLogEngine`
  (3), `IKeyEngine` (18), `IHashEngine` (17), `IListEngine` (13), `ISetEngine` (12), `ISortedSetEngine`
  (19), `IGeoEngine` (6), `IStreamEngine` (24), `IValueEngine` (envelope read and replace, version for
  `WATCH`; 3), and `IDataTypeTransactionEngine` (a batch under every key's lock). Every operation is
  `Task<TResult> XAsync(DataTypeContext, TRequest, CancellationToken)`; `DataTypeContext` carries the
  container, source, reply protocol, an optional frozen clock, `NoTouch`, and a database resolver.
  Errors are `CommandException` with Redis's exact text (`RedisErrors`). Argument parsing is shared in
  Core: `DataTypeCommandParser.Parse` turns arguments into a `DataTypeCommand` (request, engine call,
  and reply mapper), and each family's `*Replies` class builds the exact RESP2 or RESP3 reply, so RESP,
  REST, WebSockets, and MCP parse and reply identically (the non-RESP surfaces use the RESP3 shapes).
  About 210 commands parse, with arity and flags matching `COMMAND INFO`. Tests: the parser suite 64 of
  64 against Redis 8.12.1; `DataTypeEngineContractSuite` (T-ENG) has one case per operation (130 with
  replies captured from Redis, 9 engine-only), and its 139 engine cases are skipped until M6 and M8.
  Deviations: (1) Redis 8.12 core additions are in (`DELEX`, `DIGEST`, `MSETEX`, `INCREX`, `SET IFEQ`
  and related, `LMOVEM`, `ZMOVE`, `XNACK`), plus `SORT` and `SORT_RO`; (2) out: set-member expiry,
  `AR*` arrays, `HIMPORT`, `HOTKEYS`, `XCFGSET`, `XIDMPRECORD`, `DUMP`, `RESTORE`, `FLUSHALL`, and
  `MEMORY` other than `USAGE`; `XADD IDMP` and `IDMPAUTO` are refused; (3) argument errors are raised
  before key checks, so a command wrong both ways reports the argument error where Redis may report
  `WRONGTYPE`; (4) `SET ... IFDEQ <bad digest> GET` on a string replies once with the error, where
  Redis 8.12.1 sends two replies; (5) `INCRBYFLOAT` and `INCREX` beyond the double range give
  infinity. Finding: Redis 8.12.1 crashes on `XAUTOCLAIM ... COUNT 9999999999999` and on
  `ZRANDMEMBER` or `HRANDFIELD` with a huge negative count against an existing key; tests send such
  counts only to missing keys. Merged regression on net10.0: 715 cases, 554 passed, 0 failed,
  161 skipped (139 T-ENG engine cases and the 22 before).
- **2026-12-05: M2 to M5 closed (agent track, merged).** M2: `MemoryPayload`, `MemoryPayloadStream`,
  `MemoryExtentStorageDriver` (T-MSD 40 of 40, storage contract 6 of 6 on both drivers). M3:
  `MemoryStore`, containers, entries, per-type values (`ByteKey`, `MemoryDeque`, `SkipList`,
  `StreamTree`), `MemoryLockTable`, and `MemoryMetadataDatabaseDriver` with seven method classes (T-MMD
  60 of 60); every `Database*Suite` runs on the Memory target with the same case list (D26). M4:
  `MemoryStatistics`, `EvictionPool`, `MemoryEvictor` with all eight policies, Redis's LRU clock and LFU
  counter, live settings (T-ACC 27 passed and 3 skipped; T-EVI 29 passed and 16 skipped; the 300 s soak
  passed and runs only with `PEPPERX_SOAK_SECONDS`). M5: `MemoryExpiryIndex`, lazy expiry,
  `MemoryActiveExpiry` for keys and hash fields within the 25 ms budget (T-EXP 13 passed and 27 skipped).
  Skipped cases need the engine and server wiring (M6). Deviations: (1) `EnumerationQuery.ValueTypes`
  added; Memory filters on it, PostgreSQL does not yet (M8); (2) leases are no-ops in Memory mode, so
  `DatabaseLease` assertions branch on target; (3) Memory differs from PostgreSQL in that a missing
  container gives 404 rather than a key error, deleting a container removes its remaining entries, key
  order is ordinal rather than collation order, and the node table has one row; (4) `MemoryContainerGate`
  is not built yet and `MemoryLockTable.GetOrderedStripes` orders multi-key stripes (M6 adds the gate);
  (5) eviction counters live in `MemoryStatistics`, telemetry is M15; (6) heap measurements use a forced
  compacting collection because `GC.GetTotalMemory` over-reported by about 2x, and the heap measured 1.05
  times the accounted bytes; (7) a seekable payload larger than the memory limit is refused up front,
  and a write eviction could never satisfy skips eviction, so an oversized value never empties the
  store; (8) when the last hash field expires, the key's removal is reported through `HashFieldsExpired`
  with `KeyRemoved` (M6 maps it to `hexpired` then `del`). Merged regression on net10.0: 979 cases, 771
  passed, 0 failed, 208 skipped.
- **2026-12-05: Owner decisions.** D35 (upgrade Npgsql to 11.x after the M8 merge) and D36 (keep the
  Redis 8.12 additions; add `FLUSHALL`, set-member expiry, and `DUMP`/`RESTORE`). New phases M10A and
  M11F. The orphan-file policy of the janitor (M8-09) is open for discussion with the owner.
- **2026-12-05: D37 decided (owner).** Backups become first-class database records, with
  `backup_extents` referencing `backups` and `extents`, a computed reference check, `Retained` and
  `Pending` extent states, immutable snapshot extents, and report-only handling of unreferenced files,
  replacing the M8-09 orphan deletion. New phase M8A after M8. Owner: every change is whole-product
  (server, API, dashboard, SDKs, Postman, documentation, tests).
- **2026-12-06: M6 closed (agent track, merged).** `MemoryDataTypeEngine` implements every core
  operation (per-family commits from six sub-agents), with the container gate, exact accounting, and
  events on `ObjectEventBus` (Redis notification name in `Command`; eviction is `Deleted` with reason
  `Evicted`). Memory-mode server wiring (M6-02), rehydrate refusal (M6-03), and the stats memory section
  (M6-04). Test helpers gained the Memory target (`TestTarget.Current`), and every existing suite that is
  not inherently Durable runs on it. Tests: T-ENG 140 of 140 on Memory; T-SRV 33 of 35 (T-SRV-23 waits
  for `pepperx.mode` in M15, T-SRV-31 is the docker smoke test in M19); T-ACC, T-EXP, T-EVI, and
  T-ENV-45..50 un-skipped except cases that need RESP (M9), notifications, `WATCH`, or blocking (M12),
  or telemetry (M15). Bugs found by running the existing suites in Memory mode and fixed: Local delete
  coordination released its lock on another thread after an await (replaced with an async-safe lock);
  Local delete now tombstones before draining reads; extent ids minted in the same millisecond could
  sort backwards and break paging (now strictly increasing per process); RESP `OOM` text; MCP error
  prefixes; `TOUCH` under `CLIENT NO-TOUCH`; `OBJECT ENCODING raw` after in-place string edits.
  Deviations: (1) `DBSIZE` counts an expired key until reclaimed, as Redis does; (2) `HINCRBYFLOAT` and
  `INCRBYFLOAT` use 64-bit doubles where Redis uses long double; (3) `GEOADD` publishes `geoadd` where
  Redis publishes `zadd`; (4) approximate stream trim uses a fixed node size of 100; (5) `COPY` of
  Redis 8 types errors until their phases; (6) `SPOP` and `SRANDMEMBER` with a count are O(set size);
  (7) envelope replace ignores `MetadataObject`. Merged regression on net10.0 with the reference Redis up: 1132 cases, 1098 passed, 0 failed, 34 skipped. Incident: the reference Redis hung after a RediSearch
  assertion (`object.c:1168 'o->type == OBJ_STRING'`) triggered by the M11E agent; restarted by the
  coordinator, and the trigger is being isolated.
- **2026-12-06: M11F-01 core types (agent track, merged; checkbox stays open for the module types).**
  `src/PepperX.Core/DataTypes/Rdb/`: `Crc64`, `LzfCodec`, `ListpackCodec`, `IntsetCodec`, decode-only
  `ZiplistCodec` and `RoaringBitmapCodec`, and `RdbValueCodec`, which decodes every core-type encoding
  Redis 8.12.1's `RESTORE` accepts (streams v1 to v5 included) and encodes as Redis does at default
  thresholds. Contract: `IDumpEngine` (not yet composed), `RestoreRequest.Prepare` with Redis's error
  order, `DumpCommandParser`. `RdbValue` carries the envelope plus what it cannot hold (set-member
  expiries, consumer times, `XNACK` state, idempotent-producer state). Tests: 82 vectors captured from
  Redis 8.12.1 (`tests/rdb/capture_rdb_vectors.py`); T-RDB 279 passed, 13 skipped (module types and
  engine integration). Deviations: large sets and hashes, and layouts that depend on a value's history,
  are checked by value rather than bytes (Redis orders them by a per-process seed or by history);
  key metadata, ARRAY, GCRA, and template REF types are refused as "Bad data format". Findings:
  `RESTORE` ignores trailing bytes; a zero CRC skips the check; Redis drops idempotent-producer records
  older than `stream-idmp-duration` when loading a stream, so the IDMP vector is excluded from the live
  round trip (the merge regression's one failure, fixed by that exclusion).
- **2026-12-06: M11B-01 and M11B-02 (agent track, merged).** Scaling Bloom, Cuckoo, Count-min,
  Top-K (HeavyKeeper), and t-digest with RedisBloom's hashing and layouts, `SketchStorage` with
  page-addressable images and dirty-page tracking for `sketch_pages`, the `SCANDUMP`/`LOADCHUNK` chunk
  codec, five family contracts with parsers and replies (`ProbabilisticCommandParser`, not yet central),
  `SketchEnvelope`, and 580 Redis vectors. Tests: 39 passed, 25 skipped (engine integration); every
  captured script replays byte for byte in Memory and Durable style, RESP2 and RESP3; Bloom and Cuckoo
  dumps cross-load both ways. Deviations: `CF.COMPACT` is flagged write; `TDIGEST.RESET` zeroes unused
  nodes. Findings: `CF.RESERVE k 10 X MAXITERATIONS` (keyword last) reads past the arguments in the
  Redis source (suspected crash, never sent); `TOPK` truncates items at a NUL byte (mirrored).
- **2026-12-06: M11D-01 (agent track, merged).** `HnswGraph` (Redis's insert, delete with relinking,
  `EF`, `FILTER-EF`, `TRUTH`, level draw, defaults), `VectorQuantizer`, `RandomProjection`,
  `VectorFilterExpression`, `IVectorSetEngine` for all 13 `V*` commands, Durable row codec and per-node
  graph cache, envelope and snapshot. Tests: T-VEC 47 passed, 9 skipped (engine integration); 519
  captured commands replay in both protocols; recall at least 0.95 at default `EF` on 100,000 vectors
  and after deleting half of a set. Deviations: `NOQUANT` scores may differ from Redis by one float ulp
  at some dimensions (order matches); `hnsw-max-node-uid` after a Durable rebuild is the largest stored
  id. Findings: `TRUTH` ties come out oldest first; `FILTER "."` compiles and matches nothing.
- **2026-12-06: M8 closed (agent track, merged).** `PostgresqlDataTypeEngine` for every core operation
  (one transaction per command under ascending advisory locks), the `INCR` family and other
  read-modify-write string commands under the key lock (`Resp.CasRetryCount` ignored and obsolete),
  list positions and renumbering, rank queries, stream ids and pending lists, hash field expiry in every
  query and the sweeper, string and structured replacement, and the transaction engine. Two-node cases
  exposed a pool exhaustion (commands now return their connection before after-commit work) and slow
  `SCAN` pages (`ix_extents_scan` in migration 7). Snapshot lag metrics added. Tests: T-ENG 141 of 141
  on Durable, T-DEN 53 of 53, T-DSN 28 of 28, T-DHF 5 of 5. `PepperXServer.DataTypes` is the Memory
  engine in Memory mode and the Durable engine in Durable mode. Deviations: expiry clamped to year
  9999; `SCAN`-family cursors are key-hash based; Durable `TOUCH` keeps no access clock (`OBJECT FREQ`
  refused, `IDLETIME` from last change); `MEMORY USAGE` is an estimate; long-double float text is
  emulated; set algebra, sorted-set combines, and geo searches load whole values; `~` trims exactly and
  trimming does not move the max deleted id; a hash's member count includes expired fields until the
  sweeper runs; snapshot reads use a database snapshot rather than the key lock. Merged regression
  (with M6, M11B, M11D, M11F) on net10.0: 1727 cases, 1659 passed, 0 failed, 68 skipped.
- **2026-12-06: M11C-01, M11A-01, and the M11E core (agent tracks, merged).** Time series:
  `TimeSeriesChunk` matching Redis's chunk sizes, all 15 aggregators of 8.12.1, alignment, empty
  buckets, filters, `LabelFilter`, `CompactionRule` with saveable bucket state, duplicate policies,
  retention, `GROUPBY`/`REDUCE`, `ITimeSeriesEngine` (21 commands), shared operations over abstract
  sample stores and keyspaces, envelope and snapshot; T-TSR 25 passed and 11 skipped, 784 captured
  commands byte for byte in RESP2 and RESP3. Durable integration needs a `ts_rules.state` column.
  Finding: RedisTimeSeries 8.12.1 looks up compaction keys in db 0 from any other database, so
  `LATEST` and past upserts misbehave outside db 0 (PepperX does not copy this). JSON: ordered document
  model with typed arrays, a port of RedisJSON's parser, formatter, and JSONPath (filters, recursive
  descent, slices, unions, functions, legacy paths), `IJsonEngine`, shared `JsonOperations`; T-JSN 110
  passed and 10 skipped, 1,364 captured commands byte for byte. Deviations: multi-path `JSON.GET` and
  `EXPAND` maps follow argument or document order; `JSON.DEBUG MEMORY` reports the accounting estimate;
  `FORMAT BSON` is refused. Finding: `JSON.SET k $[0] '"x"'` on a typed array is a likely crash input
  (never sent). Query Engine core: `FT.CREATE`/`FT.ALTER` schema parser, tokenizer, stop words, Snowball
  stemmers, Double Metaphone, query parser for dialects 1 to 4 with `FT.EXPLAIN` output matching 724
  captured replies byte for byte, an in-memory index, the seven scorers with `EXPLAINSCORE`, the
  `FT.AGGREGATE` pipeline with `APPLY` and all 15 reducers, and `ISearchEngine` (32 operations); Search
  suites 158 passed and 6 skipped. Deviations: Chinese segmentation not ported; aggregate groups in
  first-seen order; `GEOSHAPE` planar; legacy `FT.ADD`/`FT.DEL`/`FT.GET`/`FT.MGET`/`FT.DROP` left out per
  §6. Finding: `FT.CREATE ix SCHEMA t TEXT WEIGHT` (WEIGHT last) crashed and hung the reference Redis
  (assertion `object.c:1168`). Merged regression on net10.0: 2047 cases, 1952 passed, 0 failed,
  95 skipped.
- **2026-12-06: D35 done.** Npgsql 11.0.0 (from 10.0.4). Full regression on net10.0 unchanged: 2047
  cases, 1952 passed, 0 failed, 95 skipped.
- **2026-12-06: M11A-02 (agent track, merged).** JSON in both engines: key locks, accounting, eviction,
  expiry, `Modified`/`Deleted` events with `json.*` names, `COPY`, `RENAME`, `DEL`, envelopes,
  snapshots, rehydration, `TYPE ReJSON-RL`, `SCAN ... TYPE`, `Storage.MaxJsonDocumentBytes` (env
  `PEPPERX_MAX_JSON_DOCUMENT_BYTES`), and `JsonCommandParser` registered centrally. Durable
  `json_documents` stores the canonical text, a NUL, and one byte per array recording its element type,
  with exact number parsing on load, so reloads keep values and typed arrays. Tests: JsonEngine 113 of
  113 (Durable), JsonEngineMemory 112 passed and 1 skipped, 106 captured Redis blocks replayed through
  both engines byte for byte in RESP2 and RESP3, T-ENG-140 to T-ENG-161. Deviations: one `Modified` per
  changed key per command (Redis emits one per `JSON.MSET` triplet); Memory may briefly overcommit
  during a write that settles its size afterwards; a failed write keeps changes made before the error
  (as RedisJSON does); arrays arriving through an envelope or snapshot have their element types
  re-inferred. Infrastructure: with seven agents running full suites, the shared test PostgreSQL filled
  its 4 GB tmpfs and then ran out of connections; idle test databases were dropped, agents moved to
  private PostgreSQL instances, and merge regressions now run on a dedicated instance (port 5434).
  Merged regression on net10.0: 2313 cases, 2220 passed, 1 failed, 92 skipped; the failure
  (`ExpiryProtocols` S3 metadata, a short-TTL timing check under heavy machine load) passed 3 of 3 on
  rerun.
- **2026-12-06: M13-01, M13-02, and the structured-value parts of M14 (agent track, merged).**
  `POST /v1.0/containers/{c}/command` and `/transaction` (with `Watch`) through the shared parser,
  engine, and `CommandReplyJsonMapper` (`DataTypeService`, `CommandRoutes`); envelopes on REST GET,
  HEAD, PUT, and POST `/object` with paging, Range, value-type headers, and `valueType` filters; S3
  GetObject, HeadObject, ranged reads, and PutObject with the envelope content type; WebSocket `Command`
  and `Transaction` and envelope object operations; MCP `pepperx_command` and `pepperx_transaction` with
  full schemas and envelope support in the object tools; OpenAPI "Data Types" tag. Fixes: Durable
  structured reads over the object protocols failed because the read-lease query omitted the value-type
  columns; an emptied Durable stream envelope now deletes the key; MCP results show enum names. Tests on
  both targets: CommandInterface 47 passed and 3 skipped (JSON, time series, Bloom through `/command`
  until their parsers were central), StructuredValueRest 36 of 36, StructuredValueProtocol 42 of 42.
  Deviations: a transaction with an unparsable command returns `EXECABORT` text plus the index and
  error; a `Watch` version of 0 means the key did not exist; `COPY`/`MOVE` to another database are
  refused as `CommandNotAllowed`; `ArgumentEncoding: Base64` added; `MemberBytes` follows each engine's
  measure (payload bytes in Durable, accounted bytes in Memory). The container default TTL still
  applies to structured writes (resolved in `ObjectWriteService` before the engine call, P2). Merged
  regression on net10.0 (dedicated PostgreSQL): 2569 cases, 2471 passed, 0 failed, 98 skipped.
- **2026-12-06: M11C-02 (agent track, merged).** Time series in both engines: per-container label
  index kept current on every insert and removal, compaction writes in the same atomic step as the
  feeding sample (Memory locks rule-linked keys; Durable commits them in one transaction), retention on
  write and in the Durable sweeper, `TYPE TSDB-TYPE`, `COPY` (samples and labels, not rules, as Redis),
  `RENAME` re-pointing rule links, envelopes, snapshots, rehydration, `ts.*` events, and the central
  parser registration. Migration 7 gains `ts_rules.state`, `position` on `ts_labels` and `ts_rules`
  (order as given), and an index on `ts_rules.destination_key`. Tests: TimeSeriesEngine 13 passed and 5
  skipped (blocking `TS.READ` and notification delivery wait for M12), 785 captured commands replayed
  through both engines in RESP2 and RESP3, T-ENG-TS-01 to 17 on both targets. Deviations: Durable
  stores samples without chunks, so `TS.INFO` chunk fields are computed; Durable retention trims once
  per chunk's worth of samples. Merged regression on net10.0: 2608 cases, 2517 passed, 0 failed,
  91 skipped.
- **2026-12-06: M11B-03 (agent track, merged).** Probabilistic types in both engines: `IBloomEngine`,
  `ICuckooEngine`, `ICountMinEngine`, `ITopKEngine`, and `ITDigestEngine` composed into `IDataTypeEngine`
  and `ProbabilisticCommandParser` registered centrally. Memory runs each command over a `SketchKeyState`
  under the key lock (merges lock all keys in key order), charges growth at `AllocatedBytes + 128`, and
  every write reserves one byte first as the deny-OOM check. Durable loads from `sketch_meta` and
  `sketch_pages` and writes only dirty pages (`PostgresqlSketchMethods`, `SketchQueries`). A sketch counts
  as one member in both engines (Memory was 0), so an in-place change never deletes the key. `COPY`,
  `RENAME`, envelopes, snapshots, and rehydration cover all five types; `Modified` events carry the
  lowercase command names. Tests: T-BLM, T-CUK, T-CMS, T-TPK, T-TDG 81 passed and 15 skipped (protocol
  paths, notifications, `DUMP`/`RESTORE`); T-ENG-PRB-01 to 43 on both targets. Deviation: `CF.COMPACT`
  carries Redis's flags (readonly, fast) but both engines still save and version the change. Finding:
  RedisBloom 8.12.1 publishes no command-named keyspace events for BF, CF, CMS, TOPK, or TDIGEST, only
  `new` on creation (`TDIGEST.MERGE` publishes `new` even when the destination exists, plus `keymiss`),
  so M12 must not turn these `Modified` names into keyevents. Merge: the T-ENG coverage check now has one
  rule, numeric ids T-ENG-001 onward in sequence plus groups (`TS`, `PRB`) each numbered in sequence
  within the group, one case per operation either way. Merged regression on net10.0: 2723 cases, 2644
  passed, 0 failed, 79 skipped.
- **2026-12-06: M11D-02 (agent track, merged).** Vector sets in both engines: `IVectorSetEngine` composed
  into `IDataTypeEngine` and `VectorSetCommandParser` registered centrally. Memory keeps a `VectorSet` per
  key; writes (`VADD`, `VREM`, `VSETATTR`) hold the key lock and the value's write lock, reads take the
  value's read lock after releasing the key lock, so searches run concurrently. Durable stores
  `vset_meta` and one `vset_elements` row per element (`PostgresqlVectorSetMethods`, `VectorSetQueries`)
  with a per-node `VectorSetGraphCache` keyed by extent id and version (another node's write forces a
  rebuild; bypassed inside `MULTI`); `VSIM ... TRUTH` or a set below `Storage.VectorExactScanThreshold`
  (env `PEPPERX_VECTOR_EXACT_SCAN_THRESHOLD`) is an exact scan over rows. `TYPE vectorset`, `SCAN TYPE`,
  `RENAME`, `DEL`, `MEMORY USAGE`, envelopes, snapshots, and rehydration work; `COPY` replies "ERR not
  supported for this module key", as Redis does. Tests: T-VEC 64 passed and 1 skipped (notification
  delivery, M12); T-ENG-VEC-01 to 13 on both targets. Deviations: Durable search below the exact-scan
  threshold orders ties oldest first; Durable reads take a shared advisory lock. Event names `vadd`,
  `vrem`, and `vsetattr` are unconfirmed against Redis (notifications are off on the reference). Merge:
  the Durable engine now names the `Deleted` event for a value emptied by a command `del` (it had none),
  matching Memory for every type; the T-ENG coverage rule gained the `VEC` group. Merged regression on
  net10.0: 2758 cases, 2687 passed, 0 failed, 71 skipped.
- **2026-12-06: M8A-01 to M8A-08 (agent track, merged; D37).** Migration 7 gains `source_extent_id`,
  `file_extent_id` (FK RESTRICT), `backups`, and `backup_extents` (backups CASCADE, extents RESTRICT), all
  idempotent; extent states `Pending`, `Retained`, and `Snapshot`. Every extent file write records a
  `Pending` intent first (intent rows use their own small connection pool, since the engine records one
  while holding a main-pool connection), and the janitor reclaims stale intents. One destruction
  chokepoint (`ExtentReclaimer`) decides at destroy time, under the row lock, whether a backup or restored
  object still references an extent (`Retained`) or it is destroyed; no count is stored. Orphan deletion
  is replaced by reporting (Warn log, `pepperx.storage.unreferenced_files`/`_bytes`, `rehydrate --mode
  Verify`). `BackupService` (container or node, sync or async, retention by days and count, restore into
  the same or a new container sharing extents), REST `/v1.0/backups`, WebSocket `Backup*`, MCP
  `pepperx_backup_*`, and `rehydrate --from-backup <id> [--clear]`; Memory mode answers 409
  `NotSupportedInMode`. Fix: an `ObjectReadService` cache miss cached metadata without labels and tags.
  Tests: T-BKP 50 of 50; T-DEN orphan cases now assert reporting. Deviations: the extents-to-containers
  foreign key is replaced by an insert-time check so a referenced extent can outlive its container;
  snapshot rows use state `Snapshot`; restored structured values lose their metadata object; a backup
  captures strings and structured values at slightly different moments; restore holds the export in
  memory; `ExpiredRemoved` in rehydration now means "not restored, file kept"; a storage-only rebuild
  does not recover `Retained` objects (use `--from-backup`). M8A-09 stays open (Grafana, dashboard, SDKs,
  Postman, docs). Merge: the branch had rewritten three CRLF files as LF; they were merged with line
  endings normalized and kept CRLF. Merged regression on net10.0: 2808 cases, 2737 passed, 0 failed,
  71 skipped.
- **2026-12-06: M9, M10, M10A, and M11 (agent track, merged).** RESP restructure: `RespProtocolHandler` does
  framing, connection state, and dispatch only; every command registered in `DataTypeCommandParser` runs on
  the mode's engine, so the Redis 8 types are reachable over RESP. `RespServerCommands` (PING, HELLO, AUTH,
  SELECT, CLIENT, COMMAND, CONFIG, INFO, ...), `RespCommandTable` from Redis 8.12.1's captured `COMMAND
  INFO`/`DOCS`, `RespReplyWriter`, commandstats and errorstats. `RedisScript` and `RedisParityRunner` drive
  parity suites against Redis 8.12.1 in RESP2 and RESP3: T-STR, T-BIT, T-HLL, T-KEY, T-SRVC, T-HSH, T-LST,
  T-SETD, T-ZST, T-GEO, T-XST, T-XGR, per target. M10A (D36): `FLUSHALL` and set-member expiry (`SADDEX`,
  `SEXPIRE` family, `STTL`, `SPERSIST`) in both engines, `set_members.expires_utc` with two indexes and a
  `hash_fields` ordinal column in migration 7, the sweeper removes expired members (`sexpired`); T-SME,
  T-FLA, T-ENG-044a and T-ENG-086a to 086d. About 30 parity bugs fixed in both engines (geo near poles and
  the antimeridian, stream envelope data loss, small-hash and intset reply order, `OBJECT ENCODING`
  thresholds, xSCAN on small values, `COMMAND INFO`/`GETKEYSANDFLAGS`). M10-06 stays open (sets and sorted
  sets report the small encoding again after shrinking). Unfixed deviations: keys decode as UTF-8, so invalid
  bytes do not round-trip and Durable fails on a NUL byte; the empty key is refused and Memory leaks "Value
  cannot be null"; small mixed sets are not in insertion order in Durable; set-member TTLs are not carried by
  envelopes or snapshots; Memory `FLUSHALL` inside a transaction skips its own container's lock (deadlock
  risk once `MULTI` lands in M12); `MEMORY STATS` missing; `lrm` eviction policies unsupported; `CONFIG SET
  maxmemory` refused in Durable; Durable `INFO keyspace` reports expires=0; geo trig may differ in the last
  digit off Linux (about 0.13%); `COUNT` ties may reorder; stream radix-tree-nodes approximate. Infra:
  Durable concurrency cases capped at 16 engine calls; `RawResp` reads synchronously and starves the pool at
  200 clients; the RESP parsing library is very slow at about 20,000 arguments. Branch run: 3477 cases,
  3364 passed, 0 failed, 113 skipped. Merge: the T-ENG rule accepts lettered inserts in the numeric series;
  the sweeper runs hash fields, set members, then time series retention; RESP arity errors for `V*` now use
  the upper-case name, as the parser does (T-SRVC-05 failed on both targets without it). Merged regression
  on net10.0: 4238 cases, 4146 passed, 3 failed, 89 skipped; after the arity fix T-SRVC-05 passes on both
  targets, and the third failure (DurableSchema version bump, a -1 ms expiry judged on the PostgreSQL clock)
  passed 3 of 3 on rerun and is fixed by the M20 timing merge.
- **2026-12-06: M20 timing-test hardening (agent track, merged).** Durable expiry is checked against
  PostgreSQL `now()` while expiries are set from the local clock, so single checks right after short TTLs
  raced. Tests now wait for the state (`Test.Shared/TestWait`, up to 30 s) instead of fixed sleeps:
  ExpiryProtocols, RespRedisParity (eventual `EXISTS` steps, TTL tolerances widened by the script's run
  time), DurableHashFieldExpiry (frozen command time), ExpirySweeper, ObjectExpiry, ExpiryRehydration,
  DatabaseLease, DurableSchema, TimeSeriesEngine, JsonEngine, ObjectLifecycle, and MultiNodeSemantics.
  Wall-clock budgets (T-EXP-19, T-SRV-27) take the best of several attempts; the DurableSnapshot lag case
  asserts the recorded lag lies between the delay and the measured elapsed time. A rare product race was
  seen once in `ContainerCacheConcurrency.ReconfigureUnderLoad` (NullReferenceException in the cache code
  while settings change under load; not reproduced in 30 runs; the test now records stack traces). Branch:
  0 failures in 3 parallel full runs under load. Merge: the same pattern applied to tests the other
  branches added (T-VEC-50, the sketch expiry case, T-KEY-27, T-SME-29 and 30), and T-XST-42's exact-trim
  bound is judged on the best of three runs (it took 2.1 s once under load, 0.75 s alone). Merged
  regression on net10.0: 4238 cases, 4149 passed, 0 failed, 89 skipped.
- **2026-12-06: M18 and the Newman scripts of M20-07 (agent track, merged).** Collection and
  environment: `memoryBaseUrl`, a Data types folder (an envelope for every core type, paging, `/command`
  per family, errors, transactions with WATCH and EXECABORT), a Redis 8 types and search folder (search
  requests tolerate "unknown command" until M11E), a Memory mode folder written from M13-03, a Backups
  folder, saved examples on 131 requests, and `pm.test` assertions on all 210. A first request records
  the node's mode so expectations adjust. `tests/newman.sh` and `.bat` take a base URL and exit
  non-zero on failure. Newman: 520 assertions, 5 failed, all on M13-03 Memory routes not built yet.
  Fixes: backup restore compared local-time export timestamps with UTC and skipped objects expiring
  within the host's UTC offset (T-BKP-51); the old JSON write request sent `Data` instead of
  `DataBase64`. Open: S3 UploadPartCopy returns 501 because the S3 library refuses it before PepperX's
  handler. M18-02A and M18-03 tick once M11E and M13-03 land. Merged regression on net10.0: 4239
  cases, 4150 passed, 0 failed, 89 skipped.
- **2026-12-06: M17 SDKs (agent track, merged).** C#, Python, and JavaScript at 0.2.0: models for
  every envelope type (C# names the JSON envelope `JsonDocumentValue` to avoid clashing with
  `System.Text.Json.Nodes.JsonValue`), command and transaction with WATCH, typed reads with paging and a
  page walker, typed writes, per-type wrappers, backups, health and mode, restart with confirmation, six
  typed errors, unknown event types mapped to a fallback, data-types walkthroughs in all three, READMEs.
  Search wrappers are `SearchIndexAsync`/`AggregateIndexAsync`. Tests against a Durable and a Memory
  node: C# 38 passed and 3 skipped on each, Python 64 and 65 passed, JS 57 and 58 passed; skips are
  the M13-03 memory routes, the WebSocket `Memory` operation, and search. Written from the plan and to
  be checked when M13-03 lands: `GET /v1.0/admin/memory`, `/admin/memory/top-keys`, the WebSocket
  `Memory` operation, `ValueTypes` on the event filter. M17-01 and M17-02 stay open for those and a
  `SearchIndexInfo` model. Server findings passed to the M13 to M15 track: an unknown WebSocket
  operation gets no reply; WebSocket `Health` lacks `Mode`. SDK-only merge; server regression
  unchanged (4239 cases, 0 failed).
- **2026-12-06: M13-03 to M13-06, M14, M15 (agent track, merged).** Memory admin routes
  (`GET`/`PUT /v1.0/admin/memory`, `GET /v1.0/admin/memory/top-keys?count=&container=&valueType=`;
  Durable answers 200 with `Applicable: false`, and `PUT` 409 `NotSupportedInMode`), stats
  `KeysByType` and `Snapshots`, settings blocks `Memory`, `StructuredValues`, `RespDataTypes` with
  `AppliedLive` and `RestartRequired` (`Warnings` carries only mode-switch data-loss notices), OpenAPI for
  every new route, request history. S3 503 SlowDown under memory pressure; WebSocket `Memory`,
  `MemoryTopKeys`, `MemoryUpdate`, `ValueTypes` event filter, `Mode` in `Health`, and a 400 reply with the
  RequestId for unknown operations; MCP `pepperx_memory_stats`, `_top_keys`, `_update`. Telemetry: memory,
  data-type, keyspace, RESP, snapshot, and mode instruments, spans per M15-03, `pepperx.mode` resource
  attribute (appended to `OTEL_RESOURCE_ATTRIBUTES` at pipeline start, as Radiant 0.1.4 has no setting),
  rate-limited log lines, dashboards `pepperx-memory.json` and `pepperx-data-types.json`, Mode and
  Backups rows on the existing dashboards. Fixes: Memory-mode refused large writes surfaced as a broken
  pipe (the refused body is now drained up to 64 MiB), a refused CompleteMultipartUpload lost the upload,
  unknown enum values in WebSocket bodies gave 500. `Modified` events carry the keyspace event name in
  `Command`. M15-04 awaits the compose repro; M12 must call the pub/sub and blocked-client telemetry hooks
  and read the RESP settings live. Merged regression on net10.0: 4419 cases, 4338 passed, 0 failed,
  81 skipped.
- **2026-12-06: M19, M20-05, and the interop scripts of M20-07 (agent track, merged).** Memory-mode
  config files, `docker/compose.memory.yaml` (`mem_limit` from `PEPPERX_MEMORY_LIMIT`), `.env`
  additions, reset scripts with `--memory`, docker README sections, T-SRV-31 (runs when
  `PEPPERX_DOCKER_SMOKE_IMAGE` is set). M19-04 verified: a v0.1.4 two-node stack upgraded with a local
  test image; one node applied migration 7, data stayed readable and writable. `RespDifferentialFuzzSuite`
  T-FUZ-01..20 on both targets (25 commands per seed by default; `PEPPERX_FUZZ_COMMANDS`, `_SEED`,
  `_PROTOCOL`, `_TRACE`), clean at 10,000 commands per seed. `tests/redis-py/interop.py`,
  `tests/ioredis/interop.mjs`, `tests/RedisBenchmark.sh`/`.bat`. Fuzz fixes: COPY of sketch keys refused
  as Redis does; Memory SORT treats an empty element as not a number. Found: inline commands are not
  supported (`PING_INLINE` hangs; fix in progress), a possible Memory envelope aliasing in
  `ValueReplaceAsync` (fix in progress), Redis's time series label index goes stale after RENAME over a
  key. Debug-build benchmark in Memory mode: unpipelined SET 0.96 and GET 0.85 of Redis; 16-deep
  pipelines 0.29 and 0.33 (target 0.40), to recheck on Release in M21. Merged regression on net10.0:
  4459 cases, 4378 passed, 0 failed, 81 skipped.
- **2026-12-06: M11A-03, M11A-04, M11B-04, M11C-03, M11D-03, M10-06 (agent track, merged).** Parity: new
  suites RespJson, RespBloom, RespCuckoo, RespCountMin, RespTopK, RespTDigest, RespTimeSeries, and
  RespVectorSet replay the captured fixtures live in RESP2 and RESP3, with keyspace and command-table blocks
  for each type; Redis8Protocol T-R8P-01 to 16 checks every protocol and envelope for the eight Redis 8 types;
  RespEncoding T-ENC-01 to 07. M10-06: sets, sorted sets, and lists keep Redis's encoding after shrinking
  (Durable in `encoding_hint`), Durable COPY carries the encoding, Memory GEOADD publishes `zadd`; COMMAND
  DOCS and LIST spell vector commands upper-case. Deviations: Durable TS.INFO chunk fields are masked; NOQUANT
  scores may differ by one ulp; VSIM tie order is free; lists are modelled as one node, so a quicklist over
  two nodes returns to listpack sooner; SADD and ZADD don't use the argument count as a size hint. Redis
  findings: TOPK decay draws a random seed per command; RedisJSON multi-path JSON.GET member order varies;
  RedisTimeSeries 8.12.1 mishandles compaction rules outside db 0. Harness: the MCP test client renews
  expired sessions; the parity runner gained a per-script db, masks, and JSON-member and one-ulp compares.
  Merge: COPY of module keys (BF, CF, CMS, TOPK, TDIGEST, vector sets) was refused on both sides; kept the
  branch's single check in each engine's copy path (`RedisErrors.ModuleCopyNotSupported`), and the sketch
  keyspace case keeps both sides' checks (COPY onto an existing key, refused REPLACE, envelope copies).
  Merged regression on net10.0: 4595 cases, 4531 passed, 0 failed, 64 skipped.
- **2026-12-06: M11F (agent track, merged).** Module payloads for all eight module types in Redis 8.12.1's
  format (JSON, Bloom, Cuckoo, Count-min, Top-K, t-digest, time series, vector sets), byte-identical where
  Redis is deterministic, older encoding versions read; fixtures in `src/Test.Shared/Fixtures/rdb/modules-*.json`.
  `IDumpEngine` is composed and `DumpCommandParser` registered, so RESP, `/command`, WebSocket, and MCP dispatch
  DUMP and RESTORE. RESTORE options and error order (TTL, BUSYKEY, payload); a past TTL deletes with a `del`
  event; `restore` events carry `overwritten` or `type_changed`; Memory checks limits before replacing and
  applies IDLETIME and FREQ; Durable restores in one transaction. Set-member TTLs travel in envelopes, snapshot
  codec version 2, and Durable rebuilds. Deviations: XADD IDMP state is dropped on restore; Durable accepts and
  ignores IDLETIME and FREQ; a Top-K decay outside (0,1] is refused; a restored series drops its rules and source
  key (as Redis). Redis findings: RESTORE IDLETIME has no effect in 8.12.1; DUMP never contains series rules;
  Top-K items lose bytes after a NUL; HNSW levels are random, so vector DUMP is not deterministic; t-digest DUMP
  compresses the live value; an uncompressed series chunk tail is uninitialized. Open: RESTORE REPLACE of a fed
  time series doesn't unlink feeding rules; M12-03 must map `restore` and its reasons to keyspace events.
  Merge: no textual conflicts. Merge defect fixed: restored sets, sorted sets, and lists did not record their
  M10-06 encoding state, so a restored 200-member set shrunk to one member reported `listpack` (Redis keeps
  `hashtable`, and `btree` for sorted sets); both engines now record it on restore (T-ENC-08, both targets).
  Merged regression on net10.0: 4845 cases, 4799 passed, 0 failed, 46 skipped.
- **2026-12-06: M11E (agent track, merged).** Query Engine in both engines: `ISearchEngine` composed into
  `IDataTypeEngine`, FT.* specs registered centrally, write-path indexing in both engines, REST
  `GET /v1.0/containers/{c}/indexes` and `/indexes/{name}`. Tests: SearchEngine 54 passed and 2 skipped (the
  1M-document cases, gated by `PEPPERX_TEST_LARGE=1`); 30 parity scripts against Redis in RESP2 and RESP3, result
  order exact and scores to 6 significant digits; SearchEngineMemory 33 passed; T-ENG-FTS contract cases on both
  targets. 1M run: Memory built in 20.9 s, p99 1.6 ms text, 0.63 numeric, 7.4 tag, 3.75 aggregate; Durable built
  in 55.7 s, p99 6.2 text, 3.2 numeric, 13.6 tag, 34.4 aggregate (over 25 ms because GROUPBY on a non-sortable tag
  loads every matched document; loading only the needed fields should fix it). Deviations: Durable keeps no
  posting tables (each node holds the index in memory, replays a trigger-fed change log, and reloads when the
  catalog version changes); indexes are per container, so FT commands from db other than 0 don't see db-0
  indexes; FT.SUG* refused; FT.INFO memory figures and FT.PROFILE timings approximate; FT.HYBRID best effort;
  SKIPINITIALSCAN still reindexes, and FT.SYNUPDATE with it can diverge between nodes. Redis findings: after
  FT.CREATE, FT.ALTER, or FT.SYNUPDATE Redis rescans in the background and can index a document twice, so the
  harness waits for `indexing` to reach 0; FLUSHDB frees indexes and aliases; tag terms carry IDF. Open: search
  telemetry counters (M15); docs for `/indexes` (M22); no dedicated WebSocket or MCP cases for the search write
  path. Merge: registries kept both sides (IDumpEngine and ISearchEngine, RDB and FTS groups, IndexRoutes beside
  the M13 admin properties); added T-FTS-E13 (RESTORE and RESTORE REPLACE index and reindex, both targets).
  Merged regression on net10.0: 5000 cases, 4958 passed, 0 failed, 42 skipped.
- **2026-12-06: M16 dashboard (agent track, merged).** Ticked M16-01 to M16-11, plus the Backups page. M16-05A
  is not ticked: the Search view is built but this branch was never checked against a live Query Engine. M16-12
  is not ticked: i18n key parity and formatters are done; the Playwright sweeps, focus order, and theme checks
  did not run because no browser was available. Tests: 135 vitest tests pass and lint is clean. Live client
  check against Durable and Memory nodes: every type does a paged read, validate, write back, and re-read.
  Fixes: the notification flags use the server's set and order (it writes `Ex` as `xE`); envelope byte bodies
  are detected with `ArrayBuffer.isView`. Server note: writing back a Q8 vector set shifts its vectors by about
  1e-8, because they are quantized again on write. The dashboard is still at 0.1.4 and moves to 0.2.0 in
  M23-05. Merge: only `dashboard/` and the plan changed, no conflicts; after the merge `npm run lint` is clean
  and `npm test` passes 135 of 135. Server regression unchanged (5000 cases, 0 failed).
- **2026-12-06: M12 transactions, pub/sub, keyspace notifications, blocking (agent track, merged).** Suites, both
  targets combined: T-TXN 106 passed, 4 skipped; T-PUB 88 passed, 2 skipped; T-KSN 79 passed, 1 skipped; T-BLK 96
  passed, 4 skipped; all 80 multi-connection parity scripts match in RESP2 and RESP3. Un-skipped: T-EXP-21/35/36,
  T-EVI-25/43, T-TSR-42 to 46, T-VEC-52, T-HSH-60, T-XST-45N, the stream BLOCK cases, and the sketch notification
  cases. Still skipped: T-TXN-33 (needs a way to force a commit failure) and T-TXN-45 (needs redis-py).
  Deviations: Durable PUBLISH and PUBSUB counts are local to each node; Durable `expired` events come from the
  sweeper; the `o`, `c`, and `m` flags are accepted but produce no events; a write over maxmemory inside MULTI
  returns OOM at EXEC; T-BLK-33 uses 4,500 clients on macOS because of the descriptor limit; WAIT and EVAL are
  not implemented; REST string writes notify `set`. Fixes: EXEC with the wrong arity aborts the transaction
  (EXECABORT); a woken blocked client gets WRONGTYPE when Redis would send it; a TS.READ waiter is flushed when
  its series is deleted; LMOVE-family commands publish the push before the pop; XCLAIM and XAUTOCLAIM create the
  consumer; QUIT and output-buffer overflow. Telemetry hooks wired. Redis findings: the invalid-flag error lists
  `Ag$lshzxeKEtmdnocaSTIV`, and CONFIG GET reorders the flags. M22: RESP_API.md needs rewriting. Merge: M11F's
  `EventCommand`/`EventReason` on `StagedObjectWrite` folded into M12's `Command` plus a `Reason`; events carry
  both `Reason` and `Created`; Memory publishes keep the M10-06 encoding update and GEOADD as `zadd`; RESTORE's
  Durable string write passes its event name. Checked against a private Redis 8.12.1 with notifications on and
  fixed: RESTORE now notifies `new` then `restore` in both engines (REPLACE included, as Redis deletes and adds),
  `del` for an already-past TTL (T-KSN-41); Memory FT.DROPINDEX DD named its deletions `ft.dropindex` and now
  notifies `del` per document, and FT.* commands notify nothing themselves (T-KSN-42, database 0); sketch
  commands notify only `new` (T-KSN-22). Open: `Resp.StreamNodeMaxEntries` is not read live (engines and the RDB
  codec use a fixed 100). Merged regression on net10.0: 5384 cases, 5354 passed, 0 failed, 30 skipped.
- **2026-12-06: Envelope isolation, M22 part 2, and follow-up fixes (merged).** The Memory engine copies
  every envelope on the way in and out (T-ENG-136/137 on every type); cherry-picked from the
  inline-command branch, which is held for an owner decision on replacing RedisRespServer. Docs part 2:
  README, CHANGELOG 0.2.0 (Unreleased), TELEMETRY, CACHING, MULTIPART, PEPPERX.md, PEPPERX_PLAN.md
  (D18), DOCKERHUB_README, docker, dashboard, and SDK READMEs. Follow-ups: `stream-node-max-entries`
  read live by both engines and DUMP (0 means no limit; changing it re-lays existing streams, unlike
  Redis; `stream-node-max-bytes` stays fixed at 4096); `hexpired`/`sexpired` then `del` on three Durable
  command paths; the time series envelope write unlinks compaction rules like delete then create (and
  ignores `SourceKey`); a cache disposal race (the NullReferenceException under reconfiguration) fixed
  by swapping before disposing and waiting for in-flight requests; dashboard `indexSummary` flags and a
  create/drop form with the database 0 hint; search instruments `pepperx.search.queries`,
  `.query.duration`, `.indexing`, `.indexes` with a Search row on the data-types dashboard; SDK memory
  models gain `Applicable`, top-key sizes fixed, `SearchIndexInfo` in all three SDKs; S3 UploadPartCopy
  wired to S3Server's callback; the locale QA sweep uses the six real locales. M16-05A ticked.
  `IStructuredValueMethods` gained `CountSearchIndexesAsync`. Found and open: S3 PutObject sends no
  ETag; S3 CopyObject returns 501. Merged regression on net10.0: 5417 cases, 5387 passed, 0 failed,
  30 skipped; dashboard lint clean, vitest 143 of 143.
- **2026-12-06: Task 1 of the handoff (D38) and M20 ticks.** D38, D39, and D40 recorded in §2. The
  RedisRespServer fix is planned in `~/Code/RedisRespServer/BUG_FROM_PEPPERX.md` (not committed there; the
  owner's agent implements it): inline commands, Redis's protocol errors behind earlier pipelined replies
  through a `ProtocolError` event, the `POST`/`Host:` guard, limits, byte-based incremental parsing, an opt-in
  `Redis` framing mode (the default `Typed` mode keeps the library's other users working), tests RRS-INL-01..25
  checked against Redis 8.12.1, release 0.2.3, and PepperX's adoption steps. Findings while writing it:
  malformed headers (`$abc`, `*abc`) also stall the connection and record nothing; `DataReceived` is never
  raised (PepperX receives requests through `RespInterface.ArrayHandler`); Redis's guard fires only when the
  first argument is exactly `POST` or `Host:`; parsing grows roughly cubically (20,000 arguments take 9.3 s);
  `ClientDisconnected` fires twice on a server-side close. M20-01 to M20-04, M20-06, and M20-07 ticked after
  checking the code: every suite with a `Build` is registered, and the interop and Newman scripts exit
  non-zero on failure.
- **2026-12-06: M22 part 1 (agent track, merged).** `DATA_TYPES.md`, `SEARCH.md`, `MEMORY_MODE.md`,
  `BACKUPS.md`, the data-type, memory, and backup sections of `REST_API.md`, `S3_API.md`, `WEBSOCKETS_API.md`,
  and `MCP_API.md`, brought up to date with M11E, M11F, M12, and the follow-ups, and `RESP_API.md` rewritten
  (one section per family from the live `COMMAND LIST`/`DOCS`, 381 commands; inline commands, binary keys,
  and the empty key described as they are today). M22-01, M22-01A, M22-02, M22-04, and M22-05 ticked; the S3
  ETag and CopyObject sections are left to that branch. Findings: §6 was out of date (`MOVE`, `SSUBSCRIBE`,
  `SPUBLISH`, `SUNSUBSCRIBE` work, and several Redis 8.x commands were missing; fixed in §6 after this merge);
  invalid UTF-8 keys collide, not only fail to round-trip (`\xfe\xff` and `\xff\xfe` both decode to U+FFFD
  pairs and name one key; M24 fixes it); `CONFIG SET` of `timeout`, `maxclients`, `hz`, and `save` is stored
  and has no effect (documented). Merge: no conflicts; docs and the plan only. Merged regression on net10.0:
  5417 cases, 5386 passed, 1 failed, 30 skipped; the failure is T-SRV-24 (the OTLP log bridge), which could
  not bind ports 8000 to 8004 because a compose stack for the M15-04 check held them, and is rerun after
  that stack is down.
- **2026-12-06: S3 PutObject ETag and CopyObject (agent track, merged).** PutObject replies with the
  quoted MD5 hex `ETag`, the value HeadObject, GetObject, and ListObjects report; multipart objects keep
  `md5-N`. CopyObject works within and across buckets in both modes: `x-amz-copy-source` with URL
  encoding and `?versionId=null`, `x-amz-metadata-directive` COPY or REPLACE, copy-source conditions (412),
  `CopyObjectResult` with `ETag` and `LastModified`, strings byte for byte (a multipart source gets a plain
  MD5 ETag, as in AWS) and structured values as envelopes. Fixes: HeadObject reports the stored content type
  instead of `application/octet-stream`; Memory RESP `COPY` keeps labels and tags, as Durable did. Postman
  gains Copy object and ETag checks, and UploadPartCopy no longer tolerates 501; `tests/AwsCliTest.bat` and
  `MinioClientTest.bat` gain copy steps (not run here). Deviations, documented in `S3_API.md`: an envelope
  PutObject's ETag is the MD5 of the bytes sent while HeadObject reports the MD5 of the rendered envelope;
  a structured copy cannot take new tags, and types RESP `COPY` refuses answer 501; a structured copy with
  REPLACE sets its expiry in a second step; only the `null` source version id is accepted. Merge: two table
  conflicts in `S3_API.md`, both sides kept. T-SRV-24, which failed on the M22 merge because ports 8000 to
  8004 were held by a compose stack, passes here. Merged regression on net10.0: 5435 cases, 5405 passed,
  0 failed, 30 skipped.
- **2026-12-06: M16-12 and M15-04 (agent track, merged).** The three Playwright sweeps (`visual.mjs`,
  `locales.mjs`, and a new `qa/modals.mjs` for focus start, Tab containment, Escape, and focus return) ran
  against a live Durable node and a live Memory node, both themes, all six locales. Fixes: `Modal` traps Tab
  and Shift+Tab, returns focus to the opener, lets only the topmost dialog take Escape, and no longer pulls
  focus back to the first field on a parent re-render; five count strings gain `_one`/`_other` forms with
  locale number formatting in all six locales; the Download envelope link is styled as a button; the QA
  scripts read `PEPPERX_DASHBOARD`, `PEPPERX_ENDPOINT`, and `PEPPERX_QA_PREFIX`. M15-04 verified on compose
  stacks with telemetry (local images, RESP load for every type, transactions, pub/sub, blocking, search,
  S3, WebSocket, MCP, backups, memory pressure), every panel queried through Grafana's `/api/ds/query`.
  Fix: every second-valued histogram was exported with the SDK's millisecond default buckets, so every
  quantile read 2.5, 4.75, or 4.95 s; the 16 of them now advise buckets from 0.5 ms to 5 min (T-TEL-30).
  The overview request and HTTP error rates and the data-types error rate count a missing series as zero;
  the memory hit ratio no longer needs a miss. Panels without data by design: Memory-only panels on Durable,
  snapshot and backup panels on Memory. Found: `MCP_API.md` gave `/mcp/rpc`, which returns 404 (fixed
  after this merge). Merge: no conflicts; `npm run lint` clean, vitest 147 of 147. Merged regression on
  net10.0: 5436 cases, 5406 passed, 0 failed, 30 skipped.
- **2026-12-06: Owner confirmations for M24, M8A-09 ticked, MCP endpoint docs.** Owner confirmed the
  three M24 defaults: the Durable key length cap (`Storage.MaxKeyBytes` clamped 1..2048, default 1024 as
  today; Memory has no key limit), REST `?key=` percent-decoded to octets so `%FF` addresses byte 0xFF,
  and `Key` null with `KeyBase64` for keys that are not valid UTF-8 in every JSON body. M8A-09 ticked: REST
  and OpenAPI, WebSocket and MCP operations, Grafana panels, the dashboard Backups page, SDK methods in all
  three SDKs, and the Postman folder were audited on the M17/M18 branch, and the docs (`REST_API.md`,
  `BACKUPS.md`, `DATA_TYPES.md`, `WEBSOCKETS_API.md`, `MCP_API.md`, D37 in `PEPPERX.md`) arrived with
  the M22 merge. `MCP_API.md` and `docker/README.md` gave `/mcp/rpc`, which returns 404: the Streamable
  HTTP endpoint is `/mcp` (also `/rpc`, events at `/events`), and every request after `initialize` must
  send the `MCP-Session-Id` it returned; the examples now do, checked against a live node.
- **2026-12-06: M17-01/02 and M18-02A/03 (agent track, merged).** SDKs (C#, Python, JS): settings models with
  read and partial update (`Memory`, `StructuredValues`, `RespDataTypes`, `AppliedLive`, `RestartRequired`,
  `Warnings`; an update sends only the fields set), the live memory change over REST and WebSocket
  `MemoryUpdate`, WebSocket `MemoryTopKeys`, a value-type filter on top keys, 11 memory statistics fields
  the SDKs lacked, and `KeysByType` and `Snapshots` in node statistics. The C# REST `TopKeysAsync` takes
  `valueType` before the cancellation token (new API, unreleased). Skips for missing routes removed; the
  search probe that left a stray container on every node is gone. Tests against a Durable and a Memory node:
  C# 47 of 47 each; Python 74 passed and 2 skipped, 76 passed; JS 68 passed and 2 skipped, 70 passed (the
  skips are Memory-only actions whose Durable refusals are tested separately). Server fix: setting `Mode`
  back to the running mode returned a data-loss warning describing the wrong direction; it is now judged
  against the running mode (T-SRV-20). Postman: search runs in its own `{{container}}-search` container
  (indexes live in database 0 and the main container claims RESP index 5), the `db != 0` refusal is
  asserted, search replies are asserted as maps; the Memory mode, Admin, and Durable `Applicable: false`
  checks are strict; restart with confirmation runs last. Newman on the branch: 223 requests and 565
  assertions, 0 failed (224 and 567 with `--allow-restart`; a Memory node alone 211 and 542). M8A-09 was
  audited here and ticked after the M22 merge. Merge: one `CHANGELOG.md` conflict (two independent fix
  entries, both kept, CRLF preserved); the Postman collection auto-merged with the S3 branch's requests and
  parses; the C# SDK builds with zero warnings. Merged regression on net10.0: 5436 cases, 5406 passed,
  0 failed, 30 skipped.
- **2026-12-06: M24-01 (agent track, merged).** `RedisKeyCodec` (Python-style escaping of ill-formed
  bytes as U+DC80..U+DCFF; `Decode` through `Utf8.ToUtf16` with the escaping path only on `InvalidData`;
  `Encode` to array and span, `GetByteCount`, `IsText`, `ValidateText`, byte-prefix `StartsWith`, strict
  `FromBase64` over both alphabets, `Display`), `RedisKeyComparer` (unsigned byte order with the
  common-prefix fast path), and `RedisKeyJsonConverter` (`Key` null for non-text keys; models resolve
  `Key` and `KeyBase64` in `OnDeserialized` with `ResolveKey`, and a sample model shows the pattern).
  Pure additions; no call site changed. `KeyCodecSuite` T-BIN-01 to 10: 10 passed, 1 skipped (T-BIN-08B,
  distinct lock ids for binary keys, waits for M24-02 because `KeyLockOrder` still maps every invalid byte
  to U+FFFD). Allocations: `Decode` allocates only its result string on both paths; `Encode` into a
  span, `Compare`, `IsText`, `GetByteCount`, and `StartsWith` allocate nothing. Notes for M24-07: read
  `?keyBase64=` from the raw query string, since a decoded `+` becomes a space. Merged regression on
  net10.0: 5447 cases, 5415 passed, 1 failed, 31 skipped (the new skip is T-BIN-08B). The failure is T-TXN-24 (a 1,000-command
  `EXEC` on one Durable node while the other node loops `MGET` over the same keys): "No reply to EXEC"
  after the client's 30 s timeout. Rerun alone three times: passed, passed (about 60 s each), failed
  again at 31 s. The merge adds no code on that path, so the flake predates it; a passing round still
  spends about 12 s per `EXEC` under reader contention, which is recorded as an open item to investigate
  after M21 (Durable lock contention between a large transaction and repeated multi-key readers).
- **2026-12-06: Contract clarifications for M24 and M25, and D42.** The client tracks (`m24-clients`,
  `m25-clients`, `m25-dashboard`, built against the contracts and held until the server phases land)
  found 13 open points in M24.6 and 24 in M25.6 and M25.7; each is now settled in a "Contract
  clarifications" block at the end of those sections and binds the server work. Owner decision D42:
  every protocol is tested with the real clients people use when they are available (AWS CLI, MinIO
  `mc`, `redis-cli`, `redis-benchmark`, redis-py, ioredis, cURL, `websocat` or `wscat`, Newman), from the
  `PATH` or a pinned Docker image, otherwise skipped with a reason naming the tool; new steps M20-08 (tool
  resolution and cross-platform `.sh` scripts beside the `.bat` ones) and M20-09 (`ExternalClientSuite`,
  T-EXT, per target), real-client cases added to M24 and M25, and M23-03 requires no T-EXT skip. Today the
  client scripts in `tests/` are Windows `.bat` only and are not run by any runner; on this machine `aws`,
  `curl`, `jq`, Python, and Node are installed and `mc` and `redis-cli` come from Docker. Open item added:
  T-TXN-24 (Durable 1,000-command `EXEC` against repeated `MGET` readers on the other node) takes about
  12 s per round and sometimes exceeds the 30 s client timeout; investigate after M21.
- **2026-12-06: M25-01 and M25-02 core (agent track, merged).** Core-only additions in
  `src/PepperX.Core/Analytics/`: `AnalyticsHistogram` (560 log-linear buckets over microseconds, through
  2^38 - 1 us with larger values in the last bucket; exact sum, average, and max; merge; percentiles at
  the bucket midpoint capped at max), `AnalyticsSizeHistogram` (42 power-of-two buckets),
  `AnalyticsHistogramCodec` (sparse varints, strict decoding), `SpaceSavingSketch` for top keys, the
  analytics enums, `AnalyticsSettings` (not yet on `PepperXSettings`), `AnalyticsRecorder` (series and
  container handles, status-class slots, striped `Interlocked` counters, connection counters, live
  `ApplySettings`), minute rollups with `BuildCubeRows`, and `AnalyticsMinuteFlusher`, which hands each
  completed minute once, in order, to `IAnalyticsMinuteConsumer.WriteMinuteAsync` (retried on failure).
  `Record` gained a status-class argument the plan's signature lacked. Tests: AnalyticsHistogram 13 and
  AnalyticsRecorder 15, all passing. Percentile error against exact data at most 1.81% (bound 3.2%) over
  uniform, log-normal, bimodal, and constant distributions; 64 threads for 10 s give exact totals; the
  record path allocates 0 bytes enabled or disabled; about 12 ns per record on one thread and 0.6 ns
  disabled (Release, measured separately). M25-01 and M25-02 stay open for the settings hook, the
  operation registry (`RestRouteNormalizer` moves out of `PepperXServer`), the flush service, and the
  stores, which wait for M21. Merge: no conflicts. Merged regression on net10.0: 5475 cases, 5444
  passed, 0 failed, 31 skipped (T-TXN-24 passed).
- **2026-12-06: M21 performance (agent track, merged).** M21-01 to M21-04 ticked; gaps recorded in the
  phase section, all measured under concurrent load on a shared machine (rerun on a quiet machine before
  release). Test.Performance gains `--pick best`, a GC allocation sampler, and committed-memory and
  post-flush full-GC figures in the soak report. Fixes: fewer allocations per RESP data-type command;
  `TS.RANGE ... COUNT` stops at the count (ts-add-range 57k to 144k ops/s, p99 9.2 to 0.46 ms); the geo
  scan builds only matching entries; search counts a numeric filter against the smaller text match
  (ft-search-hybrid 71 to 375 ops/s); extent writes use unique temp names and shared locks (intermittent
  "used by another process" failures under load); the snapshot writer writes due entries in parallel
  (`WriteConcurrency`, default 8, 1 to 64); T-SRV-24 binds no default ports. Memory meets the
  throughput ratio on 21 of 24 workloads compared with Redis (Docker Redis on this Mac is capped near
  50k unpipelined ops/s by port forwarding, so ratios against it flatter PepperX; native Redis would
  put get-set-small near 0.78). Gaps: 2.8 KB allocated per op against 256 B, `set-large` at 0.13 of
  Redis, and the `pipeline-16` p99, all caused by RedisRespServer 0.2.2 and fixed by D38 (the evidence
  is appended to `BUG_FROM_PEPPERX.md` as Appendix E); get-set-small p50 0.33 ms (a closed loop at 50
  connections); geo-search 0.38 of Redis (key lock and exact trigonometry); p99 of ft-search-hybrid,
  ft-aggregate, and REST. Durable was measured on one in-process node: hash, JSON, and Top-K meet their
  targets at 4 connections; strings are bound by extent file creation and fsync (about 700 per second);
  Bloom, HyperLogLog, and sorted sets load the whole value per command. M21-05 stays open: 15-minute
  soaks only. Memory: no errors, zero accounting drift, RSS growth that is Server GC retention, not a leak.
  Durable: no errors and exact counters; snapshot lag reached 868 s with the old sequential writer and
  peaked at 227 s and recovered with the parallel one; the one-hour soaks on the release machine confirm
  it stays bounded. Merge: no conflicts; the gap note now points to D38 instead of a pending decision.
  Merged regression on net10.0: 5475 cases, 5444 passed, 0 failed, 31 skipped.

- **2026-12-06: M20-08 and M20-09 (agent track, branch `ext-clients`).** `Test.Shared/ExternalClients/`
  resolves each tool from `PEPPERX_CLIENT_<TOOL>` (`<path>`, `docker`, or `off`), then the `PATH`, then
  the image pinned in `tests/clients.env`: `redis:8.12.1` (`redis-cli`, `redis-benchmark`),
  `pgsty/mc:RELEASE.2026-11-12T00-00-00Z` (`minio/mc` is no longer published on Docker Hub or Quay, so
  D42 now names this community build), `amazon/aws-cli:2.43.3`, `ghcr.io/vi/websocat:v1.14.2`, and
  `ghcr.io/jqlang/jq:1.7.1` and `curlimages/curl:8.11.1` as fallbacks; redis-py 8.2.0 runs in a cached
  virtual environment, ioredis from its lock file, Newman 6.2.3 through `npx`. Containers reach the
  host through `host.docker.internal` (macOS, Windows) or `--network host` (Linux); S3 keys (random per
  run) travel only in environment variables. `ExternalClientSuite` T-EXT-01 to 54 per target: AWS CLI 9,
  `mc` 7, `redis-cli` 15 (11 family scripts whose RESP2 and RESP3 output matches Redis 8.12.1 byte for
  byte), `redis-benchmark` 2, cURL with jq 12, MCP 3, websocat 3, redis-py, ioredis, and Newman 1 each.
  Memory and Durable: 108 of 108, none skipped. Scripts: `tests/*.sh` beside rewritten `*.bat`
  (`WebsocketClientTest.bat` new), run by `tests/clients.sh` and `clients.bat` with one summary; on a
  Memory and a Durable node AWS CLI 39, `mc` 29, `redis-cli` 92, REST 104 (105 in Durable), MCP 49
  (50), WebSocket 12 steps, all passing (the `.bat` files are not yet run on Windows). Fixed (found by
  the real clients, with regression cases): S3 suffix ranges (`bytes=-N`) returned `InternalError`;
  REST `HEAD` sent `Content-Length: 0`; `/indexes/{name}` did not decode `idx%3Ausers`; `Written`
  events from REST, S3, WebSockets, and MCP had `Created: false` and no `Version`. Open (not fixed):
  S3 `ListObjectsV2` ignores `delimiter` (no `CommonPrefixes`), sends `IsTruncated` without
  `NextContinuationToken`, ignores incoming tokens, and reports `KeyCount` 0, so `aws s3 ls` of a
  prefix lists nested keys and `mc mirror` from a prefix fails (the suite mirrors from the bucket
  root); `redis-cli --pipe` exits 1 because the RedisRespServer library drops the connection on the
  blank line before redis-cli's closing `ECHO` (D38; T-EXT-28 asserts that limitation and switches to
  the full check once a blank line is ignored); the WebSocket listener returns `404` for a `Host` that
  is not its bound address (scripts use websocat's `--ws-c-uri`); `GetBucketTagging` with no tags
  returns an empty `TagSet` where S3 returns `NoSuchTagSet`; the S3 self-copy error has a generic
  message; REST `HEAD` of a structured value sends no `Content-Length`; MCP reports a schema violation
  as a tool error, where `MCP_API.md` says JSON-RPC error; MCP `initialize` advertises prompts,
  resources, logging, and completions it does not serve. Full regression on net10.0: 5559 cases, 5528
  passed, 0 failed, 31 skipped (all skips predate this work).
- **2026-12-06: M20-08 and M20-09 merged.** Merge: one `V020_PLAN.md` conflict (both sides appended
  Progress Log entries; both kept). Merged regression on net10.0: 5587 cases, 5555 passed, 1 failed,
  31 skipped; all 108 T-EXT cases ran (none skipped). The failure is T-TXN-54 (`SCAN 0 MATCH ... COUNT 10`
  inside `EXEC`): the reference Redis answered cursor 15 because its database 15 held 51,802 leaked
  `talg:*` keys. `DataTypeAlgorithmSuite` leaked them: its `PFMERGE` case deleted `Key("src" + k)`, which
  generates a new random name, so the real source keys stayed, and its `BITOP` case never deleted its
  source keys. Fixed after this merge (each case records the names it created and deletes them); the
  leaked keys were removed by the `talg:*` pattern (no flush). After the fix: DataTypeAlgorithms 80 of 80
  with database 15 unchanged afterwards, and RespTransaction 53 passed, 0 failed, 2 skipped (T-TXN-54
  and T-TXN-24 pass).
- **2026-12-06: M24-02 and M24-03 merged (branch `m24-keys`).** Every key byte/string conversion goes
  through `RedisKeyCodec`; Memory mode is binary-correct over RESP; lock ids hash the codec bytes (golden
  ids for text keys unchanged); Memory ordering uses `RedisKeyComparer`; glob, `SORT`, and FT `PREFIX`
  work over bytes. The empty key works in both modes over RESP and the command interface (`"Key": ""`)
  with no schema change; REST, WebSocket, and MCP object routes refuse it with the documented message;
  S3 omits it; no .NET parameter text reaches clients (`ClientErrorText`). Tests: T-BIN-11 to 60 (Memory;
  Durable waits for M24-04), T-EMK-01 to 38 on both targets, T-STR-51 real, against Redis 8.12.1 in
  RESP2 and RESP3 under a cross-run lock in database 13. Allocation per op unchanged (get-set-small 3315,
  pipeline-16 6968). Plan gaps the agent fixed: search document ids and FT.INFO replies, the time series
  multi-aggregation parser's lossy re-encoding, COMMAND GETKEYS, Durable OBJECT ENCODING byte counts, and
  the blocking registry ignoring empty-key events. Findings: RediSearch 8.12.1 truncates FT.INFO
  prefixes at NUL; the MCP schema refuses `"key": null` until M24-07. Merge: no conflicts, zero warnings.
  Merged regression (the last full run; the owner then ruled that only affected suites run): 5763
  cases, 5678 passed, 3 failed, 82 skipped. T-TXN-24 is the known slow Durable transaction (fixed on the
  open-items branch). T-EXT-32 and T-EXT-33 (Durable `redis-benchmark`) hit their 5-minute timeout under
  a load average of 20; the ExternalClient suite then passed 54 of 54, and the pre-merge commit
  `b2cf68e` took 240 s and 157 s for the same two cases under the same load, against 170 s and 210 s
  merged: host load, not this change.
- **2026-12-06: M24-04, M24-05, and M24-06 merged (branch `m24-durable`).** Durable keys are bytes:
  migration 7's `BinaryKeyColumns()` (after `NativeDataTypes()`, before the search triggers) converts
  `extents.object_key` to bytea with each key's UTF-8 bytes and recreates `ix_extents_container_state_key`
  and `ix_extents_scan` (hash over the hex of the key bytes); `search_changes.object_key` and
  `ts_rules.destination_key` are bytea. `PostgresqlKeys` binds and reads every key; prefixes are byte
  ranges, suffixes bytea `LIKE`, advisory locks hash the key bytes (ASCII lock ids unchanged), `KEYS`
  globs stored bytes, key order is byte order. `Storage.MaxKeyBytes` is clamped 1..2048 in codec bytes
  and enforced on every Durable create and rename (`ERR key exceeds Storage.MaxKeyBytes (n bytes) in
  Durable mode`), shown in admin settings and OpenAPI. Extent headers, backup records, and `ObjectEvent`
  carry `KeyBase64`; time series snapshots store rule keys as bytes. Tests: Durable T-BIN un-skipped
  (49 passed, 1 Memory-only skip); new `BinaryKeyStorage` T-BIN-61 to 74 (14 of 14), including a v0.1.4
  upgrade with accented, CJK, and emoji keys, two-node notifications and `BLPOP` with binary keys, and
  backup restore. Affected suites on the branch after merging feature (per the owner's rule, no full
  run): 1282 cases, 1275 passed, 0 failed, 7 skipped. The merged tree is identical to that tested tree
  apart from this log. Performance on a busy host: get-set-small no regression; hash-session
  inconclusive (allocation 38-52 KB to 51-56 KB per op), to recheck in the idle-machine rerun. Plan
  corrections: the advisory lock hashing in `PostgresqlExtentMethods`, `ExtentReferenceQueries.LockKey`,
  and `StructuredValueMethods` was not listed; the `ix_extents_scan` change runs in `BinaryKeyColumns()`
  (it must follow the column conversion); the v0.1.4 fixture holds only ASCII keys (T-BIN-62 inserts
  non-ASCII rows before upgrading); there was no settings document for `MaxKeyBytes` (documented in
  `REST_API.md` and `RESP_API.md`). Open: T-BIN-75 (Memory eviction and top keys with binary keys) is
  not written; it belongs to M24-13.
- **2026-12-06: open items merged (branch `open-items`).** S3 `ListObjects` and `ListObjectsV2` follow
  Amazon S3 (delimiter and `CommonPrefixes`, v2 continuation tokens and `start-after`, v1 `marker` and
  `NextMarker`, a correct `KeyCount`, echoed fields, `encoding-type=url`), plus `NoSuchTagSet`, Amazon's
  self-copy message, and REST `HEAD` length on structured values. MCP `initialize` and `server/discover`
  advertise only tools and the unserved methods answer `-32601`; a schema violation stays a tool error
  (`isError`), as the MCP spec says, and `MCP_API.md` now says so; the WebSocket listener's Host limit
  (HttpListener) is documented. `stream-node-max-bytes` is read live in both engines and `DUMP`.
  Set-member lazy expiry notifies as Redis 8.12.1 does in both engines (T-KSN-46). Typed Memory calls copy
  byte arrays at the boundary; RESP sets `DataTypeContext.SharesBuffers` and skips the copies. Durable
  `FT.AGGREGATE` loads documents in up to 8 parallel chunks (1M-document p99 46.5 ms to 26.5 ms; the
  remaining tail is a cold PostgreSQL cache). T-TXN-24's slow EXEC was the transaction's own serial
  fsyncs (about 4 ms per string file), not reader contention: string files are now flushed together
  before commit and held locks are not taken again (a 1,000-`SET` EXEC 6.6 to 9.5 s down to 3.1 to 5.0 s
  on a quiet host). T-TXN-24 now compares EXEC under readers with EXEC alone (fails above 4 times plus
  5 s) with 120 s reply limits; T-TXN-16 uses PX 1000. Merge: conflicts in `CHANGELOG.md` (both kept),
  `MEMORY_MODE.md` (open-items stream wording; the stale "Keys are text" bullet stays out),
  `McpProtocolHandler.cs` (the branch had converted it to LF; re-merged with normalized line endings,
  CRLF kept, no real conflict), and `S3ProtocolHandler.cs` (the rewritten listing loop, with M24-03's
  empty-key skip moved into it). The merged tree failed 34 affected cases: open-items ordered and paged
  Durable listings with `object_key COLLATE "C"`, which M24-04 had just made bytea, so every key-ordered
  or paged Durable listing returned `InternalError` (S3, REST enumeration, backup restore, the aws and mc
  clients). Fixed in the merge: no `COLLATE` (bytea compares bytes) and the `KeyAfter`/`KeyAtOrAfter`
  bounds bound as key bytes; Memory's new bounds compared UTF-16 order while its listing sorts by
  `RedisKeyComparer`, so they now use the comparer too. Affected suites on the merged tree (no full run,
  per the owner's rule): S3, MCP, transactions, binary and empty keys, sets, streams, keyspace,
  notifications, search, structured values, protocol surface, and ExternalClient on both targets, 1621
  cases with 34 failures before the fix; the failing suites rerun after it (S3Protocol, S3Multipart,
  BinaryKeys, EmptyKeys, ExternalClient on both targets and BinaryKeyStorage): 362 cases, 357 passed,
  0 failed, 5 skipped. Open, not fixed: hash lazy-expiry notifications differ from Redis (Memory emits
  `hexpired` on whole-hash reads; Durable misses it on `HGET`-style reads), `StreamNodeMaxBytes` is not
  in the SDKs or dashboard, and the Durable aggregate cold-cache tail.
- **2026-12-06: M25 dashboard merged (branch `m25-dashboard`, ahead of the M25 server).** The Analytics
  page at `/analytics/:tab` with the owner's four changes: a labeled "View" select with optgroups in place
  of the tab row (no horizontal scroll at three widths); every filter applies to every panel that
  accepts it, as removable chips kept in the URL, with gauges taking only container and node and saying
  which filters they ignore; the disk used and free chart has a node select whose first option, "All
  nodes", sums nodes (its help text notes that nodes sharing a volume count twice; the owner asked for
  the sum where M25.5 had said never summed), sharing the URL `node` parameter with the toolbar; and a
  share menu on every chart with Download CSV and Download PNG (Blob, object URL, `a download`), checked
  over 127.0.0.1 and a LAN address (not a secure context) in both themes and modes (132 checks, every
  PNG decodes and is non-blank). Request History moved into Analytics. Lint clean; vitest 203 of 203 on
  the merged tree; build clean; the visual, locale, modal, and download sweeps ran clean against the mock
  on the branch. M25-10 to M25-12 stay open until the sweeps run against a real server. Contract
  questions to settle then: `BucketMinutes` (M25.6 body) or `BucketSeconds` (clarification 5; the
  dashboard reads either), gauges `groupBy=protocol`, keys by type `groupBy=valueType`, and which gauges
  honor the container filter. Merge: no conflicts.
- **2026-12-06: M25 clients merged (branch `m25-clients`, ahead of the M25 server).** Analytics in the
  C#, Python, and JavaScript SDKs with models and shared fixtures under `sdk/fixtures/analytics/`, the
  Postman Analytics folder (19 requests), `ANALYTICS.md`, and the analytics sections of `REST_API.md`,
  `WEBSOCKETS_API.md`, `TELEMETRY.md`, and the READMEs. Merge: `CHANGELOG.md` (both kept) and
  `dashboard/README.md` (the branch had converted it to LF; re-merged with normalized line endings, CRLF
  kept, no real conflict); "first tab" wording for Request History changed to the View selector. Checks
  without a server: solution and the C# SDK build with zero warnings, JavaScript 57 passed (34 live tests
  skipped), Python 47 passed (51 live tests skipped). M25-13 to M25-15 stay open until the live SDK tests
  and Newman run against the M25 server.
- **2026-12-06: M24-07 and M24-08 merged (branch `m24-protocols`).** `Key` null plus `KeyBase64` on the
  command, watch, metadata, write, expiry, and memory-usage models, the WebSocket envelope, MCP arguments
  and object results, and the time series envelope (`SourceKeyBase64`, `DestinationKeyBase64`); REST
  `?key=` is percent-decoded to octets and `?keyBase64=` accepts either alphabet, padding optional; key
  sources that name different bytes are a 400 (the same bytes twice is allowed, clarification 3, and
  M24.6 now says so); object routes refuse the empty key and `/command` accepts it; `PrefixesBase64` is
  a top-level field of `/indexes/{name}`; MCP tool schemas accept `"key": null`. S3: listings leave out
  keys that are not UTF-8, that XML 1.0 cannot carry, or that are empty, inside the open-items listing
  loop, and paging moves past them (hidden keys never count against `max-keys`, form a common prefix,
  or become a token or marker); PUT, multipart initiate, and copy refuse NUL keys (400
  `InvalidArgument`). Tests: T-BIN-76 to 90 and T-EXT-55 to 58 on both targets. Affected suites on the
  branch after merging feature at 6060975 (S3Protocol, S3Multipart, BinaryKeyProtocols, BinaryKeys,
  EmptyKeys, ExternalClient on both targets): 386 cases, 381 passed, 0 failed, 5 skipped. Merge:
  `CHANGELOG.md` (both Added entries kept, one "New documents" line); no server or test code differs
  from the tested tree. Differences with `m24-clients`, fixed when it merges: its Postman "key and
  keyBase64 together" request expects 400 for the same bytes twice (now 200), its `REST_API.md` says
  the query parameter wins on `/command` (now 400 when sources differ), and it reads `PrefixesBase64`
  inside `index_definition` (the server puts it at the top level; the C# SDK reads either).
- **2026-12-06: M25 server merged (branch `m25-server`).** M25-01 to M25-07 and M25-09 ticked: settings
  with live apply; `AnalyticsOperationRegistry` and `RestRouteNormalizer`; the Memory store (bounded by
  `MemoryMaxBytes`, outside `MaxMemoryBytes`) and the Durable store (`AnalyticsTables()` in migration 7,
  separate from `BinaryKeyColumns()`); the flush service and gauge sampler; the query service; REST
  routes under `/v1.0/admin/analytics` with OpenAPI; the WebSocket `Analytics` operation and MCP
  `pepperx_analytics` (29 tools); telemetry T-TEL-31 to 37, including the REST response size that was
  always empty. Time to first byte per protocol: REST and S3 read Watson 8.0's
  `Response.Timestamp.Start` (status line and headers written) in PostRouting; RESP measures arrival to
  reply buffered, with total at the flush; WebSockets measure receive to serialize to send; MCP total
  equals handler completion (`TotalMeasured: false`, `BytesMeasured: false`, since Voltaic cannot match
  a sent response to a call). The server emits both `BucketSeconds` and `BucketMinutes`, catalog
  `SeriesCount` and `Series`, and both catalog node forms, so the client branches built on the fixtures
  work unchanged. Open: M25-08 (the typed `WsAnalyticsRequest` class), M25-16 (xUnit and NUnit runs),
  M25-17 (the gate: a partial run on a loaded machine showed about 48 B more allocation per operation
  with analytics on in every Memory workload, which fails the rule; throughput varied too much to judge
  2%; the allocation gets fixed first and the gate reruns in the idle-machine pass; `Enabled` stays at
  its default until then), and M25-18 (no full regression, per the owner's rule). Merge: no conflicts.
  Fixed after merging: the expected MCP tool lists in `McpProtocolSuite` and T-EXT-49 lacked
  `pepperx_analytics` (each branch had updated a different list); the Postman "Breakdown by operation"
  test required shares to sum to 100, but `limit` caps breakdown rows with no `(other)` row
  (clarification 2), so it now requires 100 only when fewer than 50 rows return. Affected suites on the
  merged tree, both targets: AnalyticsRollup, AnalyticsProtocol, AnalyticsApi, LibraryTelemetry,
  BinaryKeyProtocols, EmptyKeys, McpProtocol, CommandInterface, AnalyticsHistogram, AnalyticsRecorder,
  AnalyticsCluster, Telemetry, ModeSettings, AdminSurface, DurableSchema, WebsocketProtocol, RestApi,
  S3Protocol: 593 cases, 578 passed, 4 failed (the tool lists), 11 skipped; after the fixes, McpProtocol
  and ExternalClient on both targets: 116 of 116 with Newman green.
- **2026-12-06: M24-09 to M24-12 merged into `m24-clients` and verified against the merged server.**
  Merged feature (M24-07/08, M25 dashboard and clients) into `m24-clients`. Conflicts: `CHANGELOG.md`
  (both kept, CRLF kept), `MCP_API.md`, `REST_API.md`, `WEBSOCKETS_API.md` (feature's key-source wording),
  `RESP_API.md` (the branch's text-protocol bullet), `S3_API.md` (feature's listing row), the two Object
  details modals (the branch's key subtitle with feature's `size="full"`), the Postman variables
  (`binVersion` and the Analytics ones), `postman/README.md`, `SdkSuites.cs` (key and analytics suites),
  and the imports of `mappers.ts` and `models.py`; no line-ending conflicts. The four known differences
  now follow the server: the Postman request "key and keyBase64 naming different keys (400)" sends
  `bo/x` and `bo/\xff` (both 400 requests assert the server's message); `REST_API.md`, `DATA_TYPES.md`,
  and `postman/README.md` say disagreeing sources are 400; `PrefixesBase64` is read only at the top
  level of `/indexes/{name}` in the three SDKs and the dashboard; and the C# clients no longer refuse
  `Key` with `KeyBase64` (Python keeps the text when both arrive). Also: C# typed helpers gained
  `byte[]` overloads (clarification 13; not `StreamReadGroupAsync`, whose key follows `STREAMS`), the
  CHANGELOG notes the nullable SDK `Key`, the Analytics key label uses the M24 quoted form, and
  `qa/modals.mjs` gained the binary and empty key cases. Checks against a Memory and a Durable node
  built from the merged tree (binary and empty keys loaded over RESP): solution and C# SDK build with
  zero warnings; C# 73 passed, 0 failed, 12 skipped on each node; Python 131 passed and 12 skipped
  (Memory), 129 and 14 (Durable); JavaScript 104 passed and 12 skipped (Memory), 102 and 14 (Durable);
  every skip is an analytics case (no M25 server yet) or the other mode's case. Newman over the whole
  collection: every folder except Analytics passes on both nodes (Binary and empty keys 26 requests,
  65 of 65 assertions); the Analytics folder's 73 assertions fail because the server does not serve
  `/v1.0/admin/analytics` yet (M25-14). Dashboard lint clean, vitest 231 of 231 (a CSV-download test
  removed its `revokeObjectURL` stub before the deferred revoke ran; fixed), build clean; the visual,
  locale, and modal sweeps are clean on both nodes. Open: the Postman Analytics folder and the SDK
  analytics live tests wait for the M25 server.
- **2026-12-06: M24 clients merged into feature (branch `m24-clients`).** M24-09 to M24-12 ticked on the
  branch (entry above). Merge into feature after the M25 server: one `V020_PLAN.md` Progress Log conflict
  (both kept). On the merged tree: zero warnings; dashboard lint clean and vitest 231 of 231;
  ExternalClient, BinaryKeys, and EmptyKeys on both targets 292 cases, 287 passed, 0 failed, 5 skipped,
  with Newman over the whole Postman collection green on both targets, the Analytics folder included
  (the branch's only failures were that folder before the M25 server merged), so M24-11 is fully met.
  The SDK analytics live tests (M25-13) still need a run against a node with the analytics routes.
- **2026-12-06: follow-ups merged (branch `followups`).** Analytics recording adds no allocation per
  operation (the M25-17 prerequisite): RESP's `RespAnalyticsState.TakeArrival` called
  `ConcurrentQueue.TryPeek`, which stops the queue reusing its segment's slots, so it kept allocating
  segments (now `TryDequeue` only); REST boxed `HttpMethod.ToString()` and cut the container name with
  `Substring` per request (now a switch and a span lookup), and User-Agent client names are cached.
  Allocated bytes per operation, Memory, analytics off/on, before then after: get-set-small 3,320/3,366
  then 3,319/3,320; pipeline-16 6,972/7,018 then 6,972/6,973; hash-session 3,572/3,618 then
  3,571/3,560; rest-command 54,941/54,991 then 54,941/54,955. M25-17 stays open for the idle-machine
  rerun. M25-08 ticked: `WsAnalyticsRequest` binds the WebSocket `Analytics` body with unchanged
  behavior. Hash lazy-expiry notifications match Redis 8.12.1 in both modes (a named expired field
  publishes `hexpired`, or `del` when it was the last; `HGETDEL`/`HGETEX` handle only the fields they
  name; `HDEL` counts expired fields; whole-hash reads are silent; Durable now removes a named expired
  field), T-KSN-47 (46 steps checked against Redis), T-DHF-01, 02, and 04 updated. T-BIN-75: top keys
  report `Key` null plus `KeyBase64`, and eviction notifies the exact key bytes. Not fixed: `HSET` over
  an expired field replies 1 where Redis replies 0, and Redis's `HEXPIRE` on an expired field returns 1.
  Merge: no conflicts. Affected suites on the merged tree (AnalyticsProtocol, AnalyticsApi,
  WebsocketProtocol, RespKeyspace, RespHash, SetMemberExpiry, BinaryKeyProtocols on both targets,
  AnalyticsRecorder, DurableHashFieldExpiry, MemoryExpiry): 484 cases, 476 passed, 0 failed, 8 skipped.
- **2026-12-06: M24-13 and M24-14 merged (branch `m24-tests`).** The fuzz generator gains a binary key
  alphabet (`PEPPERX_FUZZ_KEYS=binary`: NUL, CR LF, `\xff\x80`, an overlong form, an encoded surrogate,
  a truncated sequence, valid multi-byte characters) sent as raw bytes with each seed's command sequence
  kept, and the fuzz cleanup sends keys back as raw bytes; T-BIN-94 runs it per target. The fuzz found
  that `NOGROUP` errors wrote a binary key as U+FFFD (and NUL as a space): `RedisErrors` now formats key
  and group as Redis does (up to the first NUL) and `CommandReply.Error` sends codec escapes back as the
  key's bytes (T-BIN-45B). New empty-key scripts T-EMK-39 (bits), 40 (HyperLogLog), and 41 (the empty
  key beside binary keys in multi-key commands). `BinaryKeyGuardSuite`: T-BIN-91, a source guard over
  Core and Server with a reasoned exception list; T-BIN-93, nasty-set keys at the key-spec positions of
  the parity fixture commands (6,411 commands over 297 names checked, cross-checked with `COMMAND
  GETKEYS`). Binary-key fuzz at 10,000 commands per seed: 20 of 20 seeds clean on Memory and Durable.
  Allocation per op unchanged (get-set-small 3,366, pipeline-16 7,019, hash-session 3,618 to 3,619;
  latency within noise). M24-13 and M24-14 ticked, with affected suites in place of a full regression
  (owner's rule). Merge: no conflicts. On the merged tree (BinaryKeyGuards, BinaryKeys, EmptyKeys,
  RespStreamGroup on both targets where they apply, KeyCodec): 301 cases, 295 passed, 0 failed, 6
  skipped. Open: analytics records REST `?key=%FF` as U+FFFD (`AnalyticsHost` reads the decoded query;
  on T-BIN-91's exception list); stream group names with invalid bytes show U+FFFD in `NOGROUP` (group
  names are not keys).
- **2026-12-06: M22-10 em-dash check (part).** `grep -rn $'\xe2\x80\x94'` over every tracked document:
  two in `docker/config/README.md` and user-facing dashboard strings (three in `en.json`, two in
  `de.json`, three in `zh.json`) reworded without them; README.md's Status paragraph already had none.
  The three files under `memory/` (developer notes this release does not change) still contain them.
  Code placeholders such as `'—'` for an empty cell are UI text, not documents, and stay. M22-10 stays
  open for the final humanizer pass. Dashboard vitest 231 of 231 after the locale edits.
- **2026-12-06: M22-10 humanizer pass merged (branch `docs-pass`).** Final writing pass over the 26
  documents changed in v0.2.0: emphasis bold removed from running prose, filler and restated sentences
  cut, comma splices and overlong sentences split, "Memory mode" in the `MEMORY_MODE.md` title, SDK README
  wording aligned. Drift fixed, each checked against code or the plan: `ANALYTICS.md` Overhead records
  the allocation result and on-by-default with no throughput claim; the RESP key cap moved to the Durable
  list in `RESP_API.md`; `CHANGELOG.md` 0.2.0 has one Fixed section in Keep a Changelog order and a
  `[0.2.0]` link (`[0.1.3]` left: the repository has no tags); `dashboard/README.md` QA sentence per
  script, its two Analytics sections merged, the stale focus-trap gap removed; `dashboard/qa/README.md`
  modals text under its heading; SDK refusal lists include scripting; `DOCKERHUB_README.md` dashboard
  default `http://127.0.0.1:8000`; `dashboard/qa/README.md` counts; `CACHING.md` status (implemented;
  C8-07, C8-08, C9-04 open); the broken `BACKEND_ARCHITECTURE` link in `MULTIPART.md`. Left as
  historical record: `MULTIPART.md` and `CACHING.md` decision text. Left in code: `dashboard/public/
  config.json` says `localhost:8000` where `runtimeConfig.js` defaults to `127.0.0.1`. No em-dashes; 616
  relative links and anchors resolve; CRLF files unchanged. M22-10 ticked. Merge: no conflicts.
- **2026-12-06: expired hash field replies merged (branch `hset-expired`, owner kept for 0.2.0).** Checked
  against a private Redis 8.12.1 with active expiry off: `HSET` over an expired field not yet removed
  replies 0 (it was 1 in both modes); the `HEXPIRE` family treats such a field as present (a future time
  brings it back with its old value and replies 1 with `hexpire`, a past time deletes it and replies 2
  with `hdel`, then `del` when the hash empties, `NX` and `LT` reply 0, `XX` and `GT` apply). Memory:
  `HSET` no longer counts fields its lookup cleared, and the `HEXPIRE` family uses a lookup that keeps
  expired fields. Durable: a write counts only fields with no stored row, and `HEXPIRE` sees expired
  rows and counts the ones it deletes. T-KSN-48 (30 steps, RESP2 and RESP3, reply, notifications, and
  the field afterwards) on both targets. Known issue recorded: `HSETEX` with `FNX`/`FXX` publishes no
  `hexpired`, and `HSETEX KEEPTTL` brings the field back where Redis keeps it expired. Merge: one
  `CHANGELOG.md` conflict against the docs pass's section reorder (the reordered sections kept, the
  `HSETEX` known issue added). On the merged tree: RespKeyspace, RespHash on both targets and
  DurableHashFieldExpiry, 241 cases, 240 passed, 0 failed, 1 skipped.
- **2026-12-06: M25-16 (analytics suites under xUnit and NUnit, cut down by the owner).** Only the T-ANL
  cases (136) ran under the two runners. NUnit exposed two races in the tests, not the product: REST, S3,
  and RESP record a request after its last byte is sent, so a client that has just read that byte can
  query first. T-ANL-53 (`OperationRowAsync`) and T-ANL-89 now poll for up to 5 s. After the fix: NUnit
  128 passed, 8 skipped, 0 failed in three runs; xUnit 136 of 136; console AnalyticsApi and
  AnalyticsProtocol on both targets 88 cases, 84 passed, 4 skipped. M25-16 ticked.
- **2026-12-06: M23-05 (version 0.2.0).** `src/Directory.Build.props` and `Constants.ProductVersion`
  0.2.0; `dashboard/package.json` and its lock (root entries only) 0.2.0; `docker/.env` and the three
  image defaults in `docker/compose.yaml` `v0.2.0`; the build script usage examples (`.sh` and `.bat`)
  `v0.2.0`; the three saved Postman response bodies report 0.2.0. Already 0.2.0: the C# SDK, Python and
  JS manifests, `DOCKERHUB_README.md`, and the README badge, which states the release is alpha. Line
  endings preserved (byte-level replacement). Not changed: the `Radiant` 0.1.4 package reference (a
  dependency's own version) and the v0.1.4 upgrade fixtures and their comments. Zero warnings;
  AdminSurface and RestApi 53 of 53 (the MCP suites compare against `Constants.ProductVersion`).
- **2026-12-06: M25 clients verified against a real server, merged (branch `m25-verify`).** Memory and
  Durable nodes built from feature with the follow-ups, traffic on REST, S3 (aws CLI, multipart open,
  aborted, and part-uploaded), RESP (redis-benchmark and every data type), WebSockets, MCP HTTP, and MCP
  TCP. Fixed: the dashboard's RESP command families read the row `Value` (the mock had put the family in
  `Operation`, so a real node showed "?" with duplicate React keys), with the mock corrected and a vitest
  case; the SDKs gained `excludeStatus` (clarification 13) and the `errorKind` group (clarification 12);
  SDK live tests no longer require breakdown shares to sum to 100 when `limit` cut rows, nor a count right
  after another suite's reset (a reset discards its whole minute, now documented); Postman sends
  `maxUploads=100`; `ANALYTICS.md`, `REST_API.md`, `WEBSOCKETS_API.md`, and `MCP_API.md` matched to real
  responses; plan sections 4 and 8 gained the Analytics settings and files. Settled: `BucketSeconds` is
  canonical with `BucketMinutes` kept; gauges accept `groupBy=protocol` and `valueType`; seven gauges
  honor `container`, the same set the dashboard uses; `p99` ordering already in every SDK. On both nodes:
  C# 85 of 85; Python 143 (Memory), 141 plus 2 skipped (Durable); JavaScript 116, 114 plus 2 skipped;
  Newman whole collection 690 of 690 (Memory) and 713 of 713 (Durable); dashboard lint, vitest, build,
  visual, locale, and modal sweeps clean, downloads 88 of 88 per node over loopback and LAN, mock off.
  Left as designed: a RESP slow request's `Client` is the remote address, and a reset discards the rest
  of its minute. Merge: no conflicts, no server code changed; zero warnings, dashboard lint clean,
  vitest 232 of 232. M25-10 to M25-15 ticked (M25-15: `ANALYTICS.md` carries the allocation result
  from the docs pass). M25-17 ticked under the owner's cut (allocation rule met, throughput rerun cut,
  on by default). M25-18 ticked: its key outputs pass (T-ANL-89 to 94) and the owner's rule replaces
  the full regression.
- **2026-12-06: M21-05 soaks on the final tree (15 minutes each, owner's cut).** Release build of
  `Test.Performance` at `1c3fd27` plus the version bump. Memory (512 MiB, `allkeys-lru`, filled to 90%):
  0 errors, about 129,000 ops/s throughout, p99 0.70 to 0.76 ms (worst interval 0.88 ms), 7,245,790
  evictions, used 512 of 512 MiB, zero accounting drift after FLUSHALL; RSS up 22.5% with the heap at
  39 MiB after a full GC, the same Server GC retention as the earlier run, not a leak. Durable (two
  in-process nodes, mixed types): 0 errors, counters exact (28,884 of 28,884 acknowledged INCRs), RSS
  down 29.8%, snapshot lag bounded (max 17.0 s, last 6.3 s, against 227 s before the parallel writer);
  p99 about 1.1 s at about 360 ops/s, the extent-file-bound write path already recorded in M21-04.
  M21-05 ticked; the one-hour soaks remain optional for the owner's release machine.
- **2026-12-06: M23-04 smoke test (owner's cut).** Images built from the final tree; `docker/compose.yaml`
  (two Durable nodes) and `docker/compose.memory.yaml` started as shipped, with only the ports the review
  stack held moved. One request per protocol: REST root (reports 0.2.0), container create, object put
  and get, S3 `aws s3 cp` (Durable), WebSocket `ObjectRead`, MCP HTTP and MCP TCP `initialize`, RESP
  `SET`/`GET`, the dashboard page, Grafana health, and Prometheus ready; node2 read node1's object and
  RESP key. 25 of 25 passed. Both stacks and their volumes removed. M23-04 ticked.
- **2026-12-06: M23-01 conformance sweep merged (branch `conformance`).** The CACHING.md C9-07 greps
  across `src/` and `sdk/csharp/` plus the backend, test, frontend, i18n, and repository checks. Clean:
  `var`, tuples, using placement, Console in library code, sync-over-async (four library hits reviewed
  and accepted), `ConfigureAwait` on every await except `Task.Yield`, XML docs (zero-warning build),
  Core dependency direction, migrations 1 to 6 unchanged and migration 7 idempotent, all 124 suites
  registered and runner-agnostic with database skips, six-locale parity at 1,295 keys, ApiClient as the
  only API access, no tracked artifacts. Fixed: `ProtocolEndpoint` in its own file; the backup snapshot
  SQL moved to `ExtentReferenceQueries`; em-dashes removed from C# and dashboard code comments
  (placeholders kept per M22-10); three raw dashboard colors tokenized; `prometheus.yml` renamed to
  `.yaml`; `.claude/worktrees/` ignored. Filed for after 0.2.0, not fixed: partial classes in 56 files
  (owner decision; CODE_STYLE forbids them), `ReceivedLogRecord` as a second public type in
  `OtlpHttpLogReceiver.cs` (test file), nested private types in 89 files, XML docs on 145 private
  members, `await using` disposals without `ConfigureAwait` (about 610), inline SQL in the v0.1
  `Implementations/` files, anonymous response objects in the REST and MCP handlers, two private
  retry-constant pairs, CI on `main` only (owner decision), no README "AOT support" heading. Merge: no
  conflicts; zero warnings; both compose files validate; ESLint clean, vitest 232 of 232; Backup,
  AdminSurface, and RestApi 104 of 104.
- **2026-12-06: M23-02 (release build).** `src/PepperX.sln` and `sdk/csharp/src/PepperX.Sdk.sln` in
  Release: 0 warnings, 0 errors. Dashboard: ESLint clean, vitest 232 of 232, `npm run build` clean. JS
  SDK: `tsc` lint and typecheck clean, build clean, vitest 78 passed and 38 live cases skipped (run live
  in M25-10 to M25-14). Python SDK: ruff 0.17 reported 1,011 findings (224 already on `main`), all but
  two from the `UP` annotation rules; applied ruff's fixes (16 of 17 files use `from __future__ import
  annotations`, so the hints are not evaluated) and wrapped the two long lines. ruff and mypy clean;
  pytest 87 passed, 56 live skipped, on the venv's Python and on Python 3.9.6, the `requires-python`
  floor. M23-02 ticked.
- **2026-12-06: M23-03 (one full console run on net10.0, owner's cut).** At `ecf7888`, with the pinned
  Redis and the real clients present: 6,008 cases, 5,958 passed, 8 failed, 42 skipped, in 26 minutes. No
  client (T-EXT) or Redis parity case skipped; the skips are cases that do not apply to their target
  (two-node and Durable-only cases in Memory variants). The 8 failures were test faults: seven
  DurableEngine million-key keyspace cases seeded `extents.object_key` with text, which M24 made `bytea`
  (now `convert_to(..., 'UTF8')`); T-TEL-34 compared the series gauge before the `/stats` request's
  record landed (now reads until the gauge and the recorder agree, as T-ANL-53 and T-ANL-89 do). After
  the fixes: DurableEngine 53 of 53; Telemetry 37 of 37 in three runs. No product code changed.
  M23-03 ticked.
- **2026-12-07: M23-06 to M23-08 (release, owner's go-ahead).** STATE.md deleted. `feature/v0.2.0`
  merged into `main` (`410c6a2`, no conflicts: `main` had no commits of its own) and both pushed.
  `build-all.sh v0.2.0` from `main` published `jchristn77/pepperx-server` and
  `jchristn77/pepperx-dashboard` at `v0.2.0` and `latest` (Docker Hub shows each `latest` digest equal
  to its `v0.2.0`). `PepperX.Sdk` 0.2.0 and its symbols package pushed to NuGet. The Python SDK `pepperx`
  0.2.0 (wheel and sdist) published to PyPI with an owner-supplied token, and confirmed by a clean
  install. The JavaScript SDK is published to npm as `@joelchristner/pepperx-sdk` 0.2.0
  (the owner's choice: the account cannot publish to the `@pepperx` scope); the package name, the SDK
  READMEs, and the `index.ts` doc example were renamed to match. The owner's local stack runs the published `v0.2.0` images with its volumes kept. The
  owner was reminded to integrate v0.2.0 into Switchboard.
