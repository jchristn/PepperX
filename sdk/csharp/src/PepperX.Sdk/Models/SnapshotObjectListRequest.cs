namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// Paging and filters for a list of a snapshot's objects.
    /// </summary>
    public class SnapshotObjectListRequest
    {
        #region Public-Members

        /// <summary>Page size, 1 to 1000.</summary>
        public int MaxResults { get; set; } = 100;

        /// <summary>Records to skip.</summary>
        public int Skip { get; set; } = 0;

        /// <summary>Token from the previous page, or null.</summary>
        public string? ContinuationToken { get; set; } = null;

        /// <summary>Only keys with this prefix, or null.</summary>
        public string? Prefix { get; set; } = null;

        /// <summary>True to list noncurrent versions and delete markers too.</summary>
        public bool IncludeVersions { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SnapshotObjectListRequest()
        {
        }

        #endregion
    }
}
