# PepperX Snapshots and Clones Plan

Status: **Not started** (drafted 2026-12-18). Nothing in [Decisions](#decisions) has been answered yet.

This plan adds container snapshots and clones. A **snapshot** is a read-only, point-in-time view of a container that
costs almost nothing to take and can be read, listed, restored from, and kept on a schedule. A **clone** is a new,
writable container that starts as an exact copy of a snapshot (or of a live container) and shares every unchanged
payload with its source. Together they give users cheap undo, test copies of production data, reproducible datasets,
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
| SN0 | Decisions and design review | | S | Not started |
| SN1 | Cross-container file sharing | SN0 | L | Not started |
| SN2 | Snapshot model and schema | SN0, SN19 | M | Not started |
| SN3 | Atomic capture | SN1, SN2 | XL | Not started |
| SN4 | Reading snapshots (REST, S3, WebSockets, MCP, RESP) | SN3, SN19 | L | Not started |
| SN5 | Clones | SN3 | XL | Not started |
| SN6 | Restore and rollback | SN3, SN5 | L | Not started |
| SN7 | Space accounting, retention, schedules | SN3 | M | Not started |
| SN8 | Surviving a rebuild | SN3, SN5 | M | Not started |
| SN9 | Memory mode | SN0 (S4) | L | Not started |
| SN10 | Search indexes and vector sets in clones and restores | SN5, SN6 | M | Not started |
| SN11 | REST API, OpenAPI, Postman, SDKs, MCP | SN4 to SN7, SN19 | L | Not started |
| SN12 | Node dashboard | SN11, SN18 | M | Not started |
| SN13 | Warden: RBAC, scoping, audit, ownership | SN11, SN18 | L | Not started |
| SN14 | Telemetry and Grafana | SN3 to SN7 | S | Not started |
| SN15 | File protocol exposure (`.snapshot`, Previous Versions) | SN4, FILE_PROTOCOLS FP7, FP8, SN18 | M | Not started |
| SN16 | Benchmarks | SN3, SN5 | M | Not started |
| SN17 | Documentation and rollout | all others | M | Not started |
| SN18 | UX design pass | SN0 | M | Not started |
| SN19 | DX design pass | SN0 | M | Not started |
| SN20 | UX validation against the implementation | SN12, SN13, SN15 | M | Not started |
| SN21 | DX validation against the implementation | SN4, SN11 | M | Not started |
| SN22 | Architecture document and block diagrams | SN0 | M | Not started |

**Milestones.** M1: SN0 to SN4, SN7, SN11, SN14 (snapshots in Durable mode). M2: SN5, SN6, SN8, SN10 (clones and
rollback). M3: SN9, SN12, SN13, SN15 to SN17.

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
| Docs | `docs/ARCHITECTURE.md` with a block diagram per deployment mode, linked and discussed in `README.md` (SN22); `docs/SNAPSHOTS.md`, `BACKUPS.md`, `VERSIONING.md`, `REST_API.md`, `MCP_API.md`, `TELEMETRY.md`, `WARDEN.md`, `README.md`, both `DOCKERHUB_README.md` files | SN17, SN22 |
| CHANGELOG | One entry per milestone | SN17 |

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

Open. The draft's recommendation is listed first.

| # | Question | Recommendation | Affects |
|---|---|---|---|
| S1 | How do files become shareable across containers, given a rebuild assigns a file by its header? | **Ownership moves out of the header for shared files.** A shared file keeps its original header; the rows that share it are recorded in a manifest (SN8) that a rebuild reads. No bytes are copied. | SN1, SN5, SN8 |
| S2 | How is a capture made atomic across strings and structured values? | **One `REPEATABLE READ` transaction that references strings and current structured snapshot files, plus a short per-container capture fence** that makes writers to that container wait while the transaction takes its snapshot (`Snapshots.MaxCaptureStallMs`, default 200). Structured values whose snapshot file is stale get their member rows copied into snapshot-owned rows inside the same transaction (no file needed at capture time; a file is written afterwards). | SN3 |
| S3 | Noncurrent versions in a snapshot? | **Optional per snapshot** (`includeVersions`, default false), as backups do. | SN3 |
| S4 | Memory mode | **Supported**, with full copies of mutable values and shared string payloads, taken under the container gate's write side, counted against `MaxMemoryBytes`, lost on restart (documented). | SN9 |
| S5 | Expiry in snapshots | **Evaluated at the snapshot's instant for reads of the snapshot; a clone keeps the source's expiry times and they run from "now" in the clone** (a key due in 5 minutes expires in 5 minutes in the clone). | SN4, SN5 |
| S6 | RESP access to snapshots | **Read-only via `PEPPERX.SNAPSHOT.SELECT <container> <snapshot>`**, after which writes answer `READONLY`. No RESP database index for snapshots. | SN4 |
| S7 | Clone of a live container (no explicit snapshot) | **Allowed: an implicit snapshot is taken, then cloned; the implicit snapshot is released when the clone no longer shares anything with it, or kept if the user asks.** | SN5 |
| S8 | Rollback semantics | **Replace the container's live state with the snapshot's, as one operation per container, keeping noncurrent versions if versioning is on, and taking a safety snapshot first** (`preserveCurrent`, default true). | SN6 |
| S9 | Retention model | **Per-container schedules (cron plus keep-last N, keep-hourly, keep-daily, keep-weekly) and per-snapshot expiry**, run by the maintenance loop with an advisory lock. | SN7 |
| S10 | Warden ownership records | **Write `backupownership` for backups now and add `snapshotownership`**, so a deleted tenant container's snapshots and backups remain visible to the tenant's administrators. | SN13 |

## Model

New tables (PostgreSQL, migration in SN2):

| Table | Columns (beyond `created_utc`, `last_update_utc`) | Notes |
|---|---|---|
| `snapshots` | `id` (`snp_`), `container_id`, `container_name`, `name`, `description`, `state` (Capturing, Ready, Failed, Deleting), `as_of_utc`, `as_of_seq` (`version_seq` high-water mark), `include_versions`, `object_count`, `total_bytes`, `exclusive_bytes`, `expires_utc`, `schedule_id`, `kind` (Manual, Scheduled, Implicit, Safety), `error` | Name unique per container. |
| `snapshot_entries` | `snapshot_id`, `object_key bytea`, `version_id`, `extent_id`, `value_type`, `size_bytes`, `expires_utc`, attributes, labels and tags as columns or child tables | One row per captured key (and per version when `include_versions`). `extent_id` references `extents` with `ON DELETE RESTRICT`, like `backup_extents`. |
| `snapshot_schedules` | `id` (`sch_`), `container_id`, `cron`, `keep_last`, `keep_hourly`, `keep_daily`, `keep_weekly`, `include_versions`, `enabled`, `next_run_utc` | |
| `clones` | `container_id` (the clone), `source_container_id`, `source_snapshot_id`, `created_utc` | Lineage, for display and for releasing implicit snapshots. |

`ExtentReferenceQueries.Referenced` gains `snapshot_entries`, so the reclaimer keeps any extent a snapshot holds as
`Retained`, with no change to the reclaimer itself. Entries are copies of metadata, not pointers to the live rows, so a
snapshot is unaffected when the live row changes or is deleted.

## Capture

A capture (`SnapshotService.CreateAsync`) runs these steps.

1. Insert the `snapshots` row as `Capturing`.
2. Raise the container's capture fence: a row lock on the container's `container_capture` row that every write path
   to the container already takes in share mode (one extra indexed lock per write; measured in SN16). Writers queue
   for at most `MaxCaptureStallMs`; if the capture has not taken its snapshot by then, it gives up and retries, and
   after `CaptureAttempts` it fails.
3. Open a `REPEATABLE READ` transaction and run one cheap statement so PostgreSQL fixes the transaction's snapshot.
   Release the fence. Writers continue; the capture transaction sees the container as it was.
4. Within that transaction: insert `snapshot_entries` for every live string (and noncurrent, when asked) with
   `INSERT ... SELECT`; for each structured value whose current snapshot file matches the live version, reference that
   file; for each whose file is stale, copy its member rows into snapshot-owned rows (the versioning copy SQL,
   `MemberCopySql`, already handles every type including vector sets and sketches) and enter the new row.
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
| REST | `GET /v1.0/containers/{c}/snapshots/{s}/objects` (paged), `GET .../objects/{key}`, `HEAD`, ranges |
| S3 | The `x-pepperx-snapshot` request header or the `?snapshot=` query parameter on `GetObject`, `HeadObject`, and `ListObjectsV2` (a bucket name cannot carry it, since `@` is not valid there); writes with either are refused with 405 |
| WebSockets, MCP | `snapshot` parameter on read and list operations; MCP list tools paged |
| RESP | `PEPPERX.SNAPSHOT.SELECT` (S6); reads served from snapshot entries; `SCAN`, `KEYS`, `TYPE`, `TTL` reflect the snapshot's instant |
| Files | `.snapshot/{name}/` over NFS, Previous Versions over SMB (SN15) |

Reads go through the normal read path with the snapshot entry's extent ID, so leases, lease-free small reads, checksum
verification, and the distributed driver all apply. Structured values in a snapshot are served from their snapshot-owned
rows or their snapshot file.

## Clones

A clone is a new container whose rows are created from a snapshot's entries:

- **Strings** get new extent rows in the clone with `file_extent_id` pointing at the shared file. No bytes move. A write
  to the clone replaces its row as usual; the shared file stays until nothing references it.
- **Structured values** get member rows copied with the versioning copy SQL (O(value size), done in pages by a clone
  job). A large clone is therefore usable for strings at once and for structured values as the job progresses; while it
  runs, reads of a structured key not yet copied are served from the snapshot.
- **Container settings** (cache, versioning, retention, TTL, tags) are copied; the RESP database index is not (the clone
  gets the next free one, or none).
- **Search definitions** are copied and indexes rebuilt (SN10). Vector-set graphs rebuild on first read, keyed by the new
  extent IDs.
- **Expiry** follows S5.

Clone creation returns once the container and its string rows exist; `GET /v1.0/containers/{name}` shows `cloneState`
(`Copying`, `Ready`) and progress.

The string-sharing rule is the one change that touches existing behavior: `CanShareFile` must allow sharing a file whose
header names another container (S1). SN1 makes that safe for reclaim and SN8 for rebuild.

## Restore and rollback

- **Rollback in place** (`POST /v1.0/containers/{c}/snapshots/{s}/rollback`): take a safety snapshot (S8), then, as one
  job per container, replace live rows with the snapshot's (strings shared, structured copied), delete keys absent from
  the snapshot, and bump the container's change counter. Clients see the container change as one event stream
  (`Modified` events per key plus `SnapshotRolledBack`).
- **Restore keys**: `POST .../restore` with a key list or prefix copies selected keys from a snapshot into the live
  container or another container (string sharing applies).
- Backups' restore gains string sharing across containers through SN1, so restoring a backup into a new container stops
  copying bytes.

## Space, retention, and schedules

- `total_bytes` is the snapshot's logical size. `exclusive_bytes` is what deleting it would free (extents referenced
  only by this snapshot), computed by a periodic job and shown in listings.
