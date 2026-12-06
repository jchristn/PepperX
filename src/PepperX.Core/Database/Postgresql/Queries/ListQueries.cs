namespace PepperX.Core.Database.Postgresql.Queries
{
    /// <summary>
    /// SQL for <c>list_items</c>. Elements are ordered by a sparse <c>position</c> (see §3.4: pushes take the
    /// end position plus or minus a gap, inserts take a midpoint, and an exhausted gap renumbers the list).
    /// Common parameters: <c>@eid</c> extent id, <c>@pos</c> bigint, <c>@value</c> bytea.
    /// </summary>
    internal static class ListQueries
    {
        /// <summary>
        /// Element count and the lowest and highest positions (NULL when empty).
        /// </summary>
        internal const string Bounds = "SELECT count(*), min(position), max(position) FROM list_items WHERE extent_id = @eid;";

        /// <summary>
        /// Insert an element at a position.
        /// </summary>
        internal const string Insert = "INSERT INTO list_items (extent_id, position, value) VALUES (@eid, @pos, @value);";

        /// <summary>
        /// Read the element at a zero-based index from the head. Parameter <c>@offset</c> bigint.
        /// </summary>
        internal const string AtIndexFromHead = "SELECT position, value FROM list_items WHERE extent_id = @eid ORDER BY position ASC OFFSET @offset LIMIT 1;";

        /// <summary>
        /// Read the element at a zero-based index from the tail. Parameter <c>@offset</c> bigint.
        /// </summary>
        internal const string AtIndexFromTail = "SELECT position, value FROM list_items WHERE extent_id = @eid ORDER BY position DESC OFFSET @offset LIMIT 1;";

        /// <summary>
        /// Read a run of elements from the head. Parameters <c>@offset</c> and <c>@limit</c> bigint.
        /// </summary>
        internal const string RangeFromHead = "SELECT position, value FROM list_items WHERE extent_id = @eid ORDER BY position ASC OFFSET @offset LIMIT @limit;";

        /// <summary>
        /// Read a run of elements from the tail. Parameters <c>@offset</c> and <c>@limit</c> bigint.
        /// </summary>
        internal const string RangeFromTail = "SELECT position, value FROM list_items WHERE extent_id = @eid ORDER BY position DESC OFFSET @offset LIMIT @limit;";

        /// <summary>
        /// Read the nearest element strictly after a position (NULL position when none).
        /// </summary>
        internal const string Next = "SELECT position, value FROM list_items WHERE extent_id = @eid AND position > @pos ORDER BY position ASC LIMIT 1;";

        /// <summary>
        /// Read the nearest element strictly before a position.
        /// </summary>
        internal const string Previous = "SELECT position, value FROM list_items WHERE extent_id = @eid AND position < @pos ORDER BY position DESC LIMIT 1;";

        /// <summary>
        /// Overwrite the element at a position. Returns the previous value's length.
        /// </summary>
        internal const string SetValue =
            "WITH prior AS MATERIALIZED (SELECT octet_length(value) AS bytes FROM list_items WHERE extent_id = @eid AND position = @pos) " +
            "UPDATE list_items l SET value = @value FROM prior WHERE l.extent_id = @eid AND l.position = @pos RETURNING prior.bytes;";

        /// <summary>
        /// Delete the element at a position. Returns its value.
        /// </summary>
        internal const string DeleteAt = "DELETE FROM list_items WHERE extent_id = @eid AND position = @pos RETURNING value;";

        /// <summary>
        /// Read every element in order.
        /// </summary>
        internal const string ReadAll = "SELECT value FROM list_items WHERE extent_id = @eid ORDER BY position ASC;";

        /// <summary>
        /// Renumbering, step 1: move every position by <c>@shift</c>, a constant chosen so the moved range lies
        /// wholly outside both the current range and the target range. Row-at-a-time unique checks therefore
        /// never see a collision.
        /// </summary>
        internal const string RenumberShift = "UPDATE list_items SET position = position + @shift WHERE extent_id = @eid;";

        /// <summary>
        /// Renumbering, step 2: assign <c>@start + i * @gap</c> to the i-th element in order.
        /// </summary>
        internal const string RenumberAssign =
            "UPDATE list_items l SET position = @start + (o.rn - 1) * @gap " +
            "FROM (SELECT position, row_number() OVER (ORDER BY position) AS rn FROM list_items WHERE extent_id = @eid) o " +
            "WHERE l.extent_id = @eid AND l.position = o.position;";

        /// <summary>
        /// Binary COPY target for bulk insert.
        /// </summary>
        internal const string CopyIn = "COPY list_items (extent_id, position, value) FROM STDIN (FORMAT BINARY)";
    }
}
