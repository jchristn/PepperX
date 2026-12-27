namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using System.Net;

    /// <summary>
    /// A host that takes NLM locks, as one principal.
    /// </summary>
    internal sealed class WardenNfsLockClient
    {
        /// <summary>
        /// The host's status monitor state in its last lock request. It changes when the host restarts.
        /// </summary>
        public int State { get; set; }

        /// <summary>
        /// Its address, or null when it is not known.
        /// </summary>
        public IPAddress? Address { get; set; }

        /// <summary>
        /// Whether it has ever answered a probe. Silence means something only from a host that has.
        /// </summary>
        public bool Answers { get; set; } = false;

        /// <summary>
        /// Whether the first probe was sent.
        /// </summary>
        public bool Probed { get; set; } = false;

        /// <summary>
        /// Probes in a row without an answer.
        /// </summary>
        public int Missed { get; set; } = 0;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="state">State.</param>
        /// <param name="address">Address, or null.</param>
        public WardenNfsLockClient(int state, IPAddress? address)
        {
            State = state;
            Address = address;
        }
    }
}
