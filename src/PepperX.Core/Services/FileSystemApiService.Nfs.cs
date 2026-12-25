namespace PepperX.Core.Services
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Nfs;

    /// <summary>
    /// What the NFS frontend (FP7) reads through the filesystem API: objects by container and object ID, children by name,
    /// parents, and folder batches, with the rows NFS attributes come from.
    /// </summary>
    public sealed partial class FileSystemApiService
    {
        #region Internal-Methods

        /// <summary>
        /// A container by ID, or null.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The container, or null.</returns>
        internal Task<Container?> ContainerByIdAsync(string containerId, CancellationToken token)
        {
            return _Db.Containers.ReadByIdAsync(containerId, token);
        }

        /// <summary>
        /// The object an ID names in a container, or null when it names nothing there (stale).
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="objectId">Object ID; the root folder's ID or 0 for the root.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null.</returns>
        internal async Task<NfsObjectRecord?> NfsLocateAsync(Container container, long objectId, CancellationToken token)
        {
            FsEntry entry;
            try
            {
                entry = await LocateAsync(container, objectId, token).ConfigureAwait(false);
            }
            catch (FileSystemException ex) when (ex.ErrorType == ApiErrorEnum.StaleObject)
            {
                return null;
            }
            return await RecordOfAsync(container, entry, token).ConfigureAwait(false);
        }

        /// <summary>
        /// A name in a folder, or null when the folder has no such name.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="folder">The folder's entry.</param>
        /// <param name="name">One path part.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null.</returns>
        internal async Task<NfsObjectRecord?> NfsLookupAsync(Container container, FsEntry folder, string name, CancellationToken token)
        {
            if (String.IsNullOrEmpty(name) || name == "." || name == ".." || name.IndexOf('/') >= 0) return null;
            string path = Join(folder.Path, name);
            FsEntry? entry = await LookupAsync(container, path, token).ConfigureAwait(false);
            if (entry == null) return null;
            entry = await IdentifyAsync(container, entry, token).ConfigureAwait(false);
            return await RecordOfAsync(container, entry, token).ConfigureAwait(false);
        }

        /// <summary>
        /// The object ID of the folder an entry is in; the root folder's ID for an entry of the root, and 0 for the root itself.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The parent's object ID, or 0.</returns>
        internal async Task<long> NfsParentIdAsync(Container container, FsEntry entry, CancellationToken token)
        {
            if (entry.Path.Length == 0) return 0;
            return await ObjectIdAtAsync(container, ParentOf(entry.Path), token).ConfigureAwait(false);
        }

        /// <summary>
        /// Up to <paramref name="maxResults"/> entries of a folder after a cursor, in the folder's stable listing order.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="folder">The folder's entry.</param>
        /// <param name="cursor">Cursor of the last entry already returned, or null for the start.</param>
        /// <param name="maxResults">Most entries, 1 to 1000.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The batch.</returns>
        internal async Task<NfsDirectoryBatch> NfsReadDirectoryAsync(Container container, FsEntry folder, string? cursor, int maxResults, CancellationToken token)
        {
            NfsDirectoryBatch batch = new NfsDirectoryBatch();
            EnumerationResult<FsEntry> page = await _Namespace.ReadDirectoryAsync(container.Name, folder.Path, cursor, Math.Clamp(maxResults, 1, _DirectoryPage), token).ConfigureAwait(false);
            foreach (FsEntry entry in page.Objects)
            {
                FsEntry identified = await IdentifyAsync(container, entry, token).ConfigureAwait(false);
                NfsObjectRecord record = await RecordOfAsync(container, identified, token).ConfigureAwait(false);
                batch.Entries.Add(new NfsObjectRecord(record.Entry, record.Row, CursorOf(entry), record.RootAttributes));
            }
            batch.More = !page.EndOfResults && !String.IsNullOrEmpty(page.ContinuationToken) && page.Objects.Count > 0;
            return batch;
        }

        /// <summary>
        /// The target of a symbolic link.
        /// </summary>
        /// <param name="entry">The link's entry.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The target.</returns>
        internal Task<string> NfsSymlinkTargetAsync(FsEntry entry, CancellationToken token)
        {
            return SymlinkTargetAsync(entry, token);
        }

        /// <summary>
        /// The path of an object in a container, or null when the ID names nothing there.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="objectId">Object ID, or 0 for the root.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The path, empty for the root, or null.</returns>
        internal async Task<string?> PathOfObjectAsync(Container container, long objectId, CancellationToken token)
        {
            try
            {
                FsEntry entry = await LocateAsync(container, objectId, token).ConfigureAwait(false);
                return entry.Path;
            }
            catch (FileSystemException ex) when (ex.ErrorType == ApiErrorEnum.StaleObject)
            {
                return null;
            }
        }

        #endregion

        #region Private-Methods

        private async Task<NfsObjectRecord> RecordOfAsync(Container container, FsEntry entry, CancellationToken token)
        {
            Extent? row = null;
            if (entry.ObjectId > 0 && entry.Path.Length > 0)
            {
                row = await _Db.Extents.ReadCurrentByObjectIdAsync(entry.ObjectId, token).ConfigureAwait(false);
                if (row != null && !String.Equals(row.ContainerId, container.Id, StringComparison.Ordinal)) row = null;
            }
            // The container's root has no row; its attributes are kept apart (FP3.12).
            FsRootAttributes? root = entry.Path.Length == 0 ? await Names.ReadRootAttributesAsync(container.Id, token).ConfigureAwait(false) : null;
            // Nor has an implicit folder; the change attribute of a client's cached listing comes from these times (FP12.2).
            if (row == null && root == null && entry.Kind == FsEntryKindEnum.Directory && entry.ObjectId > 0) root = await FolderTimesAsync(container, entry, token).ConfigureAwait(false);
            return new NfsObjectRecord(entry, row, CursorOf(entry), root);
        }

        #endregion
    }
}
