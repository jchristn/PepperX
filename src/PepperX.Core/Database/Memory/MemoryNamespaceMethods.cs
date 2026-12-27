namespace PepperX.Core.Database.Memory
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Memory;
    using PepperX.Core.Memory.Engine;
    using PepperX.Core.Models;
    using PepperX.Core.Services;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// <see cref="INamespaceMethods"/> over the Memory key index (archive/FILE_PROTOCOLS_PLAN.md FP3, F6): the keys are the namespace,
    /// a folder is a key ending in '/' or the keys under it, and a symbolic link is a string whose content type is
    /// <see cref="SymlinkContentType"/>. A hard link is a second key holding the same object (FP3.12): same object ID, shared
    /// content and attributes, kept in step by every object write. Links, unlinks, and renames run under the container's gate on
    /// the write side, so a rename with replace is one step that no reader sees halfway. This type is thread-safe.
    /// </summary>
    internal sealed class MemoryNamespaceMethods : INamespaceMethods
    {
        #region Internal-Members

        /// <summary>
        /// Content type that marks a string as a symbolic link, in both modes.
        /// </summary>
        internal const string SymlinkContentType = "inode/symlink";

        #endregion

        #region Private-Members

        private const int _KeyBatch = 1000;
        private static readonly TimeSpan _NewFolderAge = TimeSpan.FromSeconds(10);
        private readonly MemoryStore _Store;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="store">Memory store.</param>
        internal MemoryNamespaceMethods(MemoryStore store)
        {
            _Store = store ?? throw new ArgumentNullException(nameof(store));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public Task<FsEntry?> LookupAsync(string containerId, string path, CancellationToken token = default)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            MemoryContainer? container = _Store.GetContainer(containerId);
            if (container == null) return Task.FromResult<FsEntry?>(null);
            // Under the gate's read side, so a rename (which holds the write side) is seen before or after, never halfway.
            return UnderGateAsync(container, () => LookupLocked(container, path, false), token);
        }

        /// <inheritdoc />
        public Task<bool> HasChildrenAsync(string containerId, string path, CancellationToken token = default)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            MemoryContainer? container = _Store.GetContainer(containerId);
            if (container == null) return Task.FromResult(false);
            string prefix = path.Length == 0 ? String.Empty : path + "/";
            return UnderGateAsync(container, () => container.KeysUnder(prefix, prefix.Length == 0 ? null : prefix, 1).Count > 0, token);
        }

        /// <inheritdoc />
        public async Task<long> LinkAsync(string containerId, string sourcePath, string targetPath, long? maxNames, CancellationToken token = default)
        {
            if (sourcePath == null) throw new ArgumentNullException(nameof(sourcePath));
            if (targetPath == null) throw new ArgumentNullException(nameof(targetPath));
            MemoryContainer container = RequireContainer(containerId);
            await container.Gate.EnterWriteAsync(token).ConfigureAwait(false);
            try
            {
                RequirePresent(container);
                MemoryEntry source = _Store.GetEntryForWrite(container, sourcePath) ?? throw FsNamespaceService.NotFound(sourcePath);
                if (KindOf(source) != FsEntryKindEnum.File && !SpecialFiles.IsSpecial(KindOf(source)))
                    throw new PepperXException(ApiErrorEnum.NotAFile, 409, "'" + RedisKeyCodec.Display(sourcePath) + "' is not a file, so it cannot have another name.");
                if (LookupLocked(container, targetPath, true) != null) throw FsNamespaceService.AlreadyExists(targetPath);
                // Under the gate's write side, so links made at the same moment count each other.
                int has;
                lock (container.SyncRoot) has = container.NamesOfLinkedLocked(source.Metadata.ObjectId)?.Count ?? 1;
                if (maxNames.HasValue && has >= maxNames.Value)
                    throw new PepperXException(ApiErrorEnum.TooManyLinks, 409, "'" + RedisKeyCodec.Display(sourcePath) + "' already has as many names as Files.MaxLinkCount allows.");
                _Store.CheckName(container, targetPath, true, null);
                return _Store.AddName(container, source, targetPath).Metadata.ObjectId;
            }
            finally
            {
                container.Gate.ExitWrite();
            }
        }

        /// <inheritdoc />
        public async Task<bool> UnlinkNameAsync(string containerId, string path, CancellationToken token = default)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            MemoryContainer? container = _Store.GetContainer(containerId);
            if (container == null || !container.HasLinks) return false;
            await container.Gate.EnterWriteAsync(token).ConfigureAwait(false);
            try
            {
                return !container.Removed && _Store.RemoveName(container, path);
            }
            finally
            {
                container.Gate.ExitWrite();
            }
        }

        /// <inheritdoc />
        public Task<bool> MarkSymlinkAsync(string containerId, string path, string target, CancellationToken token = default)
        {
            // The content type written with the link marks it.
            return Task.FromResult(true);
        }

        /// <inheritdoc />
        /// <remarks>False: Memory mode renames in place through <see cref="RenameAsync(string, string, string, bool, CancellationToken)"/>,
        /// which also replaces the target, and key by key through the data type engine only when a time series moves.</remarks>
        public bool RenamesInPlace => false;

        /// <inheritdoc />
        public async Task<long> RenameAsync(string containerId, string sourcePath, string targetPath, CancellationToken token = default)
        {
            if (!await RenameAsync(containerId, sourcePath, targetPath, false, token).ConfigureAwait(false))
                throw new NotSupportedInModeException(ServerModeEnum.Memory, "A rename that moves a time series goes key by key through the data type engine.");
            return 0;
        }

        /// <summary>
        /// Move a name to a new path in place, in one step under the container's gate (archive/FILE_PROTOCOLS_PLAN.md FP3.12, F25): a file,
        /// link, structured value, or a folder with everything under it, with the version history of each moved key. An existing
        /// target fails with AlreadyExists unless <paramref name="replace"/> is set; then a file replaces a file and a folder an
        /// empty folder, and no reader sees neither name. Two names of one object are left as they are.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="sourcePath">Path of the name.</param>
        /// <param name="targetPath">New path; its folder must exist.</param>
        /// <param name="replace">Replace an existing target.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when renamed; false, with nothing changed, when a time series would move (its compaction rules name keys,
        /// so the caller renames key by key through the data type engine).</returns>
        internal async Task<bool> RenameAsync(string containerId, string sourcePath, string targetPath, bool replace, CancellationToken token = default)
        {
            if (sourcePath == null) throw new ArgumentNullException(nameof(sourcePath));
            if (targetPath == null) throw new ArgumentNullException(nameof(targetPath));
            MemoryContainer container = RequireContainer(containerId);
            await container.Gate.EnterWriteAsync(token).ConfigureAwait(false);
            try
            {
                RequirePresent(container);
                FsEntry source = LookupLocked(container, sourcePath, true) ?? throw FsNamespaceService.NotFound(sourcePath);
                if (String.Equals(sourcePath, targetPath, StringComparison.Ordinal)) return true;
                bool folder = source.Kind == FsEntryKindEnum.Directory;
                if (folder && targetPath.StartsWith(sourcePath + "/", StringComparison.Ordinal)) throw FsNamespaceService.RenameCycle(sourcePath, targetPath);
                foreach (MemoryEntry entry in _Store.EntriesOfName(container, sourcePath, folder))
                {
                    if (entry.Value is MemoryTimeSeriesValue) return false;
                }

                FsEntry? target = LookupLocked(container, targetPath, true);
                if (target != null)
                {
                    if (!replace) throw FsNamespaceService.AlreadyExists(targetPath);
                    // Two names of one object: POSIX leaves both.
                    if (target.ObjectId != 0 && target.ObjectId == source.ObjectId && target.Kind == source.Kind) return true;
                    if (folder)
                    {
                        if (target.Kind != FsEntryKindEnum.Directory) throw FsNamespaceService.CannotReplace(targetPath, false);
                        foreach (string key in container.KeysUnder(targetPath + "/", null, 2))
                        {
                            if (key.Length > targetPath.Length + 1) throw FsNamespaceService.NotEmpty(targetPath, WalkNames(container, targetPath + "/", null, null, false).LongCount());
                        }
                        MemoryEntry? explicitFolder = _Store.GetEntryIncludingExpired(container, targetPath + "/");
                        if (explicitFolder != null) _Store.DeleteEntry(container, explicitFolder, MemoryRemovalReasonEnum.Deleted);
                    }
                    else
                    {
                        if (target.Kind == FsEntryKindEnum.Directory) throw FsNamespaceService.CannotReplace(targetPath, true);
                        if (!_Store.RemoveName(container, targetPath))
                        {
                            MemoryEntry? replaced = _Store.GetEntryIncludingExpired(container, targetPath);
                            if (replaced != null)
                            {
                                // F26: a target a file client holds open (unversioned) is unlinked, its content kept for the handle.
                                if (replaced.ValueType == ValueTypeEnum.String && replaced.Metadata.ObjectId > 0 && !container.IsVersioned()
                                    && _Store.Unlinked.HasHandles(container.Id, replaced.Metadata.ObjectId))
                                {
                                    if (_Store.UnlinkEntry(container, replaced) != null) FileDataTelemetry.RecordDeferred();
                                }
                                else
                                {
                                    _Store.DeleteEntry(container, replaced, MemoryRemovalReasonEnum.Deleted);
                                }
                            }
                        }
                    }
                }

                // F14, F15: the new name, unless it differs from the old only in case (the old name leaves in the same step).
                if (String.Equals(KeyRules.Fold(sourcePath), KeyRules.Fold(targetPath), StringComparison.Ordinal)) KeyRules.Validate(targetPath, !folder);
                else _Store.CheckName(container, folder ? targetPath + "/" : targetPath, false, folder ? sourcePath + "/" : sourcePath);
                _Store.MoveName(container, sourcePath, targetPath, folder);
                return true;
            }
            finally
            {
                container.Gate.ExitWrite();
            }
        }

        /// <inheritdoc />
        public Task<EnumerationResult<FsEntry>> ReadDirectoryAsync(string containerId, string path, string? continuationToken, int maxResults, CancellationToken token = default)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            if (maxResults < 1) throw new ArgumentOutOfRangeException(nameof(maxResults));
            MemoryContainer? container = _Store.GetContainer(containerId);
            if (container == null) return Task.FromResult(new EnumerationResult<FsEntry> { MaxResults = maxResults });
            return UnderGateAsync(container, () => ReadDirectoryPage(container, path, continuationToken, maxResults), token);
        }

        /// <inheritdoc />
        public Task<List<FsEntry>> ReadNamesAsync(string containerId, string path, string? afterName, string? prefix, long skip, int maxResults, CancellationToken token = default)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            if (skip < 0) throw new ArgumentOutOfRangeException(nameof(skip));
            if (maxResults < 1) throw new ArgumentOutOfRangeException(nameof(maxResults));
            MemoryContainer? container = _Store.GetContainer(containerId);
            if (container == null) return Task.FromResult(new List<FsEntry>());
            return UnderGateAsync(container, () => NamesOf(container, path, afterName, prefix, skip, maxResults), token);
        }

        /// <inheritdoc />
        public Task<FsEntryCount> CountNamesAsync(string containerId, string path, string? prefix, string? afterName, CancellationToken token = default)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            MemoryContainer? container = _Store.GetContainer(containerId);
            if (container == null) return Task.FromResult(new FsEntryCount());
            return UnderGateAsync(container, () =>
            {
                FsEntryCount count = new FsEntryCount();
                foreach (KeyValuePair<string, bool> found in WalkNames(container, path.Length == 0 ? String.Empty : path + "/", null, prefix, false))
                {
                    count.Total++;
                    if (afterName == null || RedisKeyComparer.Instance.Compare(found.Key, afterName) > 0) count.After++;
                }
                return count;
            }, token);
        }

        /// <inheritdoc />
        public Task<string> SpellingOfAsync(string containerId, string path, CancellationToken token = default)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            MemoryContainer? container = _Store.GetContainer(containerId);
            if (container == null || path.Length == 0) return Task.FromResult(path);
            bool folder = path.EndsWith('/');
            return UnderGateAsync(container, () => container.SpellingOf(folder ? path.Substring(0, path.Length - 1) : path) + (folder ? "/" : String.Empty), token);
        }

        /// <inheritdoc />
        public async Task<List<string>> NamesOfAsync(string containerId, long objectId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            MemoryContainer? container = _Store.GetContainer(containerId);
            if (objectId <= 0 || container == null) return new List<string>();
            if (container.HasLinks)
            {
                List<string>? linked;
                lock (container.SyncRoot)
                {
                    linked = container.NamesOfLinkedLocked(objectId);
                }
                if (linked != null)
                {
                    linked.Sort(RedisKeyComparer.Instance);
                    return linked;
                }
            }
            string? only = await PathOfAsync(containerId, objectId, token).ConfigureAwait(false);
            return String.IsNullOrEmpty(only) ? new List<string>() : new List<string> { only };
        }

        /// <inheritdoc />
        public Task<List<string>> KeysUnderAsync(string containerId, string folderPrefix, string? afterKey, int limit, CancellationToken token = default)
        {
            if (folderPrefix == null) throw new ArgumentNullException(nameof(folderPrefix));
            MemoryContainer? container = _Store.GetContainer(containerId);
            if (container == null) return Task.FromResult(new List<string>());
            return Task.FromResult(container.KeysUnder(folderPrefix, afterKey, limit));
        }

        /// <inheritdoc />
        public async Task<FsEntry?> FindAsync(string containerId, long objectId, CancellationToken token = default)
        {
            string? path = await PathOfAsync(containerId, objectId, token).ConfigureAwait(false);
            FsEntry? entry = path != null ? await LookupAsync(containerId, path, token).ConfigureAwait(false) : null;
            return entry?.ObjectId == objectId ? entry : null;
        }

        /// <inheritdoc />
        public Task<string?> PathOfAsync(string containerId, long objectId, CancellationToken token = default)
        {
            if (objectId <= 0) return Task.FromResult<string?>(null);
            MemoryContainer? container = _Store.GetContainer(containerId);
            if (container == null) return Task.FromResult<string?>(null);
            if (container.RootObjectId == objectId) return Task.FromResult<string?>(String.Empty);
            // Under the gate's read side, so a rename is seen before or after. An object with no place has no name.
            return UnderGateAsync(container, () =>
            {
                MemoryObjectLocation? place = _Store.LocateObject(objectId);
                if (place == null || !String.Equals(place.ContainerId, containerId, StringComparison.Ordinal)) return container.FolderPathOf(objectId);
                if (container.HasLinks)
                {
                    // Of several names the oldest, as in Durable mode.
                    lock (container.SyncRoot)
                    {
                        List<string>? linked = container.NamesOfLinkedLocked(objectId);
                        if (linked != null) return linked[0];
                    }
                }
                MemoryEntry? entry = _Store.GetName(container, place.Key);
                return entry != null && entry.Metadata.ObjectId == objectId ? Trim(place.Key) : null;
            }, token);
        }

        /// <inheritdoc />
        public Task<FsRootAttributes?> ReadRootAttributesAsync(string containerId, CancellationToken token = default)
        {
            return Task.FromResult(RequireContainer(containerId).ReadRootAttributes());
        }

        /// <inheritdoc />
        public Task<FsRootAttributes> UpdateRootAttributesAsync(string containerId, FsRootAttributes update, DateTime nowUtc, CancellationToken token = default)
        {
            if (update == null) throw new ArgumentNullException(nameof(update));
            MemoryContainer container = RequireContainer(containerId);
            return Task.FromResult(container.ChangeRootAttributes(root =>
            {
                if (update.Mode.HasValue) root.Mode = update.Mode;
                if (update.Uid.HasValue) root.Uid = update.Uid;
                if (update.Gid.HasValue) root.Gid = update.Gid;
                if (update.DosAttributes.HasValue) root.DosAttributes = update.DosAttributes;
                if (update.AccessedUtc.HasValue) root.AccessedUtc = update.AccessedUtc;
                if (update.ModifiedUtc.HasValue) root.ModifiedUtc = update.ModifiedUtc;
                root.ChangedUtc = nowUtc;
            }));
        }

        /// <inheritdoc />
        public Task TouchRootAsync(string containerId, DateTime nowUtc, CancellationToken token = default)
        {
            MemoryContainer container = RequireContainer(containerId);
            container.ChangeRootAttributes(root =>
            {
                root.ModifiedUtc = nowUtc;
                root.ChangedUtc = Later(root.ChangedUtc, nowUtc);
            });
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public async Task TouchFoldersAsync(string containerId, IReadOnlyCollection<string> folders, bool chain, DateTime nowUtc, CancellationToken token = default)
        {
            if (folders == null) throw new ArgumentNullException(nameof(folders));
            MemoryContainer? container = _Store.GetContainer(containerId);
            if (container == null) return;
            HashSet<string> done = new HashSet<string>(StringComparer.Ordinal);
            bool root = false;
            foreach (string folder in folders)
            {
                string path = folder;
                while (path.Length > 0 && done.Add(path))
                {
                    DateTime? born = await TouchFolderAsync(container, path + "/", nowUtc, token).ConfigureAwait(false);
                    // A folder nobody has looked at has nothing to touch, and its folder may have gained it with this change.
                    if (!chain || (born.HasValue && born.Value < nowUtc - _NewFolderAge)) break;
                    int slash = path.LastIndexOf('/');
                    path = slash < 0 ? String.Empty : path.Substring(0, slash);
                }
                root |= path.Length == 0;
            }
            if (root) await TouchRootAsync(containerId, nowUtc, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public Task<DateTime?> ReadFolderTimeAsync(string containerId, long objectId, CancellationToken token = default)
        {
            return Task.FromResult(_Store.GetContainer(containerId)?.FolderTimeOf(objectId));
        }

        /// <inheritdoc />
        public Task<bool> IsEmptyImplicitFolderAsync(string containerId, string path, CancellationToken token = default)
        {
            MemoryContainer? container = String.IsNullOrEmpty(path) ? null : _Store.GetContainer(containerId);
            return Task.FromResult(container != null && container.EmptyFolderId(path) > 0);
        }

        /// <inheritdoc />
        public Task<int> CountNewFoldersAsync(string containerId, string path, CancellationToken token = default)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            MemoryContainer? container = _Store.GetContainer(containerId);
            int count = 0;
            // A folder that holds only the new name appeared with it.
            for (int slash = path.LastIndexOf('/'); container != null && slash > 0; slash = path.LastIndexOf('/', slash - 1))
            {
                if (container.KeysUnder(path.Substring(0, slash + 1), null, 2).Count > 1) break;
                count++;
            }
            return Task.FromResult(count);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// After a rename that went key by key: the implicit folders at and under the old path keep their object IDs at the new one.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="sourcePath">Old path.</param>
        /// <param name="targetPath">New path.</param>
        internal void MoveFolders(string containerId, string sourcePath, string targetPath)
        {
            MemoryContainer? container = _Store.GetContainer(containerId);
            if (container == null) return;
            lock (container.SyncRoot) container.MoveFoldersLocked(sourcePath, targetPath);
        }

        /// <summary>
        /// The kind of a Memory entry.
        /// </summary>
        /// <param name="entry">Entry.</param>
        /// <returns>Kind.</returns>
        internal static FsEntryKindEnum KindOf(MemoryEntry entry)
        {
            if (entry.ValueType != ValueTypeEnum.String) return FsEntryKindEnum.Structured;
            if (String.Equals(entry.Metadata.ContentType, SymlinkContentType, StringComparison.Ordinal)) return FsEntryKindEnum.Symlink;
            return SpecialFiles.KindOf(entry.Metadata.ContentType, entry.Metadata.SizeBytes) ?? FsEntryKindEnum.File;
        }

        /// <summary>
        /// The last part of a path.
        /// </summary>
        /// <param name="path">Path without a trailing '/'.</param>
        /// <returns>Name.</returns>
        internal static string NameOf(string path)
        {
            int slash = path.LastIndexOf('/');
            return slash < 0 ? path : path.Substring(slash + 1);
        }

        private static string Trim(string key)
        {
            return key.EndsWith('/') ? key.Substring(0, key.Length - 1) : key;
        }

        #endregion

        #region Private-Methods

        private static DateTime Later(DateTime? previous, DateTime nowUtc)
        {
            return previous.HasValue && previous.Value >= nowUtc ? previous.Value.AddTicks(1) : nowUtc;
        }

        // Move the times of a folder's own key; answers when the folder was made, or null when it has no key.
        private async Task<DateTime?> TouchFolderAsync(MemoryContainer container, string key, DateTime nowUtc, CancellationToken token)
        {
            using (MemoryKeyLock held = await _Store.LockKeyAsync(container, key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry = _Store.GetEntryForWrite(container, key);
                if (entry == null) return container.TouchFolder(key.Substring(0, key.Length - 1), nowUtc);
                if (entry.Metadata.ValueType != ValueTypeEnum.String) return null;
                PosixAttributes posix = (entry.Metadata.Posix ?? PosixAttributes.Defaults).Clone();
                posix.ModifiedUtc = nowUtc;
                posix.ChangedUtc = Later(posix.ChangedUtc, nowUtc);
                if (!posix.BirthUtc.HasValue) posix.BirthUtc = entry.Metadata.CreatedUtc;
                entry.Metadata.Posix = posix;
                entry.SetVersion(_Store.NextVersion());
                return posix.BirthUtc;
            }
        }

        // One page of a folder's names; the caller holds the container's gate on the read side. The cookie is the last name.
        private EnumerationResult<FsEntry> ReadDirectoryPage(MemoryContainer container, string path, string? continuationToken, int maxResults)
        {
            EnumerationResult<FsEntry> result = new EnumerationResult<FsEntry> { MaxResults = maxResults };
            result.Objects.AddRange(NamesOf(container, path, continuationToken, null, 0, maxResults + 1));
            result.EndOfResults = result.Objects.Count <= maxResults;
            if (!result.EndOfResults)
            {
                result.Objects.RemoveAt(result.Objects.Count - 1);
                result.ContinuationToken = result.Objects[result.Objects.Count - 1].Name;
            }
            result.TotalRecords = result.Objects.Count;
            result.RecordsRemaining = result.EndOfResults ? 0 : 1;
            result.EndUtc = DateTime.UtcNow;
            return result;
        }

        private List<FsEntry> NamesOf(MemoryContainer container, string path, string? afterName, string? prefix, long skip, int maxResults)
        {
            string under = path.Length == 0 ? String.Empty : path + "/";
            List<FsEntry> names = new List<FsEntry>();
            foreach (KeyValuePair<string, bool> found in WalkNames(container, under, afterName, prefix, true))
            {
                if (skip > 0)
                {
                    skip--;
                    continue;
                }
                string childPath = under + found.Key;
                MemoryEntry? entry = _Store.GetName(container, found.Value ? childPath + "/" : childPath);
                // An expired value waiting for its removal is not a name.
                if (entry == null && !found.Value) continue;
                names.Add(new FsEntry
                {
                    ObjectId = entry?.Metadata.ObjectId ?? container.IdentifyFolder(childPath)?.ObjectId ?? 0,
                    Name = found.Key,
                    Path = childPath,
                    Kind = found.Value ? FsEntryKindEnum.Directory : KindOf(entry!)
                });
                if (names.Count >= maxResults) break;
            }
            return names;
        }

        // The names of a folder (true for a folder) after a name and with a prefix, in byte order of the names. The key index
        // holds a folder as its keys, which sort as 'name/': a folder 'a' comes after 'a.txt' there and before it by name. So
        // before each name, the folders whose names it starts with are looked for (only those whose next byte sorts before '/').
        private static IEnumerable<KeyValuePair<string, bool>> WalkNames(MemoryContainer container, string under, string? afterName, string? prefix, bool ordered)
        {
            RedisKeyComparer order = RedisKeyComparer.Instance;
            HashSet<string> looked = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> early = new HashSet<string>(StringComparer.Ordinal);
            bool fromPrefix = !String.IsNullOrEmpty(prefix) && (afterName == null || order.Compare(prefix, afterName) > 0);
            string? start = fromPrefix ? under + prefix : (afterName != null ? under + afterName : (under.Length == 0 ? null : under));
            bool inclusive = fromPrefix;
            while (true)
            {
                List<string> keys = container.KeysUnder(under, start, _KeyBatch, inclusive);
                inclusive = false;
                string? inside = null;
                foreach (string key in keys)
                {
                    start = key;
                    if (key.Length == under.Length) continue;
                    if (inside != null && key.StartsWith(inside, StringComparison.Ordinal)) continue;
                    inside = null;
                    int slash = key.IndexOf('/', under.Length);
                    bool folder = slash >= 0;
                    string name = folder ? key.Substring(under.Length, slash - under.Length) : key.Substring(under.Length);
                    if (!String.IsNullOrEmpty(prefix) && !RedisKeyCodec.StartsWith(name, prefix))
                    {
                        if (order.Compare(name, prefix) > 0) yield break;
                        continue;
                    }
                    if (ordered)
                    {
                        for (int i = 1; i < name.Length; i++)
                        {
                            if (name[i] >= '/') continue;
                            string shorter = name.Substring(0, i);
                            if (!looked.Add(shorter)) continue;
                            if (afterName != null && order.Compare(shorter, afterName) <= 0) continue;
                            if (!String.IsNullOrEmpty(prefix) && !RedisKeyCodec.StartsWith(shorter, prefix)) continue;
                            if (container.KeysUnder(under + shorter + "/", null, 1).Count == 0) continue;
                            early.Add(shorter);
                            yield return new KeyValuePair<string, bool>(shorter, true);
                        }
                    }
                    if (folder) inside = under + name + "/";
                    if (afterName != null && order.Compare(name, afterName) <= 0) continue;
                    if (folder && early.Contains(name)) continue;
                    yield return new KeyValuePair<string, bool>(name, folder);
                }
                if (keys.Count < _KeyBatch) yield break;
                if (inside != null)
                {
                    // The rest of the folder's keys are passed over: '0' is the byte after '/'.
                    start = inside.Substring(0, inside.Length - 1) + "0";
                    inclusive = true;
                }
            }
        }

        // Run a read of the key index under the container's gate on the read side.
        private static async Task<T> UnderGateAsync<T>(MemoryContainer container, Func<T> read, CancellationToken token)
        {
            await container.Gate.EnterReadAsync(token).ConfigureAwait(false);
            try
            {
                return read();
            }
            finally
            {
                container.Gate.ExitRead();
            }
        }

        // The live name at a path, read from the key index. The caller holds the container's gate: on the write side it may remove an
        // expired value, which a reader leaves alone.
        private FsEntry? LookupLocked(MemoryContainer container, string path, bool expire)
        {
            if (path.Length == 0) return new FsEntry { Kind = FsEntryKindEnum.Directory };
            string name = NameOf(path);
            MemoryEntry? file = expire ? _Store.GetEntryForWrite(container, path) : _Store.GetName(container, path);
            if (file != null) return new FsEntry { ObjectId = file.Metadata.ObjectId, Name = name, Path = path, Kind = KindOf(file) };
            MemoryEntry? folder = expire ? _Store.GetEntryForWrite(container, path + "/") : _Store.GetName(container, path + "/");
            // A folder that is only the names under it has an object ID from the first time it is looked at, and no key.
            long? objectId = folder?.Metadata.ObjectId ?? container.IdentifyFolder(path)?.ObjectId;
            return objectId.HasValue ? new FsEntry { ObjectId = objectId.Value, Name = name, Path = path, Kind = FsEntryKindEnum.Directory } : null;
        }

        private MemoryContainer RequireContainer(string containerId)
        {
            return _Store.GetContainer(containerId) ?? throw new PepperXException(ApiErrorEnum.NotFound, 404, "Container '" + containerId + "' does not exist.");
        }

        private static void RequirePresent(MemoryContainer container)
        {
            if (container.Removed) throw new PepperXException(ApiErrorEnum.NotFound, 404, "Container '" + container.Id + "' does not exist.");
        }

        #endregion
    }
}
