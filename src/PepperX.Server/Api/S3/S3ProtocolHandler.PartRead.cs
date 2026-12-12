namespace PepperX.Server.Api.S3
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.S3;
    using PepperX.Core.Services;
    using S3ServerLibrary;
    using S3ServerLibrary.S3Objects;
    using WatsonWebserver.Core;

    /// <summary>
    /// Part-aware reads (S14): <c>GetObject?partNumber=N</c> and <c>HeadObject?partNumber=N</c>.
    /// </summary>
    /// <remarks>
    /// S3Server 8.1.5 cannot express Amazon S3's part response: <c>S3Request.PartNumber</c> defaults to 1, so an absent
    /// <c>partNumber</c> and <c>partNumber=1</c> look the same to a callback; <c>Object.Read</c> always answers
    /// <c>200</c> and <c>Object.Exists</c> answers <c>206</c> only for a <c>Range</c> header; there is no
    /// <c>InvalidPartNumber</c>; and <c>partNumber</c> with <c>Range</c> is routed to <c>Object.ReadRange</c>. So these
    /// requests are answered here, from the authenticated request handler (after S3Server has checked the signature and
    /// that the value is a number from 1 to 10,000), and instrumented under the same operation names as the
    /// callbacks (<c>ObjectRead</c>, <c>ObjectExists</c>). Once S3Server PX-3 ships (<c>RequestedPartNumber</c>,
    /// <c>ContentRangeStart</c>, <c>TotalSize</c>, <c>PartsCount</c>, <c>ErrorCode.InvalidPartNumber</c>, and the
    /// <c>Range</c> refusal), this becomes a branch of the <c>Object.Read</c> and <c>Object.Exists</c> callbacks.
    /// </remarks>
    public sealed partial class S3ProtocolHandler
    {
        #region Private-Members

        private const string PartsCountHeader = "x-amz-mp-parts-count";
        private const int PartReadAttempts = 3;

        private Func<S3Context, Task<bool>>? _GetObjectPart;
        private Func<S3Context, Task<bool>>? _HeadObjectPart;

        #endregion

        #region Private-Methods-Part-Reads

        private void WirePartReads()
        {
            _GetObjectPart = InstrumentResult("ObjectRead", PartReadAsync);
            _HeadObjectPart = InstrumentResult("ObjectExists", PartReadAsync);
        }

        /// <summary>
        /// Answer a <c>GetObject</c> or <c>HeadObject</c> that carries <c>partNumber</c>. Returns false for any other
        /// request.
        /// </summary>
        private async Task<bool> HandlePartReadAsync(S3Context ctx, string? operation)
        {
            if (operation != "GetObject" && operation != "HeadObject") return false;
            string? raw = ctx.Http.Request.Url?.RawWithQuery;
            int q = String.IsNullOrEmpty(raw) ? -1 : raw.IndexOf('?');
            if (raw == null || q < 0) return false;
            if (!S3PartNumber.TryGetRequested(S3Operations.ParseQuery(raw.Substring(q + 1)), out _)) return false;

            Func<S3Context, Task<bool>>? handler = operation == "GetObject" ? _GetObjectPart : _HeadObjectPart;
            if (handler == null) return false;
            return await handler(ctx).ConfigureAwait(false);
        }

        private async Task<bool> PartReadAsync(S3Context ctx)
        {
            string bucket = ctx.Request.Bucket;
            string key = ctx.Request.Key;
            bool head = ctx.Http.Request.Method == HttpMethod.HEAD;
            try
            {
                int partNumber = RequestedPart(ctx);

                // Amazon S3 refuses partNumber with a Range header before it looks at the object.
                if (!String.IsNullOrEmpty(ctx.Http.Request.Headers?.Get("Range")))
                {
                    Error conflict = new Error(ErrorCode.InvalidRequest, S3KeyRules.XmlSafe(key));
                    conflict.Message = S3PartNumber.RangeConflictMessage;
                    throw new S3Exception(conflict);
                }

                S3ResponseOverrides overrides = S3ResponseOverrides.Parse(ctx.Http.Request.Url?.RawWithQuery, key);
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
                        S3PartRange envelopePart = S3PartNumber.Resolve(null, body.LongLength, partNumber) ?? throw InvalidPartNumber(partNumber, 1);
                        AddExpiryHeader(ctx, value.ExpiresUtc);
                        AddValueTypeHeader(ctx, value.ValueType);
                        await SendPartAsync(ctx, envelopePart, value.Md5 ?? String.Empty, meta.CreatedUtc, PepperX.Core.Constants.ValueEnvelopeContentType, overrides, head, head ? null : new MemoryStream(body, false)).ConfigureAwait(false);
                        return true;
                    }

                    string etag = ResolveEtag(meta.Etag, meta.Md5, meta.Sha256);
                    S3ConditionalRead.Require(ctx, conditions, etag, meta.CreatedUtc);
                    S3PartRange part = S3PartNumber.Resolve(meta.Attributes?.PartSizes, meta.SizeBytes, partNumber)
                        ?? throw InvalidPartNumber(partNumber, Math.Max(1, S3PartNumber.PartsCount(meta.Attributes?.PartSizes, meta.SizeBytes)));
                    string contentType = meta.ContentType ?? "application/octet-stream";

                    if (head || part.Length == 0)
                    {
                        AddPartObjectHeaders(ctx, meta.ExpiresUtc, meta.Attributes, part);
                        await SendPartAsync(ctx, part, etag, meta.CreatedUtc, contentType, overrides, head, null).ConfigureAwait(false);
                        return true;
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
                    AddPartChecksum(ctx, handle.Extent.Attributes, part);
                    await SendPartAsync(ctx, part, etag, meta.CreatedUtc, contentType, overrides, false, streamed.Data).ConfigureAwait(false);
                    return true;
                }
            }
            catch (S3CodedException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex, key);
            }
        }

        /// <summary>
        /// The requested part number. S3Server has already refused a value that is not a number from 1 to 10,000 with
        /// <c>400 InvalidArgument</c>; this checks again so nothing here depends on that.
        /// </summary>
        private static int RequestedPart(S3Context ctx)
        {
            string? query = ctx.Http.Request.Url?.RawWithQuery;
            int q = String.IsNullOrEmpty(query) ? -1 : query.IndexOf('?');
            string? raw = null;
            if (query != null && q >= 0) S3PartNumber.TryGetRequested(S3Operations.ParseQuery(query.Substring(q + 1)), out raw);
            if (S3PartNumber.TryParse(raw, out int partNumber)) return partNumber;
            Error error = new Error(ErrorCode.InvalidArgument);
            error.Message = "Part number must be an integer between 1 and 10000, inclusive";
            error.ArgumentName = S3PartNumber.QueryParameter;
            error.ArgumentValue = raw;
            throw new S3Exception(error);
        }

        private static S3CodedException InvalidPartNumber(int requested, int actualCount)
        {
            S3CodedException error = new S3CodedException(416, S3PartNumber.InvalidPartNumberCode, S3PartNumber.InvalidPartNumberMessage);
            error.Elements.Add(new KeyValuePair<string, string>("PartNumberRequested", requested.ToString(CultureInfo.InvariantCulture)));
            error.Elements.Add(new KeyValuePair<string, string>("ActualPartCount", actualCount.ToString(CultureInfo.InvariantCulture)));
            return error;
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
        /// reports none until S11 records part checksums (S11.4).
        /// </summary>
        private static void AddPartChecksum(S3Context ctx, ObjectAttributes? attributes, S3PartRange part)
        {
            if (part.PartsCount == 0) S3FlexibleChecksum.AddIfRequested(ctx, attributes);
        }

        /// <summary>
        /// Send a part: <c>206 Partial Content</c> with <c>Content-Range</c> (<c>200</c> for an empty part, which no
        /// range can describe), the whole object's <c>ETag</c>, and <c>x-amz-mp-parts-count</c> for a multipart object.
        /// The body stream, when given, is disposed however the send ends.
        /// </summary>
        private static async Task SendPartAsync(S3Context ctx, S3PartRange part, string etag, DateTime lastModifiedUtc, string contentType, S3ResponseOverrides overrides, bool head, Stream? body)
        {
            try
            {
                SetResponseHeader(ctx, "ETag", "\"" + etag + "\"");
                SetResponseHeader(ctx, "Last-Modified", DateTime.SpecifyKind(lastModifiedUtc, DateTimeKind.Utc).ToString("r", CultureInfo.InvariantCulture));
                SetResponseHeader(ctx, "x-amz-storage-class", "STANDARD");
                SetResponseHeader(ctx, "Accept-Ranges", "bytes");
                if (part.PartsCount > 0) SetResponseHeader(ctx, PartsCountHeader, part.PartsCount.ToString(CultureInfo.InvariantCulture));

                string? contentRange = part.ContentRange;
                if (contentRange != null) SetResponseHeader(ctx, "Content-Range", contentRange);
                ctx.Response.StatusCode = contentRange != null ? 206 : 200;

                if (!overrides.IsEmpty)
                {
                    overrides.Apply(ctx.Response.Headers);
                    if (overrides.ContentType != null) contentType = overrides.ContentType;
                }
                ctx.Response.ContentType = contentType;
            }
            catch (Exception)
            {
                body?.Dispose();
                throw;
            }

            if (head || body == null)
            {
                body?.Dispose();
                ctx.Response.ContentLength = part.Length;
                await ctx.Response.Send().ConfigureAwait(false);
                return;
            }

            await ctx.Response.Send(part.Length, body).ConfigureAwait(false);
        }

        private static void SetResponseHeader(S3Context ctx, string name, string value)
        {
            if (ctx.Response.Headers.Get(name) != null) ctx.Response.Headers.Remove(name);
            ctx.Response.Headers.Add(name, value);
        }

        #endregion
    }
}