- Container statistics show live bytes, snapshot-exclusive bytes, and shared bytes separately.
- Schedules (S9) run in the maintenance loop under an advisory lock, take snapshots, and prune by the keep rules.
  Snapshots also expire by `expires_utc`. Deleting a snapshot removes its entries; the reclaimer then releases extents
  no longer referenced.
- `Snapshots.MaxPerContainer` (default 256) caps manual and scheduled snapshots.

## Surviving a rebuild

A rebuild from storage restores containers from manifests and objects from extent headers. Snapshots and clones need
two additions:

- **Snapshot manifests.** On `Ready`, each snapshot's entries are exported to `.snapshots/{containerId}/{snapshotId}.json`
  (streamed, written durably through the driver like backup exports). A rebuild reads them and recreates `snapshots` and
  `snapshot_entries`. Structured values copied at capture time have snapshot files written after capture (step 5), and
  the manifest names them.
- **Shared rows.** Rows that share a file with `file_extent_id` are recorded in a per-container sharing manifest
  (`.sharing/{containerId}.json`, rewritten in batches by the maintenance loop, with a sequence number so a rebuild
  knows how current it is). A rebuild recreates the sharing rows from it; anything written after the last manifest
  flush is lost exactly as unsnapshotted structured values are lost today, and the docs say so.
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
| `GET /.../snapshots/{s}/objects`, `GET/HEAD /.../snapshots/{s}/objects/{key}` | Read in place |
| `POST /.../snapshots/{s}/rollback`, `POST /.../snapshots/{s}/restore` | Rollback, selective restore |
| `POST /.../snapshots/{s}/clone`, `POST /v1.0/containers/{c}/clone` | Clone from a snapshot or live |
| `GET/POST/PUT/DELETE /v1.0/containers/{c}/snapshot-schedules` | Schedules |
| `GET /v1.0/containers/{c}/lineage` | Clone lineage |

