namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Analytics;
    using PepperX.Core.Database.Postgresql.Queries;
    using PepperX.Core.Enums;

    /// <summary>
    /// Durable analytics store (M25-04): rollups (with cube rows), samples, and slow requests in PostgreSQL, shared by
    /// every node of the cluster. A node's rows of a bucket are replaced as a whole on each write, inside one
    /// transaction, so a reader sees either the previous or the new rows of a bucket.
    /// </summary>
    public sealed class PostgresqlAnalyticsStore : IAnalyticsStore
    {
        #region Public-Members

        /// <summary>
        /// No bound: Durable mode keeps rows until retention removes them.
        /// </summary>
        public long? MaxBytes
        {
            get
            {
                return null;
            }
        }

        #endregion

        #region Private-Members

        private const int OperationLength = 160;
        private const int ValueLength = 160;
        private const int NameLength = 160;
        private readonly NpgsqlDataSource _DataSource;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate over the metadata driver's data source.
        /// </summary>
        /// <param name="dataSource">Data source.</param>
        public PostgresqlAnalyticsStore(NpgsqlDataSource dataSource)
        {
            _DataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task WriteBucketsAsync(IReadOnlyList<AnalyticsStoredBucket> buckets, int topKeysPerContainer, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(buckets);
            if (buckets.Count == 0) return;
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                foreach (AnalyticsStoredBucket bucket in buckets)
                {
                    await WriteBucketAsync(connection, tx, bucket, Math.Max(1, topKeysPerContainer), token).ConfigureAwait(false);
                }
                await tx.CommitAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task WriteSamplesAsync(IReadOnlyList<AnalyticsSampleRow> samples, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(samples);
            if (samples.Count == 0) return;
            int n = samples.Count;
            short[] t = new short[n];
            DateTime[] b = new DateTime[n];
            string[] node = new string[n];
            short[] m = new short[n];
            string[] d = new string[n];
            long[] last = new long[n];
            long[] min = new long[n];
            long[] max = new long[n];
            long[] sum = new long[n];
            int[] count = new int[n];
            for (int i = 0; i < n; i++)
            {
                AnalyticsSampleRow row = samples[i];
                t[i] = (short)row.Tier;
                b[i] = DateTime.SpecifyKind(row.BucketUtc, DateTimeKind.Utc);
                node[i] = row.ScopeNodeId;
                m[i] = (short)row.Metric;
                d[i] = Truncate(row.Dimension, ValueLength);
                last[i] = row.Last;
                min[i] = row.Min;
                max[i] = row.Max;
                sum[i] = row.Sum;
                count[i] = row.SampleCount;
            }
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(AnalyticsQueries.UpsertSamples))
            {
                cmd.Parameters.AddWithValue("t", t);
                cmd.Parameters.AddWithValue("b", NpgsqlDbType.Array | NpgsqlDbType.TimestampTz, b);
                cmd.Parameters.AddWithValue("n", node);
                cmd.Parameters.AddWithValue("m", m);
                cmd.Parameters.AddWithValue("d", d);
                cmd.Parameters.AddWithValue("l", last);
                cmd.Parameters.AddWithValue("mi", min);
                cmd.Parameters.AddWithValue("ma", max);
                cmd.Parameters.AddWithValue("su", sum);
                cmd.Parameters.AddWithValue("sc", count);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task WriteSlowRequestsAsync(IReadOnlyList<AnalyticsSlowRequest> requests, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(requests);
            if (requests.Count == 0) return;
            int n = requests.Count;
            string[] id = new string[n];
            string[] node = new string[n];
            DateTime[] created = new DateTime[n];
            short[] protocol = new short[n];
            string[] operation = new string[n];
            string?[] containerId = new string?[n];
            string?[] containerName = new string?[n];
            byte[]?[] key = new byte[]?[n];
            short[] statusClass = new short[n];
            int[] statusCode = new int[n];
            long[] ttfb = new long[n];
            long[] total = new long[n];
            long[] bytesIn = new long[n];
            long[] bytesOut = new long[n];
            string?[] client = new string?[n];
            for (int i = 0; i < n; i++)
            {
                AnalyticsSlowRequest r = requests[i];
                id[i] = r.Id;
                node[i] = r.NodeId;
                created[i] = DateTime.SpecifyKind(r.CreatedUtc, DateTimeKind.Utc);
                protocol[i] = (short)r.Protocol;
                operation[i] = Truncate(r.Operation, OperationLength);
                containerId[i] = r.ContainerId;
                containerName[i] = r.ContainerName != null ? Truncate(r.ContainerName, NameLength) : null;
                key[i] = r.ObjectKey;
                statusClass[i] = (short)r.StatusClass;
                statusCode[i] = r.StatusCode;
                ttfb[i] = r.TtfbUs;
                total[i] = r.TotalUs;
                bytesIn[i] = r.BytesIn;
                bytesOut[i] = r.BytesOut;
                client[i] = r.Client != null ? Truncate(r.Client, NameLength) : null;
            }
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(AnalyticsQueries.InsertSlowRequests))
            {
                cmd.Parameters.AddWithValue("i", id);
                cmd.Parameters.AddWithValue("n", node);
                cmd.Parameters.AddWithValue("cu", NpgsqlDbType.Array | NpgsqlDbType.TimestampTz, created);
                cmd.Parameters.AddWithValue("p", protocol);
                cmd.Parameters.AddWithValue("o", operation);
                cmd.Parameters.AddWithValue("ci", NpgsqlDbType.Array | NpgsqlDbType.Varchar, containerId);
                cmd.Parameters.AddWithValue("cn", NpgsqlDbType.Array | NpgsqlDbType.Varchar, containerName);
                cmd.Parameters.AddWithValue("k", NpgsqlDbType.Array | NpgsqlDbType.Bytea, key);
                cmd.Parameters.AddWithValue("sc", statusClass);
                cmd.Parameters.AddWithValue("st", statusCode);
                cmd.Parameters.AddWithValue("tf", ttfb);
                cmd.Parameters.AddWithValue("tt", total);
                cmd.Parameters.AddWithValue("bi", bytesIn);
                cmd.Parameters.AddWithValue("bo", bytesOut);
                cmd.Parameters.AddWithValue("cl", NpgsqlDbType.Array | NpgsqlDbType.Varchar, client);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<List<AnalyticsStoredBucket>> ReadBucketsAsync(AnalyticsBucketQuery query, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(query);
            Dictionary<string, AnalyticsStoredBucket> buckets = new Dictionary<string, AnalyticsStoredBucket>(StringComparer.Ordinal);
            DateTime from = Clamp(query.FromUtc);
            DateTime to = Clamp(query.ToUtc);
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            {
                if (query.Series)
                {
                    await using (NpgsqlCommand cmd = WindowCommand(connection, AnalyticsQueries.SelectSeries, query.Tier, from, to, query.NodeId))
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            AnalyticsMinuteRollup rows = Bucket(buckets, query.Tier, reader.GetDateTime(0), reader.GetString(1));
                            AnalyticsSeriesRollup s = rows.GetOrAddSeries((AnalyticsProtocolEnum)reader.GetInt16(2), reader.GetString(3), (AnalyticsStatusClassEnum)reader.GetInt16(4));
                            s.RequestCount += reader.GetInt64(5);
                            s.BytesIn += reader.GetInt64(6);
                            s.BytesOut += reader.GetInt64(7);
                            s.Ttfb.Merge(AnalyticsHistogramCodec.DecodeHistogram(reader.GetFieldValue<byte[]>(8)));
                            s.Total.Merge(AnalyticsHistogramCodec.DecodeHistogram(reader.GetFieldValue<byte[]>(9)));
                            s.RequestSize.Merge(AnalyticsHistogramCodec.DecodeSizeHistogram(reader.GetFieldValue<byte[]>(10)));
                            s.ResponseSize.Merge(AnalyticsHistogramCodec.DecodeSizeHistogram(reader.GetFieldValue<byte[]>(11)));
                        }
                    }
                }
                if (query.Containers)
                {
                    await using (NpgsqlCommand cmd = WithContainerIds(WindowCommand(connection, AnalyticsQueries.SelectContainers, query.Tier, from, to, query.NodeId), query.ContainerIds))
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            AnalyticsMinuteRollup rows = Bucket(buckets, query.Tier, reader.GetDateTime(0), reader.GetString(1));
                            AnalyticsContainerRollup c = rows.GetOrAddContainer(reader.GetString(2), (AnalyticsProtocolEnum)reader.GetInt16(3));
                            c.RequestCount += reader.GetInt64(4);
                            c.ErrorCount += reader.GetInt64(5);
                            c.ServerErrorCount += reader.GetInt64(6);
                            c.BytesIn += reader.GetInt64(7);
                            c.BytesOut += reader.GetInt64(8);
                            c.Total.Merge(AnalyticsHistogramCodec.DecodeHistogram(reader.GetFieldValue<byte[]>(9)));
                        }
                    }
                }
                if (query.Dimensions)
                {
                    await using (NpgsqlCommand cmd = WindowCommand(connection, AnalyticsQueries.SelectDimensions, query.Tier, from, to, query.NodeId))
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            AnalyticsMinuteRollup rows = Bucket(buckets, query.Tier, reader.GetDateTime(0), reader.GetString(1));
                            AnalyticsDimensionRollup d = rows.GetOrAddDimension((AnalyticsDimensionKindEnum)reader.GetInt16(2), (AnalyticsProtocolEnum)reader.GetInt16(3), reader.GetString(4));
                            d.Count += reader.GetInt64(5);
                        }
                    }
                }
                if (query.TopKeys)
                {
                    Dictionary<string, List<TopKeyRow>> groups = new Dictionary<string, List<TopKeyRow>>(StringComparer.Ordinal);
                    await using (NpgsqlCommand cmd = WithContainerIds(WindowCommand(connection, AnalyticsQueries.SelectTopKeys, query.Tier, from, to, query.NodeId), query.ContainerIds))
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            DateTime bucket = reader.GetDateTime(0);
                            string node = reader.GetString(1);
                            string container = reader.GetString(2);
                            Bucket(buckets, query.Tier, bucket, node);
                            string groupKey = BucketKey(bucket, node) + "\u001f" + container;
                            List<TopKeyRow>? list;
                            if (!groups.TryGetValue(groupKey, out list))
                            {
                                list = new List<TopKeyRow>();
                                groups[groupKey] = list;
                            }
                            list.Add(new TopKeyRow(BucketKey(bucket, node), container, reader.GetFieldValue<byte[]>(3), reader.GetInt64(4), reader.GetInt64(5), reader.GetBoolean(6)));
                        }
                    }
                    foreach (List<TopKeyRow> list in groups.Values)
                    {
                        AnalyticsMinuteRollup rows = buckets[list[0].BucketKey].Rows;
                        // A complete container kept every key and was never full: leave room so a merge charges no
                        // unseen-key minimum.
                        int capacity = list[0].Complete ? list.Count + 1 : list.Count;
                        SpaceSavingSketch sketch = rows.GetOrAddTopKeys(list[0].ContainerId, capacity);
                        foreach (TopKeyRow row in list)
                        {
                            if (row.Estimate > 0) sketch.Restore(row.Key, row.Estimate, Math.Max(0, row.Error));
                        }
                    }
                }
            }
            List<AnalyticsStoredBucket> result = new List<AnalyticsStoredBucket>(buckets.Values);
            result.Sort((a, b) => a.BucketUtc != b.BucketUtc ? a.BucketUtc.CompareTo(b.BucketUtc) : String.CompareOrdinal(a.NodeId, b.NodeId));
            return result;
        }

        /// <inheritdoc />
        public Task<List<AnalyticsSampleRow>> ReadSamplesAsync(int tier, DateTime fromUtc, DateTime toUtc, IReadOnlyCollection<AnalyticsGaugeEnum>? metrics, CancellationToken token)
        {
            return ReadSamplesAsync(tier, fromUtc, toUtc, metrics, null, token);
        }

        /// <inheritdoc />
        public async Task<List<AnalyticsSampleRow>> ReadSamplesAsync(int tier, DateTime fromUtc, DateTime toUtc, IReadOnlyCollection<AnalyticsGaugeEnum>? metrics, IReadOnlyCollection<string>? containerIds, CancellationToken token)
        {
            List<AnalyticsSampleRow> result = new List<AnalyticsSampleRow>();
            short[]? wanted = null;
            if (metrics != null)
            {
                wanted = new short[metrics.Count];
                int i = 0;
                foreach (AnalyticsGaugeEnum m in metrics) wanted[i++] = (short)m;
            }
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(AnalyticsQueries.SelectSamples))
            {
                cmd.Parameters.AddWithValue("tier", (short)tier);
                cmd.Parameters.AddWithValue("from", NpgsqlDbType.TimestampTz, Clamp(fromUtc));
                cmd.Parameters.AddWithValue("to", NpgsqlDbType.TimestampTz, Clamp(toUtc));
                cmd.Parameters.AddWithValue("metrics", NpgsqlDbType.Array | NpgsqlDbType.Smallint, (object?)wanted ?? DBNull.Value);
                short[] containerMetrics = new short[AnalyticsContainerGauges.All.Count];
                for (int i = 0; i < containerMetrics.Length; i++) containerMetrics[i] = (short)AnalyticsContainerGauges.All[i];
                cmd.Parameters.AddWithValue("cmetrics", NpgsqlDbType.Array | NpgsqlDbType.Smallint, containerMetrics);
                WithContainerIds(cmd, containerIds);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        result.Add(new AnalyticsSampleRow
                        {
                            Tier = tier,
                            BucketUtc = DateTime.SpecifyKind(reader.GetDateTime(0), DateTimeKind.Utc),
                            ScopeNodeId = reader.GetString(1),
                            Metric = (AnalyticsGaugeEnum)reader.GetInt16(2),
                            Dimension = reader.GetString(3),
                            Last = reader.GetInt64(4),
                            Min = reader.GetInt64(5),
                            Max = reader.GetInt64(6),
                            Sum = reader.GetInt64(7),
                            SampleCount = reader.GetInt32(8)
                        });
                    }
                }
            }
            return result;
        }

        /// <inheritdoc />
        public Task<List<AnalyticsSlowRequest>> ReadSlowRequestsAsync(DateTime fromUtc, DateTime toUtc, int limit, CancellationToken token)
        {
            return ReadSlowRequestsAsync(fromUtc, toUtc, limit, null, token);
        }

        /// <inheritdoc />
        public async Task<List<AnalyticsSlowRequest>> ReadSlowRequestsAsync(DateTime fromUtc, DateTime toUtc, int limit, IReadOnlyCollection<string>? containerIds, CancellationToken token)
        {
            List<AnalyticsSlowRequest> result = new List<AnalyticsSlowRequest>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(AnalyticsQueries.SelectSlowRequests))
            {
                WithContainerIds(cmd, containerIds);
                cmd.Parameters.AddWithValue("from", NpgsqlDbType.TimestampTz, Clamp(fromUtc));
                cmd.Parameters.AddWithValue("to", NpgsqlDbType.TimestampTz, Clamp(toUtc));
                cmd.Parameters.AddWithValue("limit", Math.Max(1, limit));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        result.Add(new AnalyticsSlowRequest
                        {
                            Id = reader.GetString(0),
                            NodeId = reader.GetString(1),
                            CreatedUtc = DateTime.SpecifyKind(reader.GetDateTime(2), DateTimeKind.Utc),
                            Protocol = (AnalyticsProtocolEnum)reader.GetInt16(3),
                            Operation = reader.GetString(4),
                            ContainerId = reader.IsDBNull(5) ? null : reader.GetString(5),
                            ContainerName = reader.IsDBNull(6) ? null : reader.GetString(6),
                            ObjectKey = reader.IsDBNull(7) ? null : reader.GetFieldValue<byte[]>(7),
                            StatusClass = (AnalyticsStatusClassEnum)reader.GetInt16(8),
                            StatusCode = reader.GetInt32(9),
                            TtfbUs = reader.GetInt64(10),
                            TotalUs = reader.GetInt64(11),
                            BytesIn = reader.GetInt64(12),
                            BytesOut = reader.GetInt64(13),
                            Client = reader.IsDBNull(14) ? null : reader.GetString(14)
                        });
                    }
                }
            }
            return result;
        }

        /// <inheritdoc />
        public async Task<Dictionary<string, DateTime>> ReadLastFlushAsync(CancellationToken token)
        {
            Dictionary<string, DateTime> result = new Dictionary<string, DateTime>(StringComparer.Ordinal);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(AnalyticsQueries.SelectFlushes))
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false))
                {
                    result[reader.GetString(0)] = DateTime.SpecifyKind(reader.GetDateTime(1), DateTimeKind.Utc);
                }
            }
            return result;
        }

        /// <inheritdoc />
        public async Task<Dictionary<int, DateTime>> ReadOldestBucketsAsync(CancellationToken token)
        {
            Dictionary<int, DateTime> result = new Dictionary<int, DateTime>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(AnalyticsQueries.SelectOldest))
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false))
                {
                    if (reader.IsDBNull(1)) continue;
                    result[reader.GetInt16(0)] = DateTime.SpecifyKind(reader.GetDateTime(1), DateTimeKind.Utc);
                }
            }
            return result;
        }

        /// <inheritdoc />
        public async Task<long> PruneAsync(IReadOnlyDictionary<int, DateTime> tierCutoffs, DateTime slowRequestCutoff, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(tierCutoffs);
            long deleted = 0;
            foreach (KeyValuePair<int, DateTime> cutoff in tierCutoffs)
            {
                await using (NpgsqlCommand cmd = _DataSource.CreateCommand(AnalyticsQueries.PruneTier))
                {
                    cmd.Parameters.AddWithValue("tier", (short)cutoff.Key);
                    cmd.Parameters.AddWithValue("cutoff", NpgsqlDbType.TimestampTz, Clamp(cutoff.Value));
                    object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                    if (value != null && value != DBNull.Value) deleted += Convert.ToInt64(value);
                }
            }
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(AnalyticsQueries.PruneSlowRequests))
            {
                cmd.Parameters.AddWithValue("cutoff", NpgsqlDbType.TimestampTz, Clamp(slowRequestCutoff));
                deleted += await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
            return deleted;
        }

        /// <inheritdoc />
        public async Task<long> ResetAsync(CancellationToken token)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(AnalyticsQueries.Reset))
            {
                object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return value == null || value == DBNull.Value ? 0 : Convert.ToInt64(value);
            }
        }

        /// <inheritdoc />
        public async Task<long> SizeBytesAsync(CancellationToken token)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(AnalyticsQueries.SizeBytes))
            {
                object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return value == null || value == DBNull.Value ? 0 : Convert.ToInt64(value);
            }
        }

        #endregion

        #region Private-Methods

        private static async Task WriteBucketAsync(NpgsqlConnection connection, NpgsqlTransaction tx, AnalyticsStoredBucket bucket, int topKeysPerContainer, CancellationToken token)
        {
            DateTime at = DateTime.SpecifyKind(bucket.BucketUtc, DateTimeKind.Utc);
            foreach (string delete in new string[] { AnalyticsQueries.DeleteSeriesBucket, AnalyticsQueries.DeleteContainersBucket, AnalyticsQueries.DeleteDimensionsBucket, AnalyticsQueries.DeleteTopKeysBucket })
            {
                await using (NpgsqlCommand cmd = BucketCommand(connection, tx, delete, bucket.Tier, at, bucket.NodeId))
                {
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }

            AnalyticsMinuteRollup rows = bucket.Rows;
            List<AnalyticsSeriesRollup> series = new List<AnalyticsSeriesRollup>(rows.Series);
            List<AnalyticsSeriesRollup> cube = rows.BuildCubeRows();
            bool hasAll = false;
            foreach (AnalyticsSeriesRollup row in cube) hasAll |= row.Protocol == AnalyticsProtocolEnum.All;
            // The all-protocol cube row is written for every flushed minute, empty or not: the newest one is the
            // node's last flush (Nodes[].LastFlushUtc).
            if (!hasAll && bucket.Tier == 1) cube.Add(new AnalyticsSeriesRollup(AnalyticsProtocolEnum.All, String.Empty, AnalyticsStatusClassEnum.Success));
            series.AddRange(cube);
            if (series.Count > 0)
            {
                int n = series.Count;
                short[] p = new short[n];
                string[] o = new string[n];
                short[] s = new short[n];
                long[] c = new long[n];
                long[] bi = new long[n];
                long[] bo = new long[n];
                long[] ts = new long[n];
                long[] su = new long[n];
                long[] mx = new long[n];
                byte[][] th = new byte[n][];
                byte[][] tt = new byte[n][];
                byte[][] rq = new byte[n][];
                byte[][] rs = new byte[n][];
                int i = 0;
                foreach (AnalyticsSeriesRollup row in series)
                {
                    p[i] = (short)row.Protocol;
                    o[i] = Truncate(row.Operation, OperationLength);
                    s[i] = (short)row.StatusClass;
                    c[i] = row.RequestCount;
                    bi[i] = row.BytesIn;
                    bo[i] = row.BytesOut;
                    ts[i] = row.TtfbSumUs;
                    su[i] = row.TotalSumUs;
                    mx[i] = row.TotalMaxUs;
                    th[i] = AnalyticsHistogramCodec.Encode(row.Ttfb);
                    tt[i] = AnalyticsHistogramCodec.Encode(row.Total);
                    rq[i] = AnalyticsHistogramCodec.Encode(row.RequestSize);
                    rs[i] = AnalyticsHistogramCodec.Encode(row.ResponseSize);
                    i++;
                }
                await using (NpgsqlCommand cmd = BucketCommand(connection, tx, AnalyticsQueries.InsertSeries, bucket.Tier, at, bucket.NodeId))
                {
                    cmd.Parameters.AddWithValue("p", p);
                    cmd.Parameters.AddWithValue("o", NpgsqlDbType.Array | NpgsqlDbType.Varchar, o);
                    cmd.Parameters.AddWithValue("s", s);
                    cmd.Parameters.AddWithValue("c", c);
                    cmd.Parameters.AddWithValue("bi", bi);
                    cmd.Parameters.AddWithValue("bo", bo);
                    cmd.Parameters.AddWithValue("ts", ts);
                    cmd.Parameters.AddWithValue("su", su);
                    cmd.Parameters.AddWithValue("mx", mx);
                    cmd.Parameters.AddWithValue("th", NpgsqlDbType.Array | NpgsqlDbType.Bytea, th);
                    cmd.Parameters.AddWithValue("tt", NpgsqlDbType.Array | NpgsqlDbType.Bytea, tt);
                    cmd.Parameters.AddWithValue("rq", NpgsqlDbType.Array | NpgsqlDbType.Bytea, rq);
                    cmd.Parameters.AddWithValue("rs", NpgsqlDbType.Array | NpgsqlDbType.Bytea, rs);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }

            if (rows.Containers.Count > 0)
            {
                int n = rows.Containers.Count;
                string[] ci = new string[n];
                short[] p = new short[n];
                long[] c = new long[n];
                long[] e = new long[n];
                long[] se = new long[n];
                long[] bi = new long[n];
                long[] bo = new long[n];
                long[] su = new long[n];
                byte[][] tt = new byte[n][];
                int i = 0;
                foreach (AnalyticsContainerRollup row in rows.Containers)
                {
                    ci[i] = row.ContainerId;
                    p[i] = (short)row.Protocol;
                    c[i] = row.RequestCount;
                    e[i] = row.ErrorCount;
                    se[i] = row.ServerErrorCount;
                    bi[i] = row.BytesIn;
                    bo[i] = row.BytesOut;
                    su[i] = row.Total.Sum;
                    tt[i] = AnalyticsHistogramCodec.Encode(row.Total);
                    i++;
                }
                await using (NpgsqlCommand cmd = BucketCommand(connection, tx, AnalyticsQueries.InsertContainers, bucket.Tier, at, bucket.NodeId))
                {
                    cmd.Parameters.AddWithValue("ci", NpgsqlDbType.Array | NpgsqlDbType.Varchar, ci);
                    cmd.Parameters.AddWithValue("p", p);
                    cmd.Parameters.AddWithValue("c", c);
                    cmd.Parameters.AddWithValue("e", e);
                    cmd.Parameters.AddWithValue("se", se);
                    cmd.Parameters.AddWithValue("bi", bi);
                    cmd.Parameters.AddWithValue("bo", bo);
                    cmd.Parameters.AddWithValue("su", su);
                    cmd.Parameters.AddWithValue("tt", NpgsqlDbType.Array | NpgsqlDbType.Bytea, tt);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }

            if (rows.Dimensions.Count > 0)
            {
                int n = rows.Dimensions.Count;
                short[] k = new short[n];
                short[] p = new short[n];
                string[] v = new string[n];
                long[] c = new long[n];
                int i = 0;
                foreach (AnalyticsDimensionRollup row in rows.Dimensions)
                {
                    k[i] = (short)row.Kind;
                    p[i] = (short)row.Protocol;
                    v[i] = Truncate(row.Value, ValueLength);
                    c[i] = row.Count;
                    i++;
                }
                await using (NpgsqlCommand cmd = BucketCommand(connection, tx, AnalyticsQueries.InsertDimensions, bucket.Tier, at, bucket.NodeId))
                {
                    cmd.Parameters.AddWithValue("k", k);
                    cmd.Parameters.AddWithValue("p", p);
                    cmd.Parameters.AddWithValue("v", NpgsqlDbType.Array | NpgsqlDbType.Varchar, v);
                    cmd.Parameters.AddWithValue("c", c);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }

            if (rows.TopKeys.Count > 0)
            {
                List<string> ci = new List<string>();
                List<byte[]> keys = new List<byte[]>();
                List<long> c = new List<long>();
                List<long> e = new List<long>();
                List<bool> f = new List<bool>();
                foreach (KeyValuePair<string, SpaceSavingSketch> pair in rows.TopKeys)
                {
                    List<SpaceSavingEntry> top = pair.Value.GetTop(topKeysPerContainer);
                    bool complete = pair.Value.Count < pair.Value.Capacity && top.Count == pair.Value.Count;
                    foreach (SpaceSavingEntry entry in top)
                    {
                        ci.Add(pair.Key);
                        keys.Add(entry.Key);
                        c.Add(entry.EstimatedCount);
                        e.Add(entry.ErrorBound);
                        f.Add(complete);
                    }
                }
                if (ci.Count > 0)
                {
                    await using (NpgsqlCommand cmd = BucketCommand(connection, tx, AnalyticsQueries.InsertTopKeys, bucket.Tier, at, bucket.NodeId))
                    {
                        cmd.Parameters.AddWithValue("ci", NpgsqlDbType.Array | NpgsqlDbType.Varchar, ci.ToArray());
                        cmd.Parameters.AddWithValue("k", NpgsqlDbType.Array | NpgsqlDbType.Bytea, keys.ToArray());
                        cmd.Parameters.AddWithValue("c", c.ToArray());
                        cmd.Parameters.AddWithValue("e", e.ToArray());
                        cmd.Parameters.AddWithValue("f", f.ToArray());
                        await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    }
                }
            }
        }

        private static NpgsqlCommand BucketCommand(NpgsqlConnection connection, NpgsqlTransaction tx, string sql, int tier, DateTime bucket, string node)
        {
            NpgsqlCommand cmd = new NpgsqlCommand(sql, connection, tx);
            cmd.Parameters.AddWithValue("tier", (short)tier);
            cmd.Parameters.AddWithValue("bucket", NpgsqlDbType.TimestampTz, bucket);
            cmd.Parameters.AddWithValue("node", node);
            return cmd;
        }

        private static NpgsqlCommand WindowCommand(NpgsqlConnection connection, string sql, int tier, DateTime from, DateTime to, string? node)
        {
            NpgsqlCommand cmd = new NpgsqlCommand(sql, connection);
            cmd.Parameters.AddWithValue("tier", (short)tier);
            cmd.Parameters.AddWithValue("from", NpgsqlDbType.TimestampTz, from);
            cmd.Parameters.AddWithValue("to", NpgsqlDbType.TimestampTz, to);
            cmd.Parameters.AddWithValue("node", NpgsqlDbType.Varchar, (object?)node ?? DBNull.Value);
            return cmd;
        }

        private static NpgsqlCommand WithContainerIds(NpgsqlCommand cmd, IReadOnlyCollection<string>? containerIds)
        {
            object value = containerIds != null ? new List<string>(containerIds).ToArray() : DBNull.Value;
            cmd.Parameters.AddWithValue("cids", NpgsqlDbType.Array | NpgsqlDbType.Varchar, value);
            return cmd;
        }

        private static AnalyticsMinuteRollup Bucket(Dictionary<string, AnalyticsStoredBucket> buckets, int tier, DateTime bucketUtc, string node)
        {
            DateTime at = DateTime.SpecifyKind(bucketUtc, DateTimeKind.Utc);
            string key = BucketKey(at, node);
            AnalyticsStoredBucket? existing;
            if (!buckets.TryGetValue(key, out existing))
            {
                existing = new AnalyticsStoredBucket(tier, at, node, new AnalyticsMinuteRollup(at));
                buckets[key] = existing;
            }
            return existing.Rows;
        }

        private static string BucketKey(DateTime bucketUtc, string node)
        {
            return bucketUtc.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\u001f" + node;
        }

        private static DateTime Clamp(DateTime value)
        {
            // timestamptz covers 4713 BC to 294276 AD; DateTime.MinValue and MaxValue are inside, but must be UTC.
            return DateTime.SpecifyKind(value, DateTimeKind.Utc);
        }

        private static string Truncate(string value, int length)
        {
            return value.Length <= length ? value : value.Substring(0, length);
        }

        #endregion

        #region Private-Classes

        private sealed class TopKeyRow
        {
            public readonly string BucketKey;
            public readonly string ContainerId;
            public readonly byte[] Key;
            public readonly long Estimate;
            public readonly long Error;
            public readonly bool Complete;

            public TopKeyRow(string bucketKey, string containerId, byte[] key, long estimate, long error, bool complete)
            {
                BucketKey = bucketKey;
                ContainerId = containerId;
                Key = key;
                Estimate = estimate;
                Error = error;
                Complete = complete;
            }
        }

        #endregion
    }
}
