namespace PepperX.Core.Models
{
    using System;
    using PepperX.StorageNode.Core.Models;

    /// <summary>
    /// What a controller learned from asking a storage node.
    /// </summary>
    public class StorageNodeReport
    {
        /// <summary>
        /// The controller.
        /// </summary>
        public string ControllerId { get; set; } = String.Empty;

        /// <summary>
        /// Where it asked.
        /// </summary>
        public string Address { get; set; } = String.Empty;

        /// <summary>
        /// Name to ask for at that address, when it is not in the address.
        /// </summary>
        public string? HostHeader { get; set; } = null;

        /// <summary>
        /// Whether the storage node runs inside the controller.
        /// </summary>
        public bool IsInProcess { get; set; } = false;

        /// <summary>
        /// What the storage node said.
        /// </summary>
        public StorageNodeStatus Status { get; set; } = new StorageNodeStatus();
    }
}
