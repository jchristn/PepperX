namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// The result of an expiry update.
    /// </summary>
    public class ObjectExpiryResponse
    {
        #region Public-Members

        /// <summary>Owning container name.</summary>
        public string ContainerName { get; set; } = String.Empty;

        /// <summary>Object key.</summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>Identifier of the extent backing the key.</summary>
        public string ExtentId { get; set; } = String.Empty;

        /// <summary>Whether the update was applied; false when its condition was not met.</summary>
        public bool Applied { get; set; } = false;

        /// <summary>Expiry before the update, or null when the object had none.</summary>
        public DateTime? PreviousExpiresUtc { get; set; } = null;

        /// <summary>Expiry after the update, or null when the object now never expires.</summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty expiry response.
        /// </summary>
        public ObjectExpiryResponse()
        {
        }

        #endregion
    }
}
