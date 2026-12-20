namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;

    /// <summary>
    /// The settings that have one value for the whole cluster, and which controllers and storage nodes use them
    /// (<c>GET /v1.0/admin/settings/cluster</c>).
    /// </summary>
    public class ClusterSettings
    {
        /// <summary>
        /// Grows by one with every change. 0 when nothing was ever set for the cluster.
        /// </summary>
        public long Revision { get; set; } = 0;

        /// <summary>
        /// Values by setting name. The names are those of the properties of <see cref="SettingsUpdateRequest"/>.
        /// </summary>
        public Dictionary<string, JsonElement> Settings { get; set; } = new Dictionary<string, JsonElement>();

        /// <summary>
        /// When they last changed, in UTC. Null when nothing was ever set.
        /// </summary>
        public DateTime? UpdatedUtc { get; set; } = null;

        /// <summary>
        /// Controller that took the last change. Null when nothing was ever set.
        /// </summary>
        public string? UpdatedBy { get; set; } = null;

        /// <summary>
        /// The controllers.
        /// </summary>
        public List<ControllerSettingsState> Controllers { get; set; } = new List<ControllerSettingsState>();

        /// <summary>
        /// The separate storage nodes, when the interval or the speed of scrubbing is set. Those are the only settings that they get.
        /// </summary>
        public List<StorageNodeSettingsState> StorageNodes { get; set; } = new List<StorageNodeSettingsState>();
    }
}
