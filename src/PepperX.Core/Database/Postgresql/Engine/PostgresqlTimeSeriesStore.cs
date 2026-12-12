namespace PepperX.Core.Database.Postgresql.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Database.Postgresql.Implementations;
    using PepperX.Core.Database.Postgresql.Queries;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.TimeSeries;
    using PepperX.Core.Models;

    /// <summary>
    /// The samples of one Durable series: rows of <c>ts_samples</c>, read and written in the command's
    /// transaction. Retention trimming removes the rows past the retention once per chunk's worth of samples (Memory
    /// drops whole chunks); <c>TS.INFO</c> reports the chunks the samples would occupy in memory
    /// (<see cref="GetChunksAsync"/>).
    /// </summary>
    internal sealed class PostgresqlTimeSeriesStore : ITimeSeriesSampleStore
    {
        #region Private-Members

        private readonly PostgresqlEngineSession _Session;
        private readonly DataTypeContainer _Container;
        private readonly Extent _Extent;
        private readonly string _ExtentId;

        #endregion

        #region Constructors-and-Factories

        internal PostgresqlTimeSeriesStore(PostgresqlEngineSession session, DataTypeContainer container, Extent extent)
        {
            _Session = session ?? throw new ArgumentNullException(nameof(session));
            _Container = container ?? throw new ArgumentNullException(nameof(container));
            _Extent = extent ?? throw new ArgumentNullException(nameof(extent));
            _ExtentId = extent.Id;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<long> AppendAsync(TimeSeriesMeta meta, TimeSeriesSample sample, CancellationToken token = default)
        {
            if (meta == null) throw new ArgumentNullException(nameof(meta));
            long trimmed = 0;
            // Memory and Redis drop whole chunks past the retention when a new chunk starts; rows past the retention
            // stay visible to TS.DEL and reappear when the retention is raised. Durable keeps that behavior at chunk
            // granularity: it trims once per chunk's worth of uncompressed samples (and the sweeper trims series no
            // longer written).
            long perChunk = Math.Max(1, meta.ChunkSizeBytes / TimeSeriesAccounting.BytesPerSample);
            if (meta.RetentionMs > 0 && meta.TotalSamples > 0 && sample.Timestamp > meta.RetentionMs && meta.TotalSamples % perChunk == 0)
            {
                await PrepareAsync(token).ConfigureAwait(false);
                await using (NpgsqlCommand cmd = _Session.Command(TimeSeriesQueries.TrimBefore))
                {
                    cmd.Parameters.AddWithValue("id", _ExtentId);
                    cmd.Parameters.AddWithValue("min", sample.Timestamp - meta.RetentionMs);
                    trimmed = await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }
            await PrepareAsync(token).ConfigureAwait(false);
            await using (NpgsqlCommand cmd = _Session.Command(TimeSeriesQueries.InsertSample))
            {
                cmd.Parameters.AddWithValue("id", _ExtentId);
                cmd.Parameters.AddWithValue("ts", sample.Timestamp);
                cmd.Parameters.AddWithValue("v", sample.Value);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
            return trimmed;
        }

        /// <inheritdoc />
        public async Task<TimeSeriesUpsertResult> UpsertAsync(TimeSeriesMeta meta, TimeSeriesSample sample, TimeSeriesDuplicatePolicyEnum policy, CancellationToken token = default)
        {
            TimeSeriesUpsertResult result = new TimeSeriesUpsertResult();
            object? existing;
            await using (NpgsqlCommand cmd = _Session.Command(TimeSeriesQueries.SampleAt))
            {
                cmd.Parameters.AddWithValue("id", _ExtentId);
                cmd.Parameters.AddWithValue("ts", sample.Timestamp);
                existing = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
            }

            if (existing is double old)
            {
                double resolved;
                if (!TimeSeriesDuplicateResolver.TryResolve(policy, old, sample.Value, out resolved))
                {
                    result.Rejected = true;
                    return result;
                }
                await PrepareAsync(token).ConfigureAwait(false);
                await using (NpgsqlCommand cmd = _Session.Command(TimeSeriesQueries.UpdateSample))
                {
                    cmd.Parameters.AddWithValue("id", _ExtentId);
                    cmd.Parameters.AddWithValue("ts", sample.Timestamp);
                    cmd.Parameters.AddWithValue("v", resolved);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
                result.Value = resolved;
                return result;
            }

            await PrepareAsync(token).ConfigureAwait(false);
            await using (NpgsqlCommand cmd = _Session.Command(TimeSeriesQueries.InsertSample))
            {
                cmd.Parameters.AddWithValue("id", _ExtentId);
                cmd.Parameters.AddWithValue("ts", sample.Timestamp);
                cmd.Parameters.AddWithValue("v", sample.Value);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
            result.Added = true;
            result.Value = sample.Value;
            return result;
        }

        /// <inheritdoc />
        public async Task<long> DeleteRangeAsync(TimeSeriesMeta meta, long from, long to, CancellationToken token = default)
        {
            if (from > to) return 0;
            await PrepareAsync(token).ConfigureAwait(false);
            await using (NpgsqlCommand cmd = _Session.Command(TimeSeriesQueries.DeleteRange))
            {
                cmd.Parameters.AddWithValue("id", _ExtentId);
                cmd.Parameters.AddWithValue("from", from);
                cmd.Parameters.AddWithValue("to", to);
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<TimeSeriesSample>> RangeAsync(long from, long to, bool reverse, int limit, CancellationToken token = default)
        {
            List<TimeSeriesSample> list = new List<TimeSeriesSample>();
            if (from > to) return list;
            await using (NpgsqlCommand cmd = _Session.Command(reverse ? TimeSeriesQueries.RangeDescending : TimeSeriesQueries.RangeAscending))
            {
                cmd.Parameters.AddWithValue("id", _ExtentId);
                cmd.Parameters.AddWithValue("from", from);
                cmd.Parameters.AddWithValue("to", to);
                cmd.Parameters.Add(new NpgsqlParameter("limit", NpgsqlDbType.Bigint) { Value = limit > 0 ? (object)(long)limit : DBNull.Value });
                await using (NpgsqlDataReader r = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await r.ReadAsync(token).ConfigureAwait(false)) list.Add(new TimeSeriesSample(r.GetInt64(0), r.GetDouble(1)));
                }
            }
            return list;
        }

        /// <inheritdoc />
        public async Task<long> CountAsync(long from, long to, CancellationToken token = default)
        {
            if (from > to) return 0;
            await using (NpgsqlCommand cmd = _Session.Command(TimeSeriesQueries.CountRange))
            {
                cmd.Parameters.AddWithValue("id", _ExtentId);
                cmd.Parameters.AddWithValue("from", from);
                cmd.Parameters.AddWithValue("to", to);
                object? n = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return n is long c ? c : 0;
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<TimeSeriesChunkInfo>> GetChunksAsync(TimeSeriesMeta meta, CancellationToken token = default)
        {
            List<TimeSeriesSample> all = await PostgresqlTimeSeriesMethods.ReadAllSamplesAsync(_Session.Connection, _Session.Transaction, _ExtentId, token).ConfigureAwait(false);
            TimeSeriesMemoryStore simulated = TimeSeriesMemoryStore.FromSamples(meta, all);
            return await simulated.GetChunksAsync(meta, token).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        /// <summary>
        /// Keep the series' prior content as a noncurrent version before its first sample change of the command
        /// (D10); a no-op once the series is prepared or when the container is unversioned.
        /// </summary>
        private Task PrepareAsync(CancellationToken token)
        {
            return _Session.PrepareChangeAsync(_Container, _Extent, token);
        }

        #endregion
    }
}
