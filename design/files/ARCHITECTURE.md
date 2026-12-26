# File protocols: target architecture

Target block diagrams for every deployment mode the file protocols plan changes ([FILE_PROTOCOLS_PLAN.md](../../FILE_PROTOCOLS_PLAN.md),
FP24.2), and diagrams of the storage model, the partial write, lock state, and the Warden path (FP24.3), drawn from the plan as merged (decisions F1 to F23), [MULTIPROTOCOL_STORAGE_LAYOUT.md](../../docs/MULTIPROTOCOL_STORAGE_LAYOUT.md),
[UX.md](UX.md), and [DX.md](DX.md).

**Nothing in this file is built yet unless it says so.** The diagrams of what runs today are in
[docs/ARCHITECTURE.md](../../docs/ARCHITECTURE.md). When a milestone ships, FP24.4 moves its part of this file there, redraws the modes it
changed, and deletes it here. Each section says which work items build what it shows.

Conventions are those of `docs/ARCHITECTURE.md`: a solid arrow is client or data traffic, a dotted arrow is control traffic (events,
recalls, lease renewal), and ports on arrows from clients are container ports unless the label says otherwise. The telemetry profile is
left out of every diagram here because the file protocols add no telemetry service, port, or volume; FP14 adds metrics, spans, and a
Grafana dashboard to the services already drawn in `docs/ARCHITECTURE.md`.

