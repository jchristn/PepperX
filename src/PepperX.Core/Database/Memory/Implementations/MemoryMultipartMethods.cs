namespace PepperX.Core.Database.Memory.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;

    /// <summary>
    /// Memory-mode multipart upload metadata, with the PostgreSQL implementation's semantics: uploads paged by
    /// (key, id) after the markers, parts unique per (upload, part number) and cascade-deleted with their
    /// upload, an upsert reporting a superseded location only when it differs, and parts paged after a part
    /// number marker. All operations take one lock and never await under it.
    /// </summary>
    public sealed class MemoryMultipartMethods : IMultipartMethods
    {
        #region Private-Members

        private readonly object _Sync = new object();
        private readonly Dictionary<string, MultipartUpload> _Uploads = new Dictionary<string, MultipartUpload>(StringComparer.Ordinal);
        private readonly Dictionary<string, SortedDictionary<int, MultipartPart>> _Parts = new Dictionary<string, SortedDictionary<int, MultipartPart>>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty table.
        /// </summary>
        public MemoryMultipartMethods()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Create an upload (a copy is kept).
        /// </summary>
        /// <param name="upload">Upload.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The upload.</returns>
        /// <exception cref="PepperXException">The identifier exists (409).</exception>
        public Task<MultipartUpload> CreateUploadAsync(MultipartUpload upload, CancellationToken token = default)
        {
            if (upload == null) throw new ArgumentNullException(nameof(upload));
            lock (_Sync)
            {
                if (_Uploads.ContainsKey(upload.Id)) throw new PepperXException(ApiErrorEnum.Conflict, 409, "Multipart upload '" + upload.Id + "' already exists.");
                _Uploads[upload.Id] = CopyUpload(upload);
                _Parts[upload.Id] = new SortedDictionary<int, MultipartPart>();
            }

            return Task.FromResult(upload);
        }

        /// <summary>
        /// Read an upload.
        /// </summary>
        /// <param name="uploadId">Upload identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The upload, or null.</returns>
        public Task<MultipartUpload?> ReadUploadAsync(string uploadId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(uploadId)) throw new ArgumentNullException(nameof(uploadId));
            lock (_Sync)
            {
                MultipartUpload? upload;
                return Task.FromResult(_Uploads.TryGetValue(uploadId, out upload) ? CopyUpload(upload) : null);
            }
        }

        /// <summary>
        /// List a container's uploads ordered by (key, id), after the markers.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="keyMarker">Key marker, or null.</param>
        /// <param name="uploadIdMarker">Upload identifier marker, or null.</param>
        /// <param name="maxUploads">Page size.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page.</returns>
        public Task<MultipartUploadListResult> ListUploadsAsync(string containerId, string? keyMarker, string? uploadIdMarker, int maxUploads, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (maxUploads < 1) maxUploads = 1;
            bool hasMarker = !String.IsNullOrEmpty(keyMarker);
            string idMarker = uploadIdMarker ?? String.Empty;

            List<MultipartUpload> matched = new List<MultipartUpload>();
            lock (_Sync)
            {
                foreach (MultipartUpload upload in _Uploads.Values)
                {
                    if (!String.Equals(upload.ContainerId, containerId, StringComparison.Ordinal)) continue;
                    if (hasMarker)
                    {
                        int c = String.CompareOrdinal(upload.Key, keyMarker);
                        if (c < 0 || (c == 0 && String.CompareOrdinal(upload.Id, idMarker) <= 0)) continue;
                    }
                    matched.Add(CopyUpload(upload));
                }
            }

            matched.Sort((a, b) =>
            {
                int c = String.CompareOrdinal(a.Key, b.Key);
                return c != 0 ? c : String.CompareOrdinal(a.Id, b.Id);
            });

            MultipartUploadListResult result = new MultipartUploadListResult();
            if (matched.Count > maxUploads)
            {
                matched.RemoveRange(maxUploads, matched.Count - maxUploads);
                result.IsTruncated = true;
                MultipartUpload last = matched[matched.Count - 1];
                result.NextKeyMarker = last.Key;
                result.NextUploadIdMarker = last.Id;
            }

            result.Uploads = matched;
            return Task.FromResult(result);
        }

        /// <summary>
        /// Delete an upload and its parts.
        /// </summary>
        /// <param name="uploadId">Upload identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when deleted.</returns>
        public Task<bool> DeleteUploadAsync(string uploadId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(uploadId)) throw new ArgumentNullException(nameof(uploadId));
            lock (_Sync)
            {
                bool removed = _Uploads.Remove(uploadId);
                _Parts.Remove(uploadId);
                return Task.FromResult(removed);
            }
        }

        /// <summary>
        /// Insert or replace a part.
        /// </summary>
        /// <param name="part">Part.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The superseded part's location when it differs from the new one; otherwise null.</returns>
        /// <exception cref="PepperXException">The upload does not exist (404).</exception>
        public Task<string?> UpsertPartAsync(MultipartPart part, CancellationToken token = default)
        {
            if (part == null) throw new ArgumentNullException(nameof(part));
            lock (_Sync)
            {
                SortedDictionary<int, MultipartPart>? parts;
                if (!_Parts.TryGetValue(part.UploadId, out parts)) throw new PepperXException(ApiErrorEnum.NotFound, 404, "Multipart upload '" + part.UploadId + "' does not exist.");
                MultipartPart? prior;
                string? priorLocation = parts.TryGetValue(part.PartNumber, out prior) ? prior.StorageLocation : null;
                parts[part.PartNumber] = CopyPart(part);
                if (priorLocation != null && !String.Equals(priorLocation, part.StorageLocation, StringComparison.Ordinal)) return Task.FromResult<string?>(priorLocation);
                return Task.FromResult<string?>(null);
            }
        }

        /// <summary>
        /// Every part of an upload, ascending.
        /// </summary>
        /// <param name="uploadId">Upload identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Parts.</returns>
        public Task<IReadOnlyList<MultipartPart>> ListAllPartsAsync(string uploadId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(uploadId)) throw new ArgumentNullException(nameof(uploadId));
            List<MultipartPart> result = new List<MultipartPart>();
            lock (_Sync)
            {
                SortedDictionary<int, MultipartPart>? parts;
                if (_Parts.TryGetValue(uploadId, out parts)) foreach (MultipartPart part in parts.Values) result.Add(CopyPart(part));
            }

            IReadOnlyList<MultipartPart> list = result;
            return Task.FromResult(list);
        }

        /// <summary>
        /// Read one part.
        /// </summary>
        /// <param name="uploadId">Upload identifier.</param>
        /// <param name="partNumber">Part number.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The part, or null.</returns>
        public Task<MultipartPart?> ReadPartAsync(string uploadId, int partNumber, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(uploadId)) throw new ArgumentNullException(nameof(uploadId));
            lock (_Sync)
            {
                SortedDictionary<int, MultipartPart>? parts;
                MultipartPart? part;
                if (_Parts.TryGetValue(uploadId, out parts) && parts.TryGetValue(partNumber, out part)) return Task.FromResult<MultipartPart?>(CopyPart(part));
                return Task.FromResult<MultipartPart?>(null);
            }
        }

        /// <summary>
        /// Delete one part.
        /// </summary>
        /// <param name="uploadId">Upload identifier.</param>
        /// <param name="partNumber">Part number.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The deleted part's location, or null.</returns>
        public Task<string?> DeletePartAsync(string uploadId, int partNumber, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(uploadId)) throw new ArgumentNullException(nameof(uploadId));
            lock (_Sync)
            {
                SortedDictionary<int, MultipartPart>? parts;
                MultipartPart? part;
                if (!_Parts.TryGetValue(uploadId, out parts) || !parts.TryGetValue(partNumber, out part)) return Task.FromResult<string?>(null);
                parts.Remove(partNumber);
                return Task.FromResult<string?>(part.StorageLocation);
            }
        }

        /// <summary>
        /// Parts after a part number marker, ascending.
        /// </summary>
        /// <param name="uploadId">Upload identifier.</param>
        /// <param name="partNumberMarker">Exclusive marker.</param>
        /// <param name="maxParts">Page size.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page.</returns>
        public Task<MultipartPartListResult> ListPartsAsync(string uploadId, int partNumberMarker, int maxParts, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(uploadId)) throw new ArgumentNullException(nameof(uploadId));
            if (maxParts < 1) maxParts = 1;
            if (partNumberMarker < 0) partNumberMarker = 0;

            List<MultipartPart> page = new List<MultipartPart>();
            lock (_Sync)
            {
                SortedDictionary<int, MultipartPart>? parts;
                if (_Parts.TryGetValue(uploadId, out parts))
                {
                    foreach (MultipartPart part in parts.Values)
                    {
                        if (part.PartNumber <= partNumberMarker) continue;
                        page.Add(CopyPart(part));
                        if (page.Count > maxParts) break;
                    }
                }
            }

            MultipartPartListResult result = new MultipartPartListResult();
            if (page.Count > maxParts)
            {
                page.RemoveAt(page.Count - 1);
                result.IsTruncated = true;
                result.NextPartNumberMarker = page[page.Count - 1].PartNumber;
            }

            result.Parts = page;
            return Task.FromResult(result);
        }

        /// <summary>
        /// Delete uploads (and parts) that expire at or before a time.
        /// </summary>
        /// <param name="olderThanUtc">Cutoff.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The deleted upload identifiers.</returns>
        public Task<IReadOnlyList<string>> PurgeExpiredAsync(DateTime olderThanUtc, CancellationToken token = default)
        {
            return Task.FromResult(RemoveWhere(u => u.ExpiresUtc <= olderThanUtc));
        }

        /// <summary>
        /// Delete every upload (and parts) of a container.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The deleted upload identifiers.</returns>
        public Task<IReadOnlyList<string>> DeleteByContainerAsync(string containerId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            return Task.FromResult(RemoveWhere(u => String.Equals(u.ContainerId, containerId, StringComparison.Ordinal)));
        }

        /// <summary>
        /// Every upload identifier.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Identifiers.</returns>
        public Task<IReadOnlyList<string>> ListActiveUploadIdsAsync(CancellationToken token = default)
        {
            lock (_Sync)
            {
                IReadOnlyList<string> ids = new List<string>(_Uploads.Keys);
                return Task.FromResult(ids);
            }
        }

        #endregion

        #region Private-Methods

        private IReadOnlyList<string> RemoveWhere(Func<MultipartUpload, bool> predicate)
        {
            List<string> removed = new List<string>();
            lock (_Sync)
            {
                foreach (MultipartUpload upload in _Uploads.Values) if (predicate(upload)) removed.Add(upload.Id);
                foreach (string id in removed)
                {
                    _Uploads.Remove(id);
                    _Parts.Remove(id);
                }
            }

            return removed;
        }

        private static MultipartUpload CopyUpload(MultipartUpload source)
        {
            return new MultipartUpload
            {
                Id = source.Id,
                ContainerId = source.ContainerId,
                Key = source.Key,
                ContentType = source.ContentType,
                Tags = new Dictionary<string, string>(source.Tags),
                InitiatedUtc = source.InitiatedUtc,
                ExpiresUtc = source.ExpiresUtc,
                ObjectTtlSeconds = source.ObjectTtlSeconds,
                ObjectExpiresUtc = source.ObjectExpiresUtc,
                ObjectNoExpiry = source.ObjectNoExpiry,
                Attributes = ObjectAttributes.CloneOrNull(source.Attributes),
                FileAttributes = CopyFileAttributes(source.FileAttributes)
            };
        }

        private static FileAttributes? CopyFileAttributes(FileAttributes? source)
        {
            if (source == null) return null;
            return new FileAttributes
            {
                Mode = source.Mode,
                Uid = source.Uid,
                Gid = source.Gid,
                AccessedUtc = source.AccessedUtc,
                ModifiedUtc = source.ModifiedUtc,
                DosAttributes = source.DosAttributes != null ? new List<string>(source.DosAttributes) : null
            };
        }

        private static MultipartPart CopyPart(MultipartPart source)
        {
            MultipartPart copy = new MultipartPart
            {
                Id = source.Id,
                UploadId = source.UploadId,
                PartNumber = source.PartNumber,
                SizeBytes = source.SizeBytes,
                StorageLocation = source.StorageLocation,
                CreatedUtc = source.CreatedUtc,
                Checksum = source.Checksum
            };
            if (!String.IsNullOrEmpty(source.Md5)) copy.Md5 = source.Md5;
            if (!String.IsNullOrEmpty(source.Sha256)) copy.Sha256 = source.Sha256;
            return copy;
        }

        #endregion
    }
}
