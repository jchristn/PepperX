namespace PepperX.Sdk
{
    using System.Text.Json;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Thrown when a filesystem object ID no longer names anything in the container (404): the object was removed.
    /// Resolve the path again. <see cref="ObjectId"/> comes from the <c>Context</c> of the error.
    /// </summary>
    public class StaleObjectException : PepperXException
    {
        #region Public-Members

        /// <summary>
        /// The object ID that is stale, or null when the server sent none.
        /// </summary>
        public long? ObjectId { get; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="message">Human-readable message.</param>
        /// <param name="body">Raw response body, when available. Its <c>Context</c> has the object ID.</param>
        public StaleObjectException(int statusCode, string message, string? body = null)
            : base(ApiErrorEnum.StaleObject, statusCode, message, body)
        {
            if (ErrorContext.TryRead(body, out JsonElement context)) ObjectId = ErrorContext.ReadLong(context, "ObjectId");
        }

        #endregion
    }
}
