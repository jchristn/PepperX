namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using OpenCIFS.Server;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// Listing what SMB clients hold, for an administrator, and releasing their locks.
    /// </summary>
    public sealed partial class PostgresqlCifsSharedStateStore
    {
        #region Public-Methods

        /// <inheritdoc />
        public async Task<List<FileHoldRecord>> ListHoldsAsync(FileHoldFilter filter, DateTimeOffset now, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(filter);
            List<FileHoldRecord> holds = new List<FileHoldRecord>();
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, token).ConfigureAwait(false))
            {
                const string where = " WHERE o.protocol = @p AND (@c IS NULL OR o.client_key = @c) AND (@cids IS NULL OR o.container_id = ANY(@cids))";
                Dictionary<string, FileHoldRecord> opens = new Dictionary<string, FileHoldRecord>(StringComparer.Ordinal);
                Dictionary<string, OpenCifsSharedOpen> states = new Dictionary<string, OpenCifsSharedOpen>(StringComparer.Ordinal);
                await using (NpgsqlCommand cmd = new NpgsqlCommand(
                    "SELECT " + _OpenColumns + ", o.node_id, f.volume_id, f.file_id FROM fs_opens o JOIN fs_smb_files f ON f.file_match = o.file_match LEFT JOIN fs_share_reservations s ON s.open_id = o.id " +
                    "LEFT JOIN fs_caching_grants g ON g.open_id = o.id LEFT JOIN fs_state_instances i ON i.protocol = @p AND i.instance_id = o.instance_id" + where + " ORDER BY o.id;", connection, tx))
                {
                    AddFilter(cmd, filter);
                    cmd.Parameters.Add(Time("now", now));
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            OpenCifsSharedOpen open = ReadOpen(reader);
                            OpenCifsSharedFileKey file = new OpenCifsSharedFileKey(reader.GetString(15), unchecked((ulong)reader.GetInt64(16)));
                            FileHoldRecord hold = FileHoldRecord.Of(FileHoldKindEnum.Open, file, open, Resolve(file));
                            hold.InstanceLive = reader.GetBoolean(11);
                            hold.SinceUtc = FileStateSql.ReadTime(reader, 12);
                            hold.ClientName = FileStateSql.ReadNullableText(reader, 13);
                            hold.NodeId = reader.GetString(14);
                            holds.Add(hold);
                            opens[open.OpenId] = hold;
                            states[open.OpenId] = open;
                        }
                    }
                }

                Dictionary<string, FileHoldRecord> locks = new Dictionary<string, FileHoldRecord>(StringComparer.Ordinal);
                await using (NpgsqlCommand cmd = new NpgsqlCommand(
                    "SELECT l.owner_key, l.range_offset, l.range_length, l.exclusive, l.created_utc FROM fs_locks l JOIN fs_opens o ON o.protocol = l.protocol AND o.file_match = l.file_match AND o.open_key = l.owner_key" + where + " ORDER BY l.id;", connection, tx))
                {
                    AddFilter(cmd, filter);
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            string openId = reader.GetString(0);
                            if (!opens.TryGetValue(openId, out FileHoldRecord? open)) continue;
                            DateTimeOffset since = FileStateSql.ReadTime(reader, 4);
                            if (!locks.TryGetValue(openId, out FileHoldRecord? hold))
                            {
                                hold = FileHoldRecord.Of(FileHoldKindEnum.Lock, open.SmbFile!, states[openId], open.Target);
                                hold.InstanceLive = open.InstanceLive;
                                hold.ClientName = open.ClientName;
                                hold.NodeId = open.NodeId;
                                hold.SinceUtc = since;
                                locks[openId] = hold;
                                holds.Add(hold);
                            }
                            if (since > hold.SinceUtc) hold.SinceUtc = since;
                            hold.Ranges.Add(new FileStateRange { Offset = FileStateSql.ReadUnsigned(reader, 1), Length = FileStateSql.ReadUnsigned(reader, 2), Exclusive = reader.GetBoolean(3) });
                        }
                    }
                }
                await tx.CommitAsync(token).ConfigureAwait(false);
            }
            return holds;
        }

        /// <inheritdoc />
        public Task<bool> ReleaseLocksAsync(OpenCifsSharedFileKey file, string openId, CancellationToken token)
        {
            return FileStateAcrossProtocols.ReleaseSmbLocksAsync(this, file, openId, token);
        }

        #endregion

        #region Private-Methods

        private static void AddFilter(NpgsqlCommand cmd, FileHoldFilter filter)
        {
            FileStateSql.AddText(cmd, "p", FileStateSql.Smb);
            FileStateSql.AddText(cmd, "c", filter.ClientKey);
            cmd.Parameters.Add(new NpgsqlParameter("cids", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = (object?)filter.ContainerIds ?? DBNull.Value });
        }

        #endregion
    }
}
