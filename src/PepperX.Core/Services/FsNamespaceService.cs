namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Memory;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.KeySpace;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Exceptions;
    using PepperX.Core.FileState;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// Namespace operations by path (archive/FILE_PROTOCOLS_PLAN.md FP3.5 to FP3.8) in both modes: create a file, folder, or symbolic link,
    /// hard link, remove, and remove an empty folder. A created object is an ordinary object (a folder is the zero-byte key
    /// <c>path/</c>, a link a string holding its target with content type <c>inode/symlink</c>), so every object protocol sees
    /// it. Paths are keys without a trailing '/'. This type is thread-safe.
    /// </summary>
    public sealed class FsNamespaceService
    {
        #region Private-Members

        private const string _Header = "[FsNamespaceService] ";
        private const int _OctalBase = 8;
        private const int _ModeDigits = 4;
        private const int _DefaultPage = 1000;
        private const int _MaxPage = 1000;
        private readonly IMetadataDatabaseDriver _Db;
        private readonly ObjectWriteService _Writes;
        private readonly ObjectDeleteService _Deletes;
        private readonly PepperXSettings _Settings;

        #endregion

        #region Public-Members

        /// <summary>
        /// The data type engine, which renames key by key where the namespace cannot rename in place (Memory mode). Null where
        /// renames are in place.
        /// </summary>
        public IDataTypeEngine? KeyEngine { get; set; } = null;

        /// <summary>
        /// Where a rename publishes <see cref="ObjectEventTypeEnum.Renamed"/> (and a replaced target <see cref="ObjectEventTypeEnum.Deleted"/>),
        /// or null.
        /// </summary>
        public PepperX.Core.Events.ObjectEventBus? Events { get; set; } = null;

        /// <summary>
        /// This controller's job host (F27), whose <c>Rename</c> workers are woken when a folder rename leaves stored keys to
        /// rewrite (F25); null when no jobs run here (a worker on another controller, or the next poll, takes the job).
        /// </summary>
        public PepperX.Core.Jobs.JobHostService? Jobs { get; set; } = null;

        /// <summary>
        /// Removes the rows a rename with replace took the target's name from (Durable mode): waits for reads in flight and frees
        /// the payload, as a delete does. Null leaves them to the janitor.
        /// </summary>
        public ObjectDeleteService? Reclaimer { get; set; } = null;

        /// <summary>
        /// Where a folder that could not get its key is noted, or null.
        /// </summary>
        public LoggingModule? Logging { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="db">Metadata driver; must offer <see cref="IMetadataDatabaseDriver.Namespace"/>.</param>
        /// <param name="writes">Write service.</param>
        /// <param name="deletes">Delete service.</param>
        /// <param name="settings">Settings.</param>
        public FsNamespaceService(IMetadataDatabaseDriver db, ObjectWriteService writes, ObjectDeleteService deletes, PepperXSettings settings)
        {
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Writes = writes ?? throw new ArgumentNullException(nameof(writes));
            _Deletes = deletes ?? throw new ArgumentNullException(nameof(deletes));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The live name at a path, or null.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="path">Path; empty for the root.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The entry, or null.</returns>
        public async Task<FsEntry?> LookupAsync(string containerName, string path, CancellationToken token = default)
        {
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            return await Names.LookupAsync(container.Id, Trim(path), token).ConfigureAwait(false);
        }

        /// <summary>
        /// Create a file, folder, or symbolic link (FP3.5).
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="path">Path of the new name.</param>
        /// <param name="request">What to create.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The new entry, or the existing one when the request is not exclusive and the kind matches.</returns>
        /// <exception cref="InvalidKeyException">The path cannot be a key.</exception>
        /// <exception cref="PepperXException">NotFound or NotADirectory for the folder, AlreadyExists for the name.</exception>
        public async Task<FsEntry> CreateAsync(string containerName, string path, FsCreateRequest request, CancellationToken token = default)
        {
            using ChangeOrigin origin = ChangeOrigin.Begin(null, true);
            using Activity? span = PepperXTelemetry.StartActivity("namespace.create");
            if (request == null) throw new ArgumentNullException(nameof(request));
            bool special = SpecialFiles.IsSpecial(request.Kind);
            if (request.Kind != FsEntryKindEnum.File && request.Kind != FsEntryKindEnum.Directory && request.Kind != FsEntryKindEnum.Symlink && !special)
                throw new ArgumentException("Kind must be File, Directory, Symlink, Fifo, CharacterDevice, BlockDevice, or Socket.");
            ValidateRequest(request.Kind, request.SymlinkTarget, request.DeviceMajor, request.DeviceMinor);
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            path = Trim(path);
            KeyRules.Validate(path, request.Kind != FsEntryKindEnum.Directory);
            await RequireFolderAsync(container.Id, ParentOf(path), token).ConfigureAwait(false);

            FsEntry? existing = await Names.LookupAsync(container.Id, path, token).ConfigureAwait(false);
            if (existing != null)
            {
                if (request.Exclusive || existing.Kind != request.Kind) throw AlreadyExists(path);
                return existing;
            }

            string key = request.Kind == FsEntryKindEnum.Directory ? path + "/" : path;
            byte[] content = request.Kind == FsEntryKindEnum.Symlink ? Encoding.UTF8.GetBytes(request.SymlinkTarget!) : Array.Empty<byte>();
            PepperX.Core.Models.FileAttributes attributes = new PepperX.Core.Models.FileAttributes { Mode = request.Mode, Uid = request.Uid, Gid = request.Gid };
            if (attributes.Mode == null && request.Kind == FsEntryKindEnum.Directory)
                attributes.Mode = Octal(container.DefaultDirectoryMode ?? _Settings.Files.DefaultDirectoryMode);
            string? contentType = request.Kind == FsEntryKindEnum.Symlink ? MemoryNamespaceMethods.SymlinkContentType : null;
            if (special) contentType = SpecialFiles.ContentTypeOf(request.Kind, request.DeviceMajor ?? 0, request.DeviceMinor ?? 0);
            using (MemoryStream stream = new MemoryStream(content))
            {
                await _Writes.WriteAsync(containerName, key, stream, contentType, null, null, null, true, token, fileAttributes: attributes).ConfigureAwait(false);
            }
            if (request.Kind == FsEntryKindEnum.Symlink) await Names.MarkSymlinkAsync(container.Id, path, request.SymlinkTarget!, token).ConfigureAwait(false);
            await TouchFolderAsync(container, ParentOf(path), token).ConfigureAwait(false);
            return await Names.LookupAsync(container.Id, path, token).ConfigureAwait(false)
                ?? throw new PepperXException(ApiErrorEnum.NotFound, 404, "'" + RedisKeyCodec.Display(path) + "' was removed while it was created.");
        }

        /// <summary>
        /// Give a file one more name (FP3.5; Memory mode FP3.12).
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="sourcePath">Path of the file.</param>
        /// <param name="targetPath">New name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The new entry.</returns>
        public async Task<FsEntry> LinkAsync(string containerName, string sourcePath, string targetPath, CancellationToken token = default)
        {
            using ChangeOrigin origin = ChangeOrigin.Begin(null, true);
            using Activity? span = PepperXTelemetry.StartActivity("namespace.link");
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            sourcePath = Trim(sourcePath);
            targetPath = Trim(targetPath);
            KeyRules.Validate(targetPath, true);
            await RequireFolderAsync(container.Id, ParentOf(targetPath), token).ConfigureAwait(false);
            FsEntry source = await Names.LookupAsync(container.Id, sourcePath, token).ConfigureAwait(false) ?? throw NotFound(sourcePath);
            if (source.Kind == FsEntryKindEnum.Directory) throw IsADirectory(sourcePath);
            if (source.Kind != FsEntryKindEnum.File && !SpecialFiles.IsSpecial(source.Kind))
                throw new PepperXException(ApiErrorEnum.NotAFile, 409, "'" + RedisKeyCodec.Display(sourcePath) + "' is not a file, so it cannot have another name.");
            if (await Names.LookupAsync(container.Id, targetPath, token).ConfigureAwait(false) != null) throw AlreadyExists(targetPath);
            // The link's own transaction counts the names, so links made at the same moment cannot pass the limit together.
            long limit = _Settings.Files.MaxLinkCount;
            try
            {
                await using CachingChange? changing = await _Db.ChangingAsync(container.Id, targetPath, token).ConfigureAwait(false);
                await Names.LinkAsync(container.Id, sourcePath, targetPath, limit, token).ConfigureAwait(false);
            }
            catch (PepperXException ex) when (ex.ErrorType == ApiErrorEnum.TooManyLinks)
            {
                throw new FileSystemException(ApiErrorEnum.TooManyLinks, 409, "'" + RedisKeyCodec.Display(sourcePath) + "' already has " + limit.ToString(CultureInfo.InvariantCulture) + " names, the most a file can have (Files.MaxLinkCount). Remove one first.",
                    new Dictionary<string, object> { { "MaxLinkCount", limit } });
            }
            // FP4.4: the new key is announced as a write of the object it names.
            _Writes.AnnounceName(ObjectEventTypeEnum.Written, container, targetPath, await _Db.Extents.ReadActiveAsync(container.Id, targetPath, token).ConfigureAwait(false));
            await TouchFolderAsync(container, ParentOf(targetPath), token).ConfigureAwait(false);
            return await Names.LookupAsync(container.Id, targetPath, token).ConfigureAwait(false) ?? throw NotFound(targetPath);
        }

        /// <summary>
        /// Remove a file, symbolic link, or structured value (FP3.5). A name of an object with other names goes alone; the last
        /// name deletes the object, as a delete of its key does (a versioned container keeps its versions). In an unversioned
        /// container, an object a file client holds open (<see cref="FsHandleService"/>, any controller) loses its name at once
        /// and keeps its content, readable and writable by object ID, until its last handle closes (F26, FP3.11).
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="path">Path.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task RemoveAsync(string containerName, string path, CancellationToken token = default)
        {
            using ChangeOrigin origin = ChangeOrigin.Begin(null, true);
            using Activity? span = PepperXTelemetry.StartActivity("namespace.remove");
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            path = Trim(path);
            FsEntry entry = await Names.LookupAsync(container.Id, path, token).ConfigureAwait(false) ?? throw NotFound(path);
            if (entry.Kind == FsEntryKindEnum.Directory) throw IsADirectory(path);
            if (!await RemoveNameAsync(container, entry, token).ConfigureAwait(false)) throw NotFound(path);
            await LeaveFolderAsync(container, ParentOf(path), token).ConfigureAwait(false);
        }

        /// <summary>
        /// Remove a name that a listing or a lookup just returned, anything but a folder, as <see cref="RemoveAsync"/> does, but
        /// leave its folder's times to the caller, who removes many and then calls <see cref="LeaveFoldersAsync"/> once (FP28).
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when the name was gone already.</returns>
        internal async Task<bool> RemoveListedAsync(Container container, FsEntry entry, CancellationToken token)
        {
            using ChangeOrigin origin = ChangeOrigin.Begin(null, true);
            return await RemoveNameAsync(container, entry, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Names left these folders: move their times, and give one that is implicit and empty its key.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="folders">Folder paths, each once.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task LeaveFoldersAsync(Container container, IReadOnlyCollection<string> folders, CancellationToken token)
        {
            using ChangeOrigin origin = ChangeOrigin.Begin(null, true);
            await Names.TouchFoldersAsync(container.Id, folders, false, DateTime.UtcNow, token).ConfigureAwait(false);
            foreach (string folder in folders) await KeepFolderAsync(container, folder, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Remove an empty folder (FP3.5).
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="path">Folder path.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task RemoveDirectoryAsync(string containerName, string path, CancellationToken token = default)
        {
            using ChangeOrigin origin = ChangeOrigin.Begin(null, true);
            using Activity? span = PepperXTelemetry.StartActivity("namespace.remove_directory");
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            path = Trim(path);
            if (path.Length == 0) throw new ArgumentException("The root folder cannot be removed.");
            FsEntry entry = await Names.LookupAsync(container.Id, path, token).ConfigureAwait(false) ?? throw NotFound(path);
            if (entry.Kind != FsEntryKindEnum.Directory) throw NotADirectory(path);
            if (await Names.HasChildrenAsync(container.Id, path, token).ConfigureAwait(false))
                throw NotEmpty(path, (await Names.CountNamesAsync(container.Id, path, null, null, token).ConfigureAwait(false)).Total);
            // An explicit folder is its zero-byte key. An implicit one emptied a moment ago gets that key here if it has none yet, so there
            // is one thing to delete.
            if (!await _Deletes.DeleteAsync(containerName, path + "/", token).ConfigureAwait(false) && await KeepFolderAsync(container, path, token).ConfigureAwait(false))
                await _Deletes.DeleteAsync(containerName, path + "/", token).ConfigureAwait(false);
            await LeaveFolderAsync(container, ParentOf(path), token).ConfigureAwait(false);
        }

        /// <summary>
        /// Move a name to a new path (FP3.6): a file, link, structured value, or a folder with everything under it. The target's
        /// folder must exist. An existing target fails with AlreadyExists unless <paramref name="replace"/> is set; then a file
        /// replaces a file and a folder replaces an empty folder, in one step: Durable mode removes the target and moves the name in
        /// one transaction, Memory mode under the container's gate (FP3.12), so no reader sees neither name. A replaced file that a
        /// file client holds open is unlinked, not freed, as <see cref="RemoveAsync"/> leaves it (F26).
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="sourcePath">Path of the name.</param>
        /// <param name="targetPath">New path.</param>
        /// <param name="replace">Replace an existing target.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The moved entry at its new path.</returns>
        public async Task<FsEntry> RenameAsync(string containerName, string sourcePath, string targetPath, bool replace = false, CancellationToken token = default)
        {
            using ChangeOrigin origin = ChangeOrigin.Begin(null, true);
            using Activity? span = PepperXTelemetry.StartActivity("namespace.rename");
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            sourcePath = Trim(sourcePath);
            targetPath = Trim(targetPath);
            if (sourcePath.Length == 0 || targetPath.Length == 0) throw new ArgumentException("The root folder cannot be renamed, and nothing can be renamed to it.");
            KeyRules.Validate(targetPath, false);
            FsEntry source = await Names.LookupAsync(container.Id, sourcePath, token).ConfigureAwait(false) ?? throw NotFound(sourcePath);
            if (String.Equals(sourcePath, targetPath, StringComparison.Ordinal)) return source;
            if (source.Kind == FsEntryKindEnum.Directory && targetPath.StartsWith(sourcePath + "/", StringComparison.Ordinal))
                throw RenameCycle(sourcePath, targetPath);
            await RequireFolderAsync(container.Id, ParentOf(targetPath), token).ConfigureAwait(false);

            await using CachingChange? changing = await RenamingAsync(container, source, sourcePath, targetPath, token).ConfigureAwait(false);
            // Memory mode (FP3.12): one step under the container's gate, replace included; key by key only for a time series.
            MemoryNamespaceMethods? memory = Names as MemoryNamespaceMethods;
            if (memory != null)
            {
                FsEntry? replaced = replace ? await Names.LookupAsync(container.Id, targetPath, token).ConfigureAwait(false) : null;
                if (await memory.RenameAsync(container.Id, sourcePath, targetPath, replace, token).ConfigureAwait(false))
                {
                    if (replaced != null && replaced.ObjectId != source.ObjectId)
                        Events?.Publish(ObjectEventTypeEnum.Deleted, container.Id, container.Name, replaced.Kind == FsEntryKindEnum.Directory ? targetPath + "/" : targetPath, null, null, null, replaced.ObjectId);
                    return await RenamedAsync(container, source, sourcePath, targetPath, token).ConfigureAwait(false);
                }
            }

            FsEntry? target = await Names.LookupAsync(container.Id, targetPath, token).ConfigureAwait(false);
            if (target != null)
            {
                if (!replace) throw AlreadyExists(targetPath);
                // Two names of one object: POSIX leaves both.
                if (target.ObjectId != 0 && target.ObjectId == source.ObjectId && target.Kind == source.Kind) return source;
                if (Names.RenamesInPlace)
                {
                    // FP3.12: the target goes and the source takes its name in one transaction.
                    if (source.Kind == FsEntryKindEnum.Directory && target.Kind != FsEntryKindEnum.Directory) throw CannotReplace(targetPath, false);
                    if (source.Kind != FsEntryKindEnum.Directory && target.Kind == FsEntryKindEnum.Directory) throw CannotReplace(targetPath, true);
                    bool targetIsDirectory = target.Kind == FsEntryKindEnum.Directory;
                    ExtentCurrentDeleteResult removed;
                    try
                    {
                        removed = await Names.RenameReplacingAsync(container.Id, sourcePath, targetPath, targetIsDirectory, token).ConfigureAwait(false);
                    }
                    catch (PepperXException ex) when (ex.ErrorType == ApiErrorEnum.NotEmpty)
                    {
                        throw NotEmpty(targetPath, (await Names.CountNamesAsync(container.Id, targetPath, null, null, token).ConfigureAwait(false)).Total);
                    }
                    if (removed.Deferred) FileDataTelemetry.RecordDeferred();
                    if (Reclaimer != null)
                        foreach (Extent tomb in removed.Reclaimed) await Reclaimer.ReclaimAsync(tomb, token).ConfigureAwait(false);
                    if (removed.Found || removed.Marker != null)
                        Events?.Publish(ObjectEventTypeEnum.Deleted, container.Id, container.Name, targetIsDirectory ? targetPath + "/" : targetPath, null, null, null, target.ObjectId);
                    return await RenamedAsync(container, source, sourcePath, targetPath, token).ConfigureAwait(false);
                }
                if (source.Kind == FsEntryKindEnum.Directory)
                {
                    if (target.Kind != FsEntryKindEnum.Directory) throw CannotReplace(targetPath, false);
                    await RemoveDirectoryAsync(containerName, targetPath, token).ConfigureAwait(false);
                }
                else
                {
                    if (target.Kind == FsEntryKindEnum.Directory) throw CannotReplace(targetPath, true);
                    await RemoveAsync(containerName, targetPath, token).ConfigureAwait(false);
                }
            }

            if (Names.RenamesInPlace)
            {
                await Names.RenameAsync(container.Id, sourcePath, targetPath, token).ConfigureAwait(false);
            }
            else
            {
                await RenameByKeyAsync(container, source, sourcePath, targetPath, token).ConfigureAwait(false);
            }
            return await RenamedAsync(container, source, sourcePath, targetPath, token).ConfigureAwait(false);
        }

        // FP13: clients may cache what is renamed, what it replaces, both folders' listings, and, by path, everything in a renamed folder.
        private async ValueTask<CachingChange?> RenamingAsync(Container container, FsEntry source, string sourcePath, string targetPath, CancellationToken token)
        {
            CachingGrantService? caching = _Db.CachingGrants;
            if (caching == null) return null;
            bool folder = source.Kind == FsEntryKindEnum.Directory;
            string[] keys = folder ? new string[] { sourcePath + "/", targetPath + "/" } : new string[] { sourcePath, targetPath };
            return await caching.BeginAsync(container.Id, keys, folder ? new string[] { sourcePath, targetPath } : null, false, token).ConfigureAwait(false);
        }

        // After a rename commits: wakes this controller's rename workers for a folder's job and publishes Renamed.
        private async Task<FsEntry> RenamedAsync(Container container, FsEntry source, string sourcePath, string targetPath, CancellationToken token)
        {
            await LeaveFolderAsync(container, ParentOf(sourcePath), token).ConfigureAwait(false);
            if (!String.Equals(ParentOf(sourcePath), ParentOf(targetPath), StringComparison.Ordinal))
                await TouchFolderAsync(container, ParentOf(targetPath), token).ConfigureAwait(false);
            bool folder = source.Kind == FsEntryKindEnum.Directory;
            if (folder) Jobs?.Wake(PepperX.Core.Jobs.JobKinds.Rename);
            if (Events != null && Events.Active)
            {
                Events.Publish(new PepperX.Core.Events.ObjectEvent
                {
                    EventType = ObjectEventTypeEnum.Renamed,
                    ContainerId = container.Id,
                    ContainerName = container.Name,
                    ObjectId = source.ObjectId > 0 ? source.ObjectId : null,
                    Key = folder ? targetPath + "/" : targetPath,
                    PreviousKey = folder ? sourcePath + "/" : sourcePath
                });
            }
            return await Names.LookupAsync(container.Id, targetPath, token).ConfigureAwait(false) ?? throw NotFound(targetPath);
        }

        /// <summary>
        /// Change the attributes of a name's object (FP3.8, setattr): mode, owner, group, times, Windows attributes. A folder's
        /// attributes live on its own key (<c>path/</c>), which an implicit folder gets first (it becomes explicit).
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="path">Path.</param>
        /// <param name="update">Attributes to change; a property left out keeps its value.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The updated object version.</returns>
        public async Task<Extent> SetAttributesAsync(string containerName, string path, PepperX.Core.Models.FileAttributes update, CancellationToken token = default)
        {
            using ChangeOrigin origin = ChangeOrigin.Begin(null, true);
            using Activity? span = PepperXTelemetry.StartActivity("namespace.set_attributes");
            if (update == null) throw new ArgumentNullException(nameof(update));
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            path = Trim(path);
            FsEntry entry = await Names.LookupAsync(container.Id, path, token).ConfigureAwait(false) ?? throw NotFound(path);
            if (entry.Kind != FsEntryKindEnum.Directory) return await _Writes.SetAttributesAsync(containerName, path, update, false, token).ConfigureAwait(false);
            if (path.Length == 0) throw new ArgumentException("The root folder has no version row; change its attributes with SetRootAttributesAsync.");
            string key = path + "/";
            try
            {
                return await _Writes.SetAttributesAsync(containerName, key, update, false, token).ConfigureAwait(false);
            }
            catch (ObjectNotFoundException)
            {
                // An implicit folder: its key is written (zero bytes, the default folder mode) and then changed. It stays the same object.
                await WriteFolderKeyAsync(container, path, null, token).ConfigureAwait(false);
                return await _Writes.SetAttributesAsync(containerName, key, update, false, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Change the attributes of the container's root folder (archive/FILE_PROTOCOLS_PLAN.md FP3.12): mode, owner, group, access and
        /// modification times, Windows attributes. The root has no version row; its attributes are kept apart, and the ones
        /// nobody changed stay the container's defaults.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="update">Attributes to change; a property left out keeps its value.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The root's attributes afterwards.</returns>
        /// <exception cref="ArgumentException">A read-only property is set, or a value is out of range.</exception>
        public async Task<FsRootAttributes> SetRootAttributesAsync(string containerName, PepperX.Core.Models.FileAttributes update, CancellationToken token = default)
        {
            if (update == null) throw new ArgumentNullException(nameof(update));
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            // The same checks as any object's attributes: read-only properties and values out of range are refused.
            update.ApplyTo(PosixAttributes.Defaults);
            FsRootAttributes change = new FsRootAttributes
            {
                Mode = update.Mode != null ? PepperX.Core.Models.FileAttributes.ParseMode(update.Mode) : null,
                Uid = update.Uid,
                Gid = update.Gid,
                DosAttributes = update.DosAttributes != null ? PepperX.Core.Models.FileAttributes.ParseDos(update.DosAttributes) : null,
                AccessedUtc = update.AccessedUtc,
                ModifiedUtc = update.ModifiedUtc
            };
            return await Names.UpdateRootAttributesAsync(container.Id, change, DateTime.UtcNow, token).ConfigureAwait(false);
        }

        /// <summary>
        /// One page of a folder's names (FP3.7), resumable with the continuation token while the folder changes.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="path">Folder path; empty for the root.</param>
        /// <param name="continuationToken">Token from the previous page, or null.</param>
        /// <param name="maxResults">Most names, 1 to 1000.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The page.</returns>
        public async Task<EnumerationResult<FsEntry>> ReadDirectoryAsync(string containerName, string path, string? continuationToken = null, int maxResults = _DefaultPage, CancellationToken token = default)
        {
            using Activity? span = PepperXTelemetry.StartActivity("namespace.read_directory");
            if (maxResults < 1 || maxResults > _MaxPage) throw new ArgumentOutOfRangeException(nameof(maxResults), "MaxResults must be from 1 to " + _MaxPage + ".");
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            path = Trim(path);
            await RequireFolderAsync(container.Id, path, token).ConfigureAwait(false);
            return await Names.ReadDirectoryAsync(container.Id, path, continuationToken, maxResults, token).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        // Memory mode: each key moves through the data type engine (RENAME), the folder's own key with the rest.
        private async Task RenameByKeyAsync(Container container, FsEntry source, string sourcePath, string targetPath, CancellationToken token)
        {
            IDataTypeEngine engine = KeyEngine ?? throw new NotSupportedInModeException(ServerModeEnum.Memory, "This node cannot rename: it has no data type engine.");
            DataTypeContainer target = new DataTypeContainer(container.Id, container.Name, container.RespDatabaseIndex);
            DataTypeContext context = new DataTypeContext(target) { Source = CommandSourceEnum.Rest };
            if (source.Kind != FsEntryKindEnum.Directory)
            {
                await engine.KeyRenameAsync(context, new KeyRenameRequest { Source = sourcePath, Destination = targetPath, OnlyIfDestinationMissing = true }, token).ConfigureAwait(false);
                return;
            }
            string prefix = sourcePath + "/";
            List<string> keys = await Names.KeysUnderAsync(container.Id, prefix, null, Int32.MaxValue, token).ConfigureAwait(false);
            foreach (string key in keys)
            {
                string moved = targetPath + key.Substring(sourcePath.Length);
                await engine.KeyRenameAsync(context, new KeyRenameRequest { Source = key, Destination = moved, OnlyIfDestinationMissing = true }, token).ConfigureAwait(false);
            }
            (Names as MemoryNamespaceMethods)?.MoveFolders(container.Id, sourcePath, targetPath);
        }

        private async Task<bool> RemoveNameAsync(Container container, FsEntry entry, CancellationToken token)
        {
            bool unlinked;
            await using (CachingChange? changing = await _Db.ChangingAsync(container.Id, entry.Path, token).ConfigureAwait(false))
            {
                unlinked = await Names.UnlinkNameAsync(container.Id, entry.Path, token).ConfigureAwait(false);
            }
            if (!unlinked)
                return await _Deletes.DeleteAsync(container.Name, entry.Path, token).ConfigureAwait(false);
            // FP4.4: one name of an object with others went; the key is gone for every protocol, so it is announced.
            Extent? row = entry.ObjectId > 0 ? await _Db.Extents.ReadCurrentByObjectIdAsync(entry.ObjectId, token).ConfigureAwait(false) : null;
            _Writes.AnnounceName(ObjectEventTypeEnum.Deleted, container, entry.Path, row);
            return true;
        }

        // POSIX: creating, linking, removing, or renaming a name changes its folder's mtime and ctime, which NFS and SMB clients
        // use to revalidate cached listings. An implicit folder is not made explicit here (it would outlive its last name); its
        // time is kept apart, as the root's attributes are (FP3.12, FP12.2).
        private async Task TouchFolderAsync(Container container, string folder, CancellationToken token)
        {
            await Names.TouchFoldersAsync(container.Id, new string[] { folder }, false, DateTime.UtcNow, token).ConfigureAwait(false);
        }

        // A name left a folder: the folder's times move, and an implicit folder with no name left gets its key (OQ10).
        private async Task LeaveFolderAsync(Container container, string folder, CancellationToken token)
        {
            await TouchFolderAsync(container, folder, token).ConfigureAwait(false);
            await KeepFolderAsync(container, folder, token).ConfigureAwait(false);
        }

        // Design rule OQ10: when a file protocol removes the last name of an implicit folder, the folder becomes explicit instead of
        // vanishing, the same object, so no file client sees its folder disappear from under it. The removal that emptied it is done, so
        // a failure here is not the caller's: the folder stays as it is, with no key, and the next file operation in it tries again.
        private async Task<bool> KeepFolderAsync(Container container, string folder, CancellationToken token)
        {
            if (folder.Length == 0 || !await Names.IsEmptyImplicitFolderAsync(container.Id, folder, token).ConfigureAwait(false)) return false;
            try
            {
                await WriteFolderKeyAsync(container, folder, ObjectWriteCondition.Absent(), token).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException && ex is not OutOfMemoryException)
            {
                Logging?.Warn(_Header + "a folder of container " + container.Id + " that lost its last name got no key of its own: " + ex.Message);
                return false;
            }
        }

        // A folder's own key: zero bytes, with the default folder mode.
        private async Task WriteFolderKeyAsync(Container container, string path, ObjectWriteCondition? condition, CancellationToken token)
        {
            PepperX.Core.Models.FileAttributes initial = new PepperX.Core.Models.FileAttributes { Mode = Octal(container.DefaultDirectoryMode ?? _Settings.Files.DefaultDirectoryMode) };
            using (ChangeOrigin.Begin(null, true, true))
            using (MemoryStream empty = new MemoryStream(Array.Empty<byte>()))
            {
                await _Writes.WriteAsync(container.Name, path + "/", empty, null, null, null, null, false, token, condition: condition, fileAttributes: initial).ConfigureAwait(false);
            }
        }

        private INamespaceMethods Names
        {
            get
            {
                return _Db.Namespace ?? throw new NotSupportedInModeException(ServerModeEnum.Durable, "This node has no namespace.");
            }
        }

        private async Task<Container> ContainerAsync(string containerName, CancellationToken token)
        {
            if (String.IsNullOrEmpty(containerName)) throw new ArgumentNullException(nameof(containerName));
            return await _Db.Containers.ReadByNameAsync(containerName, token).ConfigureAwait(false)
                ?? throw new ContainerNotFoundException(containerName);
        }

        private async Task RequireFolderAsync(string containerId, string folder, CancellationToken token)
        {
            if (folder.Length == 0) return;
            FsEntry entry = await Names.LookupAsync(containerId, folder, token).ConfigureAwait(false) ?? throw NotFound(folder);
            if (entry.Kind != FsEntryKindEnum.Directory) throw NotADirectory(folder);
        }

        private static string Trim(string path)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            return path.EndsWith('/') ? path.Substring(0, path.Length - 1) : path;
        }

        private static string ParentOf(string path)
        {
            int slash = path.LastIndexOf('/');
            return slash < 0 ? String.Empty : path.Substring(0, slash);
        }

        private static string Octal(int mode)
        {
            return Convert.ToString(mode, _OctalBase).PadLeft(_ModeDigits, '0');
        }

        internal static PepperXException NotFound(string path)
        {
            return new PepperXException(ApiErrorEnum.NotFound, 404, "'" + RedisKeyCodec.Display(path) + "' was not found.");
        }

        internal static PepperXException AlreadyExists(string path)
        {
            return new PepperXException(ApiErrorEnum.AlreadyExists, 409, "'" + RedisKeyCodec.Display(path) + "' already exists. Choose another name.");
        }

        internal static PepperXException NotADirectory(string path)
        {
            return new PepperXException(ApiErrorEnum.NotADirectory, 409, "'" + RedisKeyCodec.Display(path) + "' is a file, so nothing can be inside it.");
        }

        internal static PepperXException NotEmpty(string path, long entryCount)
        {
            return new FileSystemException(ApiErrorEnum.NotEmpty, 409, "Folder '" + RedisKeyCodec.Display(path) + "' is not empty: it has " + entryCount.ToString(CultureInfo.InvariantCulture)
                + (entryCount == 1 ? " name" : " names") + ". Remove what is in it first, or delete the folder with everything in it (POST .../fs/delete).", new Dictionary<string, object> { { "EntryCount", entryCount } });
        }

        /// <summary>
        /// Refuse a link target or device number that does not fit the kind of entry.
        /// </summary>
        /// <param name="kind">Kind.</param>
        /// <param name="symlinkTarget">Link target, or null.</param>
        /// <param name="major">Major device number, or null.</param>
        /// <param name="minor">Minor device number, or null.</param>
        internal static void ValidateRequest(FsEntryKindEnum kind, string? symlinkTarget, long? major, long? minor)
        {
            if (kind == FsEntryKindEnum.Symlink) ValidateSymlinkTarget(symlinkTarget);
            else if (symlinkTarget != null) throw new ArgumentException("SymlinkTarget is only for Kind Symlink.");
            ValidateDevice(kind, major, "DeviceMajor");
            ValidateDevice(kind, minor, "DeviceMinor");
        }

        private static void ValidateSymlinkTarget(string? target)
        {
            if (String.IsNullOrEmpty(target)) throw new ArgumentException("A symbolic link needs SymlinkTarget.");
            int bytes = Encoding.UTF8.GetByteCount(target);
            if (bytes > Constants.MaxSymlinkTargetBytes)
                throw new FileSystemException(ApiErrorEnum.TooLarge, 413, "A link's target is at most " + Constants.MaxSymlinkTargetBytes.ToString(CultureInfo.InvariantCulture) + " bytes; this one is "
                    + bytes.ToString(CultureInfo.InvariantCulture) + ".", new Dictionary<string, object> { { "MaxBytes", Constants.MaxSymlinkTargetBytes } });
        }

        private static void ValidateDevice(FsEntryKindEnum kind, long? number, string field)
        {
            if (!number.HasValue) return;
            if (!SpecialFiles.IsDevice(kind)) throw new ArgumentException(field + " is only for Kind CharacterDevice and BlockDevice.");
            if (number.Value < 0 || number.Value > SpecialFiles.MaxDeviceNumber)
                throw new ArgumentException(field + " must be 0 to " + SpecialFiles.MaxDeviceNumber.ToString(CultureInfo.InvariantCulture) + ".");
        }

        internal static PepperXException RenameCycle(string sourcePath, string targetPath)
        {
            return new PepperXException(ApiErrorEnum.RenameCycle, 409, "Cannot move '" + RedisKeyCodec.Display(sourcePath) + "' into '" + RedisKeyCodec.Display(targetPath) + "', which is inside it.");
        }

        // A rename onto an entry of the other kind.
        internal static PepperXException CannotReplace(string path, bool targetIsFolder)
        {
            return new PepperXException(targetIsFolder ? ApiErrorEnum.IsADirectory : ApiErrorEnum.NotADirectory, 409, "'" + RedisKeyCodec.Display(path) + "' is "
                + (targetIsFolder ? "a folder, and a file cannot replace it" : "not a folder, and a folder cannot replace it") + ". Choose another name.");
        }

        internal static PepperXException IsADirectory(string path)
        {
            return new PepperXException(ApiErrorEnum.IsADirectory, 409, "'" + RedisKeyCodec.Display(path) + "' is a folder, not a file.");
        }

        #endregion
    }
}
