namespace PepperX.Core.Responses
{
    using System;

    /// <summary>
    /// The result of setting, changing, or clearing an object's expiry.
    /// </summary>
    public class ObjectExpiryResponse
    {
        #region Public-Members

        /// <summary>
        /// Container name.
        /// </summary>
        public string ContainerName { get; set; } = String.Empty;

        /// <summary>
        /// Object key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Backing extent identifier. The extent is unchanged by an expiry update.
        /// </summary>
        public string ExtentId { get; set; } = String.Empty;

        /// <summary>
        /// Whether the change was applied. False when a condition was not met.
        /// </summary>
        public bool Applied { get; set; } = false;

        /// <summary>
        /// The expiry before the call, or null if there was none.
        /// </summary>
        public DateTime? PreviousExpiresUtc { get; set; } = null;

        /// <summary>
        /// The expiry after the call, or null if the object never expires.
        /// </summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty response.
        /// </summary>
        public ObjectExpiryResponse()
        {
        }

        #endregion
    }
}
