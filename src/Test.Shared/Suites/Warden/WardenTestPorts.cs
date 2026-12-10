namespace Test.Shared.Suites.Warden
{
    using System.Net;
    using System.Net.Sockets;
    using PepperX.Warden.Server.Settings;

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

        /// <summary>
        /// Give every data-plane listener (REST, S3, WebSockets, MCP over HTTP, MCP over TCP, RESP) a free port, as
        /// the harness does, so a server never binds Warden's defaults (8000 to 8004 and 6379), which a running
        /// Docker stack or another test may hold. Whether each listener is enabled is left as it is.
        /// </summary>
        /// <param name="settings">Settings to change.</param>
        public static void UseFreeDataPlanePorts(WardenSettings settings)
        {
            settings.DataPlane.Rest.Port = Free();
            settings.DataPlane.S3.Port = Free();
            settings.DataPlane.Websockets.Port = Free();
            settings.DataPlane.McpHttp.Port = Free();
            settings.DataPlane.McpTcp.Port = Free();
            settings.DataPlane.Resp.Port = Free();
        }

        /// <summary>
        /// Send every backend surface (REST, S3, WebSockets, MCP over HTTP, MCP over TCP, RESP) to one node port, so
        /// the data plane's origins and health checks reach the test's node, never whatever listens on the defaults.
        /// </summary>
        /// <param name="settings">Settings to change.</param>
        /// <param name="nodePort">The node's port.</param>
        public static void UseNodeForEveryBackend(WardenSettings settings, int nodePort)
        {
            settings.Backend.RestPort = nodePort;
            settings.Backend.S3Port = nodePort;
            settings.Backend.WebsocketsPort = nodePort;
            settings.Backend.McpHttpPort = nodePort;
            settings.Backend.McpTcpPort = nodePort;
            settings.Backend.RespPort = nodePort;
        }
    }
}
