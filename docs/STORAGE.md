# PepperX storage

How PepperX keeps the bytes of your objects in Durable mode: where they are written, how many disks and machines may fail, what
PepperX repairs by itself, and what an operator does. Memory mode keeps everything in RAM and is described in
[MEMORY_MODE.md](MEMORY_MODE.md).

Two kinds of process are involved. A **controller** (`pepperx-server`) serves clients, decides where data goes, and
repairs it. A **storage node** (`pepperx-storage`) holds the bytes on its own disks. A small installation runs one controller with a
storage node inside its process. A larger one runs several of each, and either can be added without the other. PostgreSQL
holds the metadata, the members of structured values, and the record of where every piece of data is.

## Contents

- [Terms](#terms)
- [Architecture](#architecture)
- [How data is written, read, and deleted](#how-data-is-written-read-and-deleted)
- [Protection policies](#protection-policies)
- [Setting up](#setting-up)
- [From one node to separate storage nodes](#from-one-node-to-separate-storage-nodes)
- [Health](#health)
- [When something fails](#when-something-fails)
- [Operations](#operations)
- [Integrity checks](#integrity-checks)
- [Files without a database record](#files-without-a-database-record)
- [Sizing](#sizing)
- [Threat model](#threat-model)
- [Rotating the cluster key](#rotating-the-cluster-key)
- [Performance checks](#performance-checks)
- [Object content and manifests](#object-content-and-manifests)
- [Settings](#settings)
- [Converting data of earlier versions](#converting-data-of-earlier-versions)
- [See also](#see-also)

---

## Terms

| Term | Meaning |
|---|---|
| Controller | A `pepperx-server` process. The API and the `nodes` table call it a node, and its ID starts with `nod_` |
| Storage node | A `pepperx-storage` process, or the one inside a controller. Its ID starts with `stn_` |
| Volume | One directory of a storage node, normally one disk. Its ID starts with `vol_` |
| Extent | The immutable stored form of one object version, or of one snapshot of a structured value |
| Shard | One file on a volume: a complete copy of an extent, or one data or parity piece of it |
| Protection policy | How many copies, or which erasure coding, and what the shards may not share |
| Failure domain | The zone, rack, and host of a storage node |

---

## Architecture

```mermaid
flowchart TB
    clients["Clients: REST, S3, RESP, WebSockets, MCP"]
    lb["Load balancer"]
    subgraph tier["Controllers"]
        c1["controller 1"]
        c2["controller 2"]
    end
    pg[("PostgreSQL<br/>metadata, shard locations, policies, jobs")]
    subgraph za["zone a"]
        s1["storage node 1<br/>own disks"]
    end
    subgraph zb["zone b"]
        s2["storage node 2<br/>own disks"]
    end
    subgraph zc["zone c"]
        s3["storage node 3<br/>own disks"]
    end
    clients --> lb
    lb --> c1
    lb --> c2
    c1 --> pg
    c2 --> pg
    tier -->|"HTTP 8010, signed"| za
    tier -->|"HTTP 8010, signed"| zb
    tier -->|"HTTP 8010, signed"| zc
```

Controllers talk to every storage node directly. Storage nodes never talk to each other, to a controller, or to PostgreSQL: they
answer requests and look after their own disks. No volume is shared, so no network file system is needed.

| Shape | Controllers | Storage nodes | What survives |
|---|---|---|---|
| Durable, single node | 1 | 1, inside the controller | A restart. The default policy keeps one copy, so losing the disk loses the objects on it |
| Durable, scale-out | 1 or more | 1 or more separate ones, 3 for the default policy | With three copies, the loss of any storage node, and reads go on after the loss of two |
| [Memory](MEMORY_MODE.md) | 1 | None to run. The API shows the process as one Memory storage node | Nothing: a restart empties it |

`Storage.Distributed.Seeds` decides between the first two. While it is empty, the controller runs a storage node in its own
process. Once it names storage nodes, the controller uses those.

Other things that PepperX stores follow the same path as objects: the manifests from which a database can be rebuilt, backup exports, and the
uploaded parts of multipart uploads. They are protected by the default policy.

### On a volume

```text
/data/volume1/
  volume.json                                the label: which storage node and volume this is
  .lock                                      held by the one process that uses the volume
  shards/5b/ext_mz1k9x0b_R4tYw8NcJ2s.0.1.pxs extent, index, generation
  tmp/                                       writes in progress; emptied at every start
  journal/                                   small shards whose files are not flushed yet (Linux)
```

A shard file describes itself. It has the header of the object, a CRC32C for each chunk, and SHA-256 digests, so data can be checked and the
database can be rebuilt from the files alone.

---

## How data is written, read, and deleted

**A write** goes to several storage nodes at once, as the bytes arrive. The controller first records in PostgreSQL where the shards will be. Each
storage node writes a temporary file, moves it into place, flushes the file and its directory to disk (a [journal](#journal-for-small-shards) can take their place), and only then answers. When
enough shards are on disk (`MinWriteShards` of the policy), one database transaction makes the object visible, and the client
gets its answer. Shards that did not make it are added by repair afterwards. With too few, nothing becomes visible and the client gets
`503 StorageUnavailable`. The controller holds one stripe of an object in memory at a time, whatever its size.

**Placement** prefers volumes with more free space and never puts two shards of an extent into the same failure domain. A storage node that
failed to answer a moment ago is chosen last. When it has to be chosen all the same, because no other is left, writes hardly wait for it once enough shards are on disk.

**A read** of a replicated object takes one copy, from the storage node that has been answering fastest. If it does not
answer, or a checksum is wrong, the controller continues with another copy, in the middle of the stream if necessary, and
queues a repair of the bad one. With erasure coding it reads the data shards and calculates missing ones from parity.

**A delete** removes the object for every client when its transaction commits. The files follow a little later, after readers that may still
hold them are done. A storage node that is down at that time gets its deletes when it returns.

An object whose shards cannot be read now is a `503`, never a `404`, on every protocol. Over S3 that is `503 ServiceUnavailable`, which the AWS
SDKs retry.

### Journal for small shards

A flush takes longer than writing a small shard. On Linux 5.8 or later, with volumes on ext4, XFS, or Btrfs, a storage node therefore also writes every shard file of up to 128 KiB to a
journal on the same volume, and flushes the journal instead of the file. One flush answers for all shards that wait at that moment.

- **Nothing is confirmed earlier.** A storage node answers when the shard is on the disk, in the journal or in its own file.
- **After a crash or a power failure** the storage node writes every shard in the journal to its file again, before it serves anything. A clean stop leaves the journal empty.
- The journal is two files of 32 MiB. One is emptied only after the kernel has reported that the whole file system is on the disk, while the other one takes new shards. When both are full, files are
  flushed one by one.
- When a flush fails, nobody is told that the shard is stored, the volume becomes `ReadOnly`, and the journal stays as it is for the next start.
- It is created after 100 small shards, and only on a volume with more than 1.25 GiB free. Elsewhere, for example on macOS, Windows, NFS, or overlay file systems, every file is flushed.

`SmallWriteJournal` switches it off (`PEPPERX_STORAGE_NODE_SMALL_WRITE_JOURNAL`, or `PEPPERX_STORAGE_SMALL_WRITE_JOURNAL` for the storage node inside a single controller). Copy a volume only while its storage
node is stopped, and copy all of it, with `journal/`.

---

## Protection policies

A policy belongs to a container, or is the default for every container that has none of its own. One policy always exists, `pol_default`, named
`default`. PepperX creates it at the first start: with one copy if the controller runs its own storage node, and with three copies if it has
separate ones.

| | Replication, 3 copies | Erasure coding 4+2 |
|---|---|---|
| Disk space for 1 TB of objects | 3 TB | 1.5 TB |
| Storage nodes needed, in different failure domains | 3 | 6 |
| May be lost before data is | 2 | 2 |
| Must be on disk before a write succeeds, by default | 2 | 5 |
| Read with everything healthy | One storage node | Up to 4 storage nodes |
| Read with one lost | Another copy | Calculated from the others |
| Suits | Small or busy objects | Large objects that are read less often |

With erasure coding, an object smaller than `SmallObjectReplicationBelowBytes` (1 MiB) is kept as copies, one more than there are parity shards. Coding
it would save almost nothing and cost several requests for each read.

`FailureDomainLevel` says what the shards of an extent may not share. `Host`, the default, survives the loss of machines but may put all copies into one
zone. `Zone` survives the loss of a zone and needs as many zones as the policy has shards.

### Choosing

- With one or two storage nodes, only policies with at most that many copies can be satisfied. Two copies need both storage
  nodes for every write, because `MinWriteShards` is then 2.
- Three copies on three or more hosts suit most installations. Writes go on while one storage node is away.
- For erasure coding, have more storage nodes than `DataShards + ParityShards`. Repair needs a place for the lost shard, and a write
  needs `DataShards + 1` of them at least. With one parity shard that is all of them, so writes to exactly
  `DataShards + 1` storage nodes stop as soon as one is down.

### Creating and assigning

```bash
curl -X POST 'http://127.0.0.1:8000/v1.0/admin/storage/policies' -H 'Content-Type: application/json' \
  -d '{"Name":"archive","Scheme":"ErasureCoding","DataShards":4,"ParityShards":2}'

curl -X PUT 'http://127.0.0.1:8000/v1.0/containers/reports/protection' -H 'Content-Type: application/json' \
  -d '{"PolicyId":"pol_mz1kb03e_Jx6Vd9MqC1s","Reprotect":true}'
```

A policy that the storage nodes cannot satisfy is refused, with the numbers:

```json
{
  "Error": "PolicyUnsatisfiable",
  "Message": "Policy 'archive' needs 6 hosts, but only 3 are healthy and active. Add 3 storage nodes on other hosts, or choose a policy that needs at most 3.",
  "StatusCode": 409,
  "Context": { "PolicyName": "archive", "FailureDomainLevel": "Host", "RequiredDomains": 6, "AvailableDomains": 3 }
}
```

A changed policy applies to new writes at once. Stored objects stay as they were written until something rewrites them, which is what `Reprotect` is for:
it starts a job that rewrites every extent that does not match. Objects remain readable meanwhile. `OutdatedExtentCount` of the policy
counts what is left. [REST_API.md](REST_API.md#protection-policies) has every field and its range.

Behind PepperX.Warden, system administrators create the policies and publish them to all tenants or to some. A tenant then chooses among
those for its own containers. `Volatile` and `Reprotect` stay with system administrators. See
[Protection of a tenant's containers](WARDEN.md#protection-of-a-tenants-containers) and the
[routes for publishing](WARDEN_REST_API.md#protection-policies).

### Storage nodes that use RAM

A separate storage node may keep its shards in memory (`Backend` `Memory`), which loses them at every restart. PepperX never puts
data of a container there unless the container is marked `Volatile`. A policy that could only be met with such storage nodes can be created, but
not made the default, and a container gets it only together with `Volatile`; otherwise the answer is `PolicyUnsatisfiable`. When you take the mark away, a job moves what was in RAM to disks.

```bash
curl -X PUT 'http://127.0.0.1:8000/v1.0/containers/scratch/protection' -H 'Content-Type: application/json' -d '{"PolicyId":"pol_mz1kb03e_Jx6Vd9MqC1s","Volatile":true}'
```

The request replaces the whole protection of the container. Without `PolicyId` it returns to the default policy.

---

## Setting up

Both shapes have a ready compose file: [`docker/compose.single.yaml`](../docker/compose.single.yaml) for one controller, and
[`docker/compose.yaml`](../docker/compose.yaml) for three controllers and six storage nodes. The commands below show what such a file has to contain.

### One node

A controller needs its database settings and a disk, nothing else. It keeps its shards in `./data/storage`, which is
`/app/data/storage` in the container image. `PEPPERX_STORAGE_VOLUMES` names other directories, with commas between them. Give it one directory
per disk: PepperX does not know that two directories share one.

```bash
docker network create pepperx
docker run -d --name controller --network pepperx -p 127.0.0.1:8000:8000 \
  -v pepperx-storage:/app/data/storage \
  -e PEPPERX_DB_HOSTNAME=postgres -e PEPPERX_DB_PASSWORD="$DB_PASSWORD" \
  jchristn77/pepperx-server
```

Only one controller can run this way on a database. A second one does not start and asks for separate storage nodes.

### Separate storage nodes

Every storage node and every controller has the same cluster key. Each storage node gets its own disks and says where it is:

```bash
KEY=$(openssl rand -hex 32)      # once; the same value everywhere

# On each storage host
docker run -d --name storage-1 --network pepperx -v storage-1:/data/volume1 \
  -e PEPPERX_STORAGE_NODE_CLUSTER_KEY="$KEY" \
  -e PEPPERX_STORAGE_NODE_ZONE=a \
  -e PEPPERX_STORAGE_NODE_HOST=host-a1 \
  jchristn77/pepperx-storage

# On each controller
docker run -d --name controller-1 --network pepperx -p 127.0.0.1:8000:8000 \
  -e PEPPERX_DB_HOSTNAME=postgres -e PEPPERX_DB_PASSWORD="$DB_PASSWORD" \
  -e PEPPERX_STORAGE_SEEDS=storage-1,storage-2,storage-3 \
  -e PEPPERX_STORAGE_CLUSTER_KEY="$KEY" \
  jchristn77/pepperx-server

curl 'http://127.0.0.1:8000/v1.0/admin/storage/health'
```

Set `PEPPERX_STORAGE_NODE_HOST` to the name of the physical machine. In a container, the default is the name of the container, and then two
storage nodes on one machine look like two hosts and may get both copies of an object. The storage node warns at startup when the
variable is missing in a container.

A seed is `host`, `host:port`, or a URL with `http` or `https`. The default port is 8010. A name that resolves to several addresses adds each
of them. Seeds are read again with every probe, so a storage node that gets a new address is found again by its name.

### Volumes and their labels

At its first start a storage node writes a label, `volume.json`, to each volume. The identity of the storage node is in the labels,
so it keeps its ID when it moves to another machine with its disks. A lock file stops two processes from using one volume.

If a storage node with several volumes finds one of them empty, it does not start, because the disk may just not be mounted. Mount
it, or, if you replaced the disk, set `Initialize` to `true` for that path in the settings file. The new disk becomes a new volume, and the
shards of the old one are rebuilt elsewhere. Set it back to `false` afterwards.

A storage node with one volume cannot notice that. If its disk is not mounted, it starts as a new and empty storage node, and the old one
goes `Down`. Mount the disk so that the configured path does not exist without it, for example by using a subdirectory of the mount
point. A controller with its own storage node is safer here: it compares with the database and refuses to start.

---

## From one node to separate storage nodes

A single node becomes a cluster without copying its data. The storage node inside the controller turns into a separate process on the same
volume, and keeps its ID and its shards. Clients are cut off only between steps 1 and 3.

1. **Stop the controller.** Its storage node lets go of the volume.
2. **Start `pepperx-storage` on that volume**, and more storage nodes on other machines, all with the same new cluster key:

   ```bash
   docker stop controller
   docker run -d --name storage-1 --network pepperx -v pepperx-storage:/data/volume1 \
     -e PEPPERX_STORAGE_NODE_CLUSTER_KEY="$KEY" -e PEPPERX_STORAGE_NODE_HOST=host-a1 \
     jchristn77/pepperx-storage
   ```

   Its log shows the ID that the controller had, and the shards that were there:

   ```text
   [StorageNode] stn_mz1k4c2a_Qh7Tn2LxV9d started with 1 volume(s): vol_mz1k4c7m_Wb3Kp8RtZ5f at /data/volume1
   [StorageNode] inventory of 260533 shard(s) built in 412 ms
   ```

3. **Start the controller with `PEPPERX_STORAGE_SEEDS` and `PEPPERX_STORAGE_CLUSTER_KEY`.** Everything stored before is readable at once. Forgetting the
   seeds does no harm: the volume is in use or the database knows about the separate storage nodes, and the controller refuses to start.
4. **Raise the default policy.** It still keeps one copy, because PepperX does not change a policy by itself:

   ```bash
   curl -X PUT 'http://127.0.0.1:8000/v1.0/admin/storage/policies/pol_default' -H 'Content-Type: application/json' \
     -d '{"Copies":3,"Reprotect":true}'
   ```

   `Reprotect` adds the missing copies of existing objects. Until that job is done they still have one copy. `MinWriteShards` moves to 2.
5. **Add controllers** with the same database, seeds, and key, behind a [load balancer](HIGH_AVAILABILITY.md).

The volume must be readable and writable for the user of the storage image, which runs unprivileged as the server image does. If you bind-mount a host directory
instead of using a named volume, change its owner first.

---

## Health

```bash
curl 'http://127.0.0.1:8000/v1.0/admin/storage/health'
```

`Status` and `Summary` answer whether your data is safe. The summary is a sentence to act on, such as:

```text
All data is readable. 36 extents can lose no more shards. 1 of 4 storage nodes is down, and 38 extents are missing a shard.
Repair starts at 2026-12-19T15:14:05Z.
```

One controller counts for the cluster, as a `StorageHealth` job, and the others read its answer. It is kept for
`Storage.Distributed.StorageNodeHealthIntervalSeconds`, or longer on a large cluster, where counting is expensive; `ComputedUtc` says how
old it is.

| `Status` | Meaning | What to do |
|---|---|---|
| `Healthy` | Every extent has all the shards that its policy asks for | Nothing |
| `Degraded` | Something is missing, and all data can still lose another shard | Bring the storage node back, or let repair run |
| `AtRisk` | Some extents can lose no more shards | Postpone restarts and maintenance until repair is done |
| `Unavailable` | Some extents cannot be read | Bring storage nodes back now. See `Extents.Lost` below |

Data kept as one copy by policy counts as healthy, since that is what the policy asks for. `Extents.SingleCopy` counts it, and the summary says that
losing its disk loses it.

**Unavailable or lost.** `Extents.Unavailable` counts what cannot be read now. `Extents.Lost` and `LostBytes` are the part of it that no storage
node can bring back: too few shards are left once retired storage nodes and volumes are left out. Restore those objects from a
copy. The rest is readable again when its storage nodes return.

**Capacity.** `GET /v1.0/admin/stats` and the `pepperx_storage_capacity_*` metrics show what clients can store: raw space divided
by the overhead of the default policy. Nine terabytes of disks with three copies show as three. `Capacity` in the storage health has the same figures, as `Usable...`, and the space of the disks, as `Raw...`.
Both count the active volumes of active storage nodes, without failed ones. The room on a volume that takes no new shards at the moment is not free. A container
with another policy uses its own share of the raw space, so the usable number is exact only while the default policy rules.

[TELEMETRY.md](TELEMETRY.md#distributed-storage-controllers) lists the metrics, the Grafana dashboards, and the alerts that the
bundled stack has for storage.

In the dashboard, **Storage** shows the same: one sentence on whether the data is safe, what repair is doing, the space left, and where the data lives. Its
other tabs are for volumes, policies, jobs, and rebalancing. **Cluster** lists the controllers and storage nodes and is the place to drain or retire one.
What can be done there can also be done with the API calls below, and the other way round.

---

## When something fails

Every controller asks every storage node for its status every 5 seconds. A storage node that has not answered for 15 seconds is `Suspect`: nothing new is
written to it, and the storage health counts its shards as unreadable. After 60 seconds it is `Down`. More than half of the controllers must agree, so one controller with a network problem cannot take the cluster
apart.

Ten minutes after that (`RepairDelaySeconds`), its shards are rebuilt on other storage nodes. The delay exists so that a reboot or an
upgrade does not copy terabytes. If the storage node returns earlier, it is compared with the database, and only what it missed is written. If it returns later, the shards that were rebuilt
meanwhile are deleted from it.

| What fails | What clients notice | What PepperX does | What you do |
|---|---|---|---|
| One storage node, three copies | Reads and writes go on. Requests that were waiting for it take longer | Rebuilds its shards after the delay | Bring it back, or [retire](#retire-a-storage-node-that-is-lost) it |
| Two of three storage nodes, three copies | Reads go on. Writes get `503` | Waits, see below | Bring one back |
| One volume of several | Nothing | Marks it `Failed` at the next check, logs why, and rebuilds its shards at once, without the delay. The other volumes go on, and the volume is used again when the disk is back | [Replace the disk](#replace-a-disk) |
| A volume that gives errors | Nothing | Uses it read-only after a failed write. Drains it after `VolumeErrorLimit` (10) errors | Replace the disk |
| A full volume | Nothing while others have room. Then `503` for writes | Writes elsewhere. `ReservedBytes` (1 GiB) always stays free | Add storage nodes or volumes |
| A damaged shard | Nothing. The read goes on with another shard | Writes a good copy | Watch the volume for more errors |
| The disk of a single node | Its objects are gone | Nothing: there was one copy | Restore from a copy of the volume |
| A controller | Nothing behind a load balancer | Another controller takes over its jobs | Restart it |
| PostgreSQL | All requests fail until it is back. Storage nodes keep their files | Reconnects | Run PostgreSQL with its own high availability |

**Automatic repair pauses while more than half of the storage nodes are down.** Then the network or the power is the likelier cause than dead
machines, and copying everything to the rest would fill their disks. The log and `Repair.PausedReason` say so:

```text
2 of 3 storage nodes are down. Repair continues when at least half of them answer, or the lost ones are retired.
```

Repair itself is limited to `RepairBytesPerSecond` (100 MiB/s) for each controller, starts with the extents that have the fewest spare shards, and tries again until
it succeeds. Any controller does the work. `RunBackgroundJobs` `false` excludes a controller from it, but at least one has to have it on.

`Repair.BlockedReason` in the storage health says when repair cannot go on by itself: `PolicyUnsatisfiable` (too few failure domains are left),
`InsufficientStorage`, or `SourceUnavailable` (too few good shards are readable now). Repair keeps trying, with longer and longer pauses: at most 5 minutes for
`PolicyUnsatisfiable` and an hour for the others. A new storage node therefore gets its shards soon after it joins. If you cannot add one, choose a policy
that the remaining storage nodes can satisfy, or lower the one in use, with `Reprotect`. That takes over the extents that repair was stuck on.

**Which objects cannot be read?** The health counts them, and this lists them with their containers and keys:

```bash
curl 'http://127.0.0.1:8000/v1.0/admin/storage/unreadable?maxResults=100'
curl 'http://127.0.0.1:8000/v1.0/admin/storage/unreadable?isLost=true'
```

Those with `IsLost` `false` can be read again when the storage that holds them returns. The others cannot, because too few of their shards are left on storage nodes and
volumes that are not retired. Restore them from a copy, or delete them. Their repair ends as `Failed` with `ExtentLost`, and the health stays
`Unavailable` until they are replaced or deleted. A controller that still has such an object in its read cache goes on serving it, so copy it from there
while you can.

---

## Operations

The commands below ask one controller, which may be any of them. Work that takes time answers `202` with a job. Read the job until its `State` is
`Completed`:

```bash
curl 'http://127.0.0.1:8000/v1.0/admin/storage/jobs/job_mz1k9x0b_R4tYw8NcJ2s'
```

### Add a storage node or a volume

Start the storage node with the cluster key. If its name is not covered by a seed yet, add it to `Seeds`. Seeds can change on a
running controller, but **a settings change over the API reaches only the controller that received it**, so send it to each one, and change the
environment or the settings file too if those set the value:

```bash
curl -X PUT 'http://127.0.0.1:8000/v1.0/admin/settings' -H 'Content-Type: application/json' \
  -d '{"DistributedSeeds":["storage-1","storage-2","storage-3","storage-4"]}'
```

To add a disk to a storage node, add its path to `Volumes` and restart the storage node.

New objects go to the emptier volumes more often. Existing ones stay where they are until you rebalance.

### Rebalance

A plan works out which shards to move and moves nothing. Look at the fill levels before and after, then execute it:

```bash
curl -X POST 'http://127.0.0.1:8000/v1.0/admin/storage/rebalance/plans'
curl 'http://127.0.0.1:8000/v1.0/admin/storage/rebalance/plans/rbp_mz1kc5ta_Gm2Xs6FvE8h'
curl -X POST 'http://127.0.0.1:8000/v1.0/admin/storage/rebalance/plans/rbp_mz1kc5ta_Gm2Xs6FvE8h/execute'
```

A running plan can be paused, resumed, and cancelled. It gives way to repairs, drains, and re-protection.

### Restart or upgrade storage nodes

Restart one at a time, and wait until it is `Healthy` again before the next. A restart that is shorter than `RepairDelaySeconds` copies nothing except
what was written meanwhile. If the health is `AtRisk`, wait for repair first. Controllers and storage nodes need not have the same version: their
[protocol](STORAGE_NODE_API.md#protocol-versions) may differ by one minor version.

### Take a storage node or a disk out of use

Drain it, wait for the job, then retire it. Draining moves its shards to others first, so the data is never short of a copy:

```bash
curl -X POST 'http://127.0.0.1:8000/v1.0/admin/storage/nodes/stn_mz1k4c2a_Qh7Tn2LxV9d/drain'
curl 'http://127.0.0.1:8000/v1.0/admin/storage/jobs/job_mz1k9x0b_R4tYw8NcJ2s'
curl -X POST 'http://127.0.0.1:8000/v1.0/admin/storage/nodes/stn_mz1k4c2a_Qh7Tn2LxV9d/retire'
```

**A drain can show `Progress` 100 and still be `Running` for up to about a minute.** Every shard is in its new place by then, and the old files are deleted last,
because a reader may still hold them. Stop the process only when the storage node is `Drained` or, after the last command, `Retired`.

A drain that would leave too few failure domains for a policy in use is refused with `409 PolicyUnsatisfiable`: with three copies on three storage nodes, none of
them can be drained. Add one first. `undrain` takes it back into use. The same three actions exist for a single
volume, under `/v1.0/admin/storage/volumes/{id}`.

### Retire a storage node that is lost

A machine that will not come back can be retired while it is `Down`. If all its shards have been rebuilt, the call succeeds. Otherwise it tells you what you would give up:

```json
{
  "Error": "DataLossConfirmationRequired",
  "Message": "Storage node 'stn_mz1k4c2a_Qh7Tn2LxV9d' holds 38 shard(s) that are not rebuilt elsewhere, and 0 extent(s) would be lost. Bring it back or wait for repair, or repeat with ?confirmDataLoss=true to give them up.",
  "StatusCode": 409,
  "Context": { "UnrebuiltShards": 38, "LostExtents": 0, "LostBytes": 0 }
}
```

`LostExtents` is the number that matters. At 0, every object can still be read and rebuilt from other shards, and retiring with `?confirmDataLoss=true` only starts the repair
earlier. Above 0, those objects have no other complete set of shards. Retiring is for good: the ID is never accepted again. To use the machine
again, empty its volumes, and it joins as a new storage node.

### Replace a disk

1. Stop the storage node, replace the disk, and mount the new one at the same path.
2. Set `Initialize` to `true` for that path in the settings file of the storage node, and start it. The path becomes a new volume. The old
   one is `Failed`, and its shards are rebuilt at once.
3. Set `Initialize` back to `false`.
4. When repair is done, retire the old volume:

   ```bash
   curl 'http://127.0.0.1:8000/v1.0/admin/storage/volumes?health=Failed'
   curl -X POST 'http://127.0.0.1:8000/v1.0/admin/storage/volumes/vol_mz1k4c7m_Wb3Kp8RtZ5f/retire'
   ```

To take a disk out without a new one, drain the volume, retire it, remove its path from `Volumes`, and restart the storage node. With the path still
in `Volumes` and no disk there, the storage node does not start.

If the disk still works well enough to be read, drain the volume first. For a storage node with one volume, replacing the disk makes a
new storage node: skip steps 2 and 3, and retire the old storage node instead of the volume.

### Back up and rebuild

Copies protect against broken disks, not against deleted or overwritten objects. [Backups](BACKUPS.md) and [versions](VERSIONING.md) do that, and they live on the same
storage nodes as the objects. For the loss of everything, dump PostgreSQL as well and copy the volumes to another place.

If the database is lost, PepperX rebuilds it from the shards. See
[OPERATIONS.md](OPERATIONS.md#rebuild-metadata-from-storage).

---

## Integrity checks

Disks sometimes return wrong bytes without an error. Every storage node therefore reads each of its volumes completely once in a week
(`Scrub.IntervalHours`, 168), at 50 MiB/s at most for each volume (`Scrub.BytesPerSecond`), and checks every checksum. Reads check the
bytes that they return as well.

A storage node does this by itself. There is no job to start or to schedule, and it does not appear among the storage jobs. What it finds is in its
status, from where controllers record it and queue a repair from a good shard. The health shows `Scrub.OldestCompletedUtc`, which is absent
until every volume has been read once, and `Scrub.UnresolvedFindings`.

At 50 MiB/s a volume with 8 TB of shards takes about two days. Raise the limit if a volume needs longer than the interval.

---

## Files without a database record

After a crash, or when an older copy of the database is restored, a storage node can hold shards that no database row names. **PepperX never
deletes such a file by itself.** In the second case they may be the only copies of your newest objects. It counts them in the storage health
(`OrphanShards`, `OrphanBytes`) and lists them once they are older than a day:

```bash
curl 'http://127.0.0.1:8000/v1.0/admin/storage/orphans?maxResults=10'
```

If you have restored the database, run a repair of the metadata first. It brings the objects back that the files belong to:

```bash
curl -X POST 'http://127.0.0.1:8000/v1.0/admin/rehydrate' -H 'Content-Type: application/json' -d '{"Mode":"Repair"}'
```

What is left then can be purged. Without `Confirm` the answer says how many files and bytes it would delete. With it, they are gone for good:

```bash
curl -X POST 'http://127.0.0.1:8000/v1.0/admin/storage/orphans/purge' -H 'Content-Type: application/json' \
  -d '{"OlderThanHours":48,"Confirm":true}'
```

---

## Sizing

**Disks.** Multiply the size of your objects by the overhead of their policy: 3 for three copies, 1.5 for 4+2, 1 for a single copy. Add the
noncurrent versions you keep and the objects that only backups still hold. Leave room for a repair: after the loss of one of `n` storage nodes,
the others have to take its shards, so keep more than `1/n` of the space free. A cluster of exactly as many storage nodes as the policy has
shards has nowhere to rebuild a lost one and waits until it returns, so one more is worth its price.

**Small objects** cost more than their bytes. A shard file has about 1 KB of header and checksums beside the data, more with much metadata, and each
shard is a row in PostgreSQL. A million objects with three copies are three million files and rows.

**Storage nodes.** Each write waits for a flush to disk, so use SSDs with power-loss protection if latency matters. The network of a controller carries a write once for each
copy. Use one volume per disk and no RAID underneath: PepperX replaces a lost disk by itself and spreads its work over all others.

**Repair time** follows from `RepairBytesPerSecond`. Three controllers at 100 MiB/s each rebuild a lost terabyte in about an hour, if disks and
network allow it. Raise it if losing a second disk in that time worries you, and lower it if repair slows your clients down.

**Memory.** A controller needs a few stripes for each request under way, independent of the size of objects. A storage node keeps a list of its
shards in memory and is otherwise small.

---

## Threat model

What protects what, and what nothing protects.

| Attacker or accident | Protection | What remains |
|---|---|---|
| Somebody on the storage network without the key | Every request needs an HMAC-SHA256 signature with the cluster key. Without one, only the liveness route answers | They can read the traffic, unless it uses TLS |
| Somebody who records requests | Dates, nonces, and the ID of the storage node are signed. Old requests expire after 5 minutes, and a write or delete cannot be repeated | A recorded read can be repeated until it expires |
| Somebody who changes traffic | With TLS, nothing can be changed. The method, path, query, and JSON bodies are signed in any case | Without TLS, the bytes of a shard on its way are not protected against a deliberate change. Checksums find accidents only |
| Somebody who has the cluster key | Nothing. The key allows every operation on every shard | Keep the key out of images and logs, and [rotate](#rotating-the-cluster-key) it |
| Somebody with access to a disk | PepperX does not encrypt shards | Use encrypted disks or file systems. Wipe or destroy disks that you replace |
| Somebody who reaches a controller | **A controller has no authentication.** Its ports allow everything, including the storage routes above and `GET /v1.0/admin/settings/raw`, which shows the cluster key | Keep controllers on a private network, behind your application or [PepperX.Warden](WARDEN.md) |
| A failing disk or bit rot | Checksums on every read and in the weekly check, then repair | With one copy there is nothing to repair from |
| An operator's mistake | Retiring with data on it, and purging files, must be confirmed | A confirmed action cannot be undone |

Three rules follow. Only controllers may reach port 8010: put storage nodes on a network of their own and do not publish the port. Use a key from `openssl rand -hex 32`, and a
different one for each cluster. Synchronize the clocks of all machines, because requests with a date more than 5 minutes off are refused.

### TLS between controllers and storage nodes

Give each storage node a certificate in a PFX file, and write the seeds as `https` URLs. The certificate must be valid for the host
name in the seed. With a private certificate authority, name its PEM file on the controllers:

| Process | Setting | Variable |
|---|---|---|
| Storage node | `Rest.Ssl` `true` | `PEPPERX_STORAGE_NODE_SSL` |
| Storage node | `Rest.PfxCertificateFile`, `Rest.PfxCertificatePassword` | `PEPPERX_STORAGE_NODE_PFX_CERTIFICATE_FILE`, `PEPPERX_STORAGE_NODE_PFX_CERTIFICATE_PASSWORD` |
| Controller | `Storage.Distributed.Seeds`, such as `https://storage-1:8010` | `PEPPERX_STORAGE_SEEDS` |
| Controller | `Storage.Distributed.CaCertificateFile` | `PEPPERX_STORAGE_CA_CERTIFICATE_FILE` |

Certificates are not checked for revocation. The health check of the storage image uses plain HTTP, so replace it when you turn TLS on.

---

## Rotating the cluster key

A controller signs with one key. A storage node accepts two, `ClusterKey` and `PreviousClusterKey`, so the key can be changed
without a failed request. Storage nodes go first.

1. Make a key with `openssl rand -hex 32`.
2. On each storage node, set `PEPPERX_STORAGE_NODE_CLUSTER_KEY` to the new key and `PEPPERX_STORAGE_NODE_PREVIOUS_CLUSTER_KEY` to the old one. Restart
   them one at a time, and wait until each is `Healthy`.
3. On each controller, set `PEPPERX_STORAGE_CLUSTER_KEY` to the new key and restart it, one at a time.
4. Check that every storage node is asked with the new key only. `Previous` means that a controller still uses the old one:

   ```bash
   curl 'http://127.0.0.1:8000/v1.0/admin/storage/nodes'      # "ClusterKeyMatch": "Current" on each
   ```

5. Remove `PEPPERX_STORAGE_NODE_PREVIOUS_CLUSTER_KEY` and restart the storage nodes again, one at a time.

A controller with a wrong key does not stop. It logs the refusal, treats the storage nodes as unavailable, and shows why in their `LastError`:

```text
The signature does not match. Check that Storage.Distributed.ClusterKey on the controller equals Auth.ClusterKey here.
```

If a key has leaked, do the same without waiting between the steps, and look in the logs of the storage nodes for requests that you cannot explain.

---

## Performance checks

Before the storage backend was built, its plan set targets. A short check (`bench/storage-check`, 70 seconds in all, run twice) compared them with the code. It
ran on one Mac with one SSD, with all storage nodes and PostgreSQL on that disk. The numbers show how the drivers compare on that machine. They do not predict what your
hardware does.

| Target | Result | Verdict |
|---|---|---|
| 1 MiB writes with copies are as fast as the old driver on a shared NFS volume | There was no NFS volume to test with | Not measured |
| The slowest 1% of 1 KiB writes, with three copies, take at most 1.5 times as long as with the old driver on a local SSD | 231 to 270 ms against 44 to 47 ms | **Missed.** The three storage nodes shared one disk, where their flushes wait for each other. Separate machines were not tested |
| Erasure coding 4+2 encodes at 2 GB/s or more on one core | 14.8 and 16.8 GiB/s | Met |
| With one storage node down, the slowest 1% of reads take at most 1.2 times as long | 4.4 to 5.0 ms against 4.5 to 4.8 ms, with one of four stopped | Met |
| Repair reaches at least 80% of its limit | 20.1 and 20.2 MiB/s at a limit of 20 | Met |
| A 10 GiB upload needs less than 64 MiB more memory in the controller | 1 MiB of managed memory more, during 1 GiB | Met for 1 GiB. The check did not write 10 GiB |
| A single node is within 5% of the old driver | 1 MiB writes 9% and 40% faster, 1 KiB writes 3% and 7% faster. The slowest 1% vary too much between runs to say. Reads from the page cache 17 to 19% slower (21 against 26 GiB/s) | **Missed for reads**, because each chunk's checksum is now verified. Writes met it |
| Memory mode is within 2% of before | Memory mode keeps its own store and did not change | Nothing to compare |

In one of the two runs a single 1 KiB write took about 30 seconds and then succeeded. That was a fault in the controller: a write whose last copies landed at the same moment could wait for
`WriteTimeoutMs`. It is corrected. The check was run a third time after that, with the same verdicts (1 KiB writes 251 ms against 56 ms).

**Small writes since then.** The table is from macOS, where a flush empties the cache of the whole drive. One such flush now answers for all writes that wait, and on Linux
small shards go through a [journal](#journal-for-small-shards). Runs of 3 seconds, twice each, on the same Mac, with everything on one disk; Linux in a container on ext4. The runs differ by up to 40%:

| 1 KiB writes | Before | Now |
|---|---|---|
| Linux, 3 copies, 8 at a time | 2,490 to 2,600 per second, slowest 1% 5.7 to 6.5 ms | 3,775 to 4,390 per second, 4.5 to 6.8 ms |
| Linux, 3 copies, 32 at a time | 2,420 to 2,904 per second, 16 to 41 ms | 3,756 to 5,287 per second, 12 to 33 ms |
| Linux, single node, 32 at a time | 7,053 to 7,549 per second, 9 to 11 ms | 7,186 to 12,371 per second, 7 to 22 ms |
| macOS, 3 copies, 8 at a time | 92 to 98 per second, 175 to 244 ms | 212 to 291 per second, 61 to 277 ms |
| macOS, 3 copies, 32 at a time | 81 to 99 per second, 604 to 1,086 ms | 325 to 465 per second, 119 to 184 ms |

The target for the slowest 1% of small writes is still missed on Linux: the old driver, with one copy, needed 2.8 ms in one run and 9.3 ms in the other.

---

## Object content and manifests

An object's content takes one of three forms. Every object written by a whole-object write (REST, S3, RESP) is one extent, exactly as
in 0.6.0. A range write or a resize (the file protocols' writes) makes a **piece list**: the object's bytes are ranges of immutable data
extents (state `Piece`), and ranges no piece covers read as zeros. Content up to `Files.InlineMaxBytes`, where the writer allows it, is
**inline** in the object's row; no protocol asks for that in this version, so new content is in extents. Reads through every protocol return the same bytes whatever the form. A data extent is held by every
version whose piece list names it (and by snapshots of them); the database refuses to remove an extent something references, and the
`extent-cleanup` schedule reclaims a data extent once nothing does. Content that a write replaced also stays while the manifest record
of the new content is queued (see below), so a rebuild finds one of the two. This includes a file that was replaced by
renaming another file over it ([how it works](MULTIPROTOCOL_STORAGE_LAYOUT.md#85-manifest-records-and-a-rebuild)).

A database row is not enough to rebuild a piece list or inline content from the storage nodes, so every change to either, and every
attribute change, queues a **manifest record** in the same transaction. Each controller writes queued records to the storage nodes in
segments (system extents of kind `ObjectManifest`, kept under the container's protection policy), at most
`Storage.StructuredSnapshotDelaySeconds` after the change. A write is answered before that, unless its writer asks to wait for the
record, as every write of inline content would. That record is written after the database commit, which is safe: it is queued in the commit's own transaction, so it is already as durable
as the row, and a record written before the commit could describe a version whose commit then failed. The wait covers a record another
controller is writing, up to `Storage.Distributed.WriteTimeoutMs`. If the record cannot be written in that time the write is still
committed and readable, and the answer is `503 StorageUnavailable` with `"Committed": true`, the object ID, and the change counter in
the error's `Context`: the record is written in the background, and a client must not repeat a write that is not idempotent. After
`Files.ManifestCheckpointEvery` segments a container gets a checkpoint segment with its whole state, and earlier segments are deleted. A
rebuild (`POST /v1.0/admin/rehydrate`) reads the segments after the extent headers and restores piece lists, inline content, attribute
changes, and object IDs; for each object the newer of the record and the header (by change counter) wins. The report counts
`ManifestSegmentsRead`, `ManifestVersionsRestored`, `ManifestRenamesApplied`, `HardLinksRestored`, and `ObjectIdsRepaired`, and for
[container snapshots](SNAPSHOTS.md#rebuilding-from-storage) `SnapshotsRestored`, `SnapshotObjectsMissing`, and `SnapshotObjectsAdded`. A `Repair` over a live database also reads the records
still waiting in the queue, which are newer than every segment, so a delete that is committed but not yet in a segment is not undone.

Renames are recorded too. Whenever a current file row takes another key in its container (a namespace rename or move, a RESP
`RENAME`, or a [rename job](#folder-renames-and-rename-jobs) rewriting the keys under a moved folder), the database queues a manifest
record of kind `Rename` with the object ID, the version row, and its new key, one per object and transaction. A rebuild gives each
object the key of its last rename record (found by the version row, after object IDs are made unique, and only while that row is still
the object's current one) and counts it in `ManifestRenamesApplied`; an object whose last recorded key another object already holds keeps its
key, and the report lists it under `Drift`. A `Verify` pass changes nothing and lists the renames it would apply.

**Hard links.** Whenever the names of a file that has, or had, more than one change (a link, a removed name, a rename of one name, a
[rename job](#folder-renames-and-rename-jobs) that moves one with its folder), the database queues a manifest record of kind `Links`
with every name of the file, and a checkpoint has one for each such file. A rebuild gives a file it restores exactly the names of its
last `Links` record and counts the names it adds to the first in `HardLinksRestored`. A name that another object holds stays with that
object and is listed under `Drift`. A file the database already has keeps the names the database gives it: names the manifests have
beyond those are listed under `Drift`, and nothing changes. For that reason, if a `Rebuild` into an empty database is interrupted,
start it again with an empty database.

**What older manifests restore.** Extent headers, and manifests written before migration 43 (0.7.0), name one key of an object. A
rebuild from them brings a hard-linked file back under one name; the file is listed under `Drift` when a record says that it had more.
Migration 43 queues a `Links` record for every hard-linked file there is, so the names are in the segments
`Storage.StructuredSnapshotDelaySeconds` after the upgrade at the latest. An object that takes another key is also in every later
checkpoint with that key; before migration 43 a checkpoint could drop the rename of a file stored whole, and a rebuild then restored it
under its old key. A rename recorded before migration 43 of a value that a backup restore had put back in place does not name the file
the value shares, so a rebuild gives that value its old key until it is renamed again or its attributes change.

Inline and multi-piece content is written only once every live controller and storage node runs a version that reads it (see the
upgrade note in the changelog); until then such a write is `409 ClusterUpgradeRequired`.

### File data path

The file protocols (NFS and SMB, from FP4 and FP8) read and write byte ranges of an object named by its object ID, through one file
data service per controller. A read maps the range to pieces; holes read as zeros. A write's bytes become one new data extent, cut into
pieces at multiples of the container's piece size (each with its CRC-32C), and a commit replaces the object's piece list, size, times,
and change counter in one transaction. Untouched ranges keep pointing at the extents they were in, so a 4 KiB write into a 5 GiB file
writes 4 KiB.

**Write-back buffer.** An unstable write (NFS `UNSTABLE`, SMB without write-through) waits in the controller's write-back buffer, keyed
by object ID and offset; overlapping buffered writes replace each other in memory. The buffer is flushed for an object on NFS `COMMIT`,
a `FILE_SYNC` or `DATA_SYNC` write, SMB `FLUSH`, write-through, or close (each waits for the commit before it answers), and on its own
when its oldest dirty byte is older than `Files.WriteBackMaxAgeMs` or the buffer is over `Files.WriteBackMaxBytes` (a write then first
flushes the objects with the oldest dirty bytes, which slows writers until the buffer drains; when it cannot, the write is refused
with `503 WriteBufferFull`, counted by `pepperx.files.writes_refused`). Every flush is one commit, so a write
becomes visible to S3, REST, and RESP at the latest at a commit or close, and earlier when age or pressure flushes it. A read on the
controller that holds buffered writes sees them; every other controller and every object protocol sees committed content only.

**What a crash can lose.** Committed data is in the database and on the storage nodes before `COMMIT`, `FLUSH`, or close answers. A
controller crash loses its buffered writes: an NFS client sees a new write verifier and resends them, as NFS is designed to do; an SMB
client does not resend, so up to `Files.WriteBackMaxAgeMs` of acknowledged SMB writes without write-through can be lost, as with Windows
Server's cache (F22). The file data service can commit every write before answering (`WriteThroughAlways`); SMB has a
[setting for it on each share](SMB.md#durability).

**Size and holes.** Setting a smaller size drops the pieces past it and trims the last one (buffered writes past it are dropped
too); a larger size adds a hole that reads as zeros, never old bytes. PepperX does not reserve storage ahead of
writes, so a later write can still fail for lack of space. Clients cannot punch a hole into existing data or ask where the holes are:
NFSv4.2 `DEALLOCATE`, `ALLOCATE`, and `SEEK` are answered `NFS4ERR_NOTSUPP`, and SMB `FSCTL_SET_ZERO_DATA` is refused. The file data
service has these operations, but no protocol calls them yet.

**Compaction.** Small range writes leave an object with many small pieces. Each controller's compactor queues an object when a
range commit leaves it as a piece list, waits until nothing has written it for `Files.WriteBackMaxAgeMs`, then rewrites each window of
the piece size that has more pieces than runs of data and whose pieces average under 1 MiB: it reads the window's bytes, writes them
as new pieces of one new data extent (holes stay holes), and commits the new piece list. The commit keeps the version, entity tag,
digests, times, attributes, and content; only the change counter moves, so manifest records of the object never tie. It applies only
while the row it read is still current, so a concurrent write always wins and the object is queued again. A reader that opened the old
piece list keeps reading it; its extents are reclaimed with the old row like any replaced version. Rewrites are paced to
`Files.CompactionMaxBytesPerSecond` per controller (64 MiB at most per commit); 0 turns compaction off. Each compaction is a
`Compaction` job. The queue is in memory, so the hourly `compaction-scan` schedule finds files whose controller stopped before it
compacted them.

**RESP and S3 on piece lists.** RESP `APPEND` and `SETRANGE` on a string larger than `Files.InlineMaxBytes` write only the new
bytes, as a range commit: the rest of the value keeps its pieces. They take the data-type engine's path (which rewrites the value)
inside `MULTI` and scripts, for keys with an expiry or a metadata object, for small strings, and while an older node cannot read piece
lists. In Durable mode an S3 multipart part is written once, as a data extent with a CRC-32C per piece, and completion commits the
parts' pieces in order as the object's piece list, keeping the S3 multipart entity tag; nothing is copied. When the object gets a
full-object checksum over its bytes (the node's default checksum, or a `FULL_OBJECT` checksum type), completion reads the parts once to
compute it. A part copied with `UploadPartCopy`, a part uploaded before 0.7.0, and every part in Memory mode is a staged blob, and an
upload with any such part is assembled by copying, as before.

**Server-side copy.** SMB copychunk within a container commits pieces that name the source
range's data extents (an object stored as one extent is referenced as one piece); holes in the source range stay holes, and nothing is
copied except an inline source's few bytes. Both objects' buffered writes are committed first. NFSv4.2 `COPY` and `CLONE` are answered
`NFS4ERR_NOTSUPP`, and the Linux client then copies by reading and writing. S3 `CopyObject` within a bucket does the same when no checksum has to be computed
over the copied bytes and the source has an MD5: the copy keeps the source's MD5 and SHA-256, so its ETag is what a byte copy would
report. A referenced extent stays until no version of any object names it. Container clones (F23) remain full copies.

**Versions and write sessions.** In a versioned container one save adds one version (F16), not one per flush. A write session
starts with an object's first commit on a controller; its later commits replace the version the first one made (the replaced row is
reclaimed like any replaced version). It ends when the last NFSv4 open or SMB handle on the object closes (close commits first), or,
with no handle open (NFSv3), after `Files.WriteBackMaxAgeMs` without a write or commit. A commit by another writer in between ends
the session's claim on that version, so the next commit adds a new one. Compaction never adds a version. In a container without
versions every commit replaces the object, as always.

**Costs.** Sequential small writes that reach the buffer unstable are coalesced and written once: 1 GiB in 4 KiB writes with
`COMMIT` at the end or every 1 MiB writes 1 GiB of extents and compaction finds nothing to do. A client that makes every 4 KiB write
`FILE_SYNC` (or SMB write-through) commits one 4 KiB piece per write, and compaction later rewrites those bytes once, so it writes
about twice its bytes. Each commit also rewrites the object's whole piece list in the database, so many small commits to one large
object cost more per commit as its piece list grows, until compaction merges it.

**Write verifier.** Each controller has its own write verifier, 8 bytes derived from its node ID and its boot instance ID (made once
per process start). Every write and commit answer carries it. It stays the same while the controller runs and changes when it
restarts, so an NFS client that sees a new verifier resends the writes it has not seen committed.

**Two controllers, one object.** Their buffers are independent. Commits of one object serialize on its key lock, and each lays its
ranges over the piece list committed before it, so where two controllers wrote the same range the later commit wins and no
acknowledged byte of either is lost elsewhere.

### Files settings

| Setting | Default | Range | Live | Variable |
|---|---|---|:---:|---|
| `Files.PieceBytes` | 4194304 | 1048576 to 67108864; a container's `PieceBytes` overrides it | yes | `PEPPERX_FILES_PIECE_BYTES` |
| `Files.InlineMaxBytes` | 4096 | 0 to 65536 | yes | `PEPPERX_FILES_INLINE_MAX_BYTES` |
| `Files.ManifestCheckpointEvery` | 64 | 1 to 4096 segments | yes | `PEPPERX_FILES_MANIFEST_CHECKPOINT_EVERY` |
| `Files.DefaultFileMode` | 420 (0644) | 0 to 4095 | yes | `PEPPERX_FILES_DEFAULT_FILE_MODE` |
| `Files.DefaultDirectoryMode` | 493 (0755) | 0 to 4095 | yes | `PEPPERX_FILES_DEFAULT_DIRECTORY_MODE` |
| `Files.DefaultUid`, `Files.DefaultGid` | 0 | 0 to 4294967294 | yes | `PEPPERX_FILES_DEFAULT_UID`, `PEPPERX_FILES_DEFAULT_GID` |
| `Files.FeatureCheckIntervalSeconds` | 30 | 1 to 3600 | yes | `PEPPERX_FILES_FEATURE_CHECK_INTERVAL_SECONDS` |
| `Files.EntryCacheEntries` | 100000 | 0 to 10000000 (0 turns the per-node entry cache off) | yes | `PEPPERX_FILES_ENTRY_CACHE_ENTRIES` |
| `Files.WriteBackMaxBytes` | 268435456 (256 MiB) | 16777216 to 17179869184 | yes | `PEPPERX_FILES_WRITE_BACK_MAX_BYTES` |
| `Files.WriteBackMaxAgeMs` | 5000 | 100 to 60000 | yes | `PEPPERX_FILES_WRITE_BACK_MAX_AGE_MS` |
| `Files.CompactionMaxBytesPerSecond` | 67108864 (64 MiB/s) | 0 (off) to 4294967296 | yes | `PEPPERX_FILES_COMPACTION_MAX_BYTES_PER_SECOND` |
| `Files.LockLeaseSeconds` | 90 | 15 to 600 | yes, for instances registered after the change | `PEPPERX_FILES_LOCK_LEASE_SECONDS` |
| `Files.RecallTimeoutSeconds` | 15 | 1 to 90; how long a change waits for a client to give up its SMB oplock or lease, or its NFS delegation, before it is revoked ([SMB.md](SMB.md#what-breaks-a-clients-cache), [NFS.md](NFS.md#delegations)) | yes; between SMB clients when the SMB server starts again | `PEPPERX_FILES_RECALL_TIMEOUT_SECONDS` |
| `Files.DeferredDeleteIntervalSeconds` | 10 | 1 to 3600; how long a `DeferredDelete` job waits before it looks at a still-open object again | yes, at the job's next look | `PEPPERX_FILES_DEFERRED_DELETE_INTERVAL_SECONDS` |
| `Files.DeferredDeleteBatchSize` | 100 | 1 to 10000 objects per batch of an on-demand reaper pass | yes | `PEPPERX_FILES_DEFERRED_DELETE_BATCH_SIZE` |
| `Files.DeferredDeleteWorkers` | 1 | 0 to 16 `DeferredDelete` job workers on this controller (0 runs none here) | no, restart | `PEPPERX_FILES_DEFERRED_DELETE_WORKERS` |
| `Nfs.GracePeriodSeconds` | 90 | 15 to 600 | yes | `PEPPERX_NFS_GRACE_PERIOD_SECONDS` |
| `Files.MaxLinkCount` | 65000 | 2 to 4294967294 names (hard links) per file; one more is `409 TooManyLinks`, also for links made at the same moment | yes | `PEPPERX_FILES_MAX_LINK_COUNT` |
| `Files.MaxSymlinkDepth` | 40 | 1 to 255 links one path may pass through | yes | `PEPPERX_FILES_MAX_SYMLINK_DEPTH` |
| `Files.RenameBatchKeys` | 1000 | 10 to 100000 names per batch of a folder rename job | yes | `PEPPERX_FILES_RENAME_BATCH_KEYS` |
| `Files.RenameWorkers` | 2 | 0 to 16 rename jobs run at once on this controller (0 runs none here) | no, restart | `PEPPERX_FILES_RENAME_WORKERS` |

`PUT /v1.0/admin/settings` takes them without the dot: `FilesPieceBytes`, `FilesDefaultFileMode`. The two modes are decimal numbers here and in
the settings file (420 is octal 0644), while a file's own `Mode` is an octal string (`"0644"`).

The job framework's own settings (`Jobs.LeaseSeconds`, `Jobs.MaxAttempts`, the backoff, the retention, and the scheduler) are in
[JOBS.md](JOBS.md#settings).

### File protocol state

The state NFS and SMB clients build up on a controller (byte-range locks, opens and their share reservations, NFS client records, NFS
delegations, SMB oplocks and file and directory leases, SMB delete-pending flags) is kept for the whole cluster. In Durable mode it is in
PostgreSQL (`fs_state_instances`, `fs_clients`, `fs_opens`, `fs_share_reservations`, `fs_locks`, `fs_lock_owners`, `fs_caching_grants`,
`fs_smb_files`, `fs_break_requests`, `fs_grace`, `fs_reclaims`), so a client that moves to another controller, or two clients on two
controllers, see the same locks and share modes. Every row names the object it is about (container and object ID), the controller that
wrote it, and the protocol server instance that owns it. In Memory mode the state is in process memory and goes with the process.

Each controller holds a lease for its protocol server instances and renews it every third of `Files.LockLeaseSeconds`. When a
controller stops renewing (it died, or lost the database):

- **SMB**: its opens, locks, oplocks, and leases stop counting as soon as its lease lapses, and the `cluster-cleanup` schedule removes them. A controller
  whose lease lapsed is fenced: it must register again, with no state, before it can record anything.
- **NFS**: its state is held, still conflicting, until the next `cluster-cleanup` pass. That pass turns it into reclaim records and starts
  a grace period of `Nfs.GracePeriodSeconds`, during which the clients that held it may reclaim it through any controller, and
  conflicting I/O from other clients is refused. When the grace period ends a later pass ends it and the records go. A dead controller's
  NFS state is therefore released after the lock lease plus the grace period (plus at most one `Cluster.JanitorIntervalSeconds`).

An NFS client whose own lease ends stops conflicting at once, and `cluster-cleanup` removes its state.

### Unlink while open

Removing the last name of a file that a client holds open (NFS `REMOVE` or a rename over it, SMB delete-on-close, or an S3, REST,
WebSocket, or MCP delete of the key) removes the name at once on every protocol: the key no longer reads, lists, or matches a search,
RESP `EXISTS`, `GET`, `SCAN`, `KEYS`, and `RANDOMKEY` do not see it, and the name can be created again at once as a new object. The
content stays, keyed by the object ID, so reads and writes through the open handle keep working. It is freed when the last handle
closes, or when the controller that holds the handle stops renewing its lease (`Files.LockLeaseSeconds`).

- **Where it is kept.** In Durable mode the object's version row moves to the `Unlinked` state (no key-based reader selects it) and a
  row in `fs_deferred_deletes` (migration 30) records the object ID, container, last name, size, and time. Any `fs_opens` row for the
  object, of any protocol, holds it. Deleting a container frees its unlinked objects whatever handles remain. In Memory mode the object
  is held in process memory, counts against the memory limit, and any open file over NFS or SMB, or handle of the filesystem API, holds it.
- **Freeing.** A close frees its object at once when it was the last handle. Otherwise each unlinked object is a `DeferredDelete`
  job ([JOBS.md](JOBS.md)), created with it and scoped to its container and object ID. A worker on any controller
  (`Files.DeferredDeleteWorkers` per controller) frees it as soon as no live handle holds it, and otherwise looks again every
  `Files.DeferredDeleteIntervalSeconds`. The job completes when the object is freed, whatever frees it: the last close, the job, or the
  container's delete. Each controller's `files.handle-lease` liveness loop renews its handle lease every third of the lock lease and
  removes the handles of controllers whose lease lapsed. Freed content goes through the ordinary delete path: its extents are
  reclaimed and its shards released as for any delete.
- **Versioned containers** do not defer: a delete is the ordinary versioned delete (a delete marker, the content kept as a noncurrent
  version), so the content stays reachable by version ID, and the open handle's object ID no longer reads or writes (`ObjectNotFound`).
- **Not deferred.** RESP `DEL`, `UNLINK`, `FLUSHDB`, and key expiry remove the key the way they always did, open or not.
- **Telemetry.** `pepperx.files.deferred_deletes` (objects unlinked while open), `pepperx.files.deferred_freed` and
  `pepperx.files.deferred_freed_bytes` (tagged `pepperx.reason` `close`, `reaper`, or `container`; `reaper` is a `DeferredDelete`
  job or an on-demand pass), the gauge `pepperx.files.deferred_pending` (unlinked objects not yet freed, cluster-wide, as of the last
  handle lease renewal), and the job metrics of the `DeferredDelete` kind.

### Folder renames and rename jobs

Renaming a folder is quick however much is under it. The folder's entry moves in the rename's transaction, and from the moment that
transaction commits every protocol sees the new names: the old path is gone, the new one lists everything, and nothing in between is
visible. The moved object's own rows (a file, a link, a structured value, or an explicit folder's key) take their new key in the same
transaction. What stays behind is bookkeeping. Each object row also stores its full key (`extents.object_key`), and the keys of
everything under the folder still carry the old prefix. A rename of a folder with children therefore records a **rename job** in the
same transaction, and the job rewrites those stored keys in the background. A rename job is a `Rename` job of the
[job framework](JOBS.md): a row of `storage_jobs` with the folder's object ID as its purpose key, its prefixes in its payload, and its
cursor in `cursor_key`.

Every controller runs `Files.RenameWorkers` workers (default 2). A worker claims the oldest due job with a lease of
`Jobs.LeaseSeconds` (default 30), then walks the names under the folder in byte order relative to the folder,
`Files.RenameBatchKeys` names at a time (default 1000). Each batch is one transaction that checks the claim's lease epoch, rewrites the
stored keys of those names, their versions, and their delete markers, commits the job's cursor, and renews the lease. A controller
that restarts takes its jobs back at once; one that stops for good stops renewing, and after the lease any controller takes the job
over from the last committed batch under a new epoch, so a job always finishes and a stale worker's late batch changes nothing. A
folder that moves again while its job is open restarts that job with its newest prefixes (`Moves` counts the moves). A batch that
fails is tried again after the framework's backoff; after `Jobs.MaxAttempts` failures in a row (default 10) the job is `Failed`, keeps
its cursor, and waits for `POST /v1.0/admin/jobs/{id}/retry`. A rename job cannot be cancelled. A completed job stays listed for
`Jobs.RetentionHours` (default 168).

Readers do not wait for jobs, and most of them never notice one. Point operations (GET, HEAD, PUT, DELETE, attribute changes, and
namespace operations on every protocol) resolve a name through the entry tree and never read a stored key, so a rename job costs them
nothing. Readers that select rows by stored key range are the exception: listings that do not walk the tree, version listings, `KEYS`
and `RANDOMKEY`, search index refreshes, and backups. (`SCAN` walks entries, so it needs nothing.) Each of them first brings the range
up to date. When the container has
no open move this costs one probe of an empty index. When an old or new prefix of an open job meets the range, the reader runs that
container's open jobs itself, 5000 names a batch, until they are done, and then reads. A listing that arrives right after a rename of a
large folder can therefore take as long as the rewrite. Snapshot capture, expiry sweeps, and time series label queries do not wait:
while a container has an open job they map each stored key through the entry tree to the name it has now.

The container's old prefixes are kept in `fs_rename_prefixes` until none of its jobs is open (a `Failed` job counts as open), so a
stored key under an old prefix is recognized as possibly stale for exactly as long as it can be. Memory mode renames synchronously and
has no jobs.

`GET /v1.0/admin/jobs?kind=Rename` lists rename jobs, `GET /v1.0/admin/jobs/summary` gives the counts and the lag of every kind, and
the node dashboard's Jobs page shows both ([JOBS.md](JOBS.md), [REST_API.md](REST_API.md#jobs)). The job metrics tagged
`pepperx_kind="Rename"` cover rename jobs: `pepperx_jobs_pending` (open jobs), `pepperx_jobs_failed` (waiting for a retry),
`pepperx_jobs_lag` (how far stored keys lag behind names), `pepperx_jobs_units` (names visited), and `pepperx_jobs_steps` by outcome
(`busy` is a batch that met a folder being changed and runs again shortly; `lost` is a job another controller holds now). A lag that
grows while no batch completes means no controller runs workers (`Files.RenameWorkers` 0 everywhere) or every batch fails; the job's
`Error` says why.

## Settings

Controllers read `Storage.Distributed` from `pepperx.json`, and the variables override the file. Variables with a number must have a valid one: a bad value stops the process. The
column "Live" says whether [`PUT /v1.0/admin/settings`](REST_API.md#put-v10adminsettings) changes the value without a restart.

| Setting | Default | Range | Live | Variable |
|---|---|---|:---:|---|
| `Seeds` | empty | Names, `host:port`, or URLs | Between two lists that are not empty | `PEPPERX_STORAGE_SEEDS` |
| `ClusterKey` | empty | 32 to 512 printable ASCII characters without spaces. Required with seeds | no | `PEPPERX_STORAGE_CLUSTER_KEY` |
| `CaCertificateFile` | none | A PEM file, trusted in addition to the system's | no | `PEPPERX_STORAGE_CA_CERTIFICATE_FILE` |
| `WriteTimeoutMs` | 30000 | 1000 to 600000 | yes | `PEPPERX_STORAGE_WRITE_TIMEOUT_MS` |
| `HedgeAfterMs` | 0, off | 0 to 10000 | yes | `PEPPERX_STORAGE_HEDGE_AFTER_MS` |
| `StorageNodeHealthIntervalSeconds` | 5 | 1 to 60 | yes | `PEPPERX_STORAGE_HEALTH_INTERVAL_SECONDS` |
| `StorageNodeSuspectAfterSeconds` | 15 | 5 to 600 | yes | `PEPPERX_STORAGE_SUSPECT_AFTER_SECONDS` |
| `StorageNodeDownAfterSeconds` | 60 | 10 to 3600, more than the one above | yes | `PEPPERX_STORAGE_DOWN_AFTER_SECONDS` |
| `RepairDelaySeconds` | 600 | 0 to 86400 | yes | `PEPPERX_STORAGE_REPAIR_DELAY_SECONDS` |
| `RepairConcurrency` | 4 | 1 to 256 | yes | `PEPPERX_STORAGE_REPAIR_CONCURRENCY` |
| `RepairBytesPerSecond` | 104857600 | 1048576 to 10737418240 | yes | `PEPPERX_STORAGE_REPAIR_BYTES_PER_SECOND` |
| `OrphanGraceSeconds` | 86400 | 3600 to 2592000 | yes | `PEPPERX_STORAGE_ORPHAN_GRACE_SECONDS` |
| `RebalanceTolerancePercent` | 10 | 1 to 50 | yes | `PEPPERX_STORAGE_REBALANCE_TOLERANCE_PERCENT` |
| `VolumeErrorLimit` | 10 | 1 to 10000 | yes | `PEPPERX_STORAGE_VOLUME_ERROR_LIMIT` |
| `RunBackgroundJobs` | `true` | | yes | `PEPPERX_STORAGE_RUN_BACKGROUND_JOBS` |
| `InProcessStorageNode.StorageNodeId` | from the label | | no | `PEPPERX_STORAGE_IN_PROCESS_STORAGE_NODE_ID` |
| `InProcessStorageNode.Volumes` | `./data/storage` | 1 to 64 | no | `PEPPERX_STORAGE_VOLUMES` (paths) |
| `InProcessStorageNode.Volumes[].Initialize` | `false` | [See above](#volumes-and-their-labels) | no | `PEPPERX_STORAGE_INITIALIZE_VOLUMES` (paths) |
| `InProcessStorageNode.Scrub.IntervalHours`, `.BytesPerSecond` | 168, 52428800 | 1 to 8760, 1048576 to 10737418240 | yes | none |
| `InProcessStorageNode.SmallWriteJournal` | `true` | [Journal for small shards](#journal-for-small-shards) | no | `PEPPERX_STORAGE_SMALL_WRITE_JOURNAL` |

**Each controller has its own copy of these settings.** To change all of them at once, send the change with
[`?scope=cluster`](REST_API.md#for-every-controller-scopecluster): the database keeps the value, and every controller uses it, also after a restart. Without it, a change reaches the
controller that answers and no other. `GET /v1.0/admin/cluster` shows what each controller uses, in `Controller.StorageSettings`. The detection and repair settings should
be the same everywhere, because the controllers decide together.

`HedgeAfterMs` helps when one slow storage node delays reads of copies: if the first has not answered after that many milliseconds, a second is asked as well, and the faster one wins.
It costs extra requests, so it is off.

A storage node reads `pepperx-storage.json`, or the file that `PEPPERX_STORAGE_NODE_SETTINGS_FILE` names, and writes one with defaults if there is none. Change the
file or the variables and restart it. The interval and the speed of scrubbing can also be set for all storage nodes from a controller, with `?scope=cluster`, `DistributedScrubIntervalHours`, and
`DistributedScrubBytesPerSecond`: they apply at once, and a storage node that starts again gets them again.

| Setting | Default | Range | Variable, after `PEPPERX_STORAGE_NODE_` |
|---|---|---|---|
| `StorageNodeId` | from the label | | `ID` |
| `Rest.Hostname`, `Rest.Port` | `*`, 8010 | | `HOSTNAME`, `PORT` |
| `Rest.Ssl`, `.PfxCertificateFile`, `.PfxCertificatePassword` | `false` | | `SSL`, `PFX_CERTIFICATE_FILE`, `PFX_CERTIFICATE_PASSWORD` |
| `Rest.MaxConcurrentRequests` | 256 | 1 to 65536 | `MAX_CONCURRENT_REQUESTS` |
| `Auth.ClusterKey`, `Auth.PreviousClusterKey` | none; the first is required | 32 to 512 characters | `CLUSTER_KEY`, `PREVIOUS_CLUSTER_KEY` |
| `Auth.ClockSkewSeconds` | 300 | 30 to 3600 | `CLOCK_SKEW_SECONDS` |
| `FailureDomain.Zone`, `.Rack`, `.Host` | `default`, `default`, the host name | 1 to 64 characters | `ZONE`, `RACK`, `HOST` |
| `Backend` | `Disk` | `Disk`, `Memory` | `BACKEND` |
| `Volumes[].Path` | `./data/storage`; `/data/volume1` in the image | 1 to 64 | `VOLUMES` (paths) |
| `Volumes[].ReservedBytes` | 1073741824 | 0 to 1099511627776 | `RESERVED_BYTES` (for all) |
| `Volumes[].Initialize` | `false` | | `INITIALIZE_VOLUMES` (paths) |
| `Memory.MaxMemoryBytes` | 0: 75% of the memory that the process may use | 0, or 16777216 to 1099511627776 | `MEMORY_MAX_BYTES` |
| `Scrub.IntervalHours` | 168 | 1 to 8760 | `SCRUB_INTERVAL_HOURS` |
| `Scrub.BytesPerSecond` | 52428800 | 1048576 to 10737418240 | `SCRUB_BYTES_PER_SECOND` |
| `SmallWriteJournal` | `true` | [Journal for small shards](#journal-for-small-shards) | `SMALL_WRITE_JOURNAL` |
| `Telemetry.Enabled`, `.OtlpEndpoint`, `.OtlpProtocol` | `false`, `http://127.0.0.1:4317`, `grpc` | | `TELEMETRY_ENABLED`, `TELEMETRY_OTLP_ENDPOINT`, `TELEMETRY_OTLP_PROTOCOL` |

The process ends with code 2 when its settings or volumes cannot be used, and 1 after another fatal error. It prints the reason after
`PepperX storage node cannot start:`.

---

## Converting data of earlier versions

Up to 0.4.0, Durable controllers shared one directory of `.pxe` files, the `Disk` driver. This version does not read that directory. A command converts the files while all controllers are
stopped, and the old files stay until you delete them. [OPERATIONS.md](OPERATIONS.md#converting-the-storage-of-040-or-earlier) has the steps.

---

## See also

- [REST_API.md](REST_API.md#storage): every storage route of a controller
- [MULTIPROTOCOL_STORAGE_LAYOUT.md](MULTIPROTOCOL_STORAGE_LAYOUT.md): what each protocol's writes and reads do to rows and files, step by step
- [STORAGE_NODE_API.md](STORAGE_NODE_API.md): the internal API of a storage node
- [HIGH_AVAILABILITY.md](HIGH_AVAILABILITY.md): controllers behind a load balancer
- [TELEMETRY.md](TELEMETRY.md): metrics, dashboards, and alerts
- [BACKUPS.md](BACKUPS.md): backups and restores
