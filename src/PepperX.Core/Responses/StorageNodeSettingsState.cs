namespace PepperX.Core.Responses
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// A separate storage node and the settings of the cluster that concern storage nodes.
    /// </summary>
    public class StorageNodeSettingsState
    {
        /// <summary>
        /// Identifier of the storage node.
        /// </summary>
        public string StorageNodeId { get; set; } = String.Empty;

        /// <summary>
        /// Its host name.
        /// </summary>
        public string Hostname { get; set; } = String.Empty;

        /// <summary>
        /// Whether it uses them.
        /// </summary>
        public ControllerSettingsStateEnum State { get; set; } = ControllerSettingsStateEnum.Pending;

        /// <summary>
        /// Why it did not take them, with the state Failed. Null otherwise.
        /// </summary>
        public string? Error { get; set; } = null;
    }
}
