# Changelog

All notable changes to PepperX are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project adheres to
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [0.6.0] - Unreleased

Containers get **snapshots** and **clones**. A snapshot is a read-only view of a container at one instant: every object, noncurrent version,
and delete marker, held by reference, so taking one copies no payload. A clone is a new, independent container with the contents of a
snapshot or of a container now. A container can be rolled back to a snapshot, or objects restored from one. Both modes are supported.
`docs/SNAPSHOTS.md` describes it all.

### Upgrade notes

- **Upgrade every node before taking a snapshot.** A node from before 0.6.0 writes through the capture fence. Until every live node runs
  0.6.0, a snapshot (and a clone of live data, which takes one) is refused with `409 ClusterUpgradeRequired` naming the older node.
- **Never start an older node again once a snapshot exists.** It does not know that snapshots hold payloads, and destroys the files of objects
  it overwrites or deletes, which the snapshot then cannot give back.
- **Migrations add tables and change nothing that exists.** Migration 20 adds the snapshot, schedule, and clone tables. In Warden, migration 4
  adds `snapshotownership` and rebuilds `backupownership`, which no earlier version wrote.
- **Memory-mode snapshots live in memory.** Their copies count against `Storage.Memory.MaxMemoryBytes`, and they are gone after a restart.

### Added

- **Snapshots** over REST, S3, RESP, WebSockets, and MCP, and in the three SDKs. A short fence (`Snapshots.MaxCaptureStallMs`, default 200 ms)
  and a `REPEATABLE READ` transaction fix the instant; writers wait at most that long. List, read, and page a snapshot's objects as on a live
  container, including noncurrent versions; read them over S3 with `x-pepperx-snapshot` or `?snapshot=`, and over RESP after
  `PEPPERX.SNAPSHOT.SELECT`, which answers `READONLY` to writes.
- **Rollback** makes a container match a snapshot, after taking a safety snapshot it can be rolled back to. **Selective restore** copies some or
  all of a snapshot's objects into the container or another one; the request names `Keys`, `KeysBase64`, or `Prefix`, or sets `All`, so an
  empty body restores nothing. Both results carry `Succeeded`, false when any key failed. `POST .../rollback/preview`
  answers which keys a rollback would restore and delete, and changes nothing. A client that gives up does not leave a container
  half rolled back or restored: the controller finishes the work.
- **Clones** of a snapshot, or of a container now through an implicit snapshot that is deleted when the copy finishes (`KeepSnapshot` keeps
  it). The clone's progress and lineage can be read; the container's settings are copied, its RESP database index is not. With `Wait`, a copy
  that fails answers `409 CloneFailed` with the clone record.
- **WebSocket operations and MCP tools** for all of it except rollback and changing schedules, which are REST only: `SnapshotCreate`, `List`,
  `Read`, `Delete`, `Restore`, `Space`, `ObjectList`, `ObjectRead`, `ScheduleList`, and `ScheduleRead`, `CloneCreate`, `CloneRead`, and
  `ContainerLineage`, and the `pepperx_snapshot_*`, `pepperx_clone_*`, and `pepperx_container_lineage` tools (50 tools in all).
- **Misspelled members are refused.** The snapshot, clone, and schedule requests answer `400` for a member they do not know, with the names
  there are, over REST, WebSockets, and MCP.
- **Events** `SnapshotCreated`, `SnapshotDeleted`, `SnapshotRolledBack`, `CloneCreated`, `CloneReady`, and `CloneFailed`, with `SnapshotId`.
- **Error codes** `SnapshotNotFound`, `SnapshotNotReady`, `SnapshotLimitReached`, `SnapshotsDisabled`, `CloneFailed`, `CaptureTimeout` (`503`
  with `Retry-After`: writers did not pause in time), and `ClusterUpgradeRequired` (`409`: a live node runs an older version).
- **SDK wait helpers** for clones: `WaitForCloneAsync`, `waitForClone`, and `wait_for_clone` poll until the clone is ready, and throw when it
  failed or the wait timed out.
- **Search indexes travel with snapshots.** A snapshot keeps the container's index definitions, aliases, synonyms, and dictionaries;
  a clone, or a restore into a container it creates, recreates them and builds each index from the copied objects. Migration 21 adds the
  column that holds them.
- **Create snapshot** and **Create clone** are in the row menu of both dashboards' container lists; in Warden, for callers whose roles allow it.
- **Deleting a snapshot by name** never reaches past the live container, so repeating a delete removes nothing else. A snapshot of an earlier
  container of the same name is deleted by its ID.
- **Schedules** (cron in UTC) with keep rules (last, hourly, daily, weekly; 1 to 10,000 each, or left out to keep every snapshot) and expiry
  for any snapshot, as an absolute time or in days (`RetentionDays` 0 keeps it until it is deleted). `CreateOnly` refuses to replace a
  schedule, and `POST .../snapshot-schedules/{schedule}/preview` answers which snapshots the next run would delete.
- **Space accounting**: `GET /v1.0/containers/{container}/snapshot-space` splits a container's bytes between live data, bytes only its snapshots
  hold, and bytes they share with live data.
- **Rebuild from storage** registers Durable-mode snapshots again from their manifests.
- **Settings** `Snapshots.*` (enabled, per-container limit, stall limit, attempts, clone batch size, space interval), each with an environment
  variable and changeable live through `PUT /v1.0/admin/settings`.
- **PepperX.Warden**: snapshots are a resource type that can be scoped to a container; clones are provisioned as the tenant's containers; a
  deleted container's snapshots and backups stay the tenant's, by the old name and by ID, also once the name is used again; audit records for snapshot changes.
- **Metrics, spans, a Grafana row, and alerts** for captures, fence timeouts, rollbacks, restores, and clone progress
  (`pepperx_container_snapshot_*`, `pepperx_clone_*`).
- `POST .../enumerate` forms of the snapshot, snapshot object, and schedule lists.
- `docs/RESP_COMPATIBILITY.md` and `docs/S3_COMPATIBILITY.md`: what PepperX implements of each protocol, and what it adds.

### Changed

- **`COPY` copies vector sets and the probabilistic types** (Bloom, Cuckoo, Count-min, Top-K, t-digest), which Redis refuses with
  `ERR not supported for this module key`. An S3 `CopyObject` of such a key no longer answers `501`.

### Fixed

- A container whose creation storage refused was left behind empty, so that a retry was `409 Conflict`. It is removed now.
- A `Range` of a live object that starts past its end was `206` in Durable mode and `400` in Memory mode. It is `416`, as over S3.

## [0.5.0] - 2026-12-20

Durable mode gets a storage backend of its own. Objects are kept on **storage nodes**, as copies or with erasure coding, instead of as
files in one directory that every server shares. A disk or a machine can fail without losing data, and the server processes, now called
**controllers**, need no shared file system. A single server still works without any storage node beside it. `docs/STORAGE.md` describes it all.

**Upgrading needs an offline conversion.** Servers with this change do not start on data of 0.4.0 or earlier. See the upgrade notes.

### Upgrade notes

- **Convert the data.** Stop every node, wait a minute, and run `dotnet PepperX.Server.dll convert-storage`. It copies every extent from the old
  `.pxe` files to the storage nodes, with their default protection policy, and checks each one. It can be stopped and run again, `--verify-only` changes nothing,
  and the old files stay until `--delete-old-files`. There has to be room for both. The steps, also for the Docker stack, are in
  `docs/OPERATIONS.md`, "Converting the storage of 0.4.0 or earlier".
- **Copy the database and the extent volume before that.** Migrations run at the first start, and there is no downgrade.
- **Decide on storage nodes.** More than one server needs separate storage nodes (`jchristn77/pepperx-storage`), `Storage.Distributed.Seeds`, and a cluster key. One
  server keeps the data itself in `./data/storage`, as a single copy, and can move to separate storage nodes later without copying.
- **`Storage.Driver` `Disk` is refused**, with a message that names the command. Set it to `Distributed`, which is the default now, or remove it.
  `Storage.Disk.RootDirectory` (`PEPPERX_STORAGE_ROOT`) only tells the conversion where the old files are.
- **The Docker stack has changed.** `docker/compose.yaml` has three controllers and six storage nodes, and no volume `extent-data`. A single Durable node
  has its own file, `docker/compose.single.yaml`. Change `PEPPERX_STORAGE_CLUSTER_KEY` before you keep anything in it.
- **Free space means something else.** The capacity figures in `GET /v1.0/admin/stats`, the metrics, and analytics are what clients can store after copies or
  parity. The space of the disks is in fields of its own. `DiskTotalBytes` and `DiskFreeBytes` in analytics are one series for the cluster, not one for each node.
- Memory mode has nothing to convert.

### Added

- **Storage nodes**, a process and an image of their own. Each keeps shards on one or more volumes, flushes them before it answers, and checks all of them
  regularly. Requests from controllers are signed with a cluster key, which can be changed without a failed request, and can use TLS. `docs/STORAGE_NODE_API.md`
  describes the protocol.
- **Protection policies**: two or more copies, or erasure coding with 2 to 16 data and 1 to 4 parity shards, across hosts, racks, or zones. One is the default, and
  containers can have their own. `Reprotect` rewrites stored objects after a change. A container marked `Volatile` may be kept in RAM by storage nodes that do so; no other data ever is.
- **Repair without an operator.** A read that meets a damaged or missing shard goes on with another one. Damaged shards are replaced, and the shards of a storage node that stays away for
  10 minutes are rebuilt on others. Repair pauses while more than half of the storage nodes are down.
- **Storage administration** over REST, WebSockets, and MCP, and in the SDKs: storage nodes, volumes, policies, jobs, drains, retiring, rebalance plans, a health answer in plain words, and one
  list of all processes (`GET /v1.0/admin/cluster`). What would lose data needs `confirmDataLoss`.
- **Objects that cannot be read** are listed by name (`GET /v1.0/admin/storage/unreadable`), and the list says which of them cannot return.
- **Files without a database record** are counted and listed. Nothing deletes them but an operator's purge.
- **Settings for the whole cluster.** `PUT /v1.0/admin/settings?scope=cluster` gives settings one value for every controller: they use it at once, and when they start or join later. The
  interval and the speed of scrubbing reach separate storage nodes as well. `GET /v1.0/admin/settings/cluster` shows who uses them, and `DELETE /v1.0/admin/settings/cluster/{name}` releases
  one. Until then one controller alone cannot change it (`409`). `LogMinimumSeverity` now applies without a restart.
- **Faster small writes.** On Linux (ext4, XFS, Btrfs) storage nodes flush small shards through a journal, and on macOS one flush answers for all writes that wait. 1 KiB writes with three copies
  were about 1.6 times as fast on Linux and 2 to 5 times on macOS in short checks. Nothing is confirmed before it is on the disk. `SmallWriteJournal` switches the journal off.
- **Shorter pauses when a storage node vanishes.** With no spare storage node, every write waited 3 seconds for it until it counted as `Suspect`. Now only the first writes do, and again every few seconds.
- **Cluster and Storage pages in the dashboard**, in six languages: health, storage nodes, volumes, policies, jobs, rebalancing, and the protection of each container.
- **Policies for tenants** in PepperX.Warden: a system administrator publishes policies, and tenants choose among them for their containers.
- **Metrics, Grafana dashboards, and alerts** for storage nodes, repair, and protection.
- `convert-storage`, as above.

# Changelog

All notable changes to PepperX are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project adheres to
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [0.5.0] - 2026-12-20

Durable mode gets a storage backend of its own. Objects are kept on **storage nodes**, as copies or with erasure coding, instead of as
files in one directory that every server shares. A disk or a machine can fail without losing data, and the server processes, now called
**controllers**, need no shared file system. A single server still works without any storage node beside it. `docs/STORAGE.md` describes it all.

**Upgrading needs an offline conversion.** Servers with this change do not start on data of 0.4.0 or earlier. See the upgrade notes.

### Upgrade notes

- **Convert the data.** Stop every node, wait a minute, and run `dotnet PepperX.Server.dll convert-storage`. It copies every extent from the old
  `.pxe` files to the storage nodes, with their default protection policy, and checks each one. It can be stopped and run again, `--verify-only` changes nothing,
  and the old files stay until `--delete-old-files`. There has to be room for both. The steps, also for the Docker stack, are in
  `docs/OPERATIONS.md`, "Converting the storage of 0.4.0 or earlier".
- **Copy the database and the extent volume before that.** Migrations run at the first start, and there is no downgrade.
- **Decide on storage nodes.** More than one server needs separate storage nodes (`jchristn77/pepperx-storage`), `Storage.Distributed.Seeds`, and a cluster key. One
  server keeps the data itself in `./data/storage`, as a single copy, and can move to separate storage nodes later without copying.
- **`Storage.Driver` `Disk` is refused**, with a message that names the command. Set it to `Distributed`, which is the default now, or remove it.
  `Storage.Disk.RootDirectory` (`PEPPERX_STORAGE_ROOT`) only tells the conversion where the old files are.
- **The Docker stack has changed.** `docker/compose.yaml` has three controllers and six storage nodes, and no volume `extent-data`. A single Durable node
  has its own file, `docker/compose.single.yaml`. Change `PEPPERX_STORAGE_CLUSTER_KEY` before you keep anything in it.
- **Free space means something else.** The capacity figures in `GET /v1.0/admin/stats`, the metrics, and analytics are what clients can store after copies or
  parity. The space of the disks is in fields of its own. `DiskTotalBytes` and `DiskFreeBytes` in analytics are one series for the cluster, not one for each node.
- Memory mode has nothing to convert.

### Added

- **Storage nodes**, a process and an image of their own. Each keeps shards on one or more volumes, flushes them before it answers, and checks all of them
  regularly. Requests from controllers are signed with a cluster key, which can be changed without a failed request, and can use TLS. `docs/STORAGE_NODE_API.md`
  describes the protocol.
- **Protection policies**: two or more copies, or erasure coding with 2 to 16 data and 1 to 4 parity shards, across hosts, racks, or zones. One is the default, and
  containers can have their own. `Reprotect` rewrites stored objects after a change. A container marked `Volatile` may be kept in RAM by storage nodes that do so; no other data ever is.
- **Repair without an operator.** A read that meets a damaged or missing shard goes on with another one. Damaged shards are replaced, and the shards of a storage node that stays away for
  10 minutes are rebuilt on others. Repair pauses while more than half of the storage nodes are down.
- **Storage administration** over REST, WebSockets, and MCP, and in the SDKs: storage nodes, volumes, policies, jobs, drains, retiring, rebalance plans, a health answer in plain words, and one
  list of all processes (`GET /v1.0/admin/cluster`). What would lose data needs `confirmDataLoss`.
- **Objects that cannot be read** are listed by name (`GET /v1.0/admin/storage/unreadable`), and the list says which of them cannot return.
- **Files without a database record** are counted and listed. Nothing deletes them but an operator's purge.
- **Settings for the whole cluster.** `PUT /v1.0/admin/settings?scope=cluster` gives settings one value for every controller: they use it at once, and when they start or join later. The
  interval and the speed of scrubbing reach separate storage nodes as well. `GET /v1.0/admin/settings/cluster` shows who uses them, and `DELETE /v1.0/admin/settings/cluster/{name}` releases
  one. Until then one controller alone cannot change it (`409`). `LogMinimumSeverity` now applies without a restart.
- **Faster small writes.** On Linux (ext4, XFS, Btrfs) storage nodes flush small shards through a journal, and on macOS one flush answers for all writes that wait. 1 KiB writes with three copies
  were about 1.6 times as fast on Linux and 2 to 5 times on macOS in short checks. Nothing is confirmed before it is on the disk. `SmallWriteJournal` switches the journal off.
- **Shorter pauses when a storage node vanishes.** With no spare storage node, every write waited 3 seconds for it until it counted as `Suspect`. Now only the first writes do, and again every few seconds.
- **Cluster and Storage pages in the dashboard**, in six languages: health, storage nodes, volumes, policies, jobs, rebalancing, and the protection of each container.
- **Policies for tenants** in PepperX.Warden: a system administrator publishes policies, and tenants choose among them for their containers.
- **Metrics, Grafana dashboards, and alerts** for storage nodes, repair, and protection.
- `convert-storage`, as above.

### Changed

- **Dashboards** (PepperX and Warden), from the images of 2026-12-20:
  - Every table has a Columns control in its paging row, to choose which columns it shows. The first column, and columns marked so, cannot be hidden.
    The choice is kept per table in the browser. The Objects table shows Key, Type, Size, and Created by default.
  - Every control, header, cell, badge, and metric has a hover tooltip, in all six languages.
  - Objects: files dropped on the page are uploaded into the container, each under its file name. The row menu has Get REST URL and Get S3 URL
    (path-style), and the container's REST and S3 URLs are shown above the table.
  - Browser tabs read "PepperX | Home" and "PepperX Warden | Home", and so on for every page.
  - API Explorer: path and query parameters in a compact grid, several to a row, with the description on one line and in full on hover.
  - Grafana folders are named PepperX, PepperX Warden, Switchboard, Switchboard HTTP, Switchboard TCP, and Switchboard Shared.
    Grafana does not rename a folder it already has: on an existing `grafana-data` volume, rename the four folders in Grafana
    (or with `PUT /api/folders/<uid>`), or start Grafana with a new volume.
- An object whose data cannot be read at the moment is `503 StorageUnavailable`, never `404`. Over S3 it is `503 ServiceUnavailable`.
- Every read checks the CRC32C of what it returns. Large reads of a single node from the page cache were 17 to 19% slower than before in a short check. 1 MiB writes were
  faster. `docs/STORAGE.md`, "Performance checks", has the results, including the targets that were missed.
- Backups write their export to the storage nodes. `ExportLocation` is `backups/<backup id>`.
- **Misspelled names are refused** with `400` in `PUT /v1.0/admin/settings` and the storage routes, instead of being ignored. A WebSocket message without `Operation` is also `400`;
  it used to be answered like `Health`.
- **MCP listens on `127.0.0.1` by default**, not on `localhost`, which on macOS could be the IPv6 address only. A settings file that says `localhost` keeps it. `PEPPERX_MCP_HOSTNAME` sets it.
- JSON in REST answers carries apostrophes and letters outside ASCII as they are, not as `\u0027`. Both forms mean the same to a JSON parser.
- A controller or storage node logs a warning at the start for each name in its settings file that is not a setting, and for each number out of range, with the value that it uses instead.
- Watson 8.1.2. It no longer closes a connection after a request body that was read as a stream (8.1.1): in short checks on one machine, 1 KiB uploads over REST were about 20%
  faster and 1 MiB uploads 5 to 10%. It fixes HTTP/1.1 request smuggling through trailer fields and through a `Transfer-Encoding` that does not end in `chunked`, which mattered
  behind a proxy or load balancer. And a stopped node, controller, or Warden no longer answers on a connection that a client kept open, so a node that is taken out is out at once.
- Documents say controller for a server process. The API, the settings, and the database table still say node.

### Fixed

- Snapshots of hashes, lists, sets, sorted sets, and streams could wait for each other for a database connection until every request that needed one timed out. It took a small
  `Database.MaxPoolSize` or a pool that was nearly used up. The claims of the snapshot writer have connections of their own now.

### Removed

- The shared extent directory of Durable mode. Only `convert-storage` reads it.

## [0.4.0] - 2026-12-18

PepperX 0.4.0 adds **Lua scripting and functions** (`EVAL`, `EVALSHA`, `SCRIPT`, `FCALL`, `FUNCTION`) over RESP, in
Memory and Durable mode. The design, the progress, and the evidence are in `archive/EVAL_SUPPORT_PLAN.md`.

**Upgrading:** stop every Durable node of a 0.3.0 image from before 2026-12-18 before the first 0.4.0 node starts. Migration 14 can fail
with `deadlock detected` while such a node writes, and such a node removes change-log rows that search in the newer nodes needs, so
`SKIPINITIALSCAN` indexes lose keys and `FT.INFO` `max_doc_id` becomes too low. See `docs/OPERATIONS.md`, "Upgrading to 0.4.0".

### Added

- **A Lua 5.1 interpreter** in `src/PepperX.Core/Scripting/Lua/`, vendored from
  [Lua-CSharp](https://github.com/nuskey8/Lua-CSharp) (MIT) and changed to behave like the one in Redis: syntax, libraries,
  error texts, number formatting, and `math.random`. It limits the time, memory, and call depth of a script, and a script
  cannot catch those limits. The changes are listed in that folder's `README.md`.
- **`EVAL`, `EVALSHA`, `EVAL_RO`, `EVALSHA_RO`, and `SCRIPT`** (`LOAD`, `EXISTS`, `FLUSH`, `KILL`, `HELP`) over RESP. A script
  is isolated from every other operation on what it uses, on every protocol, also inside `MULTI`. `cjson`, `cmsgpack`, `struct`,
  and `bit` are there as in Redis. Scripts may use keys that they do not declare, and other databases. In Durable mode the
  source is stored in PostgreSQL, so `EVALSHA` works on every node and after a restart; a script that is stopped is undone.
- **`FUNCTION`, `FCALL`, and `FCALL_RO`** over RESP. In Durable mode a library is stored in PostgreSQL and is known on every node at
  once. `FUNCTION DUMP` and `RESTORE` exchange libraries with Redis. Unlike in Redis, the local variables of a library do not keep
  their values between calls. Whole-node backups include the libraries (`Functions` in the restore request says what happens with
  existing ones), a metadata rebuild puts them back, and a Memory node can load them from `Resp.Scripting.FunctionDirectory`.
- `INFO errorstats` and the analytics dimension for error kinds no longer keep any first word of an error. Words that are no error code
  are counted as `OTHER`, and so are custom codes past the first 128.
- **Limits for scripts**, in `Resp.Scripting`: run time (30 s), memory for one script (64 MiB) and for the node (512 MiB),
  commands (100,000), source size, and how many run at once. `CONFIG` knows `busy-reply-threshold` and `lua-time-limit`.
  `Resp.Scripting.Enabled` false removes the commands.
- **`PEPPERX.SCRIPTCONTEXT` and `PEPPERX.SCRIPTDENIALS`**, with which a proxy such as PepperX.Warden limits what the scripts of a
  connection may do: containers, commands, channels, run time. The list of refusals ends with an entry `*` that counts those beyond
  32 different ones. See `docs/RESP_API.md`.
- **Scripts that use only their declared keys can run beside other commands** in Memory mode. This is off by default:
  `Resp.Scripting.SharedPathEnabled` turns it on. PepperX decides from the source whether a script is small and can touch nothing but
  `KEYS`; the lock scripts of redis-py and node-redlock qualify. Other scripts hold their container. See `docs/RESP_API.md`.
- **Lua scripts and functions through PepperX.Warden**, over RESP and off by default (`scripting.enabled`). A script may run the commands
  that its caller may send directly, except the `PUBSUB` subcommands and `INFO`. Each tenant has its own scripts and libraries, which go
  when the tenant is deleted or nuked. New: the resource type `Script`, the audit event `ScriptManaged`, and the audit field `details`.
  The built-in roles `Editor` and `Viewer` include `Script`. At most 8 scripts of a connection are at the node at once, so few still run
  after a permission is revoked.
- **Lua scripts and functions over REST, WebSockets, and MCP**, off by default: `Resp.Scripting.AllowOnCommandInterface` and
  `Resp.Scripting.AllowOnMcp`. Such a script reaches only the container of its request. Through PepperX.Warden they run over REST and
  WebSockets when Warden's `scripting.enabled` is on too, with the caller's permissions inside the script; over MCP Warden refuses them.
- The Warden dashboard has the script editor, the scripting settings of the node, the library list, and script snippets.
- Scripting settings in the settings API, the environment (`PEPPERX_RESP_SCRIPTING_*`), and the dashboard, which also has a script
  editor and a list of the function libraries (`GET /v1.0/admin/functions`).
- A compatibility matrix for client libraries that use Lua scripts: `tests/ScriptClientMatrix.sh`. `SUNIONCARD` accepts `APPROX`.
- `docs/SCRIPTING.md`, a guide to Lua scripts for application developers.
- **Benchmarks for Lua scripts.** `bench/scripts.sh` compares scripts with Redis 8.12.1 in Memory mode, measures what scripting costs
  ordinary commands and other clients, and counts round trips to PostgreSQL in Durable mode. See `bench/README.md`.
- SDK helpers: `EvalAsync`, `EvalShaAsync`, `FCallAsync` (C#); `eval`, `evalSha`, `fcall` (JavaScript); `eval`, `evalsha`, `fcall` (Python).
- **Script figures**: the `pepperx.script.*` metrics, one `script.execute` span for each script, the script fields of `INFO`, and
  `groupBy=scriptCommand` in analytics. None of them holds script text, keys, or arguments.

### Changed

- **Warden stores data-plane audit events in the background, in batches.** Equal events become one record with their number. Different
  ones are never merged: each has its own record, or, without room, is dropped and counted in a record of its type. The room is divided
  between tenants, refused attempts on their keys and users, administrators, and requests without a valid credential, and then between
  callers, so a flood cannot hide the records of another tenant or make it wait. Records wait in memory while the database does not take
  them, within a bound that `docs/WARDEN.md` states.
- **Warden throttles a caller that is refused too often.** After more than 100 refusals in 5 seconds (`audit.throttleRefusals`,
  `audit.throttleWindowSeconds`), its requests get `429` with `Retry-After` for 5 seconds (`audit.throttleSeconds`), without being
  evaluated or forwarded. They are counted in one `RateLimited` record per caller and throttle, never one by one;
  every request that was evaluated keeps its own record. Other keys and users of the tenant, other tenants, and valid credentials from the
  same address are not throttled. Refusals of a presigned URL count only against its use from the address that sent them.
- Warden: a failed sign-in is recorded with the existing key, user, or administrator that was tried, in its tenant. A tenant that a
  request only names is recorded as `claimed tenant` in `details`.
- Warden: tokens that are not Warden's are limited per address and then get `429`. An expired or revoked token always gets `401`. The
  sign-in limits count an IPv6 address with its /64 network.
- Warden, RESP: commands that read or write keys no longer wait for the answer to the `MULTI`, `EXEC`, or `DISCARD` before them, so a
  pipeline of transactions does not cost a round trip for each.
- **Warden: failed sign-ins no longer lock an access key or an email out everywhere.** Failures count per client address, and an email has
  a limit of its own that is ten times as high. The 0.3.0 images of 2026-12-18 have this too; see the entry there.
- Warden, RESP: a `SELECT` of the database that the connection is on already is allowed inside `MULTI`. StackExchange.Redis sends one after
  each script of a transaction, which was refused. `INFO` has an `os` line, without which Redisson misread the events of its map caches.
- Warden, RESP: `EXEC` checks every queued command again. If one is no longer permitted, nothing runs and the answer is `-EXECABORT`.
- Fewer round trips to PostgreSQL inside `MULTI`/`EXEC` in Durable mode.
- **Durable mode: scripts take less time.** With BullMQ 6.7.15, which spends most of its time in scripts, and the old and the new build
  side by side on one busy machine (7 rounds), an add took 38% less time and a remove 29% less (medians 117 to 75 ms and 91 to 76 ms;
  about 30 and 40 ms before on a less busy one). 100 relay publishes took 25% less. What changed:
  - A transaction that changes the expiry of several values writes their expiry records beside the files at once, not one after
    another. Each takes two flushes to disk. BullMQ's relay publish, which sets the expiry of four inboxes, waited 19 ms for them.
  - The file of a string that a script writes is written and flushed while the script goes on, not at its commit. A BullMQ add
    waited 6 to 8 ms at the end for the file of its job counter. Up to 16 files per script start early; a string that the script
    replaces again is removed before the commit, as before.
  - The values that a script deletes are destroyed by the node's sweeper after the reply. The reply used to wait for up to 64 of
    them; a BullMQ remove waited 4.6 ms for its job hash. They are gone for every reader at the commit, as before.
  - `INCR`, `APPEND`, and the other commands that change a string in place read the labels, tags, user metadata, and parts of the
    old value in one round trip instead of four: 5 round trips instead of 8, also outside scripts.
  - `XADD` writes the entry and the stream's counters in one round trip: 4 instead of 5. A BullMQ add has two of them.
  - A string write records its intent on its own connection while the old value is retired on the transaction's, instead of
    after it: one round trip less of waiting for each `SET`, `INCR`, and the like, in scripts and outside, except in containers
    that keep versions.
  - Each PostgreSQL connection keeps the statements it uses again prepared (up to 256), so PostgreSQL no longer parses and plans
    every statement on every use. A setting, `Database.MaxAutoPrepare`, changes the number; 0 turns it off.
- A write to a large hash with a search index indexes only what changed, in both modes.
- Memory mode: when all keys that could be evicted are in use, commands and scripts that add data wait for up to a second, without
  holding locks, before they answer `OOM`. A transaction waits for up to a second in all. Scripts that only read or delete do not wait.
- Durable mode: what a script writes counts toward `Resp.Scripting.MaxMemoryBytes` and `MaxTotalMemoryBytes` until the commit: string
  values, published messages, and about 500 to 3,000 bytes per write or deletion. Scripts in one `MULTI` share the limit. A script that
  writes more than about 50 MiB of strings stops with the memory error and is undone. Use several scripts, or raise `MaxMemoryBytes`.
- Durable mode: `FLUSHDB` and `FLUSHALL` need no memory per key. They reply once the keys are deleted: after 10 to 20 seconds per million
  keys, up to twice that on a busy machine. Files are then removed in the background, which takes about four minutes per million keys or
  longer. Containers with versions manage 700 to 1,000 keys a second.
- Durable mode: after a large flush, the background removal no longer reads all deleted rows again for every batch. `docs/OPERATIONS.md`
  explains why some commands can be slower for a few seconds after such a flush.
- Durable: `RENAME`, `RENAMENX`, and `MOVE` onto a key that has expired but was not removed yet no longer fail with `23505`.
- Memory mode: an index whose `FT.CREATE` ran inside `MULTI` before any other search command now follows later writes and flushes.
- Durable search: `SKIPINITIALSCAN` indexes keep their keys when the database is dumped and restored into another PostgreSQL cluster.
- Durable search (also in the 0.3.0 images of 2026-12-18): a write that began before `FT.CREATE` and committed after it is now found on every node. Before, it
  could stay at its old value in search until written again. The change log is written when a transaction commits, so `FT.CREATE` no
  longer waits for transactions of other containers or databases. Each change is applied once, also while transactions are open elsewhere
  on the PostgreSQL server, so `FT.INFO` `max_doc_id` is the same on every node and no longer grows by itself; `hash_indexing_failures`
  counts the documents that fail now. A field coming due during a search no longer removes the whole document. `SKIPINITIALSCAN` is
  honoured on every node: such an index holds only keys written after it was created, also after `EXPIRE`, `PERSIST` or `HPERSIST` of
  older keys. Writes in `REPEATABLE READ` or `SERIALIZABLE` transactions are not missed. `FLUSHDB` writes no search changes for a
  container without an index (100,000 hashes: about 1.2 s, was 1.7 to 2.1 s). `FT.CREATE` reads only the keys its prefixes cover. The
  `HDEL` that empties a hash and `HPERSIST` take no `max_doc_id`, as in Redis. `FT.ALIASADD`, `FT.ALIASUPDATE` and `FT.ALIASDEL` can no
  longer be lost to a concurrent reload of the index list.
- Restoring strings from a backup into another container copies their files, so it takes more time and disk space.
- Durable mode: deleting a value over RESP no longer waits for its readers, and large transactions and vector sets use less memory.
- Durable nodes check idle PostgreSQL notification connections every 15 seconds, so one that was dropped silently is replaced within about
  a minute.
- Request history stores the SHA-1 and the size of a script instead of its source, keys, and arguments.
- Command and transaction requests, and MCP tool arguments, that give a JSON property twice (also in another letter case) are refused.
- **Durable mode: most reads no longer write to PostgreSQL.** A read of at most `Cluster.LeaseFreeReadMaxBytes` (default 256 KiB), or a
  range of that size, copies the bytes into memory and takes no read lease, so it costs one indexed lookup instead of a lookup, a lease
  insert, and a lease delete. Reads of hashes, lists, and other structured values never take a lease. Larger reads stream under a lease
  as before, so a delete still never destroys a file that a reader is streaming. Set the value to 0 for the old behavior. The new
  `pepperx_object_read_leases` counter shows how many reads took a lease.

### Security

- **PepperX.Warden: a caller could run a command that Warden had not authorized.** A REST `/command` or `/transaction` body with two
  property names that differ only in case, such as `"Command":"GET","command":"SET"`, was authorized as one command and run by the
  node as the other. A Viewer could write, and an Editor could empty a container. Warden now refuses such JSON on REST, WebSocket, and
  MCP. Names inside user data (tags, user metadata, object bodies, structured values) may still differ in case only.
  0.3.0 images from before 2026-12-17 are affected.
- **PepperX.Warden: the MCP event stream (`GET /events`)** could be attached to the session of another principal whose session ID was
  known, with a disguised name of the query parameter. Warden forwards only the session that it has checked.
- **PepperX.Warden: WebSocket messages that Warden cannot read**, sent by a system administrator without a tenant, are refused. They used
  to be forwarded. MCP messages with a repeated property get `-32600`; before, they gave an internal error or closed the connection.
- **PepperX.Warden, RESP: a client that sent more behind a blocking command and then hung up was not noticed.** What it had sent ran when
  the wait ended, in the database it had selected, and its node connection stayed open. Warden now ends the session, and none of it runs,
  also when the client leaves in a later wait of the same pipeline. 0.3.0 has this fault.
- **PepperX.Warden: one tenant could take all of a node's parallel requests**, for example with downloads that its clients do not read, and
  other tenants' requests timed out. A tenant may now have at most half of `backend.maxParallelRequests` under way over REST, S3, and MCP
  over HTTP; a further request of it waits up to 2 seconds, then gets `429`, over S3 `503 SlowDown`. `backend.tenantShare` sets the share
  as a fraction, a number of requests, or 0 for no limit. With the default, two tenants together can still use every request; a smaller
  share, such as 0.25, prevents that. 0.3.0 has this fault.
- **PepperX.Warden: one tenant could cut all tenants off from a node by aborting uploads.** After five such uploads in a row Warden sent
  the node nothing for up to 5 minutes, on every surface, and answered `502`. Now only the health checks take a node out of rotation.
  0.3.0 images from before 2026-12-18 have this fault.

### Fixed

- **Durable mode: the last change of a list, hash, set, sorted set, or stream could miss its file on disk for good.** That happened when
  the change began before the previous snapshot of the value was recorded, for example after waiting for a lock or at the end of a long
  script. The database was right, but rebuilding it from the files lost that change. Every change is seen now, and migration 17 finds
  the values that missed one, so that their files are written again. Since 0.2.0.
- **Durable mode: a crash of PostgreSQL in the middle of writes could leave files that were never committed**, and a rebuild from files
  took them for values. The node now removes them as soon as PostgreSQL answers again. When the node goes down together with PostgreSQL,
  such files can still remain.
- **One command of a script could use far more memory or time than the limits of the script**, such as `SRANDMEMBER key -50000000`,
  `MGET` with one large key many times, `TS.RANGE ... EMPTY`, `RESTORE` of a compressed value, or a search. Such a command is stopped
  now while it builds its result. In Memory mode it has then changed nothing, or finishes; a time series write goes back.
- `TS.RANGE` and its relatives with `EMPTY` make at most 67,108,864 empty rows for one series, and random-member commands refuse a count
  below -1,073,741,823, also outside scripts. Such commands could use all memory of the node.
- The `FILTER` of an index has a memory limit for each document: 64 MiB plus 16 times the size of the fields that it reads. A document
  that needs more is an indexing failure in `FT.INFO`.
- Durable mode refuses the `FT` commands that change indexes, aliases, dictionaries, or settings in a script or `MULTI`, because a script
  that stops could not undo them.
- Memory mode keeps the chunks of a time series as RedisTimeSeries does, so series with late writes and deletes answer like Redis.
- A pattern in a JSON path that backtracks for too long no longer keeps a thread busy.
- **A WebSocket client that sent requests and did not read the responses could use all memory of the node.** The node now works on at
  most `Websocket.MaxConcurrentRequests` (32) requests of a connection at once, and reads no more from it until one is finished.
  Earlier releases have the fault.
- **Clients that did not read the replies of their scripts could use all memory of the node.** A reply counted as script memory only until it
  was in the connection's output buffer. Now the replies of 16 KiB or more that clients have not read yet may together take as much
  as `Resp.Scripting.MaxTotalMemoryBytes`, apart from the memory of running scripts, over RESP, REST, and WebSockets. Nobody is closed
  under that limit. Over it, the slowest clients are closed first, then the slowest of the tenant that holds the most. `INFO memory` shows
  `script_unread_reply_bytes` and `script_unread_replies_closed`. A long reply over REST ends with `Connection: close`.
- **Warden, RESP: `AUTH` waited for ever when the node took the connection and never answered.** After 15 seconds the client now gets an
  error. The 0.3.0 images of 2026-12-18 have this too.
- **Settings files are saved durably.** The node's `pepperx.json` and Warden's `warden.json` were rewritten in place, so a crash during a
  save could leave an empty or truncated file; Warden's holds the generated keys that encrypt its tokens and stored secrets. Both are now
  written to a temporary file, flushed, renamed over the old one, and the directory is flushed. A file that is bind-mounted into a
  container cannot be renamed over, so it is rewritten in place and flushed. Warden's generated administrator password file is written the
  same way, owner-only from the start.
- Durable mode: a connection to PostgreSQL that failed to close after a commit cost the reply, and could run a command such as `INCR` twice.
- **Strings that were restored from a backup were missing after `rehydrate --mode Rebuild`.** 0.3.0 images from before 2026-12-18 have
  this fault. Strings that were restored with them become safe when they are restored again.
- In a versioned container, a rebuild could make a newer version current instead of the restored one.
- A rebuild from files no longer restores deleted hashes, lists, and other structured values that only a backup keeps.
- **RESP connections that were open when their container was deleted kept using the deleted container**, through whichever protocol and on
  whichever node it was deleted: every write failed, and reads returned nil. They now use the new container, also in `MULTI` and scripts.
  Blocked commands go on waiting in the new container, and `EXEC` returns nil when the container of a watched key was deleted. Assigning
  or clearing a container's RESP database index moves open connections too.
- **Memory mode: a `PUT` with `If-Match` beside `INCR` or `MULTI` could overwrite a newer value**, and a `GET` could return a new body with the
  old ETag and size.
- **Warden: when several connections selected a new database at the same moment, some got `NOPERM`** and stayed in the old one. They now wait
  until it is created.
- **Warden: a drain closed RESP connections while commands that it had read were unanswered.** It answers them first.
- Warden: a WebSocket reply whose data has keys that differ in letter case only is delivered. 0.3.0 refuses it.
- Warden: a tenant delete that fails no longer enables a tenant that someone else disabled meanwhile.
- `INCRBYFLOAT` and `HINCRBYFLOAT` add in decimal, keep 64-bit integers exact, and never store an exponent.
- Memory mode: `SCAN`, `HSCAN`, `SSCAN`, and `ZSCAN` honor `COUNT` for small collections, and their cursors fit in 32 bits. `BZMOVE` from a key
  to itself returns at once.
- **Durable mode: a command or `MULTI` that was only waiting for its locks could fail with `ERR 40P01: deadlock detected`.** It is tried again.
- `LSET` and `LINDEX` look at the key before the index, and score bounds and `SORT ... ALPHA` without `STORE` end at a NUL, as in Redis.
- **Memory mode: `MULTI` with `RENAME` or time series writes could lose the compaction rules** of linked series when it raced with changes to
  them.
- **Memory mode: REST and S3 writes ignored the lock that a container-wide operation holds**, so an update could be lost. They
  now respect it. Two faults of that lock are fixed as well: a canceled writer could let two holders in at once, and steady
  writers could keep readers waiting.
- **Durable mode: some object operations could interleave with `MULTI`/`EXEC`**: deletes, creates without overwrite, tag and
  metadata updates, and the expiry sweeper. The fix is complete once every node is upgraded.
- **Durable mode: a transaction published the events of string writes after all its other events.** Notifications now follow the
  order of the commands.
- A transaction that was undone no longer leaves the expiry file of its `EXPIRE` behind.
- `RESTORE` refuses a compressed value whose stated length is impossible before it reserves memory for it.
- An unexpected error of a command that `EXEC` runs after the transaction, such as `CONFIG`, is answered in its place. It used to replace
  the replies of the whole `EXEC`, although the other commands had been applied.
- **Warden dashboard, Govern > Access > Users**: the note that points a system administrator to System > Administrators, added
  in 0.3.0, never appeared.

### Tests

- `LuaConformanceSuite` compares the interpreter with Redis, and `LuaLimitsSuite` runs 133 scripts that try to escape the
  limits, plus random changes to real scripts (`LUA_FUZZ_SECONDS` sets how long).
- `RespScriptSuite` compares the script commands with Redis in both modes. BullMQ, node-redlock, and redis-py's `Lock` run in the
  external client tests (`tests/script-clients`, `tests/redis-py/locks.py`).
- A corpus of 655 Redis scripts from 11 client libraries, and 968 Lua language probes with the answers of Redis 8.12.1 on
  x86-64 and arm64, in `src/Test.Shared/Fixtures/scripting/`. The tools that rebuild them are in `tests/scripting/`.

## [0.3.0] - 2026-12-13

PepperX 0.3.0 adds three things. **Object versioning** keeps the earlier versions of a container's objects: an
overwrite, or a command that changes a hash, list, or other structured value, keeps the old value as a noncurrent
version and a delete leaves a delete marker, on every protocol, with S3's versioning and lifecycle operations for the
AWS CLI and SDKs and retention settings to bound the history. It is off by default and turned on per container
(`docs/VERSIONING.md`). **PepperX.Warden** is an optional server that puts multi-tenant authentication,
authorization, and audit in front of PepperX on every protocol, with its own dashboard and Docker stack. PepperX
without Warden stays a supported, unauthenticated deployment.

The third is **S3 that behaves like Amazon S3** for the clients people actually run. `GetObject` streams an object
of any size instead of buffering it. `If-Match`, `If-None-Match`, and the date conditions work on reads (`304`,
`412`) and on writes, so a cache revalidates and two writers can compare and swap. `Content-MD5` and the flexible
checksums current SDKs send by default are verified as the body arrives, stored, and returned. Objects keep
`x-amz-meta-*` user metadata and their content headers, on every protocol. Buckets can be addressed virtual-hosted
style under a base domain, and a node with `S3.AllowAnonymous` false verifies presigned URLs, browser POST uploads,
and the chunk and trailer signatures of streamed uploads. Warden does all of it for every tenant. The AWS CLI, boto3,
the AWS SDK for JavaScript v3, rclone, s3cmd, and the MinIO client run against a Memory node, a Durable node, and
Warden, and AWSSDK.S3 runs in the test suites. See `docs/S3_API.md`.

**If you own an S3 client, four answers changed on purpose** (details under Changed): `DeleteObject` of a missing key
is `204`, not `404`; a header that asks for a guarantee PepperX does not give (KMS or customer-key encryption, object
lock, a storage class other than `STANDARD`, a website redirect) is refused instead of ignored; an upload without a
checksum gets CRC64NVME, which `S3.DefaultChecksumAlgorithm: None` turns off; and an ACL other than the owner's full
control is `400 AccessControlListNotSupported`. A container that never turns versioning on behaves as before
otherwise.

The 0.3.0 images were first published on 2026-12-11 and republished on 2026-12-13 with the S3 work and schema
migration 9; the version number did not change. The fixes of 2026-12-16 (S3Server 8.6.0, `S3.BehindWarden`, headers in
presigned URLs, and the others that come with them) are part of 0.3.0 too, and the images were republished with them on
that date. A second publication later the same day brought the durability work (schema migration 10) and the fix for
Durable nodes that crashed under their first load (under Fixed). The images were published again on 2026-12-17, twice, with security fixes for
PepperX.Warden (first entries under Security) and a fix for nodes that could stop answering, without a settings or schema change.
Everyone who runs Warden should pull them. They were republished a third time on 2026-12-18 with fixes for Durable mode: rebuilds from
files, large flushes, and search (first entries under Fixed), and for PepperX.Warden (first entries under Security). These images change the schema (migrations 14 to 17), so stop every
Durable node before you start one on them. If you run earlier images, pull again and read the upgrade notes. The
release is alpha.

### Upgrade notes

- **Schema migration 8 ("Object versioning") runs at startup**, in one transaction, on the first 0.3.0 node to
  start; the others find it applied. It adds the versioning state, retention settings, and version counters to
  `containers`, `version_id`, `version_seq`, `is_delete_marker`, and `noncurrent_since_utc` to `extents`, and
  `include_versions` to `backups`. Every
  existing container is unversioned and every existing object is version `null`. Adding `version_seq` fills it for
  every existing row, so the first start on a large database takes longer.
- **Schema migration 9 ("Object attributes") runs at startup** too, right after migration 8, on the first node to
  start. It only adds columns and tables, so it is quick, and existing objects read with the new fields (user
  metadata, content headers, checksum, part layout) empty.
- **Schema migration 10 ("Container counter slots") runs at startup** after migration 9. It adds one table and is
  quick. A container's object and byte counts are now its own columns plus the sum of its rows in
  `container_counters`, so SQL of your own that reads the columns of `containers` sees only part of the count; read
  it through the API instead. **Upgrade all nodes together:** a node without migration 10 that keeps running against
  the upgraded database reports wrong counts.
- **Schema migrations 14 ("Search changes logged at commit"), 15 ("Search changes: indexing writes, any isolation, flushes"), and 16
  ("Search changes: marks that survive a move to another cluster") run at startup** with the images of 2026-12-18. They change columns of
  the search tables and replace the triggers that log
  changes for search. **Stop every Durable node first.** A node of the new images that starts while an older node writes can exit with
  `deadlock detected`; nothing is changed then, and it starts once the older nodes are stopped.
- **Schema migration 17 ("Values whose last change missed their snapshot") runs at startup** with the same images. It marks the hashes,
  lists, and other structured values whose file on disk lacks the last change, and the nodes then write those files again.
- **`schema_migrations` goes from 10 to 14. That is intended**: 11 to 13 belong to 0.4.0, which adds them when it opens the database.
- **Do not run an earlier 0.3.0 image on the database after migrations 14 to 17.** It starts, and reads and writes data and ordinary
  search indexes correctly, but it removes change-log rows that the new images need: `SKIPINITIALSCAN` indexes lose keys, and
  `FT.INFO` `max_doc_id` becomes too low. If it happened, stop the older nodes and create the affected indexes again.
- **Search indexes created by earlier images keep working.** Their `max_doc_id` is still counted by each node on its own; create
  the index again to get the same figure on every node.
- **PostgreSQL connections:** a node now opens up to 1.25 times `Database.MaxPoolSize` (125 by default), because
  write intents have a small pool of their own. Check `max_connections` if you run your own PostgreSQL.
- **Deployed the 0.3.0 images published on 2026-12-11?** Pull the republished `v0.3.0` images. The first node to
  start on them runs migration 9; migration 8 is already applied.
- **Upgrade all Durable nodes together.** Stop every node, then start every node on the new images. Do not run 0.2.0
  and 0.3.0 nodes against the same database: a 0.2.0 node does not know versions or delete markers, and would serve
  a noncurrent version or a deleted key as current. The same holds between the two 0.3.0 publications: a node on the
  2026-12-11 image that updates an object's tags or metadata drops the object's user metadata, content headers, and
  checksum. From 0.1.x, the first node runs migrations 7, 8, and 9 together; read the 0.2.0 upgrade notes as well.
- **Memory mode needs no migration.** A Memory node keeps nothing across a restart, so it simply starts on the new
  image.
- **There is no downgrade**, to 0.2.0 or to the 2026-12-11 images. Copy the PostgreSQL and extent volumes before
  upgrading. See `docker/README.md`, "Upgrading a Durable stack to 0.3.0".
- **Settings files need no changes, except on nodes behind Warden** (`S3.BehindWarden`, below).
  `Storage.VersionRetentionSweepIntervalSeconds` defaults to 300, and the new S3 settings default to the behavior described above: `S3.DefaultChecksumAlgorithm` `Crc64Nvme`,
  `S3.VerifyChunkSignatures` `true`, `S3.AttestEncryptionAtRest` `false`, `S3.BaseDomains` and `S3.CorsOrigins`
  empty, and `Storage.MaxUserMetadataBytes` 2048.
- **Warden needs 0.3.0 nodes.** The nodes behind Warden must run PepperX 0.3.0 or later; run Warden and its nodes on
  images from the same publication. For browser POST uploads through Warden, each node must set
  `S3.BehindWarden` to `true` and list Warden's addresses in `S3.TrustedProxies` (the Docker stack's
  `docker/warden/node.json` does both).
- **Behind Warden: upgrade Warden before its nodes or together with them, and set `S3.BehindWarden` to `true`** (or
  `PEPPERX_S3_BEHIND_WARDEN=true`) on every node behind it. Without the setting a node refuses browser POST uploads
  that Warden verified. A new node without it behind an older Warden would also read `x-amz-copy-source` from a
  presigned URL's query, which an older Warden forwards unchecked, so a tenant could copy from another tenant's bucket.
  `docker/warden/node.json` sets it; copy the line into your own file.
- **JavaScript v3 presigned uploads may now get `400 BadDigest`.** By default the SDK puts the CRC32 of an empty body in
  a presigned `PutObject` URL, and the node now verifies it, as Amazon S3 does. Create the client that presigns with
  `requestChecksumCalculation: "WHEN_REQUIRED"`.
- S3 clients that matched on `EntityTooLarge` for a long key or too many tags now see `KeyTooLongError` and
  `InvalidTag`.

### Added

#### PepperX server

- **Object versioning (Durable and Memory).** Off by default and turned on per container, following Amazon S3's
  model: `Unversioned`, `Enabled`, or `Suspended`, never back to `Unversioned`, with 32-character, time-ordered
  version IDs. See `docs/VERSIONING.md`. A versioned container keeps every overwritten string as a noncurrent
  version and adds a delete marker on every delete without a version ID: service deletes, RESP `DEL`,
  `UNLINK`, `GETDEL`, the source of `RENAME`, `RENAMENX`, and `MOVE`, `FLUSHDB`, `FLUSHALL`, and TTL expiry (sweeper
  and lazy). Structured values (hashes, lists, sets, sorted sets, streams, JSON, the probabilistic types, time
  series, and vector sets) keep every version too: each command that changes one keeps a copy of the whole value as
  it was (one version per command, each command inside `MULTI`/`EXEC` its own; a command that does not bump the
  key's `WATCH` counter makes none), and replace and every delete path keep the prior value behind the marker. Field
  and member TTLs and expiry, `EXPIRE`/`PERSIST`, stream consumer-group commands, and tag, label, and metadata
  changes make no version. A version includes a stream's consumer groups and a time series' rules; rules on a
  noncurrent series never fire, and noncurrent versions are never indexed by search. A structured version reads by
  version ID as the same envelope a current read returns (S3, REST, WebSockets, MCP), can be an S3 `CopyObject`
  source, and can be restored. The cost is a copy of the whole value per changing command (O(value size)), and
  `RENAME` and `MOVE` copy in a versioned container (O(n)); keep large or busy structured values in unversioned
  containers or set retention. In Memory mode the copies count against `MaxMemoryBytes` and, under `noeviction`, a
  command whose copy does not fit is refused with OOM. Permanent deletes by version ID promote the next newest
  version (a marker stays a marker); version reads take read leases; version listings page in key byte order, newest
  first, with prefix, delimiter, and markers. Suspended containers write the `null` version. Metadata updates keep
  the current version's ID; a noncurrent version's labels and tags can be changed by version ID. Containers count
  `NoncurrentVersionCount`, `NoncurrentBytes`, and `DeleteMarkerCount` (also in `/v1.0/admin/stats`). In Memory
  mode versions count against `MaxMemoryBytes`, and eviction removes noncurrent versions, oldest first, before
  current keys. Unversioned containers behave as before.
- **Version retention.** A new background service applies each container's `NoncurrentVersionExpirationDays`
  (from when a version became noncurrent), `NewerNoncurrentVersions`, and `ExpiredObjectDeleteMarkerCleanup` every
  `Storage.VersionRetentionSweepIntervalSeconds` (default 300; `PEPPERX_VERSION_RETENTION_SWEEP_INTERVAL_SECONDS`), in
  both modes; in Durable mode one node runs each pass.
- **Backups with versions.** `IncludeVersions` on a backup captures noncurrent versions and delete markers, and a
  restore replays each key's history in order, keeping version IDs, noncurrent structured versions included (each
  backed up as a snapshot file that records its version ID). Backups and container manifests carry the
  versioning state and retention settings, extent file headers record the version ID, and rehydrate rebuilds
  noncurrent string versions from their files. Rehydrate does not recover noncurrent structured versions (they live
  in the database): for a key with no current row it rebuilds only the newest structured snapshot; as with delete
  markers, the rest need a backup taken with `IncludeVersions`.
- **Object versioning on REST, WebSockets, and MCP.** REST: `GET`/`PUT /v1.0/containers/{c}/versioning`
  (`{ State }`; returning a versioned container to `Unversioned` is `400 InvalidVersioningTransition`),
  `GET`/`PUT /v1.0/containers/{c}/retention` (null clears, out of range is `400`), `GET /v1.0/containers/{c}/versions`
  and `POST .../versions/enumerate` (one page of versions and delete markers), and
  `POST .../object/restore?key=&versionId=` (`{ Key, SourceVersionId, VersionId }`). `versionId` on object `GET`,
  `HEAD`, `DELETE`, and the metadata routes (`null` names the null version); an unknown version is
  `404 NoSuchVersion` and a delete marker read `405 MethodNotAllowed` with `x-pepperx-delete-marker: true`. A metadata
  update with `versionId` changes that version; a noncurrent version takes labels and tags only. Writes and reads
  answer `x-pepperx-version-id`, which CORS exposes to browsers with `x-pepperx-delete-marker`, and container records
  carry the versioning state and counters. WebSockets:
  `ContainerVersioningRead`, `ContainerVersioningUpdate`, `ContainerRetentionRead`, `ContainerRetentionUpdate`,
  `ObjectVersionList`, `ObjectVersionRestore`, and an envelope `VersionId` on `ObjectRead`, `ObjectReadMetadata`,
  `ObjectUpdateMetadata`, and `ObjectDelete`
  (whose result is now the delete result). MCP: `pepperx_container_set_versioning`,
  `pepperx_container_set_retention`, `pepperx_object_versions`, `pepperx_object_restore_version` (33 tools), and
  `versionId` on `pepperx_object_read`, `pepperx_object_read_metadata`, `pepperx_object_update_metadata`, and
  `pepperx_object_delete`. An unversioned
  container behaves as before; every object is version `null`. See the "Versioning" sections of
  `docs/REST_API.md`, `docs/WEBSOCKETS_API.md`, and `docs/MCP_API.md`.
- **S3 object versioning and the lifecycle subset.** `GetBucketVersioning` and `PutBucketVersioning` (`Enabled` and
  `Suspended`; a return to unversioned is `IllegalVersioningConfigurationException`, `MfaDelete` is `501`).
  `GetObject`, `HeadObject`, `DeleteObject`, and object tagging take `versionId` (a noncurrent version's tags change
  in place), and `CopyObject` and
  `UploadPartCopy` copy from a source version; `PutObject`, `CopyObject`, `CompleteMultipartUpload`, `GetObject`,
  `HeadObject`, and `DeleteObject` reply with `x-amz-version-id`. Deletes in a versioned bucket leave delete markers
  (`404` or `405` with `x-amz-delete-marker`), `DeleteObjects` reports `VersionId`, `DeleteMarker`, and
  `DeleteMarkerVersionId`, and `ListObjects` leaves out keys whose latest version is a marker. `ListObjectVersions`
  takes `prefix`, `delimiter`, `key-marker`, `version-id-marker`, `max-keys`, and `encoding-type=url`.
  `GetBucketLifecycleConfiguration`, `PutBucketLifecycleConfiguration`, and `DeleteBucketLifecycle` take
  whole-bucket rules made of `NoncurrentVersionExpiration`, `Expiration/ExpiredObjectDeleteMarker`, and
  `AbortIncompleteMultipartUpload`, mapped onto the container's retention settings and multipart expiry; any other
  rule element is `501` naming it. See `docs/S3_API.md`.
- **Versioning in analytics, telemetry, and Grafana.** The versioning operations are named in analytics on every
  protocol (S3 `GetBucketVersioning`, `PutBucketVersioning`, `ListObjectVersions`,
  `GetBucketLifecycleConfiguration`, `PutBucketLifecycleConfiguration`, `DeleteBucketLifecycle`, and the REST routes,
  WebSocket operations, and MCP tools). New per-container analytics gauges `ContainerNoncurrentVersions`,
  `ContainerNoncurrentBytes`, and `ContainerDeleteMarkers`, sampled only for containers that hold any. New counters
  `pepperx_versioning_versions_created`, `pepperx_versioning_delete_markers_created`,
  `pepperx_versioning_versions_deleted_permanently`, and `pepperx_versioning_versions_removed_by_retention`, labelled
  by the container's versioning state only. `PepperX - S3` and `PepperX - Overview` gain a Versioning row. See
  `docs/ANALYTICS.md` and `docs/TELEMETRY.md`.
- **`PEPPERX.SELECT <container>` (RESP).** Selects a container by name for the connection, the way `SELECT n`
  selects `resp<n>`, with no limit on the number of containers (`Resp.DatabaseCount` applies only to `SELECT`). The
  container is created the first time a command uses it, and the name must follow the container naming rules.
  `CLIENT INFO` and `CLIENT LIST` add `container=<name>` while a name is selected. `MULTI`, `WATCH`, blocking
  commands, and keyspace notifications work as they do after `SELECT`. Listed by `COMMAND` as `pepperx.select`.
  See `docs/RESP_API.md`.
- **Container enumeration by name list.** `POST /v1.0/containers/enumerate` takes `Names`, up to 1000 exact
  container names, and returns only those containers, with paging, ordering, and the other filters working as
  usual; names that match no container are skipped. `GET /v1.0/containers` takes the same list as `names=a,b,c`,
  the WebSocket `ContainerList` and `ContainerEnumerate` operations take `Names`, and the MCP
  `pepperx_container_list` and `pepperx_container_enumerate` tools take `names`. More than 1000 names is a `400`.
- **Container filters on analytics and backups.** Every `/v1.0/admin/analytics/*` view takes `containers`, up to
  1000 container names (comma-separated on REST, an array or comma-joined string over the WebSocket `Analytics`
  operation and the MCP `pepperx_analytics` tool), and answers for those containers only: series, breakdown,
  histogram, slow requests, and top keys from the per-container rows, gauges for the per-container gauges, the live
  view's multipart upload list, and the catalog's container list. A list that matches no existing container answers
  empty (`200`) for every grouping, measure, and filter. Combinations the per-container rows cannot answer (grouping
  by operation, command family, status class, status code, client, or error kind, the `operation` filter,
  `excludeStatus`, and histogram measures other than `total`) are a `400` with a container filter, and the single
  `container` filter grouped by status code, client, or error kind is a `400` instead of a node-wide answer.
  `GET /v1.0/backups` takes `containers=a,b,c`, the new `POST /v1.0/backups/enumerate` takes the same query as a
  JSON body (`MaxResults`, `ContinuationToken`, `Container`, `Containers`), and the WebSocket `BackupList` operation
  and MCP `pepperx_backup_list` tool take `Containers` and `containers`. More than 1000 names is a `400`. In
  Durable mode the filters run in SQL. Without a filter, every route answers as before.
- **Trusted forwarded client addresses on HTTP.** `Rest.TrustedProxies`, `S3.TrustedProxies`,
  `Websocket.TrustedProxies`, and `Mcp.HttpTrustedProxies` (addresses or CIDR ranges, IPv4 and IPv6; environment
  `PEPPERX_REST_TRUSTED_PROXIES`, `PEPPERX_S3_TRUSTED_PROXIES`, `PEPPERX_WS_TRUSTED_PROXIES`,
  `PEPPERX_MCP_HTTP_TRUSTED_PROXIES`). From a trusted peer, `X-Forwarded-For` sets the client address in request
  history and on analytics slow requests. The lists are empty by default, and a node without them ignores the
  header as before. See `docs/HIGH_AVAILABILITY.md`, "Forwarded client addresses on HTTP".
- **Command catalog in PepperX.Core.** `PepperX.Core.DataTypes.DataTypeCommandCatalog` lists every command PepperX
  accepts over RESP, with arity, flags, ACL categories, key specs, and subcommands, so a library can classify a
  command (read-only or write, container-wide, blocking, key positions) without PepperX.Server. `TryGet` and
  `TryResolve` ignore case and do not allocate. The RESP command table (`RespCommandTable`, `RespCommandSpec`,
  `RespKeySpec`), the list of server commands (`RespServerCommandNames`), and the embedded Redis `COMMAND INFO` and
  `COMMAND DOCS` captures moved from PepperX.Server to `PepperX.Core.Resp`; `RespCommandSpec` gains `CommandFlags`
  and `IsReadOnly`. No behavior change for PepperX.
- Objects can now store their own user metadata, standard content headers (`Content-Disposition`, `Content-Encoding`,
  `Content-Language`, `Cache-Control`, `Expires`), a checksum (algorithm, value, and type), and, for multipart
  uploads, their part layout. S3, REST, WebSockets, and MCP set and return them (below). Each version keeps its own
  fields. They survive metadata and tag updates, `RENAME`, `MOVE`, and `COPY`, backups (including `IncludeVersions`),
  rehydration, and a restart. An S3 `CopyObject` or a version restore keeps the user metadata, content headers, and a
  full-object checksum, but not the part layout. User metadata is limited to `Storage.MaxUserMetadataBytes` (default
  2048, maximum 8192; `PEPPERX_MAX_USER_METADATA_BYTES`), counted as Amazon S3 counts it. Names starting with
  `pepperx-` are reserved.
- S3: `Content-MD5` is verified on every operation that carries a body (`PutObject`, `UploadPart`,
  `CompleteMultipartUpload`, `DeleteObjects`, object and bucket tagging, `PutBucketVersioning`,
  `PutBucketLifecycleConfiguration`, and `CreateBucket`), directly and through Warden. A malformed value is
  `400 InvalidDigest` and a digest that does not match the body is `400 BadDigest`; either way nothing is stored or
  changed. Uploads are hashed as they stream, so a large `PutObject` is checked without buffering. The header stays
  optional. See `docs/S3_API.md`.
- S3: flexible checksums on `PutObject`. A CRC32, CRC32C, CRC64NVME, SHA1, or SHA256 checksum sent in an
  `x-amz-checksum-*` header or as an `aws-chunked` trailer (what current AWS SDKs and the AWS CLI send by default) is
  verified as the body streams: a mismatch is `400 BadDigest` with Amazon S3's message and stores nothing, and a
  malformed or conflicting checksum request is `400 InvalidRequest`. The checksum is stored, returned by `PutObject`
  (`x-amz-checksum-<algorithm>`, `x-amz-checksum-type: FULL_OBJECT`), and returned by `GetObject` and `HeadObject`
  with `x-amz-checksum-mode: ENABLED` for a whole-object read, so SDKs validate downloads. An upload without a
  checksum gets CRC64NVME, as Amazon S3 does; the new `S3.DefaultChecksumAlgorithm` (`Crc64Nvme` or `None`,
  `PEPPERX_S3_DEFAULT_CHECKSUM_ALGORITHM`) turns that off. `CopyObject` keeps the source's checksum or computes the
  one `x-amz-checksum-algorithm` names, and reports it in `CopyObjectResult`. A structured value's checksum is
  verified but not stored. Through Warden the checksum headers must be signed, and the CORS preflight allows and
  exposes them. A ranged read returns no checksum, as Amazon S3 does, so SDKs do not fail their validation of a range.
  See `docs/S3_API.md`.
- S3: multipart checksums. `CreateMultipartUpload` records `x-amz-checksum-algorithm` and `x-amz-checksum-type`
  (`COMPOSITE`, or `FULL_OBJECT` for CRC32, CRC32C, and CRC64NVME; CRC64NVME is always `FULL_OBJECT`) and returns
  them. `UploadPart` verifies each part's checksum (`400 BadDigest` on a mismatch), computes one when none is sent,
  stores it, and returns it; `UploadPartCopy` computes it into `CopyPartResult`, and `ListParts` reports it.
  `CompleteMultipartUpload` checks the part checksums the request lists (`400 InvalidPart` on a mismatch, and the
  upload stays open) and stores the object's checksum: for `COMPOSITE` the checksum of the part checksums with `-N`,
  for `FULL_OBJECT` the part CRCs combined into the CRC of the whole object, which SDKs validate on download.
  `HeadObject` and `GetObject` return it, and with `partNumber` they return the part's own checksum. An upload without
  an algorithm gets the default CRC64NVME, as does a multipart upload completed over REST (previously neither got a
  checksum). `aws s3 cp`, AWSSDK.S3 `TransferUtility`, boto3 `upload_file`, and the JavaScript v3 `Upload` helper
  upload and validate at their defaults and with an algorithm forced. Through Warden the headers pass through, and the
  CORS preflight allows `x-amz-checksum-type` and exposes `x-amz-checksum-algorithm`. See `docs/S3_API.md`.
- REST, WebSockets, and MCP read and write the user metadata and content headers of a string. A raw REST `PUT` stores
  `Content-Disposition`, `Content-Encoding`, `Content-Language`, `Cache-Control`, and `Expires`, and user metadata
  from `x-pepperx-user-<name>` headers; `GET` and `HEAD` return them. The JSON write (`POST /object`, WebSocket
  `ObjectWrite`, MCP `pepperx_object_write`) takes `UserMetadata`, `ContentDisposition`, `ContentEncoding`,
  `ContentLanguage`, `CacheControl`, and `ExpiresHeader`. Object metadata on every protocol returns them with the
  checksum (`ChecksumAlgorithm`, `ChecksumValue`, `ChecksumType`) and `PartCount`, each version its own. A structured
  value refuses them (`400`). The exception is the `Cache-Control` and `Expires` request headers, which Postman,
  Newman, and browsers send on their own: a structured write ignores them, on S3 too. User metadata over the limit is
  `413 TooLarge`, and OpenAPI and the MCP tool schemas document the new headers and fields. A RESP `SET`, `MSET`, or
  `BITOP` over a string starts with no user metadata or content headers.
- S3: `PutObject`, `CreateMultipartUpload`, and `CopyObject` with `x-amz-metadata-directive: REPLACE` store
  `x-amz-meta-*` user metadata and the `Cache-Control`, `Content-Disposition`, `Content-Encoding`, `Content-Language`,
  and `Expires` headers, and `GetObject` and `HeadObject` return them (of the version asked for), so `rclone
  --metadata` and `s3cmd --preserve` keep modification times and attributes. `CopyObject` with `COPY` keeps the
  source's. The `response-content-type`, `-content-language`, `-expires`, `-cache-control`, `-content-disposition`,
  and `-content-encoding` query parameters override the response headers on `GetObject` and `HeadObject`, so a
  presigned link can download under a chosen file name. Over the limit is `400 MetadataTooLarge`; a structured value
  takes none of these headers (`400 InvalidArgument` naming the header). Through Warden they pass through, and the
  headers and each `x-amz-meta-*` name are exposed to browser scripts. Previously the headers were accepted and
  dropped, and the overrides ignored.
- S3: `GetBucketAcl`, `PutBucketAcl`, `GetObjectAcl`, `PutObjectAcl`, `GetBucketOwnershipControls`, and
  `PutBucketOwnershipControls`, which used to answer `501 NotImplemented`. Every bucket reports what it is: Object
  Ownership `BucketOwnerEnforced`, ACLs disabled, the owner with `FULL_CONTROL`. An ACL that says the same (`private`,
  `bucket-owner-full-control`, or an owner-only policy) is accepted and changes nothing. Anything else is now refused
  with `400 AccessControlListNotSupported`, including `x-amz-acl` and `x-amz-grant-*` on `PutObject`, `CopyObject`,
  `CreateMultipartUpload`, and `CreateBucket`, which used to be accepted and ignored; a refused write stores nothing.
  Through Warden, every owner in a response (ACLs, `ListObjects`, `ListObjectVersions`, and the multipart listings) is
  the tenant GUID and tenant name instead of `pepperx`. See `docs/S3_API.md`.
- S3: a node with `S3.AllowAnonymous` false verifies presigned URLs against its static credential pair, so URLs made
  by `aws s3 presign` and the AWS SDKs work instead of getting `403`. Signature Version 4 presigned URLs follow
  Warden's rules (valid from `X-Amz-Date`, less 15 minutes of clock skew, for `X-Amz-Expires` seconds, at most 7
  days); an expired one gets `403 AccessDenied` ("Request has expired."), a tampered one or one signed with another
  secret `403 SignatureDoesNotMatch`. Signature Version 2 query signing (`AWSAccessKeyId`, `Expires`, `Signature`,
  what boto3 makes by default for a custom endpoint) was already verified and still is; a SigV2 URL with a
  `response-*` override (for example `response-content-disposition`) is now accepted (it was
  `403 SignatureDoesNotMatch`). With `S3.AllowAnonymous`
  true (the default) nothing changes. See `docs/S3_API.md`.
- S3: conditional reads. `GetObject` (whole, ranged, or of a `versionId`) and `HeadObject` evaluate `If-Match`,
  `If-None-Match`, `If-Modified-Since`, and `If-Unmodified-Since` in RFC 9110 order with Amazon S3's precedence, before
  reading the object or checking the range: a matching `If-None-Match` or an unmodified `If-Modified-Since` is
  `304 Not Modified` with `ETag` and `Last-Modified` and no body, and a failed `If-Match` or `If-Unmodified-Since` is
  `412 PreconditionFailed` naming the condition. A structured value compares the ETag of its rendered envelope. So a
  cache or an SDK revalidating an object gets `304` instead of the whole body again. The headers pass through Warden,
  whose CORS preflight now allows them. In analytics a `304` is a success and a `412` a client error with the error
  kind `PreconditionFailed`. Previously the headers were ignored. An `If-Modified-Since` (or
  `x-amz-copy-source-if-modified-since`) later than the server's clock is ignored, as Amazon S3 does. See
  `docs/S3_API.md`, Conditional reads.
- REST: conditional reads, as on S3. `GET` and `HEAD` of an object (current or a `versionId`, whole or with `Range`)
  now send `ETag` (the value S3 reports: the content MD5, a multipart object's `digest-N`, or for a structured value
  the MD5 of the JSON body) and `Last-Modified` (the time of the last write), and evaluate `If-Match`,
  `If-None-Match`, `If-Modified-Since`, and `If-Unmodified-Since` with the evaluator S3 uses: `304 Not Modified` with
  the validators and no body, or `412` with the JSON error body and the new error `PreconditionFailed` (no body on
  `HEAD`). In analytics a REST `304` is a success, and REST errors now carry their `Error` as the error kind
  (`groupBy=errorKind`), so a `412` is a client error of kind `PreconditionFailed`. The C#, JavaScript, and Python SDKs
  expose the two validators on REST read results (`ETag` and `LastModifiedUtc`, `etag` and `lastModifiedUtc`, `etag`
  and `last_modified_utc`) and know the `PreconditionFailed` error. See `docs/REST_API.md`, Conditional reads.
- S3: virtual-hosted-style addressing (`{bucket}.s3.example.com/{key}`), the SDKs' default for Amazon S3. Set the new
  `S3.BaseDomains` (default empty; `PEPPERX_S3_BASE_DOMAINS`, comma-separated) to the host names under which a request
  names its bucket in the host; any other host, the base domain itself, and IP addresses stay path-style, so both
  styles work on one listener. With no base domains nothing changes. The `Location` of `CompleteMultipartUpload` and
  the `Resource` of an error follow the request's style, and presigned URLs (Signature Version 4 and 2) work in both.
  Through Warden, `DataPlane.S3Protocol.BaseDomains` (`PEPPERX_WARDEN_S3_BASE_DOMAINS`) lists domains shared by every
  tenant, and a tenant's own `s3BaseDomain` works too: Warden checks the signature against the host the client signed,
  then forwards path-style with the bucket's backend name, so the nodes need no configuration. The deployment provides
  a wildcard DNS name and, for TLS, a wildcard certificate. `tests/AwsCliTest.sh` and `.bat` take `--virtual-host`,
  and the boto3 and JavaScript scripts `--addressing virtual`. See "Virtual-hosted-style addressing" in
  `docs/S3_API.md`.
- S3: a node with `S3.AllowAnonymous` false now verifies the chunk signatures of signed streaming uploads
  (`STREAMING-AWS4-HMAC-SHA256-PAYLOAD`, what AWSSDK.S3 sends with checksums off) and also the trailer signature of
  `STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER` (AWSSDK.S3 at its defaults), chunk by chunk as the body streams, on
  `PutObject` and `UploadPart`. A chunk or trailer changed after signing, or a missing chunk or trailer signature, is
  `403 SignatureDoesNotMatch` and stores nothing, so a trailing checksum now protects against tampering too.
  `S3.VerifyChunkSignatures` (default `true`, `PEPPERX_S3_VERIFY_CHUNK_SIGNATURES`) turns it off. Every other signed
  streaming body (`PutObjectTagging`, `PutBucketTagging`, `DeleteObjects`, `CompleteMultipartUpload`, `CreateBucket`,
  and the ACL, ownership, lifecycle, and versioning writes) has its chunk signatures verified before the operation
  runs. Through Warden, Warden verifies them (Warden, below). See "Chunk and trailer signatures" in `docs/S3_API.md`.
- S3: part-aware reads. `GetObject?partNumber=N` and `HeadObject?partNumber=N` answer with part `N` of an object
  completed by `CompleteMultipartUpload`: `206 Partial Content`, the part's bytes and length, `Content-Range` against
  the whole object, `x-amz-mp-parts-count`, and the whole object's `ETag`, so part-based downloaders (the AWS SDK for
  Java v2 transfer manager, AWSSDK.S3 `TransferUtility` with `MultipartDownloadType.PART`, `aws s3api get-object
  --part-number`) fetch an object by its upload boundaries. A single-part object answers `partNumber=1` with the
  whole object; a part past the last is `416 InvalidPartNumber`; `partNumber` with a `Range` header is
  `400 InvalidRequest`. `versionId`, the conditional headers (evaluated first, against the whole object), and the
  `response-*` overrides combine with it. Through Warden a part read stays `Object:Read`, and `Content-Range` and
  `x-amz-mp-parts-count` are exposed to browser scripts. Previously `partNumber` was ignored and the whole object was
  returned. A multipart object completed before this release has no recorded layout and reads as one part. See
  "Reading by part" in `docs/S3_API.md`.
- S3: conditional writes. `PutObject`, `CompleteMultipartUpload`, and `CopyObject` (destination) take
  `If-None-Match: *` and `If-Match`, and `DeleteObject` takes `If-Match`, as Amazon S3 does: a condition that does
  not hold is `412 PreconditionFailed` (with `<Condition>`), `If-Match` on a key with no current object is
  `404 NoSuchKey`, and a write whose key changed between the check and the commit is `409 ConditionalRequestConflict`.
  The condition is checked again under the key lock as the write commits, in Durable mode across every node of a
  cluster and in Memory mode, so of concurrent `If-None-Match: *` writers exactly one wins and an `If-Match` loop is a
  compare-and-swap. A multipart upload is checked at completion (a `412` leaves it open). REST `PUT` and `POST` on
  `/object` take the same headers with the same results (`412 PreconditionFailed`, a new REST error, `409 Conflict`,
  `404`). Previously the headers were ignored and the write always happened. See `docs/S3_API.md`, Conditional writes.
- S3: browser-based POST uploads (`PostObject`, the "presigned POST" of boto3's `generate_presigned_post`, the
  JavaScript SDK's `createPresignedPost`, and the .NET SDK's `CreatePresignedPostAsync`). A `multipart/form-data`
  `POST /{bucket}` stores the file under the form's `key` (with `${filename}` replaced by the file's base name), with
  its `Content-Type`, content headers, `x-amz-meta-*` user metadata, `tagging`, and checksum, and answers per
  `success_action_redirect` (`303`) or `success_action_status` (`200`, `201` with a `PostResponse`, or the default
  `204`). The policy is always enforced as Amazon S3 enforces it (expiration; `eq`, `starts-with`, and
  `content-length-range` conditions; every field covered), its signature verified when `S3.AllowAnonymous` is false;
  violations are `403 AccessDenied`, `400 EntityTooLarge`, `400 EntityTooSmall`, or `400 InvalidPolicyDocument`, and
  store nothing. An `acl` field and refused headers sent as fields follow `PutObject`'s rules; a structured value's
  envelope type is refused. Through Warden the form's Signature Version 4 is verified with the credential
  `x-amz-credential` names, the upload is authorized as `Object:Update` and audited as `PostObject`, the policy is
  evaluated against the bucket name the client used, and answers carry the frontend bucket name; the form is read
  within `DataPlane.S3Protocol.DeleteObjectsBodyLimitBytes` (4 MiB by default). The node must set
  `S3.BehindWarden` and list Warden in `S3.TrustedProxies`, since it skips its own policy check only on Warden's `x-pepperx-post-policy-verified` header
  from a trusted address. Previously a form upload was `501 NotImplemented`. A form refused while its file is still
  arriving is answered after the node reads and discards up to 64 MiB or 5 seconds of the rest, so a client that sends
  the whole form before reading sees the `400` instead of a connection reset. A page using `fetch` needs CORS, which
  Warden answers and a node answers with `S3.CorsOrigins` (below). See `docs/S3_API.md`, Browser-based POST uploads.
- S3: CORS on a node's S3 listener with the new optional `S3.CorsOrigins` setting (default empty;
  `PEPPERX_S3_CORS_ORIGINS`, comma-separated), so a browser page on a listed origin (or any origin with `*`) can call
  a node directly, as it calls Amazon S3, including `fetch` POST uploads. A preflight (`OPTIONS` with `Origin` and
  `Access-Control-Request-Method`) is answered `200` without authentication when the origin is listed, the method is
  `GET`, `PUT`, `POST`, `DELETE`, or `HEAD`, and the requested headers are S3 request headers (`Authorization`,
  `Content-*`, `x-amz-*`, `If-*`, `Range`, and the rest); any other preflight is `403 AccessForbidden` with Amazon S3's
  "CORSResponse: This CORS request is not allowed" message and no CORS headers. Every other answer to a listed
  origin, errors included, carries `Access-Control-Allow-Origin`, `Vary: Origin`, and `Access-Control-Expose-Headers`
  (`ETag`, `x-amz-version-id`, the checksum headers, `x-amz-request-id`, `Content-Range`, `Last-Modified`, the
  object's `x-amz-meta-*` names, and more); the preflight's `Access-Control-Max-Age` is 600. Each entry must be `*` or
  `scheme://host[:port]`, checked at startup. With the setting empty the listener sends no CORS, as before. The rules
  and header lists are shared with Warden (`PepperX.Core.S3.S3Cors`), whose S3 preflight now also allows `Range`,
  `x-amz-expected-bucket-owner`, `x-amz-tagging`, `x-amz-acl`, and the JavaScript SDK's `amz-sdk-*` headers when it
  names none, and exposes `Last-Modified`, `x-amz-id-2`, `Accept-Ranges`, `x-amz-expiration`,
  `x-amz-bucket-region`, `x-amz-server-side-encryption`, and `Location`. See `docs/S3_API.md`, Browser access (CORS).
- Telemetry: S3 outcome counters, so an operator can see from Grafana whether clients hit conditional failures,
  integrity failures, or refused headers. On a node: `pepperx.s3.requests` (by operation, status class, with `304` as
  its own `not_modified` class, and how the request authenticated: `signed`, `presigned`, `post_policy`,
  `anonymous`), `pepperx.s3.conditional_requests` (`passed`, `not_modified`, `precondition_failed`, `conflict`,
  `error`), `pepperx.s3.checksums` (flexible checksums and `Content-MD5` by algorithm: `verified`, `computed`,
  `mismatch`, `invalid`), `pepperx.s3.chunk_signatures` (`verified`, `failed`), `pepperx.s3.refused_headers` (by
  header family: `sse_c`, `sse_kms`, `encryption`, `storage_class`, `object_lock`, `website_redirect`,
  `expected_bucket_owner`, `acl`, `object_ownership`), and `pepperx.s3.bytes.sent` / `pepperx.s3.bytes.received`
  by operation. They count every answered request, refusals made before an operation runs included, and carry no
  bucket, key, or client label. `s3 <Operation>` spans gain `pepperx.s3.condition`, `pepperx.s3.checksum.algorithm`,
  `pepperx.s3.checksum.outcome`, `pepperx.s3.part_number`, and `pepperx.s3.error_code`. Warden counts the same from
  the proxy as `warden_s3_requests_total`, `warden_s3_conditional_requests_total`, `warden_s3_checksums_total` (the
  node's verdict, read from its answer), and `warden_s3_refused_headers_total` (with `refused_by` `warden` or
  `node`). `PepperX - S3` gains an "Integrity and Conditional Requests" row (conditional failure rate and outcomes,
  checksum algorithms in use, integrity failures, bytes streamed by `GetObject`, refused headers, status classes, and
  authentication), and `PepperX.Warden - Protocols` an "S3 outcomes" row. Analytics now record the error kind of a
  refusal made before the operation runs (`InvalidStorageClass`, `NotImplemented`, `AccessControlListNotSupported`,
  `BadDigest`, `InvalidDigest`), which used to be recorded without one. See `docs/TELEMETRY.md` and
  `docs/ANALYTICS.md`.
- REST: `GET /v1.0/admin/settings` returns an `S3` block (region, anonymous access, base domains, CORS origins, default
  checksum, chunk signature verification, encryption attestation, user metadata limit), and `PUT /v1.0/admin/settings`
  accepts `S3BaseDomains` (restart), `S3DefaultChecksumAlgorithm`, `S3VerifyChunkSignatures`,
  `S3AttestEncryptionAtRest`, and `MaxUserMetadataBytes` (live). The multipart upload listing returns each upload's
  `ChecksumAlgorithm` and `ChecksumType`, and the part listing each part's `Checksum`.
- `S3.BehindWarden` (default `false`), and `PEPPERX_S3_BEHIND_WARDEN`, `PEPPERX_S3_ALLOW_ANONYMOUS`,
  `PEPPERX_S3_STATIC_ACCESS_KEY`, and `PEPPERX_S3_STATIC_SECRET_KEY`. The two switches stop the node when the value is
  not a boolean.
- A REST multipart completion returns `VersionId` and the `x-pepperx-version-id` header.
- A node that requires signed S3 requests but still has the default secret logs a warning at startup.
- The OpenAPI document describes `If-Match` and `If-None-Match` on `POST /object`, with `404`, `409`, and `412`.

#### PepperX.Warden

- **A new server, `PepperX.Warden`** (projects `src/PepperX.Warden.Core` and `src/PepperX.Warden.Server`), built on
  `SwitchboardApplicationProxy` 7.3.1. It loads `warden.json` (path from `PEPPERX_WARDEN_SETTINGS_FILE`) with
  `PEPPERX_WARDEN_*` environment overrides, refuses missing or all-zero token and secret keys, serves anonymous
  `GET /v1.0/api/health` and `GET /v1.0/api/ready` on the management port (9000) and the REST data port, and drains
  on SIGINT or SIGTERM. See `docs/WARDEN.md` and `docs/WARDEN_REST_API.md`.
- **Database.** Warden stores its records in SQLite (default), MySQL 8.4, PostgreSQL, or SQL Server 2022, with
  handwritten SQL per provider, versioned migrations that several replicas can run at once, and a `database` health
  check. `database.maxPoolSize` (default 100, from 1 to 1000) caps the PostgreSQL, MySQL, and SQL Server pools.
- **Identity.** Accounts, tenants, administrators, users, credentials, sessions, roles, permissions, and role
  assignments, with tenant isolation on every method, cascading deletes, PBKDF2-SHA256 passwords, and credential
  secrets encrypted with AES-256-GCM and shown once. Tenant names are unique, ignoring case: a create or rename to a
  name another tenant has is `409 Conflict` (tenants that already shared a name are left as they are, with a
  warning and a `ConfigurationWarning` audit record at every start).
- **First run.** Warden creates a protected default account, a protected default tenant with ID `default`, and a
  protected system administrator, `admin@pepperx` with password `password`. These are public development defaults:
  Warden logs a warning when it creates the administrator with the default password. Setting
  `bootstrap.administratorPassword` (or `PEPPERX_WARDEN_BOOTSTRAP_PASSWORD`) to an empty string generates a password
  into `bootstrap.passwordFile` instead, never into the log. Once a node is healthy, one replica also puts an
  example container, `example`, in the default tenant, holding `hello.txt` (`text/plain`), which explains how to
  fetch it over REST and S3. It is seeded once, with retries and without blocking startup, audited as a system
  `ContainerProvisioned` event, and never created again once deleted; an upgraded database gets it only if its
  default tenant has no containers. `bootstrap.exampleData` (`PEPPERX_WARDEN_BOOTSTRAP_EXAMPLE_DATA=false`) turns it
  off.
- **Authentication.** Session tokens (AES-256-GCM, key rotation through `Auth.PreviousTokenEncryptionKeys`) issued by
  `POST /v1.0/token` for users, administrators, and credentials, with refresh, validation, details, logout, and
  `GET /v1.0/whoami` on the management port and the REST data port. Direct access keys, signed requests
  (HMAC-SHA256 with replay protection shared by every replica), and administrator API keys (`x-api-key`,
  management port only). One scheme per request, tenant hints that must agree, failed-attempt rate limits with
  `Retry-After` (`429 TooManyRequests`), and passwords and secret keys refused without TLS unless
  `Security.AllowSecretsWithoutTls`. Each replica caches the access keys that authenticated recently for
  `auth.keyCacheSeconds` (default 30, 0 to 300, 0 turns it off); a hit still checks the secret or signature, the
  expiry, and authorization, and any authorization change evicts it.
- **Authorization.** Eight built-in roles (TenantAdmin, SecurityAdmin, Auditor, ContainerAdmin, Editor, Viewer,
  TenantMember, Custom) seeded with stable IDs on every start; built-in roles can be cloned into editable tenant
  roles. An evaluator applies the administrator, `IsAdmin`, and `IsTenantAdmin` bypasses, then tenant and
  resource-scoped RBAC with explicit deny winning and an owner ceiling on credentials. An operation scope map
  classifies every PepperX REST route, S3 operation, WebSocket operation, MCP tool, and RESP command; anything
  unmapped is refused and never forwarded. Effective permissions are cached and invalidated through per-tenant
  version counters polled every second.
- **Accounting.** Audit records for every authentication, session, identity, RBAC, authorization, settings, and
  container event, with request, correlation, and trace IDs, including `SessionExpired`, `CredentialUsed` (at most
  one per credential per `Audit.CredentialUsedIntervalSeconds`), and `ConfigurationWarning` for insecure settings.
  A failed sign-in records the access key or email it attempted (never a password, secret, signature, token, or
  API key), in the credential's tenant when the key names one. Request history on all four databases with redacted
  headers, URLs, and JSON bodies, a bounded write queue that drops (and counts) instead of blocking, hourly pruning,
  data-plane bodies off by default, and health and readiness probes left out unless
  `RequestHistory.CaptureHealthChecks`. Metrics, stage spans, and (with `Telemetry.EnableLogs`) log lines are
  exported over OTLP.
- **Container namespace.** Each tenant names its own containers; Warden maps each frontend name to a `wx-` backend
  container, so two tenants can use the same name. A reconciler finishes or rolls back interrupted creates and
  deletes and reports orphans without deleting backend data. A tenant's `SELECT n` maps to its own `resp<n>`, or to
  the container set with `PUT /v1.0/containers/{c}/resp-index`. Administrators can adopt an existing backend
  container and release a mapping without deleting data.
- **Six data planes**, on PepperX's own ports so clients only add credentials, each refusing anything it cannot
  classify:
  - **REST (8000).** Container names are rewritten in the path, query, body, and copy source, and back in replies,
    error text included. Warden answers container create, delete, list, and `resp-index` itself, and narrows search,
    analytics, and backups to the caller's containers. An unknown route is `404 NotFound`; a route the caller may not
    use is `403`.
  - **S3 (8001).** AWS Signature Version 4 in the `Authorization` header or presigned (up to 7 days), with the tenant
    found from the access key, the credential's regions (`us-west-1` by default), and 15 minutes of clock skew.
    Path-style, or virtual-hosted under a shared or tenant base domain (Added, PepperX server). Buckets are the
    tenant's frontend containers. An operation PepperX does not implement is `501 NotImplemented`, audited and never
    forwarded. Keys with `.` or `..` path segments are refused.
  - **WebSockets (8002).** The upgrade is authenticated with the usual headers or an `access_token` query parameter;
    every message is classified and authorized, names are rewritten both ways, and pushed events are confined to the
    containers the subscription may read. Closes with 4401 when the credentials stop authenticating, 4403 after
    `DataPlane.WebsocketProtocol.CloseAfterDenials` denials, and 1009 above the message limit (128 MiB).
  - **MCP over HTTP (8003).** `MCP-Session-Id` is bound to its principal and tenant (404 for anyone else), every
    JSON-RPC message is classified, tool arguments are rewritten, `tools/list` shows only the tools the caller may
    call, and streamed replies are rewritten event by event. A session's node is shared between replicas through the
    shared state store.
  - **MCP over TCP (8004).** Both PepperX framings; the first request must be `warden/authenticate` (`-32040` until
    then, and the connection closes after 30 seconds without it).
  - **RESP (6379).** `AUTH <token>`, `AUTH <accessKey> <secretKey>`, and `HELLO 3 AUTH`; every command authorized
    (`-NOPERM` and an audit record on denial), `SELECT n` and `PEPPERX.SELECT` resolved through the namespace, pub/sub
    channels prefixed per tenant, and server-wide commands answered by Warden itself for tenants. `MOVE`,
    `COPY ... DB`, and `SWAPDB` are refused for tenants, and `FLUSHALL` is for system administrators only.
- **High availability.** Replicas share failed-login limits, MCP session routes, and invalidations through the
  reserved `wx-system-state` container on the nodes (`SharedState.Enabled`), falling back to per-replica state with a
  degraded readiness check. Singleton jobs run on one replica at a time through database leases. Nodes are found by
  DNS (`Backend.NodeHostname`) or listed in `Backend.Nodes` (name, host, and per-surface ports).
  `Backend.ConnectTimeoutMs` (2000) makes a stopped node fail fast so the request is retried on another, and
  `Backend.MaxTcpConnections` (10000) caps RESP and MCP over TCP connections per node. Readiness reports ready only
  once Switchboard sees a healthy node on every enabled surface.
- **Proxy routes and rolling restarts.** For system administrators, `GET /v1.0/proxy/nodes` and
  `GET /v1.0/proxy/instances`, and `POST /v1.0/proxy/nodes/{nodeId}/drain` and `/undrain`. A drain is recorded as a
  lease so every replica applies it, closes the node's WebSockets with 1001 at the `Shutdown.DrainTimeoutMs`
  deadline, and is audited. `docker/warden/rolling-restart.sh` drains, restarts, and undrains every node, then every
  replica, one at a time (`--dry-run`, `--force`, `WAIT_TCP=1`).
- **Listener TLS.** The management port and every data-plane listener take a PFX file and password, or a PEM
  certificate and private key (`ssl`, `pfxCertificateFile`, `pfxCertificatePassword`, `pemCertificateFile`,
  `pemPrivateKeyFile`). A listener with `ssl` and no usable certificate stops startup with a message naming the
  setting.
- **Management API.** Accounts, administrators, tenants, users, credentials (secret shown once, rotation),
  sessions, roles (built-in, clone), permissions, assignments, credential scopes, audit, request history, the
  container registry and reconcile findings, settings, and restart, with OpenAPI at `/openapi.json` and CORS from
  `Management.CorsOrigins`. Deleting a tenant that still has containers is `409 TenantHasContainers`.
  `DELETE /v1.0/tenants/{tenantGuid}/nuke` (system administrators; `confirm` must equal the tenant ID) deletes the
  tenant, its backend containers, and everything it owns; it is resumable (`503 TenantNukeIncomplete`), not
  idempotent. `DELETE /v1.0/tenants/{tenantGuid}/users/{userGuid}/nuke` does the same for one user. Only a system
  administrator may set `IsAdmin` or change a user that has it; a tenant administrator may set `IsTenantAdmin` in
  its own tenant; nobody may delete or nuke themselves.
- **Benchmark.** `Test.Performance --mode warden` and `bench/warden.sh` measure what Warden costs on the Docker stack
  against one node, a vanilla Switchboard, one replica, and the whole stack. The first results are summarized in
  `docs/WARDEN.md`.
- **Object version permission.** A new `ObjectVersion` resource type: permanently deleting an object version (REST,
  WebSocket, and MCP deletes with a version ID, S3 `DeleteObject?versionId`, and S3 `DeleteObjects` whose body names
  a `VersionId`) needs `ObjectVersion:Delete`, which only `TenantAdmin` and `ContainerAdmin` hold. The versioning,
  retention, lifecycle, version-list, and restore routes, operations, and tools have scope-map rows; Warden reads
  `DeleteObjects` bodies (bounded by `dataPlane.s3Protocol.deleteObjectsBodyLimitBytes`) and forwards them unchanged;
  `ListVersionsResult` names the frontend bucket; permanent deletes are audited as `ObjectVersionDeleted` with their
  version IDs.
- Warden: chunk and trailer signatures of signed streaming S3 uploads (`STREAMING-AWS4-HMAC-SHA256-PAYLOAD` and
  `-TRAILER`, what AWSSDK.S3 sends over HTTP) are verified as Warden forwards the body, with the credential's signing
  key, through a Switchboard 7.3.0 request body filter. Each chunk is held at Warden until its signature verifies and
  only then passed to the node, so the node never receives a byte of a chunk that fails. A chunk or trailer changed
  after signing, a missing chunk or trailer signature, a trailer on the untrailered mode, or a signed streaming mode on
  a presigned request is `403 SignatureDoesNotMatch` (naming the chunk, audited, with Warden's CORS headers); the
  upstream request is aborted, so nothing is stored and an existing object or a recorded part is left as it was. A
  body that ends before its terminal chunk is `400 IncompleteBody`. The held bytes count against
  `dataPlane.hookBufferBudgetBytes` (`503 SlowDown` with `Retry-After` when it is spent; a single chunk over 64 MiB is
  `400 InvalidArgument`). `STREAMING-UNSIGNED-PAYLOAD-TRAILER` uploads are forwarded as before, the node checking
  their trailing checksum. `dataPlane.s3Protocol.verifyChunkSignatures` (default `true`,
  `PEPPERX_WARDEN_S3_VERIFY_CHUNK_SIGNATURES`, live through `PUT /v1.0/settings`) set to `false` checks only the seed
  signature. New counter `warden_s3_chunk_signatures_total` (`operation`, `outcome`: `verified`, `failed`), shown in
  the "S3 outcomes" row of `PepperX.Warden - Protocols`. See "Through Warden" in `docs/S3_API.md`.
- Warden: `dataPlane.s3Protocol.postObjectEnabled` (default `true`; `PEPPERX_WARDEN_S3_POST_OBJECT_ENABLED`). Set to
  `false`, Warden refuses browser form uploads with `403 AccessDenied` and an audit record, before anything is
  forwarded. See `docs/WARDEN.md`.
- Warden: the audit lists (`GET /v1.0/audit`, `GET /v1.0/tenants/{tenantGuid}/audit`) take `protocol`, `requestType`,
  and `statusCode` filters, and `AuditQuery` takes `requestType` and `statusCode`. See `docs/WARDEN_REST_API.md`.
- Warden: the management OpenAPI document describes the settings: `GET /v1.0/settings` answers, and `PUT` takes, the
  `WardenSettings` schema, whose `dataPlane.s3Protocol` is `S3Options` with each field described (base domains, POST
  uploads, chunk-signature verification, regions, limits).

#### Dashboards

- **The Warden dashboard** (`dashboard/warden`, image `pepperx-warden-dashboard`), started from a copy of
  `dashboard/`. Sign-in with email and password (and an optional tenant) or an access key; a sidebar of ten entries
  with tabs that hides what the role cannot open; a tenant switcher; Home with health, request KPIs, an activity
  chart, recent denials, and links to Grafana, Prometheus, and Tempo; request history; an API Explorer driven by
  `/openapi.json`; every administration page (tenant and user nuke, the admin flag rules, a credential owner picker
  that searches the tenant's users, the one-time secret dialog); Proxy (node drain and resume, replicas); Server and
  Settings; and PepperX's container, object, upload, search, query, backup, analytics, and capacity views through
  Warden's REST data plane, with Clients and node settings for system administrators. A setup wizard, a replayable
  tour, and strings in six locales with two pseudo-locales and `npm run i18n:check`.
- **Object versioning (both dashboards).** A container's detail has a Versioning section with the state, Enable and
  Suspend (enabling asks for confirmation, since it cannot be undone), the retention form, and the noncurrent
  version, noncurrent byte, and delete marker counts. The objects view has a "Show versions" toggle that lists every
  version and delete marker, with Undelete for deleted keys, and each object has a Versions drawer with Download,
  Restore as current, and Delete permanently; a structured version also offers View, which shows its JSON
  envelope, and downloads as the envelope. Capacity shows versions and markers per container, and the backup
  dialog has "Include all versions". The Warden dashboard hides or disables each action the user's role does not
  allow.
- **Multi-select delete on tables (both dashboards).** Tables of deletable records have a checkbox column with a
  select-all for the page, a bar with the count, "Delete selected", and "Clear selection", a confirmation that names
  the count, and a list of the rows that could not be deleted and why (they stay selected). Protected rows (the
  system tenant, protected administrators, built-in roles, the caller itself, the caller's own session) cannot be
  selected, and a caller who may not delete gets no checkboxes.
- **Longer time ranges.** The Analytics range picker offers "Last 90 days" in both dashboards (sent as `fromUtc`,
  `toUtc`, and `bucketMinutes=360`, since the node's `range` stops at `month`). The Warden dashboard's Home and
  Request history offer "Last 60 days" in 6-hour buckets, matching the Docker stack's 60-day request history; the
  PepperX dashboard's keep four presets, since a node keeps 30 days of request history by default.
- **Navigation in sections with tabs.** The PepperX dashboard's sidebar has five entries (Home, Data, Analytics,
  API Explorer, Node), with Containers, Objects, Uploads, Search, Query, and Backups as tabs of Data and Capacity,
  Connect, and Settings as tabs of Node. Each tab has its own URL, and the old URLs redirect.
- Node dashboard: the S3 fields of an object. The object details show its checksum (algorithm, value, and
  `FULL_OBJECT` or `COMPOSITE`), part count, content headers, and user metadata under the `x-amz-meta-` names S3
  clients see (an RFC 2047 value is shown decoded). The upload dialog sets `Content-Disposition`, `Cache-Control`,
  `Content-Encoding`, `Content-Language`, `Expires`, and user metadata rows, checked as the node checks them
  (header-name characters, the reserved `pepperx-` prefix, duplicates, `Storage.MaxUserMetadataBytes`). The Uploads
  view shows each upload's checksum algorithm and type and each part's checksum. Settings has an S3 card for
  `S3.BaseDomains`, `S3.DefaultChecksumAlgorithm`, `S3.VerifyChunkSignatures`, `S3.AttestEncryptionAtRest`, and
  `Storage.MaxUserMetadataBytes`. The Connect page has S3 snippets (AWS CLI, boto3, JavaScript v3, AWSSDK.S3) that use
  virtual-hosted addressing when base domains are set and cover checksums and presigned downloads. Analytics shows
  `304` as a success.
- Warden dashboard: Data > Connect shows the active tenant's S3 endpoints through Warden (path-style, and
  virtual-hosted for the tenant's `s3BaseDomain` and each shared base domain) with copy-paste snippets for the AWS CLI,
  boto3, the AWS SDK for JavaScript v3, and AWSSDK.S3, each with a presigned URL and a presigned POST; the same opens
  from a new "S3 connection" action on a tenant (with its base domain) and on a credential (with its access key). The
  Tenants table has an S3 endpoint column. System > Settings has an S3 card for `dataPlane.s3Protocol`: shared base
  domains one per line (with hints for entries the server will refuse or normalize), POST uploads, and the rest, each
  with help linking `docs/S3_API.md`, and a live switch for chunk-signature verification (`verifyChunkSignatures`). The Audit
  page filters by protocol, request type (labelled with the S3 operations audited under it), and status code (labelled
  with the S3 error codes), and Request history suggests the S3 statuses. The dashboard image reads `WARDEN_S3_URL`
  (default `http://127.0.0.1:8001`) for the snippets.

#### SDKs

- **PepperX.Warden support in the C#, JavaScript, and Python SDKs.** An optional authentication setting: a fixed
  bearer or `x-token`, a managed session (email and password or credential exchange, refreshed before expiry),
  direct access keys, or signed requests matching Warden's signer (shared vectors in
  `sdk/fixtures/auth/signing-vectors.json`). The WebSocket clients send the same headers or `access_token`. Each SDK
  adds a `WardenManagementClient` (Python also `AsyncWardenManagementClient`) over every management route, with list,
  enumerate, and all-pages helpers, `WardenException` or `WardenError` carrying the server's code and request ID, a
  `Forbidden` error type, and a live suite against a self-started node and Warden. Warden's camelCase enums are read
  as typed values in any case (C#: the `PepperX.Sdk.Warden` enums, an unknown value reads as null; Python: the
  `Warden*` enums, including the new `WardenAuthScheme`, `WardenAuthenticationResult`, and
  `WardenAuthorizationResult`, an unknown value stays the raw string). Compare with enum members, not strings.
- **Object versioning in the C#, JavaScript, and Python SDKs.** The REST clients read and set a container's
  versioning state and retention, list versions one page at a time (`GET .../versions` or `POST .../versions/enumerate`)
  or across pages with a helper that follows `NextKeyMarker` and `NextVersionIdMarker`, take a version ID on object
  reads, metadata, `HEAD`, metadata updates, and deletes, restore a version, and return a delete result (version ID,
  delete marker created or removed) read from `x-pepperx-version-id` and `x-pepperx-delete-marker`. The WebSocket
  clients add the six versioning operations, `VersionId` on `ObjectRead`, `ObjectReadMetadata`, and `ObjectDelete`, and
  the full delete result including `PromotedVersionId`. The container, object metadata, write, and read models carry
  the versioning fields, backups take `IncludeVersions`, `InvalidVersioningTransition`, `NoSuchVersion`, and
  `MethodNotAllowed` are typed errors (with a version ID, an unknown version raises instead of reading as missing), and
  the Warden enums add the `ObjectVersion` resource type and the `ObjectVersionDeleted` audit event. Each SDK has a
  versioning example and unit tests; its live versioning tests run with `PEPPERX_VERSIONING=1` and include reading
  an older version of a hash as its envelope. The Python `read_object` result carries `value_type`, `version`, and
  `member_count` from the response headers, as the C# and JavaScript results do.
- SDKs (C#, JavaScript, Python): object metadata and read results carry user metadata, `Content-Disposition`,
  `Content-Encoding`, `Content-Language`, `Cache-Control`, `Expires` (`ExpiresHeader`), the checksum (algorithm,
  value, type), and the part count, over REST and WebSockets; writes take the user metadata and content headers
  (REST sends them as headers, or as the JSON write when a value is not US-ASCII) and REST writes take `If-None-Match:
  *` and `If-Match` for create-only writes and compare and swap. REST reads take `If-None-Match`,
  `If-Modified-Since`, `If-Match`, and `If-Unmodified-Since`, and a `304` is a read result marked not modified. New
  typed errors for `412 PreconditionFailed` and for a `409` on a conditional write (C# `PreconditionFailedException`
  and `ConditionalWriteConflictException`; `PreconditionFailedError` and `ConditionalWriteConflictError` in JavaScript
  and Python). A condition on a WebSocket write, `If-None-Match` other than `*`, or a condition with no-overwrite is
  refused before anything is sent. The Python REST client now returns an object's bytes as stored when its
  `Content-Encoding` is `gzip` or another encoding httpx would decode. The Warden management clients read and update
  `dataPlane.s3Protocol` as a typed object, list the environment-overridden settings, expose a refused field's name,
  and filter audit records by `protocol`, `requestType`, and `statusCode` (the C# audit list no longer refuses
  `Protocol` and `SessionId`). Each SDK has a "Using S3" README section and an S3 example with its language's AWS
  SDK (`dotnet run --project src/Sdk.ConsoleApp -- s3`, `node examples/s3.mjs`, `python examples/s3.py`), run by
  its tests against a node and through Warden, path-style and virtual-hosted; the AWS SDKs are test and example
  dependencies only. The shared fixtures add object, Warden, and S3 analytics samples (`ObjectReadPart`,
  `ObjectExistsPart`, the names of refused requests). No package version changed. See `sdk/README.md`.

#### Docker

- **The Warden stack, `docker/compose.warden.yaml`.** An edge Switchboard (the only service that publishes ports, with
  `PreserveHost` so signatures survive and a 2-second connect timeout), `WARDEN_REPLICAS` Warden replicas (45-second
  stop grace period), `WARDEN_NODES` PepperX nodes that publish nothing, PostgreSQL with the `pepperx`, `warden`, and
  `edge` databases, the Warden dashboard, the edge's dashboard, and the `telemetry` profile, with Prometheus and Tempo
  also published on `127.0.0.1:9090` and `127.0.0.1:3200` for the dashboard's links, and healthchecks on every HTTP
  service. Request history is kept 60 days. Six Grafana dashboards in a `PepperX.Warden` folder (Overview,
  Authentication, Authorization, Protocols, Backend, High availability). A `bench` profile for `bench/warden.sh`.
- **Warden scripts.** `factory/reset.sh` and `reset.bat --warden` (with `--empty`) reset the stack and seed it through
  `factory/seed_warden.py`: tenants `acme` and `globex` with users, credentials, a custom role, containers, and
  traffic, the credentials written to `warden/seed/credentials.local.json`. `update.sh` and `update.bat --warden`;
  `build-warden.*` and `build-warden-dashboard.*`, also run by `build-all.*`. `smoke/smoke.py --warden` runs every
  surface with a seeded credential, breach checks between tenants (also alone as `breach`), and failover drills
  under load (`load --failover`, with a per-drill summary).

#### Tests and documentation

- **Warden tests.** `WardenCoverage` fails when a PepperX REST route, WebSocket operation, MCP tool, or RESP
  command has no row in the operation scope map, or a row names something PepperX does not expose. `WardenHarness`
  runs in-process nodes behind Warden (one, or several balanced with `Backend.Nodes`) on the selected database and
  opens the real clients for every protocol. `WardenBreach` has tenant A try tenant B's containers, sessions,
  channels, and backups, the administrator routes, and role escalations over every protocol.
  Every suite also runs on PostgreSQL, MySQL, and SQL Server (`Test.Automated --provider <name>`;
  `docker/compose.test.yaml` adds MySQL and SQL Server). The AWS CLI, redis-py, ioredis, `redis-benchmark`,
  MCP, and WebSocket client tests take Warden credentials.
- **Documentation.** `docs/WARDEN.md` and `docs/WARDEN_REST_API.md`; "Through Warden" sections in every protocol
  reference; Warden in `HIGH_AVAILABILITY.md`, `OPERATIONS.md`, `DOCKERHUB_README.md`, and the Docker READMEs; a
  README that shows both deployments, without Warden as an unauthenticated backend service and with Warden as a
  standalone storage platform. `docs/MEMORY_MODE.md` compares PepperX's memory accounting with Redis's and states
  that Memory mode is volatile by design; `docs/RESP_API.md` explains why `WAIT` and replication do not apply and
  which standalone client to use in each library. `postman/PepperX.Warden.postman_collection.json` (148 requests in
  21 folders) and its environment.
- **Versioning documentation and Postman.** `docs/VERSIONING.md` covers the model, every protocol, retention,
  capacity, backups, Warden permissions, and the dashboards, and each protocol reference has a "Versioning" section.
  The PepperX Postman collection has a Versioning folder (structured versions included), and the Warden collection covers the `ObjectVersion`
  permission and versioning through the data plane.
- **S3 documentation.** `docs/S3_API.md` documents every behavior above, with what Amazon S3 does where PepperX
  differs, the headers PepperX refuses, the error codes, the client conformance matrix, and the "Through Warden"
  rules. The README and Docker Hub pages describe the S3 surface as it now is, and `docs/OPERATIONS.md` lists the new
  settings and environment variables.
- Benchmarks: `bench/s3.sh` and `Test.Performance --mode s3` measure the S3 endpoint before and after the S3 work,
  direct to a node and through Warden: 1 GiB `GetObject` throughput and server memory, `PutObject` with each checksum
  algorithm and with signed chunks, conditional writes, and multipart uploads. The first round is in
  `bench/results/s3-497508e1-*.json` and summarized in `bench/README.md`, `docs/S3_API.md` (Performance), and
  `docs/WARDEN.md` (Performance): a 1 GiB `GetObject` now holds +3 MiB instead of +2,043 MiB and runs 36 percent
  faster, while the default CRC64NVME checksum costs 23 percent of single-stream upload throughput from clients that
  send no checksum. A second round after the S31 performance work (`bench/results/s3-60f90c66-*.json`) found
  no measurable cost left for the default checksum or chunk-signature verification, and uploads faster than before
  the S3 work.
- Tests: the S3 client conformance matrix, `tests/S3ConformanceMatrix.sh` (`.bat`). One command starts a Memory node,
  a Durable node, and a Warden in front of a node from the build, replays the recorded Amazon S3 reference probes
  against each node as a gate (offline; no AWS access), builds a 3 GiB object and 1,005 buckets, and runs the AWS CLI,
  the MinIO client, rclone, s3cmd, boto3, and the AWS SDK for JavaScript v3 against each, with one summary (also JSON). Every client script now covers user metadata, conditional `GET` and `PUT`, checksums,
  `DeleteObject` of a missing key, listing more than 1,000 buckets, and a 3 GiB download where the client can express
  it; `MinioClientTest` gains the Warden mode (`--other-access-key`). See `docs/S3_API.md`, Client conformance. Known: mc through Warden needs
  `us-east-1` in `dataPlane.s3Protocol.regions` (mc always signs some requests for `us-east-1`). The matrix row
  `newman-warden` (asked for by name, not part of `all`) runs the Postman Warden collection with
  `tests/newman.sh --warden` against the Warden stack it starts (with every surface enabled).
- Tests: `docker/smoke/durability.py` kills a node, PostgreSQL, and then everything (`SIGKILL`) under write load on
  its own two-node stack, and checks that every acknowledged write is served by both nodes, that the counters match,
  that no client stays stuck, and that a database rebuilt from the extent files alone holds the same values.
- `EVAL_SUPPORT_PLAN.md` (now `archive/EVAL_SUPPORT_PLAN.md`): what Lua scripting (`EVAL`, `EVALSHA`, functions) would take, end to end. Nothing is built.
- Postman: the S3 behavior of this release in both collections, each request with test scripts. The node
  collection's S3 folder (now 142 requests) adds user metadata and content headers, `response-*` overrides,
  conditional writes, `Content-MD5` and flexible checksums, a two-part upload read back by part, `ListBuckets` paging
  with a continuation token, the ACL and ownership probes, refused headers, presigned URLs and a signed POST upload
  (Signature Version 4 in pre-request scripts), virtual-hosted addressing, and CORS. A first request reads the node's
  S3 settings, so the run is green with `S3.AllowAnonymous` true or false, and the virtual-hosted and CORS requests
  skip themselves on a node without `S3.BaseDomains` or `S3.CorsOrigins`. The Warden collection gains the
  `dataPlane.s3Protocol` settings requests and an "S3 through Warden" folder (83 requests) signed with a tenant
  credential it creates: the same flows, a two-part upload with CRC32 part checksums, `postObjectEnabled`, a `Viewer`
  credential refused a write, a second tenant that cannot see the bucket and owns its own of the same name, and the
  S3 audit filters (`protocol`, `requestType`, `statusCode`). `tests/newman.sh` and `.bat` take `--warden URL` to run
  the Warden collection too. See `postman/README.md`.

### Changed

#### PepperX server

- **S3: `DeleteObject` of a missing key is `204`.** `DeleteObject` of a key that does not exist (never written,
  already deleted, or expired) now answers `204 No Content`, as Amazon S3 does, instead of `404 NoSuchKey`, directly
  and through Warden. A retried or repeated delete therefore succeeds, and `aws s3 rm`, `s3cmd del`, and the SDKs no
  longer report an error for it. A client that relied on the `404` to learn whether the key existed sees `204`; use
  `HeadObject` first if you need to know. A missing bucket is still `404 NoSuchBucket`. Nothing is published to
  keyspace notifications for a key that was not there, and analytics record the request as a success. In a versioned
  bucket the delete adds a delete marker, as before.
- **S3: headers asking for guarantees PepperX does not give are refused.** Request headers that ask for something
  PepperX does not provide are now refused instead of ignored, so a client is never told its data is encrypted,
  locked, or tiered when it is not. Requests that used to succeed now fail, on purpose: KMS and customer-provided-key
  (SSE-C) encryption, object lock and legal hold, a website redirect, and `CreateBucket` with object lock enabled get
  `501 NotImplemented`; a storage class other than `STANDARD` gets `400 InvalidStorageClass`; and an
  `x-amz-expected-bucket-owner` (or `x-amz-source-expected-bucket-owner`) other than the owner ID gets `403
  AccessDenied`. The owner ID is `pepperx` on a node and the tenant GUID through Warden, which applies the same
  refusals before forwarding and audits them. `x-amz-server-side-encryption: AES256` is refused unless the new
  `S3.AttestEncryptionAtRest` setting (default `false`, `PEPPERX_S3_ATTEST_ENCRYPTION_AT_REST`) says the volume is
  encrypted; then it is accepted and object writes and reads report `AES256`. See "Headers PepperX refuses" in
  `docs/S3_API.md`.
- **S3: checksum mismatches are refused, and uploads get CRC64NVME by default.** A `PutObject` whose
  `x-amz-checksum-*` header or trailer does not match its body, which used to be stored, is now refused with `400
  BadDigest`, and a malformed or conflicting checksum request with `400 InvalidRequest`. A `PutObject` and a
  `CopyObject` now store and return a CRC64NVME checksum by default, which adds a CRC pass over each upload;
  `S3.DefaultChecksumAlgorithm: None` turns it off.
- **REST, WebSockets, and MCP: string writes get CRC64NVME by default.** A string write (raw `PUT`, JSON `POST`,
  `ObjectWrite`, `pepperx_object_write`) now computes and stores a full-object CRC64NVME checksum, as an S3
  `PutObject` does, so every object has one whatever protocol wrote it and S3 `GetObject` with `x-amz-checksum-mode`
  returns it. It adds a CRC pass over each write. The same `S3.DefaultChecksumAlgorithm` setting governs it (`None`
  turns it off on every protocol). Structured values store none, as on S3. RESP and the command interface are
  unchanged.
- **S3: ACL writes other than the defaults are refused.** `x-amz-acl` and `x-amz-grant-*` on `PutObject`,
  `CopyObject`, `CreateMultipartUpload`, and `CreateBucket`, and `PutBucketAcl` and `PutObjectAcl`, are accepted only
  when they say what every bucket already is (`private`, `bucket-owner-full-control`, or an owner-only policy) and
  change nothing. Anything else, `public-read` included, is now `400 AccessControlListNotSupported` and stores
  nothing; it used to be accepted and ignored on the object writes and `501 NotImplemented` on the ACL operations.
  Drop the ACL from the client, or set it to `private`.
- S3: three answers now match what real Amazon S3 returned to the same requests (S01.4, checked against a real bucket;
  `tests/s3-reference/` repeats the check on demand). `DeleteObject` with a well-formed `versionId` the key does not
  have (another key's version, a missing key, or `null` when nothing is stored as `null`) answers `204` with the
  version ID echoed instead of `404 NoSuchVersion`, and removes nothing. A malformed `versionId` (neither `null` nor a
  PepperX version ID) on `GetObject`, `HeadObject`, `DeleteObject`, the object tagging operations, or an object ACL
  is `400 InvalidArgument` "Invalid version id specified" instead of `404 NoSuchVersion`. The `Location` of
  `CompleteMultipartUpload` is an absolute URL (`http://host/bucket/key` path-style, `http://bucket.host/key`
  virtual-hosted, the key percent-encoded) instead of a path; through Warden it names the scheme and host the client
  addressed.
- S3: more answers now match what real Amazon S3 returned to the same requests (S01.4, probes `PRE-*`, `CHK-7`,
  `CHK-8`, `MPC-*`, and `POST-*` in `tests/s3-reference/`), on the node and through Warden. Presigned URLs: a
  credential scope naming another service or a date other than `X-Amz-Date`'s is `400
  AuthorizationQueryParametersError` with Amazon S3's message (it was `403 SignatureDoesNotMatch` on the node),
  `X-Amz-Expires=0` is `403 AccessDenied` "Request has expired" (it was `400`), an `Authorization` header with presign
  parameters of either version is `400 InvalidArgument` "Only one auth mechanism allowed; ..." (it was
  `400 InvalidRequest`), and an expired Signature Version 2 URL says "Request has expired". Checksums: an
  `aws-chunked` body without the trailer `x-amz-trailer` names is `400 MalformedTrailerError` (it was
  `400 InvalidRequest`) and stores nothing; on `CompleteMultipartUpload` a wrong whole-object checksum names the
  algorithm in lower case, as Amazon S3 does, an upload created without an algorithm refuses any listed part checksum
  with `400 InvalidPart` (it ignored them), and a `partNumber` read of a `FULL_OBJECT` object returns no part checksum
  and no type (only `COMPOSITE` parts report theirs). Browser POST uploads: the policy is evaluated after `${filename}`
  is replaced (it was before), a form without `Content-Type` stores `binary/octet-stream` (it was
  `application/octet-stream`), a malformed `x-amz-credential` or one naming another service is `400 InvalidArgument`
  with Amazon S3's message, Warden accepts an `x-amz-date` on another day than the scope date, an object condition
  with other than one property and an unknown operator are `400 InvalidPolicyDocument` with Amazon S3's messages,
  and Warden's `EntityTooLarge` and `EntityTooSmall` carry `ProposedSize` and `MaxSizeAllowed` or `MinSizeAllowed`.
  No configuration changes.
- Analytics and telemetry: an S3 `GetObject` or `HeadObject` with `partNumber` is now recorded as `ObjectReadPart` or
  `ObjectExistsPart` (analytics operation, `pepperx.s3.operations`, and the `s3 <Operation>` span name) instead of
  `ObjectRead` or `ObjectExists`, so part reads can be told from whole-object reads. A dashboard or alert that
  filters on `ObjectRead` to count every read should add `ObjectReadPart`. An S3 request refused before its operation
  runs is recorded under the operation's name (`CreateMultipartUpload`, `UploadPart`, `ObjectWriteTagging`,
  `PostObject`) instead of S3Server's request type (`ObjectCreateMultipartUpload`, `ObjectUploadPart`,
  `ObjectWriteTags`, `ObjectPost`), so it lands in the same analytics series as the accepted requests.
- Dependencies: S3Server 8.1.2 to 8.6.0 on the node, and Watson 8.0.0 to 8.0.4 on the node and 8.0.1 to 8.0.4 on
  Warden (an HTTP/2 request cancellation could drop the whole connection, and `RequestAborted` was raised twice).
  8.3.0 and 8.3.1 on nuget.org are unlisted bad packages. The node now relies on S3Server for what it used to work
  around: disposing a `GetObject` stream however the send ends, removing the HTTP framing of a
  `Transfer-Encoding: chunked` body, verifying `STREAMING-UNSIGNED-PAYLOAD-TRAILER` uploads and presigned URLs of
  both signature versions, conditional writes and deletes, virtual-hosted bucket names, `partNumber` reads, the ACL,
  ownership, lifecycle, and versioning bodies, and a POST upload's `content-length-range` as the file streams.
  S3Server's own log lines go to the node's log (a 5xx other than `501` and `503`, with its exception, as a warning;
  the rest at debug). Answers that change, each to Amazon S3's, on the node and through Warden: a bucket subresource
  named on an object URL is the bucket request (`GET /{bucket}/{key}?versioning` is `GetBucketVersioning`, where it
  was `501 NotImplemented`); a `POST /{bucket}` without a subresource is a browser form upload for a
  `multipart/form-data` body and `412 PreconditionFailed` for any other body (both were `400 InvalidRequest`);
  `PutBucketAcl` or `PutObjectAcl` with neither an ACL header nor a body is `400 MissingSecurityHeader`, and with both
  `x-amz-acl` and an `x-amz-grant-*` header `400 InvalidRequest`; `PutBucketLifecycleConfiguration` refuses a rule
  with both or neither of `Filter` and `Prefix` with `400 MalformedXML`, a repeated rule `ID` with
  `400 InvalidArgument`, and its response carries `x-amz-transition-default-minimum-object-size`; an expired
  presigned URL's `AccessDenied` carries `Expires` and `ServerTime`; a POST upload's `EntityTooLarge` carries
  `ProposedSize` and `MaxSizeAllowed` and its `EntityTooSmall` `ProposedSize` and `MinSizeAllowed`;
  `PutBucketVersioning` without `Status` is `IllegalVersioningConfigurationException` even when it also asks for MFA
  delete (was `501`), and a `Status` with surrounding whitespace is `MalformedXML`. In `ListParts` the checksum
  elements of a `Part` come before `ETag` (element order is not significant in S3 XML). Plain
  `Transfer-Encoding: chunked` uploads, which Amazon S3 refuses with `501`, are still accepted. Where S3Server words
  an error differently from Amazon S3, the node keeps Amazon S3's words. No configuration changes.
- S3 performance: the CRC64NVME and CRC32C checksums now use System.IO.Hashing 11's CRC parameter sets, which
  fold the data with carry-less multiplication (PMULL on ARM64, PCLMULQDQ on x64). On the S27 benchmark host
  CRC64NVME runs at about 30 GB/s instead of 2 GB/s, and CRC32C about three times faster than before. Every value is
  the same as before (checked against the old implementation and the AWS SDK).
- S3 and REST performance: a Durable node computes an upload's MD5 on a second thread while it computes the SHA-256,
  writes the bytes, and reads the next ones, instead of one after the other on the same thread. MD5 was the slowest
  step of every upload (and of every multipart part and completion). The stored digests are unchanged.
- S3 performance: the `aws-chunked` decoder (signed and unsigned streaming uploads, on the node and in Warden) reads
  each chunk header from a small read-ahead buffer instead of one byte per read of the request body, reads chunk data
  straight into the caller's buffer, and builds each chunk's string to sign without intermediate strings. It may now
  read up to 512 bytes of a body beyond the point where it refuses it.
- S3 performance: a conditional write (`If-Match`, `If-None-Match: *`) on a Durable node makes fewer PostgreSQL
  round trips. The condition reads the current row without its labels, tags, metadata, and parts (four round trips
  fewer when the key exists), the write reuses the container the condition read, and the key lock, the check under
  the lock, and the container's versioning state go to the database in one batch (one round trip fewer for every
  overwrite, conditional or not). The guarantees are unchanged: the condition is still checked under the key lock in
  the commit's transaction.
- **The RESP listener is RedisRespServer 0.6.1 again.** PepperX's own connection listener, connection type and request
  reader (about 660 lines) are gone; the RESP port uses the package's listener, its batch-end event for one flush per
  pipelined batch, and its request view, keeping each argument with `TakeArgument` (a bulk of 16 KiB or more is kept
  without a copy). Commands, replies and PROXY protocol v2 are unchanged. The port now frames input as Redis does in a
  few edge cases: a bulk or array length line may be up to 64 KiB (was 64 bytes), lengths with leading zeros are
  refused, and a connection that sends `POST` or `Host:` is closed without a reply after earlier pipelined replies go
  out. Measured A/B with 0.4.0 on the S1 benchmark (4 cores, Docker): faster on most point and pipelined workloads
  (+8% to +36%, lower p99), within noise on the rest, about 4% to 12% lower on `topk-add`; allocation per command
  unchanged. 0.5 and 0.6 change the package's reply writer and value decoding, which PepperX does not use. Warden's
  RESP proxy keeps PepperX.Core's own parser.
- **The RESP request parser and reply reader live in PepperX.Core** (`PepperX.Core.Resp`: `RespRequestParser`,
  `RespParseStatusEnum`, `RespReplyReader`), so a library such as Warden can parse pipelined client commands and
  RESP2 and RESP3 replies without PepperX.Server. The reply reader gained `TryMeasure` and `TryRead` (incremental),
  reads RESP3 bulk errors, and drops RESP3 attributes. No behavior change for PepperX.
- **Performance.** Measured with Docker on a development machine (4 cores per server, against Redis 8.12.1; not the
  reference environment):
  - Large values: the RESP reader receives each bulk string straight into its final array, and Memory mode stores a
    string as the array it arrived in. Objects below 1.0625 MiB (1,114,112 bytes; the .NET default is 85,000) stay
    off the large-object heap (`PepperX.Server.csproj`, override with `DOTNET_GCLOHThreshold`). `value-size-1m` went
    from 0.56x of Redis (p99 38 ms) to 1.92x (p99 14 ms), for about 0.8 GB more working set under that load.
  - Shared read locks: Memory-mode lock stripes are reader-writer locks, and read-only commands hold them shared, so
    reads of one hot key use every core (`get-hot-key` 1.32x). Keys that need lazy expiry are still read
    exclusively.
  - Hot-key writes: the holder of a contended Memory-mode stripe runs the `INCR`, `INCRBY`, `DECR`, and `DECRBY`
    calls queued behind it before releasing it (at most 32), instead of handing the lock over once per write.
    Keyspace hit and miss counters and the analytics per-container and per-client counters are striped per
    processor, and a read stores an entry's LRU clock only when it changed. Replies and counts are unchanged.
  - Full-text search: postings are sorted arrays, a one-term query is scored from its postings, and without
    `SORTBY` only the top `LIMIT` hits are kept. `ft-search-text` went from 0.24x to 1.46x (2.31x at 1M documents).
  - Aggregation: `FT.AGGREGATE` loads only the fields its pipeline references and allocates less per row.
    `ft-aggregate` went from 0.68x (p99 138 ms) to 2.12x (p99 15 ms).
  - Hybrid search: the pre-filter is tested inside the KNN scan, and numeric ranges are counted from a sorted
    snapshot. `ft-search-hybrid` went from 0.55x to 2.33x. Results are unchanged.
  - Search memory: compact per-document index entries, hash values indexed without copies, and no empty labels,
    tags, or field-expiry maps per key. The 1M-document search dataset, which ran out of memory under a 6 GiB limit,
    now peaks at 3.84 GB RSS (6.96 GB before).
- `x-pepperx-post-policy-verified` is honored only with `S3.BehindWarden` true, as well as from an
  `S3.TrustedProxies` peer. Listing a load balancer there for client addresses no longer lets it vouch for a policy.
- A key over `Storage.MaxKeyBytes` is `400 KeyTooLongError` and more tags than `Storage.MaxTags` `400 InvalidTag` on S3,
  as on Amazon S3. REST still answers `413`.
- `Rest.Ssl` and `S3.Ssl` true are refused with an error that names the setting and says where to terminate TLS.
- The plain Docker stack's Switchboard passes the client's `Host` to the S3 nodes (`PreserveHost`), so signed requests
  work through it once `S3.AllowAnonymous` is false.

- **Durable mode writes much faster** under concurrent load, with the same guarantee: a write is acknowledged only
  when its file, the file's directory entry, and its PostgreSQL transaction are on disk. On one machine with
  PostgreSQL on the same CPUs, one node goes from 368 to about 3,150 new-key `SET`s a second and from 270 to about
  7,500 `HSET`s (64 connections).
  - Commands waiting for the same key share one transaction, each with its own reply and its own error.
  - A container's counters are kept in 64 rows rather than one, so writers of one container no longer take turns.
  - Extent files are flushed in parallel, and alongside the SQL of the same write.
  - A string's write-intent row becomes its live row, where it was deleted and inserted again, and replaced or
    deleted extents are reclaimed in batches.
  - `BF.ADD` and `BF.EXISTS` read only the pages of the filter they need.

#### PepperX.Warden

- **Switchboard 7.6.1** at the edge, in the plain stack, and inside Warden (from 7.2.2 and 7.3.1). A large upload that
  Warden refuses early now gets Warden's answer (`404`, `413`) through the edge, where it was `502` with "no origin
  servers available". Watson 8.1.0 comes with it.
- Warden: `SwitchboardApplicationProxy` 7.3.1 (from 7.2.2), for its streaming request body filter. Warden's chunk
  signature filter reserves its buffer when an upload starts, so an upload over `DataPlane.HookBufferBudgetBytes` is
  refused with `503 SlowDown` before any byte is forwarded. Through Warden, a signed streaming upload whose chunk or
  trailer signatures do not verify is now refused with `403 SignatureDoesNotMatch`; before, only the seed signature
  was checked and it was stored.
- Warden: an S3 CORS preflight is now decided by the same rules as a node's `S3.CorsOrigins`. An allowed preflight is
  answered `200`, as Amazon S3 answers, instead of `204`. A preflight that names a header S3 does not take (anything
  other than `Authorization`, `Range`, `Cache-Control`, `Expires`, `Accept`, `Accept-Language`, `X-Requested-With`,
  and `Content-*`, `x-amz-*`, `If-*`, or `amz-sdk-*` names), a header name that is not an HTTP token, or a method
  other than `GET`, `PUT`, `POST`, `DELETE`, or `HEAD` is now `403 AccessForbidden` with Amazon S3's message.
  Before, Warden echoed any requested headers and allowed `OPTIONS`. The REST, MCP, and management preflights are
  unchanged (`204`).
- Warden: changes to `dataPlane.s3Protocol` made through `PUT /v1.0/settings` (base domains, regions, buffer limits,
  POST uploads) now take effect at once. Before, the answer listed them in `appliedLive` but the S3 data plane kept
  the old values until a restart.
- Warden: a `ListBuckets` continuation token that Warden did not issue to the caller's tenant is now audited as a
  refused request, as other cross-tenant attempts are. The answer is unchanged (`400 InvalidArgument`).
- Warden: an S3 request to `{bucket}.{s3BaseDomain}` of a tenant is now served as a virtual-hosted request instead of
  being refused with `400 InvalidRequest`. Such a host, like the base domain itself, pins the request to that tenant:
  another tenant's credential there is a tenant conflict (`400 InvalidRequest`, audited as `TenantConflict`).
- Warden documentation: `docs/WARDEN.md` (Accounting) and `docs/WARDEN_REST_API.md` (Audit) now state that successful
  object reads and writes are not audited on any protocol, by design, so audit volume does not grow with traffic: an
  S3 `PutObject`, `CopyObject`, `DeleteObject` or `DeleteObjects`, `CompleteMultipartUpload`, or POST upload that
  succeeds writes no audit record, exactly like a successful REST, WebSocket, RESP, or MCP write. Such requests are in
  request history and the metrics. Denials (`AuthorizationDenied`), container lifecycle, and permanent version deletes
  (`ObjectVersionDeleted`) are audited. No behavior changed.

These changed during development, before any release; they matter to anyone who ran a development build.

- **Default credentials and tenant ID.** The bootstrap administrator is `admin@pepperx` with password `password`
  (was `admin@pepperx.warden` with a generated password), and the system tenant's ID is `default` (was
  `ten_default`). A database that already has the `ten_default` tenant keeps it, and no second system tenant is
  created beside it; its administrator is unchanged.
- **Error bodies and casing.** Every 401 carries `NotAuthorized` (replacing `AuthorizationDenied` and
  `AuthenticationFailed`). Every JSON enum is camelCase, including effective-permission summaries, `principalType`
  and `scheme` on token answers, and audit `resourceType`; metric labels are unchanged. Permissions read
  `resourceType:operationType` (for example `tenant:admin`) in denial details, audit `requiredPermission`, RESP
  `NOPERM` text, and the OpenAPI extension.
- **Unknown routes and unsupported operations.** On the REST data port, an authenticated request whose method and
  path match no PepperX route is `404 NotFound` (was `403 AuthorizationDenied`), audited and never forwarded. On the
  S3 port, an operation PepperX does not implement (bucket policies, lifecycle rules outside the supported subset,
  an unknown method) is `501 NotImplemented` (was `403`). 404 refusals that hide another tenant's
  container, bucket, or backup are audited as `AuthorizationDenied` with result `NotFound`.
- **Analytics for a tenant with no containers** answers the node's empty result (`200`) to a caller with
  tenant-level `Analytics` read, through a container filter that matches nothing (never an unscoped query). `403`
  is left for a caller without the permission and for naming only containers the caller cannot read. The empty
  `default` tenant no longer fills Home's "Recent denials" with the dashboard's own analytics requests.
- **Deactivating a tenant closes its open data-plane sessions** on RESP, MCP over TCP, and WebSocket, as the tenant
  nuke does.
- **Inspection limits.** The REST and MCP body and reply limits and the WebSocket message limit go up to 128 MiB,
  PepperX's largest message; the WebSocket default is 128 MiB (was 64 MiB). `DataPlane.HookBufferBudgetBytes`
  (default 1 GiB) bounds the memory held for inspection across surfaces: a body refused for the budget is `503` with
  `Retry-After: 1` on REST and MCP, and a WebSocket closes with 1013.
- **`Backend.HealthCheckIntervalMs`** accepts 250 to 60000 (Switchboard 7.2's minimum).
- **Switchboard 7.2.2** (from 7.1.0): shared MCP session affinity, per-event rewriting of streamed MCP replies, keyed
  transform registries, one drain deadline, and `CopyObject` with `MetadataDirective` `REPLACE` keeping its new
  `Content-Type`.

#### Dashboards and SDKs

- **The Request activity chart is as tall as the Analytics charts** (400 px) on Warden's Activity > Request history
  page and the Analytics request history tab, at any window width; it used to scale with the width (about 240 px on a
  1440 px window). Home's activity chart is a steady 220 px.
- **A Discord link (icon only) in the top bar** of both dashboards, to the right of the GitHub link; the standard
  dashboard gets the GitHub link too. Warden reads the address from `discordUrl` in its runtime config.
- **Analytics charts the node cannot narrow to containers** (RESP command families, the "by API" tables, the size
  histograms, the status code, error kind, and client tables, and the "hide 404" toggle) say "Not kept per
  container" without asking the node when a container filter or a Warden tenant is in effect, and every other chart
  on the tab loads. A `403` on an analytics chart shows "Not available for your role" instead of an error banner, and
  so does a refused request history on the Warden dashboard's Home. Both dashboards.
- **Native controls follow the theme** (checkboxes and other native controls are dark in the dark theme). Both
  dashboards.
- **SDK error mapping.** The C#, JavaScript, and Python SDKs keep PepperX's error codes, map Warden's through one
  table (`AuthorizationDenied` and `AuthorizationFailed` are `NotAuthorized` at 401 and `Forbidden` otherwise), and
  fall back to the HTTP status for a missing or unknown code, where a Warden refusal used to read as
  `InternalError`.
- **API Explorer layout** (both dashboards): the operation dropdown spans the page at the top, the request card is
  beneath it, and the response card beneath that. The response has two tabs, Headers and Body, each with the copy
  control. In the PepperX explorer the credential moved into the request card and the Metadata tab went (status,
  time, and size are in the response card's header); Warden's explorer replaced its side list of operations with the
  same dropdown, grouped by tag.
- **One copy control for every ID** (both dashboards): an icon-only button that turns into a green check after a
  copy, beside IDs in tables, detail panels, drawers, headers, and dialogs, with the ID in a monospaced font. New on
  the PepperX pages: multipart upload IDs, node IDs in Analytics, and stream entry IDs. New on the Warden pages:
  every ID column (credential owner, tenant, container, role, permission, resource, user, credential, principal),
  ID fields in the record viewer, the request inspector's user and tenant, Proxy node, replica, and lease IDs, the
  Server page's principal and tenant, a failure's request ID, and the topbar principal. Copy buttons with a text
  label beside them lost the label.
- Node dashboard: the development analytics mock data (used by the dashboard's tests and its dev-only mock mode) now
  includes the S3 operations `ObjectReadPart` and `ObjectExistsPart` and the operation names refused requests are
  recorded under (`CreateMultipartUpload`, `ObjectWriteTagging`). The production dashboard is unchanged.

#### Docker

- **PostgreSQL allows 600 connections** in `compose.yaml` and `compose.warden.yaml` (was the default 100, which the
  nodes' and Switchboard's pools could exhaust under load, answering `500`). Each file explains the sizing.
- **`compose.yaml`'s RESP and MCP over TCP origins allow 10000 connections per node** (`MaxParallelRequests`);
  Switchboard's default of 10 refused the 21st RESP client of a two-node stack.
- **`update.sh` and `update.bat` say how to update a local build.** When the pull fails, they list the stack's
  images that are local builds and say to rebuild them and run `docker compose up -d`; with `--warden` they pull
  before stopping anything.

### Fixed

#### PepperX server

The first ten entries came with the images of 2026-12-18; earlier 0.3.0 images are affected.

- **Durable mode: the last change of a list, hash, set, sorted set, or stream could miss its file on disk for good.** That happened when
  the change began before the previous snapshot of the value was recorded, for example after waiting for a lock. The database was right,
  but rebuilding it from the files lost that change. Every change is seen now, and migration 17 repairs the values that missed one.
- **Durable mode: a crash of PostgreSQL in the middle of writes could leave files that were never committed**, and a rebuild from files
  took them for values. The node now removes them as soon as PostgreSQL answers again. When the node goes down together with PostgreSQL,
  such files can still remain.
- **Strings that were restored from a backup were missing after `rehydrate --mode Rebuild`.** Strings that were restored with earlier
  images become safe when they are restored again. Restoring strings into another container now copies their files, so it takes more
  time and disk space.
- In a versioned container, a rebuild from files could make a newer version current instead of the restored one.
- A rebuild from files no longer restores deleted hashes, lists, and other structured values that only a backup keeps.
- Durable mode: `FLUSHDB` and `FLUSHALL` kept a row in memory for each key, and removed all files before the reply. They now need no
  memory per key and reply once the keys are deleted: after 10 to 20 seconds per million keys, up to twice that on a busy machine.
  Files are then removed in the background, which takes about four minutes per million keys or longer, without reading all deleted rows
  again for every batch. Containers with versions still go key by key, 700 to 1,000 keys a second. `docs/OPERATIONS.md` explains why some
  commands can be slower for a few seconds after a large flush, and what a rebuild from files does in that time.
- Durable mode: the events of a transaction now come in the order of its commands.
- Durable mode: when a PostgreSQL connection failed to close after a commit, the client got an error for a write that was stored, its
  events were lost, and commands such as `INCR` could run twice.
- Durable search: a write that began before `FT.CREATE` and committed after it is now found on every node. Before, it could stay at its
  old value in search until written again. `FT.CREATE` no longer waits for transactions of other containers or databases, and reads
  only the keys its prefixes cover. Each change is applied once, so `FT.INFO` `max_doc_id` is the same on every node and no longer
  grows by itself. `hash_indexing_failures` counts the documents that fail now. A field that expires during a search no longer removes
  the whole document.
- Durable: `FT.CREATE` after `FLUSHDB` or `FLUSHALL` in one `MULTI` no longer waits for itself until it times out.
- Durable: `RENAME`, `RENAMENX`, and `MOVE` onto a key that has expired but was not removed yet no longer fail with `23505`.
- Memory mode: an index whose `FT.CREATE` ran inside `MULTI` before any other search command now follows later writes and flushes.
- Durable search: `SKIPINITIALSCAN` indexes keep their keys when the database is dumped and restored into another PostgreSQL cluster.
- Durable search: `FLUSHDB` writes no search changes for a container without an index. The `HDEL` that empties a hash and `HPERSIST`
  take no `max_doc_id`, as in Redis. `SKIPINITIALSCAN` is honoured on every node and after a restart: such an index holds only keys
  written after it was created, also after `EXPIRE`, `PERSIST`, or `HPERSIST` of older keys. `FT.ALIASADD`, `FT.ALIASUPDATE`, and `FT.ALIASDEL` can no longer be lost when the index list is
  loaded at the same time.

- **A node could stop answering when one object was read and overwritten many times at once**, over REST, S3, WebSocket, or MCP. The
  clean-up after each overwrite blocked a thread until the reads in progress ended, and those reads needed a thread to end. Memory mode
  is affected, and Durable mode with `Cluster.DeleteCoordinationMode` `Local`; earlier releases have the fault too.
- **PepperX.Warden refused requests with `429` when more than 30 were under way to one node**, whoever sent them. Requests beyond
  `MaxParallelRequests` now wait, and only beyond four times that number (at least 1,024) are they refused.
- **A Durable node could crash as traffic arrived.** The PostgreSQL driver tried Kerberos (GSS) encryption on every new
  connection, and on the Alpine images the Kerberos library ended the process (`SIGSEGV`, exit code 139, nothing in the
  log) when several connections opened at once, most often in the first burst of requests after a start. GSS encryption
  is now off for PepperX and for Warden. Passwords and TLS to PostgreSQL work as before.
- **Durable writes survive power loss as documented.** The directory of a new extent file is now flushed as well as the
  file; before, a file could be missing after a power loss although its write was acknowledged.
- **A client that disconnects while its write commits** no longer leaves the write half done: the commit always runs to
  the end, and a write that fails before it takes back its intent row and file.
- **REST, S3, WebSocket, and MCP writes take the same per-key lock as RESP commands**, on every node, so a command that
  reads and changes a key cannot lose a write that arrives through another protocol.
- **Transient PostgreSQL errors** (a deadlock, a serialization failure, a lost connection before the commit) are
  retried instead of reaching the client. `MULTI`/`EXEC` on one hot key under load returned errors; it no longer does.
- **Rebuilding the database from extent files** restores the newest value of a key when an older file is still there,
  and does not bring back a deleted key.
- **Warden metrics.** `warden_request_duration_seconds` used the SDK's default bucket boundaries, which are meant for
  milliseconds, so every stage landed in the 0 to 5 bucket and Grafana's stage latency p95 always read about 4.75 s. It
  now advises second-scale buckets from 0.1 ms to 300 s.
- **Analytics container filters.** A `containers` list that matches no existing container answered `400`; it now
  answers empty. The single `container` filter grouped by status code, client, or error kind answered counts from
  the whole node; it is now a `400`.
- **Tag queries with escaped punctuation.** `FT.SEARCH idx "@category:{cold\-chain}"` found nothing, because the
  tag looked up kept the backslash (`cold\-chain`): PepperX only lower-cased a tag query's values, where Redis also
  removes the escapes. Tag values are now unescaped and case-folded (unless `CASESENSITIVE`) as Redis does, so
  escaped hyphens, spaces, and other punctuation match in every dialect, in exact, prefix, suffix, and wildcard
  tag matches and in `PARAMS` values, and `FT.EXPLAIN` prints them as Redis does. Indexing was already right: tags
  are split only on the separator.
- **The server image installs `krb5-libs`**, so a Durable node no longer logs "Cannot load library
  libgssapi_krb5.so.2" at its first PostgreSQL connection.
- **S3 subresources PepperX does not implement answer `501 NotImplemented` on a node.** The node ran the plain
  operation for the subresources its S3 library does not know: `DELETE /{bucket}?cors` (or `?lifecycle`, `?policy`)
  deleted an empty bucket, `PUT /{bucket}?cors` created one, an object `DELETE ?retention` deleted the object, and
  `versionId` was ignored. One allowlist per method and level, `PepperX.Core.S3.S3Operations`, now decides for both
  the node and Warden, and nothing runs for a refused request. `versionId` is honored (see object versioning under
  Added).
- **`S3.AllowAnonymous: false` takes effect.** It had no effect: the node never turned on its S3 library's signature
  checks, so unsigned requests and wrong secrets still got `200`. With `false`, an unsigned request now gets
  `403 AccessDenied`, an access key other than `S3.StaticAccessKey` `403 AccessDenied`, and a signature made with
  another secret `403 SignatureDoesNotMatch`; a node refuses to start with `false` and an empty static key or
  secret. Presigned URLs, POST uploads, and chunk signatures are verified too (Added). The default stays `true`,
  which verifies nothing, as before. See `docs/S3_API.md`, "S3.AllowAnonymous".
- REST: a `GET` or `HEAD` of an object sent a user metadata value or content header that is not US-ASCII with `?` in
  place of each such character. It is now sent RFC 2047 encoded (`=?UTF-8?B?...?=`), as the S3 API and Amazon S3 send
  it; printable ASCII values are unchanged. A raw `PUT` now accepts an RFC 2047 encoded `x-pepperx-user-<name>` value
  (as the AWS SDKs encode one) and stores it decoded, so the metadata route, WebSockets, MCP, and S3 return the text;
  a value that is not wholly well-formed encoded words is stored as sent. The C#, JavaScript, and Python SDKs decode
  such values on REST reads, so their read results carry non-ASCII user metadata exactly. See `docs/REST_API.md`.
- S3: `ListBuckets` returned at most 1,000 buckets and ignored `max-buckets`, `continuation-token`, and `prefix`. It
  now returns every bucket in name order. `max-buckets` (1 to 10,000) pages the list with an opaque `ContinuationToken`,
  `prefix` filters and is echoed, and `bucket-region` filters by region, as in Amazon S3, so AWS SDK and AWS CLI
  paginators reach every bucket. With any of these parameters every bucket carries `BucketRegion` (`S3.Region`; through
  Warden, the first `DataPlane.S3Protocol.Regions` entry); without them it is left out, as Amazon S3 does. A request
  without `max-buckets` returns the whole list in one response. A bad `max-buckets`, or a token that was not issued
  (through Warden, one issued to another tenant), is `400 InvalidArgument`. A `bucket-region` other than the node's
  region (through Warden, other than a configured region) is `400 InvalidArgument`: "Requests with bucket-region
  specified must be made to the corresponding regional endpoint" for an AWS-style region name, and "Argument value
  <value> is not a valid AWS Region" for anything else. Behavior was checked against real Amazon S3. Through Warden a
  page holds only buckets the caller may read. On PostgreSQL, containers listed by name now sort in byte order (as in
  Memory mode) whatever the database collation. See `docs/S3_API.md`.
- Durable mode on a case-insensitive filesystem (macOS and Windows by default): two objects written in the same
  millisecond could share one extent file, so one object's bytes were replaced by the other's, or deleted when the
  other write was abandoned (for example a conditional write that lost its race). A later read answered `500` (missing
  extent file) or returned the wrong body. The cause: an extent ID names its file, and when several IDs were made in
  the same millisecond, each new one was the last one's base-62 successor. A run of about 30 such IDs reached one that
  differed from an earlier one only in letter case (`...F` and then `...f`). Successor IDs now step each character
  within its case class, so one node's extent IDs are unique ignoring case. Linux filesystems, which are
  case-sensitive, were not affected. Files that already collided cannot be recovered.
- Memory mode: an S3 or REST read (`GetObject`, `HeadObject`, `GET /object`) of a key being overwritten at the same
  moment could answer `404`, because a replace removes the old value before adding the new one and the read looked
  without the key's lock. A read that finds no value now looks again under the key's lock, so an overwritten key
  never reads as missing. This also kept an `If-Match` compare-and-swap from seeing the key as missing.
- S3: `GetObject` reported the time of the request as `Last-Modified` instead of the time the object was written
  (`HeadObject` and `ListObjects` were right). It now reports the write time, of the version read.
- A tag or metadata update (S3 `PutObjectTagging` and `DeleteObjectTagging`, REST metadata updates) moved the object's
  `Last-Modified` and `CreatedUtc` to the time of the update. The bytes are not written again, so both now keep the
  time of the last write, as a tag change does in Amazon S3.
- S3: uploads in every mode current AWS SDKs and the AWS CLI use at their default settings are accepted and stored
  byte for byte, with `S3.AllowAnonymous` true and false and through Warden (`docs/S3_API.md`, Upload modes). With
  `S3.AllowAnonymous` false, a `STREAMING-UNSIGNED-PAYLOAD-TRAILER` upload (what `aws s3 cp` sends by default, and
  every SDK with payload signing off) failed with `403 SignatureDoesNotMatch`; the node now checks its signature
  itself. A streamed body whose decoded length is not its `x-amz-decoded-content-length` is refused with
  `400 IncompleteBody` and nothing is stored; the trailer after the last chunk is read and checked for form; Signature
  Version 4A streaming is refused with `501 NotImplemented` and an unknown `STREAMING-` mode with
  `400 InvalidArgument`.
- S3: a body sent with HTTP `Transfer-Encoding: chunked` and no `Content-Length` (how the AWS SDK for JavaScript v3
  sends a stream `Body`, as `aws-chunked` with a CRC32 trailer inside) was not decoded: the node never answered, and
  the object was stored with the chunk framing as its bytes. The HTTP chunking is now removed before any `aws-chunked`
  decoding, so exactly the payload is stored, and an HTTP chunked body that ends before its last chunk is
  `400 IncompleteBody`. An error on such a request (for example `404 NoSuchBucket`) now reaches the client; the
  connection used to close without a response.
- Durable mode: a noncurrent structured version promoted to current (by deleting the current version) now releases
  the snapshot file it shared with the version it was copied from as soon as its own snapshot is written. The shared
  file was kept until the promoted version was itself removed; it is now reclaimed at once when nothing else (another
  noncurrent version, a restored value, or a backup) still references it.
- S3: `GetObject` buffered the whole object in memory before sending it, so the node's memory grew with every large
  download and an object over about 2 GiB could not be read without `Range` (`500 InternalError`). The body is now
  streamed from storage, whole, as a range, and by `versionId`, in Durable and Memory mode, directly and through
  Warden: a 6 GiB object is read with one `GetObject`, adding a few MiB to the node's working set. The object's read
  lease is held while the body is sent and released when the send ends, also when the client disconnects. An object
  written before PepperX recorded MD5 now reports its SHA-256 as its `GetObject` ETag, as `HeadObject` and
  `ListObjects` already did, instead of hashing the whole object while answering; its MD5 is recorded in the
  background and reported from then on.
- S3: `mc cp --checksum` (the MinIO client) was refused with `400 InvalidArgument`, on a node and through Warden,
  because minio-go ends its `aws-chunked` trailer lines with a bare LF and the decoder required CRLF. Trailer lines
  may now end with either; chunk headers and the line end after each chunk's data still must be CRLF.
  `tests/MinioClientTest.sh` and `.bat` now expect the upload to succeed and its CRC32 to be stored.
- S3: on a node with `S3.AllowAnonymous` false, a `PutObject` over about 2 GiB whose payload hash is signed
  (`x-amz-content-sha256` a hex digest, as boto3 sends a `put_object` over plain HTTP) answered `500 InternalError` and
  logged nothing: S3Server read such a body into one array to verify its hash, and no array holds that much. With
  S3Server 8.5.1 and later the hash is verified as the body streams, so such an upload is stored at any size the node allows; a
  body that does not match its hash is `400 XAmzContentSHA256Mismatch` and stores nothing (the node reads the body to
  its end, and checks it, before it commits). Only a header-signed request that sends no `x-amz-content-sha256` at
  all, which S3Server still reads whole, is refused over 2,147,483,591 bytes, before reading, with
  `400 EntityTooLarge` (`ProposedSize`, `MaxSizeAllowed`). Any exception S3Server answers with `500` is logged with
  its request ID.
- S3: `PutBucketVersioning` with a `Status` other than `Enabled` or `Suspended` (`Unversioned` included) now answers
  `400 MalformedXML`, and one without a `Status` `400 IllegalVersioningConfigurationException` "The Versioning element
  must be specified", as Amazon S3 answers them (confirmed live, probes VER-1 and VER-2); both were
  `IllegalVersioningConfigurationException` with PepperX's own message. The ACL, ownership, and lifecycle answers
  adopted with S3Server 8.3.3 (`MissingSecurityHeader`, canned ACL with grant headers `InvalidRequest`, the `xsi:type`
  grantee, lifecycle `Filter`/`Prefix` and repeated-ID checks, `x-amz-transition-default-minimum-object-size`) were
  confirmed against Amazon S3 and recorded in `tests/s3-reference/aws-observed.json` (15 new probes).
- S3: `GetBucketLocation` of a bucket that does not exist answered `200` with the node's region. It is now
  `404 NoSuchBucket`, as on Amazon S3, on a node and through Warden (where a bucket of another tenant is also
  `NoSuchBucket`).
- `x-amz-*` headers in a presigned URL's query (metadata, tags, ACL, storage class, checksums, copy source) were
  ignored. They now apply, on a node and through Warden.
- A malformed S3 `Authorization` header was `500 InternalError`; it is now Amazon S3's `400` or `403` answer.
- Signature Version 2 requests for a bucket, signed for `/bucket/` and sent to `/bucket` as boto3 does, were
  `403 SignatureDoesNotMatch`.
- Memory mode: `APPEND`, `SETRANGE`, and `SETBIT` on an object dropped its labels, tags, and metadata.
- Memory mode: a whole structured write published `Modified` with `Created` false; it now publishes `Written`, with
  `Created` true for a new key, as Durable mode does.
- `pepperx_versioning_versions_created` and `pepperx_versioning_delete_markers_created` missed versions and markers made
  by RESP commands and expiry.
- Durable nodes starting together on a new or older database could run the same migration at once and fail. They now
  take turns, under a PostgreSQL advisory lock.

#### PepperX.Warden

- **Readiness.** `/v1.0/api/ready` answered `200` between the management API starting and the data plane starting,
  then `503` until Switchboard saw a node. It now goes from `503` to `200` once, and only when Switchboard sees a
  healthy node on every enabled surface.
- **Request history and health probes.** `RequestHistory.CaptureHealthChecks` applied only to the management port,
  so the edge's readiness probes on the REST data port (about 60 a minute) filled request history and the Home
  activity chart. Both ports now skip `/v1.0/api/health` and `/v1.0/api/ready` (any case, query string, or trailing
  slash) unless the setting is true.
- **Average latency counted connection lifetimes.** A RESP or MCP over TCP connection and an accepted WebSocket
  upgrade are each one request history entry whose `durationMs` is how long the connection was open (minutes or
  hours), and the summary averaged them with HTTP requests, so the Home KPI and the activity chart showed a request
  latency of about 24 seconds. The summary's `averageDurationMs` (and each bucket's) now covers requests only, and
  the new `totalConnections` and `buckets[].connectionCount` count the connection entries, which still count toward
  `totalCount` and keep their durations; the C#, JavaScript, and Python SDKs carry both. The Warden dashboard labels the figures "Average latency" ("Requests only,
  not open connections"), and the request inspector and list show a connection's duration as "Connection open".
- **Replica list.** `GET /v1.0/proxy/instances` reported a `version` only for the replica that answered, so behind
  the edge every other replica showed "Unknown"; every replica now publishes its version with its heartbeat (an
  `instance-version:` lease row), and an expired replica keeps showing the version it ran. A replica that stops
  without shutting down (killed, or its container recreated under a new ID) is listed as expired 30 seconds after its
  last heartbeat and removed 60 seconds after that, with its version and shutdown rows, instead of 10 minutes.
- **Uploads over 512 MiB** through the REST and S3 data planes answered `413` (and `502` at the edge); they now go up
  to the node's `Storage.MaxObjectBytes`.
- **More than ten TCP clients per node.** RESP and MCP over TCP connections were capped at ten per node per replica
  (the 21st RESP client of a two-node stack got "no PepperX node is available"); see `Backend.MaxTcpConnections`.
- **A stopped node** made requests sent to it wait for the 300-second request timeout until the health check took it
  out; they now fail over after `Backend.ConnectTimeoutMs`.
- **Rate-limited sign-ins** on the REST and WebSocket data planes carried `BadRequest`; they carry `TooManyRequests`.
- **Settings.** Undoing a change that waits for a restart through `PUT /v1.0/settings` was not saved, so the next
  restart applied the undone value. A busy management port logs and exits 1 instead of aborting; console logging
  works in containers without a terminal; `Telemetry.EnableLogs` had no effect and now exports log lines.
- **CORS.** Answers Warden builds on the REST, MCP over HTTP, and S3 ports, and their preflights, follow
  `Management.CorsOrigins`; a node's own `Access-Control-*` headers are replaced on forwarded responses;
  `/openapi.json` carries one `Access-Control-Allow-Origin`.
- **Replies and bodies.** Object write replies show Warden's container ID, not the node's `ctr_` ID.
  `token/details` reports `fullAccess`, roles, and permissions as `whoami` does. Backup lists that select no
  container ask the node, so a Memory-mode node's `NotSupportedInMode` reaches the caller. S3 `CreateBucket` and
  `DeleteBucket` write the same container audit events as REST. Adopt, release, and RESP index denials use the
  standard `AuthorizationDenied` body, the request-history 403 carries `requestId`, messages no longer end with
  .NET's `(Parameter 'name')`, and MCP argument errors use the node's wording.
- **OpenAPI** lists the user, role, permission, and credential filters, the creation-time filters, and the name
  orderings, and gives the right shapes for `GET roles/builtin` and credential create.
- **Telemetry.** The shared state store's calls, the backend stage, and the permission cache's hits and misses
  (`warden_cache_events_total`) were never recorded, and the Grafana dashboards counted replicas and nodes from a
  metric that does not exist; four panels were always empty.
- **The shared state store pools its connections** (up to 16), so key-authenticated requests no longer queue behind
  one round trip at a time.
- **S3 requests without a body that sign their `Content-Type` failed through the Docker edge.** The edge runs
  Switchboard 7.0.0, which forwards a body-less request without the client's content headers (fixed in Switchboard
  7.2.2), so `CreateMultipartUpload` with a content type (what `aws s3 cp` and boto3 send), an empty `PutObject`, and a
  `CopyObject` that replaces metadata reached Warden without the `Content-Type` they signed and got `403`. The edge now
  copies the client's `Content-Type` into `X-Forwarded-Content-Type`, and Warden uses it for the signature check on a
  body-less request from a trusted proxy that arrived without one (see [S3_API.md](docs/S3_API.md#through-warden)).
  The edge and its dashboard now run Switchboard 7.2.2, so the node also receives that content type and stores it.
- **`aws s3 cp` downloads failed through the Docker edge with `403 Authentication failed`.** The AWS CLI's CRT
  transfer client sends `Content-Length: 0` on its ranged `GetObject` and signs it; the edge (Switchboard) forwards a
  body-less request without a `Content-Length`, so Warden's canonical request had `content-length:` where the client
  signed `content-length:0`. Every such download (and the failures it counted toward the authentication rate limit,
  which then answered `SlowDown` to the next requests) failed. Warden now checks the signature of a body-less request
  that arrived without `Content-Length` or `Transfer-Encoding` as if it carried `Content-Length: 0`.
- Warden: a settings update refused for a field inside a nested section named only the top section and the property
  (`DataPlane.BaseDomains`); it now names the full path (`DataPlane.S3Protocol.BaseDomains`).
- Warden: `GET .../audit` ignored a `protocol` query parameter (the `AuditQuery` body already took it); it now filters.
- Warden: an upload whose payload hash is signed (`x-amz-content-sha256` a hex digest) and whose body is larger
  than Warden holds in memory for the decision (1 MiB) was forwarded without its hash being checked, and the node
  behind Warden, which verifies no signatures, stored it even when the body did not match. Warden now hashes such a
  body as it forwards it, holding back the last block until the hash is known: a mismatch is
  `400 XAmzContentSHA256Mismatch` and stores nothing, as on a node and on Amazon S3. The buffer counts against
  `DataPlane.HookBufferBudgetBytes` (`503 SlowDown` when it is full).

#### Dashboards and Docker

- **Warden dashboard, Govern > Access > Users** says where system administrators are. They belong to no tenant, so
  `admin@pepperx` is not listed under one; the page now links to System > Administrators.
- **Two scrollbars on some pages** (Request history among them): the visually hidden labels of table selection
  checkboxes were positioned against the page, not the workspace, so the page grew past the window and scrolled as
  a whole beside the workspace's own scrollbar. The workspace now contains them (both dashboards).
- **The Warden API Explorer's operation dropdown ran past the right edge of its card** (the card's inset plus a full
  width). It now fits the card, and any form control placed straight in a Warden card keeps inside its inset.
- **Copying on plain http** (both dashboards). Over http to a host other than 127.0.0.1 the browser offers no
  async clipboard, so copies take the hidden textarea fallback. Inside a dialog that fallback copied nothing, because
  the textarea was added outside the dialog and the focus trap pulled focus back off it; on iOS it selected nothing;
  and it left focus on the page body. The textarea now goes inside the open dialog, the text is selected with
  `setSelectionRange` too, and focus and any text selection are given back. The fallback runs inside the click, before
  any `await`, whenever the async clipboard is missing or the page is not a secure context.
- **Warden dashboard.** The tenant switcher lists every tenant; the summary cards count only the active tenant's
  data; object downloads send the session token; a remembered tenant that no longer exists is forgotten; the topbar
  no longer overlaps at 768 px; there is no gap between a table's pagination strip and its rows (both dashboards).
- **Warden dashboard Proxy page.** The banner named the replica that answered the node list while "This replica" in
  the replica table came from the replica list, two requests the edge can send to different replicas, so they named
  different replicas. Both now come from the node list's `reportedBy` (or, with no nodes, from the replica list), so
  they always agree. The replica table's help says when a stopped replica expires and leaves the list.
- **Warden dashboard role badge.** A user with the built-in `SecurityAdmin` role was badged "Viewer" (and `Auditor`
  and `TenantMember` likewise), because the badge only looked for writes on data resource types. The badge now
  recognises every built-in role by name, classifies custom roles by their grants, and adds Security administrator,
  Container administrator, Auditor, and Member. A user holding several roles gets the broadest: system administrator,
  tenant administrator, security administrator, container administrator, operator, auditor, viewer, member.
- **Warden stack.** Every SigV4 request through the edge failed with a signature mismatch until the edge preserved
  `Host`; `docker stop` killed a replica after 3 seconds while the edge still routed to it; the edge capped TCP
  connections per replica at ten; `.env` set a dashboard URL variable nothing read.
- **Grafana through the edge or Switchboard** (both stacks, http://127.0.0.1:3001) signed in, but every panel query
  failed with `403` "origin not allowed": the proxy forwards to `grafana:3000`, and Grafana refuses a signed-in
  `POST` whose `Origin` does not match the `Host` it sees. Grafana now also accepts the browser's address from
  `X-Forwarded-Host` (`GF_SECURITY_CSRF_ADDITIONAL_HEADERS`), and `GF_SERVER_ROOT_URL` is the published address, so
  the links Grafana builds point at it. Another origin is still refused.

### Removed

- **`WARDEN_BOOTSTRAP_PASSWORD`** from `docker/.env` and `compose.warden.yaml`: Warden's built-in default is the
  development password. Set `PEPPERX_WARDEN_BOOTSTRAP_PASSWORD` on the Warden service to choose another before the
  first start.
- **The Warden dashboard's "dashboard" compose profile**: the dashboard is a regular service of the Warden stack.
- **The Warden dashboard's Quick actions card and the Tenants, Users, and Credentials KPI cards**, replaced by
  call-to-action cards on Home.

### Security

The first three entries came with the images of 2026-12-18, the five after them with those of 2026-12-17. Earlier 0.3.0 images are affected.

- **PepperX.Warden: anyone could lock an access key or an email out.** Anyone who had seen an access key, for example in a presigned
  URL, could shut it out on every replica with ten bad requests, and anyone who knew an email could do the same with ten wrong
  passwords. Failures count per client address now, an IPv6 address with its /64 network, and per access key only when the address is
  unknown. An email has a limit of its own for guesses from many addresses, ten times as high, and an address that somebody signed in
  from with that email in the last 30 days is exempt from it. Open connections are no longer closed because of failed sign-ins.
- **PepperX.Warden: one tenant could cut all tenants off from a node by aborting uploads.** After five such uploads in a row Warden sent
  the node nothing for up to 5 minutes, on every surface, and answered `502`. Now only the health checks take a node out of rotation.
- **PepperX.Warden, RESP: `AUTH` waited for ever when the node took the connection and never answered**, for example because
  `backend.proxyProtocol` did not match the node's `Resp.ProxyProtocol.Enabled`. After 15 seconds the client now gets an error, the
  connection is closed, and the log says why.

- **PepperX.Warden, RESP: a tenant could make Warden authorize commands against one container while the node ran them in another**,
  including the node's own database 0, which tenants could then share. Warden now changes its view of a connection (container, `MULTI`,
  subscriptions, RESP version) only after the node's answer, closes the connection when an answer leaves the state in doubt, and never
  leaves a tenant's connection on a database of the node.
  It also sends plain-text (inline) commands to the node in the standard form, because the two read some of them differently.
- **PepperX.Warden: a caller could run a command that Warden had not authorized**, with a REST `/command` or `/transaction` body that has
  two property names that differ only in case. Warden now refuses such JSON on REST, WebSocket, and MCP. Names inside user data (tags,
  user metadata, object bodies, structured values) may still differ in case only.
- **PepperX.Warden: the MCP event stream (`GET /events`)** could be attached to the session of another principal whose session ID was
  known. Warden forwards only the session that it has checked.
- **PepperX.Warden: WebSocket messages that Warden cannot read**, sent by a system administrator without a tenant, are refused. They used
  to be forwarded. MCP messages with a repeated property get `-32600`; before, they gave an internal error or closed the connection.
- **RESP: commands that a client sent behind a blocking command could run in database 0 when the client hung up.** Through PepperX.Warden, a
  tenant could write and delete in the node's own database 0 this way. Such commands no longer run, as in Redis, and the connection no
  longer stays in `CLIENT LIST`.
- **Warden:** `Microsoft.Bcl.Cryptography` is pinned to 10.0.16, which clears the advisory NuGet reported (`NU1903`) for
  the version another package brought in.
- **PepperX remains unauthenticated by design.** A bare node, or the stacks in `compose.yaml` and
  `compose.memory.yaml`, must stay on a private network behind an application that does its own access control.
  Warden is the in-repository option for everything else.
- **Warden's Docker defaults are public**: `admin@pepperx` / `password`, the administrator API key, the token and
  secret keys, and `security.allowSecretsWithoutTls: true`. Change them, and terminate TLS, before the stack is
  reachable by anyone else. Warden logs a warning and writes a `ConfigurationWarning` audit record for insecure
  settings at every start.
- **Tenant isolation is checked on every protocol** by the `WardenBreach` suite and `smoke.py --warden breach`.
  Requests Warden cannot classify are refused, never forwarded; S3 keys with `.` or `..` segments are refused so the
  bucket a request names is the bucket the node sees.
- **No secrets in audit or history.** Failed sign-ins record the attempted access key or email only; request history
  redacts credentials in headers, query strings, and JSON bodies.

## [0.2.0] - 2026-12-07

PepperX 0.2.0 adds native Redis data types and a second deployment mode. The release is alpha.

### Upgrade notes

- **Schema migration 7 ("Native data types") runs at startup**, in one transaction, on the first
  0.2.0 node to start; the others find it applied. It adds columns to `extents` (`value_type`,
  `version`, `member_count`, `member_bytes`, `snapshot_utc`, `encoding_hint`, and the extent-reference
  columns), member tables for every data type, the Query Engine tables, and the `backups` and
  `backup_extents` tables. Existing objects, RESP strings, TTLs, and container settings are unchanged
  and read as strings.
- **Upgrade all Durable nodes together.** Stop every node, then start every node on 0.2.0. Do not run
  0.1.x and 0.2.0 nodes against the same database: a 0.1.x node does not know the member tables, and it
  skips the version 2 snapshot files that 0.2.0 writes for structured values, so it would serve those
  keys incorrectly and a rehydration it ran would leave them out.
- **There is no downgrade.** Copy the PostgreSQL and extent volumes before upgrading; once migration 7
  has run, the way back to 0.1.x is to restore that copy. See `docker/README.md`, "Upgrading a Durable
  stack to 0.2.0".
- **Keys become bytes, and migration 7 rewrites `extents`.** `extents.object_key`,
  `search_changes.object_key`, and `ts_rules.destination_key` change from `varchar(1024)` to `bytea`,
  converted with each key's exact UTF-8 bytes, so every existing key keeps its name. The conversion
  rewrites the `extents` table under an exclusive lock, so the first start on a large database takes
  longer; plan the upgrade window for it. Durable listings ordered by key change from the database's
  locale order to byte order (uppercase before lowercase). REST `?key=%XX` is now read as octets: valid
  UTF-8 percent-encoding means what it did, but an invalid sequence such as `%FF` now addresses that
  byte instead of U+FFFD. All nodes must run 0.2.0 together: an older node would misread the
  `KeyBase64` fields in events and extent headers.
- **Settings files need no changes.** Every new setting has a default. `Resp.CasRetryCount` is still
  accepted and ignored.
- **.NET 10 is required** to build the server or use the C# SDK; .NET 8 is no longer targeted.
- **Behavior changes to check** before upgrading: an in-place change to a structured value publishes
  a `Modified` event, not `Written`; a `GET` over RESP on a key that holds a structured value replies
  `WRONGTYPE`; and the janitor no longer deletes extent files that have no database row (it reports
  them). Details are under Changed.

### Added

- **Native data types, in both modes.** Strings (with bitmaps, bitfields, and HyperLogLog in Redis's
  exact representation), hashes with per-field expiry, lists, sets with per-member expiry, sorted sets,
  geospatial indexes, and streams with consumer groups. Each is stored in a structure built for it:
  PostgreSQL member tables in Durable mode, in-memory structures in Memory mode. A change touches only
  the members it changes.
- **Redis 8 types**: JSON documents (JSONPath and legacy paths, RedisJSON formatting), Bloom and Cuckoo
  filters (with `SCANDUMP`/`LOADCHUNK` in Redis's chunk format), Count-min sketches, Top-K, t-digest,
  time series (retention, duplicate policies, labels, compaction rules with every aggregator,
  `TS.MRANGE` with `GROUPBY`/`REDUCE`), and vector sets (HNSW, `Q8`/`BIN`/`NOQUANT`, `REDUCE`, `FILTER`
  expressions). `TYPE` replies with Redis's module type names.
- **Query Engine**: `FT.CREATE`, `FT.ALTER`, `FT.DROPINDEX`, `FT.INFO`, `FT._LIST`, `FT.SEARCH`,
  `FT.AGGREGATE`, `FT.CURSOR`, `FT.EXPLAIN`, `FT.EXPLAINCLI`, `FT.PROFILE`, aliases, dictionaries,
  synonyms, `FT.TAGVALS`, `FT.SPELLCHECK`, and `FT.CONFIG`, over hashes and JSON documents, with text,
  tag, numeric, geo, geoshape, and vector fields, query dialects 1 to 4, and Redis's scorers. The
  index is updated in the same atomic step as the write that changes a key, on every protocol.
- **RESP commands** for every type above, matching Redis 8.12.1 reply for reply, including error text,
  in RESP2 and RESP3. Also the Redis 8.12 additions `DELEX`, `DIGEST`, `MSETEX`, `INCREX`, `SET IFEQ`
  and related options, `LMOVEM`, `ZMOVE`, and `XNACK`; `SORT` and `SORT_RO`; `FLUSHALL`; the set-member
  expiry commands (`SADDEX`, the `SEXPIRE` family, `STTL`, `SPERSIST`); `COPY`, `RENAME`, `OBJECT`,
  `MEMORY USAGE`, `SCAN ... TYPE`; and `DUMP`/`RESTORE` in Redis's serialization format for every type,
  so a value dumped from Redis restores into PepperX and the reverse.
- **Transactions** (`MULTI`, `EXEC`, `DISCARD`, `WATCH`, `UNWATCH`), **pub/sub** (`SUBSCRIBE`,
  `PSUBSCRIBE`, `PUBLISH`, `PUBSUB`), **keyspace notifications** (`Resp.NotifyKeyspaceEvents` or
  `CONFIG SET notify-keyspace-events`, fired by writes on every protocol, expiry, and eviction), and
  **blocking commands** (`BLPOP`, `BRPOP`, `BLMOVE`, `BLMPOP`, `BZPOPMIN`, `BZPOPMAX`, `BZMPOP`,
  `XREAD BLOCK`, `XREADGROUP BLOCK`). In Durable mode all four work across nodes.
- **Server commands with real values**: `INFO` (every section), `COMMAND`, `COMMAND INFO`, `COMMAND DOCS`,
  `COMMAND COUNT`, and `COMMAND LIST` generated from Redis 8.12.1's command table, `CONFIG GET`/`SET`/
  `RESETSTAT`, `CLIENT`, `HELLO`, `RESET`, `TIME`, and `LASTSAVE`.
- **Structured values on every protocol.** REST `GET`/`HEAD /object`, S3 `GetObject`/`HeadObject`,
  WebSocket `ObjectRead`, and MCP `pepperx_object_read` return a structured value as a JSON envelope
  (`Content-Type: application/vnd.pepperx.value+json`); writing the same envelope with that content type
  creates or replaces a structured value. Paging with `?offset=&count=`, truncation at
  `Storage.MaxRenderMembers`, and the headers `x-pepperx-value-type`, `x-pepperx-member-count`,
  `x-pepperx-version`, and `x-amz-meta-pepperx-value-type`. See `DATA_TYPES.md`.
- **Command interface**: `POST /v1.0/containers/{container}/command` and
  `POST /v1.0/containers/{container}/transaction` (with `Watch` on key versions), the WebSocket `Command`
  and `Transaction` operations, and the MCP tools `pepperx_command` and `pepperx_transaction`. Arguments
  may be sent as base64 (`ArgumentEncoding`).
- **Search indexes over REST**: `GET /v1.0/containers/{container}/indexes` and
  `GET /v1.0/containers/{container}/indexes/{name}` (the `FT.INFO` fields as JSON).
- **Memory mode.** A single-node deployment that keeps everything in process memory and needs no
  PostgreSQL or extent volume. It is selected by `Storage.Driver` and `Database.Type` both set to
  `Memory`, or by `PEPPERX_MODE=Memory`; a mixed pair stops the node at startup. The `Storage.Memory`
  block sets the memory limit (`MaxMemoryBytes`; `0` is 75% of available memory), Redis's eight
  eviction policies, the eviction sample size, a per-object ceiling, active expiry, and lock stripes;
  `PEPPERX_MEMORY_MAX_BYTES` and `PEPPERX_MEMORY_EVICTION_POLICY` override them. The limit and policy
  change live through `PUT /v1.0/admin/settings`, `PUT /v1.0/admin/memory`, or `CONFIG SET`. Request
  history is a ring buffer (`RequestHistory.MemoryMaxEntries`) that is not counted against the limit.
  See `MEMORY_MODE.md`.
- **Memory administration**: `GET`/`PUT /v1.0/admin/memory` and `GET /v1.0/admin/memory/top-keys`, the
  WebSocket `Memory`, `MemoryTopKeys`, and `MemoryUpdate` operations, and the MCP tools
  `pepperx_memory_stats`, `pepperx_memory_top_keys`, and `pepperx_memory_update`. A Durable node
  answers `Applicable: false`.
- **Backups** (Durable mode). A backup of a container or of the node is a database record that
  references the extents of every object, copies no payloads, and keeps every extent it references
  from being destroyed. `POST`/`GET /v1.0/backups`, `GET`/`DELETE /v1.0/backups/{id}`, and
  `POST /v1.0/backups/{id}/restore` (into the same or a new container); the WebSocket `BackupCreate`,
  `BackupList`, `BackupRead`, `BackupDelete`, and `BackupRestore` operations; the MCP tools
  `pepperx_backup_create`, `_list`, `_read`, `_delete`, and `_restore`; `rehydrate --from-backup <id>
  [--clear]`; retention by `Backups.RetentionDays` and `Backups.MaxBackups`; and the `BackupCreated`,
  `BackupDeleted`, and `BackupRestored` events. See `BACKUPS.md`.
- **Settings**: `Storage.StructuredSnapshotDelaySeconds`, `Storage.MaxStructuredWriteBytes`,
  `Storage.MaxRenderMembers`, `Storage.MaxJsonDocumentBytes` (`PEPPERX_MAX_JSON_DOCUMENT_BYTES`),
  `Storage.VectorExactScanThreshold` (`PEPPERX_VECTOR_EXACT_SCAN_THRESHOLD`),
  `Storage.PendingExtentTimeoutSeconds`, `Resp.NotifyKeyspaceEvents`, `Resp.MaxTransactionCommands`,
  `Resp.MaxSubscriptionsPerConnection`, `Resp.PubSubOutputBufferBytes`, `Resp.StreamNodeMaxEntries`,
  `Resp.StreamNodeMaxBytes`, and `RequestHistory.MemoryMaxEntries`. `GET /v1.0/admin/settings` gains
  the `Memory`, `StructuredValues`, and `RespDataTypes` blocks, and `PUT` reports `AppliedLive` and
  `RestartRequired`.
- **Mode reporting**: `Mode` (`Durable` or `Memory`) in `GET /v1.0/api/health`, the WebSocket `Health`
  reply, `GET /v1.0/admin/stats`, RESP `INFO server`, and the startup banner. The statistics gain
  `KeysByType` and the `Memory`, `Snapshots`, and `Backups` sections.
- **Errors**: `InsufficientStorage` (507), `NotSupportedInMode`, `DataLossConfirmationRequired`,
  `InvalidValueEnvelope` (naming the JSON path), `CommandError` (with the Redis message), and
  `CommandNotAllowed`. S3 answers `503 SlowDown` when a Memory node is out of memory.
- **Events**: the `Modified` event type for in-place changes to structured values; `ValueType`,
  `Command`, `Version`, and `Reason` on events; and a `ValueTypes` filter on WebSocket subscriptions.
- **Telemetry**: the `pepperx.mode` resource attribute and instruments for data-type operations by
  family and command, keys by type, transactions, pub/sub, blocked clients, Memory mode (used, limit,
  RSS, keys, evictions, OOM rejections, keyspace hits and misses, expirations), snapshots, backups,
  retained extents, and unreferenced files; spans for Durable data-type transactions, snapshot passes,
  eviction passes, and active expiry passes; rate-limited log lines for eviction pressure, OOM refusals,
  and snapshot lag. Grafana dashboards `PepperX - Memory` and `PepperX - Data Types`, a Mode row on
  `PepperX - Overview`, and a Backups row on `PepperX - Storage`. See `TELEMETRY.md`.
- **Dashboard**: a persistent Memory-mode banner; keys by type on Home, with a memory gauge, hit rate,
  and evictions in Memory mode and snapshot lag in Durable mode; mode-aware Capacity; a `ValueType`
  column and filter and a viewer for every type in Objects; an envelope editor and a command console;
  a Query view for the Query Engine; a Backups page; a Connect page with client snippets; Memory,
  snapshot, and keyspace notification settings with live-versus-restart labels; and typed
  confirmations for a mode change and for restarting a Memory node.
- **SDKs (C#, Python, JavaScript)**: models for every envelope type, typed reads with paging and typed
  writes, `ExecuteCommand` and `ExecuteTransaction` with `Watch`, per-type convenience wrappers,
  search wrappers, backups, memory statistics and top keys (filtered by value type, over REST and
  WebSockets), live memory changes, settings reads and partial updates with the `Memory`,
  `StructuredValues`, and `RespDataTypes` blocks and the `AppliedLive` and `RestartRequired` lists,
  keys by type and snapshot counters in statistics, mode on health, restart with confirmation,
  typed errors for the new error codes, and a data-types walkthrough console app in each language.
- **Postman**: a `memoryBaseUrl` variable and the folders Data types, Redis 8 types and search, Memory
  mode, Backups, and Binary and empty keys, with saved responses and `pm.test` assertions on every request.
- **Docker**: `docker/compose.memory.yaml` (one Memory node and its dashboard, optional telemetry, no
  PostgreSQL, `mem_limit` from `PEPPERX_MEMORY_LIMIT`), `docker/config/memory.json`,
  `pepperx.memory.json`, the `PEPPERX_MEMORY_*` variables in `docker/.env`, and `--memory` for the
  factory reset scripts.
- **Tests**: suites per data type and per mode, Redis parity scripts that compare replies with Redis
  8.12.1 in RESP2 and RESP3, multi-connection scripts for transactions, pub/sub, notifications, and
  blocking, two-node cases for every cross-node behavior, a differential fuzz suite, and the
  `tests/redis-py/interop.py`, `tests/ioredis/interop.mjs`, `tests/RedisBenchmark.sh`, and
  `tests/newman.sh` scripts (with `.bat` versions where applicable). 5,384 cases on the console runner.
- **Analytics** (D41). Every request on every protocol (REST, S3, RESP per command, WebSockets, MCP
  over HTTP and TCP) is recorded into per-minute rollups: counts, errors by status class, bytes in and
  out, and latency split into time to first byte and total time (p50, p95, p99, p99.9 within 3.2%,
  exact average and maximum), plus request and response size distributions. Rollups are kept in four
  tiers (1, 15, 60, and 360 minutes, retained 26 hours, 8, 35, and 90 days by default), with sampled
  gauges for connections, multipart uploads, capacity, container and object counts, and keyspace and
  cache counters, plus slow requests, top keys, and client names. Durable mode stores them in
  PostgreSQL per node and merges every node at query time; Memory mode keeps them in memory under
  `Analytics.MemoryMaxBytes` (64 MiB), not counted against `MaxMemoryBytes` and lost on restart.
  Routes under `/v1.0/admin/analytics` (`series`, `breakdown`, `histogram`, `gauges`, `live`,
  `slow-requests`, `top-keys`, `catalog`, and `DELETE ?confirm=true`), the WebSocket `Analytics`
  operation, and the MCP tool `pepperx_analytics` (29 tools). Settings block `Analytics` (on by
  default; keys captured by default with `CaptureKeys`), `PEPPERX_ANALYTICS_ENABLED`, and
  `pepperx.analytics.*` instruments for the recorder. The dashboard gains an Analytics page.
  The SDKs gain the analytics reads over REST and WebSockets with typed models, the reset over REST,
  and the `Analytics` settings block; Postman gains an Analytics folder. See `ANALYTICS.md`.
- **Binary keys and the empty key.** A key is a byte string, as in Redis, in both modes: keys that
  are not valid UTF-8 round-trip exactly, `"\xff"`, `"\x80"`, and `"\xef\xbf\xbd"` are three keys,
  Durable keys may contain NUL, and `""` is a valid key over RESP and the command interface. `SCAN`
  and `KEYS` patterns match bytes, and keyspace notifications, blocking wake-ups, extent headers,
  backups, and events keep the exact bytes. JSON carries a key that is not valid UTF-8 as `Key` null
  plus `KeyBase64` (also `SourceKeyBase64`, `DestinationKeyBase64`, and `PrefixesBase64`); REST object
  routes take `?keyBase64=`, the command interface `KeyBase64` (and `Watch[i].KeyBase64`), WebSocket
  envelopes `KeyBase64`, and MCP tools `keyBase64`. The REST, S3, WebSocket, and MCP object operations
  refuse the empty key with `400` "The empty key is reachable only over RESP and the command
  interface."; listings show it as `"Key": ""`. S3 listings omit keys that are not valid UTF-8 or that
  XML 1.0 cannot carry, and S3 refuses a key containing NUL. The dashboard shows such keys in quoted
  form with a badge, and the SDKs accept byte keys and expose `KeyBytes`, `key_bytes`, and `keyBytes`.
  See `RESP_API.md` and `REST_API.md`.
- New documents: `DATA_TYPES.md`, `SEARCH.md`, `MEMORY_MODE.md`, `BACKUPS.md`, and `ANALYTICS.md`.
- **Request history `outcome` filter.** `GET` and `DELETE /v1.0/api/request-history` and
  `/request-history/summary` accept `outcome=failure` (status 400 or above) or `outcome=success`, the
  same split `TotalSuccess` and `TotalFailure` use.

### Changed

- **Atomic commands in Durable mode.** Every command runs in one PostgreSQL transaction under a per-key
  advisory lock, taken in ascending order for multi-key commands. `INCR`, `SETNX`, `GETSET`, `APPEND`,
  `SETBIT`, and the other read-modify-write string commands are now atomic across nodes without the
  compare-and-swap retry loop. `Resp.CasRetryCount` is obsolete and ignored.
- **`Modified` events.** An in-place change to a structured value (`HSET`, `LPUSH`, `JSON.SET`, and so
  on, on any protocol) publishes `Modified` with the value type and the command, where a subscriber to
  0.1.x would only have seen `Written`. Strings still publish `Written`. Clients that switch on the
  event type should handle `Modified` and the backup event types.
- **`ValueType` and `Version` in responses.** Object metadata, write responses, enumeration and search
  results, and events carry `ValueType`; metadata also carries `Version`, `MemberCount`, `MemberBytes`,
  and `EncodingHint` (`geo`, `hyperloglog`). `SizeBytes` of a structured value is its member byte total.
- **RESP replies follow Redis 8.12.1.** `GET` on a structured key replies `WRONGTYPE`; `INFO` and
  `COMMAND` report real values instead of fixed ones; unknown and unsupported commands reply with
  Redis's exact `unknown command` text.
- **Extent format.** Structured values are snapshotted to typed extent files in PXE1 format version 2,
  within `Storage.StructuredSnapshotDelaySeconds` of a change, and rehydration restores them from those
  snapshots. Strings are still written in format version 1, so their files are unchanged.
- **Unreferenced extent files are reported, not deleted** (D37). Every extent file write is preceded by
  a `Pending` intent row, and the janitor reclaims only intents that never committed (after
  `Storage.PendingExtentTimeoutSeconds`). A file that no database row names is logged at Warn, counted
  in `pepperx.storage.unreferenced_files` and `_bytes`, and listed by `rehydrate --mode Verify`; it is
  never deleted, because the database may be an older copy that does not know it. An extent that a
  backup references is kept in the new `Retained` state after its object is deleted or replaced.
- **Rehydration report.** It gains `StaleSnapshots` and `StructuredRestored`, and `ExpiredRemoved` now
  counts expired objects that were not restored (their files are kept). A rebuild from storage alone
  does not bring back `Retained` objects; restore those with `rehydrate --from-backup <id>`.
- **Caching** applies to strings only in Durable mode; structured values bypass it. A Memory node has
  no cache, and `GET /v1.0/containers/{container}/cache` answers `Applicable: false`.
- A Memory-mode node refuses rehydration and backups with `409 NotSupportedInMode`, and
  `POST /v1.0/admin/restart` requires `?confirmDataLoss=true`.
- A WebSocket request with an unknown operation now gets a `400` reply carrying its `RequestId`.
- **.NET 10 only.** The server, the test projects, the C# SDK, and the server image target `net10.0`
  alone. The image is built on `mcr.microsoft.com/dotnet/sdk:10.0-alpine` and runs on
  `mcr.microsoft.com/dotnet/runtime:10.0-alpine`.
- **Npgsql 11.0.0** (from 10.0.4), possible now that .NET 8 is no longer targeted. The full regression
  and two-node suites pass unchanged; no PepperX setting changes.
- The reference Redis in `docker/compose.test.yaml` is `redis:8.12.1` (from `redis:7.4`), pinned to
  `linux/amd64` so geospatial results match x86-64 Redis to the last digit.
- Every protocol's write path, expiry, and eviction now bump a key's `Version`, which `WATCH` and the
  transaction endpoint's `Watch` compare.
- **Listings ordered by key use unsigned byte order** in both modes (Durable used the database's
  locale order, Memory UTF-16 order), so the two modes list in the same order for the first time.
- **REST `?key=` is percent-decoded to octets**, so `?key=%FF` addresses byte 0xFF instead of U+FFFD.
- **SDK models: `Key` is nullable** (a breaking type change made during 0.2.0 development). Every
  response model that carries a key (C# `string?`, Python `Optional[str]`, JavaScript `string | null`)
  has `Key` null for a key that is not valid UTF-8; read `KeyBytes`, `key_bytes`, or `keyBytes` for the
  exact bytes. The C# typed helpers (`HashSetAsync` and the rest) gain `byte[]` key overloads.
- **Durable key length.** `Storage.MaxKeyBytes` is clamped to 1..2048 (default 1024, unchanged),
  counted in bytes, and enforced on every Durable path that creates or renames a key, with
  `ERR key exceeds Storage.MaxKeyBytes (1024 bytes) in Durable mode`. A long key on the Durable string
  path no longer reports `StringTooLong`, and structured values no longer fail inside PostgreSQL. Memory
  mode has no key limit over RESP, as in Redis. `GET /v1.0/admin/settings` reports it as `MaxKeyBytes`.
- **Request History moved into Analytics.** In the dashboard, Request History is the first view of the
  Analytics page and leaves the sidebar; the old `/requests` address redirects to
  `/analytics/requests` with its query string. Its routes, storage, and REST-only capture are
  unchanged.
- **REST response sizes are recorded.** `pepperx.http.server.response.body.size` was always empty; it
  is now recorded from the length of each response sent.
- **Home's "failed requests" link opens Analytics, Request history filtered to failures**, for the
  same window as Home (`/analytics/requests?range=<range>&outcome=failure`). Request history has a new
  Outcome filter, and it is reflected in the URL.
- **Dropdowns are as wide as their options**, not their container, so a container picker on a
  full-width card no longer opens a page-wide list. In filter grids they still fill their column.
- **Search is now "Find objects" and Query is now "Query engine"**, with subtitles that point to each
  other: Find objects matches object metadata (key prefix, label, tag); Query engine queries inside
  hashes and JSON documents through search indexes. The Query engine's search card is "Full-text query".
- **Analytics charts are twice as tall.**
- **Observability is the last section of the Analytics page** instead of its own sidebar entry.
  `/observability` redirects to it.

### Removed

- The `net8.0` target framework, everywhere.
- The compare-and-swap retry loop for `INCR` and the other read-modify-write string commands (see
  Changed).
- The janitor's deletion of extent files with no database row (see Changed).

### Fixed

- Keys with invalid UTF-8 bytes collided: every invalid sequence decoded to U+FFFD, so `SET "\xff" a`
  then `SET "\x80" b` made `GET "\xff"` return `b`. The empty key failed in Memory mode with the
  internal message `Value cannot be null. (Parameter 'Key')`.
- S3 `ListObjects` and `ListObjectsV2` ignored `delimiter` (no `CommonPrefixes`), sent `IsTruncated`
  without `NextContinuationToken`, ignored an incoming `continuation-token`, `start-after`, and
  `marker`, and reported `KeyCount` 0, so `aws s3 ls` of a prefix listed nested keys and clients could
  not page past `max-keys`. Listing now follows Amazon S3: common prefixes, v2 tokens and v1
  `NextMarker`, a correct `KeyCount`, and UTF-8 byte order in both modes (Durable listed keys in the
  database collation's order).
- S3 `GetBucketTagging` on a bucket without tags returned an empty `TagSet`; it now fails with
  `404 NoSuchTagSet`, as Amazon S3 does.
- The S3 error for a copy onto itself without `REPLACE` now carries Amazon S3's message.
- A Durable `EXEC` of 1,000 `SET`s took 7 to 12 s and could pass a client's 30 s timeout while another
  node read the same keys (T-TXN-24). The time was the transaction itself, not lock contention: each
  string file was flushed to disk (about 4 ms) one after another, and every queued command took its
  key's lock again. String files a command or transaction writes are now flushed together, in parallel,
  just before it commits, and locks the transaction already holds are not taken again: 3.1 to 4.8 s per
  `EXEC` run alone and 6.0 to 7.1 s inside a full suite run, with or without readers.
- Durable `FT.AGGREGATE` over many matches read their documents on one connection: 1,000 documents of
  a 1,000,000-document index took 15 ms on average (p99 46.5 ms for a `GROUPBY` on a non-sortable
  tag). Document loads of more than 100 keys now run in up to 8 parallel chunks: 4.5 ms on average, p99
  26.5 ms.
- Typed Memory engine calls stored the caller's byte arrays and returned the stored ones, so code calling
  the engine in process (and REST, WebSockets, and MCP) could change a stored value by changing an array
  it passed in or got back. Every typed call now copies both ways, as envelopes already did; the RESP
  handler sets the new `DataTypeContext.SharesBuffers` and skips the copies.
- Lazily expired set members notified `sexpired` (and `del`) on every command that read the set, in both
  modes, where Redis notifies only commands that name the member (`SISMEMBER`, `SMISMEMBER`, `SMOVE`) or
  work on the whole set (`SADD`, `SPOP`, `SRANDMEMBER`, the `STORE` forms of set algebra). Reads such as
  `SMEMBERS`, `SCARD`, `SSCAN`, `SINTER`, and `EXISTS` are now silent, and `SREM` counts expired members it
  names and notifies `srem`, as Redis 8.12.1 does.
- Lazily expired hash fields notified differently from Redis 8.12.1: Memory mode published `hexpired`
  on every command that read the hash, including `HGETALL`, `HKEYS`, `HLEN`, `HSCAN`, and `EXISTS`, and
  Durable mode published nothing when `HGET`, `HMGET`, `HEXISTS`, `HSTRLEN`, `HINCRBY`,
  `HINCRBYFLOAT`, or `HSETNX` met an expired field. Both modes now publish what Redis does: `hexpired`
  once for the named expired fields, or `del` when the field removed was the hash's last; `HGETDEL` and
  `HGETEX` publish `hexpired` for the fields they name only; reads that do not name the field are silent;
  and `HDEL` counts expired fields it names and publishes `hdel`.
- `HSET` over a hash field whose expiry had passed but that no command had removed yet replied 1 (a new
  field) in both modes; Redis 8.12.1 replies 0, because the field still exists until it is removed.
  `HSET` now counts such a field as existing (`HSETNX` still treats it as absent, as Redis does). The
  `HEXPIRE` family (`HEXPIRE`, `HPEXPIRE`, `HEXPIREAT`, `HPEXPIREAT`) replied -2 for such a field;
  Redis treats it as present, so a future time revives it with its old value (reply 1, `hexpire`), a
  past time deletes it (reply 2, `hdel`, then `del` when the hash empties), and `NX` and `LT` reply 0
  because the field has an expiry earlier than the new one. Both modes now do the same. `HPERSIST` and
  the `HTTL` family already replied -2, as Redis does.
- `stream-node-max-bytes` was fixed at 4096 (`CONFIG SET` refused it). It is now `Resp.StreamNodeMaxBytes`,
  settable live through `CONFIG SET` (memory units, Redis's range and errors) and
  `PUT /v1.0/admin/settings` (`RespStreamNodeMaxBytes`), and both engines and `DUMP` lay out stream
  nodes with it.
- MCP `initialize` and `server/discover` advertised the prompts, resources, completions, and logging
  capabilities, which PepperX does not serve; they now advertise only tools, and the methods behind the
  others answer `-32601`. `MCP_API.md` no longer says a schema violation is a JSON-RPC error: it is a
  tool error (`isError: true`), as MCP 2025-11-25 and later specify.
- REST `HEAD` on a structured value sent no `Content-Length`; it now sends the length of the JSON
  envelope a `GET` returns, and its `ETag`.
- S3 `GetObject` with a suffix range (`Range: bytes=-N`, which `aws s3api get-object --range` and the SDKs
  send) failed with `InternalError`; it now returns the last N bytes with `206` and `Content-Range`.
- REST `HEAD` on a string object sent `Content-Length: 0`; it now sends the object's size, as a `GET`
  would.
- `GET /v1.0/containers/{container}/indexes/{name}` did not decode the index name, so a client that
  percent-encoded `idx:users` got `404`.
- A `Written` event for a string written over REST, S3, WebSockets, or MCP always carried
  `Created: false` and no `Version`; it now reports both.
- A read that missed the per-container cache cached the object's metadata without its labels and
  tags.
- `Local` delete coordination released its lock on another thread after an `await`; it now uses an
  async-safe lock, and a local delete tombstones the extent before draining reads.
- Extent ids minted in the same millisecond could sort out of order and break paging; ids are now
  strictly increasing per process.
- MCP error messages carried the wrong prefix, and MCP results showed enum values as numbers instead of
  names.
- A WebSocket request with an unknown operation got no reply, and an unknown enum value in a
  WebSocket body produced a `500`.
- The Postman request that writes an object through the JSON envelope sent `Data` instead of
  `DataBase64`.
- Every latency histogram (seconds) was exported with the SDK's default bucket boundaries, which are
  meant for milliseconds, so every p50, p95, and p99 in Grafana read a fixed 2.5, 4.75, or 4.95
  seconds. The histograms now advise second-scale buckets from 0.5 ms to 5 minutes.
- Grafana: the overview's total request rate and HTTP error rates, and the data-types error rate,
  showed no data until every summed series existed (for example before the first 5xx or the first
  WebSocket request); they now count a missing series as zero.
- Setting `Mode` back to the running mode through `PUT /v1.0/admin/settings` (after an earlier switch)
  returned a data-loss warning that described the wrong mode; the warning is now judged against the
  running mode and is absent when the file returns to it.
- **S3 `UploadPartCopy`.** Since the S3Server 8 upgrade it answered 501 `NotImplemented`, because the
  library routes copies to its own `UploadPartCopy` callback, which PepperX had not set. It is wired
  again and now also honors the `x-amz-copy-source-if-*` conditions (412 `PreconditionFailed`), rejects
  a range outside the source with 416 `InvalidRange`, and accepts only the `null` source version id.
- **S3 `PutObject` ETag.** `PutObject` replied without an `ETag` header, so SDKs with checksum
  validation, `rclone`, and `s3cmd` saw none. It now returns the quoted MD5 of the stored bytes (the
  value `HeadObject`, `GetObject`, and `ListObjects` report), in both modes; an envelope `PutObject`
  returns the MD5 of the envelope bytes the client sent.
- **S3 `CopyObject`.** It answered 501 `NotImplemented`, because S3Server routes a copy to its own
  `Copy` callback, which PepperX had not set. It now copies within and across buckets, honors
  `x-amz-metadata-directive` and `x-amz-tagging-directive` (`COPY` or `REPLACE`) and the
  `x-amz-copy-source-if-*` conditions, and replies with `CopyObjectResult` (`ETag`, `LastModified`). A
  structured value copies as a structured value, as RESP `COPY` does; the module types `COPY` refuses
  are refused with 501 `NotImplemented`.
- **S3 `HeadObject` content type.** `HeadObject` of a string reported `application/octet-stream`
  instead of the stored content type that `GetObject` returns.
- **Memory-mode `COPY` keeps labels and tags.** A Memory-mode `COPY` dropped the source's labels and
  tags, which a Durable-mode `COPY` keeps.
- **Postman and CLI scripts.** The S3 folder gains Copy object and Get copied object, Put object
  and Head object check the ETag, and Upload part (copy) no longer accepts a 501 as a known gap.
  `tests/AwsCliTest.bat` runs `copy-object` (with and without `REPLACE`) and
  `tests/MinioClientTest.bat` a server-side `mc cp`.

### Known issues

- Inline commands (plain text without RESP framing, as `telnet` and `redis-benchmark`'s `PING_INLINE`
  test send) are not supported; the node does not answer them.
- With `OtlpProtocol` set to `http`, the OTLP exporter still posts to the endpoint URL without the
  `/v1/{signal}` path. Use `grpc`.
- In Durable mode, `PUBSUB` counts and the reply of `PUBLISH` count only the receiving node's
  subscribers, though delivery reaches every node. Keyspace flags `o`, `c`, and `m` are accepted and
  produce no events. `INFO keyspace` reports `expires=0`.
- Search indexes belong to one container, so `FT.*` commands sent from another RESP database do not see
  the indexes of database 0. `FT.SUG*` is not supported, and Chinese word segmentation is not ported.
- A structured value restored from a backup loses its metadata object.
- The `lrm` eviction policies of Redis 8.x are not supported.
- `HSETEX` over a hash field whose expiry has passed but that no command has removed yet differs from
  Redis 8.12.1: with `FNX` or `FXX` PepperX publishes no `hexpired` (Redis does), and with `KEEPTTL` it
  sets the field with no expiry, where Redis keeps the past expiry so the field stays expired.
- With a specific `Websocket.Hostname` or `Mcp.Hostname` (not `*`), the WebSocket and MCP HTTP
  listeners answer `404` to a request whose `Host` header names anything else, because both are built on
  `HttpListener`, which matches `Host` against the bound name. The shipped `*` accepts any `Host`; REST
  and S3 accept any `Host` either way.

## [0.1.4] - 2026-12-05

### Fixed

- **OTLP log export.** With `Telemetry.Logs` on, PepperX exported no log records at all, so
  `{service_name="PepperX"}` in Loki and the `PepperX - Logs` dashboard stayed empty while metrics and
  traces worked. Radiant's logs pipeline only exports records written to its own `ILoggerFactory`, and
  PepperX logs only through SyslogLogging's `LoggingModule`, which nothing connected to it. The telemetry
  module now forwards every line the logger emits into the OTLP pipeline, with `service.name`, the
  active `trace_id` / `span_id`, and mapped severity (`Debug`→DEBUG, `Info`→INFO, `Warn`→WARN,
  `Error`→ERROR, `Alert`/`Critical`/`Emergency`→FATAL, with the original name kept in
  `pepperx.log.severity`). The new `OtlpLogExport` suite checks this against an in-process OTLP/HTTP
  receiver.
- **`Logging.MinimumSeverity` is applied.** The setting was read but never given to the logger, which
  therefore wrote `Debug` lines regardless. It now filters the console, the log file, syslog, and OTLP
  export. An unrecognized value falls back to `Info` with a warning. With the default (`Info`), `Debug`
  lines no longer appear.
- **`PepperX - Logs` dashboard.** "Log Volume by Level" failed with a Loki `JSONParserErr` because it ran
  `| json` over plain-text log lines, and the `Level` variable was not used by either panel. Both panels
  now filter on the record's `severity_text` by the selected levels, and volume is grouped by
  `detected_level`.

### Changed

- Dependencies: Caching 5.1.5, Npgsql 10.0.4 (11.x drops .NET 8), PrettyId 2.0.3, SyslogLogging 2.4.2,
  Radiant 0.1.4, RedisRespServer 0.2.2, S3Server 8.1.2, Voltaic 2.4.1, Watson 8.0.0.
- Tests: Touchstone 1.1 (the xUnit runner moves to `Touchstone.Xunit2Adapter`), AWSSDK.S3 4.1.4,
  StackExchange.Redis 3.5.0, Microsoft.NET.Test.Sdk 18.12.0, NUnit3TestAdapter 6.4.0,
  xunit.runner.visualstudio 4.0.2, coverlet.collector 10.1.1. The console runner now takes Touchstone's
  standard options (`--suite`, `--test`, `--tag`, `--results`, `--html`, `--help`, ...).

### Known issues

- With `OtlpProtocol` set to `http`, the OTLP exporter posts to the endpoint URL as given, without the
  `/v1/{signal}` path, and the collector answers `404`. Use `grpc`. See [TELEMETRY.md](docs/TELEMETRY.md).

## [0.1.3] - 2026-12-05

### Added

- **Object expiry (TTL).** Any object may carry an absolute UTC expiry, set on write and changed or
  cleared afterwards on every protocol:
  - REST: `x-pepperx-ttl-seconds`, `x-pepperx-expires-utc`, or `x-pepperx-no-expiry` on a raw write (and
    on multipart initiate), `TtlSeconds` / `ExpiresUtc` / `NoExpiry` in the JSON envelope, and the new
    `PUT /v1.0/containers/{container}/object/expiry` with `Always`, `IfNoExpiry`, `IfHasExpiry`,
    `IfGreater`, and `IfLess` conditions. `GET` and `HEAD` return `x-pepperx-expires-utc`, and
    metadata, write, enumeration, and search results carry `ExpiresUtc`.
  - RESP: Redis semantics for `SET` (`EX`, `PX`, `EXAT`, `PXAT`, `KEEPTTL`, `NX`, `XX`, `GET`), `SETEX`,
    `PSETEX`, `GETEX`, `EXPIRE`, `PEXPIRE`, `EXPIREAT`, `PEXPIREAT` (with `NX`/`XX`/`GT`/`LT`), `TTL`,
    `PTTL`, `EXPIRETIME`, `PEXPIRETIME`, and `PERSIST`. `INCR`-family commands keep the TTL; `GETSET`
    and `MSET` clear it, as in Redis. Verified against a real Redis 7.4 by a differential test suite.
  - S3: the `x-amz-meta-pepperx-ttl-seconds`, `x-amz-meta-pepperx-expires-utc`, and
    `x-amz-meta-pepperx-no-expiry` user metadata on `PutObject` and `CreateMultipartUpload`; `GetObject`
    and `HeadObject` return `x-amz-meta-pepperx-expires-utc`. No lifecycle rules are emulated.
  - WebSockets: expiry fields on `ObjectWrite` and the new `ObjectUpdateExpiry` operation.
  - MCP: `ttlSeconds` / `expiresUtc` / `noExpiry` on `pepperx_object_write`, and the new
    `pepperx_object_set_expiry` tool.

  Expired objects are invisible to every operation immediately, before cleanup. A background sweeper
  (`Expiry` settings) deletes them in batches; it claims rows with `FOR UPDATE SKIP LOCKED`, so any
  number of nodes can sweep at once. Rehydration never restores an expired object.
- **Per-container default TTL.** `DefaultTtlSeconds` on container create and on the new
  `PUT /v1.0/containers/{container}/default-ttl` (MCP: `pepperx_container_set_default_ttl`). It applies to
  later writes that give no expiry of their own.
- **WebSocket change notifications.** The new `Subscribe` and `Unsubscribe` operations push `Written`,
  `MetadataUpdated`, `Deleted`, `ExpiryChanged`, and `Expired` events for objects, filtered by container,
  key prefix, and event type. Events fan out across the cluster through PostgreSQL `LISTEN`/`NOTIFY`.
  Delivery is at most once; each subscription has a bounded queue, and a slow consumer receives an
  `Overflow` message with the number of events it missed (`Notifications` settings).
- **Telemetry:** `pepperx_expiry_*` (expired-on-read, swept, sweep duration and runs, changes) and
  `pepperx_events_*` (published, delivered, dropped, subscriptions) metrics, with panels on the
  `PepperX - Workflows` Grafana dashboard.
- **Dashboard:** an Expires column in object lists and search, an expiry editor on the object detail,
  an expiry choice on upload, and the default TTL on container create and edit.
- **SDKs (C#, Python, JavaScript):** expiry options on writes, `UpdateExpiry` and
  `SetContainerDefaultTtl` calls, `ExpiresUtc` on object models, and WebSocket subscribe/unsubscribe
  with notification and overflow callbacks.
- **Deployment shapes.** `docker/compose.yaml` reads every published port, the image version, the
  project name, and the OTLP endpoint from `docker/.env`, and splits the stack into profiles: the second
  node is in `cluster` and the observability services in `telemetry`. With both profiles (the default in
  `.env`) the stack is unchanged; with neither, it is a single node plus PostgreSQL and the dashboard,
  which can send telemetry to an existing collector and run beside another stack without port clashes.
  See `docker/README.md`.
- **Tests:** suites for expiry on every protocol, expired-but-unswept objects, the sweeper on two nodes,
  migration of existing data, rehydration, RESP parity against real Redis, and notifications (254 cases,
  run by the console, xUnit, and NUnit runners). The console runner accepts `--suite <id>`.

### Changed

- **Schema migration 6** (applied automatically on startup) adds a nullable `expires_utc` column and a
  partial index to `extents`, `default_ttl_seconds` to `containers`, and object-expiry columns to
  `multipart_uploads`. Existing objects get no expiry. Earlier versions do not understand an object's
  expiry, so do not run 0.1.2 or earlier nodes against a database after a 0.1.3 node has migrated it.
- **Extent header.** Extents written with an expiry record it in a new, optional header field, and an
  expiry changed later is recorded in a `{extentId}.expiry` file beside the extent, so rehydration
  restores it. Readers that predate 0.1.3 ignore both; extents written earlier read unchanged.
- WebSocket response envelopes now include `"Type": "Response"`, so clients can tell replies from
  pushed notifications. The field is additive.
- CORS responses allow the expiry request headers and expose the `x-pepperx-*` response headers to
  browser code.
- RESP `COMMAND COUNT` reports 46.

### Fixed

- A container whose objects have all expired can be deleted without `force`.

## [0.1.1] - 2026-10-03

### Added

- **Protocol-library telemetry.** The OpenTelemetry pipeline now also subscribes to the meters and
  activity sources that S3Server 8.1, RedisRespServer 0.2, and Voltaic 2.2 ship (`S3Server`,
  `RedisRespServer`, `Voltaic`). Their metrics (S3 pipeline stages and signature validation, RESP
  dispatch, MCP tool-call stages and schema validation) reach Prometheus, and their spans nest under
  PepperX's protocol spans in Tempo. A new `LibraryTelemetry` test suite fails if a library renames them.
- **`build-all.sh`, `build-server.sh`, `build-dashboard.sh`**, the macOS/Linux counterparts of the
  `.bat` image build scripts.
- **S3 multipart upload.** The S3 surface now implements `CreateMultipartUpload`, `UploadPart`,
  `UploadPartCopy`, `CompleteMultipartUpload`, `AbortMultipartUpload`, `ListParts`, and
  `ListMultipartUploads`. Parts stage on shared storage and are assembled into a single immutable object
  on completion, so a multipart-assembled object is indistinguishable from one written in a single
  `PutObject`. The AWS CLI and SDKs use multipart automatically for large objects. Parts and their
  metadata are shared cluster-wide, so an upload may be started on one node and completed on another.
  Non-final parts must be at least 5 MiB; uncompleted uploads expire after the container's
  `MultipartUploadExpiryDays` when set, otherwise the system-wide `S3.MultipartUploadExpiryDays`
  (default 7), and are reclaimed by the janitor. `ListParts` and `ListMultipartUploads` are paginated.
- **Content MD5 on every object.** Objects now record an MD5 alongside the existing SHA-256, computed in
  the same streamed write pass. Exposed over REST as the `Md5` field on object write/metadata responses
  and the `x-pepperx-md5` response header.
- **Full multipart upload over the REST API.** The complete lifecycle is now available natively over
  REST, not just S3: `POST /v1.0/containers/{container}/multipart-uploads?key=` (initiate),
  `PUT …/multipart-uploads/{uploadId}/parts/{partNumber}` (upload a part, or copy one from an existing
  object via `x-pepperx-copy-source`), `GET …/multipart-uploads/{uploadId}/parts` (list parts, paginated),
  `POST …/multipart-uploads/{uploadId}/complete` (assemble), plus `GET …/multipart-uploads` (list
  in-progress) and `DELETE …/multipart-uploads/{uploadId}` (abort). Individual parts can be inspected and
  managed: `GET …/parts/{partNumber}` returns a part's metadata (size, MD5/ETag, SHA-256, timestamp) and
  `DELETE …/parts/{partNumber}` discards a single staged part; the parts list now includes each part's
  SHA-256 alongside its MD5. In-progress uploads (and, per upload, their parts) are surfaced and
  manageable in the dashboard (a dedicated Uploads page and an upload-detail parts modal).
- **Per-container multipart-upload expiry.** A container may override the system-wide
  `S3.MultipartUploadExpiryDays` with its own `MultipartUploadExpiryDays` (`1` to `365`, `null` inherits the
  default). The value can be set on create (alongside `Cache` and `RespDatabaseIndex`) or changed later
  via the new `PUT /v1.0/containers/{container}/multipart-expiry` endpoint (body `{"Days": <int|null>}`,
  `null` clears the override); it is returned as `MultipartUploadExpiryDays` on every `ContainerResponse`.
  At initiate time the server stamps each upload's `ExpiresUtc` from the container's value when set,
  and the janitor still purges by that stamped `ExpiresUtc`.
- **S3 ranged / large-object downloads.** `GetObject` now honors `Range` requests, returning `206 Partial
  Content` with a `Content-Range: bytes start-end/total` header (via S3Server 7.3.1's `S3Object.TotalSize`).
  Ranged/multipart downloads over `aws s3 cp`, the AWS SDKs, and `mc cp` now round-trip large objects
  byte-for-byte in both directions.

### Changed

- **Dependencies updated (October 2026):** S3Server 7.3.2 -> 8.1.0, Voltaic 2.0.0 -> 2.2.1,
  RedisRespServer 0.1.1 -> 0.2.0, Caching 5.0.1 -> 5.1.2, SyslogLogging 2.2.2 -> 2.3.1, Watson
  7.2.0 -> 7.2.2; tests: AWSSDK.S3 4.0.104.1, NUnit 5.0.0, coverlet.collector 10.1.0, and Touchstone
  0.2.0. Voltaic 2.1+ follows the MCP specification more strictly: stateless `2026-07-28` requests
  must carry the revision and `clientCapabilities` in `params._meta`, a stateless `ping` is
  method-not-found (the revision removed it), and stateless results carry `serverInfo` in `_meta`.
- **Dependencies updated to the latest stable releases**, including Voltaic 2.0.0 (from 0.6.0), Watson
  7.2.0, SerializationHelper 2.1.0, SyslogLogging 2.2.2, AWSSDK.S3, StackExchange.Redis 3.3.1, and the
  test SDK and adapters. Voltaic makes MCP work for clients on the stateless `2026-07-28` revision,
  such as Claude Code 2.1.x. Results under that revision carry `resultType` and cache hints, and
  `initialize` never negotiates a stateless revision.
- **MCP `tools/list` carries only the 16 PepperX tools.** Voltaic's `ping`, `echo`, `getTime`, and
  `getSessions`/`getClients` demo tools are gone. `getSessions` returned every client's
  `Mcp-Session-Id`, enough to read or end another client's session.
- **MCP `ping` returns `{}`** as the specification requires, instead of the demo tool's `"pong"`.
- **MCP tools are reachable only through `tools/call`.** Sending a tool name as a bare JSON-RPC method
  returns `-32601`; it used to run the tool and skip argument validation.
- **MCP tool arguments the schema does not declare are rejected** before the tool runs, with a tool
  error (`isError: true`) naming the argument (`... has unexpected property '<name>'`), so the model
  can correct the call. Misspelled or unsupported arguments used to be dropped silently. Tag values
  must be strings.
- **`pepperx_container_list` and `pepperx_container_enumerate` publish their own schema** (`prefix`,
  `maxResults`, `continuationToken`). They used to advertise `container`, `labelsFilter`, and
  `tagsFilter` and then ignore them. An agent looking for labelled objects passed those filters and
  received an unfiltered container list.
- **MCP servers report the PepperX version** in `serverInfo` instead of Voltaic's default `1.0.0`.

- **S3 ETag is now MD5-based and consistent across operations.** `GetObject`, `HeadObject`, and
  `ListObjects` all report the same ETag for a given object: a plain MD5 hex for a single-`PutObject`
  object, and the standard `hex(MD5(concat of part MD5s))-N` multipart form for a completed multipart
  object. Previously `GetObject` returned an MD5 while `HeadObject`/`ListObjects` returned the SHA-256;
  a client reading the SHA-256 out of the S3 ETag field will now see MD5.

### Fixed

- **`RecordsRemaining` on continuation-token pages.** Paged container and object enumeration computed
  the remaining count as the total minus the current page, ignoring pages already consumed. Five records
  paged by two reported 3, 3, 4 instead of 3, 1, 0. When the last page was exactly full, `EndOfResults`
  was false and a token was issued for an empty extra page. This affected REST, WebSockets, and MCP.
- **MCP enumeration can page.** The enumerate, list, and search tools accept `continuationToken`.
  Previously an MCP client could only ever see the first page.

- **Force-deleting a container with in-progress multipart uploads.** Container deletion now purges any
  in-progress multipart uploads (rows and staged parts) before removing the container. Previously the
  `multipart_uploads` → `containers` foreign key caused the delete to fail with a 500.

## [0.1.0] - 2026-07-23

First alpha. Everything below works and is tested, but interfaces and the on-disk extent
format may still change before 1.0.

### Storage

- Containers holding immutable extents. An object is a key, a binary payload, and metadata in
  three forms: labels (flat list), tags (key-value), and a freeform JSON object.
- **PXE1 self-describing extent format.** Each file carries its own key, labels, tags, metadata
  object, and SHA-256 checksum in a header ahead of the payload, so raw storage is sufficient to
  reconstruct the metadata database.
- **Atomic replace.** Writing an existing key creates a new extent and repoints the key; last writer
  wins and in-flight readers finish safely against the old extent.
- **Dual persistence.** PostgreSQL indexes metadata for search; extent files are the system of
  record. `POST /v1.0/admin/rehydrate` verifies, repairs, or fully rebuilds the database from storage.
- **Per-container caching.** An optional in-memory read/write-through cache per container (FIFO or
  LRU, bounded by object count and memory, with a per-object admission ceiling), enabled by default
  on new containers. Reads are served from memory on a hit and validated against the active extent so
  the cache stays coherent across nodes; writes are write-through and deletes evict first. Configured
  per container via `PUT /v1.0/containers/{container}/cache`, the dashboard, or the create request;
  settings persist in the metadata database via a startup migration.

### Protocols

- **REST** (8000): the complete surface, with a generated OpenAPI document and Swagger UI.
- **S3** (8001): buckets, objects, and tags. Compatible with the AWS CLI and SDKs, including the
  AWS streaming-signature upload format.
- **WebSockets** (8002): REST-equivalent operations over one connection, correlated by `RequestId`.
- **MCP** (8003 HTTP / 8004 TCP): 16 tools for LLM agents, each publishing a full JSON Schema.
- **RESP** (6379): Redis string commands over durable storage. Any Redis client works. A database
  index maps to the container `resp{n}` by default; a container may also claim a specific RESP database
  index (`PUT /v1.0/containers/{container}/resp-index`, unique across containers) so a numeric `SELECT`
  reaches an arbitrarily named container.

All five share one namespace: an object written over any protocol is readable over the others.

### Clustering

- Stateless nodes coordinating only through PostgreSQL and shared extent storage.
- Node heartbeats with liveness tracking and janitor-based reaping.
- **Cluster-wide delete coordination.** Deletes tombstone the extent, drain in-flight read leases
  across every node, and only then destroy the payload, so a read that has begun always completes.

### Operations

- React admin dashboard: containers and objects, cross-container metadata search, capacity and
  cluster health, request history with a traffic chart, and an API explorer driven by the node's own
  OpenAPI document. Available in English, Spanish, French, German, Chinese, and Japanese.
- Request history capture with time-bucketed summaries, body truncation limits, and path exclusions.
- `GET /v1.0/admin/settings`: non-secret configuration view, deliberately omitting the database
  password and S3 static keys.
- Docker images for the server and dashboard, a two-node compose stack, and factory reset scripts for
  Windows and POSIX.

### Clients

- SDKs for C#, Python (sync and async), and JavaScript/TypeScript, covering REST and WebSockets.
- Postman collection and environment.
- Cross-SDK verification: each SDK writes a canonical object and the other two read it back
  byte-for-byte.

### Testing

- Runner-agnostic [Touchstone](https://www.nuget.org/packages/Touchstone) suites executing
  identically under a console runner, xUnit, and NUnit.
- `Test.Performance` harness with eight workloads reporting throughput and latency percentiles.
- Dashboard component tests plus two Playwright sweeps: every route at three widths in both themes,
  and four locales checked for overflow and text direction.

### Notes

PepperX is unauthenticated by design. It is backend infrastructure meant to sit behind a service
that performs its own access control. See [Security](README.md#security) before deploying.

[0.5.0]: https://github.com/jchristn/PepperX/compare/v0.4.0...v0.5.0
[0.4.0]: https://github.com/jchristn/PepperX/compare/v0.3.0...v0.4.0
[0.3.0]: https://github.com/jchristn/PepperX/compare/v0.2.0...v0.3.0
[0.2.0]: https://github.com/jchristn/PepperX/compare/v0.1.4...v0.2.0
[0.1.4]: https://github.com/jchristn/PepperX/compare/v0.1.3...v0.1.4
[0.1.3]: https://github.com/jchristn/PepperX/compare/v0.1.1...v0.1.3
[0.1.1]: https://github.com/jchristn/PepperX/compare/v0.1.0...v0.1.1
[0.1.0]: https://github.com/jchristn/PepperX/releases/tag/v0.1.0
, never `404`. Over S3 it is `503 ServiceUnavailable`.
- Every read checks the CRC32C of what it returns. Large reads of a single node from the page cache were 17 to 19% slower than before in a short check. 1 MiB writes were
  faster. `docs/STORAGE.md`, "Performance checks", has the results, including the targets that were missed.
- Backups write their export to the storage nodes. `ExportLocation` is `backups/<backup id>`.
- **Misspelled names are refused** with `400` in `PUT /v1.0/admin/settings` and the storage routes, instead of being ignored. A WebSocket message without `Operation` is also `400`;
  it used to be answered like `Health`.
- **MCP listens on `127.0.0.1` by default**, not on `localhost`, which on macOS could be the IPv6 address only. A settings file that says `localhost` keeps it. `PEPPERX_MCP_HOSTNAME` sets it.
- JSON in REST answers carries apostrophes and letters outside ASCII as they are, not as `\u0027`. Both forms mean the same to a JSON parser.
- A controller or storage node logs a warning at the start for each name in its settings file that is not a setting, and for each number out of range, with the value that it uses instead.
- Watson 8.1.2. It no longer closes a connection after a request body that was read as a stream (8.1.1): in short checks on one machine, 1 KiB uploads over REST were about 20%
  faster and 1 MiB uploads 5 to 10%. It fixes HTTP/1.1 request smuggling through trailer fields and through a `Transfer-Encoding` that does not end in `chunked`, which mattered
  behind a proxy or load balancer. And a stopped node, controller, or Warden no longer answers on a connection that a client kept open, so a node that is taken out is out at once.
- Documents say controller for a server process. The API, the settings, and the database table still say node.

### Fixed

- Snapshots of hashes, lists, sets, sorted sets, and streams could wait for each other for a database connection until every request that needed one timed out. It took a small
  `Database.MaxPoolSize` or a pool that was nearly used up. The claims of the snapshot writer have connections of their own now.

### Removed

- The shared extent directory of Durable mode. Only `convert-storage` reads it.

## [0.4.0] - 2026-12-18

PepperX 0.4.0 adds **Lua scripting and functions** (`EVAL`, `EVALSHA`, `SCRIPT`, `FCALL`, `FUNCTION`) over RESP, in
Memory and Durable mode. The design, the progress, and the evidence are in `archive/EVAL_SUPPORT_PLAN.md`.

**Upgrading:** stop every Durable node of a 0.3.0 image from before 2026-12-18 before the first 0.4.0 node starts. Migration 14 can fail
with `deadlock detected` while such a node writes, and such a node removes change-log rows that search in the newer nodes needs, so
`SKIPINITIALSCAN` indexes lose keys and `FT.INFO` `max_doc_id` becomes too low. See `docs/OPERATIONS.md`, "Upgrading to 0.4.0".

### Added

- **A Lua 5.1 interpreter** in `src/PepperX.Core/Scripting/Lua/`, vendored from
  [Lua-CSharp](https://github.com/nuskey8/Lua-CSharp) (MIT) and changed to behave like the one in Redis: syntax, libraries,
  error texts, number formatting, and `math.random`. It limits the time, memory, and call depth of a script, and a script
  cannot catch those limits. The changes are listed in that folder's `README.md`.
- **`EVAL`, `EVALSHA`, `EVAL_RO`, `EVALSHA_RO`, and `SCRIPT`** (`LOAD`, `EXISTS`, `FLUSH`, `KILL`, `HELP`) over RESP. A script
  is isolated from every other operation on what it uses, on every protocol, also inside `MULTI`. `cjson`, `cmsgpack`, `struct`,
  and `bit` are there as in Redis. Scripts may use keys that they do not declare, and other databases. In Durable mode the
  source is stored in PostgreSQL, so `EVALSHA` works on every node and after a restart; a script that is stopped is undone.
- **`FUNCTION`, `FCALL`, and `FCALL_RO`** over RESP. In Durable mode a library is stored in PostgreSQL and is known on every node at
  once. `FUNCTION DUMP` and `RESTORE` exchange libraries with Redis. Unlike in Redis, the local variables of a library do not keep
  their values between calls. Whole-node backups include the libraries (`Functions` in the restore request says what happens with
  existing ones), a metadata rebuild puts them back, and a Memory node can load them from `Resp.Scripting.FunctionDirectory`.
- `INFO errorstats` and the analytics dimension for error kinds no longer keep any first word of an error. Words that are no error code
  are counted as `OTHER`, and so are custom codes past the first 128.
- **Limits for scripts**, in `Resp.Scripting`: run time (30 s), memory for one script (64 MiB) and for the node (512 MiB),
  commands (100,000), source size, and how many run at once. `CONFIG` knows `busy-reply-threshold` and `lua-time-limit`.
  `Resp.Scripting.Enabled` false removes the commands.
- **`PEPPERX.SCRIPTCONTEXT` and `PEPPERX.SCRIPTDENIALS`**, with which a proxy such as PepperX.Warden limits what the scripts of a
  connection may do: containers, commands, channels, run time. The list of refusals ends with an entry `*` that counts those beyond
  32 different ones. See `docs/RESP_API.md`.
- **Scripts that use only their declared keys can run beside other commands** in Memory mode. This is off by default:
  `Resp.Scripting.SharedPathEnabled` turns it on. PepperX decides from the source whether a script is small and can touch nothing but
  `KEYS`; the lock scripts of redis-py and node-redlock qualify. Other scripts hold their container. See `docs/RESP_API.md`.
- **Lua scripts and functions through PepperX.Warden**, over RESP and off by default (`scripting.enabled`). A script may run the commands
  that its caller may send directly, except the `PUBSUB` subcommands and `INFO`. Each tenant has its own scripts and libraries, which go
  when the tenant is deleted or nuked. New: the resource type `Script`, the audit event `ScriptManaged`, and the audit field `details`.
  The built-in roles `Editor` and `Viewer` include `Script`. At most 8 scripts of a connection are at the node at once, so few still run
  after a permission is revoked.
- **Lua scripts and functions over REST, WebSockets, and MCP**, off by default: `Resp.Scripting.AllowOnCommandInterface` and
  `Resp.Scripting.AllowOnMcp`. Such a script reaches only the container of its request. Through PepperX.Warden they run over REST and
  WebSockets when Warden's `scripting.enabled` is on too, with the caller's permissions inside the script; over MCP Warden refuses them.
- The Warden dashboard has the script editor, the scripting settings of the node, the library list, and script snippets.
- Scripting settings in the settings API, the environment (`PEPPERX_RESP_SCRIPTING_*`), and the dashboard, which also has a script
  editor and a list of the function libraries (`GET /v1.0/admin/functions`).
- A compatibility matrix for client libraries that use Lua scripts: `tests/ScriptClientMatrix.sh`. `SUNIONCARD` accepts `APPROX`.
- `docs/SCRIPTING.md`, a guide to Lua scripts for application developers.
- **Benchmarks for Lua scripts.** `bench/scripts.sh` compares scripts with Redis 8.12.1 in Memory mode, measures what scripting costs
  ordinary commands and other clients, and counts round trips to PostgreSQL in Durable mode. See `bench/README.md`.
- SDK helpers: `EvalAsync`, `EvalShaAsync`, `FCallAsync` (C#); `eval`, `evalSha`, `fcall` (JavaScript); `eval`, `evalsha`, `fcall` (Python).
- **Script figures**: the `pepperx.script.*` metrics, one `script.execute` span for each script, the script fields of `INFO`, and
  `groupBy=scriptCommand` in analytics. None of them holds script text, keys, or arguments.

### Changed

- **Warden stores data-plane audit events in the background, in batches.** Equal events become one record with their number. Different
  ones are never merged: each has its own record, or, without room, is dropped and counted in a record of its type. The room is divided
  between tenants, refused attempts on their keys and users, administrators, and requests without a valid credential, and then between
  callers, so a flood cannot hide the records of another tenant or make it wait. Records wait in memory while the database does not take
  them, within a bound that `docs/WARDEN.md` states.
- **Warden throttles a caller that is refused too often.** After more than 100 refusals in 5 seconds (`audit.throttleRefusals`,
  `audit.throttleWindowSeconds`), its requests get `429` with `Retry-After` for 5 seconds (`audit.throttleSeconds`), without being
  evaluated or forwarded. They are counted in one `RateLimited` record per caller and throttle, never one by one;
  every request that was evaluated keeps its own record. Other keys and users of the tenant, other tenants, and valid credentials from the
  same address are not throttled. Refusals of a presigned URL count only against its use from the address that sent them.
- Warden: a failed sign-in is recorded with the existing key, user, or administrator that was tried, in its tenant. A tenant that a
  request only names is recorded as `claimed tenant` in `details`.
- Warden: tokens that are not Warden's are limited per address and then get `429`. An expired or revoked token always gets `401`. The
  sign-in limits count an IPv6 address with its /64 network.
- Warden, RESP: commands that read or write keys no longer wait for the answer to the `MULTI`, `EXEC`, or `DISCARD` before them, so a
  pipeline of transactions does not cost a round trip for each.
- **Warden: failed sign-ins no longer lock an access key or an email out everywhere.** Failures count per client address, and an email has
  a limit of its own that is ten times as high. The 0.3.0 images of 2026-12-18 have this too; see the entry there.
- Warden, RESP: a `SELECT` of the database that the connection is on already is allowed inside `MULTI`. StackExchange.Redis sends one after
  each script of a transaction, which was refused. `INFO` has an `os` line, without which Redisson misread the events of its map caches.
- Warden, RESP: `EXEC` checks every queued command again. If one is no longer permitted, nothing runs and the answer is `-EXECABORT`.
- Fewer round trips to PostgreSQL inside `MULTI`/`EXEC` in Durable mode.
- **Durable mode: scripts take less time.** With BullMQ 6.7.15, which spends most of its time in scripts, and the old and the new build
  side by side on one busy machine (7 rounds), an add took 38% less time and a remove 29% less (medians 117 to 75 ms and 91 to 76 ms;
  about 30 and 40 ms before on a less busy one). 100 relay publishes took 25% less. What changed:
  - A transaction that changes the expiry of several values writes their expiry records beside the files at once, not one after
    another. Each takes two flushes to disk. BullMQ's relay publish, which sets the expiry of four inboxes, waited 19 ms for them.
  - The file of a string that a script writes is written and flushed while the script goes on, not at its commit. A BullMQ add
    waited 6 to 8 ms at the end for the file of its job counter. Up to 16 files per script start early; a string that the script
    replaces again is removed before the commit, as before.
  - The values that a script deletes are destroyed by the node's sweeper after the reply. The reply used to wait for up to 64 of
    them; a BullMQ remove waited 4.6 ms for its job hash. They are gone for every reader at the commit, as before.
  - `INCR`, `APPEND`, and the other commands that change a string in place read the labels, tags, user metadata, and parts of the
    old value in one round trip instead of four: 5 round trips instead of 8, also outside scripts.
  - `XADD` writes the entry and the stream's counters in one round trip: 4 instead of 5. A BullMQ add has two of them.
  - A string write records its intent on its own connection while the old value is retired on the transaction's, instead of
    after it: one round trip less of waiting for each `SET`, `INCR`, and the like, in scripts and outside, except in containers
    that keep versions.
  - Each PostgreSQL connection keeps the statements it uses again prepared (up to 256), so PostgreSQL no longer parses and plans
    every statement on every use. A setting, `Database.MaxAutoPrepare`, changes the number; 0 turns it off.
- A write to a large hash with a search index indexes only what changed, in both modes.
- Memory mode: when all keys that could be evicted are in use, commands and scripts that add data wait for up to a second, without
  holding locks, before they answer `OOM`. A transaction waits for up to a second in all. Scripts that only read or delete do not wait.
- Durable mode: what a script writes counts toward `Resp.Scripting.MaxMemoryBytes` and `MaxTotalMemoryBytes` until the commit: string
  values, published messages, and about 500 to 3,000 bytes per write or deletion. Scripts in one `MULTI` share the limit. A script that
  writes more than about 50 MiB of strings stops with the memory error and is undone. Use several scripts, or raise `MaxMemoryBytes`.
- Durable mode: `FLUSHDB` and `FLUSHALL` need no memory per key. They reply once the keys are deleted: after 10 to 20 seconds per million
  keys, up to twice that on a busy machine. Files are then removed in the background, which takes about four minutes per million keys or
  longer. Containers with versions manage 700 to 1,000 keys a second.
- Durable mode: after a large flush, the background removal no longer reads all deleted rows again for every batch. `docs/OPERATIONS.md`
  explains why some commands can be slower for a few seconds after such a flush.
- Durable: `RENAME`, `RENAMENX`, and `MOVE` onto a key that has expired but was not removed yet no longer fail with `23505`.
- Memory mode: an index whose `FT.CREATE` ran inside `MULTI` before any other search command now follows later writes and flushes.
- Durable search: `SKIPINITIALSCAN` indexes keep their keys when the database is dumped and restored into another PostgreSQL cluster.
- Durable search (also in the 0.3.0 images of 2026-12-18): a write that began before `FT.CREATE` and committed after it is now found on every node. Before, it
  could stay at its old value in search until written again. The change log is written when a transaction commits, so `FT.CREATE` no
  longer waits for transactions of other containers or databases. Each change is applied once, also while transactions are open elsewhere
  on the PostgreSQL server, so `FT.INFO` `max_doc_id` is the same on every node and no longer grows by itself; `hash_indexing_failures`
  counts the documents that fail now. A field coming due during a search no longer removes the whole document. `SKIPINITIALSCAN` is
  honoured on every node: such an index holds only keys written after it was created, also after `EXPIRE`, `PERSIST` or `HPERSIST` of
  older keys. Writes in `REPEATABLE READ` or `SERIALIZABLE` transactions are not missed. `FLUSHDB` writes no search changes for a
  container without an index (100,000 hashes: about 1.2 s, was 1.7 to 2.1 s). `FT.CREATE` reads only the keys its prefixes cover. The
  `HDEL` that empties a hash and `HPERSIST` take no `max_doc_id`, as in Redis. `FT.ALIASADD`, `FT.ALIASUPDATE` and `FT.ALIASDEL` can no
  longer be lost to a concurrent reload of the index list.
- Restoring strings from a backup into another container copies their files, so it takes more time and disk space.
- Durable mode: deleting a value over RESP no longer waits for its readers, and large transactions and vector sets use less memory.
- Durable nodes check idle PostgreSQL notification connections every 15 seconds, so one that was dropped silently is replaced within about
  a minute.
- Request history stores the SHA-1 and the size of a script instead of its source, keys, and arguments.
- Command and transaction requests, and MCP tool arguments, that give a JSON property twice (also in another letter case) are refused.
- **Durable mode: most reads no longer write to PostgreSQL.** A read of at most `Cluster.LeaseFreeReadMaxBytes` (default 256 KiB), or a
  range of that size, copies the bytes into memory and takes no read lease, so it costs one indexed lookup instead of a lookup, a lease
  insert, and a lease delete. Reads of hashes, lists, and other structured values never take a lease. Larger reads stream under a lease
  as before, so a delete still never destroys a file that a reader is streaming. Set the value to 0 for the old behavior. The new
  `pepperx_object_read_leases` counter shows how many reads took a lease.

### Security

- **PepperX.Warden: a caller could run a command that Warden had not authorized.** A REST `/command` or `/transaction` body with two
  property names that differ only in case, such as `"Command":"GET","command":"SET"`, was authorized as one command and run by the
  node as the other. A Viewer could write, and an Editor could empty a container. Warden now refuses such JSON on REST, WebSocket, and
  MCP. Names inside user data (tags, user metadata, object bodies, structured values) may still differ in case only.
  0.3.0 images from before 2026-12-17 are affected.
- **PepperX.Warden: the MCP event stream (`GET /events`)** could be attached to the session of another principal whose session ID was
  known, with a disguised name of the query parameter. Warden forwards only the session that it has checked.
- **PepperX.Warden: WebSocket messages that Warden cannot read**, sent by a system administrator without a tenant, are refused. They used
  to be forwarded. MCP messages with a repeated property get `-32600`; before, they gave an internal error or closed the connection.
- **PepperX.Warden, RESP: a client that sent more behind a blocking command and then hung up was not noticed.** What it had sent ran when
  the wait ended, in the database it had selected, and its node connection stayed open. Warden now ends the session, and none of it runs,
  also when the client leaves in a later wait of the same pipeline. 0.3.0 has this fault.
- **PepperX.Warden: one tenant could take all of a node's parallel requests**, for example with downloads that its clients do not read, and
  other tenants' requests timed out. A tenant may now have at most half of `backend.maxParallelRequests` under way over REST, S3, and MCP
  over HTTP; a further request of it waits up to 2 seconds, then gets `429`, over S3 `503 SlowDown`. `backend.tenantShare` sets the share
  as a fraction, a number of requests, or 0 for no limit. With the default, two tenants together can still use every request; a smaller
  share, such as 0.25, prevents that. 0.3.0 has this fault.
- **PepperX.Warden: one tenant could cut all tenants off from a node by aborting uploads.** After five such uploads in a row Warden sent
  the node nothing for up to 5 minutes, on every surface, and answered `502`. Now only the health checks take a node out of rotation.
  0.3.0 images from before 2026-12-18 have this fault.

### Fixed

- **Durable mode: the last change of a list, hash, set, sorted set, or stream could miss its file on disk for good.** That happened when
  the change began before the previous snapshot of the value was recorded, for example after waiting for a lock or at the end of a long
  script. The database was right, but rebuilding it from the files lost that change. Every change is seen now, and migration 17 finds
  the values that missed one, so that their files are written again. Since 0.2.0.
- **Durable mode: a crash of PostgreSQL in the middle of writes could leave files that were never committed**, and a rebuild from files
  took them for values. The node now removes them as soon as PostgreSQL answers again. When the node goes down together with PostgreSQL,
  such files can still remain.
- **One command of a script could use far more memory or time than the limits of the script**, such as `SRANDMEMBER key -50000000`,
  `MGET` with one large key many times, `TS.RANGE ... EMPTY`, `RESTORE` of a compressed value, or a search. Such a command is stopped
  now while it builds its result. In Memory mode it has then changed nothing, or finishes; a time series write goes back.
- `TS.RANGE` and its relatives with `EMPTY` make at most 67,108,864 empty rows for one series, and random-member commands refuse a count
  below -1,073,741,823, also outside scripts. Such commands could use all memory of the node.
- The `FILTER` of an index has a memory limit for each document: 64 MiB plus 16 times the size of the fields that it reads. A document
  that needs more is an indexing failure in `FT.INFO`.
- Durable mode refuses the `FT` commands that change indexes, aliases, dictionaries, or settings in a script or `MULTI`, because a script
  that stops could not undo them.
- Memory mode keeps the chunks of a time series as RedisTimeSeries does, so series with late writes and deletes answer like Redis.
- A pattern in a JSON path that backtracks for too long no longer keeps a thread busy.
- **A WebSocket client that sent requests and did not read the responses could use all memory of the node.** The node now works on at
  most `Websocket.MaxConcurrentRequests` (32) requests of a connection at once, and reads no more from it until one is finished.
  Earlier releases have the fault.
- **Clients that did not read the replies of their scripts could use all memory of the node.** A reply counted as script memory only until it
  was in the connection's output buffer. Now the replies of 16 KiB or more that clients have not read yet may together take as much
  as `Resp.Scripting.MaxTotalMemoryBytes`, apart from the memory of running scripts, over RESP, REST, and WebSockets. Nobody is closed
  under that limit. Over it, the slowest clients are closed first, then the slowest of the tenant that holds the most. `INFO memory` shows
  `script_unread_reply_bytes` and `script_unread_replies_closed`. A long reply over REST ends with `Connection: close`.
- **Warden, RESP: `AUTH` waited for ever when the node took the connection and never answered.** After 15 seconds the client now gets an
  error. The 0.3.0 images of 2026-12-18 have this too.
- **Settings files are saved durably.** The node's `pepperx.json` and Warden's `warden.json` were rewritten in place, so a crash during a
  save could leave an empty or truncated file; Warden's holds the generated keys that encrypt its tokens and stored secrets. Both are now
  written to a temporary file, flushed, renamed over the old one, and the directory is flushed. A file that is bind-mounted into a
  container cannot be renamed over, so it is rewritten in place and flushed. Warden's generated administrator password file is written the
  same way, owner-only from the start.
- Durable mode: a connection to PostgreSQL that failed to close after a commit cost the reply, and could run a command such as `INCR` twice.
- **Strings that were restored from a backup were missing after `rehydrate --mode Rebuild`.** 0.3.0 images from before 2026-12-18 have
  this fault. Strings that were restored with them become safe when they are restored again.
- In a versioned container, a rebuild could make a newer version current instead of the restored one.
- A rebuild from files no longer restores deleted hashes, lists, and other structured values that only a backup keeps.
- **RESP connections that were open when their container was deleted kept using the deleted container**, through whichever protocol and on
  whichever node it was deleted: every write failed, and reads returned nil. They now use the new container, also in `MULTI` and scripts.
  Blocked commands go on waiting in the new container, and `EXEC` returns nil when the container of a watched key was deleted. Assigning
  or clearing a container's RESP database index moves open connections too.
- **Memory mode: a `PUT` with `If-Match` beside `INCR` or `MULTI` could overwrite a newer value**, and a `GET` could return a new body with the
  old ETag and size.
- **Warden: when several connections selected a new database at the same moment, some got `NOPERM`** and stayed in the old one. They now wait
  until it is created.
- **Warden: a drain closed RESP connections while commands that it had read were unanswered.** It answers them first.
- Warden: a WebSocket reply whose data has keys that differ in letter case only is delivered. 0.3.0 refuses it.
- Warden: a tenant delete that fails no longer enables a tenant that someone else disabled meanwhile.
- `INCRBYFLOAT` and `HINCRBYFLOAT` add in decimal, keep 64-bit integers exact, and never store an exponent.
- Memory mode: `SCAN`, `HSCAN`, `SSCAN`, and `ZSCAN` honor `COUNT` for small collections, and their cursors fit in 32 bits. `BZMOVE` from a key
  to itself returns at once.
- **Durable mode: a command or `MULTI` that was only waiting for its locks could fail with `ERR 40P01: deadlock detected`.** It is tried again.
- `LSET` and `LINDEX` look at the key before the index, and score bounds and `SORT ... ALPHA` without `STORE` end at a NUL, as in Redis.
- **Memory mode: `MULTI` with `RENAME` or time series writes could lose the compaction rules** of linked series when it raced with changes to
  them.
- **Memory mode: REST and S3 writes ignored the lock that a container-wide operation holds**, so an update could be lost. They
  now respect it. Two faults of that lock are fixed as well: a canceled writer could let two holders in at once, and steady
  writers could keep readers waiting.
- **Durable mode: some object operations could interleave with `MULTI`/`EXEC`**: deletes, creates without overwrite, tag and
  metadata updates, and the expiry sweeper. The fix is complete once every node is upgraded.
- **Durable mode: a transaction published the events of string writes after all its other events.** Notifications now follow the
  order of the commands.
- A transaction that was undone no longer leaves the expiry file of its `EXPIRE` behind.
- `RESTORE` refuses a compressed value whose stated length is impossible before it reserves memory for it.
- An unexpected error of a command that `EXEC` runs after the transaction, such as `CONFIG`, is answered in its place. It used to replace
  the replies of the whole `EXEC`, although the other commands had been applied.
- **Warden dashboard, Govern > Access > Users**: the note that points a system administrator to System > Administrators, added
  in 0.3.0, never appeared.

### Tests

- `LuaConformanceSuite` compares the interpreter with Redis, and `LuaLimitsSuite` runs 133 scripts that try to escape the
  limits, plus random changes to real scripts (`LUA_FUZZ_SECONDS` sets how long).
- `RespScriptSuite` compares the script commands with Redis in both modes. BullMQ, node-redlock, and redis-py's `Lock` run in the
  external client tests (`tests/script-clients`, `tests/redis-py/locks.py`).
- A corpus of 655 Redis scripts from 11 client libraries, and 968 Lua language probes with the answers of Redis 8.12.1 on
  x86-64 and arm64, in `src/Test.Shared/Fixtures/scripting/`. The tools that rebuild them are in `tests/scripting/`.

## [0.3.0] - 2026-12-13

PepperX 0.3.0 adds three things. **Object versioning** keeps the earlier versions of a container's objects: an
overwrite, or a command that changes a hash, list, or other structured value, keeps the old value as a noncurrent
version and a delete leaves a delete marker, on every protocol, with S3's versioning and lifecycle operations for the
AWS CLI and SDKs and retention settings to bound the history. It is off by default and turned on per container
(`docs/VERSIONING.md`). **PepperX.Warden** is an optional server that puts multi-tenant authentication,
authorization, and audit in front of PepperX on every protocol, with its own dashboard and Docker stack. PepperX
without Warden stays a supported, unauthenticated deployment.

The third is **S3 that behaves like Amazon S3** for the clients people actually run. `GetObject` streams an object
of any size instead of buffering it. `If-Match`, `If-None-Match`, and the date conditions work on reads (`304`,
`412`) and on writes, so a cache revalidates and two writers can compare and swap. `Content-MD5` and the flexible
checksums current SDKs send by default are verified as the body arrives, stored, and returned. Objects keep
`x-amz-meta-*` user metadata and their content headers, on every protocol. Buckets can be addressed virtual-hosted
style under a base domain, and a node with `S3.AllowAnonymous` false verifies presigned URLs, browser POST uploads,
and the chunk and trailer signatures of streamed uploads. Warden does all of it for every tenant. The AWS CLI, boto3,
the AWS SDK for JavaScript v3, rclone, s3cmd, and the MinIO client run against a Memory node, a Durable node, and
Warden, and AWSSDK.S3 runs in the test suites. See `docs/S3_API.md`.

**If you own an S3 client, four answers changed on purpose** (details under Changed): `DeleteObject` of a missing key
is `204`, not `404`; a header that asks for a guarantee PepperX does not give (KMS or customer-key encryption, object
lock, a storage class other than `STANDARD`, a website redirect) is refused instead of ignored; an upload without a
checksum gets CRC64NVME, which `S3.DefaultChecksumAlgorithm: None` turns off; and an ACL other than the owner's full
control is `400 AccessControlListNotSupported`. A container that never turns versioning on behaves as before
otherwise.

The 0.3.0 images were first published on 2026-12-11 and republished on 2026-12-13 with the S3 work and schema
migration 9; the version number did not change. The fixes of 2026-12-16 (S3Server 8.6.0, `S3.BehindWarden`, headers in
presigned URLs, and the others that come with them) are part of 0.3.0 too, and the images were republished with them on
that date. A second publication later the same day brought the durability work (schema migration 10) and the fix for
Durable nodes that crashed under their first load (under Fixed). The images were published again on 2026-12-17, twice, with security fixes for
PepperX.Warden (first entries under Security) and a fix for nodes that could stop answering, without a settings or schema change.
Everyone who runs Warden should pull them. They were republished a third time on 2026-12-18 with fixes for Durable mode: rebuilds from
files, large flushes, and search (first entries under Fixed), and for PepperX.Warden (first entries under Security). These images change the schema (migrations 14 to 17), so stop every
Durable node before you start one on them. If you run earlier images, pull again and read the upgrade notes. The
release is alpha.

### Upgrade notes

- **Schema migration 8 ("Object versioning") runs at startup**, in one transaction, on the first 0.3.0 node to
  start; the others find it applied. It adds the versioning state, retention settings, and version counters to
  `containers`, `version_id`, `version_seq`, `is_delete_marker`, and `noncurrent_since_utc` to `extents`, and
  `include_versions` to `backups`. Every
  existing container is unversioned and every existing object is version `null`. Adding `version_seq` fills it for
  every existing row, so the first start on a large database takes longer.
- **Schema migration 9 ("Object attributes") runs at startup** too, right after migration 8, on the first node to
  start. It only adds columns and tables, so it is quick, and existing objects read with the new fields (user
  metadata, content headers, checksum, part layout) empty.
- **Schema migration 10 ("Container counter slots") runs at startup** after migration 9. It adds one table and is
  quick. A container's object and byte counts are now its own columns plus the sum of its rows in
  `container_counters`, so SQL of your own that reads the columns of `containers` sees only part of the count; read
  it through the API instead. **Upgrade all nodes together:** a node without migration 10 that keeps running against
  the upgraded database reports wrong counts.
- **Schema migrations 14 ("Search changes logged at commit"), 15 ("Search changes: indexing writes, any isolation, flushes"), and 16
  ("Search changes: marks that survive a move to another cluster") run at startup** with the images of 2026-12-18. They change columns of
  the search tables and replace the triggers that log
  changes for search. **Stop every Durable node first.** A node of the new images that starts while an older node writes can exit with
  `deadlock detected`; nothing is changed then, and it starts once the older nodes are stopped.
- **Schema migration 17 ("Values whose last change missed their snapshot") runs at startup** with the same images. It marks the hashes,
  lists, and other structured values whose file on disk lacks the last change, and the nodes then write those files again.
- **`schema_migrations` goes from 10 to 14. That is intended**: 11 to 13 belong to 0.4.0, which adds them when it opens the database.
- **Do not run an earlier 0.3.0 image on the database after migrations 14 to 17.** It starts, and reads and writes data and ordinary
  search indexes correctly, but it removes change-log rows that the new images need: `SKIPINITIALSCAN` indexes lose keys, and
  `FT.INFO` `max_doc_id` becomes too low. If it happened, stop the older nodes and create the affected indexes again.
- **Search indexes created by earlier images keep working.** Their `max_doc_id` is still counted by each node on its own; create
  the index again to get the same figure on every node.
- **PostgreSQL connections:** a node now opens up to 1.25 times `Database.MaxPoolSize` (125 by default), because
  write intents have a small pool of their own. Check `max_connections` if you run your own PostgreSQL.
- **Deployed the 0.3.0 images published on 2026-12-11?** Pull the republished `v0.3.0` images. The first node to
  start on them runs migration 9; migration 8 is already applied.
- **Upgrade all Durable nodes together.** Stop every node, then start every node on the new images. Do not run 0.2.0
  and 0.3.0 nodes against the same database: a 0.2.0 node does not know versions or delete markers, and would serve
  a noncurrent version or a deleted key as current. The same holds between the two 0.3.0 publications: a node on the
  2026-12-11 image that updates an object's tags or metadata drops the object's user metadata, content headers, and
  checksum. From 0.1.x, the first node runs migrations 7, 8, and 9 together; read the 0.2.0 upgrade notes as well.
- **Memory mode needs no migration.** A Memory node keeps nothing across a restart, so it simply starts on the new
  image.
- **There is no downgrade**, to 0.2.0 or to the 2026-12-11 images. Copy the PostgreSQL and extent volumes before
  upgrading. See `docker/README.md`, "Upgrading a Durable stack to 0.3.0".
- **Settings files need no changes, except on nodes behind Warden** (`S3.BehindWarden`, below).
  `Storage.VersionRetentionSweepIntervalSeconds` defaults to 300, and the new S3 settings default to the behavior described above: `S3.DefaultChecksumAlgorithm` `Crc64Nvme`,
  `S3.VerifyChunkSignatures` `true`, `S3.AttestEncryptionAtRest` `false`, `S3.BaseDomains` and `S3.CorsOrigins`
  empty, and `Storage.MaxUserMetadataBytes` 2048.
- **Warden needs 0.3.0 nodes.** The nodes behind Warden must run PepperX 0.3.0 or later; run Warden and its nodes on
  images from the same publication. For browser POST uploads through Warden, each node must set
  `S3.BehindWarden` to `true` and list Warden's addresses in `S3.TrustedProxies` (the Docker stack's
  `docker/warden/node.json` does both).
- **Behind Warden: upgrade Warden before its nodes or together with them, and set `S3.BehindWarden` to `true`** (or
  `PEPPERX_S3_BEHIND_WARDEN=true`) on every node behind it. Without the setting a node refuses browser POST uploads
  that Warden verified. A new node without it behind an older Warden would also read `x-amz-copy-source` from a
  presigned URL's query, which an older Warden forwards unchecked, so a tenant could copy from another tenant's bucket.
  `docker/warden/node.json` sets it; copy the line into your own file.
- **JavaScript v3 presigned uploads may now get `400 BadDigest`.** By default the SDK puts the CRC32 of an empty body in
  a presigned `PutObject` URL, and the node now verifies it, as Amazon S3 does. Create the client that presigns with
  `requestChecksumCalculation: "WHEN_REQUIRED"`.
- S3 clients that matched on `EntityTooLarge` for a long key or too many tags now see `KeyTooLongError` and
  `InvalidTag`.

### Added

#### PepperX server

- **Object versioning (Durable and Memory).** Off by default and turned on per container, following Amazon S3's
  model: `Unversioned`, `Enabled`, or `Suspended`, never back to `Unversioned`, with 32-character, time-ordered
  version IDs. See `docs/VERSIONING.md`. A versioned container keeps every overwritten string as a noncurrent
  version and adds a delete marker on every delete without a version ID: service deletes, RESP `DEL`,
  `UNLINK`, `GETDEL`, the source of `RENAME`, `RENAMENX`, and `MOVE`, `FLUSHDB`, `FLUSHALL`, and TTL expiry (sweeper
  and lazy). Structured values (hashes, lists, sets, sorted sets, streams, JSON, the probabilistic types, time
  series, and vector sets) keep every version too: each command that changes one keeps a copy of the whole value as
  it was (one version per command, each command inside `MULTI`/`EXEC` its own; a command that does not bump the
  key's `WATCH` counter makes none), and replace and every delete path keep the prior value behind the marker. Field
  and member TTLs and expiry, `EXPIRE`/`PERSIST`, stream consumer-group commands, and tag, label, and metadata
  changes make no version. A version includes a stream's consumer groups and a time series' rules; rules on a
  noncurrent series never fire, and noncurrent versions are never indexed by search. A structured version reads by
  version ID as the same envelope a current read returns (S3, REST, WebSockets, MCP), can be an S3 `CopyObject`
  source, and can be restored. The cost is a copy of the whole value per changing command (O(value size)), and
  `RENAME` and `MOVE` copy in a versioned container (O(n)); keep large or busy structured values in unversioned
  containers or set retention. In Memory mode the copies count against `MaxMemoryBytes` and, under `noeviction`, a
  command whose copy does not fit is refused with OOM. Permanent deletes by version ID promote the next newest
  version (a marker stays a marker); version reads take read leases; version listings page in key byte order, newest
  first, with prefix, delimiter, and markers. Suspended containers write the `null` version. Metadata updates keep
  the current version's ID; a noncurrent version's labels and tags can be changed by version ID. Containers count
  `NoncurrentVersionCount`, `NoncurrentBytes`, and `DeleteMarkerCount` (also in `/v1.0/admin/stats`). In Memory
  mode versions count against `MaxMemoryBytes`, and eviction removes noncurrent versions, oldest first, before
  current keys. Unversioned containers behave as before.
- **Version retention.** A new background service applies each container's `NoncurrentVersionExpirationDays`
  (from when a version became noncurrent), `NewerNoncurrentVersions`, and `ExpiredObjectDeleteMarkerCleanup` every
  `Storage.VersionRetentionSweepIntervalSeconds` (default 300; `PEPPERX_VERSION_RETENTION_SWEEP_INTERVAL_SECONDS`), in
  both modes; in Durable mode one node runs each pass.
- **Backups with versions.** `IncludeVersions` on a backup captures noncurrent versions and delete markers, and a
  restore replays each key's history in order, keeping version IDs, noncurrent structured versions included (each
  backed up as a snapshot file that records its version ID). Backups and container manifests carry the
  versioning state and retention settings, extent file headers record the version ID, and rehydrate rebuilds
  noncurrent string versions from their files. Rehydrate does not recover noncurrent structured versions (they live
  in the database): for a key with no current row it rebuilds only the newest structured snapshot; as with delete
  markers, the rest need a backup taken with `IncludeVersions`.
- **Object versioning on REST, WebSockets, and MCP.** REST: `GET`/`PUT /v1.0/containers/{c}/versioning`
  (`{ State }`; returning a versioned container to `Unversioned` is `400 InvalidVersioningTransition`),
  `GET`/`PUT /v1.0/containers/{c}/retention` (null clears, out of range is `400`), `GET /v1.0/containers/{c}/versions`
  and `POST .../versions/enumerate` (one page of versions and delete markers), and
  `POST .../object/restore?key=&versionId=` (`{ Key, SourceVersionId, VersionId }`). `versionId` on object `GET`,
  `HEAD`, `DELETE`, and the metadata routes (`null` names the null version); an unknown version is
  `404 NoSuchVersion` and a delete marker read `405 MethodNotAllowed` with `x-pepperx-delete-marker: true`. A metadata
  update with `versionId` changes that version; a noncurrent version takes labels and tags only. Writes and reads
  answer `x-pepperx-version-id`, which CORS exposes to browsers with `x-pepperx-delete-marker`, and container records
  carry the versioning state and counters. WebSockets:
  `ContainerVersioningRead`, `ContainerVersioningUpdate`, `ContainerRetentionRead`, `ContainerRetentionUpdate`,
  `ObjectVersionList`, `ObjectVersionRestore`, and an envelope `VersionId` on `ObjectRead`, `ObjectReadMetadata`,
  `ObjectUpdateMetadata`, and `ObjectDelete`
  (whose result is now the delete result). MCP: `pepperx_container_set_versioning`,
  `pepperx_container_set_retention`, `pepperx_object_versions`, `pepperx_object_restore_version` (33 tools), and
  `versionId` on `pepperx_object_read`, `pepperx_object_read_metadata`, `pepperx_object_update_metadata`, and
  `pepperx_object_delete`. An unversioned
  container behaves as before; every object is version `null`. See the "Versioning" sections of
  `docs/REST_API.md`, `docs/WEBSOCKETS_API.md`, and `docs/MCP_API.md`.
- **S3 object versioning and the lifecycle subset.** `GetBucketVersioning` and `PutBucketVersioning` (`Enabled` and
  `Suspended`; a return to unversioned is `IllegalVersioningConfigurationException`, `MfaDelete` is `501`).
  `GetObject`, `HeadObject`, `DeleteObject`, and object tagging take `versionId` (a noncurrent version's tags change
  in place), and `CopyObject` and
  `UploadPartCopy` copy from a source version; `PutObject`, `CopyObject`, `CompleteMultipartUpload`, `GetObject`,
  `HeadObject`, and `DeleteObject` reply with `x-amz-version-id`. Deletes in a versioned bucket leave delete markers
  (`404` or `405` with `x-amz-delete-marker`), `DeleteObjects` reports `VersionId`, `DeleteMarker`, and
  `DeleteMarkerVersionId`, and `ListObjects` leaves out keys whose latest version is a marker. `ListObjectVersions`
  takes `prefix`, `delimiter`, `key-marker`, `version-id-marker`, `max-keys`, and `encoding-type=url`.
  `GetBucketLifecycleConfiguration`, `PutBucketLifecycleConfiguration`, and `DeleteBucketLifecycle` take
  whole-bucket rules made of `NoncurrentVersionExpiration`, `Expiration/ExpiredObjectDeleteMarker`, and
  `AbortIncompleteMultipartUpload`, mapped onto the container's retention settings and multipart expiry; any other
  rule element is `501` naming it. See `docs/S3_API.md`.
- **Versioning in analytics, telemetry, and Grafana.** The versioning operations are named in analytics on every
  protocol (S3 `GetBucketVersioning`, `PutBucketVersioning`, `ListObjectVersions`,
  `GetBucketLifecycleConfiguration`, `PutBucketLifecycleConfiguration`, `DeleteBucketLifecycle`, and the REST routes,
  WebSocket operations, and MCP tools). New per-container analytics gauges `ContainerNoncurrentVersions`,
  `ContainerNoncurrentBytes`, and `ContainerDeleteMarkers`, sampled only for containers that hold any. New counters
  `pepperx_versioning_versions_created`, `pepperx_versioning_delete_markers_created`,
  `pepperx_versioning_versions_deleted_permanently`, and `pepperx_versioning_versions_removed_by_retention`, labelled
  by the container's versioning state only. `PepperX - S3` and `PepperX - Overview` gain a Versioning row. See
  `docs/ANALYTICS.md` and `docs/TELEMETRY.md`.
- **`PEPPERX.SELECT <container>` (RESP).** Selects a container by name for the connection, the way `SELECT n`
  selects `resp<n>`, with no limit on the number of containers (`Resp.DatabaseCount` applies only to `SELECT`). The
  container is created the first time a command uses it, and the name must follow the container naming rules.
  `CLIENT INFO` and `CLIENT LIST` add `container=<name>` while a name is selected. `MULTI`, `WATCH`, blocking
  commands, and keyspace notifications work as they do after `SELECT`. Listed by `COMMAND` as `pepperx.select`.
  See `docs/RESP_API.md`.
- **Container enumeration by name list.** `POST /v1.0/containers/enumerate` takes `Names`, up to 1000 exact
  container names, and returns only those containers, with paging, ordering, and the other filters working as
  usual; names that match no container are skipped. `GET /v1.0/containers` takes the same list as `names=a,b,c`,
  the WebSocket `ContainerList` and `ContainerEnumerate` operations take `Names`, and the MCP
  `pepperx_container_list` and `pepperx_container_enumerate` tools take `names`. More than 1000 names is a `400`.
- **Container filters on analytics and backups.** Every `/v1.0/admin/analytics/*` view takes `containers`, up to
  1000 container names (comma-separated on REST, an array or comma-joined string over the WebSocket `Analytics`
  operation and the MCP `pepperx_analytics` tool), and answers for those containers only: series, breakdown,
  histogram, slow requests, and top keys from the per-container rows, gauges for the per-container gauges, the live
  view's multipart upload list, and the catalog's container list. A list that matches no existing container answers
  empty (`200`) for every grouping, measure, and filter. Combinations the per-container rows cannot answer (grouping
  by operation, command family, status class, status code, client, or error kind, the `operation` filter,
  `excludeStatus`, and histogram measures other than `total`) are a `400` with a container filter, and the single
  `container` filter grouped by status code, client, or error kind is a `400` instead of a node-wide answer.
  `GET /v1.0/backups` takes `containers=a,b,c`, the new `POST /v1.0/backups/enumerate` takes the same query as a
  JSON body (`MaxResults`, `ContinuationToken`, `Container`, `Containers`), and the WebSocket `BackupList` operation
  and MCP `pepperx_backup_list` tool take `Containers` and `containers`. More than 1000 names is a `400`. In
  Durable mode the filters run in SQL. Without a filter, every route answers as before.
- **Trusted forwarded client addresses on HTTP.** `Rest.TrustedProxies`, `S3.TrustedProxies`,
  `Websocket.TrustedProxies`, and `Mcp.HttpTrustedProxies` (addresses or CIDR ranges, IPv4 and IPv6; environment
  `PEPPERX_REST_TRUSTED_PROXIES`, `PEPPERX_S3_TRUSTED_PROXIES`, `PEPPERX_WS_TRUSTED_PROXIES`,
  `PEPPERX_MCP_HTTP_TRUSTED_PROXIES`). From a trusted peer, `X-Forwarded-For` sets the client address in request
  history and on analytics slow requests. The lists are empty by default, and a node without them ignores the
  header as before. See `docs/HIGH_AVAILABILITY.md`, "Forwarded client addresses on HTTP".
- **Command catalog in PepperX.Core.** `PepperX.Core.DataTypes.DataTypeCommandCatalog` lists every command PepperX
  accepts over RESP, with arity, flags, ACL categories, key specs, and subcommands, so a library can classify a
  command (read-only or write, container-wide, blocking, key positions) without PepperX.Server. `TryGet` and
  `TryResolve` ignore case and do not allocate. The RESP command table (`RespCommandTable`, `RespCommandSpec`,
  `RespKeySpec`), the list of server commands (`RespServerCommandNames`), and the embedded Redis `COMMAND INFO` and
  `COMMAND DOCS` captures moved from PepperX.Server to `PepperX.Core.Resp`; `RespCommandSpec` gains `CommandFlags`
  and `IsReadOnly`. No behavior change for PepperX.
- Objects can now store their own user metadata, standard content headers (`Content-Disposition`, `Content-Encoding`,
  `Content-Language`, `Cache-Control`, `Expires`), a checksum (algorithm, value, and type), and, for multipart
  uploads, their part layout. S3, REST, WebSockets, and MCP set and return them (below). Each version keeps its own
  fields. They survive metadata and tag updates, `RENAME`, `MOVE`, and `COPY`, backups (including `IncludeVersions`),
  rehydration, and a restart. An S3 `CopyObject` or a version restore keeps the user metadata, content headers, and a
  full-object checksum, but not the part layout. User metadata is limited to `Storage.MaxUserMetadataBytes` (default
  2048, maximum 8192; `PEPPERX_MAX_USER_METADATA_BYTES`), counted as Amazon S3 counts it. Names starting with
  `pepperx-` are reserved.
- S3: `Content-MD5` is verified on every operation that carries a body (`PutObject`, `UploadPart`,
  `CompleteMultipartUpload`, `DeleteObjects`, object and bucket tagging, `PutBucketVersioning`,
  `PutBucketLifecycleConfiguration`, and `CreateBucket`), directly and through Warden. A malformed value is
  `400 InvalidDigest` and a digest that does not match the body is `400 BadDigest`; either way nothing is stored or
  changed. Uploads are hashed as they stream, so a large `PutObject` is checked without buffering. The header stays
  optional. See `docs/S3_API.md`.
- S3: flexible checksums on `PutObject`. A CRC32, CRC32C, CRC64NVME, SHA1, or SHA256 checksum sent in an
  `x-amz-checksum-*` header or as an `aws-chunked` trailer (what current AWS SDKs and the AWS CLI send by default) is
  verified as the body streams: a mismatch is `400 BadDigest` with Amazon S3's message and stores nothing, and a
  malformed or conflicting checksum request is `400 InvalidRequest`. The checksum is stored, returned by `PutObject`
  (`x-amz-checksum-<algorithm>`, `x-amz-checksum-type: FULL_OBJECT`), and returned by `GetObject` and `HeadObject`
  with `x-amz-checksum-mode: ENABLED` for a whole-object read, so SDKs validate downloads. An upload without a
  checksum gets CRC64NVME, as Amazon S3 does; the new `S3.DefaultChecksumAlgorithm` (`Crc64Nvme` or `None`,
  `PEPPERX_S3_DEFAULT_CHECKSUM_ALGORITHM`) turns that off. `CopyObject` keeps the source's checksum or computes the
  one `x-amz-checksum-algorithm` names, and reports it in `CopyObjectResult`. A structured value's checksum is
  verified but not stored. Through Warden the checksum headers must be signed, and the CORS preflight allows and
  exposes them. A ranged read returns no checksum, as Amazon S3 does, so SDKs do not fail their validation of a range.
  See `docs/S3_API.md`.
- S3: multipart checksums. `CreateMultipartUpload` records `x-amz-checksum-algorithm` and `x-amz-checksum-type`
  (`COMPOSITE`, or `FULL_OBJECT` for CRC32, CRC32C, and CRC64NVME; CRC64NVME is always `FULL_OBJECT`) and returns
  them. `UploadPart` verifies each part's checksum (`400 BadDigest` on a mismatch), computes one when none is sent,
  stores it, and returns it; `UploadPartCopy` computes it into `CopyPartResult`, and `ListParts` reports it.
  `CompleteMultipartUpload` checks the part checksums the request lists (`400 InvalidPart` on a mismatch, and the
  upload stays open) and stores the object's checksum: for `COMPOSITE` the checksum of the part checksums with `-N`,
  for `FULL_OBJECT` the part CRCs combined into the CRC of the whole object, which SDKs validate on download.
  `HeadObject` and `GetObject` return it, and with `partNumber` they return the part's own checksum. An upload without
  an algorithm gets the default CRC64NVME, as does a multipart upload completed over REST (previously neither got a
  checksum). `aws s3 cp`, AWSSDK.S3 `TransferUtility`, boto3 `upload_file`, and the JavaScript v3 `Upload` helper
  upload and validate at their defaults and with an algorithm forced. Through Warden the headers pass through, and the
  CORS preflight allows `x-amz-checksum-type` and exposes `x-amz-checksum-algorithm`. See `docs/S3_API.md`.
- REST, WebSockets, and MCP read and write the user metadata and content headers of a string. A raw REST `PUT` stores
  `Content-Disposition`, `Content-Encoding`, `Content-Language`, `Cache-Control`, and `Expires`, and user metadata
  from `x-pepperx-user-<name>` headers; `GET` and `HEAD` return them. The JSON write (`POST /object`, WebSocket
  `ObjectWrite`, MCP `pepperx_object_write`) takes `UserMetadata`, `ContentDisposition`, `ContentEncoding`,
  `ContentLanguage`, `CacheControl`, and `ExpiresHeader`. Object metadata on every protocol returns them with the
  checksum (`ChecksumAlgorithm`, `ChecksumValue`, `ChecksumType`) and `PartCount`, each version its own. A structured
  value refuses them (`400`). The exception is the `Cache-Control` and `Expires` request headers, which Postman,
  Newman, and browsers send on their own: a structured write ignores them, on S3 too. User metadata over the limit is
  `413 TooLarge`, and OpenAPI and the MCP tool schemas document the new headers and fields. A RESP `SET`, `MSET`, or
  `BITOP` over a string starts with no user metadata or content headers.
- S3: `PutObject`, `CreateMultipartUpload`, and `CopyObject` with `x-amz-metadata-directive: REPLACE` store
  `x-amz-meta-*` user metadata and the `Cache-Control`, `Content-Disposition`, `Content-Encoding`, `Content-Language`,
  and `Expires` headers, and `GetObject` and `HeadObject` return them (of the version asked for), so `rclone
  --metadata` and `s3cmd --preserve` keep modification times and attributes. `CopyObject` with `COPY` keeps the
  source's. The `response-content-type`, `-content-language`, `-expires`, `-cache-control`, `-content-disposition`,
  and `-content-encoding` query parameters override the response headers on `GetObject` and `HeadObject`, so a
  presigned link can download under a chosen file name. Over the limit is `400 MetadataTooLarge`; a structured value
  takes none of these headers (`400 InvalidArgument` naming the header). Through Warden they pass through, and the
  headers and each `x-amz-meta-*` name are exposed to browser scripts. Previously the headers were accepted and
  dropped, and the overrides ignored.
- S3: `GetBucketAcl`, `PutBucketAcl`, `GetObjectAcl`, `PutObjectAcl`, `GetBucketOwnershipControls`, and
  `PutBucketOwnershipControls`, which used to answer `501 NotImplemented`. Every bucket reports what it is: Object
  Ownership `BucketOwnerEnforced`, ACLs disabled, the owner with `FULL_CONTROL`. An ACL that says the same (`private`,
  `bucket-owner-full-control`, or an owner-only policy) is accepted and changes nothing. Anything else is now refused
  with `400 AccessControlListNotSupported`, including `x-amz-acl` and `x-amz-grant-*` on `PutObject`, `CopyObject`,
  `CreateMultipartUpload`, and `CreateBucket`, which used to be accepted and ignored; a refused write stores nothing.
  Through Warden, every owner in a response (ACLs, `ListObjects`, `ListObjectVersions`, and the multipart listings) is
  the tenant GUID and tenant name instead of `pepperx`. See `docs/S3_API.md`.
- S3: a node with `S3.AllowAnonymous` false verifies presigned URLs against its static credential pair, so URLs made
  by `aws s3 presign` and the AWS SDKs work instead of getting `403`. Signature Version 4 presigned URLs follow
  Warden's rules (valid from `X-Amz-Date`, less 15 minutes of clock skew, for `X-Amz-Expires` seconds, at most 7
  days); an expired one gets `403 AccessDenied` ("Request has expired."), a tampered one or one signed with another
  secret `403 SignatureDoesNotMatch`. Signature Version 2 query signing (`AWSAccessKeyId`, `Expires`, `Signature`,
  what boto3 makes by default for a custom endpoint) was already verified and still is; a SigV2 URL with a
  `response-*` override (for example `response-content-disposition`) is now accepted (it was
  `403 SignatureDoesNotMatch`). With `S3.AllowAnonymous`
  true (the default) nothing changes. See `docs/S3_API.md`.
- S3: conditional reads. `GetObject` (whole, ranged, or of a `versionId`) and `HeadObject` evaluate `If-Match`,
  `If-None-Match`, `If-Modified-Since`, and `If-Unmodified-Since` in RFC 9110 order with Amazon S3's precedence, before
  reading the object or checking the range: a matching `If-None-Match` or an unmodified `If-Modified-Since` is
  `304 Not Modified` with `ETag` and `Last-Modified` and no body, and a failed `If-Match` or `If-Unmodified-Since` is
  `412 PreconditionFailed` naming the condition. A structured value compares the ETag of its rendered envelope. So a
  cache or an SDK revalidating an object gets `304` instead of the whole body again. The headers pass through Warden,
  whose CORS preflight now allows them. In analytics a `304` is a success and a `412` a client error with the error
  kind `PreconditionFailed`. Previously the headers were ignored. An `If-Modified-Since` (or
  `x-amz-copy-source-if-modified-since`) later than the server's clock is ignored, as Amazon S3 does. See
  `docs/S3_API.md`, Conditional reads.
- REST: conditional reads, as on S3. `GET` and `HEAD` of an object (current or a `versionId`, whole or with `Range`)
  now send `ETag` (the value S3 reports: the content MD5, a multipart object's `digest-N`, or for a structured value
  the MD5 of the JSON body) and `Last-Modified` (the time of the last write), and evaluate `If-Match`,
  `If-None-Match`, `If-Modified-Since`, and `If-Unmodified-Since` with the evaluator S3 uses: `304 Not Modified` with
  the validators and no body, or `412` with the JSON error body and the new error `PreconditionFailed` (no body on
  `HEAD`). In analytics a REST `304` is a success, and REST errors now carry their `Error` as the error kind
  (`groupBy=errorKind`), so a `412` is a client error of kind `PreconditionFailed`. The C#, JavaScript, and Python SDKs
  expose the two validators on REST read results (`ETag` and `LastModifiedUtc`, `etag` and `lastModifiedUtc`, `etag`
  and `last_modified_utc`) and know the `PreconditionFailed` error. See `docs/REST_API.md`, Conditional reads.
- S3: virtual-hosted-style addressing (`{bucket}.s3.example.com/{key}`), the SDKs' default for Amazon S3. Set the new
  `S3.BaseDomains` (default empty; `PEPPERX_S3_BASE_DOMAINS`, comma-separated) to the host names under which a request
  names its bucket in the host; any other host, the base domain itself, and IP addresses stay path-style, so both
  styles work on one listener. With no base domains nothing changes. The `Location` of `CompleteMultipartUpload` and
  the `Resource` of an error follow the request's style, and presigned URLs (Signature Version 4 and 2) work in both.
  Through Warden, `DataPlane.S3Protocol.BaseDomains` (`PEPPERX_WARDEN_S3_BASE_DOMAINS`) lists domains shared by every
  tenant, and a tenant's own `s3BaseDomain` works too: Warden checks the signature against the host the client signed,
  then forwards path-style with the bucket's backend name, so the nodes need no configuration. The deployment provides
  a wildcard DNS name and, for TLS, a wildcard certificate. `tests/AwsCliTest.sh` and `.bat` take `--virtual-host`,
  and the boto3 and JavaScript scripts `--addressing virtual`. See "Virtual-hosted-style addressing" in
  `docs/S3_API.md`.
- S3: a node with `S3.AllowAnonymous` false now verifies the chunk signatures of signed streaming uploads
  (`STREAMING-AWS4-HMAC-SHA256-PAYLOAD`, what AWSSDK.S3 sends with checksums off) and also the trailer signature of
  `STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER` (AWSSDK.S3 at its defaults), chunk by chunk as the body streams, on
  `PutObject` and `UploadPart`. A chunk or trailer changed after signing, or a missing chunk or trailer signature, is
  `403 SignatureDoesNotMatch` and stores nothing, so a trailing checksum now protects against tampering too.
  `S3.VerifyChunkSignatures` (default `true`, `PEPPERX_S3_VERIFY_CHUNK_SIGNATURES`) turns it off. Every other signed
  streaming body (`PutObjectTagging`, `PutBucketTagging`, `DeleteObjects`, `CompleteMultipartUpload`, `CreateBucket`,
  and the ACL, ownership, lifecycle, and versioning writes) has its chunk signatures verified before the operation
  runs. Through Warden, Warden verifies them (Warden, below). See "Chunk and trailer signatures" in `docs/S3_API.md`.
- S3: part-aware reads. `GetObject?partNumber=N` and `HeadObject?partNumber=N` answer with part `N` of an object
  completed by `CompleteMultipartUpload`: `206 Partial Content`, the part's bytes and length, `Content-Range` against
  the whole object, `x-amz-mp-parts-count`, and the whole object's `ETag`, so part-based downloaders (the AWS SDK for
  Java v2 transfer manager, AWSSDK.S3 `TransferUtility` with `MultipartDownloadType.PART`, `aws s3api get-object
  --part-number`) fetch an object by its upload boundaries. A single-part object answers `partNumber=1` with the
  whole object; a part past the last is `416 InvalidPartNumber`; `partNumber` with a `Range` header is
  `400 InvalidRequest`. `versionId`, the conditional headers (evaluated first, against the whole object), and the
  `response-*` overrides combine with it. Through Warden a part read stays `Object:Read`, and `Content-Range` and
  `x-amz-mp-parts-count` are exposed to browser scripts. Previously `partNumber` was ignored and the whole object was
  returned. A multipart object completed before this release has no recorded layout and reads as one part. See
  "Reading by part" in `docs/S3_API.md`.
- S3: conditional writes. `PutObject`, `CompleteMultipartUpload`, and `CopyObject` (destination) take
  `If-None-Match: *` and `If-Match`, and `DeleteObject` takes `If-Match`, as Amazon S3 does: a condition that does
  not hold is `412 PreconditionFailed` (with `<Condition>`), `If-Match` on a key with no current object is
  `404 NoSuchKey`, and a write whose key changed between the check and the commit is `409 ConditionalRequestConflict`.
  The condition is checked again under the key lock as the write commits, in Durable mode across every node of a
  cluster and in Memory mode, so of concurrent `If-None-Match: *` writers exactly one wins and an `If-Match` loop is a
  compare-and-swap. A multipart upload is checked at completion (a `412` leaves it open). REST `PUT` and `POST` on
  `/object` take the same headers with the same results (`412 PreconditionFailed`, a new REST error, `409 Conflict`,
  `404`). Previously the headers were ignored and the write always happened. See `docs/S3_API.md`, Conditional writes.
- S3: browser-based POST uploads (`PostObject`, the "presigned POST" of boto3's `generate_presigned_post`, the
  JavaScript SDK's `createPresignedPost`, and the .NET SDK's `CreatePresignedPostAsync`). A `multipart/form-data`
  `POST /{bucket}` stores the file under the form's `key` (with `${filename}` replaced by the file's base name), with
  its `Content-Type`, content headers, `x-amz-meta-*` user metadata, `tagging`, and checksum, and answers per
  `success_action_redirect` (`303`) or `success_action_status` (`200`, `201` with a `PostResponse`, or the default
  `204`). The policy is always enforced as Amazon S3 enforces it (expiration; `eq`, `starts-with`, and
  `content-length-range` conditions; every field covered), its signature verified when `S3.AllowAnonymous` is false;
  violations are `403 AccessDenied`, `400 EntityTooLarge`, `400 EntityTooSmall`, or `400 InvalidPolicyDocument`, and
  store nothing. An `acl` field and refused headers sent as fields follow `PutObject`'s rules; a structured value's
  envelope type is refused. Through Warden the form's Signature Version 4 is verified with the credential
  `x-amz-credential` names, the upload is authorized as `Object:Update` and audited as `PostObject`, the policy is
  evaluated against the bucket name the client used, and answers carry the frontend bucket name; the form is read
  within `DataPlane.S3Protocol.DeleteObjectsBodyLimitBytes` (4 MiB by default). The node must set
  `S3.BehindWarden` and list Warden in `S3.TrustedProxies`, since it skips its own policy check only on Warden's `x-pepperx-post-policy-verified` header
  from a trusted address. Previously a form upload was `501 NotImplemented`. A form refused while its file is still
  arriving is answered after the node reads and discards up to 64 MiB or 5 seconds of the rest, so a client that sends
  the whole form before reading sees the `400` instead of a connection reset. A page using `fetch` needs CORS, which
  Warden answers and a node answers with `S3.CorsOrigins` (below). See `docs/S3_API.md`, Browser-based POST uploads.
- S3: CORS on a node's S3 listener with the new optional `S3.CorsOrigins` setting (default empty;
  `PEPPERX_S3_CORS_ORIGINS`, comma-separated), so a browser page on a listed origin (or any origin with `*`) can call
  a node directly, as it calls Amazon S3, including `fetch` POST uploads. A preflight (`OPTIONS` with `Origin` and
  `Access-Control-Request-Method`) is answered `200` without authentication when the origin is listed, the method is
  `GET`, `PUT`, `POST`, `DELETE`, or `HEAD`, and the requested headers are S3 request headers (`Authorization`,
  `Content-*`, `x-amz-*`, `If-*`, `Range`, and the rest); any other preflight is `403 AccessForbidden` with Amazon S3's
  "CORSResponse: This CORS request is not allowed" message and no CORS headers. Every other answer to a listed
  origin, errors included, carries `Access-Control-Allow-Origin`, `Vary: Origin`, and `Access-Control-Expose-Headers`
  (`ETag`, `x-amz-version-id`, the checksum headers, `x-amz-request-id`, `Content-Range`, `Last-Modified`, the
  object's `x-amz-meta-*` names, and more); the preflight's `Access-Control-Max-Age` is 600. Each entry must be `*` or
  `scheme://host[:port]`, checked at startup. With the setting empty the listener sends no CORS, as before. The rules
  and header lists are shared with Warden (`PepperX.Core.S3.S3Cors`), whose S3 preflight now also allows `Range`,
  `x-amz-expected-bucket-owner`, `x-amz-tagging`, `x-amz-acl`, and the JavaScript SDK's `amz-sdk-*` headers when it
  names none, and exposes `Last-Modified`, `x-amz-id-2`, `Accept-Ranges`, `x-amz-expiration`,
  `x-amz-bucket-region`, `x-amz-server-side-encryption`, and `Location`. See `docs/S3_API.md`, Browser access (CORS).
- Telemetry: S3 outcome counters, so an operator can see from Grafana whether clients hit conditional failures,
  integrity failures, or refused headers. On a node: `pepperx.s3.requests` (by operation, status class, with `304` as
  its own `not_modified` class, and how the request authenticated: `signed`, `presigned`, `post_policy`,
  `anonymous`), `pepperx.s3.conditional_requests` (`passed`, `not_modified`, `precondition_failed`, `conflict`,
  `error`), `pepperx.s3.checksums` (flexible checksums and `Content-MD5` by algorithm: `verified`, `computed`,
  `mismatch`, `invalid`), `pepperx.s3.chunk_signatures` (`verified`, `failed`), `pepperx.s3.refused_headers` (by
  header family: `sse_c`, `sse_kms`, `encryption`, `storage_class`, `object_lock`, `website_redirect`,
  `expected_bucket_owner`, `acl`, `object_ownership`), and `pepperx.s3.bytes.sent` / `pepperx.s3.bytes.received`
  by operation. They count every answered request, refusals made before an operation runs included, and carry no
  bucket, key, or client label. `s3 <Operation>` spans gain `pepperx.s3.condition`, `pepperx.s3.checksum.algorithm`,
  `pepperx.s3.checksum.outcome`, `pepperx.s3.part_number`, and `pepperx.s3.error_code`. Warden counts the same from
  the proxy as `warden_s3_requests_total`, `warden_s3_conditional_requests_total`, `warden_s3_checksums_total` (the
  node's verdict, read from its answer), and `warden_s3_refused_headers_total` (with `refused_by` `warden` or
  `node`). `PepperX - S3` gains an "Integrity and Conditional Requests" row (conditional failure rate and outcomes,
  checksum algorithms in use, integrity failures, bytes streamed by `GetObject`, refused headers, status classes, and
  authentication), and `PepperX.Warden - Protocols` an "S3 outcomes" row. Analytics now record the error kind of a
  refusal made before the operation runs (`InvalidStorageClass`, `NotImplemented`, `AccessControlListNotSupported`,
  `BadDigest`, `InvalidDigest`), which used to be recorded without one. See `docs/TELEMETRY.md` and
  `docs/ANALYTICS.md`.
- REST: `GET /v1.0/admin/settings` returns an `S3` block (region, anonymous access, base domains, CORS origins, default
  checksum, chunk signature verification, encryption attestation, user metadata limit), and `PUT /v1.0/admin/settings`
  accepts `S3BaseDomains` (restart), `S3DefaultChecksumAlgorithm`, `S3VerifyChunkSignatures`,
  `S3AttestEncryptionAtRest`, and `MaxUserMetadataBytes` (live). The multipart upload listing returns each upload's
  `ChecksumAlgorithm` and `ChecksumType`, and the part listing each part's `Checksum`.
- `S3.BehindWarden` (default `false`), and `PEPPERX_S3_BEHIND_WARDEN`, `PEPPERX_S3_ALLOW_ANONYMOUS`,
  `PEPPERX_S3_STATIC_ACCESS_KEY`, and `PEPPERX_S3_STATIC_SECRET_KEY`. The two switches stop the node when the value is
  not a boolean.
- A REST multipart completion returns `VersionId` and the `x-pepperx-version-id` header.
- A node that requires signed S3 requests but still has the default secret logs a warning at startup.
- The OpenAPI document describes `If-Match` and `If-None-Match` on `POST /object`, with `404`, `409`, and `412`.

#### PepperX.Warden

- **A new server, `PepperX.Warden`** (projects `src/PepperX.Warden.Core` and `src/PepperX.Warden.Server`), built on
  `SwitchboardApplicationProxy` 7.3.1. It loads `warden.json` (path from `PEPPERX_WARDEN_SETTINGS_FILE`) with
  `PEPPERX_WARDEN_*` environment overrides, refuses missing or all-zero token and secret keys, serves anonymous
  `GET /v1.0/api/health` and `GET /v1.0/api/ready` on the management port (9000) and the REST data port, and drains
  on SIGINT or SIGTERM. See `docs/WARDEN.md` and `docs/WARDEN_REST_API.md`.
- **Database.** Warden stores its records in SQLite (default), MySQL 8.4, PostgreSQL, or SQL Server 2022, with
  handwritten SQL per provider, versioned migrations that several replicas can run at once, and a `database` health
  check. `database.maxPoolSize` (default 100, from 1 to 1000) caps the PostgreSQL, MySQL, and SQL Server pools.
- **Identity.** Accounts, tenants, administrators, users, credentials, sessions, roles, permissions, and role
  assignments, with tenant isolation on every method, cascading deletes, PBKDF2-SHA256 passwords, and credential
  secrets encrypted with AES-256-GCM and shown once. Tenant names are unique, ignoring case: a create or rename to a
  name another tenant has is `409 Conflict` (tenants that already shared a name are left as they are, with a
  warning and a `ConfigurationWarning` audit record at every start).
- **First run.** Warden creates a protected default account, a protected default tenant with ID `default`, and a
  protected system administrator, `admin@pepperx` with password `password`. These are public development defaults:
  Warden logs a warning when it creates the administrator with the default password. Setting
  `bootstrap.administratorPassword` (or `PEPPERX_WARDEN_BOOTSTRAP_PASSWORD`) to an empty string generates a password
  into `bootstrap.passwordFile` instead, never into the log. Once a node is healthy, one replica also puts an
  example container, `example`, in the default tenant, holding `hello.txt` (`text/plain`), which explains how to
  fetch it over REST and S3. It is seeded once, with retries and without blocking startup, audited as a system
  `ContainerProvisioned` event, and never created again once deleted; an upgraded database gets it only if its
  default tenant has no containers. `bootstrap.exampleData` (`PEPPERX_WARDEN_BOOTSTRAP_EXAMPLE_DATA=false`) turns it
  off.
- **Authentication.** Session tokens (AES-256-GCM, key rotation through `Auth.PreviousTokenEncryptionKeys`) issued by
  `POST /v1.0/token` for users, administrators, and credentials, with refresh, validation, details, logout, and
  `GET /v1.0/whoami` on the management port and the REST data port. Direct access keys, signed requests
  (HMAC-SHA256 with replay protection shared by every replica), and administrator API keys (`x-api-key`,
  management port only). One scheme per request, tenant hints that must agree, failed-attempt rate limits with
  `Retry-After` (`429 TooManyRequests`), and passwords and secret keys refused without TLS unless
  `Security.AllowSecretsWithoutTls`. Each replica caches the access keys that authenticated recently for
  `auth.keyCacheSeconds` (default 30, 0 to 300, 0 turns it off); a hit still checks the secret or signature, the
  expiry, and authorization, and any authorization change evicts it.
- **Authorization.** Eight built-in roles (TenantAdmin, SecurityAdmin, Auditor, ContainerAdmin, Editor, Viewer,
  TenantMember, Custom) seeded with stable IDs on every start; built-in roles can be cloned into editable tenant
  roles. An evaluator applies the administrator, `IsAdmin`, and `IsTenantAdmin` bypasses, then tenant and
  resource-scoped RBAC with explicit deny winning and an owner ceiling on credentials. An operation scope map
  classifies every PepperX REST route, S3 operation, WebSocket operation, MCP tool, and RESP command; anything
  unmapped is refused and never forwarded. Effective permissions are cached and invalidated through per-tenant
  version counters polled every second.
- **Accounting.** Audit records for every authentication, session, identity, RBAC, authorization, settings, and
  container event, with request, correlation, and trace IDs, including `SessionExpired`, `CredentialUsed` (at most
  one per credential per `Audit.CredentialUsedIntervalSeconds`), and `ConfigurationWarning` for insecure settings.
  A failed sign-in records the access key or email it attempted (never a password, secret, signature, token, or
  API key), in the credential's tenant when the key names one. Request history on all four databases with redacted
  headers, URLs, and JSON bodies, a bounded write queue that drops (and counts) instead of blocking, hourly pruning,
  data-plane bodies off by default, and health and readiness probes left out unless
  `RequestHistory.CaptureHealthChecks`. Metrics, stage spans, and (with `Telemetry.EnableLogs`) log lines are
  exported over OTLP.
- **Container namespace.** Each tenant names its own containers; Warden maps each frontend name to a `wx-` backend
  container, so two tenants can use the same name. A reconciler finishes or rolls back interrupted creates and
  deletes and reports orphans without deleting backend data. A tenant's `SELECT n` maps to its own `resp<n>`, or to
  the container set with `PUT /v1.0/containers/{c}/resp-index`. Administrators can adopt an existing backend
  container and release a mapping without deleting data.
- **Six data planes**, on PepperX's own ports so clients only add credentials, each refusing anything it cannot
  classify:
  - **REST (8000).** Container names are rewritten in the path, query, body, and copy source, and back in replies,
    error text included. Warden answers container create, delete, list, and `resp-index` itself, and narrows search,
    analytics, and backups to the caller's containers. An unknown route is `404 NotFound`; a route the caller may not
    use is `403`.
  - **S3 (8001).** AWS Signature Version 4 in the `Authorization` header or presigned (up to 7 days), with the tenant
    found from the access key, the credential's regions (`us-west-1` by default), and 15 minutes of clock skew.
    Path-style, or virtual-hosted under a shared or tenant base domain (Added, PepperX server). Buckets are the
    tenant's frontend containers. An operation PepperX does not implement is `501 NotImplemented`, audited and never
    forwarded. Keys with `.` or `..` path segments are refused.
  - **WebSockets (8002).** The upgrade is authenticated with the usual headers or an `access_token` query parameter;
    every message is classified and authorized, names are rewritten both ways, and pushed events are confined to the
    containers the subscription may read. Closes with 4401 when the credentials stop authenticating, 4403 after
    `DataPlane.WebsocketProtocol.CloseAfterDenials` denials, and 1009 above the message limit (128 MiB).
  - **MCP over HTTP (8003).** `MCP-Session-Id` is bound to its principal and tenant (404 for anyone else), every
    JSON-RPC message is classified, tool arguments are rewritten, `tools/list` shows only the tools the caller may
    call, and streamed replies are rewritten event by event. A session's node is shared between replicas through the
    shared state store.
  - **MCP over TCP (8004).** Both PepperX framings; the first request must be `warden/authenticate` (`-32040` until
    then, and the connection closes after 30 seconds without it).
  - **RESP (6379).** `AUTH <token>`, `AUTH <accessKey> <secretKey>`, and `HELLO 3 AUTH`; every command authorized
    (`-NOPERM` and an audit record on denial), `SELECT n` and `PEPPERX.SELECT` resolved through the namespace, pub/sub
    channels prefixed per tenant, and server-wide commands answered by Warden itself for tenants. `MOVE`,
    `COPY ... DB`, and `SWAPDB` are refused for tenants, and `FLUSHALL` is for system administrators only.
- **High availability.** Replicas share failed-login limits, MCP session routes, and invalidations through the
  reserved `wx-system-state` container on the nodes (`SharedState.Enabled`), falling back to per-replica state with a
  degraded readiness check. Singleton jobs run on one replica at a time through database leases. Nodes are found by
  DNS (`Backend.NodeHostname`) or listed in `Backend.Nodes` (name, host, and per-surface ports).
  `Backend.ConnectTimeoutMs` (2000) makes a stopped node fail fast so the request is retried on another, and
  `Backend.MaxTcpConnections` (10000) caps RESP and MCP over TCP connections per node. Readiness reports ready only
  once Switchboard sees a healthy node on every enabled surface.
- **Proxy routes and rolling restarts.** For system administrators, `GET /v1.0/proxy/nodes` and
  `GET /v1.0/proxy/instances`, and `POST /v1.0/proxy/nodes/{nodeId}/drain` and `/undrain`. A drain is recorded as a
  lease so every replica applies it, closes the node's WebSockets with 1001 at the `Shutdown.DrainTimeoutMs`
  deadline, and is audited. `docker/warden/rolling-restart.sh` drains, restarts, and undrains every node, then every
  replica, one at a time (`--dry-run`, `--force`, `WAIT_TCP=1`).
- **Listener TLS.** The management port and every data-plane listener take a PFX file and password, or a PEM
  certificate and private key (`ssl`, `pfxCertificateFile`, `pfxCertificatePassword`, `pemCertificateFile`,
  `pemPrivateKeyFile`). A listener with `ssl` and no usable certificate stops startup with a message naming the
  setting.
- **Management API.** Accounts, administrators, tenants, users, credentials (secret shown once, rotation),
  sessions, roles (built-in, clone), permissions, assignments, credential scopes, audit, request history, the
  container registry and reconcile findings, settings, and restart, with OpenAPI at `/openapi.json` and CORS from
  `Management.CorsOrigins`. Deleting a tenant that still has containers is `409 TenantHasContainers`.
  `DELETE /v1.0/tenants/{tenantGuid}/nuke` (system administrators; `confirm` must equal the tenant ID) deletes the
  tenant, its backend containers, and everything it owns; it is resumable (`503 TenantNukeIncomplete`), not
  idempotent. `DELETE /v1.0/tenants/{tenantGuid}/users/{userGuid}/nuke` does the same for one user. Only a system
  administrator may set `IsAdmin` or change a user that has it; a tenant administrator may set `IsTenantAdmin` in
  its own tenant; nobody may delete or nuke themselves.
- **Benchmark.** `Test.Performance --mode warden` and `bench/warden.sh` measure what Warden costs on the Docker stack
  against one node, a vanilla Switchboard, one replica, and the whole stack. The first results are summarized in
  `docs/WARDEN.md`.
- **Object version permission.** A new `ObjectVersion` resource type: permanently deleting an object version (REST,
  WebSocket, and MCP deletes with a version ID, S3 `DeleteObject?versionId`, and S3 `DeleteObjects` whose body names
  a `VersionId`) needs `ObjectVersion:Delete`, which only `TenantAdmin` and `ContainerAdmin` hold. The versioning,
  retention, lifecycle, version-list, and restore routes, operations, and tools have scope-map rows; Warden reads
  `DeleteObjects` bodies (bounded by `dataPlane.s3Protocol.deleteObjectsBodyLimitBytes`) and forwards them unchanged;
  `ListVersionsResult` names the frontend bucket; permanent deletes are audited as `ObjectVersionDeleted` with their
  version IDs.
- Warden: chunk and trailer signatures of signed streaming S3 uploads (`STREAMING-AWS4-HMAC-SHA256-PAYLOAD` and
  `-TRAILER`, what AWSSDK.S3 sends over HTTP) are verified as Warden forwards the body, with the credential's signing
  key, through a Switchboard 7.3.0 request body filter. Each chunk is held at Warden until its signature verifies and
  only then passed to the node, so the node never receives a byte of a chunk that fails. A chunk or trailer changed
  after signing, a missing chunk or trailer signature, a trailer on the untrailered mode, or a signed streaming mode on
  a presigned request is `403 SignatureDoesNotMatch` (naming the chunk, audited, with Warden's CORS headers); the
  upstream request is aborted, so nothing is stored and an existing object or a recorded part is left as it was. A
  body that ends before its terminal chunk is `400 IncompleteBody`. The held bytes count against
  `dataPlane.hookBufferBudgetBytes` (`503 SlowDown` with `Retry-After` when it is spent; a single chunk over 64 MiB is
  `400 InvalidArgument`). `STREAMING-UNSIGNED-PAYLOAD-TRAILER` uploads are forwarded as before, the node checking
  their trailing checksum. `dataPlane.s3Protocol.verifyChunkSignatures` (default `true`,
  `PEPPERX_WARDEN_S3_VERIFY_CHUNK_SIGNATURES`, live through `PUT /v1.0/settings`) set to `false` checks only the seed
  signature. New counter `warden_s3_chunk_signatures_total` (`operation`, `outcome`: `verified`, `failed`), shown in
  the "S3 outcomes" row of `PepperX.Warden - Protocols`. See "Through Warden" in `docs/S3_API.md`.
- Warden: `dataPlane.s3Protocol.postObjectEnabled` (default `true`; `PEPPERX_WARDEN_S3_POST_OBJECT_ENABLED`). Set to
  `false`, Warden refuses browser form uploads with `403 AccessDenied` and an audit record, before anything is
  forwarded. See `docs/WARDEN.md`.
- Warden: the audit lists (`GET /v1.0/audit`, `GET /v1.0/tenants/{tenantGuid}/audit`) take `protocol`, `requestType`,
  and `statusCode` filters, and `AuditQuery` takes `requestType` and `statusCode`. See `docs/WARDEN_REST_API.md`.
- Warden: the management OpenAPI document describes the settings: `GET /v1.0/settings` answers, and `PUT` takes, the
  `WardenSettings` schema, whose `dataPlane.s3Protocol` is `S3Options` with each field described (base domains, POST
  uploads, chunk-signature verification, regions, limits).

#### Dashboards

- **The Warden dashboard** (`dashboard/warden`, image `pepperx-warden-dashboard`), started from a copy of
  `dashboard/`. Sign-in with email and password (and an optional tenant) or an access key; a sidebar of ten entries
  with tabs that hides what the role cannot open; a tenant switcher; Home with health, request KPIs, an activity
  chart, recent denials, and links to Grafana, Prometheus, and Tempo; request history; an API Explorer driven by
  `/openapi.json`; every administration page (tenant and user nuke, the admin flag rules, a credential owner picker
  that searches the tenant's users, the one-time secret dialog); Proxy (node drain and resume, replicas); Server and
  Settings; and PepperX's container, object, upload, search, query, backup, analytics, and capacity views through
  Warden's REST data plane, with Clients and node settings for system administrators. A setup wizard, a replayable
  tour, and strings in six locales with two pseudo-locales and `npm run i18n:check`.
- **Object versioning (both dashboards).** A container's detail has a Versioning section with the state, Enable and
  Suspend (enabling asks for confirmation, since it cannot be undone), the retention form, and the noncurrent
  version, noncurrent byte, and delete marker counts. The objects view has a "Show versions" toggle that lists every
  version and delete marker, with Undelete for deleted keys, and each object has a Versions drawer with Download,
  Restore as current, and Delete permanently; a structured version also offers View, which shows its JSON
  envelope, and downloads as the envelope. Capacity shows versions and markers per container, and the backup
  dialog has "Include all versions". The Warden dashboard hides or disables each action the user's role does not
  allow.
- **Multi-select delete on tables (both dashboards).** Tables of deletable records have a checkbox column with a
  select-all for the page, a bar with the count, "Delete selected", and "Clear selection", a confirmation that names
  the count, and a list of the rows that could not be deleted and why (they stay selected). Protected rows (the
  system tenant, protected administrators, built-in roles, the caller itself, the caller's own session) cannot be
  selected, and a caller who may not delete gets no checkboxes.
- **Longer time ranges.** The Analytics range picker offers "Last 90 days" in both dashboards (sent as `fromUtc`,
  `toUtc`, and `bucketMinutes=360`, since the node's `range` stops at `month`). The Warden dashboard's Home and
  Request history offer "Last 60 days" in 6-hour buckets, matching the Docker stack's 60-day request history; the
  PepperX dashboard's keep four presets, since a node keeps 30 days of request history by default.
- **Navigation in sections with tabs.** The PepperX dashboard's sidebar has five entries (Home, Data, Analytics,
  API Explorer, Node), with Containers, Objects, Uploads, Search, Query, and Backups as tabs of Data and Capacity,
  Connect, and Settings as tabs of Node. Each tab has its own URL, and the old URLs redirect.
- Node dashboard: the S3 fields of an object. The object details show its checksum (algorithm, value, and
  `FULL_OBJECT` or `COMPOSITE`), part count, content headers, and user metadata under the `x-amz-meta-` names S3
  clients see (an RFC 2047 value is shown decoded). The upload dialog sets `Content-Disposition`, `Cache-Control`,
  `Content-Encoding`, `Content-Language`, `Expires`, and user metadata rows, checked as the node checks them
  (header-name characters, the reserved `pepperx-` prefix, duplicates, `Storage.MaxUserMetadataBytes`). The Uploads
  view shows each upload's checksum algorithm and type and each part's checksum. Settings has an S3 card for
  `S3.BaseDomains`, `S3.DefaultChecksumAlgorithm`, `S3.VerifyChunkSignatures`, `S3.AttestEncryptionAtRest`, and
  `Storage.MaxUserMetadataBytes`. The Connect page has S3 snippets (AWS CLI, boto3, JavaScript v3, AWSSDK.S3) that use
  virtual-hosted addressing when base domains are set and cover checksums and presigned downloads. Analytics shows
  `304` as a success.
- Warden dashboard: Data > Connect shows the active tenant's S3 endpoints through Warden (path-style, and
  virtual-hosted for the tenant's `s3BaseDomain` and each shared base domain) with copy-paste snippets for the AWS CLI,
  boto3, the AWS SDK for JavaScript v3, and AWSSDK.S3, each with a presigned URL and a presigned POST; the same opens
  from a new "S3 connection" action on a tenant (with its base domain) and on a credential (with its access key). The
  Tenants table has an S3 endpoint column. System > Settings has an S3 card for `dataPlane.s3Protocol`: shared base
  domains one per line (with hints for entries the server will refuse or normalize), POST uploads, and the rest, each
  with help linking `docs/S3_API.md`, and a live switch for chunk-signature verification (`verifyChunkSignatures`). The Audit
  page filters by protocol, request type (labelled with the S3 operations audited under it), and status code (labelled
  with the S3 error codes), and Request history suggests the S3 statuses. The dashboard image reads `WARDEN_S3_URL`
  (default `http://127.0.0.1:8001`) for the snippets.

#### SDKs

- **PepperX.Warden support in the C#, JavaScript, and Python SDKs.** An optional authentication setting: a fixed
  bearer or `x-token`, a managed session (email and password or credential exchange, refreshed before expiry),
  direct access keys, or signed requests matching Warden's signer (shared vectors in
  `sdk/fixtures/auth/signing-vectors.json`). The WebSocket clients send the same headers or `access_token`. Each SDK
  adds a `WardenManagementClient` (Python also `AsyncWardenManagementClient`) over every management route, with list,
  enumerate, and all-pages helpers, `WardenException` or `WardenError` carrying the server's code and request ID, a
  `Forbidden` error type, and a live suite against a self-started node and Warden. Warden's camelCase enums are read
  as typed values in any case (C#: the `PepperX.Sdk.Warden` enums, an unknown value reads as null; Python: the
  `Warden*` enums, including the new `WardenAuthScheme`, `WardenAuthenticationResult`, and
  `WardenAuthorizationResult`, an unknown value stays the raw string). Compare with enum members, not strings.
- **Object versioning in the C#, JavaScript, and Python SDKs.** The REST clients read and set a container's
  versioning state and retention, list versions one page at a time (`GET .../versions` or `POST .../versions/enumerate`)
  or across pages with a helper that follows `NextKeyMarker` and `NextVersionIdMarker`, take a version ID on object
  reads, metadata, `HEAD`, metadata updates, and deletes, restore a version, and return a delete result (version ID,
  delete marker created or removed) read from `x-pepperx-version-id` and `x-pepperx-delete-marker`. The WebSocket
  clients add the six versioning operations, `VersionId` on `ObjectRead`, `ObjectReadMetadata`, and `ObjectDelete`, and
  the full delete result including `PromotedVersionId`. The container, object metadata, write, and read models carry
  the versioning fields, backups take `IncludeVersions`, `InvalidVersioningTransition`, `NoSuchVersion`, and
  `MethodNotAllowed` are typed errors (with a version ID, an unknown version raises instead of reading as missing), and
  the Warden enums add the `ObjectVersion` resource type and the `ObjectVersionDeleted` audit event. Each SDK has a
  versioning example and unit tests; its live versioning tests run with `PEPPERX_VERSIONING=1` and include reading
  an older version of a hash as its envelope. The Python `read_object` result carries `value_type`, `version`, and
  `member_count` from the response headers, as the C# and JavaScript results do.
- SDKs (C#, JavaScript, Python): object metadata and read results carry user metadata, `Content-Disposition`,
  `Content-Encoding`, `Content-Language`, `Cache-Control`, `Expires` (`ExpiresHeader`), the checksum (algorithm,
  value, type), and the part count, over REST and WebSockets; writes take the user metadata and content headers
  (REST sends them as headers, or as the JSON write when a value is not US-ASCII) and REST writes take `If-None-Match:
  *` and `If-Match` for create-only writes and compare and swap. REST reads take `If-None-Match`,
  `If-Modified-Since`, `If-Match`, and `If-Unmodified-Since`, and a `304` is a read result marked not modified. New
  typed errors for `412 PreconditionFailed` and for a `409` on a conditional write (C# `PreconditionFailedException`
  and `ConditionalWriteConflictException`; `PreconditionFailedError` and `ConditionalWriteConflictError` in JavaScript
  and Python). A condition on a WebSocket write, `If-None-Match` other than `*`, or a condition with no-overwrite is
  refused before anything is sent. The Python REST client now returns an object's bytes as stored when its
  `Content-Encoding` is `gzip` or another encoding httpx would decode. The Warden management clients read and update
  `dataPlane.s3Protocol` as a typed object, list the environment-overridden settings, expose a refused field's name,
  and filter audit records by `protocol`, `requestType`, and `statusCode` (the C# audit list no longer refuses
  `Protocol` and `SessionId`). Each SDK has a "Using S3" README section and an S3 example with its language's AWS
  SDK (`dotnet run --project src/Sdk.ConsoleApp -- s3`, `node examples/s3.mjs`, `python examples/s3.py`), run by
  its tests against a node and through Warden, path-style and virtual-hosted; the AWS SDKs are test and example
  dependencies only. The shared fixtures add object, Warden, and S3 analytics samples (`ObjectReadPart`,
  `ObjectExistsPart`, the names of refused requests). No package version changed. See `sdk/README.md`.

#### Docker

- **The Warden stack, `docker/compose.warden.yaml`.** An edge Switchboard (the only service that publishes ports, with
  `PreserveHost` so signatures survive and a 2-second connect timeout), `WARDEN_REPLICAS` Warden replicas (45-second
  stop grace period), `WARDEN_NODES` PepperX nodes that publish nothing, PostgreSQL with the `pepperx`, `warden`, and
  `edge` databases, the Warden dashboard, the edge's dashboard, and the `telemetry` profile, with Prometheus and Tempo
  also published on `127.0.0.1:9090` and `127.0.0.1:3200` for the dashboard's links, and healthchecks on every HTTP
  service. Request history is kept 60 days. Six Grafana dashboards in a `PepperX.Warden` folder (Overview,
  Authentication, Authorization, Protocols, Backend, High availability). A `bench` profile for `bench/warden.sh`.
- **Warden scripts.** `factory/reset.sh` and `reset.bat --warden` (with `--empty`) reset the stack and seed it through
  `factory/seed_warden.py`: tenants `acme` and `globex` with users, credentials, a custom role, containers, and
  traffic, the credentials written to `warden/seed/credentials.local.json`. `update.sh` and `update.bat --warden`;
  `build-warden.*` and `build-warden-dashboard.*`, also run by `build-all.*`. `smoke/smoke.py --warden` runs every
  surface with a seeded credential, breach checks between tenants (also alone as `breach`), and failover drills
  under load (`load --failover`, with a per-drill summary).

#### Tests and documentation

- **Warden tests.** `WardenCoverage` fails when a PepperX REST route, WebSocket operation, MCP tool, or RESP
  command has no row in the operation scope map, or a row names something PepperX does not expose. `WardenHarness`
  runs in-process nodes behind Warden (one, or several balanced with `Backend.Nodes`) on the selected database and
  opens the real clients for every protocol. `WardenBreach` has tenant A try tenant B's containers, sessions,
  channels, and backups, the administrator routes, and role escalations over every protocol.
  Every suite also runs on PostgreSQL, MySQL, and SQL Server (`Test.Automated --provider <name>`;
  `docker/compose.test.yaml` adds MySQL and SQL Server). The AWS CLI, redis-py, ioredis, `redis-benchmark`,
  MCP, and WebSocket client tests take Warden credentials.
- **Documentation.** `docs/WARDEN.md` and `docs/WARDEN_REST_API.md`; "Through Warden" sections in every protocol
  reference; Warden in `HIGH_AVAILABILITY.md`, `OPERATIONS.md`, `DOCKERHUB_README.md`, and the Docker READMEs; a
  README that shows both deployments, without Warden as an unauthenticated backend service and with Warden as a
  standalone storage platform. `docs/MEMORY_MODE.md` compares PepperX's memory accounting with Redis's and states
  that Memory mode is volatile by design; `docs/RESP_API.md` explains why `WAIT` and replication do not apply and
  which standalone client to use in each library. `postman/PepperX.Warden.postman_collection.json` (148 requests in
  21 folders) and its environment.
- **Versioning documentation and Postman.** `docs/VERSIONING.md` covers the model, every protocol, retention,
  capacity, backups, Warden permissions, and the dashboards, and each protocol reference has a "Versioning" section.
  The PepperX Postman collection has a Versioning folder (structured versions included), and the Warden collection covers the `ObjectVersion`
  permission and versioning through the data plane.
- **S3 documentation.** `docs/S3_API.md` documents every behavior above, with what Amazon S3 does where PepperX
  differs, the headers PepperX refuses, the error codes, the client conformance matrix, and the "Through Warden"
  rules. The README and Docker Hub pages describe the S3 surface as it now is, and `docs/OPERATIONS.md` lists the new
  settings and environment variables.
- Benchmarks: `bench/s3.sh` and `Test.Performance --mode s3` measure the S3 endpoint before and after the S3 work,
  direct to a node and through Warden: 1 GiB `GetObject` throughput and server memory, `PutObject` with each checksum
  algorithm and with signed chunks, conditional writes, and multipart uploads. The first round is in
  `bench/results/s3-497508e1-*.json` and summarized in `bench/README.md`, `docs/S3_API.md` (Performance), and
  `docs/WARDEN.md` (Performance): a 1 GiB `GetObject` now holds +3 MiB instead of +2,043 MiB and runs 36 percent
  faster, while the default CRC64NVME checksum costs 23 percent of single-stream upload throughput from clients that
  send no checksum. A second round after the S31 performance work (`bench/results/s3-60f90c66-*.json`) found
  no measurable cost left for the default checksum or chunk-signature verification, and uploads faster than before
  the S3 work.
- Tests: the S3 client conformance matrix, `tests/S3ConformanceMatrix.sh` (`.bat`). One command starts a Memory node,
  a Durable node, and a Warden in front of a node from the build, replays the recorded Amazon S3 reference probes
  against each node as a gate (offline; no AWS access), builds a 3 GiB object and 1,005 buckets, and runs the AWS CLI,
  the MinIO client, rclone, s3cmd, boto3, and the AWS SDK for JavaScript v3 against each, with one summary (also JSON). Every client script now covers user metadata, conditional `GET` and `PUT`, checksums,
  `DeleteObject` of a missing key, listing more than 1,000 buckets, and a 3 GiB download where the client can express
  it; `MinioClientTest` gains the Warden mode (`--other-access-key`). See `docs/S3_API.md`, Client conformance. Known: mc through Warden needs
  `us-east-1` in `dataPlane.s3Protocol.regions` (mc always signs some requests for `us-east-1`). The matrix row
  `newman-warden` (asked for by name, not part of `all`) runs the Postman Warden collection with
  `tests/newman.sh --warden` against the Warden stack it starts (with every surface enabled).
- Tests: `docker/smoke/durability.py` kills a node, PostgreSQL, and then everything (`SIGKILL`) under write load on
  its own two-node stack, and checks that every acknowledged write is served by both nodes, that the counters match,
  that no client stays stuck, and that a database rebuilt from the extent files alone holds the same values.
- `EVAL_SUPPORT_PLAN.md` (now `archive/EVAL_SUPPORT_PLAN.md`): what Lua scripting (`EVAL`, `EVALSHA`, functions) would take, end to end. Nothing is built.
- Postman: the S3 behavior of this release in both collections, each request with test scripts. The node
  collection's S3 folder (now 142 requests) adds user metadata and content headers, `response-*` overrides,
  conditional writes, `Content-MD5` and flexible checksums, a two-part upload read back by part, `ListBuckets` paging
  with a continuation token, the ACL and ownership probes, refused headers, presigned URLs and a signed POST upload
  (Signature Version 4 in pre-request scripts), virtual-hosted addressing, and CORS. A first request reads the node's
  S3 settings, so the run is green with `S3.AllowAnonymous` true or false, and the virtual-hosted and CORS requests
  skip themselves on a node without `S3.BaseDomains` or `S3.CorsOrigins`. The Warden collection gains the
  `dataPlane.s3Protocol` settings requests and an "S3 through Warden" folder (83 requests) signed with a tenant
  credential it creates: the same flows, a two-part upload with CRC32 part checksums, `postObjectEnabled`, a `Viewer`
  credential refused a write, a second tenant that cannot see the bucket and owns its own of the same name, and the
  S3 audit filters (`protocol`, `requestType`, `statusCode`). `tests/newman.sh` and `.bat` take `--warden URL` to run
  the Warden collection too. See `postman/README.md`.

### Changed

#### PepperX server

- **S3: `DeleteObject` of a missing key is `204`.** `DeleteObject` of a key that does not exist (never written,
  already deleted, or expired) now answers `204 No Content`, as Amazon S3 does, instead of `404 NoSuchKey`, directly
  and through Warden. A retried or repeated delete therefore succeeds, and `aws s3 rm`, `s3cmd del`, and the SDKs no
  longer report an error for it. A client that relied on the `404` to learn whether the key existed sees `204`; use
  `HeadObject` first if you need to know. A missing bucket is still `404 NoSuchBucket`. Nothing is published to
  keyspace notifications for a key that was not there, and analytics record the request as a success. In a versioned
  bucket the delete adds a delete marker, as before.
- **S3: headers asking for guarantees PepperX does not give are refused.** Request headers that ask for something
  PepperX does not provide are now refused instead of ignored, so a client is never told its data is encrypted,
  locked, or tiered when it is not. Requests that used to succeed now fail, on purpose: KMS and customer-provided-key
  (SSE-C) encryption, object lock and legal hold, a website redirect, and `CreateBucket` with object lock enabled get
  `501 NotImplemented`; a storage class other than `STANDARD` gets `400 InvalidStorageClass`; and an
  `x-amz-expected-bucket-owner` (or `x-amz-source-expected-bucket-owner`) other than the owner ID gets `403
  AccessDenied`. The owner ID is `pepperx` on a node and the tenant GUID through Warden, which applies the same
  refusals before forwarding and audits them. `x-amz-server-side-encryption: AES256` is refused unless the new
  `S3.AttestEncryptionAtRest` setting (default `false`, `PEPPERX_S3_ATTEST_ENCRYPTION_AT_REST`) says the volume is
  encrypted; then it is accepted and object writes and reads report `AES256`. See "Headers PepperX refuses" in
  `docs/S3_API.md`.
- **S3: checksum mismatches are refused, and uploads get CRC64NVME by default.** A `PutObject` whose
  `x-amz-checksum-*` header or trailer does not match its body, which used to be stored, is now refused with `400
  BadDigest`, and a malformed or conflicting checksum request with `400 InvalidRequest`. A `PutObject` and a
  `CopyObject` now store and return a CRC64NVME checksum by default, which adds a CRC pass over each upload;
  `S3.DefaultChecksumAlgorithm: None` turns it off.
- **REST, WebSockets, and MCP: string writes get CRC64NVME by default.** A string write (raw `PUT`, JSON `POST`,
  `ObjectWrite`, `pepperx_object_write`) now computes and stores a full-object CRC64NVME checksum, as an S3
  `PutObject` does, so every object has one whatever protocol wrote it and S3 `GetObject` with `x-amz-checksum-mode`
  returns it. It adds a CRC pass over each write. The same `S3.DefaultChecksumAlgorithm` setting governs it (`None`
  turns it off on every protocol). Structured values store none, as on S3. RESP and the command interface are
  unchanged.
- **S3: ACL writes other than the defaults are refused.** `x-amz-acl` and `x-amz-grant-*` on `PutObject`,
  `CopyObject`, `CreateMultipartUpload`, and `CreateBucket`, and `PutBucketAcl` and `PutObjectAcl`, are accepted only
  when they say what every bucket already is (`private`, `bucket-owner-full-control`, or an owner-only policy) and
  change nothing. Anything else, `public-read` included, is now `400 AccessControlListNotSupported` and stores
  nothing; it used to be accepted and ignored on the object writes and `501 NotImplemented` on the ACL operations.
  Drop the ACL from the client, or set it to `private`.
- S3: three answers now match what real Amazon S3 returned to the same requests (S01.4, checked against a real bucket;
  `tests/s3-reference/` repeats the check on demand). `DeleteObject` with a well-formed `versionId` the key does not
  have (another key's version, a missing key, or `null` when nothing is stored as `null`) answers `204` with the
  version ID echoed instead of `404 NoSuchVersion`, and removes nothing. A malformed `versionId` (neither `null` nor a
  PepperX version ID) on `GetObject`, `HeadObject`, `DeleteObject`, the object tagging operations, or an object ACL
  is `400 InvalidArgument` "Invalid version id specified" instead of `404 NoSuchVersion`. The `Location` of
  `CompleteMultipartUpload` is an absolute URL (`http://host/bucket/key` path-style, `http://bucket.host/key`
  virtual-hosted, the key percent-encoded) instead of a path; through Warden it names the scheme and host the client
  addressed.
- S3: more answers now match what real Amazon S3 returned to the same requests (S01.4, probes `PRE-*`, `CHK-7`,
  `CHK-8`, `MPC-*`, and `POST-*` in `tests/s3-reference/`), on the node and through Warden. Presigned URLs: a
  credential scope naming another service or a date other than `X-Amz-Date`'s is `400
  AuthorizationQueryParametersError` with Amazon S3's message (it was `403 SignatureDoesNotMatch` on the node),
  `X-Amz-Expires=0` is `403 AccessDenied` "Request has expired" (it was `400`), an `Authorization` header with presign
  parameters of either version is `400 InvalidArgument` "Only one auth mechanism allowed; ..." (it was
  `400 InvalidRequest`), and an expired Signature Version 2 URL says "Request has expired". Checksums: an
  `aws-chunked` body without the trailer `x-amz-trailer` names is `400 MalformedTrailerError` (it was
  `400 InvalidRequest`) and stores nothing; on `CompleteMultipartUpload` a wrong whole-object checksum names the
  algorithm in lower case, as Amazon S3 does, an upload created without an algorithm refuses any listed part checksum
  with `400 InvalidPart` (it ignored them), and a `partNumber` read of a `FULL_OBJECT` object returns no part checksum
  and no type (only `COMPOSITE` parts report theirs). Browser POST uploads: the policy is evaluated after `${filename}`
  is replaced (it was before), a form without `Content-Type` stores `binary/octet-stream` (it was
  `application/octet-stream`), a malformed `x-amz-credential` or one naming another service is `400 InvalidArgument`
  with Amazon S3's message, Warden accepts an `x-amz-date` on another day than the scope date, an object condition
  with other than one property and an unknown operator are `400 InvalidPolicyDocument` with Amazon S3's messages,
  and Warden's `EntityTooLarge` and `EntityTooSmall` carry `ProposedSize` and `MaxSizeAllowed` or `MinSizeAllowed`.
  No configuration changes.
- Analytics and telemetry: an S3 `GetObject` or `HeadObject` with `partNumber` is now recorded as `ObjectReadPart` or
  `ObjectExistsPart` (analytics operation, `pepperx.s3.operations`, and the `s3 <Operation>` span name) instead of
  `ObjectRead` or `ObjectExists`, so part reads can be told from whole-object reads. A dashboard or alert that
  filters on `ObjectRead` to count every read should add `ObjectReadPart`. An S3 request refused before its operation
  runs is recorded under the operation's name (`CreateMultipartUpload`, `UploadPart`, `ObjectWriteTagging`,
  `PostObject`) instead of S3Server's request type (`ObjectCreateMultipartUpload`, `ObjectUploadPart`,
  `ObjectWriteTags`, `ObjectPost`), so it lands in the same analytics series as the accepted requests.
- Dependencies: S3Server 8.1.2 to 8.6.0 on the node, and Watson 8.0.0 to 8.0.4 on the node and 8.0.1 to 8.0.4 on
  Warden (an HTTP/2 request cancellation could drop the whole connection, and `RequestAborted` was raised twice).
  8.3.0 and 8.3.1 on nuget.org are unlisted bad packages. The node now relies on S3Server for what it used to work
  around: disposing a `GetObject` stream however the send ends, removing the HTTP framing of a
  `Transfer-Encoding: chunked` body, verifying `STREAMING-UNSIGNED-PAYLOAD-TRAILER` uploads and presigned URLs of
  both signature versions, conditional writes and deletes, virtual-hosted bucket names, `partNumber` reads, the ACL,
  ownership, lifecycle, and versioning bodies, and a POST upload's `content-length-range` as the file streams.
  S3Server's own log lines go to the node's log (a 5xx other than `501` and `503`, with its exception, as a warning;
  the rest at debug). Answers that change, each to Amazon S3's, on the node and through Warden: a bucket subresource
  named on an object URL is the bucket request (`GET /{bucket}/{key}?versioning` is `GetBucketVersioning`, where it
  was `501 NotImplemented`); a `POST /{bucket}` without a subresource is a browser form upload for a
  `multipart/form-data` body and `412 PreconditionFailed` for any other body (both were `400 InvalidRequest`);
  `PutBucketAcl` or `PutObjectAcl` with neither an ACL header nor a body is `400 MissingSecurityHeader`, and with both
  `x-amz-acl` and an `x-amz-grant-*` header `400 InvalidRequest`; `PutBucketLifecycleConfiguration` refuses a rule
  with both or neither of `Filter` and `Prefix` with `400 MalformedXML`, a repeated rule `ID` with
  `400 InvalidArgument`, and its response carries `x-amz-transition-default-minimum-object-size`; an expired
  presigned URL's `AccessDenied` carries `Expires` and `ServerTime`; a POST upload's `EntityTooLarge` carries
  `ProposedSize` and `MaxSizeAllowed` and its `EntityTooSmall` `ProposedSize` and `MinSizeAllowed`;
  `PutBucketVersioning` without `Status` is `IllegalVersioningConfigurationException` even when it also asks for MFA
  delete (was `501`), and a `Status` with surrounding whitespace is `MalformedXML`. In `ListParts` the checksum
  elements of a `Part` come before `ETag` (element order is not significant in S3 XML). Plain
  `Transfer-Encoding: chunked` uploads, which Amazon S3 refuses with `501`, are still accepted. Where S3Server words
  an error differently from Amazon S3, the node keeps Amazon S3's words. No configuration changes.
- S3 performance: the CRC64NVME and CRC32C checksums now use System.IO.Hashing 11's CRC parameter sets, which
  fold the data with carry-less multiplication (PMULL on ARM64, PCLMULQDQ on x64). On the S27 benchmark host
  CRC64NVME runs at about 30 GB/s instead of 2 GB/s, and CRC32C about three times faster than before. Every value is
  the same as before (checked against the old implementation and the AWS SDK).
- S3 and REST performance: a Durable node computes an upload's MD5 on a second thread while it computes the SHA-256,
  writes the bytes, and reads the next ones, instead of one after the other on the same thread. MD5 was the slowest
  step of every upload (and of every multipart part and completion). The stored digests are unchanged.
- S3 performance: the `aws-chunked` decoder (signed and unsigned streaming uploads, on the node and in Warden) reads
  each chunk header from a small read-ahead buffer instead of one byte per read of the request body, reads chunk data
  straight into the caller's buffer, and builds each chunk's string to sign without intermediate strings. It may now
  read up to 512 bytes of a body beyond the point where it refuses it.
- S3 performance: a conditional write (`If-Match`, `If-None-Match: *`) on a Durable node makes fewer PostgreSQL
  round trips. The condition reads the current row without its labels, tags, metadata, and parts (four round trips
  fewer when the key exists), the write reuses the container the condition read, and the key lock, the check under
  the lock, and the container's versioning state go to the database in one batch (one round trip fewer for every
  overwrite, conditional or not). The guarantees are unchanged: the condition is still checked under the key lock in
  the commit's transaction.
- **The RESP listener is RedisRespServer 0.6.1 again.** PepperX's own connection listener, connection type and request
  reader (about 660 lines) are gone; the RESP port uses the package's listener, its batch-end event for one flush per
  pipelined batch, and its request view, keeping each argument with `TakeArgument` (a bulk of 16 KiB or more is kept
  without a copy). Commands, replies and PROXY protocol v2 are unchanged. The port now frames input as Redis does in a
  few edge cases: a bulk or array length line may be up to 64 KiB (was 64 bytes), lengths with leading zeros are
  refused, and a connection that sends `POST` or `Host:` is closed without a reply after earlier pipelined replies go
  out. Measured A/B with 0.4.0 on the S1 benchmark (4 cores, Docker): faster on most point and pipelined workloads
  (+8% to +36%, lower p99), within noise on the rest, about 4% to 12% lower on `topk-add`; allocation per command
  unchanged. 0.5 and 0.6 change the package's reply writer and value decoding, which PepperX does not use. Warden's
  RESP proxy keeps PepperX.Core's own parser.
- **The RESP request parser and reply reader live in PepperX.Core** (`PepperX.Core.Resp`: `RespRequestParser`,
  `RespParseStatusEnum`, `RespReplyReader`), so a library such as Warden can parse pipelined client commands and
  RESP2 and RESP3 replies without PepperX.Server. The reply reader gained `TryMeasure` and `TryRead` (incremental),
  reads RESP3 bulk errors, and drops RESP3 attributes. No behavior change for PepperX.
- **Performance.** Measured with Docker on a development machine (4 cores per server, against Redis 8.12.1; not the
  reference environment):
  - Large values: the RESP reader receives each bulk string straight into its final array, and Memory mode stores a
    string as the array it arrived in. Objects below 1.0625 MiB (1,114,112 bytes; the .NET default is 85,000) stay
    off the large-object heap (`PepperX.Server.csproj`, override with `DOTNET_GCLOHThreshold`). `value-size-1m` went
    from 0.56x of Redis (p99 38 ms) to 1.92x (p99 14 ms), for about 0.8 GB more working set under that load.
  - Shared read locks: Memory-mode lock stripes are reader-writer locks, and read-only commands hold them shared, so
    reads of one hot key use every core (`get-hot-key` 1.32x). Keys that need lazy expiry are still read
    exclusively.
  - Hot-key writes: the holder of a contended Memory-mode stripe runs the `INCR`, `INCRBY`, `DECR`, and `DECRBY`
    calls queued behind it before releasing it (at most 32), instead of handing the lock over once per write.
    Keyspace hit and miss counters and the analytics per-container and per-client counters are striped per
    processor, and a read stores an entry's LRU clock only when it changed. Replies and counts are unchanged.
  - Full-text search: postings are sorted arrays, a one-term query is scored from its postings, and without
    `SORTBY` only the top `LIMIT` hits are kept. `ft-search-text` went from 0.24x to 1.46x (2.31x at 1M documents).
  - Aggregation: `FT.AGGREGATE` loads only the fields its pipeline references and allocates less per row.
    `ft-aggregate` went from 0.68x (p99 138 ms) to 2.12x (p99 15 ms).
  - Hybrid search: the pre-filter is tested inside the KNN scan, and numeric ranges are counted from a sorted
    snapshot. `ft-search-hybrid` went from 0.55x to 2.33x. Results are unchanged.
  - Search memory: compact per-document index entries, hash values indexed without copies, and no empty labels,
    tags, or field-expiry maps per key. The 1M-document search dataset, which ran out of memory under a 6 GiB limit,
    now peaks at 3.84 GB RSS (6.96 GB before).
- `x-pepperx-post-policy-verified` is honored only with `S3.BehindWarden` true, as well as from an
  `S3.TrustedProxies` peer. Listing a load balancer there for client addresses no longer lets it vouch for a policy.
- A key over `Storage.MaxKeyBytes` is `400 KeyTooLongError` and more tags than `Storage.MaxTags` `400 InvalidTag` on S3,
  as on Amazon S3. REST still answers `413`.
- `Rest.Ssl` and `S3.Ssl` true are refused with an error that names the setting and says where to terminate TLS.
- The plain Docker stack's Switchboard passes the client's `Host` to the S3 nodes (`PreserveHost`), so signed requests
  work through it once `S3.AllowAnonymous` is false.

- **Durable mode writes much faster** under concurrent load, with the same guarantee: a write is acknowledged only
  when its file, the file's directory entry, and its PostgreSQL transaction are on disk. On one machine with
  PostgreSQL on the same CPUs, one node goes from 368 to about 3,150 new-key `SET`s a second and from 270 to about
  7,500 `HSET`s (64 connections).
  - Commands waiting for the same key share one transaction, each with its own reply and its own error.
  - A container's counters are kept in 64 rows rather than one, so writers of one container no longer take turns.
  - Extent files are flushed in parallel, and alongside the SQL of the same write.
  - A string's write-intent row becomes its live row, where it was deleted and inserted again, and replaced or
    deleted extents are reclaimed in batches.
  - `BF.ADD` and `BF.EXISTS` read only the pages of the filter they need.

#### PepperX.Warden

- **Switchboard 7.6.1** at the edge, in the plain stack, and inside Warden (from 7.2.2 and 7.3.1). A large upload that
  Warden refuses early now gets Warden's answer (`404`, `413`) through the edge, where it was `502` with "no origin
  servers available". Watson 8.1.0 comes with it.
- Warden: `SwitchboardApplicationProxy` 7.3.1 (from 7.2.2), for its streaming request body filter. Warden's chunk
  signature filter reserves its buffer when an upload starts, so an upload over `DataPlane.HookBufferBudgetBytes` is
  refused with `503 SlowDown` before any byte is forwarded. Through Warden, a signed streaming upload whose chunk or
  trailer signatures do not verify is now refused with `403 SignatureDoesNotMatch`; before, only the seed signature
  was checked and it was stored.
- Warden: an S3 CORS preflight is now decided by the same rules as a node's `S3.CorsOrigins`. An allowed preflight is
  answered `200`, as Amazon S3 answers, instead of `204`. A preflight that names a header S3 does not take (anything
  other than `Authorization`, `Range`, `Cache-Control`, `Expires`, `Accept`, `Accept-Language`, `X-Requested-With`,
  and `Content-*`, `x-amz-*`, `If-*`, or `amz-sdk-*` names), a header name that is not an HTTP token, or a method
  other than `GET`, `PUT`, `POST`, `DELETE`, or `HEAD` is now `403 AccessForbidden` with Amazon S3's message.
  Before, Warden echoed any requested headers and allowed `OPTIONS`. The REST, MCP, and management preflights are
  unchanged (`204`).
- Warden: changes to `dataPlane.s3Protocol` made through `PUT /v1.0/settings` (base domains, regions, buffer limits,
  POST uploads) now take effect at once. Before, the answer listed them in `appliedLive` but the S3 data plane kept
  the old values until a restart.
- Warden: a `ListBuckets` continuation token that Warden did not issue to the caller's tenant is now audited as a
  refused request, as other cross-tenant attempts are. The answer is unchanged (`400 InvalidArgument`).
- Warden: an S3 request to `{bucket}.{s3BaseDomain}` of a tenant is now served as a virtual-hosted request instead of
  being refused with `400 InvalidRequest`. Such a host, like the base domain itself, pins the request to that tenant:
  another tenant's credential there is a tenant conflict (`400 InvalidRequest`, audited as `TenantConflict`).
- Warden documentation: `docs/WARDEN.md` (Accounting) and `docs/WARDEN_REST_API.md` (Audit) now state that successful
  object reads and writes are not audited on any protocol, by design, so audit volume does not grow with traffic: an
  S3 `PutObject`, `CopyObject`, `DeleteObject` or `DeleteObjects`, `CompleteMultipartUpload`, or POST upload that
  succeeds writes no audit record, exactly like a successful REST, WebSocket, RESP, or MCP write. Such requests are in
  request history and the metrics. Denials (`AuthorizationDenied`), container lifecycle, and permanent version deletes
  (`ObjectVersionDeleted`) are audited. No behavior changed.

These changed during development, before any release; they matter to anyone who ran a development build.

- **Default credentials and tenant ID.** The bootstrap administrator is `admin@pepperx` with password `password`
  (was `admin@pepperx.warden` with a generated password), and the system tenant's ID is `default` (was
  `ten_default`). A database that already has the `ten_default` tenant keeps it, and no second system tenant is
  created beside it; its administrator is unchanged.
- **Error bodies and casing.** Every 401 carries `NotAuthorized` (replacing `AuthorizationDenied` and
  `AuthenticationFailed`). Every JSON enum is camelCase, including effective-permission summaries, `principalType`
  and `scheme` on token answers, and audit `resourceType`; metric labels are unchanged. Permissions read
  `resourceType:operationType` (for example `tenant:admin`) in denial details, audit `requiredPermission`, RESP
  `NOPERM` text, and the OpenAPI extension.
- **Unknown routes and unsupported operations.** On the REST data port, an authenticated request whose method and
  path match no PepperX route is `404 NotFound` (was `403 AuthorizationDenied`), audited and never forwarded. On the
  S3 port, an operation PepperX does not implement (bucket policies, lifecycle rules outside the supported subset,
  an unknown method) is `501 NotImplemented` (was `403`). 404 refusals that hide another tenant's
  container, bucket, or backup are audited as `AuthorizationDenied` with result `NotFound`.
- **Analytics for a tenant with no containers** answers the node's empty result (`200`) to a caller with
  tenant-level `Analytics` read, through a container filter that matches nothing (never an unscoped query). `403`
  is left for a caller without the permission and for naming only containers the caller cannot read. The empty
  `default` tenant no longer fills Home's "Recent denials" with the dashboard's own analytics requests.
- **Deactivating a tenant closes its open data-plane sessions** on RESP, MCP over TCP, and WebSocket, as the tenant
  nuke does.
- **Inspection limits.** The REST and MCP body and reply limits and the WebSocket message limit go up to 128 MiB,
  PepperX's largest message; the WebSocket default is 128 MiB (was 64 MiB). `DataPlane.HookBufferBudgetBytes`
  (default 1 GiB) bounds the memory held for inspection across surfaces: a body refused for the budget is `503` with
  `Retry-After: 1` on REST and MCP, and a WebSocket closes with 1013.
- **`Backend.HealthCheckIntervalMs`** accepts 250 to 60000 (Switchboard 7.2's minimum).
- **Switchboard 7.2.2** (from 7.1.0): shared MCP session affinity, per-event rewriting of streamed MCP replies, keyed
  transform registries, one drain deadline, and `CopyObject` with `MetadataDirective` `REPLACE` keeping its new
  `Content-Type`.

#### Dashboards and SDKs

- **The Request activity chart is as tall as the Analytics charts** (400 px) on Warden's Activity > Request history
  page and the Analytics request history tab, at any window width; it used to scale with the width (about 240 px on a
  1440 px window). Home's activity chart is a steady 220 px.
- **A Discord link (icon only) in the top bar** of both dashboards, to the right of the GitHub link; the standard
  dashboard gets the GitHub link too. Warden reads the address from `discordUrl` in its runtime config.
- **Analytics charts the node cannot narrow to containers** (RESP command families, the "by API" tables, the size
  histograms, the status code, error kind, and client tables, and the "hide 404" toggle) say "Not kept per
  container" without asking the node when a container filter or a Warden tenant is in effect, and every other chart
  on the tab loads. A `403` on an analytics chart shows "Not available for your role" instead of an error banner, and
  so does a refused request history on the Warden dashboard's Home. Both dashboards.
- **Native controls follow the theme** (checkboxes and other native controls are dark in the dark theme). Both
  dashboards.
- **SDK error mapping.** The C#, JavaScript, and Python SDKs keep PepperX's error codes, map Warden's through one
  table (`AuthorizationDenied` and `AuthorizationFailed` are `NotAuthorized` at 401 and `Forbidden` otherwise), and
  fall back to the HTTP status for a missing or unknown code, where a Warden refusal used to read as
  `InternalError`.
- **API Explorer layout** (both dashboards): the operation dropdown spans the page at the top, the request card is
  beneath it, and the response card beneath that. The response has two tabs, Headers and Body, each with the copy
  control. In the PepperX explorer the credential moved into the request card and the Metadata tab went (status,
  time, and size are in the response card's header); Warden's explorer replaced its side list of operations with the
  same dropdown, grouped by tag.
- **One copy control for every ID** (both dashboards): an icon-only button that turns into a green check after a
  copy, beside IDs in tables, detail panels, drawers, headers, and dialogs, with the ID in a monospaced font. New on
  the PepperX pages: multipart upload IDs, node IDs in Analytics, and stream entry IDs. New on the Warden pages:
  every ID column (credential owner, tenant, container, role, permission, resource, user, credential, principal),
  ID fields in the record viewer, the request inspector's user and tenant, Proxy node, replica, and lease IDs, the
  Server page's principal and tenant, a failure's request ID, and the topbar principal. Copy buttons with a text
  label beside them lost the label.
- Node dashboard: the development analytics mock data (used by the dashboard's tests and its dev-only mock mode) now
  includes the S3 operations `ObjectReadPart` and `ObjectExistsPart` and the operation names refused requests are
  recorded under (`CreateMultipartUpload`, `ObjectWriteTagging`). The production dashboard is unchanged.

#### Docker

- **PostgreSQL allows 600 connections** in `compose.yaml` and `compose.warden.yaml` (was the default 100, which the
  nodes' and Switchboard's pools could exhaust under load, answering `500`). Each file explains the sizing.
- **`compose.yaml`'s RESP and MCP over TCP origins allow 10000 connections per node** (`MaxParallelRequests`);
  Switchboard's default of 10 refused the 21st RESP client of a two-node stack.
- **`update.sh` and `update.bat` say how to update a local build.** When the pull fails, they list the stack's
  images that are local builds and say to rebuild them and run `docker compose up -d`; with `--warden` they pull
  before stopping anything.

### Fixed

#### PepperX server

The first ten entries came with the images of 2026-12-18; earlier 0.3.0 images are affected.

- **Durable mode: the last change of a list, hash, set, sorted set, or stream could miss its file on disk for good.** That happened when
  the change began before the previous snapshot of the value was recorded, for example after waiting for a lock. The database was right,
  but rebuilding it from the files lost that change. Every change is seen now, and migration 17 repairs the values that missed one.
- **Durable mode: a crash of PostgreSQL in the middle of writes could leave files that were never committed**, and a rebuild from files
  took them for values. The node now removes them as soon as PostgreSQL answers again. When the node goes down together with PostgreSQL,
  such files can still remain.
- **Strings that were restored from a backup were missing after `rehydrate --mode Rebuild`.** Strings that were restored with earlier
  images become safe when they are restored again. Restoring strings into another container now copies their files, so it takes more
  time and disk space.
- In a versioned container, a rebuild from files could make a newer version current instead of the restored one.
- A rebuild from files no longer restores deleted hashes, lists, and other structured values that only a backup keeps.
- Durable mode: `FLUSHDB` and `FLUSHALL` kept a row in memory for each key, and removed all files before the reply. They now need no
  memory per key and reply once the keys are deleted: after 10 to 20 seconds per million keys, up to twice that on a busy machine.
  Files are then removed in the background, which takes about four minutes per million keys or longer, without reading all deleted rows
  again for every batch. Containers with versions still go key by key, 700 to 1,000 keys a second. `docs/OPERATIONS.md` explains why some
  commands can be slower for a few seconds after a large flush, and what a rebuild from files does in that time.
- Durable mode: the events of a transaction now come in the order of its commands.
- Durable mode: when a PostgreSQL connection failed to close after a commit, the client got an error for a write that was stored, its
  events were lost, and commands such as `INCR` could run twice.
- Durable search: a write that began before `FT.CREATE` and committed after it is now found on every node. Before, it could stay at its
  old value in search until written again. `FT.CREATE` no longer waits for transactions of other containers or databases, and reads
  only the keys its prefixes cover. Each change is applied once, so `FT.INFO` `max_doc_id` is the same on every node and no longer
  grows by itself. `hash_indexing_failures` counts the documents that fail now. A field that expires during a search no longer removes
  the whole document.
- Durable: `FT.CREATE` after `FLUSHDB` or `FLUSHALL` in one `MULTI` no longer waits for itself until it times out.
- Durable: `RENAME`, `RENAMENX`, and `MOVE` onto a key that has expired but was not removed yet no longer fail with `23505`.
- Memory mode: an index whose `FT.CREATE` ran inside `MULTI` before any other search command now follows later writes and flushes.
- Durable search: `SKIPINITIALSCAN` indexes keep their keys when the database is dumped and restored into another PostgreSQL cluster.
- Durable search: `FLUSHDB` writes no search changes for a container without an index. The `HDEL` that empties a hash and `HPERSIST`
  take no `max_doc_id`, as in Redis. `SKIPINITIALSCAN` is honoured on every node and after a restart: such an index holds only keys
  written after it was created, also after `EXPIRE`, `PERSIST`, or `HPERSIST` of older keys. `FT.ALIASADD`, `FT.ALIASUPDATE`, and `FT.ALIASDEL` can no longer be lost when the index list is
  loaded at the same time.

- **A node could stop answering when one object was read and overwritten many times at once**, over REST, S3, WebSocket, or MCP. The
  clean-up after each overwrite blocked a thread until the reads in progress ended, and those reads needed a thread to end. Memory mode
  is affected, and Durable mode with `Cluster.DeleteCoordinationMode` `Local`; earlier releases have the fault too.
- **PepperX.Warden refused requests with `429` when more than 30 were under way to one node**, whoever sent them. Requests beyond
  `MaxParallelRequests` now wait, and only beyond four times that number (at least 1,024) are they refused.
- **A Durable node could crash as traffic arrived.** The PostgreSQL driver tried Kerberos (GSS) encryption on every new
  connection, and on the Alpine images the Kerberos library ended the process (`SIGSEGV`, exit code 139, nothing in the
  log) when several connections opened at once, most often in the first burst of requests after a start. GSS encryption
  is now off for PepperX and for Warden. Passwords and TLS to PostgreSQL work as before.
- **Durable writes survive power loss as documented.** The directory of a new extent file is now flushed as well as the
  file; before, a file could be missing after a power loss although its write was acknowledged.
- **A client that disconnects while its write commits** no longer leaves the write half done: the commit always runs to
  the end, and a write that fails before it takes back its intent row and file.
- **REST, S3, WebSocket, and MCP writes take the same per-key lock as RESP commands**, on every node, so a command that
  reads and changes a key cannot lose a write that arrives through another protocol.
- **Transient PostgreSQL errors** (a deadlock, a serialization failure, a lost connection before the commit) are
  retried instead of reaching the client. `MULTI`/`EXEC` on one hot key under load returned errors; it no longer does.
- **Rebuilding the database from extent files** restores the newest value of a key when an older file is still there,
  and does not bring back a deleted key.
- **Warden metrics.** `warden_request_duration_seconds` used the SDK's default bucket boundaries, which are meant for
  milliseconds, so every stage landed in the 0 to 5 bucket and Grafana's stage latency p95 always read about 4.75 s. It
  now advises second-scale buckets from 0.1 ms to 300 s.
- **Analytics container filters.** A `containers` list that matches no existing container answered `400`; it now
  answers empty. The single `container` filter grouped by status code, client, or error kind answered counts from
  the whole node; it is now a `400`.
- **Tag queries with escaped punctuation.** `FT.SEARCH idx "@category:{cold\-chain}"` found nothing, because the
  tag looked up kept the backslash (`cold\-chain`): PepperX only lower-cased a tag query's values, where Redis also
  removes the escapes. Tag values are now unescaped and case-folded (unless `CASESENSITIVE`) as Redis does, so
  escaped hyphens, spaces, and other punctuation match in every dialect, in exact, prefix, suffix, and wildcard
  tag matches and in `PARAMS` values, and `FT.EXPLAIN` prints them as Redis does. Indexing was already right: tags
  are split only on the separator.
- **The server image installs `krb5-libs`**, so a Durable node no longer logs "Cannot load library
  libgssapi_krb5.so.2" at its first PostgreSQL connection.
- **S3 subresources PepperX does not implement answer `501 NotImplemented` on a node.** The node ran the plain
  operation for the subresources its S3 library does not know: `DELETE /{bucket}?cors` (or `?lifecycle`, `?policy`)
  deleted an empty bucket, `PUT /{bucket}?cors` created one, an object `DELETE ?retention` deleted the object, and
  `versionId` was ignored. One allowlist per method and level, `PepperX.Core.S3.S3Operations`, now decides for both
  the node and Warden, and nothing runs for a refused request. `versionId` is honored (see object versioning under
  Added).
- **`S3.AllowAnonymous: false` takes effect.** It had no effect: the node never turned on its S3 library's signature
  checks, so unsigned requests and wrong secrets still got `200`. With `false`, an unsigned request now gets
  `403 AccessDenied`, an access key other than `S3.StaticAccessKey` `403 AccessDenied`, and a signature made with
  another secret `403 SignatureDoesNotMatch`; a node refuses to start with `false` and an empty static key or
  secret. Presigned URLs, POST uploads, and chunk signatures are verified too (Added). The default stays `true`,
  which verifies nothing, as before. See `docs/S3_API.md`, "S3.AllowAnonymous".
- REST: a `GET` or `HEAD` of an object sent a user metadata value or content header that is not US-ASCII with `?` in
  place of each such character. It is now sent RFC 2047 encoded (`=?UTF-8?B?...?=`), as the S3 API and Amazon S3 send
  it; printable ASCII values are unchanged. A raw `PUT` now accepts an RFC 2047 encoded `x-pepperx-user-<name>` value
  (as the AWS SDKs encode one) and stores it decoded, so the metadata route, WebSockets, MCP, and S3 return the text;
  a value that is not wholly well-formed encoded words is stored as sent. The C#, JavaScript, and Python SDKs decode
  such values on REST reads, so their read results carry non-ASCII user metadata exactly. See `docs/REST_API.md`.
- S3: `ListBuckets` returned at most 1,000 buckets and ignored `max-buckets`, `continuation-token`, and `prefix`. It
  now returns every bucket in name order. `max-buckets` (1 to 10,000) pages the list with an opaque `ContinuationToken`,
  `prefix` filters and is echoed, and `bucket-region` filters by region, as in Amazon S3, so AWS SDK and AWS CLI
  paginators reach every bucket. With any of these parameters every bucket carries `BucketRegion` (`S3.Region`; through
  Warden, the first `DataPlane.S3Protocol.Regions` entry); without them it is left out, as Amazon S3 does. A request
  without `max-buckets` returns the whole list in one response. A bad `max-buckets`, or a token that was not issued
  (through Warden, one issued to another tenant), is `400 InvalidArgument`. A `bucket-region` other than the node's
  region (through Warden, other than a configured region) is `400 InvalidArgument`: "Requests with bucket-region
  specified must be made to the corresponding regional endpoint" for an AWS-style region name, and "Argument value
  <value> is not a valid AWS Region" for anything else. Behavior was checked against real Amazon S3. Through Warden a
  page holds only buckets the caller may read. On PostgreSQL, containers listed by name now sort in byte order (as in
  Memory mode) whatever the database collation. See `docs/S3_API.md`.
- Durable mode on a case-insensitive filesystem (macOS and Windows by default): two objects written in the same
  millisecond could share one extent file, so one object's bytes were replaced by the other's, or deleted when the
  other write was abandoned (for example a conditional write that lost its race). A later read answered `500` (missing
  extent file) or returned the wrong body. The cause: an extent ID names its file, and when several IDs were made in
  the same millisecond, each new one was the last one's base-62 successor. A run of about 30 such IDs reached one that
  differed from an earlier one only in letter case (`...F` and then `...f`). Successor IDs now step each character
  within its case class, so one node's extent IDs are unique ignoring case. Linux filesystems, which are
  case-sensitive, were not affected. Files that already collided cannot be recovered.
- Memory mode: an S3 or REST read (`GetObject`, `HeadObject`, `GET /object`) of a key being overwritten at the same
  moment could answer `404`, because a replace removes the old value before adding the new one and the read looked
  without the key's lock. A read that finds no value now looks again under the key's lock, so an overwritten key
  never reads as missing. This also kept an `If-Match` compare-and-swap from seeing the key as missing.
- S3: `GetObject` reported the time of the request as `Last-Modified` instead of the time the object was written
  (`HeadObject` and `ListObjects` were right). It now reports the write time, of the version read.
- A tag or metadata update (S3 `PutObjectTagging` and `DeleteObjectTagging`, REST metadata updates) moved the object's
  `Last-Modified` and `CreatedUtc` to the time of the update. The bytes are not written again, so both now keep the
  time of the last write, as a tag change does in Amazon S3.
- S3: uploads in every mode current AWS SDKs and the AWS CLI use at their default settings are accepted and stored
  byte for byte, with `S3.AllowAnonymous` true and false and through Warden (`docs/S3_API.md`, Upload modes). With
  `S3.AllowAnonymous` false, a `STREAMING-UNSIGNED-PAYLOAD-TRAILER` upload (what `aws s3 cp` sends by default, and
  every SDK with payload signing off) failed with `403 SignatureDoesNotMatch`; the node now checks its signature
  itself. A streamed body whose decoded length is not its `x-amz-decoded-content-length` is refused with
  `400 IncompleteBody` and nothing is stored; the trailer after the last chunk is read and checked for form; Signature
  Version 4A streaming is refused with `501 NotImplemented` and an unknown `STREAMING-` mode with
  `400 InvalidArgument`.
- S3: a body sent with HTTP `Transfer-Encoding: chunked` and no `Content-Length` (how the AWS SDK for JavaScript v3
  sends a stream `Body`, as `aws-chunked` with a CRC32 trailer inside) was not decoded: the node never answered, and
  the object was stored with the chunk framing as its bytes. The HTTP chunking is now removed before any `aws-chunked`
  decoding, so exactly the payload is stored, and an HTTP chunked body that ends before its last chunk is
  `400 IncompleteBody`. An error on such a request (for example `404 NoSuchBucket`) now reaches the client; the
  connection used to close without a response.
- Durable mode: a noncurrent structured version promoted to current (by deleting the current version) now releases
  the snapshot file it shared with the version it was copied from as soon as its own snapshot is written. The shared
  file was kept until the promoted version was itself removed; it is now reclaimed at once when nothing else (another
  noncurrent version, a restored value, or a backup) still references it.
- S3: `GetObject` buffered the whole object in memory before sending it, so the node's memory grew with every large
  download and an object over about 2 GiB could not be read without `Range` (`500 InternalError`). The body is now
  streamed from storage, whole, as a range, and by `versionId`, in Durable and Memory mode, directly and through
  Warden: a 6 GiB object is read with one `GetObject`, adding a few MiB to the node's working set. The object's read
  lease is held while the body is sent and released when the send ends, also when the client disconnects. An object
  written before PepperX recorded MD5 now reports its SHA-256 as its `GetObject` ETag, as `HeadObject` and
  `ListObjects` already did, instead of hashing the whole object while answering; its MD5 is recorded in the
  background and reported from then on.
- S3: `mc cp --checksum` (the MinIO client) was refused with `400 InvalidArgument`, on a node and through Warden,
  because minio-go ends its `aws-chunked` trailer lines with a bare LF and the decoder required CRLF. Trailer lines
  may now end with either; chunk headers and the line end after each chunk's data still must be CRLF.
  `tests/MinioClientTest.sh` and `.bat` now expect the upload to succeed and its CRC32 to be stored.
- S3: on a node with `S3.AllowAnonymous` false, a `PutObject` over about 2 GiB whose payload hash is signed
  (`x-amz-content-sha256` a hex digest, as boto3 sends a `put_object` over plain HTTP) answered `500 InternalError` and
  logged nothing: S3Server read such a body into one array to verify its hash, and no array holds that much. With
  S3Server 8.5.1 and later the hash is verified as the body streams, so such an upload is stored at any size the node allows; a
  body that does not match its hash is `400 XAmzContentSHA256Mismatch` and stores nothing (the node reads the body to
  its end, and checks it, before it commits). Only a header-signed request that sends no `x-amz-content-sha256` at
  all, which S3Server still reads whole, is refused over 2,147,483,591 bytes, before reading, with
  `400 EntityTooLarge` (`ProposedSize`, `MaxSizeAllowed`). Any exception S3Server answers with `500` is logged with
  its request ID.
- S3: `PutBucketVersioning` with a `Status` other than `Enabled` or `Suspended` (`Unversioned` included) now answers
  `400 MalformedXML`, and one without a `Status` `400 IllegalVersioningConfigurationException` "The Versioning element
  must be specified", as Amazon S3 answers them (confirmed live, probes VER-1 and VER-2); both were
  `IllegalVersioningConfigurationException` with PepperX's own message. The ACL, ownership, and lifecycle answers
  adopted with S3Server 8.3.3 (`MissingSecurityHeader`, canned ACL with grant headers `InvalidRequest`, the `xsi:type`
  grantee, lifecycle `Filter`/`Prefix` and repeated-ID checks, `x-amz-transition-default-minimum-object-size`) were
  confirmed against Amazon S3 and recorded in `tests/s3-reference/aws-observed.json` (15 new probes).
- S3: `GetBucketLocation` of a bucket that does not exist answered `200` with the node's region. It is now
  `404 NoSuchBucket`, as on Amazon S3, on a node and through Warden (where a bucket of another tenant is also
  `NoSuchBucket`).
- `x-amz-*` headers in a presigned URL's query (metadata, tags, ACL, storage class, checksums, copy source) were
  ignored. They now apply, on a node and through Warden.
- A malformed S3 `Authorization` header was `500 InternalError`; it is now Amazon S3's `400` or `403` answer.
- Signature Version 2 requests for a bucket, signed for `/bucket/` and sent to `/bucket` as boto3 does, were
  `403 SignatureDoesNotMatch`.
- Memory mode: `APPEND`, `SETRANGE`, and `SETBIT` on an object dropped its labels, tags, and metadata.
- Memory mode: a whole structured write published `Modified` with `Created` false; it now publishes `Written`, with
  `Created` true for a new key, as Durable mode does.
- `pepperx_versioning_versions_created` and `pepperx_versioning_delete_markers_created` missed versions and markers made
  by RESP commands and expiry.
- Durable nodes starting together on a new or older database could run the same migration at once and fail. They now
  take turns, under a PostgreSQL advisory lock.

#### PepperX.Warden

- **Readiness.** `/v1.0/api/ready` answered `200` between the management API starting and the data plane starting,
  then `503` until Switchboard saw a node. It now goes from `503` to `200` once, and only when Switchboard sees a
  healthy node on every enabled surface.
- **Request history and health probes.** `RequestHistory.CaptureHealthChecks` applied only to the management port,
  so the edge's readiness probes on the REST data port (about 60 a minute) filled request history and the Home
  activity chart. Both ports now skip `/v1.0/api/health` and `/v1.0/api/ready` (any case, query string, or trailing
  slash) unless the setting is true.
- **Average latency counted connection lifetimes.** A RESP or MCP over TCP connection and an accepted WebSocket
  upgrade are each one request history entry whose `durationMs` is how long the connection was open (minutes or
  hours), and the summary averaged them with HTTP requests, so the Home KPI and the activity chart showed a request
  latency of about 24 seconds. The summary's `averageDurationMs` (and each bucket's) now covers requests only, and
  the new `totalConnections` and `buckets[].connectionCount` count the connection entries, which still count toward
  `totalCount` and keep their durations; the C#, JavaScript, and Python SDKs carry both. The Warden dashboard labels the figures "Average latency" ("Requests only,
  not open connections"), and the request inspector and list show a connection's duration as "Connection open".
- **Replica list.** `GET /v1.0/proxy/instances` reported a `version` only for the replica that answered, so behind
  the edge every other replica showed "Unknown"; every replica now publishes its version with its heartbeat (an
  `instance-version:` lease row), and an expired replica keeps showing the version it ran. A replica that stops
  without shutting down (killed, or its container recreated under a new ID) is listed as expired 30 seconds after its
  last heartbeat and removed 60 seconds after that, with its version and shutdown rows, instead of 10 minutes.
- **Uploads over 512 MiB** through the REST and S3 data planes answered `413` (and `502` at the edge); they now go up
  to the node's `Storage.MaxObjectBytes`.
- **More than ten TCP clients per node.** RESP and MCP over TCP connections were capped at ten per node per replica
  (the 21st RESP client of a two-node stack got "no PepperX node is available"); see `Backend.MaxTcpConnections`.
- **A stopped node** made requests sent to it wait for the 300-second request timeout until the health check took it
  out; they now fail over after `Backend.ConnectTimeoutMs`.
- **Rate-limited sign-ins** on the REST and WebSocket data planes carried `BadRequest`; they carry `TooManyRequests`.
- **Settings.** Undoing a change that waits for a restart through `PUT /v1.0/settings` was not saved, so the next
  restart applied the undone value. A busy management port logs and exits 1 instead of aborting; console logging
  works in containers without a terminal; `Telemetry.EnableLogs` had no effect and now exports log lines.
- **CORS.** Answers Warden builds on the REST, MCP over HTTP, and S3 ports, and their preflights, follow
  `Management.CorsOrigins`; a node's own `Access-Control-*` headers are replaced on forwarded responses;
  `/openapi.json` carries one `Access-Control-Allow-Origin`.
- **Replies and bodies.** Object write replies show Warden's container ID, not the node's `ctr_` ID.
  `token/details` reports `fullAccess`, roles, and permissions as `whoami` does. Backup lists that select no
  container ask the node, so a Memory-mode node's `NotSupportedInMode` reaches the caller. S3 `CreateBucket` and
  `DeleteBucket` write the same container audit events as REST. Adopt, release, and RESP index denials use the
  standard `AuthorizationDenied` body, the request-history 403 carries `requestId`, messages no longer end with
  .NET's `(Parameter 'name')`, and MCP argument errors use the node's wording.
- **OpenAPI** lists the user, role, permission, and credential filters, the creation-time filters, and the name
  orderings, and gives the right shapes for `GET roles/builtin` and credential create.
- **Telemetry.** The shared state store's calls, the backend stage, and the permission cache's hits and misses
  (`warden_cache_events_total`) were never recorded, and the Grafana dashboards counted replicas and nodes from a
  metric that does not exist; four panels were always empty.
- **The shared state store pools its connections** (up to 16), so key-authenticated requests no longer queue behind
  one round trip at a time.
- **S3 requests without a body that sign their `Content-Type` failed through the Docker edge.** The edge runs
  Switchboard 7.0.0, which forwards a body-less request without the client's content headers (fixed in Switchboard
  7.2.2), so `CreateMultipartUpload` with a content type (what `aws s3 cp` and boto3 send), an empty `PutObject`, and a
  `CopyObject` that replaces metadata reached Warden without the `Content-Type` they signed and got `403`. The edge now
  copies the client's `Content-Type` into `X-Forwarded-Content-Type`, and Warden uses it for the signature check on a
  body-less request from a trusted proxy that arrived without one (see [S3_API.md](docs/S3_API.md#through-warden)).
  The edge and its dashboard now run Switchboard 7.2.2, so the node also receives that content type and stores it.
- **`aws s3 cp` downloads failed through the Docker edge with `403 Authentication failed`.** The AWS CLI's CRT
  transfer client sends `Content-Length: 0` on its ranged `GetObject` and signs it; the edge (Switchboard) forwards a
  body-less request without a `Content-Length`, so Warden's canonical request had `content-length:` where the client
  signed `content-length:0`. Every such download (and the failures it counted toward the authentication rate limit,
  which then answered `SlowDown` to the next requests) failed. Warden now checks the signature of a body-less request
  that arrived without `Content-Length` or `Transfer-Encoding` as if it carried `Content-Length: 0`.
- Warden: a settings update refused for a field inside a nested section named only the top section and the property
  (`DataPlane.BaseDomains`); it now names the full path (`DataPlane.S3Protocol.BaseDomains`).
- Warden: `GET .../audit` ignored a `protocol` query parameter (the `AuditQuery` body already took it); it now filters.
- Warden: an upload whose payload hash is signed (`x-amz-content-sha256` a hex digest) and whose body is larger
  than Warden holds in memory for the decision (1 MiB) was forwarded without its hash being checked, and the node
  behind Warden, which verifies no signatures, stored it even when the body did not match. Warden now hashes such a
  body as it forwards it, holding back the last block until the hash is known: a mismatch is
  `400 XAmzContentSHA256Mismatch` and stores nothing, as on a node and on Amazon S3. The buffer counts against
  `DataPlane.HookBufferBudgetBytes` (`503 SlowDown` when it is full).

#### Dashboards and Docker

- **Warden dashboard, Govern > Access > Users** says where system administrators are. They belong to no tenant, so
  `admin@pepperx` is not listed under one; the page now links to System > Administrators.
- **Two scrollbars on some pages** (Request history among them): the visually hidden labels of table selection
  checkboxes were positioned against the page, not the workspace, so the page grew past the window and scrolled as
  a whole beside the workspace's own scrollbar. The workspace now contains them (both dashboards).
- **The Warden API Explorer's operation dropdown ran past the right edge of its card** (the card's inset plus a full
  width). It now fits the card, and any form control placed straight in a Warden card keeps inside its inset.
- **Copying on plain http** (both dashboards). Over http to a host other than 127.0.0.1 the browser offers no
  async clipboard, so copies take the hidden textarea fallback. Inside a dialog that fallback copied nothing, because
  the textarea was added outside the dialog and the focus trap pulled focus back off it; on iOS it selected nothing;
  and it left focus on the page body. The textarea now goes inside the open dialog, the text is selected with
  `setSelectionRange` too, and focus and any text selection are given back. The fallback runs inside the click, before
  any `await`, whenever the async clipboard is missing or the page is not a secure context.
- **Warden dashboard.** The tenant switcher lists every tenant; the summary cards count only the active tenant's
  data; object downloads send the session token; a remembered tenant that no longer exists is forgotten; the topbar
  no longer overlaps at 768 px; there is no gap between a table's pagination strip and its rows (both dashboards).
- **Warden dashboard Proxy page.** The banner named the replica that answered the node list while "This replica" in
  the replica table came from the replica list, two requests the edge can send to different replicas, so they named
  different replicas. Both now come from the node list's `reportedBy` (or, with no nodes, from the replica list), so
  they always agree. The replica table's help says when a stopped replica expires and leaves the list.
- **Warden dashboard role badge.** A user with the built-in `SecurityAdmin` role was badged "Viewer" (and `Auditor`
  and `TenantMember` likewise), because the badge only looked for writes on data resource types. The badge now
  recognises every built-in role by name, classifies custom roles by their grants, and adds Security administrator,
  Container administrator, Auditor, and Member. A user holding several roles gets the broadest: system administrator,
  tenant administrator, security administrator, container administrator, operator, auditor, viewer, member.
- **Warden stack.** Every SigV4 request through the edge failed with a signature mismatch until the edge preserved
  `Host`; `docker stop` killed a replica after 3 seconds while the edge still routed to it; the edge capped TCP
  connections per replica at ten; `.env` set a dashboard URL variable nothing read.
- **Grafana through the edge or Switchboard** (both stacks, http://127.0.0.1:3001) signed in, but every panel query
  failed with `403` "origin not allowed": the proxy forwards to `grafana:3000`, and Grafana refuses a signed-in
  `POST` whose `Origin` does not match the `Host` it sees. Grafana now also accepts the browser's address from
  `X-Forwarded-Host` (`GF_SECURITY_CSRF_ADDITIONAL_HEADERS`), and `GF_SERVER_ROOT_URL` is the published address, so
  the links Grafana builds point at it. Another origin is still refused.

### Removed

- **`WARDEN_BOOTSTRAP_PASSWORD`** from `docker/.env` and `compose.warden.yaml`: Warden's built-in default is the
  development password. Set `PEPPERX_WARDEN_BOOTSTRAP_PASSWORD` on the Warden service to choose another before the
  first start.
- **The Warden dashboard's "dashboard" compose profile**: the dashboard is a regular service of the Warden stack.
- **The Warden dashboard's Quick actions card and the Tenants, Users, and Credentials KPI cards**, replaced by
  call-to-action cards on Home.

### Security

The first three entries came with the images of 2026-12-18, the five after them with those of 2026-12-17. Earlier 0.3.0 images are affected.

- **PepperX.Warden: anyone could lock an access key or an email out.** Anyone who had seen an access key, for example in a presigned
  URL, could shut it out on every replica with ten bad requests, and anyone who knew an email could do the same with ten wrong
  passwords. Failures count per client address now, an IPv6 address with its /64 network, and per access key only when the address is
  unknown. An email has a limit of its own for guesses from many addresses, ten times as high, and an address that somebody signed in
  from with that email in the last 30 days is exempt from it. Open connections are no longer closed because of failed sign-ins.
- **PepperX.Warden: one tenant could cut all tenants off from a node by aborting uploads.** After five such uploads in a row Warden sent
  the node nothing for up to 5 minutes, on every surface, and answered `502`. Now only the health checks take a node out of rotation.
- **PepperX.Warden, RESP: `AUTH` waited for ever when the node took the connection and never answered**, for example because
  `backend.proxyProtocol` did not match the node's `Resp.ProxyProtocol.Enabled`. After 15 seconds the client now gets an error, the
  connection is closed, and the log says why.

- **PepperX.Warden, RESP: a tenant could make Warden authorize commands against one container while the node ran them in another**,
  including the node's own database 0, which tenants could then share. Warden now changes its view of a connection (container, `MULTI`,
  subscriptions, RESP version) only after the node's answer, closes the connection when an answer leaves the state in doubt, and never
  leaves a tenant's connection on a database of the node.
  It also sends plain-text (inline) commands to the node in the standard form, because the two read some of them differently.
- **PepperX.Warden: a caller could run a command that Warden had not authorized**, with a REST `/command` or `/transaction` body that has
  two property names that differ only in case. Warden now refuses such JSON on REST, WebSocket, and MCP. Names inside user data (tags,
  user metadata, object bodies, structured values) may still differ in case only.
- **PepperX.Warden: the MCP event stream (`GET /events`)** could be attached to the session of another principal whose session ID was
  known. Warden forwards only the session that it has checked.
- **PepperX.Warden: WebSocket messages that Warden cannot read**, sent by a system administrator without a tenant, are refused. They used
  to be forwarded. MCP messages with a repeated property get `-32600`; before, they gave an internal error or closed the connection.
- **RESP: commands that a client sent behind a blocking command could run in database 0 when the client hung up.** Through PepperX.Warden, a
  tenant could write and delete in the node's own database 0 this way. Such commands no longer run, as in Redis, and the connection no
  longer stays in `CLIENT LIST`.
- **Warden:** `Microsoft.Bcl.Cryptography` is pinned to 10.0.16, which clears the advisory NuGet reported (`NU1903`) for
  the version another package brought in.
- **PepperX remains unauthenticated by design.** A bare node, or the stacks in `compose.yaml` and
  `compose.memory.yaml`, must stay on a private network behind an application that does its own access control.
  Warden is the in-repository option for everything else.
- **Warden's Docker defaults are public**: `admin@pepperx` / `password`, the administrator API key, the token and
  secret keys, and `security.allowSecretsWithoutTls: true`. Change them, and terminate TLS, before the stack is
  reachable by anyone else. Warden logs a warning and writes a `ConfigurationWarning` audit record for insecure
  settings at every start.
- **Tenant isolation is checked on every protocol** by the `WardenBreach` suite and `smoke.py --warden breach`.
  Requests Warden cannot classify are refused, never forwarded; S3 keys with `.` or `..` segments are refused so the
  bucket a request names is the bucket the node sees.
- **No secrets in audit or history.** Failed sign-ins record the attempted access key or email only; request history
  redacts credentials in headers, query strings, and JSON bodies.

## [0.2.0] - 2026-12-07

PepperX 0.2.0 adds native Redis data types and a second deployment mode. The release is alpha.

### Upgrade notes

- **Schema migration 7 ("Native data types") runs at startup**, in one transaction, on the first
  0.2.0 node to start; the others find it applied. It adds columns to `extents` (`value_type`,
  `version`, `member_count`, `member_bytes`, `snapshot_utc`, `encoding_hint`, and the extent-reference
  columns), member tables for every data type, the Query Engine tables, and the `backups` and
  `backup_extents` tables. Existing objects, RESP strings, TTLs, and container settings are unchanged
  and read as strings.
- **Upgrade all Durable nodes together.** Stop every node, then start every node on 0.2.0. Do not run
  0.1.x and 0.2.0 nodes against the same database: a 0.1.x node does not know the member tables, and it
  skips the version 2 snapshot files that 0.2.0 writes for structured values, so it would serve those
  keys incorrectly and a rehydration it ran would leave them out.
- **There is no downgrade.** Copy the PostgreSQL and extent volumes before upgrading; once migration 7
  has run, the way back to 0.1.x is to restore that copy. See `docker/README.md`, "Upgrading a Durable
  stack to 0.2.0".
- **Keys become bytes, and migration 7 rewrites `extents`.** `extents.object_key`,
  `search_changes.object_key`, and `ts_rules.destination_key` change from `varchar(1024)` to `bytea`,
  converted with each key's exact UTF-8 bytes, so every existing key keeps its name. The conversion
  rewrites the `extents` table under an exclusive lock, so the first start on a large database takes
  longer; plan the upgrade window for it. Durable listings ordered by key change from the database's
  locale order to byte order (uppercase before lowercase). REST `?key=%XX` is now read as octets: valid
  UTF-8 percent-encoding means what it did, but an invalid sequence such as `%FF` now addresses that
  byte instead of U+FFFD. All nodes must run 0.2.0 together: an older node would misread the
  `KeyBase64` fields in events and extent headers.
- **Settings files need no changes.** Every new setting has a default. `Resp.CasRetryCount` is still
  accepted and ignored.
- **.NET 10 is required** to build the server or use the C# SDK; .NET 8 is no longer targeted.
- **Behavior changes to check** before upgrading: an in-place change to a structured value publishes
  a `Modified` event, not `Written`; a `GET` over RESP on a key that holds a structured value replies
  `WRONGTYPE`; and the janitor no longer deletes extent files that have no database row (it reports
  them). Details are under Changed.

### Added

- **Native data types, in both modes.** Strings (with bitmaps, bitfields, and HyperLogLog in Redis's
  exact representation), hashes with per-field expiry, lists, sets with per-member expiry, sorted sets,
  geospatial indexes, and streams with consumer groups. Each is stored in a structure built for it:
  PostgreSQL member tables in Durable mode, in-memory structures in Memory mode. A change touches only
  the members it changes.
- **Redis 8 types**: JSON documents (JSONPath and legacy paths, RedisJSON formatting), Bloom and Cuckoo
  filters (with `SCANDUMP`/`LOADCHUNK` in Redis's chunk format), Count-min sketches, Top-K, t-digest,
  time series (retention, duplicate policies, labels, compaction rules with every aggregator,
  `TS.MRANGE` with `GROUPBY`/`REDUCE`), and vector sets (HNSW, `Q8`/`BIN`/`NOQUANT`, `REDUCE`, `FILTER`
  expressions). `TYPE` replies with Redis's module type names.
- **Query Engine**: `FT.CREATE`, `FT.ALTER`, `FT.DROPINDEX`, `FT.INFO`, `FT._LIST`, `FT.SEARCH`,
  `FT.AGGREGATE`, `FT.CURSOR`, `FT.EXPLAIN`, `FT.EXPLAINCLI`, `FT.PROFILE`, aliases, dictionaries,
  synonyms, `FT.TAGVALS`, `FT.SPELLCHECK`, and `FT.CONFIG`, over hashes and JSON documents, with text,
  tag, numeric, geo, geoshape, and vector fields, query dialects 1 to 4, and Redis's scorers. The
  index is updated in the same atomic step as the write that changes a key, on every protocol.
- **RESP commands** for every type above, matching Redis 8.12.1 reply for reply, including error text,
  in RESP2 and RESP3. Also the Redis 8.12 additions `DELEX`, `DIGEST`, `MSETEX`, `INCREX`, `SET IFEQ`
  and related options, `LMOVEM`, `ZMOVE`, and `XNACK`; `SORT` and `SORT_RO`; `FLUSHALL`; the set-member
  expiry commands (`SADDEX`, the `SEXPIRE` family, `STTL`, `SPERSIST`); `COPY`, `RENAME`, `OBJECT`,
  `MEMORY USAGE`, `SCAN ... TYPE`; and `DUMP`/`RESTORE` in Redis's serialization format for every type,
  so a value dumped from Redis restores into PepperX and the reverse.
- **Transactions** (`MULTI`, `EXEC`, `DISCARD`, `WATCH`, `UNWATCH`), **pub/sub** (`SUBSCRIBE`,
  `PSUBSCRIBE`, `PUBLISH`, `PUBSUB`), **keyspace notifications** (`Resp.NotifyKeyspaceEvents` or
  `CONFIG SET notify-keyspace-events`, fired by writes on every protocol, expiry, and eviction), and
  **blocking commands** (`BLPOP`, `BRPOP`, `BLMOVE`, `BLMPOP`, `BZPOPMIN`, `BZPOPMAX`, `BZMPOP`,
  `XREAD BLOCK`, `XREADGROUP BLOCK`). In Durable mode all four work across nodes.
- **Server commands with real values**: `INFO` (every section), `COMMAND`, `COMMAND INFO`, `COMMAND DOCS`,
  `COMMAND COUNT`, and `COMMAND LIST` generated from Redis 8.12.1's command table, `CONFIG GET`/`SET`/
  `RESETSTAT`, `CLIENT`, `HELLO`, `RESET`, `TIME`, and `LASTSAVE`.
- **Structured values on every protocol.** REST `GET`/`HEAD /object`, S3 `GetObject`/`HeadObject`,
  WebSocket `ObjectRead`, and MCP `pepperx_object_read` return a structured value as a JSON envelope
  (`Content-Type: application/vnd.pepperx.value+json`); writing the same envelope with that content type
  creates or replaces a structured value. Paging with `?offset=&count=`, truncation at
  `Storage.MaxRenderMembers`, and the headers `x-pepperx-value-type`, `x-pepperx-member-count`,
  `x-pepperx-version`, and `x-amz-meta-pepperx-value-type`. See `DATA_TYPES.md`.
- **Command interface**: `POST /v1.0/containers/{container}/command` and
  `POST /v1.0/containers/{container}/transaction` (with `Watch` on key versions), the WebSocket `Command`
  and `Transaction` operations, and the MCP tools `pepperx_command` and `pepperx_transaction`. Arguments
  may be sent as base64 (`ArgumentEncoding`).
- **Search indexes over REST**: `GET /v1.0/containers/{container}/indexes` and
  `GET /v1.0/containers/{container}/indexes/{name}` (the `FT.INFO` fields as JSON).
- **Memory mode.** A single-node deployment that keeps everything in process memory and needs no
  PostgreSQL or extent volume. It is selected by `Storage.Driver` and `Database.Type` both set to
  `Memory`, or by `PEPPERX_MODE=Memory`; a mixed pair stops the node at startup. The `Storage.Memory`
  block sets the memory limit (`MaxMemoryBytes`; `0` is 75% of available memory), Redis's eight
  eviction policies, the eviction sample size, a per-object ceiling, active expiry, and lock stripes;
  `PEPPERX_MEMORY_MAX_BYTES` and `PEPPERX_MEMORY_EVICTION_POLICY` override them. The limit and policy
  change live through `PUT /v1.0/admin/settings`, `PUT /v1.0/admin/memory`, or `CONFIG SET`. Request
  history is a ring buffer (`RequestHistory.MemoryMaxEntries`) that is not counted against the limit.
  See `MEMORY_MODE.md`.
- **Memory administration**: `GET`/`PUT /v1.0/admin/memory` and `GET /v1.0/admin/memory/top-keys`, the
  WebSocket `Memory`, `MemoryTopKeys`, and `MemoryUpdate` operations, and the MCP tools
  `pepperx_memory_stats`, `pepperx_memory_top_keys`, and `pepperx_memory_update`. A Durable node
  answers `Applicable: false`.
- **Backups** (Durable mode). A backup of a container or of the node is a database record that
  references the extents of every object, copies no payloads, and keeps every extent it references
  from being destroyed. `POST`/`GET /v1.0/backups`, `GET`/`DELETE /v1.0/backups/{id}`, and
  `POST /v1.0/backups/{id}/restore` (into the same or a new container); the WebSocket `BackupCreate`,
  `BackupList`, `BackupRead`, `BackupDelete`, and `BackupRestore` operations; the MCP tools
  `pepperx_backup_create`, `_list`, `_read`, `_delete`, and `_restore`; `rehydrate --from-backup <id>
  [--clear]`; retention by `Backups.RetentionDays` and `Backups.MaxBackups`; and the `BackupCreated`,
  `BackupDeleted`, and `BackupRestored` events. See `BACKUPS.md`.
- **Settings**: `Storage.StructuredSnapshotDelaySeconds`, `Storage.MaxStructuredWriteBytes`,
  `Storage.MaxRenderMembers`, `Storage.MaxJsonDocumentBytes` (`PEPPERX_MAX_JSON_DOCUMENT_BYTES`),
  `Storage.VectorExactScanThreshold` (`PEPPERX_VECTOR_EXACT_SCAN_THRESHOLD`),
  `Storage.PendingExtentTimeoutSeconds`, `Resp.NotifyKeyspaceEvents`, `Resp.MaxTransactionCommands`,
  `Resp.MaxSubscriptionsPerConnection`, `Resp.PubSubOutputBufferBytes`, `Resp.StreamNodeMaxEntries`,
  `Resp.StreamNodeMaxBytes`, and `RequestHistory.MemoryMaxEntries`. `GET /v1.0/admin/settings` gains
  the `Memory`, `StructuredValues`, and `RespDataTypes` blocks, and `PUT` reports `AppliedLive` and
  `RestartRequired`.
- **Mode reporting**: `Mode` (`Durable` or `Memory`) in `GET /v1.0/api/health`, the WebSocket `Health`
  reply, `GET /v1.0/admin/stats`, RESP `INFO server`, and the startup banner. The statistics gain
  `KeysByType` and the `Memory`, `Snapshots`, and `Backups` sections.
- **Errors**: `InsufficientStorage` (507), `NotSupportedInMode`, `DataLossConfirmationRequired`,
  `InvalidValueEnvelope` (naming the JSON path), `CommandError` (with the Redis message), and
  `CommandNotAllowed`. S3 answers `503 SlowDown` when a Memory node is out of memory.
- **Events**: the `Modified` event type for in-place changes to structured values; `ValueType`,
  `Command`, `Version`, and `Reason` on events; and a `ValueTypes` filter on WebSocket subscriptions.
- **Telemetry**: the `pepperx.mode` resource attribute and instruments for data-type operations by
  family and command, keys by type, transactions, pub/sub, blocked clients, Memory mode (used, limit,
  RSS, keys, evictions, OOM rejections, keyspace hits and misses, expirations), snapshots, backups,
  retained extents, and unreferenced files; spans for Durable data-type transactions, snapshot passes,
  eviction passes, and active expiry passes; rate-limited log lines for eviction pressure, OOM refusals,
  and snapshot lag. Grafana dashboards `PepperX - Memory` and `PepperX - Data Types`, a Mode row on
  `PepperX - Overview`, and a Backups row on `PepperX - Storage`. See `TELEMETRY.md`.
- **Dashboard**: a persistent Memory-mode banner; keys by type on Home, with a memory gauge, hit rate,
  and evictions in Memory mode and snapshot lag in Durable mode; mode-aware Capacity; a `ValueType`
  column and filter and a viewer for every type in Objects; an envelope editor and a command console;
  a Query view for the Query Engine; a Backups page; a Connect page with client snippets; Memory,
  snapshot, and keyspace notification settings with live-versus-restart labels; and typed
  confirmations for a mode change and for restarting a Memory node.
- **SDKs (C#, Python, JavaScript)**: models for every envelope type, typed reads with paging and typed
  writes, `ExecuteCommand` and `ExecuteTransaction` with `Watch`, per-type convenience wrappers,
  search wrappers, backups, memory statistics and top keys (filtered by value type, over REST and
  WebSockets), live memory changes, settings reads and partial updates with the `Memory`,
  `StructuredValues`, and `RespDataTypes` blocks and the `AppliedLive` and `RestartRequired` lists,
  keys by type and snapshot counters in statistics, mode on health, restart with confirmation,
  typed errors for the new error codes, and a data-types walkthrough console app in each language.
- **Postman**: a `memoryBaseUrl` variable and the folders Data types, Redis 8 types and search, Memory
  mode, Backups, and Binary and empty keys, with saved responses and `pm.test` assertions on every request.
- **Docker**: `docker/compose.memory.yaml` (one Memory node and its dashboard, optional telemetry, no
  PostgreSQL, `mem_limit` from `PEPPERX_MEMORY_LIMIT`), `docker/config/memory.json`,
  `pepperx.memory.json`, the `PEPPERX_MEMORY_*` variables in `docker/.env`, and `--memory` for the
  factory reset scripts.
- **Tests**: suites per data type and per mode, Redis parity scripts that compare replies with Redis
  8.12.1 in RESP2 and RESP3, multi-connection scripts for transactions, pub/sub, notifications, and
  blocking, two-node cases for every cross-node behavior, a differential fuzz suite, and the
  `tests/redis-py/interop.py`, `tests/ioredis/interop.mjs`, `tests/RedisBenchmark.sh`, and
  `tests/newman.sh` scripts (with `.bat` versions where applicable). 5,384 cases on the console runner.
- **Analytics** (D41). Every request on every protocol (REST, S3, RESP per command, WebSockets, MCP
  over HTTP and TCP) is recorded into per-minute rollups: counts, errors by status class, bytes in and
  out, and latency split into time to first byte and total time (p50, p95, p99, p99.9 within 3.2%,
  exact average and maximum), plus request and response size distributions. Rollups are kept in four
  tiers (1, 15, 60, and 360 minutes, retained 26 hours, 8, 35, and 90 days by default), with sampled
  gauges for connections, multipart uploads, capacity, container and object counts, and keyspace and
  cache counters, plus slow requests, top keys, and client names. Durable mode stores them in
  PostgreSQL per node and merges every node at query time; Memory mode keeps them in memory under
  `Analytics.MemoryMaxBytes` (64 MiB), not counted against `MaxMemoryBytes` and lost on restart.
  Routes under `/v1.0/admin/analytics` (`series`, `breakdown`, `histogram`, `gauges`, `live`,
  `slow-requests`, `top-keys`, `catalog`, and `DELETE ?confirm=true`), the WebSocket `Analytics`
  operation, and the MCP tool `pepperx_analytics` (29 tools). Settings block `Analytics` (on by
  default; keys captured by default with `CaptureKeys`), `PEPPERX_ANALYTICS_ENABLED`, and
  `pepperx.analytics.*` instruments for the recorder. The dashboard gains an Analytics page.
  The SDKs gain the analytics reads over REST and WebSockets with typed models, the reset over REST,
  and the `Analytics` settings block; Postman gains an Analytics folder. See `ANALYTICS.md`.
- **Binary keys and the empty key.** A key is a byte string, as in Redis, in both modes: keys that
  are not valid UTF-8 round-trip exactly, `"\xff"`, `"\x80"`, and `"\xef\xbf\xbd"` are three keys,
  Durable keys may contain NUL, and `""` is a valid key over RESP and the command interface. `SCAN`
  and `KEYS` patterns match bytes, and keyspace notifications, blocking wake-ups, extent headers,
  backups, and events keep the exact bytes. JSON carries a key that is not valid UTF-8 as `Key` null
  plus `KeyBase64` (also `SourceKeyBase64`, `DestinationKeyBase64`, and `PrefixesBase64`); REST object
  routes take `?keyBase64=`, the command interface `KeyBase64` (and `Watch[i].KeyBase64`), WebSocket
  envelopes `KeyBase64`, and MCP tools `keyBase64`. The REST, S3, WebSocket, and MCP object operations
  refuse the empty key with `400` "The empty key is reachable only over RESP and the command
  interface."; listings show it as `"Key": ""`. S3 listings omit keys that are not valid UTF-8 or that
  XML 1.0 cannot carry, and S3 refuses a key containing NUL. The dashboard shows such keys in quoted
  form with a badge, and the SDKs accept byte keys and expose `KeyBytes`, `key_bytes`, and `keyBytes`.
  See `RESP_API.md` and `REST_API.md`.
- New documents: `DATA_TYPES.md`, `SEARCH.md`, `MEMORY_MODE.md`, `BACKUPS.md`, and `ANALYTICS.md`.
- **Request history `outcome` filter.** `GET` and `DELETE /v1.0/api/request-history` and
  `/request-history/summary` accept `outcome=failure` (status 400 or above) or `outcome=success`, the
  same split `TotalSuccess` and `TotalFailure` use.

### Changed

- **Atomic commands in Durable mode.** Every command runs in one PostgreSQL transaction under a per-key
  advisory lock, taken in ascending order for multi-key commands. `INCR`, `SETNX`, `GETSET`, `APPEND`,
  `SETBIT`, and the other read-modify-write string commands are now atomic across nodes without the
  compare-and-swap retry loop. `Resp.CasRetryCount` is obsolete and ignored.
- **`Modified` events.** An in-place change to a structured value (`HSET`, `LPUSH`, `JSON.SET`, and so
  on, on any protocol) publishes `Modified` with the value type and the command, where a subscriber to
  0.1.x would only have seen `Written`. Strings still publish `Written`. Clients that switch on the
  event type should handle `Modified` and the backup event types.
- **`ValueType` and `Version` in responses.** Object metadata, write responses, enumeration and search
  results, and events carry `ValueType`; metadata also carries `Version`, `MemberCount`, `MemberBytes`,
  and `EncodingHint` (`geo`, `hyperloglog`). `SizeBytes` of a structured value is its member byte total.
- **RESP replies follow Redis 8.12.1.** `GET` on a structured key replies `WRONGTYPE`; `INFO` and
  `COMMAND` report real values instead of fixed ones; unknown and unsupported commands reply with
  Redis's exact `unknown command` text.
- **Extent format.** Structured values are snapshotted to typed extent files in PXE1 format version 2,
  within `Storage.StructuredSnapshotDelaySeconds` of a change, and rehydration restores them from those
  snapshots. Strings are still written in format version 1, so their files are unchanged.
- **Unreferenced extent files are reported, not deleted** (D37). Every extent file write is preceded by
  a `Pending` intent row, and the janitor reclaims only intents that never committed (after
  `Storage.PendingExtentTimeoutSeconds`). A file that no database row names is logged at Warn, counted
  in `pepperx.storage.unreferenced_files` and `_bytes`, and listed by `rehydrate --mode Verify`; it is
  never deleted, because the database may be an older copy that does not know it. An extent that a
  backup references is kept in the new `Retained` state after its object is deleted or replaced.
- **Rehydration report.** It gains `StaleSnapshots` and `StructuredRestored`, and `ExpiredRemoved` now
  counts expired objects that were not restored (their files are kept). A rebuild from storage alone
  does not bring back `Retained` objects; restore those with `rehydrate --from-backup <id>`.
- **Caching** applies to strings only in Durable mode; structured values bypass it. A Memory node has
  no cache, and `GET /v1.0/containers/{container}/cache` answers `Applicable: false`.
- A Memory-mode node refuses rehydration and backups with `409 NotSupportedInMode`, and
  `POST /v1.0/admin/restart` requires `?confirmDataLoss=true`.
- A WebSocket request with an unknown operation now gets a `400` reply carrying its `RequestId`.
- **.NET 10 only.** The server, the test projects, the C# SDK, and the server image target `net10.0`
  alone. The image is built on `mcr.microsoft.com/dotnet/sdk:10.0-alpine` and runs on
  `mcr.microsoft.com/dotnet/runtime:10.0-alpine`.
- **Npgsql 11.0.0** (from 10.0.4), possible now that .NET 8 is no longer targeted. The full regression
  and two-node suites pass unchanged; no PepperX setting changes.
- The reference Redis in `docker/compose.test.yaml` is `redis:8.12.1` (from `redis:7.4`), pinned to
  `linux/amd64` so geospatial results match x86-64 Redis to the last digit.
- Every protocol's write path, expiry, and eviction now bump a key's `Version`, which `WATCH` and the
  transaction endpoint's `Watch` compare.
- **Listings ordered by key use unsigned byte order** in both modes (Durable used the database's
  locale order, Memory UTF-16 order), so the two modes list in the same order for the first time.
- **REST `?key=` is percent-decoded to octets**, so `?key=%FF` addresses byte 0xFF instead of U+FFFD.
- **SDK models: `Key` is nullable** (a breaking type change made during 0.2.0 development). Every
  response model that carries a key (C# `string?`, Python `Optional[str]`, JavaScript `string | null`)
  has `Key` null for a key that is not valid UTF-8; read `KeyBytes`, `key_bytes`, or `keyBytes` for the
  exact bytes. The C# typed helpers (`HashSetAsync` and the rest) gain `byte[]` key overloads.
- **Durable key length.** `Storage.MaxKeyBytes` is clamped to 1..2048 (default 1024, unchanged),
  counted in bytes, and enforced on every Durable path that creates or renames a key, with
  `ERR key exceeds Storage.MaxKeyBytes (1024 bytes) in Durable mode`. A long key on the Durable string
  path no longer reports `StringTooLong`, and structured values no longer fail inside PostgreSQL. Memory
  mode has no key limit over RESP, as in Redis. `GET /v1.0/admin/settings` reports it as `MaxKeyBytes`.
- **Request History moved into Analytics.** In the dashboard, Request History is the first view of the
  Analytics page and leaves the sidebar; the old `/requests` address redirects to
  `/analytics/requests` with its query string. Its routes, storage, and REST-only capture are
  unchanged.
- **REST response sizes are recorded.** `pepperx.http.server.response.body.size` was always empty; it
  is now recorded from the length of each response sent.
- **Home's "failed requests" link opens Analytics, Request history filtered to failures**, for the
  same window as Home (`/analytics/requests?range=<range>&outcome=failure`). Request history has a new
  Outcome filter, and it is reflected in the URL.
- **Dropdowns are as wide as their options**, not their container, so a container picker on a
  full-width card no longer opens a page-wide list. In filter grids they still fill their column.
- **Search is now "Find objects" and Query is now "Query engine"**, with subtitles that point to each
  other: Find objects matches object metadata (key prefix, label, tag); Query engine queries inside
  hashes and JSON documents through search indexes. The Query engine's search card is "Full-text query".
- **Analytics charts are twice as tall.**
- **Observability is the last section of the Analytics page** instead of its own sidebar entry.
  `/observability` redirects to it.

### Removed

- The `net8.0` target framework, everywhere.
- The compare-and-swap retry loop for `INCR` and the other read-modify-write string commands (see
  Changed).
- The janitor's deletion of extent files with no database row (see Changed).

### Fixed

- Keys with invalid UTF-8 bytes collided: every invalid sequence decoded to U+FFFD, so `SET "\xff" a`
  then `SET "\x80" b` made `GET "\xff"` return `b`. The empty key failed in Memory mode with the
  internal message `Value cannot be null. (Parameter 'Key')`.
- S3 `ListObjects` and `ListObjectsV2` ignored `delimiter` (no `CommonPrefixes`), sent `IsTruncated`
  without `NextContinuationToken`, ignored an incoming `continuation-token`, `start-after`, and
  `marker`, and reported `KeyCount` 0, so `aws s3 ls` of a prefix listed nested keys and clients could
  not page past `max-keys`. Listing now follows Amazon S3: common prefixes, v2 tokens and v1
  `NextMarker`, a correct `KeyCount`, and UTF-8 byte order in both modes (Durable listed keys in the
  database collation's order).
- S3 `GetBucketTagging` on a bucket without tags returned an empty `TagSet`; it now fails with
  `404 NoSuchTagSet`, as Amazon S3 does.
- The S3 error for a copy onto itself without `REPLACE` now carries Amazon S3's message.
- A Durable `EXEC` of 1,000 `SET`s took 7 to 12 s and could pass a client's 30 s timeout while another
  node read the same keys (T-TXN-24). The time was the transaction itself, not lock contention: each
  string file was flushed to disk (about 4 ms) one after another, and every queued command took its
  key's lock again. String files a command or transaction writes are now flushed together, in parallel,
  just before it commits, and locks the transaction already holds are not taken again: 3.1 to 4.8 s per
  `EXEC` run alone and 6.0 to 7.1 s inside a full suite run, with or without readers.
- Durable `FT.AGGREGATE` over many matches read their documents on one connection: 1,000 documents of
  a 1,000,000-document index took 15 ms on average (p99 46.5 ms for a `GROUPBY` on a non-sortable
  tag). Document loads of more than 100 keys now run in up to 8 parallel chunks: 4.5 ms on average, p99
  26.5 ms.
- Typed Memory engine calls stored the caller's byte arrays and returned the stored ones, so code calling
  the engine in process (and REST, WebSockets, and MCP) could change a stored value by changing an array
  it passed in or got back. Every typed call now copies both ways, as envelopes already did; the RESP
  handler sets the new `DataTypeContext.SharesBuffers` and skips the copies.
- Lazily expired set members notified `sexpired` (and `del`) on every command that read the set, in both
  modes, where Redis notifies only commands that name the member (`SISMEMBER`, `SMISMEMBER`, `SMOVE`) or
  work on the whole set (`SADD`, `SPOP`, `SRANDMEMBER`, the `STORE` forms of set algebra). Reads such as
  `SMEMBERS`, `SCARD`, `SSCAN`, `SINTER`, and `EXISTS` are now silent, and `SREM` counts expired members it
  names and notifies `srem`, as Redis 8.12.1 does.
- Lazily expired hash fields notified differently from Redis 8.12.1: Memory mode published `hexpired`
  on every command that read the hash, including `HGETALL`, `HKEYS`, `HLEN`, `HSCAN`, and `EXISTS`, and
  Durable mode published nothing when `HGET`, `HMGET`, `HEXISTS`, `HSTRLEN`, `HINCRBY`,
  `HINCRBYFLOAT`, or `HSETNX` met an expired field. Both modes now publish what Redis does: `hexpired`
  once for the named expired fields, or `del` when the field removed was the hash's last; `HGETDEL` and
  `HGETEX` publish `hexpired` for the fields they name only; reads that do not name the field are silent;
  and `HDEL` counts expired fields it names and publishes `hdel`.
- `HSET` over a hash field whose expiry had passed but that no command had removed yet replied 1 (a new
  field) in both modes; Redis 8.12.1 replies 0, because the field still exists until it is removed.
  `HSET` now counts such a field as existing (`HSETNX` still treats it as absent, as Redis does). The
  `HEXPIRE` family (`HEXPIRE`, `HPEXPIRE`, `HEXPIREAT`, `HPEXPIREAT`) replied -2 for such a field;
  Redis treats it as present, so a future time revives it with its old value (reply 1, `hexpire`), a
  past time deletes it (reply 2, `hdel`, then `del` when the hash empties), and `NX` and `LT` reply 0
  because the field has an expiry earlier than the new one. Both modes now do the same. `HPERSIST` and
  the `HTTL` family already replied -2, as Redis does.
- `stream-node-max-bytes` was fixed at 4096 (`CONFIG SET` refused it). It is now `Resp.StreamNodeMaxBytes`,
  settable live through `CONFIG SET` (memory units, Redis's range and errors) and
  `PUT /v1.0/admin/settings` (`RespStreamNodeMaxBytes`), and both engines and `DUMP` lay out stream
  nodes with it.
- MCP `initialize` and `server/discover` advertised the prompts, resources, completions, and logging
  capabilities, which PepperX does not serve; they now advertise only tools, and the methods behind the
  others answer `-32601`. `MCP_API.md` no longer says a schema violation is a JSON-RPC error: it is a
  tool error (`isError: true`), as MCP 2025-11-25 and later specify.
- REST `HEAD` on a structured value sent no `Content-Length`; it now sends the length of the JSON
  envelope a `GET` returns, and its `ETag`.
- S3 `GetObject` with a suffix range (`Range: bytes=-N`, which `aws s3api get-object --range` and the SDKs
  send) failed with `InternalError`; it now returns the last N bytes with `206` and `Content-Range`.
- REST `HEAD` on a string object sent `Content-Length: 0`; it now sends the object's size, as a `GET`
  would.
- `GET /v1.0/containers/{container}/indexes/{name}` did not decode the index name, so a client that
  percent-encoded `idx:users` got `404`.
- A `Written` event for a string written over REST, S3, WebSockets, or MCP always carried
  `Created: false` and no `Version`; it now reports both.
- A read that missed the per-container cache cached the object's metadata without its labels and
  tags.
- `Local` delete coordination released its lock on another thread after an `await`; it now uses an
  async-safe lock, and a local delete tombstones the extent before draining reads.
- Extent ids minted in the same millisecond could sort out of order and break paging; ids are now
  strictly increasing per process.
- MCP error messages carried the wrong prefix, and MCP results showed enum values as numbers instead of
  names.
- A WebSocket request with an unknown operation got no reply, and an unknown enum value in a
  WebSocket body produced a `500`.
- The Postman request that writes an object through the JSON envelope sent `Data` instead of
  `DataBase64`.
- Every latency histogram (seconds) was exported with the SDK's default bucket boundaries, which are
  meant for milliseconds, so every p50, p95, and p99 in Grafana read a fixed 2.5, 4.75, or 4.95
  seconds. The histograms now advise second-scale buckets from 0.5 ms to 5 minutes.
- Grafana: the overview's total request rate and HTTP error rates, and the data-types error rate,
  showed no data until every summed series existed (for example before the first 5xx or the first
  WebSocket request); they now count a missing series as zero.
- Setting `Mode` back to the running mode through `PUT /v1.0/admin/settings` (after an earlier switch)
  returned a data-loss warning that described the wrong mode; the warning is now judged against the
  running mode and is absent when the file returns to it.
- **S3 `UploadPartCopy`.** Since the S3Server 8 upgrade it answered 501 `NotImplemented`, because the
  library routes copies to its own `UploadPartCopy` callback, which PepperX had not set. It is wired
  again and now also honors the `x-amz-copy-source-if-*` conditions (412 `PreconditionFailed`), rejects
  a range outside the source with 416 `InvalidRange`, and accepts only the `null` source version id.
- **S3 `PutObject` ETag.** `PutObject` replied without an `ETag` header, so SDKs with checksum
  validation, `rclone`, and `s3cmd` saw none. It now returns the quoted MD5 of the stored bytes (the
  value `HeadObject`, `GetObject`, and `ListObjects` report), in both modes; an envelope `PutObject`
  returns the MD5 of the envelope bytes the client sent.
- **S3 `CopyObject`.** It answered 501 `NotImplemented`, because S3Server routes a copy to its own
  `Copy` callback, which PepperX had not set. It now copies within and across buckets, honors
  `x-amz-metadata-directive` and `x-amz-tagging-directive` (`COPY` or `REPLACE`) and the
  `x-amz-copy-source-if-*` conditions, and replies with `CopyObjectResult` (`ETag`, `LastModified`). A
  structured value copies as a structured value, as RESP `COPY` does; the module types `COPY` refuses
  are refused with 501 `NotImplemented`.
- **S3 `HeadObject` content type.** `HeadObject` of a string reported `application/octet-stream`
  instead of the stored content type that `GetObject` returns.
- **Memory-mode `COPY` keeps labels and tags.** A Memory-mode `COPY` dropped the source's labels and
  tags, which a Durable-mode `COPY` keeps.
- **Postman and CLI scripts.** The S3 folder gains Copy object and Get copied object, Put object
  and Head object check the ETag, and Upload part (copy) no longer accepts a 501 as a known gap.
  `tests/AwsCliTest.bat` runs `copy-object` (with and without `REPLACE`) and
  `tests/MinioClientTest.bat` a server-side `mc cp`.

### Known issues

- Inline commands (plain text without RESP framing, as `telnet` and `redis-benchmark`'s `PING_INLINE`
  test send) are not supported; the node does not answer them.
- With `OtlpProtocol` set to `http`, the OTLP exporter still posts to the endpoint URL without the
  `/v1/{signal}` path. Use `grpc`.
- In Durable mode, `PUBSUB` counts and the reply of `PUBLISH` count only the receiving node's
  subscribers, though delivery reaches every node. Keyspace flags `o`, `c`, and `m` are accepted and
  produce no events. `INFO keyspace` reports `expires=0`.
- Search indexes belong to one container, so `FT.*` commands sent from another RESP database do not see
  the indexes of database 0. `FT.SUG*` is not supported, and Chinese word segmentation is not ported.
- A structured value restored from a backup loses its metadata object.
- The `lrm` eviction policies of Redis 8.x are not supported.
- `HSETEX` over a hash field whose expiry has passed but that no command has removed yet differs from
  Redis 8.12.1: with `FNX` or `FXX` PepperX publishes no `hexpired` (Redis does), and with `KEEPTTL` it
  sets the field with no expiry, where Redis keeps the past expiry so the field stays expired.
- With a specific `Websocket.Hostname` or `Mcp.Hostname` (not `*`), the WebSocket and MCP HTTP
  listeners answer `404` to a request whose `Host` header names anything else, because both are built on
  `HttpListener`, which matches `Host` against the bound name. The shipped `*` accepts any `Host`; REST
  and S3 accept any `Host` either way.

## [0.1.4] - 2026-12-05

### Fixed

- **OTLP log export.** With `Telemetry.Logs` on, PepperX exported no log records at all, so
  `{service_name="PepperX"}` in Loki and the `PepperX - Logs` dashboard stayed empty while metrics and
  traces worked. Radiant's logs pipeline only exports records written to its own `ILoggerFactory`, and
  PepperX logs only through SyslogLogging's `LoggingModule`, which nothing connected to it. The telemetry
  module now forwards every line the logger emits into the OTLP pipeline, with `service.name`, the
  active `trace_id` / `span_id`, and mapped severity (`Debug`→DEBUG, `Info`→INFO, `Warn`→WARN,
  `Error`→ERROR, `Alert`/`Critical`/`Emergency`→FATAL, with the original name kept in
  `pepperx.log.severity`). The new `OtlpLogExport` suite checks this against an in-process OTLP/HTTP
  receiver.
- **`Logging.MinimumSeverity` is applied.** The setting was read but never given to the logger, which
  therefore wrote `Debug` lines regardless. It now filters the console, the log file, syslog, and OTLP
  export. An unrecognized value falls back to `Info` with a warning. With the default (`Info`), `Debug`
  lines no longer appear.
- **`PepperX - Logs` dashboard.** "Log Volume by Level" failed with a Loki `JSONParserErr` because it ran
  `| json` over plain-text log lines, and the `Level` variable was not used by either panel. Both panels
  now filter on the record's `severity_text` by the selected levels, and volume is grouped by
  `detected_level`.

### Changed

- Dependencies: Caching 5.1.5, Npgsql 10.0.4 (11.x drops .NET 8), PrettyId 2.0.3, SyslogLogging 2.4.2,
  Radiant 0.1.4, RedisRespServer 0.2.2, S3Server 8.1.2, Voltaic 2.4.1, Watson 8.0.0.
- Tests: Touchstone 1.1 (the xUnit runner moves to `Touchstone.Xunit2Adapter`), AWSSDK.S3 4.1.4,
  StackExchange.Redis 3.5.0, Microsoft.NET.Test.Sdk 18.12.0, NUnit3TestAdapter 6.4.0,
  xunit.runner.visualstudio 4.0.2, coverlet.collector 10.1.1. The console runner now takes Touchstone's
  standard options (`--suite`, `--test`, `--tag`, `--results`, `--html`, `--help`, ...).

### Known issues

- With `OtlpProtocol` set to `http`, the OTLP exporter posts to the endpoint URL as given, without the
  `/v1/{signal}` path, and the collector answers `404`. Use `grpc`. See [TELEMETRY.md](docs/TELEMETRY.md).

## [0.1.3] - 2026-12-05

### Added

- **Object expiry (TTL).** Any object may carry an absolute UTC expiry, set on write and changed or
  cleared afterwards on every protocol:
  - REST: `x-pepperx-ttl-seconds`, `x-pepperx-expires-utc`, or `x-pepperx-no-expiry` on a raw write (and
    on multipart initiate), `TtlSeconds` / `ExpiresUtc` / `NoExpiry` in the JSON envelope, and the new
    `PUT /v1.0/containers/{container}/object/expiry` with `Always`, `IfNoExpiry`, `IfHasExpiry`,
    `IfGreater`, and `IfLess` conditions. `GET` and `HEAD` return `x-pepperx-expires-utc`, and
    metadata, write, enumeration, and search results carry `ExpiresUtc`.
  - RESP: Redis semantics for `SET` (`EX`, `PX`, `EXAT`, `PXAT`, `KEEPTTL`, `NX`, `XX`, `GET`), `SETEX`,
    `PSETEX`, `GETEX`, `EXPIRE`, `PEXPIRE`, `EXPIREAT`, `PEXPIREAT` (with `NX`/`XX`/`GT`/`LT`), `TTL`,
    `PTTL`, `EXPIRETIME`, `PEXPIRETIME`, and `PERSIST`. `INCR`-family commands keep the TTL; `GETSET`
    and `MSET` clear it, as in Redis. Verified against a real Redis 7.4 by a differential test suite.
  - S3: the `x-amz-meta-pepperx-ttl-seconds`, `x-amz-meta-pepperx-expires-utc`, and
    `x-amz-meta-pepperx-no-expiry` user metadata on `PutObject` and `CreateMultipartUpload`; `GetObject`
    and `HeadObject` return `x-amz-meta-pepperx-expires-utc`. No lifecycle rules are emulated.
  - WebSockets: expiry fields on `ObjectWrite` and the new `ObjectUpdateExpiry` operation.
  - MCP: `ttlSeconds` / `expiresUtc` / `noExpiry` on `pepperx_object_write`, and the new
    `pepperx_object_set_expiry` tool.

  Expired objects are invisible to every operation immediately, before cleanup. A background sweeper
  (`Expiry` settings) deletes them in batches; it claims rows with `FOR UPDATE SKIP LOCKED`, so any
  number of nodes can sweep at once. Rehydration never restores an expired object.
- **Per-container default TTL.** `DefaultTtlSeconds` on container create and on the new
  `PUT /v1.0/containers/{container}/default-ttl` (MCP: `pepperx_container_set_default_ttl`). It applies to
  later writes that give no expiry of their own.
- **WebSocket change notifications.** The new `Subscribe` and `Unsubscribe` operations push `Written`,
  `MetadataUpdated`, `Deleted`, `ExpiryChanged`, and `Expired` events for objects, filtered by container,
  key prefix, and event type. Events fan out across the cluster through PostgreSQL `LISTEN`/`NOTIFY`.
  Delivery is at most once; each subscription has a bounded queue, and a slow consumer receives an
  `Overflow` message with the number of events it missed (`Notifications` settings).
- **Telemetry:** `pepperx_expiry_*` (expired-on-read, swept, sweep duration and runs, changes) and
  `pepperx_events_*` (published, delivered, dropped, subscriptions) metrics, with panels on the
  `PepperX - Workflows` Grafana dashboard.
- **Dashboard:** an Expires column in object lists and search, an expiry editor on the object detail,
  an expiry choice on upload, and the default TTL on container create and edit.
- **SDKs (C#, Python, JavaScript):** expiry options on writes, `UpdateExpiry` and
  `SetContainerDefaultTtl` calls, `ExpiresUtc` on object models, and WebSocket subscribe/unsubscribe
  with notification and overflow callbacks.
- **Deployment shapes.** `docker/compose.yaml` reads every published port, the image version, the
  project name, and the OTLP endpoint from `docker/.env`, and splits the stack into profiles: the second
  node is in `cluster` and the observability services in `telemetry`. With both profiles (the default in
  `.env`) the stack is unchanged; with neither, it is a single node plus PostgreSQL and the dashboard,
  which can send telemetry to an existing collector and run beside another stack without port clashes.
  See `docker/README.md`.
- **Tests:** suites for expiry on every protocol, expired-but-unswept objects, the sweeper on two nodes,
  migration of existing data, rehydration, RESP parity against real Redis, and notifications (254 cases,
  run by the console, xUnit, and NUnit runners). The console runner accepts `--suite <id>`.

### Changed

- **Schema migration 6** (applied automatically on startup) adds a nullable `expires_utc` column and a
  partial index to `extents`, `default_ttl_seconds` to `containers`, and object-expiry columns to
  `multipart_uploads`. Existing objects get no expiry. Earlier versions do not understand an object's
  expiry, so do not run 0.1.2 or earlier nodes against a database after a 0.1.3 node has migrated it.
- **Extent header.** Extents written with an expiry record it in a new, optional header field, and an
  expiry changed later is recorded in a `{extentId}.expiry` file beside the extent, so rehydration
  restores it. Readers that predate 0.1.3 ignore both; extents written earlier read unchanged.
- WebSocket response envelopes now include `"Type": "Response"`, so clients can tell replies from
  pushed notifications. The field is additive.
- CORS responses allow the expiry request headers and expose the `x-pepperx-*` response headers to
  browser code.
- RESP `COMMAND COUNT` reports 46.

### Fixed

- A container whose objects have all expired can be deleted without `force`.

## [0.1.1] - 2026-10-03

### Added

- **Protocol-library telemetry.** The OpenTelemetry pipeline now also subscribes to the meters and
  activity sources that S3Server 8.1, RedisRespServer 0.2, and Voltaic 2.2 ship (`S3Server`,
  `RedisRespServer`, `Voltaic`). Their metrics (S3 pipeline stages and signature validation, RESP
  dispatch, MCP tool-call stages and schema validation) reach Prometheus, and their spans nest under
  PepperX's protocol spans in Tempo. A new `LibraryTelemetry` test suite fails if a library renames them.
- **`build-all.sh`, `build-server.sh`, `build-dashboard.sh`**, the macOS/Linux counterparts of the
  `.bat` image build scripts.
- **S3 multipart upload.** The S3 surface now implements `CreateMultipartUpload`, `UploadPart`,
  `UploadPartCopy`, `CompleteMultipartUpload`, `AbortMultipartUpload`, `ListParts`, and
  `ListMultipartUploads`. Parts stage on shared storage and are assembled into a single immutable object
  on completion, so a multipart-assembled object is indistinguishable from one written in a single
  `PutObject`. The AWS CLI and SDKs use multipart automatically for large objects. Parts and their
  metadata are shared cluster-wide, so an upload may be started on one node and completed on another.
  Non-final parts must be at least 5 MiB; uncompleted uploads expire after the container's
  `MultipartUploadExpiryDays` when set, otherwise the system-wide `S3.MultipartUploadExpiryDays`
  (default 7), and are reclaimed by the janitor. `ListParts` and `ListMultipartUploads` are paginated.
- **Content MD5 on every object.** Objects now record an MD5 alongside the existing SHA-256, computed in
  the same streamed write pass. Exposed over REST as the `Md5` field on object write/metadata responses
  and the `x-pepperx-md5` response header.
- **Full multipart upload over the REST API.** The complete lifecycle is now available natively over
  REST, not just S3: `POST /v1.0/containers/{container}/multipart-uploads?key=` (initiate),
  `PUT …/multipart-uploads/{uploadId}/parts/{partNumber}` (upload a part, or copy one from an existing
  object via `x-pepperx-copy-source`), `GET …/multipart-uploads/{uploadId}/parts` (list parts, paginated),
  `POST …/multipart-uploads/{uploadId}/complete` (assemble), plus `GET …/multipart-uploads` (list
  in-progress) and `DELETE …/multipart-uploads/{uploadId}` (abort). Individual parts can be inspected and
  managed: `GET …/parts/{partNumber}` returns a part's metadata (size, MD5/ETag, SHA-256, timestamp) and
  `DELETE …/parts/{partNumber}` discards a single staged part; the parts list now includes each part's
  SHA-256 alongside its MD5. In-progress uploads (and, per upload, their parts) are surfaced and
  manageable in the dashboard (a dedicated Uploads page and an upload-detail parts modal).
- **Per-container multipart-upload expiry.** A container may override the system-wide
  `S3.MultipartUploadExpiryDays` with its own `MultipartUploadExpiryDays` (`1` to `365`, `null` inherits the
  default). The value can be set on create (alongside `Cache` and `RespDatabaseIndex`) or changed later
  via the new `PUT /v1.0/containers/{container}/multipart-expiry` endpoint (body `{"Days": <int|null>}`,
  `null` clears the override); it is returned as `MultipartUploadExpiryDays` on every `ContainerResponse`.
  At initiate time the server stamps each upload's `ExpiresUtc` from the container's value when set,
  and the janitor still purges by that stamped `ExpiresUtc`.
- **S3 ranged / large-object downloads.** `GetObject` now honors `Range` requests, returning `206 Partial
  Content` with a `Content-Range: bytes start-end/total` header (via S3Server 7.3.1's `S3Object.TotalSize`).
  Ranged/multipart downloads over `aws s3 cp`, the AWS SDKs, and `mc cp` now round-trip large objects
  byte-for-byte in both directions.

### Changed

- **Dependencies updated (October 2026):** S3Server 7.3.2 -> 8.1.0, Voltaic 2.0.0 -> 2.2.1,
  RedisRespServer 0.1.1 -> 0.2.0, Caching 5.0.1 -> 5.1.2, SyslogLogging 2.2.2 -> 2.3.1, Watson
  7.2.0 -> 7.2.2; tests: AWSSDK.S3 4.0.104.1, NUnit 5.0.0, coverlet.collector 10.1.0, and Touchstone
  0.2.0. Voltaic 2.1+ follows the MCP specification more strictly: stateless `2026-07-28` requests
  must carry the revision and `clientCapabilities` in `params._meta`, a stateless `ping` is
  method-not-found (the revision removed it), and stateless results carry `serverInfo` in `_meta`.
- **Dependencies updated to the latest stable releases**, including Voltaic 2.0.0 (from 0.6.0), Watson
  7.2.0, SerializationHelper 2.1.0, SyslogLogging 2.2.2, AWSSDK.S3, StackExchange.Redis 3.3.1, and the
  test SDK and adapters. Voltaic makes MCP work for clients on the stateless `2026-07-28` revision,
  such as Claude Code 2.1.x. Results under that revision carry `resultType` and cache hints, and
  `initialize` never negotiates a stateless revision.
- **MCP `tools/list` carries only the 16 PepperX tools.** Voltaic's `ping`, `echo`, `getTime`, and
  `getSessions`/`getClients` demo tools are gone. `getSessions` returned every client's
  `Mcp-Session-Id`, enough to read or end another client's session.
- **MCP `ping` returns `{}`** as the specification requires, instead of the demo tool's `"pong"`.
- **MCP tools are reachable only through `tools/call`.** Sending a tool name as a bare JSON-RPC method
  returns `-32601`; it used to run the tool and skip argument validation.
- **MCP tool arguments the schema does not declare are rejected** before the tool runs, with a tool
  error (`isError: true`) naming the argument (`... has unexpected property '<name>'`), so the model
  can correct the call. Misspelled or unsupported arguments used to be dropped silently. Tag values
  must be strings.
- **`pepperx_container_list` and `pepperx_container_enumerate` publish their own schema** (`prefix`,
  `maxResults`, `continuationToken`). They used to advertise `container`, `labelsFilter`, and
  `tagsFilter` and then ignore them. An agent looking for labelled objects passed those filters and
  received an unfiltered container list.
- **MCP servers report the PepperX version** in `serverInfo` instead of Voltaic's default `1.0.0`.

- **S3 ETag is now MD5-based and consistent across operations.** `GetObject`, `HeadObject`, and
  `ListObjects` all report the same ETag for a given object: a plain MD5 hex for a single-`PutObject`
  object, and the standard `hex(MD5(concat of part MD5s))-N` multipart form for a completed multipart
  object. Previously `GetObject` returned an MD5 while `HeadObject`/`ListObjects` returned the SHA-256;
  a client reading the SHA-256 out of the S3 ETag field will now see MD5.

### Fixed

- **`RecordsRemaining` on continuation-token pages.** Paged container and object enumeration computed
  the remaining count as the total minus the current page, ignoring pages already consumed. Five records
  paged by two reported 3, 3, 4 instead of 3, 1, 0. When the last page was exactly full, `EndOfResults`
  was false and a token was issued for an empty extra page. This affected REST, WebSockets, and MCP.
- **MCP enumeration can page.** The enumerate, list, and search tools accept `continuationToken`.
  Previously an MCP client could only ever see the first page.

- **Force-deleting a container with in-progress multipart uploads.** Container deletion now purges any
  in-progress multipart uploads (rows and staged parts) before removing the container. Previously the
  `multipart_uploads` → `containers` foreign key caused the delete to fail with a 500.

## [0.1.0] - 2026-07-23

First alpha. Everything below works and is tested, but interfaces and the on-disk extent
format may still change before 1.0.

### Storage

- Containers holding immutable extents. An object is a key, a binary payload, and metadata in
  three forms: labels (flat list), tags (key-value), and a freeform JSON object.
- **PXE1 self-describing extent format.** Each file carries its own key, labels, tags, metadata
  object, and SHA-256 checksum in a header ahead of the payload, so raw storage is sufficient to
  reconstruct the metadata database.
- **Atomic replace.** Writing an existing key creates a new extent and repoints the key; last writer
  wins and in-flight readers finish safely against the old extent.
- **Dual persistence.** PostgreSQL indexes metadata for search; extent files are the system of
  record. `POST /v1.0/admin/rehydrate` verifies, repairs, or fully rebuilds the database from storage.
- **Per-container caching.** An optional in-memory read/write-through cache per container (FIFO or
  LRU, bounded by object count and memory, with a per-object admission ceiling), enabled by default
  on new containers. Reads are served from memory on a hit and validated against the active extent so
  the cache stays coherent across nodes; writes are write-through and deletes evict first. Configured
  per container via `PUT /v1.0/containers/{container}/cache`, the dashboard, or the create request;
  settings persist in the metadata database via a startup migration.

### Protocols

- **REST** (8000): the complete surface, with a generated OpenAPI document and Swagger UI.
- **S3** (8001): buckets, objects, and tags. Compatible with the AWS CLI and SDKs, including the
  AWS streaming-signature upload format.
- **WebSockets** (8002): REST-equivalent operations over one connection, correlated by `RequestId`.
- **MCP** (8003 HTTP / 8004 TCP): 16 tools for LLM agents, each publishing a full JSON Schema.
- **RESP** (6379): Redis string commands over durable storage. Any Redis client works. A database
  index maps to the container `resp{n}` by default; a container may also claim a specific RESP database
  index (`PUT /v1.0/containers/{container}/resp-index`, unique across containers) so a numeric `SELECT`
  reaches an arbitrarily named container.

All five share one namespace: an object written over any protocol is readable over the others.

### Clustering

- Stateless nodes coordinating only through PostgreSQL and shared extent storage.
- Node heartbeats with liveness tracking and janitor-based reaping.
- **Cluster-wide delete coordination.** Deletes tombstone the extent, drain in-flight read leases
  across every node, and only then destroy the payload, so a read that has begun always completes.

### Operations

- React admin dashboard: containers and objects, cross-container metadata search, capacity and
  cluster health, request history with a traffic chart, and an API explorer driven by the node's own
  OpenAPI document. Available in English, Spanish, French, German, Chinese, and Japanese.
- Request history capture with time-bucketed summaries, body truncation limits, and path exclusions.
- `GET /v1.0/admin/settings`: non-secret configuration view, deliberately omitting the database
  password and S3 static keys.
- Docker images for the server and dashboard, a two-node compose stack, and factory reset scripts for
  Windows and POSIX.

### Clients

- SDKs for C#, Python (sync and async), and JavaScript/TypeScript, covering REST and WebSockets.
- Postman collection and environment.
- Cross-SDK verification: each SDK writes a canonical object and the other two read it back
  byte-for-byte.

### Testing

- Runner-agnostic [Touchstone](https://www.nuget.org/packages/Touchstone) suites executing
  identically under a console runner, xUnit, and NUnit.
- `Test.Performance` harness with eight workloads reporting throughput and latency percentiles.
- Dashboard component tests plus two Playwright sweeps: every route at three widths in both themes,
  and four locales checked for overflow and text direction.

### Notes

PepperX is unauthenticated by design. It is backend infrastructure meant to sit behind a service
that performs its own access control. See [Security](README.md#security) before deploying.

[0.5.0]: https://github.com/jchristn/PepperX/compare/v0.4.0...v0.5.0
[0.4.0]: https://github.com/jchristn/PepperX/compare/v0.3.0...v0.4.0
[0.3.0]: https://github.com/jchristn/PepperX/compare/v0.2.0...v0.3.0
[0.2.0]: https://github.com/jchristn/PepperX/compare/v0.1.4...v0.2.0
[0.1.4]: https://github.com/jchristn/PepperX/compare/v0.1.3...v0.1.4
[0.1.3]: https://github.com/jchristn/PepperX/compare/v0.1.1...v0.1.3
[0.1.1]: https://github.com/jchristn/PepperX/compare/v0.1.0...v0.1.1
[0.1.0]: https://github.com/jchristn/PepperX/releases/tag/v0.1.0
