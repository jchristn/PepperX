namespace PepperX.Core.Models
{
    using System;

    /// <summary>
    /// A storage node as the database has it, with what only controllers need.
    /// </summary>
    public class StorageNodeRow
    {
        /// <summary>
        /// What clients see.
        /// </summary>
        public StorageNodeRecord Record { get; set; } = new StorageNodeRecord();

        /// <summary>
        /// What an operator wants: Active, Draining, Drained, or Retired.
        /// </summary>
        public string AdminState { get; set; } = "Active";

        /// <summary>
        /// What the controllers agree on: Healthy, Suspect, or Down.
        /// </summary>
        public string Health { get; set; } = "Healthy";

        /// <summary>
        /// Name to ask for at its address, when it is not in the address.
        /// </summary>
        public string? HostHeader { get; set; } = null;

        /// <summary>
        /// Changes each time that the storage node starts.
        /// </summary>
        public string BootId { get; set; } = String.Empty;

        /// <summary>
        /// The start after which its inventory was last compared with the database.
        /// </summary>
        public string CheckedBootId { get; set; } = String.Empty;

        /// <summary>
        /// When that was.
        /// </summary>
        public DateTime? CheckedUtc { get; set; } = null;

        /// <summary>
        /// Since when it is down.
        /// </summary>
        public DateTime? DownSinceUtc { get; set; } = null;
    }
}
