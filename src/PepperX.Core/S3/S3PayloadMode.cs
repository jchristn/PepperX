namespace PepperX.Core.S3
{
    using System;

    /// <summary>
    /// The upload modes an S3 client chooses with <c>x-amz-content-sha256</c>, and what the node and Warden do with each.
    /// Current SDKs (AWSSDK.S3 v4, boto3 1.36 and later, the AWS SDK for JavaScript v3, the AWS CLI v2) send a CRC
    /// checksum by default, in a header for a small body and in an <c>aws-chunked</c> trailer for a streamed one.
    /// <list type="table">
    /// <listheader><term>x-amz-content-sha256</term><description>Body, and what PepperX does</description></listheader>
    /// <item><term>absent, or a SHA-256 hex digest</term><description>Plain. With authentication on, S3Server reads the
    /// whole body to check the hash in the signature.</description></item>
    /// <item><term><c>UNSIGNED-PAYLOAD</c></term><description>Plain, streamed, not covered by the
    /// signature.</description></item>
    /// <item><term><c>STREAMING-AWS4-HMAC-SHA256-PAYLOAD</c></term><description><c>aws-chunked</c>, decoded while
    /// streaming. The seed signature is checked; chunk signatures are not (S19).</description></item>
    /// <item><term><c>STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER</c></term><description><c>aws-chunked</c> with a
    /// trailer (AWSSDK.S3 v4 over HTTP); the trailer is read and exposed (<see cref="AwsChunkedStream.Trailers"/>).
    /// </description></item>
    /// <item><term><c>STREAMING-UNSIGNED-PAYLOAD-TRAILER</c></term><description><c>aws-chunked</c> with a trailer, chunks
    /// unsigned (every SDK over HTTPS, and <c>aws s3 cp</c> over HTTP too).</description></item>
    /// <item><term><c>STREAMING-AWS4-ECDSA-P256-SHA256-PAYLOAD</c>, <c>-TRAILER</c></term><description>Signature
    /// Version 4A: refused with <c>501 NotImplemented</c>.</description></item>
    /// <item><term>any other <c>STREAMING-</c> value</term><description>Refused with
    /// <c>400 InvalidArgument</c>.</description></item>
    /// </list>
    /// Every <c>STREAMING-</c> mode carries <c>x-amz-decoded-content-length</c>, the length of the decoded payload; a
    /// body whose decoded length differs is refused with <c>400 IncompleteBody</c>. Thread-safe (stateless).
    /// </summary>
    public static class S3PayloadMode
    {
        /// <summary>
        /// The header that names the mode.
        /// </summary>
        public const string ContentSha256Header = "x-amz-content-sha256";

        /// <summary>
        /// The header that carries a streamed body's decoded length.
        /// </summary>
        public const string DecodedContentLengthHeader = "x-amz-decoded-content-length";

        /// <summary>
        /// The header that names the trailer fields a streamed body ends with (comma-separated).
        /// </summary>
        public const string TrailerHeader = "x-amz-trailer";

        /// <summary>
        /// The prefix every streaming mode starts with.
        /// </summary>
        public const string StreamingPrefix = "STREAMING-";

        /// <summary>
        /// Signature Version 4A streaming, without a trailer.
        /// </summary>
        public const string StreamingEcdsaPayload = "STREAMING-AWS4-ECDSA-P256-SHA256-PAYLOAD";

        /// <summary>
        /// Signature Version 4A streaming, with a trailer.
        /// </summary>
        public const string StreamingEcdsaPayloadTrailer = "STREAMING-AWS4-ECDSA-P256-SHA256-PAYLOAD-TRAILER";

        /// <summary>
        /// Classify an <c>x-amz-content-sha256</c> value. The streaming values are matched exactly, as Amazon S3 and the
        /// signature check do.
        /// </summary>
        /// <param name="contentSha256">The header value, or null.</param>
        /// <returns>The mode.</returns>
        public static S3PayloadModeEnum Parse(string? contentSha256)
        {
            if (String.IsNullOrEmpty(contentSha256)) return S3PayloadModeEnum.Signed;
            if (String.Equals(contentSha256, SigV4.UnsignedPayload, StringComparison.Ordinal)) return S3PayloadModeEnum.Unsigned;
            if (String.Equals(contentSha256, SigV4.StreamingPayload, StringComparison.Ordinal)) return S3PayloadModeEnum.StreamingSigned;
            if (String.Equals(contentSha256, SigV4.StreamingPayloadTrailer, StringComparison.Ordinal)) return S3PayloadModeEnum.StreamingSignedTrailer;
            if (String.Equals(contentSha256, SigV4.StreamingUnsignedPayloadTrailer, StringComparison.Ordinal)) return S3PayloadModeEnum.StreamingUnsignedTrailer;
            if (String.Equals(contentSha256, StreamingEcdsaPayload, StringComparison.Ordinal)
                || String.Equals(contentSha256, StreamingEcdsaPayloadTrailer, StringComparison.Ordinal))
            {
                return S3PayloadModeEnum.StreamingSigV4a;
            }

            if (contentSha256.StartsWith(StreamingPrefix, StringComparison.OrdinalIgnoreCase)) return S3PayloadModeEnum.StreamingUnknown;
            return SigV4.IsHexSha256(contentSha256) ? S3PayloadModeEnum.Signed : S3PayloadModeEnum.Invalid;
        }

        /// <summary>
        /// Whether a mode's body is <c>aws-chunked</c> framed (every <c>STREAMING-</c> value, including the ones PepperX
        /// refuses).
        /// </summary>
        /// <param name="mode">Mode.</param>
        /// <returns>True for a streaming mode.</returns>
        public static bool IsStreaming(S3PayloadModeEnum mode)
        {
            return mode == S3PayloadModeEnum.StreamingSigned
                || mode == S3PayloadModeEnum.StreamingSignedTrailer
                || mode == S3PayloadModeEnum.StreamingUnsignedTrailer
                || mode == S3PayloadModeEnum.StreamingSigV4a
                || mode == S3PayloadModeEnum.StreamingUnknown;
        }

        /// <summary>
        /// Whether PepperX accepts a streaming mode (Signature Version 4 with HMAC-SHA256, signed or not).
        /// </summary>
        /// <param name="mode">Mode.</param>
        /// <returns>True for the three supported streaming modes.</returns>
        public static bool IsSupportedStreaming(S3PayloadModeEnum mode)
        {
            return mode == S3PayloadModeEnum.StreamingSigned
                || mode == S3PayloadModeEnum.StreamingSignedTrailer
                || mode == S3PayloadModeEnum.StreamingUnsignedTrailer;
        }

        /// <summary>
        /// Whether a mode's body ends with a trailer after its terminal chunk.
        /// </summary>
        /// <param name="mode">Mode.</param>
        /// <returns>True for the two trailer modes.</returns>
        public static bool HasTrailer(S3PayloadModeEnum mode)
        {
            return mode == S3PayloadModeEnum.StreamingSignedTrailer || mode == S3PayloadModeEnum.StreamingUnsignedTrailer;
        }

        /// <summary>
        /// Parse <c>x-amz-decoded-content-length</c>.
        /// </summary>
        /// <param name="value">The header value, or null.</param>
        /// <param name="length">The decoded length, or null when the header is absent.</param>
        /// <returns>False when the header is present but not a non-negative decimal integer.</returns>
        public static bool TryParseDecodedContentLength(string? value, out long? length)
        {
            length = null;
            if (value == null) return true;
            string trimmed = value.Trim();
            if (trimmed.Length == 0 || trimmed.Length > 19) return false;
            foreach (char c in trimmed)
            {
                if (c < '0' || c > '9') return false;
            }

            long parsed;
            if (!Int64.TryParse(trimmed, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out parsed)) return false;
            length = parsed;
            return true;
        }
    }
}
