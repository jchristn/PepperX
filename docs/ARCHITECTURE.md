# PepperX architecture

This document describes how PepperX is put together: which processes run, what each one speaks, where
the bytes live, and what happens on a write and a read. The diagrams match the compose files in
[`docker/`](../docker/README.md).

One idea explains most of the layout. In Durable mode, the process that answers clients keeps nothing that another one needs. It is
called a **controller**. Metadata is in PostgreSQL, payloads are on **storage nodes**, and controllers can be added or lost
freely. A storage node is the only thing that holds payload bytes. Each has its own disks, and where there are several, every object is on more than one. Memory mode
gives that up for speed: one process holds everything in its own memory, and a restart empties it.

The API, the settings, the compose service, and the database table call a controller a node.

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
| Controller (`pepperx-server`) | Serves all client protocols, runs the data-type engine, decides where data goes, and does the background work and repairs | 8000 REST, 8001 S3, 8002 WebSockets, 8003 MCP over HTTP, 8004 MCP over TCP, 6379 RESP |
| Storage node (`pepperx-storage`) | Keeps shards (copies or coded pieces of objects) on its own volumes, and checks them. Takes signed requests from controllers only. A single controller can run one inside its process instead | 8010 |
| PostgreSQL 17 | Metadata, structured values, shard locations, and coordination between controllers, in Durable mode only. Switchboard and Warden keep their own databases on the same server in the compose stacks | 5432 |
| Switchboard | Load balancer. One listener per PepperX port, health checks, failover, draining, and the web interfaces | The six PepperX ports, 9000 management, 3000 to 3002 web |
| Warden (`pepperx-warden`) | Authentication, tenants, access control, container name rewriting, and accounting, in front of the controllers. Embeds its own Switchboard for the data plane | The six PepperX ports, 9000 management |
| PepperX dashboard | Static web console. The browser calls the controller's REST API directly | 80 |
| Warden dashboard | Static web console for Warden. The browser calls the management, REST, and S3 ports | 80 |
| Switchboard UI | Web console for Switchboard | 80 |
| Telemetry | OpenTelemetry Collector, Prometheus, Tempo, Loki, and Grafana, behind the `telemetry` compose profile | see [Telemetry](#telemetry) |

A controller has no authentication, except for optional S3 request signing. Whoever reaches its ports can do anything, so a
controller belongs on a private network or behind [Warden](WARDEN.md).

All protocols reach the same objects. A string written with RESP `SET` is an object that S3 and REST can read, and a hash
written over REST is a hash to a Redis client. Inside the controller, the protocol handlers are thin. REST, S3,
WebSockets, and MCP call the object services (`ObjectWriteService`, `ObjectReadService`, `ObjectDeleteService`), and
commands go to a data-type engine. Below them are two interfaces, `IMetadataDatabaseDriver` and
`IExtentStorageDriver`, and the mode decides which implementation of each is loaded.

```mermaid
flowchart TB
    subgraph node["Controller"]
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
    storage --> files["Durable: storage nodes"]
    meta -.-> mem["Memory: MemoryStore, in process"]
    storage -.-> mem
```

A controller accepts only two pairs of settings: `Storage.Driver` `Distributed` with `Database.Type` `Postgresql` (Durable), or
`Memory` with `Memory`. Any other pair stops it at startup.

## Where data lives

Strings and objects are stored differently from structured values. A string has its payload in an extent, which is kept as shards on storage nodes. A hash,
list, set, sorted set, stream, JSON document, or other structured value lives in PostgreSQL rows, and its extent is
only a snapshot, written a little later so that the value can be rebuilt if the database is lost.

| Data | Durable mode | Memory mode |
|---|---|---|
| Containers, keys, labels, tags, sizes, digests, versions | PostgreSQL | Process memory |
| String and object payloads | Shard files on storage nodes, as copies or erasure coded. PostgreSQL records where each one is | Process memory |
| The freeform metadata object | The header of the extent, in every shard. PostgreSQL records only that there is one | Process memory |
| Structured values | PostgreSQL member tables, with a snapshot extent | Process memory |
| Expiry | PostgreSQL, also in the extent header, and in a small extent of its own when it changes later | Process memory |
| Staged multipart parts | Extents on storage nodes | Process memory |
| Container and function manifests | Extents on storage nodes, and PostgreSQL | Process memory |
| Backup exports | Extents on storage nodes | Backups are refused |
| Protection policies, storage nodes, repair and drain jobs | PostgreSQL | None |
| Read leases, heartbeats, pub/sub between controllers | PostgreSQL | Not needed with one controller |
| Object cache | Memory of each controller, checked against PostgreSQL before every hit | Not used |

An extent is immutable. Replacing an object, or changing its labels, writes a new extent and retires the old one. Each
shard carries the container, key, metadata, and digests of its extent, so `rehydrate` can rebuild the database from the storage nodes.
The reverse does not work: what is on no storage node any more is lost. How many may fail before that, and what PepperX repairs, is in
[STORAGE.md](STORAGE.md).

## Deployment modes

Four compose files are deployments, and a fifth (`compose.test.yaml`) only runs databases for the test suites. In the
diagrams, a solid arrow is client or data traffic and a dotted arrow is telemetry. Ports on arrows from clients are the
published defaults, all of which can be moved in `docker/.env`.

### Memory

`docker/compose.memory.yaml` runs one process and a dashboard. There is no database, no data volume, and no load
balancer, because a second Memory controller would be a second, unrelated dataset. Clients connect to the process itself. The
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

### Durable, single node

`docker/compose.single.yaml` runs one controller and PostgreSQL. The storage node is part of the controller and keeps its shards in the volume
`storage-data`. There is one copy of the data.

```mermaid
flowchart TB
    clients["Clients"]
    browser["Browser"]
    subgraph stack["compose.single.yaml"]
        subgraph node["node: PepperX, Durable"]
            ctl["controller"]
            sn["storage node, in process<br/>volume storage-data"]
            ctl --> sn
        end
        pg[("postgres :5432<br/>volume postgres-data")]
        dash["dashboard :80"]
    end
    clients -->|"8200 REST, 8201 S3, 8202 WebSockets,<br/>8203 MCP HTTP, 8204 MCP TCP, 6382 RESP"| ctl
    browser -->|3020| dash
    browser -->|8200| ctl
    ctl --> pg
```

The telemetry profile runs the same five services as in the Memory stack, each with its volume, and the controller sends to them in the same
way. It is left out of the diagram. Only Grafana has a published port, 3021. Nothing has to be copied to grow from here to the next shape
([STORAGE.md](STORAGE.md#from-one-node-to-separate-storage-nodes)).

<a id="durable"></a>

### Durable, scale-out

`docker/compose.yaml` runs three controllers (`PEPPERX_NODES`) behind Switchboard, and six storage nodes in three zones. Switchboard is the only
container with published ports. Each storage node has a volume of its own. Every controller uses every storage node and the same database; only
some of the lines are drawn.

```mermaid
flowchart TB
    clients["Clients and browsers"]
    subgraph stack["compose.yaml"]
        sb["switchboard<br/>volume switchboard-logs"]
        n1["controller 1"]
        n2["controller N"]
        pg[("postgres :5432<br/>databases pepperx, switchboard<br/>volume postgres-data")]
        subgraph za["zone a"]
            s1["storage-1, storage-4 :8010<br/>a volume each"]
        end
        subgraph zb["zone b"]
            s2["storage-2, storage-5 :8010<br/>a volume each"]
        end
        subgraph zc["zone c"]
            s3["storage-3, storage-6 :8010<br/>a volume each"]
        end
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
    n1 --> s1
    n1 --> s2
    n1 --> s3
    n2 --> s1
    n2 --> s2
    n2 --> s3
    s1 -.->|OTLP 4317| otel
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

REST, S3, WebSockets, and MCP over HTTP are balanced round robin, with MCP sessions kept on the controller that issued them.
RESP and MCP over TCP go to the controller with the fewest connections and stay there. PostgreSQL and Switchboard
are each single in this file. [HIGH_AVAILABILITY.md](HIGH_AVAILABILITY.md) describes failover and what to change for
production.

### Durable behind Warden

`docker/compose.warden.yaml` adds a tier. An edge Switchboard publishes the ports, two Warden replicas authenticate and
authorize every call, and the controllers and storage nodes publish nothing, so Warden is the only way in. Container names are rewritten on
the way through: a tenant's `images` becomes a backend container whose name starts with `wx-`.

```mermaid
flowchart TB
    clients["Clients and browsers"]
    subgraph stack["compose.warden.yaml"]
        edge["edge: Switchboard<br/>volume edge-logs"]
        w1["warden 1<br/>embeds Switchboard"]
        w2["warden N<br/>embeds Switchboard"]
        n1["controller 1"]
        n2["controller N"]
        pg[("postgres :5432<br/>databases pepperx, warden, edge<br/>volume postgres-data")]
        sns["storage-1, storage-2, storage-3 :8010<br/>a volume each"]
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
    n1 --> sns
    n2 --> sns
    sns -.->|OTLP 4317| otel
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

Warden forwards to controllers over the ordinary PepperX ports and does not depend on their mode, so it can front a single
Memory controller. No compose file ships this shape. You run Warden yourself and point `backend` at the controller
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

A restart of the controller loses the tenants' data and the shared rate-limit counters. Accounts, roles, and the mapping of
container names survive in Warden's database.

## Writes

A Durable object write has to leave the files and the database in agreement, whatever fails in between. It does that by
naming the files in the database before they exist.

```mermaid
sequenceDiagram
    participant C as Client
    participant N as Controller
    participant P as PostgreSQL
    participant S as Storage nodes
    C->>N: PUT object
    N->>P: Record the extent as Pending, and where its shards will be
    par To each chosen storage node
        N->>S: PUT shard, as the bytes arrive
        S->>S: Temporary file, rename, fsync
        S-->>N: Stored, with its SHA-256
    end
    N->>P: In one transaction, lock the key, retire the old extent, set the new one Active
    P-->>N: Committed
    N-->>C: Success
    N->>S: Later, delete the old shards once their readers are done
```

The client gets its answer when enough shards are on disk (two of three copies by default) and the transaction is committed. Shards that
are missing then are added by repair. If the controller dies before the commit, the row is still `Pending`, and the
janitor removes it with its shards after `Storage.PendingExtentTimeoutSeconds` (3,600). Writers of one key are serialized by a lock in
PostgreSQL, and the last one wins.

String commands over RESP follow the same protocol inside the engine's transaction. The shards of a `MULTI` are written
and flushed together just before the commit. Structured writes change member rows in PostgreSQL and touch no file. The
snapshot writer saves the value to a new extent afterward, and records it as the current snapshot only if the value has
not changed since it was read.

Multipart parts are staged on the storage nodes, where any controller can read them. Completing the upload concatenates them
into a new extent through the same write path.

In Memory mode, PepperX buffers the payload in memory while hashing it, counts it against the memory limit, and swaps
the entry under the key's lock.

## Reads

Every read starts in PostgreSQL, which says which extent is current. The controller then takes one of four paths:

| Case | Path |
|---|---|
| The container has caching on and the cached copy is of the current extent | Answer from the controller's memory |
| A structured value | Read the member rows through the engine. The snapshot is not used |
| At most `Cluster.LeaseFreeReadMaxBytes` (256 KiB) to return | Fetch the bytes from a storage node into memory, then answer |
| Anything larger | Take a read lease in PostgreSQL, stream from the storage nodes, renew the lease, release it at the end |

The lease keeps a delete on another controller from destroying shards during a download. The copy needs no lease, because it
is complete before the answer starts. If the shards disappear first, the controller looks up the key again and serves the
newer extent. Each chunk of a shard is checked with its CRC32C on every read. If one is wrong, or a storage node
stops answering, the controller goes on with another copy or calculates the data from parity. The SHA-256 of the whole payload is checked only
when `Storage.VerifyChecksumOnRead` is on.

## Deletes and background work

A delete marks the row and returns. The shards go later, after the leases have drained, and under a lock on the row that
also checks whether a backup or a restored object still refers to it. Such an extent is kept as `Retained`.

Each Durable controller runs the same background work, and no controller is a leader. Where two controllers could collide, locks or claims
in PostgreSQL decide. The janitor finishes deletes, reclaims abandoned writes and uploads, purges expired leases and
dead controllers, and reports extents that no row names. It does not delete those. The other loops sweep expired keys, write
structured snapshots, apply version retention, and send heartbeats. A Memory controller expires keys on access and with a
sampling loop.

Storage has background work of its own, which any controller with `Storage.Distributed.RunBackgroundJobs` may do: deleting old shards, repairing and
re-protecting extents, drains, rebalancing, and comparing storage nodes with the database. Claims in PostgreSQL keep two controllers off the same
extent, and another one goes on when the first stops. Storage nodes check their own files in the meantime and report damage when a controller asks.

## Telemetry

Controllers, storage nodes, Warden, and Switchboard push metrics, traces, and logs over OTLP to the collector. The collector forwards traces
to Tempo and logs to Loki, and exposes metrics on port 8889 for Prometheus to scrape. Grafana reads all three stores. The
profile is on by default through `COMPOSE_PROFILES` in `docker/.env`. Separately, each controller records its own request
analytics for the dashboard, in PostgreSQL or, in Memory mode, in memory. [TELEMETRY.md](TELEMETRY.md) and
[ANALYTICS.md](ANALYTICS.md) have the details.
