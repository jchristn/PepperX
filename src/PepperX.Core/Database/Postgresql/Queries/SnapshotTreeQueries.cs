namespace PepperX.Core.Database.Postgresql.Queries
{
    /// <summary>
    /// SQL over <c>snapshot_folders</c>, and over <c>snapshot_entries</c> as a tree (archive/FILE_PROTOCOLS_PLAN.md FP25).
    /// </summary>
    internal static class SnapshotTreeQueries
    {
        /// <summary>
        /// Every folder of a container with its path, the root first, in the transaction of a capture. Parameter <c>@cid</c>.
        /// </summary>
        internal const string CaptureFolders =
            "WITH RECURSIVE t(object_id, path, is_root) AS (" +
            "SELECT c.root_object_id, ''::bytea, true FROM containers c WHERE c.id = @cid AND c.root_object_id IS NOT NULL " +
            "UNION ALL SELECT e.object_id, CASE WHEN t.is_root THEN e.name ELSE t.path || '\\x2f'::bytea || e.name END, false " +
            "FROM t JOIN entries e ON e.container_id = @cid AND e.parent_id = t.object_id AND e.kind = 2 AND NOT e.is_marker) " +
            "SELECT t.object_id, t.path, r.mode, r.uid, r.gid, r.modified_utc FROM t LEFT JOIN fs_root_attributes r ON t.is_root AND r.container_id = @cid;";

        /// <summary>
        /// Enter folders of a snapshot.
        /// </summary>
        internal const string InsertFolders =
            "INSERT INTO snapshot_folders (snapshot_id, object_id, path, mode, uid, gid, modified_utc) " +
            "SELECT @sid, f.o, f.p, f.m, f.u, f.g, f.t FROM unnest(@oids::bigint[], @paths::bytea[], @modes::integer[], @uids::bigint[], @gids::bigint[], @times::timestamptz[]) AS f(o, p, m, u, g, t) " +
            "ON CONFLICT DO NOTHING;";

        /// <summary>
        /// Drop the folders of a snapshot. Parameter <c>@id</c>.
        /// </summary>
        internal const string DeleteFolders = "DELETE FROM snapshot_folders WHERE snapshot_id = @id;";

        /// <summary>
        /// The root folder's object ID of a container that exists. Parameter <c>@cid</c>.
        /// </summary>
        internal const string RootOf = "SELECT root_object_id FROM containers WHERE id = @cid;";

        /// <summary>
        /// Current entries from a key on, in key order.
        /// </summary>
        internal const string CurrentFrom =
            "SELECT record::text FROM snapshot_entries WHERE snapshot_id = @sid AND state = 'Active' AND object_key >= @lo AND (@hi::bytea IS NULL OR object_key < @hi) ORDER BY object_key LIMIT @limit;";

        /// <summary>
        /// Current entries by the hash of their key.
        /// </summary>
        internal const string CurrentByHash =
            "SELECT record::text FROM snapshot_entries WHERE snapshot_id = @sid AND state = 'Active' AND substring(sha256(object_key) FROM 1 FOR 16) BETWEEN @lo AND @hi LIMIT 2;";

        /// <summary>
        /// The snapshots of a container that hold a folder. Parameters <c>@cid</c>, <c>@oid</c>. After the snapshot's own columns.
        /// </summary>
        internal const string FoldersWhere =
            ", (SELECT f.path FROM snapshot_folders f WHERE f.snapshot_id = snapshots.id AND f.object_id = @oid) AS folder_path FROM snapshots " +
            "WHERE container_id = @cid AND state = 'Ready' AND EXISTS (SELECT 1 FROM snapshot_folders f WHERE f.snapshot_id = snapshots.id AND f.object_id = @oid) ORDER BY id DESC;";

        /// <summary>
        /// The root folder of a snapshot. Parameter <c>@sid</c>.
        /// </summary>
        internal const string RootFolder = "SELECT mode, uid, gid, modified_utc FROM snapshot_folders WHERE snapshot_id = @sid AND path = ''::bytea;";
    }
}
