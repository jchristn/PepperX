namespace PepperX.Warden.Server.DataPlane
{
    using System.Collections.Generic;

    /// <summary>
    /// What applying new settings to the running data plane did (W14.2).
    /// </summary>
    public class DataPlaneApplyResult
    {
        /// <summary>
        /// Switchboard's warnings from the apply, as <c>code: message</c>. Never null.
        /// </summary>
        public List<string> Warnings { get; set; } = new List<string>();

        /// <summary>
        /// Settings that changed but take effect only after a restart (listener addresses, ports, TLS, inbound PROXY
        /// v2, trusted proxies, and enabling or disabling a surface). Never null.
        /// </summary>
        public List<string> RestartRequired { get; set; } = new List<string>();
    }
}
