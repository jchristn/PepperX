namespace PepperX.Sdk
{
    using PepperX.Sdk.Models;

    /// <summary>
    /// Thrown when a Memory-mode node has reached its memory limit and nothing can be evicted (REST 507). Free
    /// memory by deleting keys, raise the limit, or choose an eviction policy.
    /// </summary>
    public class InsufficientStorageException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="message">Human-readable message.</param>
        /// <param name="body">Raw response body, when available.</param>
        public InsufficientStorageException(int statusCode, string message, string? body = null)
            : base(ApiErrorEnum.InsufficientStorage, statusCode, message, body)
        {
        }

        #endregion
    }
}
