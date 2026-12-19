namespace PepperX.Core.Models
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// An extent that no client wrote: a part, an export, a manifest, or an expiry record.
    /// </summary>
    public class SystemExtent
    {
        /// <summary>
        /// Identifier of the extent.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// What it holds.
        /// </summary>
        public SystemExtentKindEnum Kind { get; set; } = SystemExtentKindEnum.Part;

        /// <summary>
        /// What it belongs to: an upload, a backup, a container, a database, or an extent.
        /// </summary>
        public string Scope { get; set; } = String.Empty;

        /// <summary>
        /// Which one within the scope. Empty when there is only one.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Order among the extents with the same name. The highest is current.
        /// </summary>
        public long Version { get; set; } = 0;

        /// <summary>
        /// Size.
        /// </summary>
        public long SizeBytes { get; set; } = 0;

        /// <summary>
        /// When it was written.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    }
}
