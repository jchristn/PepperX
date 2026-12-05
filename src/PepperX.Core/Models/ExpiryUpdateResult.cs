namespace PepperX.Core.Models
{
    using System;

    /// <summary>
    /// The outcome of an attempt to change an object's expiry.
    /// </summary>
    public class ExpiryUpdateResult
    {
        #region Public-Members

        /// <summary>
        /// Whether a live (active, unexpired) object existed under the key. When false, nothing was changed.
        /// </summary>
        public bool Found { get; set; } = false;

        /// <summary>
        /// Whether the change was applied. False when the object was not found or the condition was not met.
        /// </summary>
        public bool Applied { get; set; } = false;

        /// <summary>
        /// The object's expiry before the change, or null if it had none.
        /// </summary>
        public DateTime? PreviousExpiresUtc { get; set; } = null;

        /// <summary>
        /// The object's expiry after the call (equal to <see cref="PreviousExpiresUtc"/> when not applied), or
        /// null if it has none.
        /// </summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>
        /// The backing extent, or null when <see cref="Found"/> is false.
        /// </summary>
        public Extent? Extent { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty result.
        /// </summary>
        public ExpiryUpdateResult()
        {
        }

        #endregion
    }
}
