namespace PepperX.Sdk
{
    using PepperX.Sdk.Models;

    /// <summary>
    /// Thrown when a file protocol client has the file open in a way that does not allow this access (409), for example an SMB client that denies delete during a rename. Retry after it is closed.
    /// </summary>
    public class ShareModeConflictException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="message">Human-readable message.</param>
        /// <param name="body">Raw response body, when available.</param>
        public ShareModeConflictException(int statusCode, string message, string? body = null)
            : base(ApiErrorEnum.ShareModeConflict, statusCode, message, body)
        {
        }

        #endregion
    }
}
