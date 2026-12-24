namespace PepperX.Core.Database.Memory
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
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

        #endregion
    }
}
