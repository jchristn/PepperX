# Background jobs, schedules, and liveness loops

PepperX runs its background work on one job framework (FILE_PROTOCOLS_PLAN.md F27). A **job** is a durable unit of background work of
some **kind**, done in idempotent steps by workers on any controller. A **schedule** is recurring work: it enqueues an ordinary job of
its kind at an interval or on a cron expression, once for the whole cluster. A **liveness loop** is one of the few short-period loops
that stay hosted services on each controller; each reports its health and its last tick.

This page describes the framework, the kinds and schedules built on it so far, the settings, the metrics, and what an operator sees.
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

1. **Claim.** A worker claims the most urgent due job of its kind (`priority`, then age) with `FOR UPDATE SKIP LOCKED`, sets itself
   as the owner with a lease of `Jobs.LeaseSeconds`, and increments the job's **lease epoch**.
2. **Steps.** The kind's handler runs one step: an idempotent batch that starts at the saved cursor. The step's results (new cursor,
   units and bytes done, payload) are saved in one statement that also renews the lease. A step that writes data of its own (a
   `Rename` batch) saves its cursor in the same transaction as the data.
3. **Fencing.** Every write a worker makes to its job names the job, the owner, and the lease epoch of its claim. A worker whose lease
   lapsed and was taken over still has the old epoch, so its late writes change nothing: the step is refused and the worker drops the
   job. While a step runs, the worker renews the lease every third of `Jobs.LeaseSeconds`; if a renewal is refused the step is
   cancelled.
4. **End.** A step says what comes next:
   - `More`: run the next step.
   - `Done`: the job is `Completed`.
   - `Wait`: queue the job again, due after a delay (a deferred delete whose object is still open).
   - `Busy`: run the step again after a short pause (a rename batch that met a folder being changed).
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
   `Rename` and `DeferredDelete` cannot be cancelled: they would leave their work half done.
8. **Dedupe.** A job created with a purpose key is the only open (`Queued`, `Running`, or `Failed`) job of its kind with that key.
   Creating another returns the open one, so a schedule never enqueues a second run while one is open and a folder that moves again
   updates its open rename job.
9. **Retention.** Completed and cancelled jobs are removed `Jobs.RetentionHours` after they end; `Failed` jobs stay until retried.

### Storage

- **Durable mode.** Jobs are rows of `storage_jobs`, the table the data protection jobs (Repair, Drain, Reprotect, Rebalance,
  OrphanPurge) already used. Migration 28 added the generic columns (`tenant_id`, `object_id`, `payload`, `cursor_key`, `unit`,
  `units_done`, `units_total`, `purpose_key`, `cancel_requested`, `lease_epoch`, `schedule_id`), widened `kind`, and added the indexes
  for claims, scopes, and purpose keys. The data protection jobs keep their own columns, rules, and routes
  (`/v1.0/admin/storage/jobs`); the jobs API lists and reads them too, and hands their cancel and retry to the storage job rules.
- **Memory mode.** The same jobs, leases, fencing, purpose keys, backoff, and schedules are kept in process memory and go with the
  process.

### Kinds

