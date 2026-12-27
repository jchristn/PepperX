namespace PepperX.Core.Database.Postgresql.Queries
{
    /// <summary>
    /// SQL over <c>snapshots</c>, <c>snapshot_entries</c>, <c>snapshot_schedules</c>, and <c>clones</c>
    /// (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN2, SN3).
    /// </summary>
    internal static class SnapshotQueries
    {
        /// <summary>
        /// Class of the two-key advisory lock that fences a container's writers while a capture fixes its instant. Writers take it
        /// shared (<see cref="FenceShared"/>) with their key lock; a capture takes it exclusively, for at most
        /// <c>Snapshots.MaxCaptureStallMs</c>. The two-key form never collides with the one-key key locks.
        /// </summary>
        internal const int FenceClass = 1349084998;

        /// <summary>
        /// A writer's share of a container's capture fence, held until its transaction ends. Parameter <c>@fence</c>: the container id.
        /// </summary>
        internal const string FenceShared = "SELECT pg_advisory_xact_lock_shared(1349084998, hashtext(@fence));";

        /// <summary>
        /// A writer's share of the capture fences of several containers, in name order. Parameter <c>@fences</c>: varchar[].
        /// </summary>
        internal const string FenceSharedMany = "SELECT pg_advisory_xact_lock_shared(1349084998, hashtext(c)) FROM (SELECT DISTINCT c FROM unnest(@fences::varchar[]) AS u(c) ORDER BY c) f;";

        /// <summary>
        /// A writer's share of the capture fence and then its key lock, in one statement. Parameters <c>@fence</c> (the container
        /// id) and <c>@id</c> (the key lock).
        /// </summary>
        internal static string FenceAndKeyLock
        {
            get
            {
                return "SELECT pg_advisory_xact_lock_shared(1349084998, hashtext(@fence)), pg_advisory_xact_lock(@id)" + NamespaceSql.OriginColumn + ";";
            }
        }

        /// <summary>
        /// <see cref="FenceAndKeyLock"/>, and a share lock on each folder of the key <c>@key</c> until the transaction ends, so a
        /// folder rename cannot move the key while a write to it is in progress (archive/FILE_PROTOCOLS_PLAN.md FP3.6).
        /// </summary>
        internal static string FenceKeyAndFolderLock
        {
            get
            {
                return "SELECT pg_advisory_xact_lock_shared(1349084998, hashtext(@fence)), pg_advisory_xact_lock(@id), pepperx_resolve(@fence, @key, 2::smallint, true)" + NamespaceSql.OriginColumn + ";";
            }
        }

        /// <summary>
        /// A capture's exclusive hold on the fence (session level, released as soon as its snapshot is fixed). Parameter <c>@cid</c>.
        /// </summary>
        internal const string FenceAcquire = "SELECT pg_advisory_lock(1349084998, hashtext(@cid));";

        /// <summary>
        /// Fix the capture transaction's snapshot and release the fence in the same statement. Parameter <c>@cid</c>.
        /// </summary>
        internal const string FixAndRelease = "SELECT now(), pg_advisory_unlock(1349084998, hashtext(@cid));";

        /// <summary>
        /// Release the fence (a capture that failed before fixing its snapshot). Parameter <c>@cid</c>.
        /// </summary>
        internal const string FenceRelease = "SELECT pg_advisory_unlock(1349084998, hashtext(@cid));";

        /// <summary>
        /// Hold a snapshot against deletion (session level, shared by every reader). Parameter <c>@id</c>.
        /// </summary>
        internal const string HoldAcquire = "SELECT pg_advisory_lock_shared(1349084999, hashtext(@id));";

        /// <summary>
        /// Let go of a hold. Parameter <c>@id</c>.
        /// </summary>
        internal const string HoldRelease = "SELECT pg_advisory_unlock_shared(1349084999, hashtext(@id));";

        /// <summary>
        /// Whether nobody holds a snapshot; if so, keeps it from being held until the transaction ends. Parameter <c>@id</c>.
        /// </summary>
        internal const string HoldNone = "SELECT pg_try_advisory_xact_lock(1349084999, hashtext(@id));";

        /// <summary>
        /// Whether an open clone, rollback, or restore job other than <c>@self</c> still reads the snapshot <c>@id</c>, whichever
        /// controller has it.
        /// </summary>
        internal const string ReadByJob =
            "SELECT EXISTS (SELECT 1 FROM clones c JOIN storage_jobs j ON j.kind = 'Clone' AND j.purpose_key = c.container_id AND j.state IN ('Queued', 'Running') " +
            "WHERE c.source_snapshot_id = @id AND c.state = 'Copying' AND j.id <> @self) " +
            "OR EXISTS (SELECT 1 FROM storage_jobs j WHERE j.kind IN ('SnapshotRollback', 'SnapshotRestore') AND j.state IN ('Queued', 'Running') AND j.payload->>'SnapshotId' = @id AND j.id <> @self);";

        /// <summary>
        /// The columns of a snapshot row.
        /// </summary>
        internal const string Columns =
            "id, container_id, container_name, name, description, state, kind, node_id, as_of_utc, completed_utc, expires_utc, object_count, version_count, total_bytes, " +
            "exclusive_bytes, exclusive_utc, schedule_id, capture_stall_ms, error, created_utc, last_update_utc";

        /// <summary>
        /// Insert a snapshot; no row when the name is taken.
        /// </summary>
        internal const string Insert =
            "INSERT INTO snapshots (id, container_id, container_name, name, description, state, kind, node_id, expires_utc, schedule_id, created_utc, last_update_utc) " +
            "VALUES (@id, @cid, @cname, @name, @desc, @state, @kind, @node, @exp, @sch, @cu, now()) ON CONFLICT DO NOTHING RETURNING 1;";

        /// <summary>
        /// Insert a snapshot restored from its manifest, with every column.
        /// </summary>
        internal const string InsertComplete =
            "INSERT INTO snapshots (id, container_id, container_name, name, description, state, kind, node_id, as_of_utc, completed_utc, expires_utc, object_count, version_count, total_bytes, schedule_id, capture_stall_ms, created_utc, last_update_utc) " +
            "VALUES (@id, @cid, @cname, @name, @desc, @state, @kind, @node, @asof, @done, @exp, @oc, @vc, @tb, @sch, @stall, @cu, now()) ON CONFLICT DO NOTHING RETURNING 1;";

        /// <summary>
        /// Read by identifier; the column list is prepended by the caller.
        /// </summary>
        internal const string ReadWhere = " FROM snapshots WHERE id = @id;";

        /// <summary>
        /// Read by container and name; the column list is prepended by the caller.
        /// </summary>
        internal const string ReadByNameWhere = " FROM snapshots WHERE container_id = @cid AND name = @name;";

        /// <summary>
        /// Read by the name a container had and a snapshot name or identifier, newest first; the column list is prepended.
        /// </summary>
        internal const string ReadByContainerNameWhere = " FROM snapshots WHERE container_name = @cname AND (name = @name OR id = @name) ORDER BY id DESC LIMIT 1;";

        /// <summary>
        /// Count the snapshots of one name among all containers that have or had a container name.
        /// </summary>
        internal const string CountByContainerName = "SELECT count(*) FROM snapshots WHERE container_name = @cname AND name = @name;";

        /// <summary>
        /// The filter of a listing. Parameters <c>@cid</c>, <c>@cname</c>, <c>@cnames</c>, <c>@kind</c> (each null for any).
        /// </summary>
        internal const string ListFilter =
            "(@cid::varchar IS NULL OR container_id = @cid) AND (@cname::varchar IS NULL OR container_name = @cname) AND (@cnames::varchar[] IS NULL OR container_name = ANY(@cnames)) " +
            "AND (@kind::varchar IS NULL OR kind = @kind)";

        /// <summary>
        /// A page newest first, after <c>@after</c>; the column list is prepended by the caller.
        /// </summary>
        internal const string PageWhere = " FROM snapshots WHERE " + ListFilter + " AND (@after::varchar IS NULL OR id < @after) ORDER BY id DESC OFFSET @skip LIMIT @limit;";

        /// <summary>
        /// Count a listing.
        /// </summary>
        internal const string Count = "SELECT count(*) FROM snapshots WHERE " + ListFilter + ";";

        /// <summary>
        /// Count a listing after a token.
        /// </summary>
        internal const string CountAfter = "SELECT count(*) FROM snapshots WHERE " + ListFilter + " AND (@after::varchar IS NULL OR id < @after);";

        /// <summary>
        /// Count a container's manual and scheduled snapshots.
        /// </summary>
        internal const string CountLimited = "SELECT count(*) FROM snapshots WHERE container_id = @cid AND kind IN ('Manual', 'Scheduled') AND state <> 'Failed';";

        /// <summary>
        /// Rows a capture enters, in key order and newest version first within a key, after a position. The column list (prefixed
        /// <c>e.</c>) is prepended by the caller. Parameters <c>@cid</c>, <c>@k</c> (bytea), <c>@seq</c>, <c>@limit</c>.
        /// </summary>
        internal const string CapturePageWhere =
            ", s.id AS snap_id, s.version AS snap_version, s.size_bytes AS snap_size, s.sha256 AS snap_sha, s.storage_location AS snap_location " +
            "FROM extents e LEFT JOIN LATERAL (SELECT x.id, x.version, x.size_bytes, x.sha256, x.storage_location FROM extents x " +
            "WHERE e.value_type <> 0 AND e.state = 'Active' AND x.source_extent_id = e.id AND x.state = 'Snapshot' ORDER BY x.id DESC LIMIT 1) s ON true " +
            "WHERE e.container_id = @cid AND ((e.state = 'Active' AND (e.expires_utc IS NULL OR e.expires_utc > now())) OR e.state IN ('Noncurrent', 'DeleteMarker')) " +
            "AND (e.object_key > @k OR (e.object_key = @k AND e.version_seq < @seq)) " +
            "ORDER BY e.object_key, e.version_seq DESC LIMIT @limit;";

        /// <summary>
        /// Count what a capture enters (for progress).
        /// </summary>
        internal const string CaptureCount =
            "SELECT count(*) FROM extents WHERE container_id = @cid AND ((state = 'Active' AND (expires_utc IS NULL OR expires_utc > now())) OR state IN ('Noncurrent', 'DeleteMarker'));";

        /// <summary>
        /// Insert a batch of entries. Parameters <c>@sid</c> and parallel arrays <c>@keys</c> bytea[], <c>@seqs</c> bigint[],
        /// <c>@states</c> text[], <c>@vts</c> smallint[], <c>@xids</c> text[] (empty for none), <c>@sizes</c> bigint[],
        /// <c>@exps</c> timestamptz[], <c>@recs</c> text[].
        /// </summary>
        internal const string InsertEntries =
            "INSERT INTO snapshot_entries (snapshot_id, object_key, version_seq, state, value_type, extent_id, size_bytes, expires_utc, record) " +
            "SELECT @sid, t.k, t.v, t.st, t.vt, NULLIF(t.x, ''), t.sz, t.ex, t.r::jsonb FROM unnest(@keys::bytea[], @seqs::bigint[], @states::text[], @vts::smallint[], @xids::text[], @sizes::bigint[], @exps::timestamptz[], @recs::text[]) " +
            "AS t(k, v, st, vt, x, sz, ex, r) ON CONFLICT DO NOTHING;";

        /// <summary>
        /// Drop a snapshot's entries, returning the extents they held.
        /// </summary>
        internal const string DeleteEntries = "DELETE FROM snapshot_entries WHERE snapshot_id = @id RETURNING extent_id;";

        /// <summary>
        /// Keep a snapshot's search catalog (SN10).
        /// </summary>
        internal const string WriteSearchCatalog =
            "UPDATE snapshots SET search_catalog = CAST(@cat AS jsonb) WHERE id = @id;";

        /// <summary>
        /// Read a snapshot's search catalog (SN10).
        /// </summary>
        internal const string ReadSearchCatalog =
            "SELECT search_catalog::text FROM snapshots WHERE id = @id;";

        /// <summary>
        /// Mark ready with counts.
        /// </summary>
        internal const string Complete =
            "UPDATE snapshots SET state = 'Ready', as_of_utc = @asof, completed_utc = now(), object_count = @oc, version_count = @vc, total_bytes = @tb, capture_stall_ms = @stall, " +
            "manifest_location = @loc, manifest_format = CASE WHEN @loc::text IS NULL THEN 0 ELSE 2 END, last_update_utc = now() WHERE id = @id AND state = 'Capturing' RETURNING " + Columns + ";";

        /// <summary>
        /// Ready snapshots whose manifest is missing or of the first format (migration 46). Parameters <c>@after</c> (nullable),
        /// <c>@limit</c>.
        /// </summary>
        internal const string OldManifests =
            "SELECT id FROM snapshots WHERE state = 'Ready' AND manifest_format < 2 AND (@after::varchar IS NULL OR id > @after) ORDER BY id LIMIT @limit;";

        /// <summary>
        /// Whether a manifest of the first format says all there is to say about a snapshot. Parameter <c>@id</c>.
        /// </summary>
        internal const string OldManifestComplete =
            "SELECT EXISTS (SELECT 1 FROM snapshots WHERE id = @id AND manifest_location IS NOT NULL) " +
            "AND NOT EXISTS (SELECT 1 FROM snapshot_entries WHERE snapshot_id = @id AND record->>'ContentForm' IN ('Pieces', 'Inline'));";

        /// <summary>
        /// Record a manifest of the current format. Parameters <c>@id</c>, <c>@loc</c> (nullable: keep).
        /// </summary>
        internal const string MarkManifest =
            "UPDATE snapshots SET manifest_format = 2, manifest_location = COALESCE(@loc, manifest_location) WHERE id = @id;";

        /// <summary>
        /// Keep a snapshot's row until the transaction ends; no row when the snapshot is gone. Parameter <c>@id</c>.
        /// </summary>
        internal const string LockRegistered = "SELECT 1 FROM snapshots WHERE id = @id AND state = 'Ready' FOR KEY SHARE;";

        /// <summary>
        /// Keep new objects from taking an object ID that a registered entry has. Parameter <c>@n</c>.
        /// </summary>
        internal const string AdvanceObjectIds = "SELECT setval('object_id_seq', @n) FROM object_id_seq s WHERE s.last_value < @n;";

        /// <summary>
        /// The content of versions that is not a file of their own: inline bytes, and piece by piece the lists. Parameter
        /// <c>@ids</c>.
        /// </summary>
        internal const string ContentOfVersions =
            "SELECT id, content_form, inline_content FROM extents WHERE id = ANY(@ids) AND content_form IN (1, 2); " +
            "SELECT p.object_offset, p.length, p.extent_id, p.extent_offset, p.crc32c, x.storage_driver, COALESCE(f.storage_location, x.storage_location), p.version_row_id " +
            "FROM content_pieces p JOIN extents x ON x.id = p.extent_id LEFT JOIN extents f ON f.id = x.file_extent_id " +
            "WHERE p.version_row_id = ANY(@ids) ORDER BY p.version_row_id, p.piece_index;";

        /// <summary>
        /// Mark failed, unless the capture has completed.
        /// </summary>
        internal const string Fail = "UPDATE snapshots SET state = 'Failed', error = @err, completed_utc = now(), last_update_utc = now() WHERE id = @id AND state IN ('Capturing', 'Failed') RETURNING 1;";

        /// <summary>
        /// Drop a snapshot.
        /// </summary>
        internal const string Delete = "DELETE FROM snapshots WHERE id = @id RETURNING 1;";

        /// <summary>
        /// Keep a capturing snapshot from looking stale.
        /// </summary>
        internal const string Touch = "UPDATE snapshots SET last_update_utc = now() WHERE id = @id AND state = 'Capturing';";

        /// <summary>
        /// The filter of an entry listing. Parameters <c>@sid</c>, <c>@lo</c> and <c>@hi</c> (prefix bounds, bytea, each null for
        /// none), <c>@cur</c> (current objects only).
        /// </summary>
        internal const string EntryFilter =
            "snapshot_id = @sid AND (@lo::bytea IS NULL OR object_key >= @lo) AND (@hi::bytea IS NULL OR object_key < @hi) AND (NOT @cur OR state = 'Active')";

        /// <summary>
        /// The filter of a listing a client pages: <see cref="EntryFilter"/> without entries whose absolute expiry has passed, so
        /// pages are full and counts match what is listed.
        /// </summary>
        internal const string ListedFilter = EntryFilter + " AND (expires_utc IS NULL OR expires_utc > now())";

        /// <summary>
        /// A page of entries in key order, newest version first within a key, after a position.
        /// </summary>
        internal const string EntryPage =
            "SELECT object_key, version_seq, record::text FROM snapshot_entries WHERE " + ListedFilter +
            " AND (object_key > @k OR (object_key = @k AND version_seq < @seq)) ORDER BY object_key, version_seq DESC OFFSET @skip LIMIT @limit;";

        /// <summary>
        /// Count the entries a listing shows.
        /// </summary>
        internal const string EntryCount = "SELECT count(*) FROM snapshot_entries WHERE " + ListedFilter + ";";

        /// <summary>
        /// Count every entry, expired or not.
        /// </summary>
        internal const string EntryCountAll = "SELECT count(*) FROM snapshot_entries WHERE " + EntryFilter + ";";

        /// <summary>
        /// Count the entries a listing shows after a position.
        /// </summary>
        internal const string EntryCountAfter = "SELECT count(*) FROM snapshot_entries WHERE " + ListedFilter + " AND (object_key > @k OR (object_key = @k AND version_seq < @seq));";

        /// <summary>
        /// A batch of entries in key order, oldest version first within a key, after a position (for jobs).
        /// </summary>
        internal const string EntryBatch =
            "SELECT object_key, version_seq, record::text FROM snapshot_entries WHERE " + EntryFilter +
            " AND (object_key > @k OR (object_key = @k AND version_seq > @seq)) ORDER BY object_key, version_seq ASC LIMIT @limit;";

        /// <summary>
        /// The current entry of a key.
        /// </summary>
        internal const string EntryCurrent = "SELECT record::text FROM snapshot_entries WHERE snapshot_id = @sid AND object_key = @key AND state = 'Active';";

        /// <summary>
        /// Every entry of a key, newest first (to find a version by ID).
        /// </summary>
        internal const string EntryVersions = "SELECT record::text FROM snapshot_entries WHERE snapshot_id = @sid AND object_key = @key ORDER BY version_seq DESC;";

        /// <summary>
        /// Every entry of some keys, oldest version first within a key.
        /// </summary>
        internal const string EntriesOfKeys = "SELECT record::text FROM snapshot_entries WHERE snapshot_id = @sid AND object_key = ANY(@keys) ORDER BY object_key, version_seq ASC;";

        /// <summary>
        /// Ready snapshots past their expiry.
        /// </summary>
        internal const string Expired = "SELECT id FROM snapshots WHERE state IN ('Ready', 'Failed') AND expires_utc IS NOT NULL AND expires_utc <= now() ORDER BY id;";

        /// <summary>
        /// A schedule's ready snapshots, newest first; the column list is prepended by the caller.
        /// </summary>
        internal const string ByScheduleWhere = " FROM snapshots WHERE schedule_id = @sch AND kind = 'Scheduled' AND state = 'Ready' ORDER BY id DESC;";

        /// <summary>
        /// Capturing snapshots unchanged for <c>@age</c>.
        /// </summary>
        internal const string StaleCapturing = "SELECT id FROM snapshots WHERE state = 'Capturing' AND last_update_utc < now() - @age ORDER BY id;";

        /// <summary>
        /// Ready snapshots whose exclusive bytes are older than <c>@age</c> (or never computed), oldest first.
        /// </summary>
        internal const string ExclusiveDue =
            "SELECT id FROM snapshots WHERE state = 'Ready' AND (exclusive_utc IS NULL OR exclusive_utc < now() - @age) ORDER BY exclusive_utc NULLS FIRST, id LIMIT @limit;";

        /// <summary>
        /// Compute and store one snapshot's exclusive bytes: the bytes of the extents it holds that neither the live container, nor
        /// another snapshot, nor a backup holds. Live means an extent of the container in an Active or Noncurrent state, or the
        /// current snapshot file of a live structured value.
        /// </summary>
        internal const string ComputeExclusive =
            "UPDATE snapshots s SET exclusive_bytes = COALESCE((SELECT sum(x.size_bytes) FROM snapshot_entries se JOIN extents x ON x.id = se.extent_id " +
            "WHERE se.snapshot_id = s.id AND x.state NOT IN ('Active', 'Noncurrent', 'Snapshot') " +
            "AND NOT EXISTS (SELECT 1 FROM snapshot_entries o WHERE o.extent_id = se.extent_id AND o.snapshot_id <> s.id) " +
            "AND NOT EXISTS (SELECT 1 FROM backup_extents b WHERE b.extent_id = se.extent_id)), 0), exclusive_utc = now() WHERE s.id = @id;";

        /// <summary>
        /// Counts for statistics.
        /// </summary>
        internal const string Summary =
            "SELECT (SELECT count(*) FROM snapshots), (SELECT count(*) FROM snapshots WHERE state = 'Ready'), (SELECT COALESCE(sum(exclusive_bytes), 0) FROM snapshots), " +
            "(SELECT count(DISTINCT extent_id) FROM snapshot_entries WHERE extent_id IS NOT NULL), (SELECT count(*) FROM clones WHERE state = 'Copying'), " +
            "(SELECT count(*) FROM snapshot_schedules WHERE enabled);";

        /// <summary>
        /// A container's snapshot-only and shared bytes. Parameter <c>@cid</c>.
        /// </summary>
        internal const string ContainerSpace =
            "SELECT COALESCE(sum(x.size_bytes) FILTER (WHERE x.state NOT IN ('Active', 'Noncurrent', 'Snapshot')), 0), " +
            "COALESCE(sum(x.size_bytes) FILTER (WHERE x.state IN ('Active', 'Noncurrent', 'Snapshot')), 0) " +
            "FROM extents x WHERE x.id IN (SELECT se.extent_id FROM snapshot_entries se JOIN snapshots s ON s.id = se.snapshot_id WHERE s.container_id = @cid AND se.extent_id IS NOT NULL);";

        /// <summary>
        /// The columns of a schedule row.
        /// </summary>
        internal const string ScheduleColumns =
            "id, container_id, container_name, name, cron, keep_last, keep_hourly, keep_daily, keep_weekly, enabled, next_run_utc, last_run_utc, last_snapshot_id, last_error, created_utc, last_update_utc";

        /// <summary>
        /// Insert or replace a schedule; no row when another schedule of the container has the name.
        /// </summary>
        internal const string UpsertSchedule =
            "INSERT INTO snapshot_schedules (id, container_id, container_name, name, cron, keep_last, keep_hourly, keep_daily, keep_weekly, enabled, next_run_utc, created_utc, last_update_utc) " +
            "VALUES (@id, @cid, @cname, @name, @cron, @kl, @kh, @kd, @kw, @en, @next, @cu, now()) " +
            "ON CONFLICT (id) DO UPDATE SET name = EXCLUDED.name, cron = EXCLUDED.cron, keep_last = EXCLUDED.keep_last, keep_hourly = EXCLUDED.keep_hourly, " +
            "keep_daily = EXCLUDED.keep_daily, keep_weekly = EXCLUDED.keep_weekly, enabled = EXCLUDED.enabled, next_run_utc = EXCLUDED.next_run_utc, last_update_utc = now() RETURNING 1;";

        /// <summary>
        /// Read a schedule; the column list is prepended by the caller.
        /// </summary>
        internal const string ScheduleReadWhere = " FROM snapshot_schedules WHERE id = @id;";

        /// <summary>
        /// Read a container's schedule by name; the column list is prepended by the caller.
        /// </summary>
        internal const string ScheduleReadByNameWhere = " FROM snapshot_schedules WHERE container_id = @cid AND name = @name;";

        /// <summary>
        /// A page of a container's schedules by name; the column list is prepended by the caller.
        /// </summary>
        internal const string SchedulePageWhere = " FROM snapshot_schedules WHERE container_id = @cid AND (@after::varchar IS NULL OR name > @after) ORDER BY name OFFSET @skip LIMIT @limit;";

        /// <summary>
        /// Count a container's schedules.
        /// </summary>
        internal const string ScheduleCount = "SELECT count(*) FROM snapshot_schedules WHERE container_id = @cid;";

        /// <summary>
        /// Count a container's schedules after a token.
        /// </summary>
        internal const string ScheduleCountAfter = "SELECT count(*) FROM snapshot_schedules WHERE container_id = @cid AND (@after::varchar IS NULL OR name > @after);";

        /// <summary>
        /// Delete a schedule.
        /// </summary>
        internal const string DeleteSchedule = "DELETE FROM snapshot_schedules WHERE id = @id RETURNING 1;";

        /// <summary>
        /// Enabled schedules due; the column list is prepended by the caller.
        /// </summary>
        internal const string DueSchedulesWhere = " FROM snapshot_schedules WHERE enabled AND next_run_utc IS NOT NULL AND next_run_utc <= @now ORDER BY next_run_utc LIMIT 100;";

        /// <summary>
        /// Claim a run.
        /// </summary>
        internal const string ClaimRun =
            "UPDATE snapshot_schedules SET next_run_utc = @next, last_run_utc = now(), last_update_utc = now() WHERE id = @id AND next_run_utc = @expected RETURNING 1;";

        /// <summary>
        /// Record a run's outcome.
        /// </summary>
        internal const string RecordRun = "UPDATE snapshot_schedules SET last_snapshot_id = COALESCE(@sid, last_snapshot_id), last_error = @err, last_update_utc = now() WHERE id = @id;";

        /// <summary>
        /// The columns of a clone row.
        /// </summary>
        internal const string CloneColumns =
            "container_id, container_name, source_container_id, source_container_name, source_snapshot_id, source_snapshot_name, implicit_snapshot, keep_snapshot, state, " +
            "total_objects, copied_objects, copied_bytes, failed_objects, error, node_id, created_utc, completed_utc, last_update_utc";

        /// <summary>
        /// Insert a clone.
        /// </summary>
        internal const string InsertClone =
            "INSERT INTO clones (container_id, container_name, source_container_id, source_container_name, source_snapshot_id, source_snapshot_name, implicit_snapshot, keep_snapshot, state, " +
            "total_objects, node_id, created_utc, last_update_utc) VALUES (@cid, @cname, @scid, @scname, @ssid, @ssname, @imp, @keep, @state, @total, @node, @cu, now()) " +
            "ON CONFLICT (container_id) DO UPDATE SET container_name = EXCLUDED.container_name, source_container_id = EXCLUDED.source_container_id, source_container_name = EXCLUDED.source_container_name, " +
            "source_snapshot_id = EXCLUDED.source_snapshot_id, source_snapshot_name = EXCLUDED.source_snapshot_name, implicit_snapshot = EXCLUDED.implicit_snapshot, keep_snapshot = EXCLUDED.keep_snapshot, " +
            "state = EXCLUDED.state, total_objects = EXCLUDED.total_objects, copied_objects = 0, copied_bytes = 0, failed_objects = 0, error = NULL, node_id = EXCLUDED.node_id, " +
            "created_utc = EXCLUDED.created_utc, completed_utc = NULL, last_update_utc = now();";

        /// <summary>
        /// Read a clone; the column list is prepended by the caller.
        /// </summary>
        internal const string CloneReadWhere = " FROM clones WHERE container_id = @cid;";

        /// <summary>
        /// Update a clone.
        /// </summary>
        internal const string UpdateClone =
            "UPDATE clones SET state = @state, total_objects = @total, copied_objects = @copied, copied_bytes = @bytes, failed_objects = @failed, error = @err, " +
            "completed_utc = @done, last_update_utc = now() WHERE container_id = @cid AND state = 'Copying';";

        /// <summary>
        /// Clones of a source; the column list is prepended by the caller.
        /// </summary>
        internal const string ClonesOfWhere = " FROM clones WHERE source_container_id = @scid ORDER BY created_utc DESC LIMIT 1000;";

        /// <summary>
        /// Copying clones unchanged for <c>@age</c>; the column list is prepended by the caller.
        /// </summary>
        internal const string StaleClonesWhere = " FROM clones WHERE state = 'Copying' AND last_update_utc < now() - @age " +
            "AND NOT EXISTS (SELECT 1 FROM storage_jobs j WHERE j.kind = 'Clone' AND j.purpose_key = clones.container_id AND j.state IN ('Queued', 'Running', 'Failed')) ORDER BY last_update_utc;";

        /// <summary>
        /// Forget a deleted container's clone record and schedules.
        /// </summary>
        internal const string ForgetContainer = "DELETE FROM clones WHERE container_id = @cid; DELETE FROM snapshot_schedules WHERE container_id = @cid; " +
            "UPDATE storage_jobs SET state = 'Cancelled', completed_utc = now(), last_update_utc = now() WHERE kind = 'Clone' AND purpose_key = @cid AND state = 'Failed';";
    }
}
