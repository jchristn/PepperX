namespace PepperX.Sdk
{
    using PepperX.Sdk.Models;

    /// <summary>
    /// Thrown when a conditional write (<see cref="WriteObjectRequest.IfMatch"/> or
    /// <see cref="WriteObjectRequest.IfNoneMatch"/>) lost a race (409): its condition held when the server checked it, but
    /// another write or delete of the key committed before this one did, so nothing was written. Read the key again and
    /// retry. A 409 from an unconditional write, or from <see cref="WriteObjectRequest.NoOverwrite"/>, stays a plain
    /// <see cref="PepperXException"/> with <see cref="ApiErrorEnum.Conflict"/>.
    /// </summary>
    public class ConditionalWriteConflictException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="message">Human-readable message.</param>
        /// <param name="body">Raw response body, when available.</param>
        public ConditionalWriteConflictException(int statusCode, string message, string? body = null)
            : base(ApiErrorEnum.Conflict, statusCode, message, body)
        {
        }

        #endregion
    }
}
