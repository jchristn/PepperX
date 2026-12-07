namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// One node that contributed to an analytics response.
    /// </summary>
    public class AnalyticsNodeStatus
    {
        #region Public-Members

        /// <summary>Node identifier.</summary>
        public string NodeId { get; set; } = String.Empty;

        /// <summary>The newest 1-minute bucket this node has written, or null when it has written none.</summary>
        public DateTime? LastFlushUtc { get; set; } = null;

        /// <summary>Whether the node's heartbeat is current.</summary>
        public bool IsAlive { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public AnalyticsNodeStatus()
        {
        }

        #endregion
    }
}
