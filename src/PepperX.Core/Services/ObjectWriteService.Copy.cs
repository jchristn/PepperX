namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Helpers;
    using PepperX.Core.FileState;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;

    /// <summary>
    /// Server-side copies as piece references (archive/FILE_PROTOCOLS_PLAN.md FP2.7): NFS <c>COPY</c> and <c>CLONE</c>, SMB copychunk, and
    /// S3 <c>CopyObject</c> within one container commit pieces that name the source's data extents instead of copying bytes.
    /// The extents stay until no version of any object names them.
    /// </summary>
    public sealed partial class ObjectWriteService
    {
        #region Internal-Methods

        /// <summary>
        /// Copy a range of one object into another (or the same) object of the same container by reference: the destination
        /// range takes the source range's pieces (its holes stay holes), committed as one change of the destination. Returns
        /// null, committing nothing, when the objects are in different containers.
        /// </summary>
        /// <param name="sourceObjectId">Source object ID.</param>
        /// <param name="sourceOffset">First source byte.</param>
        /// <param name="destinationObjectId">Destination object ID.</param>
        /// <param name="destinationOffset">Where the range lands.</param>
        /// <param name="length">Bytes to copy; clipped to the source's end. 0 or less copies to the source's end.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The destination commit and the bytes copied, or null.</returns>
        internal async Task<ContentCommitResult?> CopyRangeAsync(long sourceObjectId, long sourceOffset, long destinationObjectId, long destinationOffset, long length, CancellationToken token)
        {
            if (sourceOffset < 0) throw new ArgumentOutOfRangeException(nameof(sourceOffset));
            if (destinationOffset < 0) throw new ArgumentOutOfRangeException(nameof(destinationOffset));
            Extent source = await RequireObjectAsync(sourceObjectId, token).ConfigureAwait(false);
            Extent destination = await RequireObjectAsync(destinationObjectId, token).ConfigureAwait(false);
            if (!String.Equals(source.ContainerId, destination.ContainerId, StringComparison.Ordinal)) return null;
            Container container = await RequireContainerByIdAsync(source.ContainerId, token).ConfigureAwait(false);

            long end = length <= 0 ? source.SizeBytes : Math.Min(source.SizeBytes, sourceOffset + length);
            RangeChange change = new RangeChange();
            Dictionary<string, Extent> materialized = new Dictionary<string, Extent>(StringComparer.Ordinal);
            if (end > sourceOffset)
            {
                change.Holes.Add(new long[] { destinationOffset, destinationOffset + (end - sourceOffset) });
                change.NewSizeAtLeast = destinationOffset + (end - sourceOffset);
                if (source.ContentForm == ContentFormEnum.Inline)
                {
                    // An inline source is at most Files.InlineMaxBytes: its bytes are copied.
                    byte[] slice = new byte[end - sourceOffset];
                    Array.Copy(source.InlineContent ?? Array.Empty<byte>(), sourceOffset, slice, 0, slice.Length);
                    change.Spans.Add(new RangeSpan(destinationOffset));
                    change.Spans[0].Add(slice);
                }
                else
                {
                    List<ContentPiece> all = await BasePiecesAsync(container, source, materialized, _SourceFile, token).ConfigureAwait(false);
                    List<ContentPiece> placed = PieceList.Range(all, sourceOffset, end, destinationOffset - sourceOffset);
                    if (placed.Count > 0) change.Placed.Add(placed);
                }
            }
            ContentCommitResult result = await CommitObjectAsync(destinationObjectId, change, new ContentCommitOptions { WrittenBy = CachingGrantService.Origin() }, token).ConfigureAwait(false);
            result.BytesCopied = Math.Max(0, end - sourceOffset);
            return result;
        }

        /// <summary>
        /// S3 <c>CopyObject</c> of a string within its container by reference (FP2.7): the new version of the destination key
        /// names the source version's pieces (or its one extent) and keeps its digests, so its entity tag is the source's MD5,
        /// as a byte copy's would be. Returns null, committing nothing, when the copy must copy bytes: another container, a
        /// source with a metadata object, inline or no content, or no MD5.
        /// </summary>
        /// <param name="container">Destination container.</param>
        /// <param name="key">Destination key.</param>
        /// <param name="source">The source version.</param>
        /// <param name="contentType">Content type.</param>
        /// <param name="labels">Labels.</param>
        /// <param name="tags">Tags.</param>
        /// <param name="expiry">Expiry.</param>
        /// <param name="attributes">Object attributes.</param>
        /// <param name="condition">Destination write condition, or null.</param>
        /// <param name="fileAttributes">File attributes, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write result, or null.</returns>
        internal async Task<ObjectWriteResponse?> CopyByReferenceAsync(Container container, string key, Extent source, string? contentType, List<string> labels, Dictionary<string, string> tags,
            ObjectExpiry expiry, ObjectAttributes? attributes, ObjectWriteCondition? condition, PepperX.Core.Models.FileAttributes? fileAttributes, CancellationToken token)
        {
            if (!String.Equals(source.ContainerId, container.Id, StringComparison.Ordinal)) return null;
            if (source.ValueType != ValueTypeEnum.String || source.HasMetadataObject || source.SizeBytes == 0 || String.IsNullOrEmpty(source.Md5)) return null;
            if (source.ContentForm != ContentFormEnum.Extent && source.ContentForm != ContentFormEnum.Pieces) return null;
            if (source.SizeBytes > _StorageSettings.MaxObjectBytes) return null;
            if (!await PieceListsAllowedAsync(token).ConfigureAwait(false)) return null;

            ValidateKey(key, false);
            List<string> normalizedLabels = NormalizeLabels(labels);
            ValidateMetadata(normalizedLabels, tags, null);
            ObjectAttributes? normalizedAttributes = ObjectAttributesRules.Normalize(attributes, _StorageSettings.MaxUserMetadataBytes);
            if (fileAttributes != null) ValidatePosix(fileAttributes.ApplyTo(PosixAttributes.Defaults), nameof(fileAttributes));
            DateTime? expiresUtc = await ResolveExpiryAsync(container, key, expiry, token).ConfigureAwait(false);

            Dictionary<string, Extent> materialized = new Dictionary<string, Extent>(StringComparer.Ordinal);
            List<ContentPiece> pieces = await BasePiecesAsync(container, source, materialized, _SourceFile, token).ConfigureAwait(false);
            DateTime now = DateTime.UtcNow;
            Extent row = new Extent
            {
                ContainerId = container.Id,
                Key = key,
                State = ExtentStateEnum.Active,
                SizeBytes = source.SizeBytes,
                Sha256 = source.Sha256,
                Md5 = source.Md5,
                ContentType = contentType,
                StorageDriver = _Storage.Type,
                StorageLocation = String.Empty,
                ValueType = ValueTypeEnum.String,
                Labels = normalizedLabels,
                Tags = tags,
                ExpiresUtc = expiresUtc,
                Attributes = normalizedAttributes,
                Posix = DefaultPosix(container),
                Manifested = true,
                CreatedUtc = now,
                LastUpdateUtc = now,
                ContentForm = ContentFormEnum.Pieces,
                CommitPieces = pieces,
                // The entity tag is the MD5, as for a byte copy.
                Etag = null,
                ExplicitEtag = true
            };
            if (fileAttributes != null)
            {
                row.PosixUpdate = fileAttributes;
                row.Posix = PosixAttributes.NullIfDefault(fileAttributes.ApplyTo(row.Posix ?? PosixAttributes.Defaults));
            }

            ExtentReplaceResult result = await ReplaceWithRetryAsync(row, condition, token).ConfigureAwait(false);
            foreach (string oldId in result.ReclaimedIds) FinishOldExtent(oldId);
            _Cache.Get(container.Id)?.Remove(key);
            if (_Events != null && _Events.Active)
            {
                _Events.Publish(new ObjectEvent
                {
                    EventType = ObjectEventTypeEnum.Written,
                    ContainerId = container.Id,
                    ContainerName = container.Name,
                    Key = key,
                    ExtentId = row.Id,
                    ObjectId = row.ObjectId > 0 ? row.ObjectId : null,
                    SizeBytes = row.SizeBytes,
                    ExpiresUtc = row.ExpiresUtc,
                    Version = row.Version,
                    Created = !result.Replaced,
                    TimestampUtc = DateTime.UtcNow
                });
            }
            return BuildResponse(row, result.Replaced);
        }

        #endregion
    }
}
