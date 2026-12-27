namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;

    /// <summary>
    /// Unlink while open (archive/FILE_PROTOCOLS_PLAN.md F26, FP3.11): reads and commits of an object by its ID after its last name went
    /// while a file client held it open, and the deferral where a delete removes the last name.
    /// </summary>
    public sealed partial class PostgresqlExtentMethods
    {
        #region Public-Methods

        /// <inheritdoc />
        public async Task<ExtentReplaceResult> ReplaceUnlinkedAsync(Extent newExtent, string currentId, CancellationToken token = default)
        {
            if (newExtent == null) throw new ArgumentNullException(nameof(newExtent));
            if (String.IsNullOrEmpty(currentId)) throw new ArgumentNullException(nameof(currentId));
            if (newExtent.State != ExtentStateEnum.Unlinked) throw new ArgumentException("The new row of an unlinked object must be Unlinked.", nameof(newExtent));

            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                // The row lock serializes commits to the object and the reaper, which moves the same row.
                Extent? prior = null;
                long oldVersion = -1;
                await using (NpgsqlCommand tombstone = new NpgsqlCommand(
                    "UPDATE extents SET state = 'Deleting', version = version + 1, last_update_utc = now() WHERE id = @id AND state = 'Unlinked' " +
                    "RETURNING id, container_id, size_bytes, version, created_utc, " + PostgresqlContentColumns.Columns + ";", connection, tx))
                {
                    tombstone.Parameters.AddWithValue("id", currentId);
                    await using (NpgsqlDataReader reader = await tombstone.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        if (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            prior = new Extent
                            {
                                Id = reader.GetString(0),
                                ContainerId = reader.GetString(1),
                                Key = newExtent.Key,
                                SizeBytes = reader.GetInt64(2),
                                CreatedUtc = DateTime.SpecifyKind(reader.GetDateTime(4), DateTimeKind.Utc)
                            };
                            oldVersion = reader.GetInt64(3);
                            PostgresqlContentColumns.Read(reader, prior, 5);
                        }
                    }
                }

                if (prior == null || prior.ObjectId != newExtent.ObjectId)
                {
                    await tx.RollbackAsync(token).ConfigureAwait(false);
                    throw new ConcurrentModificationException("Object " + newExtent.ObjectId + " changed or was freed while it was written; retry the operation.");
                }

                newExtent.InheritFrom(prior);
                newExtent.VersionId = Constants.NullVersionId;
                newExtent.Version = NextVersion(newExtent.Version, oldVersion);
                await InsertExtentAsync(connection, tx, newExtent, token).ConfigureAwait(false);
                await using (NpgsqlCommand size = new NpgsqlCommand("UPDATE fs_deferred_deletes SET size_bytes = @size WHERE object_id = @oid;", connection, tx))
                {
                    size.Parameters.AddWithValue("size", newExtent.SizeBytes);
                    size.Parameters.AddWithValue("oid", newExtent.ObjectId);
                    await size.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
                await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);

                ExtentReplaceResult result = new ExtentReplaceResult { Replaced = true };
                result.ReclaimedIds.Add(prior.Id);
                return result;
            }
        }

        #endregion

        #region Private-Methods

        // The tombstone of a key's current row (parameters @cid, @key). With deferOpen, a row whose object a file client holds
        // open becomes 'Unlinked' and its deferred delete is recorded in the same statement (F26); one indexed probe of fs_opens.
        // With oneName, a live object that has other names (hard links) is left alone: only the name goes, with
        // UnlinkLinkedNameAsync, which the caller asks when the statement found nothing.
        internal static string TombstoneSql(bool liveOnly, bool deferOpen, bool oneName = false)
        {
            string live = liveOnly ? " AND " + _Live : "";
            if (oneName) live += " AND (nlink < 2 OR NOT " + _Live + ")";
            if (!deferOpen)
                return "UPDATE extents SET state = 'Deleting', version = version + 1, last_update_utc = now() WHERE " + NamespaceSql.LiveKey + " AND state = 'Active'" + live + " RETURNING " + KeyedColumns + ";";
            return "WITH t AS (UPDATE extents SET state = CASE WHEN pepperx_fs_has_opens(container_id, object_id) THEN 'Unlinked' ELSE 'Deleting' END, " +
                "version = version + 1, last_update_utc = now() WHERE " + NamespaceSql.LiveKey + " AND state = 'Active'" + live + " RETURNING " + KeyedColumns + "), " +
                "d AS (INSERT INTO fs_deferred_deletes (object_id, container_id, object_key, size_bytes, unlinked_utc) " +
                "SELECT t.object_id, t.container_id, t.object_key, t.size_bytes, now() FROM t WHERE t.state = 'Unlinked' " +
                "ON CONFLICT (object_id) DO UPDATE SET object_key = EXCLUDED.object_key, size_bytes = EXCLUDED.size_bytes, unlinked_utc = EXCLUDED.unlinked_utc) " +
                "SELECT * FROM t;";
        }

        /// <summary>
        /// Remove a key that is one of several names of a live object (a hard link): the object stays under its other names.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="tx">Transaction, which holds the key lock.</param>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the name was removed, false when it is the object's only name, null when it names no live object.</returns>
        internal static async Task<bool?> UnlinkLinkedNameAsync(NpgsqlConnection connection, NpgsqlTransaction? tx, string containerId, string key, CancellationToken token)
        {
            bool? gone;
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "SELECT CASE WHEN nlink > 1 THEN pepperx_fs_unlink_name(@cid, @key) ELSE false END FROM extents WHERE " + NamespaceSql.LiveKey + " AND state = 'Active' AND " + _Live + " LIMIT 1;", connection, tx))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.Add(PostgresqlKeys.Param("key", key));
                object? removed = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                gone = removed is bool done ? done : (bool?)null;
            }
            if (gone == true) await PruneFolderOfAsync(connection, tx, containerId, key, token).ConfigureAwait(false);
            return gone;
        }

        /// <summary>
        /// Remove the folder of a name that just left it when the folder exists only through its names and has none left (OQ10), and so
        /// its parents. Does nothing for a change a file protocol makes. An object's last name does this at the commit; the name of an
        /// object that lives on under another does not.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="tx">Transaction.</param>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Key that left.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal static async Task PruneFolderOfAsync(NpgsqlConnection connection, NpgsqlTransaction? tx, string containerId, string key, CancellationToken token)
        {
            int slash = key.LastIndexOf('/');
            if (slash < 1) return;
            await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT pepperx_entry_prune(@cid, pepperx_resolve(@cid, @folder, 0::smallint, false));", connection, tx))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.Add(PostgresqlKeys.Param("folder", key.Substring(0, slash + 1)));
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        // F26: the object's nameless current row, when it has no 'Active' one. Asked only after the 'Active' lookup missed, so the
        // hot path pays nothing.
        private async Task<Extent?> ReadUnlinkedByObjectIdAsync(long objectId, CancellationToken token)
        {
            string? id = null;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT id FROM extents WHERE object_id = @oid AND state = 'Unlinked' LIMIT 1;"))
            {
                cmd.Parameters.AddWithValue("oid", objectId);
                object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                id = value as string;
            }
            if (id == null) return null;
            Extent? extent = await ReadByIdAsync(id, token).ConfigureAwait(false);
            return extent != null && extent.State == ExtentStateEnum.Unlinked && extent.ObjectId == objectId ? extent : null;
        }

        #endregion
    }
}
