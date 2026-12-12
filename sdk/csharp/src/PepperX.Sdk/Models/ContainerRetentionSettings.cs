namespace PepperX.Sdk.Models
{
    /// <summary>
    /// A container's version retention: how long noncurrent versions and lone delete markers are kept. Setting it
    /// replaces all three values; null clears a number.
    /// </summary>
    public class ContainerRetentionSettings
    {
        #region Public-Members

        /// <summary>Days after a version becomes noncurrent before it is removed (1 to 36500), or null to keep it.</summary>
        public int? NoncurrentVersionExpirationDays { get; set; } = null;

        /// <summary>Newest noncurrent versions of each key kept regardless of age (1 to 100), or null.</summary>
        public int? NewerNoncurrentVersions { get; set; } = null;

        /// <summary>Remove a delete marker that is the only version left of its key.</summary>
        public bool ExpiredObjectDeleteMarkerCleanup { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate empty retention settings (nothing is expired).
        /// </summary>
        public ContainerRetentionSettings()
        {
        }

        #endregion
    }
}
