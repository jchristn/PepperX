namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Database.Postgresql.Queries;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.TimeSeries;
    using PepperX.Core.Enums;

    /// <summary>
    /// Row access for Durable time series (D30): metadata in <c>ts_meta</c>, labels in <c>ts_labels</c> (with the
    /// container id for the label index), compaction rules with their open-bucket state in <c>ts_rules</c>, and
    /// samples in <c>ts_samples</c>. A destination's source key is not stored: it is the live series of the
    /// container whose rule names the destination. Every method runs on the caller's connection and transaction.
    /// </summary>
    public static class PostgresqlTimeSeriesMethods
    {
        #region Public-Members

        /// <summary>
        /// The stored value type of a time series.
        /// </summary>
        public static readonly short ValueTypeCode = (short)ValueTypeEnum.TimeSeries;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read a series' metadata, labels, rules, and source key.
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="transaction">Transaction.</param>
        /// <param name="extentId">Extent id.</param>
        /// <param name="containerId">Container id.</param>
        /// <param name="key">Key.</param>
        /// <param name="now">Clock for liveness of the source.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Metadata (defaults when the row is missing).</returns>
        public static async Task<TimeSeriesMeta> ReadMetaAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, string containerId, string key, DateTime now, CancellationToken token = default)
        {
            TimeSeriesMeta meta = new TimeSeriesMeta();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(TimeSeriesQueries.ReadMeta, connection, transaction))
            {
                cmd.Parameters.AddWithValue("id", extentId);
                await using (NpgsqlDataReader r = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (await r.ReadAsync(token).ConfigureAwait(false))
                    {
                        meta.RetentionMs = r.GetInt64(0);
                        meta.ChunkSizeBytes = r.GetInt32(1);
                        if (!r.IsDBNull(2))
                        {
                            TimeSeriesDuplicatePolicyEnum p;
                            if (TimeSeriesDuplicateResolver.TryParse(r.GetString(2), out p)) meta.DuplicatePolicy = p;
                        }
                        meta.IgnoreMaxTimeDiff = r.GetInt64(3);
                        meta.IgnoreMaxValDiff = r.GetDouble(4);
                        meta.Uncompressed = String.Equals(r.GetString(5), "UNCOMPRESSED", StringComparison.Ordinal);
                        meta.TotalSamples = r.GetInt64(6);
                        meta.LastTimestamp = r.IsDBNull(7) ? 0 : r.GetInt64(7);
                        meta.LastValue = r.IsDBNull(8) ? 0 : r.GetDouble(8);
                    }
                }
            }

            await using (NpgsqlCommand cmd = new NpgsqlCommand(TimeSeriesQueries.ReadLabels, connection, transaction))
            {
                cmd.Parameters.AddWithValue("id", extentId);
                await using (NpgsqlDataReader r = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await r.ReadAsync(token).ConfigureAwait(false)) meta.Labels.Add(new TimeSeriesLabel(r.GetString(0), r.GetString(1)));
                }
            }

            await using (NpgsqlCommand cmd = new NpgsqlCommand(TimeSeriesQueries.ReadRules, connection, transaction))
            {
                cmd.Parameters.AddWithValue("id", extentId);
                await using (NpgsqlDataReader r = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await r.ReadAsync(token).ConfigureAwait(false))
                    {
                        TimeSeriesAggregationEnum agg;
                        if (!TimeSeriesAggregator.TryParse(r.GetString(1), out agg)) continue;
                        CompactionRule rule = new CompactionRule(PostgresqlKeys.Read(r, 0), agg, r.GetInt64(2), r.GetInt64(3));
                        if (!r.IsDBNull(4)) rule.ReadState((byte[])r.GetValue(4));
                        meta.Rules.Add(rule);
                    }
                }
            }

            await using (NpgsqlCommand cmd = new NpgsqlCommand(TimeSeriesQueries.ReadSourceKey, connection, transaction))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.Add(PostgresqlKeys.Param("key", key));
                AddLive(cmd, now);
                object? source = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                if (source is byte[] s) meta.SourceKey = RedisKeyCodec.Decode(s);
            }
            return meta;
        }

        /// <summary>
        /// Write a series' metadata row and, when asked, its labels; its rules (with their state) are always
        /// rewritten. The source key is derived, not written.
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="transaction">Transaction.</param>
        /// <param name="extentId">Extent id.</param>
        /// <param name="containerId">Container id.</param>
        /// <param name="meta">Metadata.</param>
        /// <param name="labels">Rewrite the labels.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task WriteMetaAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, string containerId, TimeSeriesMeta meta, bool labels, CancellationToken token = default)
        {
            if (meta == null) throw new ArgumentNullException(nameof(meta));
            await using (NpgsqlCommand cmd = new NpgsqlCommand(TimeSeriesQueries.UpsertMeta, connection, transaction))
            {
                cmd.Parameters.AddWithValue("id", extentId);
                cmd.Parameters.AddWithValue("ret", meta.RetentionMs);
                cmd.Parameters.AddWithValue("chunk", (int)Math.Min(meta.ChunkSizeBytes, Int32.MaxValue));
                cmd.Parameters.Add(new NpgsqlParameter("dup", NpgsqlDbType.Varchar) { Value = meta.DuplicatePolicy.HasValue ? TimeSeriesDuplicateResolver.Name(meta.DuplicatePolicy.Value).ToUpperInvariant() : DBNull.Value });
                cmd.Parameters.AddWithValue("itime", meta.IgnoreMaxTimeDiff);
                cmd.Parameters.AddWithValue("ival", meta.IgnoreMaxValDiff);
                cmd.Parameters.AddWithValue("enc", meta.Uncompressed ? "UNCOMPRESSED" : "COMPRESSED");
                cmd.Parameters.AddWithValue("total", meta.TotalSamples);
                cmd.Parameters.Add(new NpgsqlParameter("last", NpgsqlDbType.Bigint) { Value = meta.TotalSamples > 0 ? meta.LastTimestamp : DBNull.Value });
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }

            if (labels)
            {
                string[] names = new string[meta.Labels.Count];
                string[] values = new string[meta.Labels.Count];
                for (int i = 0; i < names.Length; i++)
                {
                    names[i] = meta.Labels[i].Name;
                    values[i] = meta.Labels[i].Value ?? String.Empty;
                }
                await using (NpgsqlCommand cmd = new NpgsqlCommand(TimeSeriesQueries.ReplaceLabels, connection, transaction))
                {
                    cmd.Parameters.AddWithValue("id", extentId);
                    cmd.Parameters.AddWithValue("cid", containerId);
                    cmd.Parameters.Add(new NpgsqlParameter("names", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = names });
                    cmd.Parameters.Add(new NpgsqlParameter("values", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = values });
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }

            int n = meta.Rules.Count;
            byte[][] dests = new byte[n][];
            string[] aggs = new string[n];
            long[] buckets = new long[n];
            long[] aligns = new long[n];
            byte[][] states = new byte[n][];
            for (int i = 0; i < n; i++)
            {
                CompactionRule rule = meta.Rules[i];
                dests[i] = RedisKeyCodec.Encode(rule.DestinationKey);
                aggs[i] = TimeSeriesAggregator.LowerName(rule.Aggregation);
                buckets[i] = rule.BucketDurationMs;
                aligns[i] = rule.AlignmentMs;
                states[i] = rule.WriteState();
            }
            await using (NpgsqlCommand cmd = new NpgsqlCommand(TimeSeriesQueries.ReplaceRules, connection, transaction))
            {
                cmd.Parameters.AddWithValue("id", extentId);
                cmd.Parameters.Add(new NpgsqlParameter("dests", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = dests });
                cmd.Parameters.Add(new NpgsqlParameter("aggs", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = aggs });
                cmd.Parameters.Add(new NpgsqlParameter("buckets", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = buckets });
                cmd.Parameters.Add(new NpgsqlParameter("aligns", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = aligns });
                cmd.Parameters.Add(new NpgsqlParameter("states", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = states });
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Insert samples (oldest first), replacing any at the same timestamp.
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="transaction">Transaction.</param>
        /// <param name="extentId">Extent id.</param>
        /// <param name="samples">Samples.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task InsertSamplesAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, IReadOnlyList<TimeSeriesSample> samples, CancellationToken token = default)
        {
            if (samples == null || samples.Count == 0) return;
            const int batch = 10000;
            for (int start = 0; start < samples.Count; start += batch)
            {
                int count = Math.Min(batch, samples.Count - start);
                long[] ts = new long[count];
                double[] vals = new double[count];
                for (int i = 0; i < count; i++)
                {
                    ts[i] = samples[start + i].Timestamp;
                    vals[i] = samples[start + i].Value;
                }
                await using (NpgsqlCommand cmd = new NpgsqlCommand(TimeSeriesQueries.InsertSamples, connection, transaction))
                {
                    cmd.Parameters.AddWithValue("id", extentId);
                    cmd.Parameters.Add(new NpgsqlParameter("ts", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = ts });
                    cmd.Parameters.Add(new NpgsqlParameter("vals", NpgsqlDbType.Array | NpgsqlDbType.Double) { Value = vals });
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// Every sample of a series, oldest first.
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="transaction">Transaction.</param>
        /// <param name="extentId">Extent id.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Samples.</returns>
        public static async Task<List<TimeSeriesSample>> ReadAllSamplesAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, CancellationToken token = default)
        {
            List<TimeSeriesSample> samples = new List<TimeSeriesSample>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(TimeSeriesQueries.ReadAllSamples, connection, transaction))
            {
                cmd.Parameters.AddWithValue("id", extentId);
                await using (NpgsqlDataReader r = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await r.ReadAsync(token).ConfigureAwait(false)) samples.Add(new TimeSeriesSample(r.GetInt64(0), r.GetDouble(1)));
                }
            }
            return samples;
        }

        /// <summary>
        /// A series as an envelope (every sample, oldest first).
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="transaction">Transaction.</param>
        /// <param name="extentId">Extent id.</param>
        /// <param name="containerId">Container id.</param>
        /// <param name="key">Key.</param>
        /// <param name="now">Clock.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Envelope.</returns>
        public static async Task<TimeSeriesEnvelope> ReadEnvelopeAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, string containerId, string key, DateTime now, CancellationToken token = default)
        {
            TimeSeriesMeta meta = await ReadMetaAsync(connection, transaction, extentId, containerId, key, now, token).ConfigureAwait(false);
            List<TimeSeriesSample> samples = await ReadAllSamplesAsync(connection, transaction, extentId, token).ConfigureAwait(false);
            return TimeSeriesEnvelopeCodec.FromSeries(meta, samples);
        }

        /// <summary>
        /// Write a series from an envelope into a new extent: samples, metadata, labels, and rules. Unless
        /// <paramref name="keepFeeds"/>, rules elsewhere in the container that name the key as their destination
        /// are dropped first and the envelope's source key is ignored: the write replaces the key as a delete and a
        /// create would, so nothing feeds the new series (as Redis unlinks a replaced series). A snapshot restore keeps
        /// them.
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="transaction">Transaction.</param>
        /// <param name="extentId">Extent id.</param>
        /// <param name="containerId">Container id.</param>
        /// <param name="key">Key.</param>
        /// <param name="envelope">Envelope.</param>
        /// <param name="keepFeeds">Keep rules of other series that feed the key, and the envelope's source key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Sample count and accounted bytes.</returns>
        public static async Task<MemberCountResult> InsertEnvelopeAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, string containerId, string key, TimeSeriesEnvelope envelope, bool keepFeeds, CancellationToken token = default)
        {
            if (envelope == null) throw new ArgumentNullException(nameof(envelope));
            TimeSeriesMeta meta = TimeSeriesEnvelopeCodec.RestoreMeta(envelope);
            if (!keepFeeds)
            {
                meta.SourceKey = null;
                await DropRulesToAsync(connection, transaction, containerId, key, token).ConfigureAwait(false);
            }
            await InsertSamplesAsync(connection, transaction, extentId, envelope.Samples, token).ConfigureAwait(false);
            await WriteMetaAsync(connection, transaction, extentId, containerId, meta, true, token).ConfigureAwait(false);
            return new MemberCountResult(meta.TotalSamples, AccountedBytes(meta));
        }

        /// <summary>
        /// Drop the container's rules that name <paramref name="key"/> as their destination.
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="transaction">Transaction.</param>
        /// <param name="containerId">Container id.</param>
        /// <param name="key">Destination key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task DropRulesToAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string containerId, string key, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(TimeSeriesQueries.DropRulesTo, connection, transaction))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.Add(PostgresqlKeys.Param("key", key));
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// After a series moved from <paramref name="oldKey"/> to <paramref name="newKey"/>: rules naming the new
        /// key (a replaced destination) are dropped, rules naming the old key follow it (same container), and the
        /// labels carry the new container id.
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="transaction">Transaction.</param>
        /// <param name="extentId">Extent id of the moved series.</param>
        /// <param name="fromContainerId">Container it left.</param>
        /// <param name="toContainerId">Container it is in now.</param>
        /// <param name="oldKey">Old key.</param>
        /// <param name="newKey">New key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task MovedAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, string fromContainerId, string toContainerId, string oldKey, string newKey, CancellationToken token = default)
        {
            await DropRulesToAsync(connection, transaction, toContainerId, newKey, token).ConfigureAwait(false);
            if (String.Equals(fromContainerId, toContainerId, StringComparison.Ordinal))
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand(TimeSeriesQueries.RenameRuleDestination, connection, transaction))
                {
                    cmd.Parameters.AddWithValue("cid", toContainerId);
                    cmd.Parameters.Add(PostgresqlKeys.Param("old", oldKey));
                    cmd.Parameters.Add(PostgresqlKeys.Param("new", newKey));
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }
            else
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand(TimeSeriesQueries.MoveLabels, connection, transaction))
                {
                    cmd.Parameters.AddWithValue("id", extentId);
                    cmd.Parameters.AddWithValue("cid", toContainerId);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// Copy a series for <c>COPY</c> (samples, metadata, labels; no rules, as in Redis).
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="transaction">Transaction.</param>
        /// <param name="sourceId">Source extent id.</param>
        /// <param name="destinationId">Destination extent id.</param>
        /// <param name="containerId">Destination container id.</param>
        /// <param name="destinationKey">Destination key.</param>
        /// <param name="now">Clock.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Sample count and accounted bytes of the copy.</returns>
        public static async Task<MemberCountResult> CopyAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sourceId, string destinationId, string containerId, string destinationKey, DateTime now, CancellationToken token = default)
        {
            await DropRulesToAsync(connection, transaction, containerId, destinationKey, token).ConfigureAwait(false);
            await using (NpgsqlCommand cmd = new NpgsqlCommand(TimeSeriesQueries.CopySeries, connection, transaction))
            {
                cmd.Parameters.AddWithValue("src", sourceId);
                cmd.Parameters.AddWithValue("dst", destinationId);
                cmd.Parameters.AddWithValue("cid", containerId);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
            TimeSeriesMeta meta = await ReadMetaAsync(connection, transaction, destinationId, containerId, destinationKey, now, token).ConfigureAwait(false);
            meta.SourceKey = null;
            return new MemberCountResult(meta.TotalSamples, AccountedBytes(meta));
        }

        /// <summary>
        /// Keys linked by compaction rules to <paramref name="keys"/>, to a fixed point, including the keys given.
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="containerId">Container id.</param>
        /// <param name="keys">Keys.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Keys, the given ones first.</returns>
        public static async Task<List<string>> LinkedKeysAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string containerId, IReadOnlyList<string> keys, CancellationToken token = default)
        {
            List<string> all = new List<string>();
            foreach (string k in keys)
            {
                if (!all.Contains(k)) all.Add(k);
            }
            List<string> frontier = new List<string>(all);
            for (int round = 0; round < 8 && frontier.Count > 0 && all.Count < 4096; round++)
            {
                List<string> next = new List<string>();
                await using (NpgsqlCommand cmd = new NpgsqlCommand(TimeSeriesQueries.LinkedKeys, connection, transaction))
                {
                    cmd.Parameters.AddWithValue("cid", containerId);
                    cmd.Parameters.Add(PostgresqlKeys.Array("keys", frontier));
                    await using (NpgsqlDataReader r = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await r.ReadAsync(token).ConfigureAwait(false))
                        {
                            string k = PostgresqlKeys.Read(r, 0);
                            if (!all.Contains(k))
                            {
                                all.Add(k);
                                next.Add(k);
                            }
                        }
                    }
                }
                frontier = next;
            }
            return all;
        }

        /// <summary>
        /// Keys of the container's live labeled series matching every filter (all labeled series when
        /// <paramref name="filters"/> is null), in ordinal key order.
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="transaction">Transaction.</param>
        /// <param name="containerId">Container id.</param>
        /// <param name="filters">Filters (validated, with at least one matcher), or null.</param>
        /// <param name="now">Clock.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Keys.</returns>
        public static async Task<List<string>> QueryIndexAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string containerId, IReadOnlyList<LabelFilter>? filters, DateTime now, CancellationToken token = default)
        {
            LabelFilter? matcher = null;
            if (filters != null)
            {
                foreach (LabelFilter f in filters)
                {
                    if (f.IsMatcher)
                    {
                        matcher = f;
                        break;
                    }
                }
                if (matcher == null) return new List<string>();
            }

            SortedDictionary<string, List<TimeSeriesLabel>> series = new SortedDictionary<string, List<TimeSeriesLabel>>(RedisKeyComparer.Instance);
            await using (NpgsqlCommand cmd = new NpgsqlCommand(matcher == null ? TimeSeriesQueries.AllLabels : TimeSeriesQueries.LabelsMatching, connection, transaction))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                AddLive(cmd, now);
                if (matcher != null)
                {
                    string[] values = new string[matcher.Values.Count];
                    for (int i = 0; i < values.Length; i++) values[i] = matcher.Values[i];
                    cmd.Parameters.AddWithValue("name", matcher.Name);
                    cmd.Parameters.Add(new NpgsqlParameter("values", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = values });
                }
                await using (NpgsqlDataReader r = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await r.ReadAsync(token).ConfigureAwait(false))
                    {
                        string key = PostgresqlKeys.Read(r, 0);
                        List<TimeSeriesLabel>? labels;
                        if (!series.TryGetValue(key, out labels))
                        {
                            labels = new List<TimeSeriesLabel>();
                            series[key] = labels;
                        }
                        labels.Add(new TimeSeriesLabel(r.GetString(1), r.GetString(2)));
                    }
                }
            }

            List<string> result = new List<string>(series.Count);
            foreach (KeyValuePair<string, List<TimeSeriesLabel>> pair in series)
            {
                if (filters == null || LabelFilter.MatchesAll(filters, pair.Value)) result.Add(pair.Key);
            }
            return result;
        }

        /// <summary>
        /// Series whose retention would trim samples (sweeper candidates).
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="limit">Maximum candidates.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Extent id, container id, and key of each candidate (as extents).</returns>
        public static async Task<List<PepperX.Core.Models.Extent>> RetentionCandidatesAsync(NpgsqlConnection connection, int limit, CancellationToken token = default)
        {
            List<PepperX.Core.Models.Extent> results = new List<PepperX.Core.Models.Extent>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(TimeSeriesQueries.RetentionCandidates, connection))
            {
                cmd.Parameters.AddWithValue("limit", limit);
                await using (NpgsqlDataReader r = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await r.ReadAsync(token).ConfigureAwait(false))
                    {
                        results.Add(new PepperX.Core.Models.Extent { Id = r.GetString(0), ContainerId = r.GetString(1), Key = PostgresqlKeys.Read(r, 2), ValueType = ValueTypeEnum.TimeSeries });
                    }
                }
            }
            return results;
        }

        /// <summary>
        /// Trim one series to its retention for the sweeper (the caller holds the key lock): delete the samples
        /// outside it and work out the change in accounted bytes.
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="transaction">Transaction.</param>
        /// <param name="candidate">The series (id, container id, key).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Samples removed and the change in accounted bytes (negative), or null when nothing was removed.</returns>
        public static async Task<MemberCountResult?> SweepRetentionAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, PepperX.Core.Models.Extent candidate, CancellationToken token = default)
        {
            if (candidate == null) throw new ArgumentNullException(nameof(candidate));
            long removed = await TrimToRetentionAsync(connection, transaction, candidate.Id, token).ConfigureAwait(false);
            if (removed <= 0) return null;
            TimeSeriesMeta meta = await ReadMetaAsync(connection, transaction, candidate.Id, candidate.ContainerId, candidate.Key, DateTime.UtcNow, token).ConfigureAwait(false);
            long before = 0;
            await using (NpgsqlCommand cmd = new NpgsqlCommand(TimeSeriesQueries.MemberBytes, connection, transaction))
            {
                cmd.Parameters.AddWithValue("id", candidate.Id);
                object? v = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                if (v is long b) before = b;
            }
            return new MemberCountResult(removed, AccountedBytes(meta) - before);
        }

        /// <summary>
        /// Trim one series to its retention (the caller holds the key lock). Returns the samples removed.
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="transaction">Transaction.</param>
        /// <param name="extentId">Extent id.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Samples removed, or -1 when the extent is no longer a live series.</returns>
        public static async Task<long> TrimToRetentionAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string extentId, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(TimeSeriesQueries.IsLiveSeries, connection, transaction))
            {
                cmd.Parameters.AddWithValue("id", extentId);
                cmd.Parameters.AddWithValue("vt", ValueTypeCode);
                if (await cmd.ExecuteScalarAsync(token).ConfigureAwait(false) == null) return -1;
            }
            await using (NpgsqlCommand cmd = new NpgsqlCommand(TimeSeriesQueries.TrimToRetention, connection, transaction))
            {
                cmd.Parameters.AddWithValue("id", extentId);
                object? n = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return n is long c ? c : 0;
            }
        }

        /// <summary>
        /// Accounted bytes of a Durable series (<see cref="TimeSeriesAccounting"/>), with the chunk count estimated as
        /// the samples' uncompressed size over <c>CHUNK_SIZE</c> (at least one chunk).
        /// </summary>
        /// <param name="meta">Metadata.</param>
        /// <returns>Bytes.</returns>
        public static long AccountedBytes(TimeSeriesMeta meta)
        {
            if (meta == null) throw new ArgumentNullException(nameof(meta));
            long chunkSize = Math.Max(1, meta.ChunkSizeBytes);
            long chunks = Math.Max(1, (meta.TotalSamples * TimeSeriesAccounting.BytesPerSample + chunkSize - 1) / chunkSize);
            return TimeSeriesAccounting.Bytes(meta, meta.TotalSamples, chunks);
        }

        #endregion

        #region Private-Methods

        private static void AddLive(NpgsqlCommand cmd, DateTime now)
        {
            cmd.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = DateTime.SpecifyKind(now, DateTimeKind.Utc) });
            cmd.Parameters.AddWithValue("vt", ValueTypeCode);
        }

        #endregion
    }
}
