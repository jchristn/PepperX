namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// Health details of a node.
    /// </summary>
    public class HealthInfo
    {
        #region Public-Members

        /// <summary>Health status, <c>Healthy</c> when the node answers.</summary>
        public string Status { get; set; } = String.Empty;

        /// <summary>Product name.</summary>
        public string Product { get; set; } = String.Empty;

        /// <summary>Server version.</summary>
        public string Version { get; set; } = String.Empty;

        /// <summary>The node's mode.</summary>
        public ServerModeEnum Mode { get; set; } = ServerModeEnum.Durable;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate empty health details.
        /// </summary>
        public HealthInfo()
        {
        }

        #endregion
    }
}
