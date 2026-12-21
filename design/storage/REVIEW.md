# Review of the shard format and the write path (ST0.3)

Reviewed on 2026-12-19, branch `feature/storage-backend` at `aeb7633f`, by a Claude agent (Opus 5.5) that did not write
the plan. It covers the sections of [`archive/STORAGE_BACKEND_PLAN.md`](../../archive/STORAGE_BACKEND_PLAN.md) on the shard format,
placement, writes, reads, erasure coding, deletes, repair, and rebuild, read against the code in `src/PepperX.Core`.
Nothing was run. The findings come from reading.

The design holds up in its main choices: PostgreSQL as the only authority, immutable shards, rows written before bytes,
and a quorum of fsynced answers before the commit. The eight Blockers are in the details of those choices. ST2 and ST6
should not start until the Blockers are settled: 2, 3, and 5 change the file format, its naming, or the key of
`extent_shards`, and the others change which rows may be trusted.

A **Blocker** can lose acknowledged data, delete a live shard, or cannot be built as written. A **Major** fails requests
that should succeed, leaves data with less protection than reported, or loses it only after a second fault. A **Minor**
is a gap or an ambiguity.

| # | Severity | Finding | Lands in |
|---|---|---|---|
| 1 | Blocker | The orphan sweeper deletes live data when the database is behind the disks | ST8.3 |
| 2 | Blocker | The header holds values that are known only after the body | ST2.2 |
| 3 | Blocker | The user's metadata is in one shard only | ST2.2, ST6 |
| 4 | Blocker | Shard rows are not tied to every commit that makes an extent live | ST6.2, ST8.2 |
| 5 | Blocker | Two repairs can choose the same generation, and the loser deletes the winner's shard | ST6.1, ST9.3 |
| 6 | Blocker | Retried shard deletes break the rule that protects shared extents | ST8.1 |
| 7 | Blocker | A rebuild that wants a complete generation rejects healthy, repaired extents | ST13.2 |
| 8 | Blocker | A deferred flush can report success for bytes that are not on disk | ST2.3, ST6.5 |
| 9 | Major | `MinWriteShards` may allow an acknowledgement with no redundancy | ST4.2 |
| 10 | Major | A failed shard cannot be retried from a body that was already consumed | ST6.2 |
| 11 | Major | A shard that arrives after the quorum has no defined fate | ST6.2, ST2.3 |
| 12 | Major | Fixed timeouts abort or reclaim transfers that are still moving | ST6.2, ST8.2, ST9.3 |
| 13 | Major | A repair or a move removes a shard that a reader is still using | ST6.3, ST9.3 |
| 14 | Major | An unreachable storage node can look like a missing object | ST6.3 |
| 15 | Major | Repair has no trusted digest for a shard that never landed | ST6.2, ST9.3 |
| 16 | Major | An unmounted disk comes back as an empty, healthy volume | ST2.4, ST3 |
| 17 | Major | One controller's view can mark the whole cluster down | ST3.3 |
| 18 | Major | Multipart parts have no extent state that survives the janitor | ST12.3 |
| 19 | Major | A quorum refusal during multipart completion destroys the upload | ST12.3 |
| 20 | Major | Mutable system objects and expiry sidecars have no version | ST12.1, ST12.2 |
| 21 | Major | A rebuild brings back deleted objects and refused writes | ST13 |
| 22 to 27 | Minor | Stripe layout, digest comparison, abandoned writes, shard lookup, placement wording, plan facts | various |

## Blockers

### 1. The orphan sweeper deletes live data when the database is behind the disks

The plan deletes any file older than `OrphanGraceSeconds` that has no row, "because every legitimate shard is written
down before it is written". That is true of the database that recorded the write. It is false after PostgreSQL is
restored from a backup, after a failover to a replica that lagged, and at the start of a metadata rebuild (ST13).

