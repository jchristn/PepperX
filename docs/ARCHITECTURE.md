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
- [Files: NFS, SMB, and the filesystem API](#files-nfs-smb-and-the-filesystem-api)
- [Writes](#writes)
- [Reads](#reads)
- [Deletes and background work](#deletes-and-background-work)
- [Snapshots and clones](#snapshots-and-clones)
- [Telemetry](#telemetry)

## Components

| Component | What it does | Listens on (container ports) |
|---|---|---|
| Controller (`pepperx-server`) | Serves all client protocols, runs the data-type engine, decides where data goes, and does the background work and repairs | 8000 REST, 8001 S3, 8002 WebSockets, 8003 MCP over HTTP, 8004 MCP over TCP, 6379 RESP. When turned on: 2049 NFS, with 20048 MOUNT, 32803 NLM, and 111 rpcbind for NFSv3, and 445 SMB |
| Storage node (`pepperx-storage`) | Keeps shards (copies or coded pieces of objects) on its own volumes, and checks them. Takes signed requests from controllers only. A single controller can run one inside its process instead | 8010 |
| PostgreSQL 17 | Metadata, structured values, shard locations, and coordination between controllers, in Durable mode only. Switchboard and Warden keep their own databases on the same server in the compose stacks | 5432 |
| Switchboard | Load balancer. One listener per PepperX port, health checks, failover, draining, and the web interfaces | The six PepperX ports, 9000 management, 3000 to 3002 web, and the five NFS and SMB ports |
| Warden (`pepperx-warden`) | Authentication, tenants, access control, container name rewriting, and accounting, in front of the controllers. Embeds its own Switchboard for the six PepperX ports, and serves NFS and SMB itself | The six PepperX ports, 9000 management. When turned on: the five NFS and SMB ports |
| PepperX dashboard | Static web console. The browser calls the controller's REST API directly | 80 |
| Warden dashboard | Static web console for Warden. The browser calls the management, REST, and S3 ports | 80 |
| Switchboard UI | Web console for Switchboard | 80 |
| Telemetry | OpenTelemetry Collector, Prometheus, Tempo, Loki, and Grafana, behind the `telemetry` compose profile | see [Telemetry](#telemetry) |

A controller has no authentication, except for optional S3 request signing. Whoever reaches its ports can do anything, so a
controller belongs on a private network or behind [Warden](WARDEN.md).

All protocols reach the same objects. A string written with RESP `SET` is an object that S3 and REST can read, and a hash
written over REST is a hash to a Redis client. A container is also a folder tree, so the key `reports/q1.csv` is the
file `q1.csv` in the folder `reports` over NFS, SMB, and the filesystem API ([FILES.md](FILES.md)). Inside the controller, the protocol handlers are thin. REST, S3,
WebSockets, and MCP call the object services (`ObjectWriteService`, `ObjectReadService`, `ObjectDeleteService`), and
commands go to a data-type engine. Below them are two interfaces, `IMetadataDatabaseDriver` and
`IExtentStorageDriver`, and the mode decides which implementation of each is loaded.

```mermaid
flowchart TB
    subgraph node["Controller"]
        handlers["Protocol handlers: REST, S3, WebSockets, MCP, RESP"]
        files["File frontends: NFS (OpenNFS), SMB (OpenCIFS),<br/>filesystem API on REST, WebSockets, and MCP"]
        services["Object services: write, read, delete, expiry, multipart, search, backup, snapshot"]
        engine["Data-type engine"]
        ns["Namespace: paths, folders, create, rename, link, remove"]
        data["File data: range reads and writes, write-back buffer, commit, compaction"]
        state["File state: opens, share modes, locks, oplocks, grace"]
        workers["Background work: job host (jobs of every kind, and schedules), and hosted loops (heartbeat, leases, delivery, flushing)"]
        meta["IMetadataDatabaseDriver"]
        storage["IExtentStorageDriver"]
        handlers --> services
        handlers --> engine
        files --> ns
        files --> data
        files --> state
        engine --> services
        data --> services
        services --> meta
        services --> storage
        engine --> meta
        engine --> storage
        ns --> meta
        state --> meta
        workers --> meta
        workers --> storage
    end
    meta --> pg[("Durable: PostgreSQL")]
    storage --> sn["Durable: storage nodes"]
    meta -.-> mem["Memory: MemoryStore, in process"]
    storage -.-> mem
```

A controller accepts only two pairs of settings: `Storage.Driver` `Distributed` with `Database.Type` `Postgresql` (Durable), or
`Memory` with `Memory`. Any other pair stops it at startup.

## Where data lives

Strings and objects are stored differently from structured values. A string has its payload in an extent, which is kept as shards on storage nodes. A hash,
list, set, sorted set, stream, JSON document, or other structured value lives in PostgreSQL rows, and its extent is
only a snapshot, written a little later so that the value can be rebuilt if the database is lost.

Every object has an object ID, allocated from one sequence and never reused, and file attributes (mode, owner, group,
times, DOS attributes). Its content takes one of three forms, and every protocol reads the same bytes whatever the form
([STORAGE.md](STORAGE.md#object-content-and-manifests)):

| Form | Used for | The bytes are in |
|---|---|---|
| Single extent | A whole-object write (REST, S3 `PutObject`, RESP, WebSockets, MCP), and every object written before 0.7.0 | One extent, named by the object's row, as in 0.6.0 |
| Piece list | A range write or a resize (NFS, SMB, the filesystem API, RESP `APPEND` and `SETRANGE` on larger strings), and a completed S3 multipart upload | Ranges of several immutable data extents (state `Piece`), named by rows of `content_pieces`. A range no piece covers reads as zeros |
| Inline | Content up to `Files.InlineMaxBytes` (4096), where the writer allows it | The object's row |

The inline form is built and read by every protocol, but no protocol asks for it in this version, so new content is in extents.

| Data | Durable mode | Memory mode |
|---|---|---|
| Containers, keys, labels, tags, sizes, digests, versions | PostgreSQL | Process memory |
| Names: which folder holds which name, and the object it stands for | `entries` in PostgreSQL | Process memory |
| NFS and SMB opens, share modes, locks, and oplocks | The `fs_*` tables in PostgreSQL, under a lease of the controller that took them | Process memory |
| NFS exports, SMB shares and accounts | `nfs_exports`, `smb_shares`, `smb_accounts` in PostgreSQL | Process memory |
| File writes not committed yet | The write-back buffer of the controller that took them | The same |
| Object IDs, file attributes, and each container's piece size, name case, and default attributes | PostgreSQL | Process memory |
| Inline content | The object's row in PostgreSQL | Process memory |
| Piece lists | `content_pieces` in PostgreSQL; the data extents they name are shards on storage nodes | Process memory |
| Manifest records (piece lists, inline content, and attribute changes, for a rebuild) | Queued in `manifest_queue` in the transaction of the change, then written in segments as system extents of kind `ObjectManifest`, under the container's protection policy | None; nothing is rebuilt |
| String and object payloads | Shard files on storage nodes, as copies or erasure coded. PostgreSQL records where each one is | Process memory |
| The freeform metadata object | The header of the extent, in every shard. PostgreSQL records only that there is one | Process memory |
| Structured values | PostgreSQL member tables, with a snapshot extent | Process memory |
| Expiry | PostgreSQL, also in the extent header, and in a small extent of its own when it changes later | Process memory |
| Staged multipart parts | Extents on storage nodes | Process memory |
| Container and function manifests | Extents on storage nodes, and PostgreSQL | Process memory |
| Backup exports | Extents on storage nodes | Backups are refused |
| Container snapshots: the snapshot, its entries, schedules, and clone records | PostgreSQL tables `snapshots`, `snapshot_entries`, `snapshot_schedules`, and `clones`. Each entry references the extent that holds its payload | Process memory, held by the Memory metadata driver |
| Payloads a container snapshot holds | The container's own extents, kept as `Retained` once no live row uses them; structured values in snapshot files (extents) | Strings share the live payload; structured values are deep copies, counted against the memory limit |
| Container snapshot manifests | System extents in the `_system` namespace on storage nodes, written through the storage driver | None; lost on restart |
| Protection policies, storage nodes, repair and drain jobs | PostgreSQL | None |
| Read leases, heartbeats, pub/sub between controllers, and the features every controller supports (`nodes.capabilities`, `cluster_features`) | PostgreSQL | Not needed with one controller |
| Object cache | Memory of each controller, checked against PostgreSQL before every hit | Not used |

An extent is immutable. Replacing an object, or changing its labels, writes a new extent and retires the old one. A
change of file attributes alone is made in the row, in place, and recorded in a manifest record. Each
shard carries the container, key, metadata, and digests of its extent, and the manifest records carry what a header
cannot describe (piece lists, inline content, attribute changes, object IDs), so `rehydrate` can rebuild the database from the storage nodes.
The reverse does not work: what is on no storage node any more is lost. How many may fail before that, and what PepperX repairs, is in
[STORAGE.md](STORAGE.md).

[MULTIPROTOCOL_STORAGE_LAYOUT.md](MULTIPROTOCOL_STORAGE_LAYOUT.md) follows single writes and reads of every protocol down to their rows and files.

## Deployment modes

Four compose files are deployments, and a fifth (`compose.test.yaml`) only runs databases for the test suites. In the
diagrams, a solid arrow is client or data traffic and a dotted arrow is telemetry. Ports on arrows from clients are the
published defaults, all of which can be moved in `docker/.env`. Ports marked "commented out" are in the compose file as comments:
NFS and SMB are off until you turn them on ([FILES.md](FILES.md#turn-it-on)). The Memory and single-node files have no NFS or SMB ports;
the controller in them can serve both once you add the ports and the settings.

### Memory

`docker/compose.memory.yaml` runs one process and a dashboard. There is no database, no data volume, and no load
balancer, because a second Memory controller would be a second, unrelated dataset. Clients connect to the process itself. The
only volumes belong to telemetry.

```mermaid
flowchart TB
    clients["Clients"]
    browser["Browser"]
    subgraph stack["compose.memory.yaml"]
        node["node: PepperX in Memory mode<br/>all metadata, payloads, and snapshots in process memory"]
        dash["dashboard :80"]
        subgraph tel["telemetry profile"]
            otel["otel-collector<br/>published 4327, 4328"]
            prom["prometheus :9090<br/>volume prometheus-data<br/>published 9091"]
            tempo["tempo :3200<br/>volume tempo-data<br/>published 3201"]
            loki["loki :3100<br/>volume loki-data<br/>published 3101"]
            graf["grafana :3000<br/>volume grafana-data"]
        end
    end
    fclients["NFS and SMB clients"]
    clients -->|"8100 REST, 8101 S3, 8102 WebSockets,<br/>8103 MCP HTTP, 8104 MCP TCP, 6381 RESP"| node
    fclients -->|"commented out: 2049 NFS, 20048 MOUNT,<br/>32803 NLM, 111 rpcbind, 445 SMB"| node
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
        subgraph tel["telemetry profile"]
            otel["otel-collector"]
            prom["prometheus :9090<br/>volume prometheus-data"]
            tempo["tempo :3200<br/>volume tempo-data"]
            loki["loki :3100<br/>volume loki-data"]
            graf["grafana :3000<br/>volume grafana-data"]
        end
    end
    fclients["NFS and SMB clients"]
    clients -->|"8200 REST, 8201 S3, 8202 WebSockets,<br/>8203 MCP HTTP, 8204 MCP TCP, 6382 RESP"| ctl
    fclients -->|"commented out: 2049 NFS, 20048 MOUNT,<br/>32803 NLM, 111 rpcbind, 445 SMB"| ctl
    browser -->|3020| dash
    browser -->|8200| ctl
    browser -->|3021| graf
    ctl --> pg
    ctl -.->|OTLP 4317| otel
    otel -.->|push| tempo
    otel -.->|push| loki
    prom -.->|scrape 8889| otel
    graf -.-> prom
    graf -.-> tempo
    graf -.-> loki
```

Of the telemetry services only Grafana has a published port, 3021. Nothing has to be copied to grow from here to the next shape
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
    fclients["NFS and SMB clients"]
    clients -->|"8000 REST, 8001 S3, 8002 WebSockets,<br/>8003 MCP HTTP, 8004 MCP TCP, 6379 RESP,<br/>9000 management, 3000 to 3002 web"| sb
    fclients -->|"commented out: 2049 NFS, 20048 MOUNT,<br/>32803 NLM, 111 rpcbind, 445 SMB"| sb
    sb -->|"six PepperX ports,<br/>five NFS and SMB ports"| n1
    sb -->|"six PepperX ports,<br/>five NFS and SMB ports"| n2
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
RESP, MCP over TCP, and SMB connections go to the controller with the fewest connections and stay there. NFS connections go to a controller
chosen by the client's address, so a client that reconnects reaches the same one ([Balancing](#balancing-nfs-and-smb)). PostgreSQL and Switchboard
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
        sns["storage-1, storage-2, storage-3 :8010<br/>zones a, b, c, a volume each"]
        wdash["warden-dashboard :80"]
        eui["edge-ui :80"]
        subgraph tel["telemetry profile"]
            otel["otel-collector"]
            prom["prometheus :9090<br/>volume prometheus-data<br/>published on 127.0.0.1:9090"]
            tempo["tempo :3200<br/>volume tempo-data<br/>published on 127.0.0.1:3200"]
            loki["loki :3100<br/>volume loki-data"]
            graf["grafana :3000<br/>volume grafana-data"]
        end
        subgraph bench["bench profile, off by default"]
            bsb["bench-switchboard"]
            bh["bench-harness<br/>volumes bench-nuget, bench-build"]
        end
    end
    fclients["NFS and SMB clients"]
    clients -->|"8000 to 8004 and 6379 data plane,<br/>9000 Warden management, 9001 edge management,<br/>3000 to 3002 web"| edge
    fclients -->|"commented out: 2049 NFS, 20048 MOUNT,<br/>32803 NLM, 111 rpcbind, 445 SMB"| edge
    edge -->|"six PepperX ports, 9000,<br/>five NFS and SMB ports"| w1
    edge -->|"six PepperX ports, 9000,<br/>five NFS and SMB ports"| w2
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

Warden answers NFS and SMB itself and reaches the files through the controllers' filesystem API, on their REST port
([The Warden path](#the-warden-path)). The controllers' own NFS and SMB listeners stay off.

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
    node["PepperX node in Memory mode<br/>all metadata, payloads, and snapshots in process memory"]
    clients -->|"8000 to 8004 and 6379 data plane,<br/>9000 management, and NFS and SMB when turned on"| warden
    warden --> wdb
    warden -->|"six PepperX ports"| node
```

A restart of the controller loses the tenants' data and the shared rate-limit counters. Accounts, roles, and the mapping of
container names survive in Warden's database.

## Files: NFS, SMB, and the filesystem API

Every container is a folder tree, whichever protocol wrote it. [FILES.md](FILES.md) describes that for users; this section shows how it
is built.

### One storage model

A name is a row of `entries` that points at its folder and at an object ID. The object's current row has its attributes and says where
the bytes are. NFS, SMB, and the filesystem API resolve a path name by name through `entries`; the object protocols use the same rows by key.

```mermaid
flowchart LR
    subgraph PG["PostgreSQL"]
        ctr["containers<br/>root object ID, piece size, name case,<br/>default owner and modes"]
        ent["entries<br/>(container, parent, name) to object ID"]
        ver["extents: version rows<br/>object ID, attributes, change counter, content form"]
        pcs["content_pieces<br/>object offset, length, extent, extent offset, CRC32C"]
        dat["extents: data extents, state Piece"]
        shd["extent_shards<br/>where every shard is"]
        mq["manifest_queue"]
    end
    subgraph SN["Storage nodes"]
        sf["shard files"]
        ms["manifest segments"]
    end
    ctr --> ent
    ent -->|"object ID"| ver
    ver -->|"single extent: the row is the extent"| shd
    ver -->|"piece list"| pcs
    pcs --> dat
    pcs -->|"ranges of an earlier version's extent"| ver
    dat --> shd
    shd --> sf
    mq -->|"manifest writer"| ms
```

Extents never change. A new version names ranges of old extents and of new ones, so writing 4 KiB into a large file stores 4 KiB:

```mermaid
flowchart LR
    subgraph v1["Version 1: S3 PutObject, 2 MiB"]
        p1["single extent"]
    end
    subgraph v2["Version 2: NFS appends 96 KiB"]
        q1["piece 0 to 2 MiB"]
        q2["piece 2 MiB to 2 MiB + 96 KiB"]
    end
    subgraph v3["Version 3: NFS rewrites the first 4 KiB"]
        r1["piece 0 to 4 KiB"]
        r2["piece 4 KiB to 2 MiB"]
        r3["piece 2 MiB to 2 MiB + 96 KiB"]
    end
    eo[("extent O, 2 MiB")]
    en[("extent N, 96 KiB")]
    ef[("extent F, 4 KiB")]
    p1 --> eo
    q1 --> eo
    q2 --> en
    r1 --> ef
    r2 -->|"from offset 4 KiB"| eo
    r3 --> en
```

A compaction job later merges small pieces ([STORAGE.md](STORAGE.md)).

### A partial write

An NFS client appends to a file in several `UNSTABLE` writes and commits. SMB takes the same path, with `FLUSH` and `CLOSE` in place of
`COMMIT`. Nothing reaches PostgreSQL or a storage node before the commit, unless the buffered bytes grow old
(`Files.WriteBackMaxAgeMs`) or the buffer fills (`Files.WriteBackMaxBytes`).

```mermaid
sequenceDiagram
    participant C as NFS client
    participant A as Controller
    participant P as PostgreSQL
    participant S as Storage nodes
    participant O as Other controllers
    C->>A: WRITE at 2 MiB, 32 KiB, UNSTABLE (three times)
    A->>A: Keep the ranges in the write-back buffer
    A-->>C: OK, UNSTABLE, write verifier V
    C->>A: COMMIT
    A->>P: Record one new extent of 96 KiB as Pending, and where its shards go
    A->>S: PUT its shards
    S-->>A: Stored
    A->>P: In one transaction, lock the key and lay the new ranges over the committed piece list
    A->>P: Set size, times, and change counter, and queue the manifest record
    P-->>A: Committed
    A-)O: Object changed
    A-->>C: OK, verifier V
```

Two controllers that write one file have a buffer each. Their commits wait for each other on the key's lock, and each lays its ranges
over what the other committed. A controller that restarts has a new verifier, which tells an NFS client to send its uncommitted writes
again. An SMB client does not do that ([Durability](SMB.md#durability)).

### Opens and locks across controllers

Opens, share modes, byte-range locks, and SMB oplocks and leases are rows in PostgreSQL, owned by the controller that took them. A request on
any controller, over either protocol, is checked against all of them.

```mermaid
flowchart TB
    nc["NFS client"]
    sc["SMB client"]
    oc["S3 client"]
    subgraph ctls["Controllers"]
        c1["controller 1<br/>NFS"]
        c2["controller 2<br/>SMB"]
        c3["controller 3<br/>S3"]
    end
    subgraph pg["PostgreSQL"]
        inst["fs_state_instances<br/>one per NFS or SMB server, with a lease"]
        locks["fs_locks, fs_lock_owners"]
        opens["fs_opens, fs_share_reservations, fs_smb_files"]
        grants["fs_caching_grants, fs_break_requests<br/>SMB oplocks and leases, NFS delegations"]
        grace["fs_grace, fs_reclaims"]
    end
    nc --> c1
    sc --> c2
    oc --> c3
    c1 --> locks
    c1 --> opens
    c2 --> locks
    c2 --> opens
    c1 --> grants
    c2 --> grants
    c3 -->|"share modes"| opens
    c3 -->|"a write asks who caches the object"| grants
    c1 -.->|"renew"| inst
    c2 -.->|"renew"| inst
    inst -.->|"an NFS lease lapsed"| grace
```

When a controller stops renewing for `Files.LockLeaseSeconds` (90), its SMB state is released. Its NFS state is held for reclaim during a
grace period of `Nfs.GracePeriodSeconds` (90). In Memory mode the same state is in the one controller's memory.

A change over any protocol takes back what SMB and NFSv4 clients cache of the object, on every controller, before it is made. It looks again when it is
committed, because a grant may have been given meanwhile:

```mermaid
sequenceDiagram
    participant Z as S3 client
    participant C3 as Controller 3
    participant P as PostgreSQL
    participant C2 as Controller 2
    participant Y as SMB client Y
    Z->>C3: PUT build/out.log
    C3->>P: Who caches object 3002, or the listing of build/?
    P-->>C3: Y holds a lease through controller 2
    C3->>P: Break request, NOTIFY
    P-->>C2: Break the lease on 3002
    C2->>Y: Lease break
    Y->>C2: Cached writes, then the acknowledgment
    C2->>P: Commit Y's writes, lower the grant
    P-->>C3: Given up (or Files.RecallTimeoutSeconds passed: revoked)
    C3->>P: Commit the PUT under the object's lock
    C3->>P: Who caches object 3002 now? Nobody
    C3-->>Z: 200
```

`CachingGrantService` does this for every service that changes objects. It asks an `ICachingGrantIndex` who may hold a grant and each protocol's
`ICachingGrantHolder` to take it back:

```mermaid
flowchart LR
    w["A change over any protocol"] --> svc["CachingGrantService"]
    svc -->|"who may hold a grant?"| index["ICachingGrantIndex<br/>containers with a share or an export: from memory<br/>grants: fs_caching_grants"]
    svc --> smb["SmbCachingGrantHolder<br/>oplocks and leases"]
    svc --> nfs["NfsCachingGrantHolder<br/>read delegations"]
    smb -->|"lease or oplock break"| sc["SMB client"]
    nfs -->|"CB_RECALL"| nc["NFSv4 client"]
```

- **An NFS delegation** is recalled in the same way. The controller that serves the client is told with NOTIFY and calls the client back: over its
  own connection (v4.1, v4.2) or the address it gave (v4.0). Opens to write and exclusive locks of NFS, SMB, and the filesystem API recall
  delegations too, in the state stores, and nothing is delegated while any such state exists.
- **Containers without a share or an export** are known from memory (read once a second), so a write in one asks nothing.
- **A dead controller's grants** end with its lease, or at the recall timeout when a change comes first.
- **Warden** grants none, on purpose ([NFS](WARDEN_NFS.md#no-delegations), [SMB](WARDEN_SMB.md#locks-and-share-modes)). Changes made through it recall
  what the controllers granted.

### Balancing NFS and SMB

```mermaid
flowchart LR
    a["NFS client 10.0.0.5"]
    b["NFS client 10.0.0.9"]
    c["SMB clients"]
    subgraph sb["switchboard"]
        h["2049, 20048, 32803, 111:<br/>Hash of the client's address"]
        lc["445: LeastConnections"]
    end
    c1["controller 1"]
    c2["controller 2"]
    c3["controller 3"]
    a --> h
    b --> h
    c --> lc
    h -->|"10.0.0.5"| c1
    h -->|"10.0.0.9"| c3
    lc --> c1
    lc --> c2
    lc --> c3
```

- Each port hashes by itself, so an NFSv3 client's MOUNT, NLM, and rpcbind connections may reach other controllers than its NFS connection. That works, because
  filehandles and locks are the cluster's.
- When a controller stops, Switchboard sends its clients to another one at once. That suits SMB. It costs NFS clients that hold locks those
  locks ([HIGH_AVAILABILITY.md](HIGH_AVAILABILITY.md#nfs-and-smb)).

### The Warden path

Warden ends NFS and SMB connections itself. Each operation passes the same three steps as every other Warden protocol, then becomes a call to
the filesystem API.

```mermaid
flowchart TB
    nfsi["NFS: client certificate over RPC-with-TLS"]
    smbi["SMB: NTLMv2 with an access key and secret,<br/>or a user ID and SMB password;<br/>or a Kerberos ticket of the tenant's realm"]
    sys["AUTH_SYS alone, SMB guests"]
    refuse["Refused"]
    subgraph w["Warden"]
        id["1. Identity<br/>certificate thumbprint to its credential;<br/>access key or user to its principal;<br/>Kerberos principal to its user;<br/>the tenant has the protocol and method on"]
        az["2. Authorization<br/>the operation's permission on the container, by role"]
        map["3. Tenant mapping<br/>container name to its wx- backend name;<br/>new files take the caller's uid and gid"]
        deny["Access denied, audited"]
    end
    subgraph n["Controllers"]
        api["REST 8000: filesystem API<br/>/v1.0/containers/wx-.../fs/..."]
        st["REST 8000: file state<br/>opens and locks"]
        ev["WebSockets 8002: object events"]
    end
    nfsi --> id
    smbi --> id
    sys --> refuse
    id -->|"unknown, or turned off"| refuse
    id --> az
    az -->|"not permitted"| deny
    az --> map
    map --> api
    map --> st
    ev -.->|"drop cached attributes,<br/>SMB change notification"| w
```

Warden keeps tenant settings, registered certificates, and SMB password hashes in its own database. Locks, opens, and buffered writes are on the
controllers. A Warden replica sends its NFS calls to one controller at a time, and its SMB calls to one, because a file's buffered writes and
their commit must reach the same one. It moves to another when that one cannot be reached. [WARDEN_NFS.md](WARDEN_NFS.md) and [WARDEN_SMB.md](WARDEN_SMB.md) have the rules.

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
`extent-cleanup` schedule removes it with its shards after `Storage.PendingExtentTimeoutSeconds` (3,600). Writers of one key are serialized by a lock in
PostgreSQL, and the last one wins.

String commands over RESP follow the same protocol inside the engine's transaction. The shards of a `MULTI` are written
and flushed together just before the commit. Structured writes change member rows in PostgreSQL and touch no file. The
snapshot writer saves the value to a new extent afterward, and records it as the current snapshot only if the value has
not changed since it was read.

A write that queues a manifest record (inline content, a piece list, or an attribute change) adds it to
`manifest_queue` in the same transaction. The manifest writer puts queued records into segments on the storage nodes
within `Storage.StructuredSnapshotDelaySeconds`. The content that the write replaced stays in storage until then. A writer can ask to
wait for its record, as inline content does (decision F21 of the file protocols plan). Inline and multi-piece content is written only once every live controller and storage
node supports it; until then such a write is `409 ClusterUpgradeRequired`.

Multipart parts are staged on the storage nodes, where any controller can read them. Completing the upload concatenates them
into a new extent through the same write path.

In Memory mode, PepperX buffers the payload in memory while hashing it, counts it against the memory limit, and swaps
the entry under the key's lock.

## Reads

Every read starts in PostgreSQL, which says which row is current and in which form its content is. Inline content is
answered from the row. A piece list is read piece by piece, each a range of its extent, on the paths below. For a
single extent the controller takes one of four paths:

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
also checks whether a backup, a container snapshot, or a restored object still refers to it. Such an extent is kept as `Retained`.

Each Durable controller runs the same background work, and no controller is a leader. The work is jobs, which one controller claims at a
time and any other can finish ([JOBS.md](JOBS.md)). Schedules enqueue the recurring ones: they finish deletes, reclaim abandoned writes
and uploads, purge expired leases and dead controllers, and report extents that no row names. They do not delete those. They also run
container snapshot maintenance: due schedules and their keep rules, expired snapshots, and exclusive bytes. Others sweep expired keys, write
structured snapshots, write queued manifest records to the storage nodes (with a checkpoint segment of the whole
container every `Files.ManifestCheckpointEvery` segments, after which earlier segments are deleted), apply version
retention, and send heartbeats. A Memory controller expires keys on access and with a
sampling loop.

Storage has background work of its own, which any controller with `Storage.Distributed.RunBackgroundJobs` may do: deleting old shards, repairing and
re-protecting extents, drains, rebalancing, and comparing storage nodes with the database. Claims in PostgreSQL keep two controllers off the same
extent, and another one goes on when the first stops. Storage nodes check their own files in the meantime and report damage when a controller asks.

## Folder renames

A folder rename has to be quick however much the folder holds, and every reader has to see the new names the moment it returns. Names
live in the entry tree (`entries`, one row per name, pointing at its parent and its object), so moving a folder is one row update. Each
object row also stores its full key (`extents.object_key`), though, and that key is what the range readers and the storage-level
records use. Rewriting those keys for everything under a large folder in the rename's own transaction made a 100,000-name rename take
two seconds. Decision F25 of the file protocols plan splits the work: the entry moves synchronously, and a durable job rewrites the
stored keys afterwards.

```mermaid
sequenceDiagram
    participant C as Client
    participant N as Controller
    participant P as PostgreSQL
    participant W as Rename worker (any controller)
    C->>N: Rename folder a/ to b/
    N->>P: In one transaction: move the entry, rekey the folder's own row, record the job and the old prefix a/
    P-->>N: Committed
    N-->>C: Success (every protocol sees b/ now)
    N->>N: Publish one Renamed event for the folder
    loop Until the walk ends
        W->>P: Claim the Rename job with a lease of Jobs.LeaseSeconds and a new lease epoch (FOR UPDATE SKIP LOCKED)
        W->>P: One transaction: check the epoch, rewrite the stored keys of the next Files.RenameBatchKeys names, commit the cursor, renew the lease
    end
    W->>P: Mark the job Completed, then release a/ once the container has no open job
```

The job is a `Rename` job of the [job framework](#background-jobs-and-schedules): a row of `storage_jobs` (migration 29) with the
folder's object ID as its purpose key, and its old prefix is registered in `fs_rename_prefixes`. Workers (`Files.RenameWorkers` on
every controller, 2 by default) walk the names under the folder in byte order relative to it, so the cursor of the last committed batch
is enough to resume after a crash or a restart; a restarted controller takes its jobs back at once, and any controller takes over a job
whose lease has lapsed, under a new lease epoch that fences the old holder's late batches off. A folder that moves again while its job
is open restarts the job with the new prefixes. A batch that fails is retried with the framework's backoff, and after
`Jobs.MaxAttempts` failures in a row the job is `Failed` until an operator retries it (`POST /v1.0/admin/jobs/{id}/retry`).

Readers pay only where they read stored keys. Point reads and namespace operations resolve names through the entry tree and do not
notice the job. Readers that select by stored key range (listings that do not walk the tree, version listings, `KEYS`, `RANDOMKEY`,
search index refreshes, backups) call `pepperx_rename_catch_up` first: one index probe when the container has no move, and otherwise
they run the container's open jobs to the end before they read. Snapshot capture, expiry sweeps, and time series label queries map
each stored key through `pepperx_key_now` to its current name while the container has an open job. A job's rewrite, like any other
change of a current file row's key, queues a `Rename` manifest record, so a rebuild from the storage nodes restores current names. Memory
mode renames synchronously and has no rename jobs. [STORAGE.md](STORAGE.md#folder-renames-and-rename-jobs) has the settings and metrics.

## Background jobs and schedules

Background work that must survive a restart runs on one job framework (decision F27 of the file protocols plan; [JOBS.md](JOBS.md)).
A job is a row of `storage_jobs` in Durable mode (an in-memory store in Memory mode) with a kind, a scope (tenant, container, object
ID, node), a typed JSON payload, a cursor, generic progress, a lease with an owner and an epoch, attempts with backoff, a purpose key
for deduplication, a parent, and a cancel flag. Each controller's job host runs the workers of every registered kind:

```mermaid
flowchart LR
    subgraph Controller["Each controller"]
        host["Job host: workers per kind (claim, step, save cursor, renew lease)"]
        scheduler["jobs.scheduler loop: fire due schedules"]
        monitor["jobs.monitor loop: summary metrics, retention"]
        liveness["Liveness registry: loops report ticks"]
    end
    db[("storage_jobs, job_schedules")]
    host -- "claim with FOR UPDATE SKIP LOCKED; writes fenced by lease epoch" --> db
    scheduler -- "compare-and-set next run, insert the run" --> db
    monitor --> db
    scheduler -.-> liveness
    monitor -.-> liveness
```

A handler does one idempotent step at a time from the saved cursor; the host saves the step with the lease epoch of its claim, so a
worker whose lease was taken over writes nothing. A restarted controller releases the jobs it held; a stopped one's jobs are claimed
by others after `Jobs.LeaseSeconds`. A schedule enqueues an ordinary job of its kind once for the cluster: the controller that wins the
compare-and-set on the schedule's next run inserts the run, and the run's purpose key keeps a second one from being enqueued while it
is open. The few loops that must tick on every controller at a short period (the scheduler, leases, event delivery) stay
hosted services and report to the liveness registry.

A job that a request waits for (a container delete, a backup, a restore) is created already claimed and runs at once on the controller
that got the request, so it costs the caller no poll; if that controller dies, another one finishes it. Every transaction in which a job
changes data checks its lease epoch, so a controller that was paused and lost the job cannot delete or write anything afterwards.

[JOBS.md](JOBS.md#kinds) lists the kinds and schedules. The data protection jobs share the table and keep their own rules.

## Snapshots and clones

A container snapshot is a read-only view of one container at one instant; a clone is a new container copied from one.
[SNAPSHOTS.md](SNAPSHOTS.md) describes them for users. They add no process, port, or volume to any deployment: in Durable
mode a snapshot is rows in PostgreSQL that point at extents the storage nodes already keep, plus a manifest stored like
any other system extent, and in Memory mode it is held in the controller's memory.

| | Durable mode | Memory mode |
|---|---|---|
| The snapshot and its schedules and clone records | `snapshots`, `snapshot_schedules`, and `clones` in PostgreSQL (migration 20) | The Memory metadata driver (`MemorySnapshotMethods`), in process memory |
| One entry per object, noncurrent version, and delete marker | `snapshot_entries`: a copy of the object's metadata and the `extent_id` that holds its payload, `ON DELETE RESTRICT` | A list in the snapshot's memory record |
| String payloads | The container's own extents, by reference. The reference query covers `snapshot_entries`, so the reclaimer keeps a referenced extent as `Retained` | The live immutable payload, shared |
| Structured values | A snapshot file (an extent) of the version the snapshot saw: the value's current one when it holds that version, otherwise one written by the capture | A deep copy in the snapshot file format, stored as a payload record under `~snapshots/` |
| What survives a rebuild | The manifest, a system extent in the `_system` namespace, written through the storage driver when the snapshot is ready | Nothing; everything is lost on restart |
| Capture consistency | The capture fence (an advisory lock per container) and one `REPEATABLE READ` transaction | The container gate's write side, held for the whole capture |
| Space | Shared with live data until it changes | Every copied byte counts against `Storage.Memory.MaxMemoryBytes` |

Behind Warden nothing changes on the controllers. Warden maps tenant container names to backend names on every snapshot
route and keeps `snapshotownership` and `backupownership` rows in its own database, so a tenant keeps its snapshots after
it deletes the container ([WARDEN.md](WARDEN.md#snapshots-and-clones)).

### Capture

Writers to a container take its fence in share mode together with their key lock. The capture takes it exclusively,
only until its transaction has fixed its view of the database, so writers wait at most about
`Snapshots.MaxCaptureStallMs`. The rest of the capture reads that fixed view while writers carry on.

```mermaid
sequenceDiagram
    participant C as Client
    participant N as Controller
    participant W as Writers to the container
    participant P as PostgreSQL
    participant S as Storage nodes
    C->>N: POST /v1.0/containers/{c}/snapshots
    N->>P: Refuse if a live peer in nodes runs an older version
    N->>P: Insert the snapshots row, state Capturing
    N->>P: pg_advisory_lock on the container's fence, lock_timeout MaxCaptureStallMs
    Note over W,P: Writes in flight finish. New writes wait for their shared fence
    alt Fence not taken in time, or a serialization conflict
        N->>P: Give the fence up and start again, up to CaptureAttempts
    end
    N->>P: BEGIN REPEATABLE READ, then one statement fixes the view and releases the fence
    Note over W,P: Writers continue. The transaction still sees the container at AsOfUtc
    loop Pages of current objects, noncurrent versions, and delete markers
        N->>P: Read the page in the transaction
        opt A structured value whose snapshot file is older than the version seen
            N->>S: Write a snapshot file of that version (entered after the commit)
        end
        N->>P: Insert snapshot_entries: string extents, current snapshot files, markers
    end
    N->>P: COMMIT, then enter the snapshot files written for the capture
    N->>S: Write the manifest as a system extent in _system
    N->>P: State Ready, with the manifest's location
    N-->>C: 201 with the snapshot
```

In Memory mode the capture takes the container gate's write side (waiting at most `Snapshots.MaxCaptureStallMs` for a
script to leave), copies every entry while holding it, then reserves the copies' bytes against the memory limit all at
once. A snapshot that does not fit is refused with `507` and nothing is evicted.

### A snapshot shares, a clone copies

A snapshot of a container references that container's own extents, so a rebuild, which assigns each file by the container
and key in its header, still finds every file. A clone is a full copy: the clone job reads each entry and writes a new
extent whose header names the clone, so the clone and its source share nothing.

```mermaid
flowchart LR
    subgraph orders["Container orders, now"]
        la["a.txt, unchanged"]
        lb["b.txt, rewritten after the snapshot"]
    end
    subgraph snap["Snapshot of orders"]
        ea["entry a.txt"]
        eb["entry b.txt"]
    end
    subgraph dev["Clone orders-dev"]
        ca["a.txt"]
        cb["b.txt"]
    end
    xa[("extent A<br/>header: orders, a.txt<br/>Active")]
    xbold[("extent B1<br/>header: orders, b.txt<br/>Retained")]
    xbnew[("extent B2<br/>header: orders, b.txt<br/>Active")]
    ya[("extent A copy<br/>header: orders-dev, a.txt")]
    yb[("extent B1 copy<br/>header: orders-dev, b.txt")]
    la --> xa
    ea --> xa
    lb --> xbnew
    eb --> xbold
    ca --> ya
    cb --> yb
    xa -. "copied by the clone job" .-> ya
    xbold -. "copied by the clone job" .-> yb
```

`SharedBytes` in `GET .../snapshot-space` is extent A here; `SnapshotExclusiveBytes` is extent B1, which deleting the
snapshot would free. The clone's extents are its own and are counted as its live bytes. A structured value is copied the same way: the clone rebuilds it from
the snapshot file into member rows of its own.

### Rollback

A rollback is a `SnapshotRollback` job that the request waits for: each key is changed in one transaction with the job's cursor, so
another controller goes on after the last of them when this one stops. With `PreserveCurrent` the request first takes a `Safety` snapshot through the capture above, so the
container's state before the rollback can be rolled back to in turn. Then it deletes the live keys the snapshot does not
hold and restores the keys whose value differs. It does not hold writers back.

```mermaid
sequenceDiagram
    participant C as Client
    participant N as Controller
    participant P as PostgreSQL
    participant S as Storage nodes
    C->>N: POST /v1.0/containers/{c}/snapshots/{s}/rollback
    N->>P: Read the container and the snapshot: Ready, and of this container
    opt PreserveCurrent, the default
        N->>P: Take a Safety snapshot of the container (the capture above)
    end
    loop Pass 1: live keys, 1000 at a time
        N->>P: Which of these keys does the snapshot hold, unexpired?
        N->>P: Delete the rest (a delete marker in a versioned container)
    end
    loop Pass 2: the snapshot's current entries, CloneCopyBatchSize at a time
        N->>P: Same extent, version, and expiry as the live row?
        alt Changed or missing
            N->>P: A string at its own key: a new live row sharing the snapshot's file
            N->>S: Otherwise copy the payload, or read the structured value's snapshot file
            N->>P: and write the value's rows
        end
    end
    N->>N: Publish SnapshotRolledBack
    N-->>C: 200 with KeysRestored, KeysDeleted, KeysUnchanged, and the safety snapshot
```

In Memory mode both passes write through the ordinary write service and the data-type engine.

### What a rebuild restores

`rehydrate --mode Rebuild` (and `Repair`) rebuilds the database from the storage nodes. Piece lists, inline content,
attribute changes, and object IDs come back from the object manifest segments after the extent headers, and for each
object the newer of the record and the header (by change counter) wins. Each object then takes the key of its last `Rename`
record, so renames made after an object's content was written survive the rebuild. Snapshots come back from their manifests, after
the live objects and before files that no row names are reported.

```mermaid
flowchart TB
    subgraph sn["Storage nodes"]
        cm["Container and function manifests"]
        ext["Extent shards, each header naming container, key, and version"]
        om["Object manifest segments: system extents of kind ObjectManifest"]
        sm["Snapshot manifests: system extents in _system"]
    end
    subgraph rh["RehydrationService"]
        r1["1. Containers and function libraries from their manifests"]
        r2["2. Live objects and versions from extent headers"]
        r2b["3. Piece lists, inline content, attributes, object IDs,<br/>and last renames from object manifest segments"]
        r3["4. SnapshotRegistrar: each manifest whose snapshot<br/>the database does not know, or knows without all its objects"]
        r4["5. Report files that no row names"]
    end
    subgraph pg["PostgreSQL"]
        live["containers, extents: Active and Noncurrent"]
        pieces["content_pieces, extents: Piece"]
        snaps["snapshots, Ready, and snapshot_entries"]
        ret["extents: Retained and Piece, and content_pieces,<br/>for files only snapshots hold"]
        gone["Not rebuilt: snapshot_schedules, clones"]
    end
    cm --> r1 --> live
    ext --> r2 --> live
    om --> r2b --> pieces
    r2b --> live
    sm --> r3
    r3 --> snaps
    r3 -->|"a file a live row already has: shared"| live
    r3 -->|"a file only snapshots hold"| ret
    r1 --> r2 --> r2b --> r3 --> r4
```

A clone needs no step of its own: its files name it in their headers, so step 2 rebuilds it as an ordinary container.
An entry whose data is missing from storage is left out; the report counts these in `SnapshotObjectsMissing` and names them under `Drift`.
It counts registered snapshots in `SnapshotsRestored`, and objects that a later run adds to them in `SnapshotObjectsAdded`; manifest segments are counted in `ManifestSegmentsRead`, `ManifestVersionsRestored`,
`ManifestRenamesApplied`, `HardLinksRestored` (the names of hard-linked files), and `ObjectIdsRepaired`.

## Telemetry

Controllers, storage nodes, Warden, and Switchboard push metrics, traces, and logs over OTLP to the collector. The collector forwards traces
to Tempo and logs to Loki, and exposes metrics on port 8889 for Prometheus to scrape. Grafana reads all three stores. The
profile is on by default through `COMPOSE_PROFILES` in `docker/.env`. Separately, each controller records its own request
analytics for the dashboard, in PostgreSQL or, in Memory mode, in memory. [TELEMETRY.md](TELEMETRY.md) and
[ANALYTICS.md](ANALYTICS.md) have the details.
