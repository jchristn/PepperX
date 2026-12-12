namespace PepperX.Sdk
{
    using System;
    using System.Collections.Generic;
    using System.Collections.ObjectModel;
    using System.Text.Json;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Classifies error responses: a PepperX classification is kept, a PepperX.Warden error code is mapped with
    /// <see cref="WardenErrorTypes"/>, and a missing or unknown code falls back to the HTTP status
    /// (<see cref="ForStatus"/>).
    /// </summary>
    public static class PepperXErrorMap
    {
        #region Public-Members

        /// <summary>
        /// PepperX.Warden's error codes and the classification each one gets. Warden answers with these in
        /// <c>error</c> (REST data port and management port) or <c>Error.Error</c> (WebSocket data port) when it refuses
        /// a request before it reaches a node. Codes PepperX shares (<c>BadRequest</c>, <c>NotFound</c>,
        /// <c>Conflict</c>, <c>Forbidden</c>, <c>NotAuthorized</c>, <c>TooManyRequests</c>, <c>InternalError</c>) are
        /// classified as themselves. <c>AuthorizationDenied</c> and <c>AuthorizationFailed</c> are
        /// <see cref="ApiErrorEnum.NotAuthorized"/> when the status is 401 (a request with no credentials) and
        /// <see cref="ApiErrorEnum.Forbidden"/> otherwise.
        /// </summary>
        public static IReadOnlyDictionary<string, ApiErrorEnum> WardenErrorTypes { get; } = new ReadOnlyDictionary<string, ApiErrorEnum>(
            new Dictionary<string, ApiErrorEnum>(StringComparer.Ordinal)
            {
                { "AuthenticationFailed", ApiErrorEnum.NotAuthorized },
                { "Unauthorized", ApiErrorEnum.NotAuthorized },
                { "AuthorizationDenied", ApiErrorEnum.Forbidden },
                { "AuthorizationFailed", ApiErrorEnum.Forbidden },
                { "ConfirmationRequired", ApiErrorEnum.BadRequest },
                { "InvalidSettings", ApiErrorEnum.BadRequest },
                { "InvalidName", ApiErrorEnum.BadRequest },
                { "ReservedName", ApiErrorEnum.BadRequest },
                { "IndexOutOfRange", ApiErrorEnum.BadRequest },
                { "TenantRequired", ApiErrorEnum.BadRequest },
                { "TenantConflict", ApiErrorEnum.BadRequest },
                { "TooManyContainers", ApiErrorEnum.BadRequest },
                { "LengthRequired", ApiErrorEnum.BadRequest },
                { "UpgradeRequired", ApiErrorEnum.BadRequest },
                { "BackendContainerNotFound", ApiErrorEnum.NotFound },
                { "Protected", ApiErrorEnum.Conflict },
                { "BuiltIn", ApiErrorEnum.Conflict },
                { "TenantHasContainers", ApiErrorEnum.Conflict },
                { "IndexInUse", ApiErrorEnum.Conflict },
                { "PayloadTooLarge", ApiErrorEnum.TooLarge },
                { "TenantNukeIncomplete", ApiErrorEnum.InternalError },
                { "BackendUnavailable", ApiErrorEnum.InternalError },
                { "Unavailable", ApiErrorEnum.InternalError },
                { "BadGateway", ApiErrorEnum.InternalError },
                { "Cancelled", ApiErrorEnum.InternalError }
            });

        #endregion

        #region Public-Methods

        /// <summary>
        /// Classify an error from its code and HTTP status.
        /// </summary>
        /// <param name="code">The error code as the server sent it, or null when there was none.</param>
        /// <param name="statusCode">HTTP status code.</param>
        /// <returns>The classification.</returns>
        public static ApiErrorEnum Classify(string? code, int statusCode)
        {
            if (!String.IsNullOrEmpty(code))
            {
                if (!Char.IsDigit(code[0]) && Enum.TryParse(code, false, out ApiErrorEnum known) && Enum.IsDefined(typeof(ApiErrorEnum), known)) return known;
                if (WardenErrorTypes.TryGetValue(code, out ApiErrorEnum mapped))
                {
                    if (mapped == ApiErrorEnum.Forbidden && statusCode == 401) return ApiErrorEnum.NotAuthorized;
                    return mapped;
                }
            }

            return ForStatus(statusCode);
        }

        /// <summary>
        /// The classification for an HTTP status alone, used when an error carries no code the SDK knows.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <returns>The classification; <see cref="ApiErrorEnum.InternalError"/> when no other fits.</returns>
        public static ApiErrorEnum ForStatus(int statusCode)
        {
            switch (statusCode)
            {
                case 400: return ApiErrorEnum.BadRequest;
                case 401: return ApiErrorEnum.NotAuthorized;
                case 403: return ApiErrorEnum.Forbidden;
                case 404: return ApiErrorEnum.NotFound;
                case 405: return ApiErrorEnum.MethodNotAllowed;
                case 409: return ApiErrorEnum.Conflict;
                case 412: return ApiErrorEnum.PreconditionFailed;
                case 413: return ApiErrorEnum.TooLarge;
                case 429: return ApiErrorEnum.TooManyRequests;
                case 501: return ApiErrorEnum.NotImplemented;
                default: return ApiErrorEnum.InternalError;
            }
        }

        /// <summary>
        /// Read the error code from an error body: the <c>error</c> or <c>Error</c> property (any case), when it is a
        /// string. With <paramref name="nested"/>, the code is read from the <c>Error</c> object of a WebSocket response
        /// envelope instead.
        /// </summary>
        /// <param name="json">The JSON text.</param>
        /// <param name="nested">True for a WebSocket response envelope.</param>
        /// <returns>The code, or null when there is none or the text is not JSON.</returns>
        public static string? ReadCode(string? json, bool nested = false)
        {
            if (String.IsNullOrEmpty(json)) return null;
            try
            {
                using (JsonDocument doc = JsonDocument.Parse(json))
                {
                    JsonElement element = doc.RootElement;
                    if (nested && !TryGetProperty(element, "error", out element)) return null;
                    if (!TryGetProperty(element, "error", out JsonElement code) || code.ValueKind != JsonValueKind.String) return null;
                    return code.GetString();
                }
            }
            catch (JsonException)
            {
                return null;
            }
        }

        #endregion

        #region Private-Methods

        private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
        {
            value = default;
            if (element.ValueKind != JsonValueKind.Object) return false;
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (String.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }

            return false;
        }

        #endregion
    }
}
