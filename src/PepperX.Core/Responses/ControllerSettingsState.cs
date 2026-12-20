namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// A controller and the settings of the cluster.
    /// </summary>
    public class ControllerSettingsState
    {
        /// <summary>
        /// Identifier of the controller.
        /// </summary>
        public string NodeId { get; set; } = String.Empty;

        /// <summary>
        /// Its host name.
        /// </summary>
        public string Hostname { get; set; } = String.Empty;

        /// <summary>
        /// Whether it uses the latest revision.
        /// </summary>
        public ControllerSettingsStateEnum State { get; set; } = ControllerSettingsStateEnum.Pending;

        /// <summary>
        /// Settings, by their path in the settings file, that take effect when it starts again. Never null.
        /// </summary>
        public List<string> RestartRequired { get; set; } = new List<string>();

        /// <summary>
        /// Why it could not apply them, with the state Failed. Null otherwise.
        /// </summary>
        public string? Error { get; set; } = null;
    }
}
