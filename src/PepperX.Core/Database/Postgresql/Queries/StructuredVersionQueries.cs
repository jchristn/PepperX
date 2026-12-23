namespace PepperX.Core.Database.Postgresql.Queries
{
    using PepperX.Core.Database.Postgresql.Implementations;

    /// <summary>
    /// SQL for structured value history in a versioned container (S3_VERSIONING_PLAN.md D10, V23): the server-side
    /// copy of a current value's row and member rows to a <c>Noncurrent</c> row before a command changes it, the
    /// new version a changing command gives the current row, and the discard of an unused copy. Common parameters:
    /// <c>@src</c> the current row's extent id, <c>@dst</c> the copy's extent id.
    /// </summary>
    internal static class StructuredVersionQueries
    {
        /// <summary>
        /// Lock the current row for the rest of the command, so the snapshot writer cannot move its storage location
        /// (and supersede its snapshot) while the copy takes it. Parameter <c>@src</c>.
        /// </summary>
        internal const string LockCurrent = "SELECT 1 FROM extents WHERE id = @src AND state = 'Active' FOR NO KEY UPDATE;";

        /// <summary>
        /// Insert the noncurrent copy of an active structured row: the same key, value type, change counter, version
        /// ID and <c>version_seq</c>, member counters (plus the command's pending deltas <c>@dc</c>, <c>@db</c>),
        /// expiry, encoding hint, and times, with <c>noncurrent_since_utc = now()</c>. The metadata object of a
        /// structured value lives in its snapshot file's header (M7): when the row has one and its current snapshot
        /// is an extent of its own (D37), the copy shares that file through <c>file_extent_id</c>, which keeps the
        /// snapshot <c>Retained</c> rather than destroyed while the copy exists. Otherwise the copy has no file.
        /// Returns the copy's columns.
        /// </summary>
        internal static readonly string CopyRowReturning =
            "INSERT INTO extents (id, container_id, object_key, state, size_bytes, sha256, md5, etag, content_type, storage_driver, storage_location, has_metadata_object, " +
            "created_utc, last_update_utc, expires_utc, value_type, version, member_count, member_bytes, snapshot_utc, encoding_hint, source_extent_id, file_extent_id, " +
            "version_id, version_seq, is_delete_marker, noncurrent_since_utc, object_id, mode, uid, gid, nlink, atime_utc, mtime_utc, ctime_utc, birth_utc, dos_attributes) " +
            "SELECT @dst, e.container_id, e.object_key, 'Noncurrent', GREATEST(e.member_bytes + @db, 0), e.sha256, e.md5, e.etag, e.content_type, e.storage_driver, " +
            "COALESCE(s.storage_location, ''), s.id IS NOT NULL, e.created_utc, e.last_update_utc, e.expires_utc, e.value_type, e.version, " +
            "GREATEST(e.member_count + @dc, 0), GREATEST(e.member_bytes + @db, 0), NULL, e.encoding_hint, NULL, s.id, e.version_id, e.version_seq, false, now(), " +
            "e.object_id, e.mode, e.uid, e.gid, e.nlink, e.atime_utc, e.mtime_utc, e.ctime_utc, e.birth_utc, e.dos_attributes " +
            "FROM extents e LEFT JOIN LATERAL (SELECT x.id, x.storage_location FROM extents x WHERE e.has_metadata_object AND x.source_extent_id = e.id " +
            "AND x.state = 'Snapshot' AND x.storage_location = e.storage_location ORDER BY x.id DESC LIMIT 1) s ON true " +
            "WHERE e.id = @src AND e.state = 'Active' RETURNING " + PostgresqlExtentMethods.Columns + ";";

        /// <summary>
        /// Copy every hash field exactly (expired fields and the field order included).
        /// </summary>
        internal const string CopyHash =
            "INSERT INTO hash_fields (extent_id, field, value, expires_utc, ordinal) SELECT @dst, field, value, expires_utc, ordinal FROM hash_fields WHERE extent_id = @src;";

        /// <summary>
        /// Record a changing command on a current row that has a noncurrent copy: as
        /// <see cref="StructuredValueQueries.Touch"/>, and give the row its new version ID (<c>@vid</c>) and the next
        /// place in the key's version order. Returns version, member count, member bytes, and <c>version_seq</c>.
        /// </summary>
        internal const string TouchVersioned =
            "WITH t AS (UPDATE extents SET version = version + 1, member_count = member_count + @dc, member_bytes = member_bytes + @db, " +
            "size_bytes = member_bytes + @db, last_update_utc = " + StructuredValueQueries.ChangedUtc + ", version_id = @vid, version_seq = nextval('extents_version_seq') WHERE id = @id AND state = 'Active' " +
            "RETURNING container_id, version, member_count, member_bytes, version_seq), " +
            "c AS (" + ContainerCounterQueries.Insert + "SELECT container_id, " + ContainerCounterQueries.Slot + ", 0, @db, 0, 0, 0, now() FROM t WHERE @db <> 0" +
            ContainerCounterQueries.Merge + " RETURNING 1) " +
            "SELECT version, member_count, member_bytes, version_seq FROM t;";

        /// <summary>
        /// Drop a copy the command did not need (it changed nothing); member rows, labels, and tags cascade.
        /// Parameter <c>@id</c>.
        /// </summary>
        internal const string DiscardCopy = "DELETE FROM extents WHERE id = @id AND state = 'Noncurrent';";
    }
}
