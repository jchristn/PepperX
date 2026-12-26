namespace PepperX.Core.Database.Postgresql.Queries
{
    /// <summary>
    /// SQL for extent references (D37): intent rows written before a file, the reference check, reclaiming an
    /// extent under its row lock, retained extents, and one row per structured-value snapshot. An extent is
    /// referenced when a backup lists it (<c>backup_extents</c>), a container snapshot holds it (<c>snapshot_entries</c>), a
    /// restored row shares its file (<c>extents.file_extent_id</c>), a piece of an object version names a range of it
    /// (<c>content_pieces</c>), a multipart part is it (<c>multipart_parts.extent_id</c>), or a capture of its container is running; every check
    /// is an indexed <c>EXISTS</c> query, never a stored count.
    /// Column lists are appended by the caller from <see cref="Implementations.PostgresqlExtentMethods.Columns"/>.
    /// </summary>
    internal static class ExtentReferenceQueries
    {
        /// <summary>
        /// The reference predicate for an extent id expression (an indexed lookup in each table). An extent is referenced when a
        /// backup or a snapshot holds it, when a restored row shares its file, and while a capture of its container (a snapshot
        /// being taken, or a backup being taken of it or of the whole node) is running: the capture's point in time can include
        /// the extent before the capture has recorded its reference, so the extent is kept, and released by the janitor once the
        /// capture is over and nothing holds it. A replaced file is also kept while a manifest record of its replacement is
        /// queued (<see cref="Waits"/>).
        /// </summary>
        /// <param name="idExpression">SQL expression naming the extent id.</param>
        /// <returns>The predicate.</returns>
        internal static string Referenced(string idExpression)
        {
            return "(EXISTS (SELECT 1 FROM backup_extents br WHERE br.extent_id = " + idExpression + ") OR EXISTS (SELECT 1 FROM extents fr WHERE fr.file_extent_id = " + idExpression + ")" +
                " OR EXISTS (SELECT 1 FROM snapshot_entries sr WHERE sr.extent_id = " + idExpression + ")" +
                // FP1.4: a range of the extent is a piece of an object version, or a multipart part a completion names (FP2.6).
                " OR EXISTS (SELECT 1 FROM content_pieces pr WHERE pr.extent_id = " + idExpression + ")" +
                " OR EXISTS (SELECT 1 FROM multipart_parts mr WHERE mr.extent_id = " + idExpression + ")" +
                " OR EXISTS (SELECT 1 FROM extents cx WHERE cx.id = " + idExpression + " AND (EXISTS (SELECT 1 FROM snapshots cs WHERE cs.container_id = cx.container_id AND cs.state = 'Capturing')" +
                " OR EXISTS (SELECT 1 FROM backups cb WHERE cb.state = 'Creating' AND (cb.container_id IS NULL OR cb.container_id = cx.container_id))" +
                ")) OR " + Waits(idExpression) + ")";
        }

        /// <summary>
        /// Whether an extent is a file that a rebuild from storage alone may still need, because a manifest record of what replaced it is
        /// queued (<c>manifest_waits</c>). Until that record is in storage, storage describes the object as it was before. A replacement that is deleted needs nothing. The row of a
        /// replaced piece list does not wait itself: its data extents do (<c>pepperx_manifest_wait_pieces</c>).
        /// </summary>
        /// <param name="idExpression">SQL expression naming the extent id.</param>
        /// <returns>The predicate.</returns>
        internal static string Waits(string idExpression)
        {
            return "EXISTS (SELECT 1 FROM manifest_waits mw JOIN manifest_queue mq ON mq.object_id = mw.object_id AND mq.xid = mw.xid" +
                " JOIN extents me ON me.id = mw.extent_id WHERE mw.extent_id = " + idExpression + " AND me.content_form <> 2" +
                " AND EXISTS (SELECT 1 FROM extents ml WHERE ml.object_id = mw.object_id AND ml.state IN ('Active', 'Noncurrent')))";
        }

        /// <summary>
        /// Insert a row, making it live only when its container exists. The container row is share-locked until
        /// the transaction ends, so a container delete waits for this insert and its sweep then finds the row.
        /// Rows in a bookkeeping state (re-registered retained extents) skip the check. Parameters as in
        /// <c>InsertExtentAsync</c>; returns no row when the container is missing, otherwise the row's assigned
        /// <c>version_seq</c> (migration v8).
        /// </summary>
        internal const string InsertExtent =
            "INSERT INTO extents (id, container_id, object_key, state, size_bytes, sha256, md5, etag, content_type, storage_driver, storage_location, has_metadata_object, created_utc, last_update_utc, expires_utc, " +
            "value_type, version, member_count, member_bytes, snapshot_utc, encoding_hint, source_extent_id, file_extent_id, version_id, is_delete_marker, noncurrent_since_utc, " +
            PostgresqlObjectAttributes.Columns + ", " + PostgresqlContentColumns.Columns + ") " +
            "SELECT @id, @cid, @key, @state, @size, @sha, @md5, @etag, @ct, @driver, @loc, @hasobj, @cu, @lu, @exp, @vt, @ver, @mc, @mb, @snap, @hint, @src, @file, @vid, @dm, @ncs, " +
            PostgresqlObjectAttributes.Parameters + ", " + PostgresqlContentColumns.ObjectIdForRow + ", " +
            "@cform, @inline, @pmode, @puid, @pgid, @pnlink, @patime, @pmtime, @pctime, @pbirth, @pdos, @manifested, @mobj " +
            "WHERE @state::text <> 'Active' OR EXISTS (SELECT 1 FROM containers WHERE id = @cid FOR KEY SHARE) RETURNING version_seq, object_id;";

        /// <summary>
        /// Write an intent row before an extent file is written. Its commit does not wait for the WAL flush: the commit of
        /// the write it belongs to flushes the log past it, so an acknowledged write never depends on a lost intent, and a
        /// write whose intent a database crash lost fails when it tries to consume it. Parameters <c>@id</c>, <c>@cid</c>, <c>@key</c>,
        /// <c>@driver</c>, <c>@loc</c>, <c>@vt</c> smallint, <c>@ver</c> bigint, <c>@src</c> (nullable). Returns the object ID the
        /// intent took (the key's prior one for an overwrite or a new version, or a new one) and the prior version's POSIX
        /// attributes and birth time, which the write's extent header carries.
        /// </summary>
        internal static readonly string InsertPending =
            "INSERT INTO extents (id, container_id, object_key, state, size_bytes, sha256, storage_driver, storage_location, value_type, version, source_extent_id, " +
            "object_id, mode, uid, gid, nlink, dos_attributes, birth_utc) " +
            "SELECT @id, @cid, @key, 'Pending', 0, '', @driver, @loc, @vt, @ver, @src, COALESCE(o.object_id, nextval('object_id_seq')), " +
            "COALESCE(o.mode, 420), COALESCE(o.uid, 0), COALESCE(o.gid, 0), COALESCE(o.nlink, 1), COALESCE(o.dos_attributes, 32), " +
            "CASE WHEN o.object_id IS NULL THEN NULL ELSE COALESCE(o.birth_utc, o.created_utc) END " +
            "FROM (SELECT 1) one LEFT JOIN LATERAL (SELECT p.object_id, p.mode, p.uid, p.gid, p.nlink, p.dos_attributes, p.birth_utc, p.created_utc FROM extents p " +
            "WHERE p.object_id = " + NamespaceSql.WriteObject + " AND p.state IN ('Active', 'Noncurrent', 'DeleteMarker') ORDER BY p.version_seq DESC LIMIT 1) o ON true " +
            "RETURNING set_config('synchronous_commit', 'off', true), object_id, mode, uid, gid, nlink, dos_attributes, birth_utc;";

        /// <summary>
        /// Turn a string's intent row into its live row as the write commits. Deleting the intent and inserting a new row
        /// did the same, but a delete checks every table that references extents (more than 25), and the table locks that
        /// takes became what concurrent writers waited for. Parameters as in <see cref="InsertExtent"/>. Returns the new
        /// <c>version_seq</c>, or no row when the janitor already reclaimed the intent or the container is missing.
        /// </summary>
        internal const string PromotePending =
            "UPDATE extents SET container_id = @cid, object_key = @key, state = @state, size_bytes = @size, sha256 = @sha, md5 = @md5, etag = @etag, content_type = @ct, storage_driver = @driver, " +
            "storage_location = @loc, has_metadata_object = @hasobj, created_utc = @cu, last_update_utc = @lu, expires_utc = @exp, value_type = @vt, version = @ver, member_count = @mc, " +
            "member_bytes = @mb, snapshot_utc = @snap, encoding_hint = @hint, source_extent_id = @src, file_extent_id = @file, version_id = @vid, is_delete_marker = @dm, " +
            "noncurrent_since_utc = @ncs, version_seq = nextval('extents_version_seq'), (" + PostgresqlObjectAttributes.Columns + ") = (" + PostgresqlObjectAttributes.Parameters + "), " +
            "object_id = " + PostgresqlContentColumns.ObjectIdForRow + ", content_form = @cform, inline_content = @inline, mode = @pmode, uid = @puid, gid = @pgid, nlink = @pnlink, " +
            "atime_utc = @patime, mtime_utc = @pmtime, ctime_utc = @pctime, birth_utc = @pbirth, dos_attributes = @pdos, manifested = @manifested, metadata_object = @mobj " +
            "WHERE id = @id AND state = 'Pending' AND (@state::text <> 'Active' OR EXISTS (SELECT 1 FROM containers WHERE id = @cid FOR KEY SHARE)) RETURNING version_seq, object_id;";

        /// <summary>
        /// Consume a structured value's intent row as its write commits (the committing transaction inserts the live row
        /// next). Affects 0 rows when the janitor already reclaimed it.
        /// </summary>
        internal const string ConsumePending = "DELETE FROM extents WHERE id = @id AND state = 'Pending';";

        /// <summary>
        /// Drop the intent row of a write whose file was already removed.
        /// </summary>
        internal const string DiscardPending = "SELECT pepperx_release_shards(ARRAY(SELECT id FROM extents WHERE id = @id AND state = 'Pending')::varchar[]); DELETE FROM extents WHERE id = @id AND state = 'Pending';";

        /// <summary>
        /// Remove rows the same transaction created and tombstoned. Parameter <c>@ids</c>.
        /// </summary>
        internal const string PurgeSuperseded = "DELETE FROM extents WHERE id = ANY(@ids) AND state = 'Deleting';";

        /// <summary>
        /// Whether an extent id has a row in any state. Parameter <c>@id</c>.
        /// </summary>
        internal const string AnyRow = "SELECT 1 FROM extents WHERE id = @id;";

        /// <summary>
        /// Lock an intent row, waiting for a transaction that is consuming it. Returns no row when the write committed.
        /// Parameter <c>@id</c>.
        /// </summary>
        internal const string LockPending = "SELECT id FROM extents WHERE id = @id AND state = 'Pending' FOR UPDATE;";

        /// <summary>
        /// Intent rows older than <c>@age</c> (interval), oldest first, up to <c>@limit</c>.
        /// </summary>
        internal const string ListStalePendingWhere =
            " FROM extents WHERE state = 'Pending' AND last_update_utc < now() - @age ORDER BY last_update_utc ASC LIMIT @limit;";

        /// <summary>
        /// Lock a row for reclaiming; the column list is prepended by the caller. A backup reference to the row
        /// takes a key-share lock on it, which conflicts with this one, so no reference can appear while the
        /// row is held.
        /// </summary>
        internal const string LockForReclaimWhere = " FROM extents WHERE id = @id FOR UPDATE;";

        /// <summary>
        /// Lock several dead rows for reclaiming together, leaving out those another session holds. The column list is prepended by
        /// the caller. Parameter <c>@ids</c>.
        /// </summary>
        internal static readonly string LockManyForReclaimWhere =
            " FROM extents WHERE id = ANY(@ids) AND state IN ('Deleting', 'Pending') ORDER BY id FOR UPDATE SKIP LOCKED;";

        /// <summary>
        /// Containers with rows that wait to be destroyed.
        /// </summary>
        internal const string TombstoneContainers = "SELECT DISTINCT container_id FROM extents WHERE state = 'Deleting';";

        /// <summary>
        /// Rows of a container that wait to be destroyed, in the order of an index, from a position on. The column list is prepended by
        /// the caller. Parameters <c>@cid</c>, <c>@key</c>, <c>@id</c>, <c>@leased</c> (false leaves out what is being read), <c>@limit</c>.
        /// Run it after <see cref="EngineQueries.InKeyOrder"/>: right after a large flush the statistics know of no deleted rows, and
        /// PostgreSQL would read and sort all of them for every page.
        /// </summary>
        internal const string TombstonesWhere =
            " FROM extents e WHERE container_id = @cid AND state = 'Deleting' AND (object_key, id) > (@key, @id) " +
            "AND (@leased OR NOT EXISTS (SELECT 1 FROM extent_read_leases l WHERE l.extent_id = e.id AND l.expires_utc > now())) ORDER BY object_key, id LIMIT @limit;";

        /// <summary>
        /// The referenced ones among locked rows. Parameter <c>@ids</c>.
        /// </summary>
        internal static readonly string ReferencedAmong = "SELECT u.id FROM unnest(@ids) AS u(id) WHERE " + Referenced("u.id") + ";";

        /// <summary>
        /// Drop the read leases of several rows, then the rows (see <see cref="DeleteRow"/>). Parameter <c>@ids</c>.
        /// </summary>
        internal const string DeleteRows =
            "DELETE FROM extent_read_leases WHERE extent_id = ANY(@ids); SELECT pepperx_release_shards(@ids::varchar[]); SELECT set_config('synchronous_commit', 'off', true); DELETE FROM extents WHERE id = ANY(@ids);";

        /// <summary>
        /// Whether a backup or a restored row references the extent.
        /// </summary>
        internal static readonly string IsReferenced = "SELECT " + Referenced("@id") + ";";

        /// <summary>
        /// Keep a referenced extent: invisible to readers, file kept until its last reference goes.
        /// </summary>
        internal const string MarkRetained = "UPDATE extents SET state = 'Retained', last_update_utc = now() WHERE id = @id;";

        /// <summary>
        /// Drop a row's read leases.
        /// </summary>
        internal const string DeleteLeases = "DELETE FROM extent_read_leases WHERE extent_id = @id;";

        /// <summary>
        /// Drop a reclaimed row (member rows cascade). The commit does not wait for the WAL flush: if a database crash
        /// brings the row back it is still not live, and the janitor reclaims it again.
        /// </summary>
        internal const string DeleteRow = "SELECT pepperx_release_shards(ARRAY[@id]::varchar[]); DELETE FROM extents WHERE id = @id RETURNING set_config('synchronous_commit', 'off', true);";

        /// <summary>
        /// Release the current snapshot of a structured value that is going away; the column list is appended by
        /// the caller.
        /// </summary>
        internal const string ReleaseSnapshotsReturning =
            "UPDATE extents SET state = 'Deleting', last_update_utc = now() WHERE source_extent_id = @id AND state = 'Snapshot' RETURNING ";

        /// <summary>
        /// Release the current snapshots of several values that are going away; the column list is appended by the caller. Parameter
        /// <c>@ids</c>.
        /// </summary>
        internal const string ReleaseSnapshotsOfManyReturning =
            "UPDATE extents SET state = 'Deleting', last_update_utc = now() WHERE source_extent_id = ANY(@ids) AND state = 'Snapshot' RETURNING ";

        /// <summary>
        /// Retained snapshots of structured values. Parameter <c>@ids</c>: the values.
        /// </summary>
        internal const string RetainedSnapshots = "SELECT id FROM extents WHERE source_extent_id = ANY(@ids) AND state = 'Retained';";

        /// <summary>
        /// Lock the retained ones among <c>@ids</c>; the column list is prepended by the caller. No row can begin to share their files
        /// until the transaction ends.
        /// </summary>
        internal const string LockRetainedWhere = " FROM extents WHERE id = ANY(@ids) AND state = 'Retained' ORDER BY id FOR UPDATE;";

        /// <summary>
        /// Those of <c>@ids</c> whose files a rebuild from storage alone may still need: files that rows share, and replaced files while a
        /// manifest record of their replacement is queued (<see cref="Waits"/>).
        /// </summary>
        internal static readonly string SharedAmong =
            "SELECT file_extent_id FROM extents WHERE file_extent_id = ANY(@ids) UNION " +
            "SELECT f.id FROM extents f WHERE f.id = ANY(@ids) AND " + Waits("f.id") + ";";

        /// <summary>
        /// End the waits of a container whose manifest records are written, or whose replacement is deleted, and return the kept extents that had one. Parameter <c>@cid</c>.
        /// </summary>
        internal const string EndWaits =
            "WITH ended AS (DELETE FROM manifest_waits w WHERE w.container_id = @cid AND (NOT EXISTS (SELECT 1 FROM manifest_queue q WHERE q.object_id = w.object_id AND q.xid = w.xid)" +
            " OR NOT EXISTS (SELECT 1 FROM extents l WHERE l.object_id = w.object_id AND l.state IN ('Active', 'Noncurrent'))) RETURNING w.extent_id) " +
            "SELECT DISTINCT e.id FROM ended JOIN extents e ON e.id = ended.extent_id WHERE e.state IN ('Retained', 'Piece');";

        /// <summary>
        /// Make the version rows <c>@ids</c>, which this transaction replaced, wait for the manifest record that it queues with the content of
        /// object <c>@oid</c>.
        /// </summary>
        internal const string WaitForContent = "SELECT pepperx_manifest_wait(@ids::varchar[], @oid, true);";

        /// <summary>
        /// Whether a restored object may share the file of an extent. A rebuild orders the versions of a key by the identifiers of
        /// their files. Parameters <c>@id</c>, <c>@cid</c>, <c>@key</c>, <c>@versioned</c>.
        /// </summary>
        internal const string CanShareFile =
            "SELECT EXISTS (SELECT 1 FROM extents f WHERE f.id = @id AND f.container_id = @cid AND f.object_key = @key AND (f.state = 'Retained' OR (NOT @versioned AND f.state IN ('Active', 'Deleting')))) " +
            "AND NOT EXISTS (SELECT 1 FROM extents o WHERE o.file_extent_id = @id AND (o.container_id <> @cid OR o.object_key <> @key)) " +
            "AND NOT (@versioned AND EXISTS (SELECT 1 FROM extents o WHERE o.container_id = @cid AND o.object_id = " + NamespaceSql.HistoryObject + " AND o.state IN ('Active', 'Noncurrent') AND NOT o.is_delete_marker " +
            "AND COALESCE(o.file_extent_id, o.id) COLLATE \"C\" >= @id));";

        /// <summary>
        /// Release a retained extent or a data extent whose last reference went away; the column list is appended by the caller.
        /// </summary>
        internal static readonly string ReleaseRetainedReturning =
            "UPDATE extents SET state = 'Deleting', last_update_utc = now() WHERE id = @id AND state IN ('Retained', 'Piece') AND NOT " + Referenced("@id") + " RETURNING ";

        /// <summary>
        /// Retained extents and data extents (state Piece) no longer referenced, up to <c>@limit</c>.
        /// </summary>
        internal static readonly string ListUnreferencedRetained =
            "SELECT e.id FROM extents e WHERE e.state IN ('Retained', 'Piece') AND NOT " + Referenced("e.id") +
            " ORDER BY e.id LIMIT @limit;";

        /// <summary>
        /// Counts for statistics and telemetry: retained extents and bytes, intent rows, snapshot extents.
        /// </summary>
        internal const string Summary =
            "SELECT count(*) FILTER (WHERE state IN ('Retained', 'Piece')), COALESCE(sum(size_bytes) FILTER (WHERE state IN ('Retained', 'Piece')), 0), " +
            "count(*) FILTER (WHERE state = 'Pending'), count(*) FILTER (WHERE state = 'Snapshot') FROM extents WHERE state IN ('Retained', 'Piece', 'Pending', 'Snapshot');";

        /// <summary>
        /// Rows of any state in a container. Parameter <c>@cid</c>.
        /// </summary>
        internal const string CountContainerRows = "SELECT count(*) FROM extents WHERE container_id = @cid;";

        /// <summary>
        /// Lock a live structured value while its snapshot is recorded; returns its state, its version, and the extent
        /// whose file it shares (<c>file_extent_id</c>, set on a promoted noncurrent copy, M7). Parameter <c>@live</c>.
        /// </summary>
        internal const string LockLive = "SELECT state, version, file_extent_id FROM extents WHERE id = @live FOR UPDATE;";

        /// <summary>
        /// Make a written snapshot the value's current snapshot. A file whose intent outlived
        /// <c>Storage.PendingExtentTimeoutSeconds</c> during a capture was kept as <c>Retained</c>, and is as good. Parameters <c>@sid</c>, <c>@size</c>,
        /// <c>@sha</c>, <c>@md5</c>.
        /// </summary>
        internal const string PromoteSnapshot =
            "UPDATE extents SET state = 'Snapshot', size_bytes = @size, sha256 = @sha, md5 = @md5, last_update_utc = now() WHERE id = @sid AND state IN ('Pending', 'Retained') RETURNING 1;";

        /// <summary>
        /// Point the live value at its current snapshot. The value now has a file of its own, so it stops sharing
        /// another extent's file (<c>file_extent_id</c>); the caller releases that extent. Parameters <c>@live</c>,
        /// <c>@loc</c>.
        /// </summary>
        internal const string MarkLiveSnapshot =
            "UPDATE extents SET snapshot_utc = GREATEST(now(), last_update_utc), storage_location = @loc, file_extent_id = NULL WHERE id = @live;";

        /// <summary>
        /// Release the snapshots a new one supersedes; the column list is appended by the caller. Parameters
        /// <c>@live</c>, <c>@sid</c>.
        /// </summary>
        internal const string SupersedeSnapshotsReturning =
            "UPDATE extents SET state = 'Deleting', last_update_utc = now() WHERE source_extent_id = @live AND state = 'Snapshot' AND id <> @sid RETURNING ";

        /// <summary>
        /// Settle a written snapshot that did not become current: <c>Retained</c> when a backup took it, otherwise
        /// <c>Deleting</c>. The column list is appended by the caller. Parameters <c>@sid</c>, <c>@state</c>,
        /// <c>@size</c>, <c>@sha</c>, <c>@md5</c>.
        /// </summary>
        internal const string SettleSnapshotReturning =
            "UPDATE extents SET state = @state, size_bytes = @size, sha256 = @sha, md5 = @md5, last_update_utc = now() WHERE id = @sid AND (state = 'Pending' OR (state = 'Retained' AND @state = 'Retained')) RETURNING ";

        /// <summary>
        /// Tombstone the live value at a key (a restore replacing it); the column list is appended by the caller.
        /// Parameters <c>@cid</c>, <c>@key</c>.
        /// </summary>
        internal const string TombstoneKeyReturning =
            "UPDATE extents SET state = 'Deleting', version = version + 1, last_update_utc = now() WHERE " + NamespaceSql.LiveKey + " AND state = 'Active' RETURNING ";

        /// <summary>
        /// Reference an extent from a backup. Parameters <c>@bid</c>, <c>@eid</c>.
        /// </summary>
        internal const string InsertBackupReference = "INSERT INTO backup_extents (backup_id, extent_id) VALUES (@bid, @eid) ON CONFLICT DO NOTHING;";

        /// <summary>
        /// The newest snapshot of a live structured value; the column list is prepended by the caller.
        /// Parameter <c>@live</c>.
        /// </summary>
        internal const string CurrentSnapshotWhere =
            " FROM extents WHERE source_extent_id = @live AND state = 'Snapshot' ORDER BY id DESC LIMIT 1;";
    }
}
