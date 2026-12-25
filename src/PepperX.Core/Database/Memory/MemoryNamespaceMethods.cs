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
    using PepperX.Core.Memory;
    using PepperX.Core.Models;

    /// <summary>
    /// <see cref="INamespaceMethods"/> over the Memory key index (FILE_PROTOCOLS_PLAN.md FP3, F6): the keys are the namespace,
    /// a folder is a key ending in '/' or the keys under it, and a symbolic link is a string whose content type is
    /// <see cref="SymlinkContentType"/>. Hard links need an object with several names, which Memory mode does not keep, so
    /// <see cref="LinkAsync"/> is refused. This type is thread-safe.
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
            if (path.Length == 0) return Task.FromResult<FsEntry?>(new FsEntry { Kind = FsEntryKindEnum.Directory });
            string name = NameOf(path);
            MemoryEntry? file = _Store.GetEntryForWrite(container, path);
            if (file != null)
            {
                FsEntry entry = new FsEntry { ObjectId = file.Metadata.ObjectId, Name = name, Path = path, Kind = KindOf(file) };
                return Task.FromResult<FsEntry?>(entry);
            }
            MemoryEntry? folder = _Store.GetEntryForWrite(container, path + "/");
            if (folder != null || container.KeysUnder(path + "/", null, 1).Count > 0)
                return Task.FromResult<FsEntry?>(new FsEntry { ObjectId = folder?.Metadata.ObjectId ?? 0, Name = name, Path = path, Kind = FsEntryKindEnum.Directory });
            return Task.FromResult<FsEntry?>(null);
        }

        /// <inheritdoc />
        public Task<bool> HasChildrenAsync(string containerId, string path, CancellationToken token = default)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            MemoryContainer? container = _Store.GetContainer(containerId);
            if (container == null) return Task.FromResult(false);
            string prefix = path.Length == 0 ? String.Empty : path + "/";
            List<string> keys = container.KeysUnder(prefix, prefix.Length == 0 ? null : prefix, 1);
            return Task.FromResult(keys.Count > 0);
        }

        /// <inheritdoc />
        public Task<long> LinkAsync(string containerId, string sourcePath, string targetPath, CancellationToken token = default)
        {
            throw new NotSupportedInModeException(ServerModeEnum.Memory, "Hard links need Durable mode: Memory mode keeps one name per object.");
        }

        /// <inheritdoc />
        public Task<bool> UnlinkNameAsync(string containerId, string path, CancellationToken token = default)
        {
            return Task.FromResult(false);
        }

        /// <inheritdoc />
        public Task<bool> MarkSymlinkAsync(string containerId, string path, string target, CancellationToken token = default)
        {
            // The content type written with the link marks it.
            return Task.FromResult(true);
        }

        /// <inheritdoc />
        public bool RenamesInPlace => false;

        /// <inheritdoc />
        public Task<long> RenameAsync(string containerId, string sourcePath, string targetPath, CancellationToken token = default)
        {
            throw new NotSupportedInModeException(ServerModeEnum.Memory, "Memory mode renames key by key.");
        }

        /// <inheritdoc />
        public Task<EnumerationResult<FsEntry>> ReadDirectoryAsync(string containerId, string path, string? continuationToken, int maxResults, CancellationToken token = default)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            if (maxResults < 1) throw new ArgumentOutOfRangeException(nameof(maxResults));
            EnumerationResult<FsEntry> result = new EnumerationResult<FsEntry> { MaxResults = maxResults };
            MemoryContainer? container = _Store.GetContainer(containerId);
            if (container == null) return Task.FromResult(result);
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
            return Task.FromResult(result);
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
    }
}