- [What changes, in one table](#what-changes-in-one-table)
- [Inside a controller](#inside-a-controller)
- [Memory](#memory)
- [Durable, single node](#durable-single-node)
- [Durable, scale-out](#durable-scale-out)
- [Durable behind Warden](#durable-behind-warden)
- [Memory behind Warden](#memory-behind-warden)
- [The unified storage model](#the-unified-storage-model)
- [A partial write through the write-back buffer](#a-partial-write-through-the-write-back-buffer)
- [Lock and lease state across controllers](#lock-and-lease-state-across-controllers)
- [The Warden path](#the-warden-path)
- [Open points the diagrams depend on](#open-points-the-diagrams-depend-on)

## What changes, in one table

| | Today | Target |
|---|---|---|
| Controller listeners | REST 8000, S3 8001, WebSockets 8002, MCP 8003 and 8004, RESP 6379 | The same, plus NFS 2049 (NFSv3, 4.0, 4.1, 4.2 on one port), MOUNT 20048 for NFSv3, and SMB 445 (2.0.2 to 3.1.1), each behind its own `Enabled` flag, off by default (F4, F5, F13) |
| Storage nodes | Port 8010, shards and system extents | Unchanged. NFS and SMB never run on a storage node |
| PostgreSQL | Metadata, structured values, shard locations, coordination | Also the entry tree (`entries`), file protocol state (`fs_locks`, `fs_share_reservations`, `fs_opens`, caching grants), deferred deletes of files unlinked while open (`fs_deferred_deletes`), exports, shares, and `key_renames`. `content_pieces` and `manifest_queue` already shipped with FP1 |
| Controller memory | Object cache, MCP sessions | Also the entry cache, the write-back buffer, the read cache, and the NFS write verifier |
| Switchboard (scale-out) | HTTP round robin; RESP and MCP over TCP least connections | Also NFS and MOUNT by source-address hash, SMB by least connections, with PROXY protocol v2 toward the controllers (FP18.1) |
| Warden | Terminates RESP and MCP over TCP, relays HTTP | Also terminates NFS and SMB itself (OpenNFS and OpenCIFS in `DataPlane/Nfs` and `DataPlane/Smb`) and calls the controllers' filesystem API (FP9, FP10) |
| Compose files | Six PepperX ports per stack | NFS and SMB ports in `compose.yaml` and `compose.warden.yaml`, commented out by default (FP18.1) |

## Inside a controller

Built by FP2 (file data path), FP3 (namespace), FP5 (locks and opens), FP6 (filesystem API), FP7 (NFS), FP8 (SMB), FP12 (change
notification), and FP13 (caching grants). The object services and the two drivers are as they are today; FP1 already gave them the
content forms (single extent, piece list, inline) and manifest records.

```mermaid
flowchart TB
    subgraph ctl["Controller"]
        subgraph fe["Protocol frontends"]
            obj["REST, S3, WebSockets, MCP, RESP<br/>(today)"]
            nfs["NFS 2049, MOUNT 20048<br/>OpenNFS, behind Nfs.Enabled"]
            smb["SMB 445<br/>OpenCIFS, behind Smb.Enabled"]
            fsapi["Filesystem API<br/>/v1.0/containers/{c}/fs/ on REST 8000"]
        end
        subgraph svc["Services"]
            ns["Namespace service<br/>path resolution, create, rename, link, remove"]
            fds["FileDataService<br/>range reads over pieces, range writes, truncate, commit"]
            wb["Write-back buffer<br/>dirty ranges by object ID, Files.WriteBackMaxBytes"]
            st["Protocol state store<br/>INfsStateStore, IOpenCifsSharedStateStore"]
            os["Object services and data-type engine<br/>(today, with FP1 content forms)"]
        end
        subgraph mem["Per-controller memory"]
            ec["Entry cache<br/>(parent_id, name) to object_id"]
            rc["Read cache<br/>by extent ID and range"]
            wv["NFS write verifier<br/>boot instance ID"]
        end
        bg["Background: compactor, manifest writer, janitor<br/>(lock lease expiry added), the loops of today"]
        bus["ObjectEventBus"]
        meta["IMetadataDatabaseDriver"]
        sto["IExtentStorageDriver"]
    end
    obj --> ns
    obj --> os
    nfs --> ns
    nfs --> fds
    nfs --> st
    smb --> ns
    smb --> fds
    smb --> st
    fsapi --> ns
    fsapi --> fds
    fsapi --> st
    fds --> wb
    fds --> os
    ns --> ec
    fds --> rc
    nfs --> wv
    os --> meta
    os --> sto
    ns --> meta
    st --> meta
    bg --> meta
    bg --> sto
    bus -.->|"invalidate entries, recall grants"| ec
    bus -.-> st
    meta --> pg[("Durable: PostgreSQL")]
    sto --> sn["Durable: storage nodes"]
    meta -.-> ms["Memory: MemoryStore, in process"]
    sto -.-> ms
```

Every protocol resolves keys through the same namespace service and reads and writes content through the same object services, so a file
written over NFS is an object over S3 the moment it is committed (F1, F16). In Memory mode the state store keeps locks, opens, and
grants in process memory; there is no compactor rate limit to tune and no manifest writer.

## Memory

Built by FP19 with FP7 and FP8. `compose.memory.yaml` gains the three file ports on the one `node` service. The controller holds
everything in memory, including the entry tree, piece lists, locks, opens, and caching grants, and exports, shares, and runtime SMB
accounts made in the dashboard are lost on restart (UX.md, "What each deployment shape shows").

```mermaid
flowchart TB
    clients["Object clients"]
    fclients["NFS and SMB clients"]
    browser["Browser"]
    subgraph stack["compose.memory.yaml"]
        subgraph node["node: PepperX in Memory mode"]
            objl["REST, S3, WebSockets, MCP, RESP listeners"]
            fl["NFS 2049, MOUNT 20048, SMB 445<br/>off until Nfs.Enabled, Smb.Enabled"]
            store["MemoryStore: objects, entry tree, piece lists,<br/>attributes, locks, opens, grants, exports, shares"]
            wbm["write-back buffer"]
            objl --> store
            fl --> wbm --> store
            fl --> store
        end
        dash["dashboard :80"]
    end
    clients -->|"8100 REST, 8101 S3, 8102 WebSockets,<br/>8103 MCP HTTP, 8104 MCP TCP, 6381 RESP"| objl
    fclients -->|"2049, 20048, 445<br/>host ports set by FP18"| fl
    browser -->|3010| dash
    browser -->|8100| objl
```

One controller means no cluster state: a lock or a grant is a conflict check in memory. A restart empties the node as it does today;
NFS clients see a new write verifier and resend uncommitted writes, and SMB clients reconnect.

## Durable, single node

Built by FP7 and FP8. `compose.single.yaml` gains the three file ports on its `node` service. File protocol state is in PostgreSQL even
with one controller, so growing to the scale-out shape moves nothing.

```mermaid
flowchart TB
    clients["Object clients"]
    fclients["NFS and SMB clients"]
    browser["Browser"]
    subgraph stack["compose.single.yaml"]
        subgraph node["node: PepperX, Durable"]
            ctl["controller<br/>object listeners and NFS 2049, MOUNT 20048, SMB 445<br/>write-back buffer, entry cache"]
            sn["storage node, in process<br/>volume storage-data"]
            ctl --> sn
        end
        pg[("postgres :5432<br/>volume postgres-data<br/>entries, content_pieces, fs_locks, fs_opens,<br/>fs_share_reservations, caching grants, exports, shares")]
        dash["dashboard :80"]
    end
    clients -->|"8200 REST, 8201 S3, 8202 WebSockets,<br/>8203 MCP HTTP, 8204 MCP TCP, 6382 RESP"| ctl
    fclients -->|"2049, 20048, 445<br/>host ports set by FP18"| ctl
    browser -->|3020| dash
    browser -->|8200| ctl
    ctl --> pg
```

## Durable, scale-out

Built by FP7, FP8, FP5, FP13, and FP18.1. The controllers serve NFS and SMB beside the object protocols. Switchboard gains TCP listeners
for 2049, 20048, and 445, published in `compose.yaml` but commented out by default. Locks, opens, share reservations, and caching grants
are cluster-wide in PostgreSQL (F11), so a client on any controller sees a conflict held on any other.

```mermaid
flowchart TB
    clients["Object clients and browsers"]
    nfsc["NFS clients"]
    smbc["SMB clients"]
    subgraph stack["compose.yaml"]
        subgraph sb["switchboard"]
            http["HTTP 8000 to 8003: round robin<br/>(MCP sessions sticky)"]
            tcp["RESP 6379, MCP TCP 8004: least connections"]
            nfsl["NFS 2049, MOUNT 20048: source-address hash"]
            smbl["SMB 445: least connections"]
        end
        n1["controller 1<br/>write-back buffer, verifier V1"]
        n2["controller 2<br/>write-back buffer, verifier V2"]
        n3["controller N"]
        pg[("postgres :5432<br/>metadata, entries, content_pieces,<br/>fs_locks, fs_opens, fs_share_reservations,<br/>caching grants, exports, shares")]
        sns["storage-1 to storage-6 :8010<br/>zones a, b, c, a volume each"]
    end
    clients --> http
    clients --> tcp
    nfsc -->|"2049, 20048 (commented out by default)"| nfsl
    smbc -->|"445 (commented out by default)"| smbl
    http --> n1
    http --> n2
    http --> n3
    tcp --> n1
    tcp --> n2
    nfsl -->|"PROXY v2, same client to the same controller"| n1
    smbl -->|"PROXY v2"| n2
    n1 --> pg
    n2 --> pg
    n3 --> pg
    n1 --> sns
    n2 --> sns
    n3 --> sns
    pg -.->|"LISTEN/NOTIFY: entry changes, recalls, breaks"| n1
    pg -.-> n2
    pg -.-> n3
```

### Switchboard balancing for the file protocols

```mermaid
flowchart LR
    subgraph clients["Clients"]
        a["NFS client 10.0.0.5"]
        b["NFS client 10.0.0.9"]
        c["SMB client 1"]
        d["SMB client 2"]
    end
    subgraph sb["switchboard"]
        h["source-address hash<br/>2049 and 20048"]
        lc["least connections<br/>445"]
    end
    subgraph ctl["Controllers"]
        c1["controller 1<br/>NFS opens and client record of 10.0.0.5<br/>(state rows in PostgreSQL)"]
        c2["controller 2"]
        c3["controller 3"]
    end
    a --> h
    b --> h
    c --> lc
    d --> lc
    h -->|"hash(10.0.0.5)"| c1
    h -->|"hash(10.0.0.9)"| c3
    lc -->|"fewest connections"| c2
    lc --> c3
    h -.->|"controller 1 fails: the hash moves 10.0.0.5,<br/>new verifier, client resends and reclaims in the grace period"| c2
```

NFS uses source-address hash so a client keeps its controller while that controller lives: its write-back buffer and write verifier are
there. When the controller fails, the hash sends the client to another one; the client sees a new verifier, resends what it had not seen
committed, and reclaims its locks and opens during `Nfs.GracePeriodSeconds`. SMB uses least connections; SMB 3 durable handles are not
in the first release, so a controller failure closes open files and the client reopens them. Locks survive in PostgreSQL either way.

## Durable behind Warden

Built by FP9, FP10, FP6, and FP18. Warden terminates NFS and SMB itself, because it must authenticate, authorize each operation, and
rewrite tenant names, and neither protocol can be relayed as bytes once those are needed. Behind it, Warden calls the controllers'
filesystem API on their REST port with the backend `wx-` container name, as it already terminates RESP and calls the controllers.
Controllers and storage nodes still publish nothing.

```mermaid
flowchart TB
    clients["Object clients and browsers"]
    nfsc["NFS clients<br/>mutual TLS or Kerberos"]
    smbc["SMB clients<br/>NTLMv2 or Kerberos, signed"]
    kdc["Tenant KDCs<br/>(each tenant's realm)"]
    subgraph stack["compose.warden.yaml"]
        subgraph edge["edge: Switchboard"]
            eh["8000 to 8004, 6379, 9000, 3000 to 3002<br/>(today)"]
            enfs["NFS 2049, MOUNT 20048"]
            esmb["SMB 445"]
        end
        subgraph w1["warden 1"]
            wsb["embedded Switchboard<br/>HTTP, RESP, MCP TCP (today)"]
            wn["DataPlane/Nfs: OpenNFS<br/>RPC-with-TLS, RPCSEC_GSS"]
            ws["DataPlane/Smb: OpenCIFS<br/>signing, encryption on 3.x"]
            wa["AuthenticationService, OperationScopeMap,<br/>ContainerNamespaceService, audit"]
            wc["filesystem API client<br/>one controller per NFS or SMB connection"]
            wn --> wa
            ws --> wa
            wa --> wc
        end
        w2["warden N"]
        n1["controller 1<br/>write-back buffer"]
        n2["controller N"]
        pg[("postgres :5432<br/>databases pepperx, warden, edge<br/>volume postgres-data")]
        sns["storage-1, storage-2, storage-3 :8010"]
    end
    clients --> eh
    nfsc -->|"2049, 20048 (commented out by default)"| enfs
    smbc -->|"445 (commented out by default)"| esmb
    eh --> wsb
    enfs --> wn
    esmb --> ws
    eh --> w2
    enfs --> w2
    esmb --> w2
    wsb -->|"six PepperX ports"| n1
    wc -->|"REST 8000: /v1.0/containers/wx-.../fs/...<br/>data, commit, fs/state"| n1
    wc -.->|"WebSockets 8002: FileGrantRecall events"| n1
    w2 --> n2
    wa --> pg
    wn -.->|"Kerberos: keys from the tenant's keytab"| kdc
    n1 --> pg
    n2 --> pg
    n1 --> sns
    n2 --> sns
```

What Warden keeps and what it does not:

| State | Where |
|---|---|
| Tenant file-protocol settings, Kerberos realms and keytabs, principal maps, client certificate registrations, SMB password NT hashes (encrypted), per-tenant uid and gid | Warden's database (all four providers) |
| NFS filehandles | Built by Warden from the object ID and container, signed with `dataPlane.nfsProtocol.fileHandleSecret`, which every replica shares. The controllers' `Nfs.FileHandleSecret` is unused behind Warden |
| Locks, opens, share reservations, caching grants | Not in Warden: OpenNFS and OpenCIFS in Warden use state stores that call the controllers' `/fs/state` routes, so the state lives in PostgreSQL with the state of node-local clients (F11) |
| Buffered writes | Not in Warden: the controller it pins the connection to buffers them (`PUT .../data?stable=false`, then `POST .../commit` on the same controller, DX.md) |

The Warden path itself (identity, authorization, tenant mapping) is drawn in [The Warden path](#the-warden-path).

## Memory behind Warden

The same Warden frontends in front of one Memory controller. No compose file ships this shape, as today. Warden's own state survives a
controller restart; the tenants' files, locks, and grants do not.

```mermaid
flowchart TB
    clients["Object clients and browsers"]
    fclients["NFS and SMB clients"]
    warden["Warden, one or more replicas<br/>DataPlane/Nfs, DataPlane/Smb"]
    wdb[("Warden database<br/>SQLite for one replica,<br/>MySQL, PostgreSQL, or SQL Server for more")]
    node["PepperX node in Memory mode<br/>entry tree, piece lists, locks, opens, grants in process memory"]
    clients -->|"8000 to 8004 and 6379 data plane,<br/>9000 management"| warden
    fclients -->|"2049, 20048, 445"| warden
    warden --> wdb
    warden -->|"six PepperX ports"| node
    warden -->|"REST 8000: fs API and fs/state"| node
```

## The unified storage model

One way to store content, whatever protocol wrote it (F1, F2). FP1 shipped the object IDs, attributes, content forms, `content_pieces`,
and manifest records, and they are already in `docs/ARCHITECTURE.md`; the entry tree (FP3) is what is still to come. The diagram puts
every piece of state where it lives. MULTIPROTOCOL_STORAGE_LAYOUT.md section 3 has the same picture with the per-state loss table.

```mermaid
flowchart LR
    subgraph PG["PostgreSQL: authoritative"]
        direction TB
        ctr["containers<br/>root_object_id, piece_bytes, name_case,<br/>default attributes (FP1, shipped)"]
        ent["entries (FP3, target)<br/>(container_id, parent_id, name) to object_id, kind"]
        ver["extents: version rows<br/>object_id, attributes, change counter,<br/>content form, inline_content (FP1, shipped)"]
        pcs["content_pieces (FP1, shipped)<br/>version row, object offset, length,<br/>extent, extent offset, CRC32C"]
        dat["extents: data extents<br/>state Piece"]
        shd["extent_shards<br/>where every shard is"]
        mq["manifest_queue (FP1, shipped)<br/>records queued in the change's transaction"]
    end
    subgraph SN["Storage nodes"]
        direction TB
        sf["shard files<br/>extent header and payload,<br/>CRC32C per shard chunk, SHA-256"]
        ms["manifest segments<br/>system extents of kind ObjectManifest,<br/>deltas and checkpoints"]
    end
    ctr -->|"root_object_id"| ent
    ent -->|"object_id: current version row"| ver
    ver -->|"single extent: the row is the extent"| shd
    ver -->|"piece list"| pcs
    pcs -->|"extent_id, RESTRICT"| dat
    pcs -->|"ranges of an earlier version's extent"| ver
    dat --> shd
    shd --> sf
    mq -->|"manifest writer"| ms
```

```mermaid
erDiagram
    containers ||--o{ entries : "root_object_id, parent_id"
    entries }o--|| extents : "object_id, current version row"
    extents ||--o{ content_pieces : "version_row_id, CASCADE"
    content_pieces }o--|| extents : "extent_id, RESTRICT"
    extents ||--o{ extent_shards : "shards"
    snapshot_entries }o--o| extents : "extent_id, RESTRICT"
    multipart_parts }o--o| extents : "extent_id, RESTRICT"
    containers ||--o{ manifest_queue : "queued records"
    containers ||--o{ manifest_segments : "segments written"
```

The three content forms of one object over time. Extents never change; a new version names ranges of old extents and of new ones, and a
range no piece covers is a hole that reads as zeros.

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
    eo[("ext_o, 2 MiB")]
    en[("ext_n, 96 KiB, state Piece")]
    ef[("ext_f, 4 KiB, state Piece")]
    p1 --> eo
    q1 --> eo
    q2 --> en
    r1 --> ef
    r2 -->|"offset 4 KiB"| eo
    r3 --> en
```

A small file (up to `Files.InlineMaxBytes`, 4 KiB) is a fourth case with no extent at all: its bytes are in the version row, and the write
is acknowledged only after its manifest record is on the storage nodes (F21).

## A partial write through the write-back buffer

Built by FP2 (docs/MULTIPROTOCOL_STORAGE_LAYOUT.md 4.13 and 6.5). An NFS client on controller A appends to `build/out.log` (object 3002, one
extent `ext_o`) in three `UNSTABLE` writes and commits. Nothing reaches PostgreSQL or the storage nodes until the commit.

```mermaid
sequenceDiagram
    participant C as NFS client
    participant A as Controller A
    participant B as Write-back buffer (A)
    participant P as PostgreSQL
    participant S as Storage nodes
    participant O as Other controllers
    C->>A: WRITE 3002, offset 2 MiB, 32 KiB, UNSTABLE
    A->>B: Dirty range
    A-->>C: OK, UNSTABLE, verifier VA
    C->>A: WRITE, WRITE (two more ranges)
    A->>B: Dirty ranges
    A-->>C: OK, UNSTABLE, VA
    C->>A: COMMIT 3002
    A->>B: Take the dirty ranges: one run of 96 KiB
    A->>P: Record extent ext_n as Pending, and where its shards go
    A->>S: PUT shards of ext_n, CRC32C per piece
    S-->>A: Stored
    A->>P: BEGIN
    A->>P: Advisory lock on object 3002
    A->>P: Re-read the committed piece list, lay the flushed ranges over it
    A->>P: Insert version row v_n with its content_pieces, size, mtime, change counter 7 to 8
    A->>P: ext_n to state Piece, old row Noncurrent (versioned) or Deleting, Retained while referenced
    A->>P: Queue the manifest record (attributes and the new piece)
    A->>P: COMMIT
    A-)O: ObjectEventBus: object 3002 changed (caches, recalls)
    A-->>C: OK, verifier VA
    Note over A,S: Later, the manifest writer puts the record in a segment on the storage nodes
```

| Trigger | Flushes | Replies after the commit |
|---|---|---|
| NFS `COMMIT`, `WRITE` with `FILE_SYNC` or `DATA_SYNC`, NFSv4 `CLOSE` | The object's dirty ranges | Yes |
| SMB `FLUSH`, `CLOSE`, `WRITE` with write-through, or every write on a share with `WriteThroughAlways` (F22) | The object's dirty ranges | Yes |
| The buffer is over `Files.WriteBackMaxBytes` (256 MiB) | Oldest first; writers are slowed | No reply waits |
| An object's oldest dirty byte is older than `Files.WriteBackMaxAgeMs` (5 s) | That object | No reply waits |

Two controllers writing one object have independent buffers; their commits serialize on the object's advisory lock, and each lays its
ranges over what the other committed, so no acknowledged byte is lost. If controller A stops before the `COMMIT`, nothing reached
PostgreSQL; the client's next request reaches another controller (the source-address hash moves it), sees a different verifier, and
resends. Later, the compactor may rewrite `v_n`'s two pieces into one extent and commit a new piece list with the same content.

## Lock and lease state across controllers

Built by FP5 (locks, opens, share reservations) and FP13 (delegations, oplocks, leases). Every grant is a row in PostgreSQL with its
owning controller and a lease expiry, so a request on any controller, from any protocol, sees state held on any other (F11).

```mermaid
flowchart TB
    subgraph clients["Clients"]
        nc["NFS client X"]
        sc["SMB client Y"]
        oc["S3 client Z"]
    end
    subgraph ctls["Controllers"]
        c1["controller 1<br/>OpenNFS with the PostgreSQL INfsStateStore"]
        c2["controller 2<br/>OpenCIFS with the PostgreSQL IOpenCifsSharedStateStore"]
        c3["controller 3<br/>S3 handler"]
    end
    subgraph pg["PostgreSQL"]
        locks["fs_locks<br/>object_id, owner, client, range, type,<br/>owning controller, lease expiry"]
        shares["fs_share_reservations<br/>NFSv4 OPEN share and deny, SMB share access"]
        opens["fs_opens, fs_deferred_deletes<br/>keep an unlinked file's content until the last close"]
        grants["caching grants<br/>NFS delegations, SMB oplocks, file and directory leases"]
        nodes["nodes: heartbeats"]
        notify["LISTEN/NOTIFY<br/>ObjectEventBus fan-out"]
    end
    nc --> c1
    sc --> c2
    oc --> c3
    c1 -->|"LOCK, OPEN: conflict check and insert in one transaction"| locks
    c1 --> grants
    c2 -->|"LOCK, CREATE with share access, lease request"| shares
    c2 --> locks
    c2 --> grants
    c1 --> opens
    c2 --> opens
    c3 -->|"a write checks grants on the object"| grants
    c1 -.->|"renew leases with the heartbeat"| nodes
    c2 -.-> nodes
    notify -.->|"recall a delegation"| c1
    notify -.->|"break a lease"| c2
    c3 -.->|"publish: object changed"| notify
```

A controller that dies stops renewing. After `Files.LockLeaseSeconds` (90) plus the protocol grace period the janitor releases its
locks, opens, and grants, and clients that reconnect elsewhere reclaim them during the grace period. In Memory mode the same tables are
structures in process memory on the one controller.

A conflicting access waits for the recall or break, bounded by `Files.RecallTimeoutSeconds` (15), then the grant is revoked:

```mermaid
sequenceDiagram
    participant Z as S3 client
    participant C3 as Controller 3
    participant P as PostgreSQL
    participant C1 as Controller 1
    participant X as NFS client X
    Z->>C3: PUT build/out.log
    C3->>P: Grants on object 3002? X holds a write delegation through controller 1
    C3->>P: NOTIFY recall 3002
    P-->>C1: Recall 3002
    C1->>X: CB_RECALL
    X->>C1: Flush its cached writes, then DELEGRETURN
    C1->>P: Commit X's writes, delete the grant
    P-->>C3: Grant gone (or RecallTimeoutSeconds passed: revoke it)
    C3->>P: Commit the PUT under the object's lock
    C3-->>Z: 200
```

## The Warden path

Built by FP9 (NFS) and FP10 (SMB), with the tenant settings of F7 and F8. Every NFS operation and SMB command goes through the same three
steps as every other Warden protocol: who is it, may it do this, and which backend container is it.

```mermaid
flowchart TB
    subgraph in["Client connection to Warden"]
        nfsi["NFS: RPC-with-TLS client certificate,<br/>or RPCSEC_GSS ticket (krb5, krb5i, krb5p)"]
        smbi["SMB: NTLMv2 with access key and secret,<br/>NTLMv2 with an SMB password, or Kerberos"]
        sys["AUTH_SYS alone"]
    end
    refuse["Refused, audited"]
    subgraph id["1. Identity: AuthenticationService"]
        cert["Certificate thumbprint (SHA-256)<br/>to the credential it is registered to"]
        krb["Principal in the tenant's realm<br/>(keys from the tenant's keytab)<br/>to a user by the principal map"]
        ak["Access key to the credential;<br/>NT hash derived from its decrypted secret, never stored"]
        pw["tenant ID as domain, user e-mail<br/>to the user's encrypted NT hash"]
        gate["Tenant gate: protocol enabled, method allowed by the tenant<br/>and by files.allowedNfsMethods or files.allowedSmbMethods"]
        rc["RequestContext: tenant, principal, roles,<br/>POSIX uid and gid allocated per tenant"]
    end
    subgraph az["2. Authorization"]
        cls["ClassifyNfs or ClassifySmb:<br/>operation to OperationScope<br/>read, lookup, readdir: Read; write, create, setattr, truncate, lock: Write;<br/>remove, rename over: Delete; unmapped: denied"]
        rbac["RBAC evaluation on the container and path"]
        deny["NFS4ERR_ACCESS or STATUS_ACCESS_DENIED;<br/>AuthorizationDenied audit, protocol Nfs or Smb"]
    end
    subgraph map["3. Tenant mapping"]
        ns["Export or share name = tenant container name<br/>ContainerNamespaceService: shop to wx-..."]
        fh["NFS filehandle from object ID and backend container,<br/>signed with the shared fileHandleSecret"]
        owner["uid and gid on create are the caller's;<br/>mode bits enforced only with files.enforceModeBits"]
    end
    api["Controller filesystem API on REST 8000<br/>/v1.0/containers/wx-.../fs/...<br/>on the controller pinned to this connection"]
    sys --> refuse
    nfsi --> cert
    nfsi --> krb
    smbi --> ak
    smbi --> pw
    smbi --> krb
    cert --> gate
    krb --> gate
    ak --> gate
    pw --> gate
    gate -->|"not allowed"| refuse
    gate --> rc
    rc --> cls --> rbac
    rbac -->|"denied"| deny
    rbac -->|"allowed"| ns
    ns --> fh
    ns --> owner
    fh --> api
    owner --> api
```

One NFS `WRITE` through Warden, end to end:

```mermaid
sequenceDiagram
    participant C as NFS client (tenant acme)
    participant W as Warden replica
    participant WDB as Warden database
    participant N as Controller (pinned)
    participant P as PostgreSQL
    C->>W: TLS handshake with client certificate (port 2049)
    W->>WDB: Thumbprint to credential, tenant acme, NFS enabled, mutual TLS allowed
    C->>W: PUTFH (filehandle), WRITE offset 0, 64 KiB, UNSTABLE
    W->>W: Verify the filehandle signature, object 4182 in wx-acme-shop
    W->>W: ClassifyNfs(WRITE) = Write on Object, RBAC allows
    W->>N: PUT /v1.0/containers/wx-acme-shop/fs/objects/4182/data?offset=0&stable=false
    N-->>W: Committed false, verifier VN
    W-->>C: OK, UNSTABLE, verifier VN
    C->>W: COMMIT
    W->>N: POST .../fs/objects/4182/commit
    N->>P: Commit the piece list (as in the partial write above)
    N-->>W: Committed, verifier VN
    W-->>C: OK
```

A denied operation stops at Warden: the controller is never called, and the audit row names the tenant, the principal, the operation
(`NFS WRITE`, `SMB SET_INFO`), and the path.

## Open points the diagrams depend on

- **Host ports in `compose.memory.yaml` and `compose.single.yaml`.** FP18.1 names only `compose.yaml` and `compose.warden.yaml`. The
  other stacks move every port so stacks can run side by side, and 2049, 20048, and 445 can be bound only once per host. The diagrams
  write "host ports set by FP18".
- **Edge balancing in `compose.warden.yaml`.** The plan says Warden's NFS and SMB TCP endpoints use least connections. Warden terminates
  both protocols, so its embedded Switchboard has no endpoint for them; the endpoints that balance them are the edge's. The diagram
  follows the node-cluster rule at the edge (source-address hash for NFS, least connections for SMB), because the NFS client's controller
  pinning happens in Warden either way. FP18.2 should state which.
- **NFSv3 lock manager and rpcbind** (UX.md, Changes to the plan, item 9). NLM needs a port and most clients need rpcbind on 111. No
  diagram shows either until the plan decides.
- **Recall delivery to Warden** is drawn as WebSocket `FileGrantRecall` events, which DX.md marks Proposed pending FP5 and FP13.
