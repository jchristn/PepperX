namespace PepperX.Core.Models
{
    using System;

    /// <summary>
    /// An extent that storage nodes hold and the database does not know.
    /// </summary>
    public class StorageRebuildExtent
    {
        /// <summary>
        /// Extent identifier.
        /// </summary>
        public string ExtentId { get; set; } = String.Empty;

        /// <summary>
        /// Storage location that the extent gets.
        /// </summary>
        public string Location { get; set; } = String.Empty;

        /// <summary>
        /// Bytes of the object.
        /// </summary>
        public long SizeBytes { get; set; } = 0;
    }
}
