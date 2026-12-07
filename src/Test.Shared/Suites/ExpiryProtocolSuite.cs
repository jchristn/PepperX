namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Net.Http;
    using System.Net.WebSockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.Runtime;
    using Amazon.S3;
    using Amazon.S3.Model;
    using StackExchange.Redis;
    using Touchstone.Core;

    /// <summary>
    /// Object expiry over every protocol against an in-process server: how each one sets, reports, changes,
    /// and clears it, and that an expired object is invisible identically on all of them.
    /// </summary>
    public static class ExpiryProtocolSuite
    {
        private const string SuiteId = "ExpiryProtocols";
        private const string ExpiresHeader = "x-pepperx-expires-utc";

        private static readonly SemaphoreSlim _Gate = new SemaphoreSlim(1, 1);
        private static readonly ConnectionMultiplexer?[] _RedisByTarget = new ConnectionMultiplexer?[2];

        private static ConnectionMultiplexer? CachedRedis
        {
            get
            {
                return _RedisByTarget[(int)TestTarget.Current];
            }
            set
            {
                _RedisByTarget[(int)TestTarget.Current] = value;
            }
        }

        private static readonly HttpClient?[] _McpByTarget = new HttpClient?[2];

        private static HttpClient? CachedMcp
        {
            get
            {
                return _McpByTarget[(int)TestTarget.Current];
            }
            set
            {
                _McpByTarget[(int)TestTarget.Current] = value;
            }
        }

        private static readonly string?[] _McpSessionByTarget = new string?[2];

        private static string? CachedMcpSession
        {
            get
            {
                return _McpSessionByTarget[(int)TestTarget.Current];
            }
            set
            {
                _McpSessionByTarget[(int)TestTarget.Current] = value;
            }
        }

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: SuiteId,
                displayName: "Expiry across protocols",
                cases: new List<TestCaseDescriptor>
                {
                    ExpiryTestHelper.Case(SuiteId, "RestHeadersAndRoutes", "REST: TTL headers on put, expiry header on get and head, the expiry and default-ttl routes", async ct =>
                    {
                        HttpClient http = (await SharedServer.GetAsync(ct)).Client;
                        string c = await NewRestContainerAsync(http, null, ct);

                        HttpRequestMessage put = new HttpRequestMessage(HttpMethod.Put, "/v1.0/containers/" + c + "/object?key=k") { Content = new StringContent("v") };
                        put.Headers.TryAddWithoutValidation("x-pepperx-ttl-seconds", "600");
                        HttpResponseMessage written = await http.SendAsync(put, ct);
                        Check.Equal(201, (int)written.StatusCode, "write with TTL header");
                        Check.True(ExpiryTestHelper.Near(DateTime.UtcNow.AddSeconds(600), await JsonDate(written, "ExpiresUtc", ct), 5), "write response carries ExpiresUtc");

                        HttpResponseMessage get = await http.GetAsync("/v1.0/containers/" + c + "/object?key=k", ct);
                        Check.True(ExpiryTestHelper.Near(DateTime.UtcNow.AddSeconds(600), HeaderDate(get), 5), "GET carries the expiry header");
                        string exposed = get.Headers.TryGetValues("Access-Control-Expose-Headers", out IEnumerable<string>? expose) ? String.Join(",", expose) : String.Empty;
                        Check.True(exposed.Contains(ExpiresHeader, StringComparison.OrdinalIgnoreCase), "browsers may read the expiry header (CORS expose)");
                        string allowed = get.Headers.TryGetValues("Access-Control-Allow-Headers", out IEnumerable<string>? allow) ? String.Join(",", allow) : String.Empty;
                        Check.True(allowed.Contains("x-pepperx-ttl-seconds", StringComparison.OrdinalIgnoreCase) && allowed.Contains("x-pepperx-no-expiry", StringComparison.OrdinalIgnoreCase), "browsers may send the expiry headers (CORS allow)");
                        HttpResponseMessage head = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/v1.0/containers/" + c + "/object?key=k"), ct);
                        Check.True(ExpiryTestHelper.Near(DateTime.UtcNow.AddSeconds(600), HeaderDate(head), 5), "HEAD carries the expiry header");
                        HttpResponseMessage meta = await http.GetAsync("/v1.0/containers/" + c + "/object/metadata?key=k", ct);
                        Check.True(ExpiryTestHelper.Near(DateTime.UtcNow.AddSeconds(600), await JsonDate(meta, "ExpiresUtc", ct), 5), "metadata carries ExpiresUtc");

                        HttpResponseMessage cleared = await PutJson(http, "/v1.0/containers/" + c + "/object/expiry?key=k", "{}", ct);
                        Check.Equal(200, (int)cleared.StatusCode, "clear expiry");
                        string clearedBody = await cleared.Content.ReadAsStringAsync(ct);
                        Check.True(clearedBody.Contains("\"Applied\":true", StringComparison.Ordinal), "clear applied");
                        HttpResponseMessage persistent = await http.GetAsync("/v1.0/containers/" + c + "/object?key=k", ct);
                        Check.False(persistent.Headers.Contains(ExpiresHeader), "no expiry header once cleared");

                        HttpResponseMessage gt = await PutJson(http, "/v1.0/containers/" + c + "/object/expiry?key=k", "{\"TtlSeconds\":60,\"Condition\":\"IfGreater\"}", ct);
                        Check.True((await gt.Content.ReadAsStringAsync(ct)).Contains("\"Applied\":false", StringComparison.Ordinal), "GT on no expiry is not applied");

                        HttpResponseMessage both = await PutJson(http, "/v1.0/containers/" + c + "/object/expiry?key=k", "{\"TtlSeconds\":60,\"ExpiresUtc\":\"2099-01-01T00:00:00Z\"}", ct);
                        Check.Equal(400, (int)both.StatusCode, "both fields is a 400");
                        HttpResponseMessage missing = await PutJson(http, "/v1.0/containers/" + c + "/object/expiry?key=nope", "{\"TtlSeconds\":60}", ct);
                        Check.Equal(404, (int)missing.StatusCode, "missing key is a 404");

                        HttpRequestMessage bad = new HttpRequestMessage(HttpMethod.Put, "/v1.0/containers/" + c + "/object?key=bad") { Content = new StringContent("v") };
                        bad.Headers.TryAddWithoutValidation("x-pepperx-ttl-seconds", "soon");
                        Check.Equal(400, (int)(await http.SendAsync(bad, ct)).StatusCode, "malformed TTL header is a 400");
                        HttpRequestMessage conflict = new HttpRequestMessage(HttpMethod.Put, "/v1.0/containers/" + c + "/object?key=bad") { Content = new StringContent("v") };
                        conflict.Headers.TryAddWithoutValidation("x-pepperx-ttl-seconds", "10");
                        conflict.Headers.TryAddWithoutValidation("x-pepperx-no-expiry", "true");
                        Check.Equal(400, (int)(await http.SendAsync(conflict, ct)).StatusCode, "TTL and no-expiry together is a 400");
                        HttpRequestMessage past = new HttpRequestMessage(HttpMethod.Put, "/v1.0/containers/" + c + "/object?key=bad") { Content = new StringContent("v") };
                        past.Headers.TryAddWithoutValidation("x-pepperx-expires-utc", "2001-01-01T00:00:00Z");
                        Check.Equal(400, (int)(await http.SendAsync(past, ct)).StatusCode, "a past absolute expiry on write is a 400");

                        HttpResponseMessage envelope = await http.PostAsync("/v1.0/containers/" + c + "/object?key=env",
                            new StringContent("{\"DataBase64\":\"" + Convert.ToBase64String(Encoding.UTF8.GetBytes("e")) + "\",\"ExpiresUtc\":\"2099-06-01T00:00:00Z\"}", Encoding.UTF8, "application/json"), ct);
                        Check.Equal(201, (int)envelope.StatusCode, "envelope write");
                        Check.True(ExpiryTestHelper.Near(new DateTime(2099, 6, 1, 0, 0, 0, DateTimeKind.Utc), await JsonDate(envelope, "ExpiresUtc", ct), 0.01), "envelope ExpiresUtc honoured");

                        HttpResponseMessage dttl = await PutJson(http, "/v1.0/containers/" + c + "/default-ttl", "{\"Seconds\":300}", ct);
                        Check.Equal(200, (int)dttl.StatusCode, "default-ttl route");
                        Check.True((await dttl.Content.ReadAsStringAsync(ct)).Contains("\"DefaultTtlSeconds\":300", StringComparison.Ordinal), "container reports the default");
                        HttpResponseMessage defaulted = await http.PutAsync("/v1.0/containers/" + c + "/object?key=d", new StringContent("d"), ct);
                        Check.True(ExpiryTestHelper.Near(DateTime.UtcNow.AddSeconds(300), await JsonDate(defaulted, "ExpiresUtc", ct), 5), "default TTL applied over REST");
                        HttpRequestMessage never = new HttpRequestMessage(HttpMethod.Put, "/v1.0/containers/" + c + "/object?key=never") { Content = new StringContent("n") };
                        never.Headers.TryAddWithoutValidation("x-pepperx-no-expiry", "true");
                        HttpResponseMessage neverWritten = await http.SendAsync(never, ct);
                        Check.False((await neverWritten.Content.ReadAsStringAsync(ct)).Contains("ExpiresUtc", StringComparison.Ordinal), "no-expiry header overrides the default");

                        HttpResponseMessage expireNow = await PutJson(http, "/v1.0/containers/" + c + "/object/expiry?key=env", "{\"TtlSeconds\":0}", ct);
                        Check.Equal(200, (int)expireNow.StatusCode, "expire immediately");
                        // Durable evaluates expiry against the PostgreSQL clock: wait until the key is invisible.
                        Check.True(await TestWait.UntilAsync(async () => (int)(await http.GetAsync("/v1.0/containers/" + c + "/object?key=env", ct)).StatusCode == 404, ct), "GET turns 404 after expiry");
                        Check.Equal(404, (int)(await http.GetAsync("/v1.0/containers/" + c + "/object?key=env", ct)).StatusCode, "GET after expiry is 404");
                        Check.Equal(404, (int)(await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/v1.0/containers/" + c + "/object?key=env"), ct)).StatusCode, "HEAD after expiry is 404");
                        Check.Equal(404, (int)(await http.DeleteAsync("/v1.0/containers/" + c + "/object?key=env", ct)).StatusCode, "DELETE after expiry is 404");
                        string listedWithExpiry = await (await http.PostAsync("/v1.0/containers/" + c + "/objects/enumerate", new StringContent("{\"Prefix\":\"d\"}", Encoding.UTF8, "application/json"), ct)).Content.ReadAsStringAsync(ct);
                        Check.True(listedWithExpiry.Contains("\"ExpiresUtc\"", StringComparison.Ordinal), "REST enumeration carries ExpiresUtc");
                        string list = await (await http.GetAsync("/v1.0/containers/" + c + "/objects", ct)).Content.ReadAsStringAsync(ct);
                        Check.False(list.Contains("\"env\"", StringComparison.Ordinal), "list excludes the expired key");
                    }),

                    ExpiryTestHelper.Case(SuiteId, "S3Metadata", "S3: expiry through x-amz-meta-pepperx-* user metadata", async ct =>
                    {
                        HttpClient http = (await SharedServer.GetAsync(ct)).Client;
                        string bucket = DbTest.NewContainerName();
                        using (AmazonS3Client s3 = await S3Async(ct))
                        {
                            await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct);
                            PutObjectRequest put = new PutObjectRequest { BucketName = bucket, Key = "obj", ContentBody = "s3-body" };
                            put.Metadata.Add("pepperx-ttl-seconds", "900");
                            await s3.PutObjectAsync(put, ct);

                            GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync(bucket, "obj", ct);
                            string? headExpiry = head.Metadata["x-amz-meta-pepperx-expires-utc"];
                            Check.True(ExpiryTestHelper.Near(DateTime.UtcNow.AddSeconds(900), ParseDate(headExpiry), 5), "HeadObject returns the expiry as user metadata");
                            using (GetObjectResponse got = await s3.GetObjectAsync(bucket, "obj", ct))
                            {
                                Check.True(ExpiryTestHelper.Near(DateTime.UtcNow.AddSeconds(900), ParseDate(got.Metadata["x-amz-meta-pepperx-expires-utc"]), 5), "GetObject returns the expiry as user metadata");
                            }

                            PutObjectRequest at = new PutObjectRequest { BucketName = bucket, Key = "at", ContentBody = "x" };
                            at.Metadata.Add("pepperx-expires-utc", "2099-01-02T03:04:05Z");
                            await s3.PutObjectAsync(at, ct);
                            Check.True(ExpiryTestHelper.Near(new DateTime(2099, 1, 2, 3, 4, 5, DateTimeKind.Utc), ParseDate((await s3.GetObjectMetadataAsync(bucket, "at", ct)).Metadata["x-amz-meta-pepperx-expires-utc"]), 0.01), "absolute expiry honoured");

                            PutObjectRequest bad = new PutObjectRequest { BucketName = bucket, Key = "bad", ContentBody = "x" };
                            bad.Metadata.Add("pepperx-ttl-seconds", "-3");
                            AmazonS3Exception? rejected = null;
                            try { await s3.PutObjectAsync(bad, ct); } catch (AmazonS3Exception ex) { rejected = ex; }
                            Check.NotNull(rejected, "invalid TTL rejected");

                            PutObjectRequest plain = new PutObjectRequest { BucketName = bucket, Key = "plain", ContentBody = "x" };
                            await s3.PutObjectAsync(plain, ct);
                            Check.True(String.IsNullOrEmpty((await s3.GetObjectMetadataAsync(bucket, "plain", ct)).Metadata["x-amz-meta-pepperx-expires-utc"]), "no expiry metadata when none set");

                            await PutJson(http, "/v1.0/containers/" + bucket + "/object/expiry?key=obj", "{\"TtlSeconds\":0}", ct);
                            Check.True(await TestWait.UntilAsync(async () => await S3Status(() => s3.GetObjectMetadataAsync(bucket, "obj", ct)) == System.Net.HttpStatusCode.NotFound, ct), "HeadObject turns 404 after expiry");
                            Check.Equal(System.Net.HttpStatusCode.NotFound, await S3Status(() => s3.GetObjectMetadataAsync(bucket, "obj", ct)), "HeadObject after expiry is 404");
                            Check.Equal(System.Net.HttpStatusCode.NotFound, await S3Status(async () => { using (await s3.GetObjectAsync(bucket, "obj", ct)) { } }), "GetObject after expiry is 404");
                            ListObjectsV2Response listed = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket }, ct);
                            Check.False((listed.S3Objects ?? new List<S3Object>()).Any(o => o.Key == "obj"), "ListObjectsV2 excludes the expired key");
                        }
                    }),

                    ExpiryTestHelper.Case(SuiteId, "WebsocketOperations", "WebSocket: TTL on ObjectWrite and the ObjectUpdateExpiry operation", async ct =>
                    {
                        RestTestServer server = await SharedServer.GetAsync(ct);
                        string c = await NewRestContainerAsync(server.Client, null, ct);
                        using (ClientWebSocket ws = new ClientWebSocket())
                        {
                            await ws.ConnectAsync(new Uri("ws://127.0.0.1:" + server.WsPort + "/"), ct);
                            using (JsonDocument write = await WsAsync(ws, "{\"RequestId\":\"w\",\"Operation\":\"ObjectWrite\",\"Container\":\"" + c + "\",\"Key\":\"k\",\"Body\":{\"DataBase64\":\"" + Convert.ToBase64String(Encoding.UTF8.GetBytes("ws")) + "\",\"TtlSeconds\":120}}", ct))
                            {
                                Check.Equal(201, write.RootElement.GetProperty("StatusCode").GetInt32(), "write succeeded");
                                Check.True(ExpiryTestHelper.Near(DateTime.UtcNow.AddSeconds(120), ParseDate(write.RootElement.GetProperty("Result").GetProperty("ExpiresUtc").GetString()), 5), "write result carries ExpiresUtc");
                            }
                            using (JsonDocument read = await WsAsync(ws, "{\"RequestId\":\"r\",\"Operation\":\"ObjectRead\",\"Container\":\"" + c + "\",\"Key\":\"k\"}", ct))
                            {
                                Check.True(read.RootElement.GetProperty("Result").TryGetProperty("ExpiresUtc", out JsonElement _), "read result carries ExpiresUtc");
                            }
                            using (JsonDocument upd = await WsAsync(ws, "{\"RequestId\":\"u\",\"Operation\":\"ObjectUpdateExpiry\",\"Container\":\"" + c + "\",\"Key\":\"k\",\"Body\":{}}", ct))
                            {
                                Check.True(upd.RootElement.GetProperty("Success").GetBoolean(), "clear succeeded");
                                Check.True(upd.RootElement.GetProperty("Result").GetProperty("Applied").GetBoolean(), "clear applied");
                            }
                            using (JsonDocument meta = await WsAsync(ws, "{\"RequestId\":\"m\",\"Operation\":\"ObjectReadMetadata\",\"Container\":\"" + c + "\",\"Key\":\"k\"}", ct))
                            {
                                Check.False(meta.RootElement.GetProperty("Result").TryGetProperty("ExpiresUtc", out JsonElement _), "expiry cleared");
                            }
                            using (JsonDocument expire = await WsAsync(ws, "{\"RequestId\":\"x\",\"Operation\":\"ObjectUpdateExpiry\",\"Container\":\"" + c + "\",\"Key\":\"k\",\"Body\":{\"TtlSeconds\":0}}", ct))
                            {
                                Check.True(expire.RootElement.GetProperty("Success").GetBoolean(), "expire succeeded");
                            }
                            bool gone = await TestWait.UntilAsync(async () =>
                            {
                                using (JsonDocument exists = await WsAsync(ws, "{\"RequestId\":\"e\",\"Operation\":\"ObjectExists\",\"Container\":\"" + c + "\",\"Key\":\"k\"}", ct))
                                {
                                    return !exists.RootElement.GetProperty("Result").GetProperty("Exists").GetBoolean();
                                }
                            }, ct);
                            Check.True(gone, "expired object does not exist");
                            using (JsonDocument again = await WsAsync(ws, "{\"RequestId\":\"y\",\"Operation\":\"ObjectUpdateExpiry\",\"Container\":\"" + c + "\",\"Key\":\"k\",\"Body\":{\"TtlSeconds\":60}}", ct))
                            {
                                Check.Equal(404, again.RootElement.GetProperty("StatusCode").GetInt32(), "an expired object cannot be revived");
                            }
                        }
                    }),

                    ExpiryTestHelper.Case(SuiteId, "McpTools", "MCP: ttlSeconds on pepperx_object_write and the pepperx_object_set_expiry tool", async ct =>
                    {
                        string c = DbTest.NewContainerName();
                        string created = await McpToolAsync("pepperx_container_create", "{\"name\":\"" + c + "\",\"defaultTtlSeconds\":45}", ct);
                        Check.True(created.Contains("DefaultTtlSeconds", StringComparison.Ordinal), "container created with a default TTL");

                        string payload = Convert.ToBase64String(Encoding.UTF8.GetBytes("mcp"));
                        string write = await McpToolAsync("pepperx_object_write", "{\"container\":\"" + c + "\",\"key\":\"k\",\"dataBase64\":\"" + payload + "\",\"ttlSeconds\":200}", ct);
                        Check.True(write.Contains("ExpiresUtc", StringComparison.Ordinal), "write result carries ExpiresUtc");
                        string meta = await McpToolAsync("pepperx_object_read_metadata", "{\"container\":\"" + c + "\",\"key\":\"k\"}", ct);
                        Check.True(meta.Contains("ExpiresUtc", StringComparison.Ordinal), "metadata carries ExpiresUtc");

                        string nx = await McpToolAsync("pepperx_object_set_expiry", "{\"container\":\"" + c + "\",\"key\":\"k\",\"ttlSeconds\":50,\"condition\":\"IfNoExpiry\"}", ct);
                        Check.True(nx.Contains("Applied\\\":false", StringComparison.Ordinal) || nx.Contains("\"Applied\":false", StringComparison.Ordinal), "NX not applied");
                        string badCondition = await McpToolAsync("pepperx_object_set_expiry", "{\"container\":\"" + c + "\",\"key\":\"k\",\"ttlSeconds\":50,\"condition\":\"Sometimes\"}", ct);
                        Check.True(badCondition.Contains("Unknown condition", StringComparison.Ordinal), "unknown condition refused");

                        await McpToolAsync("pepperx_object_set_expiry", "{\"container\":\"" + c + "\",\"key\":\"k\",\"ttlSeconds\":0}", ct);
                        string exists = String.Empty;
                        bool gone = await TestWait.UntilAsync(async () =>
                        {
                            exists = await McpToolAsync("pepperx_object_exists", "{\"container\":\"" + c + "\",\"key\":\"k\"}", ct);
                            return exists.Contains("false", StringComparison.Ordinal) && !exists.Contains("true", StringComparison.Ordinal);
                        }, ct);
                        Check.True(gone, "expired object does not exist over MCP: " + exists);

                        string dttl = await McpToolAsync("pepperx_container_set_default_ttl", "{\"container\":\"" + c + "\"}", ct);
                        Check.False(System.Text.RegularExpressions.Regex.IsMatch(dttl, "DefaultTtlSeconds\\\\?\":\\s*\\d"), "default TTL cleared");
                        Check.True(System.Text.RegularExpressions.Regex.IsMatch(created, "DefaultTtlSeconds\\\\?\":\\s*45"), "default TTL was 45 before clearing");
                    }),

                    ExpiryTestHelper.Case(SuiteId, "RespClient", "RESP: a standard Redis client sets, reads, changes, and clears TTLs", async ct =>
                    {
                        IDatabase db = (await RedisAsync(ct)).GetDatabase(0);
                        string key = "ttl-" + Guid.NewGuid().ToString("N");
                        Check.True(await db.StringSetAsync(key, "v", TimeSpan.FromSeconds(100)), "SET with expiry");
                        TimeSpan? ttl = await db.KeyTimeToLiveAsync(key);
                        Check.True(ttl.HasValue && ttl.Value.TotalSeconds > 95 && ttl.Value.TotalSeconds <= 100, "TTL reported");

                        Check.False(await db.KeyExpireAsync(key, TimeSpan.FromSeconds(50), ExpireWhen.GreaterThanCurrentExpiry), "GT with a shorter TTL is refused");
                        Check.True(await db.KeyExpireAsync(key, TimeSpan.FromSeconds(500), ExpireWhen.GreaterThanCurrentExpiry), "GT with a longer TTL applies");
                        Check.True(await db.KeyPersistAsync(key), "PERSIST");
                        Check.True((await db.KeyTimeToLiveAsync(key)) == null, "no TTL after PERSIST");
                        Check.True((await db.KeyExpireTimeAsync(key)) == null, "no EXPIRETIME after PERSIST");

                        // Compare with the requested absolute time, not a later clock reading, so a slow call cannot fail it.
                        DateTime requested = DateTime.UtcNow.AddSeconds(300);
                        Check.True(await db.KeyExpireAsync(key, requested), "EXPIREAT");
                        DateTime? at = await db.KeyExpireTimeAsync(key);
                        Check.True(ExpiryTestHelper.Near(requested, at, 1), "EXPIRETIME reported");

                        HttpResponseMessage head = await (await SharedServer.GetAsync(ct)).Client.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/v1.0/containers/resp0/object?key=" + key), ct);
                        Check.True(ExpiryTestHelper.Near(requested, HeaderDate(head), 1), "RESP-set expiry visible over REST");

                        await db.StringIncrementAsync("ctr-" + key);
                        await db.KeyExpireAsync("ctr-" + key, TimeSpan.FromSeconds(200));
                        await db.StringIncrementAsync("ctr-" + key);
                        TimeSpan? kept = await db.KeyTimeToLiveAsync("ctr-" + key);
                        Check.True(kept.HasValue && kept.Value.TotalSeconds > 190, "INCR keeps the TTL");

                        Check.True(await db.KeyExpireAsync(key, TimeSpan.Zero), "EXPIRE 0");
                        Check.True(await TestWait.UntilAsync(async () => !await db.KeyExistsAsync(key), ct), "key gone after EXPIRE 0");
                        Check.True((await db.StringGetAsync(key)).IsNull, "GET returns nil");
                        Check.Equal(-2L, (long)await db.ExecuteAsync("TTL", key), "TTL on a gone key is -2");
                        Check.False(await db.KeyDeleteAsync(key), "DEL on an expired key reports 0");
                    }),

                    ExpiryTestHelper.Case(SuiteId, "ExpiredInvisibleEverywhere", "An object expired on one protocol is invisible on all of them before the sweep", async ct =>
                    {
                        RestTestServer server = await SharedServer.GetAsync(ct);
                        HttpClient http = server.Client;
                        IDatabase redis = (await RedisAsync(ct)).GetDatabase(0);
                        string key = "parity-" + Guid.NewGuid().ToString("N");
                        await redis.StringSetAsync(key, "everywhere");
                        Check.Equal(200, (int)(await http.GetAsync("/v1.0/containers/resp0/object?key=" + key, ct)).StatusCode, "visible before expiry");

                        await http.SendAsync(new HttpRequestMessage(HttpMethod.Put, "/v1.0/containers/resp0/object/expiry?key=" + key) { Content = new StringContent("{\"TtlSeconds\":1}", Encoding.UTF8, "application/json") }, ct);
                        // Wait until the TTL has lapsed on the server's clock (PostgreSQL in Durable mode), then
                        // require every protocol to agree.
                        Check.True(await TestWait.UntilAsync(async () => (int)(await http.GetAsync("/v1.0/containers/resp0/object?key=" + key, ct)).StatusCode == 404, ct), "the one-second TTL lapses");

                        Check.Equal(404, (int)(await http.GetAsync("/v1.0/containers/resp0/object?key=" + key, ct)).StatusCode, "REST GET 404");
                        Check.Equal(404, (int)(await http.GetAsync("/v1.0/containers/resp0/object/metadata?key=" + key, ct)).StatusCode, "REST metadata 404");
                        Check.False(await redis.KeyExistsAsync(key), "RESP EXISTS 0");
                        Check.True((await redis.StringGetAsync(key)).IsNull, "RESP GET nil");
                        RedisResult keys = await redis.ExecuteAsync("KEYS", key);
                        Check.Equal(0, ((RedisResult[])keys!)!.Length, "RESP KEYS excludes it");
                        using (AmazonS3Client s3 = await S3Async(ct))
                        {
                            Check.Equal(System.Net.HttpStatusCode.NotFound, await S3Status(() => s3.GetObjectMetadataAsync("resp0", key, ct)), "S3 HEAD 404");
                        }
                        using (ClientWebSocket ws = new ClientWebSocket())
                        {
                            await ws.ConnectAsync(new Uri("ws://127.0.0.1:" + server.WsPort + "/"), ct);
                            using (JsonDocument exists = await WsAsync(ws, "{\"RequestId\":\"e\",\"Operation\":\"ObjectExists\",\"Container\":\"resp0\",\"Key\":\"" + key + "\"}", ct))
                            {
                                Check.False(exists.RootElement.GetProperty("Result").GetProperty("Exists").GetBoolean(), "WebSocket exists false");
                            }
                        }
                        string mcp = await McpToolAsync("pepperx_object_read_metadata", "{\"container\":\"resp0\",\"key\":\"" + key + "\"}", ct);
                        Check.True(mcp.Contains("not found", StringComparison.OrdinalIgnoreCase), "MCP reports not found");
                        string search = await (await http.PostAsync("/v1.0/objects/enumerate", new StringContent("{\"Prefix\":\"" + key + "\"}", Encoding.UTF8, "application/json"), ct)).Content.ReadAsStringAsync(ct);
                        Check.False(search.Contains(key, StringComparison.Ordinal), "search excludes it");
                    })
                });
        }

        private static async Task<string> NewRestContainerAsync(HttpClient http, long? defaultTtl, CancellationToken ct)
        {
            string name = DbTest.NewContainerName();
            string body = defaultTtl.HasValue ? "{\"Name\":\"" + name + "\",\"DefaultTtlSeconds\":" + defaultTtl.Value + "}" : "{\"Name\":\"" + name + "\"}";
            HttpResponseMessage created = await http.PutAsync("/v1.0/containers", new StringContent(body, Encoding.UTF8, "application/json"), ct);
            Check.Equal(201, (int)created.StatusCode, "container created");
            return name;
        }

        private static Task<HttpResponseMessage> PutJson(HttpClient http, string url, string json, CancellationToken ct)
        {
            return http.PutAsync(url, new StringContent(json, Encoding.UTF8, "application/json"), ct);
        }

        private static DateTime? HeaderDate(HttpResponseMessage response)
        {
            if (response.Headers.TryGetValues(ExpiresHeader, out IEnumerable<string>? values)) return ParseDate(values.FirstOrDefault());
            if (response.Content.Headers.TryGetValues(ExpiresHeader, out IEnumerable<string>? content)) return ParseDate(content.FirstOrDefault());
            return null;
        }

        private static DateTime? ParseDate(string? text)
        {
            if (String.IsNullOrEmpty(text)) return null;
            return DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
        }

        private static async Task<DateTime?> JsonDate(HttpResponseMessage response, string property, CancellationToken ct)
        {
            string body = await response.Content.ReadAsStringAsync(ct);
            using (JsonDocument doc = JsonDocument.Parse(body))
            {
                if (!doc.RootElement.TryGetProperty(property, out JsonElement value)) return null;
                return ParseDate(value.GetString());
            }
        }

        private static async Task<System.Net.HttpStatusCode> S3Status(Func<Task> action)
        {
            try
            {
                await action();
                return System.Net.HttpStatusCode.OK;
            }
            catch (AmazonS3Exception ex)
            {
                return ex.StatusCode;
            }
        }

        private static async Task<AmazonS3Client> S3Async(CancellationToken ct)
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

        private static async Task<JsonDocument> WsAsync(ClientWebSocket ws, string json, CancellationToken ct)
        {
            await ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, ct);
            using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                byte[] buffer = new byte[65536];
                using (System.IO.MemoryStream ms = new System.IO.MemoryStream())
                {
                    WebSocketReceiveResult result;
                    do
                    {
                        result = await ws.ReceiveAsync(buffer, timeout.Token);
                        ms.Write(buffer, 0, result.Count);
                    }
                    while (!result.EndOfMessage);
                    return JsonDocument.Parse(ms.ToArray());
                }
            }
        }

        private static async Task<ConnectionMultiplexer> RedisAsync(CancellationToken ct)
        {
            if (CachedRedis != null) return CachedRedis;
            await _Gate.WaitAsync(ct);
            try
            {
                if (CachedRedis == null)
                {
                    RestTestServer server = await SharedServer.GetAsync(ct);
                    ConfigurationOptions options = ConfigurationOptions.Parse("127.0.0.1:" + server.RespPort);
                    options.AbortOnConnectFail = false;
                    options.ConnectTimeout = 15000;
                    options.AllowAdmin = true;
                    CachedRedis = await ConnectionMultiplexer.ConnectAsync(options);
                }
            }
            finally
            {
                _Gate.Release();
            }
            return CachedRedis;
        }

        private static async Task<string> McpToolAsync(string tool, string argumentsJson, CancellationToken ct)
        {
            HttpClient http = await McpAsync(ct);
            string payload = "{\"jsonrpc\":\"2.0\",\"id\":" + Random.Shared.Next(2, 100000) + ",\"method\":\"tools/call\",\"params\":{\"name\":\"" + tool + "\",\"arguments\":" + argumentsJson + "}}";
            using (HttpRequestMessage request = McpRequest(payload))
            using (HttpResponseMessage response = await http.SendAsync(request, ct))
            {
                return await response.Content.ReadAsStringAsync(ct);
            }
        }

        private static async Task<HttpClient> McpAsync(CancellationToken ct)
        {
            if (CachedMcp != null) return CachedMcp;
            await _Gate.WaitAsync(ct);
            try
            {
                if (CachedMcp == null)
                {
                    RestTestServer server = await SharedServer.GetAsync(ct);
                    HttpClient client = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + server.McpHttpPort), Timeout = TimeSpan.FromSeconds(30) };
                    CachedMcp = client;
                    string init = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-11-25\",\"capabilities\":{},\"clientInfo\":{\"name\":\"touchstone\",\"version\":\"1\"}}}";
                    using (HttpRequestMessage request = McpRequest(init))
                    using (HttpResponseMessage response = await client.SendAsync(request, ct))
                    {
                        if (response.Headers.TryGetValues("MCP-Session-Id", out IEnumerable<string>? values)) CachedMcpSession = values.FirstOrDefault();
                    }
                    using (HttpRequestMessage request = McpRequest("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}"))
                    using (await client.SendAsync(request, ct)) { }
                }
            }
            finally
            {
                _Gate.Release();
            }
            return CachedMcp;
        }

        private static HttpRequestMessage McpRequest(string json)
        {
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "/mcp");
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
            if (!String.IsNullOrEmpty(CachedMcpSession))
            {
                request.Headers.TryAddWithoutValidation("MCP-Session-Id", CachedMcpSession);
                request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", "2025-11-25");
            }
            return request;
        }
    }
}
