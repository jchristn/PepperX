namespace PepperX.Sdk.Models
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Error payload returned by the server.
    /// </summary>
    public class ApiErrorResponse
    {
        #region Public-Members

        /// <summary>
        /// Machine-readable error classification. A code this enumeration does not name (for example one of
        /// PepperX.Warden's) reads as <see cref="ApiErrorEnum.InternalError"/> here; <see cref="Code"/> keeps the code as
        /// sent, and the clients classify it with <see cref="PepperXErrorMap.Classify"/>.
        /// </summary>
        public ApiErrorEnum Error { get; set; } = ApiErrorEnum.InternalError;

        /// <summary>
        /// The error code exactly as the server sent it (for example <c>AuthenticationFailed</c> from PepperX.Warden),
        /// when the client read it from the response; otherwise null. Not serialized.
        /// </summary>
        [JsonIgnore]
        public string? Code { get; set; } = null;

        /// <summary>Human-readable error message.</summary>
        public string Message { get; set; } = String.Empty;

        /// <summary>HTTP status code associated with the error.</summary>
        public int StatusCode { get; set; } = 500;

        /// <summary>Optional additional context. May be null.</summary>
        public object? Context { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty error response.
        /// </summary>
        public ApiErrorResponse()
        {
        }

        #endregion
    }
}
