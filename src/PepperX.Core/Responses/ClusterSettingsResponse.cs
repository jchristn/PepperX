namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;

    /// <summary>
    /// Settings that apply to every controller, and which controllers use them.
    /// </summary>
    public class ClusterSettingsResponse
    {
        /// <summary>
        /// Grows by one with every change. 0 when nothing was ever set for the cluster.
        /// </summary>
        public long Revision { get; set; } = 0;

        /// <summary>
        /// Values by their name in <c>PUT /v1.0/admin/settings</c>. Never null.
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
        /// The controllers. Never null.
        /// </summary>
        public List<ControllerSettingsState> Controllers { get; set; } = new List<ControllerSettingsState>();

        /// <summary>
        /// The separate storage nodes, when the interval or the speed of scrubbing is set. Those are the settings that they get. Never null.
        /// </summary>
        public List<StorageNodeSettingsState> StorageNodes { get; set; } = new List<StorageNodeSettingsState>();
    }
}
