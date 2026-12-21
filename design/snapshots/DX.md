# Snapshots and clones: DX design review (SN19)

Reviewer: a DX agent that did not design or build this API (SN19.1). Reviewed at `feature/v0.6.0` 65174cb2. This pass
came after the build, so it covers the surface as built, not a proposal.

How it was done: every route, tool, setting and message was read from source: `SnapshotRoutes.cs`,
`SnapshotService.cs`, the request and model classes, the WebSocket, MCP, RESP and S3 handlers, `SnapshotSettings.cs`,
`SettingsManager.cs`, `UpdateSettingsRequest.cs`, the three SDKs, the fixture, Postman and the docs. The three
tasks in [Tasks in each SDK](#tasks-in-each-sdk) were written against the real SDK signatures and checked:

- C#: a scratch console project that references `sdk/csharp/src/PepperX.Sdk` built with no warnings.
- JavaScript: the TypeScript passes `tsc --noEmit --strict` when it imports `sdk/js/src/index.ts`.
- Python: the code parses, and every client method, request field and import was checked against `pepperx/`
  (`httpx` is not installed here, so it was not imported).

No server was started and no test suite was run. The [findings table](#findings) is at the end.

Contents: [Routes with examples](#routes-with-examples) · [WebSocket](#websocket-operations) · [MCP](#mcp-tools) ·
[RESP and S3](#resp-and-s3) · [Tasks in each SDK](#tasks-in-each-sdk) · [Settings and environment](#settings-and-environment-variables) ·
[Errors](#errors-and-messages) · [Naming review](#naming-review) · [Friction log](#friction-log-sn193) · [Findings](#findings)

---

## Routes with examples

All JSON is PascalCase and all times are UTC with microseconds (`2026-12-20T10:00:00.000000Z`). `{snapshot}` takes a
snapshot's name or its `snp_` identifier. Collections are `EnumerationResult<T>` pages:
`{ Success, StartUtc, EndUtc, MaxResults, ContinuationToken, EndOfResults, TotalRecords, RecordsRemaining, Objects }`.
`maxResults` defaults to 100, and anything over 1000 is read as 1000.

### Take a snapshot: `POST /v1.0/containers/{container}/snapshots` → 201

The call returns only once the snapshot is `Ready`. Every field is optional.

```http
POST /v1.0/containers/orders/snapshots
{ "Name": "before-migration", "Description": "Before the schema migration", "RetentionDays": 7 }
```

```json
{
  "Id": "snp_mz1m2b3c_Hq7Wn4KxR2d",
  "ContainerId": "ctr_mz1m1a1b_Re1Po2Rt3Ss",
  "ContainerName": "orders",
  "Name": "before-migration",
  "Description": "Before the schema migration",
  "State": "Ready",
  "Kind": "Manual",
  "NodeId": "nod_mz1k0a1b_We2Rt3Yu4Io",
  "AsOfUtc": "2026-12-20T10:00:00.000000Z",
  "CompletedUtc": "2026-12-20T10:00:00.120000Z",
  "ExpiresUtc": "2026-12-27T10:00:00.000000Z",
  "ObjectCount": 1520,
  "VersionCount": 0,
  "TotalBytes": 48230400,
  "ExclusiveBytes": null,
  "ExclusiveBytesUtc": null,
  "ScheduleId": null,
  "CaptureStallMs": 3.2,
  "Error": null,
  "CreatedUtc": "2026-12-20T09:59:59.990000Z",
  "LastUpdateUtc": "2026-12-20T10:00:00.120000Z"
}
```

`State` is one of `Capturing`, `Ready`, `Failed`, `Deleting`. `Kind` is one of `Manual`, `Scheduled`, `Implicit`
(taken for a clone of a live container), `Safety` (taken before a rollback). With no `Name`, the name is
`snap-yyyyMMdd-HHmmss-fff`.

### List snapshots

- `GET /v1.0/containers/{container}/snapshots?maxResults=&continuationToken=&skip=&kind=` → 200, newest first.
- `POST /v1.0/containers/{container}/snapshots/enumerate` → 200. The body is a `SnapshotListRequest`:
  `{ "MaxResults": 100, "ContinuationToken": null, "Skip": 0, "Kind": "Manual" }`.
- `GET /v1.0/snapshots?...&container=&containers=a,b` and `POST /v1.0/snapshots/enumerate` list every container's
  snapshots. Their body adds `Container` and `Containers` (at most 1000).

```json
{ "Success": true, "MaxResults": 100, "ContinuationToken": "snp_mz1m2b3c_Hq7Wn4KxR2d", "EndOfResults": false,
  "TotalRecords": 214, "RecordsRemaining": 114, "Objects": [ { "Id": "snp_...", "Name": "nightly-20261220-020000", "...": "..." } ] }
```

The continuation token is the `snp_` id of the last snapshot on the page.

### Read and delete a snapshot

- `GET /v1.0/containers/{container}/snapshots/{snapshot}` → 200 `Snapshot` / 404 `SnapshotNotFound`
- `GET /v1.0/snapshots/{id}` → 200 `Snapshot` / 404 `SnapshotNotFound`
- `DELETE /v1.0/containers/{container}/snapshots/{snapshot}` → 204 / 404 / 409 `CloneInProgress`
- `DELETE /v1.0/snapshots/{id}` → 204 / 404 / 409 `CloneInProgress`

### Browse a snapshot

`GET /v1.0/containers/orders/snapshots/before-migration/objects?prefix=2026/&maxResults=100&includeVersions=false` → 200.
`POST .../objects/enumerate` takes `{ MaxResults, ContinuationToken, Skip, Prefix, IncludeVersions }`.

```json
{
  "Success": true, "MaxResults": 100, "ContinuationToken": "MjAyNi9hLnR4dA", "EndOfResults": false,
  "TotalRecords": 1520, "RecordsRemaining": 1519,
  "Objects": [ {
    "ContainerId": "ctr_mz1m1a1b_Re1Po2Rt3Ss", "ContainerName": "orders", "Key": "2026/a.txt",
    "ExtentId": "ext_...", "FileExtentId": "ext_...", "StorageLocation": "...", "ValueType": "String",
    "SizeBytes": 5, "FileBytes": 5, "Sha256": "2cf2...", "Md5": "5d41...", "Etag": null, "ContentType": "text/plain",
    "HasMetadataObject": false, "Labels": [], "Tags": {}, "CreatedUtc": "2026-12-19T08:00:00.000000Z",
    "ExpiresUtc": null, "Version": 3, "MemberCount": 0, "MemberBytes": 0, "EncodingHint": null, "VersionId": "null",
    "VersionSequence": 911, "State": "Active", "IsDeleteMarker": false, "NoncurrentSinceUtc": null
  } ]
}
```

This record is OpenAPI's `BackupObjectRecord`, which the SDKs call `SnapshotObjectRecord`. It exposes internal
fields: `StorageLocation`, `FileExtentId`, `StorageDriver`, `LiveExtentId`, `FileBytes` (DX-19).

- `GET .../snapshots/{snapshot}/object?key=2026/a.txt[&versionId=][&offset=&count=]` returns the bytes for a
  string, with `ETag`, `Last-Modified`, `x-pepperx-value-type`, `x-pepperx-version`, `x-pepperx-sha256`, and
  `x-pepperx-snapshot: snp_...`. A structured value returns its `application/vnd.pepperx.value+json` envelope.
  `keyBase64` addresses a key that is not UTF-8. Errors: 404 `SnapshotNotFound` or `NotFound` (the key),
  405 for a delete marker, 409 `SnapshotNotReady`.
- `HEAD` on the same path returns the same headers and no body. A missing snapshot or key is 404 with no body.
- `GET .../snapshots/{snapshot}/object/metadata?key=...` returns the record above.

### Roll back: `POST /v1.0/containers/{container}/snapshots/{snapshot}/rollback` → 200 (synchronous)

```http
POST /v1.0/containers/orders/snapshots/before-migration/rollback
{ "PreserveCurrent": true, "SafetySnapshotName": "pre-rollback-20261220" }
```

```json
{ "ContainerName": "orders", "SnapshotId": "snp_mz1m2b3c_Hq7Wn4KxR2d", "SafetySnapshotId": "snp_mz1m2e6f_Sa1Fe2Ty3Zz",
  "SafetySnapshotName": "pre-rollback-20261220", "KeysRestored": 12, "KeysDeleted": 3, "KeysUnchanged": 1505,
  "ExpiredSkipped": 0, "Failed": 0, "Warnings": [], "DurationMs": 84.5 }
```

With no `SafetySnapshotName`, the safety snapshot is named `pre-rollback-yyyyMMdd-HHmmss-fff`. The response is 200
even when `Failed > 0` (DX-06).

### Restore some keys: `POST .../snapshots/{snapshot}/restore` → 200 (synchronous)

```http
POST /v1.0/containers/orders/snapshots/before-migration/restore
{ "Keys": ["2026/a.txt"], "TargetContainer": "orders-restored", "Overwrite": true }
```

```json
{ "SnapshotId": "snp_mz1m2b3c_Hq7Wn4KxR2d", "TargetContainer": "orders-restored", "KeysRestored": 1, "BytesRestored": 5,
  "NotFound": 0, "Skipped": 0, "ExpiredSkipped": 0, "Failed": 0, "Warnings": [], "DurationMs": 6.1 }
```

`Keys` and `KeysBase64` together take at most 1000 keys. `Prefix` is ignored when keys are given. A body with
none of the three restores every object (DX-11).

### Clone

- `POST /v1.0/containers/{container}/snapshots/{snapshot}/clone` copies a snapshot.
- `POST /v1.0/containers/{container}/clone` copies the container as it is now, through an implicit snapshot.

```http
POST /v1.0/containers/orders/clone
{ "Name": "orders-dev", "KeepSnapshot": false, "Wait": false }
```

202 (copying) or, with `Wait: true`, 201 once the copy has ended, whatever its outcome (DX-03):

```json
{ "ContainerId": "ctr_mz1m3a1b_Cl1On2Ee3Rr", "ContainerName": "orders-dev", "SourceContainerId": "ctr_mz1m1a1b_Re1Po2Rt3Ss",
  "SourceContainerName": "orders", "SourceSnapshotId": "snp_mz1m2b3c_Hq7Wn4KxR2d",
  "SourceSnapshotName": "clone-orders-dev-20261220-100000-123", "ImplicitSnapshot": true, "KeepSnapshot": false,
  "State": "Copying", "TotalObjects": 1520, "CopiedObjects": 600, "CopiedBytes": 19000000, "FailedObjects": 0,
  "Error": null, "NodeId": "nod_...", "CreatedUtc": "...", "CompletedUtc": null, "LastUpdateUtc": "...",
  "PercentComplete": 39.47 }
```

- `GET /v1.0/containers/{container}/clone` returns the `CloneRecord`. It is 404 `NotFound` with "Container 'x' was
  not made by a clone." when the container is not a clone.
- `GET /v1.0/containers/{container}/lineage` returns `{ "ContainerName": "orders", "ClonedFrom": null, "Clones": [ CloneRecord, ... ] }`.

### Space: `GET /v1.0/containers/{container}/snapshot-space` → 200

```json
{ "ContainerName": "orders", "LiveBytes": 48230400, "SnapshotExclusiveBytes": 1048576, "SharedBytes": 47000000, "SnapshotCount": 3 }
```

### Schedules

`PUT /v1.0/containers/orders/snapshot-schedules/nightly` → 200, whether it created or replaced the schedule:

```http
PUT /v1.0/containers/orders/snapshot-schedules/nightly
{ "Cron": "0 2 * * *", "KeepDaily": 7, "KeepWeekly": 4, "Enabled": true }
```

```json
{ "Id": "sch_mz1m2c4d_Lp8Vb3NzQ5e", "ContainerId": "ctr_...", "ContainerName": "orders", "Name": "nightly",
  "Cron": "0 2 * * *", "KeepLast": null, "KeepHourly": null, "KeepDaily": 7, "KeepWeekly": 4, "Enabled": true,
  "NextRunUtc": "2026-12-21T02:00:00.000000Z", "LastRunUtc": null, "LastSnapshotId": null, "LastError": null,
  "CreatedUtc": "...", "LastUpdateUtc": "..." }
```

- `GET .../snapshot-schedules?maxResults=&continuationToken=&skip=` and `POST .../snapshot-schedules/enumerate`
  list schedules. The token is the last schedule's name.
- `GET` and `DELETE .../snapshot-schedules/{schedule}` take a name or a `sch_` id. They return 200 and 204, or 404.

A scheduled snapshot is named `{schedule}-yyyyMMdd-HHmmss`.

---

## WebSocket operations

The envelope carries `Container` and `Snapshot` (name or id). Body shapes match REST.

| Operation | Needs | Body | Result |
|---|---|---|---|
| `SnapshotCreate` | Container | `SnapshotCreateRequest` | `Snapshot`, `StatusCode` 201 |
| `SnapshotList` | Container optional | `SnapshotListRequest`. Without a container it lists every container's snapshots | page |
| `SnapshotRead` | Container, Snapshot | none | `Snapshot` |
| `SnapshotObjectList` | Container, Snapshot | `SnapshotObjectListRequest` | page of records |
| `SnapshotObjectRead` | Container, Snapshot, Key/KeyBase64, VersionId | `{ Offset, Count }` for structured values | `{ Key, SnapshotId, SizeBytes, Sha256, ContentType, ExpiresUtc, ValueType, Version, VersionId }` with `DataBase64` |

WebSocket has nothing for delete, rollback, restore, clone, clone status, lineage, space or schedules (DX-13).
`SnapshotList` silently clamps `MaxResults`, where `BackupList` refuses a value outside 1 to 1000 (DX-18).
Subscribers receive `SnapshotCreated`, `SnapshotDeleted`, `SnapshotRolledBack`, `CloneCreated` and `CloneReady`.
These events are not documented, there is no failure event, and the C# SDK drops them (DX-02).

## MCP tools

| Tool | Required | Optional | Notes |
|---|---|---|---|
| `pepperx_snapshot_create` | `container` | `name`, `description`, `retentionDays`, `expiresUtc` | Returns the ready snapshot |
| `pepperx_snapshot_list` | | `container`, `containers[]`, `kind` (enum), `maxResults` 1–1000, `continuationToken` | Out of range is a tool error, not a clamp |
| `pepperx_snapshot_read` | `container`, `snapshot` | | |
| `pepperx_snapshot_objects` | `container`, `snapshot` | `prefix`, `includeVersions`, `maxResults`, `continuationToken` | No `skip` |
| `pepperx_snapshot_object_read` | `container`, `snapshot` | `key` or `keyBase64`, `versionId`, `offset`, `count` | A string returns `DataBase64` up to `Mcp.MaxInlineBytes`. Above that: "Object exceeds the MCP inline limit; read it via the REST API." |

The schemas are camelCase and typed. Leaving out delete and rollback is deliberate, so an agent cannot destroy data
through MCP. But clone is a create, and the plan's "list and read tools, plus create" covers it. Clone status,
lineage and schedule reads are missing (DX-13). The name `pepperx_snapshot_objects` does not follow
`pepperx_object_enumerate` or `pepperx_object_versions` (DX-25).

## RESP and S3

- RESP: `PEPPERX.SNAPSHOT.SELECT <container> <snapshot>` and `PEPPERX.SNAPSHOT.SELECT NONE`. A write answers
  `READONLY You can't write against a read only snapshot. Use PEPPERX.SNAPSHOT.SELECT NONE to return to live data.`,
  which is good and says what to do. Other replies:
  - `ERR this command reaches other databases, which a snapshot session cannot`
  - `ERR <CMD> is not available in a snapshot session`
  - `ERR PEPPERX.SNAPSHOT.SELECT is not allowed in a transaction`
  - `ERR snapshots are not available on this node`
  - `ERR Container 'c' has no snapshot named 's'.`

  These are clear. The REST hint is stripped from the not-found reply, which is right.
- S3: the `x-pepperx-snapshot` header (it wins) or `?snapshot=` works on `GetObject`, `HeadObject`, `ListObjects(V2)`
  and `HeadBucket`, and every response echoes `x-pepperx-snapshot: snp_...`. Any other operation is
  `405 MethodNotAllowed`, including `ListObjectVersions` and `GetObjectTagging`, although a snapshot holds both
  (DX-30). An unknown snapshot is `NoSuchKey` carrying PepperX's message. Not ready or disabled is
  `InvalidObjectState`. `partNumber` is refused with a clear `InvalidArgument`.

---

## Tasks in each SDK

The three tasks:

1. Take a snapshot and browse an object in it.
2. Clone a snapshot and wait for it.
3. Roll back with a safety snapshot.

Each is written with the real method names. The paging loops stop on `EndOfResults`, not on an empty page, because
pages can come back short (DX-07). Waiting for a clone is a polling loop, because no SDK has a wait helper (DX-04).

### C# (`PepperX.Sdk`, compiled)

```csharp
using System.Text;
using PepperX.Sdk;
using PepperX.Sdk.Models;

using var client = new PepperXRestClient("http://localhost:8000");

// 1. Snapshot and browse
Snapshot snap = await client.CreateSnapshotAsync("orders", new SnapshotCreateRequest
{
    Name = "before-migration", Description = "Before the schema migration", RetentionDays = 7
});
var query = new SnapshotObjectListRequest { MaxResults = 100, Prefix = "2026/" };
while (true)
{
    EnumerationResult<SnapshotObjectRecord> page = await client.ListSnapshotObjectsAsync("orders", snap.Name, query);
    foreach (SnapshotObjectRecord r in page.Objects) Console.WriteLine($"{r.Key} {r.SizeBytes} B {r.ValueType}");
    if (page.EndOfResults) break;
    query.ContinuationToken = page.ContinuationToken;
}
ObjectReadResult? obj = await client.ReadSnapshotObjectAsync("orders", snap.Name, "2026/a.txt");
Console.WriteLine(obj == null ? "not in the snapshot (or no such snapshot)" : Encoding.UTF8.GetString(obj.Data));

// 2. Clone and wait
CloneRecord clone = await client.CloneSnapshotAsync("orders", snap.Name, new CloneCreateRequest { Name = "orders-dev" });
while (clone.State == CloneStateEnum.Copying)
{
    await Task.Delay(TimeSpan.FromSeconds(1));
    clone = await client.ReadCloneAsync("orders-dev") ?? throw new InvalidOperationException("clone vanished");
}
if (clone.State == CloneStateEnum.Failed) throw new InvalidOperationException($"Clone failed: {clone.Error}");

// 3. Roll back with a safety snapshot
try
{
    SnapshotRollbackResult rb = await client.RollbackSnapshotAsync("orders", snap.Name, new SnapshotRollbackRequest
    {
        PreserveCurrent = true, SafetySnapshotName = "pre-rollback-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss")
    });
    if (rb.Failed > 0) Console.WriteLine($"Partial rollback: {rb.Failed} failed; {rb.Warnings.FirstOrDefault()}");
    // Undo: await client.RollbackSnapshotAsync("orders", rb.SafetySnapshotName!, new SnapshotRollbackRequest { PreserveCurrent = false });
}
catch (PepperXException ex) when (ex.ErrorType is ApiErrorEnum.SnapshotNotReady or ApiErrorEnum.SnapshotsDisabled)
{
    Console.WriteLine(ex.Message);
}
```

### JavaScript / TypeScript (`@joelchristner/pepperx-sdk`, type-checked)

```ts
import { PepperXClient, PepperXError } from '@joelchristner/pepperx-sdk';
import type { CloneRecord, SnapshotObjectListRequest } from '@joelchristner/pepperx-sdk';

const client = new PepperXClient('http://localhost:8000');

// 1. Snapshot and browse
const snap = await client.createSnapshot('orders', { name: 'before-migration', description: 'Before the schema migration', retentionDays: 7 });
const query: SnapshotObjectListRequest = { maxResults: 100, prefix: '2026/' };
for (;;) {
  const page = await client.listSnapshotObjects('orders', snap.name, query);
  for (const r of page.objects) console.log(r.key, r.sizeBytes, r.valueType);
  if (page.endOfResults) break;
  query.continuationToken = page.continuationToken;
}
const obj = await client.readSnapshotObject('orders', snap.name, '2026/a.txt');
console.log(obj ? new TextDecoder().decode(obj.data) : 'not in the snapshot');

// 2. Clone and wait
let clone: CloneRecord = await client.cloneSnapshot('orders', snap.name, { name: 'orders-dev' });
while (clone.state === 'Copying') {
  await new Promise((r) => setTimeout(r, 1000));
  const next = await client.readClone('orders-dev');
  if (!next) throw new Error('clone vanished');
  clone = next;
}
if (clone.state === 'Failed') throw new Error(`clone failed: ${clone.error}`);

// 3. Roll back with a safety snapshot
try {
  const rb = await client.rollbackSnapshot('orders', snap.name, { preserveCurrent: true, safetySnapshotName: `pre-rollback-${Date.now()}` });
  if (rb.failed > 0) console.warn(`partial: ${rb.failed} failed`, rb.warnings[0]);
} catch (e) {
  if (e instanceof PepperXError && (e.errorType === 'SnapshotNotReady' || e.errorType === 'SnapshotsDisabled')) console.error(e.message);
  else throw e;
}
```

### Python (`pepperx`, names verified)

```python
import time
from datetime import datetime, timezone
from pepperx import (ApiError, CloneCreateRequest, CloneState, PepperXClient, PepperXError,
                     SnapshotCreateRequest, SnapshotObjectListRequest, SnapshotRollbackRequest)

with PepperXClient("http://localhost:8000") as client:
    # 1. Snapshot and browse
    snap = client.create_snapshot("orders", SnapshotCreateRequest(
        name="before-migration", description="Before the schema migration", retention_days=7))
    query = SnapshotObjectListRequest(max_results=100, prefix="2026/")
    while True:
        page = client.list_snapshot_objects("orders", snap.name, query)
        for r in page.objects:
            print(r.key, r.size_bytes, r.value_type)
        if page.end_of_results:
            break
        query.continuation_token = page.continuation_token
    obj = client.read_snapshot_object("orders", snap.name, "2026/a.txt")
    print(obj.data.decode() if obj else "not in the snapshot")

    # 2. Clone and wait
    clone = client.clone_snapshot("orders", snap.name, CloneCreateRequest(name="orders-dev"))
    while clone.state == CloneState.COPYING:
        time.sleep(1)
        clone = client.read_clone("orders-dev")
        if clone is None:
            raise RuntimeError("clone vanished")
    if clone.state == CloneState.FAILED:
        raise RuntimeError(f"clone failed: {clone.error}")

    # 3. Roll back with a safety snapshot
    stamp = datetime.now(timezone.utc).strftime("%Y%m%d%H%M%S")
    try:
        rb = client.rollback_snapshot("orders", snap.name, SnapshotRollbackRequest(
            preserve_current=True, safety_snapshot_name=f"pre-rollback-{stamp}"))
        if rb.failed:
            print("partial:", rb.failed, rb.warnings[:1])
    except PepperXError as e:
        if e.error_type in (ApiError.SNAPSHOT_NOT_READY, ApiError.SNAPSHOTS_DISABLED):
            print(e.message)
        else:
            raise
```

### curl

```bash
B=http://127.0.0.1:8000
# 1. Snapshot and browse
curl -sX POST $B/v1.0/containers/orders/snapshots -H 'Content-Type: application/json' \
  -d '{"Name":"before-migration","RetentionDays":7}'
curl -s "$B/v1.0/containers/orders/snapshots/before-migration/objects?prefix=2026/&maxResults=100"
curl -s "$B/v1.0/containers/orders/snapshots/before-migration/objects?prefix=2026/&maxResults=100&continuationToken=<token>"
curl -s "$B/v1.0/containers/orders/snapshots/before-migration/object?key=2026/a.txt"

# 2. Clone and wait (poll; or "Wait":true, but check State in the 201 body: it can be Failed)
curl -sX POST $B/v1.0/containers/orders/snapshots/before-migration/clone -H 'Content-Type: application/json' -d '{"Name":"orders-dev"}'
until curl -s $B/v1.0/containers/orders-dev/clone | grep -qE '"State":"(Ready|Failed)"'; do sleep 1; done
curl -s $B/v1.0/containers/orders-dev/clone

# 3. Roll back with a safety snapshot; check "Failed" in the 200 body
curl -sX POST $B/v1.0/containers/orders/snapshots/before-migration/rollback -H 'Content-Type: application/json' \
  -d '{"PreserveCurrent":true,"SafetySnapshotName":"pre-rollback-20261220"}'
# undo
curl -sX POST $B/v1.0/containers/orders/snapshots/pre-rollback-20261220/rollback -H 'Content-Type: application/json' -d '{"PreserveCurrent":false}'
```

---

## Settings and environment variables

| Setting | Default | Range | Env var | `PUT /v1.0/admin/settings` field | Notes |
|---|---|---|---|---|---|
| `Snapshots.Enabled` | true | | `PEPPERX_SNAPSHOTS_ENABLED` | `SnapshotsEnabled` | False refuses create, rollback, restore and clone with 409 `SnapshotsDisabled`. Reads and deletes still work |
| `Snapshots.MaxPerContainer` | 256 | 1–10000 | `PEPPERX_SNAPSHOTS_MAX_PER_CONTAINER` | `SnapshotsMaxPerContainer` | Counts Manual and Scheduled snapshots that are not Failed |
| `Snapshots.MaxCaptureStallMs` | 200 | 10–10000 | `PEPPERX_SNAPSHOTS_MAX_CAPTURE_STALL_MS` | `SnapshotsMaxCaptureStallMs` | |
| `Snapshots.CaptureAttempts` | 3 | 1–10 | `PEPPERX_SNAPSHOTS_CAPTURE_ATTEMPTS` | `SnapshotsCaptureAttempts` | |
| `Snapshots.CloneCopyBatchSize` | 500 | 10–10000 | `PEPPERX_SNAPSHOTS_CLONE_COPY_BATCH_SIZE` | `SnapshotsCloneCopyBatchSize` | Also the rollback and restore batch size, so the name is narrower than what it does |
| `Snapshots.ExclusiveBytesIntervalSeconds` | 3600 | 60–86400 | `PEPPERX_SNAPSHOTS_EXCLUSIVE_BYTES_INTERVAL_SECONDS` | `SnapshotsExclusiveBytesIntervalSeconds` | |
| `Snapshots.StaleJobSeconds` | 900 | 60–86400 | **none** | **none** | Not in the plan's settings table. Settable only in the settings file (DX-24) |

Checked against existing names:

- The `PUT` field pattern `Snapshots<Field>` matches the other sections.
- The env prefix `PEPPERX_SNAPSHOTS_` is plural and matches the section name, as `PEPPERX_NOTIFICATIONS_` does. The
  nearest sibling uses the singular (`PEPPERX_BACKUP_RETENTION_DAYS` for `Backups.RetentionDays`). That is acceptable,
  but it should be recorded as the rule.
- Every value is clamped on assignment. An out-of-range `PUT` is silently changed rather than refused, as in the
  other sections.
- `Storage.StructuredSnapshotDelaySeconds` and the statistics section `Snapshots` belong to the older
  structured-value snapshot writer, not to this feature (DX-12).

---

## Errors and messages

Error responses look like `{ "Error": "<ApiErrorEnum>", "Message": "...", "StatusCode": n, "Context": null }`. The
verdict column asks one question: does the message tell the caller what to do? ✅ yes · ⚠️ partly · ❌ no.

| HTTP / code | Message (source) | Verdict |
|---|---|---|
| 400 BadRequest | `maxResults must be an integer from 1 to 2147483647.` (SnapshotRoutes.cs:791 via 766) | ⚠️ True but odd. Say "1 or more (more than 1000 is read as 1000)" |
| 400 | `maxResults must be at least 1.` (SnapshotRoutes.cs:771, enumerate bodies) | ✅ |
| 400 | `skip must be an integer from 0 to 2147483647.` / `skip must be 0 or more.` | ✅ |
| 400 | `kind is Manual, Scheduled, Implicit, or Safety.` | ✅ |
| 400 | `containers names at most 1000 containers.` (SnapshotRoutes.cs:782, SnapshotService.cs:287) | ⚠️ Grammar. "`containers` lists at most 1000 names; split the query" |
| 400 | `The continuation token is not valid.` | ⚠️ Add "pass the ContinuationToken from the previous page unchanged" |
| 400 | `A snapshot name is 1 to 128 letters, digits, '.', '_', or '-', starting with a letter or digit; 'x' is not.` | ✅ |
| 400 | `A schedule name is 1 to 128 letters…` and then `A schedule name is at most 64 characters; 'x' has N.` (SnapshotService.cs:934-937, 1307) | ⚠️ The first message gives the wrong limit (DX-17) |
| 400 | `Give ExpiresUtc or RetentionDays, not both.` | ✅ |
| 400 | `RetentionDays takes 1 to 36500.` | ⚠️ Correct, but it contradicts the model doc ("null (and 0) to keep it") and backups, where 0 keeps the backup forever (DX-14) |
| 400 | `ExpiresUtc is in the past.` | ✅ |
| 400 | `Snapshot 'x' was taken of an earlier container named 'c'; restore it into this one with POST .../restore instead.` | ✅ Exemplary |
| 400 | `Name the new container.` (clone) | ✅ |
| 400 | `Container name must be 3 to 63 characters using lowercase letters, digits, or hyphens…` (clone name) | ✅ But it is raised only after the implicit snapshot of a live clone has been taken (DX-23) |
| 400 | `The body names schedule 'a', the path 'b'; leave Name out or make them agree.` | ✅ |
| 400 | Cron: `A cron expression has five fields (minute hour day-of-month month day-of-week); 'x' has N.` / `The cron expression is empty.` | ✅ |
| 400 | `KeepLast takes 0 to 10000.` (and the other keep rules) | ❌ Accepts 0, which deletes everything (DX-01) |
| 400 | `Keys names at most 1000 keys per call.` / `Keys and KeysBase64 together name at most 1000 keys per call.` | ✅ Two wordings for one rule |
| 400 | `KeysBase64 holds 'x', which is not base64.` | ✅ |
| 400 | `The 'key' or 'keyBase64' query parameter is required.` | ✅ |
| 404 SnapshotNotFound | `Container 'orders' has no snapshot named 'x'. List its snapshots with GET /v1.0/containers/orders/snapshots.` | ✅ |
| 404 SnapshotNotFound | By id: `Container '' has no snapshot named 'snp_…'. List its snapshots with GET /v1.0/containers//snapshots.` (SnapshotNotFoundException.cs:18, SnapshotService.cs:334-335) | ❌ Broken text (DX-10) |
| 404 NotFound | Key missing from the snapshot: `Object 'k' was not found in container 'orders'.` (SnapshotService.cs:456) | ❌ Reads as the live container (DX-10) |
| 404 NotFound | `Container 'x' was not found.` | ✅ |
| 404 NotFound | `Container 'x' was not made by a clone.` | ✅ |
| 404 NotFound | `Container 'c' has no snapshot schedule 's'.` | ⚠️ Could point at `GET .../snapshot-schedules` |
| 405 MethodNotAllowed | `Version 'v' of key 'k' is a delete marker, which has no content.` | ✅ |
| 409 SnapshotLimitReached | `Container 'c' has N snapshot(s), the most Snapshots.MaxPerContainer allows; delete one first.` | ✅ Could add "or raise Snapshots.MaxPerContainer" |
| 409 Conflict | `Container 'c' already has a snapshot named 'x'.` | ⚠️ Says nothing when the holder is a **Failed** snapshot left by an earlier attempt (DX-08) |
| 409 Conflict | `The snapshot of container 'c' could not be captured: Writers to container 'c' did not finish within 200 ms (Snapshots.MaxCaptureStallMs).` | ❌ Uses the generic `Conflict` code. Does not say "retry", or raise the setting (DX-09) |
| 409 Conflict | `Node 'n' runs PepperX 0.5.0, older than 0.6.0; upgrade every node before taking a snapshot.` | ⚠️ The message is good, but the code is the generic `Conflict` (DX-09) |
| 409 SnapshotsDisabled | `Snapshots are disabled on this node (Snapshots.Enabled).` | ⚠️ Add how to turn them on (`PUT /v1.0/admin/settings` `SnapshotsEnabled`) |
| 409 SnapshotNotReady | `Snapshot 'x' is Failed; only a ready snapshot can be read or used.` | ⚠️ For Failed, say "delete it and take another" and include `Error`. For Capturing, say "wait" (DX-31) |
| 409 CloneInProgress | `Snapshot 'x' is being copied into a clone; delete it when the copy finishes.` | ✅ |
| 409 Conflict | `Container 'x' already exists; a clone is always a new container.` | ✅ But a client that retries after a timed-out `Wait` gets this (DX-04) |
| 409 NotSupportedInMode | `Snapshots are kept in the metadata database; this node has none.` | ⚠️ The exception is labelled `ServerModeEnum.Memory`, but Memory mode supports snapshots (DX-15) |
| 507 InsufficientStorage | Memory mode: `A snapshot of container 'c' needs N …` | ✅ |
| 501 NotImplemented (WS/MCP) | `Snapshots are not wired on this listener.` | ⚠️ Internal wording |
| Clone `Error` | `N object(s) could not be copied; see the node log.` | ❌ The caller has no node log. List the first keys and say "delete the container and clone again" |
| Clone `Error` | `The node copying it stopped; delete the container and clone again.` | ✅ |
| Snapshot `Error` | `The node taking it stopped.` / `the capture was cancelled` | ⚠️ Add "delete it and take another" |
| MCP | `maxResults must be from 1 to 1000.`, `That version is a delete marker, which has no content.`, `Object exceeds the MCP inline limit; read it via the REST API.` | ✅ |

Gaps in OpenAPI:

- The clone-from-snapshot route documents no 404, though it can answer `SnapshotNotFound`.
- Rollback's 409 omits the `Conflict` for a safety snapshot name that is already taken.
- The OpenAPI and docs error tables list neither the fence-timeout nor the older-peer `Conflict`.

---

## Naming review

Compared with backups (`/v1.0/backups`, `BackupCreateRequest`, `?async=true`), objects (`/object?key=`, `/objects`,
`/objects/enumerate`) and containers.

What is consistent:

- Reading a snapshot object at `.../snapshots/{s}/object?key=` with `/object/metadata` matches the live object
  routes. This is better than the plan's `.../objects/{key}`, which could not carry binary keys. `keyBase64` and
  `versionId` match too.
- Every collection has the `GET` and `POST .../enumerate` pair, the same paging fields, and the same clamp to 1000.
- `TargetContainer` matches backup restore. `RetentionDays` and `ExpiresUtc` match backups and objects.
- The error codes (`SnapshotNotFound`, `SnapshotNotReady`, `SnapshotLimitReached`, `SnapshotsDisabled`,
  `CloneInProgress`) are PascalCase like the rest and are in all three SDK enums.
- SDK method names follow each SDK's convention (`CreateSnapshotAsync` / `createSnapshot` / `create_snapshot`). The
  fixture `sdk/fixtures/snapshots/snapshots.json` pins the wire shapes across the three.

What is inconsistent:

| Area | Snapshots / clones | Existing API | Finding |
|---|---|---|---|
| Async vs wait | Clone: body `Wait`, defaults to async (202). Snapshot create and rollback: always synchronous, with no async option | Backups: query `?async=true`, defaults to waiting (201) | Opposite defaults and mechanisms (DX-05) |
| Status of a finished long operation | Clone with `Wait` returns 201 even when the copy Failed | Backup create returns 201 only when Completed | DX-03 |
| Partial failure | Rollback and restore return 200 with `Failed > 0` | Backup restore does the same (`Failed`) | Consistent, but both hide partial failure (DX-06) |
| Retention 0 | `RetentionDays` 0 is a 400 | Backups: 0 keeps forever | DX-14 |
| Keep rules 0 | `KeepLast: 0` means keep none | (none) | DX-01 |
| Result counters | `KeysRestored`, `KeysDeleted` | Backup restore: `ObjectsRestored` | Pick one noun. The API says "object" everywhere else |
| Progress | `CopiedObjects` / `TotalObjects` / `PercentComplete` | Backup: `ProcessedObjects` / `PlannedObjects` / `Progress` | Same concept, three different names (DX-22) |
| States | `Capturing` / `Ready` / `Failed`; clone `Copying` / `Ready` / `Failed` | Backup: `Creating` / `Completed` / `Failed` | Acceptable, but record it |
| The word "snapshot" | Container snapshots | Stats `Snapshots`, `SnapshotStatistics` (SDKs) and `Storage.StructuredSnapshotDelaySeconds` mean the structured-value snapshot writer; container snapshot stats live in `ContainerSnapshots` | Collision (DX-12) |
| Record type name | OpenAPI `BackupObjectRecord` | SDKs `SnapshotObjectRecord` | DX-19 |
| SDK verb | `RollbackSnapshotAsync`, `rollbackSnapshot`, `rollback_snapshot` | | Reads as "roll the snapshot back". Suggest `RollbackToSnapshot…` with the old name kept as an alias (DX-21) |
| MCP tool | `pepperx_snapshot_objects` | `pepperx_object_enumerate`, `pepperx_object_versions`, `pepperx_backup_list` | Suggest `pepperx_snapshot_object_list` (DX-25) |
| Schedule upsert | `PUT .../snapshot-schedules/{name}` → always 200 | Container create `PUT /v1.0/containers` → 201 | Return 201 on create (DX-26) |
| Name rules | Snapshot and schedule names allow `A-Z`, `.` and `_` and are case-sensitive | Container names are lowercase and hyphens only | Fine, but document the case-sensitivity |
| Env prefix | `PEPPERX_SNAPSHOTS_*` | `PEPPERX_BACKUP_*` | DX-24 |
| maxResults out of range | REST clamps, MCP errors, WS snapshot list clamps | WS backup list errors | DX-18 |
| Plan vs build | `GET .../clone` for clone state, schedules `PUT` only | Plan: `CloneState` on `GET /v1.0/containers/{name}`, schedules `GET/POST/PUT/DELETE` | The build is fine. Fold it into the plan (DX-29) |

---

## Friction log (SN19.3)

Notes from writing the tasks:

- **Paging.** My first loop was "until the page is empty", the habit from other APIs. It would stop early on a
  snapshot with expired keys, because expired entries are filtered after the page is cut (DX-07). I rewrote every
  loop to stop on `EndOfResults`.
- **Clone wait.** `Wait: true` is the obvious path, but it is bounded by the SDK's 100 s default timeout. On a
  timeout the copy keeps running, and a retry fails with "already exists". A status code of 201 does not mean the
  clone is good. Each SDK needed a hand-written polling loop (DX-03, DX-04). In C#, `ReadCloneAsync` returns null
  both for "no such container" and for "not a clone", so the loop cannot tell a deleted clone from a typo (DX-20).
- **Rollback.** It reads well. `PreserveCurrent` defaults to true, and the result names the safety snapshot to undo
  with. Friction:
  - I had to remember to check `Failed`, because a 200 does not mean every key was restored.
  - A retry after a failed safety capture fails on its own `SafetySnapshotName` (DX-08).
  - On a large container the synchronous call can outlive the client timeout, with no way to follow it (DX-06).
- **Undo.** Rolling back to the safety snapshot with `PreserveCurrent: false` works, but no doc spells it out. A
  one-line example belongs in REST_API.md.
- **Schedules.** `KeepLast: 0` is accepted, and I first read it as "unlimited", the way `RetentionDays: 0` works for
  backups. It deletes every snapshot the schedule takes (DX-01).
- **Events.** Subscribing to `SnapshotCreated` from the C# SDK is impossible. `ObjectEventTypeEnum` lacks the value,
  so the filter cannot name it, and incoming snapshot events fail to parse and are dropped (DX-02).

---

## Findings

Severity: **Blocker**, a task cannot be done or gives wrong results. **Major**, a task is confusing, inconsistent
with the rest of the API, or an error does not say what to do. **Minor**, polish.

| ID | Severity | Surface | Finding | Recommendation | Status |
|---|---|---|---|---|---|
| DX-01 | Blocker | REST schedules, all SDKs, docs | A keep rule of `0` is accepted (`ValidateKeep` allows 0 to 10000, SnapshotService.cs:1310-1314). If every rule the schedule sets is 0, `SelectKept` keeps nothing, and `ApplyKeepRulesAsync` deletes every snapshot the schedule takes right after taking it (SnapshotService.cs:1674-1716). The request model says 1 to 10000 (Core SnapshotScheduleRequest.cs:21-38); REST_API.md:2088 and the OpenAPI text (SnapshotRoutes.cs:116) say 0 to 10000. Backups use 0 to mean keep forever. | Refuse 0: "KeepLast takes 1 to 10000; leave it out to keep every snapshot". Fix the docs and the OpenAPI text. | Fixed |
| DX-02 | Blocker | WebSocket events, C#/JS/Python SDKs, docs | Snapshot and clone events cannot be consumed reliably. The C# `ObjectEventTypeEnum` (sdk/csharp/.../Models/ObjectEventTypeEnum.cs:6-25) lacks `SnapshotCreated`, `SnapshotDeleted`, `SnapshotRolledBack`, `CloneCreated` and `CloneReady`, so a filter cannot name them, and incoming events throw `JsonException` and are silently dropped (PepperXWebsocketClient.cs:1060-1067). The JS `ObjectEventType` (types.ts:950-956) and Python `ObjectEventType` (models.py:173-181) lack them too, and no SDK maps `SnapshotId`. The server puts the snapshot id in `Key` and the snapshot name in `Reason` (SnapshotService.cs:1813-1826). There is no clone-failed event, so a client waiting for `CloneReady` waits forever on failure. WEBSOCKETS_API.md:693-701 documents none of these events. Plan DX task 4 cannot be done. | Add the five event types and a `CloneFailed` event to the server and all three SDK enums, plus `SnapshotId` on `ObjectEvent`. Stop overloading `Key` and `Reason`. Document the events with their fields. | Fixed |
| DX-03 | Major | REST clone | With `Wait: true`, the route answers 201 whenever the state is not `Copying`, including `Failed`, which leaves a half-filled container (SnapshotRoutes.cs:651, 662; SnapshotService.cs:862-866, 1626-1627). A caller that trusts the status code goes on with a partial copy. | Answer 201 only when `Ready`. When `Failed`, answer 500 or 409 with a `CloneFailed` code and the record in `Context`. The SDKs should throw. | Fixed |
| DX-04 | Major | SDKs, REST clone | No SDK has a wait helper. `Wait` is bounded by the 100 s default client timeout in all three SDKs. On a timeout the copy continues, and a retry gets `409 Conflict … already exists` (SnapshotService.cs:812-813). | Add `WaitForCloneAsync(container, poll, timeout)` / `waitForClone` / `wait_for_clone`, which polls `GET .../clone` and throws on `Failed`. Document polling as the main path. | Fixed |
| DX-05 | Major | REST | Async conventions are inverted between features. Backups take `?async=true` and wait by default (BackupRoutes.cs:53-54, 110-119). Clone takes `Wait` in the body and is async by default (CloneCreateRequest.cs:21-23). Snapshot create and rollback have no async form, though the plan's capture target is up to 30 s and rollback is O(keys). | Pick one convention for long operations (suggest backups' `?async=true`, plus a job or record to poll). Give rollback an async form that returns a record to poll. | Deferred: the conventions differ, but the wait helpers cover the need, and changing either convention breaks every SDK |
| DX-06 | Major | REST rollback/restore, SDKs | Rollback and restore are synchronous, and answer 200 even when `Failed > 0`. Only the first 100 failures are listed in `Warnings` (SnapshotRoutes.cs:626-643; SnapshotService.cs:569-686; warnings capped at `_MaxWarnings` = 100, line 58). A partial rollback looks like success unless the caller checks `Failed`. | Add `Succeeded: bool` (or answer 207). Document "check `Failed`". The SDKs could throw on `Failed > 0` behind an opt-out flag. | Fixed (`Succeeded`); the async rollback is deferred with DX-05 |
| DX-07 | Major | REST/WS/MCP object listing | Expired entries are removed **after** the page is cut (SnapshotService.cs:381-389). Pages come back short or empty with `EndOfResults: false`, and `TotalRecords` counts expired keys. A loop that stops on an empty page stops early. | Filter in the query, or document it in REST_API.md, WEBSOCKETS_API.md, MCP_API.md and the SDK docstrings. | Fixed |
| DX-08 | Major | REST create/rollback | A failed capture leaves its row as `Failed`, still holding the name (SnapshotQueries.cs:153; unique index PostgresqlMigrations.cs:765). A retry with the same `Name` or `SafetySnapshotName` gets `409 Conflict "already has a snapshot named 'x'"`, which does not say that the holder is a failed attempt (SnapshotService.cs:217-220). | Let a new capture replace a `Failed` snapshot of the same name, or delete the row on failure. At least say "the snapshot named 'x' is Failed; delete it to reuse the name". | Fixed |
| DX-09 | Major | REST create | A fence timeout after `CaptureAttempts`, and the older-peer refusal, both use the generic `Conflict` code (SnapshotService.cs:243, 1518). That is the same code as "name taken", so a client cannot tell a retryable failure from a permanent one. The timeout message does not say to retry or to raise `Snapshots.MaxCaptureStallMs`. Neither case is in the OpenAPI or docs error tables. | Add a `CaptureTimeout` code (503 with `Retry-After`) and a `ClusterUpgradeRequired` code, both in the three SDK enums. Say "try again, or raise Snapshots.MaxCaptureStallMs". | Fixed |
| DX-10 | Major | REST/WS/MCP errors | Two messages are wrong. (a) A snapshot not found by id reads `Container '' has no snapshot named 'snp_…'. List its snapshots with GET /v1.0/containers//snapshots.` (SnapshotNotFoundException.cs:18; SnapshotService.cs:334-335). (b) A key missing from a snapshot reads `Object 'k' was not found in container 'orders'.` (SnapshotService.cs:456), which suggests the live container. | (a) "No snapshot has identifier 'snp_…'; list snapshots with GET /v1.0/snapshots." (b) "Snapshot 'x' of container 'orders' does not hold key 'k' (or it has expired)." Keep the REST hint out of WS and MCP messages, as RESP already does. | Fixed |
| DX-11 | Major | REST restore, SDKs | A restore body with none of `Keys`, `KeysBase64` or `Prefix` restores **every** object into the live container, with `Overwrite` true and no safety snapshot (SnapshotService.cs:765-783). The request model says at least one selector is required (Core SnapshotRestoreRequest.cs:6-7). An SDK call `RestoreSnapshotAsync(c, s)` with the default request does it. | Require a selector, or an explicit `All: true`. Leave the full-container operation to rollback. Align the model docs. | Fixed |
| DX-12 | Major | Stats, settings, SDKs, MCP | "Snapshot" means two things. The statistics section `Snapshots` (StatisticsResponse.cs:41) and the SDK `SnapshotStatistics` types (C# Models/SnapshotStatistics.cs, JS types.ts:640, Python models.py:1735) belong to the structured-value snapshot writer, as does `Storage.StructuredSnapshotDelaySeconds` (UpdateSettingsRequest.cs:103-105). This feature is the stats section `ContainerSnapshots` (StatisticsResponse.cs:57) but the settings section `Snapshots`. The `pepperx_stats` description (MCP_API.md:289) says "Snapshots section". | Rename the writer's section to `StructuredSnapshots` (stats and SDK types), keeping the old name for one release. Say which is which in docs and MCP. | Fixed in the docs, which say which is which. Rename deferred: the structured-value `Snapshots` section shipped in a release |
| DX-13 | Major | WebSocket, MCP | WebSocket has five read and create ops and MCP five tools (WsOperationEnum.cs:127-153; McpProtocolHandler.cs:688-760). There is no clone (a non-destructive create, inside the plan's "plus create"), no clone status, no lineage, no space and no schedule reads. The plan says WebSocket and MCP "mirror" REST (archive/SNAPSHOTS_AND_CLONES_PLAN.md, API surface). Backups have full WS and MCP parity, delete and restore included. | Add WS ops for every route. Add MCP `pepperx_clone_create`, `pepperx_clone_read`, `pepperx_container_lineage` and `pepperx_snapshot_schedule_list` / `_read`. Otherwise strike the plan text. | Fixed; rollback and schedule changes stay REST only, as backups have no equivalent |
| DX-14 | Major | REST create, SDKs | `RetentionDays: 0` is refused (`RetentionDays takes 1 to 36500`, SnapshotService.cs:1322), but the model doc says "null (and 0) to keep it until it is deleted" (Core SnapshotCreateRequest.cs:24), and backups treat 0 as "keep until deleted" (BackupCreateRequest). | Accept 0 as "keep until deleted", as backups do. | Fixed |
| DX-15 | Major | OpenAPI, docs, SDK docs | Several texts say snapshots need Durable mode, though S4 supports Memory mode: the OpenAPI note on create (SnapshotRoutes.cs:127), S3_COMPATIBILITY.md:228, the Python module docstring (sdk/python/pepperx/snapshots.py:5), `ContainerSnapshotStatistics.Applicable` ("False in Memory mode"), and the `NotSupportedInModeException(ServerModeEnum.Memory, …)` label (SnapshotService.cs:1227; S3ProtocolHandler.Snapshots.cs:95). | Correct every one. The REST_API.md Snapshots section already has it right. | Fixed |
| DX-16 | Minor | Model docs / OpenAPI | Model docs and OpenAPI drift from the code. Name length is 255 in Core SnapshotCreateRequest.cs:13 against 128 in code. `Snapshot.Name` "defaults to the identifier" (Snapshot.cs:42) but the default is `snap-yyyyMMdd-HHmmss-fff`. The safety name is documented as `before-rollback-{yyyyMMddTHHmmssZ}` (SnapshotRollbackRequest.cs:16) against `pre-rollback-…` in code. The scheduled name is documented as `{Name}-{yyyyMMddTHHmmssZ}` (SnapshotSchedule.cs:43) against `{Name}-yyyyMMdd-HHmmss` (SnapshotService.cs:1655). Cron `@hourly` and the other shorthands are missing from SnapshotSchedule.cs:48. The schedule `Name` doc says "Required on create", but the path supplies it. OpenAPI says "CloneState Copying" (SnapshotRoutes.cs:231), but the field is `State`. | Align the docs with the code. | Fixed |
| DX-17 | Minor | REST schedules | An invalid schedule name gets the snapshot message "1 to 128 …" (SnapshotService.cs:934, 1307), but the limit is 64. | Pass the limit into `ValidateName`. | Fixed |
| DX-18 | Minor | REST/WS/MCP | `maxResults` out of range is clamped by REST (SnapshotRoutes.cs:769-773), refused by MCP (McpProtocolHandler.cs:711, 734), clamped silently by WS `SnapshotList`, and refused by WS `BackupList`. | Make the protocols agree, then document the rule once. | Fixed: WebSocket and MCP lists refuse, REST caps at 1000 as its other lists do; both documented |
| DX-19 | Minor | OpenAPI / REST | The snapshot object record is OpenAPI's `BackupObjectRecord` (SnapshotRoutes.cs:100-102, 208), which the SDKs call `SnapshotObjectRecord`. It serialises internal fields: `StorageLocation`, `FileExtentId`, `StorageDriver`, `LiveExtentId`, `FileBytes` (BackupObjectRecord.cs:65-102). | Publish a `SnapshotObjectRecord` schema without the storage internals. Flag `StorageLocation` to the security review. | Deferred: the fields hold opaque identifiers (`ctr_…/ext_…`), no host path or tenant name; REST_API.md documents them |
| DX-20 | Minor | SDKs | Several reads collapse different 404s to null. `ReadSnapshotObject*` cannot tell "no such snapshot" from "no such key" (PepperXRestClient.Snapshots.cs:162-188; client.ts:1045-1068; rest.py:1441-1452). `ReadClone` cannot tell "no such container" from "not a clone". | Return null only for the leaf, and throw `SnapshotNotFound` / `NotFound` for the parent. | Deferred: null for a missing resource is the convention of all three SDKs, and the docstrings say what null covers |
| DX-21 | Minor | SDKs | `RollbackSnapshotAsync`, `rollbackSnapshot` and `rollback_snapshot` read as rolling the snapshot back. | Add `RollbackToSnapshot…` names and keep the current ones as aliases. | Deferred: an alias adds a second name for one call; the docs say "roll back to a snapshot" |
| DX-22 | Minor | Models, SDKs | The server `CloneRecord.PercentComplete` (CloneRecord.cs:107) is absent from all three SDK models. Progress and result names differ from backups (DX naming table). | Add `PercentComplete`. Settle on one vocabulary for progress and counters. | Fixed (`PercentComplete`) |
| DX-23 | Minor | REST clone | A live clone takes the implicit snapshot, which stalls writers, before the new container's name is validated (SnapshotService.cs:810-835). `KeepSnapshot` on a snapshot clone is silently ignored (SnapshotService.cs:848). | Validate the name first. Refuse `KeepSnapshot` on the snapshot route, or document that it is ignored. | Fixed |
| DX-24 | Minor | Settings | `Snapshots.StaleJobSeconds` has no env var and no `PUT` field (SnapshotSettings.cs:101; SettingsManager.cs:221-226), and is missing from the plan's settings table. The `PEPPERX_SNAPSHOTS_` prefix differs from `PEPPERX_BACKUP_` (SettingsManager.cs:219-220). `CloneCopyBatchSize` also sizes rollback and restore batches. | Add `PEPPERX_SNAPSHOTS_STALE_JOB_SECONDS` and `SnapshotsStaleJobSeconds`. Record the prefix rule. Consider renaming the batch setting to `CopyBatchSize`. | Fixed (`StaleJobSeconds`). Rename deferred; SNAPSHOTS.md says `CloneCopyBatchSize` also sizes rollback and restore |
| DX-25 | Minor | MCP | `pepperx_snapshot_objects` (McpProtocolHandler.cs:723) does not follow the `_list` / `_enumerate` pattern. | Rename to `pepperx_snapshot_object_list`. | Fixed |
| DX-26 | Minor | REST schedules | `PUT .../snapshot-schedules/{name}` always answers 200 (SnapshotRoutes.cs:282), so a caller cannot tell create from replace. | Answer 201 on create. | Fixed |
| DX-27 | Minor | REST | After a container is deleted and re-created, a name lookup prefers the current container's snapshot. An earlier container's snapshot of the same name is reachable only by id, and several earlier containers with that name are ambiguous (SnapshotService.cs:305-320). | Document the rule. Consider 409 on ambiguity. | Documented in SNAPSHOTS.md's limits |
| DX-28 | Minor | REST HEAD | `HEAD` turns only not-found into a bodiless 404. `SnapshotNotReady` (409) writes a JSON body on a HEAD (SnapshotRoutes.cs:561-570). | Catch every `PepperXException` on HEAD. | Fixed |
| DX-29 | Minor | Plan | The plan text is behind the build: `.../objects/{key}` was built as `/object?key=`, schedules have `PUT` only, and clone state is at `GET .../clone`, not on `GET /v1.0/containers/{name}`. The build is the better design in each case. | Fold into the plan's API surface and Clones sections (SN19.4). | Fixed in the plan |
| DX-30 | Minor | S3 | `ListObjectVersions`, `GetObjectTagging` and `GetObjectAttributes` with a snapshot are 405 (S3ProtocolHandler.Snapshots.cs:70), though the snapshot holds versions and tags. The doc example `?snapshot=nightly-2026-12-19` (S3_COMPATIBILITY.md) does not match scheduled names (`nightly-20261219-020000`). | Allow the read-only version and tag operations, or document the 405. Fix the example. | Documented in S3_COMPATIBILITY.md, example fixed |
| DX-31 | Minor | Errors | `SnapshotNotReady` does not separate Failed (delete it and take another; show `Error`) from Capturing (wait). `SnapshotsDisabled` does not say how to enable snapshots. `SnapshotLimitReached` could mention raising the setting. The clone error "see the node log" points at a log the caller cannot read. The `maxResults` message quotes 2147483647. The `containers` message has a grammar slip. | Reword as in the [errors table](#errors-and-messages). | Fixed |

The findings describe 65174cb2, the commit reviewed; the Status column says what was done since (2026-12-20). No Blocker is
open, and DX-05 is the one Major deferred whole.

Summary: 2 Blockers (DX-01, DX-02), 13 Majors (DX-03 to DX-15), 16 Minors (DX-16 to DX-31).
