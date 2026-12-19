namespace PepperX.Core.Responses
{
    using System;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// A member of the cluster: a controller, which serves clients, or a storage node, which holds their data.
    /// </summary>
    public class ClusterMember
    {
        /// <summary>
        /// Identifier.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// What it does.
        /// </summary>
        public NodeRoleEnum Role { get; set; } = NodeRoleEnum.Controller;

        /// <summary>
        /// Name of its host.
        /// </summary>
        public string Hostname { get; set; } = String.Empty;

        /// <summary>
        /// Software version.
        /// </summary>
        public string Version { get; set; } = String.Empty;

        /// <summary>
        /// Whether it was heard of lately. A storage node that is being drained is healthy.
        /// </summary>
        public bool IsHealthy { get; set; } = true;

        /// <summary>
        /// When it was last heard of.
        /// </summary>
        public DateTime? LastSeenUtc { get; set; } = null;

        /// <summary>
        /// When it joined.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// With a controller: more about it.
        /// </summary>
        public ClusterControllerInfo? Controller { get; set; } = null;

        /// <summary>
        /// With a storage node: its record.
        /// </summary>
        public StorageNodeRecord? StorageNode { get; set; } = null;
    }
}
