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
        private const string Counted = "e.state = 'Active' AND e.value_type = @t AND (e.expires_utc IS NULL OR e.expires_utc > now()) AND NOT @skip";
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
        /// A container's indexes. Parameter <c>@c</c>. Returns id, name, definition text, aliases, and the snapshot of the index's
        /// creation (text, or null for an index created before it was kept).
        /// </summary>
        internal const string ListIndexes =
            "SELECT id, name, definition::text, aliases, created_version FROM search_indexes WHERE container_id = @c ORDER BY created_utc, name;";

        /// <summary>
        /// Wait until no writer of a container is committing without seeing its indexes, and keep them out until this transaction
        /// ends (<c>pepperx_search_indexed</c>). Parameter <c>@c</c>.
        /// </summary>
        internal const string LockCreation = "SELECT pg_advisory_xact_lock(1349552211, hashtext(@c));";

        /// <summary>
        /// Keep an index of a container from being created until this transaction ends. Take it before any row of the catalog:
        /// <c>FT.CREATE</c> does too, so the two cannot wait for each other. Parameter <c>@c</c>.
        /// </summary>
        internal const string HoldCreation = "SELECT pg_advisory_xact_lock_shared(1349552211, hashtext(@c)); ";

        /// <summary>
        /// If a container has no index, name it in <c>pepperx.search_none</c>, so that the transaction's changes there are not queued
        /// for the change log (<c>FLUSHDB</c>). Only with <see cref="HoldCreation"/>. Parameter <c>@c</c>.
        /// </summary>
        internal const string QuietContainer =
            "SELECT set_config('pepperx.search_none', COALESCE(current_setting('pepperx.search_none', true), '') || ' ' || @c || ' ', true) " +
            "WHERE NOT EXISTS (SELECT 1 FROM search_indexes WHERE container_id = @c) AND current_setting('transaction_isolation') = 'read committed';";

        /// <summary>
        /// Name a change of a hash that leaves its document as it was for indexing (<c>HPERSIST</c>): the change log does not count it as a
        /// write. Parameters <c>@id</c> extent id, <c>@v</c> its new version.
        /// </summary>
        internal const string QuietChange =
            "SELECT set_config('pepperx.search_quiet', COALESCE(current_setting('pepperx.search_quiet', true), '') || ' ' || @id || ':' || @v::text || ' ', true);";

        /// <summary>
        /// Create an index, with its first document id: the documents it covers then (with
        /// <c>SKIPINITIALSCAN</c> none), less the writes the change log counts for
        /// them already. Parameters <c>@id</c>, <c>@c</c>, <c>@name</c>, <c>@def</c> (jsonb text), <c>@t</c> value type, <c>@p</c>
        /// prefixes (bytea[]), <c>@lo</c> and <c>@hi</c> their key ranges (bytea[], a null bound when the prefix is all 0xFF, so that
        /// only the covered keys are read while the lock is held), <c>@skip</c>. Then <see cref="SetCreatedVersion"/>.
        /// </summary>
        internal const string InsertIndex =
            "WITH docs AS (SELECT count(*) AS n FROM (" +
            "SELECT e.id FROM extents e WHERE cardinality(@p::bytea[]) = 0 AND e.container_id = @c AND " + Counted + " " +
            "UNION SELECT e.id FROM unnest(@lo::bytea[], @hi::bytea[]) r(lo, hi) JOIN extents e ON e.container_id = @c AND e.state = 'Active' " +
            "AND e.object_key >= r.lo AND e.object_key < r.hi WHERE " + Counted + " " +
            "UNION SELECT e.id FROM unnest(@lo::bytea[], @hi::bytea[]) r(lo, hi) JOIN extents e ON e.container_id = @c AND e.state = 'Active' " +
            "AND e.object_key >= r.lo WHERE r.hi IS NULL AND " + Counted + ") d), " +
            "logged AS (SELECT COALESCE(sum(g.writes), 0) AS n FROM search_changes g WHERE g.container_id = @c AND g.value_type = @t AND " + ChangePrefixMatch + ") " +
            "INSERT INTO search_indexes (id, container_id, name, definition, state, target, prefixes, doc_base, created_utc, skip_scan) " +
            "SELECT @id, @c, @name, @def::jsonb, 'Ready', @t, @p, docs.n - logged.n, now(), @skip FROM docs, logged;";

        /// <summary>
        /// Note the catalog version that the creation of an index gave its container (<see cref="BumpCatalog"/>). Parameters <c>@id</c>,
        /// <c>@v</c>.
        /// </summary>
        internal const string SetCreatedVersion = "UPDATE search_indexes SET created_version = @v WHERE id = @id;";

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
        /// Take an alias from whichever index of a container has it. Parameters <c>@c</c>, <c>@a</c>.
        /// </summary>
        internal const string RemoveAlias =
            "UPDATE search_indexes SET aliases = array_remove(aliases, @a::text), last_update_utc = now() WHERE container_id = @c AND @a::text = ANY(aliases);";

        /// <summary>
        /// Give an index an alias. Parameters <c>@id</c>, <c>@a</c>.
        /// </summary>
        internal const string AddAlias =
            "UPDATE search_indexes SET aliases = array_append(COALESCE(aliases, '{}'), @a::text), last_update_utc = now() WHERE id = @id AND NOT (@a::text = ANY(COALESCE(aliases, '{}')));";

        /// <summary>
        /// Drop an index. Parameter <c>@id</c>.
        /// </summary>
        internal const string DeleteIndex = "DELETE FROM search_indexes WHERE id = @id;";

        /// <summary>
        /// The ids of a container's indexes. Parameter <c>@c</c>.
        /// </summary>
        internal const string ListIndexIds = "SELECT id FROM search_indexes WHERE container_id = @c;";

        /// <summary>
        /// Drop indexes by id. Parameter <c>@ids</c> text[].
        /// </summary>
        internal const string DeleteIndexes = "DELETE FROM search_indexes WHERE id = ANY(@ids);";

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
        /// seen once by a node that moves from snapshot to snapshot. Parameters <c>@c</c>, <c>@x</c> (the snapshot's text), and <c>@cs</c>
        /// the creation version of an index created with <c>SKIPINITIALSCAN</c> (else null). Returns the key, and whether the index holds
        /// it: always, or for such an index, when a write after its creation indexed the key.
        /// </summary>
        internal const string ChangesSince =
            "SELECT object_key, (@cs::bigint IS NULL OR COALESCE(indexed_version >= @cs, false)) " +
            "FROM search_changes WHERE container_id = @c AND (xid >= pg_snapshot_xmax(@x::pg_snapshot) " +
            "OR xid = ANY(ARRAY(SELECT pg_snapshot_xip(@x::pg_snapshot)))) ORDER BY xid, object_key;";

        /// <summary>
        /// Whether the change log has rows of transactions that this cluster has not reached yet, so of another cluster. Reads one row for
        /// each container. No parameters.
        /// </summary>
        internal const string HasForeignChanges =
            "SELECT EXISTS (SELECT 1 FROM containers c CROSS JOIN LATERAL (SELECT g.xid FROM search_changes g WHERE g.container_id = c.id ORDER BY g.xid DESC LIMIT 1) m " +
            "WHERE m.xid >= pg_snapshot_xmax(pg_current_snapshot()));";

        /// <summary>
        /// Keep writers of the change log out until the transaction ends. Readers go on. No parameters.
        /// </summary>
        internal const string LockChanges = "LOCK TABLE search_changes IN SHARE ROW EXCLUSIVE MODE;";

        /// <summary>
        /// Give the rows of <see cref="HasForeignChanges"/> to this transaction. Only with <see cref="LockChanges"/>. No parameters.
        /// </summary>
        internal const string RenumberForeignChanges =
            "UPDATE search_changes SET xid = pg_current_xact_id() WHERE xid >= pg_snapshot_xmax(pg_current_snapshot());";

        /// <summary>
        /// Forget changes older than a retention, and add the writes they counted to the indexes that cover them, in one statement, so that
        /// <see cref="DocumentIds"/> does not change. A live key that an index created with <c>SKIPINITIALSCAN</c> holds keeps its row: the
        /// row is how every node knows the index holds it. Parameter <c>@s</c> seconds.
        /// </summary>
        internal const string PruneChanges =
            "WITH gone AS (DELETE FROM search_changes g WHERE g.changed_utc < now() - make_interval(secs => @s) AND NOT (g.indexed_version IS NOT NULL " +
            "AND EXISTS (SELECT 1 FROM search_indexes k WHERE k.container_id = g.container_id AND k.skip_scan AND g.indexed_version >= k.created_version) " +
            "AND EXISTS (SELECT 1 FROM extents e WHERE e.container_id = g.container_id AND e.object_key = g.object_key AND e.state = 'Active')) " +
            "RETURNING g.container_id, g.object_key, g.writes, g.value_type), " +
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
        /// As <see cref="ScanKeys"/>, for an index created with <c>SKIPINITIALSCAN</c>: the keys that a write after its creation indexed
        /// (its mark is not below the creation version). Parameters as <see cref="ScanKeys"/>, and <c>@x</c> the creation version.
        /// </summary>
        internal const string ScanKeysSince =
            "SELECT e.id, e.object_key FROM extents e JOIN search_changes g ON g.container_id = e.container_id AND g.object_key = e.object_key " +
            "WHERE e.container_id = @c AND e.state = 'Active' AND e.value_type = @t AND e.object_key >= @lo AND (@hi IS NULL OR e.object_key < @hi) " +
            "AND (e.expires_utc IS NULL OR e.expires_utc > now()) AND g.indexed_version >= @x " +
            "ORDER BY e.last_update_utc, e.object_key;";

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
