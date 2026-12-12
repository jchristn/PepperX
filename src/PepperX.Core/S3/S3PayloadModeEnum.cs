namespace PepperX.Core.S3
{
    /// <summary>
    /// How an S3 request carries its body, from its <c>x-amz-content-sha256</c> header (<see cref="S3PayloadMode"/>).
    /// </summary>
    public enum S3PayloadModeEnum
    {
        /// <summary>
        /// No header, or a SHA-256 hex digest: the body is sent as is and its hash is part of the signature.
        /// </summary>
        Signed,

        /// <summary>
        /// <c>UNSIGNED-PAYLOAD</c>: the body is sent as is and not covered by the signature.
        /// </summary>
        Unsigned,

        /// <summary>
        /// <c>STREAMING-AWS4-HMAC-SHA256-PAYLOAD</c>: <c>aws-chunked</c>, each chunk signed, no trailer.
        /// </summary>
        StreamingSigned,

        /// <summary>
        /// <c>STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER</c>: <c>aws-chunked</c>, each chunk signed, then a signed
        /// trailer (a checksum).
        /// </summary>
        StreamingSignedTrailer,

        /// <summary>
        /// <c>STREAMING-UNSIGNED-PAYLOAD-TRAILER</c>: <c>aws-chunked</c>, chunks not signed, then an unsigned trailer.
        /// </summary>
        StreamingUnsignedTrailer,

        /// <summary>
        /// <c>STREAMING-AWS4-ECDSA-P256-SHA256-PAYLOAD</c> or <c>-TRAILER</c>: Signature Version 4A, which PepperX does
        /// not support.
        /// </summary>
        StreamingSigV4a,

        /// <summary>
        /// Any other <c>STREAMING-</c> value. Not a mode Amazon S3 defines.
        /// </summary>
        StreamingUnknown,

        /// <summary>
        /// Any other value: neither a SHA-256 hex digest nor a mode Amazon S3 defines.
        /// </summary>
        Invalid
    }
}
