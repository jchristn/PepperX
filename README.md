<div align="center">

  <img src="assets/logo.png" alt="PepperX" width="150" height="150">

  # PepperX

  **A protocol-agnostic storage backend: key-value storage with native Redis data types and searchable metadata, reachable over REST, S3, Redis RESP, WebSockets, and MCP from one namespace, in a durable multi-node mode or a single-node in-memory mode.**

  [![Status](https://img.shields.io/badge/status-alpha-orange)](#status)
  [![Version](https://img.shields.io/badge/version-0.2.0-blue)](CHANGELOG.md)
  [![License](https://img.shields.io/badge/license-MIT-green)](LICENSE.md)
  [![.NET](https://img.shields.io/badge/.NET-10.0-512BD4)](https://dotnet.microsoft.com/)

</div>

---

## Status

**Alpha, v0.2.0.** Everything documented here works and is covered by tests: 5,384 backend test cases
on the console runner, with the same suites run by xUnit and NUnit, on .NET 10, plus Redis parity
scripts that compare replies with a real Redis 8.12.1. It has not been run in production. Interfaces,
the database schema, and the on-disk extent format may change before 1.0. Pin your versions.

---

## What it is

PepperX is a key-value store. A value is either arbitrary bytes (a string) or one of the Redis data
types: hash, list, set, sorted set, stream, JSON document, Bloom filter, Cuckoo filter, Count-min
sketch, Top-K, t-digest, time series, or vector set. Every key, whatever its type, carries metadata
you can search on and extend, in three forms: a flat list of labels, key/value tags, and a
freeform JSON object. Labels and tags give you fine-grained filtering; the JSON object holds whatever
else your application needs, without a schema change.

| Form | Example | Searchable |
|---|---|:---:|
| **Labels** | `["invoice", "2026", "paid"]` | yes |
| **Tags** | `{"customer": "acme", "region": "us-west"}` | yes |
| **Object** | any JSON, arbitrarily nested | stored and returned |

Objects live in containers, which map one-to-one onto S3 buckets and onto RESP databases. The same
data is reachable over five protocols at once, against one namespace: every protocol sees the same
copy, so there is nothing to synchronize.

| Protocol | Port | Use it for |
|---|---|---|
| [**REST**](docs/REST_API.md) | 8000 | The complete surface. Application backends, admin tooling, and anything that speaks HTTP and JSON. Reads and writes every data type as JSON, and runs data-type commands and transactions without a Redis client. Ships an OpenAPI document and Swagger UI. |
| [**S3**](docs/S3_API.md) | 8001 | Object storage for anything already built on S3 (data pipelines, backup and archive targets, existing S3 applications), using the AWS CLI and SDKs unchanged, including multipart upload for large objects. |
| [**Redis RESP**](docs/RESP_API.md) | 6379 | Code that already speaks Redis: strings, every core and Redis 8 data type, the Query Engine, transactions, pub/sub, keyspace notifications, and blocking commands. |
| [**WebSockets**](docs/WEBSOCKETS_API.md) | 8002 | REST-equivalent operations over one long-lived connection, plus change notifications, for services doing high request volume without per-call HTTP overhead. |
| [**MCP**](docs/MCP_API.md) | 8003 / 8004 | Tool access for LLM agents: store, read, search, and run data-type commands as discoverable tool calls, each with a full JSON Schema. |

### Two modes

Every node runs in one of two modes, chosen at startup. See [MEMORY_MODE.md](docs/MEMORY_MODE.md).

| | **Durable mode** | **Memory mode** |
|---|---|---|
| Storage | PostgreSQL (metadata and data-type members) plus extent files on a shared volume | Process memory only |
| Nodes | Any number, interchangeable behind a load balancer | One |
| Persistence | Full. Survives restarts; the database can be rebuilt from the extent files | **None. Data is lost when the process stops** |
| Limits | Disk and PostgreSQL capacity | A memory limit with Redis's eight eviction policies |
| Backups | Yes ([BACKUPS.md](docs/BACKUPS.md)) | Refused |
| Use it for | Data you need to keep, shared by several nodes | A cache, session store, rate limiter, queue, or leaderboard on one node, at lower latency |

Both modes run the same data types, commands, and protocols with the same replies. A Memory node
shares nothing with any other node, so two Memory-mode nodes behind a load balancer are two unrelated
datasets.

---

## Why you'd use it

**A single backend for many kinds of client.** One namespace answers to five protocols at once, so an
application backend on HTTP, a data pipeline on S3, a service that speaks Redis, and an LLM agent on
MCP all read and write the same objects. A hash written with `HSET` reads as JSON over REST, and a
sorted set written as JSON over REST answers `ZRANGE` over RESP. Adding a protocol means pointing a
different client at the same node; there is no second store to keep in sync.

**Redis data types without a separate Redis.** Hashes, lists, sets, sorted sets, streams with consumer
groups, geospatial indexes, HyperLogLog, bitmaps, JSON, the probabilistic sketches, time series, vector
sets, and `FT.*` search over hashes and JSON documents are native values, atomic per command. In
Durable mode they are persistent and work across every node: a counter incremented from two nodes at
once ends at the right value, and a blocked `BLPOP` on one node is served by a push on another.

**A durable layer for applications that are growing.** In Durable mode, extent files are the system of
record for strings, and typed snapshot files back every structured value. Each extent carries its key,
labels, tags, metadata, and a SHA-256 checksum in a header ahead of the payload. Capacity and
throughput grow by adding stateless nodes behind a load balancer, with no leader election and no
resharding.

**Recoverable storage for data you cannot afford to lose.** Because every extent is self-describing,
the metadata database can be rebuilt from storage alone, and that path is tested. String writes are
immutable and atomically repointed, deletes drain in-flight reads across the cluster before destroying
anything, and backups pin a point-in-time view of a container or a node without copying payloads.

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
access control and business logic.

### What it is not

- **Not authenticated.** PepperX is backend infrastructure meant to sit behind a service that does its
  own access control. See [Security](#security).
- **Not all of Redis.** Durable mode pays a PostgreSQL transaction per command, so it is slower than
  Redis and is chosen for persistence and multiple nodes, not latency. Memory mode is the low-latency
  mode, but it is one node with no persistence. Neither mode supports Lua scripting or functions
  (`EVAL`, `FUNCTION`), ACLs, loading third-party modules (`MODULE LOAD`), the Redis Cluster protocol,
  replication, sharded pub/sub, `MONITOR`, or `WAIT`. Memory-mode persistence is not available in
  0.2.0. [RESP_API.md](docs/RESP_API.md) lists every command and every known difference.
- **Not a full S3.** Buckets and objects, with ranged and large-object reads, multi-object delete,
  server-side `CopyObject`, bucket and object tags, and the full multipart lifecycle. No versioning,
  ACLs, or lifecycle rules.

---

## Capabilities

| Capability | What it does |
|---|---|
| **Native data types** | Strings (with bitmaps, bitfields, and HyperLogLog), hashes with per-field expiry, lists, sets with per-member expiry, sorted sets, geospatial indexes, and streams with consumer groups, each stored in a structure built for it, in both modes. See [DATA_TYPES.md](docs/DATA_TYPES.md). |
| **Redis 8 types** | JSON documents (JSONPath and legacy paths), Bloom and Cuckoo filters, Count-min sketches, Top-K, t-digest, time series with labels and compaction rules, and vector sets with quantization and filtered similarity search. `DUMP` and `RESTORE` use Redis's format for every type, so values move between Redis and PepperX. |
| **Query Engine** | `FT.CREATE`, `FT.SEARCH`, `FT.AGGREGATE`, and the rest of `FT.*` over hashes and JSON documents: text, tag, numeric, geo, and vector fields. The index is updated in the same atomic step as the write that changes a key, on every protocol. See [SEARCH.md](docs/SEARCH.md). |
| **Server features** | `MULTI`/`EXEC`/`WATCH` transactions, pub/sub, keyspace notifications (also fired by REST, S3, WebSocket, and MCP writes, expiry, and eviction), and blocking commands. In Durable mode all four work across nodes. |
| **Binary-safe keys** | A key is a byte string, as in Redis: keys that are not valid UTF-8 and the empty key work over RESP and the command interface in both modes, and the JSON protocols carry such keys as `KeyBase64`. See [RESP_API.md](docs/RESP_API.md#keys-and-values). |
| **JSON on every protocol** | REST, S3, WebSockets, and MCP read any structured value as a JSON envelope and write one by sending the same envelope. REST, WebSockets, and MCP also run single commands and atomic transactions through a command interface. |
| **Memory mode** | One node, everything in memory, with `Storage.Memory.MaxMemoryBytes` and Redis's eviction policies (`noeviction`, `allkeys-lru`, `allkeys-lfu`, `allkeys-random`, `volatile-lru`, `volatile-lfu`, `volatile-random`, `volatile-ttl`), changeable without a restart. |
| **Backups** | Durable mode: a backup of a container or of the node is a database record that references the extents of every object. Nothing a backup references is destroyed, and a restore copies no payloads. See [BACKUPS.md](docs/BACKUPS.md). |
| **Immutable string extents** | A string write never mutates: a replace writes a new extent and atomically repoints the key, so readers already streaming the old one finish safely. Structured values change in place under a per-key lock. |
| **Metadata search** | Filter by label, tag, key prefix, suffix, value type, and creation window, within a container or across all of them. |
| **Rehydration** | `POST /v1.0/admin/rehydrate` verifies, repairs, or rebuilds the metadata database from raw storage, including structured values as of their last snapshot. |
| **Safe deletes** | Deletes tombstone, drain in-flight read leases cluster-wide, then destroy. A read that has begun always completes. |
| **Per-container caching** | Durable mode: an optional in-memory read and write-through cache per container for strings (FIFO or LRU, size- and memory-bounded). See [CACHING.md](archive/CACHING_PLAN.md). |
| **Object expiry** | An expiry per key on every protocol (REST, S3 user metadata, Redis `EXPIRE`/`SET EX`, WebSockets, MCP), with an optional per-container default TTL. Expired keys are invisible at once. |
| **Change notifications** | WebSocket clients subscribe to writes, in-place modifications, metadata updates, deletes, expiry changes, expirations, and backup events, filtered by container, key prefix, event type, and value type, from every node in the cluster. |
| **Checksums** | SHA-256 on every string payload, returned on every read, optionally verified on read. |
| **Observability** | OpenTelemetry metrics, traces, and logs with provisioned Grafana dashboards, including Memory and Data Types dashboards. See [TELEMETRY.md](docs/TELEMETRY.md). Every request is also captured with timing, headers, and bodies. |
| **Analytics** | Built in, with no telemetry stack needed: request counts, errors, throughput, and latency split into time to first byte and total (p50 to p99.9) for every protocol and operation, plus connections, multipart uploads, capacity, slow requests, and top keys, over the last hour, day, week, or month. Merged across nodes in Durable mode, bounded in memory in Memory mode. See [ANALYTICS.md](docs/ANALYTICS.md). |
| **Admin dashboard** | React console in six languages (English, Spanish, French, German, Chinese, Japanese), with light and dark themes, a viewer and editor for every data type, a command console, a Query Engine view, and backups. |

---

## Getting started

PepperX is deployed with the [Docker](https://docs.docker.com/get-docker/) environment in this
repository, which wires the pieces together the way the platform expects. Docker is the supported
path; running the server binary yourself is only appropriate for reading the code.

### Durable mode

```bash
git clone https://github.com/jchristn/PepperX.git
cd PepperX/docker
docker compose up -d
```

That brings up a highly available cluster: two PepperX nodes behind
[Switchboard](https://github.com/jchristn/switchboard) v7, which health-checks them, spreads requests
across them, and fails over when one stops. It also starts PostgreSQL, the PepperX and Switchboard
dashboards, and an OpenTelemetry stack (collector, Prometheus, Tempo, Loki, Grafana). Only Switchboard
publishes ports, on PepperX's usual port layout:

| | |
|---|---|
| **Dashboard** | http://localhost:3000 (connect it to `http://localhost:8000`) |
| REST | http://localhost:8000, Swagger UI at `/swagger` |
| S3, WebSockets, MCP | `:8001`, `:8002`, `:8003` (HTTP) and `:8004` (TCP) |
| RESP | `redis-cli -p 6379` |
| Switchboard management | http://localhost:9000 (API), http://localhost:3002 (dashboard) |
| Grafana | http://localhost:3001 (`admin` / `admin`) |

Add a node with `docker compose up -d --scale node=3`. See
[High availability](docs/HIGH_AVAILABILITY.md) and [Operations](docs/OPERATIONS.md).

### Memory mode

```bash
cd PepperX/docker
docker compose -f compose.memory.yaml up -d
```

That brings up one Memory-mode node and its dashboard, with no PostgreSQL and no extent volume. Its
container has a 2 GB memory limit (`PEPPERX_MEMORY_LIMIT`), and the node's data limit follows from it.

| | |
|---|---|
| **Dashboard** | http://localhost:3010 (connect it to `http://localhost:8100`) |
| node REST | http://localhost:8100, Swagger UI at `/swagger` |
| RESP | `redis-cli -p 6381` |
| Grafana | http://localhost:3011 (with the `telemetry` profile) |

The two stacks use different ports and project names, so both can run on one host. The dashboard
shows a permanent banner on a Memory-mode node: "Memory mode: single node, data is lost on restart."

Want sample data to look at? `./factory/reset.sh` (or `reset.bat`) rebuilds the Durable stack from
scratch and seeds containers, objects, and traffic; `./factory/reset.sh --memory` does the same for the
Memory stack.

### Deployment shapes

Every published port, image version, the node count, and the OTLP endpoint come from
[`docker/.env`](docker/.env). Change them there or override any of them in the shell.

| Shape | How |
|---|---|
| **Highly available** (default) | `docker compose up -d`: `PEPPERX_NODES` nodes (2) behind Switchboard |
| **Single Durable node** | `PEPPERX_NODES=1` |
| **Memory** | `docker compose -f compose.memory.yaml up -d` |
| **Behind PepperX.Warden** | `docker compose -f compose.warden.yaml up -d`: authentication and tenants in front of the nodes ([PepperX.Warden](#pepperxwarden)) |
| **No bundled telemetry** | `COMPOSE_PROFILES=` and `PEPPERX_OTLP_ENDPOINT` pointing at your collector |

**A single Durable node is a supported production configuration.** Everything works the same: every
protocol and data type, expiry, notifications, backups, rehydration. What you give up is failover and
rolling restarts: when the node stops, every protocol is down until it is back. Nothing acknowledged is
lost, because PostgreSQL and the extent files are the record. A single Durable node is not Memory mode:
it keeps everything on disk and can grow to more nodes later with no migration.

**Upgrading.** Read the release's CHANGELOG entry. A release that changes the schema (0.1.x to 0.2.0)
needs every node stopped first; do not mix versions against one database. See
[Operations: Upgrading](docs/OPERATIONS.md#upgrading).

**Running beside another stack.** Set the `PEPPERX_*_PORT` variables and `PEPPERX_PROJECT_NAME` to free
values (an `--env-file` works well), drop `telemetry` from `COMPOSE_PROFILES`, and point
`PEPPERX_OTLP_ENDPOINT` at the existing collector. See
[`docker/README.md`](docker/README.md#running-beside-another-stack).

### Store and find something

```bash
curl -X PUT http://localhost:8000/v1.0/containers \
  -H 'Content-Type: application/json' -d '{"Name":"telemetry"}'

curl -X PUT 'http://localhost:8000/v1.0/containers/telemetry/object?key=metrics/cpu.json' \
  -H 'Content-Type: application/json' \
  -H 'x-pepperx-labels: metric,cpu' \
  -H 'x-pepperx-tags: resolution=1m&host=web-01' \
  -d '{"cpu":0.42}'

# Find it by metadata, across every container
curl -X POST http://localhost:8000/v1.0/objects/enumerate \
  -H 'Content-Type: application/json' \
  -d '{"Labels":["metric"],"Tags":{"host":"web-01"}}'
```

The same data over the other protocols:

```bash
aws --endpoint-url http://localhost:8001 s3 ls s3://telemetry/
redis-cli -p 6379 SET greeting "hello"        # lands in container resp0
```

### Use a data type

Write a hash over RESP, then read it and run a command over REST:

```bash
redis-cli -p 6379 HSET session:42 user ada visits 1

# Read it as a JSON envelope
curl 'http://localhost:8000/v1.0/containers/resp0/object?key=session:42'
# {"Type":"Hash","Encoding":"Utf8","Count":2,"Value":{"user":"ada","visits":"1"}}

# Run a command without a Redis client
curl -X POST 'http://localhost:8000/v1.0/containers/resp0/command?key=session:42' \
  -H 'Content-Type: application/json' -d '{"Command":"HINCRBY","Arguments":["visits",1]}'
# {"Reply":2}
```

[DATA_TYPES.md](docs/DATA_TYPES.md) describes the envelope for every type, how each protocol reads and
writes it, and the command and transaction interfaces.

### Using an SDK

```python
from pepperx import PepperXClient

with PepperXClient("http://localhost:8000") as client:
    client.create_container("telemetry")
    client.write_object("telemetry", "metrics/cpu.json", b'{"cpu":0.42}',
                        labels=["metric", "cpu"], tags={"resolution": "1m"})
    print(client.read_object("telemetry", "metrics/cpu.json").data)
```

The C#, Python, and JavaScript clients cover REST and WebSockets, including typed reads and writes of
every data type, the command and transaction interfaces, and backups. See [`sdk/`](sdk/). For S3,
RESP, and MCP, use the standard client for that protocol.

### Building the images

`docker/compose.yaml` and `docker/compose.memory.yaml` pull published images. To build and push your
own:

```bat
build-all.bat v0.2.0
```

On macOS or Linux, use `./build-all.sh v0.2.0` (and `build-server.sh` / `build-dashboard.sh`).

This produces multi-architecture images (`linux/amd64` and `linux/arm64/v8`) for
`jchristn77/pepperx-server` and `jchristn77/pepperx-dashboard`, tagged with the version and `latest`.
`build-server.bat` and `build-dashboard.bat` do one each. `build-warden.*` and `build-warden-dashboard.*` build
`jchristn77/pepperx-warden` and `jchristn77/pepperx-warden-dashboard` the same way. See [`docker/`](docker/) for
building a single-architecture image locally.

---

## Using the dashboard

Open http://localhost:3000 (or 3010 for the Memory stack) and enter a node's REST endpoint. There is
no login: PepperX is unauthenticated, so the connect screen only establishes which node you are
operating. That address and the node's mode stay visible in the header, because with several
interchangeable nodes it is the only thing telling you where a destructive action will land.

| View | What it's for |
|---|---|
| **Home** | Node state at a glance: counts, keys by type, storage, traffic over time, and anything needing attention. In Memory mode, a memory gauge, hit rate, evictions, and the policy; in Durable mode, snapshot lag. |
| **Containers** | Create, tag, browse, and delete. Deleting a non-empty container makes you type its name. |
| **Objects** | Upload with labels, tags, and freeform JSON; filter by prefix, label, tag, or value type; a viewer for every data type, an envelope editor, and a command console on each key. |
| **Uploads** | S3 multipart uploads in progress. |
| **Find objects** | Metadata filters (key prefix, label, tag) across every container at once. |
| **Query engine** | Queries inside hashes and JSON documents through search indexes: indexes with their `FT.INFO` details, a query box, results with scores, and an aggregate builder. |
| **Capacity** | Where storage or memory is going, per container and per type, and which cluster nodes are alive. Rehydration lives here. |
| **Backups** | Durable mode: create, restore, and delete backups. |
| **Analytics** | Request history (every REST request, with full detail and success/failure filters) and traffic, latency, errors, connections, uploads, capacity, and inventory over time on every protocol. Click a bar in a chart to narrow to that moment. At the bottom, links to Grafana, Prometheus, Tempo, and Loki, including the Memory and Data Types dashboards. |
| **API Explorer** | Run any endpoint against the live node. Operations come from the node's own OpenAPI document. Container parameters are chosen from a list, and a credential (bearer token, Basic, or an API key in a header or the query string) can be attached for a gateway in front of PepperX, such as Switchboard. |
| **Connect** | Where each protocol listens, what the mode means for a client, and client snippets for hashes, streams, transactions, pub/sub, and the command endpoint. |
| **Settings** | How this node is configured, including the mode, memory limit and eviction policy, snapshot delay, and keyspace notifications; which changes apply live and which need a restart. |

Theme and language are in the header. First run against an empty node offers a short setup path that
explains both modes; you can relaunch it from Settings.

---

## PepperX.Warden

PepperX trusts whoever can reach its ports. That is fine on a private network with one application in front of it,
and wrong the moment two teams, two customers, or a browser need to share a cluster. PepperX.Warden is the answer
that lives in this repository: a separate server that takes over every port PepperX exposes and puts
authentication, tenants, role-based access control, and an audit trail in front of the nodes. The nodes themselves
do not change.

Clients keep their protocols, their ports, and their tools. What they add is a credential: a bearer token or an
access key on REST, WebSockets, and MCP, AWS Signature Version 4 on S3, `AUTH` on RESP, and a
`warden/authenticate` request on MCP over TCP. Each tenant gets its own container namespace, so two tenants can both
own a container called `images`, and neither can see, list, search, subscribe to, or back up the other's. Warden
rewrites names in both directions on every protocol, and anything it cannot classify is refused rather than passed
through.

```bash
cd docker
docker compose -f compose.warden.yaml up -d
curl http://127.0.0.1:8000/v1.0/api/ready
curl -H "x-api-key: pepperx-warden-dev-admin-key-not-for-production" http://127.0.0.1:9000/v1.0/whoami
```

That stack is an edge Switchboard in front of two Warden replicas in front of two PepperX nodes, with PostgreSQL
holding PepperX's database and Warden's. Tenants, users, credentials, roles, and grants are managed through Warden's
management API on port 9000; the admin API key above is a public development value, so change it in `docker/.env`
before the stack is reachable by anyone else.

| What | State |
|---|---|
| All six data planes (REST, S3, WebSockets, MCP over HTTP, MCP over TCP, RESP), authentication, RBAC, audit, request history | Built; the suites run with Warden's database on SQLite, PostgreSQL, MySQL, and SQL Server |
| Management API, OpenAPI, node status and drain, rolling restarts | Built |
| Warden dashboard (`dashboard/warden`) | Usable, still being finished |
| Seed data for the Warden stack, `smoke.py --warden`, the failover drills | Not built yet |
| MCP over HTTP sessions that move between replicas, and long streamed MCP replies | Depend on a Switchboard change; see [MCP_API.md](docs/MCP_API.md#through-warden) |

Warden has not shipped in a release; [`WARDEN_PLAN.md`](WARDEN_PLAN.md) tracks what is left. Start with
[WARDEN.md](docs/WARDEN.md) for the design and [WARDEN_REST_API.md](docs/WARDEN_REST_API.md) for the management API.

### AOT support

**Not supported.** Neither PepperX nor PepperX.Warden is published as a native AOT binary. Warden embeds Switchboard
and serializes its JSON through reflection, and native AOT cannot carry either. Both ship as container images built from
the ordinary .NET runtime.

---

## Security

**There is no authentication anywhere in PepperX.** This is a design decision: it is meant to run
inside a trusted network behind a service that performs its own access control.

- Every endpoint is reachable by anyone who can reach the port, including container deletion,
  `FLUSHALL`, backups, restores, and rehydration.
- The S3 static credentials are not a security control. They exist because most S3 clients refuse
  to send an unsigned request; signatures are accepted, not verified.
- RESP `AUTH` is not supported; a Redis client configured with a password gets an error.
- **Do not publish these ports to the internet.** Bind them to a private network and put an
  authenticated service in front: your own, or [PepperX.Warden](#pepperxwarden).

The one thing PepperX does protect is credentials in its own configuration:
`GET /v1.0/admin/settings` omits the database password and S3 keys.

---

## Documentation

| | |
|---|---|
| [REST API](docs/REST_API.md) | The complete surface |
| [S3](docs/S3_API.md) · [RESP](docs/RESP_API.md) · [WebSockets](docs/WEBSOCKETS_API.md) · [MCP](docs/MCP_API.md) | Per-protocol references |
| [Data types](docs/DATA_TYPES.md) | Every type, the JSON envelope, how each protocol reads and writes it, and the command interface |
| [Search](docs/SEARCH.md) | The Query Engine (`FT.*`) |
| [Memory mode](docs/MEMORY_MODE.md) | Choosing a mode, memory limits and eviction, sizing, and moving from Redis |
| [Backups](docs/BACKUPS.md) | Backups, restores, and extent references in Durable mode |
| [Telemetry](docs/TELEMETRY.md) | Metrics, traces, logs, and the Grafana dashboards |
| [Analytics](docs/ANALYTICS.md) | Built-in request, latency, and capacity analytics: what is measured, tiers, privacy, and the routes |
| [Caching](docs/CACHING.md) | The per-container object cache: settings, coherence across nodes, tuning |
| [High availability](docs/HIGH_AVAILABILITY.md) | Running nodes behind Switchboard: balancing, failover, PROXY protocol, single points of failure |
| [Operations](docs/OPERATIONS.md) | Configuration, scaling, rolling restarts, upgrades, backups, monitoring, troubleshooting |
| [Warden](docs/WARDEN.md) · [Warden management API](docs/WARDEN_REST_API.md) | Authentication, tenants, and access control in front of PepperX |
| [`sdk/`](sdk/) | C#, Python, and JavaScript clients |
| [`docker/`](docker/) | The highly available and Memory compose stacks, smoke tests, images |
| [`dashboard/`](dashboard/) | Console architecture and conventions |
| [`postman/`](postman/) | Postman collections and environments for PepperX and Warden |
| [CHANGELOG](CHANGELOG.md) | Release history |
| [`docs/`](docs/) | Every document above, indexed |
| [`archive/`](archive/) | Completed design plans (caching, multipart, HA, 0.2.0) |

A running node always serves its own contract at `/openapi.json`, with Swagger UI at `/swagger`.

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
(repeatable) to run a subset, for example `--suite RespHash --suite ObjectExpiry`.

`tests/` holds client interop scripts (redis-py, ioredis), a `redis-benchmark` wrapper, and a Newman
runner for the Postman collection, each exiting non-zero on a mismatch. `Test.Performance` runs a
workload gauntlet reporting throughput and latency percentiles.

---

## Contributing

### Filing an issue

Bugs and feature requests: **https://github.com/jchristn/PepperX/issues**

A good report includes the PepperX version (`GET /` returns it), the mode, which protocol you were
using, what you expected, and what happened. If a node is involved, `GET /v1.0/admin/settings` gives a
credential-free view of its configuration that is usually the fastest way to see the problem.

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
