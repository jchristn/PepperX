namespace PepperX.Core.Services
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Database.Memory;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;

    /// <summary>
    /// Container snapshots as read-only trees of folders and files, for NFS (<c>.snapshot</c>), SMB (Previous Versions), and the
    /// routes a Warden reads them through (archive/FILE_PROTOCOLS_PLAN.md FP25). A live folder is found in a snapshot by its object ID, under
    /// the path it had then: a folder that merely had the same name is never shown in its place.
    /// </summary>
    public sealed class SnapshotTreeService
    {
        #region Public-Members

        /// <summary>
        /// How long the snapshots of a folder may be answered from memory, in milliseconds: a new snapshot appears, and a deleted one
        /// disappears, at most this much later.
        /// </summary>
        public const int FolderCacheMs = 1000;

        /// <summary>
        /// Largest page of a folder.
        /// </summary>
        public const int MaxPage = 1000;

        #endregion

        #region Private-Members

        private const int _MaxCachedNodes = 16384;
        private const int _MaxCachedFolders = 4096;
        private const int _Batch = 256;
        private const int _HashBytes = 16;
        private const int _DepthBytes = 2;
        private const int _CookieShift = 2;
        private const ulong _CookieMark = 1UL << 62;
        private const int _FolderLinks = 2;
        private const string _CookiePrefix = "c";
        private const string _AfterKey = "\0";
        // The character after '/': the first key after every key under a folder starts with the folder's path and this.
        private const string _AfterFolder = "0";
        private readonly IMetadataDatabaseDriver _Db;
        private readonly SnapshotService _Snapshots;
        private readonly PepperXSettings _Settings;
        private readonly ConcurrentDictionary<string, SnapshotTreeNode> _Nodes = new ConcurrentDictionary<string, SnapshotTreeNode>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, CachedFolders> _Folders = new ConcurrentDictionary<string, CachedFolders>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="db">Metadata database.</param>
        /// <param name="snapshots">Snapshots.</param>
        /// <param name="settings">Settings.</param>
        public SnapshotTreeService(IMetadataDatabaseDriver db, SnapshotService snapshots, PepperXSettings settings)
        {
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Snapshots = snapshots ?? throw new ArgumentNullException(nameof(snapshots));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// A snapshot of a container that is ready to be read.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="nameOrId">Snapshot name or identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Snapshot.</returns>
        /// <exception cref="SnapshotNotFoundException">There is no such snapshot.</exception>
        public Task<Snapshot> ReadyAsync(string containerName, string nameOrId, CancellationToken token = default)
        {
            return _Snapshots.ReadReadyAsync(containerName, nameOrId, token);
        }

        /// <summary>
        /// The snapshots that hold a live folder, newest first, with the path it had in each. Snapshots being taken, failed, expired,
        /// or taken for a clone are not among them.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="folderId">Object ID of the live folder.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Folders.</returns>
        public async Task<IReadOnlyList<SnapshotFolder>> FoldersAsync(string containerId, long folderId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            ISnapshotMethods? methods = _Db.Snapshots;
            if (methods == null) return Array.Empty<SnapshotFolder>();
            string key = containerId + "/" + folderId.ToString(CultureInfo.InvariantCulture);
            long now = Environment.TickCount64;
            if (!_Folders.TryGetValue(key, out CachedFolders? cached) || now - cached.ReadMs >= FolderCacheMs)
            {
                cached = new CachedFolders(now, await methods.ReadFoldersAsync(containerId, folderId, token).ConfigureAwait(false));
                if (_Folders.Count >= _MaxCachedFolders) _Folders.Clear();
                _Folders[key] = cached;
            }
            List<SnapshotFolder> result = new List<SnapshotFolder>(cached.Folders.Count);
            DateTime utc = DateTime.UtcNow;
            foreach (SnapshotFolder folder in cached.Folders)
            {
                Snapshot snapshot = folder.Snapshot;
                if (snapshot.State != SnapshotStateEnum.Ready || snapshot.Kind == SnapshotKindEnum.Implicit || !snapshot.AsOfUtc.HasValue) continue;
                if (snapshot.ExpiresUtc.HasValue && snapshot.ExpiresUtc.Value <= utc) continue;
                result.Add(folder);
            }
            return result;
        }

        /// <summary>
        /// Read a file or folder by its path in a snapshot, or null. In a container that does not tell the case of names apart, a
        /// name in another case is found too.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="snapshot">Snapshot.</param>
        /// <param name="path">Path, empty for the root.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Node or null.</returns>
        public async Task<SnapshotTreeNode?> LookupAsync(Container container, Snapshot snapshot, string path, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(container);
            ArgumentNullException.ThrowIfNull(snapshot);
            ArgumentNullException.ThrowIfNull(path);
            path = path.Trim('/');
            SnapshotTreeNode? found = await ExactAsync(snapshot, path, token).ConfigureAwait(false);
            if (found != null || container.NameCase != NameCaseEnum.Insensitive) return found;
            found = await ExactAsync(snapshot, String.Empty, token).ConfigureAwait(false);
            foreach (string part in path.Split('/'))
            {
                if (found == null || found.Kind != FsEntryKindEnum.Directory) return null;
                found = await ChildAsync(container, snapshot, found, part, token).ConfigureAwait(false);
            }
            return found;
        }

        /// <summary>
        /// Read a name in a folder of a snapshot, or null.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="snapshot">Snapshot.</param>
        /// <param name="folder">Folder.</param>
        /// <param name="name">Name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Node or null.</returns>
        public async Task<SnapshotTreeNode?> ChildAsync(Container container, Snapshot snapshot, SnapshotTreeNode folder, string name, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(container);
            ArgumentNullException.ThrowIfNull(snapshot);
            ArgumentNullException.ThrowIfNull(folder);
            if (!IsName(name) || folder.Kind != FsEntryKindEnum.Directory) return null;
            SnapshotTreeNode? exact = await ExactAsync(snapshot, Join(folder.Path, name), token).ConfigureAwait(false);
            if (exact != null || container.NameCase != NameCaseEnum.Insensitive) return exact;
            string? after = null;
            while (true)
            {
                SnapshotTreePage? page = await ListAsync(snapshot, folder, after, MaxPage, token).ConfigureAwait(false);
                if (page == null) return null;
                foreach (SnapshotTreeNode node in page.Nodes)
                {
                    if (String.Equals(node.Name, name, StringComparison.OrdinalIgnoreCase)) return node;
                }
                if (!page.More) return null;
                after = page.Nodes[page.Nodes.Count - 1].NodeId;
            }
        }

        /// <summary>
        /// Read a file or folder by its node ID, or null when the snapshot has none (any more: an object that expired is gone).
        /// </summary>
        /// <param name="snapshot">Snapshot.</param>
        /// <param name="nodeId">Node ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Node or null.</returns>
        public async Task<SnapshotTreeNode?> ReadAsync(Snapshot snapshot, string nodeId, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(snapshot);
            if (!SnapshotTreeNode.IsNodeId(nodeId)) return null;
            string cacheKey = snapshot.Id + ":" + nodeId;
            if (_Nodes.TryGetValue(cacheKey, out SnapshotTreeNode? cached))
            {
                if (cached.Record?.ExpiresUtc == null || cached.Record.ExpiresUtc.Value > DateTime.UtcNow) return cached;
                _Nodes.TryRemove(cacheKey, out _);
            }
            SnapshotTreeNode? node;
            if (String.Equals(nodeId, SnapshotTreeNode.RootNodeId, StringComparison.Ordinal))
            {
                node = await RootAsync(snapshot, token).ConfigureAwait(false);
            }
            else
            {
                byte[] bytes = Convert.FromHexString(nodeId);
                byte[] hash = bytes.AsSpan(0, _HashBytes).ToArray();
                int depth = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(_HashBytes));
                List<BackupObjectRecord> records = await Methods().ReadCurrentByHashAsync(snapshot.Id, hash, hash, token).ConfigureAwait(false);
                if (records.Count != 1) return null;
                node = await AtDepthAsync(snapshot, records[0], depth, token).ConfigureAwait(false);
            }
            if (node != null) Keep(snapshot, node);
            return node;
        }

        /// <summary>
        /// A page of a folder of a snapshot, or null when the node to continue after is not in it.
        /// </summary>
        /// <param name="snapshot">Snapshot.</param>
        /// <param name="folder">Folder.</param>
        /// <param name="afterNodeId">Node ID of the last entry of the previous page, or null.</param>
        /// <param name="maxResults">Page size, 1 to <see cref="MaxPage"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Page or null.</returns>
        public async Task<SnapshotTreePage?> ListAsync(Snapshot snapshot, SnapshotTreeNode folder, string? afterNodeId, int maxResults, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(snapshot);
            ArgumentNullException.ThrowIfNull(folder);
            if (folder.Kind != FsEntryKindEnum.Directory) throw new ArgumentException("Only a folder is listed.", nameof(folder));
            if (String.IsNullOrEmpty(afterNodeId)) return await PageAsync(snapshot, folder.Path, null, maxResults, token).ConfigureAwait(false);
            if (afterNodeId.StartsWith(_CookiePrefix, StringComparison.Ordinal))
            {
                if (!UInt64.TryParse(afterNodeId.AsSpan(_CookiePrefix.Length), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong cookie) || cookie == 0) return null;
                return await ListAfterCookieAsync(snapshot, folder, cookie, maxResults, token).ConfigureAwait(false);
            }
            if (!SnapshotTreeNode.IsNodeId(afterNodeId)) return null;
            byte[] hash = Convert.FromHexString(afterNodeId).AsSpan(0, _HashBytes).ToArray();
            return await PageAfterAsync(snapshot, folder.Path, hash, hash, maxResults, token).ConfigureAwait(false);
        }

        /// <summary>
        /// A page of a folder of a snapshot after a cookie of <see cref="CookieOf"/>, or null when no entry has that cookie.
        /// </summary>
        /// <param name="snapshot">Snapshot.</param>
        /// <param name="folder">Folder.</param>
        /// <param name="cookie">Cookie, or 0 for the first page.</param>
        /// <param name="maxResults">Page size.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Page or null.</returns>
        public async Task<SnapshotTreePage?> ListAfterCookieAsync(Snapshot snapshot, SnapshotTreeNode folder, ulong cookie, int maxResults, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(snapshot);
            ArgumentNullException.ThrowIfNull(folder);
            if (cookie == 0) return await PageAsync(snapshot, folder.Path, null, maxResults, token).ConfigureAwait(false);
            if ((cookie & _CookieMark) == 0) return null;
            // The cookie holds the first 62 bits of the hash.
            byte[] low = new byte[_HashBytes];
            byte[] high = new byte[_HashBytes];
            Array.Fill(high, (byte)0xFF);
            ulong bits = (cookie & (_CookieMark - 1)) << _CookieShift;
            BinaryPrimitives.WriteUInt64BigEndian(low, bits);
            BinaryPrimitives.WriteUInt64BigEndian(high, bits | ((1UL << _CookieShift) - 1));
            return await PageAfterAsync(snapshot, folder.Path, low, high, maxResults, token).ConfigureAwait(false);
        }

        /// <summary>
        /// The number a listing resumes after: the same on every node, and never below 2^62.
        /// </summary>
        /// <param name="nodeId">Node ID of an entry.</param>
        /// <returns>Cookie.</returns>
        public static ulong CookieOf(string nodeId)
        {
            ArgumentNullException.ThrowIfNull(nodeId);
            return (UInt64.Parse(nodeId.AsSpan(0, 16), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture) >> _CookieShift) | _CookieMark;
        }

        /// <summary>
        /// The continuation token that goes on after a cookie: what a Warden asks a node with, which keeps no cookies either.
        /// </summary>
        /// <param name="cookie">Cookie (<see cref="CookieOf"/>), or 0 for the start.</param>
        /// <returns>Token, or null for the start.</returns>
        public static string? TokenOf(ulong cookie)
        {
            return cookie == 0 ? null : _CookiePrefix + cookie.ToString("x16", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Read bytes of a file of a snapshot.
        /// </summary>
        /// <param name="snapshot">Snapshot.</param>
        /// <param name="node">File, or symbolic link.</param>
        /// <param name="offset">Offset.</param>
        /// <param name="count">Most bytes to read.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What was read.</returns>
        /// <exception cref="FileSystemException">The snapshot was deleted, or the node holds no bytes to read.</exception>
        public async Task<FileReadResult> ReadDataAsync(Snapshot snapshot, SnapshotTreeNode node, long offset, int count, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(snapshot);
            ArgumentNullException.ThrowIfNull(node);
            ArgumentOutOfRangeException.ThrowIfNegative(offset);
            ArgumentOutOfRangeException.ThrowIfNegative(count);
            if (node.Record == null || (node.Kind != FsEntryKindEnum.File && node.Kind != FsEntryKindEnum.Symlink))
                throw new FileSystemException(ApiErrorEnum.BadRequest, 400, "'" + RedisKeyCodec.Display(node.Path) + "' of snapshot '" + snapshot.Name + "' is a " + node.Kind + "; it has no bytes to read.");
            long size = node.SizeBytes;
            FileReadResult result = new FileReadResult { SizeBytes = size, Eof = offset >= size || count >= size - offset };
            int want = (int)Math.Min(count, Math.Max(0, size - offset));
            if (want == 0) return result;
            byte[] data = new byte[want];
            try
            {
                await using (ObjectReadHandle handle = await _Snapshots.OpenStringAsync(node.Record, offset, want, token).ConfigureAwait(false))
                {
                    await handle.Payload.ReadExactlyAsync(data, token).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException && ex is not OutOfMemoryException)
            {
                // A deleted snapshot gives its extents up while a client may still read them.
                Snapshot? now = await Methods().ReadAsync(snapshot.Id, token).ConfigureAwait(false);
                if (now == null || now.State != SnapshotStateEnum.Ready) throw new FileSystemException(ApiErrorEnum.StaleObject, 404, "Snapshot '" + snapshot.Name + "' was deleted.");
                throw;
            }
            result.Data = data;
            return result;
        }

        /// <summary>
        /// Where a symbolic link of a snapshot points, as it was stored.
        /// </summary>
        /// <param name="snapshot">Snapshot.</param>
        /// <param name="node">Symbolic link.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Target.</returns>
        public async Task<string> ReadLinkAsync(Snapshot snapshot, SnapshotTreeNode node, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(node);
            if (node.Kind != FsEntryKindEnum.Symlink) return String.Empty;
            FileReadResult read = await ReadDataAsync(snapshot, node, 0, FilesSettings.MaxRangeIoBytes, token).ConfigureAwait(false);
            return Encoding.UTF8.GetString(read.Data);
        }

        /// <summary>
        /// The mode, owner, and times a file or folder had when the snapshot was taken, or what it has without any of its own.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="snapshot">Snapshot.</param>
        /// <param name="node">Node.</param>
        /// <returns>Attributes; every time is set.</returns>
        public PosixAttributes PosixOf(Container container, Snapshot snapshot, SnapshotTreeNode node)
        {
            ArgumentNullException.ThrowIfNull(container);
            ArgumentNullException.ThrowIfNull(snapshot);
            ArgumentNullException.ThrowIfNull(node);
            bool directory = node.Kind == FsEntryKindEnum.Directory;
            PosixAttributes result;
            if (node.Record == null)
            {
                result = new PosixAttributes
                {
                    Mode = node.Root?.Mode ?? container.DefaultDirectoryMode ?? _Settings.Files.DefaultDirectoryMode,
                    Uid = node.Root?.Uid ?? container.DefaultUid ?? _Settings.Files.DefaultUid,
                    Gid = node.Root?.Gid ?? container.DefaultGid ?? _Settings.Files.DefaultGid,
                    ModifiedUtc = node.Root?.ModifiedUtc
                };
            }
            else
            {
                PosixAttributes? stored = PosixAttributes.CloneOrNull(node.Record.Posix);
                result = stored ?? PosixAttributes.Defaults;
                if (stored == null && directory) result.Mode = container.DefaultDirectoryMode ?? _Settings.Files.DefaultDirectoryMode;
            }
            // A folder that is no object of its own has no time either: it was there when the snapshot was taken.
            DateTime fallback = node.Record?.CreatedUtc ?? snapshot.AsOfUtc ?? snapshot.CreatedUtc;
            result.ModifiedUtc ??= fallback;
            result.ChangedUtc ??= result.ModifiedUtc;
            result.AccessedUtc ??= result.ModifiedUtc;
            result.BirthUtc ??= fallback;
            result.LinkCount = Math.Max(directory ? _FolderLinks : 1, node.LinkCount);
            return result;
        }

        #endregion

        #region Private-Methods

        private ISnapshotMethods Methods()
        {
            return _Db.Snapshots ?? throw new InvalidOperationException("The metadata database has no snapshots.");
        }

        private static bool IsName(string? name)
        {
            return !String.IsNullOrEmpty(name) && name != "." && name != ".." && name.IndexOf('/') < 0 && name.IndexOf('\0') < 0;
        }

        private static string Join(string folder, string name)
        {
            return folder.Length == 0 ? name : folder + "/" + name;
        }

        private void Keep(Snapshot snapshot, SnapshotTreeNode node)
        {
            // A folder without an object of its own is there while a name under it is, which may expire: it is read each time.
            if (node.Kind == FsEntryKindEnum.Directory && node.Record == null && node.Path.Length > 0) return;
            if (_Nodes.Count >= _MaxCachedNodes) _Nodes.Clear();
            _Nodes[snapshot.Id + ":" + node.NodeId] = node;
        }

        private static bool IsExpired(BackupObjectRecord record)
        {
            return record.ExpiresUtc.HasValue && record.ExpiresUtc.Value <= DateTime.UtcNow;
        }

        private static string NodeIdOf(string firstKey, int depth)
        {
            byte[] id = new byte[_HashBytes + _DepthBytes];
            SHA256.HashData(RedisKeyCodec.Encode(firstKey)).AsSpan(0, _HashBytes).CopyTo(id);
            BinaryPrimitives.WriteUInt16BigEndian(id.AsSpan(_HashBytes), checked((ushort)depth));
            return Convert.ToHexString(id).ToLowerInvariant();
        }

        private static int DepthOf(string path)
        {
            if (path.Length == 0) return 0;
            int depth = 1;
            foreach (char c in path)
            {
                if (c == '/') depth++;
            }
            return depth;
        }

        private static SnapshotTreeNode FileOf(BackupObjectRecord record)
        {
            FsEntryKindEnum kind = FsEntryKindEnum.File;
            if (record.ValueType != ValueTypeEnum.String) kind = FsEntryKindEnum.Structured;
            else if (String.Equals(record.ContentType, MemoryNamespaceMethods.SymlinkContentType, StringComparison.Ordinal)) kind = FsEntryKindEnum.Symlink;
            else kind = SpecialFiles.KindOf(record.ContentType, record.SizeBytes) ?? FsEntryKindEnum.File;
            return new SnapshotTreeNode(NodeIdOf(record.Key, DepthOf(record.Key)), record.Key, kind, record);
        }

        // A folder from the first key at or under it, which is its own when it is an object.
        private static SnapshotTreeNode FolderOf(string path, BackupObjectRecord first)
        {
            BackupObjectRecord? own = first.Key.Length == path.Length + 1 ? first : null;
            return new SnapshotTreeNode(NodeIdOf(first.Key, DepthOf(path)), path, FsEntryKindEnum.Directory, own);
        }

        private async Task<SnapshotTreeNode> RootAsync(Snapshot snapshot, CancellationToken token)
        {
            FsRootAttributes? root = await Methods().ReadRootFolderAsync(snapshot.Id, token).ConfigureAwait(false);
            return new SnapshotTreeNode(SnapshotTreeNode.RootNodeId, String.Empty, FsEntryKindEnum.Directory, null, root);
        }

        private async Task<SnapshotTreeNode?> ExactAsync(Snapshot snapshot, string path, CancellationToken token)
        {
            if (path.Length == 0) return await ReadAsync(snapshot, SnapshotTreeNode.RootNodeId, token).ConfigureAwait(false);
            BackupObjectRecord? file = await Methods().ReadEntryAsync(snapshot.Id, path, null, token).ConfigureAwait(false);
            if (file != null && !IsExpired(file)) return FileOf(file);
            return await FolderAsync(snapshot, path, token).ConfigureAwait(false);
        }

        private async Task<SnapshotTreeNode?> FolderAsync(Snapshot snapshot, string path, CancellationToken token)
        {
            BackupObjectRecord? first = null;
            string? from = null;
            int limit = 1;
            while (true)
            {
                List<BackupObjectRecord> batch = await Methods().ReadCurrentFromAsync(snapshot.Id, path + "/", from, limit, token).ConfigureAwait(false);
                foreach (BackupObjectRecord record in batch)
                {
                    first ??= record;
                    if (!IsExpired(record)) return FolderOf(path, first);
                    from = record.Key + _AfterKey;
                }
                // Nothing under it, or nothing that has not expired.
                if (batch.Count < limit) return null;
                limit = _Batch;
            }
        }

        private async Task<SnapshotTreeNode?> AtDepthAsync(Snapshot snapshot, BackupObjectRecord record, int depth, CancellationToken token)
        {
            bool own = record.Key.EndsWith('/');
            string[] parts = (own ? record.Key.Substring(0, record.Key.Length - 1) : record.Key).Split('/');
            if (depth < 1 || depth > parts.Length) return null;
            if (depth == parts.Length && !own) return IsExpired(record) ? null : FileOf(record);
            string path = String.Join('/', parts, 0, depth);
            return IsExpired(record) ? await FolderAsync(snapshot, path, token).ConfigureAwait(false) : FolderOf(path, record);
        }

        private async Task<SnapshotTreePage?> PageAfterAsync(Snapshot snapshot, string folder, byte[] low, byte[] high, int maxResults, CancellationToken token)
        {
            List<BackupObjectRecord> records = await Methods().ReadCurrentByHashAsync(snapshot.Id, low, high, token).ConfigureAwait(false);
            if (records.Count != 1) return null;
            string prefix = folder.Length == 0 ? String.Empty : folder + "/";
            string key = records[0].Key;
            if (!key.StartsWith(prefix, StringComparison.Ordinal) || key.Length == prefix.Length) return null;
            int slash = key.IndexOf('/', prefix.Length);
            string from = slash < 0 ? key + _AfterKey : key.Substring(0, slash) + _AfterFolder;
            return await PageAsync(snapshot, folder, from, maxResults, token).ConfigureAwait(false);
        }

        private async Task<SnapshotTreePage> PageAsync(Snapshot snapshot, string folder, string? from, int maxResults, CancellationToken token)
        {
            maxResults = Math.Clamp(maxResults, 1, MaxPage);
            SnapshotTreePage page = new SnapshotTreePage();
            string prefix = folder.Length == 0 ? String.Empty : folder + "/";
            string? group = null;
            BackupObjectRecord? first = null;
            bool emitted = false;
            while (true)
            {
                List<BackupObjectRecord> batch = await Methods().ReadCurrentFromAsync(snapshot.Id, prefix, from, _Batch, token).ConfigureAwait(false);
                foreach (BackupObjectRecord record in batch)
                {
                    from = record.Key + _AfterKey;
                    if (record.Key.Length == prefix.Length) continue;
                    int slash = record.Key.IndexOf('/', prefix.Length);
                    string child = slash < 0 ? record.Key : record.Key.Substring(0, slash);
                    if (slash < 0)
                    {
                        if (IsExpired(record)) continue;
                    }
                    else
                    {
                        if (!String.Equals(group, child, StringComparison.Ordinal))
                        {
                            group = child;
                            first = record;
                            emitted = false;
                        }
                        // One entry stands for everything under a folder: the rest of it is passed over, in the next read as well.
                        if (emitted) from = child + _AfterFolder;
                        if (emitted || IsExpired(record)) continue;
                    }
                    if (!IsName(child.Substring(prefix.Length))) continue;
                    if (page.Nodes.Count == maxResults)
                    {
                        page.More = true;
                        return page;
                    }
                    if (slash < 0)
                    {
                        page.Nodes.Add(FileOf(record));
                    }
                    else
                    {
                        page.Nodes.Add(FolderOf(child, first!));
                        emitted = true;
                        from = child + _AfterFolder;
                    }
                }
                if (batch.Count < _Batch) return page;
            }
        }

        // The snapshots of a folder, and when they were read.
        private sealed class CachedFolders
        {
            internal long ReadMs { get; }

            internal List<SnapshotFolder> Folders { get; }

            internal CachedFolders(long readMs, List<SnapshotFolder> folders)
            {
                ReadMs = readMs;
                Folders = folders;
            }
        }

        #endregion
    }
}
