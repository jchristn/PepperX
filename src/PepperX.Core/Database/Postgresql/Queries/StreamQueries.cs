namespace PepperX.Core.Database.Postgresql.Queries
{
    /// <summary>
    /// SQL for <c>stream_entries</c>, <c>stream_meta</c>, <c>stream_groups</c>, <c>stream_consumers</c>, and
    /// <c>stream_pending</c>. Every id part parameter (<c>@ms</c>, <c>@seq</c>, and the like) is already in the
    /// order-preserving column form produced by <see cref="Implementations.PostgresqlStreamMethods.ToColumn"/>.
    /// Common parameters: <c>@eid</c> extent id, <c>@group</c> and <c>@consumer</c> bytea.
    /// </summary>
    internal static class StreamQueries
    {
        /// <summary>
        /// Append or overwrite an entry. Parameter <c>@fields</c> bytea (encoded field and value list).
        /// </summary>
        internal const string InsertEntry = "INSERT INTO stream_entries (extent_id, id_ms, id_seq, fields) VALUES (@eid, @ms, @seq, @fields);";

        /// <summary>
        /// Read one entry.
        /// </summary>
        internal const string GetEntry = "SELECT id_ms, id_seq, fields FROM stream_entries WHERE extent_id = @eid AND id_ms = @ms AND id_seq = @seq;";

        /// <summary>
        /// Entries between two ids inclusive, ascending. Parameters <c>@sms</c>, <c>@sseq</c>, <c>@ems</c>,
        /// <c>@eseq</c>, <c>@limit</c> (bigint, NULL for no limit).
        /// </summary>
        internal const string RangeAscending =
            "SELECT id_ms, id_seq, fields FROM stream_entries WHERE extent_id = @eid AND (id_ms, id_seq) >= (@sms, @sseq) AND (id_ms, id_seq) <= (@ems, @eseq) " +
            "ORDER BY id_ms ASC, id_seq ASC LIMIT @limit;";

        /// <summary>
        /// Entries between two ids inclusive, descending. Same parameters as <see cref="RangeAscending"/>.
        /// </summary>
        internal const string RangeDescending =
            "SELECT id_ms, id_seq, fields FROM stream_entries WHERE extent_id = @eid AND (id_ms, id_seq) >= (@sms, @sseq) AND (id_ms, id_seq) <= (@ems, @eseq) " +
            "ORDER BY id_ms DESC, id_seq DESC LIMIT @limit;";

        /// <summary>
        /// Delete an entry. Returns its encoded fields.
        /// </summary>
        internal const string DeleteEntry = "DELETE FROM stream_entries WHERE extent_id = @eid AND id_ms = @ms AND id_seq = @seq RETURNING fields;";

        /// <summary>
        /// Count entries.
        /// </summary>
        internal const string CountEntries = "SELECT count(*) FROM stream_entries WHERE extent_id = @eid;";

        /// <summary>
        /// Read every entry in id order.
        /// </summary>
        internal const string ReadAllEntries = "SELECT id_ms, id_seq, fields FROM stream_entries WHERE extent_id = @eid ORDER BY id_ms ASC, id_seq ASC;";

        /// <summary>
        /// Read the stream's counters.
        /// </summary>
        internal const string GetMeta = "SELECT last_id_ms, last_id_seq, max_deleted_ms, max_deleted_seq, entries_added FROM stream_meta WHERE extent_id = @eid;";

        /// <summary>
        /// Insert or overwrite the stream's counters. Parameters <c>@lms</c>, <c>@lseq</c>, <c>@dms</c>,
        /// <c>@dseq</c>, <c>@added</c>.
        /// </summary>
        internal const string UpsertMeta =
            "INSERT INTO stream_meta (extent_id, last_id_ms, last_id_seq, max_deleted_ms, max_deleted_seq, entries_added) VALUES (@eid, @lms, @lseq, @dms, @dseq, @added) " +
            "ON CONFLICT (extent_id) DO UPDATE SET last_id_ms = EXCLUDED.last_id_ms, last_id_seq = EXCLUDED.last_id_seq, " +
            "max_deleted_ms = EXCLUDED.max_deleted_ms, max_deleted_seq = EXCLUDED.max_deleted_seq, entries_added = EXCLUDED.entries_added;";

        /// <summary>
        /// Read every consumer group in name order.
        /// </summary>
        internal const string ReadGroups = "SELECT name, last_delivered_ms, last_delivered_seq, entries_read FROM stream_groups WHERE extent_id = @eid ORDER BY name;";

        /// <summary>
        /// Insert or overwrite a consumer group. Parameters <c>@ms</c>, <c>@seq</c> (last delivered id),
        /// <c>@read</c> (bigint or NULL).
        /// </summary>
        internal const string UpsertGroup =
            "INSERT INTO stream_groups (extent_id, name, last_delivered_ms, last_delivered_seq, entries_read) VALUES (@eid, @group, @ms, @seq, @read) " +
            "ON CONFLICT (extent_id, name) DO UPDATE SET last_delivered_ms = EXCLUDED.last_delivered_ms, last_delivered_seq = EXCLUDED.last_delivered_seq, entries_read = EXCLUDED.entries_read;";

        /// <summary>
        /// Delete a consumer group (its consumers and pending entries cascade).
        /// </summary>
        internal const string DeleteGroup = "DELETE FROM stream_groups WHERE extent_id = @eid AND name = @group RETURNING 1;";

        /// <summary>
        /// Read a group's consumers in name order.
        /// </summary>
        internal const string ReadConsumers = "SELECT name, seen_utc, active_utc FROM stream_consumers WHERE extent_id = @eid AND group_name = @group ORDER BY name;";

        /// <summary>
        /// Insert a consumer or refresh its times. Parameters <c>@seen</c> timestamptz, <c>@active</c>
        /// timestamptz or NULL (NULL keeps the current active time).
        /// </summary>
        internal const string UpsertConsumer =
            "INSERT INTO stream_consumers (extent_id, group_name, name, seen_utc, active_utc) VALUES (@eid, @group, @consumer, @seen, @active) " +
            "ON CONFLICT (extent_id, group_name, name) DO UPDATE SET seen_utc = EXCLUDED.seen_utc, active_utc = COALESCE(EXCLUDED.active_utc, stream_consumers.active_utc);";

        /// <summary>
        /// Delete a consumer (its pending entries cascade).
        /// </summary>
        internal const string DeleteConsumer = "DELETE FROM stream_consumers WHERE extent_id = @eid AND group_name = @group AND name = @consumer RETURNING 1;";

        /// <summary>
        /// Read a group's pending entries in id order.
        /// </summary>
        internal const string ReadPending =
            "SELECT id_ms, id_seq, consumer, delivered_unix_ms, delivery_count FROM stream_pending WHERE extent_id = @eid AND group_name = @group ORDER BY id_ms ASC, id_seq ASC;";

        /// <summary>
        /// Insert or overwrite a pending entry. Parameters <c>@ms</c>, <c>@seq</c>, <c>@delivered</c>,
        /// <c>@count</c>.
        /// </summary>
        internal const string UpsertPending =
            "INSERT INTO stream_pending (extent_id, group_name, id_ms, id_seq, consumer, delivered_unix_ms, delivery_count) VALUES (@eid, @group, @ms, @seq, @consumer, @delivered, @count) " +
            "ON CONFLICT (extent_id, group_name, id_ms, id_seq) DO UPDATE SET consumer = EXCLUDED.consumer, delivered_unix_ms = EXCLUDED.delivered_unix_ms, delivery_count = EXCLUDED.delivery_count;";

        /// <summary>
        /// Delete (acknowledge) a pending entry.
        /// </summary>
        internal const string DeletePending = "DELETE FROM stream_pending WHERE extent_id = @eid AND group_name = @group AND id_ms = @ms AND id_seq = @seq RETURNING 1;";

        /// <summary>
        /// Binary COPY target for bulk entry insert.
        /// </summary>
        internal const string CopyInEntries = "COPY stream_entries (extent_id, id_ms, id_seq, fields) FROM STDIN (FORMAT BINARY)";
    }
}
