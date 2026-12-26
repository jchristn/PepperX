# PepperX WebSockets API

REST-equivalent operations over a single persistent connection. It exists for clients that issue
many small operations and would otherwise pay connection setup on each one, and for clients that want
several requests in flight at once without a connection pool. It also carries the data-type command
interface, backups, snapshot reads, the Memory-mode report, and pushed change notifications.

This document describes PepperX 0.6.0, which is alpha software.

Default port: **8002** (`Websocket.Port`). Endpoint: `ws://127.0.0.1:8002/`.

**Host header.** With `Websocket.Hostname` set to `*` (the shipped setting) the listener binds every
interface and accepts a handshake whatever its `Host` header names. With a specific hostname it binds
that address only, and the handshake's `Host` must name it. The listener is built on `HttpListener`
(through WatsonWebsocket), which matches the `Host` header against its bound names and answers `404`
otherwise. Neither offers a way to bind one address while accepting any `Host`, so with `127.0.0.1`
a handshake that names the controller by any other name is refused. REST and S3 accept any `Host` in both cases. A client
that must connect through another name (a container reaching the host as `host.docker.internal`,
say) either uses a controller with `Hostname` `*` or sends the bound name in its handshake (websocat's
`--ws-c-uri`).

**Behind an HTTP reverse proxy.** `Websocket.TrustedProxies` lists the proxies or load balancers in front of
the listener (addresses or CIDR ranges; `PEPPERX_WS_TRUSTED_PROXIES` as a comma-separated list). An upgrade
from one of them may name the client in `X-Forwarded-For`, and that address is kept for the connection's
lifetime and recorded as the client in analytics. The header is ignored from any other peer, and the
list is empty by default. See
[Forwarded client addresses on HTTP](HIGH_AVAILABILITY.md#forwarded-client-addresses-on-http).

---

## Contents

- [Envelopes](#envelopes)
- [Correlation and concurrency](#correlation-and-concurrency)
- [Operations](#operations)
- [Structured values](#structured-values)
- [Commands and transactions](#commands-and-transactions)
- [Object expiry](#object-expiry)
- [Backups](#backups)
- [Snapshots](#snapshots)
- [Versioning](#versioning)
- [Memory mode](#memory-mode)
- [Analytics](#analytics)
- [Storage administration](#storage-administration)
- [Jobs](#jobs)
- [Filesystem](#filesystem)
- [Notifications](#notifications)
- [Binary payloads](#binary-payloads)
- [Examples](#examples)
- [Errors](#errors)
- [Through Warden](#through-warden)

---

## Envelopes

Every message is a JSON object. Clients send request envelopes; the server replies with response
envelopes.

### Request

```json
{
  "RequestId": "req-1",
  "Operation": "ObjectWrite",
  "Container": "telemetry",
  "Key": "metrics/cpu.json",
  "Body": {
    "ContentType": "application/json",
    "DataBase64": "eyJjcHUiOiAwLjQyfQ==",
    "Labels": ["metric", "cpu"],
    "Tags": { "resolution": "1m" },
    "Object": { "pipeline": "ingest" }
  }
}
```

| Field | Type | Notes |
|---|---|---|
| `RequestId` | string | Echoed back on the response. Required if you want to correlate. |
| `Operation` | enum | See [operations](#operations) |
| `Container` | string | Container name, when the operation needs one |
| `Key` | string | Object key (or backup id for the `Backup*` operations, schedule name or `sch_` id for `SnapshotScheduleRead`), when the operation needs one |
| `KeyBase64` | string | The key bytes in base64 (standard or URL-safe alphabet), in place of `Key`, for a key that is not valid UTF-8. With `Key` as well, both must name the same bytes |
| `VersionId` | string | An object version for `ObjectRead`, `ObjectReadMetadata`, `ObjectUpdateMetadata`, `ObjectDelete`, and `ObjectVersionRestore`: a version ID from a listing or a write, or `null` (the string) for the null version. Absent addresses the current version. See [versioning](#versioning) |
| `Snapshot` | string | A snapshot name or identifier (`snp_...`) for `SnapshotRead`, `SnapshotObjectList`, `SnapshotObjectRead`, `SnapshotDelete`, and `SnapshotRestore`, and for `CloneCreate` to clone that snapshot. See [snapshots](#snapshots) |
| `Body` | object | Operation-specific payload |

### Binary keys and the empty key

Keys are byte strings, as in Redis. The rules are the REST ones
([binary keys](REST_API.md#binary-keys-and-the-empty-key)):

- A key that is not valid UTF-8 goes in `KeyBase64` instead of `Key`. Every result that carries a key
  (metadata, listings, write and expiry results, top keys, events) has `Key` null and `KeyBase64` for
  such a key, and `Key` alone for a text key. Every key source given (the envelope's `Key` and
  `KeyBase64`, and for `Command` the body's) must name the same bytes; sources that differ, or
  `KeyBase64` that is not valid base64, are `400 BadRequest`. For the `Backup*` operations `Key` is the
  backup id.
- The object operations (`ObjectWrite`, `ObjectRead`, `ObjectExists`, `ObjectReadMetadata`,
  `ObjectUpdateMetadata`, `ObjectDelete`, `ObjectUpdateExpiry`) cannot address the empty key `""`.
  They refuse it with `400 BadRequest` and a message pointing to the `Command` operation.
- `Command` and `Transaction` accept the empty key as `"Key": ""`; an absent or null `Key` means a
  keyless command.

```json
{ "RequestId": "b1", "Operation": "ObjectRead", "Container": "app", "KeyBase64": "dXNlcjr/AA==" }
{ "RequestId": "b2", "Operation": "Command", "Container": "app", "Key": "", "Body": { "Command": "GET" } }
```

### Response

```json
{
  "RequestId": "req-1",
  "Type": "Response",
  "Success": true,
  "StatusCode": 201,
  "Result": { "ExtentId": "ext_...", "Key": "metrics/cpu.json", "SizeBytes": 12, "ValueType": "String", "Version": 1 }
}
```

| Field | Type | Notes |
|---|---|---|
| `Type` | string | Always `Response` for a reply. Messages the server pushes on its own carry `Notification` or `Overflow` instead; see [notifications](#notifications) |
| `RequestId` | string | The value from the request |
| `Success` | bool | Whether the operation succeeded |
| `StatusCode` | int | The HTTP status the equivalent REST call would return |
| `Result` | object | Operation-specific result, absent on failure |
| `Error` | object | `{ Error, Message, StatusCode }` on failure, absent otherwise |
| `DataBase64` | string | String payload for `ObjectRead`, absent otherwise |

A PepperX controller leaves out fields that are null; a client should treat an absent field and `null` alike
(Warden, for one, may send them as `null`).

The status code is carried explicitly so a client can reuse the REST error handling it already has
instead of learning a second error vocabulary.

---

## Correlation and concurrency

Responses are not guaranteed to arrive in request order. A large read issued first may complete
after a small one issued second, and serializing them would defeat the point of the connection.

Match responses to requests by `RequestId`. Generate one per request; the server treats it as an
opaque string and only echoes it. A request sent without a `RequestId` still gets a response, but with
several in flight you will not be able to tell which one it belongs to.

The controller works on at most `Websocket.MaxConcurrentRequests` (32) requests of one connection at once. A request counts until its
response is sent. When that many are in progress, the controller does not read from the connection until one is finished: nothing is
refused or lost, and later requests wait. So read the responses while you send. A client that sends without reading ends up with
its own sends waiting. Notifications of subscriptions do not count, and other connections are not affected. `Unsubscribe` is a
request and waits like the others; closing the connection ends its subscriptions.

The reference SDK clients ([C#](../sdk/csharp), [Python](../sdk/python), [JavaScript](../sdk/js)) implement
this with a pending-request map keyed by `RequestId`, which is the pattern to copy.

---

## Operations

| Operation | Container | Key | Body | Equivalent REST |
|---|:---:|:---:|---|---|
| `Health` | | | | `GET /` (the result is `{ Name, Version, Mode }`) |
| `ContainerCreate` | | | `{ Name, Tags, DefaultTtlSeconds, ... }`, the REST create body | `PUT /v1.0/containers` |
| `ContainerRead` | yes | | | `GET /v1.0/containers/{c}` |
| `ContainerExists` | yes | | | `HEAD /v1.0/containers/{c}` (the result is `{ Exists }`) |
| `ContainerList` | | | enumeration query; `Names` as for `ContainerEnumerate` | `GET /v1.0/containers` |
| `ContainerEnumerate` | | | enumeration query; `Names` (up to 1000 exact container names; names that match no container are ignored, more than 1000 is a `400`) returns only those containers | `POST /v1.0/containers/enumerate` |
| `ContainerUpdateTags` | yes | | tag map | `PUT /v1.0/containers/{c}/tags` |
| `ContainerDelete` | yes | | | `DELETE /v1.0/containers/{c}` |
| `ObjectWrite` | yes | yes | write body (below) | `POST /v1.0/containers/{c}/object` |
| `ObjectRead` | yes | yes | `{ Offset, Count }` for structured values; the envelope's `VersionId` reads one version | `GET .../object` |
| `ObjectExists` | yes | yes | | `HEAD .../object` (the result is `{ Exists }`) |
| `ObjectReadMetadata` | yes | yes | the envelope's `VersionId` describes one version | `GET .../object/metadata` |
| `ObjectUpdateMetadata` | yes | yes | `{ Labels, Tags, Object, ClearObject, FileAttributes }`; the envelope's `VersionId` updates one version (labels and tags only for a noncurrent one; `FileAttributes` are refused with it) | `PUT .../object/metadata` |
| `ObjectDelete` | yes | yes | the envelope's `VersionId` removes one version permanently | `DELETE .../object` |
| `ObjectUpdateExpiry` | yes | yes | `{ ExpiresUtc, TtlSeconds, Condition }` | `PUT .../object/expiry` |
| `ObjectList` | yes | | enumeration query | `GET .../objects` |
| `ObjectEnumerate` | yes | | enumeration query | `POST .../objects/enumerate` |
| `SearchEnumerate` | | | enumeration query | `POST /v1.0/objects/enumerate` |
| `Command` | yes | optional | `{ Key, Command, Arguments, ArgumentEncoding }` | `POST /v1.0/containers/{c}/command` |
| `Transaction` | yes | | `{ Watch, Commands }` | `POST /v1.0/containers/{c}/transaction` |
| `BackupCreate` | optional | | `{ Name, Container, RetentionDays, IncludeVersions }` | `POST /v1.0/backups` |
| `BackupList` | optional | | `{ MaxResults, ContinuationToken, Container, Containers }`; the envelope's `Container` stands in for `Body.Container`. `MaxResults` 1 to 1000 | `POST /v1.0/backups/enumerate` |
| `BackupRead` | | backup id | | `GET /v1.0/backups/{id}` |
| `BackupDelete` | | backup id | | `DELETE /v1.0/backups/{id}` |
| `BackupRestore` | | backup id | `{ TargetContainer, SourceContainer, ClearTarget }` | `POST /v1.0/backups/{id}/restore` |
| `SnapshotCreate` | yes | | `{ Name, Description, RetentionDays, ExpiresUtc }` | `POST /v1.0/containers/{c}/snapshots` |
| `SnapshotList` | optional | | `{ MaxResults, ContinuationToken, Skip, Kind, Container, Containers }`; without a container, every container's snapshots. `MaxResults` 1 to 1000 | `GET /v1.0/containers/{c}/snapshots`, `GET /v1.0/snapshots` |
| `SnapshotRead` | yes | | (the envelope's `Snapshot`) | `GET /v1.0/containers/{c}/snapshots/{s}` |
| `SnapshotObjectList` | yes | | `{ MaxResults, ContinuationToken, Skip, Prefix, IncludeVersions }` (and the envelope's `Snapshot`). `MaxResults` 1 to 1000 | `GET .../snapshots/{s}/objects` |
| `SnapshotObjectRead` | yes | yes | `{ Offset, Count }` for structured values; the envelope's `Snapshot` and `VersionId` | `GET .../snapshots/{s}/object` |
| `SnapshotDelete` | yes | | (the envelope's `Snapshot`) | `DELETE /v1.0/containers/{c}/snapshots/{s}` |
| `SnapshotRestore` | yes | | `{ Keys, KeysBase64, Prefix, All, TargetContainer, Overwrite }` (and the envelope's `Snapshot`) | `POST .../snapshots/{s}/restore` |
| `SnapshotSpace` | yes | | | `GET /v1.0/containers/{c}/snapshot-space` |
| `SnapshotScheduleList` | yes | | `{ MaxResults, ContinuationToken, Skip }`. `MaxResults` 1 to 1000 | `GET /v1.0/containers/{c}/snapshot-schedules` |
| `SnapshotScheduleRead` | yes | schedule name or id | | `GET /v1.0/containers/{c}/snapshot-schedules/{s}` |
| `CloneCreate` | yes | | `{ Name, KeepSnapshot, Wait }`; with the envelope's `Snapshot` a clone of that snapshot, without one of the container now | `POST .../snapshots/{s}/clone`, `POST /v1.0/containers/{c}/clone` |
| `CloneRead` | yes | | | `GET /v1.0/containers/{c}/clone` |
| `ContainerLineage` | yes | | | `GET /v1.0/containers/{c}/lineage` |
| `AdminStats` | | | | `GET /v1.0/admin/stats` |
| `AdminNodes` | | | | `GET /v1.0/admin/nodes` |
| `Memory` | | | | `GET /v1.0/admin/memory` |
| `MemoryTopKeys` | optional | | `{ Count, Container, ValueType }` | `GET /v1.0/admin/memory/top-keys` |
| `MemoryUpdate` | | | memory settings (below) | `PUT /v1.0/admin/memory` |
| `Analytics` | | | `{ View, ... }` (see [Analytics](#analytics)) | `GET /v1.0/admin/analytics/{view}` |
| `ContainerVersioningRead` | yes | | | `GET /v1.0/containers/{c}/versioning` |
| `ContainerVersioningUpdate` | yes | | `{ State }` | `PUT /v1.0/containers/{c}/versioning` |
| `ContainerRetentionRead` | yes | | | `GET /v1.0/containers/{c}/retention` |
| `ContainerRetentionUpdate` | yes | | `{ NoncurrentVersionExpirationDays, NewerNoncurrentVersions, ExpiredObjectDeleteMarkerCleanup }` | `PUT /v1.0/containers/{c}/retention` |
| `ObjectVersionList` | yes | optional | `{ Prefix, Delimiter, KeyMarker, VersionIdMarker, MaxResults }` | `POST /v1.0/containers/{c}/versions/enumerate` |
| `ObjectVersionRestore` | yes | yes | (the envelope's `VersionId`) | `POST .../object/restore` |
| `AdminCluster` | | | enumeration query; `Role` | `POST /v1.0/admin/cluster/enumerate` |
| `StorageHealth` | | | | `GET /v1.0/admin/storage/health` |
| `UnreadableObjectList` | | | enumeration query; `Container`, `IsLost` | `POST /v1.0/admin/storage/unreadable/enumerate` |
| `OrphanShardList` | | | enumeration query; `StorageNodeId`, `VolumeId`, `ExtentId` | `POST /v1.0/admin/storage/orphans/enumerate` |
| `OrphanShardPurge` | | | `{ StorageNodeId, OlderThanHours, Confirm }` | `POST /v1.0/admin/storage/orphans/purge` |
| `StorageNodeList` | | | enumeration query; `State`, `Zone` | `POST /v1.0/admin/storage/nodes/enumerate` |
| `StorageNodeRead` | | storage node id | | `GET /v1.0/admin/storage/nodes/{id}` |
| `StorageNodeDrain` | | storage node id | | `POST /v1.0/admin/storage/nodes/{id}/drain` |
| `StorageNodeUndrain` | | storage node id | | `POST /v1.0/admin/storage/nodes/{id}/undrain` |
| `StorageNodeRetire` | | storage node id | `{ ConfirmDataLoss }` | `POST /v1.0/admin/storage/nodes/{id}/retire` |
| `StorageVolumeList` | | | enumeration query; `StorageNodeId`, `State`, `Health`, `MinFillPercent`, `FullestFirst` | `POST /v1.0/admin/storage/volumes/enumerate` |
| `StorageVolumeRead` | | volume id | | `GET /v1.0/admin/storage/volumes/{id}` |
| `StorageVolumeDrain` | | volume id | | `POST /v1.0/admin/storage/volumes/{id}/drain` |
| `StorageVolumeUndrain` | | volume id | | `POST /v1.0/admin/storage/volumes/{id}/undrain` |
| `StorageVolumeRetire` | | volume id | `{ ConfirmDataLoss }` | `POST /v1.0/admin/storage/volumes/{id}/retire` |
| `ProtectionPolicyList` | | | enumeration query; `Scheme`, `IsDefault` | `POST /v1.0/admin/storage/policies/enumerate` |
| `ProtectionPolicyCreate` | | | policy fields | `POST /v1.0/admin/storage/policies` |
| `ProtectionPolicyRead` | | policy id | | `GET /v1.0/admin/storage/policies/{id}` |
| `ProtectionPolicyUpdate` | | policy id | the policy fields to change, `Reprotect` | `PUT /v1.0/admin/storage/policies/{id}` |
| `ProtectionPolicyDelete` | | policy id | | `DELETE /v1.0/admin/storage/policies/{id}` |
| `ContainerProtectionRead` | yes | | | `GET /v1.0/containers/{c}/protection` |
| `ContainerProtectionUpdate` | yes | | `{ PolicyId, Volatile, Reprotect }` | `PUT /v1.0/containers/{c}/protection` |
| `StorageJobList` | | | enumeration query; `Kind`, `State`, `StorageNodeId`, `Container`, `ParentJobId` | `POST /v1.0/admin/storage/jobs/enumerate` |
| `StorageJobRead` | | job id | | `GET /v1.0/admin/storage/jobs/{id}` |
| `StorageJobRetry` | | job id | | `POST /v1.0/admin/storage/jobs/{id}/retry` |
| `StorageJobCancel` | | job id | | `POST /v1.0/admin/storage/jobs/{id}/cancel` |
| `RebalancePlanCreate` | | | `{ TolerancePercent }`, optional | `POST /v1.0/admin/storage/rebalance/plans` |
| `RebalancePlanList` | | | enumeration query; `State` | `POST /v1.0/admin/storage/rebalance/plans/enumerate` |
| `RebalancePlanRead` | | plan id | | `GET /v1.0/admin/storage/rebalance/plans/{id}` |
| `RebalancePlanExecute` | | plan id | | `POST /v1.0/admin/storage/rebalance/plans/{id}/execute` |
| `RebalancePlanPause` | | plan id | | `POST /v1.0/admin/storage/rebalance/plans/{id}/pause` |
| `RebalancePlanResume` | | plan id | | `POST /v1.0/admin/storage/rebalance/plans/{id}/resume` |
| `RebalancePlanCancel` | | plan id | | `POST /v1.0/admin/storage/rebalance/plans/{id}/cancel` |
| `RebalancePlanRetry` | | plan id | | `POST /v1.0/admin/storage/rebalance/plans/{id}/retry` |
| `RebalanceMoveList` | | plan id | enumeration query; `State` | `POST /v1.0/admin/storage/rebalance/plans/{id}/moves/enumerate` |
| `JobList` | | | job query, optional; `Kind`, `State`, `Container`, `TenantId`, `ParentJobId`, `ScheduleId` | `POST /v1.0/admin/jobs/enumerate` |
| `JobRead` | | job id | | `GET /v1.0/admin/jobs/{id}` |
| `JobCancel` | | job id | | `POST /v1.0/admin/jobs/{id}/cancel` |
| `JobRetry` | | job id | | `POST /v1.0/admin/jobs/{id}/retry` |
| `JobSummary` | | | | `GET /v1.0/admin/jobs/summary` |
| `JobKindList` | | | | `GET /v1.0/admin/jobs/kinds` |
| `JobScheduleList` | | | | `GET /v1.0/admin/jobs/schedules` |
| `JobScheduleRead` | | schedule id or name | | `GET /v1.0/admin/jobs/schedules/{idOrName}` |
| `JobScheduleUpdate` | | schedule id or name | `{ Enabled, IntervalSeconds, Cron, Reset }` | `PUT /v1.0/admin/jobs/schedules/{idOrName}` |
| `JobScheduleRun` | | schedule id or name | | `POST /v1.0/admin/jobs/schedules/{idOrName}/run` |
| `LivenessList` | | | | `GET /v1.0/admin/jobs/liveness` |
| `FileResolve` | yes | | `{ Path, PathBase64, FollowSymlinks }` | `GET .../fs/resolve` |
| `FileObjectRead` | yes | | `{ ObjectId }` | `GET .../fs/objects/{id}` |
| `FileAttributesUpdate` | yes | | `{ ObjectId, IfMatch, ...attributes }` | `PATCH .../fs/objects/{id}` |
| `FileEntryList` | yes | | `{ ObjectId, ...listing query }` | `POST .../fs/objects/{id}/entries/enumerate` |
| `FileEntryCreate` | yes | | `{ ObjectId, ...create fields }` | `POST .../fs/objects/{id}/entries` |
| `FileEntryDelete` | yes | | `{ ObjectId, Name, NameBase64, ExpectKind }` | `DELETE .../fs/objects/{id}/entries` |
| `FileDelete` | yes | | `{ Entries }`; `202` while it goes on | `POST .../fs/delete` |
| `FileDeleteRead` | yes | | `{ JobId }` | `GET .../fs/delete/{jobId}` |
| `FileDeleteCancel` | yes | | `{ JobId }` | `DELETE .../fs/delete/{jobId}` |
| `FileRename` | yes | | the rename body | `POST .../fs/rename` |
| `FileLink` | yes | | the link body | `POST .../fs/link` |
| `FileDataRead` | yes | | `{ ObjectId, Offset, Count }`; the bytes come back in `DataBase64` | `GET .../fs/objects/{id}/data` |
| `FileDataWrite` | yes | | `{ ObjectId, Offset, Stable, IfMatch }`; the bytes in the envelope's `DataBase64` | `PUT .../fs/objects/{id}/data` |
| `FileCommit` | yes | | `{ ObjectId }` | `POST .../fs/objects/{id}/commit` |
| `SmbShareList` | | | share query; `Container`, `Prefix` | `POST /v1.0/admin/smb/shares/enumerate` |
| `SmbShareCreate` | | | the share | `POST /v1.0/admin/smb/shares` |
| `SmbShareRead` | | share ID | | `GET /v1.0/admin/smb/shares/{id}` |
| `SmbShareUpdate` | | share ID | the share | `PUT /v1.0/admin/smb/shares/{id}` |
| `SmbShareDelete` | | share ID | | `DELETE /v1.0/admin/smb/shares/{id}` |
| `SmbAccountList` | | | account query; `Source`, `Prefix` | `POST /v1.0/admin/smb/accounts/enumerate` |
| `SmbAccountCreate` | | | the account | `POST /v1.0/admin/smb/accounts` |
| `SmbAccountRead` | | account name | | `GET /v1.0/admin/smb/accounts/{name}` |
| `SmbAccountUpdate` | | account name | `{ Uid, Gid, Groups }` | `PUT /v1.0/admin/smb/accounts/{name}` |
| `SmbAccountDelete` | | account name | | `DELETE /v1.0/admin/smb/accounts/{name}` |
| `SmbAccountSetPassword` | | account name | `{ Password }` or `{ Generate: true }` | `PUT /v1.0/admin/smb/accounts/{name}/password` |
| `FileHoldEnumerate` | | | `{ Kind, Protocol, ClientId, NodeId, Containers }` and paging | `POST /v1.0/admin/files/holds/enumerate` |
| `FileHoldRelease` | | | `{ Id }` or `{ ClientId }`, with `Containers`, `Reason` | `POST /v1.0/admin/files/holds/release` |
| `Subscribe` | | | event filter | (WebSocket only) |
| `Unsubscribe` | | | `{ SubscriptionId }` | (WebSocket only) |

The enumeration query body is the same as on REST; see
[search and enumeration](REST_API.md#search-and-enumeration). Its `ValueTypes` filter limits results
to keys of the listed data types, and every result carries `ValueType`.

`BackupList`, `SnapshotList`, `SnapshotObjectList`, and `SnapshotScheduleList` take a `MaxResults` from 1 to 1000
(default 100). A value outside that range is refused with `400 BadRequest` (`MaxResults must be from 1 to 1000.`),
as the MCP list tools refuse it. (REST's snapshot routes read more than 1000 as 1000.)

`ContainerDelete` deletes only an empty container (`{ "Deleted": true }`, `StatusCode` `204`); a container
that still holds objects fails with `409 NotEmpty`. There is no `force` over WebSockets; use REST or MCP to delete a container with its
contents.

### `ObjectWrite` body

| Field | Type | Notes |
|---|---|---|
| `DataBase64` | string | String payload, base64-encoded |
| `ContentType` | string | MIME type |
| `ValueType` | string | Structured value type (`Hash`, `List`, `Set`, `SortedSet`, `Stream`, `Json`, `BloomFilter`, and so on). With `Value`, makes `Value` the envelope's inner value |
| `Value` | any | Structured value: the whole envelope, or with `ValueType` only its inner value. Takes the place of `DataBase64` |
| `Labels` | array | Flat list of strings |
| `Tags` | object | String-to-string map |
| `Object` | any | Freeform JSON metadata |
| `NoOverwrite` | bool | Fail instead of replacing an existing key |
| `TtlSeconds` | long | Expire this many seconds after the write (greater than zero) |
| `ExpiresUtc` | string | Expire at this ISO 8601 time (must be in the future) |
| `NoExpiry` | bool | Never expire, even if the container has a default TTL |
| `UserMetadata` | object | Strings only: user metadata, name to value (the entries S3 returns as `x-amz-meta-*`) |
| `ContentDisposition`, `ContentEncoding`, `ContentLanguage`, `CacheControl` | string | Strings only: the content headers S3 and REST reads return |
| `ExpiresHeader` | string | Strings only: the `Expires` header, stored verbatim. Not the object's expiry (`ExpiresUtc`) |

The user metadata and content header fields follow the [REST rules](REST_API.md#object-attributes-user-metadata-and-content-headers):
names are stored lowercase, the `pepperx-` prefix is reserved, user metadata is at most
`Storage.MaxUserMetadataBytes` (default 2048) bytes (`413` over it), and a structured value with any of
them is `400` with nothing written. `ObjectRead` of a string and `ObjectReadMetadata` return them, each
version its own; `ObjectRead` of a string also returns `Etag` (the value S3 reports, see
[S3_API.md, A note on ETags](S3_API.md#a-note-on-etags)) and `FileAttributes` (object ID, mode, owner, group, link
count, times, change counter), as `ObjectReadMetadata`, `ObjectWrite`, and `ObjectUpdateMetadata` do; `ObjectReadMetadata` also returns `ChecksumAlgorithm`, `ChecksumValue`,
and `ChecksumType` (a string `ObjectWrite` stores a full-object CRC64NVME of its bytes, as an S3
`PutObject` does; `S3.DefaultChecksumAlgorithm` `None` turns it off), and `PartCount` for an object
assembled from a multipart upload. Each is omitted when unset.

At most one of `TtlSeconds`, `ExpiresUtc`, and `NoExpiry`; with none, the container's default TTL
applies, for strings and structured values alike.

---

## Structured values

Hashes, lists, sets, sorted sets, streams, JSON documents, the probabilistic types, time series, and
vector sets are read and written as their JSON envelope. The envelope format, its ordering, encoding,
paging, and truncation rules, and an example per type are in
[`DATA_TYPES.md`](DATA_TYPES.md#envelopes-by-type); this section covers only how the WebSocket
operations carry it.

### Reading

`ObjectRead` on a structured key returns the envelope in `Result.Value` and leaves `DataBase64` null:

```json
{ "RequestId": "r1", "Operation": "ObjectRead", "Container": "app", "Key": "user:1",
  "Body": { "Offset": 0, "Count": 100 } }
```

```json
{
  "RequestId": "r1",
  "Type": "Response",
  "Success": true,
  "StatusCode": 200,
  "Result": {
    "Key": "user:1",
    "ExtentId": "ext_...",
    "ValueType": "Hash",
    "Version": 7,
    "MemberCount": 2,
    "Truncated": false,
    "ExpiresUtc": null,
    "ContentType": "application/vnd.pepperx.value+json",
    "Value": { "Type": "Hash", "Encoding": "Utf8", "Count": 2, "Value": { "name": "Ada", "visits": "42" } }
  }
}
```

`Offset` and `Count` in the body page through the members, as `?offset=&count=` does on REST; both
are optional and ignored for strings. `Version` is the value to pass in a transaction's `Watch`. A
string read returns `Key`, `ExtentId`, `SizeBytes`, `Sha256`, `ContentType`, `ExpiresUtc`,
`ValueType` (`String`), `Version`, and `VersionId`, plus whichever of `UserMetadata`,
`ContentDisposition`, `ContentEncoding`, `ContentLanguage`, `CacheControl`, and `ExpiresHeader` the
object has, with the bytes in `DataBase64`. A value here is JSON text, so user metadata that is not
US-ASCII comes back as written, with no RFC 2047 encoding.

### Writing

`ObjectWrite` writes a structured value when the body has `Value`, or when `ContentType` is
`application/vnd.pepperx.value+json` and `DataBase64` holds the envelope bytes. Either form replaces
whatever the key held, the way Redis `SET` does. `Value` can be the whole envelope exactly as a read
returned it:

```json
{ "RequestId": "w1", "Operation": "ObjectWrite", "Container": "app", "Key": "user:1",
  "Body": { "Value": { "Type": "Hash", "Value": { "name": "Ada", "visits": "42" } }, "TtlSeconds": 3600 } }
```

or just the inner value, with `ValueType` naming the type:

```json
{ "RequestId": "w2", "Operation": "ObjectWrite", "Container": "app", "Key": "queue",
  "Body": { "ValueType": "List", "Value": ["job-1", "job-2"] } }
```

The result is the write response with `ValueType`, `Version`, and `MemberCount` (`StatusCode`
`201`). An envelope with no members deletes the key, as Redis never keeps an empty collection; the
result then has `Deleted: true` and `StatusCode` `200`. See
[`DATA_TYPES.md`](DATA_TYPES.md#writing-a-structured-value) for the write rules.

Any other content type, including plain `application/json`, stores the bytes as a string.

---

## Commands and transactions

`Command` runs one data-type command on one key, atomically, through the same engine RESP uses.
`Container` is required and is created if it does not exist. The key goes in the envelope's `Key` or
in `Body.Key` (`KeyBase64` or `Body.KeyBase64` for a key that is not valid UTF-8, and `"Key": ""` for
the empty key); omit it for keyless commands (`KEYS`, `SCAN`, `DBSIZE`, `FT.*`, `TS.MRANGE`, and the
rest).

```json
{ "RequestId": "c1", "Operation": "Command", "Container": "app", "Key": "user:1",
  "Body": { "Command": "HINCRBY", "Arguments": ["visits", 1] } }
```

```json
{ "RequestId": "c1", "Type": "Response", "Success": true, "StatusCode": 200, "Result": { "Reply": 43 } }
```

`Arguments` are JSON strings or numbers; with `"ArgumentEncoding": "Base64"`, every string argument
is base64 of the bytes to send. The reply is `{ "Reply": ... }`, with `"ReplyEncoding": "Base64"`
added when the reply holds bytes that are not UTF-8. The mapping from Redis replies to JSON is the
table in [`DATA_TYPES.md`](DATA_TYPES.md#reply-mapping).

`Transaction` runs several commands atomically, like `MULTI`/`EXEC`, with optional `Watch`:

```json
{ "RequestId": "t1", "Operation": "Transaction", "Container": "shop",
  "Body": {
    "Watch": [ { "Key": "stock:42", "Version": 17 } ],
    "Commands": [
      { "Key": "stock:42", "Command": "DECRBY", "Arguments": [1] },
      { "Key": "orders", "Command": "RPUSH", "Arguments": ["order-981"] }
    ] } }
```

The result is `{ "Executed": true, "Replies": [6, 12] }`, or `{ "Executed": false, "Replies": null }`
when a watched key changed and nothing ran. A `Watch` or `Commands` entry takes `KeyBase64` in place
of `Key` for a key that is not valid UTF-8, and `"Key": ""` for the empty key. A watched `Version`
of `0` means the key did not exist. A runtime error in one command (for example `WRONGTYPE`)
appears in its place as `{ "Error": "..." }`
and the others still run, as in Redis; a command that does not parse cancels the whole transaction
with a `CommandError` whose message starts with `EXECABORT`. The number of commands is capped by
`Resp.MaxTransactionCommands`. See [`DATA_TYPES.md`](DATA_TYPES.md#transactions).

Blocking commands, pub/sub, connection, server, and `MULTI`/`EXEC`/`WATCH` are refused with
`CommandNotAllowed`. So are Lua scripts and functions, unless the controller's `Resp.Scripting.AllowOnCommandInterface` is
`true`; then they work as [on REST](REST_API.md#lua-scripts): no `Key`, and the script, the number of keys, the keys, and
the other arguments in `Arguments`. A proxy can send [rules for the script](REST_API.md#rules-from-a-proxy-scriptcontext) in
`ScriptContext`, and the response then has the refused commands in `ScriptDenials`. A body with a property given twice is a `BadRequest`. A Redis error reply becomes a failed response with `StatusCode` `400`, `Error`
`CommandError`, and the Redis text as the message.

---

## Object expiry

Expiry works as on [REST](REST_API.md#expiry): set it on `ObjectWrite`, read it as `ExpiresUtc` on
`ObjectRead`, `ObjectReadMetadata`, and enumeration results, and change it with `ObjectUpdateExpiry`:

```json
{ "RequestId": "e1", "Operation": "ObjectUpdateExpiry", "Container": "sessions", "Key": "user-42",
  "Body": { "TtlSeconds": 600, "Condition": "IfGreater" } }
```

`TtlSeconds` or `ExpiresUtc` sets it (zero, negative, or past expires the object now); an empty body
clears it. `Condition` is `Always`, `IfNoExpiry`, `IfHasExpiry`, `IfGreater`, or `IfLess`, matching
Redis `EXPIRE` `NX`/`XX`/`GT`/`LT`. The result is `{ ContainerName, Key, ExtentId, Applied,
PreviousExpiresUtc, ExpiresUtc }`; `StatusCode` is `404` when the object is missing or has already
expired. Expired objects are invisible to every operation at once, before they are removed. Expiry
applies to every value type and never changes the value. Hash-field and set-member expiry are set
with `Command` (`HEXPIRE`, `SEXPIRE`, and the rest).

---

## Backups

The `Backup*` operations are the WebSocket form of the backup routes; [`BACKUPS.md`](BACKUPS.md)
explains what a backup is and what restoring does. The backup id travels in `Key`.

```json
{ "RequestId": "b1", "Operation": "BackupCreate", "Container": "orders", "Body": { "Name": "nightly", "RetentionDays": 7 } }
```

| Operation | Result |
|---|---|
| `BackupCreate` | The completed backup (`StatusCode` `201`). `Body.Container`, or the envelope's `Container`, scopes it to one container; with neither, all containers are backed up. The operation waits for the backup to finish |
| `BackupList` | One page of backups: `MaxResults` from 1 to 1000 (default 100), `ContinuationToken`, an optional `Container` filter, and an optional `Containers` array (at most 1000 names; more is a `400`) for the backups of several containers |
| `BackupRead` | The backup record, with `State` (`Creating`, `Completed`, `Failed`) and `Progress` |
| `BackupDelete` | `{ "Deleted": true }` with `StatusCode` `204`; extents only this backup kept are reclaimed |
| `BackupRestore` | `{ BackupId, ObjectsRestored, StructuredRestored, ExpiredSkipped, Failed, BytesRestored, Registered, Containers, Warnings, DurationMs }` |

A backup record carries `Id`, `Name`, `Scope`, `ContainerId`, `ContainerName`, `State`, `NodeId`,
`CreatedUtc`, `CompletedUtc`, `ExpiresUtc`, `ObjectCount`, `TotalBytes`, `ExtentCount`,
`PlannedObjects`, `ProcessedObjects`, `Progress`, `ExportLocation`, `Error`, and `LastUpdateUtc`. An
unknown id fails with `404 NotFound`. A Memory-mode controller refuses every backup operation with `409
NotSupportedInMode`. `Body.IncludeVersions: true` keeps every version and delete marker of a versioned
container; by default a backup holds current objects only.

---

## Snapshots

The `Snapshot*`, `Clone*`, and `ContainerLineage` operations are the WebSocket form of the snapshot and clone routes
in [`REST_API.md`](REST_API.md#snapshots-and-clones): take, list, read, and delete snapshots, read a snapshot's
objects in place, restore objects from one, clone a snapshot or a container, read a clone's progress and a container's
lineage, and read the space snapshots take and the schedules that take them. The container travels in `Container`
and the snapshot's name or `snp_` identifier in `Snapshot`. Bodies and results are the REST ones.

Delete and restore are here because the backup operations have them (`BackupDelete`, `BackupRestore`). Rollback
and the schedule changes (`PUT` and `DELETE .../snapshot-schedules/{s}`) have no backup equivalent and stay REST only.

```json
{ "RequestId": "s1", "Operation": "SnapshotCreate", "Container": "reports", "Body": { "Name": "before-migration", "RetentionDays": 7 } }
{ "RequestId": "s2", "Operation": "SnapshotObjectList", "Container": "reports", "Snapshot": "before-migration", "Body": { "Prefix": "2026/", "MaxResults": 100 } }
{ "RequestId": "s3", "Operation": "SnapshotObjectRead", "Container": "reports", "Snapshot": "before-migration", "Key": "2026/a.txt" }
{ "RequestId": "s4", "Operation": "CloneCreate", "Container": "reports", "Snapshot": "before-migration", "Body": { "Name": "reports-dev" } }
{ "RequestId": "s5", "Operation": "CloneRead", "Container": "reports-dev" }
{ "RequestId": "s6", "Operation": "SnapshotScheduleRead", "Container": "reports", "Key": "nightly" }
```

| Operation | Result |
|---|---|
| `SnapshotCreate` | The ready snapshot (`StatusCode` `201`). The operation returns once the capture finishes |
| `SnapshotList` | One page of snapshots, newest first: of `Container` (including those of a deleted container that had the name), of the body's `Containers` (at most 1000 names; more is `400`), or of every container when neither is given. `MaxResults` from 1 to 1000 (default 100); `Kind` is `Manual`, `Scheduled`, `Implicit`, or `Safety` |
| `SnapshotRead` | The snapshot record |
| `SnapshotObjectList` | One page of object records in key order. `IncludeVersions: true` lists noncurrent versions and delete markers too. Objects whose expiry has passed are left out |
| `SnapshotObjectRead` | The object as the snapshot holds it, in the same shape as `ObjectRead`: a string's metadata in `Result` (`Key`, `SnapshotId`, `SizeBytes`, `Sha256`, `ContentType`, `ExpiresUtc`, `ValueType`, `Version`, `VersionId`) and its bytes in the response's `DataBase64`; a structured value's envelope, paged by `Body.Offset` and `Body.Count`. The envelope's `VersionId` reads one version |
| `SnapshotDelete` | `{ "Deleted": true }` with `StatusCode` `204`, as `BackupDelete`. Payloads only this snapshot held are reclaimed |
| `SnapshotRestore` | The restore result (`KeysRestored`, `BytesRestored`, `NotFound`, `Skipped`, `ExpiredSkipped`, `Failed`, `Succeeded`, `Warnings`, ...), as `POST .../restore` answers it. Name what to restore with `Keys` or `KeysBase64` (together at most 1000), `Prefix`, or `All: true`; `TargetContainer` (created when missing) restores into another container. Check `Succeeded` (true when `Failed` is 0) |
| `SnapshotSpace` | `{ ContainerName, LiveBytes, SnapshotExclusiveBytes, SharedBytes, SnapshotCount }` |
| `SnapshotScheduleList` | One page of the container's schedules by name |
| `SnapshotScheduleRead` | The schedule named by the envelope's `Key` (its name or `sch_` id) |
| `CloneCreate` | The clone record: `StatusCode` `202` while it copies (`State` `Copying`), or with `Body.Wait: true` `201` once it is `Ready` (a copy that fails is `409 CloneFailed` with the record in `Error.Context`). With the envelope's `Snapshot` it copies that snapshot; without one, the container as it is now, through an implicit snapshot that is deleted afterwards unless `KeepSnapshot` |
| `CloneRead` | The clone record of a container made by a clone (`State`, progress, `Error`); `404 NotFound` for a container that is not a clone |
| `ContainerLineage` | `{ ContainerName, ClonedFrom, Clones }` |

```json
{
  "RequestId": "s3",
  "Type": "Response",
  "Success": true,
  "StatusCode": 200,
  "Result": {
    "Key": "2026/a.txt",
    "SnapshotId": "snp_mz1m2b3c_Hq7Wn4KxR2d",
    "SizeBytes": 5,
    "Sha256": "2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824",
    "ContentType": "text/plain",
    "ExpiresUtc": null,
    "ValueType": "String",
    "Version": 3,
    "VersionId": "null"
  },
  "DataBase64": "aGVsbG8="
}
```

The snapshot record and the object records are the ones the REST routes return. A missing `Snapshot` is
`400 BadRequest`; an unknown snapshot `404 SnapshotNotFound`; a snapshot that is not ready
`409 SnapshotNotReady`; a key the snapshot does not hold `404 NotFound`; a `VersionId` that names a delete marker
`405 MethodNotAllowed`; a clone into a container that exists `409 Conflict`. Error messages are the REST ones without
the REST route some of them end with. Snapshots work in Memory mode too; they are lost when the node restarts.

---

## Versioning

The versioning operations are the WebSocket form of the REST [versioning](REST_API.md#versioning)
routes, with the same JSON in `Result`. A container is `Unversioned`, `Enabled` (every overwrite and
delete keeps the previous version; a delete leaves a delete marker), or `Suspended`; once versioned it
can never return to `Unversioned`. The model is described in [`VERSIONING.md`](VERSIONING.md).

```json
{ "RequestId": "v1", "Operation": "ContainerVersioningUpdate", "Container": "documents", "Body": { "State": "Enabled" } }
{ "RequestId": "v2", "Operation": "ObjectVersionList", "Container": "documents", "Key": "report.txt" }
{ "RequestId": "v3", "Operation": "ObjectRead", "Container": "documents", "Key": "report.txt", "VersionId": "0mj2b6z5k0a1b2c3d4e5f6g7h8i9j0k1" }
{ "RequestId": "v4", "Operation": "ObjectVersionRestore", "Container": "documents", "Key": "report.txt", "VersionId": "0mj2b6z5k0a1b2c3d4e5f6g7h8i9j0k1" }
```

| Operation | Result |
|---|---|
| `ContainerVersioningRead` | `{ "State": "Unversioned" \| "Enabled" \| "Suspended" }` |
| `ContainerVersioningUpdate` | `Body.State` is `Enabled` or `Suspended`; the result is the state now in effect. `Unversioned` after versioning is `400 InvalidVersioningTransition` |
| `ContainerRetentionRead` | `{ NoncurrentVersionExpirationDays, NewerNoncurrentVersions, ExpiredObjectDeleteMarkerCleanup }` |
| `ContainerRetentionUpdate` | Replaces all three from `Body` (a null or absent number clears it) and returns the stored values; `NoncurrentVersionExpirationDays` 1 to 36500, `NewerNoncurrentVersions` 1 to 100, otherwise `400` |
| `ObjectVersionList` | One version page: `Prefix`, `Delimiter`, `KeyMarker`, `VersionIdMarker`, `NextKeyMarker`, `NextVersionIdMarker`, `MaxResults`, `IsTruncated`, `CommonPrefixes`, `Versions` (each with `Key`, `VersionId`, `IsLatest`, `IsDeleteMarker`, `SizeBytes`, `Etag`, `Sha256`, `ContentType`, `ValueType`, `VersionSequence`, `CreatedUtc`, `NoncurrentSinceUtc`, and `ExpiresUtc` when set). With the envelope's `Key` (or `KeyBase64`), only that key's versions. Page with `KeyMarker` and `VersionIdMarker` set to the previous page's `NextKeyMarker` and `NextVersionIdMarker` |
| `ObjectVersionRestore` | Copies version `VersionId` of `Key` to a new current version: `{ Key, SourceVersionId, VersionId }` with `StatusCode` `200`. `VersionId` is required (`400` without it) |

With `VersionId`, `ObjectRead` returns that version (its `Result` carries `VersionId`; a structured version
returns `ValueType` and its envelope in `Value`, exactly as the current value does), and
`ObjectReadMetadata` that version's metadata (a delete marker's too, with `IsDeleteMarker: true`).
`ObjectUpdateMetadata` with `VersionId` updates that version: a noncurrent version takes `Labels` and `Tags` only, in
place (an `Object` is `400`), an unknown version is `404 NoSuchVersion`, and a delete marker `405`.
`ObjectDelete` returns the delete result with `StatusCode` `204`: `{ Deleted, VersionId, IsDeleteMarker,
DeleteMarkerCreated, DeleteMarkerVersionId, PromotedVersionId }`. Without `VersionId` in a versioned
container it creates a delete marker (`DeleteMarkerCreated: true`, `VersionId` the marker's); with it, the
version or marker is removed permanently, and removing the latest marker undeletes the key. In an
unversioned container every object is version `null`. Every write result carries `VersionId`.

An unknown `VersionId` is `404 NoSuchVersion`; a delete marker's `VersionId` on `ObjectRead` or
`ObjectVersionRestore` is `405 MethodNotAllowed`; a value that is neither `null` nor a version ID is
`400`.

---

## Memory mode

`Memory`, `MemoryTopKeys`, and `MemoryUpdate` report on and tune a Memory-mode controller. What the fields
mean, and how to size and configure the controller, is in [`MEMORY_MODE.md`](MEMORY_MODE.md#configuration).

| Operation | Memory mode | Durable mode |
|---|---|---|
| `Memory` | The memory report: `MaxMemoryBytes`, `UsedBytes`, `EntryBytes`, `StagedBytes`, `UsedMemoryRssBytes`, `BytesByType`, `KeysByType`, `EvictionPolicy`, `EvictionSampleSize`, `MaxObjectBytes`, `ActiveExpiryIntervalMs`, `ActiveExpirySampleSize`, `LockStripes`, per-container `Containers`, request-history counts, and the eviction, expiry, out-of-memory, and keyspace hit and miss counters | `{ "Applicable": false, "Mode": "Durable", ... }` |
| `MemoryTopKeys` | `{ Applicable, Mode, KeysScanned, Keys }`, the largest keys by accounted bytes, largest first; each key has `Container`, `Key`, `ValueType`, `AccountedBytes`, `MemberCount`, `ExpiresUtc`, `IdleSeconds` | `Applicable: false`, empty `Keys` |
| `MemoryUpdate` | Applies the changes live, saves them to the settings file, and returns the memory report | `409 NotSupportedInMode` |

`MemoryTopKeys` takes `Count` (1 to 1000, default 20), `Container` (or the envelope's `Container`),
and `ValueType`. `MemoryUpdate` takes any of `MaxMemoryBytes` (`0` for 75% of available memory, or 16
MiB to 1 TiB), `EvictionPolicy` (one of Redis's eight names, such as `allkeys-lru`),
`EvictionSampleSize`, `ActiveExpiryIntervalMs`, and `ActiveExpirySampleSize`:

```json
{ "RequestId": "m1", "Operation": "MemoryUpdate", "Body": { "MaxMemoryBytes": 1073741824, "EvictionPolicy": "allkeys-lru" } }
```

`Health` reports the controller's `Mode` (`Durable` or `Memory`), and `AdminStats` carries `Mode`,
`KeysByType`, the `Memory` section in Memory mode, and the `Snapshots` and `Backups` sections.

---

## Analytics

One operation, `Analytics`, serves every analytics read. The body names the `View` and carries the
REST query parameters as PascalCase fields with the same values; the `Result` is the body the REST
route returns. What the data means is in [`ANALYTICS.md`](ANALYTICS.md).

| `View` | REST route | View-specific fields |
|---|---|---|
| `Series` | `GET /v1.0/admin/analytics/series` | `Metric` (`requests`, `errors`, `latency`, `throughput`) |
| `Breakdown` | `.../breakdown` | `GroupBy`, `OrderBy`, `Limit` |
| `Histogram` | `.../histogram` | `Measure` (`ttfb`, `total`, `requestBytes`, `responseBytes`) |
| `Gauges` | `.../gauges` | `Metric` (comma-separated gauge names) |
| `Live` | `.../live` | `MaxUploads`, `Containers` |
| `SlowRequests` | `.../slow-requests` | `Limit` |
| `TopKeys` | `.../top-keys` | `Container`, `Limit` |
| `Catalog` | `.../catalog` | `Containers` |

The common fields are `Range`, `FromUtc`, `ToUtc`, `BucketMinutes`, `Protocol`, `Operation`,
`Container`, `Containers`, `Node`, `StatusClass`, `ExcludeStatus`, `GroupBy`, `Top`, `Latency`, and
`ExcludeBlocking`. `Containers` (up to 1000 names; more is a `400`) restricts the view to those
containers; names that match no container are skipped, so a list of unknown names answers an empty view.
Some groupings and filters cannot be combined with it, as described in
[`ANALYTICS.md`](ANALYTICS.md#restricting-to-a-set-of-containers).

```json
{ "RequestId": "a1", "Operation": "Analytics",
  "Body": { "View": "Series", "Metric": "latency", "Range": "day", "Latency": "ttfb", "GroupBy": "protocol" } }
```

Field names match case-insensitively. Values are read as the query string reads them: a number or
boolean may be sent as JSON or as a string, and a multi-valued filter (`Protocol`, `Operation`,
`Container`, `Containers`, `Node`, `StatusClass`, `ExcludeStatus`) as a comma-joined string or an array. Fields the
view does not use are ignored. Invalid parameters fail as on REST, with `400 BadRequest` naming the
field (an unknown `View` names the eight views). Clearing analytics (`DELETE /v1.0/admin/analytics?confirm=true`)
is REST only. `Analytics` requests are not themselves recorded in analytics.

---

## Storage administration

The operations from `AdminCluster` to `RebalanceMoveList` are the WebSocket form of the REST [storage](REST_API.md#storage) routes, with
the same JSON in `Body` and `Result`. The ID of a storage node, volume, policy, job, or plan travels in `Key`; without it the answer is
`400`. The container of `ContainerProtectionRead` and `ContainerProtectionUpdate` travels in the envelope's `Container`.

```json
{ "RequestId": "s1", "Operation": "StorageHealth" }
{ "RequestId": "s2", "Operation": "StorageNodeDrain", "Key": "stn_mz1k4c2a_Qh7Tn2LxV9d" }
{ "RequestId": "s3", "Operation": "StorageJobRead", "Key": "job_mz1k9x0b_R4tYw8NcJ2s" }
{ "RequestId": "s4", "Operation": "StorageJobList", "Body": { "State": "Running", "MaxResults": 100 } }
{ "RequestId": "s5", "Operation": "ContainerProtectionUpdate", "Container": "reports", "Body": { "PolicyId": "pol_mz1kb03e_Jx6Vd9MqC1s", "Reprotect": true } }
```

`StatusCode` is the one REST gives: `201` for `ProtectionPolicyCreate`, `202` for work that goes on after the answer
(`OrphanShardPurge`, `StorageNodeDrain`, `StorageVolumeDrain`, `StorageJobRetry`, `RebalancePlanCreate`, `RebalancePlanExecute`,
`RebalancePlanResume`, `RebalancePlanRetry`), and `204` for `ProtectionPolicyDelete`, whose `Result` is `{ "Deleted": true }`.

The lists return one page. Repeat the request with the `ContinuationToken` of the answer until `EndOfResults` is true; with a `Key`
ordering or `FullestFirst` there is no token, so use `Skip`. [Listing and paging](REST_API.md#listing-and-paging) has the filters.

A Memory-mode controller answers the reads and refuses every change with `409 NotSupportedInMode`.

---

## Jobs

The operations from `JobList` to `LivenessList` are the WebSocket form of the REST [jobs](REST_API.md#jobs) routes, with the same JSON in
`Body` and `Result`. They cover background jobs of every kind: `Rename` (the stored-key rewrite after a folder rename), `DeferredDelete`,
`ExpirySweep`, and the storage kinds, which keep their own `StorageJob...` operations too. A job's ID travels in `Key`, and a schedule's
`jsc_` identifier or its name (`expiry-sweep`); without it the answer is `400`. They are for system administrators, and work in Durable
and Memory mode.

| Operation | Key | Body | Result |
|---|---|---|---|
| `JobList` | | job query, optional: `Kind`, `State`, `Container` (name), `TenantId`, `ParentJobId`, `ScheduleId`, and the paging fields `MaxResults`, `Skip`, `ContinuationToken`, `Ordering`, `CreatedAfterUtc`, `CreatedBeforeUtc` | A page of jobs, newest first |
| `JobRead` | job id | | The job |
| `JobCancel` | job id | | The job |
| `JobRetry` | job id | | The job, `Queued` again; `StatusCode` `202` |
| `JobSummary` | | | Open jobs by kind, `Pending`, `Failed`, and `LagSeconds` |
| `JobKindList` | | | The registry of kinds, an array |
| `JobScheduleList` | | | Every schedule, an array |
| `JobScheduleRead` | schedule id or name | | The schedule |
| `JobScheduleUpdate` | schedule id or name | `{ Enabled, IntervalSeconds, Cron, Reset }` | The schedule afterwards |
| `JobScheduleRun` | schedule id or name | | The job the schedule enqueued; `StatusCode` `202` |
| `LivenessList` | | | This controller's hosted loops that are not jobs, an array |

```json
{ "RequestId": "j1", "Operation": "JobList", "Body": { "Kind": "Rename", "State": "Failed" } }
{ "RequestId": "j2", "Operation": "JobRetry", "Key": "job_mxw2b7q1_Hc0uT4mZp2s" }
{ "RequestId": "j3", "Operation": "JobSummary" }
{ "RequestId": "j4", "Operation": "JobScheduleUpdate", "Key": "expiry-sweep", "Body": { "Cron": "30 2 * * *" } }
{ "RequestId": "j5", "Operation": "JobScheduleRun", "Key": "expiry-sweep" }
```

`JobList` returns one page. Repeat the request with the `ContinuationToken` of the answer until `EndOfResults` is true. A member the
query does not have, a `Key` ordering, and a malformed filter are `400`.

`JobScheduleUpdate` takes at least one field. `IntervalSeconds` is 1 to 2592000 and replaces a cron expression; `Cron` is a five-field
expression in UTC and replaces an interval; the two together are `400`, as are an interval out of range and a cron expression that does
not parse. `Reset: true` alone returns the schedule to the defaults its settings give.

An unknown job or schedule is `404 NotFound`. `JobCancel` on a kind that cannot be cancelled (`Rename`, `DeferredDelete`, `Repair`) or on
a job that is already `Completed` or `Cancelled` is `409 Conflict`, and so is `JobRetry` on a job that is not `Failed`. A storage job
follows the [storage job](REST_API.md#storage-jobs) rules. [Jobs](REST_API.md#jobs) describes the fields.

## Filesystem

The operations from `FileResolve` to `FileCommit` are the WebSocket form of the [filesystem API](FILESYSTEM_API.md), with
the REST body in `Result`. The envelope's `Container` names the container; `ObjectId` (a number, or `"root"`), names, and
the other fields go in `Body`. Bytes travel as base64: a `FileDataWrite` carries them in the request envelope's
`DataBase64`, and a `FileDataRead` answers them in the response's `DataBase64` beside `Result.Eof`. A read answers at
most three quarters of `Websocket.MaxMessageBytes`, so its base64 fits in one message.

```json
{ "RequestId": "f1", "Operation": "FileEntryCreate", "Container": "shop", "Body": { "ObjectId": "root", "Path": "reports/2026", "Kind": "Directory", "CreateParents": true } }
{ "RequestId": "f2", "Operation": "FileDataWrite", "Container": "shop", "Body": { "ObjectId": 4182, "Offset": 0, "Stable": false }, "DataBase64": "aWQsc2t1LHF0eQo=" }
{ "RequestId": "f3", "Operation": "FileCommit", "Container": "shop", "Body": { "ObjectId": 4182 } }
{ "RequestId": "f4", "Operation": "FileDataRead", "Container": "shop", "Body": { "ObjectId": 4182, "Offset": 0, "Count": 4096 } }
```

`StatusCode` is the one REST gives: `201` for a created entry and a link (`200` for an existing entry when `Exclusive`
is false), `204` for `FileEntryDelete`, whose `Result` is `{ "Deleted": true }`. Errors carry the REST codes, such as
`StaleObject`, `AlreadyExists`, `NotEmpty`, and `RenameCycle`, with their `Context`.

## SMB shares and accounts

The operations from `SmbShareList` to `SmbAccountSetPassword` manage [SMB](SMB.md) shares and accounts, with the REST body
in `Body` and the REST answer in `Result`. `Key` is the share ID or the account name. A share change reaches this
controller's SMB listener at once.

```json
{ "RequestId": "s1", "Operation": "SmbAccountCreate", "Body": { "Name": "alice", "Uid": 1000, "Gid": 1000, "Password": "correct horse battery" } }
{ "RequestId": "s2", "Operation": "SmbShareCreate", "Body": { "Name": "shop", "ContainerName": "shop", "ClientNetworks": ["10.0.4.0/24"], "Accounts": ["alice"] } }
{ "RequestId": "s3", "Operation": "SmbAccountSetPassword", "Key": "alice", "Body": { "Generate": true } }
```

`FileHoldEnumerate` and `FileHoldRelease` list and release what NFS and SMB clients have
[open and locked](REST_API.md#open-files-and-locks). A release answers after up to 10 seconds.

---

## Notifications

A connection can subscribe to changes to objects and have them pushed as they happen. In Durable mode
that includes changes made on every controller in the cluster; a Memory-mode controller is a single node and
delivers its own events only.

### Subscribing

```json
{ "RequestId": "s1", "Operation": "Subscribe",
  "Body": { "Containers": ["sessions"], "KeyPrefix": "user-", "EventTypes": ["Written", "Modified", "Deleted", "Expired"],
            "ValueTypes": ["Hash"] } }
```

| Filter field | Type | Notes |
|---|---|---|
| `Containers` | array | Container names to watch. Omit for all containers |
| `KeyPrefix` | string | Only keys starting with this. Omit for all keys |
| `EventTypes` | array | Any of the event types below. Omit for all |
| `ValueTypes` | array | Only events for keys of these data types (`String`, `Hash`, `List`, `Set`, `SortedSet`, `Stream`, `Json`, `BloomFilter`, `CuckooFilter`, `CountMinSketch`, `TopK`, `TDigest`, `TimeSeries`, `VectorSet`). Omit for all. An unknown name fails with `400` |

The reply (`StatusCode` `201`) carries the subscription:

```json
{ "Type": "Response", "RequestId": "s1", "Success": true, "StatusCode": 201,
  "Result": { "SubscriptionId": "sub_mxap...", "Filter": { "Containers": ["sessions"], "KeyPrefix": "user-",
              "EventTypes": ["Written", "Modified", "Deleted", "Expired"], "ValueTypes": ["Hash"] }, "ClusterWide": true } }
```

A connection may hold several subscriptions (32 by default, `Notifications.MaxSubscriptionsPerConnection`),
each with its own filter. `Subscribe` fails with `400` when the controller has notifications disabled. The
reply always arrives before the first notification for that subscription. `ClusterWide` is `false` in
Memory mode, which forces `Notifications.ClusterFanout` off.

### Notification messages

Matching events arrive as messages with `Type` `Notification` and no `RequestId`:

```json
{
  "Type": "Notification",
  "SubscriptionId": "sub_mxap...",
  "Event": {
    "EventId": "evt_mxap...",
    "EventType": "Modified",
    "ContainerId": "ctr_...",
    "ContainerName": "sessions",
    "Key": "user-42",
    "ExtentId": "ext_...",
    "ObjectId": 4811,
    "SizeBytes": 812,
    "ValueType": "Hash",
    "Command": "hset",
    "Version": 8,
    "Created": false,
    "ExpiresUtc": "2026-12-05T18:44:16.800Z",
    "NodeId": "nod_...",
    "TimestampUtc": "2026-12-05T17:44:16.802Z"
  }
}
```

| `EventType` | Raised when |
|---|---|
| `Written` | A string is created or replaced on any protocol (including multipart completion and a commit of bytes written in place through the file data path: a partial write, a truncation, or a new folder), or a structured value is written whole (an envelope write, `RESTORE`). A new hard link raises `Written` for its new name with `Created` true. `Created` says whether the key is new, and `Command` is null unless the writer names the change |
| `Modified` | A structured value changes in place (`HSET`, `RPUSH`, `ZADD`, `JSON.SET`, `TS.ADD`, ...). `Command` names the change as Redis names it in keyspace notifications |
| `MetadataUpdated` | Labels, tags, or the metadata object change, or file attributes change (mode, owner, times; `Command` `setattr`) |
| `Deleted` | A key is deleted, including by container deletion, `FLUSHDB`, `FLUSHALL`, a command that empties a value, Memory-mode eviction (`Reason` `Evicted`), and the removal of one name of a hard-linked file (the object stays under its other names) |
| `ExpiryChanged` | An expiry is set, changed, or cleared after the write (`ExpiresUtc` is the new value, absent when cleared). Not raised when a condition was not met |
| `Expired` | An expired key was removed. The key became invisible at its expiry time; this event reports its removal |
| `BackupCreated`, `BackupDeleted`, `BackupRestored` | A backup was taken, deleted, or restored. `BackupId` and `Key` are the backup id, `ContainerName` the container (empty for a backup of all containers), and `SizeBytes` the bytes captured or restored. Each restored object also raises `Written` |
| `SnapshotCreated`, `SnapshotDeleted`, `SnapshotRolledBack` | A [container snapshot](SNAPSHOTS.md) became ready, was deleted, or was rolled back to. `SnapshotId` and `Key` are the snapshot's identifier (`snp_...`; `Key` repeats it so older clients that read `Key` still see it), `Reason` its name, `ContainerName` the container, and `SizeBytes` the snapshot's `TotalBytes` on `SnapshotCreated`. Each key a rollback changes also raises `Written` or `Deleted` |
| `CloneCreated`, `CloneReady`, `CloneFailed` | A clone was created, finished copying, or ended `Failed` (objects that could not be copied, or its node stopped; read `GET /v1.0/containers/{clone}/clone` for the error, then delete the clone). `ContainerName` is the clone, `SnapshotId` and `Key` the identifier of the snapshot it copies, `Reason` that snapshot's name, and `SizeBytes` the bytes copied on `CloneReady` and `CloneFailed`. A client waiting for `CloneReady` should also watch for `CloneFailed` |
| `Renamed` | A name moved to another path in its container: a file, link, or structured value, or a folder with everything under it. `Key` is the new key and `PreviousKey` the old one; a folder's keys end in `/`. A folder rename raises one event for the folder, not one per name under it. A rename that replaced an existing target also raises `Deleted` for the target |

| Field | Notes |
|---|---|
| `ValueType` | The key's data type after the change (before it, for `Deleted` and `Expired`) |
| `Command` | The keyspace event name of the change (for example `hset`, `lpush`, `json.set`), or null |
| `Reason` | Why the key changed or went away when it was not the caller's own operation: `Evicted` for a Memory-mode eviction; `overwritten` or `type_changed` on a `RESTORE` over an existing key; `FolderKept` on the `Written` event of a key `path/` given to a folder that existed only through its files, because a file protocol removed its last file or changed its attributes. On snapshot and clone events, the snapshot's name |
| `Version` | The key's version after the change, when known |
| `Created` | `true` on the first event of a new key |
| `Key` | The key's current name. A change made by object ID (a write or truncation through the file data path, an attribute change) under a folder that was just renamed names the object by its new path, even while the folder's rename job is still rewriting stored keys |
| `PreviousKey`, `PreviousKeyBase64` | Set on `Renamed` only: the key before the rename. For a key that is not valid UTF-8, `PreviousKey` is null and `PreviousKeyBase64` holds its bytes |
| `ObjectId` | The object's ID, the one the filesystem API uses. It stays the same when the object is renamed. Absent when it is not known (after a restore, for example) |
| `BackupId` | Set on backup events only |
| `SnapshotId` | Set on snapshot and clone events only: the snapshot's identifier (the C#, JavaScript, and Python SDKs expose it as `SnapshotId` / `snapshotId` / `snapshot_id`, and an event type an SDK does not know parses as unknown instead of being dropped) |
| `NodeId` | The controller that made the change |

Every committed change raises an event whichever protocol made it (REST, S3, WebSockets, MCP, RESP, or the file
data path), with the full key. Two kinds of work change nothing a reader sees and raise none: compaction of a file's
pieces (the bytes, ETag, and version stay the same) and bytes buffered by a file write that is not yet committed.

For a key that is not valid UTF-8, `Key` is null and `KeyBase64` holds the key bytes; an event for
the empty key has `"Key": ""`. The `KeyPrefix` filter is text and matches the key's UTF-8 bytes.

`ExtentId`, `SizeBytes`, and `ExpiresUtc` are present when they apply. For a structured value,
`SizeBytes` is the member byte total, not the size of its JSON envelope.

### Delivery guarantees

- **At most once, no replay.** Events are not persisted. A connection only sees events that happen
  while it is subscribed, and nothing is redelivered after a reconnect. Treat notifications as a
  signal to look, not as a log; on (re)connect, list what you care about and then rely on events.
- **Ordering** is preserved per subscription for events from one controller. Events from different controllers
  may interleave in either order.
- **Bounded queue.** Each subscription buffers up to `Notifications.SubscriberQueueSize` (1000)
  events. A client that reads too slowly loses events beyond that instead of growing server memory,
  and is told so:

  ```json
  { "Type": "Overflow", "SubscriptionId": "sub_mxap...", "DroppedEvents": 37 }
  ```

  After an `Overflow`, resynchronize (re-list) before trusting your view again.
- **Cluster-wide in Durable mode.** Controllers share events through PostgreSQL `LISTEN`/`NOTIFY`, so a
  subscriber on any controller sees changes made on every controller (`ClusterWide` in the reply). If a controller loses
  its database listener connection it reconnects automatically; events published elsewhere while it
  was disconnected are not delivered to its subscribers.

These are PepperX object events. Redis keyspace notifications (`__keyspace@<db>__` channels) are a
separate mechanism, available over RESP pub/sub; see [`RESP_API.md`](RESP_API.md).

### Unsubscribing

```json
{ "RequestId": "u1", "Operation": "Unsubscribe", "Body": { "SubscriptionId": "sub_mxap..." } }
```

Returns `{ "Unsubscribed": 1 }`, or `404` for an unknown id. Without a `SubscriptionId` it ends every
subscription on the connection. Closing the connection ends them all as well.

---

## Binary payloads

String payloads are base64-encoded in both directions, because the envelope is JSON and JSON has no
binary type. That costs about a third in transfer size and requires the whole payload in memory on
both ends.

For large objects use REST, which streams the body with no encoding overhead. `Websocket.MaxMessageBytes`
(128 MiB by default) caps a single message and is the practical ceiling here. Structured values that
are too large for one message can be read a page at a time with `Offset` and `Count`.

---

## Examples

### Browser / Node

```javascript
const socket = new WebSocket('ws://127.0.0.1:8002/');
const pending = new Map();
let nextId = 0;

socket.addEventListener('message', (event) => {
  const response = JSON.parse(event.data);
  const resolver = pending.get(response.RequestId);
  if (!resolver) return;
  pending.delete(response.RequestId);
  if (response.Success) resolver.resolve(response);
  else resolver.reject(new Error(response.Error?.Message ?? 'Request failed'));
});

function send(request) {
  const RequestId = `req-${++nextId}`;
  return new Promise((resolve, reject) => {
    pending.set(RequestId, { resolve, reject });
    socket.send(JSON.stringify({ RequestId, ...request }));
  });
}

await send({ Operation: 'ContainerCreate', Body: { Name: 'telemetry' } });

await send({
  Operation: 'ObjectWrite',
  Container: 'telemetry',
  Key: 'metrics/cpu.json',
  Body: {
    ContentType: 'application/json',
    DataBase64: btoa('{"cpu":0.42}'),
    Labels: ['metric', 'cpu'],
  },
});

const read = await send({ Operation: 'ObjectRead', Container: 'telemetry', Key: 'metrics/cpu.json' });
console.log(atob(read.DataBase64));

// A data-type command and a structured read
await send({ Operation: 'Command', Container: 'telemetry', Key: 'hosts', Body: { Command: 'SADD', Arguments: ['web-1', 'web-2'] } });
const hosts = await send({ Operation: 'ObjectRead', Container: 'telemetry', Key: 'hosts' });
console.log(hosts.Result.Value.Value); // ["web-1", "web-2"]
```

### Python

```python
import asyncio
from pepperx import AsyncPepperXWebsocketClient

async def main():
    async with AsyncPepperXWebsocketClient("ws://127.0.0.1:8002/") as client:
        await client.create_container("telemetry")
        await client.write_object("telemetry", "metrics/cpu.json", b'{"cpu":0.42}',
                                  labels=["metric", "cpu"])
        print(await client.read_object("telemetry", "metrics/cpu.json"))

asyncio.run(main())
```

The SDKs handle envelopes and correlation for you; see [`sdk/README.md`](../sdk/README.md).

---

## Errors

A failed operation returns a response envelope, not a closed connection:

```json
{
  "RequestId": "req-7",
  "Type": "Response",
  "Success": false,
  "StatusCode": 404,
  "Error": {
    "Error": "NotFound",
    "Message": "Object not found.",
    "StatusCode": 404
  }
}
```

`Error.Error` uses the same vocabulary as REST; see [errors](REST_API.md#errors). Beyond the familiar
`BadRequest`, `NotFound`, and `Conflict`, these are the ones a WebSocket client is most likely to meet:

| `Error` | `StatusCode` | When |
|---|---|---|
| `CommandError` | 400 | A command returned a Redis error (the message is the Redis text, for example `WRONGTYPE Operation against a key holding the wrong kind of value`), or a transaction was cancelled with `EXECABORT` |
| `CommandNotAllowed` | 400 | `Command` or `Transaction` named a blocking, pub/sub, connection, server, or transaction-control command, or a script that the controller does not allow, or reached a key in another database |
| `InvalidValueEnvelope` | 400 | A structured write's envelope is malformed; the message names the problem and its JSON path |
| `TooLarge` | 413 | A payload over the object size limit, an envelope larger than `Storage.MaxStructuredWriteBytes`, or user metadata over `Storage.MaxUserMetadataBytes` |
| `StorageUnavailable` | 503 | Too few storage nodes could be reached to read the data, or to write it safely. Try again |
| `PolicyUnsatisfiable` | 409 | A protection policy needs more failure domains than there are |
| `DataLossConfirmationRequired` | 409 | `StorageNodeRetire` or `StorageVolumeRetire` without `ConfirmDataLoss` while shards are not rebuilt, or `OrphanShardPurge` without `Confirm` |
| `InsufficientStorage` | 507 | No volume has room for the write; or, in Memory mode, it would exceed `Storage.Memory.MaxMemoryBytes` and nothing can be evicted |
| `NotSupportedInMode` | 409 | A backup operation or a storage change on a Memory-mode controller, or `MemoryUpdate` on a Durable controller |
| `InvalidVersioningTransition` | 400 | `ContainerVersioningUpdate` asked a versioned container to return to `Unversioned` |
| `NoSuchVersion` | 404 | The key has no version with the `VersionId` given |
| `MethodNotAllowed` | 405 | `VersionId` names a delete marker, which has no content |
| `InvalidKey` | 400 | The key cannot be a file path; the message says why, and `Error.Context` has `Key`, `Reason`, and `Part`. See [File-path errors](REST_API.md#file-path-errors) |
| `NameCaseConflict` | 409 | A case-insensitive container already holds a name that differs only in case |

An object operation on the empty key, key sources that name different keys, and invalid `KeyBase64` are
`400 BadRequest`.

Malformed JSON, or an envelope the server cannot parse, also produces an error response (`400`
`BadRequest`) instead of a disconnect. An unknown `Operation` gets `400` with the message
`Unsupported operation '<name>'.` and the request's own `RequestId`, so a client waiting on that id
learns at once. A body of the wrong shape (an unknown enum name, a string where a number belongs) is
`400` too. The connection stays usable; only that request failed.

---

## Through Warden

PepperX.Warden ([`WARDEN.md`](WARDEN.md)) serves this protocol on its WebSocket data port, in front of the PepperX
controllers, for many tenants at once. The envelopes, operations, and notifications are the ones in this file. What
changes:

**The upgrade is authenticated.** Send a session token (`Authorization: Bearer ...` or `x-token`, from
`POST /v1.0/token` on the REST data port), a credential's `x-access-key` with `x-secret-key`, or a signed upgrade
(`x-signature`, `x-date`, `x-nonce`, `x-content-sha256`; the C# SDK signs it for you). Browsers, which cannot set
headers on a WebSocket, send the session token as `?access_token=...`; Warden removes it before the controller and
records it as `access_token=REDACTED` in audit and history. Sending `access_token` and credential headers together
is `400`. A system administrator sends `x-tenant-guid` too (or gets `400 TenantRequired` while
`security.requireTenantHeaderForAdmins` is on, the default), for example `default`, the tenant Warden creates on
first run with an `example` container holding `hello.txt`; `x-tenant-guid` may accompany `access_token`. An upgrade that fails is
refused with the HTTP status of the failure (`401`, `400`, `429`) and never reaches a controller; a plain HTTP request on
the port is `426`. `dataPlane.websocketProtocol.allowQueryToken: false` turns `access_token` off.

**Container names are your tenant's own.** Tenant A's `images` and tenant B's `images` are different containers;
neither tenant can name, list, search, subscribe to, or see the events of the other's. Names are rewritten in both
directions: in `Container`, in bodies (`Containers` filters, backups, analytics), in results, in error messages,
and in every notification's `ContainerName`. `RequestId` values are your own; Warden numbers what it sends to the
controller and gives your ID back on the response.

**Every message is authorized.** Each operation needs a permission (the same operation scope map as REST):
`ObjectRead` needs `Object:Read` on the container, `ObjectWrite` needs `Object:Update`, `ContainerCreate` needs
`Container:Create` on the tenant, and so on. `Command` and `Transaction` are classified from the body, command by
command, with PepperX's command catalog; a command Warden does not know is refused. Lua scripts and functions need
Warden's `scripting.enabled` and the controller's `Resp.Scripting.AllowOnCommandInterface`
([WARDEN.md](WARDEN.md#scripts-over-rest-and-websockets)). An operation Warden has no row
for (anything not in the [Operations](#operations) table) is refused with `403`. A denial is an error envelope
with your `RequestId` and `StatusCode` `403`, and an audit record; the connection stays open. A container your
tenant does not have is `404`.

**Lists and searches are filtered.** `ContainerList` and `ContainerEnumerate` are answered by Warden from its own
records and show only the containers you can read; `Names` narrows them further, and a name you cannot read or that
does not exist is left out. `ObjectEnumerate` cannot widen itself with `Containers` or
`Names` in its body. `SearchEnumerate` searches only the containers you can read. `ContainerCreate` and
`ContainerDelete` go through Warden's container namespace. A `Command` or `Transaction` that writes to a container
that does not exist creates it, as on PepperX; `ObjectWrite` to a container that does not exist is `404`.

**Subscriptions are confined to what you can read.** `Subscribe` needs `Channel:Read` on the tenant. Containers you
name must exist (`404`) and be readable (`403`). With no `Containers`, the subscription covers the containers you
can read **when you subscribe** (`403` when you can read none): a snapshot, so a container created later is not included; subscribe again to pick
it up. Events for any other container are dropped, and when your permissions change Warden narrows every open
subscription to the containers you can still read. `Overflow` messages pass through for your own subscriptions.

**System administrators only.** `AdminStats`, `AdminNodes`, `Memory`, `MemoryTopKeys`, `MemoryUpdate`,
the [storage operations](#storage-administration) (but not `ContainerProtectionRead`), the [job operations](#jobs), and the controller-wide
analytics views (`gauges`, `live`, `catalog`) are for Warden's system administrators; their results are
controller-wide and show backend names. The per-container analytics views (`Series`, `Breakdown`, `Histogram`,
`SlowRequests`, `TopKeys`) are open to tenants with `Analytics:Read`, and `Container` and `Containers` are narrowed
to the containers you may read analytics for: naming only containers you cannot read is `403`, and with none named
and none readable (a tenant with no containers yet) a caller with the tenant's `Analytics:Read` gets the controller's
empty answer, not `403`. Because Warden always sends the controller a container filter, the per-container limits of
[`Containers`](ANALYTICS.md#restricting-to-a-set-of-containers) apply: `Breakdown` needs `GroupBy` of `protocol`,
`container`, or `node` (its default, `operation`, is a `400`). An unknown `View` is `403` here, not `400`.
`BackupList` takes `Container` and `Containers` and shows only backups of containers you can read backups for;
the other backup operations follow REST's rules. The snapshot and clone operations follow the rules of their REST
routes ([WARDEN.md](WARDEN.md#snapshots-and-clones)): `CloneCreate` creates the new container in your tenant, and
`SnapshotRestore` creates a `TargetContainer` that does not exist there.

**Long-lived connections are rechecked.** When an authorization version moves (a session revoked, a credential,
user, role, or tenant changed) and every `dataPlane.websocketProtocol.recheckIntervalSeconds` (30 by default),
Warden checks each connection's credentials again. A connection whose session expired or was revoked, or whose
credential, user, or tenant was deactivated, is closed with **4401**. With
`dataPlane.websocketProtocol.closeAfterDenials` set above zero, the connection is closed with **4403** at that many
denials. A connection Warden cannot attach its authentication to is closed with **1008**. When a controller is drained,
or a Warden replica stops, the WebSockets still open at the drain deadline (`shutdown.drainTimeoutMs`) are closed
with **1001** (going away); reconnect, and Warden sends the new connection to another controller.

**Limits.** A message is at most `dataPlane.websocketProtocol.maxMessageBytes` (128 MiB by default and at most,
matching PepperX's own `Websocket.MaxMessageBytes`; larger frames close the connection with `1009`). A message
Warden is reassembling counts against `dataPlane.hookBufferBudgetBytes` (1 GiB); when that budget is spent the
connection closes with `1013` (try again later). At most `dataPlane.websocketProtocol.maxPendingRequests` requests
(10000) may be in flight on one connection; more are answered `429`. An envelope that repeats a field in two
spellings (`Container` and `container`) is `400`, as is a message that is not one JSON object; a message whose
`RequestId` cannot be read is answered with `RequestId` `null`.

**Errors** keep this protocol's shape (`Success`, `StatusCode`, `Error`) whether Warden or the controller raised them.

---

## See also

- [`REST_API.md`](REST_API.md): the complete surface
- [`DATA_TYPES.md`](DATA_TYPES.md): envelopes, the command interface, and reply mapping
- [`BACKUPS.md`](BACKUPS.md) · [`MEMORY_MODE.md`](MEMORY_MODE.md) · [`SEARCH.md`](SEARCH.md)
- [`S3_API.md`](S3_API.md) · [`RESP_API.md`](RESP_API.md) · [`MCP_API.md`](MCP_API.md)
- [`sdk/README.md`](../sdk/README.md): clients that implement this protocol
