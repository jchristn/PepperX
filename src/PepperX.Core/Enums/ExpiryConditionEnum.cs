namespace PepperX.Core.Enums
{
    /// <summary>
    /// The condition under which an expiry change is applied, mirroring the Redis <c>EXPIRE</c> options.
    /// An object with no expiry is treated as having an infinite time-to-live when comparing.
    /// </summary>
    public enum ExpiryConditionEnum
    {
        /// <summary>
        /// Always apply the change. This is the default.
        /// </summary>
        Always,

        /// <summary>
        /// Apply only when the object currently has no expiry (Redis <c>NX</c>).
        /// </summary>
        IfNoExpiry,

        /// <summary>
        /// Apply only when the object currently has an expiry (Redis <c>XX</c>).
        /// </summary>
        IfHasExpiry,

        /// <summary>
        /// Apply only when the new expiry is later than the current one (Redis <c>GT</c>). An object with no
        /// expiry is never changed by this condition.
        /// </summary>
        IfGreater,

        /// <summary>
        /// Apply only when the new expiry is earlier than the current one (Redis <c>LT</c>). An object with
        /// no expiry is always changed by this condition.
        /// </summary>
        IfLess
    }
}
