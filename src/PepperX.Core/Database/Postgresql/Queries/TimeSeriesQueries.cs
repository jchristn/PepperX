namespace PepperX.Core.Database.Postgresql.Queries
{
    /// <summary>
    /// SQL for the time series tables (<c>ts_samples</c>, <c>ts_meta</c>, <c>ts_labels</c>, <c>ts_rules</c>, D30).
    /// Common parameters: <c>@id</c> extent id, <c>@cid</c> container id, <c>@now</c> the command clock,
    /// <c>@vt</c> the time series value type (12).
    /// </summary>
    internal static class TimeSeriesQueries
    {
        /// <summary>
        /// A live time series row of the container. Used inside other queries; parameters <c>@cid</c>, <c>@now</c>,
        /// <c>@vt</c>, table alias <c>e</c>.
        /// </summary>
        private const string LiveSeries = "e.container_id = @cid AND e.state = 'Active' AND e.value_type = @vt AND (e.expires_utc IS NULL OR e.expires_utc > @now)";

        /// <summary>
        /// Series metadata plus the value of the last sample. Columns: retention, chunk size, duplicate policy,
        /// ignore time, ignore value, encoding, total samples, last timestamp, last value.
        /// </summary>
        internal const string ReadMeta =
            "SELECT m.retention_ms, m.chunk_size_bytes, m.duplicate_policy, m.ignore_max_time_diff_ms, m.ignore_max_val_diff, m.encoding, m.total_samples, m.last_ts, " +
            "(SELECT s.value FROM ts_samples s WHERE s.extent_id = m.extent_id AND s.ts = m.last_ts) FROM ts_meta m WHERE m.extent_id = @id;";

        /// <summary>
        /// Labels in the order given.
        /// </summary>
        internal const string ReadLabels = "SELECT name, value FROM ts_labels WHERE extent_id = @id ORDER BY position, name;";

        /// <summary>
        /// Compaction rules in the order created. Columns: destination, aggregator, bucket, alignment, state.
        /// </summary>
        internal const string ReadRules =
            "SELECT destination_key, aggregator, bucket_duration_ms, alignment_ms, state FROM ts_rules WHERE source_extent_id = @id ORDER BY position, destination_key;";

        /// <summary>
        /// The source key of a compaction destination: the live series of the container with a rule naming
        /// <c>@key</c>. Parameters <c>@cid</c>, <c>@key</c>, <c>@now</c>, <c>@vt</c>.
        /// </summary>
        internal const string ReadSourceKey =
            "SELECT pepperx_key_now(e.container_id, e.object_id, e.object_key) AS k FROM ts_rules r JOIN extents e ON e.id = r.source_extent_id WHERE r.destination_key = @key AND " + LiveSeries + " ORDER BY k LIMIT 1;";

        /// <summary>
        /// Insert or update the metadata row.
        /// </summary>
        internal const string UpsertMeta =
            "INSERT INTO ts_meta (extent_id, retention_ms, chunk_size_bytes, duplicate_policy, ignore_max_time_diff_ms, ignore_max_val_diff, encoding, total_samples, first_ts, last_ts) " +
            "VALUES (@id, @ret, @chunk, @dup, @itime, @ival, @enc, @total, (SELECT min(ts) FROM ts_samples WHERE extent_id = @id), @last) " +
            "ON CONFLICT (extent_id) DO UPDATE SET retention_ms = EXCLUDED.retention_ms, chunk_size_bytes = EXCLUDED.chunk_size_bytes, duplicate_policy = EXCLUDED.duplicate_policy, " +
            "ignore_max_time_diff_ms = EXCLUDED.ignore_max_time_diff_ms, ignore_max_val_diff = EXCLUDED.ignore_max_val_diff, encoding = EXCLUDED.encoding, " +
            "total_samples = EXCLUDED.total_samples, first_ts = EXCLUDED.first_ts, last_ts = EXCLUDED.last_ts;";

        /// <summary>
        /// Replace the labels. Parameters <c>@names</c> text[], <c>@values</c> text[].
        /// </summary>
        internal const string ReplaceLabels =
            "DELETE FROM ts_labels WHERE extent_id = @id; " +
            "INSERT INTO ts_labels (extent_id, container_id, name, value, position) " +
            "SELECT @id, @cid, t.n, t.v, (t.p - 1)::integer FROM unnest(@names::text[], @values::text[]) WITH ORDINALITY AS t(n, v, p) ON CONFLICT (extent_id, name) DO NOTHING;";

        /// <summary>
        /// Replace the rules. Parameters <c>@dests</c> bytea[], <c>@aggs</c> text[], <c>@buckets</c> bigint[],
        /// <c>@aligns</c> bigint[], <c>@states</c> bytea[].
        /// </summary>
        internal const string ReplaceRules =
            "DELETE FROM ts_rules WHERE source_extent_id = @id; " +
            "INSERT INTO ts_rules (source_extent_id, destination_key, aggregator, bucket_duration_ms, alignment_ms, state, position) " +
            "SELECT @id, t.d, t.a, t.b, t.l, t.s, (t.p - 1)::integer FROM unnest(@dests::bytea[], @aggs::text[], @buckets::bigint[], @aligns::bigint[], @states::bytea[]) WITH ORDINALITY AS t(d, a, b, l, s, p) " +
            "ON CONFLICT (source_extent_id, destination_key) DO NOTHING;";

        /// <summary>
        /// Drop rules of the container's current series that name <c>@key</c> as their destination (a destination that was
        /// deleted or replaced; RedisTimeSeries removes such rules when the destination goes). Parameters
        /// <c>@cid</c>, <c>@key</c>.
        /// </summary>
        internal const string DropRulesTo =
            "DELETE FROM ts_rules r USING extents e WHERE r.source_extent_id = e.id AND e.container_id = @cid AND e.state = 'Active' AND r.destination_key = @key;";

        /// <summary>
        /// Point the rules of the container's live series at a renamed destination. Parameters <c>@cid</c>,
        /// <c>@old</c>, <c>@new</c>.
        /// </summary>
        internal const string RenameRuleDestination =
            "UPDATE ts_rules r SET destination_key = @new FROM extents e WHERE r.source_extent_id = e.id AND e.container_id = @cid AND e.state = 'Active' AND r.destination_key = @old;";

        /// <summary>
        /// Move a series' labels to another container (<c>MOVE</c>). Parameters <c>@id</c>, <c>@cid</c>.
        /// </summary>
        internal const string MoveLabels = "UPDATE ts_labels SET container_id = @cid WHERE extent_id = @id;";

        /// <summary>
        /// Keys linked by compaction rules to any of <c>@keys</c> (text[]): their rule destinations and their sources.
        /// Parameters <c>@cid</c>, <c>@keys</c>.
        /// </summary>
        internal const string LinkedKeys =
            "SELECT r.destination_key FROM extents e JOIN ts_rules r ON r.source_extent_id = e.id WHERE e.container_id = @cid AND e.state = 'Active' AND e.object_key = ANY(@keys) " +
            "UNION SELECT pepperx_key_now(e.container_id, e.object_id, e.object_key) FROM ts_rules r JOIN extents e ON e.id = r.source_extent_id WHERE e.container_id = @cid AND e.state = 'Active' AND r.destination_key = ANY(@keys);";

        /// <summary>
        /// Labels of the live series of the container having label <c>@name</c> with a value in <c>@values</c>
        /// (text[]). Columns: key, label name, label value, in key then label order.
        /// </summary>
        internal const string LabelsMatching =
            "SELECT pepperx_key_now(e.container_id, e.object_id, e.object_key) AS k, l2.name, l2.value FROM ts_labels l JOIN extents e ON e.id = l.extent_id JOIN ts_labels l2 ON l2.extent_id = e.id " +
            "WHERE l.container_id = @cid AND l.name = @name AND l.value = ANY(@values) AND " + LiveSeries + " ORDER BY k, l2.position, l2.name;";

        /// <summary>
        /// Labels of every labeled live series of the container. Columns as <see cref="LabelsMatching"/>.
        /// </summary>
        internal const string AllLabels =
            "SELECT pepperx_key_now(e.container_id, e.object_id, e.object_key) AS k, l.name, l.value FROM ts_labels l JOIN extents e ON e.id = l.extent_id WHERE l.container_id = @cid AND " + LiveSeries +
            " ORDER BY k, l.position, l.name;";

        /// <summary>
        /// Append a sample.
        /// </summary>
        internal const string InsertSample = "INSERT INTO ts_samples (extent_id, ts, value) VALUES (@id, @ts, @v);";

        /// <summary>
        /// The sample at a timestamp, locked for update.
        /// </summary>
        internal const string SampleAt = "SELECT value FROM ts_samples WHERE extent_id = @id AND ts = @ts FOR UPDATE;";

        /// <summary>
        /// Overwrite the sample at a timestamp.
        /// </summary>
        internal const string UpdateSample = "UPDATE ts_samples SET value = @v WHERE extent_id = @id AND ts = @ts;";

        /// <summary>
        /// Delete samples older than <c>@min</c> (retention).
        /// </summary>
        internal const string TrimBefore = "DELETE FROM ts_samples WHERE extent_id = @id AND ts < @min;";

        /// <summary>
        /// Delete samples in an inclusive range.
        /// </summary>
        internal const string DeleteRange = "DELETE FROM ts_samples WHERE extent_id = @id AND ts >= @from AND ts <= @to;";

        /// <summary>
        /// Samples in an inclusive range, oldest first. <c>@limit</c> null means all.
        /// </summary>
        internal const string RangeAscending = "SELECT ts, value FROM ts_samples WHERE extent_id = @id AND ts >= @from AND ts <= @to ORDER BY ts LIMIT @limit;";

        /// <summary>
        /// Samples in an inclusive range, newest first. <c>@limit</c> null means all.
        /// </summary>
        internal const string RangeDescending = "SELECT ts, value FROM ts_samples WHERE extent_id = @id AND ts >= @from AND ts <= @to ORDER BY ts DESC LIMIT @limit;";

        /// <summary>
        /// Count samples in an inclusive range.
        /// </summary>
        internal const string CountRange = "SELECT count(*) FROM ts_samples WHERE extent_id = @id AND ts >= @from AND ts <= @to;";

        /// <summary>
        /// Every sample, oldest first.
        /// </summary>
        internal const string ReadAllSamples = "SELECT ts, value FROM ts_samples WHERE extent_id = @id ORDER BY ts;";

        /// <summary>
        /// Bulk insert of samples. Parameters <c>@ts</c> bigint[], <c>@vals</c> float8[].
        /// </summary>
        internal const string InsertSamples =
            "INSERT INTO ts_samples (extent_id, ts, value) SELECT @id, t.ts, t.v FROM unnest(@ts::bigint[], @vals::float8[]) AS t(ts, v) ON CONFLICT (extent_id, ts) DO UPDATE SET value = EXCLUDED.value;";

        /// <summary>
        /// Copy a series for <c>COPY</c>: samples, metadata, and labels; not rules (Redis does not copy them).
        /// Parameters <c>@src</c>, <c>@dst</c>, <c>@cid</c> (the destination container).
        /// </summary>
        internal const string CopySeries =
            "INSERT INTO ts_samples (extent_id, ts, value) SELECT @dst, ts, value FROM ts_samples WHERE extent_id = @src; " +
            "INSERT INTO ts_meta (extent_id, retention_ms, chunk_size_bytes, duplicate_policy, ignore_max_time_diff_ms, ignore_max_val_diff, encoding, total_samples, first_ts, last_ts) " +
            "SELECT @dst, retention_ms, chunk_size_bytes, duplicate_policy, ignore_max_time_diff_ms, ignore_max_val_diff, encoding, total_samples, first_ts, last_ts FROM ts_meta WHERE extent_id = @src; " +
            "INSERT INTO ts_labels (extent_id, container_id, name, value, position) SELECT @dst, @cid, name, value, position FROM ts_labels WHERE extent_id = @src;";

        /// <summary>
        /// Copy a whole series to a noncurrent version (D10, M4): samples, metadata, labels, and compaction rules with
        /// their open-bucket state. Rules on a noncurrent row never fire (compaction reads the rules of the live
        /// series only). Parameters <c>@src</c>, <c>@dst</c>, <c>@cid</c>.
        /// </summary>
        internal const string CopySeriesWithRules = CopySeries + " " +
            "INSERT INTO ts_rules (source_extent_id, destination_key, aggregator, bucket_duration_ms, alignment_ms, state, position) " +
            "SELECT @dst, destination_key, aggregator, bucket_duration_ms, alignment_ms, state, position FROM ts_rules WHERE source_extent_id = @src;";

        /// <summary>
        /// Series with retention whose oldest samples fall outside it (for the sweeper). Columns: extent id,
        /// container id, key, retention, last timestamp. Parameter <c>@limit</c>.
        /// </summary>
        internal const string RetentionCandidates =
            "SELECT e.id, e.container_id, pepperx_key_now(e.container_id, e.object_id, e.object_key), m.retention_ms, m.last_ts FROM ts_meta m JOIN extents e ON e.id = m.extent_id " +
            "WHERE e.state = 'Active' AND m.retention_ms > 0 AND m.last_ts > m.retention_ms " +
            "AND EXISTS (SELECT 1 FROM ts_samples s WHERE s.extent_id = m.extent_id AND s.ts < m.last_ts - m.retention_ms) LIMIT @limit;";

        /// <summary>
        /// Trim one series to its retention under the key lock, re-reading the metadata. Returns the samples removed.
        /// </summary>
        internal const string TrimToRetention =
            "WITH m AS (SELECT retention_ms, last_ts FROM ts_meta WHERE extent_id = @id AND retention_ms > 0 AND last_ts > retention_ms), " +
            "d AS (DELETE FROM ts_samples s USING m WHERE s.extent_id = @id AND s.ts < m.last_ts - m.retention_ms RETURNING 1), " +
            "n AS (SELECT count(*) AS c FROM d), " +
            "u AS (UPDATE ts_meta SET total_samples = total_samples - (SELECT c FROM n), first_ts = (SELECT min(ts) FROM ts_samples WHERE extent_id = @id AND ts >= (SELECT last_ts - retention_ms FROM m)) WHERE extent_id = @id AND (SELECT c FROM n) > 0 RETURNING 1) " +
            "SELECT c FROM n;";

        /// <summary>
        /// Accounted member bytes of an extent.
        /// </summary>
        internal const string MemberBytes = "SELECT member_bytes FROM extents WHERE id = @id;";

        /// <summary>
        /// Whether an extent is a live time series (sweeper check under the key lock).
        /// </summary>
        internal const string IsLiveSeries = "SELECT 1 FROM extents WHERE id = @id AND state = 'Active' AND value_type = @vt;";
    }
}
