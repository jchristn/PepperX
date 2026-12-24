namespace PepperX.Sdk
{
    using PepperX.Sdk.Models;

    /// <summary>
    /// Thrown when the name already exists in its folder (409). Choose another name, or rename with
    /// <c>Replace</c> to rename over it.
    /// </summary>
    public class AlreadyExistsException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="message">Human-readable message.</param>
        /// <param name="body">Raw response body, when available.</param>
        public AlreadyExistsException(int statusCode, string message, string? body = null)
            : base(ApiErrorEnum.AlreadyExists, statusCode, message, body)
        {
        }

        #endregion
    }
}