*Scenario.* An operator restores last week's dump. Every object written between the dump and yesterday now has shards on
all its storage nodes and no row. The files are older than 24 hours, so the first sweep deletes all copies, possibly
before the operator has opened the rebuild documentation. With an empty database the sweep deletes everything.

Today's code takes the opposite position on purpose. `JanitorService.ReportUnreferencedFilesAsync` only reports, and
`ExtentReclaimer` says "Nothing is ever destroyed because a row is missing" (D37).

*Fix.* Delete a file only on positive evidence: a row that says `Deleting`, or an extent row whose same shard index is
`Durable` at a higher generation. Report every other unknown file, keep it, and let an operator purge it. The ST8
acceptance text has to change with this, since files from an intent lost in a PostgreSQL crash will then remain until
purged. The restore runbook should also keep the janitor off until the rebuild is done: a `Pending` row in the
restored copy may name a write that has since committed, a hazard that exists today.

### 2. The header holds values that are known only after the body

The header comes first and contains `extentSizeBytes`, `extentSha256`, and, in shard 0, the `ExtentHeader`. None of
these is complete until the last byte has arrived. A chunked upload has no size in advance. `ExtentHeader` also carries
`SizeBytes`, `Sha256`, `Md5`, and the flexible checksum, which `ObjectWriteService.StampChecksum` fills in at the end
of the stream. The comment beside that code says it relies on drivers that "read the whole payload before they write
the extent header". `DiskExtentStorageDriver.WriteAsync` does so by staging a payload over 64 KiB in a temp file and
then copying it behind the header.

*Scenario.* The Distributed driver streams as planned and writes the header first. The size and digests are zero or
empty in every shard, and S3 checksums vanish on read, because `ObjectReadService.TakeHeaderAttributes` takes them from
the stored header. The alternative, staging on the controller, breaks goal 4 and writes the data twice.

*Fix.* Split the metadata. The leading header keeps what is known at the start (extent ID, container, shard index,
generation, scheme, `k`, `m`, chunk size). A trailer after the body holds the chunk CRCs, sizes, digests, and the final
`ExtentHeader`, followed by its own length, a CRC32C over header and trailer, and the closing magic, so a reader finds
it from the end of the file. The controller sends the trailer as the last frame of the PUT body, and the storage node
answers only after it has checked it.

### 3. The user's metadata is in one shard only

Only shard 0 carries the `ExtentHeader`. A replicated extent therefore has three copies of the payload and one copy of
its labels, tags, content headers, and version ID. For an erasure-coded extent, parity covers the body, so "reconstructs
it from enough EC shards" is not possible.

*Scenario.* The node with shard 0 burns down. Two replicas are intact, but repair has no source for the header it must
write into a new shard 0. Most of those fields can still be read from PostgreSQL. The freeform metadata object cannot:
`extents` stores only `has_metadata_object`, and `ObjectReadService` and `RewriteMetadataAsync` read the object itself
from the extent header. It is acknowledged user data, and one node failure loses it.

*Fix.* Put the complete `ExtentHeader` in the trailer of every shard: all replicas, data shards, and parity shards. The
metadata object is at most 1 MiB by default, and usually absent.

### 4. Shard rows are not tied to every commit that makes an extent live

Step 5 promotes the shard rows "in the commit that promotes the extent", as if there were one. In the code an intent row
becomes live or kept in four ways:

| Path | Statement |
|---|---|
| String writes, through `InsertExtentAsync` | `PromotePending` updates the row |
| Other value types, through `InsertExtentAsync` | `ConsumePending` deletes the row, then inserts it again |
| Structured snapshots, through `RecordSnapshotAsync` | `PromoteSnapshot` |
| Snapshots that only a backup needs | `SettleSnapshotReturning`, to `Retained` |

*Scenario.* `PromoteSnapshot` makes a snapshot current and nothing touches its shard rows. After 3,600 seconds the
janitor finds `Pending` shards and deletes the files of a live snapshot. The second path has a trap of its own, though I
found no caller that reaches it today: if `extent_shards` references `extents` with `ON DELETE CASCADE`, like most child
tables here, the delete removes the shard rows just before the extent goes live. There is also a race. A controller
paused past the timeout can commit the extent while the janitor, judging shard rows by their own age, has already
removed them.

