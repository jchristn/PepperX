namespace PepperX.Sdk
{
    using System;
    using System.Text.Json;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Thrown when a key cannot be a file path (400): an empty part, a leading '/', a '.' or '..' part, a NUL byte, a part
    /// over 255 bytes, a folder that is a file, or content under a key ending in '/'. Every protocol refuses such a key at
    /// write. <see cref="Key"/>, <see cref="Reason"/>, and <see cref="Part"/> come from the <c>Context</c> of the error
    /// and are null when the server sent none.
    /// </summary>
    public class InvalidKeyException : PepperXException
    {
        #region Public-Members

        /// <summary>
        /// The key that was refused, or null.
        /// </summary>
        public string? Key { get; } = null;

        /// <summary>
        /// Why the key cannot be a file path, or null when the server sent no reason or one this SDK does not know
        /// (<see cref="ReasonText"/> keeps the text).
        /// </summary>
        public InvalidKeyReasonEnum? Reason { get; } = null;

        /// <summary>
        /// The reason as the server sent it, or null.
        /// </summary>
        public string? ReasonText { get; } = null;

        /// <summary>
        /// The part of the key at fault, or null. Empty for an empty part.
        /// </summary>
        public string? Part { get; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="message">Human-readable message.</param>
        /// <param name="body">Raw response body, when available. Its <c>Context</c> has the key, reason, and part.</param>
        public InvalidKeyException(int statusCode, string message, string? body = null)
            : base(ApiErrorEnum.InvalidKey, statusCode, message, body)
        {
            if (String.IsNullOrEmpty(body)) return;
            try
            {
                using (JsonDocument document = JsonDocument.Parse(body))
                {
                    if (document.RootElement.ValueKind != JsonValueKind.Object) return;
                    if (!TryGetProperty(document.RootElement, "Context", out JsonElement context) || context.ValueKind != JsonValueKind.Object) return;
                    Key = ReadString(context, "Key");
                    Part = ReadString(context, "Part");
                    ReasonText = ReadString(context, "Reason");
                    if (!String.IsNullOrEmpty(ReasonText) && Char.IsLetter(ReasonText[0])
                        && Enum.TryParse(ReasonText, true, out InvalidKeyReasonEnum parsed) && Enum.IsDefined(typeof(InvalidKeyReasonEnum), parsed)) Reason = parsed;
                }
            }
            catch (JsonException)
            {
                // The body is not a typed error; the message is all there is.
            }
        }

        #endregion

        #region Private-Methods

        private static string? ReadString(JsonElement context, string name)
        {
            return TryGetProperty(context, name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }

        private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
        {
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (String.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }

            value = default;
            return false;
        }

        #endregion
    }
}
