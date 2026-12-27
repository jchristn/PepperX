# PepperX Snapshots and Clones

A **snapshot** is a read-only view of one container at one instant. It holds every object the container had at that
instant, every noncurrent version, and every delete marker, and it can be read in place over every protocol, rolled back
to, restored from key by key, or copied into a new container. In Durable mode taking one copies no payloads: a snapshot
holds the container's own files by reference, so it costs metadata and the space of whatever later changes.

A **clone** is a new, writable container that starts as a copy of a snapshot, or of a container as it is now. A clone is
an independent full copy: it shares no file with its source, so writing to, deleting, or rebuilding either one never
affects the other.

Snapshots and clones came in PepperX 0.6.0 and work in Durable and Memory mode, with the differences described in
[Memory mode](#memory-mode). This document covers PepperX v0.7.0, which is alpha software. The design is in
[`archive/SNAPSHOTS_AND_CLONES_PLAN.md`](../archive/SNAPSHOTS_AND_CLONES_PLAN.md); the routes are in
[`REST_API.md`](REST_API.md#snapshots-and-clones).

---

## Contents

- [When to use a snapshot, a backup, or versioning](#when-to-use-a-snapshot-a-backup-or-versioning)
- [A walk-through](#a-walk-through)
- [The model](#the-model)
- [Consistency: the capture fence](#consistency-the-capture-fence)
- [Costs and space](#costs-and-space)
- [Reading a snapshot](#reading-a-snapshot)
- [Rollback](#rollback)
- [Selective restore](#selective-restore)
- [Clones](#clones)
- [Search indexes in clones](#search-indexes-in-clones)
- [Schedules, keep rules, and expiry](#schedules-keep-rules-and-expiry)
- [Limits and settings](#limits-and-settings)
- [Rebuilding from storage](#rebuilding-from-storage)
- [Memory mode](#memory-mode)
- [Through Warden](#through-warden)
- [Events, telemetry, and alerts](#events-telemetry-and-alerts)
- [Upgrading](#upgrading)
- [Errors](#errors)
- [See also](#see-also)

---

## When to use a snapshot, a backup, or versioning

All three keep data that would otherwise be gone, and in Durable mode all three hold payloads by reference instead of
copying them. They differ in what they cover and how you get the data back.

| | Snapshot | [Backup](BACKUPS.md) | [Versioning](VERSIONING.md) |
|---|---|---|---|
| Covers | One container at one instant, with its versions and delete markers | One container or the whole node at one instant; versions only with `IncludeVersions` | Each key's history, as it is written |
| Taken | On request or on a schedule | On request | Automatically, on every overwrite and delete |
| Read in place | Yes, on REST, S3, RESP, WebSockets, and MCP | No; restore it first | Yes, by version ID |
| Undo a whole container | Rollback, with a safety snapshot first | Restore with `ClearTarget` | Key by key |
| Copy into a new container | Clone or restore with `TargetContainer` | Restore into a new container | No |
| Memory mode | Yes, as copies counted against `MaxMemoryBytes`, lost on restart | Refused | Yes |
| Survives a database rebuild | Yes, from its manifest (Durable mode) | Yes, with `rehydrate --from-backup` | Strings yes; structured history needs a backup |

Use a **snapshot** for a cheap point to return to before a risky change (a migration, a bulk update, a test run), for
a test copy of production data, for a dataset that has to stay reproducible, and for regular restore points kept by a
schedule. Use a **backup** for a whole node at one instant, or for an export that names every object in a file of its
own. Use **versioning** when single keys are overwritten or deleted by mistake and each one must be recoverable on its
own. They combine: a snapshot of a versioned container carries its history, and a backup can be restored into a
container that has snapshots.

None of them protects against losing the storage itself. A snapshot lives on the same storage nodes and in the same
database as the data. Losing a disk is the concern of the [protection policy](STORAGE.md#protection-policies); losing
everything needs a copy of the volumes ([OPERATIONS.md](OPERATIONS.md#backups)).

---

## A walk-through

These commands run against a controller of the default stack (`docker/compose.yaml`) at `http://localhost:8000`, with
RESP on 6379 and S3 on 8001. The Memory stack publishes 8100, 8101, and 6381 instead, and the single-node stack 8200,
8201, and 6382.

**1. A container with some objects.**

```bash
curl -X PUT http://localhost:8000/v1.0/containers \
  -H 'Content-Type: application/json' -d '{"Name":"reports"}'
curl -X PUT 'http://localhost:8000/v1.0/containers/reports/object?key=2026/a.txt' \
  -H 'Content-Type: text/plain' -d 'hello'
curl -X PUT 'http://localhost:8000/v1.0/containers/reports/object?key=2026/b.txt' \
  -H 'Content-Type: text/plain' -d 'world'
```

**2. Take a snapshot.** Every field is optional; without `Name` the snapshot is called `snap-<time>`, and without
`RetentionDays` or `ExpiresUtc` it is kept until it is deleted.

```bash
curl -X POST http://localhost:8000/v1.0/containers/reports/snapshots \
  -H 'Content-Type: application/json' -d '{"Name":"before-migration","RetentionDays":7}'
```

The answer is `201` once the snapshot is `Ready`:

```json
{
  "Id": "snp_mz1m2b3c_Hq7Wn4KxR2d",
  "ContainerId": "ctr_mz1m1a1b_Re1Po2Rt3Ss",
  "ContainerName": "reports",
  "Name": "before-migration",
  "State": "Ready",
  "Kind": "Manual",
  "NodeId": "nod_mz1k0a1b_We2Rt3Yu4Io",
  "AsOfUtc": "2026-12-20T10:00:00.123456Z",
  "CompletedUtc": "2026-12-20T10:00:00.141000Z",
  "ExpiresUtc": "2026-12-27T10:00:00.100000Z",
  "ObjectCount": 2,
  "VersionCount": 0,
  "TotalBytes": 10,
  "CaptureStallMs": 1.4,
  "CreatedUtc": "2026-12-20T10:00:00.100000Z",
  "LastUpdateUtc": "2026-12-20T10:00:00.141000Z"
}
```

A field without a value is left out: `Description`, `ExclusiveBytes` (until maintenance has worked it out), `ScheduleId`, and
`Error`.

**3. Change the live container.**

```bash
curl -X PUT 'http://localhost:8000/v1.0/containers/reports/object?key=2026/a.txt' \
  -H 'Content-Type: text/plain' -d 'changed'
curl -X DELETE 'http://localhost:8000/v1.0/containers/reports/object?key=2026/b.txt'
curl -X PUT 'http://localhost:8000/v1.0/containers/reports/object?key=2026/c.txt' \
  -H 'Content-Type: text/plain' -d 'new'
```

**4. List and browse the snapshot.** The snapshot still shows the container as it was.

```bash
# The container's snapshots, newest first
curl http://localhost:8000/v1.0/containers/reports/snapshots

# The snapshot's objects, in key order: 2026/a.txt and 2026/b.txt
curl 'http://localhost:8000/v1.0/containers/reports/snapshots/before-migration/objects?prefix=2026/'

# One object as the snapshot holds it
curl 'http://localhost:8000/v1.0/containers/reports/snapshots/before-migration/object?key=2026/a.txt'
# hello

# The same over S3, and over RESP
curl 'http://localhost:8001/reports/2026/b.txt?snapshot=before-migration'
# world
```

A RESP session reads a snapshot after `PEPPERX.SNAPSHOT.SELECT`:

```
127.0.0.1:6379> PEPPERX.SNAPSHOT.SELECT reports before-migration
OK
127.0.0.1:6379> GET 2026/a.txt
"hello"
127.0.0.1:6379> SET 2026/a.txt "x"
(error) READONLY You can't write against a read only snapshot. Use PEPPERX.SNAPSHOT.SELECT NONE to return to live data.
127.0.0.1:6379> PEPPERX.SNAPSHOT.SELECT NONE
OK
```

**5. Clone the snapshot into a new container.** With `Wait` the answer comes once the copy is `Ready` (`201`), or is
`409 CloneFailed` when the copy failed; without it the answer is `202` at once, with `State` `Copying`, and you poll
`GET /v1.0/containers/reports-dev/clone` (or use the SDK's `WaitForCloneAsync` / `waitForClone` / `wait_for_clone`).

```bash
curl -X POST http://localhost:8000/v1.0/containers/reports/snapshots/before-migration/clone \
  -H 'Content-Type: application/json' -d '{"Name":"reports-dev","Wait":true}'
```

```json
{
  "ContainerId": "ctr_mz1m3a1b_Cl1On2Ee3Rr",
  "ContainerName": "reports-dev",
  "SourceContainerId": "ctr_mz1m1a1b_Re1Po2Rt3Ss",
  "SourceContainerName": "reports",
  "SourceSnapshotId": "snp_mz1m2b3c_Hq7Wn4KxR2d",
  "SourceSnapshotName": "before-migration",
  "ImplicitSnapshot": false,
  "KeepSnapshot": true,
  "State": "Ready",
  "TotalObjects": 2,
  "CopiedObjects": 2,
  "CopiedBytes": 10,
  "FailedObjects": 0,
  "NodeId": "nod_mz1k0a1b_We2Rt3Yu4Io",
  "CreatedUtc": "2026-12-20T10:05:00.123456Z",
  "CompletedUtc": "2026-12-20T10:05:00.162000Z",
  "LastUpdateUtc": "2026-12-20T10:05:00.162000Z",
  "PercentComplete": 100
}
```

```bash
curl 'http://localhost:8000/v1.0/containers/reports-dev/object?key=2026/a.txt'
# hello
curl http://localhost:8000/v1.0/containers/reports/lineage
# { "ContainerName": "reports", "Clones": [ { "ContainerName": "reports-dev", ... } ] }
```

**6. Roll the live container back.** A safety snapshot of the current state is taken first.

```bash
curl -X POST http://localhost:8000/v1.0/containers/reports/snapshots/before-migration/rollback \
  -H 'Content-Type: application/json' -d '{"SafetySnapshotName":"pre-rollback"}'
```

```json
{
  "ContainerName": "reports",
  "SnapshotId": "snp_mz1m2b3c_Hq7Wn4KxR2d",
  "SafetySnapshotId": "snp_mz1m2e6f_Sa1Fe2Ty3Zz",
  "SafetySnapshotName": "pre-rollback",
  "KeysRestored": 2,
  "KeysDeleted": 1,
  "KeysUnchanged": 0,
  "ExpiredSkipped": 0,
  "Failed": 0,
  "Succeeded": true,
  "Warnings": [],
  "DurationMs": 21.7,
  "DryRun": false,
  "ChangesTruncated": false
}
```

The answer is `200` even when some keys could not be rolled back, so check `Succeeded` (or `Failed`).

`2026/a.txt` is `hello` again, `2026/b.txt` is back, and `2026/c.txt` is gone. To undo the rollback, roll back to the
safety snapshot (here without taking another one):

```bash
curl -X POST http://localhost:8000/v1.0/containers/reports/snapshots/pre-rollback/rollback \
  -H 'Content-Type: application/json' -d '{"PreserveCurrent":false}'
```

**7. Clean up.** Deleting a snapshot frees what only it held.

```bash
curl -X DELETE http://localhost:8000/v1.0/containers/reports/snapshots/pre-rollback
curl -X DELETE http://localhost:8000/v1.0/containers/reports/snapshots/before-migration
```

The same steps are in the C#, JavaScript, and Python SDKs ([`sdk/README.md`](../sdk/README.md)) and in the Postman
collection's Snapshots folder.

---

**In the dashboard.** Open Data > Containers. **Create snapshot** and **Create clone** are in a container's row menu, and **Snapshots**
there opens the container's snapshots, with compare, rollback, restore, clone, and schedules. Data > Snapshots lists every
container's. The Warden dashboard has the same actions, each shown only to callers whose role allows it.

## The model

A snapshot is a row in the `snapshots` table and one row in `snapshot_entries` for every object, noncurrent version,
and delete marker the container had at the snapshot's instant. An entry is a copy of the object's metadata (key, value
type, size, digests, content type, labels, tags, attributes, expiry, version ID, and the extent that holds its payload),
not a pointer to the live row, so the snapshot does not change when the live object does.

| What | How the snapshot holds it |
|---|---|
| A string | By reference to the string's own extent. The entry names it with `ON DELETE RESTRICT`, so the database refuses to drop it, and the reclaimer keeps it as `Retained` after the live object is replaced or deleted |
| A file written in place (inline content or a piece list) | By reference to the version's row, which holds the inline bytes or the piece list, and through it the data extents the pieces read; those are held like any referenced extent while the snapshot lasts. A later write to the file makes a new version and leaves the one the snapshot names. Bytes a file client has written but not yet committed are not in the snapshot: it holds the last committed content |
| File attributes and the object ID | In the entry, with the version. A rollback or restore in place brings back the attributes; the object ID is the live object's when the key still names it |
| Hard links | Under every name the file had, each entry naming the others, so any of them can be read or restored by name. A rollback, a restore, and a clone bring the file back as one object under all of its names; a rollback also removes names added since. Restoring one name links it to a name of the same file that still holds the captured version, and otherwise writes a file of its own. A name that was a separate file at the snapshot and was linked since is separated first, so the other names keep what they hold. A snapshot taken before 0.7.0 brings back one name |
| A structured value (hash, list, set, sorted set, stream, JSON document, and the rest) | By reference to a snapshot file of the version the snapshot saw. When the value's current [structured snapshot file](DATA_TYPES.md) already holds that version, the entry names it; otherwise the capture reads the value and writes a new file of that version |
| A noncurrent version | Like the current object, with its version ID. A snapshot of a [versioned container](VERSIONING.md) always carries every noncurrent version |
| A delete marker | An entry with no extent |
| Labels, tags, attributes, the metadata object | In the entry, or in the extent header that the entry's extent carries. The metadata object of a file written in place is in the entry |
| Expiry | As an absolute time. A read of the snapshot hides an object whose expiry has passed by now (not by the snapshot's instant), and a clone, rollback, or restore keeps the same absolute expiry and leaves out keys already past it |

Each snapshot has a **kind**:

| Kind | Taken by |
|---|---|
| `Manual` | A request (`POST .../snapshots`, the WebSocket `SnapshotCreate`, the MCP `pepperx_snapshot_create`) |
| `Scheduled` | A [schedule](#schedules-keep-rules-and-expiry) |
| `Implicit` | A [clone of a live container](#clones), to fix the instant it copies |
| `Safety` | A [rollback](#rollback), before it changes anything |

and a **state**: `Capturing` while it is taken, `Ready` once it can be used, `Failed` when the capture did not finish
(`Error` says why), and `Deleting`. Only a `Ready` snapshot can be read, rolled back to, restored from, or cloned.

A snapshot is addressed by its name or its `snp_` identifier under the container it was taken of. Names are unique per
container. A snapshot outlives its container: after the container is deleted, its snapshots stay, the container-scoped
routes still find them by the name the container had, and `GET /v1.0/snapshots` still lists them. Deleting a
container deletes its schedules and its clone record, not its snapshots.

---

## Consistency: the capture fence

A snapshot is exactly one instant: strings, structured values, labels, tags, attributes, expiry, noncurrent versions,
and delete markers all agree. In Durable mode the capture gets there in these steps:

1. Insert the `snapshots` row as `Capturing`.
2. Raise the container's **capture fence**, a PostgreSQL advisory lock per container. Every write path to the container
   (object writes and deletes, metadata and expiry changes, multipart completion, data-type commands, transactions,
   and scripts) takes the fence in share mode together with its key lock, in the round trip it already makes. The
   capture takes it exclusively: writes already in flight finish, and new writes queue behind it.
3. Begin a `REPEATABLE READ` transaction and, in one statement, fix its snapshot of the database and release the fence.
   Writers continue at once; the capture's transaction keeps seeing the container as it was. `AsOfUtc` is that
   instant.
4. Within the transaction, page through every current object, noncurrent version, and delete marker, and insert the
   entries. A structured value whose current snapshot file holds the version the transaction sees is entered by
   reference to that file. Any other structured value is read in the transaction and written to a new snapshot file,
   which is entered once the transaction ends (and becomes the value's current snapshot file if the value has not
   changed since).
5. Commit, write the [manifest](#rebuilding-from-storage), set `Ready`, and publish `SnapshotCreated`.

**What writers see.** Writers to the container wait only while the fence is up, at most about
`Snapshots.MaxCaptureStallMs` (default 200 ms). A write is never refused because of a capture; it is delayed. Writers to
other containers are not affected. The time writers actually waited is recorded on the snapshot as `CaptureStallMs` and
in the `pepperx_container_snapshot_capture_stall` histogram. Reads never wait.

**When the fence is not taken in time.** If writes in flight have not finished within `Snapshots.MaxCaptureStallMs`, the
capture gives up the fence (writers continue) and starts again after a short pause. It also starts again when
PostgreSQL reports a serialization failure, deadlock, or foreign-key conflict. After `Snapshots.CaptureAttempts`
attempts (default 3) it fails: the request answers `503 CaptureTimeout` with a `Retry-After` header, saying that
writers did not pause in time and to try again or raise `Snapshots.MaxCaptureStallMs`; the snapshot is marked `Failed`,
and it leaves no references behind. A retry with the same name works: a `Failed` snapshot gives its name up. A container under constant heavy writes may need a
higher limit or a quieter time for its schedule.

The copy in step 4 runs against a fixed view of the data and takes as long as the metadata needs; only the fence holds
writers back. While a capture of a container runs, the reclaimer keeps every extent of that container, so nothing the
snapshot's instant includes is destroyed before its entry exists; the `extent-cleanup` schedule releases what it kept afterward.

A node that stops responding in the moment it holds the fence keeps the container's writers waiting until PostgreSQL
notices that its connection is gone, or until their own timeouts.

Container backups use the same fence and transaction ([BACKUPS.md](BACKUPS.md#how-it-works)).

---

## Costs and space

**Taking a snapshot** in Durable mode writes metadata: one entry per object, version, and delete marker, plus a snapshot
file for each structured value that changed since its last one, plus the manifest. No string payload is copied.

**Keeping a snapshot** costs what the live container no longer shares with it. While an object is unchanged, the snapshot
and the live container hold the same extent and it is counted once. When the object is replaced or deleted, its old
extent stays on the storage nodes, as `Retained`, until the last snapshot (or backup) that holds it is deleted. A
snapshot of a container that changes little is nearly free; a snapshot of a container that is rewritten completely
ends up holding a full second copy.

| Figure | Where | Meaning |
|---|---|---|
| `TotalBytes` | The snapshot record | The logical size of the snapshot's current objects |
| `ExclusiveBytes` | The snapshot record | What deleting this snapshot would free: extents no other snapshot, backup, or live object holds. Computed by the `snapshot-maintenance` schedule at most every `Snapshots.ExclusiveBytesIntervalSeconds` (default 3600), up to ten snapshots per pass; `null` until first computed, with `ExclusiveBytesUtc` saying when |
| `SnapshotExclusiveBytes` | `GET /v1.0/containers/{c}/snapshot-space` | Bytes only the container's snapshots hold: what deleting every one of them would free |
| `SharedBytes` | `GET /v1.0/containers/{c}/snapshot-space` | Bytes the container's snapshots share with live data (current objects, noncurrent versions, and current structured snapshot files) |
| `LiveBytes` | `GET /v1.0/containers/{c}/snapshot-space` | The container's live bytes |
| `ContainerSnapshots` | `GET /v1.0/admin/stats` | Node-wide: snapshot count, ready snapshots, exclusive bytes, referenced extents, clones copying, and enabled schedules |

```bash
curl http://localhost:8000/v1.0/containers/reports/snapshot-space
```

```json
{
  "ContainerName": "reports",
  "LiveBytes": 1048576,
  "SnapshotExclusiveBytes": 65536,
  "SharedBytes": 983040,
  "SnapshotCount": 4
}
```

`SnapshotCount` counts manual and scheduled snapshots, the ones `Snapshots.MaxPerContainer` limits.

**A clone** costs a full copy of what it copies: every payload is written again into files of the clone's own.

**In Memory mode** a snapshot is a copy, and every copied byte, shared string payloads included, counts against
`Storage.Memory.MaxMemoryBytes`. See [Memory mode](#memory-mode).

---

## Reading a snapshot

A snapshot is read in place, with no restore, on every protocol. Every read path refuses writes.

| Surface | How | Reference |
|---|---|---|
| REST | `GET .../snapshots/{s}/objects` lists object records (paged, `prefix`, `includeVersions`); `GET`, `HEAD`, and `GET .../object/metadata` on `.../snapshots/{s}/object?key=` read one object, with ranges, conditional headers, `versionId`, and structured values paged by `offset` and `count` | [REST_API.md](REST_API.md#reading-a-snapshots-objects) |
| S3 | The `x-pepperx-snapshot` header, or the `snapshot` query parameter, on `GetObject`, `HeadObject`, `ListObjects`, `ListObjectsV2`, and `HeadBucket`. Any other operation that names a snapshot is `405` | [S3_API.md](S3_API.md#snapshots), [S3_COMPATIBILITY.md](S3_COMPATIBILITY.md#snapshot-reads-x-pepperx-snapshot-snapshot) |
| RESP | `PEPPERX.SNAPSHOT.SELECT <container> <snapshot>`; then every read command answers from the snapshot, writes answer `READONLY`, and `PEPPERX.SNAPSHOT.SELECT NONE` returns to live data | [RESP_API.md](RESP_API.md#reading-a-snapshot-pepperxsnapshotselect), [RESP_COMPATIBILITY.md](RESP_COMPATIBILITY.md#pepperxsnapshotselect) |
| WebSockets | `SnapshotRead`, `SnapshotObjectList`, and `SnapshotObjectRead`, with the snapshot in the envelope's `Snapshot` field | [WEBSOCKETS_API.md](WEBSOCKETS_API.md#snapshots) |
| REST, as folders | `GET .../snapshots/{s}/fs/entry`, `/fs/entries`, and `/fs/data` read files and folders by path, with attributes as they were; `GET .../fs/objects/{id}/snapshots` lists the snapshots that hold a folder | [FILESYSTEM_API.md](FILESYSTEM_API.md#snapshots) |
| NFS | `.snapshot/{name}/` in every folder | [NFS.md](NFS.md#snapshots) |
| SMB | Previous versions: `@GMT-YYYY.MM.DD-HH.MM.SS` in a path | [SMB.md](SMB.md#previous-versions) |
| MCP | `pepperx_snapshot_read`, `pepperx_snapshot_object_list`, and `pepperx_snapshot_object_read` | [MCP_API.md](MCP_API.md#snapshots-1) |

Reads of a string go through the same storage path as a live read, so checksums are verified the same way and the
distributed driver finds another copy when one is missing. A structured value is read from its snapshot file and
returned as the same JSON envelope a live read returns. Objects whose absolute expiry has passed are left out of every
listing and read as missing.

WebSockets and MCP also take, list, delete, and restore from snapshots, create clones and read their progress and
lineage, and read space and schedules. Rollback and changing schedules are REST operations (and SDK methods) only.

---

## Rollback

While a rollback or a restore reads a snapshot, no node deletes it: a delete answers `409 Conflict`, and expiry and keep
rules leave it until the operation ends.

`POST /v1.0/containers/{c}/snapshots/{s}/rollback` makes the container match the snapshot:

1. With `PreserveCurrent` (the default) a `Safety` snapshot of the container is taken first, named
   `SafetySnapshotName` or `pre-rollback-<time>`. Rolling back to it undoes the rollback. If it cannot be taken, the
   rollback stops before changing anything.
2. Every live key that the snapshot does not hold, or holds with an expiry that has passed, is deleted.
3. Every current object of the snapshot whose live value differs is restored; unchanged keys are left alone. A string is
   unchanged when its bytes, content type, labels, tags, attributes, and expiry are equal. A structured value, and a string with a
   metadata object, is unchanged only while nothing has written it since the snapshot. In Durable mode a string restored at its own key shares the snapshot's file again
   instead of copying it.
4. `SnapshotRolledBack` is published.

**See it first.** `POST .../snapshots/{s}/rollback/preview` changes nothing and ignores any body: the answer counts, and lists up
to 1000 of, the keys a rollback now would restore or delete. Both dashboards show it before you confirm.
After a rollback it confirms the result: strings that match the snapshot are no longer listed.

The result counts `KeysRestored`, `KeysDeleted`, `KeysUnchanged`, `ExpiredSkipped`, and `Failed`, with up to 100
`Warnings` naming keys that failed, and `Succeeded` (true when `Failed` is 0). A key that fails does not stop the
others, and the answer is `200` either way: check `Succeeded`.

**Versioned containers.** Rollback works through ordinary writes and deletes, so in a versioned container each restore
adds a new current version and each delete adds a delete marker. The container's history is kept: what the rollback
replaced stays as noncurrent versions. The snapshot's own noncurrent versions are not copied into the live history.

**Long rollbacks.** The answer comes when the rollback is done, so a large one can outlast the client's timeout (100 seconds by default
in the SDKs); raise it for a large container. The rollback is a `SnapshotRollback` job ([JOBS.md](JOBS.md)):
- A client that gives up does not stop it, and `GET /v1.0/admin/jobs` shows how far it is.
- When its controller stops, another one goes on after the last key it changed, once the job's lease lapses
  (`Jobs.LeaseSeconds`). Each key is counted once. In Memory mode there is no other controller, and no container left.
- Asking for the same rollback while the job is open waits for that job and answers with its result. It takes no second safety
  snapshot.
- When the container is deleted meanwhile, the answer is `404`. A rollback that failed part way is not resumed: roll back again, which
  starts from the beginning and leaves alone what is already as the snapshot has it, or return to the safety snapshot.

**Hard links.** A name that the snapshot does not hold goes alone when the file has others, and raises a `Deleted` event as every
other key that goes does.

**Writes during a rollback.** A rollback works key by key and does not hold writers back. A key written
while the rollback runs can end with either value. Stop writers first when the result must be exact.

**Safety snapshots** are `Safety` kind, have no expiry, and do not count toward `Snapshots.MaxPerContainer`. Delete them
when they are no longer needed.

A snapshot taken of an earlier container that had the same name cannot be rolled back to (`400`); restore it instead.
Rollback needs the container to exist.

---

## Selective restore

`POST /v1.0/containers/{c}/snapshots/{s}/restore` copies some or all of the snapshot's current objects without touching
anything else.

| Field | Notes |
|---|---|
| `Keys` | Only these keys |
| `KeysBase64` | Only these keys, base64-encoded, for keys that are not UTF-8. `Keys` and `KeysBase64` together name at most 1000 keys per call |
| `Prefix` | Only keys with this prefix (not empty). Ignored when `Keys` or `KeysBase64` is given |
| `All` | `true` restores every current object. Required when none of the three above is given |
| `TargetContainer` | Restore into this container, created when it does not exist. Default: the container in the path |
| `Overwrite` | Default `true`. `false` skips keys that exist in the target |

A restore must name `Keys`, `KeysBase64`, or `Prefix`, or set `All`; with none of them it is `400 BadRequest`, so an
empty request cannot overwrite a container by accident. A restore never deletes keys the snapshot does not hold; to
make the container match the snapshot, roll back instead. The result carries `Succeeded` as rollback's does. Restoring into the container the
snapshot was taken of skips keys that are unchanged since the snapshot and shares the snapshot's files; restoring into
another container copies the payloads into files of that container. Keys whose expiry has passed are counted in
`ExpiredSkipped`, named keys the snapshot does not hold in `NotFound`.

```bash
curl -X POST http://localhost:8000/v1.0/containers/reports/snapshots/nightly-20261220-020000/restore \
  -H 'Content-Type: application/json' \
  -d '{"Prefix":"2026/","TargetContainer":"reports-restored","Overwrite":false}'
```

A restore is a `SnapshotRestore` job: like a rollback it finishes when the client gives up, and on another controller when its own
stops. Asking again makes another job, which skips what the first restored. The job can be cancelled; what it restored stays. It takes no safety snapshot: take one first when it overwrites live data.

Restore is the way to use a snapshot of a container that has been deleted, or deleted and created again: name a
`TargetContainer`, or leave it out to create a new container with the old name.

---

## Clones

A clone is a new container filled from one instant of another.

- `POST /v1.0/containers/{c}/snapshots/{s}/clone` copies a snapshot.
- `POST /v1.0/containers/{c}/clone` copies the container as it is now. An `Implicit` snapshot fixes the instant, the
  clone copies from it, and it is deleted when the copy finishes, unless the request sets `KeepSnapshot`.

| Field | Notes |
|---|---|
| `Name` | Required. The new container. A container with that name must not exist |
| `KeepSnapshot` | Clones of a live container only: keep the implicit snapshot. Default `false`. Ignored for a clone of a named snapshot |
| `Wait` | Default `false`: answer `202` at once with the clone record in state `Copying`. `true`: answer `201` once the copy is `Ready`, or `409 CloneFailed` (the record in `Context.Clone`) when it failed |

Polling `GET /v1.0/containers/{clone}/clone` is the main way to wait; each SDK wraps it in a helper that returns the
record when `Ready` and throws on `Failed` or a timeout. `Wait: true` is bounded by the client's timeout; a client that
gives up leaves the copy running, and a retry of the clone answers `409 Conflict` because the container exists.

**A clone is a job** (`Clone`, [JOBS.md](JOBS.md)). If the controller copying it dies, another one goes on from the last page. Cancelling
the job marks the clone `Failed`; delete its container.

**What is copied.** Every current object of the snapshot, with its labels, tags, attributes, and absolute expiry (keys
already past it are left out). A string keeps its metadata object; in Durable mode a structured value does not, as in a
[backup restore](BACKUPS.md#limitations-and-recorded-deviations). Strings are written into new files of the clone's own, whose headers
name the clone, so a rebuild assigns them to the clone; a file written in place (inline or a piece list) is read
through its pieces and written whole, so a clone shares no data extent with its source either. Each cloned object is a
new object with an object ID of its own and the source's file attributes. Structured values are rebuilt from their snapshot files. When the
source is versioned, the clone is versioned too and each key's history is replayed, noncurrent versions and delete
markers included, in order.

**Container settings.** The clone takes the source container's tags, default TTL, multipart upload expiry, protection
policy, volatile flag, and versioning state (`Enabled` or `Suspended`). It does not take the source's RESP database
index (the clone has none), its cache settings, its version retention settings, or its search definitions. A clone of
a snapshot whose container has been deleted takes no settings and copies only current objects.

**While it copies.** The new container exists at once and fills in pages of `Snapshots.CloneCopyBatchSize` (default
500). It can be read and written meanwhile, but holds only what has been copied so far. The copy never overwrites a key
the clone already has, so a key written to the clone during the copy keeps the written value. A snapshot a clone is
copying from cannot be deleted (`409 CloneInProgress`), and maintenance does not expire it or prune it until the copy
ends.

**Status and lineage.** `GET /v1.0/containers/{clone}/clone` returns the clone record: source container and snapshot,
`State` (`Copying`, `Ready`, or `Failed`), `TotalObjects`, `CopiedObjects`, `CopiedBytes`, `FailedObjects`,
`PercentComplete`, and `Error`. The record is updated every few seconds while the copy runs. `GET /v1.0/containers/{c}/lineage` returns what
a container was cloned from (`ClonedFrom`) and the clones made from it (`Clones`, newest first). A clone with keys that
could not be copied ends `Failed`, with the count in `FailedObjects` and up to five of the keys, with their reasons,
in `Error`. A copy whose
controller stopped is marked `Failed` after `Snapshots.StaleJobSeconds`; delete the container and clone again.

**Independence.** The clone shares no file with its source. Deleting the source, its snapshot, or the clone, or
rebuilding the database, never affects the other. `CloneCreated` is published when the clone is created and
`CloneReady` when its copy finishes, or `CloneFailed` when it ends `Failed`.

---

## Search indexes in clones

A snapshot keeps the container's search catalog: each index's `FT.CREATE` arguments and every `FT.ALTER` since, its
aliases and synonym groups, and the container's dictionaries. It is read just before the objects are captured, so an
index created, altered, or dropped in that moment may be missed.

A clone (of a snapshot or of live data) recreates the catalog after its objects are copied, and a restore does the same
into a `TargetContainer` it creates. The definitions are replayed as ordinary `FT.CREATE`, `FT.ALTER`, `FT.SYNUPDATE`,
`FT.ALIASADD`, and `FT.DICTADD` commands, so each index is built from the clone's objects; a clone is `Ready` only once
that is done. `SKIPINITIALSCAN` is dropped on replay, so the clone's index covers every matching object. A definition
that cannot be recreated is skipped: a restore lists it in `Warnings`, a clone in the node log.

Rollback, and restore into an existing container, leave the container's own definitions alone; its indexes follow the
restored objects. Vector sets need nothing: a clone's sets build their graphs on the first `VSIM`. Snapshots taken before
0.6.0 have no catalog. See also [SEARCH.md](SEARCH.md#snapshots-clones-and-restores).

---

## Schedules, keep rules, and expiry

**Expiry.** A snapshot taken with `RetentionDays` (1 to 36500) or `ExpiresUtc` (a future time; not both) is deleted by
maintenance once that time passes. Without either, or with `RetentionDays: 0` (as for backups), it is kept until deleted.

**Schedules.** `PUT /v1.0/containers/{c}/snapshot-schedules/{name}` creates (`201`) or replaces (`200`) a schedule:

```bash
curl -X PUT http://localhost:8000/v1.0/containers/reports/snapshot-schedules/nightly \
  -H 'Content-Type: application/json' -d '{"Cron":"0 2 * * *","KeepDaily":7,"KeepWeekly":4}'
```

| Field | Notes |
|---|---|
| `Cron` | Required. Five UTC fields (minute, hour, day of month, month, day of week) or `@hourly`, `@daily`, `@weekly`, `@monthly` |
| `KeepLast` | Keep the newest N snapshots the schedule took (1 to 10000; `0` is refused, because it would delete every snapshot as it is taken) |
| `KeepHourly`, `KeepDaily`, `KeepWeekly` | Keep the newest snapshot of each of the last N hours, days, and ISO weeks that have one |
| `Enabled` | Default `true` |

Schedule names are 1 to 64 letters, digits, `.`, `_`, or `-`, and start with a letter or digit. Each run takes a `Scheduled` snapshot named
`<schedule>-<yyyyMMdd-HHmmss>` and then applies the keep rules to that schedule's snapshots only. The rules combine: a
snapshot any rule keeps is kept, and the rest of the schedule's snapshots are deleted. With no keep rule, every snapshot
the schedule takes stays until its own expiry or deletion; leave the rules out to keep everything. A manual snapshot is never pruned by a schedule. A run that
fails records `LastError` on the schedule (`GET .../snapshot-schedules/{name}`). If a limit or a setting refused it, the next run comes at the
next cron time; after any other error the run is tried again after a pause, under the same name, and a run that comes due meanwhile joins it. Runs missed while no controller was running are taken as one run, at the next maintenance pass. Deleting a schedule leaves the snapshots it took.

A `PUT` replaces a schedule of the same name, keep rules included; `"CreateOnly": true` refuses instead (`409 Conflict`). To
see what a change of keep rules would delete, `POST` the same body to `.../snapshot-schedules/{name}/preview`: it saves
nothing and names the snapshots the next run would delete, with the least space that frees.

**Who runs them.** The `snapshot-maintenance` schedule runs every `Cluster.JanitorIntervalSeconds`, once for the cluster, and starts a
`SnapshotSchedule` job for each schedule that is due. If the controller dies, another one finishes the run: there is one snapshot of
it. The same pass deletes expired snapshots, marks `Failed` the captures whose controller stopped (after
`Snapshots.StaleJobSeconds`, default 900) and refreshes `ExclusiveBytes`. With `Snapshots.Enabled` false, schedules do
not run, but expiry still does.

**Deleting** a snapshot removes its entries and manifest; a `SnapshotDelete` job then destroys the extents that nothing else holds.

---

## Limits and settings

| Limit | Value |
|---|---|
| Snapshot name | 1 to 128 letters, digits, `.`, `_`, or `-`, starting with a letter or digit; unique per container and case-sensitive. A name is looked up in the current container first; a snapshot of an earlier container of the same name is found by name only when the current one has none of that name, and otherwise by its `snp_` identifier. A delete is stricter, so that repeating it never removes another snapshot: a name means the current container's only, and when there is no current container, a name that several earlier ones used is refused (`409`) |
| Manual and scheduled snapshots per container | `Snapshots.MaxPerContainer` (`409 SnapshotLimitReached` beyond it). Implicit and safety snapshots are not counted |
| Rollback previews, and rollbacks, restores, and clones being started, at once on one controller in Durable mode | A quarter of `Database.MaxPoolSize` (25 by default), as each keeps a database connection. More wait for their turn |
| Keys per restore call | 1000 (`Keys` and `KeysBase64` together) |
| A page of a list | 100 by default, 1000 at most |
| Container names in a node-wide list filter | 1000 |
| Warnings in a rollback or restore result | 100 |

The settings live in the `Snapshots` section of the settings file. (The statistics section named `Snapshots` in
`GET /v1.0/admin/stats` and `pepperx_stats` is a different thing: the structured-value snapshot writer. Container
snapshot statistics are in `ContainerSnapshots`.) The environment variables use the plural section name,
`PEPPERX_SNAPSHOTS_`, as `PEPPERX_NOTIFICATIONS_` does. Each can be changed on a running
controller through `PUT /v1.0/admin/settings` ([REST_API.md](REST_API.md#put-v10adminsettings)) and overridden with an
environment variable; there and in the settings file a value outside its range is clamped to it, while `PUT /v1.0/admin/settings` refuses it
with `400`.

| Setting | Default | Range | `PUT /v1.0/admin/settings` field | Environment variable |
|---|---|---|---|---|
| `Snapshots.Enabled` | `true` | | `SnapshotsEnabled` | `PEPPERX_SNAPSHOTS_ENABLED` |
| `Snapshots.MaxPerContainer` | 256 | 1 to 10,000 | `SnapshotsMaxPerContainer` | `PEPPERX_SNAPSHOTS_MAX_PER_CONTAINER` |
| `Snapshots.MaxCaptureStallMs` | 200 | 10 to 10,000 | `SnapshotsMaxCaptureStallMs` | `PEPPERX_SNAPSHOTS_MAX_CAPTURE_STALL_MS` |
| `Snapshots.CaptureAttempts` | 3 | 1 to 10 | `SnapshotsCaptureAttempts` | `PEPPERX_SNAPSHOTS_CAPTURE_ATTEMPTS` |
| `Snapshots.CloneCopyBatchSize` | 500 | 10 to 10,000 | `SnapshotsCloneCopyBatchSize` | `PEPPERX_SNAPSHOTS_CLONE_COPY_BATCH_SIZE` |
| `Snapshots.ExclusiveBytesIntervalSeconds` | 3600 | 60 to 86,400 | `SnapshotsExclusiveBytesIntervalSeconds` | `PEPPERX_SNAPSHOTS_EXCLUSIVE_BYTES_INTERVAL_SECONDS` |
| `Snapshots.StaleJobSeconds` | 900 | 60 to 86,400 | `SnapshotsStaleJobSeconds` | `PEPPERX_SNAPSHOTS_STALE_JOB_SECONDS` |

`Snapshots.Enabled` false refuses new snapshots, clones, rollbacks, and restores with `409 SnapshotsDisabled` and stops
schedules. Existing snapshots can still be listed, read, and deleted on every protocol. `CloneCopyBatchSize` also sets the
page size of rollback and restore. `StaleJobSeconds` is how long a capture or clone copy may go without progress before
maintenance marks it `Failed`.

---

## Rebuilding from storage

When a Durable snapshot becomes `Ready`, its entries are written to a **manifest**: a JSON file stored through the storage
driver as a system extent in the `_system` namespace, under the default protection policy, beside the container and
function manifests. It has everything the entries need: keys, attributes, the pieces of files that were written in place, and inline
content. Deleting the snapshot deletes its manifest. A manifest that cannot be written is logged as a warning; the snapshot is usable
without it, but a rebuild would not bring it back. The `SnapshotManifests` [job](JOBS.md) tries again every 300 seconds.

A rebuild of the database from the storage nodes (`rehydrate --mode Rebuild`, [STORAGE.md](STORAGE.md)) restores the live
objects first and then registers every snapshot whose manifest it finds and the database does not know:

- an entry whose file a restored live object already has shares that object's file;
- an entry whose file only snapshots needed gets a `Retained` row again, and the file leaves the report's unreferenced
  count;
- an entry that was a file written in place gets its version row and its pieces again, so it has the same content, holes, size,
  attributes, names, and entity tag. Data extents that only the snapshot needs get a row too, so no cleanup removes them while the
  snapshot is there, and they are freed after it is deleted;
- an entry whose data is missing from storage is left out, counted, and named in the report;
- the snapshot comes back `Ready`, with its name, kind, instant, counts, and expiry.

The report counts the snapshots in `SnapshotsRestored`, and a manifest that cannot be registered adds a line to `Drift`. What a
snapshot did not get back is counted in `SnapshotObjectsMissing`, and `Drift` has a line for each, up to 1000, with the snapshot, the
key, and the reason. When the data returns to storage, for example with a storage node that was away, run `Repair`: it adds the
objects to the snapshot and counts them in `SnapshotObjectsAdded`. A second rebuild registers nothing twice. A file only a snapshot holds is never brought back as a live object, because the
reclaimer marked it as no longer live when it stopped being one.

What a rebuild does **not** restore: schedules and clone records (lineage) live only in PostgreSQL; `ExclusiveBytes` is
recomputed later. A clone needs nothing: it is an ordinary container with its own files, rebuilt like any other.

**Manifests of earlier builds.** Manifests of 0.6.0 and of earlier builds of 0.7.0 do not have the pieces of files, so a rebuild left those files
out. Such manifests can still be read. For a file they name without its pieces, a rebuild looks in the object manifests, which have the
pieces until a checkpoint written after the file changed retires them. What it does not find there is counted and named as above. The
`SnapshotManifests` job writes old manifests again from the database, once each, and then nothing is missing. While it writes one, a
request to delete that snapshot answers `409 SnapshotInUse`; repeat it a moment later.

An earlier build that rebuilds from a new manifest registers the snapshot, leaves out the files that were written in place, and logs a
warning for each. It does not stop, and it does not give them wrong content. Rebuild with this version instead.

Memory-mode snapshots have no manifest and are lost when the process stops.

---

## Memory mode

Snapshots and clones work in Memory mode, with these differences.

- **A capture is a copy.** It takes the container gate's write side, so no command, transaction, or script is inside the
  container, and copies every current object, noncurrent version, and delete marker. A string shares its immutable
  payload, a file written in place keeps its inline bytes or shares its pieces' immutable payloads; every structured value, sketches and vector sets included, is deep-copied into the snapshot file format.
  Writers to the container wait for the whole capture, not only a fence. The capture waits at most
  `Snapshots.MaxCaptureStallMs` to enter the gate (a running script can hold it) and is not retried: if it does not
  get in, the request answers `503 CaptureTimeout`; try again. `Snapshots.CaptureAttempts` does not apply.
- **Copies count against `Storage.Memory.MaxMemoryBytes`,** shared string payloads included, all at once. A snapshot
  that does not fit fails with `507 InsufficientStorage`, and nothing is evicted to make room. Deleting a snapshot gives
  its bytes back. `snapshot-space` reports every byte as `SnapshotExclusiveBytes`, and `ExclusiveBytes` in the
  statistics is every byte the snapshots hold.
- **Rollback, restore, and clones** write through the ordinary write paths and the data-type engine, so indexes, events,
  and accounting stay right. A versioned clone replays history as ordinary writes, so its versions get new version IDs.
- **Maintenance** runs as in Durable mode: schedules take snapshots, keep rules and expiry delete them, and the gauges
  update, every `Cluster.JanitorIntervalSeconds`.
- **Lost on restart.** Snapshots, schedules, and clone records are held in process memory, like everything else, and
  have no manifest. A Memory controller has no peers, so the [upgrade check](#upgrading) does not apply.

Taking a snapshot of a large container briefly needs as much free memory as its structured values and strings take.
Size `MaxMemoryBytes` for the snapshots you keep. See [MEMORY_MODE.md](MEMORY_MODE.md).

---

## Through Warden

Behind [PepperX.Warden](WARDEN.md#snapshots-and-clones) the snapshot routes have the same paths and bodies, with container
names rewritten in both directions.

- **Permissions.** The resource type is `Snapshot`, scopable to one container, with `Create`, `Read`, `Delete`, and
  `Admin` (rollback, restore, and schedules). A clone also needs `Container:Create`, and a restore into another container
  needs `Snapshot:Admin` there too. `TenantAdmin` and `ContainerAdmin` hold every snapshot operation. `Snapshot:Read`
  shows which snapshots there are; what is inside one, and a clone from one, needs `SnapshotContent:Read`. `Editor` and `Viewer` hold
  `Snapshot:Read` only, so they see snapshots and can do nothing with them.
- **NFS and SMB.** `.snapshot` and previous versions need `SnapshotContent:Read` beside what the live path needs, so an `Editor` or `Viewer`
  cannot open them. See [WARDEN_NFS.md](WARDEN_NFS.md#snapshots) and [WARDEN_SMB.md](WARDEN_SMB.md#previous-versions).
- **Tenant scoping.** A tenant sees only its own containers' snapshots; another tenant's container or snapshot is `404`,
  and `GET /v1.0/snapshots` is narrowed to the tenant's containers. Lineage hides clones in other tenants.
- **Clones are provisioned** like a container create, with a tenant-scoped backend name and quota accounting.
- **Ownership survives a container delete.** Warden records which tenant owns each snapshot (`snapshotownership`) and
  backup (`backupownership`). After a tenant deletes a container, its snapshots stay the tenant's: listed under the old
  name, readable, deletable, restorable into a `TargetContainer`, and clonable. Rollback is `404`, since there is no
  container.
- **Audit.** `SnapshotCreated`, `SnapshotDeleted`, `SnapshotRolledBack`, `SnapshotRestored`, and `ContainerCloned`.

---

## Events, telemetry, and alerts

**Events.** WebSocket subscribers receive `SnapshotCreated`, `SnapshotDeleted`, `SnapshotRolledBack`, `CloneCreated`,
`CloneReady`, and `CloneFailed`. In each, `ContainerName` is the container (for clone events, the clone), `SnapshotId` and `Key` are
the snapshot's identifier, `Reason` is its name, and `SizeBytes` is the snapshot's `TotalBytes` on `SnapshotCreated` and
the bytes copied on `CloneReady` and `CloneFailed`. The three SDKs name all six event types and expose `SnapshotId`. A rollback or restore also raises the usual `Written` and `Deleted` events for each key it
changes. See [WEBSOCKETS_API.md](WEBSOCKETS_API.md#notification-messages).

**Metrics and traces.** Captures, rollbacks, restores, clones, schedule runs, and deletes are counted by outcome, with
capture duration and fence stall histograms, the stall limit as a gauge, fence timeouts, clone progress gauges, and the
snapshot count and exclusive bytes. Spans are `pepperx.container_snapshot.capture`, `.rollback`, `.restore`, and
`.clone`. Labels never carry a container or snapshot name. The `pepperx_container_snapshot_*` and `pepperx_clone_*`
instruments are listed in [TELEMETRY.md](TELEMETRY.md#data-types-memory-mode-snapshots-and-backups); they are not the
`pepperx_snapshot_*` instruments, which belong to structured-value snapshot files.

**Grafana.** The `PepperX - Storage` dashboard has a **Snapshots and clones** row. Four alert rules are provisioned
([TELEMETRY.md](TELEMETRY.md#alerts)): a scheduled snapshot failed, a capture fence was not taken within
`Snapshots.MaxCaptureStallMs`, a clone has been copying for more than an hour, and a clone, rollback, or restore failed.

---

## Upgrading

Upgrade every controller before taking snapshots. The capture fence works only if every writer takes it, and a
controller from before 0.6.0 does not. So a controller refuses to take a snapshot, a safety snapshot, or the implicit
snapshot of a live clone while the `nodes` table shows a live peer (one that sent a heartbeat within
`Cluster.NodeDeadAfterSeconds`) on an older version. The request answers `409 ClusterUpgradeRequired`:

```json
{
  "Error": "ClusterUpgradeRequired",
  "Message": "Node 'nod_...' runs PepperX 0.5.0, older than 0.6.0; upgrade every node before taking a snapshot.",
  "StatusCode": 409
}
```

**Never start a controller from before 0.6.0 on the database once a snapshot exists.** It does not know that snapshots hold
payloads, so when it overwrites or deletes an object that a snapshot also holds, it destroys the file, and the snapshot
can no longer give that object back. No check stops it: the one above runs only when a snapshot is taken.

The check is cached for five seconds. Reading, restoring from, and deleting existing snapshots are not affected.
Schema migrations 20 (the snapshot tables) and 21 (their search catalogs) are additive, and are applied by the first 0.6.0 controller to start
([OPERATIONS.md](OPERATIONS.md#upgrading)). Warden 0.6.0 adds its ownership tables in its own migration 4.

Migration 44 records which folders each snapshot holds, for NFS and SMB. For snapshots taken before it, that is the root folder and
folders that were made explicitly.

Migration 46 records which snapshots have a complete manifest. After the upgrade the `SnapshotManifests` job goes through all
snapshots once: it writes the manifests that lack pieces, and only marks the others, among them all string and structured-value
snapshots of 0.6.0 that have a manifest. Nothing has to be done for it. The job first runs within
five minutes of the start, and `GET /v1.0/admin/jobs?kind=SnapshotManifests` shows it; a run that found nothing to do is removed after
an hour. Until it has gone through all snapshots, a rebuild can miss files of old ones. A manifest that cannot be written is tried again
every 300 seconds, with the warning `could not bring the manifest of snapshot ... up to date` in the log each time.
The manifests of snapshots that a controller of an earlier version takes during a rolling upgrade are written again too.

---

## Errors

| `Error` | HTTP | Meaning |
|---|---|---|
| `SnapshotNotFound` | 404 | The container has no snapshot with that name or identifier, or no snapshot has that identifier |
| `SnapshotNotReady` | 409 | The snapshot is not `Ready`: wait for a capture, or delete a `Failed` snapshot and take another |
| `SnapshotLimitReached` | 409 | The container already keeps `Snapshots.MaxPerContainer` manual and scheduled snapshots; delete one or raise the limit |
| `SnapshotsDisabled` | 409 | `Snapshots.Enabled` is false; turn it on with `PUT /v1.0/admin/settings` `SnapshotsEnabled` |
| `CloneInProgress` | 409 | A clone is still copying from the snapshot being deleted |
| `CloneFailed` | 409 | A clone with `Wait: true` ended `Failed`; `Context.Clone` holds the record. Delete the partial container and clone again |
| `ClusterUpgradeRequired` | 409 | A live peer runs an older version; upgrade every node |
| `CaptureTimeout` | 503 | Writers did not pause within `Snapshots.MaxCaptureStallMs` after `Snapshots.CaptureAttempts` tries; retry after `Retry-After`, or raise the setting |
| `Conflict` | 409 | The name is taken by a snapshot that is not `Failed`; a container with the clone's name exists; the snapshot being deleted is being rolled back to or restored from; or a snapshot was deleted while it was being read, and the operation stopped part way |
| `NotFound` | 404 | The snapshot does not hold the key (or it has expired), or the container is not a clone |
| `InsufficientStorage` | 507 | Memory mode: the copies do not fit in `MaxMemoryBytes` |
| `BadRequest` | 400 | A bad name, expiry, cron, keep rule, or page; more than 1000 keys; a restore with no selector; or a rollback to a snapshot of an earlier container with the same name |

S3 and RESP report the same conditions in their own terms ([S3_API.md](S3_API.md#snapshots),
[RESP_API.md](RESP_API.md#reading-a-snapshot-pepperxsnapshotselect)).

---

## See also

- [`REST_API.md`](REST_API.md#snapshots-and-clones): every snapshot route, record, and error
- [`ARCHITECTURE.md`](ARCHITECTURE.md#snapshots-and-clones): where snapshot metadata lives, and diagrams of capture,
  clones, rollback, and rebuild
- [`BACKUPS.md`](BACKUPS.md): backups and extent references
- [`VERSIONING.md`](VERSIONING.md): object versioning
- [`MEMORY_MODE.md`](MEMORY_MODE.md): memory accounting and limits
- [`WARDEN.md`](WARDEN.md#snapshots-and-clones): permissions, ownership, and audit
- [`TELEMETRY.md`](TELEMETRY.md): metrics, dashboards, and alerts
