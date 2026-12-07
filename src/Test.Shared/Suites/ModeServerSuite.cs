namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;
    using PepperX.Core.Memory;
    using PepperX.Core.Settings;
    using PepperX.Server;
    using PepperX.Server.Services;
    using StackExchange.Redis;
    using SyslogLogging;
    using Touchstone.Core;

    /// <summary>
    /// T-SRV: mode wiring (M6). A Memory-mode <see cref="PepperXServer"/> starts without PostgreSQL, forces the D2
    /// settings, reports its mode, refuses rehydrate, guards restart, ignores container caches, runs active expiry
    /// instead of the Durable sweeper, and serves the same objects on every protocol; a Durable server is unchanged.
    /// </summary>
    public static class ModeServerSuite
    {
        #region Private-Members

        private const string Suite = "ModeServer";
        private static readonly TimeSpan _Wait = TimeSpan.FromSeconds(30);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Case("T-SRV-01", "A Memory node starts without PostgreSQL", async ct =>
                {
                    await using (RestTestServer server = await StartMemoryAsync(s =>
                    {
                        // A database nobody listens on: Memory mode must never touch it.
                        s.Database.Hostname = "127.0.0.1";
                        s.Database.Port = 1;
                    }, ct))
                    {
                        Check.Equal(ServerModeEnum.Memory, server.Server.Mode, "mode");
                        Check.NotNull(server.Server.MemoryStore, "Memory store");
                        Check.NotNull(server.Server.DataTypes, "data-type engine");
                        Check.Equal(ServerModeEnum.Memory, server.Server.DataTypes!.Mode, "engine mode");
                        HttpResponseMessage health = await server.Client.GetAsync("/v1.0/api/health", ct);
                        Check.Equal(HttpStatusCode.OK, health.StatusCode, "health");
                    }
                }),

                Case("T-SRV-02", "Cluster.DeleteCoordinationMode is forced to Local with a warning", async ct =>
                {
                    await using (RestTestServer server = await StartMemoryAsync(s => s.Cluster.DeleteCoordinationMode = DeleteCoordinationModeEnum.Cluster, ct))
                    {
                        Check.Equal(DeleteCoordinationModeEnum.Local, server.Settings!.Cluster.DeleteCoordinationMode, "forced to Local");
                        Check.True(server.Server.StartupWarnings.Any(w => w.Contains("Cluster.DeleteCoordinationMode forced to Local", StringComparison.Ordinal)), "warning logged");
                    }
                }),

                Case("T-SRV-03", "Notifications.ClusterFanout is forced off with a warning", async ct =>
                {
                    await using (RestTestServer server = await StartMemoryAsync(s => s.Notifications.ClusterFanout = true, ct))
                    {
                        Check.False(server.Settings!.Notifications.ClusterFanout, "forced off");
                        Check.True(server.Server.StartupWarnings.Any(w => w.Contains("Notifications.ClusterFanout forced to false", StringComparison.Ordinal)), "warning logged");
                    }
                }),

                Case("T-SRV-04", "The startup banner names Memory mode, the limit, and the policy", async ct =>
                {
                    await using (RestTestServer server = await StartMemoryAsync(s => s.Storage.Memory.EvictionPolicy = "allkeys-lru", ct))
                    {
                        string banner = server.Server.StartupBanner;
                        Check.True(banner.Contains("started in Memory mode", StringComparison.Ordinal), "mode in banner: " + banner);
                        Check.True(banner.Contains("lost when the process stops", StringComparison.Ordinal), "data-loss note in banner");
                        Check.True(banner.Contains("policy allkeys-lru", StringComparison.Ordinal), "policy in banner");
                        Check.True(banner.Contains("limit " + server.Server.MemoryStore!.MaxMemoryBytes + " bytes", StringComparison.Ordinal), "limit in banner");
                    }
                }),

                Case("T-SRV-05", "Health reports the mode", async ct =>
                {
                    RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Memory, ct);
                    using (JsonDocument root = await GetJsonAsync(server, "/", ct))
                    {
                        Check.Equal("Memory", root.RootElement.GetProperty("Mode").GetString(), "GET / Mode");
                    }

                    using (JsonDocument health = await GetJsonAsync(server, "/v1.0/api/health", ct))
                    {
                        Check.Equal("Memory", health.RootElement.GetProperty("Mode").GetString(), "health Mode");
                    }
                }),

                Case("T-SRV-06", "Stats report the mode and the memory section", async ct =>
                {
                    await using (RestTestServer server = await StartMemoryAsync(null, ct))
                    {
                        string container = await NewContainerAsync(server, ct);
                        await PutObjectAsync(server, container, "a", "hello", ct);
                        await PutObjectAsync(server, container, "b", "world!", ct);

                        using (JsonDocument stats = await GetJsonAsync(server, "/v1.0/admin/stats", ct))
                        {
                            JsonElement root = stats.RootElement;
                            Check.Equal("Memory", root.GetProperty("Mode").GetString(), "Mode");
                            JsonElement memory = root.GetProperty("Memory");
                            Check.Equal(server.Server.MemoryStore!.MaxMemoryBytes, memory.GetProperty("MaxMemoryBytes").GetInt64(), "MaxMemoryBytes");
                            Check.Equal(2L, memory.GetProperty("Keys").GetInt64(), "Keys");
                            Check.True(memory.GetProperty("UsedBytes").GetInt64() > 0, "UsedBytes");
                            Check.Equal("noeviction", memory.GetProperty("EvictionPolicy").GetString(), "EvictionPolicy");
                            Check.Equal(2L, root.GetProperty("ObjectCount").GetInt64(), "ObjectCount");
                        }
                    }

                    if (PostgresTestFixture.IsAvailable())
                    {
                        RestTestServer durable = await SharedServer.GetAsync(TestTargetEnum.Durable, ct);
                        using (JsonDocument stats = await GetJsonAsync(durable, "/v1.0/admin/stats", ct))
                        {
                            Check.Equal("Durable", stats.RootElement.GetProperty("Mode").GetString(), "Durable Mode");
                            JsonElement memory;
                            bool present = stats.RootElement.TryGetProperty("Memory", out memory) && memory.ValueKind != JsonValueKind.Null;
                            Check.False(present, "no Memory section in Durable mode");
                        }
                    }
                }),

                Case("T-SRV-07", "Exactly one node is listed", async ct =>
                {
                    await using (RestTestServer server = await StartMemoryAsync(null, ct))
                    {
                        using (JsonDocument nodes = await GetJsonAsync(server, "/v1.0/admin/nodes", ct))
                        {
                            Check.Equal(1, nodes.RootElement.GetArrayLength(), "one node");
                        }
                    }
                }),

                Case("T-SRV-08", "Rehydrate over REST is 409 NotSupportedInMode", async ct =>
                {
                    RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Memory, ct);
                    HttpResponseMessage response = await server.Client.PostAsync("/v1.0/admin/rehydrate", Json("{\"Mode\":\"Verify\"}"), ct);
                    string body = await response.Content.ReadAsStringAsync(ct);
                    Check.Equal(HttpStatusCode.Conflict, response.StatusCode, "409: " + body);
                    Check.True(body.Contains("NotSupportedInMode", StringComparison.Ordinal), "error code: " + body);
                }),

                Case("T-SRV-09", "Rehydrate on the command line refuses Memory mode with one line and exit code 2", async ct =>
                {
                    string path = Path.Combine(Path.GetTempPath(), "pepperx-srv09-" + Guid.NewGuid().ToString("N") + ".json");
                    PepperXSettings settings = new PepperXSettings();
                    settings.SetMode(ServerModeEnum.Memory);
                    settings.Logging.FileLogging = false;
                    settings.Logging.ConsoleLogging = false;
                    SettingsManager.Save(settings, path);

                    string? previousFile = Environment.GetEnvironmentVariable("PEPPERX_SETTINGS_FILE");
                    string? previousMode = Environment.GetEnvironmentVariable("PEPPERX_MODE");
                    TextWriter previousError = Console.Error;
                    StringWriter error = new StringWriter();
                    int code;
                    try
                    {
                        Environment.SetEnvironmentVariable("PEPPERX_SETTINGS_FILE", path);
                        Environment.SetEnvironmentVariable("PEPPERX_MODE", null);
                        Console.SetError(error);
                        code = await Bootstrapper.RunAsync(new string[] { "rehydrate", "--mode", "Verify" });
                    }
                    finally
                    {
                        Console.SetError(previousError);
                        Environment.SetEnvironmentVariable("PEPPERX_SETTINGS_FILE", previousFile);
                        Environment.SetEnvironmentVariable("PEPPERX_MODE", previousMode);
                        File.Delete(path);
                    }

                    Check.Equal(2, code, "exit code");
                    string[] lines = error.ToString().Split(new char[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    Check.Equal(1, lines.Length, "one line");
                    Check.Equal(Bootstrapper.RehydrateRefusedInMemoryMode, lines[0].TrimEnd('\r'), "message");
                    await Task.CompletedTask;
                }),

                Case("T-SRV-10", "Restart without confirmation is 409 DataLossConfirmationRequired naming the keys", async ct =>
                {
                    await using (RestTestServer server = await StartMemoryAsync(null, ct))
                    {
                        int exits = 0;
                        server.Server.ExitProcess = code => Interlocked.Increment(ref exits);
                        string container = await NewContainerAsync(server, ct);
                        await PutObjectAsync(server, container, "k", "v", ct);

                        HttpResponseMessage response = await server.Client.PostAsync("/v1.0/admin/restart", null, ct);
                        string body = await response.Content.ReadAsStringAsync(ct);
                        Check.Equal(HttpStatusCode.Conflict, response.StatusCode, "409: " + body);
                        Check.True(body.Contains("DataLossConfirmationRequired", StringComparison.Ordinal), "error code");
                        Check.True(body.Contains("1 keys", StringComparison.Ordinal), "names the keys: " + body);
                        await Task.Delay(1000, ct);
                        Check.Equal(0, Volatile.Read(ref exits), "no exit");
                    }
                }),

                Case("T-SRV-11", "Restart with ?confirmDataLoss=true is accepted and exits", async ct =>
                {
                    await using (RestTestServer server = await StartMemoryAsync(null, ct))
                    {
                        TaskCompletionSource<int> exited = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                        server.Server.ExitProcess = code => exited.TrySetResult(code);
                        HttpResponseMessage response = await server.Client.PostAsync("/v1.0/admin/restart?confirmDataLoss=true", null, ct);
                        Check.Equal(HttpStatusCode.Accepted, response.StatusCode, "202");
                        int code = await exited.Task.WaitAsync(_Wait, ct);
                        Check.Equal(0, code, "exit code 0");
                    }
                }),

                Case("T-SRV-12", "Container cache settings are stored and reported with Applicable false", async ct =>
                {
                    RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Memory, ct);
                    string container = await NewContainerAsync(server, ct);
                    HttpResponseMessage put = await server.Client.PutAsync("/v1.0/containers/" + container + "/cache", Json("{\"Enabled\":true,\"MaxObjects\":100}"), ct);
                    string putBody = await put.Content.ReadAsStringAsync(ct);
                    Check.Equal(HttpStatusCode.OK, put.StatusCode, "update accepted: " + putBody);
                    using (JsonDocument cache = await GetJsonAsync(server, "/v1.0/containers/" + container + "/cache", ct))
                    {
                        Check.False(cache.RootElement.GetProperty("Applicable").GetBoolean(), "Applicable false");
                        Check.True(cache.RootElement.GetProperty("Enabled").GetBoolean(), "settings stored");
                        Check.Equal(0L, cache.RootElement.GetProperty("HitCount").GetInt64(), "no cache traffic");
                    }

                    await PutObjectAsync(server, container, "k", "v", ct);
                    Check.Equal("v", await GetObjectAsync(server, container, "k", ct), "read through no cache");
                }),

                Case("T-SRV-13", "Stopping logs the keys and bytes discarded", async ct =>
                {
                    RestTestServer server = await StartMemoryAsync(null, ct);
                    string summary;
                    string log;
                    try
                    {
                        string container = await NewContainerAsync(server, ct);
                        for (int i = 0; i < 3; i++) await PutObjectAsync(server, container, "k" + i, "value" + i, ct);
                        Check.Equal(String.Empty, server.Server.ShutdownSummary, "no summary before stop");
                    }
                    finally
                    {
                        await server.DisposeAsync();
                    }

                    summary = server.Server.ShutdownSummary;
                    Check.True(summary.Contains("discarding 3 keys and ", StringComparison.Ordinal), "summary: " + summary);
                    Check.True(summary.EndsWith(" bytes", StringComparison.Ordinal), "bytes named");
                    log = File.Exists(server.LogPath) ? File.ReadAllText(server.LogPath) : String.Empty;
                    Check.True(log.Contains(summary, StringComparison.Ordinal), "summary in the log");
                }),

                Case("T-SRV-14", "All five protocols serve the same object (ProtocolParity on the Memory target)", async ct =>
                {
                    await RunGroupedAsync(ProtocolParitySuite.Build(), null, ct);
                }),

                Case("T-SRV-15", "The janitor runs in Memory mode", async ct =>
                {
                    using (ServiceStack stack = await ServiceStack.CreateMemoryAsync(null, null, ct))
                    {
                        PepperX.Core.Responses.ContainerResponse container = await stack.Containers.CreateAsync(new PepperX.Core.Requests.ContainerCreateRequest { Name = DbTest.NewContainerName() }, ct);
                        await stack.Janitor.RunOnceAsync(ct);
                        PepperX.Core.Models.UnreferencedFilesReport orphans = await stack.Janitor.ReportUnreferencedFilesAsync(ct);
                        Check.Equal(0L, orphans.Files, "no unreferenced files in a store where entries own their payloads");
                        Check.NotNull(container, "container");
                    }

                    // The janitor's multipart expiry runs against the Memory drivers too.
                    await RunGroupedAsync(MultipartUploadSuite.Build(), new string[] { "Expiry" }, ct);
                }),

                Case("T-SRV-16", "The Durable sweeper does not run in Memory mode; active expiry does", async ct =>
                {
                    RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Memory, ct);
                    Check.False(server.Server.SweeperRunning, "no Durable sweeper");
                    Check.True(server.Server.ActiveExpiryRunning, "active expiry running");

                    string container = await NewContainerAsync(server, ct);
                    HttpRequestMessage put = new HttpRequestMessage(HttpMethod.Put, "/v1.0/containers/" + container + "/object?key=ttl");
                    put.Content = new StringContent("short", Encoding.UTF8, "text/plain");
                    put.Headers.TryAddWithoutValidation(PepperX.Core.Constants.TtlSecondsHeader, "1");
                    HttpResponseMessage written = await server.Client.SendAsync(put, ct);
                    Check.True(written.IsSuccessStatusCode, "write with TTL: " + (int)written.StatusCode);

                    MemoryContainer? memory = server.Server.MemoryStore!.GetContainerByName(container);
                    Check.NotNull(memory, "container in the store");
                    Stopwatch watch = Stopwatch.StartNew();
                    while (memory!.EntryCount > 0 && watch.Elapsed < _Wait) await Task.Delay(50, ct);
                    Check.Equal(0L, (long)memory.EntryCount, "active expiry removed the key without a read");
                }),

                Case("T-SRV-17", "Request history is a bounded ring in Memory mode", async ct =>
                {
                    await using (RestTestServer server = await StartMemoryAsync(s =>
                    {
                        s.RequestHistory.Enabled = true;
                        s.RequestHistory.MemoryMaxEntries = 5;
                    }, ct))
                    {
                        for (int i = 0; i < 20; i++) await server.Client.GetAsync("/v1.0/api/health", ct);
                        // History is recorded off the request path: wait until it shows up.
                        string body = String.Empty;
                        int count = 0;
                        await TestWait.UntilAsync(async () =>
                        {
                            body = await (await server.Client.GetAsync("/v1.0/api/request-history?maxResults=1000", ct)).Content.ReadAsStringAsync(ct);
                            count = CountHistory(body);
                            return count > 0;
                        }, ct);
                        Check.True(count > 0 && count <= 5, "between 1 and 5 entries, got " + count + ": " + Truncate(body));
                        Check.Equal(0L, server.Server.MemoryStore!.Accountant.UsedBytes, "history is not counted against the memory limit");
                    }
                }),

                Case("T-SRV-18", "A Durable server is unchanged for strings", async ct =>
                {
                    RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Durable, ct);
                    Check.Equal(ServerModeEnum.Durable, server.Server.Mode, "Durable mode");
                    Check.True(server.Server.MemoryStore == null, "no Memory store");
                    Check.True(server.Server.SweeperRunning, "sweeper running");
                    Check.False(server.Server.ActiveExpiryRunning, "no active expiry");

                    string key = "srv18-" + Guid.NewGuid().ToString("N");
                    using (ConnectionMultiplexer redis = await ConnectAsync(server))
                    {
                        IDatabase db = redis.GetDatabase(0);
                        Check.True(await db.StringSetAsync(key, "durable"), "SET");
                        Check.Equal("durable", (string?)await db.StringGetAsync(key), "GET");
                    }

                    Check.Equal("durable", await GetObjectAsync(server, "resp0", key, ct), "RESP value via REST");
                    using (JsonDocument health = await GetJsonAsync(server, "/v1.0/api/health", ct))
                    {
                        Check.Equal("Durable", health.RootElement.GetProperty("Mode").GetString(), "health Mode");
                    }
                }, durable: true),

                Case("T-SRV-19", "A mixed Storage.Driver and Database.Type pair fails startup naming the fix", async ct =>
                {
                    PepperXSettings settings = new PepperXSettings();
                    settings.Storage.Driver = StorageDriverTypeEnum.Memory;
                    settings.Database.Type = DatabaseTypeEnum.Postgresql;
                    settings.Rest.Enabled = false;
                    using (LoggingModule logging = QuietLogging())
                    {
                        PepperXServer server = new PepperXServer(settings, logging);
                        InvalidOperationException? caught = null;
                        try
                        {
                            await server.StartAsync(ct);
                        }
                        catch (InvalidOperationException ex)
                        {
                            caught = ex;
                        }

                        Check.NotNull(caught, "startup refused");
                        Check.True(caught!.Message.Contains("set both to Memory for Memory mode", StringComparison.Ordinal), "names the fix: " + caught.Message);
                    }
                }),

                Case("T-SRV-20", "A settings PUT that switches modes carries a data-loss warning", async ct =>
                {
                    await using (RestTestServer server = await StartMemoryAsync(null, ct))
                    {
                        HttpResponseMessage response = await server.Client.PutAsync("/v1.0/admin/settings", Json("{\"Mode\":\"Durable\"}"), ct);
                        string body = await response.Content.ReadAsStringAsync(ct);
                        Check.Equal(HttpStatusCode.OK, response.StatusCode, "200: " + body);
                        using (JsonDocument doc = JsonDocument.Parse(body))
                        {
                            Check.Equal("Durable", doc.RootElement.GetProperty("Mode").GetString(), "next-start mode");
                            JsonElement warnings = doc.RootElement.GetProperty("Warnings");
                            Check.Equal(1, warnings.GetArrayLength(), "one warning");
                            Check.True(warnings[0].GetString()!.Contains("discards every key", StringComparison.Ordinal), "data-loss warning");
                        }

                        Check.Equal(ServerModeEnum.Memory, server.Server.Mode, "the running node stays in Memory mode");

                        HttpResponseMessage same = await server.Client.PutAsync("/v1.0/admin/settings", Json("{\"LogMinimumSeverity\":\"Info\"}"), ct);
                        using (JsonDocument doc = JsonDocument.Parse(await same.Content.ReadAsStringAsync(ct)))
                        {
                            Check.Equal(0, doc.RootElement.GetProperty("Warnings").GetArrayLength(), "no warning without a switch");
                        }

                        HttpResponseMessage back = await server.Client.PutAsync("/v1.0/admin/settings", Json("{\"Mode\":\"Memory\"}"), ct);
                        using (JsonDocument doc = JsonDocument.Parse(await back.Content.ReadAsStringAsync(ct)))
                        {
                            Check.Equal("Memory", doc.RootElement.GetProperty("Mode").GetString(), "back to the running mode");
                            Check.Equal(0, doc.RootElement.GetProperty("Warnings").GetArrayLength(), "no warning when the file returns to the running mode");
                            Check.Equal(0, doc.RootElement.GetProperty("RestartRequired").GetArrayLength(), "nothing waits for a restart");
                        }
                    }
                }),

                Case("T-SRV-21", "Memory limit and eviction policy change live through settings", async ct =>
                {
                    await using (RestTestServer server = await StartMemoryAsync(null, ct))
                    {
                        MemoryStore store = server.Server.MemoryStore!;
                        HttpResponseMessage response = await server.Client.PutAsync("/v1.0/admin/settings",
                            Json("{\"MemoryEvictionPolicy\":\"AllKeysLru\",\"MemoryMaxMemoryBytes\":33554432}"), ct);
                        string body = await response.Content.ReadAsStringAsync(ct);
                        Check.Equal(HttpStatusCode.OK, response.StatusCode, "200: " + body);
                        Check.Equal(EvictionPolicyEnum.AllKeysLru, store.EvictionPolicy, "policy applied live");
                        Check.Equal(33554432L, store.MaxMemoryBytes, "limit applied live");
                        using (JsonDocument doc = JsonDocument.Parse(body))
                        {
                            Check.Equal("allkeys-lru", doc.RootElement.GetProperty("MemoryEvictionPolicy").GetString(), "reported by its Redis name");
                        }

                        HttpResponseMessage bad = await server.Client.PutAsync("/v1.0/admin/settings", Json("{\"MemoryEvictionPolicy\":\"sometimes\"}"), ct);
                        Check.Equal(HttpStatusCode.BadRequest, bad.StatusCode, "unknown policy refused");
                        Check.Equal(EvictionPolicyEnum.AllKeysLru, store.EvictionPolicy, "policy unchanged");
                    }
                }),

                Case("T-SRV-22", "Two Memory servers in one process are independent", async ct =>
                {
                    await using (RestTestServer a = await StartMemoryAsync(null, ct))
                    await using (RestTestServer b = await StartMemoryAsync(null, ct))
                    {
                        Check.False(ReferenceEquals(a.Server.MemoryStore, b.Server.MemoryStore), "separate stores");
                        string container = DbTest.NewContainerName();
                        await CreateContainerAsync(a, container, ct);
                        await PutObjectAsync(a, container, "k", "only-a", ct);
                        HttpResponseMessage missing = await b.Client.GetAsync("/v1.0/containers/" + container + "/object?key=k", ct);
                        Check.Equal(HttpStatusCode.NotFound, missing.StatusCode, "absent on B");
                        await CreateContainerAsync(b, container, ct);
                        await PutObjectAsync(b, container, "k", "only-b", ct);
                        Check.Equal("only-a", await GetObjectAsync(a, container, "k", ct), "A keeps its value");
                        Check.Equal("only-b", await GetObjectAsync(b, container, "k", ct), "B has its own");
                    }
                }),

                Case("T-SRV-23", "The telemetry resource carries pepperx.mode", async ct =>
                {
                    using (OtlpHttpLogReceiver receiver = new OtlpHttpLogReceiver())
                    using (LoggingModule logging = QuietLogging())
                    {
                        TelemetrySettings telemetrySettings = new TelemetrySettings
                        {
                            Enabled = true,
                            OtlpEndpoint = receiver.Endpoint,
                            OtlpProtocol = "http",
                            Metrics = false,
                            Traces = false,
                            Logs = true,
                            IncludeRuntimeMetrics = false,
                            IncludeProcessMetrics = false
                        };
                        string? before = Environment.GetEnvironmentVariable("OTEL_RESOURCE_ATTRIBUTES");
                        TelemetryModule telemetry = TelemetryModule.Start(telemetrySettings, "srv23", logging, ServerModeEnum.Memory);
                        try
                        {
                            Check.Equal(before, Environment.GetEnvironmentVariable("OTEL_RESOURCE_ATTRIBUTES"), "the environment is restored after start");
                            logging.Info("srv23 resource probe");
                        }
                        finally
                        {
                            telemetry.Dispose();
                        }

                        Check.True(await receiver.WaitForAsync(r => r.Body.Contains("srv23 resource probe", StringComparison.Ordinal), _Wait, ct), "log exported");
                        ReceivedLogRecord record = receiver.Records.First(r => r.Body.Contains("srv23 resource probe", StringComparison.Ordinal));
                        string? mode;
                        record.Resource.TryGetValue("pepperx.mode", out mode);
                        Check.Equal("Memory", mode, "pepperx.mode resource attribute");
                    }
                }),

                Case("T-SRV-24", "The OTLP log bridge exports a Memory-mode server's log lines", async ct =>
                {
                    using (OtlpHttpLogReceiver receiver = new OtlpHttpLogReceiver())
                    using (LoggingModule logging = QuietLogging())
                    {
                        TelemetrySettings telemetrySettings = new TelemetrySettings
                        {
                            Enabled = true,
                            OtlpEndpoint = receiver.Endpoint,
                            OtlpProtocol = "http",
                            Metrics = false,
                            Traces = false,
                            Logs = true,
                            IncludeRuntimeMetrics = false,
                            IncludeProcessMetrics = false
                        };
                        TelemetryModule telemetry = TelemetryModule.Start(telemetrySettings, "srv24", logging);
                        PepperXSettings settings = new PepperXSettings();
                        settings.SetMode(ServerModeEnum.Memory);
                        settings.Rest.Enabled = false;
                        // Only the log lines matter: no listener on a fixed default port another process may hold.
                        settings.S3.Enabled = false;
                        settings.Websocket.Enabled = false;
                        settings.Resp.Enabled = false;
                        settings.Mcp.Enabled = false;
                        PepperXServer server = new PepperXServer(settings, logging);
                        try
                        {
                            await server.StartAsync(ct);
                            await server.StopAsync();
                        }
                        finally
                        {
                            telemetry.Dispose();
                        }

                        await receiver.WaitForAsync(r => r.Body.Contains("started in Memory mode", StringComparison.Ordinal), _Wait, ct);
                        await receiver.WaitForAsync(r => r.Body.Contains("Memory mode: discarding", StringComparison.Ordinal), _Wait, ct);
                    }
                }),

                Case("T-SRV-25", "Library telemetry is emitted in Memory mode (LibraryTelemetry on the Memory target)", async ct =>
                {
                    await RunGroupedAsync(LibraryTelemetrySuite.Build(), null, ct);
                }),

                Case("T-SRV-26", "Active expiry survives a failing pass", async ct =>
                {
                    ThrowingMemoryClock clock = new ThrowingMemoryClock();
                    MemoryStorageSettings memorySettings = new MemoryStorageSettings { MaxMemoryBytes = 64L * 1024 * 1024, ActiveExpiryIntervalMs = 10 };
                    using (MemoryStore store = new MemoryStore(memorySettings, clock))
                    using (MemoryDataTypeEngine engine = new MemoryDataTypeEngine(store))
                    using (MemoryActiveExpiry expiry = new MemoryActiveExpiry(store))
                    {
                        DataTypeContext context = new DataTypeContext(new DataTypeContainer("srv26", "srv26", 0));
                        CommandReply set = await PepperX.Core.DataTypes.Parsing.DataTypeCommandParser.Parse("SET", "k", "v", "PX", "50").ExecuteAsync(engine, context, ct);
                        Check.False(set.IsError, "SET");

                        expiry.Start();
                        clock.Failing = true;
                        Stopwatch failing = Stopwatch.StartNew();
                        while (clock.Failures < 3 && failing.Elapsed < _Wait) await Task.Delay(10, ct);
                        clock.Failing = false;
                        Check.True(clock.Failures >= 3, "passes failed");
                        Check.True(expiry.IsRunning, "loop still running after failures");

                        MemoryContainer container = store.GetContainer("srv26")!;
                        Stopwatch watch = Stopwatch.StartNew();
                        while (container.EntryCount > 0 && watch.Elapsed < _Wait) await Task.Delay(20, ct);
                        Check.Equal(0L, (long)container.EntryCount, "a later pass expired the key");
                        await expiry.StopAsync(ct);
                    }
                }),

                Case("T-SRV-27", "A Memory server starts in under one second", async ct =>
                {
                    await (await StartMemoryAsync(null, ct)).DisposeAsync();

                    // Best of three starts: a start slowed by unrelated machine load says nothing about the server.
                    long best = Int64.MaxValue;
                    for (int i = 0; i < 3 && best >= 1000; i++)
                    {
                        Stopwatch watch = Stopwatch.StartNew();
                        await using (RestTestServer server = await StartMemoryAsync(null, ct))
                        {
                            watch.Stop();
                            best = Math.Min(best, watch.ElapsedMilliseconds);
                        }
                    }
                    Check.True(best < 1000, "started in " + best + " ms");
                }),

                Case("T-SRV-28", "A Durable start runs migration 7 once (DurableSchema T-DMG-03)", async ct =>
                {
                    await RunGroupedAsync(DurableSchemaSuite.Build(), new string[] { "T-DMG-03" }, ct, TestTargetEnum.Durable);
                }, durable: true),

                Case("T-SRV-29", "The snapshot writer runs in Durable mode", async ct =>
                {
                    RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Durable, ct);
                    Check.True(server.Server.SnapshotWriterRunning, "snapshot writer running");
                }, durable: true),

                Case("T-SRV-30", "The snapshot writer does not run in Memory mode", async ct =>
                {
                    RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Memory, ct);
                    Check.False(server.Server.SnapshotWriterRunning, "no snapshot writer");
                    await Task.CompletedTask;
                }),

                Case("T-SRV-31", "PEPPERX_MODE selects Memory mode in a container", async ct =>
                {
                    await DockerSmoke.RunAsync(ct);
                }, DockerSmoke.SkipReason),

                Case("T-SRV-32", "Every protocol suite that is not inherently Durable is registered on the Memory target", async ct =>
                {
                    HashSet<string> ids = new HashSet<string>(PepperXSuites.All.Select(s => s.SuiteId), StringComparer.Ordinal);
                    string[] required = new string[]
                    {
                        "ObjectLifecycle", "MultipartUpload", "ObjectExpiry", "RestApi", "S3Protocol", "S3Multipart", "RespInterop",
                        "WebsocketProtocol", "McpProtocol", "ExpiryProtocols", "RespRedisParity", "ProtocolParity", "LibraryTelemetry", "Robustness"
                    };
                    foreach (string id in required)
                    {
                        Check.True(ids.Contains(id), id + " on Durable");
                        Check.True(ids.Contains(TestTarget.SuiteId(id, TestTargetEnum.Memory)), id + " on Memory");
                    }
                    await Task.CompletedTask;
                }),

                Case("T-SRV-33", "The server's data-type engine sees objects written over REST", async ct =>
                {
                    RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Memory, ct);
                    string container = await NewContainerAsync(server, ct);
                    await PutObjectAsync(server, container, "rest-key", "from-rest", ct);
                    MemoryContainer memory = server.Server.MemoryStore!.GetContainerByName(container)!;
                    DataTypeContext context = new DataTypeContext(new DataTypeContainer(memory.Id, container, null));
                    IDataTypeEngine engine = server.Server.DataTypes!;
                    CommandReply get = await PepperX.Core.DataTypes.Parsing.DataTypeCommandParser.Parse("GET", "rest-key").ExecuteAsync(engine, context, ct);
                    Check.Equal("from-rest", Encoding.UTF8.GetString(get.Bytes ?? Array.Empty<byte>()), "engine GET of a REST object");

                    CommandReply set = await PepperX.Core.DataTypes.Parsing.DataTypeCommandParser.Parse("SET", "engine-key", "from-engine").ExecuteAsync(engine, context, ct);
                    Check.False(set.IsError, "engine SET");
                    Check.Equal("from-engine", await GetObjectAsync(server, container, "engine-key", ct), "REST read of an engine string");
                }),

                Case("T-SRV-34", "A write past the memory limit under noeviction is 507", async ct =>
                {
                    await using (RestTestServer server = await StartMemoryAsync(s =>
                    {
                        s.Storage.Memory.MaxMemoryBytes = 16L * 1024 * 1024;
                        s.Storage.Memory.EvictionPolicy = "noeviction";
                    }, ct))
                    {
                        string container = await NewContainerAsync(server, ct);
                        string payload = new string('x', 1024 * 1024);
                        HttpStatusCode last = HttpStatusCode.OK;
                        for (int i = 0; i < 40 && (int)last < 300; i++)
                        {
                            HttpResponseMessage response = await server.Client.PutAsync("/v1.0/containers/" + container + "/object?key=big" + i, new StringContent(payload, Encoding.UTF8, "text/plain"), ct);
                            last = response.StatusCode;
                        }

                        Check.Equal((HttpStatusCode)507, last, "507 Insufficient Storage");
                        Check.True(server.Server.MemoryStore!.Statistics.OomRejections > 0, "OOM rejection counted");
                    }
                }),

                Case("T-SRV-35", "Settings GET reports the mode and the Memory settings", async ct =>
                {
                    RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Memory, ct);
                    using (JsonDocument doc = await GetJsonAsync(server, "/v1.0/admin/settings", ct))
                    {
                        Check.Equal("Memory", doc.RootElement.GetProperty("Mode").GetString(), "Mode");
                        Check.Equal("Memory", doc.RootElement.GetProperty("StorageDriver").GetString(), "StorageDriver");
                        Check.Equal("Local", doc.RootElement.GetProperty("DeleteCoordinationMode").GetString(), "forced Local reported");
                        Check.Equal("noeviction", doc.RootElement.GetProperty("MemoryEvictionPolicy").GetString(), "policy");
                    }
                })
            };

            return new TestSuiteDescriptor(Suite, "Mode wiring", cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string name, Func<CancellationToken, Task> body, string? skip = null, bool durable = false)
        {
            if (skip == null && durable && !PostgresTestFixture.IsAvailable()) skip = "PostgreSQL test database unavailable";
            return new TestCaseDescriptor(Suite, id, name, body, null, skip);
        }

        private static async Task RunGroupedAsync(TestSuiteDescriptor durable, string[]? only, CancellationToken token, TestTargetEnum target = TestTargetEnum.Memory)
        {
            TestSuiteDescriptor suite = TestTarget.Retarget(durable, target);
            if (suite.BeforeSuiteAsync != null) await suite.BeforeSuiteAsync(token).ConfigureAwait(false);
            try
            {
                int ran = 0;
                foreach (TestCaseDescriptor c in suite.Cases)
                {
                    if (c.IsSkipped) continue;
                    if (only != null && !only.Contains(c.CaseId)) continue;
                    await TestExecutor.ExecuteCaseAsync(c, null, token).ConfigureAwait(false);
                    ran++;
                }

                Check.True(ran > 0, "ran at least one case of " + suite.SuiteId);
            }
            finally
            {
                if (suite.AfterSuiteAsync != null) await suite.AfterSuiteAsync(token).ConfigureAwait(false);
            }
        }

        private static async Task<RestTestServer> StartMemoryAsync(Action<PepperXSettings>? configure, CancellationToken token)
        {
            return await RestTestServer.StartAsync(TestTargetEnum.Memory, false, false, false, false, configure, token).ConfigureAwait(false);
        }

        private static LoggingModule QuietLogging()
        {
            LoggingModule logging = new LoggingModule();
            logging.Settings.EnableConsole = false;
            logging.Settings.MinimumSeverity = Severity.Debug;
            return logging;
        }

        private static StringContent Json(string json)
        {
            return new StringContent(json, Encoding.UTF8, "application/json");
        }

        private static async Task<JsonDocument> GetJsonAsync(RestTestServer server, string path, CancellationToken token)
        {
            HttpResponseMessage response = await server.Client.GetAsync(path, token).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            Check.Equal(HttpStatusCode.OK, response.StatusCode, "GET " + path + ": " + Truncate(body));
            return JsonDocument.Parse(body);
        }

        private static async Task<string> NewContainerAsync(RestTestServer server, CancellationToken token)
        {
            string name = DbTest.NewContainerName();
            await CreateContainerAsync(server, name, token).ConfigureAwait(false);
            return name;
        }

        private static async Task CreateContainerAsync(RestTestServer server, string name, CancellationToken token)
        {
            HttpResponseMessage response = await server.Client.PutAsync("/v1.0/containers", Json("{\"Name\":\"" + name + "\"}"), token).ConfigureAwait(false);
            Check.True(response.IsSuccessStatusCode, "create container " + name + ": " + (int)response.StatusCode);
        }

        private static async Task PutObjectAsync(RestTestServer server, string container, string key, string value, CancellationToken token)
        {
            HttpResponseMessage response = await server.Client.PutAsync("/v1.0/containers/" + container + "/object?key=" + key, new StringContent(value, Encoding.UTF8, "text/plain"), token).ConfigureAwait(false);
            Check.True(response.IsSuccessStatusCode, "write " + key + ": " + (int)response.StatusCode + " " + Truncate(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false)));
        }

        private static async Task<string> GetObjectAsync(RestTestServer server, string container, string key, CancellationToken token)
        {
            HttpResponseMessage response = await server.Client.GetAsync("/v1.0/containers/" + container + "/object?key=" + key, token).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            Check.Equal(HttpStatusCode.OK, response.StatusCode, "read " + key + ": " + Truncate(body));
            return body;
        }

        private static async Task<ConnectionMultiplexer> ConnectAsync(RestTestServer server)
        {
            ConfigurationOptions options = ConfigurationOptions.Parse("127.0.0.1:" + server.RespPort);
            options.AbortOnConnectFail = false;
            options.ConnectTimeout = 15000;
            return await ConnectionMultiplexer.ConnectAsync(options).ConfigureAwait(false);
        }

        private static int CountHistory(string body)
        {
            using (JsonDocument doc = JsonDocument.Parse(body))
            {
                JsonElement root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Array) return root.GetArrayLength();
                foreach (string name in new string[] { "Objects", "Entries", "Items", "Data" })
                {
                    JsonElement items;
                    if (root.TryGetProperty(name, out items) && items.ValueKind == JsonValueKind.Array) return items.GetArrayLength();
                }

                return -1;
            }
        }

        private static string Truncate(string text)
        {
            return text.Length <= 400 ? text : text.Substring(0, 400);
        }

        #endregion
    }
}
