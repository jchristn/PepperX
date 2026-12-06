namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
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
    /// Structured values on S3 (T-S3T), WebSockets (T-WST), and MCP (T-MCT), M14 and D12, and the P13 parity
    /// cases (T-PAR-25 and 26) between JSON envelopes and commands. Built for Durable and retargeted to Memory.
    /// </summary>
    public static class StructuredValueProtocolSuite
    {
        private const string Suite = "StructuredValueProtocol";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            // T-S3T-01 to 10: GetObject and HeadObject of each type.
            int n = 1;
            foreach (StructuredSample sample in StructuredSample.All)
            {
                StructuredSample s = sample;
                cases.Add(Case("T-S3T-" + n++.ToString("00"), "GetObject of a " + s.Type + " returns its envelope", skip, async (c, ct) =>
                {
                    await s.CreateAsync(c, "v", ct);
                    string rest = await (await DataTypeApi.GetObjectAsync(c, "v", String.Empty, ct)).Content.ReadAsStringAsync(ct);
                    using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct))
                    using (GetObjectResponse get = await s3.GetObjectAsync(c, "v", ct))
                    using (StreamReader reader = new StreamReader(get.ResponseStream))
                    {
                        string body = await reader.ReadToEndAsync(ct);
                        Check.Equal(rest, body, "the same envelope as REST");
                        Check.Equal(DataTypeApi.EnvelopeType, get.Headers.ContentType, "content type");
                        Check.Equal(s.Type, get.Metadata["x-amz-meta-pepperx-value-type"], "value-type metadata");
                        Check.Equal("\"" + StructuredValueRestSuite.Md5(Encoding.UTF8.GetBytes(body)) + "\"", get.ETag, "ETag");
                    }
                }));
                cases.Add(Case("T-S3T-" + n++.ToString("00"), "HeadObject of a " + s.Type + " reports the envelope", skip, async (c, ct) =>
                {
                    await s.CreateAsync(c, "v", ct);
                    string rest = await (await DataTypeApi.GetObjectAsync(c, "v", String.Empty, ct)).Content.ReadAsStringAsync(ct);
                    using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct))
                    {
                        GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync(c, "v", ct);
                        Check.Equal((long)Encoding.UTF8.GetByteCount(rest), head.ContentLength, "length of the envelope");
                        Check.Equal("\"" + StructuredValueRestSuite.Md5(Encoding.UTF8.GetBytes(rest)) + "\"", head.ETag, "ETag matches GET");
                        Check.Equal(s.Type, head.Metadata["x-amz-meta-pepperx-value-type"], "value-type metadata");
                    }
                }));
            }

            // T-S3T-11 to 15: envelope PutObject of each type.
            foreach (StructuredSample sample in StructuredSample.All)
            {
                StructuredSample s = sample;
                cases.Add(Case("T-S3T-" + n++.ToString("00"), "Envelope PutObject of a " + s.Type, skip, async (c, ct) =>
                {
                    using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct))
                    {
                        await s3.PutObjectAsync(new PutObjectRequest { BucketName = c, Key = "v", ContentBody = s.EnvelopeJson, ContentType = DataTypeApi.EnvelopeType }, ct);
                    }
                    Check.Equal(s.RedisType, (await DataTypeApi.ReplyAsync(c, "v", "TYPE", Array.Empty<object?>(), ct)).GetString(), "TYPE");
                    Check.Equal(s.ReadReplyJson, await s.ReadAsync(c, "v", ct), "contents");
                }));
            }

            cases.Add(Case("T-S3T-16", "A plain PutObject replaces a structured value with a string", skip, async (c, ct) =>
            {
                await StructuredSample.All[0].CreateAsync(c, "v", ct);
                using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct))
                {
                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = c, Key = "v", ContentBody = StructuredSample.All[0].EnvelopeJson, ContentType = "application/json" }, ct);
                }
                Check.Equal("string", (await DataTypeApi.ReplyAsync(c, "v", "TYPE", Array.Empty<object?>(), ct)).GetString(), "a string (D12)");
            }));
            cases.Add(Case("T-S3T-17", "ListObjectsV2 sizes a structured value by its member bytes", skip, async (c, ct) =>
            {
                await DataTypeApi.CommandAsync(c, "l", "RPUSH", new object?[] { "ab", "cde" }, ct);
                await DataTypeApi.CommandAsync(c, "s", "SET", new object?[] { "hello" }, ct);
                string metaText = await (await (await DataTypeApi.ClientAsync(ct)).GetAsync("/v1.0/containers/" + c + "/object/metadata?key=l", ct)).Content.ReadAsStringAsync(ct);
                long memberBytes = DataTypeApi.Parse(metaText).GetProperty("MemberBytes").GetInt64();
                if (TestTarget.Current == TestTargetEnum.Durable) Check.Equal(5L, memberBytes, "Durable member bytes are the payload bytes");
                using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct))
                {
                    ListObjectsV2Response list = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = c }, ct);
                    Check.Equal(memberBytes, list.S3Objects.Single(o => o.Key == "l").Size, "list sized by MemberBytes");
                    Check.Equal(5L, list.S3Objects.Single(o => o.Key == "s").Size, "string bytes");
                }
            }));
            cases.Add(Case("T-S3T-18", "A range GetObject applies to the envelope body", skip, async (c, ct) =>
            {
                await DataTypeApi.CommandAsync(c, "l", "RPUSH", new object?[] { "a", "b" }, ct);
                string rest = await (await DataTypeApi.GetObjectAsync(c, "l", String.Empty, ct)).Content.ReadAsStringAsync(ct);
                using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct))
                using (GetObjectResponse get = await s3.GetObjectAsync(new GetObjectRequest { BucketName = c, Key = "l", ByteRange = new ByteRange(2, 7) }, ct))
                using (StreamReader reader = new StreamReader(get.ResponseStream))
                {
                    Check.Equal(rest.Substring(2, 6), await reader.ReadToEndAsync(ct), "bytes 2-7");
                }
            }));
            cases.Add(Case("T-S3T-19", "DeleteObjects removes keys of every type", skip, async (c, ct) =>
            {
                int i = 0;
                foreach (StructuredSample s in StructuredSample.All) await s.CreateAsync(c, "k" + i++, ct);
                await DataTypeApi.CommandAsync(c, "str", "SET", new object?[] { "x" }, ct);
                using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct))
                {
                    DeleteObjectsRequest req = new DeleteObjectsRequest { BucketName = c };
                    for (int k = 0; k < i; k++) req.AddKey("k" + k);
                    req.AddKey("str");
                    await s3.DeleteObjectsAsync(req, ct);
                }
                Check.Equal(0L, (await DataTypeApi.ReplyAsync(c, null, "DBSIZE", Array.Empty<object?>(), ct)).GetInt64(), "all gone");
            }));
            cases.Add(Case("T-S3T-20", "A multipart upload produces a string even with the envelope content type", skip, async (c, ct) =>
            {
                using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct))
                {
                    InitiateMultipartUploadResponse init = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = c, Key = "mp", ContentType = DataTypeApi.EnvelopeType }, ct);
                    UploadPartResponse part = await s3.UploadPartAsync(new UploadPartRequest { BucketName = c, Key = "mp", UploadId = init.UploadId, PartNumber = 1, InputStream = new MemoryStream(Encoding.UTF8.GetBytes(StructuredSample.All[0].EnvelopeJson)) }, ct);
                    CompleteMultipartUploadRequest done = new CompleteMultipartUploadRequest { BucketName = c, Key = "mp", UploadId = init.UploadId };
                    done.AddPartETags(part);
                    await s3.CompleteMultipartUploadAsync(done, ct);
                }
                Check.Equal("string", (await DataTypeApi.ReplyAsync(c, "mp", "TYPE", Array.Empty<object?>(), ct)).GetString(), "multipart stores bytes");
            }));
            cases.Add(Case("T-S3T-21", "A malformed envelope PutObject is refused and changes nothing", skip, async (c, ct) =>
            {
                await DataTypeApi.CommandAsync(c, "v", "SET", new object?[] { "keep" }, ct);
                using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct))
                {
                    bool refused = false;
                    try
                    {
                        await s3.PutObjectAsync(new PutObjectRequest { BucketName = c, Key = "v", ContentBody = "{\"Type\":\"Hash\",\"Value\":[1]}", ContentType = DataTypeApi.EnvelopeType }, ct);
                    }
                    catch (AmazonS3Exception e)
                    {
                        refused = e.ErrorCode == "InvalidArgument";
                    }
                    Check.True(refused, "InvalidArgument");
                }
                Check.Equal("keep", (await DataTypeApi.ReplyAsync(c, "v", "GET", Array.Empty<object?>(), ct)).GetString(), "unchanged");
            }));

            // T-WST-01 to 05: write and read of each type over WebSockets.
            n = 1;
            foreach (StructuredSample sample in StructuredSample.All)
            {
                StructuredSample s = sample;
                cases.Add(Case("T-WST-" + n++.ToString("00"), "WebSocket write and read of a " + s.Type, skip, async (c, ct) =>
                {
                    using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                    {
                        WsResponseEnvelope w = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "w", Operation = "ObjectWrite", Container = c, Key = "v", Body = new { ValueType = s.Type, Value = JsonDocument.Parse(s.ValueJson).RootElement } }, ct);
                        Check.True(w.Success, "written: " + CommandInterfaceSuite.Json(w.Error));
                        Check.Equal(201, w.StatusCode, "201");
                        Check.Equal(s.ReadReplyJson, await s.ReadAsync(c, "v", ct), "contents");

                        WsResponseEnvelope r = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "r", Operation = "ObjectRead", Container = c, Key = "v" }, ct);
                        Check.True(r.Success, "read");
                        JsonElement result = DataTypeApi.Parse(CommandInterfaceSuite.Json(r.Result));
                        Check.Equal(s.Type, result.GetProperty("ValueType").GetString(), "ValueType");
                        Check.Equal(s.Count, result.GetProperty("MemberCount").GetInt64(), "MemberCount");
                        Check.True(result.GetProperty("Version").GetInt64() > 0, "Version");
                        JsonElement env = result.GetProperty("Value");
                        Check.Equal(s.Type, env.GetProperty("Type").GetString(), "envelope Type");
                        Check.Equal(s.ValueJson, StructuredValueRestSuite.Normalize(s, env.GetProperty("Value")), "envelope Value");
                        Check.True(r.DataBase64 == null, "no DataBase64 for a structured value");

                        string rest = await (await DataTypeApi.GetObjectAsync(c, "v", String.Empty, ct)).Content.ReadAsStringAsync(ct);
                        Check.Equal(rest, env.GetRawText(), "the same envelope as REST");
                    }
                }));
            }
            cases.Add(Case("T-WST-06", "WebSocket ObjectRead pages with Offset and Count", skip, async (c, ct) =>
            {
                await DataTypeApi.CommandAsync(c, "l", "RPUSH", new object?[] { "a", "b", "c", "d" }, ct);
                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    WsResponseEnvelope r = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "r", Operation = "ObjectRead", Container = c, Key = "l", Body = new { Offset = 1, Count = 2 } }, ct);
                    JsonElement env = DataTypeApi.Parse(CommandInterfaceSuite.Json(r.Result)).GetProperty("Value");
                    Check.Equal("[\"b\",\"c\"]", env.GetProperty("Value").GetRawText(), "page");
                    Check.Equal(4L, env.GetProperty("Count").GetInt64(), "total");
                }
            }));
            cases.Add(Case("T-WST-07", "WebSocket ObjectWrite accepts a whole envelope in Value; an empty one deletes", skip, async (c, ct) =>
            {
                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    WsResponseEnvelope w = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "w", Operation = "ObjectWrite", Container = c, Key = "v", Body = new { Value = JsonDocument.Parse("{\"Type\":\"Set\",\"Value\":[\"a\"]}").RootElement } }, ct);
                    Check.True(w.Success, "written");
                    Check.Equal("set", (await DataTypeApi.ReplyAsync(c, "v", "TYPE", Array.Empty<object?>(), ct)).GetString(), "set");
                    WsResponseEnvelope d = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "d", Operation = "ObjectWrite", Container = c, Key = "v", Body = new { ValueType = "Set", Value = JsonDocument.Parse("[]").RootElement } }, ct);
                    Check.Equal(200, d.StatusCode, "200 for a delete");
                    Check.True(DataTypeApi.Parse(CommandInterfaceSuite.Json(d.Result)).GetProperty("Deleted").GetBoolean(), "Deleted");
                }
            }));
            cases.Add(Case("T-WST-08", "WebSocket ObjectRead of a string carries ValueType String and its bytes", skip, async (c, ct) =>
            {
                await DataTypeApi.CommandAsync(c, "s", "SET", new object?[] { "hi" }, ct);
                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    WsResponseEnvelope r = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "r", Operation = "ObjectRead", Container = c, Key = "s" }, ct);
                    Check.Equal("String", DataTypeApi.Parse(CommandInterfaceSuite.Json(r.Result)).GetProperty("ValueType").GetString(), "String");
                    Check.Equal("hi", Encoding.UTF8.GetString(Convert.FromBase64String(r.DataBase64!)), "bytes");
                }
            }));
            cases.Add(Case("T-WST-09", "A malformed WebSocket envelope fails with InvalidValueEnvelope", skip, async (c, ct) =>
            {
                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    WsResponseEnvelope w = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "w", Operation = "ObjectWrite", Container = c, Key = "v", Body = new { ValueType = "SortedSet", Value = JsonDocument.Parse("[{\"Member\":\"a\"}]").RootElement } }, ct);
                    Check.False(w.Success, "refused");
                    Check.Equal(400, w.StatusCode, "400");
                    Check.Equal("InvalidValueEnvelope", w.Error!.Error.ToString(), "code");
                }
            }));

            // T-MCT-01 to 05: valueType and value on the object tools for each type.
            n = 1;
            foreach (StructuredSample sample in StructuredSample.All)
            {
                StructuredSample s = sample;
                cases.Add(Case("T-MCT-" + n++.ToString("00"), "MCP object write and read of a " + s.Type, skip, async (c, ct) =>
                {
                    JsonElement w = CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_object_write", "{\"container\":\"" + c + "\",\"key\":\"v\",\"valueType\":\"" + s.Type + "\",\"value\":" + s.ValueJson + "}", ct));
                    Check.Equal(s.Type, w.GetProperty("ValueType").GetString(), "write ValueType");
                    Check.Equal(s.ReadReplyJson, await s.ReadAsync(c, "v", ct), "contents");
                    JsonElement r = CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_object_read", "{\"container\":\"" + c + "\",\"key\":\"v\"}", ct));
                    Check.Equal(s.Type, r.GetProperty("ValueType").GetString(), "read ValueType");
                    Check.Equal(s.Count, r.GetProperty("MemberCount").GetInt64(), "MemberCount");
                    string rest = await (await DataTypeApi.GetObjectAsync(c, "v", String.Empty, ct)).Content.ReadAsStringAsync(ct);
                    Check.Equal(rest, r.GetProperty("Value").GetRawText(), "the same envelope as REST");
                    JsonElement again = CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_object_write", "{\"container\":\"" + c + "\",\"key\":\"v2\",\"value\":" + r.GetProperty("Value").GetRawText() + "}", ct));
                    Check.Equal(s.Type, again.GetProperty("ValueType").GetString(), "a read envelope writes back unchanged");
                    Check.Equal(s.ReadReplyJson, await s.ReadAsync(c, "v2", ct), "copy equal");
                }));
            }
            cases.Add(Case("T-MCT-06", "MCP object read pages a large value with offset and count", skip, async (c, ct) =>
            {
                object?[] members = Enumerable.Range(0, 50).Select(i => (object?)("m" + i.ToString("00"))).ToArray();
                await DataTypeApi.CommandAsync(c, "l", "RPUSH", members, ct);
                JsonElement page = CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_object_read", "{\"container\":\"" + c + "\",\"key\":\"l\",\"offset\":10,\"count\":5}", ct));
                Check.Equal("[\"m10\",\"m11\",\"m12\",\"m13\",\"m14\"]", page.GetProperty("Value").GetProperty("Value").GetRawText(), "page");
                Check.Equal(50L, page.GetProperty("MemberCount").GetInt64(), "total");
            }));
            cases.Add(Case("T-MCT-07", "MCP object read refuses negative paging", skip, async (c, ct) =>
            {
                await DataTypeApi.CommandAsync(c, "l", "RPUSH", new object?[] { "a" }, ct);
                string r = await McpProtocolSuite.CallToolAsync("pepperx_object_read", "{\"container\":\"" + c + "\",\"key\":\"l\",\"offset\":-1}", ct);
                Check.True(r.Contains("\"isError\":true", StringComparison.Ordinal) || r.Contains("-32602", StringComparison.Ordinal), "refused: " + r);
            }));
            cases.Add(Case("T-MCT-08", "New and changed tool schemas are camelCase and closed", skip, async (c, ct) =>
            {
                string list = await McpProtocolSuite.ToolsListAsync(ct);
                string json = list;
                foreach (string line in list.Split('\n')) if (line.StartsWith("data:", StringComparison.Ordinal)) json = line.Substring(5).Trim();
                JsonElement tools = DataTypeApi.Parse(json).GetProperty("result").GetProperty("tools");
                foreach (string name in new string[] { "pepperx_command", "pepperx_transaction", "pepperx_object_write", "pepperx_object_read" })
                {
                    JsonElement tool = tools.EnumerateArray().Single(t => t.GetProperty("name").GetString() == name);
                    JsonElement schema = tool.GetProperty("inputSchema");
                    Check.Equal(JsonValueKind.False, schema.GetProperty("additionalProperties").ValueKind, name + " closed");
                    foreach (JsonProperty p in schema.GetProperty("properties").EnumerateObject())
                    {
                        Check.True(Char.IsLower(p.Name[0]), name + " property " + p.Name + " is camelCase");
                    }
                }
                JsonElement tx = tools.EnumerateArray().Single(t => t.GetProperty("name").GetString() == "pepperx_transaction").GetProperty("inputSchema");
                Check.Equal(JsonValueKind.False, tx.GetProperty("properties").GetProperty("commands").GetProperty("items").GetProperty("additionalProperties").ValueKind, "command entries closed");
                Check.Equal(JsonValueKind.False, tx.GetProperty("properties").GetProperty("watch").GetProperty("items").GetProperty("additionalProperties").ValueKind, "watch entries closed");
            }));
            cases.Add(Case("T-MCT-09", "Tool descriptions explain data types and the mode", skip, async (c, ct) =>
            {
                string list = await McpProtocolSuite.ToolsListAsync(ct);
                string mode = TestTarget.Current == TestTargetEnum.Memory ? "Memory mode" : "Durable mode";
                foreach (string name in new string[] { "pepperx_command", "pepperx_transaction" })
                {
                    int at = list.IndexOf("\"name\":\"" + name + "\"", StringComparison.Ordinal);
                    Check.True(at >= 0, name + " listed");
                    int next = list.IndexOf("\"name\":\"pepperx_", at + 10, StringComparison.Ordinal);
                    string entry = next < 0 ? list.Substring(at) : list.Substring(at, next - at);
                    Check.True(entry.Contains(mode, StringComparison.Ordinal), name + " names the mode");
                    Check.True(entry.Contains("hash", StringComparison.OrdinalIgnoreCase) && entry.Contains("sorted set", StringComparison.OrdinalIgnoreCase), name + " names data types");
                }
            }));
            cases.Add(Case("T-MCT-10", "MCP object read over TCP returns the envelope", skip, async (c, ct) =>
            {
                await StructuredSample.All[3].CreateAsync(c, "z", ct);
                JsonElement r = CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolTcpAsync("pepperx_object_read", "{\"container\":\"" + c + "\",\"key\":\"z\"}", ct));
                Check.Equal("SortedSet", r.GetProperty("ValueType").GetString(), "type");
                Check.Equal(StructuredSample.All[3].ValueJson, r.GetProperty("Value").GetProperty("Value").GetRawText(), "value");
            }));

            // T-PAR-25 and 26 (P13): a value written as JSON over REST reads back identically through commands (the
            // RESP engine path), and a value written through commands reads back identically as JSON everywhere.
            cases.Add(Case("T-PAR-25", "A value written as a JSON envelope over REST reads identically through the engine", skip, async (c, ct) =>
            {
                foreach (StructuredSample s in StructuredSample.All)
                {
                    string key = "rest-" + s.Type;
                    await DataTypeApi.PutEnvelopeAsync(c, key, s.EnvelopeJson, 201, ct);
                    PepperX.Core.DataTypes.CommandReply type = await DataTypeApi.EngineAsync(c, ct, "TYPE", key);
                    Check.Equal(s.RedisType, EngineHarness.Text(type), s.Type + " TYPE over the engine");
                    List<object> read = new List<object> { s.Read[0], key };
                    read.AddRange(s.Read.Skip(1));
                    PepperX.Core.DataTypes.CommandReply reply = await DataTypeApi.EngineAsync(c, ct, read.ToArray());
                    string json = Encoding.UTF8.GetString(PepperX.Core.DataTypes.CommandReplyJsonMapper.ToResponseJson(reply));
                    Check.Equal("{\"Reply\":" + s.ReadReplyJson + "}", json, s.Type + " contents over the engine");
                }
            }));
            cases.Add(Case("T-PAR-26", "A value written through the engine reads as the same envelope on REST, S3, WebSockets, and MCP", skip, async (c, ct) =>
            {
                foreach (StructuredSample s in StructuredSample.All)
                {
                    string key = "eng-" + s.Type;
                    List<object> create = new List<object> { s.Create[0], key };
                    create.AddRange(s.Create.Skip(1));
                    await DataTypeApi.EngineAsync(c, ct, create.ToArray());
                    JsonElement env = await DataTypeApi.ReadEnvelopeAsync(c, key, String.Empty, ct);
                    Check.Equal(s.ValueJson, StructuredValueRestSuite.Normalize(s, env.GetProperty("Value")), s.Type + " REST");
                    string rest = env.GetRawText();
                    using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct))
                    using (GetObjectResponse get = await s3.GetObjectAsync(c, key, ct))
                    using (StreamReader reader = new StreamReader(get.ResponseStream))
                    {
                        Check.Equal(rest, await reader.ReadToEndAsync(ct), s.Type + " S3");
                    }
                    using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                    {
                        WsResponseEnvelope r = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "r", Operation = "ObjectRead", Container = c, Key = key }, ct);
                        Check.Equal(rest, DataTypeApi.Parse(CommandInterfaceSuite.Json(r.Result)).GetProperty("Value").GetRawText(), s.Type + " WebSockets");
                    }
                    JsonElement mcp = CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_object_read", "{\"container\":\"" + c + "\",\"key\":\"" + key + "\"}", ct));
                    Check.Equal(rest, mcp.GetProperty("Value").GetRawText(), s.Type + " MCP");
                }
            }));

            return new TestSuiteDescriptor(Suite, "Structured values on S3, WebSockets, and MCP", cases);
        }

        private static TestCaseDescriptor Case(string id, string name, string? skip, Func<string, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(Suite, id, id + " " + name, async ct =>
            {
                string container = await DataTypeApi.NewContainerAsync(ct);
                try
                {
                    await body(container, ct);
                }
                finally
                {
                    await DataTypeApi.DeleteContainerAsync(container, ct);
                }
            }, skipReason: skip);
        }
    }
}
