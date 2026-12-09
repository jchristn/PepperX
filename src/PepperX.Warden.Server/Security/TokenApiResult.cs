namespace PepperX.Warden.Server.Security
{
    /// <summary>
    /// A token route's answer, independent of the listener that serves it.
    /// </summary>
    public class TokenApiResult
    {
        /// <summary>
        /// Status code.
        /// </summary>
        public int StatusCode { get; set; } = 200;

        /// <summary>
        /// Body to serialize as JSON, or null for none.
        /// </summary>
        public object? Body { get; set; } = null;

        /// <summary>
        /// Seconds for <c>Retry-After</c>, or null.
        /// </summary>
        public int? RetryAfterSeconds { get; set; } = null;
    }
}
