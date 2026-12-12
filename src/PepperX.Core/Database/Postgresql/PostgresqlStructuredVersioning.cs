namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database.Postgresql.Implementations;
    using PepperX.Core.Database.Postgresql.Queries;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;

    /// <summary>
    /// Structured value history in the Durable engine (S3_VERSIONING_PLAN.md D10, V23): the noncurrent copy of a
    /// current structured value, taken server-side inside the command's transaction before the command's first
    /// change. The copy is an <c>extents</c> row in state <c>Noncurrent</c> with its own extent id, the current row's
    /// version ID, <c>version_seq</c>, change counter, and counters, and a copy of every member row, its labels and
    /// tags. A copy is read like any structured value, by its extent
    /// (<see cref="Implementations.PostgresqlStructuredValueMethods"/>' <c>ReadValueAsync</c>). Its metadata object,
    /// when it has one, is the header of the file at its <c>storage_location</c>, shared with the snapshot the current
    /// row had when the copy was taken (<c>file_extent_id</c>, M7).
    /// </summary>
    internal static class PostgresqlStructuredVersioning
    {
        /// <summary>
        /// Copy an active structured row and its member rows, labels, and tags to a new <c>Noncurrent</c> row. The
        /// command's pending member deltas on the row (lazy member expiry earlier in the command) are applied to the
        /// copy's counters, so they describe the member rows copied. Counters of the container are the caller's.
        /// </summary>
        /// <param name="session">The command's session (holds the key's lock).</param>
        /// <param name="container">Container.</param>
        /// <param name="extent">The current row (a structured value).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The copy.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <exception cref="InvalidOperationException">The row is a string, or is not active.</exception>
        internal static async Task<Extent> CopyToNoncurrentAsync(PostgresqlEngineSession session, DataTypeContainer container, Extent extent, CancellationToken token)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            if (container == null) throw new ArgumentNullException(nameof(container));
            if (extent == null) throw new ArgumentNullException(nameof(extent));
            if (extent.ValueType == ValueTypeEnum.String) throw new InvalidOperationException("A string has no structured copy.");

            await using (NpgsqlCommand cmd = session.Command(StructuredVersionQueries.LockCurrent))
            {
                cmd.Parameters.AddWithValue("src", extent.Id);
                object? locked = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                if (locked == null || locked == DBNull.Value) throw new InvalidOperationException("Extent " + extent.Id + " is not an active value.");
            }

            string copyId = IdGenerator.GenerateExtentId();
            Extent? copy = null;
            await using (NpgsqlCommand cmd = session.Command(StructuredVersionQueries.CopyRowReturning))
            {
                cmd.Parameters.AddWithValue("src", extent.Id);
                cmd.Parameters.AddWithValue("dst", copyId);
                cmd.Parameters.AddWithValue("dc", session.PendingCountDelta(extent));
                cmd.Parameters.AddWithValue("db", session.PendingBytesDelta(extent));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(token).ConfigureAwait(false)) copy = Converters.ReadExtent(reader);
                }
            }
            if (copy == null) throw new InvalidOperationException("Extent " + extent.Id + " could not be copied.");

            string members = MemberCopySql(extent.ValueType);
            await using (NpgsqlCommand cmd = session.Command(members + " " + EngineQueries.CopyLabelsAndTags))
            {
                cmd.Parameters.AddWithValue("src", extent.Id);
                cmd.Parameters.AddWithValue("dst", copyId);
                cmd.Parameters.AddWithValue("cid", container.Id);
                cmd.Parameters.AddWithValue("dcid", container.Id);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }

            return copy;
        }

        /// <summary>
        /// The statements copying a value's member rows from <c>@src</c> to <c>@dst</c>, by type.
        /// </summary>
        /// <param name="type">Value type.</param>
        /// <returns>SQL (one or more statements).</returns>
        /// <exception cref="InvalidOperationException">The type has no member rows to copy.</exception>
        internal static string MemberCopySql(ValueTypeEnum type)
        {
            switch (type)
            {
                case ValueTypeEnum.Hash: return StructuredVersionQueries.CopyHash;
                case ValueTypeEnum.List: return EngineQueries.CopyList;
                case ValueTypeEnum.Set: return EngineQueries.CopySet;
                case ValueTypeEnum.SortedSet: return EngineQueries.CopySortedSet;
                case ValueTypeEnum.Stream: return EngineQueries.CopyStream;
                case ValueTypeEnum.Json: return JsonQueries.Copy;
                case ValueTypeEnum.TimeSeries: return TimeSeriesQueries.CopySeriesWithRules;
                case ValueTypeEnum.VectorSet: return VectorSetQueries.Copy;
                case ValueTypeEnum.BloomFilter:
                case ValueTypeEnum.CuckooFilter:
                case ValueTypeEnum.CountMinSketch:
                case ValueTypeEnum.TopK:
                case ValueTypeEnum.TDigest:
                    return SketchQueries.Copy;
                default:
                    throw new InvalidOperationException("No member copy for value type " + type + ".");
            }
        }
    }
}
