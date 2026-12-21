namespace PepperX.Sdk
{
    using System;
    using System.Text.Json;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Thrown when a clone's copy ended in state <see cref="CloneStateEnum.Failed"/>: by
    /// <see cref="PepperXRestClient.WaitForCloneAsync"/>, or when the server answers a clone with <c>Wait</c> true with
    /// <see cref="ApiErrorEnum.CloneFailed"/> (409). The clone container holds a partial copy; delete it and clone again.
    /// </summary>
    public class CloneFailedException : PepperXException
    {
        #region Public-Members

        /// <summary>
        /// The clone record (its <see cref="CloneRecord.Error"/> says why the copy failed), or null when the server sent
        /// none.
        /// </summary>
        public CloneRecord? Clone { get; } = null;

        /// <summary>
        /// Why the copy failed, from <see cref="CloneRecord.Error"/>, or null.
        /// </summary>
        public string? CloneError
        {
            get
            {
                return Clone?.Error;
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception from an error response. The clone record is read from the <c>Context</c> of the
        /// error (key <c>Clone</c>), when present.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="message">Human-readable message.</param>
        /// <param name="body">Raw response body, when available.</param>
        public CloneFailedException(int statusCode, string message, string? body = null)
            : base(ApiErrorEnum.CloneFailed, statusCode, message, body)
        {
            Clone = ReadClone(body);
        }

        /// <summary>
        /// Instantiate the exception for a clone record read in state <see cref="CloneStateEnum.Failed"/>.
        /// </summary>
        /// <param name="clone">The failed clone record.</param>
        public CloneFailedException(CloneRecord clone)
            : base(ApiErrorEnum.CloneFailed, 409, Describe(clone))
        {
            Clone = clone ?? throw new ArgumentNullException(nameof(clone));
        }

        #endregion

        #region Private-Methods

        private static string Describe(CloneRecord clone)
        {
            if (clone == null) throw new ArgumentNullException(nameof(clone));
            return "The copy into clone '" + clone.ContainerName + "' failed"
                + (String.IsNullOrEmpty(clone.Error) ? "" : ": " + clone.Error!.TrimEnd('.'))
                + ". The container holds a partial copy; delete it and clone again.";
        }

        private static CloneRecord? ReadClone(string? body)
        {
            if (String.IsNullOrEmpty(body)) return null;
            try
            {
                using (JsonDocument document = JsonDocument.Parse(body))
                {
                    if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
                    if (!TryGetProperty(document.RootElement, "Context", out JsonElement context) || context.ValueKind != JsonValueKind.Object) return null;
                    if (!TryGetProperty(context, "Clone", out JsonElement clone) || clone.ValueKind != JsonValueKind.Object) return null;
                    return clone.Deserialize<CloneRecord>(SdkJson.Options);
                }
            }
            catch (JsonException)
            {
                // The body is not a typed error; the message is all there is.
                return null;
            }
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
