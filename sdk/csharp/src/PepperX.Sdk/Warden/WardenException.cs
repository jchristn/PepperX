namespace PepperX.Sdk.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using PepperX.Sdk.Models;

    /// <summary>
    /// A Warden management API error. <see cref="Code"/> is the server's stable error code (for example
    /// <c>Forbidden</c>, <c>Protected</c>, <c>ConfirmationRequired</c>, <c>TenantHasContainers</c>, or
    /// <c>TenantNukeIncomplete</c>); <see cref="PepperXException.ErrorType"/> is derived from the status code
    /// (400 BadRequest, 401 NotAuthorized, 403 Forbidden, 404 NotFound, 409 Conflict, 413 TooLarge,
    /// 429 TooManyRequests, 501 NotImplemented, otherwise InternalError), so existing
    /// <see cref="PepperXException"/> handlers catch it.
    /// </summary>
    public class WardenException : PepperXException
    {
        #region Public-Members

        /// <summary>
        /// The server's error code, or null when the body was not a Warden error.
        /// </summary>
        public string? Code { get; }

        /// <summary>
        /// The request ID the server assigned, or null.
        /// </summary>
        public string? RequestId { get; }

        /// <summary>
        /// The trace ID, or null.
        /// </summary>
        public string? TraceId { get; }

        /// <summary>
        /// The error's details (for example the authorization denial fields, the partial
        /// <see cref="WardenTenantNukeResult"/> of an incomplete tenant nuke, or the invalid fields of a refused settings
        /// update, which <see cref="FieldErrors"/> reads), or null.
        /// </summary>
        public JsonElement? Details { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="code">Server error code, or null.</param>
        /// <param name="message">Message.</param>
        /// <param name="requestId">Request ID, or null.</param>
        /// <param name="traceId">Trace ID, or null.</param>
        /// <param name="details">Details, or null.</param>
        /// <param name="body">Raw response body, or null.</param>
        public WardenException(int statusCode, string? code, string message, string? requestId = null, string? traceId = null, JsonElement? details = null, string? body = null)
            : base(ErrorTypeFor(statusCode), statusCode, message, body)
        {
            Code = code;
            RequestId = requestId;
            TraceId = traceId;
            Details = details;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The partial result of an incomplete tenant nuke (<see cref="Code"/> <c>TenantNukeIncomplete</c>), or null for any
        /// other error.
        /// </summary>
        /// <returns>The partial result, or null.</returns>
        public WardenTenantNukeResult? TenantNukeResult()
        {
            if (Details == null || Details.Value.ValueKind != JsonValueKind.Object) return null;
            if (!String.Equals(Code, "TenantNukeIncomplete", StringComparison.Ordinal)) return null;
            return Details.Value.Deserialize<WardenTenantNukeResult>(WardenJson.Options);
        }

        /// <summary>
        /// The invalid fields of a refused settings update (<see cref="Code"/> <c>InvalidSettings</c>, 400), read from
        /// <see cref="Details"/>: for example <c>DataPlane.S3Protocol.BaseDomains</c> for a base domain that is not a domain
        /// name. Empty for any other error. Never null.
        /// </summary>
        /// <returns>The field errors.</returns>
        public List<WardenFieldError> FieldErrors()
        {
            List<WardenFieldError> errors = new List<WardenFieldError>();
            if (Details == null || Details.Value.ValueKind != JsonValueKind.Array) return errors;
            foreach (JsonElement entry in Details.Value.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                WardenFieldError? error = entry.Deserialize<WardenFieldError>(WardenJson.Options);
                if (error != null && !String.IsNullOrEmpty(error.Field)) errors.Add(error);
            }

            return errors;
        }

        /// <summary>
        /// Map an HTTP status code to the SDK's error classification.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <returns>The classification.</returns>
        public static ApiErrorEnum ErrorTypeFor(int statusCode)
        {
            return PepperXErrorMap.ForStatus(statusCode);
        }

        #endregion
    }
}
