namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.FileState;

    /// <summary>
    /// Share modes for the object protocols in Durable mode (FILE_PROTOCOLS_PLAN.md FP6.8). The statements an object read, write, or
    /// delete makes anyway also say whether some open denies an access to the file, with a probe of the partial index
    /// <c>ix_fs_share_reservations_deny</c>, so a file nobody has open costs no round trip. Only when one does is the holder read. This type is thread-safe.
    /// </summary>
    internal static class PostgresqlShareModes
    {
        #region Internal-Members

        /// <summary>
        /// Column to append to a read of <c>extents</c>: what opens of the row's object deny (<see cref="Models.Extent.ShareDenied"/>).
        /// </summary>
        internal const string Denied = ", " + _DeniedStart + "extents" + _DeniedMiddle + "extents" + _DeniedEnd;

        /// <summary>
        /// <see cref="Denied"/> for a read that names the table <c>x</c>.
        /// </summary>
        internal const string DeniedX = ", " + _DeniedStart + "x" + _DeniedMiddle + "x" + _DeniedEnd;

        /// <summary>
        /// <see cref="Denied"/> for a read that names the table <c>e</c>.
        /// </summary>
        internal const string DeniedE = ", " + _DeniedStart + "e" + _DeniedMiddle + "e" + _DeniedEnd;

        #endregion

        #region Private-Members

        private const string _DeniedStart = "(SELECT bit_or((CASE WHEN s.deny_read THEN 1 ELSE 0 END) | (CASE WHEN s.deny_write THEN 2 ELSE 0 END) | (CASE WHEN s.deny_delete THEN 4 ELSE 0 END)) " +
            "FROM fs_share_reservations s WHERE s.container_id = ";
        private const string _DeniedMiddle = ".container_id AND s.object_id = ";
        private const string _DeniedEnd = ".object_id AND (s.deny_read OR s.deny_write OR s.deny_delete)) AS share_denied";

        // An SMB open counts while its instance is live, and not at all when it is for attributes only (MS-FSA 2.1.5.1.2.2). An NFS open
        // counts until its client is dead, as in PostgresqlNfsStateStore.FindShareHolderAsync.
        private const string _Holder = "SELECT s.protocol, COALESCE(o.client_key, '') AS client FROM fs_share_reservations s JOIN fs_opens o ON o.id = s.open_id " +
            "LEFT JOIN fs_state_instances i ON i.protocol = s.protocol AND i.instance_id = s.instance_id " +
            "LEFT JOIN fs_clients c ON s.protocol = 'Nfs' AND c.client_key = o.client_key " +
            "WHERE s.container_id = @scid AND s.object_id = {0} AND (s.deny_read OR s.deny_write OR s.deny_delete) AND {1} AND COALESCE(o.client_key, '') <> @sclient " +
            "AND CASE WHEN s.protocol = 'Nfs' THEN c.expires_utc IS NULL OR c.expires_utc > now() OR (i.expires_utc <= now() AND c.expires_utc > i.expires_utc) " +
            "ELSE i.expires_utc > now() AND (s.access_read OR s.access_write OR s.access_delete) END LIMIT 1";

        private static readonly string[] _DenyColumns = new string[] { "s.deny_read", "s.deny_write", "s.deny_delete" };
        private static readonly string[] _ByObject = Array.ConvertAll(_DenyColumns, d => String.Format(_Holder, "@soid", d) + ";");
        // The key is resolved only when the container has an open that denies something.
        private static readonly string[] _ByKey = Array.ConvertAll(_DenyColumns, d =>
            "SELECT h.protocol, h.client FROM (SELECT CASE WHEN EXISTS (SELECT 1 FROM fs_share_reservations s WHERE s.container_id = @scid AND (s.deny_read OR s.deny_write OR s.deny_delete)) " +
            "THEN pepperx_resolve(@scid, @skey, 0::smallint, false) END AS oid) k CROSS JOIN LATERAL (" + String.Format(_Holder, "k.oid", d) + ") h;");

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Whether an object's row says that an open denies an access.
        /// </summary>
        /// <param name="denied"><see cref="Models.Extent.ShareDenied"/>.</param>
        /// <param name="access">The access.</param>
        /// <returns>True when one does.</returns>
        internal static bool Denies(int denied, FileShareAccessEnum access)
        {
            return (denied & (int)access) != 0;
        }

        /// <summary>
        /// Refuse an access to an object that another client's open does not share.
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="tx">Transaction, or null.</param>
        /// <param name="containerId">Container.</param>
        /// <param name="objectId">Object.</param>
        /// <param name="key">Its key, for the message.</param>
        /// <param name="access">The access.</param>
        /// <param name="client">The client whose own opens do not count, or empty.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ShareModeConflictException">An open does not share it.</exception>
        internal static async Task RequireAsync(NpgsqlConnection connection, NpgsqlTransaction? tx, string containerId, long objectId, string key, FileShareAccessEnum access, string client, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(_ByObject[Index(access)], connection, tx))
            {
                cmd.Parameters.AddWithValue("scid", containerId);
                cmd.Parameters.AddWithValue("soid", objectId);
                cmd.Parameters.AddWithValue("sclient", client);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    await RequireNoneAsync(reader, key, access, token).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// The statement that finds who does not share an access to the current object of a key, for a batch. Read its result with
        /// <see cref="RequireNoneAsync"/>.
        /// </summary>
        /// <param name="containerId">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="access">The access.</param>
        /// <param name="client">The client whose own opens do not count, or empty.</param>
        /// <returns>The statement.</returns>
        internal static NpgsqlBatchCommand ByKey(string containerId, string key, FileShareAccessEnum access, string client)
        {
            NpgsqlBatchCommand command = new NpgsqlBatchCommand(_ByKey[Index(access)]);
            command.Parameters.AddWithValue("scid", containerId);
            command.Parameters.Add(PostgresqlKeys.Param("skey", key));
            command.Parameters.AddWithValue("sclient", client);
            return command;
        }

        /// <summary>
        /// Refuse when the reader's current result names a holder.
        /// </summary>
        /// <param name="reader">Reader, at the result of one of these statements.</param>
        /// <param name="key">Key, for the message.</param>
        /// <param name="access">The access.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ShareModeConflictException">There is one.</exception>
        internal static async Task RequireNoneAsync(NpgsqlDataReader reader, string key, FileShareAccessEnum access, CancellationToken token)
        {
            if (!await reader.ReadAsync(token).ConfigureAwait(false)) return;
            throw new ShareModeConflictException(key, new FileShareHolder(reader.GetString(0), reader.GetString(1)), access);
        }

        #endregion

        #region Private-Methods

        private static int Index(FileShareAccessEnum access)
        {
            return access == FileShareAccessEnum.Read ? 0 : access == FileShareAccessEnum.Write ? 1 : 2;
        }

        #endregion
    }
}
