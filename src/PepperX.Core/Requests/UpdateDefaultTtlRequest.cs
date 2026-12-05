namespace PepperX.Core.Requests
{
    /// <summary>
    /// A request to set or clear a container's default time-to-live. A null <see cref="Seconds"/> clears the
    /// default so objects written without an expiry never expire; a positive value sets it.
    /// </summary>
    public class UpdateDefaultTtlRequest
    {
        #region Public-Members

        /// <summary>
        /// Default time-to-live in seconds for objects written to the container without an explicit expiry,
        /// or null to clear it. Values below 1 clear it; values above 315,360,000 (ten years) are clamped.
        /// </summary>
        public long? Seconds { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a default request.
        /// </summary>
        public UpdateDefaultTtlRequest()
        {
        }

        #endregion
    }
}
