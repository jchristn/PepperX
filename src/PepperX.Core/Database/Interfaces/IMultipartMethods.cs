namespace PepperX.Core.Database.Interfaces
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;

    /// <summary>
    /// Data access for S3 multipart uploads and their staged parts. Uploads are transient records that
    /// become objects only on completion; the janitor reclaims expired ones. Part rows are cascade-deleted
    /// when their upload row is deleted.
    /// </summary>
    public interface IMultipartMethods
    {
        /// <summary>
        /// Create a multipart upload record.
        /// </summary>
        /// <param name="upload">Upload to create.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The created upload.</returns>
        Task<MultipartUpload> CreateUploadAsync(MultipartUpload upload, CancellationToken token = default);

        /// <summary>
        /// Read a multipart upload by identifier.
        /// </summary>
        /// <param name="uploadId">Upload identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The upload, or null if not found.</returns>
        Task<MultipartUpload?> ReadUploadAsync(string uploadId, CancellationToken token = default);

        /// <summary>
        /// List in-progress uploads for a container, paginated by key then upload id.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="keyMarker">Exclusive key marker to resume after, or null to start at the beginning.</param>
        /// <param name="uploadIdMarker">Exclusive upload-id marker paired with <paramref name="keyMarker"/>, or null.</param>
        /// <param name="maxUploads">Maximum uploads to return; clamped to at least 1.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page of uploads with pagination state.</returns>
        Task<MultipartUploadListResult> ListUploadsAsync(string containerId, string? keyMarker, string? uploadIdMarker, int maxUploads, CancellationToken token = default);

        /// <summary>
        /// Delete a multipart upload and (by cascade) its part rows.
        /// </summary>
        /// <param name="uploadId">Upload identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if a row was deleted.</returns>
        Task<bool> DeleteUploadAsync(string uploadId, CancellationToken token = default);

        /// <summary>
        /// FP2.6: whether parts can be stored as data extents (<see cref="MultipartPart.ExtentId"/>), which completion makes
        /// pieces of the object without copying them. False by default (blobs only).
        /// </summary>
        bool StoresPartExtents
        {
            get
            {
                return false;
            }
        }

        /// <summary>
        /// Claim an upload for completion: delete it and its part rows, as <see cref="DeleteUploadAsync"/> does, and hand its
        /// parts' data extents to the completing write as intents (state <c>Pending</c>, so a crash before the write commits
        /// leaves them to the stale-intent sweep, and the sweep of unreferenced data extents does not take them meanwhile).
        /// The default only deletes.
        /// </summary>
        /// <param name="uploadId">Upload identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if the upload was claimed.</returns>
        Task<bool> ClaimUploadAsync(string uploadId, CancellationToken token = default)
        {
            return DeleteUploadAsync(uploadId, token);
        }

        /// <summary>
        /// Insert or replace a staged part (keyed on upload id and part number). Re-uploading a part
        /// number replaces the prior row (S3 last-write-wins).
        /// </summary>
        /// <param name="part">Part to upsert.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The prior storage location if the part number already existed as a staged blob, else null. The caller
        /// deletes the superseded staged blob; a superseded data extent is left to the sweep of unreferenced data extents.
        /// A part with <see cref="MultipartPart.ExtentId"/> promotes that extent's intent row to a data extent in the same
        /// transaction.</returns>
        Task<string?> UpsertPartAsync(MultipartPart part, CancellationToken token = default);

        /// <summary>
        /// Read all staged parts for an upload, ascending by part number.
        /// </summary>
        /// <param name="uploadId">Upload identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>All parts, ascending.</returns>
        Task<IReadOnlyList<MultipartPart>> ListAllPartsAsync(string uploadId, CancellationToken token = default);

        /// <summary>
        /// Read a single staged part by upload and part number.
        /// </summary>
        /// <param name="uploadId">Upload identifier.</param>
        /// <param name="partNumber">Part number.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The part, or null if it does not exist.</returns>
        Task<MultipartPart?> ReadPartAsync(string uploadId, int partNumber, CancellationToken token = default);

        /// <summary>
        /// Delete a single staged part row and return its storage location so the caller can reclaim the
        /// staged blob.
        /// </summary>
        /// <param name="uploadId">Upload identifier.</param>
        /// <param name="partNumber">Part number.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The deleted part's storage location, or null if no such part existed.</returns>
        Task<string?> DeletePartAsync(string uploadId, int partNumber, CancellationToken token = default);

        /// <summary>
        /// List staged parts for an upload, paginated ascending by part number.
        /// </summary>
        /// <param name="uploadId">Upload identifier.</param>
        /// <param name="partNumberMarker">Exclusive part-number marker to resume after; 0 or less starts at the beginning.</param>
        /// <param name="maxParts">Maximum parts to return; clamped to at least 1.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page of parts with pagination state.</returns>
        Task<MultipartPartListResult> ListPartsAsync(string uploadId, int partNumberMarker, int maxParts, CancellationToken token = default);

        /// <summary>
        /// Delete uploads whose expiry has passed and return their identifiers so staged parts can be
        /// reclaimed from storage. Part rows are removed by cascade.
        /// </summary>
        /// <param name="olderThanUtc">Uploads with an expiry at or before this instant are purged.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The identifiers of the purged uploads.</returns>
        Task<IReadOnlyList<string>> PurgeExpiredAsync(DateTime olderThanUtc, CancellationToken token = default);

        /// <summary>
        /// Delete all in-progress uploads for a container (rows and, by cascade, their parts) and return
        /// their identifiers so staged parts can be reclaimed from storage. Called when a container is
        /// deleted so its rows do not orphan or block the container delete via the foreign key.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The identifiers of the deleted uploads.</returns>
        Task<IReadOnlyList<string>> DeleteByContainerAsync(string containerId, CancellationToken token = default);

        /// <summary>
        /// List the identifiers of all in-progress uploads across all containers (used by the janitor to
        /// determine which staging directories still have a live upload).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>All current upload identifiers.</returns>
        Task<IReadOnlyList<string>> ListActiveUploadIdsAsync(CancellationToken token = default);

        /// <summary>
        /// List in-progress uploads across all containers, oldest first, at most <paramref name="maxUploads"/>
        /// (the analytics live view and multipart gauges, M25-05). The default implementation reads each id from
        /// <see cref="ListActiveUploadIdsAsync"/> through <see cref="ReadUploadAsync"/>; drivers may override it.
        /// </summary>
        /// <param name="maxUploads">Most uploads returned; 0 or less for all.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Uploads, oldest first.</returns>
        Task<IReadOnlyList<MultipartUpload>> ListActiveUploadsAsync(int maxUploads, CancellationToken token = default)
        {
            return ListActiveUploadsAsync(maxUploads, null, token);
        }

        /// <summary>
        /// List in-progress uploads in some containers, oldest first, at most <paramref name="maxUploads"/> (the
        /// analytics live view with a container filter). The default implementation reads each id from
        /// <see cref="ListActiveUploadIdsAsync"/> through <see cref="ReadUploadAsync"/> and keeps the uploads of
        /// the given containers; drivers may override it.
        /// </summary>
        /// <param name="maxUploads">Most uploads returned; 0 or less for all.</param>
        /// <param name="containerIds">Container ids to keep; null for every container, empty for none.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Uploads, oldest first.</returns>
        async Task<IReadOnlyList<MultipartUpload>> ListActiveUploadsAsync(int maxUploads, IReadOnlyCollection<string>? containerIds, CancellationToken token = default)
        {
            List<MultipartUpload> uploads = new List<MultipartUpload>();
            if (containerIds != null && containerIds.Count == 0) return uploads;
            HashSet<string>? keep = containerIds != null ? new HashSet<string>(containerIds, StringComparer.Ordinal) : null;
            IReadOnlyList<string> ids = await ListActiveUploadIdsAsync(token).ConfigureAwait(false);
            foreach (string id in ids)
            {
                MultipartUpload? upload = await ReadUploadAsync(id, token).ConfigureAwait(false);
                if (upload != null && (keep == null || keep.Contains(upload.ContainerId))) uploads.Add(upload);
            }
            uploads.Sort((a, b) => a.InitiatedUtc.CompareTo(b.InitiatedUtc));
            if (maxUploads > 0 && uploads.Count > maxUploads) uploads.RemoveRange(maxUploads, uploads.Count - maxUploads);
            return uploads;
        }
    }
}
