namespace PepperX.Warden.Server.DataPlane.S3
{
    using System;
    using System.Collections.Specialized;
    using System.Diagnostics;
    using PepperX.Core.S3;
    using PepperX.Warden.Core.Telemetry;

    /// <summary>
    /// The S25 outcome counters for one S3 request through Warden (<c>warden_s3_*</c>, the node's
    /// <c>pepperx.s3.*</c> counters seen from the proxy): what the request asked for, noted when it is classified, and
    /// what the answer said, recorded when Warden answers it or the node's answer comes back. Labels come from
    /// <see cref="S3TelemetryLabels"/>, so the node and Warden use the same words. Warden does not verify bodies, so the
    /// checksum verdict is the node's, read from its answer, and nothing is counted for chunk signatures (S19.3).
    /// </summary>
    public sealed class S3OutcomeTelemetry
    {
        #region Public-Members

        /// <summary>
        /// Who refused a header: Warden, before forwarding.
        /// </summary>
        public const string RefusedByWarden = "warden";

        /// <summary>
        /// Who refused a header: the node, in a forwarded answer.
        /// </summary>
        public const string RefusedByNode = "node";

        /// <summary>
        /// Operation name, or null.
        /// </summary>
        public string? Operation { get; }

        /// <summary>
        /// The request carries a condition.
        /// </summary>
        public bool Conditional { get; }

        /// <summary>
        /// The algorithm label of the checksum an upload sent, or null.
        /// </summary>
        public string? ChecksumAlgorithm { get; }

        /// <summary>
        /// How the request authenticated.
        /// </summary>
        public string Auth { get; }

        #endregion

        #region Private-Members

        private readonly string? _AclRefusalFamily;
        private readonly string? _NotImplementedFamily;

        #endregion

        #region Constructors-and-Factories

        private S3OutcomeTelemetry(string? operation, bool conditional, string? checksumAlgorithm, string auth, string? aclRefusalFamily, string? notImplementedFamily)
        {
            Operation = operation;
            Conditional = conditional;
            ChecksumAlgorithm = checksumAlgorithm;
            Auth = auth;
            _AclRefusalFamily = aclRefusalFamily;
            _NotImplementedFamily = notImplementedFamily;
        }

        /// <summary>
        /// Note what a classified request asks for.
        /// </summary>
        /// <param name="headers">Request headers.</param>
        /// <param name="query">Raw query string, or null.</param>
        /// <param name="operation">Operation name, or null.</param>
        /// <returns>The notes.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="headers"/> is null.</exception>
        public static S3OutcomeTelemetry From(NameValueCollection headers, string? query, string? operation)
        {
            ArgumentNullException.ThrowIfNull(headers);
            Func<string, string?> header = name => headers.Get(name);
            bool upload = operation == "PutObject" || operation == "UploadPart";
            string? algorithm = upload ? S3TelemetryLabels.RequestChecksumAlgorithm(header) : null;

            // The node refuses ACL headers (S16) and AES256 when it does not attest (S15) after Warden forwards them.
            string? acl = null;
            string? notImplemented = null;
            if (operation == "PutObject" || operation == "CopyObject" || operation == "CreateMultipartUpload" || operation == "CreateBucket")
            {
                acl = S3TelemetryLabels.ForwardedRefusalFamily(operation, header, S3ErrorCodes.AccessControlListNotSupported);
                notImplemented = S3TelemetryLabels.ForwardedRefusalFamily(operation, header, S3ErrorCodes.NotImplemented);
            }

            return new S3OutcomeTelemetry(operation, S3TelemetryLabels.IsConditional(header), algorithm, S3TelemetryLabels.Authentication(operation, headers.Get("Authorization"), query), acl, notImplemented);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Record a request Warden answered itself (a refusal, a denial, <c>ListBuckets</c>).
        /// </summary>
        /// <param name="statusCode">Status code.</param>
        public void RecordAnswer(int statusCode)
        {
            WardenTelemetry.RecordS3Request(Operation, S3TelemetryLabels.StatusClass(statusCode), Auth);
        }

        /// <summary>
        /// Record a header Warden refused before forwarding.
        /// </summary>
        /// <param name="header">The refused header or form field.</param>
        public void RecordRefusedHeader(string? header)
        {
            WardenTelemetry.RecordS3RefusedHeader(Operation, S3TelemetryLabels.HeaderFamily(header), RefusedByWarden);
        }

        /// <summary>
        /// Record a forwarded answer, and tag the current span with the conditional and checksum outcomes.
        /// </summary>
        /// <param name="statusCode">The node's status code.</param>
        /// <param name="errorCode">The S3 error code of the node's error body, or null.</param>
        public void RecordForwarded(int statusCode, string? errorCode)
        {
            WardenTelemetry.RecordS3Request(Operation, S3TelemetryLabels.StatusClass(statusCode), Auth);
            Activity? span = Activity.Current;
            if (Conditional)
            {
                string outcome = S3TelemetryLabels.ConditionalOutcome(statusCode, errorCode);
                WardenTelemetry.RecordS3Conditional(Operation, outcome);
                span?.SetTag("warden.s3.condition", outcome);
            }

            if (ChecksumAlgorithm != null)
            {
                string? outcome = S3TelemetryLabels.ChecksumOutcome(statusCode, errorCode);
                if (outcome != null)
                {
                    WardenTelemetry.RecordS3Checksum(Operation, ChecksumAlgorithm, outcome);
                    span?.SetTag("warden.s3.checksum.algorithm", ChecksumAlgorithm);
                    span?.SetTag("warden.s3.checksum.outcome", outcome);
                }
            }

            string? family = null;
            if (errorCode == S3ErrorCodes.AccessControlListNotSupported) family = _AclRefusalFamily;
            else if (errorCode == S3ErrorCodes.NotImplemented) family = _NotImplementedFamily;
            if (family != null) WardenTelemetry.RecordS3RefusedHeader(Operation, family, RefusedByNode);
        }

        #endregion
    }
}
