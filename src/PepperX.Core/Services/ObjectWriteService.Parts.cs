namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.Storage;

    /// <summary>
    /// Multipart parts as data extents and completion as a piece list (archive/FILE_PROTOCOLS_PLAN.md FP2.6): each part is written once,
    /// as a data extent with a checksum per piece, and completion commits the parts' pieces, in order, as the object's piece
    /// list. No byte is copied at completion.
    /// </summary>
    public sealed partial class ObjectWriteService
    {
        #region Internal-Methods

        /// <summary>
        /// Whether a completion can be a piece list now: every node reads multi-piece content.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when piece lists may be written.</returns>
        internal async Task<bool> PieceListsAllowedAsync(CancellationToken token)
        {
            if (MultiPieceGate == null) return true;
            try
            {
                await MultiPieceGate.Invoke(token).ConfigureAwait(false);
                return true;
            }
            catch (PepperXException)
            {
                return false;
            }
        }

        /// <summary>
        /// Write a multipart part as a data extent of the upload's container, with the CRC-32C of each piece (cut every piece
        /// size from the part's start). The extent is an intent until the part row records it.
        /// </summary>
        /// <param name="container">The upload's container.</param>
        /// <param name="key">The upload's key.</param>
        /// <param name="source">The part's bytes, read to the end.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The data extent and its piece checksums.</returns>
        internal async Task<PartExtentWrite> WritePartExtentAsync(Container container, string key, Stream source, CancellationToken token)
        {
            PieceCrcStream crcs = new PieceCrcStream(source, container.PieceBytes);
            Extent data = await WriteDataStreamAsync(container, key, 0, 0, () => crcs, null, IdGenerator.GenerateExtentId(), _SourceObject, token).ConfigureAwait(false);
            return new PartExtentWrite(data, crcs.Crcs);
        }

        /// <summary>
        /// Abandon a part's data extent that no part row recorded.
        /// </summary>
        /// <param name="data">The data extent.</param>
        /// <returns>Task.</returns>
        internal Task AbandonPartExtentAsync(Extent data)
        {
            return AbandonWriteAsync(data.State == ExtentStateEnum.Pending, data.Id, data.StorageLocation);
        }

        /// <summary>
        /// Commit a completed upload's parts as the object's piece list: a new version of the key (as a write of the whole
        /// object would be) whose pieces are the parts' pieces in order. Returns null, committing nothing, when a part is not
        /// held in a data extent or its checksums do not match its size; the caller then assembles the object by copying.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="parts">Parts in order.</param>
        /// <param name="contentType">Content type, or null.</param>
        /// <param name="tags">Tags, or null.</param>
        /// <param name="etag">The S3 multipart entity tag.</param>
        /// <param name="expiry">Expiry, or null.</param>
        /// <param name="attributes">Object attributes, or null.</param>
        /// <param name="condition">Write condition, or null.</param>
        /// <param name="fileAttributes">File attributes, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write result, or null.</returns>
        internal async Task<ObjectWriteResponse?> CommitPartsAsync(Container container, string key, IReadOnlyList<MultipartPart> parts, string? contentType, Dictionary<string, string>? tags,
            string etag, ObjectExpiry? expiry, ObjectAttributes? attributes, ObjectWriteCondition? condition, PepperX.Core.Models.FileAttributes? fileAttributes, CancellationToken token)
        {
            List<ContentPiece> pieces = new List<ContentPiece>();
            List<Extent> data = new List<Extent>();
            long offset = 0;
            int pieceBytes = container.PieceBytes;
            foreach (MultipartPart part in parts)
            {
                if (part.SizeBytes == 0) continue;
                if (part.ExtentId == null || part.PieceCrc32c == null) return null;
                long expected = (part.SizeBytes + pieceBytes - 1) / pieceBytes;
                if (part.PieceCrc32c.Count != expected) return null;
                for (int i = 0; i < part.PieceCrc32c.Count; i++)
                {
                    long within = (long)i * pieceBytes;
                    long length = Math.Min(pieceBytes, part.SizeBytes - within);
                    pieces.Add(new ContentPiece(offset + within, length, part.ExtentId, within, part.PieceCrc32c[i])
                    {
                        StorageDriver = _Storage.Type,
                        StorageLocation = part.StorageLocation
                    });
                }
                data.Add(new Extent
                {
                    Id = part.ExtentId,
                    ContainerId = container.Id,
                    Key = key,
                    State = ExtentStateEnum.Pending,
                    SizeBytes = part.SizeBytes,
                    Sha256 = part.Sha256,
                    Md5 = part.Md5,
                    StorageDriver = _Storage.Type,
                    StorageLocation = part.StorageLocation
                });
                offset += part.SizeBytes;
            }
            if (pieces.Count == 0) return null;
            if (offset > _StorageSettings.MaxObjectBytes)
                throw new ObjectTooLargeException("Payload exceeds the maximum object size of " + _StorageSettings.MaxObjectBytes + " bytes.");

            ObjectAttributes? normalizedAttributes = ObjectAttributesRules.Normalize(attributes, _StorageSettings.MaxUserMetadataBytes);
            ObjectAttributesRules.RequireLayoutMatches(normalizedAttributes, offset);
            if (fileAttributes != null) ValidatePosix(fileAttributes.ApplyTo(PosixAttributes.Defaults), nameof(fileAttributes));
            DateTime? expiresUtc = await ResolveExpiryAsync(container, key, expiry ?? ObjectExpiry.Default, token).ConfigureAwait(false);
            DateTime now = DateTime.UtcNow;
            Extent row = new Extent
            {
                ContainerId = container.Id,
                Key = key,
                State = ExtentStateEnum.Active,
                SizeBytes = offset,
                Sha256 = String.Empty,
                ContentType = contentType,
                StorageDriver = _Storage.Type,
                StorageLocation = String.Empty,
                ValueType = ValueTypeEnum.String,
                Labels = new List<string>(),
                Tags = tags ?? new Dictionary<string, string>(),
                ExpiresUtc = expiresUtc,
                Attributes = normalizedAttributes,
                Posix = DefaultPosix(container),
                Manifested = true,
                CreatedUtc = now,
                LastUpdateUtc = now,
                ContentForm = ContentFormEnum.Pieces,
                CommitPieces = pieces,
                CommitDataExtents = data,
                Etag = etag,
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
            PieceListCommitted?.Invoke(row.ObjectId);
            return BuildResponse(row, result.Replaced);
        }

        #endregion
    }
}
