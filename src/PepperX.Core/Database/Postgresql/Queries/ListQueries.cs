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

        /// <summary>
        /// Insert a run of elements at given positions. Parameters <c>@positions</c> bigint[], <c>@values</c> bytea[]
        /// (same length).
        /// </summary>
        internal const string InsertRun =
            "INSERT INTO list_items (extent_id, position, value) SELECT @eid, u.p, u.v FROM unnest(@positions::bigint[], @values::bytea[]) AS u(p, v);";

        /// <summary>
        /// Delete up to <c>@limit</c> elements from the head and return them (in no particular order).
        /// </summary>
        internal const string PopFromHead =
            "DELETE FROM list_items WHERE extent_id = @eid AND position IN " +
            "(SELECT position FROM list_items WHERE extent_id = @eid ORDER BY position ASC LIMIT @limit) RETURNING position, value;";

        /// <summary>
        /// Delete up to <c>@limit</c> elements from the tail and return them (in no particular order).
        /// </summary>
        internal const string PopFromTail =
            "DELETE FROM list_items WHERE extent_id = @eid AND position IN " +
            "(SELECT position FROM list_items WHERE extent_id = @eid ORDER BY position DESC LIMIT @limit) RETURNING position, value;";

        /// <summary>
        /// Position of the first element (from the head) equal to <c>@value</c>.
        /// </summary>
        internal const string FirstPositionOf = "SELECT position FROM list_items WHERE extent_id = @eid AND value = @value ORDER BY position ASC LIMIT 1;";

        /// <summary>
        /// Delete the first <c>@limit</c> elements equal to <c>@value</c> walking from the head (all when null);
        /// returns the count and bytes removed.
        /// </summary>
        internal const string RemoveFromHead =
            "WITH d AS (DELETE FROM list_items WHERE extent_id = @eid AND position IN " +
            "(SELECT position FROM list_items WHERE extent_id = @eid AND value = @value ORDER BY position ASC LIMIT @limit) " +
            "RETURNING octet_length(value) AS b) SELECT count(*), COALESCE(sum(b), 0)::bigint FROM d;";

        /// <summary>
        /// Delete the first <c>@limit</c> elements equal to <c>@value</c> walking from the tail; returns the count and
        /// bytes removed.
        /// </summary>
        internal const string RemoveFromTail =
            "WITH d AS (DELETE FROM list_items WHERE extent_id = @eid AND position IN " +
            "(SELECT position FROM list_items WHERE extent_id = @eid AND value = @value ORDER BY position DESC LIMIT @limit) " +
            "RETURNING octet_length(value) AS b) SELECT count(*), COALESCE(sum(b), 0)::bigint FROM d;";

        /// <summary>
        /// Delete every element outside the positions <c>@lo</c> to <c>@hi</c> (inclusive); returns the count and
        /// bytes removed.
        /// </summary>
        internal const string DeleteOutside =
            "WITH d AS (DELETE FROM list_items WHERE extent_id = @eid AND (position < @lo OR position > @hi) " +
            "RETURNING octet_length(value) AS b) SELECT count(*), COALESCE(sum(b), 0)::bigint FROM d;";

        /// <summary>
        /// Zero-based indexes (counted from the head) of elements equal to <c>@value</c> among the first
        /// <c>@maxlen</c> elements (all when null), skipping <c>@skip</c> matches and returning at most
        /// <c>@limit</c> (all when null).
        /// </summary>
        internal const string MatchesFromHead =
            "SELECT s.i FROM (SELECT value, row_number() OVER (ORDER BY position ASC) - 1 AS i FROM list_items WHERE extent_id = @eid " +
            "ORDER BY position ASC LIMIT @maxlen) s WHERE s.value = @value ORDER BY s.i OFFSET @skip LIMIT @limit;";

        /// <summary>
        /// As <see cref="MatchesFromHead"/>, walking from the tail; the indexes are counted from the tail.
        /// </summary>
        internal const string MatchesFromTail =
            "SELECT s.i FROM (SELECT value, row_number() OVER (ORDER BY position DESC) - 1 AS i FROM list_items WHERE extent_id = @eid " +
            "ORDER BY position DESC LIMIT @maxlen) s WHERE s.value = @value ORDER BY s.i OFFSET @skip LIMIT @limit;";
    }
}
