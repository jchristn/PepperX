namespace PepperX.Core.Exceptions
{
    using PepperX.Core.Enums;

    /// <summary>
    /// Thrown when a payload or metadata field exceeds a configured size limit. Maps to HTTP 413.
    /// </summary>
    public class ObjectTooLargeException : PepperXException
    {
        #region Public-Members

        /// <summary>
        /// What exceeded its limit, for protocols that answer each with its own code (S3's <c>KeyTooLongError</c> and
        /// <c>InvalidTag</c>). Default <see cref="SizeLimitEnum.Content"/>.
        /// </summary>
        public SizeLimitEnum Limit { get; init; } = SizeLimitEnum.Content;

        /// <summary>
        /// The limit, or null when the thrower did not say.
        /// </summary>
        public long? Maximum { get; init; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="message">Human-readable message describing the limit that was exceeded.</param>
        public ObjectTooLargeException(string message)
            : base(ApiErrorEnum.TooLarge, 413, message)
        {
        }

        #endregion
    }
}
