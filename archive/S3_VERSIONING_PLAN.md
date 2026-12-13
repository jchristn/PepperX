# PepperX Object Versioning Plan

Status: **Done** (archived 2026-12-13). Was: **Approved for execution** (drafted 2026-12-11). Product decisions D1 to D4 were made by the maintainer on
2026-12-11. Work happens on `feature/versioning`.

Today a PepperX key has exactly one addressable value. An overwrite or a delete makes the previous extent `Deleting`
(or `Retained`, when a backup references it) and it is gone from every protocol. Amazon S3 versioning keeps every
version of an object, turns a delete into a recoverable *delete marker*, and lets a client read, restore, or permanently
remove any version by its version ID. Backup tools, sync tools, compliance workflows, and "undo" features in
applications are built on it.

This plan adds versioning to PepperX as a per-container setting, with Amazon S3 semantics on S3 and the same model on
every other protocol, because PepperX is one namespace (an object written over RESP is the same object over S3). It
covers the storage engine in both modes, S3, REST, WebSockets, MCP, RESP, backups, analytics, Warden and its RBAC,
both dashboards, the three SDKs, both Postman collections, the client test scripts, documentation, the README, the
Docker Hub pages, the CHANGELOG, and the release.

The groundwork exists: every string write already creates a new immutable extent, and the `Retained` state already
keeps an extent's file alive after its object is gone. Versioning keeps superseded extents as `Noncurrent` instead of
reclaiming them, and gives each one an ID.