WebSocket operations and MCP tools mirror these (MCP: list and read tools, plus create; rollback and delete are not MCP
tools, so an agent cannot destroy data through them). SDKs in C#, JavaScript, and Python gain the same methods. Events:
`SnapshotCreated`, `SnapshotDeleted`, `SnapshotRolledBack`, `CloneCreated`, `CloneReady`.

## Settings

| Setting | Default | Range | Live? |
|---|---|---|---|
| `Snapshots.Enabled` | true | | Live |
| `Snapshots.MaxPerContainer` | 256 | 1 to 10000 | Live |
| `Snapshots.MaxCaptureStallMs` | 200 | 10 to 10000 | Live |
| `Snapshots.CaptureAttempts` | 3 | 1 to 10 | Live |
| `Snapshots.CloneCopyBatchSize` | 500 | 10 to 10000 | Live |
| `Snapshots.SharingManifestIntervalSeconds` | 60 | 5 to 3600 | Live |
| `Snapshots.ExclusiveBytesIntervalSeconds` | 3600 | 60 to 86400 | Live |

## Telemetry

Capture duration and fence stall histograms; captures, clones, rollbacks, and schedule runs by outcome; clone copy
progress gauge; snapshot count and exclusive bytes gauges; sharing manifest lag. Labels: operation, outcome, kind. No
container or snapshot names on metrics. Grafana: a Snapshots row on the existing storage dashboard.

