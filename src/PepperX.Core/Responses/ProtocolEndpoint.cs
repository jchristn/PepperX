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
        /// Whether the controller started with the listener. It differs from <see cref="Enabled"/> after the setting was
        /// changed, until the controller restarts.
        /// </summary>
        public bool Running { get; set; } = false;

        /// <summary>
        /// Hostname the listener is bound to.
        /// </summary>
        public string Hostname { get; set; } = String.Empty;

        /// <summary>
        /// Port the listener is bound to.
        /// </summary>
        public int Port { get; set; } = 0;

        /// <summary>
        /// Port clients connect to: the one in <c>PublicPorts</c>, or <see cref="Port"/> when none is set.
        /// </summary>
        public int PublicPort { get; set; } = 0;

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
        /// <param name="publicPort">Port clients connect to; 0 for <paramref name="port"/>.</param>
        public ProtocolEndpoint(string name, bool enabled, string hostname, int port, string scheme, int publicPort = 0)
        {
            Name = name ?? String.Empty;
            Enabled = enabled;
            Running = enabled;
            Hostname = hostname ?? String.Empty;
            Port = port;
            PublicPort = publicPort > 0 ? publicPort : port;
            Scheme = scheme ?? String.Empty;
        }

        #endregion
    }
}
