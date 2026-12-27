namespace PepperX.Core.Database.Postgresql.Queries
{
    /// <summary>
    /// SQL for <see cref="PostgresqlDataTypeEngine"/>'s key-level work inside a command's transaction: locks and the
    /// command clock, key lookup, creation, deletion, expiry, rename, copy, and key-space enumeration. Every
    /// expiry test compares with <c>@now</c> (the command's clock, so a frozen transaction time is honoured) rather
    /// than <c>now()</c>. Common parameters: <c>@cid</c> container id, <c>@key</c> key, <c>@id</c> extent id,
    /// <c>@now</c> timestamptz.
    /// </summary>
    internal static class EngineQueries
    {
        /// <summary>
        /// The live predicate on an <c>extents</c> row at the command's clock.
        /// </summary>
        internal const string Live = "(expires_utc IS NULL OR expires_utc > @now)";

        /// <summary>
        /// Take transaction-scoped advisory locks in the order given (the caller sorts them ascending) and then read
        /// the wall clock, so the command's time is taken after any lock wait. Parameter <c>@ids</c> bigint[].
        /// </summary>
        internal const string LockAndClock =
            "SELECT max(l.t) FROM (SELECT pg_advisory_xact_lock(u.id), clock_timestamp() AS t FROM unnest(@ids::bigint[]) WITH ORDINALITY AS u(id, n) ORDER BY u.n) l;";

        /// <summary>
        /// The wall clock.
        /// </summary>
        internal const string Clock = "SELECT clock_timestamp();";

        /// <summary>
        /// Where clause (appended to a column list) for the live active row of a key.
        /// </summary>
        internal const string ReadLiveWhere = " FROM extents WHERE " + NamespaceSql.LiveKey + " AND state = 'Active' AND " + Live + " LIMIT 1;";

        /// <summary>
        /// The live active rows of several keys, each reporting the key it was read by. Parameter <c>@keys</c> bytea[].
        /// </summary>
        internal const string ReadLiveMany = "SELECT " + Implementations.PostgresqlExtentMethods.ManyKeyedColumns + PostgresqlShareModes.DeniedX + " FROM unnest(@keys::bytea[]) u(k) JOIN extents x ON x.container_id = @cid " +
            "AND x.object_id = pepperx_resolve(@cid, u.k, 0::smallint, false) AND x.state = 'Active' AND (x.expires_utc IS NULL OR x.expires_utc > @now);";

        /// <summary>
        /// Tombstone every active row of a key (live or expired) and bump its version; the column list is appended
        /// by the caller after <c>RETURNING</c>.
        /// </summary>
        internal const string TombstoneKeyReturning =
            "UPDATE extents SET state = 'Deleting', version = version + 1, last_update_utc = now() WHERE " + NamespaceSql.LiveKey + " AND state = 'Active' RETURNING ";

        /// <summary>
        /// Tombstone one active row by id; the column list is appended after <c>RETURNING</c>.
        /// </summary>
        internal const string TombstoneByIdReturning =
            "UPDATE extents SET state = 'Deleting', version = version + 1, last_update_utc = now() WHERE id = @id AND state = 'Active' RETURNING ";

        /// <summary>
        /// Change a row's expiry and bump its version. Parameter <c>@exp</c> timestamptz or null. Returns the new
        /// version.
        /// </summary>
        internal const string SetExpiry = "UPDATE extents SET expires_utc = @exp, version = version + 1, last_update_utc = " + StructuredValueQueries.ChangedUtc + " WHERE id = @id RETURNING version;";

        /// <summary>
        /// Move a row to another key (and container), continuing a version at least <c>@ver</c>. Parameters
        /// <c>@dcid</c>, <c>@dkey</c>, <c>@ver</c>. Returns the new version.
        /// </summary>
        internal const string MoveRow =
            "UPDATE extents SET container_id = @dcid, object_key = @dkey, version = GREATEST(version + 1, @ver), last_update_utc = " + StructuredValueQueries.ChangedUtc + " WHERE id = @id RETURNING version;";

        /// <summary>
        /// Move a row's labels and tags with it to another container. Parameter <c>@dcid</c>.
        /// </summary>
        internal const string MoveLabels = "UPDATE extent_labels SET container_id = @dcid WHERE extent_id = @id;";

        /// <summary>
        /// Move a row's tags with it to another container. Parameter <c>@dcid</c>.
        /// </summary>
        internal const string MoveTags = "UPDATE extent_tags SET container_id = @dcid WHERE extent_id = @id;";

        /// <summary>
        /// Read a container's default time-to-live. Returns no row when the container does not exist.
        /// </summary>
        /// <summary>
        /// Where clause (appended to the container column list) for one container by id.
        /// </summary>
        internal const string ContainerByIdWhere = " FROM containers WHERE id = @cid;";

        internal const string ContainerDefaultTtl = "SELECT default_ttl_seconds FROM containers WHERE id = @cid;";

        /// <summary>
        /// Live keys of a container with their value types, ordered by key, with an optional cursor (keys after
        /// <c>@after</c>) and limit. Parameters <c>@after</c> bytea or null, <c>@limit</c> int.
        /// </summary>
        internal const string ListKeys =
            "SELECT object_key, value_type FROM extents WHERE container_id = @cid AND state = 'Active' AND " + Live + " AND (@after::bytea IS NULL OR object_key > @after) " +
            "ORDER BY object_key LIMIT @limit;";

        /// <summary>
        /// One page of a key scan in hash order: keys whose 32-bit scan hash is at least <c>@from</c>, ordered by
        /// hash then key. Parameters <c>@from</c> bigint, <c>@limit</c> int. Returns key, value type, and hash.
        /// </summary>
        internal const string ScanKeys =
            "SELECT object_key, value_type, (hashtext(encode(object_key, 'hex'))::bigint & 4294967295) AS h FROM extents " +
            "WHERE container_id = @cid AND state = 'Active' AND " + Live + " AND (hashtext(encode(object_key, 'hex'))::bigint & 4294967295) >= @from " +
            "ORDER BY h, object_key LIMIT @limit;";

        /// <summary>
        /// One page of SCAN over the entry tree (archive/FILE_PROTOCOLS_PLAN.md FP3.7): the live names of a container whose object has a
        /// current row, in entry ID order from <c>@from</c>, with the full key each name spells now. An entry ID never changes
        /// while its name exists, renames included, so a cursor never skips a key that exists for the whole scan. Parameters
        /// <c>@from</c> bigint, <c>@limit</c> int. Returns key, value type, and entry ID.
        /// </summary>
        internal const string ScanEntries =
            "SELECT pepperx_entry_path(n.entry_id) AS object_key, x.value_type, n.entry_id FROM entries n " +
            "JOIN extents x ON x.object_id = n.object_id AND x.state = 'Active' AND (x.expires_utc IS NULL OR x.expires_utc > @now) " +
            "WHERE n.container_id = @cid AND NOT n.is_marker AND n.entry_id >= @from ORDER BY n.container_id, n.entry_id LIMIT @limit;";

        /// <summary>
        /// Every key of a container sharing one scan hash. Parameter <c>@h</c> bigint.
        /// </summary>
        internal const string ScanKeysAtHash =
            "SELECT object_key, value_type FROM extents WHERE container_id = @cid AND state = 'Active' AND " + Live + " AND (hashtext(encode(object_key, 'hex'))::bigint & 4294967295) = @h ORDER BY object_key;";

        /// <summary>
        /// Count the live keys of a container.
        /// </summary>
        internal const string CountKeys = "SELECT count(*) FROM extents WHERE container_id = @cid AND state = 'Active' AND " + Live + ";";

        /// <summary>
        /// Tombstone the active rows of a container but for those in <c>@staged</c>. Returns how many there were, their bytes, and the
        /// identifier of the (sub)transaction, which names exactly these rows (<see cref="TombstonedBy"/>).
        /// </summary>
        internal const string TombstoneContainer =
            "WITH gone AS (UPDATE extents SET state = 'Deleting', version = version + 1, last_update_utc = now() WHERE container_id = @cid AND state = 'Active' AND NOT (id = ANY(@staged)) " +
            "RETURNING size_bytes, xmin::text AS writer, ctid AS place) SELECT count(*), COALESCE(sum(size_bytes), 0)::bigint, min(writer), min(place), max(place) FROM gone;";

        /// <summary>
        /// The first active rows of a container, at most <c>@limit</c>. Run it between <see cref="InKeyOrder"/> and
        /// <see cref="InAnyOrder"/>: the index has only active rows, and reading along it costs next to nothing for rows deleted before,
        /// of which there can be millions. The statistics of the table may not know that yet. Only while a transaction is open that began
        /// before they were deleted (an ANALYZE, for example) does PostgreSQL look at each of them every time, with any plan.
        /// </summary>
        internal const string FirstActive = "SELECT id FROM extents WHERE container_id = @cid AND state = 'Active' ORDER BY object_key LIMIT @limit;";

        /// <summary>
        /// Before a statement that has to read along an index.
        /// </summary>
        internal const string InKeyOrder = "SET LOCAL enable_seqscan = off; SET LOCAL enable_bitmapscan = off; SET LOCAL enable_sort = off;";

        /// <summary>
        /// Before a statement that touches a large part of a table: read the rows in the order in which they are stored. In the order of
        /// an index each row would be read from another page.
        /// </summary>
        internal const string InStoredOrder = "SET LOCAL enable_indexscan = off;";

        /// <summary>
        /// Before a statement that moves many rows out of the namespace at once: the per-row entry triggers skip them, and
        /// <see cref="SweepEntries"/> removes their names in one pass afterwards (archive/FILE_PROTOCOLS_PLAN.md FP3.1).
        /// </summary>
        internal const string EntriesBulkOn = "SELECT set_config('pepperx.ns_bulk', 'on', true);";

        /// <summary>
        /// End <see cref="EntriesBulkOn"/>.
        /// </summary>
        internal const string EntriesBulkOff = "SELECT set_config('pepperx.ns_bulk', 'off', true);";

        /// <summary>
        /// Remove the names of a container's objects that have no current row, then the folders left empty that have no row of
        /// their own. Parameter <c>@cid</c>.
        /// </summary>
        internal const string SweepEntries = "SELECT pepperx_entries_sweep(@cid);";

        /// <summary>
        /// End <see cref="InStoredOrder"/> and <see cref="InKeyOrder"/>.
        /// </summary>
        internal const string InAnyOrder =
            "SET LOCAL enable_indexscan TO DEFAULT; SET LOCAL enable_seqscan TO DEFAULT; SET LOCAL enable_bitmapscan TO DEFAULT; SET LOCAL enable_sort TO DEFAULT;";

        /// <summary>
        /// What an event says about the rows that <see cref="TombstoneContainer"/> has tombstoned. <c>@first</c> and <c>@last</c> are where
        /// they are stored: without that all rows of the container that wait to be destroyed would be read. The rows come in that order,
        /// with their place in the last column, so that reading can go on behind any of them: <c>@after</c>.
        /// </summary>
        internal const string TombstonedBy =
            "SELECT id, object_key, size_bytes, value_type, version, expires_utc, ctid FROM extents WHERE container_id = @cid AND state = 'Deleting' AND ctid BETWEEN @first AND @last AND ctid > @after AND xmin::text = @writer ORDER BY ctid;";

        /// <summary>
        /// Tombstone the active rows of a container among <c>@ids</c>; the column list is appended after <c>RETURNING</c>.
        /// The identifiers are the only condition that an index can serve: with old statistics PostgreSQL would choose the container's.
        /// </summary>
        internal const string TombstoneManyReturning =
            "UPDATE extents SET state = 'Deleting', version = version + 1, last_update_utc = now() WHERE id = ANY(@ids) AND container_id || '' = @cid AND state || '' = 'Active' RETURNING ";

        /// <summary>
        /// Encoding statistics of a hash: live field count, longest field or value, and whether any field has an
        /// expiry.
        /// </summary>
        internal const string HashEncodingStats =
            "SELECT count(*), COALESCE(max(GREATEST(octet_length(field), octet_length(value))), 0), COALESCE(bool_or(expires_utc IS NOT NULL), false) " +
            "FROM hash_fields WHERE extent_id = @id AND (expires_utc IS NULL OR expires_utc > @now);";

        /// <summary>
        /// Encoding statistics of a list: element count, longest element, total bytes.
        /// </summary>
        internal const string ListEncodingStats = "SELECT count(*), COALESCE(max(octet_length(value)), 0), COALESCE(sum(octet_length(value)), 0) FROM list_items WHERE extent_id = @id;";

        /// <summary>
        /// Up to <c>@limit</c> members of a set, for the intset and listpack tests.
        /// </summary>
        internal const string SetSample = "SELECT member FROM set_members WHERE extent_id = @id LIMIT @limit;";

        /// <summary>
        /// Encoding statistics of a sorted set: member count and longest member.
        /// </summary>
        internal const string SortedSetEncodingStats = "SELECT count(*), COALESCE(max(octet_length(member)), 0) FROM zset_members WHERE extent_id = @id;";

        /// <summary>
        /// One live hash field's value (SORT BY and GET <c>key-&gt;field</c>). Parameter <c>@field</c> bytea.
        /// </summary>
        internal const string HashFieldValue = "SELECT value FROM hash_fields WHERE extent_id = @id AND field = @field AND (expires_utc IS NULL OR expires_utc > @now);";

        /// <summary>
        /// Copy a hash's live fields to another extent and report how many fields and bytes were copied.
        /// </summary>
        internal const string CopyHashCounted =
            "WITH ins AS (INSERT INTO hash_fields (extent_id, field, value, expires_utc) SELECT @dst, field, value, expires_utc FROM hash_fields " +
            "WHERE extent_id = @src AND (expires_utc IS NULL OR expires_utc > @now) ORDER BY ordinal RETURNING octet_length(field) + octet_length(value) AS b) SELECT count(*), COALESCE(sum(b), 0) FROM ins;";

        /// <summary>
        /// Copy a list's items to another extent.
        /// </summary>
        internal const string CopyList = "INSERT INTO list_items (extent_id, position, value) SELECT @dst, position, value FROM list_items WHERE extent_id = @src;";

        /// <summary>
        /// Copy a set's members and their expiries to another extent; returns the count and bytes copied.
        /// </summary>
        internal const string CopySet =
            "WITH ins AS (INSERT INTO set_members (extent_id, member, expires_utc) SELECT @dst, member, expires_utc FROM set_members WHERE extent_id = @src " +
            "RETURNING octet_length(member) AS b) SELECT count(*), COALESCE(sum(b), 0) FROM ins;";

        /// <summary>
        /// Copy a sorted set's members to another extent.
        /// </summary>
        internal const string CopySortedSet = "INSERT INTO zset_members (extent_id, member, score) SELECT @dst, member, score FROM zset_members WHERE extent_id = @src;";

        /// <summary>
        /// Copy a stream's entries, metadata, groups, consumers, and pending entries to another extent.
        /// </summary>
        internal const string CopyStream =
            "INSERT INTO stream_entries (extent_id, id_ms, id_seq, fields) SELECT @dst, id_ms, id_seq, fields FROM stream_entries WHERE extent_id = @src; " +
            "INSERT INTO stream_meta (extent_id, last_id_ms, last_id_seq, max_deleted_ms, max_deleted_seq, entries_added) " +
            "SELECT @dst, last_id_ms, last_id_seq, max_deleted_ms, max_deleted_seq, entries_added FROM stream_meta WHERE extent_id = @src; " +
            "INSERT INTO stream_groups (extent_id, name, last_delivered_ms, last_delivered_seq, entries_read) " +
            "SELECT @dst, name, last_delivered_ms, last_delivered_seq, entries_read FROM stream_groups WHERE extent_id = @src; " +
            "INSERT INTO stream_consumers (extent_id, group_name, name, seen_utc, active_utc) SELECT @dst, group_name, name, seen_utc, active_utc FROM stream_consumers WHERE extent_id = @src; " +
            "INSERT INTO stream_pending (extent_id, group_name, id_ms, id_seq, consumer, delivered_unix_ms, delivery_count) " +
            "SELECT @dst, group_name, id_ms, id_seq, consumer, delivered_unix_ms, delivery_count FROM stream_pending WHERE extent_id = @src;";

        /// <summary>
        /// Copy a row's labels and tags to another extent in another (or the same) container. Parameters
        /// <c>@src</c>, <c>@dst</c>, <c>@dcid</c>.
        /// </summary>
        internal const string CopyLabelsAndTags =
            "INSERT INTO extent_labels (extent_id, container_id, label) SELECT @dst, @dcid, label FROM extent_labels WHERE extent_id = @src; " +
            "INSERT INTO extent_tags (extent_id, container_id, tag_key, tag_value) SELECT @dst, @dcid, tag_key, tag_value FROM extent_tags WHERE extent_id = @src;";

        /// <summary>
        /// Savepoint for one command of a transaction.
        /// </summary>
        internal const string Savepoint = "SAVEPOINT pepperx_cmd;";

        /// <summary>
        /// Keep the current command's savepoint and open the next command's, in one round trip.
        /// </summary>
        internal const string NextSavepoint = "RELEASE SAVEPOINT pepperx_cmd; SAVEPOINT pepperx_cmd;";

        /// <summary>
        /// Undo one command of a transaction.
        /// </summary>
        internal const string RollbackSavepoint = "ROLLBACK TO SAVEPOINT pepperx_cmd;";

        /// <summary>
        /// Undo one command of a transaction and drop its savepoint, so failed commands do not pile savepoints up.
        /// </summary>
        internal const string UndoSavepoint = "ROLLBACK TO SAVEPOINT pepperx_cmd; RELEASE SAVEPOINT pepperx_cmd;";

        /// <summary>
        /// Keep one command of a transaction.
        /// </summary>
        internal const string ReleaseSavepoint = "RELEASE SAVEPOINT pepperx_cmd;";
    }
}
