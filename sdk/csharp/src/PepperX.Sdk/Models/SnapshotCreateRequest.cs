namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// A request to take a snapshot. Every field is optional.
    /// </summary>
    public class SnapshotCreateRequest
    {
        #region Public-Members

        /// <summary>Name: 1 to 128 letters, digits, '.', '_', '-'; null for <c>snap-&lt;time&gt;</c>.</summary>
        public string? Name { get; set; } = null;

        /// <summary>Description, or null.</summary>
        public string? Description { get; set; } = null;

        /// <summary>Delete the snapshot after this many days, or null.</summary>
        public int? RetentionDays { get; set; } = null;

        /// <summary>Delete the snapshot at this time, or null. Give this or RetentionDays, not both.</summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SnapshotCreateRequest()
        {
        }

        #endregion
    }
}
