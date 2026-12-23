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
        internal const string Columns = "object_id, content_form, inline_content, mode, uid, gid, nlink, atime_utc, mtime_utc, ctime_utc, birth_utc, dos_attributes, manifested";

        /// <summary>
        /// The insert parameters matching <see cref="Columns"/>, comma separated.
        /// </summary>
        internal const string Parameters = "@oid, @cform, @inline, @pmode, @puid, @pgid, @pnlink, @patime, @pmtime, @pctime, @pbirth, @pdos, @manifested";

        /// <summary>
        /// The columns with the <c>e.</c> alias.
        /// </summary>
        internal const string PrefixedColumns = "e.object_id, e.content_form, e.inline_content, e.mode, e.uid, e.gid, e.nlink, e.atime_utc, e.mtime_utc, e.ctime_utc, e.birth_utc, e.dos_attributes, e.manifested";

        /// <summary>
        /// The object ID a new row of a key takes when its caller names none: the newest version, marker, or intent of the key,
        /// or a new one from the sequence. Uses <c>ix_extents_versions</c>. Parameters <c>@cid</c>, <c>@key</c>.
        /// </summary>
        internal const string PriorObjectId =
            "(SELECT o.object_id FROM extents o WHERE o.container_id = @cid AND o.object_key = @key AND o.state IN ('Active', 'Noncurrent', 'DeleteMarker') " +
            "ORDER BY o.version_seq DESC LIMIT 1)";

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
