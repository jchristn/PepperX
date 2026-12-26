namespace PepperX.Core.Memory
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The implicit folders a file protocol has seen (<see cref="MemoryFolder"/>). Methods whose name ends in Locked are called with
    /// <see cref="SyncRoot"/> held; the others take it.
    /// </summary>
    public sealed partial class MemoryContainer
    {
        #region Private-Members

        private readonly Dictionary<string, MemoryFolder> _Folders = new Dictionary<string, MemoryFolder>(StringComparer.Ordinal);
        private readonly Dictionary<long, MemoryFolder> _FoldersById = new Dictionary<long, MemoryFolder>();

        #endregion

        #region Internal-Members

        /// <summary>
        /// Set by the store that holds the container.
        /// </summary>
        internal MemoryStore? Store { get; set; } = null;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The implicit folder at a path, recorded with an object ID the first time it is asked for.
        /// </summary>
        /// <param name="path">Path, without a trailing '/'.</param>
        /// <returns>The folder, or null when no name is under the path or the folder has a key of its own.</returns>
        internal MemoryFolder? IdentifyFolder(string path)
        {
            lock (_Sync)
            {
                MemoryFolder? folder;
                if (_Folders.TryGetValue(path, out folder)) return folder;
                if (_Entries.ContainsKey(path + "/")) return null;
                List<string> under = KeysUnder(path + "/", null, 1);
                if (under.Count == 0) return null;
                DateTime created = _Entries.TryGetValue(under[0], out MemoryEntry? first) ? first.Metadata.CreatedUtc : DateTime.UtcNow;
                return AddFolderLocked(path, 0, created);
            }
        }

        /// <summary>
        /// Path of the implicit folder an object ID names.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <returns>Path, or null.</returns>
        internal string? FolderPathOf(long objectId)
        {
            lock (_Sync)
            {
                return _FoldersById.TryGetValue(objectId, out MemoryFolder? folder) ? folder.Path : null;
            }
        }

        /// <summary>
        /// When an implicit folder last changed.
        /// </summary>
        /// <param name="objectId">Its object ID.</param>
        /// <returns>Time, or null when the ID is no implicit folder's.</returns>
        internal DateTime? FolderTimeOf(long objectId)
        {
            lock (_Sync)
            {
                if (!_FoldersById.TryGetValue(objectId, out MemoryFolder? folder)) return null;
                return folder.ChangedUtc.HasValue && folder.ChangedUtc.Value > folder.CreatedUtc ? folder.ChangedUtc : folder.CreatedUtc;
            }
        }

        /// <summary>
        /// Move the times of an implicit folder.
        /// </summary>
        /// <param name="path">Path, without a trailing '/'.</param>
        /// <param name="nowUtc">New time.</param>
        /// <returns>When the folder appeared, or null when it is not recorded.</returns>
        internal DateTime? TouchFolder(string path, DateTime nowUtc)
        {
            lock (_Sync)
            {
                if (!_Folders.TryGetValue(path, out MemoryFolder? folder)) return null;
                DateTime last = folder.ChangedUtc ?? folder.CreatedUtc;
                folder.ChangedUtc = last >= nowUtc ? last.AddTicks(1) : nowUtc;
                return folder.CreatedUtc;
            }
        }

        /// <summary>
        /// The object ID of an implicit folder that has no name under it any more: a file protocol removed the last one, and the
        /// folder is about to get a key.
        /// </summary>
        /// <param name="path">Path, without a trailing '/'.</param>
        /// <returns>Object ID, or 0.</returns>
        internal long EmptyFolderId(string path)
        {
            lock (_Sync)
            {
                return _Folders.TryGetValue(path, out MemoryFolder? folder) && !HasKeysUnderLocked(path + "/") ? folder.ObjectId : 0L;
            }
        }

        /// <summary>
        /// Rename the implicit folder at a path, and those under it, with the names under it.
        /// </summary>
        /// <param name="sourcePath">Path.</param>
        /// <param name="targetPath">New path.</param>
        internal void MoveFoldersLocked(string sourcePath, string targetPath)
        {
            if (_Folders.Count == 0) return;
            RemoveFolderLocked(targetPath);
            string under = sourcePath + "/";
            List<MemoryFolder> moved = new List<MemoryFolder>();
            foreach (MemoryFolder folder in _Folders.Values)
            {
                if (String.Equals(folder.Path, sourcePath, StringComparison.Ordinal) || folder.Path.StartsWith(under, StringComparison.Ordinal)) moved.Add(folder);
            }
            foreach (MemoryFolder folder in moved)
            {
                _Folders.Remove(folder.Path);
                ChargeFolder(-folder.AccountedBytes);
                folder.Path = targetPath + folder.Path.Substring(sourcePath.Length);
                _Folders[folder.Path] = folder;
                ChargeFolder(folder.AccountedBytes);
            }
        }

        /// <summary>
        /// A key left: the folders above it that it leaves empty go, or stay recorded until they get a key.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <param name="keep">True when a file protocol removed the name.</param>
        internal void LeaveFoldersLocked(string key, bool keep)
        {
            if (!keep && _Folders.Count == 0) return;
            for (int slash = key.LastIndexOf('/', Math.Max(0, key.Length - 2)); slash > 0; slash = key.LastIndexOf('/', slash - 1))
            {
                string path = key.Substring(0, slash);
                if (HasKeysUnderLocked(path + "/")) return;
                if (!keep) RemoveFolderLocked(path);
                else if (!_Folders.ContainsKey(path)) AddFolderLocked(path, 0, DateTime.UtcNow);
            }
        }

        /// <summary>
        /// Take the record of an implicit folder that gets a key of its own.
        /// </summary>
        /// <param name="path">Path, without a trailing '/'.</param>
        /// <returns>Its object ID, or 0.</returns>
        internal long RemoveFolderLocked(string path)
        {
            if (!_Folders.Remove(path, out MemoryFolder? folder)) return 0;
            _FoldersById.Remove(folder.ObjectId);
            ChargeFolder(-folder.AccountedBytes);
            return folder.ObjectId;
        }

        /// <summary>
        /// The implicit folders with an object ID that have names under them, for a snapshot.
        /// </summary>
        /// <returns>Object ID and path of each.</returns>
        internal List<KeyValuePair<long, string>> SnapshotFolders()
        {
            lock (_Sync)
            {
                List<KeyValuePair<long, string>> folders = new List<KeyValuePair<long, string>>(_Folders.Count);
                foreach (MemoryFolder folder in _Folders.Values)
                {
                    if (HasKeysUnderLocked(folder.Path + "/")) folders.Add(new KeyValuePair<long, string>(folder.ObjectId, folder.Path));
                }
                return folders;
            }
        }

        /// <summary>
        /// Forget every implicit folder: the container was deleted.
        /// </summary>
        internal void ClearFolders()
        {
            lock (_Sync)
            {
                foreach (MemoryFolder folder in _Folders.Values) ChargeFolder(-folder.AccountedBytes);
                _Folders.Clear();
                _FoldersById.Clear();
            }
        }

        #endregion

        #region Private-Methods

        private MemoryFolder AddFolderLocked(string path, long objectId, DateTime createdUtc)
        {
            MemoryFolder folder = new MemoryFolder(path, objectId > 0 ? objectId : Store!.NextObjectId(), createdUtc);
            _Folders[path] = folder;
            _FoldersById[folder.ObjectId] = folder;
            ChargeFolder(folder.AccountedBytes);
            return folder;
        }

        // Without admission: a read is what records a folder. Counted as staged bytes, since no eviction frees them.
        private void ChargeFolder(long bytes)
        {
            if (Store == null) return;
            if (bytes >= 0) Store.Accountant.Charge(bytes);
            else Store.Accountant.Release(-bytes);
            Store.Accountant.AddStagedBytes(bytes);
        }

        #endregion
    }
}
