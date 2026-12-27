# FP1 code map: how PepperX stores an object before the unified storage model

This map was written before any FP1 change, against `feature/v0.7.0` at `2f28a936`. It is for reviewers of FP1
(archive/FILE_PROTOCOLS_PLAN.md, "Unified storage model"). Each statement names the file and symbol it rests on. Paths are
under `src/PepperX.Core/` unless they say otherwise.

## 1. An object version is one row in `extents`

- **Schema.** `extents` is created by migration 1 (`Database/Postgresql/PostgresqlMigrations.cs`, `All()`), and
  later migrations add columns to it:
  - v4: `md5` and `etag`.
  - v6: `expires_utc`.
  - v7: `value_type`, `version` (the key's change counter), `member_count`, `member_bytes`, `snapshot_utc`,
    `source_extent_id` and `file_extent_id`.
  - v8: `version_id`, `version_seq`, `is_delete_marker` and `noncurrent_since_utc`.
  - v9: the S06 content headers, the checksum, `extent_user_metadata` and `extent_parts`.
  - `BinaryKeyColumns`: `object_key` became `bytea`.
  The latest migration is v21.
- **One row per version, one file per row.** A row names its payload with `storage_driver` and `storage_location`
  (`Models/Extent.cs`). A string's bytes live in exactly one extent file, written once and never modified. A row that
  shares another row's file (a restore from a backup or snapshot into the same key) sets `file_extent_id` to the owner.
  A structured value (hash, list, set, sorted set, stream, JSON, and so on) keeps its members in child tables
  (`hash_fields`, `list_items` and the rest, all `ON DELETE CASCADE`). Its file is at most a snapshot.
- **State machine** (`Enums/ExtentStateEnum.cs`):
  - `Active`: at most one row per `(container_id, object_key)`, enforced by `ux_extents_active_key`.
  - `Pending`: an intent row written before the file (D37), so no file ever exists without a row.
  - `Deleting`: a tombstone, which drains reads and is then reclaimed.
  - `Retained`: kept only because something references it.
  - `Snapshot`: a structured value's current snapshot file.
  - `Noncurrent` and `DeleteMarker`: versioned containers.
- **Columns read and written in one place.**
  - Rows are inserted only by `PostgresqlExtentMethods.InsertExtentAsync`, through the SQL in
    `ExtentReferenceQueries.InsertExtent` and `PromotePending`. The one exception is
    `StructuredVersionQueries`, which restores structured versions.
  - Intent rows are inserted by `ExtentReferenceQueries.InsertPending`, called from
    `PostgresqlExtentMethods.RecordPendingAsync`.
  - Every read projects `PostgresqlExtentMethods.Columns` (or `PrefixColumns()`) and builds the model in
    `Converters.ReadExtent`. Each column is guarded by `HasColumn`, so a projection that omits a column leaves the
    model's default in place.
- **Identity today.** The only stable identities are the key and `version_seq`, which orders the versions of a key.
  The extent id changes on every write. `version` is a per-key change counter that continues across overwrites
  (`PostgresqlExtentMethods.NextVersion`). It is raised by every write, in-place change, expiry change and metadata
  update, which is the NFSv4 change attribute's contract.
- **No POSIX attributes, no inline content, no piece list.** The extent header (`Storage/Format/ExtentHeader.cs`) is
  JSON inside every shard trailer, written by `ExtentShardWriter.FinishAsync`. A field added with
  `[JsonIgnore(WhenWritingNull)]` is skipped by older readers.

## 2. Writes: `Services/ObjectWriteService.cs`

`WriteAsync` is the whole-object write that S3 `PutObject`, REST, WebSockets, MCP, and multipart completion use. It
runs these steps in order:

1. `RequireContainerAsync`, then key, label, tag, metadata and attribute validation, then `ResolveExpiryAsync`.
2. `BuildHeader` creates the header. The extent id and the version id (when versioning is enabled) are generated up
   front.
3. `RecordIntentAsync` writes the `Pending` row on a separate pool (`_IntentSource`, `synchronous_commit` off).
4. `_Storage.WriteAsync(header, stream)` streams the payload to storage nodes in one pass. The driver computes
   SHA-256 and MD5 and returns an `ExtentWriteResult`. An optional `BoundedCaptureStream` tees the payload into the
   container cache.
5. `ReplaceWithRetryAsync` calls `PostgresqlExtentMethods.ReplaceWithResultAsync`, or `CreateAsync` for no-overwrite
   writes. That method runs one transaction:
   1. `LockKeyAsync` takes the key's advisory lock, evaluates the write condition, and reads the versioning state.
   2. When the container is unversioned, the old `Active` row is tombstoned. When it is versioned,
      `PostgresqlVersioning.RetireAsync` makes it `Noncurrent`.
   3. `InsertExtentAsync` promotes the intent row.
   4. `AdjustCountersAsync` updates the container counters.
6. `FinishOldExtent` sends every replaced row to `ObjectDeleteService.FinishTombstonedAsync` (drain, then reclaim) in
   the background.
7. The cache and `ObjectEventBus` are updated.

Related write paths:
- **Structured values.** `WriteStructuredAsync` goes through the data-type engine
  (`Database/Postgresql/Engine/PostgresqlEngineSession`, `Memory/MemoryDataTypeEngine`). RESP `APPEND` and `SETRANGE`
  read the whole string and rewrite it (`PostgresqlDataTypeEngine.Strings.cs`).
- **Metadata updates.** `UpdateMetadataAsync` and `RewriteMetadataAsync` write a new extent with the same bytes (a
  copy). A versioned container keeps the version id (`RewritesCurrentVersion`).
- **Staged writes.** `StageAsync` and `CompleteStaged` are used by transactions and scripts.

## 3. Reads: `Services/ObjectReadService.cs`

- `ReadAsync` calls `ReadCurrentAsync`, which goes to `ReadWithCacheAsync` when the container cache is on, or to
  `ReadUncachedAsync`:
  - In Local delete-coordination mode it calls `ReadLocalAsync`, which takes the local key read lock.
  - Otherwise it calls `ReadClusterAsync`. Reads up to `Cluster.LeaseFreeReadMaxBytes` (256 KiB) are buffered without
    a lease (`OpenBufferedAsync`). Larger reads take a read lease on the row
    (`ReadLeases.AcquireForActiveExtentAsync`), renewed by a timer.
- `ReadVersionAsync` calls `ReadVersionedAsync`, which does the same for a version id.
- **The single choke point for payload bytes is `OpenStoredAsync(extent, offset, count)`:**
  - A structured value returns an empty payload with a synthesized header.
  - A range read calls `IExtentStorageDriver.OpenReadRangeAsync(extent.StorageLocation, start, length)`.
  - A whole read calls `OpenReadAsync(location, VerifyChecksumOnRead)`.
  - `OpenPayloadAsync` then reconciles the size and hash with the header (Memory mode in-place changes), and
    `TakeHeaderAttributes` takes the S06 attributes from the file header.
- `RecordMissingMd5InBackground` backfills MD5 for rows written before MD5 existed by reading the whole file.
- **Every protocol reads through this service.** The S3 handler (`PepperX.Server/Api/S3/S3ProtocolHandler.cs`), the
  REST routes, the WebSocket and MCP handlers, and RESP `GET` all use it; RESP `GET` goes through the engine for
  strings.
- **Snapshot reads do not use this service.** `SnapshotService.OpenStringAsync` opens `record.StorageLocation` from
  the snapshot entry's JSON record.

## 4. Multipart, CopyObject, versioning

- **Multipart** (`Services/MultipartUploadService.cs`). Parts are staged blobs, not extents (`multipart_parts.storage_location`,
  `IExtentStorageDriver.WritePartAsync`). `CompleteAsync` claims the upload, wraps the parts in a `ConcatReadStream`,
  and copies them into one new extent through `ObjectWriteService.WriteAsync`. It then deletes the parts and records
  their layout in `extent_parts`.
- **CopyObject** (`S3ProtocolHandler.ObjectCopyAsync`) reads the source through `ObjectReadService` and writes a new
  extent with `ObjectWriteService.WriteAsync`. It copies bytes. `UploadPartCopyAsync` copies bytes into a staged part.
- **Versioning** (`Database/Postgresql/PostgresqlVersioning.cs`). `RetireAsync` turns the prior current row into
  `Noncurrent` and adds delete markers. Noncurrent rows keep their files until `DeleteVersionAsync` or noncurrent
  retention (`VersionRetentionService`, `ClaimNoncurrentForRetentionAsync`) removes them.

## 5. Snapshots, clones, backups

- **Snapshot capture** (`PostgresqlSnapshotMethods.CaptureOnceAsync`) runs a fenced REPEATABLE READ transaction.
  It writes one `snapshot_entries` row per key and version. `extent_id` is the row's own id (FK `ON DELETE RESTRICT`)
  and `record` is a `BackupObjectRecord` JSON that includes `StorageLocation`. Capture is metadata only.
- **Snapshot delete** removes the entries, then `ReleaseRetainedAsync` moves unreferenced `Retained` rows to
  `Deleting`.
- **Clones** (`SnapshotService.CopyAsync` and `BackupService.RestoreRecordAsync`) copy bytes into the clone container
  (`ReplaceWithCopyAsync`). A restore into the same container and key shares the file (`ReplaceSharingAsync`,
  `file_extent_id`).
- **Backups** (`PostgresqlBackupMethods.CaptureOnceAsync`) insert `backup_extents (backup_id, extent_id)` rows (FK
  `ON DELETE RESTRICT`). The export is `BackupExport` with `FormatVersion = 1` and `BackupObjectRecord` objects.
  Restore registers one `Retained` row per file and then shares or copies it.

## 6. Reference accounting, reclaim, janitor

- **The predicate.** `ExtentReferenceQueries.Referenced(id)` is an indexed `EXISTS` over:
  - `backup_extents`;
  - rows that share the file (`file_extent_id`);
  - `snapshot_entries`;
  - a running snapshot capture or backup of the row's container.

  No reference count is stored, so nothing can drift after a crash.
- **Database-enforced references.** `backup_extents.extent_id`, `snapshot_entries.extent_id` and
  `extents.file_extent_id` reference `extents(id)` with `ON DELETE RESTRICT`, so a referenced row cannot be deleted.
- **Tombstone, drain, reclaim.**
  1. A delete or replace marks the row `Deleting`.
  2. `ObjectDeleteService.FinishTombstonedAsync` drains read leases (`DrainAsync`, bounded by
     `DeleteDrainTimeoutSeconds`).
  3. `ExtentReclaimer.ReclaimAsync` calls `PostgresqlBackupMethods.ReclaimAsync`. That locks the row `FOR UPDATE`
     (which conflicts with a reference's key-share lock), then either marks it `Retained` if it is referenced, or
     destroys the file and deletes the row.

  `ReclaimSimpleAsync` is the batch path, using `LockManyForReclaimWhere` and `ReferencedAmong`. It declines any
  referenced row, and any row that shares a file, back to the single path.
- **Shared files.** `ExtentReclaimer.OwnsFile` returns false for a row with `file_extent_id`, so only the owner's file
  is ever destroyed. After a sharing row is deleted, its owner is released (`ReleaseRetainedReturning`).
- **Janitor** (`Services/JanitorService.cs`, `RunOnceAsync` and `ReclaimReferencesAsync`):
  - finishes tombstones;
  - reclaims stale `Pending` intents (`ListStalePendingWhere`, after `Storage.PendingExtentTimeoutSeconds`);
  - runs backup and snapshot maintenance;
  - moves unreferenced `Retained` rows to `Deleting` (`ListUnreferencedRetained`) and reclaims them.
- `TombstoneSweeper` reclaims `Deleting` rows in bulk.

## 7. Rehydration and the extent store (`Services/RehydrationService.cs`)

`RehydrateAsync` runs these steps in order:

1. `_Storage.RebuildAsync` (`ShardRebuilder`) re-adopts `extent_shards` from storage-node inventories and recreates
   `system_extents` rows from shard heads (`SystemKind`). An unknown kind is reported and kept.
2. It reads the container manifests, then the function manifests.
3. It enumerates the non-system extent locations and reads each header. A string becomes an `Active` row
   (`BuildExtent`, `CreateAsync`). When two files claim the same key, the newest `CreatedUtc` wins, but only among rows
   restored in this run (`GiveWayAsync`). Files of versioned containers are grouped and rebuilt as versions
   (`RebuildVersionsAsync`). A structured value is restored from its snapshot file (`RehydrateStructuredAsync`).
4. Snapshots are registered from their manifests, then orphans are removed and counters reconciled.

The loss bound for structured values is `Storage.StructuredSnapshotDelaySeconds` (`docs/DATA_TYPES.md`).

**System extents.** Kinds are `Part`, `BackupExport`, `ContainerManifest`, `FunctionManifest`, `ExpiryRecord` and
`SnapshotManifest`. They are written through `DistributedExtentStorageDriver.WriteSystemAsync` and
`WriteSystemJsonAsync<T>`, and read through `ReadSystemJsonAsync<T>` and `ReadAllSystemJsonAsync<T>`. Each one is a
`system_extents` row `(kind, scope, name, version)` where the highest version is current. They are excluded from the
object scan (`ListLocationsAsync`). This is where FP1 manifest records belong.

## 8. Storage drivers (`Storage/IExtentStorageDriver.cs`)

- The members are: write (whole, or deferred flush), header read, whole read, range read (`OpenReadRangeAsync`),
  delete, expiry records, locations (`ResolveLocation`, `ExtentIdOf`), manifests, system files, parts, rebuild and
  enumeration. Default interface implementations keep older drivers compiling.
- Implementations:
  - `Storage/Distributed/DistributedExtentStorageDriver.cs`, the production Durable driver. It erasure-codes or
    replicates shards to storage nodes, and its location is `containerId/extentId`.
  - `Storage/Memory/MemoryExtentStorageDriver.cs`.
  - `ExtentStorageDriverRegistry`, which routes by `Extent.StorageDriver` through `.For(extent)`.
  - `Test.Shared/Legacy/DiskExtentStorageDriver` (tests only).
- `Storage/ConcatReadStream.cs` concatenates lazily opened streams (multipart completion).

## 9. Memory mode (`Memory/MemoryStore.cs` and `Database/Memory/**`)

- **Data structures.** `MemoryStore` holds containers (`MemoryContainer._Entries`, key to `MemoryEntry`), extents by
  id, tombstones, payload records by location (`_Payloads`) and version chains.
- **Locking.** Single-key work takes the container gate's read side (`MemoryContainerGate`) plus a key stripe
  (`MemoryLockTable`). Scripts, snapshot capture and `FLUSHDB` take the write side.
- **Values.** A `MemoryEntry` owns an `Extent` copy and a `MemoryValue`. For a string that is a `MemoryStringValue`
  over an immutable `MemoryPayload`: segmented, read by `MemoryPayloadStream` without copies.
  `MemoryExtentMethods.Prepare` builds the value from the payload record at `extent.StorageLocation`.
- **Copies of an `Extent`.** `MemoryEntry.ToExtent()` and `MemoryStore.CopyExtent` copy fields one by one. Any new
  `Extent` field must be added to both, or it is dropped on every read.
- **Accounting.** `MemoryAccountant` keeps used, entry and staged bytes. `EntryBaseBytes` charges key, labels, tags,
  the metadata object and `ObjectAttributes.AccountedBytes()`. `MemoryStore.ReserveBytes` evicts or refuses.
- **Ownership.** No reference counts: a payload record is owned by at most one entry, and readers keep the immutable
  payload, so an open stream survives a delete.
- **Snapshots** share the immutable payload but charge it again. Clones and restores rewrite bytes. Backups and
  rehydration are refused in Memory mode (`NotSupportedInModeException`).

## 10. Cluster version gates

There is no general feature flag. Instead:
- `nodes.version` is written by every controller's heartbeat (`PostgresqlNodeMethods.UpsertHeartbeatAsync`, with the
  value `Constants.ProductVersion`).
- `SnapshotService.RequireCurrentPeersAsync` refuses with `ClusterUpgradeRequired` while a live peer reports an older
  version.
- Storage nodes must speak a compatible protocol (`StorageCluster.CanSpeakWith`). Storage nodes treat shards as opaque
  bytes, so they never interpret object content.

## 11. What FP1 changes, mapped to the places above

| FP1 task | Where |
|---|---|
| FP1.1 schema | A new migration after v21: `object_id`, POSIX attributes, `inline_content`, `piece_count` on `extents`; `content_pieces`; container chunk size and name case; node capabilities. Read in `Converters.ReadExtent`, written in `InsertExtent`, `InsertPending`, `PromotePending`. |
| FP1.2 fast path | A row with `piece_count = 0` and no inline content is read and written exactly as in sections 2 and 3. No piece rows. |
| FP1.3 content abstraction | `ObjectReadService.OpenStoredAsync` resolves inline, single extent, or piece list. A new commit path in `ObjectWriteService` writes a piece list. |
| FP1.4 references | `content_pieces.extent_id` with `ON DELETE RESTRICT`. `Referenced()` gains a `content_pieces` clause, and reclaim releases the extents a destroyed row referenced (section 6). |
| FP1.5 manifests | A new system extent kind, written per piece-list commit with checkpoints and replayed by a new rehydration step (section 7). |
| FP1.6 attributes | Defaults resolved at write from container settings and `Files.*`. Exposed on REST, S3 headers, MCP. |
| FP1.7 gate | Controllers report capabilities in `nodes`. Multi-piece and inline content are refused until every live controller reports the capability (section 10). |
| FP1.8 Memory | `MemoryEntry`, `MemoryStore.CopyExtent`, `MemoryExtentMethods.Prepare`, accounting (section 9). |