*Fix.* Write one SQL function, `promote_shards(extent_id, landed[])`, and call it inside all four paths. It must raise
when fewer rows are still `Pending` than the writer counted in its quorum, so the commit rolls back. The janitor never
judges a shard of a first write alone: it locks the `Pending` extent row, as `ReclaimAsync` does, and takes the shards
with it. Replace the delete and insert of the second path with an update.

### 5. Two repairs can choose the same generation, and the loser deletes the winner's shard

The plan says a repair writes "a new generation" and never says who allocates it. Claims expire, so a repairer that
paused and its replacement can both be working on one shard.

*Scenario.* Controller A claims the repair of shard 2 at generation 0, plans generation 1, and pauses. The claim is
given to B, which also plans generation 1, writes it, and commits. A wakes up and writes the same file name. If both
chose the same volume, A's rename replaces B's file. A then sees that its swap lost and cleans up by deleting
`{extentId}.2.1.pxs`, which is the live shard. The plan's claim that "a stale delete can never remove the new copy"
holds only if a generation has one owner. A late corruption report has a similar fault: a bad shard reported at
generation 0 can mark its healthy replacement `Corrupt`.

*Fix.* Make the primary key `(extent_id, shard_index, generation)`. Allocate by inserting the `Pending` row with
`max(generation) + 1` while holding the extent's row lock, after checking that the extent is in a state worth repairing.
Every PUT is create-only on the storage node, so an existing name is refused. The swap is conditional on the claim
token, on the new row still being `Pending`, and on the old row being the one the job was given. Every delete and every
bad-shard report names the volume and the generation. The swap must commit synchronously, unlike the intent rows, since
the old files are deleted on the strength of it.

### 6. Retried shard deletes break the rule that protects shared extents

Today `PostgresqlBackupMethods.ReclaimAsync` locks the extent row, checks for references, deletes the file, and deletes
the row, all in one transaction. No reference can appear halfway. The plan keeps the extent row while shard deletes are
retried across transactions, possibly for days while a node is down.

*Scenario.* A delete leaves the extent `Deleting` with two of three shards gone. A restore then asks
`CanShareFileAsync`, whose query accepts `Deleting` extents in an unversioned container, and creates a live object that
shares this extent. The retry deletes the third shard. The object was restored successfully and has no payload.

A second fault has the same cause. If the driver throws instead, because one storage node is down, the transaction
rolls back and the row stays `Deleting`. One such extent fails its whole reclaim batch, which is then repeated one extent
at a time on every pass. `JanitorService` also fetches `ListDeletingAsync(100)` ordered by ID, so a hundred such rows at
the front take up all of that step. Each attempt holds a database connection and row locks during network calls.

*Fix.* Add a terminal extent state, `Destroying`. One short transaction locks the row, checks references, moves the
extent to `Destroying` and its shard rows to `Deleting`, and commits. No sharing query accepts `Destroying`. The shard
deletes then run outside any transaction, ordered by next attempt time, and the last one to finish removes the
extent row.

### 7. A rebuild that wants a complete generation rejects healthy, repaired extents

A generation belongs to one shard and rises when that shard is rewritten. ST13 groups shards "by extent ID and
generation" and keeps "the newest complete generation".

*Scenario.* An EC 4+2 extent has shards 0 and 1 repaired last month (generation 1), shard 2 moved by a rebalance, then
moved again (generation 2), and shards 3 to 5 untouched (generation 0). All six are healthy. No generation has four
shards, so the rebuild reports the extent as incomplete and does not restore it.

*Fix.* Group by extent ID, then take the highest valid generation of each shard index on its own. Payloads never change
under an extent ID, so shards of different generations always fit together. The extent is readable when `k` distinct
indexes are valid (one for replication).

