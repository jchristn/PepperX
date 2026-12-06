namespace PepperX.Core.DataTypes.Search.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;

    /// <summary>
    /// The Query Engine's process-wide options (<c>FT.CONFIG</c>), with RediSearch 8.12.1's names, descriptions, and
    /// defaults in its order. Values are kept as text, as <c>FT.CONFIG GET</c> shows them; the typed accessors read the
    /// options the engines use.
    /// </summary>
    internal static class SearchConfiguration
    {
        #region Internal-Members

        /// <summary>Shortest prefix expanded (<c>MINPREFIX</c>).</summary>
        internal static int MinPrefix => (int)Number("MINPREFIX", 2);

        /// <summary>Most expansions (<c>MAXEXPANSIONS</c>).</summary>
        internal static int MaxExpansions => (int)Math.Max(1, Number("MAXEXPANSIONS", 200));

        /// <summary>Position gap between multi-value text slots (<c>MULTI_TEXT_SLOP</c>).</summary>
        internal static int MultiTextSlop => (int)Number("MULTI_TEXT_SLOP", 100);

        /// <summary>Default scorer (<c>DEFAULT_SCORER</c>).</summary>
        internal static string DefaultScorer => Get("DEFAULT_SCORER") ?? "BM25STD";

        /// <summary>Longest cursor idle time in milliseconds (<c>CURSOR_MAX_IDLE</c>).</summary>
        internal static long CursorMaxIdleMs => Number("CURSOR_MAX_IDLE", 300000);

        /// <summary>Most open cursors per index (<c>INDEX_CURSOR_LIMIT</c>).</summary>
        internal static long IndexCursorLimit => Number("INDEX_CURSOR_LIMIT", 128);

        /// <summary>BM25STD.TANH stretch factor (<c>BM25STD_TANH_FACTOR</c>).</summary>
        internal static int TanhFactor => (int)Number("BM25STD_TANH_FACTOR", 4);

        /// <summary>Query timeout in milliseconds (<c>TIMEOUT</c>).</summary>
        internal static long TimeoutMs => Number("TIMEOUT", 500);

        /// <summary>Whether a timeout fails the query (<c>ON_TIMEOUT FAIL</c>) instead of returning partial results.</summary>
        internal static bool FailOnTimeout => String.Equals(Get("ON_TIMEOUT"), "fail", StringComparison.OrdinalIgnoreCase);

        #endregion

        #region Private-Members

        private static readonly object _Sync = new object();
        private static readonly List<SearchConfigEntry> _Entries = new List<SearchConfigEntry>
            {
                new SearchConfigEntry("EXTLOAD", "Load extension scoring/expansion module", "", false),
                new SearchConfigEntry("NOGC", "Disable garbage collection (for this process)", "false", false),
                new SearchConfigEntry("MINPREFIX", "Set the minimum prefix for expansions (`*`)", "2", true),
                new SearchConfigEntry("MINSTEMLEN", "Set the minimum word length to stem (default 4)", "4", true),
                new SearchConfigEntry("FORKGC_SLEEP_BEFORE_EXIT", "set the amount of seconds for the fork GC to sleep before exists, should always be set to 0 (other then on tests).", "0", false),
                new SearchConfigEntry("MAXDOCTABLESIZE", "Maximum runtime document table size (for this process)", "1000000", false),
                new SearchConfigEntry("MAXSEARCHRESULTS", "Maximum number of results from ft.search command", "1000000", true),
                new SearchConfigEntry("MAXAGGREGATERESULTS", "Maximum number of results from ft.aggregate command", "unlimited", true),
                new SearchConfigEntry("MAX_AGGREGATE_GROUPS", "Maximum number of GROUPBY groups materialized by ft.aggregate command", "1000000", true),
                new SearchConfigEntry("MAXEXPANSIONS", "Maximum prefix expansions to be used in a query", "200", true),
                new SearchConfigEntry("MAXPREFIXEXPANSIONS", "Maximum prefix expansions to be used in a query", "200", true),
                new SearchConfigEntry("TIMEOUT", "Query (search) timeout", "500", true),
                new SearchConfigEntry("_MAX_FOREGROUND_TIMEOUT_LIMIT", "Maximum allowed value (ms) for search-timeout and per-query TIMEOUT when workers are disabled (0 = unlimited)", "60000", true),
                new SearchConfigEntry("WORKERS", "Number of worker threads to use for query processing and background tasks. Default is 0. This configuration also affects the number of connections per shard. See CONN_PER_SHARD.", "16", true),
                new SearchConfigEntry("MIN_OPERATION_WORKERS", "Number of worker threads to use for background tasks when the server is in an operation event. Default is 4", "4", false),
                new SearchConfigEntry("WORKER_THREADS", "Deprecated, see WORKERS and MIN_OPERATION_WORKERS", "0", false),
                new SearchConfigEntry("MT_MODE", "Deprecated, see WORKERS and MIN_OPERATION_WORKERS", "MT_MODE_OFF", false),
                new SearchConfigEntry("TIERED_HNSW_BUFFER_LIMIT", "Use for setting the buffer limit threshold for vector similarity tiered HNSW index, so that when vectors are indexed in the background (the workers pool is not empty), and the number of vectors waiting in the buffer to be indexed exceeds this limit, we insert new vectors directly into HNSW", "1024", false),
                new SearchConfigEntry("PRIVILEGED_THREADS_NUM", "Deprecated. See `WORKERS_PRIORITY_BIAS_THRESHOLD`", "1", false),
                new SearchConfigEntry("WORKERS_PRIORITY_BIAS_THRESHOLD", "The number of high priority tasks to be executed at any given time by the worker thread pool, before executing low priority tasks. After this number of high priority tasks are being executed, the worker thread pool will execute high and low priority tasks alternately.", "1", true),
                new SearchConfigEntry("FRISOINI", "Path to Chinese dictionary configuration file (for Chinese tokenization)", "", false),
                new SearchConfigEntry("DEFAULT_SCORER", "Default scorer to use when no scorer is specified in queries", "BM25STD", true),
                new SearchConfigEntry("ON_TIMEOUT", "Action to perform when search timeout is exceeded (choose RETURN or FAIL)", "return", true),
                new SearchConfigEntry("GCSCANSIZE", "Scan this many documents at a time during every GC iteration", "100", true),
                new SearchConfigEntry("MIN_PHONETIC_TERM_LEN", "Minimum length of term to be considered for phonetic matching", "3", true),
                new SearchConfigEntry("GC_POLICY", "gc policy to use (DEFAULT/LEGACY)", "fork", false),
                new SearchConfigEntry("FORK_GC_RUN_INTERVAL", "interval (in seconds) in which to run the fork gc (relevant only when fork gc is used)", "30", true),
                new SearchConfigEntry("FORK_GC_CLEAN_THRESHOLD", "the fork gc will only start to clean when the number of not cleaned document will exceed this threshold", "100", true),
                new SearchConfigEntry("FORK_GC_RETRY_INTERVAL", "interval (in seconds) in which to retry running the forkgc after failure.", "5", true),
                new SearchConfigEntry("FORK_GC_CLEAN_NUMERIC_EMPTY_NODES", "clean empty nodes from numeric tree", "true", true),
                new SearchConfigEntry("_FORK_GC_CLEAN_NUMERIC_EMPTY_NODES", "clean empty nodes from numeric tree", "true", true),
                new SearchConfigEntry("UNION_ITERATOR_HEAP", "minimum number of iterators in a union from which the iterator willswitch to heap based implementation.", "20", true),
                new SearchConfigEntry("CURSOR_MAX_IDLE", "max idle time allowed to be set for cursor, setting it height might cause high memory consumption.", "300000", true),
                new SearchConfigEntry("INDEX_CURSOR_LIMIT", "Max number of cursors for a given index that can be opened inside of a shard. Default is 128", "128", true),
                new SearchConfigEntry("NO_MEM_POOLS", "Set RediSearch to run without memory pools", "false", false),
                new SearchConfigEntry("PARTIAL_INDEXED_DOCS", "Deprecated, has no effect. Partial hash updates are now optimized via subkey notifications, with no configuration", "false", true),
                new SearchConfigEntry("UPGRADE_INDEX", "Relevant only when loading an v1.x rdb, specify argument for upgrading the index.", "Upgrade config for upgrading", false),
                new SearchConfigEntry("_NUMERIC_COMPRESS", "Enable legacy compression of double to float.", "false", false),
                new SearchConfigEntry("_FREE_RESOURCE_ON_THREAD", "Determine whether some index resources are free on a second thread.", "true", false),
                new SearchConfigEntry("_PRINT_PROFILE_CLOCK", "Disable print of time for ft.profile. For testing only.", "true", true),
                new SearchConfigEntry("RAW_DOCID_ENCODING", "Disable compression for DocID inverted index. Boost CPU performance.", "false", false),
                new SearchConfigEntry("_NUMERIC_RANGES_PARENTS", "Keep numeric ranges in numeric tree parent nodes of leafs for `x` generations.", "0", true),
                new SearchConfigEntry("DEFAULT_DIALECT", "Set RediSearch default dialect version through the lifetime of the server.", "1", true),
                new SearchConfigEntry("VSS_MAX_RESIZE", "Set RediSearch vector indexes max resize (in bytes).", "0", true),
                new SearchConfigEntry("MULTI_TEXT_SLOP", "Set RediSearch delta used to increase positional offsets between array slots for multi text values.Can control the level of separation between phrases in different array slots (related to the SLOP parameter of ft.search command)", "100", true),
                new SearchConfigEntry("BG_INDEX_SLEEP_GAP", "The number of iterations to run while performing background indexing before we call usleep(1) (sleep for 1 micro-second) and make sure that we allow redis process other commands.", "100", true),
                new SearchConfigEntry("_PRIORITIZE_INTERSECT_UNION_CHILDREN", "Intersection iterator orders the children iterators by their relative estimated number of results in ascending order, so that if we see first iterators with a lower count of results we will skip a larger number of results, which translates into faster iteration. If this flag is set, we use this optimization in a way where union iterators are being factorize by the number of their own children, so that we sort by the number of children times the overall estimated number of results instead.", "false", true),
                new SearchConfigEntry("ENABLE_UNSTABLE_FEATURES", "Enable unstable features.", "false", true),
                new SearchConfigEntry("OPTIMIZE_PARTIAL_UPDATE", "When enabled (default), an update that leaves a VECTOR field's value unchanged, or an FT.ALTER backfill that leaves a GEOSHAPE field's value unchanged, moves the field's existing index entry onto the document's new doc-id instead of deleting and re-adding it.", "true", true),
                new SearchConfigEntry("_BG_INDEX_MEM_PCT_THR", "Set the percentage of memory usage threshold (out of maxmemory) at which background indexing will stop. The default is 100 percent.", "100", true),
                new SearchConfigEntry("BM25STD_TANH_FACTOR", "Set the BM25STD.TANH stretch factor. This is an integer value that divides the argument of the tanh function that is used to normalize the score computed by the BM25STD scorer.The default value is 4.", "4", true),
                new SearchConfigEntry("_BG_INDEX_OOM_PAUSE_TIME", "Set the time (in seconds) given to the background indexing thread to sleep when it reaches the memory limit, giving time to reallocate memory.The default value is 5 seconds in Redis Enterprise, 0 in Redis OS.", "0", true),
                new SearchConfigEntry("INDEXER_YIELD_EVERY_OPS", "The number of operations to perform before yielding to Redis during indexing while loading", "1000", true),
                new SearchConfigEntry("BG_INDEX_SLEEP_DURATION_US", "Sleep duration in microseconds during background indexing periodic sleep (max 999999, usleep POSIX limit)", "1", true),
                new SearchConfigEntry("ON_OOM", "Action to perform when search OOM is exceeded (choose RETURN, FAIL or IGNORE)", "return", true),
                new SearchConfigEntry("_MIN_TRIM_DELAY_MS", "Minimum delay before checking trimming state after slot migration (in milliseconds)", "2000", true),
                new SearchConfigEntry("_MAX_TRIM_DELAY_MS", "Maximum delay before enabling trimming after slot migration (in milliseconds)", "5000", true),
                new SearchConfigEntry("_TRIMMING_STATE_CHECK_DELAY_MS", "Delay between trimming state checks (in milliseconds)", "100", true),
                new SearchConfigEntry("_SIMULATE_IN_FLEX", "Simulate working under Flex conditions. This is used for testing only.", "false", true),
                new SearchConfigEntry("search-disk-drop-read-cache", "Drop OS read cache after each SpeedB read (yes/no, default no)", "false", false),
                new SearchConfigEntry("search-disk-use-direct-reads", "Use O_DIRECT for SpeedB reads (yes/no, default no)", "false", false),
                new SearchConfigEntry("PARTITIONS", "Number of RediSearch partitions to use", "AUTO", false),
                new SearchConfigEntry("CLUSTER_TIMEOUT", "Cluster synchronization timeout", "0", true),
                new SearchConfigEntry("OSS_GLOBAL_PASSWORD", "Deprecated, Global oss cluster password that will be used to connect to other shards", "Password: *******", false),
                new SearchConfigEntry("CONN_PER_SHARD", "Number of connections to each shard in the cluster. Default to 0. If 0, the number of connections is set to `WORKERS` + 1.", "0", false),
                new SearchConfigEntry("CURSOR_REPLY_THRESHOLD", "Maximum number of replies to accumulate before triggering `_FT.CURSOR READ` on the shards", "1", true),
                new SearchConfigEntry("SEARCH_THREADS", "Sets the number of search threads in the coordinator thread pool", "20", false),
                new SearchConfigEntry("SEARCH_IO_THREADS", "Sets the number of I/O threads in the coordinator", "1", false),
                new SearchConfigEntry("TOPOLOGY_VALIDATION_TIMEOUT", "Sets the timeout for topology validation (in milliseconds). After this timeout, any pending requests will be processed, even if the topology is not fully connected. Default is 30000 (30 seconds). 0 means no timeout.", "30000", true),
                new SearchConfigEntry("CONNECT_TIMEOUT", "Sets the per-attempt timeout for inter-shard connection setup (in milliseconds). Bounds the TCP+TLS handshake so a blackholed SYN does not stall a connection indefinitely. Default is 10000 (10 seconds). 0 disables the timeout.", "10000", true),
            };

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Every option, in RediSearch's order.
        /// </summary>
        /// <returns>Entries (copies).</returns>
        internal static List<SearchConfigEntry> All()
        {
            lock (_Sync)
            {
                List<SearchConfigEntry> list = new List<SearchConfigEntry>(_Entries.Count);
                foreach (SearchConfigEntry e in _Entries) list.Add(new SearchConfigEntry(e.Name, e.Description, e.Value, e.Modifiable));
                return list;
            }
        }

        /// <summary>
        /// An option's current value, or null when unknown (names are matched ignoring case).
        /// </summary>
        /// <param name="name">Option name.</param>
        /// <returns>Value or null.</returns>
        internal static string? Get(string name)
        {
            lock (_Sync)
            {
                SearchConfigEntry? e = Find(name);
                return e?.Value;
            }
        }

        /// <summary>
        /// Set an option.
        /// </summary>
        /// <param name="name">Option name.</param>
        /// <param name="value">New value.</param>
        /// <returns>Null on success, otherwise the error text.</returns>
        internal static string? Set(string name, string value)
        {
            lock (_Sync)
            {
                SearchConfigEntry? e = Find(name);
                if (e == null) return SearchErrors.ConfigNoSuchOption;
                if (!e.Modifiable) return SearchErrors.ConfigNotModifiable;
                string? normalized = Normalize(e, value);
                if (normalized == null) return SearchErrors.ParseArgs("Could not convert argument to expected type");
                e.Value = normalized;
                if (String.Equals(e.Name, "DEFAULT_DIALECT", StringComparison.Ordinal)) SearchCommandParser.DefaultDialect = Int32.Parse(normalized, CultureInfo.InvariantCulture);
                if (String.Equals(e.Name, "MAXSEARCHRESULTS", StringComparison.Ordinal)) SearchCommandParser.MaxSearchResults = Int64.Parse(normalized, CultureInfo.InvariantCulture);
                if (String.Equals(e.Name, "MAXAGGREGATERESULTS", StringComparison.Ordinal)) SearchCommandParser.MaxAggregateResults = normalized == "unlimited" ? 2147483648L : Int64.Parse(normalized, CultureInfo.InvariantCulture);
                return null;
            }
        }

        #endregion

        #region Private-Methods

        private static SearchConfigEntry? Find(string name)
        {
            foreach (SearchConfigEntry e in _Entries)
            {
                if (String.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)) return e;
            }
            return null;
        }

        private static long Number(string name, long fallback)
        {
            string? text = Get(name);
            long value;
            if (text != null && Int64.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)) return value;
            return fallback;
        }

        private static string? Normalize(SearchConfigEntry e, string value)
        {
            string current = e.Value ?? String.Empty;
            long number;
            if (current == "true" || current == "false")
            {
                string v = value.ToLowerInvariant();
                if (v == "true" || v == "yes") return "true";
                if (v == "false" || v == "no") return "false";
                return null;
            }
            if (String.Equals(e.Name, "MAXAGGREGATERESULTS", StringComparison.Ordinal) && String.Equals(value, "unlimited", StringComparison.OrdinalIgnoreCase)) return "unlimited";
            if (Int64.TryParse(current, NumberStyles.Integer, CultureInfo.InvariantCulture, out number) || current == "unlimited")
            {
                if (!Int64.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out number) || number < 0) return null;
                if (String.Equals(e.Name, "DEFAULT_DIALECT", StringComparison.Ordinal) && (number < SearchCommandParser.MinDialect || number > SearchCommandParser.MaxDialect)) return null;
                return number.ToString(CultureInfo.InvariantCulture);
            }
            if (String.Equals(e.Name, "ON_TIMEOUT", StringComparison.Ordinal))
            {
                string v = value.ToLowerInvariant();
                return v == "return" || v == "fail" ? v : null;
            }
            if (String.Equals(e.Name, "ON_OOM", StringComparison.Ordinal))
            {
                string v = value.ToLowerInvariant();
                return v == "return" || v == "fail" || v == "ignore" ? v : null;
            }
            if (String.Equals(e.Name, "DEFAULT_SCORER", StringComparison.Ordinal))
            {
                return PepperX.Core.DataTypes.Search.Scoring.SearchScorer.Get(value) != null ? value : null;
            }
            return value;
        }

        #endregion
    }
}
