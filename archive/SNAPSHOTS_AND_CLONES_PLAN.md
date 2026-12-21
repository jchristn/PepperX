# PepperX Snapshots and Clones Plan

Status: **Done** (archived 2026-12-21), merged into `main` for 0.6.0. Drafted 2026-12-18; decisions answered 2026-12-20, see
[Decisions](#decisions). Open by choice: SN18.4, the maintainer's own reading of `design/snapshots/UX.md`. File protocols (SN15)
moved to `FILE_PROTOCOLS_PLAN.md`.

This plan adds container snapshots and clones. A **snapshot** is a read-only, point-in-time view of a container that
costs almost nothing to take and can be read, listed, restored from, and kept on a schedule. A **clone** is a new,
writable container that starts as an exact copy of a snapshot (or of a live container). ~~and shares every unchanged
payload with its source~~ (S1: a clone is an independent full copy; only snapshots hold payloads by reference). Together they give users cheap undo, test copies of production data, reproducible datasets,
and "previous versions" on file shares.

PepperX already has most of the machinery. Backups (D37, `docs/BACKUPS.md`) hold payloads by reference in
`backup_extents`, the reclaimer keeps referenced extents as `Retained`, restored rows can share another row's file
through `file_extent_id`, and structured values have snapshot files. What PepperX does not have is a point-in-time view
that can be read in place, a way to share files between containers, a capture that is atomic across strings and
structured values, or a clone that does not copy bytes. Those are this plan's work.

Hydra (`~/Code/Hydra/docs/SNAPSHOTS.md`) has snapshots, shallow "materialized" namespaces that share extents, and full
clones that copy bytes. Its snapshot pages through objects without a lock, so it is not point in time, and its clones
copy every byte. The reference-analysis approach to garbage collection is the same as PepperX's D37 and is kept.

Governing documents: this plan; `archive/WARDEN_PLAN.md` "Conventions for every item"; the product checklist in
`archive/S3_IMPROVEMENTS_PLAN.md`; and `~/Code/Agents/requirements` (see
[Requirements compliance and divergences](#requirements-compliance-and-divergences)).

Code is cited by file and symbol. Re-check each symbol before relying on it.

## Contents

- [How to use this plan](#how-to-use-this-plan)
- [Status board](#status-board)
- [Product checklist](#product-checklist)
- [Current state](#current-state)
- [Goals and non-goals](#goals-and-non-goals)
- [Decisions](#decisions)
- [Model](#model)
- [Capture](#capture)
- [Reading a snapshot](#reading-a-snapshot)
- [Clones](#clones)
- [Restore and rollback](#restore-and-rollback)
- [Space, retention, and schedules](#space-retention-and-schedules)
- [Surviving a rebuild](#surviving-a-rebuild)
- [Memory mode](#memory-mode)
- [Warden](#warden)
- [API surface](#api-surface)
- [Settings](#settings)
- [Telemetry](#telemetry)
- [Tests](#tests)
- [Performance targets](#performance-targets)
- [Design reviews](#design-reviews)
- [Work items](#work-items)
- [Rollout](#rollout)
- [Risks](#risks)
- [Relationship to the other plans](#relationship-to-the-other-plans)
- [Requirements compliance and divergences](#requirements-compliance-and-divergences)
- [Evidence and unverified claims](#evidence-and-unverified-claims)

## How to use this plan

Work happens on a feature branch, one commit per finished item. Record progress by changing the status on the board and
in the item, ticking tasks with a name and date (`- [x] SN3.1 (name, 2027-03-01)`), and adding notes under the item's
**Log**. Strike out (`~~text~~`) planned text that proves wrong and say why. An item is **Done** only when its tasks,
acceptance criteria, tests, docs, and CHANGELOG entry are merged; until then a finished item is **Done on branch**. Run
only the affected test suites, never the full suite. Sizes are relative (S, M, L, XL) and are not time estimates.

Tasks marked **[HUMAN]** need a maintainer decision. Status values: `Not started`, `In progress`, `Blocked (reason)`,
`Done on branch`, `Done`, `Deferred`, `Dropped (reason)`. Version numbers are not changed by any item.

## Status board

| ID | Item | Depends on | Size | Status |
|---|---|---|---|---|
| SN0 | Decisions and design review | | S | Done |
| SN1 | ~~Cross-container file sharing~~ | SN0 | L | Dropped (S1: clones are full copies, so no file is shared across containers) |
| SN2 | Snapshot model and schema | SN0, SN19 | M | Done |
| SN3 | Atomic capture | SN2 | XL | Done |
| SN4 | Reading snapshots (REST, S3, WebSockets, MCP, RESP) | SN3, SN19 | L | Done |
| SN5 | Clones | SN3 | XL | Done |
| SN6 | Restore and rollback | SN3, SN5 | L | Done |
| SN7 | Space accounting, retention, schedules | SN3 | M | Done |
| SN8 | Surviving a rebuild | SN3 | M | Done |
| SN9 | Memory mode | SN0 (S4) | L | Done |
| SN10 | Search indexes and vector sets in clones and restores | SN5, SN6 | M | Done |
| SN11 | REST API, OpenAPI, Postman, SDKs, MCP | SN4 to SN7, SN19 | L | Done |
| SN12 | Node dashboard | SN11, SN18 | M | Done |
| SN13 | Warden: RBAC, scoping, audit, ownership | SN11, SN18 | L | Done |
| SN14 | Telemetry and Grafana | SN3 to SN7 | S | Done |
| SN15 | ~~File protocol exposure (`.snapshot`, Previous Versions)~~ | | M | Dropped (moved to `FILE_PROTOCOLS_PLAN.md`, which builds the NFS and SMB frontends) |
| SN16 | ~~Benchmarks~~ | | M | Dropped (no long-running benchmarks; correctness is shown by targeted tests) |
| SN17 | Documentation | all others | M | Done |
| SN18 | UX design pass | SN0 | M | Done; the maintainer has not read it |
| SN19 | DX design pass | SN0 | M | Done |
| SN20 | UX validation against the implementation | SN12, SN13 | M | Done |
| SN21 | DX validation against the implementation | SN4, SN11 | M | Done |
| SN22 | Architecture document and block diagrams | SN0 | M | Done |
| SN23 | RESP and S3 compatibility documents | SN4 | S | Done |

~~**Milestones.** M1: SN0 to SN4, SN7, SN11, SN14 (snapshots in Durable mode). M2: SN5, SN6, SN8, SN10 (clones and
rollback). M3: SN9, SN12, SN13, SN15 to SN17.~~ No milestones: work is ordered by dependency only, and the maintainer
decides when it is released.

## Product checklist

Each row is checked against the merged code before SN17 closes.

| Surface | What this plan changes | Items |
|---|---|---|
| Controller | Snapshot service, capture fence, clone and rollback jobs, retention, settings with validation and environment overrides, settings API metadata | SN1 to SN10 |
| Storage nodes | None directly: snapshots hold extents through references, and manifests are written through the driver | SN8 |
| Warden | `Snapshot` resource type, scope map, clone provisioning, ownership tables, audit | SN13 |
| PostgreSQL | Snapshot, schedule, clone, capture tables; Warden ownership tables in all four providers | SN2, SN13 |
| REST, WebSockets, MCP | Routes with OpenAPI, WebSocket operations, MCP tools, events | SN11 |
| RESP | `PEPPERX.SNAPSHOT.SELECT`, read-only sessions, command catalog entry | SN4 |
| Node dashboard | Snapshots tab, lineage, schedules, Settings entries, six languages | SN12 |
| Warden dashboard | Tenant snapshot pages, `ROUTES.md`, six languages | SN13 |
| SDKs | Snapshot and clone methods in C#, JavaScript, Python with tests, fixtures, examples, READMEs; `sdk/README.md` | SN11 |
| Analytics and telemetry | Metrics and spans; analytics operation names for snapshot routes | SN14 |
| Grafana | Snapshots row on the storage dashboard; alert rules for failed scheduled captures, fence stalls above the limit, and clone jobs stuck for an hour | SN14 |
| Tests | Suites in [Tests](#tests), enumeration tests, Playwright, SDK tests, Warden breach rows | per item |
| Postman | Node collection Snapshots folder with paging requests; Warden collection Snapshots folder | SN11, SN13 |
| Docs | `docs/RESP_COMPATIBILITY.md`, `docs/S3_COMPATIBILITY.md` (SN23); `docs/ARCHITECTURE.md` with a block diagram per deployment mode, linked and discussed in `README.md` (SN22); `docs/SNAPSHOTS.md`, `BACKUPS.md`, `VERSIONING.md`, `REST_API.md`, `MCP_API.md`, `TELEMETRY.md`, `WARDEN.md`, `README.md`, both `DOCKERHUB_README.md` files | SN17, SN22 |
| CHANGELOG | One 0.6.0 entry | SN17 |

## Current state

Verified on 2026-12-18 against `feature/v0.4.0`.

| Area | Today |
|---|---|
| Backups | `BackupService` with capture in `PostgresqlBackupMethods.CaptureAsync` and `CaptureOnceAsync`. Strings are referenced in one autocommit `INSERT ... SELECT` (`BackupQueries.ReferenceLiveStrings`); structured values are read afterwards in a separate `RepeatableRead` transaction, referencing the current snapshot file when its version matches the live one, otherwise writing a new snapshot file. Nothing blocks writers, so strings and structured values are captured at different instants (documented in `BACKUPS.md`). Retries on serialization failure, deadlock, or FK violation, up to 3 times. |
| References | `backup_extents(backup_id, extent_id ON DELETE RESTRICT)`; `extents.file_extent_id` (a row sharing another row's file); `extents.source_extent_id` (a snapshot row's live value). "Is referenced" is computed by `ExtentReferenceQueries.Referenced`; there are no reference counts. The `extents` to `containers` FK was dropped so retained extents can outlive their container. |
| Reclaim | `ExtentReclaimer.ReclaimAsync` is the one place files are destroyed; `IBackupMethods.ReclaimAsync` locks the row, keeps a referenced extent as `Retained`, otherwise destroys it, and releases a shared owner that has no references left. `MarkForBackupsOnlyAsync` writes an `.expiry` sidecar with "now" so a rebuild skips files only backups need. |
| Restore | `RestoreStringAsync` shares a file only when the file header's container and key equal the target's (`CanShareFile`); otherwise it copies bytes (`ReplaceWithCopyAsync`), because a rebuild assigns files by header. Structured values are decoded from snapshot files and re-inserted, then snapshotted again. The whole export is held in memory. |
| Structured snapshot files | `StructuredSnapshotWriter`: delayed (5 s) and coalesced; `Pending` row, file, then `Snapshot` state only if the live version is unchanged. Header carries container, key, source extent, version. |
| Copy and move | `KeyCopyAsync` copies strings by reading the whole payload and writing a new file; structured values by member-copy SQL; refuses vector sets and sketches. Versioning's `CopyToNoncurrentAsync` copies every member table, vector sets and sketches included (`StructuredVersionQueries`, `MemberCopySql`). |
| Versioning | One row per version; noncurrent strings keep their own file; noncurrent structured versions have no file (a rebuild loses them). |
| Search | Definitions are rows; each node keeps in-memory indexes caught up from `search_changes`, written by triggers on `extents` for hashes and JSON. `search_catalog.version` forces a reload. `FT.CREATE` only on RESP database 0. |
| Vector sets | Rows in `vset_meta` and `vset_elements`; graphs cached per node by extent ID and version. |
| Memory mode | Backups refused with `409 NotSupportedInMode`. String payloads are immutable and shareable; other values are mutable and must be deep-copied (`MemoryValueCloner.Clone`, `CloneForVersion`). A point-in-time copy needs the container gate's write side (`MemoryStore.DeleteContainerAsync` pattern). |
| Rebuild | `RehydrationService` rebuilds from container manifests and extent headers; rows sharing a file through `file_extent_id`, and files whose header names another container, are not rebuilt; only `--from-backup` restores them. |
| Warden | Backups authorized by mapping `ContainerName` to the tenant's frontend container; node-wide backups need `NodeBackupScope`. The `backupownership` table exists but is never written, so a deleted tenant container orphans its backups from that tenant. |

## Goals and non-goals

**Goals**

1. Taking a snapshot of a container is O(1) in bytes and bounded in time (a metadata operation), and does not stop
   writers for longer than `Snapshots.MaxCaptureStallMs`.
2. A snapshot is exactly one instant: strings, structured values, labels, tags, attributes, expiry, and (optionally)
   noncurrent versions all agree.
3. A snapshot can be read in place over every protocol, by name or ID, without a restore.
4. A clone is writable at once and shares unchanged payloads with its source. Writing to a clone never changes the
   source, and the reverse.
5. A container can be rolled back to a snapshot in place.
6. Snapshots and clones survive a database rebuild from storage.
7. Space used by snapshots is visible and bounded by retention.
8. Tenants manage their own snapshots through Warden with the same RBAC and audit as everything else.

**Non-goals**

- Node-wide (all containers) atomic snapshots. A node-wide backup remains the tool for that; atomicity across containers
  is a later item.
- Snapshots of PostgreSQL itself or of the node's configuration.
- Cross-cluster replication of snapshots.
- Writable snapshots. A writable copy is a clone.
- Replacing backups. Backups are exports that can leave the cluster; snapshots are in-cluster views. They share the
  reference machinery.

## Decisions

Answered by the maintainer on 2026-12-20. Where the answer differs from the draft's recommendation, the recommendation
is struck out.

| # | Question | Answer | Affects |
|---|---|---|---|
| S1 | How do files become shareable across containers, given a rebuild assigns a file by its header? | **They do not. Snapshots are copy-on-reference; clones are independent full copies.** A snapshot holds the container's own extents by reference (same container, so a rebuild still assigns each file correctly). A clone copies every payload into files of its own, with its own headers. ~~Ownership moves out of the header for shared files; sharing manifest.~~ | SN1 (dropped), SN5, SN8 |
| S2 | How is a capture made atomic across strings and structured values? | **One `REPEATABLE READ` transaction plus a short per-container capture fence** that makes writers to that container wait while the transaction takes its snapshot (`Snapshots.MaxCaptureStallMs`, default 200). Structured values whose snapshot file is stale get their member rows copied into snapshot-owned rows inside the same transaction; a file is written afterwards. | SN3 |
| S3 | Noncurrent versions in a snapshot? | **Always included.** Every snapshot of a versioned container carries its noncurrent versions. ~~Optional per snapshot (`includeVersions`, default false).~~ | SN3 |
| S4 | Memory mode | **Supported**, with full copies of mutable values and shared string payloads, taken under the container gate's write side, counted against `MaxMemoryBytes`, lost on restart (documented). | SN9 |
| S5 | Expiry in snapshots | **Absolute times everywhere.** Snapshot entries keep the key's wall-clock expiry. A read of a snapshot hides an entry whose expiry has passed (now, not at the snapshot's instant); a clone or rollback keeps the same absolute expiry and drops keys already past it. ~~Evaluated at the snapshot's instant; a clone's expiry runs from "now".~~ | SN4, SN5, SN6 |
| S6 | RESP access to snapshots | **Read-only via `PEPPERX.SNAPSHOT.SELECT <container> <snapshot>`**, after which writes answer `READONLY`. No RESP database index for snapshots. In addition, `docs/RESP_COMPATIBILITY.md` lists all of PepperX's RESP compatibility and every command beyond Redis, and `docs/S3_COMPATIBILITY.md` does the same for S3 (SN23). | SN4, SN23 |
| S7 | Clone of a live container (no explicit snapshot) | **Allowed: an implicit snapshot is taken, the clone copies from it, and it is deleted when the copy finishes**, unless the request asks to keep it (`keepSnapshot`). | SN5 |
| S8 | Rollback semantics | **Replace the container's live state with the snapshot's, as one operation per container, keeping noncurrent versions if versioning is on, and taking a safety snapshot first** (`preserveCurrent`, default true). | SN6 |
| S9 | Retention model | **Per-container schedules (cron plus keep-last N, keep-hourly, keep-daily, keep-weekly) and per-snapshot expiry**, run by the maintenance loop with an advisory lock. | SN7 |
| S10 | Warden ownership records | **Write `backupownership` for backups now and add `snapshotownership`**, so a deleted tenant container's snapshots and backups remain visible to the tenant's administrators. | SN13 |

## Model

New tables (PostgreSQL, migration in SN2):

| Table | Columns (beyond `created_utc`, `last_update_utc`) | Notes |
|---|---|---|
| `snapshots` | `id` (`snp_`), `container_id`, `container_name`, `name`, `description`, `state` (Capturing, Ready, Failed, Deleting), `as_of_utc`, `as_of_seq` (`version_seq` high-water mark), ~~`include_versions`~~ (S3: always), `object_count`, `total_bytes`, `exclusive_bytes`, `expires_utc`, `schedule_id`, `kind` (Manual, Scheduled, Implicit, Safety), `error` | Name unique per container. |
| `snapshot_entries` | `snapshot_id`, `object_key bytea`, `version_id`, `extent_id`, `value_type`, `size_bytes`, `expires_utc`, attributes, labels and tags as columns or child tables | One row per captured key and per noncurrent version (S3). `extent_id` references `extents` with `ON DELETE RESTRICT`, like `backup_extents`. |
| `snapshot_schedules` | `id` (`sch_`), `container_id`, `cron`, `keep_last`, `keep_hourly`, `keep_daily`, `keep_weekly`, ~~`include_versions`~~, `enabled`, `next_run_utc` | |
| `clones` | `container_id` (the clone), `source_container_id`, `source_snapshot_id`, `created_utc` | Lineage, for display and for deleting implicit snapshots when the copy finishes (S7); also `state` (Copying, Ready, Failed), `copied_count`, `total_count`. |

`ExtentReferenceQueries.Referenced` gains `snapshot_entries`, so the reclaimer keeps any extent a snapshot holds as
`Retained`, with no change to the reclaimer itself. Entries are copies of metadata, not pointers to the live rows, so a
snapshot is unaffected when the live row changes or is deleted.

## Capture

A capture (`SnapshotService.CreateAsync`) runs these steps.

1. Insert the `snapshots` row as `Capturing`.
2. Raise the container's capture fence: ~~a row lock on the container's `container_capture` row~~ a two-key advisory
   lock per container (`pg_advisory_lock(1349084998, hashtext(container id))`), with no table, that every write path
   to the container takes in share mode beside its key lock (one extra indexed lock per write; measured in SN16). Writers queue
   for at most `MaxCaptureStallMs`; if the capture has not taken its snapshot by then, it gives up and retries, and
   after `CaptureAttempts` it fails.
3. Open a `REPEATABLE READ` transaction and run one cheap statement so PostgreSQL fixes the transaction's snapshot.
   Release the fence. Writers continue; the capture transaction sees the container as it was.
4. Within that transaction: insert `snapshot_entries` for every live string and every noncurrent version (S3) with
   `INSERT ... SELECT`; for each structured value whose current snapshot file matches the live version, reference that
   file; for each whose file is stale, ~~copy its member rows into snapshot-owned rows (the versioning copy SQL,
   `MemberCopySql`, already handles every type including vector sets and sketches) and enter the new row~~ read the
   value in the same transaction and write a snapshot file of that version (the backup capture's path), entered once
   the transaction ends. Snapshot files are what clones, rollbacks, and reads use, so no member rows are copied.
5. Commit, set `Ready`, publish a `SnapshotCreated` event, and queue snapshot files for any structured values copied in
   step 4 so they survive a rebuild (SN8).

The fence is the only time writers wait. The copy in step 4 runs against a fixed snapshot of the data and may take as
long as it needs. A capture that fails leaves no references (the transaction rolls back) and the row is marked `Failed`.

Backups gain the same atomicity by switching `CaptureOnceAsync` to this sequence (SN3.6), which closes the gap
documented in `BACKUPS.md`.

## Reading a snapshot

Snapshots are addressed by container and snapshot name (or ID) as explicit parameters.

| Surface | Access |
|---|---|
| REST | `GET /v1.0/containers/{c}/snapshots/{s}/objects` (paged), ~~`GET .../objects/{key}`~~ `GET .../object?key=`, `HEAD`, ranges |
| S3 | The `x-pepperx-snapshot` request header or the `?snapshot=` query parameter on `GetObject`, `HeadObject`, and `ListObjectsV2` (a bucket name cannot carry it, since `@` is not valid there); writes with either are refused with 405 |
| WebSockets, MCP | `snapshot` parameter on read and list operations; MCP list tools paged |
| RESP | `PEPPERX.SNAPSHOT.SELECT` (S6); reads served from snapshot entries; `SCAN`, `KEYS`, `TYPE`, `TTL` reflect the snapshot's instant |
| Files | `.snapshot/{name}/` over NFS, Previous Versions over SMB (SN15) |

Reads go through the normal read path with the snapshot entry's extent ID, so leases, lease-free small reads, checksum
verification, and the distributed driver all apply. Structured values in a snapshot are served from their snapshot-owned
rows or their snapshot file.

## Clones

A clone is a new container whose rows are created from a snapshot's entries. Per S1 a clone is an independent full
copy: it shares no file with its source, so deleting or rebuilding either one never affects the other.

- ~~**Strings** get new extent rows in the clone with `file_extent_id` pointing at the shared file. No bytes move.~~
  **Strings** are copied into new files of the clone's own, through the storage driver, by a clone job in pages
  (`Snapshots.CloneCopyBatchSize`). Each copy carries the clone's container and key in its header, so a rebuild assigns
  it to the clone.
- **Structured values** get member rows copied with the versioning copy SQL (O(value size)), and a snapshot file is
  queued for each so it survives a rebuild.
- **Noncurrent versions** are copied when the source container is versioned (S3).
- **Container settings** (cache, versioning, retention, TTL, tags) are copied; the RESP database index is not (the clone
  gets none).
- **Search definitions** are copied and indexes rebuilt (SN10). Vector-set graphs rebuild on first read, keyed by the new
  extent IDs.
- **Expiry** follows S5: the clone keeps each key's absolute expiry; keys already past it are not copied.

Clone creation returns once the container exists and the copy job is queued; ~~`GET /v1.0/containers/{name}` shows
`CloneState`~~ `GET /v1.0/containers/{name}/clone` shows `State` (`Copying`, `Ready`, `Failed`) and progress. ~~While it runs, reads of a key not yet copied are served from
the snapshot.~~ While it runs the clone is readable but holds only what has been copied; ~~writes are refused with
`409 CloneInProgress` so the copy cannot overwrite them~~ writes are accepted, and the copy never overwrites a key the
clone already has, so a key written during the copy keeps the written value. (PepperX has no single write path on
which to refuse writes per container without slowing every write.)

~~The string-sharing rule is the one change that touches existing behavior: `CanShareFile` must allow sharing a file
whose header names another container (S1).~~ No existing sharing rule changes (S1).

## Restore and rollback

- **Rollback in place** (`POST /v1.0/containers/{c}/snapshots/{s}/rollback`): take a safety snapshot (S8), then, as one
  job per container, replace live rows with the snapshot's (strings shared, structured copied), delete keys absent from
  the snapshot, and bump the container's change counter. Clients see the container change as one event stream
  (`Modified` events per key plus `SnapshotRolledBack`).
- **Restore keys**: `POST .../restore` with a key list or prefix copies selected keys from a snapshot into the live
  container or another container (files reused within the same container, copied into another).
- ~~Backups' restore gains string sharing across containers through SN1.~~ Backups' restore is unchanged (S1).
- Rollback and restore into the **same** container reuse the snapshot's files without copying, because the file's header
  already names that container and key (`CanShareFile` allows it today). Restore into another container copies.

## Space, retention, and schedules

- `total_bytes` is the snapshot's logical size. `exclusive_bytes` is what deleting it would free (extents referenced
  only by this snapshot), computed by a periodic job and shown in listings.
- Container statistics show live bytes, snapshot-exclusive bytes, and shared bytes separately.
- Schedules (S9) run in the maintenance loop under an advisory lock, take snapshots, and prune by the keep rules.
  Snapshots also expire by `expires_utc`. Deleting a snapshot removes its entries; the reclaimer then releases extents
  no longer referenced.
- `Snapshots.MaxPerContainer` (default 256) caps manual and scheduled snapshots.

## Surviving a rebuild

A rebuild from storage restores containers from manifests and objects from extent headers. ~~Snapshots and clones need
two additions:~~ Clones need nothing: their files are their own (S1). Snapshots need one addition:

- **Snapshot manifests.** On `Ready`, each snapshot's entries are exported to `.snapshots/{containerId}/{snapshotId}.json`
  (streamed, written durably through the driver like backup exports). A rebuild reads them and recreates `snapshots` and
  `snapshot_entries`. Structured values copied at capture time have snapshot files written after capture (step 5), and
  the manifest names them.
- ~~**Shared rows.** Per-container sharing manifest.~~ (S1: nothing is shared across containers.)
- `MarkForBackupsOnlyAsync` generalizes to "references only": a file only snapshots or backups need is marked so a
  rebuild does not resurrect it as a live object.

## Memory mode

Per S4: a capture takes the container gate's write side, shallow-copies string payload references, deep-copies every
mutable value with `MemoryValueCloner.CloneForVersion`, and stores the snapshot as a detached keyspace in the container.
Copied bytes count against `MaxMemoryBytes`; a capture that would exceed the limit fails with a clear error rather than
evicting. Clones in Memory mode copy the same way into a new container. Rollback swaps the keyspace under the gate.
Snapshots vanish on restart, which the docs state beside the existing note that Memory mode keeps nothing.

## Warden

- Snapshot and clone routes are classified in `OperationScopeMap` under a new resource type `Snapshot` (scopable to a
  container), with `Create`, `Read`, `Delete`, and `Admin` (rollback) operations; clones also need `Create` on
  containers. Coverage evaluation includes them.
- Tenant container names map to backend names as for backups; a clone is provisioned through
  `ContainerProvisioningService` so it gets a tenant-scoped backend name and quota accounting.
- Ownership: `snapshotownership(snapshotid, tenantguid, containerguid)` and, per S10, writes to `backupownership` start,
  so a deleted tenant container's snapshots stay visible to tenant administrators.
- Audit: create, delete, rollback, and clone are audited; denials persisted.
- Warden dashboard: snapshot lists per container, schedules, clone and rollback actions, all with i18n.

## API surface

Node REST (collections paged with `EnumerationQuery` and `EnumerationResult<T>`, `GET` and `POST .../enumerate`):

| Route | Purpose |
|---|---|
| `POST/GET /v1.0/containers/{c}/snapshots`, `GET/DELETE /.../snapshots/{s}` | Create, list, read, delete |
| `GET /.../snapshots/{s}/objects`, ~~`GET/HEAD /.../snapshots/{s}/objects/{key}`~~ `GET/HEAD /.../snapshots/{s}/object?key=` (a key may hold any byte, `/` included), `GET .../object/metadata?key=` | Read in place |
| `POST /.../snapshots/{s}/rollback`, `POST /.../snapshots/{s}/restore` | Rollback, selective restore |
| `POST /.../snapshots/{s}/clone`, `POST /v1.0/containers/{c}/clone` | Clone from a snapshot or live |
| `GET /v1.0/containers/{c}/snapshot-schedules`, `GET/PUT/DELETE .../snapshot-schedules/{name}` (~~`POST`~~: `PUT` creates, 201, or replaces, 200) | Schedules |
| `GET /v1.0/containers/{c}/clone` | Clone record and progress |
| `GET /v1.0/containers/{c}/snapshot-space` | Space split |
| `GET /v1.0/containers/{c}/lineage` | Clone lineage |

WebSocket operations and MCP tools mirror these ~~(MCP: list and read tools, plus create; rollback and delete are not MCP
tools, so an agent cannot destroy data through them)~~ except rollback and schedule changes, which are REST only. Snapshot
delete and restore are operations and tools because backups' are (DX-13). SDKs in C#, JavaScript, and Python gain the same methods. Events:
`SnapshotCreated`, `SnapshotDeleted`, `SnapshotRolledBack`, `CloneCreated`, `CloneReady`, `CloneFailed`.

## Settings

| Setting | Default | Range | Live? |
|---|---|---|---|
| `Snapshots.Enabled` | true | | Live |
| `Snapshots.MaxPerContainer` | 256 | 1 to 10000 | Live |
| `Snapshots.MaxCaptureStallMs` | 200 | 10 to 10000 | Live |
| `Snapshots.CaptureAttempts` | 3 | 1 to 10 | Live |
| `Snapshots.CloneCopyBatchSize` | 500 | 10 to 10000 | Live |
| `Snapshots.ExclusiveBytesIntervalSeconds` | 3600 | 60 to 86400 | Live |

## Telemetry

Capture duration and fence stall histograms; captures, clones, rollbacks, and schedule runs by outcome; clone copy
progress gauge; snapshot count and exclusive bytes gauges. Labels: operation, outcome, kind. No
container or snapshot names on metrics. Grafana: a Snapshots row on the existing storage dashboard.

## Tests

In `src/Test.Shared`, run by all three runners.

| Suite | Covers |
|---|---|
| `SnapshotCaptureSuite` | Atomicity: concurrent writers to strings and structured values, then compare the snapshot with a reference model of the instant; fence stall bound; retries; failure leaves no references |
| `SnapshotReadSuite` | Every protocol reads a snapshot; writes refused; expiry at the snapshot's instant; versions included or not |
| `CloneSuite` | Copied strings with their own files, copied structured values (every type, vector sets and sketches included), independence in both directions, implicit snapshots deleted after copy, progress, writes refused during copy |
| `RollbackSuite` | Rollback with and without versioning, safety snapshot, events, selective restore |
| `SnapshotReclaimSuite` | Extents held by snapshots stay `Retained`; deleting the last holder releases them; interaction with backups and versioning retention |
| `SnapshotRetentionSuite` | Schedules, keep rules, expiry, max per container |
| `SnapshotRehydrationSuite` | Rebuild restores snapshots from manifests, and clones from their own files |
| `MemorySnapshotSuite` | Memory mode behavior per S4 |
| `CloneSearchSuite` | Search definitions copied, indexes rebuilt, vector graphs rebuilt |
| Warden suites | Scope map coverage, tenant isolation (breach rows), ownership after container deletion, audit |

## Performance targets

~~Measured by SN16 benchmarks.~~ These are design targets, not gates; SN16 is dropped. Tests check the fence stall bound
(H-S1's second half) directly; the rest are not measured by long-running benchmarks.

| Hypothesis | Target |
|---|---|
| H-S1: snapshot of a container with 10 million strings | under 30 s, writers stalled under `MaxCaptureStallMs` |
| H-S2: write throughput while a capture runs | at least 90% of baseline |
| ~~H-S3: clone of 10 million strings ready for string reads~~ | ~~under 60 s, zero payload bytes written~~ (S1: clones copy) |
| H-S4: write overhead of the capture fence share lock | under 2% at p50 |

## Design reviews

Every surface this plan adds is designed before it is built and checked again after it is built, by people who did
not build it. There are two kinds of review, each done twice.

- **UX** covers everything a person looks at or clicks: both dashboards, Grafana dashboards and alerts, Connect pages,
  first-run and upgrade flows, and the wording of errors and empty states. The reviewer is a **UX designer** (a person,
  or an agent given this section, `DASHBOARD_STYLE_AND_USABILITY.md`, `FRONTEND_ARCHITECTURE.md`, and `I18N.md` as its
  brief; the Log names which).
- **DX** covers everything a developer or operator writes against: REST and WebSocket shapes, MCP tools, SDK methods,
  settings and environment variables, configuration and compose files, error codes and messages, log lines, Postman,
  and the docs that explain them. The reviewer is a developer who did not design the API, writing real code against it.

| Pass | When | Input | Output |
|---|---|---|---|
| UX design | Before any dashboard, Grafana, or flow item starts | The journeys below, the route inventory, the existing dashboards | `design/snapshots/UX.md`: journeys, page and route inventory, wireframes for every new page and dialog, states (empty, loading, error, partial, forbidden), copy for every message, i18n notes, accessibility notes |
| DX design | Before any API, SDK, settings, or file-format item starts | The API surface and settings sections of this plan | `design/snapshots/DX.md`: request and response examples for every route, the same task written with each SDK (C#, JavaScript, Python), settings and environment variables with names checked against existing ones, every error code and message, MCP tool schemas, naming review against the existing API |
| UX validation | After the items it covers are Done on branch | The running product, built from the branch, with the same journeys | `user-testing/{date}-snapshots-ux.md`: each journey walked end to end in both dashboards, in all six languages for copy and layout, on a narrow and a wide screen, with keyboard only; findings table |
| DX validation | Same timing as UX validation | The running product, the published SDK packages from the branch, the docs as written | `user-testing/{date}-snapshots-dx.md`: each DX task done from the docs alone in all three SDKs, with Postman, and with curl; errors provoked on purpose and judged on whether they say what to do; findings table |

Each validation report has a findings table: ID, severity (Blocker, Major, Minor), surface, finding, decision (Fix, or
Defer with a reason), and the item the fix lands in. Blockers and Majors are fixed and the
validation is run again for what they touched; Minors are fixed or deferred with a reason. A validation pass is Done
when no Blocker or Major is open. Design-pass findings that change this plan's text are made here, with the old text
struck out. Validation runs alongside, not instead of, the simulated user session in `SIMULATED_USER_TESTING.md`.

**UX journeys**

1. Take a snapshot, browse it, download a file from it, and compare it with the live container.
2. Roll back a container, understand the safety snapshot, and undo the rollback.
3. Clone a container for testing and see clone progress, lineage, and shared space.
4. Set a schedule with keep rules and understand what will be deleted and how much space it frees.
5. As a Warden tenant administrator, do the above for the tenant's containers, including one that has been deleted.

**DX tasks**

1. Create a snapshot, list its objects with paging, read an object, and roll back, in each SDK.
2. Read from a snapshot over S3 with the header and the query parameter, with AWS SDKs as well as PepperX SDKs.
3. Use `PEPPERX.SNAPSHOT.SELECT` from redis-cli and a Redis client library, and read the refusal on a write.
4. Subscribe to snapshot and clone events over WebSockets.

## Work items

### SN0. Decisions and design review

Status: Done · Depends on: none · Size: S

- [x] SN0.1 [HUMAN] Answer S1 to S10. (maintainer, 2026-12-20)
- [x] SN0.2 Rewrite sections the answers change; strike out what they replace. (Claude, 2026-12-20)
- [x] SN0.3 Review the capture sequence with someone who did not write it; record it in the Log. (separate agent, 2026-12-20)

Acceptance: decisions answered and reflected in the text.

Log:

- 2026-12-20: S1 to S10 answered by the maintainer, walked through one at a time. Differences from the draft: S1 (clones
  copy, SN1 dropped), S3 (versions always included), S5 (absolute expiry). S6 adds SN23. SN15 moved to
  `FILE_PROTOCOLS_PLAN.md`; SN16 dropped (no long-running benchmarks); milestones removed. Design and validation passes
  (SN18 to SN21) are done by separate agents that did not write the code.
- 2026-12-20: SN0.3. A separate agent that did not write the capture reviewed it at cfa1e80e, with a scratch program for
  what reading could not settle. The guarantee holds in both modes: every write commits in one transaction, so `REPEATABLE
  READ` alone keeps a snapshot whole, and the fence orders it after the writes in flight. Not every write path takes the
  fence (the expiry sweeper's claims, version retention, `FLUSHDB`, extra keys a command locks late, labels on noncurrent
  versions), so SN3.1's "every" is too strong, but no omission breaks the guarantee. It found seven defects around it:
  - D1 (a rollback whose snapshot was deleted meanwhile emptied the container and reported success), D2 (a clone in the same
    case was `Ready` with part of the data). Fixed: rollback, restore, and clone hold the snapshot against deletion by any
    node (`HoldAsync`, a shared advisory lock), and check that it is still there after each read of its entries
    (T-SNP-42 to 44).
  - D3 (a capture longer than `Storage.PendingExtentTimeoutSeconds` left structured values out without a word). Fixed: a
    file kept as `Retained` meanwhile is recorded, and one that is gone fails the capture. Backups share the code (T-SNP-45).
  - D5 (the stale-capture pass could fail a finished snapshot). Fixed: only a capturing row can fail, and a timer keeps the
    row fresh (T-SNP-46).
  - D4 (a 0.5.0 node started after a snapshot destroys payloads it holds). Cannot be fixed in 0.6.0, as the code at fault
    has shipped; the upgrade notes warn of it.
  - D6 (a node that freezes while it holds the fence blocks the container's writers until PostgreSQL drops its connection)
    and D7 (a snapshot taken during a forced container delete holds only the keys not yet deleted): open. D6 is documented.
- 2026-12-20: The one-instant test (T-SNP-02) failed once on a busy machine, which showed a defect that the review had not
  found: entries were inserted in the `REPEATABLE READ` transaction, where the foreign key check of an object overwritten
  since the instant is a serialization failure. A large container under steady writes could use up every attempt and never
  be captured. Entries, and a backup's references, are now written on a connection of their own (T-SNP-47 failed before,
  and passes).

### SN1. Cross-container file sharing

Status: Dropped (S1: clones are independent full copies, so no file is shared across containers) · Depends on: SN0 (S1) · Size: L

- [ ] SN1.1 `CanShareFile` permits a file whose header names another container; reclaim and `Retained` logic verified
      for owners in other (or deleted) containers.
- [ ] SN1.2 Backup restore into another container shares instead of copying.
- [ ] SN1.3 Tests for reclaim ordering across containers.

Acceptance: restoring a backup into a new container writes no payload bytes, and deleting either container never
destroys a file the other still uses.

Log:

- (none yet)

### SN2. Snapshot model and schema

Status: Done · Depends on: SN0, SN19 · Size: M

- [x] SN2.1 Migration: tables in [Model](#model), ~~`container_capture` rows,~~ indexes (migration 20).
- [x] SN2.2 `ISnapshotMethods` (domain-specific methods) with SQL in `Queries/`.
- [x] SN2.3 `ExtentReferenceQueries.Referenced` includes `snapshot_entries`.
- [x] SN2.4 Models with PrettyId prefixes `snp_`, `sch_`.

Acceptance: schema migrates forward from 15 on an existing database.

Log:

- 2026-12-20: Migration 20 adds `snapshots`, `snapshot_entries` (holding extents with `ON DELETE RESTRICT`),
  `snapshot_schedules`, and `clones`. No `container_capture` table: the fence is an advisory lock (see SN3).
  `Referenced()` also keeps every extent of a container while a capture of it, or a backup in scope, is running, so a
  capture never meets an extent reclaimed after its instant; the janitor releases those afterwards.

### SN3. Atomic capture

Status: Done · Depends on: SN2 · Size: XL

- [x] SN3.1 Capture fence taken in share mode by every write path to a container (strings, structured, metadata,
      expiry, deletes, multipart complete, scripts, transactions).
- [x] SN3.2 Capture sequence in [Capture](#capture) with retries and failure handling.
- [x] SN3.3 ~~Structured member copy into snapshot-owned rows;~~ deferred snapshot files.
- [x] SN3.4 `SnapshotCreated` event.
- [x] SN3.5 ~~`SnapshotCaptureSuite`~~ `SnapshotSuite` (T-SNP) with a reference model.
- [x] SN3.6 Backups use the same sequence; `BACKUPS.md` consistency note updated.

Acceptance: under concurrent writers, every snapshot equals the reference model at one instant; the fence stall bound is tested.

Log:

- 2026-12-20: Fence as a shared two-key advisory lock taken with the key lock (object writes and deletes, key-lock
  helpers, and the engine's session, command, and combined-batch locks), so every command path takes it in the same
  round trip it already makes. Multi-statement writes run in one transaction, so `REPEATABLE READ` alone already shows
  each of them whole; the fence also orders the capture after the writes in flight. Structured values that changed
  since their last snapshot file are read in the capture's transaction and written to a new file, as backups do,
  instead of copying member rows. Backups use the same sequence (`BeginFencedAsync`). T-SNP-02 checks one instant
  under a concurrent writer; T-SNP-05 the stall bound. Backup, DurableEngine, DurableScript, DurableSnapshot,
  CrossProtocolWrites, RespTransaction, and Snapshot suites pass.

### SN4. Reading snapshots

Status: Done · Depends on: SN3, SN19 · Size: L

- [x] SN4.1 Read path by snapshot entry for REST, S3 (header and query), WebSockets, MCP.
- [x] SN4.2 `PEPPERX.SNAPSHOT.SELECT` and read-only RESP session state.
- [x] SN4.3 ~~Expiry at the snapshot's instant~~ Absolute expiry (S5): an entry past its expiry now is hidden.
- [x] SN4.4 ~~`SnapshotReadSuite`~~ T-SNP-60 to T-SNP-65 in `SnapshotSuite`.

Acceptance: every read operation works against a snapshot and every write is refused with a clear error.

Log:

- 2026-12-20: REST routes in `SnapshotRoutes` (also the clone, rollback, restore, lineage, and schedule routes SN5 to
  SN7 need). The object read is `GET .../snapshots/{s}/object?key=` (and `/object/metadata`), as the live object route
  takes the key in the query, not `.../objects/{key}`. S3 GetObject (ranges included), HeadObject, ListObjects, and
  ListObjectsV2 take `x-pepperx-snapshot` or `?snapshot=`; every other operation naming one is 405. WebSockets has
  `SnapshotCreate`, `SnapshotList`, `SnapshotRead`, `SnapshotObjectList`, and `SnapshotObjectRead` (a `Snapshot`
  envelope field); MCP has `pepperx_snapshot_create`, `_list`, `_read`, `_objects`, and `_object_read`. RESP:
  `PEPPERX.SNAPSHOT.SELECT <container> <snapshot>` (and `NONE`; `SELECT`, `PEPPERX.SELECT`, and `RESET` also leave).
  A read loads the keys it names from the snapshot into a per-connection scratch Memory engine and runs there, so
  every read command answers as on live data; `SCAN`, `KEYS`, `DBSIZE`, and `RANDOMKEY` read the entries. Writes
  answer `READONLY`; `MULTI`, `WATCH`, and scripts are refused. Warden routing of the new operations is SN13.

- (none yet)

### SN5. Clones

Status: Done · Depends on: SN3 · Size: XL

- [x] SN5.1 Clone creation: container, settings, lineage, copy job queued.
- [x] SN5.2 Clone job copying strings (new files through the driver) and structured values in pages; ~~writes refused until `Ready`~~ a key written to the clone while it copies is kept (no overwrite).
- [x] SN5.3 Implicit snapshots for live clones (S7).
- [x] SN5.4 ~~`CloneSuite`~~ T-SNP-30, T-SNP-31, T-SNP-32, and T-SNP-61 in `SnapshotSuite`.

Acceptance: a clone equals its snapshot; writes to a clone and its source are independent; deleting either never affects the other.

Log:

- 2026-12-20: `SnapshotService.CloneAsync` creates the container with the source's settings, records the clone, and
  copies in the background in pages of `Snapshots.CloneCopyBatchSize` through `BackupService.RestoreRecordAsync`, which
  writes new files for another container. A versioned source has each key's history replayed. Instead of refusing
  writes until `Ready`, the copy skips a key the clone already holds, so the clone is usable at once; deleting a
  snapshot a clone is copying from is refused (`CloneInProgress`). REST: `POST .../clone`, `POST .../snapshots/{s}/clone`
  (202, or 201 with `Wait`), `GET .../clone`, `GET .../lineage`.

### SN6. Restore and rollback

Status: Done · Depends on: SN3, SN5 · Size: L

- [x] SN6.1 Rollback ~~job~~ with safety snapshot and events.
- [x] SN6.2 Selective restore by key list or prefix.
- [x] SN6.3 ~~`RollbackSuite`~~ T-SNP-20, T-SNP-21, and T-SNP-60 in `SnapshotSuite`.

Acceptance: rollback returns the container to the snapshot exactly, and the safety snapshot can undo it.

Log:

- 2026-12-20: Rollback runs in the request, not as a job: pass 1 deletes live keys the snapshot does not hold, pass 2
  restores keys whose value differs (unchanged keys are left alone), after a `Safety` snapshot unless
  `PreserveCurrent` is false; it publishes `SnapshotRolledBack`. A snapshot of an earlier container with the same name
  is refused for rollback (use restore). Restore takes `Keys` (at most 1000), `Prefix`, `TargetContainer`, and
  `Overwrite`.

### SN7. Space accounting, retention, schedules

Status: Done · Depends on: SN3 · Size: M

- [x] SN7.1 Exclusive bytes job; container statistics split.
- [x] SN7.2 Schedules and keep rules in the maintenance loop.
- [x] SN7.3 Expiry and `MaxPerContainer`.
- [x] SN7.4 ~~`SnapshotRetentionSuite`, `SnapshotReclaimSuite`~~ T-SNP-04, T-SNP-10, T-SNP-13, T-SNP-40, T-SNP-41, T-SNP-50, and T-SNP-51 in `SnapshotSuite`.

Acceptance: retention keeps exactly what the rules say, and released space is reclaimed.

Log:

- 2026-12-20: The janitor runs `SnapshotService.RunMaintenanceAsync` before it releases unreferenced extents: due
  schedules (claimed per run, so one node takes each), keep rules, expired snapshots, stale captures and clones, and
  exclusive bytes for snapshots not computed within `Snapshots.ExclusiveBytesIntervalSeconds`. The split is
  `GET /v1.0/containers/{c}/snapshot-space` (live, snapshot-only, and shared bytes) rather than a field of every
  container listing, which would cost a query per container; node statistics gain a `ContainerSnapshots` section
  (`Snapshots` already names the structured snapshot writer's).

### SN8. Surviving a rebuild

Status: Done · Depends on: SN3 · Size: M

- [x] SN8.1 Snapshot manifests written through the driver.
- ~~SN8.2 Sharing manifests with sequence numbers.~~ (S1)
- [x] SN8.3 Rebuild reads ~~both~~ the manifests; "references only" marking generalized.
- [x] SN8.4 ~~`SnapshotRehydrationSuite`~~ T-SNP-14 in `SnapshotSuite`.

Acceptance: dropping the database and rebuilding restores every snapshot, and every clone as an ordinary container.

Log:

- 2026-12-20: A `Ready` snapshot writes `.snapshots/.../{id}.json` through the driver, and deleting it deletes the
  manifest. `RehydrationService` registers the manifests (`SnapshotService.RegisterFromManifestsAsync`) after the live
  objects are back and before unreferenced files are forgotten: a file a live object has is shared, a file only
  snapshots hold gets a `Retained` row and leaves the unreferenced count. A file stops being live with the reclaimer's
  existing mark (the reference query covers snapshot entries), so the rebuild never brings it back as an object. The
  report gains `SnapshotsRestored`; a second rebuild registers nothing twice. A clone is an ordinary container with
  its own files, so it needs nothing. Rehydration, DistributedRehydration, DriverConversion, BackupRebuild,
  ExpiryRehydration, BinaryKeyStorage, DurableSnapshot, and Snapshot suites pass.

### SN9. Memory mode

Status: Done · Depends on: SN0 (S4) · Size: L

- [x] SN9.1 Capture, read, clone, rollback under the container gate; memory accounting.
- [x] SN9.2 `MemorySnapshotSuite` (T-MSN-01 to 06) runs every read, clone, rollback, restore, and RESP path against a
  Memory-mode server.

Acceptance: as decided in S4.

Log:

- 2026-12-20: `MemorySnapshotMethods` implements `ISnapshotMethods` in the Memory metadata driver. A capture takes the
  container gate's write side (waiting at most `Snapshots.MaxCaptureStallMs` for a script) and copies every live entry,
  noncurrent version, and delete marker: a string shares its immutable `MemoryPayload`, a structured value of any type
  (sketches and vector sets included) is deep-copied through `MemoryValueOperations.ToEnvelope` into the snapshot file
  format. Each copy is a payload record under `~snapshots/`, so `SnapshotService` reads them through the Memory storage
  driver unchanged; the driver leaves them out of its extent listing, and container deletion leaves them. The copies'
  accounted bytes are reserved all at once against `MaxMemoryBytes`; a capture that does not fit fails with 507
  `InsufficientStorage` and evicts nothing, and deleting a snapshot releases its bytes. Shared string payloads are
  charged in full, so `snapshot-space` reports every byte as snapshot-only. Rollback, restore, and clones write through
  `ObjectWriteService` (strings, with metadata, attributes, and absolute expiry) and the data-type engine's
  `ValueReplaceAsync` (structured values), so indexes, events, and accounting stay right; a versioned clone replays
  history as ordinary writes, with new version IDs. Memory-mode snapshots have no manifest and are lost on restart.
  MemorySnapshot, Snapshot, MemoryStorageContract, MemoryStorageDriver, and MemoryAccounting suites pass.

- (none yet)

### SN10. Search indexes and vector sets in clones and restores

Status: Done · Depends on: SN5, SN6 · Size: M

- [x] SN10.1 Copy search definitions, aliases, synonyms, dictionaries; bump the catalog; rebuild indexes.
- [x] SN10.2 Confirm vector-set graph rebuild by new extent IDs.
- [x] SN10.3 Remove the `COPY` refusal for vector sets and sketches using the versioning copy SQL (a side benefit).
- [x] SN10.4 `CloneSearchSuite`.

Acceptance: `FT.SEARCH` and `VSIM` on a clone return what they return on the source at the snapshot's instant.

Log:

- 2026-12-20: SN10.3 landed separately (`1c3ed03b`).
- 2026-12-20: A snapshot keeps the container's search catalog, read through the new `ISearchEngine.SearchCatalogExportAsync`
  just before the objects are captured: each index's `FT.CREATE` arguments and every `FT.ALTER` since (base64), its aliases
  and synonym groups, and the dictionaries (`SearchCatalogExport`). It is stored in `snapshots.search_catalog` (migration 21;
  migration 20 is left as applied), in the Memory held record, and in the Durable manifest, which
  `RegisterFromManifestsAsync` writes back, so a rebuild keeps it. A clone (of a snapshot, or of live data through its
  implicit snapshot) and a restore into a `TargetContainer` the restore creates replay the catalog through the engine
  (`SearchCatalogTransfer`: `FT.CREATE`, each `FT.ALTER`, `FT.SYNUPDATE` per group, `FT.ALIASADD`, `FT.DICTADD`) after the
  objects are copied and before the clone is `Ready`, so each index builds from the target's objects and the catalog
  version is bumped by the ordinary commands. `SKIPINITIALSCAN` is left out on replay, since every object is already in
  the target. A definition that cannot be recreated is skipped: logged for a clone (`CloneRecord` has no warnings field,
  and adding one would need a schema change), listed in `Warnings` for a restore. Rollback and restore into an existing
  container leave its definitions alone; their writes reach the indexes through the ordinary paths (Durable change-log
  triggers on `extents`, Memory `ObjectWriteService` and `ValueReplaceAsync`), which T-CSR-04 confirms. The one gap is an
  index created, altered, or dropped between the catalog read and the capture instant. Snapshots taken before this change
  have no catalog; clones of them get no indexes. SN10.2 needed no code: a Durable clone's vector sets have new extent IDs,
  so `VectorSetGraphCache` builds their graphs from rows on first `VSIM` (T-CSR-05). `CloneSearchSuite` (T-CSR-01 to 07,
  Durable and Memory) and T-ENG-FTS-33 added; CloneSearch, CloneSearchMemory, Snapshot, MemorySnapshot,
  SnapshotEnumeration, DurableSchema, and both DataTypeEngineContract suites pass.

### SN11. REST API, OpenAPI, Postman, SDKs, MCP

Status: Done · Depends on: SN4 to SN7, SN19 · Size: L

- [x] SN11.1 Routes in [API surface](#api-surface), registrar class, typed models, OpenAPI.
- [x] SN11.2 Enumeration tests for every collection (clamp at 1000, three pages by skip and token, equal timestamps,
      `GET` equals `POST .../enumerate`, every ordering, empty page).
- [x] SN11.3 WebSocket operations, MCP tools, `docs/REST_API.md`, `docs/MCP_API.md`, Postman folder.
- [x] SN11.4 SDK methods in C#, JavaScript, Python with tests and README sections.

Acceptance: product checklist complete for these surfaces.

Log:

- 2026-12-20: SN11.2 to SN11.4 done (the SN11.1 routes came with SN4). `SnapshotEnumerationSuite` (T-SNE-01 to 08)
  pages container and node-wide snapshots, snapshot objects, and schedules by skip and by token over REST, with rows
  that share a timestamp, and checks the 1000 cap, empty pages, refused paging, and OpenAPI. OpenAPI named 16 schemas
  that were never registered; `SnapshotRoutes.RegisterOpenApi` adds them. The C#, JavaScript, and Python SDKs have a
  method for every route and the five WebSocket operations, tested against the shared fixture
  `sdk/fixtures/snapshots/snapshots.json` and live on Durable. REST, WebSocket, MCP, RESP, and S3 docs; a Postman
  Snapshots folder.
- 2026-12-20: Closed the gaps found on the way. Each list has a `POST .../enumerate` form that returns the same pages
  (T-SNE-09). `maxResults` above 1000 is read as 1000, as the other collections do. Snapshot and schedule
  continuation tokens are checked. Expired objects are left out in the data layer, so pages are full and counts
  match. Schedule names are capped at 64 characters to fit their column (T-SNE-10). A restore reads `KeysBase64`
  (T-SNP-15). Each list has one order (newest first, key order, or name order), so "every ordering" is that one.

### SN12. Node dashboard

Status: Done · Depends on: SN11, SN18 · Size: M

- [x] SN12.1 Route inventory before building.
- [x] SN12.2 Snapshots tab per container (list, create, browse, rollback with confirmation, clone, schedules,
      exclusive bytes); lineage view.
- [x] SN12.3 Six languages; responsive, accessibility, empty, loading, and error states; Playwright coverage.

Acceptance: every API action is available with confirmation for destructive ones.

Log:

- (none yet)
- 2026-12-20: Done on branch (e218d001, 6c4bc23d, 3051db11). Every container gets Snapshots and Lineage tabs: list,
  take, delete, roll back (safety snapshot on by default; turning it off requires typing the container name), restore
  (all, keys, or prefix, optional target), clone from a snapshot or live with progress polling, schedules, and snapshot
  space. A snapshot page browses objects and versions, views or downloads values, restores selected keys. Data >
  Snapshots lists all snapshots with the ContainerSnapshots stats. Route inventory in dashboard/src/utils/snapshots.js.
  Six languages; 20 Vitest tests; modals, visual, and locales QA on Durable and Memory nodes. Built before SN18, so
  SN18 reviews the as-built UI. ~~Open: snapshot string reads ignore Range (SnapshotRoutes OpenStringAsync);~~ (fixed, DXV-04) the UI cannot
  name binary keys for KeysBase64; rows lack IsLatest (the UI infers it from NoncurrentSinceUtc).

### SN13. Warden: RBAC, scoping, audit, ownership

Status: Done · Depends on: SN11, SN18 · Size: L

- [x] SN13.1 `ResourceTypeEnum.Snapshot`, scope map rows for REST, WebSockets, MCP, RESP; coverage evaluation.
- [x] SN13.2 Clone provisioning through `ContainerProvisioningService`.
- [x] SN13.3 `snapshotownership`; start writing `backupownership` (S10); migrations in all four providers.
- [x] SN13.4 Audit records; Warden dashboard pages with i18n.
- [x] SN13.5 Breach-suite rows and ownership-after-delete tests.
- [x] SN13.6 Warden Postman Snapshots folder; `ROUTES.md` rows.

Acceptance: a tenant sees, clones, and rolls back only its own snapshots, including those of deleted containers.

Log:

- 2026-12-20: `ResourceTypeEnum.Snapshot` (scopable to a container, in ContainerAdmin) and scope rows for every REST
  route, WebSocket operation, MCP tool, S3 snapshot read, and `PEPPERX.SNAPSHOT.SELECT`; WardenCoverage passes.
  Migration 4 in all four providers adds `snapshotownership` and rebuilds the never-written `backupownership` with the
  container's frontend and backend names. Owners are written on create, rollback, and backup, and swept before every
  container delete, so a deleted container's snapshots and backups stay the tenant's by old name and by ID (restore
  then needs `TargetContainer`; rollback is 404). Clones go through `ContainerProvisioningService.CloneAsync`. Audit
  records for snapshot create, delete, rollback, restore, and `ContainerCloned`. Breach rows, `WardenSnapshotSuite`, a
  dashboard Snapshots page in six languages, a Postman folder, and `WARDEN.md` rows. The MySQL and SQL Server migration
  SQL has not been run here (only Sqlite and PostgreSQL test databases were available).
- 2026-12-20: Merged after SN11, so the POST enumerate forms got scope rows, body buffering, and rewriting (capped
  `MaxResults`; `Containers` narrowed to backend names), covered in WardenSnapshot.
- Open: a tenant purge deletes the ownership rows but not the tenant's snapshots on the node; a container deleted and
  created again under the same name leaves the old snapshots reachable only through `/v1.0/snapshots` and by ID.

### SN14. Telemetry and Grafana

Status: Done · Depends on: SN3 to SN7 · Size: S

- [x] SN14.1 Metrics and spans in [Telemetry](#telemetry); `docs/TELEMETRY.md` rows.
- [x] SN14.2 Grafana row and the alert rules listed in the [Product checklist](#product-checklist).

Acceptance: fence stalls and clone progress are visible.

Log:

- 2026-12-20: `SnapshotTelemetry` publishes captures by kind and outcome with duration and fence-stall histograms, the
  stall limit as a gauge, fence timeouts (counted where the fence gives up, in both engines, so retried attempts show),
  rollback, restore, and clone durations, clone progress from the live clone records (copies running, oldest age,
  objects and bytes so far) and totals, and snapshot count and exclusive bytes from the maintenance pass. Spans
  `pepperx.container_snapshot.capture`, `.rollback`, `.restore`, `.clone`. The prefix is `pepperx.container_snapshot`
  and `pepperx.clone`, because `pepperx.snapshot.*` already names the structured-value snapshot instruments. A
  Snapshots and clones row on `PepperX - Storage`; alert rules for failed scheduled captures, fence timeouts, and clones
  copying for over an hour in `docker/grafana/provisioning/alerting/pepperx-snapshots.yaml`; `docs/TELEMETRY.md` rows.
  T-TEL-38 checks the instruments and spans.

### SN15. File protocol exposure

Status: Dropped (moved to `FILE_PROTOCOLS_PLAN.md`, 2026-12-20: PepperX has no NFS or SMB frontend yet; the plan that
builds them on OpenNFS and OpenCIFS exposes snapshots through them) · Depends on: SN4, FILE_PROTOCOLS_PLAN FP7 and FP8, SN18 · Size: M

- [ ] SN15.1 Snapshots of filesystem containers capture inode, dirent, and chunk rows (chunks are extents, so
      references apply).
- [ ] SN15.2 NFS `.snapshot/{name}/` read-only directory.
- [ ] SN15.3 SMB Previous Versions (`FSCTL_SRV_ENUMERATE_SNAPSHOTS`, `@GMT-` tokens).
- [ ] SN15.4 Tests with Linux and Windows clients.

Acceptance: a Windows user restores a file from Previous Versions; a Linux user copies one out of `.snapshot`.

Log:

- (none yet)

### SN16. Benchmarks

Status: Dropped (2026-12-20: no long-running benchmarks; targeted tests show the work is correct) · Depends on: SN3, SN5 · Size: M

- [ ] SN16.1 Scenarios for H-S1 to H-S4 in `bench/` and `src/Test.Performance`; images rebuilt every pass.
- [ ] SN16.2 Results and analysis in `docs/SNAPSHOTS.md`.

Acceptance: each hypothesis has a measured answer.

Log:

- (none yet)

### SN17. Documentation

Status: Done (2026-12-21) · Depends on: all others · Size: M

- [x] SN17.1 `docs/SNAPSHOTS.md` (model, consistency, costs, retention, rebuild limits, Memory mode); updates to
      `BACKUPS.md`, `VERSIONING.md`, `README.md`, both `DOCKERHUB_README.md` files, `WARDEN.md`. (Claude, 2026-12-20)
- [x] SN17.2 CHANGELOG entry under 0.6.0; version numbers set to 0.6.0 (maintainer, 2026-12-20). (Claude, 2026-12-20)
- [x] SN17.3 Simulated user session covering snapshot, clone, and rollback journeys.

Acceptance: a user can take, browse, clone, and roll back a snapshot from the docs alone.

Log:

- 2026-12-20: SN17.1. `docs/SNAPSHOTS.md` written from the code: when to use a snapshot, a backup, or versioning; a curl
  walk-through (take, list and browse over REST, S3, and RESP, clone, roll back and undo, delete); the model; the capture
  fence and what writers see; costs and `snapshot-space`; reading on every protocol; rollback, restore, clones (what
  settings are copied), schedules and keep rules; limits and the settings table; rebuild from manifests; Memory mode;
  Warden; events, telemetry, and alerts; the upgrade check; errors. A `Search indexes in clones` section holds the SN10
  placeholder. Short Snapshots paragraphs in `BACKUPS.md`, `VERSIONING.md`, and `MEMORY_MODE.md`; rows in `README.md`
  (two-mode table, capabilities, documentation) and `docs/README.md`; a bullet in both `DOCKERHUB_README.md` files;
  `WARDEN.md` links it. Fixed while there: `WARDEN.md` said a Memory-mode controller answers the snapshot routes
  `409 NotSupportedInMode`, and `RESP_API.md` and `S3_API.md` said snapshots were Durable-mode only; snapshot and clone
  events added to `WEBSOCKETS_API.md`. Found in the code and documented as it behaves: the janitor runs snapshot
  maintenance only inside its extent-reference pass, which needs `IBackupMethods`, so on a Memory controller schedules,
  snapshot expiry, keep rules, and exclusive bytes never run; a clone copies tags, default TTL, multipart expiry,
  protection policy, volatile flag, and versioning state, but not cache or version retention settings (the plan's Clones
  section lists cache and retention); `Snapshots.StaleJobSeconds` exists (default 900) but has no environment variable
  or `PUT /v1.0/admin/settings` field; the OpenAPI note on `POST .../snapshots` still says a node without PostgreSQL
  answers `409 NotSupportedInMode`.
- 2026-12-20: Fixed from the docs review: the janitor now runs snapshot maintenance in Memory mode too (it ran only
  inside the extent-reference pass, which Memory mode skips), covered by T-MSN-07; `Snapshots.StaleJobSeconds` has an
  environment variable and a live settings field; the OpenAPI mode note no longer says Memory mode refuses snapshots;
  the SN10 section of SNAPSHOTS.md is filled in.
- 2026-12-20: SN17.3. `user-testing/2026-12-20-snapshots.md` by a separate agent, on Durable (two controllers) and Memory
  nodes: no Blocker, 2 Majors (a refused clone left a container that blocked its retry; a client that timed out left a rollback or
  restore half done), 8 Minors. All fixed.
- 2026-12-20: SN17.2. The CHANGELOG `[0.6.0]` entry covers the DX changes. The README, both Docker Hub pages, `docker/README.md`,
  the dashboard and SDK READMEs, and the documents that name the current release say 0.6.0; the README introduces snapshots
  and clones, and the upgrade text lists 0.5.0 to 0.6.0 among the releases that change the schema.
- 2026-12-21: The rows of the [Product checklist](#product-checklist) were looked up in the merged code and documents; each is there.

### SN18. UX design pass

Status: Done; SN18.4's review by the maintainer is open · Depends on: SN0 · Size: M

- [x] SN18.1 [HUMAN] Assign the UX designer: a separate agent that did not write the code (maintainer, 2026-12-20).
- [x] SN18.2 Walk the journeys in [Design reviews](#design-reviews) against the current product and the plan.
- [x] SN18.3 Write `design/snapshots/UX.md` with the contents listed in [Design reviews](#design-reviews).
- [ ] SN18.4 [HUMAN] Review with the maintainer (the changes are folded in already, Claude, 2026-12-20); fold changes into this plan, striking out what they replace.

Acceptance: every journey has a design, every new page and dialog has a wireframe and all its states, and the plan agrees with the design.

Log:

- 2026-12-20: `design/snapshots/UX.md` written by a separate agent against the product as built (SN12 and SN13 came
  first): the five journeys, a page inventory, copy, languages, accessibility, and 39 findings (3 Blockers).
- 2026-12-20: Fixed. Server: a rollback preview (`POST .../rollback/preview`, a route of its own so that a server without
  it cannot take it for a rollback), a preview of a schedule's keep rules, create-only schedules (`409` for a name in
  use), a Grafana alert for failed operations, and Warden checks a restore before it creates the target (T-SNP-47, T-SNP-20,
  T-SNP-40, WardenSnapshot). Both dashboards: "Compare with live", what a rollback changes, partial results with Undo,
  schedule previews, value viewer and download in Warden, lineage in Warden, wording in six languages, keyboard and focus.
- 2026-12-20: Left as it is: UX-33, UX-38, and most of UX-34 (all Minor).
- 2026-12-21: The maintainer tried both dashboards in Docker and asked for two changes, both made: a tenant selector of the size of
  what surrounds it in Warden's topbar, and Create snapshot and Create clone in the row menu of the containers list. The plan was then
  archived at the maintainer's request; SN18.4 was not recorded as done.

### SN19. DX design pass

Status: Done · Depends on: SN0 · Size: M

- [x] SN19.1 [HUMAN] Assign the DX reviewer: a separate agent that did not write the code (maintainer, 2026-12-20).
- [x] SN19.2 Write `design/snapshots/DX.md` with the contents listed in [Design reviews](#design-reviews).
- [x] SN19.3 The reviewer writes each DX task against the design in all three SDKs and with curl, and records friction.
- [x] SN19.4 Fold changes into this plan, striking out what they replace.

Acceptance: every route, tool, setting, and error has an example and an agreed name, and the DX tasks read naturally in all three SDKs.

Log:

- 2026-12-20: `design/snapshots/DX.md` written by a separate agent against the build at 65174cb2 (the pass came after the
  code, so it reviews what exists): every route with an example, the three tasks in each SDK, settings, errors, naming,
  a friction log, and 31 findings (2 Blockers, 13 Majors, 16 Minors). Its Status column says what was done with each.
- 2026-12-20: Fixed on the server, in the SDKs, and in the docs: every Blocker and every Major but DX-05. Keep rules refuse
  0; snapshot and clone events reach the SDKs, with `CloneFailed`; a clone waited for that fails is `409 CloneFailed`;
  SDK clone wait helpers; `Succeeded` on rollback and restore; a failed capture gives its name up; `CaptureTimeout` and
  `ClusterUpgradeRequired`; restore needs a selector or `All`; `RetentionDays` 0 keeps until deleted.
- 2026-12-20: DX-13: WebSocket operations and MCP tools for clones, lineage, space, schedule reads, snapshot delete, and
  restore (T-SNP-69, WardenSnapshot Protocols). Merging it with the DX-03 fix showed that Warden dropped its registry row
  for a waited clone whose copy failed, leaving a container on the node that no tenant owned; the row now stays, so the
  tenant can read and delete the partial container (WardenSnapshot CloneFailed).
- 2026-12-20: Deferred: DX-05 (async conventions differ from backups'; the wait helpers cover the need, and changing
  conventions churns every SDK), the async rollback of DX-06 with it, the rename in DX-12 (the structured-value `Snapshots`
  statistics section shipped in a release; the docs say which is which), and the Minors DX-19, DX-20, DX-21, and the
  rename in DX-24, each with its reason in the Status column.

### SN20. UX validation against the implementation

Status: Done (2026-12-21) · Depends on: SN12, SN13 · Size: M

- [x] SN20.1 Walk every journey on the running product; write `user-testing/{date}-snapshots-ux.md`.
- [x] SN20.2 File every Blocker and Major as a task in the item it belongs to; fix; re-run the affected journeys.

Acceptance: a report exists, and no Blocker or Major is open.

Log:

- 2026-12-20: `user-testing/2026-12-20-snapshots-ux.md` by a separate agent, on real Durable and Memory nodes and a real
  Warden: all five journeys work in both dashboards but for one Blocker (in Warden, a deleted container's snapshots were
  out of reach once its name was used again); 2 Majors, 24 Minors. Fixed except UXV-24 and UXV-26 (Minor), each with its
  reason in the report's table.
- 2026-12-21: SN20.2. Re-run by the same reviewer: the Blocker and both Majors are fixed. One new Major (a repeated delete by
  name removed an earlier container's snapshot too) and 5 new Minors, all fixed and covered by tests (T-SNP-73, the Warden lifecycle
  case, and dashboard tests), not walked again. Not checked by anyone: a screen reader, Firefox, Safari, touch, and the
  translations by native speakers.

### SN21. DX validation against the implementation

Status: Done (2026-12-20) · Depends on: SN4, SN11 · Size: M

- [x] SN21.1 Do every DX task from the docs alone in all three SDKs, Postman, and curl; write `user-testing/{date}-snapshots-dx.md`.
- [x] SN21.2 Provoke every documented error and judge its message; fix what does not say what to do.
- [x] SN21.3 File, fix, and re-run as for UX.

Acceptance: a report exists, and no Blocker or Major is open.

Log:

- 2026-12-20: `user-testing/2026-12-20-snapshots-dx.md` by a separate agent: every task can be done from the docs alone,
  in both modes; 2 Blockers, 7 Majors, 15 Minors. The Blockers (a snapshot deleted while a rollback or a clone reads it)
  were found in a build from before SN0.3's snapshot hold, which had fixed them. The rest are fixed, each with its decision
  in the report's table (T-SNP-48, T-SNP-62, T-SNP-63, T-MSN-10): among them, unknown members of a request body are refused, a
  range of a string in a snapshot is `206`, and a capture that cannot read the search indexes fails instead of leaving
  them out.
- 2026-12-20: SN21.3. The same agent ran it again on the fixed build: both Blockers held against deletes, expiry, pruning, and a
  killed hold; every finding fixed but the Postman folder on a Memory node (DXV-07), and 9 new Minors (DXV-25 to DXV-33). Fixed since,
  but for DXV-25 and DXV-31, each with its reason. Those last fixes were checked by tests and by hand, not by the agent.

### SN22. Architecture document and block diagrams

Status: Done · Depends on: SN0 · Size: M

`docs/ARCHITECTURE.md` is the one place that shows how PepperX fits together, with a block diagram for every deployment
mode. Diagrams are Mermaid blocks in the document, so they render on GitHub and change in reviewable diffs. Whichever
of the three plans starts first creates the document; the others update it. Every diagram is kept true to the code:
target diagrams live in the design folder until the code they describe ships.

Deployment modes this plan draws or changes: Memory (snapshots held in the controller's memory under the container gate); Durable single node and scale-out (snapshot entries in PostgreSQL holding extents on storage nodes by reference, manifests in the `_system` namespace); behind Warden (tenant scoping and ownership). `docs/ARCHITECTURE.md` already exists (created by an earlier plan), so SN22.1 is satisfied by updating it.

- [x] SN22.1 If `docs/ARCHITECTURE.md` does not exist, create it from the product as it is today: components
      (controllers, PostgreSQL, extent storage, Switchboard, Warden, dashboards, telemetry), the protocols each exposes,
      where metadata and payloads live, the write and read paths, and one block diagram per deployment mode in use
      today (Memory; Durable with the shared extent volume; either one behind Warden). (Claude, 2026-12-20: it existed, so
      it was updated)
- ~~SN22.2 Draw the target block diagrams for every mode this plan changes in `design/snapshots/ARCHITECTURE.md`, before
      the UX and DX design passes close, so both reviews work from them.~~ (2026-12-20: not needed; the code had shipped
      before the diagrams were drawn, so they went straight into `docs/ARCHITECTURE.md`.)
- [x] SN22.3 Add diagrams for the capture sequence (fence, REPEATABLE READ, entries, manifests), how a clone shares payloads with its source, rollback with its safety snapshot, and what a rebuild restores from storage nodes. (Claude, 2026-12-20)
- [x] SN22.4 As items finish, move what shipped from the target diagrams into `docs/ARCHITECTURE.md`, redraw every
      mode it changed, and remove what no longer exists. The document never describes something that is not built. (Claude, 2026-12-20)
- [x] SN22.5 `README.md` has an Architecture section that explains the deployment modes in a few paragraphs, shows the
      default mode's diagram, and links to `docs/ARCHITECTURE.md`; `docs/README.md` lists it; both
      `DOCKERHUB_README.md` files link to it by its GitHub URL. Updated whenever SN22.4 changes a mode. (Claude, 2026-12-20)
- [x] SN22.6 The DX validation reviewer checks each diagram against the shipped compose files and settings: every
      service, port, and volume in a compose file appears in its mode's diagram, and nothing appears that is not there.

Acceptance: `docs/ARCHITECTURE.md` has a current block diagram for every deployment mode, matches what is built, and is
introduced and linked from the README.

Log:

- 2026-12-20: `docs/ARCHITECTURE.md` gains a Snapshots and clones section: a table of where snapshot metadata and
  payloads live in each mode (the `snapshots`, `snapshot_entries`, `snapshot_schedules`, and `clones` tables, entries
  referencing extents, snapshot files for structured values, manifests as system extents in `_system`; in Memory mode the
  Memory metadata driver under the container gate) and Mermaid diagrams of the capture (fence, `REPEATABLE READ`,
  entries, manifest), a snapshot sharing extents against a clone copying them (S1: a clone shares nothing, so the
  plan's "how a clone shares payloads" is drawn as the copy), rollback with its safety snapshot, and what a rebuild
  restores (`RegisterFromManifestsAsync`; schedules and clone records are not rebuilt). The Where data lives table, the
  component diagram, both Memory diagrams, and the background-work text mention snapshots; the Durable deployment
  diagrams are unchanged, as snapshots add no service, port, or volume. The README's Architecture section and diagram
  mention snapshots; `docs/README.md` and both `DOCKERHUB_README.md` files already link the document. The diagrams were
  checked against the code by reading it, not rendered. SN22.6 is the DX reviewer's.
- 2026-12-20: SN22.6: nothing drawn is missing from a compose file. The telemetry services of the single stack, the published
  telemetry ports, and the `bench` profile were in the text only and are now drawn; all 11 diagrams render with mermaid-cli.

### SN23. RESP and S3 compatibility documents

Status: Done · Depends on: SN4 · Size: S

Asked for by the maintainer with S6 (2026-12-20).

- [x] SN23.1 `docs/RESP_COMPATIBILITY.md`: every Redis command family and how far PepperX supports it, what behaves
      differently, what is not supported, and every command beyond Redis (`PEPPERX.*`, including
      `PEPPERX.SNAPSHOT.SELECT`), each with syntax, replies, and errors.
- [x] SN23.2 `docs/S3_COMPATIBILITY.md`: every S3 operation and how far PepperX supports it, differences, what is not
      supported, and every extension beyond S3 (headers, query parameters such as `x-pepperx-snapshot` and `?snapshot=`).
- [x] SN23.3 Linked from `docs/README.md`, `RESP_API.md`, `S3_API.md`, and `README.md`.

Acceptance: a developer can tell from either document alone whether a command or operation works and how it differs.

Log:

- 2026-12-20: `docs/RESP_COMPATIBILITY.md` lists every Redis 8.12.1 command family (389 of 461 commands answered, the 72
  others named), the subcommands not implemented, the differences, and the four `PEPPERX.*` commands with syntax,
  replies, and errors, including what each kind of command answers in a `PEPPERX.SNAPSHOT.SELECT` session.
  `docs/S3_COMPATIBILITY.md` lists every S3 operation and how it is answered, the refused subresources and headers, the
  differences from Amazon S3, and every extension. Both are linked from `docs/README.md`, `RESP_API.md`, `S3_API.md`,
  and `README.md`.
- 2026-12-20: Fixed what writing them found, so the documents describe the fixed behaviour. `PEPPERX.SNAPSHOT.SELECT`
  in `MULTI` is now refused at once instead of being queued. S3 checks for a snapshot before `partNumber`, and refuses
  the pair with 400. Snapshot reads return user metadata, content headers, and the stored checksum. `HeadBucket` looks
  the snapshot up. An unknown `versionId` gives `NoSuchVersion`. `SCAN ... TYPE` in a session uses Redis's module type
  names. RESP reads existing snapshots when `Snapshots.Enabled` is false, as REST and S3 do. Covered by T-SNP-66.

## Rollout

~~M1, M2, M3.~~ No staged rollout; the maintainer decides when it is released.

**Mixed versions** (done: 65174cb2, `ClusterUpgradeRequired`, T-SNP-68): the new tables are additive, but the capture fence must be honoured by every writer. A node without
SN3 would write through a fence, so the upgrade notes say to upgrade every node before taking a snapshot, and a node
refuses snapshot creation while the `nodes` table shows a peer on an older version.

## Risks

| Risk | Likelihood | Effect | Response |
|---|---|---|---|
| A write path misses the capture fence | Medium | Non-atomic snapshots | SN3.1 lists every path; reference-model test with every write type |
| Fence adds write latency | Medium | Slower writes | Share-mode lock on one row; H-S4 measured; fall back to per-container advisory lock if needed |
| Long captures hold old row versions in PostgreSQL | Medium | Vacuum lag | Captures are bounded by metadata size; telemetry on capture duration |
| ~~Cross-container sharing breaks reclaim~~ | | | Gone with S1: nothing is shared across containers |
| Clones of large containers take time and space | Medium | Slow clone, double space | Copy job in pages with progress; space checked before starting; documented (S1) |
| Memory snapshots exhaust memory | Medium | Failed captures | Accounting before copying; clear error |

## Relationship to the other plans

`archive/STORAGE_BACKEND_PLAN.md`: snapshots hold extents through references, so the distributed driver keeps their shards until
the reclaimer releases them; repair and scrub treat `Retained` extents like any other. `FILE_PROTOCOLS_PLAN.md`:
filesystem containers are snapshotted as rows plus chunk extents, and SN15 exposes them to file clients.

## Requirements compliance and divergences

| Requirement | This plan's position | Why |
|---|---|---|
| Four database providers | Node snapshot tables PostgreSQL only; Warden ownership tables in all four | Node Durable mode is PostgreSQL only. |
| Watson 7, test projects, CI, `benchmarks/`, Postman location | Repository precedent as in `archive/WARDEN_PLAN.md` | As recorded there. |
| No relational DB as BLOB store | Snapshot entries hold metadata only; payloads stay in extents | Satisfied. |
| Unbounded collections | All lists paged; MCP tools take `maxResults`, `skip`, `continuationToken` | Satisfied. |

Everything else in `CODE_STYLE.md`, `BACKEND_ARCHITECTURE.md`, `AUTHENTICATION.md`, `TELEMETRY_REQUIREMENTS.md`,
`REPOSITORY_REQUIREMENTS.md`, `DASHBOARD_STYLE_AND_USABILITY.md`, `I18N.md`, `VERSIONING.md`, and `WRITING_DOCUMENTS.md`
applies as written.

## Evidence and unverified claims

**Read on 2026-12-18:** backup capture, reclaim, restore and their queries; reference queries; structured snapshot
writer; copy, move, and versioning copy paths; Memory store locking and cloning; container model, counters, and delete
path; rehydration; search and vector-set storage; Warden backup authorization and the unused `backupownership` table;
Hydra's snapshot, materialize, and clone design.

**Not verified:**

- That a share-mode row lock per write is cheap enough (H-S4); the alternative is noted in Risks.
- That every write path can take the fence without restructuring scripts and transactions (SN3.1 will list them).
- Every performance target (SN16 dropped).