### 8. A deferred flush can report success for bytes that are not on disk

`PostgresqlEngineSession.FlushStagedAsync` writes the files of a transaction with `deferFlush: true`, calls
`FlushAsync(locations)`, and commits. `FlushAsync` returns a plain `Task`. The plan adds that "the quorum then counts
flush answers" without saying per what.

*Scenario.* A `MULTI` writes 50 strings. A storage node loses power after it answered the writes and comes back before
the flush. It finds the files, some with holes, fsyncs them without error, and answers success. The controller counts
it toward the quorum and commits. The same happens if an fsync fails and the flush is retried: Linux reports the error
once and the retry succeeds on pages that were dropped. If the count is per node instead of per extent, an extent can
also commit below its own quorum, because 50 extents have 50 different sets of nodes.

*Fix.* The write answer returns the storage node's boot ID and the flush request repeats it with a list of exact shards
(extent, index, generation, volume). The storage node answers per shard, refuses shards from another boot, and marks a
shard whose fsync failed as bad for good. The driver applies the quorum to each extent separately, and the transaction
commits only when all of them reach it. `FlushAsync` must return those results so the commit can write the
shard states.

## Majors

### 9. `MinWriteShards` may allow an acknowledgement with no redundancy

The plan gives 3 copies a minimum of 2 and gives erasure coding no number. With 4+2 and a minimum of 4, the client gets
a success while the loss of any one shard loses the object. Goal 1 promises that one node can always be lost.

*Fix.* Require `MinWriteShards` of at least `k + 1` for erasure coding and 2 for replication, counted in distinct
failure domains. Allow less only for a one-copy policy or a `Volatile` container, where the operator has chosen it.

### 10. A failed shard cannot be retried from a body that was already consumed

Step 4 retries a failed shard "once on the next placement candidate". The payload is a one-pass request stream and goal
4 forbids keeping it. If a replica fails after 3 GiB of a 5 GiB upload, the new candidate can be sent only the
remaining 2 GiB.

*Fix.* Retry on another candidate only while the first chunk is still buffered. After that, drop the shard. At the end
of the body, if the quorum is short but a full replica or `k` shards landed, copy or rebuild the missing shards from
those before deciding. If the quorum is met, commit degraded and leave the rest to repair.

### 11. A shard that arrives after the quorum has no defined fate

The commit marks an unanswered shard `Missing`. Its PUT may still finish a moment later, on a slow node or after a
network pause.

*Scenario.* Shard 2 lands late at generation 0 while repair writes generation 1. If the late answer is allowed to set
its row to `Durable`, shard 2 has two good rows. Code that counts rows then reports an extent as fully protected while
shard 1 is lost. If the answer is ignored, the file has a `Missing` row, so neither the sweeper nor the janitor removes
it. A PUT that finishes after the DELETE for the same shard leaves a file nobody expects.

*Fix.* Close the shard set at the commit decision. The driver aborts the open requests, ignores later answers, and
records a delete for each unanswered shard. A storage node that receives a DELETE remembers the shard's exact name and
refuses to publish it afterward, across restarts. Redundancy is always counted as distinct shard indexes, never as rows.

### 12. Fixed timeouts abort or reclaim transfers that are still moving

`WriteTimeoutMs` is 30 seconds. Applied to a whole shard request, it fails every upload whose body takes longer than
that to arrive. The pending timeout has the same flaw at a larger scale. `RecordPendingAsync` sets `last_update_utc`
once, so after 3,600 seconds `ListStalePendingAsync` returns a write that is still streaming. The commit then fails
safely, as today, but the upload is lost: 5 GiB takes an hour at 1.5 MB/s. A throttled repair of a large shard can hit the
same limit, and if it never finishes inside it, the extent is never repaired.

*Fix.* Make `WriteTimeoutMs` a limit on lack of progress while the controller has bytes to send. Have writers and
repairers refresh `last_update_utc` on their extent or shard rows every few minutes while bytes move, and reclaim only
rows whose refresh has stopped.

