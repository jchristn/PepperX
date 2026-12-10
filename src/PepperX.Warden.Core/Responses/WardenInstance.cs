namespace PepperX.Warden.Core.Responses
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A Warden replica (W14.5), from the heartbeat lease every replica renews in the shared database. Returned by
    /// <c>GET /v1.0/proxy/instances</c>.
    /// </summary>
    public class WardenInstance
    {
        /// <summary>
        /// Instance ID: the replica's lease holder ID (its host name plus a random suffix).
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// The replica's host name (in compose, the container's host name).
        /// </summary>
        public string Hostname { get; set; } = String.Empty;

        /// <summary>
        /// The replica's version, which every replica publishes with its heartbeat. Null only for a replica running a
        /// build that does not publish it.
        /// </summary>
        public string? Version { get; set; } = null;

        /// <summary>
        /// True for the replica that answered this request. Behind a load balancer, two requests can be answered by
        /// different replicas, so a client that also lists nodes should mark the replica named by
        /// <c>ProxyNode.ReportedBy</c> instead.
        /// </summary>
        public bool Self { get; set; } = false;

        /// <summary>
        /// True while the heartbeat lease has not expired.
        /// </summary>
        public bool Alive { get; set; } = false;

        /// <summary>
        /// Whether the replica is shutting down: reporting not ready and finishing its in-flight work. A drain made on
        /// the edge Switchboard is not visible to Warden.
        /// </summary>
        public bool Draining { get; set; } = false;

        /// <summary>
        /// When the replica first wrote its heartbeat (UTC).
        /// </summary>
        public DateTime? StartedUtc { get; set; } = null;

        /// <summary>
        /// The last heartbeat (UTC).
        /// </summary>
        public DateTime? LastHeartbeatUtc { get; set; } = null;

        /// <summary>
        /// When the heartbeat expires (UTC).
        /// </summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>
        /// The singleton leases the replica holds now, such as <c>maintenance</c> and <c>reconciler</c>.
        /// </summary>
        public List<string> Leases { get; set; } = new List<string>();
    }
}
