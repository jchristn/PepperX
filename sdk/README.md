# PepperX SDKs

Client libraries for the PepperX native REST and WebSocket APIs. All three cover the same surface
and agree on the wire format: an object written by one reads back identically through the others,
including binary payloads, labels, tags, the freeform JSON metadata object, and structured values.

| Language | Package | Version | Clients | Docs |
|---|---|---|---|---|
| C# | `PepperX.Sdk` | 0.7.0 | `PepperXRestClient`, `PepperXWebsocketClient`, `WardenManagementClient` | [csharp/](csharp/README.md) |
| Python | `pepperx` | 0.7.0 | `PepperXClient`, `AsyncPepperXClient`, `AsyncPepperXWebsocketClient`, `WardenManagementClient`, `AsyncWardenManagementClient` | [python/](python/README.md) |
| JavaScript | `@joelchristner/pepperx-sdk` | 0.7.0 | `PepperXClient`, `PepperXWebsocketClient`, `WardenManagementClient` | [js/](js/README.md) |

Shared conventions across all three:

- Methods return typed objects, never raw response bodies.
- Server errors raise a typed error carrying the server's classification and HTTP status code.
- Reads of missing resources return null rather than raising.
- Label and tag filters use AND semantics.
- No credentials by default: PepperX itself is unauthenticated backend infrastructure. Behind
  PepperX.Warden, pass an authentication option (a fixed token, a managed session from email and password
  or from a credential, direct access keys, or signed requests matching Warden's signer); the WebSocket
  clients send the same credentials on the upgrade. `WardenManagementClient` covers Warden's management
  API. See "Authenticating through Warden" and "Managing Warden" in each SDK's README.
- Errors keep PepperX's codes and map Warden's through one table: `AuthorizationDenied` and
  `AuthorizationFailed` read as `NotAuthorized` at 401 and `Forbidden` otherwise, and a missing or
  unknown code falls back to the HTTP status.

## Data types

Since 0.2.0 every SDK covers the data-type surface, with the same names adjusted to each language's
conventions:

| Capability | C# | Python | JavaScript |
|---|---|---|---|
| Typed read, with member paging | `ReadValueAsync`, `ReadValuePagesAsync` | `read_value`, `read_value_pages` | `readValue`, `readValuePages` |
| Typed write | `WriteValueAsync` | `write_value` | `writeValue` |
| One command | `ExecuteCommandAsync` | `execute_command` | `executeCommand` |
| Transaction with watched keys | `ExecuteTransactionAsync` | `execute_transaction` | `executeTransaction` |
| Lua scripts, when the controller allows them | `EvalAsync`, `EvalShaAsync`, `FCallAsync` | `eval`, `evalsha`, `fcall` | `eval`, `evalSha`, `fcall` |
| Backups | `CreateBackupAsync` and friends | `create_backup` and friends | `createBackup` and friends |
| Server mode | `ServerModeAsync` | `server_mode` | `mode` |

- Each value type has a typed envelope class: hash, list, set, sorted set, stream, JSON document,
  Bloom filter, Cuckoo filter, Count-min sketch, Top-K, t-digest, time series, and vector set.
- Convenience wrappers cover the common commands of each family (hashes, lists, sets, sorted sets,
  streams, JSON, Bloom filters, time series, vector sets, and search) over REST and WebSockets alike.
- New typed errors: insufficient storage, not supported in mode, data loss confirmation required,
  invalid value envelope (with the JSON path of the problem), command error (with the Redis message
  verbatim), and command not allowed.
- Each SDK ships a data types walkthrough that runs against a controller in either mode.

The memory statistics and top-keys calls (`GET /v1.0/admin/memory` and
`/v1.0/admin/memory/top-keys`) answer on either mode: a Durable controller returns 200 with `Applicable`
false and no data, because Durable mode has no memory limit. Only changing memory settings
(`PUT /v1.0/admin/memory`) is refused on a Durable controller, with 409 `NotSupportedInMode`. Each SDK
also reads and updates controller settings (`GET` and `PUT /v1.0/admin/settings`), with typed `Memory`,
`StructuredValues`, `RespDataTypes`, and `Scripting` blocks and the `AppliedLive` and `RestartRequired` lists.

Settings can also have one value for the whole cluster
([REST_API.md](../docs/REST_API.md#for-every-controller-scopecluster)). Memory mode refuses these calls with
409 `NotSupportedInMode`:

| Capability | C# | Python | JavaScript |
|---|---|---|---|
| Set for every controller | `UpdateClusterSettingsAsync` | `update_cluster_settings` | `updateClusterSettings` |
| Read them, and which controllers use them | `ReadClusterSettingsAsync` | `read_cluster_settings` | `readClusterSettings` |
| Release one, so that each controller has its own again | `ReleaseClusterSettingAsync` | `release_cluster_setting` | `releaseClusterSetting` |

The offline tests share [`fixtures/settings/cluster-settings.json`](fixtures/settings/cluster-settings.json).

The C# SDK targets `net10.0`, the Python SDK needs Python 3.9 or newer, and the JavaScript SDK needs
Node 18 or newer or a modern browser. See [DATA_TYPES.md](../docs/DATA_TYPES.md) for the envelope of each
type and the command interface, and [BACKUPS.md](../docs/BACKUPS.md) for backups.

## Object attributes and conditional requests

Every SDK reads and writes the per-object fields S3 calls user metadata and content headers, and the
conditional requests REST shares with S3 ([REST_API.md](../docs/REST_API.md), Object attributes,
Conditional writes, Conditional reads):

| Capability | C# | Python | JavaScript |
|---|---|---|---|
| Write user metadata and content headers | `WriteObjectRequest.UserMetadata`, `ContentDisposition`, ... `ExpiresHeader` | `user_metadata=`, `content_disposition=`, ... `expires_header=` | `{ userMetadata, contentDisposition, ... expiresHeader }` |
| Read them back | `ObjectReadResult` and `ObjectMetadata` | `ObjectReadResult` and `ObjectMetadata` | `ObjectReadResult` and `ObjectMetadata` |
| Checksum and part count (read only) | `ChecksumAlgorithm`, `ChecksumValue`, `ChecksumType`, `PartCount` | `checksum_algorithm`, `checksum_value`, `checksum_type`, `part_count` | `checksumAlgorithm`, `checksumValue`, `checksumType`, `partCount` |
| Create only, compare and swap | `IfNoneMatch = "*"`, `IfMatch = etag` | `if_none_match="*"`, `if_match=etag` | `{ ifNoneMatch: '*', ifMatch: etag }` |
| Typed errors | `PreconditionFailedException` (412), `ConditionalWriteConflictException` (409) | `PreconditionFailedError`, `ConditionalWriteConflictError` | `PreconditionFailedError`, `ConditionalWriteConflictError` |
| Conditional read, `304` as a result | `ObjectReadOptions`, `NotModified` | `if_none_match=`, `if_modified_since=`, `not_modified` | `{ ifNoneMatch, ifModifiedSince }`, `notModified` |
| Update labels, tags, the metadata object, and file attributes (REST and WebSockets) | `UpdateObjectMetadataAsync` | `update_object_metadata` | `updateObjectMetadata` |

- The REST clients send the fields as headers on the streaming `PUT` (`x-pepperx-user-<name>` for user
  metadata), and switch that one write to the JSON `POST` when a value is not printable US-ASCII, so
  the value survives. A REST `GET` sends a non-ASCII user metadata value RFC 2047 encoded
  (`=?UTF-8?B?...?=`) and every SDK decodes it, so REST reads, the metadata read, and WebSocket reads all
  return it exactly.
- A `409` on a conditional write means another write committed in between: read again and retry. A `409`
  on a plain or no-overwrite write stays the ordinary conflict error.
- `If-None-Match` on a write takes only `*`, and a condition with no-overwrite is refused, both before the
  request is sent. WebSocket writes carry the fields but take no conditions; the WebSocket clients refuse a
  condition rather than drop it. Structured values take conditions but not the fields (`400`).
- A `304` is a normal read result with the not-modified flag set, empty data, and the `ETag`,
  `Last-Modified`, and version ID; a `412` raises the typed error; a missing key is still null.
- Content encodings: the C# and Python REST clients return an object's bytes as stored whatever its
  `Content-Encoding`. JavaScript `fetch` always decodes `gzip`, `deflate`, and `br`, so the JavaScript
  REST client returns such a body decoded; its WebSocket client returns the stored bytes.

The Warden management clients read and update the S3 data plane settings (`dataPlane.s3Protocol`: base
domains, POST uploads, regions, and limits) as a typed object, list the environment-overridden fields,
expose a refused field's name (`DataPlane.S3Protocol.BaseDomains`), and filter audit records by
`protocol`, `requestType`, and `statusCode` on both the list and the enumerate routes.

For NFS through Warden, the management clients also read and update a tenant's file-protocol settings
(`/v1.0/tenants/{tenantGuid}/file-protocols`), manage TLS client certificates on credentials, Kerberos realms with
their keytabs (given as bytes, sent base64) and principal mappings, carry `posixUid` and `posixGid` on users and
credentials, and type the `files` and `dataPlane.nfs` settings sections. For SMB through Warden they set the tenant's SMB
settings, set and remove users' SMB passwords, and type `dataPlane.smb`. For both they list and release the open files and
locks of a tenant (see [Open files and locks](#open-files-and-locks)), withdraw a container from NFS or SMB or make it
read-only for them, and read what a client needs to connect, which any principal of the tenant may.

## Analytics

Since 0.2.0 every SDK reads the controller's built-in analytics (see [ANALYTICS.md](../docs/ANALYTICS.md)) over
REST and WebSockets, with the same names adjusted to each language:

| View | C# | Python | JavaScript |
|---|---|---|---|
| Series (requests, errors, latency, throughput) | `AnalyticsSeriesAsync` | `analytics_series` | `analyticsSeries` |
| Breakdown per group | `AnalyticsBreakdownAsync` | `analytics_breakdown` | `analyticsBreakdown` |
| Histogram | `AnalyticsHistogramAsync` | `analytics_histogram` | `analyticsHistogram` |
| Gauges | `AnalyticsGaugesAsync` | `analytics_gauges` | `analyticsGauges` |
| Live | `AnalyticsLiveAsync` | `analytics_live` | `analyticsLive` |
| Slow requests | `AnalyticsSlowRequestsAsync` | `analytics_slow_requests` | `analyticsSlowRequests` |
| Top keys | `AnalyticsTopKeysAsync` | `analytics_top_keys` | `analyticsTopKeys` |
| Catalog | `AnalyticsCatalogAsync` | `analytics_catalog` | `analyticsCatalog` |
| Reset (REST only) | `ResetAnalyticsAsync` | `reset_analytics` | `resetAnalytics` |

Each takes a query object (range or window, bucket, filters, grouping, top, latency measure, and
blocking), keys in analytics results expose their bytes (`KeyBytes`, `key_bytes`, `keyBytes`), and
the settings models carry the `Analytics` block and its flat update fields. The offline tests in each
SDK share the contract fixtures in [`fixtures/analytics/`](fixtures/analytics/), which include the S3
operation names `ObjectReadPart` and `ObjectExistsPart`, the names of requests refused before their
operation runs (`CreateMultipartUpload`, `UploadPart`, ...), `304` and `412` status rows, and an error-kind
breakdown. [`fixtures/objects/`](fixtures/objects/) holds object metadata and REST and WebSocket exchanges
for the attributes and conditions, and [`fixtures/warden/`](fixtures/warden/) the Warden S3 settings and a
filtered audit page, all captured from a live controller and Warden.

## Versioning

Every SDK covers object versioning ([VERSIONING.md](../docs/VERSIONING.md)): a
container is `Unversioned`, `Enabled` (an overwrite keeps the previous version and a delete leaves a delete
marker), or `Suspended`, and once versioned it never returns to `Unversioned`.

| Capability | C# | Python | JavaScript |
|---|---|---|---|
| Versioning state | `ReadContainerVersioningAsync`, `SetContainerVersioningAsync` | `read_container_versioning`, `set_container_versioning` | `getVersioning`, `setVersioning` |
| Retention | `ReadContainerRetentionAsync`, `SetContainerRetentionAsync` | `read_container_retention`, `set_container_retention` | `getRetention`, `setRetention` |
| One page of versions | `ListObjectVersionsAsync`, `EnumerateObjectVersionsAsync` | `list_versions`, `enumerate_versions` | `listVersions`, `enumerateVersions` |
| Every version, across pages | `AllObjectVersionsAsync` | `iterate_versions` | `allVersions` |
| Read, metadata, exists, metadata update for one version | `versionId` argument | `version_id=` | `{ versionId }` option |
| Delete with its result (marker, permanent delete) | `DeleteObjectWithResultAsync` | `delete_object_with_result` | `deleteObjectResult` |
| Restore a version | `RestoreObjectVersionAsync` | `restore_version` | `restoreVersion` |

The paging helpers follow `NextKeyMarker` and `NextVersionIdMarker`. A version ID is a 32-character string
or `"null"` for the null version. Without a version ID a missing object is still null or false; with one,
an unknown version raises the typed `NoSuchVersion` error and a delete marker's version ID raises
`MethodNotAllowed` on a read or a restore. Setting `Unversioned` on a versioned container raises
`InvalidVersioningTransition`. The REST delete result comes from the `x-pepperx-version-id` and
`x-pepperx-delete-marker` headers; the WebSocket one also reports `PromotedVersionId`. The WebSocket
clients can list the versions of one key. Behind PepperX.Warden a permanent delete needs `ObjectVersion:Delete`
(the `ObjectVersion` resource type, audited as `ObjectVersionDeleted`). Each SDK ships a versioning example:
`dotnet run --project csharp/src/Sdk.ConsoleApp -- versioning`, `python python/examples/versioning.py`, and
`node js/examples/versioning.mjs`.

## Storage administration

Every SDK manages the cluster's storage over REST and WebSockets ([REST_API.md](../docs/REST_API.md#storage)): health, storage nodes,
volumes, protection policies, jobs, unreadable objects, orphan shards, and rebalance plans.

| Capability | C# | Python | JavaScript |
|---|---|---|---|
| Health, cluster members | `StorageHealthAsync`, `EnumerateClusterAsync` | `storage_health`, `enumerate_cluster` | `storageHealth`, `enumerateCluster` |
| Storage nodes and volumes: list, read, drain, undrain, retire | `DrainStorageNodeAsync` and friends | `drain_storage_node` and friends | `drainStorageNode` and friends |
| Protection policies | `CreateProtectionPolicyAsync` and friends | `create_protection_policy` and friends | `createProtectionPolicy` and friends |
| Protection of a container | `ReadContainerProtectionAsync`, `SetContainerProtectionAsync` | `read_container_protection`, `set_container_protection` | `readContainerProtection`, `setContainerProtection` |
| Policy at container create | `ContainerCreateRequest.ProtectionPolicyId`, `Volatile` | `protection_policy_id=`, `volatile=` | `createContainer(name, tags, { protectionPolicyId, volatile })` |
| Storage jobs, and waiting for one | `ReadStorageJobAsync`, `WaitForStorageJobAsync` | `read_storage_job`, `wait_for_storage_job` | `readStorageJob`, `waitForStorageJob` |
| Jobs of every kind (`/v1.0/admin/jobs`): list, enumerate, read, cancel, retry, summary, kinds | `ListJobsAsync`, `EnumerateJobsAsync`, `AllJobsAsync`, `ReadJobAsync`, `CancelJobAsync`, `RetryJobAsync`, `ReadJobSummaryAsync`, `ListJobKindsAsync` | `list_jobs`, `enumerate_jobs`, `iterate_jobs`, `read_job`, `cancel_job`, `retry_job`, `read_job_summary`, `list_job_kinds` | `listJobs`, `enumerateJobs`, `allJobs`, `readJob`, `cancelJob`, `retryJob`, `readJobSummary`, `listJobKinds` |
| Job schedules and liveness loops | `ListJobSchedulesAsync`, `ReadJobScheduleAsync`, `UpdateJobScheduleAsync`, `RunJobScheduleAsync`, `ListLivenessLoopsAsync` | `list_job_schedules`, `read_job_schedule`, `update_job_schedule`, `run_job_schedule`, `list_liveness_loops` | `listJobSchedules`, `readJobSchedule`, `updateJobSchedule`, `runJobSchedule`, `listLivenessLoops` |
| Unreadable objects | `EnumerateUnreadableObjectsAsync` | `enumerate_unreadable_objects` | `enumerateUnreadableObjects` |
| Orphan shards | `EnumerateOrphanShardsAsync`, `PurgeOrphanShardsAsync` | `enumerate_orphan_shards`, `purge_orphan_shards` | `enumerateOrphanShards`, `purgeOrphanShards` |
| Rebalancing | `CreateRebalancePlanAsync` and friends | `create_rebalance_plan` and friends | `createRebalancePlan` and friends |
| Every page | `AllStorageNodesAsync` and friends | `iterate_storage_nodes` and friends | `allStorageNodes` and friends |
| Typed errors | `StorageUnavailableException` (503), `PolicyUnsatisfiableException` (409) | `StorageUnavailableError`, `PolicyUnsatisfiableError` | `StorageUnavailableError`, `PolicyUnsatisfiableError` |

The offline tests in each SDK share [`fixtures/storage/storage.json`](fixtures/storage/storage.json): every call with its REST request,
its WebSocket message, and a record of each type.

A folder rename moves the folder at once; a background job of kind `Rename` then gives the stored keys under it the new
prefix (it is listed with the other jobs under `/v1.0/admin/jobs`; a Failed job is retried by hand). The rename publishes one
`Renamed` object event: `Key` is the new key and `PreviousKey` the old one (a folder's keys end in `/`; a previous key
that is not valid UTF-8 comes as `PreviousKeyBase64`). Each SDK models it: `ObjectEventTypeEnum.Renamed` with
`PreviousKey`, `PreviousKeyBase64`, and `PreviousKeyBytes` in C#, `ObjectEventType.RENAMED` with `previous_key` and
`previous_key_bytes` in Python, and `'Renamed'` with `previousKey` and `previousKeyBytes` in JavaScript. The offline tests
share [`fixtures/objects/events-renamed.json`](fixtures/objects/events-renamed.json).

## Snapshots and clones

Every SDK takes, reads, and manages container snapshots and clones over REST
([REST_API.md](../docs/REST_API.md#snapshots-and-clones)). Snapshots work in Durable and Memory modes.

| Capability | C# | Python | JavaScript |
|---|---|---|---|
| Take, list, read, delete a container's snapshot | `CreateSnapshotAsync`, `ListSnapshotsAsync`, `ReadSnapshotAsync`, `DeleteSnapshotAsync` | `create_snapshot`, `list_snapshots`, `read_snapshot`, `delete_snapshot` | `createSnapshot`, `listSnapshots`, `readSnapshot`, `deleteSnapshot` |
| Every container's snapshots, and by identifier | `ListAllSnapshotsAsync`, `ReadSnapshotByIdAsync`, `DeleteSnapshotByIdAsync` | `list_all_snapshots`, `read_snapshot_by_id`, `delete_snapshot_by_id` | `listAllSnapshots`, `readSnapshotById`, `deleteSnapshotById` |
| Read a snapshot in place | `ListSnapshotObjectsAsync`, `ReadSnapshotObjectAsync`, `ReadSnapshotObjectMetadataAsync` | `list_snapshot_objects`, `read_snapshot_object`, `read_snapshot_object_metadata` | `listSnapshotObjects`, `readSnapshotObject`, `readSnapshotObjectMetadata` |
| See what a rollback would change | `PreviewSnapshotRollbackAsync` | `preview_snapshot_rollback` | `previewSnapshotRollback` |
| Roll back, restore | `RollbackSnapshotAsync`, `RestoreSnapshotAsync` | `rollback_snapshot`, `restore_snapshot` | `rollbackSnapshot`, `restoreSnapshot` |
| Clone a snapshot or a live container, and follow it | `CloneSnapshotAsync`, `CloneContainerAsync`, `ReadCloneAsync`, `ReadLineageAsync` | `clone_snapshot`, `clone_container`, `read_clone`, `read_lineage` | `cloneSnapshot`, `cloneContainer`, `readClone`, `readLineage` |
| Wait for a clone | `WaitForCloneAsync(container, pollInterval, timeout)` | `wait_for_clone(container, poll_seconds, timeout_seconds)` | `waitForClone(container, { pollMs, timeoutMs })` |
| Typed errors | `CloneFailedException`, `CloneWaitTimeoutException` (a `TimeoutException`) | `CloneFailedError`, `CloneWaitTimeoutError` (a `TimeoutError`) | `CloneFailedError`, `CloneWaitTimeoutError` |
| Space split | `ReadSnapshotSpaceAsync` | `read_snapshot_space` | `readSnapshotSpace` |
| Schedules | `ListSnapshotSchedulesAsync`, `PutSnapshotScheduleAsync`, `ReadSnapshotScheduleAsync`, `DeleteSnapshotScheduleAsync` | `list_snapshot_schedules`, `put_snapshot_schedule`, `read_snapshot_schedule`, `delete_snapshot_schedule` | `listSnapshotSchedules`, `putSnapshotSchedule`, `readSnapshotSchedule`, `deleteSnapshotSchedule` |

Reads return null and deletes false for a 404, as for backups.

- **Wait for a clone by polling.** Create the clone without `Wait`, then call the wait helper: it reads
  `GET /v1.0/containers/{container}/clone` every second (by default) and returns the record once it is `Ready`. It
  throws the clone-failed error (carrying the record and its `Error`; delete the partial container) when the copy
  failed, a timeout error naming the container and its last state after 30 minutes by default (the copy keeps
  running on the server), and `NotFound` when the container is not a clone. `Wait: true` is bounded by the HTTP
  timeout; when the copy fails it answers 409 `CloneFailed` with the record in the error's `Context`, which the SDKs
  raise as the same clone-failed error. Clone records carry `PercentComplete` (0 to 100).
- **Check `Succeeded` after a rollback or restore.** Both answer 200 even when some keys failed; `Succeeded` is
  true only when `Failed` is 0.
- **Name what to restore.** A restore must name `Keys`, `KeysBase64`, or `Prefix`, or set `All: true`; the server
  refuses an empty request with 400. To make the container match the snapshot, roll back instead.
- **Error codes.** Besides `SnapshotNotFound`, `SnapshotNotReady`, `SnapshotLimitReached`, `SnapshotsDisabled`, and
  `CloneInProgress`, the error enums carry `CloneFailed` (409), `CaptureTimeout` (503 with `Retry-After`: writers
  did not pause within `Snapshots.MaxCaptureStallMs`; retry), and `ClusterUpgradeRequired` (409: an older node
  refuses the operation).
- **Events.** A subscription can name `SnapshotCreated`, `SnapshotDeleted`, `SnapshotRolledBack`, `CloneCreated`,
  `CloneReady`, and `CloneFailed`. These events carry `SnapshotId` (also in `Key`, for older clients) and the
  snapshot's name in `Reason`; on a clone event the container fields name the clone. `SizeBytes` is the snapshot's
  total bytes on `SnapshotCreated` and the bytes copied on `CloneReady` and `CloneFailed`. An event type an SDK does
  not know is delivered (as `Unknown` in C#, as its string in Python and JavaScript), never dropped.

The WebSocket clients take a snapshot, list and
read snapshots, list a snapshot's objects, and read an object from it (`createSnapshot`, `listSnapshots`,
`readSnapshot`, `listSnapshotObjects`, `readSnapshotObject`, in each language's casing); rollback, restore,
clones, and schedules are REST only. The offline tests in each SDK share
[`fixtures/snapshots/snapshots.json`](fixtures/snapshots/snapshots.json): every call with its REST request, the
WebSocket message where there is one, and a record of each type.

## Files

Every SDK covers the node filesystem API ([FILESYSTEM_API.md](../docs/FILESYSTEM_API.md)) over REST and
WebSocket. Objects are addressed by numeric object ID, which survives renames; the root folder is
`RootFolderId` (0) in C# and `'root'` in Python and JavaScript.

| Capability | C# | Python | JavaScript |
|---|---|---|---|
| Path to object | `ResolvePathAsync` | `resolve_path` | `resolvePath` |
| Stat and change attributes | `ReadFileObjectAsync`, `UpdateFileAttributesAsync` | `read_file_object`, `update_file_attributes` | `readFileObject`, `updateFileAttributes` |
| List a folder | `EnumerateEntriesAsync`, `AllEntriesAsync` | `enumerate_entries`, `iterate_entries` | `enumerateEntries`, `allEntries` |
| Create and remove names | `CreateEntryAsync`, `CreateDirectoriesAsync`, `RemoveEntryAsync` | `create_entry`, `create_directories`, `remove_entry` | `createEntry`, `createDirectories`, `removeEntry` |
| Delete files and whole folders | `DeleteFilesAsync`, `ReadFileDeleteAsync`, `CancelFileDeleteAsync`, `WaitForFileDeleteAsync` | `delete_files`, `read_file_delete`, `cancel_file_delete`, `wait_for_file_delete` | `deleteFiles`, `readFileDelete`, `cancelFileDelete`, `waitForFileDelete` |
| Files and folders as a zip (REST only) | `OpenZipAsync` | `iterate_zip` | `openZip` |
| Rename and hard link | `RenameAsync`, `RenamePathAsync`, `LinkAsync` | `rename`, `rename_path`, `link` | `rename`, `renamePath`, `link` |
| Ranged read, seekable stream | `ReadFileAsync`, `OpenFileAsync` | `read_file`, `open_file` | `readFile` |
| Positioned write and commit | `WriteFileAsync`, `CommitFileAsync` | `write_file`, `commit_file` | `writeFile`, `commitFile` |
| Whole file by path | `ReadFileByPathAsync`, `WriteFileByPathAsync` | `read_file_by_path`, `write_file_by_path` | `readFileByPath`, `writeFileByPath` |

Reads of a missing object return null. The new error codes raise typed errors: `StaleObject`,
`LockConflict` (with the holder), `ShareModeConflict`, `TooManyLinks`, and `WriteBufferFull` (with
the `Retry-After` value over REST). A shared fixture of server replies is in
[fixtures/files/filesystem.json](fixtures/files/filesystem.json). See the Files section of each SDK's
README.

## NFS exports

Every SDK manages NFS exports on the controller over REST (`/v1.0/admin/nfs/exports`, see the NFS exports section of
[REST_API.md](../docs/REST_API.md)): `CreateNfsExportAsync`, `EnumerateNfsExportsAsync`, `ReadNfsExportAsync`,
`UpdateNfsExportAsync`, `DeleteNfsExportAsync` in C# (`create_nfs_export`, ... in Python, `createNfsExport`, ... in
JavaScript), plus an every-page helper (`AllNfsExportsAsync`, `iterate_nfs_exports`, `allNfsExports`). Update is a full
replace; create and update answers carry `Warnings`. The offline tests in each SDK share
[fixtures/files/nfs-exports.json](fixtures/files/nfs-exports.json).

The NFS settings are `ServerSettings.Nfs` in C# and `ServerSettings.nfs` in Python and JavaScript. Settings updates take
`NfsEnabled`, `NfsRpcBindPort`, and the other `Nfs*` fields (`nfs_enabled`, ... in Python, `nfsEnabled`, ... in JavaScript).
The file handle secret is never in them. The tests share
[fixtures/settings/nfs-settings.json](fixtures/settings/nfs-settings.json).

## File sharing

Every SDK manages the controller's SMB shares and SMB accounts over REST and WebSocket
([REST_API.md](../docs/REST_API.md#smb-shares-and-accounts), [SMB.md](../docs/SMB.md)). They work whether or not
`Smb.Enabled` is set. Shares are addressed by ID (`shr_...`); accounts by name, ignoring case.

| Capability | C# | Python | JavaScript |
|---|---|---|---|
| Shares: create, list, read, replace, delete | `CreateSmbShareAsync`, `EnumerateSmbSharesAsync`, `ReadSmbShareAsync`, `UpdateSmbShareAsync`, `DeleteSmbShareAsync` | `create_smb_share`, `enumerate_smb_shares`, `read_smb_share`, `update_smb_share`, `delete_smb_share` | `createSmbShare`, `enumerateSmbShares`, `readSmbShare`, `updateSmbShare`, `deleteSmbShare` |
| Accounts: create, list, read, replace, delete | `CreateSmbAccountAsync`, `EnumerateSmbAccountsAsync`, `ReadSmbAccountAsync`, `UpdateSmbAccountAsync`, `DeleteSmbAccountAsync` | `create_smb_account`, `enumerate_smb_accounts`, `read_smb_account`, `update_smb_account`, `delete_smb_account` | `createSmbAccount`, `enumerateSmbAccounts`, `readSmbAccount`, `updateSmbAccount`, `deleteSmbAccount` |
| Passwords | `SetSmbAccountPasswordAsync(name, password)`, `GenerateSmbAccountPasswordAsync(name)` | `set_smb_account_password`, `generate_smb_account_password` | `setSmbAccountPassword`, `generateSmbAccountPassword` |
| Every page | `AllSmbSharesAsync`, `AllSmbAccountsAsync` | `iterate_smb_shares`, `iterate_smb_accounts` | `allSmbShares`, `allSmbAccounts` |
| Settings | `ServerSettings.Smb`; `SettingsUpdateRequest.SmbEnabled` and the other `Smb*` fields | `ServerSettings.smb`; `SettingsUpdateRequest.smb_enabled` and friends | `ServerSettings.smb`; `smbEnabled` and friends in `updateSettings` |

- **Updates replace.** `UpdateSmbShare` replaces the whole share: a field left out takes its default (for example
  `Accounts` null, every account). `UpdateSmbAccount` replaces `Uid`, `Gid`, and `Groups`, keeps the password, and
  refuses `Password`; change it with the password methods.
- **Passwords are never read back.** The account shows `HasPassword` and `PasswordSetUtc` only. A generated password is
  in the answer of `GenerateSmbAccountPassword` once; a set password is not returned.
- **Warnings.** A created or replaced share carries `Warnings` when clients cannot connect yet (SMB off, guests off,
  encryption that keeps guests out) or when the share is lost on restart (Memory mode).
- **Accounts from `Smb.Accounts`** list with source `Settings`; changing or deleting one is `409 Conflict`.
- Reads return null and deletes false for a 404. Over WebSocket the operations are `SmbShareList`, `SmbShareCreate`,
  `SmbShareRead`, `SmbShareUpdate`, `SmbShareDelete`, `SmbAccountList`, `SmbAccountCreate`, `SmbAccountRead`,
  `SmbAccountUpdate`, `SmbAccountDelete`, and `SmbAccountSetPassword`, with the share ID or account name in `Key`.

The offline tests in each SDK share [`fixtures/files/smb.json`](fixtures/files/smb.json): every call with its REST
request, its WebSocket message, and a record of each type.

### Open files and locks

Every SDK lists the files that NFS and SMB clients have open and the byte ranges they have locked, on every controller
and on Warden's file servers, and releases them.

| Capability | C# | Python | JavaScript |
|---|---|---|---|
| List, the oldest first | `EnumerateFileHoldsAsync`, `AllFileHoldsAsync` | `enumerate_file_holds`, `iterate_file_holds` | `enumerateFileHolds`, `allFileHolds` |
| Release one, or all of a client | `ReleaseFileHoldsAsync` | `release_file_holds` | `releaseFileHolds` |
| Through Warden, for one tenant | `Tenant(id).FileProtocols.Holds`: `ListAsync`, `EnumerateAsync`, `AllAsync`, `ReleaseAsync` | `tenant(id).file_protocols.holds`: `list`, `enumerate`, `all`, `release` | `tenant(id).fileProtocols.holds`: `list`, `enumerate`, `all`, `release` |

- **Releasing is for a client that is known to be gone.** Nothing checks that it is. A client that is still there loses
  its lock or open file without being asked, and another client may change the file.
- A release names exactly one of `Id` (one open or lock) and `ClientId` (everything the client holds), and takes
  `Containers` and a `Reason` of up to 256 characters. An open takes its locks along. The client ID of 32 zeros, which SMB
  clients before SMB 2.1 share, is refused (400).
- The call takes up to about 10 seconds when another controller or a Warden serves the client. Each item of the answer is
  `Released`, `Pending` (that server has not answered yet, and does it when it can), or `Failed`.
- A release that finds nothing throws a 404: the client let go, or somebody released it before.
- Filter the list by kind, protocol, client, node, and containers. The other fields of the general enumeration query
  (prefix, ordering, creation time) have no effect on it.
- Over WebSocket the operations are `FileHoldEnumerate` and `FileHoldRelease`, with the REST body in `Body`.

The offline tests share [`fixtures/files/file-holds.json`](fixtures/files/file-holds.json).

## Running the SDK tests

Each SDK has unit tests that need no server, live tests against a running controller, and Warden tests that
start their own controller and Warden. The live tests use the same environment variables in all three SDKs:

| Variable | Effect |
|---|---|
| `PEPPERX_URL`, `PEPPERX_WS_URL` | The controller under test. Default `http://127.0.0.1:8000` and `ws://127.0.0.1:8002/`. |
| `PEPPERX_TOKEN` | Send this bearer token (a Warden session token) on every live request. |
| `PEPPERX_EMAIL`, `PEPPERX_PASSWORD` | Sign in for a Warden session, refreshed as needed. Used when `PEPPERX_TOKEN` is unset. |
| `PEPPERX_ACCESS_KEY`, `PEPPERX_SECRET_KEY` | Send a Warden credential's keys directly. Used when neither of the above is set. |
| `PEPPERX_TENANT` | Tenant GUID sent with the credentials above (`x-tenant-guid`), for example `default`. |
| `PEPPERX_S3_URL` | The S3 endpoint for the S3 example and its live test. Default `http://127.0.0.1:8001`. |
| `PEPPERX_S3_ACCESS_KEY`, `PEPPERX_S3_SECRET_KEY` | S3 signing keys. Default `PEPPERX_ACCESS_KEY` and `PEPPERX_SECRET_KEY`, else placeholders for a controller with `S3.AllowAnonymous`. |
| `PEPPERX_S3_REGION`, `PEPPERX_S3_ADDRESSING` | Region (default `us-west-1`) and `path` (default) or `virtual` addressing. |

Without credentials the live tests expect a bare, unauthenticated controller; they first list containers and
skip, with the reason, when the server answers 401 or 403 (PepperX.Warden, or any authenticated
deployment), so a Warden stack on the default ports no longer makes them fail. With credentials every
live client in the suite applies them. Through Warden, controller administration calls (statistics, nodes,
memory, settings) and the controller's own health fields are not served to tenant users; the suites detect
that from the server (health response shape, or 403/404 on `GET /v1.0/admin/stats`) and skip those
tests with the reason. Run them against a bare controller. See the testing section of each SDK's README.

## Which client to use

Use the REST client by default. Use the WebSocket client when you are issuing many operations and
want to avoid per-request connection overhead. Requests are correlated by
identifier, so many can be in flight on one connection, and the connection also delivers change
notifications.

## S3, Redis, and MCP

PepperX also speaks three protocols that already have mature client ecosystems, so no PepperX-specific
SDK is provided for them. Use the standard clients:

| Protocol | C# | Python | JavaScript |
|---|---|---|---|
| S3 | `AWSSDK.S3` | `boto3` | `@aws-sdk/client-s3` |
| Redis RESP | `StackExchange.Redis` | `redis-py` | `ioredis`, `node-redis` |
| MCP | any MCP client | any MCP client | any MCP client |

Point them at the relevant PepperX port. See [S3_API.md](../docs/S3_API.md), [RESP_API.md](../docs/RESP_API.md),
and [MCP_API.md](../docs/MCP_API.md). The SDKs have no MCP client.

### Using S3

Each SDK README has a "Using S3" section and an S3 example written with that language's AWS SDK, which the
SDK's own test harness runs against a controller and, with the harness's own controller and Warden, through Warden in
both addressing styles. The configuration those runs use:

| Setting | Against a controller | Through Warden |
|---|---|---|
| Endpoint | The controller's S3 port (default 8001) | Warden's S3 data plane port |
| Credentials | Any access key and secret while `S3.AllowAnonymous` is true (the default). When it is false, the controller's static pair (`S3.StaticAccessKey`, `S3.StaticSecretKey`), and every signature is verified | A Warden credential's access key and secret. Its user and the credential each need a role grant, for example `TenantAdmin` |
| Region | `us-west-1` (`S3.Region`) | One of `dataPlane.s3Protocol.regions`, default `us-west-1` |
| Addressing | Path-style (`ForcePathStyle`, `addressing_style="path"`, `forcePathStyle: true`); virtual-hosted once `S3.BaseDomains` is set | Path-style, or virtual-hosted on a shared base domain (`dataPlane.s3Protocol.baseDomains`) or the tenant's `s3BaseDomain` |
| Checksums | Leave the SDK defaults: the AWS SDKs send a CRC checksum on uploads and PepperX verifies and stores it (CRC64NVME when none is sent); ask for `ChecksumMode` `ENABLED` on reads to have the SDK validate it | Same; Warden passes the checksum headers through |
| Presigned URLs | Signature Version 4, or Signature Version 2 (boto3's default for a custom endpoint), verified when `S3.AllowAnonymous` is false | Signature Version 4 only. boto3 must be created with `signature_version="s3v4"`; its default presigns with SigV2, which Warden refuses with `403` |
| Conditional writes | `IfNoneMatch: "*"` creates a lock once (the second writer gets `412 PreconditionFailed`); `IfMatch: <etag>` is a compare and swap | Same |
| Conditional reads | `IfNoneMatch: <etag>` answers `304`, which each AWS SDK raises as an error with status 304 | Same |

Run an example: `dotnet run --project csharp/src/Sdk.ConsoleApp -- s3`, `python python/examples/s3.py`, or
`node js/examples/s3.mjs`. Each reads the `PEPPERX_S3_*` variables above and, when `PEPPERX_URL` is set, also
reads the object back through the PepperX REST client to show its user metadata and checksum (one
namespace). Through S3, `HeadObject` metadata includes PepperX's own `pepperx-value-type` entry next to yours.
