namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.FileState;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;

    /// <summary>
    /// The node filesystem API (FILE_PROTOCOLS_PLAN.md FP6, design/files/DX.md "Node filesystem API") over the namespace
    /// (<see cref="FsNamespaceService"/>, FP3) and the file data path (<see cref="FileDataService"/>, FP2): objects addressed by
    /// ID, folders listed by page, names created, removed, renamed, and linked, bytes read and written by range, and the
    /// protocol state routes Warden uses (FP5). REST, WebSockets, and MCP share it, so every surface answers alike. This type
    /// is thread-safe.
    /// </summary>
    public sealed partial class FileSystemApiService
    {
        #region Public-Members

        /// <summary>
        /// The word that names a container's root folder in place of its object ID (<c>/fs/objects/root</c>).
        /// </summary>
        public const string RootAlias = "root";

        /// <summary>
        /// Snapshots as read-only trees, or null where there are none (FP25).
        /// </summary>
        public SnapshotTreeService? SnapshotTree { get; set; } = null;

        #endregion

        #region Private-Members

        private const int _DirectoryPage = 1000;
        private static readonly Regex _ModePattern = new Regex("^[0-7]{3,4}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private readonly IMetadataDatabaseDriver _Db;
        private readonly FsNamespaceService _Namespace;
        private readonly FileDataService _Data;
        private readonly PepperXSettings _Settings;
        private readonly FileStateService? _State;
        private readonly string _NodeId;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="db">Metadata driver; must offer <see cref="IMetadataDatabaseDriver.Namespace"/>.</param>
        /// <param name="names">Namespace service.</param>
        /// <param name="data">File data path of this controller.</param>
        /// <param name="settings">Settings.</param>
        /// <param name="state">Cluster-wide protocol state, or null when this controller offers none (the state routes refuse).</param>
        /// <param name="nodeId">This controller's node ID, which names the state it records.</param>
        public FileSystemApiService(IMetadataDatabaseDriver db, FsNamespaceService names, FileDataService data, PepperXSettings settings, FileStateService? state, string nodeId)
        {
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Namespace = names ?? throw new ArgumentNullException(nameof(names));
            _Data = data ?? throw new ArgumentNullException(nameof(data));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _State = state;
            _NodeId = String.IsNullOrEmpty(nodeId) ? throw new ArgumentNullException(nameof(nodeId)) : nodeId;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Parse an object reference from a route: <see cref="RootAlias"/> (the root folder, returned as 0) or a positive object ID.
        /// </summary>
        /// <param name="text">Reference.</param>
        /// <returns>The object ID, or 0 for the root folder.</returns>
        /// <exception cref="ArgumentException">The reference is neither.</exception>
        public static long ParseObjectRef(string? text)
        {
            if (String.Equals(text, RootAlias, StringComparison.OrdinalIgnoreCase)) return 0;
            if (!Int64.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long id) || id <= 0)
                throw new ArgumentException("The object ID must be a positive number or 'root'; got '" + text + "'.");
            return id;
        }

        /// <summary>
        /// Resolve a path to its entry and object (<c>GET .../fs/resolve</c>).
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="path">Path without a leading '/'; empty for the root.</param>
        /// <param name="followSymlinks">Follow links in every part, the last included (up to <c>Files.MaxSymlinkDepth</c>).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The resolution.</returns>
        /// <exception cref="FileSystemException">NotFound or NotADirectory, with the resolved part and the missing name.</exception>
        public async Task<FileResolution> ResolveAsync(string containerName, string path, bool followSymlinks, CancellationToken token = default)
        {
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            path = TrimSlashes(path ?? throw new ArgumentNullException(nameof(path)));
            if (path.Length > 0) ValidateKey(path, false);
            path = await SpellAsync(container, path, token).ConfigureAwait(false);
            FsEntry entry = followSymlinks
                ? await WalkAsync(container, path, true, token).ConfigureAwait(false)
                : await LookupAsync(container, path, token).ConfigureAwait(false) ?? await WalkAsync(container, path, false, token).ConfigureAwait(false);
            entry = await IdentifyAsync(container, entry, token).ConfigureAwait(false);
            long parentId = entry.Path.Length == 0 ? container.RootObjectId : await ObjectIdAtAsync(container, ParentOf(entry.Path), token).ConfigureAwait(false);
            return new FileResolution
            {
                Path = entry.Path,
                ParentId = parentId,
                Name = entry.Name,
                Object = await ObjectOfAsync(container, entry, token).ConfigureAwait(false)
            };
        }

        /// <summary>
        /// An object's attributes (<c>GET .../fs/objects/{id}</c>).
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="objectId">Object ID, or 0 for the root folder.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The object.</returns>
        /// <exception cref="FileSystemException">StaleObject when the ID names nothing in the container.</exception>
        public async Task<FileObject> ReadObjectAsync(string containerName, long objectId, CancellationToken token = default)
        {
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            FsEntry entry = await LocateFileAsync(container, objectId, token).ConfigureAwait(false);
            return await ObjectOfAsync(container, entry, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Change attributes, truncate, or extend (<c>PATCH .../fs/objects/{id}</c>).
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="objectId">Object ID.</param>
        /// <param name="update">What to change.</param>
        /// <param name="ifMatch">ETag the object must have, <c>*</c>, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="shareClient">Who asks, for the share modes a size change must respect: see <see cref="RequireShareAsync"/>.</param>
        /// <returns>The object after the change.</returns>
        public async Task<FileObject> UpdateAttributesAsync(string containerName, long objectId, FileAttributesUpdate update, string? ifMatch, CancellationToken token = default, string? shareClient = null)
        {
            if (update == null) throw new ArgumentNullException(nameof(update));
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            FsEntry entry = await IdentifyAsync(container, await LocateFileAsync(container, objectId, token).ConfigureAwait(false), token).ConfigureAwait(false);
            FileObject current = await ObjectOfAsync(container, entry, token).ConfigureAwait(false);
            RequireMatch(ifMatch, current);
            ValidateMode(update.Mode);
            ValidateId(update.Uid, nameof(update.Uid));
            ValidateId(update.Gid, nameof(update.Gid));
            if (entry.IsUnlinked && ChangesAttributes(update))
                throw new FileSystemException(ApiErrorEnum.StaleObject, 404, "Object " + objectId + " has no name any more. Only its data and SizeBytes can change until its last open is closed.");

            if (update.SizeBytes.HasValue)
            {
                if (update.SizeBytes.Value < 0) throw new ArgumentException("SizeBytes must be zero or greater.");
                RequireFile(entry, container);
                await RequireShareAsync(container, entry, FileShareAccessEnum.Write, shareClient, token).ConfigureAwait(false);
                await _Data.SetSizeAsync(entry.ObjectId, update.SizeBytes.Value, token).ConfigureAwait(false);
            }

            FileAttributes attributes = AttributesOf(update);
            if (attributes.Any())
            {
                if (entry.Kind == FsEntryKindEnum.Structured) throw NotAFile(container, entry);
                if (entry.Path.Length == 0) await _Namespace.SetRootAttributesAsync(container.Name, attributes, token).ConfigureAwait(false);
                else await _Namespace.SetAttributesAsync(container.Name, entry.Path, attributes, token).ConfigureAwait(false);
            }

            FsEntry after = await LocateFileAsync(container, entry.ObjectId, token).ConfigureAwait(false);
            return await ObjectOfAsync(container, after, token).ConfigureAwait(false);
        }

        /// <summary>
        /// One page of a folder's names (<c>GET .../entries</c>, <c>POST .../entries/enumerate</c>), in byte order of the names in
        /// both modes. The continuation token is the last name of the page, so names created or removed meanwhile move nothing.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="folderId">Folder object ID, or 0 for the root.</param>
        /// <param name="query">Query, or null for the first 100 names.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The page.</returns>
        public async Task<EnumerationResult<FileEntry>> ListEntriesAsync(string containerName, long folderId, FileEntryQuery? query, CancellationToken token = default)
        {
            query ??= new FileEntryQuery();
            if (!query.Validate(out string? invalid)) throw new ArgumentException(invalid);
            if (query.Ordering != EnumerationOrderEnum.KeyAscending)
                throw new ArgumentException("A folder lists its names in byte order: Ordering must be KeyAscending; got " + query.Ordering + ".");
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            FsEntry folder = await LocateAsync(container, folderId, token).ConfigureAwait(false);
            if (folder.Kind != FsEntryKindEnum.Directory) throw NotADirectory(container, folder.Path, null);

            EnumerationResult<FileEntry> result = new EnumerationResult<FileEntry> { MaxResults = query.MaxResults };
            string? after = DecodeCursor(query.ContinuationToken);
            List<FsEntry> names = await Names.ReadNamesAsync(container.Id, folder.Path, after, query.Prefix, query.Skip, query.MaxResults + 1, token).ConfigureAwait(false);
            bool more = names.Count > query.MaxResults;
            if (more) names.RemoveAt(names.Count - 1);
            foreach (FsEntry entry in names)
            {
                FsEntry identified = await IdentifyAsync(container, entry, token).ConfigureAwait(false);
                result.Objects.Add(await EntryOfAsync(container, identified, query.IncludeAttributes, token).ConfigureAwait(false));
            }

            // Counted from the last name of the page, so the numbers fit it while the folder changes.
            string? last = names.Count > 0 ? names[names.Count - 1].Name : after;
            FsEntryCount count = await Names.CountNamesAsync(container.Id, folder.Path, query.Prefix, last, token).ConfigureAwait(false);
            result.EndOfResults = !more;
            result.ContinuationToken = more ? EncodeCursor(names[names.Count - 1].Name) : null;
            result.TotalRecords = count.Total;
            result.RecordsRemaining = more ? Math.Max(1, count.After) : 0;
            result.EndUtc = DateTime.UtcNow;
            return result;
        }

        /// <summary>
        /// Create a file, folder, link, or special file in a folder (<c>POST .../fs/objects/{id}/entries</c>).
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="parentId">Folder object ID, or 0 for the root.</param>
        /// <param name="request">What to create.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The entry, and whether it was created (false: an existing entry answered a request that is not exclusive).</returns>
        public async Task<FileEntryCreateResult> CreateEntryAsync(string containerName, long parentId, FileEntryCreateRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            FsEntry parent = await LocateAsync(container, parentId, token).ConfigureAwait(false);
            if (parent.Kind != FsEntryKindEnum.Directory) throw NotADirectory(container, parent.Path, null);

            string relative = RelativeOf(request);
            string path = await SpellParentAsync(container, Join(parent.Path, relative), token).ConfigureAwait(false);
            FsEntryKindEnum kind = KindOf(request.Kind);
            ValidateMode(request.Mode);
            ValidateId(request.Uid, nameof(request.Uid));
            ValidateId(request.Gid, nameof(request.Gid));
            FsNamespaceService.ValidateRequest(kind, request.SymlinkTarget, request.DeviceMajor, request.DeviceMinor);
            KeyRules.Validate(path, kind != FsEntryKindEnum.Directory);

            string folder = ParentOf(path);
            if (request.CreateParents) await CreateFoldersAsync(container, parent.Path, folder, token).ConfigureAwait(false);
            else await RequireFolderAsync(container, folder, token).ConfigureAwait(false);

            FsEntry? existing = await LookupAsync(container, path, token).ConfigureAwait(false);
            if (existing != null)
            {
                if (request.Exclusive || existing.Kind != kind) throw AlreadyExists(container, existing);
                FsEntry found = await IdentifyAsync(container, existing, token).ConfigureAwait(false);
                return new FileEntryCreateResult { Created = false, Entry = await EntryOfAsync(container, found, true, token).ConfigureAwait(false) };
            }

            FsCreateRequest create = new FsCreateRequest
            {
                Kind = kind,
                Mode = request.Mode,
                Uid = request.Uid,
                Gid = request.Gid,
                SymlinkTarget = request.SymlinkTarget,
                DeviceMajor = request.DeviceMajor,
                DeviceMinor = request.DeviceMinor,
                Exclusive = true
            };
            FsEntry created = await _Namespace.CreateAsync(container.Name, path, create, token).ConfigureAwait(false);
            created = await IdentifyAsync(container, created, token).ConfigureAwait(false);
            return new FileEntryCreateResult { Created = true, Entry = await EntryOfAsync(container, created, true, token).ConfigureAwait(false) };
        }

        /// <summary>
        /// Remove a name from a folder (<c>DELETE .../fs/objects/{id}/entries?name=</c>). A folder must be empty.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="parentId">Folder object ID, or 0 for the root.</param>
        /// <param name="name">Name in the folder.</param>
        /// <param name="expectKind">Refuse the name unless it is a file (anything but a folder) or a folder; null for either.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="shareClient">Who asks, for the share modes a removal must respect: see <see cref="RequireShareAsync"/>.</param>
        /// <returns>Task.</returns>
        public async Task RemoveEntryAsync(string containerName, long parentId, string name, FileKindEnum? expectKind, CancellationToken token = default, string? shareClient = null)
        {
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            FsEntry parent = await LocateAsync(container, parentId, token).ConfigureAwait(false);
            if (parent.Kind != FsEntryKindEnum.Directory) throw NotADirectory(container, parent.Path, null);
            string path = Join(parent.Path, RequireName(name, "name"));
            ValidateKey(path, false);
            path = await SpellAsync(container, path, token).ConfigureAwait(false);
            FsEntry entry = await LookupAsync(container, path, token).ConfigureAwait(false) ?? throw MissingName(container, parent.Path, name);
            if (entry.Kind == FsEntryKindEnum.Directory)
            {
                if (expectKind.HasValue && expectKind.Value != FileKindEnum.Directory) throw IsADirectory(container, path);
                await _Namespace.RemoveDirectoryAsync(container.Name, path, token).ConfigureAwait(false);
                return;
            }
            if (expectKind == FileKindEnum.Directory) throw NotADirectory(container, path, null);
            await RequireShareAsync(container, entry, FileShareAccessEnum.Delete, shareClient, token).ConfigureAwait(false);
            await _Namespace.RemoveAsync(container.Name, path, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Rename or move a name inside the container (<c>POST .../fs/rename</c>).
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="request">Source, target, and whether to replace.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="shareClient">Who asks, for the share modes a rename must respect: see <see cref="RequireShareAsync"/>.</param>
        /// <returns>Where the object is now.</returns>
        public async Task<FileRenameResult> RenameAsync(string containerName, FileRenameRequest request, CancellationToken token = default, string? shareClient = null)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            string source = await PathOfRequestAsync(container, request.SourcePath, request.SourceParentId, request.SourceName, request.SourceNameBase64, "Source", token).ConfigureAwait(false);
            string target = await PathOfRequestAsync(container, request.TargetPath, request.TargetParentId, request.TargetName, request.TargetNameBase64, "Target", token).ConfigureAwait(false);
            if (source.Length == 0) throw new ArgumentException("The root folder cannot be renamed.");
            if (target.Length == 0) throw new ArgumentException("Nothing can be renamed to the root folder.");

            ValidateKey(source, false);
            source = await SpellAsync(container, source, token).ConfigureAwait(false);
            target = await SpellParentAsync(container, target, token).ConfigureAwait(false);
            FsEntry moving = await LookupAsync(container, source, token).ConfigureAwait(false) ?? await WalkAsync(container, source, false, token).ConfigureAwait(false);
            if (moving.Kind == FsEntryKindEnum.Directory) ValidateKey(target + "/", false);
            else ValidateKey(target, true);
            await RequireFolderAsync(container, ParentOf(target), token).ConfigureAwait(false);
            FsEntry? replaced = await LookupAsync(container, target, token).ConfigureAwait(false);
            if (replaced != null && !request.Replace && !String.Equals(source, target, StringComparison.Ordinal)) throw AlreadyExists(container, replaced);

            await RequireShareAsync(container, moving, FileShareAccessEnum.Delete, shareClient, token).ConfigureAwait(false);
            if (replaced != null && replaced.ObjectId != moving.ObjectId) await RequireShareAsync(container, replaced, FileShareAccessEnum.Delete, shareClient, token).ConfigureAwait(false);

            FsEntry moved = await _Namespace.RenameAsync(container.Name, source, target, request.Replace, token).ConfigureAwait(false);
            moved = await IdentifyAsync(container, moved, token).ConfigureAwait(false);
            long? replacedId = replaced != null && replaced.ObjectId > 0 && replaced.ObjectId != moving.ObjectId ? replaced.ObjectId : null;
            return new FileRenameResult
            {
                ObjectId = moved.ObjectId,
                ParentId = await ObjectIdAtAsync(container, ParentOf(moved.Path), token).ConfigureAwait(false),
                Name = moved.Name,
                Path = moved.Path,
                ReplacedObjectId = replacedId
            };
        }

        /// <summary>
        /// Give a file another name (<c>POST .../fs/link</c>).
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="request">The file and the new name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The new entry.</returns>
        public async Task<FileEntry> LinkAsync(string containerName, FileLinkRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            FsEntry source = await LocateAsync(container, request.ObjectId, token).ConfigureAwait(false);
            if (source.Kind == FsEntryKindEnum.Directory) throw new FileSystemException(ApiErrorEnum.IsADirectory, 409, "'" + Display(source.Path) + "' is a folder, and folders cannot have a second name.");
            if (source.Kind != FsEntryKindEnum.File && !SpecialFiles.IsSpecial(source.Kind)) throw NotAFile(container, source);
            string target = await PathOfRequestAsync(container, request.TargetPath, request.TargetParentId, request.TargetName, request.TargetNameBase64, "Target", token).ConfigureAwait(false);
            if (target.Length == 0) throw new ArgumentException("The new name cannot be the root folder.");
            ValidateKey(target, true);
            target = await SpellParentAsync(container, target, token).ConfigureAwait(false);
            await RequireFolderAsync(container, ParentOf(target), token).ConfigureAwait(false);
            FsEntry? existing = await LookupAsync(container, target, token).ConfigureAwait(false);
            if (existing != null) throw AlreadyExists(container, existing);
            FsEntry linked = await _Namespace.LinkAsync(container.Name, source.Path, target, token).ConfigureAwait(false);
            return await EntryOfAsync(container, linked, true, token).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private INamespaceMethods Names
        {
            get
            {
                return _Db.Namespace ?? throw NoNamespace();
            }
        }

        private static NotSupportedInModeException NoNamespace()
        {
            return new NotSupportedInModeException(ServerModeEnum.Durable, "This node has no namespace, so it offers no filesystem API.");
        }

        private async Task<Container> ContainerAsync(string containerName, CancellationToken token)
        {
            if (String.IsNullOrEmpty(containerName)) throw new ArgumentNullException(nameof(containerName));
            return await _Db.Containers.ReadByNameAsync(containerName, token).ConfigureAwait(false) ?? throw new ContainerNotFoundException(containerName);
        }

        // A case-insensitive container finds a name in any case (F14): the path with every part that exists spelled as it is stored.
        private async Task<string> SpellAsync(Container container, string path, CancellationToken token)
        {
            if (container.NameCase != NameCaseEnum.Insensitive || path.Length == 0) return path;
            return await Names.SpellingOfAsync(container.Id, path, token).ConfigureAwait(false);
        }

        // The path of a name to be made: its folder as stored and the name as given, so a name that differs from another only in
        // case is refused with NameCaseConflict and never replaces it.
        private async Task<string> SpellParentAsync(Container container, string path, CancellationToken token)
        {
            string folder = ParentOf(path);
            if (folder.Length == 0) return path;
            return Join(await SpellAsync(container, folder, token).ConfigureAwait(false), NameOf(path));
        }

        // The live entry at a path, with the root's object ID filled in.
        private async Task<FsEntry?> LookupAsync(Container container, string path, CancellationToken token)
        {
            FsEntry? entry = await Names.LookupAsync(container.Id, path, token).ConfigureAwait(false);
            if (entry != null && path.Length == 0) entry.ObjectId = container.RootObjectId;
            return entry;
        }

        // The entry an object ID names in this container, or StaleObject.
        private async Task<FsEntry> LocateAsync(Container container, long objectId, CancellationToken token)
        {
            if (objectId == 0 || objectId == container.RootObjectId)
            {
                return new FsEntry { ObjectId = container.RootObjectId, Kind = FsEntryKindEnum.Directory };
            }
            string? path = await Names.PathOfAsync(container.Id, objectId, token).ConfigureAwait(false);
            FsEntry? entry = path != null ? await LookupAsync(container, path, token).ConfigureAwait(false) : null;
            if (entry == null || (entry.ObjectId != objectId && entry.ObjectId != 0)) throw Stale(container, objectId);
            if (entry.ObjectId == 0) entry.ObjectId = objectId;
            return entry;
        }

        // What an object ID names, also a file whose last name went while a client has it open (F26): for reading, writing, locking, and
        // closing it. Everything that acts on a name uses LocateAsync.
        private async Task<FsEntry> LocateFileAsync(Container container, long objectId, CancellationToken token)
        {
            try
            {
                return await LocateAsync(container, objectId, token).ConfigureAwait(false);
            }
            catch (FileSystemException ex) when (ex.ErrorType == ApiErrorEnum.StaleObject)
            {
                Extent? row = await _Db.Extents.ReadCurrentByObjectIdAsync(objectId, token).ConfigureAwait(false);
                if (row == null || row.State != ExtentStateEnum.Unlinked || !String.Equals(row.ContainerId, container.Id, StringComparison.Ordinal)) throw;
                return new FsEntry { ObjectId = objectId, Kind = FsEntryKindEnum.File, IsUnlinked = true };
            }
        }

        private static FileAttributes AttributesOf(FileAttributesUpdate update)
        {
            return new FileAttributes
            {
                Mode = update.Mode,
                Uid = update.Uid,
                Gid = update.Gid,
                AccessedUtc = update.AccessedUtc,
                ModifiedUtc = update.ModifiedToServerTime ? DateTime.UtcNow : update.ModifiedUtc,
                DosAttributes = update.DosAttributes
            };
        }

        private static bool ChangesAttributes(FileAttributesUpdate update)
        {
            return AttributesOf(update).Any();
        }

        // A folder that exists only because names are under it has no object ID in Memory mode; the filesystem API addresses
        // objects by ID, so such a folder gets its own key (and with it an ID) the first time the API names it.
        private async Task<FsEntry> IdentifyAsync(Container container, FsEntry entry, CancellationToken token)
        {
            if (entry.ObjectId != 0 || entry.Kind != FsEntryKindEnum.Directory || entry.Path.Length == 0) return entry;
            await _Namespace.SetAttributesAsync(container.Name, entry.Path, new FileAttributes(), token).ConfigureAwait(false);
            return await LookupAsync(container, entry.Path, token).ConfigureAwait(false) ?? entry;
        }

        private async Task<long> ObjectIdAtAsync(Container container, string path, CancellationToken token)
        {
            if (path.Length == 0) return container.RootObjectId;
            FsEntry? entry = await LookupAsync(container, path, token).ConfigureAwait(false);
            if (entry == null) return 0;
            return (await IdentifyAsync(container, entry, token).ConfigureAwait(false)).ObjectId;
        }

        // Walk a path part by part for a precise error, following links when asked to.
        private async Task<FsEntry> WalkAsync(Container container, string path, bool follow, CancellationToken token)
        {
            List<string> remaining = new List<string>(Split(path));
            string current = String.Empty;
            int links = 0;
            int limit = _Settings.Files.MaxSymlinkDepth;
            while (remaining.Count > 0)
            {
                string part = remaining[0];
                remaining.RemoveAt(0);
                if (part == ".") continue;
                if (part == "..")
                {
                    current = ParentOf(current);
                    continue;
                }
                string candidate = await SpellAsync(container, Join(current, part), token).ConfigureAwait(false);
                FsEntry entry = await LookupAsync(container, candidate, token).ConfigureAwait(false) ?? throw MissingName(container, current, part);
                if (entry.Kind == FsEntryKindEnum.Symlink && follow)
                {
                    links++;
                    if (links > limit)
                        throw new FileSystemException(ApiErrorEnum.BadRequest, 400, "'" + Display(path) + "' passes through more than " + limit.ToString(CultureInfo.InvariantCulture) + " links (Files.MaxSymlinkDepth); a link may point at itself.", Context("ResolvedPath", current));
                    string target = await SymlinkTargetAsync(entry, token).ConfigureAwait(false);
                    if (target.StartsWith('/')) current = String.Empty;
                    remaining.InsertRange(0, Split(TrimSlashes(target)));
                    continue;
                }
                if (remaining.Count > 0 && entry.Kind != FsEntryKindEnum.Directory) throw NotADirectory(container, candidate, current);
                current = candidate;
            }
            return await LookupAsync(container, current, token).ConfigureAwait(false) ?? throw MissingName(container, ParentOf(current), NameOf(current));
        }

        private async Task RequireFolderAsync(Container container, string folder, CancellationToken token)
        {
            if (folder.Length == 0) return;
            FsEntry entry = await LookupAsync(container, folder, token).ConfigureAwait(false) ?? await WalkAsync(container, folder, false, token).ConfigureAwait(false);
            if (entry.Kind != FsEntryKindEnum.Directory) throw NotADirectory(container, folder, ParentOf(folder));
        }

        private async Task CreateFoldersAsync(Container container, string below, string folder, CancellationToken token)
        {
            if (folder.Length <= below.Length) return;
            string current = below;
            foreach (string part in Split(folder.Substring(below.Length).TrimStart('/')))
            {
                current = Join(current, part);
                FsEntry? entry = await LookupAsync(container, current, token).ConfigureAwait(false);
                if (entry == null)
                {
                    await _Namespace.CreateAsync(container.Name, current, new FsCreateRequest { Kind = FsEntryKindEnum.Directory, Exclusive = false }, token).ConfigureAwait(false);
                }
                else if (entry.Kind != FsEntryKindEnum.Directory)
                {
                    throw NotADirectory(container, current, ParentOf(current));
                }
            }
        }

        private async Task<string> PathOfRequestAsync(Container container, string? path, long? parentId, string? name, string? nameBase64, string side, CancellationToken token)
        {
            string? decoded = RequestKeys.Resolve(name, nameBase64, side + "Name");
            if (path != null)
            {
                if (parentId.HasValue || decoded != null) throw new ArgumentException("Give " + side + "Path, or " + side + "ParentId with " + side + "Name, not both.");
                return TrimSlashes(path);
            }
            if (decoded == null) throw new ArgumentException(side + "Path, or " + side + "ParentId with " + side + "Name, is required.");
            FsEntry parent = await LocateAsync(container, parentId ?? 0, token).ConfigureAwait(false);
            if (parent.Kind != FsEntryKindEnum.Directory) throw NotADirectory(container, parent.Path, null);
            return Join(parent.Path, RequireName(decoded, side + "Name"));
        }

        private static string RelativeOf(FileEntryCreateRequest request)
        {
            string? name = RequestKeys.Resolve(request.Name, request.NameBase64, "Name");
            string? path = RequestKeys.Resolve(request.Path, request.PathBase64, "Path");
            if (name != null && path != null) throw new ArgumentException("Give Name or Path, not both.");
            if (name != null) return RequireName(name, "Name");
            if (path == null || TrimSlashes(path).Length == 0) throw new ArgumentException("Name or Path is required.");
            if (path.StartsWith('/')) throw new InvalidKeyException(path, InvalidKeyReasonEnum.LeadingSlash, null);
            return TrimSlashes(path);
        }

        private static string RequireName(string? name, string field)
        {
            if (String.IsNullOrEmpty(name)) throw new ArgumentException(field + " is required and cannot be empty.");
            if (name.IndexOf('/') >= 0) throw new ArgumentException(field + " is one path part and cannot hold '/'; use a Path for several parts.");
            return name;
        }

        private static FsEntryKindEnum KindOf(FileKindEnum kind)
        {
            switch (kind)
            {
                case FileKindEnum.File: return FsEntryKindEnum.File;
                case FileKindEnum.Directory: return FsEntryKindEnum.Directory;
                case FileKindEnum.Symlink: return FsEntryKindEnum.Symlink;
                case FileKindEnum.Fifo: return FsEntryKindEnum.Fifo;
                case FileKindEnum.CharacterDevice: return FsEntryKindEnum.CharacterDevice;
                case FileKindEnum.BlockDevice: return FsEntryKindEnum.BlockDevice;
                case FileKindEnum.Socket: return FsEntryKindEnum.Socket;
                default: throw new ArgumentException("Kind must be File, Directory, Symlink, Fifo, CharacterDevice, BlockDevice, or Socket; a structured value is created over RESP or the value routes.");
            }
        }

        private static FileKindEnum KindOf(FsEntryKindEnum kind)
        {
            switch (kind)
            {
                case FsEntryKindEnum.Directory: return FileKindEnum.Directory;
                case FsEntryKindEnum.Symlink: return FileKindEnum.Symlink;
                case FsEntryKindEnum.Structured: return FileKindEnum.StructuredValue;
                case FsEntryKindEnum.Fifo: return FileKindEnum.Fifo;
                case FsEntryKindEnum.CharacterDevice: return FileKindEnum.CharacterDevice;
                case FsEntryKindEnum.BlockDevice: return FileKindEnum.BlockDevice;
                case FsEntryKindEnum.Socket: return FileKindEnum.Socket;
                default: return FileKindEnum.File;
            }
        }

        // Refuse a key that could never name anything before it is looked up or written: a bad form or an over-long part
        // is 400 InvalidKey, and a key over Storage.MaxKeyBytes is 413 TooLarge, as an object write refuses it.
        private void ValidateKey(string key, bool hasContent)
        {
            KeyRules.Validate(key, hasContent);
            int max = _Settings.Storage.MaxKeyBytes;
            if (RedisKeyCodec.GetByteCount(key) > max)
                throw new ObjectTooLargeException("Object key exceeds the maximum of " + max.ToString(CultureInfo.InvariantCulture) + " bytes.") { Limit = SizeLimitEnum.Key, Maximum = max };
        }

        private static void ValidateMode(string? mode)
        {
            if (mode == null) return;
            if (!_ModePattern.IsMatch(mode))
                throw new ArgumentException("Mode must be three or four octal digits in a string, such as \"0644\"; got " + mode + ".");
        }

        private static void ValidateId(long? id, string field)
        {
            if (id.HasValue && (id.Value < 0 || id.Value > FilesSettings.MaxPosixId))
                throw new ArgumentException(field + " must be 0 to " + FilesSettings.MaxPosixId.ToString(CultureInfo.InvariantCulture) + ".");
        }

        private static void RequireMatch(string? ifMatch, FileObject current)
        {
            if (String.IsNullOrEmpty(ifMatch) || ifMatch.Trim() == "*") return;
            string expected = (current.ETag ?? String.Empty).Trim().Trim('"');
            foreach (string candidate in ifMatch.Split(','))
            {
                string value = candidate.Trim();
                if (value.StartsWith("W/", StringComparison.Ordinal)) value = value.Substring(2);
                if (String.Equals(value.Trim('"'), expected, StringComparison.Ordinal)) return;
            }
            throw new PepperXException(ApiErrorEnum.PreconditionFailed, 412, "The object's ETag is now " + (current.ETag ?? "none") + ", not " + ifMatch + ". Read it again and retry.");
        }

        private static void RequireFile(FsEntry entry, Container container)
        {
            if (entry.Kind == FsEntryKindEnum.Directory) throw IsADirectory(container, entry.Path);
            if (entry.Kind != FsEntryKindEnum.File) throw NotAFile(container, entry);
        }

        private static string Join(string folder, string name)
        {
            return folder.Length == 0 ? name : folder + "/" + name;
        }

        private static string ParentOf(string path)
        {
            int slash = path.LastIndexOf('/');
            return slash < 0 ? String.Empty : path.Substring(0, slash);
        }

        private static string NameOf(string path)
        {
            int slash = path.LastIndexOf('/');
            return slash < 0 ? path : path.Substring(slash + 1);
        }

        private static string TrimSlashes(string path)
        {
            return path.Trim('/');
        }

        private static string[] Split(string path)
        {
            return path.Length == 0 ? Array.Empty<string>() : path.Split('/');
        }

        private static string Display(string path)
        {
            return RedisKeyCodec.Display(path);
        }

        // The cookie a folder listing resumes after: the entry ID where entries have one (Durable), else the name (Memory).
        private static string CursorOf(FsEntry entry)
        {
            return entry.EntryId > 0 ? entry.EntryId.ToString(CultureInfo.InvariantCulture) : entry.Name;
        }

        private static string EncodeCursor(string cursor)
        {
            return Convert.ToBase64String(RedisKeyCodec.Encode(cursor)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        private static string? DecodeCursor(string? token)
        {
            if (String.IsNullOrEmpty(token)) return null;
            try
            {
                string base64 = token.Replace('-', '+').Replace('_', '/');
                base64 = base64.PadRight(base64.Length + ((4 - (base64.Length % 4)) % 4), '=');
                return RedisKeyCodec.Decode(Convert.FromBase64String(base64));
            }
            catch (FormatException)
            {
                throw new ArgumentException("The continuation token is not one this listing returned.");
            }
        }

        private static Dictionary<string, object> Context(string key, object value)
        {
            return new Dictionary<string, object> { { key, value } };
        }

        private static FileSystemException Stale(Container container, long objectId)
        {
            return new FileSystemException(ApiErrorEnum.StaleObject, 404, "Object " + objectId.ToString(CultureInfo.InvariantCulture) + " no longer exists in container '" + container.Name + "'. Resolve the path again.",
                Context("ObjectId", objectId));
        }

        private static FileSystemException MissingName(Container container, string resolved, string missing)
        {
            string path = Join(resolved, missing);
            string message = "'" + Display(path) + "' was not found in container '" + container.Name + "'. "
                + (resolved.Length == 0 ? "The root folder" : "'" + Display(resolved) + "'") + " exists; it has no entry '" + Display(missing) + "'.";
            return new FileSystemException(ApiErrorEnum.NotFound, 404, message, new Dictionary<string, object> { { "ResolvedPath", resolved }, { "MissingName", missing } });
        }

        private static FileSystemException NotADirectory(Container container, string path, string? resolved)
        {
            Dictionary<string, object> context = new Dictionary<string, object> { { "Path", path } };
            if (resolved != null) context["ResolvedPath"] = resolved;
            string shown = path.Length == 0 ? "the root folder of '" + container.Name + "'" : "'" + Display(path) + "'";
            return new FileSystemException(ApiErrorEnum.NotADirectory, 409, shown + " is a file, so nothing can be inside it.", context);
        }

        private static FileSystemException IsADirectory(Container container, string path)
        {
            return new FileSystemException(ApiErrorEnum.IsADirectory, 409,
                "'" + Display(path) + "' is a folder. Read and write files; list a folder with GET .../fs/objects/{id}/entries.", Context("Path", path));
        }

        private static FileSystemException NotAFile(Container container, FsEntry entry)
        {
            string what = entry.Kind == FsEntryKindEnum.Symlink ? "is a link; resolve it with followSymlinks=true first"
                : SpecialFiles.IsSpecial(entry.Kind) ? "is a FIFO, device, or socket, which holds no data"
                : "is a structured value, read-only as a file. Change it over RESP or the value routes";
            return new FileSystemException(ApiErrorEnum.NotAFile, 409, "'" + Display(entry.Path) + "' " + what + ".", Context("Path", entry.Path));
        }

        private static FileSystemException AlreadyExists(Container container, FsEntry existing)
        {
            string folder = ParentOf(existing.Path);
            string message = "'" + Display(NameOf(existing.Path)) + "' already exists in " + (folder.Length == 0 ? "the root folder" : "'" + Display(folder) + "'")
                + (existing.ObjectId > 0 ? " (object " + existing.ObjectId.ToString(CultureInfo.InvariantCulture) + ")" : String.Empty)
                + ". Choose another name, or pass Replace: true to rename over it.";
            Dictionary<string, object> context = new Dictionary<string, object> { { "Path", existing.Path } };
            if (existing.ObjectId > 0) context["ObjectId"] = existing.ObjectId;
            return new FileSystemException(ApiErrorEnum.AlreadyExists, 409, message, context);
        }

        #endregion
    }
}
