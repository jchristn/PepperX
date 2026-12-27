namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Memory;
    using PepperX.Core.Settings;
    using Touchstone.Core;

    /// <summary>
    /// The admin REST surface of M13-03 to M13-06 (T-API-01 to 27 and 58 to 61): health and stats mode, the memory
    /// routes, settings GET and PUT with live-versus-restart reporting and per-field validation, restart and
    /// rehydrate in Memory mode, the 507 body, cache Applicable, OpenAPI completeness, request history, and CORS.
    /// Built for Durable and retargeted to Memory; cases that change settings start a server of their own.
    /// </summary>
    public static class AdminSurfaceSuite
    {
        private const string Suite = "AdminSurface";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Case("T-API-01", "Health reports the mode", skip, async ct =>
                {
                    RestTestServer server = await SharedServer.GetAsync(ct);
                    JsonElement health = await GetJsonAsync(server, "/v1.0/api/health", 200, ct);
                    Check.Equal(ModeName(), health.GetProperty("Mode").GetString(), "Mode");
                }),

                Case("T-API-02", "Stats report the mode and keys by type", skip, async ct =>
                {
                    RestTestServer server = await SharedServer.GetAsync(ct);
                    string c = await DataTypeApi.NewContainerAsync(ct);
                    try
                    {
                        await DataTypeApi.CommandAsync(c, "h", "HSET", new object?[] { "f", "v" }, ct);
                        await DataTypeApi.CommandAsync(c, "z", "ZADD", new object?[] { 1, "m" }, ct);
                        JsonElement stats = await GetJsonAsync(server, "/v1.0/admin/stats", 200, ct);
                        Check.Equal(ModeName(), stats.GetProperty("Mode").GetString(), "Mode");
                        JsonElement byType = stats.GetProperty("KeysByType");
                        Check.True(byType.GetProperty("Hash").GetInt64() >= 1, "a hash counted");
                        Check.True(byType.GetProperty("SortedSet").GetInt64() >= 1, "a sorted set counted");
                    }
                    finally
                    {
                        await DataTypeApi.DeleteContainerAsync(c, ct);
                    }
                }),

                Case("T-API-03", "Stats carry the snapshot section in Durable mode and Applicable false in Memory mode", skip, async ct =>
                {
                    RestTestServer server = await SharedServer.GetAsync(ct);
                    JsonElement snapshots = (await GetJsonAsync(server, "/v1.0/admin/stats", 200, ct)).GetProperty("Snapshots");
                    if (IsMemory())
                    {
                        Check.False(snapshots.GetProperty("Applicable").GetBoolean(), "not applicable");
                        return;
                    }

                    Check.True(snapshots.GetProperty("Applicable").GetBoolean(), "applicable");
                    Check.True(snapshots.GetProperty("DelaySeconds").GetInt32() >= 0, "delay");
                    Check.True(snapshots.GetProperty("LagSeconds").GetDouble() >= 0, "lag");
                    Check.True(snapshots.GetProperty("Stale").GetInt64() >= 0, "stale count");
                    Check.True(snapshots.TryGetProperty("Written", out _), "written count");
                }),

                Case("T-API-04", "Stats carry the Memory section only in Memory mode", skip, async ct =>
                {
                    RestTestServer server = await SharedServer.GetAsync(ct);
                    JsonElement stats = await GetJsonAsync(server, "/v1.0/admin/stats", 200, ct);
                    JsonElement memory;
                    bool present = stats.TryGetProperty("Memory", out memory) && memory.ValueKind == JsonValueKind.Object;
                    Check.Equal(IsMemory(), present, "Memory section present");
                    if (present) Check.True(memory.GetProperty("MaxMemoryBytes").GetInt64() > 0, "limit");
                }),

                Case("T-API-05", "GET /admin/memory reports usage, policy, types, and containers (Durable: Applicable false)", skip, async ct =>
                {
                    RestTestServer server = await SharedServer.GetAsync(ct);
                    string c = await DataTypeApi.NewContainerAsync(ct);
                    try
                    {
                        await DataTypeApi.CommandAsync(c, "l", "RPUSH", new object?[] { "a", "b" }, ct);
                        JsonElement memory = await GetJsonAsync(server, "/v1.0/admin/memory", 200, ct);
                        Check.Equal(ModeName(), memory.GetProperty("Mode").GetString(), "Mode");
                        if (!IsMemory())
                        {
                            Check.False(memory.GetProperty("Applicable").GetBoolean(), "Durable has no memory limit");
                            return;
                        }

                        Check.True(memory.GetProperty("Applicable").GetBoolean(), "applicable");
                        Check.True(memory.GetProperty("MaxMemoryBytes").GetInt64() > 0, "limit");
                        Check.True(memory.GetProperty("UsedBytes").GetInt64() > 0, "used");
                        Check.Equal("noeviction", memory.GetProperty("EvictionPolicy").GetString(), "policy by its Redis name");
                        Check.True(memory.GetProperty("LockStripes").GetInt32() > 0, "lock stripes");
                        Check.True(memory.GetProperty("RequestHistoryCapacity").GetInt64() > 0, "request history capacity");
                        JsonElement container = memory.GetProperty("Containers").EnumerateArray().Single(e => e.GetProperty("Name").GetString() == c);
                        Check.Equal(1L, container.GetProperty("Keys").GetInt64(), "one key");
                        Check.Equal(1L, container.GetProperty("KeysByType").GetProperty("List").GetInt64(), "a list");
                        Check.True(container.GetProperty("AccountedBytes").GetInt64() > 0, "bytes");
                    }
                    finally
                    {
                        await DataTypeApi.DeleteContainerAsync(c, ct);
                    }
                }),

                Case("T-API-06", "Top keys are largest first and honor count (Durable: Applicable false)", skip, async ct =>
                {
                    RestTestServer server = await SharedServer.GetAsync(ct);
                    string c = await DataTypeApi.NewContainerAsync(ct);
                    try
                    {
                        await DataTypeApi.CommandAsync(c, "small", "SET", new object?[] { "x" }, ct);
                        await DataTypeApi.CommandAsync(c, "big", "SET", new object?[] { new string('b', 50000) }, ct);
                        await DataTypeApi.CommandAsync(c, "mid", "SET", new object?[] { new string('m', 5000) }, ct);
                        JsonElement top = await GetJsonAsync(server, "/v1.0/admin/memory/top-keys?container=" + c + "&count=2", 200, ct);
                        if (!IsMemory())
                        {
                            Check.False(top.GetProperty("Applicable").GetBoolean(), "not applicable");
                            Check.Equal(0, top.GetProperty("Keys").GetArrayLength(), "no keys");
                            return;
                        }

                        JsonElement keys = top.GetProperty("Keys");
                        Check.Equal(2, keys.GetArrayLength(), "count honored");
                        Check.Equal("big", keys[0].GetProperty("Key").GetString(), "largest first");
                        Check.Equal("mid", keys[1].GetProperty("Key").GetString(), "then the next");
                        Check.True(keys[0].GetProperty("AccountedBytes").GetInt64() > keys[1].GetProperty("AccountedBytes").GetInt64(), "ordered by bytes");
                        Check.Equal("String", keys[0].GetProperty("ValueType").GetString(), "type");
                        Check.Equal(c, keys[0].GetProperty("Container").GetString(), "container");
                        Check.Equal(3L, top.GetProperty("KeysScanned").GetInt64(), "scanned the container");
                    }
                    finally
                    {
                        await DataTypeApi.DeleteContainerAsync(c, ct);
                    }
                }),

                Case("T-API-07", "Top keys filter by value type", skip, async ct =>
                {
                    RestTestServer server = await SharedServer.GetAsync(ct);
                    string c = await DataTypeApi.NewContainerAsync(ct);
                    try
                    {
                        await DataTypeApi.CommandAsync(c, "s", "SET", new object?[] { new string('s', 9000) }, ct);
                        await DataTypeApi.CommandAsync(c, "h", "HSET", new object?[] { "f", "v" }, ct);
                        JsonElement top = await GetJsonAsync(server, "/v1.0/admin/memory/top-keys?container=" + c + "&valueType=hash", 200, ct);
                        if (!IsMemory()) return;
                        JsonElement keys = top.GetProperty("Keys");
                        Check.Equal(1, keys.GetArrayLength(), "only the hash");
                        Check.Equal("h", keys[0].GetProperty("Key").GetString(), "the hash");
                        Check.Equal(1L, keys[0].GetProperty("MemberCount").GetInt64(), "member count");
                    }
                    finally
                    {
                        await DataTypeApi.DeleteContainerAsync(c, ct);
                    }
                }),

                Case("T-API-08", "Top keys refuse a bad count or type with 400 and an unknown container with 404", skip, async ct =>
                {
                    RestTestServer server = await SharedServer.GetAsync(ct);
                    foreach (string query in new string[] { "count=0", "count=1001", "count=x", "valueType=Banana" })
                    {
                        await ExpectErrorAsync(server, HttpMethod.Get, "/v1.0/admin/memory/top-keys?" + query, null, 400, "BadRequest", null, ct);
                    }
                    if (IsMemory()) await ExpectErrorAsync(server, HttpMethod.Get, "/v1.0/admin/memory/top-keys?container=no-such-container-xyz", null, 404, null, null, ct);
                }),

                Case("T-API-09", "PUT /admin/memory changes the limit and policy live (Durable: 409 NotSupportedInMode)", skip, async ct =>
                {
                    await using (RestTestServer server = await StartAsync(null, ct))
                    {
                        string body = "{\"MaxMemoryBytes\":67108864,\"EvictionPolicy\":\"allkeys-lfu\",\"EvictionSampleSize\":7}";
                        if (!IsMemory())
                        {
                            await ExpectErrorAsync(server, HttpMethod.Put, "/v1.0/admin/memory", body, 409, "NotSupportedInMode", null, ct);
                            return;
                        }

                        JsonElement after = await SendJsonAsync(server, HttpMethod.Put, "/v1.0/admin/memory", body, 200, ct);
                        Check.Equal(67108864L, after.GetProperty("MaxMemoryBytes").GetInt64(), "limit reported");
                        Check.Equal("allkeys-lfu", after.GetProperty("EvictionPolicy").GetString(), "policy reported");
                        MemoryStore store = server.Server.MemoryStore!;
                        Check.Equal(67108864L, store.MaxMemoryBytes, "limit applied");
                        Check.Equal(EvictionPolicyEnum.AllKeysLfu, store.EvictionPolicy, "policy applied");
                        Check.Equal(7, store.EvictionSampleSize, "sampling applied");
                        Check.Equal("allkeys-lfu", server.Settings!.Storage.Memory.EvictionPolicy, "settings updated");
                    }
                }),

                Case("T-API-10", "PUT /admin/memory refuses out-of-range values naming the field", skip, async ct =>
                {
                    await using (RestTestServer server = await StartAsync(null, ct))
                    {
                        int status = IsMemory() ? 400 : 409;
                        await ExpectErrorAsync(server, HttpMethod.Put, "/v1.0/admin/memory", "{\"EvictionPolicy\":\"lru-ish\"}", status, null, IsMemory() ? "MemoryEvictionPolicy" : null, ct);
                        await ExpectErrorAsync(server, HttpMethod.Put, "/v1.0/admin/memory", "{\"MaxMemoryBytes\":1024}", status, null, IsMemory() ? "MemoryMaxMemoryBytes" : null, ct);
                        await ExpectErrorAsync(server, HttpMethod.Put, "/v1.0/admin/memory", "{\"EvictionSampleSize\":65}", status, null, IsMemory() ? "MemoryEvictionSampleSize" : null, ct);
                        if (IsMemory()) Check.Equal(512L * 1024 * 1024, server.Server.MemoryStore!.MaxMemoryBytes, "unchanged");
                    }
                }),

                Case("T-API-11", "Settings GET carries the Memory, StructuredValues, and RespDataTypes blocks", skip, async ct =>
                {
                    RestTestServer server = await SharedServer.GetAsync(ct);
                    JsonElement settings = await GetJsonAsync(server, "/v1.0/admin/settings", 200, ct);
                    Check.Equal(ModeName(), settings.GetProperty("Mode").GetString(), "Mode");
                    Check.True(settings.GetProperty("Memory").GetProperty("MaxMemoryBytes").GetInt64() >= 0, "Memory block");
                    Check.True(settings.GetProperty("Memory").TryGetProperty("LockStripes", out _), "lock stripes");
                    Check.True(settings.GetProperty("StructuredValues").GetProperty("MaxRenderMembers").GetInt32() > 0, "StructuredValues block");
                    Check.True(settings.GetProperty("RespDataTypes").GetProperty("MaxTransactionCommands").GetInt32() > 0, "RespDataTypes block");
                    Check.True(settings.GetProperty("RequestHistoryMemoryMaxEntries").GetInt32() > 0, "ring size");
                    Check.Equal(0, settings.GetProperty("AppliedLive").GetArrayLength(), "nothing applied on a GET");
                    string raw = settings.GetRawText();
                    List<string> passwords = StringsNamed(settings, "password");
                    Check.True(passwords.Count == 0, "no password value: " + String.Join(", ", passwords));
                }),

                Case("T-API-12", "Settings PUT applies notification flags and structured caps live and reports restart-only fields", skip, async ct =>
                {
                    await using (RestTestServer server = await StartAsync(null, ct))
                    {
                        JsonElement after = await SendJsonAsync(server, HttpMethod.Put, "/v1.0/admin/settings",
                            "{\"RespNotifyKeyspaceEvents\":\"KEA\",\"MaxStructuredWriteBytes\":2097152,\"MaxRenderMembers\":5000,\"MemoryLockStripes\":128,\"RespMaxSubscriptionsPerConnection\":50}", 200, ct);
                        List<string> live = Names(after.GetProperty("AppliedLive"));
                        List<string> restart = Names(after.GetProperty("RestartRequired"));
                        Check.True(live.Contains("Resp.NotifyKeyspaceEvents"), "flags live");
                        Check.True(live.Contains("Storage.MaxStructuredWriteBytes"), "write cap live");
                        Check.True(live.Contains("Storage.MaxRenderMembers"), "render cap live");
                        Check.True(restart.Contains("Storage.Memory.LockStripes"), "stripes at restart");
                        Check.True(restart.Contains("Resp.MaxSubscriptionsPerConnection"), "subscriptions at restart");
                        Check.Equal(0, after.GetProperty("Warnings").GetArrayLength(), "no data-loss warning");
                        Check.Equal(5000, after.GetProperty("StructuredValues").GetProperty("MaxRenderMembers").GetInt32(), "reported");
                        Check.Equal("AEK", Sorted(after.GetProperty("RespDataTypes").GetProperty("NotifyKeyspaceEvents").GetString()), "flags reported");

                        JsonElement read = await GetJsonAsync(server, "/v1.0/containers", 200, ct);
                        Check.True(read.ValueKind != JsonValueKind.Undefined, "server still serves");
                    }
                }),

                Case("T-API-13", "Settings PUT memory knobs: live in Memory mode, at the next start in Durable mode", skip, async ct =>
                {
                    await using (RestTestServer server = await StartAsync(null, ct))
                    {
                        JsonElement after = await SendJsonAsync(server, HttpMethod.Put, "/v1.0/admin/settings",
                            "{\"MemoryMaxMemoryBytes\":50331648,\"MemoryEvictionPolicy\":\"volatile-ttl\",\"MemoryActiveExpiryIntervalMs\":250,\"MemoryMaxObjectBytes\":1048576}", 200, ct);
                        List<string> live = Names(after.GetProperty("AppliedLive"));
                        List<string> restart = Names(after.GetProperty("RestartRequired"));
                        string[] fields = new string[] { "Storage.Memory.MaxMemoryBytes", "Storage.Memory.EvictionPolicy", "Storage.Memory.ActiveExpiryIntervalMs", "Storage.Memory.MaxObjectBytes" };
                        foreach (string f in fields) Check.True(IsMemory() ? live.Contains(f) : restart.Contains(f), f + (IsMemory() ? " live" : " at restart"));
                        if (IsMemory())
                        {
                            MemoryStore store = server.Server.MemoryStore!;
                            Check.Equal(50331648L, store.MaxMemoryBytes, "limit");
                            Check.Equal(EvictionPolicyEnum.VolatileTtl, store.EvictionPolicy, "policy");
                        }
                        Check.Equal("volatile-ttl", after.GetProperty("Memory").GetProperty("EvictionPolicy").GetString(), "stored either way");
                    }
                }),

                Case("T-API-14", "Settings PUT snapshot delay: live in Durable mode, at the next start in Memory mode", skip, async ct =>
                {
                    await using (RestTestServer server = await StartAsync(null, ct))
                    {
                        JsonElement after = await SendJsonAsync(server, HttpMethod.Put, "/v1.0/admin/settings", "{\"StructuredSnapshotDelaySeconds\":17}", 200, ct);
                        List<string> live = Names(after.GetProperty("AppliedLive"));
                        Check.Equal(!IsMemory(), live.Contains("Storage.StructuredSnapshotDelaySeconds"), "live only with a snapshot writer");
                        Check.Equal(17, after.GetProperty("StructuredValues").GetProperty("StructuredSnapshotDelaySeconds").GetInt32(), "reported");
                        if (!IsMemory()) Check.Equal(TimeSpan.FromSeconds(17), server.Server.SettingsUpdates!.Snapshots!.Delay, "writer delay changed");
                    }
                }),

                Case("T-API-15", "Settings PUT refuses an out-of-range memory limit naming the field", skip, async ct =>
                {
                    await ExpectInvalidAsync(new string[] { "{\"MemoryMaxMemoryBytes\":1024}", "{\"MemoryMaxMemoryBytes\":-5}" }, "MemoryMaxMemoryBytes", ct);
                }),

                Case("T-API-16", "Settings PUT refuses an unknown eviction policy naming the field", skip, async ct =>
                {
                    await ExpectInvalidAsync(new string[] { "{\"MemoryEvictionPolicy\":\"lru\"}", "{\"MemoryEvictionPolicy\":\"\"}" }, "MemoryEvictionPolicy", ct);
                }),

                Case("T-API-17", "Settings PUT refuses out-of-range sampling and active expiry naming the field", skip, async ct =>
                {
                    await ExpectInvalidAsync(new string[] { "{\"MemoryEvictionSampleSize\":0}", "{\"MemoryEvictionSampleSize\":65}" }, "MemoryEvictionSampleSize", ct);
                    await ExpectInvalidAsync(new string[] { "{\"MemoryActiveExpiryIntervalMs\":1}" }, "MemoryActiveExpiryIntervalMs", ct);
                    await ExpectInvalidAsync(new string[] { "{\"MemoryActiveExpirySampleSize\":0}" }, "MemoryActiveExpirySampleSize", ct);
                }),

                Case("T-API-18", "Settings PUT refuses bad keyspace notification flags naming the field", skip, async ct =>
                {
                    await ExpectInvalidAsync(new string[] { "{\"RespNotifyKeyspaceEvents\":\"KEQ\"}", "{\"RespNotifyKeyspaceEvents\":\"K!\"}" }, "RespNotifyKeyspaceEvents", ct);
                }),

                Case("T-API-19", "Settings PUT refuses an out-of-range snapshot delay naming the field", skip, async ct =>
                {
                    await ExpectInvalidAsync(new string[] { "{\"StructuredSnapshotDelaySeconds\":-1}", "{\"StructuredSnapshotDelaySeconds\":3601}" }, "StructuredSnapshotDelaySeconds", ct);
                }),

                Case("T-API-20", "Settings PUT refuses every other out-of-range field naming it, and a refused PUT changes nothing", skip, async ct =>
                {
                    await using (RestTestServer server = await StartAsync(null, ct))
                    {
                        Dictionary<string, string> bad = new Dictionary<string, string>
                        {
                            { "MemoryLockStripes", "1" },
                            { "MemoryMaxObjectBytes", "10" },
                            { "MaxStructuredWriteBytes", "1" },
                            { "MaxRenderMembers", "0" },
                            { "MaxJsonDocumentBytes", "1" },
                            { "VectorExactScanThreshold", "-1" },
                            { "RespMaxTransactionCommands", "0" },
                            { "RespMaxSubscriptionsPerConnection", "0" },
                            { "RespPubSubOutputBufferBytes", "1" },
                            { "RespStreamNodeMaxEntries", "-1" },
                            { "RespStreamNodeMaxBytes", "-1" },
                            { "RequestHistoryMemoryMaxEntries", "-1" }
                        };
                        foreach (KeyValuePair<string, string> pair in bad)
                        {
                            await ExpectErrorAsync(server, HttpMethod.Put, "/v1.0/admin/settings", "{\"MaxRenderMembers\":777,\"" + pair.Key + "\":" + pair.Value + "}", 400, "BadRequest", pair.Key, ct);
                        }
                        JsonElement settings = await GetJsonAsync(server, "/v1.0/admin/settings", 200, ct);
                        Check.True(settings.GetProperty("StructuredValues").GetProperty("MaxRenderMembers").GetInt32() != 777, "a refused PUT applies none of its fields");
                    }
                }),

                Case("T-API-21", "A settings PUT that switches modes carries the data-loss warning for its direction", skip, async ct =>
                {
                    await using (RestTestServer server = await StartAsync(null, ct))
                    {
                        string target = IsMemory() ? "Durable" : "Memory";
                        JsonElement after = await SendJsonAsync(server, HttpMethod.Put, "/v1.0/admin/settings", "{\"Mode\":\"" + target + "\"}", 200, ct);
                        Check.Equal(target, after.GetProperty("Mode").GetString(), "next-start mode");
                        Check.True(Names(after.GetProperty("RestartRequired")).Contains("Mode"), "the switch waits for a restart");
                        JsonElement warnings = after.GetProperty("Warnings");
                        Check.Equal(1, warnings.GetArrayLength(), "one warning");
                        string expected = IsMemory() ? "discards every key" : "starts the node empty";
                        Check.True(warnings[0].GetString()!.Contains(expected, StringComparison.Ordinal), "direction-specific warning");
                        Check.Equal(IsMemory() ? ServerModeEnum.Memory : ServerModeEnum.Durable, server.Server.Mode, "the running node keeps its mode");
                    }
                }),

                Case("T-API-63", "Settings PUT changes the Snapshots settings live in both modes and refuses out-of-range values naming the field", skip, async ct =>
                {
                    await using (RestTestServer server = await StartAsync(null, ct))
                    {
                        JsonElement after = await SendJsonAsync(server, HttpMethod.Put, "/v1.0/admin/settings",
                            "{\"SnapshotsMaxPerContainer\":2,\"SnapshotsMaxCaptureStallMs\":500,\"SnapshotsCaptureAttempts\":4,\"SnapshotsCloneCopyBatchSize\":50,\"SnapshotsExclusiveBytesIntervalSeconds\":120,\"SnapshotsStaleJobSeconds\":600}", 200, ct);
                        List<string> live = Names(after.GetProperty("AppliedLive"));
                        foreach (string name in new string[] { "MaxPerContainer", "MaxCaptureStallMs", "CaptureAttempts", "CloneCopyBatchSize", "ExclusiveBytesIntervalSeconds", "StaleJobSeconds" })
                            Check.True(live.Contains("Snapshots." + name), name + " is live");
                        JsonElement block = (await GetJsonAsync(server, "/v1.0/admin/settings", 200, ct)).GetProperty("Snapshots");
                        Check.Equal(2, block.GetProperty("MaxPerContainer").GetInt32(), "per container");
                        Check.Equal(500, block.GetProperty("MaxCaptureStallMs").GetInt32(), "stall");
                        Check.Equal(4, block.GetProperty("CaptureAttempts").GetInt32(), "attempts");
                        Check.Equal(50, block.GetProperty("CloneCopyBatchSize").GetInt32(), "batch");
                        Check.Equal(120, block.GetProperty("ExclusiveBytesIntervalSeconds").GetInt32(), "interval");

                        // The cap takes effect on the next snapshot.
                        string container = "snapcap" + Guid.NewGuid().ToString("N").Substring(0, 8);
                        await SendJsonAsync(server, HttpMethod.Put, "/v1.0/containers", "{\"Name\":\"" + container + "\"}", 201, ct);
                        await SendJsonAsync(server, HttpMethod.Post, "/v1.0/containers/" + container + "/snapshots", "{\"Name\":\"one\"}", 201, ct);
                        await SendJsonAsync(server, HttpMethod.Post, "/v1.0/containers/" + container + "/snapshots", "{\"Name\":\"two\"}", 201, ct);
                        using (HttpResponseMessage third = await server.Client.PostAsync("/v1.0/containers/" + container + "/snapshots", new StringContent("{\"Name\":\"three\"}", Encoding.UTF8, "application/json"), ct))
                            Check.False(third.IsSuccessStatusCode, "a third snapshot is over the live cap of 2: " + (int)third.StatusCode);

                        after = await SendJsonAsync(server, HttpMethod.Put, "/v1.0/admin/settings", "{\"SnapshotsEnabled\":false}", 200, ct);
                        Check.True(Names(after.GetProperty("AppliedLive")).Contains("Snapshots.Enabled"), "Enabled is live");
                        await ExpectErrorAsync(server, HttpMethod.Post, "/v1.0/containers/" + container + "/snapshots", "{}", 409, "SnapshotsDisabled", "Snapshots.Enabled", ct);
                        await GetJsonAsync(server, "/v1.0/containers/" + container + "/snapshots/one", 200, ct);

                        foreach ((string field, string value) in new (string, string)[]
                        {
                            ("SnapshotsMaxPerContainer", "0"),
                            ("SnapshotsMaxPerContainer", "10001"),
                            ("SnapshotsMaxCaptureStallMs", "9"),
                            ("SnapshotsCaptureAttempts", "11"),
                            ("SnapshotsCloneCopyBatchSize", "9"),
                            ("SnapshotsExclusiveBytesIntervalSeconds", "59"),
                            ("SnapshotsStaleJobSeconds", "59")
                        })
                        {
                            await ExpectErrorAsync(server, HttpMethod.Put, "/v1.0/admin/settings", "{\"" + field + "\":" + value + "}", 400, "BadRequest", field, ct);
                        }

                        await ExpectErrorAsync(server, HttpMethod.Put, "/v1.0/admin/settings", "{\"FilesDefaultFileMode\":4096}", 400, "BadRequest", "octal 0644 is 420", ct);

                        // A port of another listener would be saved, and the controller would not start again.
                        int rest = (await GetJsonAsync(server, "/v1.0/admin/settings", 200, ct)).GetProperty("Protocols").EnumerateArray().First(p => p.GetProperty("Name").GetString() == "REST").GetProperty("Port").GetInt32();
                        await ExpectErrorAsync(server, HttpMethod.Put, "/v1.0/admin/settings", "{\"NfsEnabled\":true,\"NfsPort\":" + rest + "}", 400, "BadRequest", "is already used by Rest.Port", ct);
                        await ExpectErrorAsync(server, HttpMethod.Put, "/v1.0/admin/settings", "{\"SmbEnabled\":true,\"SmbPort\":" + rest + "}", 400, "BadRequest", "Smb.Port " + rest + " is already used by Rest.Port", ct);
                        await ExpectErrorAsync(server, HttpMethod.Put, "/v1.0/admin/settings", "{\"NfsEnabled\":true,\"SmbEnabled\":true,\"SmbPort\":20048}", 400, "BadRequest", "Smb.Port 20048 is already used by Nfs.MountPort", ct);

                        // Turned on, but not listening before a restart.
                        await SendJsonAsync(server, HttpMethod.Put, "/v1.0/admin/settings", "{\"SmbEnabled\":true}", 200, ct);
                        JsonElement smb = (await GetJsonAsync(server, "/v1.0/admin/settings", 200, ct)).GetProperty("Protocols").EnumerateArray().First(p => p.GetProperty("Name").GetString() == "SMB");
                        Check.True(smb.GetProperty("Enabled").GetBoolean() && !smb.GetProperty("Running").GetBoolean(), "SMB is enabled and does not run yet");
                    }
                }),

                Case("T-API-62", "Settings PUT changes distributed storage live in Durable mode, and hides the cluster key", skip, async ct =>
                {
                    await using (RestTestServer server = await StartAsync(null, ct))
                    {
                        JsonElement after = await SendJsonAsync(server, HttpMethod.Put, "/v1.0/admin/settings",
                            "{\"DistributedRepairConcurrency\":9,\"DistributedRunBackgroundJobs\":false,\"DistributedScrubIntervalHours\":24,\"DistributedStorageNodeSuspectAfterSeconds\":20}", 200, ct);
                        List<string> names = Names(after.GetProperty(IsMemory() ? "RestartRequired" : "AppliedLive"));
                        foreach (string name in new string[] { "RepairConcurrency", "RunBackgroundJobs", "InProcessStorageNode.Scrub.IntervalHours", "StorageNodeSuspectAfterSeconds" })
                            Check.True(names.Contains("Storage.Distributed." + name), name);
                        JsonElement block = (await GetJsonAsync(server, "/v1.0/admin/settings", 200, ct)).GetProperty("Distributed");
                        Check.Equal(9, block.GetProperty("RepairConcurrency").GetInt32(), "concurrency");
                        Check.Equal(24, block.GetProperty("ScrubIntervalHours").GetInt32(), "interval");
                        Check.False(block.GetProperty("RunBackgroundJobs").GetBoolean(), "jobs");
                        Check.False(block.TryGetProperty("ClusterKey", out _), "no key");
                        foreach (KeyValuePair<string, string> pair in new Dictionary<string, string>
                        {
                            { "DistributedRepairConcurrency", "0" },
                            { "DistributedHedgeAfterMs", "10001" },
                            { "DistributedRepairBytesPerSecond", "1" },
                            { "DistributedScrubBytesPerSecond", "1" },
                            { "DistributedStorageNodeDownAfterSeconds", "20" },
                            { "DistributedSeeds", "[\"storage-1:99999\"]" }
                        })
                        {
                            await ExpectErrorAsync(server, HttpMethod.Put, "/v1.0/admin/settings", "{\"" + pair.Key + "\":" + pair.Value + "}", 400, "BadRequest", pair.Key, ct);
                        }
                        JsonElement error = await SendJsonAsync(server, HttpMethod.Put, "/v1.0/admin/settings", "{\"DistributedSeeds\":[\"storage-1\"]}", 400, ct);
                        Check.True(error.GetProperty("Message").GetString()!.Contains("ClusterKey", StringComparison.Ordinal), "seeds need a key");
                    }
                }),

                Case("T-API-22", "A settings PUT is saved to the settings file", skip, async ct =>
                {
                    await using (RestTestServer server = await StartAsync(null, ct))
                    {
                        await SendJsonAsync(server, HttpMethod.Put, "/v1.0/admin/settings", "{\"MaxRenderMembers\":4321}", 200, ct);
                        string path = SettingsManager.ResolveSettingsPath();
                        try
                        {
                            Check.True(File.Exists(path), "settings file written");
                            Check.True(File.ReadAllText(path).Contains("4321", StringComparison.Ordinal), "the value is in the file");
                        }
                        finally
                        {
                            if (File.Exists(path)) File.Delete(path);
                        }
                    }
                }),

                Case("T-API-23", "Restart without confirmation: 409 naming the keys in Memory mode, 202 in Durable mode", skip, async ct =>
                {
                    await using (RestTestServer server = await StartAsync(null, ct))
                    {
                        int exits = 0;
                        server.Server.ExitProcess = _ => Interlocked.Increment(ref exits);
                        string c = await CreateContainerAsync(server, ct);
                        await PutObjectAsync(server, c, "k", "v", ct);
                        HttpResponseMessage response = await server.Client.PostAsync("/v1.0/admin/restart", null, ct);
                        string body = await response.Content.ReadAsStringAsync(ct);
                        if (IsMemory())
                        {
                            Check.Equal(409, (int)response.StatusCode, "409: " + body);
                            Check.True(body.Contains("DataLossConfirmationRequired", StringComparison.Ordinal), "error code");
                            Check.True(body.Contains("1 key", StringComparison.Ordinal), "names the keys: " + body);
                            Check.Equal(0, Volatile.Read(ref exits), "no exit");
                        }
                        else
                        {
                            Check.Equal(202, (int)response.StatusCode, "202: " + body);
                            Check.True(await TestWait.UntilAsync(() => Volatile.Read(ref exits) == 1, ct), "exit requested");
                        }
                    }
                }),

                Case("T-API-24", "Restart with confirmDataLoss=true is accepted in either mode", skip, async ct =>
                {
                    await using (RestTestServer server = await StartAsync(null, ct))
                    {
                        int exits = 0;
                        server.Server.ExitProcess = _ => Interlocked.Increment(ref exits);
                        HttpResponseMessage response = await server.Client.PostAsync("/v1.0/admin/restart?confirmDataLoss=true", null, ct);
                        Check.Equal(202, (int)response.StatusCode, "202");
                        Check.True(await TestWait.UntilAsync(() => Volatile.Read(ref exits) == 1, ct), "exit requested");
                    }
                }),

                Case("T-API-25", "Rehydrate: 409 NotSupportedInMode in Memory mode, a report in Durable mode", skip, async ct =>
                {
                    RestTestServer server = await SharedServer.GetAsync(ct);
                    if (IsMemory())
                    {
                        await ExpectErrorAsync(server, HttpMethod.Post, "/v1.0/admin/rehydrate", "{\"Mode\":\"Verify\"}", 409, "NotSupportedInMode", null, ct);
                    }
                    else
                    {
                        await SendJsonAsync(server, HttpMethod.Post, "/v1.0/admin/rehydrate", "{\"Mode\":\"Verify\"}", 200, ct);
                    }
                }),

                Case("T-API-26", "Rehydrate from a backup is refused in Memory mode", skip, async ct =>
                {
                    RestTestServer server = await SharedServer.GetAsync(ct);
                    if (!IsMemory()) return;
                    await ExpectErrorAsync(server, HttpMethod.Post, "/v1.0/admin/rehydrate", "{\"Mode\":\"Rebuild\",\"FromBackup\":\"bkp_missing\"}", 409, "NotSupportedInMode", null, ct);
                }),

                Case("T-API-27", "A write past the memory limit answers 507 with the documented body", skip, async ct =>
                {
                    await using (RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Memory, false, false, false, false, s =>
                    {
                        s.Storage.Memory.MaxMemoryBytes = 16L * 1024 * 1024;
                        s.Storage.Memory.EvictionPolicy = "noeviction";
                    }, ct))
                    {
                        string c = await CreateContainerAsync(server, ct);
                        // Fill with 1 MiB writes until the limit refuses one; each body is sent whole before the answer.
                        HttpResponseMessage? refused = null;
                        for (int i = 0; i < 40 && refused == null; i++)
                        {
                            HttpResponseMessage put = await server.Client.PutAsync("/v1.0/containers/" + c + "/object?key=k" + i, new ByteArrayContent(new byte[1024 * 1024]), ct);
                            if ((int)put.StatusCode != 201) refused = put;
                        }
                        Check.True(refused != null, "a write was refused");
                        HttpResponseMessage response = refused!;
                        string body = await response.Content.ReadAsStringAsync(ct);
                        Check.Equal(507, (int)response.StatusCode, "507: " + body);
                        using (JsonDocument doc = JsonDocument.Parse(body))
                        {
                            Check.Equal("InsufficientStorage", doc.RootElement.GetProperty("Error").GetString(), "Error");
                            Check.Equal(507, doc.RootElement.GetProperty("StatusCode").GetInt32(), "StatusCode");
                            Check.True(doc.RootElement.GetProperty("Message").GetString()!.Length > 0, "Message");
                        }
                    }
                }),

                Case("T-API-58", "Container cache reports Applicable false in Memory mode and true in Durable mode", skip, async ct =>
                {
                    RestTestServer server = await SharedServer.GetAsync(ct);
                    string c = await DataTypeApi.NewContainerAsync(ct);
                    try
                    {
                        JsonElement cache = await GetJsonAsync(server, "/v1.0/containers/" + c + "/cache", 200, ct);
                        Check.Equal(!IsMemory(), cache.GetProperty("Applicable").GetBoolean(), "Applicable");
                    }
                    finally
                    {
                        await DataTypeApi.DeleteContainerAsync(c, ct);
                    }
                }),

                Case("T-API-59", "The OpenAPI document covers every new and changed admin and backup route with schemas and examples", skip, async ct =>
                {
                    RestTestServer server = await SharedServer.GetAsync(ct);
                    JsonElement doc = await GetJsonAsync(server, "/openapi.json", 200, ct);
                    JsonElement paths = doc.GetProperty("paths");
                    Dictionary<string, string[]> expected = new Dictionary<string, string[]>
                    {
                        { "/v1.0/admin/stats", new string[] { "get" } },
                        { "/v1.0/admin/memory", new string[] { "get", "put" } },
                        { "/v1.0/admin/memory/top-keys", new string[] { "get" } },
                        { "/v1.0/admin/settings", new string[] { "get", "put" } },
                        { "/v1.0/admin/restart", new string[] { "post" } },
                        { "/v1.0/admin/rehydrate", new string[] { "post" } },
                        { "/v1.0/backups", new string[] { "get", "post" } },
                        { "/v1.0/backups/enumerate", new string[] { "post" } },
                        { "/v1.0/backups/{id}", new string[] { "get", "delete" } },
                        { "/v1.0/backups/{id}/restore", new string[] { "post" } }
                    };
                    foreach (KeyValuePair<string, string[]> route in expected)
                    {
                        JsonElement path;
                        Check.True(paths.TryGetProperty(route.Key, out path), route.Key + " documented");
                        foreach (string method in route.Value)
                        {
                            JsonElement op;
                            Check.True(path.TryGetProperty(method, out op), route.Key + " " + method);
                            Check.True(op.GetProperty("description").GetString()!.Length > 20, route.Key + " " + method + " described");
                            Check.True(op.GetProperty("responses").EnumerateObject().Any(), route.Key + " " + method + " responses");
                        }
                    }
                    JsonElement memoryPut = paths.GetProperty("/v1.0/admin/memory").GetProperty("put").GetProperty("responses");
                    Check.True(memoryPut.TryGetProperty("409", out _) && memoryPut.TryGetProperty("400", out _), "error codes on PUT /admin/memory");
                    string backupRef = paths.GetProperty("/v1.0/backups").GetProperty("post").GetProperty("responses").GetProperty("201").GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString()!;
                    Check.True(backupRef.EndsWith("/Backup", StringComparison.Ordinal), "backup create references the Backup schema");
                    JsonElement schemas = doc.GetProperty("components").GetProperty("schemas");
                    foreach (string name in new string[] { "MemoryStatisticsResponse", "MemoryTopKeysResponse", "MemoryUpdateRequest", "ServerSettingsResponse", "UpdateSettingsRequest", "StatisticsResponse", "SnapshotStatisticsResponse", "Backup", "BackupCreateRequest" })
                    {
                        JsonElement schema;
                        Check.True(schemas.TryGetProperty(name, out schema), name + " schema");
                        Check.True(schema.GetProperty("properties").EnumerateObject().Any(), name + " has properties");
                    }
                    Check.True(schemas.GetProperty("MemoryStatisticsResponse").TryGetProperty("example", out _), "memory report example");
                    Check.True(schemas.GetProperty("ServerSettingsResponse").GetProperty("properties").TryGetProperty("AppliedLive", out _), "AppliedLive documented");
                }),

                Case("T-API-60", "Request history captures the new routes and never the raw settings body or an SMB account's password", skip, async ct =>
                {
                    await using (RestTestServer server = await StartAsync(null, ct))
                    {
                        await GetJsonAsync(server, "/v1.0/admin/memory", 200, ct);
                        await GetJsonAsync(server, "/v1.0/admin/memory/top-keys", 200, ct);
                        await SendJsonAsync(server, HttpMethod.Put, "/v1.0/admin/settings", "{\"MaxRenderMembers\":2222}", 200, ct);
                        HttpResponseMessage raw = await server.Client.GetAsync("/v1.0/admin/settings/raw", ct);
                        Check.Equal(200, (int)raw.StatusCode, "raw settings read");
                        await SendJsonAsync(server, HttpMethod.Post, "/v1.0/admin/smb/accounts", "{\"Name\":\"histuser\",\"Password\":\"history-secret-1\"}", 201, ct);
                        await SendJsonAsync(server, HttpMethod.Put, "/v1.0/admin/smb/accounts/histuser/password", "{\"Password\":\"history-secret-2\"}", 200, ct);

                        Dictionary<string, JsonElement> found = new Dictionary<string, JsonElement>();
                        bool all = await TestWait.UntilAsync(async () =>
                        {
                            JsonElement list = await GetJsonAsync(server, "/v1.0/api/request-history?pathContains=/admin/&pageSize=100", 200, ct);
                            found.Clear();
                            foreach (JsonElement e in Entries(list)) found[e.GetProperty("Method").GetString() + " " + e.GetProperty("Path").GetString()] = e.Clone();
                            return found.ContainsKey("GET /v1.0/admin/memory") && found.ContainsKey("GET /v1.0/admin/memory/top-keys")
                                && found.ContainsKey("PUT /v1.0/admin/settings") && found.ContainsKey("GET /v1.0/admin/settings/raw")
                                && found.ContainsKey("POST /v1.0/admin/smb/accounts") && found.ContainsKey("PUT /v1.0/admin/smb/accounts/histuser/password");
                        }, ct);
                        Check.True(all, "every route captured: " + String.Join(", ", found.Keys));

                        JsonElement put = await GetJsonAsync(server, "/v1.0/api/request-history/" + found["PUT /v1.0/admin/settings"].GetProperty("Id").GetString(), 200, ct);
                        Check.True(Text(put, "RequestBody").Contains("2222", StringComparison.Ordinal), "settings PUT body kept");
                        JsonElement rawEntry = await GetJsonAsync(server, "/v1.0/api/request-history/" + found["GET /v1.0/admin/settings/raw"].GetProperty("Id").GetString(), 200, ct);
                        Check.Equal(String.Empty, Text(rawEntry, "ResponseBody"), "raw settings response body never captured");
                        Check.Equal(200, rawEntry.GetProperty("StatusCode").GetInt32(), "the raw read itself is recorded");
                        foreach (string call in new string[] { "POST /v1.0/admin/smb/accounts", "PUT /v1.0/admin/smb/accounts/histuser/password" })
                        {
                            JsonElement account = await GetJsonAsync(server, "/v1.0/api/request-history/" + found[call].GetProperty("Id").GetString(), 200, ct);
                            Check.Equal(String.Empty, Text(account, "RequestBody"), call + ": request body never captured");
                            Check.Equal(String.Empty, Text(account, "ResponseBody"), call + ": response body never captured");
                        }
                    }
                }),

                Case("T-API-61", "CORS headers on the new routes", skip, async ct =>
                {
                    RestTestServer server = await SharedServer.GetAsync(ct);
                    foreach (string path in new string[] { "/v1.0/admin/memory", "/v1.0/admin/memory/top-keys", "/v1.0/admin/settings" })
                    {
                        using (HttpRequestMessage options = new HttpRequestMessage(HttpMethod.Options, path))
                        {
                            options.Headers.Add("Origin", "http://dashboard.local");
                            options.Headers.Add("Access-Control-Request-Method", "PUT");
                            HttpResponseMessage pre = await server.Client.SendAsync(options, ct);
                            Check.True((int)pre.StatusCode < 300, path + " preflight " + (int)pre.StatusCode);
                            Check.True(pre.Headers.Contains("Access-Control-Allow-Methods") && String.Join(",", pre.Headers.GetValues("Access-Control-Allow-Methods")).Contains("PUT", StringComparison.Ordinal), path + " allows PUT");
                        }
                        HttpResponseMessage get = await server.Client.GetAsync(path, ct);
                        Check.True(get.Headers.Contains("Access-Control-Allow-Origin"), path + " allow-origin");
                    }
                })
            };

            return new TestSuiteDescriptor(Suite, "Admin, memory, and settings surface (M13-03 to M13-06)", cases);
        }

        #region Helpers

        private static TestCaseDescriptor Case(string id, string name, string? skip, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(Suite, id, id + " " + name, body, skipReason: skip);
        }

        private static bool IsMemory()
        {
            return TestTarget.Current == TestTargetEnum.Memory;
        }

        private static string ModeName()
        {
            return IsMemory() ? "Memory" : "Durable";
        }

        private static Task<RestTestServer> StartAsync(Action<PepperXSettings>? configure, CancellationToken ct)
        {
            return RestTestServer.StartAsync(TestTarget.Current, false, false, false, false, configure, ct);
        }

        private static async Task<string> CreateContainerAsync(RestTestServer server, CancellationToken ct)
        {
            string name = DbTest.NewContainerName();
            HttpResponseMessage created = await server.Client.PutAsync("/v1.0/containers", new StringContent("{\"Name\":\"" + name + "\"}", Encoding.UTF8, "application/json"), ct);
            Check.Equal(201, (int)created.StatusCode, "container created");
            return name;
        }

        private static async Task PutObjectAsync(RestTestServer server, string container, string key, string value, CancellationToken ct)
        {
            HttpResponseMessage put = await server.Client.PutAsync("/v1.0/containers/" + container + "/object?key=" + key, new StringContent(value), ct);
            Check.Equal(201, (int)put.StatusCode, "object written");
        }

        private static Task<JsonElement> GetJsonAsync(RestTestServer server, string path, int status, CancellationToken ct)
        {
            return SendJsonAsync(server, HttpMethod.Get, path, null, status, ct);
        }

        private static async Task<JsonElement> SendJsonAsync(RestTestServer server, HttpMethod method, string path, string? body, int status, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, path))
            {
                if (body != null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                HttpResponseMessage response = await server.Client.SendAsync(request, ct);
                string text = await response.Content.ReadAsStringAsync(ct);
                Check.Equal(status, (int)response.StatusCode, method + " " + path + ": " + text);
                if (String.IsNullOrWhiteSpace(text)) return default(JsonElement);
                using (JsonDocument doc = JsonDocument.Parse(text))
                {
                    return doc.RootElement.Clone();
                }
            }
        }

        private static async Task ExpectErrorAsync(RestTestServer server, HttpMethod method, string path, string? body, int status, string? code, string? messageContains, CancellationToken ct)
        {
            JsonElement error = await SendJsonAsync(server, method, path, body, status, ct);
            if (code != null) Check.Equal(code, error.GetProperty("Error").GetString(), path + " error code");
            if (messageContains != null) Check.True(error.GetProperty("Message").GetString()!.Contains(messageContains, StringComparison.Ordinal), path + " names " + messageContains + ": " + error.GetProperty("Message").GetString());
        }

        private static async Task ExpectInvalidAsync(string[] bodies, string field, CancellationToken ct)
        {
            await using (RestTestServer server = await StartAsync(null, ct))
            {
                foreach (string body in bodies)
                {
                    await ExpectErrorAsync(server, HttpMethod.Put, "/v1.0/admin/settings", body, 400, "BadRequest", field, ct);
                }
            }
        }

        private static List<string> Names(JsonElement array)
        {
            List<string> names = new List<string>();
            foreach (JsonElement e in array.EnumerateArray()) names.Add(e.GetString() ?? String.Empty);
            return names;
        }

        private static string Sorted(string? text)
        {
            char[] chars = (text ?? String.Empty).ToCharArray();
            Array.Sort(chars);
            return new string(chars);
        }

        // Names (never values) of the non-empty string properties whose name contains the word, at any depth.
        private static List<string> StringsNamed(JsonElement element, string word)
        {
            List<string> found = new List<string>();
            if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in element.EnumerateArray()) found.AddRange(StringsNamed(item, word));
            }
            else if (element.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    if (property.Value.ValueKind != JsonValueKind.String) found.AddRange(StringsNamed(property.Value, word));
                    else if (property.Name.Contains(word, StringComparison.OrdinalIgnoreCase) && !String.IsNullOrEmpty(property.Value.GetString())) found.Add(property.Name);
                }
            }

            return found;
        }

        private static string Text(JsonElement e, string property)
        {
            JsonElement value;
            if (!e.TryGetProperty(property, out value) || value.ValueKind != JsonValueKind.String) return String.Empty;
            return value.GetString() ?? String.Empty;
        }

        private static IEnumerable<JsonElement> Entries(JsonElement list)
        {
            if (list.ValueKind == JsonValueKind.Array) return list.EnumerateArray();
            foreach (string name in new string[] { "Objects", "Entries", "Items", "Results" })
            {
                JsonElement inner;
                if (list.TryGetProperty(name, out inner) && inner.ValueKind == JsonValueKind.Array) return inner.EnumerateArray();
            }
            return Enumerable.Empty<JsonElement>();
        }

        #endregion
    }
}
