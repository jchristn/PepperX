namespace PepperX.Core.Database.Memory
{
    using System;
    using System.Collections.Generic;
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
    /// <see cref="INamespaceMethods"/> over the Memory key index (FILE_PROTOCOLS_PLAN.md FP3, F6): the keys are the namespace,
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
            return UnderGateAsync(container, () => LookupLocked(container, path), token);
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
        public async Task<long> LinkAsync(string containerId, string sourcePath, string targetPath, CancellationToken token = default)
        {
            if (sourcePath == null) throw new ArgumentNullException(nameof(sourcePath));
            if (targetPath == null) throw new ArgumentNullException(nameof(targetPath));
            MemoryContainer container = RequireContainer(containerId);
            await container.Gate.EnterWriteAsync(token).ConfigureAwait(false);
            try
            {
                RequirePresent(container);
                MemoryEntry source = _Store.GetEntryForWrite(container, sourcePath) ?? throw FsNamespaceService.NotFound(sourcePath);
                if (KindOf(source) != FsEntryKindEnum.File)
                    throw new PepperXException(ApiErrorEnum.NotAFile, 409, "'" + RedisKeyCodec.Display(sourcePath) + "' is not a file, so it cannot have another name.");
                if (LookupLocked(container, targetPath) != null) throw FsNamespaceService.AlreadyExists(targetPath);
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
        /// Move a name to a new path in place, in one step under the container's gate (FILE_PROTOCOLS_PLAN.md FP3.12, F25): a file,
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
                FsEntry source = LookupLocked(container, sourcePath) ?? throw FsNamespaceService.NotFound(sourcePath);
                if (String.Equals(sourcePath, targetPath, StringComparison.Ordinal)) return true;
                bool folder = source.Kind == FsEntryKindEnum.Directory;
                if (folder && targetPath.StartsWith(sourcePath + "/", StringComparison.Ordinal)) throw FsNamespaceService.RenameCycle(sourcePath, targetPath);
                foreach (MemoryEntry entry in _Store.EntriesOfName(container, sourcePath, folder))
                {
                    if (entry.Value is MemoryTimeSeriesValue) return false;
                }

                FsEntry? target = LookupLocked(container, targetPath);
                if (target != null)
                {
                    if (!replace) throw FsNamespaceService.AlreadyExists(targetPath);
                    // Two names of one object: POSIX leaves both.
                    if (target.ObjectId != 0 && target.ObjectId == source.ObjectId && target.Kind == source.Kind) return true;
                    if (folder)
                    {
                        if (target.Kind != FsEntryKindEnum.Directory) throw FsNamespaceService.NotADirectory(targetPath);
                        foreach (string key in container.KeysUnder(targetPath + "/", null, 2))
                        {
                            if (key.Length > targetPath.Length + 1) throw FsNamespaceService.NotEmpty(targetPath);
                        }
                        MemoryEntry? explicitFolder = _Store.GetEntryIncludingExpired(container, targetPath + "/");
                        if (explicitFolder != null) _Store.DeleteEntry(container, explicitFolder, MemoryRemovalReasonEnum.Deleted);
                    }
                    else
                    {
                        if (target.Kind == FsEntryKindEnum.Directory) throw FsNamespaceService.IsADirectory(targetPath);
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
        public Task<List<string>> NamesOfAsync(string containerId, long objectId, CancellationToken token = default)
        {
            // Memory mode keeps one name per object (no hard links), and the backups that ask are a Durable-mode feature.
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            return Task.FromResult(new List<string>());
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
        public Task<string?> PathOfAsync(string containerId, long objectId, CancellationToken token = default)
        {
            if (objectId <= 0) return Task.FromResult<string?>(null);
            MemoryContainer? container = _Store.GetContainer(containerId);
            if (container == null) return Task.FromResult<string?>(null);
            if (container.ToContainer().RootObjectId == objectId) return Task.FromResult<string?>(String.Empty);
            MemoryObjectLocation? hint = _Store.LocateObject(objectId);
            if (hint != null && String.Equals(hint.ContainerId, containerId, StringComparison.Ordinal))
            {
                MemoryEntry? hinted = _Store.GetEntryForWrite(container, hint.Key);
                if (hinted != null && hinted.Metadata.ObjectId == objectId) return Task.FromResult<string?>(Trim(hint.Key));
            }
            // The hint is stale (a rename moved the object without a commit under its ID): look through the container.
            foreach (MemoryEntry entry in container.SnapshotEntries())
            {
                if (entry.Removed || entry.Metadata.ObjectId != objectId) continue;
                return Task.FromResult<string?>(Trim(entry.Key));
            }
            return Task.FromResult<string?>(null);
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
                    // An implicit folder has nothing to touch: no client holds it before it has a row (it gets one when a file protocol
                    // first shows it), and its folder may have gained it with this change.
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
            // A folder with an object ID has a row in Memory mode.
            return Task.FromResult<DateTime?>(null);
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
        /// The kind of a Memory entry.
        /// </summary>
        /// <param name="entry">Entry.</param>
        /// <returns>Kind.</returns>
        internal static FsEntryKindEnum KindOf(MemoryEntry entry)
        {
            if (entry.ValueType != ValueTypeEnum.String) return FsEntryKindEnum.Structured;
            if (String.Equals(entry.Metadata.ContentType, SymlinkContentType, StringComparison.Ordinal)) return FsEntryKindEnum.Symlink;
            return FsEntryKindEnum.File;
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
                if (entry == null || entry.Metadata.ValueType != ValueTypeEnum.String) return null;
                PosixAttributes posix = (entry.Metadata.Posix ?? PosixAttributes.Defaults).Clone();
                posix.ModifiedUtc = nowUtc;
                posix.ChangedUtc = Later(posix.ChangedUtc, nowUtc);
                if (!posix.BirthUtc.HasValue) posix.BirthUtc = entry.Metadata.CreatedUtc;
                entry.Metadata.Posix = posix;
                return posix.BirthUtc;
            }
        }

        // One page of a folder's names; the caller holds the container's gate on the read side.
        private EnumerationResult<FsEntry> ReadDirectoryPage(MemoryContainer container, string path, string? continuationToken, int maxResults)
        {
            EnumerationResult<FsEntry> result = new EnumerationResult<FsEntry> { MaxResults = maxResults };
            string prefix = path.Length == 0 ? String.Empty : path + "/";
            // The names are the next part of each key under the folder, in byte order; the cookie is the last name returned.
            string? after = continuationToken != null ? prefix + continuationToken : (prefix.Length == 0 ? null : prefix);
            string? last = null;
            while (result.Objects.Count <= maxResults)
            {
                List<string> keys = container.KeysUnder(prefix, after, _KeyBatch);
                if (keys.Count == 0) break;
                foreach (string key in keys)
                {
                    after = key;
                    if (key.Length == prefix.Length) continue;
                    int slash = key.IndexOf('/', prefix.Length);
                    string name = slash < 0 ? key.Substring(prefix.Length) : key.Substring(prefix.Length, slash - prefix.Length);
                    if (last != null && String.Equals(name, last, StringComparison.Ordinal)) continue;
                    if (continuationToken != null && RedisKeyComparer.Instance.Compare(name, continuationToken) <= 0) continue;
                    last = name;
                    string childPath = prefix + name;
                    MemoryEntry? entry = slash < 0 ? _Store.GetEntryForWrite(container, key) : _Store.GetEntryForWrite(container, childPath + "/");
                    result.Objects.Add(new FsEntry
                    {
                        ObjectId = entry?.Metadata.ObjectId ?? 0,
                        Name = name,
                        Path = childPath,
                        Kind = slash < 0 && entry != null ? KindOf(entry) : FsEntryKindEnum.Directory
                    });
                    if (result.Objects.Count > maxResults) break;
                }
                if (keys.Count < _KeyBatch) break;
            }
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

        // The live name at a path, read from the key index (the caller may hold the container's gate).
        private FsEntry? LookupLocked(MemoryContainer container, string path)
        {
            if (path.Length == 0) return new FsEntry { Kind = FsEntryKindEnum.Directory };
            string name = NameOf(path);
            MemoryEntry? file = _Store.GetEntryForWrite(container, path);
            if (file != null) return new FsEntry { ObjectId = file.Metadata.ObjectId, Name = name, Path = path, Kind = KindOf(file) };
            MemoryEntry? folder = _Store.GetEntryForWrite(container, path + "/");
            if (folder != null || container.KeysUnder(path + "/", null, 1).Count > 0)
                return new FsEntry { ObjectId = folder?.Metadata.ObjectId ?? 0, Name = name, Path = path, Kind = FsEntryKindEnum.Directory };
            return null;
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
