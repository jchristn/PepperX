namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net.WebSockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.Runtime;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Server.Api.Websockets;
    using Touchstone.Core;

    /// <summary>
    /// The M14 surfaces not covered by StructuredValueProtocol: S3 <c>503 SlowDown</c> under memory pressure
    /// (T-S3T-22 to 25), WebSocket <c>Modified</c> events, the <c>ValueTypes</c> filter, memory operations, and
    /// subscription edge cases (T-WST-10 to 30), and the MCP memory tools and <c>mode</c> (T-MCT-11 to 30). Built for
    /// Durable and retargeted to Memory; memory-pressure cases always start a small Memory node of their own.
    /// </summary>
    public static class ProtocolSurfaceSuite
    {
        private const string Suite = "ProtocolSurface";
        private static readonly TimeSpan _Wait = TimeSpan.FromSeconds(15);

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            // T-S3T-22 to 25: S3 on a Memory node under memory pressure.
            cases.Add(Case("T-S3T-22", "PutObject past the memory limit is 503 SlowDown", skip, async ct =>
            {
                await using (RestTestServer server = await SmallMemoryAsync(true, false, false, ct))
                using (AmazonS3Client s3 = S3For(server))
                {
                    await s3.PutBucketAsync("pressure", ct);
                    AmazonS3Exception? refused = null;
                    for (int i = 0; i < 40 && refused == null; i++)
                    {
                        try
                        {
                            await s3.PutObjectAsync(new PutObjectRequest { BucketName = "pressure", Key = "k" + i, InputStream = new MemoryStream(new byte[1024 * 1024]) }, ct);
                        }
                        catch (AmazonS3Exception e)
                        {
                            refused = e;
                        }
                    }
                    Check.True(refused != null, "a PutObject was refused");
                    Check.Equal(503, (int)refused!.StatusCode, "503");
                    Check.Equal("SlowDown", refused.ErrorCode, "SlowDown");
                }
            }));
            cases.Add(Case("T-S3T-23", "UploadPart past the memory limit is 503 SlowDown", skip, async ct =>
            {
                await using (RestTestServer server = await SmallMemoryAsync(true, false, false, ct))
                using (AmazonS3Client s3 = S3For(server))
                {
                    await s3.PutBucketAsync("parts", ct);
                    InitiateMultipartUploadResponse init = await s3.InitiateMultipartUploadAsync("parts", "mp", ct);
                    AmazonS3Exception? refused = null;
                    for (int i = 1; i <= 40 && refused == null; i++)
                    {
                        try
                        {
                            await s3.UploadPartAsync(new UploadPartRequest { BucketName = "parts", Key = "mp", UploadId = init.UploadId, PartNumber = i, InputStream = new MemoryStream(new byte[5 * 1024 * 1024]) }, ct);
                        }
                        catch (AmazonS3Exception e)
                        {
                            refused = e;
                        }
                    }
                    Check.True(refused != null, "an UploadPart was refused");
                    Check.Equal(503, (int)refused!.StatusCode, "503");
                    Check.Equal("SlowDown", refused.ErrorCode, "SlowDown");
                    await s3.AbortMultipartUploadAsync("parts", "mp", init.UploadId, ct);
                }
            }));
            cases.Add(Case("T-S3T-24", "CompleteMultipartUpload that cannot fit is 503 SlowDown and leaves the upload open", skip, async ct =>
            {
                await using (RestTestServer server = await SmallMemoryAsync(true, false, false, ct))
                using (AmazonS3Client s3 = S3For(server))
                {
                    await s3.PutBucketAsync("complete", ct);
                    InitiateMultipartUploadResponse init = await s3.InitiateMultipartUploadAsync("complete", "mp", ct);
                    List<PartETag> parts = new List<PartETag>();
                    for (int i = 1; i <= 2; i++)
                    {
                        UploadPartResponse part = await s3.UploadPartAsync(new UploadPartRequest { BucketName = "complete", Key = "mp", UploadId = init.UploadId, PartNumber = i, InputStream = new MemoryStream(new byte[5 * 1024 * 1024]) }, ct);
                        parts.Add(new PartETag(i, part.ETag));
                    }
                    // Fill what is left so the completed object (which is assembled next to its staged parts) cannot fit.
                    for (int i = 0; i < 40; i++)
                    {
                        try
                        {
                            await s3.PutObjectAsync(new PutObjectRequest { BucketName = "complete", Key = "fill" + i, InputStream = new MemoryStream(new byte[512 * 1024]) }, ct);
                        }
                        catch (AmazonS3Exception)
                        {
                            break;
                        }
                    }
                    AmazonS3Exception? refused = null;
                    try
                    {
                        CompleteMultipartUploadRequest done = new CompleteMultipartUploadRequest { BucketName = "complete", Key = "mp", UploadId = init.UploadId };
                        done.AddPartETags(parts);
                        await s3.CompleteMultipartUploadAsync(done, ct);
                    }
                    catch (AmazonS3Exception e)
                    {
                        refused = e;
                    }
                    Check.True(refused != null, "CompleteMultipartUpload refused under pressure");
                    Check.Equal(503, (int)refused!.StatusCode, "503");
                    Check.Equal("SlowDown", refused.ErrorCode, "SlowDown");
                    ListPartsResponse listed = await s3.ListPartsAsync("complete", "mp", init.UploadId, ct);
                    Check.Equal(2, listed.Parts.Count, "the upload is still open with its parts");
                }
            }));
            cases.Add(Case("T-S3T-25", "The AWS SDK runs a full object lifecycle against a Memory node", skip, async ct =>
            {
                await using (RestTestServer server = await SmallMemoryAsync(true, false, false, ct))
                using (AmazonS3Client s3 = S3For(server))
                {
                    await s3.PutBucketAsync("life", ct);
                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = "life", Key = "a/b.txt", ContentBody = "hello" }, ct);
                    GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync("life", "a/b.txt", ct);
                    Check.Equal(5L, head.ContentLength, "HEAD");
                    using (GetObjectResponse get = await s3.GetObjectAsync("life", "a/b.txt", ct))
                    using (StreamReader reader = new StreamReader(get.ResponseStream))
                    {
                        Check.Equal("hello", await reader.ReadToEndAsync(ct), "GET");
                    }
                    ListObjectsV2Response list = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = "life", Prefix = "a/" }, ct);
                    Check.Equal(1, list.S3Objects.Count, "listed");
                    await s3.DeleteObjectAsync("life", "a/b.txt", ct);
                    await s3.DeleteBucketAsync("life", ct);
                }
            }));

            // T-WST-10 to 15: Modified events per family.
            string[][] families = new string[][]
            {
                new string[] { "Hash", "HSET", "f", "v" },
                new string[] { "List", "RPUSH", "a", "b" },
                new string[] { "Set", "SADD", "a", "b" },
                new string[] { "SortedSet", "ZADD", "1", "m" },
                new string[] { "Stream", "XADD", "*", "f", "v" },
                new string[] { "Json", "JSON.SET", "$", "{\"a\":1}" }
            };
            int n = 10;
            foreach (string[] family in families)
            {
                string[] f = family;
                cases.Add(SharedCase("T-WST-" + n++, "A " + f[0] + " change pushes Modified with ValueType and Command", skip, async (c, ct) =>
                {
                    using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                    {
                        await SubscribeAsync(ws, "{\"Containers\":[\"" + c + "\"],\"EventTypes\":[\"Modified\",\"Written\"]}", ct);
                        object?[] args = f.Skip(2).Select(a => (object?)a).ToArray();
                        await DataTypeApi.CommandAsync(c, "k", f[1], args, ct);
                        await DataTypeApi.CommandAsync(c, "k", f[1], f[0] == "Stream" ? args : Second(f), ct);
                        JsonElement evt = await NextEventAsync(ws, e => e.GetProperty("EventType").GetString() == "Modified", ct);
                        Check.Equal(f[0], evt.GetProperty("ValueType").GetString(), "ValueType");
                        Check.Equal(f[1], (evt.GetProperty("Command").GetString() ?? String.Empty).ToUpperInvariant(), "Command");
                        Check.Equal("k", evt.GetProperty("Key").GetString(), "Key");
                    }
                }));
            }

            cases.Add(SharedCase("T-WST-16", "A ValueTypes filter delivers only the named types", skip, async (c, ct) =>
            {
                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    await SubscribeAsync(ws, "{\"Containers\":[\"" + c + "\"],\"ValueTypes\":[\"Hash\"]}", ct);
                    await DataTypeApi.CommandAsync(c, "s", "SET", new object?[] { "x" }, ct);
                    await DataTypeApi.CommandAsync(c, "l", "RPUSH", new object?[] { "a" }, ct);
                    await DataTypeApi.CommandAsync(c, "h", "HSET", new object?[] { "f", "v" }, ct);
                    JsonElement evt = await NextEventAsync(ws, _ => true, ct);
                    Check.Equal("h", evt.GetProperty("Key").GetString(), "the first event is the hash");
                    Check.Equal("Hash", evt.GetProperty("ValueType").GetString(), "Hash");
                }
            }));
            cases.Add(SharedCase("T-WST-17", "ValueTypes combines with EventTypes and an empty list matches every type", skip, async (c, ct) =>
            {
                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    await SubscribeAsync(ws, "{\"Containers\":[\"" + c + "\"],\"EventTypes\":[\"Deleted\"],\"ValueTypes\":[\"Set\",\"List\"]}", ct);
                    await DataTypeApi.CommandAsync(c, "l", "RPUSH", new object?[] { "a" }, ct);
                    await DataTypeApi.CommandAsync(c, "h", "HSET", new object?[] { "f", "v" }, ct);
                    await DataTypeApi.CommandAsync(c, "h", "DEL", Array.Empty<object?>(), ct);
                    await DataTypeApi.CommandAsync(c, "l", "DEL", Array.Empty<object?>(), ct);
                    JsonElement evt = await NextEventAsync(ws, _ => true, ct);
                    Check.Equal("Deleted", evt.GetProperty("EventType").GetString(), "Deleted only");
                    Check.Equal("l", evt.GetProperty("Key").GetString(), "the list, not the hash");
                }
                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    await SubscribeAsync(ws, "{\"Containers\":[\"" + c + "\"],\"ValueTypes\":[]}", ct);
                    await DataTypeApi.CommandAsync(c, "s2", "SET", new object?[] { "x" }, ct);
                    JsonElement evt = await NextEventAsync(ws, _ => true, ct);
                    Check.Equal("s2", evt.GetProperty("Key").GetString(), "empty list matches a string");
                }
            }));
            cases.Add(Case("T-WST-18", "A WebSocket write past the memory limit fails with InsufficientStorage", skip, async ct =>
            {
                await using (RestTestServer server = await SmallMemoryAsync(false, true, false, ct))
                using (ClientWebSocket ws = await ConnectAsync(server, ct))
                {
                    await CreateMemContainerAsync(server, ct);
                    string data = Convert.ToBase64String(new byte[1024 * 1024]);
                    WsResponseEnvelope? refused = null;
                    for (int i = 0; i < 40 && refused == null; i++)
                    {
                        WsResponseEnvelope w = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "w" + i, Operation = "ObjectWrite", Container = "mem", Key = "k" + i, Body = new { DataBase64 = data } }, ct);
                        if (!w.Success) refused = w;
                    }
                    Check.True(refused != null, "a write was refused");
                    Check.Equal(507, refused!.StatusCode, "507");
                    Check.Equal("InsufficientStorage", refused.Error!.Error.ToString(), "code");
                }
            }));
            cases.Add(SharedCase("T-WST-19", "The Memory operation returns the memory report (Durable: Applicable false)", skip, async (c, ct) =>
            {
                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    WsResponseEnvelope r = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "m", Operation = "Memory" }, ct);
                    Check.True(r.Success, "succeeded");
                    JsonElement report = DataTypeApi.Parse(CommandInterfaceSuite.Json(r.Result));
                    Check.Equal(IsMemory(), report.GetProperty("Applicable").GetBoolean(), "Applicable");
                    Check.Equal(IsMemory() ? "Memory" : "Durable", report.GetProperty("Mode").GetString(), "Mode");
                    if (IsMemory()) Check.True(report.GetProperty("MaxMemoryBytes").GetInt64() > 0, "limit");
                }
            }));
            cases.Add(Case("T-WST-20", "Eviction pushes Deleted with reason Evicted", skip, async ct =>
            {
                await using (RestTestServer server = await SmallMemoryAsync(false, true, false, ct, "allkeys-lru"))
                using (ClientWebSocket ws = await ConnectAsync(server, ct))
                {
                    await CreateMemContainerAsync(server, ct);
                    await SubscribeAsync(ws, "{\"EventTypes\":[\"Deleted\"]}", ct);
                    string data = Convert.ToBase64String(new byte[1024 * 1024]);
                    using (ClientWebSocket writer = await ConnectAsync(server, ct))
                    {
                        for (int i = 0; i < 24; i++)
                        {
                            WsResponseEnvelope w = await WebsocketProtocolSuite.SendReceiveAsync(writer, new { RequestId = "w" + i, Operation = "ObjectWrite", Container = "mem", Key = "k" + i, Body = new { DataBase64 = data } }, ct);
                            Check.True(w.Success, "write " + i + " fits by evicting");
                        }
                    }
                    JsonElement evt = await NextEventAsync(ws, _ => true, ct);
                    Check.Equal("Evicted", evt.GetProperty("Reason").GetString(), "reason");
                }
            }));
            cases.Add(SharedCase("T-WST-21", "Expiry pushes Expired", skip, async (c, ct) =>
            {
                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    await SubscribeAsync(ws, "{\"Containers\":[\"" + c + "\"],\"EventTypes\":[\"Expired\"]}", ct);
                    await DataTypeApi.CommandAsync(c, "e", "SET", new object?[] { "x", "PX", "100" }, ct);
                    await TestWait.UntilUtcAsync(DateTime.UtcNow.AddMilliseconds(250), ct);
                    await DataTypeApi.CommandAsync(c, "e", "GET", Array.Empty<object?>(), ct);
                    JsonElement evt = await NextEventAsync(ws, _ => true, ct);
                    Check.Equal("e", evt.GetProperty("Key").GetString(), "key");
                }
            }));
            cases.Add(SharedCase("T-WST-22", "The MemoryTopKeys operation lists the largest keys (Durable: Applicable false)", skip, async (c, ct) =>
            {
                await DataTypeApi.CommandAsync(c, "big", "SET", new object?[] { new string('x', 20000) }, ct);
                await DataTypeApi.CommandAsync(c, "small", "SET", new object?[] { "x" }, ct);
                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    WsResponseEnvelope r = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "t", Operation = "MemoryTopKeys", Container = c, Body = new { Count = 1 } }, ct);
                    Check.True(r.Success, "succeeded");
                    JsonElement top = DataTypeApi.Parse(CommandInterfaceSuite.Json(r.Result));
                    Check.Equal(IsMemory(), top.GetProperty("Applicable").GetBoolean(), "Applicable");
                    if (IsMemory()) Check.Equal("big", top.GetProperty("Keys")[0].GetProperty("Key").GetString(), "largest");
                }
            }));
            cases.Add(Case("T-WST-23", "The MemoryUpdate operation changes the policy live (Durable: 409)", skip, async ct =>
            {
                await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, false, true, false, null, ct))
                using (ClientWebSocket ws = await ConnectAsync(server, ct))
                {
                    WsResponseEnvelope r = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "u", Operation = "MemoryUpdate", Body = new { EvictionPolicy = "allkeys-random" } }, ct);
                    if (!IsMemory())
                    {
                        Check.False(r.Success, "refused");
                        Check.Equal(409, r.StatusCode, "409");
                        Check.Equal("NotSupportedInMode", r.Error!.Error.ToString(), "code");
                        return;
                    }
                    Check.True(r.Success, "applied");
                    Check.Equal("allkeys-random", DataTypeApi.Parse(CommandInterfaceSuite.Json(r.Result)).GetProperty("EvictionPolicy").GetString(), "reported");
                    Check.Equal(PepperX.Core.Enums.EvictionPolicyEnum.AllKeysRandom, server.Server.MemoryStore!.EvictionPolicy, "applied");
                }
            }));
            cases.Add(SharedCase("T-WST-24", "10,000 events reach 10 subscribers without drops", skip, async (c, ct) =>
            {
                const int events = 10000;
                const int subscribers = 10;
                RestTestServer server = await SharedServer.GetAsync(ct);
                List<ClientWebSocket> sockets = new List<ClientWebSocket>();
                try
                {
                    for (int i = 0; i < subscribers; i++)
                    {
                        ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct);
                        sockets.Add(ws);
                        await SubscribeAsync(ws, "{\"Containers\":[\"" + c + "\"],\"EventTypes\":[\"Modified\"]}", ct);
                    }
                    long[] received = new long[subscribers];
                    using (CancellationTokenSource readers = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        List<Task> tasks = new List<Task>();
                        for (int i = 0; i < subscribers; i++)
                        {
                            int index = i;
                            tasks.Add(Task.Run(async () =>
                            {
                                while (Interlocked.Read(ref received[index]) < events)
                                {
                                    string text = await ReceiveTextAsync(sockets[index], readers.Token);
                                    if (text.Contains("\"Notification\"", StringComparison.Ordinal)) Interlocked.Increment(ref received[index]);
                                }
                            }, readers.Token));
                        }

                        await DataTypeApi.CommandAsync(c, "h", "HSET", new object?[] { "seed", "0" }, ct);
                        await DataTypeApi.EngineAsync(c, ct, "DEL", "h");
                        for (int i = 0; i < events; i++)
                        {
                            await DataTypeApi.EngineAsync(c, ct, "HSET", "h", "f" + (i % 50), i.ToString());
                        }

                        bool all = await TestWait.UntilAsync(() => received.All(r => Interlocked.Read(ref r) >= events), ct, TimeSpan.FromSeconds(60));
                        readers.Cancel();
                        try { await Task.WhenAll(tasks); } catch (OperationCanceledException) { } catch (WebSocketException) { }
                        Check.True(all, "every subscriber received every event: " + String.Join(",", received));
                    }
                }
                finally
                {
                    foreach (ClientWebSocket ws in sockets) ws.Dispose();
                }
            }));
            cases.Add(SharedCase("T-WST-25", "Unsubscribing during a burst stops delivery and the connection stays usable", skip, async (c, ct) =>
            {
                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    await SubscribeAsync(ws, "{\"Containers\":[\"" + c + "\"]}", ct);
                    Task burst = Task.Run(async () =>
                    {
                        for (int i = 0; i < 500; i++) await DataTypeApi.EngineAsync(c, ct, "SADD", "s", "m" + i);
                    }, ct);
                    await SendTextAsync(ws, "{\"RequestId\":\"u1\",\"Operation\":\"Unsubscribe\"}", ct);
                    await burst;
                    await SendTextAsync(ws, "{\"RequestId\":\"h1\",\"Operation\":\"Health\"}", ct);
                    bool sawUnsubscribe = false;
                    bool sawHealth = false;
                    DateTime deadline = DateTime.UtcNow + _Wait;
                    while (!sawHealth && DateTime.UtcNow < deadline)
                    {
                        string text = await ReceiveTextAsync(ws, ct);
                        if (text.Contains("\"RequestId\":\"u1\"", StringComparison.Ordinal)) sawUnsubscribe = true;
                        if (text.Contains("\"RequestId\":\"h1\"", StringComparison.Ordinal)) sawHealth = true;
                        if (sawHealth) Check.True(sawUnsubscribe, "unsubscribe answered before health");
                    }
                    Check.True(sawHealth, "the connection still answers");
                    await DataTypeApi.EngineAsync(c, ct, "SADD", "s", "after");
                    await SendTextAsync(ws, "{\"RequestId\":\"h2\",\"Operation\":\"Health\"}", ct);
                    string next = await ReceiveTextAsync(ws, ct);
                    Check.True(next.Contains("\"RequestId\":\"h2\"", StringComparison.Ordinal), "no notification after unsubscribing");
                }
            }));
            cases.Add(SharedCase("T-WST-26", "A subscriber that disconnects mid-delivery does not disturb the others", skip, async (c, ct) =>
            {
                using (ClientWebSocket keeper = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    await SubscribeAsync(keeper, "{\"Containers\":[\"" + c + "\"],\"EventTypes\":[\"Modified\"]}", ct);
                    ClientWebSocket leaver = await WebsocketProtocolSuite.ConnectAsync(ct);
                    await SubscribeAsync(leaver, "{\"Containers\":[\"" + c + "\"],\"EventTypes\":[\"Modified\"]}", ct);
                    await DataTypeApi.EngineAsync(c, ct, "SADD", "s", "seed");
                    int count = 0;
                    Task reader = Task.Run(async () =>
                    {
                        while (count < 300)
                        {
                            string text = await ReceiveTextAsync(keeper, ct);
                            if (text.Contains("\"Notification\"", StringComparison.Ordinal)) Interlocked.Increment(ref count);
                        }
                    }, ct);
                    for (int i = 0; i < 300; i++)
                    {
                        if (i == 100) leaver.Abort();
                        await DataTypeApi.EngineAsync(c, ct, "SADD", "s", "m" + i);
                    }
                    leaver.Dispose();
                    Check.True(await TestWait.UntilAsync(() => Volatile.Read(ref count) >= 300, ct, _Wait), "the remaining subscriber got every event (" + count + ")");
                    await reader;
                }
            }));
            cases.Add(SharedCase("T-WST-27", "Two subscriptions on one connection each receive matching events and are named", skip, async (c, ct) =>
            {
                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    string a = await SubscribeAsync(ws, "{\"Containers\":[\"" + c + "\"],\"ValueTypes\":[\"Hash\"]}", ct);
                    string b = await SubscribeAsync(ws, "{\"Containers\":[\"" + c + "\"],\"ValueTypes\":[\"Hash\",\"Set\"]}", ct);
                    Check.True(a != b, "distinct ids");
                    await DataTypeApi.CommandAsync(c, "h", "HSET", new object?[] { "f", "v" }, ct);
                    HashSet<string> ids = new HashSet<string>();
                    DateTime deadline = DateTime.UtcNow + _Wait;
                    while (ids.Count < 2 && DateTime.UtcNow < deadline)
                    {
                        using (JsonDocument doc = JsonDocument.Parse(await ReceiveTextAsync(ws, ct)))
                        {
                            if (doc.RootElement.GetProperty("Type").GetString() == "Notification") ids.Add(doc.RootElement.GetProperty("SubscriptionId").GetString()!);
                        }
                    }
                    Check.True(ids.Contains(a) && ids.Contains(b), "both subscriptions notified");
                }
            }));
            cases.Add(SharedCase("T-WST-28", "An unknown ValueTypes entry is refused with 400", skip, async (c, ct) =>
            {
                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    WsResponseEnvelope r = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "s", Operation = "Subscribe", Body = new { ValueTypes = new string[] { "Banana" } } }, ct);
                    Check.False(r.Success, "refused");
                    Check.Equal(400, r.StatusCode, "400");
                }
            }));
            cases.Add(SharedCase("T-WST-29", "Unsubscribe with no body ends every subscription on the connection", skip, async (c, ct) =>
            {
                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    await SubscribeAsync(ws, "{\"Containers\":[\"" + c + "\"]}", ct);
                    await SubscribeAsync(ws, "{\"Containers\":[\"" + c + "\"],\"ValueTypes\":[\"Hash\"]}", ct);
                    WsResponseEnvelope u = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "u", Operation = "Unsubscribe" }, ct);
                    Check.True(u.Success, "unsubscribed");
                    await DataTypeApi.CommandAsync(c, "h", "HSET", new object?[] { "f", "v" }, ct);
                    WsResponseEnvelope h = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "h", Operation = "Health" }, ct);
                    Check.Equal("h", h.RequestId, "no notification arrives before the health reply");
                }
            }));
            cases.Add(SharedCase("T-WST-30", "A string write is Written, an in-place change is Modified, and the filter tells them apart", skip, async (c, ct) =>
            {
                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    await SubscribeAsync(ws, "{\"Containers\":[\"" + c + "\"],\"EventTypes\":[\"Modified\"],\"ValueTypes\":[\"SortedSet\"]}", ct);
                    await DataTypeApi.CommandAsync(c, "s", "SET", new object?[] { "x" }, ct);
                    await DataTypeApi.CommandAsync(c, "z", "ZADD", new object?[] { 1, "a" }, ct);
                    await DataTypeApi.CommandAsync(c, "z", "ZINCRBY", new object?[] { 2, "a" }, ct);
                    JsonElement first = await NextEventAsync(ws, _ => true, ct);
                    Check.Equal("z", first.GetProperty("Key").GetString(), "the sorted set only, never the string");
                    Check.Equal("ZADD", (first.GetProperty("Command").GetString() ?? String.Empty).ToUpperInvariant(), "the creating command");
                    JsonElement second = await NextEventAsync(ws, _ => true, ct);
                    Check.Equal("ZINCR", (second.GetProperty("Command").GetString() ?? String.Empty).ToUpperInvariant(), "the in-place change, named by its Redis keyspace event (zincr)");
                }
            }));

            cases.Add(SharedCase("T-WST-31", "An unknown operation is answered with 400 and its RequestId; Health reports the mode (beyond the catalog)", skip, async (c, ct) =>
            {
                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    await SendTextAsync(ws, "{\"RequestId\":\"x1\",\"Operation\":\"NoSuchOperation\"}", ct);
                    using (JsonDocument doc = JsonDocument.Parse(await ReceiveTextAsync(ws, ct)))
                    {
                        Check.Equal("x1", doc.RootElement.GetProperty("RequestId").GetString(), "correlated");
                        Check.Equal(400, doc.RootElement.GetProperty("StatusCode").GetInt32(), "400");
                        Check.True(doc.RootElement.GetRawText().Contains("NoSuchOperation", StringComparison.Ordinal), "names the operation");
                    }
                    WsResponseEnvelope h = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "h", Operation = "Health" }, ct);
                    Check.Equal(IsMemory() ? "Memory" : "Durable", DataTypeApi.Parse(CommandInterfaceSuite.Json(h.Result)).GetProperty("Mode").GetString(), "Mode");
                }
            }));

            // T-MCT-11 to 30: MCP memory tools, mode, and cross-checks.
            cases.Add(SharedCase("T-MCT-11", "pepperx_memory_stats reports the memory section (Durable: applicable false)", skip, async (c, ct) =>
            {
                JsonElement r = CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_memory_stats", "{}", ct));
                Check.Equal(IsMemory(), r.GetProperty("Applicable").GetBoolean(), "Applicable");
                Check.Equal(IsMemory() ? "Memory" : "Durable", r.GetProperty("Mode").GetString(), "Mode");
                if (IsMemory()) Check.True(r.GetProperty("MaxMemoryBytes").GetInt64() > 0, "limit");
            }));
            cases.Add(SharedCase("T-MCT-12", "pepperx_memory_top_keys lists the largest keys (Durable: applicable false)", skip, async (c, ct) =>
            {
                await DataTypeApi.CommandAsync(c, "big", "SET", new object?[] { new string('x', 30000) }, ct);
                await DataTypeApi.CommandAsync(c, "h", "HSET", new object?[] { "f", "v" }, ct);
                JsonElement r = CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_memory_top_keys", "{\"container\":\"" + c + "\",\"count\":5,\"valueType\":\"String\"}", ct));
                Check.Equal(IsMemory(), r.GetProperty("Applicable").GetBoolean(), "Applicable");
                if (!IsMemory()) return;
                JsonElement keys = r.GetProperty("Keys");
                Check.Equal(1, keys.GetArrayLength(), "strings only");
                Check.Equal("big", keys[0].GetProperty("Key").GetString(), "the big string");
            }));
            cases.Add(SharedCase("T-MCT-13", "pepperx_memory_update changes sampling live (Durable: a tool error)", skip, async (c, ct) =>
            {
                string raw = await McpProtocolSuite.CallToolAsync("pepperx_memory_update", "{\"evictionSampleSize\":6}", ct);
                if (!IsMemory())
                {
                    Check.True(IsToolError(raw) && raw.Contains("NotSupportedInMode", StringComparison.Ordinal), "refused: " + raw);
                    return;
                }
                JsonElement r = CommandInterfaceSuite.Structured(raw);
                Check.Equal(6, r.GetProperty("EvictionSampleSize").GetInt32(), "applied");
                CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_memory_update", "{\"evictionSampleSize\":5}", ct));
            }));
            cases.Add(SharedCase("T-MCT-14", "pepperx_memory_top_keys refuses a bad count or type", skip, async (c, ct) =>
            {
                Check.True(IsToolError(await McpProtocolSuite.CallToolAsync("pepperx_memory_top_keys", "{\"count\":0}", ct)), "count 0");
                Check.True(IsToolError(await McpProtocolSuite.CallToolAsync("pepperx_memory_top_keys", "{\"count\":5000}", ct)), "count 5000");
                Check.True(IsToolError(await McpProtocolSuite.CallToolAsync("pepperx_memory_top_keys", "{\"valueType\":\"Banana\"}", ct)), "bad type");
            }));
            cases.Add(SharedCase("T-MCT-15", "pepperx_stats carries the mode and keys by type", skip, async (c, ct) =>
            {
                await DataTypeApi.CommandAsync(c, "h", "HSET", new object?[] { "f", "v" }, ct);
                JsonElement r = CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_stats", "{}", ct));
                Check.Equal(IsMemory() ? "Memory" : "Durable", r.GetProperty("Mode").GetString(), "Mode");
                Check.True(r.GetProperty("KeysByType").GetProperty("Hash").GetInt64() >= 1, "KeysByType");
            }));
            cases.Add(Case("T-MCT-16", "An object write past the memory limit is a tool error naming InsufficientStorage", skip, async ct =>
            {
                await using (RestTestServer server = await SmallMemoryAsync(false, false, true, ct))
                {
                    await CreateMemContainerAsync(server, ct);
                    string data = Convert.ToBase64String(new byte[1024 * 1024]);
                    string? refused = null;
                    for (int i = 0; i < 40 && refused == null; i++)
                    {
                        string raw = await McpProtocolSuite.CallToolTcpAsync(server.McpTcpPort, "pepperx_object_write", "{\"container\":\"mem\",\"key\":\"k" + i + "\",\"dataBase64\":\"" + data + "\"}", ct);
                        if (IsToolError(raw)) refused = raw;
                    }
                    Check.True(refused != null, "a write was refused");
                    Check.True(refused!.Contains("InsufficientStorage", StringComparison.Ordinal) || refused.Contains("memory", StringComparison.OrdinalIgnoreCase), "names the cause: " + refused.Substring(0, Math.Min(400, refused.Length)));
                }
            }));
            string[] memoryTools = new string[] { "pepperx_memory_stats", "pepperx_memory_top_keys", "pepperx_memory_update" };
            n = 17;
            foreach (string tool in memoryTools)
            {
                string t = tool;
                cases.Add(SharedCase("T-MCT-" + n++, t + " has a closed camelCase schema", skip, async (c, ct) =>
                {
                    JsonElement schema = ToolEntry(await McpProtocolSuite.ToolsListAsync(ct), t).GetProperty("inputSchema");
                    Check.Equal(JsonValueKind.False, schema.GetProperty("additionalProperties").ValueKind, "closed");
                    foreach (JsonProperty p in schema.GetProperty("properties").EnumerateObject()) Check.True(Char.IsLower(p.Name[0]), p.Name + " camelCase");
                }));
            }
            cases.Add(SharedCase("T-MCT-20", "An off-schema argument to a memory tool is refused", skip, async (c, ct) =>
            {
                string raw = await McpProtocolSuite.CallToolAsync("pepperx_memory_top_keys", "{\"Count\":3}", ct);
                Check.True(IsToolError(raw) || raw.Contains("-32602", StringComparison.Ordinal), "refused: " + raw);
            }));
            cases.Add(SharedCase("T-MCT-21", "Memory tools over the TCP transport", skip, async (c, ct) =>
            {
                JsonElement r = CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolTcpAsync("pepperx_memory_stats", "{}", ct));
                Check.Equal(IsMemory(), r.GetProperty("Applicable").GetBoolean(), "Applicable over TCP");
                JsonElement s = CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolTcpAsync("pepperx_stats", "{}", ct));
                Check.Equal(IsMemory() ? "Memory" : "Durable", s.GetProperty("Mode").GetString(), "mode over TCP");
            }));
            cases.Add(SharedCase("T-MCT-22", "Memory tools over HTTP and TCP agree", skip, async (c, ct) =>
            {
                JsonElement http = CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_memory_top_keys", "{\"count\":1}", ct));
                JsonElement tcp = CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolTcpAsync("pepperx_memory_top_keys", "{\"count\":1}", ct));
                Check.Equal(http.GetProperty("Applicable").GetBoolean(), tcp.GetProperty("Applicable").GetBoolean(), "Applicable");
                Check.Equal(http.GetProperty("Mode").GetString(), tcp.GetProperty("Mode").GetString(), "Mode");
            }));
            cases.Add(SharedCase("T-MCT-23", "tools/list carries the memory tools on both targets", skip, async (c, ct) =>
            {
                string list = await McpProtocolSuite.ToolsListAsync(ct);
                foreach (string t in memoryTools) Check.True(list.Contains("\"name\":\"" + t + "\"", StringComparison.Ordinal), t + " listed");
            }));
            cases.Add(SharedCase("T-MCT-24", "Memory and stats tool descriptions explain the modes and data types", skip, async (c, ct) =>
            {
                string list = await McpProtocolSuite.ToolsListAsync(ct);
                string stats = ToolEntry(list, "pepperx_stats").GetProperty("description").GetString()!;
                Check.True(stats.Contains("Memory", StringComparison.Ordinal) && stats.Contains("Durable", StringComparison.Ordinal), "stats names both modes");
                Check.True(stats.Contains("data type", StringComparison.OrdinalIgnoreCase), "stats names data types");
                string memory = ToolEntry(list, "pepperx_memory_stats").GetProperty("description").GetString()!;
                Check.True(memory.Contains("noeviction", StringComparison.Ordinal) && memory.Contains("Durable", StringComparison.Ordinal), "memory stats explains policies and Durable");
                string top = ToolEntry(list, "pepperx_memory_top_keys").GetProperty("description").GetString()!;
                Check.True(top.Contains("MEMORY USAGE", StringComparison.Ordinal), "top keys explains the measure");
            }));
            cases.Add(SharedCase("T-MCT-25", "Paging past the end of a large value returns an empty page with the total", skip, async (c, ct) =>
            {
                object?[] members = Enumerable.Range(0, 30).Select(i => (object?)("m" + i)).ToArray();
                await DataTypeApi.CommandAsync(c, "l", "RPUSH", members, ct);
                JsonElement page = CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_object_read", "{\"container\":\"" + c + "\",\"key\":\"l\",\"offset\":40,\"count\":5}", ct));
                Check.Equal(0, page.GetProperty("Value").GetProperty("Value").GetArrayLength(), "empty page");
                Check.Equal(30L, page.GetProperty("MemberCount").GetInt64(), "total");
            }));
            cases.Add(SharedCase("T-MCT-26", "Paging a large value in steps visits every member once", skip, async (c, ct) =>
            {
                object?[] members = Enumerable.Range(0, 25).Select(i => (object?)("m" + i.ToString("00"))).ToArray();
                await DataTypeApi.CommandAsync(c, "l", "RPUSH", members, ct);
                List<string> seen = new List<string>();
                for (int offset = 0; offset < 25; offset += 7)
                {
                    JsonElement page = CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_object_read", "{\"container\":\"" + c + "\",\"key\":\"l\",\"offset\":" + offset + ",\"count\":7}", ct));
                    foreach (JsonElement m in page.GetProperty("Value").GetProperty("Value").EnumerateArray()) seen.Add(m.GetString()!);
                }
                Check.Equal(String.Join(",", members), String.Join(",", seen), "every member in order");
            }));
            cases.Add(SharedCase("T-MCT-27", "pepperx_command on a hash replies as REST /command does", skip, async (c, ct) =>
            {
                await DataTypeApi.CommandAsync(c, "h", "HSET", new object?[] { "a", "1", "b", "2" }, ct);
                JsonElement rest = await DataTypeApi.CommandAsync(c, "h", "HGETALL", Array.Empty<object?>(), ct);
                JsonElement mcp = CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_command", "{\"container\":\"" + c + "\",\"key\":\"h\",\"command\":\"HGETALL\"}", ct));
                Check.Equal(rest.GetRawText(), mcp.GetRawText(), "same reply");
            }));
            cases.Add(SharedCase("T-MCT-28", "pepperx_command on a sorted set replies as REST /command does", skip, async (c, ct) =>
            {
                await DataTypeApi.CommandAsync(c, "z", "ZADD", new object?[] { 1.5, "a", 2, "b" }, ct);
                JsonElement rest = await DataTypeApi.CommandAsync(c, "z", "ZRANGE", new object?[] { 0, -1, "WITHSCORES" }, ct);
                JsonElement mcp = CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_command", "{\"container\":\"" + c + "\",\"key\":\"z\",\"command\":\"ZRANGE\",\"arguments\":[0,-1,\"WITHSCORES\"]}", ct));
                Check.Equal(rest.GetRawText(), mcp.GetRawText(), "same reply");
            }));
            cases.Add(SharedCase("T-MCT-29", "pepperx_transaction commits as REST /transaction does", skip, async (c, ct) =>
            {
                string tx = "{\"Commands\":[{\"Key\":\"n\",\"Command\":\"INCRBY\",\"Arguments\":[5]},{\"Key\":\"n\",\"Command\":\"GET\"}]}";
                JsonElement rest = await DataTypeApi.PostAsync("/v1.0/containers/" + c + "/transaction", tx, 200, ct);
                JsonElement mcp = CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_transaction", "{\"container\":\"" + c + "\",\"commands\":[{\"key\":\"n\",\"command\":\"INCRBY\",\"arguments\":[5]},{\"key\":\"n\",\"command\":\"GET\"}]}", ct));
                Check.True(rest.GetProperty("Executed").GetBoolean() && mcp.GetProperty("Executed").GetBoolean(), "both executed");
                Check.Equal("5", rest.GetProperty("Replies")[1].GetRawText().Trim('"'), "REST read its write");
                Check.Equal("10", mcp.GetProperty("Replies")[1].GetRawText().Trim('"'), "MCP read its write");
            }));
            cases.Add(SharedCase("T-MCT-30", "pepperx_transaction aborts on a changed watch as REST does", skip, async (c, ct) =>
            {
                await DataTypeApi.CommandAsync(c, "w", "SET", new object?[] { "1" }, ct);
                await DataTypeApi.CommandAsync(c, "w", "SET", new object?[] { "1b" }, ct);
                string tx = "{\"Watch\":[{\"Key\":\"w\",\"Version\":1}],\"Commands\":[{\"Key\":\"w\",\"Command\":\"SET\",\"Arguments\":[\"2\"]}]}";
                JsonElement rest = await DataTypeApi.PostAsync("/v1.0/containers/" + c + "/transaction", tx, 200, ct);
                JsonElement mcp = CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_transaction", "{\"container\":\"" + c + "\",\"watch\":[{\"key\":\"w\",\"version\":1}],\"commands\":[{\"key\":\"w\",\"command\":\"SET\",\"arguments\":[\"2\"]}]}", ct));
                Check.False(rest.GetProperty("Executed").GetBoolean(), "REST aborted on the stale watch");
                Check.False(mcp.GetProperty("Executed").GetBoolean(), "MCP aborted on the stale watch");
                Check.Equal("1b", (await DataTypeApi.ReplyAsync(c, "w", "GET", Array.Empty<object?>(), ct)).GetString(), "unchanged by an aborted transaction");
            }));

            return new TestSuiteDescriptor(Suite, "S3, WebSocket, and MCP surfaces (M14)", cases);
        }

        #region Helpers

        private static TestCaseDescriptor Case(string id, string name, string? skip, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(Suite, id, id + " " + name, body, skipReason: skip);
        }

        private static TestCaseDescriptor SharedCase(string id, string name, string? skip, Func<string, CancellationToken, Task> body)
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

        private static bool IsMemory()
        {
            return TestTarget.Current == TestTargetEnum.Memory;
        }

        private static object?[] Second(string[] family)
        {
            switch (family[0])
            {
                case "Hash": return new object?[] { "g", "w" };
                case "List": return new object?[] { "c" };
                case "Set": return new object?[] { "c" };
                case "SortedSet": return new object?[] { "2", "n" };
                default: return new object?[] { "$.a", "2" };
            }
        }

        private static Task<RestTestServer> SmallMemoryAsync(bool s3, bool ws, bool mcp, CancellationToken ct, string policy = "noeviction")
        {
            return RestTestServer.StartAsync(TestTargetEnum.Memory, s3, false, ws, mcp, settings =>
            {
                settings.Storage.Memory.MaxMemoryBytes = 16L * 1024 * 1024;
                settings.Storage.Memory.EvictionPolicy = policy;
            }, ct);
        }

        private static AmazonS3Client S3For(RestTestServer server)
        {
            AmazonS3Config config = new AmazonS3Config
            {
                ServiceURL = server.S3ServiceUrl,
                ForcePathStyle = true,
                UseHttp = true,
                AuthenticationRegion = "us-west-1",
                RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
                MaxErrorRetry = 0
            };
            return new AmazonS3Client(new BasicAWSCredentials("pepperx", "pepperx"), config);
        }

        private static async Task CreateMemContainerAsync(RestTestServer server, CancellationToken ct)
        {
            using (System.Net.Http.StringContent body = new System.Net.Http.StringContent("{\"Name\":\"mem\"}", Encoding.UTF8, "application/json"))
            {
                System.Net.Http.HttpResponseMessage created = await server.Client.PutAsync("/v1.0/containers", body, ct);
                Check.Equal(201, (int)created.StatusCode, "container created");
            }
        }

        private static async Task<ClientWebSocket> ConnectAsync(RestTestServer server, CancellationToken ct)
        {
            ClientWebSocket ws = new ClientWebSocket();
            await ws.ConnectAsync(new Uri("ws://127.0.0.1:" + server.WsPort + "/"), ct);
            return ws;
        }

        private static async Task<string> SubscribeAsync(ClientWebSocket ws, string filterJson, CancellationToken ct)
        {
            await SendTextAsync(ws, "{\"RequestId\":\"sub\",\"Operation\":\"Subscribe\",\"Body\":" + filterJson + "}", ct);
            using (JsonDocument doc = JsonDocument.Parse(await ReceiveTextAsync(ws, ct)))
            {
                Check.True(doc.RootElement.GetProperty("Success").GetBoolean(), "subscribed: " + doc.RootElement.GetRawText());
                return doc.RootElement.GetProperty("Result").GetProperty("SubscriptionId").GetString() ?? String.Empty;
            }
        }

        private static async Task<JsonElement> NextEventAsync(ClientWebSocket ws, Func<JsonElement, bool> match, CancellationToken ct)
        {
            using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeout.CancelAfter(_Wait);
                while (true)
                {
                    string text = await ReceiveTextAsync(ws, timeout.Token);
                    using (JsonDocument doc = JsonDocument.Parse(text))
                    {
                        if (doc.RootElement.GetProperty("Type").GetString() != "Notification") continue;
                        JsonElement evt = doc.RootElement.GetProperty("Event");
                        if (match(evt)) return evt.Clone();
                    }
                }
            }
        }

        private static async Task SendTextAsync(ClientWebSocket ws, string text, CancellationToken ct)
        {
            await ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, ct);
        }

        private static async Task<string> ReceiveTextAsync(ClientWebSocket ws, CancellationToken ct)
        {
            byte[] buffer = new byte[65536];
            using (MemoryStream ms = new MemoryStream())
            {
                WebSocketReceiveResult result;
                do
                {
                    result = await ws.ReceiveAsync(buffer, ct);
                    ms.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        private static bool IsToolError(string raw)
        {
            return raw.Contains("\"isError\":true", StringComparison.Ordinal) || raw.Contains("\"error\":{", StringComparison.Ordinal);
        }

        private static JsonElement ToolEntry(string toolsList, string name)
        {
            string json = toolsList;
            foreach (string line in toolsList.Split('\n')) if (line.StartsWith("data:", StringComparison.Ordinal)) json = line.Substring(5).Trim();
            JsonElement tools = DataTypeApi.Parse(json).GetProperty("result").GetProperty("tools");
            return tools.EnumerateArray().Single(t => t.GetProperty("name").GetString() == name).Clone();
        }

        #endregion
    }
}
