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

        /// <summary>
        /// Score-range predicate: <c>@min</c> and <c>@max</c> double precision (infinities allowed), <c>@minx</c> and
        /// <c>@maxx</c> boolean (exclusive bounds). The inclusive part is an index range on (extent_id, score).
        /// </summary>
        internal const string ScoreFilter = "score >= @min AND score <= @max AND (NOT @minx OR score <> @min) AND (NOT @maxx OR score <> @max)";

        /// <summary>
        /// Lex-range predicate: <c>@lmin</c> and <c>@lmax</c> bytea or null for an infinite bound, <c>@lminx</c> and
        /// <c>@lmaxx</c> boolean (exclusive bounds; false with a null bound).
        /// </summary>
        internal const string LexFilter =
            "(@lmin::bytea IS NULL OR member >= @lmin) AND (@lmax::bytea IS NULL OR member <= @lmax) AND (NOT @lminx OR member <> @lmin) AND (NOT @lmaxx OR member <> @lmax)";

        /// <summary>
        /// Count members in a score range (<see cref="ScoreFilter"/>).
        /// </summary>
        internal const string CountByScore = "SELECT count(*) FROM zset_members WHERE extent_id = @eid AND " + ScoreFilter + ";";

        /// <summary>
        /// Count members in a lex range (<see cref="LexFilter"/>).
        /// </summary>
        internal const string CountByLex = "SELECT count(*) FROM zset_members WHERE extent_id = @eid AND " + LexFilter + ";";

        /// <summary>
        /// Members in a score range, lowest first, skipping <c>@offset</c> and returning at most <c>@limit</c> (bigint,
        /// null for all).
        /// </summary>
        internal const string RangeByScoreAscending =
            "SELECT member, score FROM zset_members WHERE extent_id = @eid AND " + ScoreFilter + " ORDER BY score ASC, member ASC OFFSET @offset LIMIT @limit;";

        /// <summary>
        /// Members in a score range, highest first, with <c>@offset</c> and <c>@limit</c>.
        /// </summary>
        internal const string RangeByScoreDescending =
            "SELECT member, score FROM zset_members WHERE extent_id = @eid AND " + ScoreFilter + " ORDER BY score DESC, member DESC OFFSET @offset LIMIT @limit;";

        /// <summary>
        /// Members in a lex range in (score, member) order, with <c>@offset</c> and <c>@limit</c>.
        /// </summary>
        internal const string RangeByLexAscending =
            "SELECT member, score FROM zset_members WHERE extent_id = @eid AND " + LexFilter + " ORDER BY score ASC, member ASC OFFSET @offset LIMIT @limit;";

        /// <summary>
        /// Members in a lex range in reverse (score, member) order, with <c>@offset</c> and <c>@limit</c>.
        /// </summary>
        internal const string RangeByLexDescending =
            "SELECT member, score FROM zset_members WHERE extent_id = @eid AND " + LexFilter + " ORDER BY score DESC, member DESC OFFSET @offset LIMIT @limit;";

        /// <summary>
        /// Delete the members in a score range. Returns the count and the member bytes removed.
        /// </summary>
        internal const string RemoveByScore =
            "WITH d AS (DELETE FROM zset_members WHERE extent_id = @eid AND " + ScoreFilter + " RETURNING member) " +
            "SELECT count(*), COALESCE(sum(octet_length(member) + 8), 0) FROM d;";

        /// <summary>
        /// Delete the members in a lex range. Returns the count and the member bytes removed.
        /// </summary>
        internal const string RemoveByLex =
            "WITH d AS (DELETE FROM zset_members WHERE extent_id = @eid AND " + LexFilter + " RETURNING member) " +
            "SELECT count(*), COALESCE(sum(octet_length(member) + 8), 0) FROM d;";

        /// <summary>
        /// Delete the members at ranks <c>@offset</c> to <c>@offset + @limit - 1</c> (lowest first). Returns the count
        /// and the member bytes removed.
        /// </summary>
        internal const string RemoveByRank =
            "WITH d AS (DELETE FROM zset_members WHERE extent_id = @eid AND member IN " +
            "(SELECT member FROM zset_members WHERE extent_id = @eid ORDER BY score ASC, member ASC OFFSET @offset LIMIT @limit) RETURNING member) " +
            "SELECT count(*), COALESCE(sum(octet_length(member) + 8), 0) FROM d;";

        /// <summary>
        /// Delete and return the <c>@limit</c> lowest members (in no particular order).
        /// </summary>
        internal const string PopMin =
            "DELETE FROM zset_members WHERE extent_id = @eid AND member IN " +
            "(SELECT member FROM zset_members WHERE extent_id = @eid ORDER BY score ASC, member ASC LIMIT @limit) RETURNING member, score;";

        /// <summary>
        /// Delete and return the <c>@limit</c> highest members (in no particular order).
        /// </summary>
        internal const string PopMax =
            "DELETE FROM zset_members WHERE extent_id = @eid AND member IN " +
            "(SELECT member FROM zset_members WHERE extent_id = @eid ORDER BY score DESC, member DESC LIMIT @limit) RETURNING member, score;";

        /// <summary>
        /// Up to <c>@limit</c> distinct members in random order.
        /// </summary>
        internal const string RandomDistinct = "SELECT member, score FROM zset_members WHERE extent_id = @eid ORDER BY random() LIMIT @limit;";

        /// <summary>
        /// The 32-bit scan hash of a member (the first four bytes of its MD5).
        /// </summary>
        internal const string ScanHash = "('x' || substr(md5(member), 1, 8))::bit(32)::bigint";

        /// <summary>
        /// One page of a member scan in hash order: members whose scan hash is at least <c>@from</c> (bigint), ordered
        /// by hash then member, at most <c>@limit</c>. Returns member, score, and hash.
        /// </summary>
        internal const string ScanPage =
            "SELECT member, score, h FROM (SELECT member, score, " + ScanHash + " AS h FROM zset_members WHERE extent_id = @eid) z " +
            "WHERE h >= @from ORDER BY h, member LIMIT @limit;";

        /// <summary>
        /// Every member sharing one scan hash <c>@h</c>, ordered by member. Returns member, score, and hash.
        /// </summary>
        internal const string ScanAtHash =
            "SELECT member, score, h FROM (SELECT member, score, " + ScanHash + " AS h FROM zset_members WHERE extent_id = @eid) z " +
            "WHERE h = @h ORDER BY member;";
    }
}
