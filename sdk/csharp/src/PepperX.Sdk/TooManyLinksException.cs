namespace PepperX.Sdk
{
    using PepperX.Sdk.Models;

    /// <summary>
    /// Thrown when a link would give an object more names than <c>Files.MaxLinkCount</c> allows (409).
    /// </summary>
    public class TooManyLinksException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="message">Human-readable message.</param>
        /// <param name="body">Raw response body, when available.</param>
        public TooManyLinksException(int statusCode, string message, string? body = null)
            : base(ApiErrorEnum.TooManyLinks, statusCode, message, body)
        {
        }

        #endregion
    }
}
