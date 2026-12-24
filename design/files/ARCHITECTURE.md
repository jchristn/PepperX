# File protocols: target architecture

Target block diagrams for every deployment mode the file protocols plan changes ([FILE_PROTOCOLS_PLAN.md](../../FILE_PROTOCOLS_PLAN.md),
FP24.2), drawn from the plan as merged (decisions F1 to F23), [MULTIPROTOCOL_STORAGE_LAYOUT.md](MULTIPROTOCOL_STORAGE_LAYOUT.md),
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
- [Open points the diagrams depend on](#open-points-the-diagrams-depend-on)

## What changes, in one table

| | Today | Target |
|---|---|---|
| Controller listeners | REST 8000, S3 8001, WebSockets 8002, MCP 8003 and 8004, RESP 6379 | The same, plus NFS 2049 (NFSv3, 4.0, 4.1, 4.2 on one port), MOUNT 20048 for NFSv3, and SMB 445 (2.0.2 to 3.1.1), each behind its own `Enabled` flag, off by default (F4, F5, F13) |
| Storage nodes | Port 8010, shards and system extents | Unchanged. NFS and SMB never run on a storage node |
| PostgreSQL | Metadata, structured values, shard locations, coordination | Also the entry tree (`entries`), file protocol state (`fs_locks`, `fs_share_reservations`, `fs_opens`, caching grants), exports, shares, and `key_renames`. `content_pieces` and `manifest_queue` already shipped with FP1 |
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

The Warden path itself (identity, authorization, tenant mapping) is drawn in FP24.3's section below.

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
