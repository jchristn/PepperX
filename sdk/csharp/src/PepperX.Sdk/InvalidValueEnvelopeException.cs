namespace PepperX.Sdk
{
    using System;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Thrown when the server refuses a value envelope as malformed: bad JSON, an unknown type, duplicate members,
    /// decreasing stream ids, bad base64, or a non-numeric score (400).
    /// </summary>
    public class InvalidValueEnvelopeException : PepperXException
    {
        #region Public-Members

        /// <summary>
        /// The JSON path of the problem inside the envelope, for example <c>$.Value[0].Score</c>, or null when the
        /// server did not name one.
        /// </summary>
        public string? JsonPath { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="message">Human-readable message; a trailing <c>(at $.path)</c> names the JSON path.</param>
        /// <param name="body">Raw response body, when available.</param>
        public InvalidValueEnvelopeException(int statusCode, string message, string? body = null)
            : base(ApiErrorEnum.InvalidValueEnvelope, statusCode, message, body)
        {
            JsonPath = ParsePath(message);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Extract the JSON path from a message ending in <c>(at $.path)</c>.
        /// </summary>
        /// <param name="message">The message.</param>
        /// <returns>The path, or null.</returns>
        public static string? ParsePath(string? message)
        {
            if (String.IsNullOrEmpty(message)) return null;
            int start = message.LastIndexOf("(at $", StringComparison.Ordinal);
            if (start < 0) return null;
            int end = message.LastIndexOf(')');
            if (end <= start + 4) return null;
            return message.Substring(start + 4, end - start - 4);
        }

        #endregion
    }
}
