namespace PepperX.Core.Storage
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Storage.Format;

    /// <summary>
    /// Abstraction over extent payload storage. Implementations persist self-describing extent files and
    /// small per-container manifests. Extents are immutable once written; there is no update operation.
    /// Implementations must be safe for concurrent reads of distinct extents and for concurrent reads of the
    /// same extent.
    /// </summary>
    public interface IExtentStorageDriver
    {
        #region Public-Members

        /// <summary>
        /// The driver type.
        /// </summary>
        StorageDriverTypeEnum Type { get; }

        /// <summary>
        /// A human-readable driver name.
        /// </summary>
        string Name { get; }

        /// <summary>
        /// Whether what is stored for an extent is given up with its row, in the same transaction. Nothing is then deleted before the
        /// transaction commits, and <see cref="ExtentsDeleted"/> says that there is something to remove. The default is false: the
        /// payload is deleted with <see cref="DeleteAsync"/>, before the row.
        /// </summary>
        bool DeletesWithRow => false;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Prepare the storage backend (for example, create root directories).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task InitializeAsync(CancellationToken token = default);

        /// <summary>
        /// Persist an extent. The driver computes the payload size and checksum, sets them on
        /// <paramref name="header"/>, writes the file durably, and returns the result including the location.
        /// </summary>
        /// <param name="header">Header to persist; its size and checksum fields are populated by the driver.</param>
        /// <param name="payload">Payload source stream, read to end.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write result.</returns>
        Task<ExtentWriteResult> WriteAsync(ExtentHeader header, System.IO.Stream payload, CancellationToken token = default);

        /// <summary>
        /// Persist an extent, optionally leaving its flush to stable storage to a later <see cref="FlushAsync"/>, so
        /// that a caller writing many extents in one database transaction can flush them together, in parallel,
        /// before it commits. A driver with nothing to flush ignores <paramref name="deferFlush"/>.
        /// </summary>
        /// <param name="header">Header to persist; its size and checksum fields are populated by the driver.</param>
        /// <param name="payload">Payload source stream, read to end.</param>
        /// <param name="deferFlush">Leave the flush to <see cref="FlushAsync"/>; the caller must call it before it
        /// makes the extent reachable (commits the row that points at it).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write result.</returns>
        Task<ExtentWriteResult> WriteAsync(ExtentHeader header, System.IO.Stream payload, bool deferFlush, CancellationToken token = default)
        {
            return WriteAsync(header, payload, token);
        }

        /// <summary>
        /// Flush to stable storage extents written with a deferred flush.
        /// </summary>
        /// <param name="locations">Driver-relative locations.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task FlushAsync(IReadOnlyList<string> locations, CancellationToken token = default)
        {
            return Task.CompletedTask;
        }

        /// <summary>
        /// Read only the header of a stored extent.
        /// </summary>
        /// <param name="location">Driver-relative location.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The parsed header.</returns>
        Task<ExtentHeader> ReadHeaderAsync(string location, CancellationToken token = default);

        /// <summary>
        /// Open the full payload of a stored extent for streaming.
        /// </summary>
        /// <param name="location">Driver-relative location.</param>
        /// <param name="verifyChecksum">Whether to verify the checksum before returning.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A payload stream; the caller disposes it.</returns>
        Task<ExtentPayloadStream> OpenReadAsync(string location, bool verifyChecksum, CancellationToken token = default);

        /// <summary>
        /// Open a byte range of a stored extent's payload for streaming.
        /// </summary>
        /// <param name="location">Driver-relative location.</param>
        /// <param name="offset">Zero-based payload offset.</param>
        /// <param name="count">Number of bytes to expose; clamped to the remaining payload.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A payload stream windowed to the range; the caller disposes it.</returns>
        Task<ExtentPayloadStream> OpenReadRangeAsync(string location, long offset, long count, CancellationToken token = default);

        /// <summary>
        /// Delete a stored extent.
        /// </summary>
        /// <param name="location">Driver-relative location.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if a file was deleted; false if it did not exist. Any expiry sidecar is deleted too.</returns>
        Task<bool> DeleteAsync(string location, CancellationToken token = default);

        /// <summary>
        /// Rows of extents were deleted, and the transaction committed. Only a hint to a driver that removes payloads afterwards.
        /// </summary>
        void ExtentsDeleted()
        {
        }

        /// <summary>
        /// Persist the current expiry of an extent in a sidecar next to it, atomically replacing any earlier
        /// sidecar. Used when an expiry is changed after the immutable extent was written, so a database
        /// rebuilt from storage honours the change. Deleting the extent deletes its sidecar.
        /// </summary>
        /// <param name="location">Driver-relative location of the extent.</param>
        /// <param name="record">Expiry record to persist.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task WriteExpiryRecordAsync(string location, ExtentExpiryRecord record, CancellationToken token = default);

        /// <summary>
        /// Read an extent's expiry sidecar, if one exists.
        /// </summary>
        /// <param name="location">Driver-relative location of the extent.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null when the extent has no sidecar (its header expiry is current).</returns>
        Task<ExtentExpiryRecord?> ReadExpiryRecordAsync(string location, CancellationToken token = default);

        /// <summary>
        /// Determine whether a stored extent exists.
        /// </summary>
        /// <param name="location">Driver-relative location.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if the file exists.</returns>
        Task<bool> ExistsAsync(string location, CancellationToken token = default);

        /// <summary>
        /// When a stored extent was last written, used by the janitor to leave young files alone. The default
        /// returns null (unknown), which makes the janitor skip the file.
        /// </summary>
        /// <param name="location">Driver-relative location.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The last write time in UTC, or null when unknown or absent.</returns>
        Task<DateTime?> GetLastWriteUtcAsync(string location, CancellationToken token = default)
        {
            return Task.FromResult<DateTime?>(null);
        }

        /// <summary>
        /// The location <see cref="WriteAsync(ExtentHeader, System.IO.Stream, bool, CancellationToken)"/> will use for an extent, known before the file is written so an
        /// intent row can name it (D37). The default returns null (unknown), which skips the intent row. Added in
        /// v0.2.0 with a default implementation.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <returns>Driver-relative location, or null when the driver cannot say in advance.</returns>
        string? ResolveLocation(string containerId, string extentId)
        {
            return null;
        }

        /// <summary>
        /// The extent that a location belongs to. The default takes the last segment of the location, without an extension.
        /// </summary>
        /// <param name="location">Driver-relative location.</param>
        /// <returns>Extent identifier, or an empty string when the location names none.</returns>
        string ExtentIdOf(string location)
        {
            if (String.IsNullOrEmpty(location)) return String.Empty;
            int slash = location.LastIndexOfAny(new char[] { '/', '\\' });
            string name = slash >= 0 ? location.Substring(slash + 1) : location;
            int dot = name.IndexOf('.');
            return dot > 0 ? name.Substring(0, dot) : name;
        }

        /// <summary>
        /// Write a backup's metadata export (D37), replacing any previous one. The default refuses: only drivers
        /// that keep files hold backups. Added in v0.2.0 with a default implementation.
        /// </summary>
        /// <param name="backupId">Backup identifier.</param>
        /// <param name="content">Export content, read to end.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Driver-relative location of the export.</returns>
        Task<string> WriteBackupExportAsync(string backupId, System.IO.Stream content, CancellationToken token = default)
        {
            throw new NotSupportedException("The " + Name + " storage driver does not store backups.");
        }

        /// <summary>
        /// Open a backup's metadata export for reading, or null when it does not exist. Added in v0.2.0 with a
        /// default implementation.
        /// </summary>
        /// <param name="backupId">Backup identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Readable stream the caller disposes, or null.</returns>
        Task<System.IO.Stream?> OpenBackupExportAsync(string backupId, CancellationToken token = default)
        {
            return Task.FromResult<System.IO.Stream?>(null);
        }

        /// <summary>
        /// Delete a backup's metadata export. Added in v0.2.0 with a default implementation.
        /// </summary>
        /// <param name="backupId">Backup identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when an export was deleted.</returns>
        Task<bool> DeleteBackupExportAsync(string backupId, CancellationToken token = default)
        {
            return Task.FromResult(false);
        }

        /// <summary>
        /// Write a snapshot's manifest (its record and entries), replacing any previous one. The default refuses: only drivers that
        /// keep files hold snapshot manifests. Added in v0.6.0 with a default implementation.
        /// </summary>
        /// <param name="snapshotId">Snapshot identifier.</param>
        /// <param name="content">Manifest content, read to end.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Driver-relative location of the manifest.</returns>
        Task<string> WriteSnapshotManifestAsync(string snapshotId, System.IO.Stream content, CancellationToken token = default)
        {
            throw new NotSupportedException("The " + Name + " storage driver does not store snapshot manifests.");
        }

        /// <summary>
        /// Open a snapshot's manifest for reading, or null when it does not exist. Added in v0.6.0 with a default implementation.
        /// </summary>
        /// <param name="snapshotId">Snapshot identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Readable stream the caller disposes, or null.</returns>
        Task<System.IO.Stream?> OpenSnapshotManifestAsync(string snapshotId, CancellationToken token = default)
        {
            return Task.FromResult<System.IO.Stream?>(null);
        }

        /// <summary>
        /// Delete a snapshot's manifest. Added in v0.6.0 with a default implementation.
        /// </summary>
        /// <param name="snapshotId">Snapshot identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when a manifest was deleted.</returns>
        Task<bool> DeleteSnapshotManifestAsync(string snapshotId, CancellationToken token = default)
        {
            return Task.FromResult(false);
        }

        /// <summary>
        /// The identifiers of every snapshot whose manifest storage holds. Added in v0.6.0 with a default implementation.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Snapshot identifiers.</returns>
        Task<IReadOnlyList<string>> ListSnapshotManifestsAsync(CancellationToken token = default)
        {
            return Task.FromResult<IReadOnlyList<string>>(new List<string>());
        }

        /// <summary>
        /// Write a segment of object manifest records (archive/FILE_PROTOCOLS_PLAN.md FP1.5). The default writes nothing and returns
        /// false: a driver that keeps no files (Memory mode) has no rebuild to serve. Added in 0.7.0 with a default
        /// implementation.
        /// </summary>
        /// <param name="segment">The segment.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the segment was written.</returns>
        Task<bool> WriteObjectManifestAsync(PepperX.Core.Storage.Manifest.ManifestSegment segment, CancellationToken token = default)
        {
            return Task.FromResult(false);
        }

        /// <summary>
        /// Read every object manifest segment storage holds, in no particular order. Added in 0.7.0 with a default
        /// implementation.
        /// </summary>
        /// <param name="problems">Where to note segments that cannot be read, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Segments.</returns>
        Task<IReadOnlyList<PepperX.Core.Storage.Manifest.ManifestSegment>> ReadObjectManifestsAsync(ICollection<string>? problems, CancellationToken token = default)
        {
            return Task.FromResult<IReadOnlyList<PepperX.Core.Storage.Manifest.ManifestSegment>>(new List<PepperX.Core.Storage.Manifest.ManifestSegment>());
        }

        /// <summary>
        /// Delete an object manifest segment a checkpoint made unnecessary. Added in 0.7.0 with a default implementation.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="segment">Segment number.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when a segment was deleted.</returns>
        Task<bool> DeleteObjectManifestAsync(string containerId, long segment, CancellationToken token = default)
        {
            return Task.FromResult(false);
        }

        /// <summary>
        /// Find again what the database should know about where extents are: after it was lost, or restored from an older copy. The default does
        /// nothing, for a driver that keeps no such rows.
        /// </summary>
        /// <param name="mutate">True to write the rows, false to only look.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What was found.</returns>
        Task<StorageRebuildResult> RebuildAsync(bool mutate, CancellationToken token = default)
        {
            return Task.FromResult(new StorageRebuildResult());
        }

        /// <summary>
        /// Delete only a container's manifest, leaving its extent files: used when a deleted container still has
        /// extents a backup references (D37). The default does nothing. Added in v0.2.0 with a default
        /// implementation.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task DeleteContainerManifestAsync(string containerId, CancellationToken token = default)
        {
            return Task.CompletedTask;
        }

        /// <summary>
        /// Whether any extent file is stored under a container. A container's storage is removed only when it
        /// holds none: a file is never destroyed because no row names it (D37). The default scans every location.
        /// Added in v0.2.0 with a default implementation.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when at least one extent file is stored under the container.</returns>
        async Task<bool> HasExtentFilesAsync(string containerId, CancellationToken token = default)
        {
            string prefix = containerId + "/";
            await foreach (string location in EnumerateExtentLocationsAsync(token).ConfigureAwait(false))
            {
                if (location.Replace('\\', '/').StartsWith(prefix, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        /// <summary>
        /// Enumerate the driver-relative locations of all stored extents.
        /// </summary>
        /// <returns>Extent locations.</returns>
        IEnumerable<string> EnumerateExtentLocations();

        /// <summary>
        /// Asynchronously enumerate the driver-relative locations of all stored extents.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Extent locations.</returns>
        IAsyncEnumerable<string> EnumerateExtentLocationsAsync(CancellationToken token = default);

        /// <summary>
        /// Write or overwrite a container manifest.
        /// </summary>
        /// <param name="manifest">Manifest to persist.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task WriteContainerManifestAsync(ContainerManifest manifest, CancellationToken token = default);

        /// <summary>
        /// Read a container manifest by container identifier.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The manifest, or null if it does not exist.</returns>
        Task<ContainerManifest?> ReadContainerManifestAsync(string containerId, CancellationToken token = default);

        /// <summary>
        /// Read all container manifests.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>All manifests found in storage.</returns>
        Task<IReadOnlyList<ContainerManifest>> ReadAllContainerManifestsAsync(CancellationToken token = default);

        /// <summary>
        /// Write or overwrite the function libraries of a script scope atomically.
        /// </summary>
        /// <param name="manifest">Libraries.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task WriteFunctionManifestAsync(FunctionLibraryManifest manifest, CancellationToken token = default) => Task.CompletedTask;

        /// <summary>
        /// Read the function libraries of a script scope.
        /// </summary>
        /// <param name="scope">Script scope.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Libraries, or null when there are none or the file is not valid.</returns>
        Task<FunctionLibraryManifest?> ReadFunctionManifestAsync(string scope, CancellationToken token = default) => Task.FromResult<FunctionLibraryManifest?>(null);

        /// <summary>
        /// Read the function libraries of every script scope.
        /// </summary>
        /// <param name="problems">Receives a line for each file that is not valid.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Libraries by scope.</returns>
        Task<IReadOnlyList<FunctionLibraryManifest>> ReadAllFunctionManifestsAsync(ICollection<string> problems, CancellationToken token = default) => Task.FromResult<IReadOnlyList<FunctionLibraryManifest>>(Array.Empty<FunctionLibraryManifest>());

        /// <summary>
        /// Delete a container's directory, including its manifest and any remaining extents.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task DeleteContainerAsync(string containerId, CancellationToken token = default);

        /// <summary>
        /// Report storage capacity.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Capacity report.</returns>
        Task<StorageCapacity> GetCapacityAsync(CancellationToken token = default);

        /// <summary>
        /// Remove temporary work files older than the given age (crash-recovery cleanup).
        /// </summary>
        /// <param name="olderThan">Age threshold.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of temporary files removed.</returns>
        Task<int> CleanupTempFilesAsync(TimeSpan olderThan, CancellationToken token = default);

        /// <summary>
        /// Stage a multipart upload part durably on the shared storage root, computing its size, MD5, and
        /// SHA-256 in a single streamed pass. Re-staging the same part number overwrites the prior blob.
        /// The staging area is shared across nodes so any node can complete or abort the upload.
        /// </summary>
        /// <param name="uploadId">Owning upload identifier.</param>
        /// <param name="partNumber">Part number.</param>
        /// <param name="payload">Part payload stream, read to end.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The stage result including size, both hashes, and the driver-relative location.</returns>
        Task<MultipartStageResult> WritePartAsync(string uploadId, int partNumber, System.IO.Stream payload, CancellationToken token = default);

        /// <summary>
        /// Open a staged part for reading.
        /// </summary>
        /// <param name="location">Driver-relative staged-part location.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A readable stream over the staged part; the caller disposes it.</returns>
        Task<System.IO.Stream> OpenPartAsync(string location, CancellationToken token = default);

        /// <summary>
        /// Delete a single staged part.
        /// </summary>
        /// <param name="location">Driver-relative staged-part location.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if a file was deleted; false if it did not exist.</returns>
        Task<bool> DeletePartAsync(string location, CancellationToken token = default);

        /// <summary>
        /// Delete all staged parts for an upload (its staging directory).
        /// </summary>
        /// <param name="uploadId">Upload identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task DeletePartsAsync(string uploadId, CancellationToken token = default);

        /// <summary>
        /// Remove staging directories whose upload identifier is not in <paramref name="knownUploadIds"/> and
        /// whose last write is older than <paramref name="olderThan"/> (crash-recovery cleanup for uploads
        /// whose rows are already gone).
        /// </summary>
        /// <param name="olderThan">Age threshold.</param>
        /// <param name="knownUploadIds">Upload identifiers that still have rows and must be preserved.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of staging directories removed.</returns>
        Task<int> CleanupOrphanedPartsAsync(TimeSpan olderThan, System.Collections.Generic.IReadOnlyCollection<string> knownUploadIds, CancellationToken token = default);

        #endregion
    }
}