| Kind | Scope | Unit | Cancellable | What it does |
|---|---|---|---|---|
| `Rename` | container, folder's object ID | keys | no | Rewrites the stored keys under a renamed folder (F25). Durable mode only: Memory mode renames in place. [STORAGE.md](STORAGE.md#folder-renames-and-rename-jobs) |
| `DeferredDelete` | container, object ID | objects | no | Frees an object unlinked while a file client held it open, once no live handle holds it (F26). [STORAGE.md](STORAGE.md#unlink-while-open) |
| `ExpirySweep` | none | objects | yes | One pass of the expiry sweep: expired objects, hash fields, set members, and time series samples outside retention. Durable mode only. |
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
the insert return the open run, and the firing counts as skipped. So a schedule fires once per due time, however many controllers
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

## Liveness loops

Some work must run on every controller at a short period and cannot wait for a job claim: keeping a lease, or firing schedules. These
loops stay hosted services. Each registers with the controller's liveness registry with its expected interval and reports every tick.

A loop's state is:
- `Healthy`;
- `Degraded`: its last tick failed, or no tick came for two intervals;
- `Stalled`: no tick for three intervals;
- `Stopped`.

`GET /v1.0/admin/jobs/liveness` lists the loops of the controller that answers.

| Loop | Interval | What it does |
|---|---|---|
| `jobs.scheduler` | `Jobs.SchedulerIntervalMs` | Fires due schedules |
| `jobs.monitor` | `Jobs.SummaryIntervalSeconds` | Reads the job summary for metrics and removes finished jobs past their retention |
| `files.handle-lease` | a third of `Files.LockLeaseSeconds` | Renews this controller's file handle lease and removes handles whose lease lapsed |

## Settings

Every setting can also be changed with `PUT /v1.0/settings` and set with the environment variable shown.

| Setting | Default | Range | Applies | Variable |
|---|---|---|---|---|
| `Jobs.LeaseSeconds` | 30 | 5 to 600 | yes, to the next claim | `PEPPERX_JOBS_LEASE_SECONDS` |
| `Jobs.PollMs` | 1000 | 100 to 60000; how often an idle worker looks for due jobs | yes | `PEPPERX_JOBS_POLL_MS` |
| `Jobs.MaxAttempts` | 10 | 1 to 100 failures in a row before a job is `Failed` | yes | `PEPPERX_JOBS_MAX_ATTEMPTS` |
| `Jobs.BackoffBaseSeconds` | 5 | 1 to 3600; delay after the first failure, doubled after each | yes | `PEPPERX_JOBS_BACKOFF_BASE_SECONDS` |
| `Jobs.BackoffMaxSeconds` | 300 | 1 to 86400; at least `BackoffBaseSeconds` | yes | `PEPPERX_JOBS_BACKOFF_MAX_SECONDS` |
| `Jobs.RetentionHours` | 168 | 1 to 8760 | yes | `PEPPERX_JOBS_RETENTION_HOURS` |
| `Jobs.SchedulerIntervalMs` | 1000 | 250 to 60000 | yes | `PEPPERX_JOBS_SCHEDULER_INTERVAL_MS` |
| `Jobs.SummaryIntervalSeconds` | 5 | 1 to 3600 | yes | `PEPPERX_JOBS_SUMMARY_INTERVAL_SECONDS` |
| `Files.RenameWorkers` | 2 | 0 to 16 `Rename` workers on this controller | no, restart | `PEPPERX_FILES_RENAME_WORKERS` |
| `Files.DeferredDeleteWorkers` | 1 | 0 to 16 `DeferredDelete` workers on this controller | no, restart | `PEPPERX_FILES_DEFERRED_DELETE_WORKERS` |

A kind with 0 workers on a controller runs elsewhere. The `ExpirySweep` kind has one worker on each controller.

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
| `pepperx_jobs_schedule_runs` | counter | `pepperx_schedule`, `pepperx_status` | Firings this controller won: `enqueued`, `skipped` |
| `pepperx_liveness_seconds_since_tick` | gauge, seconds | `pepperx_loop` | Seconds since each liveness loop last ticked |

**What to watch for.**
- A `lag` that grows while `units_per_second` is 0 means no controller runs workers for the kind, or every step fails. The job's
  `Error` says why.
- `failed` above 0 needs a retry once the cause is fixed.
- A liveness loop whose `seconds_since_tick` exceeds three intervals is stalled.

## Work not yet on the framework

Clones, backups, restores, container-delete and `FLUSHDB` sweeps, the tombstone sweeper, compaction, the key-renames enumeration, the
janitor's passes, snapshot schedules, version retention, and the structured-value snapshot writer still run as they did. They move to
the framework in FILE_PROTOCOLS_PLAN.md FP27.