Governing documents: this plan; `WARDEN_PLAN.md` [Conventions for every item](../WARDEN_PLAN.md#conventions-for-every-item),
which apply unchanged; the Amazon S3 API Reference ("Using versioning in S3 buckets", `PutBucketVersioning`,
`ListObjectVersions`, `DeleteObject`, `PutBucketLifecycleConfiguration`) as the behavioral specification.

## How to use this plan

Work happens on `feature/versioning`, one commit per finished item. Independent items run in parallel in separate
worktrees and merge back. Each item has an ID (`V0` to `V22`), a status, dependencies, tasks, and acceptance criteria.
Record progress by ticking tasks, updating the status board, and adding notes under **Log**; strike out (`~~text~~`)
planned text that proved wrong and say why. An item is **Done** when its tasks, tests, docs, and CHANGELOG entry are
merged.

The [product checklist in S3_IMPROVEMENTS_PLAN.md](S3_IMPROVEMENTS_PLAN.md#the-product-checklist) applies to every
item: each behavior change is carried through the node, Warden, every protocol, storage, both dashboards, the SDKs,
analytics, tests, docs, the CHANGELOG, and Postman, or the item's Log says why a surface is unaffected.

## Status board

| ID | Item | Depends on | Status |
|---|---|---|---|
| V0 | Contracts: models, enums, interfaces, settings | | Done |
| V1 | Durable engine (PostgreSQL) | V0 | Done |
| V2 | Memory engine | V0 | Done |
| V3 | Delete paths: markers everywhere | V1, V2 | Done |
| V4 | Retention: noncurrent expiry and marker cleanup | V1, V2 | Done |
| V5 | Backups, restore, rehydrate | V1 | Done |
| V6 | S3: versioning configuration and version-aware object operations | V0 | Done |
| V7 | S3: `ListObjectVersions` | V0 | Done |
| V8 | S3: lifecycle configuration subset | V4 | Done (settings mapping; enforcement is V4) |
| V9 | REST API and OpenAPI | V0 | Done |
| V10 | WebSockets and MCP | V0 | Done |
| V11 | RESP | V3 | Done |
| V12 | Analytics, telemetry, Grafana | V6, V9 | Done |
| V13 | Warden: data plane and RBAC | V6, V9 | Done |
| V14 | Node dashboard | V9 | Done |
| V15 | Warden dashboard | V13, V14 | Done |
| V16 | SDKs | V9, V10, V13 | Done |
| V17 | Tests: suites and client scripts | all behavior items | Done (client scripts run in node mode; Warden mode is V22.4) |
| V18 | Postman | V6, V9, V13 | Done |
| V19 | Documentation | all behavior items | Done |
| V20 | README, Docker Hub pages, CHANGELOG | V19 | Done |
| V21 | Version 0.3.0 | V20 | Done |
| V22 | Build, publish, and update the local stack | V21 | Done |
| V23 | Structured values: Durable engine (copy per command, replace and delete keep the value) | D10 | Done |
| V24 | Structured values: Memory engine | D10 | Done |
| V25 | Structured values: reads and restore by version ID, protocols, backups | V23, V24 contracts | Done |
| V26 | Structured values: docs, CHANGELOG, dashboards, SDK tests, Postman | V23 to V25 | Done |
| V27 | Structured values: integration, full tests, republish 0.3.0, local stack | V26 | Done |

## Decisions

| ID | Decision | Source |
|---|---|---|
| D1 | ~~**Structured values use the latest version only.**~~ Superseded by D10. Hashes, lists, sets, sorted sets, streams, JSON, the probabilistic types, time series, and vector sets keep no history in a versioned container: every command acts on the current value, and an overwrite or delete of a structured value retains no copy of its content. Only string objects get noncurrent versions. | Maintainer, 2026-12-11 |
| D2 | **Every delete path leaves a delete marker** in a versioned container: S3 `DeleteObject` and `DeleteObjects` without a version ID, REST `DELETE`, RESP `DEL`, `UNLINK`, `GETDEL`, the source of `RENAME` and `MOVE`, TTL expiry, `FLUSHDB`, `FLUSHALL`, and WebSocket and MCP deletes. Deleting a structured value also leaves a marker, and the value is kept behind it as a noncurrent version (D10; ~~D1: its content is not kept~~). | Maintainer, 2026-12-11 |
| D3 | **Permanent deletion is its own permission in Warden.** Deleting a specific version or delete marker needs the new resource type `ObjectVersion` with `Delete` (`ObjectVersion:Delete`). Reading and listing versions need `Object:Read`. Changing a container's versioning, retention, or lifecycle configuration needs `Container:Update`. The built-in administrator roles get `ObjectVersion:Delete`; other built-in roles do not. | Maintainer, 2026-12-11 |
| D4 | **Retention, two ways.** Per-container settings (`NoncurrentVersionExpirationDays`, `NewerNoncurrentVersions`, `ExpiredObjectDeleteMarkerCleanup`) on REST, WebSockets, MCP, and both dashboards, and the S3 `Put/Get/DeleteBucketLifecycleConfiguration` subset that expresses exactly those rules (`NoncurrentVersionExpiration` with `NoncurrentDays` and `NewerNoncurrentVersions`, `Expiration` with `ExpiredObjectDeleteMarker`, and the existing multipart expiry as `AbortIncompleteMultipartUpload`). Any other lifecycle rule is `501 NotImplemented`. Both views edit the same stored settings. | Maintainer, 2026-12-11 |
| D5 | **Amazon S3 state machine.** A container is `Unversioned` (the default), `Enabled`, or `Suspended`. Once enabled, a container can be suspended but never returned to `Unversioned`. Objects written while unversioned or suspended have version ID `null`. | Amazon S3 |
| D6 | **Version IDs** are 32-character URL-safe strings, K-sortable (newer sorts later), unique per node cluster, generated by the node that commits the write. The literal `null` is reserved. They are distinct from the existing `Version` counter (`x-pepperx-version`, the per-key write counter for structured values) and are surfaced as `VersionId` everywhere (`x-amz-version-id` on S3, `x-pepperx-version-id` on REST). | This plan |
| D7 | **Reads without a version ID read the current version**, on every protocol, exactly as today. A key whose latest version is a delete marker is absent: `404` (with `x-amz-delete-marker: true` and the marker's `x-amz-version-id` on S3), `nil` on RESP, and missing from listings, search, `SCAN`, `KEYS`, `DBSIZE`, and counters. | Amazon S3 |
| D8 | **Capacity accounting** keeps `ObjectCount` and `TotalBytes` meaning current objects, and adds `NoncurrentVersionCount`, `NoncurrentBytes`, and `DeleteMarkerCount` per container. Memory mode counts noncurrent versions against `Storage.Memory.MaxMemoryBytes`, and eviction reclaims noncurrent versions (oldest first) before current objects. | This plan |
| D10 | **Every version of a structured value is retained** in a versioned container, as for strings (supersedes D1). One version per command that changes content (each command inside `MULTI`/`EXEC` is its own version); a command that does not bump the key's `Version` counter (the `WATCH` counter) makes no version, so `SADD` of an existing member makes none while `HSET` of an unchanged value makes one, as Redis fires an event for it. Whole-value replace and every delete path (D2) keep the prior value as a noncurrent version. Consumer-group bookkeeping (`XGROUP`, `XREADGROUP`, `XACK`, `XCLAIM`, `XAUTOCLAIM`), key and member TTL changes, and tag, label, and metadata changes change the current version in place. A version holds the whole value, including a stream's consumer groups and a time series' rules, so restore brings them back. Cost is O(value size) per changing command; versioning is opt-in, and retention bounds it. Ships in 0.3.0. | Maintainer, 2026-12-11 |
| D9 | **Version 0.3.0.** Versioning ships as the minor release 0.3.0 together with everything under `## [Unreleased]` (PepperX.Warden and the other additions). | Maintainer, 2026-12-11 |

## Model

**States.** `ExtentStateEnum` gains `Noncurrent` (a superseded version, string or structured (D10), readable only by
version ID) and
`DeleteMarker` (a marker row: no file, zero size). The partial unique index "one `Active` extent per key" stays: the
current version of a key is its `Active` row if any. A key's *latest* version (`IsLatest` in `ListObjectVersions`) is
its newest row among `Active`, `Noncurrent`, and `DeleteMarker` by version sequence; when the latest is a marker, the
key has no `Active` row.

**Writes in an `Enabled` container.** A new string version is committed `Active` with a new version ID, and the previous
`Active` row (if any) becomes `Noncurrent` in the same transaction instead of `Deleting`. A structured value written over
a string makes the string `Noncurrent`. A structured value replaced or deleted is kept as `Noncurrent` (D10;
~~not retained, D1~~), and every command that changes a structured value's content keeps a copy of the value as it
was as a new `Noncurrent` version (one per command; none for a command that does not bump the key's `Version`
counter, nor for TTL, consumer-group, tag, label, or metadata bookkeeping). See Phase 4.

**Writes in a `Suspended` container.** The new version has version ID `null`. An existing `null` version of the key
(`Active`, `Noncurrent`, or marker) is reclaimed as an overwrite is today; any other `Active` version becomes
`Noncurrent`.

**Deletes without a version ID** (every path, D2). `Enabled`: a `DeleteMarker` row with a new version ID; the `Active`
row becomes `Noncurrent`, string or structured (D10; ~~structured values reclaimed, D1~~). A command that empties a
collection keeps the value as it was before the command, then a marker. `Suspended`: the same with version ID `null`,
replacing any existing `null` version. `Unversioned`: unchanged from today.

**Deletes with a version ID.** Permanently removes that version or marker: its row becomes `Deleting` (or `Retained`)
and its file is reclaimed. If it was the latest, the next newest row becomes latest: a `Noncurrent` row is promoted to
`Active` (the object reappears); a marker stays a marker. S3 returns `x-amz-delete-marker: true` when the removed row
was a marker.

**Reads with a version ID.** Read that version (`Active` or `Noncurrent`). A marker's version ID on `GET` or `HEAD`
returns `405 MethodNotAllowed` with `x-amz-delete-marker: true`, as Amazon S3 does. An unknown version ID is
`404 NoSuchVersion`.

**Metadata.** Tags, labels, the metadata object, content type, and expiry belong to the version. Tag and metadata
updates without a version ID apply to the current version; S3 tagging takes `versionId`.

**Expiry.** A TTL belongs to the current version. When it fires in a versioned container, D2 applies: the version
becomes noncurrent and a marker is added. Noncurrent versions have no TTL; retention (D4, V4) removes them.

## Phase 1: Engine

### V0. Contracts: models, enums, interfaces, settings

Status: Done · Depends on: none

- [x] V0.1 `ContainerVersioningStateEnum` (`Unversioned`, `Enabled`, `Suspended`); `Container` gains
      `VersioningState`, `NoncurrentVersionExpirationDays` (int?, 1 to 36500), `NewerNoncurrentVersions` (int?, 1 to
      100), `ExpiredObjectDeleteMarkerCleanup` (bool), `NoncurrentVersionCount`, `NoncurrentBytes`, `DeleteMarkerCount`.
- [x] V0.2 `ExtentStateEnum` gains `Noncurrent` and `DeleteMarker`; `Extent` and `ObjectMetadata` gain `VersionId`
      (string, `null` literal for null versions), `IsDeleteMarker`, `IsLatest` (listing only), `VersionSequence` (long).
- [x] V0.3 `ObjectVersion` model and `ObjectVersionEnumerationResult` (versions and markers, `KeyMarker`,
      `VersionIdMarker`, `NextKeyMarker`, `NextVersionIdMarker`, `CommonPrefixes`, `IsTruncated`).
- [x] V0.4 Service contracts: `ContainerService.SetVersioningAsync`, `SetRetentionAsync`; `ObjectReadService` reads by
      version; ~~`ObjectDeleteService.DeleteAsync` returns an `ObjectDeleteResult`~~ `ObjectDeleteService` gains
      `DeleteWithResultAsync` returning an `ObjectDeleteResult` (`Deleted`, `VersionId`, `DeleteMarkerCreated`;
      `DeleteAsync` keeps its `bool` signature for its many callers) and gains `DeleteVersionAsync`;
      `ObjectWriteService` write results carry `VersionId`; `IExtentMethods` gains version reads, version enumeration,
      version deletion with promotion, and the retention claims; `IContainerMethods` persists the new fields.
- [x] V0.5 `VersionIdGenerator` (D6) in `PepperX.Core.Helpers`, with tests for ordering and format.
- [x] V0.6 Settings: `Storage.VersionRetentionSweepIntervalSeconds` (default 300) and its environment override.

Acceptance criteria: the solution builds with stubbed implementations that keep today's behavior for unversioned
containers, so V1, V2, and V6 to V10 can proceed in parallel.

Log:

- 2026-12-11: Done. Contracts other items build on (all in `PepperX.Core`):
  - Constants: `Constants.NullVersionId` (`"null"`, the one definition; `S3Operations.NullVersionId` now aliases it)
    and `Constants.VersionIdLength` (32).
  - `Enums.ContainerVersioningStateEnum { Unversioned, Enabled, Suspended }`; `ExtentStateEnum` appends `Noncurrent`,
    `DeleteMarker` (persisted by name).
  - `Exceptions.InvalidVersioningTransitionException(string container, ContainerVersioningStateEnum current,
    ContainerVersioningStateEnum requested)`: a `PepperXException` with `ApiErrorEnum.BadRequest`, status 400.
  - `Models.Container`: `VersioningState`, `NoncurrentVersionExpirationDays` and `NewerNoncurrentVersions` (setters
    throw `ArgumentOutOfRangeException` outside 1..36500 and 1..100), `ExpiredObjectDeleteMarkerCleanup`,
    `NoncurrentVersionCount`, `NoncurrentBytes`, `DeleteMarkerCount`, `bool IsVersioned` (Enabled or Suspended),
    `ContainerRetentionSettings GetRetentionSettings()`.
  - `Models.ContainerRetentionSettings`: the three retention fields with the same validation, `IsEmpty`, `Clone()`,
    `ValidateNoncurrentDays(int?, string)`, `ValidateNewerNoncurrentVersions(int?, string)`, and the `Min`/`Max`
    constants.
  - `Models.Extent`: `string VersionId` (default and null-coerced to `"null"`), `bool IsDeleteMarker`, `bool IsLatest`
    (not persisted), `long VersionSequence`, `DateTime? NoncurrentSinceUtc`. `Models.ObjectMetadata`: the same five
    (`NoncurrentSinceUtc` omitted from JSON when null); reads of the current object set `IsLatest` true.
  - `Models.ObjectVersion` (`Key`, `KeyBase64`, `VersionId`, `IsLatest`, `IsDeleteMarker`, `ContainerId`, `ExtentId`,
    `SizeBytes`, `Sha256`, `Md5`, `Etag`, `ContentType`, `ValueType`, `VersionSequence`, `LastModifiedUtc`,
    `NoncurrentSinceUtc`, `ExpiresUtc`; `static ObjectVersion FromExtent(Extent, bool isLatest)`).
  - `Models.ObjectVersionEnumerationQuery` (`Prefix`, `Delimiter`, `KeyMarker`, `VersionIdMarker`, `MaxResults`
    clamped 1..1000, default 1000) and `Models.ObjectVersionEnumerationResult` (`Prefix`, `Delimiter`, `KeyMarker`,
    `VersionIdMarker`, `MaxResults`, `IsTruncated`, `NextKeyMarker`, `NextVersionIdMarker`, `CommonPrefixes`,
    `Versions` last). Entries per page count versions and common prefixes together, as S3 does.
  - `Models.ObjectDeleteResult` (`Deleted`, `VersionId`, `IsDeleteMarker`, `DeleteMarkerCreated`,
    `DeleteMarkerVersionId`, `PromotedVersionId`; `static Unversioned(bool deleted)`) and
    `Models.ExtentVersionDeleteResult` (`Found`, `Removed`, `WasLatest`, `Promoted`).
  - `Responses.ObjectWriteResponse.VersionId` (default `"null"`); `Responses.ContainerResponse` gains the seven
    container fields; `Storage.ContainerManifest` gains `VersioningState` and the three retention fields (written by
    `ContainerService`, not yet read back by rehydration: V5).
  - `IContainerMethods` (implemented in Postgres and Memory): `UpdateVersioningAsync(string id,
    ContainerVersioningStateEnum state, CancellationToken)`, `UpdateRetentionAsync(string id,
    ContainerRetentionSettings settings, CancellationToken)`, `AdjustVersionCountersAsync(string id, long
    noncurrentVersionDelta, long noncurrentBytesDelta, long deleteMarkerDelta, CancellationToken)` (floors at 0).
  - `IExtentMethods`, as default interface methods correct for unversioned containers (V1 and V2 override them in
    `PostgresqlExtentMethods` and `MemoryExtentMethods`): `Task<Extent?> ReadVersionAsync(string containerId, string
    key, string versionId, CancellationToken)`, `Task<ObjectVersionEnumerationResult> EnumerateVersionsAsync(string
    containerId, ObjectVersionEnumerationQuery query, CancellationToken)`, `Task<ExtentVersionDeleteResult>
    DeleteVersionAsync(string containerId, string key, string versionId, CancellationToken)`,
    `Task<IReadOnlyList<Extent>> ClaimNoncurrentForRetentionAsync(string containerId, ContainerRetentionSettings
    retention, DateTime nowUtc, int limit, CancellationToken)`, `Task<IReadOnlyList<Extent>>
    ClaimOrphanDeleteMarkersAsync(string containerId, int limit, CancellationToken)`.
  - Services: `ContainerService.SetVersioningAsync(string name, ContainerVersioningStateEnum state, CancellationToken)`
    and `SetRetentionAsync(string name, ContainerRetentionSettings settings, CancellationToken)`, both returning
    `ContainerResponse` and rewriting the manifest; `ObjectDeleteService.DeleteWithResultAsync(string containerName,
    string key, CancellationToken)` and `DeleteVersionAsync(string containerName, string key, string versionId,
    CancellationToken)`, both returning `ObjectDeleteResult`; `ObjectReadService.ReadVersionAsync(string
    containerName, string key, string versionId, long? offset, long? count, CancellationToken)` returning
    `ObjectReadHandle?` and `ReadVersionMetadataAsync(string containerName, string key, string versionId,
    CancellationToken)` returning `ObjectMetadata?`. On an unversioned container `"null"` means the current object and
    any other ID finds nothing. On a versioned container these four service methods throw `NotSupportedException`
    (marked `// V1/V2` and `// V3` in the code) until V1, V2, and V3 replace the branch. `DeleteAsync`, `ReadAsync`,
    and `ReadMetadataAsync` are unchanged (and still treat a versioned container as unversioned until V1 to V3).
  - `Helpers.VersionIdGenerator`: `Generate()`, `Generate(long unixMilliseconds)`, `IsValid(string?)`,
    `IsNullVersion(string?)`, `GetUnixMilliseconds(string)`, `Alphabet`, `TimeLength` (10). Format: 10 characters of
    Unix milliseconds in base 36 then 22 random characters, `[0-9a-z]`, ordinal order is time order, strictly
    increasing within a process, thread-safe.
  - `Settings.StorageSettings.VersionRetentionSweepIntervalSeconds` (default 300, clamped 10..86400), environment
    `PEPPERX_VERSION_RETENTION_SWEEP_INTERVAL_SECONDS` (listed in `docs/OPERATIONS.md`).
  - Migration 8 "Object versioning" landed here (so V1.1 is done apart from its review): the container columns,
    `extents.version_id varchar(64) NOT NULL DEFAULT 'null'`, `extents.version_seq bigint NOT NULL DEFAULT
    nextval('extents_version_seq')` (existing rows numbered as the column is added), `extents.is_delete_marker`,
    `extents.noncurrent_since_utc`, and `ix_extents_versions (container_id, object_key, version_seq DESC)`. The
    Postgres container and extent methods read and write every new column; `InsertExtentAsync` returns the assigned
    `version_seq` into `Extent.VersionSequence`. Memory mode keeps `VersionSequence` at 0 until V2.
  - Tests: `VersionIdSuite` (registered after `IdentifierSuite`), `DatabaseContainer` `VersioningRoundTrip` and
    `DatabaseExtent` `UnversionedVersionContracts` (both targets), `DurableSchema` T-DMG-16 and the T-DMG-01 to 03
    version checks now follow the newest migration.

### V1. Durable engine (PostgreSQL)

Status: Done · Depends on: V0

- [x] V1.1 (Landed in V0; see V0's Log.) Migration 8 in `PostgresqlMigrations.cs`: `containers.versioning_state`, the retention columns, the
      noncurrent counters; `extents.version_id`, `extents.version_seq` (a sequence), `extents.is_delete_marker`; index
      `(container_id, object_key, version_seq DESC)` for version lookups and listing; backfill existing rows with
      version ID `null`.
- [x] V1.2 Write commit: in an `Enabled` or `Suspended` container, `ReplaceAsync` moves the previous `Active` string row
      to `Noncurrent` (or reclaims a `null` version per the model) in the same transaction, maintaining the counters.
- [x] V1.3 Version reads, `ReadVersionAsync`, `HeadVersionAsync`, with read leases on noncurrent extents exactly like
      active ones.
- [x] V1.4 Version enumeration in SQL: key order (byte order of UTF-8, as `ListObjects`), newest version first within a
      key, prefix, delimiter, key marker and version ID marker, at most 1000 per page.
- [x] V1.5 Permanent version delete with promotion of the next newest version, in one transaction.
- [x] V1.6 Every query that means "current objects" (reads, listing, search, `SCAN`, counts, expiry claims, cache fills,
      statistics) is audited to exclude `Noncurrent` and `DeleteMarker`; the audit list goes in the Log.
- [x] V1.7 Janitor and `ExtentReclaimer`: `Noncurrent` rows are live files, never reclaimed by the pending or deleting
      sweeps; backups referencing a noncurrent extent keep it `Retained` after a permanent delete, as today.
- [x] V1.8 Multi-node: concurrent writers to one key in a 3-node cluster produce a total version order with no lost
      version.

Acceptance criteria: the Durable engine implements the [Model](#model) and passes V17's engine suite.

Log:

- 2026-12-11: Done.
  - `PostgresqlVersioning` (internal) runs inside the caller's key-locked transaction: `RetireAsync` supersedes a key's
    `Active` rows (a string becomes `Noncurrent` with `noncurrent_since_utc = now()`; a structured value, D1, and a
    `null` version replaced in a suspended container move to `Deleting`), replaces the noncurrent `null` version and
    the `null` marker in a suspended container, inserts delete markers, and keeps `noncurrent_version_count`,
    `noncurrent_bytes`, and `delete_marker_count` in the same transaction. `PromoteAsync` makes the newest remaining
    noncurrent row `Active` after the current row or the latest marker is permanently deleted (a marker stays a marker).
  - `IExtentMethods` gained `ReplaceWithResultAsync` (`ExtentReplaceResult`: `Replaced`, `ReclaimedIds`, `Noncurrent`),
    `DeleteCurrentAsync(containerId, key, liveOnly, alwaysMarker)` (`ExtentCurrentDeleteResult`: `Found`, `Noncurrent`,
    `Reclaimed`, `Marker`), and `PurgeVersionsAsync`, all with unversioned default implementations. `ReplaceAsync`
    wraps `ReplaceWithResultAsync` and returns only a row to reclaim, never a noncurrent one. Postgres implements
    `ReadVersionAsync`, `EnumerateVersionsAsync` (one SQL page per seek: key bytes ascending, `version_seq` descending,
    `IsLatest` from a `NOT EXISTS` newer row, delimiter roll-up by seeking past each common prefix, an unknown version
    ID marker starting after the whole key), `DeleteVersionAsync`, `ClaimNoncurrentForRetentionAsync`,
    `ClaimOrphanDeleteMarkersAsync`, and `PurgeVersionsAsync`.
  - Version ID: when enabled, a pre-generated valid ID on the new extent is kept (so a file header can carry it),
    otherwise one is generated; suspended and unversioned writes are `null`. `version_seq` comes from the sequence at
    insert; writers to a key serialize on the `hashtext` advisory lock (service) or the engine key lock plus the
    `Active` row lock and the partial unique index, so the order is total (the `ConcurrentWriters` case: 8 writers x 10
    writes, 80 distinct versions, strictly ordered).
  - `IReadLeaseMethods.AcquireForVersionAsync` leases a live `Active` or a `Noncurrent` row by version ID, share-locking
    it like `AcquireForActiveExtentAsync`; `ObjectReadService.ReadVersionAsync` and `ReadVersionMetadataAsync` serve
    versioned containers (a marker reads as null; its metadata says `IsDeleteMarker`).
  - Audit of "current object" queries (all filter `state = 'Active'`, so `Noncurrent` and `DeleteMarker` rows are
    excluded): `PostgresqlExtentMethods` `ReadActiveAsync`, `ExistsActiveAsync`, `EnumerateAsync`, `CountActiveAsync`,
    `CountExpiredAsync`, `UpdateExpiryAsync`, `MarkDeletingAsync`, `ClaimExpiredAsync`, `TombstoneExpiredAsync`;
    `EngineQueries` `ReadLiveWhere`, `ListKeys`, `ScanKeys`, `CountKeys`, `TombstoneKeyReturning`,
    `TombstoneByIdReturning`, `TombstoneContainerReturning`; `HashQueries.TombstoneEmptyReturning`;
    `ExtentReferenceQueries.TombstoneKeyReturning`; `PostgresqlReadLeaseMethods.AcquireForActiveExtentAsync`;
    `StructuredValueQueries` stale-snapshot queries (`value_type <> 0`, `Active`); search indexing and
    `SearchQueries` (`Active`); `ix_extents_scan` (`WHERE state = 'Active'`); the container counters (`object_count`,
    `total_bytes`) count current objects only and statistics read them. No query uses `state <> ...` against extents.
  - Reclamation: `PostgresqlBackupMethods.ReclaimAsync` bails on `Noncurrent` and `DeleteMarker` rows as it does on
    `Active` and `Snapshot`; the janitor only finishes `Deleting` and stale `Pending` rows; a permanent delete moves the
    row to `Deleting` and goes through `ExtentReclaimer`, which keeps it `Retained` when a backup references it.
  - Expiry: `ClaimExpiredAsync` leaves versioned containers out of its bulk statement and handles their expired keys one
    key per transaction under the key lock (noncurrent plus marker, D2); claimed rows come back with state
    `Noncurrent` and `ExpirySweeperService` publishes `expired` for them without reclaiming the file. A write over an
    expired key in an enabled container adds a marker between the expired version and the new one (lazy expiry, D2).
  - Statistics: `ContainerStatistics` carries `NoncurrentVersionCount`, `NoncurrentBytes`, `DeleteMarkerCount`, filled by
    `ReadAllStatisticsAsync`.
  - `ObjectWriteService.RestoreVersionAsync(container, key, versionId, token)` copies a version to a new current
    version and returns its version ID. `UpdateMetadataAsync` in a versioned container rewrites the current version in place and keeps its version ID (changed in V3).
  - Container delete: noncurrent versions and markers make a container non-empty (`ContainerNotEmptyException`, as S3
    `BucketNotEmpty`); a forced delete purges them in batches (`ObjectDeleteService.BulkDeleteContainerAsync`).
  - Tests: `VersioningSuite` (Durable and Memory targets).


### V2. Memory engine

Status: Done · Depends on: V0

- [x] V2.1 `MemoryMetadataDatabaseDriver` and `MemoryExtentStorageDriver`: per-key version chains with the same states,
      ordering, promotion, and counters as V1.
- [x] V2.2 Memory accounting includes noncurrent versions and markers; eviction reclaims noncurrent versions oldest
      first before evicting current keys (D8), under every eviction policy except `noeviction`, where a write that does
      not fit fails as today.
- [x] V2.3 `MemoryKeyOperations` respects the model for `DEL`, `UNLINK`, `RENAME`, `MOVE`, `COPY`, `FLUSHDB`,
      `FLUSHALL`, and expiry (with V3 and V11).

Acceptance criteria: the Memory engine passes the same engine suite as V1.

Log:

- Done. Memory mode keeps the same semantics as V1 (the shared VersioningSuite runs on both targets: 15/15 on Memory, the eviction case is Memory-only).
- Model: the current version is the live MemoryEntry; noncurrent versions and delete markers sit in a per-key chain on MemoryContainer (MemoryVersion, oldest first), indexed by extent ID in MemoryStore. A noncurrent string is the retired entry itself (value, payload record, and accounted bytes kept; state Noncurrent, NoncurrentSinceUtc from the store clock). A marker is metadata only and is charged its base entry bytes.
- MemoryStore.DeleteEntry (delete without a version ID: retire or remove, then a marker), SupersedeEntry (write: retire or remove; lazy expiry marker when enabled), AddDeleteMarker, DropVersion (permanent delete, retention, null replacement, eviction; tombstones the payload for the service reclaimer when asked), PromoteNewestVersion (a marker stays a marker), CommitEntry assigns VersionId and a store-wide VersionSequence; suspended commits drop the previous null version.
- Engine call sites: MemoryEngineCore.Remove, ExpireIfDue/ExpireActive, emptied collections, and FLUSHDB go through DeleteEntry; Replace, value and time-series restores, and RENAME destinations go through SupersedeEntry; in-place string swaps are disabled in versioned containers so every string write is a version; re-keys touching a versioned container copy the value and delete the source with a marker.
- MemoryExtentMethods implements ReplaceWithResultAsync, DeleteCurrentAsync, ReadVersionAsync, EnumerateVersionsAsync (key byte order, newest first, prefix, delimiter, markers), DeleteVersionAsync with promotion, ClaimNoncurrentForRetentionAsync, ClaimOrphanDeleteMarkersAsync, PurgeVersionsAsync, and a version-aware ClaimExpiredAsync. MemoryExtentStorageDriver reads noncurrent payloads; container deletion drops all versions.
- Accounting: noncurrent versions and markers stay in used memory and in the container counters (NoncurrentVersionCount, NoncurrentBytes, DeleteMarkerCount, reported by ReadAllStatisticsAsync).
- Eviction (D8): MemoryEvictor evicts the oldest noncurrent version first (markers are never evicted), then current keys by policy; noeviction evicts nothing. A version whose stripe is busy is skipped for that attempt.


### V3. Delete paths: markers everywhere

Status: Done · Depends on: V1, V2 · Decision: D2

- [x] V3.1 `ObjectDeleteService` creates markers per the model, returns `ObjectDeleteResult`.
- [x] V3.2 `ExpirySweeperService` and lazy expiry on read: in a versioned container, expiry is a delete without a version
      ID (noncurrent plus marker); keyspace notification `expired` as today.
- [x] V3.3 Key engine (`IKeyEngine`, Durable and Memory): `DEL`, `UNLINK`, `GETDEL`, `RENAME`/`RENAMENX` source,
      `MOVE` source, `FLUSHDB`, `FLUSHALL` leave markers in versioned containers; `FLUSHDB` on a large versioned
      container runs in batches without holding one transaction.
- [x] V3.4 Keyspace notifications: `del` when a marker is created; a permanent version delete of a noncurrent version
      fires nothing; promotion fires `set` for the key.
- [x] V3.5 Tests per path in both modes.

Acceptance criteria: no delete path in a versioned container loses a string version.

Log:

- Done. Every D2 path leaves a delete marker in Enabled and Suspended containers, on both engines:
  - Service deletes without a version ID: ObjectDeleteService.DeleteAsync (marker only when something was deleted) and DeleteWithResultAsync (always a marker, S3 semantics); both go through IExtentMethods.DeleteCurrentAsync.
  - RESP DEL, UNLINK, GETDEL; RENAME/RENAMENX and MOVE sources; emptied collections; structured values (D1: removed, then a marker).
  - TTL expiry: the sweeper (ClaimExpiredAsync retires the string and adds a marker; structured values are removed and marked) and lazy expiry (a write or delete over an expired key in an Enabled container adds the marker before the new version).
  - FLUSHDB and FLUSHALL. Deviation from the plan text: on Durable, a versioned FLUSHDB walks the keys in batches of 500 inside the command's single transaction (atomic, like Redis), instead of one transaction per batch. Memory flushes key by key under each key's stripe.
- Keyspace notifications: a marker publishes del; a permanent delete that promotes an older version publishes set; a permanent delete of the current version with nothing to promote publishes del; a permanent delete of a noncurrent version or of a marker that was not latest publishes nothing (VersioningSuite Notifications case).
- Metadata updates (ObjectWriteService.UpdateMetadataAsync) rewrite the current version in place and keep its version ID (Extent.RewritesCurrentVersion); no noncurrent version is created. New overload UpdateMetadataAsync(container, key, request, versionId) updates the labels and tags of a noncurrent version in place (IExtentMethods.UpdateNoncurrentLabelsAndTagsAsync), for S3 PutObjectTagging?versionId. The metadata object of a noncurrent version cannot change (ArgumentException); a marker has no tags (ObjectNotFoundException).
- Telemetry: PepperXTelemetry.RecordVersioning is called for VersionCreated (a write or a delete that keeps the prior current version as noncurrent), DeleteMarkerCreated, and VersionDeletedPermanently.

### V4. Retention: noncurrent expiry and marker cleanup

Status: Done · Depends on: V1, V2 · Decision: D4

- [x] V4.1 `VersionRetentionService` (hosted like `ExpirySweeperService`, leader-elected in Durable mode): permanently
      deletes noncurrent versions older than `NoncurrentVersionExpirationDays` (measured from when they became
      noncurrent, as Amazon S3 does) beyond the newest `NewerNoncurrentVersions`, and, with
      `ExpiredObjectDeleteMarkerCleanup`, markers that are the only remaining version of their key.
- [x] V4.2 Becoming noncurrent records `noncurrent_since_utc` (migration column in V1, field in V2).
- [x] V4.3 Batching, metrics (V12), and a debug log line per sweep.
- [x] V4.4 Tests with a controllable clock.

Acceptance criteria: with retention set, noncurrent storage stays bounded under a sustained overwrite workload.

Log:

- Done. `PepperX.Core.Services.VersionRetentionService`, started by PepperXServer next to the janitor in both modes (the Durable expiry sweeper only runs in Durable mode, retention must also run in Memory mode), every `Storage.VersionRetentionSweepIntervalSeconds`.
- Leader election (Durable): each pass takes a session advisory lock (`pg_try_advisory_lock`) on a dedicated connection; a node that does not get it skips the pass. The claims themselves use `FOR UPDATE SKIP LOCKED`, so `RunContainerAsync` (one container, no election) is safe alongside a pass. Memory mode has one node and no election.
- A pass reads `ReadAllStatisticsAsync`, skips containers with no noncurrent versions and no markers, and applies each container's settings: `ClaimNoncurrentForRetentionAsync` (cutoff = clock minus `NoncurrentVersionExpirationDays`, measured from `noncurrent_since_utc`; `NewerNoncurrentVersions` keeps the newest N per key; both must agree when both are set), then `ClaimOrphanDeleteMarkersAsync` when `ExpiredObjectDeleteMarkerCleanup` is on. Claimed versions go to Deleting and their files are reclaimed through `ObjectDeleteService.TryFinishTombstonedAsync` (a leased version is left to the janitor).
- Batches of 500 (BatchSize), at most 100 batches per container per pass; `PepperXTelemetry.RecordVersioning(VersionRemovedByRetention, n, state)` per batch; one debug log line per pass.
- V4.2: `noncurrent_since_utc` is set by the engines when a version becomes noncurrent (V1 SQL `now()`, V2 store clock).
- Tests (both modes): RetentionNewer, RetentionDays (controllable clock passed to the service constructor), RetentionMarkers, RetentionPass (two services running concurrently).

### V5. Backups, restore, rehydrate

Status: Done · Depends on: V1

- [x] V5.1 `BackupObjectRecord` carries `VersionId`, state, and `VersionSequence`; a backup of a versioned container
      captures current versions by default and every version with `IncludeVersions: true` (REST, WebSockets, MCP, and
      the dashboard backup dialog).
- [x] V5.2 Restore into a versioned container writes restored objects as new versions; a restore of a backup taken with
      versions recreates the version chains in an empty container.
- [x] V5.3 Container versioning state and retention settings are part of the container record in backups.
- [x] V5.4 `ExtentHeader` records `VersionId`, `IsDeleteMarker` is not needed (markers have no file); `rehydrate` rebuilds
      noncurrent versions from extent files whose rows are missing, by version sequence.
- [x] V5.5 Tests: round trip with and without versions; rehydrate of a versioned container.

Acceptance criteria: a versioned container's history survives backup, restore, and rehydrate.

Log:

- Done (Durable mode; backups and rehydration do not exist in Memory mode).
- V5.1: `Backup.IncludeVersions` comes from `BackupCreateRequest.IncludeVersions` (default false, so default backups are unchanged: current objects only). With it, the capture also references every Noncurrent string row (so permanent deletes and retention leave the file Retained for the backup) and exports the delete markers in scope without referencing them (markers have no file, and a reference would block their removal). `BackupObjectRecord` carries VersionId, VersionSequence, State, IsDeleteMarker, and NoncurrentSinceUtc. `IncludeVersions` is recorded in the export; it is not a database column, so a backup record read back from the database reports false.
- V5.2: restore of a backup that holds history replays the records in VersionSequence order: strings through ReplaceAsync (a versioned target keeps each previous version as noncurrent), markers through DeleteCurrentAsync with a marker (a plain delete in an unversioned target). In an Enabled target a restored version keeps its version ID unless the key already has that ID. Restoring a current-only backup into a versioned container writes each object as a new version.
- V5.3: the container manifest in backups carries VersioningState, NoncurrentVersionExpirationDays, NewerNoncurrentVersions, and ExpiredObjectDeleteMarkerCleanup; a container recreated by restore or rehydrate gets them back.
- V5.4: `ExtentHeader.VersionId` (omitted when null, so files of unversioned containers are byte-for-byte unchanged): ObjectWriteService generates the version ID before writing the file in an Enabled container ("null" when Suspended) and the engines keep that pre-generated ID; a metadata update writes the current version's ID. Rehydrate (Repair or Rebuild) groups the row-less string files of a versioned container by key, orders them by creation time (files do not carry the version sequence), keeps the database's current version current (or makes the newest file current when the key has none), and inserts the rest as Noncurrent rows with `IExtentMethods.RestoreNoncurrentVersionsAsync`, which re-sequences the key's versions and raises the noncurrent counters. Delete markers cannot be rebuilt (no file). A rebuilt newest file whose header says "null" in an Enabled container gets a generated ID.
- V5.5 tests (VersioningSuite, Durable, fresh database): BackupRoundTrip (IncludeVersions round trip with IDs, order, markers, counters, versioning state and retention; current-only restore into an unversioned target) and RehydrateVersions (noncurrent rows lost; every row lost).

### V6. S3: versioning configuration and version-aware object operations

Status: Done · Depends on: V0

- [x] V6.1 `S3Operations`: allow `?versioning` (`GET`, `PUT`) on a bucket and `versionId` on object `GET`, `HEAD`,
      `DELETE`, `?tagging` (`GET`, `PUT`, `DELETE`), and in `x-amz-copy-source`; update `IsSupported` and its docs.
- [x] V6.2 `GetBucketVersioning` returns the state (empty configuration when unversioned); `PutBucketVersioning`
      accepts `Enabled` and `Suspended`, refuses a return to unversioned and `MfaDelete` (`501 NotImplemented`).
- [x] V6.3 `x-amz-version-id` on `PutObject`, `CopyObject` (and `x-amz-copy-source-version-id`),
      `CompleteMultipartUpload`, `GetObject`, `HeadObject`, `DeleteObject`, and in `DeleteObjects` results
      (`VersionId`, `DeleteMarker`, `DeleteMarkerVersionId`).
- [x] V6.4 `GetObject`/`HeadObject` with `versionId`, marker answers (`405`, `404` with `x-amz-delete-marker`),
      `NoSuchVersion`.
- [x] V6.5 `DeleteObject` and `DeleteObjects` with and without version IDs per the model.
- [x] V6.6 `CopyObject` and `UploadPartCopy` from a source version.
- [x] V6.7 Object tagging by version.
- [x] V6.8 `ListObjects`/`ListObjectsV2` exclude keys whose latest version is a marker.

Acceptance criteria: the AWS CLI's `s3api` version commands, AWSSDK.S3, and boto3 behave as against Amazon S3 for every
case in V17's S3 suite.

Log:

- V6 (with V7, V8) done on branch worktree-agent-a5645fb7aeacda3c5. `S3Operations` allows `versionId` on GetObject,
  HeadObject, DeleteObject, and the three object tagging operations (`TakesVersionId`), and in copy sources; any
  other object operation with `versionId` stays `501`. Operation names match V13's scope map: GetBucketVersioning,
  PutBucketVersioning, ListObjectVersions, GetBucketLifecycleConfiguration, PutBucketLifecycleConfiguration,
  DeleteBucketLifecycle. WardenS3Suite expectations updated to the new allowlist.
- Read-service methods added: `ObjectReadService.EnumerateVersionsAsync(containerName, query)` (wraps
  `IExtentMethods.EnumerateVersionsAsync`) and `ObjectReadService.ReadLatestDeleteMarkerAsync(containerName, key)`
  (the latest version when it is a marker, else null; null for an unversioned container), used for the `404` marker
  headers. `MultipartUploadService.UploadPartCopyAsync` gained an overload with `sourceVersionId`.
- `PutBucketVersioning` and the lifecycle operations are handled in the authenticated-request handler
  (`S3ProtocolHandler.Versioning.cs`), since S3Server 8.1.2 has no lifecycle callbacks and its own versioning parse
  answers `MalformedXML` where Amazon S3 answers `IllegalVersioningConfigurationException` or `501`.
  `S3ErrorMapper` maps `InvalidVersioningTransitionException` to
  `IllegalVersioningConfigurationException` and `NotSupportedException` to `NotImplemented`.
- `x-amz-version-id` rule: always sent for a version other than `null`; for the `null` version only when the
  request named `versionId=null` or a delete created a `null` marker. This keeps an unversioned bucket's replies as
  before and avoids a container read per request. `CompleteMultipartUpload` reads metadata back for the version ID
  (matched by extent ID) rather than changing `CompleteMultipartUploadResponse`.
- Limitations: ~~`PutObjectTagging`/`DeleteObjectTagging` of a noncurrent version is `501` (the write service updates
  the current version only)~~ (V17: they change that version's tags in place); the engine's `UpdateMetadataAsync` must keep the current version's `VersionId`.
- Tests: `S3VersioningSuite` (13 cases, durable and memory), S3Protocol/S3Multipart/S3SubresourceCases updates,
  T-EXT-59 to T-EXT-61, versioning sections in `tests/AwsCliTest.*` and `tests/MinioClientTest.*`. Before the engine
  merge, configuration, lifecycle, unversioned `null`-version, and unversioned `ListObjectVersions` cases pass; the
  seven cases on versioned buckets, T-EXT-59, and T-EXT-61 fail until V1 to V3 land (nothing is skipped).

### V7. S3: `ListObjectVersions`

Status: Done · Depends on: V0

- [x] V7.1 `GET /{bucket}?versions` with `prefix`, `delimiter`, `key-marker`, `version-id-marker`, `max-keys` (at most
      1000), `encoding-type=url`; `Version` and `DeleteMarker` elements interleaved in Amazon S3's order, `IsLatest`,
      `CommonPrefixes`, `NextKeyMarker`, `NextVersionIdMarker`.
- [x] V7.2 Unversioned containers list current objects as version `null` (as `S3_IMPROVEMENTS_PLAN.md` S16.5 planned).
- [x] V7.3 Keys S3 cannot carry are omitted as in `ListObjects`.

Acceptance criteria: `aws s3api list-object-versions` pages through 5,000 versions with a delimiter, matching a
reference listing.

Log:

- Done with V6. Unlistable keys and common prefixes are filtered with `S3KeyRules.IsListable`; `version-id-marker`
  without `key-marker` is `400 InvalidArgument`; `max-keys` is clamped to 1000 and `0` lists nothing. S3Server applies
  `encoding-type=url` (it encodes a space as `+`).

### V8. S3: lifecycle configuration subset

Status: Done · Depends on: V4 · Decision: D4

- [x] V8.1 `GetBucketLifecycleConfiguration` renders the container's retention settings and multipart expiry as rules;
      `NoSuchLifecycleConfiguration` when none is set.
- [x] V8.2 `PutBucketLifecycleConfiguration` accepts rules made only of `NoncurrentVersionExpiration`,
      `Expiration/ExpiredObjectDeleteMarker`, and `AbortIncompleteMultipartUpload`, with an empty filter (whole bucket)
      and `Status: Enabled`; maps them onto the container settings. Anything else (prefix or tag filters, transitions,
      `Expiration` by days or date) is `501 NotImplemented` naming the element.
- [x] V8.3 `DeleteBucketLifecycle` clears them.
- [x] V8.4 `S3Operations` allows `?lifecycle` (`GET`, `PUT`, `DELETE`).

Acceptance criteria: a lifecycle configuration written by the AWS CLI reads back identically and changes the retention
the REST API reports.

Log:

- Done with V6. PUT maps onto `ContainerService.SetRetentionAsync` and `SetMultipartExpiryAsync`; a configuration
  replaces the previous one (what it leaves out is cleared). Rule IDs are not stored: GET renders one rule,
  `pepperx-lifecycle`. Each action may appear in one rule only. `Status` `Disabled` and every filter other than an
  empty one are `501` naming the element. `Content-MD5` is not required.

### V9. REST API and OpenAPI

Status: Done · Depends on: V0

- [x] V9.1 `GET`/`PUT /v1.0/containers/{container}/versioning` (`{ "State": "Enabled" }`) and
      `GET`/`PUT /v1.0/containers/{container}/retention`; container responses include the new fields.
- [x] V9.2 Object routes take `versionId` (`GET`, `HEAD`, `DELETE`, metadata, tags); writes and deletes return
      `x-pepperx-version-id` and, for a delete, `x-pepperx-delete-marker`.
- [x] V9.3 `GET /v1.0/containers/{container}/versions` and `POST .../versions/enumerate` (`EnumerationQuery` with
      `Prefix`, `Delimiter`, `KeyMarker`, `VersionIdMarker`, `MaxResults`).
- [x] V9.4 `POST /v1.0/containers/{container}/object/restore?key=&versionId=`: copy a noncurrent version to a new current
      version (the "undo" every dashboard needs), and `DELETE` of a marker by version ID to undelete.
- [x] V9.5 OpenAPI descriptions and parameters for every change; the command interface (`/command`) gains nothing.

Acceptance criteria: every S3 versioning capability is available over REST and documented in OpenAPI.

Log:

- 2026-12-11: Routes in `ContainerRoutes.cs` and `ObjectRoutes.cs`; shared shapes and parsing in
  `src/PepperX.Server/Api/ObjectVersions.cs` (`VersionPage`, `VersionEntry`, `RetentionBody`, `VersioningStateBody`,
  `VersionListRequest`, `RestoreVersionResult`, `VersionNotReadableException`). The page entry is a server DTO,
  `VersionEntry`, because the Appendix names the write time `CreatedUtc` and `ObjectVersion` has `LastModifiedUtc`;
  it also carries `KeyBase64` (non-UTF-8 keys), `Sha256`, `VersionSequence`, and `ExpiresUtc` (absent when none). A
  null version is listed as the string `"null"`. New `ApiErrorEnum` values `InvalidVersioningTransition` (400),
  `NoSuchVersion` (404), and `MethodNotAllowed` (405); the SDKs must add them (V16). Metadata of a marker by version
  ID answers 200 with `IsDeleteMarker: true` and `x-pepperx-delete-marker: true`; `GET`/`HEAD` of a marker are 405.
  `PUT .../object/metadata?versionId=` must name the current version (a noncurrent one is 501). A
  `NotSupportedException` from a service now maps to 501 NotImplemented on REST, WebSockets, and MCP, so a versioned
  container answers 501 until the engine lands. `ObjectReadService.EnumerateVersionsAsync` added;
  `ObjectWriteService.RestoreVersionAsync` is a stub throwing `NotSupportedException("V1")`, to be replaced by the
  engine (V1). `BackupCreateRequest.IncludeVersions` is accepted and passed through; `BackupService` must honor it
  (V5). `ContainerStatistics` gained the three counters, read by both providers' `ReadAllStatisticsAsync`. Warden
  `OperationScopeMap` has interim rows for the new routes (versioning and retention: Container Read/Update; versions
  listing: Object Read; restore: Object Update), to be refined in V13. Tests: `VersioningProtocolSuite` (Durable and
  Memory); the 16 cases that do not need the engine pass, the 3 `Versioned...` lifecycle cases fail until V1 to V3.

### V10. WebSockets and MCP

Status: Done · Depends on: V0

- [x] V10.1 WebSocket operations: `ContainerVersioningRead`, `ContainerVersioningUpdate`, `ContainerRetentionRead`,
      `ContainerRetentionUpdate`, `ObjectVersionList`, `ObjectVersionRestore`; `VersionId` on object read, metadata,
      and delete operations.
- [x] V10.2 MCP tools: `pepperx_container_set_versioning`, `pepperx_container_set_retention`, `pepperx_object_versions`,
      `pepperx_object_restore_version`; `versionId` on `pepperx_object_read`, `pepperx_object_read_metadata`,
      `pepperx_object_delete`.

Acceptance criteria: an MCP client can list a key's versions and restore one.

Log:

- 2026-12-11: WebSockets: the envelope gains `VersionId`; the six operations take `Body` `{ State }`, the retention
  shape, or the listing query (`Prefix`, `Delimiter`, `KeyMarker`, `VersionIdMarker`, `MaxResults`), and answer in
  `Result` (the existing envelope field; the Appendix's "Data"). `ObjectVersionList` with an envelope `Key` or
  `KeyBase64` lists only that key. `ObjectDelete` now returns the `ObjectDeleteResult` (`Deleted`, `VersionId`,
  `IsDeleteMarker`, `DeleteMarkerCreated`, `DeleteMarkerVersionId`, `PromotedVersionId`) and `ObjectRead` adds
  `VersionId` to its result. MCP: 33 tools; `pepperx_object_delete` returns the delete result, `pepperx_backup_create`
  takes `includeVersions`, `pepperx_container_read` documents the versioning fields. Interim Warden scope rows for
  the operations and tools (V13 refines). Docs: "Versioning" sections in `docs/REST_API.md`,
  `docs/WEBSOCKETS_API.md`, `docs/MCP_API.md`.

### V11. RESP

Status: Done · Depends on: V3

- [x] V11.1 Reads (`GET`, `MGET`, `EXISTS`, `TYPE`, `SCAN`, `KEYS`, `DBSIZE`, `RANDOMKEY`) see only current objects.
- [x] V11.2 Writes and deletes follow the model (V3 covers deletes); `COPY` creates a new version at the destination;
      `RENAME` creates a version at the destination and a marker at the source.
- [x] V11.3 No RESP command addresses a specific version; `docs/RESP_API.md` points to REST, S3, WebSockets, and MCP.

Acceptance criteria: a Redis client sees a versioned container exactly as an unversioned one, while every overwrite
and delete it makes is recoverable over S3 and REST.

Log:

- Done, on both engines (VersioningSuite RespCurrentOnly and EngineDeletePaths, Durable and Memory).
- Reads see only current objects: GET, EXISTS, TYPE, DBSIZE, KEYS, and SCAN read Active rows (Durable) or live entries (Memory); a key whose newest version is a delete marker does not exist. No RESP command reads or lists noncurrent versions.
- Every string write is a version: SET, APPEND, SETRANGE, SETBIT, INCR and friends each create one version in a versioned container (the Memory engine stops swapping strings in place there). A structured value written over a string (for example COPY ... REPLACE of a hash) keeps the string as a noncurrent version; structured values themselves keep only the latest version (D1).
- COPY creates a new version at the destination (with REPLACE the previous destination string stays noncurrent; no marker). RENAME/RENAMENX create a version at the destination (its previous string stays noncurrent) and a delete marker at the source; MOVE does the same across containers.
- Deletes are covered by V3 (DEL, UNLINK, GETDEL, FLUSHDB, FLUSHALL, expiry).

### V12. Analytics, telemetry, Grafana

Status: Done · Depends on: V6, V9

- [x] V12.1 Analytics operations: `GetBucketVersioning`, `PutBucketVersioning`, `ListObjectVersions`,
      `GetBucketLifecycle`, `PutBucketLifecycle`, `DeleteBucketLifecycle`, and the REST, WebSocket, and MCP equivalents.
- [x] V12.2 Gauges per container (bounded by the existing per-container analytics): noncurrent versions, noncurrent
      bytes, delete markers. Counters: versions created, markers created, versions permanently deleted, versions removed
      by retention.
- [x] V12.3 Grafana `pepperx-s3.json` and the overview dashboard: a versioning row.
- [x] V12.4 `sdk/fixtures/analytics/catalog.json` updated.

Log:

- 2026-12-11: Analytics has no static operation table: S3 names come from the handler wrappers, REST from the
  route template, WebSockets from `WsOperationEnum`, MCP from the tool name, so the new operations are recorded
  without a catalog change. The S3 lifecycle wrappers were renamed to the names `S3Operations` and the Warden scope
  map use, `GetBucketLifecycleConfiguration` and `PutBucketLifecycleConfiguration` (they were `GetBucketLifecycle`
  and `PutBucketLifecycle`, which this item's text also used). S3 error codes reach the error-kind breakdown as
  thrown (`NoSuchVersion`, `MethodNotAllowed`, `IllegalVersioningConfigurationException`); REST, WebSockets, and MCP
  have no error-kind breakdown. Gauges: `AnalyticsGaugeEnum` gains `ContainerNoncurrentVersions` (33),
  `ContainerNoncurrentBytes` (34), and `ContainerDeleteMarkers` (35), per container and cluster scope, read from
  `ContainerStatistics` by `AnalyticsGaugeCollector`, with the same `MaxContainers` cap and `(other)` fold; a
  container is sampled only while it holds noncurrent versions or markers, plus one zero reading after. Counters:
  `PepperXTelemetry.RecordVersioning(VersioningTelemetryKindEnum kind, long count, ContainerVersioningStateEnum
  state)` emits `pepperx.versioning.versions_created`, `.delete_markers_created`, `.versions_deleted_permanently`,
  and `.versions_removed_by_retention`, labelled `pepperx.versioning` (`enabled`, `suspended`, `unversioned`) only.
  No call site exists yet, because counting at the protocol layer would miss RESP and double count once the engine
  counts. **The engine must call it** (V1 to V4): `ObjectWriteService` when a write keeps the superseded version as
  noncurrent (`VersionCreated`, 1; a Suspended write that replaces the null version does not count);
  `ObjectDeleteService` when a delete without a version ID leaves a marker (`DeleteMarkerCreated`, 1; a delete in an
  Enabled container that keeps the previous current version also counts `VersionCreated`, 1), and when a delete names
  a version ID and removes a version or marker (`VersionDeletedPermanently`, 1, also from `DeleteObjects` and bulk
  delete, per entry); `VersionRetentionService` per sweep batch (`VersionRemovedByRetention`, the number of versions
  and markers removed). Grafana: a Versioning row in `pepperx-s3.json` (operation rate, errors, p95 of the six S3
  operations; the four counters, and the same by `pepperx_versioning`) and in `pepperx-overview.json` (four stats).
  Dashboards: the error kinds and operations render as recorded (the Errors panel does not translate codes); the
  three gauges are in both dashboards' `CONTAINER_GAUGES` and `CLUSTER_GAUGES`, and the mock data has the new S3
  operations and error kinds. The SDKs' gauge enums (C# `AnalyticsGaugeEnum`, Python, JavaScript) do not list the
  three gauges yet (V16). Tests: `AnalyticsProtocol` and `AnalyticsProtocolMemory` gain T-ANL-95 (operation names on
  four protocols), T-ANL-96 (gauges, with the counters set through `AdjustVersionCountersAsync`), and T-ANL-97
  (counters and their label through a `MeterListener`); every analytics suite passes on both targets.

### V13. Warden: data plane and RBAC

Status: Done · Depends on: V6, V9 · Decision: D3

- [x] V13.1 `ResourceTypeEnum.ObjectVersion`; permission catalog, seeded roles (administrator roles get
      `ObjectVersion:Delete`), migrations in all four providers, effective-permission evaluation.
- [x] V13.2 Scope map: S3 (`DeleteObject`/`DeleteObjects` entries with a version ID: `ObjectVersion:Delete`;
      `ListObjectVersions`, versioned reads: `Object:Read`; versioning and lifecycle configuration: `Container:Read` to
      read and `Container:Update` to write), REST, WebSockets, MCP, the same mapping. A `DeleteObjects` body is
      inspected: any entry with a version ID requires `ObjectVersion:Delete`.
- [x] V13.3 Response rewriting for `ListVersionsResult` and lifecycle XML (bucket names), and REST version listings.
- [x] V13.4 Audit records name the version ID for permanent deletes.
- [x] V13.5 Warden management API and OpenAPI document the new resource type; the breach suite gains cross-tenant
      version reads and deletes.

Acceptance criteria: a tenant user without `ObjectVersion:Delete` can overwrite and delete (leaving markers) but
cannot permanently remove a version.

Log:

- 2026-12-11, commit 3ca3f2e on branch worktree-agent-ac05c052c570bf87a (Warden only; no node code touched).
  `ObjectVersion` appended to `ResourceTypeEnum` and `ObjectVersionDeleted` to `AuditEventTypeEnum`. Built-in roles
  are seeded in code and refreshed in place at startup, and resource types are stored as strings, so no migration was
  needed in any provider. `ContainerAdmin` gains `ObjectVersion` and `TenantAdmin` has it through `All`; no other
  built-in role has it. A grant on `Object` does not imply `ObjectVersion`. Scope-map rows were added for REST, WebSockets, MCP, and S3 as
  in the Appendix. `OperationScopeMap.WithVersionId` turns a delete with a version ID (any spelling, any value,
  including `null`) into `ObjectVersionDelete` (`ObjectVersion:Delete`). S3 `DeleteObjects` bodies are buffered up to
  `dataPlane.s3Protocol.deleteObjectsBodyLimitBytes` (4 MiB, 64 KiB to 64 MiB), aws-chunked bodies are decoded, and
  the body is forwarded unchanged. A body that is unreadable or too large counts as naming a version. When the body is
  over budget the request gets a 503 `SlowDown`. `ListVersionsResult` `<Name>` is rewritten. Lifecycle XML carries no
  bucket names, and REST version pages carry no container names, so they need no rewriting. Denials carry the version
  IDs in `statusDescription`. Accepted permanent deletes are audited as `ObjectVersionDeleted`: at response time for
  REST, S3, and WebSockets, and at forward time for MCP. The dashboard knows the new type and event. The tests are the
  new `WardenVersioning` suite and the new breach rows, and they pass on all four providers. Still to do once V6 to
  V10 land:
  (1) remove the `_AwaitingNode` entries from `WardenCoverageSuite`, which keep the rows written ahead of the node
  from being reported as stale;
  (2) the S3 operation names in `S3Operations` must match the map (`ListObjectVersions`, `GetBucketVersioning`,
  `PutBucketVersioning`, `Get/PutBucketLifecycleConfiguration`, `DeleteBucketLifecycle`), and `WardenS3Suite`'s
  `versionId` expectations will change;
  (3) the WebSocket `VersionId` envelope field and the MCP `versionId` argument must be what V10 ships;
  (4) add a breach row for S3 `ListObjectVersions` on a foreign bucket, which was left out because today's node
  answers 501;
  (5) run the acceptance check end to end against a versioned container.
- 2026-12-12 (V17 integration): (1) the `_AwaitingNode` entries are gone and `WardenCoverage` passes with the node's
  routes, operations, and tools; (2) `S3Operations` names match the map and `WardenS3` passes; (3) the envelope
  field and MCP argument are what V10 shipped; (4) `WardenBreach` gains "ListObjectVersions of B's bucket" for every
  foreign name; (5) `WardenVersioning`, `WardenAuthorization`, and `WardenBreach` pass on SQLite, PostgreSQL,
  MySQL, and SQL Server (27 cases per provider), and the Warden Postman collection's `Editor` permanent-delete
  refusal passes against a Warden in front of a Durable node. Warden's REST surface exposes
  `x-pepperx-version-id` and `x-pepperx-delete-marker` to browsers, and its S3 surface `x-amz-delete-marker` with
  `x-amz-version-id`.

## Phase 3: Product surfaces

### V14. Node dashboard

Status: Done · Depends on: V9

- [x] V14.1 Containers view: versioning state with Enable and Suspend actions (with a confirmation that it cannot be
      returned to unversioned), retention settings form, noncurrent counters.
- [x] V14.2 Objects view: "Show versions" toggle; per-object version history drawer (version ID, date, size, ETag, marker,
      latest) with download, restore as current, and permanent delete (confirmation); deleted keys (latest is a marker)
      shown with an Undelete action when versions are shown.
- [x] V14.3 Capacity view: noncurrent bytes and counts; Backups dialog: "Include all versions".
- [x] V14.4 i18n in all six languages, tests, `dashboard/qa`.

Log:

- 2026-12-11: Built against the Appendix contract, in parallel with V9, so it is verified against mocked clients and
  `fetch` only (`dashboard/src/components/__tests__/versioning.test.jsx`, 19 cases); `npm test`, `npm run lint`, and
  `npm run build` pass. The client (`dashboard/src/utils/api.js`) has every Appendix route: `getVersioning`,
  `setVersioning`, `getRetention`, `setRetention`, `listVersions` (GET with markers) and `enumerateVersions` (POST),
  `readObject`, `readMetadata`, and `deleteObject` with `versionId`, `restoreVersion`, and `createBackup` with
  `includeVersions`. The UI is one shared file, `dashboard/src/components/Versioning.jsx`, used by
  `ContainersView`, `ObjectsView`, and the views' row menus, so the Warden copy stays identical. Retention and
  versioning changes apply at once from the container detail rather than with its Save. Assumptions about the
  server, to check when V9 lands: a null version is addressed as `versionId=null` and listed with `VersionId` null
  or `"null"`; `/v1.0/admin/stats` `Containers` entries carry `NoncurrentVersionCount`, `NoncurrentBytes`, and
  `DeleteMarkerCount` (Capacity shows nothing extra when they are absent); a delete marker read by version ID
  answers 405 with `x-pepperx-delete-marker: true` (a 405 without the header is also treated as a marker on version
  reads); one key's history is `GET .../versions?prefix=<key>` filtered to that key, which assumes the key sorts
  first among the keys it prefixes; a container record without `VersioningState` (an older node) hides every
  versioning control. The `qa/modals.mjs` versions step runs when `PEPPERX_QA_VERSIONED_CONTAINER` names a
  versioned container. The CHANGELOG entry is left to V20.

### V15. Warden dashboard

Status: Done · Depends on: V13, V14

- [x] V15.1 The same container and object features in `dashboard/warden/src` (through Warden's REST surface), hidden or
      disabled when the signed-in user lacks the permission.
- [x] V15.2 Roles and permissions pages list `ObjectVersion` and its operations; audit filters include version deletes.
- [x] V15.3 i18n in all six languages, `PARITY.md`, `ROUTES.md`, tests.

Log:

- 2026-12-11: V15.1 and V15.3. The copied views in `dashboard/warden/src` carry the same edits as the node
  dashboard, and `Versioning.jsx`, `api.js`, the `versioning.*` catalog keys, and the shared test are identical
  copies. Gating uses the mechanism the copied views already use for multi-delete: `DataPlaneProvider` now also
  supplies `mayDo(resourceType, operation)` from `can(whoami, ...)`, and `Versioning.jsx` asks it for `Object:Read`
  (Show versions, Versions, Download), `Object:Update` (Restore as current), `ObjectVersion:Delete` (Delete
  permanently, Undelete), and `Container:Update` (Enable, Suspend, retention). `can` already honors grants of any
  resource type name, so `ObjectVersion` needs nothing more here once V13.1 adds it to the server. Versions download
  through `WardenDataClient.downloadObject` with `{ versionId }`; the tenant view of Capacity shows each container
  record's noncurrent figures. `src/warden/__tests__/versioning.test.jsx` (6 cases); `npm test`, `npm run lint`,
  `npm run i18n:check`, and `npm run build` pass. `PARITY.md` and `ROUTES.md` updated. V15.2 (roles, permissions,
  and audit filters for `ObjectVersion`) is left to the Warden RBAC work.
- 2026-12-12 (V17): V15.2 confirmed: `RESOURCE_TYPES` in `src/warden/views/admin/resources.jsx` (the roles,
  permissions, and assignment pages' resource type lists) has `ObjectVersion`, `AUDIT_EVENTS` (the Audit page's
  event filter) has `objectVersionDeleted`, and both have labels in all six languages. `npm test` (31 files, 471
  tests), `npm run lint`, `npm run i18n:check`, and `npm run build` pass on the merged branch.

### V16. SDKs

Status: Done · Depends on: V9, V10, V13

- [x] V16.1 C#, JS, Python: container versioning and retention methods, version listing with paging helpers, `versionId`
      on read, metadata, and delete, restore, models (`VersionId`, `IsLatest`, `IsDeleteMarker`), delete results.
- [x] V16.2 WebSocket and MCP clients: the V10 operations.
- [x] V16.3 Warden management clients: `ObjectVersion` resource type.
- [x] V16.4 READMEs and an example per SDK (enable versioning, overwrite, list versions, restore); tests against a live
      server.

Log:

- 2026-12-11: C# (`PepperXRestClient.Versioning.cs`, `PepperXWebsocketClient.Versioning.cs`, models
  `ContainerVersioningStateEnum`, `ContainerRetentionSettings`, `ObjectVersion`, `ObjectVersionPage`,
  `ObjectVersionQuery`, `ObjectDeleteResult`, `ObjectVersionRestoreResult`), JS (`getVersioning`, `setVersioning`,
  `getRetention`, `setRetention`, `listVersions`, `enumerateVersions`, `versionPages`, `allVersions`,
  `deleteObjectResult`, `restoreVersion`, `{ versionId }` options), and Python (`read_container_versioning`,
  `set_container_versioning`, `read_container_retention`, `set_container_retention`, `list_versions`,
  `enumerate_versions`, `iterate_version_pages`, `iterate_versions`, `delete_object_with_result`, `restore_version`,
  `version_id=`). The paging helpers follow `NextKeyMarker` and `NextVersionIdMarker`. With a version ID, a 404
  `NoSuchVersion` raises the typed error instead of reading as missing (a plain 404 is still null or false); a 405 is
  `MethodNotAllowed` (C# reads `x-pepperx-delete-marker` into `MethodNotAllowedException.IsDeleteMarker`), and
  `HEAD` of a marker's version ID is false. The REST delete result is built from the headers (no
  `PromotedVersionId`, which only WebSockets report). The WebSocket clients list one key's versions through the
  envelope `Key`. The SDKs have no MCP client (V16.2 covers WebSockets only). The C# naming follows the existing
  `ReadContainerAsync`/`SetContainerDefaultTtlAsync`; JS keeps `getVersioning`/`setVersioning`. Warden enums gain
  `ObjectVersion` and `ObjectVersionDeleted` (the JS and Python audit enums still lack the older `NodeDrained` and
  `NodeUndrained`; not in scope). `sdk/fixtures` holds only analytics and auth vectors, so it is unchanged. Examples:
  `Sdk.ConsoleApp -- versioning`, `examples/versioning.mjs`, `examples/versioning.py`. Unit tests pass in all three
  (C# `SdkVersioning` 9 cases, JS `test/versioning.test.ts` 17, Python `tests/test_versioning.py` 19, plus each
  SDK's full offline suite). The live versioning tests are skipped unless `PEPPERX_VERSIONING=1`. Run from Python
  against this branch's node, the unversioned case passes and the versioned cases fail (writes still return version
  `null`, old version reads are 501) until V1 to V3 land.

### V17. Tests: suites and client scripts

Status: Done · Depends on: all behavior items

- [x] V17.1 `src/Test.Shared/Suites/VersioningSuite.cs` (engine, Durable and Memory): the model end to end, promotion,
      suspended `null` versions, counters, retention, expiry, every delete path, concurrency.
- [x] V17.2 `S3VersioningSuite.cs` with AWSSDK.S3; `ExternalClientSuite.S3.cs` additions; REST, WebSocket, MCP, RESP
      cases; `Warden/WardenS3EndToEndSuite.cs` and the RBAC suite.
- [x] V17.3 `tests/AwsCliTest.sh`/`.bat` (`put-bucket-versioning`, `list-object-versions`, `get-object --version-id`,
      delete marker undelete, lifecycle round trip) and `tests/MinioClientTest.sh`/`.bat` (`mc version enable`,
      `mc ls --versions`, `mc undo`), both in node and Warden mode. (Node mode passes; Warden mode runs in V22.4.)
- [x] V17.4 All suites registered so `Test.Automated`, `Test.Xunit`, and `Test.Nunit` run them; CI green.

Log:

- 2026-12-12: Integration pass on the merged branch (every item through V21).
  - Fixes: `S3ProtocolHandler.Versioning.cs` was a partial class of a class that was not partial on `main`; it is
    now `S3VersioningHandler` (plus `S3LifecycleSubset`), a separate class the handler wires and calls.
    `PepperXRestClient.Versioning.cs`, `PepperXWebsocketClient.Versioning.cs`, and
    `ExternalClientSuite.Versioning.cs` extend classes that were already partial on `main`, so they stay.
    `Api/ObjectVersions.cs` held eight classes and is split one per file.
  - Metadata by version (the leftover of V3, V6, and V9): S3 `PutObjectTagging`/`DeleteObjectTagging` with
    `versionId`, REST `PUT .../object/metadata?versionId=`, WebSocket `ObjectUpdateMetadata` with `VersionId`, and
    MCP `pepperx_object_update_metadata` with `versionId` (new schema argument) go through
    `ObjectWriteService.UpdateMetadataAsync(container, key, request, versionId, token)`: a noncurrent version takes
    labels and tags in place, its metadata object is `400`, an unknown version `404 NoSuchVersion`, a marker `405`.
    The 501 is gone from the code, OpenAPI, `S3_API.md`, `REST_API.md`, `WEBSOCKETS_API.md`, `MCP_API.md`, and the
    SDK doc comments.
  - Backups: `IncludeVersions` flows from REST, WebSockets, and MCP to `BackupService` and is honored (restored into a
    versioned container, a backup with versions recreates both versions, one without only the current one). The
    `backups` table gains `include_versions` (in unreleased migration 8, as migration 7 took late additions), so a
    backup record read back reports it.
  - SDK gauge enums (C#, JS, Python) list the three versioning gauges; `sdk/fixtures` holds no gauge list.
  - CORS: the node's REST surface exposes `x-pepperx-version-id` and `x-pepperx-delete-marker`.
  - Tests added or changed: `VersioningProtocol` `VersionedMetadataUpdate` and `VersionedBackupIncludeVersions`
    (Durable only), `McpSchemas` checks `pepperx_object_update_metadata` `versionId`; `S3Versioning`
    `TaggingByVersion` tags a noncurrent version and expects 405 for a marker; T-BIN-86 expects the delete result;
    T-API-51 and the Warden REST CORS case check the version headers; `WardenBreach` ListObjectVersions row.
  - Full `Test.Automated` (Durable and Memory targets, test PostgreSQL on 127.0.0.1:5433): 6567 cases, 6516
    passed, 49 skipped, 2 failed, both analytics sampling and timing cases on the pre-existing flake list or next to
    it: `[Memory] T-ANL-89` (4 slow requests in a minute, limit 3; passes on re-run) and `[Memory] T-ANL-91` (a
    1-in-100 Zipf sample misses `zipf:4`; fails again on re-run, as it did on the branch before this pass, on the
    flake list, unrelated to versioning). `WardenVersioning`, `WardenAuthorization`, and `WardenBreach` with
    `--provider postgresql`, `mysql`, and `sqlserver`: 27 passed per provider.
  - Client scripts against a Memory node built from this branch (S3 on 127.0.0.1:18101, `S3.AllowAnonymous` true):
    `tests/AwsCliTest.sh` 60 passed, 0 failed; `tests/MinioClientTest.sh` 42 passed, 0 failed (mc from the pinned
    image).
  - SDK live tests with `PEPPERX_VERSIONING=1` against that node: C# `SdkVersioning`, `SdkVersioningLive`, and
    `SdkUnit` 125 passed, 5 skipped (the binary-key live cases need `PEPPERX_M24=1`); JS `vitest run` 208 passed,
    4 skipped (the versioning live file runs its 3 cases), lint, typecheck, and build pass; Python `pytest` 260
    passed, 5 skipped (`tests/test_versioning.py` 22 passed). The versioning examples (`Sdk.ConsoleApp --
    versioning`, `examples/versioning.mjs`, `examples/versioning.py`) run to completion.
  - Dashboards on the merged branch: `dashboard` 12 files, 306 tests, lint and build pass; `dashboard/warden` 31
    files, 471 tests, lint, i18n check, and build pass.

### V18. Postman

Status: Done · Depends on: V6, V9, V13

- [x] V18.1 `postman/PepperX.postman_collection.json`: a REST "Versioning" folder and an S3 "Versioning" folder
      (enable, put twice, list versions, get by version, delete, undelete, permanent delete, lifecycle put/get/delete),
      with test scripts and captured variables (`versionId1`, `versionId2`, `deleteMarkerVersionId`); the S3 folder
      description corrected (signatures are verified when `S3.AllowAnonymous` is false; versioning supported).
- [x] V18.2 `postman/PepperX.Warden.postman_collection.json`: the `ObjectVersion` permission in roles and permissions
      requests.
- [x] V18.3 Newman green against fresh stacks.

Log:

- 2026-12-11: V18.1 and V18.2.
  - `PepperX.postman_collection.json`: REST > Versioning (33 requests, its own container `{{container}}-versions`,
    between Binary and empty keys and Memory mode) and S3 > Versioning (25 requests, its own bucket
    `{{container}}-s3versions`, before Cleanup), with the flows of V18.1 plus the container counters, a truncated
    `versions/enumerate` page, invalid version ID `400`, marker metadata, `NoSuchVersion`, retention out of range,
    a `null` version written while suspended, a versioning configuration without `Status` (`400`), and the lifecycle
    read back over REST as retention. Captured collection variables `versionId1`, `versionId2`,
    `deleteMarkerVersionId`, `restoredVersionId` (not added to the environment file: an environment value, even
    empty, would shadow the captured collection value). The collection, S3 folder, and `s3AccessKey`/`s3SecretKey`
    descriptions now say signatures are verified when `S3.AllowAnonymous` is false and versioning and the lifecycle
    subset are supported. `postman/README.md` counts (328 = 276 REST + 52 S3; Warden 162) and folder notes.
  - `PepperX.Warden.postman_collection.json`: Permissions creates a permit and a deny over `ObjectVersion:Delete`
    and reads one back; Bob's effective permissions assert `Editor` has no `ObjectVersion`; Containers, after the
    data-port create, enables versioning, writes two versions, lists them, signs Bob in again, and shows an `Editor`
    reading a version (`200`) and deleting with a marker (`204`) but refused a permanent delete (`403`), which the
    tenant administrator then makes (`204`); cleanup deletes both permissions.
  - Newman, this branch's build: PepperX collection on a fresh Memory node, 317 requests and 832 assertions, 0
    failures (11 Durable-only or `allowRestart` requests skipped); the S3 folders also pass with
    `S3.AllowAnonymous` false (53 requests, every signature verified). Warden collection on a fresh SQLite Warden
    in front of that node: 162 requests, the 14 new ones pass; 7 assertions fail before and after this change (token
    `principalType` now answers lowercase, `administrator`/`user`/`credential`, against the collection's
    PascalCase, and the API-key requests need `adminApiKey`). V18.3 stays open for a Durable run and for those 7.
- 2026-12-12 (V17 integration): `docs/WARDEN_REST_API.md` says `principalType` and `scheme` are lowercase, as the
  server answers, so the collection's four token tests now expect `administrator`, `user`, `credential`, and
  `adminApiKey`. Newman on this branch's build: PepperX collection against a fresh Durable node (test PostgreSQL)
  with a Memory node for the Memory folder, 329 requests and 857 assertions, 0 failures; against the Memory node
  alone, 317 and 832, 0 failures. Warden collection against a fresh SQLite Warden (all six surfaces, `adminApiKey`
  set) in front of the Durable node: 162 requests and 244 assertions, 0 failures. V18.3 done.

### V19. Documentation

Status: Done · Depends on: all behavior items

- [x] V19.1 New `docs/VERSIONING.md`: concepts, states, the model, every protocol, retention, capacity, backups, Memory
      mode, Warden permissions, examples on each protocol.
- [x] V19.2 `docs/S3_API.md` (supported operations, versioning section, lifecycle subset, errors, What is not
      implemented, Through Warden), `REST_API.md`, `WEBSOCKETS_API.md`, `MCP_API.md`, `RESP_API.md`, `DATA_TYPES.md`
      (D1), `BACKUPS.md`, `MEMORY_MODE.md`, `OPERATIONS.md`, `ANALYTICS.md`, `WARDEN.md`, `WARDEN_REST_API.md`,
      `docs/README.md` index, `sdk/README.md`.
- [x] V19.3 `S3_IMPROVEMENTS_PLAN.md`: S16's versioning tasks point here; versioning leaves its Deferred table.
- [x] V19.4 Human-voice review; every example run as written. (Claude, 2026-12-13)

Log:

- 2026-12-11: V19.1 to V19.3, documentation only. New `docs/VERSIONING.md` (why, states and transitions, version
  IDs, the model with a worked example, every delete path, D1, reads without a version ID, S3 with AWS CLI examples,
  REST with curl, WebSockets, MCP, RESP, retention with both views and the sweep, capacity and Memory-mode eviction,
  backups and rehydrate, Warden permissions, dashboards, limits). "Versioned containers" sections added to
  `RESP_API.md`, `DATA_TYPES.md`, `BACKUPS.md` (also `IncludeVersions` in the field and WebSocket/MCP tables, the
  `Noncurrent` and `DeleteMarker` extent states), and `MEMORY_MODE.md`; `OPERATIONS.md` (the retention sweep setting,
  already in the environment table, now explained under Backups, plus an alert bullet); `docs/README.md` index;
  `sdk/README.md` one paragraph (the SDK READMEs are V16); links to `VERSIONING.md` from the versioning sections of
  `S3_API.md`, `REST_API.md`, `WEBSOCKETS_API.md`, `MCP_API.md`, and `WARDEN.md`. `WARDEN_REST_API.md` already
  lists `ObjectVersion` (V13). `ANALYTICS.md` is left to V12, which has not defined the versioning operations and
  gauges yet. `S3_IMPROVEMENTS_PLAN.md`: S16.4, S16.5, and the versioning part of S16.6 struck through as superseded,
  versioning removed from the Deferred table and its gap row, both pointing here. Statements written from the Model
  and D1 to D9 that the engine (V1 to V5, V11) must make true, to check in V19.4: a write in a suspended container
  replacing the `null` version; markers from every delete path including expiry, `RENAME`/`RENAMENX`/`MOVE`, and
  batched `FLUSHDB`/`FLUSHALL`; `COPY` and `RENAME` keeping the destination's previous string as noncurrent;
  in-place string commands (`APPEND`, `SETRANGE`, `SETBIT`, `INCR` family) creating a version each; keyspace
  notifications `del`/`set`/none (V3.4); a delete marker reaching WebSocket subscribers as `Deleted`; ordering by
  `VersionSequence`; retention semantics (days from `NoncurrentSinceUtc`, `NewerNoncurrentVersions` alone removes
  nothing, lone-marker cleanup, leader-elected sweep, debug line per pass, retained when a backup references the
  version); Memory-mode accounting of versions and markers and eviction of noncurrent versions first under every
  policy but `noeviction` (including `volatile-*`); backups with `IncludeVersions`, restore as new versions, chain
  recreation into an empty container with original version IDs, versioning state and retention in the backup,
  `rehydrate --mode Rebuild` rebuilding noncurrent versions but not markers.
- 2026-12-13: V19.4. Every example in `docs/VERSIONING.md` (S3, REST, WebSockets, MCP, RESP, lifecycle) run as written
  against a Memory node. Each statement group above confirmed, live where Memory mode can show it (suspended writes
  replacing `null`; markers from `DEL`, `UNLINK`, `GETDEL`, `RENAME`, `RENAMENX`, `MOVE`, lazy expiry, and `FLUSHDB`;
  `COPY` and `RENAME` keeping the destination's previous value; in-place string commands; keyspace notifications; a
  marker reaching WebSocket subscribers as `Deleted`; structured history from V23 to V27) and in code otherwise
  (the expiry sweeper, the atomic Durable `FLUSHDB`, `VersionSequence` ordering, retention, Memory-mode accounting and
  eviction, `IncludeVersions` backups, rehydrate). Doc fixes: the example version ID (its time prefix decoded to a
  far-future date) replaced with a real one; version IDs sort by time only within one node; a suspended write or
  delete also removes a noncurrent `null` version. One statement above was wrong in this Log, not in the doc:
  `NewerNoncurrentVersions` alone does remove the older versions. Follow-up: the `pepperx_versioning_*` counters
  miss versions and markers made by RESP commands and expiry (the docs say so).

### V20. README, Docker Hub pages, CHANGELOG

Status: Done · Depends on: V19

- [x] V20.1 `README.md`: capabilities table (object versioning), the "Not a full S3" bullet, the S3 row of the protocol
      table, version strings.
- [x] V20.2 `DOCKERHUB_README.md` and `docs/DOCKERHUB_README.md`.
- [x] V20.3 `CHANGELOG.md`: a versioning entry under "PepperX server" and "PepperX.Warden" in `Added`, then the
      `## [Unreleased]` section becomes `## [0.3.0] - <date>` with a fresh empty `## [Unreleased]` above it.

Log:

- 2026-12-11: README (capabilities row, "Not a full S3", S3 protocol row, documentation table, status and Warden as
  shipping in 0.3.0, the Warden quick start pulling `v0.3.0` images), both Docker Hub pages (versioning lines, the
  retention sweep variable, Warden images from v0.3.0, upgrading from 0.2.0), and CHANGELOG `[0.3.0] - 2026-12-11`
  with a lead paragraph, upgrade notes for migration 8, the versioning bullets grouped first under PepperX server, a
  dashboards bullet, and compare links.

### V21. Version 0.3.0

Status: Done · Depends on: V20 · Decision: D9

- [x] V21.1 `src/Directory.Build.props`, both dashboards' `package.json` (and lock files), the SDKs (`.csproj`,
      `package.json`, `pyproject.toml`, version constants), the compose files' default image tags
      (`docker/compose*.yaml`), docs and READMEs that name `0.2.0` as the current version, OpenAPI info versions.
- [x] V21.2 A search for `0.2.0` afterwards finds only historical references (CHANGELOG, "since 0.2.0" prose).

Log:

### V22. Build, publish, and update the local stack

Status: Done · Depends on: V21

- [x] V22.1 Full test pass (`Test.Automated` in Durable and Memory mode, dashboards' tests, SDK tests).
- [x] V22.2 Merge `feature/versioning` into `main`, push `main`.
- [x] V22.3 `./build-all.sh v0.3.0` (server, dashboard, Warden, Warden dashboard images to Docker Hub with `v0.3.0` and
      `latest`).
- [x] V22.4 Update the local Warden stack to `v0.3.0` (`docker/update.sh --warden`, or a local rebuild for images run as
      `local`), confirm health, and run the AWS CLI versioning script against it.

Acceptance criteria: `main` carries 0.3.0, the images are published, and the local stack runs them with versioning
working end to end.

Log:

- 2026-12-11: `main` fast-forwarded to `feature/versioning` (df7411d) and pushed. `./build-all.sh v0.3.0`
  pushed `pepperx-server`, `pepperx-dashboard`, `pepperx-warden`, and `pepperx-warden-dashboard` at `v0.3.0` and
  `latest`. `docker/update.sh --warden` moved the local Warden stack from locally built images to the published
  `v0.3.0` images; every service came up healthy. `tests/AwsCliTest.sh` through Warden with a temporary
  tenant-admin credential (removed afterwards): 60 passed, 0 failed, including the versioning and lifecycle
  sections (this also closes V17.3 for Warden mode).

## Phase 4: Structured value history (D10)

Design: a noncurrent structured version is a copy of the value, not a file. Durable: an `extents` row in state
`Noncurrent` with its own extent id and a copy of the member rows (the existing per-type copy queries), taken inside the
command's transaction by `PostgresqlEngineSession.PrepareChangeAsync` before the command's first change, discarded at
`EndCommandAsync` when the command changed nothing; the live row then gets a new `VersionId` and `version_seq`. Whole-value
replace and delete move the live row to `Noncurrent` with its rows intact (no copy). Memory: a clone of the value kept as
a `MemoryVersion`, charged against the memory limit. Promotion is a state flip (Durable) or re-registration (Memory).
Noncurrent rows are never indexed by search, never swept for field or member expiry, and never fire time series rules.

### V23. Durable engine

Status: Done

- [x] V23.1 `PostgresqlStructuredVersioning.CopyToNoncurrentAsync` (rows, labels, tags; vector sets and time series rules
      included); ~~`InsertExtentAsync` with an explicit `version_seq`~~ (the copy is one server-side
      `INSERT ... SELECT` from the live row, which carries `version_id` and `version_seq` over without a round trip).
- [x] V23.2 `PrepareChangeAsync` (idempotent per command; Suspended rules: a `null` live version is changed in place,
      a real version ID is copied and the key's other `null` versions are reclaimed); `EndCommandAsync` assigns the new
      version ID, discards an unused copy, and handles a value emptied by the command; counter deltas flushed once per
      command.
- [x] V23.3 `RetireAsync` keeps structured values as `Noncurrent` (replace, delete, `FLUSHDB`, expiry); `RENAME` and
      `MOVE` keep the source's value.
- [x] V23.4 Every content-changing call site prepares; `StrictVersionChecks` test hook makes an unprepared change throw.

Log:

- 2026-12-11: Done.
  - Copy: `PrepareChangeAsync` locks the live row E and inserts a `Noncurrent` copy N with a new extent id and E's
    `version`, `version_id`, `version_seq`, then copies the member rows (hash rows keep `expires_utc` and ordinal; time
    series copy `ts_rules`; vector sets copy `vset_meta` and `vset_elements`), labels, and tags. N's member counters
    subtract what the command already removed through lazy expiry. N has `snapshot_utc` NULL. At `EndCommandAsync` a
    changed E gets a new version ID and `nextval('extents_version_seq')`; an unchanged command deletes N. Counter
    deltas (objects, bytes, noncurrent count and bytes, markers) are flushed once per command.
  - Bookkeeping (`ChangedInPlace`, no version): field and member TTL (set, persist, lazy and swept expiry), consumer
    groups, consumers, and pending entries, encoding hints. No-op commands (HDEL, SREM, ZREM, LREM, XDEL, VREM,
    VSETATTR of a missing member, SADD of members all present, ZADD with unchanged scores, a whole-list LTRIM) copy
    nothing. HSET of an unchanged value still makes a version (it is a write in Redis).
  - Suspended: a `null` live version changes in place; a real version is copied, and the key's other noncurrent `null`
    version and `null` marker are reclaimed when the command ends (`SettlePreparedAsync`), not at prepare time, so a
    command that changes nothing reclaims nothing.
  - Replace and delete: `RetireAsync(..., keepCurrent)` keeps a structured E as `Noncurrent` with its member rows
    (`DEL`, `UNLINK`, overwrites, `FLUSHDB`, `FLUSHALL`, TTL expiry, `*STORE` destinations). A command that empties a
    value (or deletes one it already copied) keeps the copy and tombstones E; a marker follows. `SINTERSTORE`,
    `SUNIONSTORE`, and `SDIFFSTORE` add a marker only when the result is empty. `RENAME` and `MOVE` copy the source
    to a noncurrent version at the source key (with its version ID) before the row moves; the moved row is a new
    version at the destination.
  - M7 (the metadata object of a noncurrent structured version): N shares E's current D37 snapshot file through
    `file_extent_id` (with `storage_location` and `has_metadata_object` set) when E has a metadata object and a
    `Snapshot` row with `source_extent_id = E` at E's `storage_location` exists; otherwise N has no file
    (`storage_location` empty, `has_metadata_object` false), which includes legacy pre-0.2.0 self-named snapshots. A
    value retired whole keeps its own `storage_location` and snapshot. The shared file stays referenced
    (`ExtentReferenceQueries.Referenced` counts `file_extent_id`, `ExtentReclaimer.OwnsFile` is false for such rows,
    and reclaiming N releases a retained snapshot). A promoted N keeps `file_extent_id` until it is reclaimed, so that
    snapshot file is retained a little longer than strictly needed.
  - Search indexes `Active` rows only; time series rule queries (`LiveSeries`, `LinkedKeys`,
    `RenameRuleDestination`, `DropRulesTo`) read current series only, so noncurrent copies never fire rules.
  - `StrictVersionChecks` (internal, on `PostgresqlDataTypeEngine`): a content change on a row neither prepared nor
    created by the command fails the command at `EndCommandAsync` in a versioned container.
  - Tests: `DataTypeEngineContractDurableVersioned` runs the whole contract suite with every container Enabled and
    `StrictVersionChecks` on. `StructuredLatestOnly` is replaced by nine Durable-only cases
    (`StructuredVersioningCases`: per command, MULTI, replace and delete, Suspended, promotion, compaction and
    blocking pops, search, retention, atomicity); V24 enables them for Memory by removing their `MemorySkips`.
  - Contracts for V24 and V25: a noncurrent structured version is an `extents` row with `state = 'Noncurrent'`,
    the version's own `version_id` and `version_seq`, and its member rows under its own extent id; read it with
    `PostgresqlStructuredValueMethods.ReadValueAsync(conn, tx, extent)`. Its metadata object, when
    `has_metadata_object` is true, is the header of the file at its `storage_location` (possibly a file owned by
    another row, named by `file_extent_id`). Promotion (`DeleteVersionAsync` of the current version) flips N to
    `Active` and it is mutable again.
  - Results (after merging V24 to V26 from `feature/versioning`, against a private PostgreSQL): contract suites
    Memory, Durable, and DurableVersioned 831 passed (with new T-ENG-136a and T-ENG-136b for the V25 operations
    `ValueReadVersionAsync` and `ValueRestoreVersionAsync`, which the coverage check found missing); Versioning,
    VersioningStructuredRead (the Durable noncurrent cases V25 marked as waiting on V23 now pass),
    VersioningStructuredMemory, Backup, S3Versioning, VersioningProtocol (Durable and Memory), StructuredValueRest,
    StructuredValueProtocol, the Durable engine, snapshot, JSON, time series, sketch, vector set, and rehydration
    suites: 713 passed, 0 failed, 14 skipped; 27 RESP and search suites: 958 passed, 0 failed, 7 skipped.
  - Strict check of the other suites: a local run with every container forced to Enabled and `StrictVersionChecks`
    on (not committed) passed 477 of 477 RESP, search, and data type cases with no strict-check failure. Failures
    seen only in that forced mode were expected versioned behavior (old snapshots and files are kept, so the purge
    cases fail) and cost: the 1,000,000-member and 100,000-entry budget cases copy the whole value on every command
    and filled a 3.9 GB test database, which is the O(value size) per command cost D10 accepts.
- 2026-12-12: M7 follow-up. Confirmed the note above: `MarkLiveSnapshot` moved a promoted N's `storage_location` to
  its own new snapshot but left `file_extent_id`, so the shared file stayed Retained until N was reclaimed. Now
  `RecordSnapshotAsync` (current branch) reads the live row's `file_extent_id` under `LockLive`, `MarkLiveSnapshot`
  clears it, and the old extent is released in the same transaction through `ReleaseRetainedReturning` (only when
  Retained and no backup or other row references it), then reclaimed with the record's `Released`. Promotion itself
  keeps `file_extent_id`, since N needs the file for its metadata object until it has a snapshot of its own. New
  Durable-only case `Versioning/StructuredPromotionSnapshot` (fails without the fix): one copy, the shared file is
  reclaimed at once after the promoted copy's own snapshot; two copies plus a backup, the file stays Retained after the
  promotion snapshot, after the other copy is removed, and through a janitor pass, and goes when the backup is deleted.
  Results (private PostgreSQL): Versioning (Durable and Memory), VersioningStructuredRead (Durable and Memory),
  VersioningProtocol (Durable and Memory), S3Versioning, Backup, DurableSnapshot, Rehydration, ExpiryRehydration, and
  DataTypeEngineContract (Memory, Durable, DurableVersioned): 1074 total, 1059 passed, 0 failed, 15 skipped.

### V24. Memory engine

Status: Done

- [x] V24.1 `RetireOrRemove` keeps structured entries; `PrepareChange` clones (`CloneForVersion`, all types) and
      registers the pre-image; `Settle` assigns the new version ID; emptied values keep the pre-image plus a marker.
- [x] V24.2 Every content-changing operation prepares; promotion re-registers field expiry, search, and the key index.

Log:

- Done. Model: `MemoryStore.PreparePreImage` (called through `MemoryEngineCore.PrepareChange` under the key's stripe, before
  the first change) clones the value with `MemoryValueCloner.CloneForVersion` (every type: sketches via `CopySketch`, vector
  sets rebuilt from their envelope, time series with rules and source key) into a detached `MemoryEntry` held on
  `MemoryEntry.PreImage`, with a copy of the metadata under a new extent ID and storage location, and charges it through
  `ReserveBytes` (so `noeviction` refuses the command with OOM before anything changed). ~~A flag on `MemoryEntry`~~ The
  pre-image records the entry's `Version` when taken: it is reused while the version is unchanged (one clone per command,
  and per key within `MULTI` commands) and released when stale. `ApplyEntryDelta(entry, reserved, versioned)` (every
  `Settle` and `SwapValue`) calls `RetainPreImage`: the clone becomes the key's newest `MemoryVersion` (state Noncurrent,
  the prior version ID and sequence, `NoncurrentSinceUtc`), queued for eviction, and the live entry gets a new version ID
  (null when suspended, dropping older null versions) and sequence. `SettleBookkeeping` and store field and member expiry
  pass `versioned: false` and release the pre-image. `DiscardChange` releases it on no-change paths; removal and retirement
  release it too.
- Rules as in the design: no version for SADD/ZADD of existing members, HDEL/SREM/ZREM/LREM/XDEL/XTRIM/VREM that remove
  nothing, LINSERT with a missing pivot, reads. HSET of an unchanged value, HINCRBY, ZINCRBY (also by 0), and VADD make one.
  Bookkeeping (no version): HEXPIRE family, HPERSIST, HGETEX TTL changes, SEXPIRE family, SPERSIST, SADDEX TTL-only,
  EXPIRE/PERSIST, XGROUP *, XREADGROUP, XACK, XNACK, XCLAIM, XAUTOCLAIM, XACKDEL that only acknowledges, sketch allocation
  changes a command does not report as a write. An expiry time already in the past that removes fields or members is
  treated as bookkeeping. Time series: write commands open series through a write keyspace that prepares each existing
  series it opens (compaction destinations included); `Complete` keeps a version for each saved series and releases the
  rest; a series created in the command settles as bookkeeping.
- Whole-value paths: `RetireOrRemove` keeps any value except a collection a command emptied (hash, list, set, sorted set,
  vector set with no members) and a suspended null version; so DEL/UNLINK, replace (`Replace`, `ValueReplace`, RESTORE,
  COPY REPLACE, SORT STORE, *STORE), FLUSHDB, and expiry keep the value as noncurrent. An emptied value: the pre-image is
  retained by the settle, then the empty entry is removed and a marker added. `RetireEntry` also leaves the time series
  label index. RENAME/MOVE in a versioned container copy with `CloneForVersion` (sketches and vector sets work; M5 cost)
  and keep the source under a marker. COPY still refuses sketches and vector sets.
- Promotion (`PromoteNewestVersion`) re-registers key expiry, field and member expiries, the time series label index, and
  search; the promoted value is an ordinary mutable entry.
- M7 (Memory): structured values in Memory mode carry no stored metadata object (no payload record at their location); the
  clone copies the metadata flags, labels, tags, and content type, and gets its own storage location so reclaiming a
  dropped clone's tombstone never touches the live key's location.
- Accounting: a clone is entry bytes of its type and container accounted bytes from prepare; `NoncurrentVersionCount` and
  `NoncurrentBytes` include it; eviction (D8) drops clones oldest first through the existing version queue; retention
  and permanent deletes drop them as any noncurrent version.
- `MemoryStore.StrictVersionChecks` (process-wide test hook): a versioned content settle that changes the value's bytes
  without a pre-image throws, except for an entry the command created. The new suite runs with it on.
- Contract for V25: a structured noncurrent version is a `MemoryVersion` in `MemoryContainer.SnapshotVersions(key)` /
  `MemoryStore.GetVersionById(extentId)`; `version.Entry.Value` is the cloned `MemoryValue` (never mutated after retain);
  read it under the key's stripe and build the envelope with `MemoryValueOperations.ToEnvelope(version.Entry.Value)`
  (then `ValueEnvelopePager.Page` as `ValueReadAsync` does). Metadata: `version.Metadata` (also `version.Entry.ToExtent()`,
  State Noncurrent): VersionId, VersionSequence, ValueType, SizeBytes/MemberBytes, Labels, Tags, ContentType, ExpiresUtc,
  CreatedUtc, LastUpdateUtc, NoncurrentSinceUtc, HasMetadataObject (false in practice). Restore: clone again with
  `CloneForVersion` and `Replace`.
- Tests: `VersioningStructuredMemorySuite` (15 cases, Memory only, StrictVersionChecks on). The Memory run of
  `VersioningSuite.StructuredLatestOnly` asserts D1 and fails by design until V23 replaces it.

### V25. Reads, restore, protocols, backups

Status: Done (the Durable noncurrent cases pass with V23 merged: VersioningStructuredRead, VersioningStructuredReadMemory, VersioningStructuredMemory, and Versioning, 67 passed, 0 failed, 2 skipped)

- [x] V25.1 `IValueEngine.ValueReadVersionAsync` and `ValueRestoreVersionAsync` on both engines; `DataTypeService` and
      `ObjectWriteService.RestoreVersionAsync` accept structured versions.
- [x] V25.2 S3, REST, WebSockets, and MCP return a structured version's envelope by version ID (GET, HEAD, CopyObject
      source, restore).
- [x] V25.3 Backups with `IncludeVersions` capture noncurrent structured versions and restore them with their version IDs.

Log:

- V25.1: new `ValueVersionReadRequest`, `ValueRestoreVersionRequest`, `ValueRestoreVersionResult`; `ValueReadResult` gains `VersionId` and `IsDeleteMarker`. Durable: `PostgresqlStructuredVersionReads.FindVersionAsync` resolves `(container, key, version_id)` among Active, Noncurrent, and DeleteMarker rows under the key lock (an Active row goes through `GetAsync`, so expiry and lazy member expiry apply), then the existing `ReadEnvelopeAsync` plus `ValueEnvelopePager` (a noncurrent extent has its own member rows, so it reads like a current one). Durable restore: `CreateAsync` (retires the current value by the versioning rules) with the version's labels and tags and no expiry, then `CopyMembersAsync` copies the rows in the same transaction (hash fields and set members expired at the command clock are left out); time series and vector sets go through their envelope instead (`InsertEnvelopeAsync`), a series' rules pruned to destinations that still exist. Not yet reusing V23's per-type copy; switch to it after the merge if it exposes one. Memory: the live entry or the key's `MemoryVersion` chain by ID, enveloped by `ToEnvelope`; restore clones (`MemoryValueCloner.Clone`; sketches and vector sets by an envelope round trip, since `Clone` refuses them) and `Replace`s under the stripe; a time series restores through `MemoryTimeSeriesOperations.ReplaceAsync`. `DataTypeService.ReadValueVersionAsync` (NoTouch) and `RestoreValueVersionAsync`; `ObjectWriteService.ValueEngine` (set by the server) restores structured versions; the metadata object is not carried (structured writes do not store one today). `ObjectDeleteService` sets `ValueType` on the promoted `Written` event.
- V25.2: `ObjectVersions.ReadStructuredAsync` resolves the version's metadata first (404 NoSuchVersion, 405 for a marker) and, for a structured version, reads the envelope through the engine without opening a payload handle; REST GET and HEAD, WebSocket `ObjectRead`, and MCP `pepperx_object_read` use it and return the same body, MD5 ETag, content type, member count, and paging as a current read. S3 GetObject and HeadObject read the named version (`ReadStructuredVersionAsync`). S3 CopyObject from a structured version: onto its own key it restores (`ObjectWriteService.RestoreVersionAsync`, REPLACE expiry applied after); onto another key the whole envelope (no render limit), labels, and tags are written as a structured write; the current version to another key keeps the engine `COPY` path. The D1 comments that made a structured version the current value are gone; no 400, 405, or 501 refused structured versions apart from the removed `ArgumentException` in `RestoreVersionAsync`.
- V25.3: `StructuredSnapshotWriter.BuildSnapshotHeader` records `VersionId` (omitted for `null`, so unversioned files are unchanged). With `IncludeVersions`, `CountLiveStructured` and `LiveStructuredPageWhere` include Noncurrent structured rows (`@versions`); each gets a snapshot file of its own read from its member rows, which `RecordSnapshotAsync` settles as Retained for the backup (a noncurrent source is never current). `RestoreCoreAsync` (replacing) is versioning-aware: in a versioned target it calls `PostgresqlVersioning.RetireAsync` (writing) instead of tombstoning and keeps a valid `VersionId` the caller set (`BackupService.RestoreStructuredAsync` sets it in an enabled target unless the key already has the ID, as for strings), so a history replays in version order. Memory mode has no backups (V5), so there is nothing to change there. Rehydrate: noncurrent structured versions are not rebuilt (documented in `RehydrationService` comments); a versioned key's row-less structured snapshots are weighed together and only the newest (highest change counter) is rebuilt, and only when the key has no current row; the others are reported and kept. Noncurrent structured rows are skipped by the orphan pass (not counted, not re-snapshotted).
- Tests: `VersioningStructuredReadSuite` (Durable and Memory). Pass now: CurrentVersionReads, NullVersionStructured, MarkerAndUnknown, RestoreCurrentVersion, S3CopyCurrentVersion. Need V23/V24 (fail with 404 NoSuchVersion before them): NoncurrentReads, NoncurrentTypes, NoncurrentRestore, S3CopyNoncurrentVersion, BackupRoundTrip (Durable only). Regression run (Versioning, Backup, Rehydration, ExpiryRehydration, DurableSnapshot, S3Versioning, VersioningProtocol, StructuredValueRest, StructuredValueProtocol, S3Protocol, WebsocketProtocol, McpProtocol; Memory targets included): 443 passed, 0 failed, 2 skipped.
- After merging V24 (f6be8ce3): Memory restore clones with `MemoryValueCloner.CloneForVersion` (the envelope workaround for sketches and vector sets is gone); the suite's Memory cases run with `MemoryStore.StrictVersionChecks` on. VersioningStructuredReadMemory: 9 passed, 1 skipped (backups). With VersioningStructuredMemory, VersioningProtocol, S3Versioning, StructuredValueRest, StructuredValueProtocol, WebsocketProtocol, and McpProtocol on Memory: every Memory case passes; the only failures are the five Durable noncurrent cases of VersioningStructuredRead, which wait on V23.
- Fix (after merging V26): a whole structured value write in an Enabled container answered VersionId `"null"` (x-pepperx-version-id / x-amz-version-id) while the listing showed the real ID. `ValueReplaceResult` now carries `VersionId` (Memory replace and time series replace; the Durable replace sets it from the new extent), `ObjectWriteService.WriteStructuredAsync` returns it, and S3 PutObject uses it in place of a metadata re-read; REST, WebSockets, and MCP return it unchanged. New case WriteReportsVersionId (REST, S3, WebSockets, MCP, and the null version unversioned): passes on Memory; on Durable every reported ID is right and only the final listing check waits on V23. VersioningProtocol, StructuredValueProtocol, S3Protocol, VersioningStructuredRead (Durable and Memory): 200 passed, 6 failed (the V23-marked Durable cases), 2 skipped.

### V26. Surfaces

Status: Done

- [x] V26.1 `docs/VERSIONING.md`, `RESP_API.md`, `DATA_TYPES.md`, `MEMORY_MODE.md`, `BACKUPS.md`; CHANGELOG `[0.3.0]`.
- [x] V26.2 Dashboards show a structured version's envelope; SDK versioning tests and Postman cover a structured version.

Log:

- V26.1: `VERSIONING.md` "Structured values keep no history" became "Structured values keep every version"
  (`#structured-values-keep-every-version`; every link updated): one version per changing command and per command in
  `MULTI`, the `WATCH` counter rule with its examples, replace and every delete path, the emptied collection, the
  bookkeeping that makes no version, consumer groups and rules in a version, rules that never fire and no search
  indexing, reads by version ID on every protocol, and the cost (O(value size) per command, O(n) `RENAME`/`MOVE`,
  vector-set clones in Memory). The model table, delete and RESP sections (the counter warning now covers structured
  keys), Memory accounting and `noeviction` OOM, backups and rehydrate (only the newest row-less snapshot of a key
  with no current row is rebuilt), dashboards, and limits follow. `RESP_API.md`, `DATA_TYPES.md`, `MEMORY_MODE.md`,
  `BACKUPS.md`, `REST_API.md`, `S3_API.md` (including CopyObject from a structured version), `WEBSOCKETS_API.md`,
  `MCP_API.md`, `OPERATIONS.md`, `README.md`, and the three SDK READMEs updated; the REST object GET OpenAPI
  description and an `ObjectDeleteService` comment too. The Durable engine's metadata-object choice (M7) is not
  described. The D1 comments in `src/PepperX.Core/Database/Postgresql/` are left to V23. CHANGELOG `[0.3.0]`: the
  versioning bullet, backups bullet, summary, dashboards, SDKs, and Postman bullets revised; no new version.
- V26.2: both dashboards' `Versioning.jsx` offer View for a structured version (reads it by version ID through
  `readObject` and shows the pretty-printed envelope, with Download envelope) and label its download "Download
  envelope"; `view`, `viewTitle`, `viewHint` in six languages in both dashboards; lint, tests (node 307, Warden 472),
  build, and `i18n:check` pass. SDKs: a live case in C# (`SdkVersioningLive.StructuredVersion`), JS, and Python writes
  a hash twice, takes the older version from the listing, and reads its envelope by ID; the Python `read_object`
  result now fills `value_type`, `version`, and `member_count` from the headers. Unit runs: C# 72 passed, 59 skipped
  (no node); JS 171 passed; Python 206 passed. Live against a Memory node built from this branch
  (127.0.0.1:18100): C# 126 passed, 5 skipped; JS versioning live 4 passed; Python versioning 23 passed. Postman: REST
  > Versioning gains four requests and S3 > Versioning six (338 requests); Newman passes both folders on that node.
- Found, not fixed (for V27): a structured write in an `Enabled` container answers `VersionId: "null"` and
  `x-pepperx-version-id: null` (REST envelope `PUT`, so likely every protocol), although the version listing shows a
  real version ID: `ObjectWriteService.WriteStructuredAsync` builds the response from `ValueReplaceResult`, which
  carries no version ID. The SDK tests and Postman take the IDs from the listing for that reason.

### V27. Integration and release

Status: Done

- [x] V27.1 Full suite on Durable and Memory; contract suite against a versioned container with `StrictVersionChecks`.
- [x] V27.2 Merge to `main`, push, `./build-all.sh v0.3.0`, update the local Warden stack, verify.

Log:

- 2026-12-11: V23 to V26 merged into `feature/versioning`. Full `Test.Automated` run on a private PostgreSQL (16 GB tmpfs, port 5499): 6901 cases, 6842 passed, 0 failed, 59 skipped.
  `./build-all.sh v0.3.0` republished the four images; `docker/update.sh --warden` moved the local stack to them (all
  healthy). Live check through Warden REST with a temporary tenant-admin user (removed): two hash writes in an Enabled
  container answered distinct version IDs, the older read back by ID, delete left a marker (404 by key, value still
  readable by ID), restore of the first version made it current; the container and every version were then removed.

## Appendix: REST contract

Fixed here so the REST item (V9), the dashboards (V14, V15), the SDKs (V16), Warden (V13), and Postman (V18) build
against the same shapes. JSON property names are PascalCase, as on every PepperX REST route. A change to this contract
is made here first.

**Container record** (every route that returns a container) gains `VersioningState` (`"Unversioned"`, `"Enabled"`,
`"Suspended"`), `NoncurrentVersionExpirationDays` (number or null), `NewerNoncurrentVersions` (number or null),
`ExpiredObjectDeleteMarkerCleanup` (bool), `NoncurrentVersionCount`, `NoncurrentBytes`, `DeleteMarkerCount` (numbers).

| Method and path | Body | Answer |
|---|---|---|
| `GET /v1.0/containers/{container}/versioning` | | `200 { "State": "Enabled" }` |
| `PUT /v1.0/containers/{container}/versioning` | `{ "State": "Enabled" }` or `"Suspended"` | `200 { "State": ... }`; `400` for `"Unversioned"` after enabling (`InvalidVersioningTransition`) |
| `GET /v1.0/containers/{container}/retention` | | `200 { "NoncurrentVersionExpirationDays": 30, "NewerNoncurrentVersions": 5, "ExpiredObjectDeleteMarkerCleanup": true }` |
| `PUT /v1.0/containers/{container}/retention` | the same shape; null clears a value | `200` with the stored values; `400` out of range |
| `GET /v1.0/containers/{container}/versions?prefix=&delimiter=&keyMarker=&versionIdMarker=&maxResults=` | | `200` version page (below) |
| `POST /v1.0/containers/{container}/versions/enumerate` | `{ "Prefix", "Delimiter", "KeyMarker", "VersionIdMarker", "MaxResults" }` | `200` version page |
| `GET`, `HEAD /v1.0/containers/{container}/object?key=K&versionId=V` | | the version's bytes and headers; `404` unknown version (`NoSuchVersion`); `405` when `V` is a delete marker, with `x-pepperx-delete-marker: true` |
| `GET /v1.0/containers/{container}/object/metadata?key=K&versionId=V` | | `200` object metadata of that version |
| `DELETE /v1.0/containers/{container}/object?key=K` | | `204`; versioned: `x-pepperx-version-id` (the marker's) and `x-pepperx-delete-marker: true` |
| `DELETE /v1.0/containers/{container}/object?key=K&versionId=V` | | `204`, permanent; `x-pepperx-version-id: V`, and `x-pepperx-delete-marker: true` when `V` was a marker (deleting the latest marker undeletes the key) |
| `POST /v1.0/containers/{container}/object/restore?key=K&versionId=V` | | `200 { "Key": "K", "SourceVersionId": "V", "VersionId": "<new current version>" }`; copies version `V` to a new current version |
| `POST /v1.0/backups` | existing body plus `"IncludeVersions": true` | as today |

Every write (`PUT` object, JSON `PUT`, multipart complete) and every read of an object returns `x-pepperx-version-id`
(`null` for a null version). Object metadata responses gain `VersionId`, `IsDeleteMarker`, `IsLatest`.

**Version page:**

```json
{
  "Prefix": "logs/", "Delimiter": "/", "KeyMarker": null, "VersionIdMarker": null,
  "NextKeyMarker": "logs/b.txt", "NextVersionIdMarker": "0f1x...", "MaxResults": 1000, "IsTruncated": true,
  "CommonPrefixes": ["logs/2026/"],
  "Versions": [
    { "Key": "logs/a.txt", "VersionId": "0f1y...", "IsLatest": true, "IsDeleteMarker": false, "SizeBytes": 12,
      "Etag": "9e107d9d372bb6826bd81d3542a419d6", "ContentType": "text/plain", "ValueType": "String",
      "CreatedUtc": "2026-12-11T18:00:00Z", "NoncurrentSinceUtc": null }
  ]
}
```

Versions are in key order (byte order of the UTF-8 key), newest first within a key; `Versions` is the last member.

**WebSockets** (V10) use the same shapes in their response `Data`, with the operations named in V10 and request fields
`Container`, `Key`, `VersionId`, `State`, and the query fields above. **MCP** tools (V10) take the same arguments in
camelCase (`container`, `key`, `versionId`, `state`, `prefix`, `delimiter`, `keyMarker`, `versionIdMarker`,
`maxResults`) and return the same JSON.
