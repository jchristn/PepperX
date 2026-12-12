namespace PepperX.Sdk
{
    using PepperX.Sdk.Models;

    /// <summary>
    /// Thrown when a container that has been versioned is asked to return to <c>Unversioned</c> (400). A versioned
    /// container can only be suspended.
    /// </summary>
    public class InvalidVersioningTransitionException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="message">Human-readable message.</param>
        /// <param name="body">Raw response body, when available.</param>
        public InvalidVersioningTransitionException(int statusCode, string message, string? body = null)
            : base(ApiErrorEnum.InvalidVersioningTransition, statusCode, message, body)
        {
        }

        #endregion
    }
}
