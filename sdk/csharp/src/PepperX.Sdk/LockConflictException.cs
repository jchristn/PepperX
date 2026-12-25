namespace PepperX.Sdk
{
    using System.Text.Json;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Thrown when a file protocol client holds a byte-range lock that overlaps the bytes asked for (409). Retry after the
    /// lock is released. <see cref="Holder"/> comes from the <c>Context</c> of the error.
    /// </summary>
    public class LockConflictException : PepperXException
    {
        #region Public-Members

        /// <summary>
        /// The client that holds the lock, or null when the server sent none.
        /// </summary>
        public FileLockHolder? Holder { get; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="message">Human-readable message.</param>
        /// <param name="body">Raw response body, when available. Its <c>Context.Holder</c> names the holder.</param>
        public LockConflictException(int statusCode, string message, string? body = null)
            : base(ApiErrorEnum.LockConflict, statusCode, message, body)
        {
            if (!ErrorContext.TryRead(body, out JsonElement context)) return;
            if (!ErrorContext.TryGetProperty(context, "Holder", out JsonElement holder) || holder.ValueKind != JsonValueKind.Object) return;
            try
            {
                Holder = JsonSerializer.Deserialize<FileLockHolder>(holder.GetRawText(), SdkJson.Options);
            }
            catch (JsonException)
            {
                // A holder this SDK cannot read; the message still names it.
            }
        }

        #endregion
    }
}
