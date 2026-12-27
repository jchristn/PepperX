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
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;

    /// <summary>
    /// Snapshots as trees of folders and files (archive/FILE_PROTOCOLS_PLAN.md FP25).
    /// </summary>
    public sealed partial class PostgresqlSnapshotMethods
    {
        #region Private-Members

        private const int _FolderBatch = 5000;
        private const int _MaxTreeBatch = 1000;

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<List<BackupObjectRecord>> ReadCurrentFromAsync(string snapshotId, string? prefix, string? fromKey, int limit, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(snapshotId)) throw new ArgumentNullException(nameof(snapshotId));
            byte[] low = String.IsNullOrEmpty(prefix) ? Array.Empty<byte>() : PostgresqlKeys.PrefixLow(prefix);
            byte[]? high = low.Length == 0 ? null : PostgresqlKeys.PrefixHigh(low);
            if (fromKey != null)
            {
                byte[] from = RedisKeyCodec.Encode(fromKey);
                if (from.AsSpan().SequenceCompareTo(low) > 0) low = from;
            }
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(SnapshotTreeQueries.CurrentFrom))
            {
                cmd.Parameters.AddWithValue("sid", snapshotId);
                cmd.Parameters.Add(PostgresqlKeys.Bytes("lo", low));
                cmd.Parameters.Add(PostgresqlKeys.Bytes("hi", high));
                cmd.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, _MaxTreeBatch));
                return await ReadRecordsAsync(cmd, token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<List<BackupObjectRecord>> ReadCurrentByHashAsync(string snapshotId, byte[] low, byte[] high, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(snapshotId)) throw new ArgumentNullException(nameof(snapshotId));
            ArgumentNullException.ThrowIfNull(low);
            ArgumentNullException.ThrowIfNull(high);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(SnapshotTreeQueries.CurrentByHash))
            {
                cmd.Parameters.AddWithValue("sid", snapshotId);
                cmd.Parameters.Add(PostgresqlKeys.Bytes("lo", low));
                cmd.Parameters.Add(PostgresqlKeys.Bytes("hi", high));
                return await ReadRecordsAsync(cmd, token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<List<SnapshotFolder>> ReadFoldersAsync(string containerId, long objectId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            List<SnapshotFolder> result = new List<SnapshotFolder>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + SnapshotQueries.Columns + SnapshotTreeQueries.FoldersWhere))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.AddWithValue("oid", objectId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    int path = reader.GetOrdinal("folder_path");
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) result.Add(new SnapshotFolder(ReadSnapshot(reader), PostgresqlKeys.Read(reader, path)));
                }
            }
            return result;
        }

        /// <inheritdoc />
        public async Task<FsRootAttributes?> ReadRootFolderAsync(string snapshotId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(snapshotId)) throw new ArgumentNullException(nameof(snapshotId));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(SnapshotTreeQueries.RootFolder))
            {
                cmd.Parameters.AddWithValue("sid", snapshotId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) return null;
                    return new FsRootAttributes
                    {
                        Mode = reader.IsDBNull(0) ? null : reader.GetInt32(0),
                        Uid = reader.IsDBNull(1) ? null : reader.GetInt64(1),
                        Gid = reader.IsDBNull(2) ? null : reader.GetInt64(2),
                        ModifiedUtc = reader.IsDBNull(3) ? null : reader.GetDateTime(3)
                    };
                }
            }
        }

        #endregion

        #region Private-Methods

        private static async Task<List<BackupObjectRecord>> ReadRecordsAsync(NpgsqlCommand cmd, CancellationToken token)
        {
            List<BackupObjectRecord> records = new List<BackupObjectRecord>();
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false)) records.Add(ParseRecord(reader.GetString(0)));
            }
            return records;
        }

        // Read in the capture's transaction, written on the connection its entries are written on.
        private static async Task CaptureFoldersAsync(NpgsqlConnection connection, NpgsqlTransaction tx, NpgsqlConnection entering, Snapshot snapshot, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SnapshotTreeQueries.CaptureFolders, connection, tx))
            {
                cmd.Parameters.AddWithValue("cid", snapshot.ContainerId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    FolderRows rows = new FolderRows();
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        rows.Add(
                            reader.GetInt64(0),
                            reader.GetFieldValue<byte[]>(1),
                            reader.IsDBNull(2) ? null : reader.GetInt32(2),
                            reader.IsDBNull(3) ? null : reader.GetInt64(3),
                            reader.IsDBNull(4) ? null : reader.GetInt64(4),
                            reader.IsDBNull(5) ? null : reader.GetDateTime(5));
                        if (rows.ObjectIds.Count < _FolderBatch) continue;
                        await InsertFoldersAsync(entering, null, snapshot.Id, rows, token).ConfigureAwait(false);
                        rows = new FolderRows();
                    }
                    await InsertFoldersAsync(entering, null, snapshot.Id, rows, token).ConfigureAwait(false);
                }
            }
        }

        // A manifest names only the folders that are objects of their own. The root is found when its container still exists.
        private static async Task RegisterFoldersAsync(NpgsqlConnection connection, NpgsqlTransaction tx, Snapshot snapshot, IReadOnlyList<BackupObjectRecord> entries, CancellationToken token)
        {
            FolderRows rows = new FolderRows();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SnapshotTreeQueries.RootOf, connection, tx))
            {
                cmd.Parameters.AddWithValue("cid", snapshot.ContainerId);
                object? root = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                if (root is long id) rows.Add(id, Array.Empty<byte>(), null, null, null, null);
            }
            foreach (BackupObjectRecord record in entries)
            {
                if (record.State != ExtentStateEnum.Active || record.ObjectId <= 0 || record.Key.Length < 2 || !record.Key.EndsWith('/')) continue;
                rows.Add(record.ObjectId, RedisKeyCodec.Encode(record.Key.Substring(0, record.Key.Length - 1)), null, null, null, null);
            }
            await InsertFoldersAsync(connection, tx, snapshot.Id, rows, token).ConfigureAwait(false);
        }

        private static async Task InsertFoldersAsync(NpgsqlConnection connection, NpgsqlTransaction? tx, string snapshotId, FolderRows rows, CancellationToken token)
        {
            if (rows.ObjectIds.Count == 0) return;
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SnapshotTreeQueries.InsertFolders, connection, tx))
            {
                cmd.Parameters.AddWithValue("sid", snapshotId);
                cmd.Parameters.Add(new NpgsqlParameter("oids", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = rows.ObjectIds.ToArray() });
                cmd.Parameters.Add(new NpgsqlParameter("paths", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = rows.Paths.ToArray() });
                cmd.Parameters.Add(new NpgsqlParameter("modes", NpgsqlDbType.Array | NpgsqlDbType.Integer) { Value = rows.Modes.ToArray() });
                cmd.Parameters.Add(new NpgsqlParameter("uids", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = rows.Uids.ToArray() });
                cmd.Parameters.Add(new NpgsqlParameter("gids", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = rows.Gids.ToArray() });
                cmd.Parameters.Add(new NpgsqlParameter("times", NpgsqlDbType.Array | NpgsqlDbType.TimestampTz) { Value = rows.Times.ToArray() });
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        // The columns of folders to insert.
        private sealed class FolderRows
        {
            internal List<long> ObjectIds { get; } = new List<long>();

            internal List<byte[]> Paths { get; } = new List<byte[]>();

            internal List<int?> Modes { get; } = new List<int?>();

            internal List<long?> Uids { get; } = new List<long?>();

            internal List<long?> Gids { get; } = new List<long?>();

            internal List<DateTime?> Times { get; } = new List<DateTime?>();

            internal void Add(long objectId, byte[] path, int? mode, long? uid, long? gid, DateTime? modifiedUtc)
            {
                ObjectIds.Add(objectId);
                Paths.Add(path);
                Modes.Add(mode);
                Uids.Add(uid);
                Gids.Add(gid);
                Times.Add(modifiedUtc.HasValue ? Converters.AsUtc(modifiedUtc.Value) : null);
            }
        }

        #endregion
    }
}
