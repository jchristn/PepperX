namespace PepperX.Core.Database.Postgresql.Queries
{
    /// <summary>
    /// SQL for the sweeper's removal of expired keys of unversioned containers: pick candidates, then claim those whose
    /// key lock is free. The lock IDs come from <see cref="PepperX.Core.DataTypes.KeyLockOrder"/>, which PostgreSQL cannot
    /// compute, hence two statements.
    /// </summary>
    internal static class ExpirySweepQueries
    {
        private const string _Expired =
            "e.state = 'Active' AND e.expires_utc IS NOT NULL AND e.expires_utc <= now() " +
            "AND NOT EXISTS (SELECT 1 FROM containers vc WHERE vc.id = e.container_id AND vc.versioning_state <> 'Unversioned')";

        /// <summary>
        /// Expired active rows, oldest expiry first, after a position. Parameters <c>@after</c> timestamptz or null,
        /// <c>@afterid</c> varchar, <c>@limit</c> int. Returns ID, container ID, key, expiry.
        /// </summary>
        internal const string Candidates =
            "SELECT e.id, e.container_id, pepperx_key_now(e.container_id, e.object_id, e.object_key), e.expires_utc FROM extents e WHERE " + _Expired +
            " AND (@after::timestamptz IS NULL OR (e.expires_utc, e.id) > (@after, @afterid)) ORDER BY e.expires_utc ASC, e.id ASC LIMIT @limit;";

        /// <summary>
        /// Tombstone the candidates whose key lock is free and release their container counters, in one statement. A key a
        /// command, a batch, or a script holds is skipped, and so is a row another session has locked. A row that changed
        /// after the statement began is checked again as it is now, so a key made persistent meanwhile stays. The claimed
        /// rows' column list, prefixed with <c>e.</c>, goes between this and <see cref="ClaimEnd"/>. Parameters <c>@ids</c>
        /// varchar[], <c>@locks</c> bigint[]. The claimed rows name each key as it is now (<c>c.k</c>, F25: a stored key under a moved
        /// folder is mapped through the entry tree before the tombstone removes the name).
        /// </summary>
        internal const string ClaimStart =
            "WITH held AS MATERIALIZED (" +
            "  SELECT u.id FROM unnest(@ids::varchar[], @locks::bigint[]) AS u(id, lock) WHERE pg_try_advisory_xact_lock(u.lock)" +
            "), candidates AS (" +
            "  SELECT e.id, pepperx_key_now(e.container_id, e.object_id, e.object_key) AS k FROM extents e JOIN held h ON h.id = e.id WHERE " + _Expired + " FOR UPDATE OF e SKIP LOCKED" +
            "), claimed AS (" +
            "  UPDATE extents e SET state = 'Deleting', version = e.version + 1, last_update_utc = now() FROM candidates c " +
            "  WHERE e.id = c.id AND e.state = 'Active' RETURNING ";

        /// <summary>
        /// The end of <see cref="ClaimStart"/>.
        /// </summary>
        internal const string ClaimEnd =
            "), adjusted AS (" +
            ContainerCounterQueries.Insert + "SELECT container_id, " + ContainerCounterQueries.Slot + ", -COUNT(*), -COALESCE(SUM(size_bytes), 0)::bigint, 0, 0, 0, now() FROM claimed GROUP BY container_id" +
            ContainerCounterQueries.Merge + " RETURNING 1" +
            ") SELECT * FROM claimed;";
    }
}
