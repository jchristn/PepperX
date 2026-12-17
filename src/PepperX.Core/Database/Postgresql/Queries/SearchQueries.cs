namespace PepperX.Core.Database.Postgresql.Queries
{
    /// <summary>
    /// SQL for the Durable Query Engine (D32, M11E). Index definitions live in <c>search_indexes</c> (the
    /// <c>definition</c> jsonb holds the <c>FT.CREATE</c> arguments and every <c>FT.ALTER</c>, base64, so any node
    /// parses the same definition), synonyms in <c>search_synonyms</c>, dictionaries in <c>search_dictionaries</c>,
    /// and <c>search_catalog</c> carries a per-container version every catalog change bumps. Writes to hash and JSON
    /// values are logged in <c>search_changes</c> by triggers on <c>extents</c> when the writing transaction commits, with
    /// its id; a node's index cache remembers the snapshot of its last synchronization and applies the changes that were not
    /// visible in it, each once.
    /// </summary>
    internal static class SearchQueries
    {
        // Whether a row of extents (e) or of the change log (g) starts with one of the prefixes @p (bytea[]; none matches every key).
        private const string PrefixMatch = "(cardinality(@p::bytea[]) = 0 OR EXISTS (SELECT 1 FROM unnest(@p::bytea[]) q WHERE substring(e.object_key FROM 1 FOR length(q)) = q))";
        private const string ChangePrefixMatch = "(cardinality(@p::bytea[]) = 0 OR EXISTS (SELECT 1 FROM unnest(@p::bytea[]) q WHERE substring(g.object_key FROM 1 FOR length(q)) = q))";

        /// <summary>
        /// The catalog version of a container (no row: 0). Parameter <c>@c</c>.
        /// </summary>
        internal const string CatalogVersion = "SELECT version FROM search_catalog WHERE container_id = @c;";

        /// <summary>
        /// Bump a container's catalog version. Parameter <c>@c</c>. Returns the new version.
        /// </summary>
        internal const string BumpCatalog =
            "INSERT INTO search_catalog (container_id, version) VALUES (@c, 1) ON CONFLICT (container_id) DO UPDATE SET version = search_catalog.version + 1 RETURNING version;";

        /// <summary>
        /// Indexes in every container, cluster-wide (<c>pepperx.search.indexes</c>). No parameters.
        /// </summary>
        internal const string CountIndexes = "SELECT count(*) FROM search_indexes;";

        /// <summary>
        /// A container's indexes. Parameter <c>@c</c>. Returns id, name, definition text, aliases, the snapshot of the index's
        /// creation (text, or null for an index created before it was kept) and its creation time.
        /// </summary>
        internal const string ListIndexes =
            "SELECT id, name, definition::text, aliases, created_snapshot, created_utc FROM search_indexes WHERE container_id = @c ORDER BY created_utc, name;";

        /// <summary>
        /// Wait until no writer of a container is committing without seeing its indexes, and keep them out until this transaction
        /// ends (<c>pepperx_search_indexed</c>). Parameter <c>@c</c>.
        /// </summary>
        internal const string LockCreation = "SELECT pg_advisory_xact_lock(1349552211, hashtext(@c));";

        /// <summary>
        /// Create an index, with the snapshot it is created in and its first document id: the documents it covers then (with
        /// <c>SKIPINITIALSCAN</c> those written in the creating transaction's time only), less the writes the change log counts for
        /// them already. Parameters <c>@id</c>, <c>@c</c>, <c>@name</c>, <c>@def</c> (jsonb text), <c>@t</c> value type, <c>@p</c>
        /// prefixes (bytea[]), <c>@skip</c>. Returns the snapshot (text) and the creation time.
        /// </summary>
        internal const string InsertIndex =
            "WITH s AS (SELECT pg_current_snapshot() AS x, now() AS t), " +
            "docs AS (SELECT count(*) AS n FROM extents e WHERE e.container_id = @c AND e.state = 'Active' AND e.value_type = @t " +
            "AND (e.expires_utc IS NULL OR e.expires_utc > now()) AND (NOT @skip OR e.last_update_utc >= now()) AND " + PrefixMatch + "), " +
            "logged AS (SELECT COALESCE(sum(g.writes), 0) AS n FROM search_changes g WHERE g.container_id = @c AND g.value_type = @t AND " + ChangePrefixMatch + ") " +
            "INSERT INTO search_indexes (id, container_id, name, definition, state, target, prefixes, created_snapshot, doc_base, created_utc) " +
            "SELECT @id, @c, @name, @def::jsonb, 'Ready', @t, @p, s.x::text, docs.n - logged.n, s.t FROM s, docs, logged RETURNING created_snapshot, created_utc;";

        /// <summary>
        /// Replace an index's definition. Parameters <c>@id</c>, <c>@def</c>.
        /// </summary>
        internal const string UpdateDefinition = "UPDATE search_indexes SET definition = @def::jsonb, last_update_utc = now() WHERE id = @id;";

        /// <summary>
        /// The document id an index has reached, as every node counts it: its first id, the writes pruned from the change log, and the
        /// writes the log counts for the keys it covers. Parameter <c>@id</c>. No row, or a null, for an index created before this was
        /// kept.
        /// </summary>
        internal const string DocumentIds =
            "SELECT i.doc_base + i.doc_pruned + COALESCE((SELECT sum(g.writes) FROM search_changes g WHERE g.container_id = i.container_id " +
            "AND g.value_type = i.target AND (cardinality(i.prefixes) = 0 OR EXISTS (SELECT 1 FROM unnest(i.prefixes) q WHERE substring(g.object_key FROM 1 FOR length(q)) = q))), 0) " +
            "FROM search_indexes i WHERE i.id = @id;";

        /// <summary>
        /// Set an index's aliases. Parameters <c>@id</c>, <c>@aliases</c> text[].
        /// </summary>
        internal const string UpdateAliases = "UPDATE search_indexes SET aliases = @aliases, last_update_utc = now() WHERE id = @id;";

        /// <summary>
        /// Drop an index. Parameter <c>@id</c>.
        /// </summary>
        internal const string DeleteIndex = "DELETE FROM search_indexes WHERE id = @id;";

        /// <summary>
        /// Drop every index of a container (<c>FLUSHDB</c>). Parameter <c>@c</c>.
        /// </summary>
        internal const string DeleteContainerIndexes = "DELETE FROM search_indexes WHERE container_id = @c;";

        /// <summary>
        /// Delete a container's change log (its last index was dropped). Parameter <c>@c</c>.
        /// </summary>
        internal const string DeleteContainerChanges = "DELETE FROM search_changes WHERE container_id = @c AND NOT EXISTS (SELECT 1 FROM search_indexes WHERE container_id = @c);";

        /// <summary>
        /// Synonyms of a container's indexes, in insertion order. Parameter <c>@c</c>. Returns index id, group, term.
        /// </summary>
        internal const string ListSynonyms =
            "SELECT s.index_id, s.group_id, s.term FROM search_synonyms s JOIN search_indexes i ON i.id = s.index_id WHERE i.container_id = @c ORDER BY s.ordinal;";

        /// <summary>
        /// Add a synonym term. Parameters <c>@id</c>, <c>@g</c>, <c>@t</c>.
        /// </summary>
        internal const string InsertSynonym = "INSERT INTO search_synonyms (index_id, group_id, term) VALUES (@id, @g, @t) ON CONFLICT DO NOTHING;";

        /// <summary>
        /// A container's dictionaries. Parameter <c>@c</c>. Returns dictionary, term.
        /// </summary>
        internal const string ListDictionaries = "SELECT dictionary, term FROM search_dictionaries WHERE container_id = @c;";

        /// <summary>
        /// Add a dictionary term. Parameters <c>@c</c>, <c>@d</c>, <c>@t</c>.
        /// </summary>
        internal const string InsertDictionaryTerm = "INSERT INTO search_dictionaries (container_id, dictionary, term) VALUES (@c, @d, @t) ON CONFLICT DO NOTHING;";

        /// <summary>
        /// Remove a dictionary term. Parameters <c>@c</c>, <c>@d</c>, <c>@t</c>.
        /// </summary>
        internal const string DeleteDictionaryTerm = "DELETE FROM search_dictionaries WHERE container_id = @c AND dictionary = @d AND term = @t;";

        /// <summary>
        /// The snapshot (text) and the transaction's time in Unix milliseconds, the time the reads of the same transaction filter
        /// expired keys and fields with.
        /// </summary>
        internal const string Snapshot = "SELECT pg_current_snapshot()::text, (extract(epoch from now()) * 1000)::bigint;";

        /// <summary>
        /// Keys whose change was not visible in a snapshot: of the transactions that were open in it or began after it. Each change is
        /// seen once by a node that moves from snapshot to snapshot. Parameters <c>@c</c>, <c>@x</c> (the snapshot's text).
        /// </summary>
        internal const string ChangesSince =
            "SELECT object_key FROM search_changes WHERE container_id = @c AND (xid >= pg_snapshot_xmax(@x::pg_snapshot) " +
            "OR xid = ANY(ARRAY(SELECT pg_snapshot_xip(@x::pg_snapshot)))) ORDER BY xid, object_key;";

        /// <summary>
        /// Forget changes older than a retention, and add the writes they counted to the indexes that cover them, in one statement, so that
        /// <see cref="DocumentIds"/> does not change. Parameter <c>@s</c> seconds.
        /// </summary>
        internal const string PruneChanges =
            "WITH gone AS (DELETE FROM search_changes WHERE changed_utc < now() - make_interval(secs => @s) RETURNING container_id, object_key, writes, value_type), " +
            "folded AS (SELECT i.id, sum(g.writes) AS n FROM gone g JOIN search_indexes i ON i.container_id = g.container_id AND i.target = g.value_type " +
            "AND (cardinality(i.prefixes) = 0 OR EXISTS (SELECT 1 FROM unnest(i.prefixes) q WHERE substring(g.object_key FROM 1 FOR length(q)) = q)) GROUP BY i.id) " +
            "UPDATE search_indexes i SET doc_pruned = i.doc_pruned + f.n FROM folded f WHERE i.id = f.id;";

        /// <summary>
        /// The live hash or JSON rows of a container whose key starts with a prefix, in last-change order (the order a
        /// node that saw every write would have indexed them). Parameters <c>@c</c>, <c>@t</c> value type,
        /// <c>@lo</c> the prefix bytes and <c>@hi</c> their byte successor (bytea, null when the prefix is all 0xFF).
        /// Returns id, key.
        /// </summary>
        internal const string ScanKeys =
            "SELECT id, object_key FROM extents WHERE container_id = @c AND state = 'Active' AND value_type = @t AND object_key >= @lo AND (@hi IS NULL OR object_key < @hi) " +
            "AND (expires_utc IS NULL OR expires_utc > now()) ORDER BY last_update_utc, object_key;";

        /// <summary>
        /// As <see cref="ScanKeys"/>, for an index created with <c>SKIPINITIALSCAN</c>: the rows written in or after the creating
        /// transaction's time, or by a transaction that was not visible in its snapshot. Parameters as <see cref="ScanKeys"/>, and
        /// <c>@since</c> the creation time and <c>@x</c> the creation snapshot.
        /// </summary>
        internal const string ScanKeysSince =
            "SELECT id, object_key FROM extents WHERE container_id = @c AND state = 'Active' AND value_type = @t AND object_key >= @lo AND (@hi IS NULL OR object_key < @hi) " +
            "AND (expires_utc IS NULL OR expires_utc > now()) AND (last_update_utc >= @since OR EXISTS (SELECT 1 FROM search_changes g WHERE g.container_id = @c " +
            "AND g.object_key = extents.object_key AND NOT pg_visible_in_snapshot(g.xid, @x::pg_snapshot))) ORDER BY last_update_utc, object_key;";

        /// <summary>
        /// The live rows of keys. Parameters <c>@c</c>, <c>@keys</c> bytea[]. Returns id, key, value type, expiry in
        /// Unix milliseconds (or null).
        /// </summary>
        internal const string RowsForKeys =
            "SELECT id, object_key, value_type, (extract(epoch from expires_utc) * 1000)::bigint FROM extents " +
            "WHERE container_id = @c AND state = 'Active' AND object_key = ANY(@keys) AND (expires_utc IS NULL OR expires_utc > now());";

        /// <summary>
        /// The live fields of hash values in field order. Parameter <c>@ids</c> text[]. Returns extent id, field,
        /// value, field expiry in Unix milliseconds (or null).
        /// </summary>
        internal const string HashFields =
            "SELECT extent_id, field, value, (extract(epoch from expires_utc) * 1000)::bigint FROM hash_fields " +
            "WHERE extent_id = ANY(@ids) AND (expires_utc IS NULL OR expires_utc > now()) ORDER BY extent_id, ordinal;";

        /// <summary>
        /// Some live fields of hash values in field order. Parameters <c>@ids</c> text[] and <c>@fields</c> bytea[].
        /// Returns extent id, field, value, field expiry in Unix milliseconds (or null).
        /// </summary>
        internal const string HashFieldSubset =
            "SELECT extent_id, field, value, (extract(epoch from expires_utc) * 1000)::bigint FROM hash_fields " +
            "WHERE extent_id = ANY(@ids) AND field = ANY(@fields) AND (expires_utc IS NULL OR expires_utc > now()) ORDER BY extent_id, ordinal;";

        /// <summary>
        /// The documents of JSON values. Parameter <c>@ids</c> text[]. Returns extent id, document.
        /// </summary>
        internal const string JsonDocuments = "SELECT extent_id, document FROM json_documents WHERE extent_id = ANY(@ids);";
    }
}
