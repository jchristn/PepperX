namespace PepperX.Core.Models
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Helpers;

    /// <summary>
    /// A registered cluster node and its most recent heartbeat. Nodes are stateless protocol handlers;
    /// this record exists so the cluster can identify live nodes and reclaim leases held by dead ones.
    /// </summary>
    public class NodeRecord
    {
        #region Public-Members

        /// <summary>
        /// Node identifier (prefix <c>nod_</c>). Never null or empty.
        /// </summary>
        public string Id
        {
            get
            {
                return _Id;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(Id));
                _Id = value;
            }
        }

        /// <summary>
        /// Host name reported by the node. May be null.
        /// </summary>
        public string? Hostname { get; set; } = null;

        /// <summary>
        /// UTC time the node process started.
        /// </summary>
        public DateTime StartedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// UTC time of the node's most recent heartbeat.
        /// </summary>
        public DateTime LastHeartbeatUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// UTC time the node record was created.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Software version, empty when it never said.
        /// </summary>
        public string Version { get; set; } = String.Empty;

        /// <summary>
        /// Whether it takes part in repair, drains, and rebalancing.
        /// </summary>
        public bool RunsBackgroundJobs { get; set; } = false;

        /// <summary>
        /// Protocols that it listens on.
        /// </summary>
        public List<string> Protocols { get; set; } = new List<string>();

        /// <summary>
        /// What this node's build understands (archive/FILE_PROTOCOLS_PLAN.md FP1.7), for example <c>content-forms-1</c>. Empty for a
        /// node from before 0.7.0.
        /// </summary>
        public List<string> Capabilities { get; set; } = new List<string>();

        /// <summary>
        /// Storage node that it runs itself, or null.
        /// </summary>
        public string? InProcessStorageNodeId { get; set; } = null;

        /// <summary>
        /// The settings for storage nodes and repair that this controller uses, by name. They should be the same on every controller.
        /// </summary>
        public Dictionary<string, long> StorageSettings { get; set; } = new Dictionary<string, long>();

        #endregion

        #region Private-Members

        private string _Id = IdGenerator.GenerateNodeId();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a node record. The identifier defaults to a generated value.
        /// </summary>
        public NodeRecord()
        {
        }

        #endregion
    }
}
