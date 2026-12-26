namespace PepperX.Core.Database.Postgresql.Queries
{
    /// <summary>
    /// SQL over <c>backups</c> and <c>backup_extents</c> (D37). Common parameters: <c>@id</c> or <c>@bid</c> backup
    /// id, <c>@cid</c> container id (null for a whole-node backup).
    /// </summary>
    internal static class BackupQueries
    {
        /// <summary>
        /// The columns of a backup row.
        /// </summary>
        internal const string Columns =
            "id, name, container_id, container_name, state, node_id, created_utc, completed_utc, expires_utc, object_count, total_bytes, extent_count, " +
            "CASE WHEN state = 'Creating' THEN COALESCE((SELECT j.units_total FROM storage_jobs j WHERE j.kind = 'Backup' AND j.purpose_key = backups.id AND j.state IN ('Queued', 'Running', 'Failed') LIMIT 1), planned_objects) ELSE planned_objects END AS planned_objects, " +
            "CASE WHEN state = 'Creating' THEN COALESCE((SELECT j.units_done FROM storage_jobs j WHERE j.kind = 'Backup' AND j.purpose_key = backups.id AND j.state IN ('Queued', 'Running', 'Failed') LIMIT 1), processed_objects) ELSE processed_objects END AS processed_objects, " +
            "export_location, error, include_versions, last_update_utc";

        /// <summary>
        /// Insert a backup.
        /// </summary>
        internal const string Insert =
            "INSERT INTO backups (id, name, container_id, container_name, state, node_id, created_utc, expires_utc, include_versions, last_update_utc) " +
            "VALUES (@id, @name, @cid, @cname, @state, @node, @cu, @exp, @iv, now()) ON CONFLICT (id) DO NOTHING;";

        /// <summary>
        /// Insert a backup restored from its export with every column.
        /// </summary>
        internal const string InsertComplete =
            "INSERT INTO backups (id, name, container_id, container_name, state, node_id, created_utc, completed_utc, expires_utc, object_count, total_bytes, extent_count, planned_objects, processed_objects, export_location, error, include_versions, last_update_utc) " +
            "VALUES (@id, @name, @cid, @cname, @state, @node, @cu, @done, @exp, @oc, @tb, @ec, @po, @pr, @loc, @err, @iv, now()) ON CONFLICT (id) DO NOTHING;";

        /// <summary>
        /// Read one backup; the column list is prepended by the caller.
        /// </summary>
        internal const string ReadWhere = " FROM backups WHERE id = @id;";

        /// <summary>
        /// A page of backups newest first, after <c>@after</c> (null for the first page), optionally for one
        /// container name (<c>@cname</c>) and some container names (<c>@cnames</c>); the column list is prepended by the caller.
        /// </summary>
        internal const string PageWhere =
            " FROM backups WHERE (@after::varchar IS NULL OR id < @after) AND (@cname::varchar IS NULL OR container_name = @cname) AND (@cnames::varchar[] IS NULL OR container_name = ANY(@cnames)) ORDER BY id DESC LIMIT @limit;";

        /// <summary>
        /// Count backups, optionally for one container name (<c>@cname</c>) and some container names (<c>@cnames</c>).
        /// </summary>
        internal const string Count = "SELECT count(*) FROM backups WHERE (@cname::varchar IS NULL OR container_name = @cname) AND (@cnames::varchar[] IS NULL OR container_name = ANY(@cnames));";

        /// <summary>
        /// Count backups after a token.
        /// </summary>
        internal const string CountAfter = "SELECT count(*) FROM backups WHERE (@after::varchar IS NULL OR id < @after) AND (@cname::varchar IS NULL OR container_name = @cname) AND (@cnames::varchar[] IS NULL OR container_name = ANY(@cnames));";

        /// <summary>
        /// Mark completed, counting the backup's references.
        /// </summary>
        internal const string Complete =
            "UPDATE backups SET state = 'Completed', completed_utc = now(), export_location = @loc, object_count = @oc, total_bytes = @tb, planned_objects = @oc, processed_objects = @oc, " +
            "extent_count = (SELECT count(*) FROM backup_extents WHERE backup_id = @id), last_update_utc = now() WHERE id = @id AND state = 'Creating' RETURNING " + Columns + ";";

        /// <summary>
        /// Mark failed.
        /// </summary>
        internal const string Fail = "UPDATE backups SET state = 'Failed', completed_utc = now(), error = @err, " +
            "planned_objects = COALESCE((SELECT j.units_total FROM storage_jobs j WHERE j.kind = 'Backup' AND j.purpose_key = backups.id AND j.state = 'Running'), planned_objects), " +
            "processed_objects = COALESCE((SELECT j.units_done FROM storage_jobs j WHERE j.kind = 'Backup' AND j.purpose_key = backups.id AND j.state = 'Running'), processed_objects), last_update_utc = now() WHERE id = @id AND state = 'Creating';";

        /// <summary>
        /// Put a backup that is not complete back to the start of its capture. Parameters: id.
        /// </summary>
        internal const string Restart =
            "UPDATE backups SET state = 'Creating', error = NULL, completed_utc = NULL, last_update_utc = now() WHERE id = @id AND state <> 'Completed';";

        /// <summary>
        /// Drop a backup's references, returning the extent ids.
        /// </summary>
        internal const string DeleteReferences = "DELETE FROM backup_extents WHERE backup_id = @id RETURNING extent_id;";

        /// <summary>
        /// Drop a backup.
        /// </summary>
        internal const string Delete = "DELETE FROM backups WHERE id = @id RETURNING 1;";

        /// <summary>
        /// Release the retained extents among <c>@ids</c> (text[]) that nothing references any longer; the column
        /// list is appended by the caller.
        /// </summary>
        internal static readonly string ReleaseRetainedManyReturning =
            "UPDATE extents e SET state = 'Deleting', last_update_utc = now() WHERE e.id = ANY(@ids) AND e.state IN ('Retained', 'Piece') AND NOT " +
            ExtentReferenceQueries.Referenced("e.id") + " RETURNING ";

        /// <summary>
        /// Count the strings in scope: live ones, and with <c>@versions</c> the noncurrent versions too.
        /// </summary>
        internal const string CountLiveStrings = "SELECT count(*) FROM extents e WHERE " + _LiveStrings + ";";

        /// <summary>
        /// Reference extents. Parameters <c>@bid</c> and <c>@ids</c> (varchar[]).
        /// </summary>
        internal const string ReferenceExtents =
            "INSERT INTO backup_extents (backup_id, extent_id) SELECT @bid, x FROM unnest(@ids) AS x ON CONFLICT DO NOTHING;";

        /// <summary>
        /// Object versioning (V5): a page of the delete markers in scope by id (markers have no file, so a backup
        /// exports them without referencing them); the column list (prefixed <c>e.</c>) is prepended by the caller.
        /// </summary>
        internal const string DeleteMarkersPageWhere =
            " FROM extents e WHERE e.state = 'DeleteMarker' AND (@cid::varchar IS NULL OR e.container_id = @cid) AND e.id > @after ORDER BY e.id LIMIT @limit;";

        /// <summary>
        /// Count live structured values in scope (for progress), and with <c>@versions</c> the noncurrent structured
        /// versions too (D10, V25).
        /// </summary>
        internal const string CountLiveStructured =
            "SELECT count(*) FROM extents WHERE value_type <> 0 AND ((state = 'Active' AND (expires_utc IS NULL OR expires_utc > now())) OR (@versions AND state = 'Noncurrent')) " +
            "AND (@cid::varchar IS NULL OR container_id = @cid);";

        /// <summary>
        /// A page of the strings in scope by id; the column list (prefixed <c>e.</c>) is prepended by the caller.
        /// </summary>
        internal const string LiveStringsPageWhere =
            " FROM extents e WHERE " + _LiveStrings + " AND e.id > @after ORDER BY e.id LIMIT @limit;";

        private const string _LiveStrings =
            "e.value_type = 0 AND ((e.state = 'Active' AND (e.expires_utc IS NULL OR e.expires_utc > now())) OR (@versions AND e.state = 'Noncurrent')) " +
            "AND (@cid::varchar IS NULL OR e.container_id = @cid)";

        /// <summary>
        /// A page of live structured values in scope by id, with the id and version of each one's current
        /// snapshot; the column list (prefixed <c>e.</c>) is prepended by the caller. With <c>@versions</c> the page
        /// includes noncurrent structured versions (D10, V25), which are snapshotted like current values.
        /// </summary>
        internal const string LiveStructuredPageWhere =
            ", s.id AS snap_id, s.version AS snap_version, s.size_bytes AS snap_size, s.sha256 AS snap_sha, s.storage_location AS snap_location " +
            "FROM extents e LEFT JOIN LATERAL (SELECT x.id, x.version, x.size_bytes, x.sha256, x.storage_location FROM extents x " +
            "WHERE x.source_extent_id = e.id AND x.state = 'Snapshot' ORDER BY x.id DESC LIMIT 1) s ON true " +
            "WHERE e.value_type <> 0 AND ((e.state = 'Active' AND (e.expires_utc IS NULL OR e.expires_utc > now())) OR (@versions AND e.state = 'Noncurrent')) " +
            "AND (@cid::varchar IS NULL OR e.container_id = @cid) AND e.id > @after " +
            "ORDER BY e.id LIMIT @limit;";

        /// <summary>
        /// Labels of a batch of rows. Parameter <c>@ids</c> text[].
        /// </summary>
        internal const string LabelsMany = "SELECT extent_id, label FROM extent_labels WHERE extent_id = ANY(@ids);";

        /// <summary>
        /// Tags of a batch of rows. Parameter <c>@ids</c> text[].
        /// </summary>
        internal const string TagsMany = "SELECT extent_id, tag_key, tag_value FROM extent_tags WHERE extent_id = ANY(@ids);";

        /// <summary>
        /// Container names by id for a batch. Parameter <c>@ids</c> text[].
        /// </summary>
        internal const string ContainerNames = "SELECT id, name FROM containers WHERE id = ANY(@ids);";

        /// <summary>
        /// Completed backups past their expiry.
        /// </summary>
        internal const string Expired = "SELECT id FROM backups WHERE state = 'Completed' AND expires_utc IS NOT NULL AND expires_utc <= now() ORDER BY id;";

        /// <summary>
        /// Completed backups beyond the newest <c>@keep</c>.
        /// </summary>
        internal const string BeyondCount = "SELECT id FROM backups WHERE state = 'Completed' ORDER BY id DESC OFFSET @keep;";

        /// <summary>
        /// Creating backups unchanged for <c>@age</c> (interval).
        /// </summary>
        internal const string StaleCreating = "SELECT id FROM backups WHERE state = 'Creating' AND last_update_utc < now() - @age " +
            "AND NOT EXISTS (SELECT 1 FROM storage_jobs j WHERE j.kind = 'Backup' AND j.purpose_key = backups.id AND j.state IN ('Queued', 'Running', 'Failed')) ORDER BY id;";

        /// <summary>
        /// The extent ids a backup references.
        /// </summary>
        internal const string References = "SELECT extent_id FROM backup_extents WHERE backup_id = @id;";

        /// <summary>
        /// Backup counts for statistics.
        /// </summary>
        internal const string Summary =
            "SELECT count(*), count(*) FILTER (WHERE state = 'Completed'), max(completed_utc) FILTER (WHERE state = 'Completed'), " +
            "(SELECT count(DISTINCT extent_id) FROM backup_extents) FROM backups;";

        /// <summary>
        /// Whether an extent row exists. Parameter <c>@eid</c>.
        /// </summary>
        internal const string ExtentExists = "SELECT 1 FROM extents WHERE id = @eid;";
    }
}
