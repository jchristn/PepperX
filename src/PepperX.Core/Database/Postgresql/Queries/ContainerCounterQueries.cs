namespace PepperX.Core.Database.Postgresql.Queries
{
    /// <summary>
    /// SQL over <c>container_counters</c> (migration 10). A container's counters used to be columns of its row alone, so
    /// every write that created, removed, or resized an object updated that one row and kept it locked until its commit was
    /// on disk: all writers of a container, on every node, took turns. The changes now go to one of <see cref="Slots"/> rows
    /// per container, picked by the PostgreSQL session, and a counter is the container's column plus the sum of its slots.
    /// The change is still part of the write's transaction, so the counters stay exact. One slot may be negative.
    /// </summary>
    internal static class ContainerCounterQueries
    {
        /// <summary>
        /// Counter rows per container. Two concurrent sessions share a slot about once in this many pairs.
        /// </summary>
        internal const string Slots = "64";

        /// <summary>
        /// Start of an insert of counter changes; followed by a SELECT of the container ID, <see cref="Slot"/>, the five
        /// deltas (objects, bytes, noncurrent versions, noncurrent bytes, delete markers), and now(), then <see cref="Merge"/>.
        /// </summary>
        internal const string Insert =
            "INSERT INTO container_counters AS k (container_id, slot, object_count, total_bytes, noncurrent_version_count, noncurrent_bytes, delete_marker_count, last_update_utc) ";

        /// <summary>
        /// The session's slot.
        /// </summary>
        internal const string Slot = "pg_backend_pid() % " + Slots;

        /// <summary>
        /// End of an insert of counter changes: add them to the slot's row when there is one.
        /// </summary>
        internal const string Merge =
            " ON CONFLICT (container_id, slot) DO UPDATE SET object_count = k.object_count + EXCLUDED.object_count, total_bytes = k.total_bytes + EXCLUDED.total_bytes, " +
            "noncurrent_version_count = k.noncurrent_version_count + EXCLUDED.noncurrent_version_count, noncurrent_bytes = k.noncurrent_bytes + EXCLUDED.noncurrent_bytes, " +
            "delete_marker_count = k.delete_marker_count + EXCLUDED.delete_marker_count, last_update_utc = EXCLUDED.last_update_utc";

        /// <summary>
        /// Change a container's object count and bytes; nothing when the container does not exist. Parameters <c>@cid</c>,
        /// <c>@od</c>, <c>@bd</c>.
        /// </summary>
        internal const string Adjust = Insert + "SELECT c.id, " + Slot + ", @od, @bd, 0, 0, 0, now() FROM containers c WHERE c.id = @cid" + Merge + ";";

        /// <summary>
        /// Change a container's versioning counters; nothing when the container does not exist. Parameters <c>@cid</c>,
        /// <c>@nvd</c>, <c>@nbd</c>, <c>@dmd</c>.
        /// </summary>
        internal const string AdjustVersions = Insert + "SELECT c.id, " + Slot + ", 0, 0, @nvd, @nbd, @dmd, now() FROM containers c WHERE c.id = @cid" + Merge + ";";

        /// <summary>
        /// The counters as columns of a query on <c>containers</c> (not aliased), under the names of its own columns.
        /// </summary>
        internal const string Columns =
            "(containers.object_count + COALESCE((SELECT sum(k.object_count) FROM container_counters k WHERE k.container_id = containers.id), 0))::bigint AS object_count, " +
            "(containers.total_bytes + COALESCE((SELECT sum(k.total_bytes) FROM container_counters k WHERE k.container_id = containers.id), 0))::bigint AS total_bytes, " +
            "(containers.noncurrent_version_count + COALESCE((SELECT sum(k.noncurrent_version_count) FROM container_counters k WHERE k.container_id = containers.id), 0))::bigint AS noncurrent_version_count, " +
            "(containers.noncurrent_bytes + COALESCE((SELECT sum(k.noncurrent_bytes) FROM container_counters k WHERE k.container_id = containers.id), 0))::bigint AS noncurrent_bytes, " +
            "(containers.delete_marker_count + COALESCE((SELECT sum(k.delete_marker_count) FROM container_counters k WHERE k.container_id = containers.id), 0))::bigint AS delete_marker_count";

        /// <summary>
        /// The time of a container's last change, its own or a counter's, as a column of a query on <c>containers</c>.
        /// </summary>
        internal const string LastUpdate =
            "GREATEST(containers.last_update_utc, (SELECT max(k.last_update_utc) FROM container_counters k WHERE k.container_id = containers.id)) AS last_update_utc";
    }
}
