namespace PepperX.Core.Database.Postgresql
{
    using System;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// PostgreSQL columns of the unified storage model on <c>extents</c> (migration 22): object ID, content form, inline
    /// bytes, POSIX attributes, and the manifested flag. They are always projected together, so one ordinal lookup tells
    /// whether a projection has them. Thread safe (stateless).
    /// </summary>
    internal static class PostgresqlContentColumns
    {
        #region Internal-Members

        /// <summary>
        /// The columns, comma separated, for select lists.
        /// </summary>
        internal const string Columns = "object_id, content_form, inline_content, mode, uid, gid, nlink, atime_utc, mtime_utc, ctime_utc, birth_utc, dos_attributes, manifested, metadata_object";

        /// <summary>
        /// The insert parameters matching <see cref="Columns"/>, comma separated.
        /// </summary>
        internal const string Parameters = "@oid, @cform, @inline, @pmode, @puid, @pgid, @pnlink, @patime, @pmtime, @pctime, @pbirth, @pdos, @manifested, @mobj";

        /// <summary>
        /// The columns with the <c>e.</c> alias.
        /// </summary>
        internal const string PrefixedColumns = "e.object_id, e.content_form, e.inline_content, e.mode, e.uid, e.gid, e.nlink, e.atime_utc, e.mtime_utc, e.ctime_utc, e.birth_utc, e.dos_attributes, e.manifested, e.metadata_object";

        /// <summary>
        /// The object ID a new row of a key takes (archive/FILE_PROTOCOLS_PLAN.md FP3.1). A current row takes the object the key names
        /// through the entry tree (an overwrite, or a write to a deleted key that continues its history), else the caller's
        /// <c>@oid</c> when no entry and no other current row has it (an intent's, a restore's), else a new one. Any
        /// other row takes the caller's, else the object of the key's history, else a new one. Parameters <c>@cid</c>,
        /// <c>@key</c>, <c>@oid</c>, <c>@state</c>, <c>@id</c>.
        /// </summary>
        internal const string ObjectIdForRow =
            "CASE WHEN @state::text = 'Active' THEN COALESCE(" + NamespaceSql.WriteObjectLocked + ", CASE WHEN @oid::bigint IS NOT NULL " +
            "AND NOT EXISTS (SELECT 1 FROM entries ue WHERE ue.object_id = @oid::bigint) AND NOT EXISTS (SELECT 1 FROM extents ux WHERE ux.object_id = @oid::bigint AND ux.id <> @id AND ux.state = 'Active') " +
            "AND NOT EXISTS (SELECT 1 FROM containers uc WHERE uc.root_object_id = @oid::bigint) THEN pepperx_object_id_claim(@oid::bigint) END, nextval('object_id_seq')) " +
            "ELSE COALESCE(pepperx_object_id_claim(@oid::bigint), " + NamespaceSql.HistoryObject + ", nextval('object_id_seq')) END";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Add the <see cref="Parameters"/> for an extent. A zero object ID is sent as null, so the insert takes the key's
        /// prior one or the sequence's next.
        /// </summary>
        /// <param name="parameters">The command's parameters.</param>
        /// <param name="extent">The extent.</param>
        internal static void AddParameters(NpgsqlParameterCollection parameters, Extent extent)
        {
            PosixAttributes posix = extent.Posix ?? PosixAttributes.Defaults;
            parameters.Add(new NpgsqlParameter("oid", NpgsqlDbType.Bigint) { Value = extent.ObjectId > 0 ? extent.ObjectId : DBNull.Value });
            parameters.Add(new NpgsqlParameter("cform", NpgsqlDbType.Smallint) { Value = (short)extent.ContentForm });
            parameters.Add(new NpgsqlParameter("inline", NpgsqlDbType.Bytea) { Value = (object?)extent.InlineContent ?? DBNull.Value });
            parameters.Add(new NpgsqlParameter("pmode", NpgsqlDbType.Integer) { Value = posix.Mode });
            parameters.Add(new NpgsqlParameter("puid", NpgsqlDbType.Bigint) { Value = posix.Uid });
            parameters.Add(new NpgsqlParameter("pgid", NpgsqlDbType.Bigint) { Value = posix.Gid });
            parameters.Add(new NpgsqlParameter("pnlink", NpgsqlDbType.Integer) { Value = posix.LinkCount });
            parameters.Add(Time("patime", posix.AccessedUtc));
            parameters.Add(Time("pmtime", posix.ModifiedUtc));
            parameters.Add(Time("pctime", posix.ChangedUtc));
            parameters.Add(Time("pbirth", posix.BirthUtc));
            parameters.Add(new NpgsqlParameter("pdos", NpgsqlDbType.Integer) { Value = posix.DosAttributes });
            parameters.Add(new NpgsqlParameter("manifested", NpgsqlDbType.Boolean) { Value = extent.Manifested });
            parameters.Add(new NpgsqlParameter("mobj", NpgsqlDbType.Bytea) { Value = (object?)extent.MetadataObjectJson ?? DBNull.Value });
        }

        /// <summary>
        /// Read the columns into an extent, when the projection has them.
        /// </summary>
        /// <param name="reader">Reader positioned on the row.</param>
        /// <param name="extent">The extent being read.</param>
        /// <param name="objectIdOrdinal">Ordinal of <c>object_id</c>, or -1 when the projection omits the columns.</param>
        internal static void Read(NpgsqlDataReader reader, Extent extent, int objectIdOrdinal)
        {
            if (objectIdOrdinal < 0) return;
            int o = objectIdOrdinal;
            extent.ObjectId = reader.GetInt64(o);
            extent.ContentForm = (ContentFormEnum)reader.GetInt16(o + 1);
            extent.InlineContent = reader.IsDBNull(o + 2) ? null : (byte[])reader.GetValue(o + 2);
            PosixAttributes posix = new PosixAttributes
            {
                Mode = reader.GetInt32(o + 3),
                Uid = reader.GetInt64(o + 4),
                Gid = reader.GetInt64(o + 5),
                LinkCount = Math.Max(1, reader.GetInt32(o + 6)),
                AccessedUtc = ReadTime(reader, o + 7),
                ModifiedUtc = ReadTime(reader, o + 8),
                ChangedUtc = ReadTime(reader, o + 9),
                BirthUtc = ReadTime(reader, o + 10),
                DosAttributes = reader.GetInt32(o + 11)
            };
            extent.Posix = PosixAttributes.NullIfDefault(posix);
            extent.Manifested = reader.GetBoolean(o + 12);
            extent.MetadataObjectJson = reader.IsDBNull(o + 13) ? null : (byte[])reader.GetValue(o + 13);
        }

        #endregion

        #region Private-Methods

        private static NpgsqlParameter Time(string name, DateTime? value)
        {
            return new NpgsqlParameter(name, NpgsqlDbType.TimestampTz) { Value = value.HasValue ? Converters.AsUtc(value.Value) : DBNull.Value };
        }

        private static DateTime? ReadTime(NpgsqlDataReader reader, int ordinal)
        {
            if (reader.IsDBNull(ordinal)) return null;
            return DateTime.SpecifyKind(reader.GetDateTime(ordinal), DateTimeKind.Utc);
        }

        #endregion
    }
}
