namespace PepperX.Sdk
{
    using System;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Thrown when the controller's write-back buffer is full (503). Retry after <see cref="RetryAfter"/>; writes are
    /// draining to storage.
    /// </summary>
    public class WriteBufferFullException : PepperXException
    {
        #region Public-Members

        /// <summary>
        /// How long to wait before retrying, from the response's <c>Retry-After</c> header; null when the answer carried
        /// none (a WebSocket error, for example).
        /// </summary>
        public TimeSpan? RetryAfter { get; internal set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="message">Human-readable message.</param>
        /// <param name="body">Raw response body, when available.</param>
        public WriteBufferFullException(int statusCode, string message, string? body = null)
            : base(ApiErrorEnum.WriteBufferFull, statusCode, message, body)
        {
        }

        #endregion
    }
}
