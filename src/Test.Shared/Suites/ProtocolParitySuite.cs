namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Net.WebSockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.Runtime;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Core.Serialization;
    using PepperX.Server.Api.Websockets;
    using StackExchange.Redis;
    using Touchstone.Core;

    /// <summary>
    /// Writes one canonical object through each protocol surface and reads it back through the others,
    /// proving that every protocol shares one semantic core.
    /// </summary>
    public static class ProtocolParitySuite
    {
        private static readonly PepperXSerializer _Serializer = new PepperXSerializer();
        private const string _Payload = "parity-payload";

        /// <summary>
        /// Build the protocol parity suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            if (!PostgresTestFixture.IsAvailable())
            {
                return new TestSuiteDescriptor("ProtocolParity", "Protocol parity", new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor("ProtocolParity", "Unavailable", "Protocol parity (database unavailable)", _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable")
                });
            }

            return new TestSuiteDescriptor(
                suiteId: "ProtocolParity",
                displayName: "Protocol parity",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor("ProtocolParity", "RestWritten", "An object written via REST reads identically on every protocol", async ct =>
                    {
                        string container = await NewContainerAsync(ct);
                        string key = "parity-rest";
                        HttpClient rest = (await SharedServer.GetAsync(ct)).Client;
                        await rest.PutAsync("/v1.0/containers/" + container + "/object?key=" + key, new StringContent(_Payload, Encoding.UTF8, "text/plain"), ct);
                        await AssertReadableEverywhereAsync(container, key, ct);
                    }),

                    new TestCaseDescriptor("ProtocolParity", "S3Written", "An object written via S3 reads identically on every protocol", async ct =>
                    {
                        string container = await NewContainerAsync(ct);
                        string key = "parity-s3";
                        using (AmazonS3Client s3 = await NewS3Async(ct))
                        {
                            await s3.PutObjectAsync(new PutObjectRequest { BucketName = container, Key = key, ContentBody = _Payload, ContentType = "text/plain" }, ct);
                        }
                        await AssertReadableEverywhereAsync(container, key, ct);
                    }),

                    new TestCaseDescriptor("ProtocolParity", "WebsocketWritten", "An object written via WebSockets reads identically on every protocol", async ct =>
                    {
                        string container = await NewContainerAsync(ct);
                        string key = "parity-ws";
                        RestTestServer server = await SharedServer.GetAsync(ct);
                        using (ClientWebSocket ws = new ClientWebSocket())
                        {
                            await ws.ConnectAsync(new Uri("ws://127.0.0.1:" + server.WsPort + "/"), ct);
                            string body = _Serializer.SerializeJson(new
                            {
                                RequestId = "p",
                                Operation = "ObjectWrite",
                                Container = container,
                                Key = key,
                                Body = new { ContentType = "text/plain", DataBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(_Payload)) }
                            }, false)!;
                            await ws.SendAsync(Encoding.UTF8.GetBytes(body), WebSocketMessageType.Text, true, ct);

                            byte[] buffer = new byte[16384];
                            await ws.ReceiveAsync(buffer, ct);
                        }
                        await AssertReadableEverywhereAsync(container, key, ct);
                    }),

                    new TestCaseDescriptor("ProtocolParity", "McpWritten", "An object written via MCP reads identically on every protocol", async ct =>
                    {
                        string container = await NewContainerAsync(ct);
                        string key = "parity-mcp";
                        await McpProtocolSuite.WriteObjectAsync(container, key, _Payload, ct);
                        await AssertReadableEverywhereAsync(container, key, ct);
                    }),

                    new TestCaseDescriptor("ProtocolParity", "RespWritten", "A value written via RESP reads identically on REST and S3", async ct =>
                    {
                        // RESP maps database indices to fixed containers, so this case verifies the RESP
                        // container rather than an arbitrary one.
                        RestTestServer server = await SharedServer.GetAsync(ct);
                        string key = "parity-resp-" + Guid.NewGuid().ToString("N");

                        ConfigurationOptions options = ConfigurationOptions.Parse("127.0.0.1:" + server.RespPort);
                        options.AbortOnConnectFail = false;
                        options.ConnectTimeout = 15000;
                        using (ConnectionMultiplexer redis = await ConnectionMultiplexer.ConnectAsync(options))
                        {
                            await redis.GetDatabase(0).StringSetAsync(key, _Payload);
                        }

                        HttpResponseMessage rest = await server.Client.GetAsync("/v1.0/containers/resp0/object?key=" + key, ct);
                        Check.Equal(_Payload, await rest.Content.ReadAsStringAsync(ct), "RESP value via REST");

                        using (AmazonS3Client s3 = await NewS3Async(ct))
                        using (GetObjectResponse get = await s3.GetObjectAsync(new GetObjectRequest { BucketName = "resp0", Key = key }, ct))
                        using (StreamReader reader = new StreamReader(get.ResponseStream))
                        {
                            Check.Equal(_Payload, await reader.ReadToEndAsync(ct), "RESP value via S3");
                        }
                    }),

                    new TestCaseDescriptor("ProtocolParity", "FileWritten", "FP4.8: an object written the way a file client writes (two partial writes through the file data path) reads identically on every protocol, RESP included, with the same attributes", async ct =>
                    {
                        // Written into the RESP container so RESP reads it too. Each registered file writer takes a turn (FP7 and
                        // FP8 add NFS and SMB).
                        RestTestServer server = await SharedServer.GetAsync(ct);
                        ConfigurationOptions first = ConfigurationOptions.Parse("127.0.0.1:" + server.RespPort);
                        first.AbortOnConnectFail = false;
                        first.ConnectTimeout = 15000;
                        using (ConnectionMultiplexer warm = await ConnectionMultiplexer.ConnectAsync(first))
                        {
                            // The first RESP command creates the resp0 container.
                            string probe = "parity-file-probe-" + Guid.NewGuid().ToString("N");
                            await warm.GetDatabase(0).StringSetAsync(probe, "x");
                            await warm.GetDatabase(0).KeyDeleteAsync(probe);
                        }
                        foreach (Test.Shared.FileProtocols.IFileTreeWriter writer in Test.Shared.FileProtocols.FileTreeWriters.All(server))
                        {
                            await using (writer)
                            {
                                string key = "parity-file-" + writer.Name + "-" + Guid.NewGuid().ToString("N");
                                await writer.WriteAsync("resp0", key, 0, Encoding.UTF8.GetBytes(_Payload.Substring(0, 7)), ct);
                                await writer.WriteAsync("resp0", key, 7, Encoding.UTF8.GetBytes(_Payload.Substring(7)), ct);
                                await AssertReadableEverywhereAsync("resp0", key, ct, false);

                                ConfigurationOptions options = ConfigurationOptions.Parse("127.0.0.1:" + server.RespPort);
                                options.AbortOnConnectFail = false;
                                options.ConnectTimeout = 15000;
                                using (ConnectionMultiplexer redis = await ConnectionMultiplexer.ConnectAsync(options))
                                {
                                    Check.Equal(_Payload, (string?)await redis.GetDatabase(0).StringGetAsync(key), "file-written value via RESP");
                                    Check.Equal((long)_Payload.Length, await redis.GetDatabase(0).StringLengthAsync(key), "STRLEN of a file-written value");
                                    await redis.GetDatabase(0).KeyDeleteAsync(key);

                                    // A piece list with a hole reads over RESP as over S3: the hole as zero bytes.
                                    string pieces = key + "-pieces";
                                    byte[] head = Test.Shared.FileProtocols.FileTree.Pattern(5000, 3);
                                    byte[] tail = Encoding.UTF8.GetBytes("tail-bytes");
                                    await writer.WriteAsync("resp0", pieces, 0, head, ct);
                                    await writer.WriteAsync("resp0", pieces, 20000, tail, ct);
                                    byte[] expected = new byte[20010];
                                    head.CopyTo(expected, 0);
                                    tail.CopyTo(expected, 20000);
                                    byte[]? whole = (byte[]?)await redis.GetDatabase(0).StringGetAsync(pieces);
                                    Check.True(whole != null && whole.AsSpan().SequenceEqual(expected), "a file-written piece list via RESP GET");
                                    byte[]? range = (byte[]?)await redis.GetDatabase(0).StringGetRangeAsync(pieces, 4990, 20004);
                                    Check.True(range != null && range.AsSpan().SequenceEqual(expected.AsSpan(4990, 15015)), "GETRANGE across the hole");
                                    await redis.GetDatabase(0).KeyDeleteAsync(pieces);
                                }
                            }
                        }
                    })
                });
        }

        private static Task AssertReadableEverywhereAsync(string container, string key, CancellationToken ct)
        {
            return AssertReadableEverywhereAsync(container, key, ct, true);
        }

        private static async Task AssertReadableEverywhereAsync(string container, string key, CancellationToken ct, bool wholeObjectWrite)
        {
            RestTestServer server = await SharedServer.GetAsync(ct);

            // FP4.1: stored on the one model whatever wrote it: an object ID, default file attributes, the payload's digests,
            // and one ETag on every surface (the MD5 for a whole-object write, the change-counter tag for a file write).
            string metaJson = await server.Client.GetStringAsync("/v1.0/containers/" + container + "/object/metadata?key=" + key, ct);
            using (System.Text.Json.JsonDocument meta = System.Text.Json.JsonDocument.Parse(metaJson))
            {
                System.Text.Json.JsonElement root = meta.RootElement;
                string md5 = Convert.ToHexString(System.Security.Cryptography.MD5.HashData(Encoding.UTF8.GetBytes(_Payload))).ToLowerInvariant();
                string etag = (root.TryGetProperty("Etag", out System.Text.Json.JsonElement e) && e.ValueKind == System.Text.Json.JsonValueKind.String ? e.GetString() : root.GetProperty("Md5").GetString()) ?? String.Empty;
                if (wholeObjectWrite) Check.Equal(md5, etag, "a whole-object write's ETag is its MD5");
                else Check.True(System.Text.RegularExpressions.Regex.IsMatch(etag, "^[0-9a-f]{32}-0$"), "a file write's ETag is the change-counter tag: " + etag);
                Check.Equal((long)_Payload.Length, root.GetProperty("SizeBytes").GetInt64(), "size");
                System.Text.Json.JsonElement attributes = root.GetProperty("FileAttributes");
                Check.True(attributes.GetProperty("ObjectId").GetInt64() > 0, "an object ID");
                Check.Equal("0644", attributes.GetProperty("Mode").GetString(), "the default file mode");
                using (AmazonS3Client s3 = await NewS3Async(ct))
                {
                    GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = container, Key = key }, ct);
                    Check.Equal(etag, head.ETag.Trim('"'), "S3 reports the same ETag");
                }
            }

            HttpResponseMessage rest = await server.Client.GetAsync("/v1.0/containers/" + container + "/object?key=" + key, ct);
            Check.Equal(_Payload, await rest.Content.ReadAsStringAsync(ct), "readable via REST");

            using (AmazonS3Client s3 = await NewS3Async(ct))
            using (GetObjectResponse get = await s3.GetObjectAsync(new GetObjectRequest { BucketName = container, Key = key }, ct))
            using (StreamReader reader = new StreamReader(get.ResponseStream))
            {
                Check.Equal(_Payload, await reader.ReadToEndAsync(ct), "readable via S3");
            }

            using (ClientWebSocket ws = new ClientWebSocket())
            {
                await ws.ConnectAsync(new Uri("ws://127.0.0.1:" + server.WsPort + "/"), ct);
                string body = _Serializer.SerializeJson(new { RequestId = "r", Operation = "ObjectRead", Container = container, Key = key }, false)!;
                await ws.SendAsync(Encoding.UTF8.GetBytes(body), WebSocketMessageType.Text, true, ct);

                using (MemoryStream ms = new MemoryStream())
                {
                    byte[] buffer = new byte[65536];
                    WebSocketReceiveResult result;
                    do
                    {
                        result = await ws.ReceiveAsync(buffer, ct);
                        ms.Write(buffer, 0, result.Count);
                    }
                    while (!result.EndOfMessage);

                    string raw = Encoding.UTF8.GetString(ms.ToArray());
                    WsResponseEnvelope envelope = _Serializer.DeserializeJson<WsResponseEnvelope>(raw);
                    Check.NotNull(envelope.DataBase64, "WebSocket payload present: " + (raw.Length > 300 ? raw.Substring(0, 300) : raw));
                    Check.Equal(_Payload, Encoding.UTF8.GetString(Convert.FromBase64String(envelope.DataBase64!)), "readable via WebSockets");
                }
            }

            string mcp = await McpProtocolSuite.ReadObjectAsync(container, key, ct);
            Check.True(mcp.Contains(Convert.ToBase64String(Encoding.UTF8.GetBytes(_Payload)), StringComparison.Ordinal), "readable via MCP");
        }

        private static async Task<string> NewContainerAsync(CancellationToken ct)
        {
            string name = DbTest.NewContainerName();
            RestTestServer server = await SharedServer.GetAsync(ct);
            await server.Client.PutAsync("/v1.0/containers", new StringContent("{\"Name\":\"" + name + "\"}", Encoding.UTF8, "application/json"), ct);
            return name;
        }

        private static async Task<AmazonS3Client> NewS3Async(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(ct);
            AmazonS3Config config = new AmazonS3Config
            {
                ServiceURL = server.S3ServiceUrl,
                ForcePathStyle = true,
                UseHttp = true,
                AuthenticationRegion = "us-west-1",
                RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED
            };
            return new AmazonS3Client(new BasicAWSCredentials("pepperx", "pepperx"), config);
        }
    }
}
