namespace PepperX.Core.Models
{
    using System;

    /// <summary>
    /// A change in what the controllers agree on about a storage node.
    /// </summary>
    public class StorageNodeTransition
    {
        /// <summary>
        /// Storage node.
        /// </summary>
        public string StorageNodeId { get; set; } = String.Empty;

        /// <summary>
        /// Its host name.
        /// </summary>
        public string Hostname { get; set; } = String.Empty;

        /// <summary>
        /// Before.
        /// </summary>
        public string OldHealth { get; set; } = String.Empty;

        /// <summary>
        /// Now.
        /// </summary>
        public string NewHealth { get; set; } = String.Empty;
    }
}
