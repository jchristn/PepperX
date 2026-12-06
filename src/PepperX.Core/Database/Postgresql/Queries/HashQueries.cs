namespace PepperX.Core.Database.Postgresql.Queries
{
    /// <summary>
    /// SQL for <c>hash_fields</c>. A field whose <c>expires_utc</c> has passed is invisible (lazy expiry on the
    /// database clock) until the sweeper or a write removes it. Common parameters: <c>@eid</c> extent id,
    /// <c>@field</c> and <c>@value</c> bytea, <c>@exp</c> timestamptz or NULL.
    /// </summary>
    internal static class HashQueries
    {
        /// <summary>
        /// Predicate for a live field.
        /// </summary>
        internal const string Live = "(expires_utc IS NULL OR expires_utc > now())";

        /// <summary>
        /// Read one live field's value.
        /// </summary>
        internal const string Get = "SELECT value FROM hash_fields WHERE extent_id = @eid AND field = @field AND " + Live + ";";

        /// <summary>
        /// Insert or overwrite a field (and set or clear its expiry). Returns whether a row existed, whether it
        /// was live, and its field-plus-value byte length.
        /// </summary>
        internal const string Upsert =
            "WITH prior AS MATERIALIZED (SELECT octet_length(field) + octet_length(value) AS bytes, " + Live + " AS live FROM hash_fields WHERE extent_id = @eid AND field = @field) " +
            "INSERT INTO hash_fields (extent_id, field, value, expires_utc) VALUES (@eid, @field, @value, @exp) " +
            "ON CONFLICT (extent_id, field) DO UPDATE SET value = EXCLUDED.value, expires_utc = EXCLUDED.expires_utc " +
            "RETURNING (SELECT live FROM prior), (SELECT bytes FROM prior);";

        /// <summary>
        /// Delete a field. Returns its byte length and whether it was live.
        /// </summary>
        internal const string Delete =
            "DELETE FROM hash_fields WHERE extent_id = @eid AND field = @field RETURNING octet_length(field) + octet_length(value), " + Live + ";";

        /// <summary>
        /// Set or clear a live field's expiry. Returns one row when applied.
        /// </summary>
        internal const string SetExpiry =
            "UPDATE hash_fields SET expires_utc = @exp WHERE extent_id = @eid AND field = @field AND " + Live + " RETURNING 1;";

        /// <summary>
        /// Read a live field's expiry. Returns no row when the field is absent.
        /// </summary>
        internal const string GetExpiry = "SELECT expires_utc FROM hash_fields WHERE extent_id = @eid AND field = @field AND " + Live + ";";

        /// <summary>
        /// Count live fields.
        /// </summary>
        internal const string CountLive = "SELECT count(*) FROM hash_fields WHERE extent_id = @eid AND " + Live + ";";

        /// <summary>
        /// Read every live field in field order.
        /// </summary>
        internal const string ReadAllLive = "SELECT field, value, expires_utc FROM hash_fields WHERE extent_id = @eid AND " + Live + " ORDER BY field;";

        /// <summary>
        /// Read every field, expired or not, in field order.
        /// </summary>
        internal const string ReadAll = "SELECT field, value, expires_utc FROM hash_fields WHERE extent_id = @eid ORDER BY field;";

        /// <summary>
        /// Remove a value's expired fields. Returns the number of fields and bytes removed.
        /// </summary>
        internal const string PurgeExpired =
            "WITH gone AS (DELETE FROM hash_fields WHERE extent_id = @eid AND expires_utc IS NOT NULL AND expires_utc <= now() RETURNING octet_length(field) + octet_length(value) AS bytes) " +
            "SELECT count(*), COALESCE(sum(bytes), 0) FROM gone;";

        /// <summary>
        /// Binary COPY target for bulk insert.
        /// </summary>
        internal const string CopyIn = "COPY hash_fields (extent_id, field, value, expires_utc) FROM STDIN (FORMAT BINARY)";
    }
}
