namespace PepperX.Core.Telemetry
{
    using System;

    /// <summary>
    /// Raw capacity of the volumes of one zone.
    /// </summary>
    public class StorageZoneCapacity
    {
        /// <summary>
        /// Zone.
        /// </summary>
        public string Zone { get; set; } = String.Empty;

        /// <summary>
        /// Capacity in bytes.
        /// </summary>
        public long TotalBytes { get; set; } = 0;

        /// <summary>
        /// Free bytes.
        /// </summary>
        public long FreeBytes { get; set; } = 0;
    }
}
