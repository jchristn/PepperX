namespace PepperX.Warden.Core.Backend
{
    using System;

    /// <summary>
    /// One PepperX node surface Warden calls directly (not through its embedded Switchboard): a host and a port.
    /// Immutable.
    /// </summary>
    public sealed class NodeEndpoint
    {
        /// <summary>
        /// Host name or address. Never null or empty.
        /// </summary>
        public string Host { get; }

        /// <summary>
        /// Port, 1 to 65535.
        /// </summary>
        public int Port { get; }

        /// <summary>
        /// The HTTP base URL, without a trailing slash, for example <c>http://10.0.0.7:8000</c> (an IPv6 address is
        /// bracketed).
        /// </summary>
        public string HttpBaseUrl
        {
            get
            {
                return "http://" + HostForUrl(Host) + ":" + Port;
            }
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="host">Host name or address.</param>
        /// <param name="port">Port, 1 to 65535.</param>
        /// <exception cref="ArgumentNullException"><paramref name="host"/> is null or empty.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="port"/> is outside 1 to 65535.</exception>
        public NodeEndpoint(string host, int port)
        {
            if (String.IsNullOrWhiteSpace(host)) throw new ArgumentNullException(nameof(host));
            if (port < 1 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port), "port must be between 1 and 65535.");
            Host = host.Trim();
            Port = port;
        }

        /// <summary>
        /// A host as it appears in a URL: an IPv6 address in brackets, anything else as it is.
        /// </summary>
        /// <param name="host">Host name or address.</param>
        /// <returns>The host for a URL.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="host"/> is null.</exception>
        public static string HostForUrl(string host)
        {
            ArgumentNullException.ThrowIfNull(host);
            if (host.Contains(':', StringComparison.Ordinal) && !host.StartsWith("[", StringComparison.Ordinal)) return "[" + host + "]";
            return host;
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return HostForUrl(Host) + ":" + Port;
        }
    }
}
