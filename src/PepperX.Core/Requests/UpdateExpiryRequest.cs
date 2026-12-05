namespace PepperX.Core.Requests
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// A request to set, change, or clear an object's expiry after it was written. Set at most one of
    /// <see cref="ExpiresUtc"/> and <see cref="TtlSeconds"/>; with neither set, the expiry is cleared and the
    /// object never expires (Redis <c>PERSIST</c>). An expiry at or before the current time expires the object
    /// immediately.
    /// </summary>
    public class UpdateExpiryRequest
    {
        #region Public-Members

        /// <summary>
        /// New absolute UTC expiry, or null.
        /// </summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>
        /// New time-to-live in seconds from now, or null. Zero or negative expires the object immediately.
        /// </summary>
        public long? TtlSeconds { get; set; } = null;

        /// <summary>
        /// Condition under which the change is applied. Default <see cref="ExpiryConditionEnum.Always"/>.
        /// Ignored when clearing the expiry.
        /// </summary>
        public ExpiryConditionEnum Condition { get; set; } = ExpiryConditionEnum.Always;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a default request.
        /// </summary>
        public UpdateExpiryRequest()
        {
        }

        #endregion
    }
}
