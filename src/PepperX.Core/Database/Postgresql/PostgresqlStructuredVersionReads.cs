namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database.Postgresql.Implementations;
    using PepperX.Core.Database.Postgresql.Queries;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// Version reads and restores of structured values in the Durable engine (S3_VERSIONING_PLAN.md D10, V25): find a
    /// key's version by ID among its current row, noncurrent rows, and delete markers, and copy a version's member rows
    /// into a new row inside the engine's transaction. A noncurrent structured version is an <c>extents</c> row in state
    /// <c>Noncurrent</c> with its own extent id and its own member rows (V23), so it reads and copies exactly as a
    /// current value does.
    /// </summary>
    internal static class PostgresqlStructuredVersionReads
    {
        #region Private-Members

        private const string _FindVersion =
            " FROM extents WHERE container_id = @cid AND object_key = @key AND version_id = @vid AND state IN ('Active', 'Noncurrent', 'DeleteMarker') " +
            "ORDER BY version_seq DESC LIMIT 1;";

        // A set's members still live at the command clock, with their expiries, and the count and bytes copied (the
        // version may hold members whose expiry passed after it became noncurrent).
        private const string _CopyLiveSetCounted =
            "WITH ins AS (INSERT INTO set_members (extent_id, member, expires_utc) SELECT @dst, member, expires_utc FROM set_members WHERE extent_id = @src " +
            "AND (expires_utc IS NULL OR expires_utc > @now) RETURNING octet_length(member) AS b) SELECT count(*), COALESCE(sum(b), 0) FROM ins;";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The row of a key's version with the given ID: the current row (state <c>Active</c>, which may have expired;
        /// the caller checks), a noncurrent row, or a delete marker; null when the key has no version with that ID.
        /// The caller holds the key's lock.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="tx">Transaction.</param>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Key.</param>
        /// <param name="versionId">Version ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The row (without labels and tags), or null.</returns>
        internal static async Task<Extent?> FindVersionAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string containerId, string key, string versionId, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT " + PostgresqlExtentMethods.Columns + _FindVersion, connection, tx))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.Add(PostgresqlKeys.Param("key", key));
                cmd.Parameters.AddWithValue("vid", versionId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) return null;
                    return Converters.ReadExtent(reader);
                }
            }
        }

        /// <summary>
        /// Whether a version's member rows can be copied with SQL alone (<see cref="CopyMembersAsync"/>). Time series
        /// (whose compaction rules are rewritten for the restored key) and vector sets are copied through their
        /// envelope instead.
        /// </summary>
        /// <param name="type">Value type.</param>
        /// <returns>True when the type has a row copy.</returns>
        internal static bool HasRowCopy(ValueTypeEnum type)
        {
            switch (type)
            {
                case ValueTypeEnum.Hash:
                case ValueTypeEnum.List:
                case ValueTypeEnum.Set:
                case ValueTypeEnum.SortedSet:
                case ValueTypeEnum.Stream:
                case ValueTypeEnum.Json:
                case ValueTypeEnum.BloomFilter:
                case ValueTypeEnum.CuckooFilter:
                case ValueTypeEnum.CountMinSketch:
                case ValueTypeEnum.TopK:
                case ValueTypeEnum.TDigest:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Copy a version's member rows (and a stream's groups, consumers, and pending entries, or a sketch's header
        /// and pages) into a new row of the same type, inside the caller's transaction. Hash fields and set members
        /// already expired at <paramref name="now"/> are left out. Labels and tags are not copied (the caller created
        /// the row with them).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="tx">Transaction.</param>
        /// <param name="source">The version's row.</param>
        /// <param name="targetId">The new row's extent id.</param>
        /// <param name="now">Command clock.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Members and member bytes copied.</returns>
        /// <exception cref="ArgumentException">The type has no row copy (<see cref="HasRowCopy"/>).</exception>
        internal static async Task<MemberCountResult> CopyMembersAsync(NpgsqlConnection connection, NpgsqlTransaction tx, Extent source, string targetId, DateTime now, CancellationToken token)
        {
            string sql;
            bool counted = false;
            switch (source.ValueType)
            {
                case ValueTypeEnum.Hash: sql = EngineQueries.CopyHashCounted; counted = true; break;
                case ValueTypeEnum.List: sql = EngineQueries.CopyList; break;
                case ValueTypeEnum.Set: sql = _CopyLiveSetCounted; counted = true; break;
                case ValueTypeEnum.SortedSet: sql = EngineQueries.CopySortedSet; break;
                case ValueTypeEnum.Stream: sql = EngineQueries.CopyStream; break;
                case ValueTypeEnum.Json: sql = JsonQueries.Copy; break;
                case ValueTypeEnum.BloomFilter:
                case ValueTypeEnum.CuckooFilter:
                case ValueTypeEnum.CountMinSketch:
                case ValueTypeEnum.TopK:
                case ValueTypeEnum.TDigest: sql = SketchQueries.Copy; break;
                default: throw new ArgumentException("A " + source.ValueType + " has no row copy.", nameof(source));
            }

            long count = source.MemberCount;
            long bytes = source.MemberBytes;
            await using (NpgsqlCommand cmd = new NpgsqlCommand(sql, connection, tx))
            {
                cmd.Parameters.AddWithValue("src", source.Id);
                cmd.Parameters.AddWithValue("dst", targetId);
                if (counted) cmd.Parameters.AddWithValue("now", now);
                if (counted)
                {
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        if (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            count = reader.GetInt64(0);
                            bytes = Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture);
                        }
                    }
                }
                else
                {
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }

            return new MemberCountResult(count, bytes);
        }

        #endregion
    }
}
