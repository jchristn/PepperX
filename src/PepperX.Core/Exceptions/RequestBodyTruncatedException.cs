namespace PepperX.Core.Exceptions
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// Thrown when a request body sent with HTTP <c>Transfer-Encoding: chunked</c> ends, or breaks its framing, before
    /// its last (zero-length) chunk. The body read so far is incomplete and must not be committed. Maps to HTTP 400 and
    /// the S3 code <c>IncompleteBody</c>.
    /// </summary>
    public class RequestBodyTruncatedException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="message">What went wrong.</param>
        /// <param name="inner">Optional inner exception.</param>
        public RequestBodyTruncatedException(string message, Exception? inner = null)
            : base(ApiErrorEnum.BadRequest, 400, message, inner)
        {
        }

        #endregion
    }
}
