namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server.Settings;
    using StackExchange.Redis;
    using Touchstone.Core;

    /// <summary>
    /// W21.2: the integration harness (<see cref="WardenHarness"/>) itself. One Warden with every data-plane surface in
    /// front of two in-process PepperX nodes, on the selected database provider; every real client (HttpClient,
    /// AWSSDK.S3, <c>ClientWebSocket</c>, MCP over HTTP and TCP, StackExchange.Redis) reaches the node through it, a
    /// second replica on the same database accepts the first one's tokens, and a failover to the standby node keeps
    /// identities.
    /// </summary>
    public static class WardenHarnessSuite
    {
        private const string _SuiteId = "WardenHarness";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden integration harness: every protocol through Warden with real clients",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "Clients", "HttpClient, AWSSDK.S3, ClientWebSocket, MCP over HTTP and TCP, and StackExchange.Redis through one Warden", ct => ClientsAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Replica", "A second Warden replica on the same database accepts the first one's tokens", ct => ReplicaAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Failover", "Warden moves to the standby node and keeps its identities", ct => FailoverAsync(ct))
                });
        }

        private static async Task ClientsAsync(CancellationToken ct)
        {
            await using (WardenHarness h = await WardenHarness.StartAsync(null, ct).ConfigureAwait(false))
            {
                Check.Equal(2, h.Nodes.Count, "two nodes");
                Tenant tenant = await h.TenantAsync("harness", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@harness.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                Dictionary<string, string> headers = WardenHarness.Headers(admin);

                // HttpClient over REST.
                WardenRestReply reply = await h.RestAsync(HttpMethod.Put, "/v1.0/containers", headers, "{\"Name\":\"shared\"}", ct).ConfigureAwait(false);
                Check.Equal(201, reply.Status, "REST creates a container: " + reply);
                reply = await h.HttpAsync(HttpMethod.Put, h.RestUrl + "/v1.0/containers/shared/object?key=rest.txt", headers, new StringContent("from rest", Encoding.UTF8, "text/plain"), ct).ConfigureAwait(false);
                Check.True(reply.Status == 200 || reply.Status == 201, "REST writes: " + reply);
                FrontendContainer shared = (await h.Server.Namespace!.ResolveAsync(tenant.Id, "shared", ct).ConfigureAwait(false))!;
                using (HttpResponseMessage backend = await h.Http.GetAsync(h.Node.BaseUrl.TrimEnd('/') + "/v1.0/containers/" + shared.BackendName + "/object?key=rest.txt", ct).ConfigureAwait(false))
                {
                    Check.Equal("from rest", await backend.Content.ReadAsStringAsync(ct).ConfigureAwait(false), "the object is on the active node under the backend name");
                }

                // AWSSDK.S3.
                using (AmazonS3Client s3 = h.S3Client(admin))
                {
                    ListBucketsResponse buckets = await s3.ListBucketsAsync(ct).ConfigureAwait(false);
                    bool found = false;
                    foreach (S3Bucket bucket in buckets.Buckets ?? new List<S3Bucket>()) found = found || bucket.BucketName == "shared";
                    Check.True(found, "S3 lists the container as a bucket");
                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = "shared", Key = "s3.txt", ContentBody = "from s3" }, ct).ConfigureAwait(false);
                    using (GetObjectResponse get = await s3.GetObjectAsync("shared", "rest.txt", ct).ConfigureAwait(false))
                    using (StreamReader body = new StreamReader(get.ResponseStream))
                    {
                        Check.Equal("from rest", await body.ReadToEndAsync(ct).ConfigureAwait(false), "S3 reads the REST object");
                    }
                }

                // ClientWebSocket.
                await using (WardenWsClient ws = await h.WebsocketAsync(headers, ct).ConfigureAwait(false))
                {
                    string frame = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ObjectRead\",\"Container\":\"shared\",\"Key\":\"s3.txt\"}", ct).ConfigureAwait(false);
                    Check.True(frame.Contains("\"StatusCode\":200", StringComparison.Ordinal), "WebSocket reads the S3 object: " + frame);
                    Check.True(frame.Contains(Convert.ToBase64String(Encoding.UTF8.GetBytes("from s3")), StringComparison.Ordinal) || frame.Contains("from s3", StringComparison.Ordinal), "WebSocket sees the S3 bytes: " + frame);
                }

                // MCP over HTTP.
                WardenMcpHttpClient mcp = h.Mcp(headers);
                reply = await mcp.InitializeAsync(ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "MCP initialize: " + reply);
                Check.NotNull(mcp.Session, "MCP session issued");
                reply = await mcp.CallAsync("pepperx_object_read", "{\"container\":\"shared\",\"key\":\"rest.txt\"}", ct).ConfigureAwait(false);
                Check.False(WardenMcpHttpClient.Failed(reply), "MCP over HTTP reads: " + reply);
                Check.True(reply.Body.Contains(Convert.ToBase64String(Encoding.UTF8.GetBytes("from rest")), StringComparison.Ordinal) || reply.Body.Contains("from rest", StringComparison.Ordinal), "MCP sees the bytes: " + reply);

                // MCP over TCP.
                using (McpTcpTestClient tcp = await h.McpTcpAsync(false, ct).ConfigureAwait(false))
                {
                    string auth = await tcp.CallAsync(WardenMcpHttpClient.Request(1, "warden/authenticate", "{\"accessKey\":\"" + admin.Credential.AccessKey + "\",\"secretKey\":\"" + admin.SecretKey + "\"}"), "1", ct).ConfigureAwait(false);
                    Check.True(auth.Contains("\"authenticated\":true", StringComparison.Ordinal), "MCP over TCP authenticates: " + auth);
                    string init = await tcp.CallAsync(WardenMcpHttpClient.Request(2, "initialize", "{\"protocolVersion\":\"" + WardenMcpHttpClient.ProtocolVersion + "\",\"capabilities\":{},\"clientInfo\":{\"name\":\"harness\",\"version\":\"1.0.0\"}}"), "2", ct).ConfigureAwait(false);
                    Check.True(init.Contains("\"result\"", StringComparison.Ordinal), "MCP over TCP initializes: " + init);
                    string list = await tcp.CallAsync(WardenMcpHttpClient.Request(3, "tools/call", "{\"name\":\"pepperx_container_list\",\"arguments\":{}}"), "3", ct).ConfigureAwait(false);
                    Check.True(list.Contains("shared", StringComparison.Ordinal) && !list.Contains("wx-", StringComparison.Ordinal), "MCP over TCP lists frontend names: " + list);
                }

                // StackExchange.Redis with an access key and secret (AUTH user password).
                using (ConnectionMultiplexer redis = await h.RedisAsync(admin.Credential.AccessKey, admin.SecretKey).ConfigureAwait(false))
                {
                    IDatabase db = redis.GetDatabase(0);
                    Check.True(await db.StringSetAsync("resp-key", "from resp").ConfigureAwait(false), "RESP SET");
                    Check.Equal("from resp", (string?)await db.StringGetAsync("resp-key").ConfigureAwait(false), "RESP GET");
                }

                Check.NotNull(await h.Server.Namespace!.ResolveAsync(tenant.Id, "resp0", ct).ConfigureAwait(false), "SELECT 0 created the tenant's resp0 container through the namespace");
                using (HttpResponseMessage standby = await h.Http.GetAsync(h.Nodes[1].BaseUrl.TrimEnd('/') + "/v1.0/containers/" + shared.BackendName, ct).ConfigureAwait(false))
                {
                    Check.Equal(404, (int)standby.StatusCode, "the standby node holds nothing while Warden fronts the active one");
                }
            }
        }

        private static async Task ReplicaAsync(CancellationToken ct)
        {
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.S3 = false;
            options.McpTcp = false;
            options.Resp = false;
            options.Websockets = false;
            options.McpHttp = false;
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                Tenant tenant = await h.TenantAsync("replica", ct).ConfigureAwait(false);
                CredentialSecret editor = await h.CredentialAsync(tenant.Id, "admin@replica.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                string session = await h.TokenAsync(editor, ct).ConfigureAwait(false);
                WardenRestReply reply = await h.RestAsync(HttpMethod.Post, "/v1.0/containers/notes/command?key=k", WardenHarness.Bearer(session, null), "{\"Command\":\"SET\",\"Arguments\":[\"v\"]}", ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "the first replica writes: " + reply);

                WardenSettings second = await h.StartReplicaAsync(ct).ConfigureAwait(false);
                Check.False(second.DataPlane.Rest.Port == h.Settings.DataPlane.Rest.Port, "the replica has its own port");
                reply = await h.HttpAsync(HttpMethod.Post, "http://127.0.0.1:" + second.DataPlane.Rest.Port + "/v1.0/containers/notes/command?key=k", WardenHarness.Bearer(session, null), new StringContent("{\"Command\":\"GET\"}", Encoding.UTF8, "application/json"), ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "the second replica honors the first one's token: " + reply);
                Check.True(reply.Body.Contains("\"v\"", StringComparison.Ordinal), "and reads the same container: " + reply);
            }
        }

        private static async Task FailoverAsync(CancellationToken ct)
        {
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.McpTcp = false;
            options.McpHttp = false;
            options.Websockets = false;
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                Tenant tenant = await h.TenantAsync("failover", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@failover.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                Dictionary<string, string> headers = WardenHarness.Headers(admin);
                WardenRestReply reply = await h.RestAsync(HttpMethod.Put, "/v1.0/containers", headers, "{\"Name\":\"before\"}", ct).ConfigureAwait(false);
                Check.Equal(201, reply.Status, "create on node 0: " + reply);
                Check.Equal(0, h.ActiveNode, "node 0 active");

                await h.FailOverAsync(1, ct).ConfigureAwait(false);
                Check.Equal(1, h.ActiveNode, "node 1 active");
                reply = await h.RestAsync(HttpMethod.Get, "/v1.0/containers?ordering=KeyAscending", headers, null, ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "the credential still authenticates after failover: " + reply);
                Check.True(reply.Body.Contains("\"Name\":\"before\"", StringComparison.Ordinal), "the namespace survives in Warden's database: " + reply);
                reply = await h.RestAsync(HttpMethod.Put, "/v1.0/containers", headers, "{\"Name\":\"after\"}", ct).ConfigureAwait(false);
                Check.Equal(201, reply.Status, "create on node 1: " + reply);
                FrontendContainer after = (await h.Server.Namespace!.ResolveAsync(tenant.Id, "after", ct).ConfigureAwait(false))!;
                using (HttpResponseMessage backend = await h.Http.GetAsync(h.Nodes[1].BaseUrl.TrimEnd('/') + "/v1.0/containers/" + after.BackendName, ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)backend.StatusCode, "the new container is on node 1");
                }

                using (AmazonS3Client s3 = h.S3Client(admin))
                {
                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = "after", Key = "k", ContentBody = "v" }, ct).ConfigureAwait(false);
                }

                using (ConnectionMultiplexer redis = await h.RedisAsync(admin.Credential.AccessKey, admin.SecretKey).ConfigureAwait(false))
                {
                    Check.True(await redis.GetDatabase(0).StringSetAsync("k", "v").ConfigureAwait(false), "RESP reaches node 1");
                }
            }
        }
    }
}
