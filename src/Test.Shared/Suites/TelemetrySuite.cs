namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Memory;
    using PepperX.Core.Settings;
    using PepperX.Core.Telemetry;
    using PepperX.Server.Services;
    using SyslogLogging;
    using Touchstone.Core;

    /// <summary>
    /// T-TEL-01 to 25 (M15): each new instrument publishes with its documented name, unit, and attributes, the
    /// <c>pepperx.mode</c> resource attribute reaches an OTLP export, Memory-mode commands start no span of their own,
    /// and eviction, active expiry, and snapshot passes produce spans.
    /// </summary>
    public static class TelemetrySuite
    {
        private const string Suite = "Telemetry";
        private static readonly TimeSpan _Wait = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            string? durable = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Case("T-TEL-01", "pepperx.memory.used_bytes (By) covers every registered store", null, async ct =>
                {
                    await WithStoreAsync(64L * 1024 * 1024, "noeviction", async (store, engine, ctx, capture) =>
                    {
                        await RunAsync(engine, ctx, ct, "SET", "k", new string('x', 10000));
                        double used = capture.Observe("pepperx.memory.used_bytes") ?? -1;
                        Check.True(used >= store.Accountant.UsedBytes && store.Accountant.UsedBytes > 10000, "used includes this store");
                        Check.Equal("By", capture.Instrument("pepperx.memory.used_bytes")!.Unit, "unit");
                    });
                }),
                Case("T-TEL-02", "pepperx.memory.limit_bytes (By) sums the limits", null, async ct =>
                {
                    await WithStoreAsync(64L * 1024 * 1024, "noeviction", (store, engine, ctx, capture) =>
                    {
                        Check.True((capture.Observe("pepperx.memory.limit_bytes") ?? 0) >= 64L * 1024 * 1024, "limit included");
                        Check.Equal("By", capture.Instrument("pepperx.memory.limit_bytes")!.Unit, "unit");
                        return Task.CompletedTask;
                    });
                }),
                Case("T-TEL-03", "pepperx.memory.rss_bytes (By) reports the working set while a store is registered", null, async ct =>
                {
                    await WithStoreAsync(64L * 1024 * 1024, "noeviction", (store, engine, ctx, capture) =>
                    {
                        Check.True((capture.Observe("pepperx.memory.rss_bytes") ?? 0) > 0, "rss");
                        Check.Equal("By", capture.Instrument("pepperx.memory.rss_bytes")!.Unit, "unit");
                        return Task.CompletedTask;
                    });
                }),
                Case("T-TEL-04", "pepperx.memory.keys ({key}) by pepperx.container and pepperx.value_type", null, async ct =>
                {
                    await WithStoreAsync(64L * 1024 * 1024, "noeviction", async (store, engine, ctx, capture) =>
                    {
                        await RunAsync(engine, ctx, ct, "HSET", "h1", "f", "v");
                        await RunAsync(engine, ctx, ct, "HSET", "h2", "f", "v");
                        await RunAsync(engine, ctx, ct, "ZADD", "z", "1", "m");
                        string container = ctx.Container.Name;
                        Check.Equal(2.0, capture.Observe("pepperx.memory.keys", "pepperx.container", container, "pepperx.value_type", "hash"), "hashes");
                        Check.Equal(1.0, capture.Observe("pepperx.memory.keys", "pepperx.container", container, "pepperx.value_type", "sortedset"), "sorted sets");
                        await RunAsync(engine, ctx, ct, "DEL", "h1");
                        Check.Equal(1.0, capture.Observe("pepperx.memory.keys", "pepperx.container", container, "pepperx.value_type", "hash"), "a delete is counted");
                        Check.Equal("{key}", capture.Instrument("pepperx.memory.keys")!.Unit, "unit");
                    });
                }),
                Case("T-TEL-05", "pepperx.memory.evictions ({key}) by pepperx.eviction_policy", null, async ct =>
                {
                    await WithStoreAsync(MemoryTestHelper.SixteenMiB, "allkeys-random", async (store, engine, ctx, capture) =>
                    {
                        string mb = new string('e', 1024 * 1024);
                        for (int i = 0; i < 24; i++) await RunAsync(engine, ctx, ct, "SET", "k" + i, mb);
                        Check.True(capture.Sum("pepperx.memory.evictions", "pepperx.eviction_policy", "allkeys-random") >= 1, "evictions counted by policy");
                    });
                }),
                Case("T-TEL-06", "pepperx.memory.evicted_bytes (By) by pepperx.eviction_policy", null, async ct =>
                {
                    await WithStoreAsync(MemoryTestHelper.SixteenMiB, "allkeys-lru", async (store, engine, ctx, capture) =>
                    {
                        string mb = new string('e', 1024 * 1024);
                        for (int i = 0; i < 24; i++) await RunAsync(engine, ctx, ct, "SET", "k" + i, mb);
                        Check.True(capture.Sum("pepperx.memory.evicted_bytes", "pepperx.eviction_policy", "allkeys-lru") >= 1024 * 1024, "bytes counted");
                        Check.Equal("By", capture.Instrument("pepperx.memory.evicted_bytes")!.Unit, "unit");
                    });
                }),
                Case("T-TEL-07", "pepperx.memory.oom_rejections ({write}) counts refused writes", null, async ct =>
                {
                    await WithStoreAsync(MemoryTestHelper.SixteenMiB, "noeviction", async (store, engine, ctx, capture) =>
                    {
                        string mb = new string('o', 1024 * 1024);
                        bool refused = false;
                        for (int i = 0; i < 24 && !refused; i++)
                        {
                            refused = await FailsAsync(engine, ctx, ct, "SET", "k" + i, mb);
                        }
                        Check.True(refused, "a write was refused");
                        Check.True(capture.Sum("pepperx.memory.oom_rejections") >= 1, "counted");
                        Check.Equal("{write}", capture.Instrument("pepperx.memory.oom_rejections")!.Unit, "unit");
                    });
                }),
                Case("T-TEL-08", "pepperx.memory.keyspace.hits ({lookup}) counts found keys", null, async ct =>
                {
                    await WithStoreAsync(64L * 1024 * 1024, "noeviction", async (store, engine, ctx, capture) =>
                    {
                        await RunAsync(engine, ctx, ct, "SET", "k", "v");
                        double before = capture.Observe("pepperx.memory.keyspace.hits") ?? 0;
                        for (int i = 0; i < 3; i++) await RunAsync(engine, ctx, ct, "GET", "k");
                        Check.True((capture.Observe("pepperx.memory.keyspace.hits") ?? 0) - before >= 3, "three hits");
                    });
                }),
                Case("T-TEL-09", "pepperx.memory.keyspace.misses ({lookup}) counts missing keys", null, async ct =>
                {
                    await WithStoreAsync(64L * 1024 * 1024, "noeviction", async (store, engine, ctx, capture) =>
                    {
                        double before = capture.Observe("pepperx.memory.keyspace.misses") ?? 0;
                        for (int i = 0; i < 2; i++) await RunAsync(engine, ctx, ct, "GET", "absent" + i);
                        Check.True((capture.Observe("pepperx.memory.keyspace.misses") ?? 0) - before >= 2, "two misses");
                        Check.Equal("{lookup}", capture.Instrument("pepperx.memory.keyspace.misses")!.Unit, "unit");
                    });
                }),
                Case("T-TEL-10", "pepperx.memory.expired_keys ({key}) and expired_fields ({field})", null, async ct =>
                {
                    await WithStoreAsync(64L * 1024 * 1024, "noeviction", async (store, engine, ctx, capture) =>
                    {
                        double before = capture.Observe("pepperx.memory.expired_keys") ?? 0;
                        await RunAsync(engine, ctx, ct, "SET", "e", "v", "PX", "20");
                        await TestWait.UntilUtcAsync(DateTime.UtcNow.AddMilliseconds(60), ct);
                        await RunAsync(engine, ctx, ct, "GET", "e");
                        Check.True((capture.Observe("pepperx.memory.expired_keys") ?? 0) - before >= 1, "lazy expiry counted");
                        Check.True(capture.Observe("pepperx.memory.expired_fields").HasValue, "expired_fields published");
                        Check.Equal("{field}", capture.Instrument("pepperx.memory.expired_fields")!.Unit, "unit");
                    });
                }),
                Case("T-TEL-11", "pepperx.datatype.operations by family, command, and status", null, async ct =>
                {
                    await WithStoreAsync(64L * 1024 * 1024, "noeviction", async (store, engine, ctx, capture) =>
                    {
                        await RunAsync(engine, ctx, ct, "HSET", "h", "f", "v");
                        Check.True(await FailsAsync(engine, ctx, ct, "LPUSH", "h", "x"), "WRONGTYPE");
                        string hash = DataTypeTelemetry.FamilyName(DataTypeFamilyEnum.Hash);
                        Check.True(capture.Sum("pepperx.datatype.operations", "pepperx.datatype.family", hash, "pepperx.command", "hset", "pepperx.status", "ok") >= 1, "ok hset");
                        Check.True(capture.Sum("pepperx.datatype.operations", "pepperx.command", "lpush", "pepperx.status", "error") >= 1, "error lpush");
                        Check.Equal("{operation}", capture.Instrument("pepperx.datatype.operations")!.Unit, "unit");
                    });
                }),
                Case("T-TEL-12", "pepperx.datatype.operation.duration (s) is a histogram with the same attributes", null, async ct =>
                {
                    await WithStoreAsync(64L * 1024 * 1024, "noeviction", async (store, engine, ctx, capture) =>
                    {
                        await RunAsync(engine, ctx, ct, "ZADD", "z", "1", "m");
                        TelemetryMeasurement m = capture.Of("pepperx.datatype.operation.duration").Last(x => x.Matches(new string[] { "pepperx.command", "zadd" }));
                        Check.True(m.Value >= 0, "a duration");
                        Check.Equal(DataTypeTelemetry.FamilyName(DataTypeFamilyEnum.SortedSet), m.Tags["pepperx.datatype.family"], "family");
                        Check.Equal("s", m.Unit, "unit");
                        Check.True(capture.Instrument("pepperx.datatype.operation.duration") is System.Diagnostics.Metrics.Histogram<double>, "histogram");
                    });
                }),
                Case("T-TEL-13", "pepperx.keyspace.keys ({key}) by value type, in each mode", durable, async ct =>
                {
                    using (TelemetryCapture capture = new TelemetryCapture())
                    {
                        foreach (TestTargetEnum target in TestTarget.All)
                        {
                            RestTestServer server = await SharedServer.GetAsync(target, ct);
                            string c = DbTest.NewContainerName();
                            await server.Client.PutAsync("/v1.0/containers", new StringContent("{\"Name\":\"" + c + "\"}", Encoding.UTF8, "application/json"), ct);
                            try
                            {
                                await server.Client.PostAsync("/v1.0/containers/" + c + "/command", new StringContent("{\"Key\":\"t\",\"Command\":\"XADD\",\"Arguments\":[\"*\",\"f\",\"v\"]}", Encoding.UTF8, "application/json"), ct);
                                // Durable counts are refreshed by the stats endpoint and the monitor; ask for them now.
                                await server.Client.GetAsync("/v1.0/admin/stats", ct);
                                Check.True((capture.Observe("pepperx.keyspace.keys", "pepperx.value_type", "stream") ?? 0) >= 1, target + ": a stream counted");
                            }
                            finally
                            {
                                await server.Client.DeleteAsync("/v1.0/containers/" + c + "?force=true", ct);
                            }
                        }
                        Check.Equal("{key}", capture.Instrument("pepperx.keyspace.keys")!.Unit, "unit");
                    }
                }),
                Case("T-TEL-14", "pepperx.resp.transactions by outcome, with a Durable datatype.exec span", durable, async ct =>
                {
                    using (TelemetryCapture capture = new TelemetryCapture())
                    {
                        foreach (TestTargetEnum target in TestTarget.All)
                        {
                            RestTestServer server = await SharedServer.GetAsync(target, ct);
                            string c = DbTest.NewContainerName();
                            await server.Client.PutAsync("/v1.0/containers", new StringContent("{\"Name\":\"" + c + "\"}", Encoding.UTF8, "application/json"), ct);
                            try
                            {
                                await PostAsync(server, "/v1.0/containers/" + c + "/command", "{\"Key\":\"h\",\"Command\":\"HSET\",\"Arguments\":[\"f\",\"v\"]}", ct);
                                double executed = capture.Sum("pepperx.resp.transactions", "pepperx.outcome", "executed");
                                double aborted = capture.Sum("pepperx.resp.transactions", "pepperx.outcome", "watch_aborted");
                                await PostAsync(server, "/v1.0/containers/" + c + "/transaction", "{\"Commands\":[{\"Key\":\"n\",\"Command\":\"INCR\"}]}", ct);
                                await PostAsync(server, "/v1.0/containers/" + c + "/transaction", "{\"Watch\":[{\"Key\":\"n\",\"Version\":0}],\"Commands\":[{\"Key\":\"n\",\"Command\":\"INCR\"}]}", ct);
                                Check.True(capture.Sum("pepperx.resp.transactions", "pepperx.outcome", "executed") > executed, target + ": executed");
                                Check.True(capture.Sum("pepperx.resp.transactions", "pepperx.outcome", "watch_aborted") > aborted, target + ": watch aborted");
                            }
                            finally
                            {
                                await server.Client.DeleteAsync("/v1.0/containers/" + c + "?force=true", ct);
                            }
                        }
                        Check.True(capture.Spans.Any(s => s.OperationName == "datatype.exec"), "a Durable datatype.exec span");
                        Check.True(capture.Spans.Any(s => s.OperationName == "datatype.transaction"), "a Durable datatype.transaction span");
                        Check.Equal("{transaction}", capture.Instrument("pepperx.resp.transactions")!.Unit, "unit");
                    }
                }),
                Case("T-TEL-15", "pepperx.resp.pubsub.messages and .subscribers by pepperx.pubsub.kind (recording helpers for M12)", null, ct =>
                {
                    using (TelemetryCapture capture = new TelemetryCapture())
                    {
                        DataTypeTelemetry.RecordPubSubMessage("channel");
                        DataTypeTelemetry.PubSubSubscribersChanged("pattern", 1);
                        DataTypeTelemetry.PubSubSubscribersChanged("pattern", -1);
                        Check.Equal(1.0, capture.Sum("pepperx.resp.pubsub.messages", "pepperx.pubsub.kind", "channel"), "message");
                        Check.Equal(0.0, capture.Sum("pepperx.resp.pubsub.subscribers", "pepperx.pubsub.kind", "pattern"), "subscribe and unsubscribe");
                        Check.Equal("{message}", capture.Instrument("pepperx.resp.pubsub.messages")!.Unit, "unit");
                        Check.Equal("{subscriber}", capture.Instrument("pepperx.resp.pubsub.subscribers")!.Unit, "unit");
                    }
                    return Task.CompletedTask;
                }),
                Case("T-TEL-16", "pepperx.resp.blocked_clients ({client}) (recording helper for M12)", null, ct =>
                {
                    using (TelemetryCapture capture = new TelemetryCapture())
                    {
                        DataTypeTelemetry.BlockedClientsChanged(2);
                        DataTypeTelemetry.BlockedClientsChanged(-2);
                        Check.Equal(0.0, capture.Sum("pepperx.resp.blocked_clients"), "balanced");
                        Check.Equal(2, capture.Of("pepperx.resp.blocked_clients").Count, "two changes");
                        Check.Equal("{client}", capture.Instrument("pepperx.resp.blocked_clients")!.Unit, "unit");
                    }
                    return Task.CompletedTask;
                }),
                Case("T-TEL-17", "pepperx.snapshot.writes ({snapshot}) by outcome on a Durable node", durable, async ct =>
                {
                    RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Durable, ct);
                    using (TelemetryCapture capture = new TelemetryCapture())
                    {
                        double before = capture.Observe("pepperx.snapshot.writes", "pepperx.outcome", "written") ?? 0;
                        string c = DbTest.NewContainerName();
                        await server.Client.PutAsync("/v1.0/containers", new StringContent("{\"Name\":\"" + c + "\"}", Encoding.UTF8, "application/json"), ct);
                        try
                        {
                            await PostAsync(server, "/v1.0/containers/" + c + "/command", "{\"Key\":\"h\",\"Command\":\"HSET\",\"Arguments\":[\"f\",\"v\"]}", ct);
                            bool written = await TestWait.UntilAsync(() => (capture.Observe("pepperx.snapshot.writes", "pepperx.outcome", "written") ?? 0) > before, ct, _Wait);
                            Check.True(written, "a snapshot written");
                            foreach (string outcome in new string[] { "skipped", "superseded", "failed" }) Check.True(capture.Observe("pepperx.snapshot.writes", "pepperx.outcome", outcome).HasValue, outcome + " published");
                            Check.Equal("{snapshot}", capture.Instrument("pepperx.snapshot.writes")!.Unit, "unit");
                        }
                        finally
                        {
                            await server.Client.DeleteAsync("/v1.0/containers/" + c + "?force=true", ct);
                        }
                    }
                }),
                Case("T-TEL-18", "pepperx.snapshot.lag_seconds (s) and .dirty ({value}) on a Durable node", durable, async ct =>
                {
                    await SharedServer.GetAsync(TestTargetEnum.Durable, ct);
                    using (TelemetryCapture capture = new TelemetryCapture())
                    {
                        Check.True((capture.Observe("pepperx.snapshot.lag_seconds") ?? -1) >= 0, "lag published");
                        Check.True((capture.Observe("pepperx.snapshot.dirty") ?? -1) >= 0, "dirty published");
                        Check.Equal("s", capture.Instrument("pepperx.snapshot.lag_seconds")!.Unit, "unit");
                        Check.Equal("{value}", capture.Instrument("pepperx.snapshot.dirty")!.Unit, "unit");
                    }
                }),
                Case("T-TEL-19", "pepperx.server.mode ({node}) is 1 per running server, tagged pepperx.mode", durable, async ct =>
                {
                    await SharedServer.GetAsync(TestTargetEnum.Durable, ct);
                    await SharedServer.GetAsync(TestTargetEnum.Memory, ct);
                    using (TelemetryCapture capture = new TelemetryCapture())
                    {
                        Check.True((capture.Observe("pepperx.server.mode", "pepperx.mode", "Durable") ?? 0) >= 1, "Durable");
                        Check.True((capture.Observe("pepperx.server.mode", "pepperx.mode", "Memory") ?? 0) >= 1, "Memory");
                        Check.Equal("{node}", capture.Instrument("pepperx.server.mode")!.Unit, "unit");
                    }
                }),
                Case("T-TEL-20", "Backup instruments: pepperx.backup.operations, duration, bytes, and count", durable, async ct =>
                {
                    RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Durable, ct);
                    using (TelemetryCapture capture = new TelemetryCapture())
                    {
                        string c = DbTest.NewContainerName();
                        await server.Client.PutAsync("/v1.0/containers", new StringContent("{\"Name\":\"" + c + "\"}", Encoding.UTF8, "application/json"), ct);
                        string? backupId = null;
                        try
                        {
                            await server.Client.PutAsync("/v1.0/containers/" + c + "/object?key=a", new StringContent("payload"), ct);
                            JsonElement backup = await PostAsync(server, "/v1.0/backups", "{\"Container\":\"" + c + "\"}", ct);
                            backupId = backup.GetProperty("Id").GetString();
                            Check.True(capture.Sum("pepperx.backup.operations", "pepperx.operation", "create") >= 1, "operation counted");
                            Check.True(capture.Of("pepperx.backup.duration").Any(m => m.Matches(new string[] { "pepperx.operation", "create" })), "duration recorded");
                            Check.True(capture.Observe("pepperx.backup.count").HasValue, "count published");
                            Check.Equal("s", capture.Instrument("pepperx.backup.duration")!.Unit, "unit");
                        }
                        finally
                        {
                            if (backupId != null) await server.Client.DeleteAsync("/v1.0/backups/" + backupId, ct);
                            await server.Client.DeleteAsync("/v1.0/containers/" + c + "?force=true", ct);
                        }
                    }
                }),
                Case("T-TEL-38", "Snapshot instruments: captures with kind and stall, rollback, clone progress and duration, gauges, and spans", durable, async ct =>
                {
                    RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Durable, ct);
                    using (TelemetryCapture capture = new TelemetryCapture())
                    {
                        string c = DbTest.NewContainerName();
                        string copy = DbTest.NewContainerName();
                        await server.Client.PutAsync("/v1.0/containers", new StringContent("{\"Name\":\"" + c + "\"}", Encoding.UTF8, "application/json"), ct);
                        try
                        {
                            for (int i = 0; i < 3; i++) await server.Client.PutAsync("/v1.0/containers/" + c + "/object?key=k" + i, new StringContent("payload" + i), ct);
                            await PostAsync(server, "/v1.0/containers/" + c + "/snapshots", "{\"Name\":\"tel\"}", ct);
                            Check.True(capture.Sum("pepperx.container_snapshot.operations", "pepperx.operation", "capture", "pepperx.kind", "manual", "pepperx.status", "ok") >= 1, "a manual capture counted");
                            Check.True(capture.Of("pepperx.container_snapshot.capture.duration").Any(m => m.Matches(new string[] { "pepperx.kind", "manual" })), "capture duration recorded");
                            Check.True(capture.Of("pepperx.container_snapshot.capture.stall").Any(m => m.Matches(new string[] { "pepperx.kind", "manual" })), "fence stall recorded");
                            Check.Equal("s", capture.Instrument("pepperx.container_snapshot.capture.stall")!.Unit, "stall unit");
                            Check.True((capture.Observe("pepperx.container_snapshot.capture.stall_limit") ?? 0) > 0, "stall limit published");
                            Check.True(await capture.WaitForSpanAsync("pepperx.container_snapshot.capture", _Wait, ct) != null, "capture span");

                            await PostAsync(server, "/v1.0/containers/" + c + "/snapshots/tel/rollback", "{}", ct);
                            Check.True(capture.Sum("pepperx.container_snapshot.operations", "pepperx.operation", "rollback", "pepperx.status", "ok") >= 1, "rollback counted");
                            Check.True(capture.Sum("pepperx.container_snapshot.operations", "pepperx.operation", "capture", "pepperx.kind", "safety") >= 1, "the safety snapshot counted as a capture of its kind");
                            Check.True(capture.Of("pepperx.container_snapshot.operation.duration").Any(m => m.Matches(new string[] { "pepperx.operation", "rollback" })), "rollback duration");

                            await PostAsync(server, "/v1.0/containers/" + c + "/snapshots/tel/clone", "{\"Name\":\"" + copy + "\",\"Wait\":true}", ct);
                            Check.True(capture.Sum("pepperx.container_snapshot.operations", "pepperx.operation", "clone", "pepperx.status", "ok") >= 1, "clone counted");
                            Check.True(capture.Sum("pepperx.clone.copied_objects") >= 3, "copied objects counted");
                            Check.True(capture.Sum("pepperx.clone.copied_bytes") > 0, "copied bytes counted");
                            Check.True(capture.Observe("pepperx.clone.copying").HasValue, "copying gauge published");
                            Check.True(capture.Observe("pepperx.clone.oldest_copying_age").HasValue, "oldest copy gauge published");
                            Check.True(await capture.WaitForSpanAsync("pepperx.container_snapshot.clone", _Wait, ct) != null, "clone span");
                            Check.True(capture.Observe("pepperx.container_snapshot.count").HasValue, "count gauge registered");
                        }
                        finally
                        {
                            await server.Client.DeleteAsync("/v1.0/containers/" + copy + "?force=true", ct);
                            await server.Client.DeleteAsync("/v1.0/containers/" + c + "?force=true", ct);
                        }
                    }
                }),
                Case("T-TEL-21", "pepperx.mode reaches an OTLP export for a Durable node", null, async ct =>
                {
                    using (OtlpHttpLogReceiver receiver = new OtlpHttpLogReceiver())
                    using (LoggingModule logging = new LoggingModule())
                    {
                        logging.Settings.EnableConsole = false;
                        TelemetrySettings settings = new TelemetrySettings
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
                        TelemetryModule telemetry = TelemetryModule.Start(settings, "tel21", logging, ServerModeEnum.Durable);
                        try
                        {
                            logging.Info("tel21 resource probe");
                        }
                        finally
                        {
                            telemetry.Dispose();
                        }
                        Check.True(await receiver.WaitForAsync(r => r.Body.Contains("tel21 resource probe", StringComparison.Ordinal), _Wait, ct), "exported");
                        ReceivedLogRecord record = receiver.Records.First(r => r.Body.Contains("tel21 resource probe", StringComparison.Ordinal));
                        string? mode;
                        record.Resource.TryGetValue("pepperx.mode", out mode);
                        Check.Equal("Durable", mode, "pepperx.mode");
                    }
                }),
                Case("T-TEL-22", "Memory-mode commands start no span of their own", null, async ct =>
                {
                    await WithStoreAsync(64L * 1024 * 1024, "noeviction", async (store, engine, ctx, capture) =>
                    {
                        for (int i = 0; i < 50; i++) await RunAsync(engine, ctx, ct, "HSET", "h", "f" + i, "v");
                        await RunAsync(engine, ctx, ct, "HGETALL", "h");
                        List<string> names = capture.Spans.Select(s => s.OperationName).Distinct().ToList();
                        Check.False(names.Any(n => n.StartsWith("datatype.", StringComparison.Ordinal) || n.Contains("command", StringComparison.OrdinalIgnoreCase)), "no command spans: " + String.Join(", ", names));
                        Check.True(capture.Sum("pepperx.datatype.operations", "pepperx.command", "hset") >= 50, "metrics still recorded");
                    });
                }),
                Case("T-TEL-23", "An eviction pass produces a memory.eviction span", null, async ct =>
                {
                    await WithStoreAsync(MemoryTestHelper.SixteenMiB, "allkeys-lru", async (store, engine, ctx, capture) =>
                    {
                        string mb = new string('s', 1024 * 1024);
                        for (int i = 0; i < 24; i++) await RunAsync(engine, ctx, ct, "SET", "k" + i, mb);
                        Activity? span = await capture.WaitForSpanAsync("memory.eviction", _Wait, ct);
                        Check.True(span != null, "span");
                        Check.Equal("allkeys-lru", span!.GetTagItem("pepperx.eviction_policy") as string, "policy tag");
                        Check.True(span.GetTagItem("pepperx.evicted") != null, "evicted tag");
                    });
                }),
                Case("T-TEL-24", "An active expiry pass that expires keys produces a memory.active_expiry span", null, async ct =>
                {
                    await WithStoreAsync(64L * 1024 * 1024, "noeviction", async (store, engine, ctx, capture) =>
                    {
                        for (int i = 0; i < 20; i++) await RunAsync(engine, ctx, ct, "SET", "e" + i, "v", "PX", "10");
                        await TestWait.UntilUtcAsync(DateTime.UtcNow.AddMilliseconds(50), ct);
                        using (MemoryActiveExpiry expiry = new MemoryActiveExpiry(store))
                        {
                            MemoryActiveExpiryResult result = expiry.RunPass();
                            Check.True(result.Expired > 0, "the pass expired keys");
                        }
                        Activity? span = await capture.WaitForSpanAsync("memory.active_expiry", _Wait, ct);
                        Check.True(span != null, "span");
                        Check.True(Convert.ToInt64(span!.GetTagItem("pepperx.expired_keys")) > 0, "expired tag");
                        Check.True(span.Duration >= TimeSpan.Zero, "retroactive span has a duration");
                    });
                }),
                Case("T-TEL-25", "A Durable snapshot pass produces a snapshot.pass span", durable, async ct =>
                {
                    RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Durable, ct);
                    using (TelemetryCapture capture = new TelemetryCapture())
                    {
                        string c = DbTest.NewContainerName();
                        await server.Client.PutAsync("/v1.0/containers", new StringContent("{\"Name\":\"" + c + "\"}", Encoding.UTF8, "application/json"), ct);
                        try
                        {
                            await PostAsync(server, "/v1.0/containers/" + c + "/command", "{\"Key\":\"l\",\"Command\":\"RPUSH\",\"Arguments\":[\"a\",\"b\"]}", ct);
                            Activity? span = await capture.WaitForSpanAsync("snapshot.pass", _Wait, ct);
                            Check.True(span != null, "span");
                            Check.True(Convert.ToInt64(span!.GetTagItem("pepperx.snapshots_written")) >= 1, "written tag");
                        }
                        finally
                        {
                            await server.Client.DeleteAsync("/v1.0/containers/" + c + "?force=true", ct);
                        }
                    }
                })
