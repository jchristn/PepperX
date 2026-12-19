namespace PepperX.Core.Models
{
    using System;

    /// <summary>
    /// A staged part of a multipart upload that is still a file of the old Disk driver.
    /// </summary>
    public class LegacyPart
    {
        /// <summary>
        /// Row identifier.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// Upload identifier.
        /// </summary>
        public string UploadId { get; set; } = String.Empty;

        /// <summary>
        /// Part number.
        /// </summary>
        public int PartNumber { get; set; } = 1;

        /// <summary>
        /// Location of the file below the old root directory.
        /// </summary>
        public string Location { get; set; } = String.Empty;

        /// <summary>
        /// SHA-256 of the part, lowercase hexadecimal.
        /// </summary>
        public string Sha256 { get; set; } = String.Empty;
    }
}
