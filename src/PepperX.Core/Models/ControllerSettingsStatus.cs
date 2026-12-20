namespace PepperX.Core.Models
{
    using System.Collections.Generic;

    /// <summary>
    /// What a controller did with the settings of the cluster, as it reports it.
    /// </summary>
    public class ControllerSettingsStatus
    {
        /// <summary>
        /// Revision that it last looked at. -1 when it never reported one.
        /// </summary>
        public long Revision { get; set; } = -1;

        /// <summary>
        /// Why it could not apply them. Null when it did.
        /// </summary>
        public string? Error { get; set; } = null;

        /// <summary>
        /// Settings, by their path in the settings file, that take effect when it starts again. Never null.
        /// </summary>
        public List<string> RestartRequired { get; set; } = new List<string>();
    }
}
