namespace PepperX.Core.Exceptions
{
    /// <summary>
    /// Thrown by <see cref="PepperX.Core.S3.AwsChunkedStream"/> with a <see cref="PepperX.Core.S3.SigV4ChunkVerifier"/>
    /// when a chunk signature or the trailer signature of a signed streaming upload
    /// (<c>STREAMING-AWS4-HMAC-SHA256-PAYLOAD</c>, <c>STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER</c>) is missing or does
    /// not match the chain from the seed signature (S19): a chunk's data, a chunk signature, the trailer, or the trailer
    /// signature was changed after signing. The payload must not be committed. Raised only on the S3 surface, where it
    /// maps to HTTP 403 and the S3 code <c>SignatureDoesNotMatch</c>, as Amazon S3 answers.
    /// </summary>
    public class AwsChunkedSignatureException : AwsChunkedFormatException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="message">Which signature failed.</param>
        public AwsChunkedSignatureException(string message)
            : base(403, message)
        {
        }

        #endregion
    }
}
