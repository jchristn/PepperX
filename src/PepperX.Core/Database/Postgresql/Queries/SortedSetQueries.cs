namespace PepperX.Core.Database.Postgresql.Queries
{
    /// <summary>
    /// SQL for <c>zset_members</c>. Order is (score, member), member compared bytewise as Redis does, served by
    /// the <c>ix_zset_order</c> index. Rank is a count over that index: O(rank), not Redis's O(log n) (§3.4).
    /// Common parameters: <c>@eid</c> extent id, <c>@member</c> bytea, <c>@score</c> double precision.
    /// </summary>
    internal static class SortedSetQueries
    {
        /// <summary>
        /// Read a member's score.
        /// </summary>
        internal const string Score = "SELECT score FROM zset_members WHERE extent_id = @eid AND member = @member;";

        /// <summary>
        /// Insert or rescore a member. Returns the previous score (NULL when the member is new).
        /// </summary>
        internal const string Upsert =
            "WITH prior AS MATERIALIZED (SELECT score FROM zset_members WHERE extent_id = @eid AND member = @member) " +
            "INSERT INTO zset_members (extent_id, member, score) VALUES (@eid, @member, @score) " +
            "ON CONFLICT (extent_id, member) DO UPDATE SET score = EXCLUDED.score " +
            "RETURNING (SELECT score FROM prior);";

        /// <summary>
        /// Remove a member. Returns its score.
        /// </summary>
        internal const string Remove = "DELETE FROM zset_members WHERE extent_id = @eid AND member = @member RETURNING score;";

        /// <summary>
        /// Zero-based rank in ascending order; no row when the member is absent.
        /// </summary>
        internal const string RankAscending =
            "SELECT (SELECT count(*) FROM zset_members z WHERE z.extent_id = @eid AND (z.score, z.member) < (t.score, t.member)) " +
            "FROM zset_members t WHERE t.extent_id = @eid AND t.member = @member;";

        /// <summary>
        /// Zero-based rank in descending order; no row when the member is absent.
        /// </summary>
        internal const string RankDescending =
            "SELECT (SELECT count(*) FROM zset_members z WHERE z.extent_id = @eid AND (z.score, z.member) > (t.score, t.member)) " +
            "FROM zset_members t WHERE t.extent_id = @eid AND t.member = @member;";

        /// <summary>
        /// Members by ascending rank. Parameters <c>@offset</c> and <c>@limit</c> bigint.
        /// </summary>
        internal const string RangeAscending = "SELECT member, score FROM zset_members WHERE extent_id = @eid ORDER BY score ASC, member ASC OFFSET @offset LIMIT @limit;";

        /// <summary>
        /// Members by descending rank. Parameters <c>@offset</c> and <c>@limit</c> bigint.
        /// </summary>
        internal const string RangeDescending = "SELECT member, score FROM zset_members WHERE extent_id = @eid ORDER BY score DESC, member DESC OFFSET @offset LIMIT @limit;";

        /// <summary>
        /// Count members.
        /// </summary>
        internal const string Count = "SELECT count(*) FROM zset_members WHERE extent_id = @eid;";

        /// <summary>
        /// Read every member in (score, member) order.
        /// </summary>
        internal const string ReadAll = "SELECT member, score FROM zset_members WHERE extent_id = @eid ORDER BY score ASC, member ASC;";

        /// <summary>
        /// Binary COPY target for bulk insert.
        /// </summary>
        internal const string CopyIn = "COPY zset_members (extent_id, member, score) FROM STDIN (FORMAT BINARY)";
    }
}