## Tests

In `src/Test.Shared`, run by all three runners.

| Suite | Covers |
|---|---|
| `SnapshotCaptureSuite` | Atomicity: concurrent writers to strings and structured values, then compare the snapshot with a reference model of the instant; fence stall bound; retries; failure leaves no references |
| `SnapshotReadSuite` | Every protocol reads a snapshot; writes refused; expiry at the snapshot's instant; versions included or not |
| `CloneSuite` | Shared strings, copied structured values (every type, vector sets and sketches included), independence in both directions, implicit snapshots, progress, reads during copy |
| `RollbackSuite` | Rollback with and without versioning, safety snapshot, events, selective restore |
| `SnapshotReclaimSuite` | Extents held by snapshots stay `Retained`; deleting the last holder releases them; interaction with backups and versioning retention |
| `SnapshotRetentionSuite` | Schedules, keep rules, expiry, max per container |
| `SnapshotRehydrationSuite` | Rebuild restores snapshots, clones, and sharing rows from manifests |
| `MemorySnapshotSuite` | Memory mode behavior per S4 |
| `CloneSearchSuite` | Search definitions copied, indexes rebuilt, vector graphs rebuilt |
| Warden suites | Scope map coverage, tenant isolation (breach rows), ownership after container deletion, audit |

## Performance targets

| Hypothesis | Target |
|---|---|
| H-S1: snapshot of a container with 10 million strings | under 30 s, writers stalled under `MaxCaptureStallMs` |
| H-S2: write throughput while a capture runs | at least 90% of baseline |
| H-S3: clone of 10 million strings ready for string reads | under 60 s, zero payload bytes written |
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
| UX validation | After the items a milestone ships are Done on branch, and again for every later milestone | The running product, built from the branch, with the same journeys | `user-testing/{date}-snapshots-ux.md`: each journey walked end to end in both dashboards, in all six languages for copy and layout, on a narrow and a wide screen, with keyboard only; findings table |
| DX validation | Same timing as UX validation | The running product, the published SDK packages from the branch, the docs as written | `user-testing/{date}-snapshots-dx.md`: each DX task done from the docs alone in all three SDKs, with Postman, and with curl; errors provoked on purpose and judged on whether they say what to do; findings table |

Each validation report has a findings table: ID, severity (Blocker, Major, Minor), surface, finding, decision (Fix, or
Defer with a reason), and the item the fix lands in. Blockers and Majors are fixed before the milestone ships and the
validation is run again for what they touched; Minors are fixed or deferred with a reason. A validation pass is Done
when no Blocker or Major is open. Design-pass findings that change this plan's text are made here, with the old text
struck out. Validation runs alongside, not instead of, the simulated user session in `SIMULATED_USER_TESTING.md`.

