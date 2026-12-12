namespace PepperX.Core.Exceptions
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// Thrown when an upload's flexible checksum request is malformed: a checksum value that is not base64 of the
    /// algorithm's digest length, more than one checksum, an <c>x-amz-sdk-checksum-algorithm</c> that names no algorithm
    /// or another one than the checksum sent, or a trailer that <c>x-amz-trailer</c> names but the body does not carry.
    /// Maps to HTTP 400 and the S3 code <c>InvalidRequest</c>, with the message as the reason.
    /// </summary>
    public class InvalidChecksumException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="message">What is wrong with the request.</param>
        /// <param name="inner">Optional inner exception.</param>
        public InvalidChecksumException(string message, Exception? inner = null)
            : base(ApiErrorEnum.BadRequest, 400, message, inner)
        {
        }

        #endregion
    }
}
