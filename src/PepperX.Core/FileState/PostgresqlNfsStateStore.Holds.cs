namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using OpenNFS.Server;
    using OpenNFS.Server.State;
    using PepperX.Core.Models;

    /// <summary>
    /// Listing what NFS clients hold, for an administrator.
    /// </summary>
    public sealed partial class PostgresqlNfsStateStore
    {
        #region Private-Members

        private const string _HoldJoins =
            " LEFT JOIN fs_clients c ON c.client_key = h.client_key LEFT JOIN fs_state_instances i ON i.protocol = @p AND i.instance_id = h.instance_id " +
            "WHERE h.protocol = @p AND (@c IS NULL OR h.client_key = @c) AND (@cids IS NULL OR h.container_id = ANY(@cids)) ORDER BY h.id;";

        private const string _HoldColumns = "h.node_id, h.created_utc, c.client_protocol, c.updated_utc, c.expires_utc, COALESCE(i.expires_utc > @now, false)";

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<List<FileHoldRecord>> ListHoldsAsync(FileHoldFilter filter, DateTimeOffset now, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(filter);
            List<FileHoldRecord> holds = new List<FileHoldRecord>();
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand(
                    "SELECT " + _HoldColumns + ", c.identity, h.open_key, h.file_key, h.client_key, h.owner_key, h.instance_id, COALESCE(s.share_access, 0), COALESCE(s.share_deny, 0) " +
                    "FROM fs_opens h LEFT JOIN fs_share_reservations s ON s.open_id = h.id" + _HoldJoins, connection))
                {
                    AddFilter(cmd, filter, now);
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            NfsStateOpen open = new NfsStateOpen(reader.GetString(7), reader.GetString(8), reader.GetString(9), reader.GetString(10), reader.GetString(11), (uint)reader.GetInt32(12), (uint)reader.GetInt32(13));
                            FileHoldRecord hold = FileHoldRecord.Of(open, Resolve(open.FileKey));
                            Describe(hold, reader);
                            holds.Add(hold);
                        }
                    }
                }

                Dictionary<string, FileHoldRecord> owners = new Dictionary<string, FileHoldRecord>(StringComparer.Ordinal);
                await using (NpgsqlCommand cmd = new NpgsqlCommand(
                    "SELECT " + _HoldColumns + ", COALESCE(c.identity, h.identity), h.file_key, h.client_key, h.instance_id, h.owner_caller, h.owner_handle, h.owner_pid, h.range_offset, h.range_length, h.exclusive " +
                    "FROM fs_locks h" + _HoldJoins, connection))
                {
                    AddFilter(cmd, filter, now);
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            NfsLockOwner owner = new NfsLockOwner(reader.GetString(10), (byte[])reader.GetValue(11), reader.GetInt32(12));
                            NfsLockRange range = new NfsLockRange(FileStateSql.ReadUnsigned(reader, 13), FileStateSql.ReadUnsigned(reader, 14));
                            NfsStateLock held = new NfsStateLock(reader.GetString(7), reader.GetString(8), reader.GetString(9), owner, range, reader.GetBoolean(15));
                            FileHoldRecord hold = FileHoldRecord.Of(held, Resolve(held.FileKey));
                            if (!owners.TryGetValue(hold.Id, out FileHoldRecord? known))
                            {
                                Describe(hold, reader);
                                owners[hold.Id] = known = hold;
                                holds.Add(hold);
                            }
                            DateTimeOffset since = FileStateSql.ReadTime(reader, 1);
                            if (since > known.SinceUtc) known.SinceUtc = since;
                            known.Ranges.Add(new FileStateRange { Offset = range.Offset, Length = range.Length, Exclusive = held.Exclusive });
                        }
                    }
                }
            }
            return holds;
        }

        #endregion

        #region Private-Methods

        private static void AddFilter(NpgsqlCommand cmd, FileHoldFilter filter, DateTimeOffset now)
        {
            FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
            FileStateSql.AddText(cmd, "c", filter.ClientKey);
            cmd.Parameters.Add(new NpgsqlParameter("cids", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = (object?)filter.ContainerIds ?? DBNull.Value });
            FileStateSql.AddTime(cmd, "now", now);
        }

        private static void Describe(FileHoldRecord hold, NpgsqlDataReader reader)
        {
            hold.NodeId = reader.GetString(0);
            hold.SinceUtc = FileStateSql.ReadTime(reader, 1);
            hold.ClientProtocol = FileStateSql.ReadNullableText(reader, 2) ?? FileHoldRecord.NfsV3;
            hold.LastSeenUtc = FileStateSql.ReadNullableTime(reader, 3);
            hold.ExpiresUtc = FileStateSql.ReadNullableTime(reader, 4);
            hold.InstanceLive = reader.GetBoolean(5);
            hold.Identity = FileStateSql.ReadNullableText(reader, 6);
        }

        #endregion
    }
}