**UX journeys**

1. Take a snapshot, browse it, download a file from it, and compare it with the live container.
2. Roll back a container, understand the safety snapshot, and undo the rollback.
3. Clone a container for testing and see clone progress, lineage, and shared space.
4. Set a schedule with keep rules and understand what will be deleted and how much space it frees.
5. As a Warden tenant administrator, do the above for the tenant's containers, including one that has been deleted.
6. Restore a file from `.snapshot` on Linux and from Previous Versions on Windows.

**DX tasks**

1. Create a snapshot, list its objects with paging, read an object, and roll back, in each SDK.
2. Read from a snapshot over S3 with the header and the query parameter, with AWS SDKs as well as PepperX SDKs.
3. Use `PEPPERX.SNAPSHOT.SELECT` from redis-cli and a Redis client library, and read the refusal on a write.
4. Subscribe to snapshot and clone events over WebSockets.

## Work items

### SN0. Decisions and design review

Status: Not started · Depends on: none · Size: S

- [ ] SN0.1 [HUMAN] Answer S1 to S10.
- [ ] SN0.2 Rewrite sections the answers change; strike out what they replace.
- [ ] SN0.3 Review the capture sequence with someone who did not write it; record it in the Log.

Acceptance: decisions answered and reflected in the text.

Log:

- (none yet)

### SN1. Cross-container file sharing

Status: Not started · Depends on: SN0 (S1) · Size: L

- [ ] SN1.1 `CanShareFile` permits a file whose header names another container; reclaim and `Retained` logic verified
      for owners in other (or deleted) containers.
- [ ] SN1.2 Backup restore into another container shares instead of copying.
- [ ] SN1.3 Tests for reclaim ordering across containers.

Acceptance: restoring a backup into a new container writes no payload bytes, and deleting either container never
destroys a file the other still uses.

Log:

- (none yet)

### SN2. Snapshot model and schema

Status: Not started · Depends on: SN0, SN19 · Size: M

