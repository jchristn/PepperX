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
    }
}
