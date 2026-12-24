namespace PepperX.Server.Api.S3
{
    using System;
    using System.IO;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.S3;
    using PepperX.Core.Services;
    using S3ServerLibrary;
    using S3ServerLibrary.S3Objects;

    /// <summary>
    /// Part-aware reads (S14): <c>GetObject?partNumber=N</c> and <c>HeadObject?partNumber=N</c>, a branch of the
    /// <c>Object.Read</c> and <c>Object.Exists</c> callbacks taken when S3Server reports
    /// <see cref="S3Request.RequestedPartNumber"/>. The callback names the part's offset
    /// (<see cref="S3Object.ContentRangeStart"/>), the object's size (<see cref="S3Object.TotalSize"/>), and for a multipart
    /// object its part count (<see cref="S3Object.PartsCount"/>), and S3Server answers <c>206</c> with
    /// <c>Content-Range</c> and <c>x-amz-mp-parts-count</c> (<c>200</c> for an empty part, which no range can describe).
    /// S3Server has already refused a <c>partNumber</c> that is not a number from 1 to 10,000 (<c>400 InvalidArgument</c>)
    /// and one sent with a <c>Range</c> header (<c>400 InvalidRequest</c>); a part past the last is
    /// <c>416 InvalidPartNumber</c> from here.
    /// </summary>
    public sealed partial class S3ProtocolHandler
    {
        #region Private-Members

        private const int PartReadAttempts = 3;

        #endregion

        #region Private-Methods-Part-Reads

        /// <summary>
        /// The part a <c>GetObject</c> (or, with <paramref name="head"/>, a <c>HeadObject</c>) with <c>partNumber</c> asks
        /// for. For a HEAD, or an empty part, the result has no data stream. Exceptions are mapped to S3 errors.
        /// </summary>
        private async Task<S3Object> PartObjectAsync(S3Context ctx, int partNumber, bool head)
        {
            string bucket = ctx.Request.Bucket;
            string key = ctx.Request.Key;
            try
            {
                string? versionId = S3VersioningHandler.RequestedVersionId(ctx);

                for (int attempt = 1; ; attempt++)
                {
                    PepperX.Core.Models.ObjectMetadata meta;
                    if (versionId != null)
                    {
                        meta = await _Versioning.RequireVersionAsync(ctx, bucket, key, versionId).ConfigureAwait(false);
                        S3VersioningHandler.AddVersionHeader(ctx, meta.VersionId, true);
                    }
                    else
                    {
                        PepperX.Core.Models.ObjectMetadata? current = await _Reads.ReadMetadataAsync(bucket, key, ctx.Http.Token).ConfigureAwait(false);
                        if (current == null) throw await _Versioning.NotFoundAsync(ctx, bucket, key).ConfigureAwait(false);
                        meta = current;
                        S3VersioningHandler.AddVersionHeader(ctx, meta.VersionId, false);
                    }

                    // S12: the conditions compare the whole object's ETag and write time, before the part is resolved
                    // (412 before 416, as for a range).
                    S3Preconditions conditions = S3ConditionalRead.FromRequest(ctx);
                    if (meta.ValueType != ValueTypeEnum.String)
                    {
                        // A structured value is one part: its rendered envelope.
                        StructuredValueRead value = versionId != null
                            ? await ReadStructuredVersionAsync(ctx, bucket, key, versionId).ConfigureAwait(false)
                            : await ReadStructuredAsync(ctx).ConfigureAwait(false);
                        S3ConditionalRead.Require(ctx, conditions, value.Md5 ?? String.Empty, meta.CreatedUtc);
                        byte[] body = value.Body!;
                        S3PartRange envelopePart = S3PartNumber.Resolve(null, body.LongLength, partNumber) ?? throw InvalidPartNumber(1);
                        AddExpiryHeader(ctx, value.ExpiresUtc);
                        AddValueTypeHeader(ctx, value.ValueType);
                        return PartObject(key, envelopePart, value.Md5 ?? String.Empty, meta.CreatedUtc, PepperX.Core.Constants.ValueEnvelopeContentType, head ? null : new MemoryStream(body, false));
                    }

                    string etag = ResolveEtag(meta.Etag, meta.Md5, meta.Sha256);
                    S3ConditionalRead.Require(ctx, conditions, etag, meta.CreatedUtc);
                    S3PartRange part = S3PartNumber.Resolve(meta.Attributes?.PartSizes, meta.SizeBytes, partNumber)
                        ?? throw InvalidPartNumber(Math.Max(1, S3PartNumber.PartsCount(meta.Attributes?.PartSizes, meta.SizeBytes)));
                    string contentType = meta.ContentType ?? "application/octet-stream";

                    if (head || part.Length == 0)
                    {
                        AddPartObjectHeaders(ctx, meta.ExpiresUtc, meta.Attributes, part);
                        return PartObject(key, part, etag, meta.CreatedUtc, contentType, null);
                    }

                    // The part's bytes come from the version the metadata named. A current read checks that the extent it
                    // opened is that one: an overwrite between the two reads has another layout, so the read starts over.
                    ObjectReadHandle? handle = versionId != null
                        ? await _Reads.ReadVersionAsync(bucket, key, versionId, part.Start, part.Length, ctx.Http.Token).ConfigureAwait(false)
                        : await _Reads.ReadAsync(bucket, key, part.Start, part.Length, ctx.Http.Token).ConfigureAwait(false);
                    if (handle == null)
                    {
                        if (versionId != null) throw new S3Exception(new Error(ErrorCode.NoSuchVersion, S3KeyRules.XmlSafe(key), versionId));
                        if (attempt < PartReadAttempts) continue;
                        throw await _Versioning.NotFoundAsync(ctx, bucket, key).ConfigureAwait(false);
                    }

                    if (!String.IsNullOrEmpty(meta.ExtentId) && !String.Equals(handle.Extent.Id, meta.ExtentId, StringComparison.Ordinal))
                    {
                        await handle.DisposeAsync().ConfigureAwait(false);
                        if (attempt < PartReadAttempts) continue;
                        throw new S3Exception(new Error(ErrorCode.SlowDown, S3KeyRules.XmlSafe(key)));
                    }

                    AddValueTypeHeader(ctx, ValueTypeEnum.String);
                    S3Object streamed = StreamedObject(ctx, handle, key, part.TotalSize, reportChecksum: false);
                    // The handle opened the version the metadata named (checked above). The metadata carries the part layout the
                    // part was resolved from; a piece list's row from the read path may not.
                    AddPartChecksum(ctx, meta.Attributes ?? handle.Extent.Attributes, part);
                    return PartObject(key, part, etag, meta.CreatedUtc, contentType, streamed.Data);
                }
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex, key);
            }
        }

        /// <summary>
        /// <see cref="PartObjectAsync"/> for a <c>HeadObject</c>.
        /// </summary>
        private async Task<S3ServerLibrary.S3Objects.ObjectMetadata> PartMetadataAsync(S3Context ctx, int partNumber)
        {
            S3Object part = await PartObjectAsync(ctx, partNumber, true).ConfigureAwait(false);
            S3ServerLibrary.S3Objects.ObjectMetadata head = new S3ServerLibrary.S3Objects.ObjectMetadata(part.Key, part.LastModified, part.ETag, part.Size, _Owner);
            head.ContentType = part.ContentType;
            head.ContentRangeStart = part.ContentRangeStart;
            head.TotalSize = part.TotalSize;
            head.PartsCount = part.PartsCount;
            return head;
        }

        private static S3Object PartObject(string key, S3PartRange part, string etag, DateTime lastModifiedUtc, string contentType, Stream? data)
        {
            S3Object result = new S3Object();
            result.Key = key;
            result.ETag = "\"" + etag + "\"";
            result.LastModified = DateTime.SpecifyKind(lastModifiedUtc, DateTimeKind.Utc);
            result.ContentType = contentType;
            result.Size = part.Length;
            result.ContentRangeStart = part.Start;
            result.TotalSize = part.TotalSize;
            result.PartsCount = part.PartsCount > 0 ? part.PartsCount : null;
            result.Data = data ?? Stream.Null;
            return result;
        }

        private static S3Exception InvalidPartNumber(int actualCount)
        {
            // S3Server fills PartNumberRequested from the request.
            Error error = new Error(ErrorCode.InvalidPartNumber);
            error.ActualPartCount = actualCount;
            return new S3Exception(error);
        }

        private static void AddPartObjectHeaders(S3Context ctx, DateTime? expiresUtc, ObjectAttributes? attributes, S3PartRange part)
        {
            AddExpiryHeader(ctx, expiresUtc);
            AddValueTypeHeader(ctx, ValueTypeEnum.String);
            S3ObjectHeaders.AddToResponse(ctx.Response.Headers, attributes);
            AddPartChecksum(ctx, attributes, part);
        }

        /// <summary>
        /// The stored checksum for a part read with <c>x-amz-checksum-mode: ENABLED</c>: a single-part object's
        /// <c>partNumber=1</c> is the whole object, so it reports the object's checksum. A part of a multipart object
        /// reports that part's own checksum (S11.4: <see cref="ObjectAttributes.PartChecksums"/>, in the object's
        /// algorithm) with <c>x-amz-checksum-type: COMPOSITE</c> when the object's checksum is <c>COMPOSITE</c>. A part
        /// of a <c>FULL_OBJECT</c> object, or of an upload that had no checksum algorithm, reports no checksum and no type
        /// (Amazon S3, probe MPC-6).
        /// </summary>
        private static void AddPartChecksum(S3Context ctx, ObjectAttributes? attributes, S3PartRange part)
        {
            if (part.PartsCount == 0)
            {
                S3FlexibleChecksum.AddIfRequested(ctx, attributes);
                return;
            }

            if (!S3FlexibleChecksum.ModeEnabled(ctx.Http.Request.Headers)) return;
            if (attributes == null || !attributes.ChecksumAlgorithm.HasValue || attributes.PartChecksums == null) return;
            if ((attributes.ChecksumType ?? ChecksumTypeEnum.FullObject) != ChecksumTypeEnum.Composite) return;
            int index = part.PartNumber - 1;
            if (index < 0 || index >= attributes.PartChecksums.Count) return;
            S3ChecksumAlgorithmEnum algorithm = S3ChecksumAlgorithm.FromStored(attributes.ChecksumAlgorithm.Value);
            ctx.Response.Headers.Set(S3ChecksumAlgorithm.HeaderName(algorithm), attributes.PartChecksums[index]);
            ctx.Response.Headers.Set(S3FlexibleChecksum.TypeHeader, S3FlexibleChecksum.TypeName(ChecksumTypeEnum.Composite));
        }

        #endregion
    }
}