- [ ] SN2.1 Migration: tables in [Model](#model), `container_capture` rows, indexes.
- [ ] SN2.2 `ISnapshotMethods` (domain-specific methods) with SQL in `Queries/`.
- [ ] SN2.3 `ExtentReferenceQueries.Referenced` includes `snapshot_entries`.
- [ ] SN2.4 Models with PrettyId prefixes `snp_`, `sch_`.

Acceptance: schema migrates forward from 15 on an existing database.

Log:

- (none yet)

### SN3. Atomic capture

Status: Not started · Depends on: SN1, SN2 · Size: XL

- [ ] SN3.1 Capture fence taken in share mode by every write path to a container (strings, structured, metadata,
      expiry, deletes, multipart complete, scripts, transactions).
- [ ] SN3.2 Capture sequence in [Capture](#capture) with retries and failure handling.
- [ ] SN3.3 Structured member copy into snapshot-owned rows; deferred snapshot files.
- [ ] SN3.4 `SnapshotCreated` event.
- [ ] SN3.5 `SnapshotCaptureSuite` with a reference model.
- [ ] SN3.6 Backups use the same sequence; `BACKUPS.md` consistency note updated.

Acceptance: under concurrent writers, every snapshot equals the reference model at one instant; H-S1 and H-S2 measured.

Log:

- (none yet)

### SN4. Reading snapshots

Status: Not started · Depends on: SN3, SN19 · Size: L

- [ ] SN4.1 Read path by snapshot entry for REST, S3 (header and query), WebSockets, MCP.
- [ ] SN4.2 `PEPPERX.SNAPSHOT.SELECT` and read-only RESP session state.
- [ ] SN4.3 Expiry at the snapshot's instant (S5).
- [ ] SN4.4 `SnapshotReadSuite`.

Acceptance: every read operation works against a snapshot and every write is refused with a clear error.

Log:

- (none yet)

### SN5. Clones

Status: Not started · Depends on: SN3 · Size: XL

- [ ] SN5.1 Clone creation: container, settings, string sharing rows, lineage.
- [ ] SN5.2 Clone job for structured values in pages; reads fall through to the snapshot until copied.
- [ ] SN5.3 Implicit snapshots for live clones (S7).
- [ ] SN5.4 `CloneSuite`.

Acceptance: H-S3 met; writes to a clone and its source are independent.

Log:

- (none yet)

### SN6. Restore and rollback

Status: Not started · Depends on: SN3, SN5 · Size: L

- [ ] SN6.1 Rollback job with safety snapshot and events.
- [ ] SN6.2 Selective restore by key list or prefix.
- [ ] SN6.3 `RollbackSuite`.

Acceptance: rollback returns the container to the snapshot exactly, and the safety snapshot can undo it.

Log:

- (none yet)

### SN7. Space accounting, retention, schedules

Status: Not started · Depends on: SN3 · Size: M

- [ ] SN7.1 Exclusive bytes job; container statistics split.
- [ ] SN7.2 Schedules and keep rules in the maintenance loop.
- [ ] SN7.3 Expiry and `MaxPerContainer`.
- [ ] SN7.4 `SnapshotRetentionSuite`, `SnapshotReclaimSuite`.

Acceptance: retention keeps exactly what the rules say, and released space is reclaimed.

Log:

- (none yet)

### SN8. Surviving a rebuild

Status: Not started · Depends on: SN3, SN5 · Size: M

- [ ] SN8.1 Snapshot manifests written through the driver.
- [ ] SN8.2 Sharing manifests with sequence numbers.
- [ ] SN8.3 Rebuild reads both; "references only" marking generalized.
- [ ] SN8.4 `SnapshotRehydrationSuite`.

Acceptance: dropping the database and rebuilding restores every snapshot and every clone's shared rows up to the last
manifest flush.

Log:

- (none yet)

### SN9. Memory mode

Status: Not started · Depends on: SN0 (S4) · Size: L

- [ ] SN9.1 Capture, read, clone, rollback under the container gate; memory accounting.
- [ ] SN9.2 `MemorySnapshotSuite`; Memory targets for the read and clone suites.

Acceptance: as decided in S4.

Log:

- (none yet)

### SN10. Search indexes and vector sets in clones and restores

Status: Not started · Depends on: SN5, SN6 · Size: M

- [ ] SN10.1 Copy search definitions, aliases, synonyms, dictionaries; bump the catalog; rebuild indexes.
- [ ] SN10.2 Confirm vector-set graph rebuild by new extent IDs.
- [ ] SN10.3 Remove the `COPY` refusal for vector sets and sketches using the versioning copy SQL (a side benefit).
- [ ] SN10.4 `CloneSearchSuite`.

Acceptance: `FT.SEARCH` and `VSIM` on a clone return what they return on the source at the snapshot's instant.

Log:

- (none yet)

### SN11. REST API, OpenAPI, Postman, SDKs, MCP

Status: Not started · Depends on: SN4 to SN7, SN19 · Size: L

- [ ] SN11.1 Routes in [API surface](#api-surface), registrar class, typed models, OpenAPI.
- [ ] SN11.2 Enumeration tests for every collection (clamp at 1000, three pages by skip and token, equal timestamps,
      `GET` equals `POST .../enumerate`, every ordering, empty page).
- [ ] SN11.3 WebSocket operations, MCP tools, `docs/REST_API.md`, `docs/MCP_API.md`, Postman folder.
- [ ] SN11.4 SDK methods in C#, JavaScript, Python with tests and README sections.

Acceptance: product checklist complete for these surfaces.

Log:

- (none yet)

### SN12. Node dashboard

Status: Not started · Depends on: SN11, SN18 · Size: M

- [ ] SN12.1 Route inventory before building.
- [ ] SN12.2 Snapshots tab per container (list, create, browse, rollback with confirmation, clone, schedules,
      exclusive bytes); lineage view.
- [ ] SN12.3 Six languages; responsive, accessibility, empty, loading, and error states; Playwright coverage.

Acceptance: every API action is available with confirmation for destructive ones.

Log:

- (none yet)

### SN13. Warden: RBAC, scoping, audit, ownership

Status: Not started · Depends on: SN11, SN18 · Size: L

- [ ] SN13.1 `ResourceTypeEnum.Snapshot`, scope map rows for REST, WebSockets, MCP, RESP; coverage evaluation.
- [ ] SN13.2 Clone provisioning through `ContainerProvisioningService`.
- [ ] SN13.3 `snapshotownership`; start writing `backupownership` (S10); migrations in all four providers.
- [ ] SN13.4 Audit records; Warden dashboard pages with i18n.
- [ ] SN13.5 Breach-suite rows and ownership-after-delete tests.
- [ ] SN13.6 Warden Postman Snapshots folder; `ROUTES.md` rows.

Acceptance: a tenant sees, clones, and rolls back only its own snapshots, including those of deleted containers.

Log:

- (none yet)

### SN14. Telemetry and Grafana

Status: Not started · Depends on: SN3 to SN7 · Size: S

- [ ] SN14.1 Metrics and spans in [Telemetry](#telemetry); `docs/TELEMETRY.md` rows.
- [ ] SN14.2 Grafana row and the alert rules listed in the [Product checklist](#product-checklist).

Acceptance: fence stalls and clone progress are visible.

Log:

- (none yet)

### SN15. File protocol exposure

Status: Not started · Depends on: SN4, FILE_PROTOCOLS_PLAN FP7 and FP8, SN18 · Size: M

- [ ] SN15.1 Snapshots of filesystem containers capture inode, dirent, and chunk rows (chunks are extents, so
      references apply).
- [ ] SN15.2 NFS `.snapshot/{name}/` read-only directory.
- [ ] SN15.3 SMB Previous Versions (`FSCTL_SRV_ENUMERATE_SNAPSHOTS`, `@GMT-` tokens).
- [ ] SN15.4 Tests with Linux and Windows clients.

Acceptance: a Windows user restores a file from Previous Versions; a Linux user copies one out of `.snapshot`.

Log:

- (none yet)

### SN16. Benchmarks

Status: Not started · Depends on: SN3, SN5 · Size: M

- [ ] SN16.1 Scenarios for H-S1 to H-S4 in `bench/` and `src/Test.Performance`; images rebuilt every pass.
- [ ] SN16.2 Results and analysis in `docs/SNAPSHOTS.md`.

Acceptance: each hypothesis has a measured answer.

Log:

- (none yet)

### SN17. Documentation and rollout

Status: Not started · Depends on: all others · Size: M

- [ ] SN17.1 `docs/SNAPSHOTS.md` (model, consistency, costs, retention, rebuild limits, Memory mode); updates to
      `BACKUPS.md`, `VERSIONING.md`, `README.md`, both `DOCKERHUB_README.md` files, `WARDEN.md`.
- [ ] SN17.2 CHANGELOG entries; [HUMAN] version proposal.
- [ ] SN17.3 Simulated user session covering snapshot, clone, and rollback journeys.

Acceptance: a user can take, browse, clone, and roll back a snapshot from the docs alone.

Log:

- (none yet)

### SN18. UX design pass

Status: Not started · Depends on: SN0 · Size: M

- [ ] SN18.1 [HUMAN] Assign the UX designer; record who in the Log.
- [ ] SN18.2 Walk the journeys in [Design reviews](#design-reviews) against the current product and the plan.
- [ ] SN18.3 Write `design/snapshots/UX.md` with the contents listed in [Design reviews](#design-reviews).
- [ ] SN18.4 Review with the maintainer; fold changes into this plan, striking out what they replace.

Acceptance: every journey has a design, every new page and dialog has a wireframe and all its states, and the plan agrees with the design.

Log:

- (none yet)

### SN19. DX design pass

Status: Not started · Depends on: SN0 · Size: M

- [ ] SN19.1 [HUMAN] Assign the DX reviewer; record who in the Log.
- [ ] SN19.2 Write `design/snapshots/DX.md` with the contents listed in [Design reviews](#design-reviews).
- [ ] SN19.3 The reviewer writes each DX task against the design in all three SDKs and with curl, and records friction.
- [ ] SN19.4 Fold changes into this plan, striking out what they replace.

Acceptance: every route, tool, setting, and error has an example and an agreed name, and the DX tasks read naturally in all three SDKs.

Log:

- (none yet)

### SN20. UX validation against the implementation

Status: Not started · Depends on: SN12, SN13, SN15 · Size: M

- [ ] SN20.1 Walk every journey on the running product; write `user-testing/{date}-snapshots-ux.md`.
- [ ] SN20.2 File every Blocker and Major as a task in the item it belongs to; fix; re-run the affected journeys.
- [ ] SN20.3 Repeat for each milestone that ships new UI.

Acceptance: a report exists for each milestone, and no Blocker or Major is open.

Log:

- (none yet)

### SN21. DX validation against the implementation

Status: Not started · Depends on: SN4, SN11 · Size: M

- [ ] SN21.1 Do every DX task from the docs alone in all three SDKs, Postman, and curl; write `user-testing/{date}-snapshots-dx.md`.
- [ ] SN21.2 Provoke every documented error and judge its message; fix what does not say what to do.
- [ ] SN21.3 File, fix, and re-run as for UX; repeat for each milestone that ships new API.

Acceptance: a report exists for each milestone, and no Blocker or Major is open.

Log:

- (none yet)

### SN22. Architecture document and block diagrams

Status: Not started · Depends on: SN0 · Size: M

`docs/ARCHITECTURE.md` is the one place that shows how PepperX fits together, with a block diagram for every deployment
mode. Diagrams are Mermaid blocks in the document, so they render on GitHub and change in reviewable diffs. Whichever
of the three plans starts first creates the document; the others update it. Every diagram is kept true to the code:
target diagrams live in the design folder until the code they describe ships.

Deployment modes this plan draws or changes: Memory (snapshots held in the controller's memory under the container gate); Durable single node and scale-out (snapshot entries in PostgreSQL holding extents on storage nodes by reference, manifests in the `_system` namespace); behind Warden (tenant scoping and ownership).

- [ ] SN22.1 If `docs/ARCHITECTURE.md` does not exist, create it from the product as it is today: components
      (controllers, PostgreSQL, extent storage, Switchboard, Warden, dashboards, telemetry), the protocols each exposes,
      where metadata and payloads live, the write and read paths, and one block diagram per deployment mode in use
      today (Memory; Durable with the shared extent volume; either one behind Warden).
- [ ] SN22.2 Draw the target block diagrams for every mode this plan changes in `design/snapshots/ARCHITECTURE.md`, before
      the UX and DX design passes close, so both reviews work from them.
- [ ] SN22.3 Add diagrams for the capture sequence (fence, REPEATABLE READ, entries, manifests), how a clone shares payloads with its source, rollback with its safety snapshot, and what a rebuild restores from storage nodes.
- [ ] SN22.4 At each milestone, move what shipped from the target diagrams into `docs/ARCHITECTURE.md`, redraw every
      mode it changed, and remove what no longer exists. The document never describes something that is not built.
- [ ] SN22.5 `README.md` has an Architecture section that explains the deployment modes in a few paragraphs, shows the
      default mode's diagram, and links to `docs/ARCHITECTURE.md`; `docs/README.md` lists it; both
      `DOCKERHUB_README.md` files link to it by its GitHub URL. Updated whenever SN22.4 changes a mode.
- [ ] SN22.6 The DX validation reviewer checks each diagram against the shipped compose files and settings: every
      service, port, and volume in a compose file appears in its mode's diagram, and nothing appears that is not there.

Acceptance: `docs/ARCHITECTURE.md` has a current block diagram for every deployment mode, matches what is built, and is
introduced and linked from the README.

Log:

- (none yet)

## Rollout

1. **M1**: snapshots in Durable mode, read in place, retention. Backups switch to atomic capture in the same release.
2. **M2**: clones, rollback, rebuild support, search in clones.
3. **M3**: Memory mode, dashboards, Warden, file protocol exposure.
4. **Mixed versions**: the new tables are additive, but the capture fence must be honoured by every writer. A node
   without SN3 would write through a fence, so the upgrade notes say to upgrade every node before taking a snapshot, and
   a node refuses snapshot creation while the `nodes` table shows a peer on an older schema version.

## Risks

| Risk | Likelihood | Effect | Response |
|---|---|---|---|
| A write path misses the capture fence | Medium | Non-atomic snapshots | SN3.1 lists every path; reference-model test with every write type |
| Fence adds write latency | Medium | Slower writes | Share-mode lock on one row; H-S4 measured; fall back to per-container advisory lock if needed |
| Long captures hold old row versions in PostgreSQL | Medium | Vacuum lag | Captures are bounded by metadata size; telemetry on capture duration |
| Cross-container sharing breaks reclaim | Low | Data loss | SN1 tests; reclaim is still one place |
| Sharing manifest lag loses rows on rebuild | Medium | Clone rows missing after rebuild | Documented bound; interval setting; rebuild reports the manifest sequence |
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
- SMB Previous Versions details in OpenCIFS (SN15.3 depends on library support not yet checked).
- Every performance target (SN16).
