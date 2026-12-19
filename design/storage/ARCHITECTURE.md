# Target architecture for the storage backend

None of this is built. These are the target diagrams for
[`STORAGE_BACKEND_PLAN.md`](../../STORAGE_BACKEND_PLAN.md) (ST29.2 and ST29.3), drawn so that the UX and DX design passes
work from one picture. The product as it runs today is in [`docs/ARCHITECTURE.md`](../../docs/ARCHITECTURE.md), and each
part moves there when its code lands (ST29.4).

The diagrams follow the plan as it stands on 2026-12-19. Where [`REVIEW.md`](REVIEW.md) recommends something else, the
text below says so and gives the finding's number. Those recommendations have not been accepted yet.

Every deployment gets at least one **storage node**, the only thing that holds payload bytes. The PepperX server is
called a **controller** here. It serves the protocols, plans where bytes go, and runs repair, but keeps no payload
itself. With one controller and one storage node, the storage node can run inside the controller process. Otherwise
storage nodes are separate containers.

- [Deployment modes](#deployment-modes)
- [Flows](#flows)
- [Components](#components)

## Deployment modes

Telemetry is left out of these diagrams because its layout does not change, except that storage nodes also send OTLP
to the collector. Solid arrows are data traffic.

### Memory

`docker/compose.memory.yaml`, with the same services, ports, and volumes as today. The change is inside the controller:
string payloads move from the Memory driver into an in-process storage node with the Memory backend (D14), while
structured values stay in `MemoryStore`.

```mermaid
flowchart TB
    clients["Clients"]
    browser["Browser"]
    subgraph stack["compose.memory.yaml"]
        dash["dashboard :80"]
        subgraph ctl["Controller, Memory mode"]
            proto["Protocol handlers and data-type engine"]
            store["MemoryStore<br/>metadata and structured values"]
            drv["Distributed driver<br/>fixed topology, 1 copy"]
            sn["In-process storage node<br/>Memory backend, string payloads"]
            proto --> store
            proto --> drv
            drv -->|direct calls| sn
        end
    end
    clients -->|"8100 to 8104, 6381"| proto
    browser -->|3010| dash
    browser -->|8100| proto
```

### Durable, single node

`docker/compose.single.yaml`, a new file. One controller hosts its storage node in-process on a local volume, and
PostgreSQL holds the metadata. Protection is one copy, as with today's Disk driver, so losing the disk loses the
payloads. The plan does not give the file's published ports yet.

```mermaid
flowchart TB
    clients["Clients and browsers"]
    subgraph stack["compose.single.yaml"]
        dash["PepperX dashboard"]
        subgraph ctl["Controller, Durable mode"]
            proto["Protocol handlers and data-type engine"]
            drv["Distributed driver"]
            jobs["Background jobs"]
            sn["In-process storage node<br/>Disk backend"]
            proto --> drv
            drv -->|direct calls| sn
            jobs --> drv
        end
        pg[("PostgreSQL<br/>extents, shards, topology, policies, jobs")]
        vol[("Storage volume<br/>label file and shards")]
    end
    clients --> dash
    clients -->|"REST, S3, WebSockets, MCP, RESP"| proto
    proto --> pg
    drv --> pg
    jobs --> pg
    sn --> vol
```

### Durable, scale-out

`docker/compose.yaml` becomes three controllers and six storage nodes in three zones. The shared `extent-data` volume
is gone. Each storage node has volumes that nobody else mounts, and no route to PostgreSQL (D2). Every controller talks to
every storage node directly; the diagram draws one arrow per zone to stay readable.

```mermaid
flowchart TB
    clients["Clients and browsers"]
    subgraph stack["compose.yaml"]
        sb["Switchboard"]
        ui["PepperX dashboard, Switchboard UI"]
        subgraph tier["Controllers, stateless"]
            c1["controller 1"]
            c2["controller 2"]
            c3["controller 3"]
        end
        pg[("PostgreSQL<br/>extents, shards, topology, policies, jobs")]
        subgraph za["zone a"]
            s1["storage 1<br/>own volumes"]
            s2["storage 2<br/>own volumes"]
        end
        subgraph zb["zone b"]
            s3["storage 3<br/>own volumes"]
            s4["storage 4<br/>own volumes"]
        end
        subgraph zc["zone c"]
            s5["storage 5<br/>own volumes"]
            s6["storage 6<br/>own volumes"]
        end
    end
    clients -->|"same ports as today"| sb
    sb --> ui
    sb --> c1
    sb --> c2
    sb --> c3
    sb --> pg
    c1 --> pg
    c2 --> pg
    c3 --> pg
    tier -->|"HTTP 8010, HMAC signed"| za
    tier -->|"HTTP 8010, HMAC signed"| zb
    tier -->|"HTTP 8010, HMAC signed"| zc
```

The default policy is three copies on three hosts with a write quorum of two. It spreads by host, so copies may share a
zone. Surviving the loss of a whole zone takes a policy whose domain level is zone.

### Behind Warden

Warden speaks the PepperX protocols to controllers and never contacts a storage node, so its own layout stays as it is.
What sits behind it can be any of the three shapes.

```mermaid
flowchart TB
    clients["Clients and browsers"]
    subgraph front["Unchanged"]
        edge["Edge Switchboard"]
        w["Warden replicas"]
        wdb[("Warden database")]
    end
    subgraph shapeA["Scale-out"]
        c["Controllers"]
        pg[("PostgreSQL")]
        s["Storage nodes, own volumes"]
    end
    subgraph shapeB["Or Durable, single node"]
        c1["Controller with in-process<br/>storage node, Disk backend"]
        pg1[("PostgreSQL")]
        v1[("Storage volume")]
    end
    subgraph shapeC["Or Memory"]
        c2["Controller with in-process<br/>storage node, Memory backend"]
    end
    clients --> edge
    edge --> w
    w --> wdb
    w -->|"six PepperX ports"| c
    c --> pg
    c -->|"HTTP 8010"| s
    w -.->|"six PepperX ports"| c1
    c1 --> pg1
    c1 --> v1
    w -.->|"six PepperX ports"| c2
```

`docker/compose.warden.yaml` mounts the shared extent volume today, and the plan does not say which shape replaces it
(finding 27). Scale-out is the natural choice, since the stack already runs two nodes.

### The layout being retired

The shared-volume cluster stays in [`docs/ARCHITECTURE.md`](../../docs/ARCHITECTURE.md#durable) until ST23 removes it.
Existing deployments convert offline with the ST14 tool, with every controller stopped, so no diagram mixes the two.

## Flows

### Replicated write

```mermaid
sequenceDiagram
    participant C as Client
    participant K as Controller
    participant P as PostgreSQL
    participant A as Storage node A
    participant B as Storage node B
    participant D as Storage node C
    C->>K: PUT object
    K->>K: Choose three volumes from the cached topology
    K->>P: Insert the extent and three shard rows, all Pending
    par Same bytes to each, as they arrive
        K->>A: PUT shard 0
    and
        K->>B: PUT shard 1
    and
        K->>D: PUT shard 2
    end
    Note over A,D: Temp file, fsync, rename, fsync directory
    A-->>K: Stored, SHA-256
    B-->>K: Stored, SHA-256
    D--xK: No answer
    K->>P: One transaction: extent Active, shards 0 and 1 Durable, shard 2 Missing, repair queued
    P-->>K: Committed
    K-->>C: Success
```

When all three nodes answer, the commit marks three `Durable` shards and queues nothing. With fewer than two answers,
the client gets a 503 and the rows stay `Pending` until the janitor removes them with their files. Four findings bear
on this flow: the digests belong after the body (2), every commit path has to promote the shard rows (4), a lost shard
cannot be resent from a consumed stream (10), and node C's late answer needs a defined outcome (11).

### Erasure-coded write

The example is a 4+2 policy. Objects under 1 MiB in such a container are replicated with `m + 1` copies instead, and
follow the flow above.

```mermaid
sequenceDiagram
    participant C as Client
    participant K as Controller
    participant P as PostgreSQL
    participant S as Data nodes 0 to 3
    participant R as Parity nodes 4 and 5
    C->>K: PUT object
    K->>P: Insert the extent and six shard rows, all Pending
    loop Each stripe of 4 x 1 MiB
        C->>K: 4 MiB of payload
        K->>K: ParityKit computes two parity chunks
        K->>S: Chunk i to data node i
        K->>R: One parity chunk to each
    end
    Note over S,R: Finish body, fsync, rename, fsync directory
    S-->>K: Stored, SHA-256 per shard
    R-->>K: Stored, SHA-256 per shard
    K->>P: One transaction: extent Active, landed shards Durable
    P-->>K: Committed
    K-->>C: Success
```

The controller holds one stripe at a time, so memory does not grow with the object. The plan gives no minimum number of
landed shards for erasure coding. Finding 9 asks for at least five of the six here, because with four, the next
failure loses the object.

### Degraded read

```mermaid
flowchart TB
    start["Read a range"] --> row["PostgreSQL: current extent and its shards"]
    row --> kind{"Scheme"}
    kind -->|Replicated| pick["Pick a replica: healthy, same zone, fastest"]
    pick --> ok1{"Chunk CRCs good?"}
    ok1 -->|Yes| send["Stream to the client"]
    ok1 -->|"No, or no answer"| report1["Report the shard for repair"]
    report1 --> more{"Another replica?"}
    more -->|Yes| pick
    more -->|No| fail["503, the extent is unavailable"]
    kind -->|"Erasure coded"| data["Read the data chunks that hold the range"]
    data --> ok2{"All good?"}
    ok2 -->|Yes| send
    ok2 -->|"One or more bad or missing"| report2["Report the shards for repair"]
    report2 --> parity["For the affected stripes, read until k good chunks are in hand"]
    parity --> enough{"k good chunks?"}
    enough -->|Yes| decode["Decode the missing chunks"]
    decode --> send
    enough -->|No| fail
```

The plan does not name the last outcome. A 503 is finding 14's recommendation, since the current services would turn
some storage errors into "not found". Finding 13 adds a step before any report: a 404 may mean that repair moved the
shard, so the reader should reload the rows first.

### Repair after a storage node is lost

```mermaid
sequenceDiagram
    participant M as Monitor (any controller)
    participant P as PostgreSQL
    participant W as Repair worker (any controller)
    participant H as Healthy storage nodes
    participant T as New target
    M->>P: 15 s without a probe: Suspect, reads and writes avoid it
    M->>P: 60 s: Down, placement excludes it
    M->>P: 600 s more: Repairing, queue every extent with a shard on it
    loop Until the queue is empty, least redundancy first
        W->>P: Claim a job with SKIP LOCKED
        W->>P: Insert a Pending row, new generation, on the target
        W->>H: Read one replica, or k shards stripe by stripe
        W->>T: Write the shard, throttled
        T-->>W: Stored, SHA-256
        W->>P: One transaction: new row Durable, old row Superseded
    end
    Note over P,T: If the old node returns, its stale shards are deleted
```

The delay of ten minutes is there so that a reboot does not start a wave of copying. The race to watch is two workers on
one shard after a claim has expired (5). One controller with a broken network could also take the whole cluster `Down`
in this flow (17).

### From single node to scale-out

```mermaid
sequenceDiagram
    participant O as Operator
    participant K as Controller
    participant N as New storage container
    participant V as Existing volume
    participant E as Added storage nodes
    O->>K: Stop
    K->>V: In-process storage node closes the volume
    O->>N: Start pepperx-storage on the volume, same StorageNodeId
    N->>V: Read the label, scan shards into the inventory
    O->>K: Replace InProcessStorageNode with Seeds, start
    K->>N: Probe over HTTP 8010, upsert by StorageNodeId
    Note over K,N: Service is back, nothing was copied
    O->>E: Start more storage nodes, add them to Seeds
    O->>K: Raise the policy to three copies, request re-protection
    K->>N: Read existing shards
    K->>E: Write the added copies
    O->>K: Add controllers behind Switchboard
```

There is a short outage while the controller restarts. Existing data still has one copy until the re-protect job
finishes, and the storage pages should say so. The volume must never be open in two processes, which is why finding
16 asks for a lock on it.

## Components

| Component | Memory | Durable, single node | Durable, scale-out | How it scales |
|---|---|---|---|---|
| Controller | 1 | 1 | 1 or more (3 in compose) | Add controllers behind the load balancer. Memory mode never has more than one |
| Storage node, in-process | 1, Memory backend | 1, Disk backend (default) | Not allowed | Does not scale. Becomes a separate one without copying data |
| Storage node, separate | Not offered | 1, if preferred | 1 or more (6 in compose) | Add nodes or volumes, then rebalance. Capacity and bandwidth grow with them |
| PostgreSQL | None | 1 | 1 logical server | Up, or through the operator's own high availability. It stays a single point for availability |
| Switchboard | None | Not in the planned file | 1 in compose | More instances on one Switchboard database |
| Warden and its database | Optional | Optional | Optional | Add replicas on one server database |
| PepperX dashboard | 1 | 1 | 1 | Static files, no need to scale |
| Background jobs | In the controller, for what Memory mode needs | In the controller | In any controller, claimed through PostgreSQL | Add controllers, or keep some for jobs only with `RunBackgroundJobs` |
| Telemetry | Optional profile | In the planned file | Optional profile | Outside this plan |

Controllers add request capacity and storage nodes add bytes, so an operator can grow either without the other.
PostgreSQL serves both, and each write now adds a row per shard. ST20 measures what that costs.
