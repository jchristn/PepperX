namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Models;

    /// <summary>
    /// Finds caching grants in the state a Memory-mode node holds itself.
    /// </summary>
    public sealed class MemoryCachingGrantIndex : ICachingGrantIndex
    {
        #region Private-Members

        private readonly MemoryCifsSharedStateStore _Smb;
        private readonly INamespaceMethods _Names;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="smb">SMB state.</param>
        /// <param name="names">Namespace.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public MemoryCachingGrantIndex(MemoryCifsSharedStateStore smb, INamespaceMethods names)
        {
            _Smb = smb ?? throw new ArgumentNullException(nameof(smb));
            _Names = names ?? throw new ArgumentNullException(nameof(names));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public ValueTask<bool> MayHoldAsync(string containerId, CancellationToken token)
        {
            return new ValueTask<bool>(_Smb.IsServing);
        }

        /// <inheritdoc/>
        public async Task<List<CachingTarget>> FindAsync(string containerId, IReadOnlyCollection<string> keys, IReadOnlyCollection<long> objectIds, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(keys);
            ArgumentNullException.ThrowIfNull(objectIds);
            List<CachingTarget> found = new List<CachingTarget>();
            HashSet<long> ids = new HashSet<long>(objectIds);
            bool some = _Smb.MayHaveOpens;
            foreach (string key in keys)
            {
                FsEntry? entry = await _Names.LookupAsync(containerId, key.TrimEnd('/'), token).ConfigureAwait(false);
                if (entry != null) found.Add(new CachingTarget(entry.ObjectId, false, some));
                if (some) await AddFolderAsync(found, containerId, key, token).ConfigureAwait(false);
            }
            foreach (long objectId in ids)
            {
                found.Add(new CachingTarget(objectId, false, some));
                string? path = some ? await _Names.PathOfAsync(containerId, objectId, token).ConfigureAwait(false) : null;
                if (!String.IsNullOrEmpty(path)) await AddFolderAsync(found, containerId, path, token).ConfigureAwait(false);
            }
            return found;
        }

        /// <inheritdoc/>
        public Task<List<long>> ListAsync(string containerId, CancellationToken token)
        {
            return Task.FromResult(_Smb.OpenObjects(containerId));
        }

        #endregion

        #region Private-Methods

        private async Task AddFolderAsync(List<CachingTarget> found, string containerId, string key, CancellationToken token)
        {
            foreach (string folder in PostgresqlCachingGrantIndex.FoldersOf(key))
            {
                FsEntry? entry = await _Names.LookupAsync(containerId, folder.TrimEnd('/'), token).ConfigureAwait(false);
                if (entry == null) continue;
                found.Add(new CachingTarget(entry.ObjectId, true, true));
                return;
            }
        }

        #endregion
    }
}
