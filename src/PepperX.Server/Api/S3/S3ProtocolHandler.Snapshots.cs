namespace PepperX.Server.Api.S3
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.S3;
    using PepperX.Core.Services;
    using S3ServerLibrary;
    using S3ServerLibrary.S3Objects;

    /// <summary>
    /// Snapshot reads over S3 (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN4.2): GetObject, HeadObject, ListObjects, and ListObjectsV2 with the
    /// <c>x-pepperx-snapshot</c> header or the <c>snapshot</c> query parameter read the named snapshot of the bucket instead of
    /// its live objects. Any other operation that names a snapshot is <c>405 MethodNotAllowed</c>: a snapshot is read-only.
    /// </summary>
    public sealed partial class S3ProtocolHandler
    {
        #region Public-Members

        /// <summary>
        /// The snapshot service, or null when snapshots are not available (requests that name a snapshot are then refused).
        /// </summary>
        public SnapshotService? Snapshots { get; set; } = null;

        #endregion

        #region Internal-Members

        /// <summary>
        /// The request header that names a snapshot.
        /// </summary>
        internal const string SnapshotHeader = "x-pepperx-snapshot";

        /// <summary>
        /// The query parameter that names a snapshot.
        /// </summary>
        internal const string SnapshotQuery = "snapshot";

        #endregion

        #region Private-Methods

        /// <summary>
        /// The snapshot a request names (header first, then query), or null.
        /// </summary>
        private static string? RequestedSnapshot(S3Context ctx)
        {
            string? header = ctx.Http.Request.Headers?[SnapshotHeader];
            if (!String.IsNullOrWhiteSpace(header)) return header.Trim();
            string? query = ctx.Request.RetrieveQueryValue(SnapshotQuery);
            return String.IsNullOrWhiteSpace(query) ? null : query.Trim();
        }

        /// <summary>
        /// Refuse an operation other than a read that names a snapshot.
        /// </summary>
        private static void RefuseSnapshotWrite(S3Context ctx, string? operation)
        {
            string? snapshot = RequestedSnapshot(ctx);
            if (snapshot == null) return;
            if (operation == null)
            {
                // A request with no query string: classify it here.
                S3RequestLevelEnum level = String.IsNullOrEmpty(ctx.Request.Bucket)
                    ? S3RequestLevelEnum.Service
                    : (String.IsNullOrEmpty(ctx.Request.Key) ? S3RequestLevelEnum.Bucket : S3RequestLevelEnum.Object);
                bool copySource = !String.IsNullOrWhiteSpace(ctx.Request.RetrieveHeaderValue("x-amz-copy-source"));
                operation = S3Operations.Match(ctx.Http.Request.Method.ToString(), level, new Dictionary<string, string>(), copySource).Operation;
            }
            if (operation == "GetObject" || operation == "HeadObject" || operation == "ListObjects" || operation == "ListObjectsV2" || operation == "HeadBucket") return;
            Error refused = new Error(ErrorCode.MethodNotAllowed, S3KeyRules.XmlSafe(ctx.Request.Key ?? ctx.Request.Bucket));
            refused.Message = "Snapshot '" + S3KeyRules.XmlSafe(snapshot) + "' is read-only, and " + (operation ?? "this operation") + " does not read from snapshots. Leave out the " + SnapshotHeader + " header (or the ?" + SnapshotQuery + "= parameter) to use the live bucket.";
            throw new S3Exception(refused);
        }

        private async Task<bool> SnapshotExistsAsync(S3Context ctx, string snapshotName)
        {
            try
            {
                Snapshot snapshot = await RequireSnapshots().ReadReadyAsync(ctx.Request.Bucket, snapshotName, ctx.Http.Token).ConfigureAwait(false);
                ctx.Response.Headers.Add(SnapshotHeader, snapshot.Id);
                return true;
            }
            catch (PepperX.Core.Exceptions.PepperXException ex) when (ex.ErrorType == ApiErrorEnum.SnapshotNotFound)
            {
                return false;
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex);
            }
        }

        private SnapshotService RequireSnapshots()
        {
            return Snapshots ?? throw new PepperX.Core.Exceptions.PepperXException(ApiErrorEnum.NotSupportedInMode, 409, "Snapshots are not available on this node.");
        }

        private async Task<(Snapshot Snapshot, BackupObjectRecord Record)> SnapshotRecordAsync(S3Context ctx, string snapshotName)
        {
            SnapshotService snapshots = RequireSnapshots();
            string? versionId = S3VersioningHandler.RequestedVersionId(ctx);
            if (ctx.Request.RequestedPartNumber != null)
            {
                Error partError = new Error(ErrorCode.InvalidArgument, S3KeyRules.XmlSafe(ctx.Request.Key));
                partError.Message = "partNumber cannot be combined with a snapshot read; a snapshot holds whole objects.";
                throw new S3Exception(partError);
            }
            Snapshot snapshot = await snapshots.ReadReadyAsync(ctx.Request.Bucket, snapshotName, ctx.Http.Token).ConfigureAwait(false);
            BackupObjectRecord? found = await snapshots.ReadEntryAsync(snapshot, ctx.Request.Key, versionId, ctx.Http.Token).ConfigureAwait(false);
            ctx.Response.Headers.Add(SnapshotHeader, snapshot.Id);
            if (found == null)
            {
                throw new S3Exception(versionId != null ? new Error(ErrorCode.NoSuchVersion, S3KeyRules.XmlSafe(ctx.Request.Key), versionId) : new Error(ErrorCode.NoSuchKey, S3KeyRules.XmlSafe(ctx.Request.Key)));
            }
            BackupObjectRecord record = found;
            if (record.IsDeleteMarker)
            {
                ctx.Response.Headers.Add("x-amz-delete-marker", "true");
                throw new S3Exception(new Error(ErrorCode.MethodNotAllowed, S3KeyRules.XmlSafe(ctx.Request.Key), versionId));
            }
            if (!String.IsNullOrEmpty(record.VersionId)) S3VersioningHandler.AddVersionHeader(ctx, record.VersionId, versionId != null);
            return (snapshot, record);
        }

        private async Task<S3Object> SnapshotObjectReadAsync(S3Context ctx, string snapshotName, bool ranged)
        {
            try
            {
                SnapshotService snapshots = RequireSnapshots();
                (Snapshot _, BackupObjectRecord record) = await SnapshotRecordAsync(ctx, snapshotName).ConfigureAwait(false);
                long? suffix = ranged ? ctx.Request.RangeSuffixLength : null;
                long? rangeStart = ranged ? ctx.Request.RangeStart : null;
                S3Preconditions conditions = S3ConditionalRead.FromRequest(ctx);
                AddExpiryHeader(ctx, record.ExpiresUtc);

                if (record.ValueType != ValueTypeEnum.String)
                {
                    StructuredValueRead value = await snapshots.RenderValueAsync(record, 0, null, ctx.Http.Token).ConfigureAwait(false);
                    S3ConditionalRead.Require(ctx, conditions, value.Md5 ?? String.Empty, record.CreatedUtc);
                    return EnvelopeObject(ctx, value, rangeStart, ranged ? ctx.Request.RangeEnd : null, suffix, record.CreatedUtc);
                }

                S3ConditionalRead.Require(ctx, conditions, ResolveEtag(record.Etag, record.Md5, record.Sha256), record.CreatedUtc);
                AddValueTypeHeader(ctx, ValueTypeEnum.String);
                S3ObjectHeaders.AddToResponse(ctx.Response.Headers, record.Attributes);
                long total = record.SizeBytes;
                long? offset = null;
                long? count = null;
                if (rangeStart.HasValue || suffix.HasValue)
                {
                    long start = suffix.HasValue ? SuffixStart(ctx, total, suffix.Value) : rangeStart!.Value;
                    long end = suffix.HasValue ? total - 1 : ctx.Request.RangeEnd ?? (total - 1);
                    if (end > total - 1) end = total - 1;
                    if (start < 0 || start >= total || start > end) throw new S3Exception(new Error(ErrorCode.InvalidRange, ctx.Request.Key));
                    offset = start;
                    count = end - start + 1;
                }

                // The stored checksum describes the whole object, so a ranged read reports none, as a live read does.
                if (!offset.HasValue) S3FlexibleChecksum.AddIfRequested(ctx, record.Attributes);
                ObjectReadHandle handle = await snapshots.OpenStringAsync(record, offset, count, ctx.Http.Token).ConfigureAwait(false);
                return new S3Object
                {
                    Key = ctx.Request.Key,
                    ContentType = record.ContentType ?? "application/octet-stream",
                    ETag = "\"" + ResolveEtag(record.Etag, record.Md5, record.Sha256) + "\"",
                    LastModified = record.CreatedUtc,
                    Size = handle.Payload.Length,
                    TotalSize = offset.HasValue ? total : null,
                    Data = new ObjectReadStream(handle)
                };
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex, ctx.Request.Key);
            }
        }

        private async Task<S3ServerLibrary.S3Objects.ObjectMetadata> SnapshotObjectExistsAsync(S3Context ctx, string snapshotName)
        {
            try
            {
                SnapshotService snapshots = RequireSnapshots();
                (Snapshot _, BackupObjectRecord record) = await SnapshotRecordAsync(ctx, snapshotName).ConfigureAwait(false);
                S3Preconditions conditions = S3ConditionalRead.FromRequest(ctx);
                AddExpiryHeader(ctx, record.ExpiresUtc);
                AddValueTypeHeader(ctx, record.ValueType);
                if (record.ValueType != ValueTypeEnum.String)
                {
                    StructuredValueRead value = await snapshots.RenderValueAsync(record, 0, null, ctx.Http.Token).ConfigureAwait(false);
                    S3ConditionalRead.Require(ctx, conditions, value.Md5 ?? String.Empty, record.CreatedUtc);
                    S3ServerLibrary.S3Objects.ObjectMetadata head = new S3ServerLibrary.S3Objects.ObjectMetadata(record.Key, record.CreatedUtc, "\"" + value.Md5 + "\"", value.Body!.LongLength, _Owner);
                    head.ContentType = PepperX.Core.Constants.ValueEnvelopeContentType;
                    return head;
                }
                string etag = ResolveEtag(record.Etag, record.Md5, record.Sha256);
                S3ConditionalRead.Require(ctx, conditions, etag, record.CreatedUtc);
                S3ObjectHeaders.AddToResponse(ctx.Response.Headers, record.Attributes);
                S3FlexibleChecksum.AddIfRequested(ctx, record.Attributes);
                S3ServerLibrary.S3Objects.ObjectMetadata stringHead = new S3ServerLibrary.S3Objects.ObjectMetadata(record.Key, record.CreatedUtc, "\"" + etag + "\"", record.SizeBytes, _Owner);
                stringHead.ContentType = record.ContentType ?? "application/octet-stream";
                return stringHead;
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex, ctx.Request.Key);
            }
        }

        /// <summary>
        /// One page of a listing's source: the bucket's live objects, or a snapshot's.
        /// </summary>
        private async Task<(List<PepperX.Core.Models.ObjectMetadata> Objects, bool End)> ListingPageAsync(S3Context ctx, Snapshot? snapshot, PepperX.Core.Enumeration.EnumerationQuery query)
        {
            if (snapshot == null)
            {
                PepperX.Core.Enumeration.EnumerationResult<PepperX.Core.Models.ObjectMetadata> page = await _Search.EnumerateContainerAsync(ctx.Request.Bucket, query, ctx.Http.Token).ConfigureAwait(false);
                return (page.Objects, page.EndOfResults);
            }

            (List<BackupObjectRecord> records, bool end) = await RequireSnapshots().ListCurrentAsync(snapshot, query.Prefix, query.KeyAfter, query.KeyAtOrAfter, query.MaxResults, ctx.Http.Token).ConfigureAwait(false);
            List<PepperX.Core.Models.ObjectMetadata> objects = new List<PepperX.Core.Models.ObjectMetadata>(records.Count);
            foreach (BackupObjectRecord r in records)
            {
                objects.Add(new PepperX.Core.Models.ObjectMetadata
                {
                    Key = r.Key,
                    CreatedUtc = r.CreatedUtc,
                    Etag = r.Etag,
                    Md5 = r.Md5,
                    Sha256 = r.Sha256,
                    ValueType = r.ValueType,
                    SizeBytes = r.SizeBytes,
                    MemberBytes = r.MemberBytes
                });
            }
            return (objects, end);
        }

        #endregion
    }
}
