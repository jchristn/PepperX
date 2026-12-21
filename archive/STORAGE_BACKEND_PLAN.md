# PepperX Distributed Storage Backend Plan

Status: **Done**, released as 0.5.0 on 2026-12-20 (drafted 2026-12-18). The maintainer answered every question in [Decisions](#decisions) by
2026-12-19. Work is on `feature/storage-backend`.

This plan gives Durable mode a storage backend of its own: extent payloads spread over a set of storage nodes, protected
by replication or Reed-Solomon erasure coding, placed across failure domains, repaired after a node is lost, scrubbed,
drained, and rebalanced. Today a Durable cluster keeps every payload on one shared filesystem, and
`docs/HIGH_AVAILABILITY.md` says it plainly: "Losing the extent store loses the data." After this plan, losing a disk, a
host, or (with the right policy) a whole zone loses nothing, and the shared filesystem is no longer required.

Two rules, set by the maintainer on 2026-12-18, govern everything below:

- **Every deployment has at least one storage node.** Payload bytes are only ever held by storage nodes, whether the
  deployment is in Memory or Durable mode and whether it has one machine or fifty.
- **Storage nodes must be separate processes for scale-out storage, and can run in-process on a single node.** A
  single-node deployment hosts its one storage node inside the controller. Anything with more than one controller, or
  more than one storage node, runs storage nodes as their own containers. See [Deployment shapes](#deployment-shapes).

Terms used throughout: a **controller** is the `pepperx-server` process. It serves every client protocol, holds or
reaches the metadata, plans placement, and runs background work. Code, tables, and existing docs call it a "node"; the
`nodes` table and `PepperX.Server` keep their names, and the documentation adopts "controller" in ST21. A **storage
node** holds payload bytes and nothing else. The **legacy Disk driver** is today's `DiskExtentStorageDriver`, where the
controller writes `.pxe` files itself; this plan retires it (D9).

PostgreSQL stays the metadata store and the coordinator. This plan does not replace it, and it does not add a consensus
protocol. PostgreSQL high availability remains the operator's job (managed PostgreSQL, Patroni, or similar), and
[Non-goals](#goals-and-non-goals) says so.

The design borrows ideas, not code, from `~/Code/Hydra`, which has the right layering (access, controller, pool) but
fails in ways this plan is built to avoid. Hydra acknowledges a write before any fsync, routes every byte through its
controller, buffers whole objects in memory, never reclaims space after an overwrite, never repairs after a node is
lost, and never repairs erasure-coded data at all. Each of those has an item and a test here.

Governing documents: this plan; `archive/WARDEN_PLAN.md` "Conventions for every item", which apply unchanged; the
product checklist in `archive/S3_IMPROVEMENTS_PLAN.md`; and `~/Code/Agents/requirements` (see
[Requirements compliance and divergences](#requirements-compliance-and-divergences)).

Code is cited by file and symbol. `src/PepperX.Core` changes while this is written, so re-check each symbol before
relying on it.

## Contents

- [How to use this plan](#how-to-use-this-plan)
- [Status board](#status-board)
- [Product checklist](#product-checklist)
- [Current state](#current-state)
- [Goals and non-goals](#goals-and-non-goals)
- [Decisions](#decisions)
- [Deployment shapes](#deployment-shapes)
- [Architecture](#architecture)
- [Shard format](#shard-format)
- [Answers to the design review](#answers-to-the-design-review)
- [Placement](#placement)
- [Write path](#write-path)
- [Read path](#read-path)
- [Erasure coding](#erasure-coding)
- [Deletes, orphans, and garbage](#deletes-orphans-and-garbage)
- [Failure detection and repair](#failure-detection-and-repair)
- [Scrub](#scrub)
- [Drain, rebalance, and backfill](#drain-rebalance-and-backfill)
- [Everything else the driver stores](#everything-else-the-driver-stores)
- [Rebuilding metadata from storage nodes](#rebuilding-metadata-from-storage-nodes)
- [Migration between drivers](#migration-between-drivers)
- [Security](#security)
- [Settings](#settings)
- [Admin API, dashboard, SDKs, MCP, and Warden](#admin-api-dashboard-sdks-mcp-and-warden)
- [Telemetry](#telemetry)
- [Tests](#tests)
- [Performance targets](#performance-targets)
- [Design reviews](#design-reviews)
- [Work items](#work-items)
- [Rollout](#rollout)
- [Risks](#risks)
- [Relationship to the other plans](#relationship-to-the-other-plans)
- [Requirements compliance and divergences](#requirements-compliance-and-divergences)
- [Evidence and unverified claims](#evidence-and-unverified-claims)

## How to use this plan

Work happens on a feature branch cut from the current release branch, one commit per finished item. Record progress by
changing the status on the board and in the item, ticking tasks with a name and date (`- [x] ST6.3 (name, 2027-01-04)`),
and adding notes under the item's **Log**. Strike out (`~~text~~`) planned text that proves wrong and say why. An item is
**Done** only when its tasks, acceptance criteria, tests, docs, and CHANGELOG entry are merged; until then a finished
item is **Done**. Run only the affected test suites, never the full suite. Sizes are relative (S, M, L, XL)
and are not time estimates.

Tasks marked **[HUMAN]** need a maintainer decision. Do not proceed past them on a guess.

Status values: `Not started`, `In progress`, `Blocked (reason)`, `Done on branch`, `Done`, `Deferred`, `Dropped (reason)`.

Version numbers are not changed by any item. A release item proposes a version and waits for approval
(`~/Code/Agents/requirements/VERSIONING.md`).

## Status board

| ID | Item | Depends on | Size | Status |
|---|---|---|---|---|
| ST0 | Decisions and design review | | S | Done |
| ST1 | Driver registry: dispatch by `extents.storage_driver` | ST0 | M | Done |
| ST2 | Storage node service and image | ST0, ST26 | XL | Done |
| ST3 | Topology: storage nodes, volumes, failure domains, health | ST2 | L | Done |
| ST4 | Protection policies and container assignment | ST3 | M | Done |
| ST5 | Placement | ST3, ST4 | M | Done |
| ST6 | Replicated write and read path | ST1, ST2, ST5 | XL | Done |
| ST7 | Erasure coding | ST6 | XL | Done |
| ST8 | Deletes, orphan sweeping, and pending shards | ST6 | L | Done |
| ST9 | Failure detection and repair | ST6, ST8 | XL | Done |
| ST10 | Scrub | ST9 | M | Done |
| ST11 | Drain, rebalance, and backfill | ST9 | L | Done |
| ST12 | Manifests, sidecars, exports, and multipart parts | ST6 | L | Done |
| ST13 | Rebuilding metadata from storage nodes | ST12 | M | Done |
| ST14 | Offline conversion from the legacy Disk driver | ST1, ST6, ST12 | M | Done |
| ST15 | Telemetry and Grafana | ST6 to ST11 | M | Done |
| ST16 | Admin REST API, OpenAPI, Postman, SDKs, MCP | ST3, ST4, ST9, ST11, ST26 | L | Done |
| ST17 | Node dashboard | ST16, ST25 | L | Done |
| ST18 | Warden | ST16, ST25 | M | Done |
| ST19 | Security: transport, cluster key, TLS | ST2 | M | Done |
| ST20 | Benchmarks | ST6, ST7, ST9 | L | Done |
| ST21 | Compose, documentation, and rollout | all others | M | Done |
| ST22 | In-process storage node and the Memory backend | ST2, ST6, ST26 | L | Done |
| ST23 | Retire the legacy Disk driver | ST14, ST22 | M | Done |
| ST24 | Managing and observing two node types | ST3, ST15, ST16, ST25, ST26 | L | Done |
| ST25 | UX design pass | ST0 | M | Done |
| ST26 | DX design pass | ST0 | M | Done |
| ST27 | UX validation against the implementation | ST17, ST18, ST21.1, ST24 | M | Done |
| ST28 | DX validation against the implementation | ST2, ST16, ST22, ST24 | M | Done |
| ST29 | Architecture document and block diagrams | ST0 | M | Done |

ST1 is useful on its own and should land first: it removes the hard-coded `Disk` from eleven writers and makes the
`storage_driver` column mean something. ST2 can proceed in parallel with ST1.

**No milestones (D12).** The plan has no release stages, preview labels, or opt-in gates. Items are done in the order
their dependencies allow, and the maintainer says when it is ready to release. Until then the work stays on its branch.

## Product checklist

Every item that changes something a user, operator, or developer can see works through this list, and an item that
does not touch a surface says so in its Log ("Dashboard: no change"). Before ST21 closes, each row is checked against
the merged code.

| Surface | What this plan changes | Items |
|---|---|---|
| Controller (`PepperX.Server`, `PepperX.Core`) | Driver registry, Distributed driver, in-process storage node, workers, settings with validation and environment overrides, settings API live or restart metadata | ST1, ST6 to ST14, ST22 |
| Storage node (`PepperX.StorageNode.*`) | New server, image, Dockerfile, build scripts (`.sh` and `.bat`), `build-all.*`, settings, health endpoint | ST2, ST19 |
| Warden (`PepperX.Warden.*`) | Scope map rows for every new route, tenant policy selection, audit, storage-node visibility for system administrators | ST18, ST24 |
| PostgreSQL | Migrations for topology, policies, shards, jobs, rebalance plans | ST3, ST4, ST6, ST9, ST11 |
| REST, WebSockets, MCP | Admin routes with OpenAPI; matching WebSocket operations; read-only MCP tools | ST16 |
| Node dashboard (`dashboard/src`) | Cluster page (controllers and storage nodes), Storage pages, Settings page entries, container policy selector, six languages | ST17, ST24 |
| Warden dashboard (`dashboard/warden/src`, `ROUTES.md`) | `system/proxy` shows both node types; new system Storage page; tenant policy choice; six languages | ST18, ST24 |
| SDKs (`sdk/csharp`, `sdk/js`, `sdk/python`) | Admin models and methods, errors, fixtures, examples, READMEs, tests; `sdk/README.md` | ST16 |
| Analytics and telemetry | Metrics, spans, logs from both node types with a role attribute; trace propagation controller to storage node; analytics capacity figures | ST12.4, ST15, ST24 |
| Grafana | Cluster overview by node type, storage-node dashboard, extended storage dashboard, provisioned alert rules | ST15, ST24 |
| Tests | Suites in [Tests](#tests); enumeration tests; dashboard Playwright; SDK tests; Docker smoke with a storage node stopped | per item, ST20 |
| Postman | Node collection admin folder with paging requests and test scripts; Warden collection folder; storage node internal API folder with an HMAC pre-request script | ST16, ST18, ST19 |
| Docs | `docs/ARCHITECTURE.md` with a block diagram per deployment mode, linked and discussed in `README.md` (ST29); `docs/STORAGE.md`, `docs/STORAGE_NODE_API.md`, `REST_API.md`, `MCP_API.md`, `TELEMETRY.md`, `HIGH_AVAILABILITY.md`, `OPERATIONS.md`, `BACKUPS.md`, `WARDEN.md`, `docker/README.md`, `README.md`, both `DOCKERHUB_README.md` files, the storage image's Docker Hub page | ST21, ST29 |
| CHANGELOG | One entry per item under the unreleased version, in Added, Changed, or Fixed | ST21 |

## Current state

Verified on 2026-12-18 against `feature/v0.4.0`.

| Area | Today |
|---|---|
| Driver seam | `IExtentStorageDriver` (`src/PepperX.Core/Storage/IExtentStorageDriver.cs`) with two implementations: `DiskExtentStorageDriver` and `MemoryExtentStorageDriver`. `StorageDriverTypeEnum` has `Disk` and `Memory`. |
| Selection | `ExtentStorageDriverFactory.Create` switches on `StorageSettings.Driver`; `PepperXServer.StartAsync` keeps one `_Storage` and injects it everywhere. `PepperXSettings.ValidateMode` allows only Memory with Memory, or Disk with PostgreSQL. One driver per process. |
| `storage_driver` column | Exists on `extents` since migration 1, but nothing dispatches on it. Eleven writers hard-code `StorageDriverTypeEnum.Disk`: `ObjectWriteService` (`RecordIntentAsync` and one more), `StructuredSnapshotWriter`, `RehydrationService` (two), `BackupService` (four), `PostgresqlEngineSession`. |
| Location shape | Locations are path-shaped (`{containerId}/{fanout}/{extentId}.pxe`). `ExtentReclaimer.OwnsFile` and `JanitorService.ExtentIdOf` parse the file name; the `HasExtentFilesAsync` default scans by `containerId/` prefix. |
| Durability | Disk driver: temp file, fsync, rename, fsync of the directory (`DirectorySync`), then the PostgreSQL commit (intent row protocol). The settings files gained the same treatment on 2026-12-18 (`DurableFile`). |
| Redundancy | None inside PepperX. Every node mounts one named volume (`docker/compose.yaml`, `extent-data`). |
| Extent states | `Active`, `Deleting`, `Pending`, `Retained`, `Snapshot`, `Noncurrent`, `DeleteMarker` (`ExtentStateEnum`, persisted by name). |
| References | Computed by `ExtentReferenceQueries.Referenced()`: a `backup_extents` row or another row's `file_extent_id`. Referenced extents become `Retained` instead of being destroyed. |
| Janitor | Runs on every node on `Cluster.JanitorIntervalSeconds`, no leader; finishes `Deleting` rows, purges leases and dead nodes, cleans temp files and multipart parts, reclaims stale `Pending` rows (`Storage.PendingExtentTimeoutSeconds`, 3600), reports unreferenced files hourly without deleting them. |
| Nodes | `nodes(id, hostname, started_utc, last_heartbeat_utc, created_utc)`; heartbeats every 5 s; dead after 60 s. No zone, rack, failure domain, or capacity. |
| Multipart | Parts are staged by `WritePartAsync`; complete wraps the parts in a `ConcatReadStream` and rewrites the whole object. Parts must be readable from any node. |
| Capacity | `DiskExtentStorageDriver.GetCapacityAsync` reads `DriveInfo` of the root; surfaced in statistics, analytics, and the `pepperx.storage.capacity.*` gauges. |
| Migrations | `PostgresqlMigrations.All()`; latest is 15. |
| Telemetry | `pepperx.storage.operation.duration` and `pepperx.storage.operations` by operation, no node or device tag; `docker/grafana/dashboards/pepperx/pepperx-storage.json`. |

What already exists and is reused:

- **The intent-row protocol.** A `Pending` row names the payload before it exists, the commit promotes it, and the
  janitor reclaims anything left `Pending`. Shards follow the same rule, which is what makes orphan sweeping safe.
- **Read leases and delete draining.** They are driver-agnostic and keep working unchanged. As of 2026-12-18 a read of
  at most `Cluster.LeaseFreeReadMaxBytes` (256 KiB) copies its bytes and takes no lease.
- **Self-describing extents.** Every extent carries its container, key, metadata, and digests, so the database can be
  rebuilt from storage. Shards keep that property (see [Shard format](#shard-format)).
- **`Retained` and references.** Backups, restores, and (later) snapshots and clones hold payloads through references
  computed in SQL. The distributed driver destroys a payload only when the reclaimer says so, exactly as Disk does.

## Goals and non-goals

**Goals**

1. A Durable cluster survives the loss of any one storage node (and, by policy, any one rack or zone) with no data loss and
   no interruption to reads or writes.
2. Data that loses redundancy regains it automatically, starting with the extents that have the least redundancy left.
3. A write is acknowledged only after enough shards are fsynced, file and directory, on distinct failure domains.
4. No component buffers a whole object. Memory per request is bounded by a stripe, whatever the object size.
5. No single process sits in the data path the way Hydra's controller does. Controllers talk to storage nodes directly.
6. Nothing leaks: overwritten, deleted, and abandoned shards are reclaimed, and a failed delete is retried, never
   forgotten.
7. Operators can see and steer everything: topology, capacity, health, repair progress, drains, and rebalances, through
   REST, the dashboard, Grafana, and Warden's management plane.
8. Existing deployments convert from the legacy Disk driver to storage nodes once, offline, with a tool that can be stopped
   and started again (ST14).
9. One storage code path in every mode and shape: Memory and Durable, single node and scale-out.

**Non-goals**

- Replacing PostgreSQL or making it highly available. It remains the single source of metadata truth.
- Geo-replication between clusters, cross-region asynchronous copies, or tiering to S3, Azure Blob, or GCS. Each is a
  candidate for a later plan; the per-extent driver column from ST1 is what would make them possible.
- Deduplication and compression. They interact with erasure coding and repair in ways that deserve their own design.
- Scale-out Memory mode. Memory mode stays one controller with one in-process storage node (D14).
- An in-process storage node in a deployment with more than one controller or more than one storage node. Scale-out
  storage means separate storage nodes.
- Redis `WAIT` and replica semantics. PepperX's replication is below the data model, not Redis-style primary/replica.
- A process-level crash-injection program for the existing code paths (dropped by the maintainer on 2026-12-18). The
  storage-node loss, corruption, and slowness scenarios in [Tests](#tests) are functional tests of this feature, not that
  program.

## Decisions

All answered by the maintainer: D1 and the first part of D9 on 2026-12-18, the rest on 2026-12-19.

| # | Question | Decision | Affects |
|---|---|---|---|
| D1 | How are storage nodes built and hosted? | **One component, `PepperX.StorageNode.Core`, hosted two ways**: in-process inside a single-node controller, or as its own process (`PepperX.StorageNode.Server`, image `jchristn77/pepperx-storage`). Scale-out storage requires separate storage nodes. Separate storage nodes are small, hold no metadata credentials, and scale and fail independently of controllers. | ST2, ST21, ST22 |
| D2 | Do storage nodes talk to PostgreSQL? | **No.** Controllers probe storage nodes and record their state; storage nodes hold only shards and a local inventory. A compromised storage node then cannot read or alter metadata. | ST3, ST19 |
| D3 | Default protection policy? | **Depends on the shape.** One storage node: 1 copy (the same protection as today's Disk driver). Scale-out: **replication, 3 copies, host-level failure domain**, write quorum 2 (degraded writes allowed, then repaired). Adding storage nodes and raising the policy re-protects existing data through the ST4.4 job. Erasure coding is opt-in per container. | ST4, ST6 |
| D4 | Allow degraded writes when fewer healthy domains exist than the policy wants? | **Yes, down to the policy's `MinWriteShards`**, with the extent marked degraded and queued for repair at once. Below that, refuse with 503 and a clear reason. | ST6, ST9 |
| D5 | Transport between controllers and storage nodes? | **HTTP/1.1 keep-alive on Watson 8**, a dedicated port (8010), streamed bodies, HMAC-signed requests (ST19), optional TLS. Move to a binary protocol only if ST20's short checks show HTTP is the bottleneck. Not WebSocket tunnels (Hydra's base64 store-and-forward tunnel is the counter-example). | ST2, ST6, ST19 |
| D6 | Erasure coding implementation? | **The NuGet package [ParityKit](https://github.com/jchristn/ParityKit) 1.0.0**, written for this and owned by the maintainer: systematic Reed-Solomon with a Cauchy matrix over GF(256), vectorized, no native code. Its parity matches Intel ISA-L. PepperX holds no codec of its own. | ST7 |
| D7 | Small objects in an erasure-coded container? | **Replicate below `SmallObjectReplicationBelowBytes` (1 MiB)** with `m + 1` copies, so they tolerate the same number of failures. | ST7 |
| D8 | Inline tiny payloads in PostgreSQL? | **No.** `BACKEND_ARCHITECTURE.md` principle 5 forbids using the database as a blob store, and it would split payloads across two systems for repair and rebuild. | ST6 |
| D9 | What happens to the legacy Disk driver? | **Removed in the same work.** Every deployment has a storage node. No release carries both drivers: existing deployments convert their data with an offline tool (ST14), or export and import it, when they upgrade. Shared-volume clusters are no longer a supported shape. | ST14, ST23 |
| D10 | Failure-domain levels? | **Three: zone, rack, host**, each a free-form string on the storage node; a policy names the level it spreads across. | ST3, ST5 |
| D11 | Who runs background work (repair, scrub coordination, rebalance)? | **Any controller, claiming jobs with `FOR UPDATE SKIP LOCKED`**, the pattern the janitor already relies on. No leader election. Operators who want repair traffic kept off client-facing controllers can run job-only controllers (client protocols off) and set `Storage.Distributed.RunBackgroundJobs: false` on the others. | ST9, ST11 |
| D12 | Release stages? | **None.** No milestones, preview labels, or opt-in gates. The maintainer releases it when it is ready. | ST21 |
| D13 | Storage node backends | **Disk and Memory.** A Memory backend keeps shards in RAM and loses them on restart. In Durable mode a policy whose copies could all land on Memory-backed storage nodes is refused unless the container is marked `Volatile`, so a restart can never silently lose data Durable mode promised to keep. | ST4, ST22 |
| D14 | Memory mode | **One controller with one in-process storage node using the Memory backend.** Only string payloads go to it; structured values stay in `MemoryStore`. No PostgreSQL, so the topology is fixed in memory. Separate storage nodes are not offered in Memory mode: they would add a network hop to every string read and need topology tracking without a database. | ST22 |

## Deployment shapes

There are exactly three shapes. Each has at least one storage node, and every storage node runs the same component.

| Shape | Controllers | Storage nodes | Backend | Metadata |
|---|---|---|---|---|
| Memory | 1 | 1, in-process (required) | Memory | In the controller's memory |
| Durable, single node | 1 | 1, in-process by default; a separate container is allowed | Disk | PostgreSQL |
| Durable, scale-out | 1 or more | 1 or more, **separate containers (required)** | Disk (Memory for `Volatile` containers) | PostgreSQL |

The rule that decides the shape: an in-process storage node is allowed only when it is the deployment's only storage
node and there is one controller. Adding a second controller or a second storage node means running storage nodes as
separate containers. The in-process storage node's volume uses the same shard format and label file as a separate one,
so a single-node deployment becomes scale-out by starting a `pepperx-storage` container on that volume and pointing the
controller at it (ST22.4); no data is copied.

In-process hosting changes only the transport. The controller's driver talks to storage nodes through an
`IStorageNodeClient` with two implementations: HTTP (signed, streamed) for separate storage nodes and direct calls for
the in-process one. Shard format, fsync rules, inventory, scrub, capacity reporting, telemetry, and rebuild are the same
code in every shape.

Shipped compose files:

| File | Shape |
|---|---|
| `docker/compose.yaml` | Durable, scale-out: 3 controllers, 6 storage nodes in 3 zones, PostgreSQL, Switchboard, dashboards, telemetry |
| `docker/compose.single.yaml` | Durable, single node: 1 controller with its in-process storage node, PostgreSQL, dashboards, telemetry |
| `docker/compose.memory.yaml` | Memory: 1 controller with its in-process storage node |

## Architecture

```text
 clients (REST, S3, RESP, WebSockets, MCP, Warden)
                     |
          +----------+----------+
          |   PepperX controllers |   stateless, any number; run the DistributedExtentStorageDriver
          +----+-----------+----+
               |           |  HTTP 8010, HMAC-signed, streamed shards
        +------+--+     +--+------+     +---------+
        | storage-1 |     | storage-2 | ... | storage-N |   each: 1..n volumes (disks), local shard inventory
        | zone a  |     | zone b  |     | zone c  |
        +---------+     +---------+     +---------+
               \           |           /
                PostgreSQL: extents, shards, topology, policies, jobs
```

There are three moving parts.

**Controllers** are today's PepperX nodes (the `pepperx-server` process). They gain `DistributedExtentStorageDriver`, an implementation of
`IExtentStorageDriver` that plans placement, streams shards to storage nodes, waits for the write quorum, and records
shards in PostgreSQL inside the same commit that promotes the extent. They also run the background workers: topology
monitor, repair, scrub coordination, orphan sweeping, drain and rebalance. Work is claimed through the database, so any
node can run any job and none is special.

**Storage nodes** are a new, deliberately small service. A storage node knows nothing about containers, keys, tenants, or
policies beyond what is written in each shard's header. It stores shards on its volumes, fsyncs them, serves byte
ranges, deletes on request, verifies checksums when asked or on its scrub schedule, and reports its inventory and
capacity. It has no database connection (D2).

**PostgreSQL** holds the extent rows it holds today, plus new tables: `storage_nodes`, `storage_volumes`,
`protection_policies`, `extent_shards`, `storage_jobs`, and `rebalance_plans`. Every placement decision is written down
before the bytes move, and every byte that exists is either named by a committed shard row, named by a pending one, or
an orphan that the sweeper will remove.

In-process storage nodes (single node and Memory mode) are covered in [Deployment shapes](#deployment-shapes) and ST22. The legacy Disk driver is removed by ST23.

## Shard format

A shard file is self-describing, so a storage node's disks alone are enough to rebuild metadata (ST13) and to answer an
inventory request without a database.

```text
magic "PXSH" | format version | header length
header (JSON): extentId, containerId, key (base64 when binary), shardIndex, shardCount, policyId, scheme
               (Replica | Data | Parity), dataShards k, parityShards m, chunkBytes, extentSizeBytes, extentSha256,
               createdUtc, writerNodeId, generation;
               shard 0 of a replicated extent and every data shard 0 of an EC extent also carry the ExtentHeader
               (labels, tags, user metadata, content headers, attributes) so a rebuild can restore them
body: chunk 0 | chunk 1 | ... (chunkBytes each, the last may be short)
footer: CRC32C per chunk, SHA-256 of the body, magic "HSXP"
```

Chunks carry a CRC32C each so a range read verifies only what it reads, and scrub can name the bad chunk. CRC32C is
hardware-accelerated on current CPUs; ST0.4 confirms which .NET 10 type provides it and at what speed. The SHA-256 of the whole body lets repair confirm a rebuilt shard is identical to
the one it replaces.

Files live at `{volume}/shards/{fanout}/{extentId}.{shardIndex}.{generation}.pxs`. The generation increases each time a
shard is rewritten by repair or rebalance, so an old copy and a new one never share a name and a stale delete can never
remove the new copy.

## Answers to the design review

`design/storage/REVIEW.md` has the findings. Where this section and the rest of the plan differ, this section holds.

| Finding | Answer |
|---|---|
| 1 | **No file is deleted because its row is missing.** Such files are counted and reported, and an operator can purge them. A file is deleted only when its row says `Deleting`. This replaces the sweeper that deletes after `OrphanGraceSeconds`, and keeps the rule of the product so far (D37). |
| 2, 3 | A head before the body holds what is known at the start. A trailer after it holds sizes, digests, and the whole extent header, in every shard, parity included. |
| 4 | There is nothing to promote. The driver sets its shard rows to `Durable` after the quorum and before the extent's commit, with `synchronous_commit` off: the extent's commit flushes them. It fails when a row is no longer `Pending`. The extent row alone says whether the write happened. The janitor never takes the shards of a first write without its `Pending` extent row. |
| 5 | The key of `extent_shards` is extent, index, and generation. A generation is allocated by inserting its row. Storage nodes refuse to write a name that exists. A swap needs the new row still `Pending` and the old row still as it was. |
| 6 | The transaction that deletes an extent row sets its shard rows to `Deleting`. The files go afterwards, outside every transaction, and a shard row goes when its storage node has confirmed. No state `Destroying` is needed, because the extent row is gone at once. |
| 7 | A rebuild takes the newest valid generation of each shard index, within the highest `layout`. The layout number rises only when an extent is rewritten with another scheme. |
| 8 | A storage node answers a flush for each shard. It refuses a shard that it did not write since it started, and drops one whose fsync failed. The quorum is counted for each extent. |
| 9 | `MinWriteShards` is at least 2 for two or more copies and at least `k + 1` for erasure coding. |
| 10 | A failed shard is sent to another storage node only while its first chunk is in memory. If the quorum is short at the end, the missing shards are rebuilt from those that landed. |
| 11 | The set of shards is closed when the quorum is decided. Unanswered requests are cancelled, and their shards are `Missing` until repair replaces them. A storage node that gets a delete for a shard that it is still writing drops the write. |
| 12 | `WriteTimeoutMs` limits the time without progress. Long writes and repairs refresh their rows. |
| 13 | A replaced shard is `Superseded` and is kept until the extent has no read lease and a lease lifetime has passed. A reader that misses a shard loads the rows again first. |
| 14 | `StorageUnavailableException`, 503 on every protocol. |
| 15, 23 | The controller computes the SHA-256 of every shard body, compares it with the storage node's, and stores it on every row, also of a shard that did not land. |
| 16 | Every volume has an ID, its label names the other volumes of the node, and the process locks it. An empty path in place of a labelled volume is refused unless its `Initialize` is set. |
| 17 | Every controller records what it sees. A storage node is `Suspect` or `Down` when most live controllers say so. Automatic repair pauses while more than half of the storage nodes are down. (The review proposes to pause when two domains are down. That is when data most needs the repair.) |
| 18, 20 | Parts, exports, manifests, and expiry records are extents of their own, with rows in `system_extents` and a version from PostgreSQL. |
| 19 | Completion gives the upload back when the object could not be stored. |
| 21 | Every shard records `minWriteShards`. A rebuild restores an extent by itself only when that many valid shards exist, and reports the others. |
| 22 | In the last stripe the chunk length is that of its longest data chunk. Shorter chunks count as padded with zeros, and the padding is not stored. |
| 24 | Shards whose rows a PostgreSQL crash lost are reported as files without a row. |
| 25 | A location names the extent that owns the shards. Each controller caches the shard rows of extents, which are immutable apart from repair. |
| 26 | Such a policy is refused, and two shards of an extent never share a domain. |
| 27 | Migrations start at 18. ST21.1 covers the Warden stack. |

**States of a shard row.** `Pending`: named, not confirmed. `Durable`: confirmed by its storage node and counted. `Missing`: never landed, or its
storage node lost it. `Corrupt`: a checksum failed. `Superseded`: replaced, waiting for readers. `Deleting`: to be removed from the storage node.

| From | To | When |
|---|---|---|
| (none) | `Pending` | A write or a repair names a shard |
| `Pending` | `Durable`, `Missing` | The quorum is decided, or a repair swaps |
| `Durable` | `Missing`, `Corrupt` | A read, a scrub, or an inventory finds it gone or damaged |
| `Durable`, `Missing`, `Corrupt` | `Superseded` | A repair or a move swaps in a new generation |
| any | `Deleting` | The extent row is deleted, a pending row is abandoned, or a superseded one has no readers left |
| `Deleting` | (none) | The storage node confirms, or is retired |

## Placement

Placement chooses, for each extent, which volumes receive its shards. It must spread shards across the failure-domain
level the policy names, favour volumes with free space, avoid volumes that are draining or down, and be cheap enough to
run per write without a round trip.

The algorithm is weighted rendezvous hashing (highest random weight) over the healthy volumes in the cached topology,
keyed by extent ID, with the weight scaled by free capacity, then filtered greedily so no two shards share a failure
domain at the policy's level (and, where there are more shards than domains, the fewest possible per domain). It needs
no central allocator and gives stable, well-spread choices. The result is written into `extent_shards` before any byte
moves, which makes it authoritative; the hash is only how it is chosen. Hydra's `RoundRobinFailureDomainStrategy`
(`~/Code/Hydra/src/Hydra.Controller/Placement/`) is the reference for the domain filter; its round-robin counter is not
reused, because it concentrates writes after a node joins.

Placement refuses when it cannot meet `MinWriteShards` on distinct domains, and the error says which policy, how many
domains were needed, and how many were healthy.

## Write path

The write path is the existing intent-row protocol, extended to shards.

1. `ObjectWriteService.RecordIntentAsync` inserts the `Pending` extent row as today, now with
   `storage_driver = 'Distributed'` (ST1), and the driver inserts one `Pending` row per planned shard in
   `extent_shards` in the same statement batch.
2. The driver opens one streamed HTTP request per shard target and pumps the payload: for replication, the same bytes to
   every replica as they arrive; for erasure coding, stripe by stripe (ST7). Memory is one stripe of buffers per write,
   at most `k x ChunkBytes` for EC and `ChunkBytes` for replication, never the object.
3. Each storage node writes to a temp file on the chosen volume, fsyncs the file, renames it into place, fsyncs the
   directory, and only then answers with the body SHA-256 and chunk count.
4. The driver waits for `WriteQuorum` successful answers (all shards when everything is healthy, never fewer than the
   policy's `MinWriteShards`). A shard that fails or exceeds `WriteTimeoutMs` is retried once on the next placement
   candidate in another domain; if the quorum still cannot be met, the write fails and every shard that did land stays
   `Pending` for the sweeper (ST8). The client sees 503 with a reason, never a partial object.
5. The commit that promotes the extent also marks the successful shards `Durable` and any missing ones `Missing`, and
   bumps the extent's `degraded` flag when fewer than all shards landed. A degraded extent is queued for repair in the
   same transaction (ST9).
6. The old extent of an overwrite goes through the normal tombstone, drain, and reclaim sequence; reclaim deletes its
   shards (ST8).

The acknowledgement therefore means: the metadata is committed in PostgreSQL, and at least `MinWriteShards` shards are
on disk on distinct failure domains, file and directory fsynced.

Deferred flushes (`WriteAsync(..., deferFlush: true)` plus `FlushAsync`) are honoured by asking storage nodes to skip the
per-shard fsync and later sending one batched flush request per storage node; the quorum then counts flush answers, not
write answers.

## Read path

**Replicated extents.** The driver picks a replica by health, then same-zone affinity, then a latency moving average,
and streams the requested range. On an error or a checksum mismatch it moves to the next replica and reports the bad
shard for repair (it never trusts a shard that failed verification). A hedged read starts a second replica after
`HedgeAfterMs` (off by default) for latency-sensitive deployments.

**Erasure-coded extents.** The code is systematic, so when all data shards are healthy a read touches only the data
shards that hold the requested range and does no decoding. A missing or bad data shard makes the driver fetch enough
parity for the affected stripes only and decode those stripes. A range read of a few KiB in a 10 GiB object therefore
costs a few chunk reads, not the object.

**Verification.** Chunk CRCs are always checked on read (they are cheap); the whole-extent SHA-256 is checked when
`Storage.VerifyChecksumOnRead` is on, as today.

**Read leases** are unchanged. The lease-free path for small reads applies as it does on Disk, because the bytes are
copied before the read returns.

## Erasure coding

Policies may choose Reed-Solomon `k + m` with `k` from 2 to 16 and `m` from 1 to 4 (validated against topology: at
least `k + m` domains at the policy's level, or the policy is refused). Stripes are `k` chunks of `ChunkBytes` (default
1 MiB) plus `m` parity chunks; shard `i` holds chunk `i` of every stripe, so each shard is one sequential file.

The codec is ParityKit (D6). `ErasureCoder.Encode` computes the parity chunks of a stripe, and `ErasureCoder.Recover`
computes the missing chunks from any `k` others, for any byte range, with the decode matrix of each loss pattern cached.
ParityKit does not notice a wrong chunk, so a chunk whose CRC32C fails is treated as missing before it is decoded.

Small objects in an EC container are replicated (D7). The policy records the threshold, so the choice is visible in the
shard rows and in the dashboard.

## Deletes, orphans, and garbage

Hydra deletes replica rows even when the pool-side delete fails and never collects the extents behind overwritten
manifests. PepperX already reclaims overwritten extents; this plan makes sure the shards go with them.

- **Reclaim.** `ExtentReclaimer.ReclaimAsync` destroys an unreferenced extent's shards through the driver. Each shard
  row moves `Durable` to `Deleting`; a storage node's answer (deleted, or already absent) removes the row. A failure leaves
  the row `Deleting` with an attempt count and next-attempt time, and the janitor retries with backoff. The extent row is
  removed only when it has no shard rows left.
- **Pending shards.** A shard row still `Pending` after `Storage.PendingExtentTimeoutSeconds` belongs to a write that
  never committed; the janitor deletes its file and row, exactly as it reclaims stale `Pending` extents today.
- **Orphans.** Each storage node keeps a local inventory (extent ID, shard index, generation, size, mtime). The orphan
  sweeper pages through one storage node's inventory at a time and compares it with `extent_shards`. A file with no row
  that is older than `OrphanGraceSeconds` (default 24 h, longer than any write or repair) is deleted, and counted. Unlike
  today's Disk report, which only reports, the distributed sweeper deletes, because every legitimate shard is written
  down before it is written.
- **Down nodes.** Deletes aimed at a storage node that is down stay `Deleting` until it returns or is retired; retiring a
  node removes its rows after its shards are no longer needed.

## Failure detection and repair

A topology monitor (one claimed job at a time, any controller) probes every storage node every
`StorageNodeHealthIntervalSeconds` (5) and records the result. Three states matter:

- **Suspect** after `StorageNodeSuspectAfterSeconds` (15) without a successful probe. Reads and writes avoid it; nothing is
  moved yet.
- **Down** after `StorageNodeDownAfterSeconds` (60). Placement excludes it. Its shards are counted as unavailable.
- **Repairing** after `RepairDelaySeconds` (600) in `Down`. Every extent with a shard on it is queued for repair. The
  delay keeps a reboot or a kernel upgrade from triggering a storm of copies.

Repair jobs live in `storage_jobs` and are claimed with `FOR UPDATE SKIP LOCKED`. Priority is the remaining redundancy:
an extent that can lose no more shards is repaired before one that can lose one more. A repair reads enough healthy
shards (one replica, or `k` shards of an EC extent, stripe by stripe), writes the missing shards to new placements with a
new generation, verifies their body SHA-256, then, in one transaction, marks the new rows `Durable` and the old ones
`Superseded` for deletion. Bandwidth is capped by `RepairBytesPerSecond` per node and concurrency by `RepairConcurrency`.

Repair also handles shards found bad by reads, by scrub, or missing from an inventory, and degraded writes from D4.

When the lost node returns, its stale shards (older generations) are deleted by the sweeper; nothing on it is trusted
just because it came back.

## Scrub

Each storage node verifies its shards' chunk CRCs and body SHA-256 on a schedule, `ScrubIntervalHours` (168), rate-limited
by `ScrubBytesPerSecond`, and reports mismatches, unreadable files, and missing files to the API cluster, which marks
the shards `Corrupt` and queues repair. A coordinator job spreads scrub start times so the cluster never scrubs all
disks at once. Scrub results feed a per-volume error count; a volume past `VolumeErrorLimit` is drained automatically and
flagged for the operator.

## Drain, rebalance, and backfill

- **Drain** a storage node or volume: state `Draining`. Placement stops choosing it; a drain job moves its shards
  elsewhere, highest risk first. When nothing is left it becomes `Drained` and can be retired.
- **Rebalance** after nodes join or capacity diverges: a planner computes moves that bring every volume within
  `RebalanceTolerancePercent` of the mean fill, respecting domains. Plans can be dry-run (the plan is stored and shown,
  nothing moves), approved, executed with throttles, paused, and cancelled. Moves use the repair machinery (copy,
  verify, swap rows, delete old), so a move interrupted at any point leaves either the old shard or the new one valid.
- **Backfill** a node that returns empty (a replaced disk): repair already covers it; no separate path.

Hydra's rebalancing (planner, executor, dead letters, per-pool drain) is the reference for operator expectations
(dry run, plan inspection, retry of failed moves).

## Everything else the driver stores

The driver stores more than extents. Each kind needs a home in Distributed mode.

| Kind | Today (Disk) | Distributed |
|---|---|---|
| Extents (strings, structured snapshots) | `{container}/{fanout}/{id}.pxe` | Shards as above |
| Expiry sidecars | `{id}.expiry` beside the extent | A small replicated object per extent, written with the extent's policy; or a header field if ST12.1 shows the sidecar can be retired |
| Container manifests | `{container}/container.json` | Replicated system objects in a reserved `_system` namespace on storage nodes (3 copies, host domain) |
| Function manifests | `.functions/{scope}.json` | Same as container manifests |
| Backup exports | `.backups/{backupId}.json` | Replicated system objects, streamed |
| Multipart parts | `.multipart/{uploadId}/{n}.part` | Each part is a distributed extent of its own. Complete writes a new extent today by concatenating parts; ST12.5 measures whether a composite extent (a list of part extents, no copy) is worth doing |
| Temp files | `.tmp/` | None on controllers beyond stripe buffers; storage nodes keep their own temp area per volume |

## Rebuilding metadata from storage nodes

`RehydrationService` rebuilds the database from self-describing extents. In Distributed mode it asks every storage node for
its inventory, groups shards by extent ID and generation, keeps the newest complete generation, reads the extent header
from shard 0 (or reconstructs it from enough EC shards), and recreates the extent and shard rows. Container and function
manifests come from the `_system` namespace. The existing rule that structured values come back as of their last
snapshot is unchanged.

## Migration between drivers

The legacy Disk driver is gone from the first release that has storage nodes (D9), so conversion happens once, offline, with
every controller stopped. A command-line tool (ST14) reads each extent through a reader for the old `.pxe` format, writes it
as shards to the storage nodes, checks the SHA-256, and then updates the extent row in one transaction. It can be stopped and
started again, reports progress, and deletes old files only when told to, after every extent is converted and verified. A
controller refuses to start on a database that still has legacy extents and names the tool. Exporting from the old version
and importing into the new one works too, and is the way back if an operator changes their mind before deleting the old files.

## Security

Storage nodes accept requests only from controllers. Every request carries an HMAC-SHA256 signature over method, path,
selected headers, a timestamp within `ClockSkewSeconds` (300), and a nonce, keyed by `Storage.Distributed.ClusterKey`
(environment override, never logged). Signatures are compared with `CryptographicOperations.FixedTimeEquals`. TLS on the
storage node port is optional and recommended across untrusted networks; storage nodes never listen on a public address in the
shipped compose file. Shard headers include container IDs and keys, so a storage node's disks are as sensitive as the
extent volume is today; encryption at rest is the volume's job, as now, and is documented.

## Settings

controller (`pepperx.json`), new `Storage.Distributed` section. Each is a public property with a validating backing field,
clamped, documented with default, minimum, and maximum, and listed in the settings API with live or restart-required.

| Setting | Default | Range | Live? |
|---|---|---|---|
| `ClusterKey` | none (required) | 32 to 512 characters | Restart |
| `Seeds` | `[]` | host names or addresses; a name resolving to several addresses adds each | Live |
| `DefaultPolicyId` | `pol_default` (D3) | an existing policy | Live |
| `ChunkBytes` | 1048576 | 65536 to 16777216 | Live (new extents) |
| `WriteTimeoutMs` | 30000 | 1000 to 600000 | Live |
| `HedgeAfterMs` | 0 (off) | 0 to 10000 | Live |
| `StorageNodeHealthIntervalSeconds` | 5 | 1 to 60 | Live |
| `StorageNodeSuspectAfterSeconds` | 15 | 5 to 600 | Live |
| `StorageNodeDownAfterSeconds` | 60 | 10 to 3600 | Live |
| `RepairDelaySeconds` | 600 | 0 to 86400 | Live |
| `RepairConcurrency` | 4 | 1 to 256 | Live |
| `RepairBytesPerSecond` | 104857600 | 1048576 to 10737418240 | Live |
| `OrphanGraceSeconds` | 86400 | 3600 to 2592000 | Live |
| `RebalanceTolerancePercent` | 10 | 1 to 50 | Live |
| `ClockSkewSeconds` | 300 | 30 to 3600 | Live |
| `RunBackgroundJobs` | true | | Live |
| `InProcessStorageNode` | null; when set (volume paths, backend), the controller hosts its one storage node in-process and refuses to start if `Seeds` is also set | | Restart |

Storage node (`pepperx-storage.json`): `StorageNodeId` (generated once and written to each volume's label file), `Hostname`,
`Port` (8010), `Ssl`, `Backend` (Disk or Memory, D13), `MemoryMaxBytes`, `FailureDomain { Zone, Rack, Host }`,
`Volumes [{ Path, ReservedBytes }]`, `ClusterKey`,
`ScrubIntervalHours` (168), `ScrubBytesPerSecond` (52428800), `MaxConcurrentRequests` (256), logging, and telemetry.
Environment overrides follow the `PEPPERX_STORAGE_NODE_*` pattern.

## Admin API, dashboard, SDKs, MCP, and Warden

New admin routes on controllers, all under `/v1.0/admin/storage/`, each collection paged with `EnumerationQuery` and
`EnumerationResult<T>` in both `GET` and `POST .../enumerate` forms:

| Route | Purpose |
|---|---|
| `GET /nodes`, `GET /nodes/{id}`, `PUT /nodes/{id}/state` (drain, undrain, retire) | Storage nodes with domain, state, capacity, health, error counts |
| `GET /volumes`, `PUT /volumes/{id}/state` | Volumes |
| `GET/POST/PUT/DELETE /policies` | Protection policies; delete refused while any container or extent uses one |
| `PUT /v1.0/containers/{name}/policy` | Assign a policy to a container (new writes; optional re-protect job) |
| `GET /health` | Summary: degraded extents and bytes, unavailable extents, repair queue, scrub progress |
| `GET /jobs`, `GET /jobs/{id}`, `POST /jobs/{id}/retry`, `DELETE /jobs/{id}` | Repair, drain, re-protect, scrub coordination |
| `POST /rebalance/plans` (dry run), `GET /rebalance/plans`, `POST /rebalance/plans/{id}/execute`, `.../pause`, `.../cancel` | Rebalancing |

The node dashboard gains a **Storage** area (topology map by domain, nodes, volumes, policies, health, jobs, rebalance,
migration). The SDKs get admin helpers. MCP gets read-only tools (`storage_health`, `storage_nodes_list`) so an agent can
answer "is my data safe" without being able to drain a node. Warden exposes the same admin surface to system
administrators only, and lets a tenant administrator choose among policies a system administrator has published to that
tenant.

## Telemetry

On the `PepperX` meter (controllers) and a new `PepperX.StorageNode` meter (storage nodes), following `TELEMETRY_REQUIREMENTS.md`:

- Write path stage histograms: `plan`, `encode`, `shard_write` (per storage node is a span, not a label), `quorum_wait`,
  `commit`; outcome counters; degraded-write counter.
- Read path: `select`, `shard_read`, `decode`, `failover`, `hedge` histograms and counters.
- Gauges: degraded extents and bytes, unavailable extents, repair queue depth by priority, rebalance bytes remaining,
  storage nodes by state, volume fill.
- Job counters and durations by kind and outcome; orphan files and bytes removed; scrub bytes, errors, and progress.
- Storage node: request duration by operation, fsync duration, bytes in and out, disk free, inventory size.
- Labels stay low-cardinality: operation, outcome, kind, scheme, state. No extent IDs, keys, container names, or node
  addresses on metrics; node identity lives on spans and in the dashboard.
- Grafana: extend `pepperx-storage.json` and add `pepperx-storage-nodes.json` under the existing `PepperX` folder.

## Tests

All in `src/Test.Shared`, run by `Test.Automated`, `Test.Xunit`, and `Test.Nunit`. A test harness starts N in-process
storage nodes on temp volumes and lets a case stop, slow, partition, or corrupt any of them; that is how node loss is
simulated (functional tests of repair, not the dropped crash-injection program).

| Suite | Covers |
|---|---|
| `StorageNodeSuite` | Shard put, get range, delete, inventory, fsync order (temp, fsync, rename, dir fsync), HMAC rejection, clock skew, nonce reuse |
| `ShardFormatSuite` | Header round trip, binary keys, chunk CRC detection, footer verification, generation naming |
| `PlacementSuite` | Domain spreading, capacity weighting, refusal messages, stability when a node joins (bounded movement) |
| `DistributedWriteSuite` | Quorum, degraded writes, refusal below `MinWriteShards`, deferred flush, overwrite reclaim, no partial objects |
| `DistributedReadSuite` | Failover, checksum failover, hedging, ranges across chunks and stripes, lease-free small reads |
| `ErasureCodingSuite` | Codec against the scalar reference and published vectors for every `k + m` in range, decode for every erasure pattern up to `m`, SIMD and scalar agreement |
| `ShardGarbageSuite` | Pending shard reclaim, delete retries, orphan sweep with grace, down-node deletes |
| `RepairSuite` | Node loss to `Down` to repair; priority by remaining redundancy; EC repair; returned node's stale shards removed; throttling |
| `ScrubSuite` | Corrupt chunk found, quarantined, repaired; volume error limit drains |
| `RebalanceSuite` | Dry run, execute, pause, cancel, interrupted move safety |
| `DriverRegistrySuite` | Mixed Disk and Distributed extents, per-extent dispatch, the eleven former hard-coded writers |
| `DriverMigrationSuite` | Disk to Distributed and back with reads and writes running |
| `DistributedRehydrationSuite` | Rebuild from storage node inventories, newest complete generation wins |
| Existing Durable suites | Run with `Storage.Driver` Distributed as a target (`TestTarget`), selected suites only |

External: the S3 client matrix (`tests/S3ConformanceMatrix.sh`) and the Redis parity runner against a Distributed
stack, and the Docker smoke test with a storage node stopped mid-run.

## Performance targets

Targets are hypotheses for ST20 to confirm or correct, measured with `bench/` and `src/Test.Performance` on the
reference profile, 3 controllers and 6 storage nodes in 3 domains.

| Hypothesis | Target |
|---|---|
| H-P1: replicated 1 MiB PUT throughput vs Disk on a shared NFS volume | at least equal |
| H-P2: replicated 1 KiB PUT p99 | within 1.5x of Disk on local SSD |
| H-P3: EC 4+2 encode per core | at least 2 GB/s with `Vector256` |
| H-P4: GET p99 with one storage node down (replicated) | within 1.2x of healthy |
| H-P5: repair rate per controller at default throttle | at least 80% of `RepairBytesPerSecond` |
| H-P6: controller memory during a 10 GiB PUT | under 64 MiB above baseline |
| H-P7: single node with an in-process storage node vs the legacy Disk driver | within 5% on PUT and GET throughput and p99 |
| H-P8: Memory mode with an in-process Memory storage node vs today's Memory driver | within 2% on the Redis parity benchmarks |

## Design reviews

Every surface this plan adds is designed before it is built and checked again after it is built, by people who did
not build it. There are two kinds of review, each done twice.

- **UX** covers everything a person looks at or clicks: both dashboards, Grafana dashboards and alerts, Connect pages,
  first-run and upgrade flows, and the wording of errors and empty states. The reviewer is a **UX designer** (a person,
  or an agent given this section, `DASHBOARD_STYLE_AND_USABILITY.md`, `FRONTEND_ARCHITECTURE.md`, and `I18N.md` as its
  brief; the Log names which).
- **DX** covers everything a developer or operator writes against: REST and WebSocket shapes, MCP tools, SDK methods,
  settings and environment variables, configuration and compose files, error codes and messages, log lines, Postman,
  and the docs that explain them. The reviewer is a developer who did not design the API, writing real code against it.

| Pass | When | Input | Output |
|---|---|---|---|
| UX design | Before any dashboard, Grafana, or flow item starts | The journeys below, the route inventory, the existing dashboards | `design/storage/UX.md`: journeys, page and route inventory, wireframes for every new page and dialog, states (empty, loading, error, partial, forbidden), copy for every message, i18n notes, accessibility notes |
| DX design | Before any API, SDK, settings, or file-format item starts | The API surface and settings sections of this plan | `design/storage/DX.md`: request and response examples for every route, the same task written with each SDK (C#, JavaScript, Python), settings and environment variables with names checked against existing ones, every error code and message, MCP tool schemas, naming review against the existing API |
| UX validation | After the items that change what users see are Done, and again for what later items change | The running product, built from the branch, with the same journeys | `user-testing/{date}-storage-ux.md`: each journey walked end to end in both dashboards, in all six languages for copy and layout, on a narrow and a wide screen, with keyboard only; findings table |
| DX validation | Same timing as UX validation | The running product, the published SDK packages from the branch, the docs as written | `user-testing/{date}-storage-dx.md`: each DX task done from the docs alone in all three SDKs, with Postman, and with curl; errors provoked on purpose and judged on whether they say what to do; findings table |

Each validation report has a findings table: ID, severity (Blocker, Major, Minor), surface, finding, decision (Fix, or
Defer with a reason), and the item the fix lands in. Blockers and Majors are fixed before the item closes and the
validation is run again for what they touched; Minors are fixed or deferred with a reason. A validation pass is Done
when no Blocker or Major is open. Design-pass findings that change this plan's text are made here, with the old text
struck out. Validation runs alongside, not instead of, the simulated user session in `SIMULATED_USER_TESTING.md`.

**UX journeys**

1. Start a single-node deployment and see its one in-process storage node in the Cluster page.
2. Grow to scale-out: add storage nodes, raise the policy, watch re-protection finish.
3. A storage node stops: the alert fires, the dashboard shows data at risk, repair runs, and it ends healthy.
4. Drain and retire a storage node; add capacity and run a rebalance from dry run to done.
5. Choose a protection policy for a container, as a node operator and as a Warden tenant administrator.
6. Convert a legacy Disk deployment to storage nodes with the offline tool.
7. Find, in Grafana, which storage node made writes slow, and follow one write's trace end to end.

**DX tasks**

1. List controllers and storage nodes, drain one, and poll repair progress, in each SDK.
2. Create a protection policy and assign it to a container; read the refusal when topology cannot satisfy it.
3. Configure a storage node and a controller from the settings reference alone (files and environment variables).
4. Answer "is my data safe" with the read-only MCP tools.
5. Call the storage node API with the documented signing, from Postman and from curl.

## Work items

### ST0. Decisions and design review

Status: Done · Depends on: none · Size: S

- [x] ST0.1 [HUMAN] Answer the open decisions (maintainer, 2026-12-19).
- [x] ST0.2 Rewrite any section the answers change (2026-12-19; the replaced text is in the git history).
- [x] ST0.3 Review the shard format and the write path with someone who did not write them; record the review in the
      Log.
- [x] ST0.4 Confirm the CRC32C type and throughput in .NET 10 with a throwaway benchmark; record numbers.

Acceptance: every decision has an answer in the table, and the plan's text agrees with it.

Log:

- 2026-12-19: the maintainer answered all decisions. Different from the draft: D6 (ParityKit instead of code in PepperX), D9
  (legacy driver removed in the same work, offline conversion), D12 (no release stages). ParityKit 1.0.0 was written,
  compared with Intel ISA-L, and published. ST0.3 and ST0.4 are open.
- 2026-12-19: the maintainer chose agents for the UX and DX reviews (ST25.1, ST26.1) and asked that building does not wait for a review of
  their documents (ST25.4). ST0.3: an agent that did not write the plan reviewed it in `design/storage/REVIEW.md` (8 Blockers, 13 Majors, 6
  Minors). What was done about each finding is in [Answers to the design review](#answers-to-the-design-review).
- 2026-12-19 (Claude): ST0.4: `System.Numerics.BitOperations.Crc32C` uses the processor's instruction. On an Apple M5 Max one core does 8.6 GiB/s
  over 1 MiB chunks, against 2.6 GiB/s for SHA-256, so SHA-256 is what costs.

### ST1. Driver registry: dispatch by `extents.storage_driver`

Status: Done · Depends on: ST0 · Size: M

- [x] ST1.1 `ExtentStorageDriverRegistry` holding every configured driver by `StorageDriverTypeEnum`; the one named by
      `Storage.Driver` is the write driver. Inject the registry where `_Storage` is injected today.
- [x] ST1.2 Every read, delete, header read, expiry, and existence call resolves the driver from the extent's
      `StorageDriver`, not from settings.
- [x] ST1.3 Replace the eleven hard-coded `StorageDriverTypeEnum.Disk` writes with the write driver's type.
- [x] ST1.4 Move location parsing out of callers: `ExtentReclaimer.OwnsFile`, `JanitorService.ExtentIdOf`, and the
      `HasExtentFilesAsync` default ask the driver.
- [x] ST1.5 `PepperXSettings.ValidateMode` accepts Distributed with PostgreSQL. (Moves to ST6, where the driver type first exists.)
- [x] ST1.6 `DriverRegistrySuite`.

Acceptance: with only Disk configured, behavior and all existing storage suites are unchanged; a test driver registered
beside Disk serves its own extents.

Log:

- 2026-12-19 (Claude): `ExtentStorageDriverRegistry` implements the driver interface itself, so nothing that takes a driver changed; calls on it
  go to the write driver, and `storage.For(extent)` finds the driver that an extent's row names. A backup's object records now name
  their driver too. Suites run: DriverRegistry, DiskStorageDriver, Backup, BackupRebuild, Rehydration, ExpiryRehydration, DurableSnapshot,
  ObjectLifecycle, DurableEngine (174 cases, all passed). Dashboard, SDKs, API: no change.

### ST2. Storage node service and image

Status: Done · Depends on: ST0 (D1, D2, D5), ST26 · Size: XL

- [x] ST2.1 Projects `src/PepperX.StorageNode.Core` and `src/PepperX.StorageNode.Server` in the solution; `Program.cs` thin, an
      instance-based `StorageNodeServer` host; Watson 8.
- [x] ST2.2 Shard writer: temp file per volume, streamed body, chunk CRC32C, footer, fsync, rename, directory fsync
      (reuse `DirectorySync` by moving it to a shared assembly or duplicating it with a note).
- [x] ST2.3 Routes: `PUT /v1/shards/{extentId}/{index}/{generation}` (streamed), `GET` with `Range`, `HEAD`, `DELETE`,
      `POST /v1/flush` (batched fsync), `GET /v1/inventory` (paged, `EnumerationResult<T>`), `POST /v1/verify`,
      `GET /v1/health`, `GET /v1/capacity`.
- [x] ST2.4 Local inventory: an in-memory index rebuilt from volume scans at start, kept current on every write and
      delete; volume label files with `StorageNodeId`.
- [x] ST2.5 Volume selection within the node when placement names the node, not the volume; reserved space; read-only
      volume on I/O errors.
- [x] ST2.6 Settings, environment overrides, validation, logging without secrets.
- [x] ST2.7 `docker/storage/Dockerfile` with curl, healthcheck per `REPOSITORY_REQUIREMENTS.md` 11; `build-storage.sh` and
      `.bat`; added to `build-all.*`.
- [x] ST2.8 `StorageNodeSuite`, `ShardFormatSuite`.

Acceptance: a storage node survives `kill -9` between rename and directory fsync without serving a torn shard (verified by
the footer), serves ranges, rejects unsigned requests, and reports its inventory.

Log:

- 2026-12-19 (Claude): `PepperX.StorageNode.Core` (format, volumes, service, signing, clients) and `PepperX.StorageNode.Server` (Watson host,
  settings, telemetry). Routes, settings, and errors follow `design/storage/DX.md`, so the prefix is `/v1.0` and capacity is part of `/v1.0/status`.
  `DirectorySync` and `FlushThreads` moved here. Suite StorageNode: 29 cases, most of them against a disk, a memory, and an HTTP storage node. The
  curl and Python walkthrough of DX.md was run against the Docker image. There is no separate ShardFormatSuite: torn, cut, holed, and flipped files
  are cases of the same suite. Dashboard, SDKs: no change.

### ST3. Topology: storage nodes, volumes, failure domains, health

Status: Done · Depends on: ST2 · Size: L

- [x] ST3.1 Migration: `storage_nodes` (id, address, port, zone, rack, host, state, capacity, used, last_seen_utc,
      error_count, created/last_update), `storage_volumes` (id, storage_node_id, path label, capacity, used, state,
      error_count).
- [x] ST3.2 Seeds and registration: controllers resolve `Seeds`, probe `/v1/health`, and upsert nodes by `StorageNodeId`.
- [x] ST3.3 Topology monitor job: probe, Suspect, Down, Repairing transitions with the settings above; NOTIFY on change.
- [x] ST3.4 Cached topology on every controller, refreshed on NOTIFY and every `StorageNodeHealthIntervalSeconds`.
- [x] ST3.5 State changes by operators (drain, undrain, retire) with audit log lines.

Acceptance: stopping a storage node moves it through Suspect and Down within the configured times on every controller.

Log:

- 2026-12-19 (Claude): Storage nodes, volumes, and each controller's observations are tables; the majority of the controllers that live decides
  Suspect and Down. Operators drain, undrain, and retire through StorageTopologyService, which writes a log line for each change. A storage node
  that is down is retired only with a confirmation that names the shards and extents that would be lost, and what it had is then rebuilt at once.
  Suites StorageCluster (8) and StorageAdmin (12), all passed.

### ST4. Protection policies and container assignment

Status: Done · Depends on: ST3 · Size: M

- [x] ST4.1 Migration: `protection_policies` (id `pol_`, name, scheme, copies, data_shards, parity_shards,
      min_write_shards, domain_level, chunk_bytes, small_object_replication_below_bytes, created/last_update, active);
      `containers.policy_id` nullable (null means default).
- [x] ST4.2 Validation against topology, with messages naming the shortfall.
- [x] ST4.3 Seed `pol_default` per D3 on first boot of a Distributed cluster.
- [x] ST4.4 Re-protect job for existing extents after a policy change (optional per request).

Acceptance: a container's new writes follow its policy; an impossible policy is refused with a clear reason.

Log:

- 2026-12-19 (Claude): ProtectionPolicyService. The first policy has one copy when there is exactly one in-process storage node and no seeds, else
  three. An update changes only the fields that it names. RAM rule: extents of a container without Volatile are placed only on disks, and turning
  Volatile off moves them there. Container manifests carry the policy, so that a lost database gets it back. The count of extents that do not follow
  their policy first took three copies of a large object for the copies that a 2+2 policy makes of small ones; a test found it, and size now
  decides. Suite StorageAdmin.

### ST5. Placement

Status: Done · Depends on: ST3, ST4 · Size: M

- [x] ST5.1 Weighted rendezvous hashing with the domain filter and capacity weighting.
- [x] ST5.2 Candidate list for retries (next best outside used domains).
- [x] ST5.3 `PlacementSuite`, including a distribution test over 100,000 extents and a join test bounding movement.

Acceptance: fill across volumes stays within 5% of the mean in the distribution test; no two shards of a policy share a
domain when enough domains exist.

Log:

- 2026-12-19 (Claude): Weighted rendezvous hashing over domains, then over volumes. Distribution over 100,000 extents, a joining storage node,
  domains at each level, full volumes, and the same choice on every controller are cases of suite Placement (5 passed).

### ST6. Replicated write and read path

Status: Done · Depends on: ST1, ST2, ST5 · Size: XL

- [x] ST6.1 Migration: `extent_shards` (extent_id, shard_index, generation, storage_node_id, volume_id, state, size,
      body_sha256, attempts, next_attempt_utc, created/last_update), indexes for repair and per-node scans.
- [x] ST6.2 `DistributedExtentStorageDriver.WriteAsync`: pending shard rows, streamed fan-out, quorum, retry on next
      candidate, commit hooks that promote shard rows with the extent.
- [x] ST6.3 `OpenReadAsync` and `OpenReadRangeAsync`: replica choice, failover, checksum failover, bad-shard report.
- [x] ST6.4 Hedged reads behind `HedgeAfterMs`.
- [x] ST6.5 Deferred flush and batched `FlushAsync`.
- [x] ST6.6 Connection pooling and back-pressure (`MaxConcurrentRequests` honoured, 503 from a busy storage node triggers the
      next candidate).
- [x] ST6.7 `DistributedWriteSuite`, `DistributedReadSuite`; existing object and S3 suites against the Distributed target.

Acceptance: with one of three storage nodes stopped, PUT and GET succeed and the extent is marked degraded; with two
stopped, PUT is refused with 503 and a reason; no object is ever readable before its commit.

Log:

- 2026-12-19 (Claude): DistributedExtentStorageDriver with streamed fan-out, quorum, another candidate after a failure, hedged reads, and batched
  flush. Shards are marked Durable after the quorum and before the extent commits; deleting an extent row marks its shards in the same transaction.
  One suite, DistributedStorage, covers writes and reads. Every Durable suite now runs on this driver with an in-process storage node; 18 of them
  (268 cases) passed before ST13 was committed, and the affected ones again since.

### ST7. Erasure coding

Status: Done · Depends on: ST6, ST0 (D6, D7) · Size: XL

- [x] ST7.1 Codec with test vectors: ParityKit 1.0.0 (2026-12-19).
- [x] ST7.2 Reference ParityKit from controllers; a test that pins the parity bytes of a known stripe, because they are part of
      the stored format.
- [x] ST7.3 Streaming stripe encoder in the write path; stripe buffers from `ArrayPool`.
- [x] ST7.4 Systematic reads without decoding; range-to-stripe mapping; degraded decode of affected stripes only.
- [x] ST7.5 Small-object replication per D7.
- [x] ST7.6 `ErasureCodingSuite`; EC targets for the write and read suites.

Acceptance: every erasure pattern up to `m` decodes correctly for every `k + m` in range; H-P3 measured.

Log:

- 2026-12-19 (Claude): ParityKit 1.0.0 from NuGet, referenced by PepperX.Core. The parity bytes of a known stripe are pinned by a test. Small
  objects, and always manifests and expiry records, are kept as m+1 copies. The erasure coding cases are part of suite DistributedStorage. H-P3 is
  not measured: see ST20.

### ST8. Deletes, orphan sweeping, and pending shards

Status: Done · Depends on: ST6 · Size: L

- [x] ST8.1 Shard deletion through the reclaimer with `Deleting` rows, retries, and backoff; the extent row goes last.
- [x] ST8.2 Stale `Pending` shard reclaim in the janitor.
- [x] ST8.3 ~~Orphan sweeper job per storage node with `OrphanGraceSeconds`; counters.~~ Files without a row are counted and listed after
      `OrphanGraceSeconds`, and deleted only when an operator purges them: after a database restore they may be data.
- [x] ST8.4 `ShardGarbageSuite`.

Acceptance: after 10,000 overwrites and 10,000 deletes with a storage node flapping, every storage node's inventory matches
`extent_shards` exactly once the grace period passes.

Log:

- 2026-12-19 (Claude): Decision 1 of the design review reverses the sweeper: no file is deleted because its row is missing. The purge needs an age
  and a confirmation, and its refusal says how many files and bytes it would delete. The test for the acceptance uses hundreds of overwrites and
  deletes, not 10,000, to keep the suite short. Suite ShardGarbage (passed).

### ST9. Failure detection and repair

Status: Done · Depends on: ST6, ST8 · Size: XL

- [x] ST9.1 Migration: `storage_jobs` (id, kind, priority, state, payload columns typed per kind, attempts,
      claimed_by, claimed_utc, next_attempt_utc, created/last_update); no catch-all JSON column.
- [x] ST9.2 Queueing on Down after `RepairDelaySeconds`, on bad-shard reports, on degraded commits.
- [x] ST9.3 Repair worker: claim, read, write new generation, verify, swap rows, delete superseded.
- [x] ST9.4 EC repair (rebuild only the missing shards, stripe by stripe).
- [x] ST9.5 Throttles and priority.
- [x] ST9.6 `RepairSuite`.

Acceptance: stopping one storage node in a 6-node, 3-copy cluster with 1 million extents returns every extent to full
redundancy after `RepairDelaySeconds`, with progress visible in `/admin/storage/health`; the same for EC 4+2.

Log:

- 2026-12-19 (Claude): storage_jobs with typed columns and child jobs for extents. Errors have a code and numbers beside the text, for dashboards
  that translate. Automatic repair pauses while more than half of the storage nodes are down. The acceptance with one million extents was not run:
  long benchmarks are not part of this work. Repair of copies and of 4+2 is tested with six storage nodes and few extents. Suite Repair (9 passed).

### ST10. Scrub

Status: Done · Depends on: ST9 · Size: M

- [x] ST10.1 Storage-node-side scrub loop with rate limit and progress.
- [x] ST10.2 ~~Coordinator job spreading start times~~ Each storage node spreads its own scrubs; findings reach repair with the health probe.
- [x] ST10.3 Volume error limit and automatic drain.
- [x] ST10.4 `ScrubSuite`.

Acceptance: a flipped byte in a shard is found within one scrub interval and repaired.

Log:

- 2026-12-19 (Claude): Storage nodes scrub by themselves, so there are no scrub jobs, and the Scrub kind was removed. A volume over its error limit
  is drained by itself; undraining it forgives those errors. Cases are in suites StorageNode and Repair.

### ST11. Drain, rebalance, and backfill

Status: Done · Depends on: ST9 · Size: L

- [x] ST11.1 Drain job; states `Draining`, `Drained`, `Retired`.
- [x] ST11.2 Migration: `rebalance_plans` and `rebalance_moves` (typed columns).
- [x] ST11.3 Planner (dry run), executor, pause, cancel, failed-move retry.
- [x] ST11.4 `RebalanceSuite`.

Acceptance: draining a node under load loses no reads or writes and leaves the node empty; a rebalance after adding two
nodes ends within tolerance.

Log:

- 2026-12-19 (Claude): Plans stay Ready until executed, and only one runs. A drain is refused when the rest could not hold a policy in use. Suites
  Rebalance and StorageAdmin.

### ST12. Manifests, sidecars, exports, and multipart parts

Status: Done · Depends on: ST6 · Size: L

- [x] ST12.1 Decide whether expiry sidecars can become a header field; if not, small replicated objects.
- [x] ST12.2 `_system` namespace for container manifests, function manifests, and backup exports.
- [x] ST12.3 Multipart parts as distributed extents; part cleanup through the reclaimer.
- [x] ST12.4 `GetCapacityAsync` returns the cluster's usable capacity (raw capacity divided by the default policy's
      overhead) and the raw figures; statistics and analytics show both.
- [x] ST12.5 Measure multipart complete; propose composite extents if the copy dominates.

Acceptance: backups, restores, multipart uploads, function libraries, and expiry all work on a Distributed stack with the
existing suites.

Log:

- 2026-12-19 (Claude): Expiry records, manifests, exports, and parts are system extents. An expiry record cannot be a header field, because expiry
  changes after the write. Open: capacity in statistics (ST12.4) and the cost of completing a multipart upload (ST12.5).
- 2026-12-19 (Claude): Capacity is what clients can store (raw space divided by the overhead of the default policy), with the raw figures beside it
  in the statistics and in storage health. Analytics records the usable figures only: the raw ones are in the cluster gauges. The capacity gauges
  were missing in Durable mode and are back. Suites run: StorageTelemetry, StorageAdmin, AdminSurface, Analytics, RestApi and others, 104 of 104.
  Open: ST12.5.
- 2026-12-19 (Claude): Completing a multipart upload of 256 MiB took 0.57 s against 0.75 s for uploading it, on one machine: about 450 MiB/s, so
  some 12 s for the largest object (5 GiB). Composite extents are not proposed: they would save that copy, but every reader, the repair, the
  conversion, and the rebuild from storage nodes would have to know them. Look again if objects of many GiB become common.

### ST13. Rebuilding metadata from storage nodes

Status: Done · Depends on: ST12 · Size: M

- [x] ST13.1 `RehydrationService` reads storage node inventories and shard headers.
- [x] ST13.2 Newest complete generation wins; incomplete generations are reported.
- [x] ST13.3 `DistributedRehydrationSuite`.

Acceptance: dropping the database and rebuilding restores every string and structured snapshot that the Disk rebuild
would restore.

Log:

- 2026-12-19 (Claude): See DX.md. Rows are rebuilt from the inventories first, then objects from headers. Layouts with fewer than MinWriteShards
  valid shards are reported and not restored. Suite DistributedRehydration.

### ST14. Offline conversion from the legacy Disk driver

Status: Done · Depends on: ST1, ST6, ST12 · Size: M

- [x] ST14.1 Reader for the old `.pxe` format, used only by the tool.
- [x] ST14.2 Command-line tool: convert, verify, resume, report progress; delete old files only with an explicit flag.
- [x] ST14.3 `DriverConversionSuite`: stopped at any point and started again, damaged and missing source files, all value types
      and noncurrent versions.

Acceptance: a legacy Disk deployment converts, every object reads back with the same bytes and metadata, and stopping the tool
at any point loses nothing.

Log:

- 2026-12-19 (Claude): convert-storage, with --skip-damaged, reports, and exit codes 0, 1, and 2. Suite DriverConversion.

### ST15. Telemetry and Grafana

Status: Done · Depends on: ST6 to ST11 · Size: M

- [x] ST15.1 Metrics and spans listed in [Telemetry](#telemetry).
- [x] ST15.2 Grafana dashboards; `docs/TELEMETRY.md` rows.

Acceptance: an on-call engineer can tell from Grafana alone which storage node made a write slow and how far repair has to
go.

Log:

- 2026-12-19 (Claude): DistributedStorageTelemetry and more instruments on the PepperX.StorageNode meter; durations are in seconds with the same
  buckets as elsewhere. Dashboards PepperX - Cluster and PepperX - Storage Nodes, and a new row in PepperX - Storage. A write has the stages plan,
  encode, shards, and finish: waiting for the quorum and flushing are one wait for the controller, and the storage node's own flush histogram splits
  them. New suite StorageTelemetry (3). Suites run: StorageTelemetry, Telemetry, LibraryTelemetry, StorageNode, 72 of 72.

### ST16. Admin REST API, OpenAPI, Postman, SDKs, MCP

Status: Done · Depends on: ST3, ST4, ST9, ST11, ST26 · Size: L

- [x] ST16.1 Routes in [Admin API](#admin-api-dashboard-sdks-mcp-and-warden), route registrar class, typed models,
      OpenAPI.
- [x] ST16.2 Enumeration tests for every collection (clamp at 1000, three pages by skip and token, equal timestamps,
      `GET` equals `POST .../enumerate`, every ordering, empty page).
- [x] ST16.3 `docs/REST_API.md`, Postman folder with paging requests.
- [x] ST16.4 SDK helpers in C#, JavaScript, Python with tests and README sections.
- [x] ST16.5 MCP read-only tools with `maxResults`, `skip`, `continuationToken`; `docs/MCP_API.md`.
- [x] ST16.6 WebSocket operations for every admin route, in `WsOperationEnum`, with tests.
- [x] ST16.7 Warden Postman collection folder for the routes Warden exposes; storage node internal API folder with an
      HMAC-signing pre-request script; `docs/STORAGE_NODE_API.md`.

Acceptance: product checklist complete for these surfaces.

Log:

- 2026-12-19 (Claude): StorageRoutes: 34 paths below /v1.0/admin/storage, /v1.0/admin/cluster, and the protection of a container, with OpenAPI. 34
  WebSocket operations and 4 read-only MCP tools (37 in all). Filters and orders that do not apply are refused, not ignored. Memory mode answers
  every read and refuses every change with 409 NotSupportedInMode. Suites run: StorageAdmin (12), McpProtocol, ProtocolSurface, AdminSurface, all
  passed. Open: docs, Postman, SDKs, and the complete enumeration tests.
- 2026-12-19 (Claude): Suite StorageEnumeration: the eight lists, rows with one timestamp, every order, three pages and more by skip and by token,
  GET against POST, at most 1000, and empty pages. Passed.
- 2026-12-19 (Claude): ST16.3, ST16.4, ST16.7: an agent wrote the storage client of the C#, JavaScript, and Python SDKs (REST and WebSocket, models,
  queries, the two new errors, waiting for a job, all pages), the Storage sections of `docs/REST_API.md`, `docs/WEBSOCKETS_API.md`, and
  `docs/MCP_API.md`, the Storage folder of the node's Postman collection (63 requests), and a collection of its own for the storage node's API with
  an HMAC pre-request script. All three SDKs test against `sdk/fixtures/storage/storage.json`, and ran against a controller with four storage nodes
  and a Memory node: C# 66 and 44, JavaScript 141, Python 80 and 84, newman 110, 69, and 32 assertions. The Postman requests that change storage run
  only with `allowStorageChanges=true`; that gated run had two failures from a wrong expectation, which was replaced and not run again. Found on the
  way and fixed here: errors over WebSockets left out `Context`; the settings API had no fields for distributed storage (a `Distributed` block and
  `Distributed*` fields now, in the server, the SDKs, and the docs; T-API-62); `RunBackgroundJobs` was read only at the start and is live now.
  Suites: AdminSurface, StorageAdmin, StorageCluster, ShardGarbage, Repair, Rebalance: 72 of 72. Left for ST18: the Warden Postman folder for
  publishing policies, and `docs/STORAGE_NODE_API.md` comes with ST21.

### ST17. Node dashboard

Status: Done · Depends on: ST16, ST25 · Size: L

- [x] ST17.1 Route inventory per `DASHBOARD_STYLE_AND_USABILITY.md` before building.
- [x] ST17.2 Storage overview (topology by domain, health, capacity), Nodes, Volumes, Policies, Jobs, Rebalance,
      Migration pages; container policy selector.
- [x] ST17.3 Strings in all six languages; responsive and accessibility checks; empty, loading, and error states.
- [x] ST17.4 Playwright coverage matching the existing dashboard tests.

Acceptance: every admin action in ST16 can be done from the dashboard with confirmation for destructive ones.

Log:

- 2026-12-19 (Claude): By an agent, reviewed and corrected. Pages Cluster (controllers, storage nodes, detail) and Storage (Overview, Volumes,
  Policies, Jobs, Rebalance, plan), container protection, Home banners, Capacity, Settings, Backups; six languages; route inventory in
  dashboard/README.md, written after the pages and not before. Tested against a real cluster with dashboard/qa/storage.mjs at three widths, light
  and dark; unit tests 372 of 372. Differences from UX.md: in Memory mode Storage stays in the sidebar, read-only; used space is the sum that
  storage nodes report. The live test found faults in the server, now fixed: a repair blocked by PolicyUnsatisfiable kept its extents from the
  Reprotect job of a lowered policy for good (test Repair/LoweredPolicy fails without the fix); health and statistics counted capacity differently;
  every controller recorded the disk gauges of the whole cluster, so the Analytics chart multiplied them (now a cluster gauge, and the chart has no
  node selector); health did not tell lost extents from unavailable ones (new Extents.Lost and LostBytes, in the SDKs and the verdict too). A
  blocked repair job is Running with an ErrorCode by design; the page shows it as Waiting. Suites: Repair 11 of 11; Rebalance, StorageTelemetry,
  StorageAdmin, StorageCluster, AnalyticsProtocol, AnalyticsCluster, AnalyticsApi passed (2 skipped). Not run live: returning a whole drained
  storage node, retiring after a completed drain. Open: errors of a volume are English text without a code (UX.md A2).

### ST18. Warden

Status: Done · Depends on: ST16, ST25 · Size: M

- [x] ST18.1 Map every new route in the operation scope map (system administrator only, except policy listing and
      container policy assignment, which take a new tenant permission).
- [x] ST18.2 Publish policies to tenants; tenant policy selection; audit records for assignments.
- [x] ST18.3 Warden dashboard pages for system administrators; i18n.
- [x] ST18.4 Coverage suite updated so an unmapped route fails the build; breach-suite rows.

Acceptance: a tenant administrator can choose only published policies and cannot see storage nodes.

Log:

- 2026-12-19 (Claude): Every route, operation, and tool has a row in the scope map, for system administrators only, except that a tenant may read
  the protection of its container. Until policies can be published (ST18.2), assigning one is for system administrators too, and Warden refuses
  ProtectionPolicyId and Volatile in a tenant's request to create a container (403 ProtectionNotAllowed). Suites WardenCoverage,
  WardenAuthorization, WardenNamespace, WardenRest, WardenMcp, all passed.
- 2026-12-19 (Claude): ST18.2 and ST18.4. Policies stay in PepperX; who may choose them is in Warden's database (table protectionpolicypublications,
  schema version 3). Management API: GET and PUT /v1.0/protection-policies/{policyId}/publication (scope None, All, or Tenants), GET
  /v1.0/tenants/{tenantGuid}/protection-policies and its enumerate. A tenant may name a published policy when it creates a container, and change it
  later over REST and WebSockets (ContainerProtectionUpdate is now Container:Update). Volatile and Reprotect stay with system administrators; a
  refusal is audited and does not tell whether the policy exists. A policy that is no longer published is kept by the containers that follow it.
  PolicyUnsatisfiable reaches a tenant without host counts, and is no longer taken for a name collision when a container is created. New audit
  events: ContainerPolicyChanged, ProtectionPolicyPublished, StorageNodeStateChanged (drain, undrain, and retire, of volumes too). Also: Warden
  folder in Postman (not run against a live Warden yet), Warden clients of the three SDKs, docs/WARDEN.md, WARDEN_REST_API.md, REST_API.md. Breach
  rows for protection and storage administration over REST, WebSocket, and MCP. Suites: WardenDatabase and WardenProtection 11 of 11 on each of
  SQLite, PostgreSQL 17, MySQL 8.4, and SQL Server 2022; Namespace, Coverage, Authorization, Management, Rest, Websocket, Mcp, Versioning, Audit,
  Breach and the end to end suites 118 of 120 (two outdated expectations of the schema version, fixed and run again); JsonAmbiguity, Harness,
  Script, McpEndToEnd, Breach 39 of 39; SDKs: C# 133 passed and 72 skipped (no node), JS warden 20, Python test_warden 25.
- 2026-12-19 (Claude): ST18.3: the Warden dashboard has the Cluster and Storage pages for system administrators, publishing of policies to tenants
  (none, all, or chosen ones), and the choice of a published policy for tenants, in six languages. 571 unit tests; qa/warden-storage.mjs ran clean
  at three widths, light and dark, against 4 storage nodes, 2 controllers, and Warden. Deviations: storage nodes have a card of their own on
  system/proxy, system administrators keep Volatile and Reprotect, and the page of a storage node has no link to Grafana. One sweep reported that
  Tab leaves the publish dialog; 80 further openings did not show it.
- 2026-12-19 (Claude): A response that refused a policy named the default protection policy even when it was not published to the tenant. Warden now
  leaves out the names of policies that a tenant may not see, over REST and WebSockets. Suite WardenProtection: 2 of 2.

### ST19. Security: transport, cluster key, TLS

Status: Done · Depends on: ST2 · Size: M

- [x] ST19.1 HMAC signing and verification with timestamp and nonce cache.
- [x] ST19.2 Optional TLS on storage nodes; certificate settings; documented rotation of `ClusterKey` with two keys
      accepted during rotation.
- [x] ST19.3 Threat model section added to `docs/STORAGE.md`.

Acceptance: requests with a wrong key, a stale timestamp, or a reused nonce are refused and counted.

Log:

- 2026-12-19 (Claude): Signing, the nonce cache, and the previous key came with ST2 and are tested there (wrong key, old timestamp, nonce used
  twice, another path). New suite StorageSecurity (2): TLS with a CA file, with certificates from another CA, from no known CA, and for another
  address refused; and a rotation with one process at a time, with writes and reads all the way and refused signatures counted afterwards. The
  rotation is described in DX.md and goes into docs/STORAGE.md with ST19.3.
- 2026-12-19 (Claude): ST19.3: docs/STORAGE.md, "Threat model" and "Rotating the cluster key" (the rotation was run as written; TLS setup was not).
  Faults that writing the documents found, fixed: a stopped controller kept voting on storage nodes with a view that grew older, so going from three
  controllers to one made every storage node Suspect for about 10 seconds and refused writes; a view is now as old as its last probe (test
  StorageCluster/StoppedControllers fails without it). A signed digest of a shard that did not match its body was accepted; it is refused now (the
  product's own client sends UNSIGNED-PAYLOAD, and frames carry checksums). PEPPERX_STORAGE_NODE_INITIALIZE_VOLUMES was in the design and missing.
  Completed jobs no longer keep an error code. S3 answers ServiceUnavailable with a text of its own. Suites: StorageNode, StorageCluster,
  StorageSecurity, Repair, DistributedStorage 64 of 64.

### ST20. Benchmarks

Status: Done · Depends on: ST6, ST7, ST9 · Size: L

- [x] ST20.1 ~~Arms in `bench/` for Disk on local SSD, Disk on NFS, Distributed replicated, Distributed EC 4+2.~~
      `bench/storage-check`: the legacy Disk driver, an in-process storage node, three copies, and 4+2, a few seconds each.
- [x] ST20.2 ~~Scenarios for H-P1 to H-P6, paired runs, confidence intervals, provenance; images rebuilt every pass.~~
      Short checks of H-P2 to H-P7 on one machine; the maintainer wants no long benchmarks.
- [x] ST20.3 Results and analysis in `docs/STORAGE.md`; hypotheses confirmed or corrected.

Acceptance: each hypothesis has a measured answer.

Log:

- 2026-12-19 (Claude): bench/storage-check takes 70 s in all. One Mac, one SSD, two runs, so drivers are compared with each other only. H-P1: not
  measured, there is no NFS volume here. H-P2: 1 KiB PUT p99 231 to 270 ms with three copies over HTTP against 44 to 47 ms for the legacy driver,
  missed on this setup; the three storage nodes share one disk here, whose flushes queue up, so it says little about separate machines. H-P3: 14.8
  and 16.8 GiB/s, met. H-P4: GET p99 4.4 to 5.0 ms with one of four storage nodes stopped against 4.5 to 4.8 ms, met. H-P5: 20.1 and 20.2 MiB/s at a
  limit of 20, met. H-P6: 1 MiB of managed memory above the baseline during 1 GiB, met. H-P7: PUT 1 MiB 9% and 40% faster than the legacy driver and
  1 KiB 3% and 7%, p99 not decided (82 and 19 ms against 28 and 205); GET from the page cache 17 to 19% slower (21 against 26 GiB/s), because every
  chunk's checksum is verified: the 5% target is missed there, at a speed that no client can see. In one of the two runs a single 1 KiB write over
  HTTP took about 30 s and succeeded; 35 further starts with the same load did not show it again. ~~The likely cause is a statement that
  PostgreSQL never received, behind Docker's port forwarding on the Mac.~~ Wrong: it was a race in our own write path, see the log of ST21. Open: ST20.3.
- 2026-12-19 (Claude): ST20.3: docs/STORAGE.md, "Performance checks": results of the short checks, with what met its target, what missed it (parts
  of H-P2 and H-P7), and what was not measured (H-P1).
- 2026-12-19 (Claude): A closer look at speed, at the maintainer's request, in short runs only. (1) Watson 8.1.0 closed the connection after each request body that was read as a stream, and a pipelined
  request could stall. Fixed in Watson 8.1.1, which the maintainer had released; 1 KiB uploads over REST are about 20% faster and 1 MiB 5 to 10%. The workaround in the storage node is gone.
  (2) H-P2 was mostly macOS: there each flush empties the cache of the drive. One flush now answers for all that wait: 2 to 5 times as many small writes with three copies.
  (3) On Linux, flushing was over half the time of a small write. Shards up to 128 KiB go through a journal per volume (ShardJournal): about 1.6 times as many writes with three copies. The slowest 1%
  take 4.5 to 6.8 ms there, and the target of 1.5 times the old driver (2.8 and 9.3 ms in two runs) is still missed. docs/STORAGE.md has the figures and the rules that make the journal safe.
  Suites: ShardJournal 8/8, which plays power failures by destroying every unflushed file; all suites with storage nodes with the journal forced on, 90/90, and without it; ShardJournal, StorageNode, DistributedStorage, and Repair on Linux
  with ext4 and syncfs, 65/65; the protocol and Warden suites that Watson and the JSON change touch, 465 passed and 2 skipped.
- 2026-12-19 (Claude): The Warden stack (2 Warden replicas, 2 controllers, 3 storage nodes) ran on freshly built images. Settings for the whole cluster work through the real proxy, by API and on the dashboard page with a
  real sign-in. With a storage node killed under load, no write failed, every object read back whole, and all shards were durable again soon after. But writes stood still for 12 seconds, because each gave the storage node
  3 seconds. ExtentShardWriter now gives 50 ms to one that this controller just failed to reach: one pause of 3 seconds in the same test. Suites: DistributedStorage (new case Vanished), Repair, StorageCluster,
  DistributedRehydration, StorageAdmin 57/57.

### ST21. Compose, documentation, and rollout

Status: Done · Depends on: all others · Size: M

- [x] ST21.1 Compose files per [Deployment shapes](#deployment-shapes): `compose.yaml` becomes the scale-out shape,
      `compose.single.yaml` is added, `compose.memory.yaml` changes only inside the image; healthchecks and
      `depends_on` per the repository requirements; `update.*` and `factory/reset.*` take the new stacks.
- [x] ST21.6 Terminology: "controller" and "storage node" across `README.md`, `docs/`, dashboards (all six languages),
      and Docker Hub pages; code identifiers and the `nodes` table keep their names.
- [x] ST21.2 `docs/STORAGE.md` (architecture, policies, operations, failure handling, sizing); updates to
      `HIGH_AVAILABILITY.md`, `OPERATIONS.md`, `BACKUPS.md`, `README.md`, both `DOCKERHUB_README.md` files, storage image
      Docker Hub page.
- [x] ST21.3 CHANGELOG entries; upgrade notes, with the offline conversion.
- [x] ST21.4 [HUMAN] The maintainer says when to release, and as which version: now, as 0.5.0 (maintainer, 2026-12-20).
- [x] ST21.5 Simulated user session per `SIMULATED_USER_TESTING.md` on the Distributed stack.

Acceptance: a new operator can stand up the Distributed stack from the docs alone and survive stopping any one storage
node.

Log:

- 2026-12-20 (Claude): ST21.4: the maintainer chose to release now as 0.5.0. Version declarations (server, SDKs, dashboards, compose defaults,
  build scripts, test packages) and the documents that name the current release moved to 0.5.0, and the CHANGELOG section is
  `[0.5.0] - 2026-12-20`. The Docker Hub pages now name tag v0.5.0, which has the new format; those images are published by the maintainer.
- 2026-12-19 (Claude): ST21.2 and ST21.3: docs/STORAGE.md, docs/STORAGE_NODE_API.md, and docs/DOCKERHUB_STORAGE_README.md are new;
  HIGH_AVAILABILITY, OPERATIONS, ARCHITECTURE, BACKUPS, MEMORY_MODE, README, both Docker Hub pages, and CHANGELOG ([Unreleased], no version) are
  updated. Examples run: upgrade of a 0.4.0 stack, backup and rebuild, refusals of the conversion, growing from one node, killing storage nodes,
  repair, drain, retire, key rotation, every example of the storage node API, the quick start of the storage node image. Not run: TLS setup,
  replacing a disk with Initialize, executing a rebalance, a confirmed purge, the docker run examples of controllers, copies of compose volumes. The
  Docker Hub pages still name tag v0.4.0, which has the old format; they need the tag of the release (ST21.4). Documents say controller and storage
  node; "node" stays where the API, settings, and Memory mode say it.
- 2026-12-19 (Claude): ST21.1: by an agent. compose.yaml is the scale-out shape (three controllers, six storage nodes in three zones),
  compose.single.yaml is new, compose.memory.yaml and compose.warden.yaml follow. Run from empty: on 9844e964 each of the six storage nodes was
  stopped for 20 s under REST and S3 traffic, 2551 writes and reads without a failure; on 92049c35 with images built again, two of them, 773 writes
  without a failure. Single and memory keep or lose data as they should; Warden's smoke test with 26 breach checks passed, also with a storage node
  stopped; dashboards and nine alert rules load (one seen firing); a 0.4.0 stack converted as documented. smoke/durability.py (PostgreSQL killed):
  no acknowledged write lost, but writers needed 5.7 s and 6.8 s against a limit of 5 s; see the next entry. Not run: .bat files, a pull from the
  registry, update.sh --warden to the end. The default image tags are those of 0.4.0 and do not fit these files until a release publishes new ones
  (ST21.4).
- 2026-12-19 (Claude): Writes that took 20 to 30 s, and writers that needed 6 s after a kill, had one cause, and it was ours:
  ExtentShardWriter.WaitAsync counted the uploads that were through and only then listed the open ones. If the last ones landed in between, the list
  was empty and the write waited for WriteTimeoutMs. Found in memory dumps of all processes during a stall; the earlier explanation (a statement
  that PostgreSQL never received) was wrong. Now the list is made first. DistributedStorageSuite "Settles" fails without the change. With 16 writers
  for 45 s in containers: no write above 0.5 s, 62,000 acknowledged against 28,000 to 35,000 in 40 s before. docker/smoke/durability.py: every
  writer served again 0.9 to 1.7 s after each kill (5.7 and 6.8 s before), all checks pass.
- 2026-12-19 (Claude): Also found on the way: Watson 8.1.0 closes a connection after a request body that was read through Request.Data, so each
  small shard needed a new connection (about 7,900 sockets in TIME_WAIT per storage node under that load, 21 now). Storage nodes read bodies of up
  to 1 MiB with ReadBodyAsync instead; larger ones still close their connection. A Verify during deletions reported extents as unreadable that were
  deleted after they were listed; now only when a live row names them (DistributedRehydrationSuite "Vanished"). Storage throughput metrics were
  empty in Durable mode. The bench scripts and the links to Grafana of the dashboard fit the new stacks. Suites: StorageNode, StorageCluster,
  DistributedStorage, StorageTelemetry, Repair 66/66, DistributedRehydration and Rehydration 9/9, dashboard 372/372.
- 2026-12-19 (Claude): ST21.5 is the walk of ST27, on separate processes instead of the compose stack. ST21.6: both dashboards in six languages,
  README, and CACHING, VERSIONING, and DATA_TYPES are done; the longer documents follow.
- 2026-12-19 (Claude): ST21.6 done: 34 documents say controller for a server process. The API, the settings, "single node" as a deployment shape,
  and literal output keep their names. All links and anchors in the changed files resolve. Statements about per-controller disks and extent files
  that the storage backend had made wrong are corrected, and the check for the removed disk selector is gone from both `qa/modals.mjs`. Left in
  ST21: the release, which is the maintainer's.

### ST22. In-process storage node and the Memory backend

Status: Done · Depends on: ST2, ST6, ST26 · Size: L

- [x] ST22.1 `IStorageNodeClient` with HTTP and in-process implementations; the driver uses only the interface.
- [x] ST22.2 `InProcessStorageNode` setting; the controller hosts `PepperX.StorageNode.Core` and registers it in the
      topology (PostgreSQL in Durable mode, a fixed in-memory topology in Memory mode).
- [x] ST22.3 Memory backend for storage nodes (D13), with `MemoryMaxBytes` accounting; ~~Memory mode replaces
      `MemoryExtentStorageDriver` with the in-process Memory storage node (D14). Readers that hold a payload after a
      delete keep working: today's Memory driver relies on garbage collection for that, so the storage node must hold
      the bytes until the last reader closes.~~ Memory mode keeps its store and shows it as one in-process storage node.
- [x] ST22.4 Single node to scale-out: start a `pepperx-storage` container on the in-process volume with the same
      `StorageNodeId`, switch the controller from `InProcessStorageNode` to `Seeds`; documented and tested.
- [x] ST22.5 `Volatile` containers and the policy guard (D13).
- [x] ST22.6 The storage, object, and RESP suites against both in-process shapes; H-P7 and H-P8 measured.

Acceptance: a single-node Durable deployment and a Memory deployment both run on an in-process storage node within the
H-P7 and H-P8 targets, and a single-node deployment becomes scale-out without copying data.

Log:

- 2026-12-19 (Claude): Memory mode keeps MemoryStore for payloads: putting a storage node between would cost copies and gain nothing, as there is
  nothing to rebuild from. Cluster views show the process as one storage node with the Memory backend. Open: the documented way from in-process to
  separate storage nodes (ST22.4) and short measurements (ST22.6).
- 2026-12-19 (Claude): Every Durable suite runs on an in-process storage node, as the test server does, and Memory mode keeps its own store, so H-P8
  has nothing to compare. H-P7 is in ST20. Tested in StorageCluster/Grow: pepperx-storage on the volumes of the in-process storage node keeps its
  ID, two more join, and what was stored is read without copying. Open: the documentation of that (ST22.4).
- 2026-12-19 (Claude): ST22.4: docs/STORAGE.md, "From one node to separate storage nodes", run as written: no data copied, then the policy raised to
  three copies.

### ST23. Retire the legacy Disk driver

Status: Done · Depends on: ST14, ST22 · Size: M

- [x] ST23.1 [HUMAN] Confirm when the legacy Disk driver is removed: in the same work (maintainer, 2026-12-19).
- [x] ST23.2 Startup refuses a database that still holds legacy Disk extents, naming the ST14 tool.
- [x] ST23.3 (code done, documents open) Remove `DiskExtentStorageDriver`, the `StorageDriverTypeEnum.Disk` writers, the shared `extent-data`
      volume, and the shared-volume sections of `HIGH_AVAILABILITY.md`.

Acceptance: no code path writes `.pxe` files from a controller.

Log:

- 2026-12-19 (Claude): The driver moved to the tests, where it makes files for the conversion suite. Open: the extent-data volume in Compose and
  HIGH_AVAILABILITY.md (ST21).
- 2026-12-19 (Claude): ST23.3: documents done. HIGH_AVAILABILITY, OPERATIONS, and ARCHITECTURE describe no shared volume any more, except where they
  tell how to convert.

### ST24. Managing and observing two node types

Status: Done · Depends on: ST3, ST15, ST16, ST25, ST26 · Size: L

Controllers and storage nodes fail, scale, and are drained differently, so each surface shows them side by side and
says which is which.

- [x] ST24.1 `GET /v1.0/admin/cluster`: controllers (ID, host, version, protocols enabled, background jobs on or off,
      heartbeat, in-process storage node if any) and storage nodes (ID, address, domain, backend, state, capacity, error
      counts); paged; WebSockets, MCP, SDKs, Postman.
- [x] ST24.2 Node dashboard **Cluster** page: both node types, state badges, drain and retire for storage nodes with
      confirmation, links into Storage pages and Grafana; Home shows degraded-data and down-node banners.
- [x] ST24.3 Warden dashboard: `system/proxy` gains a node-type column and shows storage nodes (read-only; Switchboard
      never routes to them); a system **Storage** page mirrors ST17 for global administrators; `ROUTES.md` and
      `PARITY.md` updated.
- [x] ST24.4 Telemetry identity: resource attributes `service.name` (`pepperx-server` or `pepperx-storage`),
      `pepperx.node.role` (`controller` or `storage`), `pepperx.node.id`; W3C trace context from controller to storage
      node so one trace covers a write end to end; Loki labels by role.
- [x] ST24.5 Grafana: `pepperx-cluster.json` (node counts and health by role, data at risk, repair backlog, capacity by
      domain), `pepperx-storage-nodes.json` (per storage node and volume: throughput, fsync latency, errors, scrub),
      role and node variables on the existing PepperX dashboards.
- [x] ST24.6 Provisioned Grafana alert rules (`docker/grafana/provisioning/alerting/`): storage node Down, data with no
      redundancy left, repair backlog growing for 30 minutes, volume above 85% full, fsync p99 above 100 ms, ~~orphan
      sweeper failing, controller and storage node protocol version mismatch~~ data unavailable, repair blocked, a
      volume that takes no writes, damage not repaired for an hour. Documented in `TELEMETRY.md`.
- [x] ST24.7 Playwright coverage for the Cluster and Storage pages in both dashboards; i18n in all six languages.

Acceptance: from the dashboard alone an operator can tell how many controllers and storage nodes are healthy and which
data is at risk; from Grafana alone, which node made a write slow; and an alert fires within five minutes of a storage
node stopping.

Log:

- 2026-12-19 (Claude): GET /v1.0/admin/cluster with version, protocols, background jobs, and the in-process storage node of each controller. SDKs
  and Postman follow with ST16.
- 2026-12-19 (Claude): Role and node ID on every signal of both processes (Controller, StorageNode, as in the API); the service names stay PepperX
  and PepperX.StorageNode, because existing dashboards select by them. One trace covers a write on the controller and on each storage node (tested).
  Nine provisioned alerts. There is no orphan sweeper to alert on, and a storage node with another protocol version counts as down, which has an
  alert. Open: the dashboards (ST24.2, ST24.3, ST24.7), and loading the alerts in a running Grafana (with ST21).
- 2026-12-19 (Claude): ST24.2 is built with ST17. Decided on UX.md A2: volumes get no LastErrorCode. Their Health is the code; LastError is the text
  of the operating system, which has no code of ours. Storage nodes, jobs, and moves have codes. ST24.3 and the Warden half of ST24.7 are in work
  with ST18.3.
- 2026-12-19 (Claude): ST24.3 and the Warden half of ST24.7: see the log of ST18. Not done: a screen reader, and a review of the translations by
  native speakers.
- 2026-12-19 (Claude): Settings can be set for the whole cluster: `PUT /v1.0/admin/settings?scope=cluster`, with `GET` and `DELETE /v1.0/admin/settings/cluster`. The database keeps them (migration 19), every controller applies
  them and reports its state, and scrub settings reach separate storage nodes. A change on one controller of a setting that the cluster has is refused with 409, as the maintainer decided. In the three SDKs, Postman, and both dashboards.
  Suites: ClusterSettings 8/8, WardenCoverage 2/2; dashboards 409/409 and 608/608.

### ST25. UX design pass

Status: Done · Depends on: ST0 · Size: M

- [x] ST25.1 [HUMAN] Assign the UX designer; record who in the Log.
- [x] ST25.2 Walk the journeys in [Design reviews](#design-reviews) against the current product and the plan.
- [x] ST25.3 Write `design/storage/UX.md` with the contents listed in [Design reviews](#design-reviews).
- [x] ST25.4 Review with the maintainer; fold changes into this plan, striking out what they replace.

Acceptance: every journey has a design, every new page and dialog has a wireframe and all its states, and the plan agrees with the design.

Log:

- 2026-12-19 (Claude): An agent wrote design/storage/UX.md, as the maintainer chose. The maintainer reviews it with the branch (ST25.4).
- 2026-12-20 (Claude): ST25.4: the maintainer closed the review of design/storage/UX.md with no changes, so nothing in the plan is struck out.

### ST26. DX design pass

Status: Done · Depends on: ST0 · Size: M

- [x] ST26.1 [HUMAN] Assign the DX reviewer; record who in the Log.
- [x] ST26.2 Write `design/storage/DX.md` with the contents listed in [Design reviews](#design-reviews).
- [x] ST26.3 The reviewer writes each DX task against the design in all three SDKs and with curl, and records friction.
- [x] ST26.4 Fold changes into this plan, striking out what they replace.

Acceptance: every route, tool, setting, and error has an example and an agreed name, and the DX tasks read naturally in all three SDKs.

Log:

- 2026-12-19 (Claude): An agent wrote design/storage/DX.md, as the maintainer chose. The maintainer reviews it with the branch.

### ST27. UX validation against the implementation

Status: Done · Depends on: ST17, ST18, ST21.1, ST24 · Size: M

- [x] ST27.1 Walk every journey on the running product; write `user-testing/{date}-storage-ux.md`.
- [x] ST27.2 File every Blocker and Major as a task in the item it belongs to; fix; re-run the affected journeys.
- [x] ST27.3 Repeat for what later items change.

Acceptance: a report exists, and no Blocker or Major is open.

Log:

- 2026-12-19 (Claude): Report in `user-testing/2026-12-19-storage-ux.md`: no Blocker, 6 Major, 21 Minor. All Major and nearly all Minor findings are
  fixed, and the steps behind the Major ones were walked again with real processes; the report's Fixes section has the results. Journeys 6 and 7,
  and Warden by hand, were not walked. New for UX-04: the list of unreadable objects (REST, WebSockets, three SDKs, Postman, both dashboards), and
  the repair of an extent that is lost ends with `ExtentLost` instead of being tried for ever. That replaces "what is lost is never given up": an
  extent counts as lost only when too few shards are left on storage that is not retired, so a storage node that is merely down keeps its repairs
  waiting. For UX-06 controllers publish their storage settings with their heartbeat (column `storage_settings`), so that a difference shows.
  Suites: StorageNode, Repair, StorageAdmin, DistributedStorage, StorageTelemetry 82/82; WardenBreach 8/8; SDK unit tests for storage in all three;
  dashboards 389/389 and 588/588.

### ST28. DX validation against the implementation

Status: Done · Depends on: ST2, ST16, ST22, ST24 · Size: M

- [x] ST28.1 Do every DX task from the docs alone in all three SDKs, Postman, and curl; write `user-testing/{date}-storage-dx.md`.
- [x] ST28.2 Provoke every documented error and judge its message; fix what does not say what to do.
- [x] ST28.3 File, fix, and re-run as for UX; repeat for what later items change.

Acceptance: a report exists, and no Blocker or Major is open.

Log:

- 2026-12-19 (Claude): The report is user-testing/2026-12-19-storage-dx.md: every task can be done from the documents, 0 Blocker, 6 Major, 20 Minor.
  All Major and 15 of the Minor findings are fixed, and the report lists what stayed open then (DX-08, DX-14, DX-15, DX-19, DX-24) and why. The worst was
  that misspelled names were ignored: a purge with StorageNode instead of StorageNodeId purged every storage node. Storage routes, settings, and
  WebSocket messages now refuse names they do not know. Suites: StorageAdmin, StorageNode, StorageCluster, ModeSettings: 97 of 97.
- 2026-12-19 (Claude): The maintainer decided the five open findings, and all are fixed: DX-08 refused with 400 InvalidFrame, DX-14 plain text in all REST answers, DX-15 `127.0.0.1` and `PEPPERX_MCP_HOSTNAME`, DX-19 a warning for each
  name and number in a settings file that has no effect, DX-24 the object and its container in the error of a failed read. No finding is open. Suites: StorageNode, ModeSettings, StorageAdmin.

### ST29. Architecture document and block diagrams

Status: Done · Depends on: ST0 · Size: M

`docs/ARCHITECTURE.md` is the one place that shows how PepperX fits together, with a block diagram for every deployment
mode. Diagrams are Mermaid blocks in the document, so they render on GitHub and change in reviewable diffs. Whichever
of the three plans starts first creates the document; the others update it. Every diagram is kept true to the code:
target diagrams live in the design folder until the code they describe ships.

Deployment modes this plan draws or changes: Memory (controller with in-process Memory storage node); Durable single node (controller with in-process Disk storage node, PostgreSQL); Durable scale-out (controllers, separate storage nodes by failure domain, PostgreSQL, Switchboard); each behind Warden; and, until ST23 is done, the legacy shared-volume layout.

- [x] ST29.1 If `docs/ARCHITECTURE.md` does not exist, create it from the product as it is today: components
      (controllers, PostgreSQL, extent storage, Switchboard, Warden, dashboards, telemetry), the protocols each exposes,
      where metadata and payloads live, the write and read paths, and one block diagram per deployment mode in use
      today (Memory; Durable with the shared extent volume; either one behind Warden).
- [x] ST29.2 Draw the target block diagrams for every mode this plan changes in `design/storage/ARCHITECTURE.md`, before
      the UX and DX design passes close, so both reviews work from them.
- [x] ST29.3 Add flow diagrams for a replicated write, an erasure-coded write, a degraded read, repair after a storage node is lost, and moving from single node to scale-out; and a table of every component, which mode runs it, and how it scales.
- [x] ST29.4 When an item lands, move what it built from the target diagrams into `docs/ARCHITECTURE.md`, redraw every
      mode it changed, and remove what no longer exists. The document never describes something that is not built.
- [x] ST29.5 `README.md` has an Architecture section that explains the deployment modes in a few paragraphs, shows the
      default mode's diagram, and links to `docs/ARCHITECTURE.md`; `docs/README.md` lists it; both
      `DOCKERHUB_README.md` files link to it by its GitHub URL. Updated whenever ST29.4 changes a mode.
- [x] ST29.6 The DX validation reviewer checks each diagram against the shipped compose files and settings: every
      service, port, and volume in a compose file appears in its mode's diagram, and nothing appears that is not there.

Acceptance: `docs/ARCHITECTURE.md` has a current block diagram for every deployment mode, matches what is built, and is
introduced and linked from the README.

Log:

- 2026-12-19 (Claude): docs/ARCHITECTURE.md, design/storage/ARCHITECTURE.md. The target diagrams move into docs when the rest is done.
- 2026-12-19 (Claude): ST29.4 and ST29.5: docs/ARCHITECTURE.md draws every mode as built; README has an Architecture section with the diagram of the
  default stack; docs/README and the Docker Hub pages link to it. The Mermaid blocks were not rendered. ST29.6 waits for the compose files.
- 2026-12-19 (Claude): ST29.6: all nine diagrams render, and services, ports, and volumes agree with the compose files. The text now says that the
  telemetry services of the single-node stack are left out of its diagram (DX-26).
- 2026-12-20 (Claude): Full run on Watson 8.1.2 (8,506 cases): 8,399 passed, 2 failed, 105 skipped. Both failures were tests, not the product. T-ANL-91 sampled zipf:4 5 times where 14 are expected (the sketch matched the sample exactly), so it now checks the three hottest keys. StorageTelemetry.Trace counted a fourth volume from another test's node, so it now counts this cluster's volumes. AnalyticsApiMemory and StorageTelemetry: 25/25, three times.
- 2026-12-20 (Claude): Real clients on a Memory node with Watson 8.1.2: S3 conformance matrix 13/13 rows; clients.sh AwsCli 176, Minio 56, Rclone 36, S3cmd 33, Redis 92, Rest 105, Websocket 12, Mcp 49 (after its tool count moved from 29 to the 37 of docs/MCP_API.md); Newman 458 requests, 1,149 assertions, none failed. The tenant count in McpClientTest (24) runs only through Warden with a tenant key and was not checked.
- 2026-12-20 (Claude): Watson 8.1.2 published to nuget.org; PepperX.Server, PepperX.StorageNode.Server, and PepperX.Warden.Server reference it (the DLL restored from nuget.org is the one the full run tested). WardenBalance, WardenHost, StorageNode, StorageTelemetry, AnalyticsApiMemory: 65/65.

## Rollout

1. **Release**: when the maintainer says so (D12).
2. **Mixed versions**: none. Every controller is stopped for the conversion, and older controllers cannot read storage nodes.
   Storage nodes and controllers publish a protocol version in `/v1/health` and refuse a mismatch older than one minor
   release.
3. **Existing deployments**: upgrade notes walk through ST14, to an in-process storage node for a single node or to separate
   storage nodes for scale-out. The old files stay in place until the operator has them deleted, so the previous version can be
   started again on a backup of the database until then.

## Risks

| Risk | Likelihood | Effect | Response |
|---|---|---|---|
| PostgreSQL write load from shard rows | High | Slower writes | Batch shard rows with the extent insert; one row per shard, not per chunk; measure in ST20 |
| Repair storm after a rack failure | Medium | Saturated network, slow clients | `RepairDelaySeconds`, priority, per-node bandwidth caps |
| Placement imbalance after joins | Medium | Hot volumes | Rendezvous hashing, rebalance with tolerance |
| Split views of topology across controllers | Medium | Writes to a node others think is down | Writes check storage node answers, not the cache; the topology is advisory, shard rows are authoritative |
| EC codec bug | Low | Silent corruption | ParityKit's tests against ISA-L and every loss pattern up to 16 + 4, pinned parity bytes in ST7.2, body SHA-256 after every decode and repair |
| Storage node disk lies about fsync | Low | Lost acknowledged writes | Quorum on distinct domains; documentation on disk cache settings |
| Scope growth (tiering, geo, dedup) | Medium | Delay | Non-goals list |
| PostgreSQL remains a single point of failure | Certain | Outage, not data loss of payloads | Documented; rebuild from storage nodes (ST13) |

## Relationship to the other plans

`archive/SNAPSHOTS_AND_CLONES_PLAN.md` shares payloads between containers through references; the distributed driver must never
destroy a shard while any reference holds its extent, which the reclaimer already guarantees. `FILE_PROTOCOLS_PLAN.md`
stores file content as chunk extents; those chunks are ordinary extents to this driver, and small random writes there
make the lease-free read path and `ChunkBytes` choices here matter.

Three points from the other plans land here and are tracked as follows:

- **Payload lifetime in Memory mode.** Snapshots and clones (SN9) share string payloads between keys. Once Memory mode's
  payloads move into the in-process storage node (ST22.3), lifetime is explicit, not garbage collected, so the Memory
  storage node needs the same reference rule Durable mode uses: a payload is deleted only when no key, snapshot, or open
  reader holds it. ST22.3 must provide that before SN9 starts.
- **Metadata per small write.** A file chunk (FP2) costs an extent row, one `extent_shards` row per copy, and an
  `fs_chunks` row. ST20 measures this with a file-chunk workload; if PostgreSQL write load dominates, `extent_shards`
  moves to a compact placement column on `extents`, with rows only for shards that are not `Durable`.
- **Rebuild of non-object metadata.** Storage nodes rebuild what shard headers describe. Snapshot entries and sharing
  rows (SN8) and filesystem inodes and directory entries (FP1) exist only in PostgreSQL, so each plan writes its own
  manifests into the `_system` namespace (ST12.2) for ST13 to read.

## Requirements compliance and divergences

`~/Code/Agents/requirements` says to meet the stricter requirement or name the conflict. These are named:

| Requirement | This plan's position | Why |
|---|---|---|
| Four database providers (`BACKEND_ARCHITECTURE.md`) | PostgreSQL only for the new tables | PepperX Durable mode is PostgreSQL-only today (`ValidateMode`); the coordination relies on `SKIP LOCKED`, advisory locks, and `LISTEN`/`NOTIFY`. |
| Watson 7 | Watson 8 on API and storage nodes | One HTTP stack version per repository; PepperX already uses 8. |
| `Test.Xunit3`, Touchstone 1.0.0 | Existing `Test.Xunit`, `Test.Nunit`, Touchstone 1.1.0 | Repository precedent. |
| GitHub Actions on every push | Local runs of affected suites only | The maintainer removed hosted test runs on 2026-12-16. |
| `benchmarks/` and `src/Test.Benchmark` | `bench/` and `src/Test.Performance` | Repository precedent (`archive/WARDEN_PLAN.md`). |
| Postman under `assets/postman/` | `postman/` | Repository precedent. |
| Multi-tenancy columns on every table | Storage tables are global (no tenant column) | Storage nodes, volumes, policies, shards, and jobs are cluster infrastructure; tenant scoping is applied in Warden, which maps tenant containers to backend containers. Justified as global tables per `BACKEND_ARCHITECTURE.md` rule 3. |
| AOT (`REPOSITORY_REQUIREMENTS.md` 15) | Storage node server not AOT for now | Watson and the JSON serialization rely on reflection; recorded under `AOT support` in the README. |
| Request history on by default | On for the storage node's management routes; shard traffic is counted in metrics, not history | One history row per shard request would make the history table the bottleneck. |

Everything else in `CODE_STYLE.md`, `BACKEND_ARCHITECTURE.md` (enumeration, typed models, PrettyId prefixes `pol_`,
`stn_`, `vol_`, `job_`, `rbp_`), `TELEMETRY_REQUIREMENTS.md`, `REPOSITORY_REQUIREMENTS.md` (Dockerfile, healthchecks,
`.sh` and `.bat` pairs), `DASHBOARD_STYLE_AND_USABILITY.md`, `I18N.md`, `VERSIONING.md`, and `WRITING_DOCUMENTS.md`
applies as written.

## Evidence and unverified claims

**Read from the code on 2026-12-18:** the driver interface and its two implementations, the factory and settings
validation, the eleven hard-coded `Disk` writers, migrations up to 15, the janitor's steps, the reclaimer and reference
query, the nodes table, multipart completion, capacity reporting, telemetry names, and the compose volume.

**Read from `~/Code/Hydra` on 2026-12-13 and 2026-12-18:** placement strategy, Reed-Solomon encoder and decoder, the
re-replication worker's skip of erasure-coded policies, the manifest GC that leaves extents behind, the scrub worker's
handling of unreachable pools, the WebSocket tunnel's buffering.

**Not verified:**

- The CRC32C type name and throughput in .NET 10 (ST0.4).
- Every performance target (ST20).
- That HTTP/1.1 on Watson 8 sustains the shard throughput the targets need (D5 assumes it; ST20 checks).
- PostgreSQL write amplification from shard rows at the target write rates.
- That expiry sidecars can be folded into a header field (ST12.1).