,
                Case("T-TEL-26", "Eviction pressure and OOM refusals log at most once per interval (M15-05, beyond the catalog)", null, async ct =>
                {
                    await WithStoreAsync(MemoryTestHelper.SixteenMiB, "allkeys-lru", async (store, engine, ctx, capture) =>
                    {
                        using (LoggingModule logging = new LoggingModule())
                        using (PepperX.Core.Services.TelemetryMonitorService monitor = new PepperX.Core.Services.TelemetryMonitorService(store, null, logging))
                        {
                            logging.Settings.EnableConsole = false;
                            monitor.LogInterval = TimeSpan.FromHours(1);
                            string mb = new string('p', 1024 * 1024);
                            for (int i = 0; i < 20; i++) await RunAsync(engine, ctx, ct, "SET", "a" + i, mb);
                            await monitor.CheckAsync(ct);
                            for (int i = 0; i < 20; i++) await RunAsync(engine, ctx, ct, "SET", "b" + i, mb);
                            await monitor.CheckAsync(ct);
                            Check.Equal(1L, monitor.EvictionWarnings, "one eviction warning within the interval");

                            store.ApplySettings(new MemoryStorageSettings { MaxMemoryBytes = MemoryTestHelper.SixteenMiB, EvictionPolicy = "noeviction" });
                            for (int i = 0; i < 3; i++) await FailsAsync(engine, ctx, ct, "SET", "huge" + i, new string('q', 20 * 1024 * 1024));
                            await monitor.CheckAsync(ct);
                            await FailsAsync(engine, ctx, ct, "SET", "huge9", new string('q', 20 * 1024 * 1024));
                            await monitor.CheckAsync(ct);
                            Check.Equal(1L, monitor.OomWarnings, "one OOM warning within the interval");
                        }
                    });
                }),
                Case("T-TEL-27", "pepperx.search.queries ({query}) and pepperx.search.query.duration (s) by command and status, in each mode", durable, async ct =>
                {
                    using (TelemetryCapture capture = new TelemetryCapture())
                    {
                        foreach (TestTargetEnum target in TestTarget.All)
                        {
                            await WithSearchContainerAsync(target, ct, async (server, c) =>
                            {
                                string path = "/v1.0/containers/" + c + "/command";
                                double search = capture.Sum("pepperx.search.queries", "pepperx.command", SearchTelemetry.CommandSearch, "pepperx.status", "ok");
                                double aggregate = capture.Sum("pepperx.search.queries", "pepperx.command", SearchTelemetry.CommandAggregate, "pepperx.status", "ok");
                                double cursor = capture.Sum("pepperx.search.queries", "pepperx.command", SearchTelemetry.CommandCursor, "pepperx.status", "ok");
                                double profile = capture.Sum("pepperx.search.queries", "pepperx.command", SearchTelemetry.CommandProfile, "pepperx.status", "ok");
                                double failed = capture.Sum("pepperx.search.queries", "pepperx.command", SearchTelemetry.CommandSearch, "pepperx.status", "error");
                                await PostAsync(server, path, "{\"Command\":\"FT.SEARCH\",\"Arguments\":[\"tel\",\"red\"]}", ct);
                                JsonElement agg = await PostAsync(server, path, "{\"Command\":\"FT.AGGREGATE\",\"Arguments\":[\"tel\",\"*\",\"LOAD\",\"1\",\"@n\",\"WITHCURSOR\",\"COUNT\",\"1\"]}", ct);
                                string cursorId = agg.GetProperty("Reply")[1].ToString();
                                await PostAsync(server, path, "{\"Command\":\"FT.CURSOR\",\"Arguments\":[\"READ\",\"tel\",\"" + cursorId + "\"]}", ct);
                                await PostAsync(server, path, "{\"Command\":\"FT.PROFILE\",\"Arguments\":[\"tel\",\"SEARCH\",\"QUERY\",\"red\"]}", ct);
                                HttpResponseMessage missing = await server.Client.PostAsync(path, new StringContent("{\"Command\":\"FT.SEARCH\",\"Arguments\":[\"nosuch\",\"*\"]}", Encoding.UTF8, "application/json"), ct);
                                Check.True((int)missing.StatusCode >= 400, target + ": a search of a missing index fails");
                                Check.Equal(search + 1, capture.Sum("pepperx.search.queries", "pepperx.command", SearchTelemetry.CommandSearch, "pepperx.status", "ok"), target + ": ft.search ok");
                                Check.Equal(aggregate + 1, capture.Sum("pepperx.search.queries", "pepperx.command", SearchTelemetry.CommandAggregate, "pepperx.status", "ok"), target + ": ft.aggregate ok");
                                Check.Equal(cursor + 1, capture.Sum("pepperx.search.queries", "pepperx.command", SearchTelemetry.CommandCursor, "pepperx.status", "ok"), target + ": ft.cursor ok");
                                Check.Equal(profile + 1, capture.Sum("pepperx.search.queries", "pepperx.command", SearchTelemetry.CommandProfile, "pepperx.status", "ok"), target + ": ft.profile ok (its inner search is not counted again)");
                                Check.Equal(failed + 1, capture.Sum("pepperx.search.queries", "pepperx.command", SearchTelemetry.CommandSearch, "pepperx.status", "error"), target + ": ft.search error");
                                TelemetryMeasurement m = capture.Of("pepperx.search.query.duration").Last(x => x.Matches(new string[] { "pepperx.command", SearchTelemetry.CommandAggregate }));
                                Check.True(m.Value >= 0, target + ": a duration");
                                Check.Equal("ok", m.Tags["pepperx.status"], target + ": status tag");
                            });
                        }
                        Check.Equal("{query}", capture.Instrument("pepperx.search.queries")!.Unit, "unit");
                        Check.Equal("s", capture.Instrument("pepperx.search.query.duration")!.Unit, "unit");
                        Check.True(capture.Instrument("pepperx.search.query.duration") is System.Diagnostics.Metrics.Histogram<double>, "histogram");
                    }
                }),
                Case("T-TEL-28", "pepperx.search.indexing ({document}) counts indexed documents and refused ones, in each mode", durable, async ct =>
                {
                    using (TelemetryCapture capture = new TelemetryCapture())
                    {
                        foreach (TestTargetEnum target in TestTarget.All)
                        {
                            double ok = capture.Sum("pepperx.search.indexing", "pepperx.status", "ok");
                            double refused = capture.Sum("pepperx.search.indexing", "pepperx.status", "error");
                            await WithSearchContainerAsync(target, ct, async (server, c) =>
                            {
                                string path = "/v1.0/containers/" + c + "/command";
                                await PostAsync(server, path, "{\"Key\":\"tel:bad\",\"Command\":\"HSET\",\"Arguments\":[\"t\",\"x\",\"n\",\"not-a-number\"]}", ct);
                                // Durable nodes apply committed changes before a query; a search makes sure this node has.
                                await PostAsync(server, path, "{\"Command\":\"FT.SEARCH\",\"Arguments\":[\"tel\",\"*\"]}", ct);
                                bool counted = await TestWait.UntilAsync(() => capture.Sum("pepperx.search.indexing", "pepperx.status", "ok") >= ok + 2, ct, _Wait);
                                Check.True(counted, target + ": the two documents counted");
                                bool failed = await TestWait.UntilAsync(() => capture.Sum("pepperx.search.indexing", "pepperx.status", "error") >= refused + 1, ct, _Wait);
                                Check.True(failed, target + ": the refused document counted as error");
                            });
                        }
                        Check.Equal("{document}", capture.Instrument("pepperx.search.indexing")!.Unit, "unit");
                    }
                }),
                Case("T-TEL-29", "pepperx.search.indexes ({index}) follows FT.CREATE and FT.DROPINDEX, in each mode", durable, async ct =>
                {
                    using (TelemetryCapture capture = new TelemetryCapture())
                    {
                        foreach (TestTargetEnum target in TestTarget.All)
                        {
                            RestTestServer server = await SharedServer.GetAsync(target, ct);
                            // Durable counts are refreshed by the stats endpoint and the monitor; ask for them now.
                            await server.Client.GetAsync("/v1.0/admin/stats", ct);
                            double before = capture.Observe("pepperx.search.indexes") ?? 0;
                            double created = 0;
                            await WithSearchContainerAsync(target, ct, async (s, c) =>
                            {
                                await s.Client.GetAsync("/v1.0/admin/stats", ct);
                                created = capture.Observe("pepperx.search.indexes") ?? 0;
                                Check.True(created >= before + 1, target + ": FT.CREATE counted (" + before + " then " + created + ")");
                            });
                            await server.Client.GetAsync("/v1.0/admin/stats", ct);
                            double dropped = capture.Observe("pepperx.search.indexes") ?? 0;
                            Check.True(dropped <= created - 1, target + ": FT.DROPINDEX counted (" + created + " then " + dropped + ")");
                        }
                        Check.Equal("{index}", capture.Instrument("pepperx.search.indexes")!.Unit, "unit");
                    }
                }),

                Case("T-TEL-30", "Every second-valued histogram advises second-scale buckets (not the SDK's millisecond defaults)", null, ct =>
                {
                    foreach (Type type in new[] { typeof(PepperXTelemetry), typeof(DataTypeTelemetry), typeof(SearchTelemetry), typeof(BackupTelemetry) })
                        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(type.TypeHandle);

                    using (TelemetryCapture capture = new TelemetryCapture())
                    {
                        string[] names = new[]
                        {
                            "pepperx.http.server.request.duration", "pepperx.resp.command.duration", "pepperx.datatype.operation.duration",
                            "pepperx.search.query.duration", "pepperx.backup.duration", "pepperx.storage.operation.duration"
                        };
                        foreach (string name in names)
                        {
                            System.Diagnostics.Metrics.Histogram<double>? histogram = capture.Instrument(name) as System.Diagnostics.Metrics.Histogram<double>;
                            Check.True(histogram != null, name + " is a double histogram");
                            Check.Equal("s", histogram!.Unit, name + " unit");
                            IReadOnlyList<double>? bounds = histogram.Advice?.HistogramBucketBoundaries;
                            Check.True(bounds != null && bounds.Count > 0, name + " has bucket advice");
                            Check.True(bounds![0] <= 0.001, name + " resolves a millisecond (first bound " + bounds[0] + ")");
                            Check.True(bounds.Contains(1) && bounds.Contains(10), name + " has 1 s and 10 s bounds");
                        }
                    }
                    return Task.CompletedTask;
                }),
                Case("T-TEL-31", "pepperx.analytics.flushes counts flushes by outcome", null, async ct =>
                {
                    await using (RestTestServer server = await AnalyticsTestApi.StartAsync(TestTargetEnum.Memory, null, ct))
                    using (TelemetryCapture capture = new TelemetryCapture())
                    {
                        for (int i = 0; i < 3; i++) await server.Server.Analytics!.Flush.FlushNowAsync(ct);
                        Check.True(capture.Sum("pepperx.analytics.flushes", "pepperx.outcome", "ok") >= 3, "three ok flushes");
                        Check.Equal(0.0, capture.Sum("pepperx.analytics.flushes", "pepperx.outcome", "error"), "no failed flush");
                    }
                }),
                Case("T-TEL-32", "pepperx.analytics.flush.duration (s) with second-scale bucket advice", null, async ct =>
                {
                    await using (RestTestServer server = await AnalyticsTestApi.StartAsync(TestTargetEnum.Memory, null, ct))
                    using (TelemetryCapture capture = new TelemetryCapture())
                    {
                        await server.Server.Analytics!.Flush.FlushNowAsync(ct);
                        System.Diagnostics.Metrics.Histogram<double>? histogram = capture.Instrument("pepperx.analytics.flush.duration") as System.Diagnostics.Metrics.Histogram<double>;
                        Check.True(histogram != null, "double histogram");
                        Check.Equal("s", histogram!.Unit, "unit");
                        Check.True(histogram.Advice?.HistogramBucketBoundaries != null, "bucket advice");
                        List<TelemetryMeasurement> m = capture.Of("pepperx.analytics.flush.duration");
                        Check.True(m.Count >= 1 && m[0].Value >= 0 && m[0].Value < 10, "a flush duration in seconds");
                    }
                }),
                Case("T-TEL-33", "pepperx.analytics.overflow counts series and containers past their caps", null, async ct =>
                {
                    await using (RestTestServer server = await AnalyticsTestApi.StartAsync(TestTargetEnum.Memory, s =>
                    {
                        s.Analytics.MaxSeries = 100;
                        s.Analytics.MaxContainers = 10;
                    }, ct))
                    using (TelemetryCapture capture = new TelemetryCapture())
                    {
                        PepperX.Core.Analytics.AnalyticsRecorder recorder = server.Server.Analytics!.Recorder;
                        long now = System.Diagnostics.Stopwatch.GetTimestamp();
                        for (int i = 0; i < 130; i++)
                        {
                            PepperX.Core.Analytics.AnalyticsSeriesHandle h = recorder.GetSeries(PepperX.Core.Enums.AnalyticsProtocolEnum.Websocket, "Op" + i);
                            recorder.Record(h, PepperX.Core.Enums.AnalyticsStatusClassEnum.Success, now, now, now, 1, 1);
                        }
                        for (int i = 0; i < 13; i++) recorder.RecordContainer("overflow-" + i, PepperX.Core.Enums.AnalyticsProtocolEnum.Rest, PepperX.Core.Enums.AnalyticsStatusClassEnum.Success, now, now, 1, 1);
                        await server.Server.Analytics.Flush.FlushNowAsync(ct);
                        Check.True(capture.Sum("pepperx.analytics.overflow", "pepperx.kind", "series") >= 30, "series past the cap: " + capture.Sum("pepperx.analytics.overflow", "pepperx.kind", "series"));
                        Check.True(capture.Sum("pepperx.analytics.overflow", "pepperx.kind", "container") >= 3, "containers past the cap: " + capture.Sum("pepperx.analytics.overflow", "pepperx.kind", "container"));
                    }
                }),
                Case("T-TEL-34", "pepperx.analytics.series reports the recorder's series", null, async ct =>
                {
                    await using (RestTestServer server = await AnalyticsTestApi.StartAsync(TestTargetEnum.Memory, null, ct))
                    using (TelemetryCapture capture = new TelemetryCapture())
                    {
                        await AnalyticsTestApi.GetJsonAsync(server, "/v1.0/admin/stats", 200, ct);
                        // The request is recorded after its response is sent, so the count can still move: read until
                        // the gauge and the recorder agree.
                        double? series = null;
                        for (int attempt = 0; attempt < 50; attempt++)
                        {
                            if (attempt > 0) await Task.Delay(100, ct);
                            capture.Collect();
                            series = capture.Observe("pepperx.analytics.series");
                            if (series.HasValue && series.Value == server.Server.Analytics!.Recorder.SeriesCount) break;
                        }
                        Check.True(series.HasValue && series.Value >= 1, "series observed");
                        Check.Equal((double)server.Server.Analytics!.Recorder.SeriesCount, series!.Value, "equals the recorder's count");
                    }
                }),
                Case("T-TEL-35", "pepperx.analytics.recorder.bytes (By) reports the recorder's estimate", null, async ct =>
                {
                    await using (RestTestServer server = await AnalyticsTestApi.StartAsync(TestTargetEnum.Memory, null, ct))
                    using (TelemetryCapture capture = new TelemetryCapture())
                    {
                        capture.Collect();
                        double? bytes = capture.Observe("pepperx.analytics.recorder.bytes");
                        Check.True(bytes.HasValue && bytes.Value > 0, "bytes observed");
                        Check.Equal((double)server.Server.Analytics!.Recorder.EstimatedBytes, bytes!.Value, "equals the recorder's estimate");
                        Check.Equal("By", capture.Instrument("pepperx.analytics.recorder.bytes")!.Unit, "unit");
                    }
                }),
                Case("T-TEL-36", "pepperx.analytics.stored.bytes (By) reports the stored rollups", null, async ct =>
                {
                    await using (RestTestServer server = await AnalyticsTestApi.StartAsync(TestTargetEnum.Memory, null, ct))
                    using (TelemetryCapture capture = new TelemetryCapture())
                    {
                        await AnalyticsTestApi.GetJsonAsync(server, "/v1.0/admin/stats", 200, ct);
                        await server.Server.Analytics!.Flush.FlushNowAsync(ct);
                        capture.Collect();
                        double? bytes = capture.Observe("pepperx.analytics.stored.bytes");
                        PepperX.Core.Analytics.MemoryAnalyticsStore store = (PepperX.Core.Analytics.MemoryAnalyticsStore)server.Server.Analytics.Store;
                        Check.True(bytes.HasValue && bytes.Value > 0, "stored bytes observed");
                        Check.Equal((double)store.UsedBytes, bytes!.Value, "equals the Memory store's bytes");
                    }
                }),
                Case("T-TEL-37", "pepperx.http.server.response.body.size records the real REST response size", null, async ct =>
                {
                    await using (RestTestServer server = await AnalyticsTestApi.StartAsync(TestTargetEnum.Memory, null, ct))
                    {
                        string c = AnalyticsTestApi.NewName("size");
                        await AnalyticsTestApi.CreateContainerAsync(server, c, ct);
                        await AnalyticsTestApi.PutObjectAsync(server, c, "k", new byte[12345], ct);
                        using (TelemetryCapture capture = new TelemetryCapture())
                        {
                            await AnalyticsTestApi.GetObjectAsync(server, c, "k", ct);
                            await Task.Delay(100, ct);
                            bool found = false;
                            foreach (TelemetryMeasurement m in capture.Of("pepperx.http.server.response.body.size"))
                            {
                                if (m.Value == 12345) found = true;
                            }
                            Check.True(found, "a 12345-byte response recorded at its size");
                        }
                    }
                })
            };

            return new TestSuiteDescriptor(Suite, "Telemetry instruments, resource, and spans (M15)", cases);
        }

        #region Helpers

        private static TestCaseDescriptor Case(string id, string name, string? skip, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(Suite, id, id + " " + name, body, skipReason: skip);
        }

        private static async Task WithStoreAsync(long limit, string policy, Func<MemoryStore, MemoryDataTypeEngine, DataTypeContext, TelemetryCapture, Task> body)
        {
            using (TelemetryCapture capture = new TelemetryCapture())
            using (MemoryStore store = MemoryTestHelper.NewStore(limit, policy))
            using (MemoryDataTypeEngine engine = new MemoryDataTypeEngine(store))
            {
                MemoryTelemetry.Register(store);
                try
                {
                    string name = "tel" + Guid.NewGuid().ToString("N").Substring(0, 10);
                    DataTypeContext context = new DataTypeContext(new DataTypeContainer(name, name, 0));
                    await body(store, engine, context, capture);
                }
                finally
                {
                    MemoryTelemetry.Unregister(store);
                }
            }
        }

        private static async Task RunAsync(IDataTypeEngine engine, DataTypeContext context, CancellationToken ct, params string[] args)
        {
            CommandReply reply = await DataTypeCommandParser.Parse(args).ExecuteAsync(engine, context, ct);
            Check.False(reply.IsError, args[0] + " succeeded");
        }

        private static async Task<bool> FailsAsync(IDataTypeEngine engine, DataTypeContext context, CancellationToken ct, params string[] args)
        {
            try
            {
                CommandReply reply = await DataTypeCommandParser.Parse(args).ExecuteAsync(engine, context, ct);
                return reply.IsError;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                return true;
            }
        }

        private static async Task WithSearchContainerAsync(TestTargetEnum target, CancellationToken ct, Func<RestTestServer, string, Task> body)
        {
            // A container with index tel (prefix tel:, t TEXT, n NUMERIC SORTABLE) and two documents; the index is
            // dropped and the container deleted afterwards.
            RestTestServer server = await SharedServer.GetAsync(target, ct);
            string c = DbTest.NewContainerName();
            await server.Client.PutAsync("/v1.0/containers", new StringContent("{\"Name\":\"" + c + "\"}", Encoding.UTF8, "application/json"), ct);
            string path = "/v1.0/containers/" + c + "/command";
            try
            {
                await PostAsync(server, path, "{\"Command\":\"FT.CREATE\",\"Arguments\":[\"tel\",\"ON\",\"HASH\",\"PREFIX\",\"1\",\"tel:\",\"SCHEMA\",\"t\",\"TEXT\",\"n\",\"NUMERIC\",\"SORTABLE\"]}", ct);
                await PostAsync(server, path, "{\"Key\":\"tel:1\",\"Command\":\"HSET\",\"Arguments\":[\"t\",\"red bike\",\"n\",\"1\"]}", ct);
                await PostAsync(server, path, "{\"Key\":\"tel:2\",\"Command\":\"HSET\",\"Arguments\":[\"t\",\"blue car\",\"n\",\"2\"]}", ct);
                bool ready = await TestWait.UntilAsync(async () =>
                {
                    JsonElement found = await PostAsync(server, path, "{\"Command\":\"FT.SEARCH\",\"Arguments\":[\"tel\",\"*\",\"NOCONTENT\"]}", ct);
                    JsonElement reply = found.GetProperty("Reply");
                    // RESP3 (the command endpoint's shape) is a map with total_results; RESP2 starts with the total.
                    JsonElement total = reply.ValueKind == JsonValueKind.Object ? reply.GetProperty("total_results") : reply[0];
                    return total.GetInt64() == 2;
                }, ct, _Wait);
                Check.True(ready, target + ": both documents searchable");
                await body(server, c);
            }
            finally
            {
                await server.Client.PostAsync(path, new StringContent("{\"Command\":\"FT.DROPINDEX\",\"Arguments\":[\"tel\"]}", Encoding.UTF8, "application/json"), ct);
                await server.Client.DeleteAsync("/v1.0/containers/" + c + "?force=true", ct);
            }
        }

        private static async Task<JsonElement> PostAsync(RestTestServer server, string path, string json, CancellationToken ct)
        {
            HttpResponseMessage response = await server.Client.PostAsync(path, new StringContent(json, Encoding.UTF8, "application/json"), ct);
            string text = await response.Content.ReadAsStringAsync(ct);
            Check.True((int)response.StatusCode < 300, path + ": " + (int)response.StatusCode + " " + text);
            using (JsonDocument doc = JsonDocument.Parse(text))
            {
                return doc.RootElement.Clone();
            }
        }

        #endregion
    }
}
