# PepperX vs Redis: Performance and Capability Comparison

**Status:** Draft plan, 2026-12-08. The test plan is complete, but the fair re-baseline it describes has
not been run yet. The [Results](#results) section holds the earlier M21 numbers, which come with an
important caveat, and empty tables for the new runs.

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

### 9.2 Running a scenario (target shape)

```bash
# Server host: one compose file per scenario, each server in its own cpuset
docker compose -f bench/compose.s1.yaml up -d      # pepperx-memory + redis-nopersist

# Load host: parity gate first, then the harness, then memtier as a cross-check
tests/RedisClientTest.sh -h $SERVER -p 6381
dotnet run -c Release --project src/Test.Performance -- \
  --mode memory --resp $SERVER:6381 --rest http://$SERVER:8000 \
  --compare-redis $SERVER:6391 --redis-profile nopersist \
  --connections 50 --warmup 10 --duration 30 --runs 5 --pick median \
  --results results/s1-4core-$(git rev-parse --short HEAD).json

docker run --rm --network host redislabs/memtier_benchmark \
  -s $SERVER -p 6381 --ratio 1:9 --key-pattern G:G --key-maximum 1000000 \
  --data-size-range 100-4096 -c 10 -t 5 --test-time 30 --hdr-file-prefix px-s1
```

The `bench/` folder (compose files per scenario, Redis config profiles, and a `run-all.sh` driver)
is part of the plan in Phase 0.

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

*Not yet run.* One table per core count (1, 2, 4, 8).

| Workload | PepperX ops/s (median, min to max) | PepperX p50 / p99 / p99.9 ms | Redis ops/s | Redis p50 / p99 / p99.9 ms | Ratio | CPU-s per 1M ops (PX / Redis) | Target met |
|---|---:|---:|---:|---:|---:|---:|:---:|
| get-set-small | | | | | | | |
| ... | | | | | | | |

### R2. S2: Memory mode vs Redis with io-threads

*Not yet run.* Same layout as R1.

### R3. S3 and S4: Durable mode vs Redis AOF (everysec and always)

*Not yet run.*

| Workload | PepperX Durable ops/s | p50 / p99 ms | Redis AOF everysec ops/s | p50 / p99 ms | Redis AOF always ops/s | p50 / p99 ms | Ratio vs `always` |
|---|---:|---:|---:|---:|---:|---:|---:|
| | | | | | | | |

### R4. S5 and S6: HA and scale-out

*Not yet run.*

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

This section is preliminary and based on R0 only. It is rewritten once R1 to R6 exist.

### A1. The headline ratios are a measurement artifact until proven otherwise

Every small-op Memory workload lands at 2.4x to 4x Redis, with Redis stuck near 46k to 55k ops/s and
p50 near 0.9 ms no matter which command runs. When a server's throughput does not depend on the
command, the bottleneck is outside the server. Here it is almost certainly the Docker Desktop network
path. On a fair Linux setup, Redis 8 with 50 connections and no pipelining typically reaches several
hundred thousand ops/s on one core. **Expect PepperX's real ratio for small commands to land
somewhere around the 0.6 Appendix B target, possibly below it.** S1 decides this, and nothing should
claim "faster than Redis" until it is run.

### A2. Gaps that show up even with the setup favouring PepperX

These are the real problems, because they appear even though the setup favoured PepperX:

| Gap | Evidence | Likely area (hypothesis, to be confirmed by profiling) |
|---|---|---|
| **G-P1 Large values** | `set-large` at 0.13 of Redis, p99 56 ms | Copies of the payload through the RESP parser and the store, large-object-heap allocations, Gen2 GCs. The value-size sweep will show where the cliff starts |
| **G-P2 Allocation per operation** | 3,323 B/op vs a 256 B target | Per-command allocations in parsing, dispatch, and reply building. Affects every workload and drives GC pauses and the p99.9 tail |
| **G-P3 Pipelined tail latency** | `pipeline-16` p99 7 ms vs 3 ms target, while Redis is at 2.2 ms | Per-connection reply batching or flush strategy, and GC pauses under burst |
| **G-P4 Geo search** | 0.34 to 0.38 of Redis, p99 49 to 58 ms vs 3 ms target | Search scans more candidates than geohash-cell lookups would, or sorts the full result before applying `COUNT` |
| **G-P5 Query Engine** | `ft-search-text` 0.51 to 0.56, `ft-search-hybrid` 0.07 then 0.50 after fixes, p99 170 to 200 ms on hybrid and aggregate vs 25 ms target | Hybrid vector + filter planning, and aggregation over unsorted fields. The ratio met the target after the M21 fixes, but latency did not |
| **G-P6 REST latency** | `rest-command` p99 13 ms, `rest-envelope-read` p99 20 ms vs 5 ms target | HTTP and JSON serialization overhead in the REST path, beyond the data-type work itself. This weakens the U13 story |

### A3. Durable mode misses its own absolute targets on most workloads

Durable is not meant to match Redis on throughput, but Appendix B sets absolute targets (p50 under
3 ms, p99 under 15 ms for single-key commands). At 50 connections, only `hash-session`,
`hash-field-ttl`, and `pubsub-fanout` meet them. Three patterns stand out:

1. **Strings are much slower than hashes.** `get-set-small` runs at 488 ops/s while `hash-session`
   runs at 9,999 ops/s, on the same node. A string write creates and atomically repoints an extent
   file. A hash write is a row in a PostgreSQL member table. The extent path (file create, fsync,
   checksum, repoint transaction, cache invalidation) is the likely cost, and it is the path U1, the
   biggest use case, depends on.
2. **Contention collapses.** `incr-hot-key` (143 ops/s, p99 1.5 s) and `multi-exec` (135 ops/s, p99
   3.7 s) show row-lock serialization on hot keys. This is expected to some degree, but its size
   suggests each operation holds the lock across more than one round trip.
3. **Structures stored as a single blob degrade with concurrency.** `bf-add-exists`, `pfadd-pfcount`,
   and `zset-leaderboard` are fine at 4 connections (p99 7 to 30 ms) but collapse at 50 (p99 110 ms to
   1.2 s). That pattern points to read-modify-write of a whole structure under a per-key lock, or to
   connection-pool exhaustion against PostgreSQL. The pool size during these runs needs to be checked.

The fair comparison for Durable mode is S4 (Redis with `appendfsync always`). Redis with fsync on
every write usually drops to a few thousand writes per second on NVMe, which puts Durable's hash and
JSON numbers in a credible range and makes its string and contention numbers the clear gaps.

### A4. Where PepperX should be ahead, and must show it

- **Pub/sub fan-out** looked strong (5.6x), but A1 applies here too. Re-measure under S1.
- **Multi-core scaling:** Redis's main thread caps per-node throughput. At 8 cores, PepperX may beat
  Redis without io-threads on per-node throughput while losing per core. Report both honestly.
- **Durable HA:** zero lost acknowledged writes on failover, no resharding to add nodes, and recovery
  from extent files. These are PepperX's strongest differentiators and have no numbers yet (S5).
- **Multi-protocol:** if REST access is cheaper than "API service + Redis" (S7), that is a real
  architectural saving, even with the REST latency gap in G-P6.

### A5. What to read from the fair results (decision rules)

| Outcome of S1 at 4 cores | Meaning | Action |
|---|---|---|
| Small-op ratio ≥ 0.6 and p99 within target | Memory mode meets its design goal | Publish. Focus on G-P1, G-P4, G-P5 |
| 0.4 to 0.6 | Below target, within reach | Phase 2 work on allocation and dispatch (G-P2) is the priority |
| Below 0.4 | Structural problem in the RESP path | Profile before anything else. Reconsider the connection and dispatch model |

---

## Plan to resolve and close gaps

### Phase 0: A fair baseline (prerequisite for everything else)

| ID | Item | Exit criterion |
|---|---|---|
| P0-1 | Harness changes in section 9.1 (external Memory target, open loop, median, CPU accounting, environment capture, Redis profiles) | A run against a containerized Memory node and Redis produces JSON with environment and CPU data |
| P0-2 | `bench/` folder: compose file per scenario with cpusets, Redis config profiles, `run-all.sh` | `run-all.sh s1` runs from a clean Linux host with one command |
| P0-3 | Provision the reference environment (section 4.3) and check the network baseline | `iperf3` and a Redis-only `memtier` run recorded |
| P0-4 | Run S1 to S4 and fill R1 to R3. Rewrite the Analysis section | Ratios from the fair setup replace R0 in every external document |
| P0-5 | Correct any published "faster than Redis" claims based on R0 | README, DOCKERHUB_README, and CHANGELOG checked |

### Phase 1: Memory-mode hot path

| ID | Gap | Approach | Exit criterion |
|---|---|---|---|
| P1-1 | G-P2 allocation | Allocation profile of `get-set-small` (`dotnet-trace` with GC allocation sampling). Pool the request and reply buffers, parse RESP over `ReadOnlySequence<byte>` without materializing strings, cache common reply frames, avoid per-command closures and `Task` allocations on synchronous paths | ≤ 256 B/op beyond the value, Gen0 collections cut proportionally |
| P1-2 | G-P3 pipelined tail | Batch replies per read and flush once per batch. Check for lock contention in the connection write path. Evaluate `GCSettings.LatencyMode = SustainedLowLatency` and the DATAS/Server GC settings | `pipeline-16` p99 under 3 ms; p99.9 reported |
| P1-3 | G-P1 large values | Value-size sweep to find the cliff. Keep large payloads as pooled segments or memory-owner handles end to end, with no LOH copies. Write the reply directly from the stored buffer | `set-large` ≥ 0.5 of Redis, p99 under 5 ms |
| P1-4 | Small-op ratio (if S1 shows < 0.6) | CPU profile under load (`perf` + `dotnet-trace`), then target the top frames: command lookup, key hashing, lock granularity in the keyspace, async state machines | `get-set-small` ≥ 0.6 of Redis at 4 cores with p99 under 1.5 ms |

### Phase 2: Data-type and search gaps

| ID | Gap | Approach | Exit criterion |
|---|---|---|---|
| P2-1 | G-P4 geo | Profile `GEOSEARCH`. Use geohash cell ranges on the sorted-set index (as Redis does) rather than distance on every member, and a bounded heap for `COUNT` with `ASC` | ≥ 0.4 of Redis, p99 under 3 ms |
| P2-2 | G-P5 `ft-search-hybrid` and `ft-aggregate` latency | Query plan inspection: apply the pre-filter before the KNN, push `LIMIT` into the vector search, keep sortable-field columns for `GROUPBY` / `SORTBY`. Add per-stage timings to the analytics | p99 under 25 ms at 1M documents, ratio ≥ 0.3 kept |
| P2-3 | `ft-search-text` | Posting-list intersection order (smallest first), skip lists, result-set caching per index version | Ratio ≥ 0.6 (above target, toward parity) |
| P2-4 | G-P6 REST latency | Profile the REST path. Source-generated `System.Text.Json` contexts, pooled response writers, skip middleware that is not needed on the hot routes | `rest-command` p50 under 1 ms, p99 under 5 ms |

### Phase 3: Durable mode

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
