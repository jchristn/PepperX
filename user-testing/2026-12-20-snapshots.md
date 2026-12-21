# Simulated user testing: container snapshots and clones, 2026-12-20

Item SN17.3. A first-time user with only the documentation follows `docs/SNAPSHOTS.md` from the top, on a Durable and on
a Memory node, and then runs the snapshot examples of `docs/S3_COMPATIBILITY.md`, `docs/RESP_COMPATIBILITY.md`, and the
three SDK READMEs. The second run of the DX findings is in
[2026-12-20-snapshots-dx.md](2026-12-20-snapshots-dx.md#re-run-2026-12-20).

## Summary

- **Every journey can be completed from the documents**, in both modes. Every command block of SNAPSHOTS.md answered as
  its text says when run in order, except one that uses a snapshot deleted earlier (SNU-06).
- **Findings:** 0 Blocker, 2 Major, 8 Minor. IDs are SNU-01 to SNU-10.
- **Major:** a clone refused with `503` leaves an empty container that blocks the retry (SNU-01), and a client that times
  out stops a rollback or restore half way without a trace (SNU-02).
- No run lost an object without saying so, apart from what SNU-02 describes.

## Setup

- `SIMULATED_USER_TESTING.md`, which describes the method, is not in the repository. The form follows the earlier
  reports in this folder.
- Commit `2d0e45c4`, server and storage node built in Release. macOS (arm64), .NET SDK 10.0.403, Node.js 24.21,
  Python 3.14.
- Durable: two controllers (REST on 21000 and 21100) on one PostgreSQL database, with three storage nodes. Memory: one
  node (REST on 21200), and at times a second with a low memory limit. All were processes on 127.0.0.1.
- SDKs 0.6.0 packed from the branch and installed from a local NuGet feed, an npm tarball, and pip. Also curl,
  redis-py, boto3, `@aws-sdk/client-s3`, and AWSSDK.S3. S3 clients used the local nodes with dummy credentials.
- In the commands only host and port were changed. Source was read only to find causes.
- The machine was heavily loaded by other work (load average 30 to 77). Durations say nothing about normal speed.

## Journeys

| Journey | Durable | Memory | Notes |
|---|---|---|---|
| Quick start of SNAPSHOTS.md: snapshot, list, read, S3 and RESP read, clone, lineage, rollback, undo, delete, space | Pass | Pass | SNU-06 |
| Rollback preview, then the rollback | Pass | Pass | The preview changed nothing. After the rollback it still lists changes (SNU-04) |
| Undo a rollback through the safety snapshot | Pass | Pass | |
| Selective restore: `Keys`, `KeysBase64`, `Prefix`, `All`, `Overwrite` false, `TargetContainer` | Pass | Pass | A missing key is counted in `NotFound` |
| Structured values, keys that are not UTF-8, expired keys | Pass | Pass | |
| Versioned container: rollback, and a clone with its history | Pass | Pass | |
| Snapshot of a deleted container: list, read, clone, restore | Pass | Pass | Rollback is refused, as documented |
| Clone of a live container and of a snapshot | Pass | Pass | SNU-01, SNU-03, SNU-05 |
| Schedules, keep rules, and their preview | Pass | Pass | The preview named exactly the snapshot that the next run deleted |
| Expiry | Pass | Pass | Also during a rollback, restore, and clone; see the DX report |
| Errors for names, expiry, limits, cron, keep rules, selectors | Pass | Pass | Each says what is allowed |
| Settings: ranges, `MaxPerContainer`, `Enabled` false | Pass | Pass | Reads, deletes, and schedule changes go on when disabled |
| Environment variables outside the range | Not run | Pass | Clamped, as documented |
| `507 InsufficientStorage` | Does not apply | Pass | Nothing was evicted. The same name can be used again after raising the limit |
| `409 ClusterUpgradeRequired` | Pass | Does not apply | Provoked with a row of an 0.5.0 node in the test database |
| Controller killed during a clone | Pass | Not run | `Failed` after `StaleJobSeconds`; SNU-05 |
| S3 examples: curl, boto3, JavaScript, C# | Pass | Pass | Run literally. Writes are `405` and name the snapshot |
| RESP table and transcript | Pass | Pass | |
| Events over WebSocket (Python) | Pass | Pass | Created, rolled back, deleted, clone created, clone ready |
| README examples: Python, JavaScript | Pass | Pass | |
| README example: C# | Pass | **Failed once** | SNU-03 |

## Findings in detail

### SNU-01, Major: a clone refused with 503 leaves a container behind, and the retry fails

With two of three storage nodes stopped, the policy cannot accept a write:

```text
POST .../strict/snapshots/s/clone {"Name":"cl503b"}   503 StorageUnavailable "... Nothing was stored. Retry, and check GET /v1.0/admin/storage/health."
GET  .../cl503b                                       200, an empty container
GET  .../cl503b/clone                                 404 "Container 'cl503b' was not made by a clone."
POST .../strict/snapshots/s/clone {"Name":"cl503b"}   409 "Container 'cl503b' already exists; a clone is always a new container."
```

The message says that nothing was stored and to retry. The retry can never work, and nothing says that the container is
a leftover. It happens for a clone of a live container too. `PUT /v1.0/containers` leaves a container in the same way.

Cause: `ContainerService.CreateAsync` adds the row before it writes the manifest
(`src/PepperX.Core/Services/ContainerService.cs:135-137`), and does not remove it when the write fails. The clone
cleans up its snapshot but not the container (`src/PepperX.Core/Services/SnapshotService.cs:949-960`).

### SNU-02, Major: a client that times out stops a rollback or restore half way, and nothing records it

The SDKs give up after 100 seconds by default. A Durable container had 6000 changed objects and 200 new ones:

```text
client.rollback_snapshot(c, "s")            ReadTimeout after 100 s
objects at the value of the snapshot        1844 of 6000
objects at the live value                   4156 of 6000
```

The rollback did not go on, and the server log has only the line of the safety snapshot. On a Memory node with 100,000
objects and a client that gave up after 0.6 s, a restore stopped at 30,538 keys, also without a log line or an event.
A clone, by contrast, went on to `Ready`.

After a rollback the safety snapshot is a way back, if the user finds it. A restore takes none. SNAPSHOTS.md:419 says
only that a rollback "runs in the request". Lines 477-478 say of a clone that it goes on when the client gives up, so
a reader expects the same here.

Cause: the token of the request ends the loops (`SnapshotService.cs:692, 733, 880`), and the log line and the event come
only at the end. Possible change: finish regardless of the client, or log and publish the partial result. In any case,
document it and advise a longer timeout.

## Findings

`SnapshotService.cs` and `ContainerService.cs` are in `src/PepperX.Core/Services`.

| ID | Severity | Surface | Finding | Recommendation | Decision | Item |
|---|---|---|---|---|---|---|
| SNU-01 | Major | Clones, Durable | A clone refused with `503 StorageUnavailable` leaves an empty container of that name, so the advised retry is `409` (`ContainerService.cs:135-137`, `SnapshotService.cs:949-960`) | Remove the container when its creation fails | Fixed: the container is removed when its creation fails (T-SNP-70) | SN17 |
| SNU-02 | Major | Rollback, restore, SDKs | A client that gives up, by default after 100 s in the SDKs, leaves a container half rolled back or restored, with no log line and no record (`SnapshotService.cs:692, 733, 880`; `docs/SNAPSHOTS.md:419`) | Finish without the client, or record the partial result; document it | Fixed: the server finishes a rollback or restore that a client gave up on, and logs one that stops part way (T-SNP-71, and by hand on both modes). Documented | SN17 |
| SNU-03 | Minor | Clones, SDKs | Deleting the snapshot right after the clone is `Ready` can be `409 CloneInProgress`: 8 of 60 tries in Memory mode, 0 of 25 on Durable. The C# README example (`sdk/csharp/README.md:706-716`) threw because of it. The record becomes `Ready` before the hold is released (`SnapshotService.cs:1941` and `1961-1965`) | Release the snapshot before the state becomes `Ready` | Fixed: the snapshot is released before the record says that the copy ended (T-SNP-72) | SN17 |
| SNU-04 | Minor | Rollback | After a rollback, the preview still lists the same keys to restore, although their values are equal, and a second rollback writes them again. So the preview cannot confirm a rollback. The comparison uses the identifier and version of the object, not its content (`SnapshotService.cs:1612-1617`) | Compare the checksum as well, or say so in the document | Fixed for strings, which are compared by content (T-SNP-71). A structured value cannot be told from its row, so it is still listed; SNAPSHOTS.md says so | SN17 |
| SNU-05 | Minor | Clones | When the controller stops during a clone of a live container, the clone becomes `Failed`, but its implicit snapshot stays `Ready` without expiry. The normal end deletes it (`SnapshotService.cs:1965`), the cleanup does not (`1250-1259`) | Delete it there too | Fixed (T-SNP-72) | SN17 |
| SNU-06 | Minor | SNAPSHOTS.md | The restore example (`:452`) uses `before-migration`, which step 7 deleted (`:240`), so it is `404` for a reader who starts at the top | Use another snapshot, or say to take one | Fixed | SN17 |
| SNU-07 | Minor | SNAPSHOTS.md | Examples differ from the answers. The clone shows `"Error": null` (`:187`) and lineage `"ClonedFrom": null` (`:199`), which the API leaves out. The clone lacks `PercentComplete`, and the rollback lacks `DryRun` and `ChangesTruncated` (`:205-228`) | Paste real answers. `docs/REST_API.md` shows `null` in its clone record too | Fixed | SN17 |
| SNU-08 | Minor | REST_API.md | `:2113` says that the `Error` of a failed clone says to delete the container and clone again. The record no longer does; only the message of `409 CloneFailed` does | Correct the text | Fixed | SN17 |
| SNU-09 | Minor | SNAPSHOTS.md | It does not say that a schedule name must start with a letter or digit. `-n` is refused with a clear message | Add the rule, which REST_API.md has | Fixed | SN17 |
| SNU-10 | Minor | SDK READMEs | The Python and JavaScript READMEs do not mention the previews of a rollback and of a schedule. The C# README has them only in its table (`sdk/csharp/README.md:731, 742`) | Add an example to each | Fixed | SN17 |

## Not checked

- Warden in front of a node, TLS, access keys, and the compose stacks.
- The snapshot tools of MCP.
- Real S3, and S3 clients other than the four named.
- What a rebuild of the database makes of snapshots.
- A clone with a storage file that cannot be read. Failed clones were provoked with a memory limit instead.
- Speed.
- For SNU-02: the event of an abandoned rollback on Durable, and the timeout itself with the C# and JavaScript SDKs.
  Their default of 100 s was read, not waited for.
