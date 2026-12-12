namespace PepperX.Core.Exceptions
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// Thrown when the MD5 of a request body differs from the digest its <c>Content-MD5</c> header names. Raised when the
    /// body ends, before the object, part, or configuration it carries is committed, so a refused request leaves nothing
    /// behind. Maps to HTTP 400 and the S3 code <c>BadDigest</c>.
    /// </summary>
    public class ContentDigestMismatchException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="message">Description of the mismatch.</param>
        /// <param name="inner">Optional inner exception.</param>
        public ContentDigestMismatchException(string message, Exception? inner = null)
            : base(ApiErrorEnum.BadRequest, 400, message, inner)
        {
        }

        #endregion
    }
}
