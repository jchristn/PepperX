namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Serialization;
    using PepperX.Core.Settings;
    using Touchstone.Core;

    /// <summary>
    /// PROXY protocol v2 on the RESP and MCP over TCP listeners (HA_PLAN H-08): settings, validation, and the real
    /// client address behind a TCP load balancer.
    /// </summary>
    public static class ProxyProtocolSuite
    {
        private const string Suite = "ProxyProtocol";
        private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

        /// <summary>
        /// Build the PROXY protocol suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: Suite,
                displayName: "PROXY protocol v2 (RESP, MCP over TCP)",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(Suite, "SettingsDefaults", "Off by default, trusting no one, on both listeners", ct =>
                    {
                        PepperXSettings settings = new PepperXSettings();
                        Check.False(settings.Resp.ProxyProtocol.Enabled, "RESP off by default");
                        Check.False(settings.Mcp.ProxyProtocol.Enabled, "MCP TCP off by default");
                        Check.Equal(0, settings.Resp.ProxyProtocol.TrustedProxies.Count, "no trusted proxies");
                        Check.Equal(5000, settings.Resp.ProxyProtocol.HeaderTimeoutMs, "header timeout");
                        settings.Resp.ProxyProtocol.HeaderTimeoutMs = 1;
                        Check.Equal(100, settings.Resp.ProxyProtocol.HeaderTimeoutMs, "clamped low");
                        string? error;
                        Check.True(settings.Validate(out error), "defaults validate: " + error);
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor(Suite, "SettingsValidation", "Bad trusted proxy entries, and enabled with none, are refused naming the field", ct =>
                    {
                        string? error;
                        PepperXSettings settings = new PepperXSettings();
                        settings.Resp.ProxyProtocol.TrustedProxies = new List<string> { "172.16.0.0/12", "10.0.0.5", "fd00::/8" };
                        settings.Resp.ProxyProtocol.Enabled = true;
                        Check.True(settings.Validate(out error), "valid entries: " + error);

                        settings.Resp.ProxyProtocol.TrustedProxies.Add("switchboard");
                        Check.False(settings.Validate(out error), "a host name is refused");
                        Check.True(error!.Contains("Resp.ProxyProtocol.TrustedProxies", StringComparison.Ordinal), error);

                        settings.Resp.ProxyProtocol.TrustedProxies = new List<string> { "10.0.0.0/33" };
                        Check.False(settings.Validate(out error), "an IPv4 prefix over 32 is refused");

                        settings = new PepperXSettings();
                        settings.Mcp.ProxyProtocol.Enabled = true;
                        Check.False(settings.Validate(out error), "enabled with no trusted proxies is refused");
                        Check.True(error!.Contains("Mcp.ProxyProtocol.TrustedProxies", StringComparison.Ordinal), error);
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor(Suite, "SettingsJson", "The settings file round-trips the ProxyProtocol blocks", ct =>
                    {
                        PepperXSettings settings = new PepperXSettings();
                        settings.Resp.ProxyProtocol.Enabled = true;
                        settings.Resp.ProxyProtocol.TrustedProxies = new List<string> { "172.16.0.0/12" };
                        settings.Mcp.ProxyProtocol.HeaderTimeoutMs = 2500;
                        PepperXSerializer serializer = new PepperXSerializer();
                        string json = serializer.SerializeJson(settings, true) ?? "{}";
                        PepperXSettings back = serializer.DeserializeJson<PepperXSettings>(json)!;
                        Check.True(back.Resp.ProxyProtocol.Enabled, "Resp.ProxyProtocol.Enabled");
                        Check.Equal("172.16.0.0/12", back.Resp.ProxyProtocol.TrustedProxies.Single(), "trusted proxies");
                        Check.Equal(2500, back.Mcp.ProxyProtocol.HeaderTimeoutMs, "MCP header timeout");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor(Suite, "RespClientList", "Behind a trusted proxy, CLIENT INFO and CLIENT LIST show the client's address", async ct =>
                    {
                        await using RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Memory, false, true, false, false, s =>
                        {
                            s.Resp.ProxyProtocol.Enabled = true;
                            s.Resp.ProxyProtocol.TrustedProxies = new List<string> { "127.0.0.0/8" };
                        }, ct);

                        using TcpClient tcp = new TcpClient();
                        await tcp.ConnectAsync(IPAddress.Loopback, server.RespPort, ct);
                        NetworkStream stream = tcp.GetStream();
                        byte[] header = Header(new IPEndPoint(IPAddress.Parse("203.0.113.7"), 4567), new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6379));
                        await stream.WriteAsync(header.Concat(Resp("CLIENT", "INFO")).ToArray(), ct);
                        string info = await ReadUntilAsync(stream, "\n\r\n", ct);
                        Check.True(info.Contains("addr=203.0.113.7:4567 ", StringComparison.Ordinal), "CLIENT INFO addr: " + info);
                        Check.True(info.Contains("laddr=10.0.0.1:6379 ", StringComparison.Ordinal), "CLIENT INFO laddr: " + info);

                        using RawResp direct = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct);
                        string list = await direct.CommandAsync("CLIENT", "LIST");
                        Check.True(list.Contains("addr=203.0.113.7:4567 ", StringComparison.Ordinal), "CLIENT LIST shows the proxied client: " + list);
                        Check.True(list.Contains("addr=127.0.0.1:", StringComparison.Ordinal), "a trusted peer without a header is a direct client: " + list);
                    }),

                    new TestCaseDescriptor(Suite, "RespOffByDefault", "With default settings a header is never honoured", async ct =>
                    {
                        await using RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Memory, false, true, false, false, null, ct);
                        using TcpClient tcp = new TcpClient();
                        await tcp.ConnectAsync(IPAddress.Loopback, server.RespPort, ct);
                        await tcp.GetStream().WriteAsync(Header(new IPEndPoint(IPAddress.Parse("203.0.113.7"), 4567), new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6379)), ct);
                        await Task.Delay(200, ct);

                        using RawResp direct = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct);
                        string list = await direct.CommandAsync("CLIENT", "LIST");
                        Check.False(list.Contains("203.0.113.7", StringComparison.Ordinal), "the header's address is not used: " + list);
                    }),

                    new TestCaseDescriptor(Suite, "McpTcpBehindProxy", "MCP over TCP accepts a trusted header and answers initialize", async ct =>
                    {
                        await using RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Memory, false, false, false, true, s =>
                        {
                            s.Mcp.ProxyProtocol.Enabled = true;
                            s.Mcp.ProxyProtocol.TrustedProxies = new List<string> { "127.0.0.1" };
                        }, ct);

                        using TcpClient tcp = new TcpClient();
                        await tcp.ConnectAsync(IPAddress.Loopback, server.McpTcpPort, ct);
                        NetworkStream stream = tcp.GetStream();
                        byte[] header = Header(new IPEndPoint(IPAddress.Parse("203.0.113.7"), 4567), new IPEndPoint(IPAddress.Parse("10.0.0.1"), 8004));
                        string init = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\",\"capabilities\":{},\"clientInfo\":{\"name\":\"touchstone\",\"version\":\"1\"}}}\n";
                        await stream.WriteAsync(header.Concat(Encoding.UTF8.GetBytes(init)).ToArray(), ct);
                        string reply = await ReadUntilAsync(stream, "\n", ct);
                        Check.True(reply.Contains("\"protocolVersion\"", StringComparison.Ordinal), "initialize answered after the header: " + reply);
                    }),
                });
        }

        private static byte[] Resp(params string[] args)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append('*').Append(args.Length).Append("\r\n");
            foreach (string arg in args) sb.Append('$').Append(Encoding.UTF8.GetByteCount(arg)).Append("\r\n").Append(arg).Append("\r\n");
            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        private static async Task<string> ReadUntilAsync(NetworkStream stream, string terminator, CancellationToken token)
        {
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(Wait);
            StringBuilder text = new StringBuilder();
            byte[] buffer = new byte[4096];
            while (!text.ToString().EndsWith(terminator, StringComparison.Ordinal))
            {
                int read = await stream.ReadAsync(buffer, timeout.Token);
                if (read == 0) break;
                text.Append(Encoding.UTF8.GetString(buffer, 0, read));
            }

            return text.ToString();
        }

        /// <summary>
        /// A PROXY protocol v2 header for a TCP4 connection (the layout Switchboard sends), with a custom TLV.
        /// </summary>
        private static byte[] Header(IPEndPoint source, IPEndPoint destination)
        {
            List<byte> header = new List<byte> { 0x0D, 0x0A, 0x0D, 0x0A, 0x00, 0x0D, 0x0A, 0x51, 0x55, 0x49, 0x54, 0x0A, 0x21, 0x11 };
            List<byte> body = new List<byte>();
            body.AddRange(source.Address.GetAddressBytes());
            body.AddRange(destination.Address.GetAddressBytes());
            body.Add((byte)(source.Port >> 8));
            body.Add((byte)(source.Port & 0xFF));
            body.Add((byte)(destination.Port >> 8));
            body.Add((byte)(destination.Port & 0xFF));
            byte[] tlv = Encoding.ASCII.GetBytes("pepperx");
            body.Add(0xE0);
            body.Add(0x00);
            body.Add((byte)tlv.Length);
            body.AddRange(tlv);
            header.Add((byte)(body.Count >> 8));
            header.Add((byte)(body.Count & 0xFF));
            header.AddRange(body);
            return header.ToArray();
        }
    }
}
