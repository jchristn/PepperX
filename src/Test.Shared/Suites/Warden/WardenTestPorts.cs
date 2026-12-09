namespace Test.Shared.Suites.Warden
{
    using System.Net;
    using System.Net.Sockets;

    /// <summary>
    /// Free TCP ports on 127.0.0.1 for Warden tests.
    /// </summary>
    public static class WardenTestPorts
    {
        /// <summary>
        /// A port that was free a moment ago.
        /// </summary>
        /// <returns>The port.</returns>
        public static int Free()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }
    }
}
