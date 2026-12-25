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
        /// Remove a value's fields whose expiry is at or before <c>@now</c> (lazy field expiry on the command clock).
        /// Returns the number of fields and bytes removed.
        /// </summary>
        internal const string PurgeExpiredAt =
            "WITH gone AS (DELETE FROM hash_fields WHERE extent_id = @eid AND expires_utc IS NOT NULL AND expires_utc <= @now RETURNING octet_length(field) + octet_length(value) AS bytes) " +
            "SELECT count(*), COALESCE(sum(bytes), 0) FROM gone;";

        /// <summary>
        /// Binary COPY target for bulk insert.
        /// </summary>
        internal const string CopyIn = "COPY hash_fields (extent_id, field, value, expires_utc) FROM STDIN (FORMAT BINARY)";

        /// <summary>
        /// Rows (live or expired) of the requested fields, for the engine to decide liveness at its own clock.
        /// Parameter <c>@fields</c> bytea[]. Returns field, value, expires_utc.
        /// </summary>
        internal const string RowsOf = "SELECT field, value, expires_utc FROM hash_fields WHERE extent_id = @eid AND field = ANY(@fields);";

        /// <summary>
        /// Every field and value live at <c>@now</c>, in insertion order (the order of Redis's listpack, where an
        /// overwrite keeps the field's place).
        /// </summary>
        internal const string LiveAt = "SELECT field, value, expires_utc FROM hash_fields WHERE extent_id = @eid AND (expires_utc IS NULL OR expires_utc > @now) ORDER BY ordinal;";

        /// <summary>
        /// Every field live at <c>@now</c> (no values), in insertion order.
        /// </summary>
        internal const string LiveFieldsAt = "SELECT field FROM hash_fields WHERE extent_id = @eid AND (expires_utc IS NULL OR expires_utc > @now) ORDER BY ordinal;";

        /// <summary>
        /// Give a hash row the sticky <c>hashtable</c> encoding hint. Parameter <c>@id</c>.
        /// </summary>
        internal const string MarkHashtable = "UPDATE extents SET encoding_hint = 'hashtable' WHERE id = @id;";

        /// <summary>
        /// Up to <c>@limit</c> distinct random fields live at <c>@now</c>.
        /// </summary>
        internal const string RandomLiveAt =
            "SELECT field, value FROM hash_fields WHERE extent_id = @eid AND (expires_utc IS NULL OR expires_utc > @now) ORDER BY random() LIMIT @limit;";

        /// <summary>
        /// Insert or overwrite several fields at once (the caller removes duplicates). Parameters <c>@fields</c>,
        /// <c>@values</c> bytea[], <c>@exps</c> timestamptz[] (NULL elements clear the expiry).
        /// </summary>
        internal const string UpsertMany =
            "INSERT INTO hash_fields (extent_id, field, value, expires_utc) SELECT @eid, u.f, u.v, u.e FROM unnest(@fields::bytea[], @values::bytea[], @exps::timestamptz[]) AS u(f, v, e) " +
            "ON CONFLICT (extent_id, field) DO UPDATE SET value = EXCLUDED.value, expires_utc = EXCLUDED.expires_utc;";

        /// <summary>
        /// Delete several fields. Parameter <c>@fields</c> bytea[].
        /// </summary>
        internal const string DeleteMany = "DELETE FROM hash_fields WHERE extent_id = @eid AND field = ANY(@fields);";

        /// <summary>
        /// Set one expiry (or NULL) on several fields. Parameters <c>@fields</c> bytea[], <c>@exp</c>.
        /// </summary>
        internal const string SetExpiryMany = "UPDATE hash_fields SET expires_utc = @exp WHERE extent_id = @eid AND field = ANY(@fields);";

        /// <summary>
        /// One page of a field scan in hash order: fields live at <c>@now</c> whose 32-bit scan hash is at least
        /// <c>@from</c>, ordered by hash then field, up to <c>@limit</c>. Returns field, value, hash.
        /// </summary>
        internal const string ScanFrom =
            "SELECT field, value, (hashtext(encode(field, 'hex'))::bigint & 4294967295) AS h FROM hash_fields " +
            "WHERE extent_id = @eid AND (expires_utc IS NULL OR expires_utc > @now) AND (hashtext(encode(field, 'hex'))::bigint & 4294967295) >= @from " +
            "ORDER BY h, field LIMIT @limit;";

        /// <summary>
        /// Every live field sharing one scan hash, so a page never splits a hash bucket. Parameter <c>@h</c>.
        /// </summary>
        internal const string ScanAtHash =
            "SELECT field, value FROM hash_fields WHERE extent_id = @eid AND (expires_utc IS NULL OR expires_utc > @now) " +
            "AND (hashtext(encode(field, 'hex'))::bigint & 4294967295) = @h ORDER BY field;";

        /// <summary>
        /// Sweeper candidates: live active hashes holding at least one field expired on the database clock, up to
        /// <c>@limit</c>. Driven by <c>ix_hash_fields_expiry</c>. Returns extent id, container id, key.
        /// </summary>
        internal const string ExpiredFieldCandidates =
            "SELECT DISTINCT e.id, e.container_id, pepperx_key_now(e.container_id, e.object_id, e.object_key) FROM hash_fields h JOIN extents e ON e.id = h.extent_id " +
            "WHERE h.expires_utc IS NOT NULL AND h.expires_utc <= clock_timestamp() AND e.state = 'Active' AND e.value_type = 1 " +
            "AND (e.expires_utc IS NULL OR e.expires_utc > clock_timestamp()) LIMIT @limit;";

        /// <summary>
        /// Try the transaction-scoped advisory lock of a key without waiting. Parameter <c>@id</c> bigint.
        /// </summary>
        internal const string TryKeyLock = "SELECT pg_try_advisory_xact_lock(@id);";

        /// <summary>
        /// Whether an extent is still an active, live hash on the database clock (the sweeper re-checks under the
        /// key lock).
        /// </summary>
        internal const string IsLiveHash =
            "SELECT 1 FROM extents WHERE id = @eid AND state = 'Active' AND value_type = 1 AND (expires_utc IS NULL OR expires_utc > clock_timestamp());";

        /// <summary>
        /// Tombstone an active hash by id when it has no members left; the column list is appended after
        /// <c>RETURNING</c>.
        /// </summary>
        internal const string TombstoneEmptyReturning =
            "UPDATE extents SET state = 'Deleting', version = version + 1, last_update_utc = now() WHERE id = @eid AND state = 'Active' AND member_count <= 0 RETURNING ";
    }
}
