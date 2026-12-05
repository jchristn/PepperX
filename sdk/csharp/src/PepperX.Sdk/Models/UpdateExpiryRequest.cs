namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// A change to an existing object's expiry. Set at most one of <see cref="ExpiresUtc"/> and
    /// <see cref="TtlSeconds"/>; setting neither clears the expiry so the object never expires. A TTL of zero
    /// or less, or an expiry in the past, expires the object immediately.
    /// </summary>
    public class UpdateExpiryRequest
    {
        #region Public-Members

        /// <summary>
        /// Absolute expiry. A value of kind <see cref="DateTimeKind.Local"/> is converted to UTC; a value of
        /// kind <see cref="DateTimeKind.Unspecified"/> is treated as UTC. May be null.
        /// </summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>Expiry relative to now, in seconds. May be null.</summary>
        public long? TtlSeconds { get; set; } = null;

        /// <summary>Condition under which the update is applied. Default <see cref="ExpiryConditionEnum.Always"/>.</summary>
        public ExpiryConditionEnum Condition { get; set; } = ExpiryConditionEnum.Always;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an expiry update that clears the expiry unconditionally.
        /// </summary>
        public UpdateExpiryRequest()
        {
        }

        #endregion
    }
}
