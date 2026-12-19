# PepperX architecture

This document describes how PepperX is put together today, at v0.4.0: which processes run, what each one speaks, where
the bytes live, and what happens on a write and a read. The diagrams match the compose files in
[`docker/`](../docker/README.md). Planned changes are kept out of it. The design for a distributed storage backend, for
example, is in [`design/storage/ARCHITECTURE.md`](../design/storage/ARCHITECTURE.md) until it is built.

One idea explains most of the layout. A PepperX node in Durable mode keeps nothing that another node needs. Metadata
is in PostgreSQL, payloads are in files that every node can open, and nodes can be added or lost freely. Memory mode
gives that up for speed: one node holds everything in its own memory, and a restart empties it.

- [Components](#components)
- [Where data lives](#where-data-lives)
- [Deployment modes](#deployment-modes)
- [Writes](#writes)
- [Reads](#reads)
- [Deletes and background work](#deletes-and-background-work)
- [Telemetry](#telemetry)

## Components

| Component | What it does | Listens on (container ports) |
|---|---|---|
| PepperX node (`pepperx-server`) | Serves all client protocols, runs the data-type engine, and does the background work | 8000 REST, 8001 S3, 8002 WebSockets, 8003 MCP over HTTP, 8004 MCP over TCP, 6379 RESP |
| PostgreSQL 17 | Metadata, structured values, and coordination between nodes, in Durable mode only. Switchboard and Warden keep their own databases on the same server in the compose stacks | 5432 |
| Extent store | A directory of self-describing files that all Durable nodes mount. In compose it is the `extent-data` volume | none |
| Switchboard | Load balancer. One listener per PepperX port, health checks, failover, draining, and the web interfaces | The six PepperX ports, 9000 management, 3000 to 3002 web |
| Warden (`pepperx-warden`) | Authentication, tenants, access control, container name rewriting, and accounting, in front of the nodes. Embeds its own Switchboard for the data plane | The six PepperX ports, 9000 management |
| PepperX dashboard | Static web console. The browser calls the node's REST API directly | 80 |
| Warden dashboard | Static web console for Warden. The browser calls the management, REST, and S3 ports | 80 |
| Switchboard UI | Web console for Switchboard | 80 |
| Telemetry | OpenTelemetry Collector, Prometheus, Tempo, Loki, and Grafana, behind the `telemetry` compose profile | see [Telemetry](#telemetry) |

A node has no authentication, except for optional S3 request signing. Whoever reaches its ports can do anything, so a
node belongs on a private network or behind [Warden](WARDEN.md).

All protocols reach the same objects. A string written with RESP `SET` is an object that S3 and REST can read, and a hash
written over REST is a hash to a Redis client. Inside the node, the protocol handlers are thin. REST, S3,
WebSockets, and MCP call the object services (`ObjectWriteService`, `ObjectReadService`, `ObjectDeleteService`), and
commands go to a data-type engine. Below them are two interfaces, `IMetadataDatabaseDriver` and
`IExtentStorageDriver`, and the mode decides which implementation of each is loaded.

```mermaid
flowchart TB
    subgraph node["PepperX node"]
        handlers["Protocol handlers: REST, S3, WebSockets, MCP, RESP"]
        services["Object services: write, read, delete, expiry, multipart, search, backup"]
        engine["Data-type engine"]
        workers["Background work: janitor, sweepers, snapshot writer, retention, heartbeat"]
        meta["IMetadataDatabaseDriver"]
        storage["IExtentStorageDriver"]
        handlers --> services
        handlers --> engine
        engine --> services
        services --> meta
        services --> storage
        engine --> meta
        engine --> storage
        workers --> meta
        workers --> storage
    end
    meta --> pg[("Durable: PostgreSQL")]
    storage --> files[("Durable: extent files")]
    meta -.-> mem["Memory: MemoryStore, in process"]
    storage -.-> mem
```

A node accepts only two pairs of settings: `Storage.Driver` `Disk` with `Database.Type` `Postgresql` (Durable), or
`Memory` with `Memory`. Any other pair stops it at startup.

## Where data lives

Strings and objects are stored differently from structured values. A string has its payload in an extent file. A hash,
list, set, sorted set, stream, JSON document, or other structured value lives in PostgreSQL rows, and its extent file is
only a snapshot, written a little later so that the value can be rebuilt if the database is lost.

| Data | Durable mode | Memory mode |
|---|---|---|
| Containers, keys, labels, tags, sizes, digests, versions | PostgreSQL | Process memory |
| String and object payloads | Extent files, `{containerId}/{fanout}/{extentId}.pxe` | Process memory |
| The freeform metadata object | The extent file's header. PostgreSQL records only that there is one | Process memory |
| Structured values | PostgreSQL member tables, with a snapshot file | Process memory |
| Expiry | PostgreSQL, also in the extent header, and in an `.expiry` file beside the extent when it changes later | Process memory |
| Staged multipart parts | `.multipart/` in the extent store | Process memory |
| Container and function manifests | `container.json` per container, and `.functions/` | Process memory |
| Backup exports | `.backups/` in the extent store | Backups are refused |
| Read leases, heartbeats, pub/sub between nodes | PostgreSQL | Not needed with one node |
| Object cache | Memory of each node, checked against PostgreSQL before every hit | Not used |

An extent is immutable. Replacing an object, or changing its labels, writes a new extent and retires the old one. Each
file carries its container, key, metadata, and SHA-256, so `rehydrate` can rebuild the database from the files.
The reverse does not work: losing the extent store loses the payloads. See [BACKUPS.md](BACKUPS.md).

## Deployment modes

Three compose files are deployments, and a fourth (`compose.test.yaml`) only runs databases for the test suites. In the
diagrams, a solid arrow is client or data traffic and a dotted arrow is telemetry. Ports on arrows from clients are the
published defaults, all of which can be moved in `docker/.env`.

### Memory

`docker/compose.memory.yaml` runs one node and a dashboard. There is no database, no extent volume, and no load
balancer, because a second Memory node would be a second, unrelated dataset. Clients connect to the node itself. The
only volumes belong to telemetry.

```mermaid
flowchart TB
    clients["Clients"]
    browser["Browser"]
    subgraph stack["compose.memory.yaml"]
        node["node: PepperX in Memory mode<br/>all metadata and payloads in process memory"]
        dash["dashboard :80"]
        subgraph tel["telemetry profile"]
            otel["otel-collector"]
            prom["prometheus :9090<br/>volume prometheus-data"]
            tempo["tempo :3200<br/>volume tempo-data"]
            loki["loki :3100<br/>volume loki-data"]
            graf["grafana :3000<br/>volume grafana-data"]
        end
    end
    clients -->|"8100 REST, 8101 S3, 8102 WebSockets,<br/>8103 MCP HTTP, 8104 MCP TCP, 6381 RESP"| node
    browser -->|3010| dash
    browser -->|8100| node
    browser -->|3011| graf
    node -.->|OTLP 4317| otel
    otel -.->|push| tempo
    otel -.->|push| loki
    prom -.->|scrape 8889| otel
    graf -.-> prom
    graf -.-> tempo
    graf -.-> loki
```

This stack also publishes its telemetry ports: 4327 and 4328 for OTLP, 9091 for Prometheus, 3201 for Tempo, and 3101 for
Loki. [MEMORY_MODE.md](MEMORY_MODE.md) covers limits and eviction.

### Durable

`docker/compose.yaml` is the default deployment. Two nodes (`PEPPERX_NODES`) run behind Switchboard, which is the only
container with published ports. Both nodes mount the same `extent-data` volume and use the same database. On
several hosts, the volume has to be a shared file system such as NFS or CephFS.

```mermaid
flowchart TB
    clients["Clients and browsers"]
    subgraph stack["compose.yaml"]
        sb["switchboard<br/>volume switchboard-logs"]
        n1["node 1: PepperX, Durable"]
        n2["node N: PepperX, Durable"]
        pg[("postgres :5432<br/>databases pepperx, switchboard<br/>volume postgres-data")]
        ext[("volume extent-data<br/>mounted by every node")]
        dash["dashboard :80"]
        sbui["switchboard-ui :80"]
        subgraph tel["telemetry profile"]
            otel["otel-collector"]
            prom["prometheus :9090<br/>volume prometheus-data"]
            tempo["tempo :3200<br/>volume tempo-data"]
            loki["loki :3100<br/>volume loki-data"]
            graf["grafana :3000<br/>volume grafana-data"]
        end
    end
    clients -->|"8000 REST, 8001 S3, 8002 WebSockets,<br/>8003 MCP HTTP, 8004 MCP TCP, 6379 RESP,<br/>9000 management, 3000 to 3002 web"| sb
    sb -->|"six PepperX ports"| n1
    sb -->|"six PepperX ports"| n2
    sb -->|3000| dash
    sb -->|3001| graf
    sb -->|3002| sbui
    sb --> pg
    n1 --> pg
    n2 --> pg
    n1 --> ext
    n2 --> ext
    n1 -.->|OTLP 4317| otel
    n2 -.->|OTLP 4317| otel
    sb -.->|OTLP 4317| otel
    otel -.->|push| tempo
    otel -.->|push| loki
    prom -.->|scrape 8889| otel
    graf -.-> prom
    graf -.-> tempo
    graf -.-> loki
```

REST, S3, WebSockets, and MCP over HTTP are balanced round robin, with MCP sessions kept on the node that issued them.
RESP and MCP over TCP go to the node with the fewest connections and stay there. PostgreSQL, the volume, and Switchboard
are each single in this file. [HIGH_AVAILABILITY.md](HIGH_AVAILABILITY.md) describes failover and what to change for
production.

### Durable behind Warden

`docker/compose.warden.yaml` adds a tier. An edge Switchboard publishes the ports, two Warden replicas authenticate and
authorize every call, and the nodes publish nothing, so Warden is the only way in. Container names are rewritten on
the way through: a tenant's `images` becomes a backend container whose name starts with `wx-`.

```mermaid
flowchart TB
    clients["Clients and browsers"]
    subgraph stack["compose.warden.yaml"]
        edge["edge: Switchboard<br/>volume edge-logs"]
        w1["warden 1<br/>embeds Switchboard"]
        w2["warden N<br/>embeds Switchboard"]
        n1["node 1: PepperX, Durable"]
        n2["node N: PepperX, Durable"]
        pg[("postgres :5432<br/>databases pepperx, warden, edge<br/>volume postgres-data")]
        ext[("volume extent-data<br/>mounted by every node")]
        wdash["warden-dashboard :80"]
        eui["edge-ui :80"]
        subgraph tel["telemetry profile"]
            otel["otel-collector"]
            prom["prometheus :9090<br/>volume prometheus-data"]
            tempo["tempo :3200<br/>volume tempo-data"]
            loki["loki :3100<br/>volume loki-data"]
            graf["grafana :3000<br/>volume grafana-data"]
        end
    end
    clients -->|"8000 to 8004 and 6379 data plane,<br/>9000 Warden management, 9001 edge management,<br/>3000 to 3002 web"| edge
    edge -->|"six PepperX ports, 9000"| w1
    edge -->|"six PepperX ports, 9000"| w2
    edge -->|3000| wdash
    edge -->|3001| graf
    edge -->|3002| eui
    edge --> pg
    w1 -->|"six PepperX ports"| n1
    w1 --> n2
    w2 --> n1
    w2 -->|"six PepperX ports"| n2
    w1 --> pg
    w2 --> pg
    n1 --> pg
    n2 --> pg
    n1 --> ext
    n2 --> ext
    n1 -.->|OTLP 4317| otel
    n2 -.->|OTLP 4317| otel
    w1 -.->|OTLP 4317| otel
    w2 -.->|OTLP 4317| otel
    edge -.->|OTLP 4317| otel
    otel -.->|push| tempo
    otel -.->|push| loki
    prom -.->|scrape 8889| otel
    graf -.-> prom
    graf -.-> tempo
    graf -.-> loki
```

Prometheus and Tempo are also published here, on 127.0.0.1 only (9090 and 3200). Rate-limit counters and change messages
that the replicas share are kept in a reserved PepperX container, `wx-system-state`, which Warden reaches over RESP. The
file has a `bench` profile as well, with a second Switchboard (`bench-switchboard`) and a .NET SDK container
(`bench-harness`, volumes `bench-nuget` and `bench-build`). They are off by default and take no part in the deployment.

### Memory behind Warden

Warden forwards to nodes over the ordinary PepperX ports and does not depend on their mode, so it can front a single
Memory node. No compose file ships this shape. You run Warden yourself and point `backend` at the node
([WARDEN.md](WARDEN.md#configuration)).

```mermaid
flowchart TB
    clients["Clients and browsers"]
    warden["Warden, one or more replicas"]
    wdb[("Warden database<br/>SQLite for one replica,<br/>MySQL, PostgreSQL, or SQL Server for more")]
    node["PepperX node in Memory mode<br/>all metadata and payloads in process memory"]
    clients -->|"8000 to 8004 and 6379 data plane,<br/>9000 management"| warden
    warden --> wdb
    warden -->|"six PepperX ports"| node
```

A restart of the node loses the tenants' data and the shared rate-limit counters. Accounts, roles, and the mapping of
container names survive in Warden's database.

## Writes

A Durable object write has to leave the file and the database in agreement, whatever fails in between. It does that by
naming the file in the database before the file exists.

```mermaid
sequenceDiagram
    participant C as Client
    participant N as Node
    participant P as PostgreSQL
    participant F as Extent store
    C->>N: PUT object
    N->>P: Insert intent row, state Pending
    N->>F: Write temp file, hashing as it streams
    N->>F: Rename into place, fsync file and directory
    N->>P: In one transaction, lock the key, retire the old extent, set the new one Active
    P-->>N: Committed
    N-->>C: Success
    N->>F: Later, delete the old extent once its readers are done
```

The extent header holds the size and digests, so a payload above 64 KiB is first streamed to a temp file and then copied
behind its header. The client gets its answer after the fsync and the commit. If the node dies before the commit,
the intent row is still `Pending`, and the janitor removes it with its file after
`Storage.PendingExtentTimeoutSeconds` (3,600). Writers of one key are serialized by a lock in PostgreSQL, and the last
one wins.

String commands over RESP follow the same protocol inside the engine's transaction. The files of a `MULTI` are written
and flushed together just before the commit. Structured writes change member rows in PostgreSQL and touch no file. The
snapshot writer saves the value to a new extent afterward, and records it as the current snapshot only if the value has
not changed since it was read.

Multipart parts are staged in the extent store, where any node can read them. Completing the upload concatenates them
into a new extent through the same write path.

In Memory mode, the node buffers the payload in memory while hashing it, counts it against the memory limit, and swaps
the entry under the key's lock.

## Reads

Every read starts in PostgreSQL, which says which extent is current. The node then takes one of four paths:

| Case | Path |
|---|---|
| The container has caching on and the cached copy is of the current extent | Answer from the node's memory |
| A structured value | Read the member rows through the engine. The snapshot file is not used |
| At most `Cluster.LeaseFreeReadMaxBytes` (256 KiB) to return | Copy the bytes from the file into memory, then answer |
| Anything larger | Take a read lease in PostgreSQL, stream from the file, renew the lease, release it at the end |

The lease keeps a delete on another node from destroying a file during a download. The copy needs no lease, because it
is complete before the answer starts. If the file disappears first, the node looks up the key again and serves the
newer extent. The whole-file SHA-256 is checked only when `Storage.VerifyChecksumOnRead` is on.

## Deletes and background work

A delete marks the row and returns. The file goes later, after the leases have drained, and under a lock on the row that
also checks whether a backup or a restored object still refers to it. Such a file is kept as `Retained`.

Each Durable node runs the same background work, and no node is a leader. Where two nodes could collide, locks or claims
in PostgreSQL decide. The janitor finishes deletes, reclaims abandoned writes and uploads, purges expired leases and
dead nodes, and reports files that no row names. It does not delete those. The other loops sweep expired keys, write
structured snapshots, apply version retention, and send heartbeats. A Memory node expires keys on access and with a
sampling loop.

## Telemetry

Nodes, Warden, and Switchboard push metrics, traces, and logs over OTLP to the collector. The collector forwards traces
to Tempo and logs to Loki, and exposes metrics on port 8889 for Prometheus to scrape. Grafana reads all three stores. The
profile is on by default through `COMPOSE_PROFILES` in `docker/.env`. Separately, each node records its own request
analytics for the dashboard, in PostgreSQL or, in Memory mode, in memory. [TELEMETRY.md](TELEMETRY.md) and
[ANALYTICS.md](ANALYTICS.md) have the details.
