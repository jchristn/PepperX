namespace PepperX.Core.Exceptions
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// Thrown by <see cref="PepperX.Core.S3.AwsChunkedStream"/> when an <c>aws-chunked</c> request body breaks the
    /// framing: a chunk size that is not hexadecimal, an over-long chunk header, or a chunk not followed by CRLF.
    /// Maps to HTTP 400.
    /// </summary>
    public class AwsChunkedFormatException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="message">What is wrong with the framing.</param>
        /// <param name="inner">Optional inner exception.</param>
        public AwsChunkedFormatException(string message, Exception? inner = null)
            : base(ApiErrorEnum.BadRequest, 400, message, inner)
        {
        }

        #endregion
    }
}