### 13. A repair or a move removes a shard that a reader is still using

Read leases hold back `ReclaimAsync`. They do not hold back the deletion of a `Superseded` shard. An open replicated
stream may survive on its file handle, but an erasure-coded read makes new requests for every stripe, and a hedged or
failed-over read opens shards late.

*Scenario.* A client downloads 10 GiB while a drain moves two of the shards. The next stripe request gets 404. With
other shards down, the download breaks, although every byte exists elsewhere. Worse, the reader reports the 404 as a
bad shard and queues a repair for one that is healthy.

*Fix.* Delete `Superseded` shards only when the extent has no active lease and at least one lease lifetime
(`ReadLeaseTtlSeconds`) has passed since the swap. A reader that gets 404 for a generation reloads the shard rows before
it fails over or reports anything. A lease-free read that still fails must throw an `IOException`, which
`ReadUncachedAsync` already retries.

### 14. An unreachable storage node can look like a missing object

`ObjectReadService.ReadCurrentMetadataAsync` and `ReadVersionMetadataAsync` catch `FileNotFoundException` and
`ExtentCorruptException` and return null, which the protocols report as "not found". On one local disk those exceptions
came from a race with a delete. If the Distributed driver uses them when too few shards answer, an outage tells clients
that their objects do not exist, and some clients will act on that by writing a new one.

*Fix.* Add an exception for "the extent exists but too few shards can be read", mapped to 503 on every protocol and
never caught as a miss. Reserve `FileNotFoundException` for an extent whose row is gone when it is looked up again.

### 15. Repair has no trusted digest for a shard that never landed

A repair "verifies their body SHA-256". For a rewritten shard, that can be compared with the lost shard's
`body_sha256`. A shard that never landed in a degraded write never produced an answer, so its row has no digest.
Comparing the rebuilt shard with its own source only proves the copy was faithful, including a faithful copy of damage.

*Fix.* The controller hashes every shard body as it produces it, parity included, and stores `body_sha256` on every
shard row at the commit, also for `Missing` ones. Repair compares against that value. For replicas it equals the
extent's SHA-256.

### 16. An unmounted disk comes back as an empty, healthy volume

The storage node's ID is "generated once and written to each volume's label file". If a disk fails to mount, the
configured path is an empty directory on the root file system. The process writes a new label and passes its health
probe. Every row on that volume still says `Durable`, new shards go to the root disk, and a second failure loses data
that looked safe. The move to scale-out (ST22.4) adds another case: the in-process storage node and the new container
can have the same volume open at once, each with its own inventory.

*Fix.* Give each volume its own ID in its label. A storage node refuses a path without a label unless the operator
initializes it explicitly, and takes an exclusive lock on the volume while it runs. When a volume ID that has `Durable`
rows goes missing, its shards are treated like those of a node that is `Down`.

### 17. One controller's view can mark the whole cluster down

The topology monitor is one claimed job. If its controller loses the storage network but keeps PostgreSQL, it records
every storage node as `Down`. Placement on all controllers then refuses writes, and after ten minutes every extent is
queued for repair. A monitor that paused can also write an old result over a newer one.

*Fix.* Every controller probes and stores its own observation with a timestamp. A node becomes `Suspect` or `Down` only
when most live controllers agree, and a transition is conditional on the state and observation time it was based on.
Stop automatic repair when more than one failure domain goes down at once, and raise an alert.

### 18. Multipart parts have no extent state that survives the janitor

Making each part "a distributed extent of its own" needs a state, and none of the seven fits. A `Pending` extent is
reclaimed after an hour, while an upload may stay open for days (`S3.MultipartUploadExpiryDays`, 7). An `Active` one
appears in listings and is covered by the one-active-object-per-key index. The first choice deletes parts that S3 has
acknowledged.

*Fix.* Add a `Part` state, owned by the `multipart_parts` row and promoted in the transaction that upserts it. The
reclaimer takes a part only when no such row exists and no completion holds it.

