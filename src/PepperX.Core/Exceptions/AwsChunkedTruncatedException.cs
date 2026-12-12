namespace PepperX.Core.Exceptions
{
    /// <summary>
    /// Thrown by <see cref="PepperX.Core.S3.AwsChunkedStream"/> when an <c>aws-chunked</c> request body ends before its
    /// terminal zero-length chunk: inside a chunk header, inside a chunk's data, or before the CRLF that follows it.
    /// The payload read so far is incomplete and must not be committed. Maps to HTTP 400 and the S3 code
    /// <c>IncompleteBody</c>.
    /// </summary>
    public class AwsChunkedTruncatedException : AwsChunkedFormatException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="message">Where the body ended.</param>
        public AwsChunkedTruncatedException(string message)
            : base(message)
        {
        }

        #endregion
    }
}
