namespace PepperX.Core.Exceptions
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// Thrown when a request's <c>Content-MD5</c> header is not the base64 encoding of a 16-byte MD5 digest. Raised
    /// before any of the body is read, so nothing is written. Maps to HTTP 400 and the S3 code <c>InvalidDigest</c>.
    /// </summary>
    public class InvalidContentDigestException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="message">What is wrong with the header.</param>
        /// <param name="inner">Optional inner exception.</param>
        public InvalidContentDigestException(string message, Exception? inner = null)
            : base(ApiErrorEnum.BadRequest, 400, message, inner)
        {
        }

        #endregion
    }
}
