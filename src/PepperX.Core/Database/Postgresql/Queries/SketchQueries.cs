namespace PepperX.Core.Database.Postgresql.Queries
{
    /// <summary>
    /// SQL over the probabilistic tables of migration 7 (D29): <c>sketch_meta</c> (kind, parameters and counters as
    /// JSON, page size, image length) and <c>sketch_pages</c> (the sketch image in pages, rewritten page by page).
    /// Common parameter: <c>@id</c> extent id.
    /// </summary>
    internal static class SketchQueries
    {
        /// <summary>
        /// A sketch's header: kind, parameters, counters, page size, and image length.
        /// </summary>
        internal const string ReadMeta =
            "SELECT kind, parameters::text, counters::text, page_size_bytes, total_bytes FROM sketch_meta WHERE extent_id = @id;";

        /// <summary>
        /// Every page of a sketch.
        /// </summary>
        internal const string ReadPages =
            "SELECT page_number, page FROM sketch_pages WHERE extent_id = @id;";

        /// <summary>
        /// Some pages of a sketch. Parameter <c>@nums</c> integer[].
        /// </summary>
        internal const string ReadSomePages =
            "SELECT page_number, page FROM sketch_pages WHERE extent_id = @id AND page_number = ANY(@nums);";

        /// <summary>
        /// Insert or rewrite a sketch's header. Parameters <c>@kind</c> smallint, <c>@p</c> and <c>@c</c> JSON text,
        /// <c>@ps</c> integer page size, <c>@tb</c> bigint image length.
        /// </summary>
        internal const string UpsertMeta =
            "INSERT INTO sketch_meta (extent_id, kind, parameters, counters, page_size_bytes, total_bytes) " +
            "VALUES (@id, @kind, @p::jsonb, @c::jsonb, @ps, @tb) " +
            "ON CONFLICT (extent_id) DO UPDATE SET kind = EXCLUDED.kind, parameters = EXCLUDED.parameters, counters = EXCLUDED.counters, " +
            "page_size_bytes = EXCLUDED.page_size_bytes, total_bytes = EXCLUDED.total_bytes;";

        /// <summary>
        /// Insert or rewrite pages. Parameters <c>@nums</c> integer[] and <c>@pages</c> bytea[] of equal length.
        /// </summary>
        internal const string UpsertPages =
            "INSERT INTO sketch_pages (extent_id, page_number, page) SELECT @id, n, p FROM unnest(@nums, @pages) AS u(n, p) " +
            "ON CONFLICT (extent_id, page_number) DO UPDATE SET page = EXCLUDED.page;";

        /// <summary>
        /// Delete the pages at or after a page number (the image shrank, or a full rewrite starts at 0). Parameter
        /// <c>@from</c> integer.
        /// </summary>
        internal const string DeletePagesFrom =
            "DELETE FROM sketch_pages WHERE extent_id = @id AND page_number >= @from;";

        /// <summary>
        /// Copy a sketch's header and pages to another extent (<c>COPY</c>). Parameters <c>@src</c>, <c>@dst</c>.
        /// </summary>
        internal const string Copy =
            "INSERT INTO sketch_meta (extent_id, kind, parameters, counters, page_size_bytes, total_bytes) " +
            "SELECT @dst, kind, parameters, counters, page_size_bytes, total_bytes FROM sketch_meta WHERE extent_id = @src; " +
            "INSERT INTO sketch_pages (extent_id, page_number, page) SELECT @dst, page_number, page FROM sketch_pages WHERE extent_id = @src;";
    }
}
