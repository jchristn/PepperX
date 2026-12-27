# Background jobs, schedules, and liveness loops

PepperX runs its background work on one job framework (archive/FILE_PROTOCOLS_PLAN.md F27). A **job** is a durable unit of background work of
some **kind**, done in idempotent steps by workers on any controller. A **schedule** is recurring work: it enqueues an ordinary job of
its kind at an interval or on a cron expression, once for the whole cluster. A **liveness loop** is one of the few short-period loops
that stay hosted services on each controller; each reports its health and its last tick.

All finite background work of a controller is a job or a schedule: backups, clones, deletes, folder renames, cleanup, retention,
compaction. This page describes the framework, the kinds and schedules, the settings, the metrics, and what an operator sees.
The admin API is in [REST_API.md](REST_API.md#jobs), [WEBSOCKETS_API.md](WEBSOCKETS_API.md), and [MCP_API.md](MCP_API.md); the node
dashboard has a Jobs page.

## Jobs

A job has:

| Field | Meaning |
|---|---|
| `Id` | `job_...` (data protection jobs keep their own IDs) |
| `Kind` | The kind, from the kind registry (`GET /v1.0/admin/jobs/kinds`) |
| `State` | `Queued`, `Running`, `Completed`, `Failed`, or `Cancelled` |
| `Priority` | Lower runs first among due jobs of a kind |
| `TenantId`, `ContainerId`, `ContainerName`, `ObjectId`, `NodeId` | What the job is about, where the kind has a scope |
| `Payload` | The kind's own parameters and results, as a JSON object |
| `Cursor` | Where the next step starts (base64), saved with every step |
| `Unit`, `UnitsDone`, `UnitsTotal`, `BytesDone`, `BytesTotal`, `Progress` | Generic progress |
| `OwnerNodeId`, `LeaseExpiresUtc`, `LeaseEpoch` | The controller running it, until when, and how many times it was claimed |
| `Attempts`, `NextAttemptUtc`, `Error`, `ErrorCode` | Failures in a row, when it is due, and the last failure |
| `ParentJobId`, `ScheduleId`, `PurposeKey` | The job it belongs to, the schedule that enqueued it, and its deduplication key |
| `CancelRequested`, `Cancellable` | Whether a cancel was asked for, and whether the kind allows one |

### How a job runs

1. **Claim.** One loop on each controller (`jobs.dispatcher`) asks every `Jobs.PollMs` which kinds have due jobs and wakes their
   workers. A worker claims the most urgent due job of its kind (`priority`, then age) with `FOR UPDATE SKIP LOCKED`, sets itself
   as the owner with a lease of `Jobs.LeaseSeconds`, and increments the job's **lease epoch**.
2. **Steps.** The kind's handler runs one step: an idempotent batch that starts at the saved cursor. The step's results (new cursor,
   units and bytes done, payload) are saved in one statement that also renews the lease. A step that writes data of its own (a
   `Rename` batch) saves its cursor in the same transaction as the data.
3. **Fencing.** Every write a worker makes to its job names the job, the owner, and the lease epoch of its claim. A worker whose lease
   lapsed and was taken over still has the old epoch, so its late writes change nothing: the step is refused and the worker drops the
   job. The transactions in which a step changes data check the lease too, so a controller that was only paused cannot delete or
   write anything after another one took its job over. While a step runs, the worker renews the lease every third of `Jobs.LeaseSeconds`; if a renewal is refused the step is
   cancelled.
4. **End.** A step says what comes next:
   - `More`: run the next step.
   - `Done`: the job is `Completed`.
   - `Wait`: queue the job again, due after a delay (a deferred delete whose object is still open).
   - `Busy`: run the step again after a short pause (a rename batch that met a folder being changed).
   - `Failed`: the job is `Failed` at once, because trying again cannot help.
   - `Lost`: the job is not this worker's any more.
5. **Failure.** A step that throws counts an attempt. The job is queued again, due after `Jobs.BackoffBaseSeconds` doubled for each
   earlier attempt, at most `Jobs.BackoffMaxSeconds`. After `Jobs.MaxAttempts` failures in a row it is `Failed` and keeps its cursor
   and last error until an operator retries it. A retry resets the attempts and continues from the cursor.
6. **Restart recovery and takeover.**
   - A controller that restarts releases the jobs it held at once, so it, or any controller, picks them up without waiting for the
     leases.
   - A controller that stops for good stops renewing. After `Jobs.LeaseSeconds` any controller claims its jobs and continues from the
     last saved cursor.
   - A job always finishes once some controller runs workers for its kind.
7. **Cancel.** For a kind that allows it, a cancel ends a queued or failed job at once. A running job ends after the step in hand.
   Kinds that would leave their work half done cannot be cancelled (the table below says which). A cleanup pass that is one step
   completes.
8. **Dedupe.** A job created with a purpose key is the only open (`Queued`, `Running`, or `Failed`) job of its kind with that key.
   Creating another returns the open one, so a schedule never enqueues a second run while one is open and a folder that moves again
   updates its open rename job.
9. **Retention.** Completed and cancelled jobs are removed `Jobs.RetentionHours` after they end; `Failed` jobs stay until retried.
   A schedule's run that found nothing to do is removed after an hour.
10. **Work a request waits for.** A container delete, a backup, a restore, or a snapshot's rollback or restore runs as a job on the controller that got the request,
    created already claimed, so the caller waits for the work and for no poll. If that controller dies, another one finishes the
    job. A client that disconnects does not stop it: cancel the job instead. A second request for the same work waits for the open
    job, and runs it at once if it was waiting to be tried again.

### Storage

- **Durable mode.** Jobs are rows of `storage_jobs`, the table the data protection jobs (Repair, Drain, Reprotect, Rebalance,
  OrphanPurge) already used. Migration 29 added the generic columns (`tenant_id`, `object_id`, `payload`, `cursor_key`, `unit`,
  `units_done`, `units_total`, `purpose_key`, `cancel_requested`, `lease_epoch`, `schedule_id`), widened `kind`, and added the indexes
  for claims, scopes, and purpose keys. The data protection jobs keep their own columns, rules, and routes
  (`/v1.0/admin/storage/jobs`); the jobs API lists and reads them too, and hands their cancel and retry to the storage job rules.
- **Memory mode.** The same jobs, leases, fencing, purpose keys, backoff, and schedules are kept in process memory and go with the
  process.

### Kinds

| Kind | Scope | Unit | Cancellable | What it does |
|---|---|---|---|---|
| `Rename` | container, folder's object ID | keys | no | Rewrites the stored keys under a renamed folder (F25). Durable mode only: Memory mode renames in place. [STORAGE.md](STORAGE.md#folder-renames-and-rename-jobs) |
| `FileDelete` | container | names | yes | Deletes files and folders with everything in them. [FILESYSTEM_API.md](FILESYSTEM_API.md#deleting-folders-and-many-files) |
| `DeferredDelete` | container, object ID | objects | no | Frees an object unlinked while a file client held it open, once no live handle holds it (F26). [STORAGE.md](STORAGE.md#unlink-while-open) |
| `ExpirySweep` | none | objects | yes | One pass of the expiry sweep: expired objects, hash fields, set members, and time series samples outside retention. Durable mode only. |
| `Backup` | container, or none | objects | yes | Takes a backup. [BACKUPS.md](BACKUPS.md) |
| `Restore` | none | objects | yes | Restores a backup's objects into containers |
| `BackupDelete` | container, or none | extents | no | Frees the export and the extents of a deleted backup |
| `Clone` | the new container | objects | yes | Copies a snapshot into a new container. Not retried: delete the container and clone again. [SNAPSHOTS.md](SNAPSHOTS.md) |
| `SnapshotRollback` | container and snapshot | keys | no | Makes a container match one of its snapshots. Not retried: ask for the rollback again. [SNAPSHOTS.md](SNAPSHOTS.md#rollback) |
| `SnapshotRestore` | the target container | objects | yes | Restores a snapshot's objects into a container. Not retried: ask for the restore again. [SNAPSHOTS.md](SNAPSHOTS.md#selective-restore) |
| `SnapshotDelete` | container | extents | no | Frees the manifest and the extents of a deleted snapshot |
| `ContainerDelete` | container | objects | yes | Deletes a container's objects, versions, and uploads, then the container |
| `TombstoneSweep` | container, or none for all | extents | no | Destroys deleted extents: after `FLUSHDB` and `FLUSHALL`, and what a stopped controller left |
| `ShardDelete` | none | shards | no | Deletes the shards of destroyed extents from their storage nodes |
| `Compaction` | object ID, or none for the scan | files | yes | Rewrites a file's many small pieces as few large ones. [STORAGE.md](STORAGE.md) |
| `StorageHealth` | none | reads | yes | Reads whether every extent is safe, once for the cluster |
| `ClusterCleanup` | none | records | yes | Clears what stopped controllers leave: read leases, their own records, file protocol state |
| `HistoryPrune` | none | records | yes | Deletes request history past `RequestHistory.RetentionDays` |
| `MultipartExpiry` | none | uploads | yes | Deletes multipart uploads nobody completed, and staged parts without an upload |
| `ExtentCleanup` | none | extents | yes | Destroys the content of writes that never committed, and retained content nothing refers to |
| `UnreferencedFiles` | none | files | yes | Counts extents without a database row. Deletes nothing |
| `BackupRetention` | none | backups | yes | Deletes expired backups |
| `SnapshotSchedule` | container | snapshots | yes | Takes the snapshot a snapshot schedule asks for and applies its keep rules |
| `SnapshotMaintenance` | none | snapshots | yes | Starts due snapshot schedules, deletes expired snapshots, and measures `ExclusiveBytes` |
| `SnapshotManifests` | none | snapshots | yes | Writes the manifest of each snapshot that has none in the current format, once. [SNAPSHOTS.md](SNAPSHOTS.md#rebuilding-from-storage) |
| `VersionRetention` | none | versions | yes | Deletes the versions that containers' retention settings no longer keep. [VERSIONING.md](VERSIONING.md) |
| `ManifestPass` | none | records | yes | Writes queued manifest records to storage |
| `StructuredSnapshotPickup` | none | values | yes | Writes the storage copies of structured values that a stopped controller did not write |
| `AnalyticsRetention` | none | records | yes | Deletes analytics data past its retention |
| `Repair`, `Drain`, `Reprotect`, `Rebalance`, `OrphanPurge` | storage | extents | by the storage job rules | Data protection work. [STORAGE.md](STORAGE.md) |

How each kind fills its fields:

- **`Rename`.**
  - Created by the rename's own transaction.
  - `PurposeKey` is the folder's object ID.
  - `Payload`:
    - `OldPrefixBase64` and `NewPrefixBase64`: the prefixes;
    - `Moves`: how many times the folder moved while the job was open;
    - `Rewritten` and `Batches`: the rows rewritten and the batches run.
  - `UnitsDone` counts the names visited.
- **`DeferredDelete`.**
  - Created when the object is unlinked (in Durable mode by a trigger on `fs_deferred_deletes`).
  - Completed when the object is freed, by whatever frees it: the last close, the job's own step, or the container's delete.
  - `Payload`: `KeyBase64` (the name it had) and `SizeBytes`.
  - Each step frees the object if no live handle holds it, and otherwise waits `Files.DeferredDeleteIntervalSeconds`.
- **`ExpirySweep`.** `Payload.Expired` is the number of objects the pass reclaimed.
- **`Backup`, `Restore`, `Clone`.** The backup's, restore's, or clone's own record and routes stay what a client reads; their
  progress comes from the job. `Payload` names the backup or the source snapshot. A restore keeps the counts of what it has done
  there.
- **`SnapshotRollback`, `SnapshotRestore`.** The routes answer when the job ends, as they did before it was one.
  - `Payload`: `Container`, `SnapshotId`, `Snapshot` (its name), `Result` (the answer's counts and warnings so far), and
    `NotLinked` (names of hard-linked files that were passed over, base64). A restore also has `Overwrite`, `TargetCreated`, and
    `KeysBase64` or `PrefixBase64`.
  - `UnitsDone` counts the keys deleted and restored; a key is counted in the transaction that changes it.
  - `PurposeKey` of a rollback is the container's and the snapshot's identifiers: asking again while it is open waits for it. A
    restore has none: every request is a job of its own.
- **`FileDelete`.** `Payload`: `Entries` (what was asked for, each with its path, `ObjectId`, and `Folder`), `Failed`, and `Failures` (the
  first 100 names that were left, and why). The controller that takes the call starts the job.
- **`ContainerDelete`.** `Payload`: `Container` (its name) and `Force`. A delete without `Force` that is taken over after somebody
  wrote to the container ends `Failed` and deletes nothing.
- **`SnapshotSchedule`.** `Payload`: `Schedule` and `Name`, the snapshot's name, so that there is one snapshot however often the run is
  taken over. `Error` says why a run was refused (a limit, a setting). At most one run of a schedule is open.
- **`StorageHealth`.** `Payload.Health` is the answer of `GET /v1.0/admin/storage/health`, and `Seconds` what it cost.
- **`UnreferencedFiles`.** `Payload`: `Files` and `Bytes`.

## Schedules

A schedule enqueues ordinary jobs of its kind. It has:
- a name and a kind;
- either an interval (`IntervalSeconds`) or a five-field UTC cron expression (`Cron`);
- `Enabled`;
- the next and last run, the last run's job and result, and when that run ended;
- counters: `Runs` (enqueued), `Failures` (runs that ended `Failed`) and `Skipped` (due while the last run was still open).

**Firing once for the cluster.** Every controller's scheduler looks at the schedules every `Jobs.SchedulerIntervalMs`. To fire a due
schedule, a controller moves its next run forward with a compare-and-set on the next run it read, and in the same transaction inserts
the run with the purpose key `schedule:{id}`. A controller that loses the compare-and-set does nothing. A run that is still open makes
the insert return the open run, and the firing counts as skipped. If the open run is `Failed`, it is queued again, so a run that
failed for good does not end its schedule. So a schedule fires once per due time, however many controllers
there are.

**Defaults and overrides.**
- **Defaults.** A schedule's interval or cron expression and its enabled flag come from settings, and every controller writes them at
  startup.
- **Overrides.** An operator's change (`PUT /v1.0/admin/jobs/schedules/{idOrName}`) is an override: it is kept across restarts and
  setting changes until the schedule is reset (`{"Reset": true}`).
- **Run now.** `POST .../run` enqueues a run at once, even for a disabled schedule, and leaves the next run where it was.

**Cron expressions** have five fields, all in UTC:
- the fields are minute (0-59), hour (0-23), day of month (1-31), month (1-12), and day of week (0-7, where 0 and 7 are Sunday);
- each field is `*`, a number, a range `a-b`, any of those with a step `/n`, or a comma-separated list of them;
- when both day fields are restricted, a day that matches either one matches.

| Schedule | Kind | Default | Settings |
|---|---|---|---|
| `expiry-sweep` | `ExpirySweep` | every 10 seconds, enabled | `Expiry.SweepIntervalSeconds`, `Expiry.SweeperEnabled` |
| `cluster-cleanup` | `ClusterCleanup` | every 60 seconds | `Cluster.JanitorIntervalSeconds` |
| `history-prune` | `HistoryPrune` | every 60 seconds | `Cluster.JanitorIntervalSeconds` |
| `multipart-expiry` | `MultipartExpiry` | every 60 seconds | `Cluster.JanitorIntervalSeconds` |
| `analytics-retention` | `AnalyticsRetention` | every 60 seconds | `Cluster.JanitorIntervalSeconds` |
| `snapshot-maintenance` | `SnapshotMaintenance` | every 60 seconds | `Cluster.JanitorIntervalSeconds` |
| `snapshot-manifests` | `SnapshotManifests` | every 300 seconds, Durable mode | none |
| `backup-retention` | `BackupRetention` | every 60 seconds, Durable mode | `Cluster.JanitorIntervalSeconds` |
| `extent-cleanup` | `ExtentCleanup` | every 60 seconds, Durable mode | `Cluster.JanitorIntervalSeconds` |
| `tombstone-sweep` | `TombstoneSweep` | every 60 seconds | `Cluster.JanitorIntervalSeconds` |
| `shard-delete` | `ShardDelete` | every 60 seconds, Durable mode | none |
| `unreferenced-files` | `UnreferencedFiles` | every hour, Durable mode | none |
| `version-retention` | `VersionRetention` | every 300 seconds | `Storage.VersionRetentionSweepIntervalSeconds` |
| `manifest-pass` | `ManifestPass` | every 5 seconds, Durable mode | `Storage.StructuredSnapshotDelaySeconds` |
| `structured-snapshot-pickup` | `StructuredSnapshotPickup` | every 30 seconds, Durable mode | none |
| `compaction-scan` | `Compaction` | every hour | `Files.CompactionMaxBytesPerSecond` (0 turns it off) |
| `storage-health` | `StorageHealth` | every 30 seconds, Durable mode | `Telemetry.Enabled` |

Container snapshot schedules are not in this list: they belong to their container ([SNAPSHOTS.md](SNAPSHOTS.md)), and
`snapshot-maintenance` starts a `SnapshotSchedule` job for each that is due.

## Liveness loops

Some work must run on every controller at a short period and cannot wait for a job claim: keeping a lease, firing schedules, or passing
on events. These loops stay hosted services. Each registers with the controller's liveness registry with its expected interval and reports every tick.

A loop's state is:
- `Healthy`;
- `Degraded`: its last tick failed, or no tick came for two intervals;
- `Stalled`: no tick for three intervals;
- `Stopped`.

A loop that waits for events, such as a listener for notifications, has no interval (`ExpectedIntervalMs` is 0). It is `Healthy`
however long nothing comes, and `Degraded` from a failure until it works again.

`GET /v1.0/admin/jobs/liveness` lists the loops of the controller that answers.

| Loop | Interval | What it does |
|---|---|---|
| `jobs.dispatcher` | `Jobs.PollMs` | Looks for due jobs of every kind and wakes their workers |
| `jobs.scheduler` | `Jobs.SchedulerIntervalMs` | Fires due schedules |
| `jobs.monitor` | `Jobs.SummaryIntervalSeconds` | Reads the job summary for metrics and removes finished jobs past their retention |
| `node.heartbeat` | `Cluster.HeartbeatIntervalSeconds` | Records that this controller is alive |
| `janitor.node` | `Cluster.JanitorIntervalSeconds` | Clears this controller's abandoned writes and refreshes the gauges it reports |
| `settings.watch`, `settings.listener` | 30 seconds; events | Apply the settings of the cluster |
| `files.handle-lease`, `files.state-lease` | a third of `Files.LockLeaseSeconds` | Renew this controller's leases on file handles and on NFS and SMB state |
| `files.write-back` | from `Files.WriteBackMaxAgeMs` | Commits written file data that is old enough |
| `files.state-listener`, `smb.refresh` | events; from the lock lease | Hear of SMB opens and of recalled NFS delegations elsewhere, while SMB or NFS is used; load shares and accounts again, while SMB is |
| `compaction.queue` | from `Files.WriteBackMaxAgeMs` | Waits until files written in pieces are quiet, then has them compacted |
| `snapshot.writer` | from `Storage.StructuredSnapshotDelaySeconds` | Writes the storage copies of structured values this controller changed |
| `storage.probe`, `storage.listener` | `Storage.Distributed.StorageNodeHealthIntervalSeconds`; events | Ask storage nodes how they are; hear of changes |
| `storage.plan`, `storage.work`, `storage.renew` | fixed; events; fixed | Plan and carry out data protection jobs, and renew their leases |
| `storage.shard-delete`, `storage.health` | events; 30 seconds | Start shard deletes; refresh the storage health metrics |
| `events.sender`, `events.listener` | events | Object events between controllers |
| `files.folder-times` | events | Moves the times of folders whose names the object protocols change |
| `smb.change-feed` | events | Tells SMB clients that watch folders of changes made elsewhere. Only while SMB is used |
| `pubsub.sender`, `pubsub.listener`, `blocking.sender`, `blocking.listener`, `scripts.listener`, `resp.keyspace-notifier` | events | RESP messages, wake-ups, scripts, and notifications between controllers |
| `blocking.poll` | fixed | Looks again for waiting commands whose wake-up was lost |
| `memory.active-expiry`, `memory.evictor` | `Storage.Memory.ActiveExpiryIntervalMs`; events | Memory mode: remove expired keys, and make room |
| `analytics.flush`, `analytics.sampler`, `telemetry.monitor` | `Analytics.FlushIntervalSeconds`; `Analytics.SampleIntervalSeconds`; 5 seconds | Write analytics and count for the metrics |
| `rest.request-history`, `websocket.senders` | events | Record REST requests; send to WebSocket clients |

## Settings

Every setting can also be changed with `PUT /v1.0/settings` and set with the environment variable shown.

| Setting | Default | Range | Applies | Variable |
|---|---|---|---|---|
| `Jobs.LeaseSeconds` | 30 | 5 to 600 | yes, to the next claim | `PEPPERX_JOBS_LEASE_SECONDS` |
| `Jobs.PollMs` | 1000 | 100 to 60000; how often a controller looks for due jobs, with one query for all kinds | yes | `PEPPERX_JOBS_POLL_MS` |
| `Jobs.MaxAttempts` | 10 | 1 to 100 failures in a row before a job is `Failed` | yes | `PEPPERX_JOBS_MAX_ATTEMPTS` |
| `Jobs.BackoffBaseSeconds` | 5 | 1 to 3600; delay after the first failure, doubled after each | yes | `PEPPERX_JOBS_BACKOFF_BASE_SECONDS` |
| `Jobs.BackoffMaxSeconds` | 300 | 1 to 86400; at least `BackoffBaseSeconds` | yes | `PEPPERX_JOBS_BACKOFF_MAX_SECONDS` |
| `Jobs.RetentionHours` | 168 | 1 to 8760 | yes | `PEPPERX_JOBS_RETENTION_HOURS` |
| `Jobs.SchedulerIntervalMs` | 1000 | 250 to 60000 | yes | `PEPPERX_JOBS_SCHEDULER_INTERVAL_MS` |
| `Jobs.SummaryIntervalSeconds` | 5 | 1 to 3600 | yes | `PEPPERX_JOBS_SUMMARY_INTERVAL_SECONDS` |
| `Files.RenameWorkers` | 2 | 0 to 16 `Rename` workers on this controller | no, restart | `PEPPERX_FILES_RENAME_WORKERS` |
| `Files.DeferredDeleteWorkers` | 1 | 0 to 16 `DeferredDelete` workers on this controller | no, restart | `PEPPERX_FILES_DEFERRED_DELETE_WORKERS` |

A kind with 0 workers on a controller runs elsewhere. The other kinds have one worker on each controller.

## Metrics

| Metric | Type | Tags | Meaning |
|---|---|---|---|
| `pepperx_jobs_queued` | gauge | `pepperx_kind` | Queued jobs in the cluster |
| `pepperx_jobs_running` | gauge | `pepperx_kind` | Running jobs in the cluster |
| `pepperx_jobs_failed` | gauge | `pepperx_kind` | Failed jobs waiting for a retry |
| `pepperx_jobs_pending` | gauge | `pepperx_kind` | Open jobs: queued, running, and failed |
| `pepperx_jobs_lag` | gauge, seconds | `pepperx_kind` | Age of the oldest open job |
| `pepperx_jobs_units_per_second` | gauge | `pepperx_kind` | Units this controller's workers did per second recently |
| `pepperx_jobs_units` | counter | `pepperx_kind` | Units this controller's workers did |
| `pepperx_jobs_steps` | counter | `pepperx_kind`, `pepperx_status` | Steps by outcome: `more`, `done`, `wait`, `busy`, `lost`, `error`, `cancelled` |
| `pepperx_jobs_schedule_runs` | counter | `pepperx_schedule`, `pepperx_status` | Firings this controller won: `enqueued`, `skipped`, `retried` (its last run had failed for good) |
| `pepperx_liveness_seconds_since_tick` | gauge, seconds | `pepperx_loop` | Seconds since each liveness loop with an interval last ticked |

**What to watch for.**
- A `lag` that grows while `units_per_second` is 0 means no controller runs workers for the kind, or every step fails. The job's
  `Error` says why.
- `failed` above 0 needs a retry once the cause is fixed.
- A liveness loop whose `seconds_since_tick` exceeds three intervals is stalled.

## Work that is not a job

- **Destroying the content of one replaced or deleted object** happens in the request, or right behind it. The `tombstone-sweep`,
  `extent-cleanup`, and `shard-delete` schedules do what a stopped controller left.
- **Cleaning up a write while PostgreSQL is away** is kept in memory, since a job would need PostgreSQL. `extent-cleanup` is the
  backstop.
- **Repairs, drains, and rebalancing** are jobs with their own planner and rules ([STORAGE.md](STORAGE.md)).
- **Scrubs** run on each storage node, which has no database and scrubs also while no controller is up. Their progress is in the
  storage health.
- **Taking a snapshot, and the preview of a rollback,** happen in the request. A capture whose controller stopped is marked `Failed`
  after `Snapshots.StaleJobSeconds`.

## Upgrading

- A backup that an older version was taking when it stopped has no job. It is marked `Failed` after
  `Backups.StaleCreatingSeconds`; a clone or a capture after `Snapshots.StaleJobSeconds`. Start it again.
- A container that an older version was deleting is still there with the objects it had left. Delete it again.
- A restore that an older version was running left what it had restored until then, and no record of it. Restore again: into the
  same container, it replaces the objects that the backup names, and the others stay unless `ClearTarget` is set.
- A rollback or a snapshot restore that an older version was running stopped where it was, with no record of it. Send it again: keys
  that are already as the snapshot has them are left alone.
