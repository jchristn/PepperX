# Simulated user testing: developer experience of container snapshots and clones, 2026-12-20

Items SN21 and SN22.6. A developer who did not write the code does the DX tasks from the shipped documents alone,
provokes the documented errors, and judges each message. The diagrams of `docs/ARCHITECTURE.md` and `README.md` are
compared with the compose files.

## Summary

- **Every task can be completed from the documents**, on a Durable and on a Memory controller, with every client that
  was tried.
- **Findings:** 2 Blocker, 7 Major, 15 Minor. The Blockers did not come from the tasks. They appeared when the
  documented `CloneInProgress` refusal was tested with a second controller, and then with a rollback in place of a
  clone.
- **Both Blockers have one cause.** The jobs that read a snapshot page by page take an empty page as the end. If the
  snapshot is deleted or expires meanwhile, a rollback deletes live keys that it should keep, and a clone or restore
  stops early. All report success.
- **Most messages are good.** They name the thing, the limit, and the next step. The weak ones are listed under
  [Errors](#errors).
- **Diagrams:** all 12 Mermaid blocks parse, and the 11 of ARCHITECTURE.md also render. Nothing in them is wrong. Some
  services and ports are only in the text beside them (DXV-24).

## Setup

- macOS 26.6 (arm64), .NET SDK 10.0.403, Node.js 24.21, Python 3.14.8, newman 6.2.3. Commit `cfa1e80e`, server and
  storage node built in Release.
- SDKs 0.6.0 packed from the branch and installed as a user would: a local NuGet feed, an npm tarball, and a pip
  install in a virtualenv. Other clients: curl, redis-cli, boto3 1.45.5, `@aws-sdk/client-s3` 3.1194.0, AWSSDK.S3 4,
  redis-py 8.2.1, ioredis 6.2.0, StackExchange.Redis 2.
- One Durable controller (REST on 28000) with a database of its own, and one Memory controller (REST on 29000), as
  processes on 127.0.0.1. For DXV-01 and DXV-02 the Durable controller was changed into a cluster as STORAGE.md
  describes: one separate storage node and two controllers (28000 and 27000) on the same database. That procedure
  worked as written.
- S3 went only to these controllers, with dummy credentials. No compose stack was started, and no speed was measured.
- Source was read only after something had gone wrong, to find the line to change.

## Tasks

| Task | curl | C# | JavaScript | Python | Other |
|---|---|---|---|---|---|
| 1. Take a snapshot, page its objects, read one, roll back | Pass | Pass | Pass | Pass | Postman: pass, see below |
| 2. Read a snapshot over S3, with the header and the query parameter | Pass (query) | Pass (header, AWSSDK.S3) | Pass | Pass (boto3) | |
| 3. `PEPPERX.SNAPSHOT.SELECT`, and the refusal of a write | | Pass (StackExchange.Redis) | Pass (ioredis) | Pass (redis-py) | redis-cli: pass |
| 4. Snapshot and clone events over WebSocket | | Pass | Pass | Pass | |
| Clones with wait helpers, lineage, space | Pass | Pass | Pass | Pass | WebSocket, MCP: pass |
| Selective restore, undo of a rollback | Pass | Pass | Pass | Pass | Restore on WebSocket and MCP: pass |
| Schedules with keep rules | Pass | Pass | Pass | Pass | Reads on WebSocket and MCP: pass |

Each row was run against both controllers with the same result.

**The walk-through of SNAPSHOTS.md.** Every curl command was run in order, with only the port changed. Each answered
as documented:

```text
POST .../reports/snapshots {"Name":"before-migration", ...}                    201, State Ready
GET  .../snapshots/before-migration/object?key=2026/a.txt                      200, hello
POST .../snapshots/before-migration/rollback {"SafetySnapshotName":"pre-rollback"}  200, KeysRestored 2, KeysDeleted 1
POST .../snapshots/pre-rollback/rollback {"PreserveCurrent":false}             200; a.txt is "changed" again, b.txt is 404, c.txt is "new"
```

**Task 1 in the SDKs.** `MaxResults` 3 gave three pages. A missing key gives null. Undoing a rollback through its
safety snapshot restored the earlier state. A selective restore counted the missing key in `NotFound` and, with
`Overwrite` false, skipped existing keys. `WaitForClone`, `waitForClone`, and `wait_for_clone` returned when the clone
was `Ready`. A schedule of `* * * * *` with `KeepLast` 2 ran about 10 seconds after each minute, and only the two
newest snapshots stayed.

**Task 2.** The boto3 example of S3_COMPATIBILITY.md runs as written. A presigned URL with `&snapshot=` appended
works. For JavaScript and C# there is no example. A middleware (JavaScript) and `BeforeRequestEvent` (C#) had to be
worked out (DXV-22).

**Task 3.**

```text
PEPPERX.SNAPSHOT.SELECT reports before-migration      OK
SET 2026/a.txt x       (error) READONLY You can't write against a read only snapshot. Use PEPPERX.SNAPSHOT.SELECT NONE to return to live data.
PEPPERX.SNAPSHOT.SELECT NONE                          OK
```

**Task 4.** `SnapshotCreated`, `SnapshotDeleted`, `SnapshotRolledBack`, `CloneCreated`, `CloneReady`, and
`CloneFailed` arrived with `SnapshotId` and, where documented, `SizeBytes`.

**WebSocket and MCP.** The 13 snapshot, clone, lineage, space, and schedule operations of each protocol were called,
with their errors. Statuses are the same in both modes. Rollback and changes to schedules are not offered on either,
as documented.

**Postman.** `newman run ... --folder Snapshots` alone fails 64 assertions, all `404`, because the container does not
exist. With Health, Containers, and Objects before it: 73 requests, 154 assertions, 0 failed on Durable. On Memory: 31
requests, 75 assertions, 0 failed, but everything after the first Snapshots request is skipped (DXV-07).

## Findings in detail

### DXV-01, Blocker: a rollback deletes live keys when its snapshot disappears, and reports success

Tried: roll a container with 6000 objects back to a snapshot that is identical to it, and delete the snapshot while
the rollback runs. Nothing should change. The delete is not refused; it answers `204`, on the same controller too.

```bash
curl -X POST $A/containers/t-rb1/snapshots/d1/rollback -d '{"SafetySnapshotName":"safe"}' &      # all defaults otherwise
curl -X DELETE $A/containers/t-rb1/snapshots/d1                                                  # 204, once "safe" is Ready
```

| Run | Answer of the rollback | Live objects after |
|---|---|---|
| Durable, default options | `KeysDeleted` 5000, `KeysUnchanged` 0, `Failed` 0, `Succeeded` true, `Warnings` [] | 1000 of 6000 |
| Durable, `PreserveCurrent` false | `KeysDeleted` 4000, `Succeeded` true | 2000 of 6000, no way back |
| Memory, `PreserveCurrent` false | `KeysDeleted` 58000, `Succeeded` true | 2000 of 60000, no way back |
| Durable, deleted during the second pass | `KeysUnchanged` 500, `KeysRestored` 0, `Succeeded` true | 6000, but only 500 were compared |
| Durable, nobody deletes: `ExpiresUtc` passes and maintenance removes the snapshot | `KeysUnchanged` 1000, `Succeeded` true | 6000, but only 1000 were compared |
| Restore with `All` into a new container, snapshot deleted | `KeysRestored` 500, `Succeeded` true | 500 of 6000 |

With the default options the safety snapshot can bring the keys back, if the caller notices.

Cause: pass 1 deletes each live key that `ReadEntriesOfKeysAsync` does not find in the snapshot
(`SnapshotService.cs:658-689`), and entries of a deleted snapshot are never found. Pass 2 and restore end at the first
empty page (`SnapshotService.cs:697-698`, `833`). The guard `IsInUse` (`SnapshotService.cs:1536`) knows clones only.

Change: hold the snapshot for the length of a rollback or restore, in the database, so that every controller refuses
the delete and maintenance skips it. In addition, read the snapshot row together with every page and stop with an
error when it is gone, before anything is deleted.

### DXV-02, Blocker: a clone is `Ready` with part of the data when another controller deletes or expires the snapshot

SNAPSHOTS.md:487-489 says that such a snapshot cannot be deleted (`409 CloneInProgress`) and that maintenance does not
expire it. This holds only on the controller that copies.

```text
POST 28000 .../big/snapshots/x1/clone {"Name":"xclone1"}      202
DELETE 28000 .../big/snapshots/x1                             409 CloneInProgress
DELETE 27000 .../big/snapshots/x1                             204
GET 28000 .../xclone1/clone     State Ready, TotalObjects 6000, CopiedObjects 500, FailedObjects 0, PercentComplete 100, no Error
wait_for_clone("xclone1")       returns, state READY
```

It happened in 2 of 2 runs with a delete. It also needs no delete: with `ExpiresUtc` a few seconds ahead, the janitor
of the other controller expired the snapshot during the copy in 3 of 3 runs that were read out (470, 4530, and 4420 of
6000 copied, all `Ready`). The default stack has three controllers behind a load balancer, so a delete reaches a
different controller most of the time.

Cause: `_CopyingFrom` (`SnapshotService.cs:82`, `928`, `1536-1540`) is a dictionary in the memory of one process. The
copy ends at an empty page (`SnapshotService.cs:1709`) and never compares `CopiedObjects` with `TotalObjects`
(`1757`).

Change: decide from the `clones` table, which already has the snapshot and the state `Copying`. Make a copy that ends
short `Failed`.

### DXV-03, Major: misspelled members are ignored on the snapshot, clone, and schedule routes

```text
POST .../typo/snapshots/s/restore {"All":true,"TargetContianer":"typo-copy"}
200 {"TargetContainer":"typo","KeysRestored":1, ... "Succeeded":true}
```

The live object `LIVE` became `old`, the value of the snapshot. No safety snapshot is taken for a restore. The same
happens with `"overwrite":false`, because names are case-sensitive, and with `SnapshotRestore` over WebSocket.
`{"RetentionDay":7}` keeps a snapshot forever, and `{"Cron":"@daily","KeepDialy":7}` creates a schedule that keeps
everything. Misspelled query parameters (`knd`, `prefx`) are ignored as well. This is the nearest to a Blocker among
the Major findings.

Expected: the refusal of the storage routes,
`StorageNode: unknown member; use StorageNodeId, OlderThanHours, Confirm.` MCP refuses already.

Change: put `[JsonUnmappedMemberHandling(Disallow)]` on the snapshot, clone, and schedule requests in
`src/PepperX.Core/Requests`, which `StrictJson` (`src/PepperX.Core/Serialization/StrictJson.cs:16`) then checks, and
make `Bind` in `WebsocketProtocolHandler.cs:566, 595` check it too.

### DXV-04, Major: `Range` is ignored on a REST read of a string in a snapshot

REST_API.md:1927 says that `Range` works as on a live read. On an object of 300000 bytes, in both modes:

```text
curl -H 'Range: bytes=0-99' '.../typo/object?key=r.bin'                    206, 100 bytes, Content-Range: bytes 0-99/300000
curl -H 'Range: bytes=0-99' '.../typo/snapshots/r/object?key=r.bin'        200, 300000 bytes
```

A client that resumes a download appends the whole object. A start past the end is `200` too, where `416` is expected.
S3 answers `206` correctly. Cause: the range is parsed at `SnapshotRoutes.cs:526` and used for structured values only;
`551-552` always sends everything.

### DXV-05, Major: deleting a snapshot during its capture shows a PostgreSQL error to the creator

```text
409 {"Error":"Conflict","Message":"The snapshot of container 'big' could not be captured: 23503: insert or update on table "snapshot_entries"
violates foreign key constraint "snapshot_entries_snapshot_id_fkey" DETAIL: Detail redacted as it may contain sensitive data. Specify
'Include Error Detail' in the connection string to include this information.","StatusCode":409}
```

It depends on timing. In one series of ten deletes, 0.02 to 0.5 seconds after the create, it came once; six creates
were `404 SnapshotNotFound`, which names an identifier that the creator never saw, and three finished first. It was
seen once before in a separate run. The delete is `204` every time. The text comes from `SnapshotService.cs:286`.
Change: "The snapshot was deleted while it was taken; take another.", for both outcomes.

### DXV-06, Major: in Memory mode a snapshot can be `Ready` without its search indexes, and nothing says so

Tried: a container with an index, a script that runs for 9.5 seconds, `MaxCaptureStallMs` 10000, and a snapshot during
the script. The snapshot is `201 Ready`. Its clone is `Ready` and a restore has no `Warnings`, but `FT.SEARCH` on the
clone is `Index not found: idx`. The only trace is a line in the server log. SNAPSHOTS.md:505-514 promises the indexes
and has no such exception.

Cause: `ExportSearchCatalogAsync` (`SnapshotService.cs:1387-1400`) waits 5 seconds for the script and then swallows
the failure. Change: fail the capture, or keep a warning on the snapshot and the clone. Durable mode was not affected
in the same test.

### DXV-07, Major: the Postman collection says that Memory mode has no snapshots

`postman/PepperX.postman_collection.json:15724` says "Durable mode only: a Memory-mode node answers 409
NotSupportedInMode", with a saved example of that answer at `15831`. `postman/README.md:82` says that the requests
after the first are skipped. Memory mode answers all of them (see [Tasks](#tasks)). The Warden collection says the
same at `349` and `5460`. Change: correct the texts and remove the skip.

### DXV-08, Major: the S3 refusal of a write to a snapshot does not mention the snapshot

`PutObject` with `x-pepperx-snapshot` is `405 MethodNotAllowed`: "The specified method is not allowed against this
resource." boto3, the JavaScript SDK, and AWSSDK.S3 show just this. The header is normally set once for a client, by a
hook, so the developer sees a write that worked yesterday refused without a reason. Source:
`S3ProtocolHandler.Snapshots.cs:72`. Change: "Snapshot 'x' is read-only; leave out x-pepperx-snapshot (or ?snapshot=)
to write to the live bucket.", as RESP does.

### DXV-09, Major: Memory mode does not time out as documented, and its message counts attempts that were not made

SNAPSHOTS.md:628-630 says that a capture that cannot enter is not retried and answers `409 Conflict`, and that
`CaptureAttempts` does not apply. With a script holding the container, `MaxCaptureStallMs` 50, and `CaptureAttempts`
2:

```text
503 CaptureTimeout, Retry-After: 2, after 5.1 seconds
Writers to container 'reports' did not pause within Snapshots.MaxCaptureStallMs (50 ms) after 2 attempt(s); try again, or raise Snapshots.MaxCaptureStallMs.
```

A client written from the document handles the wrong status. The gate is tried once (`MemorySnapshotMethods.cs:188`),
and the 5 seconds are the search catalog read before it (`SnapshotService.cs:259`), which the setting does not limit.
Change: document `503 CaptureTimeout`, leave the attempts out of the message (`SnapshotService.cs:283-284`), and limit
the catalog read too.

## Errors

"Good" says what is wrong and what to do. "Fair" leaves the second part to the reader. "Poor" does not help. Where
nothing else is said, REST was used and both modes answer the same.

| Error | How provoked | Message | Verdict |
|---|---|---|---|
| `SnapshotNotFound` 404 | Unknown name | `Container 'reports' has no snapshot named 'nosnap'. List its snapshots with GET /v1.0/containers/reports/snapshots.` | Good |
| `SnapshotNotFound` 404 | Unknown identifier | `No snapshot has identifier 'snp_nope'; list snapshots with GET /v1.0/snapshots.` | Good |
| `SnapshotNotReady` 409 | Read a snapshot whose capture failed; one still `Capturing` | `Snapshot 'busy2' is Failed; only a ready snapshot can be read or used. It failed (...); delete it and take another.` For `Capturing` it says to wait | Good |
| `SnapshotLimitReached` 409 | `MaxPerContainer` 6 with 6 snapshots | `Container 'reports' has 6 snapshot(s), the most Snapshots.MaxPerContainer allows; delete one first, or raise ...` Also in `LastError` of a schedule | Good |
| `SnapshotsDisabled` | `Snapshots.Enabled` false | Names the setting. Reads go on, as documented | Good |
| `CaptureTimeout` 503 | A long script, stall limit 50 ms | See DXV-09. `Retry-After: 2` | Good in Durable, fair in Memory |
| `Conflict` 409 | Name in use, for a create or a safety snapshot | `Container 'reports' already has a snapshot named 'e1'; delete it or choose another name.` | Good |
| `Conflict` 409 | Clone to an existing name | `Container 'reports' already exists; a clone is always a new container.` | Good |
| `Conflict` 409 | Delete during the capture (Durable) | PostgreSQL text | Poor, DXV-05 |
| `CloneInProgress` 409 | Delete during the copy, same controller | `Snapshot 'x1' is being copied into a clone; delete it when the copy finishes.` | Good, but not given by another controller (DXV-02) |
| `CloneFailed` | An object of the snapshot made unreadable on the storage node | `1 object(s) could not be copied, among them lost (...); delete the container and clone again.` In the clone record, the event, and the SDK exceptions | Good, wording in DXV-19 |
| Clone whose controller died | Controller killed during the copy | `The node copying it stopped; delete the container and clone again.` Set after `StaleJobSeconds` | Good |
| `ClusterUpgradeRequired` | A row of an 0.5.0 controller added to the test database | `Node 'nod_fakeold' runs PepperX 0.5.0, older than 0.6.0; upgrade every node before taking a snapshot.` | Good |
| `InsufficientStorage` 507 | Memory limit too low for the copies | Names the memory limit. Nothing was evicted | Good |
| `NotFound` 404 | Key that the snapshot lacks | `Snapshot 'e1' of container 'reports' does not hold key 'zz' (or it has expired).` | Good |
| `NotFound` 404 | Clone record of an ordinary container; unknown schedule; unknown container | `Container 'reports' was not made by a clone.` / `... has no snapshot schedule 'zz'; list its schedules with ...` / `Container 'nope' was not found.` | Good |
| `MethodNotAllowed` 405 | `versionId` of a delete marker, on REST, WebSocket, MCP, S3 | `Version '...' is a delete marker, which has no content.` MCP: `That version is a delete marker, which has no content.` | Good |
| `PreconditionFailed` 412, and 304 | `If-Match`, `If-None-Match` | `At least one of the pre-conditions you specified did not hold: If-Match.` | Good |
| `BadRequest` 400 | Names, both expiries, past expiry, retention range, no selector, more than 1000 keys, base64, paging, tokens | For example `Name Keys, KeysBase64, or Prefix, or set All to restore every object; to make the container match the snapshot, roll back instead.` | Good |
| `BadRequest` 400 | Schedules: 6 fields, hour 25, keep rule 0, name mismatch | For example `The hour field takes 0 to 23; '25' is not.` | Good |
| `BadRequest` 400 | Rollback to a snapshot of an earlier container of that name | Says to restore it with `POST .../restore` | Good |
| `BadRequest` 400 | Wrong JSON type, or an unknown enum value in a body | ``The JSON value could not be converted to System.Nullable`1[System.Int32]. Path: $.RetentionDays ...`` | Poor, DXV-13 |
| None, 200 | Misspelled members | | Poor, DXV-03 |
| S3 `NoSuchKey`, `NoSuchVersion`, `InvalidArgument`, `InvalidObjectState` 403 | Unknown snapshot, key, or version; bad value; snapshot not ready | The REST texts | Good |
| S3 `MethodNotAllowed` 405 | A write that names a snapshot | Generic text | Poor, DXV-08 |
| RESP `READONLY` | Write in a snapshot session | See task 3 | Good |
| RESP refusals | `MULTI`, `WATCH`, `EVAL`, `TS.MGET`, `FT.*`, syntax, arity, select inside `MULTI`, snapshot not ready | As documented | Good |
| RESP, unknown snapshot | `PEPPERX.SNAPSHOT.SELECT reports nosnap` | Without the documented advice to list the snapshots | Fair, DXV-12 |
| MCP inline limit | Read a string of 9 MB | `Object exceeds the MCP inline limit; read it via the REST API.` | Good |

**Not provoked:** RESP `-ERR snapshots are not available on this node` (`RESP_COMPATIBILITY.md:265`). Both modes keep
snapshots, so no configuration that starts gives this answer.

## Diagrams (SN22.6)

The compose files were resolved with `docker compose config`, all profiles included, and compared with the Mermaid
blocks in both directions: services, replicas, published and container ports, volumes, zones, and databases, and the
origins in the two Switchboard configurations.

| Diagram | Compared with | Result |
|---|---|---|
| ARCHITECTURE.md, Memory | `compose.memory.yaml` | Services and volumes agree. The published telemetry ports (4327, 4328, 9091, 3201, 3101) are in the text only |
| ARCHITECTURE.md, Durable single | `compose.single.yaml` | Agrees for controller, PostgreSQL, dashboard, ports, `storage-data`, `postgres-data`. The five telemetry services, their four volumes, and port 3021 are in the text only |
| ARCHITECTURE.md, Durable scale-out | `compose.yaml`, `switchboard/sb.json` | Agrees: 6 storage nodes with their zones and volumes, 10 published ports, both databases |
| ARCHITECTURE.md, behind Warden | `compose.warden.yaml`, `warden/edge/sb.json` | Agrees for the deployment. Ports 9090 and 3200 on 127.0.0.1 and the `bench` profile (2 services, 2 volumes) are in the text only |
| ARCHITECTURE.md, Memory behind Warden | None ships, and the text says so | Nothing to compare |
| README.md | `compose.yaml` | Agrees, as a simplified picture without ports |

Nothing is drawn that a compose file does not have. Snapshots add no service, port, or volume, as the text says. The
settings files that the controllers mount have the ports and drivers that are drawn. `mermaid` parsed all 12 blocks,
and mermaid-cli rendered the 11 of ARCHITECTURE.md.

## Findings

`SnapshotService.cs` is in `src/PepperX.Core/Services`, `SnapshotRoutes.cs` in `src/PepperX.Server/Api/Rest`.

| ID | Severity | Surface | Finding | Recommendation | Decision | Item |
|---|---|---|---|---|---|---|
| DXV-01 | Blocker | Rollback, restore | If the snapshot is deleted or expires while a rollback runs, live keys that the snapshot held are deleted, and `Succeeded` is true. A restore stops early in the same way. Both modes, one controller is enough (`SnapshotService.cs:658-698, 833, 1536`) | Hold the snapshot during the operation, across controllers, and stop with an error if it is gone | Fixed before this report, in the build it did not have: a rollback or restore holds its snapshot in the database, and stops with an error if it is gone (T-SNP-42, T-SNP-43) | SN21 |
| DXV-02 | Blocker | Clones, cluster | Another controller can delete or expire a snapshot that is being cloned. The clone ends `Ready` at 100 percent with part of the objects (`SnapshotService.cs:82, 1536-1540, 1709, 1757`; contradicts `docs/SNAPSHOTS.md:487-489`) | Check the `clones` table, and end a short copy as `Failed` | Fixed the same way (T-SNP-44) | SN21 |
| DXV-03 | Major | REST, WebSocket | Misspelled members are ignored, so a restore can overwrite the live container instead of filling a new one (`SnapshotRoutes.cs:217-335`, `WebsocketProtocolHandler.cs:566, 595`) | Refuse them as the storage routes do | Fixed: unknown members are refused with their name and the ones there are (T-SNP-62) | SN21 |
| DXV-04 | Major | REST | `Range` on a string in a snapshot is ignored: `200` and the whole object (`SnapshotRoutes.cs:526, 551-552`; contradicts `docs/REST_API.md:1927`) | Answer `206` and `416` as on a live read | Fixed (T-SNP-62) | SN21 |
| DXV-05 | Major | REST, Durable | Deleting a snapshot during its capture gives the creator a PostgreSQL foreign key error (`SnapshotService.cs:286`) | Say that it was deleted while it was taken | Fixed, for both outcomes (T-SNP-48) | SN21 |
| DXV-06 | Major | Memory mode, search | A snapshot is `Ready` without its search catalog after a long script, and only the server log says so (`SnapshotService.cs:1387-1400`) | Fail the capture, or put a warning on the snapshot and clone | Fixed: the capture fails instead (T-MSN-10) | SN21 |
| DXV-07 | Major | Postman | The Snapshots folder says that Memory mode refuses snapshots, and skips itself there (`postman/PepperX.postman_collection.json:15724, 15831`; `postman/README.md:82`; `postman/PepperX.Warden.postman_collection.json:349, 5460`) | Correct the texts and run the folder in both modes | Fixed | SN21 |
| DXV-08 | Major | S3 | The `405` for a write that names a snapshot does not mention the snapshot (`src/PepperX.Server/Api/S3/S3ProtocolHandler.Snapshots.cs:72`) | Name the snapshot, the header, and the query parameter | Fixed (T-SNP-63) | SN21 |
| DXV-09 | Major | Memory mode, docs | A capture that cannot enter is `503 CaptureTimeout`, not the documented `409 Conflict`; the message counts attempts that were not made, and it takes 5 seconds whatever the limit is (`docs/SNAPSHOTS.md:628-630`; `SnapshotService.cs:259, 283-284`) | Correct the document and the message, and limit the catalog read | Fixed: document, message, and limit (T-MSN-10) | SN21 |
| DXV-10 | Minor | Docs, settings | `docs/SNAPSHOTS.md:575` says that a value out of range is clamped. This is so for environment variables, but `PUT /v1.0/admin/settings` refuses it with `400` and the range | Say which does what | Fixed | SN21 |
| DXV-11 | Minor | S3 docs | `HeadBucket` that names a snapshot which is not ready is `403`. `docs/S3_COMPATIBILITY.md:253` and `docs/S3_API.md:1541` say `404` | Correct both | Fixed | SN21 |
| DXV-12 | Minor | RESP | The reply for an unknown snapshot lacks "List its snapshots with GET ...", which `docs/RESP_COMPATIBILITY.md:263` shows. Line 264 lacks the advice that the reply for a snapshot that is not ready does give | Make replies and table agree | Fixed in the table; a REST route is no help in a RESP reply | SN21 |
| DXV-13 | Minor | REST, WebSocket, MCP | Wrong JSON types and enum values give parser text: ``System.Nullable`1[System.Int32]``, `String value 'Foo' is not valid for enum type SnapshotKindEnum`. The query form of `kind` lists the values | Name the member and what it takes | Fixed, with DXV-03 | SN21 |
| DXV-14 | Minor | Memory mode | A bad token for the object list ends in `(Parameter 'token')` (`src/PepperX.Core/Database/Memory/Implementations/MemorySnapshotMethods.cs:949`) | Leave the parameter name out | Fixed | SN21 |
| DXV-15 | Minor | Schedules | `0 0 31 2 *` is accepted with `201`. It has no `NextRunUtc` and never runs | Refuse a cron expression without a next time | Fixed: refused with `400` (T-SNP-62) | SN21 |
| DXV-16 | Minor | Clones, rollback | A live clone or rollback that is refused with `503` leaves a `Failed` snapshot (`clone-busyclone3-...`, or the safety snapshot). Each retry of a clone adds one (`SnapshotService.cs:891`) | Remove a failed implicit snapshot | Fixed, for safety snapshots too (T-SNP-48) | SN21 |
| DXV-17 | Minor | Clones | `PercentComplete` counts failed objects: a `Failed` clone with 2 of 3 objects shows 100 (`src/PepperX.Core/Models/CloneRecord.cs:113`) | Count copied objects only | Fixed | SN21 |
| DXV-18 | Minor | Postman | "List snapshots (maxResults over 1000 is read as 1000)" is described as "refused, not clamped" (`postman/PepperX.postman_collection.json:16223, 16267`). The description of the restore request does not say that everything needs `All` | Correct both | Fixed | SN21 |
| DXV-19 | Minor | Clones, SDKs | The error of a failed clone says "delete the container and clone again" twice, and in Python it ends in two full stops | Say it once | Fixed | SN21 |
| DXV-20 | Minor | SDK docs | `sdk/README.md:9-11` gives version 0.5.0; the packages are 0.6.0. The lists of event types under change notifications (`sdk/csharp/README.md:372`, `sdk/js/README.md:833`, `sdk/python/README.md:275`) leave out the snapshot and clone events | Update them | Fixed (the version was already 0.6.0) | SN21 |
| DXV-21 | Minor | REST docs | The example record shows fields such as `Error`, `Description`, and `ExclusiveBytes` as `null` (`docs/SNAPSHOTS.md:104-118`). The API leaves them out | Leave them out, or say so | Fixed | SN21 |
| DXV-22 | Minor | S3 docs | Only boto3 has an example of setting the snapshot header (`docs/S3_COMPATIBILITY.md:245`) | Add the JavaScript middleware and the C# event | Fixed | SN21 |
| DXV-23 | Minor | Postman | The Snapshots folder needs Containers and Objects to have run. Alone it fails 64 assertions, and nothing says why | Say so in its description | Fixed | SN21 |
| DXV-24 | Minor | Architecture docs | The telemetry services of the single stack, the published telemetry ports of the Memory and Warden stacks, and the `bench` profile are in the text but not in the diagrams (`docs/ARCHITECTURE.md:150-300`) | Add the ports and the telemetry box, or accept the text as enough | Fixed: ports, the telemetry box, and the bench profile are drawn | SN21 |

## Not checked

- The compose stacks themselves. They were read and resolved, not started.
- Warden in front of a controller, except for the texts of its Postman collection.
- What a rebuild (`rehydrate`) makes of snapshots.
- AWS SDKs other than the three named, and streaming of very large snapshots.

## Re-run, 2026-12-20

Item SN21.3. Each original failure was tried again by someone who wrote neither the code nor the fixes, on commit
`2d0e45c4`. "D" is Durable, with two controllers on one database and three storage nodes. "M" is one Memory node. The
machine was heavily loaded, so durations mean little. The walk-through of the documents is in
[2026-12-20-snapshots.md](2026-12-20-snapshots.md).

**Result.** Both Blockers are fixed: no attempt lost an object. DXV-07 is **not fixed**. DXV-03 and DXV-13 are fixed
for what they described, with small remains (DXV-25, DXV-26). The others are fixed.

| ID | How it was tried again | Result |
|---|---|---|
| DXV-01 | See [below](#attempts-to-lose-data): deletes, expiry, a keep rule, and a lost database session during rollbacks and restores | Fixed. Live objects complete after every run |
| DXV-02 | The same during clones, from the same and from the other controller | Fixed. The delete is `409 CloneInProgress`, or the clone ends `Failed` |
| DXV-03 | An unknown member in every snapshot, clone, rollback, restore, schedule, preview, and enumerate body over REST; six operations over WebSocket. All methods of the three SDKs with every field set, D and M | Fixed: `400` with the member and the choices, nothing changed. The bodies of the SDKs are accepted. Remains: DXV-25 |
| DXV-04 | Normal, open-ended, clipped, past the end, and empty object, D and M | Fixed: `206`, and `416` with `bytes */300` |
| DXV-05 | Deletes at 0 to 0.15 s after the create, 42 on D from both controllers, and a series on M | Fixed: "Snapshot 'X' was deleted while it was being taken; take another." No PostgreSQL text |
| DXV-06 | Index, a script of about 8 s, limit 10000 ms, D and M | Fixed: M fails the capture, and no `Ready` snapshot lacked its index. On D the snapshot and the index in its clone are complete. The message of M is wrong: DXV-27 |
| DXV-07 | newman with Health, Containers, Objects, Snapshots, D and M; texts of both collections read | **Not fixed.** The texts are right, but on M only 4 of the 44 requests of the Snapshots folder run. See below. Fixed after this run: all run on M now (newman: 74 requests, 160 assertions, no failure, none skipped) |
| DXV-08 | `PutObject` with the header | Fixed: names the snapshot, header, and parameter |
| DXV-09 | A script holds the container, limit 50 ms, 2 attempts, M and D | Fixed: `503` after 0.1 s on M, `Retry-After: 2`, no attempts in the text of M |
| DXV-10 | Values out of range by `PUT` and by environment variable | Fixed: `400` with the range, and clamped, as the document says |
| DXV-11 | `HeadBucket` with an unknown snapshot, and on M with a failed one | Fixed: `404` and `403`, as documented |
| DXV-12 | Unknown snapshot over RESP, D and M | Fixed: table and reply agree |
| DXV-13 | Wrong types and enum values, D and M | Fixed: "KeepLast must be a whole number." Remains: DXV-26 |
| DXV-14 | `continuationToken=zzz` on the object list, M | Fixed: "The continuation token is not valid." |
| DXV-15 | `0 0 31 2 *` | Fixed: `400` |
| DXV-16 | Live clone and rollback during a script, D and M | Fixed: no failed snapshot and no container left |
| DXV-17 | A clone that ran out of memory, M: 171 of 2000 copied | Fixed: `PercentComplete` 8.6 |
| DXV-18 | Text read | Fixed |
| DXV-19 | The same failed clone through the Python SDK | Fixed: the advice comes once, with one full stop. C# and JavaScript not tried |
| DXV-20 | READMEs read | Fixed |
| DXV-21 | Text compared with the answer | Fixed for the snapshot. The clone example still has `null` (SNU-07 in the other report) |
| DXV-22 | Both examples run as written, D and M | Fixed |
| DXV-23 | Text read | Fixed |
| DXV-24 | `docs/ARCHITECTURE.md` read | Fixed: ports, telemetry boxes, and the bench profile are drawn. Not rendered |

### Attempts to lose data

After each run the live objects were counted, and in the runs with changes their values were read as well.

| Attempt | Where | Outcome |
|---|---|---|
| Constant deletes by name and identifier during a rollback, a restore into a new container and into itself, and a clone | D with 6000 objects: work on one controller, deletes on the same or the other, both ways. M with 60,000 and 100,000 | Every delete `409` until the end, then `204`. All objects there |
| The delete comes before the work | D, M | The work is `404`. Nothing changed |
| The snapshot expires during the work | D: rollback on each controller, restore, and clone, 6000 objects, up to 116 s past the expiry. M: rollback | Work complete, 6000 of 6000. The snapshot is expired afterwards |
| Rollback with real changes (half of the objects changed, 300 added), with constant deletes | D 3000 objects, from the other controller; M 60,000 | Every object has the value of the snapshot, and the 300 are gone |
| A keep rule (`KeepLast` 1) runs twice during a rollback to the snapshot it should prune | D 3000 | The snapshot is skipped, a newer one is pruned, the rollback is complete |
| The PostgreSQL session that holds the snapshot is ended, then the snapshot is deleted on the other controller | D 6000: rollback, restore, clone | The delete is `204`. The work stops with `409` "was deleted while it was being read, so the operation stopped part way", or the clone is `Failed`. Live container 6000 of 6000 |
| Snapshots, their source, and the safety snapshot deleted after a rollback, an undo, and a clone | D 400 | Every value readable, no lost files |

### DXV-07 again

```text
newman run postman/PepperX.postman_collection.json --folder Health --folder Containers --folder Objects --folder Snapshots
Durable   75 requests, 154 assertions, 0 failed
Memory    33 requests,  75 assertions, 0 failed
```

On Memory only 4 of the 44 requests of the Snapshots folder were sent. The other 40 still begin with
`if (pm.variables.get('serverMode') === 'Memory') { pm.execution.skipRequest(); }`, the first at
`postman/PepperX.postman_collection.json:15831`. The run looks good because skipped requests are no failures. The
snapshot that it takes stays, because the cleanup is skipped too. In a copy without these lines the folder worked on
Memory. The failures left there came from the edit itself and from a container that already existed. The change is to
remove the lines. The Warden collection parses, and its texts are right; it was not run.

### The two previews

`POST .../rollback/preview` and `POST .../snapshot-schedules/{name}/preview` were called with an unknown snapshot, an
unknown container, a deleted container, a failed snapshot, `GET`, malformed JSON, unknown members, wrong types, a bad
name, and a bad cron expression. They answer `404`, `409`, or `400` with a fitting text, except as in DXV-26 and
DXV-31. Object count, versions, delete markers, `LastUpdateUtc`, snapshots, and schedules of the container were the
same before and after, in both modes.

### New findings

`SnapshotService.cs` is in `src/PepperX.Core/Services`.

| ID | Severity | Surface | Finding | Recommendation | Decision | Item |
|---|---|---|---|---|---|---|
| DXV-25 | Minor | WebSocket, REST | Some misspellings are still ignored: `{"Cuont":1}` in `SnapshotObjectRead` returns the whole value (`src/PepperX.Server/Api/Websockets/WebsocketProtocolHandler.cs:1163`), and so are the query parameters `knd` and `prefx`. `Container` and `Containers` are accepted without effect by `POST /v1.0/containers/{c}/snapshots/enumerate` | Refuse them. These are reads, so nothing is damaged | Left: the read and the query parameters behave as on every other route of the API, and OpenAPI says that `Containers` applies to the node-wide list | SN21 |
| DXV-26 | Minor | REST | A body that is an array or malformed still gives parser text: `The JSON value could not be converted to PepperX.Core.Requests.SnapshotScheduleRequest. Path: $ ...`. The check leaves these to the parser (`src/PepperX.Core/Serialization/StrictJson.cs:38-41, 44`) | Say that the body must be a JSON object | Fixed | SN21 |
| DXV-27 | Minor | Memory mode | With `MaxCaptureStallMs` 10000, a capture during a long script fails after 5.0 s and says "for more than 10000 ms". `Scripting.BusyReplyThresholdMs` (5000) ends it first (`SnapshotService.cs:1511-1514`) | Wait for the full limit, or name the other setting | Fixed: the message names the other setting | SN21 |
| DXV-28 | Minor | Cluster | Each rollback, restore, clone, and preview keeps one database connection for its whole length (`src/PepperX.Core/Database/Postgresql/Implementations/PostgresqlSnapshotMethods.cs:275-294`). With 150 previews at once on 6000 objects, 83 were `500 InternalError` "The connection pool has been exhausted", and a plain `GET` took 14 s. 30 at once worked | Limit how many run at once, and answer `503` above that | Fixed: at most a quarter of `Database.MaxPoolSize` run at once and the rest wait; 150 previews at once all answer `200` | SN21 |
| DXV-29 | Minor | Cluster, log | While one controller works on an expired snapshot, the other writes the warning "could not delete expired snapshot" on every maintenance pass (`SnapshotService.cs:1237-1240`) | Skip it silently, as on the same controller | Fixed | SN21 |
| DXV-30 | Minor | REST, live reads | `docs/REST_API.md:1927` says that `Range` works on a snapshot as on a live read. The snapshot is right and the live read is not: a start past the end is `206` with `bytes 999-998/300` on D, and `400` "Specified argument was out of the range" on M (`src/PepperX.Server/Api/Rest/ObjectRoutes.cs:390`) | Answer `416` on live reads too | Fixed | SN21 |
| DXV-31 | Minor | REST | The rollback preview ignores any body, even malformed JSON. The document says that it takes none, but a user who sends the body of a rollback is not told that it has no effect | Refuse a body, or say that it is ignored | Left: the body has no effect, and the documentation says so | SN21 |
| DXV-32 | Minor | Rollback | When the container is deleted during a rollback, the rollback answers `200` with `Succeeded` true, in both modes. No data came back, and a new container of that name kept its 50 objects | Check at the end that the container is still there | Fixed: `404` at the end | SN21 |
| DXV-33 | Minor | Postman | The two preview requests have no test and no description (`postman/PepperX.postman_collection.json:17050, 17908`), and no description in the Warden collection (`postman/PepperX.Warden.postman_collection.json:6139, 6610`) | Add both | Fixed | SN21 |

### Not checked in this run

- A container recreated under the same name while the rollback still runs. The delete of the container took as long as
  the rollback, so that moment was not reached.
- Durable containers with more than 6000 objects.
- Two controllers on different machines, and a network that is cut between them.
- An unreadable storage file in a clone.
- A rebuild, the compose stacks, Warden, and MCP.
- Once, both controllers got timeouts from PostgreSQL for about a minute. The reason was not found. The database was
  shared with other work.
