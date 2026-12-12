namespace PepperX.Server.Api.S3
{
    using System;
    using System.Collections.Specialized;
    using System.IO;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.S3;
    using S3ServerLibrary;
    using S3ServerLibrary.S3Objects;

    /// <summary>
    /// Flexible checksums on the S3 listener (S10 in <c>S3_IMPROVEMENTS_PLAN.md</c>): which checksum a single-request
    /// upload carries (an <c>x-amz-checksum-&lt;algorithm&gt;</c> header, or a trailer named by <c>x-amz-trailer</c>), the
    /// node's default when it carries none (D6, <c>S3.DefaultChecksumAlgorithm</c>), the <c>CopyObject</c> algorithm
    /// (<c>x-amz-checksum-algorithm</c>), and the headers that report a stored checksum (<c>PutObject</c>, and
    /// <c>GetObject</c> and <c>HeadObject</c> with <c>x-amz-checksum-mode: ENABLED</c>). Holds no state; thread-safe.
    /// </summary>
    public static class S3FlexibleChecksum
    {
        #region Public-Members

        /// <summary>
        /// The header that names the algorithm the SDK used: <c>x-amz-sdk-checksum-algorithm</c>.
        /// </summary>
        public const string SdkAlgorithmHeader = "x-amz-sdk-checksum-algorithm";

        /// <summary>
        /// The <c>CopyObject</c> (and <c>CreateMultipartUpload</c>) header that names an algorithm:
        /// <c>x-amz-checksum-algorithm</c>.
        /// </summary>
        public const string AlgorithmHeader = "x-amz-checksum-algorithm";

        /// <summary>
        /// The header that reports a checksum's type: <c>x-amz-checksum-type</c> (<c>FULL_OBJECT</c> or
        /// <c>COMPOSITE</c>).
        /// </summary>
        public const string TypeHeader = "x-amz-checksum-type";

        /// <summary>
        /// The request header that asks <c>GetObject</c> and <c>HeadObject</c> for the stored checksum:
        /// <c>x-amz-checksum-mode</c>, value <c>ENABLED</c>.
        /// </summary>
        public const string ModeHeader = "x-amz-checksum-mode";

        #endregion

        #region Public-Methods

        /// <summary>
        /// The checksum an upload carries, checked for form before the body is read. With none, the node's default
        /// (<paramref name="defaultAlgorithm"/>), computed and stored with nothing to compare; null when that is
        /// <see cref="S3ChecksumAlgorithmEnum.None"/>.
        /// </summary>
        /// <param name="headers">Request headers.</param>
        /// <param name="payload">The body as <c>S3ProtocolHandler.RequestPayload</c> returns it: an
        /// <see cref="AwsChunkedStream"/> for an <c>aws-chunked</c> body, whose trailer carries a trailing checksum.</param>
        /// <param name="defaultAlgorithm">The algorithm to compute when the upload carries no checksum.</param>
        /// <returns>The checksum to verify and store, or null for none.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <exception cref="InvalidChecksumException">The request names more than one checksum, a malformed value, a
        /// trailer without an <c>aws-chunked</c> body, or an <c>x-amz-sdk-checksum-algorithm</c> that names no algorithm,
        /// another algorithm, or one with no value.</exception>
        public static S3PayloadChecksum? FromRequest(NameValueCollection headers, Stream payload, S3ChecksumAlgorithmEnum defaultAlgorithm)
        {
            ArgumentNullException.ThrowIfNull(headers);
            ArgumentNullException.ThrowIfNull(payload);

            S3ChecksumAlgorithmEnum headerAlgorithm = S3ChecksumAlgorithmEnum.None;
            string? headerValue = null;
            int count = 0;
            foreach (S3ChecksumAlgorithmEnum algorithm in S3ChecksumAlgorithm.All)
            {
                string? value = headers[S3ChecksumAlgorithm.HeaderName(algorithm)];
                if (value == null) continue;
                count++;
                headerAlgorithm = algorithm;
                headerValue = value;
            }

            S3ChecksumAlgorithmEnum trailerAlgorithm = S3ChecksumAlgorithmEnum.None;
            string? trailer = headers[S3PayloadMode.TrailerHeader];
            if (!String.IsNullOrWhiteSpace(trailer))
            {
                foreach (string name in trailer.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    S3ChecksumAlgorithmEnum named;
                    if (!S3ChecksumAlgorithm.TryParseHeaderName(name, out named)) continue;
                    count++;
                    trailerAlgorithm = named;
                }
            }

            if (count > 1) throw new InvalidChecksumException("Expecting a single x-amz-checksum- header. Multiple checksum Types are not allowed.");

            S3ChecksumAlgorithmEnum sent = headerAlgorithm != S3ChecksumAlgorithmEnum.None ? headerAlgorithm : trailerAlgorithm;
            string? sdk = headers[SdkAlgorithmHeader];
            if (sdk != null)
            {
                S3ChecksumAlgorithmEnum sdkAlgorithm;
                if (!S3ChecksumAlgorithm.TryParse(sdk, out sdkAlgorithm)) throw new InvalidChecksumException("Value for " + SdkAlgorithmHeader + " header is invalid.");
                if (sent == S3ChecksumAlgorithmEnum.None) throw new InvalidChecksumException(SdkAlgorithmHeader + " specified, but no corresponding x-amz-checksum-* or x-amz-trailer headers were found.");
                if (sdkAlgorithm != sent) throw new InvalidChecksumException("Value for " + SdkAlgorithmHeader + " header is invalid.");
            }

            if (headerAlgorithm != S3ChecksumAlgorithmEnum.None) return S3PayloadChecksum.FromHeader(headerAlgorithm, headerValue);

            if (trailerAlgorithm != S3ChecksumAlgorithmEnum.None)
            {
                AwsChunkedStream? decoder = payload as AwsChunkedStream;
                if (decoder == null) throw new InvalidChecksumException("x-amz-trailer names a checksum, but the body is not aws-chunked with a trailer (x-amz-content-sha256: STREAMING-UNSIGNED-PAYLOAD-TRAILER or STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER).");
                return S3PayloadChecksum.FromTrailer(trailerAlgorithm, decoder);
            }

            return defaultAlgorithm == S3ChecksumAlgorithmEnum.None ? null : S3PayloadChecksum.Compute(defaultAlgorithm);
        }

        /// <summary>
        /// The algorithm a <c>CopyObject</c> names in <c>x-amz-checksum-algorithm</c>, or
        /// <see cref="S3ChecksumAlgorithmEnum.None"/> when it names none.
        /// </summary>
        /// <param name="headers">Request headers.</param>
        /// <returns>The algorithm, or <see cref="S3ChecksumAlgorithmEnum.None"/>.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="headers"/> is null.</exception>
        /// <exception cref="InvalidChecksumException">The header names no algorithm.</exception>
        public static S3ChecksumAlgorithmEnum CopyAlgorithm(NameValueCollection headers)
        {
            ArgumentNullException.ThrowIfNull(headers);
            string? value = headers[AlgorithmHeader];
            if (value == null) return S3ChecksumAlgorithmEnum.None;
            S3ChecksumAlgorithmEnum algorithm;
            if (!S3ChecksumAlgorithm.TryParse(value, out algorithm)) throw new InvalidChecksumException("Value for " + AlgorithmHeader + " header is invalid.");
            return algorithm;
        }

        /// <summary>
        /// Whether a request asks for the stored checksum: <c>x-amz-checksum-mode: ENABLED</c>, without regard to case.
        /// </summary>
        /// <param name="headers">Request headers.</param>
        /// <returns>True when enabled.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="headers"/> is null.</exception>
        public static bool ModeEnabled(NameValueCollection headers)
        {
            ArgumentNullException.ThrowIfNull(headers);
            return String.Equals(headers[ModeHeader]?.Trim(), "ENABLED", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Set <c>x-amz-checksum-&lt;algorithm&gt;</c> and <c>x-amz-checksum-type</c> on a response from stored
        /// attributes. Does nothing when there is no stored checksum value.
        /// </summary>
        /// <param name="headers">Response headers, changed in place.</param>
        /// <param name="attributes">Stored attributes, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="headers"/> is null.</exception>
        public static void AddToResponse(NameValueCollection headers, ObjectAttributes? attributes)
        {
            ArgumentNullException.ThrowIfNull(headers);
            if (attributes == null || !attributes.ChecksumAlgorithm.HasValue || String.IsNullOrEmpty(attributes.ChecksumValue)) return;
            headers.Set(S3ChecksumAlgorithm.HeaderName(S3ChecksumAlgorithm.FromStored(attributes.ChecksumAlgorithm.Value)), attributes.ChecksumValue);
            headers.Set(TypeHeader, TypeName(attributes.ChecksumType ?? ChecksumTypeEnum.FullObject));
        }

        /// <summary>
        /// Report the stored checksum on a <c>GetObject</c> or <c>HeadObject</c> response when the request asks for it
        /// (<see cref="ModeEnabled"/>) and reads the whole object. A ranged read reports none, as Amazon S3 does.
        /// </summary>
        /// <param name="ctx">The request.</param>
        /// <param name="attributes">Stored attributes, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="ctx"/> is null.</exception>
        public static void AddIfRequested(S3Context ctx, ObjectAttributes? attributes)
        {
            ArgumentNullException.ThrowIfNull(ctx);
            if (!ModeEnabled(ctx.Http.Request.Headers)) return;
            AddToResponse(ctx.Response.Headers, attributes);
        }

        /// <summary>
        /// Set a stored checksum on a <c>CopyObject</c> result (<c>ChecksumCRC32</c> and the others, and
        /// <c>ChecksumType</c>).
        /// </summary>
        /// <param name="result">The result, changed in place.</param>
        /// <param name="attributes">The copy's attributes, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="result"/> is null.</exception>
        public static void AddToCopyResult(CopyObjectResult result, ObjectAttributes? attributes)
        {
            ArgumentNullException.ThrowIfNull(result);
            if (attributes == null || !attributes.ChecksumAlgorithm.HasValue || String.IsNullOrEmpty(attributes.ChecksumValue)) return;
            string value = attributes.ChecksumValue;
            switch (attributes.ChecksumAlgorithm.Value)
            {
                case PepperX.Core.Enums.ChecksumAlgorithmEnum.Crc32: result.ChecksumCRC32 = value; break;
                case PepperX.Core.Enums.ChecksumAlgorithmEnum.Crc32c: result.ChecksumCRC32C = value; break;
                case PepperX.Core.Enums.ChecksumAlgorithmEnum.Crc64Nvme: result.ChecksumCRC64NVME = value; break;
                case PepperX.Core.Enums.ChecksumAlgorithmEnum.Sha1: result.ChecksumSHA1 = value; break;
                case PepperX.Core.Enums.ChecksumAlgorithmEnum.Sha256: result.ChecksumSHA256 = value; break;
                default: return;
            }

            result.ChecksumType = TypeName(attributes.ChecksumType ?? ChecksumTypeEnum.FullObject);
        }

        /// <summary>
        /// The wire name of a checksum type: <c>FULL_OBJECT</c> or <c>COMPOSITE</c>.
        /// </summary>
        /// <param name="type">The type.</param>
        /// <returns>The wire name.</returns>
        public static string TypeName(ChecksumTypeEnum type)
        {
            return type == ChecksumTypeEnum.Composite ? "COMPOSITE" : "FULL_OBJECT";
        }

        #endregion
    }
}
