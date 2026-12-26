# PepperX Backups

A PepperX backup is a record in the metadata database that names every extent the backed-up objects
were made of at one point in time. Taking a backup copies no payloads. While a backup exists, the
extents it names are kept on the storage nodes even after their objects are deleted, replaced, expired, or flushed,
so the backup can be restored byte for byte later.

Backups are a Durable-mode feature. A Memory-mode controller refuses them (see [Memory mode](#memory-mode)).

This document covers PepperX v0.6.0, which is alpha software. The design is decision D37 in
[`archive/V020_PLAN.md`](../archive/V020_PLAN.md).

---

## Contents

- [What a backup protects against](#what-a-backup-protects-against)
- [How it works](#how-it-works)
- [Extent states and references](#extent-states-and-references)
- [Taking a backup](#taking-a-backup)
- [Listing, reading, and deleting](#listing-reading-and-deleting)
- [Restoring](#restoring)
- [Restoring into a fresh database](#restoring-into-a-fresh-database)
- [Versioned containers](#versioned-containers)
- [WebSockets and MCP](#websockets-and-mcp)
- [Settings](#settings)
- [Retention](#retention)
- [Cleanup](#cleanup)
- [Statistics, metrics, and events](#statistics-metrics-and-events)
- [Memory mode](#memory-mode)
- [Limitations and recorded deviations](#limitations-and-recorded-deviations)
- [See also](#see-also)

---

## What a backup protects against

A backup recovers from mistakes: a deleted container, an overwritten or deleted key, a bad bulk
update, a flushed database. It lives on the same storage nodes and in the same PostgreSQL database as the
data it protects. Losing a disk or a machine is the concern of the [protection policy](STORAGE.md#protection-policies), not of a
backup. To survive the loss of everything, copy the volumes as described in [OPERATIONS.md](OPERATIONS.md#backups).

**Backups or snapshots.** A [container snapshot](SNAPSHOTS.md) also holds payloads by reference at one instant, using the
same capture fence and extent references. Unlike a backup, a snapshot covers one container, always includes its
noncurrent versions, can be read in place over every protocol without a restore, can be rolled back to (after a safety
snapshot) or cloned into a new container, can be kept on a schedule with keep rules, and works in Memory mode. A backup
is the tool for the whole node at one instant, and for an export of every object's record in a file of its own.

---

## How it works

Strings in PepperX are stored as immutable extents, which [storage nodes](STORAGE.md) keep as files, and structured values (hashes, lists, JSON
documents, and the other types in [`DATA_TYPES.md`](DATA_TYPES.md)) live in PostgreSQL member tables
with periodic snapshot extents. A backup:

1. creates a record in the `backups` table in state `Creating`;
2. fixes its point in time: a `REPEATABLE READ` transaction takes its snapshot of the database. A container backup
   first holds the container's writers back for at most `Snapshots.MaxCaptureStallMs` (the capture fence that
   [container snapshots](SNAPSHOTS.md) use), so the point in time falls between writes;
3. in that transaction, references the extent of every live string in scope, and for each structured value its
   current snapshot extent if that snapshot holds the version the transaction sees, or writes a new snapshot of
   that version first and references it once the transaction ends;
4. writes a metadata export (each object's key, labels, tags, metadata object, content type, expiry,
   and extent, and for a string its user metadata, content headers, checksum, part layout, and file attributes; for a
   version stored inline, its bytes, and for a piece-list version, its piece list with each data extent's file)
   to an extent of its own on the storage nodes, under the default protection policy. The backup's `ExportLocation` is
   `backups/<backup id>`. A key
   that is valid UTF-8 is written as `Key`; any other key as `"Key": null` plus `KeyBase64`, its bytes
   in base64, so a restore (including `rehydrate --from-backup`) recreates binary keys exactly;
5. moves the record to `Completed`.

The references are rows in `backup_extents (backup_id, extent_id)`:

- `backup_id` references `backups` with `ON DELETE CASCADE`, so deleting a backup releases its
  references;
- `extent_id` references `extents` with `ON DELETE RESTRICT`, so the database itself refuses to drop
  an extent a backup still needs.

Whether an extent is referenced is computed when it matters, with indexed `EXISTS` checks against
`backup_extents` and against rows restored from it. No reference count is stored, so nothing can drift
after a crash.

A restore creates new live objects that point at the same extents. Restoring copies no payloads
either.

---

## Extent states and references

Every extent row has a state. Only `Active` rows are visible to reads, listing, search, and counters;
the others say why a file exists.

| State | Meaning |
|---|---|
| `Active` | The live value of an object. One per container and key. |
| `Deleting` | Tombstoned. In-flight reads drain, then the reclaimer destroys it (or retains it). |
| `Pending` | A write intent, recorded before the file is written. The committing transaction makes it live. |
| `Retained` | No longer live, but a backup (or an object restored from one) still references it. The file is kept. |
| `Snapshot` | The current snapshot of a structured value. A superseded snapshot becomes `Retained` if a backup references it, and is reclaimed otherwise. |
| `Noncurrent` | A superseded string version in a [versioned container](VERSIONING.md): readable by version ID only, and a live file, never reclaimed until the version is permanently deleted. |
| `DeleteMarker` | A delete marker in a versioned container. A row with no file. |

**Write intents.** Every extent file write (a string, a completed multipart upload, a structured-value
snapshot) first records a `Pending` row naming the file. The transaction that commits the value
promotes the row. A write that never commits (a crash, an aborted transaction) leaves the `Pending`
row, and the `extent-cleanup` schedule reclaims it and its file after `Storage.PendingExtentTimeoutSeconds`. So every
file PepperX writes has a row that names it, and a file is never judged garbage because a row is
missing.

**One place destroys files.** Deleting, replacing, expiring, flushing, or deleting the container of an
object all end in the same reclaim step. It locks the extent row, checks for references, and then
either destroys the file and the row together or marks the extent `Retained`. A backup reference
takes a lock on the same row through its foreign key, so a reference cannot appear while a file is
being destroyed.

**Retained extents** are invisible everywhere except the backup statistics. When the last reference
goes (the backup is deleted, or retention removes it), the next reclaim or `extent-cleanup` pass destroys the
file.

**Snapshots** are one immutable extent row per snapshot of a structured value, with
`source_extent_id` naming the live value. A backup references the snapshot as of its point in time,
so later changes to the value never change what the backup holds.

**Restored rows share files.** A string restored at its own key gets its own `Active` row whose
`file_extent_id` names the extent that owns the file. That owner cannot be dropped while a row shares
its file (`ON DELETE RESTRICT`), and it stays `Retained` until the last sharing row goes. A file that
only backups need is marked as deleted, so that a rebuild from files skips it. A file that a row shares
is never marked: a restore removes the mark before the object goes live.

Read leases and the delete drain work as before: a reader holding a lease keeps the file readable
until it finishes, whatever happens to the row.

---

## Taking a backup

### `POST /v1.0/backups`

```bash
# One container
curl -X POST http://127.0.0.1:8000/v1.0/backups \
  -H 'Content-Type: application/json' \
  -d '{"Name":"before-cleanup","Container":"documents","RetentionDays":7}'

# The whole node (every container)
curl -X POST http://127.0.0.1:8000/v1.0/backups \
  -H 'Content-Type: application/json' -d '{"Name":"nightly"}'
```

| Field | Default | Meaning |
|---|---|---|
| `Name` | the backup id | Up to 256 characters |
| `Container` | none, so all containers | The container to back up |
| `RetentionDays` | `Backups.RetentionDays` | Days to keep this backup; `0` keeps it until deleted. Negative is `400`. |
| `IncludeVersions` | `false` | Also capture every noncurrent version and delete marker of a versioned container. Without it, a backup holds current objects only. See [Versioned containers](#versioned-containers). |

The request waits until the backup completes and answers `201` with the record. With `?async=true` it
answers `202` at once with the record in state `Creating`; read it to follow `Progress`.

```json
{
  "Id": "bkp_01JEXAMPLE",
  "Name": "before-cleanup",
  "Scope": "Container",
  "ContainerId": "ctr_01JEXAMPLE",
  "ContainerName": "documents",
  "State": "Completed",
  "NodeId": "node1",
  "CreatedUtc": "2026-12-06T10:00:00.000Z",
  "CompletedUtc": "2026-12-06T10:00:02.140Z",
  "ExpiresUtc": "2026-12-13T10:00:00.000Z",
  "ObjectCount": 1820,
  "TotalBytes": 73400320,
  "ExtentCount": 1820,
  "PlannedObjects": 1820,
  "ProcessedObjects": 1820,
  "Progress": 100,
  "ExportLocation": ".backups/bkp_01JEXAMPLE.json",
  "Error": null,
  "LastUpdateUtc": "2026-12-06T10:00:02.140Z"
}
```

| Field | Meaning |
|---|---|
| `Scope` | `Container` or `Node` |
| `State` | `Creating`, `Completed`, or `Failed` |
| `CreatedUtc` | When the backup started; the point in time it captures is shortly after |
| `ExpiresUtc` | When retention deletes it, or `null` to keep it until deleted (or pushed out by `Backups.MaxBackups`) |
| `TotalBytes` | String payload bytes plus structured snapshot bytes |
| `PlannedObjects`, `ProcessedObjects`, `Progress` | Progress while `Creating` (0 to 100) |
| `Error` | Why a `Failed` backup failed |

A backup of a missing container is `404`. A backup that fails releases its references and keeps its
record in state `Failed` so the error can be read.

**A backup is a job.** Taking, restoring, and deleting a backup run as `Backup`, `Restore`, and `BackupDelete` jobs
([JOBS.md](JOBS.md)); `PlannedObjects`, `ProcessedObjects`, and `Progress` come from the job. If the controller dies, another one
takes the job over: a backup that had not captured its scope yet captures it then, and it is `Completed` only once its
export is written. Retrying the job of a `Failed` backup takes it again. A client that disconnects does not stop a backup or a restore;
cancel the job. A cancelled backup is `Failed` and holds nothing.

---

## Listing, reading, and deleting

### `GET /v1.0/backups`

Lists backups newest first.

| Query | Meaning |
|---|---|
| `maxResults` | 1 to 1,000 (default 100); anything else is `400` |
| `continuationToken` | Token from the previous page |
| `container` | Only backups of this container |

The response is the usual enumeration page (`Objects`, `ContinuationToken`, `EndOfResults`,
`TotalRecords`, `RecordsRemaining`), with backup records in `Objects`.

### `GET /v1.0/backups/{id}`

Returns one record, including progress. Unknown id: `404`.

### `DELETE /v1.0/backups/{id}`

Deletes the record, its references (by cascade), and its export, then reclaims at once every
`Retained` extent that nothing else references. Answers `204`. Unknown id: `404`. A backup that is
still being taken: `409 Conflict`.

---

## Restoring

### `POST /v1.0/backups/{id}/restore`

```bash
# Into the original containers
curl -X POST http://127.0.0.1:8000/v1.0/backups/bkp_01JEXAMPLE/restore \
  -H 'Content-Type: application/json' -d '{}'

# Into a new container, leaving the original alone
curl -X POST http://127.0.0.1:8000/v1.0/backups/bkp_01JEXAMPLE/restore \
  -H 'Content-Type: application/json' -d '{"TargetContainer":"documents-restored"}'

# One container out of a whole-node backup, replacing everything in it
curl -X POST http://127.0.0.1:8000/v1.0/backups/bkp_01JNIGHTLY/restore \
  -H 'Content-Type: application/json' \
  -d '{"SourceContainer":"documents","ClearTarget":true}'
```

| Field | Default | Meaning |
|---|---|---|
| `TargetContainer` | none | Restore into this container, created if missing. Without it, each object goes back to the container it came from. |
| `SourceContainer` | none | For a backup of all containers, restore only this container (by its name at backup time). Unknown name: `400`. |
| `ClearTarget` | `false` | Delete every object in each target container first, so it holds exactly the backup's objects. |
| `Functions` | `Append` | Function libraries of a backup of all containers. `Append` adds them, and answers `409` and restores nothing when a library or function of the same name has other code. `Replace` replaces libraries of the same name, `Flush` deletes the existing ones first, and `Skip` leaves them alone. Not used with `SourceContainer` or `TargetContainer`. |

A backup of all containers that holds more than one container can be restored into a `TargetContainer` only
with `SourceContainer` naming one of them; otherwise `400`.

What a restore does:

- Each object becomes the live object at its key in the target container, replacing whatever is live
  there now.
- A string restored at the key it came from shares the backed-up extent file, and no bytes are copied.
  In another container it gets a file of its own, because the header of a file names its container and
  key, and a rebuild from files goes by that. Such a restore takes time and disk space for the copies.
  The same holds in a versioned container when the key already has that version or a newer one.
- A structured value is rebuilt from its snapshot into new member rows, and gets a snapshot file of its
  own at once.
- Labels, tags, content type, creation time, and expiry come from the backup. So do a string's user
  metadata (`x-amz-meta-*`), content headers (`Content-Disposition`, `Content-Encoding`,
  `Content-Language`, `Cache-Control`, `Expires`), checksum, and multipart part layout, so a restored
  S3 object answers part reads and reports the checksum it was uploaded with. Structured values have
  none of these. An object whose expiry has passed since the backup is skipped and counted in
  `ExpiredSkipped`.
- Containers that no longer exist are re-created with their identifier and settings; their RESP
  database index is restored only if no other container has claimed it since.

**Backups taken before these fields existed.** The per-object fields above arrived with schema
migration 9 in 0.3.0. A backup taken by an earlier build has no such fields in its export, and it
still restores: each object comes back with them empty (no user metadata, no content headers, no
checksum, no part layout), exactly as an object written before the migration reads. Nothing about
the restore fails or warns. The same holds for `rehydrate --from-backup` with an older export, and for
`rehydrate --mode Rebuild` over extent files written before the migration, whose headers carry no
fields.

Only a `Completed` backup can be restored; any other state is `409 Conflict`. A backup whose export
file is missing from storage is `409` too.

```json
{
  "BackupId": "bkp_01JEXAMPLE",
  "ObjectsRestored": 1820,
  "StructuredRestored": 42,
  "ExpiredSkipped": 3,
  "Failed": 0,
  "BytesRestored": 73400320,
  "Registered": false,
  "Containers": [ "documents-restored" ],
  "Warnings": [],
  "DurationMs": 812.4
}
```

`Failed` counts objects that could not be restored, each described in `Warnings` (up to 1,000 lines).
`Registered` is true when the database had no record of the backup and it was registered from its
export first.

Each restored object publishes a `Written` event, and the restore publishes one `BackupRestored`
event.

**Export format versions.** The export starts with `FormatVersion`. Version 2 (0.7.0) adds the
`InlineContent` (base64) of a version stored inline, the `Pieces` of a piece-list version (each
piece's object offset, length, data extent, extent offset, CRC-32C, and file location), and `Posix`
(file attributes) to the object records; the backup references the data extents through the version
rows, and a registration from the export adds them as `Retained`. A version 1 export, from an earlier
build, still restores: whole-object versions as before, and inline or piece-list versions through
their rows in the database that took the backup. Into a database that never saw them, those are
skipped with a warning and come back from the object manifests (see [`STORAGE.md`](STORAGE.md#object-content-and-manifests)).
Version 3 (0.7.0) adds `Links` to the record of a file with more than one name (hard links): its other names, as full
keys. Every version 2 record already carries the object's `ObjectId`.

**What a restore brings back of a file (format 3).** A restore gives each restored object the record's object ID when
that ID is free in the target, so a restore in place over the original (`ClearTarget`, or after the originals were
deleted) brings back the same object IDs, and a restore beside the live originals (another `TargetContainer`) gives
new ones. The file attributes (`Posix`: mode, owner, group, times) come back with each object. A symbolic link comes
back as a link (its target is its content, as everywhere). A file with hard links comes back as one object under all
of its names. Version 1 and 2 exports restore unchanged: their objects get object IDs, default file attributes where
the record has none, and one name each.

---

## Restoring into a fresh database

The export on the storage nodes holds everything a restore needs beyond the files themselves. If the
database is lost or replaced by an older copy, a backup can still be restored as long as the storage nodes
have the data.

From the command line, with the controller's settings file. If the controller keeps the data itself, stop it first, because it has its volume
locked:

```bash
dotnet PepperX.Server.dll rehydrate --from-backup bkp_01JNIGHTLY
dotnet PepperX.Server.dll rehydrate --from-backup bkp_01JNIGHTLY --clear
```

It registers the backup from its export when the database has never seen it (adding its extent rows as
`Retained`), restores every object into the container it came from, prints the restore result as JSON,
and exits with `0` when nothing failed and `1` otherwise. `--clear` empties each restored container
first, as `ClearTarget` does.

Over REST, the same thing:

```bash
curl -X POST http://127.0.0.1:8000/v1.0/admin/rehydrate \
  -H 'Content-Type: application/json' \
  -d '{"FromBackup":"bkp_01JNIGHTLY","ClearTarget":true}'
```

The response is the restore result above instead of a rehydration report.

`rehydrate --mode Rebuild` (rebuilding the database from the storage nodes alone) restores live objects
only. It does not bring back objects whose extents are `Retained`; use `--from-backup` for those.
Keys deleted shortly before the database was lost can come back, because their files may still have been there. After a large
`FLUSHDB` that can be all of its keys: see [Persistence and recovery](OPERATIONS.md#persistence-and-recovery).
In a versioned container it also rebuilds noncurrent versions (see
[Versioned containers](#versioned-containers)).

---

## Versioned containers

A container with [object versioning](VERSIONING.md) enabled keeps noncurrent versions and delete
markers alongside its current objects. Backups handle them this way:

- **What is captured.** By default, current objects only, exactly as for an unversioned container.
  With `"IncludeVersions": true` the backup also references every noncurrent version's extent and
  records every delete marker, with its version ID and its place in the key's history. A noncurrent
  structured value (a hash, a list, and so on: these keep every version too) gets a snapshot file of its
  own, recording its version ID, which the backup keeps. No bytes are
  copied in either case. The dashboard's backup dialog calls this "Include all versions".

  ```bash
  curl -X POST http://127.0.0.1:8000/v1.0/backups \
    -H 'Content-Type: application/json' \
    -d '{"Name":"docs-history","Container":"docs","IncludeVersions":true}'
  ```

- **The container record.** Its versioning state and retention settings are part of the backup, so a
  container re-created by a restore comes back with them.
- **Restoring into a versioned container** writes each restored object as a new current version. What
  the key held before the restore becomes noncurrent, so a restore can itself be undone.
- **Restoring a backup taken with versions** into an empty container (a new `TargetContainer`, or with
  `ClearTarget`) recreates each key's versions and delete markers in their original order, with their
  version IDs, noncurrent structured versions included.
- **References.** A backup that references a noncurrent version keeps its file when the version is
  later deleted by ID or by version retention: the extent becomes `Retained`, as for any other extent
  a backup needs.
- **Rehydrate.** Each extent file's header records its version ID, so `rehydrate --mode Rebuild`
  brings back noncurrent versions from their files, in the order in which these were written. Delete markers have no
  file and cannot be rebuilt that way; `rehydrate --from-backup` with a backup taken with
  `IncludeVersions` restores them. Noncurrent structured versions live in the database, not in files of
  their own, so a rebuild does not recover them either: for a key with no current version left, the
  newest structured snapshot file found for it is rebuilt as the current value, and the key's other
  noncurrent structured versions are lost, as delete markers are. Take backups with `IncludeVersions`
  to protect structured history.

---

## WebSockets and MCP

| Action | REST | WebSocket operation | MCP tool |
|---|---|---|---|
| Take | `POST /v1.0/backups` | `BackupCreate` (Body: `Name`, `Container`, `RetentionDays`, `IncludeVersions`; the envelope's `Container` is used when the body names none) | `pepperx_backup_create` (`name`, `container`, `retentionDays`, `includeVersions`) |
| List | `GET /v1.0/backups` (`containers=a,b` for several containers), or `POST /v1.0/backups/enumerate` with the same fields in a JSON body | `BackupList` (Body: `MaxResults`, `ContinuationToken`, `Container`, `Containers`) | `pepperx_backup_list` (`container`, `containers`, `maxResults`, `continuationToken`) |
| Read | `GET /v1.0/backups/{id}` | `BackupRead` (Key: the backup id) | `pepperx_backup_read` (`backupId`) |
| Delete | `DELETE /v1.0/backups/{id}` | `BackupDelete` (Key: the backup id) | `pepperx_backup_delete` (`backupId`) |
| Restore | `POST /v1.0/backups/{id}/restore` | `BackupRestore` (Key: the backup id; Body: `TargetContainer`, `SourceContainer`, `ClearTarget`) | `pepperx_backup_restore` (`backupId`, `targetContainer`, `sourceContainer`, `clearTarget`) |

Every container backup records its container's id and name. `Containers` takes up to 1000 container
names and lists only the backups of those containers, in one call; more than 1000 is a `400`.

The WebSocket and MCP create operations wait for the backup to complete; only REST offers
`?async=true`. Status codes and errors match the REST routes (`BackupCreate` answers `201`,
`BackupDelete` `204`). See [`WEBSOCKETS_API.md`](WEBSOCKETS_API.md) and [`MCP_API.md`](MCP_API.md).

The dashboard has a Backups page, and the C#, Python, and JavaScript SDKs have backup methods.

---

## Settings

```json
{
  "Backups": {
    "RetentionDays": 0,
    "MaxBackups": 0,
    "StaleCreatingSeconds": 900
  },
  "Storage": {
    "PendingExtentTimeoutSeconds": 3600
  }
}
```

| Setting | Default | Range | Meaning |
|---|---|---|---|
| `Backups.RetentionDays` | `0` | 0 to 36,500 | Days a new backup is kept, unless its request says otherwise. `0` keeps it until deleted. Set on each backup when it is created (its `ExpiresUtc`), so changing it does not affect existing backups. |
| `Backups.MaxBackups` | `0` | 0 to 100,000 | Most completed backups kept; the oldest beyond it are deleted. `0` for no limit. |
| `Backups.StaleCreatingSeconds` | `900` | 60 to 86,400 | A backup in `Creating` with no progress for this long and no job (an older version was taking it) is marked `Failed`. |
| `Storage.PendingExtentTimeoutSeconds` | `3600` | 60 to 604,800 | How long a write intent may stay uncommitted before it is reclaimed with its file. Must be longer than any write can take. |

Values outside a range are clamped. These settings are read from the settings file at startup.

---

## Retention

The `backup-retention` schedule deletes completed backups whose `ExpiresUtc` has passed,
then the oldest completed backups beyond `Backups.MaxBackups`. Each deletion releases references
exactly as `DELETE /v1.0/backups/{id}` does and publishes `BackupDeleted`.

---

## Cleanup

Schedules do the cleanup, each as one job for the cluster every `Cluster.JanitorIntervalSeconds`:

- `extent-cleanup` reclaims `Pending` rows older than `Storage.PendingExtentTimeoutSeconds` and their files (a write
  that committed has already consumed its intent, so it is never touched);
- `extent-cleanup` also reclaims `Retained` extents whose last reference has gone;
- `backup-retention` runs retention.

Each controller refreshes the reference figures for the statistics and gauges itself.

Once an hour, `unreferenced-files` lists extents that the database has shards of but no row for. They are logged at Warn and
counted in the `pepperx.storage.unreferenced_files` and `pepperx.storage.unreferenced_bytes` gauges. `rehydrate --mode Verify` lists
them, and `rehydrate --mode Repair` adopts them. Files on a storage node that the database does not know at all are counted apart, in
`OrphanShards` of the storage health. PepperX deletes neither by itself, because the database may be an older copy:
[STORAGE.md](STORAGE.md#files-without-a-database-record) says how to look at them and purge them.

---

## Statistics, metrics, and events

`GET /v1.0/admin/stats` has a `Backups` section:

| Field | Meaning |
|---|---|
| `Applicable` | `false` on a Memory-mode controller, with every count `0` |
| `BackupCount`, `CompletedBackups` | Backups in any state, and completed ones |
| `LastBackupUtc` | Completion time of the newest completed backup |
| `ReferencedExtents` | Distinct extents referenced by at least one backup |
| `RetainedExtents`, `RetainedBytes` | Extents kept only because a backup or a restored object references them |
| `PendingExtents` | Write intents not yet committed |
| `SnapshotExtents` | Current structured-value snapshot extents |
| `UnreferencedFiles`, `UnreferencedBytes` | Extents that no row names, and their bytes, as of the last `unreferenced-files` job |

Metrics, exported when telemetry is on (see [`TELEMETRY.md`](TELEMETRY.md)):

| Instrument | Type | Meaning |
|---|---|---|
| `pepperx.backup.duration` | Histogram (s), tagged `pepperx.operation` (`create`, `restore`, `delete`) and `pepperx.status` | Duration of backup operations |
| `pepperx.backup.operations` | Counter, same tags | Operations by kind and outcome |
| `pepperx.backup.bytes` | Counter (bytes), tagged `pepperx.operation` | Bytes captured or restored |
| `pepperx.backup.count` | Gauge | Backups |
| `pepperx.storage.retained_extents`, `pepperx.storage.retained_bytes` | Gauges | Retained extents and their bytes |
| `pepperx.storage.unreferenced_files`, `pepperx.storage.unreferenced_bytes` | Gauges | Extents that no row names (reported, never deleted) |

The Grafana dashboards have a Backups row.

Events published on the event bus (`ObjectEventBus`), with the backup id in `Key`
and `BackupId`, the backup name in `Reason`, and its bytes in `SizeBytes`:

| Event | When |
|---|---|
| `BackupCreated` | A backup completed |
| `BackupDeleted` | A backup was deleted, by request or by retention |
| `BackupRestored` | A backup was restored (each restored object also emits `Written`) |

---

## Memory mode

A Memory-mode controller keeps no extent files, so it has nothing to back up. Every backup route answers
`409 NotSupportedInMode`:

```json
{
  "Error": "NotSupportedInMode",
  "Message": "Backups are not available in Memory mode: a Memory-mode node keeps no extent files. Use a Durable-mode node.",
  "StatusCode": 409
}
```

The WebSocket operations and MCP tools return the same error, `POST /v1.0/admin/rehydrate` (including
`FromBackup`) answers `409 NotSupportedInMode`, and the `Backups` section of the statistics reports
`"Applicable": false`. See [`MEMORY_MODE.md`](MEMORY_MODE.md).

---

## Limitations and recorded deviations

- **The extents-to-containers foreign key is gone.** Migration 7 drops `extents_container_id_fkey`,
  because a backup may reference an extent after its container is deleted. The check moved to insert
  time: a row is made live only if its container exists, so no live row points at a missing container.
- **Restored structured values lose their metadata object.** Labels, tags, and expiry are restored;
  the freeform metadata object of a hash, list, JSON document, or other structured value is not.
  Strings keep theirs.
- ~~**Strings and structured values are captured at slightly different moments.**~~ Fixed in v0.6.0: strings and
  structured values are read in one `REPEATABLE READ` transaction, so a backup shows every object as of one point in
  time. While a backup is `Creating`, no extent in its scope is reclaimed, and `extent-cleanup` releases what was kept once
  it finishes. If the capture meets a conflicting change anyway, it starts over (up to three attempts).
- **A restore holds the export in memory.** Restoring a backup of millions of objects needs memory in
  proportion to its object count.
- **`ExpiredRemoved` in a rehydration report** now means "not restored, file kept": the object had
  expired, so it was not made live, and its file stays for the cleanup and any backup that needs it.
- **A storage-only rebuild does not recover `Retained` objects.** `rehydrate --mode Rebuild` rebuilds
  live objects only; use `rehydrate --from-backup` to bring back what a backup holds.
- **Backups share the storage.** A backup and its data are on the same storage nodes and in the same
  database; copy the volumes for disaster recovery.
- **Durable mode only.** See [Memory mode](#memory-mode).

---

## See also

- [`REST_API.md`](REST_API.md): the backup and rehydrate routes in the full API reference
- [`DATA_TYPES.md`](DATA_TYPES.md): structured values and their snapshots
- [`VERSIONING.md`](VERSIONING.md): object versioning, and its noncurrent versions and delete markers
- [`SNAPSHOTS.md`](SNAPSHOTS.md): container snapshots, rollback, and clones
- [`MEMORY_MODE.md`](MEMORY_MODE.md): why Memory mode refuses backups
- [`TELEMETRY.md`](TELEMETRY.md): metrics and dashboards
- [`STORAGE.md`](STORAGE.md): how extents are kept and protected
- [`OPERATIONS.md`](OPERATIONS.md#backups): copying volumes for disaster recovery
