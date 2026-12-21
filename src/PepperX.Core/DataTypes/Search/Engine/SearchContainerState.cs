namespace PepperX.Core.DataTypes.Search.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Threading;

    /// <summary>
    /// The Query Engine state of one container: its indexes by name, aliases, dictionaries, and aggregation cursors.
    /// The catalog is guarded by <see cref="Sync"/> (never held across an await); each index guards itself.
    /// </summary>
    internal sealed class SearchContainerState
    {
        #region Internal-Members

        /// <summary>Container id.</summary>
        internal string ContainerId { get; }

        /// <summary>Catalog lock.</summary>
        internal object Sync { get; } = new object();

        /// <summary>Number of indexes (read without the lock on the write path).</summary>
        internal int Count => Volatile.Read(ref _Count);

        /// <summary>Aggregation cursors.</summary>
        internal SearchCursorTable Cursors { get; } = new SearchCursorTable();

        /// <summary>Durable: when the catalog was last read from PostgreSQL.</summary>
        internal DateTime CatalogReadUtc { get; set; } = DateTime.MinValue;

        #endregion

        #region Private-Members

        private readonly Dictionary<string, SearchIndexHandle> _Indexes = new Dictionary<string, SearchIndexHandle>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _Aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, SortedSet<string>> _Dictionaries = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        private SearchIndexHandle[] _Snapshot = Array.Empty<SearchIndexHandle>();
        private int _Count = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="containerId">Container id.</param>
        internal SearchContainerState(string containerId)
        {
            ContainerId = containerId;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The indexes, as an array safe to enumerate without the lock.
        /// </summary>
        /// <returns>Indexes.</returns>
        internal SearchIndexHandle[] Handles()
        {
            return Volatile.Read(ref _Snapshot);
        }

        /// <summary>
        /// An index by name (not alias), or null. Caller holds <see cref="Sync"/> or accepts a racy read.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>Index or null.</returns>
        internal SearchIndexHandle? Get(string name)
        {
            lock (Sync)
            {
                SearchIndexHandle? h;
                return _Indexes.TryGetValue(name, out h) ? h : null;
            }
        }

        /// <summary>
        /// An index by name or alias, or null.
        /// </summary>
        /// <param name="nameOrAlias">Name or alias.</param>
        /// <returns>Index or null.</returns>
        internal SearchIndexHandle? Resolve(string nameOrAlias)
        {
            lock (Sync)
            {
                SearchIndexHandle? h;
                if (_Indexes.TryGetValue(nameOrAlias, out h)) return h;
                string? target;
                if (_Aliases.TryGetValue(nameOrAlias, out target) && _Indexes.TryGetValue(target, out h)) return h;
                return null;
            }
        }

        /// <summary>
        /// Add an index. Caller holds <see cref="Sync"/>.
        /// </summary>
        /// <param name="handle">Index.</param>
        internal void AddLocked(SearchIndexHandle handle)
        {
            _Indexes[handle.Name] = handle;
            Publish();
        }

        /// <summary>
        /// Remove an index and its aliases. Caller holds <see cref="Sync"/>.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>The removed index, or null.</returns>
        internal SearchIndexHandle? RemoveLocked(string name)
        {
            SearchIndexHandle? h;
            if (!_Indexes.TryGetValue(name, out h)) return null;
            _Indexes.Remove(name);
            foreach (string alias in h.Aliases) _Aliases.Remove(alias);
            Publish();
            return h;
        }

        /// <summary>
        /// Whether a name is taken by an index. Caller holds <see cref="Sync"/>.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>True when an index has it.</returns>
        internal bool HasIndexLocked(string name)
        {
            return _Indexes.ContainsKey(name);
        }

        /// <summary>
        /// The index an alias points at, or null. Caller holds <see cref="Sync"/>.
        /// </summary>
        /// <param name="alias">Alias.</param>
        /// <returns>Index name or null.</returns>
        internal string? AliasTargetLocked(string alias)
        {
            string? target;
            return _Aliases.TryGetValue(alias, out target) ? target : null;
        }

        /// <summary>
        /// Point an alias at an index. Caller holds <see cref="Sync"/>.
        /// </summary>
        /// <param name="alias">Alias.</param>
        /// <param name="handle">Index.</param>
        internal void SetAliasLocked(string alias, SearchIndexHandle handle)
        {
            string? old;
            if (_Aliases.TryGetValue(alias, out old))
            {
                SearchIndexHandle? previous;
                if (_Indexes.TryGetValue(old, out previous)) previous.Aliases.Remove(alias);
            }
            _Aliases[alias] = handle.Name;
            if (!handle.Aliases.Contains(alias)) handle.Aliases.Add(alias);
        }

        /// <summary>
        /// Remove an alias. Caller holds <see cref="Sync"/>.
        /// </summary>
        /// <param name="alias">Alias.</param>
        internal void RemoveAliasLocked(string alias)
        {
            string? old;
            if (!_Aliases.TryGetValue(alias, out old)) return;
            _Aliases.Remove(alias);
            SearchIndexHandle? previous;
            if (_Indexes.TryGetValue(old, out previous)) previous.Aliases.Remove(alias);
        }

        /// <summary>
        /// Index names in creation order. Caller holds <see cref="Sync"/>.
        /// </summary>
        /// <returns>Names.</returns>
        internal List<string> NamesLocked()
        {
            return new List<string>(_Indexes.Keys);
        }

        /// <summary>
        /// Every alias with its target. Caller holds <see cref="Sync"/>.
        /// </summary>
        /// <returns>Pairs.</returns>
        internal List<KeyValuePair<string, string>> AliasesLocked()
        {
            return new List<KeyValuePair<string, string>>(_Aliases);
        }

        /// <summary>
        /// A dictionary's terms (created when <paramref name="create"/>), or null. Caller holds <see cref="Sync"/>.
        /// </summary>
        /// <param name="name">Dictionary name.</param>
        /// <param name="create">Create when missing.</param>
        /// <returns>Terms or null.</returns>
        internal SortedSet<string>? DictionaryLocked(string name, bool create)
        {
            SortedSet<string>? terms;
            if (_Dictionaries.TryGetValue(name, out terms)) return terms;
            if (!create) return null;
            terms = new SortedSet<string>(StringComparer.Ordinal);
            _Dictionaries[name] = terms;
            return terms;
        }

        /// <summary>
        /// Every dictionary with a copy of its terms, by name (a snapshot's catalog, SN10). Caller holds <see cref="Sync"/>.
        /// </summary>
        /// <returns>Dictionaries.</returns>
        internal Dictionary<string, List<string>> DictionariesLocked()
        {
            Dictionary<string, List<string>> copy = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, SortedSet<string>> kv in _Dictionaries) copy[kv.Key] = new List<string>(kv.Value);
            return copy;
        }

        /// <summary>
        /// Drop a dictionary. Caller holds <see cref="Sync"/>.
        /// </summary>
        /// <param name="name">Dictionary name.</param>
        internal void DropDictionaryLocked(string name)
        {
            _Dictionaries.Remove(name);
        }

        /// <summary>
        /// Replace every dictionary (Durable catalog reload). Caller holds <see cref="Sync"/>.
        /// </summary>
        /// <param name="dictionaries">Dictionaries.</param>
        internal void ReplaceDictionariesLocked(Dictionary<string, SortedSet<string>> dictionaries)
        {
            _Dictionaries.Clear();
            foreach (KeyValuePair<string, SortedSet<string>> kv in dictionaries) _Dictionaries[kv.Key] = kv.Value;
        }

        /// <summary>
        /// Drop every index and alias. Caller holds <see cref="Sync"/>.
        /// </summary>
        /// <returns>The dropped indexes.</returns>
        internal List<SearchIndexHandle> ClearLocked()
        {
            List<SearchIndexHandle> dropped = new List<SearchIndexHandle>(_Indexes.Values);
            _Indexes.Clear();
            _Aliases.Clear();
            Publish();
            return dropped;
        }

        #endregion

        #region Private-Methods

        private void Publish()
        {
            SearchIndexHandle[] snapshot = new SearchIndexHandle[_Indexes.Count];
            _Indexes.Values.CopyTo(snapshot, 0);
            Volatile.Write(ref _Snapshot, snapshot);
            Volatile.Write(ref _Count, snapshot.Length);
        }

        #endregion
    }
}
