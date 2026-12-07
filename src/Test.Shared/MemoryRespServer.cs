namespace Test.Shared
{
    using System;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Memory;

    /// <summary>
    /// Memory-mode servers with RESP for the Memory suites' cases that go through RESP dispatch (INFO, CONFIG,
    /// denyoom), plus small readers for INFO output.
    /// </summary>
    public static class MemoryRespServer
    {
        /// <summary>
        /// Start a Memory-mode server with RESP, a memory limit, and an eviction policy.
        /// </summary>
        /// <param name="maxMemoryBytes">Limit (at least 16 MiB).</param>
        /// <param name="policy">Eviction policy by its Redis name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Server.</returns>
        public static Task<RestTestServer> StartAsync(long maxMemoryBytes, string policy, CancellationToken token)
        {
            return RestTestServer.StartAsync(TestTargetEnum.Memory, false, true, false, false, s =>
            {
                s.Storage.Memory.MaxMemoryBytes = maxMemoryBytes;
                s.Storage.Memory.EvictionPolicy = policy;
            }, token);
        }

        /// <summary>
        /// The server's memory store.
        /// </summary>
        /// <param name="server">Server.</param>
        /// <returns>Store.</returns>
        public static MemoryStore Store(RestTestServer server)
        {
            MemoryStore? store = server.Server.MemoryStore;
            if (store == null) throw new InvalidOperationException("Not a Memory-mode server.");
            return store;
        }

        /// <summary>
        /// Connect a raw RESP client.
        /// </summary>
        /// <param name="server">Server.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Client.</returns>
        public static Task<RawResp> ConnectAsync(RestTestServer server, CancellationToken token)
        {
            return RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, token);
        }

        /// <summary>
        /// The text of a bulk or verbatim reply.
        /// </summary>
        /// <param name="wire">Raw reply.</param>
        /// <returns>Payload.</returns>
        public static string Payload(string wire)
        {
            int eol = wire.IndexOf("\r\n", StringComparison.Ordinal);
            int len = Int32.Parse(wire.Substring(1, eol - 1), CultureInfo.InvariantCulture);
            string body = wire.Substring(eol + 2, len);
            if (wire[0] == '=') body = body.Substring(4);
            return body;
        }

        /// <summary>
        /// One field of INFO output, or null.
        /// </summary>
        /// <param name="info">INFO text.</param>
        /// <param name="field">Field name.</param>
        /// <returns>Value.</returns>
        public static string? Field(string info, string field)
        {
            foreach (string line in info.Split("\r\n"))
            {
                if (line.StartsWith(field + ":", StringComparison.Ordinal)) return line.Substring(field.Length + 1);
            }
            return null;
        }
    }
}
