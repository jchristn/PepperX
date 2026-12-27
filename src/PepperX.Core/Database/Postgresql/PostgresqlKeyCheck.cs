namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;

    /// <summary>
    /// What the 0.7.0 migration would rename (archive/FILE_PROTOCOLS_PLAN.md F20), read from a database of any version without changing
    /// it: the migration's own rename functions are created in a transaction that is rolled back.
    /// </summary>
    internal static class PostgresqlKeyCheck
    {
        #region Internal-Methods

        /// <summary>
        /// The keys the migration would rename, ordered by container then old key.
        /// </summary>
        /// <param name="settings">Database settings.</param>
        /// <param name="container">Only this container (name), or null for all.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The renames; <see cref="KeyRename.Id"/> and <see cref="KeyRename.RenamedUtc"/> are not set.</returns>
        internal static async Task<List<KeyRename>> PlanAsync(DatabaseSettings settings, string? container, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(settings);
            List<KeyRename> renames = new List<KeyRename>();
            await using (NpgsqlConnection connection = new NpgsqlConnection(settings.BuildConnectionString()))
            {
                await connection.OpenAsync(token).ConfigureAwait(false);
                await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
                {
                    foreach (string statement in PostgresqlNamespaceSchema.CheckFunctions())
                    {
                        await using (NpgsqlCommand create = new NpgsqlCommand(statement, connection, tx)) await create.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    }
                    await using (NpgsqlCommand cmd = new NpgsqlCommand(
                        "SELECT p.container_id, COALESCE(c.name, ''), p.old_key, p.new_key, p.rule FROM pepperx_f20_plan(false) p " +
                        "LEFT JOIN containers c ON c.id = p.container_id WHERE @name::text IS NULL OR c.name = @name ORDER BY COALESCE(c.name, ''), p.old_key;", connection, tx))
                    {
                        cmd.CommandTimeout = 0;
                        cmd.Parameters.Add(new NpgsqlParameter("name", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)container ?? DBNull.Value });
                        await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                        {
                            while (await reader.ReadAsync(token).ConfigureAwait(false))
                            {
                                byte[] old = reader.GetFieldValue<byte[]>(2);
                                KeyRename rename = new KeyRename
                                {
                                    ContainerId = reader.GetString(0),
                                    ContainerName = reader.GetString(1),
                                    NewKey = RedisKeyCodec.Decode(reader.GetFieldValue<byte[]>(3))
                                };
                                if (Enum.TryParse(reader.GetString(4), false, out KeyRenameRuleEnum rule)) rename.Rule = rule;
                                if (Array.IndexOf(old, (byte)0) < 0 && IsUtf8(old)) rename.OldKey = System.Text.Encoding.UTF8.GetString(old);
                                else rename.OldKeyBase64 = Convert.ToBase64String(old);
                                renames.Add(rename);
                            }
                        }
                    }
                    await tx.RollbackAsync(token).ConfigureAwait(false);
                }
            }
            return renames;
        }

        #endregion

        #region Private-Methods

        private static bool IsUtf8(byte[] bytes)
        {
            try
            {
                new System.Text.UTF8Encoding(false, true).GetString(bytes);
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        #endregion
    }
}
