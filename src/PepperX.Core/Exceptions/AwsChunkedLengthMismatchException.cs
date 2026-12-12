namespace PepperX.Core.Exceptions
{
    /// <summary>
    /// Thrown by <see cref="PepperX.Core.S3.AwsChunkedStream"/> when an <c>aws-chunked</c> request body decodes to a
    /// length other than its <c>x-amz-decoded-content-length</c> header declares. The payload must not be committed. Maps
    /// to HTTP 400 and the S3 code <c>IncompleteBody</c>, as Amazon S3 answers.
    /// </summary>
    public class AwsChunkedLengthMismatchException : AwsChunkedFormatException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="message">The decoded and declared lengths.</param>
        public AwsChunkedLengthMismatchException(string message)
            : base(message)
        {
        }

        #endregion
    }
}
