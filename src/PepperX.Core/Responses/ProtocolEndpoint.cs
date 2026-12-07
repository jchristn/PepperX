namespace PepperX.Core.Responses
{
    using System;

    /// <summary>
    /// One protocol listener.
    /// </summary>
    public class ProtocolEndpoint
    {
        #region Public-Members

        /// <summary>
        /// Protocol name.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Whether the listener is enabled on this node.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Hostname the listener is bound to.
        /// </summary>
        public string Hostname { get; set; } = String.Empty;

        /// <summary>
        /// Port the listener is bound to.
        /// </summary>
        public int Port { get; set; } = 0;

        /// <summary>
        /// URI scheme clients should use.
        /// </summary>
        public string Scheme { get; set; } = String.Empty;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty protocol endpoint.
        /// </summary>
        public ProtocolEndpoint()
        {
        }

        /// <summary>
        /// Instantiate a protocol endpoint.
        /// </summary>
        /// <param name="name">Protocol name.</param>
        /// <param name="enabled">Whether the listener is enabled.</param>
        /// <param name="hostname">Hostname.</param>
        /// <param name="port">Port.</param>
        /// <param name="scheme">URI scheme.</param>
        public ProtocolEndpoint(string name, bool enabled, string hostname, int port, string scheme)
        {
            Name = name ?? String.Empty;
            Enabled = enabled;
            Hostname = hostname ?? String.Empty;
            Port = port;
            Scheme = scheme ?? String.Empty;
        }

        #endregion
    }
}
