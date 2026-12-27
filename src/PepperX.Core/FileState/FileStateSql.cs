namespace PepperX.Core.FileState
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using OpenCIFS.Server;

    /// <summary>
    /// Shared helpers of the PostgreSQL file protocol state stores: key forms, advisory locks, and typed parameters.
    /// </summary>
    internal static class FileStateSql
    {
        #region Internal-Members

        /// <summary>
        /// The <c>protocol</c> column value of NFS rows.
        /// </summary>
        internal const string Nfs = "Nfs";

        /// <summary>
        /// The <c>protocol</c> column value of SMB rows.
        /// </summary>
        internal const string Smb = "Smb";

        /// <summary>
        /// Advisory lock class of one file's state (two-key form, so it never meets PepperX's single-key key locks).
        /// </summary>
        internal const int FileLockClass = 1179861068;

        /// <summary>
        /// Advisory lock class of the NFS grace period and its reclaim records.
        /// </summary>
        internal const int GraceLockClass = 1179861069;

        /// <summary>
        /// The PostgreSQL notification channel file protocol state changes and SMB break requests travel on.
        /// </summary>
        internal const string Channel = "pepperx_fs_state";

        /// <summary>
        /// Whether NFS client <c>c</c>, whose lease has ended, still counts because of its instance <c>i</c> (left joined): the client
        /// was live when the instance last renewed its own lease, so the instance may have failed before it could renew the client.
        /// An instance's last renewal is its expiry less its lease. A live instance settles the question at its next renewal.
        /// </summary>
        internal const string HeldByInstance =
            "(i.instance_id IS NOT NULL AND c.expires_utc > i.expires_utc - make_interval(secs => i.lease_ms / 1000.0))";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The form a protocol file key is compared in: identity keys (<c>id|</c>) ordinally, path keys case-insensitively, as
        /// <c>NfsStateFileKeys.AreSame</c> compares them.
        /// </summary>
        /// <param name="fileKey">File key.</param>
        /// <returns>Comparison form.</returns>
        internal static string Match(string fileKey)
        {
            if (fileKey == null) throw new ArgumentNullException(nameof(fileKey));
            return fileKey.StartsWith("id|", StringComparison.Ordinal) ? fileKey : fileKey.ToUpperInvariant();
        }

        /// <summary>
        /// Name of the lock that keeps changes of a file's state apart. NFS and SMB name a file in different ways; the object both
        /// mean gives them one lock.
        /// </summary>
        /// <param name="target">The object, or null when the key names none.</param>
        /// <param name="fileMatch">The key in the form it is compared in.</param>
        /// <returns>Lock name.</returns>
        internal static string LockName(FileStateObjectReference? target, string fileMatch)
        {
            return target == null ? fileMatch : SmbMatch(target);
        }

        /// <summary>
        /// The form SMB keys are compared in, for an object.
        /// </summary>
        /// <param name="target">The object.</param>
        /// <returns>Match form.</returns>
        internal static string SmbMatch(FileStateObjectReference target)
        {
            return new OpenCifsSharedFileKey(target.ContainerId, unchecked((ulong)target.ObjectId)).ToString();
        }

        /// <summary>
        /// Take the transaction-scoped advisory lock of one file's state.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction.</param>
        /// <param name="fileMatch">File key in comparison form.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal static async Task LockFileAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string fileMatch, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@cls, hashtext(@k));", connection, transaction))
            {
                cmd.Parameters.AddWithValue("cls", FileLockClass);
                AddText(cmd, "k", fileMatch);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Take the transaction-scoped advisory lock of the NFS grace period.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal static async Task LockGraceAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@cls, 0);", connection, transaction))
            {
                cmd.Parameters.AddWithValue("cls", GraceLockClass);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Add a text parameter; null becomes SQL NULL.
        /// </summary>
        /// <param name="cmd">Command.</param>
        /// <param name="name">Parameter name.</param>
        /// <param name="value">Value or null.</param>
        internal static void AddText(NpgsqlCommand cmd, string name, string? value)
        {
            cmd.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Text) { Value = (object?)value ?? DBNull.Value });
        }

        /// <summary>
        /// Add a bigint parameter; null becomes SQL NULL.
        /// </summary>
        /// <param name="cmd">Command.</param>
        /// <param name="name">Parameter name.</param>
        /// <param name="value">Value or null.</param>
        internal static void AddLong(NpgsqlCommand cmd, string name, long? value)
        {
            cmd.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Bigint) { Value = value.HasValue ? value.Value : DBNull.Value });
        }

        /// <summary>
        /// Add a timestamptz parameter.
        /// </summary>
        /// <param name="cmd">Command.</param>
        /// <param name="name">Parameter name.</param>
        /// <param name="value">Value.</param>
        internal static void AddTime(NpgsqlCommand cmd, string name, DateTimeOffset value)
        {
            cmd.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz) { Value = value.ToUniversalTime() });
        }

        /// <summary>
        /// Add a nullable timestamptz parameter.
        /// </summary>
        /// <param name="cmd">Command.</param>
        /// <param name="name">Parameter name.</param>
        /// <param name="value">Value or null.</param>
        internal static void AddTime(NpgsqlCommand cmd, string name, DateTimeOffset? value)
        {
            cmd.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz) { Value = value.HasValue ? value.Value.ToUniversalTime() : DBNull.Value });
        }

        /// <summary>
        /// Add an unsigned 64-bit value as numeric(20, 0).
        /// </summary>
        /// <param name="cmd">Command.</param>
        /// <param name="name">Parameter name.</param>
        /// <param name="value">Value.</param>
        internal static void AddUnsigned(NpgsqlCommand cmd, string name, ulong value)
        {
            cmd.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Numeric) { Value = (decimal)value });
        }

        /// <summary>
        /// Add a text array parameter.
        /// </summary>
        /// <param name="cmd">Command.</param>
        /// <param name="name">Parameter name.</param>
        /// <param name="values">Values.</param>
        internal static void AddTextArray(NpgsqlCommand cmd, string name, string[] values)
        {
            cmd.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = values });
        }

        /// <summary>
        /// Read an unsigned 64-bit value kept as numeric(20, 0).
        /// </summary>
        /// <param name="reader">Reader.</param>
        /// <param name="ordinal">Column ordinal.</param>
        /// <returns>Value.</returns>
        internal static ulong ReadUnsigned(NpgsqlDataReader reader, int ordinal)
        {
            return (ulong)reader.GetDecimal(ordinal);
        }

        /// <summary>
        /// Read a timestamptz column as a UTC offset.
        /// </summary>
        /// <param name="reader">Reader.</param>
        /// <param name="ordinal">Column ordinal.</param>
        /// <returns>Value.</returns>
        internal static DateTimeOffset ReadTime(NpgsqlDataReader reader, int ordinal)
        {
            DateTime value = reader.GetDateTime(ordinal);
            return new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc), TimeSpan.Zero);
        }

        /// <summary>
        /// Read a nullable timestamptz column.
        /// </summary>
        /// <param name="reader">Reader.</param>
        /// <param name="ordinal">Column ordinal.</param>
        /// <returns>Value or null.</returns>
        internal static DateTimeOffset? ReadNullableTime(NpgsqlDataReader reader, int ordinal)
        {
            if (reader.IsDBNull(ordinal)) return null;
            return ReadTime(reader, ordinal);
        }

        /// <summary>
        /// Read a nullable text column.
        /// </summary>
        /// <param name="reader">Reader.</param>
        /// <param name="ordinal">Column ordinal.</param>
        /// <returns>Value or null.</returns>
        internal static string? ReadNullableText(NpgsqlDataReader reader, int ordinal)
        {
            return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
        }

        #endregion
    }
}
