namespace PepperX.Core.Database.Postgresql.Queries
{
    /// <summary>
    /// SQL for extent references (D37): intent rows written before a file, the reference check, reclaiming an
    /// extent under its row lock, retained extents, and one row per structured-value snapshot. An extent is
    /// referenced when a backup lists it (<c>backup_extents</c>) or a restored row shares its file
    /// (<c>extents.file_extent_id</c>); both checks are indexed <c>EXISTS</c> queries, never a stored count.
    /// Column lists are appended by the caller from <see cref="Implementations.PostgresqlExtentMethods.Columns"/>.
    /// </summary>
    internal static class ExtentReferenceQueries
    {
        /// <summary>
        /// The reference predicate for an extent id expression (an indexed lookup in each table).
        /// </summary>
        /// <param name="idExpression">SQL expression naming the extent id.</param>
        /// <returns>The predicate.</returns>
        internal static string Referenced(string idExpression)
        {
            return "(EXISTS (SELECT 1 FROM backup_extents br WHERE br.extent_id = " + idExpression + ") OR EXISTS (SELECT 1 FROM extents fr WHERE fr.file_extent_id = " + idExpression + "))";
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
            PostgresqlObjectAttributes.Columns + ") " +
            "SELECT @id, @cid, @key, @state, @size, @sha, @md5, @etag, @ct, @driver, @loc, @hasobj, @cu, @lu, @exp, @vt, @ver, @mc, @mb, @snap, @hint, @src, @file, @vid, @dm, @ncs, " +
            PostgresqlObjectAttributes.Parameters + " " +
            "WHERE @state::text <> 'Active' OR EXISTS (SELECT 1 FROM containers WHERE id = @cid FOR KEY SHARE) RETURNING version_seq;";

        /// <summary>
        /// Write an intent row before an extent file is written. Parameters <c>@id</c>, <c>@cid</c>, <c>@key</c>,
        /// <c>@driver</c>, <c>@loc</c>, <c>@vt</c> smallint, <c>@ver</c> bigint, <c>@src</c> (nullable).
        /// </summary>
        internal const string InsertPending =
            "INSERT INTO extents (id, container_id, object_key, state, size_bytes, sha256, storage_driver, storage_location, value_type, version, source_extent_id) " +
            "VALUES (@id, @cid, @key, 'Pending', 0, '', @driver, @loc, @vt, @ver, @src);";

        /// <summary>
        /// Consume an intent row as its write commits (the committing transaction inserts the live row next).
        /// Affects 0 rows when the janitor already reclaimed it.
        /// </summary>
        internal const string ConsumePending = "DELETE FROM extents WHERE id = @id AND state = 'Pending';";

        /// <summary>
        /// Drop the intent row of a write whose file was already removed.
        /// </summary>
        internal const string DiscardPending = "DELETE FROM extents WHERE id = @id AND state = 'Pending';";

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
        /// Drop a row (member rows cascade).
        /// </summary>
        internal const string DeleteRow = "DELETE FROM extents WHERE id = @id;";

        /// <summary>
        /// Release the current snapshot of a structured value that is going away; the column list is appended by
        /// the caller.
        /// </summary>
        internal const string ReleaseSnapshotsReturning =
            "UPDATE extents SET state = 'Deleting', last_update_utc = now() WHERE source_extent_id = @id AND state = 'Snapshot' RETURNING ";

        /// <summary>
        /// Release a retained extent whose last reference went away; the column list is appended by the caller.
        /// </summary>
        internal static readonly string ReleaseRetainedReturning =
            "UPDATE extents SET state = 'Deleting', last_update_utc = now() WHERE id = @id AND state = 'Retained' AND NOT " + Referenced("@id") + " RETURNING ";

        /// <summary>
        /// Retained extents no longer referenced, up to <c>@limit</c>.
        /// </summary>
        internal static readonly string ListUnreferencedRetained =
            "SELECT e.id FROM extents e WHERE e.state = 'Retained' AND NOT " + Referenced("e.id") + " ORDER BY e.id LIMIT @limit;";

        /// <summary>
        /// Counts for statistics and telemetry: retained extents and bytes, intent rows, snapshot extents.
        /// </summary>
        internal const string Summary =
            "SELECT count(*) FILTER (WHERE state = 'Retained'), COALESCE(sum(size_bytes) FILTER (WHERE state = 'Retained'), 0), " +
            "count(*) FILTER (WHERE state = 'Pending'), count(*) FILTER (WHERE state = 'Snapshot') FROM extents WHERE state IN ('Retained', 'Pending', 'Snapshot');";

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
        /// Make a written snapshot the value's current snapshot. Parameters <c>@sid</c>, <c>@size</c>,
        /// <c>@sha</c>, <c>@md5</c>.
        /// </summary>
        internal const string PromoteSnapshot =
            "UPDATE extents SET state = 'Snapshot', size_bytes = @size, sha256 = @sha, md5 = @md5, last_update_utc = now() WHERE id = @sid AND state = 'Pending' RETURNING 1;";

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
            "UPDATE extents SET state = @state, size_bytes = @size, sha256 = @sha, md5 = @md5, last_update_utc = now() WHERE id = @sid AND state = 'Pending' RETURNING ";

        /// <summary>
        /// Serialize writers of one key for the rest of the transaction (the same lock a replace takes).
        /// Parameters <c>@cid</c>, <c>@key</c>.
        /// </summary>
        internal const string LockKey = "SELECT pg_advisory_xact_lock(hashtext(@cid || E'\\n' || encode(@key, 'escape')));";

        /// <summary>
        /// Tombstone the live value at a key (a restore replacing it); the column list is appended by the caller.
        /// Parameters <c>@cid</c>, <c>@key</c>.
        /// </summary>
        internal const string TombstoneKeyReturning =
            "UPDATE extents SET state = 'Deleting', version = version + 1, last_update_utc = now() WHERE container_id = @cid AND object_key = @key AND state = 'Active' RETURNING ";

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
