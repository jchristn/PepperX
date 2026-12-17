namespace PepperX.Core.Database.Postgresql.Queries
{
    /// <summary>
    /// SQL for the Durable Query Engine (D32, M11E). Index definitions live in <c>search_indexes</c> (the
    /// <c>definition</c> jsonb holds the <c>FT.CREATE</c> arguments and every <c>FT.ALTER</c>, base64, so any node
    /// parses the same definition), synonyms in <c>search_synonyms</c>, dictionaries in <c>search_dictionaries</c>,
    /// and <c>search_catalog</c> carries a per-container version every catalog change bumps. Writes to hash and JSON
    /// values are logged in <c>search_changes</c> by triggers on <c>extents</c>, in the writing transaction, with the
    /// transaction id; a node's index cache remembers the snapshot of its last synchronization and applies the changes that
    /// were not visible in it.
    /// </summary>
    internal static class SearchQueries
    {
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
        /// A container's indexes. Parameter <c>@c</c>. Returns id, name, definition text, aliases.
        /// </summary>
        internal const string ListIndexes = "SELECT id, name, definition::text, aliases FROM search_indexes WHERE container_id = @c ORDER BY created_utc, name;";

        /// <summary>
        /// Create an index. Parameters <c>@id</c>, <c>@c</c>, <c>@name</c>, <c>@def</c> (jsonb text). Its writers are not known yet
        /// (<see cref="NoteWriters"/>).
        /// </summary>
        internal const string InsertIndex =
            "INSERT INTO search_indexes (id, container_id, name, definition, state) VALUES (@id, @c, @name, jsonb_set(@def::jsonb, '{writers}', 'null'), 'Ready');";

        /// <summary>
        /// Replace an index's definition, but for the writers noted in it. Parameters <c>@id</c>, <c>@def</c>.
        /// </summary>
        internal const string UpdateDefinition =
            "UPDATE search_indexes SET definition = jsonb_set(@def::jsonb, '{writers}', COALESCE(definition->'writers', '[]')), last_update_utc = now() WHERE id = @id;";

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
        /// The snapshot (text) and the database clock in Unix milliseconds.
        /// </summary>
        internal const string Snapshot =
            "SELECT pg_current_snapshot()::text, (extract(epoch from clock_timestamp()) * 1000)::bigint;";

        /// <summary>
        /// The transactions of this database that have written to <c>extents</c> and are still open, as virtual transaction ids. Each
        /// holds its lock on the table until it ends. Unlike a snapshot, which has the transactions of every database of the server,
        /// this names only those that can have changed a key.
        /// </summary>
        internal const string OpenWriters =
            "SELECT DISTINCT virtualtransaction FROM pg_locks WHERE locktype = 'relation' AND mode = 'RowExclusiveLock' AND granted AND relation = 'extents'::regclass " +
            "AND database = (SELECT oid FROM pg_database WHERE datname = current_database());";

        /// <summary>
        /// Keys changed since a snapshot, oldest transaction first, and whether the change was visible in that snapshot already.
        /// Parameters <c>@c</c>, <c>@x</c> (the snapshot's text).
        /// <para>Normally these are the changes of transactions that began after the snapshot. If one that was open then has committed
        /// meanwhile, the changes of all later transactions follow it once more: the order of documents with equal scores is that of
        /// the transaction ids, on every node, whenever it looked.</para>
        /// </summary>
        internal const string ChangesSince =
            "SELECT object_key, pg_visible_in_snapshot(xid, @x::pg_snapshot) FROM search_changes WHERE container_id = @c AND xid >= COALESCE(" +
            "(SELECT late.xid FROM search_changes late WHERE late.container_id = @c AND late.xid = ANY(ARRAY(SELECT pg_snapshot_xip(@x::pg_snapshot))) ORDER BY late.xid LIMIT 1), " +
            "pg_snapshot_xmax(@x::pg_snapshot)) ORDER BY xid, changed_utc, object_key;";

        /// <summary>
        /// Note which writers (<see cref="OpenWriters"/>) were open when an index had been created. Only this changes: another node can
        /// have altered the index meanwhile. Parameters <c>@id</c>, <c>@writers</c> text[].
        /// </summary>
        internal const string NoteWriters = "UPDATE search_indexes SET definition = jsonb_set(definition, '{writers}', to_jsonb(@writers)) WHERE id = @id;";

        /// <summary>
        /// Forget changes older than a retention. Parameter <c>@s</c> seconds.
        /// </summary>
        internal const string PruneChanges = "DELETE FROM search_changes WHERE changed_utc < now() - make_interval(secs => @s);";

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
