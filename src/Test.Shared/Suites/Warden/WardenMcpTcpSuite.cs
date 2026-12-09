namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Server.DataPlane.McpTcp;
    using Touchstone.Core;

    /// <summary>
    /// W13 units: MCP over TCP framing (Content-Length and newline-delimited JSON, detected from the first byte, every
    /// split a network can make, the LSP header grammar, the size limit) and the <c>warden/authenticate</c> parameters.
    /// </summary>
    public static class WardenMcpTcpSuite
    {
        private const string _SuiteId = "WardenMcpTcp";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden MCP over TCP framing and handshake",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "ContentLength", "Content-Length frames: several per read, split at every byte, Content-Type allowed", ct => ContentLengthAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Newline", "Newline-delimited JSON: detected from the first byte, CRLF and blank lines tolerated, split at every byte", ct => NewlineAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Refused", "Bad framing fails at once: HTTP request lines, other headers, duplicate or bad lengths, non-JSON lines", ct => RefusedAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Limit", "Messages over the limit are refused before their body is read", ct => LimitAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Encode", "Replies are written in the client's framing", _ => EncodeAsync()),
                    new TestCaseDescriptor(_SuiteId, "Handshake", "warden/authenticate: token, access key pair, tenant, and refusals", _ => HandshakeAsync()),
                    new TestCaseDescriptor(_SuiteId, "Options", "McpTcpSessionOptions validates its ranges", _ => OptionsAsync())
                });
        }

        private static async Task ContentLengthAsync(CancellationToken ct)
        {
            string a = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}";
            string b = "[{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"ping\",\"params\":{\"note\":\"café ☃\"}}]";
            byte[] data = Encoding.UTF8.GetBytes(Frame(a) + "\r\n" + "Content-Length: " + Encoding.UTF8.GetByteCount(b) + "\r\nContent-Type: application/json\r\n\r\n" + b + Frame(a));
            foreach (int chunk in new int[] { 1, 2, 3, 7, 64, 100000 })
            {
                McpTcpFrameReader reader = new McpTcpFrameReader(new TrickleStream(data, chunk), McpTcpFramingEnum.Unknown, 1024 * 1024);
                Check.Equal(a, Text(await reader.ReadAsync(ct).ConfigureAwait(false)), "first frame, chunk " + chunk);
                Check.Equal(McpTcpFramingEnum.ContentLength, reader.Framing, "detected Content-Length");
                Check.Equal(b, Text(await reader.ReadAsync(ct).ConfigureAwait(false)), "second frame with Content-Type and UTF-8, chunk " + chunk);
                Check.Equal(a, Text(await reader.ReadAsync(ct).ConfigureAwait(false)), "third frame, chunk " + chunk);
                Check.True(await reader.ReadAsync(ct).ConfigureAwait(false) == null, "end of stream");
            }

            // A body larger than the initial buffer.
            string big = "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"ping\",\"params\":{\"pad\":\"" + new string('x', 100000) + "\"}}";
            McpTcpFrameReader large = new McpTcpFrameReader(new TrickleStream(Encoding.UTF8.GetBytes(Frame(big) + Frame(a)), 4096), McpTcpFramingEnum.Unknown, 1024 * 1024);
            Check.Equal(big, Text(await large.ReadAsync(ct).ConfigureAwait(false)), "a body larger than the buffer");
            Check.Equal(a, Text(await large.ReadAsync(ct).ConfigureAwait(false)), "and the frame after it");

            // The node side: framing fixed, never detected.
            McpTcpFrameReader node = new McpTcpFrameReader(new MemoryStream(Encoding.UTF8.GetBytes(Frame(a))), McpTcpFramingEnum.ContentLength, 1024);
            Check.Equal(a, Text(await node.ReadAsync(ct).ConfigureAwait(false)), "fixed Content-Length framing");
        }

        private static async Task NewlineAsync(CancellationToken ct)
        {
            string a = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}";
            string b = "[{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"ping\"}]";
            byte[] data = Encoding.UTF8.GetBytes("\r\n  " + a + "\r\n\n   \n" + b + "\n" + a + "\n");
            foreach (int chunk in new int[] { 1, 2, 5, 100000 })
            {
                McpTcpFrameReader reader = new McpTcpFrameReader(new TrickleStream(data, chunk), McpTcpFramingEnum.Unknown, 1024 * 1024);
                Check.Equal(a, Text(await reader.ReadAsync(ct).ConfigureAwait(false)), "first line, chunk " + chunk);
                Check.Equal(McpTcpFramingEnum.Newline, reader.Framing, "detected newline framing");
                Check.Equal(b, Text(await reader.ReadAsync(ct).ConfigureAwait(false)), "a batch line, chunk " + chunk);
                Check.Equal(a, Text(await reader.ReadAsync(ct).ConfigureAwait(false)), "third line, chunk " + chunk);
                Check.True(await reader.ReadAsync(ct).ConfigureAwait(false) == null, "end of stream");
            }

            McpTcpFrameReader partial = new McpTcpFrameReader(new MemoryStream(Encoding.UTF8.GetBytes(a)), McpTcpFramingEnum.Unknown, 1024);
            Check.True(await partial.ReadAsync(ct).ConfigureAwait(false) == null, "a line without its newline is not a message");
        }

        private static async Task RefusedAsync(CancellationToken ct)
        {
            await RefuseAsync("POST / HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n", "an HTTP request line", ct).ConfigureAwait(false);
            await RefuseAsync("Content-Length: 2\r\nHost: 127.0.0.1\r\n\r\n{}", "another header", ct).ConfigureAwait(false);
            await RefuseAsync("Content-Length: 2\r\nContent-Length: 2\r\n\r\n{}", "a duplicate Content-Length", ct).ConfigureAwait(false);
            await RefuseAsync("Content-Length: -2\r\n\r\n{}", "a negative length", ct).ConfigureAwait(false);
            await RefuseAsync("Content-Length: 0x10\r\n\r\n{}", "a hexadecimal length", ct).ConfigureAwait(false);
            await RefuseAsync("Content-Type: application/json\r\n\r\n{}", "no Content-Length", ct).ConfigureAwait(false);
            await RefuseAsync("Content-Length: 2" + new string(' ', 2000), "a header over 1024 bytes", ct).ConfigureAwait(false);
            await RefuseAsync("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}\nGET / HTTP/1.1\n", "a newline stream with a line that is not JSON", ct).ConfigureAwait(false);
        }

        private static async Task RefuseAsync(string text, string label, CancellationToken ct)
        {
            McpTcpFrameReader reader = new McpTcpFrameReader(new TrickleStream(Encoding.UTF8.GetBytes(text), 3), McpTcpFramingEnum.Unknown, 1024 * 1024);
            bool refused = false;
            try
            {
                while (await reader.ReadAsync(ct).ConfigureAwait(false) != null)
                {
                }
            }
            catch (McpTcpFramingException e)
            {
                refused = !e.TooLarge;
            }

            Check.True(refused, label + " is refused as bad framing");
        }

        private static async Task LimitAsync(CancellationToken ct)
        {
            string body = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\",\"params\":{\"pad\":\"" + new string('x', 2000) + "\"}}";
            McpTcpFrameReader framed = new McpTcpFrameReader(new MemoryStream(Encoding.ASCII.GetBytes("Content-Length: 99999999\r\n\r\n{")), McpTcpFramingEnum.Unknown, 1024);
            bool tooLarge = false;
            try
            {
                await framed.ReadAsync(ct).ConfigureAwait(false);
            }
            catch (McpTcpFramingException e)
            {
                tooLarge = e.TooLarge;
            }

            Check.True(tooLarge, "a Content-Length over the limit is refused from its header");

            McpTcpFrameReader line = new McpTcpFrameReader(new TrickleStream(Encoding.UTF8.GetBytes(body + "\n"), 512), McpTcpFramingEnum.Unknown, 1024);
            tooLarge = false;
            try
            {
                await line.ReadAsync(ct).ConfigureAwait(false);
            }
            catch (McpTcpFramingException e)
            {
                tooLarge = e.TooLarge;
            }

            Check.True(tooLarge, "a line over the limit is refused before its newline");

            McpTcpFrameReader fits = new McpTcpFrameReader(new MemoryStream(Encoding.UTF8.GetBytes(Frame(body))), McpTcpFramingEnum.Unknown, body.Length);
            Check.Equal(body, Text(await fits.ReadAsync(ct).ConfigureAwait(false)), "a message exactly at the limit is read");
            Check.Throws<ArgumentOutOfRangeException>(() => new McpTcpFrameReader(new MemoryStream(), McpTcpFramingEnum.Unknown, 10), "a limit under 1024");
        }

        private static Task EncodeAsync()
        {
            string json = "{\"a\":\"é\"}";
            Check.Equal("Content-Length: 10\r\n\r\n" + json, Encoding.UTF8.GetString(McpTcpFraming.Encode(json, McpTcpFramingEnum.ContentLength)), "Content-Length counts UTF-8 bytes");
            Check.Equal(json + "\n", Encoding.UTF8.GetString(McpTcpFraming.Encode(json, McpTcpFramingEnum.Newline)), "newline framing");
            Check.Equal("Content-Length: 10\r\n\r\n" + json, Encoding.UTF8.GetString(McpTcpFraming.Encode(json, McpTcpFramingEnum.Unknown)), "unknown framing writes Content-Length");
            return Task.CompletedTask;
        }

        private static Task HandshakeAsync()
        {
            string? error;
            AuthenticationRequest? request = McpTcpHandshake.Build(JsonNode.Parse("{\"token\":\"tok\"}"), "10.1.2.3", true, out error);
            Check.NotNull(request, "a token: " + error);
            Check.Equal("Bearer tok", request!.Header("Authorization"), "the token is a bearer token");
            Check.Equal(ProtocolEnum.McpTcp, request.Protocol, "protocol");
            Check.Equal("warden/authenticate", request.Method, "method");
            Check.Equal("/mcp-tcp", request.Path, "path");
            Check.Equal("10.1.2.3", request.SourceIp, "source address");
            Check.True(request.IsTls, "TLS carried");

            request = McpTcpHandshake.Build(JsonNode.Parse("{\"accessKey\":\"AK\",\"secretKey\":\"SK\",\"tenantGuid\":\"ten_1\"}"), null, false, out error);
            Check.NotNull(request, "an access key pair: " + error);
            Check.Equal("AK", request!.Header("x-access-key"), "access key");
            Check.Equal("SK", request.Header("x-secret-key"), "secret key");
            Check.Equal("ten_1", request.Header("x-tenant-guid"), "tenant");
            Check.Equal(null, request.Header("Authorization"), "no bearer");

            Refused("null", "no params object");
            Refused("[]", "an array");
            Refused("{}", "no credentials");
            Refused("{\"accessKey\":\"AK\"}", "an access key without a secret");
            Refused("{\"token\":\"t\",\"accessKey\":\"AK\",\"secretKey\":\"SK\"}", "both forms");
            Refused("{\"token\":5}", "a token that is not a string");
            Refused("{\"token\":\"  \"}", "an empty token");
            Refused("{\"email\":\"a@b.c\",\"password\":\"p\"}", "email and password");
            Refused("{\"token\":\"t\",\"x-api-key\":\"k\"}", "an unknown parameter");
            return Task.CompletedTask;
        }

        private static void Refused(string parameters, string label)
        {
            string? error;
            AuthenticationRequest? request = McpTcpHandshake.Build(JsonNode.Parse(parameters), null, false, out error);
            Check.True(request == null, label + " is refused");
            Check.True(!String.IsNullOrEmpty(error) && error!.StartsWith("Invalid params", StringComparison.Ordinal), label + " says why: " + error);
        }

        private static Task OptionsAsync()
        {
            McpTcpSessionOptions options = new McpTcpSessionOptions();
            Check.Equal(16L * 1024 * 1024, options.MaxMessageBytes, "default message limit");
            Check.Equal(32L * 1024 * 1024, options.MaxReplyBytes, "default reply limit");
            Check.Equal(30000, options.AuthenticateTimeoutMs, "default authenticate timeout");
            Check.False(options.IsTls, "plaintext by default");
            Check.Throws<ArgumentOutOfRangeException>(() => options.MaxMessageBytes = 10, "message limit minimum");
            Check.Throws<ArgumentOutOfRangeException>(() => options.MaxReplyBytes = 10, "reply limit minimum");
            Check.Throws<ArgumentOutOfRangeException>(() => options.AuthenticateTimeoutMs = -1, "timeout minimum");
            Check.Throws<ArgumentOutOfRangeException>(() => options.AuthenticateTimeoutMs = 3600001, "timeout maximum");
            options.AuthenticateTimeoutMs = 0;
            Check.Equal(0, options.AuthenticateTimeoutMs, "0 disables the timeout");
            return Task.CompletedTask;
        }

        private static string Frame(string json)
        {
            return "Content-Length: " + Encoding.UTF8.GetByteCount(json) + "\r\n\r\n" + json;
        }

        private static string? Text(byte[]? body)
        {
            return body == null ? null : Encoding.UTF8.GetString(body);
        }
    }
}