### 19. A quorum refusal during multipart completion destroys the upload

`MultipartUploadService.CompleteAsync` deletes the upload row, and with it the part rows, before it writes the object.
It restores them only for `InsufficientStorageException` and `ChecksumMismatchException`. A 503 for lack of a quorum is
neither. The client retries, as a 503 asks, gets `NoSuchUpload`, and has to send every part again.

*Fix.* Restore the upload for every failure that is known not to have committed, the quorum refusal and unreadable
parts included. A better version marks the upload `Completing` and deletes it in the transaction that commits the
object, which also covers a controller that dies in between.

### 20. Mutable system objects and expiry sidecars have no version

Container manifests, function manifests, and expiry sidecars are overwritten in place today. With three copies and a
quorum of two, an update can leave the old content on one node.

*Scenario.* A user removes an object's expiry while one node is down. The database is lost later and rebuilt. The rebuild
reads the stale sidecar first, sees an expiry in the past, and leaves the object out.

*Fix.* Write each change as a new immutable extent in `_system` with a revision number taken from PostgreSQL and stored
in the shard. The rebuild reads all copies and uses the highest revision. Older ones are reclaimed like any
replaced extent.

### 21. A rebuild brings back deleted objects and refused writes

Shards of a deleted extent stay on a node that was down, and shards of a write that missed its quorum stay until they
are reclaimed. Only PostgreSQL knows that either is dead.

*Scenario.* A node is offline for a week. The database is then lost and rebuilt with that node back. Objects deleted
during the week return from the single shard it still holds.

*Fix.* Store `MinWriteShards` in each shard header. An extent with at least that many valid shard indexes is restored
automatically. One with fewer, but still readable, goes into the rebuild report for the operator to restore or discard.

## Minors

| # | Finding | Fix |
|---|---|---|
| 22 | The last stripe is undefined when the payload is not a multiple of `k x ChunkBytes`. ParityKit requires shards of equal length within a stripe, so padding is part of the stored format, as are the choices for empty objects and empty data shards. | State that in the last stripe the chunk length is that of its longest data chunk, shorter chunks are padded with zeros for coding only, and the padding is not stored. Pin it with ST7.2's test vector, using a payload that ends mid-chunk. |
| 23 | Step 3 returns the shard's SHA-256, and no step compares it. The signature does not cover the body, so damage between controller and disk would pass. | The driver compares each answer with its own digest (finding 15) and treats a mismatch as a failed shard. |
| 24 | Intent rows commit with `synchronous_commit` off, so a PostgreSQL crash can lose them with the shard rows. The commit then fails, which is safe, but `AbandonPendingAsync` gets only a location and can no longer look up where the shards are. | Keep the placement in the writer and in its `AbandonedWrites` entry, and delete from that. |
| 25 | The driver interface receives a `location` string. Finding the shards from it costs a query on every read, small lease-free ones included. Restored objects share another extent's location (`file_extent_id`), so the reading row's own ID finds no shards. | Make the location name the extent that owns the shards, and return shard rows with the extent row in the same query. |
| 26 | Placement allows several shards per domain when domains are short, while the Erasure coding section refuses such a policy. A degraded write can meet this case too. | Refuse the policy at validation, never put two shards of one extent in the same domain, and write degraded instead. Strike the parenthesis in Placement. |
| 27 | Two facts in the plan are off. The latest migration is 17, not 15. Deployment shapes lists three compose files and leaves out `docker/compose.warden.yaml`, which also mounts the `extent-data` volume that ST23.3 removes. | Number new migrations from 18, and add the Warden stack to ST21.1. |

## Suggested order

Settle 2, 3, and 22 first, together, since they define the bytes on disk. Findings 4, 5, 6, and 11 define the state
machine of `extents` and `extent_shards`, and are best written as one table of states and allowed transitions before
the ST6.1 migration. Finding 1 needs a maintainer's agreement, because it reverses a sentence the plan states on purpose.
