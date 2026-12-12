namespace PepperX.Core.Database.Postgresql.Queries
{
    /// <summary>
    /// SQL for vector sets (D31): <c>vset_meta</c> and <c>vset_elements</c>. Common parameters: <c>@eid</c> extent id,
    /// <c>@element</c> bytea.
    /// </summary>
    internal static class VectorSetQueries
    {
        /// <summary>
        /// Take shared transaction-scoped advisory locks (the caller sorts them ascending) and then read the wall clock:
        /// readers of a vector set run concurrently with each other and exclude writers, which take the same ids
        /// exclusively. Parameter <c>@ids</c> bigint[].
        /// </summary>
        internal const string LockSharedAndClock =
            "SELECT max(l.t) FROM (SELECT pg_advisory_xact_lock_shared(u.id), clock_timestamp() AS t FROM unnest(@ids::bigint[]) WITH ORDINALITY AS u(id, n) ORDER BY u.n) l;";

        /// <summary>
        /// Read the meta row.
        /// </summary>
        internal const string ReadMeta =
            "SELECT dimensions, reduced_dimensions, quantization, projection, m, ef_construction FROM vset_meta WHERE extent_id = @eid;";

        /// <summary>
        /// Write the meta row. Parameters <c>@dims</c>, <c>@reduced</c> (nullable), <c>@quant</c>, <c>@projection</c>
        /// (nullable), <c>@m</c>, <c>@ef</c>.
        /// </summary>
        internal const string UpsertMeta =
            "INSERT INTO vset_meta (extent_id, dimensions, reduced_dimensions, quantization, projection, m, ef_construction) "
            + "VALUES (@eid, @dims, @reduced, @quant, @projection, @m, @ef) "
            + "ON CONFLICT (extent_id) DO UPDATE SET dimensions = EXCLUDED.dimensions, reduced_dimensions = EXCLUDED.reduced_dimensions, "
            + "quantization = EXCLUDED.quantization, projection = EXCLUDED.projection, m = EXCLUDED.m, ef_construction = EXCLUDED.ef_construction;";

        /// <summary>
        /// Read every element row (any order).
        /// </summary>
        internal const string ReadElements = "SELECT element, vector, attributes FROM vset_elements WHERE extent_id = @eid;";

        /// <summary>
        /// Read every element row in element byte order.
        /// </summary>
        internal const string ReadElementsOrdered = "SELECT element, vector, attributes FROM vset_elements WHERE extent_id = @eid ORDER BY element;";

        /// <summary>
        /// Read one element row.
        /// </summary>
        internal const string ReadElement = "SELECT element, vector, attributes FROM vset_elements WHERE extent_id = @eid AND element = @element;";

        /// <summary>
        /// Membership test.
        /// </summary>
        internal const string ElementExists = "SELECT 1 FROM vset_elements WHERE extent_id = @eid AND element = @element;";

        /// <summary>
        /// Insert or replace an element row. Parameters <c>@vector</c> bytea, <c>@attributes</c> bytea (nullable).
        /// </summary>
        internal const string UpsertElement =
            "INSERT INTO vset_elements (extent_id, element, vector, attributes) VALUES (@eid, @element, @vector, @attributes) "
            + "ON CONFLICT (extent_id, element) DO UPDATE SET vector = EXCLUDED.vector, attributes = EXCLUDED.attributes;";

        /// <summary>
        /// Delete an element row, returning its byte total (element, vector, attributes).
        /// </summary>
        internal const string DeleteElement =
            "DELETE FROM vset_elements WHERE extent_id = @eid AND element = @element "
            + "RETURNING octet_length(element)::bigint + octet_length(vector)::bigint + coalesce(octet_length(attributes), 0)::bigint;";

        /// <summary>
        /// Replace an element's attributes (<c>@attributes</c>, null to remove), returning the old attribute length
        /// (0 when none). No row when the element is missing.
        /// </summary>
        internal const string SetAttributes =
            "WITH old AS MATERIALIZED (SELECT coalesce(octet_length(attributes), 0)::bigint AS len FROM vset_elements WHERE extent_id = @eid AND element = @element) "
            + "UPDATE vset_elements SET attributes = @attributes FROM old WHERE extent_id = @eid AND element = @element RETURNING old.len;";

        /// <summary>
        /// Elements in byte order between optional bounds. Parameters <c>@start</c> and <c>@end</c> bytea (null for
        /// <c>-</c> and <c>+</c>), <c>@sinc</c> and <c>@einc</c> boolean, <c>@limit</c> bigint (null for no limit).
        /// </summary>
        internal const string Range =
            "SELECT element FROM vset_elements WHERE extent_id = @eid "
            + "AND (@start::bytea IS NULL OR element > @start::bytea OR (@sinc AND element = @start::bytea)) "
            + "AND (@end::bytea IS NULL OR element < @end::bytea OR (@einc AND element = @end::bytea)) "
            + "ORDER BY element LIMIT @limit;";

        /// <summary>
        /// Copy a vector set's meta row and elements to another extent (a noncurrent version, D10). Parameters
        /// <c>@src</c>, <c>@dst</c>.
        /// </summary>
        internal const string Copy =
            "INSERT INTO vset_meta (extent_id, dimensions, reduced_dimensions, quantization, projection, m, ef_construction) " +
            "SELECT @dst, dimensions, reduced_dimensions, quantization, projection, m, ef_construction FROM vset_meta WHERE extent_id = @src; " +
            "INSERT INTO vset_elements (extent_id, element, vector, attributes) SELECT @dst, element, vector, attributes FROM vset_elements WHERE extent_id = @src;";

        /// <summary>
        /// Binary COPY target for bulk insert of element rows.
        /// </summary>
        internal const string CopyIn = "COPY vset_elements (extent_id, element, vector, attributes) FROM STDIN (FORMAT BINARY)";
    }
}
