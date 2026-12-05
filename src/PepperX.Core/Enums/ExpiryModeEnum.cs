namespace PepperX.Core.Enums
{
    /// <summary>
    /// How a write decides the expiry of the object it creates.
    /// </summary>
    public enum ExpiryModeEnum
    {
        /// <summary>
        /// Apply the container's default time-to-live, if it has one; otherwise the object never expires.
        /// This is the default for every write that does not specify an expiry.
        /// </summary>
        Default,

        /// <summary>
        /// The object never expires, even if the container has a default time-to-live.
        /// </summary>
        None,

        /// <summary>
        /// The object expires at an explicit absolute UTC timestamp.
        /// </summary>
        At,

        /// <summary>
        /// Keep the expiry of the object being replaced (Redis <c>KEEPTTL</c>). When no live object exists
        /// under the key, the new object never expires.
        /// </summary>
        Keep
    }
}
