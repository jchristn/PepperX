namespace PepperX.Core.DataTypes.Search.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Search.Aggregate;
    using PepperX.Core.DataTypes.Search.Index;
    using PepperX.Core.Memory;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// One index of a container as an engine holds it: the definition (and the <c>FT.CREATE</c>/<c>FT.ALTER</c>
    /// arguments it came from, which is what Durable mode persists), the in-memory index, aliases, synonyms, the
    /// background build's progress, and the statistics <c>FT.INFO</c> reports. The index is not thread-safe, so every
    /// read and write goes through <see cref="Read{T}"/> and <see cref="Write"/> (a reader/writer lock, never held
    /// across an await).
    /// </summary>
    internal sealed class SearchIndexHandle
    {
        #region Internal-Members

        /// <summary>Index name.</summary>
        internal string Name { get; }

        /// <summary>Durable row id (0 in Memory mode).</summary>
        internal long Id { get; set; } = 0;

        /// <summary>Durable definition version (bumped by <c>FT.ALTER</c>).</summary>
        internal long Version { get; set; } = 1;

        /// <summary>The <c>search_indexes</c> row id (Durable), or empty.</summary>
        internal string StorageId { get; set; } = String.Empty;

        /// <summary>Keys the change log applied while a background load ran (the load skips them), or null.</summary>
        internal HashSet<string>? LoadTouched { get; set; } = null;

        /// <summary>The definition.</summary>
        internal SearchIndexDefinition Definition { get; private set; }

        /// <summary>The <c>FT.CREATE</c> arguments.</summary>
        internal List<byte[]> CreateArguments { get; }

        /// <summary>Each <c>FT.ALTER</c>'s arguments, in order.</summary>
        internal List<List<byte[]>> AlterArguments { get; } = new List<List<byte[]>>();

        /// <summary>Aliases pointing at this index.</summary>
        internal List<string> Aliases { get; } = new List<string>();

        /// <summary>Synonym groups.</summary>
        internal SearchSynonymMap Synonyms { get; private set; } = new SearchSynonymMap();

        /// <summary>Whether a background build is running.</summary>
        internal bool Indexing => Volatile.Read(ref _Indexing) != 0;

        /// <summary>Keys the running build has to visit.</summary>
        internal long ScanTotal => Interlocked.Read(ref _ScanTotal);

        /// <summary>Keys the running build has visited.</summary>
        internal long ScanDone => Interlocked.Read(ref _ScanDone);

        /// <summary>Documents that failed to index (<c>hash_indexing_failures</c>).</summary>
        internal long IndexingFailures => Interlocked.Read(ref _Failures);

        /// <summary>The last indexing error, or null.</summary>
        internal string? LastError { get; private set; } = null;

        /// <summary>The key of the last indexing error, or null.</summary>
        internal string? LastErrorKey { get; private set; } = null;

        /// <summary>Queries run (<c>number_of_uses</c>).</summary>
        internal long Uses => Interlocked.Read(ref _Uses);

        /// <summary>Administrative operations (<c>number_of_admin_ops</c>).</summary>
        internal long AdminOps => Interlocked.Read(ref _AdminOps);

        /// <summary>Total milliseconds spent indexing.</summary>
        internal double IndexingMs { get; private set; } = 0;

        /// <summary>Queries per dialect (index 1 to 4).</summary>
        internal long[] DialectUses { get; } = new long[5];

        /// <summary>Build generation: a newer build cancels an older one.</summary>
        internal long Generation => Interlocked.Read(ref _Generation);

        /// <summary>Durable: the database snapshot that the cache is synchronized to (text).</summary>
        internal string SyncedSnapshot { get; set; } = String.Empty;

        /// <summary>Durable: the catalog version that the creation of the index gave its container, or null when not known.</summary>
        internal long? CreatedVersion { get; set; } = null;

        /// <summary>
        /// Durable: <c>max_doc_id</c> as every node counts it from the change log, or -1 to report the index's own.
        /// </summary>
        internal long SharedMaxDocId { get; set; } = -1;

        /// <summary>
        /// Whether <c>hash_indexing_failures</c> reports the documents that fail now rather than every failure so far (Durable, where
        /// a node that synchronizes less often sees fewer of the writes in between).
        /// </summary>
        internal bool ReportsFailingNow { get; set; } = false;

        /// <summary>The failures <c>FT.INFO</c> reports: see <see cref="ReportsFailingNow"/>.</summary>
        internal long ReportedFailures
        {
            get
            {
                if (!ReportsFailingNow) return IndexingFailures;
                _Lock.EnterReadLock();
                try
                {
                    return _Failing.Count;
                }
                finally
                {
                    _Lock.ExitReadLock();
                }
            }
        }

        /// <summary>Durable: when the cache last synchronized.</summary>
        internal DateTime LastSyncUtc { get; set; } = DateTime.MinValue;

        /// <summary>Durable: whether the cache holds a full load (or is being loaded).</summary>
        internal bool Loaded { get; set; } = false;

        /// <summary>Durable: serializes cache synchronization.</summary>
        internal SemaphoreSlim SyncGate { get; } = new SemaphoreSlim(1, 1);

        /// <summary>Bytes this index has charged against Memory mode's limit.</summary>
        internal long ChargedBytes { get; set; } = 0;

        /// <summary>
        /// The index is gone: what a build or a write still adds to it is not charged (Memory mode). Guarded by the handle.
        /// </summary>
        internal bool IsDropped { get; set; } = false;

        /// <summary>
        /// Whether every write reads the whole hash again, and all of its values (default false). Tests compare such an index with
        /// one that keeps what did not change.
        /// </summary>
        internal bool ReadsEverything
        {
            get
            {
                return _ReadsEverything;
            }
            set
            {
                _ReadsEverything = value;
                Write(index => index.ReusesUnchanged = !value);
            }
        }

        #endregion

        #region Private-Members

        private readonly ReaderWriterLockSlim _Lock = new ReaderWriterLockSlim(LockRecursionPolicy.NoRecursion);
        private MemorySearchIndex _Index;
        private ApplyExpression? _Filter = null;
        private bool _FilterParsed = false;
        private SearchHashFields? _HashFields = null;
        private bool _ReadsEverything = false;
        private int _Indexing = 0;
        private long _ScanTotal = 0;
        private long _ScanDone = 0;
        private long _Failures = 0;
        private long _Uses = 0;
        private long _AdminOps = 0;
        private long _Generation = 0;
        private readonly Dictionary<string, long> _Due = new Dictionary<string, long>(StringComparer.Ordinal);
        private readonly HashSet<string> _Failing = new HashSet<string>(StringComparer.Ordinal);
        private long _NextDue = Int64.MaxValue;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="name">Index name.</param>
        /// <param name="definition">Definition.</param>
        /// <param name="createArguments">The <c>FT.CREATE</c> arguments.</param>
        internal SearchIndexHandle(string name, SearchIndexDefinition definition, List<byte[]> createArguments)
        {
            Name = name ?? throw new ArgumentNullException(nameof(name));
            Definition = definition ?? throw new ArgumentNullException(nameof(definition));
            CreateArguments = createArguments ?? new List<byte[]>();
            _Index = NewIndex(definition);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Run a read against the index under the read lock.
        /// </summary>
        /// <typeparam name="T">Result type.</typeparam>
        /// <param name="read">Read.</param>
        /// <returns>Result.</returns>
        internal T Read<T>(Func<MemorySearchIndex, T> read)
        {
            _Lock.EnterReadLock();
            try
            {
                return read(_Index);
            }
            finally
            {
                _Lock.ExitReadLock();
            }
        }

        /// <summary>
        /// Run a change against the index under the write lock.
        /// </summary>
        /// <param name="write">Change.</param>
        internal void Write(Action<MemorySearchIndex> write)
        {
            _Lock.EnterWriteLock();
            try
            {
                write(_Index);
            }
            finally
            {
                _Lock.ExitWriteLock();
            }
        }

        /// <summary>
        /// Whether a key falls under the index's prefixes.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <returns>True when covered.</returns>
        internal bool CoversKey(string key)
        {
            return Definition.CoversKey(key);
        }

        /// <summary>
        /// The parsed <c>FILTER</c> expression, or null (none, or it does not parse: then every document passes).
        /// </summary>
        /// <returns>Expression or null.</returns>
        internal ApplyExpression? Filter()
        {
            if (_FilterParsed) return _Filter;
            if (!String.IsNullOrEmpty(Definition.Filter))
            {
                try
                {
                    _Filter = CommandBudget.Under(null, () => ApplyExpression.Parse(Definition.Filter!));
                }
                catch (SearchExpressionException)
                {
                    _Filter = null;
                }
            }
            _FilterParsed = true;
            return _Filter;
        }

        /// <summary>
        /// The hash fields that the index reads, its <c>FILTER</c> included, or null when it has to see all fields.
        /// </summary>
        /// <returns>Field names, or null.</returns>
        internal List<ByteKey>? HashFields()
        {
            if (_ReadsEverything) return null;
            SearchIndexDefinition definition = Definition;
            SearchHashFields? known = _HashFields;
            if (known == null || !ReferenceEquals(known.Definition, definition))
            {
                known = new SearchHashFields(definition, Filter());
                _HashFields = known;
            }
            return known.Names;
        }

        /// <summary>
        /// Index or re-index a document, or remove it when <paramref name="document"/> is null. A document that
        /// fails to index is left out and counted. <paramref name="dueMs"/> is when the document must be looked at
        /// again (its key's or a field's expiry), or 0.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="document">Document, or null to remove.</param>
        /// <param name="dueMs">Unix milliseconds of the next expiry, or 0.</param>
        /// <returns>The change in <see cref="MemorySearchIndex.EstimatedBytes"/>.</returns>
        internal long Apply(string key, ISearchDocument? document, long dueMs)
        {
            long delta = 0;
            int indexed = 0;
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            _Lock.EnterWriteLock();
            try
            {
                long before = _Index.EstimatedBytes;
                if (document == null)
                {
                    _Index.Remove(key);
                    _Failing.Remove(key);
                    ForgetDue(key);
                }
                else
                {
                    string? error;
                    long id = _Index.Upsert(document, out error);
                    indexed = id == 0 ? -1 : 1;
                    if (id == 0)
                    {
                        Interlocked.Increment(ref _Failures);
                        _Failing.Add(key);
                        LastError = error;
                        LastErrorKey = key;
                        ForgetDue(key);
                    }
                    else if (dueMs > 0)
                    {
                        _Failing.Remove(key);
                        _Due[key] = dueMs;
                        if (dueMs < _NextDue) _NextDue = dueMs;
                    }
                    else
                    {
                        _Failing.Remove(key);
                        ForgetDue(key);
                    }
                }
                delta = _Index.EstimatedBytes - before;
                IndexingMs += System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            }
            finally
            {
                _Lock.ExitWriteLock();
            }
            if (indexed != 0) SearchTelemetry.RecordIndexed(indexed > 0);
            return delta;
        }

        /// <summary>
        /// Count a document that could not be indexed for a reason outside the index, and remove what the index had of it.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="error">Error text.</param>
        /// <returns>The change in <see cref="MemorySearchIndex.EstimatedBytes"/>.</returns>
        internal long Fail(string key, string error)
        {
            long delta;
            _Lock.EnterWriteLock();
            try
            {
                long before = _Index.EstimatedBytes;
                _Index.Remove(key);
                ForgetDue(key);
                Interlocked.Increment(ref _Failures);
                _Failing.Add(key);
                LastError = error;
                LastErrorKey = key;
                delta = _Index.EstimatedBytes - before;
            }
            finally
            {
                _Lock.ExitWriteLock();
            }
            SearchTelemetry.RecordIndexed(false);
            return delta;
        }

        /// <summary>
        /// Keys whose expiry (of the key or a field) is due at <paramref name="nowMs"/>.
        /// </summary>
        /// <param name="nowMs">Now in Unix milliseconds.</param>
        /// <returns>Keys (empty when none).</returns>
        internal List<string> DueKeys(long nowMs)
        {
            List<string> due = new List<string>();
            _Lock.EnterReadLock();
            try
            {
                if (_NextDue > nowMs) return due;
                long next = Int64.MaxValue;
                foreach (KeyValuePair<string, long> kv in _Due)
                {
                    if (kv.Value <= nowMs) due.Add(kv.Key);
                    else if (kv.Value < next) next = kv.Value;
                }
                if (due.Count == 0) _NextDue = next;
            }
            finally
            {
                _Lock.ExitReadLock();
            }
            return due;
        }

        /// <summary>
        /// Replace the definition (after <c>FT.ALTER</c>) and start over with an empty index.
        /// </summary>
        /// <param name="definition">New definition.</param>
        internal void Reset(SearchIndexDefinition definition)
        {
            _Lock.EnterWriteLock();
            try
            {
                Definition = definition;
                _Index = NewIndex(definition);
                _Filter = null;
                _FilterParsed = false;
                _Due.Clear();
                _Failing.Clear();
                _NextDue = Int64.MaxValue;
            }
            finally
            {
                _Lock.ExitWriteLock();
            }
        }

        /// <summary>
        /// An empty index beside this one, with another definition or synonyms, to fill and then <see cref="Adopt"/>.
        /// </summary>
        /// <param name="definition">Definition.</param>
        /// <param name="synonyms">Synonyms.</param>
        /// <returns>Index that no command sees.</returns>
        internal SearchIndexHandle Aside(SearchIndexDefinition definition, SearchSynonymMap synonyms)
        {
            SearchIndexHandle aside = new SearchIndexHandle(Name, definition, CreateArguments);
            aside._ReadsEverything = _ReadsEverything;
            aside.Synonyms = synonyms;
            aside._Index = aside.NewIndex(definition);
            return aside;
        }

        /// <summary>
        /// Take the definition, synonyms, documents and failures of an index that <see cref="Aside"/> made, in place of this
        /// index's. A build of this index that still runs stops.
        /// </summary>
        /// <param name="aside">Filled index.</param>
        internal void Adopt(SearchIndexHandle aside)
        {
            CancelBuild();
            _Lock.EnterWriteLock();
            try
            {
                Definition = aside.Definition;
                Synonyms = aside.Synonyms;
                _Index = aside._Index;
                _Filter = aside._Filter;
                _FilterParsed = aside._FilterParsed;
                _HashFields = aside._HashFields;
                _Due.Clear();
                foreach (KeyValuePair<string, long> due in aside._Due) _Due[due.Key] = due.Value;
                _NextDue = aside._NextDue;
                _Failing.Clear();
                _Failing.UnionWith(aside._Failing);
                if (aside.IndexingFailures > 0)
                {
                    Interlocked.Add(ref _Failures, aside.IndexingFailures);
                    LastError = aside.LastError;
                    LastErrorKey = aside.LastErrorKey;
                }
            }
            finally
            {
                _Lock.ExitWriteLock();
            }
        }

        /// <summary>
        /// Replace the synonym map (the caller rebuilds the index afterwards).
        /// </summary>
        /// <param name="map">Map.</param>
        internal void SetSynonyms(SearchSynonymMap map)
        {
            Synonyms = map;
            _Lock.EnterWriteLock();
            try
            {
                _Index.Synonyms = map.TermCount > 0 ? map.GroupTerms : null;
            }
            finally
            {
                _Lock.ExitWriteLock();
            }
        }

        /// <summary>
        /// Start a build: bump the generation and mark the index as indexing.
        /// </summary>
        /// <param name="total">Keys to visit.</param>
        /// <returns>The build's generation.</returns>
        internal long BeginBuild(long total)
        {
            long generation = Interlocked.Increment(ref _Generation);
            Interlocked.Exchange(ref _ScanTotal, total);
            Interlocked.Exchange(ref _ScanDone, 0);
            Volatile.Write(ref _Indexing, 1);
            return generation;
        }

        /// <summary>
        /// Count visited keys of the build of <paramref name="generation"/>.
        /// </summary>
        /// <param name="generation">Build generation.</param>
        /// <param name="count">Keys.</param>
        internal void Progress(long generation, long count)
        {
            if (Generation != generation) return;
            Interlocked.Add(ref _ScanDone, count);
        }

        /// <summary>
        /// Finish the build of <paramref name="generation"/> (ignored when a newer build started).
        /// </summary>
        /// <param name="generation">Build generation.</param>
        internal void EndBuild(long generation)
        {
            if (Generation != generation) return;
            Volatile.Write(ref _Indexing, 0);
        }

        /// <summary>
        /// Cancel any running build.
        /// </summary>
        internal void CancelBuild()
        {
            Interlocked.Increment(ref _Generation);
            Volatile.Write(ref _Indexing, 0);
        }

        /// <summary>
        /// Count a query and its dialect.
        /// </summary>
        /// <param name="dialect">Dialect 1 to 4.</param>
        internal void CountUse(int dialect)
        {
            Interlocked.Increment(ref _Uses);
            if (dialect >= 1 && dialect < DialectUses.Length) Interlocked.Increment(ref DialectUses[dialect]);
        }

        /// <summary>
        /// Count an administrative operation.
        /// </summary>
        internal void CountAdmin()
        {
            Interlocked.Increment(ref _AdminOps);
        }

        #endregion

        #region Private-Methods

        private MemorySearchIndex NewIndex(SearchIndexDefinition definition)
        {
            MemorySearchIndex index = new MemorySearchIndex(definition);
            index.RetainSources = false;
            index.ReusesUnchanged = !_ReadsEverything;
            index.MinTermPrefix = SearchConfiguration.MinPrefix;
            index.MaxPrefixExpansions = SearchConfiguration.MaxExpansions;
            index.MultiTextOffsetDelta = SearchConfiguration.MultiTextSlop;
            if (Synonyms != null && Synonyms.TermCount > 0) index.Synonyms = Synonyms.GroupTerms;
            return index;
        }

        private void ForgetDue(string key)
        {
            if (_Due.Remove(key) && _Due.Count == 0) _NextDue = Int64.MaxValue;
        }

        #endregion
    }
}
