<div align="center">

  <img src="assets/logo.png" alt="PepperX" width="150" height="150">

  # PepperX

  **A protocol-agnostic storage backend: key-value storage with native Redis data types and searchable metadata, reachable over REST, S3, Redis RESP, WebSockets, and MCP from one namespace, in a durable multi-node mode or a single-node in-memory mode.**

  [![Status](https://img.shields.io/badge/status-alpha-orange)](#status)
  [![Version](https://img.shields.io/badge/version-0.7.0-blue)](CHANGELOG.md)
  [![License](https://img.shields.io/badge/license-MIT-green)](LICENSE.md)
  [![.NET](https://img.shields.io/badge/.NET-10.0-512BD4)](https://dotnet.microsoft.com/)

</div>

---

## Status

**Alpha, v0.7.0.** Everything documented here works and is covered by tests: more than 9,000 backend test
cases on the console runner, with the same suites run by xUnit and NUnit, on .NET 10, plus Redis parity scripts
that compare replies with a real Redis 8.12.1, and an S3 client matrix (the AWS CLI, boto3, the AWS SDK for
JavaScript v3, rclone, s3cmd, and the MinIO client; AWSSDK.S3 runs in the suites). It has not been run in
production. Interfaces, the database schema, and the format of stored files may change before 1.0. Pin your versions.

0.7.0 lets you mount containers as [network drives over NFS and SMB](docs/FILES.md), on a controller or through PepperX.Warden, in both modes. What is
saved in a mounted folder is the same object the other protocols serve. Both are off until you turn them on. A
[filesystem API](docs/FILESYSTEM_API.md) gives folders, files, and links to REST, WebSockets, MCP, and the SDKs ([CHANGELOG](CHANGELOG.md#070---2026-12-27)).
The Linux clients are tested throughout and macOS from the command line; Windows is not tested yet. The upgrade renames keys that cannot be
file paths, so [run `check-keys` first](docs/OPERATIONS.md#upgrading-to-070-keys-that-cannot-be-file-paths).

0.6.0 added container [snapshots and clones](docs/SNAPSHOTS.md) in both modes: read-only views of a container at one instant that can be
read in place, rolled back to, and taken on a schedule, and new containers copied from them ([CHANGELOG](CHANGELOG.md#060---2026-12-21)). Upgrade every
controller before you take the first snapshot.

0.5.0 gave Durable mode a storage backend of its own: objects are kept on [storage nodes](docs/STORAGE.md), as copies or erasure
coded, and no longer on a volume that every server shares ([CHANGELOG](CHANGELOG.md#050---2026-12-20)). The server does not start on data
of 0.4.0 or earlier until you have [converted it](docs/OPERATIONS.md#converting-the-storage-of-040-or-earlier).

0.4.0 added Lua scripts and functions (`EVAL`, `FCALL`) in both modes ([SCRIPTING.md](docs/SCRIPTING.md),
[CHANGELOG](CHANGELOG.md#040---2026-12-18)).

PepperX.Warden, the authentication and multi-tenancy layer described below, shipped for the first time in 0.3.0,
together with object versioning and a much closer match to Amazon S3: streaming downloads, conditional requests,
checksums, user metadata, virtual-hosted addressing, presigned URLs and POST uploads, and verified chunk signatures
([CHANGELOG](CHANGELOG.md#030---2026-12-13)). Some S3 answers changed on purpose in that release; read the CHANGELOG
before you upgrade an S3 client.

---

## What it is

PepperX is an enterprise-grade multiprotocol key-value store exposing object containers through S3, REST,
WebSockets, and Redis RESP. Every key carries metadata you can search on and extend, in three forms: a flat list of
labels, key/value tags, and a freeform JSON object. Labels and tags give you fine-grained filtering; the JSON object
holds whatever else your application needs, without a schema change.

| Form | Example | Searchable |
|---|---|:---:|
| **Labels** | `["invoice", "2026", "paid"]` | yes |
| **Tags** | `{"customer": "acme", "region": "us-west"}` | yes |
| **Object** | any JSON, arbitrarily nested | stored and returned |

Objects live in containers, which map one-to-one onto S3 buckets and onto RESP databases. The same
data is reachable over five protocols at once, against one namespace: every protocol sees the same
copy, so there is nothing to synchronize. NFS and SMB can be turned on as well, and show each container as a folder tree.

| Protocol | Port | Use it for |
|---|---|---|
| [**REST**](docs/REST_API.md) | 8000 | The complete surface. Application backends, admin tooling, and anything that speaks HTTP and JSON. Reads and writes every data type as JSON, and runs data-type commands and transactions without a Redis client. Ships an OpenAPI document and Swagger UI. |
| [**S3**](docs/S3_API.md) | 8001 | Object storage for anything already built on S3 (data pipelines, backup and archive targets, sync tools, browser uploads), using the AWS CLI and SDKs at their default settings: streamed downloads of any size, multipart upload, checksums, conditional requests, user metadata, presigned URLs and POST uploads, path-style or virtual-hosted addressing, and bucket versioning. |
| [**Redis RESP**](docs/RESP_API.md) | 6379 | Code that already speaks Redis: strings, every core and Redis 8 data type, the Query Engine, transactions, Lua scripts and functions, pub/sub, keyspace notifications, and blocking commands. |
| [**WebSockets**](docs/WEBSOCKETS_API.md) | 8002 | REST-equivalent operations over one long-lived connection, plus change notifications, for services doing high request volume without per-call HTTP overhead. |
| [**MCP**](docs/MCP_API.md) | 8003 (HTTP), 8004 (TCP) | Tool access for LLM agents: store, read, search, and run data-type commands as discoverable tool calls, each with a full JSON Schema. |
| [**NFS** and **SMB**](docs/FILES.md) | 2049, 445 | Mounting containers as network drives on Linux, macOS, and Windows. From 0.7.0, off by default. |

### Two modes

PepperX runs in one of two modes, chosen at startup. See [MEMORY_MODE.md](docs/MEMORY_MODE.md).

| | **Durable mode** | **Memory mode** |
|---|---|---|
| Storage | PostgreSQL (metadata and data-type members) plus storage nodes (objects), each with its own disks | Process memory only |
| Processes | Any number of controllers, interchangeable behind a load balancer, and of storage nodes. Or one controller that stores the data itself | One |
| A disk or machine fails | With several storage nodes, nothing is lost and lost copies are made again ([STORAGE.md](docs/STORAGE.md)) | The data is gone |
| Persistence | Full. Survives restarts; the database can be rebuilt from the stored files | **None. Data is lost when the process stops** |
| Limits | Disk and PostgreSQL capacity | A memory limit with Redis's eight eviction policies |
| Backups | Yes ([BACKUPS.md](docs/BACKUPS.md)) | Refused |
| Snapshots and clones | Yes, sharing payloads with live data ([SNAPSHOTS.md](docs/SNAPSHOTS.md)) | Yes, as copies counted against the memory limit, lost on restart |
| Use it for | Data you need to keep, at any size | A cache, session store, rate limiter, queue, or leaderboard on one controller, at lower latency |

Both modes run the same data types, commands, and protocols with the same replies. A **controller** is a server process that answers clients; a **storage node** holds the bytes. The API calls a controller a
controller. A Memory controller shares nothing with any other controller, so two Memory-mode controllers behind a load balancer are two unrelated
datasets.

<details>
<summary><b>Screenshots</b></summary>

<br>

The Warden dashboard, the standard PepperX dashboard, and Grafana, all running against the Docker stacks with sample data.

### Warden: sign in

![Warden sign-in page with email, password, and optional tenant](assets/screenshots/warden-login.webp)

Users sign in with an email and password or an access key; leaving the tenant empty signs in a system administrator.

### Warden: home

![Warden home page with health, request totals, average latency, a month of request activity, and recent denials](assets/screenshots/warden-home.webp)

Home shows health, request volume, success rate, and average request latency, a month of activity, and the latest denials.

### Warden: containers

![Containers of the northwind tenant with object counts, sizes, and tags](assets/screenshots/warden-containers.webp)

Each tenant has its own container names, with object counts, sizes, and tags.

### Warden: objects

![Objects in the shipments container filtered by the manifest label](assets/screenshots/warden-objects.webp)

Objects can be filtered by key prefix, value type, labels, and tags, and every container has a command console.

### Warden: bulk selection

![Three keys selected in the fleet-telemetry container with the Delete selected bar](assets/screenshots/warden-bulk-select.webp)

Tables of deletable records support multi-select with a single "Delete selected" action.

### Warden: JSON viewer

![A RedisJSON shipment document shown as a collapsible tree](assets/screenshots/warden-json-viewer.webp)

JSON documents open as a collapsible tree, with an editor, the raw envelope, and a console on the same key.

### Warden: time series viewer

![A truck speed time series with retention, labels, and a chart of samples](assets/screenshots/warden-timeseries-viewer.webp)

Time series show retention, duplicate policy, labels, and a chart, with range and aggregation controls.

### Warden: sorted set viewer (dark theme)

![A driver leaderboard sorted set shown in the dark theme](assets/screenshots/warden-sortedset-viewer-dark.webp)

Every Redis type has its own viewer; sorted sets list members by rank and score, and geo sets decode to coordinates.

### Warden: search

![Objects across every container found by the exception label](assets/screenshots/warden-search.webp)

Search finds objects across every container in the tenant by key prefix, label, and tag.

### Warden: query

![A full-text query with tag and numeric filters over the catalog index](assets/screenshots/warden-query.webp)

The query view runs FT.SEARCH against a search index, with return fields, sorting, and paging.

### Warden: analytics by protocol

![Seven weeks of requests stacked by protocol for the acme tenant](assets/screenshots/warden-analytics-protocols.webp)

Analytics breaks traffic down by protocol over any range up to 90 days, and a bar narrows the window to that bucket.

### Warden: latency percentiles (dark theme)

![Seven weeks of p50, p95, p99, and p99.9 total time in the dark theme](assets/screenshots/warden-analytics-latency-dark.webp)

Latency views chart server-side percentiles from pre-aggregated rollups.

### Warden: users

![Users of the northwind tenant with administration and status columns](assets/screenshots/warden-users.webp)

Access covers users, credentials, roles, permissions, and assignments for the selected tenant.

### Warden: effective permissions

![Effective permissions of a user holding the Viewer role and a custom DispatchOperator role](assets/screenshots/warden-effective-permissions.webp)

Effective permissions show what a user or credential can do once every role and Deny rule is applied.

### Warden: request inspector

![Details of a management API request with headers and a JSON body, the API key redacted](assets/screenshots/warden-request-inspector.webp)

Request history opens each request with its timing, headers, and body; secrets such as API keys are redacted.

### Warden: audit

![Audit records filtered to access denials across REST, RESP, WebSocket, and MCP](assets/screenshots/warden-audit.webp)

The audit trail records every sign-in, change, and denial, with the reason for each decision.

### Warden: capacity

![Capacity with stored bytes, free volume, metadata size, and usage by container](assets/screenshots/warden-capacity.webp)

Capacity shows where storage is going on the controllers behind Warden, and which controllers are alive.

### Warden: proxy

![Controllers behind the proxy and the Warden replicas sharing its database](assets/screenshots/warden-proxy.webp)

System administrators see each controller's health and drain state, and every Warden replica's heartbeat and leases.

### Warden: API Explorer

![The API Explorer after listing a tenant's roles, with the curl command and JSON response](assets/screenshots/warden-api-explorer.webp)

The API Explorer runs any Warden endpoint against the live server and offers the request as a curl command.

### Warden: guided tour

![Step four of the guided tour highlighting the start section of the sidebar](assets/screenshots/warden-tour.webp)

A guided tour walks through each area of the dashboard, and a setup wizard creates a first tenant, user, credential, and container.

### Standard dashboard: home

![Standard PepperX dashboard home for a Memory-mode controller with keys by type and memory use](assets/screenshots/standard-home.webp)

Without Warden, the PepperX dashboard connects to one controller and shows keys by type, memory, and the last hour of traffic.

### Standard dashboard: containers

![Containers on a standalone controller with object counts, sizes, and tags](assets/screenshots/standard-containers.webp)

Containers on a bare controller, with no tenants and no sign-in.

### Standard dashboard: objects

![Objects in the fleet-telemetry container on a standalone controller](assets/screenshots/standard-objects.webp)

The same object browser and viewers as Warden, against the controller directly.

### Standard dashboard: analytics

![The last hour of requests stacked by protocol on a standalone controller](assets/screenshots/standard-analytics.webp)

Analytics on a single controller, here an hour of RESP, REST, WebSocket, S3, and MCP traffic.

### Grafana: PepperX.Warden overview

![The PepperX.Warden overview dashboard in Grafana with request, outcome, latency, and denial panels](assets/screenshots/grafana-warden-overview.webp)

The Warden stack ships Grafana dashboards for requests by protocol and outcome, stage latency, and authorization denials.

### Grafana: edge overview

![The Switchboard overview dashboard in Grafana with HTTP and TCP traffic through the edge](assets/screenshots/grafana-switchboard-overview.webp)

Grafana also has the edge's Switchboard dashboards: HTTP and TCP traffic, latency, and origin health per listener.

</details>

---

## Architecture

Clients talk to **controllers**, over any of the protocols. In Durable mode, controllers keep metadata and structured values in PostgreSQL, and the bytes
of objects on **storage nodes**, as copies or erasure coded. Any controller can answer any request, so a load balancer may send a client to each of them, and
the loss of a storage node loses no data while the protection policy is met.

```mermaid
flowchart TB
    clients["Clients: REST, S3, RESP, WebSockets, MCP,<br/>and NFS and SMB when turned on"]
    lb["Load balancer (Switchboard)"]
    c1["controller 1"]
    c2["controller N"]
    pg[("PostgreSQL<br/>metadata, structured values, snapshots")]
    s1["storage nodes<br/>zone a"]
    s2["storage nodes<br/>zone b"]
    s3["storage nodes<br/>zone c"]
    clients --> lb
    lb --> c1
    lb --> c2
    c1 --> pg
    c2 --> pg
    c1 --> s1
    c1 --> s2
    c1 --> s3
    c2 --> s1
    c2 --> s2
    c2 --> s3
```

- **Durable, scale-out** is the diagram above and the default stack: three controllers and six storage nodes.
- **Durable, single node** is one controller with a storage node inside its process, and PostgreSQL. It keeps one copy, and can grow into the first shape without copying data.
- **Memory** is one controller that keeps everything in RAM, without PostgreSQL.

PepperX.Warden can stand in front of each. [Architecture](docs/ARCHITECTURE.md) has a diagram of every shape with its ports and volumes, and of how
files are stored and locked and container snapshots are captured, cloned, rolled back, and rebuilt, and [Storage](docs/STORAGE.md) explains copies, erasure coding, and repair.

---

## Two ways to deploy

PepperX itself has **no authentication**, by design: every port answers anyone who can reach it. That gives two
deployments, both supported, both run from the Docker files in [`docker/`](docker/):

- **(B) An unauthenticated backend service.** PepperX alone, on a private network, behind your own application.
  Your application authenticates its users and decides what each may do; PepperX stores the data. This is the
  simplest and fastest setup, and the one PepperX was built for. [Example](#b-pepperx-as-an-unauthenticated-backend-service).
- **(A) A standalone multi-protocol storage platform.** PepperX behind **PepperX.Warden**, which takes over every
  port and adds multi-tenant authentication and authorization, an audit trail, a dashboard for administrators and
  tenants, and high availability. Clients connect straight to it with their own credentials, over the same five
  protocols. [Example](#a-pepperx-as-a-standalone-storage-platform-with-pepperxwarden).

| | **(B) Backend service, without Warden** | **(A) Storage platform, with Warden** |
|---|---|---|
| Who connects | Your application's servers only | People, applications, and agents directly, each with a credential |
| Authentication | None in PepperX: your application does it | Sessions, access keys, signed requests, S3 Signature Version 4, RESP `AUTH` |
| Authorization and tenants | Your application's business | Tenants with their own container names, roles, and grants, enforced on every protocol |
| Audit | Request history on the controller | Audit records for every sign-in, change, and denial, plus request history per tenant |
| Network | Private only: **never expose a bare controller to untrusted networks** | Warden's ports may face clients (put TLS in front, or enable it on Warden's listeners) |
| Overhead | None | One extra hop; see the benchmark summary in [WARDEN.md](docs/WARDEN.md) |
| Docker | `compose.yaml` (scale-out), `compose.single.yaml` (one Durable controller), `compose.memory.yaml` (one Memory controller) | `compose.warden.yaml` |
| Dashboard | PepperX dashboard, no sign-in | Warden dashboard, sign-in per user, tenant switcher |
| Choose it when | You already have an application tier with its own users and access control | You want to offer storage to several teams, customers, or tools, or to clients you do not control |

---

## Why you'd use it

**A single backend for many kinds of client.** One namespace answers to five protocols at once, so an
application backend on HTTP, a data pipeline on S3, a service that speaks Redis, and an LLM agent on
MCP all read and write the same objects. A hash written with `HSET` reads as JSON over REST, and a
sorted set written as JSON over REST answers `ZRANGE` over RESP. Adding a protocol means pointing a
different client at the same controller; there is no second store to keep in sync.

**Redis data types without a separate Redis.** Hashes, lists, sets, sorted sets, streams with consumer
groups, geospatial indexes, HyperLogLog, bitmaps, JSON, the probabilistic sketches, time series, vector
sets, and `FT.*` search over hashes and JSON documents are native values, atomic per command. In
Durable mode they are persistent and work across every controller: a counter incremented from two controllers at
once ends at the right value, and a blocked `BLPOP` on one controller is served by a push on another.

**A durable layer for applications that are growing.** In Durable mode, objects and typed snapshots of structured values are kept on
storage nodes, as copies or with erasure coding. Add storage nodes for capacity and stateless controllers for throughput, each without the other,
with no leader election and no resharding. When a storage node fails, clients carry on and the missing copies are made again on the others. You can
start with one process and grow from there without copying data.

**Recoverable storage for data you cannot afford to lose.** Because every extent is self-describing,
the metadata database can be rebuilt from storage alone, and that path is tested. String writes are
immutable and atomically repointed, deletes drain in-flight reads across the cluster before destroying
anything, and backups pin a point-in-time view of a container or of everything without copying payloads.

**Fine-grained search and extensibility over your data.** Labels and tags let you filter by what an
object is (`["metric","cpu"]`, `{"host":"web-01"}`) within a container or across all of them. The
freeform JSON object travels with each key for anything the flat metadata does not capture.

**The clients you already run.** Speaking S3 and RESP means Python, Go, Java, and .NET reach PepperX
through libraries they already depend on. StackExchange.Redis, redis-py, ioredis, and
`redis-benchmark` are run against it by the test suites and scripts, and RedisInsight is checked by
hand before a release. There are first-party [SDKs](sdk/) for C#, Python, and JavaScript
when you want typed REST and WebSocket clients, including the data types.

**A backend to build a platform on.** A larger storage or data platform (protocol front ends, tenancy,
policy, placement) can sit on top of one recoverable namespace instead of reimplementing storage for
each protocol it exposes. PepperX owns the storage, metadata, and recovery; the layer above owns
access control and business logic. PepperX.Warden is that layer, built in this repository.

### What it is not

- **Not authenticated by itself.** A controller is backend infrastructure meant to sit behind a service that does
  its own access control: your application, or [PepperX.Warden](#pepperxwarden). See [Security](#security).
- **Not all of Redis.** Durable mode pays a PostgreSQL transaction per command, so it is slower than
  Redis and is chosen for persistence and multiple controllers, not latency. Memory mode is the low-latency
  mode, but it is one controller with no persistence. Both run Lua scripts and functions
  ([SCRIPTING.md](docs/SCRIPTING.md)). Neither supports ACLs, loading third-party modules (`MODULE LOAD`), the Redis Cluster
  protocol, replication, `MONITOR`, or `WAIT`. Memory-mode persistence is not available. [RESP_API.md](docs/RESP_API.md) lists every command and every known difference, and [RESP_COMPATIBILITY.md](docs/RESP_COMPATIBILITY.md) summarizes support by command family and the `PEPPERX.*` commands beyond Redis.
- **Not a full S3.** PepperX implements the parts of S3 that object clients use every day, and refuses the rest
  rather than pretend. There are no bucket policies, no real ACLs (every bucket reports Object Ownership
  `BucketOwnerEnforced`, and an ACL other than the owner's full control is `400 AccessControlListNotSupported`),
  no KMS or customer-key encryption, no object lock, no storage classes other than `STANDARD`, no replication,
  no website hosting, no S3 Select, and no per-bucket CORS configuration (one controller-wide `S3.CorsOrigins` instead).
  Lifecycle configuration covers only what PepperX enforces: expiring noncurrent versions, removing expired delete
  markers, and aborting incomplete multipart uploads. A header that asks for one of the missing guarantees is
  refused (`501 NotImplemented` or `400`), never silently ignored, so a client is not told its data is encrypted or
  locked when it is not. [S3_API.md](docs/S3_API.md#what-is-not-implemented) lists every gap, and [S3_COMPATIBILITY.md](docs/S3_COMPATIBILITY.md) summarizes support by operation and every extension beyond S3.

---

## Capabilities

| Capability | What it does |
|---|---|
| **Native data types** | Strings (with bitmaps, bitfields, and HyperLogLog), hashes with per-field expiry, lists, sets with per-member expiry, sorted sets, geospatial indexes, and streams with consumer groups, each stored in a structure built for it, in both modes. See [DATA_TYPES.md](docs/DATA_TYPES.md). |
| **Redis 8 types** | JSON documents (JSONPath and legacy paths), Bloom and Cuckoo filters, Count-min sketches, Top-K, t-digest, time series with labels and compaction rules, and vector sets with quantization and filtered similarity search. `DUMP` and `RESTORE` use Redis's format for every type, so values move between Redis and PepperX. |
| **Query Engine** | `FT.CREATE`, `FT.SEARCH`, `FT.AGGREGATE`, and the rest of `FT.*` over hashes and JSON documents: text, tag, numeric, geo, and vector fields. The index is updated in the same atomic step as the write that changes a key, on every protocol. See [SEARCH.md](docs/SEARCH.md). |
| **Server features** | `MULTI`/`EXEC`/`WATCH` transactions, pub/sub, keyspace notifications (also fired by REST, S3, WebSocket, and MCP writes, expiry, and eviction), and blocking commands. In Durable mode all four work across controllers. |
| **Lua scripts and functions** | `EVAL`, `EVALSHA`, `SCRIPT`, `FCALL`, and `FUNCTION` as in Redis 8.12, in both modes, with limits for time and memory. BullMQ, Redisson, asynq, Sidekiq, redis-py's locks, and node-redlock are tested against it. In Durable mode a script is atomic across controllers, and one that is stopped is undone. On by default over RESP, off over REST, WebSockets, and MCP. See [SCRIPTING.md](docs/SCRIPTING.md). |
| **Binary-safe keys** | A key is a byte string, as in Redis: keys that are not valid UTF-8 work over RESP and the command interface in both modes, and the JSON protocols carry such keys as `KeyBase64`. See [RESP_API.md](docs/RESP_API.md#keys-and-values). |
| **JSON on every protocol** | REST, S3, WebSockets, and MCP read any structured value as a JSON envelope and write one by sending the same envelope. REST, WebSockets, and MCP also run single commands and atomic transactions through a command interface. |
| **Memory mode** | One controller, everything in memory, with `Storage.Memory.MaxMemoryBytes` and Redis's eviction policies (`noeviction`, `allkeys-lru`, `allkeys-lfu`, `allkeys-random`, `volatile-lru`, `volatile-lfu`, `volatile-random`, `volatile-ttl`), changeable without a restart. |
| **Object versioning** | Per container and off by default: an overwrite, or any command that changes a hash, list, or other structured value, keeps the previous value as a noncurrent version, and a delete leaves a delete marker, so anything can be read back or restored by version ID. It follows Amazon S3's model on S3 (the AWS CLI's version commands and `ListObjectVersions` work unchanged) and applies on every other protocol too, with retention rules, also settable as S3 lifecycle rules, to bound the history. See [VERSIONING.md](docs/VERSIONING.md). |
| **Object metadata** | Beside labels, tags, and the JSON object, a string object keeps S3 user metadata (`x-amz-meta-*`, 2 KB by default) and the content headers `Content-Disposition`, `Content-Encoding`, `Content-Language`, `Cache-Control`, and `Expires`, per version. They are set and returned over S3, REST, WebSockets, and MCP, and S3's `response-*` overrides rename a download. See [S3_API.md](docs/S3_API.md#user-metadata-and-content-headers). |
| **Conditional requests** | `If-Match`, `If-None-Match`, `If-Modified-Since`, and `If-Unmodified-Since` on S3 and REST reads (`304`, `412`), and `If-None-Match: *` and `If-Match` on writes for create-only writes and compare-and-swap, checked again under the key lock as the write commits, across every controller. See [S3_API.md](docs/S3_API.md#conditional-writes). |
| **Snapshots and clones** | A read-only view of a container at one instant, versions and delete markers included. In Durable mode writers to the container wait at most `Snapshots.MaxCaptureStallMs` (200 ms by default) while it is taken. Read it in place over REST, S3, RESP, WebSockets, and MCP, roll the container back to it (after a safety snapshot), restore single keys, or clone it into an independent new container. Schedules with keep rules and expiry keep restore points. A Durable snapshot copies no payloads and survives a rebuild from storage. See [SNAPSHOTS.md](docs/SNAPSHOTS.md). |
| **Backups** | Durable mode: a backup of a container or of everything is a database record that references the extents of every object. Nothing a backup references is destroyed, and a restore copies no payloads. See [BACKUPS.md](docs/BACKUPS.md). |
| **Protection policies** | Durable mode: two or more copies, or erasure coding such as 4+2, per container or as the default, across hosts or zones. Storage nodes check their data on their own, and controllers repair what is damaged or missing. Drain, rebalance, and replace disks while clients go on. See [STORAGE.md](docs/STORAGE.md). |
| **Immutable string extents** | A string write never mutates: a replace writes a new extent and atomically repoints the key, so readers already streaming the old one finish safely. Structured values change in place under a per-key lock. |
| **Metadata search** | Filter by label, tag, key prefix, suffix, value type, and creation window, within a container or across all of them. |
| **Rehydration** | `POST /v1.0/admin/rehydrate` verifies, repairs, or rebuilds the metadata database from raw storage, including structured values as of their last snapshot. |
| **Safe deletes** | Deletes tombstone, drain in-flight read leases cluster-wide, then destroy. A read that has begun always completes. |
| **Per-container caching** | Durable mode: an optional in-memory read and write-through cache per container for strings (FIFO or LRU, size- and memory-bounded). See [CACHING.md](docs/CACHING.md). |
| **Object expiry** | An expiry per key on every protocol (REST, S3 user metadata, Redis `EXPIRE`/`SET EX`, WebSockets, MCP), with an optional per-container default TTL. Expired keys are invisible at once. |
| **Change notifications** | WebSocket clients subscribe to writes, in-place modifications, metadata updates, deletes, expiry changes, expirations, and backup events, filtered by container, key prefix, event type, and value type, from every controller in the cluster. |
| **Integrity** | SHA-256 and MD5 on every string payload. On S3, `Content-MD5` and the flexible checksums (CRC32, CRC32C, CRC64NVME, SHA-1, SHA-256, whole-object and multipart) are verified as the body streams, stored, and returned for SDKs to validate; a mismatch stores nothing. A write without one gets CRC64NVME, as on Amazon S3 (`S3.DefaultChecksumAlgorithm`). With `S3.AllowAnonymous` false a controller also verifies chunk and trailer signatures. See [S3_API.md](docs/S3_API.md#flexible-checksums). |
| **Observability** | OpenTelemetry metrics, traces, and logs with provisioned Grafana dashboards, including Memory and Data Types dashboards. See [TELEMETRY.md](docs/TELEMETRY.md). Every request is also captured with timing, headers, and bodies. |
| **Analytics** | Built in, with no telemetry stack needed: request counts, errors, throughput, and latency split into time to first byte and total (p50 to p99.9) for every protocol and operation, plus connections, multipart uploads, capacity, slow requests, and top keys, from the last hour to the last 90 days, optionally narrowed to a list of containers. Merged across controllers in Durable mode, bounded in memory in Memory mode. See [ANALYTICS.md](docs/ANALYTICS.md). |
| **NFS** | Off by default: export a container's folder to the clients in a list of networks and mount it with NFS v3, v4.0, v4.1, or v4.2. A file written over NFS is an object over S3 and REST once committed or closed, and S3 writes show up over NFS at once. POSIX mode bits from AUTH_SYS, root squash, read-only exports, and locks that conflict across every node of a cluster, with grace and reclaim when a node fails. See [FILES.md](docs/FILES.md) and [NFS.md](docs/NFS.md). |
| **SMB** | Off by default: share a container with Windows, macOS, and Linux clients over SMB 2.0.2 to 3.1.1, with accounts, signing, and encryption on SMB 3. Locks and share modes hold across controllers and against NFS clients. See [FILES.md](docs/FILES.md) and [SMB.md](docs/SMB.md). |
| **Admin dashboard** | React console in six languages (English, Spanish, French, German, Chinese, Japanese), with light and dark themes, a viewer and editor for every data type, a command console, a Query Engine view, backups, and multi-select delete on every table. |
| **PepperX.Warden** | Optional: multi-tenant authentication, role-based access control, audit, and its own dashboard in front of the controllers, on every protocol. See [PepperX.Warden](#pepperxwarden). |

---

## Getting started

PepperX is deployed with the [Docker](https://docs.docker.com/get-docker/) environment in this
repository, which wires the pieces together the way the platform expects. Docker is the supported
path; running the server binary yourself is only appropriate for development and reading the code.

You need Docker with Compose v2 (`docker compose`), `git`, and, for the examples, `curl`, `jq`, the AWS CLI, and
`redis-cli`. Every address below uses `127.0.0.1`.

```bash
git clone https://github.com/jchristn/PepperX.git
cd PepperX/docker
```

[`docker/README.md`](docker/README.md) is the full reference for both deployments: every service, port, credential,
variable, profile, reset, update, backup, and troubleshooting step.

### (B) PepperX as an unauthenticated backend service

> [!WARNING]
> **A bare controller has no authentication.** Anyone who can reach its ports can read, overwrite, and delete
> everything, including `FLUSHALL`, backups, restores, and rehydration. Never publish its ports to the internet or
> to any network you do not trust. Keep it on a private network that only your application can reach, and let your
> application decide who may do what.

```
   users ──> your application (authentication, authorization, business rules)
                    │  private network only
                    ▼
   PepperX: REST 8000, S3 8001, WebSockets 8002, MCP 8003/8004, RESP 6379
```

Start the scale-out stack: three controllers behind [Switchboard](https://github.com/jchristn/switchboard)
v7, six storage nodes, PostgreSQL, the PepperX dashboard, and an OpenTelemetry stack (collector, Prometheus, Tempo, Loki, Grafana).
Only Switchboard publishes ports, on PepperX's usual layout.

```bash
docker compose up -d
curl http://127.0.0.1:8000/v1.0/api/health
# {"Status":"Healthy","Product":"PepperX","Version":"0.7.0","Mode":"Durable"}
```

| | |
|---|---|
| REST | http://127.0.0.1:8000, Swagger UI at `/swagger` |
| S3 | http://127.0.0.1:8001 (access key `pepperx`, secret key `pepperx`, region `us-west-1`, path-style). The stack's controllers run with `S3.AllowAnonymous` true, so no signature is checked; set it to false in `config/node.json` and every request, presigned URL, chunk signature, and POST policy is verified against this key pair. |
| WebSockets | ws://127.0.0.1:8002 |
| MCP | http://127.0.0.1:8003/mcp, or TCP `127.0.0.1:8004` |
| RESP | `redis-cli -h 127.0.0.1 -p 6379` |
| PepperX dashboard | http://127.0.0.1:3000 (connect it to `http://127.0.0.1:8000`; there is no sign-in) |
| Switchboard | http://127.0.0.1:9000 (management API, admin token `sbadmin`), http://127.0.0.1:3002 (dashboard) |
| Grafana | http://127.0.0.1:3001 (`admin` / `admin`) |

Then, from your application's side, store and find something over REST:

```bash
curl -X PUT http://127.0.0.1:8000/v1.0/containers \
  -H 'Content-Type: application/json' -d '{"Name":"orders"}'

curl -X PUT 'http://127.0.0.1:8000/v1.0/containers/orders/object?key=2026/order-1001.json' \
  -H 'Content-Type: application/json' \
  -H 'x-pepperx-labels: order,paid' \
  -H 'x-pepperx-tags: customer=acme&region=us-west' \
  -d '{"total":42.50}'

curl 'http://127.0.0.1:8000/v1.0/containers/orders/object?key=2026/order-1001.json'
# {"total":42.50}

# Find it by metadata, across every container
curl -X POST http://127.0.0.1:8000/v1.0/objects/enumerate \
  -H 'Content-Type: application/json' \
  -d '{"Labels":["paid"],"Tags":{"customer":"acme"}}'
```

The same container is an S3 bucket:

```bash
export AWS_ACCESS_KEY_ID=pepperx AWS_SECRET_ACCESS_KEY=pepperx AWS_DEFAULT_REGION=us-west-1
aws --endpoint-url http://127.0.0.1:8001 s3 ls s3://orders/ --recursive
aws --endpoint-url http://127.0.0.1:8001 s3 cp report.pdf s3://orders/reports/report.pdf
```

Redis clients work unchanged. `SELECT n` picks the container `resp<n>`, so these keys land in `resp0`:

```bash
redis-cli -h 127.0.0.1 -p 6379 SET greeting hello
redis-cli -h 127.0.0.1 -p 6379 HSET session:42 user ada visits 1

# The hash, read over REST as a JSON envelope, and a command run without a Redis client
curl 'http://127.0.0.1:8000/v1.0/containers/resp0/object?key=session:42'
# {"Type":"Hash","Encoding":"Utf8","Count":2,"Value":{"user":"ada","visits":"1"}}
curl -X POST 'http://127.0.0.1:8000/v1.0/containers/resp0/command?key=session:42' \
  -H 'Content-Type: application/json' -d '{"Command":"HINCRBY","Arguments":["visits",1]}'
# {"Reply":2}
```

An LLM agent uses MCP. An MCP client does this for you; by hand, open a session, then call a tool:

```bash
SID=$(curl -s -D - -o /dev/null -X POST http://127.0.0.1:8003/mcp -H 'Content-Type: application/json' \
  -d '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"curl","version":"1"}}}' \
  | awk 'tolower($1)=="mcp-session-id:" {print $2}' | tr -d '\r')

curl -X POST http://127.0.0.1:8003/mcp -H 'Content-Type: application/json' -H "MCP-Session-Id: $SID" \
  -d '{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"pepperx_object_read","arguments":{"container":"orders","key":"2026/order-1001.json"}}}'
```

[DATA_TYPES.md](docs/DATA_TYPES.md) describes the JSON envelope for every type, and the command and transaction
interfaces. The [SDKs](sdk/) cover REST and WebSockets with typed clients:

```python
from pepperx import PepperXClient

with PepperXClient("http://127.0.0.1:8000") as client:
    client.create_container("telemetry")
    client.write_object("telemetry", "metrics/cpu.json", b'{"cpu":0.42}',
                        labels=["metric", "cpu"], tags={"resolution": "1m"})
    print(client.read_object("telemetry", "metrics/cpu.json").data)
```

**Other shapes without Warden.** Every published port, image version, the controller count, and the OTLP endpoint come from
[`docker/.env`](docker/.env).

| Shape | How |
|---|---|
| **Scale-out** (default) | `docker compose up -d`: `PEPPERX_NODES` controllers (3) behind Switchboard, and six storage nodes. Add a controller with `docker compose up -d --scale node=4` |
| **Single Durable node** | `docker compose -f compose.single.yaml up -d`: one controller that stores the data itself, on REST 8200, S3 8201, WebSockets 8202, MCP 8203 and 8204, RESP 6382, dashboard 3020 |
| **Memory mode** | `docker compose -f compose.memory.yaml up -d`: one Memory-mode controller on REST 8100, S3 8101, WebSockets 8102, MCP 8103 and 8104, RESP 6381, dashboard 3010. It runs beside the other stacks |
| **No bundled telemetry** | `COMPOSE_PROFILES=` and `PEPPERX_OTLP_ENDPOINT` pointing at your collector |
| **One controller inside your own compose file** | Mount a settings file at `/app/pepperx.json` (see [`docker/config/`](docker/config/)) and do not publish ports beyond the host's loopback or your application's network |

A single node in your own setup, for example a Memory-mode controller published only on the loopback address:

```bash
docker run -d --name pepperx \
  -p 127.0.0.1:8000:8000 -p 127.0.0.1:8001:8001 -p 127.0.0.1:8003:8003 -p 127.0.0.1:6379:6379 \
  -v "$PWD/config/memory.json:/app/pepperx.json:ro" \
  jchristn77/pepperx-server:v0.7.0
```

**A single Durable node is a supported production configuration.** Everything works the same: every
protocol and data type, expiry, notifications, backups, rehydration. What you give up is failover and
rolling restarts: when the controller stops, every protocol is down until it is back. Nothing acknowledged is
lost, because PostgreSQL and the files on disk are the record. There is one copy of each object, so a lost disk takes its objects with it. A single Durable node is not Memory mode:
it keeps everything on disk and can grow to several controllers and storage nodes later
[without copying data](docs/STORAGE.md#from-one-node-to-separate-storage-nodes).

Want sample data to look at? `./factory/reset.sh` (or `reset.bat`) rebuilds the Durable stack from scratch and
seeds containers, objects, and traffic; `./factory/reset.sh --memory` does the same for the Memory stack. Both
delete every object first.

### (A) PepperX as a standalone storage platform, with PepperX.Warden

```
   people, applications, agents, each with a credential
                    │  REST 8000, S3 8001, WebSockets 8002, MCP 8003/8004, RESP 6379,
                    │  management API 9000, Warden dashboard 3000
                    ▼
   edge Switchboard ──> Warden replicas ──> controllers (no published ports) ──> PostgreSQL
                                                                           └─────> storage nodes
```

`compose.warden.yaml` runs an edge Switchboard (the only container that publishes ports) in front of two Warden
replicas, in front of two controllers and three storage nodes, with PostgreSQL holding the `pepperx`, `warden`, and `edge`
databases, the Warden dashboard, and the telemetry profile. Controllers and storage nodes publish nothing: in this stack PepperX is
reachable only through Warden.

The stack pulls the images of Warden, its dashboard, the PepperX server, and the storage node:

```bash
docker compose -f compose.warden.yaml up -d
curl http://127.0.0.1:8000/v1.0/api/ready      # {"ready":true,...} once a replica and a controller are up
```

To run your own build instead, build the four images from the repository root, then start the stack from
`docker/` with the local tags:

```bash
cd ..
docker build -f docker/warden/server/Dockerfile -t pepperx-warden:local .
docker build -f docker/warden/dashboard/Dockerfile -t pepperx-warden-dashboard:local .
docker build -f docker/server/Dockerfile -t pepperx-server:local .
docker build -f docker/storage/Dockerfile -t pepperx-storage:local .
cd docker

export WARDEN_IMAGE=pepperx-warden WARDEN_DASHBOARD_IMAGE=pepperx-warden-dashboard WARDEN_VERSION=local \
  WARDEN_NODE_IMAGE=pepperx-server WARDEN_STORAGE_IMAGE=pepperx-storage WARDEN_NODE_VERSION=local
docker compose -f compose.warden.yaml up -d
curl http://127.0.0.1:8000/v1.0/api/ready      # {"ready":true,...} once a replica and a controller are up
```

It uses the same published ports as `compose.yaml`, so run one of the two at a time (or move one; see
[`docker/README.md`](docker/README.md#running-beside-another-stack)).

**Sign in.** Open the Warden dashboard at http://127.0.0.1:3000 and sign in as the system administrator
**`admin@pepperx`** with password **`password`**. On its first start Warden creates the protected default tenant,
whose ID is **`default`**, and puts an example container, `example`, in it, holding `hello.txt`. The same sign-in
works from the command line:

```bash
TOKEN=$(curl -s -X POST http://127.0.0.1:9000/v1.0/token \
  -H "x-email: admin@pepperx" -H "x-password: password" | jq -r .token)

# An administrator names the tenant on the data plane
curl -H "Authorization: Bearer $TOKEN" -H "x-tenant-guid: default" \
  "http://127.0.0.1:8000/v1.0/containers/example/object?key=hello.txt"
# Hello from PepperX.Warden! ...
```

> [!WARNING]
> `admin@pepperx` / `password`, the administrator API key, and the token and secret keys in `docker/.env` are public
> development defaults. Change them, and put TLS in front of the edge, before the stack is reachable by anyone
> else. [`docker/README.md`](docker/README.md#warden-credentials) lists every credential and where to change it.

**Create a tenant, a user, and a credential** on the management API (port 9000). The same steps are in the
dashboard (Tenants, then Access), and its setup wizard walks through them.

```bash
# A tenant
TENANT=$(curl -s -X PUT http://127.0.0.1:9000/v1.0/tenants \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"name":"acme"}' | jq -r .id)

# A user who administers that tenant (and can sign in to the dashboard with the tenant ID)
USER_ID=$(curl -s -X PUT http://127.0.0.1:9000/v1.0/tenants/$TENANT/users \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"firstName":"Ana","email":"ana@acme.example","password":"correct-horse-1","isTenantAdmin":true}' | jq -r .id)

# A credential (an access key and a secret key) owned by that user. The secret is shown once.
CRED=$(curl -s -X PUT http://127.0.0.1:9000/v1.0/tenants/$TENANT/credentials \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d "{\"userId\":\"$USER_ID\",\"name\":\"app\"}")
CRED_ID=$(echo "$CRED" | jq -r .credential.id)
ACCESS_KEY=$(echo "$CRED" | jq -r .credential.accessKey)
SECRET_KEY=$(echo "$CRED" | jq -r .secretKey)

# A credential gets nothing until it is granted something: here, every container operation in the tenant
curl -s -X PUT http://127.0.0.1:9000/v1.0/tenants/$TENANT/credentialscopeassignments \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d "{\"credentialId\":\"$CRED_ID\",\"roleName\":\"ContainerAdmin\",\"resourceScope\":\"Tenant\"}"
```

**Use it on every protocol.** The credential belongs to `acme`, so it sees only `acme`'s containers, under the
names `acme` gave them; another tenant may have its own `images`, and neither can see the other's.

```bash
# REST: access key and secret key headers (or a session token from POST /v1.0/token, or a signed request)
curl -X PUT http://127.0.0.1:8000/v1.0/containers \
  -H "x-access-key: $ACCESS_KEY" -H "x-secret-key: $SECRET_KEY" \
  -H "Content-Type: application/json" -d '{"Name":"images"}'
curl -X PUT "http://127.0.0.1:8000/v1.0/containers/images/object?key=hello.txt" \
  -H "x-access-key: $ACCESS_KEY" -H "x-secret-key: $SECRET_KEY" \
  -H "Content-Type: text/plain" -d 'hello from acme'

# S3: the same keys, with Signature Version 4 (verified), region us-west-1, path-style (virtual-hosted needs a base domain)
AWS_ACCESS_KEY_ID=$ACCESS_KEY AWS_SECRET_ACCESS_KEY=$SECRET_KEY AWS_DEFAULT_REGION=us-west-1 \
  aws --endpoint-url http://127.0.0.1:8001 s3 ls s3://images/

# RESP: AUTH <access key> <secret key>, which redis-cli sends for --user and --pass
redis-cli -h 127.0.0.1 -p 6379 --user "$ACCESS_KEY" --pass "$SECRET_KEY" SET greeting hello
redis-cli -h 127.0.0.1 -p 6379 --user "$ACCESS_KEY" --pass "$SECRET_KEY" GET greeting

# MCP over HTTP: the same headers on every request
H=(-H "x-access-key: $ACCESS_KEY" -H "x-secret-key: $SECRET_KEY" -H "Content-Type: application/json")
SID=$(curl -s -D - -o /dev/null -X POST http://127.0.0.1:8003/mcp "${H[@]}" \
  -d '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"curl","version":"1"}}}' \
  | awk 'tolower($1)=="mcp-session-id:" {print $2}' | tr -d '\r')
curl -X POST http://127.0.0.1:8003/mcp "${H[@]}" -H "MCP-Session-Id: $SID" \
  -d '{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"pepperx_object_read","arguments":{"container":"images","key":"hello.txt"}}}'
```

WebSockets take the same headers on the upgrade (or `access_token` in the query string, for browsers), and MCP over
TCP starts with a `warden/authenticate` request. [WARDEN.md](docs/WARDEN.md) explains tenants, roles, and every
authentication scheme; [WARDEN_REST_API.md](docs/WARDEN_REST_API.md) is the management API reference.

Want a populated stack? `./factory/reset.sh --warden` deletes everything, restarts the stack, and seeds the tenants
`acme` and `globex` with users, credentials, roles, containers, and traffic; the seeded keys are written to
`docker/warden/seed/credentials.local.json`. `--empty` skips the seed.

### Building the images

The compose files in `docker/` pull published images. To build and push multi-architecture
images (`linux/amd64` and `linux/arm64/v8`) to Docker Hub with Docker Build Cloud:

```bash
./build-all.sh v0.7.0          # build-all.bat on Windows
```

That builds `jchristn77/pepperx-server`, `jchristn77/pepperx-storage`, `jchristn77/pepperx-dashboard`, `jchristn77/pepperx-warden`, and
`jchristn77/pepperx-warden-dashboard`, tagged with the version and `latest`. `build-server.*`, `build-storage.*`, `build-dashboard.*`,
`build-warden.*`, and `build-warden-dashboard.*` do one each. For a single-architecture image on your own machine,
use `docker build` as above; [`docker/README.md`](docker/README.md#running-a-local-build) shows how to run it.

**Upgrading.** Read the release's CHANGELOG entry. A release that changes the schema (0.1.x to 0.2.0,
0.2.0 to 0.3.0, 0.3.0 to 0.4.0, 0.4.0 to 0.5.0, 0.5.0 to 0.6.0, 0.6.0 to 0.7.0) needs every controller stopped first; do not mix versions against one database. If you pulled the 0.3.0
images before the publication of 2026-12-17, pull again: it fixes security faults in PepperX.Warden. Images of 2026-12-16 and before may
also lack schema migrations 9 and 10 and a fix for Durable controllers that crashed under their first load, so move every Durable controller
together. The images of 2026-12-18 add migrations 14 to 17: stop every Durable controller before you start one on them. See
[Operations: Upgrading](docs/OPERATIONS.md#upgrading) and `docker/update.sh`. Data of 0.4.0 or earlier also has to be
[converted](docs/OPERATIONS.md#converting-the-storage-of-040-or-earlier).

---

## Using the dashboard

**Without Warden**, open http://127.0.0.1:3000 (3020 for the single-node stack, 3010 for the Memory stack) and enter a controller's REST endpoint.
There is no login: PepperX is unauthenticated, so the connect screen only establishes which controller you are
operating. That address and the controller's mode stay visible in the header, because with several interchangeable controllers
it is the only thing telling you where a destructive action will land.

| View | What it's for |
|---|---|
| **Home** | Controller state at a glance: counts, keys by type, storage, traffic over time, and anything needing attention. In Memory mode, a memory gauge, hit rate, evictions, and the policy; in Durable mode, snapshot lag. |
| **Data** | Tabs for Containers (create, tag, browse, snapshot, clone, delete; deleting a non-empty container makes you type its name), Objects (upload with labels, tags, and freeform JSON; filter by prefix, label, tag, or value type; a viewer for every data type, an envelope editor, and a command console on each key), Uploads (S3 multipart uploads in progress), Search (metadata filters across every container), Query (search indexes, a query box, and an aggregate builder), Backups (Durable mode), and Snapshots (every container's, deleted ones' too). A container has its own Snapshots tab (take, browse, compare with live, roll back and undo, restore, clone, and schedules) and Lineage tab. Tables of deletable records offer multi-select and "Delete selected". |
| **Analytics** | Request history (every REST request, with full detail and success and failure filters) and traffic, latency, errors, connections, uploads, capacity, and inventory over time on every protocol, up to the last 90 days. Click a bar in a chart to narrow to that moment. Links to Grafana, Prometheus, Tempo, and Loki. |
| **API Explorer** | Run any endpoint against the live controller. Operations come from the controller's own OpenAPI document. Container parameters are chosen from a list, and a credential (bearer token, Basic, or an API key in a header or the query string) can be attached for a gateway in front of PepperX. |
| **Cluster** | Every controller and storage node with its state, and draining, returning, and retiring storage nodes. |
| **Storage** | Whether the data is safe and what repair is doing, with tabs for Volumes, Policies (copies or erasure coding), Jobs, and Rebalance. A container's protection is set on the container. In Memory mode it is read-only. |
| **Controller** | Tabs for Capacity (where storage or memory is going, which controllers are alive, and rehydration), Connect (where each protocol listens, and client snippets), and Settings (how this controller is configured; which changes apply live and which need a restart). |

Theme and language are in the header. First run against an empty controller offers a short setup path that
explains both modes; you can relaunch it from Settings.

**With Warden**, the Warden dashboard (http://127.0.0.1:3000 in the Warden stack) signs in with an email and password
(or an access key), shows only what the signed-in role may open, and has a tenant switcher for administrators. It
adds request history, audit, and administration of tenants, users, credentials, roles, and grants, plus the proxy's
controllers and replicas, and serves the same data, snapshot, analytics, backup, and capacity views through Warden for the selected
tenant. See [`dashboard/warden/`](dashboard/warden/).

---

## PepperX.Warden

PepperX trusts whoever can reach its ports. That is fine on a private network with one application in front of it,
and wrong the moment two teams, two customers, or a browser need to share a cluster. PepperX.Warden is the answer
that lives in this repository: a separate server that takes over every port PepperX exposes and puts
authentication, tenants, role-based access control, and an audit trail in front of the controllers. The controllers themselves
do not change, and PepperX without Warden keeps working exactly as before.

Clients keep their protocols, their ports, and their tools. What they add is a credential: a bearer token or an
access key on REST, WebSockets, and MCP, AWS Signature Version 4 on S3, `AUTH` on RESP, and a
`warden/authenticate` request on MCP over TCP. Each tenant gets its own container namespace, so two tenants can both
own a container called `images`, and neither can see, list, search, subscribe to, or back up the other's. Warden
rewrites names in both directions on every protocol, and anything it cannot classify is refused rather than passed
through: an unknown REST route is a `404`, an S3 operation PepperX does not implement a `501`.

| What | State |
|---|---|
| All six data planes (REST, S3, WebSockets, MCP over HTTP, MCP over TCP, RESP), authentication, RBAC, audit, request history | Built; the suites run with Warden's database on SQLite, PostgreSQL, MySQL, and SQL Server |
| NFS and SMB for tenants ([FILES.md](docs/FILES.md#through-warden)) | Built, off by default |
| Management API, OpenAPI, controller status and drain, rolling restarts, listener TLS | Built |
| Warden dashboard (`dashboard/warden`) | Built |
| Docker stack, factory reset and seed data, `smoke.py --warden` with breach checks | Built |
| Failover drills under load in the Docker stack (`smoke.py load --warden --failover`) | Run: [results](docs/WARDEN.md#failover-drills) |

Warden first ships in 0.3.0. Start with
[WARDEN.md](docs/WARDEN.md) for the design and settings and [WARDEN_REST_API.md](docs/WARDEN_REST_API.md) for the
management API.

### AOT support

**Not supported.** Neither PepperX nor PepperX.Warden is published as a native AOT binary. Warden embeds Switchboard
and serializes its JSON through reflection, and native AOT cannot carry either. Both ship as container images built from
the ordinary .NET runtime.

---

## Security

PepperX comes in two security postures, and which one you run decides what protects your data.

### PepperX on its own (deployment B)

**A controller does not authenticate or authorize anything except, optionally, S3.** It is built to run on a
private network behind a service that does its own access control.

- **Every REST, WebSocket, MCP, and RESP endpoint answers anyone who can reach the port.** That includes deleting
  containers, `FLUSHALL`, backups, restores and rehydration. It also includes reading and replacing the controller's
  settings: `GET /v1.0/admin/settings` hides the database password and the S3 keys, but `GET
  /v1.0/admin/settings/raw` returns the whole settings file, credentials included, and `PUT` on either route changes
  them.
- **S3 is open by default.** With `S3.AllowAnonymous` true (the default), unsigned requests and requests signed with
  any key are accepted and no signature is checked; the static keys exist only because most S3 clients refuse to send
  an unsigned request. Set `S3.AllowAnonymous` to false to require Signature Version 4 (or 2) with the controller's one
  static access key and secret: anything else gets `403`. Presigned URLs and browser POST uploads signed with that
  pair work in that mode, expired or tampered ones get `403`, and the chunk and trailer signatures of a streamed
  upload are checked as it arrives.
- **RESP has no password.** It behaves like Redis's `default` user with `nopass`: `AUTH default <anything>` succeeds,
  `AUTH <password>` alone gets Redis's "no password configured" error, and any other user gets `WRONGPASS`.
- **TLS** is not terminated by a controller: every HTTP, RESP, and MCP listener is plain text (`Ssl` true is refused at startup). Terminate TLS at a load balancer or at Warden's edge.
- **NFS trusts its clients.** An export admits clients by network address and believes the user IDs they send. SMB has accounts. Both are off by
  default ([FILES.md](docs/FILES.md#security)). TLS for NFS is the one certificate a controller can have (`Nfs.Tls`).
- **Storage nodes answer only requests signed with the cluster key.** Change the key that the Docker stack comes with, and let only controllers
  reach their port, 8010. Who has the key can read and delete everything ([threat model](docs/STORAGE.md#threat-model)).
- **Do not publish a controller's ports to the internet** or to any network you do not trust. Bind them to a private
  network and put your own authenticated application in front of the controller.

### Behind PepperX.Warden (deployment A)

[PepperX.Warden](#pepperxwarden) authenticates and authorizes every request on every protocol before it reaches a
controller: session tokens, access keys and secrets, signed requests, AWS Signature Version 4 on S3, `AUTH` on RESP, and
the administrator API key on the management port. Passwords are stored as PBKDF2 hashes. Each request is checked
against role-based permissions within its tenant. Denials and control-plane changes are written to an audit log and
HTTP requests to request history, and failed sign-ins are rate limited (10 in 5 minutes per address, email and access
key). Every listener can terminate TLS.

The controllers behind Warden are still deployment-B controllers, so they must be reachable only from Warden. The Docker stack
(`docker/compose.warden.yaml`) publishes no port of a controller or storage node; only the edge, plus Prometheus and Tempo on `127.0.0.1`.

The stack's defaults are public development values. Before real use:

- Change the administrator sign-in (`admin@pepperx` / `password`), the administrator API key, the token and secret
  encryption keys (`WARDEN_ADMIN_API_KEY`, `WARDEN_TOKEN_KEY`, `WARDEN_SECRET_KEY`), and the PostgreSQL and Grafana
  passwords.
- Terminate TLS at the edge or on Warden's listeners, then set `Security.AllowSecretsWithoutTls` to false. The
  stack sets it to true so passwords and secret keys work over plain HTTP behind the edge.
- The edge publishes its ports on every interface; bind them to the addresses you mean to serve.

See [WARDEN.md](docs/WARDEN.md#authentication) and [Operations: Security](docs/OPERATIONS.md#security).

---

## Documentation

| | |
|---|---|
| [REST API](docs/REST_API.md) | The complete surface |
| [Files](docs/FILES.md) | Files over NFS and SMB: the model, turning them on, what each protocol sees, limits, clients, security. Start here |
| [Filesystem API](docs/FILESYSTEM_API.md) | A container as folders, files and symlinks over REST, WebSockets, MCP and the SDKs |
| [NFS](docs/NFS.md) | Containers over NFS v3, v4.0, v4.1 and v4.2: exports, mounting, squash, mode bits, locks across nodes, settings |
| [SMB](docs/SMB.md) | Containers as SMB shares for Windows, macOS and Linux clients: shares, accounts, durability, and several controllers |
| [S3](docs/S3_API.md), [RESP](docs/RESP_API.md), [WebSockets](docs/WEBSOCKETS_API.md), [MCP](docs/MCP_API.md) | Per-protocol references, each with a "Through Warden" section |
| [S3 compatibility](docs/S3_COMPATIBILITY.md), [RESP compatibility](docs/RESP_COMPATIBILITY.md) | What PepperX supports of S3 and Redis, what differs, what is not supported, and every extension beyond them |
| [Data types](docs/DATA_TYPES.md) | Every type, the JSON envelope, how each protocol reads and writes it, and the command interface |
| [Scripting](docs/SCRIPTING.md) | Lua scripts and functions for application developers: examples, client libraries, job queues, limits, errors |
| [Search](docs/SEARCH.md) | The Query Engine (`FT.*`) |
| [Memory mode](docs/MEMORY_MODE.md) | Choosing a mode, memory limits and eviction, sizing, and moving from Redis |
| [Versioning](docs/VERSIONING.md) | Object versioning: versions, delete markers, retention, and how each protocol reads them |
| [Backups](docs/BACKUPS.md) | Backups, restores, and extent references in Durable mode |
| [Snapshots and clones](docs/SNAPSHOTS.md) | Point-in-time container snapshots: reading them in place, rollback, restore, clones, schedules, and costs |
| [Telemetry](docs/TELEMETRY.md) | Metrics, traces, logs, and the Grafana dashboards |
| [Background jobs](docs/JOBS.md) | Background jobs, schedules, and liveness loops |
| [Analytics](docs/ANALYTICS.md) | Built-in request, latency, and capacity analytics: what is measured, tiers, privacy, and the routes |
| [Caching](docs/CACHING.md) | The per-container object cache: settings, coherence across controllers, tuning |
| [Architecture](docs/ARCHITECTURE.md) | The processes, where data lives, and the deployment shapes in diagrams |
| [Storage](docs/STORAGE.md) | Storage nodes, protection policies, failures and repair, drains, sizing, threat model, key rotation |
| [Multiprotocol storage layout](docs/MULTIPROTOCOL_STORAGE_LAYOUT.md) | How the data of every protocol is stored, read back, and protected, with the rows and files of each kind of write |
| [High availability](docs/HIGH_AVAILABILITY.md) | Running controllers behind Switchboard or Warden: balancing, failover, PROXY protocol, single points of failure |
| [Operations](docs/OPERATIONS.md) | Configuration, scaling, rolling restarts, upgrades, backups, monitoring, troubleshooting, security |
| [Warden](docs/WARDEN.md), [Warden management API](docs/WARDEN_REST_API.md) | Authentication, tenants, and access control in front of PepperX |
| [`docker/`](docker/) | Both deployments: the highly available, Memory, and Warden compose stacks, resets, updates, smoke tests, images |
| [`sdk/`](sdk/) | C#, Python, and JavaScript clients, with Warden authentication and management clients |
| [`dashboard/`](dashboard/), [`dashboard/warden/`](dashboard/warden/) | The PepperX and Warden dashboards |
| [`postman/`](postman/) | Postman collections and environments for PepperX and Warden |
| [CHANGELOG](CHANGELOG.md) | Release history |
| [`docs/`](docs/) | Every document above, indexed |
| [`archive/`](archive/) | Completed design plans (caching, multipart, HA, 0.2.0, S3 improvements, versioning, storage, snapshots, file protocols) |
| [Redis comparison](docs/REDIS_PERFORMANCE_COMPARISON.md) | Memory-mode benchmarks against Redis 8.12.1 |

A running controller always serves its own contract at `/openapi.json`, with Swagger UI at `/swagger`. Warden serves its
management API's contract at `/openapi.json` on port 9000.

---

## Testing

```bash
docker compose -f docker/compose.test.yaml up -d --wait

dotnet run --project src/Test.Automated   # console runner
dotnet test src/Test.Xunit                # xUnit
dotnet test src/Test.Nunit                # NUnit
```

All three execute the same [Touchstone](https://www.nuget.org/packages/Touchstone) descriptors, so a
test written once runs everywhere. Every suite that can run in both modes does: Memory-mode cases
always run, and Durable-mode cases skip rather than fail when PostgreSQL is unreachable. The test
compose file also starts Redis 8.12.1 on port 6391; the parity suites run the same command scripts
against PepperX in both modes and against that Redis, in RESP2 and RESP3, and require identical
replies (they skip that half when Redis is not running). The console runner takes `--suite <id>`
(repeatable) to run a subset, for example `--suite RespHash --suite ObjectExpiry`, and `--provider <name>`
(`postgresql`, `mysql`, `sqlserver`) to run Warden's suites on another database than SQLite.

`tests/` holds client interop scripts (redis-py, ioredis), a `redis-benchmark` wrapper, and a Newman
runner for the Postman collections (controller and Warden), each exiting non-zero on a mismatch. `Test.Performance` runs a
workload gauntlet reporting throughput and latency percentiles, and `--mode warden` measures Warden's overhead
([`bench/`](bench/)). `bench/scripts.sh` measures Lua scripts.

---

## Contributing

### Filing an issue

Bugs and feature requests: **https://github.com/jchristn/PepperX/issues**

A good report includes the PepperX version (`GET /` returns it), the mode, which protocol you were
using, whether Warden is in front, what you expected, and what happened. If a controller is involved,
`GET /v1.0/admin/settings` gives a credential-free view of its configuration that is usually the fastest way to
see the problem.

### Starting a discussion

Questions, ideas, and "is this the right tool for X" belong in
**https://github.com/jchristn/PepperX/discussions** rather than the issue tracker. Design feedback is
especially welcome while the interfaces are still moving.

### Pull requests

Run the test suite and `dotnet build -c Release` (warnings are errors) before opening one. Dashboard
changes should also pass `npm test` and `npm run lint`.

---

## License

[MIT](LICENSE.md), © 2026 Joel Christner

The Lua interpreter in `src/PepperX.Core/Scripting/Lua/` is a vendored and modified copy of
[Lua-CSharp](https://github.com/nuskey8/Lua-CSharp) (MIT). See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
