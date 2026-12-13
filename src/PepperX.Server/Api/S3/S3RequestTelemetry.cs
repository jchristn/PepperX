namespace PepperX.Server.Api.S3
{
    using System;
    using System.Diagnostics;
    using PepperX.Core.S3;
    using PepperX.Core.Telemetry;
    using S3ServerLibrary;

    /// <summary>
    /// What one S3 request decided about the outcomes S25 counts, gathered where each is decided and recorded once after
    /// the response is sent (<see cref="Record"/>). Kept on <c>ctx.Http.Metadata</c>, which S3Server does not use (the
    /// analytics series rides on <c>ctx.Metadata</c>). One request is handled by one task at a time, so it needs no lock.
    /// </summary>
    internal sealed class S3RequestTelemetry
    {
        #region Internal-Members

        /// <summary>
        /// The instrumented operation that handled the request, or null when none ran (a refusal before the callback).
        /// </summary>
        internal string? Operation;

        /// <summary>
        /// The S3 error code the request ended with, when PepperX raised it (S3Server's own refusals are not seen), or null.
        /// </summary>
        internal string? ErrorCode;

        /// <summary>
        /// The upload's flexible checksum (sent or computed), or null.
        /// </summary>
        internal S3PayloadChecksum? Checksum;

        /// <summary>
        /// The upload's checksum headers were refused before the body was read (<c>InvalidRequest</c>).
        /// </summary>
        internal bool ChecksumRefused;

        /// <summary>
        /// A chunk signature verifier was attached to the body (or a signed streaming body was refused for having no
        /// header signature to chain from).
        /// </summary>
        internal bool ChunkSignaturesChecked;

        /// <summary>
        /// The family of the header the request was refused for, or null.
        /// </summary>
        internal string? RefusedHeaderFamily;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The request's carrier, created on first use.
        /// </summary>
        /// <param name="ctx">Request.</param>
        /// <returns>The carrier.</returns>
        internal static S3RequestTelemetry Of(S3Context ctx)
        {
            if (ctx.Http.Metadata is S3RequestTelemetry existing) return existing;
            S3RequestTelemetry created = new S3RequestTelemetry();
            ctx.Http.Metadata = created;
            return created;
        }

        /// <summary>
        /// The request's carrier, or null when nothing was gathered.
        /// </summary>
        /// <param name="ctx">Request.</param>
        /// <returns>The carrier, or null.</returns>
        internal static S3RequestTelemetry? Find(S3Context ctx)
        {
            return ctx?.Http?.Metadata as S3RequestTelemetry;
        }

        /// <summary>
        /// The operation name of a request no instrumented callback handled (a refusal before the callback, or an
        /// operation S3Server answers itself): the name the callback is instrumented under when there is one, so a refused
        /// <c>CreateMultipartUpload</c> and an accepted one share a name, otherwise the request type.
        /// </summary>
        /// <param name="request">Request, or null.</param>
        /// <param name="unknown">Name for no request.</param>
        /// <returns>Operation name.</returns>
        internal static string OperationName(S3Request? request, string unknown)
        {
            if (request == null) return unknown;
            switch (request.RequestType)
            {
                case S3RequestType.ObjectRead: return request.RequestedPartNumber != null ? "ObjectReadPart" : "ObjectRead";
                case S3RequestType.ObjectExists: return request.RequestedPartNumber != null ? "ObjectExistsPart" : "ObjectExists";
                case S3RequestType.BucketReadTags: return "BucketReadTagging";
                case S3RequestType.BucketWriteTags: return "BucketWriteTagging";
                case S3RequestType.BucketDeleteTags: return "BucketDeleteTagging";
                case S3RequestType.ObjectReadTags: return "ObjectReadTagging";
                case S3RequestType.ObjectWriteTags: return "ObjectWriteTagging";
                case S3RequestType.ObjectDeleteTags: return "ObjectDeleteTagging";
                case S3RequestType.ObjectPost: return "PostObject";
                case S3RequestType.BucketReadVersioning: return "GetBucketVersioning";
                case S3RequestType.BucketWriteVersioning: return "PutBucketVersioning";
                case S3RequestType.BucketReadVersions: return "ListObjectVersions";
                case S3RequestType.BucketReadLifecycle: return "GetBucketLifecycleConfiguration";
                case S3RequestType.BucketWriteLifecycle: return "PutBucketLifecycleConfiguration";
                case S3RequestType.BucketDeleteLifecycle: return "DeleteBucketLifecycle";
                case S3RequestType.BucketReadOwnershipControls: return "GetBucketOwnershipControls";
                case S3RequestType.BucketWriteOwnershipControls: return "PutBucketOwnershipControls";
                case S3RequestType.BucketReadAcl: return "GetBucketAcl";
                case S3RequestType.BucketWriteAcl: return "PutBucketAcl";
                case S3RequestType.ObjectReadAcl: return "GetObjectAcl";
                case S3RequestType.ObjectWriteAcl: return "PutObjectAcl";
                case S3RequestType.ObjectCreateMultipartUpload: return "CreateMultipartUpload";
                case S3RequestType.ObjectUploadPart: return "UploadPart";
                case S3RequestType.ObjectUploadPartCopy: return "UploadPartCopy";
                case S3RequestType.ObjectCompleteMultipartUpload: return "CompleteMultipartUpload";
                case S3RequestType.ObjectAbortMultipartUpload: return "AbortMultipartUpload";
                case S3RequestType.ObjectReadParts: return "ReadParts";
                case S3RequestType.BucketReadMultipartUploads: return "ReadMultipartUploads";
                default: return request.RequestType.ToString();
            }
        }

        /// <summary>
        /// Tag an operation's span with what the operation decided (called as the span ends): the conditional outcome, the
        /// checksum algorithm and outcome, the part number, and the error code.
        /// </summary>
        /// <param name="activity">Span, or null.</param>
        /// <param name="ctx">Request.</param>
        /// <param name="errorCode">The error code the operation ended with, or null.</param>
        /// <param name="notModified">The operation ended with <c>304 Not Modified</c>.</param>
        internal static void Tag(Activity? activity, S3Context ctx, string? errorCode, bool notModified)
        {
            if (activity == null) return;
            try
            {
                if (errorCode != null) activity.SetTag("pepperx.s3.error_code", errorCode);
                if (ctx.Request?.RequestedPartNumber is int part) activity.SetTag("pepperx.s3.part_number", part);
                if (S3TelemetryLabels.IsConditional(name => ctx.Http.Request.Headers[name]))
                {
                    int status = notModified ? 304 : StatusOf(errorCode);
                    activity.SetTag("pepperx.s3.condition", S3TelemetryLabels.ConditionalOutcome(status, errorCode));
                }

                S3RequestTelemetry? carrier = Find(ctx);
                if (carrier?.Checksum != null)
                {
                    activity.SetTag("pepperx.s3.checksum.algorithm", S3TelemetryLabels.Algorithm(carrier.Checksum.Algorithm));
                    if (carrier.Checksum.Outcome != null) activity.SetTag("pepperx.s3.checksum.outcome", carrier.Checksum.Outcome);
                }
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// Record the S25 counters for a request whose response has been sent.
        /// </summary>
        /// <param name="ctx">Request.</param>
        /// <param name="operation">Operation name for the labels.</param>
        /// <param name="errorCode">The error code the request ended with, or null.</param>
        internal static void Record(S3Context ctx, string operation, string? errorCode)
        {
            try
            {
                RecordCore(ctx, operation, errorCode);
            }
            catch (Exception)
            {
                // Telemetry never fails a request.
            }
        }

        #endregion

        #region Private-Methods

        private static void RecordCore(S3Context ctx, string operation, string? errorCode)
        {
            int status = ctx.Http.Response.StatusCode;
            Func<string, string?> header = name => ctx.Http.Request.Headers[name];
            S3RequestTelemetry? carrier = Find(ctx);

            string? query = ctx.Http.Request.Query?.Querystring;
            S3Telemetry.RecordRequest(operation, S3TelemetryLabels.StatusClass(status), S3TelemetryLabels.Authentication(ctx.Request?.RequestType == S3RequestType.ObjectPost ? "PostObject" : null, header("Authorization"), query));
            // A HEAD response names the object's length but sends no body.
            bool head = ctx.Http.Request.Method == WatsonWebserver.Core.HttpMethod.HEAD;
            S3Telemetry.RecordBytes(operation, Math.Max(0, ctx.Http.Request.ContentLength), head ? 0 : Math.Max(0, ctx.Http.Response.ContentLength));

            if (S3TelemetryLabels.IsConditional(header))
            {
                S3Telemetry.RecordConditional(operation, S3TelemetryLabels.ConditionalOutcome(status, errorCode));
            }

            if (carrier != null && carrier.RefusedHeaderFamily != null)
            {
                S3Telemetry.RecordRefusedHeader(operation, carrier.RefusedHeaderFamily);
            }

            // Flexible checksum: the outcome the end of the body decided; a refusal of its headers is invalid.
            bool checksumMismatch = false;
            if (carrier?.Checksum != null && carrier.Checksum.Outcome != null)
            {
                S3Telemetry.RecordChecksum(operation, S3TelemetryLabels.Algorithm(carrier.Checksum.Algorithm), carrier.Checksum.Outcome);
                checksumMismatch = carrier.Checksum.Outcome == S3TelemetryLabels.ChecksumMismatch;
            }
            else if (carrier != null && carrier.ChecksumRefused)
            {
                S3Telemetry.RecordChecksum(operation, S3TelemetryLabels.RequestChecksumAlgorithm(header) ?? "none", S3TelemetryLabels.ChecksumInvalid);
            }

            // Content-MD5, from the answer: S3Server and PepperX both verify it before or as the body is read.
            if (!String.IsNullOrEmpty(header("Content-MD5")))
            {
                string? md5 = null;
                if (status < 400) md5 = S3TelemetryLabels.ChecksumVerified;
                else if (errorCode == "BadDigest" && !checksumMismatch) md5 = S3TelemetryLabels.ChecksumMismatch;
                else if (errorCode == "InvalidDigest") md5 = S3TelemetryLabels.ChecksumInvalid;
                if (md5 != null) S3Telemetry.RecordChecksum(operation, S3TelemetryLabels.AlgorithmMd5, md5);
            }

            if (carrier != null && carrier.ChunkSignaturesChecked)
            {
                if (String.Equals(errorCode, S3ErrorCodes.SignatureDoesNotMatch, StringComparison.Ordinal)) S3Telemetry.RecordChunkSignature(operation, S3TelemetryLabels.SignatureFailed);
                else if (status < 400) S3Telemetry.RecordChunkSignature(operation, S3TelemetryLabels.SignatureVerified);
            }
        }

        private static int StatusOf(string? errorCode)
        {
            if (errorCode == null) return 200;
            if (errorCode == S3ErrorCodes.PreconditionFailed) return 412;
            if (errorCode == "ConditionalRequestConflict") return 409;
            return 400;
        }

        #endregion
    }
}
