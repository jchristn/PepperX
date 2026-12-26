namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// Release orders in PostgreSQL (migration 45), where the controller or Warden that serves the client finds them.
    /// </summary>
    public sealed class PostgresqlFileHoldOrderStore : IFileHoldOrderStore
    {
        #region Private-Members

        private const string _Columns = "id, instance_id, protocol, hold_id, kind, released, message";
        private readonly NpgsqlDataSource _DataSource;
        private readonly TimeProvider _Clock;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="dataSource">Data source.</param>
        /// <param name="clock">Clock; null for the system clock.</param>
        /// <exception cref="ArgumentNullException"><paramref name="dataSource"/> is null.</exception>
        public PostgresqlFileHoldOrderStore(NpgsqlDataSource dataSource, TimeProvider? clock = null)
        {
            _DataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
            _Clock = clock ?? TimeProvider.System;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<long> AddAsync(FileHoldRecord hold, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(hold);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "INSERT INTO fs_hold_releases (instance_id, protocol, hold_id, kind, created_utc) VALUES (@i, @p, @h, @k, @now) " +
                "ON CONFLICT (hold_id) WHERE released IS NULL DO UPDATE SET instance_id = EXCLUDED.instance_id RETURNING id;"))
            {
                FileStateSql.AddText(cmd, "i", hold.InstanceId);
                FileStateSql.AddText(cmd, "p", hold.Protocol.ToString());
                FileStateSql.AddText(cmd, "h", hold.Id);
                FileStateSql.AddText(cmd, "k", hold.Kind.ToString());
                FileStateSql.AddTime(cmd, "now", _Clock.GetUtcNow());
                return Convert.ToInt64(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false));
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<FileHoldOrder>> ListOpenAsync(IReadOnlyCollection<string> instanceIds, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(instanceIds);
            string[] ids = new string[instanceIds.Count];
            int next = 0;
            foreach (string id in instanceIds) ids[next++] = id;
            List<FileHoldOrder> orders = new List<FileHoldOrder>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + _Columns + " FROM fs_hold_releases WHERE released IS NULL AND instance_id = ANY(@ids) ORDER BY id;"))
            {
                FileStateSql.AddTextArray(cmd, "ids", ids);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) orders.Add(Read(reader));
                }
            }
            return orders;
        }

        /// <inheritdoc />
        public async Task<FileHoldOrder?> ReadAsync(long orderId, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + _Columns + " FROM fs_hold_releases WHERE id = @id;"))
            {
                FileStateSql.AddLong(cmd, "id", orderId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    return await reader.ReadAsync(token).ConfigureAwait(false) ? Read(reader) : null;
                }
            }
        }

        /// <inheritdoc />
        public async Task AnswerAsync(long orderId, string instanceId, string? failure, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("UPDATE fs_hold_releases SET released = @r, message = @m WHERE id = @id AND instance_id = @i AND released IS NULL;"))
            {
                cmd.Parameters.AddWithValue("r", failure == null);
                FileStateSql.AddText(cmd, "m", failure);
                FileStateSql.AddLong(cmd, "id", orderId);
                FileStateSql.AddText(cmd, "i", instanceId);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<int> PurgeAsync(DateTimeOffset before, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("DELETE FROM fs_hold_releases WHERE created_utc < @t;"))
            {
                FileStateSql.AddTime(cmd, "t", before);
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        #endregion

        #region Private-Methods

        private static FileHoldOrder Read(NpgsqlDataReader reader)
        {
            return new FileHoldOrder
            {
                OrderId = reader.GetInt64(0),
                InstanceId = reader.GetString(1),
                Protocol = Enum.Parse<FileStateProtocolEnum>(reader.GetString(2)),
                HoldId = reader.GetString(3),
                Kind = Enum.Parse<FileHoldKindEnum>(reader.GetString(4)),
                Released = reader.IsDBNull(5) ? null : reader.GetBoolean(5),
                Message = FileStateSql.ReadNullableText(reader, 6)
            };
        }

        #endregion
    }
}
