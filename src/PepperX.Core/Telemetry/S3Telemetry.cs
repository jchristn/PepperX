namespace PepperX.Core.Telemetry
{
    using System;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;

    /// <summary>
    /// S3 outcome instruments (S25 in <c>S3_IMPROVEMENTS_PLAN.md</c>), on <see cref="PepperXTelemetry.Meter"/>. Recorded
    /// once per request after its response is sent, so they count every request the S3 listener answers, refusals made
    /// before any operation runs included (<c>pepperx.s3.operations</c> counts only operation callbacks):
    /// <list type="bullet">
    /// <item><c>pepperx.s3.requests</c> (counter; <c>pepperx.operation</c>, <c>pepperx.status_class</c>, <c>pepperx.s3.auth</c>)</item>
    /// <item><c>pepperx.s3.conditional_requests</c> (counter; <c>pepperx.operation</c>, <c>pepperx.outcome</c>)</item>
    /// <item><c>pepperx.s3.checksums</c> (counter; <c>pepperx.operation</c>, <c>pepperx.s3.algorithm</c>, <c>pepperx.outcome</c>)</item>
    /// <item><c>pepperx.s3.chunk_signatures</c> (counter; <c>pepperx.operation</c>, <c>pepperx.outcome</c>)</item>
    /// <item><c>pepperx.s3.refused_headers</c> (counter; <c>pepperx.operation</c>, <c>pepperx.s3.header_family</c>)</item>
    /// <item><c>pepperx.s3.bytes.sent</c> and <c>pepperx.s3.bytes.received</c> (By, counters; <c>pepperx.operation</c>)</item>
    /// </list>
    /// Every label comes from a fixed vocabulary (<see cref="PepperX.Core.S3.S3TelemetryLabels"/> and the operation names);
    /// no bucket, key, or client is a label. Recording never throws. Safe from any thread.
    /// </summary>
    public static class S3Telemetry
    {
        #region Public-Members

        /// <summary>Operation tag.</summary>
        public const string TagOperation = "pepperx.operation";

        /// <summary>Status class tag: <c>success</c>, <c>not_modified</c>, <c>client_error</c>, <c>server_error</c>.</summary>
        public const string TagStatusClass = "pepperx.status_class";

        /// <summary>Authentication tag: <c>signed</c>, <c>presigned</c>, <c>post_policy</c>, <c>anonymous</c>.</summary>
        public const string TagAuth = "pepperx.s3.auth";

        /// <summary>Outcome tag.</summary>
        public const string TagOutcome = "pepperx.outcome";

        /// <summary>Checksum algorithm tag.</summary>
        public const string TagAlgorithm = "pepperx.s3.algorithm";

        /// <summary>Refused header family tag.</summary>
        public const string TagHeaderFamily = "pepperx.s3.header_family";

        #endregion

        #region Private-Members

        private static readonly Counter<long> _Requests = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.s3.requests", "{request}", "S3 requests answered, by operation, status class (304 is its own class), and how they authenticated.");
        private static readonly Counter<long> _Conditional = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.s3.conditional_requests", "{request}", "S3 requests carrying If-Match, If-None-Match, If-Modified-Since, If-Unmodified-Since, or a copy-source condition, by outcome.");
        private static readonly Counter<long> _Checksums = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.s3.checksums", "{request}", "S3 upload checksums (flexible checksums and Content-MD5) by algorithm and outcome.");
        private static readonly Counter<long> _ChunkSignatures = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.s3.chunk_signatures", "{request}", "Signed streaming uploads whose chunk and trailer signatures were checked, by outcome.");
        private static readonly Counter<long> _RefusedHeaders = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.s3.refused_headers", "{request}", "S3 requests refused for a header PepperX cannot honor, by header family.");
        private static readonly Counter<long> _BytesSent = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.s3.bytes.sent", "By", "S3 response body bytes sent, by operation (GetObject streams count here).");
        private static readonly Counter<long> _BytesReceived = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.s3.bytes.received", "By", "S3 request body bytes received, by operation.");

        #endregion

        #region Public-Methods

        /// <summary>
        /// Count an answered request.
        /// </summary>
        /// <param name="operation">Operation name.</param>
        /// <param name="statusClass">Status class label.</param>
        /// <param name="auth">Authentication label.</param>
        public static void RecordRequest(string operation, string statusClass, string auth)
        {
            Add(_Requests, 1, new TagList { { TagOperation, operation }, { TagStatusClass, statusClass }, { TagAuth, auth } });
        }

        /// <summary>
        /// Count a conditional request's outcome.
        /// </summary>
        /// <param name="operation">Operation name.</param>
        /// <param name="outcome">Conditional outcome label.</param>
        public static void RecordConditional(string operation, string outcome)
        {
            Add(_Conditional, 1, new TagList { { TagOperation, operation }, { TagOutcome, outcome } });
        }

        /// <summary>
        /// Count an upload checksum's outcome.
        /// </summary>
        /// <param name="operation">Operation name.</param>
        /// <param name="algorithm">Algorithm label.</param>
        /// <param name="outcome">Checksum outcome label.</param>
        public static void RecordChecksum(string operation, string algorithm, string outcome)
        {
            Add(_Checksums, 1, new TagList { { TagOperation, operation }, { TagAlgorithm, algorithm }, { TagOutcome, outcome } });
        }

        /// <summary>
        /// Count a signed streaming upload whose chunk signatures were checked.
        /// </summary>
        /// <param name="operation">Operation name.</param>
        /// <param name="outcome"><c>verified</c> or <c>failed</c>.</param>
        public static void RecordChunkSignature(string operation, string outcome)
        {
            Add(_ChunkSignatures, 1, new TagList { { TagOperation, operation }, { TagOutcome, outcome } });
        }

        /// <summary>
        /// Count a request refused for a header.
        /// </summary>
        /// <param name="operation">Operation name.</param>
        /// <param name="family">Header family label.</param>
        public static void RecordRefusedHeader(string operation, string family)
        {
            Add(_RefusedHeaders, 1, new TagList { { TagOperation, operation }, { TagHeaderFamily, family } });
        }

        /// <summary>
        /// Count body bytes. Zero or less is ignored.
        /// </summary>
        /// <param name="operation">Operation name.</param>
        /// <param name="received">Request body bytes.</param>
        /// <param name="sent">Response body bytes.</param>
        public static void RecordBytes(string operation, long received, long sent)
        {
            TagList tags = new TagList { { TagOperation, operation } };
            if (received > 0) Add(_BytesReceived, received, tags);
            if (sent > 0) Add(_BytesSent, sent, tags);
        }

        #endregion

        #region Private-Methods

        private static void Add(Counter<long> counter, long value, TagList tags)
        {
            try
            {
                counter.Add(value, tags);
            }
            catch (Exception)
            {
            }
        }

        #endregion
    }
}
