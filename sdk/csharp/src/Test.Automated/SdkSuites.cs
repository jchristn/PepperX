namespace PepperX.Sdk.Test.Automated
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk;
    using PepperX.Sdk.Models;
    using Touchstone.Core;

    /// <summary>
    /// Test suites exercising the PepperX C# SDK against a live node. The node URL comes from
    /// <c>PEPPERX_URL</c> (REST) and <c>PEPPERX_WS_URL</c> (WebSockets); suites skip when the node is
    /// unreachable, or when it requires authentication (PepperX.Warden) and none is configured. Set
    /// <c>PEPPERX_TOKEN</c>, <c>PEPPERX_EMAIL</c> and <c>PEPPERX_PASSWORD</c>, or <c>PEPPERX_ACCESS_KEY</c> and
    /// <c>PEPPERX_SECRET_KEY</c>, each with <c>PEPPERX_TENANT</c>, to run them authenticated (see <see cref="LiveAuth"/>).
    /// </summary>
    public static class SdkSuites
    {
        #region Public-Members

        /// <summary>
        /// All registered suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> All
        {
            get
            {
                return new List<TestSuiteDescriptor> { DataTypeSuites.UnitSuite(), KeySuites.UnitSuite(), AuthSuites.UnitSuite(), ErrorSuites.UnitSuite(), RestSuite(), WebsocketSuite(), DataTypeSuites.RestDataTypeSuite(), DataTypeSuites.WebsocketDataTypeSuite(), ScriptSuites.UnitSuite(), ScriptSuites.LiveSuite(), KeySuites.LiveSuite(), AnalyticsSuites.UnitSuite(), AnalyticsSuites.LiveSuite(), VersioningSuites.UnitSuite(), VersioningSuites.LiveSuite(), StorageSuites.UnitSuite(), StorageSuites.LiveSuite(), KeyRenameSuites.UnitSuite(), KeyRenameSuites.LiveSuite(), NfsExportSuites.UnitSuite(), NfsSettingsSuites.UnitSuite(), SmbSuites.UnitSuite(), FileHoldSuites.UnitSuite(), NfsExportSuites.LiveSuite(), SmbSuites.LiveSuite(), FileHoldSuites.LiveSuite(), FileSuites.UnitSuite(), FileSuites.LiveSuite(), SnapshotSuites.UnitSuite(), SnapshotSuites.LiveSuite(), ClusterSettingsSuites.UnitSuite(), ClusterSettingsSuites.LiveSuite(), ObjectAttributeSuites.UnitSuite(), ObjectAttributeSuites.LiveSuite(), S3Suites.LiveSuite(), WardenSuites.Suite(), WardenFileProtocolSuites.UnitSuite() };
            }
        }

        /// <summary>
        /// REST base URL under test.
        /// </summary>
        public static string RestUrl
        {
            get
            {
                return Environment.GetEnvironmentVariable("PEPPERX_URL") ?? "http://127.0.0.1:8000";
            }
        }

        /// <summary>
        /// WebSocket URL under test.
        /// </summary>
        public static string WebsocketUrl
        {
            get
            {
                return Environment.GetEnvironmentVariable("PEPPERX_WS_URL") ?? "ws://127.0.0.1:8002/";
            }
        }

        /// <summary>
        /// Authentication for the live suites, from the environment, or null when none is set (a bare node).
        /// <c>PEPPERX_TOKEN</c> sends a fixed bearer token; <c>PEPPERX_EMAIL</c> and <c>PEPPERX_PASSWORD</c> sign in
        /// for a session; <c>PEPPERX_ACCESS_KEY</c> and <c>PEPPERX_SECRET_KEY</c> send a credential's keys.
        /// <c>PEPPERX_TENANT</c> is the tenant GUID sent with each. Each call returns a new options instance.
        /// </summary>
        public static PepperXAuthOptions? LiveAuth
        {
            get
            {
                string? tenant = Env("PEPPERX_TENANT");
                string? token = Env("PEPPERX_TOKEN");
                string? email = Env("PEPPERX_EMAIL");
                string? password = Env("PEPPERX_PASSWORD");
                string? accessKey = Env("PEPPERX_ACCESS_KEY");
                string? secretKey = Env("PEPPERX_SECRET_KEY");

                PepperXAuthOptions? auth = null;
                if (token != null) auth = PepperXAuthOptions.FromToken(token, tenant);
                else if (email != null && password != null) auth = PepperXAuthOptions.FromLogin(email, password, tenant);
                else if (accessKey != null && secretKey != null) auth = PepperXAuthOptions.FromAccessKey(accessKey, secretKey, tenant);
                if (auth != null) auth.TokenBaseUrl = RestUrl;
                return auth;
            }
        }

        #endregion

        #region Private-Members

        private static bool? _Available;
        private static string _SkipReason = "";
        private static bool _NodeAdminProbed;
        private static string? _NodeAdminSkipReason;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the REST client suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor RestSuite()
        {
            return new TestSuiteDescriptor("SdkRest", "SDK: REST client", new List<TestCaseDescriptor>
            {
                Case("SdkRest", "Health", "Health check succeeds", async ct =>
                {
                    using (PepperXRestClient client = Rest())
                    {
                        Assert(await client.HealthAsync(ct), "health check");
                    }
                }),

                Case("SdkRest", "ContainerLifecycle", "Container create, read, enumerate, tags, delete", async ct =>
                {
                    using (PepperXRestClient client = Rest())
                    {
                        string name = NewContainerName();
                        ContainerResponse created = await client.CreateContainerAsync(name, new Dictionary<string, string> { { "team", "sdk" } }, ct);
                        AssertEqual(name, created.Name, "created name");

                        ContainerResponse? read = await client.ReadContainerAsync(name, ct);
                        Assert(read != null, "container read");
                        AssertEqual("sdk", read!.Tags["team"], "tag round-trips");
                        Assert(await client.ContainerExistsAsync(name, ct), "container exists");

                        ContainerResponse updated = await client.UpdateContainerTagsAsync(name, new Dictionary<string, string> { { "tier", "gold" } }, ct);
                        AssertEqual("gold", updated.Tags["tier"], "tags replaced");

                        EnumerationResult<ContainerResponse> page = await client.EnumerateContainersAsync(new EnumerationQuery { MaxResults = 1000 }, ct);
                        Assert(page.TotalRecords >= 1, "containers enumerated");

                        await client.DeleteContainerAsync(name, false, ct);
                        Assert(!await client.ContainerExistsAsync(name, ct), "container deleted");
                    }
                }),

                Case("SdkRest", "ObjectLifecycle", "Object write, read, metadata, delete", async ct =>
                {
                    using (PepperXRestClient client = Rest())
                    {
                        string container = NewContainerName();
                        await client.CreateContainerAsync(container, null, ct);
                        try
                        {
                            byte[] payload = Encoding.UTF8.GetBytes("sdk-payload");
                            WriteObjectRequest metadata = new WriteObjectRequest
                            {
                                ContentType = "text/plain",
                                Labels = new List<string> { "sdk", "test" },
                                Tags = new Dictionary<string, string> { { "lang", "csharp" } },
                                Object = new Dictionary<string, object> { { "nested", true } }
                            };

                            ObjectWriteResponse write = await client.WriteObjectAsync(container, "a/b/c.txt", payload, metadata, ct);
                            Assert(!String.IsNullOrEmpty(write.ExtentId), "extent id returned");
                            AssertEqual(payload.Length, (int)write.SizeBytes, "size reported");

                            ObjectReadResult? read = await client.ReadObjectAsync(container, "a/b/c.txt", ct);
                            Assert(read != null, "object read");
                            AssertEqual("sdk-payload", Encoding.UTF8.GetString(read!.Data), "payload round-trips");
                            // S12.5: REST reads send the ETag (the content MD5, quoted) and Last-Modified.
                            AssertEqual("\"" + Convert.ToHexString(System.Security.Cryptography.MD5.HashData(payload)).ToLowerInvariant() + "\"", read.ETag, "ETag is the quoted MD5");
                            Assert(read.LastModifiedUtc.HasValue && Math.Abs((read.LastModifiedUtc.Value - DateTime.UtcNow).TotalMinutes) < 5, "Last-Modified is the write time");

                            ObjectMetadata? meta = await client.ReadObjectMetadataAsync(container, "a/b/c.txt", ct);
                            Assert(meta != null, "metadata read");
                            AssertEqual(2, meta!.Labels.Count, "labels round-trip");
                            AssertEqual("csharp", meta.Tags["lang"], "tags round-trip");
                            Assert(meta.Object != null, "metadata object round-trips");

                            Assert(await client.ObjectExistsAsync(container, "a/b/c.txt", ct), "object exists");
                            Assert(await client.DeleteObjectAsync(container, "a/b/c.txt", ct), "object deleted");
                            Assert(!await client.ObjectExistsAsync(container, "a/b/c.txt", ct), "object gone");
                        }
                        finally
                        {
                            await client.DeleteContainerAsync(container, true, ct);
                        }
                    }
                }),

                Case("SdkRest", "Streaming", "Objects stream without buffering", async ct =>
                {
                    using (PepperXRestClient client = Rest())
                    {
                        string container = NewContainerName();
                        await client.CreateContainerAsync(container, null, ct);
                        try
                        {
                            byte[] payload = new byte[256 * 1024];
                            for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(i % 251);

                            using (MemoryStream source = new MemoryStream(payload, false))
                            {
                                await client.WriteObjectAsync(container, "large.bin", source, new WriteObjectRequest { ContentType = "application/octet-stream" }, ct);
                            }

                            using (Stream? stream = await client.OpenObjectAsync(container, "large.bin", ct))
                            {
                                Assert(stream != null, "stream opened");
                                using (MemoryStream target = new MemoryStream())
                                {
                                    await stream!.CopyToAsync(target, ct);
                                    byte[] roundTripped = target.ToArray();
                                    AssertEqual(payload.Length, roundTripped.Length, "streamed length");
                                    for (int i = 0; i < payload.Length; i += 4096)
                                    {
                                        if (payload[i] != roundTripped[i]) throw new Exception("streamed payload mismatch at " + i);
                                    }
                                }
                            }
                        }
                        finally
                        {
                            await client.DeleteContainerAsync(container, true, ct);
                        }
                    }
                }),

                Case("SdkRest", "Search", "Label and tag search returns typed results", async ct =>
                {
                    using (PepperXRestClient client = Rest())
                    {
                        string container = NewContainerName();
                        await client.CreateContainerAsync(container, null, ct);
                        try
                        {
                            await client.WriteObjectAsync(container, "match", Encoding.UTF8.GetBytes("a"),
                                new WriteObjectRequest { Labels = new List<string> { "findme" }, Tags = new Dictionary<string, string> { { "tier", "gold" } } }, ct);
                            await client.WriteObjectAsync(container, "other", Encoding.UTF8.GetBytes("b"),
                                new WriteObjectRequest { Labels = new List<string> { "ignore" } }, ct);

                            EnumerationResult<ObjectMetadata> found = await client.EnumerateObjectsAsync(container,
                                new EnumerationQuery { Labels = new List<string> { "findme" }, Tags = new Dictionary<string, string> { { "tier", "gold" } } }, ct);

                            AssertEqual(1L, found.TotalRecords, "one match");
                            AssertEqual("match", found.Objects[0].Key, "correct object");
                        }
                        finally
                        {
                            await client.DeleteContainerAsync(container, true, ct);
                        }
                    }
                }),

                Case("SdkRest", "TypedErrors", "Server errors surface as typed exceptions", async ct =>
                {
                    using (PepperXRestClient client = Rest())
                    {
                        string container = NewContainerName();
                        await client.CreateContainerAsync(container, null, ct);
                        try
                        {
                            try
                            {
                                await client.CreateContainerAsync(container, null, ct);
                                throw new Exception("expected a conflict for a duplicate container");
                            }
                            catch (PepperXException ex)
                            {
                                AssertEqual(ApiErrorEnum.Conflict, ex.ErrorType, "conflict classification");
                                AssertEqual(409, ex.StatusCode, "conflict status");
                            }

                            Assert(await client.ReadContainerAsync("no-such-container-xyz", ct) == null, "missing container reads null");
                            Assert(await client.ReadObjectAsync(container, "missing", ct) == null, "missing object reads null");
                        }
                        finally
                        {
                            await client.DeleteContainerAsync(container, true, ct);
                        }
                    }
                }),

                Case("SdkRest", "WriteWithExpiry", "Writes carry a TTL, an absolute expiry, or no expiry", async ct =>
                {
                    using (PepperXRestClient client = Rest())
                    {
                        string container = NewContainerName();
                        await client.CreateContainerAsync(container, null, ct);
                        try
                        {
                            DateTime before = DateTime.UtcNow;
                            ObjectWriteResponse ttlWrite = await client.WriteObjectAsync(container, "ttl", Encoding.UTF8.GetBytes("t"),
                                new WriteObjectRequest { TtlSeconds = 600 }, ct);
                            AssertNear(before.AddSeconds(600), ttlWrite.ExpiresUtc, "write response expiry from TTL");

                            ObjectReadResult? read = await client.ReadObjectAsync(container, "ttl", ct);
                            Assert(read != null, "object with TTL is readable");
                            AssertNear(ttlWrite.ExpiresUtc!.Value, read!.ExpiresUtc, "read header expiry");

                            ObjectMetadata? meta = await client.ReadObjectMetadataAsync(container, "ttl", ct);
                            AssertNear(ttlWrite.ExpiresUtc.Value, meta!.ExpiresUtc, "metadata expiry");

                            DateTime absolute = DateTime.UtcNow.AddHours(2);
                            ObjectWriteResponse absWrite = await client.WriteObjectAsync(container, "abs", Encoding.UTF8.GetBytes("a"),
                                new WriteObjectRequest { ExpiresUtc = absolute }, ct);
                            AssertNear(absolute, absWrite.ExpiresUtc, "absolute expiry honored");

                            ObjectWriteResponse plain = await client.WriteObjectAsync(container, "plain", Encoding.UTF8.GetBytes("p"), null, ct);
                            Assert(plain.ExpiresUtc == null, "plain write never expires");

                            EnumerationResult<ObjectMetadata> listed = await client.EnumerateObjectsAsync(container, new EnumerationQuery { MaxResults = 100 }, ct);
                            AssertEqual(3L, listed.TotalRecords, "three objects listed");
                            foreach (ObjectMetadata item in listed.Objects)
                            {
                                if (item.Key == "ttl") AssertNear(ttlWrite.ExpiresUtc.Value, item.ExpiresUtc, "enumerated TTL expiry");
                                else if (item.Key == "abs") AssertNear(absolute, item.ExpiresUtc, "enumerated absolute expiry");
                                else Assert(item.ExpiresUtc == null, "enumerated plain object has no expiry");
                            }

                            EnumerationResult<ObjectMetadata> searched = await client.SearchAsync(
                                new EnumerationQuery { Containers = new List<string> { container }, MaxResults = 100 }, ct);
                            int withExpiry = 0;
                            foreach (ObjectMetadata item in searched.Objects) if (item.ExpiresUtc != null) withExpiry++;
                            AssertEqual(2, withExpiry, "search results carry expiry");
                            ObjectReadResult? plainRead = await client.ReadObjectAsync(container, "plain", ct);
                            Assert(plainRead!.ExpiresUtc == null, "plain read has no expiry header");

                            try
                            {
                                await client.WriteObjectAsync(container, "both", Encoding.UTF8.GetBytes("b"),
                                    new WriteObjectRequest { TtlSeconds = 60, NoExpiry = true }, ct);
                                throw new Exception("expected a bad request for conflicting expiry options");
                            }
                            catch (PepperXException ex)
                            {
                                AssertEqual(ApiErrorEnum.BadRequest, ex.ErrorType, "conflicting options classification");
                                AssertEqual(400, ex.StatusCode, "conflicting options status");
                            }

                            try
                            {
                                await client.WriteObjectAsync(container, "past", Encoding.UTF8.GetBytes("x"),
                                    new WriteObjectRequest { ExpiresUtc = DateTime.UtcNow.AddMinutes(-5) }, ct);
                                throw new Exception("expected a bad request for an expiry in the past");
                            }
                            catch (PepperXException ex)
                            {
                                AssertEqual(400, ex.StatusCode, "past expiry status");
                            }
                        }
                        finally
                        {
                            await client.DeleteContainerAsync(container, true, ct);
                        }
                    }
                }),

                Case("SdkRest", "UpdateExpiry", "Expiry can be set, conditionally skipped, cleared, and forced", async ct =>
                {
                    using (PepperXRestClient client = Rest())
                    {
                        string container = NewContainerName();
                        await client.CreateContainerAsync(container, null, ct);
                        try
                        {
                            await client.WriteObjectAsync(container, "k", Encoding.UTF8.GetBytes("v"), null, ct);

                            DateTime before = DateTime.UtcNow;
                            ObjectExpiryResponse set = await client.UpdateExpiryAsync(container, "k", new UpdateExpiryRequest { TtlSeconds = 600 }, ct);
                            Assert(set.Applied, "set applied");
                            Assert(set.PreviousExpiresUtc == null, "no previous expiry");
                            AssertNear(before.AddSeconds(600), set.ExpiresUtc, "expiry set from TTL");
                            AssertEqual("k", set.Key, "key echoed");
                            AssertEqual(container, set.ContainerName, "container echoed");

                            ObjectMetadata? meta = await client.ReadObjectMetadataAsync(container, "k", ct);
                            AssertNear(set.ExpiresUtc!.Value, meta!.ExpiresUtc, "metadata reflects new expiry");

                            ObjectExpiryResponse nx = await client.UpdateExpiryAsync(container, "k",
                                new UpdateExpiryRequest { TtlSeconds = 60, Condition = ExpiryConditionEnum.IfNoExpiry }, ct);
                            Assert(!nx.Applied, "IfNoExpiry not applied when an expiry exists");
                            AssertNear(set.ExpiresUtc.Value, nx.ExpiresUtc, "expiry unchanged after IfNoExpiry");

                            ObjectExpiryResponse gt = await client.UpdateExpiryAsync(container, "k",
                                new UpdateExpiryRequest { TtlSeconds = 60, Condition = ExpiryConditionEnum.IfGreater }, ct);
                            Assert(!gt.Applied, "IfGreater not applied for an earlier expiry");

                            DateTime later = DateTime.UtcNow.AddHours(3);
                            ObjectExpiryResponse abs = await client.UpdateExpiryAsync(container, "k",
                                new UpdateExpiryRequest { ExpiresUtc = later, Condition = ExpiryConditionEnum.IfGreater }, ct);
                            Assert(abs.Applied, "IfGreater applied for a later absolute expiry");
                            AssertNear(later, abs.ExpiresUtc, "absolute expiry set");

                            ObjectExpiryResponse cleared = await client.UpdateExpiryAsync(container, "k", new UpdateExpiryRequest(), ct);
                            Assert(cleared.Applied, "clear applied");
                            Assert(cleared.ExpiresUtc == null, "expiry cleared");
                            Assert(cleared.PreviousExpiresUtc != null, "previous expiry reported");
                            meta = await client.ReadObjectMetadataAsync(container, "k", ct);
                            Assert(meta!.ExpiresUtc == null, "metadata shows no expiry");

                            ObjectExpiryResponse xx = await client.UpdateExpiryAsync(container, "k",
                                new UpdateExpiryRequest { TtlSeconds = 60, Condition = ExpiryConditionEnum.IfHasExpiry }, ct);
                            Assert(!xx.Applied, "IfHasExpiry not applied without an expiry");

                            ObjectExpiryResponse now = await client.UpdateExpiryAsync(container, "k", new UpdateExpiryRequest { TtlSeconds = 0 }, ct);
                            Assert(now.Applied, "expire-now applied");
                            Assert(await client.ReadObjectAsync(container, "k", ct) == null, "expired object reads null");
                            Assert(await client.ReadObjectMetadataAsync(container, "k", ct) == null, "expired object metadata reads null");
                            Assert(!await client.ObjectExistsAsync(container, "k", ct), "expired object does not exist");

                            try
                            {
                                await client.UpdateExpiryAsync(container, "k", new UpdateExpiryRequest(), ct);
                                throw new Exception("expected not found when reviving an expired object");
                            }
                            catch (PepperXException ex)
                            {
                                AssertEqual(ApiErrorEnum.NotFound, ex.ErrorType, "expired object classification");
                                AssertEqual(404, ex.StatusCode, "expired object status");
                            }

                            await client.DeleteContainerAsync(container, false, ct);
                            Assert(!await client.ContainerExistsAsync(container, ct), "container holding only expired objects deletes without force");
                        }
                        finally
                        {
                            if (await client.ContainerExistsAsync(container, ct)) await client.DeleteContainerAsync(container, true, ct);
                        }
                    }
                }),

                Case("SdkRest", "ContainerDefaultTtl", "Container default TTL applies to writes and can be changed", async ct =>
                {
                    using (PepperXRestClient client = Rest())
                    {
                        string container = NewContainerName();
                        ContainerResponse created = await client.CreateContainerAsync(container, null, 3600, ct);
                        try
                        {
                            AssertEqual((long?)3600, created.DefaultTtlSeconds, "default TTL on create");
                            ContainerResponse? read = await client.ReadContainerAsync(container, ct);
                            AssertEqual((long?)3600, read!.DefaultTtlSeconds, "default TTL on read");

                            DateTime before = DateTime.UtcNow;
                            ObjectWriteResponse inherited = await client.WriteObjectAsync(container, "a", Encoding.UTF8.GetBytes("a"), null, ct);
                            AssertNear(before.AddSeconds(3600), inherited.ExpiresUtc, "write inherits container default");

                            ObjectWriteResponse pinned = await client.WriteObjectAsync(container, "b", Encoding.UTF8.GetBytes("b"),
                                new WriteObjectRequest { NoExpiry = true }, ct);
                            Assert(pinned.ExpiresUtc == null, "NoExpiry overrides container default");

                            ObjectWriteResponse explicitTtl = await client.WriteObjectAsync(container, "c", Encoding.UTF8.GetBytes("c"),
                                new WriteObjectRequest { TtlSeconds = 60 }, ct);
                            AssertNear(DateTime.UtcNow.AddSeconds(60), explicitTtl.ExpiresUtc, "explicit TTL overrides container default");

                            ContainerResponse changed = await client.SetContainerDefaultTtlAsync(container, 120, ct);
                            AssertEqual((long?)120, changed.DefaultTtlSeconds, "default TTL changed");

                            ContainerResponse cleared = await client.SetContainerDefaultTtlAsync(container, null, ct);
                            Assert(cleared.DefaultTtlSeconds == null, "default TTL cleared");

                            ObjectWriteResponse plain = await client.WriteObjectAsync(container, "d", Encoding.UTF8.GetBytes("d"), null, ct);
                            Assert(plain.ExpiresUtc == null, "no default TTL after clearing");

                            using (PepperXRestClient other = Rest())
                            {
                                ContainerResponse plainContainer = await other.CreateContainerAsync(container + "x", null, ct);
                                try
                                {
                                    Assert(plainContainer.DefaultTtlSeconds == null, "containers have no default TTL unless set");
                                }
                                finally
                                {
                                    await other.DeleteContainerAsync(container + "x", true, ct);
                                }
                            }
                        }
                        finally
                        {
                            await client.DeleteContainerAsync(container, true, ct);
                        }
                    }
                }),

                AdminCase("SdkRest", "Statistics", "Statistics and nodes return typed objects", async ct =>
                {
                    using (PepperXRestClient client = Rest())
                    {
                        StatisticsResponse stats = await client.StatisticsAsync(ct);
                        Assert(stats.ContainerCount >= 0, "container count present");
                        List<NodeResponse> nodes = await client.NodesAsync(ct);
                        Assert(nodes.Count >= 1, "at least one node");
                    }
                })
            });
        }

        /// <summary>
        /// Build the WebSocket client suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor WebsocketSuite()
        {
            return new TestSuiteDescriptor("SdkWebsocket", "SDK: WebSocket client", new List<TestCaseDescriptor>
            {
                Case("SdkWebsocket", "Health", "Health check succeeds over WebSockets", async ct =>
                {
                    await using (PepperXWebsocketClient client = Websocket())
                    {
                        await client.ConnectAsync(ct);
                        Assert(await client.HealthAsync(ct), "health check");
                    }
                }),

                Case("SdkWebsocket", "ObjectLifecycle", "Container and object operations over WebSockets", async ct =>
                {
                    await using (PepperXWebsocketClient client = Websocket())
                    {
                        await client.ConnectAsync(ct);
                        string container = NewContainerName();
                        await client.CreateContainerAsync(container, null, ct);

                        try
                        {
                            byte[] payload = Encoding.UTF8.GetBytes("ws-sdk-payload");
                            ObjectWriteResponse write = await client.WriteObjectAsync(container, "k", payload,
                                new WriteObjectRequest { ContentType = "text/plain", Labels = new List<string> { "ws" } }, ct);
                            Assert(!String.IsNullOrEmpty(write.ExtentId), "extent id returned");

                            byte[]? read = await client.ReadObjectAsync(container, "k", ct);
                            Assert(read != null, "object read");
                            AssertEqual("ws-sdk-payload", Encoding.UTF8.GetString(read!), "payload round-trips");

                            ObjectMetadata? meta = await client.ReadObjectMetadataAsync(container, "k", ct);
                            AssertEqual("ws", meta!.Labels[0], "label round-trips");

                            Assert(await client.DeleteObjectAsync(container, "k", ct), "object deleted");
                            Assert(await client.ReadObjectAsync(container, "k", ct) == null, "object gone");
                        }
                        finally
                        {
                            await client.DeleteContainerAsync(container, ct);
                        }
                    }
                }),

                Case("SdkWebsocket", "Expiry", "Expiry on write, read, and update over WebSockets", async ct =>
                {
                    await using (PepperXWebsocketClient client = Websocket())
                    {
                        await client.ConnectAsync(ct);
                        string container = NewContainerName();
                        ContainerResponse created = await client.CreateContainerAsync(container, null, 900, ct);
                        AssertEqual((long?)900, created.DefaultTtlSeconds, "default TTL on create");

                        try
                        {
                            DateTime before = DateTime.UtcNow;
                            ObjectWriteResponse write = await client.WriteObjectAsync(container, "k", Encoding.UTF8.GetBytes("ws"),
                                new WriteObjectRequest { TtlSeconds = 600 }, ct);
                            AssertNear(before.AddSeconds(600), write.ExpiresUtc, "write response expiry");

                            ObjectReadResult? read = await client.ReadObjectResultAsync(container, "k", ct);
                            Assert(read != null, "object read");
                            AssertEqual("ws", Encoding.UTF8.GetString(read!.Data), "payload round-trips");
                            AssertEqual(write.ExtentId, read.ExtentId, "extent id reported");
                            AssertNear(write.ExpiresUtc!.Value, read.ExpiresUtc, "read result expiry");

                            ObjectMetadata? meta = await client.ReadObjectMetadataAsync(container, "k", ct);
                            AssertNear(write.ExpiresUtc.Value, meta!.ExpiresUtc, "metadata expiry");

                            ObjectWriteResponse pinned = await client.WriteObjectAsync(container, "p", Encoding.UTF8.GetBytes("p"),
                                new WriteObjectRequest { NoExpiry = true }, ct);
                            Assert(pinned.ExpiresUtc == null, "NoExpiry overrides container default");

                            ObjectWriteResponse inherited = await client.WriteObjectAsync(container, "i", Encoding.UTF8.GetBytes("i"), null, ct);
                            AssertNear(DateTime.UtcNow.AddSeconds(900), inherited.ExpiresUtc, "write inherits container default");

                            ObjectExpiryResponse lt = await client.UpdateExpiryAsync(container, "k",
                                new UpdateExpiryRequest { TtlSeconds = 60, Condition = ExpiryConditionEnum.IfLess }, ct);
                            Assert(lt.Applied, "IfLess applied for an earlier expiry");

                            ObjectExpiryResponse cleared = await client.UpdateExpiryAsync(container, "k", new UpdateExpiryRequest(), ct);
                            Assert(cleared.Applied && cleared.ExpiresUtc == null, "expiry cleared");

                            await client.UpdateExpiryAsync(container, "k", new UpdateExpiryRequest { ExpiresUtc = DateTime.UtcNow.AddMinutes(-1) }, ct);
                            Assert(await client.ReadObjectResultAsync(container, "k", ct) == null, "expired object reads null");
                            Assert(await client.ReadObjectAsync(container, "k", ct) == null, "expired object payload reads null");

                            try
                            {
                                await client.UpdateExpiryAsync(container, "k", new UpdateExpiryRequest(), ct);
                                throw new Exception("expected not found for an expired object");
                            }
                            catch (PepperXException ex)
                            {
                                AssertEqual(404, ex.StatusCode, "expired object status");
                            }
                        }
                        finally
                        {
                            using (PepperXRestClient rest = Rest())
                            {
                                await rest.DeleteContainerAsync(container, true, ct);
                            }
                        }
                    }
                }),

                Case("SdkWebsocket", "Notifications", "Subscribe, receive events, unsubscribe, receive no more", async ct =>
                {
                    await using (PepperXWebsocketClient client = Websocket())
                    {
                        await client.ConnectAsync(ct);
                        string container = NewContainerName();
                        await client.CreateContainerAsync(container, null, ct);

                        List<ObjectEventNotification> received = new List<ObjectEventNotification>();
                        object receivedLock = new object();
                        client.NotificationReceived += (sender, args) => throw new InvalidOperationException("handler failure must not stop delivery");
                        client.NotificationReceived += (sender, args) =>
                        {
                            lock (receivedLock) received.Add(args);
                        };

                        try
                        {
                            string subscriptionId = await client.SubscribeAsync(new ObjectEventFilter
                            {
                                Containers = new List<string> { container },
                                KeyPrefix = "watched/"
                            }, ct);
                            Assert(subscriptionId.StartsWith("sub_", StringComparison.Ordinal), "subscription id returned");

                            await client.WriteObjectAsync(container, "ignored/k", Encoding.UTF8.GetBytes("x"), null, ct);
                            ObjectWriteResponse write = await client.WriteObjectAsync(container, "watched/k", Encoding.UTF8.GetBytes("x"),
                                new WriteObjectRequest { TtlSeconds = 600 }, ct);
                            await client.UpdateExpiryAsync(container, "watched/k", new UpdateExpiryRequest { TtlSeconds = 1200 }, ct);
                            Assert(await client.DeleteObjectAsync(container, "watched/k", ct), "watched object deleted");

                            await WaitUntilAsync(() => { lock (receivedLock) return received.Count >= 3; }, TimeSpan.FromSeconds(10), "three notifications", ct);

                            List<ObjectEventNotification> snapshot;
                            lock (receivedLock) snapshot = new List<ObjectEventNotification>(received);

                            AssertEqual(3, snapshot.Count, "only matching events delivered");
                            AssertEqual(ObjectEventTypeEnum.Written, snapshot[0].Event.EventType, "first event type");
                            AssertEqual(ObjectEventTypeEnum.ExpiryChanged, snapshot[1].Event.EventType, "second event type");
                            AssertEqual(ObjectEventTypeEnum.Deleted, snapshot[2].Event.EventType, "third event type");
                            foreach (ObjectEventNotification n in snapshot)
                            {
                                AssertEqual(subscriptionId, n.SubscriptionId, "subscription id on notification");
                                AssertEqual(container, n.Event.ContainerName, "container on event");
                                AssertEqual("watched/k", n.Event.Key, "key on event");
                                Assert(n.Event.EventId.StartsWith("evt_", StringComparison.Ordinal), "event id present");
                                Assert(!String.IsNullOrEmpty(n.Event.NodeId), "node id present");
                            }
                            AssertEqual(write.ExtentId, snapshot[0].Event.ExtentId, "written event extent id");
                            AssertNear(write.ExpiresUtc!.Value, snapshot[0].Event.ExpiresUtc, "written event expiry is UTC");
                            AssertNear(DateTime.UtcNow.AddSeconds(1200), snapshot[1].Event.ExpiresUtc, "expiry-changed event expiry is UTC");
                            Assert(snapshot[2].Event.ExpiresUtc == null, "deleted event carries no expiry");
                            foreach (ObjectEventNotification n in snapshot)
                            {
                                AssertNear(DateTime.UtcNow, n.Event.TimestampUtc, "event timestamp is UTC");
                            }

                            Assert(await client.HealthAsync(ct), "replies still routed while subscribed");

                            AssertEqual(0, await client.UnsubscribeAsync("sub_doesnotexist", ct), "unknown subscription ends nothing");
                            AssertEqual(1, await client.UnsubscribeAsync(subscriptionId, ct), "subscription ended");

                            await client.WriteObjectAsync(container, "watched/after", Encoding.UTF8.GetBytes("x"), null, ct);
                            await client.DeleteObjectAsync(container, "watched/after", ct);
                            await Task.Delay(TimeSpan.FromSeconds(1), ct);
                            lock (receivedLock) AssertEqual(3, received.Count, "no notifications after unsubscribe");

                            await client.SubscribeAsync(null, ct);
                            await client.SubscribeAsync(new ObjectEventFilter { EventTypes = new List<ObjectEventTypeEnum> { ObjectEventTypeEnum.Expired } }, ct);
                            AssertEqual(2, await client.UnsubscribeAsync(null, ct), "unsubscribe all ends every subscription");
                        }
                        finally
                        {
                            using (PepperXRestClient rest = Rest())
                            {
                                await rest.DeleteContainerAsync(container, true, ct);
                            }
                        }
                    }
                }),

                Case("SdkWebsocket", "Concurrency", "Concurrent operations correlate correctly", async ct =>
                {
                    await using (PepperXWebsocketClient client = Websocket())
                    {
                        await client.ConnectAsync(ct);

                        List<Task<bool>> tasks = new List<Task<bool>>();
                        for (int i = 0; i < 16; i++) tasks.Add(client.HealthAsync(ct));
                        bool[] results = await Task.WhenAll(tasks);

                        foreach (bool result in results) Assert(result, "each concurrent health call succeeded");
                    }
                })
            });
        }

        #endregion

        #region Private-Methods

        internal static TestCaseDescriptor Case(string suiteId, string caseId, string displayName, Func<CancellationToken, Task> body)
        {
            if (!IsAvailable())
            {
                return new TestCaseDescriptor(suiteId, caseId, displayName, _ => Task.CompletedTask,
                    skip: true, skipReason: SkipReason);
            }

            return new TestCaseDescriptor(suiteId, caseId, displayName, ct => body(ct));
        }

        /// <summary>
        /// A REST client for the node under test, with <see cref="LiveAuth"/> applied.
        /// </summary>
        /// <param name="timeout">Request timeout. Default 100 seconds.</param>
        /// <returns>Client.</returns>
        internal static PepperXRestClient Rest(TimeSpan? timeout = null)
        {
            return new PepperXRestClient(RestUrl, LiveAuth, timeout);
        }

        /// <summary>
        /// A WebSocket client for the node under test, with <see cref="LiveAuth"/> applied.
        /// </summary>
        /// <returns>Client.</returns>
        internal static PepperXWebsocketClient Websocket()
        {
            return new PepperXWebsocketClient(WebsocketUrl, LiveAuth);
        }

        /// <summary>
        /// Why the live suites skip, when <see cref="IsAvailable"/> is false.
        /// </summary>
        internal static string SkipReason
        {
            get
            {
                IsAvailable();
                return _SkipReason;
            }
        }

        /// <summary>
        /// True when the node answers and serves data-plane requests with the configured authentication (on a bare
        /// node, an unauthenticated container list). A 401 or 403 means the node requires authentication.
        /// </summary>
        /// <returns>True when the live suites can run.</returns>
        internal static bool IsAvailable()
        {
            if (_Available.HasValue) return _Available.Value;

            try
            {
                using (PepperXRestClient client = Rest(TimeSpan.FromSeconds(5)))
                {
                    if (!client.HealthAsync(CancellationToken.None).GetAwaiter().GetResult())
                    {
                        _SkipReason = "PepperX node unavailable at " + RestUrl;
                        _Available = false;
                        return false;
                    }

                    client.EnumerateContainersAsync(new EnumerationQuery { MaxResults = 1 }, CancellationToken.None).GetAwaiter().GetResult();
                    _Available = true;
                }
            }
            catch (PepperXException ex) when (ex.StatusCode == 401 || ex.StatusCode == 403)
            {
                _SkipReason = LiveAuth == null
                    ? "The server at " + RestUrl + " requires authentication (HTTP " + ex.StatusCode + "); set PEPPERX_URL to an unauthenticated node, or PEPPERX_TOKEN, or PEPPERX_EMAIL and PEPPERX_PASSWORD (with PEPPERX_TENANT), to run against it"
                    : "The server at " + RestUrl + " refused the configured PEPPERX_* credentials (HTTP " + ex.StatusCode + ")";
                _Available = false;
            }
            catch (Exception ex)
            {
                _SkipReason = "PepperX node unavailable at " + RestUrl + " (" + ex.GetType().Name + ": " + ex.Message + ")";
                _Available = false;
            }

            return _Available.Value;
        }

        /// <summary>
        /// A live case that also needs node administration (statistics, nodes, memory, settings, restart, or the node's
        /// own health fields): it skips with <see cref="NodeAdminSkipReason"/> when the server is not a bare node.
        /// </summary>
        internal static TestCaseDescriptor AdminCase(string suiteId, string caseId, string displayName, Func<CancellationToken, Task> body)
        {
            if (IsAvailable() && NodeAdminSkipReason != null)
            {
                return new TestCaseDescriptor(suiteId, caseId, displayName, _ => Task.CompletedTask,
                    skip: true, skipReason: NodeAdminSkipReason);
            }

            return Case(suiteId, caseId, displayName, body);
        }

        /// <summary>
        /// Null when the server is a bare node serving node administration to this client, otherwise why the
        /// node-admin cases skip. Detected from the server: health must report the node's <c>Status</c> and
        /// <c>GET /v1.0/admin/statistics</c> must answer. PepperX.Warden answers health itself and keeps those routes
        /// off its data plane (404 or 403).
        /// </summary>
        internal static string? NodeAdminSkipReason
        {
            get
            {
                if (_NodeAdminProbed) return _NodeAdminSkipReason;
                _NodeAdminProbed = true;
                if (!IsAvailable())
                {
                    _NodeAdminSkipReason = SkipReason;
                    return _NodeAdminSkipReason;
                }

                try
                {
                    using (PepperXRestClient client = Rest(TimeSpan.FromSeconds(5)))
                    {
                        HealthInfo health = client.HealthInfoAsync(CancellationToken.None).GetAwaiter().GetResult();
                        if (!String.Equals(health.Status, "Healthy", StringComparison.Ordinal))
                        {
                            _NodeAdminSkipReason = "The server at " + RestUrl + " is not a bare PepperX node (its health response has no node Status; PepperX.Warden answers health itself)";
                        }
                        else
                        {
                            client.StatisticsAsync(CancellationToken.None).GetAwaiter().GetResult();
                            _NodeAdminSkipReason = null;
                        }
                    }
                }
                catch (Exception ex)
                {
                    string detail = ex is PepperXException pe ? "HTTP " + pe.StatusCode : ex.GetType().Name + ": " + ex.Message;
                    _NodeAdminSkipReason = "The server at " + RestUrl + " does not serve node administration to this client (" + detail
                        + " on GET /v1.0/admin/statistics); PepperX.Warden keeps statistics, nodes, memory, and settings off its data plane, so run these against a bare node";
                }

                return _NodeAdminSkipReason;
            }
        }

        private static string? Env(string name)
        {
            string? value = Environment.GetEnvironmentVariable(name);
            return String.IsNullOrEmpty(value) ? null : value;
        }

        internal static string NewContainerName()
        {
            return "sdk" + Guid.NewGuid().ToString("N").Substring(0, 18);
        }

        internal static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception("Assertion failed: " + message);
        }

        private static void AssertNear(DateTime expected, DateTime? actual, string message)
        {
            if (actual == null) throw new Exception("Assertion failed: " + message + " (expected about '" + expected.ToString("o") + "', got null)");
            DateTime actualUtc = actual.Value.ToUniversalTime();
            DateTime expectedUtc = expected.Kind == DateTimeKind.Local ? expected.ToUniversalTime() : expected;
            if (Math.Abs((actualUtc - expectedUtc).TotalSeconds) > 30)
                throw new Exception("Assertion failed: " + message + " (expected about '" + expectedUtc.ToString("o") + "', got '" + actualUtc.ToString("o") + "')");
        }

        internal static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout, string message, CancellationToken token)
        {
            DateTime deadline = DateTime.UtcNow.Add(timeout);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline) throw new Exception("Timed out waiting for " + message);
                await Task.Delay(25, token);
            }
        }

        internal static void AssertEqual<T>(T expected, T actual, string message)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                throw new Exception("Assertion failed: " + message + " (expected '" + expected + "', got '" + actual + "')");
        }

        #endregion
    }
}
