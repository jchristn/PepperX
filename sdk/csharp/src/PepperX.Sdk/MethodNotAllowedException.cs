namespace PepperX.Sdk
{
    using PepperX.Sdk.Models;

    /// <summary>
    /// Thrown when a version ID names a delete marker on an operation that needs content: reading it, opening it,
    /// or restoring it (405).
    /// </summary>
    public class MethodNotAllowedException : PepperXException
    {
        #region Public-Members

        /// <summary>
        /// True when the server reported that the version ID names a delete marker (<c>x-pepperx-delete-marker: true</c>).
        /// Set by the REST client; the WebSocket client cannot see headers and leaves it false.
        /// </summary>
        public bool IsDeleteMarker { get; internal set; } = false;

        /// <summary>
        /// The version ID the server reported (<c>x-pepperx-version-id</c>), or null. Set by the REST client.
        /// </summary>
        public string? VersionId { get; internal set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="message">Human-readable message.</param>
        /// <param name="body">Raw response body, when available.</param>
        public MethodNotAllowedException(int statusCode, string message, string? body = null)
            : base(ApiErrorEnum.MethodNotAllowed, statusCode, message, body)
        {
        }

        #endregion
    }
}
