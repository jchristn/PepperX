namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Database.Postgresql.Queries;
    using PepperX.Core.DataTypes.Probabilistic;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.Enums;

    /// <summary>
    /// Row access for probabilistic sketches in Durable mode (D29): the header in <c>sketch_meta</c> and the image
    /// in <c>sketch_pages</c>. A loaded sketch tracks the pages its mutations dirty, and
    /// <see cref="WriteChangedAsync"/> rewrites only those pages (and drops pages past a shrunken image), so a write
    /// to a large filter touches one or a few rows. Used by the engine, the snapshot reader, and rehydration.
    /// </summary>
    internal static class PostgresqlSketchMethods
    {
        #region Internal-Methods

        /// <summary>
        /// Load a sketch with page tracking enabled, or null when the value has no header row.
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent id.</param>
        /// <param name="kind">The value's type.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Sketch or null.</returns>
        internal static async Task<ProbabilisticSketch?> LoadAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, ValueTypeEnum kind, CancellationToken token)
        {
            (string Parameters, string Counters, int PageSize)? header = await ReadHeaderAsync(connection, transaction, extentId, token).ConfigureAwait(false);
            if (header == null) return null;
            (string parameters, string counters, int pageSize) = header.Value;

            long held = CommandBudget.Held;
            Dictionary<long, byte[]> pages = new Dictionary<long, byte[]>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SketchQueries.ReadPages, connection, transaction))
            {
                cmd.Parameters.AddWithValue("id", extentId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) pages[reader.GetInt32(0)] = reader.GetHeldBytes(1);
                }
            }

            CommandBudget.ReleaseTo(held);
            ProbabilisticSketch sketch = SketchStorage.Load(kind, parameters, counters, SketchImageSource.FromPages(pages, pageSize), pageSize, ProbabilisticSettings.Default);
            sketch.Pages.Enabled = true;
            return sketch;
        }

        /// <summary>
        /// Load a Bloom filter's header and only the pages that checking or adding some items touches, with page tracking
        /// enabled. The whole filter is loaded when adding the items could extend it. Null when the value has no header row.
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent id.</param>
        /// <param name="items">Items; empty when only the header is needed.</param>
        /// <param name="adding">Whether the items may be added.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Filter or null.</returns>
        internal static async Task<ProbabilisticSketch?> LoadBloomAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, IReadOnlyList<byte[]> items, bool adding, CancellationToken token)
        {
            (string Parameters, string Counters, int PageSize)? header = await ReadHeaderAsync(connection, transaction, extentId, token).ConfigureAwait(false);
            if (header == null) return null;
            Dictionary<long, byte[]> pages = new Dictionary<long, byte[]>();
            ScalingBloomFilter filter = SketchStorage.LoadPartialBloom(header.Value.Parameters, header.Value.Counters, pages, header.Value.PageSize, ProbabilisticSettings.Default);
            HashSet<long>? needed = filter.PagesFor(items, adding);
            if (needed == null) return await LoadAsync(connection, transaction, extentId, ValueTypeEnum.BloomFilter, token).ConfigureAwait(false);
            if (needed.Count > 0)
            {
                // A page with no row is all zero, and a stored page may be shorter than the page size.
                int[] numbers = new int[needed.Count];
                int i = 0;
                foreach (long n in needed)
                {
                    numbers[i++] = checked((int)n);
                    CommandBudget.Hold(header.Value.PageSize);
                    pages[n] = new byte[header.Value.PageSize];
                }
                await using (NpgsqlCommand cmd = new NpgsqlCommand(SketchQueries.ReadSomePages, connection, transaction))
                {
                    cmd.Parameters.AddWithValue("id", extentId);
                    cmd.Parameters.Add(new NpgsqlParameter("nums", NpgsqlDbType.Array | NpgsqlDbType.Integer) { Value = numbers });
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            byte[] stored = (byte[])reader.GetValue(1);
                            stored.AsSpan(0, Math.Min(stored.Length, header.Value.PageSize)).CopyTo(pages[reader.GetInt32(0)]);
                        }
                    }
                }
            }
            filter.Pages.Enabled = true;
            return filter;
        }

        /// <summary>
        /// Write a whole sketch (a new or replaced value): every page, the header, and no stale pages.
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent id.</param>
        /// <param name="sketch">Sketch.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Pages written.</returns>
        internal static async Task<long> WriteAllAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, ProbabilisticSketch sketch, CancellationToken token)
        {
            long count = sketch.PageCount;
            List<long> all = new List<long>();
            for (long p = 0; p < count; p++) all.Add(p);
            await DeletePagesFromAsync(connection, transaction, extentId, 0, token).ConfigureAwait(false);
            await UpsertPagesAsync(connection, transaction, extentId, sketch, all, token).ConfigureAwait(false);
            await UpsertMetaAsync(connection, transaction, extentId, sketch, token).ConfigureAwait(false);
            sketch.Pages.Clear();
            return all.Count;
        }

        /// <summary>
        /// Write what changed in a loaded sketch: its dirty pages, the header, and the removal of pages past the end
        /// of the image.
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent id.</param>
        /// <param name="sketch">Sketch loaded by <see cref="LoadAsync"/>.</param>
        /// <param name="previousLength">The image length before the change.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Pages written.</returns>
        internal static async Task<long> WriteChangedAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, ProbabilisticSketch sketch, long previousLength, CancellationToken token)
        {
            long count = sketch.PageCount;
            List<long> dirty = new List<long>();
            foreach (long p in sketch.Pages.GetDirtyPages())
            {
                if (p < count) dirty.Add(p);
            }

            long previousPages = (previousLength + sketch.Pages.PageSizeBytes - 1) / sketch.Pages.PageSizeBytes;
            if (previousPages > count) await DeletePagesFromAsync(connection, transaction, extentId, count, token).ConfigureAwait(false);
            if (dirty.Count > 0) await UpsertPagesAsync(connection, transaction, extentId, sketch, dirty, token).ConfigureAwait(false);
            await UpsertMetaAsync(connection, transaction, extentId, sketch, token).ConfigureAwait(false);
            sketch.Pages.Clear();
            return dirty.Count;
        }

        /// <summary>
        /// Copy a sketch's rows to another extent.
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="sourceId">Source extent id.</param>
        /// <param name="destinationId">Destination extent id.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal static async Task CopyAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sourceId, string destinationId, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SketchQueries.Copy, connection, transaction))
            {
                cmd.Parameters.AddWithValue("src", sourceId);
                cmd.Parameters.AddWithValue("dst", destinationId);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        #endregion

        #region Private-Methods

        private static async Task<(string Parameters, string Counters, int PageSize)?> ReadHeaderAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SketchQueries.ReadMeta, connection, transaction))
            {
                cmd.Parameters.AddWithValue("id", extentId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) return null;
                    return (reader.GetString(1), reader.GetString(2), reader.GetInt32(3));
                }
            }
        }

        private static async Task UpsertMetaAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, ProbabilisticSketch sketch, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SketchQueries.UpsertMeta, connection, transaction))
            {
                cmd.Parameters.AddWithValue("id", extentId);
                cmd.Parameters.Add(new NpgsqlParameter("kind", NpgsqlDbType.Smallint) { Value = (short)sketch.ValueType });
                cmd.Parameters.Add(new NpgsqlParameter("p", NpgsqlDbType.Text) { Value = sketch.GetParametersJson() });
                cmd.Parameters.Add(new NpgsqlParameter("c", NpgsqlDbType.Text) { Value = sketch.GetCountersJson() });
                cmd.Parameters.Add(new NpgsqlParameter("ps", NpgsqlDbType.Integer) { Value = sketch.Pages.PageSizeBytes });
                cmd.Parameters.Add(new NpgsqlParameter("tb", NpgsqlDbType.Bigint) { Value = sketch.ImageLength });
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        private static async Task UpsertPagesAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, ProbabilisticSketch sketch, List<long> pageNumbers, CancellationToken token)
        {
            // Batches bound the size of one statement (a page is up to 1 MiB).
            int batch = Math.Max(16, 4 * 1024 * 1024 / sketch.Pages.PageSizeBytes);
            for (int start = 0; start < pageNumbers.Count; start += batch)
            {
                int n = Math.Min(batch, pageNumbers.Count - start);
                int[] numbers = new int[n];
                byte[][] pages = new byte[n][];
                for (int i = 0; i < n; i++)
                {
                    long p = pageNumbers[start + i];
                    numbers[i] = checked((int)p);
                    pages[i] = sketch.GetPage(p);
                }

                await using (NpgsqlCommand cmd = new NpgsqlCommand(SketchQueries.UpsertPages, connection, transaction))
                {
                    cmd.Parameters.AddWithValue("id", extentId);
                    cmd.Parameters.Add(new NpgsqlParameter("nums", NpgsqlDbType.Array | NpgsqlDbType.Integer) { Value = numbers });
                    cmd.Parameters.Add(new NpgsqlParameter("pages", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = pages });
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }
        }

        private static async Task DeletePagesFromAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, long from, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SketchQueries.DeletePagesFrom, connection, transaction))
            {
                cmd.Parameters.AddWithValue("id", extentId);
                cmd.Parameters.Add(new NpgsqlParameter("from", NpgsqlDbType.Integer) { Value = checked((int)from) });
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        #endregion
    }
}
