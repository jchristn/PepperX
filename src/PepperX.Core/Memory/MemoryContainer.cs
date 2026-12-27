namespace PepperX.Core.Memory
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Threading;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.TimeSeries;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;

    /// <summary>
    /// One container of the Memory store: the <see cref="Container"/> model, its live entries, the ordered key
    /// index (for key-ordered paging, <c>KEYS</c>, and <c>SCAN</c>), label and tag inverted indexes, and live
    /// counters. Point reads are lock-free; structural changes (insert, remove, index maintenance) happen under
    /// <see cref="SyncRoot"/>, which is never held across an await, and only through <see cref="MemoryStore"/>.
    /// </summary>
    public sealed partial class MemoryContainer
    {
        #region Public-Members

        /// <summary>
        /// Container identifier.
        /// </summary>
        public string Id
        {
            get
            {
                return _Id;
            }
        }

        /// <summary>
        /// Lock for structural changes and index reads. Never held across an await.
        /// </summary>
        public object SyncRoot
        {
            get
            {
                return _Sync;
            }
        }

        /// <summary>
        /// Live entries (including expired entries not yet removed).
        /// </summary>
        public int EntryCount
        {
            get
            {
                return _Entries.Count;
            }
        }

        /// <summary>
        /// Object count, as the Durable <c>object_count</c> column keeps it.
        /// </summary>
        public long ObjectCount
        {
            get
            {
                return Interlocked.Read(ref _ObjectCount);
            }
        }

        /// <summary>
        /// Payload byte total, as the Durable <c>total_bytes</c> column keeps it.
        /// </summary>
        public long TotalBytes
        {
            get
            {
                return Interlocked.Read(ref _TotalBytes);
            }
        }

        /// <summary>
        /// Accounted bytes of the container's live entries.
        /// </summary>
        public long AccountedBytes
        {
            get
            {
                return Interlocked.Read(ref _AccountedBytes);
            }
        }

        /// <summary>
        /// Object ID of the root folder.
        /// </summary>
        public long RootObjectId
        {
            get
            {
                return Interlocked.Read(ref _RootObjectId);
            }
        }

        /// <summary>
        /// The container gate (D9): key commands of the data-type engine take its read side, container-wide
        /// commands its write side.
        /// </summary>
        public MemoryContainerGate Gate
        {
            get
            {
                return _Gate;
            }
        }

        /// <summary>
        /// True once the container has been deleted.
        /// </summary>
        public bool Removed
        {
            get
            {
                return Volatile.Read(ref _Removed);
            }
        }

        /// <summary>
        /// The container's time series label index (M11C), created on first use. <see cref="MemoryStore"/> keeps it
        /// current when a series is committed or removed by any path; <c>TS.ALTER</c> updates it through the engine.
        /// </summary>
        public TimeSeriesLabelIndex TimeSeriesIndex
        {
            get
            {
                TimeSeriesLabelIndex? index = Volatile.Read(ref _TimeSeriesIndex);
                if (index != null) return index;
                Interlocked.CompareExchange(ref _TimeSeriesIndex, new TimeSeriesLabelIndex(), null);
                return _TimeSeriesIndex!;
            }
        }

        /// <summary>
        /// Whether the time series label index has been created.
        /// </summary>
        public bool HasTimeSeriesIndex
        {
            get
            {
                return Volatile.Read(ref _TimeSeriesIndex) != null;
            }
        }

        /// <summary>
        /// The container's Query Engine catalog (M11E), created on first use. <see cref="MemoryStore"/> keeps its
        /// indexes current through <see cref="MemoryStore.SearchIndexer"/>.
        /// </summary>
        internal PepperX.Core.DataTypes.Search.Engine.SearchContainerState SearchState
        {
            get
            {
                PepperX.Core.DataTypes.Search.Engine.SearchContainerState? state = Volatile.Read(ref _SearchState);
                if (state != null) return state;
                Interlocked.CompareExchange(ref _SearchState, new PepperX.Core.DataTypes.Search.Engine.SearchContainerState(_Id), null);
                return _SearchState!;
            }
        }

        /// <summary>
        /// The container's search index count (0 before its catalog is first used).
        /// </summary>
        internal int SearchIndexCount
        {
            get
            {
                PepperX.Core.DataTypes.Search.Engine.SearchContainerState? state = Volatile.Read(ref _SearchState);
                return state == null ? 0 : state.Count;
            }
        }

        /// <summary>
        /// Whether the container has at least one search index.
        /// </summary>
        internal bool HasSearchIndexes
        {
            get
            {
                PepperX.Core.DataTypes.Search.Engine.SearchContainerState? state = Volatile.Read(ref _SearchState);
                return state != null && state.Count > 0;
            }
        }

        #endregion

        #region Private-Members

        private PepperX.Core.DataTypes.Search.Engine.SearchContainerState? _SearchState = null;
        private TimeSeriesLabelIndex? _TimeSeriesIndex = null;
        private readonly string _Id;
        private readonly object _Sync = new object();
        private readonly MemoryContainerGate _Gate = new MemoryContainerGate();
        private readonly Container _Model;
        private readonly ConcurrentDictionary<string, MemoryEntry> _Entries = new ConcurrentDictionary<string, MemoryEntry>(StringComparer.Ordinal);
        private readonly SortedSet<string> _KeyIndex = new SortedSet<string>(RedisKeyComparer.Instance);
        private readonly Dictionary<string, HashSet<MemoryEntry>> _LabelIndex = new Dictionary<string, HashSet<MemoryEntry>>(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<MemoryEntry>> _TagIndex = new Dictionary<string, HashSet<MemoryEntry>>(StringComparer.Ordinal);
        private long _ObjectCount = 0;
        private long _TotalBytes = 0;
        private long _AccountedBytes = 0;
        private bool _Removed = false;
        private long _RootObjectId = 0;
        private readonly long[] _KeysByType = new long[32];
        // Object versioning (V2): the noncurrent versions and delete markers of each key, oldest first, and the keys
        // that have any, in key order. Guarded by _Sync.
        private readonly Dictionary<string, List<MemoryVersion>> _Versions = new Dictionary<string, List<MemoryVersion>>(StringComparer.Ordinal);
        private readonly SortedSet<string> _VersionKeys = new SortedSet<string>(RedisKeyComparer.Instance);
        // archive/FILE_PROTOCOLS_PLAN.md FP3.12, hard links: the names of each object that has more than one, by object ID, and the object
        // of each such name. A name counts while its entry is live and holds the object. Guarded by _Sync.
        private readonly Dictionary<long, List<string>> _Links = new Dictionary<long, List<string>>();
        private readonly Dictionary<string, long> _LinkedKeys = new Dictionary<string, long>(StringComparer.Ordinal);
        private int _LinkedKeyCount = 0;
        // F14: the folded names (keys and their folders) of a case-insensitive container and the spelling of each. Null in a
        // case-sensitive one. Guarded by _Sync.
        private Dictionary<string, MemoryFoldedName>? _Folded = null;
        // archive/FILE_PROTOCOLS_PLAN.md FP3.12: the root folder's attributes that differ from the container's defaults, or null. Guarded
        // by _Sync.
        private FsRootAttributes? _RootAttributes = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a container over a model copy the store owns.
        /// </summary>
        /// <param name="model">Model (owned afterwards).</param>
        public MemoryContainer(Container model)
        {
            _Model = model ?? throw new ArgumentNullException(nameof(model));
            _Id = model.Id;
            _ObjectCount = model.ObjectCount;
            _TotalBytes = model.TotalBytes;
            _RootObjectId = model.RootObjectId;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The container's versioning state.
        /// </summary>
        /// <returns>State.</returns>
        public ContainerVersioningStateEnum GetVersioningState()
        {
            lock (_Sync)
            {
                return _Model.VersioningState;
            }
        }

        /// <summary>
        /// Whether the container keeps versions (enabled or suspended).
        /// </summary>
        /// <returns>True when versioned.</returns>
        public bool IsVersioned()
        {
            return GetVersioningState() != ContainerVersioningStateEnum.Unversioned;
        }

        /// <summary>
        /// The noncurrent versions and delete markers of a key, oldest first (a copy).
        /// </summary>
        /// <param name="key">Key.</param>
        /// <returns>Versions.</returns>
        public List<MemoryVersion> SnapshotVersions(string key)
        {
            lock (_Sync)
            {
                List<MemoryVersion>? chain;
                return _Versions.TryGetValue(key, out chain) ? new List<MemoryVersion>(chain) : new List<MemoryVersion>();
            }
        }

        /// <summary>
        /// Every key that has a live entry or a non-current version, in key order (a copy).
        /// </summary>
        /// <returns>Keys.</returns>
        public List<string> SnapshotVersionedKeys()
        {
            lock (_Sync)
            {
                SortedSet<string> keys = new SortedSet<string>(_KeyIndex, RedisKeyComparer.Instance);
                keys.UnionWith(_VersionKeys);
                return new List<string>(keys);
            }
        }

        /// <summary>
        /// Every non-current version of the container (a copy), keys in key order, oldest first within a key.
        /// </summary>
        /// <returns>Versions.</returns>
        public List<MemoryVersion> SnapshotAllVersions()
        {
            lock (_Sync)
            {
                List<MemoryVersion> all = new List<MemoryVersion>();
                foreach (string key in _VersionKeys) all.AddRange(_Versions[key]);
                return all;
            }
        }

        /// <summary>
        /// Look up an entry without any expiry check.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="entry">Entry when found.</param>
        /// <returns>True when found.</returns>
        public bool TryGetEntry(string key, out MemoryEntry entry)
        {
            MemoryEntry? found;
            bool ok = _Entries.TryGetValue(key, out found) && !found.Superseded;
            entry = found!;
            return ok;
        }

        /// <summary>
        /// The entry that gives a key its name: as <see cref="TryGetEntry"/>, or the one a write is replacing at this moment, so a
        /// reader that does not hold the key's lock never misses a name that is being overwritten.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <returns>The entry, or null.</returns>
        internal MemoryEntry? NameEntry(string key)
        {
            MemoryEntry? found;
            return _Entries.TryGetValue(key, out found) ? found : null;
        }

        /// <summary>
        /// A detached copy of the container model with the live counters.
        /// </summary>
        /// <returns>Container.</returns>
        public Container ToContainer()
        {
            lock (_Sync)
            {
                return new Container
                {
                    Id = _Model.Id,
                    Name = _Model.Name,
                    Tags = new Dictionary<string, string>(_Model.Tags),
                    ObjectCount = ObjectCount,
                    TotalBytes = TotalBytes,
                    RespDatabaseIndex = _Model.RespDatabaseIndex,
                    MultipartUploadExpiryDays = _Model.MultipartUploadExpiryDays,
                    DefaultTtlSeconds = _Model.DefaultTtlSeconds,
                    Cache = _Model.Cache.Clone(),
                    VersioningState = _Model.VersioningState,
                    NoncurrentVersionExpirationDays = _Model.NoncurrentVersionExpirationDays,
                    NewerNoncurrentVersions = _Model.NewerNoncurrentVersions,
                    ExpiredObjectDeleteMarkerCleanup = _Model.ExpiredObjectDeleteMarkerCleanup,
                    NoncurrentVersionCount = _Model.NoncurrentVersionCount,
                    NoncurrentBytes = _Model.NoncurrentBytes,
                    DeleteMarkerCount = _Model.DeleteMarkerCount,
                    RootObjectId = _Model.RootObjectId,
                    PieceBytes = _Model.PieceBytes,
                    NameCase = _Model.NameCase,
                    DefaultUid = _Model.DefaultUid,
                    DefaultGid = _Model.DefaultGid,
                    DefaultFileMode = _Model.DefaultFileMode,
                    DefaultDirectoryMode = _Model.DefaultDirectoryMode,
                    CreatedUtc = _Model.CreatedUtc,
                    LastUpdateUtc = _Model.LastUpdateUtc
                };
            }
        }

        /// <summary>
        /// The container name.
        /// </summary>
        /// <returns>Name.</returns>
        public string GetName()
        {
            lock (_Sync)
            {
                return _Model.Name;
            }
        }

        /// <summary>
        /// The container's creation time.
        /// </summary>
        /// <returns>Creation time.</returns>
        public DateTime GetCreatedUtc()
        {
            lock (_Sync)
            {
                return _Model.CreatedUtc;
            }
        }

        /// <summary>
        /// Snapshot every entry, in no particular order.
        /// </summary>
        /// <returns>Entries.</returns>
        public List<MemoryEntry> SnapshotEntries()
        {
            lock (_Sync)
            {
                return new List<MemoryEntry>(_Entries.Values);
            }
        }

        /// <summary>
        /// Snapshot every entry in key order.
        /// </summary>
        /// <returns>Entries, ascending by key bytes (<see cref="RedisKeyComparer"/>).</returns>
        public List<MemoryEntry> SnapshotByKey()
        {
            lock (_Sync)
            {
                List<MemoryEntry> result = new List<MemoryEntry>(_KeyIndex.Count);
                foreach (string key in _KeyIndex)
                {
                    MemoryEntry? entry;
                    if (_Entries.TryGetValue(key, out entry)) result.Add(entry);
                }
                return result;
            }
        }

        /// <summary>
        /// Keys inside a folder in key order, at most <paramref name="limit"/> (archive/FILE_PROTOCOLS_PLAN.md FP3): every key that starts
        /// with <paramref name="folderPrefix"/>, which ends in '/' (empty for the whole container), after
        /// <paramref name="afterKey"/> when given.
        /// </summary>
        /// <param name="folderPrefix">Folder prefix ending in '/', or empty.</param>
        /// <param name="afterKey">Exclusive starting key, or null.</param>
        /// <param name="limit">Most keys.</param>
        /// <param name="inclusive">Return <paramref name="afterKey"/> itself too, when it is a key.</param>
        /// <returns>Keys, ascending in byte order.</returns>
        public List<string> KeysUnder(string folderPrefix, string? afterKey, int limit, bool inclusive = false)
        {
            if (folderPrefix == null) throw new ArgumentNullException(nameof(folderPrefix));
            List<string> result = new List<string>();
            if (limit <= 0) return result;
            lock (_Sync)
            {
                if (_KeyIndex.Count == 0) return result;
                IEnumerable<string> source = _KeyIndex;
                if (folderPrefix.Length > 0)
                {
                    // '0' follows '/', so the range holds exactly the keys under the folder (and the folder key itself).
                    string high = folderPrefix.Substring(0, folderPrefix.Length - 1) + "0";
                    string low = afterKey != null && RedisKeyComparer.Instance.Compare(afterKey, folderPrefix) > 0 ? afterKey : folderPrefix;
                    if (RedisKeyComparer.Instance.Compare(low, high) >= 0) return result;
                    source = _KeyIndex.GetViewBetween(low, high);
                }
                else if (afterKey != null)
                {
                    string max = _KeyIndex.Max!;
                    if (RedisKeyComparer.Instance.Compare(afterKey, max) >= (inclusive ? 1 : 0)) return result;
                    source = _KeyIndex.GetViewBetween(afterKey, max);
                }
                foreach (string key in source)
                {
                    if (afterKey != null && RedisKeyComparer.Instance.Compare(key, afterKey) < (inclusive ? 0 : 1)) continue;
                    if (folderPrefix.Length > 0 && !key.StartsWith(folderPrefix, StringComparison.Ordinal)) continue;
                    result.Add(key);
                    if (result.Count >= limit) break;
                }
            }
            return result;
        }

        /// <summary>
        /// Snapshot keys after a cursor key in key order (for <c>SCAN</c>-style paging).
        /// </summary>
        /// <param name="afterKey">Exclusive starting key, or null for the beginning.</param>
        /// <param name="limit">Most keys.</param>
        /// <returns>Keys, ascending.</returns>
        public List<string> SnapshotKeysAfter(string? afterKey, int limit)
        {
            List<string> result = new List<string>();
            if (limit <= 0) return result;
            lock (_Sync)
            {
                IEnumerable<string> source = _KeyIndex;
                if (afterKey != null && _KeyIndex.Count > 0)
                {
                    string max = _KeyIndex.Max!;
                    if (RedisKeyComparer.Instance.Compare(afterKey, max) >= 0) return result;
                    source = _KeyIndex.GetViewBetween(afterKey, max);
                }

                foreach (string key in source)
                {
                    if (afterKey != null && String.Equals(key, afterKey, StringComparison.Ordinal)) continue;
                    result.Add(key);
                    if (result.Count >= limit) break;
                }
            }

            return result;
        }

        /// <summary>
        /// Snapshot the entries carrying a label (exact, case-sensitive match).
        /// </summary>
        /// <param name="label">Label.</param>
        /// <returns>Entries.</returns>
        public List<MemoryEntry> SnapshotByLabel(string label)
        {
            lock (_Sync)
            {
                HashSet<MemoryEntry>? set;
                return _LabelIndex.TryGetValue(label, out set) ? new List<MemoryEntry>(set) : new List<MemoryEntry>();
            }
        }

        /// <summary>
        /// Snapshot the entries carrying a tag key (exact, case-sensitive match).
        /// </summary>
        /// <param name="tagKey">Tag key.</param>
        /// <returns>Entries.</returns>
        public List<MemoryEntry> SnapshotByTagKey(string tagKey)
        {
            lock (_Sync)
            {
                HashSet<MemoryEntry>? set;
                return _TagIndex.TryGetValue(tagKey, out set) ? new List<MemoryEntry>(set) : new List<MemoryEntry>();
            }
        }

        /// <summary>
        /// How many entries carry a label (exact match).
        /// </summary>
        /// <param name="label">Label.</param>
        /// <returns>Count.</returns>
        public int CountByLabel(string label)
        {
            lock (_Sync)
            {
                HashSet<MemoryEntry>? set;
                return _LabelIndex.TryGetValue(label, out set) ? set.Count : 0;
            }
        }

        /// <summary>
        /// Keys of one value type held in this container (for <c>pepperx.memory.keys</c> and the memory report).
        /// </summary>
        /// <param name="valueType">Value type.</param>
        /// <returns>Count.</returns>
        public long GetKeyCount(ValueTypeEnum valueType)
        {
            int index = (int)valueType;
            if (index < 0 || index >= _KeysByType.Length) return 0;
            return Interlocked.Read(ref _KeysByType[index]);
        }

        /// <summary>
        /// How many entries carry a tag key (exact match).
        /// </summary>
        /// <param name="tagKey">Tag key.</param>
        /// <returns>Count.</returns>
        public int CountByTagKey(string tagKey)
        {
            lock (_Sync)
            {
                HashSet<MemoryEntry>? set;
                return _TagIndex.TryGetValue(tagKey, out set) ? set.Count : 0;
            }
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// A copy of the root folder's attributes that differ from the container's defaults, or null (FP3.12).
        /// </summary>
        /// <returns>The attributes, or null.</returns>
        internal FsRootAttributes? ReadRootAttributes()
        {
            lock (_Sync)
            {
                return _RootAttributes?.Clone();
            }
        }

        /// <summary>
        /// Change the root folder's attributes under the container's lock (FP3.12): <paramref name="change"/> edits the stored
        /// copy (a new one when none is stored), and the change counter goes up by one.
        /// </summary>
        /// <param name="change">The change.</param>
        /// <returns>A copy of the attributes afterwards.</returns>
        internal FsRootAttributes ChangeRootAttributes(Action<FsRootAttributes> change)
        {
            if (change == null) throw new ArgumentNullException(nameof(change));
            lock (_Sync)
            {
                FsRootAttributes next = _RootAttributes?.Clone() ?? new FsRootAttributes();
                change(next);
                next.ChangeCounter++;
                _RootAttributes = next;
                return next.Clone();
            }
        }

        internal Container Model
        {
            get
            {
                return _Model;
            }
        }

        /// <summary>
        /// Whether a key can be written into this container (archive/FILE_PROTOCOLS_PLAN.md F14, F15): it can be a file path, a folder
        /// of it is not a file, it is not a folder (or, ending in '/', a file) already, and in a case-insensitive container no
        /// part of it differs only in case from one in use. Call with the container lock held.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="hasContent">Whether the write stores content.</param>
        /// <param name="leaving">Key that leaves the container in the same step, or null: its spelling is free.</param>
        /// <returns>The refusal, or null.</returns>
        internal PepperXException? CheckNameLocked(string key, bool hasContent, string? leaving = null)
        {
            InvalidKeyReasonEnum? form = KeyRules.Check(key, out string? part);
            if (form.HasValue) return new InvalidKeyException(key, form.Value, part);
            bool isFolder = KeyRules.IsFolderKey(key);
            if (isFolder && hasContent) return new InvalidKeyException(key, InvalidKeyReasonEnum.FolderContent, null);
            string path = isFolder ? key.Substring(0, key.Length - 1) : key;
            for (int slash = path.IndexOf('/'); slash > 0; slash = path.IndexOf('/', slash + 1))
            {
                string folder = path.Substring(0, slash);
                if (_Entries.ContainsKey(folder)) return new InvalidKeyException(key, InvalidKeyReasonEnum.ParentIsFile, folder);
            }
            if (isFolder)
            {
                if (_Entries.ContainsKey(path)) return new InvalidKeyException(key, InvalidKeyReasonEnum.IsFile, path);
            }
            else if (HasKeysUnderLocked(key + "/"))
            {
                return new InvalidKeyException(key, InvalidKeyReasonEnum.IsFolder, key);
            }
            if (_Folded != null)
            {
                foreach (string name in FoldedNamesOf(path))
                {
                    if (_Folded.TryGetValue(KeyRules.Fold(name), out MemoryFoldedName? used) && !String.Equals(used.Actual, name, StringComparison.Ordinal)
                        && !String.Equals(used.Actual, leaving, StringComparison.Ordinal))
                        return new NameCaseConflictException(key);
                }
            }
            return null;
        }

        // Whether any key starts with the folder prefix (which ends in '/'). The view's upper bound ('0', the byte after '/') is
        // inclusive, so the key equal to it (a sibling such as "w0/10" for "w0/1/") is in the view: only its first key decides.
        private bool HasKeysUnderLocked(string folderPrefix)
        {
            if (_KeyIndex.Count == 0) return false;
            string high = folderPrefix.Substring(0, folderPrefix.Length - 1) + "0";
            SortedSet<string> view = _KeyIndex.GetViewBetween(folderPrefix, high);
            string? first = view.Min;
            return first != null && first.StartsWith(folderPrefix, StringComparison.Ordinal);
        }

        internal bool AddEntryLocked(MemoryEntry entry)
        {
            if (_Entries.TryGetValue(entry.Key, out MemoryEntry? replaced))
            {
                if (!replaced.Superseded) return false;
                _Entries[entry.Key] = entry;
            }
            else
            {
                _Entries[entry.Key] = entry;
                _KeyIndex.Add(entry.Key);
                TrackFoldedLocked(entry.Key, 1);
                if (KeyRules.IsFolderKey(entry.Key))
                {
                    // An implicit folder a file protocol has seen keeps its object ID when it gets a key.
                    long folder = RemoveFolderLocked(entry.Key.Substring(0, entry.Key.Length - 1));
                    if (folder > 0) entry.Metadata.ObjectId = folder;
                }
            }
            List<string>? labels = entry.Metadata.LabelsIfAny;
            Dictionary<string, string>? tags = entry.Metadata.TagsIfAny;
            if (labels != null) foreach (string label in labels) AddToIndex(_LabelIndex, label, entry);
            if (tags != null) foreach (string tagKey in tags.Keys) AddToIndex(_TagIndex, tagKey, entry);
            AdjustTypeCount(entry.ValueType, 1);
            return true;
        }

        internal bool RemoveEntryLocked(MemoryEntry entry, MemoryNameEnum name)
        {
            if (!_Entries.TryGetValue(entry.Key, out MemoryEntry? held) || !ReferenceEquals(held, entry) || entry.Superseded) return false;
            if (name == MemoryNameEnum.Replaced) entry.Superseded = true;
            else DropNameLocked(entry, name);
            List<string>? labels = entry.Metadata.LabelsIfAny;
            Dictionary<string, string>? tags = entry.Metadata.TagsIfAny;
            if (labels != null) foreach (string label in labels) RemoveFromIndex(_LabelIndex, label, entry);
            if (tags != null) foreach (string tagKey in tags.Keys) RemoveFromIndex(_TagIndex, tagKey, entry);
            AdjustTypeCount(entry.ValueType, -1);
            return true;
        }

        /// <summary>
        /// A write that was replacing an entry did not commit: its key leaves the index.
        /// </summary>
        /// <param name="key">Key.</param>
        internal void DropSupersededLocked(string key)
        {
            if (_Entries.TryGetValue(key, out MemoryEntry? held) && held.Superseded) DropNameLocked(held, MemoryNameEnum.Removed);
        }

        private void DropNameLocked(MemoryEntry entry, MemoryNameEnum name)
        {
            _Entries.TryRemove(entry.Key, out _);
            _KeyIndex.Remove(entry.Key);
            TrackFoldedLocked(entry.Key, -1);
            // A folder whose key goes while names are under it is an implicit folder again, the same object.
            if (entry.Metadata.ObjectId > 0 && KeyRules.IsFolderKey(entry.Key) && HasKeysUnderLocked(entry.Key))
                AddFolderLocked(entry.Key.Substring(0, entry.Key.Length - 1), entry.Metadata.ObjectId, entry.Metadata.CreatedUtc);
            LeaveFoldersLocked(entry.Key, name == MemoryNameEnum.RemovedByFileProtocol);
        }

        private void TrackFoldedLocked(string key, int delta)
        {
            if (_Model.NameCase != NameCaseEnum.Insensitive) return;
            _Folded ??= new Dictionary<string, MemoryFoldedName>(StringComparer.Ordinal);
            string path = KeyRules.IsFolderKey(key) ? key.Substring(0, key.Length - 1) : key;
            foreach (string name in FoldedNamesOf(path))
            {
                string folded = KeyRules.Fold(name);
                if (!_Folded.TryGetValue(folded, out MemoryFoldedName? used))
                {
                    if (delta < 0) continue;
                    used = new MemoryFoldedName(name);
                    _Folded[folded] = used;
                }
                used.Count += delta;
                if (used.Count <= 0) _Folded.Remove(folded);
            }
        }

        /// <summary>
        /// The stored spelling of a path in a case-insensitive container (F14): the longest part of it that names something, in
        /// any case, as it was first written, and the rest as given.
        /// </summary>
        /// <param name="path">Path, without a trailing '/'.</param>
        /// <returns>The path as stored.</returns>
        internal string SpellingOf(string path)
        {
            lock (_Sync)
            {
                if (_Folded == null) return path;
                for (int end = path.Length; end > 0; end = path.LastIndexOf('/', end - 1))
                {
                    if (_Folded.TryGetValue(KeyRules.Fold(path.Substring(0, end)), out MemoryFoldedName? used)) return used.Actual + path.Substring(end);
                }
                return path;
            }
        }

        // The key and each of its folders: 'a/b/c' gives 'a', 'a/b', 'a/b/c'.
        private static IEnumerable<string> FoldedNamesOf(string path)
        {
            for (int slash = path.IndexOf('/'); slash > 0; slash = path.IndexOf('/', slash + 1)) yield return path.Substring(0, slash);
            yield return path;
        }

        internal List<MemoryEntry> SnapshotAllLocked()
        {
            return new List<MemoryEntry>(_Entries.Values);
        }

        internal void AddVersionLocked(MemoryVersion version)
        {
            string key = version.Metadata.Key;
            List<MemoryVersion>? chain;
            if (!_Versions.TryGetValue(key, out chain))
            {
                chain = new List<MemoryVersion>();
                _Versions[key] = chain;
                _VersionKeys.Add(key);
            }

            chain.Add(version);
            if (version.IsDeleteMarker) _Model.DeleteMarkerCount = _Model.DeleteMarkerCount + 1;
            else
            {
                _Model.NoncurrentVersionCount = _Model.NoncurrentVersionCount + 1;
                _Model.NoncurrentBytes = _Model.NoncurrentBytes + version.Metadata.SizeBytes;
            }
        }

        internal bool RemoveVersionLocked(MemoryVersion version)
        {
            string key = version.Metadata.Key;
            List<MemoryVersion>? chain;
            if (!_Versions.TryGetValue(key, out chain)) return false;
            if (!chain.Remove(version)) return false;
            if (chain.Count == 0)
            {
                _Versions.Remove(key);
                _VersionKeys.Remove(key);
            }

            if (version.IsDeleteMarker) _Model.DeleteMarkerCount = Math.Max(0, _Model.DeleteMarkerCount - 1);
            else
            {
                _Model.NoncurrentVersionCount = Math.Max(0, _Model.NoncurrentVersionCount - 1);
                _Model.NoncurrentBytes = Math.Max(0, _Model.NoncurrentBytes - version.Metadata.SizeBytes);
            }
            return true;
        }

        internal MemoryVersion? NewestVersionLocked(string key)
        {
            List<MemoryVersion>? chain;
            if (!_Versions.TryGetValue(key, out chain) || chain.Count == 0) return null;
            return chain[chain.Count - 1];
        }

        /// <summary>
        /// Whether any name of the container may be one of several names of an object (a hard link). A hint read without the lock:
        /// the caller checks again with <see cref="LinkedNamesLocked"/> under it.
        /// </summary>
        internal bool HasLinks
        {
            get
            {
                return Volatile.Read(ref _LinkedKeyCount) > 0;
            }
        }

        /// <summary>
        /// The names of a linked object (FP3.12), or null when it has fewer than two. Call with the container lock held.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <returns>A copy of the names, or null.</returns>
        internal List<string>? NamesOfLinkedLocked(long objectId)
        {
            if (!_Links.TryGetValue(objectId, out List<string>? names) || names.Count == 0) return null;
            List<string>? live = LinkedNamesLocked(names[0]);
            return live != null ? new List<string>(live) : null;
        }

        /// <summary>
        /// The names of the object a key names, the key included, when the object has more than one (FP3.12); null otherwise.
        /// Names whose entry is gone or holds another object are dropped first. Call with the container lock held.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <returns>The names (a copy), or null.</returns>
        internal List<string>? LinkedNamesLocked(string key)
        {
            if (!_LinkedKeys.TryGetValue(key, out long objectId)) return null;
            List<string> names = _Links[objectId];
            for (int i = names.Count - 1; i >= 0; i--)
            {
                if (_Entries.TryGetValue(names[i], out MemoryEntry? entry) && (!entry.Removed || entry.Superseded) && entry.Metadata.ObjectId == objectId) continue;
                _LinkedKeys.Remove(names[i]);
                names.RemoveAt(i);
            }
            if (names.Count < 2)
            {
                foreach (string name in names) _LinkedKeys.Remove(name);
                _Links.Remove(objectId);
                _LinkedKeyCount = _LinkedKeys.Count;
                return null;
            }
            _LinkedKeyCount = _LinkedKeys.Count;
            return _LinkedKeys.ContainsKey(key) ? new List<string>(names) : null;
        }

        /// <summary>
        /// Another live name of an object. The caller holds <see cref="SyncRoot"/>.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <param name="key">The name to pass over.</param>
        /// <returns>A name, or null.</returns>
        internal string? OtherNameLocked(long objectId, string key)
        {
            if (!_Links.TryGetValue(objectId, out List<string>? names)) return null;
            foreach (string name in names)
            {
                if (String.Equals(name, key, StringComparison.Ordinal)) continue;
                if (_Entries.TryGetValue(name, out MemoryEntry? entry) && entry.Metadata.ObjectId == objectId) return name;
            }
            return null;
        }

        /// <summary>
        /// Record one more name of an object (FP3.12). Call with the container lock held, after the new name's entry is committed.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <param name="existing">A name the object already has.</param>
        /// <param name="added">The new name.</param>
        internal void AddLinkLocked(long objectId, string existing, string added)
        {
            if (!_Links.TryGetValue(objectId, out List<string>? names))
            {
                names = new List<string>();
                _Links[objectId] = names;
            }
            if (!names.Contains(existing)) names.Add(existing);
            if (!names.Contains(added)) names.Add(added);
            _LinkedKeys[existing] = objectId;
            _LinkedKeys[added] = objectId;
            _LinkedKeyCount = _LinkedKeys.Count;
        }

        /// <summary>
        /// Forget one name of a linked object (FP3.12). Call with the container lock held.
        /// </summary>
        /// <param name="key">Key.</param>
        internal void RemoveLinkLocked(string key)
        {
            if (!_LinkedKeys.TryGetValue(key, out long objectId)) return;
            _LinkedKeys.Remove(key);
            if (_Links.TryGetValue(objectId, out List<string>? names))
            {
                names.Remove(key);
                if (names.Count < 2)
                {
                    foreach (string name in names) _LinkedKeys.Remove(name);
                    _Links.Remove(objectId);
                }
            }
            _LinkedKeyCount = _LinkedKeys.Count;
        }

        /// <summary>
        /// A linked name moved by a rename (FP3.12). Call with the container lock held.
        /// </summary>
        /// <param name="oldKey">Old key.</param>
        /// <param name="newKey">New key.</param>
        internal void RenameLinkLocked(string oldKey, string newKey)
        {
            if (!_LinkedKeys.TryGetValue(oldKey, out long objectId)) return;
            _LinkedKeys.Remove(oldKey);
            _LinkedKeys[newKey] = objectId;
            List<string> names = _Links[objectId];
            int at = names.IndexOf(oldKey);
            if (at >= 0) names[at] = newKey;
        }

        /// <summary>
        /// The linked names under a folder prefix (FP3.12). Call with the container lock held.
        /// </summary>
        /// <param name="folderPrefix">Folder prefix ending in '/'.</param>
        /// <returns>Keys.</returns>
        internal List<string> LinkedKeysUnderLocked(string folderPrefix)
        {
            List<string> keys = new List<string>();
            foreach (string key in _LinkedKeys.Keys)
            {
                if (key.StartsWith(folderPrefix, StringComparison.Ordinal)) keys.Add(key);
            }
            return keys;
        }

        /// <summary>
        /// Move a live entry to a new key in place (FP3.12, a Memory rename): it leaves the key index under its old key and joins
        /// it under the new one, keeping its value, version, indexes, and accounting slot. Call with the container lock held and
        /// the container's gate on the write side; the new key must be free.
        /// </summary>
        /// <param name="entry">Entry.</param>
        /// <param name="newKey">New key.</param>
        /// <returns>The change in the entry's base bytes, which the caller charges.</returns>
        internal long RekeyEntryLocked(MemoryEntry entry, string newKey)
        {
            string oldKey = entry.Key;
            ((ICollection<KeyValuePair<string, MemoryEntry>>)_Entries).Remove(new KeyValuePair<string, MemoryEntry>(oldKey, entry));
            _KeyIndex.Remove(oldKey);
            TrackFoldedLocked(oldKey, -1);
            long delta = entry.Rekey(newKey);
            _Entries[newKey] = entry;
            _KeyIndex.Add(newKey);
            TrackFoldedLocked(newKey, 1);
            return delta;
        }

        /// <summary>
        /// The keys with noncurrent versions or delete markers under a folder prefix, or the key itself (FP3.12). Call with the
        /// container lock held.
        /// </summary>
        /// <param name="folderPrefix">Folder prefix ending in '/'.</param>
        /// <returns>Keys, ascending.</returns>
        internal List<string> VersionKeysUnderLocked(string folderPrefix)
        {
            List<string> keys = new List<string>();
            if (_VersionKeys.Count == 0) return keys;
            string high = folderPrefix.Substring(0, folderPrefix.Length - 1) + "0";
            foreach (string key in _VersionKeys.GetViewBetween(folderPrefix, high))
            {
                if (key.StartsWith(folderPrefix, StringComparison.Ordinal)) keys.Add(key);
            }
            return keys;
        }

        /// <summary>
        /// Take a key's chain of noncurrent versions and delete markers out of the container (FP3.12), or null when it has none.
        /// The container's version counters are unchanged: the chain goes back under another key with
        /// <see cref="PutVersionsLocked"/>. Call with the container lock held.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <returns>The chain, oldest first, or null.</returns>
        internal List<MemoryVersion>? TakeVersionsLocked(string key)
        {
            if (!_Versions.TryGetValue(key, out List<MemoryVersion>? chain)) return null;
            _Versions.Remove(key);
            _VersionKeys.Remove(key);
            return chain;
        }

        /// <summary>
        /// Put a chain taken by <see cref="TakeVersionsLocked"/> under a key whose versions already carry it, merged with any
        /// chain the key has by version sequence. Call with the container lock held.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="chain">Chain, oldest first.</param>
        internal void PutVersionsLocked(string key, List<MemoryVersion> chain)
        {
            if (_Versions.TryGetValue(key, out List<MemoryVersion>? existing))
            {
                existing.AddRange(chain);
                existing.Sort((a, b) => a.Metadata.VersionSequence.CompareTo(b.Metadata.VersionSequence));
                return;
            }
            _Versions[key] = chain;
            _VersionKeys.Add(key);
        }

        internal void AdjustCounters(long objectDelta, long byteDelta)
        {
            if (objectDelta != 0) Interlocked.Add(ref _ObjectCount, objectDelta);
            if (byteDelta != 0) Interlocked.Add(ref _TotalBytes, byteDelta);
        }

        internal void AddAccountedBytes(long delta)
        {
            if (delta != 0) Interlocked.Add(ref _AccountedBytes, delta);
        }

        internal void AdjustTypeCount(ValueTypeEnum valueType, long delta)
        {
            int index = (int)valueType;
            if (index >= 0 && index < _KeysByType.Length) Interlocked.Add(ref _KeysByType[index], delta);
        }

        internal void MarkRemoved()
        {
            Volatile.Write(ref _Removed, true);
        }

        #endregion

        #region Private-Methods

        private static void AddToIndex(Dictionary<string, HashSet<MemoryEntry>> index, string term, MemoryEntry entry)
        {
            HashSet<MemoryEntry>? set;
            if (!index.TryGetValue(term, out set))
            {
                set = new HashSet<MemoryEntry>();
                index[term] = set;
            }

            set.Add(entry);
        }

        private static void RemoveFromIndex(Dictionary<string, HashSet<MemoryEntry>> index, string term, MemoryEntry entry)
        {
            HashSet<MemoryEntry>? set;
            if (!index.TryGetValue(term, out set)) return;
            set.Remove(entry);
            if (set.Count == 0) index.Remove(term);
        }

        #endregion
    }
}
