namespace PepperX.Core.Database.Postgresql.Queries
{
    /// <summary>
    /// SQL for <c>set_members</c>. Common parameters: <c>@eid</c> extent id, <c>@member</c> bytea.
    /// </summary>
    internal static class SetQueries
    {
        /// <summary>
        /// Membership test.
        /// </summary>
        internal const string Contains = "SELECT 1 FROM set_members WHERE extent_id = @eid AND member = @member;";

        /// <summary>
        /// Add a member if absent. Returns one row when added.
        /// </summary>
        internal const string Add = "INSERT INTO set_members (extent_id, member) VALUES (@eid, @member) ON CONFLICT (extent_id, member) DO NOTHING RETURNING 1;";

        /// <summary>
        /// Remove a member. Returns one row when removed.
        /// </summary>
        internal const string Remove = "DELETE FROM set_members WHERE extent_id = @eid AND member = @member RETURNING 1;";

        /// <summary>
        /// Count members.
        /// </summary>
        internal const string Count = "SELECT count(*) FROM set_members WHERE extent_id = @eid;";

        /// <summary>
        /// Read every member in byte order.
        /// </summary>
        internal const string ReadAll = "SELECT member FROM set_members WHERE extent_id = @eid ORDER BY member;";

        /// <summary>
        /// Binary COPY target for bulk insert.
        /// </summary>
        internal const string CopyIn = "COPY set_members (extent_id, member) FROM STDIN (FORMAT BINARY)";

        /// <summary>
        /// Add several members (duplicates and existing members ignored); returns the count and bytes added.
        /// Parameter <c>@members</c> bytea[].
        /// </summary>
        internal const string AddMany =
            "WITH ins AS (INSERT INTO set_members (extent_id, member) SELECT DISTINCT @eid, u.m FROM unnest(@members::bytea[]) AS u(m) " +
            "ON CONFLICT (extent_id, member) DO NOTHING RETURNING octet_length(member) AS b) SELECT count(*), COALESCE(sum(b), 0)::bigint FROM ins;";

        /// <summary>
        /// Remove several members; returns the count and bytes removed. Parameter <c>@members</c> bytea[].
        /// </summary>
        internal const string RemoveMany =
            "WITH d AS (DELETE FROM set_members WHERE extent_id = @eid AND member = ANY(@members::bytea[]) RETURNING octet_length(member) AS b) " +
            "SELECT count(*), COALESCE(sum(b), 0)::bigint FROM d;";

        /// <summary>
        /// The members of <c>@members</c> (bytea[]) present in a set.
        /// </summary>
        internal const string ContainsMany = "SELECT member FROM set_members WHERE extent_id = @eid AND member = ANY(@members::bytea[]);";

        /// <summary>
        /// Delete up to <c>@limit</c> members chosen uniformly at random and return them.
        /// </summary>
        internal const string PopRandom =
            "DELETE FROM set_members WHERE extent_id = @eid AND member IN " +
            "(SELECT member FROM set_members WHERE extent_id = @eid ORDER BY random() LIMIT @limit) RETURNING member;";

        /// <summary>
        /// Up to <c>@limit</c> distinct members chosen uniformly at random.
        /// </summary>
        internal const string RandomDistinct = "SELECT member FROM set_members WHERE extent_id = @eid ORDER BY random() LIMIT @limit;";

        /// <summary>
        /// The members at zero-based indexes <c>@indexes</c> (bigint[]) of the byte-ordered set, with their index.
        /// </summary>
        internal const string AtIndexes =
            "SELECT s.i, s.member FROM (SELECT member, row_number() OVER (ORDER BY member) - 1 AS i FROM set_members WHERE extent_id = @eid) s " +
            "WHERE s.i = ANY(@indexes::bigint[]);";

        /// <summary>
        /// The 32-bit scan hash of a member.
        /// </summary>
        internal const string ScanHash = "(hashtext(encode(member, 'hex'))::bigint & 4294967295)";

        /// <summary>
        /// One page of a member scan in hash order: members whose scan hash is at least <c>@from</c>, ordered by
        /// hash then member, at most <c>@limit</c>. Returns member and hash.
        /// </summary>
        internal const string ScanPage =
            "SELECT member, " + ScanHash + " AS h FROM set_members WHERE extent_id = @eid AND " + ScanHash + " >= @from ORDER BY h, member LIMIT @limit;";

        /// <summary>
        /// Every member sharing one scan hash <c>@h</c>.
        /// </summary>
        internal const string ScanAtHash = "SELECT member FROM set_members WHERE extent_id = @eid AND " + ScanHash + " = @h ORDER BY member;";
    }
}
