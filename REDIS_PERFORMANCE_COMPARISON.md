# PepperX vs Redis: Performance and Capability Comparison

**Status:** In progress on `feature/redis-performance`, 2026-12-08. The fair Memory-mode baseline (S1) has
been run on the `bench/` stack, gaps found there have been fixed, and [Results](#results) R1 holds the
current numbers. **Scope:** Memory mode only. The durable comparisons (S3 to S6) are out of scope for this
round by decision on 2026-12-08; their sections stay as the plan for a later round.

**Versions under test:** PepperX v0.2.0 (Memory and Durable modes) and Redis 8.12.1, the version the
parity scripts and `docker/compose.test.yaml` pin.

---

## Contents

1. [Goals and non-goals](#1-goals-and-non-goals)
2. [What people use PepperX for](#2-what-people-use-pepperx-for)
3. [Comparison matrix](#3-comparison-matrix)
4. [Fairness rules and test environment](#4-fairness-rules-and-test-environment)
5. [Tools](#5-tools)
6. [Workloads](#6-workloads)
7. [Test dimensions and sweeps](#7-test-dimensions-and-sweeps)
8. [Correctness gates](#8-correctness-gates)
9. [Procedure](#9-procedure)
10. [Results](#results)
11. [Analysis](#analysis)
12. [Plan to resolve and close gaps](#plan-to-resolve-and-close-gaps)

---

## 1. Goals and non-goals

**Goals**

- Answer, with numbers we can defend, the question a user asks before switching: *for the things I
  use Redis for, how much throughput and latency do I give up or gain with PepperX, and what do I get
  for it?*
- Measure each mode against the Redis setup a user would actually choose instead of it:
  - **Memory mode** against Redis with persistence off.
  - **Durable mode** against Redis with AOF, and against Redis with replication and Sentinel.
- Cover the capabilities people use PepperX for (section 2), not only `GET`/`SET`.
- Find out where PepperX stands against the [Appendix B targets](archive/V020_PLAN.md#appendix-b-performance-targets)
  under fair conditions, and turn every miss into a tracked item in the
  [gap plan](#plan-to-resolve-and-close-gaps).
- Make the comparison repeatable: one command per scenario, results as JSON in the repository, and a
  smaller version that runs in CI to catch regressions.

**Non-goals**

- Beating Redis on raw single-key throughput. Appendix B targets a fraction of Redis on purpose.
- Benchmarking commands PepperX does not implement (Lua, `FUNCTION`, Redis Cluster, `WAIT`, and the
  rest of the [not supported list](docs/RESP_API.md)). These go in the capability table in
  section 3.3, with no performance numbers.
- Comparing with Valkey, Dragonfly, KeyDB, or Garnet. The harness should make that easy to add later.

---

## 2. What people use PepperX for

These are the use cases the README and [MEMORY_MODE.md](docs/MEMORY_MODE.md) promote. Each one maps
to workloads in section 6. A use case counts as covered only when it has at least one throughput
workload and one correctness check.

| # | Use case | Mode | Redis features it relies on | PepperX-only value | Workloads |
|---|---|---|---|---|---|
| U1 | **Cache** (look-aside, with TTL and eviction) | Memory, Durable + read cache | `GET`/`SET`/`EX`, `maxmemory`, eviction policies | Same keys reachable over REST and S3, with labels and tags on each key | `get-set-small`, `set-large`, `cache-eviction`, `pipeline-16`, value-size sweep |
| U2 | **Session store** | Memory, Durable | Hashes, `HEXPIRE`, `EXPIRE` | Sessions are durable and shared across nodes in Durable mode | `hash-session`, `hash-field-ttl` |
| U3 | **Rate limiter and counters** | Memory, Durable | `INCR`, `INCRBY`, `EXPIRE`, `MULTI`/`EXEC` | Exact counts across nodes in Durable mode | `incr-hot-key`, `multi-exec`, new `rate-limit-window` |
| U4 | **Job queue** | Memory, Durable | Lists with `BLPOP`/`BRPOP`, streams with consumer groups | A blocked pop on one node is served by a push on another | `list-queue`, `stream-consumer-group` |
| U5 | **Leaderboard** | Memory | Sorted sets | | `zset-leaderboard` |
| U6 | **Real-time fan-out** | Memory, Durable | Pub/sub, keyspace notifications | WebSocket change notifications | `pubsub-fanout`, new `keyspace-notify` |
| U7 | **Document store with search** | Memory, Durable | JSON, `FT.SEARCH`, `FT.AGGREGATE` | Label, tag, and metadata search across containers | `json-get-set`, `json-numincrby`, `ft-search-text`, `ft-search-hybrid`, `ft-aggregate` |
| U8 | **Analytics sketches** | Memory, Durable | HyperLogLog, Bloom, Top-K | | `pfadd-pfcount`, `bf-add-exists`, `topk-add` |
| U9 | **Time series and metrics** | Memory, Durable | `TS.*` | | `ts-add-range`, `ts-mrange` |
| U10 | **Vector similarity and RAG memory for agents** | Memory, Durable | Vector sets (`VADD`/`VSIM`) | MCP tool access to the same keys | `vsim-knn`, new `mcp-tool-call` |
| U11 | **Geospatial lookups** | Memory, Durable | `GEOADD`, `GEOSEARCH` | | `geo-search` |
| U12 | **Durable, multi-node shared state** | Durable (HA) | Redis primary with replica, AOF, and Sentinel | No leader election or resharding, recoverable from extent files | Every Durable workload through Switchboard, plus failover tests in section 7.6 |
| U13 | **One namespace over several protocols** | Both | (No Redis equivalent: usually Redis plus S3 plus an API layer) | REST, S3, WebSockets, and MCP against the same keys | `rest-command`, `rest-envelope-read`, `mixed-protocol`, new `s3-get-put` |

U12 and U13 have no direct Redis equivalent. For them we measure PepperX against the multi-component
setup a team would otherwise build (section 3.2), and report its absolute numbers against the
Appendix B Durable targets.

---

## 3. Comparison matrix

### 3.1 Head-to-head scenarios

S1 and S2 are in scope for this round. S3 to S6 (Durable mode) are deferred.

| ID | PepperX | Redis baseline | Why it is a fair pair | Main questions |
|---|---|---|---|---|
| **S1** | Memory mode, 1 node | Redis 8.12.1, `save ""`, `appendonly no` | Both in memory, both single node, neither persists | Throughput ratio, latency, memory per key, CPU per operation |
| **S2** | Memory mode, 1 node | Redis 8.12.1 with `io-threads 4` | PepperX uses every core, and Redis can too for I/O | Does the gap change when Redis gets more cores? |
| **S3** | Durable mode, 1 node + PostgreSQL | Redis, `appendonly yes`, `appendfsync everysec` | The most common "durable Redis" setup | Cost of persistence. Note that Redis everysec can lose about 1 s of writes, while PepperX loses none |
| **S4** | Durable mode, 1 node + PostgreSQL | Redis, `appendonly yes`, `appendfsync always` | Same guarantee: a write is on disk before the reply | The honest durable-to-durable comparison |
| **S5** | Durable mode, 2 to 4 nodes behind Switchboard | Redis primary + 1 replica + 3 Sentinels, AOF everysec, client reads from the primary | The usual HA Redis deployment | Scale-out, failover time, and lost writes on failover |
| **S6** | Durable mode, N nodes | Redis Cluster, 3 shards | Write scale-out | Linear scaling vs sharding. PepperX should not need resharding, but PostgreSQL is a shared bottleneck |

### 3.2 PepperX-only scenarios (absolute numbers, with a composite baseline where useful)

| ID | PepperX | Baseline | Question |
|---|---|---|---|
| **S7** | REST `/command` and envelope reads | The same operation through a small API service in front of Redis (ASP.NET minimal API + StackExchange.Redis) | Is REST access to PepperX cheaper than the API layer people put in front of Redis? |
| **S8** | S3 PUT and GET through PepperX | MinIO on the same host | Is PepperX's S3 interface competitive for small and medium objects? |
| **S9** | `mixed-protocol` (RESP writes, REST reads) | Redis plus an API layer (S7) | Cost of reaching one namespace over several protocols |
| **S10** | MCP tool calls (`store`, `read`, `search`) | None | Latency an agent sees per tool call |

### 3.3 Capability comparison (no benchmark)

This table is filled from [RESP_API.md](docs/RESP_API.md) and the parity scripts. It is part of the
comparison because people choose a store on capability first.

| Capability | Redis 8.12.1 | PepperX Memory | PepperX Durable | Notes |
|---|:---:|:---:|:---:|---|
| Strings, hashes, lists, sets, sorted sets, streams | yes | yes | yes | Parity scripts compare replies |
| JSON, Bloom, Cuckoo, CMS, Top-K, t-digest, TS, vector sets | yes | yes | yes | |
| Query Engine (`FT.*`) | yes | yes | yes | |
| Transactions (`MULTI`/`EXEC`/`WATCH`) | yes | yes | yes | |
| Pub/sub, keyspace notifications, blocking commands | yes | yes | yes, across nodes | |
| Lua scripting and functions | yes | no | no | Gap G-C1 |
| Persistence of an in-memory dataset (RDB or AOF) | yes | no | n/a (always durable) | Gap G-C2 |
| Replication, `WAIT` | yes | no | n/a (shared storage) | |
| Redis Cluster protocol | yes | no | no | Gap G-C3 |
| ACLs and `AUTH` | yes | no | no | By design, PepperX sits behind an access layer |
| Eviction policies | 8 | 8 | n/a | |
| Multi-protocol access (REST, S3, WS, MCP) | no | yes | yes | |
| Label, tag, and metadata search on every key | no | yes | yes | |
| Rebuild metadata from storage | n/a | n/a | yes | |
| Multi-node writes with no resharding | no (Cluster reshards) | no | yes | |

---

## 4. Fairness rules and test environment

### 4.1 Why the existing numbers are not a fair comparison

The M21 runs in `src/Test.Performance/results/` show Memory mode at **2.4x to 5.6x Redis** on most
workloads. These ratios should not be published. In those runs:

- PepperX ran **in-process** inside the harness (`InProcessNode`), on native macOS, over loopback.
- Redis ran in **Docker Desktop**, inside a Linux VM, reached through the port forwarder.

- The reference Redis came from `docker/compose.test.yaml`, which pins it to **`linux/amd64`** for
  reply parity in the last digits of geo math. On Apple silicon that image runs under x86-64
  emulation, several times slower than a native build.

Redis's p50 of 0.89 ms for `GET`/`SET` is roughly ten times what Redis does on bare loopback. The
comparison measured the network path and the emulator, not Redis. Confirmed on 2026-12-08: on the
`bench/` stack (section 9.2), native Redis did 238k `GET`/`SET` per second, not 55k, and PepperX's
real ratio was 0.61, not 2.74. Every number from here on must follow the rules below.

### 4.2 Rules

1. **Same network path.** Both servers are reached the same way: both in containers on the same
   Docker network on a Linux host, or both native processes on the same Linux host. Never in-process
   against containerized, and never Docker Desktop on macOS for published numbers.
2. **Load generator on a separate host** for the published runs (a 10 GbE or faster link, the same
   switch). Same-host runs are fine for development and CI, but the generator must be pinned to cores
   the servers do not use.
3. **Equal CPU and memory budgets.** Each server gets the same cpuset (`--cpuset-cpus`) and memory
   limit. Run at **1, 2, 4, and 8 cores**. Redis's main thread uses one core and PepperX uses all of
   them, so one core count alone would mislead. Report throughput **per node** and **per core
   used**, measured from cgroup CPU time.
4. **Equal durability.** Each durable pair (S3, S4) gives the same guarantee, and the table states
   that guarantee. PostgreSQL runs on the same class of disk as Redis's AOF, with
   `synchronous_commit` and `fsync` at their defaults, recorded.
5. **Equal client.** Both servers are driven by the same client, connection count, pipeline depth,
   key distribution, and value sizes. Every run repeats with **two client stacks**: the .NET harness
   (`Test.Performance`) and an independent C tool (`memtier_benchmark`), so that a weakness in either
   client does not show up as a server result.
6. **Warm state.** 10 s warm-up, 30 s measured (60 s for Durable), **5 runs**, report the **median**
   with min and max. The M21 runs used `--pick best`, which flatters both sides. Use `median`.
7. **Closed and open loop.** Closed-loop runs (fixed connections, as fast as possible) give peak
   throughput. Open-loop runs at fixed rates (section 7.4) give latency without coordinated omission.
   Latency claims come only from open-loop runs.
8. **Record everything.** Commit hash, image digests, kernel, CPU model, governor, core assignment,
   server configs, client versions, and the full JSON. A result without its environment is not
   published.

### 4.3 Reference environment

| Role | Spec (proposed) |
|---|---|
| Server host | Linux (Ubuntu 24.04 LTS), 16 or more physical cores, performance governor, SMT off, NVMe disk for PostgreSQL, extents, and AOF |
| Load host | Separate Linux host, same rack or VPC placement group, 16 or more cores |
| Network | 10 GbE or faster; check the baseline first with `sockperf` or `iperf3` |
| Containers | Docker Engine (not Desktop), host networking or one bridge network, every container in its own cpuset |
| Cloud equivalent | Two `c7i.4xlarge` (or similar) in one cluster placement group, gp3 or io2 volumes with provisioned IOPS recorded |

A same-host **dev profile** (one Linux machine, cpusets split between servers and the generator) is
defined for quick iteration and CI. Its numbers are labelled "dev" and are never put next to
published numbers.

---

## 5. Tools

| Tool | Role | State |
|---|---|---|
| `src/Test.Performance` | The main harness: 30 workloads, HdrHistogram-style percentiles, allocation and GC sampling, `--compare-redis`, JSON results | Exists. Needs the changes in section 9.1 |
| `tests/RedisBenchmark.sh` | `redis-benchmark` default suite with `--compare` and ratio targets | Exists |
| `memtier_benchmark` | Independent C load generator: Gaussian and Zipf key patterns, read/write ratios, value-size ranges, `--rate-limiting` for open-loop runs, HDR output | New, run from its official container |
| `docker/smoke/smoke.py` | HA stack smoke and load tests, used for failover scenarios | Exists |
| Parity scripts (redis-py, ioredis, StackExchange.Redis) | Reply-for-reply correctness against Redis 8.12.1 | Exist. Run before every benchmark session as a gate |
| `warp` (MinIO) or `s3-benchmark` | S3 throughput for S8 | New |
| `perf`, `dotnet-counters`, `dotnet-trace`, `pidstat` | CPU profiles and per-process CPU time during runs | New in the procedure |

---

## 6. Workloads

### 6.1 Existing `Test.Performance` workloads, mapped to use cases

| Workload | Use case | What it does | Correctness check |
|---|---|---|---|
| `get-set-small` | U1 | 50/50 SET and GET, 64 B values, 100k keys | Errors = 0 |
| `pipeline-16` | U1 | 8 SET + 8 GET per pipeline | Errors = 0 |
| `set-large` | U1 | SET of 64 KiB values, 1k keys | Errors = 0 |
| `cache-eviction` | U1 | 64 MiB limit, `allkeys-lru`, 200k x 1 KiB keys, skewed reads, set on miss | Hit rate within 3 points of Redis |
| `incr-hot-key` | U3 | INCR on one key from 200 connections | Final value = acknowledged INCRs |
| `multi-exec` | U3 | MULTI, INCR, SET, EXEC over 1k counters | Counters sum to acknowledged EXECs |
| `hash-session` | U2 | 70% HGET, 20% HSET, 10% HGETALL on 10k hashes | Errors = 0 |
| `hash-field-ttl` | U2 | HSET, HEXPIRE, HGET in rotation | Errors = 0 |
| `list-queue` | U4 | LPUSH to 8 queues, 25 BRPOP consumers, end-to-end latency | Every message consumed once |
| `stream-consumer-group` | U4 | XADD to 4 streams, XREADGROUP + XACK | Every entry acknowledged once |
| `zset-leaderboard` | U5 | 50% ZINCRBY, 30% ZREVRANGE top 10, 20% ZREVRANK on 100k members | Errors = 0 |
| `pubsub-fanout` | U6 | 4 publishers, 100 subscribers on one channel | Deliveries = publishes x subscribers |
| `json-get-set`, `json-numincrby` | U7 | JSON path reads, writes, increments | Errors = 0 |
| `ft-search-text`, `ft-search-hybrid`, `ft-aggregate` | U7 | Query Engine over an index of up to 1M documents | Result sets equal Redis's for a fixed query set |
| `pfadd-pfcount`, `bf-add-exists`, `topk-add` | U8 | Probabilistic structures | Estimates within each structure's error bound |
| `ts-add-range`, `ts-mrange` | U9 | Time series append and range | Errors = 0 |
| `vsim-knn` | U10 | 100k x 384-dimension vectors, Q8, VSIM COUNT 10 | Recall@10 vs exact search, reported for both |
| `geo-search` | U11 | 100k points, GEOSEARCH 5 km COUNT 10 | Result sets equal Redis's |
| `rest-command`, `rest-envelope-read`, `mixed-protocol` | U13 | REST and mixed-protocol access | Errors = 0 |

### 6.2 New workloads to add

| Workload | Use case | Definition | Why |
|---|---|---|---|
| `rate-limit-window` | U3 | `INCR key; EXPIRE key 60 NX` in a pipeline, 100k client IDs, Zipf distribution | The most common rate-limiter pattern. Tests TTL bookkeeping under load |
| `cache-aside-realistic` | U1 | 90/10 GET/SET, Zipf(0.99) over 1M keys, values from 100 B to 4 KiB (log-normal), TTL 300 s | Closer to production caches than 50/50 uniform 64 B |
| `value-size-sweep` | U1 | GET/SET at 64 B, 1 KiB, 16 KiB, 64 KiB, 256 KiB, 1 MiB | Finds where the large-value cliff begins (see the `set-large` gap) |
| `keyspace-notify` | U6 | `notify-keyspace-events KEA`, subscribers on `__keyevent@0__:set`, writers at a fixed rate | Notification overhead on the write path |
| `expire-churn` | U1, U2 | 1M keys with 1 to 10 s TTLs, steady writes; measure expiry lag and the latency hit from active expiry | TTL-heavy workloads are common, and expiry cycles cause latency spikes |
| `large-dataset` | U1 | 10M keys, 100 B values; record bytes per key (`INFO memory` vs RSS) | Memory efficiency often decides the choice for a cache |
| `s3-get-put` | U13 | 4 KiB, 1 MiB, and 64 MiB objects through the S3 port, against MinIO | S8 |
| `mcp-tool-call` | U10, U13 | `store` / `read` / `search` tool calls over MCP HTTP and TCP | S10 |
| `restart-recovery` | U12 | Time from process start to first served request with 1M, 10M keys (Durable), and Redis AOF reload time | Recovery time is part of the cost of durability |

---

## 7. Test dimensions and sweeps

Each workload runs at the **baseline point** (50 connections, no pipelining, 4 cores). The
workloads marked "sweep" also run across these dimensions.

### 7.1 Concurrency sweep (all U1 to U5 workloads)

Connections 1, 4, 16, 50, 200, 1000. Plot throughput against p99. The **knee**, the highest
throughput before p99 exceeds 2x its low-load value, is the headline number for each workload.

### 7.2 Pipelining sweep (`get-set-small`, `hash-session`)

Pipeline depths 1, 4, 16, 64, 256. The README says Redis wins under deep pipelining. Measure by how
much.

### 7.3 Core sweep (S1, S2, S3)

Cpusets of 1, 2, 4, 8 cores. For Redis S2, `io-threads` = cores - 1. Report ops/s and ops/s per
core consumed.

### 7.4 Open-loop latency (all Memory workloads, `hash-session` and `get-set-small` in Durable)

Fixed request rates of 10%, 25%, 50%, 75%, and 90% of the measured peak of the **slower** of the two
systems, so both run at the same absolute rate. Report p50, p99, p99.9, and max, corrected for
coordinated omission (`memtier --rate-limiting` with HDR output, and the harness's open-loop mode
from section 9.1).

### 7.5 Soak (S1 and S3)

60 minutes at 50% of peak on `cache-aside-realistic` and `hash-session`. Sample every 10 s:
throughput, p99, RSS, GC pause time (PepperX), `used_memory` and fragmentation (Redis). Pass
criteria: no upward trend in p99 or RSS after the first 5 minutes, and no single stall over 50 ms.
`Test.Performance --soak-minutes` already supports this.

### 7.6 Failure and recovery (S5)

At 50% load on `hash-session`, with the write log on:

1. Kill one PepperX node, or the Redis primary.
2. Measure: time until error-free throughput is back, number of failed requests, and **acknowledged
   writes lost** (compare the client's acknowledged log with the final state).
3. Restart the node and measure time to rejoin and the latency impact.
4. Run a rolling restart (`docker/switchboard/rolling-restart.sh`) under load. Expect zero failed
   requests.

Expected: PepperX loses zero acknowledged writes. Redis with async replication can lose a window.
This is the PepperX advantage in U12, and it should be measured, not just claimed.

### 7.7 Resource efficiency

For each baseline run, record CPU-seconds per 1M operations, RSS at the end, bytes per key, and for
Durable, disk bytes written per operation (`iostat`) on both PepperX (PostgreSQL plus extents) and
Redis (AOF).

---

## 8. Correctness gates

A benchmark result is valid only if every gate passes. A fast wrong answer is a failure.

| Gate | Check |
|---|---|
| G1 | Parity scripts pass against both servers in the same session |
| G2 | Zero errors in each run, or under `--max-error-rate` with every error type listed |
| G3 | Each workload's `VerifyAsync` passes (exact counters, exact message delivery) |
| G4 | Search, geo, and vector result sets match Redis for a fixed query set. Vector results are compared by recall |
| G5 | Durable: no acknowledged write lost in section 7.6, and a metadata rebuild from extents after the run matches the live state |
| G6 | `cache-eviction`: `maxmemory` respected within 5%, hit rate within 3 points of Redis |

---

## 9. Procedure

### 9.1 Harness changes needed first

Status: items 1 to 7 are done (`src/Test.Performance`: `--rate`, `--pick median`, `--cgroup-root` and
`--container` for server CPU and memory, environment capture, `--redis-profile`, which also refuses a
Redis without its modules, and the section 6.2 workloads). The harness rejects unknown arguments.

1. **External-target mode for Memory.** `--mode memory --resp host:port --rest url` must work the
   way Durable's external mode does, so PepperX runs in a container with the same network path as
   Redis. Retire the in-process node from comparison runs (it stays for quick profiling).
2. **Open-loop mode.** `--rate N` sends at a fixed schedule and records latency from the scheduled
   send time, not the actual one.
3. **Default `--pick median`** with `--runs 5`, and store min and max in the row.
4. **Server-side CPU accounting.** Read cgroup `cpu.stat` for both containers before and after each
   run, and add `CpuSecondsPerMillionOps` to `TargetRunResult`.
5. **Environment capture.** Write the commit, image digests, `uname -a`, `lscpu`, cpusets, and both
   server configs into the JSON header.
6. **Redis profiles.** A `--redis-profile` flag (`nopersist`, `iothreads`, `aof-everysec`,
   `aof-always`) that checks the reference's `CONFIG GET` matches before running, so a mislabelled
   run cannot happen.
7. **New workloads** from section 6.2.

### 9.2 Running a scenario

`bench/` holds the stack: `bench/compose.yaml` (PepperX built from `docker/server/Dockerfile`, native-architecture
Redis 8.12.1 started through its entrypoint so the JSON, Search, TimeSeries, and Bloom modules load, optional
PostgreSQL, and the harness and memtier containers), each server in its own cpuset on one Docker network.

```bash
# S1 at 4 cores per server: fresh stack, harness in a container, JSON to bench/results/
bench/run.sh s1 --cores 4 --tag mytag -- --warmup 5 --duration 15 --runs 3 --pick median --scale 0.1

# Only some workloads
bench/run.sh s1 -- --workload get-set-small,geo-search --runs 3 --pick median

# Independent client cross-check (memtier_benchmark against both servers)
bench/memtier.sh

# Tear down
bench/run.sh down
```

Run one bench script at a time: each starts from a fresh stack. Arguments after `--` go to the harness; in
zsh, write them out rather than through an unquoted variable, which zsh does not split. Experiment knobs
(environment, default is the product's): `BENCH_PX_DATAS=0` (turn off GC dynamic adaptation),
`BENCH_PX_LOH=<hex bytes>` (large-object threshold), `BENCH_PX_ANALYTICS=false`.

### 9.3 CI regression check

A smaller version runs nightly on a fixed Linux runner: S1 at 4 cores, `get-set-small`,
`hash-session`, `zset-leaderboard`, `pipeline-16`, `set-large`, `ft-search-text`, 3 runs of 15 s.
Fail if a PepperX/Redis ratio drops more than 10% below the trailing 7-day median, or if any gate
fails. Only the affected workloads run on PRs that touch the RESP or storage hot paths.

---

## Results

### R0. Prior data: M21 runs, 2026-12-06 (not a fair comparison)

The harness ran on macOS (18 logical CPUs), with PepperX **in-process** and Redis in **Docker
Desktop**, 50 connections, 15 s runs, best of 3. See section 4.1 for why these ratios are inflated in
PepperX's favour. They appear here only as a starting point and for the relative gaps between
workloads, which are still informative.

**Memory mode vs Redis (`m21-memory.json`, with `m21-memory-after-fixes.json` where rerun)**

| Workload | PepperX ops/s | PepperX p99 ms | Redis ops/s | Redis p99 ms | Ratio | Appendix B ratio target | Appendix B p99 target |
|---|---:|---:|---:|---:|---:|---:|---:|
| get-set-small | 151,429 | 0.48 | 55,352 | 1.67 | 2.74 | 0.6 | 1.5 |
| pipeline-16 | 832,536 | **6.99** | 621,552 | 2.16 | 1.34 | 0.4 | 3 |
| set-large (64 KiB) | 3,289 | **56.46** | 25,571 | 4.08 | **0.13** | 0.5 | 5 |
| incr-hot-key | 146,729 | 2.43 | 52,899 | 8.27 | 2.77 | 0.5 | 5 |
| hash-session | 146,264 | 0.46 | 46,459 | 1.84 | 3.15 | 0.5 | 2 |
| hash-field-ttl | 142,233 | 0.49 | 53,753 | 1.70 | 2.65 | 0.5 | 2 |
| list-queue | 74,830 | 2.36 | 29,822 | 4.88 | 2.51 | 0.5 | 5 |
| zset-leaderboard | 129,931 | 0.48 | 54,851 | 1.62 | 2.37 | 0.4 | 3 |
| geo-search | 1,221 | **49.12** | 3,191 | 17.80 | **0.38** | 0.4 | 3 |
| stream-consumer-group | 76,880 | 0.62 | 25,730 | 3.25 | 2.99 | 0.4 | 10 |
| pfadd-pfcount | 147,285 | 0.48 | 51,572 | 1.94 | 2.86 | 0.4 | 3 |
| json-get-set | 145,983 | 0.49 | 46,104 | 2.10 | 3.17 | 0.4 | 3 |
| json-numincrby | 135,117 | 0.51 | 33,955 | 2.74 | 3.98 | 0.4 | 3 |
| bf-add-exists | 141,303 | 0.48 | 46,028 | 2.03 | 3.07 | 0.4 | 3 |
| topk-add | 145,261 | 0.50 | 51,902 | 1.86 | 2.80 | 0.4 | 3 |
| ts-add-range | 144,204 | 0.46 | 48,534 | 2.14 | 2.97 | 0.4 | 3 |
| ts-mrange | 4,644 | 17.80 | 3,790 | 18.90 | 1.23 | 0.3 | 20 |
| vsim-knn | 24,442 | 5.08 | 11,690 | 6.58 | 2.09 | 0.3 | 20 |
| ft-search-text | 9,388 | 13.08 | 16,717 | 5.39 | 0.56 | 0.3 | 25 |
| ft-search-hybrid | 375 | **199.79** | 754 | 184.50 | 0.50 | 0.3 | 25 |
| ft-aggregate | 1,491 | **170.38** | 1,068 | 67.54 | 1.40 | 0.3 | 25 |
| pubsub-fanout (deliveries/s) | 955,744 | 1.02 | 170,212 | 4.51 | 5.62 | 0.4 | 10 |
| multi-exec | 138,659 | 0.52 | 47,905 | 2.03 | 2.89 | 0.4 | 5 |
| cache-eviction | 100,091 | 0.82 | 30,111 | 3.66 | 3.32 | 0.4 | 5 |
| rest-command | 31,145 | **12.95** | | | | n/a | 5 |
| rest-envelope-read | 23,977 | **19.86** | | | | n/a | 5 |
| mixed-protocol | 45,381 | 10.20 | | | | n/a | |

Also recorded: `get-set-small` allocated **3,323 bytes per operation** against a target of 256, and
the harness process RSS was 1.45 GB against Redis's 97 MB. The RSS figure includes the harness and
the in-process node, so it is not a server-only number.

**Durable mode, absolute (`m21-durable.json`, 50 connections; `m21-durable-4conn.json`, 4 connections)**

| Workload | ops/s @50 | p99 ms @50 | ops/s @4 | p99 ms @4 | Appendix B p99 target |
|---|---:|---:|---:|---:|---:|
| get-set-small | 488 | **231.94** | | | 15 |
| incr-hot-key | 143 | **1,464.43** | | | 15 |
| pipeline-16 | 511 (2 errors) | **2,219.91** | | | 15 |
| hash-session | 9,999 | 9.14 | 2,402 | 3.28 | 15 |
| hash-field-ttl | 8,283 | 10.40 | 1,918 | 3.52 | 15 |
| list-queue | 1,089 | **59.34** | | | 15 |
| zset-leaderboard | 595 | **112.18** | 570 | **15.80** | 15 |
| geo-search | 60 | **866.33** | | | 15 |
| stream-consumer-group | 841 | **63.62** | | | 15 |
| pfadd-pfcount | 317 | **545.79** | 233 | **30.16** | 15 |
| json-get-set | 8,424 | **18.52** | 2,016 | 3.77 | 15 |
| json-numincrby | 5,591 | **28.70** | 1,767 | 3.66 | 15 |
| bf-add-exists | 534 | **1,174.27** | 468 | **23.99** | 15 |
| topk-add | 1,511 | **105.68** | 1,204 | 7.06 | 15 |
| ts-add-range | 1,516 | **136.88** | 1,040 | 6.39 | 15 |
| pubsub-fanout | 900,684 | 1.12 | | | |
| multi-exec | 135 | **3,687.44** | | | 15 |
| rest-command | 501 | **234.26** | | | |
| rest-envelope-read | 3,005 | **25.47** | 862 | 7.79 | |
| mixed-protocol | 5,145 | **22.16** | | | |

Bold means outside the Appendix B target.

### R1. S1: Memory mode vs Redis (no persistence), fair setup

**Run:** 2026-12-09, `bench/results/s1-4c-8b35fa0+dirty-final-20261209T023438Z.json`. `bench/run.sh s1`: 4 cores
per server, PepperX Memory mode and Redis 8.12.1 (`save ""`, `appendonly no`, modules loaded) in containers on one
Docker network, harness on its own cores, 50 connections. Images rebuilt from the tree for the run. Warm-up 5 s,
3 runs of 15 s, median. Datasets at `--scale 0.1`. **Dev profile:** Docker Desktop on Apple silicon (arm64), not
the reference environment of section 4.3, so treat absolute numbers as indicative. Ratios are PepperX throughput
divided by Redis throughput. CPU is server CPU-seconds per million operations from cgroup accounting.

| Workload | PepperX ops/s | Redis ops/s | Ratio | PepperX p50 / p99 / p99.9 ms | Redis p50 / p99 / p99.9 ms | CPU-s per 1M ops (PX / Redis) | Memory MiB (PX / Redis) | Target |
|---|---:|---:|---:|---:|---:|---:|---:|:---:|
| get-set-small | 297,832 | 245,001 | 1.22 | 0.15 / 0.43 / 3.12 | 0.20 / 0.38 / 0.56 | 12.0 / 4.1 | 121 / 33 | met |
| set-large (64 KiB) | 97,638 | 82,716 | 1.18 | 0.33 / 3.15 / 8.03 | 0.63 / 0.91 / 1.11 | 36.4 / 12.1 | 387 / 106 | met |
| incr-hot-key | 263,586 | 263,559 | 1.00 | 0.72 / 1.44 / 1.99 | 0.75 / 1.41 / 1.67 | 14.2 / 3.8 | 206 / 34 | met |
| pipeline-16 | 1,762,679 | 2,335,454 | 0.75 | 0.35 / 5.39 / 11.7 | 0.33 / 0.61 / 0.82 | 2.2 / 0.4 | 280 / 34 | p99 missed |
| hash-session | 306,726 | 239,821 | 1.28 | 0.14 / 0.53 / 1.33 | 0.20 / 0.38 / 0.55 | 12.2 / 4.2 | 207 / 34 | met |
| hash-field-ttl | 301,396 | 234,632 | 1.28 | 0.14 / 0.45 / 2.71 | 0.21 / 0.38 / 0.53 | 12.5 / 4.3 | 219 / 38 | met |
| list-queue | 135,621 | 116,330 | 1.17 | 0.25 / 1.37 / 2.66 | 0.22 / 1.52 / 1.97 | 26.7 / 8.5 | 203 / 37 | met |
| zset-leaderboard | 218,741 | 237,532 | 0.92 | 0.22 / 0.51 / 2.05 | 0.20 / 0.38 / 0.52 | 17.5 / 4.2 | 312 / 38 | met |
| geo-search | 47,616 | 61,076 | 0.78 | 1.00 / 1.63 / 2.53 | 0.77 / 1.42 / 1.57 | 67.5 / 16.4 | 232 / 39 | met |
| stream-consumer-group | 121,947 | 106,975 | 1.14 | 0.22 / 0.90 / 1.75 | 0.22 / 0.67 / 0.86 | 30.9 / 9.3 | 520 / 46 | met |
| pfadd-pfcount | 235,339 | 213,358 | 1.10 | 0.15 / 1.90 / 3.96 | 0.23 / 0.41 / 0.55 | 16.0 / 4.7 | 264 / 41 | met |
| json-get-set | 265,530 | 212,993 | 1.25 | 0.16 / 0.52 / 3.12 | 0.23 / 0.42 / 0.57 | 13.9 / 4.7 | 225 / 38 | met |
| json-numincrby | 251,836 | 208,598 | 1.21 | 0.17 / 0.58 / 3.31 | 0.23 / 0.43 / 0.59 | 14.5 / 4.8 | 237 / 39 | met |
| bf-add-exists | 250,919 | 223,301 | 1.12 | 0.15 / 0.86 / 1.57 | 0.22 / 0.43 / 0.60 | 13.5 / 4.5 | 225 / 60 | met |
| topk-add | 260,369 | 235,742 | 1.10 | 0.17 / 0.57 / 1.20 | 0.21 / 0.40 / 0.55 | 13.3 / 4.2 | 225 / 38 | met |
| ts-add-range | 237,217 | 175,636 | 1.35 | 0.16 / 1.68 / 3.96 | 0.27 / 0.52 / 0.66 | 15.6 / 5.7 | 330 / 53 | met |
| ts-mrange | 71,814 | 45,311 | 1.58 | 0.62 / 1.72 / 2.20 | 1.07 / 1.94 / 2.18 | 51.3 / 22.2 | 268 / 42 | met |
| vsim-knn | 17,469 | 12,372 | 1.41 | 2.77 / 3.92 / 6.26 | 3.88 / 8.27 / 10.1 | 222 / 249 | 229 / 62 | met |
| ft-search-text | 9,656 | 40,141 | 0.24 | 4.93 / 12.6 / 19.9 | 1.09 / 3.25 / 4.55 | 403 / 64 | 721 / 134 | ratio missed |
| ft-search-hybrid | 4,205 | 7,579 | 0.55 | 12.1 / 17.1 / 24.2 | 5.78 / 19.5 / 27.9 | 942 / 508 | 825 / 144 | met |
| ft-aggregate | 1,643 | 2,418 | 0.68 | 3.62 / 138 / 161 | 19.7 / 29.9 / 34.3 | 1,649 / 520 | 1,273 / 140 | p99 missed |
| pubsub-fanout | 1,196,244 | 1,090,235 | 1.10 | 0.23 / 0.80 / 2.66 | 0.53 / 0.85 / 1.27 | 2.2 / 0.9 | 932 / 135 | met |
| multi-exec | 230,832 | 219,774 | 1.05 | 0.20 / 0.78 / 4.69 | 0.22 / 0.41 / 0.57 | 16.6 / 4.5 | 831 / 72 | met |
| cache-eviction | 156,678 | 148,421 | 1.06 | 0.26 / 0.84 / 13.6 | 0.35 / 0.67 / 0.94 | 23.9 / 6.7 | 466 / 135 | hit rate 52.5% vs 49.2% |
| rate-limit-window | 534,851 | 464,854 | 1.15 | 0.15 / 1.49 / 3.15 | 0.21 / 0.40 / 0.55 | 6.9 / 2.1 | 200 / 79 | met |
| cache-aside-realistic | 298,693 | 231,219 | 1.29 | 0.14 / 0.47 / 2.97 | 0.21 / 0.40 / 0.55 | 12.4 / 4.3 | 310 / 91 | met |
| value-size-1k | 308,165 | 240,592 | 1.28 | 0.13 / 0.60 / 5.13 | 0.20 / 0.37 / 0.52 | 12.2 / 4.2 | 176 / 76 | met |
| value-size-16k | 235,393 | 175,736 | 1.34 | 0.19 / 0.69 / 4.16 | 0.28 / 0.50 / 0.66 | 16.0 / 5.7 | 203 / 78 | met |
| value-size-256k | 38,466 | 27,221 | 1.41 | 0.92 / 5.96 / 11.8 | 1.82 / 3.18 / 3.59 | 93.1 / 36.9 | 591 / 164 | met |
| value-size-1m | 4,698 | 8,389 | 0.56 | 9.23 / 38.3 / 55.9 | 5.84 / 10.9 / 21.9 | 651 / 120 | 1,091 / 418 | p99 missed |
| rest-command | 91,850 | n/a | n/a | 0.31 / 4.12 / 7.42 | n/a | 41.8 / n/a | 296 / n/a | met |
| rest-envelope-read | 69,548 | n/a | n/a | 0.39 / 4.25 / 7.20 | n/a | 56.8 / n/a | 205 / n/a | met |
| mixed-protocol | 125,382 | n/a | n/a | 0.22 / 3.55 / 6.20 | n/a | 31.0 / n/a | 275 / n/a | recorded |

**How the gaps moved during this round** (same stack, ratio of Redis throughput):

| Workload | Before the listener change | Fast survey (new listener) | Final | What changed |
|---|---:|---:|---:|---|
| get-set-small | 0.61 | 1.28 | 1.22 | In-repo RESP parser and listener; one flush per read |
| set-large | 0.007 | 1.18 | 1.18 | Parser no longer quadratic in value size |
| pipeline-16 | 0.09 | 0.73 | 0.75 | Same, plus inline drain |
| geo-search | n/a | 0.18 | 0.78 | Exact rejection bounds, deferred exact distances, in-place skip-list scan |
| ft-search-text | n/a | 0.12 | 0.24 | No per-hit allocations, hash map for document lookups |
| ft-search-hybrid | n/a | 0.23 | 0.55 | Same |
| value-size-256k | n/a | 0.42 | 1.41 | Large replies sent from stored bytes; LOH threshold 1 MiB |

**PF3 local A/B, 2026-12-09 (development machine, not the reference environment).** `value-size-1m` only,
the bench stack's layout started by hand (PepperX on cpus 0-3, Redis 8.12.1 without persistence on 4-7, the
harness on 12-17, 50 connections, 5 s warmup, 20 s measured), each run on fresh servers, the variants interleaved
(A, B, C three times). Server GC counters from `dotnet-counters` over the whole PepperX run. Other agents were
using the machine at the same time, so single runs moved by up to 30%; medians below, with the range.

| Variant | PepperX/s | Ratio | p99 ms | Allocated per op | gen0 / gen2 per run | GC pause per run |
|---|---:|---:|---:|---:|---:|---:|
| A: before PF3 | 3,421 (3,253 to 4,097) | 0.58 (0.57 to 0.62) | 51.6 (39.5 to 54.8) | 2.01 MB | 359 / 945 | 4.1 s |
| B: PF3.1, reader into final arrays | 3,777 (3,346 to 4,686) | 0.58 (0.56 to 0.74) | 47.2 (39.5 to 50.6) | 1.52 MB | 161 / 886 | 4.7 s |
| C: PF3.1 and PF3.2, strings stored as received | 11,378 (10,591 to 12,287) | 1.91 (1.57 to 2.13) | 19.5 (17.1 to 20.1) | 0.50 MB | 10 / 617 | 1.4 s |

B removed the copy out of the receive buffer and the copy in the string parser, but the engine still copied every
value into 64 KiB segments and `GET` built a new 1 MiB array from them, so throughput stayed within the noise.
C stores the received array and replies from it: one allocation per `SET`, none per `GET`. Pooling was not
adopted: a pooled value could only return to the pool when no reader, queued reply, or transaction held it, which
the engine does not track. A and C also ran `get-set-small`, `set-large`, `value-size-16k`, and `value-size-256k`
(2 to 5 rounds): no change beyond the noise on the first three (ratios 1.23 and 1.15, 1.00 and 1.02, 1.32 and
1.27), and `value-size-256k` rose from 1.24 to 1.83. Runs: `bench/results/pf3-local-*.json`.

**Docker s1 after the Warden merges and the memory cuts, 2026-12-10** (development machine, Docker Desktop, 4 cores
for each server, scale 0.1 unless noted; not the reference environment). Runs:
`bench/results/s1-4c-e121278-all-merged-*.json`, `s1-4c-ed0f1fc-pf-mem-*.json`, `s1-4c-ed0f1fc-pf-mem-full-*.json`,
and `s1-4c-ed0f1fc-loh110-*.json`.

| Workload | PepperX/s | Redis/s | Ratio | PepperX p50 / p99 / p99.9 ms | Redis p50 / p99 / p99.9 ms | Verdict |
|---|---|---|---|---|---|---|
| get-set-small | 284,724 | 229,716 | 1.24 | 0.15 / 0.48 / 6.02 | 0.21 / 0.45 / 1.31 | met |
| incr-hot-key | 254,660 | 251,422 | 1.01 | 0.74 / 1.68 / 2.18 | 0.77 / 1.52 / 2.91 | met |
| get-hot-key | 310,014 | 235,052 | 1.32 | 0.14 / 0.47 / 1.27 | 0.20 / 0.41 / 0.74 | recorded |
| geo-search | 91,379 | 55,468 | 1.65 | 0.51 / 1.42 / 6.20 | 0.84 / 1.65 / 2.46 | met |
| ft-search-text | 57,459 | 39,364 | 1.46 | 0.76 / 3.73 / 11.3 | 1.09 / 3.55 / 5.34 | met |
| ft-search-hybrid | 17,521 | 7,518 | 2.33 | 2.53 / 10.7 / 22.2 | 5.90 / 19.9 / 28.1 | met |
| ft-aggregate | 5,638 | 2,654 | 2.12 | 8.70 / 15.2 / 18.3 | 18.0 / 27.3 / 37.5 | met |
| value-size-1m (LOH threshold 1.0625 MiB) | 16,509 | 8,620 | 1.92 | 2.12 / 14.2 / 26.8 | 5.61 / 10.0 / 25.0 | met |
| ft-search-text, scale 1 | 40,933 | 17,721 | 2.31 | 1.08 / 5.13 / 14.6 | 2.03 / 11.8 / 19.9 | met |
| ft-aggregate, scale 1 | 3,963 | 1,399 | 2.83 | 10.1 / 33.0 / 48.2 | 34.0 / 51.1 / 61.8 | p99 missed (Redis 51.1) |

The first four rows are from the `all-merged` run, before the memory cuts. At scale 1 (1M search documents),
PepperX ran out of memory under its 6 GiB limit before the memory cuts (compact per-document search entries,
no empty per-key maps, hash values indexed without copies); it now runs, at about 3.8x Redis's memory in a local
measurement. With the LOH threshold at 1 MiB, `value-size-1m` was 1.55x with p99 42.3 ms; at 1.0625 MiB a 1 MiB
value and its array header are gen0 allocations, which removed most gen2 collections in that workload. The
threshold is now 1.0625 MiB in `PepperX.Server.csproj`.

**PF5 hot keys, Docker s1, 2026-12-10** (`bench/results/s1-4c-d2db4dd-pf5-hotkey-*.json`). INCR on one key now runs
its queued critical sections on the lock holder's thread (flat combining), and the keyspace and analytics counters are
striped per processor:

| Workload | PepperX/s | Redis/s | Ratio | PepperX p50 / p99 / p99.9 ms | Redis p50 / p99 / p99.9 ms | Verdict |
|---|---|---|---|---|---|---|
| get-set-small | 297,539 | 234,227 | 1.27 | 0.15 / 0.44 / 1.26 | 0.21 / 0.39 / 0.53 | met |
| incr-hot-key | 303,043 | 247,680 | 1.22 | 0.60 / 1.82 / 3.12 | 0.79 / 1.56 / 2.12 | met |
| get-hot-key | 322,324 | 237,645 | 1.36 | 0.14 / 0.41 / 1.04 | 0.21 / 0.39 / 0.54 | recorded |

`incr-hot-key` went from 1.01x to 1.22x and `get-hot-key` from 1.32x to 1.36x; `get-set-small` held at 1.27x, which
also serves as the P4.2 check that the shared RESP parser costs the hot path nothing.

The fast survey's module workloads (JSON, Bloom, Top-K, TimeSeries, Search) first ran against a Redis without
its modules, which answered every module command with an error; those rows were discarded and re-run once
`bench/compose.yaml` started Redis through its entrypoint.

### R2. S2: Memory mode vs Redis with io-threads

*Not yet run.* Same layout as R1.

### R3. S3 and S4: Durable mode vs Redis AOF (everysec and always)

*Out of scope for this round* (decision of 2026-12-08). The table stays for a later round.

| Workload | PepperX Durable ops/s | p50 / p99 ms | Redis AOF everysec ops/s | p50 / p99 ms | Redis AOF always ops/s | p50 / p99 ms | Ratio vs `always` |
|---|---:|---:|---:|---:|---:|---:|---:|
| | | | | | | | |

### R4. S5 and S6: HA and scale-out

*Out of scope for this round* (Durable mode).

| Nodes | PepperX ops/s (`hash-session`) | p99 ms | Redis primary+replica ops/s | Redis Cluster (3 shards) ops/s | PostgreSQL CPU % |
|---:|---:|---:|---:|---:|---:|
| 1 | | | | | |
| 2 | | | | | |
| 4 | | | | | |

| Failover test | PepperX | Redis + Sentinel |
|---|---|---|
| Time to error-free throughput | | |
| Failed requests | | |
| Acknowledged writes lost | | |
| Rolling restart: failed requests | | |

### R5. Sweeps, open loop, soak, efficiency

*Not yet run.* Charts (throughput against p99 per workload, latency CDFs at fixed rates, soak time
series) go in `results/charts/`, linked from here.

| Metric | PepperX Memory | Redis | PepperX Durable | Redis AOF always |
|---|---:|---:|---:|---:|
| Bytes per key (10M x 100 B) | | | | |
| RSS after `large-dataset` | | | | |
| Restart to first request, 10M keys | n/a | n/a | | |
| Soak: p99 drift over 60 min | | | | |
| Soak: longest stall | | | | |

### R6. PepperX-only scenarios (S7 to S10)

*Not yet run.*

| Scenario | PepperX ops/s | p50 / p99 ms | Baseline | Baseline ops/s | Baseline p50 / p99 ms |
|---|---:|---:|---|---:|---:|
| S7 REST command | | | API service + Redis | | |
| S8 S3 GET 4 KiB / 1 MiB | | | MinIO | | |
| S9 mixed-protocol | | | API service + Redis | | |
| S10 MCP tool call | | | n/a | | |

---

## Analysis

Based on R1 (S1, 4 cores per server, dev profile). The earlier preliminary analysis of the M21 numbers is
superseded: those ratios measured Docker Desktop's network path and an x86-64 emulator (section 4.1).

### A1. Throughput: PepperX matches or beats Redis on 23 of 30 head-to-head workloads

On the fair stack PepperX is at or above Redis on strings, hashes, lists, streams, HyperLogLog, JSON, Bloom,
Top-K, TimeSeries, vector sets, pub/sub, transactions, rate limiting, cache-aside, and values up to 256 KiB.
Typical ratios are 1.1x to 1.3x. Sorted sets (0.92) and geo search (0.78) are close; pipelining (0.75), the
Query Engine (0.24 to 0.68), and 1 MiB values (0.56) are behind. This answers the A5
decision rule: the small-op ratio is well above 0.6 with p99 inside target, so **Memory mode meets its design
goal on throughput**.

The first S1 run (before this round's fixes) put `get-set-small` at 0.61, `pipeline-16` at 0.09, and
`set-large` at 0.007. Profiling showed the RESP parsing layer (RedisRespServer 0.3.0) cost grew quadratically with
value size and pipeline depth. Replacing it with an in-repo byte-level parser and listener moved every one of
these workloads above Redis or to 0.75. The changes RedisRespServer needs so PepperX can return to the package
are logged in `~/Code/RedisRespServer/REDIS_RESP_SERVER_IMPROVEMENTS.md`.

### A2. Efficiency: PepperX wins by using more cores, at about 3x the CPU per operation

Redis does its work on one core. PepperX spreads it over all four, and spends **about 3x the CPU per operation**
(12 CPU-s per million `GET`/`SET` against 4.1). It uses **3x to 12x the memory** (120 to 1,300 MiB of cgroup
memory against 30 to 420 MiB). Its **p99.9 is 1.5 to 3 ms** on simple commands against Redis's 0.5 ms.

So on equal cores PepperX gives more throughput, but per core it gives about a third of Redis's. On 1 or 2 cores
the ratio will be well below 1 (the core sweep, section 7.3, has not been run yet). Where the bottleneck is the
CPU budget, not one node's throughput, this is the gap that matters most. Its likely sources, from the profiles
taken this round:

- Per-command async state machines and task scheduling on the thread pool (idle-worker spinning shows up as
  CPU in the traces).
- Allocation per command, and the Server GC's per-core heaps (also the main source of the memory footprint).
- Per-command analytics and statistics bookkeeping (not yet measured in isolation; `BENCH_PX_ANALYTICS=false`
  is wired up for it).

### A3. Remaining gaps

| Gap | Evidence (R1) | Cause, as far as profiled | Status |
|---|---|---|---|
| **G-P1 Very large values** | 1 MiB values 0.56x, p99 38 ms | Each 1 MiB value is a large-object-heap allocation, plus a copy from the receive buffer; gen2 collections. 256 KiB went from 0.42x to 1.41x by moving the LOH threshold to 1 MiB, so the same idea needs pooled or segmented storage above it. Fixed in PF3 (local A/B below): the request reader receives each value straight into its final array, `SET` stores that array, and `GET` replies from it; 2 MB allocated per operation fell to 0.5 MB and gen0 collections from about 360 to 10 per run | Fixed: with the LOH threshold at 1.0625 MiB, Docker s1 (2026-12-10) 1.92x, p99 14.2 ms; confirm on the reference environment (PF0) |
| **G-P2 CPU per operation** | 3x Redis on every workload (A2) | See A2 | Open, largest |
| **G-P3 Pipelined tail** | `pipeline-16` 0.75x, p99 5.4 ms against 0.6 ms | Not yet profiled. Likely GC pauses under burst and thread-pool scheduling; replies are already flushed once per read | Open |
| **G-P4 Geo search** | 0.78x, p99 1.6 ms, target met | Fixed this round: 786 to 192 us per query at 100k points. Remaining: every query on one key is serialized by its exclusive stripe lock | Target met |
| **G-P5 Full-text search** | `ft-search-text` 0.24x, 6x the CPU per query | Each term's postings are a sorted tree; evaluating a term allocates a result object per match and inserts it in another sorted tree, then every match is scored and sorted to return 10 | Open |
| **G-P5 Aggregation tail** | `ft-aggregate` p50 3.6 ms (Redis 19.7) but p99 138 ms | Loading 1,000 documents copies every field and locks every key; the allocations drive GC, and long commands run inline on the read loop make others wait | Open |
| **G-P6 REST latency** | `rest-command` p99 4.1 ms, target met | | Target met |
| **Eviction accounting** | `cache-eviction` hit rate 52.5% vs 49.2% at the same 64 MiB limit | PepperX counts less overhead per key than Redis, so it keeps more keys under the same `maxmemory` | Document, or align the accounting |

### A4. Findings that were not about PepperX's speed

- **Module-less reference.** Starting `redis-server` directly skips the image's module loading, and every
  JSON, Search, TimeSeries, and Bloom command fails fast. Those failures looked like throughput. The harness now
  refuses a reference without its modules.
- **Geo parity bug.** With `COUNT` smaller than the number of matches, Redis sorts with its partial quicksort
  (`pqsort.c`), which does not keep equal distances in found order. PepperX used a stable sort and returned ties
  in a different order. The sort is now a step-for-step port (test T-GEO-41).
- **Flaky parity test.** `COMMAND INFO` subcommand order depends on Redis's per-process hash seed; T-SRVC-02 now
  compares subcommands in a fixed order.
- **Alpine is not glibc.** The server image uses musl, so PepperX computes geo distances with its slow
  bit-exact series there. The fix above made that path cheap rather than changing the image.

### A5. What to read from these results

| Question | Answer |
|---|---|
| Can PepperX Memory mode replace Redis for throughput on 4 cores? | Yes for almost every workload measured, by 10% to 30% |
| Is it as efficient? | No: about 3x the CPU and 3x to 12x the memory. This is the gap to close next |
| Where should it not be used yet? | Full-text search at high query rates (0.24x), 1 MiB values (0.56x), and latency-sensitive deep pipelines (p99 5 ms) |
| Are the numbers publishable? | Not yet: they come from the dev profile. Re-run on the reference environment (section 4.3), with the core sweep, before any external claim |

---

## Plan to resolve and close gaps

Status as of 2026-12-09. Done items stay listed with what was done; open items are ordered by priority.

Open items in this plan moved to `WARDEN_PLAN.md`, Phase 8 (items PF0 to PF17), on 2026-12-09. Progress is tracked
there; the tables below are kept as the record of what was done in this round and how each item was framed.

### Phase 0: A fair baseline (prerequisite for everything else)

| ID | Item | Status |
|---|---|---|
| P0-1 | Harness changes in section 9.1 | **Done.** External targets, `--rate`, median, cgroup CPU and memory, environment capture, Redis profiles (including a module check), unknown arguments rejected |
| P0-2 | `bench/` folder | **Done.** `bench/compose.yaml`, `bench/run.sh` (S1 to S4 profiles, cpusets per server), `bench/memtier.sh` |
| P0-3 | Provision the reference environment (section 4.3) and check the network baseline | Open. R1 is a dev-profile run on Docker Desktop |
| P0-4 | Run S1 and fill R1; rewrite Analysis | **Done** for S1. S2 open. S3 and S4 out of scope this round |
| P0-5 | Correct any published "faster than Redis" claims based on R0 | Open: check README, DOCKERHUB_README, and docs against R1 once it is re-run on the reference environment |
| P0-6 | memtier cross-check (rule 5) | Open: `bench/memtier.sh` is written but has not been run |

### Phase 1: Memory-mode hot path

| ID | Gap | Approach | Status / exit criterion |
|---|---|---|---|
| P1-0 | RESP layer | Replace RedisRespServer 0.3.0's parsing with a byte-level incremental parser and listener; run a read's commands inline with one flush | **Done** (A1). Upstream the changes: `~/Code/RedisRespServer/REDIS_RESP_SERVER_IMPROVEMENTS.md` |
| P1-1 | G-P2 CPU per operation (largest gap) | CPU and allocation profile of `get-set-small` on Linux (`perf` plus `dotnet-trace` GC allocation sampling). Measure analytics cost (`BENCH_PX_ANALYTICS=false`). Avoid `Task` and closure allocations on synchronous command paths, cache common reply frames, and measure thread-pool spinning (`DOTNET_ThreadPool_UnfairSemaphoreSpinLimit`) | CPU per op within 2x of Redis; core sweep (section 7.3) run at 1, 2, 4, 8 cores |
| P1-2 | G-P3 pipelined tail | One flush per read is done. Next: GC latency mode and gen0 budget (`GCgen0size`), allocation per pipelined command | `pipeline-16` p99 under 3 ms |
| P1-3 | G-P1 large values | **Done for up to 256 KiB:** bulk replies of 64 KiB and more are sent from the stored bytes; LOH threshold 1 MiB (`PepperX.Server.csproj`). Next for 1 MiB and over: parse bulk strings straight into the final array, allocate uninitialized, and consider pooled or segmented value storage. **Done for 1 MiB (PF3, local A/B):** the reader allocates each bulk string once, uninitialized, and receives the rest of it from the socket into it; string values take the argument without a copy; the Memory engine stores a string as the array it was given instead of copying it into 64 KiB segments | `value-size-1m` ≥ 0.8 of Redis, p99 under 25 ms |
| P1-4 | Memory footprint | DATAS off raised `value-size-256k` (before the LOH change) but tripled memory; evaluate `GCHeapHardLimit` or `GCConserveMemory` to bound it, and per-key overhead | Memory within 3x of Redis on `get-set-small` |
| P1-5 | Shared read locks | Read-only commands take a key's stripe exclusively, so reads of one hot key use one core. Classify the ~115 lock call sites into read and write, with reads still updating LRU/LFU access data safely | Hot-key read workloads scale with cores |

Tried and rejected this round: spinning briefly on a contended stripe before an async wait (`incr-hot-key` went
from 0.97x to 0.86x); a hash-backed result map for search evaluation (no gain).

### Phase 2: Data-type and search gaps

| ID | Gap | Approach | Status / exit criterion |
|---|---|---|---|
| P2-1 | G-P4 geo | **Done:** exact trigonometry-free rejection bounds, `cos(centre)` once per query, platform-math estimates made exact only where a comparison or the reply needs it (off glibc), in-place skip-list scan, Redis's `pqsort` ported for tie order | 0.18x to 0.78x; target met |
| P2-2 | G-P5 `ft-search-text` | Per-hit allocations cut and document lookups hashed (0.12x to 0.24x). Next: store postings as sorted arrays rather than trees, evaluate a single term without building a result tree, keep only the top `LIMIT` hits instead of sorting all | Ratio ≥ 0.6 |
| P2-3 | G-P5 `ft-aggregate` tail | Load only the fields the pipeline references (GROUPBY, LOAD, APPLY, FILTER, SORTBY), not every field; lock stripes cheaply (done: array sort instead of a tree set); consider yielding long commands off the read loop | p99 under 25 ms |
| P2-4 | G-P5 `ft-search-hybrid` | 0.23x to 0.55x this round, target met. Next: push the pre-filter into the KNN scan | Ratio ≥ 0.6 |
| P2-5 | G-P6 REST latency | Target met (p99 4.1 ms). Keep under watch | `rest-command` p99 under 5 ms |
| P2-6 | Eviction accounting | Align per-key overhead with Redis's, or document the difference | Hit rate within 3 points of Redis at the same limit |

### Phase 3: Durable mode

*Deferred: out of scope for this round (2026-12-08).*

| ID | Gap | Approach | Exit criterion |
|---|---|---|---|
| P3-1 | String write path (A3.1) | Trace a `SET` end to end and attribute time to file create, fsync, checksum, PostgreSQL transaction, and invalidation. Candidates: an inline-small-value threshold (values under N KiB stored in PostgreSQL, not as an extent), group commit for extent fsyncs, preallocated extent files | `get-set-small` p99 under 15 ms at 50 connections and ≥ 0.5x of Redis `appendfsync always` throughput |
| P3-2 | Hot-key contention (A3.2) | Make `INCR` and similar a single `UPDATE ... RETURNING` statement with no read-then-write round trip. Keep `MULTI`/`EXEC` in one transaction with one round trip per batch | `incr-hot-key` and `multi-exec` p99 under 15 ms at 50 connections, exact results unchanged |
| P3-3 | Concurrency collapse on blob-style structures (A3.3) | Check PostgreSQL pool size and wait times during the run. Move Bloom, HLL, and Top-K to member-level or page-level storage, or batch per-key updates in memory with a short write-behind window that still meets the durability contract | `bf-add-exists`, `pfadd-pfcount`, `zset-leaderboard` p99 under 15 ms at 50 connections |
| P3-4 | Scale-out (S5, S6) | Measure throughput by node count and PostgreSQL CPU. If PostgreSQL saturates first, document the ceiling and evaluate read replicas for read-heavy paths | A scaling curve published, with the bottleneck named |
| P3-5 | Failover (section 7.6) | Run the failover tests, fix any lost acknowledged writes or stuck clients found | Zero acknowledged writes lost, recovery time published |

### Phase 4: Capability gaps (decide, then build or document)

| ID | Gap | Decision needed | Notes |
|---|---|---|---|
| G-C1 | Lua scripting and functions | Build (a restricted `EVAL` with a sandboxed interpreter) or document as permanent | Common in rate limiters and atomic multi-key logic. The most frequent reason people cannot switch |
| G-C2 | Persistence for Memory mode (RDB snapshots or AOF) | Build snapshot-on-interval, or keep "use Durable mode" | Closes the gap with a single durable Redis node at Memory-mode speed |
| G-C3 | Redis Cluster protocol | Probably not: Durable mode's multi-node design is the answer | Some clients default to cluster mode, so document the client settings |
| G-C4 | `WAIT`, replication | Not applicable to the shared-storage design | Document why |

### Phase 5: Keep it closed

| ID | Item | Exit criterion |
|---|---|---|
| P5-1 | Nightly CI benchmark (section 9.3) on a fixed runner | Running, with alerts on a > 10% regression |
| P5-2 | Results published per release in `docs/PERFORMANCE.md`, from this document's Results section | Present for v0.3.0 |
| P5-3 | Re-run the full matrix before each minor release | Part of the release checklist |

### Sequencing

```
Phase 0 (baseline) ──► Phase 1 (Memory hot path) ──► Phase 2 (types, search, REST)
        │
        └────────────► Phase 3 (Durable) ──────────► Phase 5 (CI, publishing)
Phase 4 decisions can happen at any time, and Phase 0 results inform them.
```

Phase 0 blocks everything: the priorities in Phases 1 to 3 may change once fair numbers exist.
