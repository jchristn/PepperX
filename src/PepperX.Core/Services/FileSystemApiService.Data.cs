namespace PepperX.Core.Services
{
    using System;
    using System.Globalization;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;

    /// <summary>
    /// The filesystem API: bytes by range, commits, and the records the API answers with.
    /// </summary>
    public sealed partial class FileSystemApiService
    {
        #region Public-Methods

        /// <summary>
        /// The most bytes one range read or write moves.
        /// </summary>
        public static int MaxRangeBytes
        {
            get
            {
                return FilesSettings.MaxRangeIoBytes;
            }
        }

        /// <summary>
        /// Read bytes of a file (<c>GET .../fs/objects/{id}/data</c>). Holes read as zeros. On this controller the read includes
        /// writes not yet committed; elsewhere they are seen at commit.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="objectId">Object ID.</param>
        /// <param name="offset">First byte, zero or greater.</param>
        /// <param name="count">Most bytes, 0 to <see cref="MaxRangeBytes"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The bytes and whether the read reached the end.</returns>
        public async Task<FileDataRead> ReadDataAsync(string containerName, long objectId, long offset, int count, CancellationToken token = default)
        {
            if (offset < 0) throw new ArgumentException("offset must be zero or greater.");
            if (count < 0 || count > MaxRangeBytes) throw new ArgumentException("count must be 0 to " + MaxRangeBytes.ToString(CultureInfo.InvariantCulture) + " bytes.");
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            FsEntry entry = await LocateAsync(container, objectId, token).ConfigureAwait(false);
            RequireReadable(container, entry);
            FileReadResult read;
            try
            {
                read = await _Data.ReadAsync(entry.ObjectId, offset, count, token).ConfigureAwait(false);
            }
            catch (ObjectNotFoundException)
            {
                throw Stale(container, objectId);
            }
            Extent? committed = await _Db.Extents.ReadCurrentByObjectIdAsync(entry.ObjectId, token).ConfigureAwait(false);
            return new FileDataRead
            {
                ObjectId = entry.ObjectId,
                Offset = offset,
                BytesRead = read.Data.Length,
                Eof = read.Eof,
                SizeBytes = read.SizeBytes,
                ETag = committed != null ? ETagOf(committed) : null,
                ChangeCounter = committed?.Version ?? 0,
                Data = read.Data
            };
        }

        /// <summary>
        /// The size of a file as this controller sees it (with its uncommitted writes), for a <c>Range</c> read.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="objectId">Object ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Size in bytes.</returns>
        public async Task<long> SizeOfAsync(string containerName, long objectId, CancellationToken token = default)
        {
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            FsEntry entry = await LocateAsync(container, objectId, token).ConfigureAwait(false);
            RequireReadable(container, entry);
            try
            {
                return await _Data.GetSizeAsync(entry.ObjectId, token).ConfigureAwait(false);
            }
            catch (ObjectNotFoundException)
            {
                throw Stale(container, objectId);
            }
        }

        /// <summary>
        /// Write bytes at an offset of a file (<c>PUT .../fs/objects/{id}/data</c>). Past the end leaves a hole.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="objectId">Object ID.</param>
        /// <param name="offset">First byte, zero or greater.</param>
        /// <param name="data">The bytes, at most <see cref="MaxRangeBytes"/>.</param>
        /// <param name="stable">Commit before answering (true), or buffer on this controller until a commit (false).</param>
        /// <param name="ifMatch">ETag the file must have, <c>*</c>, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write's result.</returns>
        public async Task<FileWriteResult> WriteDataAsync(string containerName, long objectId, long offset, ReadOnlyMemory<byte> data, bool stable, string? ifMatch, CancellationToken token = default)
        {
            if (offset < 0) throw new ArgumentException("offset must be zero or greater.");
            if (data.Length > MaxRangeBytes)
                throw new PepperXException(ApiErrorEnum.TooLarge, 413, "A range write is at most " + MaxRangeBytes.ToString(CultureInfo.InvariantCulture) + " bytes; send larger data in several writes.");
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            FsEntry entry = await LocateAsync(container, objectId, token).ConfigureAwait(false);
            RequireFile(entry, container);
            if (!String.IsNullOrEmpty(ifMatch)) RequireMatch(ifMatch, await ObjectOfAsync(container, entry, token).ConfigureAwait(false));
            try
            {
                return await _Data.WriteAsync(entry.ObjectId, offset, data, stable ? FileWriteStabilityEnum.FileSync : FileWriteStabilityEnum.Unstable, token).ConfigureAwait(false);
            }
            catch (ObjectNotFoundException)
            {
                throw Stale(container, objectId);
            }
        }

        /// <summary>
        /// Commit this controller's buffered writes of a file as one change (<c>POST .../fs/objects/{id}/commit</c>).
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="objectId">Object ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The committed state.</returns>
        public async Task<FileCommitResponse> CommitAsync(string containerName, long objectId, CancellationToken token = default)
        {
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            FsEntry entry = await LocateAsync(container, objectId, token).ConfigureAwait(false);
            RequireFile(entry, container);
            FileCommitResult committed;
            try
            {
                committed = await _Data.CommitAsync(entry.ObjectId, token).ConfigureAwait(false);
            }
            catch (ObjectNotFoundException)
            {
                throw Stale(container, objectId);
            }
            return new FileCommitResponse
            {
                ObjectId = entry.ObjectId,
                Committed = true,
                WriteVerifier = String.IsNullOrEmpty(committed.WriteVerifier) ? _Data.WriteVerifier : committed.WriteVerifier,
                ChangeCounter = committed.ChangeCounter,
                VersionId = committed.VersionId,
                SizeBytes = committed.SizeBytes
            };
        }

        #endregion

        #region Private-Methods

        private static void RequireReadable(Container container, FsEntry entry)
        {
            RequireFile(entry, container);
        }

        private static string ETagOf(Extent extent)
        {
            if (extent.ContentForm == ContentFormEnum.Pieces || String.IsNullOrEmpty(extent.Etag)) return "\"c-" + extent.Version.ToString(CultureInfo.InvariantCulture) + "\"";
            return "\"" + extent.Etag.Trim('"') + "\"";
        }

        private async Task<string> SymlinkTargetAsync(FsEntry entry, CancellationToken token)
        {
            if (entry.SymlinkTarget != null) return entry.SymlinkTarget;
            if (entry.ObjectId <= 0) return String.Empty;
            FileReadResult read = await _Data.ReadAsync(entry.ObjectId, 0, MaxRangeBytes, token).ConfigureAwait(false);
            return Encoding.UTF8.GetString(read.Data);
        }

        // The FileObject of an entry: its version row where it has one, else (a folder with no key of its own, or the root)
        // the container's defaults.
        private async Task<FileObject> ObjectOfAsync(Container container, FsEntry entry, CancellationToken token)
        {
            FileObject result = new FileObject
            {
                ObjectId = entry.ObjectId,
                ContainerName = container.Name,
                Path = entry.Path,
                Kind = KindOf(entry.Kind)
            };
            Extent? extent = entry.ObjectId > 0 ? await _Db.Extents.ReadCurrentByObjectIdAsync(entry.ObjectId, token).ConfigureAwait(false) : null;
            if (extent != null && !String.Equals(extent.ContainerId, container.Id, StringComparison.Ordinal)) extent = null;
            if (extent == null)
            {
                result.FileAttributes = FolderDefaults(container, entry.ObjectId);
                if (entry.Path.Length == 0) ApplyRoot(result.FileAttributes, await Names.ReadRootAttributesAsync(container.Id, token).ConfigureAwait(false));
                else ApplyRoot(result.FileAttributes, await FolderTimesAsync(container, entry, token).ConfigureAwait(false));
                return result;
            }

            result.ETag = ETagOf(extent);
            result.VersionId = extent.VersionId;
            if (entry.Kind == FsEntryKindEnum.Structured)
            {
                result.SizeBytes = extent.SizeBytes;
                result.ValueType = extent.ValueType;
                return result;
            }
            result.FileAttributes = FileAttributes.From(extent) ?? FolderDefaults(container, entry.ObjectId);
            result.FileAttributes.Kind = result.Kind.ToString();
            if (entry.Kind == FsEntryKindEnum.Directory) return result;
            result.SizeBytes = extent.SizeBytes;
            if (entry.Kind == FsEntryKindEnum.Symlink) result.SymlinkTarget = await SymlinkTargetAsync(entry, token).ConfigureAwait(false);
            else result.ContentType = extent.ContentType;
            return result;
        }

        // The times of a folder with no version row (FP12.2), as attributes over the defaults, or null.
        private async Task<FsRootAttributes?> FolderTimesAsync(Container container, FsEntry entry, CancellationToken token)
        {
            DateTime? changed = await Names.ReadFolderTimeAsync(container.Id, entry.ObjectId, token).ConfigureAwait(false);
            return changed.HasValue ? new FsRootAttributes { ModifiedUtc = changed, ChangedUtc = changed } : null;
        }

        // The root folder's attributes that differ from the defaults (FP3.12) over the defaults.
        private static void ApplyRoot(FileAttributes attributes, FsRootAttributes? root)
        {
            if (root == null) return;
            if (root.Mode.HasValue) attributes.Mode = FileAttributes.FormatMode(root.Mode.Value);
            if (root.Uid.HasValue) attributes.Uid = root.Uid.Value;
            if (root.Gid.HasValue) attributes.Gid = root.Gid.Value;
            if (root.DosAttributes.HasValue) attributes.DosAttributes = FileAttributes.DosNames(root.DosAttributes.Value);
            if (root.AccessedUtc.HasValue) attributes.AccessedUtc = root.AccessedUtc.Value;
            if (root.ModifiedUtc.HasValue) attributes.ModifiedUtc = root.ModifiedUtc.Value;
            if (root.ChangedUtc.HasValue) attributes.ChangedUtc = root.ChangedUtc.Value;
            attributes.ChangeCounter = root.ChangeCounter;
        }

        private FileAttributes FolderDefaults(Container container, long objectId)
        {
            return new FileAttributes
            {
                ObjectId = objectId,
                Kind = FileKindEnum.Directory.ToString(),
                Mode = FileAttributes.FormatMode(container.DefaultDirectoryMode ?? _Settings.Files.DefaultDirectoryMode),
                Uid = container.DefaultUid ?? _Settings.Files.DefaultUid,
                Gid = container.DefaultGid ?? _Settings.Files.DefaultGid,
                LinkCount = 1,
                ModifiedUtc = container.CreatedUtc,
                ChangedUtc = container.CreatedUtc,
                BirthUtc = container.CreatedUtc,
                AccessedUtc = container.CreatedUtc,
                ChangeCounter = 0,
                DosAttributes = FileAttributes.DosNames(0)
            };
        }

        private async Task<FileEntry> EntryOfAsync(Container container, FsEntry entry, bool withAttributes, CancellationToken token)
        {
            FileEntry result = new FileEntry
            {
                Name = entry.Name,
                NameBase64 = RedisKeyCodec.IsText(entry.Name) ? null : RedisKeyCodec.ToBase64(entry.Name),
                Path = entry.Path,
                ObjectId = entry.ObjectId,
                Kind = KindOf(entry.Kind)
            };
            if (!withAttributes) return result;
            FileObject full = await ObjectOfAsync(container, entry, token).ConfigureAwait(false);
            FileAttributes? source = full.FileAttributes;
            FileEntryAttributes attributes = new FileEntryAttributes
            {
                SizeBytes = entry.Kind == FsEntryKindEnum.Directory ? null : full.SizeBytes,
                SymlinkTarget = full.SymlinkTarget,
                ValueType = full.ValueType
            };
            if (source != null)
            {
                attributes.ObjectId = source.ObjectId;
                attributes.Kind = source.Kind;
                attributes.Mode = source.Mode;
                attributes.Uid = source.Uid;
                attributes.Gid = source.Gid;
                attributes.LinkCount = source.LinkCount;
                attributes.AccessedUtc = source.AccessedUtc;
                attributes.ModifiedUtc = source.ModifiedUtc;
                attributes.ChangedUtc = source.ChangedUtc;
                attributes.BirthUtc = source.BirthUtc;
                attributes.ChangeCounter = source.ChangeCounter;
                attributes.DosAttributes = source.DosAttributes;
            }
            result.Attributes = attributes;
            return result;
        }

        #endregion
    }
}
