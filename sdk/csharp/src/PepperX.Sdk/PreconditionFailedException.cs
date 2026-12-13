namespace PepperX.Sdk
{
    using PepperX.Sdk.Models;

    /// <summary>
    /// Thrown when a condition did not hold (412): a REST read's <c>If-Match</c> or <c>If-Unmodified-Since</c>
    /// (<see cref="ObjectReadOptions"/>), or a write's <c>If-None-Match: *</c> or <c>If-Match</c>
    /// (<see cref="WriteObjectRequest.IfNoneMatch"/>, <see cref="WriteObjectRequest.IfMatch"/>), in which case nothing was
    /// written. Catchable as <see cref="PepperXException"/> with <see cref="ApiErrorEnum.PreconditionFailed"/>.
    /// </summary>
    public class PreconditionFailedException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="message">Human-readable message.</param>
        /// <param name="body">Raw response body, when available.</param>
        public PreconditionFailedException(int statusCode, string message, string? body = null)
            : base(ApiErrorEnum.PreconditionFailed, statusCode, message, body)
        {
        }

        #endregion
    }
}
