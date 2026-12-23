namespace PepperX.Core.Database.Postgresql.Queries
{
    using System;
    using System.Collections.Generic;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// SQL for piece lists (<c>content_pieces</c>, migration 22), the data extents they name (state <c>Piece</c>), and the
    /// manifest queue. Thread safe (stateless).
    /// </summary>
    internal static class ContentPieceQueries
    {
        #region Internal-Members

        /// <summary>
        /// A version's pieces in order, with the driver and location of the file holding each. Parameter <c>@id</c>.
        /// </summary>
        internal const string ReadPieces =
            "SELECT p.object_offset, p.length, p.extent_id, p.extent_offset, p.crc32c, x.storage_driver, COALESCE(f.storage_location, x.storage_location) " +
            "FROM content_pieces p JOIN extents x ON x.id = p.extent_id LEFT JOIN extents f ON f.id = x.file_extent_id " +
            "WHERE p.version_row_id = @id ORDER BY p.piece_index;";

        /// <summary>
        /// Insert a version's pieces from parallel arrays. Parameters <c>@vid</c>, <c>@o</c>, <c>@l</c>, <c>@e</c>,
        /// <c>@eo</c>, <c>@c</c>.
        /// </summary>
        internal const string InsertPieces =
            "INSERT INTO content_pieces (version_row_id, piece_index, object_offset, length, extent_id, extent_offset, crc32c) " +
            "SELECT @vid, (t.i - 1)::integer, t.o, t.l, t.e, t.eo, t.c FROM unnest(@o::bigint[], @l::bigint[], @e::varchar[], @eo::bigint[], @c::integer[]) " +
            "WITH ORDINALITY AS t(o, l, e, eo, c, i);";

        /// <summary>
        /// Make the intent rows of a commit's data extents data extents (state <c>Piece</c>), with their sizes and digests.
        /// Parameters <c>@ids</c>, <c>@sizes</c>, <c>@shas</c>, <c>@md5s</c>.
        /// </summary>
        internal const string PromoteData =
            "UPDATE extents e SET state = 'Piece', size_bytes = d.size, sha256 = d.sha, md5 = d.md5, last_update_utc = now() " +
            "FROM unnest(@ids::varchar[], @sizes::bigint[], @shas::varchar[], @md5s::varchar[]) AS d(id, size, sha, md5) " +
            "WHERE e.id = d.id AND e.state = 'Pending';";

        /// <summary>
        /// Queue a manifest record in the committing transaction. Parameters <c>@cid</c>, <c>@oid</c>, <c>@rec</c>.
        /// </summary>
        internal const string QueueRecord = "INSERT INTO manifest_queue (container_id, object_id, record) VALUES (@cid, @oid, @rec::jsonb);";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Read one row of <see cref="ReadPieces"/>.
        /// </summary>
        /// <param name="reader">Reader on the row.</param>
        /// <returns>Piece.</returns>
        internal static ContentPiece Read(NpgsqlDataReader reader)
        {
            ContentPiece piece = new ContentPiece(reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2), reader.GetInt64(3),
                reader.IsDBNull(4) ? null : unchecked((uint)reader.GetInt32(4)));
            piece.StorageDriver = Enum.TryParse(reader.GetString(5), out StorageDriverTypeEnum driver) ? driver : StorageDriverTypeEnum.Distributed;
            piece.StorageLocation = reader.IsDBNull(6) ? String.Empty : reader.GetString(6);
            return piece;
        }

        /// <summary>
        /// Add the parameters of <see cref="InsertPieces"/>.
        /// </summary>
        /// <param name="cmd">Command.</param>
        /// <param name="versionRowId">Version row.</param>
        /// <param name="pieces">Pieces in object order.</param>
        internal static void AddPieceParameters(NpgsqlBatchCommand cmd, string versionRowId, IReadOnlyList<ContentPiece> pieces)
        {
            long[] offsets = new long[pieces.Count];
            long[] lengths = new long[pieces.Count];
            string[] extents = new string[pieces.Count];
            long[] extentOffsets = new long[pieces.Count];
            int?[] crcs = new int?[pieces.Count];
            for (int i = 0; i < pieces.Count; i++)
            {
                offsets[i] = pieces[i].ObjectOffset;
                lengths[i] = pieces[i].Length;
                extents[i] = pieces[i].ExtentId;
                extentOffsets[i] = pieces[i].ExtentOffset;
                crcs[i] = pieces[i].Crc32c.HasValue ? unchecked((int)pieces[i].Crc32c!.Value) : null;
            }
            cmd.Parameters.AddWithValue("vid", versionRowId);
            cmd.Parameters.Add(new NpgsqlParameter("o", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = offsets });
            cmd.Parameters.Add(new NpgsqlParameter("l", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = lengths });
            cmd.Parameters.Add(new NpgsqlParameter("e", NpgsqlDbType.Array | NpgsqlDbType.Varchar) { Value = extents });
            cmd.Parameters.Add(new NpgsqlParameter("eo", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = extentOffsets });
            cmd.Parameters.Add(new NpgsqlParameter("c", NpgsqlDbType.Array | NpgsqlDbType.Integer) { Value = crcs });
        }

        /// <summary>
        /// Add the parameters of <see cref="PromoteData"/>.
        /// </summary>
        /// <param name="cmd">Command.</param>
        /// <param name="data">Data extents (their intents).</param>
        internal static void AddDataParameters(NpgsqlBatchCommand cmd, IReadOnlyList<Extent> data)
        {
            string[] ids = new string[data.Count];
            long[] sizes = new long[data.Count];
            string[] shas = new string[data.Count];
            string?[] md5s = new string?[data.Count];
            for (int i = 0; i < data.Count; i++)
            {
                ids[i] = data[i].Id;
                sizes[i] = data[i].SizeBytes;
                shas[i] = data[i].Sha256;
                md5s[i] = data[i].Md5;
            }
            cmd.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Varchar) { Value = ids });
            cmd.Parameters.Add(new NpgsqlParameter("sizes", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = sizes });
            cmd.Parameters.Add(new NpgsqlParameter("shas", NpgsqlDbType.Array | NpgsqlDbType.Varchar) { Value = shas });
            cmd.Parameters.Add(new NpgsqlParameter("md5s", NpgsqlDbType.Array | NpgsqlDbType.Varchar) { Value = md5s });
        }

        #endregion
    }
}
