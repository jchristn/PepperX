namespace PepperX.Sdk.Models
{
    /// <summary>
    /// Condition under which an expiry update is applied. An object without an expiry is treated as
    /// expiring at infinity when comparing.
    /// </summary>
    public enum ExpiryConditionEnum
    {
        /// <summary>Always apply the update. This is the default.</summary>
        Always,

        /// <summary>Apply only when the object currently has no expiry (Redis NX).</summary>
        IfNoExpiry,

        /// <summary>Apply only when the object currently has an expiry (Redis XX).</summary>
        IfHasExpiry,

        /// <summary>Apply only when the new expiry is later than the current one (Redis GT).</summary>
        IfGreater,

        /// <summary>Apply only when the new expiry is earlier than the current one (Redis LT).</summary>
        IfLess
    }
}
