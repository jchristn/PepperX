namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using Touchstone.Core;

    /// <summary>
    /// What controllers and storage nodes tell about distributed storage (archive/STORAGE_BACKEND_PLAN.md, ST12.4, ST15, ST24.4).
    /// </summary>
    public static class StorageTelemetrySuite
    {
        private const string _Suite = "StorageTelemetry";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            return new TestSuiteDescriptor(_Suite, "Telemetry of distributed storage (ST15)", new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(_Suite, "Trace", "One trace covers a write on the controller and on each storage node", TraceAsync, skipReason: skip),
                new TestCaseDescriptor(_Suite, "Loss", "Metrics show degraded writes, failovers, data at risk, and repair", LossAsync, skipReason: skip),
                new TestCaseDescriptor(_Suite, "Capacity", "Capacity is what clients can store, beside what the volumes have", CapacityAsync, skipReason: skip)
            });
        }

        private static StorageHealthService HealthOf(StorageClusterHarness cluster)
        {
            PepperXSettings settings = new PepperXSettings();
            StorageTopologyService topology = new StorageTopologyService(cluster.Db, settings, "node1", cluster.Cluster, null);
            return new StorageHealthService(cluster.Db, topology, settings, cluster.Maintenance);
        }

        private static async Task TraceAsync(CancellationToken ct)
        {
            using (TelemetryCapture capture = new TelemetryCapture())
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 3, ct, new ProtectionPolicy { Copies = 3, MinWriteShards = 2 }).ConfigureAwait(false))
            {
                await cluster.WriteAsync(RandomNumberGenerator.GetBytes(100000), ct).ConfigureAwait(false);
                Activity? write = await capture.WaitForSpanAsync("storage.write", TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
                Check.NotNull(write, "span of the write");
                int there = 0;
                for (int i = 0; i < 50 && there < 3; i++)
                {
                    there = capture.Spans.Count(span => span.Kind == ActivityKind.Server && span.DisplayName.StartsWith("PUT ", StringComparison.Ordinal) && span.TraceId == write!.TraceId);
                    if (there < 3) await Task.Delay(50, ct).ConfigureAwait(false);
                }
                Check.Equal(3, there, "spans of storage nodes in the trace of the write");
                foreach (string stage in new string[] { "plan", "encode", "shards", "finish" }) Check.True(capture.Of("pepperx.storage.write.stage.duration").Count > 0 && capture.Sum("pepperx.storage.write.stage.duration", "pepperx.stage", stage) >= 0, stage);
                Check.Equal(1.0, capture.Sum("pepperx.storage.writes", "pepperx.outcome", "full"), "full writes");
                Check.True(capture.Of("pepperx.storage_node.flush.duration").Count >= 3, "flushes");
                capture.Collect();
                // The gauge reports every storage node in the process, so other tests' nodes are left out.
                HashSet<string> ours = new HashSet<string>(cluster.Nodes.Select(node => node.Service.StorageNodeId));
                Check.Equal(3, capture.Of("pepperx.storage_node.volume.total.bytes").Where(item => item.Value > 0 && item.Tags.TryGetValue("storage_node", out string? node) && ours.Contains(node)).Select(item => item.Tags["volume"]).Distinct().Count(), "volumes");
            }
        }

        private static async Task LossAsync(CancellationToken ct)
        {
            using (TelemetryCapture capture = new TelemetryCapture())
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 4, ct, StorageClusterHarness.ErasureCoding(2, 1)).ConfigureAwait(false))
            await using (StorageHealthService health = HealthOf(cluster))
            {
                byte[] body = RandomNumberGenerator.GetBytes(400000);
                List<string> extents = new List<string>();
                for (int i = 0; i < 8; i++) extents.Add(await cluster.WriteAsync(body, ct).ConfigureAwait(false));
                cluster.Nodes[0].Stop();
                foreach (string extent in extents)
                {
                    byte[] read = await cluster.ReadAsync(extent, ct).ConfigureAwait(false);
                    Check.True(body.AsSpan().SequenceEqual(read), "bytes");
                }
                Check.True(capture.Sum("pepperx.storage.read.failovers", "pepperx.reason", "unavailable") > 0, "failovers");
                Check.True(capture.Of("pepperx.storage.read.decode.duration").Count > 0, "decodes");

                await cluster.LoseAsync(cluster.Nodes[0], ct).ConfigureAwait(false);
                StorageHealth answer = await health.ReadAsync(ct).ConfigureAwait(false);
                Check.True(answer.Extents.AtRisk > 0, "extents at risk");
                Check.Equal((double)answer.Extents.AtRisk, capture.Observe("pepperx.storage.extents", "pepperx.state", "at_risk") ?? -1, "gauge of extents at risk");
                Check.Equal(1.0, capture.Observe("pepperx.storage.nodes", "pepperx.state", "down") ?? -1, "gauge of storage nodes that are down");
                Check.True((capture.Observe("pepperx.storage.zone.total.bytes", "pepperx.zone", "zone1") ?? 0) > 0, "capacity of a zone");

                await cluster.ExpireRepairDelayAsync(ct).ConfigureAwait(false);
                await cluster.SettleAsync(ct).ConfigureAwait(false);
                Check.True(capture.Sum("pepperx.storage.jobs", "pepperx.kind", "Repair", "pepperx.outcome", "Completed") >= 1, "jobs that ended");
                Check.True(capture.Sum("pepperx.storage.job.bytes") > 0, "bytes rebuilt");
            }
        }

        private static async Task CapacityAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 4, ct, StorageClusterHarness.ErasureCoding(2, 2)).ConfigureAwait(false))
            {
                StorageCapacity capacity = await cluster.Driver.GetCapacityAsync(ct).ConfigureAwait(false);
                Check.True(capacity.RawTotalBytes > 0, "raw capacity");
                Check.Equal(capacity.RawTotalBytes / 2, capacity.TotalBytes, "2+2 stores every byte twice");
                Check.Equal(capacity.RawFreeBytes / 2, capacity.FreeBytes, "free bytes");
                StatisticsResponse statistics = await new StatisticsService(cluster.Db, cluster.Driver, new PepperXSettings()).GetAsync(ct).ConfigureAwait(false);
                Check.True(statistics.StorageRawTotalBytes == capacity.RawTotalBytes && statistics.StorageTotalBytes == capacity.TotalBytes, "statistics show both");
            }
        }
    }
}
