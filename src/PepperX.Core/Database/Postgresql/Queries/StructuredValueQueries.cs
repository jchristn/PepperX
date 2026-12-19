namespace PepperX.Core.Database.Postgresql.Queries
{
    /// <summary>
    /// SQL over the <c>extents</c> row of a structured value: the change counter, member counters, and snapshot
    /// bookkeeping. A structured value's <c>size_bytes</c> always equals its <c>member_bytes</c>, so the
    /// container byte counter keeps meaning "bytes held". Common parameter: <c>@id</c> extent id.
    /// </summary>
    internal static class StructuredValueQueries
    {
        /// <summary>
        /// Count live (active, unexpired) keys by value type, cluster-wide. Returns <c>value_type</c> and the count.
        /// </summary>
        internal const string CountKeysByType =
            "SELECT value_type, count(*) FROM extents WHERE state = 'Active' AND (expires_utc IS NULL OR expires_utc > now()) GROUP BY value_type;";

        /// <summary>
        /// The stale-snapshot predicate on an <c>extents</c> row (matches <c>ix_extents_snapshot_stale</c>).
        /// </summary>
        internal const string Stale = "state = 'Active' AND value_type <> 0 AND (snapshot_utc IS NULL OR snapshot_utc < last_update_utc)";

        /// <summary>
        /// The change time of a row whose value, key, or expiry changes. <c>now()</c> is when the transaction began, and a
        /// snapshot may have been recorded since, so it is always after the snapshot: otherwise <see cref="Stale"/> would not see
        /// the change, and it would never reach a file. A string has no snapshot time, and GREATEST ignores nulls.
        /// </summary>
        internal const string ChangedUtc = "GREATEST(now(), snapshot_utc + interval '1 microsecond')";

        /// <summary>
        /// Record one change: bump the version, apply member deltas, stamp the change time, and move the
        /// container byte counter by the same byte delta. Parameters <c>@dc</c> and <c>@db</c> bigint.
        /// Returns the new version, member count, and member bytes.
        /// </summary>
        internal const string Touch =
            "WITH t AS (UPDATE extents SET version = version + 1, member_count = member_count + @dc, member_bytes = member_bytes + @db, " +
            "size_bytes = member_bytes + @db, last_update_utc = " + ChangedUtc + " WHERE id = @id AND state = 'Active' RETURNING container_id, version, member_count, member_bytes), " +
            "c AS (" + ContainerCounterQueries.Insert + "SELECT container_id, " + ContainerCounterQueries.Slot + ", 0, @db, 0, 0, 0, now() FROM t WHERE @db <> 0" +
            ContainerCounterQueries.Merge + " RETURNING 1) " +
            "SELECT version, member_count, member_bytes FROM t;";

        /// <summary>
        /// As <see cref="Touch"/>, leaving the container byte counter to the caller. Same parameters and result.
        /// </summary>
        internal const string TouchRow =
            "UPDATE extents SET version = version + 1, member_count = member_count + @dc, member_bytes = member_bytes + @db, " +
            "size_bytes = member_bytes + @db, last_update_utc = " + ChangedUtc + " WHERE id = @id AND state = 'Active' RETURNING version, member_count, member_bytes;";

        /// <summary>
        /// Set a row's encoding hint (<c>geo</c> on a sorted set last written by a <c>GEO*</c> command). Parameters
        /// <c>@id</c>, <c>@hint</c>.
        /// </summary>
        internal const string SetEncodingHint = "UPDATE extents SET encoding_hint = @hint WHERE id = @id;";

        /// <summary>
        /// Read a live active row by key, locking it for the rest of the transaction. Parameters <c>@cid</c>,
        /// <c>@key</c>; the column list is appended by the caller.
        /// </summary>
        internal const string ReadActiveForUpdateWhere =
            " FROM extents WHERE container_id = @cid AND object_key = @key AND state = 'Active' AND (expires_utc IS NULL OR expires_utc > now()) LIMIT 1 FOR UPDATE;";

        /// <summary>
        /// Read an active structured row by id (no lock); the column list is appended by the caller.
        /// </summary>
        internal const string ReadActiveStructuredByIdWhere = " FROM extents WHERE id = @id AND state = 'Active' AND value_type <> 0;";

        /// <summary>
        /// Record a written snapshot when the value is still active at the version read. The snapshot time is
        /// never earlier than the last change, so the row is not stale afterward. Parameters <c>@ver</c>,
        /// <c>@loc</c>.
        /// </summary>
        internal const string MarkSnapshot =
            "UPDATE extents SET snapshot_utc = GREATEST(now(), last_update_utc), storage_location = @loc WHERE id = @id AND state = 'Active' AND version = @ver RETURNING 1;";

        /// <summary>
        /// Forget a value's snapshot time.
        /// </summary>
        internal const string MarkStale = "UPDATE extents SET snapshot_utc = NULL WHERE id = @id AND value_type <> 0 RETURNING 1;";

        /// <summary>
        /// Stale values unchanged for at least <c>@age</c> (interval), oldest change first, up to <c>@limit</c>;
        /// the column list is prepended by the caller.
        /// </summary>
        internal const string ListStaleWhere = " FROM extents WHERE " + Stale + " AND last_update_utc <= now() - @age ORDER BY last_update_utc ASC LIMIT @limit;";

        /// <summary>
        /// Count stale values.
        /// </summary>
        internal const string CountStale = "SELECT count(*) FROM extents WHERE " + Stale + ";";

        /// <summary>
        /// Take the cluster-wide snapshot claim on a dedicated session. Parameter <c>@lock</c> bigint.
        /// </summary>
        internal const string TryClaim = "SELECT pg_try_advisory_lock(@lock);";

        /// <summary>
        /// Release the snapshot claim. Parameter <c>@lock</c> bigint.
        /// </summary>
        internal const string ReleaseClaim = "SELECT pg_advisory_unlock(@lock);";

        /// <summary>
        /// Set a restored value's counters and snapshot time. Parameters <c>@mc</c>, <c>@mb</c>, <c>@snap</c>.
        /// </summary>
        internal const string SetRestoredCounters =
            "UPDATE extents SET member_count = @mc, member_bytes = @mb, size_bytes = @mb, snapshot_utc = @snap WHERE id = @id;";

        /// <summary>
        /// Move a container's counters. Parameters <c>@cid</c>, <c>@od</c>, <c>@bd</c>.
        /// </summary>
        internal const string AdjustContainer = ContainerCounterQueries.Adjust;

        /// <summary>
        /// Read a row's labels.
        /// </summary>
        internal const string Labels = "SELECT label FROM extent_labels WHERE extent_id = @id;";

        /// <summary>
        /// Read a row's tags.
        /// </summary>
        internal const string Tags = "SELECT tag_key, tag_value FROM extent_tags WHERE extent_id = @id;";

        /// <summary>
        /// Select the existing ids among a batch. Parameter <c>@ids</c> text[].
        /// </summary>
        internal const string ExistingIds = "SELECT id FROM extents WHERE id = ANY(@ids);";
    }
}
