namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Serialization;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// A node in an analytics response (M25.4): its id and name, the newest 1-minute bucket it flushed, and whether it is alive. Carries both the window form (<c>NodeId</c>, <c>LastFlushUtc</c>, <c>IsAlive</c>) and the catalog form (<c>Id</c>, <c>Name</c>, <c>Live</c>).
    /// </summary>
    public class AnalyticsNodeStatus
    {
        #region Public-Members

        /// <summary>
        /// Node id.
        /// </summary>
        public string NodeId { get; set; } = String.Empty;

        /// <summary>
        /// Node id (catalog form).
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// Node name: the host name when known, else the id.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Start of the newest 1-minute bucket the node flushed, or null when it has none.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public DateTime? LastFlushUtc { get; set; } = null;

        /// <summary>
        /// Whether the node is alive (the <c>nodes</c> heartbeat in Durable mode; always true in Memory mode).
        /// </summary>
        public bool IsAlive { get; set; } = false;

        /// <summary>
        /// Same as <see cref="IsAlive"/> (catalog form).
        /// </summary>
        public bool Live { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsNodeStatus()
        {
        }

        #endregion
    }
}
