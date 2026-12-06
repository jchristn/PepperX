namespace PepperX.Core.Analytics
{
    using System;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Status class mapping shared by every protocol (M25.2): HTTP status below 400 is success, 400 to 499 a
    /// client error, 500 and up a server error; WebSockets and MCP use the status code of the
    /// <see cref="PepperXException"/> they map, and any other exception is a server error; RESP error replies
    /// are client errors except <c>-OOM</c> and replies built from an unexpected exception.
    /// </summary>
    public static class AnalyticsStatusClassMapper
    {
        #region Public-Methods

        /// <summary>
        /// Status class of an HTTP status code (REST, S3). <c>503 SlowDown</c> and <c>507</c> are server errors;
        /// a <c>404</c> is a client error. Codes below 400 (including informational codes) are success.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <returns>Status class.</returns>
        public static AnalyticsStatusClassEnum FromHttpStatus(int statusCode)
        {
            if (statusCode >= 500) return AnalyticsStatusClassEnum.ServerError;
            if (statusCode >= 400) return AnalyticsStatusClassEnum.ClientError;
            return AnalyticsStatusClassEnum.Success;
        }

        /// <summary>
        /// Status class of a WebSocket or MCP operation's outcome: success with no exception, the mapped status
        /// code of a <see cref="PepperXException"/>, and server error for any other exception (cancellation
        /// included).
        /// </summary>
        /// <param name="exception">Exception the handler ended with, or null.</param>
        /// <returns>Status class.</returns>
        public static AnalyticsStatusClassEnum FromException(Exception? exception)
        {
            if (exception is null) return AnalyticsStatusClassEnum.Success;
            if (exception is PepperXException pepperx)
            {
                AnalyticsStatusClassEnum mapped = FromHttpStatus(pepperx.StatusCode);
                return mapped == AnalyticsStatusClassEnum.Success ? AnalyticsStatusClassEnum.ServerError : mapped;
            }
            return AnalyticsStatusClassEnum.ServerError;
        }

        /// <summary>
        /// Status class of a RESP reply. Nil and every non-error reply are success; <c>-OOM</c> and error replies
        /// built from an unexpected (non-<see cref="PepperXException"/>) exception are server errors; every other
        /// error reply is a client error.
        /// </summary>
        /// <param name="isError">The reply is an error reply.</param>
        /// <param name="errorKind">First word of the error reply (such as <c>WRONGTYPE</c> or <c>OOM</c>), or null.</param>
        /// <param name="fromUnexpectedException">The error reply was built from a caught exception that is not a <see cref="PepperXException"/>.</param>
        /// <returns>Status class.</returns>
        public static AnalyticsStatusClassEnum FromRespReply(bool isError, string? errorKind, bool fromUnexpectedException)
        {
            if (!isError) return AnalyticsStatusClassEnum.Success;
            if (fromUnexpectedException) return AnalyticsStatusClassEnum.ServerError;
            if (errorKind is not null && String.Equals(errorKind, "OOM", StringComparison.Ordinal)) return AnalyticsStatusClassEnum.ServerError;
            return AnalyticsStatusClassEnum.ClientError;
        }

        #endregion
    }
}
