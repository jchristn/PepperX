namespace Test.Shared.Suites.Redis8
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Http;
    using System.Net.WebSockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Server.Api.Websockets;
    using Touchstone.Core;

    /// <summary>
    /// T-R8P (M11A-04, M11B-04, M11C-03, M11D-03): the Redis 8 types on every protocol. For JSON, Bloom, Cuckoo,
    /// Count-min, Top-K, t-digest, time series, and vector sets: commands over RESP, REST <c>/command</c>,
    /// WebSocket <c>Command</c>, and MCP <c>pepperx_command</c> reach the same engine; the value's envelope reads the
    /// same over REST, S3, WebSockets, and MCP, and writes back over each to an equal value. Built for Durable and
    /// retargeted to Memory.
    /// </summary>
    public static class Redis8ProtocolSuite
    {
        private const string Suite = "Redis8Protocol";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            int n = 1;
            foreach (Redis8Sample sample in Redis8Sample.All)
            {
                Redis8Sample s = sample;
                string id = "T-R8P-" + (n++).ToString("00", System.Globalization.CultureInfo.InvariantCulture);
                cases.Add(new TestCaseDescriptor(Suite, id, id + ": Commands over RESP, REST, WebSocket, and MCP reach the " + s.Type + " engine", ct => ReachAsync(s, ct), skipReason: skip));
            }
            foreach (Redis8Sample sample in Redis8Sample.All)
            {
                Redis8Sample s = sample;
                string id = "T-R8P-" + (n++).ToString("00", System.Globalization.CultureInfo.InvariantCulture);
                cases.Add(new TestCaseDescriptor(Suite, id, id + ": " + s.Type + " envelope read and written over REST, S3, WebSockets, and MCP", ct => EnvelopeAsync(s, ct), skipReason: skip));
            }
            return new TestSuiteDescriptor(Suite, "T-R8P: Redis 8 types on every protocol", cases);
        }

        /// <summary>
        /// On the current target: create a value over REST and read it over REST, WebSocket <c>Command</c>, and MCP
        /// <c>pepperx_command</c>; create one over WebSocket and MCP and read it over REST; create one over RESP
        /// (database 9) and read it over REST from the container <c>resp9</c>.
        /// </summary>
        /// <param name="s">Sample.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal static async Task ReachAsync(Redis8Sample s, CancellationToken ct)
        {
            string c = await DataTypeApi.NewContainerAsync(ct).ConfigureAwait(false);
            string expected;
            try
            {
                await s.CreateAsync(c, "v", ct).ConfigureAwait(false);
                expected = await s.ReadAsync(c, "v", ct).ConfigureAwait(false);
                Check.Equal(s.RedisType, (await DataTypeApi.ReplyAsync(c, "v", "TYPE", Array.Empty<object?>(), ct).ConfigureAwait(false)).GetString(), "TYPE over REST");

                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct).ConfigureAwait(false))
                {
                    WsResponseEnvelope r = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "r", Operation = "Command", Container = c, Key = "v", Body = new { Command = s.Read[0], Arguments = Redis8Sample.Tail(s.Read) } }, ct).ConfigureAwait(false);
                    Check.True(r.Success, "WebSocket read: " + CommandInterfaceSuite.Json(r.Error));
                    Check.Equal(Canonical(expected), Canonical(DataTypeApi.Parse(CommandInterfaceSuite.Json(r.Result)).GetProperty("Reply").GetRawText()), "WebSocket Command reply");
                    int i = 0;
                    foreach (object[] command in s.Create)
                    {
                        WsResponseEnvelope w = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "w" + i++, Operation = "Command", Container = c, Key = "w", Body = new { Command = command[0], Arguments = Redis8Sample.Tail(command) } }, ct).ConfigureAwait(false);
                        Check.True(w.Success, "WebSocket write: " + CommandInterfaceSuite.Json(w.Error));
                    }
                    Check.Equal(expected, await s.ReadAsync(c, "w", ct).ConfigureAwait(false), "written over WebSocket, read over REST");
                }

                JsonElement mcp = CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_command", McpCommand(c, "v", s.Read), ct).ConfigureAwait(false));
                Check.Equal(Canonical(expected), Canonical(mcp.GetProperty("Reply").GetRawText()), "MCP pepperx_command reply");
                foreach (object[] command in s.Create)
                {
                    CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_command", McpCommand(c, "m", command), ct).ConfigureAwait(false));
                }
                Check.Equal(expected, await s.ReadAsync(c, "m", ct).ConfigureAwait(false), "written over MCP, read over REST");
            }
            finally
            {
                await DataTypeApi.DeleteContainerAsync(c, ct).ConfigureAwait(false);
            }

            RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
            string key = "r8p" + Guid.NewGuid().ToString("N").Substring(0, 10);
            using (RawResp px = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct).ConfigureAwait(false))
            {
                await px.CommandAsync("SELECT", "9").ConfigureAwait(false);
                try
                {
                    foreach (object[] command in s.Create)
                    {
                        string reply = await px.CommandAsync(Redis8Sample.RespArgs(command, key)).ConfigureAwait(false);
                        Check.False(reply.StartsWith("-", StringComparison.Ordinal), "RESP " + command[0] + ": " + reply);
                    }
                    Check.Equal("+" + s.RedisType + "\r\n", await px.CommandAsync("TYPE", key).ConfigureAwait(false), "TYPE over RESP");
                    Check.Equal(expected, await s.ReadAsync("resp9", key, ct).ConfigureAwait(false), "written over RESP, read over REST from resp9");
                }
                finally
                {
                    await px.CommandAsync("DEL", key).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// On the current target: the envelope of a value is the same over REST GET, S3 GetObject, WebSocket
        /// <c>ObjectRead</c>, and MCP <c>pepperx_object_read</c>; writing it back over REST PUT, S3 PutObject,
        /// WebSocket <c>ObjectWrite</c>, and MCP <c>pepperx_object_write</c> gives a value of the same type, the same
        /// read reply, and the same envelope.
        /// </summary>
        /// <param name="s">Sample.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal static async Task EnvelopeAsync(Redis8Sample s, CancellationToken ct)
        {
            string c = await DataTypeApi.NewContainerAsync(ct).ConfigureAwait(false);
            try
            {
                await s.CreateAsync(c, "v", ct).ConfigureAwait(false);
                string expected = await s.ReadAsync(c, "v", ct).ConfigureAwait(false);
                string envelope = (await DataTypeApi.ReadEnvelopeAsync(c, "v", String.Empty, ct).ConfigureAwait(false)).GetRawText();
                Check.Equal(s.Type, DataTypeApi.Parse(envelope).GetProperty("Type").GetString(), "envelope Type");

                await DataTypeApi.PutEnvelopeAsync(c, "rest", envelope, 201, ct).ConfigureAwait(false);
                await SameAsync(s, c, "rest", expected, envelope, "REST PUT", ct).ConfigureAwait(false);

                using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct).ConfigureAwait(false))
                {
                    using (GetObjectResponse get = await s3.GetObjectAsync(c, "v", ct).ConfigureAwait(false))
                    using (StreamReader reader = new StreamReader(get.ResponseStream))
                    {
                        Check.Equal(envelope, await reader.ReadToEndAsync(ct).ConfigureAwait(false), "S3 GetObject body");
                        Check.Equal(DataTypeApi.EnvelopeType, get.Headers.ContentType, "S3 content type");
                        Check.Equal(s.Type, get.Metadata["x-amz-meta-pepperx-value-type"], "S3 value-type metadata");
                    }
                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = c, Key = "s3", ContentBody = envelope, ContentType = DataTypeApi.EnvelopeType }, ct).ConfigureAwait(false);
                }
                await SameAsync(s, c, "s3", expected, envelope, "S3 PutObject", ct).ConfigureAwait(false);

                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct).ConfigureAwait(false))
                {
                    WsResponseEnvelope r = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "r", Operation = "ObjectRead", Container = c, Key = "v" }, ct).ConfigureAwait(false);
                    Check.True(r.Success, "WebSocket ObjectRead: " + CommandInterfaceSuite.Json(r.Error));
                    JsonElement result = DataTypeApi.Parse(CommandInterfaceSuite.Json(r.Result));
                    Check.Equal(s.Type, result.GetProperty("ValueType").GetString(), "WebSocket ValueType");
                    Check.Equal(Canonical(envelope), Canonical(result.GetProperty("Value").GetRawText()), "WebSocket envelope");
                    WsResponseEnvelope w = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "w", Operation = "ObjectWrite", Container = c, Key = "ws", Body = new { Value = JsonDocument.Parse(envelope).RootElement } }, ct).ConfigureAwait(false);
                    Check.True(w.Success, "WebSocket ObjectWrite: " + CommandInterfaceSuite.Json(w.Error));
                }
                await SameAsync(s, c, "ws", expected, envelope, "WebSocket ObjectWrite", ct).ConfigureAwait(false);

                JsonElement mcp = CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_object_read", "{\"container\":\"" + c + "\",\"key\":\"v\"}", ct).ConfigureAwait(false));
                Check.Equal(s.Type, mcp.GetProperty("ValueType").GetString(), "MCP ValueType");
                Check.Equal(Canonical(envelope), Canonical(mcp.GetProperty("Value").GetRawText()), "MCP envelope");
                JsonElement written = CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_object_write", "{\"container\":\"" + c + "\",\"key\":\"mcp\",\"value\":" + envelope + "}", ct).ConfigureAwait(false));
                Check.Equal(s.Type, written.GetProperty("ValueType").GetString(), "MCP write ValueType");
                await SameAsync(s, c, "mcp", expected, envelope, "MCP pepperx_object_write", ct).ConfigureAwait(false);
            }
            finally
            {
                await DataTypeApi.DeleteContainerAsync(c, ct).ConfigureAwait(false);
            }
        }

        private static async Task SameAsync(Redis8Sample s, string c, string key, string expected, string envelope, string how, CancellationToken ct)
        {
            Check.Equal(s.RedisType, (await DataTypeApi.ReplyAsync(c, key, "TYPE", Array.Empty<object?>(), ct).ConfigureAwait(false)).GetString(), how + ": TYPE");
            Check.Equal(expected, await s.ReadAsync(c, key, ct).ConfigureAwait(false), how + ": read reply");
            Check.Equal(envelope, (await DataTypeApi.ReadEnvelopeAsync(c, key, String.Empty, ct).ConfigureAwait(false)).GetRawText(), how + ": envelope");
        }

        private static string Canonical(string json)
        {
            // The same JSON in one spelling (WebSocket frames escape quotes inside strings as \u0022).
            return JsonSerializer.Serialize(DataTypeApi.Parse(json));
        }

        private static string McpCommand(string container, string key, object[] command)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{\"container\":").Append(JsonSerializer.Serialize(container));
            sb.Append(",\"key\":").Append(JsonSerializer.Serialize(key));
            sb.Append(",\"command\":").Append(JsonSerializer.Serialize((string)command[0]));
            sb.Append(",\"arguments\":").Append(JsonSerializer.Serialize(Redis8Sample.Tail(command)));
            sb.Append('}');
            return sb.ToString();
        }
    }
}
